using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Launched on demand by the local game. The parent pipe, never a public endpoint,
// supplies the one permitted destination, the room routing digest and a challenge key.
internal static class Program
{
    const int RoomPort = 7799;
    const string CloudflaredVersion = "2026.12.2";
    // https://github.com/cloudflare/cloudflared/releases/tag/2026.12.2
    const string Sha256 = "6957105acaf646bd45a85f651057bde93738a7124dc41d6324f8abfe530a7264";
    static readonly SemaphoreSlim Guests = new(1, 1);

    static void Say(string line)
    {
        Console.WriteLine(line);
        Console.Out.Flush();
    }

    static async Task<int> Main(string[] args)
    {
        // A double-click, build or ordinary game startup must not start a tunnel.
        if (args.Length != 1 || args[0] != "--publish-confirmed" || !Console.IsInputRedirected || !Console.IsOutputRedirected)
            return 1;
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            var line = await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
            if (line == null || line.Length != 92) return 1;
            var config = Convert.FromBase64String(line);
            if (config.Length != 68) return 1;
            var ip = new IPAddress(config[..4]);
            if (!OnThisComputer(ip)) { Say("ERROR ADDRESS"); return 1; }
            var registration = new byte[41];
            "ARL1G"u8.CopyTo(registration);
            config.AsSpan(0, 36).CopyTo(registration.AsSpan(5));
            byte[] gateKey = config[36..];
            using var lifetime = new CancellationTokenSource();
            // The console reader can be synchronous on Windows. Do not block server startup on it.
            _ = Task.Run(() =>
            {
                try { Console.ReadLine(); }
                catch (IOException) { }
                try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
            });
            var token = lifetime.Token;
            string tool = await EnsureConnector(token);
            token.ThrowIfCancellationRequested();

            var builder = WebApplication.CreateSlimBuilder(Array.Empty<string>());
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxConcurrentConnections = 12;
                options.Limits.MaxConcurrentUpgradedConnections = 6;
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(6);
                options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(8);
                options.Limits.MaxRequestBodySize = 0;
                options.Listen(IPAddress.Loopback, 0);
            });
            await using var app = builder.Build();
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(12) });
            app.Run(context => AcceptGuest(context, ip, registration, gateKey, token));
            await app.StartAsync(token);
            var endpoint = new Uri(app.Urls.Single());
            if (!endpoint.IsLoopback || endpoint.Port <= 0) throw new InvalidOperationException();
            try { await RunConnector(tool, endpoint, token); }
            finally
            {
                using var shutdown = new CancellationTokenSource(2500);
                await app.StopAsync(shutdown.Token);
            }
            return 0;
        }
        catch (OperationCanceledException) { return 0; }
        catch (HttpRequestException) { Say("ERROR DOWNLOAD"); }
        catch (CryptographicException) { Say("ERROR HASH"); }
        catch (UnauthorizedAccessException) { Say("ERROR PERMISSION"); }
        catch (Exception) { Say("ERROR PORTAL"); }
        return 2;
    }

    static bool OnThisComputer(IPAddress address)
    {
        if (address.Equals(IPAddress.Loopback)) return true;
        var a = address.GetAddressBytes();
        if (a[0] != 10 && !(a[0] == 192 && a[1] == 168) &&
            !(a[0] == 172 && a[1] >= 16 && a[1] <= 31)) return false;
        return NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up &&
            n.GetIPProperties().UnicastAddresses.Any(entry => entry.Address.Equals(address)));
    }

    static async Task<bool> Verified(string file, CancellationToken token)
    {
        if (!File.Exists(file)) return false;
        await using var input = File.OpenRead(file);
        byte[] digest = await SHA256.HashDataAsync(input, token);
        return Convert.ToHexString(digest).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
    }

    static async Task<string> EnsureConnector(CancellationToken token)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Argyrea", "Portal", CloudflaredVersion);
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "cloudflared.exe");
        if (await Verified(file, token)) return file;
        Say("DOWNLOAD");
        string tmp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(140));
            var ct = requestTimeout.Token;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(135) };
            const string url = "https://github.com/cloudflare/cloudflared/releases/download/" +
                CloudflaredVersion + "/cloudflared-windows-amd64.exe";
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                byte[] buffer = new byte[65536];
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    if (output.Position + n > 128 * 1024 * 1024) throw new HttpRequestException();
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            if (!await Verified(tmp, ct)) throw new CryptographicException();
            File.Move(tmp, file, true);
            return file;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new HttpRequestException(); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    static async Task RunConnector(string file, Uri endpoint, CancellationToken token)
    {
        Say("STARTING");
        var info = new ProcessStartInfo(file)
        {
            WorkingDirectory = Path.GetDirectoryName(file)!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        // Isolate this temporary tunnel from named tunnels, tokens and config on the host.
        foreach (var name in info.Environment.Keys.Where(k => k.StartsWith("TUNNEL_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(name);
        info.Environment["HOME"] = info.WorkingDirectory;
        info.Environment["USERPROFILE"] = info.WorkingDirectory;
        foreach (var arg in new[] { "tunnel", "--no-autoupdate", "--metrics", "127.0.0.1:0",
            "--url", "http://127.0.0.1:" + endpoint.Port })
            info.ArgumentList.Add(arg);
        var url = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void ReadOutput(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            var m = Regex.Match(e.Data, @"https://([a-z0-9][a-z0-9-]{0,61}[a-z0-9])\.trycloudflare\.com\b");
            if (m.Success) url.TrySetResult(m.Groups[1].Value);
        }
        using var tool = new Process { StartInfo = info };
        tool.OutputDataReceived += ReadOutput;
        tool.ErrorDataReceived += ReadOutput;
        token.ThrowIfCancellationRequested();
        if (!tool.Start()) throw new IOException();
        try
        {
            tool.BeginOutputReadLine();
            tool.BeginErrorReadLine();
            var exited = tool.WaitForExitAsync(token);
            var done = await Task.WhenAny(url.Task, exited, Task.Delay(55000, token));
            token.ThrowIfCancellationRequested();
            if (done != url.Task || tool.HasExited) { Say("ERROR TUNNEL"); return; }
            Say("READY " + await url.Task);
            await exited;
            if (!token.IsCancellationRequested) Say("ERROR LOST");
        }
        finally
        {
            try { if (!tool.HasExited) { tool.Kill(true); tool.WaitForExit(2000); } }
            catch (InvalidOperationException) { }
        }
    }

    static async Task AcceptGuest(HttpContext context, IPAddress ip, byte[] registration, byte[] gateKey, CancellationToken stopping)
    {
        if (context.Request.Path != "/argyrea/v1/guest" || !context.WebSockets.IsWebSocketRequest ||
            context.Request.Headers.ContainsKey("Origin") || context.Request.QueryString.HasValue)
        {
            context.Response.StatusCode = 404;
            return;
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping, context.RequestAborted);
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        var token = lifetime.Token;
        bool entered = false;
        try
        {
            lifetime.CancelAfter(9000);
            byte[] challenge = RandomNumberGenerator.GetBytes(32);
            await ws.SendAsync(challenge.AsMemory(), WebSocketMessageType.Binary, true, token);
            byte[] answer = new byte[32];
            int n = 0;
            while (true)
            {
                var chunk = await ws.ReceiveAsync(answer.AsMemory(n), token);
                if (chunk.MessageType != WebSocketMessageType.Binary || chunk.Count == 0) return;
                n += chunk.Count;
                if (chunk.EndOfMessage) break;
                if (n >= answer.Length) return;
            }
            if (n != 32 || !CryptographicOperations.FixedTimeEquals(answer, HMACSHA256.HashData(gateKey, challenge)))
                return;

            // Only an authenticated visitor can claim the guest slot. No arbitrary TCP destinations.
            entered = Guests.Wait(0);
            if (!entered)
            {
                await ws.SendAsync(new byte[] { (byte)'B' }.AsMemory(), WebSocketMessageType.Binary, true, token);
                return;
            }
            using var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            await tcp.ConnectAsync(ip, RoomPort, token);
            using var stream = tcp.GetStream();
            await stream.WriteAsync(registration, token);
            var paired = new byte[1];
            await stream.ReadExactlyAsync(paired, token);
            await ws.SendAsync(paired.AsMemory(), WebSocketMessageType.Binary, true, token);
            if (paired[0] != (byte)'P') return;
            lifetime.CancelAfter(Timeout.Infinite);
            var send = ToGuest(stream, ws, token);
            var read = ToHost(ws, stream, token);
            await Task.WhenAny(send, read);
            lifetime.Cancel();
            ws.Abort();
            tcp.Close();
            await Task.WhenAll(send, read);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or
            WebSocketException or InvalidOperationException) { }
        finally
        {
            if (entered) Guests.Release();
            ws.Abort();
        }
    }

    static async Task ToGuest(NetworkStream stream, WebSocket ws, CancellationToken token)
    {
        byte[] buffer = new byte[32768];
        int n;
        while ((n = await stream.ReadAsync(buffer, token)) > 0)
            await ws.SendAsync(buffer.AsMemory(0, n), WebSocketMessageType.Binary, true, token);
    }

    static async Task ToHost(WebSocket ws, NetworkStream stream, CancellationToken token)
    {
        byte[] buffer = new byte[32768];
        while (!token.IsCancellationRequested)
        {
            var chunk = await ws.ReceiveAsync(buffer.AsMemory(), token);
            if (chunk.MessageType != WebSocketMessageType.Binary || chunk.Count == 0) return;
            await stream.WriteAsync(buffer.AsMemory(0, chunk.Count), token);
        }
    }
}
