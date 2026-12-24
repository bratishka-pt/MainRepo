// Argyrea private two-player room service. .NET Framework 4.5+, no NuGet dependencies.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

internal static class RoomServer
{
    const int Port = 7799;
    const int ClientLimit = 24;
    const string StopName = @"Local\Argyrea.RoomServer.Stop.7799";
    const string MutexName = @"Local\Argyrea.RoomServer.7799";
    static readonly object Gate = new object();
    static readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
    static readonly Dictionary<IPAddress, TcpListener> Listeners = new Dictionary<IPAddress, TcpListener>();
    static readonly string StatusPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "server-status.txt");
    static volatile bool Stopping;
    static int Clients;

    sealed class Room
    {
        public IPAddress Address;
        public TcpClient Host, Guest;
        public volatile bool Paired;
        public readonly ManualResetEventSlim Joined = new ManualResetEventSlim(false);
        public readonly ManualResetEventSlim Ready = new ManualResetEventSlim(false);

        public void Close()
        {
            if (Host != null) Host.Close();
            if (Guest != null) Guest.Close();
            Joined.Set();
            Ready.Set();
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length != 0 && args[0] == "--stop")
        {
            EventWaitHandle existing;
            if (EventWaitHandle.TryOpenExisting(StopName, out existing))
                using (existing) existing.Set();
            return;
        }

        bool owner;
        using (var unique = new Mutex(true, MutexName, out owner))
        {
            if (!owner) return;
            try
            {
                using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, StopName))
                {
                    Listen(IPAddress.Loopback, IPAddress.Parse("255.0.0.0"));
                    foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (adapter.OperationalStatus != OperationalStatus.Up ||
                            adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                        {
                            IPAddress address = unicast.Address;
                            if (!PrivateIPv4(address) || Listeners.ContainsKey(address)) continue;
                            IPAddress mask = unicast.IPv4Mask;
                            if (mask == null || mask.Equals(IPAddress.Any)) continue;
                            try { Listen(address, mask); }
                            catch (SocketException) { /* Another adapter may still be available. */ }
                        }
                    }
                    Report("READY");
                    stop.WaitOne();
                    Stopping = true;
                    foreach (var listener in Listeners.Values) listener.Stop();
                    lock (Gate) foreach (var room in Rooms.Values) room.Close();
                    Report("STOPPED");
                }
            }
            catch (Exception ex) { Report("ERROR " + ex.Message); }
            finally { unique.ReleaseMutex(); }
        }
    }

    static void Report(string message)
    {
        try
        {
            var text = new StringBuilder(message);
            text.AppendLine().AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            text.AppendLine("TCP " + Port);
            foreach (var ip in Listeners.Keys) text.AppendLine(ip.ToString());
            File.WriteAllText(StatusPath, text.ToString(), Encoding.UTF8);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static bool PrivateIPv4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] a = ip.GetAddressBytes();
        return a[0] == 10 || (a[0] == 192 && a[1] == 168) ||
            (a[0] == 172 && a[1] >= 16 && a[1] <= 31);
    }

    static bool LocalPeer(IPAddress local, IPAddress mask, IPAddress remote)
    {
        if (IPAddress.IsLoopback(local)) return IPAddress.IsLoopback(remote);
        if (!PrivateIPv4(remote)) return false;
        byte[] a = local.GetAddressBytes(), b = remote.GetAddressBytes(), m = mask.GetAddressBytes();
        for (int i = 0; i < 4; i++)
            if ((a[i] & m[i]) != (b[i] & m[i])) return false;
        return true;
    }

    static void Worker(ThreadStart action)
    {
        var thread = new Thread(action);
        thread.IsBackground = true;
        thread.Start();
    }

    static void Listen(IPAddress ip, IPAddress mask)
    {
        var listener = new TcpListener(ip, Port);
        listener.ExclusiveAddressUse = true;
        listener.Start(12);
        lock (Gate) Listeners.Add(ip, listener);
        Worker(delegate
        {
            while (!Stopping)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    var remote = (IPEndPoint)client.Client.RemoteEndPoint;
                    if (!LocalPeer(ip, mask, remote.Address)) { client.Close(); continue; }
                    if (Interlocked.Increment(ref Clients) > ClientLimit)
                    {
                        Interlocked.Decrement(ref Clients);
                        client.Close();
                        continue;
                    }
                    Worker(delegate
                    {
                        try { using (client) Register(client, ip); }
                        catch (IOException) { }
                        catch (SocketException) { }
                        catch (ObjectDisposedException) { }
                        catch (InvalidOperationException) { }
                        finally { Interlocked.Decrement(ref Clients); }
                    });
                }
                catch (SocketException) { if (!Stopping) Thread.Sleep(100); }
                catch (ObjectDisposedException) { return; }
            }
        });
    }

    // Only the routing digest is presented to this process. The two clients authenticate each other.
    static void Register(TcpClient client, IPAddress local)
    {
        client.NoDelay = true;
        client.ReceiveTimeout = 4000;
        client.SendTimeout = 15000;
        NetworkStream stream = client.GetStream();
        var request = new byte[41];
        int offset = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (offset != request.Length)
        {
            if (clock.ElapsedMilliseconds > 4000) return;
            int n = stream.Read(request, offset, request.Length - offset);
            if (n == 0) return;
            offset += n;
        }
        string verb = Encoding.ASCII.GetString(request, 0, 5);
        var target = new IPAddress(new byte[] { request[5], request[6], request[7], request[8] });
        string token = Convert.ToBase64String(request, 9, 32);
        if (verb == "ARL1H" && IPAddress.IsLoopback(local)) Host(client, stream, target, token);
        else if (verb == "ARL1G" && target.Equals(local)) Join(client, stream, local, token);
        else stream.WriteByte((byte)'X');
    }

    static void Host(TcpClient client, NetworkStream stream, IPAddress target, string token)
    {
        Socket socket = client.Client;
        Room room = new Room { Host = client, Address = target };
        byte error = 0;
        lock (Gate)
        {
            if (!Listeners.ContainsKey(target)) error = (byte)'X';
            else if (Rooms.ContainsKey(token)) error = (byte)'B';
            else Rooms.Add(token, room);
        }
        if (error != 0) { stream.WriteByte(error); return; }
        try
        {
            // Periodic waiting marker lets a local host notice a service restart.
            while (!Stopping)
            {
                stream.WriteByte((byte)'W');
                if (room.Joined.Wait(1000)) break;
                if (socket.Poll(0, SelectMode.SelectRead)) return;
            }
            if (Stopping || room.Guest == null) return;
            stream.WriteByte((byte)'P');
            room.Paired = true;
            room.Ready.Set();
            Forward(client, room.Guest);
        }
        finally
        {
            lock (Gate) Rooms.Remove(token);
            room.Close();
        }
    }

    static void Join(TcpClient client, NetworkStream stream, IPAddress local, string token)
    {
        Room room;
        byte error = 0;
        lock (Gate)
        {
            if (!Rooms.TryGetValue(token, out room) || !room.Address.Equals(local)) error = (byte)'N';
            else if (room.Guest != null) error = (byte)'B';
            else room.Guest = client;
        }
        if (error != 0) { stream.WriteByte(error); return; }
        try
        {
            // Finish the guest's control stream before letting the host write handshake bytes.
            stream.WriteByte((byte)'P');
            room.Joined.Set();
            if (!room.Ready.Wait(5000) || !room.Paired || Stopping) return;
            Forward(client, room.Host);
        }
        finally { room.Close(); }
    }

    // One bounded buffer per direction. Client heartbeats stop abandoned rooms from accumulating.
    static void Forward(TcpClient from, TcpClient to)
    {
        from.ReceiveTimeout = 35000;
        NetworkStream input = from.GetStream(), output = to.GetStream();
        var buffer = new byte[32768];
        int n;
        while (!Stopping && (n = input.Read(buffer, 0, buffer.Length)) != 0)
            output.Write(buffer, 0, n);
    }
}
