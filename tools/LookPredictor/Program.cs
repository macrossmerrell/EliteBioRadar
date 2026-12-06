// Predictor test: does any journal field predict a body's in-game look?
//
//   dotnet run --project tools/LookPredictor -c Release [-- --journals <folder>] [--perms 2000]
//
// Labels (game looks): (1) the SeenLooks table in PlanetRenderer.cs (set from game screenshots), (2) every landable body marked RIGHT in
// LookVerdicts.log, using the look the app draws for it (tools/LookHarness/out/current.txt, so run `LookHarness snapshot current` first).
// Features come straight from the journal Scan events. Everything is judged against permutation nulls (labels shuffled), with the
// family-wise maximum over all tests, so "looks interesting" is not mistaken for "is real".
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

static partial class P
{
    sealed class Body
    {
        public string Name = "", Sys = "", Class = "", Volc = "", AtmoType = "", StarType = "", Source = "";
        public long SA; public int ID;
        public bool Landable, Tidal;
        public double? Grav, Temp, Press, Mass, Radius, Dist, Tilt, Rot, SMA, Ecc, Ice, Rock, Metal, StarTemp, Flux;
        public Dictionary<string, double> Mat = new();
        // labels
        public double Bright, Warm, Sat, Con, Rust, BrAmt, Crater;
        public double[] T => new[] { Bright, Warm, Sat, Con, Rust, BrAmt, Crater };
    }
    static readonly string[] TNames = { "brightness", "warmth(R-B)", "saturation", "contrast", "rust", "bright-patch", "craters" };

    static int Main(string[] argv)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        string journals = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games", "Frontier Developments", "Elite Dangerous");
        int perms = 2000; string only = ""; bool physics = false, seenOnly = false;
        for (int i = 0; i < argv.Length - 1; i++) { if (argv[i] == "--journals") journals = argv[i + 1]; if (argv[i] == "--perms") perms = int.Parse(argv[i + 1]); if (argv[i] == "--only") only = argv[i + 1]; }
        physics = argv.Contains("--physics"); seenOnly = argv.Contains("--seen");
        string root = Root();

