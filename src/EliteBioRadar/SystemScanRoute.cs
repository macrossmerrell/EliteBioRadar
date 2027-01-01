using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace EliteBioRadar
{
    // Exploration order: the planets (not moons) still to map, in a short flying order worked out from their real positions (the orrery's
    // orbit maths). Shown as one line under the summary and as step numbers on the cards, each with its own button at the top of the window.
    public partial class SystemScanWindow
    {
        private bool _hideRouteLine, _hideRouteSteps, _routeExpanded;

        private sealed class RouteStop
        {
            public BodyScanDetail Body = null!;
            public string Section = "";     // the name's star letters ("A", "AB"); empty when the system has no letters
            public string Label = "";       // the number within the section
            public bool Done;               // already mapped
            public int Step;                // 1.. in flying order; 0 when done
            public OrreryView.Vec Pos;
        }

        private List<RouteStop> _route = new();                                   // done ones first, then in flying order
        private readonly Dictionary<string, int> _routeSteps = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<int> _moonWorthIds = new();                               // planets with a moon worth a visit
        private OrreryView? _routeOrbits;                                         // used only for its orbit maths, never shown

        private void BtnToggleRouteLine_Click(object sender, RoutedEventArgs e)
        {
            _hideRouteLine = !_hideRouteLine;
            UpdateRouteButtons();
            SaveWindowState();
            Populate();
        }

        private void BtnToggleRouteSteps_Click(object sender, RoutedEventArgs e)
        {
            _hideRouteSteps = !_hideRouteSteps;
            UpdateRouteButtons();
            SaveWindowState();
            Populate();
        }

        private void UpdateRouteButtons()
        {
            btnToggleRouteLine.Content = _hideRouteLine ? "Show Route" : "Hide Route";
            btnToggleRouteSteps.Content = _hideRouteSteps ? "Show Steps" : "Hide Steps";
        }

        private bool IsDone(BodyScanDetail b) => b.IsMapped || (DiscoveryIndex.IsReady && DiscoveryIndex.IsMappedByMe(b.BodyName));

        private bool IsWorthMapping(BodyScanDetail b) =>
            b.BioSignalCount > 0 || HighValueClasses.Contains(b.PlanetClass) ||
            string.Equals(b.TerraformState, "Terraformable", StringComparison.OrdinalIgnoreCase) ||
            ScanValueEstimator.EstimateIfMapped(b) >= HighValueThreshold;

        private void BuildRoute(List<BodyScanDetail> bodies, Dictionary<int, BodyScanDetail> byId)
        {
            _route = new List<RouteStop>();
            _routeSteps.Clear();
            _moonWorthIds = new HashSet<int>();
            if (_hideRouteLine && _hideRouteSteps) return;

            var planets = bodies.Where(b => !b.IsStar && !b.IsBelt && b.BodyID >= 0 && !IsSatellite(b, byId)).ToList();
            if (planets.Count == 0) return;

            // A moon worth a visit marks its planet, however deep the moon sits.
            foreach (var moon in bodies.Where(b => !b.IsStar && !b.IsBelt && IsSatellite(b, byId)))
            {
                if (IsDone(moon) || !IsWorthMapping(moon)) continue;
                var top = moon;
                for (int guard = 0; guard < 8 && IsSatellite(top, byId) && byId.TryGetValue(top.ParentBodyID, out var up); guard++) top = up;
                _moonWorthIds.Add(top.BodyID);
            }

            if (_routeOrbits == null) { _routeOrbits = new OrreryView(); _routeOrbits.Stop(); }
            var system = _watcher.StarSystem;
            _routeOrbits.SetSystem(system, bodies.Where(b => b.BodyID >= 0).ToList(), _watcher.GetBaryCentreOrbits(system));
            var now = DateTime.UtcNow;

            var stops = new List<RouteStop>();
            foreach (var b in planets.OrderBy(BodyOrderKey))
            {
                var shortName = EliteWatcherService.GetShortBodyName(b.BodyName, system).ToUpperInvariant();
                var prefix = BodyOrderKey(b).prefix.ToUpperInvariant();
                stops.Add(new RouteStop
                {
                    Body = b,
                    Section = prefix,
                    Label = prefix.Length > 0 && shortName.StartsWith(prefix + " ", StringComparison.Ordinal) ? shortName.Substring(prefix.Length + 1) : shortName,
                    Done = IsDone(b),
                    Pos = _routeOrbits.PositionOf(b.BodyID, now),
                });
            }

            // Start at the last planet visited or mapped here (a moon counts as its planet), else at the star you arrive at.
            BodyScanDetail? Named(string name) => bodies.FirstOrDefault(b => string.Equals(b.BodyName, name, StringComparison.OrdinalIgnoreCase));
            var here = Named(_watcher.LastVisitedBody) ?? Named(_watcher.CurrentBody);
            var arrival = bodies.Where(b => b.IsStar && b.BodyID >= 0).OrderBy(b => b.DistanceFromArrivalLS).FirstOrDefault();
            var from = here ?? arrival;
            var at = from != null && from.BodyID >= 0 ? _routeOrbits.PositionOf(from.BodyID, now) : new OrreryView.Vec(0, 0, 0);

            // Nearest star group first, each group flown completely before the next.
            var left = stops.Where(s => !s.Done).GroupBy(s => s.Section).Select(g => g.ToList()).ToList();
            var ordered = new List<RouteStop>();
            while (left.Count > 0)
            {
                var group = left.OrderBy(g => g.Min(s => (s.Pos - at).Len)).First();
                left.Remove(group);
                var path = ShortestPath(at, group);
                ordered.AddRange(path);
                at = path[^1].Pos;
            }
            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].Step = i + 1;
                _routeSteps[ordered[i].Body.BodyName] = i + 1;
            }
            _route = stops.Where(s => s.Done).Concat(ordered).ToList();
        }

        // The shortest one-way path from `start` through every stop: exact up to 12 stops, else nearest-neighbour then 2-opt.
        private static List<RouteStop> ShortestPath(OrreryView.Vec start, List<RouteStop> stops)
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
                var path = new List<RouteStop>();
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

        // ---------------------------------------------------------------
        //  The line under the summary
        // ---------------------------------------------------------------
        private UIElement? BuildRouteLine()
        {
            if (_hideRouteLine || _route.Count == 0) return null;
            var ahead = _route.Where(s => !s.Done).ToList();

            var text = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(new Run("ROUTE  ") { Foreground = Accent, FontWeight = FontWeights.Bold });
            if (ahead.Count == 0) text.Inlines.Add(new Run("every planet mapped ✓") { Foreground = TextMid });
            else
            {
                var first = ahead[0];
                text.Inlines.Add(new Run($" {(first.Section + " " + first.Label).Trim()} ") { Foreground = Brush("#05181b"), Background = Accent, FontWeight = FontWeights.Bold });
                foreach (var s in ahead.Skip(1).TakeWhile(s => s.Section == first.Section))
                    text.Inlines.Add(new Run(" → " + s.Label) { Foreground = IsWorthMapping(s.Body) ? ValueColor : TextBright });
                var later = ahead.Select(s => s.Section).Distinct().Where(x => x != first.Section).ToList();
                if (later.Count > 0) text.Inlines.Add(new Run("   then " + string.Join(", ", later.Select(x => x.Length > 0 ? x : "the other planets"))) { Foreground = TextDim });
            }

            var toggle = new TextBlock
            {
                Text = _routeExpanded ? "less ▴" : "full ▾", Foreground = TextMid, FontSize = 11, Cursor = Cursors.Hand,
                Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            var head = new DockPanel { Background = System.Windows.Media.Brushes.Transparent };
            DockPanel.SetDock(toggle, Dock.Right);
            head.Children.Add(toggle);
            head.Children.Add(text);
            head.Cursor = Cursors.Hand;
            head.MouseLeftButtonUp += (_, __) => { _routeExpanded = !_routeExpanded; Populate(); };

            var panel = new StackPanel();
            panel.Children.Add(head);
            if (_routeExpanded)
            {
                // Sections in the order they are flown; mapped planets lead their own section, dimmed.
                var sections = ahead.Select(s => s.Section).Concat(_route.Select(s => s.Section)).Distinct().ToList();
                foreach (var section in sections)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                    var name = new TextBlock
                    {
                        Text = section.Length > 0 ? section : "PLANETS", Foreground = TextBright, FontWeight = FontWeights.Bold, FontSize = 12,
                        Width = 60, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0),
                    };
                    DockPanel.SetDock(name, Dock.Left);
                    row.Children.Add(name);
                    var chips = new WrapPanel();
                    foreach (var s in _route.Where(s => s.Section == section)) chips.Children.Add(RouteChip(s));
                    row.Children.Add(chips);
                    panel.Children.Add(row);
                }
                panel.Children.Add(new TextBlock
                {
                    Text = "gold: worth mapping   ✓ mapped   green dot: a moon worth a visit", Foreground = TextDim, FontSize = 10.5,
                    Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
                });
            }

            return new Border
            {
                Background = Panel2, BorderBrush = BorderSoft, BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(16, 7, 16, 7), Child = panel,
            };
        }

        private UIElement RouteChip(RouteStop s)
        {
            bool next = s.Step == 1, worth = !s.Done && IsWorthMapping(s.Body), moon = _moonWorthIds.Contains(s.Body.BodyID);
            var inner = new TextBlock
            {
                Text = s.Done ? s.Label + " ✓" : s.Label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = next ? FontWeights.Bold : FontWeights.Normal,
                Foreground = next ? Brush("#05181b") : s.Done ? TextDim : worth ? ValueColor : TextBright,
            };
            var box = new Border
            {
                Child = inner, MinWidth = 30, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 8, 4),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2),
                BorderBrush = next ? Accent : worth ? ValueColor : BorderC, Background = next ? Accent : Panel2,
            };
            var grid = new Grid();
            grid.Children.Add(box);
            if (moon)
                grid.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 7, Height = 7, Fill = HighValueGreen, HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, 5, 0),
                });
            grid.ToolTip = $"{EliteWatcherService.GetShortBodyName(s.Body.BodyName, _watcher.StarSystem)} · {FormatClass(s.Body)} · {s.Body.DistanceFromArrivalLS:N0} ls from arrival" +
                           (s.Done ? " · mapped" : $" · ≈ {PayoutData.FormatCredits((long)ScanValueEstimator.EstimateIfMapped(s.Body))} mapped") +
                           (moon ? " · has a moon worth a visit" : "");
            return MakeDetailClickable(grid, s.Body);
        }

        // The step number on a card's top-left corner; the card is returned as it is when the planet has no step.
        private UIElement WithRouteStep(BodyScanDetail b, UIElement card)
        {
            if (_hideRouteSteps || !_routeSteps.TryGetValue(b.BodyName, out var step)) return card;
            var grid = new Grid();
            grid.Children.Add(card);
            grid.Children.Add(new Border
            {
                MinWidth = 20, Height = 20, CornerRadius = new CornerRadius(10), Padding = new Thickness(4, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-7, -7, 0, 0),
                BorderBrush = Accent, BorderThickness = new Thickness(1), Background = step == 1 ? Accent : Panel2, IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = step.ToString(), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = step == 1 ? Brush("#05181b") : Accent,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
            return grid;
        }
    }
}
