using System;
using System.IO;
using System.IO.Compression;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ColonyPrototype
{
    // Only the Internet transport uses this envelope. LAN keeps its original UTF-8 frames.
    internal sealed class ColonyInternetWire
    {
        internal const int MaxState = 8 * 1024 * 1024;
        internal const int MaxCommand = 64 * 1024;
        internal const int MaxPacket = MaxState + 1024;
        private const int NonceSize = 32, MacSize = 32, IvSize = 16, CounterSize = 8;
        private const int PrefixSize = IvSize + CounterSize;
        private const byte Pulse = 0, Message = 1, State = 2, CompressedState = 3;
        private readonly bool host;
        private readonly byte[] sendKey, readKey, sendMac, readMac;
        private ulong sent, received;

        private ColonyInternetWire(bool isHost, byte[] master)
        {
            host = isHost;
            string outgoing = host ? "host" : "guest";
            string incoming = host ? "guest" : "host";
            sendKey = Derive(master, outgoing + "/encryption");
            readKey = Derive(master, incoming + "/encryption");
            sendMac = Derive(master, outgoing + "/authentication");
            readMac = Derive(master, incoming + "/authentication");
        }

        // Prove possession of the invitation before attaching a peer or sending a save.
        // Each connection gets independent keys even on a reconnect to the same colony.
        internal static ColonyInternetWire Authenticate(NetworkStream stream, ColonyInvite invite, bool host)
        {
            byte[] hello = Encoding.ASCII.GetBytes("ARG1/" + ColonyRuntime.ProtocolVersion.ToString("D4",
                System.Globalization.CultureInfo.InvariantCulture));
            byte[] mine = new byte[NonceSize];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(mine);
            byte[] server, guest;
            if (host)
            {
                stream.Write(hello, 0, hello.Length);
                stream.Write(mine, 0, mine.Length);
                server = mine;
                guest = Read(stream, NonceSize);
            }
            else
            {
                if (!Matches(hello, Read(stream, hello.Length), 0))
                    throw new IOException("Хост использует другую версию игры или адрес не принадлежит игровой сессии.");
                server = Read(stream, NonceSize);
                guest = mine;
                stream.Write(mine, 0, mine.Length);
            }

            var context = new byte[hello.Length + NonceSize * 2];
            Buffer.BlockCopy(hello, 0, context, 0, hello.Length);
            Buffer.BlockCopy(server, 0, context, hello.Length, NonceSize);
            Buffer.BlockCopy(guest, 0, context, hello.Length + NonceSize, NonceSize);
            byte[] master = Mac(invite.Key, context, context.Length);
            byte[] guestProof = Derive(master, "guest/proof");
            byte[] hostProof = Derive(master, "host/proof");
            if (!host) stream.Write(guestProof, 0, guestProof.Length);
            if (!Matches(host ? guestProof : hostProof, Read(stream, MacSize), 0))
                throw new IOException("Приглашение не подходит к этой сессии.");
            if (host) stream.Write(hostProof, 0, hostProof.Length);
            return new ColonyInternetWire(host, master);
        }

        private static byte[] Read(NetworkStream stream, int count)
        {
            var bytes = new byte[count];
            ColonyLanSession.ReadExactly(stream, bytes, System.Diagnostics.Stopwatch.StartNew(), 6500);
            return bytes;
        }

        private static byte[] Derive(byte[] master, string purpose)
        {
            byte[] data = Encoding.ASCII.GetBytes(purpose);
            return Mac(master, data, data.Length);
        }

        private static byte[] Mac(byte[] key, byte[] data, int length)
        {
            using var hmac = new HMACSHA256(key);
            return hmac.ComputeHash(data, 0, length);
        }

        private static bool Matches(byte[] expected, byte[] input, int offset)
        {
            int diff = 0;
            for (int i = 0; i < expected.Length; i++) diff |= expected[i] ^ input[i + offset];
            return diff == 0;
        }

        private static Aes Cipher(byte[] key)
        {
            var aes = Aes.Create();
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = key;
            return aes;
        }

        internal byte[] Pack(byte[] data, bool snapshot)
        {
            // Compress full worlds on the socket thread. Never compress the invitation or handshake.
            byte kind = data == null ? Pulse : snapshot ? State : Message;
            if (snapshot && data.Length >= 512)
            {
                using var buffer = new MemoryStream();
                using (var compressor = new DeflateStream(buffer, CompressionLevel.Fastest, true))
                    compressor.Write(data, 0, data.Length);
                if (buffer.Length < data.Length)
                {
                    data = buffer.ToArray();
                    kind = CompressedState;
                }
            }
            var plain = new byte[1 + (data?.Length ?? 0)];
            plain[0] = kind;
            if (data != null) Buffer.BlockCopy(data, 0, plain, 1, data.Length);
            using var aes = Cipher(sendKey);
            aes.GenerateIV();
            using var encrypt = aes.CreateEncryptor();
            byte[] cipher = encrypt.TransformFinalBlock(plain, 0, plain.Length);
            var packet = new byte[PrefixSize + cipher.Length + MacSize];
            Buffer.BlockCopy(aes.IV, 0, packet, 0, IvSize);
            for (int i = 0; i < CounterSize; i++) packet[IvSize + i] = (byte)(sent >> (i * 8));
            sent++;
            Buffer.BlockCopy(cipher, 0, packet, PrefixSize, cipher.Length);
            byte[] tag = Mac(sendMac, packet, packet.Length - MacSize);
            Buffer.BlockCopy(tag, 0, packet, packet.Length - MacSize, MacSize);
            return packet;
        }

        internal byte[] Unpack(byte[] packet, out bool snapshot)
        {
            // Authenticate the counter, IV and ciphertext before decryption or inflation.
            snapshot = false;
            int signed = packet.Length - MacSize;
            if (signed <= PrefixSize || !Matches(Mac(readMac, packet, signed), packet, signed))
                throw new IOException("Нарушена целостность сетевого сообщения.");
            for (int i = 0; i < CounterSize; i++)
                if (packet[IvSize + i] != (byte)(received >> (8 * i)))
                    throw new IOException("Нарушена последовательность сетевых сообщений.");
            received++;
            using var aes = Cipher(readKey);
            var iv = new byte[IvSize];
            Buffer.BlockCopy(packet, 0, iv, 0, iv.Length);
            aes.IV = iv;
            using var decrypt = aes.CreateDecryptor();
            byte[] plain = decrypt.TransformFinalBlock(packet, PrefixSize, signed - PrefixSize);
            if (plain.Length == 0) throw new IOException("Получен пустой пакет.");
            byte kind = plain[0];
            if (kind == Pulse && plain.Length == 1) return null;
            snapshot = !host && (kind == State || kind == CompressedState);
            if ((!snapshot && kind != Message) || plain.Length < 2 ||
                plain.Length - 1 > (snapshot ? MaxState : MaxCommand))
                throw new IOException("Недопустимый тип или размер сообщения.");
            if (kind == CompressedState)
            {
                using var source = new MemoryStream(plain, 1, plain.Length - 1, false);
                using var inflater = new DeflateStream(source, CompressionMode.Decompress);
                using var result = new MemoryStream();
                var block = new byte[16384];
                int n;
                while ((n = inflater.Read(block, 0, block.Length)) > 0)
                {
                    if (result.Length + n > MaxState) throw new IOException("Мир превышает допустимый размер.");
                    result.Write(block, 0, n);
                }
                return result.ToArray();
            }
            var data = new byte[plain.Length - 1];
            Buffer.BlockCopy(plain, 1, data, 0, data.Length);
            return data;
        }
    }
}
