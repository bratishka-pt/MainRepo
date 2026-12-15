using System;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace ColonyPrototype
{
    // One invitation per hosted game. Never included in the world state or a save file.
    internal sealed class ColonyInvite
    {
        private const string Prefix = "ARG1";
        internal const int MaxLength = 340;
        internal readonly string Host;
        internal readonly int Port;
        internal readonly byte[] Key;
        internal readonly bool Tailscale;
        internal readonly IPAddress BindAddress;
        internal AddressFamily Family => BindAddress.AddressFamily;
        internal string Endpoint => Family == AddressFamily.InterNetworkV6 ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

        private ColonyInvite(string host, int port, byte[] key, bool tailscale)
        {
            Host = host;
            Port = port;
            Key = key;
            Tailscale = tailscale;
            IPAddress.TryParse(host, out IPAddress ip);
            BindAddress = tailscale ? ip : ip?.AddressFamily == AddressFamily.InterNetworkV6 ?
                IPAddress.IPv6Any : IPAddress.Any;
        }

        internal static bool ValidHost(string host, bool tailscale)
        {
            if (string.IsNullOrWhiteSpace(host) || host.Length > 253 || host.IndexOf('%') >= 0 ||
                host.IndexOf('[') >= 0 || host.IndexOf(']') >= 0) return false;
            if (IPAddress.TryParse(host, out IPAddress ip))
            {
                if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return false;
                if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                    return !tailscale && !ip.IsIPv6LinkLocal && !ip.IsIPv6Multicast && !ip.IsIPv4MappedToIPv6;
                byte[] b = ip.GetAddressBytes();
                if (b[0] == 0 || b[0] >= 224) return false;
                return !tailscale || (b[0] == 100 && b[1] >= 64 && b[1] < 128);
            }
            return !tailscale && host.Contains(".") && Uri.CheckHostName(host) == UriHostNameType.Dns;
        }

        internal static string FindTailscale()
        {
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if ((nic.Name + " " + nic.Description).IndexOf("tailscale", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    foreach (UnicastIPAddressInformation item in nic.GetIPProperties().UnicastAddresses)
                        if (ValidHost(item.Address.ToString(), true)) return item.Address.ToString();
                }
            }
            catch (Exception e) when (e is NetworkInformationException || e is NotSupportedException ||
                                            e is NotImplementedException || e is InvalidOperationException || e is SocketException) { }
            return "";
        }

        internal static ColonyInvite Create(string host, int port, bool tailscale)
        {
            if (!ValidHost(host, tailscale) || port < 1 || port > 65535)
                throw new ArgumentException("Проверьте адрес хоста и внешний порт.");
            var key = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
            return new ColonyInvite(host, port, key, tailscale);
        }

        internal string Encode()
        {
            string token = Convert.ToBase64String(Key).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return string.Join("|", Prefix, Tailscale ? "T" : "D", Host, Port.ToString(CultureInfo.InvariantCulture), token);
        }

        internal static bool TryParse(string code, out ColonyInvite invite)
        {
            invite = null;
            if (string.IsNullOrWhiteSpace(code) || code.Length > MaxLength) return false;
            string[] fields = code.Trim().Split('|');
            if (fields.Length != 5 || fields[0] != Prefix || (fields[1] != "T" && fields[1] != "D") ||
                !ValidHost(fields[2], fields[1] == "T") || fields[4].Length != 43 ||
                !int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
                port < 1 || port > 65535) return false;
            try
            {
                byte[] key = Convert.FromBase64String(fields[4].Replace('-', '+').Replace('_', '/') + "=");
                if (key.Length != 32) return false;
                var parsed = new ColonyInvite(fields[2], port, key, fields[1] == "T");
                if (parsed.Encode() != code.Trim()) return false;
                invite = parsed;
                return true;
            }
            catch (FormatException) { return false; }
        }
    }
}
