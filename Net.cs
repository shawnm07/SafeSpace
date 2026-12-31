// Cuts traffic while the private desktop is open, using the filter engine built into Windows. Needs admin rights.
// Internet and local traffic are separate choices. Both directions are always cut, for IPv4 and IPv6.
// The blocks live only as long as this program holds them: Windows removes them itself if SafeSpace closes, crashes or
// is ended.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

// Every Windows library SafeSpace calls comes from Windows' own folder, never from beside the exe.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
namespace SafeSpace
{
    class NetBlock : IDisposable
    {
        // added together. Others: everything except the private apps
        public const int Off = 0, Internet = 1, Local = 2, Both = 3, WholePc = 4, Others = 8;
        [StructLayout(LayoutKind.Sequential)]
        struct Blob
        {
            public int size;
            public IntPtr data;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Value
        {
            public int type;
            public IntPtr data;
        } // a number up to 32 bits, or a pointer

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Label
        {
            [MarshalAs(UnmanagedType.LPWStr)]
            public string name, about;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Session
        {
            public Guid key;
            public Label label;
            public int flags, wait, pid;
            public IntPtr sid, user;
            public int kernel;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SubLayer
        {
            public Guid key;
            public Label label;
            public int flags;
            public IntPtr provider;
            public Blob data;
            public ushort weight;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Condition
        {
            public Guid field;
            public int match;
            public Value value;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Act
        {
            public int type;
            public Guid filter;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Filter
        {
            public Guid key;
            public Label label;
            public int flags;
            public IntPtr provider;
            public Blob data;
            public Guid layer, sublayer;
            public Value weight;
            public int count;
            public IntPtr conditions;
            public Act action;
            public ulong context0, context1;
            public IntPtr reserved;
            public ulong id;
            public Value effective;
        }

        [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)]
        static extern uint FwpmEngineOpen0(string server, int auth, IntPtr identity, ref Session s, out IntPtr engine);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmEngineClose0(IntPtr e);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmTransactionBegin0(IntPtr e, int flags);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmTransactionCommit0(IntPtr e);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmTransactionAbort0(IntPtr e);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmSubLayerAdd0(IntPtr e, ref SubLayer s, IntPtr sd);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmFilterAdd0(IntPtr e, ref Filter f, IntPtr sd, out ulong id);
        [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)]
        static extern uint FwpmGetAppIdFromFileName0(string file, out IntPtr blob);
        [DllImport("fwpuclnt.dll")]
        static extern void FwpmFreeMemory0(ref IntPtr p);
        // Outgoing and incoming. IPv4 first, then IPv6.
        static readonly Guid[] V4 =
        {
            new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82"),
            new Guid("e1cd9fe7-f4b5-4273-96c0-592e487b8650")
        }, V6 =
        {
            new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4"),
            new Guid("a3b42c97-9f04-4672-b87e-cee9c483257f")
        };
        // Traffic this PC passes on for others, such as virtual machines.
        static readonly Guid[] Passing =
        {
            new Guid("a82acc24-4ee1-4ee1-b465-fd1d25cb10a4"),
            new Guid("7b964818-19c7-493a-b71f-832c3684d28c")
        };
        static readonly Guid AppId = new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971"),
            Flags = new Guid("632ce23b-5167-435c-86d7-e903684aa80c"),
            Address = new Guid("b235ae9a-1d64-49b8-a44c-5ff3d9095045"),
            Port = new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b"),
            Protocol = new Guid("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7"),
            User = new Guid("af043a0a-b34d-4f86-979c-c90371af6e66");
        const int UInt8 = 1, UInt16 = 2, UInt32 = 3, BlobType = 12, RulesType = 14, V4Mask = 0x100, V6Mask = 0x101,
            Equal = 0, NoneSet = 8, Loopback = 1, Block_ = 0x1001, Permit_ = 0x1002, HardBlock = 8;
        // which rule wins when several fit
        const int Low = 5, Exception_ = 10, Narrow = 11, Marked = 12, Service = 13, Top = 15;
        IntPtr engine;
        readonly int mode;
        readonly Guid sub = Guid.NewGuid();
        readonly HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly object gate = new object ();
        bool all;
        readonly List<IntPtr> held = new List<IntPtr>();
        readonly List<Condition> near4 = new List<Condition>(), near6 = new List<Condition>();
        static void Ok(uint r, string what)
        {
            if (r != 0)
                throw new InvalidOperationException(what + " 0x" + r.ToString("X"));
        }

        public NetBlock(int mode)
        {
            this.mode = mode = Clean(mode);
            var s = new Session
            {
                flags = 1,
                wait = 5000,
                label = new Label
                {
                    name = "SafeSpace",
                    about = "Private desktop"
                }
            }; // 1: removed by Windows when this program is gone
            Ok(FwpmEngineOpen0(null, 10, IntPtr.Zero, ref s, out engine), "open");
            try
            {
                var l = new SubLayer
                {
                    key = sub,
                    label = s.label,
                    weight = 0xFFFF
                };
                Ok(FwpmSubLayerAdd0(engine, ref l, IntPtr.Zero), "layer");
                foreach (var n in Nearby())
                    (n.Key.AddressFamily == AddressFamily.InterNetwork ? near4 : near6).Add(Range(n.Key, n.Value));
                if ((mode & Others) != 0)
                    Together(OnlyPrivate);
                else if ((mode & WholePc) != 0)
                    Together(delegate
                    {
                        Rules(new List<Condition>(), true);
                    });
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // "Local" is this PC, the networks it's plugged into and every address range reserved for private use. All else
        // is the internet.
        public static List<KeyValuePair<IPAddress, int>> Nearby()
        {
            var r = new List<KeyValuePair<IPAddress, int>>();
            foreach (var x in ("0.0.0.0/8 10.0.0.0/8 100.64.0.0/10 127.0.0.0/8 169.254.0.0/16 172.16.0.0/12 "
                + "192.168.0.0/16 224.0.0.0/4 255.255.255.255/32 ::1/128 fc00::/7 fe80::/10 ff00::/8").Split(' '))
            {
                var p = x.Split('/');
                r.Add(new KeyValuePair<IPAddress, int>(IPAddress.Parse(p[0]), int.Parse(p[1])));
            }

            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up))
                    foreach (var u in n.GetIPProperties().UnicastAddresses)
                    {
                        int len = u.PrefixLength;
                        bool v4 = u.Address.AddressFamily == AddressFamily.InterNetwork;
                        if (len < (v4 ? 16 : 48))
                            continue; // an implausibly large "network" would make the internet look local
                        r.Add(new KeyValuePair<IPAddress, int>(new IPAddress(u.Address.GetAddressBytes()), len));
                    }
            }
            catch (Exception)
            {
            }

            return r;
        }

        IntPtr Hold(int size)
        {
            var p = Marshal.AllocHGlobal(size);
            held.Add(p);
            return p;
        }

        Condition Range(IPAddress ip, int len)
        {
            var b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                uint m = len == 0 ? 0 : 0xFFFFFFFF << (32 - len),
                    n = ((uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3]) & m;
                var p = Hold(8);
                Marshal.WriteInt32(p, unchecked((int)n));
                Marshal.WriteInt32(p, 4, unchecked((int)m));
                return new Condition
                {
                    field = Address,
                    match = Equal,
                    value = new Value
                    {
                        type = V4Mask,
                        data = p
                    }
                };
            }

            for (int i = 0; i < 16; i++)
            {
                int keep = Math.Max(0, Math.Min(8, len - i * 8));
                b[i] &= (byte)(0xFF << (8 - keep));
            }

            var q = Hold(17);
            Marshal.Copy(b, 0, q, 16);
            Marshal.WriteByte(q, 16, (byte)len);
            return new Condition
            {
                field = Address,
                match = Equal,
                value = new Value
                {
                    type = V6Mask,
                    data = q
                }
            };
        }

        // Conditions on the same thing mean "any of these", different things mean "all of these".
        void Add(Guid layer, int action, int weight, IEnumerable<Condition> conditions)
        {
            var c = conditions.ToList();
            int size = Marshal.SizeOf(typeof(Condition));
            IntPtr mem = c.Count == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(size * c.Count);
            try
            {
                for (int i = 0; i < c.Count; i++)
                    Marshal.StructureToPtr(c[i], (IntPtr)(mem.ToInt64() + i * size), false);
                var f = new Filter
                {
                    label = new Label
                    {
                        name = "SafeSpace",
                        about = ""
                    },
                    flags = action == Block_ ? HardBlock : 0,
                    layer = layer,
                    sublayer = sub,
                    weight = new Value
                    {
                        type = UInt8,
                        data = (IntPtr)weight
                    },
                    count = c.Count,
                    conditions = mem,
                    action = new Act
                    {
                        type = action
                    }
                };
                ulong id;
                Ok(FwpmFilterAdd0(engine, ref f, IntPtr.Zero, out id), "filter");
            }
            finally
            {
                if (mem != IntPtr.Zero)
                    Marshal.FreeHGlobal(mem);
            }
        }

        // All or nothing, so a half-made block never counts as a block.
        void Together(Action add)
        {
            Ok(FwpmTransactionBegin0(engine, 0), "begin");
            try
            {
                add();
                Ok(FwpmTransactionCommit0(engine), "commit");
            }
            catch
            {
                FwpmTransactionAbort0(engine);
                throw;
            }
        }

        static Condition NotSelf
        {
            get
            {
                return new Condition
                {
                    field = Flags,
                    match = NoneSet,
                    value = new Value
                    {
                        type = UInt32,
                        data = (IntPtr)Loopback
                    }
                };
            }
        }

        void Rules(List<Condition> who, bool pc)
        {
            var to = new List<Condition>(who);
            if (pc)
                to.Add(NotSelf); // programs on this PC still talk to each other when the whole PC is cut
            foreach (var set in new[]
            {
                new
                {
                    layers = V4,
                    near = near4,
                    six = false
                },
                new
                {
                    layers = V6,
                    near = near6,
                    six = true
                }
            }

            )
                foreach (var l in set.layers)
                {
                    if ((mode & Both) == Both)
                    {
                        Add(l, Block_, Low, to);
                        continue;
                    }

                    if ((mode & Internet) != 0)
                    {
                        Add(l, Permit_, Exception_, who.Concat(set.near));
                        Add(l, Block_, Low, to);
                        continue;
                    }

                    Add(l, Block_, Low, to.Concat(set.near));
                    if (!pc)
                        continue;
                    // The router usually looks up website names and hands out this PC's address. Without those the
                    // internet would stop too.
                    Add(l, Permit_, Exception_,
                        new[] { 53, 67, 546, 547 }.Select(p =>
                        new Condition { field = Port, match = Equal,
                        value = new Value { type = UInt16, data = (IntPtr)p } }));
                    if (set.six)
                        Add(l, Permit_, Exception_,
                            new[] { new Condition { field = Protocol, match = Equal,
                            value = new Value { type = UInt8, data = (IntPtr)58 } } });
                }

            if (pc)
                foreach (var l in Passing)
                    Add(l, Block_, Low, new Condition[0]);
        }

        // Blocking the private apps' internet and keeping only them online can't both be meant. The stricter one wins.
        public static int Clean(int mode)
        {
            if ((mode & Others) != 0 && (mode & Internet) != 0)
                mode = (mode & ~Others) | WholePc;
            if ((mode & Others) != 0)
                mode &= ~WholePc;
            return (mode & (Both | Others)) == 0 ? Off : mode;
        }

        // ---------- only the private apps stay online ----------
        // Private apps carry a mark: the "LOCAL" group, which every program of a signed-in user has, is switched off
        // for them (see Room.LimitedToken).
        // So the same browser can be online on the private desktop and offline on the normal one.
        public const string MarkSid = "S-1-2-0";
        static readonly string Me = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, int version, out IntPtr sd,
            out int size);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr p);
        Condition Whose(string owner, params string[] allowed)
        {
            IntPtr sd;
            int size;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor("O:" + owner + "G:" + owner + "D:"
                + string.Concat(allowed.Select(a => "(A;;CC;;;" + a + ")")), 1, out sd, out size))
                throw new InvalidOperationException("whose");
            var copy = Hold(size);
            var raw = new byte[size];
            Marshal.Copy(sd, raw, 0, size);
            Marshal.Copy(raw, 0, copy, size);
            LocalFree(sd);
            var blob = Hold(Marshal.SizeOf(typeof(Blob)));
            Marshal.StructureToPtr(new Blob { size = size, data = copy }, blob, false);
            return new Condition
            {
                field = User,
                match = Equal,
                value = new Value
                {
                    type = RulesType,
                    data = blob
                }
            };
        }

