// SafeSpace engine: finds apps, closes them, remembers how to bring them back.
// It never reads clipboard contents, window titles, keystrokes or documents.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace SafeSpace
{
    static class Native
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")]
        public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms,
            out IntPtr res);
        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr h, uint f, StringBuilder s, ref uint n);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetApplicationUserModelId(IntPtr h, ref uint n, StringBuilder s);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetPackageFamilyName(IntPtr h, ref uint n, StringBuilder s);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetCurrentPackageFullName(ref uint n, StringBuilder s);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFO
        {
            public int cb;
            public string r, desktop, title;
            public int x, y, xs, ys, xc, yc, fill, flags;
            public short show, r2;
            public IntPtr r3, i, o, e;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int pid, tid;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit,
            uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll")]
        public static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);
        [DllImport("kernel32.dll")]
        public static extern bool ProcessIdToSessionId(int pid, out int s);
        [DllImport("ntdll.dll")]
        static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32
        {
            public int size, usage, pid;
            public IntPtr heap;
            public int module, threads, ppid, pri, flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string exe;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint f, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
        static extern bool Process32First(IntPtr h, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
        static extern bool Process32Next(IntPtr h, ref PROCESSENTRY32 e);
        public static List<Proc> Processes(int session)
        {
            var list = new List<Proc>();
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);
            if (snap == (IntPtr)(-1))
                throw new System.ComponentModel.Win32Exception();
            try
            {
                var pe = new PROCESSENTRY32();
                pe.size = Marshal.SizeOf(typeof(PROCESSENTRY32));
                for (bool ok = Process32First(snap, ref pe); ok; ok = Process32Next(snap, ref pe))
                {
                    int s;
                    if (pe.pid == 0 || !ProcessIdToSessionId(pe.pid, out s) || s != session)
                        continue;
                    IntPtr h = OpenProcess(0x1000, false, pe.pid);
                    if (h == IntPtr.Zero)
                        continue;
                    try
                    {
                        var p = new Proc
                        {
                            Pid = pe.pid,
                            Ppid = pe.ppid,
                            Name = Path.GetFileNameWithoutExtension(pe.exe)
                        };
                        uint n = 1024;
                        var sb = new StringBuilder(1024);
                        if (!QueryFullProcessImageName(h, 0, sb, ref n))
                            continue;
                        p.Path = sb.ToString();
                        long c, x, k, u;
                        if (GetProcessTimes(h, out c, out x, out k, out u))
                            p.Start = DateTime.FromFileTime(c);
                        p.Cmd = CommandLine(h);
                        p.Locked = HasAdminRights(h);
                        list.Add(p);
                    }
                    finally
                    {
                        CloseHandle(h);
                    }
                }
            }
            finally
            {
                CloseHandle(snap);
            }

            return list;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr t);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr t, int cls, out int v, int len, out int ret);
        static bool HasAdminRights(IntPtr h)
        {
            IntPtr t;
            if (!OpenProcessToken(h, 8, out t))
                return true; // Windows won't let us look: it outranks us
            try
            {
                int v, r;
                return GetTokenInformation(t, 20, out v, 4, out r) && v != 0;
            }
            finally
            {
                CloseHandle(t);
            }
        }

        static string CommandLine(IntPtr h)
        {
            int len;
            NtQueryInformationProcess(h, 60, IntPtr.Zero, 0, out len);
            if (len <= 0 || len > 200000)
                return null;
            IntPtr b = Marshal.AllocHGlobal(len);
            try
            {
                if (NtQueryInformationProcess(h, 60, b, len, out len) != 0)
                    return null;
                int chars = (ushort)Marshal.ReadInt16(b) / 2;
                IntPtr str = Marshal.ReadIntPtr(b, IntPtr.Size);
                return str == IntPtr.Zero ? null : Marshal.PtrToStringUni(str, chars);
            }
            finally
            {
                Marshal.FreeHGlobal(b);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct TRUST_FILE
        {
            public uint cb;
            public string path;
            public IntPtr h, subject;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TRUST_DATA
        {
            public uint cb;
            public IntPtr a, b;
            public uint ui, revoke, choice;
            public IntPtr file;
            public uint action;
            public IntPtr state, url;
            public uint flags, context;
            public IntPtr sig;
        }

        [DllImport("wintrust.dll")]
        static extern int WinVerifyTrust(IntPtr wnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref TRUST_DATA d);
        public static bool SignatureValid(string path) // offline check, nothing is sent anywhere
        {
            var f = new TRUST_FILE
            {
                path = path
            };
            f.cb = (uint)Marshal.SizeOf(typeof(TRUST_FILE));
            IntPtr pf = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TRUST_FILE)));
            Marshal.StructureToPtr(f, pf, false);
            try
            {
                var d = new TRUST_DATA
                {
                    ui = 2,
                    choice = 1,
                    file = pf,
                    flags = 0x1010
                };
                d.cb = (uint)Marshal.SizeOf(typeof(TRUST_DATA));
                return WinVerifyTrust((IntPtr)(-1), new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"), ref d) == 0;
            }
            finally
            {
                Marshal.DestroyStructure(pf, typeof(TRUST_FILE));
                Marshal.FreeHGlobal(pf);
            }
        }

        [DllImport("kernel32.dll")]
        public static extern ulong GetTickCount64();
        public static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero)
                return null;
            try
            {
                uint n = 1024;
                var sb = new StringBuilder(1024);
                return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static void PackageInfo(int pid, out string aumid, out string family)
        {
            aumid = null;
            family = null;
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero)
                return;
            try
            {
                uint n = 512;
                var sb = new StringBuilder(512);
                if (GetApplicationUserModelId(h, ref n, sb) == 0)
                    aumid = sb.ToString();
                n = 512;
                sb = new StringBuilder(512);
                if (GetPackageFamilyName(h, ref n, sb) == 0)
                    family = sb.ToString();
            }
            finally
            {
                CloseHandle(h);
            }
        }

        // True when started from inside a packaged app. Windows then gives this
        // program a private copy of the registry, so settings would not really change.
        public static bool InsidePackage()
        {
            uint n = 0;
            return GetCurrentPackageFullName(ref n, null) == 122;
        }

        [DllImport("user32.dll")]
        static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [StructLayout(LayoutKind.Sequential)]
        struct Box
        {
            public int l, t, r, b;
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
        static extern bool WindowBox(IntPtr h, out Box r);
        // Windows draws many Store apps inside a frame that belongs to another process. Finds the app behind the frame.
        static void Framed(IntPtr h, Action<int> found)
        {
            var c = new StringBuilder(64);
            GetClassName(h, c, 64);
            if (c.ToString() != "ApplicationFrameWindow")
                return;
            uint own, pid;
            GetWindowThreadProcessId(h, out own);
            EnumChildWindows(h, delegate (IntPtr k, IntPtr l)
            {
                GetWindowThreadProcessId(k, out pid);
                if (pid != own)
                    found((int)pid);
                return true;
            }, IntPtr.Zero);
        }

        // Programs the user can see something of, including untitled loading screens.
        public static HashSet<int> OnScreen()
        {
            var r = new HashSet<int>();
            EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                int cloaked;
                Box b;
                uint pid;
                if (!IsWindowVisible(h) || (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0)
                    || !WindowBox(h, out b) || b.r - b.l < 100 || b.b - b.t < 50)
                    return true;
                GetWindowThreadProcessId(h, out pid);
                r.Add((int)pid);
                Framed(h, p => r.Add(p));
                return true;
            }, IntPtr.Zero);
            return r;
        }

        public static Dictionary<int, List<IntPtr>> Windows(bool visibleOnly)
        {
            var map = new Dictionary<int, List<IntPtr>>();
            EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (visibleOnly)
                {
                    int cloaked;
                    if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0)
                        return true;
                    if ((GetWindowLong(h, -20) & 0x80) != 0)
                        return true;
                    if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0)
                        return true;
                }

                uint pid;
                GetWindowThreadProcessId(h, out pid);
                List<IntPtr> list;
                if (!map.TryGetValue((int)pid, out list))
                {
                    list = new List<IntPtr>();
                    map[(int)pid] = list;
                }

                list.Add(h);
                if (visibleOnly)
                    Framed(h, p =>
                    {
                        List<IntPtr> own;
                        if (!map.TryGetValue(p, out own))
                        {
                            own = new List<IntPtr>();
                            map[p] = own;
                        }

                        if (!own.Contains(h))
                            own.Add(h);
                    });
                return true;
            }, IntPtr.Zero);
            return map;
        }
    }

    class Proc
    {
        public int Pid, Ppid;
        public string Name, Path, Cmd, Aumid, Family, Script;
        public DateTime Start;
        public bool Window, Locked;
    }

    enum Cat
    {
        Admin,
        AI,
        Voice,
        Input,
        Calls,
        Sync,
        Background,
        Open,
        Keep
    }

    class AppGroup
    {
        public string Key, Title, Note;
        public Cat Cat;
        public bool DefaultOn, Force, HasWindow, ScriptHost, OnDemand, Unsigned;
        public List<Proc> Members = new List<Proc>();
        public List<Proc> Roots = new List<Proc>();
    }

    class Launch
    {
        public string Kind, Target, Cmd, Title;
    }

    class SavedState
    {
        public DateTime Created;
        public string Session = "";
        public bool Quick;
        public bool ClipHad;
        public int ClipVal;
        public List<string> Services = new List<string>();
        public List<string> Blocked = new List<string>();
        public List<Launch> Launches = new List<Launch>();
        public List<string[]> Settings = new List<string[]>(); // key, name, value before ("" = not set)
        static string E(string s)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));
        }

        static string D(string s)
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(s));
        }

        public void Save(string file)
        {
            var sb = new StringBuilder();
            sb.AppendLine("T|" + Created.Ticks + "|" + E(Session));
            sb.AppendLine("C|" + (ClipHad ? 1 : 0) + "|" + ClipVal);
            if (Quick)
                sb.AppendLine("M|1");
            foreach (var s in Services)
                sb.AppendLine("S|" + E(s));
            foreach (var s in Settings)
                sb.AppendLine("Q|" + E(s[0]) + "|" + E(s[1]) + "|" + s[2]);
            foreach (var s in Blocked)
                sb.AppendLine("B|" + E(s));
            foreach (var l in Launches)
                sb.AppendLine("L|" + l.Kind + "|" + E(l.Target) + "|" + E(l.Cmd) + "|" + E(l.Title));
            // Encrypted for this Windows user, because command lines can hold private details.
            byte[] b = ProtectedData.Protect(Encoding.UTF8.GetBytes(sb.ToString()), null,
                DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + ".tmp";
            File.WriteAllBytes(tmp, b);
            if (File.Exists(file))
                File.Replace(tmp, file, null);
            else
                File.Move(tmp, file);
        }

        public static SavedState Load(string file)
        {
            var st = new SavedState();
            string t = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), null,
                DataProtectionScope.CurrentUser));
            foreach (var line in t.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = line.Split('|');
                if (p[0] == "T")
                {
                    st.Created = new DateTime(long.Parse(p[1]));
                    st.Session = D(p[2]);
                }
                else if (p[0] == "C")
                {
                    st.ClipHad = p[1] == "1";
                    st.ClipVal = int.Parse(p[2]);
                }
                else if (p[0] == "M")
                    st.Quick = true;
                else if (p[0] == "S")
                    st.Services.Add(D(p[1]));
                else if (p[0] == "Q")
                    st.Settings.Add(new[] { D(p[1]), D(p[2]), p[3] });
                else if (p[0] == "B")
                    st.Blocked.Add(D(p[1]));
                else if (p[0] == "L")
                    st.Launches.Add(new Launch { Kind = p[1], Target = D(p[2]), Cmd = D(p[3]), Title = D(p[4]) });
            }

            return st;
        }
    }

    class Engine
    {
        const RegexOptions IC = RegexOptions.IgnoreCase;
        // GENERAL RULES: these use what an app says about itself (publisher, product), so they work on any PC.
        static readonly Regex AiMaker =
            new Regex(
            @"anthropic|openai|anysphere|perplexity|ollama|codeium|windsurf|mistral ai|lm ?studio|element labs", IC);
        // What a program calls itself, whoever made it. "AI" must be a word of its own, in capitals.
        static readonly Regex AiWords =
            new Regex(@"(?-i:\bAI\b|\bLLM|\bGPT)|artificial intelligence|copilot|language model|chat ?bot"
            + @"|generative|\bagentic\b", IC);
        static readonly Regex CaptureWords =
            new Regex(@"clipboard|macro|hot ?key|key ?remap|screen ?(shot|record|captur|shar)|screenshot|remote "
            + @"(desktop|control|access|support)|time ?track|activity ?track|overlay|text ?expan", IC);
        static readonly Regex VoiceWords = new Regex(@"dictat|speech|transcri|voice (to|typing|assistant|control)", IC);
        static readonly Regex Security =
            new Regex(@"norton|symantec|gen digital|mcafee|bitdefender|kaspersky|\beset\b|avast|avg tech"
            + @"|malwarebytes|sophos|trend micro|crowdstrike|sentinelone|webroot|f-secure|withsecure|palo alto"
            + @"|carbon black|cylance|avira|panda sec|g data", IC);
        static readonly Regex Hardware =
            new Regex(@"^(lenovo|asus|asustek|dell|hewlett|hp inc|micro-star|msi\b|acer|samsung elec|lg elec|huawei"
            + @"|framework|realtek|intel|advanced micro|amd\b|nvidia|qualcomm|synaptics|elan micro|dolby|waves "
            + @"audio|nahimic|a-volute|cirrus|conexant|wacom)", IC);
        // KNOWN NAMES: extra hints. Nothing depends on these being installed.
        static readonly Regex KeepName =
            new Regex(@"^(keepass.*|bitwarden|1password.*|securityhealth.*|msmpeng|defender.*|tabtip.*|nv.*|rtk.*"
            + @"|igfx.*|widgetservice|widgetboard|widgets|microsoftstartfeedprovider|explorer|safespace.*|excel)$", IC);
        static readonly Regex AiName =
            new Regex(@"^(claude|chatgpt|codex.*|cowork.*|cursor|windsurf|copilot.*|m365copilot|gemini.*|ollama.*"
            + @"|lm studio|perplexity|jan|aimgr|ai|.*native-?host|extension-host)$", IC);
        static readonly Regex AiScript = new Regex(@"claude|codex|gpt|whisper|assistant|\bllm", IC);
        static readonly Regex VoiceName =
            new Regex(@"^(wispr.*|superwhisper|dragon.*|natspeak|otter.*|voiceaccess|talon)$", IC);
        static readonly Regex InputName =
            new Regex(@"^(streamdeck.*|lghub.*|logioptions.*|steelseries.*|razer.*|icue|autohotkey.*|powertoys.*"
            + @"|obs(32|64)|sharex|snippingtool|greenshot|lightshot|loom|hubstaff.*|clockify.*|gamebar.*|overwolf.*"
            + @"|ditto|copyq|espanso.*|tailscale.*|quickassist|teamviewer.*|anydesk|rustdesk|parsec.*)$", IC);
        static readonly Regex Calls = new Regex(@"^(zoom|ms-teams|teams|discord|slack|webex.*|skype)$", IC);
        static readonly Regex SyncOn =
            new Regex(@"^(onedrive|filecoauth|crossdevice.*|phoneexperiencehost|googledrivefs|dropbox)$", IC);
        static readonly Regex SyncOff = new Regex(@"^(icloud.*|applephotostreams|apsdaemon|secd)$", IC);
        static readonly Regex Script =
            new Regex(@"^(powershell|pwsh|cmd|wscript|cscript|python.*|node|bash|sh|java|javaw)$", IC);
        static readonly Regex Helper =
            new Regex(@"^(msedgewebview2|crashpad_handler|qtwebengineprocess|conhost|openconsole|git|gh|uv|uvx)$", IC);
        static readonly Regex NoRelaunch =
            new Regex(@"^(filecoauth|aimgr|ai|.*native-?host|extension-host|.*[-_]mcp|crossdevice.*"
            + @"|phoneexperiencehost|adobenotificationclient)$", IC);
        // Optional rules.txt beside the program: "keep: Name", "close: Name" or "ai: Name". Missing is fine.
        readonly Dictionary<string, string> rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public void LoadRules(string file)
        {
            rules.Clear();
            try
            {
                foreach (var line in File.ReadAllLines(file))
                {
                    var m = Regex.Match(line, @"^\s*(keep|close|ai)\s*:\s*(.+?)(\.exe)?\s*$", IC);
                    if (m.Success)
                        rules[m.Groups[2].Value] = m.Groups[1].Value.ToLowerInvariant();
                }
            }
            catch
            {
            }
        }

        string Rule(Proc p)
        {
            string r;
            return rules.TryGetValue(p.Name, out r) ? r : "";
        }

        readonly Dictionary<string, string[]> about = new Dictionary<string,
            string[]>(StringComparer.OrdinalIgnoreCase);
        // publisher, product + description, and the name it was built with (renaming the file doesn't change that)
        string[] About(string path)
        {
            string[] a;
            lock (about)
                if (about.TryGetValue(path, out a))
                    return a;
            a = new[]
            {
                "",
                "",
                ""
            };
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                a = new[]
                {
                    v.CompanyName ?? "",
                    (v.ProductName ?? "") + " " + (v.FileDescription ?? ""),
                    Regex.Replace(v.OriginalFilename ?? "", @"(\.exe|\.mui)+$", "", IC)
                };
            }
            catch
            {
            }

            lock (about)
                about[path] = a;
            return a;
        }

        static readonly string OwnPath = System.Windows.Forms.Application.ExecutablePath;
        static readonly string[] ProtectedFolders = new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86
        }.Select(f => Environment.GetFolderPath(f)).Where(f => f.Length > 3).Select(f => f + "\\").ToArray();
        static readonly Dictionary<string, bool> signed = new Dictionary<string,
            bool>(StringComparer.OrdinalIgnoreCase);
        public static bool Trusted(string path)
        {
            // Windows has a few folders inside its own that any program can write to.
            if (ProtectedFolders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase))
                && !Regex.IsMatch(path,
                @"\\Windows\\(Temp|Tasks|Tracing|System32\\(spool|Tasks|Microsoft\\Crypto))\\", IC))
                return true;
            string key;
            try
            {
                key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch
            {
                return false;
            }

            bool ok;
            lock (signed)
                if (signed.TryGetValue(key, out ok))
                    return ok;
            ok = Native.SignatureValid(path);
            lock (signed)
                signed[key] = ok;
            return ok;
        }

        public bool IsKeep(Proc p)
        {
            string r = Rule(p);
            if (r != "")
                return r == "keep";
            if (string.Equals(p.Path, OwnPath, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!Trusted(p.Path))
                return false;
            if (KeepName.IsMatch(p.Name))
                return true;
            if (IsScript(p) || AiName.IsMatch(p.Name) || InputName.IsMatch(p.Name) || SyncOn.IsMatch(p.Name))
                return false;
            if (p.Path.IndexOf("\\Windows Defender", StringComparison.OrdinalIgnoreCase) >= 0
                || p.Path.IndexOf("\\microsoft shared\\ink\\", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            var a = About(p.Path);
            if (AiWords.IsMatch(a[1]))
                return false; // PC makers and Windows ship AI assistants too
            return Security.IsMatch(a[0]) || Hardware.IsMatch(a[0])
                || (a[0].StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)
                && a[1].IndexOf("Operating System", StringComparison.OrdinalIgnoreCase) >= 0 && !p.Window);
        }

        public string StateFile;
        public string ClipKey = @"Software\Microsoft\Clipboard";
        public Func<AppGroup, bool> Filter = null; // optional: limits which apps are touched
        public Action<string> Log = delegate
        {
        };
        public bool ManageClipboardContents = true;
        readonly int session = Process.GetCurrentProcess().SessionId;
        readonly int self = Process.GetCurrentProcess().Id;
        readonly string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        SavedState state;
        readonly Dictionary<string, int> reclosed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<int> known = new HashSet<int>();
        // Apps already running that the user chose to leave alone: never close a new process of theirs.
        readonly HashSet<string> allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Judged against the list the user saw. Anything that started after it, even while apps were being closed, gets
        // checked by the watcher.
        List<Proc> seen;
        void NoteRunning(List<Proc> before, List<AppGroup> closed)
        {
            known.Clear();
            allowed.Clear();
            waiting.Clear();
            var gone = new HashSet<string>(closed.SelectMany(g => g.Members)
                .Where(p => !IsScript(p) && !Helper.IsMatch(p.Name)).Select(p => p.Path).Concat(state.Blocked),
                StringComparer.OrdinalIgnoreCase);
            foreach (var p in before.Where(Same))
            {
                known.Add(p.Pid);
                if (!gone.Contains(p.Path))
                    allowed.Add(p.Path);
            }
        }

        // After a crash there is no such list. Apps that should be closed are checked again, unless they have a window
        // that may hold unsaved work.
        void NoteResumed()
        {
            known.Clear();
            allowed.Clear();
            var all = Snapshot();
            var by = all.ToDictionary(p => p.Pid);
            foreach (var p in all)
            {
                bool back = state.Blocked.Contains(p.Path, StringComparer.OrdinalIgnoreCase) || Nosy(p, by);
                if (!back)
                    allowed.Add(p.Path);
                if (!back || p.Window)
                    known.Add(p.Pid);
            }
        }

        public Engine()
        {
            StateFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SafeSpace", "state.dat");
        }

        public bool IsOn
        {
            get
            {
                return state != null;
            }
        }

        // Windows settings that let it learn from, or send Microsoft samples of, what you type and write. Off in safe
        // mode, then put back.
        static readonly string[][] Quiet =
        {
            new[]
            {
                @"Software\Microsoft\Input\TIPC",
                "Enabled",
                "0"
            },
            new[]
            {
                @"Software\Microsoft\InputPersonalization",
                "RestrictImplicitTextCollection",
                "1"
            },
            new[]
            {
                @"Software\Microsoft\InputPersonalization",
                "RestrictImplicitInkCollection",
                "1"
            }
        };
        public string QuietRoot = ""; // optional: a different place for these settings
        // A registry key Windows itself discards at sign-out or restart. If it is gone, the apps we closed belong to an
        // old session.
        public string MarkKey = @"Software\SafeSpaceSession";
        string NewMark()
        {
            string id = Guid.NewGuid().ToString("N");
            Registry.CurrentUser.DeleteSubKeyTree(MarkKey, false);
            using (var k = Registry.CurrentUser.CreateSubKey(MarkKey, RegistryKeyPermissionCheck.Default,
                RegistryOptions.Volatile))
                k.SetValue("Id", id);
            return id;
        }

        bool SameSession(string id)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(MarkKey))
                return k != null && (k.GetValue("Id") as string) == id;
        }

        void Forget()
        {
            File.Delete(StateFile);
            try
            {
                Directory.Delete(Path.GetDirectoryName(StateFile));
            }
            catch
            {
            } // the folder only goes if nothing else is in it

            Registry.CurrentUser.DeleteSubKeyTree(MarkKey, false);
        }

        // ---------- finding apps ----------
        List<Proc> Snapshot()
        {
            var win = Native.Windows(true);
            var list = Native.Processes(session);
            foreach (var p in list)
                p.Window = win.ContainsKey(p.Pid);
            return list;
        }

        public bool IsCapture(Proc p)
        {
            return InputName.IsMatch(p.Name) || CaptureWords.IsMatch(About(p.Path)[1]);
        }

        public bool IsScript(Proc p)
        {
            return Script.IsMatch(p.Name);
        }

        // Part of Windows itself. A file in one of its folders that anyone can write to only counts if it's signed.
        bool IsWindows(string path)
        {
            return path.StartsWith(winDir, StringComparison.OrdinalIgnoreCase) && Trusted(path);
        }

        bool IsApp(Proc p)
        {
            if (p.Pid == self)
                return false;
            return IsScript(p) || !IsWindows(p.Path);
        }

        static bool SameFolder(Proc a, Proc b)
        {
            string x = Path.GetDirectoryName(a.Path) + "\\", y = Path.GetDirectoryName(b.Path) + "\\";
            return x.StartsWith(y, StringComparison.OrdinalIgnoreCase)
                || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsAi(Proc p)
        {
            string rule = Rule(p);
            if (rule != "")
                return rule == "ai";
            return KnownAi(p) || (!IsScript(p) && !IsWindows(p.Path) && AiWords.IsMatch(About(p.Path)[1]));
        }

        bool KnownAi(Proc p)
        {
            return Rule(p) == "ai" || AiName.IsMatch(p.Name) || AiName.IsMatch(About(p.Path)[2])
                || (!IsScript(p) && AiMaker.IsMatch(About(p.Path)[0]))
                || (IsScript(p) && AiScript.IsMatch(ScriptName(p)));
        }

        // Script file name only, for display and sorting. Works word by word so long command lines stay quick.
        static string ScriptName(Proc p)
        {
            if (p.Script != null)
                return p.Script;
            string c = p.Cmd ?? "";
            if (c.Length > 4000)
                c = c.Substring(0, 4000);
            p.Script = "";
            var words = c.Split(new[] { ' ', '"', '\'', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i].Substring(words[i].LastIndexOfAny(new[] { '\\', '/' }) + 1);
                if (Regex.IsMatch(w, @"^.{1,80}\.(py|pyw|ps1|vbs|js|mjs|cmd|bat|jar)$", IC))
                {
                    p.Script = w;
                    break;
                }

                if (words[i] == "-m" && i + 1 < words.Length)
                {
                    p.Script = words[i + 1];
                    break;
                }
            }

            return p.Script;
        }

        // Does this process belong to its parent (helper), or is it an app of its own?
        bool Belongs(Proc p, Proc parent)
        {
            if (IsKeep(p) || IsKeep(parent) || p.Locked != parent.Locked)
                return false;
            if (Helper.IsMatch(p.Name))
                return true;
            if (IsAi(p) && !IsAi(parent))
                return false;
            if (p.Window && !SameFolder(p, parent))
                return false;
            if (SameFolder(p, parent) || IsScript(p))
                return true;
            if (IsAi(parent))
                return true;
            return p.Path.IndexOf("\\plugins\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public List<AppGroup> Scan()
        {
            var all = Snapshot();
            seen = all;
            var by = all.ToDictionary(p => p.Pid);
            var groups = new Dictionary<string, AppGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in all.Where(IsApp))
            {
                Proc r = p;
                int guard = 0;
                Proc q;
                while (guard++ < 40 && by.TryGetValue(r.Ppid, out q) && q.Pid != r.Pid && q.Start <= r.Start && IsApp(q)
                    && Belongs(r, q))
                    r = q;
                if (Helper.IsMatch(r.Name) && Trusted(r.Path))
                    continue; // helper of a Windows component. A lookalike still gets listed.
                if (r.Pid == p.Pid)
                    Native.PackageInfo(p.Pid, out p.Aumid, out p.Family);
                string family = r.Family;
                if (family == null && r.Pid != p.Pid)
                {
                    string a;
                    Native.PackageInfo(r.Pid, out a, out family);
                }

                bool script = IsScript(r);
                bool keep = r.Locked || IsKeep(r);
                string key = script ? r.Name + "#" + r.Pid : keep ? "keep:" + r.Name
                    : family ?? Path.GetDirectoryName(r.Path);
                AppGroup g;
                if (!groups.TryGetValue(key, out g))
                {
                    g = new AppGroup
                    {
                        Key = key,
                        ScriptHost = script
                    };
                    groups[key] = g;
                }

                g.Members.Add(p);
                if (r.Pid == p.Pid)
                    g.Roots.Add(p);
                if (p.Window)
                    g.HasWindow = true;
            }

            var res = groups.Values.Where(g => g.Roots.Count > 0).ToList();
            foreach (var g in res)
            {
                Classify(g);
                g.Unsigned = !g.ScriptHost && g.Members.Any(m => !IsScript(m) && !Trusted(m.Path));
                g.OnDemand = g.Cat != Cat.Keep && Plan(g, new Dictionary<int, string>()).Count == 0;
            }

            if (Filter != null)
                res = res.Where(Filter).ToList();
            return res.OrderBy(g => g.Cat).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        void Classify(AppGroup g)
        {
            var main = g.Roots.FirstOrDefault(p => p.Window) ?? g.Roots.OrderBy(p => p.Start).First();
            g.Title = main.Name;
            if (g.ScriptHost)
            {
                string s = ScriptName(main);
                g.Title = main.Name + (s.Length > 0 ? " (" + s + ")" : "");
            }

            Func<Regex, bool> any = rx => g.Roots.Any(p => rx.IsMatch(p.Name));
            if (g.Roots.Any(p => p.Locked) && (Rule(main) != "" || !g.Roots.Any(IsKeep)))
            {
                g.Cat = Cat.Admin;
                g.Force = !g.HasWindow;
                g.DefaultOn = !g.HasWindow && Rule(main) != "keep";
                return;
            }

            if (g.Roots.Any(IsKeep))
            {
                g.Cat = Cat.Keep;
                return;
            }

            string words = g.ScriptHost ? "" : About(main.Path)[1];
            if (g.Roots.Any(IsAi))
            {
                g.Cat = Cat.AI;
                g.DefaultOn = true;
                g.Force = !g.HasWindow || g.Roots.Any(KnownAi);
            }
            else if (any(VoiceName) || VoiceWords.IsMatch(words))
            {
                g.Cat = Cat.Voice;
                g.DefaultOn = g.Force = true;
            }
            else if (any(InputName))
            {
                g.Cat = Cat.Input;
                g.DefaultOn = g.Force = true;
            }
            else if (CaptureWords.IsMatch(words))
            {
                g.Cat = Cat.Input;
                g.DefaultOn = true;
                g.Force = !g.HasWindow;
            }
            else if (any(Calls))
            {
                g.Cat = Cat.Calls;
                g.DefaultOn = true;
                g.Force = !g.HasWindow;
            }
            else if (any(SyncOn))
            {
                g.Cat = Cat.Sync;
                g.DefaultOn = true;
                g.Force = !g.HasWindow;
            }
            else if (any(SyncOff))
            {
                g.Cat = Cat.Sync;
                g.Force = !g.HasWindow;
            }
            else if (g.Roots.Any(p => Rule(p) == "close"))
            {
                g.Cat = Cat.Background;
                g.DefaultOn = true;
                g.Force = !g.HasWindow;
            }
            else if (g.ScriptHost && ScriptName(main) == "")
            {
                g.Cat = Cat.Background;
                g.Force = !g.HasWindow;
                g.Note = "Unidentified script, left running: could read the clipboard";
            }
            else if (g.HasWindow)
            {
                g.Cat = Cat.Open;
            } // may hold unsaved work: never forced
            else
            {
                g.Cat = Cat.Background;
                g.DefaultOn = g.Force = true;
            }
        }

        // ---------- turning on ----------
        public static Dictionary<int, string> RunningTasks(out dynamic running)
        {
            var map = new Dictionary<int, string>();
            running = null;
            try
            {
                dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                svc.Connect();
                running = svc.GetRunningTasks(0);
                foreach (dynamic t in running)
                {
                    try
                    {
                        map[(int)t.EnginePID] = (string)t.Path;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            return map;
        }

        // How each closed app comes back. An empty result means its own app or Windows starts it again when needed.
        public List<Launch> Plan(AppGroup g, Dictionary<int, string> tasks)
        {
            var res = new List<Launch>();
            bool packaged = false;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in g.Roots.OrderByDescending(p => p.Window))
            {
                if (NoRelaunch.IsMatch(r.Name))
                    continue;
                if (g.Cat == Cat.Admin)
                {
                    if (r.Cmd != null && paths.Add(r.Path))
                        res.Add(new Launch { Kind = "admin", Target = r.Path, Cmd = r.Cmd, Title = g.Title });
                    continue;
                }

                string task;
                if (tasks.TryGetValue(r.Pid, out task))
                    res.Add(new Launch { Kind = "task", Target = task, Cmd = "", Title = g.Title });
                else if (g.ScriptHost)
                {
                    if (r.Cmd == null)
                        continue;
                    string exe = r.Path;
                    if (r.Family != null)
                    {
                        // Store versions of Python and similar must be started through their Windows shortcut.
                        string alias = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "Microsoft\\WindowsApps", r.Family, Path.GetFileName(r.Path));
                        if (File.Exists(alias))
                            exe = alias;
                    }

                    res.Add(new Launch { Kind = "cmd", Target = exe, Cmd = r.Cmd, Title = g.Title });
                }
                else if (r.Family != null)
                {
                    if (packaged || r.Aumid == null)
                        continue;
                    packaged = true;
                    if (!r.Window && About(r.Path)[0].StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
                        continue;
                    res.Add(new Launch { Kind = "app", Target = r.Aumid, Cmd = "", Title = g.Title });
                }
                else if (r.Cmd != null && paths.Add(r.Path))
                    res.Add(new Launch { Kind = "cmd", Target = r.Path, Cmd = r.Cmd, Title = g.Title });
            }

            return res;
        }

        // The quick level: closes and blocks nothing, only stops clipboard and typing history. The private desktop does
        // the rest.
        public bool IsQuick
        {
            get
            {
                return state != null && state.Quick;
            }
        }

        public void TurnOnQuick()
        {
            TurnOn(new List<AppGroup>(), false, true);
        }

        public List<string> TurnOn(List<AppGroup> chosen, bool services, bool quick = false)
        {
            if (IsOn)
                throw new InvalidOperationException("Safe mode is already on.");
            var before = seen ?? Native.Processes(session);
            chosen = chosen.Where(g => g.Cat != Cat.Keep).ToList();
            var st = new SavedState
            {
                Created = DateTime.Now,
                Session = NewMark(),
                Quick = quick
            };
            using (var k = Registry.CurrentUser.OpenSubKey(ClipKey))
            {
                object v = k == null ? null : k.GetValue("EnableClipboardHistory");
                st.ClipHad = v is int;
                if (st.ClipHad)
                    st.ClipVal = (int)v;
            }

            dynamic running;
            var tasks = RunningTasks(out running);
            foreach (var g in chosen)
            {
                if (!g.ScriptHost)
                    foreach (var r in g.Roots)
                        st.Blocked.Add(r.Path);
                st.Launches.AddRange(Plan(g, tasks));
            }

            if (services)
                st.Services = AiServices().Where(s => ServiceRunning(s) || StartsWithWindows(s)).ToList();
            foreach (var q in Quiet)
                using (var k = Registry.CurrentUser.OpenSubKey(QuietRoot + q[0]))
                {
                    object v = k == null ? null : k.GetValue(q[1]);
                    st.Settings.Add(new[] { q[0], q[1], v is int ? ((int)v).ToString() : "" });
                }

            ResetWatch(services);
            st.Save(StateFile);
            state = st;
            reclosed.Clear(); // saved before anything changes
            using (var k = Registry.CurrentUser.CreateSubKey(ClipKey))
                k.SetValue("EnableClipboardHistory", 0, RegistryValueKind.DWord);
            Log("Clipboard history turned off.");
            foreach (var q in Quiet)
                using (var k = Registry.CurrentUser.CreateSubKey(QuietRoot + q[0]))
                    k.SetValue(q[1], int.Parse(q[2]), RegistryValueKind.DWord);
            Log("Windows' collection of typing and handwriting turned off.");
            var problems = new List<string>();
            var gate = new object ();
            var admin = chosen.Where(g => g.Cat == Cat.Admin).ToList();
            var threads = chosen.Select(g =>
            {
                var t = new Thread(() =>
                {
                    if (!Close(g) && g.Cat != Cat.Admin)
                        lock (gate)
                            problems.Add(g.Title);
                });
                t.IsBackground = true;
                t.Start();
                return t;
            }).ToList();
            foreach (var t in threads)
                t.Join();
            // One Windows permission prompt covers admin apps and services together.
            admin = admin.Where(g => g.Members.Any(Same)).ToList();
            var up = AiRunning();
            string cmd = AdminCommand("stop", st.Services.Where(up.Contains).ToList(), admin);
            if (cmd != "")
            {
                RunAdmin(cmd);
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 8000
                    && (admin.Any(g => g.Members.Any(Same)) || st.Services.Any(ServiceRunning)))
                    Thread.Sleep(300);
                foreach (var g in admin)
                {
                    bool gone = !g.Members.Any(Same);
                    Log((gone ? "Closed " : "Could not close ") + g.Title);
                    if (!gone)
                        problems.Add(g.Title);
                }

                problems.AddRange(st.Services.Where(ServiceRunning).Select(ServiceTitle));
            }

            NoteRunning(before, chosen);
            return problems;
        }

        static bool Same(Proc p)
        {
            string now = Native.ImagePath(p.Pid);
            if (now == null || !string.Equals(now, p.Path, StringComparison.OrdinalIgnoreCase))
                return false;
            try
            {
                using (var x = Process.GetProcessById(p.Pid))
                    return !x.HasExited && Math.Abs((x.StartTime - p.Start).TotalSeconds) < 2;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch
            {
                return true;
            }
        }

        static bool WaitGone(List<Proc> l, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (!l.Any(Same))
                    return true;
                Thread.Sleep(150);
            }

            return !l.Any(Same);
        }

        bool Close(AppGroup g)
        {
            var m = g.Members;
            if (g.Roots.Any(r => r.Name.Equals("OneDrive", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(
                        g.Roots.First(r => r.Name.Equals("OneDrive", StringComparison.OrdinalIgnoreCase)).Path,
                        "/shutdown") { UseShellExecute = false });
                }
                catch
                {
                }

                if (WaitGone(m, 8000))
                {
                    Log("Closed " + g.Title);
                    return true;
                }
            }

            var vis = Native.Windows(true);
            var hidden = Native.Windows(false);
            foreach (var p in m)
            {
                List<IntPtr> w;
                if (vis.TryGetValue(p.Pid, out w))
                    foreach (var h in w)
                        Native.PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
            }

            if (WaitGone(m, g.HasWindow ? 5000 : 300))
            {
                Log("Closed " + g.Title);
                return true;
            }

            if (!g.Force)
            {
                Log(g.Title + " is still open. It may be asking about unsaved work.");
                return false;
            }

            // Ask background apps to finish the way an installer does, then end whatever is left.
            foreach (var p in m.Where(Same))
            {
                List<IntPtr> w;
                if (!hidden.TryGetValue(p.Pid, out w))
                    continue;
                foreach (var h in w)
                {
                    IntPtr res;
                    if (Native.SendMessageTimeout(h, 0x11, IntPtr.Zero, (IntPtr)1, 2, 400, out res) != IntPtr.Zero
                        && res != IntPtr.Zero)
                        Native.SendMessageTimeout(h, 0x16, (IntPtr)1, (IntPtr)1, 2, 400, out res);
                }
            }

            if (!WaitGone(m, 2500))
                foreach (var p in m.Where(Same))
                    try
                    {
                        using (var x = Process.GetProcessById(p.Pid))
                            x.Kill();
                    }
                    catch
                    {
                    }

            bool ok = WaitGone(m, 3000);
            Log(ok ? "Closed " + g.Title : "Could not close " + g.Title);
            return ok;
        }

        // ---------- while on ----------
        // Re-closes apps that restart themselves. Returns messages for the window.
        public Func<List<string>> AiRunning = () => AiServices().Where(ServiceRunning).ToList();
        public List<string> ServicesBack = new List<string>();
        bool watchServices;
        int ticks;
        readonly HashSet<string> adminBack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Gaps()
        {
            return adminBack.ToList().Concat(ServicesBack.Select(ServiceTitle)).Concat(SensorsOn).ToList();
        }

        // Asks Windows for permission to pause AI services that came back. They are remembered so they start again
        // later.
        public List<string> PauseServices()
        {
            var st = state;
            if (st == null)
                return new List<string>();
            var back = AiRunning();
            st.Services = st.Services.Union(back).ToList();
            st.Save(StateFile);
            string cmd = AdminCommand("stop", back, new List<AppGroup>());
            if (cmd != "")
                RunAdmin(cmd);
            for (int i = 0; i < 16 && AiRunning().Count > 0; i++)
                Thread.Sleep(500);
            ServicesBack = AiRunning();
            if (ServicesBack.Count == 0)
                Log("AI background services paused again.");
            return new List<string>();
        }

        void ResetWatch(bool services)
        {
            watchServices = services;
            ticks = 0;
            ServicesBack = new List<string>();
            SensorsOn = new List<string>();
            adminBack.Clear();
        }

        // Windows' own record of which apps are using the microphone, camera or its screen capture feature right now.
        public List<string> SensorsOn = new List<string>();
        public static List<string> Sensors()
        {
            var res = new List<string>();
            DateTime boot = DateTime.Now.AddMilliseconds(-(double)Native.GetTickCount64());
            foreach (var cap in new[]
            {
                "microphone|the microphone",
                "webcam|the camera",
                "graphicsCaptureProgrammatic|screen capture",
                "graphicsCaptureWithoutBorder|screen capture"
            }
            )
                foreach (var sub in new[]
                {
                    "",
                    "\\NonPackaged"
                }
                )
                    try
                    {
                        using (var k = Registry.CurrentUser.OpenSubKey(
                            @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\"
                            + cap.Split('|')[0] + sub))
                        {
                            if (k == null)
                                continue;
                            foreach (var n in k.GetSubKeyNames())
                                using (var a = k.OpenSubKey(n))
                                {
                                    object s = a.GetValue("LastUsedTimeStart"), x = a.GetValue("LastUsedTimeStop");
                                    if (!(s is long) || !(x is long) || (long)s <= 0 || (long)x != 0
                                        || DateTime.FromFileTime((long)s) < boot)
                                        continue;
                                    string app = sub == "" ? n.Split('_')[0]
                                        : Path.GetFileNameWithoutExtension(n.Substring(n.LastIndexOf('#') + 1));
                                    if (sub != "")
                                    {
                                        var run = Process.GetProcessesByName(app);
                                        foreach (var q in run)
                                            q.Dispose();
                                        if (run.Length == 0)
                                            continue;
                                    } // stale record

                                    res.Add(app + " is using " + cap.Split('|')[1]);
                                }
                        }
                    }
                    catch
                    {
                    }

            return res.Distinct().ToList();
        }

        // Should a program that just started be stopped? Returns the reason, or null to leave it alone.
        public bool BlockUnknown = true;
        public Func<string, bool> BlockScope = delegate
        {
            return true;
        }, NosyScope = delegate
        {
            return true;
        };
        static readonly Regex ScriptTool =
            new Regex(@"^(mshta|msbuild|installutil|regsvr32|regasm|regsvcs|powershell_ise|deno|bun|ruby|perl|php)$",
            IC);
        static readonly Regex Browser =
            new Regex(@"^(msedge|msedgewebview2|chrome|firefox|brave|opera|vivaldi|arc|zen)$", IC);
        // Was it started by an app the user chose to leave open? Browsers don't count, because any website or extension
        // can use them.
        bool FromAllowed(Proc p, Dictionary<int, Proc> by, bool ai)
        {
            Proc q = p, par;
            int guard = 0;
            while (guard++ < 40 && by.TryGetValue(q.Ppid, out par) && par.Pid != q.Pid && par.Start <= q.Start)
            {
                q = par;
                if (!q.Path.StartsWith(winDir, StringComparison.OrdinalIgnoreCase) && !IsScript(q)
                    && !Browser.IsMatch(q.Name) && known.Contains(q.Pid) && allowed.Contains(q.Path)
                    && (!ai || IsAi(q)))
                    return true;
            }

            return false;
        }

        // Opened by SafeSpace itself, which includes everything on the private desktop.
        bool Mine(Proc p, Dictionary<int, Proc> by)
        {
            Proc q = p, par;
            int guard = 0;
            if (string.Equals(p.Path, OwnPath, StringComparison.OrdinalIgnoreCase))
                return true;
            while (guard++ < 40 && by.TryGetValue(q.Ppid, out par) && par.Pid != q.Pid && par.Start <= q.Start)
            {
                q = par;
                if (q.Pid == self || string.Equals(q.Path, OwnPath, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        static readonly Regex PhoneLink = new Regex(@"^(crossdevice.*|phoneexperiencehost)$", IC);
        // AI, dictation, capture, macro and phone link tools may not start during safe mode, signed or not, even if
        // they weren't open before.
        public bool Nosy(Proc p, Dictionary<int, Proc> by)
        {
            if (Rule(p) == "keep" || allowed.Contains(p.Path))
                return false;
            string real = IsWindows(p.Path) ? p.Name : About(p.Path)[2];
            if (IsAi(p) || VoiceName.IsMatch(p.Name) || VoiceName.IsMatch(real))
                return !FromAllowed(p, by, true);
            return (InputName.IsMatch(p.Name) || InputName.IsMatch(real) || PhoneLink.IsMatch(p.Name))
                && !FromAllowed(p, by, false);
        }

        public string Verdict(Proc p, Dictionary<int, Proc> by)
        {
            if (p.Pid == self || p.Ppid == self || string.Equals(p.Path, OwnPath, StringComparison.OrdinalIgnoreCase))
                return null;
            if (Rule(p) == "keep")
                return null;
            string real = About(p.Path)[2];
            // also when renamed
            bool script = IsScript(p) || ScriptTool.IsMatch(p.Name) || Script.IsMatch(real) || ScriptTool.IsMatch(real);
            if (!script && (Trusted(p.Path) || allowed.Contains(p.Path)))
                return null;
            // Work started by an app the user chose to leave open is theirs, for example a build in a terminal.
            if (Mine(p, by) || FromAllowed(p, by, false))
                return null;
            return script ? "a script" : "unsigned";
        }

        // The rule that needs no names: a program that started by itself, shows no window and wasn't started by
        // something the user left open has no business here.
        readonly Dictionary<int, DateTime> waiting = new Dictionary<int, DateTime>();
        const int GraceSeconds = 4;
        enum Self
        {
            Fine,
            Wait,
            Stop
        }

        Self Uninvited(Proc p, Dictionary<int, Proc> by, HashSet<int> windows)
        {
            if (Rule(p) == "keep" || IsWindows(p.Path) || IsKeep(p) || allowed.Contains(p.Path)
                || (Helper.IsMatch(p.Name) && Trusted(p.Path) && !by.ContainsKey(p.Ppid)))
                return Self.Fine;
            if (windows.Contains(p.Pid))
            {
                allowed.Add(p.Path);
                return Self.Fine;
            } // the user can see it, and gets told

            if (FromAllowed(p, by, false) || OfWindows(p, by))
                return Self.Fine;
            Proc q = p, par;
            int guard = 0;
            while (guard++ < 40 && by.TryGetValue(q.Ppid, out par) && par.Pid != q.Pid && par.Start <= q.Start)
            {
                q = par;
                if (waiting.ContainsKey(q.Pid))
                    return Self.Wait;
            } // its app may still be opening

            DateTime since;
            if (!waiting.TryGetValue(p.Pid, out since))
            {
                waiting[p.Pid] = DateTime.UtcNow;
                return Self.Wait;
            }

            // probably opened by the user, so allow for a slow start
            bool opened = by.TryGetValue(p.Ppid, out par)
                && par.Name.Equals("explorer", StringComparison.OrdinalIgnoreCase) && IsWindows(par.Path);
            return (DateTime.UtcNow - since).TotalSeconds < (opened ? 3 * GraceSeconds : GraceSeconds) ? Self.Wait
                : Self.Stop;
        }

        // Shared parts such as Edge WebView that Windows' own search or widgets use.
        bool OfWindows(Proc p, Dictionary<int, Proc> by)
        {
            if (!Helper.IsMatch(p.Name) || !Trusted(p.Path))
                return false;
            Proc q = p, par;
            int guard = 0;
            while (guard++ < 40 && by.TryGetValue(q.Ppid, out par) && par.Pid != q.Pid && par.Start <= q.Start)
            {
                q = par;
                if (!Helper.IsMatch(q.Name))
                    return (IsWindows(q.Path) && !IsScript(q)) || IsKeep(q);
            }

            return false;
        }

        public void TestAllow(int pid, string path)
        {
            known.Add(pid);
            allowed.Add(path);
        }

        public List<string> Watch()
        {
            var msgs = new List<string>();
            var st = state;
            if (st == null)
                return msgs;
            if (ticks++ % 10 == 0)
            {
                if (watchServices)
                {
                    var back = AiRunning();
                    foreach (var s in back.Except(ServicesBack))
                        msgs.Add("! " + ServiceTitle(s) + " started again.");
                    ServicesBack = back;
                }

                if (Filter == null)
                {
                    var on = Sensors();
                    foreach (var s in on.Except(SensorsOn))
                        msgs.Add("! " + s + ".");
                    SensorsOn = on;
                }
            }

            if (st.Quick)
                return msgs;
            var blocked = new HashSet<string>(st.Blocked, StringComparer.OrdinalIgnoreCase);
            var procs = Process.GetProcesses();
            Dictionary<int, Proc> by = null;
            var windows = waiting.Count > 0 ? Native.OnScreen() : null;
            foreach (var gone in waiting.Keys.Except(procs.Select(p => p.Id)).ToList())
                waiting.Remove(gone);
            known.IntersectWith(procs.Select(p => p.Id)); // Windows reuses process numbers, so forget closed ones
            foreach (var p in procs)
                using (p)
                {
                    try
                    {
                        if (known.Contains(p.Id) || p.Id == self || p.SessionId != session)
                            continue;
                        string path = Native.ImagePath(p.Id), name = p.ProcessName, why = null;
                        if (path == null)
                        {
                            known.Add(p.Id);
                            continue;
                        }

                        Proc me;
                        if (by == null || !by.ContainsKey(p.Id))
                            by = Native.Processes(session).ToDictionary(x => x.Pid);
                        by.TryGetValue(p.Id, out me);
                        if (me != null && p.Id != self && me.Ppid != self && Mine(me, by))
                        {
                            known.Add(p.Id);
                            continue;
                        }

                        bool again = blocked.Contains(path), nosy = !again && me != null && NosyScope(path)
                            && Nosy(me, by);
                        if (nosy)
                            why = "AI, capture or remote tool";
                        if (!again && !nosy && me != null && BlockUnknown && BlockScope(path))
                            why = Verdict(me, by);
                        if (!again && why == null && me != null && BlockUnknown && BlockScope(path))
                        {
                            var r = Uninvited(me, by, windows ?? (windows = Native.OnScreen()));
                            if (r == Self.Wait)
                                continue;
                            if (r == Self.Stop)
                                why = "started by itself, with no window";
                        }

                        waiting.Remove(p.Id);
                        if (again || why != null)
                        {
                            int n;
                            reclosed.TryGetValue(path, out n);
                            reclosed[path] = n + 1;
                            try
                            {
                                p.Kill();
                            }
                            catch (System.ComponentModel.Win32Exception)
                            {
                                known.Add(p.Id);
                                if (p.HasExited)
                                    continue;
                                adminBack.Add(name);
                                msgs.Add("! " + name + (again ? " reopened" : " started")
                                    + " with admin rights and is running.");
                                continue;
                            }

                            if (n < 3)
                                msgs.Add(again ? "Blocked " + name + " from reopening."
                                    : "Blocked new program " + name + " (" + why + ").");
                            else if (n == 3)
                                msgs.Add(name + " keeps trying to " + (again ? "reopen" : "start")
                                    + (" and is still being blocked. An open browser or another app may be "
                                    + "starting it."));
                        }
                        else
                        {
                            known.Add(p.Id);
                            if (Filter == null && !path.StartsWith(winDir, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(path, OwnPath, StringComparison.OrdinalIgnoreCase)
                                && !Helper.IsMatch(name) && windows != null && windows.Contains(p.Id))
                                msgs.Add("Opened since safe mode started: " + name);
                        }
                    }
                    catch
                    {
                    }
                }

            return msgs;
        }

        // ---------- turning off ----------
        public bool Resume() // called at startup: was safe mode left on?
        {
            if (!File.Exists(StateFile))
                return false;
            state = SavedState.Load(StateFile);
            if (!SameSession(state.Session))
            {
                // You signed out or the PC restarted, so apps came back on their own. Only settings need restoring.
                RestoreSettings(state);
                Forget();
                state = null;
                Log("You signed out or restarted during safe mode. Clipboard and typing settings restored.");
                return false;
            }

            ResetWatch(state.Services.Count > 0);
            NoteResumed();
            return true;
        }

        void RestoreSettings(SavedState st)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(ClipKey))
                if (st.ClipHad)
                    k.SetValue("EnableClipboardHistory", st.ClipVal, RegistryValueKind.DWord);
                else
                    k.DeleteValue("EnableClipboardHistory", false);
            foreach (var q in st.Settings)
                using (var k = Registry.CurrentUser.CreateSubKey(QuietRoot + q[0]))
                    if (q[2] != "")
                        k.SetValue(q[1], int.Parse(q[2]), RegistryValueKind.DWord);
                    else
                        k.DeleteValue(q[1], false);
        }

        public void RestoreSettingsOnly()
        {
            var st = state;
            if (st != null)
                RestoreSettings(st);
        }

        public static List<string> SensitiveOpen()
        {
            return Process.GetProcesses()
                .Where(p => Regex.IsMatch(p.ProcessName, "^(keepass.*|bitwarden|1password|excel)$", IC))
                .Select(p => p.ProcessName).Distinct().ToList();
        }

        // Call on an STA thread. Clears the clipboard before any app returns.
        public List<string> TurnOff()
        {
            var st = state;
            var problems = new List<string>();
            if (st == null)
                return problems;
            if (ManageClipboardContents)
            {
                bool cleared = false;
                for (int i = 0; i < 10 && !cleared; i++)
                    try
                    {
                        System.Windows.Forms.Clipboard.Clear();
                        cleared = true;
                    }
                    catch
                    {
                        Thread.Sleep(200);
                    }

                if (!cleared)
                    throw new InvalidOperationException(
                        "The clipboard could not be cleared, so safe mode is staying on. Try again.");
                Log("Clipboard cleared.");
            }

            state = null; // stops the watcher from closing returning apps
            RestoreSettings(st);
            Log("Clipboard history and typing settings restored.");
            string cmd = AdminCommand("start", st.Services, new List<AppGroup>());
            if (cmd != "")
            {
                if (RunAdmin(cmd))
                    WaitServices(st.Services);
                problems.AddRange(st.Services.Where(s => !ServiceRunning(s))
                    .Select(s => ServiceTitle(s) + " (it returns when you restart the PC)"));
            }

            foreach (var l in st.Launches)
                try
                {
                    if (Start(l))
                        Log("Reopened " + l.Title);
                }
                catch
                {
                    problems.Add(l.Title);
                    Log("Could not reopen " + l.Title);
                }

            Forget();
            return problems;
        }

        static string Arguments(Launch l) // the original command line without the program itself
        {
            string c = l.Cmd.TrimStart();
            int cut = c.StartsWith("\"") ? c.IndexOf('"', 1) + 1
                : c.StartsWith(l.Target, StringComparison.OrdinalIgnoreCase) ? l.Target.Length : c.IndexOf(' ');
            return cut > 0 && cut < c.Length ? c.Substring(cut).Trim() : "";
        }

        bool Start(Launch l)
        {
            if (l.Kind == "app")
            {
                Process.Start(new ProcessStartInfo(Path.Combine(winDir, "explorer.exe"),
                    "shell:AppsFolder\\" + l.Target) { UseShellExecute = false });
                return true;
            }

            if (l.Kind == "admin")
            {
                // Windows shows its own prompt, naming the app, before it gets admin rights back.
                string args = Arguments(l);
                Process.Start(new ProcessStartInfo(l.Target, args) { UseShellExecute = true, Verb = "runas",
                    WorkingDirectory = Path.GetDirectoryName(l.Target) });
                return true;
            }

            if (l.Kind == "task")
            {
                dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                svc.Connect();
                svc.GetFolder("\\").GetTask(l.Target).Run(null);
                return true;
            }

            if (!Script.IsMatch(Path.GetFileNameWithoutExtension(l.Target))
                && Process.GetProcessesByName(Path.GetFileNameWithoutExtension(l.Target))
                .Any(p => string.Equals(Native.ImagePath(p.Id), l.Target, StringComparison.OrdinalIgnoreCase)))
                return false;
            var si = new Native.STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
            Native.PROCESS_INFORMATION pi;
            if (!Native.CreateProcess(l.Target, new StringBuilder(l.Cmd, l.Cmd.Length + 2), IntPtr.Zero, IntPtr.Zero,
                false, 0, IntPtr.Zero, Directory.Exists(Path.GetDirectoryName(l.Target))
                ? Path.GetDirectoryName(l.Target) : null, ref si, out pi))
            {
                int code = Marshal.GetLastWin32Error();
                if (code != 740)
                    throw new System.ComponentModel.Win32Exception(code);
                // 740: apps with special accessibility rights must be opened the way File Explorer does it.
                Process.Start(new ProcessStartInfo(l.Target, Arguments(l)) { UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(l.Target) });
                return true;
            }

            Native.CloseHandle(pi.hProcess);
            Native.CloseHandle(pi.hThread);
            return true;
        }

        // ---------- services (needs the Windows admin prompt) ----------
        public static string ServiceTitle(string s)
        {
            try
            {
                using (var c = new System.ServiceProcess.ServiceController(s))
                    return c.DisplayName + " background service";
            }
            catch
            {
                return s;
            }
        }

        // Finds AI background services on this PC, whatever they are called. Windows, Microsoft and security services
        // never qualify.
        static readonly Regex AiService =
            new Regex(@"anthropic|claude|openai|codex|chatgpt|cowork|ollama|perplexity", IC);
        public static List<string> AiServices()
        {
            var res = new List<string>();
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            try
            {
                foreach (var s in System.ServiceProcess.ServiceController.GetServices())
                    using (s)
                        try
                        {
                            if (!Regex.IsMatch(s.ServiceName, @"^[\w.\-]{1,80}$"))
                                continue;
                            string raw;
                            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"
                                + s.ServiceName))
                                raw = k == null ? null : k.GetValue("ImagePath") as string;
                            if (string.IsNullOrEmpty(raw))
                                continue;
                            var m = Regex.Match(raw, "^\\s*\"([^\"]+)\"|^\\s*(.+?\\.exe)", IC);
                            string exe = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                            if (exe.Length == 0 || exe.StartsWith("\\")
                                || exe.StartsWith(win, StringComparison.OrdinalIgnoreCase))
                                continue;
                            string maker = "";
                            try
                            {
                                maker = FileVersionInfo.GetVersionInfo(exe).CompanyName ?? "";
                            }
                            catch
                            {
                            }

                            if (maker.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)
                                || Security.IsMatch(maker))
                                continue;
                            string says = s.ServiceName + " " + s.DisplayName + " " + Path.GetFileName(exe)
                                + " " + maker;
                            if (AiService.IsMatch(says) || (!Hardware.IsMatch(maker) && AiWords.IsMatch(says)))
                                res.Add(s.ServiceName);
                        }
                        catch
                        {
                        }
            }
            catch
            {
            }

            return res;
        }

        static bool StartsWithWindows(string n)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + n))
                    return k != null && (k.GetValue("Start") as int? ) == 2;
            }
            catch
            {
                return false;
            }
        }

        static bool ServiceRunning(string n)
        {
            try
            {
                using (var s = new System.ServiceProcess.ServiceController(n))
                    return s.Status == System.ServiceProcess.ServiceControllerStatus.Running;
            }
            catch
            {
                return false;
            }
        }

        // Builds the only commands ever run as admin, using Windows' own sc.exe and taskkill.exe.
        // Services must still qualify as AI services, and names with unusual characters are refused.
        public static string AdminCommand(string verb, List<string> services, List<AppGroup> apps)
        {
            if (verb != "stop" && verb != "start")
                throw new ArgumentException("verb");
            var parts = new List<string>();
            foreach (var p in apps.SelectMany(g => g.Members.Select(m => new { m, g.Force })))
            {
                string exe = Path.GetFileName(p.m.Path);
                if (!Regex.IsMatch(exe, @"^[\w .\-+]{1,100}\.exe$", IC))
                    continue;
                parts.Add("taskkill.exe " + (p.Force ? "/F " : "") + "/FI \"PID eq " + p.m.Pid
                    + "\" /FI \"IMAGENAME eq " + exe + "\"");
            }

            if (services.Count > 0)
            {
                var real = AiServices();
                parts.AddRange(services.Where(n => real.Contains(n)).Select(n => "sc.exe " + verb + " " + n));
            }

            return parts.Count == 0 ? "" : "/d /s /c \"" + string.Join(" & ", parts) + "\"";
        }

        bool RunAdmin(string command)
        {
            try
            {
                string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
                using (var p = Process.Start(new ProcessStartInfo(Path.Combine(sys, "cmd.exe"),
                    command) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = sys }))
                    p.WaitForExit(20000);
                return true;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Log("Admin permission was declined.");
                return false;
            }
        }

        static bool WaitServices(List<string> names)
        {
            for (int i = 0; i < 20; i++)
            {
                if (names.All(ServiceRunning))
                    return true;
                Thread.Sleep(500);
            }

            return false;
        }
    }
}
