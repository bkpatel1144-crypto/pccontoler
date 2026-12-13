using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace OfficeConnect
{
    /// <summary>Admin-side connection to one employee agent. Thread-safe: any thread may call Request/Post.</summary>
    public sealed class AgentClient : IDisposable
    {
        sealed class Pending
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public Msg Reply;
        }

        readonly SecureChannel ch;
        public readonly Msg Hello;
        public readonly string Host;
        public readonly int Port;
        readonly Dictionary<long, Pending> pending = new Dictionary<long, Pending>();
        long nextId;
        int closed;
        public event EventHandler Closed;

        AgentClient(SecureChannel ch, Msg hello, string host, int port)
        {
            this.ch = ch;
            Hello = hello;
            Host = host;
            Port = port;
            var t = new Thread(ReadLoop);
            t.IsBackground = true;
            t.Name = "AgentClient " + host;
            t.Start();
        }

        public static AgentClient Connect(string host, int port, byte[] key)
        {
            Msg hello;
            var ch = SecureChannel.Connect(host, port, key, 6000, out hello);
            return new AgentClient(ch, hello, host, port);
        }

        /// <summary>A computer on another network dialled the admin app: run the admin side of the handshake on that connection.</summary>
        public static AgentClient FromCallback(TcpClient tcp, byte[] key)
        {
            var ep = (IPEndPoint)tcp.Client.RemoteEndPoint;
            string host = ep.Address.ToString();
            Msg hello;
            var ch = SecureChannel.ConnectOn(tcp, host, key, 10000, out hello);
            return new AgentClient(ch, hello, host, ep.Port);
        }

        /// <summary>The computer's own id (stays the same when its address or network changes).</summary>
        public string AgentId { get { return Hello.Get("aid") ?? ""; } }

        public bool IsClosed { get { return closed != 0; } }
        public string Machine { get { return Hello.Get("machine") ?? Host; } }
        public string User { get { return Hello.Get("user") ?? ""; } }

        void ReadLoop()
        {
            try
            {
                while (true)
                {
                    Msg m = ch.Receive();
                    long id = m.GetLong("id", -1);
                    Pending p;
                    lock (pending)
                    {
                        if (pending.TryGetValue(id, out p)) pending.Remove(id);
                    }
                    if (p != null)
                    {
                        p.Reply = m;
                        p.Done.Set();
                    }
                }
            }
            catch { }
            finally { Close(); }
        }

        public Msg Request(Msg m, int timeoutMs = 20000)
        {
            if (IsClosed) throw new IOException("Disconnected from " + Host);
            long id = Interlocked.Increment(ref nextId);
            m.Set("id", id);
            var p = new Pending();
            lock (pending) pending[id] = p;
            try { ch.Send(m); }
            catch
            {
                lock (pending) pending.Remove(id);
                Close();
                throw new IOException("Disconnected from " + Host);
            }
            if (!p.Done.WaitOne(timeoutMs))
            {
                lock (pending) pending.Remove(id);
                throw new TimeoutException("No answer from " + Host);
            }
            if (p.Reply == null) throw new IOException("Disconnected from " + Host);
            string err = p.Reply.Get("err");
            if (err != null) throw new RemoteException(err);
            return p.Reply;
        }

        /// <summary>Fire-and-forget message (mouse and keyboard input).</summary>
        public void Post(Msg m)
        {
            if (IsClosed) return;
            try { ch.Send(m); }
            catch { Close(); }
        }

        public List<RemoteEntry> List(string path, bool asUser)
        {
            Msg r = Request(new Msg("ls").Set("path", path ?? "").Set("user", asUser), 30000);
            return RemoteEntry.Decode(r.Body);
        }

        public void Download(string remotePath, string localPath, bool asUser, Action<long, long> progress)
        {
            long off = 0, size = -1;
            string partial = localPath + ".ocpart";
            try
            {
                using (var fs = new FileStream(partial, FileMode.Create, FileAccess.Write))
                {
                    while (size < 0 || off < size)
                    {
                        Msg r = Request(new Msg("get").Set("path", remotePath).Set("off", off)
                            .Set("len", Const.ChunkSize).Set("user", asUser), 60000);
                        size = r.GetLong("size", 0);
                        if (r.Body.Length == 0 && off < size) throw new IOException("The file changed while it was being copied");
                        fs.Write(r.Body, 0, r.Body.Length);
                        off += r.Body.Length;
                        if (progress != null) progress(off, size);
                        if (size == 0) break;
                    }
                }
                if (File.Exists(localPath)) File.Delete(localPath);
                File.Move(partial, localPath);
            }
            catch
            {
                try { File.Delete(partial); } catch { }
                throw;
            }
        }

        /// <summary>Uploads a file. Returns the full path it was saved to on the employee PC.</summary>
        public string Upload(string localPath, string remotePath, bool asUser, Action<long, long> progress)
        {
            long size = new FileInfo(localPath).Length;
            long off = 0;
            string saved = remotePath;
            using (var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] buf = new byte[Const.ChunkSize];
                do
                {
                    int n = 0;
                    while (n < buf.Length)
                    {
                        int r = fs.Read(buf, n, buf.Length - n);
                        if (r <= 0) break;
                        n += r;
                    }
                    byte[] chunk = new byte[n];
                    Buffer.BlockCopy(buf, 0, chunk, 0, n);
                    bool last = off + n >= size || n == 0;
                    var m = new Msg("put").Set("path", remotePath).Set("off", off).Set("final", last).Set("user", asUser);
                    m.Body = chunk;
                    Msg reply = Request(m, 60000);
                    if (last) saved = reply.Get("saved") ?? remotePath;
                    off += n;
                    if (progress != null) progress(off, size);
                    if (last) break;
                } while (true);
            }
            return saved;
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            ch.Dispose();
            lock (pending)
            {
                foreach (var p in pending.Values) p.Done.Set();
                pending.Clear();
            }
            var h = Closed;
            if (h != null) { try { h(this, EventArgs.Empty); } catch { } }
        }

        public void Dispose() { Close(); }
    }

    /// <summary>Finds agents on the local network by UDP broadcast.</summary>
    public sealed class DiscoveryClient : IDisposable
    {
        readonly UdpClient udp;
        readonly int agentPort;
        readonly List<IPEndPoint> extraTargets = new List<IPEndPoint>();
        volatile bool disposed;
        public event Action<string, string, string, int> Found;

        public DiscoveryClient(int agentUdpPort)
        {
            agentPort = agentUdpPort;
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            udp.EnableBroadcast = true;
            var rx = new Thread(ReceiveLoop);
            rx.IsBackground = true;
            rx.Start();
            var tx = new Thread(SendLoop);
            tx.IsBackground = true;
            tx.Start();
        }

        public void AddTarget(IPEndPoint ep) { lock (extraTargets) extraTargets.Add(ep); }

        void SendLoop()
        {
            while (!disposed)
            {
                ScanNow();
                Thread.Sleep(5000);
            }
        }

        public void ScanNow()
        {
            byte[] q = Encoding.ASCII.GetBytes(DiscoveryProto.Query);
            var targets = new List<IPEndPoint>();
            targets.Add(new IPEndPoint(IPAddress.Broadcast, agentPort));
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        byte[] ip = ua.Address.GetAddressBytes();
                        byte[] mask = ua.IPv4Mask.GetAddressBytes();
                        if (mask.Length != 4 || (mask[0] == 255 && mask[1] == 255 && mask[2] == 255 && mask[3] == 255)) continue;
                        byte[] b = new byte[4];
                        for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                        targets.Add(new IPEndPoint(new IPAddress(b), agentPort));
                    }
                }
            }
            catch { }
            lock (extraTargets) targets.AddRange(extraTargets);
            foreach (var t in targets)
            {
                try { udp.Send(q, q.Length, t); } catch { }
            }
        }

        void ReceiveLoop()
        {
            while (!disposed)
            {
                try
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = udp.Receive(ref from);
                    string s = Encoding.UTF8.GetString(data);
                    if (!s.StartsWith(DiscoveryProto.ReplyPrefix, StringComparison.Ordinal)) continue;
                    string[] parts = s.Substring(DiscoveryProto.ReplyPrefix.Length).Split('|');
                    if (parts.Length < 3) continue;
                    int port;
                    if (!int.TryParse(parts[2], out port) || port <= 0 || port > 65535) continue;
                    var h = Found;
                    if (h != null) h(from.Address.ToString(), parts[0], parts[1], port);
                }
                catch (SocketException)
                {
                    // ICMP port-unreachable replies surface as exceptions on Windows; keep listening.
                    if (disposed) return;
                    Thread.Sleep(100);
                }
                catch (ObjectDisposedException) { return; }
                catch { Thread.Sleep(100); }
            }
        }

        public void Dispose()
        {
            disposed = true;
            try { udp.Close(); } catch { }
        }
    }
}
