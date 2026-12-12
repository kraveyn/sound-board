using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SoundBoard
{
    /// <summary>
    /// A deliberately small WebSocket server on 127.0.0.1 for the browser extension. It only accepts
    /// connections whose Origin is a browser extension, so ordinary web pages cannot talk to it.
    /// </summary>
    internal sealed class ExtensionServer
    {
        public static readonly int[] Ports = { 47731, 47732, 47733, 47734 };
        private const int MaxMessage = 4 * 1024 * 1024;

        private sealed class Client
        {
            public int Id;
            public TcpClient Tcp;
            public NetworkStream Stream;
            public readonly object WriteLock = new object();
        }

        private TcpListener _listener;
        private volatile bool _running;
        private int _nextId;
        private readonly Dictionary<int, Client> _clients = new Dictionary<int, Client>();
        private readonly object _gate = new object();

        public int Port { get; private set; }
        public event Action<int> Connected;
        public event Action<int> Disconnected;
        public event Action<int, string> MessageReceived;

        public bool Start(int[] ports = null)
        {
            foreach (var p in ports ?? Ports)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, p);
                    l.ExclusiveAddressUse = true;
                    l.Start();
                    _listener = l;
                    Port = p;
                    break;
                }
                catch (SocketException) { }
            }
            if (_listener == null)
            {
                Log.Write("extension server: no free port");
                return false;
            }
            _running = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "ext-accept" }.Start();
            Log.Write("extension server listening on 127.0.0.1:" + Port);
            return true;
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            List<Client> all;
            lock (_gate) all = new List<Client>(_clients.Values);
            foreach (var c in all)
            {
                try { SendFrame(c, 0x8, new byte[] { 0x03, 0xE9 }); } catch { }   // 1001 going away
                try { c.Tcp.Close(); } catch { }
            }
        }

        public void Send(int id, string text)
        {
            Client c;
            lock (_gate) _clients.TryGetValue(id, out c);
            if (c == null) return;
            try { SendFrame(c, 0x1, Encoding.UTF8.GetBytes(text)); }
            catch { try { c.Tcp.Close(); } catch { } }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient tcp;
                try { tcp = _listener.AcceptTcpClient(); }
                catch { if (!_running) return; Thread.Sleep(100); continue; }
                var t = new Thread(() => Serve(tcp)) { IsBackground = true, Name = "ext-client" };
                t.Start();
            }
        }

        private void Serve(TcpClient tcp)
        {
            Client client = null;
            try
            {
                tcp.NoDelay = true;
                var s = tcp.GetStream();
                s.ReadTimeout = 10000;
                var headers = ReadRequest(s);
                if (headers == null) return;

                string key, origin, upgrade;
                headers.TryGetValue("sec-websocket-key", out key);
                headers.TryGetValue("origin", out origin);
                headers.TryGetValue("upgrade", out upgrade);
                if (key == null || upgrade == null || !upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase))
                {
                    WriteStatus(s, "400 Bad Request");
                    return;
                }
                if (!IsExtensionOrigin(origin))
                {
                    Log.Write("extension server: refused origin " + (origin ?? "(none)"));
                    WriteStatus(s, "403 Forbidden");
                    return;
                }

                string accept;
                using (var sha = SHA1.Create())
                    accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                var reply = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
                s.Write(reply, 0, reply.Length);
                s.ReadTimeout = Timeout.Infinite;

                client = new Client { Id = Interlocked.Increment(ref _nextId), Tcp = tcp, Stream = s };
                lock (_gate) _clients[client.Id] = client;
                var onConnected = Connected;
                if (onConnected != null) onConnected(client.Id);

                var message = new MemoryStream();
                int messageOpcode = 0;
                while (_running)
                {
                    int b0 = s.ReadByte();
                    if (b0 < 0) break;
                    int b1 = s.ReadByte();
                    if (b1 < 0) break;
                    bool fin = (b0 & 0x80) != 0;
                    int opcode = b0 & 0x0F;
                    bool masked = (b1 & 0x80) != 0;
                    long len = b1 & 0x7F;
                    if (len == 126)
                    {
                        var lb = ReadExact(s, 2);
                        len = (lb[0] << 8) | lb[1];
                    }
                    else if (len == 127)
                    {
                        var lb = ReadExact(s, 8);
                        len = 0;
                        for (int i = 0; i < 8; i++) len = (len << 8) | lb[i];
                    }
                    if (len < 0 || len > MaxMessage) break;
                    byte[] mask = masked ? ReadExact(s, 4) : null;
                    byte[] payload = ReadExact(s, (int)len);
                    if (mask != null) for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];

                    if (opcode == 0x8) { try { SendFrame(client, 0x8, new byte[0]); } catch { } break; }
                    if (opcode == 0x9) { SendFrame(client, 0xA, payload); continue; }
                    if (opcode == 0xA) continue;
                    if (opcode == 0x1 || opcode == 0x2) { message.SetLength(0); messageOpcode = opcode; }
                    else if (opcode != 0x0) continue;

                    message.Write(payload, 0, payload.Length);
                    if (message.Length > MaxMessage) break;
                    if (fin)
                    {
                        if (messageOpcode == 0x1)
                        {
                            var onMessage = MessageReceived;
                            if (onMessage != null) onMessage(client.Id, Encoding.UTF8.GetString(message.ToArray()));
                        }
                        message.SetLength(0);
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Write("extension client error: " + ex.Message); }
            finally
            {
                if (client != null)
                {
                    lock (_gate) _clients.Remove(client.Id);
                    var onDisconnected = Disconnected;
                    if (onDisconnected != null) onDisconnected(client.Id);
                }
                try { tcp.Close(); } catch { }
            }
        }

        private static bool IsExtensionOrigin(string origin)
        {
            if (string.IsNullOrEmpty(origin)) return false;
            return origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)
                || origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase)
                || origin.StartsWith("extension://", StringComparison.OrdinalIgnoreCase);
        }

        private static Dictionary<string, string> ReadRequest(NetworkStream s)
        {
            var buf = new List<byte>(1024);
            while (buf.Count < 16384)
            {
                int b = s.ReadByte();
                if (b < 0) return null;
                buf.Add((byte)b);
                int n = buf.Count;
                if (n >= 4 && buf[n - 4] == '\r' && buf[n - 3] == '\n' && buf[n - 2] == '\r' && buf[n - 1] == '\n') break;
            }
            string text = Encoding.ASCII.GetString(buf.ToArray());
            var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0 || !lines[0].StartsWith("GET ", StringComparison.Ordinal)) return null;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c <= 0) continue;
                headers[lines[i].Substring(0, c).Trim().ToLowerInvariant()] = lines[i].Substring(c + 1).Trim();
            }
            return headers;
        }

        private static void WriteStatus(NetworkStream s, string status)
        {
            var b = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            try { s.Write(b, 0, b.Length); } catch { }
        }

        private static byte[] ReadExact(NetworkStream s, int count)
        {
            var buf = new byte[count];
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) throw new IOException("connection closed");
                got += n;
            }
            return buf;
        }

        private static void SendFrame(Client c, int opcode, byte[] payload)
        {
            var frame = new MemoryStream(payload.Length + 10);
            frame.WriteByte((byte)(0x80 | opcode));
            if (payload.Length < 126) frame.WriteByte((byte)payload.Length);
            else if (payload.Length <= 0xFFFF)
            {
                frame.WriteByte(126);
                frame.WriteByte((byte)(payload.Length >> 8));
                frame.WriteByte((byte)payload.Length);
            }
            else
            {
                frame.WriteByte(127);
                long len = payload.Length;
                for (int i = 7; i >= 0; i--) frame.WriteByte((byte)(len >> (8 * i)));
            }
            frame.Write(payload, 0, payload.Length);
            var bytes = frame.ToArray();
            lock (c.WriteLock) c.Stream.Write(bytes, 0, bytes.Length);
        }
    }
}
