// Decides which program files can be trusted. Everything here works offline and sends nothing anywhere.
//
// Malware without admin rights can still add its own root certificate for the signed-in user, fake a file's dates and
// name any publisher it
// likes in a file's details. So only roots that belong to the whole PC count, and the publisher comes from the
// signature itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;

namespace SafeSpace
{
    static class Trust
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfo_
        {
            public uint cb;
            public string path;
            public IntPtr h, subject;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Data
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
        static extern int WinVerifyTrust(IntPtr wnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref Data d);
        [DllImport("wintrust.dll")]
        static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll")]
        static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint i, bool counter, uint j);
        [DllImport("wintrust.dll")]
        static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint i);
        const int NoRoot = unchecked((int)0x800B0109), NoChain = unchecked((int)0x800B010A);
        static readonly Guid Check = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        // A new or offline PC hasn't downloaded every root certificate yet, so it can't vouch for some real publishers.
        // Windows has already checked by then that
        // the file is unchanged since it was signed. What's missing is who signed it, so that is compared with the
        // certificates of the programs carried on the drive.
        static readonly HashSet<string> Pinned = new HashSet<string>
        {
            // KeePassXC (DroidMonkey Apps), 2024 to 2027
            "00F1A269815618424A1CF6C24D0D12174DF94E2D8AEDFC3E8105A5024DB2B92B",
        };
        static string Print(X509Certificate2 c)
        {
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(c.RawData)).Replace("-", "");
        }

        // The publisher named in a valid signature, or null.
        public static string Signer(string path)
        {
            var f = new FileInfo_
            {
                path = path
            };
            f.cb = (uint)Marshal.SizeOf(typeof(FileInfo_));
            IntPtr pf = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FileInfo_)));
            Marshal.StructureToPtr(f, pf, false);
            var d = new Data
            {
                ui = 2,
                choice = 1,
                file = pf,
                action = 1,
                flags = 0x1010
            };
            d.cb = (uint)Marshal.SizeOf(typeof(Data)); // cached information only
            try
            {
                int r = WinVerifyTrust((IntPtr)(-1), Check, ref d);
                if (r != 0 && r != NoRoot && r != NoChain)
                    return null;
                IntPtr signer = WTHelperGetProvSignerFromChain(WTHelperProvDataFromStateData(d.state), 0, false, 0);
                if (signer == IntPtr.Zero)
                    return null;
                int n = Marshal.ReadInt32(signer, 12);
                if (n < 1 || n > 20)
                    return null;
                using (var leaf = Cert(signer, 0))
                using (var top = Cert(signer, n - 1))
                    return Pinned.Contains(Print(leaf)) || (r == 0 && WholePc(top)) ? Company(leaf) : null;
            }
            catch (CryptographicException)
            {
                return null;
            }
            finally
            {
                d.action = 2;
                WinVerifyTrust((IntPtr)(-1), Check, ref d);
                Marshal.DestroyStructure(pf, typeof(FileInfo_));
                Marshal.FreeHGlobal(pf);
            }
        }

        static X509Certificate2 Cert(IntPtr signer, int i)
        {
            IntPtr c = WTHelperGetProvCertFromChain(signer, (uint)i);
            if (c == IntPtr.Zero)
                throw new CryptographicException();
            return new X509Certificate2(Marshal.ReadIntPtr(c, IntPtr.Size));
        }

        static string Company(X509Certificate2 c)
        {
            foreach (var want in new[]
            {
                "O=",
                "CN="
            }

            )
                foreach (var l in c.SubjectName.Format(true).Split('\n'))
                    if (l.Trim().StartsWith(want, StringComparison.OrdinalIgnoreCase))
                        return l.Trim().Substring(want.Length).Trim('"');
            return c.Subject;
        }

        static HashSet<string> roots;
        static HashSet<string> Roots()
        {
            var r = new HashSet<string>();
            foreach (var n in new[]
            {
                StoreName.Root,
                StoreName.AuthRoot
            }

            )
            {
                var s = new X509Store(n, StoreLocation.LocalMachine);
                try
                {
                    s.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    foreach (var c in s.Certificates)
                        r.Add(Print(c));
                }
                catch (CryptographicException)
                {
                }
                finally
                {
                    s.Close();
                }
            }

            return r;
        }

        // Only an admin or Windows itself can add these.
        static bool WholePc(X509Certificate2 root)
        {
            string p = Print(root);
            if (roots == null || !roots.Contains(p))
                roots = Roots();
            return roots.Contains(p);
        }

        // ---------- remembered answers ----------
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle h, int what,
            long[] buf, int size);
        static readonly Dictionary<string, string> known = new Dictionary<string,
            string>(StringComparer.OrdinalIgnoreCase);
        // Every date Windows keeps for the file, and its size. Never used right before something is opened: then the
        // file is checked again.
        static string Mark(string path)
        {
            using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var b = new long[5];
                if (!GetFileInformationByHandleEx(s.SafeFileHandle, 0, b, 40))
                    throw new IOException();
                return path + "|" + s.Length + "|" + b[0] + "|" + b[2] + "|" + b[3];
            }
        }

        public static string Publisher(string path)
        {
            string key;
            try
            {
                key = Mark(path);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (NotSupportedException)
            {
                return null;
            }

            string who;
            lock (known)
                if (known.TryGetValue(key, out who))
                    return who;
            who = Signer(path);
            lock (known)
                known[key] = who;
            return who;
        }

        // ---------- folders only an admin can change ----------
        static readonly string[] Shut = new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86
        }.Select(f => Environment.GetFolderPath(f)).Where(f => f.Length > 3).Select(f => f + "\\").ToArray();
        static readonly HashSet<string> Owners = new HashSet<string>
        {
            "S-1-5-18",
            "S-1-5-32-544",
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"
        }; // Windows, admins, and the part of Windows that installs updates
        static readonly HashSet<string> Admins = new HashSet<string>(Owners)
        {
            "S-1-3-0",
            "S-1-5-19",
            "S-1-5-20"
        };
        const FileSystemRights Change = FileSystemRights.WriteData | FileSystemRights.AppendData
            | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        // The folder alone says little: a few inside Windows can be written to by any program, and some installers hand
        // their files to the user.
        public static bool Shielded(string path)
        {
            if (!Shut.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
                return false;
            if (path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0
                || path.IndexOf("\\SystemApps\\", StringComparison.OrdinalIgnoreCase) >= 0)
                return true; // guarded by Windows itself, and unreadable to most
            string key;
            try
            {
                key = "?" + Mark(path);
            }
            catch (Exception)
            {
                return Directory.Exists(path);
            }

            string was;
            lock (known)
                if (known.TryGetValue(key, out was))
                    return was != null;
            bool ok;
            try
            {
                var a = File.GetAccessControl(path, AccessControlSections.Owner | AccessControlSections.Access);
                ok = Owners.Contains(((SecurityIdentifier)a.GetOwner(typeof(SecurityIdentifier))).Value)
                    && !a.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                    .Any(x => x.AccessControlType == AccessControlType.Allow && (x.FileSystemRights & Change) != 0
                    && !Admins.Contains(x.IdentityReference.Value)
                    && !x.IdentityReference.Value.StartsWith("S-1-5-80-"));
            }
            catch (Exception)
            {
                ok = false;
            }

            lock (known)
                known[key] = ok ? "" : null;
            return ok;
        }

        // ---------- programs carried on a drive ----------
        // Microsoft's parts that programs like KeePassXC bring along. Any other Microsoft file has no reason to be
        // there, and some can be misused to load more.
        static readonly System.Text.RegularExpressions.Regex Shared =
            new System.Text.RegularExpressions.Regex(
            @"^(d3dcompiler_\d+|dxcompiler|dxil|msvcp1\d\d(_\w+)?|vcruntime1\d\d(_\w+)?|concrt1\d\d|vccorlib1\d\d"
            + @"|ucrtbase|api-ms-win-[\w\-]+)\.dll$");
        static bool IsCode(Stream s)
        {
            return s.ReadByte() == 'M' && s.ReadByte() == 'Z';
        }

        static readonly List<FileStream> held = new List<FileStream>();
        static readonly HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Any file beside a carried program could be swapped, or a new one slipped in, by whatever PC the drive was in
        // before. Checks all of its code, and then
        // keeps those files open so nothing can change them while they're in use. Returns the names that don't belong.
        public static List<string> Altered(string exe, string maker)
        {
            string dir = Path.GetDirectoryName(exe);
            var bad = new List<string>();
            lock (held)
            {
                string[] all;
                try
                {
                    all = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                }
                catch (Exception x)
                {
                    return new List<string>
                    {
                        "folder can't be read (" + x.GetType().Name + ")"
                    };
                }

                foreach (var f in all)
                {
                    string name = f.Substring(dir.Length + 1), low = Path.GetFileName(f).ToLowerInvariant();
                    if (low == "qt.conf" || low == "qt6.conf" || low.EndsWith(".local") || low.EndsWith(".exe.config")
                        || low.EndsWith(".exe.manifest"))
                    {
                        bad.Add(name);
                        continue;
                    } // these tell Windows or the program to load code from elsewhere

                    if (done.Contains(f))
                        continue;
                    FileStream s = null;
                    bool keep = false;
                    try
                    {
                        s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (!IsCode(s))
                        {
                            if (low.EndsWith(".dll") || low.EndsWith(".exe"))
                                bad.Add(name);
                            continue;
                        }

                        string who = Signer(f);
                        keep = who != null && (who == "Microsoft Corporation" && Shared.IsMatch(low)
                            || who.IndexOf(maker, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (keep)
                        {
                            held.Add(s);
                            done.Add(f);
                        }
                        else
                            bad.Add(name);
                    }
                    catch (IOException)
                    {
                        if (low.EndsWith(".dll") || low.EndsWith(".exe"))
                            bad.Add(name);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        bad.Add(name);
                    }
                    finally
                    {
                        if (s != null && !keep)
                            s.Dispose();
                    }
                }
            }

            return bad;
        }

        static FileStream own;
        // Windows lets a running program be renamed and another put in its place, which would then get the admin
        // prompt. Not while it's held open like this.
        public static void HoldSelf(string exe)
        {
            try
            {
                own = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (Exception)
            {
            }
        }
    }
}
