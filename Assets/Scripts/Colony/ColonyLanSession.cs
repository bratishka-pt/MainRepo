using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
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
        private static readonly UTF8Encoding WireEncoding = new UTF8Encoding(false, true);

        private sealed class Peer
        {
            public readonly TcpClient Client;
            public readonly Socket Socket;
            public readonly Queue<string> Incoming = new Queue<string>();
            public readonly Queue<byte[]> Outgoing = new Queue<byte[]>();

            public Peer(TcpClient client)
            {
                Client = client;
                Socket = client.Client;
            }
        }

        private readonly object gate = new object();
        private readonly Queue<string> status = new Queue<string>();
        private readonly TcpListener listener;
        private Peer peer;
        private TcpClient connecting;
        private int connectionId;
        private bool listenerStopped;
        private volatile bool disposed;

        private ColonyLanSession(TcpListener listener = null)
        {
            this.listener = listener;
        }

        public bool IsConnected
        {
            get { lock (gate) return peer != null; }
        }

        public int ConnectionId
        {
            get { lock (gate) return connectionId; }
        }

        public static ColonyLanSession Host(int port)
        {
            var listener = new TcpListener(IPAddress.Any, port);
            try
            {
                listener.Start(2);
            }
            catch
            {
                listener.Stop();
                throw;
            }

            var session = new ColonyLanSession(listener);
            StartWorker(session.Listen);
            return session;
        }

        public static ColonyLanSession Join(string address, int port)
        {
            var session = new ColonyLanSession();
            var client = new TcpClient(AddressFamily.InterNetwork);
            session.connecting = client;
            StartWorker(() => session.Connect(client, address, port));
            return session;
        }

        public void Send(string payload)
        {
            if (string.IsNullOrEmpty(payload) || WireEncoding.GetByteCount(payload) > MaxFrameBytes)
            {
                AddStatus("Сообщение пустое или превышает допустимый размер.");
                return;
            }

            byte[] data = WireEncoding.GetBytes(payload);
            Peer overflow;
            lock (gate)
            {
                if (peer == null)
                    return;

                if (peer.Outgoing.Count < MaxQueuedMessages)
                {
                    peer.Outgoing.Enqueue(data);
                    return;
                }

                overflow = peer;
            }

            Disconnect(overflow, "Очередь сообщений переполнена. Подключитесь снова.");
        }

        public bool TryRead(out string payload)
        {
            lock (gate)
            {
                // Every connection gets fresh queues. Undelivered commands expire with their peer.
                if (peer != null && peer.Incoming.Count != 0)
                {
                    payload = peer.Incoming.Dequeue();
                    return true;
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
            lock (gate)
            {
                if (disposed)
                    return;

                disposed = true;
                active = peer;
                pending = connecting;
                peer = null;
                connecting = null;
            }

            StopListener();
            pending?.Close();
            active?.Client.Close();
        }

        private static void StartWorker(ThreadStart work)
        {
            var worker = new Thread(work) { IsBackground = true, Name = "Colony LAN" };
            worker.Start();
        }

        private void Listen()
        {
            try
            {
                while (!disposed)
                {
                    using (TcpClient client = listener.AcceptTcpClient())
                        Communicate(client);
                }
            }
            catch (Exception error) when (IsConnectionError(error))
            {
                AddStatus("Не удалось продолжить приём подключений. " + error.Message);
            }
            finally
            {
                StopListener();
            }
        }

        private void Connect(TcpClient client, string address, int port)
        {
            try
            {
                string host = address?.Trim();
                if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
                    host = "127.0.0.1";

                if (!IPAddress.TryParse(host, out IPAddress ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                    throw new ArgumentException("Введите IPv4-адрес хоста.");

                Task connect = client.ConnectAsync(ip, port);
                Task completed = Task.WhenAny(connect, Task.Delay(ConnectTimeoutMs)).GetAwaiter().GetResult();
                if (completed != connect)
                {
                    client.Close();
                    // Closing a pending socket can fault its connection task after the deadline.
                    _ = connect.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    throw new IOException("Хост не ответил вовремя.");
                }

                connect.GetAwaiter().GetResult();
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
            }
        }

        private void Communicate(TcpClient client)
        {
            var connection = new Peer(client);
            try
            {
                client.NoDelay = true;
                client.SendTimeout = IoTimeoutMs;
                lock (gate)
                {
                    if (disposed)
                        return;

                    peer = connection;
                    connecting = null;
                    connectionId++;
                    AddStatus("Соединение установлено.");
                }

                Pump(connection);
                Disconnect(connection, "Соединение закрыто.");
            }
            catch (Exception error) when (IsConnectionError(error) || error is DecoderFallbackException)
            {
                Disconnect(connection, "Соединение прервано. " + error.Message);
            }
        }

        private void Pump(Peer connection)
        {
            NetworkStream stream = connection.Client.GetStream();
            var header = new byte[HeaderSize];
            while (!disposed)
            {
                // Refuse another guest while this session already has a player.
                if (listener != null && listener.Pending())
                    listener.AcceptTcpClient().Close();

                bool received = false;
                if (connection.Socket.Poll(0, SelectMode.SelectRead))
                {
                    if (connection.Socket.Available == 0)
                        return;

                    string message = ReadFrame(stream, header);
                    lock (gate)
                    {
                        if (peer != connection)
                            return;
                        if (connection.Incoming.Count == MaxQueuedMessages)
                            throw new IOException("Очередь входящих сообщений переполнена.");
                        connection.Incoming.Enqueue(message);
                    }

                    received = true;
                }

                byte[] outgoing = null;
                lock (gate)
                {
                    if (peer != connection)
                        return;
                    if (connection.Outgoing.Count != 0)
                        outgoing = connection.Outgoing.Dequeue();
                }

                if (outgoing != null)
                    WriteFrame(stream, header, outgoing);
                else if (!received)
                    Thread.Sleep(10);
            }
        }

        private static string ReadFrame(NetworkStream stream, byte[] header)
        {
            Stopwatch deadline = Stopwatch.StartNew();
            ReadExactly(stream, header, deadline);
            int length = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
            if (length <= 0 || length > MaxFrameBytes)
                throw new IOException("Недопустимый размер сообщения.");

            var data = new byte[length];
            ReadExactly(stream, data, deadline);
            return WireEncoding.GetString(data);
        }

        private static void ReadExactly(NetworkStream stream, byte[] data, Stopwatch deadline)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int remainingMs = IoTimeoutMs - (int)deadline.ElapsedMilliseconds;
                if (remainingMs <= 0)
                    throw new IOException("Сообщение пришло не полностью.");
                stream.ReadTimeout = remainingMs;
                int read = stream.Read(data, offset, data.Length - offset);
                if (read == 0)
                    throw new EndOfStreamException("Соединение закрыто посреди сообщения.");
                offset += read;
            }
        }

        private static void WriteFrame(NetworkStream stream, byte[] header, byte[] data)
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
                    peer = null;
                    AddStatus(message);
                }
            }

            connection.Client.Close();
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