        void OnlyPrivate()
        {
            var normal = Whose("BA", MarkSid, "BA"); // has the mark's group switched on, or admin rights
            var services = new List<string>();
            foreach (var n in new[]
            {
                "Dnscache",
                "Dhcp"
            }

            )
                try
                {
                    services.Add(new System.Security.Principal.NTAccount("NT SERVICE",
                        n).Translate(typeof(System.Security.Principal.SecurityIdentifier)).Value);
                }
                catch (Exception)
                {
                }

            foreach (var six in new[]
            {
                false,
                true
            }

            )
                foreach (var l in six ? V6 : V4)
                {
                    Add(l, Block_, Low, new[] { NotSelf });
                    Add(l, Block_, Marked, new[] { NotSelf, normal });
                    // Windows' own name lookup and address services, and the messages IPv6 needs to work at all on the
                    // local network.
                    if (services.Count > 0)
                        Add(l, Permit_, Service, new[] { Whose("BA", services.ToArray()) });
                    if (six)
                        Add(l, Permit_, Service,
                            new[] { new Condition { field = Protocol, match = Equal,
                            value = new Value { type = UInt8, data = (IntPtr)58 } } }.Concat(near6));
                }

            foreach (var l in Passing)
                Add(l, Block_, Low, new Condition[0]);
        }

