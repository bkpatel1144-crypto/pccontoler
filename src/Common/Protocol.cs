using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace OfficeConnect
{
    public static class Const
    {
        public const string Product = "OfficeSight";
        public const string LegacyProduct = "HCL Office Connect";
        public const string Version = "1.4.0";
        public const int TcpPort = 47810;
        public const int UdpPort = 47811;
        /// <summary>The admin app listens here for computers on other Wi-Fi networks, which connect out to it.</summary>
        public const int CallbackPort = 47812;
        public const int MaxFrame = 32 * 1024 * 1024;
        public const int MaxHandshakeFrame = 64 * 1024;
        public const int ChunkSize = 1024 * 1024;
        /// <summary>Widest screen picture an agent sends while no viewing notice is showing (the admin's small preview).</summary>
        public const int PreviewMaxWidth = 640;
        /// <summary>Shortest office password the admin apps accept for a new password (agents still accept older 8-character ones).</summary>
        public const int MinNewPasswordLength = 12;
        public const string ServiceName = "OfficeSight";
        public const string LegacyServiceName = "HCLOfficeConnect";
        public const string Website = "https://officesight-app.web.app";
        public const string FromAdminFolder = "From Admin";
        public const string OutboxFolder = "Send to Admin";
    }

    /// <summary>One protocol message: a set of text fields plus an optional binary body.</summary>
    public sealed class Msg
    {
        public readonly Dictionary<string, string> H = new Dictionary<string, string>(StringComparer.Ordinal);
        public byte[] Body = new byte[0];

        public Msg() { }
        public Msg(string op) { H["op"] = op; }

        public string Op { get { return Get("op") ?? ""; } }

        public string Get(string key)
        {
            string v;
            return H.TryGetValue(key, out v) ? v : null;
        }

        public long GetLong(string key, long def)
        {
            long v;
            return long.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        public int GetInt(string key, int def)
        {
            long v = GetLong(key, def);
            if (v > int.MaxValue) return int.MaxValue;
            if (v < int.MinValue) return int.MinValue;
            return (int)v;
        }

        public double GetDouble(string key, double def)
        {
            double v;
            return double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        public bool GetBool(string key) { return Get(key) == "1"; }

        public Msg Set(string key, object value)
        {
            if (value is bool) H[key] = (bool)value ? "1" : "0";
            else H[key] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return this;
        }

        public byte[] ToBytes()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(H.Count);
                foreach (var kv in H)
                {
                    w.Write(kv.Key);
                    w.Write(kv.Value ?? "");
                }
                w.Write(Body.Length);
                w.Write(Body);
                w.Flush();
                return ms.ToArray();
            }
        }

        public static Msg FromBytes(byte[] data)
        {
            using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
            {
                var m = new Msg();
                int n = r.ReadInt32();
                if (n < 0 || n > 1000) throw new InvalidDataException("Bad message");
                for (int i = 0; i < n; i++)
                {
                    string k = r.ReadString();
                    m.H[k] = r.ReadString();
                }
                int len = r.ReadInt32();
                if (len < 0 || len > data.Length) throw new InvalidDataException("Bad message");
                m.Body = r.ReadBytes(len);
                return m;
            }
        }
    }

    public class AuthException : Exception
    {
        public AuthException(string message) : base(message) { }
    }

    public class RemoteException : Exception
    {
        public RemoteException(string message) : base(message) { }
    }

    public static class CryptoUtil
    {
        static readonly byte[] Salt = Encoding.UTF8.GetBytes("HCL-OfficeConnect/v1/office-password");
        public const int Iterations = 200000;
        static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();

        /// <summary>PBKDF2-HMAC-SHA256 (one 32-byte block) of the office password.</summary>
        public static byte[] DeriveKey(string password)
        {
            byte[] pw = Encoding.UTF8.GetBytes(password);
            using (var hmac = new HMACSHA256(pw))
            {
                byte[] block = new byte[Salt.Length + 4];
                Buffer.BlockCopy(Salt, 0, block, 0, Salt.Length);
                block[block.Length - 1] = 1;
                byte[] u = hmac.ComputeHash(block);
                byte[] t = (byte[])u.Clone();
                for (int i = 1; i < Iterations; i++)
                {
                    u = hmac.ComputeHash(u);
                    for (int j = 0; j < t.Length; j++) t[j] ^= u[j];
                }
                return t;
            }
        }

        public static byte[] Hmac(byte[] key, params byte[][] parts)
        {
            using (var h = new HMACSHA256(key))
            {
                foreach (var p in parts) h.TransformBlock(p, 0, p.Length, null, 0);
                h.TransformFinalBlock(new byte[0], 0, 0);
                return h.Hash;
            }
        }

        public static byte[] RandomBytes(int n)
        {
            var b = new byte[n];
            lock (Rng) Rng.GetBytes(b);
            return b;
        }

        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }
    }

    /// <summary>
    /// Encrypted, authenticated TCP channel keyed by the shared office password.
    /// Both sides send fresh random nonces; per-direction AES-256-CBC and HMAC-SHA256 keys are derived
    /// from the password key and both nonces. Every frame is encrypt-then-MAC with a sequence number,
    /// so a party without the password can neither read, forge, replay nor reorder messages.
    /// </summary>
    public sealed class SecureChannel : IDisposable
    {
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("OCv1");
        readonly TcpClient tcp;
        readonly NetworkStream stream;
        byte[] sendEnc, sendMac, recvEnc, recvMac;
        long sendSeq, recvSeq;
        int maxFrame = Const.MaxHandshakeFrame;
        readonly object sendLock = new object();
        readonly object recvLock = new object();
        public readonly string RemoteAddress;

        SecureChannel(TcpClient tcp)
        {
            this.tcp = tcp;
            tcp.NoDelay = true;
            stream = tcp.GetStream();
            RemoteAddress = ((IPEndPoint)tcp.Client.RemoteEndPoint).Address.ToString();
        }

        public static SecureChannel Connect(string host, int port, byte[] key, int timeoutMs, out Msg hello)
        {
            var tcp = new TcpClient();
            try
            {
                var ar = tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
                    throw new TimeoutException("Could not reach " + host);
                tcp.EndConnect(ar);
            }
            catch { tcp.Close(); throw; }
            return ConnectOn(tcp, host, key, timeoutMs, out hello);
        }

        /// <summary>
        /// Client side of the handshake on a connection that is already open. Used for computers on another network,
        /// which dial the admin app: the TCP direction is reversed but the admin still proves the office password first.
        /// </summary>
        public static SecureChannel ConnectOn(TcpClient tcp, string host, byte[] key, int timeoutMs, out Msg hello)
        {
            try
            {
                tcp.ReceiveTimeout = timeoutMs;
                tcp.SendTimeout = timeoutMs;
                var ch = new SecureChannel(tcp);
                byte[] cn = CryptoUtil.RandomBytes(32);
                ch.WriteRaw(Concat(Magic, cn));
                byte[] resp = ch.ReadExact(36);
                CheckMagic(resp);
                byte[] sn = Slice(resp, 4, 32);
                ch.DeriveKeys(key, cn, sn, true);
                ch.Send(new Msg("auth").Set("v", Const.Version));
                Msg first;
                try { first = ch.Receive(); }
                // Updated agents close the connection on a wrong password; older ones answer with a frame we can't verify.
                catch (CryptographicException) { throw new AuthException("Wrong office password for " + host); }
                catch (EndOfStreamException) { throw new AuthException("Wrong office password for " + host + " (or it refused the connection)"); }
                catch (IOException) { throw new AuthException("Wrong office password for " + host + " (or it refused the connection)"); }
                if (first.Op != "hello") throw new AuthException("Connection refused by " + host);
                hello = first;
                ch.maxFrame = Const.MaxFrame;
                tcp.ReceiveTimeout = 0;
                tcp.SendTimeout = 60000;
                return ch;
            }
            catch (EndOfStreamException)
            {
                tcp.Close();
                throw new IOException("Connection closed by " + host);
            }
            catch
            {
                tcp.Close();
                throw;
            }
        }

        /// <summary>Server side of the handshake. Throws AuthException if the client has the wrong password.</summary>
        public static SecureChannel Accept(TcpClient tcp, byte[] key)
        {
            tcp.ReceiveTimeout = 10000;
            tcp.SendTimeout = 15000;
            var ch = new SecureChannel(tcp);
            byte[] first = ch.ReadExact(36);
            CheckMagic(first);
            byte[] cn = Slice(first, 4, 32);
            byte[] sn = CryptoUtil.RandomBytes(32);
            ch.WriteRaw(Concat(Magic, sn));
            ch.DeriveKeys(key, cn, sn, false);
            Msg auth;
            try { auth = ch.Receive(); }
            catch (CryptographicException)
            {
                // Just close. Never answer an unproven peer with anything sealed under the office key: such a frame
                // would let whoever connected test password guesses offline.
                throw new AuthException("Wrong password");
            }
            if (auth.Op != "auth") throw new AuthException("Bad handshake");
            ch.maxFrame = Const.MaxFrame;
            tcp.ReceiveTimeout = 90000;
            tcp.SendTimeout = 60000;
            return ch;
        }

        void DeriveKeys(byte[] key, byte[] cn, byte[] sn, bool isClient)
        {
            byte[] c2sE = CryptoUtil.Hmac(key, Ascii("c2s-enc"), cn, sn);
            byte[] c2sM = CryptoUtil.Hmac(key, Ascii("c2s-mac"), cn, sn);
            byte[] s2cE = CryptoUtil.Hmac(key, Ascii("s2c-enc"), cn, sn);
            byte[] s2cM = CryptoUtil.Hmac(key, Ascii("s2c-mac"), cn, sn);
            if (isClient) { sendEnc = c2sE; sendMac = c2sM; recvEnc = s2cE; recvMac = s2cM; }
            else { sendEnc = s2cE; sendMac = s2cM; recvEnc = c2sE; recvMac = c2sM; }
        }

        public void Send(Msg m)
        {
            byte[] pt = m.ToBytes();
            lock (sendLock)
            {
                byte[] iv = CryptoUtil.RandomBytes(16);
                byte[] ct;
                using (var aes = Aes.Create())
                {
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = sendEnc;
                    aes.IV = iv;
                    using (var e = aes.CreateEncryptor()) ct = e.TransformFinalBlock(pt, 0, pt.Length);
                }
                byte[] mac = CryptoUtil.Hmac(sendMac, BitConverter.GetBytes(sendSeq), iv, ct);
                sendSeq++;
                int len = 16 + ct.Length + 32;
                byte[] frame = new byte[4 + len];
                Buffer.BlockCopy(BitConverter.GetBytes(len), 0, frame, 0, 4);
                Buffer.BlockCopy(iv, 0, frame, 4, 16);
                Buffer.BlockCopy(ct, 0, frame, 20, ct.Length);
                Buffer.BlockCopy(mac, 0, frame, 20 + ct.Length, 32);
                stream.Write(frame, 0, frame.Length);
            }
        }

        public Msg Receive()
        {
            lock (recvLock)
            {
                int len = BitConverter.ToInt32(ReadExact(4), 0);
                if (len < 16 + 16 + 32 || len > maxFrame || (len - 48) % 16 != 0)
                    throw new CryptographicException("Bad frame");
                byte[] buf = ReadExact(len);
                byte[] iv = Slice(buf, 0, 16);
                byte[] ct = Slice(buf, 16, len - 48);
                byte[] mac = Slice(buf, len - 32, 32);
                byte[] expect = CryptoUtil.Hmac(recvMac, BitConverter.GetBytes(recvSeq), iv, ct);
                if (!CryptoUtil.FixedTimeEquals(mac, expect))
                    throw new CryptographicException("Message authentication failed");
                recvSeq++;
                byte[] pt;
                using (var aes = Aes.Create())
                {
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = recvEnc;
                    aes.IV = iv;
                    using (var d = aes.CreateDecryptor()) pt = d.TransformFinalBlock(ct, 0, ct.Length);
                }
                return Msg.FromBytes(pt);
            }
        }

        void WriteRaw(byte[] b) { stream.Write(b, 0, b.Length); }

        byte[] ReadExact(int n)
        {
            byte[] b = new byte[n];
            int got = 0;
            while (got < n)
            {
                int r = stream.Read(b, got, n - got);
                if (r <= 0) throw new EndOfStreamException("Connection closed");
                got += r;
            }
            return b;
        }

        static void CheckMagic(byte[] b)
        {
            for (int i = 0; i < 4; i++)
                if (b[i] != Magic[i]) throw new IOException("Not an OfficeSight agent");
        }

        static byte[] Ascii(string s) { return Encoding.ASCII.GetBytes(s); }

        static byte[] Concat(byte[] a, byte[] b)
        {
            var r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        static byte[] Slice(byte[] a, int off, int len)
        {
            var r = new byte[len];
            Buffer.BlockCopy(a, off, r, 0, len);
            return r;
        }

        public void Dispose()
        {
            try { tcp.Close(); } catch { }
        }
    }

    public sealed class RemoteEntry
    {
        public string Name;
        public bool IsDir;
        public long Size;
        public DateTime Modified;

        public static byte[] Encode(List<RemoteEntry> list)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(list.Count);
                foreach (var e in list)
                {
                    w.Write(e.Name ?? "");
                    w.Write(e.IsDir);
                    w.Write(e.Size);
                    w.Write(e.Modified.Ticks);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static List<RemoteEntry> Decode(byte[] data)
        {
            var list = new List<RemoteEntry>();
            using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
            {
                int n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    var e = new RemoteEntry();
                    e.Name = r.ReadString();
                    e.IsDir = r.ReadBoolean();
                    e.Size = r.ReadInt64();
                    long ticks = r.ReadInt64();
                    e.Modified = ticks > 0 && ticks < DateTime.MaxValue.Ticks ? new DateTime(ticks) : DateTime.MinValue;
                    list.Add(e);
                }
            }
            return list;
        }
    }

    public static class DiscoveryProto
    {
        public const string Query = "OCDISCOVER1";
        public const string ReplyPrefix = "OCAGENT1|";
    }

    public sealed class AuditLog
    {
        readonly string path;
        readonly object gate = new object();

        public AuditLog(string path)
        {
            this.path = path;
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)); } catch { }
        }

        public string FilePath { get { return path; } }

        public void Write(string text)
        {
            lock (gate)
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 5 * 1024 * 1024)
                    {
                        string old = path + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text + Environment.NewLine);
                }
                catch { }
            }
        }
    }
}
