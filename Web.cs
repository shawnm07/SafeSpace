// The PC's own default browser, opened with an empty private profile that only the private desktop uses.
// A browser's usual profile won't do: a copy already open on the normal desktop would take over and show the page
// there.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SafeSpace
{
    static class Web
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SECURITY_ATTRIBUTES
        {
            public int len;
            public IntPtr sd;
            public int inherit;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int AssocQueryString(int flags, int what, string kind, string verb, StringBuilder text,
            ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateDirectory(string path, ref SECURITY_ATTRIBUTES sa);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, int version, out IntPtr sd,
            IntPtr size);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr p);
        // The two families of browsers take different options. Any other browser can't be opened safely here.
        static readonly Regex Chromium = new Regex(@"^(msedge|chrome|chromium|brave|vivaldi|opera)$",
            RegexOptions.IgnoreCase),
            Gecko = new Regex(@"^(firefox|librewolf|waterfox|floorp|zen)$", RegexOptions.IgnoreCase);
        const string Prefix = "SafeSpace Browser-";
        static string Home
        {
            get
            {
                return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
        }

        static string Name(string exe)
        {
            return Path.GetFileNameWithoutExtension(exe);
        }

        public static bool Is(string exe)
        {
            return Chromium.IsMatch(Name(exe)) || Gecko.IsMatch(Name(exe));
        }

        // The default browser, or another one if that can't be used.
        public static string Find()
        {
            var all = new List<string>();
            try
            {
                int n = 1024;
                var b = new StringBuilder(n);
                if (AssocQueryString(0, 2, "https", "open", b, ref n) == 0)
                    all.Add(b.ToString());
            }
            catch
            {
            }

            foreach (var x in new[]
            {
                @"Microsoft\Edge\Application\msedge.exe",
                @"Google\Chrome\Application\chrome.exe",
                @"Mozilla Firefox\firefox.exe"
            }

            )
                foreach (var r in new[]
                {
                    Environment.SpecialFolder.ProgramFiles,
                    Environment.SpecialFolder.ProgramFilesX86
                }

                )
                    all.Add(Path.Combine(Environment.GetFolderPath(r), x));
            return all.FirstOrDefault(p =>
            {
                try
                {
                    return Path.IsPathRooted(p) && Is(p) && File.Exists(p) && Engine.Trusted(p);
                }
                catch
                {
                    return false;
                }
            });
        }

        public static string Title(string exe)
        {
            string t = null;
            try
            {
                t = FileVersionInfo.GetVersionInfo(exe).FileDescription;
            }
            catch
            {
            }

            t = (t ?? "").Trim();
            return t == "" || t.Length > 24 ? "Browser" : t;
        }

        // No extensions, no sync, no saved passwords, and it asks where each download goes. The "de-elevate" options
        // keep the browser
        // from starting itself again on the normal desktop when it notices it runs at a higher trust level.
        public static string Args(string exe, string profile)
        {
            if (Gecko.IsMatch(Name(exe)))
                return "-no-remote -new-instance --no-deelevate -profile \"" + profile + "\" -private-window";
            string n = Name(exe).ToLowerInvariant();
            return "--user-data-dir=\"" + profile + "\" "
                + (n == "msedge" ? "--inprivate" : n == "opera" ? "--private" : "--incognito")
                + (" --do-not-de-elevate --no-first-run --no-default-browser-check --disable-extensions "
                + "--disable-sync --disable-background-mode");
        }

        // The user's own profile, with its sign-ins and settings. Extensions stay off, because they can read every
        // page.
        public static string OwnArgs(string exe)
        {
            return "--do-not-de-elevate --no-first-run --no-default-browser-check --disable-extensions "
                + "--disable-background-mode";
        }

        // Firefox can't switch extensions off without asking the user each time, so there it's always the empty
        // profile.
        public static bool CanOwn(string exe)
        {
            return exe != null && Chromium.IsMatch(Name(exe));
        }

        // An employer, or a program with admin rights, can force extensions in with a Windows policy. The option above
        // doesn't stop those.
        public static bool Forced(string exe)
        {
            string n = Name(exe).ToLowerInvariant(),
                at = @"Software\Policies\"
                + (Gecko.IsMatch(n) ? @"Mozilla\Firefox" : n == "msedge" ? @"Microsoft\Edge" : n == "chrome"
                ? @"Google\Chrome" : n == "brave" ? @"BraveSoftware\Brave" : n == "opera"
                ? @"Opera Software\Opera" : n);
            foreach (var root in new[]
            {
                Microsoft.Win32.Registry.LocalMachine,
                Microsoft.Win32.Registry.CurrentUser
            }

            )
                try
                {
                    using (var k = root.OpenSubKey(at))
                    {
                        if (k == null)
                            continue;
                        using (var f = k.OpenSubKey("ExtensionInstallForcelist"))
                            if (f != null && f.ValueCount > 0)
                                return true;
                        using (var i = k.OpenSubKey(@"Extensions\Install"))
                            if (i != null && i.ValueCount > 0)
                                return true;
                        if (Installs(k.GetValue("ExtensionSettings")))
                            return true;
                        using (var s = k.OpenSubKey("ExtensionSettings"))
                            if (s != null)
                                foreach (var x in s.GetSubKeyNames())
                                    using (var e = s.OpenSubKey(x))
                                        if (Installs(e.GetValue("installation_mode")))
                                            return true;
                    }
                }
                catch (Exception)
                {
                    return true;
                } // can't tell, so say so

            return false;
        }

        static bool Installs(object v)
        {
            string t = v is string[] ? string.Join("", (string[])v) : v as string;
            return t != null && (t.Contains("force_installed") || t.Contains("normal_installed"));
        }

        // ---------- bookmarks ----------
        // bookmarks.txt in the Tools folder beside the program, or right beside it: "Name | address" on each line,
        // "[Folder]" to start a folder and "[]" to end it. Missing is fine.
        class Mark
        {
            public string Name, Url;
            public List<Mark> Inside;
        }

        static string ListFile
        {
            get
            {
                string t = Path.Combine(Drive.Folder, "Tools", "bookmarks.txt");
                return File.Exists(t) ? t : Path.Combine(Drive.Folder, "bookmarks.txt");
            }
        }

        static List<Mark> Marks()
        {
            var top = new List<Mark>();
            var at = new Stack<List<Mark>>();
            at.Push(top);
            string[] lines;
            try
            {
                if (!File.Exists(ListFile) || new FileInfo(ListFile).Length > 1 << 20)
                    return top;
                lines = File.ReadAllLines(ListFile, Encoding.UTF8);
            }
            catch
            {
                return top;
            }

            foreach (var raw in lines)
            {
                string l = raw.Trim();
                if (l == "" || l[0] == '#')
                    continue;
                if (l[0] == '[' && l[l.Length - 1] == ']')
                {
                    string n = l.Substring(1, l.Length - 2).Trim();
                    if (n == "")
                    {
                        if (at.Count > 1)
                            at.Pop();
                        continue;
                    }

                    var f = new Mark
                    {
                        Name = n,
                        Inside = new List<Mark>()
                    };
                    at.Peek().Add(f);
                    at.Push(f.Inside);
                    continue;
                }

                int cut = l.LastIndexOf(" | ", StringComparison.Ordinal);
                string url = (cut < 0 ? l : l.Substring(cut + 3)).Trim(),
                    name = cut < 0 ? "" : l.Substring(0, cut).Trim();
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "https" && u.Scheme != "http"))
                    continue; // only websites: no scripts, files or browser settings
                at.Peek().Add(new Mark { Name = name == "" ? u.Host : name, Url = u.AbsoluteUri });
            }

            return top;
        }

        static string Quote(string s)
        {
            var b = new StringBuilder("\"");
            foreach (char c in s)
                if (c == '"' || c == '\\')
                    b.Append('\\').Append(c);
                else if (c < 32 || c > 126)
                    b.Append("\\u" + ((int)c).ToString("x4"));
                else
                    b.Append(c);
            return b.Append('"').ToString();
        }

        static string Json(List<Mark> marks, ref int id)
        {
            var r = new List<string>();
            foreach (var m in marks)
            {
                int mine = ++id;
                r.Add("{\"id\":\"" + mine + "\",\"name\":" + Quote(m.Name)
                    + (m.Inside != null ? ",\"type\":\"folder\",\"children\":[" + Json(m.Inside, ref id) + "]}"
                    : ",\"type\":\"url\",\"url\":" + Quote(m.Url) + "}"));
            }

            return string.Join(",", r);
        }

        static string Html(List<Mark> marks)
        {
            Func<string, string> safe = s => System.Net.WebUtility.HtmlEncode(s);
            return "<DL><p>\n"
                + string.Concat(marks.Select(m => m.Inside != null
                ? "<DT><H3>" + safe(m.Name) + "</H3>\n" + Html(m.Inside)
                : "<DT><A HREF=\"" + safe(m.Url) + "\">" + safe(m.Name) + "</A>\n")) + "</DL><p>\n";
        }

        // ---------- icons and suggestions from the normal profile ----------
        // Read straight from the browser's own files with the database library that comes with Windows. The normal
        // profile is never changed.
        class Lite : IDisposable
        {
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern int sqlite3_close_v2(IntPtr db);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr s, out IntPtr tail);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern int sqlite3_step(IntPtr s);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern int sqlite3_finalize(IntPtr s);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern int sqlite3_bind_text(IntPtr s, int i, byte[] v, int n, IntPtr kind);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern IntPtr sqlite3_column_text(IntPtr s, int i);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern int sqlite3_column_bytes(IntPtr s, int i);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
            static extern int sqlite3_column_count(IntPtr s);
            readonly IntPtr db;
            static byte[] U(string s)
            {
                return Encoding.UTF8.GetBytes(s + "\0");
            }

            public Lite(string file)
            {
                if (sqlite3_open_v2(U(file), out db, 0x46, IntPtr.Zero) != 0)
                {
                    sqlite3_close_v2(db);
                    throw new IOException("database");
                }
            }

            public List<string[]> Run(string sql, params string[] values)
            {
                IntPtr s, tail;
                if (sqlite3_prepare_v2(db, U(sql), -1, out s, out tail) != 0)
                    throw new IOException("query");
                try
                {
                    for (int i = 0; i < values.Length; i++)
                    {
                        var v = Encoding.UTF8.GetBytes(values[i]);
                        sqlite3_bind_text(s, i + 1, v, v.Length, (IntPtr)(-1));
                    }

                    var rows = new List<string[]>();
                    int r, n = sqlite3_column_count(s);
                    while ((r = sqlite3_step(s)) == 100)
                    {
                        var row = new string[n];
                        for (int i = 0; i < n; i++)
                        {
                            IntPtr p = sqlite3_column_text(s, i);
                            if (p == IntPtr.Zero)
                                continue;
                            var b = new byte[sqlite3_column_bytes(s, i)];
                            Marshal.Copy(p, b, 0, b.Length);
                            row[i] = Encoding.UTF8.GetString(b);
                        }

                        rows.Add(row);
                    }

                    if (r != 101)
                        throw new IOException("read");
                    return rows;
                }
                finally
                {
                    sqlite3_finalize(s);
                }
            }

            // "o" is the original, opened so that it can't be changed or locked, with its empty tables copied over.
            public void Like(string original)
            {
                Run("ATTACH DATABASE ? AS o", new Uri(original).AbsoluteUri + "?mode=ro&immutable=1");
                Run("BEGIN");
                foreach (var x in Run("SELECT sql FROM o.sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE "
                    + "'sqlite_%' ORDER BY type = 'table' DESC"))
                    Run(x[0]);
                Run("INSERT OR REPLACE INTO main.meta SELECT * FROM o.meta");
            }

            public void Dispose()
            {
                sqlite3_close_v2(db);
            }
        }

        // The profile the browser used last.
        static string Normal(string exe)
        {
            string n = Name(exe).ToLowerInvariant();
            if (n == "opera")
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Opera Software\Opera Stable");
            string all = Path.Combine(Home,
                n == "msedge" ? @"Microsoft\Edge" : n == "chrome" ? @"Google\Chrome" : n == "brave"
                ? @"BraveSoftware\Brave-Browser" : n, "User Data"), last = "Default";
            try
            {
                var m = Regex.Match(File.ReadAllText(Path.Combine(all, "Local State")),
                    "\"last_used\"\\s*:\\s*\"([^\"\\\\/]+)\"");
                if (m.Success && Directory.Exists(Path.Combine(all, m.Groups[1].Value)))
                    last = m.Groups[1].Value;
            }
            catch
            {
            }

            return Path.Combine(all, last);
        }

        // Everything here is a nicety: if a file can't be read, the browser simply opens without it.
        static bool Make(string file, string original, Action<Lite> fill)
        {
            try
            {
                if (!File.Exists(original))
                    return false;
                using (var d = new Lite(file))
                {
                    d.Like(original);
                    fill(d);
                    d.Run("COMMIT");
                }

                return true;
            }
            catch (Exception)
            {
                try
                {
                    File.Delete(file);
                    File.Delete(file + "-journal");
                }
                catch
                {
                }

                return false;
            }
        }

        // Only the icons of the given pages. A page without its own gets one from the same site.
        static void Icons(Lite d, IEnumerable<string> pages)
        {
            int id = 0;
            foreach (var page in pages.Distinct())
            {
                // "0" follows "/", so this covers the whole site and nothing else
                string site = new Uri(page).GetLeftPart(UriPartial.Authority) + "/",
                    end = site.Substring(0, site.Length - 1) + "0";
                var icon = d.Run("SELECT icon_id FROM o.icon_mapping WHERE page_url = ? LIMIT 1", page)
                    .Concat(d.Run("SELECT icon_id FROM o.icon_mapping WHERE page_url >= ? AND page_url < ? LIMIT 1",
                    site, end)).Concat(d.Run("SELECT id FROM o.favicons WHERE url >= ? AND url < ? LIMIT 1", site, end))
                    .FirstOrDefault();
                if (icon == null)
                    continue;
                foreach (var i in d.Run("SELECT icon_id FROM o.icon_mapping WHERE page_url = ?", page)
                    .Concat(new[] { icon }).Select(x => x[0]).Distinct())
                {
                    d.Run("INSERT INTO main.icon_mapping(id, page_url, icon_id) VALUES(?, ?, ?)",
                        (++id).ToString(), page, i);
                    d.Run("INSERT OR IGNORE INTO main.favicons SELECT * FROM o.favicons WHERE id = CAST(? AS "
                        + "INTEGER)", i);
                    d.Run("INSERT OR IGNORE INTO main.favicon_bitmaps SELECT * FROM o.favicon_bitmaps WHERE "
                        + "icon_id = CAST(? AS INTEGER)", i);
                }
            }
        }

        // Secure sites the user typed or often visits, without the part of an address that can hold a login or a
        // search, and past searches.
        static void Known(Lite d)
        {
            d.Run("INSERT INTO main.urls SELECT * FROM o.urls WHERE hidden = 0 AND url LIKE 'https://%' AND "
                + "(typed_count > 0 OR visit_count >= 4) AND instr(url, '?') = 0 AND instr(url, '#') = 0 AND "
                + "instr(url, '@') = 0 AND length(url) < 100 ORDER BY typed_count DESC, visit_count DESC LIMIT 500");
            d.Run("INSERT OR IGNORE INTO main.urls SELECT * FROM o.urls WHERE id IN (SELECT url_id FROM "
                + "o.keyword_search_terms) ORDER BY last_visit_time DESC LIMIT 500");
            d.Run("INSERT INTO main.keyword_search_terms SELECT * FROM o.keyword_search_terms WHERE url_id IN "
                + "(SELECT id FROM main.urls)");
            d.Run("INSERT INTO main.visits SELECT * FROM o.visits v WHERE v.url IN (SELECT id FROM main.urls) AND "
                + "v.id IN (SELECT id FROM o.visits w WHERE w.url = v.url ORDER BY visit_time DESC LIMIT 10)");
            var has = new HashSet<string>(d.Run("SELECT name FROM pragma_table_info('visits')").Select(x => x[0]));
            foreach (var c in new[]
            {
                "from_visit",
                "opener_visit",
                "segment_id",
                "visited_link_id"
            }

            )
                if (has.Contains(c))
                    d.Run("UPDATE main.visits SET " + c + " = 0");
        }

        const string IconFile = "bookmark-icons.db";
        static void Bring(string exe, string profile, List<Mark> marks, bool suggest)
        {
            if (!Chromium.IsMatch(Name(exe)))
                return;
            string from = Normal(exe), saved = Path.Combine(Path.GetDirectoryName(ListFile), IconFile),
                to = Path.Combine(profile, "Default");
            var pages = new List<string>();
            Action<List<Mark>> walk = null;
            walk = l =>
            {
                foreach (var m in l)
                    if (m.Inside != null)
                        walk(m.Inside);
                    else
                        pages.Add(m.Url);
            };
            walk(marks);
            string known = Path.Combine(to, "History");
            var more = new List<string>();
            if (suggest && Make(known, Path.Combine(from, "History"), Known))
                try
                {
                    using (var d = new Lite(known))
                        more = d.Run("SELECT url FROM urls WHERE instr(url, '?') = 0").Select(x => x[0]).ToList();
                }
                catch (IOException)
                {
                }

            // On a USB drive the icons stay with the list, for PCs where this browser has never seen these sites.
            string icons = Path.Combine(from, "Favicons");
            if (pages.Count > 0)
                try
                {
                    if (File.Exists(icons) && (!File.Exists(saved)
                        || File.GetLastWriteTimeUtc(saved) < File.GetLastWriteTimeUtc(ListFile)))
                        SaveIcons(icons, saved, pages);
                }
                catch (Exception)
                {
                }

            if (pages.Count + more.Count == 0)
                return;
            bool own = false;
            try
            {
                if (File.Exists(icons))
                    using (var d = new Lite(":memory:"))
                    {
                        d.Run("ATTACH DATABASE ? AS o", new Uri(icons).AbsoluteUri + "?mode=ro&immutable=1");
                        own = !File.Exists(saved)
                            || d.Run("SELECT 1 FROM o.icon_mapping WHERE page_url IN ("
                            + string.Join(",", pages.Select(p => "?")) + ") LIMIT 1", pages.ToArray()).Count > 0;
                    }
            }
            catch (Exception)
            {
            }

            if (!own || !Make(Path.Combine(to, "Favicons"), icons, d => Icons(d, pages.Concat(more))))
                Make(Path.Combine(to, "Favicons"), saved, d => Icons(d, pages));
        }

        static void SaveIcons(string icons, string saved, List<string> pages)
        {
            string part = saved + ".new";
            File.Delete(part);
            if (!Make(part, icons, d => Icons(d, pages)))
                return;
            using (var d = new Lite(part))
                if (d.Run("SELECT count(*) FROM favicons")[0][0] == "0")
                {
                    d.Dispose();
                    File.Delete(part);
                    return;
                }

            File.Delete(saved);
            File.Move(part, saved);
        }

        // A new folder that only this user can open and, with full protection, that ordinary programs can't read or
        // change.
        public static string NewProfile(string exe, bool suggest)
        {
            string dir = Path.Combine(Home, Prefix + Guid.NewGuid().ToString("N")),
                rules = "D:P(A;OICI;FA;;;" + WindowsIdentity.GetCurrent().User.Value + ")(A;OICI;FA;;;SY)";
            bool made = false;
            foreach (var r in new[]
            {
                rules + "S:(ML;OICI;NWNRNX;;;HI)",
                rules
            }

            )
            {
                IntPtr sd;
                if (made || !ConvertStringSecurityDescriptorToSecurityDescriptor(r, 1, out sd, IntPtr.Zero))
                    continue;
                try
                {
                    var sa = new SECURITY_ATTRIBUTES
                    {
                        sd = sd
                    };
                    sa.len = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
                    made = CreateDirectory(dir, ref sa);
                }
                finally
                {
                    LocalFree(sd);
                }
            }

            if (!made)
                throw new IOException("A private folder for the browser couldn't be made.");
            var marks = Marks();
            if (Gecko.IsMatch(Name(exe)) && marks.Count > 0)
                File.WriteAllText(Path.Combine(dir, "bookmarks.html"),
                    ("<!DOCTYPE NETSCAPE-Bookmark-file-1>\n<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; "
                    + "charset=UTF-8\">\n<TITLE>Bookmarks</TITLE>\n<DL><p>\n<DT><H3 "
                    + "PERSONAL_TOOLBAR_FOLDER=\"true\">Bookmarks bar</H3>\n") + Html(marks) + "</DL><p>\n",
                    Encoding.UTF8);
            if (Gecko.IsMatch(Name(exe)))
                File.WriteAllText(Path.Combine(dir, "user.js"),
                    ("user_pref(\"browser.download.useDownloadDir\", false);\nuser_pref(\"signon.rememberSignons\", "
                    + "false);\nuser_pref(\"extensions.formautofill.creditCards.enabled\", "
                    + "false);\nuser_pref(\"browser.shell.checkDefaultBrowser\", "
                    + "false);\nuser_pref(\"browser.aboutwelcome.enabled\", false);\n")
                    + (marks.Count == 0 ? "" : ("user_pref(\"browser.places.importBookmarksHTML\", "
                    + "true);\nuser_pref(\"browser.toolbars.bookmarks.visibility\", \"always\");\n")));
            else
            {
                // so the browser doesn't add the PC maker's own bookmarks
                File.WriteAllText(Path.Combine(dir, "Local State"), "{\"fre\":{\"oem_bookmarks_set\":true}}");
                Directory.CreateDirectory(Path.Combine(dir, "Default"));
                File.WriteAllText(Path.Combine(dir, "Default", "Preferences"),
                    "{\"download\":{\"prompt_for_download\":true},\"credentials_enable_service\":false,\"profile\":{\"password_manager_enabled\":false},\"autofill\":{\"profile_enabled\":false,\"credit_card_enabled\":false}" + (marks.Count == 0 ? "" : ",\"bookmark_bar\":{\"show_on_all_tabs\":true}") + "}");
                int id = 3;
                if (marks.Count > 0)
                    File.WriteAllText(Path.Combine(dir, "Default", "Bookmarks"),
                        ("{\"roots\":{\"bookmark_bar\":{\"id\":\"1\",\"name\":\"Bookmarks "
                        + "bar\",\"type\":\"folder\",\"children\":[") + Json(marks, ref id)
                        + ("]},\"other\":{\"id\":\"2\",\"name\":\"Other "
                        + "bookmarks\",\"type\":\"folder\",\"children\":[]},\"synced\":{\"id\":\"3\",\"name\":\"Mobile bookmarks\",\"type\":\"folder\",\"children\":[]}},\"version\":1}"));
            }

            Bring(exe, dir, marks, suggest);
            return dir;
        }

        // Is this one of the browsers that SafeSpace opened with an empty profile?
        public static bool IsPrivate(int pid)
        {
            string c = Native.CommandLine(pid);
            return c != null && c.IndexOf("\\" + Prefix, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool Any
        {
            get
            {
                try
                {
                    return Directory.GetDirectories(Home, Prefix + "*").Length > 0;
                }
                catch
                {
                    return true;
                }
            }
        }

        // Deletes every such profile, including one left by a crash. Returns false if something is still in the way.
        public static bool Forget(int ms)
        {
            var w = Stopwatch.StartNew();
            while (true)
            {
                string[] left;
                try
                {
                    left = Directory.GetDirectories(Home, Prefix + "*");
                }
                catch
                {
                    return false;
                }

                if (left.Length == 0)
                    return true;
                foreach (var d in left)
                    try
                    {
                        if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                            Directory.Delete(d);
                        else
                            Directory.Delete(d, true);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }

                if (w.ElapsedMilliseconds > ms)
                {
                    try
                    {
                        return Directory.GetDirectories(Home, Prefix + "*").Length == 0;
                    }
                    catch
                    {
                        return false;
                    }
                }

                Thread.Sleep(200);
            }
        }
    }
}
