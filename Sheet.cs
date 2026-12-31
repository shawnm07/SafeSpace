// Opens .xlsx workbooks read-only without Excel, including ones locked with an Excel password.
// Everything happens in memory: no temporary files, no internet, no macros, no links followed, nothing saved.
// Built into SafeSpace, and also built alone as Tools\SheetViewer.exe (see build-viewer.cmd).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using System.Xml;

namespace SafeSpace
{
    class WrongPassword : Exception
    {
        public WrongPassword() : base("That password doesn't open this workbook.")
        {
        }
    }

    // The container Office uses for locked files (a small file system inside one file).
    class Compound
    {
        readonly byte[] d;
        readonly int sector, mini, cutoff;
        readonly List<int> fat = new List<int>(), miniFat = new List<int>();
        byte[] miniData;
        readonly Dictionary<string, int[]> files = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        public static bool Is(byte[] b)
        {
            return b.Length > 512 && BitConverter.ToUInt64(b, 0) == 0xE11AB1A1E011CFD0;
        }

        int I(int at)
        {
            return BitConverter.ToInt32(d, at);
        }

        int At(int s)
        {
            long p = ((long)s + 1) * sector;
            if (s < 0 || p + 1 > d.Length)
                throw new InvalidDataException("This file is damaged.");
            return (int)p;
        }

        public Compound(byte[] b)
        {
            d = b;
            sector = 1 << BitConverter.ToUInt16(d, 30);
            mini = 1 << BitConverter.ToUInt16(d, 32);
            cutoff = I(56);
            if (sector != 512 && sector != 4096 || mini != 64)
                throw new InvalidDataException("This file is damaged.");
            var difat = new List<int>();
            for (int i = 0; i < 109; i++)
                difat.Add(I(76 + 4 * i));
            int next = I(68), guard = 0;
            while (next >= 0)
            {
                if (guard++ > d.Length / sector)
                    throw new InvalidDataException("This file is damaged.");
                int a = At(next);
                for (int i = 0; i < sector / 4 - 1; i++)
                    difat.Add(I(a + 4 * i));
                next = I(a + sector - 4);
            }

            var once = new HashSet<int>();
            foreach (int s in difat.Where(x => x >= 0))
            {
                if (!once.Add(s))
                    throw new InvalidDataException("This file is damaged.");
                int a = At(s);
                for (int i = 0; i < sector / 4 && a + 4 * i + 4 <= d.Length; i++)
                    fat.Add(I(a + 4 * i));
            }

            byte[] dir = Chain(I(48), -1), mf = I(60) >= 0 ? Chain(I(60), -1) : new byte[0];
            for (int i = 0; i + 4 <= mf.Length; i += 4)
                miniFat.Add(BitConverter.ToInt32(mf, i));
            for (int i = 0; i + 128 <= dir.Length; i += 128)
            {
                int n = BitConverter.ToUInt16(dir, i + 64), kind = dir[i + 66];
                if (n < 2 || n > 64)
                    continue;
                int start = BitConverter.ToInt32(dir, i + 116);
                long size = BitConverter.ToInt64(dir, i + 120);
                if (sector == 512)
                    size &= 0xFFFFFFFF;
                if (size > d.Length)
                    throw new InvalidDataException("This file is damaged.");
                if (kind == 5)
                    miniData = start >= 0 ? Chain(start, size) : new byte[0];
                else if (kind == 2)
                    files[Encoding.Unicode.GetString(dir, i, n - 2)] = new[]
                    {
                        start,
                        (int)size
                    };
            }
        }

        byte[] Chain(int s, long size)
        {
            var m = new MemoryStream();
            int guard = 0;
            while (s >= 0 && s < fat.Count && guard++ <= fat.Count && (size < 0 || m.Length < size))
            {
                if (m.Length > d.Length)
                    throw new InvalidDataException("This file is damaged.");
                int a = At(s);
                m.Write(d, a, Math.Min(sector, d.Length - a));
                s = fat[s];
            }

            if (size >= 0)
            {
                if (m.Length < size)
                    throw new InvalidDataException("This file is incomplete.");
                m.SetLength(size);
            }

            return m.ToArray();
        }

        public byte[] Read(string name)
        {
            int[] f;
            if (!files.TryGetValue(name, out f))
                return null;
            if (f[1] >= cutoff)
                return Chain(f[0], f[1]);
            var m = new MemoryStream();
            int s = f[0], guard = 0;
            while (s >= 0 && s < miniFat.Count && guard++ <= miniFat.Count && m.Length < f[1])
            {
                m.Write(miniData, s * mini, Math.Min(mini, miniData.Length - s * mini));
                s = miniFat[s];
            }

            if (m.Length < f[1])
                throw new InvalidDataException("This file is incomplete.");
            m.SetLength(f[1]);
            return m.ToArray();
        }
    }

    // Office's own password encryption ("agile", used by Excel 2010 and later). Published by Microsoft as MS-OFFCRYPTO.
    static class Locked
    {
        static HashAlgorithm Hash(string n)
        {
            switch (n)
            {
                case "SHA512":
                    return new SHA512Cng();
                case "SHA384":
                    return new SHA384Cng();
                case "SHA256":
                    return new SHA256Cng();
                case "SHA1":
                    return new SHA1Cng();
            }

            throw new NotSupportedException("This workbook uses a kind of lock the viewer doesn't know.");
        }

        static byte[] Join(byte[] a, byte[] b)
        {
            var r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        static byte[] Fit(byte[] a, int n)
        {
            var r = new byte[n];
            for (int i = 0; i < n; i++)
                r[i] = i < a.Length ? a[i] : (byte)0x36;
            return r;
        }

        static byte[] Aes(byte[] key, byte[] iv, byte[] data, int from, int count)
        {
            using (var a = new AesCryptoServiceProvider
            {
                Mode = CipherMode.CBC,
                Padding = PaddingMode.None,
                KeySize = key.Length * 8,
                Key = key,
                IV = iv
            }

            )
            using (var t = a.CreateDecryptor())
                return t.TransformFinalBlock(data, from, count);
        }

        static bool Same(byte[] a, byte[] b, int n)
        {
            if (a.Length < n || b.Length < n)
                return false;
            int x = 0;
            for (int i = 0; i < n; i++)
                x |= a[i] ^ b[i];
            return x == 0;
        }

        static bool Bits(int n)
        {
            return n == 128 || n == 192 || n == 256;
        }

        static byte[] B(XmlElement e, string n)
        {
            return Convert.FromBase64String(e.GetAttribute(n));
        }

        public static byte[] Open(byte[] file, string password)
        {
            var box = new Compound(file);
            byte[] info = box.Read("EncryptionInfo"), pack = box.Read("EncryptedPackage");
            if (info == null || pack == null)
                throw new NotSupportedException(
                    "This is an older .xls file or another kind of document. In Excel, save it as .xlsx.");
            if (BitConverter.ToUInt16(info, 0) != 4 || BitConverter.ToUInt16(info, 2) != 4)
                throw new NotSupportedException(
                    "This workbook has an older kind of lock. In Excel, save it again as .xlsx with a password.");
            var x = Book.Xml(new MemoryStream(info, 8, info.Length - 8));
            var data = (XmlElement)x.GetElementsByTagName("keyData", "*")[0];
            var pw = x.GetElementsByTagName("encryptedKey", "*").OfType<XmlElement>()
                .FirstOrDefault(e => e.HasAttribute("spinCount"));
            if (pw == null || data == null || data.GetAttribute("cipherAlgorithm") != "AES"
                || data.GetAttribute("cipherChaining") != "ChainingModeCBC"
                || pw.GetAttribute("cipherAlgorithm") != "AES"
                || pw.GetAttribute("cipherChaining") != "ChainingModeCBC")
                throw new NotSupportedException("This workbook uses a kind of lock the viewer doesn't know.");
            int spin = int.Parse(pw.GetAttribute("spinCount"), CultureInfo.InvariantCulture),
                bits = int.Parse(pw.GetAttribute("keyBits"), CultureInfo.InvariantCulture);
            if (spin > 2000000)
                throw new NotSupportedException(
                    "This workbook's lock takes too long for the viewer. Open it in Excel.");
            if (spin < 0 || !Bits(bits) || !Bits(int.Parse(data.GetAttribute("keyBits"), CultureInfo.InvariantCulture)))
                throw new InvalidDataException("This file is damaged.");
            byte[] salt = B(pw, "saltValue"), key;
            using (var h = Hash(pw.GetAttribute("hashAlgorithm")))
            {
                byte[] secret = Encoding.Unicode.GetBytes(password), first = Join(salt, secret),
                    v = h.ComputeHash(first), turn = new byte[4 + v.Length];
                Array.Clear(secret, 0, secret.Length);
                Array.Clear(first, 0, first.Length);
                for (int i = 0; i < spin; i++)
                {
                    turn[0] = (byte)i;
                    turn[1] = (byte)(i >> 8);
                    turn[2] = (byte)(i >> 16);
                    turn[3] = (byte)(i >> 24);
                    Buffer.BlockCopy(v, 0, turn, 4, v.Length);
                    v = h.ComputeHash(turn);
                }

                Func<byte[], string, byte[]> part = (block, name) =>
                {
                    var c = B(pw, name);
                    return Aes(Fit(h.ComputeHash(Join(v, block)), bits / 8), Fit(salt, 16), c, 0, c.Length);
                };
                byte[] test = part(new byte[] { 0xfe, 0xa7, 0xd2, 0x76, 0x3b, 0x4b, 0x9e, 0x79 },
                    "encryptedVerifierHashInput"),
                    want = part(new byte[] { 0xd7, 0xaa, 0x0f, 0x6d, 0x30, 0x61, 0x34, 0x4e },
                    "encryptedVerifierHashValue");
                var got = h.ComputeHash(test, 0, int.Parse(pw.GetAttribute("saltSize"), CultureInfo.InvariantCulture));
                if (!Same(got, want, got.Length))
                    throw new WrongPassword();
                key = Fit(part(new byte[] { 0x14, 0x6e, 0x0b, 0xe7, 0xab, 0xac, 0xd0, 0xd6 }, "encryptedKeyValue"),
                    int.Parse(data.GetAttribute("keyBits"), CultureInfo.InvariantCulture) / 8);
                Array.Clear(v, 0, v.Length);
                Array.Clear(turn, 0, turn.Length);
            }

            using (var h = Hash(data.GetAttribute("hashAlgorithm")))
            {
                byte[] ds = B(data, "saltValue");
                var whole = (XmlElement)x.GetElementsByTagName("dataIntegrity", "*")[0];
                Func<byte[], byte[]> iv = b => Fit(h.ComputeHash(Join(ds, b)), 16);
                // Excel always writes this seal. Without it, nobody could tell whether the file was altered, so a
                // missing one counts as altered.
                if (whole == null)
                    throw new InvalidDataException("This workbook's tamper seal is missing, so it may have been "
                        + "changed after it was locked. Use another copy.");
                {
                    byte[] ck = B(whole, "encryptedHmacKey"), cv = B(whole, "encryptedHmacValue"),
                        hk = Fit(Aes(key, iv(new byte[] { 0x5f, 0xb2, 0xad, 0x01, 0x0c, 0xb9, 0xe1, 0xf6 }), ck, 0,
                        ck.Length), h.HashSize / 8),
                        hv = Aes(key, iv(new byte[] { 0xa0, 0x67, 0x7f, 0x02, 0xb2, 0x2c, 0x84, 0x33 }), cv,
                        0, cv.Length);
                    using (var mac = HMAC.Create("HMAC" + data.GetAttribute("hashAlgorithm")))
                    {
                        mac.Key = hk;
                        if (!Same(mac.ComputeHash(pack), hv, h.HashSize / 8))
                            throw new InvalidDataException(
                                "This workbook was changed or damaged after it was locked. Use another copy.");
                    }
                }

                long size = BitConverter.ToInt64(pack, 0);
                if (size < 0 || size > pack.Length - 8)
                    throw new InvalidDataException("This file is damaged.");
                var res = new byte[size];
                int done = 0;
                for (int i = 0; done < size; i++)
                {
                    int at = 8 + i * 4096, n = Math.Min(4096, (pack.Length - at) / 16 * 16);
                    if (n <= 0)
                        throw new InvalidDataException("This file is incomplete.");
                    var p = Aes(key, iv(BitConverter.GetBytes(i)), pack, at, n);
                    int take = (int)Math.Min(p.Length, size - done);
                    Buffer.BlockCopy(p, 0, res, done, take);
                    done += take;
                    Array.Clear(p, 0, p.Length);
                }

                Array.Clear(key, 0, key.Length);
                return res;
            }
        }
    }

    class Page
    {
        public string Name;
        public bool Hidden;
        public int Rows, Cols;
        public readonly Dictionary<long, Cell> Cells = new Dictionary<long, Cell>();
        public readonly Dictionary<int, float> Heights = new Dictionary<int, float>();
        public readonly Dictionary<int, float> Widths = new Dictionary<int, float>();
        public float Wide = 8.43f + 0.71f, High = 15;
        public readonly List<Rectangle> Merged = new List<Rectangle>();
        public readonly Dictionary<long, Rectangle> Starts = new Dictionary<long, Rectangle>();
        public readonly HashSet<long> Under = new HashSet<long>();
        public bool Lines = true, Drawn;
        public int FreezeRows, FreezeCols;
        public readonly List<Table> Tables = new List<Table>();
        public List<Rule> Rules = new List<Rule>();
        public readonly Dictionary<int, Style_> ColStyles = new Dictionary<int, Style_>(),
            RowStyles = new Dictionary<int, Style_>();
        public readonly HashSet<int> Grow = new HashSet<int>();
        public Style_ Plain = new Style_();
        public Color? Tab;
        public int AtRow, AtCol;
        public long Work;
        readonly Dictionary<long, Seen> seen = new Dictionary<long, Seen>();
        public static long Key(int r, int c)
        {
            return (long)r << 20 | (uint)c;
        }

