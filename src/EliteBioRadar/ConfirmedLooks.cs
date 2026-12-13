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
        private static string _path = System.IO.Path.Combine(AppContext.BaseDirectory, "LookConfirmed.log");

        public static string Path
        {
            get => _path;
            set { lock (Gate) { _path = value; _confirmed = null; _judged = null; } }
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
            if (key == null || IsJudged(bodyName!)) return null;
            lock (Gate)
            {
                var sib = Load().Where(p => string.Equals(SystemKey(p.Key), key, StringComparison.OrdinalIgnoreCase) && !string.Equals(p.Key, bodyName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => p.Value).ToList();
                if (sib.Count == 0) return null;
                return (sib.GroupBy(v => Family(v.Look)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key, sib.Average(v => v.Crater));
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

        // A verdict was given: the body is no longer leaned, and one marked right keeps the look it is drawn with.
        public static void Verdict(string bodyName, string verdict)
        {
            if (verdict == "RIGHT") Confirm(bodyName);
            lock (Gate) _judged?.Add(bodyName);
        }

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

        private static Dictionary<string, (int Look, double Crater)> Load()
        {
            if (_confirmed != null) return _confirmed;
            var d = new Dictionary<string, (int, double)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(_path))
                    foreach (var line in File.ReadAllLines(_path))
                    {
                        var p = line.Split('\t');
                        if (p.Length >= 3 && int.TryParse(p[1], out int look) && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double crater))
                            d[p[0]] = (look, crater);
                    }
            }
            catch (Exception ex) { Log.Error("LookConfirmed read", ex); }
            return _confirmed = d;
        }
    }
}
