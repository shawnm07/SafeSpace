// Running from a USB drive on any PC: where settings live, what to warn about, opening the drive's files, and tidying
// up afterwards.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SafeSpace
{
    static class Drive
    {
        public static readonly string Exe = Application.ExecutablePath, Folder = Path.GetDirectoryName(Exe),
            Root = Path.GetPathRoot(Exe);
        // On a drive of its own, rather than on the PC's Windows drive.
        public static readonly bool Carried = !string.Equals(Root,
            Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)),
            StringComparison.OrdinalIgnoreCase);
        // Settings travel with the drive, so they aren't left on the PC.
        public static readonly string Data = Carried ? Path.Combine(Folder, "SafeSpace Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SafeSpace");
        // Kept out of sight on the drive, like the other app folders.
        public static void MakeData()
        {
            Directory.CreateDirectory(Data);
            if (Carried)
                File.SetAttributes(Data, File.GetAttributes(Data) | FileAttributes.Hidden);
        }

        // KeePassXC as carried in the kit: its folder sits beside SafeSpace and holds its own settings.
        public static readonly string Kit = Path.Combine(Folder, "KeePassXC", "KeePassXC.exe");
        public static string KeeArgs(string exe, string file)
        {
            string dir = Path.GetDirectoryName(exe), up = Path.GetDirectoryName(dir), args = "";
            if (!File.Exists(Path.Combine(dir, ".portable")) && Carried)
            {
                try
                {
                    MakeData();
                }
                catch
                {
                }

                args = "--config \"" + Path.Combine(Data, "keepassxc.ini") + "\" --localconfig \""
                    + Path.Combine(Data, "keepassxc-local.ini") + "\"";
            } // so it remembers nothing on this PC

            // Opened without a file, the kit's copy goes straight to the databases beside it.
            if (file == null && exe.Equals(Kit, StringComparison.OrdinalIgnoreCase))
                try
                {
                    foreach (var f in Directory.GetFiles(up, "*.kdbx")
                        .Where(f => f.EndsWith(".kdbx", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).Take(8))
                        args += " \"" + f + "\"";
                }
                catch
                {
                }

            return args.Trim();
        }

        // Files that make Windows load extra code into a program. None of these belong beside SafeSpace.exe.
        public static List<string> PlantedFiles(string folder)
        {
            try
            {
                return Directory.GetFiles(folder).Select(Path.GetFileName)
                    .Where(n => n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    || System.Text.RegularExpressions.Regex.IsMatch(n, @"\.exe\.(config|local|manifest)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    .Concat(Directory.GetDirectories(folder).SelectMany(Rider)).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        // .NET also looks one folder down: in a folder with the same name as the part it wants, or one named after a
        // language.
        static IEnumerable<string> Rider(string d)
        {
            string n = Path.GetFileName(d);
            try
            {
                return Directory.GetFiles(d).Select(Path.GetFileName)
                    .Where(f => f.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase)
                    || f.Equals(n + ".dll", StringComparison.OrdinalIgnoreCase)).Select(f => n + "\\" + f).ToList();
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        // Password managers and other known apps carried on the drive, for example E:\KeePassXC\KeePassXC.exe.
        static List<string> folders;
        public static string Find(string exe)
        {
            return Carried ? Find(Root, exe) : null;
        }

        public static string Find(string root, string exe)
        {
            if (folders == null || !folders[0].Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                folders = new List<string>
                {
                    root
                };
                Func<string, string[]> sub = d =>
                {
                    try
                    {
                        return Directory.GetDirectories(d);
                    }
                    catch
                    {
                        return new string[0];
                    }
                };
                foreach (var a in sub(root).Take(200))
                {
                    folders.Add(a);
                    foreach (var b in sub(a).Take(100))
                    {
                        folders.Add(b);
                        foreach (var c in sub(Path.Combine(b, "App")).Take(10))
                            folders.Add(c);
                    }
                }
            }

            return folders.Select(f => Path.Combine(f, exe)).FirstOrDefault(File.Exists);
        }

        // Things about this PC that weaken the protection. Shown before safe mode is turned on. Needs an STA thread.
        public static List<string> Warnings()
        {
            var res = new List<string>();
            try
            {
                using (var k =
                    Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"))
                    if (k != null && (k.GetValue("EnableLUA") as int? ) == 0)
                        res.Add("Admin prompts (UAC) are turned off, so any program here may have admin rights.");
            }
            catch
            {
            }

            try
            {
                bool any = false, on = false;
                using (var q = new System.Management.ManagementObjectSearcher(@"root\SecurityCenter2",
                    "SELECT productState FROM AntiVirusProduct"))
                    foreach (var o in q.Get())
                    {
                        any = true;
                        if ((Convert.ToInt64(o["productState"]) & 0x1000) != 0)
                            on = true;
                    }

                if (!on)
                    res.Add(any ? "Antivirus is turned off on this PC." : "No antivirus was found on this PC.");
            }
            catch
            {
            }

            try
            {
                bool off = false;
                foreach (var h in new[]
                {
                    Registry.CurrentUser,
                    Registry.LocalMachine
                }

                )
                    using (var k = h.OpenSubKey(@"Software\Policies\Microsoft\Windows\WindowsAI"))
                        if (k != null && (k.GetValue("DisableAIDataAnalysis") as int? ) == 1)
                            off = true;
                string ukp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CoreAIPlatform.00", "UKP");
                if (!off && Directory.Exists(ukp)
                    && Directory.EnumerateFiles(ukp, "*", SearchOption.AllDirectories).Any())
                    res.Add("Windows Recall may be saving pictures of the screen. Pause it in Settings > Privacy & "
                        + "security > Recall & snapshots.");
            }
            catch
            {
            }

            if (Carried)
                try
                {
                    dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    object v = sh.NameSpace(Root).Self.ExtendedProperty("System.Volume.BitLockerProtection");
                    if (v is int && (int)v == 2)
                        res.Add("This drive isn't encrypted, so anyone who finds it can read it.");
                }
                catch
                {
                }

            return res;
        }

        // Removes this PC's shortcuts and recent-file entries that point at the drive. Nothing on the drive is touched.
        public static int Tidy(string officeKey, string recent, string root, IEnumerable<string> opened, DateTime since)
        {
            int n = 0;
            if (root.Length < 3)
                return 0;
            using (var k = Registry.CurrentUser.OpenSubKey(officeKey, true))
                if (k != null)
                    n += TidyKey(k, root, 0);
            foreach (var name in opened.Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var dir in new[]
                {
                    recent,
                    Path.Combine(recent, @"..\..\Office\Recent")
                }

                )
                    foreach (var link in new[]
                    {
                        name,
                        Path.GetFileNameWithoutExtension(name)
                    }

                    )
                        try
                        {
                            var f = new FileInfo(Path.Combine(dir, link + ".lnk"));
                            if (f.Exists && f.LastWriteTimeUtc >= since)
                            {
                                f.Delete();
                                n++;
                            }
                        }
                        catch
                        {
                        }

            return n;
        }

        static int TidyKey(RegistryKey k, string root, int depth)
        {
            int n = 0;
            string name = k.Name.Substring(k.Name.LastIndexOf('\\') + 1);
            if (name == "File MRU" || name == "Place MRU" || name == "TrustRecords")
                foreach (var v in k.GetValueNames())
                    if (v.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                        || ((k.GetValue(v) as string) ?? "").IndexOf("*" + root,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        k.DeleteValue(v, false);
                        n++;
                    }

            if (depth < 6)
                foreach (var s in k.GetSubKeyNames())
                    try
                    {
                        using (var c = k.OpenSubKey(s, true))
                            if (c != null)
                                n += TidyKey(c, root, depth + 1);
                    }
                    catch
                    {
                    }

            return n;
        }
    }

    // A small file browser. Windows' own one loads other companies' add-ons and remembers what was opened.
    class FilePicker : Form
    {
        readonly ListView list = new ListView();
        readonly Label where = new Label();
        readonly Func<string, bool> show;
        string at;
        public string Chosen;
        public FilePicker(string title, string start, Func<string, bool> show)
        {
            this.show = show;
            Text = title;
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Look.Bg;
            ForeColor = Look.Text;
            ClientSize = new Size(Look.Px(620), Look.Px(480));
            StartPosition = FormStartPosition.CenterScreen;
            Frame.Center(this);
            TopMost = true;
            ShowIcon = false;
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            Look.DarkFrame(this);
            var top = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(Look.Px(14), Look.Px(12), Look.Px(14), Look.Px(10)),
                WrapContents = false
            };
            var up = new Pill("Up", false);
            up.Click += delegate
            {
                Up();
            };
            where.AutoSize = true;
            where.ForeColor = Look.Dim;
            where.UseMnemonic = false;
            where.Margin = new Padding(Look.Px(6), Look.Px(8), 0, 0);
            top.Controls.Add(up);
            top.Controls.Add(where);
            var foot = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(Look.Px(14), Look.Px(12), Look.Px(6), Look.Px(12))
            };
            var no = new Pill("Cancel", false)
            {
                DialogResult = DialogResult.Cancel
            };
            var ok = new Pill("Open", true);
            ok.Click += delegate
            {
                Go();
            };
            foot.Controls.Add(no);
            foot.Controls.Add(ok);
            CancelButton = no;
            AcceptButton = ok;
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.MultiSelect = false;
            list.HeaderStyle = ColumnHeaderStyle.None;
            list.BorderStyle = BorderStyle.None;
            list.BackColor = Look.Panel;
            list.ForeColor = Look.Text;
            list.SmallImageList = new ImageList
            {
                ImageSize = new Size(Look.Px(4), Look.Px(26))
            };
            list.Columns.Add("Name", Look.Px(460));
            list.Columns.Add("Size", Look.Px(110), HorizontalAlignment.Right);
            Look.DarkScroll(list);
            list.DoubleClick += delegate
            {
                Go();
            };
            Controls.Add(list);
            Controls.Add(top);
            Controls.Add(foot);
            Fill(start);
            Shown += delegate
            {
                list.Focus();
            };
        }

        void Up()
        {
            Fill(at == null ? null : Path.GetDirectoryName(at));
        }

        void Fill(string dir)
        {
            var rows = new List<ListViewItem>();
            try
            {
                if (dir == null)
                    foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
                        rows.Add(new ListViewItem((d.VolumeLabel + " (" + d.Name.TrimEnd('\\') + ")").Trim()) { Tag =
                            d.Name, ForeColor = Look.Accent });
                else
                {
                    Func<FileSystemInfo, bool> plain = f =>
                        (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
                    var di = new DirectoryInfo(dir);
                    foreach (var d in di.GetDirectories().Where(plain))
                        rows.Add(new ListViewItem(d.Name) { Tag = d.FullName, ForeColor = Look.Accent });
                    foreach (var f in di.GetFiles().Where(f => plain(f) && show(f.Name)))
                    {
                        var i = new ListViewItem(f.Name)
                        {
                            Tag = f.FullName
                        };
                        i.SubItems.Add(f.Length < 1024 * 1024 ? (f.Length + 1023) / 1024 + " KB"
                            : (f.Length / 1048576.0).ToString("0.0") + " MB");
                        rows.Add(i);
                    }
                }
            }
            catch (Exception x)
            {
                Ask.Tell(this, "Can't open that folder", x.Message);
                return;
            }

            at = dir;
            where.Text = dir ?? "This PC";
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(rows.ToArray());
            if (rows.Count > 0)
            {
                rows[0].Selected = rows[0].Focused = true;
            }

            list.EndUpdate();
        }

        void Go()
        {
            if (list.SelectedItems.Count == 0)
                return;
            string p = (string)list.SelectedItems[0].Tag;
            if (Directory.Exists(p))
                Fill(p);
            else
            {
                Chosen = p;
                DialogResult = DialogResult.OK;
            }
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (k == Keys.Back)
            {
                Up();
                return true;
            }

            return base.ProcessCmdKey(ref m, k);
        }

        public static string Pick(IWin32Window owner, string title, string start, Func<string, bool> show)
        {
            using (var f = new FilePicker(title, start, show))
                return f.ShowDialog(owner) == DialogResult.OK ? f.Chosen : null;
        }
    }

    // Read-only viewer for text, pictures and PDFs. It needs no other app and writes nothing to the PC.
    class Viewer : Form
    {
        static readonly string[] TextTypes =
        {
            ".txt",
            ".csv",
            ".tsv",
            ".md",
            ".log",
            ".json",
            ".xml",
            ".ini",
            ".yaml",
            ".yml"
        }, Pictures =
        {
            ".png",
            ".jpg",
            ".jpeg",
            ".bmp",
            ".gif",
            ".tif",
            ".tiff"
        };
        public static bool Can(string file)
        {
            string e = Path.GetExtension(file).ToLowerInvariant();
            return e == ".pdf" || TextTypes.Contains(e) || Pictures.Contains(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Look.NoCapture(this);
        }

        public readonly int Pages = 1;
        int page;
        Pdf pdf;
        readonly PictureBox pic;
        readonly Panel scroll;
        readonly Label count = new Label();
        public Image Shown_
        {
            get
            {
                return pic == null ? null : pic.Image;
            }
        }

        public Viewer(string file)
        {
            Text = Path.GetFileName(file);
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Look.Bg;
            ForeColor = Look.Text;
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            Frame.Center(this);
            Look.DarkFrame(this);
            var area = Screen.PrimaryScreen.Bounds;
            ClientSize = new Size(Math.Min(Look.Px(900), area.Width * 8 / 10),
                Math.Min(Look.Px(760), area.Height * 8 / 10));
            if (new FileInfo(file).Length > 200L * 1024 * 1024)
                throw new InvalidOperationException("This file is too big for the viewer (over 200 MB).");
            string e = Path.GetExtension(file).ToLowerInvariant();
            if (TextTypes.Contains(e))
            {
                string t;
                using (var r = new StreamReader(file, System.Text.Encoding.UTF8, true))
                    t = r.ReadToEnd();
                t = t.Replace("\r\n", "\n").Replace("\n", "\r\n");
                var box = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    MaxLength = 0,
                    ScrollBars = ScrollBars.Both,
                    WordWrap = e == ".txt" || e == ".md",
                    Dock = DockStyle.Fill,
                    BorderStyle = BorderStyle.None,
                    BackColor = Look.Panel,
                    ForeColor = Look.Text,
                    Font = new Font("Consolas", 10f),
                    Text = t
                };
                Look.DarkScroll(box);
                var pad = new Panel
                {
                    Dock = DockStyle.Fill,
                    Padding = new Padding(Look.Px(14)),
                    BackColor = Look.Panel
                };
                pad.Controls.Add(box);
                Controls.Add(pad);
                Shown += delegate
                {
                    box.Select(0, 0);
                };
                return;
            }

            pic = new PictureBox();
            byte[] all = File.ReadAllBytes(file);
            if (e != ".pdf")
            {
                pic.Dock = DockStyle.Fill;
                pic.SizeMode = PictureBoxSizeMode.Zoom;
                pic.Image = Image.FromStream(new MemoryStream(all));
                Controls.Add(pic);
                return;
            }

            pdf = new Pdf(all);
            Pages = pdf.Count;
            pic.SizeMode = PictureBoxSizeMode.AutoSize;
            scroll = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true
            };
            Look.DarkScroll(scroll);
            scroll.Controls.Add(pic);
            Controls.Add(scroll);
            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                Padding = new Padding(Look.Px(12), Look.Px(8), 0, Look.Px(8))
            };
            var back = new Pill("Previous", false);
            var next = new Pill("Next", false);
            back.Click += delegate
            {
                Go(page - 1);
            };
            next.Click += delegate
            {
                Go(page + 1);
            };
            count.AutoSize = true;
            count.ForeColor = Look.Dim;
            count.Margin = new Padding(Look.Px(6), Look.Px(8), 0, 0);
            bar.Controls.Add(back);
            bar.Controls.Add(next);
            bar.Controls.Add(count);
            Controls.Add(bar);
            Go(0);
        }

        public void Go(int n)
        {
            if (n < 0 || n >= Pages)
                return;
            var img = pdf.Render(n, Math.Max(400, ClientSize.Width - Look.Px(40)));
            if (pic.Image != null)
                pic.Image.Dispose();
            pic.Image = img;
            page = n;
            count.Text = "Page " + (n + 1) + " of " + Pages;
            pic.Left = Math.Max(0, (scroll.ClientSize.Width - pic.Width) / 2);
            scroll.AutoScrollPosition = Point.Empty;
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (pdf != null && (k == Keys.PageDown || k == Keys.Right))
            {
                Go(page + 1);
                return true;
            }

            if (pdf != null && (k == Keys.PageUp || k == Keys.Left))
            {
                Go(page - 1);
                return true;
            }

            if (k == Keys.Escape)
            {
                Close();
                return true;
            }

            return base.ProcessCmdKey(ref m, k);
        }

        protected override void Dispose(bool d)
        {
            if (d && pic != null && pic.Image != null)
                pic.Image.Dispose();
            if (d && pdf != null)
            {
                pdf.Close();
                pdf = null;
            }

            base.Dispose(d);
        }
    }

    // Windows' own PDF reader, used in memory. The work runs on another thread because Windows answers on the one that
    // asked.
    class Pdf
    {
        object doc;
        public int Count;
        public Pdf(byte[] all)
        {
            Off(delegate
            {
                Load(all);
                return null;
            });
        }

        // One thread does all the PDF work and stays until SafeSpace closes. Windows' PDF reader crashes on exit if its
        // thread is gone.
        static readonly object gate = new object ();
        static Action job;
        static Thread worker;
        static T Off<T>(Func<T> f)
        {
            T r = default(T);
            Exception e = null;
            lock (gate)
            {
                using (var done = new ManualResetEvent(false))
                {
                    if (worker == null)
                    {
                        worker = new Thread(delegate ()
                        {
                            while (true)
                            {
                                Action j;
                                lock (typeof(Pdf))
                                {
                                    while (job == null)
                                        Monitor.Wait(typeof(Pdf));
                                    j = job;
                                    job = null;
                                }

                                j();
                            }
                        });
                        worker.SetApartmentState(ApartmentState.MTA);
                        worker.IsBackground = true;
                        worker.Start();
                    }

                    lock (typeof(Pdf))
                    {
                        job = delegate
                        {
                            try
                            {
                                r = f();
                            }
                            catch (Exception x)
                            {
                                e = x;
                            }

                            done.Set();
                        };
                        Monitor.Pulse(typeof(Pdf));
                    }

                    done.WaitOne();
                }
            }

            if (e != null)
                throw new InvalidOperationException("This PDF can't be shown. It may be damaged or need a password.",
                    e);
            return r;
        }

        public void Close()
        {
            Off(delegate
            {
                if (doc != null)
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(doc);
                doc = null;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                return null;
            });
        }

        static object Off(Func<object> f)
        {
            return Off<object>(f);
        }

        static void Wait(Windows.Foundation.IAsyncInfo a)
        {
            while (a.Status == Windows.Foundation.AsyncStatus.Started)
                Thread.Sleep(5);
            if (a.Status != Windows.Foundation.AsyncStatus.Completed)
                throw new InvalidOperationException("pdf");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Load(byte[] all)
        {
            var s = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var w = new Windows.Storage.Streams.DataWriter(s.GetOutputStreamAt(0));
            w.WriteBytes(all);
            Wait(w.StoreAsync());
            var op = Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(s);
            Wait(op);
            var d = op.GetResults();
            doc = d;
            Count = (int)d.PageCount;
        }

        public Image Render(int n, int width)
        {
            return Off<Image>(() => Draw(n, width));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        Image Draw(int n, int width)
        {
            using (var p = ((Windows.Data.Pdf.PdfDocument)doc).GetPage((uint)n))
            using (var s = new Windows.Storage.Streams.InMemoryRandomAccessStream())
            {
                Wait(p.RenderToStreamAsync(s,
                    new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)width }));
                var r = new Windows.Storage.Streams.DataReader(s.GetInputStreamAt(0));
                Wait(r.LoadAsync((uint)s.Size));
                var all = new byte[(int)s.Size];
                r.ReadBytes(all);
                return Image.FromStream(new MemoryStream(all));
            }
        }
    }
}