        public Cell this[int r, int c]
        {
            get
            {
                Cell v;
                return Cells.TryGetValue(Key(r, c), out v) ? v : null;
            }
        }

        public void Clear()
        {
            Cells.Clear();
            seen.Clear();
            Rules.Clear();
        }

        // Puts together what one cell looks like: its table first, then its own style, then conditional formatting on
        // top.
        public Seen Look(int r, int c)
        {
            long k = Key(r, c);
            Seen o;
            if (seen.TryGetValue(k, out o))
                return o;
            if (seen.Count > 200000)
                seen.Clear();
            var v = this[r, c];
            Style_ st = v != null ? v.Style : null;
            if (st == null && !RowStyles.TryGetValue(r, out st) && !ColStyles.TryGetValue(c, out st))
                st = Plain;
            o = new Seen
            {
                Style = st
            };
            foreach (var t in Tables)
            {
                if (!t.At.Contains(c, r))
                    continue;
                if (t.Filter && t.Heads > 0 && r == t.At.Y && !t.NoButton.Contains(c - t.At.X))
                    o.Filter = true;
                var w = t.Look(r, c);
                if (w == null)
                    continue;
                var s = st.Copy();
                if (s.Fill == null)
                    s.Fill = w.Fill;
                if (!s.OwnInk)
                    s.Ink = w.Ink ?? s.Ink;
                s.Bold |= w.Bold == true;
                s.Italic |= w.Italic == true;
                s.Under |= w.Under == true;
                s.Strike |= w.Strike == true;
                o.Style = s;
                o.L = w.L;
                o.T = w.T;
                o.R = w.R;
                o.B = w.B;
            }

            o.L = st.L ?? o.L;
            o.T = st.T ?? o.T;
            o.R = st.R ?? o.R;
            o.B = st.B ?? o.B;
            Coat all = null;
            AtRow = r;
            AtCol = c;
            foreach (var x in Rules)
            {
                if (x.Dead || !x.Covers(r, c))
                    continue;
                bool yes;
                try
                {
                    yes = x.Try(this, r, c, v, o);
                }
                catch (OutOfMemoryException)
                {
                    throw;
                }
                catch (Exception)
                {
                    x.Dead = true;
                    continue;
                } // a rule it can't work out is left out, never guessed

                if (!yes)
                    continue;
                if (x.Kind == "colorScale")
                {
                    if (all == null || all.Fill == null)
                        all = new Coat
                        {
                            Fill = o.Style.Fill
                        }.Over(all);
                }
                else if (x.Look != null)
                    all = new Coat().Over(x.Look).Over(all);
                if (x.Stop)
                    break;
            }

            if (all != null)
            {
                var s = o.Style.Copy();
                if (all.Fill != null)
                {
                    s.Fill = all.Fill;
                    s.Fill2 = null;
                }

                s.Ink = all.Ink ?? s.Ink;
                s.OwnInk |= all.Ink != null;
                s.Bold = all.Bold ?? s.Bold;
                s.Italic = all.Italic ?? s.Italic;
                s.Under = all.Under ?? s.Under;
                s.Strike = all.Strike ?? s.Strike;
                o.Style = s;
                o.Inked = all.Ink != null;
                o.L = all.L ?? o.L;
                o.T = all.T ?? o.T;
                o.R = all.R ?? o.R;
                o.B = all.B ?? o.B;
            }

            seen[k] = o;
            return o;
        }
    }

    // Reads the parts of an .xlsx that matter for looking at it: sections, text, saved results of formulas, colours and
    // sizes.
    class Book
    {
        public readonly List<Page> Pages = new List<Page>();
        readonly List<Said> shared = new List<Said>();
        readonly List<Coat> coats = new List<Coat>();
        readonly Dictionary<string, Design_> designs = new Dictionary<string, Design_>();
        readonly List<Style_> styles = new List<Style_>();
        readonly List<Color> theme = new List<Color>();
        bool from1904;
        const long Most = 150L * 1024 * 1024;
        const int Sheets = 255, Text_ = 32767, Rows_ = 1048576, Cols_ = 16384; // the last three are Excel's own limits
        long read;
        const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XmlReaderSettings Strict = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CloseInput = false
        };
        public static XmlDocument Xml(MemoryStream s)
        {
            // Real workbooks are never deeply nested. A hostile one could be, and that would end the program on the
            // spot.
            long parts = 0;
            using (var r = XmlReader.Create(s, Strict))
                while (r.Read())
                {
                    if (r.Depth > 64)
                        throw new InvalidDataException("This file is damaged.");
                    if (r.NodeType == XmlNodeType.Element && (parts += 1 + r.AttributeCount) > 6000000)
                        throw new InvalidDataException("This workbook is too big for the viewer.");
                }

            s.Position = 0;
            var d = new XmlDocument
            {
                XmlResolver = null,
                PreserveWhitespace = true
            };
            using (var r = XmlReader.Create(s, Strict))
                d.Load(r);
            return d;
        }

        static IEnumerable<XmlElement> Kids(XmlNode n, string name)
        {
            return n == null ? Enumerable.Empty<XmlElement>()
                : n.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == name);
        }

        static XmlElement Kid(XmlNode n, string name)
        {
            return Kids(n, name).FirstOrDefault();
        }

        static bool On(XmlElement e)
        {
            return e != null && e.GetAttribute("val") != "0" && e.GetAttribute("val") != "false"
                && e.GetAttribute("val") != "none";
        }

