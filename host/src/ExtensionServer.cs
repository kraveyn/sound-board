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
    /// A deliberately small WebSocket server on 127.0.0.1 for the browser connector. It only accepts connections whose
    /// Origin is a browser extension, and only listens to a connector that proves it was paired (see Pairing.cs): until
    /// then a socket waits in a small pool of its own (4 at most, 2 s, 4 KB frames), so sockets that never prove
    /// anything can't keep a paired connector out: a 5th arrival pushes out the socket that has got least far (no
    /// request yet before no proof yet), the oldest of those. Anything else is closed with 4001; there is no unpaired way in.
    /// </summary>
    internal sealed class ExtensionServer
    {
        public static readonly int[] Ports = { 47731, 47732, 47733, 47734 };
        private const int MaxMessage = 4 * 1024 * 1024;   // a paired connector's tab list, icons included
        private const int MaxRequest = 16384;              // the HTTP upgrade request
        public const int MaxPendingFrame = 4096;           // before a connector has proved itself
        public const int MaxPending = 4;
        public const int HandshakeMs = 2000;
        public const int CloseUnpaired = 4001;             // the connector knows this code (browser-extension/background.js)
        public const int CloseReplaced = 4002;             // the same browser connected again

        private sealed class Client
        {
            public int Id;
            public TcpClient Tcp;
            public NetworkStream Stream;
            public readonly object WriteLock = new object();
            public string ClientId;     // once it has proved itself
            public int Stage;           // under _gate: 0 connected, 1 upgraded and challenged, 2 its first message arrived
            public bool Upgraded;       // the WebSocket handshake is done, so close frames can be sent
            public bool Authed, Closed; // both under _gate
            public Timer Deadline;
        }

        private readonly Pairing _pairing;
        private TcpListener _listener;
        private volatile bool _running;
        private int _nextId;
        private readonly LinkedList<Client> _pending = new LinkedList<Client>();                // oldest first
        private readonly Dictionary<int, Client> _clients = new Dictionary<int, Client>();      // proved, by connection id
        private readonly Dictionary<string, Client> _byClientId = new Dictionary<string, Client>(StringComparer.Ordinal);
        private readonly object _gate = new object();
        private DateTime _refusalLoggedAt = DateTime.MinValue;
        private int _refusalsUnlogged;

        public int Port { get; private set; }
        /// <summary>A paired connector proved itself: its connection id and pairing id.</summary>
        public event Action<int, string> Connected;
        public event Action<int> Disconnected;
        public event Action<int, string> MessageReceived;
        /// <summary>A connector that isn't paired (or no longer) knocked: the browser it named, if one we know, else null.</summary>
        public event Action<string, string> Refused;   // (pairing id it gave, or null; browser name, or null)

        public ExtensionServer(Pairing pairing)
        {
            _pairing = pairing;
        }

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
            var all = new List<Client>();
            lock (_gate)
            {
                all.AddRange(_pending);
                all.AddRange(_clients.Values);
                foreach (var c in all) c.Closed = true;
            }
            foreach (var c in all) Close(c, 1001);   // going away
        }

        public void Send(int id, string text)
        {
            Client c;
            lock (_gate) _clients.TryGetValue(id, out c);
            if (c == null) return;
            try { SendFrame(c, 0x1, Encoding.UTF8.GetBytes(text)); }
            catch { try { c.Tcp.Close(); } catch { } }
        }

        /// <summary>A browser was forgotten in the widget: its connection ends now.</summary>
        public void Drop(string clientId)
        {
            Client c;
            lock (_gate)
            {
                if (!_byClientId.TryGetValue(clientId, out c) || c.Closed) return;
                c.Closed = true;
            }
            Close(c, CloseUnpaired);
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
            var client = new Client { Id = Interlocked.Increment(ref _nextId), Tcp = tcp };
            try
            {
                // before it joins the waiting pool, where another arrival may push it out (and close it) at any time
                tcp.NoDelay = true;
                client.Stream = tcp.GetStream();
            }
            catch
            {
                try { tcp.Close(); } catch { }
                return;
            }
            Client evicted = null;
            lock (_gate)
            {
                // a 5th socket that hasn't proved anything pushes one out: the one that got least far, the oldest of those
                if (_pending.Count >= MaxPending)
                {
                    LinkedListNode<Client> pick = null;
                    for (var n = _pending.First; n != null; n = n.Next)
                        if (pick == null || n.Value.Stage < pick.Value.Stage) pick = n;
                    _pending.Remove(pick);
                    if (!pick.Value.Closed) { pick.Value.Closed = true; evicted = pick.Value; }
                }
                _pending.AddLast(client);
            }
            if (evicted != null) Close(evicted, CloseUnpaired);
            client.Deadline = new Timer(_ => Expire(client), null, HandshakeMs, Timeout.Infinite);

            bool announced = false;
            try
            {
                var s = client.Stream;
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
                    WriteStatus(s, "403 Forbidden");
                    return;
                }

                string accept;
                using (var sha = SHA1.Create())
                    accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                var reply = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
                lock (client.WriteLock) { s.Write(reply, 0, reply.Length); client.Upgraded = true; }
                lock (_gate) client.Stage = 1;

                string nonceS = PairCrypto.Hex(PairCrypto.RandomBytes(PairCrypto.NonceBytes));
                SendText(client, new Dictionary<string, object> { { "type", "auth" }, { "nonce", nonceS } });
                string clientId = Handshake(client, s, nonceS);
                if (clientId == null) return;

                Client replaced = null;
                lock (_gate)
                {
                    if (client.Closed) return;          // its two seconds ran out meanwhile
                    _pending.Remove(client);
                    client.Authed = true;
                    client.ClientId = clientId;
                    if (_byClientId.TryGetValue(clientId, out replaced) && !replaced.Closed) replaced.Closed = true;
                    else replaced = null;
                    _byClientId[clientId] = client;
                    _clients[client.Id] = client;
                }
                client.Deadline.Dispose();
                if (replaced != null) Close(replaced, CloseReplaced);
                announced = true;
                var onConnected = Connected;
                if (onConnected != null) onConnected(client.Id, clientId);

                var message = new MemoryStream();
                int messageOpcode = 0;
                while (_running)
                {
                    var f = ReadFrame(s, MaxMessage);
                    if (f == null) break;
                    if (f.Opcode == 0x8) { Close(client, 1000); break; }
                    if (f.Opcode == 0x9) { SendFrame(client, 0xA, f.Payload); continue; }
                    if (f.Opcode == 0xA) continue;
                    if (f.Opcode == 0x1 || f.Opcode == 0x2) { message.SetLength(0); messageOpcode = f.Opcode; }
                    else if (f.Opcode != 0x0) continue;

                    message.Write(f.Payload, 0, f.Payload.Length);
                    if (message.Length > MaxMessage) break;
                    if (f.Fin)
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
            catch (InvalidOperationException) { }
            catch (Exception ex) { Log.Write("extension client error: " + ex.GetType().Name); }
            finally
            {
                lock (_gate)
                {
                    _pending.Remove(client);
                    client.Closed = true;
                    if (client.Authed)
                    {
                        _clients.Remove(client.Id);
                        Client now;
                        if (client.ClientId != null && _byClientId.TryGetValue(client.ClientId, out now) && now == client) _byClientId.Remove(client.ClientId);
                    }
                }
                try { client.Deadline.Dispose(); } catch { }
                if (announced)
                {
                    var onDisconnected = Disconnected;
                    if (onDisconnected != null) onDisconnected(client.Id);
                }
                try { tcp.Close(); } catch { }
            }
        }

        /// <summary>
        /// The first message decides: a paired connector proving itself (returns its pairing id), or a connector pairing
        /// with the code shown in the widget (then this socket closes, and the connector comes back to prove itself).
        /// Anything else, an old connector's hello included, is closed with 4001.
        /// </summary>
        private string Handshake(Client c, NetworkStream s, string nonceS)
        {
            string first = ReadMessage(s);
            if (first != null) lock (_gate) c.Stage = 2;
            var msg = ParseSmall(first);
            string type = Text(msg, "type");
            string browser = Pairing.KnownBrowser(Text(msg, "browser"));
            string clientId = Text(msg, "clientId");
            string nonceC = Text(msg, "nonce");

            if (type == "auth")
            {
                byte[] mac = PairCrypto.FromHex(Text(msg, "mac"), PairCrypto.MacBytes);
                byte[] key = PairCrypto.IsHex(clientId, PairCrypto.ClientIdBytes) && PairCrypto.IsHex(nonceC, PairCrypto.NonceBytes) && mac != null
                    ? _pairing.KeyOf(clientId) : null;
                if (key == null) { Refuse(c, browser, "isn't paired", PairCrypto.IsHex(clientId, PairCrypto.ClientIdBytes) ? clientId : null); return null; }
                try
                {
                    if (!PairCrypto.FixedTimeEquals(PairCrypto.Mac(key, PairCrypto.AuthC2S, Port, clientId, nonceS, nonceC), mac))
                    {
                        Refuse(c, browser, "failed its proof", clientId);
                        return null;
                    }
                    var macS = PairCrypto.Mac(key, PairCrypto.AuthS2C, Port, clientId, nonceS, nonceC);
                    SendText(c, new Dictionary<string, object> { { "type", "auth_ok" }, { "mac", PairCrypto.Hex(macS) } });
                    return clientId;
                }
                finally { Array.Clear(key, 0, key.Length); }
            }

            if (type == "pair_init" && PairCrypto.IsHex(clientId, PairCrypto.ClientIdBytes) && PairCrypto.IsHex(nonceC, PairCrypto.NonceBytes))
            {
                byte[] code = _pairing.BeginAttempt();
                if (code == null) { MarkClosed(c); Close(c, CloseUnpaired); return null; }    // no code is waiting, or its tries are used up
                bool paired = false;
                try
                {
                    var macS = PairCrypto.Mac(code, PairCrypto.PairS2C, Port, clientId, nonceS, nonceC);
                    SendText(c, new Dictionary<string, object> { { "type", "pair_challenge" }, { "mac", PairCrypto.Hex(macS) } });
                    var confirm = ParseSmall(ReadMessage(s));
                    byte[] macC = Text(confirm, "type") == "pair_confirm" ? PairCrypto.FromHex(Text(confirm, "mac"), PairCrypto.MacBytes) : null;
                    if (macC != null && PairCrypto.FixedTimeEquals(PairCrypto.Mac(code, PairCrypto.PairC2S, Port, clientId, nonceS, nonceC), macC))
                    {
                        string replaces = Text(confirm, "replaces");
                        if (!PairCrypto.IsHex(replaces, PairCrypto.ClientIdBytes)) replaces = null;
                        byte[] key = PairCrypto.DeriveKey(code, nonceS, nonceC, clientId);
                        paired = _pairing.Complete(code, clientId, key, browser, replaces);
                        Array.Clear(key, 0, key.Length);
                        SendText(c, new Dictionary<string, object> { { "type", paired ? "pair_ok" : "pair_failed" } });
                        if (paired) Log.Write("paired a browser connector (" + (browser ?? "browser") + ")");
                    }
                }
                finally
                {
                    if (!paired) _pairing.Failed(code);
                    Array.Clear(code, 0, code.Length);
                }
                MarkClosed(c);
                Close(c, paired ? 1000 : CloseUnpaired);
                return null;
            }

            Refuse(c, browser, type == "hello" ? "is an older connector, or isn't paired" : "didn't prove itself", null);
            return null;
        }

        private void Refuse(Client c, string browser, string why, string clientId)
        {
            var onRefused = Refused;
            if (onRefused != null) onRefused(clientId, browser);
            bool log = false;
            int more = 0;
            lock (_gate)
            {
                if ((DateTime.UtcNow - _refusalLoggedAt).TotalSeconds >= 60) { log = true; more = _refusalsUnlogged; _refusalsUnlogged = 0; _refusalLoggedAt = DateTime.UtcNow; }
                else _refusalsUnlogged++;
            }
            if (log) Log.Write("extension server: refused a connector that " + why + (browser != null ? " (" + browser + ")" : "") + (more > 0 ? "; " + more + " more refused before" : ""));
            MarkClosed(c);
            Close(c, CloseUnpaired);
        }

        /// <summary>Two seconds after it arrived, a socket that hasn't proved itself is closed.</summary>
        private void Expire(Client c)
        {
            lock (_gate)
            {
                if (c.Authed || c.Closed) return;
                c.Closed = true;
                _pending.Remove(c);
            }
            Close(c, CloseUnpaired);
        }

        private void MarkClosed(Client c)
        {
            lock (_gate) c.Closed = true;
        }

        /// <summary>Sends a close frame with this code (once the WebSocket is up) and ends the connection.</summary>
        private static void Close(Client c, int code)
        {
            try
            {
                if (c.Upgraded && c.Stream != null)
                    SendFrame(c, 0x8, new[] { (byte)(code >> 8), (byte)code });
            }
            catch { }
            try { c.Tcp.Close(); } catch { }
        }

        private static string Text(Dictionary<string, object> d, string key)
        {
            return Json.Get(d, key) as string;
        }

        private static Dictionary<string, object> ParseSmall(string text)
        {
            if (text == null) return null;
            try { return Json.ParseObject(text); } catch { return null; }
        }

        /// <summary>One text message of at most 4 KB, before the connector has proved itself; null for anything else.</summary>
        private static string ReadMessage(NetworkStream s)
        {
            var message = new MemoryStream();
            while (true)
            {
                var f = ReadFrame(s, MaxPendingFrame);
                if (f == null || f.Opcode == 0x8 || f.Opcode == 0x2) return null;
                if (f.Opcode == 0x9 || f.Opcode == 0xA) continue;
                if (f.Opcode == 0x1) message.SetLength(0);
                else if (f.Opcode != 0x0) return null;
                message.Write(f.Payload, 0, f.Payload.Length);
                if (message.Length > MaxPendingFrame) return null;
                if (f.Fin) return Encoding.UTF8.GetString(message.ToArray());
            }
        }

        private sealed class Frame
        {
            public bool Fin;
            public int Opcode;
            public byte[] Payload;
        }

        /// <summary>The next frame, unmasked; null when the connection ends or the frame is longer than max.</summary>
        private static Frame ReadFrame(NetworkStream s, int max)
        {
            int b0 = s.ReadByte();
            if (b0 < 0) return null;
            int b1 = s.ReadByte();
            if (b1 < 0) return null;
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
            if (len < 0 || len > max) return null;
            byte[] mask = masked ? ReadExact(s, 4) : null;
            byte[] payload = ReadExact(s, (int)len);
            if (mask != null) for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];
            return new Frame { Fin = (b0 & 0x80) != 0, Opcode = b0 & 0x0F, Payload = payload };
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
            while (true)
            {
                if (buf.Count >= MaxRequest) return null;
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

        private static void SendText(Client c, Dictionary<string, object> msg)
        {
            SendFrame(c, 0x1, Encoding.UTF8.GetBytes(Json.Stringify(msg)));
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
