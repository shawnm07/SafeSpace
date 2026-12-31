// The taskbar of the private desktop: an icon for each app, a button for each open window, and a menu on a right click.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace SafeSpace
{
    // Small line drawings, so no icon font has to be on the PC.
    static class Glyph
    {
        static readonly Dictionary<string, Bitmap> made = new Dictionary<string, Bitmap>();
        public static Bitmap Get(string kind, int size, Color c)
        {
            string key = kind + "|" + size + "|" + c.ToArgb();
            Bitmap b;
            if (made.TryGetValue(key, out b))
                return b;
            b = new Bitmap(size, size);
            using (var g = Graphics.FromImage(b))
            using (var n = new Pen(c, 1.2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            }

            )
            using (var f = new SolidBrush(c))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(size / 16f, size / 16f);
                if (kind == "new")
                {
                    g.DrawRectangle(n, 2, 3, 12, 10.5f);
                    g.DrawLine(n, 8, 5.8f, 8, 10.8f);
                    g.DrawLine(n, 5.5f, 8.3f, 10.5f, 8.3f);
                }
                else if (kind == "private")
                    Look.Shield(g, new RectangleF(1.5f, .5f, 13, 15), c, true);
                else if (kind == "min")
                    g.DrawLine(n, 3, 8, 13, 8);
                else if (kind == "max")
                    g.DrawRectangle(n, 3, 3, 10, 10);
                else if (kind == "restore")
                {
                    g.DrawRectangle(n, 3, 5, 8, 8);
                    g.DrawLines(n, new[] { new PointF(5, 5), new PointF(5, 3), new PointF(13, 3), new PointF(13, 11),
                        new PointF(11, 11) });
                }
                else if (kind == "left" || kind == "right")
                {
                    g.DrawRectangle(n, 2, 3, 12, 10);
                    g.FillRectangle(f, kind == "left" ? 2 : 8, 3, 6, 10);
                }
                else if (kind == "close")
                {
                    g.DrawLine(n, 4, 4, 12, 12);
                    g.DrawLine(n, 4, 12, 12, 4);
                }
                else if (kind == "closeall")
                {
                    g.DrawRectangle(n, 2, 5, 9, 9);
                    g.DrawLines(n, new[] { new PointF(5, 2), new PointF(14, 2), new PointF(14, 11) });
                    g.DrawLine(n, 4.7f, 7.7f, 8.3f, 11.3f);
                    g.DrawLine(n, 4.7f, 11.3f, 8.3f, 7.7f);
                }
                else if (kind == "end")
                {
                    g.DrawEllipse(n, 2, 2, 12, 12);
                    g.DrawLine(n, 4.2f, 4.2f, 11.8f, 11.8f);
                }
                else if (kind == "full")
                    foreach (int i in new[]
                    {
                        -1,
                        1
                    }

                    )
                        foreach (int j in new[]
                        {
                            -1,
                            1
                        }

                        )
                            g.DrawLines(n, new[] { new PointF(8 + i * 2, 8 + j * 5), new PointF(8 + i * 5, 8 + j * 5),
                                new PointF(8 + i * 5, 8 + j * 2) });
                else if (kind == "apps")
                    foreach (int i in new[]
                    {
                        2,
                        9
                    }

                    )
                        foreach (int j in new[]
                        {
                            2,
                            9
                        }

                        )
                            using (var p = Look.Round(new RectangleF(i, j, 5, 5), 2))
                                g.DrawPath(n, p);
                else if (kind == "sheet")
                {
                    g.DrawRectangle(n, 2, 2, 12, 12);
                    g.DrawLine(n, 2, 6, 14, 6);
                    g.DrawLine(n, 2, 10, 14, 10);
                    g.DrawLine(n, 6.5f, 2, 6.5f, 14);
                }
                else if (kind == "folder")
                    g.DrawLines(n, new[] { new PointF(1.8f, 13), new PointF(1.8f, 3), new PointF(6, 3),
                        new PointF(7.6f, 5), new PointF(14.2f, 5), new PointF(14.2f, 13), new PointF(1.8f, 13) });
                else if (kind == "more")
                    foreach (int i in new[]
                    {
                        3,
                        8,
                        13
                    }

                    )
                        g.FillEllipse(f, i - 1.2f, 6.8f, 2.4f, 2.4f);
                else if (kind == "leave")
                {
                    g.DrawLines(n, new[] { new PointF(8, 2.5f), new PointF(3, 2.5f), new PointF(3, 13.5f),
                        new PointF(8, 13.5f) });
                    g.DrawLine(n, 7, 8, 13.5f, 8);
                    g.DrawLines(n, new[] { new PointF(10.8f, 5.2f), new PointF(13.5f, 8), new PointF(10.8f, 10.8f) });
                }
                else
                    g.DrawRectangle(n, 3, 2, 10, 12); // any program without an icon of its own
            }

            return made[key] = b;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint PrivateExtractIcons(string file, int index, int w, int h, IntPtr[] icons, uint[] ids, uint n,
            uint flags);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);
        static readonly Dictionary<string, Bitmap> apps = new Dictionary<string,
            Bitmap>(StringComparer.OrdinalIgnoreCase);
        // The icon inside a program's own file.
        public static Bitmap App(string exe, int size)
        {
            string key = exe + "|" + size;
            Bitmap b;
            if (exe != null && apps.TryGetValue(key, out b))
                return b;
            b = null;
            try
            {
                int from = new[]
                {
                    16,
                    24,
                    32,
                    48
                }.FirstOrDefault(x => x >= size);
                if (from == 0)
                    from = 256;
                var h = new IntPtr[1];
                if (exe != null)
                    PrivateExtractIcons(exe, 0, from, from, h, new uint[1], 1, 0);
                if (h[0] != IntPtr.Zero)
                    try
                    {
                        using (var i = Icon.FromHandle(h[0]))
                        using (var all = i.ToBitmap())
                        {
                            b = new Bitmap(size, size);
                            using (var g = Graphics.FromImage(b))
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                g.DrawImage(all, new Rectangle(0, 0, size, size));
                            }
                        }
                    }
                    finally
                    {
                        DestroyIcon(h[0]);
                    }
            }
            catch (Exception)
            {
                b = null;
            }

            if (b == null)
                b = Get("app", size, Look.Dim);
            if (exe != null)
                apps[key] = b;
            return b;
        }
    }

    // One button on the taskbar. It shows an icon, and next to it a name when there is room.
    class TaskButton : Button
    {
        public Image Picture;
        public string Label = "", Tip = "";
        public bool Running, Active, Private, Stuck, Named = true;
        bool over, down;
        public Action Go = () =>
        {
        }, Another;
        public Action<TaskButton> Menu_;
        public Win Win;
        public Pin Pin;
        public static readonly int Small = Look.Px(42);
        public TaskButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint, true);
            AutoSize = false;
            Font = new Font("Segoe UI", 9.25f);
            Height = Look.Px(36);
        }

        public int Wide(int most)
        {
            return Math.Min(most, Look.Px(46)
                + TextRenderer.MeasureText(Label, Font, Size.Empty, TextFormatFlags.NoPrefix).Width);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (ModifierKeys == Keys.Shift && Another != null)
                Another();
            else
                Go();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            over = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            over = down = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                down = true;
                Invalidate();
            }

            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            down = false;
            Invalidate();
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Middle && Another != null && ClientRectangle.Contains(e.Location))
                Another();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x7B && Menu_ != null)
            {
                Menu_(this);
                return;
            }

            base.WndProc(ref m);
        } // right click, the menu key or Shift+F10

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = Active ? Look.Mix(Look.Raised, Color.White, .07f) : Running
                && Named ? Look.Mix(Look.Panel, Look.Raised, .6f) : Look.Panel;
            if (down)
                fill = Look.Mix(fill, Color.Black, .2f);
            else if (over)
                fill = Look.Mix(fill, Color.White, .09f);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            using (var p = Look.Round(r, Look.Px(10)))
            {
                using (var b = new SolidBrush(fill))
                    g.FillPath(b, p);
                if (Focused && ShowFocusCues)
                    using (var n = new Pen(Look.Accent, Look.Scale))
                        g.DrawPath(n, p);
            }

            bool text = Named && Width > Look.Px(64);
            int s = Picture == null ? 0 : Picture.Width, x = text ? Look.Px(10) : (Width - s) / 2,
                y = (Height - s) / 2 - (Running ? Look.Px(1) : 0);
            if (Picture != null)
                g.DrawImage(Picture, x, y, s, s);
            if (Private)
            {
                int d = Look.Px(13);
                var at = new RectangleF(x + s - d * .72f, y + s - d * .8f, d, d * 1.1f);
                using (var b = new SolidBrush(fill))
                    g.FillEllipse(b, RectangleF.Inflate(at, Look.Px(1), Look.Px(1)));
                Look.Shield(g, at, Look.Accent, true);
            }

            if (text)
                TextRenderer.DrawText(g, Label, Font,
                    new Rectangle(x + s + Look.Px(7), 0, Width - x - s - Look.Px(13),
                    Height - (Running ? Look.Px(1) : 0)), Look.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix);
            if (Running)
            {
                int w = Active ? Math.Min(Width - Look.Px(16), Look.Px(28)) : Look.Px(10), h = Look.Px(3);
                using (var p = Look.Round(new RectangleF((Width - w) / 2f, Height - h - Look.Px(2), w, h), h))
                using (var b = new SolidBrush(Stuck ? Look.Amber : Active ? Look.Accent : Look.Dim))
                    g.FillPath(b, p);
            }
        }
    }

    // An app that is always on the bar, and an open window.
    class Pin
    {
        public string Key, Name, Exe;
        public bool Private;
        public Action Open;
    }

    class Win
    {
        public IntPtr H;
        public int Pid;
        public string Key, Exe, Title, Name;
        public bool Private, Mine;
    }

    // A menu in SafeSpace's colors.
    class DarkMenu : ContextMenuStrip
    {
        class Paint_ : ToolStripRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                e.Graphics.Clear(Look.Panel);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (var n = new Pen(Look.Line))
                    e.Graphics.DrawRectangle(n, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }

            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
            {
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected)
                    return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = Look.Round(new RectangleF(Look.Px(4), 1, e.Item.Width - Look.Px(8), e.Item.Height - 2),
                    Look.Px(8)))
                using (var b = new SolidBrush(Look.Mix(Look.Raised, Color.White, .08f)))
                    e.Graphics.FillPath(b, p);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                using (var n = new Pen(Look.Line))
                    e.Graphics.DrawLine(n, Look.Px(10), e.Item.Height / 2, e.Item.Width - Look.Px(10),
                        e.Item.Height / 2);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont,
                    new Rectangle(e.TextRectangle.X, 0, e.Item.Width - e.TextRectangle.X, e.Item.Height), Look.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.HidePrefix);
            }

            protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
            {
                if (e.Image != null)
                    e.Graphics.DrawImage(e.Image, Look.Px(8), (e.Item.Height - Look.Px(16)) / 2, Look.Px(16),
                        Look.Px(16));
            }
        }

        public DarkMenu(Font f)
        {
            Font = f;
            BackColor = Look.Panel;
            ForeColor = Look.Text;
            Renderer = new Paint_();
            ImageScalingSize = new Size(Look.Px(16), Look.Px(16));
            Padding = new Padding(Look.Px(2), Look.Px(6), Look.Px(2), Look.Px(6));
        }

        public void Add(string text, Image i, Action go)
        {
            Items.Add(new ToolStripMenuItem(text.Replace("&", "&&"), i, delegate
            {
                go();
            }) { Padding = new Padding(Look.Px(2), Look.Px(4), Look.Px(2), Look.Px(4)) });
        }

        public void Add(string text, string glyph, Action go)
        {
            Add(text, Glyph.Get(glyph, Look.Px(16), Look.Text), go);
        }

        public void Line()
        {
            if (Items.Count > 0 && !(Items[Items.Count - 1] is ToolStripSeparator))
                Items.Add(new ToolStripSeparator());
        }
    }

    partial class Bar
    {
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr h, uint which);
        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr h, uint which);
        [DllImport("user32.dll")]
        static extern IntPtr GetLastActivePopup(IntPtr h);
        [DllImport("user32.dll")]
        static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr h, StringBuilder b, int n);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);
        readonly Panel tasks = new Panel();
        readonly ToolTip tips = new ToolTip
        {
            ShowAlways = true,
            InitialDelay = 500
        };
        readonly List<Pin> pins = new List<Pin>();
        readonly Dictionary<string, TaskButton> buttons = new Dictionary<string, TaskButton>();
        List<Win> wins = new List<Win>();
        TaskButton programs, files, more;
        readonly List<Pin> hiddenPins = new List<Pin>();
        readonly List<Win> hiddenWins = new List<Win>();
        readonly HashSet<string> launched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr last;
        static readonly int IconSize = Look.Px(22);
        // These only ever run once, so a second start would just bring the first one up.
        static readonly System.Text.RegularExpressions.Regex Single_ =
            new System.Text.RegularExpressions.Regex("^(keepassxc|keepass|bitwarden|1password)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static string KeyOf(string exe, bool priv)
        {
            string p = exe;
            try
            {
                p = Path.GetFullPath(exe);
            }
            catch (Exception)
            {
            }

            return p.ToLowerInvariant() + (priv ? "|private" : "");
        }

        void Pin_(string name, string exe, bool priv, Action open)
        {
            pins.Add(new Pin { Key = KeyOf(exe, priv), Name = name, Exe = exe, Private = priv, Open = open });
        }

        void StartTasks()
        {
            tasks.Dock = DockStyle.Fill;
            tasks.BackColor = Look.Panel;
            tasks.Controls.Add(light);
            light.Location = Point.Empty;
            programs = Tool("Other program\u2026", "apps", Browse);
            files = Tool(Kit.On ? "Secure drive" : "Open a file\u2026", "folder", Kit.On ? (Action)ShowKit : Files);
            more = Tool("More", "more", MoreApps);
            more.Named = false;
            more.Visible = false;
            foreach (var a in Room.KnownApps())
            {
                var x = a;
                Pin_(x.Key, x.Value, false, () => Launch(x.Value, null));
            }

            string web = Web.Find();
            if (web != null)
            {
                bool own = Own && Web.CanOwn(web);
                if (own)
                    Pin_(Web.Title(web) + " (my profile)", web, false, () => Launch(web, null));
                Pin_(Web.Title(web) + (own ? " (private)" : ""), web, true, () => Launch(web, null, true));
            }

            tasks.Resize += delegate
            {
                Lay();
            };
            tasks.MouseUp += (o, e) =>
            {
                if (e.Button == MouseButtons.Right)
                    AllMenu();
            };
            Tasks_();
        }

        TaskButton Tool(string name, string glyph, Action go)
        {
            var b = new TaskButton
            {
                Label = name,
                Picture = Glyph.Get(glyph, Look.Px(18), Look.Text),
                Go = go,
                AccessibleName = name
            };
            tips.SetToolTip(b, name.TrimEnd('\u2026'));
            b.Menu_ = x => AllMenu();
            tasks.Controls.Add(b);
            return b;
        }

        // Windows a taskbar would list: not ones that belong to another window that can be seen.
        List<Win> Open_()
        {
            var res = new List<Win>();
            var seen = new HashSet<IntPtr>();
            foreach (var m in Docs())
            {
                seen.Add(m.Handle);
                bool kit = m is KitForm;
                res.Add(new Win { H = m.Handle, Pid = self, Key = kit ? "drive" : "viewer", Exe = Drive.Exe,
                    Title = m.Text, Name = kit ? "Secure drive" : "Viewer", Mine = true });
            }

            foreach (var w in Native.Windows(true))
                if (w.Key != self)
                    foreach (var h in w.Value)
                    {
                        IntPtr owner = GetWindow(h, 4);
                        if (owner != IntPtr.Zero && Native.IsWindowVisible(owner)
                            && (Native.GetWindowLong(h, -20) & 0x40000) == 0)
                            continue;
                        if (!seen.Add(h))
                            continue;
                        var old = wins.FirstOrDefault(o => o.H == h && o.Pid == w.Key);
                        string exe = old != null ? old.Exe : Native.ImagePath(w.Key);
                        bool priv = old != null ? old.Private : exe != null && Web.Is(exe) && Web.IsPrivate(w.Key);
                        var b = new StringBuilder(300);
                        GetWindowText(h, b, 300);
                        string name = exe == null ? "App" : Path.GetFileNameWithoutExtension(exe);
                        res.Add(new Win { H = h, Pid = w.Key, Exe = exe, Private = priv,
                            Key = exe == null ? "pid" + w.Key : KeyOf(exe, priv),
                            Title = b.Length == 0 ? name : b.ToString().Replace('\n', ' ').Replace('\r', ' '),
                            Name = name });
                    }

            var order = wins.Select(o => o.H).ToList();
            return res.OrderBy(w =>
            {
                int i = order.IndexOf(w.H);
                return i < 0 ? int.MaxValue : i;
            }).ToList(); // a button keeps its place, whichever window is in front
        }

        // Brings the buttons up to date without rebuilding the ones that stay.
        void Tasks_()
        {
            wins = Open_();
            if (last != IntPtr.Zero && (Room.IsIconic(last) || !wins.Any(w => w.H == last)))
                last = IntPtr.Zero;
            var need = new HashSet<string>();
            bool lay = false;
            foreach (var p in pins)
                if (!wins.Any(w => w.Key == p.Key))
                {
                    string k = "pin|" + p.Key;
                    need.Add(k);
                    if (buttons.ContainsKey(k))
                        continue;
                    var pin = p;
                    var b = new TaskButton
                    {
                        Named = false,
                        Pin = p,
                        Private = p.Private && p.Name.EndsWith(")"),
                        Picture = Glyph.App(p.Exe, IconSize),
                        Label = p.Name,
                        AccessibleName = "Open " + p.Name,
                        Go = p.Open,
                        Another = p.Open
                    };
                    b.Menu_ = x => PinMenu(x, pin);
                    tips.SetToolTip(b, p.Name);
                    buttons[k] = b;
                    tasks.Controls.Add(b);
                    lay = true;
                }

            foreach (var w in wins)
            {
                string k = "win|" + w.H;
                need.Add(k);
                TaskButton b;
                if (buttons.TryGetValue(k, out b) && b.Win.Key != w.Key)
                {
                    b.Dispose();
                    buttons.Remove(k);
                    b = null;
                }

                if (b == null)
                {
                    b = new TaskButton
                    {
                        Running = true,
                        Private = w.Private && Own,
                        Picture = Glyph.App(w.Exe, IconSize)
                    };
                    var it = b;
                    b.Go = () => Switch_(it.Win);
                    b.Menu_ = x => WinMenu(x, it.Win);
                    buttons[k] = b;
                    tasks.Controls.Add(b);
                    lay = true;
                }

                b.Win = w;
                b.Another = CanAgain(w) ? (Action)(() => Again(w)) : null;
                bool stuck = !w.Mine && IsHungAppWindow(w.H), active = w.H == last;
                string label = (stuck ? "Not responding: " : "") + w.Title;
                if (b.Label != label)
                {
                    b.Label = label;
                    b.AccessibleName = "Switch to " + label;
                    tips.SetToolTip(b, label.Length > 120 ? label.Substring(0, 119) + "\u2026" : label);
                    lay = true;
                    b.Invalidate();
                }

                if (b.Active != active || b.Stuck != stuck)
                {
                    b.Active = active;
                    b.Stuck = stuck;
                    b.Invalidate();
                }
            }

            foreach (var k in buttons.Keys.Where(k => !need.Contains(k)).ToList())
            {
                buttons[k].Dispose();
                buttons.Remove(k);
                lay = true;
            }

            if (lay)
                Lay();
        }

        // Gives up space in steps: names of the tools, then names of the windows, then icons that aren't in use. What
        // doesn't fit goes under "More".
        void Lay()
        {
            if (programs == null || tasks.Width < 1)
                return;
            int gap = Look.Px(4), small = TaskButton.Small, y = Math.Max(0, (tasks.Height - programs.Height) / 2),
                room = tasks.Width - light.Width - Look.Px(10);
            light.Top = y;
            var shownPins = pins.Where(p => buttons.ContainsKey("pin|" + p.Key)).ToList();
            var shownWins = wins.Where(w => buttons.ContainsKey("win|" + w.H)).ToList();
            hiddenPins.Clear();
            hiddenWins.Clear();
            int most = Look.Px(190), tool = programs.Wide(most) + files.Wide(most) + 2 * gap;
            Func<int> icons = () => shownPins.Count * (small + gap);
            Func<int, int> names = cap =>
                shownWins.Sum(w => (cap <= small ? small : buttons["win|" + w.H].Wide(cap)) + gap);
            programs.Named = files.Named = tool + icons() + names(most) <= room;
            if (!programs.Named)
                tool = 2 * (small + gap);
            int cap_ = most;
            while (cap_ > small && tool + icons() + names(cap_) > room)
                cap_ = cap_ - Look.Px(6) < Look.Px(76) ? small : cap_ - Look.Px(6);
            int extra = 0;
            while (shownPins.Count > 0 && tool + icons() + names(cap_) + extra > room)
            {
                extra = small + gap;
                int i = shownPins.FindIndex(p => !Web.Is(p.Exe));
                if (i < 0)
                    i = 0;
                hiddenPins.Add(shownPins[i]);
                shownPins.RemoveAt(i);
            }

            while (shownWins.Count > 0 && tool + icons() + names(cap_) + extra > room)
            {
                extra = small + gap;
                int i = shownWins.FindLastIndex(w => w.H != last);
                if (i < 0)
                    i = 0;
                hiddenWins.Insert(0, shownWins[i]);
                shownWins.RemoveAt(i);
            }

            tasks.SuspendLayout();
            int x = light.Width + Look.Px(10);
            Action<TaskButton, int> put = (b, w) =>
            {
                var r = new Rectangle(x, y, w, programs.Height);
                if (b.Bounds != r)
                {
                    b.Bounds = r;
                    b.Invalidate();
                }

                b.Visible = true;
                x += w + gap;
            };
            put(programs, programs.Named ? programs.Wide(most) : small);
            put(files, files.Named ? files.Wide(most) : small);
            int tab = 0;
            light.TabIndex = tab++;
            programs.TabIndex = tab++;
            files.TabIndex = tab++;
            // An open app takes the place of its own icon, with all its windows next to each other.
            foreach (var key in pins.Select(p => p.Key).Concat(shownWins.Select(w => w.Key)).Distinct())
            {
                foreach (var p in shownPins.Where(p => p.Key == key))
                {
                    buttons["pin|" + key].TabIndex = tab++;
                    put(buttons["pin|" + key], small);
                }

                foreach (var w in shownWins.Where(w => w.Key == key))
                {
                    var b = buttons["win|" + w.H];
                    b.TabIndex = tab++;
                    put(b, cap_ <= small ? small : b.Wide(cap_));
                }
            }

            foreach (var p in hiddenPins)
                buttons["pin|" + p.Key].Visible = false;
            foreach (var w in hiddenWins)
                buttons["win|" + w.H].Visible = false;
            if (extra > 0)
            {
                more.TabIndex = tab;
                put(more, small);
            }
            else
                more.Visible = false;
            tasks.ResumeLayout();
        }

        // ---------- what the buttons do ----------
        // Remembers the window in front, because a click on the bar itself takes the front.
        void Front_()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero || h == Handle)
                return;
            h = GetAncestor(h, 3);
            if (h == Handle || h == last || !wins.Any(w => w.H == h))
                return;
            last = h;
            foreach (var b in buttons.Values.Where(b => b.Win != null))
                if (b.Active != (b.Win.H == h))
                {
                    b.Active = !b.Active;
                    b.Invalidate();
                }
        }

        // All of these only leave a message for the app, so one that has frozen can't freeze the bar.
        void Up_(Win w)
        {
            if (Room.IsIconic(w.H))
                Room.ShowWindowAsync(w.H, 9);
            IntPtr top = GetLastActivePopup(w.H);
            Room.SetForegroundWindow(top != IntPtr.Zero && Native.IsWindowVisible(top) ? top : w.H);
            last = w.H;
        }

        void Switch_(Win w)
        {
            if (!Room.IsIconic(w.H) && w.H == last)
                Room.ShowWindowAsync(w.H, 6);
            else
                Up_(w);
            Tasks_();
        }

        static void Close_(Win w)
        {
            Native.PostMessage(w.H, 0x112, (IntPtr)0xF060, IntPtr.Zero);
        }

        Pin PinOf(Win w)
        {
            return pins.FirstOrDefault(p => p.Key == w.Key);
        }

        bool CanAgain(Win w)
        {
            return !w.Mine && w.Exe != null && !Single_.IsMatch(w.Name)
                && (PinOf(w) != null || launched.Contains(w.Exe));
        }

        void Again(Win w)
        {
            Launch(w.Exe, null, w.Private);
        }

        void End(Win w)
        {
            var same = wins.Where(x => x.Pid == w.Pid).ToList();
            if (!IsHungAppWindow(w.H)
                && !Ask.Show(this, "End " + w.Name + "?",
                "It stops at once" + (same.Count > 1 ? ", with all " + same.Count + " of its windows" : "")
                + ". Anything you haven't saved is lost.", "End task", "Cancel"))
                return;
            // Only ever a program of this desktop, and still the same one.
            try
            {
                if (w.Pid == self || !Room.InJob(IntPtr.Zero).Contains(w.Pid)
                    || !string.Equals(Native.ImagePath(w.Pid), w.Exe, StringComparison.OrdinalIgnoreCase))
                    return;
                using (var p = Process.GetProcessById(w.Pid))
                    p.Kill();
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception x)
            {
                Ask.Tell(this, "Couldn't end " + w.Name, x.Message);
            }
        }

        // ---------- menus ----------
        DarkMenu open_;
        void Show_(DarkMenu m, Control at, Point p)
        {
            if (m.Items.Count == 0)
            {
                m.Dispose();
                return;
            }

            if (m.Items[m.Items.Count - 1] is ToolStripSeparator)
                m.Items.RemoveAt(m.Items.Count - 1);
            if (frame != null)
                frame.Hold = true;
            Activate();
            open_ = m; // the bar has to be in front, or a click elsewhere wouldn't close the menu
            m.Closed += (o, e) =>
            {
                if (open_ == m)
                {
                    open_ = null;
                    if (frame != null)
                        frame.Hold = false;
                }

                BeginInvoke((Action)m.Dispose);
                if (e.CloseReason == ToolStripDropDownCloseReason.Keyboard && last != IntPtr.Zero)
                    Room.SetForegroundWindow(last);
            };
            if (at != null)
                m.Show(at, p, ToolStripDropDownDirection.AboveRight);
            else
                m.Show(p);
        }

        void PinMenu(Control at, Pin p)
        {
            var m = new DarkMenu(Font);
            m.Add("Open " + p.Name, Glyph.App(p.Exe, Look.Px(16)), p.Open);
            var priv = pins.FirstOrDefault(q => q.Private && q != p && q.Exe == p.Exe);
            if (priv != null)
                m.Add("Open a private window", "private", priv.Open);
            Show_(m, at, new Point(0, -Look.Px(6)));
        }

        void WinMenu(Control at, Win w)
        {
            Show_(Menu_(w), at, new Point(0, -Look.Px(6)));
        }

        DarkMenu Menu_(Win w)
        {
            var m = new DarkMenu(Font);
            if (CanAgain(w))
                m.Add(w.Private && Own ? "New private window" : "New window", "new", () => Again(w));
            var priv = w.Private ? null
                : pins.FirstOrDefault(q => q.Private
                && string.Equals(q.Exe, w.Exe, StringComparison.OrdinalIgnoreCase));
            if (priv != null)
                m.Add("New private window", "private", priv.Open);
            m.Line();
            bool down = Room.IsIconic(w.H), size = (Native.GetWindowLong(w.H, -16) & 0x40000) != 0,
                big = (Native.GetWindowLong(w.H, -16) & 0x10000) != 0, fills = frame.Fills(w.H);
            if (down)
                m.Add("Restore", "restore", () =>
                {
                    Up_(w);
                    Tasks_();
                });
            else
            {
                if (big)
                    m.Add(fills ? "Restore down" : "Maximize", fills ? "restore" : "max", () =>
                    {
                        Room.ShowWindowAsync(w.H, 3);
                        Up_(w);
                    });
                m.Add("Minimize", "min", () =>
                {
                    Room.ShowWindowAsync(w.H, 6);
                    if (last == w.H)
                        last = IntPtr.Zero;
                });
            }

            if (size)
            {
                m.Add("Left half", "left", () =>
                {
                    Up_(w);
                    frame.Half(w.H, 1);
                });
                m.Add("Right half", "right", () =>
                {
                    Up_(w);
                    frame.Half(w.H, 2);
                });
            }

            m.Line();
            m.Add("Close window", "close", () => Close_(w));
            var all = wins.Where(x => x.Key == w.Key).ToList();
            if (all.Count > 1)
                m.Add("Close all " + all.Count + " windows", "closeall", () => all.ForEach(Close_));
            if (!w.Mine)
                m.Add("End task", "end", () => End(w));
            return m;
        }

        void AllMenu()
        {
            var m = new DarkMenu(Font);
            if (wins.Any(w => !Room.IsIconic(w.H)))
                m.Add("Minimize all windows", "min", () =>
                {
                    foreach (var w in wins)
                        Room.ShowWindowAsync(w.H, 6);
                    last = IntPtr.Zero;
                });
            if (wins.Any(w => Room.IsIconic(w.H)))
                m.Add("Restore all windows", "restore", () =>
                {
                    foreach (var w in wins.Where(w => Room.IsIconic(w.H)))
                        Room.ShowWindowAsync(w.H, 9);
                });
            if (wins.Count > 0)
                m.Add("Close all windows", "closeall", () => wins.ForEach(Close_));
            m.Line();
            m.Add("Other program\u2026", "apps", Browse);
            m.Add(files.Label, "folder", files.Go);
            m.Line();
            m.Add("Leave", "leave", Leave_);
            Point p;
            if (!Room.GetCursorPos(out p))
                p = Location;
            Show_(m, this, new Point(Math.Max(0, Math.Min(Width, p.X - Left)), 0));
        }

        void MoreApps()
        {
            var m = new DarkMenu(Font);
            foreach (var a in hiddenWins)
            {
                var w = a;
                m.Add(w.Title.Length > 60 ? w.Title.Substring(0, 59) + "\u2026" : w.Title,
                    Glyph.App(w.Exe, Look.Px(16)), () =>
                {
                    Up_(w);
                    Tasks_();
                });
            }

            m.Line();
            foreach (var p in hiddenPins)
                m.Add("Open " + p.Name, Glyph.App(p.Exe, Look.Px(16)), p.Open);
            Show_(m, more, new Point(0, -Look.Px(6)));
        }

        // The window's own menu, as on any title bar.
        void TitleMenu(Point p)
        {
            var m = new DarkMenu(Font);
            bool full = frame.Mode == Frame.As.Full, win = frame.Mode == Frame.As.Window;
            if (win)
                m.Add("Maximize", "max", () => frame.Set(Frame.As.Max));
            else
                m.Add("Restore down", "restore", () => frame.Set(Frame.As.Window));
            if (away != null)
                m.Add("Minimize", "min", Minimize);
            m.Add(full ? "Leave full screen" : "Full screen", "full", () => frame.Title.Full.PerformClick_());
            m.Line();
            m.Add("Left half", "left", () => frame.Snap(1));
            m.Add("Right half", "right", () => frame.Snap(2));
            m.Line();
            m.Add("Leave", "leave", Leave_);
            Show_(m, null, p);
        }

        // ---------- Win + arrow keys ----------
        // Windows keeps these for its own desktop, so they can't be claimed. This only asks whether Win, and then an
        // arrow, is held down right now. No other key is looked at.
        static readonly int[] arrows =
        {
            0x25,
            0x27,
            0x26,
            0x28
        };
        readonly bool[] held = new bool[4];
        Func<int, bool> pressed_ = k => (GetAsyncKeyState(k) & 0x8000) != 0;
        void Arrows()
        {
            bool win = (pressed_(0x5B) || pressed_(0x5C)) && !pressed_(0x11) && !pressed_(0x12);
            for (int i = 0; i < 4; i++)
            {
                bool now = win && pressed_(arrows[i]), hit = now && !held[i];
                held[i] = now;
                if (hit && !leaving && frame.Key(1 << i, pressed_(0x10)))
                    Minimize();
            }
        }
    }
}