        void Allow(Condition app)
        {
            var mine = Whose(Me, Me);
            foreach (var six in new[]
            {
                false,
                true
            }

            )
                foreach (var l in six ? V6 : V4)
                {
                    Add(l, Permit_, Exception_, new[] { app, mine });
                    if ((mode & Local) != 0)
                        Add(l, Block_, Narrow, new[] { app, mine }.Concat(six ? near6 : near4));
                }
        }

        // After a threat: everything on this PC, whatever was chosen.
        public void BlockPc()
        {
            lock (gate)
            {
                if (all || engine == IntPtr.Zero)
                    return;
                Together(delegate
                {
                    foreach (var l in V4.Concat(V6))
                        Add(l, Block_, Top, new[] { NotSelf });
                    foreach (var l in Passing)
                        Add(l, Block_, Top, new Condition[0]);
                });
                all = true;
            }
        }

        // One private program: cut off, or let through when only private apps stay online. Local traffic includes
        // talking to other programs on
        // this PC, which could pass things on. SafeSpace itself never needs to be online.
        public void Apply(string path)
        {
            if (path == null || ((mode & Others) != 0
                && string.Equals(path, Drive.Exe, StringComparison.OrdinalIgnoreCase)))
                return;
            lock (gate)
            {
                if (engine == IntPtr.Zero || done.Contains(path))
                    return;
                IntPtr id = IntPtr.Zero;
                try
                {
                    Ok(FwpmGetAppIdFromFileName0(path, out id), "name");
                    var app = new Condition
                    {
                        field = AppId,
                        match = Equal,
                        value = new Value
                        {
                            type = BlobType,
                            data = id
                        }
                    };
                    Together(delegate
                    {
                        if ((mode & Others) != 0)
                            Allow(app);
                        else
                            Rules(new List<Condition> { app }, false);
                    });
                    done.Add(path);
                    failed.Remove(path);
                }
                catch (InvalidOperationException)
                {
                    failed.Add(path);
                }
                finally
                {
                    if (id != IntPtr.Zero)
                        FwpmFreeMemory0(ref id);
                }
            }
        }

