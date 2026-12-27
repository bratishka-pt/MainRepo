using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ColonyPrototype
{
    public sealed class ColonyLanSession : IDisposable
    {
        private const int HeaderSize = 4;
        private const int MaxFrameBytes = 2 * 1024 * 1024;
        private const int MaxQueuedMessages = 32;
        private const int MaxStatusMessages = 16;
        private const int IoTimeoutMs = 3000;
        private const int ConnectTimeoutMs = 5000;
        private const int OnlineTimeoutMs = 15000;
        private const int HeartbeatMs = 3000;
        private const int SilenceMs = 25000;
        private static readonly UTF8Encoding WireEncoding = new UTF8Encoding(false, true);

        private sealed class Peer
        {
            public readonly TcpClient Client;
            public readonly Socket Socket;
            public readonly ColonyTunnelStream Tunnel;
            public Stream Channel => Tunnel != null ? (Stream)Tunnel : Client.GetStream();
            public bool Readable => Tunnel != null ? Tunnel.HasData() : Socket.Poll(0, SelectMode.SelectRead);
            public void Close()
            {
                if (Tunnel != null) Tunnel.Dispose();
                else Client.Close();
            }

            public Peer(ColonyTunnelStream tunnel) { Tunnel = tunnel; }
            public readonly Queue<string> Incoming = new Queue<string>();
            public readonly Queue<byte[]> Outgoing = new Queue<byte[]>();
            public byte[] NextSnapshot;
            public string LatestState;

            public Peer(TcpClient client)
            {
                Client = client;
                Socket = client.Client;
            }
        }

        private readonly object gate = new object();
        private readonly Queue<string> status = new Queue<string>();
        private readonly TcpListener listener;
        private readonly ColonyInvite invitation;
        private readonly bool roomHost;
        private volatile bool registered;
        internal bool RoomRegistered => registered;
        private bool ActingAsHost => roomHost || listener != null;
        private readonly HashSet<TcpClient> handshakes = new HashSet<TcpClient>();
        private volatile bool finished;
        internal bool Finished => finished;
        private Peer peer;
        private TcpClient connecting;
        private ColonyTunnelStream openingTunnel;
        private int connectionId;
        private bool listenerStopped;
        private volatile bool disposed;

        private ColonyLanSession(TcpListener listener, ColonyInvite invite, bool roomHost = false)
        {
            this.listener = listener;
            invitation = invite;
            this.roomHost = roomHost;
        }

        public bool IsConnected
        {
            get { lock (gate) return peer != null; }
        }

        public int ConnectionId
        {
            get { lock (gate) return connectionId; }
        }

        internal int ActiveConnection
        {
            get { lock (gate) return peer == null ? 0 : connectionId; }
        }

        public static ColonyLanSession Host(int port) => Host(port, null);

        internal static ColonyLanSession Host(int port, ColonyInvite invite)
        {
            if (invite?.LocalRoom == true)
            {
                var room = new ColonyLanSession(null, invite, true);
                StartWorker(room.RoomLoop);
                return room;
            }
            var listener = new TcpListener(invite?.BindAddress ?? IPAddress.Any, port);
            try
            {
                listener.Start(2);
            }
            catch
            {
                listener.Stop();
                throw;
            }

            var session = new ColonyLanSession(listener, invite);
            StartWorker(session.Listen);
            return session;
        }

        public static ColonyLanSession Join(string address, int port) => Join(address, port, null);

        internal static ColonyLanSession Join(string address, int port, ColonyInvite invite)
        {
            var session = new ColonyLanSession(null, invite);
            if (invite?.ViaPortal == true)
            {
                StartWorker(session.JoinPortal);
                return session;
            }
            if (invite?.LocalRoom == true)
            {
                StartWorker(session.RoomLoop);
                return session;
            }
            var client = new TcpClient(invite?.Family ?? AddressFamily.InterNetwork);
            session.connecting = client;
            StartWorker(() => session.Connect(client, address, port));
            return session;
        }

        public void Send(string payload) => Send(payload, false, 0);

        internal void Send(string payload, bool snapshot, int expectedPeer)
        {
            int limit = invitation == null ? MaxFrameBytes :
                snapshot ? ColonyInternetWire.MaxState : ColonyInternetWire.MaxCommand;
            if (string.IsNullOrEmpty(payload) || WireEncoding.GetByteCount(payload) > limit)
            {
                if (invitation != null && snapshot)
                    Drop(expectedPeer, "Общий мир превысил лимит 8 МБ. Загрузите более раннее сохранение.");
                else AddStatus("Сообщение пустое или превышает допустимый размер.");
                return;
            }

            byte[] data = WireEncoding.GetBytes(payload);
            Peer overflow;
            lock (gate)
            {
                if (peer == null || (expectedPeer != 0 && connectionId != expectedPeer))
                    return;

                if (snapshot)
                {
                    peer.NextSnapshot = data;
                    return;
                }
                if (peer.Outgoing.Count < MaxQueuedMessages)
                {
                    peer.Outgoing.Enqueue(data);
                    return;
                }

                overflow = peer;
            }

            Disconnect(overflow, "Очередь сообщений переполнена. Подключитесь снова.");
        }

        public bool TryRead(out string payload) => TryRead(out payload, 0);

        internal bool TryRead(out string payload, int expectedPeer)
        {
            lock (gate)
            {
                // Every connection gets fresh queues. Undelivered commands expire with their peer.
                if (peer != null && (expectedPeer == 0 || expectedPeer == connectionId))
                {
                    if (peer.LatestState != null)
                    {
                        payload = peer.LatestState;
                        peer.LatestState = null;
                        return true;
                    }
                    if (peer.Incoming.Count > 0)
                    {
                        payload = peer.Incoming.Dequeue();
                        return true;
                    }
                }
            }

            payload = null;
            return false;
        }

        public bool TryGetStatus(out string message)
        {
            lock (gate)
            {
                if (status.Count != 0)
                {
                    message = status.Dequeue();
                    return true;
                }
            }

            message = null;
            return false;
        }

        public void Dispose()
        {
            Peer active;
            TcpClient pending;
            ColonyTunnelStream pendingTunnel;
            TcpClient[] waiting;
            lock (gate)
            {
                if (disposed)
                    return;

                disposed = true;
                active = peer;
                pending = connecting;
                pendingTunnel = openingTunnel;
                openingTunnel = null;
                waiting = new TcpClient[handshakes.Count];
                handshakes.CopyTo(waiting);
                peer = null;
                connecting = null;
            }

            StopListener();
            foreach (TcpClient client in waiting) client.Close();
            pending?.Close();
            pendingTunnel?.Dispose();
            active?.Close();
        }

        private static void StartWorker(ThreadStart work)
        {
            var worker = new Thread(work) { IsBackground = true, Name = "Colony session" };
            worker.Start();
        }

        private void Listen()
        {
            try
            {
                while (!disposed)
                {
                    TcpClient client = listener.AcceptTcpClient();
                    if (invitation == null)
                    {
                        using (client) Communicate(client);
                        continue;
                    }
                    // A client that never finishes authentication cannot occupy the player slot.
                    lock (gate)
                    {
                        if (disposed || peer != null || handshakes.Count >= 3)
                        {
                            client.Close();
                            continue;
                        }
                        handshakes.Add(client);
                    }
                    StartWorker(() =>
                    {
                        try { using (client) Communicate(client); }
                        finally { lock (gate) handshakes.Remove(client); }
                    });
                }
            }
            catch (Exception error) when (IsConnectionError(error))
            {
                AddStatus("Не удалось продолжить приём подключений. " + error.Message);
            }
            finally
            {
                StopListener();
                finished = true;
            }
        }

        private static void OpenSocket(TcpClient client, string address, int port, int timeout, bool allowDns)
        {
            string host = address?.Trim();
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) host = "127.0.0.1";
            bool numeric = IPAddress.TryParse(host, out IPAddress ip);
            if (!allowDns && (!numeric || ip.AddressFamily != AddressFamily.InterNetwork))
                throw new ArgumentException("Введите IPv4-адрес хоста.");
            Task connect = numeric ? client.ConnectAsync(ip, port) : client.ConnectAsync(host, port);
            Task completed = Task.WhenAny(connect, Task.Delay(timeout)).GetAwaiter().GetResult();
            if (completed != connect)
            {
                client.Close();
                _ = connect.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                throw new IOException("Сервер не ответил вовремя.");
            }
            connect.GetAwaiter().GetResult();
        }

        // Both game instances dial the local service. A returning guest gets a fresh socket,
        // new packet keys and a new connection ID, while the host keeps the original world.
        private void RoomLoop()
        {
            try
            {
                while (!disposed)
                {
                    bool paired = false;
                    try
                    {
                        using var client = new TcpClient(AddressFamily.InterNetwork);
                        lock (gate)
                        {
                            if (disposed) return;
                            connecting = client;
                        }
                        OpenSocket(client, roomHost ? "127.0.0.1" : invitation.Host, ColonyRoom.Port, ConnectTimeoutMs, false);
                        client.NoDelay = true;
                        NetworkStream stream = client.GetStream();
                        ColonyRoom.Register(stream, invitation, roomHost);
                        do
                        {
                            paired = ColonyRoom.Paired(stream, roomHost);
                            if (roomHost && !registered)
                            {
                                registered = true;
                                AddStatus("Комната открыта. Ожидаем второго игрока.");
                            }
                        } while (!paired && !disposed);
                        if (!disposed) Communicate(client);
                    }
                    catch (Exception error) when (IsConnectionError(error) || error is ArgumentException ||
                        error is NotSupportedException || error is CryptographicException)
                    {
                        string message = error is SocketException ?
                            (roomHost ? "Запустите локальный сервер на этом ПК. Подключение повторится автоматически."
                                : "Нет связи с сервером. Проверьте, что оба ПК в одной сети и сервер запущен.") : error.Message;
                        AddStatus(message);
                    }
                    finally
                    {
                        registered = false;
                        lock (gate) connecting = null;
                    }
                    if (!roomHost) break;
                    if (!disposed) Thread.Sleep(paired ? 350 : 2500);
                }
            }
            finally { finished = true; }
        }

        private void Connect(TcpClient client, string address, int port)
        {
            try
            {
                OpenSocket(client, address, port, invitation == null ? ConnectTimeoutMs : OnlineTimeoutMs, invitation != null);
                Communicate(client);
            }
            catch (Exception error) when (IsConnectionError(error) || error is ArgumentException)
            {
                AddStatus("Не удалось подключиться. " + error.Message);
            }
            finally
            {
                lock (gate)
                    connecting = null;
                client.Close();
                finished = true;
            }
        }

        private void JoinPortal()
        {
            try
            {
                using var tunnel = new ColonyTunnelStream();
                lock (gate)
                {
                    if (disposed) return;
                    openingTunnel = tunnel;
                }
                AddStatus("Соединяемся с интернет-комнатой…");
                tunnel.Connect(invitation);
                Communicate(new Peer(tunnel));
            }
            catch (Exception error)
            {
                AddStatus(error is IOException
                    ? error.Message : "Нет связи с интернет-комнатой. Проверьте свежий код и доступ хоста через Cloudflare.");
            }
            finally
            {
                lock (gate) openingTunnel = null;
                finished = true;
            }
        }

        private void Communicate(TcpClient client) => Communicate(new Peer(client));

        private void Communicate(Peer connection)
        {
            try
            {
                TcpClient client = connection.Client;
                if (client != null)
                {
                    client.NoDelay = true;
                    client.SendTimeout = invitation == null ? IoTimeoutMs : OnlineTimeoutMs;
                }
                ColonyInternetWire wire = invitation == null ? null :
                    ColonyInternetWire.Authenticate(connection.Channel, invitation, ActingAsHost);
                lock (gate)
                {
                    if (disposed || peer != null)
                        return;

                    if (client != null) handshakes.Remove(client);
                    else openingTunnel = null;
                    peer = connection;
                    connecting = null;
                    connectionId++;
                    AddStatus(wire == null ? "Соединение установлено." : "Приглашение принято. Синхронизация колонии…");
                }

                Pump(connection, wire);
                Disconnect(connection, "Соединение закрыто.");
            }
            catch (Exception error) when (IsConnectionError(error) || error is DecoderFallbackException ||
                error is CryptographicException || error is NotSupportedException || error is InvalidDataException ||
                connection.Tunnel != null)
            {
                if (invitation != null && !ActingAsHost && !IsConnected)
                    AddStatus("Нет подтверждения от хоста. Проверьте приглашение, версию игры и свободное место.");
                if (error is CryptographicException || error is NotSupportedException)
                    AddStatus("Платформа не поддерживает защиту интернет-сессии. " + error.Message);
                Disconnect(connection, "Соединение прервано. " + error.Message);
            }
        }

        internal void Drop(int id, string reason)
        {
            Peer target;
            lock (gate) target = id == connectionId ? peer : null;
            if (target != null) Disconnect(target, reason);
        }

        private void Pump(Peer connection, ColonyInternetWire wire)
        {
            Stream stream = connection.Channel;
            var header = new byte[HeaderSize];
            var timer = Stopwatch.StartNew();
            long lastSend = 0, lastRead = 0;
            int timeout = wire == null ? IoTimeoutMs : OnlineTimeoutMs;
            int limit = wire == null ? MaxFrameBytes :
                ActingAsHost ? ColonyInternetWire.MaxCommand + 128 : ColonyInternetWire.MaxPacket;
            while (!disposed)
            {
                if (wire == null && listener != null && listener.Pending())
                    listener.AcceptTcpClient().Close();

                bool received = false;
                if (connection.Readable)
                {
                    if (connection.Socket != null && connection.Socket.Available == 0) return;
                    byte[] data = ReadFrame(stream, header, limit, timeout);
                    bool snapshot = false;
                    if (wire != null) data = wire.Unpack(data, out snapshot);
                    if (data != null)
                    {
                        string message = WireEncoding.GetString(data);
                        lock (gate)
                        {
                            if (peer != connection) return;
                            if (snapshot) connection.LatestState = message;
                            else
                            {
                                if (connection.Incoming.Count >= MaxQueuedMessages)
                                    throw new IOException("Очередь входящих сообщений переполнена.");
                                connection.Incoming.Enqueue(message);
                            }
                        }
                    }
                    lastRead = timer.ElapsedMilliseconds;
                    received = true;
                }
                else if (wire != null && timer.ElapsedMilliseconds - lastRead > SilenceMs)
                    throw new IOException("Второй игрок перестал отвечать.");

                byte[] outgoing = null;
                bool state = false;
                lock (gate)
                {
                    if (peer != connection) return;
                    if (connection.Outgoing.Count != 0) outgoing = connection.Outgoing.Dequeue();
                    else if (connection.NextSnapshot != null)
                    {
                        outgoing = connection.NextSnapshot;
                        connection.NextSnapshot = null;
                        state = true;
                    }
                }
                if (outgoing != null || (wire != null && timer.ElapsedMilliseconds - lastSend >= HeartbeatMs))
                {
                    WriteFrame(stream, header, wire == null ? outgoing : wire.Pack(outgoing, state));
                    lastSend = timer.ElapsedMilliseconds;
                }
                else if (!received) Thread.Sleep(10);
            }
        }

        private static byte[] ReadFrame(Stream stream, byte[] header, int limit, int timeout)
        {
            Stopwatch deadline = Stopwatch.StartNew();
            ReadExactly(stream, header, deadline, timeout);
            int length = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
            if (length <= 0 || length > limit)
                throw new IOException("Недопустимый размер сообщения.");
            byte[] data = new byte[length];
            ReadExactly(stream, data, deadline, timeout);
            return data;
        }

        internal static void ReadExactly(Stream stream, byte[] data, Stopwatch deadline, int timeout)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int remainingMs = timeout - (int)deadline.ElapsedMilliseconds;
                if (remainingMs <= 0) throw new IOException("Сообщение пришло не полностью.");
                stream.ReadTimeout = remainingMs;
                int read = stream.Read(data, offset, data.Length - offset);
                if (read == 0) throw new EndOfStreamException("Соединение закрыто посреди сообщения.");
                offset += read;
            }
        }

        private static void WriteFrame(Stream stream, byte[] header, byte[] data)
        {
            header[0] = (byte)(data.Length >> 24);
            header[1] = (byte)(data.Length >> 16);
            header[2] = (byte)(data.Length >> 8);
            header[3] = (byte)data.Length;
            stream.Write(header, 0, header.Length);
            stream.Write(data, 0, data.Length);
        }

        private void Disconnect(Peer connection, string message)
        {
            lock (gate)
            {
                if (peer == connection)
                {
                    if (roomHost) registered = false;
                    peer = null;
                    AddStatus(message);
                }
            }

            connection.Close();
        }

        private void AddStatus(string message)
        {
            lock (gate)
            {
                if (disposed)
                    return;
                if (status.Count == MaxStatusMessages)
                    status.Dequeue();
                status.Enqueue(message);
            }
        }

        private void StopListener()
        {
            lock (gate)
            {
                if (listener == null || listenerStopped)
                    return;
                listenerStopped = true;
                listener.Stop();
            }
        }

        private static bool IsConnectionError(Exception error)
        {
            return error is IOException || error is SocketException || error is InvalidOperationException;
        }
    }
}