        static double D(string s, double or)
        {
            double v;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v)
                && !double.IsInfinity(v) ? v : or;
        }

        static float Fit(double v, double or, double most)
        {
            return (float)(double.IsNaN(v) || v < 0 ? or : Math.Min(v, most));
        }

        static string Cut(string t)
        {
            return t.Length > Text_ ? t.Substring(0, Text_) : t;
        }

        static int N(string s, int or)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : or;
        }

        public static Book Open(string file, string password)
        {
            byte[] b;
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (f.Length > 200L * 1024 * 1024)
                    throw new InvalidDataException("This workbook is too big for the viewer (over 200 MB).");
                b = new byte[f.Length];
                int at = 0, n;
                while (at < b.Length && (n = f.Read(b, at, b.Length - at)) > 0)
                    at += n;
            }

            try
            {
                return new Book(b, password);
            }
            catch (XmlException)
            {
                throw new InvalidDataException("This file is damaged.");
            }
            catch (FormatException)
            {
                throw new InvalidDataException("This file is damaged.");
            }
            catch (OverflowException)
            {
                throw new InvalidDataException("This file is damaged.");
            }
            catch (CryptographicException)
            {
                throw new InvalidDataException("This file is damaged.");
            }
            catch (ArgumentException)
            {
                throw new InvalidDataException("This file is damaged.");
            }
        }

        public static bool NeedsPassword(string file)
        {
            var b = new byte[8];
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return f.Read(b, 0, 8) == 8 && BitConverter.ToUInt64(b, 0) == 0xE11AB1A1E011CFD0;
        }

        byte[] Part(ZipArchive z, string name)
        {
            name = name.TrimStart('/');
            var e = z.Entries.FirstOrDefault(x =>
                x.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));
            if (e == null)
                return null;
            var m = new MemoryStream();
            var buf = new byte[81920];
            int n;
            using (var s = e.Open())
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if ((read += n) > Most)
                        throw new InvalidDataException("This workbook is too big for the viewer.");
                    m.Write(buf, 0, n);
                }

            return m.ToArray();
        }

        Book(byte[] b, string password)
        {
            bool locked = Compound.Is(b);
            byte[] plain = locked ? Locked.Open(b, password ?? "") : b;
            try
            {
                ZipArchive z;
                try
                {
                    z = new ZipArchive(new MemoryStream(plain), ZipArchiveMode.Read);
                }
                catch (InvalidDataException)
                {
                    throw new InvalidDataException("This isn't an .xlsx workbook, or it's damaged.");
                }

                using (z)
                {
                    byte[] main = Part(z, "xl/workbook.xml"), links = Part(z, "xl/_rels/workbook.xml.rels");
                    if (main == null || links == null)
                        throw new InvalidDataException("This isn't an .xlsx workbook, or it's damaged.");
                    var to = new Dictionary<string, string>();
                    foreach (var r in Kids(Xml(new MemoryStream(links)).DocumentElement, "Relationship"))
                        if (r.GetAttribute("TargetMode") != "External")
                        {
                            string t = r.GetAttribute("Target");
                            to[r.GetAttribute("Id")] = t.StartsWith("/") ? t : "xl/" + t;
                        }

                    var w = Xml(new MemoryStream(main)).DocumentElement;
                    var pr = Kid(w, "workbookPr");
                    from1904 = pr != null && (pr.GetAttribute("date1904") == "1"
                        || pr.GetAttribute("date1904") == "true");
                    Theme(Part(z, "xl/theme/theme1.xml"));
                    Styles(Part(z, "xl/styles.xml"));
                    Shared(Part(z, "xl/sharedStrings.xml"));
                    var list = Kids(Kid(w, "sheets"), "sheet").ToList();
                    if (list.Count > Sheets)
                        throw new InvalidDataException("This workbook has too many sheets for the viewer (over "
                            + Sheets + ").");
                    foreach (var s in list)
                    {
                        string t;
                        if (!to.TryGetValue(s.GetAttribute("id", Rel), out t)
                            || t.IndexOf("worksheets/", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        var data = Part(z, t);
                        if (data == null)
                            continue;
                        var p = new Page
                        {
                            Name = s.GetAttribute("name"),
                            Hidden = s.GetAttribute("state").Length > 0 && s.GetAttribute("state") != "visible"
                        };
                        Sheet(p, z, t, data);
                        Pages.Add(p);
                    }
                }
            }
            finally
            {
                if (locked)
                    Array.Clear(plain, 0, plain.Length);
            }

            if (Pages.Count == 0)
                throw new InvalidDataException("This workbook has no sheets to show.");
        }

        void Theme(byte[] b)
        {
            if (b == null)
                return;
            var c = Xml(new MemoryStream(b)).GetElementsByTagName("clrScheme", "*").OfType<XmlElement>()
                .FirstOrDefault();
            if (c == null)
                return;
            var l = new List<Color>();
            foreach (var e in c.ChildNodes.OfType<XmlElement>())
            {
                var v = e.ChildNodes.OfType<XmlElement>().FirstOrDefault();
                string h = v == null ? "" : v.LocalName == "sysClr" ? v.GetAttribute("lastClr") : v.GetAttribute("val");
                l.Add(Hex(h) ?? Color.Black);
            }

            if (l.Count >= 4)
            {
                theme.AddRange(new[] { l[1], l[0], l[3], l[2] });
                theme.AddRange(l.Skip(4));
            } // Excel counts the first four in pairs, swapped
        }

        static Color? Hex(string h)
        {
            int v;
            if (h.Length == 8)
                h = h.Substring(2);
            return h.Length == 6 && int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)
                ? Color.FromArgb(255, v >> 16 & 255, v >> 8 & 255, v & 255) : (Color? )null;
        }

        static readonly int[] Old =
        {
            0x000000,
            0xFFFFFF,
            0xFF0000,
            0x00FF00,
            0x0000FF,
            0xFFFF00,
            0xFF00FF,
            0x00FFFF,
            0x800000,
            0x008000,
            0x000080,
            0x808000,
            0x800080,
            0x008080,
            0xC0C0C0,
            0x808080,
            0x9999FF,
            0x993366,
            0xFFFFCC,
            0xCCFFFF,
            0x660066,
            0xFF8080,
            0x0066CC,
            0xCCCCFF,
            0x000080,
            0xFF00FF,
            0xFFFF00,
            0x00FFFF,
            0x800080,
            0x800000,
            0x008080,
            0x0000FF,
            0x00CCFF,
            0xCCFFFF,
            0xCCFFCC,
            0xFFFF99,
            0x99CCFF,
            0xFF99CC,
            0xCC99FF,
            0xFFCC99,
            0x3366FF,
            0x33CCCC,
            0x99CC00,
            0xFFCC00,
            0xFF9900,
            0xFF6600,
            0x666699,
            0x969696,
            0x003366,
            0x339966,
            0x003300,
            0x333300,
            0x993300,
            0x993366,
            0x333399,
            0x333333
        };
        static readonly int[] Usual =
        {
            0xFFFFFF,
            0x000000,
            0xE7E6E6,
            0x44546A,
            0x4472C4,
            0xED7D31,
            0xA5A5A5,
            0xFFC000,
            0x5B9BD5,
            0x70AD47,
            0x0563C1,
            0x954F72
        }; // used when the file has no colours of its own
        public static Color Classic(int i)
        {
            return Color.FromArgb(255, Color.FromArgb(Old[i]));
        }

        Color Themed(int i, double tint)
        {
            return Tint(i < theme.Count ? theme[i] : Color.FromArgb(255, Color.FromArgb(Usual[i])), tint);
        }

        // Lighter or darker the way Excel does it: only the lightness moves, the colour stays.
        static Color Tint(Color c, double t)
        {
            if (t == 0 || double.IsNaN(t))
                return c;
            t = Math.Max(-1, Math.Min(1, t));
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, hi = Math.Max(r, Math.Max(g, b)),
                lo = Math.Min(r, Math.Min(g, b)), l = (hi + lo) / 2, d = hi - lo,
                s = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1));
            double to = t < 0 ? l * (1 + t) : l * (1 - t) + t, w = (1 - Math.Abs(2 * to - 1)) * s;
            Func<double, int> f = v =>
                (int)Math.Max(0, Math.Min(255, Math.Round(255 * (d == 0 ? to : to - w / 2 + (v - lo) / d * w))));
            return Color.FromArgb(f(r), f(g), f(b));
        }

        Color? Paint(XmlElement e)
        {
            if (e == null)
                return null;
            Color? c = null;
            if (e.HasAttribute("rgb"))
                c = Hex(e.GetAttribute("rgb"));
            else if (e.HasAttribute("theme"))
            {
                int i = N(e.GetAttribute("theme"), -1);
                if (i >= 0 && i < Usual.Length)
                    c = Themed(i, 0);
            }
            else if (e.HasAttribute("indexed"))
            {
                int i = N(e.GetAttribute("indexed"), -1);
                if (i >= 8 && i < 64)
                    i -= 8;
                if (i >= 0 && i < Old.Length)
                    c = Classic(i);
            }

            return c == null ? c : Tint(c.Value, D(e.GetAttribute("tint"), 0));
        }

        static bool Yes(string v)
        {
            return v == "1" || v == "true";
        }

        static Color Mix(Color a, Color b, double f)
        {
            return Color.FromArgb((int)(a.R * f + b.R * (1 - f)), (int)(a.G * f + b.G * (1 - f)),
                (int)(a.B * f + b.B * (1 - f)));
        }

        Edge Side(XmlElement e)
        {
            string s = e == null ? "" : e.GetAttribute("style");
            if (s.Length == 0 || s == "none")
                return null;
            var r = new Edge
            {
                Ink = Paint(Kid(e, "color")) ?? Color.Black
            };
            r.Wide = s.StartsWith("medium") || s == "slantDashDot" ? 2 : s == "thick" || s == "double" ? 3 : 1;
            r.Kind = s == "double" ? 3 : s == "hair"
                || s == "dotted" ? 2 : s.IndexOf("ash", StringComparison.Ordinal) >= 0 ? 1 : 0;
            return r;
        }

        void Letters(XmlElement f, Style_ r)
        {
            r.Bold = On(Kid(f, "b"));
            r.Italic = On(Kid(f, "i"));
            r.Strike = On(Kid(f, "strike"));
            r.Under = On(Kid(f, "u"));
            r.Ink = Paint(Kid(f, "color"));
            var z = Kid(f, "sz");
            if (z != null)
                r.Size = (float)Math.Max(4, Math.Min(72, D(z.GetAttribute("val"), 11)));
            var n = Kid(f, "name") ?? Kid(f, "rFont");
            if (n != null)
            {
                r.Face = n.GetAttribute("val");
                if (r.Face.Length > 31)
                    r.Face = "";
            }
        }

        static bool? Flag(XmlElement e)
        {
            return e == null ? (bool? )null : On(e);
        }

        // A partial look, as tables and conditional formatting use it.
        Coat Part_(XmlElement e)
        {
            var c = new Coat();
            var f = Kid(e, "font");
            if (f != null)
            {
                c.Bold = Flag(Kid(f, "b"));
                c.Italic = Flag(Kid(f, "i"));
                c.Under = Flag(Kid(f, "u"));
                c.Strike = Flag(Kid(f, "strike"));
                c.Ink = Paint(Kid(f, "color"));
            }

            var p = Kid(Kid(e, "fill"), "patternFill");
            if (p != null && p.GetAttribute("patternType") != "none")
            {
                string k = p.GetAttribute("patternType");
                c.Fill = k == "" || k == "solid" ? Paint(Kid(p, "bgColor")) ?? Paint(Kid(p, "fgColor"))
                    : Paint(Kid(p, "fgColor")) ?? Paint(Kid(p, "bgColor"));
            }

            var g = Kid(Kid(e, "fill"), "gradientFill");
            if (g != null)
                c.Fill = Paint(Kid(Kid(g, "stop"), "color"));
            var b = Kid(e, "border");
            if (b != null)
            {
                c.L = Side(Kid(b, "left"));
                c.T = Side(Kid(b, "top"));
                c.R = Side(Kid(b, "right"));
                c.B = Side(Kid(b, "bottom"));
                c.V = Side(Kid(b, "vertical"));
                c.H = Side(Kid(b, "horizontal"));
            }

            return c;
        }

        void Styles(byte[] b)
        {
            styles.Add(new Style_());
            if (b == null)
                return;
            var s = Xml(new MemoryStream(b)).DocumentElement;
            var own = new Dictionary<int, string>();
            foreach (var e in Kids(Kid(s, "numFmts"), "numFmt"))
            {
                string code = e.GetAttribute("formatCode");
                own[N(e.GetAttribute("numFmtId"), -1)] = code.Length > 255 ? "General" : code;
            }

            var fonts = new List<Style_>();
            foreach (var f in Kids(Kid(s, "fonts"), "font"))
            {
                var r = new Style_();
                Letters(f, r);
                fonts.Add(r);
            }

            var fills = Kids(Kid(s, "fills"), "fill").ToList();
            var lines = Kids(Kid(s, "borders"), "border").ToList();
            var xf = Kids(Kid(s, "cellXfs"), "xf").ToList();
            if (xf.Count > 0)
                styles.Clear();
            foreach (var x in xf)
            {
                var r = new Style_();
                int id = N(x.GetAttribute("numFmtId"), 0), fo = N(x.GetAttribute("fontId"), -1),
                    fi = N(x.GetAttribute("fillId"), -1), li = N(x.GetAttribute("borderId"), -1);
                string kind;
                if (fo >= 0 && fo < fonts.Count)
                {
                    r = fonts[fo].Copy();
                    r.OwnInk = r.Ink != fonts[0].Ink;
                }

                r.Format = own.TryGetValue(id, out kind) ? kind : Format_.Built(id);
                if (fi >= 0 && fi < fills.Count)
                {
                    var p = Kid(fills[fi], "patternFill");
                    string k = p == null ? "" : p.GetAttribute("patternType");
                    var g = Kid(fills[fi], "gradientFill");
                    var st = Kids(g, "stop").ToList();
                    if (k == "solid")
                        r.Fill = Paint(Kid(p, "fgColor")) ?? Paint(Kid(p, "bgColor"));
                    else if (k != "" && k != "none")
                        r.Fill = Mix(Paint(Kid(p, "fgColor")) ?? Color.Black, Paint(Kid(p, "bgColor")) ?? Color.White,
                            k == "gray0625" ? 0.0625 : k == "gray125" ? 0.125 : k == "mediumGray" ? 0.5
                            : k.StartsWith("dark") ? 0.65 : 0.25);
                    else if (st.Count > 0)
                    {
                        r.Fill = Paint(Kid(st[0], "color"));
                        r.Fill2 = Paint(Kid(st[st.Count - 1], "color"));
                        r.Angle = (float)(D(g.GetAttribute("degree"), 0) % 360);
                        if (r.Fill == null)
                            r.Fill2 = null;
                    }
                }

                if (li >= 0 && li < lines.Count)
                {
                    var e = lines[li];
                    r.L = Side(Kid(e, "left") ?? Kid(e, "start"));
                    r.R = Side(Kid(e, "right") ?? Kid(e, "end"));
                    r.T = Side(Kid(e, "top"));
                    r.B = Side(Kid(e, "bottom"));
                    var d = Side(Kid(e, "diagonal"));
                    if (Yes(e.GetAttribute("diagonalUp")))
                        r.Rise = d;
                    if (Yes(e.GetAttribute("diagonalDown")))
                        r.Fall = d;
                }

                var al = Kid(x, "alignment");
                if (al != null)
                {
                    r.Side = al.GetAttribute("horizontal");
                    r.Up = al.GetAttribute("vertical");
                    r.Wrap = Yes(al.GetAttribute("wrapText")) || r.Side == "justify" || r.Up == "justify"
                        || r.Up == "distributed";
                    r.Shrink = Yes(al.GetAttribute("shrinkToFit"));
                    r.Indent = Math.Max(0, Math.Min(15, N(al.GetAttribute("indent"), 0)));
                    r.Turn = N(al.GetAttribute("textRotation"), 0);
                    if (r.Turn < 0 || r.Turn > 180 && r.Turn != 255)
                        r.Turn = 0;
                }

                r.Tick = Kids(Kid(x, "extLst"), "ext").Any(e => Kid(e, "xfComplement") != null);
                styles.Add(r);
            }

            foreach (var e in Kids(Kid(s, "dxfs"), "dxf"))
                coats.Add(Part_(e));
            foreach (var t in Kids(Kid(s, "tableStyles"), "tableStyle"))
            {
                var d = new Design_();
                foreach (var e in Kids(t, "tableStyleElement"))
                {
                    int i = N(e.GetAttribute("dxfId"), -1);
                    if (i >= 0 && i < coats.Count)
                        d.Coats[e.GetAttribute("type")] = coats[i];
                    d.Steps[e.GetAttribute("type")] = Math.Max(1, Math.Min(9, N(e.GetAttribute("size"), 1)));
                }

                designs[t.GetAttribute("name")] = d;
            }
        }

        class Design_
        {
            public readonly Dictionary<string, Coat> Coats = new Dictionary<string, Coat>();
            public readonly Dictionary<string, int> Steps = new Dictionary<string, int>();
        }

        class Said
        {
            public string Text;
            public List<Run> Runs;
        }

        static string Clean(string t)
        {
            return System.Text.RegularExpressions.Regex.Replace(t, "_x([0-9A-Fa-f]{4})_",
                m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber)).ToString());
        }

        Said Words(XmlNode n)
        {
            var t = new StringBuilder();
            var runs = new List<Run>();
            bool styled = false;
            foreach (var e in n.ChildNodes.OfType<XmlElement>())
                if (e.LocalName == "t")
                    t.Append(e.InnerText);
                else if (e.LocalName == "r")
                {
                    var w = new StringBuilder();
                    foreach (var k in Kids(e, "t"))
                        w.Append(k.InnerText);
                    t.Append(w);
                    var pr = Kid(e, "rPr");
                    Style_ s = null;
                    if (pr != null)
                    {
                        s = new Style_();
                        Letters(pr, s);
                        styled = true;
                    }

                    runs.Add(new Run { Text = Clean(w.ToString()), Style = s });
                }

            string all = Clean(t.ToString());
            return new Said
            {
                Text = all,
                Runs = styled && runs.Count <= 200 && all.Length <= 5000 ? runs : null
            };
        }

        void Shared(byte[] b)
        {
            if (b != null)
                foreach (var e in Kids(Xml(new MemoryStream(b)).DocumentElement, "si"))
                    shared.Add(Words(e));
        }

        static void Spot(string a, out int r, out int c)
        {
            r = c = 0;
            foreach (char ch in a)
                if (ch >= 'A' && ch <= 'Z')
                    c = c * 26 + ch - 64;
                else if (ch >= '0' && ch <= '9')
                    r = r * 10 + ch - 48;
            r--;
            c--;
            if (r < 0 || c < 0 || r >= 1048576 || c >= 16384)
            {
                r = c = 0;
            }
        }

        static Rectangle? Area(string a)
        {
            var ab = a.Replace("$", "").Split(':');
            if (a.Length == 0 || ab.Length > 2)
                return null;
            int r1, c1, r2, c2;
            Spot(ab[0], out r1, out c1);
            Spot(ab[ab.Length - 1], out r2, out c2);
            return r2 < r1 || c2 < c1 ? (Rectangle? )null : new Rectangle(c1, r1, c2 - c1 + 1, r2 - r1 + 1);
        }

        // The files that belong to one part of the workbook, such as the tables of a sheet. Links that lead outside are
        // left alone.
        Dictionary<string, string> Links(ZipArchive z, string part)
        {
            var to = new Dictionary<string, string>();
            part = part.TrimStart('/');
            int cut = part.LastIndexOf('/');
            string dir = part.Substring(0, cut + 1);
            var b = Part(z, dir + "_rels/" + part.Substring(cut + 1) + ".rels");
            if (b == null)
                return to;
            foreach (var r in Kids(Xml(new MemoryStream(b)).DocumentElement, "Relationship"))
                if (r.GetAttribute("TargetMode") != "External")
                {
                    string t = r.GetAttribute("Target");
                    var at = new List<string>();
                    foreach (var x in (t.StartsWith("/") ? t : dir + t).Split('/'))
                        if (x == "..")
                        {
                            if (at.Count > 0)
                                at.RemoveAt(at.Count - 1);
                        }
                        else if (x.Length > 0 && x != ".")
                            at.Add(x);
                    to[r.GetAttribute("Id")] = string.Join("/", at);
                }

            return to;
        }

        static void Filters(Table t, XmlElement f)
        {
            if (f == null)
                return;
            t.Filter = true;
            foreach (var c in Kids(f, "filterColumn"))
                if (Yes(c.GetAttribute("hiddenButton")) || c.GetAttribute("showButton") == "0"
                    || c.GetAttribute("showButton") == "false")
                    t.NoButton.Add(N(c.GetAttribute("colId"), -1));
        }

        void Tables(ZipArchive z, Page p, string part, XmlElement s)
        {
            var list = Kids(Kid(s, "tableParts"), "tablePart").Take(1000).ToList();
            if (list.Count > 0)
            {
                var to = Links(z, part);
                foreach (var e in list)
                {
                    string at;
                    if (!to.TryGetValue(e.GetAttribute("id", Rel), out at))
                        continue;
                    var b = Part(z, at);
                    if (b == null)
                        continue;
                    var x = Xml(new MemoryStream(b)).DocumentElement;
                    var q = Area(x.GetAttribute("ref"));
                    if (q == null)
                        continue;
                    var t = new Table
                    {
                        At = q.Value,
                        Heads = Math.Max(0, Math.Min(1, N(x.GetAttribute("headerRowCount"), 1))),
                        Totals = Math.Max(0, Math.Min(1, N(x.GetAttribute("totalsRowCount"), 0)))
                    };
                    Filters(t, Kid(x, "autoFilter"));
                    var i = Kid(x, "tableStyleInfo");
                    if (i != null)
                    {
                        string name = i.GetAttribute("name");
                        Design_ d;
                        if (designs.TryGetValue(name, out d))
                        {
                            t.Coats = d.Coats;
                            t.Steps = d.Steps;
                        }
                        else
                            t.Coats = Table.Design(name, Themed);
                        t.First = Yes(i.GetAttribute("showFirstColumn"));
                        t.Last = Yes(i.GetAttribute("showLastColumn"));
                        t.Rows = Yes(i.GetAttribute("showRowStripes"));
                        t.Cols = Yes(i.GetAttribute("showColumnStripes"));
                    }

                    t.Gone = p.Heights.Where(h => h.Value == 0 && h.Key >= t.At.Y && h.Key < t.At.Bottom)
                        .Select(h => h.Key).OrderBy(h => h).ToArray();
                    p.Tables.Add(t);
                    if (t.At.Height <= 200000 && t.At.Right <= 1000)
                    {
                        p.Rows = Math.Max(p.Rows, t.At.Bottom);
                        p.Cols = Math.Max(p.Cols, t.At.Right);
                    }
                }
            }

            var f = Kid(s, "autoFilter");
            if (f != null)
            {
                var q = Area(f.GetAttribute("ref"));
                if (q != null)
                {
                    var t = new Table
                    {
                        At = q.Value
                    };
                    Filters(t, f);
                    p.Tables.Add(t);
                }
            }
        }

        void Rules(Page p, XmlElement s)
        {
            var more = new Dictionary<string, XmlElement>();
            foreach (var e in Kids(Kid(s, "extLst"), "ext").SelectMany(x => Kids(x, "conditionalFormattings"))
                .SelectMany(x => Kids(x, "conditionalFormatting")).SelectMany(x => Kids(x, "cfRule")))
                more[e.GetAttribute("id")] = e;
            foreach (var g in Kids(s, "conditionalFormatting"))
            {
                var on = g.GetAttribute("sqref").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Take(500)
                    .Select(Area).Where(q => q != null).Select(q => q.Value).ToList();
                if (on.Count == 0)
                    continue;
                foreach (var e in Kids(g, "cfRule"))
                {
                    if (p.Rules.Count >= 500)
                        return;
                    var r = new Rule
                    {
                        On = on,
                        Kind = e.GetAttribute("type"),
                        Op = e.GetAttribute("operator"),
                        Text = e.GetAttribute("text"),
                        Order = N(e.GetAttribute("priority"), 9999),
                        Stop = Yes(e.GetAttribute("stopIfTrue")),
                        Percent = Yes(e.GetAttribute("percent")),
                        Bottom = Yes(e.GetAttribute("bottom")),
                        Equal = Yes(e.GetAttribute("equalAverage")),
                        Rank = N(e.GetAttribute("rank"), 10),
                        Spread = N(e.GetAttribute("stdDev"), 0)
                    };
                    if (e.HasAttribute("timePeriod"))
                        r.Op = e.GetAttribute("timePeriod");
                    string up = e.GetAttribute("aboveAverage");
                    r.Above = up != "0" && up != "false";
                    int d = N(e.GetAttribute("dxfId"), -1);
                    if (d >= 0 && d < coats.Count)
                        r.Look = coats[d];
                    r.F.AddRange(Kids(e, "formula").Take(3).Select(x => x.InnerText));
                    var k = Kid(e, "colorScale") ?? Kid(e, "dataBar") ?? Kid(e, "iconSet");
                    if (k != null)
                    {
                        var inks = Kids(k, "color").Select(x => Paint(x) ?? Color.White).ToList();
                        var id = Kids(Kid(e, "extLst"), "ext").Select(x => Kid(x, "id")).FirstOrDefault(x => x != null);
                        XmlElement x2;
                        var bar = id != null && more.TryGetValue(id.InnerText, out x2) ? Kid(x2, "dataBar") : null;
                        int i = 0;
                        foreach (var v in Kids(bar ?? k, "cfvo").Take(5))
                        {
                            var fx = Kid(v, "f");
                            r.Stops.Add(new Stop_ { Kind = v.GetAttribute("type"),
                                Value = fx != null ? fx.InnerText : v.GetAttribute("val"),
                                Above = v.GetAttribute("gte") == "0" || v.GetAttribute("gte") == "false",
                                Ink = k.LocalName == "colorScale" && i < inks.Count ? inks[i] : Color.White });
                            i++;
                        }

                        if (inks.Count > 0)
                            r.BarInk = inks[0];
                        r.Icons = k.GetAttribute("iconSet");
                        if (r.Icons.Length == 0)
                            r.Icons = "3TrafficLights1";
                        r.Reverse = Yes(k.GetAttribute("reverse"));
                        r.Bare = k.GetAttribute("showValue") == "0" || k.GetAttribute("showValue") == "false";
                    }

                    p.Rules.Add(r);
                }
            }

            p.Rules = p.Rules.OrderBy(r => r.Order).ToList();
        }

        void Sheet(Page p, ZipArchive z, string part, byte[] b)
        {
            var s = Xml(new MemoryStream(b)).DocumentElement;
            p.Plain = styles[0];
            p.Drawn = Kid(s, "drawing") != null;
            p.Tab = Paint(Kid(Kid(s, "sheetPr"), "tabColor"));
            var f = Kid(s, "sheetFormatPr");
            if (f != null)
            {
                p.High = Math.Max(1, Fit(D(f.GetAttribute("defaultRowHeight"), 15), 15, 409.5));
                p.Wide = Fit(D(f.GetAttribute("defaultColWidth"), D(f.GetAttribute("baseColWidth"), 8.43) + 0.71), 9.14,
                    255);
            }

            var view = Kid(Kid(s, "sheetViews"), "sheetView");
            if (view != null)
            {
                p.Lines = view.GetAttribute("showGridLines") != "0" && view.GetAttribute("showGridLines") != "false";
                var pane = Kid(view, "pane");
                if (pane != null && pane.GetAttribute("state").StartsWith("frozen"))
                {
                    p.FreezeRows = (int)Fit(D(pane.GetAttribute("ySplit"), 0), 0, 30);
                    p.FreezeCols = (int)Fit(D(pane.GetAttribute("xSplit"), 0), 0, 10);
                }
            }

            foreach (var c in Kids(Kid(s, "cols"), "col").Take(1000))
            {
                int a = Math.Max(1, N(c.GetAttribute("min"), 1)), y = Math.Min(N(c.GetAttribute("max"), 1), 1000),
                    si = N(c.GetAttribute("style"), 0);
                float w = Yes(c.GetAttribute("hidden")) ? 0 : Fit(D(c.GetAttribute("width"), p.Wide), p.Wide, 255);
                for (int i = a; i <= y; i++)
                {
                    p.Widths[i - 1] = w;
                    if (si > 0 && si < styles.Count)
                        p.ColStyles[i - 1] = styles[si];
                }
            }

            int row = -1;
            foreach (var r in Kids(Kid(s, "sheetData"), "row"))
            {
                row = r.HasAttribute("r") ? N(r.GetAttribute("r"), row + 2) - 1 : row + 1;
                if (row < 0 || row >= Rows_)
                {
                    row = -1;
                    continue;
                }

                if (Yes(r.GetAttribute("hidden")))
                    p.Heights[row] = 0;
                else if (r.HasAttribute("ht"))
                    p.Heights[row] = Fit(D(r.GetAttribute("ht"), p.High), p.High, 409.5);
                int rs = N(r.GetAttribute("s"), 0);
                if (rs > 0 && rs < styles.Count && Yes(r.GetAttribute("customFormat")))
                    p.RowStyles[row] = styles[rs];
                int col = -1;
                foreach (var c in Kids(r, "c"))
                {
                    int rr = row, cc = col + 1;
                    if (c.HasAttribute("r"))
                        Spot(c.GetAttribute("r"), out rr, out cc);
                    if (cc >= Cols_)
                        break;
                    col = cc;
                    int si = N(c.GetAttribute("s"), 0);
                    var st = styles[si >= 0 && si < styles.Count ? si : 0];
                    var v = Kid(c, "v");
                    string raw = v == null ? null : v.InnerText, t = c.GetAttribute("t");
                    var o = new Cell
                    {
                        Style = st
                    };
                    Said said = null;
                    if (t == "inlineStr")
                    {
                        var k = Kid(c, "is");
                        if (k != null)
                            said = Words(k);
                    }
                    else if (raw != null)
                    {
                        if (t == "s")
                        {
                            int i = N(raw, -1);
                            if (i >= 0 && i < shared.Count)
                                said = shared[i];
                        }
                        else if (t == "str" || t == "d")
                            o.Text = Clean(raw);
                        else if (t == "e")
                        {
                            o.Text = raw;
                            o.Fault = o.Middle = true;
                        }
                        else if (t == "b")
                        {
                            o.Text = raw == "1" || raw == "true" ? "TRUE" : "FALSE";
                            o.Logic = o.Middle = true;
                        }
                        else
                            Format_.Number(o, raw, st.Format, from1904);
                    }

                    if (said != null)
                    {
                        o.Text = said.Text;
                        o.Runs = said.Runs;
                    }

                    o.Text = Cut(o.Text);
                    if (o.Text.Length > 0 && !o.Number && !o.Logic && !o.Fault && st.Format != "General")
                    {
                        Format_.Words(o, st.Format);
                        if (o.Full != null)
                            o.Runs = null;
                    }

                    bool empty = o.Whole.Length == 0;
                    if (empty && st.Fill == null && !st.Edged && !p.RowStyles.ContainsKey(rr)
                        && !p.ColStyles.ContainsKey(cc))
                        continue;
                    p.Cells[Page.Key(rr, cc)] = o;
                    if (!empty || cc < 60 && (st.Fill != null || st.Edged))
                    {
                        p.Rows = Math.Max(p.Rows, rr + 1);
                        p.Cols = Math.Max(p.Cols, cc + 1);
                    }

                    if (!empty && p.Grow.Count < 5000 && !p.Heights.ContainsKey(rr)
                        && (st.Wrap || o.Text.IndexOf('\n') >= 0 || st.Size > 11 || st.Turn != 0))
                        p.Grow.Add(rr);
                }
            }

            long covered = 0;
            foreach (var m in Kids(Kid(s, "mergeCells"), "mergeCell"))
            {
                var ab = m.GetAttribute("ref").Split(':');
                if (ab.Length != 2)
                    continue;
                int r1, c1, r2, c2;
                Spot(ab[0], out r1, out c1);
                Spot(ab[1], out r2, out c2);
                if (r2 < r1 || c2 < c1 || (long)(r2 - r1 + 1) * (c2 - c1 + 1) > 100000)
                    continue;
                if ((covered += (long)(r2 - r1 + 1) * (c2 - c1 + 1)) > 1000000)
                    break;
                var q = new Rectangle(c1, r1, c2 - c1 + 1, r2 - r1 + 1);
                p.Merged.Add(q);
                p.Starts[Page.Key(r1, c1)] = q;
                for (int i = r1; i <= r2; i++)
                    for (int j = c1; j <= c2; j++)
                        if (i != r1 || j != c1)
                            p.Under.Add(Page.Key(i, j));
                if (p[r1, c1] != null)
                {
                    p.Rows = Math.Max(p.Rows, r2 + 1);
                    p.Cols = Math.Max(p.Cols, c2 + 1);
                }
            }

            Tables(z, p, part, s);
            Rules(p, s);
        }
    }

    static class Private_
    {
        [DllImport("user32.dll")]
        static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
        [DllImport("user32.dll")]
        static extern uint GetClipboardSequenceNumber();
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);
        public static void Hide(Form f)
        {
            if (!SetWindowDisplayAffinity(f.Handle, 0x11))
                SetWindowDisplayAffinity(f.Handle, 1);
            int on = 1;
            try
            {
                DwmSetWindowAttribute(f.Handle, 20, ref on, 4);
            }
            catch
            {
            }
        } // left out of screenshots and recordings; dark title bar

        static uint mine;
        static readonly Timer wipe = new Timer
        {
            Interval = 15000
        };
        static bool wired;
        // Copies one cell, asks Windows not to keep or sync it, and clears it after 15 seconds.
        public static bool Copy(string text)
        {
            var d = new DataObject();
            d.SetText(text, TextDataFormat.UnicodeText);
            foreach (var n in new[]
            {
                "ExcludeClipboardContentFromMonitorProcessing",
                "CanIncludeInClipboardHistory",
                "CanUploadToCloudClipboard"
            }

            )
                d.SetData(n, false, new MemoryStream(new byte[4]));
            try
            {
                Clipboard.SetDataObject(d, true, 5, 60);
            }
            catch (ExternalException)
            {
                return false;
            }

            mine = GetClipboardSequenceNumber();
            if (!wired)
            {
                wired = true;
                wipe.Tick += (s, e) => Wipe();
            }

            wipe.Stop();
            wipe.Start();
            return true;
        }

        public static void Wipe()
        {
            wipe.Stop();
            if (mine != 0 && GetClipboardSequenceNumber() == mine)
                try
                {
                    Clipboard.Clear();
                }
                catch (ExternalException)
                {
                }

            mine = 0;
        }
    }

    // Draws one section like a spreadsheet: colours, widths, merged titles, frozen headings.
    class Grid : Control
    {
        Page p;
        float zoom = 1;
        readonly HScrollBar hs = new HScrollBar
        {
            Dock = DockStyle.Bottom
        };
        readonly VScrollBar vs = new VScrollBar
        {
            Dock = DockStyle.Right
        };
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        readonly float dpi;
        int[] left =
        {
            0
        }, top =
        {
            0
        };
        public int Row, Col;
        public event Action Moved;
        static readonly Color Line = Color.FromArgb(218, 220, 224), Head = Color.FromArgb(238, 240, 243),
            Pick = Color.FromArgb(0, 120, 90);
        public Grid()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            using (var g = CreateGraphics())
                dpi = g.DpiX / 96f;
            BackColor = Color.White;
            TabStop = true;
            AccessibleRole = AccessibleRole.Table;
            AccessibleName = "Spreadsheet";
            Controls.Add(vs);
            Controls.Add(hs);
            hs.ValueChanged += (s, e) => Invalidate();
            vs.ValueChanged += (s, e) => Invalidate();
        }

        protected override void Dispose(bool d)
        {
            if (d)
                foreach (var f in fonts.Values)
                    f.Dispose();
            base.Dispose(d);
        }

        // The workbook's own font when this PC has it, otherwise the closest one that Windows always has.
        static readonly Dictionary<string, string> faces = new Dictionary<string,
            string>(StringComparer.OrdinalIgnoreCase);
        static string Face(string n)
        {
            if (n.Length == 0)
                return "Segoe UI";
            string v;
            if (faces.TryGetValue(n, out v))
                return v;
            if (faces.Count > 500)
                faces.Clear();
            v = "Segoe UI";
            foreach (var x in n.StartsWith("Aptos", StringComparison.OrdinalIgnoreCase) ? new[]
            {
                n,
                "Calibri"
            }

            : new[]
            {
                n
            }

            )
                try
                {
                    using (var f = new FontFamily(x))
                        if (f.IsStyleAvailable(FontStyle.Regular))
                        {
                            v = f.Name;
                            break;
                        }
                }
                catch (ArgumentException)
                {
                }

            return faces[n] = v;
        }

        Font F(Style_ s, float less = 1)
        {
            var st = (s.Bold ? FontStyle.Bold : 0) | (s.Italic ? FontStyle.Italic : 0)
                | (s.Strike ? FontStyle.Strikeout : 0) | (s.Under ? FontStyle.Underline : 0);
            float px = Math.Max(6, s.Size * 96 / 72 * dpi * zoom * less);
            string face = Face(s.Face), k = px.ToString("0.0", CultureInfo.InvariantCulture) + (int)st + face;
            Font f;
            if (fonts.TryGetValue(k, out f))
                return f;
            if (fonts.Count > 300)
            {
                foreach (var x in fonts.Values)
                    x.Dispose();
                fonts.Clear();
            }

            try
            {
                f = new Font(face, px, st, GraphicsUnit.Pixel);
            }
            catch (ArgumentException)
            {
                f = new Font("Segoe UI", px, st, GraphicsUnit.Pixel);
            }

            return fonts[k] = f;
        }

        int HeadW
        {
            get
            {
                return (int)(46 * dpi);
            }
        }

        int HeadH
        {
            get
            {
                return (int)(22 * dpi);
            }
        }

        public void Show(Page q)
        {
            p = q;
            Row = Col = 0;
            Measure();
            hs.Value = vs.Value = 0;
            Invalidate();
            if (Moved != null)
                Moved();
        }

        public void Zoom(int step)
        {
            zoom = Math.Max(0.5f, Math.Min(3f, zoom + step * 0.1f));
            if (p != null)
            {
                Measure();
                Invalidate();
            }
        }

        void Measure()
        {
            float digit;
            using (var f = new Font(Face(p.Plain.Face), p.Plain.Size * 96 / 72, GraphicsUnit.Pixel))
                digit = Math.Max(4,
                    (float)Math.Round(TextRenderer.MeasureText("0000000000", f, Size.Empty, TextFormatFlags.NoPadding)
                    .Width / 10.0));
            Func<int, double> wide = c =>
            {
                float w;
                if (!p.Widths.TryGetValue(c, out w))
                    w = p.Wide;
                return w <= 0 ? 0 : Math.Min(1800, w * digit);
            };
            if (p.Grow.Count > 0)
            {
                // Rows whose height isn't in the file are fitted to their text, as Excel does when it opens one.
                int budget = 600000;
                foreach (int r in p.Grow)
                {
                    if (budget <= 0)
                        break;
                    double most = p.High;
                    for (int c = 0; c < Math.Min(p.Cols, 200); c++)
                    {
                        var v = p[r, c];
                        long k = Page.Key(r, c);
                        if (v == null || v.Text.Length == 0 || p.Starts.ContainsKey(k) || p.Under.Contains(k))
                            continue;
                        budget -= 40 + Math.Min(3000, v.Text.Length);
                        using (var f = new Font(Face(v.Style.Face), v.Style.Size * 96 / 72,
                            v.Style.Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                        {
                            bool wrap = v.Style.Wrap || v.Text.IndexOf('\n') >= 0;
                            var q = TextRenderer.MeasureText(v.Text.Length > 3000 ? v.Text.Substring(0, 3000) : v.Text,
                                f, new Size(wrap && v.Style.Turn == 0 ? Math.Max(8, (int)wide(c) - 4) : int.MaxValue,
                                int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding
                                | (wrap && v.Style.Turn == 0
                                ? TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl : 0));
                            most = Math.Max(most, (v.Style.Turn == 0 ? q.Height : v.Style.Turn == 255
                                ? q.Height * Math.Min(30, v.Text.Length)
                                : Math.Max(q.Height, q.Width * Math.Sin(Turned(v.Style.Turn) * Math.PI / 180))) * 0.75
                                + 1);
                        }
                    }

                    p.Heights[r] = (float)Math.Min(409.5, most);
                }

                p.Grow.Clear();
            }

            left = new int[Math.Max(p.Cols, 1) + 1];
            top = new int[Math.Max(p.Rows, 1) + 1];
            for (int c = 0; c < left.Length - 1; c++)
                left[c + 1] = Next(left[c], wide(c) * dpi * zoom);
            for (int r = 0; r < top.Length - 1; r++)
            {
                float h;
                if (!p.Heights.TryGetValue(r, out h))
                    h = p.High;
                top[r + 1] = Next(top[r], h * 96 / 72 * dpi * zoom);
            }

            Bars();
        }

        static int Turned(int t)
        {
            return t <= 90 ? t : t == 255 ? 90 : t - 90;
        }

        static int Next(int at, double size)
        {
            return (int)Math.Min(1 << 30, at + (long)size);
        } // never past what Windows can scroll

        int FR
        {
            get
            {
                return Math.Min(p.FreezeRows, top.Length - 1);
            }
        }

        int FC
        {
            get
            {
                return Math.Min(p.FreezeCols, left.Length - 1);
            }
        }

        Rectangle Body
        {
            get
            {
                return new Rectangle(HeadW, HeadH, Math.Max(1, Width - HeadW - vs.Width),
                    Math.Max(1, Height - HeadH - hs.Height));
            }
        }

        void Bars()
        {
            if (p == null)
                return;
            var b = Body;
            Bar(hs, left[left.Length - 1] - left[FC], b.Width - left[FC]);
            Bar(vs, top[top.Length - 1] - top[FR], b.Height - top[FR]);
        }

        static void Bar(ScrollBar s, int all, int seen)
        {
            seen = Math.Max(1, seen);
            int v = s.Value;
            s.Maximum = Math.Max(0, all + 40);
            s.LargeChange = Math.Min(seen, s.Maximum + 1);
            s.SmallChange = 40;
            s.Enabled = all > seen;
            s.Value = Math.Max(0, Math.Min(v, Math.Max(0, s.Maximum - s.LargeChange + 1)));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Bars();
        }

        static int Find(int[] a, int v)
        {
            int i = Array.BinarySearch(a, v);
            if (i < 0)
                i = ~i - 1;
            while (i + 1 < a.Length && a[i + 1] == a[i] && i + 2 < a.Length)
                i++;
            return Math.Max(0, Math.Min(a.Length - 2, i));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (p == null)
                return;
            var g = e.Graphics;
            var b = Body;
            int fw = left[FC], fh = top[FR];
            Area(g, new Rectangle(b.X + fw, b.Y + fh, b.Width - fw, b.Height - fh), left[FC] + hs.Value,
                top[FR] + vs.Value);
            if (fh > 0)
                Area(g, new Rectangle(b.X + fw, b.Y, b.Width - fw, fh), left[FC] + hs.Value, 0);
            if (fw > 0)
                Area(g, new Rectangle(b.X, b.Y + fh, fw, b.Height - fh), 0, top[FR] + vs.Value);
            if (fw > 0 && fh > 0)
                Area(g, new Rectangle(b.X, b.Y, fw, fh), 0, 0);
            using (var h = new SolidBrush(Head))
            {
                g.FillRectangle(h, 0, 0, Width, HeadH);
                g.FillRectangle(h, 0, 0, HeadW, Height);
            }

            using (var f = new Font("Segoe UI", 12 * dpi, GraphicsUnit.Pixel))
            using (var n = new Pen(Line))
            {
                const TextFormatFlags mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix;
                for (int c = 0; c < left.Length - 1; c++)
                {
                    int x = b.X + left[c] - (c < FC ? 0 : hs.Value), w = left[c + 1] - left[c];
                    if (w == 0 || x + w <= b.X + (c < FC ? 0 : fw) || x > b.Right)
                        continue;
                    TextRenderer.DrawText(g, Name_(c), f, new Rectangle(x, 0, w, HeadH),
                        c == Col ? Pick : Color.DimGray, mid);
                    g.DrawLine(n, x + w - 1, 0, x + w - 1, HeadH);
                }

                for (int r = 0; r < top.Length - 1; r++)
                {
                    int y = b.Y + top[r] - (r < FR ? 0 : vs.Value), h = top[r + 1] - top[r];
                    if (h == 0 || y + h <= b.Y + (r < FR ? 0 : fh))
                        continue;
                    if (y > b.Bottom)
                        break;
                    TextRenderer.DrawText(g, (r + 1).ToString(), f, new Rectangle(0, y, HeadW, h),
                        r == Row ? Pick : Color.DimGray, mid);
                    g.DrawLine(n, 0, y + h - 1, HeadW, y + h - 1);
                }

                using (var h = new SolidBrush(Head))
                    g.FillRectangle(h, 0, 0, HeadW, HeadH);
                n.Color = Color.Gray;
                if (fh > 0)
                    g.DrawLine(n, 0, b.Y + fh - 1, b.Right, b.Y + fh - 1);
                if (fw > 0)
                    g.DrawLine(n, b.X + fw - 1, 0, b.X + fw - 1, b.Bottom);
            }
        }

        class Bit
        {
            public int R, C;
            public Cell Cell;
            public Seen Seen;
            public Rectangle At, Box;
        }

        void Area(Graphics g, Rectangle a, int ox, int oy)
        {
            if (a.Width <= 0 || a.Height <= 0)
                return;
            var old = g.Clip;
            g.SetClip(a);
            g.FillRectangle(Brushes.White, a);
            int r1 = Find(top, oy), r2 = Find(top, oy + a.Height), c1 = Find(left, ox), c2 = Find(left, ox + a.Width);
            Func<int, int, int, int,
                Rectangle> at = (r, c, h, w) =>
                new Rectangle(a.X + left[c] - ox, a.Y + top[r] - oy, left[Math.Min(left.Length - 1, c + w)] - left[c],
                top[Math.Min(top.Length - 1, r + h)] - top[r]);
            var shown = new List<Bit>();
            var joined = new List<Rectangle>();
            Func<int, int, bool> joint = (r, c) =>
            {
                long k = Page.Key(r, c);
                return p.Starts.ContainsKey(k) || p.Under.Contains(k);
            };
            Func<int, int, bool> has = (r, c) =>
            {
                var x = p[r, c];
                return x != null && x.Text.Length > 0 || joint(r, c);
            };
            using (var n = new Pen(Line))
            {
                for (int r = r1; r <= r2; r++)
                    if (top[r + 1] > top[r])
                        for (int c = c1; c <= c2; c++)
                        {
                            if (left[c + 1] == left[c] || joint(r, c))
                                continue;
                            var q = at(r, c, 1, 1);
                            var s = p.Look(r, c);
                            Fill(g, s.Style, q);
                            if (p.Lines && s.Style.Fill == null)
                            {
                                if (c == left.Length - 2 || joint(r, c + 1) || p.Look(r, c + 1).Style.Fill == null)
                                    g.DrawLine(n, q.Right - 1, q.Y, q.Right - 1, q.Bottom - 1);
                                if (r == top.Length - 2 || joint(r + 1, c) || p.Look(r + 1, c).Style.Fill == null)
                                    g.DrawLine(n, q.X, q.Bottom - 1, q.Right - 1, q.Bottom - 1);
                            }

                            shown.Add(new Bit { R = r, C = c, Cell = p[r, c], Seen = s, At = q, Box = q });
                        }

                foreach (var m in p.Merged)
                {
                    if (m.Y > r2 || m.Bottom <= r1 || m.X > c2 || m.Right <= c1 || m.Y >= top.Length - 1
                        || m.X >= left.Length - 1)
                        continue;
                    var q = at(m.Y, m.X, m.Height, m.Width);
                    if (q.Width == 0 || q.Height == 0)
                        continue;
                    var s = p.Look(m.Y, m.X);
                    g.FillRectangle(Brushes.White, q.X, q.Y, q.Width - 1, q.Height - 1);
                    Fill(g, s.Style, q);
                    if (p.Lines && s.Style.Fill == null)
                        g.DrawRectangle(n, q.X - 1, q.Y - 1, q.Width, q.Height);
                    joined.Add(m);
                    shown.Add(new Bit { R = m.Y, C = m.X, Cell = p[m.Y, m.X], Seen = s, At = q, Box = q });
                }
            }

            // Text that starts outside the window can still reach into it.
            for (int r = r1; r <= r2; r++)
                if (top[r + 1] > top[r])
                    for (int c = Math.Max(0, c1 - 12); c <= Math.Min(left.Length - 2, c2 + 12); c++)
                    {
                        if (c == c1 && c <= c2)
                            c = c2 + 1;
                        if (c > left.Length - 2)
                            break;
                        var v = p[r, c];
                        if (v == null || v.Number || v.Text.Length == 0 || left[c + 1] == left[c] || joint(r, c))
                            continue;
                        var q = at(r, c, 1, 1);
                        shown.Add(new Bit { R = r, C = c, Cell = v, Seen = p.Look(r, c), At = q, Box = q });
                    }

            foreach (var b in shown)
                Extras(g, b);
            foreach (var b in shown)
                if (!joint(b.R, b.C))
                    Edges(g, Settled(b.R, b.C, b.Seen), b.At, b.Seen.Style, true, true, true, true);
            foreach (var m in joined)
            {
                int mr = Math.Min(m.Bottom, top.Length - 1) - 1, mc = Math.Min(m.Right, left.Length - 1) - 1;
                for (int c = Math.Max(m.X, c1); c <= Math.Min(mc, c2); c++)
                {
                    Edges(g, p.Look(m.Y, c), at(m.Y, c, 1, 1), null, false, true, false, false);
                    Edges(g, p.Look(mr, c), at(mr, c, 1, 1), null, false, false, false, true);
                }

                for (int r = Math.Max(m.Y, r1); r <= Math.Min(mr, r2); r++)
                {
                    Edges(g, p.Look(r, m.X), at(r, m.X, 1, 1), null, true, false, false, false);
                    Edges(g, p.Look(r, mc), at(r, mc, 1, 1), null, false, false, true, false);
                }
            }

            foreach (var b in shown)
            {
                var v = b.Cell;
                if (v == null || v.Text.Length == 0 || b.Seen.Bare)
                    continue;
                var s = b.Seen.Style;
                string side = s.Side;
                if (!v.Number && !v.Middle && !s.Wrap && !s.Shrink && s.Turn == 0 && !joint(b.R, b.C)
                    && v.Text.IndexOf('\n') < 0)
                {
                    // Long text runs over empty cells, as in Excel, to whichever side it is aligned away from.
                    int lo = b.C, hi = b.C;
                    bool mid = side == "center", back = side == "right";
                    if (side == "centerContinuous")
                    {
                        while (hi + 1 < left.Length - 1 && hi - b.C < 60 && !has(b.R, hi + 1)
                            && p.Look(b.R, hi + 1).Style.Side == side)
                            hi++;
                    }
                    else if (back || mid || side == "" || side == "general" || side == "left")
                    {
                        if (!back)
                            while (hi + 1 < left.Length - 1 && hi - b.C < 12 && !has(b.R, hi + 1))
                                hi++;
                        if (back || mid)
                            while (lo > 0 && b.C - lo < 12 && !has(b.R, lo - 1))
                                lo--;
                    }

                    b.Box = Rectangle.Union(at(b.R, lo, 1, 1), at(b.R, hi, 1, 1));
                }

                if (b.Box.Right > a.X && b.Box.X < a.Right)
                    Letters(g, b);
            }

            foreach (var b in shown)
                if (b.Seen.Filter && b.C >= c1 && b.C <= c2)
                    Button_(g, b.At);
            Rectangle z;
            var sel = p.Starts.TryGetValue(Page.Key(Row, Col), out z) ? at(Row, Col, z.Height, z.Width)
                : at(Row, Col, 1, 1);
            using (var n = new Pen(Pick, Math.Max(2, 2 * dpi)))
                g.DrawRectangle(n, sel.X, sel.Y, sel.Width - 1, sel.Height - 1);
            g.Clip = old;
        }

        // Two neighbours can each ask for a line between them. The heavier one is drawn.
        Seen Settled(int r, int c, Seen s)
        {
            var o = new Seen
            {
                L = s.L,
                T = s.T,
                R = s.R,
                B = s.B
            };
            if (c > 0)
                o.L = Edge.Heavier(s.L, p.Look(r, c - 1).R);
            if (r > 0)
                o.T = Edge.Heavier(s.T, p.Look(r - 1, c).B);
            o.R = Edge.Heavier(s.R, p.Look(r, c + 1).L);
            o.B = Edge.Heavier(s.B, p.Look(r + 1, c).T);
            return o;
        }

        static void Fill(Graphics g, Style_ s, Rectangle q)
        {
            if (s.Fill == null || q.Width <= 0 || q.Height <= 0)
                return;
            if (s.Fill2 == null)
                using (var b = new SolidBrush(s.Fill.Value))
                    g.FillRectangle(b, q);
            else
                using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(q.X - 1, q.Y - 1,
                    q.Width + 2, q.Height + 2), s.Fill.Value, s.Fill2.Value, s.Angle))
                    g.FillRectangle(b, q);
        }

        float Px(float w)
        {
            return Math.Max(1, (float)Math.Round(w * dpi * Math.Min(1.5f, zoom)));
        }

        void Edges(Graphics g, Seen s, Rectangle q, Style_ slant, bool l, bool t, bool r, bool b)
        {
            int x = q.X - 1, y = q.Y - 1, x2 = q.Right - 1, y2 = q.Bottom - 1;
            if (l)
                Stroke(g, s.L, x, y, x, y2);
            if (t)
                Stroke(g, s.T, x, y, x2, y);
            if (r)
                Stroke(g, s.R, x2, y, x2, y2);
            if (b)
                Stroke(g, s.B, x, y2, x2, y2);
            if (slant == null)
                return;
            if (slant.Rise != null)
                Stroke(g, slant.Rise, x, y2, x2, y);
            if (slant.Fall != null)
                Stroke(g, slant.Fall, x, y, x2, y2);
        }

        void Stroke(Graphics g, Edge e, int x, int y, int x2, int y2)
        {
            if (e == null)
                return;
            using (var n = new Pen(e.Ink, e.Kind == 3 ? Px(1) : Px(e.Wide)))
            {
                if (e.Kind == 1)
                    n.DashPattern = new[]
                    {
                        3f,
                        2f
                    };
                else if (e.Kind == 2)
                    n.DashPattern = new[]
                    {
                        1f,
                        1f
                    };
                if (e.Kind != 3 || x != x2 && y != y2)
                {
                    g.DrawLine(n, x, y, x2, y2);
                    return;
                }

                int d = (int)Px(1);
                bool up = x == x2;
                g.DrawLine(n, up ? x - d : x, up ? y : y - d, up ? x2 - d : x2, up ? y2 : y2 - d);
                g.DrawLine(n, up ? x + d : x, up ? y : y + d, up ? x2 + d : x2, up ? y2 : y2 + d);
            }
        }

        // Data bars, icons and tick boxes.
        void Extras(Graphics g, Bit b)
        {
            var s = b.Seen;
            var q = b.At;
            if (s.Bar > 0)
            {
                var w = new RectangleF(q.X + 1, q.Y + 1, (float)((q.Width - 4) * s.Bar), q.Height - 4);
                if (w.Width >= 1 && w.Height >= 1)
                {
                    using (var f = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(q.X, q.Y,
                        Math.Max(2, q.Width), q.Height), s.BarInk,
                        Color.FromArgb((s.BarInk.R + 510) / 3, (s.BarInk.G + 510) / 3, (s.BarInk.B + 510) / 3), 0f))
                        g.FillRectangle(f, w);
                    using (var n = new Pen(s.BarInk))
                        g.DrawRectangle(n, w.X, w.Y, w.Width, w.Height);
                }
            }

            if (s.Icon < 0)
                return;
            var old = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float d = Math.Min(q.Height - 4, 13 * dpi * zoom), x = q.X + 3 * dpi, y = q.Bottom - d - 3;
            double at = s.Icons < 2 ? 1 : s.Icon / (s.Icons - 1.0);
            string k = s.IconKind;
            if (d < 3)
            {
                g.SmoothingMode = old;
                return;
            }

            var ink = k.IndexOf("Gray", StringComparison.Ordinal) >= 0 ? Color.Gray : k == "4RedToBlack" ? new[]
            {
                Color.Black,
                Color.Gray,
                Color.FromArgb(245, 170, 165),
                Color.FromArgb(215, 60, 50)
            }[Math.Min(3, s.Icon)] : k == "5Quarters"
                || k == "5Rating" ? Color.FromArgb(70, 110, 170) : at >= 1 ? Color.FromArgb(70, 150, 70) : at <= 0
                ? Color.FromArgb(210, 65, 55) : Color.FromArgb(235, 175, 40);
            var c = new PointF(x + d / 2, y + d / 2);
            using (var f = new SolidBrush(ink))
            using (var n = new Pen(Color.White, Math.Max(1.4f, d / 8)))
            {
                if (k.IndexOf("Arrow", StringComparison.Ordinal) >= 0 || k == "3Triangles")
                {
                    var keep = g.Transform;
                    g.TranslateTransform(c.X, c.Y);
                    g.RotateTransform((float)(180 - at * 180));
                    float h = d / 2;
                    if (k == "3Triangles")
                    {
                        if (s.Icon == 1)
                            g.FillRectangle(f, -d / 6, -h, d / 3, d);
                        else
                            g.FillPolygon(f, new[] { new PointF(0, -h * 0.7f), new PointF(h, h * 0.7f),
                                new PointF(-h, h * 0.7f) });
                    }
                    else
                        g.FillPolygon(f, new[] { new PointF(0, -h), new PointF(h, 0), new PointF(h * 0.4f, 0),
                            new PointF(h * 0.4f, h), new PointF(-h * 0.4f, h), new PointF(-h * 0.4f, 0),
                            new PointF(-h, 0) });
                    g.Transform = keep;
                    keep.Dispose();
                }
                else if (k == "5Quarters" || k == "5Rating")
                {
                    using (var o = new Pen(ink))
                        g.DrawEllipse(o, x, y, d - 1, d - 1);
                    if (s.Icon > 0)
                        g.FillPie(f, x, y, d - 1, d - 1, -90, 90 * s.Icon);
                }
                else
                {
                    g.FillEllipse(f, x, y, d, d);
                    if (k.IndexOf("Symbols", StringComparison.Ordinal) >= 0)
                    {
                        if (s.Icon == 2)
                            g.DrawLines(n, new[] { new PointF(x + d * 0.26f, y + d * 0.52f),
                                new PointF(x + d * 0.44f, y + d * 0.7f), new PointF(x + d * 0.75f, y + d * 0.32f) });
                        else if (s.Icon == 1)
                        {
                            g.DrawLine(n, c.X, y + d * 0.2f, c.X, y + d * 0.58f);
                            g.DrawLine(n, c.X, y + d * 0.68f, c.X, y + d * 0.8f);
                        }
                        else
                        {
                            g.DrawLine(n, x + d * 0.3f, y + d * 0.3f, x + d * 0.7f, y + d * 0.7f);
                            g.DrawLine(n, x + d * 0.7f, y + d * 0.3f, x + d * 0.3f, y + d * 0.7f);
                        }
                    }
                }
            }

            g.SmoothingMode = old;
        }

        void Button_(Graphics g, Rectangle q)
        {
            int d = (int)Math.Min(16 * dpi * zoom, q.Height - 2);
            if (d < 6 || q.Width < d + 4)
                return;
            var b = new Rectangle(q.Right - d - 2, q.Bottom - d - 2, d, d);
            using (var n = new Pen(Color.FromArgb(171, 171, 171)))
            {
                g.FillRectangle(Brushes.White, b);
                g.DrawRectangle(n, b);
            }

            float c = b.X + d / 2f, y = b.Y + d * 0.4f, w = d * 0.22f;
            g.FillPolygon(Brushes.DimGray,
                new[] { new PointF(c - w, y), new PointF(c + w, y), new PointF(c, y + w * 1.2f) });
        }

        void Letters(Graphics g, Bit b)
        {
            var v = b.Cell;
            var s = b.Seen.Style;
            var q = b.Box;
            const TextFormatFlags bare = TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping
                | TextFormatFlags.NoPadding;
            var f = F(s);
            string t = v.Text.Length > 8000 ? v.Text.Substring(0, 8000) : v.Text, side = s.Side;
            bool wrap = s.Wrap || t.IndexOf('\n') >= 0;
            if (side == "" || side == "general")
                side = v.Middle ? "center" : v.Number ? "right" : "left";
            var ink = (b.Seen.Inked ? null : v.Ink) ?? s.Ink ?? Color.Black;
            if (ink.GetBrightness() > 0.93f && (s.Fill == null || s.Fill.Value.GetBrightness() > 0.93f))
                ink = Color.Black; // white on white would be invisible
            int pad = Math.Max(1, (int)(2 * dpi * zoom)), step = s.Indent * (int)(9 * dpi * zoom),
                lp = pad + (side == "left" ? step : 0), rp = pad + (side == "right" ? step : 0);
            if (b.Seen.Icon >= 0 && side == "left")
                lp += (int)(16 * dpi * zoom);
            if (v.Tail && side == "right")
                rp += TextRenderer.MeasureText(g, ")", f, Size.Empty, bare).Width;
            var box = new Rectangle(q.X + lp, q.Y, Math.Max(1, q.Width - lp - rp), q.Height - 1);
            var keep = g.Clip;
            g.IntersectClip(new Rectangle(q.X, q.Y, q.Width - 1, q.Height));
            try
            {
                if (s.Tick && v.Logic)
                {
                    var m = Math.Min(13 * dpi * zoom, q.Height - 3);
                    float x = q.X + (q.Width - m) / 2,
                        y = s.Up == "top" ? q.Y + 2 : s.Up == "center" ? q.Y + (q.Height - m) / 2 : q.Bottom - m - 3;
                    bool on = t == "TRUE";
                    using (var n = new Pen(ink, Math.Max(1.2f, m / 10)))
                    {
                        g.DrawRectangle(n, x, y, m, m);
                        if (on)
                        {
                            using (var w = new SolidBrush(ink))
                                g.FillRectangle(w, x, y, m, m);
                            using (var w = new Pen(ink.GetBrightness() > 0.6f ? Color.Black : Color.White,
                                n.Width * 1.2f))
                                g.DrawLines(w, new[] { new PointF(x + m * 0.22f, y + m * 0.52f),
                                    new PointF(x + m * 0.42f, y + m * 0.72f),
                                    new PointF(x + m * 0.8f, y + m * 0.28f) });
                        }
                    }

                    return;
                }

                if (s.Turn != 0)
                {
                    Slanted(g, t, f, ink, s, side, q);
                    return;
                }

                if (v.Runs != null && !v.Number)
                {
                    Mixed(g, v.Runs, s, ink, side, box, wrap);
                    return;
                }

                if (!wrap && (v.Number || s.Shrink))
                {
                    int w = TextRenderer.MeasureText(g, t, f, Size.Empty, bare).Width;
                    if (w > box.Width && v.Number && s.Format == "General" && !s.Shrink)
                    {
                        string to = null;
                        for (int d = 9; d >= 0 && to == null; d--)
                        {
                            string x = v.Value.ToString(d == 0 ? "0" : "0." + new string ('#', d));
                            if (TextRenderer.MeasureText(g, x, f, Size.Empty, bare).Width <= box.Width)
                                to = x;
                        }

                        for (int d = 5; d >= 0 && to == null; d--)
                        {
                            string x = v.Value.ToString("0" + (d == 0 ? "" : "." + new string ('#', d)) + "E+00");
                            if (TextRenderer.MeasureText(g, x, f, Size.Empty, bare).Width <= box.Width)
                                to = x;
                        }

                        if (to != null)
                        {
                            t = to;
                            w = 0;
                        }
                    }

                    if (w > box.Width)
                    {
                        float less = s.Shrink ? Math.Max(0.1f, (float)box.Width / w) : (float)box.Width / w;
                        if (s.Shrink || less > 0.8f)
                            f = F(s, less * 0.98f);
                        else
                        {
                            t = new string ('#', Math.Max(1,
                                box.Width / Math.Max(1, TextRenderer.MeasureText(g, "#", f, Size.Empty, bare).Width)));
                            v = null;
                        }
                    }
                } // cut-off digits would show a wrong number

                var fl = bare | (wrap ? TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl
                    : TextFormatFlags.SingleLine);
                if (s.Up == "top")
                    fl |= TextFormatFlags.Top;
                else if (!wrap)
                    fl |= s.Up == "center" || s.Up == "distributed"
                        || s.Up == "justify" ? TextFormatFlags.VerticalCenter : TextFormatFlags.Bottom;
                else
                {
                    int h = TextRenderer.MeasureText(g, t, f, new Size(box.Width, int.MaxValue), fl).Height,
                        dy = Math.Max(0, s.Up == "center" ? (box.Height - h) / 2 : box.Height - h);
                    if (s.Up != "justify" && s.Up != "distributed")
                    {
                        box.Y += dy;
                        box.Height -= dy;
                    }
                }

                if (v != null && v.Lead.Length > 0)
                {
                    int cut = v.Lead.IndexOf('\u0002');
                    TextRenderer.DrawText(g, v.Lead.Substring(0, cut), f, box, ink, fl);
                    TextRenderer.DrawText(g, v.Lead.Substring(cut + 1), f, box, ink, fl | TextFormatFlags.Right);
                    return;
                }

                fl |= side == "right" ? TextFormatFlags.Right : side == "center" || side == "centerContinuous"
                    || side == "distributed" ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left;
                if (side == "center" && !wrap && q != b.At)
                {
                    int w = TextRenderer.MeasureText(g, t, f, Size.Empty, bare).Width;
                    box = new Rectangle(b.At.X + b.At.Width / 2 - w / 2 - 1, box.Y, w + 2, box.Height);
                } // centred on its own cell, even when it runs over the next

                if (side == "fill" && t.Length > 0)
                {
                    int w = Math.Max(1, TextRenderer.MeasureText(g, t, f, Size.Empty, bare).Width),
                        times = Math.Min(300, box.Width / w);
                    if (times > 1)
                        t = string.Concat(Enumerable.Repeat(t, times));
                }

                TextRenderer.DrawText(g, t, f, box, ink, fl);
            }
            finally
            {
                g.Clip = keep;
                keep.Dispose();
            }
        }

        static void Slanted(Graphics g, string t, Font f, Color ink, Style_ s, string side, Rectangle q)
        {
            using (var br = new SolidBrush(ink))
            using (var sf = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            }

            )
            {
                if (s.Turn == 255)
                    t = string.Join("\n", t.Select(c => c.ToString()));
                int turn = s.Turn == 255 ? 0 : s.Turn <= 90 ? -s.Turn : s.Turn - 90;
                var m = g.MeasureString(t, f, 100000, sf);
                double a = Math.Abs(turn) * Math.PI / 180;
                float w = (float)(m.Width * Math.Cos(a) + m.Height * Math.Sin(a)),
                    h = (float)(m.Width * Math.Sin(a) + m.Height * Math.Cos(a));
                float x = side == "right" ? q.Right - w / 2 - 3 : side == "left"
                    && s.Side != "" ? q.X + w / 2 + 2 : q.X + q.Width / 2f,
                    y = s.Up == "top" ? q.Y + h / 2 + 1 : s.Up == "center" ? q.Y + q.Height / 2f : q.Bottom - h / 2 - 2;
                var old = g.Transform;
                g.TranslateTransform(x, y);
                g.RotateTransform(turn);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.DrawString(t, f, br, 0, 0, sf);
                g.Transform = old;
                old.Dispose();
            }
        }

        // Text with several fonts or colours in one cell.
        void Mixed(Graphics g, List<Run> runs, Style_ cell, Color ink, string side, Rectangle box, bool wrap)
        {
            const TextFormatFlags bare = TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping
                | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            var rows = new List<List<Tuple<string, Font, Color, Size>>>
            {
                new List<Tuple<string, Font, Color, Size>>()
            };
            int x = 0;
            foreach (var r in runs)
            {
                var s = r.Style ?? cell;
                var f = F(s);
                var c = r.Style == null ? ink : s.Ink ?? ink;
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                    r.Text.Replace("\r", ""), wrap ? "\n|[^\\s]+|[^\\S\n]+" : "[^\n]+"))
                {
                    if (m.Value == "\n")
                    {
                        rows.Add(new List<Tuple<string, Font, Color, Size>>());
                        x = 0;
                        continue;
                    }

                    var z = TextRenderer.MeasureText(g, m.Value, f, Size.Empty, bare);
                    if (wrap && x > 0 && x + z.Width > box.Width)
                    {
                        rows.Add(new List<Tuple<string, Font, Color, Size>>());
                        x = 0;
                        if (m.Value.Trim().Length == 0)
                            continue;
                    }

                    rows[rows.Count - 1].Add(Tuple.Create(m.Value, f, c, z));
                    x += z.Width;
                }
            }

            int line = F(cell).Height, all = rows.Sum(r => r.Count == 0 ? line : r.Max(w => w.Item4.Height)),
                y = cell.Up == "top" ? box.Y : cell.Up == "center" ? box.Y + Math.Max(0, (box.Height - all) / 2)
                : box.Y + (wrap ? Math.Max(0, box.Height - all) : box.Height - all);
            foreach (var r in rows)
            {
                int h = r.Count == 0 ? line : r.Max(w => w.Item4.Height), wide = r.Sum(w => w.Item4.Width),
                    at = side == "right" ? box.Right - wide : side.StartsWith("center")
                    ? box.X + (box.Width - wide) / 2 : box.X;
                foreach (var w in r)
                {
                    TextRenderer.DrawText(g, w.Item1, w.Item2, new Rectangle(at, y, w.Item4.Width + 2, h), w.Item3,
                        bare | TextFormatFlags.Bottom);
                    at += w.Item4.Width;
                }

                y += h;
            }
        }

        public static string Name_(int c)
        {
            string s = "";
            for (c++; c > 0; c = (c - 1) / 26)
                s = (char)(65 + (c - 1) % 26) + s;
            return s;
        }

        public Cell Now
        {
            get
            {
                return p == null ? null : p[Row, Col];
            }
        }

        public void Go(int r, int c)
        {
            if (p == null)
                return;
            r = Math.Max(0, Math.Min(top.Length - 2, r));
            c = Math.Max(0, Math.Min(left.Length - 2, c));
            foreach (var m in p.Merged)
                if (m.Contains(c, r))
                {
                    r = m.Y;
                    c = m.X;
                    break;
                }

            Row = r;
            Col = c;
            var b = Body;
            int w = b.Width - left[FC], h = b.Height - top[FR];
            if (r >= FR)
            {
                int y = top[r] - top[FR];
                if (y < vs.Value)
                    Set(vs, y);
                else if (top[r + 1] - top[FR] > vs.Value + h)
                    Set(vs, top[r + 1] - top[FR] - h);
            }

            if (c >= FC)
            {
                int x = left[c] - left[FC];
                if (x < hs.Value)
                    Set(hs, x);
                else if (left[c + 1] - left[FC] > hs.Value + w)
                    Set(hs, Math.Min(x, left[c + 1] - left[FC] - w));
            }

            Invalidate();
            if (Moved != null)
                Moved();
        }

        static void Set(ScrollBar s, int v)
        {
            s.Value = Math.Max(0, Math.Min(v, Math.Max(0, s.Maximum - s.LargeChange + 1)));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            var b = Body;
            if (p == null || e.X < b.X || e.Y < b.Y)
                return;
            int x = e.X - b.X, y = e.Y - b.Y;
            Go(Find(top, y < top[FR] ? y : y + vs.Value), Find(left, x < left[FC] ? x : x + hs.Value));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0)
                Zoom(Math.Sign(e.Delta));
            else if ((ModifierKeys & Keys.Shift) != 0)
                Set(hs, hs.Value - e.Delta);
            else
                Set(vs, vs.Value - e.Delta);
        }

        protected override bool IsInputKey(Keys k)
        {
            k &= Keys.KeyCode;
            return k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || k == Keys.Tab
                || base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int r = Row, c = Col, page =
                Math.Max(1, Body.Height / Math.Max(1, (int)(p == null ? 20 : p.High * 96 / 72 * dpi * zoom)) - 2);
            Rectangle m = p != null && p.Starts.TryGetValue(Page.Key(r, c), out m) ? m : new Rectangle(c, r, 1, 1);
            switch (e.KeyCode)
            {
                case Keys.Up:
                    r--;
                    break;
                case Keys.Down:
                case Keys.Enter:
                    r = m.Bottom;
                    break;
                case Keys.Left:
                    c--;
                    break;
                case Keys.Right:
                case Keys.Tab:
                    c = m.Right;
                    break;
                case Keys.PageUp:
                    r -= page;
                    break;
                case Keys.PageDown:
                    r += page;
                    break;
                case Keys.Home:
                    c = 0;
                    if (e.Control)
                        r = 0;
                    break;
                case Keys.End:
                    c = left.Length;
                    if (e.Control)
                        r = top.Length;
                    break;
                default:
                    return;
            }

            Go(r, c);
            e.Handled = true;
        }
    }

    class SheetForm : Form
    {
        static readonly Color Bg = Color.FromArgb(18, 22, 28), Panel_ = Color.FromArgb(28, 34, 42),
            Ink = Color.FromArgb(230, 235, 240), Dim = Color.FromArgb(150, 160, 172),
            Accent = Color.FromArgb(0, 200, 150);
        readonly Book book;
        readonly Grid grid = new Grid
        {
            Dock = DockStyle.Fill
        };
        readonly FlowLayoutPanel tabs = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            BackColor = Bg,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        readonly TextBox line = new TextBox
        {
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Panel_,
            ForeColor = Ink,
            Dock = DockStyle.Fill
        }, find = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Panel_,
            ForeColor = Ink,
            Dock = DockStyle.Right
        };
        readonly Label note = new Label
        {
            Dock = DockStyle.Right,
            ForeColor = Dim,
            TextAlign = ContentAlignment.MiddleRight
        };
        readonly Timer idle = new Timer
        {
            Interval = 5000
        };
        DateTime used = DateTime.UtcNow;
        Point mouse;
        int now;
        readonly float k;
        public static int IdleMinutes = 5;
        public SheetForm(string file, Book b)
        {
            book = b;
            using (var g = CreateGraphics())
                k = g.DpiX / 96f;
            Text = Path.GetFileName(file) + "  (read only)";
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Bg;
            ForeColor = Ink;
            ShowIcon = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;
            var area = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min((int)(1100 * k), area.Width * 8 / 10),
                Math.Min((int)(720 * k), area.Height * 8 / 10));
            MinimumSize = new Size((int)(480 * k), (int)(320 * k));
            find.Width = (int)(210 * k);
            note.Width = (int)((b.Pages.Any(q => q.Drawn) ? 300 : 200) * k);
            find.AccessibleName = "Find";
            line.AccessibleName = "Selected cell";
            var bar = new Panel
            {
                Dock = DockStyle.Top,
                Height = (int)(38 * k),
                BackColor = Panel_,
                Padding = new Padding((int)(12 * k), (int)(9 * k), (int)(10 * k), (int)(5 * k))
            };
            bar.Controls.Add(line);
            bar.Controls.Add(note);
            bar.Controls.Add(find);
            Controls.Add(grid);
            Controls.Add(tabs);
            Controls.Add(bar);
            tabs.Padding = new Padding((int)(6 * k), (int)(4 * k), (int)(6 * k), (int)(6 * k));
            tabs.MaximumSize = new Size(0, (int)(120 * k));
            tabs.AutoScroll = true;
            for (int i = 0; i < b.Pages.Count; i++)
            {
                int n = i;
                var t = new Button
                {
                    Text = b.Pages[i].Name.Replace("&", "&&") + (b.Pages[i].Hidden ? "  (hidden)" : ""),
                    AutoSize = true,
                    FlatStyle = FlatStyle.Flat,
                    ForeColor = Dim,
                    BackColor = Bg,
                    Margin = new Padding((int)(2 * k)),
                    Padding = new Padding((int)(6 * k), (int)(2 * k), (int)(6 * k), (int)(2 * k))
                };
                t.FlatAppearance.BorderSize = 0;
                t.Click += (s, e) =>
                {
                    Turn(n);
                    grid.Focus();
                };
                var tab = b.Pages[i].Tab;
                if (tab != null)
                    t.Paint += (s, e) =>
                    {
                        using (var w = new SolidBrush(tab.Value))
                            e.Graphics.FillRectangle(w, 0, t.Height - (int)(3 * k), t.Width, (int)(3 * k));
                    };
                tabs.Controls.Add(t);
            }

            grid.Moved += () =>
            {
                var c = grid.Now;
                line.Text = c == null ? "" : c.Whole.Replace("\r", "").Replace("\n", "  ");
                note.Text = Grid.Name_(grid.Col) + (grid.Row + 1)
                    + (book.Pages[now].Drawn ? "   (pictures and charts not shown)" : "");
                used = DateTime.UtcNow;
            };
            find.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    Find(find.Text, e.Shift);
                    e.SuppressKeyPress = true;
                }
            };
            find.GotFocus += (s, e) =>
            {
                if (find.Text == Hint)
                {
                    find.Text = "";
                    find.ForeColor = Ink;
                }
            };
            find.LostFocus += (s, e) =>
            {
                if (find.Text == "")
                {
                    find.Text = Hint;
                    find.ForeColor = Dim;
                }
            };
            find.Text = Hint;
            find.ForeColor = Dim;
            idle.Tick += (s, e) =>
            {
                var m = MousePosition;
                if (m != mouse && Bounds.Contains(m))
                    used = DateTime.UtcNow;
                mouse = m;
                if ((DateTime.UtcNow - used).TotalMinutes >= IdleMinutes)
                    Close();
            };
            idle.Start();
            Microsoft.Win32.SystemEvents.SessionSwitch += Lock;
            Shown += (s, e) =>
            {
                Turn(Math.Max(0, b.Pages.FindIndex(q => !q.Hidden)));
                grid.Focus();
            };
        }

        const string Hint = "Find (Ctrl+F)";
        void Lock(object s, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
                try
                {
                    BeginInvoke((Action)Close);
                }
                catch (InvalidOperationException)
                {
                }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Private_.Hide(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Microsoft.Win32.SystemEvents.SessionSwitch -= Lock;
            idle.Dispose();
            Private_.Wipe();
            foreach (var p in book.Pages)
                p.Clear();
            base.OnFormClosed(e);
        }

        public Grid View_
        {
            get
            {
                return grid;
            }
        }

        public int Now_
        {
            get
            {
                return now;
            }
        }

        public void Turn(int i)
        {
            now = i;
            for (int n = 0; n < tabs.Controls.Count; n++)
            {
                tabs.Controls[n].ForeColor = n == i ? Accent : Dim;
                tabs.Controls[n].BackColor = n == i ? Panel_ : Bg;
            }

            grid.Show(book.Pages[i]);
        }

        // Looks through every section, starting after the selected cell.
        public bool Find(string t, bool back)
        {
            if (t.Length == 0 || t == Hint)
                return false;
            var all = book.Pages.SelectMany((p, i) =>
                p.Cells.Where(c => c.Value.Whole.IndexOf(t, StringComparison.CurrentCultureIgnoreCase) >= 0)
                .Select(c => new[] { (long)i, c.Key })).OrderBy(x => x[0]).ThenBy(x => x[1]).ToList();
            if (all.Count == 0)
            {
                note.Text = "Not found";
                return false;
            }

            long here = Page.Key(grid.Row, grid.Col);
            Func<long[], int> side = x => x[0] != now ? x[0].CompareTo(now) : x[1].CompareTo(here);
            var hit = back ? all.LastOrDefault(x => side(x) < 0) ?? all.Last()
                : all.FirstOrDefault(x => side(x) > 0) ?? all[0];
            if (hit[0] != now)
                Turn((int)hit[0]);
            grid.Go((int)(hit[1] >> 20), (int)(hit[1] & 0xFFFFF));
            note.Text = (all.IndexOf(hit) + 1) + " of " + all.Count;
            return true;
        }

        protected override bool ProcessCmdKey(ref Message m, Keys key)
        {
            used = DateTime.UtcNow;
            if (key == (Keys.Control | Keys.F))
            {
                find.Focus();
                find.SelectAll();
                return true;
            }

            if (key == Keys.F3 || key == (Keys.Shift | Keys.F3))
            {
                Find(find.Text, key != Keys.F3);
                return true;
            }

            if (key == Keys.Escape)
            {
                if (find.Focused)
                    grid.Focus();
                return true;
            }

            if (key == (Keys.Control | Keys.C) && grid.Focused)
            {
                var c = grid.Now;
                if (c != null && c.Whole.Length > 0)
                    note.Text = Private_.Copy(c.Whole) ? "Copied for 15 seconds" : "Couldn't copy, try again";
                return true;
            }

            if (key == (Keys.Control | Keys.PageDown) || key == (Keys.Control | Keys.PageUp))
            {
                Turn((now + (key == (Keys.Control | Keys.PageDown) ? 1 : book.Pages.Count - 1)) % book.Pages.Count);
                return true;
            }

            if (key == (Keys.Control | Keys.Oemplus) || key == (Keys.Control | Keys.OemMinus))
            {
                grid.Zoom(key == (Keys.Control | Keys.Oemplus) ? 1 : -1);
                return true;
            }

            return base.ProcessCmdKey(ref m, key);
        }

        // Asks for the password if there is one, and opens the workbook. Null if the user gives up.
        public static SheetForm Ask(IWin32Window owner, string file)
        {
            if (!Book.NeedsPassword(file))
                return new SheetForm(file, Book.Open(file, null));
            string wrong = null;
            while (true)
            {
                string pw;
                using (var d = new PasswordForm(Path.GetFileName(file), wrong))
                {
                    Place(d);
                    if (d.ShowDialog(owner) != DialogResult.OK)
                        return null;
                    pw = d.Typed;
                }

                try
                {
                    Cursor.Current = Cursors.WaitCursor;
                    return new SheetForm(file, Book.Open(file, pw));
                }
                catch (WrongPassword x)
                {
                    wrong = x.Message;
                }
                finally
                {
                    Cursor.Current = Cursors.Default;
                }
            }
        }

        public static Action<Form> Place = f =>
        {
        }; // where SafeSpace wants the password window
        public class PasswordForm : Form
        {
            readonly TextBox box = new TextBox
            {
                UseSystemPasswordChar = true,
                BackColor = Panel_,
                ForeColor = Ink,
                BorderStyle = BorderStyle.FixedSingle,
                AccessibleName = "Workbook password"
            };
            public string Typed
            {
                get
                {
                    return box.Text;
                }
            }

            public PasswordForm(string name, string wrong)
            {
                float k;
                using (var g = CreateGraphics())
                    k = g.DpiX / 96f;
                Func<double, int> P = v => (int)(v * k);
                Text = "Open workbook";
                Font = new Font("Segoe UI", 9.75f);
                AutoScaleMode = AutoScaleMode.None;
                BackColor = Bg;
                ForeColor = Ink;
                ShowIcon = false;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = MinimizeBox = false;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(P(420), P(168));
                var say = new Label
                {
                    Text = wrong ?? "Password for " + name,
                    AutoEllipsis = true,
                    UseMnemonic = false,
                    ForeColor = wrong == null ? Ink : Color.FromArgb(255, 140, 120),
                    Bounds = new Rectangle(P(20), P(18), P(380), P(24))
                };
                box.Bounds = new Rectangle(P(20), P(50), P(380), P(28));
                var show = new CheckBox
                {
                    Text = "Show password",
                    ForeColor = Dim,
                    Bounds = new Rectangle(P(20), P(84), P(200), P(24))
                };
                show.CheckedChanged += (s, e) => box.UseSystemPasswordChar = !show.Checked;
                Func<string, int, DialogResult, Button> b = (t, x, r) =>
                {
                    var q = new Button
                    {
                        Text = t,
                        DialogResult = r,
                        FlatStyle = FlatStyle.Flat,
                        BackColor = Panel_,
                        ForeColor = Ink,
                        Bounds = new Rectangle(P(x), P(122), P(92), P(32))
                    };
                    q.FlatAppearance.BorderColor = r == DialogResult.OK ? Accent : Dim;
                    return q;
                };
                AcceptButton = b("Open", 208, DialogResult.OK);
                CancelButton = b("Cancel", 308, DialogResult.Cancel);
                Controls.AddRange(new Control[] { say, box, show, (Button)AcceptButton, (Button)CancelButton });
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                Private_.Hide(this);
            }
        }
    }

