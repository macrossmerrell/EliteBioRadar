using System;
using System.Collections.Generic;
using System.Linq;

namespace EliteBioRadar
{
    // The suggested route: the planets (not moons) still to map, in a short flying order from their real positions (the orrery's orbit
    // maths). Shared by the System Scan window and the System Map so both show the same order.
    public static class ExplorationRoute
    {
        public sealed class Stop
        {
            public BodyScanDetail Body = null!;
            public string Section = "";     // the name's star letters ("A", "AB"); empty when the system has no letters
            public string Label = "";       // the number within the section
            public bool Done;               // already mapped
            public int Step;                // 1.. in flying order; 0 when done
            public OrreryView.Vec Pos;
        }

        public sealed class Plan
        {
            public List<Stop> Stops = new();              // done ones first, then in flying order
            public HashSet<int> MoonWorthIds = new();     // planets with a moon worth a visit
            public int FromId = -1;                       // the body the route starts at
        }

        // `orbits` must already hold this system (OrreryView.SetSystem).
        public static Plan Build(EliteWatcherService watcher, string system, List<BodyScanDetail> bodies, OrreryView orbits,
                                 Func<BodyScanDetail, bool> isWorthMapping)
        {
            var plan = new Plan();
            var byId = bodies.Where(b => b.BodyID >= 0).GroupBy(b => b.BodyID).ToDictionary(g => g.Key, g => g.First());

            var planets = bodies.Where(b => !b.IsStar && !b.IsBelt && b.BodyID >= 0 && !IsSatellite(b, byId, system)).ToList();
            if (planets.Count == 0) return plan;

            // A moon worth a visit marks its planet, however deep the moon sits.
            foreach (var moon in bodies.Where(b => !b.IsStar && !b.IsBelt && IsSatellite(b, byId, system)))
            {
                if (IsDone(moon) || !isWorthMapping(moon)) continue;
                var top = moon;
                for (int guard = 0; guard < 8 && IsSatellite(top, byId, system) && byId.TryGetValue(top.ParentBodyID, out var up); guard++) top = up;
                plan.MoonWorthIds.Add(top.BodyID);
            }

            var now = DateTime.UtcNow;
            var stops = new List<Stop>();
            foreach (var b in planets.OrderBy(b => OrderKey(b, system)))
            {
                var shortName = EliteWatcherService.GetShortBodyName(b.BodyName, system).ToUpperInvariant();
                var prefix = OrderKey(b, system).prefix.ToUpperInvariant();
                stops.Add(new Stop
                {
                    Body = b,
                    Section = prefix,
                    Label = prefix.Length > 0 && shortName.StartsWith(prefix + " ", StringComparison.Ordinal) ? shortName.Substring(prefix.Length + 1) : shortName,
                    Done = IsDone(b),
                    Pos = orbits.PositionOf(b.BodyID, now),
                });
            }

            // Start at the last planet visited or mapped here (a moon counts as its planet), else at the star you arrive at.
            BodyScanDetail? Named(string name) => bodies.FirstOrDefault(b => string.Equals(b.BodyName, name, StringComparison.OrdinalIgnoreCase));
            var here = Named(watcher.LastVisitedBody) ?? Named(watcher.CurrentBody);
            var arrival = bodies.Where(b => b.IsStar && b.BodyID >= 0).OrderBy(b => b.DistanceFromArrivalLS).FirstOrDefault();
            var from = here ?? arrival;
            plan.FromId = from?.BodyID ?? -1;
            var at = from != null && from.BodyID >= 0 ? orbits.PositionOf(from.BodyID, now) : new OrreryView.Vec(0, 0, 0);

            // Nearest star group first, each group flown completely before the next.
            var left = stops.Where(s => !s.Done).GroupBy(s => s.Section).Select(g => g.ToList()).ToList();
            var ordered = new List<Stop>();
            while (left.Count > 0)
            {
                var group = left.OrderBy(g => g.Min(s => (s.Pos - at).Len)).First();
                left.Remove(group);
                var path = ShortestPath(at, group);
                ordered.AddRange(path);
                at = path[^1].Pos;
            }
            for (int i = 0; i < ordered.Count; i++) ordered[i].Step = i + 1;
            plan.Stops = stops.Where(s => s.Done).Concat(ordered).ToList();
            return plan;
        }

