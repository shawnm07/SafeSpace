// SafeSpace window: one on/off button and the list of apps it will close.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace SafeSpace
{
    class MainForm : Form
    {
        readonly Engine engine;
        readonly ShieldMark mark = new ShieldMark();
        readonly Label banner = new Label(), sub = new Label();
        readonly AppList list = new AppList();
        readonly TextBox log = new TextBox();
        readonly Pill toggle = new Pill("", true), quick = new Pill("Quick private desktop", false),
            room = new Pill("Open private desktop", false), again = new Pill("Pause AI services again", false),
            refresh = new Pill("Refresh list", false);
        readonly Switch svc = new Switch("Also pause AI background services (needs admin permission)"),
            strict = new Switch("Block new background programs, scripts and unsigned apps while safe mode is on"),
            net = new Switch("Block the internet on the private desktop"),
            near = new Switch("Block local traffic there (home network and other programs on this PC)"),
            netAll = new Switch("Apply the blocks to the whole PC while I'm there"),
            rest = new Switch("Only private apps stay online: cut off my normal desktop while the private one is open"),
            own = new Switch("Use my normal browser profile there (signed in, no extensions, less private)"),
            known = new Switch("Bring my address bar suggestions to the private browser");
        readonly bool canOwn = Web.CanOwn(Web.Find());
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly string prefs;
        int misses;
        bool roomOpen, parked, busy, watching, filling;
        string leftAdmin = "";
        List<string> pc = new List<string>();
        List<string> gaps = new List<string>();
        readonly Dictionary<string, bool> choice = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static string CatName(Cat c)
        {
            switch (c)
            {
                case Cat.Admin:
                    return "Running as admin: can see everything you do";
                case Cat.AI:
                    return "AI tools";
                case Cat.Voice:
                    return "Dictation and voice";
                case Cat.Input:
                    return "Keyboard, macro and capture tools";
                case Cat.Calls:
                    return "Calls and screen sharing";
                case Cat.Sync:
                    return "Cloud sync and phone link";
                case Cat.Background:
                    return "Other background apps";
                case Cat.Open:
                    return "Open apps: unticked because they may have unsaved work";
                default:
                    return "Always kept running";
            }
        }

        public MainForm(Engine e)
        {
            engine = e;
            prefs = Path.Combine(Drive.Data, "choices.txt");
            Text = "SafeSpace";
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.None;
            Look.DarkFrame(this);
            BackColor = Look.Bg;
            ForeColor = Look.Text;
            Func<int, int> px = Look.Px;
            var area = Screen.PrimaryScreen.WorkingArea; // fits any screen scaling
            ClientSize = new Size(Math.Min(px(740), area.Width - px(40)),
                Math.Min(px(Kit.On ? 830 : 740), area.Height - px(60)));
            MinimumSize = new Size(Math.Min(px(600), area.Width), Math.Min(px(520), area.Height));
            StartPosition = FormStartPosition.CenterScreen;
            try
            {
                using (var ico = typeof(MainForm).Assembly.GetManifestResourceStream("SafeSpace.ico"))
                    Icon = new Icon(ico);
            }
            catch
            {
            }

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 6,
                Padding = new Padding(px(20), px(16), px(20), px(18))
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var s in new[]
            {
                new RowStyle(SizeType.AutoSize),
                new RowStyle(SizeType.AutoSize),
                new RowStyle(SizeType.AutoSize),
                new RowStyle(SizeType.Percent, 100),
                new RowStyle(SizeType.AutoSize),
                new RowStyle(SizeType.Absolute, px(80))
            }

            )
                root.RowStyles.Add(s);
            var head = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, px(14))
            };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            mark.Size = new Size(px(62), px(70));
            mark.Margin = new Padding(0, 0, px(16), 0);
            var words = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0),
                Anchor = AnchorStyles.Left
            };
            banner.AutoSize = true;
            banner.Font = new Font("Segoe UI Semibold", 18f);
            banner.Margin = new Padding(0);
            banner.UseMnemonic = false;
            sub.AutoSize = true;
            sub.ForeColor = Look.Dim;
            sub.Margin = new Padding(px(2), px(2), 0, 0);
            sub.UseMnemonic = false;
            words.Controls.Add(banner);
            words.Controls.Add(sub);
            head.Controls.Add(mark, 0, 0);
            head.Controls.Add(words, 1, 0);
            var bar = new FlowLayoutPanel
            {
                AutoSize = true,
                Margin = new Padding(0, 0, 0, px(14))
            };
            foreach (var b in new[]
            {
                toggle,
                quick,
                room,
                again,
                refresh
            }

            )
                bar.Controls.Add(b);
            again.Visible = room.Visible = false;
            list.Dock = DockStyle.Fill;
            list.Margin = new Padding(0, 0, 0, px(12));
            list.StatusColor = i =>
            {
                var g = (AppGroup)i.Tag;
                return g.Cat == Cat.Admin && !i.Checked ? Look.Amber : Look.Dim;
            };
            EventHandler fit = delegate
            {
                int w = list.Width - SystemInformation.VerticalScrollBarWidth - px(4);
                if (w < 100)
                    return;
                list.Columns[0].Width = w / 2;
                list.Columns[1].Width = w - w / 2;
                sub.MaximumSize = new Size(ClientSize.Width - px(124), 0);
                list.Invalidate();
            };
            list.SizeChanged += fit;
            Shown += fit;
            ClientSizeChanged += fit;
            var opts = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, px(8))
            };
            opts.Controls.Add(svc);
            opts.Controls.Add(strict);
            opts.Controls.Add(net);
            opts.Controls.Add(near);
            opts.Controls.Add(netAll);
            opts.Controls.Add(rest);
            opts.Controls.Add(known);
            opts.Controls.Add(own);
            known.Checked = false;
            net.Checked = near.Checked = netAll.Checked = false;
            strict.CheckedChanged += delegate
            {
                engine.BlockUnknown = strict.Checked;
            };
            var logBox = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Look.Panel,
                Padding = new Padding(px(12), px(8), px(4), px(8)),
                Margin = new Padding(0)
            };
            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Dock = DockStyle.Fill;
            log.BorderStyle = BorderStyle.None;
            log.BackColor = Look.Panel;
            log.ForeColor = Look.Dim;
            log.Font = new Font("Consolas", 9f);
            log.AccessibleName = "Activity";
            Look.DarkScroll(log);
            logBox.Controls.Add(log);
            // Each has its own row, so a hidden one doesn't move the rest.
            root.Controls.Add(head, 0, 0);
            root.Controls.Add(kit, 0, 1);
            root.Controls.Add(bar, 0, 2);
            root.Controls.Add(list, 0, 3);
            root.Controls.Add(opts, 0, 4);
            root.Controls.Add(logBox, 0, 5);
            Controls.Add(root);
            ActiveControl = toggle;
            toggle.Font = new Font("Segoe UI Semibold", 10.5f);
            again.Click += delegate
            {
                Work(engine.PauseServices, delegate
                {
                    Render(Live());
                });
            };
            room.Click += delegate
            {
                if (parked)
                    Return_();
                else
                    OpenRoom();
            };
            quick.Click += delegate
            {
                Quick();
            };
            FillKit();
            engine.Log = Say;
            LoadChoices();
            foreach (var x in new[]
            {
                new KeyValuePair<string, Switch>("*internet", net),
                new KeyValuePair<string, Switch>("*local", near),
                new KeyValuePair<string, Switch>("*wholepc", netAll),
                new KeyValuePair<string, Switch>("*onlyprivate", rest),
                new KeyValuePair<string, Switch>("*ownbrowser", own),
                new KeyValuePair<string, Switch>("*suggest", known)
            }

            )
            {
                var s = x;
                bool was;
                s.Value.Checked = choice.TryGetValue(s.Key, out was) ? was : s.Value == known && !Drive.Carried;
                s.Value.CheckedChanged += delegate
                {
                    choice[s.Key] = s.Value.Checked;
                    SaveChoices();
                    Render(engine.IsOn ? Live() : null);
                };
            }

            // The choices stay independent, except where two can't both be true.
            EventHandler none = delegate
            {
                if (!net.Checked && !near.Checked)
                    netAll.Checked = false;
            };
            net.CheckedChanged += none;
            near.CheckedChanged += none;
            net.CheckedChanged += delegate
            {
                if (net.Checked)
                    rest.Checked = false;
            };
            netAll.CheckedChanged += delegate
            {
                if (netAll.Checked)
                    rest.Checked = false;
            };
            rest.CheckedChanged += delegate
            {
                if (rest.Checked)
                    net.Checked = netAll.Checked = false;
            };
            // Has the private desktop been minimized, or opened again?
            peek.Interval = 400;
            peek.Tick += delegate
            {
                bool now = roomOpen && Room.Lit("Parked", "desktop");
                if (now == parked)
                    return;
                parked = now;
                Render(engine.IsOn ? Live() : null);
                if (now)
                {
                    Say("The private desktop is minimized. Its apps are still open.");
                    Front();
                }
            };
            peek.Start();
            toggle.Click += delegate
            {
                if (engine.IsOn)
                    Off();
                else
                    On();
            };
            refresh.Click += delegate
            {
                Rescan(null);
            };
            list.ItemCheck += delegate (object s, ItemCheckEventArgs a)
            {
                var g = list.Items[a.Index].Tag as AppGroup;
                if (!filling && g != null && g.Cat == Cat.Keep)
                    a.NewValue = CheckState.Unchecked;
            };
            list.ItemChecked += delegate (object s, ItemCheckedEventArgs a)
            {
                var g = a.Item.Tag as AppGroup;
                if (filling || g == null || g.Cat == Cat.Keep)
                    return;
                choice[g.Title] = a.Item.Checked;
                a.Item.SubItems[1].Text = Action(g, a.Item.Checked);
                SaveChoices();
            };
            timer.Interval = 300;
            timer.Tick += delegate
            {
                Tick();
            };
            Load += delegate
            {
                bool left = false;
                try
                {
                    left = engine.Resume();
                }
                catch (Exception x)
                {
                    Say("Saved safe mode details could not be read: " + x.GetType().Name);
                }

                if (left)
                    Watchdog.Start();
                if (left && Room.IsOpen())
                {
                    Say("The private desktop is still open.");
                    roomOpen = true;
                    Render(Live());
                    timer.Start();
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        while (Room.IsOpen())
                            Thread.Sleep(500);
                        BeginInvoke((Action)delegate
                        {
                            Say("Back from the private desktop.");
                            AfterRoom(false);
                        });
                    });
                    return;
                } // this window was reopened after a crash

                if (left && engine.IsQuick)
                {
                    EndQuick();
                    return;
                } // the quick level only lasts while its desktop is open

                if (left)
                {
                    Say("Safe mode was left on. Turn it off to bring your apps back.");
                    timer.Start();
                }

                Render(null);
                Rescan(delegate
                {
                    foreach (var w in pc)
                        Say("! " + w);
                });
            };
            FormClosing += Closing_;
        }

        static string Action(AppGroup g, bool on)
        {
            return Text_(g, on) + (g.Unsigned ? " (unsigned)" : "");
        }

        static string Text_(AppGroup g, bool on)
        {
            if (g.Cat == Cat.Keep)
                return g.Note ?? "Kept running";
            if (g.Cat == Cat.Admin)
                return on ? "Closed with your permission" : "Left running: can see everything";
            if (!on)
                return g.Note ?? "Left running: could read the clipboard";
            if (on && g.OnDemand)
                return "Closed: comes back when it's needed";
            return g.Force ? "Closed, then reopened afterwards" : "Asked to close, never forced";
        }

        void Say(string s)
        {
            if (IsDisposed)
                return;
            if (InvokeRequired)
            {
                BeginInvoke((Action)delegate
                {
                    Say(s);
                });
                return;
            }

            log.AppendText(DateTime.Now.ToString("h:mm:ss tt") + "  " + s + Environment.NewLine);
        }

        void LoadChoices()
        {
            try
            {
                foreach (var l in File.ReadAllLines(prefs))
                    if (l.Length > 2)
                        choice[l.Substring(2)] = l[0] == '1';
            }
            catch
            {
            }
        }

        void SaveChoices()
        {
            try
            {
                Drive.MakeData();
                File.WriteAllLines(prefs, choice.Select(c => (c.Value ? "1 " : "0 ") + c.Key));
            }
            catch
            {
            }
        }

        List<string> Live()
        {
            return gaps.Union(engine.Gaps()).ToList();
        }

        void Render(List<string> problems)
        {
            bool light = engine.IsQuick;
            quick.Visible = !engine.IsOn;
            quick.Enabled = !busy;
            room.Visible = parked || (engine.IsOn && !busy && !light);
            room.Enabled = parked || !roomOpen;
            room.Text = parked ? "Return to private desktop" : "Open private desktop";
            again.Visible = engine.IsOn && !busy && engine.ServicesBack.Count > 0;
            bool on = engine.IsOn, warn = on && problems != null && problems.Count > 0;
            banner.Text = busy ? "Working…" : light ? "Quick private desktop is open" : on
                ? (warn ? "Safe mode is on, with gaps" : "Safe mode is on") : "Safe mode is off";
            var tint = busy ? Look.Dim : warn || light ? Look.Amber : on ? Look.Accent : Look.Dim;
            banner.ForeColor = tint == Look.Dim ? Look.Text : tint;
            mark.Set(tint, on && !busy);
            sub.Text = parked ? ("The private desktop is minimized and its apps are still open. Copy what you need, "
                + "then go back. Choose Leave there when you're done.") : light
                ? "Your apps are still running. This ends when you leave the private desktop." : !on
                ? ("Safe mode closes the ticked apps first. Quick leaves everything open and only hides one desktop "
                + "from it.") : warn ? "Still running: " + string.Join(", ", problems)
                + ". Deal with these before opening anything sensitive."
                : "The ticked apps are closed. "
                + (leftAdmin != "" ? "Left running as admin, so it could still see what you do: " + leftAdmin + "."
                : "Use the private desktop for anything sensitive.");
            toggle.Text = on ? "Turn safe mode off" : "Turn safe mode on";
            toggle.Solid = !on;
            room.Solid = on;
            refresh.Visible = !on;
            toggle.Enabled = refresh.Enabled = !busy && !roomOpen;
            strict.Enabled = !busy;
            net.Enabled = near.Enabled = !busy && !roomOpen;
            netAll.Enabled = net.Enabled && (net.Checked || near.Checked);
            rest.Enabled = net.Enabled;
            own.Enabled = net.Enabled && canOwn;
            kit.Enabled = toggle.Enabled;
            known.Enabled = own.Enabled;
            svc.Enabled = !busy && !on;
            if (list.Locked != (busy || on))
            {
                list.Locked = busy || on;
                list.Invalidate();
            }
        }

        // Looks for apps without freezing the window, then runs the next step.
        void Rescan(Action next)
        {
            List<AppGroup> found = null;
            bool any = true;
            Work(delegate
            {
                found = engine.Scan();
                any = Engine.AiServices().Count > 0;
                pc = Drive.Warnings();
                return null;
            }, delegate
            {
                FillKit();
                Render(null);
                if (found == null)
                    return;
                svc.Visible = any;
                Fill(found);
                if (next != null)
                    next();
            });
        }

        void Fill(List<AppGroup> found)
        {
            filling = true;
            list.BeginUpdate();
            list.Items.Clear();
            try
            {
                foreach (var set in found.GroupBy(g => g.Cat))
                {
                    list.Items.Add(new ListViewItem(CatName(set.Key)));
                    foreach (var g in set)
                    {
                        bool on;
                        if (!choice.TryGetValue(g.Title, out on))
                            on = g.DefaultOn;
                        if (g.Cat == Cat.Keep)
                            on = false;
                        var it = new ListViewItem(g.Title + (g.Members.Count > 1 ? "  ×" + g.Members.Count : ""))
                        {
                            Tag = g,
                            Checked = on,
                            ForeColor = g.Cat == Cat.Keep ? Look.Dim : Look.Text
                        };
                        it.SubItems.Add(Action(g, on));
                        list.Items.Add(it);
                    }
                }
            }
            finally
            {
                list.EndUpdate();
                filling = false;
            }
        }

        // Runs slow work off the window thread, on an STA thread so the clipboard can be used.
        void Work(Func<List<string>> job, Action<List<string>> done)
        {
            busy = true;
            Render(null);
            var t = new Thread(delegate ()
            {
                List<string> r = null;
                Exception err = null;
                try
                {
                    r = job();
                }
                catch (Exception x)
                {
                    err = x;
                }

                BeginInvoke((Action)delegate
                {
                    busy = false;
                    if (err != null)
                        Say("Problem: " + err.Message);
                    done(r ?? new List<string>());
                });
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        void On()
        {
            Rescan(Confirm);
        }

        void Confirm()
        {
            var chosen = list.Items.Cast<ListViewItem>().Where(i => i.Checked && i.Tag != null)
                .Select(i => (AppGroup)i.Tag).ToList();
            var ai = chosen.Where(g => g.Cat == Cat.AI).Select(g => g.Title).Distinct().ToList();
            leftAdmin = string.Join(", ",
                list.Items.Cast<ListViewItem>()
                .Where(i => !i.Checked && i.Tag != null && ((AppGroup)i.Tag).Cat == Cat.Admin)
                .Select(i => ((AppGroup)i.Tag).Title));
            string msg = "This closes " + chosen.Count
                + " apps and reopens them when you turn safe mode off.\n\nSave your work first."
                + (chosen.Any(g => g.Cat == Cat.Admin)
                ? ("\n\nWindows will ask for permission to close apps running as admin, and again to reopen "
                + "each one.") : "") + (ai.Count > 0
                ? "\n\nAny task running in these AI tools will stop: " + string.Join(", ", ai) + "." : "");
            if (pc.Count > 0)
                msg += "\n\nAbout this PC:\n" + string.Join("\n", pc);
            if (wanted >= 0)
                msg += ("\n\nThen the private desktop opens with the file you picked. Windows asks for admin "
                    + "permission first.") + Way;
            if (!Ask.Show(this, "Turn safe mode on?", msg, "Turn on", "Cancel"))
            {
                wanted = -1;
                return;
            }

            bool s = svc.Checked && svc.Visible;
            Work(() => engine.TurnOn(chosen, s), delegate (List<string> bad)
            {
                gaps = bad;
                Render(Live());
                if (!engine.IsOn)
                {
                    wanted = -1;
                    return;
                }

                Watchdog.Start();
                try
                {
                    bool h = HistoryOn();
                    Say(h ? ("! Windows still reports clipboard history as on. Turn it off in Settings > System > "
                        + "Clipboard.") : "Windows confirms clipboard history is off.");
                    if (h)
                    {
                        gaps = bad.Concat(new[] { "clipboard history" }).ToList();
                        Render(Live());
                    }
                }
                catch
                {
                    Say("Clipboard history could not be confirmed. Check Settings > System > Clipboard.");
                }

                timer.Start();
                if (wanted >= 0)
                    OpenRoom(false);
            });
        }

        // Kept separate so older Windows versions without this feature show a message instead of failing.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool HistoryOn()
        {
            return Windows.ApplicationModel.DataTransfer.Clipboard.IsHistoryEnabled();
        }

        void Off()
        {
            var open = Engine.SensitiveOpen();
            if (open.Count > 0 && !Ask.Show(this, "Sensitive app still open",
                "Still open: " + string.Join(", ", open) + ". Close it before your other apps come back.",
                "Turn off anyway", "Go back"))
                return;
            timer.Stop();
            Work(engine.TurnOff, delegate (List<string> bad)
            {
                if (engine.IsOn)
                {
                    Render(Live());
                    timer.Start();
                }
                else
                {
                    Watchdog.Stop();
                    gaps = new List<string>();
                    Render(null);
                    Rescan(null);
                }

                if (bad.Count > 0)
                    Ask.Tell(this, "Some items didn't come back",
                        "Reopen these yourself: " + string.Join(", ", bad) + ".");
            });
        }

        // Changing desktops while Windows' screen drawing is broken can leave a blank screen, so it's refused.
        bool ScreenOk()
        {
            string sick = Rescue.Trouble();
            if (sick == null)
                return true;
            Ask.Tell(this, "Restart this PC first",
                sick + ("\n\nChanging desktops now could leave you with a blank screen. Save your work, restart the "
                + "PC and try again."));
            return false;
        }

        const string Way = "\n\n" + Rescue.Keys + " also brings you back at any time.";
        string Browser_
        {
            get
            {
                return own.Checked && canOwn ? ("\n\nThe browser opens with your normal profile, without its "
                    + "extensions, or privately if you pick the icon with the shield. Its saved logins and history "
                    + "stay where your normal apps can reach them.") : "";
            }
        }

        // The drive's own files, shown first when SafeSpace runs from it.
        readonly FlowLayoutPanel kit = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = Look.Panel,
            Visible = false
        };
        int wanted = -1;
        void FillKit()
        {
            if (!Kit.On)
                return;
            var files = Kit.Files();
            bool bare = pc != null && pc.Any(w => w.StartsWith("This drive isn't encrypted"));
            string now = bare + "|" + string.Join("|", files);
            if ((kit.Tag as string) == now)
                return;
            kit.Tag = now;
            Func<int, int> px = Look.Px;
            kit.SuspendLayout();
            foreach (var c in kit.Controls.Cast<Control>().ToList())
                c.Dispose();
            kit.Padding = new Padding(px(14), px(10), px(8), px(6));
            kit.Margin = new Padding(0, 0, 0, px(14));
            var name = new Label
            {
                Text = Kit.Name + (bare ? ": not encrypted" : ""),
                AutoSize = true,
                UseMnemonic = false,
                Font = new Font("Segoe UI Semibold", 11f),
                ForeColor = bare ? Look.Amber : Look.Accent,
                Margin = new Padding(0, 0, px(10), 0)
            };
            var say = new Label
            {
                Text = files.Count == 0 ? "No vault or workbook next to SafeSpace yet."
                    : "Pick a file. It opens on the private desktop, along with KeePassXC.",
                AutoSize = true,
                ForeColor = Look.Dim,
                Margin = new Padding(0, px(3), 0, px(8))
            };
            kit.Controls.Add(name);
            kit.Controls.Add(say);
            kit.SetFlowBreak(say, true);
            for (int i = 0; i < Math.Min(8, files.Count); i++)
            {
                int n = i;
                string f = Path.GetFileName(files[i]);
                var b = new Pill((f.Length > 34 ? f.Substring(0, 33) + "\u2026" : f).Replace("&", "&&"), true)
                {
                    AccessibleName = "Open " + f
                };
                b.Margin = new Padding(0, 0, px(8), px(6));
                b.Click += delegate
                {
                    FromKit(n, f);
                };
                kit.Controls.Add(b);
            }

            kit.Visible = true;
            kit.ResumeLayout();
        }

        void FromKit(int n, string file)
        {
            wanted = n;
            if (parked)
            {
                wanted = -1;
                Return_();
                return;
            }

            if (engine.IsOn)
            {
                OpenRoom(false);
                return;
            }

            int how = Ask.Pick(this, "Open " + file,
                "Safe mode closes your other apps first, so they can't see what you open. It's the most private "
                + "choice.\n\nQuick leaves them running and only hides the private desktop from them.", "Safe mode",
                "Quick", "Cancel");
            if (how == 0)
                On();
            else if (how == 1)
                Quick();
            else
                wanted = -1;
        }

        void OpenRoom()
        {
            OpenRoom(true);
        }

        void OpenRoom(bool ask)
        {
            if (!ScreenOk())
            {
                wanted = -1;
                return;
            }

            var planted = Room.Planted();
            if (planted.Count > 0)
            {
                wanted = -1;
                Ask.Tell(this, "Private desktop not opened",
                    ("These can load extra code into SafeSpace while it has admin rights, and malware uses "
                    + "them:\n\n") + string.Join(", ", planted)
                    + ("\n\nFiles in this list are next to SafeSpace.exe. The rest are in Windows under \"Edit "
                    + "environment variables for your account\". If you didn't add them, scan this PC and the drive."));
                return;
            }

            if (ask && !Ask.Show(this, "Open the private desktop?",
                ("Your screen will change to a separate desktop. Ordinary apps can't record keys typed there, and "
                + "screenshots or recordings of the screen come out black. A program made to spy could still try "
                + "to record one window, so the live check watches for recorders.\n\nThe clipboard is still "
                + "shared, so it's cleared 30 seconds after each copy.\n\nWindows will ask for admin permission. "
                + "Minimize it at the top to come back for a moment, or choose Leave to finish.") + Way + Browser_
                + (Cut != NetBlock.Off ? "\n\n" + NetBlock.Text(Cut) : "")
                + (Drive.Carried ? "\n\nDon't unplug the drive until safe mode is off." : ""), "Open", "Cancel"))
                return;
            StartRoom(false);
        }

        // The lighter level: nothing is closed. Says plainly what that leaves open.
        void Quick()
        {
            if (!ScreenOk())
            {
                wanted = -1;
                return;
            }

            var planted = Room.Planted();
            if (planted.Count > 0)
            {
                OpenRoom();
                return;
            }

            Rescan(delegate
            {
                if (!Ask.Show(this, "Open a quick private desktop?",
                    Disclaimer(list.Items.Cast<ListViewItem>().Where(i => i.Tag != null).Select(i => (AppGroup)i.Tag)
                    .ToList()) + Way + Browser_ + (Cut != NetBlock.Off ? "\n\n" + NetBlock.Text(Cut) : ""),
                    "I understand, open", "Cancel"))
                {
                    wanted = -1;
                    return;
                }

                Work(delegate
                {
                    engine.TurnOnQuick();
                    return null;
                }, delegate
                {
                    if (engine.IsQuick)
                    {
                        Watchdog.Start();
                        StartRoom(false);
                    }
                    else
                    {
                        wanted = -1;
                        Render(null);
                    }
                });
            });
        }

        public static string Disclaimer(List<AppGroup> apps)
        {
            Func<Cat, string> names = c =>
                string.Join(", ", apps.Where(g => g.Cat == c).Select(g => g.Title).Distinct().Take(4));
            string admin = names(Cat.Admin), voice = names(Cat.Voice);
            return "Your apps, including AI tools, keep running. They can't take ordinary screenshots of this "
                + "desktop, record what you type there or look inside apps you open there.\n\nStill not safe:\n\n"
                + "\u2022  Clipboard. Running apps can read anything you copy. Type passwords, or use Auto-Type in "
                + "KeePassXC.\n" + "\u2022  Admin apps can still see everything"
                + (admin == "" ? ". None were found running." : ": " + admin + ".") + "\n"
                + ("\u2022  Recording one window. Recordings of the whole screen come out black, but a program made "
                + "to spy could aim at a single window. The live check watches for recorders.\n")
                + "\u2022  Microphone. Voice apps can still hear you" + (voice == "" ? "." : ": " + voice + ".") + "\n"
                + "\u2022  Files. AI tools can still open files saved on this PC.\n"
                + ("\u2022  Anything you show or paste on your normal desktop.\n\nFor your most sensitive things, "
                + "cancel and turn safe mode on instead.");
        }

        int Cut
        {
            get
            {
                return NetBlock.Clean((net.Checked ? NetBlock.Internet : 0) + (near.Checked ? NetBlock.Local : 0)
                    + (netAll.Checked ? NetBlock.WholePc : 0) + (rest.Checked ? NetBlock.Others : 0));
            }
        }

        readonly System.Windows.Forms.Timer peek = new System.Windows.Forms.Timer();
        void Front()
        {
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            TopMost = true;
            Activate();
            TopMost = false;
        }

        void Return_()
        {
            if (!ScreenOk())
                return;
            using (var e = Room.Signal("Return", "desktop"))
                if (e != null)
                    e.Set();
            room.Enabled = false;
        }

        void StartRoom(bool basic)
        {
            int cut = basic ? NetBlock.Off : Cut, first = wanted;
            roomOpen = true;
            Render(Live());
            Say("Opening the private desktop" + (cut == NetBlock.Off ? "." : ". " + NetBlock.Short(cut) + "."));
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg;
                bool refused = false;
                try
                {
                    var how = new ProcessStartInfo(Application.ExecutablePath,
                        "--room " + WindowsIdentity.GetCurrent().User.Value + (basic ? " basic" : "")
                        + (engine.IsQuick ? " quick" : "") + (own.Checked && canOwn ? " ownbrowser" : "")
                        + (known.Checked && canOwn ? " suggest" : "") + (first >= 0 ? " open" + first : "")
                        + (cut == NetBlock.Off ? "" : " net" + cut))
                    {
                        UseShellExecute = !basic
                    };
                    if (!basic)
                        how.Verb = "runas";
                    using (var x = Process.Start(how))
                    {
                        x.WaitForExit();
                        refused = x.ExitCode == Room.WrongUser;
                        msg = x.ExitCode == Room.Ok
                            ? "Back from the private desktop. Its apps are closed and the clipboard was cleared."
                            : refused ? "Full protection needs your own account to have admin rights."
                            : x.ExitCode == Room.Alarm ? ("! The private desktop closed because the live check "
                            + "found a threat. Its apps are closed.") : x.ExitCode == Room.NoNet
                            ? "! Not opened, because traffic couldn't be blocked." : x.ExitCode == Room.NoScreen
                            ? ("! Windows had a problem drawing the screen, so the private desktop isn't open. "
                            + "Restart this PC before using it again.") : x.ExitCode == Room.AlreadyOpen
                            ? "The private desktop is already open." : x.ExitCode == Room.GaveUp
                            ? ("! The private desktop had a problem. Apps may still be running there: check Task "
                            + "Manager.") : x.ExitCode != Room.Failed
                            ? ("! The private desktop was shut down from outside. The clipboard was cleared. Check "
                            + "Task Manager for private apps still running.")
                            : ("! The private desktop couldn't be opened. Don't open sensitive apps expecting it to "
                            + "protect them.");
                    }
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    refused = true;
                    msg = "Admin permission wasn't given.";
                }
                catch (Exception e)
                {
                    msg = "! The private desktop couldn't be opened (" + e.GetType().Name
                        + "). Don't open sensitive apps expecting it to protect them.";
                }

                for (int i = 0; i < 100 && !Room.OnNormal(); i++)
                {
                    Room.ShowNormal();
                    Thread.Sleep(200);
                } // last way back, if everything on the private desktop was ended

                Say(msg);
                BeginInvoke((Action)delegate
                {
                    if (!refused)
                    {
                        AfterRoom(false);
                        return;
                    }

                    roomOpen = false;
                    Render(engine.IsOn ? Live() : null);
                    if (refused && engine.IsOn
                        && Ask.Show(this, "Open it with less protection?",
                        ("Without admin permission, ordinary screenshot and key logging apps still can't see the "
                        + "private desktop. Malware written to look for it could get in.")
                        + (Cut != NetBlock.Off ? " Traffic can't be blocked this way either." : "")
                        + "\n\nOn a PC you don't trust, don't open anything sensitive this way.",
                        "Open anyway", "Cancel"))
                    {
                        StartRoom(true);
                        return;
                    }

                    AfterRoom(true);
                });
            });
        }

        void AfterRoom(bool said)
        {
            wanted = -1;
            roomOpen = parked = false;
            Render(engine.IsOn ? Live() : null);
            if (engine.IsQuick)
                EndQuick();
        }

        void EndQuick()
        {
            Work(engine.TurnOff, delegate
            {
                if (!engine.IsOn)
                    Watchdog.Stop();
                Render(null);
                Rescan(null);
            });
        }

        void Tick()
        {
            if (watching || busy || !engine.IsOn)
                return;
            watching = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string was = string.Join("|", engine.Gaps());
                    foreach (var m in engine.Watch())
                        Say(m);
                    if (string.Join("|", engine.Gaps()) != was)
                        BeginInvoke((Action)delegate
                        {
                            if (!busy)
                                Render(Live());
                        });
                    misses = 0;
                }
                catch
                {
                    if (++misses == 10)
                        Say("! The live check keeps failing. Turn safe mode off and on again.");
                }
                finally
                {
                    watching = false;
                }
            });
        }

        void Closing_(object s, FormClosingEventArgs a)
        {
            if (a.CloseReason == CloseReason.WindowsShutDown)
            {
                Watchdog.Stop();
                engine.RestoreSettingsOnly();
                return;
            }

            if (busy || roomOpen || engine.IsOn)
            {
                a.Cancel = true;
                if (!busy)
                    Ask.Tell(this, "Safe mode is on", "Turn safe mode off first so your apps and settings come "
                        + "back. You can minimize this window.");
            }
        }
    }

    // A second, tiny SafeSpace process that waits while safe mode is on. If the window crashes or is ended, it opens it
    // again so apps and settings can come back.
    static class Watchdog
    {
        static Process p;
        public static void Start()
        {
            if (p != null && !p.HasExited)
                return;
            try
            {
                p = Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                    "--watch " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
            }
            catch
            {
                p = null;
            }
        }

        public static void Stop()
        {
            try
            {
                if (p != null && !p.HasExited)
                    p.Kill();
            }
            catch
            {
            }

            p = null;
        }

        public static int Run(string[] a)
        {
            try
            {
                bool brief;
                using (var main = Process.GetProcessById(int.Parse(a[1])))
                {
                    var born = main.StartTime;
                    main.WaitForExit();
                    brief = (DateTime.Now - born).TotalSeconds < 20;
                }

                if (brief)
                    return 1; // it fails right after opening, so don't keep reopening it
                Thread.Sleep(500);
                using (Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                    string.Join(" ", a.Skip(2).Select(x => "\"" + x + "\""))) { UseShellExecute = false }))
                {
                }

                return 0;
            }
            catch
            {
                return 1;
            }
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Trust.HoldSelf(Application.ExecutablePath);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool telling = false;
            // a plain message instead of Windows' crash box, and SafeSpace keeps running
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (o, x) =>
            {
                if (telling)
                    return;
                telling = true;
                try
                {
                    Ask.Tell(Form.ActiveForm, "Something went wrong",
                        ("SafeSpace is still running. If it doesn't respond, close it and open it "
                        + "again.\n\nDetail: ") + x.Exception.GetType().Name);
                }
                finally
                {
                    telling = false;
                }
            };
            // A crash outside the window code ends the process at once. Otherwise Windows could write a crash report
            // holding part of an open document.
            AppDomain.CurrentDomain.UnhandledException += delegate
            {
                Room.EndNow(8);
            };
            if (args.Length > 0 && (args[0] == "--room" || args[0] == "--rescue" || args[0] == "--roomui"))
                Room.Shield();
            if (args.Length > 0 && args[0] == "--room")
                return Room.Control(args);
            if (args.Length > 0 && args[0] == "--rescue")
                return Rescue.Run(args);
            if (args.Length > 1 && args[0] == "--watch")
                return Watchdog.Run(args);
            if (args.Length > 0 && args[0] == "--roomui")
                return Room.Ui(args);
            if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Ask.Tell(null, "Open SafeSpace normally",
                    "Don't run it as administrator. Otherwise your apps would come back with admin rights.");
                return 1;
            }

            if (Native.InsidePackage())
            {
                Ask.Tell(null, "Open SafeSpace from the Start menu",
                    "It was started from inside another app, so its settings changes wouldn't work.");
                return 1;
            }

            bool first;
            using (var m = new Mutex(true, "Local\\SafeSpace.SingleInstance", out first))
            {
                if (!first)
                {
                    Ask.Tell(null, "SafeSpace is already open", "Look for its shield on the taskbar.");
                    return 1;
                }

                var e = new Engine();
                e.LoadRules(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rules.txt"));
                Application.Run(new MainForm(e));
            }

            return 0;
        }
    }
}
