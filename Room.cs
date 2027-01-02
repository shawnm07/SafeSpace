// The private desktop: a separate Windows desktop that apps on the normal desktop can't screenshot, hook or open.
//
//  Controller (admin, no window)  creates the desktop, shows it, and always brings the normal one back.
//  Rescue (Rescue.cs)             brings the normal desktop back if the controller can't.
//  Bar (admin rights removed)     runs on the private desktop and opens KeePassXC, Excel and so on.
//
// Both keep Windows' "high" integrity level, and the desktop is marked the same way. Ordinary programs run at
// "medium", so Windows refuses when they try to open the desktop or read the memory of anything on it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SafeSpace
{
    static class Room
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SECURITY_ATTRIBUTES
        {
            public int len;
            public IntPtr sd;
            public int inherit;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SID_AND_ATTRIBUTES
        {
            public IntPtr sid;
            public uint attr;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateDesktop(string n, IntPtr dev, IntPtr mode, uint flags, uint access,
            ref SECURITY_ATTRIBUTES sa);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr OpenDesktop(string n, uint flags, bool inherit, uint access);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SwitchDesktop(IntPtr h);
        [DllImport("user32.dll")]
        public static extern bool CloseDesktop(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr h, int i, StringBuilder s, int len, out int need);
        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr h);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string s, int rev, out IntPtr sd,
            IntPtr len);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetSecurityDescriptorDacl(IntPtr sd, out bool present, out IntPtr dacl, out bool def);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ConvertStringSidToSid(string s, out IntPtr sid);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr t);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool CreateRestrictedToken(IntPtr t, uint flags, int nd, SID_AND_ATTRIBUTES[] d, int np, IntPtr p,
            int nr, IntPtr r, out IntPtr res);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetTokenInformation(IntPtr t, int cls, ref IntPtr v, int len);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessAsUser(IntPtr t, string app, StringBuilder cmd, IntPtr pa, IntPtr ta,
            bool inherit, uint flags, IntPtr env, string dir, ref Native.STARTUPINFO si,
            out Native.PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr sa, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [StructLayout(LayoutKind.Sequential)]
        struct JobPort
        {
            public IntPtr key, port;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateIoCompletionPort(IntPtr file, IntPtr port, IntPtr key, uint threads);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetQueuedCompletionStatus(IntPtr port, out uint msg, out IntPtr key,
            out IntPtr value, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int cls, ref JobPort p, int len);
        [DllImport("kernel32.dll")]
        static extern bool TerminateJobObject(IntPtr job, uint code);
        [DllImport("kernel32.dll")]
        static extern bool QueryInformationJobObject(IntPtr job, int cls, IntPtr buf, int len, IntPtr ret);
        [DllImport("kernel32.dll")]
        static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")]
        static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll")]
        static extern bool TerminateProcess(IntPtr h, uint code);
        public const int Ok = 0, Failed = 2, WrongUser = 3, AlreadyOpen = 4, GaveUp = 5, Alarm = 6, NoNet = 7,
            NoScreen = 10;
        static Exception Err(string what)
        {
            return new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), what);
        }

        static bool Switch(IntPtr h)
        {
            return SwitchDesktop(h);
        }

        // name of the desktop on screen, or "" when Windows won't say (lock screen, UAC)
        public static string InputDesktop()
        {
            IntPtr h = OpenInputDesktop(0, false, 1);
            if (h == IntPtr.Zero)
                return "";
            try
            {
                int n;
                var sb = new StringBuilder(256);
                return GetUserObjectInformation(h, 2, sb, 512, out n) ? sb.ToString() : "";
            }
            finally
            {
                CloseDesktop(h);
            }
        }

        public static bool ShowNormal()
        {
            IntPtr h = OpenDesktop("Default", 0, false, 0x101);
            if (h == IntPtr.Zero)
                return false;
            try
            {
                return Switch(h);
            }
            finally
            {
                CloseDesktop(h);
            }
        }

        // Environment settings that make Windows or an app load extra code. Malware can plant them without admin
        // rights.
        static readonly System.Text.RegularExpressions.Regex Loader =
            new System.Text.RegularExpressions.Regex(
            @"^(COR_|CORECLR_|COMPLUS_|DOTNET_|QT_|ELECTRON_|NODE_|PYTHON|_?JAVA_|JDK_JAVA|OPENSSL_"
            + @"|APPDOMAIN_MANAGER_|SSLKEYLOGFILE|__COMPAT_LAYER|VSTO_)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // only the ones that could load code into SafeSpace itself while it has admin rights
        public static List<string> Planted()
        {
            var res = new List<string>();
            foreach (var key in new[]
            {
                "Environment",
                "Volatile Environment"
            }

            )
                using (var k = Registry.CurrentUser.OpenSubKey(key))
                    if (k != null)
                        res.AddRange(k.GetValueNames().Where(IsPlant));
            res.AddRange(Drive.PlantedFiles(Drive.Folder));
            return res.Distinct().ToList();
        }

        public static bool IsPlant(string n)
        {
            return n.StartsWith("COR_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("COMPLUS_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("DOTNET_STARTUP", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("APPDOMAIN_MANAGER_", StringComparison.OrdinalIgnoreCase);
        }

        // the private desktop and its apps start without them, and look for programs only in Windows' own folders
        public static void CleanEnvironment()
        {
            foreach (string n in Environment.GetEnvironmentVariables().Keys.Cast<string>().ToList())
                if (Loader.IsMatch(n))
                    Environment.SetEnvironmentVariable(n, null);
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            Environment.SetEnvironmentVariable("PATH", sys + ";" + Path.GetDirectoryName(sys) + ";" + sys + "\\Wbem");
        }

        [DllImport("kernel32.dll")]
        public static extern uint SetErrorMode(uint m);
        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")]
        public static extern int CountClipboardFormats();
        [DllImport("user32.dll")]
        public static extern bool ShowWindowAsync(IntPtr h, int how);
        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out System.Drawing.Point p);
        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr h);
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int l, t, r, b;
        }

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int c, uint f);
        // ---------- controller ----------
        public static int Control(string[] a)
        {
            string user = WindowsIdentity.GetCurrent().User.Value;
            if (a.Length < 2 || a[1] != user)
                return WrongUser; // a different admin account approved the prompt
            bool basic = a.Contains("basic");
            quick = a.Contains("quick");
            own = a.Contains("ownbrowser");
            suggest = a.Contains("suggest");
            offline = 0;
            Func<string, bool> isPick = x => System.Text.RegularExpressions.Regex.IsMatch(x, @"^open\d{1,3}$");
            pick = a.FirstOrDefault(isPick);
            Func<string, bool> isNet = x => System.Text.RegularExpressions.Regex.IsMatch(x, @"^net\d{1,2}$");
            var asked = a.FirstOrDefault(isNet);
            if (asked != null && !basic)
                offline = NetBlock.Clean(int.Parse(asked.Substring(3)));
            a = a.Where(x => x != "basic" && x != "quick" && x != "ownbrowser" && x != "suggest" && !isNet(x)
                && !isPick(x)).ToArray();
            if (!basic
                && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                return WrongUser;
            bool first;
            using (var m = new Mutex(true, "Local\\SafeSpace.Room", out first))
            {
                if (!first)
                    return AlreadyOpen;
                if (Rescue.Trouble() != null)
                    return NoScreen;
                try
                {
                    Mon.TruePixels();
                    CleanEnvironment();
                    int t;
                    return Run(user, 25000, basic, out t);
                }
                catch
                {
                    ShowNormal();
                    return Failed;
                }
            }
        }

        // The controller's own token with the Administrators group switched off and privileges removed.
        static IntPtr LimitedToken(string user)
        {
            IntPtr mine, res, admins, mark, me, sd, dacl;
            bool present, def;
            if (!OpenProcessToken(Native.Myself(), 0xF01FF, out mine))
                throw Err("token");
            ConvertStringSidToSid("S-1-5-32-544", out admins);
            ConvertStringSidToSid(NetBlock.MarkSid, out mark);
            ConvertStringSidToSid(user, out me);
            var off = new List<SID_AND_ATTRIBUTES>
            {
                new SID_AND_ATTRIBUTES
                {
                    sid = admins
                }
            };
            if ((offline & NetBlock.Others) != 0)
                // lets the traffic rules tell private apps from the same apps elsewhere
                off.Add(new SID_AND_ATTRIBUTES { sid = mark });
            if (!CreateRestrictedToken(mine, 1, off.Count, off.ToArray(), 0, IntPtr.Zero, 0, IntPtr.Zero, out res))
                throw Err("limited token");
            if (!SetTokenInformation(res, 4, ref me, IntPtr.Size))
                throw Err("owner"); // new files belong to the user
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor("D:(A;;GA;;;" + user + ")(A;;GA;;;SY)", 1, out sd,
                IntPtr.Zero) || !GetSecurityDescriptorDacl(sd, out present, out dacl, out def))
                throw Err("access list");
            if (!SetTokenInformation(res, 6, ref dacl, IntPtr.Size))
                throw Err("default access");
            Native.CloseHandle(mine);
            return res;
        }

        // Is a private desktop open, even one that this window didn't start?
        public static bool IsOpen()
        {
            try
            {
                using (Mutex.OpenExisting("Local\\SafeSpace.Room"))
                    return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void EndNow(uint code)
        {
            TerminateProcess(Native.Myself(), code);
        }

        // Programs with a window the user can see on the normal desktop. If that can't be read, every one counts, so
        // nothing is ended by mistake.
        public static HashSet<int> WindowsOnNormal()
        {
            IntPtr h = OpenDesktop("Default", 0, false, 0x41);
            if (h == IntPtr.Zero)
                return new HashSet<int>(Process.GetProcesses().Select(p => p.Id));
            try
            {
                return Guard.Showing(h);
            }
            finally
            {
                CloseDesktop(h);
            }
        }

        public static bool OnNormal()
        {
            return InputDesktop() == "Default";
        }

        public static List<int> InJob(IntPtr job)
        {
            int size = 8 + 1024 * IntPtr.Size;
            var b = Marshal.AllocHGlobal(size);
            try
            {
                var r = new List<int>();
                if (!QueryInformationJobObject(job, 3, b, size, IntPtr.Zero))
                    return r;
                int n = Marshal.ReadInt32(b, 4);
                for (int i = 0; i < n; i++)
                    r.Add((int)Marshal.ReadIntPtr(b, 8 + i * IntPtr.Size));
                return r;
            }
            finally
            {
                Marshal.FreeHGlobal(b);
            }
        }

        // Back on the normal desktop: nothing private may keep running where it can't be seen. Returns false if the
        // user wants to go back and save.
        static bool Sweep(IntPtr job, IntPtr desk)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 4000 && InJob(job).Count > 0)
                Thread.Sleep(100);
            var rest = InJob(job);
            if (rest.Count == 0)
                return true;
            var showing = Guard.Showing(desk);
            var names = rest.Where(showing.Contains)
                .Select(p => Path.GetFileNameWithoutExtension(Native.ImagePath(p) ?? "App")).Distinct().ToList();
            if (names.Count > 0 && !Ask.Show(null, "Private apps are still open",
                ("SafeSpace came back because something went wrong, but these are still open on the private "
                + "desktop: ") + string.Join(", ", names)
                + ".\n\nGo back to save your work, or end them now and lose anything unsaved.",
                "End them now", "Go back"))
                return false;
            TerminateJobObject(job, 1);
            return true;
        }

        // Windows reports every program that starts on the private desktop, so its internet is cut before it gets
        // going.
        static Thread CutApps(IntPtr job, NetBlock net, WaitHandle stop)
        {
            foreach (var app in KnownApps())
                net.Apply(app.Value);
            net.Apply(Drive.Exe);
            if ((offline & NetBlock.Others) != 0)
                net.Apply(Web.Find());
            var port = CreateIoCompletionPort((IntPtr)(-1), IntPtr.Zero, IntPtr.Zero, 1);
            var info = new JobPort
            {
                port = port
            };
            if (port == IntPtr.Zero || !SetInformationJobObject(job, 7, ref info, Marshal.SizeOf(typeof(JobPort))))
                throw Err("app reports");
            var t = new Thread(delegate ()
            {
                while (true)
                    try
                    {
                        if (stop.WaitOne(0))
                            break;
                        uint msg;
                        IntPtr key, value;
                        bool got = GetQueuedCompletionStatus(port, out msg, out key, out value, 250);
                        if (got && msg == 6)
                            net.Apply(Native.ImagePath(value.ToInt32()));
                        else if (!got)
                            foreach (var p in InJob(job))
                                net.Apply(Native.ImagePath(p)); // and a second look, in case a report was missed
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (Exception)
                    {
                        Thread.Sleep(100);
                    }

                Native.CloseHandle(port);
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.Highest;
            t.Start();
            return t;
        }

        // "Away" is set while the user has gone back to the normal desktop for a moment. The private desktop and its
        // apps stay open.
        // Only the private side can set it. Ordinary programs see "Parked", which decides nothing, and can ask to go
        // back with "Return".
        public static EventWaitHandle Signal(string kind, string id)
        {
            try
            {
                return Rescue.Open(kind, id);
            }
            catch
            {
                return null;
            }
        }

        public static bool Lit(string kind, string id)
        {
            using (var e = Signal(kind, id))
                return e != null && e.WaitOne(0);
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetKernelObjectSecurity(IntPtr h, int what, IntPtr sd);
        static void HighOnly(WaitHandle h) // programs without admin rights can't signal it
        {
            IntPtr sd;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor("S:(ML;;NW;;;HI)", 1, out sd, IntPtr.Zero)
                || !SetKernelObjectSecurity(h.SafeWaitHandle.DangerousGetHandle(), 0x10, sd))
                throw Err("signal rules");
        }

        // Other programs may see SafeSpace's own processes and wait for them, but not end them: with all of them gone,
        // nobody would bring the normal desktop back.
        public static void Shield()
        {
            IntPtr sd;
            if (!Native.HighIntegrity())
                return; // without admin permission Windows can't tell SafeSpace from other programs
            if (ConvertStringSecurityDescriptorToSecurityDescriptor("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x121400;;;"
                + WindowsIdentity.GetCurrent().User.Value + ")", 1, out sd, IntPtr.Zero))
                SetKernelObjectSecurity(Native.Myself(), 4, sd);
        }

        static bool quick, own, suggest;
        static int offline;
        static string pick;
        static int Run(string user, int hangMs, bool basic, out int tries)
        {
            tries = 0;
            string id = Guid.NewGuid().ToString("N"), name = "SafeSpace_" + id;
            IntPtr sd;
            // Only this user and Windows may open it, and only from high integrity. Without admin permission (basic)
            // the second part isn't possible.
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor("D:P(A;;GA;;;" + user + ")(A;;GA;;;SY)"
                + (basic ? "" : "S:(ML;;NWNRNX;;;HI)"), 1, out sd, IntPtr.Zero))
                throw Err("desktop rules");
            var sa = new SECURITY_ATTRIBUTES
            {
                sd = sd
            };
            sa.len = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
            IntPtr desk = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, ref sa);
            if (desk == IntPtr.Zero)
                throw Err("desktop");
            var rule = new EventWaitHandleSecurity();
            rule.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(user),
                EventWaitHandleRights.FullControl, AccessControlType.Allow));
            bool made;
            int result = GaveUp;
            IntPtr token = LimitedToken(user);
            string exe = Application.ExecutablePath;
            using (var beat = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\SafeSpace.Beat." + id,
                out made, rule))
            using (var left = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\SafeSpace.Left." + id,
                out made, rule))
            using (var pulse = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\SafeSpace.Pulse." + id,
                out made, rule))
            using (var panic = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\SafeSpace.Panic." + id,
                out made, rule))
            using (var keys = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\SafeSpace.Keys." + id,
                out made, rule))
            using (var gone = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\SafeSpace.Away." + id,
                out made, rule))
            using (var minimized = new EventWaitHandle(false, EventResetMode.ManualReset,
                "Local\\SafeSpace.Parked.desktop", out made, rule))
            using (var back = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\SafeSpace.Return.desktop",
                out made, rule))
            using (var status = new GuardStatus(id, user))
            using (var stop = new ManualResetEvent(false))
            {
                if (!basic)
                    foreach (var h in new[]
                    {
                        gone,
                        beat,
                        left,
                        pulse,
                        panic,
                        keys
                    }

                    )
                        HighOnly(h);
                minimized.Reset();
                back.Reset();
                // Everything opened on the private desktop belongs to this job, so the live check can tell what
                // doesn't.
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero)
                    throw Err("job");
                var guard = new Guard(desk, job, quick, basic);
                Thread watch = null;
                Action start = delegate
                {
                    var g = guard;
                    watch = new Thread(() => g.Watch(status, stop));
                    watch.IsBackground = true;
                    watch.Start();
                };
                // Traffic is cut before the private desktop appears. If that fails, it doesn't open without asking.
                NetBlock net = null;
                Thread cutter = null;
                if (offline != NetBlock.Off)
                    try
                    {
                        net = new NetBlock(offline);
                        cutter = CutApps(job, net, stop);
                    }
                    catch (Exception x)
                    {
                        if (net != null)
                            net.Dispose();
                        net = null;
                        offline = NetBlock.Off;
                        if (!Ask.Show(null, "Traffic couldn't be blocked",
                            "Windows refused the block (" + x.Message
                            + "). You can still open the private desktop, but its apps will be online.",
                            "Open it online", "Cancel"))
                        {
                            stop.Set();
                            CloseDesktop(desk);
                            Native.CloseHandle(token);
                            Native.CloseHandle(job);
                            return NoNet;
                        }
                    }

                if (net != null)
                    guard.Leaks = () => net.Failed.Select(n => n
                        + ((offline & NetBlock.Others) != 0 ? " could not be let online"
                        : " could not be cut off from the internet")).ToList();
                // A second process that brings the normal desktop back if this one can't. Nothing is shown without it.
                Still still = null;
                try
                {
                    still = new Still(id, user);
                }
                catch (Exception)
                {
                }

                Action look = delegate
                {
                    try
                    {
                        if (still != null)
                            still.Take();
                    }
                    catch (Exception)
                    {
                    }
                }; // without the picture, the surroundings are just dark
                Process rescue = null;
                Action aid = delegate
                {
                    if (rescue == null || rescue.HasExited)
                    {
                        rescue = Rescue.Start(id, name);
                        guard.Helper = rescue.Id;
                    }
                };
                bool sick = false;
                again:
                    panic.Reset();
                gone.Reset();
                int quit = -1, looks = 0;
                Stopwatch since = null;
                try
                {
                    // If the bar crashes or freezes it is started again, so open apps and unsaved work are not lost.
                    for (tries = 1; tries <= 4; tries++)
                    {
                        if (since == null)
                        {
                            aid();
                            keys.WaitOne(3000);
                        }

                        var si = new Native.STARTUPINFO();
                        si.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
                        si.desktop = "WinSta0\\" + name;
                        Native.PROCESS_INFORMATION pi;
                        var cmd = new StringBuilder("\"" + exe + "\" --roomui " + id + " "
                            + Process.GetCurrentProcess().Id + " " + tries + " offline" + offline + (own ? "+own" : "")
                            + (suggest ? "+suggest" : "") + (pick == null ? "" : "+" + pick), 4096);
                        if (!CreateProcessAsUser(token, exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 4, IntPtr.Zero,
                            Path.GetDirectoryName(exe), ref si, out pi))
                            throw Err("bar");
                        if (!AssignProcessToJobObject(job, pi.hProcess))
                        {
                            int why = Marshal.GetLastWin32Error();
                            TerminateProcess(pi.hProcess, 9);
                            throw new System.ComponentModel.Win32Exception(why, "job");
                        }

                        ResumeThread(pi.hThread);
                        if (watch == null)
                            start();
                        int code = -1;
                        bool shown = false;
                        try
                        {
                            bool ready = false;
                            for (int i = 0; i < 60 && !ready; i++)
                            {
                                pulse.Set();
                                ready = beat.WaitOne(250);
                            }

                            if (ready) // the bar is ready, so the user never sees an empty screen
                            {
                                if (!gone.WaitOne(0))
                                    look();
                                if (!gone.WaitOne(0) && !Switch(desk))
                                    throw Err("switch");
                                shown = true;
                                if (since == null)
                                    since = Stopwatch.StartNew();
                                int missed = 0, away = 0;
                                bool parked = false;
                                // counted in waits, not clock time, so waking from sleep doesn't look like a freeze
                                var moved = Stopwatch.StartNew();
                                while (WaitForSingleObject(pi.hProcess, 0) != 0)
                                {
                                    pulse.Set();
                                    if (panic.WaitOne(0))
                                    {
                                        quit = Ok;
                                        break;
                                    } // the way-back keys were pressed

                                    try
                                    {
                                        aid();
                                    }
                                    catch (Exception)
                                    {
                                    }

                                    if (!sick && ++looks % 6 == 0 && Rescue.Reported())
                                    {
                                        sick = true;
                                        quit = NoScreen;
                                        break;
                                    // screen drawing just failed: go home once, instead of holding the user on a
                                    // desktop they may not see
                                    }

                                    if (beat.WaitOne(500))
                                        missed = 0;
                                    else if (++missed * 500 > hangMs)
                                        break;
                                    if (guard.Quiet > 12 || !watch.IsAlive)
                                        try
                                        {
                                            var fresh = new Guard(desk, job, quick, basic);
                                            fresh.Inherit(guard);
                                            fresh.Leaks = guard.Leaks;
                                            guard.Retired = true;
                                            guard = fresh;
                                            start();
                                        }
                                        catch (Exception)
                                        {
                                        } // the check froze or stopped: start a fresh one

                                    if (net != null && guard.Alarmed)
                                        try
                                        {
                                            net.BlockPc();
                                        }
                                        catch (Exception)
                                        {
                                        } // whatever got in can't send anything out meanwhile

                                    // Minimized: the normal desktop shows until the user returns. Never more than one
                                    // switch a second, whoever asks, because rapid switching can upset Windows' screen
                                    // drawing.
                                    if (back.WaitOne(0) || guard.Alarmed)
                                        gone.Reset();
                                    bool park = gone.WaitOne(0);
                                    if (park != parked && moved.ElapsedMilliseconds >= 1000)
                                    {
                                        if (!park && Rescue.Reported())
                                        {
                                            sick = true;
                                            quit = NoScreen;
                                            break;
                                        }

                                        if (park)
                                        {
                                            ShowNormal();
                                            minimized.Set();
                                        }
                                        else
                                        {
                                            minimized.Reset();
                                            look();
                                            Switch(desk);
                                        }

                                        parked = park;
                                        moved.Restart();
                                        away = 0;
                                    }

                                    if (parked || park)
                                        continue;
                                    // Windows can fall back to the normal desktop after a lock screen. Go back in, so
                                    // the user can leave properly.
                                    away = !sick && InputDesktop() == "Default" ? away + 1 : 0;
                                    if (away > 2)
                                    {
                                        Switch(desk);
                                        away = 0;
                                    }
                                }
                            }

                            pulse.Set();
                            if (WaitForSingleObject(pi.hProcess, 0) != 0)
                                TerminateProcess(pi.hProcess, 9);
                            WaitForSingleObject(pi.hProcess, 3000);
                            GetExitCodeProcess(pi.hProcess, out code);
                        }
                        catch (Exception)
                        {
                            TerminateProcess(pi.hProcess, 9);
                            if (!shown)
                                throw;
                        } // once private apps may be open, start the bar again instead of walking away
                        finally
                        {
                            Native.CloseHandle(pi.hProcess);
                            Native.CloseHandle(pi.hThread);
                        }

                        if (quit >= 0)
                        {
                            result = quit;
                            break;
                        }

                        if (code == 0 || left.WaitOne(0))
                        {
                            result = Ok;
                            break;
                        } // the user chose Leave, whatever happened while closing
                    }
                }
                finally
                {
                    gone.Reset();
                    minimized.Reset();
                    // Retry for a while: Windows refuses to switch while the lock screen is showing.
                    for (int i = 0; i < 1200; i++)
                    {
                        pulse.Set();
                        if (InputDesktop() == "Default")
                            break;
                        ShowNormal();
                        Thread.Sleep(i < 10 ? 100 : 500);
                    }
                }

                if (!Sweep(job, desk))
                {
                    result = GaveUp;
                    goto again;
                }

                stop.Set();
                if (watch != null && watch.IsAlive)
                    watch.Join(5000);
                int level;
                double age;
                string text;
                if ((result == Ok || result == NoScreen) && status.Read(out level, out age, out text)
                    && level == Guard.Threat)
                    result = Alarm;
                if (cutter != null)
                    cutter.Join(3000);
                if (net != null)
                    net.Dispose(); // last, so nothing private is still running when the internet comes back
                if (still != null)
                    still.Dispose();
                CloseDesktop(desk);
                Native.CloseHandle(token);
                Native.CloseHandle(job);
            }

            return result;
        }

        // ---------- bar ----------
        public static int Ui(string[] a)
        {
            Mon.TruePixels();
            int cut = 0;
            foreach (var x in a.Where(x => x.StartsWith("offline")))
            {
                Bar.Own = x.Contains("+own");
                Bar.Suggest = x.Contains("+suggest");
                var o = System.Text.RegularExpressions.Regex.Match(x, @"\+open(\d{1,3})(\+|$)");
                if (o.Success)
                    Bar.Pick = int.Parse(o.Groups[1].Value);
                int.TryParse(x.Substring(7).Split('+')[0], out cut);
            }

            a = a.Where(x => !x.StartsWith("offline")).ToArray();
            if (a.Length < 4)
                return 1;
            SetErrorMode(3); // apps opened here inherit this: no crash boxes or crash reports from Windows
            var bar = new Bar(a[1], int.Parse(a[2]), int.Parse(a[3]), cut);
            Application.Run(bar);
            if (bar.Done)
                try
                {
                    using (var left = EventWaitHandle.OpenExisting("Local\\SafeSpace.Left." + a[1],
                        EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize))
                        left.Set();
                }
                catch
                {
                }

            if (bar.Done)
                // end at once: Windows' PDF reader can crash while closing, and a crash report could hold part of a
                // document
                TerminateProcess(Native.Myself(), 0);
            return bar.Done ? 0 : 1;
        }

        // A known app outside the protected folders must be signed by its own maker, not just by anyone. Otherwise a
        // lookalike could take its place on the bar.
        static bool Real(string title, string path)
        {
            if (Trust.Shielded(path))
                return true;
            string who = Trust.Publisher(path), want = Maker(title);
            return who != null && System.Text.RegularExpressions.Regex.IsMatch(who, want,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        public static string Maker(string title)
        {
            return title == "KeePassXC" ? "DroidMonkey" : title == "KeePass" ? "Dominik Reichl" : title == "Bitwarden"
                ? "Bitwarden|8bit Solutions" : title == "1Password" ? "Agile ?Bits|1Password"
                : "^Microsoft Corporation$";
        }

        // PowerShell, because every Windows PC has it. Its history isn't saved, and it only loads what programs without
        // admin rights can't change.
        public static readonly string Shell = Path.Combine(Environment.SystemDirectory,
            @"WindowsPowerShell\v1.0\powershell.exe");
        const string ShellArgs = "-NoLogo -NoProfile -NoExit -Command \"try { $Host.UI.RawUI.WindowTitle = 'Terminal' "
            + "} catch { }; Set-PSReadLineOption -HistorySaveStyle SaveNothing; Write-Host 'Private terminal. "
            + "Your commands are not saved. If a command opens a new window, it can appear on your normal desktop.'\"";
        static bool IsConsole(string exe)
        {
            try
            {
                using (var r = new BinaryReader(new FileStream(exe, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete)))
                {
                    r.BaseStream.Position = 60;
                    r.BaseStream.Position = r.ReadInt32() + 92;
                    return r.ReadUInt16() == 3;
                }
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        // Windows can hand a new console to the default terminal app, which could open it on the normal desktop. Its
        // own console window stays here.
        public static ProcessStartInfo How(string exe, string args)
        {
            if (!IsConsole(exe))
                return new ProcessStartInfo(exe, args) { UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(exe) };
            bool shell = string.Equals(exe, Shell, StringComparison.OrdinalIgnoreCase);
            var i = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "conhost.exe"),
                ("\"" + exe + "\" " + (shell ? ShellArgs : args)).Trim()) { UseShellExecute = false,
                WorkingDirectory = shell ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    : Path.GetDirectoryName(exe) };
            // in this order PowerShell doesn't add the user's own folder
            if (shell)
                i.EnvironmentVariables["PSModulePath"] = Path.Combine(Path.GetDirectoryName(Shell), "Modules") + ";"
                    + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    @"WindowsPowerShell\Modules");
            return i;
        }

        public static List<KeyValuePair<string, string>> KnownApps()
        {
            var res = new List<KeyValuePair<string, string>>();
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Action<string, string[]> add = (title, paths) =>
            {
                var f = paths.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p) && Real(title, p));
                if (f != null)
                    res.Add(new KeyValuePair<string, string>(title, f));
            };
            Func<string, string> reg = exe =>
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"
                    + exe))
                    return k == null ? null : ((k.GetValue("") as string) ?? "").Trim('"');
            };
            // the drive's own copy first
            add("KeePassXC", new[] { Drive.Kit, Drive.Find("KeePassXC.exe"),
                Path.Combine(pf, @"KeePassXC\KeePassXC.exe") });
            add("KeePass", new[] { Drive.Find("KeePass.exe"), Path.Combine(pf, @"KeePass Password Safe 2\KeePass.exe"),
                Path.Combine(x86, @"KeePass Password Safe 2\KeePass.exe") });
            add("Bitwarden", new[] { Path.Combine(la, @"Programs\Bitwarden\Bitwarden.exe"),
                Path.Combine(pf, @"Bitwarden\Bitwarden.exe") });
            add("1Password", new[] { Path.Combine(la, @"1Password\app\8\1Password.exe"),
                Path.Combine(pf, @"1Password\app\8\1Password.exe") });
            add("Excel", new[] { reg("excel.exe") });
            add("Word", new[] { reg("winword.exe") });
            add("Terminal", new[] { Shell });
            return res;
        }
    }

    // Sits along the bottom of the private desktop, which has no taskbar of its own.
    partial class Bar : Form
    {
        public bool Done;
        readonly int attempt, self = Process.GetCurrentProcess().Id;
        readonly Process controller;
        readonly EventWaitHandle beat;
        bool keys;
        readonly FlowLayoutPanel right = new FlowLayoutPanel();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        bool leaving;
        readonly int cut;
        readonly Label clip = new Label();
        DateTime began = DateTime.UtcNow;
        uint clipSeen;
        DateTime clipAt;
        bool clipOutside;
        readonly EventWaitHandle away;
        readonly Dictionary<string, string> profiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        const int ClipSeconds = 30;
        public Bar(string id, int controllerPid, int attempt, int cut)
        {
            this.cut = cut;
            this.attempt = attempt;
            beat = EventWaitHandle.OpenExisting("Local\\SafeSpace.Beat." + id,
                EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize);
            try
            {
                using (var k = Rescue.Open("Keys", id))
                    keys = k.WaitOne(0);
            }
            catch
            {
            }

            try
            {
                controller = Process.GetProcessById(controllerPid);
                began = controller.StartTime.ToUniversalTime();
            }
            catch
            {
            }

            used.Add(Path.GetFileNameWithoutExtension(Drive.Exe));
            if (attempt > 1)
                foreach (var app in Room.KnownApps())
                    // after a restart, check for files from every known app
                    used.Add(Path.GetFileNameWithoutExtension(app.Value));
            Func<int, int> px = Look.Px;
            var s = Screen.PrimaryScreen.Bounds;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9.75f);
            Text = "SafeSpace private desktop";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            Bounds = new Rectangle(s.Left, s.Bottom - px(54), s.Width, px(54));
            BackColor = Look.Panel;
            ForeColor = Look.Text;
            Padding = new Padding(px(12), px(9), px(12), px(9));
            Paint += delegate (object o, PaintEventArgs e)
            {
                using (var n = new Pen(Look.Accent, Look.Scale))
                    e.Graphics.DrawLine(n, 0, 0, Width, 0);
            };
            try
            {
                guard = new GuardStatus(id);
            }
            catch
            {
            }

            light.Click += delegate
            {
                Explain();
            };
            away = Room.Signal("Away", id);
            if (Room.InJob(IntPtr.Zero).Count == 1)
                Web.Forget(0); // left by a crash. Not while private apps are still open
            right.Dock = DockStyle.Right;
            right.AutoSize = true;
            right.WrapContents = false;
            clip.AutoSize = true;
            clip.ForeColor = Look.Dim;
            clip.Margin = new Padding(px(8), px(8), px(14), 0);
            clip.Visible = false;
            var leave = new Pill("Leave", true)
            {
                Margin = new Padding(0)
            };
            leave.Click += delegate
            {
                Leave_();
            };
            right.Controls.Add(clip);
            if (cut != NetBlock.Off)
            {
                var tag = new Pill(NetBlock.Short(cut), false)
                {
                    Margin = new Padding(0, 0, px(8), 0)
                };
                tag.Click += delegate
                {
                    Ask.Tell(this, "What's blocked", NetBlock.Text(cut));
                };
                right.Controls.Add(tag);
            }

            right.Controls.Add(leave);
            StartTasks();
            Controls.Add(tasks);
            Controls.Add(right);
            clipSeen = Room.GetClipboardSequenceNumber();
            clipAt = DateTime.UtcNow;
            timer.Interval = 400;
            timer.Tick += delegate
            {
                Tick();
            };
            Shown += delegate
            {
                try
                {
                    still = new Still(id);
                }
                catch (Exception)
                {
                }

                Buttons();
                timer.Start();
                mouse.Start();
                Tick();
                if (Kit.On && attempt == 1)
                    BeginInvoke((Action)StartKit);
            };
            FormClosing += delegate (object o, FormClosingEventArgs e)
            {
                if (!Done && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    BeginInvoke((Action)Leave_);
                }
            };
        }

        // ---------- live check ----------
        readonly StatusPill light = new StatusPill();
        readonly GuardStatus guard;
        int level = -1;
        string found = "";
        bool alarmed;
        readonly Stopwatch up = Stopwatch.StartNew();
        double age;
        int shadeOff;
        void ReadGuard()
        {
            int l = -1;
            string t = "";
            double a = 0;
            bool ok = false;
            try
            {
                ok = guard != null && guard.Read(out l, out a, out t);
            }
            catch
            {
            }

            if (ok)
            {
                age = a;
                level = l;
                found = t;
            }
            else
                age = up.Elapsed.TotalSeconds;
            // Silence is never shown as "no problems".
            if (age > 8 && level != Guard.Threat && (ok || age > 15))
            {
                level = Guard.Caution;
                found = "The live check is late, so anything new hasn't been checked. SafeSpace restarts it if "
                    + "it's stuck. If this message stays, choose Leave.";
            }

            // Checked here, next to what it protects. Two looks in a row, because the rescue process may just be
            // starting again.
            shadeOff = Shade.Up() ? 0 : shadeOff + 1;
            if (shadeOff > 2 && level != Guard.Threat)
            {
                string s =
                    "Screen recorders aren't being blacked out right now, so a recording could show this desktop.";
                found = level == Guard.Caution && found != "" ? found + "\n" + s : s;
                level = Guard.Caution;
            }

            light.Set(level, found.Split('\n').Length);
            if (level == Guard.Threat && !alarmed)
            {
                alarmed = true;
                BeginInvoke((Action)Alarm);
            }
        }

        void Explain()
        {
            int ago = Math.Max(0, (int)age);
            string note = "\n\nChecked every " + Guard.EverySeconds + " seconds. Last check: "
                + (ago < 2 ? "just now" : ago + " seconds ago") + ".";
            if (level == Guard.Clear)
                Ask.Tell(this, "No problems found", ("Nothing unexpected is on this desktop, inside your private "
                    + "apps or newly running as admin. No check can catch everything.") + note);
            else if (level < 0)
                Ask.Tell(this, "Checking", "The first check is still running.");
            else
                Ask.Tell(this, level == Guard.Threat ? "Threat found" : "Worth knowing",
                    found + (level == Guard.Caution
                    ? "\n\nThese weaken the protection but don't mean something is wrong." : "") + note);
        }

        // Something got in: cover the screen, clear the clipboard and close the private apps. Unsaved work is never
        // thrown away without asking.
        void Alarm()
        {
            leaving = true;
            mouse.Stop();
            if (open_ != null)
                open_.Close();
            if (frame != null && frame.Mode == Frame.As.Full)
                frame.Set(Frame.As.Max);
            var cover = new Cover(found);
            cover.Show();
            cover.BringToFront();
            cover.Update();
            try
            {
                for (int i = 0; i < 5; i++)
                    try
                    {
                        Clipboard.Clear();
                        break;
                    }
                    catch
                    {
                        Thread.Sleep(50);
                    }

                foreach (var f in Application.OpenForms.Cast<Form>()
                    .Where(f => f is Viewer || f is Ask || f is FilePicker || f is SheetForm
                    || f is SheetForm.PasswordForm || f is KitForm).ToList())
                    f.Close();
                var vis = Native.Windows(true);
                foreach (var p in Apps(true))
                    foreach (var h in vis[p])
                        Native.PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
                Wait(() => Apps(true).Count == 0, 5000);
                foreach (var p in Apps(false).Except(Apps(true)))
                    try
                    {
                        using (var x = Process.GetProcessById(p))
                            x.Kill();
                    }
                    catch
                    {
                    }

                var open = Apps(true).Select(NameOf).Distinct().ToList();
                string names = string.Join(", ", open);
                if (open.Count > 0)
                {
                    cover.Offer("Still open, probably because of unsaved work: " + names
                        + ".\n\nSaving shows it on screen again. Ending it now loses anything you haven't saved.",
                        "End now", "Let me save");
                    Wait(() => cover.Choice != "" || Apps(true).Count == 0, int.MaxValue);
                    if (cover.Choice == "Let me save")
                    {
                        cover.Close();
                        leaving = false;
                        return;
                    } // the light stays red and Leave still works

                    foreach (var p in Apps(true))
                        try
                        {
                            using (var x = Process.GetProcessById(p))
                                x.Kill();
                        }
                        catch
                        {
                        }

                    Wait(() => Apps(true).Count == 0, 3000);
                }

                cover.Offer("Your private apps are closed and the clipboard was cleared."
                    + (cut == NetBlock.Off ? "" : " This PC stays offline until you go back.")
                    + ("\n\nFind out what this program is before you open anything sensitive again. If you don't "
                    + "recognize it, scan this PC. If a password was on screen, change it from another device."),
                    "Back to the normal desktop");
                Wait(() => cover.Choice != "", int.MaxValue);
                cover.TopMost = false;
                Finish();
                if (!Done)
                    cover.Close();
            }
            catch (Exception)
            {
                Room.ShowNormal();
                Done = true;
                Application.Exit();
            } // if the alarm itself fails, still get off this desktop. The controller deals with anything left open.
            finally
            {
                leaving = false;
            }
        }

        // Back to the normal desktop for a moment, for example to carry something over by copy and paste. The
        // controller does the switching.
        void Minimize()
        {
            if (leaving || away == null)
                return;
            WatchClipboard();
            away.Set();
        }

        // The clipboard can't be made private, so whatever is copied here only stays on it for a short time.
        // Something copied on the normal desktop while this one is minimized gets its full time once the user is back.
        void WatchClipboard()
        {
            bool gone = away != null && away.WaitOne(0);
            uint n = Room.GetClipboardSequenceNumber();
            if (n != clipSeen)
            {
                clipSeen = n;
                clipAt = DateTime.UtcNow;
                clipOutside = gone;
            }

            if (clipOutside)
            {
                if (gone)
                {
                    clip.Visible = false;
                    return;
                }

                clipOutside = false;
                clipAt = DateTime.UtcNow;
            }

            int left = ClipSeconds - (int)(DateTime.UtcNow - clipAt).TotalSeconds;
            bool any = Room.CountClipboardFormats() > 0;
            if (any && left <= 0)
            {
                try
                {
                    Clipboard.Clear();
                    clipSeen = Room.GetClipboardSequenceNumber();
                    any = false;
                }
                catch
                {
                    left = 0;
                }
            }

            string t = "Clipboard clears in " + Math.Max(0, left) + " s";
            if (clip.Text != t)
                clip.Text = t;
            if (clip.Visible != any)
                clip.Visible = any;
        }

        // ---------- the window around it all ----------
        Frame frame;
        Still still;
        int seen, turn;
        readonly System.Windows.Forms.Timer mouse = new System.Windows.Forms.Timer();
        int calm = -1, notes;
        IEnumerable<IntPtr> Windows_()
        {
            return Native.Windows(true).Where(w => w.Key != self).SelectMany(w => w.Value)
                .Concat(Docs().Select(v => v.Handle)).Distinct();
        }

        void Buttons()
        {
            frame = new Frame(this, Windows_, keys, away != null);
            frame.Wide = Refit;
            frame.Title.RightClick = TitleMenu;
            frame.Title.Min.Enabled = away != null;
            frame.Title.Min.Click += delegate
            {
                Minimize();
            };
            frame.Title.Close_.Click += delegate
            {
                Leave_();
            };
            if (away != null)
                frame.Back.MouseDown += (o, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                        Minimize();
                };
            // Quick enough to follow the mouse in full screen, and otherwise only now and then.
            mouse.Interval = 15;
            mouse.Tick += delegate
            {
                if (away != null && away.WaitOne(0))
                    return;
                Point m;
                bool pressed = MouseButtons != MouseButtons.None;
                if (!Room.GetCursorPos(out m))
                    m = new Point(-99999, -99999);
                Follow(m, pressed, Environment.TickCount);
                Arrows();
                Front_();
                if (++turn % 8 != 0)
                    return;
                if (!pressed && !leaving)
                {
                    frame.Check();
                    frame.Arrange();
                }

                Picture_();
            };
        }

        void Picture_()
        {
            try
            {
                if (still != null && still.Turn != seen && still.Turn != 0)
                {
                    seen = still.Turn;
                    frame.Back.Set(still.Read());
                }
            }
            catch (Exception)
            {
                still = null;
            }
        }

        void Follow(Point m, bool pressed, int now)
        {
            if (frame.Mode == Frame.As.Full)
            {
                int n = found.Split('\n').Length;
                bool news = level > calm || (level == calm && n > notes);
                if (news)
                {
                    calm = level;
                    notes = n;
                    frame.Set(Frame.As.Max);
                    return;
                }
            } // anything new the live check has to say brings the bar back

            calm = level;
            notes = found.Split('\n').Length;
            frame.Follow(m, pressed, now);
        }

        void Refit()
        {
            Lay();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Look.NoCapture(this);
        }

        void Tick()
        {
            beat.Set();
            ReadGuard();
            if (controller == null || controller.HasExited)
            {
                timer.Stop();
                Orphaned();
                return;
            } // never leave the user stuck here

            WatchClipboard();
            WatchExcel();
            Tasks_();
        }

        // The controller is gone, so nothing watches this desktop any more. Go back at once, then ask the private apps
        // to close.
        void Orphaned()
        {
            leaving = true;
            for (int i = 0; i < 40 && !Room.OnNormal(); i++)
            {
                Room.ShowNormal();
                Thread.Sleep(50);
            }

            for (int i = 0; i < 5; i++)
                try
                {
                    Clipboard.Clear();
                    break;
                }
                catch
                {
                    Thread.Sleep(50);
                }

            try
            {
                var vis = Native.Windows(true);
                foreach (var p in Apps(true))
                    foreach (var h in vis[p])
                        Native.PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
                var sw = Stopwatch.StartNew();
                while (Apps(false).Count > 0 && sw.ElapsedMilliseconds < 4000)
                    Thread.Sleep(100);
            }
            catch
            {
            }

            Done = true;
            Application.Exit();
        }

        static string NameOf(int pid)
        {
            string p = Native.ImagePath(pid);
            return p == null ? "App" : Path.GetFileNameWithoutExtension(p);
        }

        // Everything with a window here, including hidden ones such as an app minimized to a tray that doesn't exist.
        List<int> Apps(bool visible)
        {
            return Native.Windows(visible)
                .Keys.Where(p => p != self
                && !string.Equals(Native.ImagePath(p), Drive.Exe, StringComparison.OrdinalIgnoreCase)
                && !System.Text.RegularExpressions.Regex.IsMatch(NameOf(p), "^(ctfmon|conhost|dwm|csrss|App)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        }

        public static bool Suggest; // bring address bar suggestions along
        public static bool Own; // open the browser with the user's normal profile
        static List<Process> Elsewhere(string name)
        {
            var job = Room.InJob(IntPtr.Zero);
            return Process.GetProcessesByName(name)
                .Where(p => p.SessionId == Process.GetCurrentProcess().SessionId && !job.Contains(p.Id)).ToList();
        }

        // A browser uses each profile only once. If it already runs on the normal desktop, the page would open there,
        // where it isn't protected.
        enum Use
        {
            No,
            Mine,
            Private
        }

        Use Freed(string exe)
        {
            string name = Path.GetFileNameWithoutExtension(exe), title = Web.Title(exe);
            var others = Elsewhere(name);
            if (others.Count == 0)
                return Use.Mine;
            if (Room.WindowsOnNormal().Overlaps(others.Select(p => p.Id)))
            {
                string why = title
                    + " is open on your normal desktop, and your profile can only be used in one place.\n\n";
                if (away == null)
                    return Ask.Pick(this, "Your profile is in use",
                        why + "Open a private window here instead, or choose Leave, close it there and come back.",
                        "Open private", "Cancel") == 0 ? Use.Private : Use.No;
                int a = Ask.Pick(this, "Your profile is in use",
                    why + "Open a private window here instead, or minimize this desktop, close " + title
                    + " there and come back.", "Open private", "Minimize", "Cancel");
                if (a == 1)
                    Minimize();
                return a == 0 ? Use.Private : Use.No;
            }

            int b = Ask.Pick(this, title + " is running in the background",
                "It has no window open, but it's using your profile on the normal desktop. End it, so your profile "
                + "can open here?", "End it and open", "Open private", "Cancel");
            if (b != 0)
                return b == 1 ? Use.Private : Use.No;
            foreach (var p in others)
                try
                {
                    p.Kill();
                    p.WaitForExit(2000);
                }
                catch
                {
                }

            if (Elsewhere(name).Count == 0)
                return Use.Mine;
            return Ask.Pick(this, "It's still running",
                title + " started again on your normal desktop, so your profile can't open here.", "Open private",
                "Cancel") == 0 ? Use.Private : Use.No;
        }

        bool Launch(string exe, string file, bool priv = false)
        {
            string name = Path.GetFileNameWithoutExtension(exe);
            bool web = Web.Is(exe);
            var here = Apps(false).Select(NameOf).ToList();
            if (web && (cut & NetBlock.Internet) != 0)
            {
                Ask.Tell(this, "The internet is blocked here",
                    "The browser couldn't load anything. Choose Leave, turn off \"Block the internet on the "
                    + "private desktop\", then come back.");
                return false;
            }

            if (!web && !string.Equals(exe, Room.Shell, StringComparison.OrdinalIgnoreCase)
                && Process.GetProcessesByName(name).Length > 0
                && !here.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                Ask.Tell(this, "Close it there first",
                    name + (" is already open on your normal desktop, where it isn't protected.\n\nChoose Leave, "
                    + "close it there, then come back."));
                return false;
            }

            if (!Whole(exe, name))
                return false;
            if (!(Trust.Shielded(exe) || Trust.Signer(exe) != null)
                && !Ask.Show(this, "Unsigned program",
                name + (" isn't signed, so Windows can't confirm who made it. Anything you open here can see your "
                + "other private apps."), "Open anyway", "Cancel"))
                return false;
            // Office starts in its own safe mode, so add-ins (including AI ones) and startup macros aren't loaded.
            string args = name.Equals("excel", StringComparison.OrdinalIgnoreCase) ? "/x /safe"
                : name.Equals("winword", StringComparison.OrdinalIgnoreCase) ? "/safe" : "";
            if (name.Equals("keepassxc", StringComparison.OrdinalIgnoreCase))
                args = Drive.KeeArgs(exe, file);
            if (web && !here.Contains(name, StringComparer.OrdinalIgnoreCase) && Web.Forced(exe)
                && !Ask.Show(this, "This PC adds browser extensions",
                "A Windows policy forces extensions into " + Web.Title(exe)
                + ", and SafeSpace can't switch those off. They may be able to read the pages you open.",
                "Open anyway", "Cancel"))
                return false;
            if (web && Own && !priv && Web.CanOwn(exe))
            {
                var use = Freed(exe);
                if (use == Use.No)
                    return false;
                priv = use == Use.Private;
                if (!priv)
                    args = Web.OwnArgs(exe);
            }
            else
                priv = web;
            if (priv)
                try
                {
                    string own;
                    if (!profiles.TryGetValue(exe, out own))
                        profiles[exe] = own = Web.NewProfile(exe, Suggest);
                    args = Web.Args(exe, own);
                }
                catch (Exception x)
                {
                    Ask.Tell(this, "Couldn't open " + name, x.Message);
                    return false;
                }

            if (file != null)
                args = (args + " \"" + file + "\"").Trim();
            used.Add(name);
            launched.Add(exe);
            try
            {
                using (Process.Start(Room.How(exe, args)))
                {
                }

                return true;
            }
            catch (Exception x)
            {
                Ask.Tell(this, "Couldn't open " + name, x.Message);
                return false;
            }
        }

        void Browse()
        {
            string exe = FilePicker.Pick(this, "Open a program",
                Drive.Carried ? Drive.Root : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (exe != null)
                Launch(exe, null);
        }

        readonly List<string> opened = new List<string>();
        void Files()
        {
            string f = FilePicker.Pick(this,
                Kit.On ? "Files on " + (Drive.Carried ? "this drive" : "the kit") : "Open a file",
                Kit.On ? Kit.Start : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), n => true);
            if (f != null)
                OpenFile(f);
        }

        // Files only open in SafeSpace's viewer or an app started right here. Windows' usual way could open them on the
        // normal desktop.
        public static string AppFor(string file)
        {
            string e = Path.GetExtension(file).ToLowerInvariant();
            return Viewer.Can(file) ? "viewer" : e == ".exe" ? "program" : e == ".kdbx" ? "KeePassXC"
                : System.Text.RegularExpressions.Regex.IsMatch(e, @"^\.(xls|xlsx|xlsm|xlsb|ods)$") ? "Excel"
                : System.Text.RegularExpressions.Regex.IsMatch(e, @"^\.(doc|docx|rtf|odt)$") ? "Word" : null;
        }

        void OpenFile(string f)
        {
            string app = AppFor(f), ext = Path.GetExtension(f);
            opened.Add(Path.GetFileName(f));
            if (app == "viewer")
            {
                try
                {
                    new Viewer(f).Show();
                }
                catch (Exception x)
                {
                    Ask.Tell(this, "Couldn't open this file", x.Message);
                }

                return;
            }

            if (app == "program")
            {
                Launch(f, null);
                return;
            }

            if (app == null)
            {
                Ask.Tell(this, "Not opened",
                    "SafeSpace can't open " + (ext == "" ? "this kind of" : ext) + " files safely here.");
                return;
            }

            var known = Room.KnownApps();
            var hit = known.FirstOrDefault(k => k.Key == app);
            if (hit.Value == null && app == "KeePassXC")
                hit = known.FirstOrDefault(k => k.Key == "KeePass");
            if (app == "Excel" && (hit.Value != null || Kit.CanView(f)))
            {
                OpenBook(f, hit.Value);
                return;
            }

            if (hit.Value == null)
            {
                Ask.Tell(this, app + " isn't on this PC",
                    "This file needs " + app + "."
                    + (app == "KeePassXC" ? " Put a portable copy of KeePassXC on the drive to open it anywhere."
                    : " A PDF copy on the drive would open on any PC."));
                return;
            }

            Launch(hit.Value, f);
        }

        // Copies an app may leave behind: Office recovery files and crash files made since this desktop opened.
        readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static List<string> Leftovers(string roaming, string local, DateTime since, ICollection<string> used)
        {
            var res = new List<string>();
            var ext = new[]
            {
                ".xlsb",
                ".xlsx",
                ".xls",
                ".xar",
                ".asd",
                ".wbk",
                ".tmp"
            };
            Action<string, Func<FileInfo, bool>> look = (dir, ok) =>
            {
                try
                {
                    if (Directory.Exists(dir))
                        res.AddRange(new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories)
                            .Where(f => (f.LastWriteTimeUtc >= since || f.CreationTimeUtc >= since) && ok(f))
                            .Select(f => f.FullName));
                }
                catch
                {
                }
            };
            Func<FileInfo, bool> doc = f => ext.Contains(f.Extension.ToLowerInvariant());
            if (used.Contains("excel"))
                look(Path.Combine(roaming, "Microsoft", "Excel"), doc);
            if (used.Contains("winword"))
                look(Path.Combine(roaming, "Microsoft", "Word"), doc);
            if (used.Contains("excel") || used.Contains("winword"))
                look(Path.Combine(local, "Microsoft", "Office", "UnsavedFiles"), f => true);
            look(Path.Combine(local, "CrashDumps"),
                f => used.Any(u => f.Name.StartsWith(u + ".", StringComparison.OrdinalIgnoreCase)));
            return res;
        }

        void Wait(Func<bool> done, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms && !done() && !controller.HasExited)
            {
                beat.Set();
                Application.DoEvents();
                Thread.Sleep(50);
            }
        }

        void Leave_()
        {
            if (leaving || Done)
                return;
            leaving = true;
            try
            {
                foreach (var v in Docs())
                    v.Close();
                var vis = Native.Windows(true);
                foreach (var p in Apps(true))
                    foreach (var h in vis[p])
                        Native.PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
                Wait(() => Apps(true).Count == 0, 6000);
                var still = Apps(true);
                if (still.Count > 0)
                {
                    Ask.Tell(this, "Close your private apps first",
                        "Still open: " + string.Join(", ", still.Select(NameOf).Distinct())
                        + ".\n\nSave or close it, then choose Leave again.");
                    return;
                }

                Wait(() => Apps(false).Count == 0, 2500);
                var hidden = Apps(false);
                if (hidden.Count > 0)
                {
                    if (!Ask.Show(this, "End hidden apps?",
                        "Running without a window: " + string.Join(", ", hidden.Select(NameOf).Distinct()) + ".",
                        "End and leave", "Stay"))
                        return;
                    foreach (var p in hidden)
                        try
                        {
                            using (var x = Process.GetProcessById(p))
                                x.Kill();
                        }
                        catch
                        {
                        }
                }

                Finish();
            }
            finally
            {
                leaving = false;
            }
        }

        void Finish()
        {
            if (Done)
                return;
            {
                bool cleared = false;
                for (int i = 0; i < 10 && !cleared; i++)
                    try
                    {
                        Clipboard.Clear();
                        cleared = true;
                    }
                    catch
                    {
                        Thread.Sleep(100);
                    }

                if (!cleared && !Ask.Show(this, "Clipboard not cleared",
                    "Apps on your normal desktop could read what's on it.", "Leave anyway", "Stay"))
                    return;
                var rest = Leftovers(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), began, used);
                if (rest.Count > 0 && Ask.Show(this, "Delete leftover copies?",
                    "Your private apps left recovery or crash files that may hold private data:\n\n"
                    + string.Join("\n", rest.Select(Path.GetFileName).Take(8))
                    + (rest.Count > 8 ? "\nand " + (rest.Count - 8) + " more" : "")
                    + "\n\nDeleting them is permanent. Keep them if you need to recover unsaved work.",
                    "Delete", "Keep"))
                    foreach (var f in rest)
                        try
                        {
                            File.Delete(f);
                        }
                        catch
                        {
                            Ask.Tell(this, "Couldn't delete a file", f);
                        }
            }

            if (Web.Any)
            {
                // Browser helpers without a window can hold on to its files for a while.
                foreach (var p in Room.InJob(IntPtr.Zero).Where(p => p != self))
                    try
                    {
                        using (var x = Process.GetProcessById(p))
                            x.Kill();
                    }
                    catch
                    {
                    }

                if (!Web.Forget(5000))
                    Ask.Tell(this, "Browser files not deleted yet",
                        "The private browser's temporary files couldn't be deleted. SafeSpace tries again the next "
                        + "time you open the private desktop.");
            }

            if (Drive.Carried)
                try
                {
                    Drive.Tidy(@"Software\Microsoft\Office",
                        Environment.GetFolderPath(Environment.SpecialFolder.Recent), Drive.Root, opened, began);
                }
                catch
                {
                }

            Done = true;
            Close();
        }
    }
}
