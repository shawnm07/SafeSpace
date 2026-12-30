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
            @"^(COR_|CORECLR_|COMPLUS_|DOTNET_|QT_|ELECTRON_|NODE_|PYTHON|_?JAVA_|JDK_JAVA|OPENSSL_|SSLKEYLOGFILE"
            + @"|__COMPAT_LAYER|VSTO_)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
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
                || n.StartsWith("DOTNET_STARTUP", StringComparison.OrdinalIgnoreCase);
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
            offline = 0;
            Func<string, bool> isNet = x => x.Length == 4 && x.StartsWith("net") && char.IsDigit(x[3]);
            var asked = a.FirstOrDefault(isNet);
            if (asked != null && !basic)
                offline = asked[3] - '0';
            if ((offline & NetBlock.Both) == 0)
                offline = NetBlock.Off;
            a = a.Where(x => x != "basic" && x != "quick" && !isNet(x)).ToArray();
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
            IntPtr mine, res, admins, me, sd, dacl;
            bool present, def;
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0xF01FF, out mine))
                throw Err("token");
            ConvertStringSidToSid("S-1-5-32-544", out admins);
            ConvertStringSidToSid(user, out me);
            if (!CreateRestrictedToken(mine, 1, 1, new[] { new SID_AND_ATTRIBUTES { sid = admins } }, 0, IntPtr.Zero, 0,
                IntPtr.Zero, out res))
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
            TerminateProcess(Process.GetCurrentProcess().Handle, code);
        }

        public static bool OnNormal()
        {
            return InputDesktop() == "Default";
        }

        static List<int> InJob(IntPtr job)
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
            if (names.Count > 0 && Ask.Show(null, "Private apps are still open",
                ("SafeSpace came back because something went wrong, but these are still open on the private "
                + "desktop: ") + string.Join(", ", names)
                + ".\n\nGo back to save your work, or end them now and lose anything unsaved.", "Go back",
                "End them now"))
                return false;
            TerminateJobObject(job, 1);
            return true;
        }

        // Windows reports every program that starts on the private desktop, so its internet is cut before it gets
        // going.
        static Thread CutApps(IntPtr job, NetBlock net, WaitHandle stop)
        {
            foreach (var app in KnownApps())
                net.BlockApp(app.Value);
            net.BlockApp(Drive.Exe);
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
                            net.BlockApp(Native.ImagePath(value.ToInt32()));
                        else if (!got)
                            foreach (var p in InJob(job))
                                net.BlockApp(Native.ImagePath(p)); // and a second look, in case a report was missed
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

        static bool quick;
        static int offline;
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
            using (var status = new GuardStatus(id, user))
            using (var stop = new ManualResetEvent(false))
            {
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
                    guard.Leaks = () => net.Failed;
                // A second process that brings the normal desktop back if this one can't. Nothing is shown without it.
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
                            + Process.GetCurrentProcess().Id + " " + tries + " offline" + offline, 4096);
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
                                if (!Switch(desk))
                                    throw Err("switch");
                                shown = true;
                                if (since == null)
                                    since = Stopwatch.StartNew();
                                // counted in waits, not clock time, so waking from sleep doesn't look like a freeze
                                int missed = 0, away = 0;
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
                CloseDesktop(desk);
                Native.CloseHandle(token);
                Native.CloseHandle(job);
            }

            return result;
        }

        // ---------- bar ----------
        public static int Ui(string[] a)
        {
            int cut = 0;
            foreach (var x in a.Where(x => x.StartsWith("offline")))
                int.TryParse(x.Substring(7), out cut);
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
                TerminateProcess(Process.GetCurrentProcess().Handle, 0);
            return bar.Done ? 0 : 1;
        }

        public static List<KeyValuePair<string, string>> KnownApps()
        {
            var res = new List<KeyValuePair<string, string>>();
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Action<string, string[]> add = (title, paths) =>
            {
                var f = paths.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p) && Engine.Trusted(p));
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
            add("KeePassXC", new[] { Drive.Find("KeePassXC.exe"), Path.Combine(pf, @"KeePassXC\KeePassXC.exe") });
            add("KeePass", new[] { Drive.Find("KeePass.exe"), Path.Combine(pf, @"KeePass Password Safe 2\KeePass.exe"),
                Path.Combine(x86, @"KeePass Password Safe 2\KeePass.exe") });
            add("Bitwarden", new[] { Path.Combine(la, @"Programs\Bitwarden\Bitwarden.exe"),
                Path.Combine(pf, @"Bitwarden\Bitwarden.exe") });
            add("1Password", new[] { Path.Combine(la, @"1Password\app\8\1Password.exe"),
                Path.Combine(pf, @"1Password\app\8\1Password.exe") });
            add("Excel", new[] { reg("excel.exe") });
            add("Word", new[] { reg("winword.exe") });
            return res;
        }
    }

    // Sits along the bottom of the private desktop, which has no taskbar of its own.
    class Bar : Form
    {
        public bool Done;
        readonly int attempt, self = Process.GetCurrentProcess().Id;
        readonly Process controller;
        readonly EventWaitHandle beat;
        bool keys;
        readonly FlowLayoutPanel open = new FlowLayoutPanel(), left = new FlowLayoutPanel();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        string shown = "";
        bool leaving;
        readonly int cut;
        readonly Label clip = new Label();
        DateTime began = DateTime.UtcNow;
        uint clipSeen;
        DateTime clipAt;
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
            left.Dock = DockStyle.Left;
            left.AutoSize = true;
            left.WrapContents = false;
            open.Dock = DockStyle.Fill;
            open.WrapContents = false;
            open.Padding = new Padding(px(12), 0, 0, 0);
            try
            {
                guard = new GuardStatus(id);
            }
            catch
            {
            }

            left.Controls.Add(light);
            light.Click += delegate
            {
                Explain();
            };
            foreach (var app in Room.KnownApps())
            {
                var x = app;
                left.Controls.Add(Btn(x.Key, "Open " + x.Key, delegate
                {
                    Launch(x.Value, null);
                }));
            }

            left.Controls.Add(Btn(Drive.Carried ? "Drive files\u2026" : "Open a file\u2026", null, delegate
            {
                Files();
            }));
            left.Controls.Add(Btn("Other program\u2026", null, delegate
            {
                Browse();
            }));
            var right = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false
            };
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
            Controls.Add(open);
            Controls.Add(left);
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
                new Backdrop(keys).Show();
                timer.Start();
                Tick();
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

        static Pill Btn(string t, string say, EventHandler click)
        {
            var b = new Pill(t, false)
            {
                Margin = new Padding(0, 0, Look.Px(6), 0),
                AccessibleName = say ?? t
            };
            b.Click += click;
            return b;
        }

        // ---------- live check ----------
        readonly StatusPill light = new StatusPill();
        readonly GuardStatus guard;
        int level = -1;
        string found = "";
        bool alarmed;
        readonly Stopwatch up = Stopwatch.StartNew();
        double age;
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
                Ask.Tell(this, "No problems found",
                    ("Nothing unexpected is on this desktop, inside your private "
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
                    .Where(f => f is Viewer || f is Ask || f is FilePicker).ToList())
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

        // The clipboard can't be made private, so whatever is copied here only stays on it for a short time.
        void WatchClipboard()
        {
            uint n = Room.GetClipboardSequenceNumber();
            if (n != clipSeen)
            {
                clipSeen = n;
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

        // Maximized apps would otherwise run underneath the bar.
        void KeepAboveBar(IntPtr h)
        {
            Room.RECT r;
            if (!Room.IsZoomed(h) || !Room.GetWindowRect(h, out r) || r.b <= Top + 2 || r.t >= Bottom || r.l >= Right
                || r.r <= Left)
                return;
            int want = Top - r.t;
            Room.SetWindowPos(h, IntPtr.Zero, r.l, r.t, r.r - r.l, want, 0x14);
            Room.RECT now;
            if (Room.GetWindowRect(h, out now) && now.b > Top && now.b - Top < want / 2)
                // older apps are scaled by Windows and come out taller than asked
                Room.SetWindowPos(h, IntPtr.Zero, r.l, r.t, r.r - r.l, want - (now.b - Top), 0x14);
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
            var wins = Native.Windows(true);
            var mine = Application.OpenForms.OfType<Viewer>().ToDictionary(v => v.Handle, v => v.Text);
            wins.Remove(self);
            if (mine.Count > 0)
                wins[self] = mine.Keys.ToList();
            foreach (var h in wins.SelectMany(w => w.Value))
                KeepAboveBar(h);
            string now = string.Join(",", wins.SelectMany(w => w.Value).Select(h => h.ToInt64()));
            if (now == shown)
                return;
            shown = now;
            open.SuspendLayout();
            foreach (var c in open.Controls.Cast<Control>().ToList())
                c.Dispose();
            foreach (var w in wins)
                foreach (var h in w.Value)
                {
                    var hwnd = h;
                    string label = mine.ContainsKey(hwnd) ? mine[hwnd] : NameOf(w.Key);
                    if (label.Length > 24)
                        label = label.Substring(0, 23) + "\u2026";
                    open.Controls.Add(Btn(label, "Switch to " + label, delegate
                    {
                        if (Room.IsIconic(hwnd))
                            Room.ShowWindow(hwnd, 9);
                        Room.SetForegroundWindow(hwnd);
                    }));
                }

            open.ResumeLayout();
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
                && !System.Text.RegularExpressions.Regex.IsMatch(NameOf(p), "^(ctfmon|conhost|dwm|csrss|App)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        }

        void Launch(string exe, string file)
        {
            string name = Path.GetFileNameWithoutExtension(exe);
            var here = Apps(false).Select(NameOf).ToList();
            if (Process.GetProcessesByName(name).Length > 0 && !here.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                Ask.Tell(this, "Close it there first",
                    name + (" is already open on your normal desktop, where it isn't protected.\n\nChoose Leave, "
                    + "close it there, then come back."));
                return;
            }

            if (!Engine.Trusted(exe)
                && !Ask.Show(this, "Unsigned program",
                name + (" isn't signed, so Windows can't confirm who made it. Anything you open here can see your "
                + "other private apps."), "Open anyway", "Cancel"))
                return;
            // Office starts in its own safe mode, so add-ins (including AI ones) and startup macros aren't loaded.
            string args = name.Equals("excel", StringComparison.OrdinalIgnoreCase) ? "/x /safe"
                : name.Equals("winword", StringComparison.OrdinalIgnoreCase) ? "/safe" : "";
            if (Drive.Carried && name.Equals("keepassxc", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Directory.CreateDirectory(Drive.Data);
                }
                catch
                {
                }

                args = "--config \"" + Path.Combine(Drive.Data, "keepassxc.ini") + "\" --localconfig \""
                    + Path.Combine(Drive.Data, "keepassxc-local.ini") + "\"";
            } // so it remembers nothing on this PC

            if (file != null)
                args = (args + " \"" + file + "\"").Trim();
            used.Add(name);
            try
            {
                using (Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(exe) }))
                {
                }
            }
            catch (Exception x)
            {
                Ask.Tell(this, "Couldn't open " + name, x.Message);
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
            string f = FilePicker.Pick(this, Drive.Carried ? "Files on this drive" : "Open a file",
                Drive.Carried ? Drive.Root
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), n => true);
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
                foreach (var v in Application.OpenForms.OfType<Viewer>().ToList())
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