        // ---- labels
        var labels = new Dictionary<string, (string src, double[] t)>(StringComparer.OrdinalIgnoreCase);
        string cur = Path.Combine(root, @"tools\LookHarness\out\current.txt");
        if (File.Exists(cur))
            foreach (var l in File.ReadAllLines(cur))
            {
                var p = l.Split('\t', 3);
                if (p.Length < 3 || p[1] != "RIGHT" || !p[2].StartsWith("land ") || p[2].Contains("[ICY") ) continue; // icy crust looks use other parameters
                var kv = Regex.Matches(p[2], @"(\w+)=(\S+)").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
                if (!kv.TryGetValue("Light", out var lc) || !kv.ContainsKey("Contrast")) continue;
                var c = HexRgb(lc);
                labels[p[0]] = ("right", Describe(c, D(kv, "Contrast"), D(kv, "RustAmt"), D(kv, "BrightAmt"), D(kv, "CraterAmt")));
            }
        string src = File.ReadAllText(Path.Combine(root, @"src\EliteBioRadar\PlanetRenderer.cs"));
        foreach (Match m in Regex.Matches(src, @"\[""([^""]+)""\]\s*=\s*new\(\((\d+), (\d+), (\d+)\), \(\d+, \d+, \d+\), \(\d+, \d+, \d+\), \(\d+, \d+, \d+\), ([\d.]+), ([\d.]+), ([\d.]+), ([\d.]+)"))
        {
            var c = (int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value));
            labels[m.Groups[1].Value] = ("seen", Describe(c, D(m.Groups[5].Value), D(m.Groups[6].Value), D(m.Groups[7].Value), D(m.Groups[8].Value)));
        }
        Console.WriteLine($"labels: {labels.Count} bodies ({labels.Values.Count(v => v.src == "seen")} from SeenLooks, {labels.Values.Count(v => v.src == "right")} RIGHT-marked)");

        // ---- journals
        var latest = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var starsBySys = new Dictionary<string, List<(double dist, string type, double temp, double rad)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(journals, "Journal*.log").OrderBy(File.GetLastWriteTimeUtc))
        {
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            string? line;
            while ((line = r.ReadLine()) != null)
            {
                if (!line.Contains("\"event\":\"Scan\"")) continue;
                JsonDocument d;
                try { d = JsonDocument.Parse(line); } catch { continue; }
                var e = d.RootElement;
                string name = Str(e, "BodyName"); if (name.Length == 0) continue;
                latest[name] = e.Clone();
            }
        }
        foreach (var (name, e) in latest)
            if (e.TryGetProperty("StarType", out var st))
            {
                string sys = Str(e, "StarSystem");
                if (!starsBySys.TryGetValue(sys, out var l)) starsBySys[sys] = l = new();
                l.Add((Num(e, "DistanceFromArrivalLS") ?? 1e9, st.GetString() ?? "", Num(e, "SurfaceTemperature") ?? 0, Num(e, "Radius") ?? 0));
            }

        var bodies = new List<Body>();
        foreach (var (name, (srcTag, t)) in labels)
        {
            if (!latest.TryGetValue(name, out var e) || e.TryGetProperty("StarType", out _)) continue;
            var b = new Body { Name = name, Source = srcTag, Sys = Str(e, "StarSystem"), SA = (long)(Num(e, "SystemAddress") ?? 0), ID = (int)(Num(e, "BodyID") ?? -1),
                Class = Str(e, "PlanetClass"), Landable = e.TryGetProperty("Landable", out var ld) && ld.ValueKind == JsonValueKind.True,
                Tidal = e.TryGetProperty("TidalLock", out var tl) && tl.ValueKind == JsonValueKind.True,
                Volc = Str(e, "Volcanism"), AtmoType = Str(e, "AtmosphereType"),
                Grav = Num(e, "SurfaceGravity"), Temp = Num(e, "SurfaceTemperature"), Press = Num(e, "SurfacePressure"), Mass = Num(e, "MassEM"),
                Radius = Num(e, "Radius"), Dist = Num(e, "DistanceFromArrivalLS"), Tilt = Num(e, "AxialTilt"), Rot = Num(e, "RotationPeriod"),
                SMA = Num(e, "SemiMajorAxis"), Ecc = Num(e, "Eccentricity") };
            if (e.TryGetProperty("Materials", out var ma) && ma.ValueKind == JsonValueKind.Array)
                foreach (var m in ma.EnumerateArray()) b.Mat[Str(m, "Name").ToLowerInvariant()] = Num(m, "Percent") ?? 0;
            if (e.TryGetProperty("Composition", out var co)) { b.Ice = Num(co, "Ice"); b.Rock = Num(co, "Rock"); b.Metal = Num(co, "Metal"); }
            if (starsBySys.TryGetValue(b.Sys, out var sl) && sl.Count > 0) { var s0 = sl.OrderBy(x => x.dist).First(); b.StarType = s0.type; b.StarTemp = s0.temp; if (b.Dist.HasValue) b.Flux = sl.Where(x => x.temp > 0 && x.rad > 0).Sum(x => Math.Pow(x.rad / 6.957e8, 2) * Math.Pow(x.temp / 5772.0, 4) / Math.Pow(Math.Max(Math.Abs(b.Dist.Value - x.dist) * 0.002004, 0.003), 2)); }
            if (b.Class.Length == 0 || b.SA == 0 || (seenOnly && srcTag != "seen")) continue; if (only == "nonicy" && b.Class.StartsWith("Icy")) continue; if (only == "hmc" && b.Class != "High metal content body") continue; if (only == "icy" && !b.Class.StartsWith("Icy")) continue;
            var tv = t; b.Bright = tv[0]; b.Warm = tv[1]; b.Sat = tv[2]; b.Con = tv[3]; b.Rust = tv[4]; b.BrAmt = tv[5]; b.Crater = tv[6];
            bodies.Add(b);
        }
        int n = bodies.Count;
        Console.WriteLine($"joined with journal scans: {n} bodies, {bodies.Select(b => b.Sys).Distinct().Count()} systems, classes: " +
            string.Join(", ", bodies.GroupBy(b => b.Class).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
        var rng = new Random(12345);
        if (physics) return Physics(bodies, perms, rng);

        // ---- numeric features
        var feats = new List<(string name, Func<Body, double?> f)>
        {
            ("log gravity", b => Lg(b.Grav)), ("temperature", b => b.Temp), ("log pressure", b => b.Press.HasValue ? Math.Log10(b.Press.Value + 1) : null),
            ("log mass", b => Lg(b.Mass)), ("log radius", b => Lg(b.Radius)), ("log dist from arrival", b => Lg(b.Dist)), ("axial tilt", b => b.Tilt),
            ("log rotation period", b => b.Rot.HasValue ? Math.Log10(Math.Abs(b.Rot.Value) + 1) : null), ("log semi-major axis", b => Lg(b.SMA)), ("eccentricity", b => b.Ecc),
            ("ice %", b => b.Ice), ("rock %", b => b.Rock), ("metal %", b => b.Metal), ("primary star temp", b => b.StarTemp), ("BodyID", b => b.ID),
            ("SystemAddress (log)", b => Math.Log10(b.SA)), ("tidal lock", b => b.Tidal ? 1 : 0),
        };
        foreach (var mat in bodies.SelectMany(b => b.Mat.Keys).GroupBy(x => x).Where(g => g.Count() >= n / 3).Select(g => g.Key).OrderBy(x => x))
        { string mm = mat; feats.Add(("material " + mm, b => b.Mat.Count == 0 ? null : b.Mat.GetValueOrDefault(mm))); }

        // ---- 1. numeric Spearman, family-wise permutation
        Console.WriteLine($"\n=== 1. NUMERIC FEATURES vs LOOK DESCRIPTORS ({feats.Count} features x {TNames.Length} descriptors = {feats.Count * TNames.Length} tests) ===");
        double Rho(IList<double?> x, IList<double> y)
        {
            var idx = Enumerable.Range(0, x.Count).Where(i => x[i].HasValue).ToArray();
            if (idx.Length < 12) return 0;
            return Pearson(Rank(idx.Select(i => x[i]!.Value).ToArray()), Rank(idx.Select(i => y[i]).ToArray()));
        }
        var X = feats.Select(f => bodies.Select(b => f.f(b)).ToList()).ToList();
        var Y = Enumerable.Range(0, TNames.Length).Select(t => bodies.Select(b => b.T[t]).ToArray()).ToList();
        var obs = new List<(string f, string t, double rho, int fi, int ti)>();
        for (int fi = 0; fi < feats.Count; fi++) for (int ti = 0; ti < TNames.Length; ti++) obs.Add((feats[fi].name, TNames[ti], Rho(X[fi], Y[ti]), fi, ti));
        var maxNull = new double[perms];
        for (int p = 0; p < perms; p++)
        {
            var perm = Enumerable.Range(0, n).OrderBy(_ => rng.Next()).ToArray();
            double mx = 0;
            for (int ti = 0; ti < TNames.Length; ti++)
            {
                var yp = perm.Select(i => Y[ti][i]).ToArray();
                for (int fi = 0; fi < feats.Count; fi++) mx = Math.Max(mx, Math.Abs(Rho(X[fi], yp)));
            }
            maxNull[p] = mx;
        }
        Array.Sort(maxNull);
        Console.WriteLine($"null max|rho| over all tests: median {maxNull[perms / 2]:0.00}, 95th pct {maxNull[(int)(perms * .95)]:0.00}");
        foreach (var o in obs.OrderByDescending(o => Math.Abs(o.rho)).Take(12))
        {
            double pAdj = (maxNull.Count(m => m >= Math.Abs(o.rho)) + 1.0) / (perms + 1);
            Console.WriteLine($"  rho {o.rho,6:0.00}  {o.f,-28} vs {o.t,-14} family-wise p {pAdj:0.000}");
        }

        // ---- 2. categorical
        Console.WriteLine("\n=== 2. CATEGORIES vs LOOK DESCRIPTORS (share of the descriptor's variance explained; permutation p, single test) ===");
        var cats = new List<(string name, Func<Body, string> f)>
        {
            ("planet class", b => b.Class), ("has atmosphere", b => b.Press.GetValueOrDefault() > 0 ? "yes" : "no"), ("atmosphere type", b => b.AtmoType.Length == 0 ? "none" : b.AtmoType),
            ("volcanism", b => b.Volc.Length == 0 ? "none" : Regex.Replace(b.Volc.ToLowerInvariant(), @"^(minor|major) ", "$1:").Split(' ')[0]),
            ("volcanism type", b => b.Volc.Length == 0 ? "none" : Regex.Replace(b.Volc.ToLowerInvariant(), @"^(minor|major) | volcanism$", "")),
            ("primary star class", b => b.StarType.Length == 0 ? "?" : b.StarType.Substring(0, 1)),
            ("temperature band", b => b.Temp < 150 ? "<150" : b.Temp < 300 ? "150-300" : b.Temp < 500 ? "300-500" : b.Temp < 800 ? "500-800" : ">800"),
            ("system (same system)", b => b.Sys),
        };
        int catTests = 0; var catRows = new List<string>();
        foreach (var (cn, cf) in cats)
        {
            var g = bodies.Select(cf).ToArray();
            var small = g.GroupBy(x => x).Where(q => q.Count() < 3).Select(q => q.Key).ToHashSet();
            g = g.Select(x => small.Contains(x) ? "other" : x).ToArray();
            int groups = g.Distinct().Count();
            for (int ti = 0; ti < TNames.Length; ti++)
            {
                catTests++;
                double e2 = Eta2(g, Y[ti]); int ge = 0;
                for (int p = 0; p < perms; p++) { var yp = Y[ti].OrderBy(_ => rng.Next()).ToArray(); if (Eta2(g, yp) >= e2) ge++; }
                double pv = (ge + 1.0) / (perms + 1);
                catRows.Add($"  {cn,-22} ({groups,2} groups) vs {TNames[ti],-14} explains {e2 * 100,5:0}%  p {pv:0.000}");
            }
        }
        foreach (var r in catRows.OrderBy(r => double.Parse(r[^5..])).Take(12)) Console.WriteLine(r);
        Console.WriteLine($"  ({catTests} categorical tests: about {catTests * 0.05:0} will reach p<0.05 by chance alone)");

        // ---- 3. hash / seed hypotheses
        Console.WriteLine("\n=== 3. SEED HYPOTHESES (leave-one-out accuracy of guessing a look half from a hash of SystemAddress / BodyID) ===");
        var rules = new List<(string name, long[] v)>();
        for (int m = 2; m <= 12; m++)
        {
            int mm = m;
            rules.Add(($"SA mod {m}", bodies.Select(b => b.SA % mm).ToArray()));
            rules.Add(($"ID mod {m}", bodies.Select(b => (long)b.ID % mm).ToArray()));
            rules.Add(($"(SA+ID) mod {m}", bodies.Select(b => (b.SA + b.ID) % mm).ToArray()));
            rules.Add(($"(SA xor ID) mod {m}", bodies.Select(b => (b.SA ^ b.ID) % mm).ToArray()));
            rules.Add(($"(SA*31+ID) mod {m}", bodies.Select(b => (b.SA * 31 + b.ID) % mm).ToArray()));
            rules.Add(($"FNV(SA,ID) mod {m}", bodies.Select(b => (long)(Fnv(b.SA, b.ID) % (ulong)mm)).ToArray()));
            rules.Add(($"hash(name) mod {m}", bodies.Select(b => (long)(FnvS(b.Name) % (ulong)mm)).ToArray()));
        }
        for (int bit = 0; bit < 40; bit++) { int bb = bit; rules.Add(($"SA bit {bit}", bodies.Select(b => (b.SA >> bb) & 1).ToArray())); }
        for (int bit = 0; bit < 7; bit++) { int bb = bit; rules.Add(($"ID bit {bit}", bodies.Select(b => (long)((b.ID >> bb) & 1)).ToArray())); }
        var binT = new[] { 0, 1, 4, 6 }; // brightness, warmth, rust, craters
        double Loo(long[] bucket, bool[] y)
        {
            int hit = 0;
            for (int i = 0; i < n; i++)
            {
                int pos = 0, tot = 0;
                for (int j = 0; j < n; j++) if (j != i && bucket[j] == bucket[i]) { tot++; if (y[j]) pos++; }
                bool guess = tot == 0 ? false : pos * 2 > tot;
                if (guess == y[i]) hit++;
            }
            return hit / (double)n;
        }
        var yb = binT.Select(t => { double med = Y[t].OrderBy(x => x).ElementAt(n / 2); return Y[t].Select(x => x > med).ToArray(); }).ToArray();
        double baseline = yb.Average(y => Math.Max(y.Count(v => v), y.Count(v => !v)) / (double)n);
        var obsBest = rules.Select(r => (r.name, acc: yb.Max(y => Loo(r.v, y)))).OrderByDescending(x => x.acc).ToList();
        int hp = Math.Min(perms, 300);
        var nullMax = new double[hp];
        for (int p = 0; p < hp; p++)
        {
            var perm = Enumerable.Range(0, n).OrderBy(_ => rng.Next()).ToArray();
            var ypb = yb.Select(y => perm.Select(i => y[i]).ToArray()).ToArray();
            nullMax[p] = rules.Max(r => ypb.Max(y => Loo(r.v, y)));
        }
        Array.Sort(nullMax);
        Console.WriteLine($"{rules.Count} hash rules x {binT.Length} descriptors; always-guess-the-majority gets about {baseline:0%}; best a pure-chance rule reaches {nullMax[(int)(hp * .5)]:0%} (median) / {nullMax[(int)(hp * .95)]:0%} (95th pct)");
        foreach (var o in obsBest.Take(5))
            Console.WriteLine($"  {o.name,-24} best descriptor LOO accuracy {o.acc:0%}   family-wise p {(nullMax.Count(m => m >= o.acc) + 1.0) / (hp + 1):0.000}");

        // ---- 4. do neighbours look alike?
        Console.WriteLine("\n=== 4. DO RELATED BODIES LOOK ALIKE? (mean look distance of related pairs vs all pairs; lower = alike) ===");
        double[] sd = Enumerable.Range(0, TNames.Length).Select(t => Sd(Y[t])).ToArray();
        double Dist(int i, int j) { double s = 0; for (int t = 0; t < TNames.Length; t++) s += Math.Pow((Y[t][i] - Y[t][j]) / (sd[t] + 1e-9), 2); return Math.Sqrt(s); }
        void Related(string what, Func<Body, string> key)
        {
            var k = bodies.Select(key).ToArray();
            double Stat(int[] perm)
            {
                double s = 0; int c = 0;
                for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) if (k[i] == k[j]) { s += Dist(perm[i], perm[j]); c++; }
                return c == 0 ? double.NaN : s / c;
            }
            var id = Enumerable.Range(0, n).ToArray();
            double o = Stat(id); int le = 0;
            for (int p = 0; p < perms / 2; p++) { var perm = id.OrderBy(_ => rng.Next()).ToArray(); if (Stat(perm) <= o) le++; }
            double all = 0; int ca = 0; for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) { all += Dist(i, j); ca++; }
            Console.WriteLine($"  {what,-34} related pairs {o:0.00} vs all pairs {all / ca:0.00}   p {(le + 1.0) / (perms / 2 + 1):0.000}");
        }
        Related("same system", b => b.Sys);
        Related("same planet class", b => b.Class);
        Related("same primary star class", b => b.StarType.Length == 0 ? "?" : b.StarType[..1]);
        Related("same system AND class", b => b.Sys + "|" + b.Class);
        Related("same volcanism", b => b.Volc);
        Related("same atmosphere type", b => b.AtmoType.Length == 0 ? "none" : b.AtmoType);

        // ---- 5. sibling nudge: leave one body out, predict its descriptors from its same-class siblings in the same system
        Console.WriteLine("\n=== 5. SIBLING NUDGE (leave-one-out error predicting each descriptor; lower is better; only bodies that have a same-class sibling) ===");
        var cls = bodies.Select(b => b.Class).ToArray(); var sysOf = bodies.Select(b => b.Sys).ToArray();
        foreach (var w in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
        {
            double tot = 0; int cnt = 0;
            var perT = new double[TNames.Length];
            for (int i = 0; i < n; i++)
            {
                var sib = Enumerable.Range(0, n).Where(j => j != i && sysOf[j] == sysOf[i] && cls[j] == cls[i]).ToArray();
                if (sib.Length == 0) continue;
                var cm = Enumerable.Range(0, n).Where(j => j != i && cls[j] == cls[i]).ToArray();
                cnt++;
                for (int t = 0; t < TNames.Length; t++)
                {
                    double pred = (1 - w) * cm.Average(j => Y[t][j]) + w * sib.Average(j => Y[t][j]);
                    double e = (pred - Y[t][i]) / (sd[t] + 1e-9);
                    perT[t] += e * e;
                }
            }
            Console.WriteLine($"  weight on siblings {w:0.00}: bodies {cnt}, RMS error (in std devs) " + string.Join("  ", Enumerable.Range(0, TNames.Length).Select(t => $"{TNames[t].Split('(')[0]} {Math.Sqrt(perT[t] / cnt):0.00}")));
        }
        return 0;
    }

    // ---------------------------------------------------------------- helpers
    static double[] Describe((int r, int g, int b) c, double con, double rust, double brAmt, double crater)
    {
        double mx = Math.Max(c.r, Math.Max(c.g, c.b)), mn = Math.Min(c.r, Math.Min(c.g, c.b)), sum = c.r + c.g + c.b;
        return new[] { sum / 3.0 / 255.0, (c.r - c.b) / Math.Max(1.0, sum), mx == 0 ? 0 : (mx - mn) / mx, con, rust, brAmt, crater };
    }
    static (int, int, int) HexRgb(string h) { h = h.TrimStart('#'); return (Convert.ToInt32(h[..2], 16), Convert.ToInt32(h[2..4], 16), Convert.ToInt32(h[4..6], 16)); }
    static double D(Dictionary<string, string> kv, string k) => kv.TryGetValue(k, out var v) ? D(v) : 0;
    static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static double? Num(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    static double? Lg(double? x) => x.HasValue && x.Value > 0 ? Math.Log10(x.Value) : null;
    static double[] Rank(double[] v)
    {
        var ord = Enumerable.Range(0, v.Length).OrderBy(i => v[i]).ToArray(); var r = new double[v.Length];
        for (int i = 0; i < ord.Length;) { int j = i; while (j + 1 < ord.Length && v[ord[j + 1]] == v[ord[i]]) j++; for (int k = i; k <= j; k++) r[ord[k]] = (i + j) / 2.0; i = j + 1; }
        return r;
    }
    static double Pearson(double[] a, double[] b)
    {
        double ma = a.Average(), mb = b.Average(), sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < a.Length; i++) { sab += (a[i] - ma) * (b[i] - mb); saa += (a[i] - ma) * (a[i] - ma); sbb += (b[i] - mb) * (b[i] - mb); }
        return saa == 0 || sbb == 0 ? 0 : sab / Math.Sqrt(saa * sbb);
    }
    static double Sd(double[] v) { double m = v.Average(); return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / v.Length); }
    static double Eta2(string[] g, double[] y)
    {
        double m = y.Average(), tot = y.Sum(x => (x - m) * (x - m)); if (tot == 0) return 0; double bet = 0;
        foreach (var grp in g.Select((k, i) => (k, i)).GroupBy(x => x.k)) { double gm = grp.Average(x => y[x.i]); bet += grp.Count() * (gm - m) * (gm - m); }
        return bet / tot;
    }
    static ulong Fnv(long a, int b) { ulong h = 1469598103934665603UL; foreach (var x in BitConverter.GetBytes(a).Concat(BitConverter.GetBytes(b))) { h ^= x; h *= 1099511628211UL; } return h; }
    static ulong FnvS(string s) { ulong h = 1469598103934665603UL; foreach (var x in Encoding.UTF8.GetBytes(s)) { h ^= x; h *= 1099511628211UL; } return h; }
    static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "EliteBioRadar.slnx"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }
}


