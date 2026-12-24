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
        internal readonly string RoomCode;
        internal bool LocalRoom => RoomCode != null;
        internal readonly byte[] PortalTicket;
        internal bool ViaPortal => PortalTicket != null;
        internal readonly IPAddress BindAddress;
        internal AddressFamily Family => BindAddress.AddressFamily;
        internal string Endpoint => Family == AddressFamily.InterNetworkV6 ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

        private ColonyInvite(string host, int port, byte[] key, bool tailscale, string roomCode = null, byte[] portalTicket = null)
        {
            Host = host;
            Port = port;
            Key = key;
            Tailscale = tailscale;
            RoomCode = roomCode;
            PortalTicket = portalTicket;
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

        internal static ColonyInvite Local(string host, byte[] key, string roomCode) =>
            new ColonyInvite(host, ColonyRoom.Port, key, false, roomCode);

        internal static bool ValidSlug(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 2 || name.Length > 63 ||
                name[0] == '-' || name[name.Length - 1] == '-') return false;
            foreach (char c in name)
                if (c != '-' && !(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9')) return false;
            return true;
        }

        // The temporary address and the access ticket are replaced on every opening.
        // Never send the invitation itself in a URL, a log, or the portal control pipe.
        internal static string PortalCode(string slug, byte[] roomKey, byte[] ticket)
        {
            if (!ValidSlug(slug)) return null;
            byte[] data = new byte[48];
            Buffer.BlockCopy(roomKey, 0, data, 0, 32);
            Buffer.BlockCopy(ticket, 0, data, 32, 16);
            return "ARG2." + slug + "." + Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_');
        }

        internal static bool TryPortal(string code, out ColonyInvite invite)
        {
            invite = null;
            if (string.IsNullOrWhiteSpace(code) || code.Length > MaxLength) return false;
            string[] fields = code.Trim().Split('.');
            if (fields.Length != 3 || fields[0] != "ARG2" || !ValidSlug(fields[1]) || fields[2].Length != 64)
                return false;
            try
            {
                byte[] data = Convert.FromBase64String(fields[2].Replace('-', '+').Replace('_', '/'));
                if (data.Length != 48) return false;
                var key = new byte[32];
                var ticket = new byte[16];
                Buffer.BlockCopy(data, 0, key, 0, 32);
                Buffer.BlockCopy(data, 32, ticket, 0, 16);
                if (PortalCode(fields[1], key, ticket) != code.Trim()) return false;
                invite = new ColonyInvite(fields[1] + ".trycloudflare.com", 443, key, false, null, ticket);
                return true;
            }
            catch (FormatException) { return false; }
        }

        internal string Encode()
        {
            if (LocalRoom) return RoomCode;
            if (ViaPortal) return PortalCode(Host.Split('.')[0], Key, PortalTicket);
            string token = Convert.ToBase64String(Key).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return string.Join("|", Prefix, Tailscale ? "T" : "D", Host, Port.ToString(CultureInfo.InvariantCulture), token);
        }

        internal static bool TryParse(string code, out ColonyInvite invite)
        {
            invite = null;
            if (string.IsNullOrWhiteSpace(code) || code.Length > MaxLength) return false;
            if (TryPortal(code, out invite)) return true;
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