        public static bool IsDone(BodyScanDetail b) => b.IsMapped || (DiscoveryIndex.IsReady && DiscoveryIndex.IsMappedByMe(b.BodyName));

        // A star listed among the numbered bodies of another star.
        public static bool IsSubStar(BodyScanDetail s, Dictionary<int, BodyScanDetail> byId, string system) =>
            s.IsStar && s.ParentBodyID >= 0 && byId.TryGetValue(s.ParentBodyID, out var p) && p.IsStar
            && MainWindow.IsNumberedBody(s.BodyName, system);

        public static bool IsSatellite(BodyScanDetail b, Dictionary<int, BodyScanDetail> byId, string system) =>
            b.IsMoon || (!b.IsStar && byId.TryGetValue(b.ParentBodyID, out var p) && IsSubStar(p, byId, system));

        // Sort key from the body's own name: star letters, then number, then moon letters.
        public static (string prefix, int num, int letter) OrderKey(BodyScanDetail b, string system)
        {
            var shortName = EliteWatcherService.GetShortBodyName(b.BodyName, system);
            var parts = shortName.Split(' ');
            int num = int.MaxValue, numIdx = -1;
            for (int i = 0; i < parts.Length; i++)
                if (int.TryParse(parts[i], out var n)) { num = n; numIdx = i; break; }

            string prefix = numIdx > 0 ? string.Join(" ", parts.Take(numIdx)) : "";

            int letter = 0;
            if (numIdx >= 0 && numIdx == parts.Length - 2 && parts[^1].Length > 0 && parts[^1].All(char.IsLetter))
                foreach (var ch in parts[^1].ToLowerInvariant())
                    letter = letter * 26 + (ch - 'a' + 1);

            return (prefix, num, letter);
        }

        // The shortest one-way path from `start` through every stop: exact up to 12 stops, else nearest-neighbour then 2-opt.
        private static List<Stop> ShortestPath(OrreryView.Vec start, List<Stop> stops)
        {
            int n = stops.Count;
            if (n <= 1) return stops.ToList();
            double Dist(int a, int b) => ((a < 0 ? start : stops[a].Pos) - stops[b].Pos).Len;

            if (n <= 12)
            {
                var best = new double[1 << n, n];
                var back = new int[1 << n, n];
                for (int m = 1; m < 1 << n; m++)
                    for (int last = 0; last < n; last++)
                    {
                        if ((m & (1 << last)) == 0) continue;
                        int rest = m & ~(1 << last);
                        if (rest == 0) { best[m, last] = Dist(-1, last); back[m, last] = -1; continue; }
                        best[m, last] = double.MaxValue;
                        for (int prev = 0; prev < n; prev++)
                        {
                            if ((rest & (1 << prev)) == 0) continue;
                            double d = best[rest, prev] + Dist(prev, last);
                            if (d < best[m, last]) { best[m, last] = d; back[m, last] = prev; }
                        }
                    }
                int end = 0, mask = (1 << n) - 1;
                for (int i = 1; i < n; i++) if (best[mask, i] < best[mask, end]) end = i;
                var path = new List<Stop>();
                while (end >= 0) { path.Add(stops[end]); int prev = back[mask, end]; mask &= ~(1 << end); end = prev; }
                path.Reverse();
                return path;
            }

            var order = new List<int>();
            var remaining = Enumerable.Range(0, n).ToList();
            for (int cur = -1; remaining.Count > 0;)
            {
                cur = remaining.OrderBy(i => Dist(cur, i)).First();
                order.Add(cur);
                remaining.Remove(cur);
            }
            double Length()
            {
                double total = Dist(-1, order[0]);
                for (int i = 1; i < order.Count; i++) total += Dist(order[i - 1], order[i]);
                return total;
            }
            double shortest = Length();
            for (bool improved = true; improved;)
            {
                improved = false;
                for (int i = 0; i < n - 1; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        order.Reverse(i, j - i + 1);
                        double len = Length();
                        if (len < shortest * (1 - 1e-9)) { shortest = len; improved = true; }
                        else order.Reverse(i, j - i + 1);
                    }
            }
            return order.Select(i => stops[i]).ToList();
        }
    }
}
