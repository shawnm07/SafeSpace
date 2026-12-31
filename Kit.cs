// The secure drive: finds the vaults and workbooks carried next to SafeSpace and offers to open them on the private
// desktop.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SafeSpace
{
    static class Kit
    {
        public static readonly bool Kee = File.Exists(Drive.Kit), On = Drive.Carried || Kee;
        public static string Name
        {
            get
            {
                return Drive.Carried ? "Secure drive (" + Drive.Root.TrimEnd('\\') + ")" : "Secure folder";
            }
        }

        public static string Start
        {
            get
            {
                return Drive.Carried ? Drive.Root : Drive.Folder;
            }
        }

        public static bool IsVault(string f)
        {
            return f.EndsWith(".kdbx", StringComparison.OrdinalIgnoreCase);
        }

        // Vaults first, then workbooks. The order never depends on anything but the names, so the private desktop can
        // be told which one was picked by its number.
        public static List<string> Files()
        {
            if (!On)
                return new List<string>();
            var res = new List<string>();
            foreach (var d in new[]
            {
                Drive.Folder,
                Start
            }.Distinct(StringComparer.OrdinalIgnoreCase))
                try
                {
                    res.AddRange(Directory.GetFiles(d)
                        .Where(f => !Path.GetFileName(f).StartsWith("~$") && (IsVault(f) || Bar.AppFor(f) == "Excel")));
                }
                catch (Exception)
                {
                }

            return res.OrderBy(f => IsVault(f) ? 0 : 1).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // What SafeSpace's own read-only viewer can open.
        public static bool CanView(string f)
        {
            string e = Path.GetExtension(f).ToLowerInvariant();
            return e == ".xlsx" || e == ".xlsm";
        }
    }

    // Shown first on the private desktop when SafeSpace runs from the drive.
    class KitForm : Form
    {
        public KitForm(Action<string, bool> open, Action browse)
        {
            Func<int, int> px = Look.Px;
            Text = Kit.Name;
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Look.Bg;
            ForeColor = Look.Text;
            ShowIcon = false;
            ShowInTaskbar = false;
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            Look.DarkFrame(this);
            Frame.Center(this);
            var files = Kit.Files();
            int rows = Math.Min(6, Math.Max(1, files.Count));
            ClientSize = new Size(px(560), px(150) + rows * px(62));
            var top = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = px(84),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(px(20), px(16), px(20), 0)
            };
            top.Controls.Add(new Label { Text = Kit.Name, AutoSize = true, UseMnemonic = false,
                Font = new Font("Segoe UI Semibold", 14f), Margin = new Padding(0) });
            top.Controls.Add(new Label { Text = files.Count == 0
                ? "Put your .kdbx vault and locked .xlsx workbook next to SafeSpace.exe."
                : "These files are on your drive. They open here, on the private desktop.", AutoSize = true,
                ForeColor = Look.Dim, Margin = new Padding(px(1), px(4), 0, 0) });
            line = (Label)top.Controls[1];
            usual = line.Text;
            var foot = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = px(62),
                Padding = new Padding(px(20), px(12), 0, 0)
            };
            var all = new Pill("All files and backups\u2026", false);
            all.Click += delegate
            {
                browse();
            };
            foot.Controls.Add(all);
            var list = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Padding = new Padding(px(20), 0, px(12), 0)
            };
            Look.DarkScroll(list);
            foreach (var x in Enumerable.Reverse(files))
            {
                string f = x;
                bool vault = Kit.IsVault(f);
                var row = new TableLayoutPanel
                {
                    Dock = DockStyle.Top,
                    Height = px(62),
                    ColumnCount = 3,
                    RowCount = 1,
                    Margin = new Padding(0)
                };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, px(38)));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                row.Controls.Add(new PictureBox { Image = Glyph.Get(vault ? "private" : "sheet", px(22), Look.Accent),
                    SizeMode = PictureBoxSizeMode.CenterImage, Dock = DockStyle.Fill,
                    Margin = new Padding(0, 0, px(10), 0) }, 0, 0);
                string when = "";
                try
                {
                    when = ", changed " + File.GetLastWriteTime(f).ToString("MMM d, yyyy");
                }
                catch (Exception)
                {
                }

                var words = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    ColumnCount = 1,
                    RowCount = 2,
                    Margin = new Padding(0)
                };
                words.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                words.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                words.Controls.Add(new Label { Text = Path.GetFileName(f), AutoEllipsis = true, UseMnemonic = false,
                    Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(0) }, 0, 0);
                words.Controls.Add(new Label { Text = (vault ? "Password vault" : "Workbook") + when,
                    ForeColor = Look.Dim, Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft,
                    Margin = new Padding(0) }, 0, 1);
                row.Controls.Add(words, 1, 0);
                var go = new FlowLayoutPanel
                {
                    AutoSize = true,
                    WrapContents = false,
                    Anchor = AnchorStyles.Right,
                    Margin = new Padding(0)
                };
                var main = new Pill("Open", true)
                {
                    AccessibleName = "Open " + Path.GetFileName(f)
                };
                main.Click += delegate
                {
                    open(f, false);
                };
                if (!vault && Kit.CanView(f))
                {
                    var look = new Pill("Viewer", false)
                    {
                        AccessibleName = "Open " + Path.GetFileName(f) + " in the read-only viewer"
                    };
                    look.Click += delegate
                    {
                        open(f, true);
                    };
                    go.Controls.Add(look);
                }

                go.Controls.Add(main);
                row.Controls.Add(go, 2, 0);
                list.Controls.Add(row);
            }

            Controls.Add(list);
            Controls.Add(top);
            Controls.Add(foot);
        }

        Label line;
        string usual;
        public void Say(string s)
        {
            line.Text = s ?? usual;
            line.Update();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Look.NoCapture(this);
        }
    }

    partial class Bar
    {
        public static int Pick = -1; // the file chosen in SafeSpace's main window, by its place in Kit.Files
        IEnumerable<Form> Docs()
        {
            return Application.OpenForms.Cast<Form>()
                .Where(f => f is Viewer || f is SheetForm || f is KitForm).ToList();
        }

        void ShowKit()
        {
            var k = Application.OpenForms.OfType<KitForm>().FirstOrDefault();
            if (k != null)
            {
                if (Room.IsIconic(k.Handle))
                    Room.ShowWindowAsync(k.Handle, 9);
                k.Activate();
                return;
            }

            k = new KitForm((f, viewer) =>
            {
                if (viewer)
                {
                    opened.Add(Path.GetFileName(f));
                    View_(f);
                }
                else
                    OpenFile(f);
            }, Files);
            k.FormClosed += delegate
            {
                k.Dispose();
            };
            k.Show();
        }

        // Shows what's on the drive, and opens only what the user picked before coming here.
        void StartKit()
        {
            var all = Kit.Files();
            string pick = Pick >= 0 && Pick < all.Count ? all[Pick] : null;
            ShowKit();
            var kee = Room.KnownApps().FirstOrDefault(k => k.Key == "KeePassXC").Value;
            // KnownApps leaves out a copy that isn't signed by its maker, so say why it wasn't used.
            if (Kit.Kee && !Trust.Shielded(Drive.Kit)
                && (kee == null || !kee.Equals(Drive.Kit, StringComparison.OrdinalIgnoreCase)))
                Ask.Tell(this, "Don't trust the KeePassXC on this drive",
                    "It isn't signed by its maker, so it was swapped or damaged, and SafeSpace won't open it. "
                    + (kee != null ? "The copy installed on this PC is used instead."
                    : "Don't type your vault password here.")
                    + "\n\nCopy KeePassXC again from keepassxc.org or your second drive.");
            if (pick != null)
                OpenFile(pick);
        }

        // A password manager carried on a drive is checked file by file before it opens, because any PC the drive was
        // in could have changed it.
        bool checking_;
        bool Whole(string exe, string name)
        {
            if (checking_)
                return false;
            checking_ = true;
            try
            {
                return Whole_(exe, name);
            }
            finally
            {
                checking_ = false;
            } // a second click while it checks does nothing
        }

        bool Whole_(string exe, string name)
        {
            if (!name.Equals("keepassxc", StringComparison.OrdinalIgnoreCase) || Trust.Shielded(exe))
                return true;
            List<string> bad = null;
            var t = new System.Threading.Thread(delegate ()
            {
                try
                {
                    bad = Trust.Altered(exe, Room.Maker("KeePassXC"));
                }
                catch (Exception x)
                {
                    bad = new List<string>
                    {
                        "check failed (" + x.GetType().Name + ")"
                    };
                }
            });
            t.IsBackground = true;
            t.Start();
            var k = Application.OpenForms.OfType<KitForm>().FirstOrDefault();
            if (!t.Join(400) && k != null)
                k.Say("Checking KeePassXC before it opens\u2026");
            Wait(() => bad != null || leaving, 120000);
            if (k != null && !k.IsDisposed)
                k.Say(null);
            if (bad == null)
                return false;
            if (bad.Count == 0)
                return true;
            return Ask.Show(this, "KeePassXC has been changed",
                "These files in its folder don't belong to it, or can't be checked:\n\n"
                + string.Join("\n", bad.Take(8)) + (bad.Count > 8 ? "\nand " + (bad.Count - 8) + " more" : "")
                + ("\n\nThey could read your passwords. Don't type your vault password on this PC. Copy KeePassXC "
                + "again from keepassxc.org or your second drive."), "Open anyway", "Don't open");
        }

        // Excel when it's there and works, otherwise SafeSpace's own read-only viewer.
        string waiting;
        DateTime asked;
        void OpenBook(string f, string excel)
        {
            bool can = Kit.CanView(f);
            if (excel == null)
            {
                View_(f);
                return;
            }

            if (can && Elsewhere("excel").Count > 0
                && !Apps(false).Select(NameOf).Contains("excel", StringComparer.OrdinalIgnoreCase))
            {
                if (Ask.Show(this, "Excel is open on your normal desktop",
                    "It isn't protected there, so it can't be used here at the same time. The viewer can show this "
                    + "workbook instead, read only.", "Use the viewer", "Cancel"))
                    View_(f);
                return;
            }

            if (Launch(excel, f))
            {
                if (can)
                {
                    waiting = f;
                    asked = DateTime.UtcNow;
                }
            }
            else if (can)
                View_(f);
        }

        void WatchExcel()
        {
            if (waiting == null || leaving)
                return;
            double s = (DateTime.UtcNow - asked).TotalSeconds;
            if (Native.Windows(true).Keys.Any(p => NameOf(p).Equals("excel", StringComparison.OrdinalIgnoreCase)))
            {
                waiting = null;
                return;
            }

            bool gone = s > 4 && !Room.InJob(IntPtr.Zero)
                .Any(p => NameOf(p).Equals("excel", StringComparison.OrdinalIgnoreCase));
            if (!gone && s < 30)
                return;
            string f = waiting;
            waiting = null;
            BeginInvoke((Action)delegate
            {
                if (gone || Ask.Show(this, "Excel hasn't opened yet",
                    "Open this workbook in the read-only viewer instead?", "Use the viewer", "Keep waiting"))
                    View_(f);
            });
        }

        void View_(string f)
        {
            SheetForm.Place = Frame.Center;
            try
            {
                var s = SheetForm.Ask(this, f);
                if (s == null)
                    return;
                if (leaving)
                {
                    s.Dispose();
                    return;
                }

                s.ShowInTaskbar = false;
                Look.DarkFrame(s);
                Frame.Center(s);
                s.FormClosed += delegate
                {
                    s.Dispose();
                };
                s.Show();
            }
            catch (Exception x)
            {
                Ask.Tell(this, "Couldn't open this workbook",
                    x is OutOfMemoryException ? "It's too big for the viewer." : x.Message);
            }
        }
    }
}
