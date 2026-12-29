using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace EliteBioRadar
{
    // High-metal landable looks the commander marked right, kept in LookConfirmed.log beside the app (name, look number, crater amount).
    // Bodies of one system looked alike in game far more than random pairs (tools/LookPredictor, 2026-12-13), mostly in colour warmth and
    // cratering, so a confirmed body draws as confirmed and its unjudged siblings lean toward its colour family and crater level.
    internal static class ConfirmedLooks
    {
        private static readonly object Gate = new();
        private static Dictionary<string, (int Look, double Crater)>? _confirmed;
        private static HashSet<string>? _judged;   // every body with any verdict: those are never leaned, what was seen on them outranks a guess
        private static readonly ConcurrentDictionary<string, (int Look, double Crater)> _drawn = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, (int Family, double Crater)> _leaned = new(StringComparer.OrdinalIgnoreCase);   // the lean last handed out
        private static Dictionary<string, (int Family, double Crater)>? _held;   // LookLeaned.log: the lean a body was drawn with when marked wrong or close
        private static string _path =System.IO.Path.Combine(AppContext.BaseDirectory, "LookConfirmed.log");

        public static string Path
        {
            get => _path;
            set { lock (Gate) { _path = value; _confirmed = null; _judged = null; _held = null; _rightAt = null; _judgedAt = null; } }
        }

        // The colour family of each high-metal look: 0 warm, 1 grey or pale, 2 dark, 3 olive or mixed.
        public static int Family(int look) => look switch
        {
            1 or 2 or 6 or 12 or 16 or 18 or 26 or 30 => 1,
            3 or 11 or 15 or 27 or 31 => 2,
            7 or 13 or 17 or 21 or 25 => 3,
            _ => 0,
        };

        public static (int Look, double Crater)? Get(string? bodyName)
        {
            lock (Gate) return bodyName != null && Load().TryGetValue(bodyName, out var c) ? c : null;
        }

        // The commonest family and the mean crater amount of the other confirmed bodies of this body's system; null when there are none.
        public static (int Family, double Crater)? Siblings(string? bodyName)
        {
            string? key = SystemKey(bodyName);
            if (key == null) return null;
            lock (Gate)
            {
                // A judged body keeps the lean it had when it was judged, so a verdict never changes what is drawn.
                if (LoadHeld().TryGetValue(bodyName!, out var held)) return held;
                if (IsJudged(bodyName!)) return null;
                var sib = Load().Where(p => string.Equals(SystemKey(p.Key), key, StringComparison.OrdinalIgnoreCase) && !string.Equals(p.Key, bodyName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => p.Value).ToList();
                if (sib.Count == 0) return null;
                return _leaned[bodyName!] = (sib.GroupBy(v => Family(v.Look)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key, sib.Average(v => v.Crater));
            }
        }

        // Whether the verdict log has any verdict on this body from before the given UTC time: a new design must leave judged bodies as they are.
        private static Dictionary<string, string>? _judgedAt;
        public static bool JudgedBefore(string? bodyName, string utc)
        {
            if (bodyName == null) return false;
            lock (Gate)
            {
                if (_judgedAt == null)
                {
                    _judgedAt = new(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        string log = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_path)!, "LookVerdicts.log");
                        if (File.Exists(log))
                            foreach (var p in File.ReadAllLines(log).Select(l => l.Split('\t')))
                                if (p.Length >= 4) _judgedAt.TryAdd(p[1], p[0]);
                    }
                    catch (Exception ex) { Log.Error("LookVerdicts read", ex); }
                }
                return _judgedAt.TryGetValue(bodyName, out var at) && string.CompareOrdinal(at, utc) < 0;
            }
        }

        // Whether the verdict log has this body as RIGHT from before the given UTC time (ISO text, as the log writes it): a later rule must not move such a look.
        private static Dictionary<string, string>? _rightAt;
        public static bool RightBefore(string? bodyName, string utc)
        {
            if (bodyName == null) return false;
            lock (Gate)
            {
                if (_rightAt == null)
                {
                    _rightAt = new(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        string log = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_path)!, "LookVerdicts.log");
                        if (File.Exists(log))
                            foreach (var p in File.ReadAllLines(log).Select(l => l.Split('\t')))
                                if (p.Length >= 4 && p[3].Trim() == "RIGHT") _rightAt.TryAdd(p[1], p[0]);
                    }
                    catch (Exception ex) { Log.Error("LookVerdicts read", ex); }
                }
                return _rightAt.TryGetValue(bodyName, out var at) && string.CompareOrdinal(at, utc) < 0;
            }
        }

        // What the look picker last drew for a body, so that a verdict can record it.
        public static void Drawn(string? bodyName, int look, double crater)
        {
            if (bodyName != null) _drawn[bodyName] = (look, crater);
        }

        private static bool IsJudged(string bodyName)
        {
            lock (Gate)
            {
                if (_judged == null)
                {
                    _judged = new(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        string log = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_path)!, "LookVerdicts.log");
                        if (File.Exists(log))
                            foreach (var p in File.ReadAllLines(log).Select(l => l.Split('\t')))
                                if (p.Length >= 4) _judged.Add(p[1]);
                    }
                    catch (Exception ex) { Log.Error("LookVerdicts read", ex); }
                }
                return _judged.Contains(bodyName);
            }
        }

        // A verdict was given: one marked right keeps the look it is drawn with; otherwise it keeps any lean it is drawn with.
        public static void Verdict(string bodyName, string verdict)
        {
            if (verdict == "RIGHT") Confirm(bodyName);
            else if (_leaned.TryGetValue(bodyName, out var lean))
                lock (Gate)
                {
                    if (LoadHeld().TryAdd(bodyName, lean))
                        File.AppendAllText(HeldPath, string.Format(CultureInfo.InvariantCulture, "{0}\t{1}\t{2:0.###}\r\n", bodyName, lean.Family, lean.Crater));
                }
            lock (Gate) _judged?.Add(bodyName);
        }

        // Takes back every verdict on a body: its lines go from the verdict log, the confirmed looks and the held leans.
        public static void Undo(string bodyName)
        {
            lock (Gate)
            {
                string dir = System.IO.Path.GetDirectoryName(_path)!;
                RemoveLines(System.IO.Path.Combine(dir, "LookVerdicts.log"), bodyName, 1);
                RemoveLines(_path, bodyName, 0);
                RemoveLines(HeldPath, bodyName, 0);
                _confirmed = null; _held = null; _judged = null; _rightAt = null; _judgedAt = null;   // read again when next needed
            }
        }

        // Written beside the file first and then moved over it, so a failure part way leaves the log as it was.
        private static void RemoveLines(string file, string bodyName, int nameColumn)
        {
            if (!File.Exists(file)) return;
            var lines = File.ReadAllLines(file);
            var kept = lines.Where(l => { var p = l.Split('\t'); return p.Length <= nameColumn || !string.Equals(p[nameColumn], bodyName, StringComparison.OrdinalIgnoreCase); }).ToArray();
            if (kept.Length == lines.Length) return;
            File.WriteAllLines(file + ".tmp", kept);
            File.Move(file + ".tmp", file, overwrite: true);
        }

        private static string HeldPath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_path)!, "LookLeaned.log");

        private static Dictionary<string, (int Family, double Crater)> LoadHeld() => _held ??= ReadTable(HeldPath);

        // Does nothing for a body this picker never drew.
        private static void Confirm(string bodyName)
        {
            if (!_drawn.TryGetValue(bodyName, out var d)) return;
            lock (Gate)
            {
                Load()[bodyName] = d;
                File.AppendAllText(_path, string.Format(CultureInfo.InvariantCulture, "{0}\t{1}\t{2:0.###}\r\n", bodyName, d.Look, d.Crater));
            }
        }

        // "Qiedea ZK-F c14-3 B 1 a" -> "Qiedea ZK-F c14-3": the name without its star letters and body numbers.
        private static string? SystemKey(string? bodyName)
        {
            var m = Regex.Match(bodyName ?? "", @"^(.+?)(?: [A-Z]+)? \d+(?: [a-z])*$");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static Dictionary<string, (int Look, double Crater)> Load() => _confirmed ??= ReadTable(_path);

        // Each line: name, number, crater amount.
        private static Dictionary<string, (int, double)> ReadTable(string path)
        {
            var d = new Dictionary<string, (int, double)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(path))
                    foreach (var line in File.ReadAllLines(path))
                    {
                        var p = line.Split('\t');
                        if (p.Length >= 3 && int.TryParse(p[1], out int look) && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double crater))
                            d[p[0]] = (look, crater);
                    }
            }
            catch (Exception ex) { Log.Error("Look table read", ex); }
            return d;
        }
    }
}
