// Look regression harness. Rule it guards: after a look change, NO body you marked RIGHT may draw differently.
//
//   snapshot <name>          every body in LookVerdicts.log -> out/<name>.txt (one line per body: verdict, which shader, every look value)
//   diff <old> <new>         lists the bodies whose look changed, RIGHT ones first; exit code 2 if any RIGHT body moved
//   check                    snapshot "current" and diff it against "baseline" (make the baseline with: snapshot baseline)
//
// Options: --verdicts <path to LookVerdicts.log>   --journals <journal folder>
// The bodies are lit exactly as in the app: the same scan parser (ParseBodyScanDetail), the same lighting star / distance / flux maths
// (LightingFor), the same shader choice as PlanetShaderScenes.Build, and the same look functions.
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using EliteBioRadar;
using Color = System.Windows.Media.Color;
using Newtonsoft.Json.Linq;

static class Harness
{
    static int Main(string[] argv)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        var args = argv.ToList();
        string? Opt(string name) { int i = args.IndexOf(name); if (i < 0 || i + 1 >= args.Count) return null; var v = args[i + 1]; args.RemoveRange(i, 2); return v; }
        string root = RepoRoot();
        string verdicts = Opt("--verdicts") ?? Path.Combine(root, @"src\EliteBioRadar\bin\Release\net10.0-windows\BioRadar-App\LookVerdicts.log");
        string journals = Opt("--journals") ?? EliteWatcherService.GetJournalDirectory();
        string outDir = Path.Combine(root, @"tools\LookHarness\out");
        Directory.CreateDirectory(outDir);
        // Confirmed looks live beside the verdict log; snapshots must see the same file the app does.
        ConfirmedLooks.Path = Path.Combine(Path.GetDirectoryName(verdicts)!, "LookConfirmed.log");
        string OutFile(string name) => Path.Combine(outDir, name.EndsWith(".txt") ? name : name + ".txt");

