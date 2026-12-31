// Ways back to the normal desktop that don't depend on the rest of SafeSpace working, or on being able to see the
// screen.
//
//  1. Trouble()  before switching: is Windows' own screen drawing healthy? If not, nothing is switched.
//  2. Reported() while inside: did it fail just now? Then the normal desktop comes back by itself.
//  3. Run()      a second process that brings the normal desktop back if the controller dies or freezes, or when
//  Ctrl+Alt+Shift+Q is pressed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Threading;
using System.Windows.Forms;

namespace SafeSpace
{
    static class Rescue
    {
        public const string Keys = "Ctrl+Alt+Shift+Q";
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetThreadDesktop(IntPtr h);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
        [StructLayout(LayoutKind.Sequential)]
        struct MSG
        {
            public IntPtr h;
            public uint m;
            public IntPtr w, l;
            public uint t;
            public int x, y;
        }

        [DllImport("user32.dll")]
        static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
        [DllImport("user32.dll")]
        static extern bool PostThreadMessage(uint t, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")]
        static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();
        [DllImport("dwmapi.dll")]
        static extern int DwmFlush();
        // Null when the screen looks healthy, otherwise what's wrong in plain words.
        public static string Trouble()
        {
            var t = new Thread(delegate ()
            {
                try
                {
                    DwmFlush();
                }
                catch
                {
                }
            });
            t.IsBackground = true;
            t.Start();
            if (!t.Join(3000))
                return "Windows isn't drawing the screen properly right now.";
            return Reported() ? "The part of Windows that draws the screen failed since this PC was last started."
                : null;
        }

        // Windows files a report when its screen drawing fails.
        public static bool Reported()
        {
            string wer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Microsoft\Windows\WER");
            return Failed(new[] { Path.Combine(wer, "ReportArchive"), Path.Combine(wer, "ReportQueue") },
                DateTime.UtcNow.AddMilliseconds(-(double)GetTickCount64()));
        }

        public static bool Failed(string[] folders, DateTime since)
        {
            foreach (var f in folders)
                try
                {
                    if (Directory.Exists(f)
                        && new DirectoryInfo(f).GetDirectories("*DWM*")
                        .Any(d => d.CreationTimeUtc > since || d.LastWriteTimeUtc > since))
                        return true;
                }
                catch
                {
                }

            return false;
        }

        public static EventWaitHandle Open(string kind, string id)
        {
            return EventWaitHandle.OpenExisting("Local\\SafeSpace." + kind + "." + id,
                EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize);
        }

        public static Process Start(string id, string desktop)
        {
            return Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                "--rescue " + id + " " + Process.GetCurrentProcess().Id + " " + desktop) { UseShellExecute = false });
        }

        static void Home(int seconds)
        {
            for (int i = 0; i < seconds * 5; i++)
            {
                if (Room.OnNormal())
                    return;
                Room.ShowNormal();
                Thread.Sleep(200);
            }
        }

        public static int Run(string[] a)
        {
            if (a.Length < 4)
                return 1;
            Process main;
            try
            {
                main = Process.GetProcessById(int.Parse(a[2]));
            }
            catch (ArgumentException)
            {
                Home(60);
                return 0;
            }

            IntPtr desk = Room.OpenDesktop(a[3], 0, false, 0x10000000);
            EventWaitHandle pulse = null, panic = null;
            try
            {
                pulse = Open("Pulse", a[1]);
                panic = Open("Panic", a[1]);
            }
            catch
            {
            }

            uint keys = 0;
            var k = new Thread(delegate ()
            {
                // The key combination only works on the desktop its thread belongs to, so this one lives on the private
                // desktop.
                if (desk == IntPtr.Zero || !SetThreadDesktop(desk))
                    return;
                Mon.TruePixels(); // so the sheet covers every monitor
                bool hot = RegisterHotKey(IntPtr.Zero, 1, 0x4007, 0x51);
                if (hot)
                    keys = GetCurrentThreadId();
                // This process outlives a bar that crashes, so the sheet that keeps recorders out is here too.
                Shade shade = null;
                try
                {
                    shade = new Shade();
                    shade.Show();
                }
                catch (Exception)
                {
                }

                if (hot)
                    try
                    {
                        using (var ready = Open("Keys", a[1]))
                            ready.Set();
                    }
                    catch
                    {
                    }

                MSG m;
                while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
                    if (m.m != 0x312 || m.h != IntPtr.Zero)
                    {
                        TranslateMessage(ref m);
                        try
                        {
                            DispatchMessage(ref m);
                        }
                        catch (Exception)
                        {
                        }
                    }
                    else
                    {
                        Room.ShowNormal();
                        if (panic != null)
                            panic.Set();
                    }
            });
            k.SetApartmentState(ApartmentState.STA);
            k.IsBackground = true;
            k.Start();
            int quiet = 0;
            while (true)
            {
                try
                {
                    if (main.WaitForExit(0))
                        break;
                    const int limit = 60;
                    bool alive = pulse != null && pulse.WaitOne(500);
                    if (pulse == null)
                        Thread.Sleep(500);
                    if (alive || pulse == null || (Room.InputDesktop() != a[3] && !Room.Lit("Away", a[1])))
                        quiet = 0; // only its own private desktop counts, also while it's minimized
                    else if (++quiet > limit)
                    {
                        Home(10);
                        main.Kill();
                        main.WaitForExit(5000);
                    } // the controller is frozen while the private desktop is on screen
                }
                catch (Exception)
                {
                    Thread.Sleep(300);
                }
            }

            Home(120);
            // The private desktop can't be reached any more, so nothing on it may keep running unseen. The bar asks its
            // apps to close first.
            if (desk != IntPtr.Zero)
            {
                int self = Process.GetCurrentProcess().Id;
                Func<List<int>> rest = () =>
                    Guard.Showing(desk).Where(p => p > 4 && p != self && Native.ImagePath(p) != null
                    && !System.Text.RegularExpressions.Regex.IsMatch(
                    Path.GetFileNameWithoutExtension(Native.ImagePath(p)), "^(csrss|dwm|winlogon|ctfmon)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 8000 && rest().Count > 0)
                    Thread.Sleep(200);
                foreach (var p in rest())
                    try
                    {
                        using (var x = Process.GetProcessById(p))
                            x.Kill();
                    }
                    catch
                    {
                    }

                Room.CloseDesktop(desk);
            }

            return 0;
        }
    }
}
