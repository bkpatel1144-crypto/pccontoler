using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace OfficeConnect.Admin
{
    /// <summary>
    /// Computers on another Wi-Fi network (behind a second router) can't be reached from here, but they can reach this PC.
    /// They connect to the callback port and this app runs the admin side of the normal handshake on that connection.
    /// A computer's main connection goes to its card; extra ones (viewer, files) are asked for with "dial".
    /// </summary>
    sealed class CallbackServer
    {
        sealed class PendingDial
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public AgentClient Client;
            public bool Abandoned;
        }

        public static IPAddress BindAddress = IPAddress.Any;
        public static int Port = Const.CallbackPort;

        readonly MainForm main;
        readonly Dictionary<string, PendingDial> dials = new Dictionary<string, PendingDial>();
        readonly HashSet<string> wrongPasswordSeen = new HashSet<string>();
        volatile bool listening;
        volatile string problem;

        public CallbackServer(MainForm main) { this.main = main; }

        public bool Listening { get { return listening; } }
        public string Problem { get { return problem; } }

        public void Start()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = "callback listener" };
            t.Start();
        }

        void Loop()
        {
            while (true)
            {
                TcpListener listener = null;
                try
                {
                    listener = new TcpListener(BindAddress, Port);
                    listener.ExclusiveAddressUse = true;
                    listener.Start();
                    listening = true;
                    problem = null;
                    while (true)
                    {
                        TcpClient c = listener.AcceptTcpClient();
                        var t = new Thread(() => Serve(c)) { IsBackground = true, Name = "callback" };
                        t.Start();
                    }
                }
                catch (Exception ex)
                {
                    listening = false;
                    problem = ex is SocketException && ((SocketException)ex).SocketErrorCode == SocketError.AddressAlreadyInUse
                        ? "Port " + Port + " is used by another program on this PC."
                        : ex.Message;
                }
                finally
                {
                    if (listener != null) try { listener.Stop(); } catch { }
                }
                Thread.Sleep(10000);
            }
        }

        void Serve(TcpClient c)
        {
            string ip = "?";
            try
            {
                ip = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
                c.ReceiveTimeout = 10000;
                string aid, token;
                if (!Callback.ReadPreamble(c.GetStream(), out aid, out token)) { c.Close(); return; }
                byte[] key = main.Settings.Key;
                if (key == null) { c.Close(); return; }
                AgentClient client;
                try { client = AgentClient.FromCallback(c, key); }
                catch (AuthException)
                {
                    lock (wrongPasswordSeen)
                        if (wrongPasswordSeen.Add(aid))
                            main.Settings.Log.Write("A computer on another network (" + ip + ") uses a different office password");
                    return;
                }
                // It must be the computer it said it was in the first line.
                if (client.AgentId != aid) { client.Close(); return; }
                if (token == "-") { main.OnCallback(client); return; }
                PendingDial p;
                lock (dials)
                {
                    dials.TryGetValue(token, out p);
                    if (p != null && !p.Abandoned) { p.Client = client; p.Done.Set(); return; }
                }
                client.Close();
            }
            catch
            {
                try { c.Close(); } catch { }
            }
        }

        /// <summary>Asks a computer on another network for one more connection (for a viewer or file window).</summary>
        public AgentClient Dial(AgentClient via, int timeoutMs)
        {
            string token = Guid.NewGuid().ToString("N");
            var p = new PendingDial();
            lock (dials) dials[token] = p;
            bool handedOver = false;
            try
            {
                via.Request(new Msg("dial").Set("token", token));
                if (!p.Done.WaitOne(timeoutMs))
                    throw new IOException("The computer didn't open another connection in time. Try again.");
                handedOver = true;
                return p.Client;
            }
            finally
            {
                lock (dials)
                {
                    dials.Remove(token);
                    p.Abandoned = true;
                    // Arrived just after we gave up: nobody will use it.
                    if (!handedOver && p.Client != null) p.Client.Close();
                }
            }
        }
    }
}
