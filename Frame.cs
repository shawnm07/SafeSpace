// The private desktop's own window. It can be moved, resized, maximized, put on another monitor or made full screen,
// with its apps inside it.
// It never leaves the private desktop: a window on the normal desktop could be photographed, and what is typed into it
// recorded, by any
// program there. Around it is a still, dimmed picture of the normal desktop, and a click on that goes back to the real
// one.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace SafeSpace
{
    // The monitors as they are right now, main one first.
    static class Mon
    {
        [StructLayout(LayoutKind.Sequential)]
        struct INFO
        {
            public int size;
            public Room.RECT all, work;
            public uint flags;
        }

        delegate bool Each(IntPtr m, IntPtr dc, IntPtr r, IntPtr l);
        [DllImport("user32.dll")]
        static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, Each f, IntPtr l);
        [DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr m, ref INFO i);
        [DllImport("user32.dll")]
        static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
        // Real pixels on every monitor, also when they're scaled differently. Older versions of Windows don't have this
        // and don't need it.
        public static void TruePixels()
        {
            try
            {
                SetThreadDpiAwarenessContext((IntPtr)(-4));
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        public static Func<List<Rectangle>> All = Real;
        static List<Rectangle> Real()
        {
            var r = new List<Rectangle>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr m, IntPtr dc, IntPtr x, IntPtr l)
            {
                var i = new INFO();
                i.size = Marshal.SizeOf(typeof(INFO));
                if (GetMonitorInfo(m, ref i))
                    r.Insert((i.flags & 1) != 0 ? 0 : r.Count, Rectangle.FromLTRB(i.all.l, i.all.t, i.all.r, i.all.b));
                return true;
            }, IntPtr.Zero);
            if (r.Count == 0)
                r.Add(Screen.PrimaryScreen.Bounds);
            return r;
        }

        public static Rectangle At(Point p)
        {
            return All().OrderBy(r =>
            {
                long x = Math.Max(0, Math.Max(r.Left - p.X, p.X - r.Right + 1)),
                    y = Math.Max(0, Math.Max(r.Top - p.Y, p.Y - r.Bottom + 1));
                return x * x + y * y;
            }).First();
        }

        public static Point Middle(Rectangle r)
        {
            return new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        }
    }

    // A small still picture of the normal desktop, taken just before the private one appears. It is only kept in memory
    // and never saved.
    class Still : IDisposable
    {
        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")]
        static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")]
        static extern bool StretchBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, int sw,
            int sh, uint how);
        const int Head = 16, Most = 2000000;
        readonly MemoryMappedFile map;
        readonly MemoryMappedViewAccessor view;
        int turn;
        static string Name(string id)
        {
            return "Local\\SafeSpace.Still." + id;
        }

        public Still(string id, string user)
        {
            var rule = new MemoryMappedFileSecurity();
            rule.AddAccessRule(new System.Security.AccessControl.AccessRule<MemoryMappedFileRights>(
                new SecurityIdentifier(user), MemoryMappedFileRights.Read,
                System.Security.AccessControl.AccessControlType.Allow));
            map = MemoryMappedFile.CreateNew(Name(id), Head + Most * 4, MemoryMappedFileAccess.ReadWrite,
                MemoryMappedFileOptions.None, rule, System.IO.HandleInheritability.None);
            view = map.CreateViewAccessor();
        }

        public Still(string id)
        {
            map = MemoryMappedFile.OpenExisting(Name(id), MemoryMappedFileRights.Read);
            view = map.CreateViewAccessor(0, Head + Most * 4, MemoryMappedFileAccess.Read);
        }

        public void Take()
        {
            var s = SystemInformation.VirtualScreen;
            int by = 4;
            while ((long)(s.Width / by) * (s.Height / by) > Most)
                by++;
            int w = s.Width / by, h = s.Height / by;
            using (var b = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    IntPtr to = g.GetHdc(), from = GetDC(IntPtr.Zero);
                    try
                    {
                        SetStretchBltMode(to, 4);
                        StretchBlt(to, 0, 0, w, h, from, s.X, s.Y, s.Width, s.Height, 0xCC0020);
                    }
                    finally
                    {
                        ReleaseDC(IntPtr.Zero, from);
                        g.ReleaseHdc(to);
                    }
                }

                var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    var x = new byte[w * h * 4];
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(d.Scan0 + y * d.Stride, x, y * w * 4, w * 4);
                    view.Write(0, 0);
                    view.Write(4, w);
                    view.Write(8, h);
                    view.WriteArray(Head, x, 0, x.Length);
                    view.Write(0, ++turn);
                }
                finally
                {
                    b.UnlockBits(d);
                }
            }
        }

        public int Turn
        {
            get
            {
                return view.ReadInt32(0);
            }
        }

        public Bitmap Read()
        {
            int w = view.ReadInt32(4), h = view.ReadInt32(8);
            if (w < 1 || h < 1 || (long)w * h > Most)
                return null;
            var x = new byte[w * h * 4];
            view.ReadArray(Head, x, 0, x.Length);
            var b = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < h; y++)
                Marshal.Copy(x, y * w * 4, d.Scan0 + y * d.Stride, w * 4);
            b.UnlockBits(d);
            return b;
        }

        public void Dispose()
        {
            view.Dispose();
            map.Dispose();
        }
    }

    // A window that never takes the keyboard away from an app and isn't listed as one.
    class Quiet : Form
    {
        [StructLayout(LayoutKind.Sequential)]
        protected struct WINDOWPOS
        {
            public IntPtr h, after;
            public int x, y, w, c;
            public uint flags;
        }

        [DllImport("user32.dll")]
        protected static extern IntPtr GetWindow(IntPtr h, uint which);
        public Quiet()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Look.Bg;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint, true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Look.NoCapture(this);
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
                p.ExStyle |= 0x08000080;
                return p;
            }
        }

        // Null: leave the order alone. Otherwise the window this one goes right behind.
        protected virtual IntPtr? Behind()
        {
            return null;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21)
            {
                m.Result = (IntPtr)3;
                return;
            } // a click works without activating it

            if (m.Msg == 0x46)
            {
                var p = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
                var b = Behind();
                if (b != null)
                {
                    if (b == IntPtr.Zero)
                        p.flags |= 4u;
                    else
                    {
                        p.after = b.Value;
                        p.flags &= ~4u;
                    }

                    Marshal.StructureToPtr(p, m.LParam, false);
                }
            }

            base.WndProc(ref m);
        }
    }

    // Behind everything else, on every monitor.
    class Backdrop : Quiet
    {
        Bitmap still;
        readonly Font small = new Font("Segoe UI", 10f);
        readonly bool click;
        public Backdrop(bool click)
        {
            this.click = click;
            Bounds = SystemInformation.VirtualScreen;
        }

        protected override IntPtr? Behind()
        {
            return (IntPtr)1;
        }

        public void Set(Bitmap b)
        {
            var old = still;
            still = null;
            if (b != null)
                using (b)
                {
                    still = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(still))
                    using (var veil = new SolidBrush(Color.FromArgb(150, Look.Bg)))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(b, new Rectangle(Point.Empty, Size));
                        g.FillRectangle(veil, ClientRectangle);
                    }
                }

            if (old != null)
                old.Dispose();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (still == null)
            {
                g.Clear(Look.Bg);
                return;
            }

            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(still, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            if (click)
                foreach (var m in Mon.All())
                    TextRenderer.DrawText(g, "Paused picture of your normal desktop. Click it to go there.", small,
                        new Rectangle(m.X - Left, m.Y - Top + Look.Px(10), m.Width, Look.Px(26)), Look.Text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
        }
    }

    // The window's background and its edges, which can be dragged.
    class Field : Quiet
    {
        readonly Font title = new Font("Segoe UI Semibold", 22f), sub = new Font("Segoe UI", 11f);
        readonly bool keys;
        readonly IntPtr back;
        public Func<Point, int> Part = p => 0;
        public Action<int> Grab = p =>
        {
        };
        public Field(IntPtr back, bool keys)
        {
            this.back = back;
            this.keys = keys;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override IntPtr? Behind()
        {
            IntPtr p = GetWindow(back, 3);
            return p == Handle ? IntPtr.Zero : p;
        } // just in front of the picture

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.None)
                Cursor = Shape(Part(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int p = Part(e.Location);
            if (e.Button == MouseButtons.Left && p != 0)
                Grab(p);
            base.OnMouseDown(e);
        }

        static Cursor Shape(int p)
        {
            return p == 5 || p == 10 ? Cursors.SizeNWSE : p == 6
                || p == 9 ? Cursors.SizeNESW : (p & 3) != 0 ? Cursors.SizeWE : p != 0 ? Cursors.SizeNS
                : Cursors.Default;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Look.Bg);
            int step = Look.Px(48);
            using (var n = new Pen(Look.Mix(Look.Bg, Look.Line, .28f)))
            {
                for (int x = 0; x < Width; x += step)
                    g.DrawLine(n, x, 0, x, Height);
                for (int y = 0; y < Height; y += step)
                    g.DrawLine(n, 0, y, Width, y);
            }

            using (var n = new Pen(Look.Mix(Look.Bg, Look.Accent, .7f), Math.Max(1, Look.Px(1))))
                g.DrawRectangle(n, 0, 0, Width - 1, Height - 1);
            int d = Look.Px(120), top = Math.Max(Look.Px(44), Height / 2 - Look.Px(150));
            Look.Shield(g, new RectangleF((Width - d) / 2, top, d, d), Look.Accent, true);
            var f = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak;
            TextRenderer.DrawText(g, "Private desktop", title,
                new Rectangle(0, top + d + Look.Px(18), Width, Look.Px(50)), Look.Text, f);
            TextRenderer.DrawText(g,
                "Choose Leave when you're done." + (keys ? " " + Rescue.Keys + " always brings you back." : ""), sub,
                new Rectangle(Look.Px(16), top + d + Look.Px(66), Width - Look.Px(32), Look.Px(120)), Look.Dim, f);
        }
    }

    class TitleBar : Quiet
    {
        public readonly Cap Min = new Cap(0, "Minimize: back to the normal desktop, everything stays open"),
            Full = new Cap(4, "Full screen"), Max = new Cap(1, "Maximize"),
            Close_ = new Cap(3, "Close: leave the private desktop");
        readonly Font font = new Font("Segoe UI", 9f);
        public Action Grab = () =>
        {
        }, Double = () =>
        {
        };
        public Action<Point> RightClick = p =>
        {
        };
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
                RightClick(PointToScreen(e.Location));
        }

        public TitleBar()
        {
            TopMost = true;
            BackColor = Look.Panel;
            Text = "Private desktop controls";
            SetStyle(ControlStyles.ResizeRedraw, true);
            foreach (var c in new[]
            {
                Min,
                Full,
                Max,
                Close_
            }

            )
                Controls.Add(c);
        }

        public void Say(bool window, bool full)
        {
            Max.Set(window ? 1 : 2, window ? "Maximize" : "Restore down");
            Full.Set(full ? 5 : 4, full ? "Leave full screen" : "Full screen");
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int x = Width, w = Look.Px(46);
            foreach (var c in new[]
            {
                Close_,
                Max,
                Full,
                Min
            }

            )
            {
                if (c == null)
                    return;
                x -= w;
                c.Bounds = new Rectangle(x, 0, w, Math.Max(1, Height - Look.Px(1)));
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                if (e.Clicks == 2)
                    Double();
                else
                    Grab();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Look.Panel);
            Look.Shield(e.Graphics, new RectangleF(Look.Px(11), Look.Px(6), Look.Px(18), Look.Px(20)),
                Look.Accent, true);
            TextRenderer.DrawText(e.Graphics, "Private desktop", font,
                new Rectangle(Look.Px(38), 0, Math.Max(1, Width - Look.Px(38 + 4 * 46)), Height), Look.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            using (var n = new Pen(Look.Line, Look.Scale))
                e.Graphics.DrawLine(n, 0, Height - 1, Width, Height - 1);
        }
    }

    class Cap : Button // 0 minimize, 1 maximize, 2 restore down, 3 close, 4 full screen, 5 leave full screen
    {
        int kind;
        bool over;
        public Cap(int kind, string say)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Set(kind, say);
        }

        public void PerformClick_()
        {
            if (Enabled)
                OnClick(EventArgs.Empty);
        } // the usual one does nothing for a button that can't have the focus

        public void Set(int k, string say)
        {
            kind = k;
            AccessibleName = say;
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

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(over ? (kind == 3 ? Color.FromArgb(196, 43, 28) : Look.Raised) : Look.Panel);
            float r = Look.Px(5), x = Width / 2f, y = Height / 2f;
            using (var n = new Pen(Enabled ? Look.Text : Look.Dim, Look.Scale))
            {
                if (kind == 0)
                    g.DrawLine(n, x - r, y, x + r, y);
                else if (kind == 1)
                    g.DrawRectangle(n, x - r, y - r, 2 * r, 2 * r);
                else if (kind == 2)
                {
                    float d = Look.Px(2);
                    g.DrawRectangle(n, x - r, y - r + d, 2 * r - d, 2 * r - d);
                    g.DrawLines(n, new[] { new PointF(x - r + d, y - r + d), new PointF(x - r + d, y - r),
                        new PointF(x + r, y - r), new PointF(x + r, y + r - d), new PointF(x + r - d, y + r - d) });
                }
                else if (kind == 3)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawLine(n, x - r, y - r, x + r, y + r);
                    g.DrawLine(n, x - r, y + r, x + r, y - r);
                }
                else
                {
                    float a = kind == 4 ? r : r * .35f, b = kind == 4 ? r * .35f : r;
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
                            g.DrawLines(n, new[] { new PointF(x + i * b, y + j * a), new PointF(x + i * a, y + j * a),
                                new PointF(x + i * a, y + j * b) });
                } // four corners
            }
        }
    }

    // Places the parts and keeps the apps inside.
    class Frame
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PLACE
        {
            public int size, flags, show;
            public Point min, max;
            public Room.RECT normal;
        }

        [DllImport("user32.dll")]
        static extern bool GetWindowPlacement(IntPtr h, ref PLACE p);
        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")]
        static extern IntPtr BeginDeferWindowPos(int n);
        [DllImport("user32.dll")]
        static extern IntPtr DeferWindowPos(IntPtr d, IntPtr h, IntPtr after, int x, int y, int w, int c, uint f);
        [DllImport("user32.dll")]
        static extern bool EndDeferWindowPos(IntPtr d);
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr h, int what, out Room.RECT r, int size);
        [DllImport("dwmapi.dll")]
        static extern int DwmFlush();
        const int Off = -32000;
        static readonly int Edge = Look.Px(6), Corner = Look.Px(18), TitleH = Look.Px(34);
        public static Rectangle Home; // where the apps are, so messages open in the middle of it
        public enum As
        {
            Window,
            Max,
            Full
        }

        public As Mode { get; private set; }
        public Rectangle Box { get; private set; }
        public bool TitleUp { get; private set; }
        public bool BarUp { get; private set; }

        public bool Busy
        {
            get
            {
                return grab;
            }
        }

        public readonly Backdrop Back;
        public readonly Field Field;
        public readonly TitleBar Title;
        readonly Form bar;
        readonly int barH;
        readonly Func<IEnumerable<IntPtr>> apps;
        public Action Wide = () =>
        {
        };
        Rectangle normal;
        List<Rectangle> screens;
        As before = As.Max;
        public Frame(Form bar, Func<IEnumerable<IntPtr>> apps, bool keys, bool canHide)
        {
            this.bar = bar;
            barH = bar.Height;
            this.apps = apps;
            Back = new Backdrop(canHide);
            Back.Show();
            Field = new Field(Back.Handle, keys);
            Title = new TitleBar();
            screens = Mon.All();
            var m = screens[0];
            Mode = As.Max;
            Box = m;
            normal = Middle(m, m.Width * 4 / 5, m.Height * 4 / 5);
            Field.Part = PartAt;
            Field.Grab = p =>
            {
                Field.Capture = true;
                Grab(p, Control.MousePosition);
            };
            Title.Grab = () =>
            {
                Title.Capture = true;
                Grab(0, Control.MousePosition);
            };
            Title.Double = () =>
            {
                Drop(Control.MousePosition, false);
                Toggle();
            };
            foreach (var f in new Control[]
            {
                Field,
                Title
            }

            )
            {
                f.MouseMove += delegate
                {
                    Drag(Control.MousePosition);
                };
                f.MouseUp += delegate
                {
                    Drop(Control.MousePosition, true);
                };
                f.MouseCaptureChanged += delegate
                {
                    if (grab && Control.MouseButtons == MouseButtons.None)
                        Drop(Control.MousePosition, false);
                };
            }

            Title.Full.Click += delegate
            {
                Set(Mode == As.Full ? before : As.Full);
            };
            Title.Max.Click += delegate
            {
                Toggle();
            };
            Title.Say(false, false);
            Title.Bounds = new Rectangle(m.X, m.Y, m.Width, TitleH);
            Field.Bounds = m;
            Field.Show();
            Title.Show();
            Place();
        }

        static Rectangle Middle(Rectangle m, int w, int h)
        {
            return new Rectangle(m.X + (m.Width - w) / 2, m.Y + (m.Height - h) / 2, w, h);
        }

        int MinW
        {
            get
            {
                return Math.Min(Look.Px(720), Mon.At(Mon.Middle(Box)).Width);
            }
        }

        int MinH
        {
            get
            {
                return Math.Min(Look.Px(420), Mon.At(Mon.Middle(Box)).Height);
            }
        }

        Rectangle Inner
        {
            get
            {
                return Mode == As.Window ? Rectangle.Inflate(Box, -Edge, -Edge) : Box;
            }
        }

        public Rectangle Area
        {
            get
            {
                var i = Inner;
                return Mode == As.Full ? i : new Rectangle(i.X, i.Y + TitleH, i.Width, i.Height - TitleH - barH);
            }
        }

        void Place()
        {
            Home = Area;
            var i = Inner;
            bool full = Mode == As.Full, wide = bar.Width != i.Width;
            IntPtr d = BeginDeferWindowPos(3);
            const uint f = 0x14;
            d = DeferWindowPos(d, Field.Handle, IntPtr.Zero, Box.X, Box.Y, Box.Width, Box.Height, f);
            d = DeferWindowPos(d, Title.Handle, IntPtr.Zero, i.X, full && !TitleUp ? Off : i.Y, i.Width, TitleH, f);
            d = DeferWindowPos(d, bar.Handle, IntPtr.Zero, i.X, full && !BarUp ? Off : i.Bottom - barH,
                i.Width, barH, f);
            if (d != IntPtr.Zero)
                EndDeferWindowPos(d);
            if (wide && !grab)
                Wide();
        }

        public void Toggle()
        {
            Set(Mode == As.Window ? As.Max : As.Window);
        }

        public void Set(As mode)
        {
            Set(mode, mode == As.Window ? normal : Mon.At(Mon.Middle(Box)));
        }

        public void Set(As mode, Rectangle box)
        {
            if (mode == As.Full && Mode != As.Full)
                before = Mode;
            if (Mode == As.Window && mode != As.Window && spot == 0)
                normal = Box;
            if (mode == As.Window && !Mon.All().Any(m => m.Contains(Mon.Middle(box))))
                box = Middle(Mon.All()[0], Math.Min(box.Width, Mon.All()[0].Width),
                    Math.Min(box.Height, Mon.All()[0].Height));
            Mode = mode;
            Box = box;
            spot = 0;
            TitleUp = BarUp = false;
            top = low = 0;
            Title.Say(mode == As.Window, mode == As.Full);
            Place();
            Arrange();
        }

        // ---------- moving and resizing ----------
        bool grab;
        int part, lately;
        Point from;
        Rectangle start;
        Dictionary<IntPtr, Point> along = new Dictionary<IntPtr, Point>();
        int PartAt(Point p)
        {
            if (Mode != As.Window)
                return 0;
            int c = Corner;
            bool l = p.X < Edge, r = p.X >= Box.Width - Edge, t = p.Y < Edge, b = p.Y >= Box.Height - Edge;
            if (!(l || r || t || b))
                return 0;
            return (l || ((t || b) && p.X < c) ? 1 : r || ((t || b) && p.X >= Box.Width - c) ? 2 : 0)
                | (t || ((l || r) && p.Y < c) ? 4 : b || ((l || r) && p.Y >= Box.Height - c) ? 8 : 0);
        } // left 1, right 2, top 4, bottom 8

        public void Grab(int p, Point m)
        {
            if (p != 0 && Mode != As.Window)
                return;
            grab = true;
            part = p;
            from = m;
            start = Box;
            Along();
        }

        void Along()
        {
            along.Clear();
            foreach (var h in apps().Where(h => !Room.IsIconic(h)))
            {
                var r = Now(h);
                if (Box.Contains(Mon.Middle(r)))
                    along[h] = new Point(r.X - Box.X, r.Y - Box.Y);
            }
        }

        public void Drag(Point m)
        {
            if (!grab)
                return;
            int dx = m.X - from.X, dy = m.Y - from.Y;
            if (part == 0)
            {
                // dragging a maximized or snapped window takes it back to its own size, under the mouse
                if (Mode != As.Window || spot != 0)
                {
                    if (Math.Abs(dx) < Look.Px(8) && Math.Abs(dy) < Look.Px(8))
                        return;
                    double k = (from.X - Box.X) / (double)Box.Width;
                    int y = from.Y - Box.Y;
                    var n = normal;
                    Set(As.Window, new Rectangle(m.X - (int)(n.Width * k), m.Y - y - Edge, n.Width, n.Height));
                    start = Box;
                    from = m;
                    Along();
                    return;
                }

                if (dx == 0 && dy == 0)
                    return;
                Box = new Rectangle(start.X + dx, start.Y + dy, start.Width, start.Height);
                Place();
                foreach (var a in along)
                    Room.SetWindowPos(a.Key, IntPtr.Zero, Box.X + a.Value.X, Box.Y + a.Value.Y, 0, 0, 0x4015);
                return;
            }

            int l = start.Left, t = start.Top, r = start.Right, b = start.Bottom;
            if ((part & 1) != 0)
                l = Math.Min(l + dx, r - MinW);
            if ((part & 2) != 0)
                r = Math.Max(r + dx, l + MinW);
            if ((part & 4) != 0)
                t = Math.Min(t + dy, b - MinH);
            if ((part & 8) != 0)
                b = Math.Max(b + dy, t + MinH);
            Box = Rectangle.FromLTRB(l, t, r, b);
            Place();
            if (Environment.TickCount - lately > 60)
            {
                lately = Environment.TickCount;
                Arrange(true);
            }
        }

        public void Drop(Point m, bool snap)
        {
            if (!grab)
                return;
            grab = false;
            if (part != 0 && Box != start)
                spot = 0;
            Title.Capture = Field.Capture = false;
            foreach (var a in along)
                asked.Remove(a.Key);
            // the top edge maximizes, the side edges take half the monitor, and its corners a quarter
            if (part == 0 && Mode == As.Window && Box != start && snap)
            {
                var s = Mon.At(m);
                if (m.Y <= s.Top + 1)
                {
                    Box = start;
                    Set(As.Max, s);
                    return;
                }

                bool l = m.X <= s.Left + 1, r = m.X >= s.Right - 2;
                if (l || r)
                {
                    Box = start;
                    int c = s.Height / 6;
                    To(s, (l ? 1 : 2) | (m.Y < s.Top + c ? 4 : m.Y >= s.Bottom - c ? 8 : 0));
                }
            }

            Place();
            Wide();
            Arrange();
        }

        // ---------- snapping ----------
        // where it is snapped: left 1, right 2, and with a quarter also top 4, bottom 8. 16 is stretched from top to
        // bottom
        int spot;
        static Rectangle Spot(Rectangle s, int p)
        {
            int w = Math.Max(s.Width / 2, Math.Min(Look.Px(720), s.Width)),
                h = (p & 12) == 0 ? s.Height : Math.Max(s.Height / 2, Math.Min(Look.Px(420), s.Height));
            return new Rectangle((p & 2) != 0 ? s.Right - w : s.X, (p & 8) != 0 ? s.Bottom - h : s.Y, w, h);
        }

        void To(Rectangle s, int p)
        {
            var own = Mode == As.Window && spot == 0 ? Box : normal;
            Set(As.Window, Spot(s, p));
            normal = own;
            spot = p;
        }

        public void Snap(int p)
        {
            To(Mon.At(Mon.Middle(Box)), p);
        }

        static Rectangle Other(Rectangle s, bool right)
        {
            var all = Mon.All().OrderBy(m => m.X).ThenBy(m => m.Y).ToList();
            int i = all.IndexOf(s);
            return i < 0 ? s : all[(i + (right ? 1 : all.Count - 1)) % all.Count];
        }

        static Rectangle Carry(Rectangle r, Rectangle s, Rectangle n)
        {
            int w = Math.Min(r.Width, n.Width), h = Math.Min(r.Height, n.Height);
            return Inside(new Rectangle(n.X + (r.X - s.X), n.Y + (r.Y - s.Y), w, h), n, false);
        }

        // Win with an arrow, as Windows does it: 1 left, 2 right, 4 up, 8 down. Returns true when the window should be
        // minimized.
        public bool Key(int k, bool shift)
        {
            if (grab)
                return false;
            var s = Mon.At(Mon.Middle(Box));
            bool win = Mode == As.Window, side = win && (spot & 3) != 0;
            int half = spot & 3, quarter = spot & 12;
            if (shift && k < 4)
            {
                var n = Other(s, k == 2);
                if (n == s)
                    return false;
                var own = Carry(win && spot == 0 ? Box : normal, s, n);
                if (!win)
                {
                    Set(Mode, n);
                    normal = own;
                }
                else if (spot != 0 && spot != 16)
                {
                    To(n, spot);
                    normal = own;
                }
                else
                    Set(As.Window, own);
                return false;
            }

            if (shift)
            {
                if (win && k == 4)
                {
                    var own = spot == 0 ? Box : normal;
                    Set(As.Window, new Rectangle(Box.X, s.Y, Box.Width, s.Height));
                    normal = own;
                    spot = 16;
                }
                else if (spot == 16)
                    Set(As.Window);
                return false;
            }

            if (k == 4)
            {
                if (side && quarter == 8)
                    To(s, half);
                else if (side && quarter == 0)
                    To(s, half | 4);
                else if (Mode != As.Full)
                    Set(As.Max, s);
                return false;
            }

            if (k == 8)
            {
                if (Mode == As.Full)
                    Set(before == As.Full ? As.Max : before);
                else if (!win || spot == 16)
                    Set(As.Window);
                else if (side && quarter == 4)
                    To(s, half);
                else if (side && quarter == 0)
                    To(s, half | 8);
                else
                    return true;
                return false;
            }

            if (!side)
                To(s, k);
            else if (half == k)
                To(Other(s, k == 2), quarter | (3 - k));
            else if (quarter != 0)
                To(s, quarter | k);
            else
                Set(As.Window);
            return false;
        }

        // ---------- full screen ----------
        public bool Hold; // a menu is open, so the bars stay
        int top, low, topSince, lowSince;
        // Called often with where the mouse is. It only looks at the position on this desktop: nothing is hooked or
        // recorded.
        public void Follow(Point m, bool pressed, int now)
        {
            if (Mode != As.Full || grab || Hold)
                return;
            bool across = m.X >= Box.Left && m.X < Box.Right;
            Edge_(across && m.Y <= Box.Top + 1 && m.Y >= Box.Top - 1, across && m.Y >= Box.Top - 1
                && m.Y < Box.Top + TitleH + Look.Px(14), pressed, now, TitleUp, ref top, ref topSince, on =>
            {
                TitleUp = on;
                Slide(Title, on, Box.Top, Box.Top - TitleH, !Mon.All().Any(s => s != Box && s.Bottom == Box.Top));
            });
            Edge_(across && m.Y >= Box.Bottom - 2 && m.Y <= Box.Bottom, across && m.Y >= Box.Bottom - barH - Look.Px(14)
                && m.Y <= Box.Bottom, pressed, now, BarUp, ref low, ref lowSince, on =>
            {
                BarUp = on;
                Slide(bar, on, Box.Bottom - barH, Box.Bottom, !Mon.All().Any(s => s != Box && s.Top == Box.Bottom));
            });
        }

        // Opens after a short rest at the edge, so a quick pass or a drag doesn't. Closes a moment after the mouse has
        // gone.
        static void Edge_(bool at, bool near, bool pressed, int now, bool up, ref int state, ref int since,
            Action<bool> show)
        {
            int s = !up ? (at && !pressed ? 1 : 0) : (near || pressed ? 0 : 1);
            if (s != state)
            {
                state = s;
                since = now;
            }

            if (state == 0)
                return;
            if (now - since >= (up ? 400 : 120))
            {
                state = 0;
                show(!up);
            }
        }

        // In step with the screen, so it glides instead of jumping. With another monitor on that side it just appears,
        // or it would cross that one.
        void Slide(Form f, bool on, int inside, int outside, bool room)
        {
            if (room)
            {
                if (on)
                {
                    f.Top = outside;
                    Room.SetWindowPos(f.Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x13);
                    f.Update();
                }

                var w = Stopwatch.StartNew();
                double t;
                while ((t = w.ElapsedMilliseconds / 130.0) < 1)
                {
                    double k = 1 - Math.Pow(1 - t, 3);
                    f.Top = (int)Math.Round(on ? outside + (inside - outside) * k : inside + (outside - inside) * k);
                    if (DwmFlush() != 0)
                        System.Threading.Thread.Sleep(5);
                }
            }

            Place();
            if (on)
                Room.SetWindowPos(f.Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x13);
        }

        // ---------- the apps ----------
        class Fit
        {
            public Rectangle Was, For, Got;
            public int Tries, At, Side;
            public bool Waiting = true, Settled;
        }

        class Held
        {
            public Rectangle Seen, For;
            public int Tries;
        }

        readonly HashSet<IntPtr> stowed = new HashSet<IntPtr>();
        readonly Dictionary<IntPtr, Fit> fits = new Dictionary<IntPtr, Fit>();
        readonly Dictionary<IntPtr, Held> held = new Dictionary<IntPtr, Held>();
        readonly Dictionary<IntPtr, KeyValuePair<Rectangle, int>> asked = new Dictionary<IntPtr,
            KeyValuePair<Rectangle, int>>();
        static Rectangle Rect(Room.RECT r)
        {
            return Rectangle.FromLTRB(r.l, r.t, r.r, r.b);
        }

        Rectangle Now(IntPtr h)
        {
            KeyValuePair<Rectangle, int> a;
            if (asked.TryGetValue(h, out a) && Environment.TickCount - a.Value < 600)
                return a.Key;
            Room.RECT r;
            Room.GetWindowRect(h, out r);
            return Rect(r);
        }

        void Ask_(IntPtr h, Rectangle r)
        {
            asked[h] = new KeyValuePair<Rectangle, int>(r, Environment.TickCount);
            Room.SetWindowPos(h, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, 0x4014);
        }

        public bool Fills(IntPtr h)
        {
            Fit f;
            return fits.TryGetValue(h, out f) && f.Settled && f.Side == 0;
        }

        // Puts an app on one half of the window, where it stays when the window changes size.
        public void Half(IntPtr h, int side)
        {
            Fit f;
            Room.RECT x;
            Room.GetWindowRect(h, out x);
            if (!fits.TryGetValue(h, out f))
                fits[h] = f = new Fit
                {
                    Was = Room.IsIconic(h) ? Middle(Area, Area.Width * 3 / 4, Area.Height * 3 / 4) : Rect(x),
                    Waiting = Room.IsZoomed(h),
                    At = Environment.TickCount
                };
            f.Side = side;
            f.For = Rectangle.Empty;
            if (Room.IsZoomed(h))
                Room.ShowWindowAsync(h, 9);
            Arrange();
        }

        static Rectangle Part(Rectangle A, int side)
        {
            return side == 0 ? A : side == 1 ? new Rectangle(A.X, A.Y, A.Width / 2, A.Height)
                : new Rectangle(A.X + A.Width / 2, A.Y, A.Width - A.Width / 2, A.Height);
        }

        // Windows would maximize an app over the whole monitor, and only up to the normal desktop's taskbar. So here a
        // maximized app gets
        // the window's inside by hand and follows it. Maximizing it again gives it its own size back. Other apps are
        // kept inside.
        public void Arrange(bool only = false)
        {
            var A = Area;
            int now = Environment.TickCount;
            var all = apps().ToList();
            stowed.IntersectWith(all);
            foreach (var k in fits.Keys.Except(all).ToList())
                fits.Remove(k);
            foreach (var k in held.Keys.Except(all).ToList())
                held.Remove(k);
            foreach (var k in asked.Keys.Except(all).ToList())
                asked.Remove(k);
            foreach (var h in all)
            {
                Room.RECT x, y;
                Fit fit;
                bool has = fits.TryGetValue(h, out fit);
                if (!Room.GetWindowRect(h, out x))
                    continue;
                // Without Windows' own taskbar a minimized window leaves a small stub near the bottom. The bar has its
                // button, so the stub goes out of sight.
                if (Room.IsIconic(h))
                {
                    if (x.l > -30000 && stowed.Add(h))
                        Room.SetWindowPos(h, IntPtr.Zero, -32000, -32000, 0, 0, 0x4015);
                    continue;
                }

                stowed.Remove(h);
                if (DwmGetWindowAttribute(h, 9, out y, 16) != 0)
                    y = x;
                Rectangle r = Rect(x), f = Rect(y);
                if (f.Width < 1 || f.Height < 1)
                    continue; // f leaves out the invisible edges Windows adds
                if (Room.IsZoomed(h))
                {
                    if (has && fit.Waiting && now - fit.At < 2000)
                        continue;
                    if (has && fit.Side != 0)
                    {
                        fit.Side = 0;
                        fit.Waiting = true;
                        fit.For = Rectangle.Empty;
                        fit.At = now;
                        Room.ShowWindowAsync(h, 9);
                        Ask_(h, A);
                        continue;
                    }

                    if (has && !fit.Waiting)
                    {
                        fits.Remove(h);
                        Room.ShowWindowAsync(h, 9);
                        var w = fit.Was;
                        Ask_(h, Inside(w, A, true));
                        continue;
                    }

                    var p = new PLACE();
                    p.size = Marshal.SizeOf(typeof(PLACE));
                    Rectangle was = GetWindowPlacement(h, ref p) ? Rect(p.normal) : r;
                    if (was.Width >= A.Width && was.Height >= A.Height)
                        was = Middle(A, A.Width * 3 / 4, A.Height * 3 / 4);
                    fits[h] = new Fit
                    {
                        Was = was,
                        For = A,
                        At = now
                    };
                    Room.ShowWindowAsync(h, 9);
                    Ask_(h, A);
                    continue;
                }

                if (has)
                {
                    fit.Waiting = false;
                    var T = Part(A, fit.Side);
                    if (fit.For != T)
                    {
                        fit.For = T;
                        fit.Tries = 0;
                        fit.Settled = false;
                    }

                    if (f == T)
                    {
                        fit.Settled = true;
                        fit.Got = f;
                        continue;
                    }

                    if (fit.Settled)
                    {
                        if (f != fit.Got)
                            fits.Remove(h);
                        continue;
                    } // the user dragged or resized it themself

                    if (fit.Tries++ > 5)
                    {
                        fit.Settled = true;
                        fit.Got = f;
                        continue;
                    } // some apps have a size limit

                    Ask_(h, Rectangle.FromLTRB(T.Left - (f.Left - r.Left), T.Top - (f.Top - r.Top),
                        T.Right + (r.Right - f.Right), T.Bottom + (r.Bottom - f.Bottom)));
                    continue;
                }

                if (only)
                    continue;
                var want = Inside(f, A, (GetWindowLong(h, -16) & 0x40000) != 0);
                if (Math.Abs(want.Left - f.Left) < 2 && Math.Abs(want.Top - f.Top) < 2
                    && Math.Abs(want.Right - f.Right) < 2 && Math.Abs(want.Bottom - f.Bottom) < 2)
                {
                    held.Remove(h);
                    continue;
                }

                Held o;
                if (!held.TryGetValue(h, out o) || o.Seen != f || o.For != A)
                    held[h] = o = new Held
                    {
                        Seen = f,
                        For = A
                    };
                if (o.Tries++ > 2)
                    continue; // it won't go: leave it
                Ask_(h, Rectangle.FromLTRB(want.Left - (f.Left - r.Left), want.Top - (f.Top - r.Top),
                    want.Right + (r.Right - f.Right), want.Bottom + (r.Bottom - f.Bottom)));
            }
        }

        static Rectangle Inside(Rectangle f, Rectangle A, bool size)
        {
            int w = size ? Math.Min(f.Width, A.Width) : f.Width, h = size ? Math.Min(f.Height, A.Height) : f.Height;
            return new Rectangle(Math.Max(A.Left, Math.Min(f.X, A.Right - w)),
                Math.Max(A.Top, Math.Min(f.Y, A.Bottom - h)), w, h);
        }

        // A monitor was added, removed or changed.
        public bool Check()
        {
            var s = Mon.All();
            if (s.SequenceEqual(screens))
                return false;
            screens = s;
            Back.Bounds = SystemInformation.VirtualScreen;
            if (grab)
                Drop(Control.MousePosition, false);
            var at = Mon.At(Mon.Middle(Box));
            if (Mode != As.Window)
                Box = at;
            else
            {
                int w = Math.Min(Box.Width, at.Width), h = Math.Min(Box.Height, at.Height);
                Box = Inside(new Rectangle(Box.X, Box.Y, w, h), at, false);
            }

            if (!s.Any(m => m.Contains(Mon.Middle(normal))))
                normal = Middle(at, Math.Min(normal.Width, at.Width), Math.Min(normal.Height, at.Height));
            TitleUp = BarUp = false;
            Place();
            Wide();
            Arrange();
            return true;
        }

        public static void Center(Form f)
        {
            if (Home.Width == 0)
                return;
            f.StartPosition = FormStartPosition.Manual;
            f.Load += delegate
            {
                var m = Mon.At(Mon.Middle(Home));
                f.Location = Inside(Middle(Home, f.Width, f.Height), m, false).Location;
            };
        }
    }
}