        public List<string> Failed
        {
            get
            {
                lock (gate)
                    return failed.Select(System.IO.Path.GetFileNameWithoutExtension).ToList();
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (engine != IntPtr.Zero)
                    FwpmEngineClose0(engine);
                engine = IntPtr.Zero;
                foreach (var p in held)
                    Marshal.FreeHGlobal(p);
                held.Clear();
            }
        }

        // ---------- words ----------
        public static string Short(int cut)
        {
            return (cut & Others) != 0 ? "Only private apps online"
                : ((cut & Both) == Both ? "Offline" : (cut & Internet) != 0 ? "No internet" : "No local network")
                + ((cut & WholePc) != 0 ? ": whole PC" : ": private apps");
        }

        public static string Text(int cut)
        {
            if ((cut & Others) != 0)
                return "While the private desktop is open, only apps you open there can use the internet"
                    + ((cut & Local) != 0 ? ", and they can't reach your home network or other programs on this PC"
                    : "") + (". Everything on your normal desktop is offline, even while the private desktop is "
                    + "minimized. Calls, downloads or sync may pause.\n\nWindows still looks up website names for "
                    + "other programs. Malware made to get around SafeSpace could still get online.");
            string what = (cut & Both) == Both ? "the internet, your home network or other programs on this PC"
                : (cut & Internet) != 0 ? "the internet" : "other programs on this PC or devices on your home network";
            bool pc = (cut & WholePc) != 0;
            return (pc ? "Until you leave, nothing on this PC can reach "
                + ((cut & Both) == Both ? "the internet or your home network" : (cut & Internet) != 0 ? "the internet"
                : "devices on your home network") + (", or be reached from there. Calls, downloads or sync may "
                + "pause.\n\nApps on the private desktop can't reach ") + what + "."
                : "Apps opened here can't reach " + what
                + ", or be reached from there. A copy of the same app on your normal desktop is blocked too.")
                + ((cut & Both) == Internet
                ? "\n\nLocal traffic still works, so another device or program could pass things on."
                : (cut & Both) == Local ? "\n\nThe internet still works." : "")
                + (pc ? ""
                : "\n\nWindows still looks up website names for apps, which can reveal a name but not your files.");
        }
    }
}
