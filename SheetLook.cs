// How a workbook looks: borders, tables, conditional formatting, and numbers and dates in their own format.
// Everything is worked out from the file alone. Formulas are only read far enough to decide on a colour.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SafeSpace
{
    class Edge
    {
        public Color Ink;
        public float Wide = 1;
        public int Kind;
        public static Edge Heavier(Edge a, Edge b)
        {
            return a == null || b != null && b.Wide > a.Wide ? b : a;
        }
    } // 0 solid, 1 dashed, 2 dotted, 3 double

    // Part of a look: only what is set changes anything.
    class Coat
    {
        public Color? Fill, Ink;
        public bool? Bold, Italic, Under, Strike;
        public Edge L, T, R, B, V, H;
        public Coat Over(Coat o)
        {
            if (o == null)
                return this;
            Fill = o.Fill ?? Fill;
            Ink = o.Ink ?? Ink;
            Bold = o.Bold ?? Bold;
            Italic = o.Italic ?? Italic;
            Under = o.Under ?? Under;
            Strike = o.Strike ?? Strike;
            L = o.L ?? L;
            T = o.T ?? T;
            R = o.R ?? R;
            B = o.B ?? B;
            return this;
        }
    }

    class Style_
    {
        public Color? Fill, Fill2, Ink;
        public float Angle;
        public bool Bold, Italic, Strike, Under, Wrap, Shrink, OwnInk, Tick;
        public float Size = 11;
        public string Format = "General", Side = "", Up = "", Face = "";
        public int Indent, Turn;
        public Edge L, T, R, B, Rise, Fall;
        public bool Edged
        {
            get
            {
                return L != null || T != null || R != null || B != null || Rise != null || Fall != null;
            }
        }

        public Style_ Copy()
        {
            return (Style_)MemberwiseClone();
        }
    }

    class Run
    {
        public string Text;
        public Style_ Style;
    }

    class Cell
    {
        public string Text = "", Full, Lead = "";
        public Style_ Style;
        public bool Number, Middle, Tail, Fault, Logic;
        public Color? Ink;
        public double Value;
        public List<Run> Runs;
        public string Whole
        {
            get
            {
                return Full ?? Text;
            }
        }
    }

    // What the grid draws for one cell, once tables and conditional formatting are added to its own style.
    class Seen
    {
        public Style_ Style;
        public Edge L, T, R, B;
        public double Bar = -1;
        public Color BarInk;
        public int Icon = -1, Icons = 3;
        public string IconKind = "";
        public bool Filter, Bare, Inked;
    }

    class Table
    {
        public Rectangle At;
        public int Heads = 1, Totals;
        public bool Rows, Cols, First, Last, Filter;
        public int[] Gone = new int[0];
        public HashSet<int> NoButton = new HashSet<int>();
        public Dictionary<string, Coat> Coats;
        public Dictionary<string, int> Steps = new Dictionary<string, int>();
        int Step(string k)
        {
            int v;
            return Steps.TryGetValue(k, out v) ? v : 1;
        }

        int Hidden(int r)
        {
            int i = Array.BinarySearch(Gone, r);
            i = i < 0 ? ~i : i;
            return i > 0 && Heads > 0 && Gone[0] == At.Y ? i - 1 : i;
        } // filtered rows don't count, so the stripes stay even

        // Later parts win, in the order Excel uses.
        public Coat Look(int r, int c)
        {
            if (Coats == null || !At.Contains(c, r))
                return null;
            var o = new Coat();
            int y = r - At.Y, x = c - At.X, h = At.Height;
            bool head = y < Heads, total = !head && y >= h - Totals;
            Put(o, "wholeTable", At, r, c);
            var body = new Rectangle(At.X, At.Y + Heads, At.Width, Math.Max(0, h - Heads - Totals));
            if (!head && !total)
            {
                if (Cols)
                {
                    int a = Step("firstColumnStripe"), b = Step("secondColumnStripe"), i = x % (a + b);
                    bool one = i < a;
                    int from = c - (one ? i : i - a);
                    Put(o, one ? "firstColumnStripe" : "secondColumnStripe",
                        new Rectangle(from, body.Y, one ? a : b, body.Height), r, c);
                }

                if (Rows)
                {
                    int a = Step("firstRowStripe"), b = Step("secondRowStripe"), i = (y - Heads - Hidden(r)) % (a + b);
                    bool one = i < a;
                    int from = r - (one ? i : i - a);
                    Put(o, one ? "firstRowStripe" : "secondRowStripe",
                        new Rectangle(At.X, from, At.Width, one ? a : b), r, c);
                }
            }

            if (Last && x == At.Width - 1)
                Put(o, "lastColumn", new Rectangle(c, At.Y, 1, h), r, c);
            if (First && x == 0)
                Put(o, "firstColumn", new Rectangle(c, At.Y, 1, h), r, c);
            if (head)
                Put(o, "headerRow", new Rectangle(At.X, At.Y, At.Width, Heads), r, c);
            if (total)
                Put(o, "totalRow", new Rectangle(At.X, At.Bottom - Totals, At.Width, Totals), r, c);
            return o;
        }

        void Put(Coat o, string part, Rectangle a, int r, int c)
        {
            Coat p;
            if (!Coats.TryGetValue(part, out p))
                return;
            o.Over(new Coat { Fill = p.Fill, Ink = p.Ink, Bold = p.Bold, Italic = p.Italic, Under = p.Under,
                Strike = p.Strike, L = c == a.X ? p.L : p.V, R = c == a.Right - 1 ? p.R : p.V, T = r == a.Y ? p.T : p.H,
                B = r == a.Bottom - 1 ? p.B : p.H });
        }

        // Excel's own table designs. W and B are the theme's white and black, A its accent, C the accent after it. The
        // number lightens or darkens.
        // For each part: fill, text, bold, then borders (left, top, right, bottom, between columns, between rows) as
        // width and colour.
        static readonly string[] Plans =
        {
            "whole ink=A-25 t=1A b=1A|head ink=A-25 bold b=1A|total ink=A-25 bold t=1A|first ink=A-25 bold|last "
                + "ink=A-25 bold|row1 fill=A80|col1 fill=A80",
            "whole ink=B l=1A t=1A r=1A b=1A|head fill=A ink=W bold|total ink=B bold t=4A|first ink=B bold|last "
                + "ink=B bold|row1 t=1A|row2 t=1A|col1 l=1A|col2 l=1A",
            "whole ink=B l=1A t=1A r=1A b=1A v=1A h=1A|head ink=B bold b=2A|total ink=B bold t=4A|first ink=B "
                + "bold|last ink=B bold|row1 fill=A80|col1 fill=A80",
            "whole ink=B l=1A40 t=1A40 r=1A40 b=1A40 h=1A40|head fill=A ink=W bold|total ink=B bold t=4A|first "
                + "ink=B bold|last ink=B bold|row1 fill=A80|col1 fill=A80",
            "whole fill=A80 ink=B v=1W h=1W|head fill=A ink=W bold b=3W|total fill=A ink=W bold t=3W|first fill=A "
                + "ink=W bold|last fill=A ink=W bold|row1 fill=A60|col1 fill=A60",
            "whole ink=B t=2B b=2B|head fill=A ink=W bold b=2B|total t=4B|first fill=A ink=W bold|last fill=A "
                + "ink=W bold|row1 fill=W-15|col1 fill=W-15",
            "whole fill=A80 ink=B l=1A40 t=1A40 r=1A40 b=1A40 v=1A40 h=1A40|head ink=B bold|total ink=B bold "
                + "t=2A|first ink=B bold|last ink=B bold|row1 fill=A60|col1 fill=A60",
            "whole fill=A ink=W|head fill=B ink=W bold b=2W|total fill=A-50 ink=W bold t=2W|first fill=A-25 ink=W "
                + "bold r=2W|last fill=A-25 ink=W bold l=2W|row1 fill=A-25|col1 fill=A-25",
            "whole fill=A80|head fill=C ink=W|total ink=B bold t=4B|first ink=B bold|last ink=B bold|row1 "
                + "fill=A60|col1 fill=A60"
        };
        const string Dark = "whole fill=B45 ink=W|head fill=B ink=W bold b=2W|total fill=B15 ink=W bold t=2W|first "
            + "fill=B25 ink=W bold r=2W|last fill=B25 ink=W bold l=2W|row1 fill=B25|col1 fill=B25";
        static readonly Dictionary<string, string> Parts = new Dictionary<string, string>
        {
            {
                "whole",
                "wholeTable"
            },
            {
                "head",
                "headerRow"
            },
            {
                "total",
                "totalRow"
            },
            {
                "first",
                "firstColumn"
            },
            {
                "last",
                "lastColumn"
            },
            {
                "row1",
                "firstRowStripe"
            },
            {
                "row2",
                "secondRowStripe"
            },
            {
                "col1",
                "firstColumnStripe"
            },
            {
                "col2",
                "secondColumnStripe"
            }
        };
        public static Dictionary<string, Coat> Design(string name, Func<int, double, Color> theme)
        {
            var m = Regex.Match(name ?? "", @"^TableStyle(Light|Medium|Dark)(\d{1,2})$");
            if (!m.Success)
                return null;
            int n = int.Parse(m.Groups[2].Value), at;
            string kind = m.Groups[1].Value;
            if (n < 1 || n > (kind == "Light" ? 21 : kind == "Medium" ? 28 : 11))
                return null;
            int i = (n - 1) % 7;
            string plan;
            if (kind == "Dark" && n > 7)
            {
                plan = Plans[8];
                at = n == 8 ? 0 : 4 + (n - 9) * 2;
            }
            else
            {
                plan = Plans[(kind == "Light" ? 0 : kind == "Medium" ? 3 : 7) + (n - 1) / 7];
                at = i == 0 ? 0 : 3 + i;
            }

            if (kind == "Dark" && n == 1)
                plan = Dark;
            if (kind == "Medium" && n == 15)
                plan = plan.Replace("t=2B b=2B|head", "l=1B t=2B r=1B b=2B v=1B h=1B|head");
            Func<string, Color> ink = s =>
            {
                double t = s.Length > 1 ? int.Parse(s.Substring(1), CultureInfo.InvariantCulture) / 100.0 : 0;
                if (s[0] == 'W')
                    return theme(0, t);
                if (s[0] == 'B')
                    return theme(1, t);
                if (at > 0)
                    return theme(at + (s[0] == 'C' ? 1 : 0), t);
                // the first design of each group is black, white and grey
                return t == 0.8 ? theme(0, -0.15) : t == 0.6 ? theme(0, -0.35) : theme(1, 0);
            };
            var all = new Dictionary<string, Coat>();
            foreach (var p in plan.Split('|'))
            {
                var w = p.Split(' ');
                var c = new Coat();
                foreach (var x in w.Skip(1))
                {
                    if (x == "bold")
                    {
                        c.Bold = true;
                        continue;
                    }

                    string v = x.Substring(x.IndexOf('=') + 1);
                    if (x.StartsWith("fill"))
                    {
                        c.Fill = ink(v);
                        continue;
                    }

                    if (x.StartsWith("ink"))
                    {
                        c.Ink = ink(v);
                        continue;
                    }

                    var e = new Edge
                    {
                        Ink = ink(v.Substring(1)),
                        Wide = v[0] == '4' ? 3 : v[0] - '0',
                        Kind = v[0] == '4' ? 3 : 0
                    };
                    switch (x[0])
                    {
                        case 'l':
                            c.L = e;
                            break;
                        case 't':
                            c.T = e;
                            break;
                        case 'r':
                            c.R = e;
                            break;
                        case 'b':
                            c.B = e;
                            break;
                        case 'v':
                            c.V = e;
                            break;
                        case 'h':
                            c.H = e;
                            break;
                    }
                }

                all[Parts[w[0]]] = c;
            }

            return all;
        }
    }

    class Stop_
    {
        public string Kind = "", Value = "";
        public Color Ink;
        public bool Above;
    }

    // One rule of conditional formatting.
    class Rule
    {
        public List<Rectangle> On = new List<Rectangle>();
        public string Kind = "", Op = "", Text = "", Icons = "";
        public List<string> F = new List<string>();
        public Coat Look;
        public bool Stop, Percent, Bottom, Above = true, Equal, Reverse, Bare, Dead;
        public int Order, Rank = 10, Spread;
        public List<Stop_> Stops = new List<Stop_>();
        public Color BarInk = Color.SteelBlue;
        double[] sorted;
        Dictionary<string, int> times;
        double mean, dev;
        public bool Covers(int r, int c)
        {
            foreach (var q in On)
                if (q.Contains(c, r))
                    return true;
            return false;
        }

        IEnumerable<Cell> Cells(Page p)
        {
            foreach (var k in p.Cells)
                if (Spent(p, On.Count) && k.Value.Text.Length > 0 && Covers((int)(k.Key >> 20), (int)(k.Key & 0xFFFFF)))
                    yield return k.Value;
        }

        public static bool Spent(Page p, int n)
        {
            if ((p.Work += n) > 50000000)
                throw new CantRead();
            return true;
        } // a workbook built to keep the viewer busy stops here

        void Numbers(Page p)
        {
            if (sorted != null)
                return;
            sorted = Cells(p).Where(x => x.Number).Select(x => x.Value).OrderBy(x => x).ToArray();
            if (sorted.Length > 0)
            {
                mean = sorted.Average();
                dev = Math.Sqrt(sorted.Sum(x => (x - mean) * (x - mean)) / Math.Max(1, sorted.Length));
            }
        }

        double Level(Page p, Stop_ s, int r, int c)
        {
            int n = sorted.Length;
            double lo = sorted[0], hi = sorted[n - 1], v;
            double.TryParse(s.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            switch (s.Kind)
            {
                case "min":
                case "autoMin":
                    return s.Kind == "autoMin" ? Math.Min(0, lo) : lo;
                case "max":
                case "autoMax":
                    return s.Kind == "autoMax" ? Math.Max(0, hi) : hi;
                case "percent":
                    return lo + (hi - lo) * v / 100;
                case "percentile":
                {
                    double at = Math.Max(0, Math.Min(1, v / 100)) * (n - 1);
                    int i = (int)at;
                    return i + 1 < n ? sorted[i] + (sorted[i + 1] - sorted[i]) * (at - i) : sorted[i];
                }
            }

            if (s.Value.Length == 0
                || double.TryParse(s.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                return v;
            return Calc.Num(new Calc(p, s.Value, 0, 0).Run());
        }

        // Returns true when the rule applies. Bars, scales and icons go straight into what is drawn.
        public bool Try(Page p, int r, int c, Cell v, Seen o)
        {
            string t = v == null ? "" : v.Whole;
            bool num = v != null && v.Number;
            int dr = r - On.Min(q => q.Y), dc = c - On.Min(q => q.X);
            switch (Kind)
            {
                case "expression":
                    return F.Count > 0 && Calc.Yes(new Calc(p, F[0], dr, dc).Run());
                case "cellIs":
                {
                    if (F.Count == 0)
                        return false;
                    object x = Calc.Of(v), a = new Calc(p, F[0], dr, dc).Run(),
                        b = F.Count > 1 ? new Calc(p, F[1], dr, dc).Run() : null;
                    if (x is Fault || a is Fault || b is Fault)
                        return false;
                    if (x == null && a is double && Op != "equal" && Op != "notEqual" && Op != "lessThan"
                        && Op != "lessThanOrEqual" && Op != "between" && Op != "notBetween")
                        x = 0.0;
                    int k = Calc.Order(x, a);
                    switch (Op)
                    {
                        case "equal":
                            return k == 0;
                        case "notEqual":
                            return k != 0;
                        case "greaterThan":
                            return k > 0;
                        case "greaterThanOrEqual":
                            return k >= 0;
                        case "lessThan":
                            return k < 0;
                        case "lessThanOrEqual":
                            return k <= 0;
                        case "between":
                        case "notBetween":
                        {
                            if (Calc.Order(a, b) > 0)
                            {
                                var s = a;
                                a = b;
                                b = s;
                            }

                            bool within = Calc.Order(x, a) >= 0 && Calc.Order(x, b) <= 0;
                            return within == (Op == "between");
                        }
                    }

                    return false;
                }

                case "containsText":
                    return Text.Length > 0 && t.IndexOf(Text, StringComparison.CurrentCultureIgnoreCase) >= 0;
                case "notContainsText":
                    return t.IndexOf(Text, StringComparison.CurrentCultureIgnoreCase) < 0;
                case "beginsWith":
                    return Text.Length > 0 && t.StartsWith(Text, StringComparison.CurrentCultureIgnoreCase);
                case "endsWith":
                    return Text.Length > 0 && t.EndsWith(Text, StringComparison.CurrentCultureIgnoreCase);
                case "containsBlanks":
                    return t.Trim().Length == 0;
                case "notContainsBlanks":
                    return t.Trim().Length > 0;
                case "containsErrors":
                    return v != null && v.Fault;
                case "notContainsErrors":
                    return v == null || !v.Fault;
                case "duplicateValues":
                case "uniqueValues":
                    if (t.Length == 0)
                        return false;
                    if (times == null)
                    {
                        times = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
                        foreach (var x in Cells(p))
                        {
                            int n;
                            string k = Same(x);
                            times.TryGetValue(k, out n);
                            times[k] = n + 1;
                        }
                    }

                    int seen;
                    times.TryGetValue(Same(v), out seen);
                    return Kind == "duplicateValues" ? seen > 1 : seen == 1;
                case "timePeriod":
                    return num && Period(v.Value);
            }

            if (!num)
                return false;
            Numbers(p);
            if (sorted.Length == 0)
                return false;
            int all = sorted.Length;
            switch (Kind)
            {
                case "top10":
                {
                    int n = Math.Max(1, Math.Min(all, Percent ? (int)(all * (long)Rank / 100) : Rank));
                    return Bottom ? v.Value <= sorted[n - 1] : v.Value >= sorted[all - n];
                }

                case "aboveAverage":
                {
                    double line = mean + (Above ? 1 : -1) * Spread * dev;
                    return Equal && v.Value == line || (Above ? v.Value > line : v.Value < line);
                }

                case "colorScale":
                {
                    if (Stops.Count < 2)
                        return false;
                    var at = Stops.Select(s => Level(p, s, r, c)).ToArray();
                    int i = 0;
                    while (i < at.Length - 2 && v.Value > at[i + 1])
                        i++;
                    double w = at[i + 1] - at[i],
                        f = w <= 0 ? (v.Value > at[i] ? 1 : 0) : Math.Max(0, Math.Min(1, (v.Value - at[i]) / w));
                    Color x = Stops[i].Ink, y = Stops[i + 1].Ink;
                    var s_ = o.Style.Copy();
                    s_.Fill = Color.FromArgb((int)(x.R + (y.R - x.R) * f), (int)(x.G + (y.G - x.G) * f),
                        (int)(x.B + (y.B - x.B) * f));
                    s_.Fill2 = null;
                    o.Style = s_;
                    return true;
                }

                case "dataBar":
                {
                    if (Stops.Count < 2)
                        return false;
                    double lo = Level(p, Stops[0], r, c), hi = Level(p, Stops[1], r, c);
                    o.Bar = hi <= lo ? 0 : Math.Max(0, Math.Min(1, (v.Value - lo) / (hi - lo)));
                    o.BarInk = BarInk;
                    o.Bare |= Bare;
                    return true;
                }

                case "iconSet":
                {
                    if (Stops.Count < 3)
                        return false;
                    int i = 0;
                    for (int k = 1; k < Stops.Count; k++)
                    {
                        double at = Level(p, Stops[k], r, c);
                        if (Stops[k].Above ? v.Value > at : v.Value >= at)
                            i = k;
                    }

                    o.Icon = Reverse ? Stops.Count - 1 - i : i;
                    o.Icons = Stops.Count;
                    o.IconKind = Icons;
                    o.Bare |= Bare;
                    return true;
                }
            }

            return false;
        }

        static string Same(Cell x)
        {
            return x.Number ? "n" + x.Value.ToString("R", CultureInfo.InvariantCulture) : "t" + x.Whole;
        }

        bool Period(double v)
        {
            if (v < 60 || v > 2958465)
                return false;
            DateTime d = DateTime.FromOADate(Math.Floor(v)), t = DateTime.Today, w = t.AddDays(-(int)t.DayOfWeek);
            switch (Op)
            {
                case "today":
                    return d == t;
                case "yesterday":
                    return d == t.AddDays(-1);
                case "tomorrow":
                    return d == t.AddDays(1);
                case "last7Days":
                    return d <= t && d > t.AddDays(-7);
                case "thisWeek":
                    return d >= w && d < w.AddDays(7);
                case "lastWeek":
                    return d >= w.AddDays(-7) && d < w;
                case "nextWeek":
                    return d >= w.AddDays(7) && d < w.AddDays(14);
            }

            int m = (d.Year - t.Year) * 12 + d.Month - t.Month;
            return Op == "thisMonth" && m == 0 || Op == "lastMonth" && m == -1 || Op == "nextMonth" && m == 1;
        }
    }

    class Fault
    {
        public static readonly Fault It = new Fault();
    } // an error value, such as #N/A

    class CantRead : Exception
    {
    } // a formula this small reader doesn't know

    // Works out the short formulas that conditional formatting uses, such as =$D2="Paid" or =MOD(ROW(),2)=0. It never
    // changes or calls anything.
    class Calc
    {
        readonly Page p;
        readonly string s;
        readonly int dr, dc;
        int at, deep, work;
        static readonly Regex Ref = new Regex(@"\G(\$?)([A-Za-z]{1,3})(\$?)(\d{1,7})(?![A-Za-z0-9_(.])"),
            Name = new Regex(@"\G[A-Za-z_][A-Za-z0-9_.]*"), Number = new Regex(@"\G(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?");
        public Calc(Page p, string formula, int dr, int dc)
        {
            this.p = p;
            s = formula.Length > 2000 ? "" : formula;
            this.dr = dr;
            this.dc = dc;
            if (s.Length == 0)
                throw new CantRead();
            if (s[0] == '=')
                at = 1;
        }

        public object Run()
        {
            var v = Compare();
            Space();
            if (at < s.Length)
                throw new CantRead();
            return One(v);
        }

        public static object Of(Cell c)
        {
            return c == null || c.Whole.Length == 0 ? null : c.Fault ? Fault.It : c.Number ? c.Value : c.Logic
                ? (object)(c.Whole == "TRUE") : c.Whole;
        }

        public static double Num(object v)
        {
            if (v == null)
                return 0;
            if (v is double)
                return (double)v;
            if (v is bool)
                return (bool)v ? 1 : 0;
            double d;
            if (v is string && double.TryParse((string)v, NumberStyles.Any, CultureInfo.CurrentCulture, out d))
                return d;
            throw new CantRead();
        }

        public static bool Yes(object v)
        {
            return !(v is Fault) && !(v is string) && Num(v) != 0;
        }

        static string Txt(object v)
        {
            return v == null ? "" : v is bool ? ((bool)v ? "TRUE" : "FALSE")
                : Convert.ToString(v, CultureInfo.CurrentCulture);
        }

        // Excel puts numbers before text, and text before TRUE and FALSE.
        public static int Order(object a, object b)
        {
            if (a == null)
                a = b is string ? "" : b is bool ? false : (object)0.0;
            if (b == null)
                b = a is string ? "" : a is bool ? false : (object)0.0;
            Func<object, int> k = v => v is double ? 0 : v is string ? 1 : 2;
            if (k(a) != k(b))
                return k(a).CompareTo(k(b));
            return a is double ? ((double)a).CompareTo((double)b) : a is string
                ? string.Compare((string)a, (string)b, StringComparison.CurrentCultureIgnoreCase)
                : ((bool)a).CompareTo((bool)b);
        }

        void Space()
        {
            while (at < s.Length && char.IsWhiteSpace(s[at]))
                at++;
        }

        bool Eat(string t)
        {
            Space();
            if (string.CompareOrdinal(s, at, t, 0, t.Length) != 0)
                return false;
            at += t.Length;
            return true;
        }

        object One(object v)
        {
            if (!(v is Rectangle))
                return v;
            var q = (Rectangle)v;
            if (q.Width != 1 || q.Height != 1)
                throw new CantRead();
            return Of(p[q.Y, q.X]);
        }

        object Compare()
        {
            if (++deep > 40)
                throw new CantRead();
            var a = Join();
            while (true)
            {
                string op = null;
                foreach (var x in new[]
                {
                    "<>",
                    "<=",
                    ">=",
                    "=",
                    "<",
                    ">"
                }

                )
                    if (Eat(x))
                    {
                        op = x;
                        break;
                    }

                if (op == null)
                    break;
                object l = One(a), r = One(Join());
                if (l is Fault || r is Fault)
                {
                    a = Fault.It;
                    continue;
                }

                int k = Order(l, r);
                a = op == "=" ? k == 0 : op == "<>" ? k != 0 : op == "<" ? k < 0 : op == ">" ? k > 0 : op == "<="
                    ? k <= 0 : k >= 0;
            }

            deep--;
            return a;
        }

        object Join()
        {
            var a = Sum();
            while (Eat("&"))
            {
                object l = One(a), r = One(Sum());
                a = l is Fault || r is Fault ? (object)Fault.It : Txt(l) + Txt(r);
            }

            return a;
        }

        object Sum()
        {
            var a = Times();
            while (true)
            {
                bool plus = Eat("+");
                if (!plus && !Eat("-"))
                    return a;
                a = Do(a, Times(), (x, y) => plus ? x + y : x - y);
            }
        }

        object Times()
        {
            var a = Power();
            while (true)
            {
                bool mul = Eat("*");
                if (!mul && !Eat("/"))
                    return a;
                var b = Power();
                a = !mul && !(One(b) is Fault) && Num(One(b)) == 0 ? Fault.It : Do(a, b, (x, y) => mul ? x * y : x / y);
            }
        }

        object Power()
        {
            var a = Sign();
            while (Eat("^"))
                a = Do(a, Sign(), Math.Pow);
            while (Eat("%"))
                a = Do(a, 100.0, (x, y) => x / y);
            return a;
        }

        object Sign()
        {
            if (++deep > 40)
                throw new CantRead();
            object v;
            if (Eat("-"))
                v = Do(0.0, Sign(), (x, y) => x - y);
            else if (Eat("+"))
                v = Sign();
            else
                v = Atom();
            deep--;
            return v;
        }

        object Do(object a, object b, Func<double, double, double> f)
        {
            a = One(a);
            b = One(b);
            return a is Fault || b is Fault ? (object)Fault.It : f(Num(a), Num(b));
        }

        object Atom()
        {
            Space();
            if (at >= s.Length)
                throw new CantRead();
            if (Eat("("))
            {
                var v = Compare();
                if (!Eat(")"))
                    throw new CantRead();
                return v;
            }

            if (s[at] == '"')
            {
                var t = new StringBuilder();
                for (at++; at < s.Length; at++)
                {
                    if (s[at] == '"')
                    {
                        if (at + 1 < s.Length && s[at + 1] == '"')
                            at++;
                        else
                        {
                            at++;
                            return t.ToString();
                        }
                    }

                    t.Append(s[at]);
                }

                throw new CantRead();
            }

            var n = Number.Match(s, at);
            if (n.Success)
            {
                at += n.Length;
                return double.Parse(n.Value, CultureInfo.InvariantCulture);
            }

            var q = Spot();
            if (q != null)
            {
                if (at < s.Length && s[at] == ':')
                {
                    at++;
                    var z = Spot();
                    if (z == null)
                        throw new CantRead();
                    return Rectangle.Union(q.Value, z.Value);
                }

                return q.Value;
            }

            var w = Name.Match(s, at);
            if (!w.Success)
                throw new CantRead();
            at += w.Length;
            string f = w.Value.ToUpperInvariant();
            if (f == "TRUE" && !Eat("("))
                return true;
            if (f == "FALSE" && !Eat("("))
                return false;
            if (!Eat("("))
                throw new CantRead();
            var a = new List<object>();
            if (!Eat(")"))
                do
                {
                    Space();
                    if (at < s.Length && (s[at] == ',' || s[at] == ')'))
                        a.Add(null);
                    else
                        a.Add(Compare());
                    if (a.Count > 60)
                        throw new CantRead();
                }
                while (Eat(","));
            if (a.Count > 0 && s[at - 1] != ')' && !Eat(")") || at > s.Length)
                throw new CantRead();
            return Call(f, a);
        }

        Rectangle? Spot()
        {
            var m = Ref.Match(s, at);
            if (!m.Success)
                return null;
            int c = 0, r = int.Parse(m.Groups[4].Value) - 1;
            foreach (char ch in m.Groups[2].Value.ToUpperInvariant())
                c = c * 26 + ch - 64;
            c--;
            if (m.Groups[1].Length == 0)
                c += dc;
            if (m.Groups[3].Length == 0)
                r += dr;
            if (r >= 2097152 || c >= 32768)
                throw new CantRead();
            r = (r + 1048576) % 1048576;
            c = (c + 16384) % 16384;
            at += m.Length;
            return new Rectangle(c, r, 1, 1);
        }

        IEnumerable<object> Each(object v)
        {
            if (!(v is Rectangle))
            {
                yield return v;
                yield break;
            }

            var q = (Rectangle)v;
            int bottom = Math.Min(q.Bottom, p.Rows), right = Math.Min(q.Right, p.Cols);
            for (int r = q.Y; r < bottom; r++)
                for (int c = q.X; c < right; c++)
                {
                    if (++work > 20000)
                        throw new CantRead();
                    Rule.Spent(p, 1);
                    yield return Of(p[r, c]);
                }
        }

        object Call(string f, List<object> a)
        {
            Func<int, object> v = i => i < a.Count ? One(a[i]) : null;
            Func<int, double> d = i => Num(v(i));
            Func<int, string> t = i => Txt(v(i));
            Func<int, int, int> n = (i, or) => i < a.Count ? (int)Math.Max(-1e6, Math.Min(1e6, d(i))) : or;
            switch (f)
            {
                case "ROW":
                    return a.Count == 0 ? p.AtRow + 1.0 : ((Rectangle)a[0]).Y + 1.0;
                case "COLUMN":
                    return a.Count == 0 ? p.AtCol + 1.0 : ((Rectangle)a[0]).X + 1.0;
                case "TODAY":
                    return DateTime.Today.ToOADate();
                case "NOW":
                    return DateTime.Now.ToOADate();
                case "ISERROR":
                case "ISERR":
                case "ISNA":
                    return v(0) is Fault;
                case "IFERROR":
                    return v(0) is Fault ? v(1) : v(0);
                case "ISBLANK":
                    return v(0) == null;
                case "ISNUMBER":
                    return v(0) is double;
                case "ISTEXT":
                    return v(0) is string;
                case "AND":
                case "OR":
                {
                    bool any = false, all = true;
                    foreach (var x in a.SelectMany(Each))
                    {
                        if (x is Fault)
                            return x;
                        if (x == null || x is string)
                            continue;
                        bool y = Num(x) != 0;
                        any |= y;
                        all &= y;
                    }

                    return f == "AND" ? all : any;
                }

                case "SUM":
                case "MIN":
                case "MAX":
                case "AVERAGE":
                case "COUNT":
                {
                    double sum = 0, lo = double.MaxValue, hi = double.MinValue;
                    int k = 0;
                    foreach (var x in a.SelectMany(Each))
                    {
                        if (x is Fault)
                            return x;
                        if (!(x is double))
                            continue;
                        double y = (double)x;
                        sum += y;
                        lo = Math.Min(lo, y);
                        hi = Math.Max(hi, y);
                        k++;
                    }

                    return f == "COUNT" ? k : f == "SUM" ? sum : k == 0 ? (f == "AVERAGE" ? (object)Fault.It : 0.0)
                        : f == "MIN" ? lo : f == "MAX" ? hi : sum / k;
                }

                case "COUNTA":
                    return (double)a.SelectMany(Each).Count(x => x != null);
                case "COUNTBLANK":
                    return (double)a.SelectMany(Each).Count(x => x == null);
                case "COUNTIF":
                {
                    var want = v(1);
                    if (want is string && Regex.IsMatch((string)want, "[*?<>=]"))
                        throw new CantRead();
                    return (double)Each(a[0]).Count(x => x != null && !(x is Fault) && Order(x, want) == 0);
                }
            }

            for (int i = 0; i < a.Count; i++)
                if (v(i) is Fault)
                    return Fault.It;
            switch (f)
            {
                case "NOT":
                    return !Yes(v(0));
                case "IF":
                    return Yes(v(0)) ? v(1) : a.Count > 2 ? v(2) : false;
                case "LEN":
                    return (double)t(0).Length;
                case "UPPER":
                    return t(0).ToUpper();
                case "LOWER":
                    return t(0).ToLower();
                case "TRIM":
                    return Regex.Replace(t(0).Trim(' '), " +", " ");
                case "EXACT":
                    return t(0) == t(1);
                case "LEFT":
                    return t(0).Substring(0, Math.Max(0, Math.Min(t(0).Length, n(1, 1))));
                case "RIGHT":
                {
                    int k = Math.Max(0, Math.Min(t(0).Length, n(1, 1)));
                    return t(0).Substring(t(0).Length - k);
                }

                case "MID":
                {
                    int b = Math.Max(0, Math.Min(t(0).Length, n(1, 1) - 1));
                    return t(0).Substring(b, Math.Max(0, Math.Min(t(0).Length - b, n(2, 0))));
                }

                case "SEARCH":
                case "FIND":
                {
                    int i = t(1).IndexOf(t(0), Math.Max(0, Math.Min(t(1).Length, n(2, 1) - 1)),
                        f == "FIND" ? StringComparison.Ordinal : StringComparison.CurrentCultureIgnoreCase);
                    return i < 0 ? (object)Fault.It : i + 1.0;
                }

                case "ABS":
                    return Math.Abs(d(0));
                case "INT":
                    return Math.Floor(d(0));
                case "ROUND":
                    return Math.Round(d(0), Math.Max(0, Math.Min(15, n(1, 0))), MidpointRounding.AwayFromZero);
                case "MOD":
                    return d(1) == 0 ? (object)Fault.It : d(0) - d(1) * Math.Floor(d(0) / d(1));
                case "ISEVEN":
                    return Math.Truncate(d(0)) % 2 == 0;
                case "ISODD":
                    return Math.Truncate(d(0)) % 2 != 0;
                case "VALUE":
                    return d(0);
                case "YEAR":
                case "MONTH":
                case "DAY":
                case "WEEKDAY":
                case "EDATE":
                {
                    double x = d(0);
                    if (x < 60 || x > 2900000)
                        return Fault.It;
                    var y = DateTime.FromOADate(x);
                    if (f == "EDATE")
                        return y.AddMonths(Math.Max(-1200, Math.Min(1200, n(1, 0)))).ToOADate();
                    if (f == "WEEKDAY")
                    {
                        int k = (int)y.DayOfWeek;
                        return n(1, 1) == 2 ? (k + 6) % 7 + 1.0 : n(1, 1) == 3 ? (k + 6) % 7 : k + 1.0;
                    }

                    return (double)(f == "YEAR" ? y.Year : f == "MONTH" ? y.Month : y.Day);
                }
            }

            throw new CantRead();
        }
    }

    // Shows a stored number the way its format asks for: dates, times, money, percent, fractions and leading zeros.
    static class Format_
    {
        public const string ShortDate = "\u0001date", DateTime_ = "\u0001both";
        static readonly CultureInfo Here = CultureInfo.CurrentCulture;
        static readonly Dictionary<string, Color> Names = new Dictionary<string,
            Color>(StringComparer.OrdinalIgnoreCase)
        {
            {
                "Red",
                Color.Red
            },
            {
                "Blue",
                Color.Blue
            },
            {
                "Green",
                Color.Lime
            },
            {
                "Black",
                Color.Black
            },
            {
                "White",
                Color.White
            },
            {
                "Cyan",
                Color.Cyan
            },
            {
                "Magenta",
                Color.Magenta
            },
            {
                "Yellow",
                Color.Yellow
            }
        };
        public static string Built(int id)
        {
            switch (id)
            {
                case 1:
                    return "0";
                case 2:
                    return "0.00";
                case 3:
                    return "#,##0";
                case 4:
                    return "#,##0.00";
                case 5:
                    return "$#,##0_);($#,##0)";
                case 6:
                    return "$#,##0_);[Red]($#,##0)";
                case 7:
                    return "$#,##0.00_);($#,##0.00)";
                case 8:
                    return "$#,##0.00_);[Red]($#,##0.00)";
                case 9:
                    return "0%";
                case 10:
                    return "0.00%";
                case 11:
                    return "0.00E+00";
                case 12:
                    return "# ?/?";
                case 13:
                    return "# ??/??";
                case 14:
                    return ShortDate;
                case 15:
                    return "d-mmm-yy";
                case 16:
                    return "d-mmm";
                case 17:
                    return "mmm-yy";
                case 18:
                    return "h:mm AM/PM";
                case 19:
                    return "h:mm:ss AM/PM";
                case 20:
                    return "h:mm";
                case 21:
                    return "h:mm:ss";
                case 22:
                    return DateTime_;
                case 37:
                    return "#,##0_);(#,##0)";
                case 38:
                    return "#,##0_);[Red](#,##0)";
                case 39:
                    return "#,##0.00_);(#,##0.00)";
                case 40:
                    return "#,##0.00_);[Red](#,##0.00)";
                case 41:
                    return "_(* #,##0_);_(* (#,##0);_(* \"-\"_);_(@_)";
                case 42:
                    return "_($* #,##0_);_($* (#,##0);_($* \"-\"_);_(@_)";
                case 43:
                    return "_(* #,##0.00_);_(* (#,##0.00);_(* \"-\"??_);_(@_)";
                case 44:
                    return "_($* #,##0.00_);_($* (#,##0.00);_($* \"-\"??_);_(@_)";
                case 45:
                    return "mm:ss";
                case 46:
                    return "[h]:mm:ss";
                case 47:
                    return "mm:ss.0";
                case 48:
                    return "##0.0E+0";
                case 49:
                    return "@";
            }

            return id >= 27 && id <= 36 || id >= 50 && id <= 58 ? ShortDate : "General";
        }

        static string[] Split(string f)
        {
            var l = new List<string>();
            var t = new StringBuilder();
            bool q = false;
            for (int i = 0; i < f.Length; i++)
            {
                char c = f[i];
                if (c == '\\' && i + 1 < f.Length)
                {
                    t.Append(c).Append(f[++i]);
                    continue;
                }

                if (c == '"')
                    q = !q;
                if (c == ';' && !q)
                {
                    l.Add(t.ToString());
                    t.Clear();
                }
                else
                    t.Append(c);
            }

            l.Add(t.ToString());
            return l.ToArray();
        }

        static string Plain(string f)
        {
            var t = new StringBuilder();
            bool q = false;
            for (int i = 0; i < f.Length; i++)
            {
                char c = f[i];
                if (c == '"')
                {
                    q = !q;
                    continue;
                }

                if (!q && c == '\\' && i + 1 < f.Length)
                {
                    t.Append(f[++i]);
                    continue;
                }

                if (!q && (c == '_' || c == '*') && i + 1 < f.Length)
                {
                    i++;
                    continue;
                }

                if (!q && c == '[')
                {
                    int e = f.IndexOf(']', i);
                    if (e > 0)
                    {
                        if (i + 1 < f.Length && f[i + 1] == '$')
                            t.Append(f.Substring(i + 2, e - i - 2).Split('-')[0]);
                        i = e;
                        continue;
                    }
                }

                t.Append(c);
            }

            return t.ToString();
        }

        public static string General(double v, string raw)
        {
            decimal m;
            double a = Math.Abs(v);
            if (a != 0 && (a >= 1e11 || a < 1e-9))
                return v.ToString(a >= 1e11 && a < 1e15 && v == Math.Floor(v) ? "0" : "0.#####E+00", Here);
            return decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out m)
                ? Math.Round(m, 10).ToString("0.##########", Here) : raw;
        }

        // Text can have a format too. The fourth part is for text, and leaving it empty hides the cell.
        public static void Words(Cell c, string format)
        {
            var p = Split(format);
            if (p.Length < 4)
                return;
            string f = p[3];
            if (f.Trim() == "@" || f == "General")
                return;
            string t = Plain(f.Replace("@", "\u0002")).Replace("\u0002", c.Text);
            if (t.Trim() != c.Text)
            {
                c.Full = c.Text;
                c.Text = t.Trim();
            }
        }

        public static void Number(Cell c, string raw, string format, bool from1904)
        {
            double v;
            c.Number = true;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out v) || double.IsNaN(v)
                || double.IsInfinity(v))
            {
                c.Text = raw;
                c.Number = false;
                return;
            }

            c.Value = v;
            try
            {
                Show(c, raw, v, format, from1904);
            }
            catch (FormatException)
            {
                c.Text = General(v, raw);
            }
            catch (OverflowException)
            {
                c.Text = raw;
            }
            catch (ArgumentException)
            {
                c.Text = raw;
            }
        }

        static void Show(Cell c, string raw, double v, string format, bool from1904)
        {
            if (format == ShortDate || format == DateTime_)
            {
                var d = Day(v, from1904);
                c.Text = v < 0 || v > 2958466 ? raw : format == ShortDate ? d.ToString("d", Here)
                    : d.ToString("d", Here) + " " + d.ToString("H:mm", Here);
                return;
            }

            if (format == "General" || format == "@" || format.Length == 0)
            {
                c.Text = General(v, raw);
                return;
            }

            var p = Split(format);
            string f = null;
            bool abs = false;
            var ask = new Regex(@"^((?:\[[^\]]*\])*?)\[(<=|>=|<>|<|>|=)(-?\d+\.?\d*)\]");
            bool asked = p.Any(x => ask.IsMatch(x));
            if (asked)
            {
                foreach (var x in p)
                {
                    var m = ask.Match(x);
                    if (!m.Success)
                    {
                        f = f ?? x;
                        break;
                    }

                    double n = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                    string o = m.Groups[2].Value;
                    if (o == "<" ? v < n : o == ">" ? v > n : o == "<=" ? v <= n : o == ">=" ? v >= n : o == "="
                        ? v == n : v != n)
                    {
                        f = m.Groups[1].Value + x.Substring(m.Length);
                        break;
                    }
                }

                if (f == null)
                {
                    c.Text = General(v, raw);
                    return;
                }
            }
            else
            {
                int i = v < 0 && p.Length > 1 ? 1 : v == 0 && p.Length > 2 ? 2 : 0;
                abs = i == 1;
                f = p[i];
            }

            var ink = Regex.Match(f, @"\[(Red|Blue|Green|Black|White|Cyan|Magenta|Yellow|Color ?(\d{1,2}))\]",
                RegexOptions.IgnoreCase);
            if (ink.Success)
            {
                Color k;
                int n;
                if (Names.TryGetValue(ink.Groups[1].Value, out k))
                    c.Ink = k;
                else if (int.TryParse(ink.Groups[2].Value, out n) && n >= 1 && n <= 56)
                    c.Ink = Book.Classic(n - 1);
                f = f.Remove(ink.Index, ink.Length);
            }

            if (f.Trim().Length == 0)
            {
                c.Full = General(v, raw);
                c.Text = "";
                return;
            } // an empty format hides the number, as in Excel

            string bare = Regex.Replace(f, "\"[^\"]*\"|\\\\.|\\[[$][^\\]]*\\]|_.|\\*.", ""),
                low = bare.ToLowerInvariant();
            int g = low.IndexOf("general", StringComparison.Ordinal);
            if (g >= 0)
            {
                int at = f.IndexOf("general", StringComparison.OrdinalIgnoreCase);
                c.Text = Plain(f.Substring(0, at) + "\u0002" + f.Substring(at + 7))
                    .Replace("\u0002", General(abs ? Math.Abs(v) : v, raw.TrimStart(abs ? '-' : ' '))).Trim();
                return;
            }

            if (Regex.IsMatch(low, "[dyhs]") || low.IndexOf('m') >= 0 && low.IndexOfAny(new[] { '0', '#', '?' }) < 0)
            {
                c.Text = v < 0 || v > 2958466 ? "########" : Dates(v, f, from1904);
                return;
            }

            if (low.IndexOfAny(new[] { '0', '#', '?' }) < 0)
            {
                c.Text = Plain(f).Replace("@", raw).Trim();
                if (c.Text != raw)
                    c.Full = General(v, raw);
                return;
            }

            decimal w;
            if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out w))
            {
                c.Text = raw;
                return;
            }

            if (abs)
                w = Math.Abs(w);
            c.Tail = Regex.IsMatch(f, @"_.\s*$");
            int star = Star(f);
            if (star >= 0 && Regex.Replace(f.Substring(0, star), "\"[^\"]*\"|\\\\.|\\[[^\\]]*\\]|_.", "")
                .IndexOfAny(new[] { '0', '#', '?' }) < 0)
            {
                c.Lead = Plain(f.Substring(0, star)).Trim();
                f = f.Substring(star + 2);
            }

            f = Scaled(f, ref w);
            string body;
            if (Regex.IsMatch(bare, @"[?#0]/[?#0-9]"))
                body = Fraction(w, f, bare);
            else if (low.IndexOf("e+", StringComparison.Ordinal) >= 0
                || low.IndexOf("e-", StringComparison.Ordinal) >= 0)
                body = v.ToString(Regex.Match(bare, @"[0#?.,]+[eE][+-]0+").Value.Replace('?', '#'), Here);
            else
                body = w.ToString(Net(f), Here).Trim();
            c.Text = c.Lead + body;
            if (c.Lead.Length == 0)
                c.Lead = "";
            else
                c.Lead = c.Lead + "\u0002" + body;
        }

        // Commas at the end of the digits mean thousands or millions.
        static string Scaled(string f, ref decimal w)
        {
            bool q = false;
            int last = -1;
            for (int i = 0; i < f.Length; i++)
            {
                if (f[i] == '"')
                    q = !q;
                else if (q)
                    continue;
                else if (f[i] == '\\' || f[i] == '_' || f[i] == '*')
                    i++;
                else if ("0#?".IndexOf(f[i]) >= 0)
                    last = i;
            }

            if (last < 0)
                return f;
            int n = 0;
            while (last + 1 + n < f.Length && f[last + 1 + n] == ',')
                n++;
            if (n > 0)
                f = f.Remove(last + 1, n);
            for (; n > 0; n--)
                w /= 1000;
            return f;
        }

        static int Star(string f)
        {
            bool q = false;
            for (int i = 0; i < f.Length - 1; i++)
            {
                if (f[i] == '"')
                    q = !q;
                else if (!q && (f[i] == '\\' || f[i] == '_'))
                    i++;
                else if (!q && f[i] == '*')
                    return i;
            }

            return -1;
        }

        // Labels and separators written into the format, such as (000) 000-0000 or 000-00-0000, are kept because .NET
        // reads them the same way.
        static string Net(string f)
        {
            string n = Regex.Replace(f, @"\[\$([^\-\]]*)[^\]]*\]", "\"$1\"");
            bool q = false;
            var t = new StringBuilder();
            for (int i = 0; i < n.Length; i++)
            {
                char c = n[i];
                if (c == '"')
                    q = !q;
                if (!q)
                {
                    if (c == '\\' && i + 1 < n.Length)
                    {
                        t.Append(c).Append(n[++i]);
                        continue;
                    }

                    if ((c == '_' || c == '*') && i + 1 < n.Length)
                    {
                        i++;
                        continue;
                    }

                    if (c == '[')
                    {
                        int e = n.IndexOf(']', i);
                        if (e > 0)
                        {
                            i = e;
                            continue;
                        }
                    }

                    if (c == '?')
                        c = '#';
                    if (c == '\'')
                        t.Append('\\');
                }

                t.Append(c);
            }

            return t.ToString();
        }

        static string Fraction(decimal w, string f, string bare)
        {
            var m = Regex.Match(bare, @"([?#0]+)\s*/\s*([?#0]+|\d+)");
            bool minus = w < 0;
            w = Math.Abs(w);
            bool whole = Regex.IsMatch(bare.Substring(0, m.Index), "[#0?]");
            long top, bottom = 1, n;
            decimal part = whole ? w - Math.Floor(w) : w;
            int fix;
            if (part > 1000000)
                return w.ToString(Here);
            if (int.TryParse(m.Groups[2].Value, out fix) && fix > 0)
            {
                bottom = fix;
                top = (long)Math.Round(part * fix, MidpointRounding.AwayFromZero);
            }
            else
            {
                int most = m.Groups[2].Length == 1 ? 9 : m.Groups[2].Length == 2 ? 99 : 999;
                decimal best = decimal.MaxValue;
                top = 0;
                for (n = 1; n <= most; n++)
                {
                    long k = (long)Math.Round(part * n, MidpointRounding.AwayFromZero);
                    decimal off = Math.Abs(part - (decimal)k / n);
                    if (off < best)
                    {
                        best = off;
                        top = k;
                        bottom = n;
                    }

                    if (off == 0)
                        break;
                }
            }

            long one = whole ? (long)Math.Floor(w) : 0;
            if (whole && top == bottom)
            {
                one++;
                top = 0;
            }

            return (minus ? "-" : "") + (top == 0 ? one.ToString() : (one > 0 ? one + " " : "") + top + "/" + bottom);
        }

        static DateTime Day(double v, bool from1904)
        {
            v = Math.Max(0, Math.Min(2958465.99999, v));
            return from1904 ? new DateTime(1904, 1, 1).AddDays(Math.Min(v, 2957003))
                : DateTime.FromOADate(v < 60 ? v + 1 : v);
        }

        static string Dates(double v, string f, bool from1904)
        {
            if (f.IndexOf("[$-F800]", StringComparison.OrdinalIgnoreCase) >= 0)
                return Day(v, from1904).ToLongDateString();
            if (f.IndexOf("[$-F400]", StringComparison.OrdinalIgnoreCase) >= 0)
                return Day(v, from1904).ToLongTimeString();
            var k = new List<string>();
            foreach (Match m in Regex.Matches(f,
                "\"[^\"]*\"?|\\\\.|_.|\\*.|\\[[^\\]]*\\]|AM/PM|A/P|y+|m+|d+|h+|s+(?:\\.0+)?|.",
                RegexOptions.IgnoreCase | RegexOptions.Singleline))
                k.Add(m.Value);
            bool half = k.Any(x => x.Equals("AM/PM", StringComparison.OrdinalIgnoreCase)
                || x.Equals("A/P", StringComparison.OrdinalIgnoreCase)),
                parts = f.IndexOf("s.0", StringComparison.OrdinalIgnoreCase) >= 0;
            double step = parts ? 86400000.0 : 86400.0;
            v = Math.Round(v * step) / step;
            var d = Day(v, from1904);
            d = parts ? d : d.AddMilliseconds(500);
            d = parts ? d : new DateTime(d.Year, d.Month, d.Day, d.Hour, d.Minute, d.Second);
            var t = new StringBuilder();
            var n = Here.DateTimeFormat;
            Func<int, int, char> near = (i, way) =>
            {
                for (i += way; i >= 0 && i < k.Count; i += way)
                {
                    string x = k[i].ToLowerInvariant().TrimStart('[');
                    if (x.Length > 0 && "hsymd".IndexOf(x[0]) >= 0 && k[i][0] != '"')
                        return x[0];
                }

                return ' ';
            };
            for (int i = 0; i < k.Count; i++)
            {
                string x = k[i], l = x.ToLowerInvariant();
                int w = l.Length;
                char c = l[0];
                if (c == '"')
                    t.Append(x.Trim('"'));
                else if (c == '\\')
                    t.Append(x.Substring(1));
                else if ((c == '_' || c == '*') && w > 1)
                {
                }
                else if (c == '[')
                {
                    string z = l.Trim('[', ']');
                    if (z.Length > 0 && (z.Trim('h').Length == 0 || z.Trim('m').Length == 0 || z.Trim('s').Length == 0))
                        t.Append(((long)Math.Floor(v * (z[0] == 'h' ? 24 : z[0] == 'm' ? 1440 : 86400)
                            + 1e-6)).ToString(
                            new string ('0', z.Length)));
                }
                else if (l == "am/pm")
                    t.Append(d.Hour < 12 ? "AM" : "PM");
                else if (l == "a/p")
                    t.Append(d.Hour < 12 ? "A" : "P");
                else if (c == 'y')
                    t.Append(w <= 2 ? (d.Year % 100).ToString("00") : d.Year.ToString("0000"));
                else if (c == 'd')
                    t.Append(w == 1 ? d.Day.ToString() : w == 2 ? d.Day.ToString("00") : w == 3
                        ? n.GetAbbreviatedDayName(d.DayOfWeek) : n.GetDayName(d.DayOfWeek));
                else if (c == 'h')
                {
                    int h = half ? (d.Hour + 11) % 12 + 1 : d.Hour;
                    t.Append(h.ToString(w == 1 ? "0" : "00"));
                }
                else if (c == 's')
                {
                    int dot = l.IndexOf('.');
                    t.Append(d.Second.ToString((dot < 0 ? w : dot) == 1 ? "0" : "00"));
                    if (dot > 0)
                        t.Append("." + d.Millisecond.ToString("000").PadRight(9, '0')
                            .Substring(0, Math.Min(9, w - dot - 1)));
                }
                else if (c == 'm')
                {
                    if (w <= 2 && (near(i, -1) == 'h' || near(i, 1) == 's'))
                        t.Append(d.Minute.ToString(w == 1 ? "0" : "00"));
                    else
                        t.Append(w == 1 ? d.Month.ToString() : w == 2 ? d.Month.ToString("00") : w == 3
                            ? n.GetAbbreviatedMonthName(d.Month) : w == 5 ? n.GetMonthName(d.Month).Substring(0, 1)
                            : n.GetMonthName(d.Month));
                }
                else if (c != '@')
                    t.Append(x);
            }

            return t.ToString().Trim();
        }
    }
}