        switch (args.FirstOrDefault())
        {
            case "render" when args.Count >= 3:
                return RenderBodies(journals, args[1], args.Skip(2));
            case "snapshot" when args.Count >= 2:
                return Snapshot(verdicts, journals, OutFile(args[1]));
            case "diff" when args.Count >= 3:
                return Diff(OutFile(args[1]), OutFile(args[2]));
            case "confirm":   // one-off: record every body already marked RIGHT, with the look it draws today
                return Confirm(verdicts, journals, OutFile("confirm"));
            case "check":
                if (!File.Exists(OutFile("baseline"))) { Console.Error.WriteLine("No baseline yet: run 'snapshot baseline' first (before the change)."); return 1; }
                int s = Snapshot(verdicts, journals, OutFile("current"));
                return s != 0 ? s : Diff(OutFile("baseline"), OutFile("current"));
            default:
                Console.WriteLine("usage: snapshot <name> | diff <old> <new> | check   [--verdicts path] [--journals folder]");
                return 1;
        }
    }

    static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "EliteBioRadar.slnx"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }

    // ------------------------------------------------------------------ snapshot

    // latest Scan of every body, grouped by system (all bodies are kept: the lighting needs the stars)
    static (Dictionary<string, Dictionary<string, BodyScanDetail>>, Dictionary<string, string>, int) ReadScans(string journalDir)
    {
        var bySystem = new Dictionary<string, Dictionary<string, BodyScanDetail>>(StringComparer.OrdinalIgnoreCase);
        var systemOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int files = 0;
        foreach (var f in Directory.GetFiles(journalDir, "Journal*.log").OrderBy(File.GetLastWriteTimeUtc))
        {
            files++;
            foreach (var line in ReadShared(f))
            {
                if (!line.Contains("\"event\":\"Scan\"")) continue;
                JObject o;
                try { o = JObject.Parse(line); } catch { continue; }
                string name = o.Value<string>("BodyName") ?? "", sys = o.Value<string>("StarSystem") ?? "";
                if (name.Length == 0 || sys.Length == 0) continue;
                bool isStar = o["StarType"] != null;
                var d = EliteWatcherService.ParseBodyScanDetail(o, name, isStar);
                if (!bySystem.TryGetValue(sys, out var bodies)) bySystem[sys] = bodies = new(StringComparer.OrdinalIgnoreCase);
                bodies[name] = d;
                systemOf[name] = sys;
            }
        }

        return (bySystem, systemOf, files);
    }

    static int RenderBodies(string journalDir, string folder, IEnumerable<string> names)
    {
        var (bySystem, systemOf, _) = ReadScans(journalDir);
        var list = new List<(BodyScanDetail, string, double, double, double)>();
        foreach (var name in names)
        {
            if (!systemOf.TryGetValue(name, out var sys)) { Console.Error.WriteLine("no scan for " + name); continue; }
            var all = bySystem[sys].Values.ToList();
            var d = bySystem[sys][name];
            var primary = all.Where(x => x.IsStar).OrderBy(x => x.DistanceFromArrivalLS).ThenBy(x => x.BodyID).FirstOrDefault();
            var ls = EliteWatcherService.LightingFor(d, all, primary);
            if (MainWindow.MapPlanetClassToIconCode(d.PlanetClass) is { } ic) list.Add((d, ic, ls.tempK, ls.distM, EliteWatcherService.RelativeFlux(ls)));
        }
        return Render.Run(folder, list);
    }

    static int Snapshot(string verdictsPath, string journalDir, string outPath)
    {
        if (!File.Exists(verdictsPath)) { Console.Error.WriteLine("No verdict log at " + verdictsPath); return 1; }
        // first verdict per body (the buttons lock after one)
        var verdict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadAllLines(verdictsPath))
        {
            var p = line.Split('\t');
            if (p.Length >= 4 && !verdict.ContainsKey(p[1])) verdict[p[1]] = p[3].Trim();
        }

        var (bySystem, systemOf, files) = ReadScans(journalDir);

        var lines = new List<string>();
        int missing = 0;
        foreach (var (body, v) in verdict.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!systemOf.TryGetValue(body, out var sys)) { lines.Add($"{body}\t{v}\tNO SCAN IN JOURNALS"); missing++; continue; }
            var all = bySystem[sys].Values.ToList();
            var d = bySystem[sys][body];
            var primary = all.Where(x => x.IsStar).OrderBy(x => x.DistanceFromArrivalLS).ThenBy(x => x.BodyID).FirstOrDefault();
            lines.Add($"{body}\t{v}\t{Describe(d, all, primary)}");
        }
        File.WriteAllLines(outPath, lines);
        Console.WriteLine($"{lines.Count} verdict bodies ({missing} without a scan in {files} journals) -> {outPath}");
        return 0;
    }

    static int Confirm(string verdictsPath, string journalDir, string outPath)
    {
        string confirmed = ConfirmedLooks.Path;
        if (File.Exists(confirmed)) { Console.Error.WriteLine("Already there: " + confirmed); return 1; }
        int s = Snapshot(verdictsPath, journalDir, outPath);   // draws every body with no confirmed looks in play
        if (s != 0) return s;
        foreach (var p in File.ReadAllLines(outPath).Select(l => l.Split('\t')))
            if (p.Length >= 3 && p[1] == "RIGHT") ConfirmedLooks.Verdict(p[0], p[1]);
        Console.WriteLine($"confirmed looks written: {(File.Exists(confirmed) ? File.ReadAllLines(confirmed).Length : 0)} -> {confirmed}");
        return 0;
    }

    // The look exactly as PlanetShaderScenes.Build picks and lights it.
    static string Describe(BodyScanDetail d, List<BodyScanDetail> all, BodyScanDetail? primary)
    {
        string? ic = MainWindow.MapPlanetClassToIconCode(d.PlanetClass);
        if (ic == null) return "no icon code for " + d.PlanetClass;
        var ls = EliteWatcherService.LightingFor(d, all, primary);
        double starK = ls.tempK, distM = ls.distM, flux = EliteWatcherService.RelativeFlux(ls);
        string light = $"[{ic} K {starK:0} flux {flux:0.####}]";
        try
        {
            if (PlanetRenderer.IsGasGiantFamily(ic))
            {
                var g = PlanetRenderer.GetGasGiantLook(d, ic);
                PlanetRenderer.ApplyGasGiantRedDwarfLight(g, d, ic, starK, flux);
                return $"gas {light} {Dump(g)}";
            }
            if (PlanetRenderer.IsAtmoWorld(d, ic))
            {
                var a = PlanetRenderer.GetAtmoWorldLook(d, ic);
                PlanetRenderer.ApplyAtmoStarTint(a, starK);
                PlanetRenderer.ApplyAtmoTtsLight(a, d, starK);
                PlanetRenderer.ApplyAtmoStarFlux(a, flux);
                return $"atmo {light} {Dump(a)}";
            }
            if (PlanetRenderer.HasLandableShader(ic))
                return $"land {light} {Dump(PlanetRenderer.GetLandableWorldLook(d, ic, starK, distM, flux))}";
            return $"cpu {light} (no shader look)";
        }
        catch (Exception ex) { return $"EXCEPTION {ex.GetType().Name}: {ex.Message}"; }
    }

    // Every public field and property of a look object, sorted by name, so any parameter that moves shows up.
    static string Dump(object look)
    {
        var parts = new List<string>();
        var t = look.GetType();
        foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance)) parts.Add(f.Name + "=" + Fmt(f.GetValue(look)));
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead))
            parts.Add(p.Name + "=" + Fmt(p.GetValue(look)));
        parts.Sort(StringComparer.Ordinal);
        return string.Join(" ", parts);
    }

    static string Fmt(object? v) => v switch
    {
        null => "-",
        Color c => $"#{c.R:X2}{c.G:X2}{c.B:X2}" + (c.A != 255 ? $"/{c.A:X2}" : ""),
        double x => x.ToString("0.####", CultureInfo.InvariantCulture),
        float x => x.ToString("0.####", CultureInfo.InvariantCulture),
        string s => s,
        IEnumerable e => "[" + string.Join(",", e.Cast<object?>().Select(Fmt)) + "]",
        _ => v.ToString() ?? "",
    };

    static IEnumerable<string> ReadShared(string f)
    {
        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        string? s;
        while ((s = r.ReadLine()) != null) yield return s;
    }

    // ------------------------------------------------------------------ diff

    static int Diff(string oldPath, string newPath)
    {
        foreach (var p in new[] { oldPath, newPath })
            if (!File.Exists(p)) { Console.Error.WriteLine("Missing " + p); return 1; }
        static Dictionary<string, (string V, string Look)> Load(string p) => File.ReadAllLines(p)
            .Select(l => l.Split('\t', 3)).Where(x => x.Length == 3)
            .GroupBy(x => x[0], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => (g.First()[1], g.First()[2]), StringComparer.OrdinalIgnoreCase);
        var a = Load(oldPath); var b = Load(newPath);
        var changed = a.Keys.Intersect(b.Keys, StringComparer.OrdinalIgnoreCase).Where(k => a[k].Look != b[k].Look)
            .OrderBy(k => b[k].V == "RIGHT" ? 0 : b[k].V == "WRONG" ? 2 : 1).ThenBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        int right = changed.Count(k => b[k].V == "RIGHT");
        Console.WriteLine($"{a.Count} -> {b.Count} bodies; {changed.Count} changed look ({right} RIGHT, {changed.Count(k => b[k].V == "WRONG")} WRONG, {changed.Count(k => b[k].V is not ("RIGHT" or "WRONG"))} other)");
        foreach (var k in changed)
        {
            Console.WriteLine($"\n{(b[k].V == "RIGHT" ? "!! RIGHT MOVED  " : b[k].V + "  ")}{k}");
            foreach (var line in ParamDiff(a[k].Look, b[k].Look)) Console.WriteLine("    " + line);
        }
        var added = b.Keys.Except(a.Keys, StringComparer.OrdinalIgnoreCase).Count();
        if (added > 0) Console.WriteLine($"\n({added} bodies are new since the old snapshot: not compared)");
        if (right > 0) { Console.WriteLine($"\nFAIL: {right} body/bodies marked RIGHT now draw differently."); return 2; }
        Console.WriteLine("\nOK: no RIGHT body moved.");
        return 0;
    }

    // Only the parameters that differ, as name: old -> new.
    static IEnumerable<string> ParamDiff(string oldLook, string newLook)
    {
        static Dictionary<string, string> Kv(string s) => s.Split(' ').Select(t => t.Split('=', 2)).Where(t => t.Length == 2)
            .GroupBy(t => t[0]).ToDictionary(g => g.Key, g => g.First()[1]);
        var o = Kv(oldLook); var n = Kv(newLook);
        string head(string s) => s.Split(' ').TakeWhile(t => !t.Contains('=')).Aggregate("", (x, y) => x + y + " ").Trim();
        if (head(oldLook) != head(newLook)) yield return $"shader/light: {head(oldLook)} -> {head(newLook)}";
        foreach (var key in o.Keys.Union(n.Keys).OrderBy(x => x))
            if (o.GetValueOrDefault(key) != n.GetValueOrDefault(key)) yield return $"{key}: {o.GetValueOrDefault(key) ?? "-"} -> {n.GetValueOrDefault(key) ?? "-"}";
    }
}
