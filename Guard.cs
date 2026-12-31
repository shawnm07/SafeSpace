// The live check. Runs in the controller for as long as the private desktop is open and looks for anything that got in.
//
//  Threat   something is on the private desktop, inside a private app or newly running as admin, and Windows can't
//  confirm who made it.
//           The private desktop closes itself.
//  Caution  something known that weakens the protection, such as an admin app you left running or a microphone in use.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace SafeSpace
{
    // A small piece of memory the controller writes and the bar reads. Nobody else may change it.
    class GuardStatus : IDisposable
    {
        const int Size = 8192;
        readonly MemoryMappedFile map;
        readonly MemoryMappedViewAccessor view;
        int turn;
        static string Name(string id)
        {
            return "Local\\SafeSpace.Guard." + id;
        }

        public GuardStatus(string id, string user)
        {
            var rule = new MemoryMappedFileSecurity();
            rule.AddAccessRule(new System.Security.AccessControl.AccessRule<MemoryMappedFileRights>(
                new SecurityIdentifier(user), MemoryMappedFileRights.Read,
                System.Security.AccessControl.AccessControlType.Allow));
            map = MemoryMappedFile.CreateNew(Name(id), Size, MemoryMappedFileAccess.ReadWrite,
                MemoryMappedFileOptions.None, rule, HandleInheritability.None);
            view = map.CreateViewAccessor();
        }

        public GuardStatus(string id)
        {
            map = MemoryMappedFile.OpenExisting(Name(id), MemoryMappedFileRights.Read);
            view = map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
        }

        public void Write(int level, string text)
        {
            var b = Encoding.UTF8.GetBytes(text);
            if (b.Length > Size - 32)
                Array.Resize(ref b, Size - 32);
            view.Write(0, ++turn);
            view.Write(4, level);
            view.Write(8, System.Diagnostics.Stopwatch.GetTimestamp());
            view.Write(16, b.Length);
            view.WriteArray(24, b, 0, b.Length);
            view.Write(0, ++turn); // an odd turn means "being written"
        }

        // "age" is seconds since the last finished check. It uses the PC's uptime counter, so changing the clock can't
        // hide a stopped check.
        public bool Read(out int level, out double age, out string text)
        {
            level = 0;
            age = 0;
            text = "";
            for (int i = 0; i < 20; i++)
            {
                int t = view.ReadInt32(0);
                if (t == 0)
                    return false;
                if (t % 2 != 0)
                {
                    Thread.Sleep(2);
                    continue;
                }

                level = view.ReadInt32(4);
                age = (System.Diagnostics.Stopwatch.GetTimestamp() - view.ReadInt64(8)) / (
                    double)System.Diagnostics.Stopwatch.Frequency;
                var b = new byte[Math.Max(0, Math.Min(Size - 32, view.ReadInt32(16)))];
                view.ReadArray(24, b, 0, b.Length);
                text = Encoding.UTF8.GetString(b);
                if (view.ReadInt32(0) == t)
                    return true;
            }

            return false;
        }

        public void Dispose()
        {
            view.Dispose();
            map.Dispose();
        }
    }

    class Guard
    {
        public const int Clear = 0, Caution = 1, Threat = 2, EverySeconds = 2;
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool LookupPrivilegeValue(string s, string n, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr t);
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct PRIV
        {
            public int count;
            public long luid;
            public int attr;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr t, bool off, ref PRIV p, int len, IntPtr prev, IntPtr ret);
        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);
        [DllImport("user32.dll")]
        static extern bool EnumDesktopWindows(IntPtr desk, Native.EnumProc cb, IntPtr l);
        [DllImport("kernel32.dll")]
        static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
        [DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);
        readonly IntPtr desk, job;
        readonly bool quick, basic, services;
        readonly Engine engine = new Engine();
        readonly int self = System.Diagnostics.Process.GetCurrentProcess().Id,
            session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        readonly string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        readonly Dictionary<int, DateTime> before = new Dictionary<int, DateTime>();
        readonly HashSet<string> beforePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> cautions = new HashSet<string>(), threats = new HashSet<string>();
        bool deep;
        public Guard(IntPtr desk, IntPtr job, bool quick, bool basic)
        {
            this.desk = desk;
            this.job = job;
            this.quick = quick;
            this.basic = basic;
            services = !quick;
            if (!basic)
                AllowDebug();
            foreach (var p in Native.Processes(session))
            {
                before[p.Pid] = p.Start;
                if (p.Path != null)
                    beforePaths.Add(p.Path);
            }
        }

        // Lets the controller see which programs hold a way into others. The private desktop's own apps never get this.
        static void AllowDebug()
        {
            IntPtr t;
            if (!OpenProcessToken(Native.Myself(), 0x28, out t))
                return;
            try
            {
                var p = new PRIV
                {
                    count = 1,
                    attr = 2
                };
                if (LookupPrivilegeValue(null, "SeDebugPrivilege", out p.luid))
                    AdjustTokenPrivileges(t, false, ref p, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                Native.CloseHandle(t);
            }
        }

        // Runs until told to stop. Any failure shows up as a caution, never as "no problems".
        public volatile bool Retired;
        // the controller replaces a check that stops moving
        public long Beat = System.Diagnostics.Stopwatch.GetTimestamp();
        public double Quiet
        {
            get
            {
                return (System.Diagnostics.Stopwatch.GetTimestamp() - Interlocked.Read(ref Beat)) / (
                    double)System.Diagnostics.Stopwatch.Frequency;
            }
        }

        public void Inherit(Guard old)
        {
            Helper = old.Helper;
            foreach (var p in old.before)
                before[p.Key] = p.Value;
            foreach (var p in old.beforePaths)
                beforePaths.Add(p);
            foreach (var t in old.threats.ToArray())
                threats.Add(t);
        }

        public void Watch(GuardStatus status, WaitHandle stop)
        {
            do
            {
                int level;
                string text;
                try
                {
                    Check(out level, out text);
                }
                catch (Exception x)
                {
                    level = threats.Count > 0 ? Threat : Caution;
                    text = string.Join("\n",
                        threats.Concat(new[] { "The live check had a problem and will try again ("
                        + x.GetType().Name + ")." }));
                }

                if (Retired)
                    return;
                status.Write(level, text);
                Interlocked.Exchange(ref Beat, System.Diagnostics.Stopwatch.GetTimestamp());
            }
            while (!Pause(stop));
        }

        // Between two checks, only new programs are looked at, ten times a second. Otherwise one that reaches in and
        // quits right away could slip through.
        [DllImport("kernel32.dll", EntryPoint = "K32EnumProcesses")]
        static extern bool EnumProcesses([Out] int[] ids, int size, out int used);
        [DllImport("kernel32.dll")]
        static extern bool ProcessIdToSessionId(int pid, out int session);
        readonly int[] ids = new int[8192];
        HashSet<int> seenIds;
        bool Pause(WaitHandle stop)
        {
            for (int i = 0; i < EverySeconds * 10; i++)
            {
                if (stop.WaitOne(100))
                    return true;
                try
                {
                    if (Arrivals())
                        return false;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            return false;
        }

        // True when something unsigned has just started, so the full check runs at once.
        bool Arrivals()
        {
            int used;
            if (!EnumProcesses(ids, ids.Length * 4, out used))
                return false;
            var now = new HashSet<int>(ids.Take(used / 4));
            var old = seenIds;
            seenIds = now;
            if (old == null)
                return false;
            bool look = false;
            foreach (int pid in now.Where(p => p > 4 && !old.Contains(p)))
            {
                Alive();
                int s;
                string path = Native.ImagePath(pid);
                bool admin = Native.HasAdminRights(pid);
                if (path == null || // asked first, because it may be gone in a moment
 !ProcessIdToSessionId(pid, out s) || s != session || pid == Helper || Same(path) || Ours(pid) || System_(path, pid))
                    continue;
                bool script = engine.IsScript(new Proc { Pid = pid, Path = path, Name = Name(path) });
                if (Engine.Trusted(path) && !script)
                    continue;
                if (admin && !beforePaths.Contains(path))
                    threats.Add(StartedAsAdmin(Name(path), script));
                look = true;
            }

            return look;
        }

        static string StartedAsAdmin(string name, bool script)
        {
            return name + " started with admin rights" + (script ? " and can run scripts." : ". It isn't signed.");
        }

        // Programs with a visible window on that desktop.
        public static HashSet<int> Showing(IntPtr desk)
        {
            var r = new HashSet<int>();
            EnumDesktopWindows(desk, delegate (IntPtr h, IntPtr l)
            {
                uint p;
                if (Native.IsWindowVisible(h))
                {
                    Native.GetWindowThreadProcessId(h, out p);
                    r.Add((int)p);
                }

                return true;
            }, IntPtr.Zero);
            return r;
        }

        public Func<List<string>> Leaks = () => new List<string>(); // private apps whose internet block failed
        public int Helper; // SafeSpace's own rescue process
        public bool Alarmed
        {
            get
            {
                return threats.Count > 0;
            }
        }

        void Alive()
        {
            Interlocked.Exchange(ref Beat, System.Diagnostics.Stopwatch.GetTimestamp());
        } // a slow check is not a frozen one

        bool Ours(int pid)
        {
            if (pid == self)
                return true;
            IntPtr h = Native.OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero)
                return false;
            try
            {
                bool inside;
                return IsProcessInJob(h, job, out inside) && inside;
            }
            finally
            {
                Native.CloseHandle(h);
            }
        }

        static string Name(string path)
        {
            return Path.GetFileNameWithoutExtension(path);
        }

        // Windows' own programs, security software and hardware makers' signed tools. Script hosts never count.
        bool System_(string path, int pid)
        {
            var p = new Proc
            {
                Pid = pid,
                Path = path,
                Name = Name(path)
            };
            return !engine.IsScript(p)
                && ((path.StartsWith(winDir, StringComparison.OrdinalIgnoreCase) && Engine.Trusted(path))
                || engine.IsKeep(p));
        }

        public void Check(out int level, out string text)
        {
            cautions.Clear();
            var all = Native.Processes(session);
            var ours = new HashSet<int>(all.Where(p => Ours(p.Pid)).Select(p => p.Pid))
            {
                self
            };
            if (Helper != 0)
                ours.Add(Helper);
            Windows_(ours);
            Admins(all, ours);
            Modules(all.Where(p => ours.Contains(p.Pid) && p.Pid != self));
            if (!basic)
                Handles(ours);
            Recorders(all, ours);
            foreach (var p in all.Where(p => ours.Contains(p.Pid) && p.Pid != self && engine.IsAi(p)))
                cautions.Add(p.Name + ", an AI helper, was started by an app on this desktop.");
            foreach (var s in Engine.Sensors())
                cautions.Add(s + ".");
            if (services)
                foreach (var s in engine.AiRunning())
                    cautions.Add(Engine.ServiceTitle(s) + " is running.");
            foreach (var s in Leaks())
                cautions.Add(s + ".");
            if (quick)
                cautions.Add("Your other apps are still running, because you chose the quick level.");
            if (basic)
                cautions.Add("Opened without admin permission, so protection and this check are weaker.");
            else if (!deep)
                cautions.Add("This PC doesn't let SafeSpace check who is looking into other programs.");
            level = threats.Count > 0 ? Threat : cautions.Count > 0 ? Caution : Clear;
            text = string.Join("\n", threats.Count > 0 ? threats : cautions);
        }

        // To listen to keys or take pictures here, a program has to tie one of its threads to this desktop, even if it
        // never shows a window.
        [StructLayout(LayoutKind.Sequential)]
        struct ThreadInfo
        {
            public int size, used, id, owner, prio, delta, flags;
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr CreateToolhelp32Snapshot(uint what, int pid);
        [DllImport("kernel32.dll")]
        static extern bool Thread32First(IntPtr s, ref ThreadInfo t);
        [DllImport("kernel32.dll")]
        static extern bool Thread32Next(IntPtr s, ref ThreadInfo t);
        [DllImport("user32.dll")]
        static extern IntPtr GetThreadDesktop(int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetUserObjectInformation(IntPtr h, int what, System.Text.StringBuilder s, int size,
            out int need);
        static string NameOf(IntPtr d)
        {
            var s = new System.Text.StringBuilder(256);
            int n;
            return d != IntPtr.Zero && GetUserObjectInformation(d, 2, s, 512, out n) ? s.ToString() : null;
        }

        HashSet<int> Attached()
        {
            var res = new HashSet<int>();
            string here = NameOf(desk);
            IntPtr snap = CreateToolhelp32Snapshot(4, 0);
            if (here == null || snap == (IntPtr)(-1))
                return res;
            var names = new Dictionary<IntPtr, bool>();
            try
            {
                var t = new ThreadInfo();
                t.size = Marshal.SizeOf(t);
                for (bool more = Thread32First(snap, ref t); more; more = Thread32Next(snap, ref t))
                {
                    if (t.owner <= 4 || res.Contains(t.owner))
                        continue;
                    IntPtr d = GetThreadDesktop(t.id);
                    if (d == IntPtr.Zero)
                        continue;
                    bool same;
                    if (!names.TryGetValue(d, out same))
                        names[d] = same = NameOf(d) == here;
                    if (same)
                        res.Add(t.owner);
                }
            }
            finally
            {
                Native.CloseHandle(snap);
            }

            return res;
        }

        // Programs on the private desktop that weren't opened from its bar.
        void Windows_(HashSet<int> ours)
        {
            var pids = new HashSet<int>();
            EnumDesktopWindows(desk, delegate (IntPtr h, IntPtr l)
            {
                uint p;
                Native.GetWindowThreadProcessId(h, out p);
                pids.Add((int)p);
                return true;
            }, IntPtr.Zero);
            var shown = new HashSet<int>(pids);
            pids.UnionWith(Attached());
            foreach (var pid in pids.Where(p => p > 4 && !ours.Contains(p) && !Ours(p)))
            {
                string path = Native.ImagePath(pid);
                if (path == null || System_(path, pid) || Same(path))
                    continue;
                if (Engine.Trusted(path))
                    cautions.Add(Name(path)
                        + (shown.Contains(pid) ? " has a window on the private desktop."
                        : " is connected to the private desktop."));
                else
                    threats.Add(Name(path) + " got onto the private desktop. It isn't signed.");
            }
        }

        static string Folder(Environment.SpecialFolder f)
        {
            return Environment.GetFolderPath(f) + "\\";
        }

        static bool Same(string path)
        {
            return string.Equals(path, Drive.Exe, StringComparison.OrdinalIgnoreCase);
        }

        void Admins(List<Proc> all, HashSet<int> ours)
        {
            foreach (var p in all.Where(p => p.Locked && !ours.Contains(p.Pid) && !Same(p.Path)))
            {
                if (System_(p.Path, p.Pid))
                    continue;
                DateTime t;
                // restarting itself is normal
                bool old = (before.TryGetValue(p.Pid, out t) && t == p.Start) || beforePaths.Contains(p.Path);
                if (!old && (!Engine.Trusted(p.Path) || engine.IsScript(p)))
                    threats.Add(StartedAsAdmin(p.Name, engine.IsScript(p)));
                else
                    cautions.Add(p.Name + " is running as admin and could see what you do.");
            }
        }

        // Code loaded into the private apps from somewhere it shouldn't be.
        // Parts that sit beside an unsigned program the user agreed to open are only mentioned. Beside the kit's own
        // KeePassXC, everything has to be signed.
        readonly HashSet<string> fine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The file Windows itself says is behind a loaded part. The name a program lists can be made up, by malware or
        // by Office, which shows its parts under a folder that isn't there.
        [DllImport("kernel32.dll", EntryPoint = "K32GetMappedFileNameW", CharSet = CharSet.Unicode)]
        static extern int GetMappedFileName(IntPtr p, IntPtr at, System.Text.StringBuilder s, int n);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int QueryDosDevice(string drive, System.Text.StringBuilder s, int n);
        static string RealFile(IntPtr p, IntPtr at)
        {
            var s = new System.Text.StringBuilder(2048);
            if (p == IntPtr.Zero || GetMappedFileName(p, at, s, 2048) == 0)
                return null;
            string f = s.ToString();
            foreach (var d in Environment.GetLogicalDrives())
            {
                var v = new System.Text.StringBuilder(1024);
                if (QueryDosDevice(d.Substring(0, 2), v, 1024) > 0
                    && f.StartsWith(v + "\\", StringComparison.OrdinalIgnoreCase))
                    return d.Substring(0, 2) + f.Substring(v.Length);
            }

            return null;
        }

        void Modules(IEnumerable<Proc> apps)
        {
            foreach (var p in apps)
                try
                {
                    string main = null, own = null;
                    IntPtr h = Native.OpenProcess(0x410, false, p.Pid);
                    try
                    {
                        using (var x = System.Diagnostics.Process.GetProcessById(p.Pid))
                            // the first look at a large app checks hundreds of files
                            foreach (System.Diagnostics.ProcessModule m in x.Modules)
                                using (m)
                                {
                                    Alive();
                                    string f = RealFile(h, m.BaseAddress) ?? m.FileName;
                                    if (main == null)
                                    {
                                        main = m.FileName;
                                        own = Path.GetDirectoryName(f) + "\\";
                                        continue;
                                    }

                                    if (fine.Contains(f))
                                        continue;
                                    bool beside = f.StartsWith(own, StringComparison.OrdinalIgnoreCase);
                                    if (f.StartsWith(winDir + "assembly\\", StringComparison.OrdinalIgnoreCase)
                                        || Engine.Trusted(f))
                                    {
                                        fine.Add(f);
                                        continue;
                                    } // .NET's own cache is never signed

                                    bool locked = new[]
                                    {
                                        winDir,
                                        Folder(Environment.SpecialFolder.ProgramFiles),
                                        Folder(Environment.SpecialFolder.ProgramFilesX86)
                                    // only an admin could have put it there
                                    }.Any(d => f.StartsWith(d, StringComparison.OrdinalIgnoreCase));
                                    if (!locked && (beside ? main.Equals(Drive.Kit, StringComparison.OrdinalIgnoreCase)
                                        : f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                                        threats.Add(Path.GetFileName(f) + " was loaded into " + p.Name
                                            + ". It isn't signed.");
                                    else
                                        cautions.Add(Path.GetFileName(f) + ", an unsigned part, was loaded into "
                                            + p.Name + ".");
                                }
                    }
                    finally
                    {
                        if (h != IntPtr.Zero)
                            Native.CloseHandle(h);
                    }
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    if (!basic && Native.ImagePath(p.Pid) != null)
                        cautions.Add("What " + p.Name + " has loaded couldn't be checked.");
                }
                catch (InvalidOperationException)
                {
                }
                catch (ArgumentException)
                {
                } // the app was just closing
        }

        // Windows' newer recording feature can be pointed at one window, also on another desktop, and only the app that
        // owns a window can refuse.
        // Recordings of the whole screen come out black (see Shade), but not those, so any program that has the feature
        // loaded is reported.
        [DllImport("kernel32.dll", EntryPoint = "K32EnumProcessModulesEx")]
        static extern bool EnumProcessModulesEx(IntPtr p, [Out] IntPtr[] list, int size, out int need, int which);
        [DllImport("kernel32.dll", EntryPoint = "K32GetModuleBaseNameW", CharSet = CharSet.Unicode)]
        static extern int GetModuleBaseName(IntPtr p, IntPtr m, System.Text.StringBuilder s, int n);
        readonly IntPtr[] parts = new IntPtr[4096];
        // what was already looked at, so each round only reads new parts
        readonly Dictionary<string, HashSet<IntPtr>> read = new Dictionary<string, HashSet<IntPtr>>();
        bool Records(int pid, HashSet<IntPtr> old)
        {
            IntPtr p = Native.OpenProcess(0x410, false, pid);
            if (p == IntPtr.Zero)
                return false;
            try
            {
                int need;
                if (!EnumProcessModulesEx(p, parts, parts.Length * IntPtr.Size, out need, 3))
                    return false;
                var s = new System.Text.StringBuilder(64);
                for (int i = 0; i < Math.Min(parts.Length, need / IntPtr.Size); i++)
                    if (!old.Contains(parts[i]) && GetModuleBaseName(p, parts[i], s, 64) > 0)
                    {
                        if (s.ToString().Equals("GraphicsCapture.dll", StringComparison.OrdinalIgnoreCase))
                            return true;
                        old.Add(parts[i]);
                    }

                return false;
            }
            finally
            {
                Native.CloseHandle(p);
            }
        }

        void Recorders(List<Proc> all, HashSet<int> ours)
        {
            var now = new HashSet<string>();
            var spent = System.Diagnostics.Stopwatch.StartNew();
            foreach (var p in all.Where(p => !ours.Contains(p.Pid) && p.Path != null && !Same(p.Path)))
            {
                Alive();
                string key = p.Pid + "|" + p.Start.Ticks;
                HashSet<IntPtr> old;
                now.Add(key);
                if (!read.TryGetValue(key, out old) && spent.ElapsedMilliseconds > 500)
                    continue; // the first look at everything is spread out, so it never holds up the other checks
                if (old == null)
                    read[key] = old = new HashSet<IntPtr>();
                if (!Records(p.Pid, old))
                    continue;
                bool signed = Engine.Trusted(p.Path) && !engine.IsScript(p), known = before.ContainsKey(p.Pid);
                if (!signed && !known)
                    threats.Add(p.Name + " started Windows' screen recording feature. It isn't signed.");
                else
                    cautions.Add(p.Name + (" is using Windows' screen recording feature and could record a private "
                        + "window. Close it to be sure."));
            }

            foreach (var k in read.Keys.Where(k => !now.Contains(k)).ToList())
                read.Remove(k);
        }

        // Who holds a way into the private desktop or into the memory of its apps? This also sees programs that have
        // admin rights.
        IntPtr buf;
        int cap = 16 << 20;
        void Handles(HashSet<int> ours)
        {
            if (IntPtr.Size != 8)
                return;
            var held = new List<IntPtr>();
            var mine = new Dictionary<long, int>(); // our own handle -> which app it points at (0 = the desktop)
            try
            {
                mine[desk.ToInt64()] = 0;
                foreach (var pid in ours)
                {
                    IntPtr h = Native.OpenProcess(0x1000, false, pid);
                    if (h != IntPtr.Zero)
                    {
                        held.Add(h);
                        mine[h.ToInt64()] = pid;
                    }
                }

                int need, r;
                if (buf == IntPtr.Zero)
                    buf = Marshal.AllocHGlobal(cap);
                while ((r = NtQuerySystemInformation(64, buf, cap, out need)) == unchecked((int)0xC0000004)
                    && cap < 512 << 20)
                {
                    Marshal.FreeHGlobal(buf);
                    buf = IntPtr.Zero;
                    cap = Math.Max(cap * 2, need + (1 << 20));
                    buf = Marshal.AllocHGlobal(cap);
                }

                if (r != 0)
                {
                    deep = false;
                    return;
                }

                long n = Marshal.ReadInt64(buf), at = buf.ToInt64() + 16;
                var target = new Dictionary<long, int>();
                for (long i = 0; i < n; i++)
                {
                    var e = (IntPtr)(at + i * 40);
                    int who;
                    if (Marshal.ReadInt64(e, 8) == self && mine.TryGetValue(Marshal.ReadInt64(e, 16), out who))
                    {
                        long o = Marshal.ReadInt64(e);
                        if (o != 0)
                            target[o] = who;
                    }
                }

                deep = target.Count > 1;
                if (!deep)
                    return;
                var seen = new Dictionary<int, int>(); // program -> 1 memory, 2 desktop
                for (long i = 0; i < n; i++)
                {
                    var e = (IntPtr)(at + i * 40);
                    int who;
                    if (!target.TryGetValue(Marshal.ReadInt64(e), out who))
                        continue;
                    int pid = (int)Marshal.ReadInt64(e, 8);
                    if (pid <= 4 || ours.Contains(pid))
                        continue;
                    if (who != 0 && (Marshal.ReadInt32(e, 24) & 0x72) == 0)
                        continue;
                    int was;
                    seen.TryGetValue(pid, out was);
                    seen[pid] = was | (who == 0 ? 2 : 1); // 0x72: read, write, copy handles, start code
                }

                foreach (var s in seen)
                {
                    Alive();
                    string path = Native.ImagePath(s.Key);
                    if (path == null || Same(path) || System_(path, s.Key) || Ours(s.Key))
                        continue;
                    string name = Name(path),
                        what = (s.Value & 2) != 0 ? " can reach the private desktop" : " can look inside a private app";
                    var p = new Proc
                    {
                        Pid = s.Key,
                        Path = path,
                        Name = name
                    };
                    bool remote = engine.IsCapture(p), known = before.ContainsKey(s.Key), signed = Engine.Trusted(path)
                        && !engine.IsScript(p);
                    // An app you already left running may glance at other programs for harmless reasons. Reaching for
                    // this desktop is different.
                    if ((s.Value & 2) != 0 && (remote || !signed))
                        threats.Add(name + what
                            + (remote ? " and can capture or control screens." : ". It isn't signed."));
                    else if (!known && !signed)
                        threats.Add(name + what + ". It isn't signed.");
                    else
                        cautions.Add(name + what + ".");
                }
            }
            finally
            {
                foreach (var h in held)
                    Native.CloseHandle(h);
            }
        }
    }

    // The status light on the bar. Click it to see why it has that color.
    class StatusPill : System.Windows.Forms.Button
    {
        public System.Drawing.Color Tint = Look.Dim;
        bool over;
        public StatusPill()
        {
            SetStyle(System.Windows.Forms.ControlStyles.AllPaintingInWmPaint
                | System.Windows.Forms.ControlStyles.OptimizedDoubleBuffer
                | System.Windows.Forms.ControlStyles.UserPaint, true);
            Size = new System.Drawing.Size(Look.Px(178), Look.Px(36));
            Font = new System.Drawing.Font("Segoe UI Semibold", 9.75f);
            Margin = new System.Windows.Forms.Padding(0, 0, Look.Px(12), 0);
            Text = "Checking\u2026";
        }

        public void Set(int level, int count)
        {
            var c = level == Guard.Threat ? Look.Red : level == Guard.Caution ? Look.Amber : level == Guard.Clear
                ? Look.Accent : Look.Dim;
            string t = level == Guard.Threat ? "Threat found" : level == Guard.Caution
                ? (count == 1 ? "1 caution" : count + " cautions") : level == Guard.Clear ? "No problems found"
                : "Checking\u2026";
            if (c == Tint && t == Text)
                return;
            Tint = c;
            Text = t;
            AccessibleName = "Live check: " + t;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            over = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            over = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(System.Windows.Forms.PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = new System.Drawing.RectangleF(1, 1, Width - 3, Height - 3);
            using (var p = Look.Round(r, Look.Px(12)))
            using (var b = new System.Drawing.SolidBrush(Look.Mix(Look.Panel, Tint, over ? .2f : .11f)))
            using (var n = new System.Drawing.Pen(Look.Mix(Look.Panel, Tint, Focused || over ? 1f : .45f), Look.Scale))
            {
                g.FillPath(b, p);
                g.DrawPath(n, p);
            }

            Look.Shield(g, new System.Drawing.RectangleF(Look.Px(9), Look.Px(6), Look.Px(21), Look.Px(24)), Tint,
                Tint != Look.Red);
            System.Windows.Forms.TextRenderer.DrawText(g, Text, Font,
                new System.Drawing.Rectangle(Look.Px(36), 0, Width - Look.Px(40), Height), Tint,
                System.Windows.Forms.TextFormatFlags.VerticalCenter | System.Windows.Forms.TextFormatFlags.Left
                | System.Windows.Forms.TextFormatFlags.EndEllipsis);
        }
    }

    // Covers everything on the private desktop after a threat, so nothing private stays on screen.
    class Cover : System.Windows.Forms.Form
    {
        readonly System.Windows.Forms.Label body = new System.Windows.Forms.Label();
        readonly System.Windows.Forms.FlowLayoutPanel row = new System.Windows.Forms.FlowLayoutPanel();
        public string Choice = "";
        public Cover(string reasons)
        {
            AutoScaleMode = System.Windows.Forms.AutoScaleMode.None;
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = System.Windows.Forms.FormStartPosition.Manual;
            Bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            BackColor = Look.Mix(Look.Bg, Look.Red, .06f);
            ForeColor = Look.Text;
            Font = new System.Drawing.Font("Segoe UI", 10.5f);
            Text = "SafeSpace alert";
            var s = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            int w = Look.Px(560);
            var box = new System.Windows.Forms.TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                MaximumSize = new System.Drawing.Size(w, 0),
                MinimumSize = new System.Drawing.Size(w, 0),
                Location = new System.Drawing.Point(s.X - Bounds.X + (s.Width - w) / 2, s.Y - Bounds.Y + s.Height / 5)
            };
            var mark = new ShieldMark
            {
                Tint = Look.Red,
                Locked = false,
                Size = new System.Drawing.Size(Look.Px(84), Look.Px(96)),
                Margin = new System.Windows.Forms.Padding(0, 0, 0, Look.Px(16))
            };
            box.Controls.Add(mark);
            box.Controls.Add(new System.Windows.Forms.Label { Text = "Something got through", AutoSize = true,
                ForeColor = Look.Red, Font = new System.Drawing.Font("Segoe UI Semibold", 20f),
                Margin = new System.Windows.Forms.Padding(0, 0, 0, Look.Px(8)) });
            box.Controls.Add(new System.Windows.Forms.Label { Text = reasons, AutoSize = true,
                MaximumSize = new System.Drawing.Size(w, 0), UseMnemonic = false,
                Font = new System.Drawing.Font("Segoe UI Semibold", 11f),
                Margin = new System.Windows.Forms.Padding(0, 0, 0, Look.Px(12)) });
            body.AutoSize = true;
            body.MaximumSize = new System.Drawing.Size(w, 0);
            body.ForeColor = Look.Dim;
            body.UseMnemonic = false;
            body.Margin = new System.Windows.Forms.Padding(0, 0, 0, Look.Px(22));
            body.Text = "Closing your private apps now\u2026";
            box.Controls.Add(body);
            row.AutoSize = true;
            row.WrapContents = false;
            row.Margin = new System.Windows.Forms.Padding(0);
            box.Controls.Add(row);
            Controls.Add(box);
        }

        public void Offer(string text, params string[] choices)
        {
            Choice = "";
            body.Text = text;
            row.Controls.Clear();
            bool first = true;
            foreach (var c in choices)
            {
                string pick = c;
                var b = new Pill(c, first);
                first = false;
                b.Click += delegate
                {
                    Choice = pick;
                };
                row.Controls.Add(b);
            }

            if (row.Controls.Count > 0)
                row.Controls[0].Focus();
        }
    }
}
