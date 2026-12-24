using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using UnityEngine;

namespace ColonyPrototype
{
    // One instance per session. There is deliberately no auto-start, including on reconnect or load.
    internal sealed class ColonyPublicRoom : IDisposable
    {
        private Process child;
        private Task<string> line;
        private byte[] ticket;
        private float deadline;
        internal bool Running => child != null;
        internal bool Confirming { get; set; }
        internal string Code { get; private set; }
        internal string Notice { get; private set; }

        internal void Open(ColonyInvite room)
        {
            if (Running || !Confirming || room?.LocalRoom != true) return;
            Confirming = false;
            Notice = null;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            string dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
            string folder = Path.Combine(Application.streamingAssetsPath, "ArgyreaPortal");
            string module = Path.Combine(folder, "Argyrea.Portal.dll");
            if (!File.Exists(dotnet) || !File.Exists(module))
            {
                Notice = "На ПК хоста нужны модуль Argyrea.Portal из игры и среда ASP.NET Core 10.";
                return;
            }
            try
            {
                ticket = new byte[16];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(ticket);
                var config = new byte[68];
                Buffer.BlockCopy(IPAddress.Parse(room.Host).GetAddressBytes(), 0, config, 0, 4);
                Buffer.BlockCopy(ColonyRoom.Route(room), 0, config, 4, 32);
                using (var sha = SHA256.Create())
                    Buffer.BlockCopy(sha.ComputeHash(ticket), 0, config, 36, 32);
                var info = new ProcessStartInfo
                {
                    FileName = dotnet,
                    Arguments = "\"" + module + "\" --publish-confirmed",
                    WorkingDirectory = folder,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                info.EnvironmentVariables["DOTNET_NOLOGO"] = "1";
                info.EnvironmentVariables["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
                child = Process.Start(info);
                if (child == null) throw new InvalidOperationException();
                child.BeginErrorReadLine();
                child.StandardInput.WriteLine(Convert.ToBase64String(config));
                child.StandardInput.Flush();
                line = child.StandardOutput.ReadLineAsync();
                deadline = Time.realtimeSinceStartup + 220;
                Notice = "Подготовка входа для гостя…";
            }
            catch (Exception) { Stop("Модуль запуска недоступен. Проверьте ASP.NET Core 10 и файлы игры."); }
#else
            Notice = "Тестовый сервер доступен на компьютере хоста под Windows.";
#endif
        }

        internal void Poll(ColonyInvite room)
        {
            if (!Running) return;
            if (room?.LocalRoom != true) { Dispose(); return; }
            if (Code == null && Time.realtimeSinceStartup > deadline)
            {
                Stop("Время запуска истекло. Проверьте доступ к GitHub и Cloudflare.");
                return;
            }
            try
            {
                while (line != null && line.IsCompleted)
                {
                    string value = line.GetAwaiter().GetResult();
                    if (value == null)
                    {
                        Stop(Code != null ? "Интернет-доступ закрыт." :
                            "Модуль завершился. Проверьте наличие ASP.NET Core 10 на хосте.");
                        return;
                    }
                    if (value == "DOWNLOAD") Notice = "Загружаем cloudflared.exe и проверяем файл…";
                    else if (value == "STARTING") Notice = "Запрашиваем временный адрес Cloudflare…";
                    else if (value.StartsWith("READY ", StringComparison.Ordinal))
                    {
                        Code = ColonyInvite.PortalCode(value.Substring(6), room.Key, ticket);
                        if (Code == null) { Stop("Не удалось получить адрес комнаты."); return; }
                        Notice = "Интернет-доступ открыт · один гость";
                    }
                    else if (value.StartsWith("ERROR ", StringComparison.Ordinal))
                    {
                        Stop(value.Substring(6) switch
                        {
                            "ADDRESS" => "Сеть изменилась. Создайте комнату заново.",
                            "DOWNLOAD" => "Не удалось загрузить cloudflared.exe с GitHub.",
                            "HASH" => "Контрольная сумма файла не совпала. Запуск отменён.",
                            "PERMISSION" => "Windows запретила доступ к папке модуля.",
                            "TUNNEL" => "Cloudflare не предоставил адрес. Попробуйте ещё раз.",
                            "LOST" => "Связь с Cloudflare потеряна. Откройте доступ заново и отправьте новый код.",
                            _ => "Не удалось открыть интернет-доступ. Локальная комната сохранена."
                        });
                        return;
                    }
                    line = child.StandardOutput.ReadLineAsync();
                }
            }
            catch (Exception) { Stop("Связь с модулем интернет-доступа потеряна."); }
        }

        internal void Stop(string message)
        {
            Confirming = false;
            Code = null;
            Notice = message;
            ticket = null;
            line = null;
            var worker = child;
            child = null;
            if (worker == null) return;
            // EOF also stops the connector when the game closes unexpectedly.
            try { worker.StandardInput.WriteLine("STOP"); worker.StandardInput.Flush(); }
            catch (Exception) { }
            try { worker.StandardInput.Close(); } catch (Exception) { }
            worker.Dispose();
        }

        public void Dispose() => Stop(null);
    }
}
