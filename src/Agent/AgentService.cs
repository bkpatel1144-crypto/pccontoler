using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace OfficeConnect.Agent
{
    /// <summary>
    /// Windows service (runs as SYSTEM). Keeps one helper running on the active screen session,
    /// also as SYSTEM, so a normal employee account can't close it from Task Manager.
    /// </summary>
    sealed class AgentService : ServiceBase
    {
        readonly AuditLog audit;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        volatile bool stopping;
        Thread worker;
        Process helper;
        uint helperSession = uint.MaxValue;
        int launchFailures;

        public AgentService(AuditLog audit)
        {
            this.audit = audit;
            ServiceName = Const.ServiceName;
            CanStop = true;
            CanShutdown = true;
            CanHandleSessionChangeEvent = true;
            AutoLog = true;
        }

        protected override void OnStart(string[] args)
        {
            stopping = false;
            KillStrayHelpers();
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Start();
            audit.Write("Service started");
        }

        protected override void OnStop()
        {
            stopping = true;
            wake.Set();
            KillHelper();
            audit.Write("Service stopped");
        }

        protected override void OnShutdown() { OnStop(); }

        protected override void OnSessionChange(SessionChangeDescription changeDescription) { wake.Set(); }

        void Loop()
        {
            while (!stopping)
            {
                try
                {
                    uint sid = Native.WTSGetActiveConsoleSessionId();
                    if (sid != 0xFFFFFFFF && sid != 0)
                    {
                        bool alive = helper != null && !helper.HasExited;
                        if (!alive || helperSession != sid)
                        {
                            KillHelper();
                            helper = SessionLauncher.Start(Program.ExePath, "--helper", sid);
                            helperSession = sid;
                            launchFailures = 0;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (launchFailures++ < 5) audit.Write("Service could not start the screen helper: " + ex.Message);
                }
                wake.WaitOne(3000);
            }
        }

        void KillHelper()
        {
            try
            {
                if (helper != null && !helper.HasExited) { helper.Kill(); helper.WaitForExit(3000); }
            }
            catch { }
            helper = null;
        }

        /// <summary>Helpers left over from an earlier service run (SYSTEM-owned, in a user session).</summary>
        public static void KillStrayHelpers()
        {
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Program.ExePath)))
            {
                try
                {
                    if (p.Id == me || p.SessionId == 0) continue;
                    if (IsSystemProcess(p)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        static bool IsSystemProcess(Process p)
        {
            IntPtr h = Native.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, p.Id);
            if (h == IntPtr.Zero) return false;
            try
            {
                IntPtr tok;
                if (!Native.OpenProcessToken(h, 0x0008 /* TOKEN_QUERY */, out tok)) return false;
                try
                {
                    using (var wi = new WindowsIdentity(tok)) return wi.IsSystem;
                }
                finally { Native.CloseHandle(tok); }
            }
            finally { Native.CloseHandle(h); }
        }
    }

    static class SessionLauncher
    {
        /// <summary>Starts this exe as SYSTEM on the given user session's desktop.</summary>
        public static Process Start(string exe, string args, uint sessionId)
        {
            IntPtr token = IntPtr.Zero, dup = IntPtr.Zero, env = IntPtr.Zero;
            try
            {
                if (!Native.OpenProcessToken(Native.GetCurrentProcess(), 0xF01FF /* TOKEN_ALL_ACCESS */, out token))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                if (!Native.DuplicateTokenEx(token, 0x02000000 /* MAXIMUM_ALLOWED */, IntPtr.Zero, 2 /* Impersonation */, 1 /* Primary */, out dup))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                if (!Native.SetTokenInformation(dup, 12 /* TokenSessionId */, ref sessionId, 4))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Native.CreateEnvironmentBlock(out env, dup, false);

                var si = new Native.STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
                si.lpDesktop = @"winsta0\default";
                Native.PROCESS_INFORMATION pi;
                var cmd = new StringBuilder("\"" + exe + "\" " + args);
                uint flags = 0x00000400 /* UNICODE_ENVIRONMENT */ | 0x08000000 /* NO_WINDOW */;
                if (!Native.CreateProcessAsUser(dup, null, cmd, IntPtr.Zero, IntPtr.Zero, false, flags, env,
                        Path.GetDirectoryName(exe), ref si, out pi))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Native.CloseHandle(pi.hThread);
                Process p = Process.GetProcessById(pi.dwProcessId);
                IntPtr keepHandle = p.Handle; // Process keeps its own handle, so HasExited stays reliable
                Native.CloseHandle(pi.hProcess);
                return p;
            }
            finally
            {
                if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env);
                if (dup != IntPtr.Zero) Native.CloseHandle(dup);
                if (token != IntPtr.Zero) Native.CloseHandle(token);
            }
        }
    }
}
