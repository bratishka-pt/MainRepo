using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ColonyPrototype
{
    internal static class ColonyRoom
    {
        internal const int Port = 7799;
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        private static bool Allowed(IPAddress ip)
        {
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            if (ip.Equals(IPAddress.Loopback)) return true;
            byte[] a = ip.GetAddressBytes();
            return a[0] == 10 || (a[0] == 192 && a[1] == 168) ||
                (a[0] == 172 && a[1] >= 16 && a[1] <= 31);
        }

        internal static List<string> Addresses()
        {
            var addresses = new List<string>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation item in props.UnicastAddresses)
                    {
                        IPAddress ip = item.Address;
                        if (!Allowed(ip) || IPAddress.IsLoopback(ip) || addresses.Contains(ip.ToString())) continue;
                        if (props.GatewayAddresses.Count > 0) addresses.Insert(0, ip.ToString());
                        else addresses.Add(ip.ToString());
                    }
                }
            }
            catch (Exception e) when (e is NetworkInformationException || e is NotSupportedException ||
                e is NotImplementedException || e is InvalidOperationException || e is SocketException) { }
            addresses.Add(IPAddress.Loopback.ToString());
            return addresses;
        }

        // Twenty base32 characters carry the local endpoint and 68 random bits.
        // No internet lookup or broadcast is needed. The service receives only a routing digest.
        internal static ColonyInvite Create(string address)
        {
            if (!IPAddress.TryParse(address, out IPAddress ip) || !Allowed(ip))
                throw new ArgumentException("Выберите локальный адрес компьютера с сервером.");
            var raw = new byte[13];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(raw);
            Buffer.BlockCopy(ip.GetAddressBytes(), 0, raw, 0, 4);
            raw[12] &= 0xf0;
            return Decode(raw);
        }

        internal static bool TryParse(string code, out ColonyInvite invite)
        {
            invite = null;
            if (string.IsNullOrWhiteSpace(code) || code.Length > 64) return false;
            string text = code.Trim().Replace("-", "").Replace(" ", "").ToUpperInvariant()
                .Replace('I', '1').Replace('L', '1').Replace('O', '0');
            if (text.Length != 20) return false;
            var raw = new byte[13];
            for (int i = 0; i < text.Length; i++)
            {
                int value = Alphabet.IndexOf(text[i]);
                if (value < 0) return false;
                for (int b = 0; b < 5; b++)
                {
                    int bit = i * 5 + b;
                    if ((value & (16 >> b)) != 0) raw[bit / 8] |= (byte)(128 >> (bit % 8));
                }
            }
            invite = Decode(raw);
            return invite != null;
        }

        private static ColonyInvite Decode(byte[] raw)
        {
            var ip = new IPAddress(new byte[] { raw[0], raw[1], raw[2], raw[3] });
            if (!Allowed(ip)) return null;
            var code = new StringBuilder(24);
            for (int i = 0; i < 20; i++)
            {
                if (i > 0 && i % 4 == 0) code.Append('-');
                int value = 0;
                for (int b = 0; b < 5; b++)
                {
                    int bit = i * 5 + b;
                    value = value * 2 + ((raw[bit / 8] >> (7 - bit % 8)) & 1);
                }
                code.Append(Alphabet[value]);
            }
            using var sha = SHA256.Create();
            return ColonyInvite.Local(ip.ToString(), sha.ComputeHash(raw), code.ToString());
        }

        internal static byte[] Route(ColonyInvite invite)
        {
            using var hmac = new HMACSHA256(invite.Key);
            return hmac.ComputeHash(Encoding.ASCII.GetBytes("room/route/v1"));
        }

        internal static void Register(NetworkStream stream, ColonyInvite invite, bool host)
        {
            byte[] request = new byte[41];
            Buffer.BlockCopy(Encoding.ASCII.GetBytes(host ? "ARL1H" : "ARL1G"), 0, request, 0, 5);
            Buffer.BlockCopy(IPAddress.Parse(invite.Host).GetAddressBytes(), 0, request, 5, 4);
            Buffer.BlockCopy(Route(invite), 0, request, 9, 32);
            stream.ReadTimeout = 7000;
            stream.WriteTimeout = 7000;
            stream.Write(request, 0, request.Length);
        }

        internal static bool Paired(Stream stream, bool host)
        {
            int reply = stream.ReadByte();
            if (reply == 'P') return true;
            if (host && reply == 'W') return false;
            if (reply == 'N') throw new IOException("Комната не найдена. Проверьте код и дождитесь создания комнаты.");
            if (reply == 'B') throw new IOException("Комната уже занята. Дождитесь отключения второго игрока.");
            if (reply == 'X') throw new IOException("Сервер не слушает этот адрес. Перезапустите сервер и выберите адрес заново.");
            throw new IOException("Нет ответа от сервера комнат.");
        }
    }
}
