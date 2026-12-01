using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace EliteBioRadar
{
    // Colour themes. The app was built in one teal palette; every teal-family colour (cyan hue, green = blue > red) is "chrome" and follows the
    // theme, everything else (bio green, geo amber, footfall violet, warning red, planet and star renders) keeps its meaning and never changes.
    //
    // A theme is seven anchor colours, the same roles as the teal originals: background, panel, border, mid, dim text, text, accent. Any teal
    // colour is moved onto the theme by where it sits among the teal anchors (its lightness picks the pair of anchors it falls between, its
    // saturation how far it leans to the accent), so the 50-odd teal shades in the windows all land on matching shades without a table each.
    //
    // XAML uses {DynamicResource Tb_RRGGBB} (brush) / {DynamicResource Tc_RRGGBB} (colour), keyed by the original teal hex: Apply rewrites those
    // resources and every window repaints at once. Code-built brushes go through Theme.Brush / Theme.Map when they are made (open windows pick
    // the new theme up on their next refresh).
    public static class Theme
    {
        public sealed record Palette(string Name, Color Bg, Color Panel, Color Border, Color Mid, Color Dim, Color Text, Color Accent);

        private static Color H(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        public static readonly Palette[] All =
        {
            new("Teal",        H("#080D0D"), H("#0D1A1A"), H("#1A4444"), H("#4C7373"), H("#88BBBB"), H("#CFE8E8"), H("#00E5FF")),
            new("Elite orange",H("#0B0804"), H("#1A1008"), H("#4A2C10"), H("#7A5530"), H("#C88A50"), H("#FFD9B0"), H("#FF8C1A")),
            new("Ice blue",    H("#070B12"), H("#0C1422"), H("#1E3A5F"), H("#4A6788"), H("#8AA9C9"), H("#DCEBFA"), H("#6FB8FF")),
            new("Navy",        H("#050814"), H("#0A1028"), H("#1C2E66"), H("#44568A"), H("#7F95C8"), H("#D6E2FF"), H("#3D8BFF")),
            new("Deep ocean",  H("#04090E"), H("#08141D"), H("#163A4F"), H("#3E6A80"), H("#7FAFC4"), H("#D2ECF7"), H("#38B6E8")),
            new("Arctic",      H("#081018"), H("#0F1E2C"), H("#2C4E6E"), H("#5F819E"), H("#A3C2DA"), H("#F0F8FF"), H("#A8DCFF")),
            new("Red night",   H("#0A0505"), H("#160A0A"), H("#3F1616"), H("#6A3A36"), H("#A86A64"), H("#E9B8B3"), H("#FF4A3D")),
            new("Emerald",     H("#050B08"), H("#0A1912"), H("#1B4A33"), H("#4B7A63"), H("#8ABFA3"), H("#D3F0E0"), H("#2EE88A")),
            new("Night vision",H("#050904"), H("#0B1609"), H("#23401A"), H("#4E7040"), H("#8DBB78"), H("#D6F2C8"), H("#8CFF3F")),
            new("Gold",        H("#0C0A04"), H("#1A1608"), H("#4A3D12"), H("#7A6B3D"), H("#C4AE72"), H("#FFF0C6"), H("#FFC930")),
            new("Copper",      H("#0C0806"), H("#1A120D"), H("#4A2F21"), H("#7A5844"), H("#C29478"), H("#F6DDCB"), H("#E87F45")),
            new("Purple",      H("#0A0710"), H("#150E22"), H("#3B2766"), H("#66568E"), H("#A896CF"), H("#E9E0FF"), H("#A06BFF")),
            new("Indigo",      H("#080816"), H("#10102A"), H("#2A2A66"), H("#555590"), H("#9A9AD4"), H("#E2E2FF"), H("#7C7CFF")),
            new("Magenta",     H("#0E0610"), H("#1C0C1C"), H("#4A1E44"), H("#7A4E72"), H("#C894BA"), H("#FBDDF0"), H("#FF52B8")),
            new("Graphite",    H("#0B0B0C"), H("#161719"), H("#36393E"), H("#61656C"), H("#A3A8AF"), H("#E8EAED"), H("#D9DDE3")),
            new("Black (OLED)",H("#000000"), H("#070808"), H("#202A2A"), H("#4C6464"), H("#8FB8B8"), H("#E2F0F0"), H("#00E5FF")),
            new("High contrast",H("#000000"), H("#0A0A0A"), H("#5A5A5A"), H("#8A8A8A"), H("#D0D0D0"), H("#FFFFFF"), H("#FFE600")),
        };

        public static Palette Current { get; private set; } = All[0];
        public static event Action? Changed;

        // Every teal colour the XAML refers to by key (generated from the windows' XAML when they were converted; a key missing here would leave
        // that element without a colour, so Apply also accepts keys it is asked for later via Ensure).
        private static readonly string[] XamlHex =
        {
            "00E5FF","1A4444","4C7373","88BBBB","0D1A1A","CFE8E8","446666","0A1616","080D0D","1A3333","0A0F0F","0D2020","153636","CCEEEE",
            "44AAAA","0E1C1C","0A1515","9FD8E0","0A8FA3","0F2A2A","EE0D1A1A","E0062A30","335555","070B0B","E0152426","B8C4C8","B0B8C0",
            "A5D3D3","7FC4E0","9FB2BC","DFE8EC","4FD6C0","5CE0D8","5C6F78","0F2A30","5F7D90","0B1414","0A1A1A","0B1616","0A2A2E","123030",
            "8FB0B8","E00C1A1C","D9F2FF","EAFFF0","E6FBFF","4F7A85","9DB4C9","D6E8F4","DFE8EC","B5D4F4","E6F1FB",
        };

        public static void Apply(string? name)
        {
            Current = All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];
            _brushCache.Clear();
            _valueCache.Clear();
            _chartCache.Clear();
            var res = Application.Current?.Resources;
            if (res != null)
            {
                foreach (var hex in XamlHex.Distinct()) Put(res, hex);
                foreach (var hex in ChartHex)
                {
                    var c = MapChart(H("#" + hex));
                    var b = new SolidColorBrush(c); b.Freeze();
                    res["Tm_" + hex] = b;
                }
            }
            Changed?.Invoke();
        }

        // ------------------------------------------------------------------ System Map (its own blue chrome)

        // The System Map was drawn in a blue palette of its own. Its chrome blues map to theme roles by name (not by the teal rule):
        // background, panel, border/rings/selected button, orbit lines, dim text, mid text, bright text. Body and star colours, the star-orbit
        // pink and the bio / geo / footfall / first-map marks are not in the table and stay as they are.
        private static readonly string[] ChartHex = { "05080F", "0A1220", "08101C", "185FA5", "378ADD", "85B7EB", "B5D4F4", "E6F1FB", "E605080F" };
        private static readonly Dictionary<string, Color> _chartCache = new(StringComparer.OrdinalIgnoreCase);

        public static Color MapChart(string hex)
        {
            if (_chartCache.TryGetValue(hex, out var c)) return c;
            return _chartCache[hex] = MapChart(H(hex));
        }

        public static Color MapChart(Color c)
        {
            var p = Current;
            Color Mix(Color a, Color b, double f) => Color.FromRgb((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));
            Color? o = $"{c.R:X2}{c.G:X2}{c.B:X2}" switch
            {
                "05080F" => p.Bg,
                "0A1220" => p.Panel,
                "08101C" => Mix(p.Bg, p.Panel, 0.6),
                "185FA5" => Mix(p.Border, p.Accent, 0.35),
                "378ADD" => Mix(p.Mid, p.Accent, 0.6),
                "85B7EB" => p.Dim,
                "B5D4F4" => Mix(p.Dim, p.Text, 0.5),
                "E6F1FB" => p.Text,
                _ => null,
            };
            return o is Color m ? Color.FromArgb(c.A, m.R, m.G, m.B) : c;
        }

        private static void Put(ResourceDictionary res, string hex)
        {
            var c = Map(H("#" + hex));
            var b = new SolidColorBrush(c); b.Freeze();
            res["Tb_" + hex] = b;
            res["Tc_" + hex] = c;
        }

        // ------------------------------------------------------------------ code-side helpers

        private static readonly Dictionary<string, SolidColorBrush> _brushCache = new(StringComparer.OrdinalIgnoreCase);

        // A frozen brush for a hex colour, moved onto the current theme when it is a teal chrome colour.
        public static SolidColorBrush Brush(string hex)
        {
            if (_brushCache.TryGetValue(hex, out var b)) return b;
            b = new SolidColorBrush(Map(H(hex))); b.Freeze();
            return _brushCache[hex] = b;
        }

        public static Color Map(string hex) => Map(H(hex));

        // Same for a colour given as a value (code that builds colours from numbers); cached by ARGB, cleared on a theme change.
        private static readonly Dictionary<uint, SolidColorBrush> _valueCache = new();
        public static SolidColorBrush BrushOf(Color c)
        {
            uint k = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            if (_valueCache.TryGetValue(k, out var b)) return b;
            b = new SolidColorBrush(Map(c)); b.Freeze();
            return _valueCache[k] = b;
        }

        // ------------------------------------------------------------------ the mapping

        // Teal family: cyan hue, green and blue both above red and close to each other. Greys (r = g = b) and every other hue are left alone.
        public static bool IsTealFamily(Color c)
        {
            int mx = Math.Max(c.G, c.B);
            return Math.Min(c.G, c.B) > c.R && Math.Abs(c.G - c.B) <= Math.Max(3, 0.15 * mx);
        }

        public static Color Map(Color c)
        {
            if (ReferenceEquals(Current, All[0]) || !IsTealFamily(c)) return c;
            var t = All[0];
            var tChain = new[] { t.Bg, t.Panel, t.Border, t.Mid, t.Dim, t.Text };
            var mChain = new[] { Current.Bg, Current.Panel, Current.Border, Current.Mid, Current.Dim, Current.Text };
            var (h, s, l) = ToHsl(c);

            // chrome: between the two teal anchors around this lightness, carried to the theme's matching pair
            int i = 0;
            while (i < tChain.Length - 2 && ToHsl(tChain[i + 1]).l < l) i++;
            var (_, ts0, tl0) = ToHsl(tChain[i]); var (_, ts1, tl1) = ToHsl(tChain[i + 1]);
            var (mh0, ms0, ml0) = ToHsl(mChain[i]); var (mh1, ms1, ml1) = ToHsl(mChain[i + 1]);
            double f = tl1 - tl0 == 0 ? 0 : (l - tl0) / (tl1 - tl0);
            double fc = Math.Clamp(f, 0, 1);
            double cl = Math.Clamp(ml0 + (ml1 - ml0) * f, 0, 1);
            double sRatio = Lerp(ms0 / Math.Max(0.05, ts0), ms1 / Math.Max(0.05, ts1), fc);
            double cs = Math.Clamp(s * sRatio, 0, 1);
            double ch = LerpHue(mh0, mh1, fc);

            // accent: saturated teal (the cyan family) leans onto the theme accent, keeping its own lightness relative to the teal accent
            var (ah, as_, al) = ToHsl(Current.Accent); var (_, tas, tal) = ToHsl(t.Accent);
            double a = Math.Clamp((s - 0.35) / 0.4, 0, 1);
            double accL = Math.Clamp(l * al / Math.Max(0.05, tal), 0, 1);
            double accS = Math.Clamp(s * as_ / Math.Max(0.05, tas), 0, 1);

            double oh = LerpHue(ch, ah, a), os = Lerp(cs, accS, a), ol = Lerp(cl, accL, a);
            var o = FromHsl(oh, os, ol);
            return Color.FromArgb(c.A, o.R, o.G, o.B);
        }

        private static double Lerp(double x, double y, double f) => x + (y - x) * f;
        private static double LerpHue(double x, double y, double f)
        {
            double d = ((y - x) % 360 + 540) % 360 - 180;
            return (x + d * f + 360) % 360;
        }

        private static (double h, double s, double l) ToHsl(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), l = (mx + mn) / 2, d = mx - mn;
            if (d < 1e-9) return (0, 0, l);
            double s = l > 0.5 ? d / (2 - mx - mn) : d / (mx + mn);
            double h = mx == r ? (g - b) / d + (g < b ? 6 : 0) : mx == g ? (b - r) / d + 2 : (r - g) / d + 4;
            return (h * 60, s, l);
        }

        private static Color FromHsl(double h, double s, double l)
        {
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            double Ch(double t)
            {
                t = (t % 1 + 1) % 1;
                if (t < 1.0 / 6) return p + (q - p) * 6 * t;
                if (t < 0.5) return q;
                if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
                return p;
            }
            double hh = h / 360;
            byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
            return Color.FromRgb(B(Ch(hh + 1.0 / 3)), B(Ch(hh)), B(Ch(hh - 1.0 / 3)));
        }

        public static bool IsTeal => ReferenceEquals(Current, All[0]);
        public static (double h, double s, double l) Hsl(Color c) => ToHsl(c);

        public static string Hex(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }
}
