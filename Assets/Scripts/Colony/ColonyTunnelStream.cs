using System;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ColonyPrototype
{
    // One session worker owns reads and writes. The main thread can abort via Dispose.
    // WebSocket boundaries are unrelated to the length-prefixed game packets.
    internal sealed class ColonyTunnelStream : Stream
    {
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private readonly byte[] chunk = new byte[32768];
        private Task<WebSocketReceiveResult> inbound;
        private int offset, remaining, closed;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override bool CanTimeout => true;
        public override int ReadTimeout { get; set; } = 15000;
        public override int WriteTimeout { get; set; } = 15000;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long amount, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        internal void Connect(ColonyInvite invite)
        {
            if (!invite.ViaPortal) throw new ArgumentException("Нет билета для входа в комнату.");
            var url = new Uri("wss://" + invite.Host + "/argyrea/v1/guest");
            using (var deadline = new CancellationTokenSource(20000))
                socket.ConnectAsync(url, deadline.Token).GetAwaiter().GetResult();

            // Use an independent, short-lived ticket for the public entry point.
            var challenge = new byte[32];
            ColonyLanSession.ReadExactly(this, challenge, System.Diagnostics.Stopwatch.StartNew(), 9000);
            using var sha = SHA256.Create();
            using var auth = new HMACSHA256(sha.ComputeHash(invite.PortalTicket));
            byte[] answer = auth.ComputeHash(challenge);
            Write(answer, 0, answer.Length);
            ColonyRoom.Paired(this, false);
        }

        internal bool HasData()
        {
            if (remaining > 0) return true;
            inbound ??= socket.ReceiveAsync(new ArraySegment<byte>(chunk), CancellationToken.None);
            return inbound.IsCompleted;
        }

        public override int Read(byte[] buffer, int start, int count)
        {
            if (count == 0) return 0;
            if (remaining == 0)
            {
                if (!HasData() && Task.WaitAny(new Task[] { inbound }, ReadTimeout) < 0)
                    throw new IOException("Истекло время приёма данных через интернет.");
                WebSocketReceiveResult part = inbound.GetAwaiter().GetResult();
                inbound = null;
                if (part.MessageType == WebSocketMessageType.Close) return 0;
                if (part.MessageType != WebSocketMessageType.Binary || part.Count <= 0)
                    throw new IOException("Неверный ответ сервера комнаты.");
                offset = 0;
                remaining = part.Count;
            }
            int n = Math.Min(remaining, count);
            Buffer.BlockCopy(chunk, offset, buffer, start, n);
            offset += n;
            remaining -= n;
            return n;
        }

        public override void Write(byte[] buffer, int start, int count)
        {
            using var deadline = new CancellationTokenSource(WriteTimeout);
            while (count > 0)
            {
                int n = Math.Min(32768, count);
                socket.SendAsync(new ArraySegment<byte>(buffer, start, n),
                    WebSocketMessageType.Binary, true, deadline.Token).GetAwaiter().GetResult();
                start += n;
                count -= n;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref closed, 1) == 0)
            {
                try { socket.Abort(); }
                finally { socket.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
