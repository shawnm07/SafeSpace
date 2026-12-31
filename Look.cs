// How SafeSpace looks: one dark palette, one accent color, and the few controls that use them.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SafeSpace
{
    static class Look
    {
        public static readonly Color Bg = Color.FromArgb(10, 15, 22), Panel = Color.FromArgb(16, 24, 34),
            Raised = Color.FromArgb(25, 36, 49), Line = Color.FromArgb(40, 56, 74);
        public static readonly Color Text = Color.FromArgb(230, 238, 245), Dim = Color.FromArgb(143, 161, 180),
            Accent = Color.FromArgb(61, 228, 186), Amber = Color.FromArgb(255, 184, 92),
            Red = Color.FromArgb(255, 107, 107);
        public static readonly float Scale;
        static Look()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
                Scale = g.DpiX / 96f;
        }

        public static int Px(int n)
        {
            return (int)Math.Round(n * Scale);
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string app, string id);
        public static void DarkFrame(Form f)
        {
            f.HandleCreated += delegate
            {
                int on = 1, c = ColorTranslator.ToWin32(Bg);
                DwmSetWindowAttribute(f.Handle, 20, ref on, 4);
                DwmSetWindowAttribute(f.Handle, 35, ref c, 4);
            };
        }

        public static void DarkScroll(Control c)
        {
            c.HandleCreated += delegate
            {
                SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
            };
        }

        public static GraphicsPath Round(RectangleF r, float d)
        {
            var p = new GraphicsPath();
            d = Math.Min(d, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Leaves a window out of screenshots and recordings, even ones made with admin rights. Only possible for
        // SafeSpace's own windows.
        [DllImport("user32.dll")]
        static extern bool SetWindowDisplayAffinity(IntPtr h, uint how);
        public static void NoCapture(Form f)
        {
            if (!SetWindowDisplayAffinity(f.Handle, 0x11))
                SetWindowDisplayAffinity(f.Handle, 1);
        } // older Windows can only show it black

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        // The shield from the app icon, drawn as an outline. The padlock is open when safe mode is off.
        public static void Shield(Graphics g, RectangleF r, Color c, bool locked)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = r.Width, h = r.Height;
            Func<float, float, PointF> at = (x, y) => new PointF(r.X + w * x, r.Y + h * y);
            using (var p = new GraphicsPath())
            {
                p.AddBezier(at(.5f, .04f), at(.62f, .13f), at(.76f, .17f), at(.9f, .18f));
                p.AddBezier(at(.9f, .18f), at(.92f, .56f), at(.8f, .82f), at(.5f, .97f));
                p.AddBezier(at(.5f, .97f), at(.2f, .82f), at(.08f, .56f), at(.1f, .18f));
                p.AddBezier(at(.1f, .18f), at(.24f, .17f), at(.38f, .13f), at(.5f, .04f));
                p.CloseFigure();
                using (var b = new SolidBrush(Color.FromArgb(26, c)))
                    g.FillPath(b, p);
                using (var n = new Pen(c, w * .045f)
                {
                    LineJoin = LineJoin.Round
                }

                )
                    g.DrawPath(n, p);
            }

            var body = new RectangleF(r.X + w * .33f, r.Y + h * .47f, w * .34f, h * .24f);
            using (var p = Round(body, w * .07f))
            using (var b = new SolidBrush(c))
                g.FillPath(b, p);
            float up = locked ? 0 : h * .05f;
            using (var n = new Pen(c, w * .05f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            }

            )
            {
                var arc = new RectangleF(r.X + w * .4f, r.Y + h * .32f - up, w * .2f, h * .2f);
                g.DrawArc(n, arc, 180, 180);
                float mid = arc.Y + arc.Height / 2;
                g.DrawLine(n, arc.X, mid, arc.X, body.Y);
                if (locked)
                    g.DrawLine(n, arc.Right, mid, arc.Right, body.Y);
            }
        }
    }

    class ShieldMark : Control
    {
        public Color Tint = Look.Dim;
        public bool Locked;
        public ShieldMark()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.Graphic;
        }

        public void Set(Color c, bool locked)
        {
            if (Tint == c && Locked == locked)
                return;
            Tint = c;
            Locked = locked;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            Look.Shield(e.Graphics, new RectangleF(1, 1, Width - 2, Height - 2), Tint, Locked);
        }
    }

    // A rounded button. Solid for the main action, outlined for everything else.
    class Pill : Button
    {
        bool solid, over, down;
        public bool Solid
        {
            get
            {
                return solid;
            }

            set
            {
                solid = value;
                Invalidate();
            }
        }

        public Pill(string text, bool solid)
        {
            Text = text;
            this.solid = solid;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Font = new Font("Segoe UI Semibold", 9.75f);
            Padding = new Padding(Look.Px(10), Look.Px(5), Look.Px(10), Look.Px(5));
            Margin = new Padding(0, 0, Look.Px(8), 0);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint, true);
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
            down = true;
            Invalidate();
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            down = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color back = Parent == null ? Look.Bg : Parent.BackColor;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = solid ? Look.Accent : Look.Raised, text = solid ? Look.Bg : Look.Text,
                edge = solid ? Look.Accent : Look.Line;
            if (!Enabled)
            {
                fill = Look.Panel;
                text = Look.Mix(Look.Dim, Look.Bg, .35f);
                edge = Look.Raised;
            }
            else if (down)
                fill = Look.Mix(fill, Color.Black, .2f);
            else if (over)
            {
                fill = Look.Mix(fill, Color.White, solid ? .18f : .08f);
                if (!solid)
                    edge = Look.Accent;
            }

            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            float d = Look.Px(12);
            using (var p = Look.Round(r, d))
            {
                using (var b = new SolidBrush(fill))
                    g.FillPath(b, p);
                using (var n = new Pen(edge, Look.Scale))
                    g.DrawPath(n, p);
            }

            if (Focused && ShowFocusCues)
            {
                float i = Look.Px(3);
                using (var p = Look.Round(new RectangleF(r.X + i, r.Y + i, r.Width - 2 * i, r.Height - 2 * i), d - i))
                using (var n = new Pen(solid ? Look.Bg : Look.Accent, Look.Scale))
                    g.DrawPath(n, p);
            }

            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                | TextFormatFlags.HidePrefix);
        }
    }

    // A checkbox drawn as a small switch.
    class Switch : CheckBox
    {
        public Switch(string text)
        {
            Text = text;
            AutoSize = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint, true);
            Checked = true;
            Margin = new Padding(0, 0, 0, Look.Px(4));
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            Fit();
        }

        void Fit()
        {
            Size = new Size(Look.Px(46) + TextRenderer.MeasureText(Text, Font).Width, Look.Px(26));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = Look.Px(32), h = Look.Px(17), y = (Height - h) / 2f;
            bool on = Checked;
            Color track = on ? Look.Accent : Look.Line;
            if (!Enabled)
                track = Look.Mix(track, Look.Bg, .55f);
            using (var p = Look.Round(new RectangleF(1, y, w, h), h))
            using (var b = new SolidBrush(track))
                g.FillPath(b, p);
            float k = h - Look.Px(5), gap = (h - k) / 2;
            using (var b = new SolidBrush(on ? Look.Bg : Look.Dim))
                g.FillEllipse(b, on ? 1 + w - k - gap : 1 + gap, y + gap, k, k);
            if (Focused && ShowFocusCues)
                using (var p = Look.Round(new RectangleF(0, 1, Width - 2, Height - 3), Look.Px(6)))
                using (var n = new Pen(Look.Dim, Look.Scale))
                    g.DrawPath(n, p);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Look.Px(41), 0, Width - Look.Px(41), Height),
                Enabled ? Look.Text : Look.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        }
    }

    // The list of apps. It stays a normal Windows list underneath, so the keyboard and screen readers keep working. A
    // row without a Tag is a heading.
    class AppList : ListView
    {
        public bool Locked;
        public Func<ListViewItem, Color> StatusColor = delegate
        {
            return Look.Dim;
        };
        readonly Font head = new Font("Segoe UI Semibold", 8.25f);
        public AppList()
        {
            View = View.Details;
            CheckBoxes = true;
            FullRowSelect = true;
            MultiSelect = false;
            HeaderStyle = ColumnHeaderStyle.None;
            OwnerDraw = true;
            DoubleBuffered = true;
            BorderStyle = BorderStyle.None;
            BackColor = Look.Panel;
            ForeColor = Look.Text;
            SmallImageList = new ImageList
            {
                ImageSize = new Size(1, Look.Px(28))
            };
            Columns.Add("App");
            Columns.Add("In safe mode");
            Look.DarkScroll(this);
        }

        protected override void OnItemCheck(ItemCheckEventArgs e)
        {
            if (Items[e.Index].Tag == null || Locked)
                e.NewValue = e.CurrentValue;
            base.OnItemCheck(e);
        }

        // A click anywhere on a row ticks or unticks it. The keyboard still works the usual way.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x201 || m.Msg == 0x203)
            {
                Focus();
                long l = m.LParam.ToInt64();
                var i = GetItemAt((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
                if (i != null && i.Tag != null)
                {
                    i.Selected = i.Focused = true;
                    i.Checked = !i.Checked;
                }

                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            var g = e.Graphics;
            var r = new Rectangle(0, e.Bounds.Y, ClientSize.Width, e.Bounds.Height);
            int pad = Look.Px(12), text = Look.Px(38), split = r.Width * 46 / 100;
            const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPrefix;
            bool heading = e.Item.Tag == null, marked = e.Item.Selected && Focused && !heading;
            using (var b = new SolidBrush(marked ? Look.Raised : BackColor))
                g.FillRectangle(b, r);
            if (heading)
            {
                TextRenderer.DrawText(g, e.Item.Text.ToUpper(), head,
                    new Rectangle(pad, r.Y + Look.Px(5), r.Width - pad, r.Height - Look.Px(5)), Look.Accent,
                    f | TextFormatFlags.NoPadding);
                return;
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Look.Px(15);
            var box = new RectangleF(pad, r.Y + (r.Height - s) / 2, s, s);
            bool can = !Locked && e.Item.ForeColor != Look.Dim;
            if (e.Item.ForeColor != Look.Dim)
                using (var p = Look.Round(box, Look.Px(6)))
                {
                    if (e.Item.Checked)
                    {
                        using (var b = new SolidBrush(can ? Look.Accent : Look.Mix(Look.Accent, Look.Panel, .5f)))
                            g.FillPath(b, p);
                        using (var n = new Pen(Look.Bg, s * .13f)
                        {
                            StartCap = LineCap.Round,
                            EndCap = LineCap.Round,
                            LineJoin = LineJoin.Round
                        }

                        )
                            g.DrawLines(n, new[] { new PointF(box.X + s * .26f, box.Y + s * .52f),
                                new PointF(box.X + s * .44f, box.Y + s * .69f),
                                new PointF(box.X + s * .75f, box.Y + s * .33f) });
                    }
                    else
                        using (var n = new Pen(can ? Look.Dim : Look.Line, Look.Scale * 1.2f))
                            g.DrawPath(n, p);
                }

            TextRenderer.DrawText(g, e.Item.Text, Font, new Rectangle(text, r.Y, split - text, r.Height),
                e.Item.ForeColor, f);
            TextRenderer.DrawText(g, e.Item.SubItems.Count > 1 ? e.Item.SubItems[1].Text : "", Font,
                new Rectangle(split + pad, r.Y, r.Width - split - 2 * pad, r.Height), StatusColor(e.Item), f);
        }
    }

    // Message box in the same style. Returns true for the main button.
    class Ask : Form
    {
        Ask(string title, string text, string[] choices)
        {
            Text = title;
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Look.Bg;
            ForeColor = Look.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Look.DarkFrame(this);
            var t = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Padding = new Padding(Look.Px(22), Look.Px(18), Look.Px(22), Look.Px(18))
            };
            t.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI Semibold", 13f),
                MaximumSize = new Size(Look.Px(420), 0), Margin = new Padding(0, 0, 0, Look.Px(8)) });
            t.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = Look.Mix(Look.Dim, Look.Text, .5f),
                MaximumSize = new Size(Look.Px(420), 0), MinimumSize = new Size(Look.Px(320), 0),
                Margin = new Padding(0, 0, 0, Look.Px(18)), UseMnemonic = false });
            var row = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0),
                WrapContents = false
            };
            string yes = choices[0], no = choices.Length > 1 ? choices[choices.Length - 1] : null;
            var y = new Pill(yes, true)
            {
                DialogResult = DialogResult.OK
            };
            row.Controls.Add(y);
            AcceptButton = y;
            CancelButton = y;
            if (choices.Length > 2)
                row.Controls.Add(new Pill(choices[1], false) { DialogResult = DialogResult.Yes });
            if (no != null)
            {
                var n = new Pill(no, false)
                {
                    DialogResult = DialogResult.Cancel,
                    Margin = new Padding(0)
                };
                row.Controls.Add(n);
                CancelButton = n;
                Shown += delegate
                {
                    n.Focus();
                };
            }
            else
                y.Margin = new Padding(0);
            t.Controls.Add(row);
            Controls.Add(t);
        }

        public static bool Show(IWin32Window owner, string title, string text, string yes, string no)
        {
            return (no == null ? Pick(owner, title, text, yes) : Pick(owner, title, text, yes, no)) == 0;
        }

        // Up to three choices, the last one being the way out. Returns which one it was.
        public static int Pick(IWin32Window owner, string title, string text, params string[] choices)
        {
            using (var f = new Ask(title, text, choices))
            {
                f.TopMost = owner == null || (owner is Form && ((Form)owner).TopMost);
                f.StartPosition = owner == null
                    || owner is Bar ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
                if (owner is Bar)
                    Frame.Center(f);
                var r = f.ShowDialog(owner);
                return r == DialogResult.OK ? 0 : r == DialogResult.Yes ? 1 : choices.Length - 1;
            }
        }

        public static void Tell(IWin32Window owner, string title, string text)
        {
            Show(owner, title, text, "OK", null);
        }
    }

    // An invisible sheet over the whole private desktop. Windows shows it as solid black in every screenshot or
    // recording of the screen, so
    // nothing underneath is captured, whichever program or trust level asks. Windows' newer recording feature can
    // otherwise see across desktops.
    // Clicks and keys go straight through it.
    class Shade : Form
    {
        public const string Title = "SafeSpace shade";
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        [DllImport("user32.dll")]
        static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")]
        static extern bool SetWindowDisplayAffinity(IntPtr h, uint how);
        [DllImport("user32.dll")]
        static extern bool GetWindowDisplayAffinity(IntPtr h, out uint how);
        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr h, uint which);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string kind, string title);
        public Shade()
        {
            Text = Title;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Color.Black;
            Bounds = SystemInformation.VirtualScreen;
            timer.Interval = 40;
            timer.Tick += delegate
            {
                Cover();
            };
        }

        protected override bool ShowWithoutActivation
        {
            get
            {
                return true;
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x080800A0;
                return p;
            }
        } // see-through, click-through, never takes focus, not listed as a window

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetLayeredWindowAttributes(Handle, 0, 1, 2);
            SetWindowDisplayAffinity(Handle, 1);
        } // 1 of 255: Windows skips a sheet that is fully clear

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Cover();
            timer.Start();
        }

        // Stays above menus and new windows, and follows a change of screen size.
        void Cover()
        {
            if (Bounds != SystemInformation.VirtualScreen)
                Bounds = SystemInformation.VirtualScreen;
            for (IntPtr h = GetWindow(Handle, 3); h != IntPtr.Zero; h = GetWindow(h, 3))
                if (IsWindowVisible(h))
                {
                    Room.SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x213);
                    return;
                }
        }

        // Is it in place on this desktop?
        public static bool Up()
        {
            uint how;
            IntPtr h = FindWindow(null, Title);
            return h != IntPtr.Zero && IsWindowVisible(h) && GetWindowDisplayAffinity(h, out how) && how == 1;
        }
    }
}