#if ALONE
    // The viewer on its own. With no file given it lists the workbooks on its own drive.
    class Start : Form
    {
        static readonly Color Bg = Color.FromArgb(18, 22, 28), Ink = Color.FromArgb(230, 235, 240),
            Dim = Color.FromArgb(150, 160, 172);
        readonly ListBox list = new ListBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = Color.FromArgb(28, 34, 42),
            ForeColor = Ink,
            IntegralHeight = false
        };
        readonly List<string> files = new List<string>();
        string root;
        public static IEnumerable<string> Books(string exe)
        {
            string home = Path.GetDirectoryName(exe), up = Path.GetDirectoryName(home) ?? home;
            Func<string, IEnumerable<string>> look = d =>
            {
                try
                {
                    return Directory.GetFiles(d, "*.xls?").Where(f => !Path.GetFileName(f).StartsWith("~$"))
                        .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
                }
                catch (Exception)
                {
                    return new string[0];
                }
            };
            return look(up).Concat(look(Path.Combine(up, "Backups"))).Concat(look(home))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        Start()
        {
            float k;
            using (var g = CreateGraphics())
                k = g.DpiX / 96f;
            Func<double, int> P = v => (int)(v * k);
            root = Path.GetDirectoryName(Path.GetDirectoryName(Application.ExecutablePath)) ?? "";
            Text = "Spreadsheet viewer";
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Bg;
            ForeColor = Ink;
            ShowIcon = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(P(460), P(320));
            AllowDrop = true;
            files.AddRange(Books(Application.ExecutablePath));
            list.Items.AddRange(files.Select(f =>
                (object)(f.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? f.Substring(root.Length).TrimStart('\\') : f)).ToArray());
            var say = new Label
            {
                Text = files.Count > 0 ? "Choose a workbook, or drop an .xlsx file here."
                    : "No .xlsx workbooks found on this drive. Drop one here.",
                Bounds = new Rectangle(P(20), P(16), P(420), P(24))
            };
            list.Bounds = new Rectangle(P(20), P(46), P(420), P(200));
            list.ItemHeight = P(24);
            var tip = new Label
            {
                Text = "Read only. Works offline and saves nothing on this PC.",
                ForeColor = Dim,
                Bounds = new Rectangle(P(20), P(270), P(300), P(40))
            };
            var ok = new Button
            {
                Text = "Open",
                FlatStyle = FlatStyle.Flat,
                Bounds = new Rectangle(P(348), P(268), P(92), P(32)),
                Enabled = files.Count > 0
            };
            ok.Click += (s, e) => Pick();
            AcceptButton = ok;
            list.DoubleClick += (s, e) => Pick();
            if (files.Count > 0)
                list.SelectedIndex = 0;
            Controls.AddRange(new Control[] { say, list, tip, ok });
            DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            DragDrop += (s, e) =>
            {
                var f = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (f != null && f.Length > 0)
                    BeginInvoke((Action)(() => Open(f[0])));
            };
        }

        void Pick()
        {
            if (list.SelectedIndex >= 0)
                Open(files[list.SelectedIndex]);
        }

        void Open(string f)
        {
            Hide();
            try
            {
                View(this, f);
            }
            finally
            {
                Show();
                Activate();
            }
        }

        static void View(IWin32Window owner, string f)
        {
            try
            {
                using (var s = SheetForm.Ask(owner, f))
                    if (s != null)
                        s.ShowDialog(owner);
            }
            catch (Exception x)
            {
                MessageBox.Show(owner, x is OutOfMemoryException ? "This workbook is too big for the viewer."
                    : x.Message, "Couldn't open " + Path.GetFileName(f), MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            GC.Collect();
        }

        [STAThread]
        static void Main(string[] a)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                MessageBox.Show("The viewer ran into a problem and will close.", "Spreadsheet viewer");
                Environment.Exit(1);
            };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (a.Length > 0)
                View(null, a[0]);
            else
                Application.Run(new Start());
        }
    }
#endif
}
