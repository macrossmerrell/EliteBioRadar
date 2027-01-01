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

        private List<ExplorationRoute.Stop> _route = new();                                   // done ones first, then in flying order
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

        internal static bool IsWorthMapping(BodyScanDetail b) =>
            b.BioSignalCount > 0 || HighValueClasses.Contains(b.PlanetClass) ||
            string.Equals(b.TerraformState, "Terraformable", StringComparison.OrdinalIgnoreCase) ||
            ScanValueEstimator.EstimateIfMapped(b) >= HighValueThreshold;

        private void BuildRoute(List<BodyScanDetail> bodies)
        {
            _route = new List<ExplorationRoute.Stop>();
            _routeSteps.Clear();
            _moonWorthIds = new HashSet<int>();
            if (_hideRouteLine && _hideRouteSteps) return;

            if (_routeOrbits == null) { _routeOrbits = new OrreryView(); _routeOrbits.Stop(); }
            var system = _watcher.StarSystem;
            _routeOrbits.SetSystem(system, bodies.Where(b => b.BodyID >= 0).ToList(), _watcher.GetBaryCentreOrbits(system));
            var plan = ExplorationRoute.Build(_watcher, system, bodies, _routeOrbits, IsWorthMapping);
            _route = plan.Stops;
            _moonWorthIds = plan.MoonWorthIds;
            foreach (var s in _route.Where(s => !s.Done)) _routeSteps[s.Body.BodyName] = s.Step;
        }

        // ---------------------------------------------------------------
        //  The line under the summary
        // ---------------------------------------------------------------
        private UIElement? BuildRouteLine()
        {
            if (_hideRouteLine || _route.Count == 0) return null;
            var ahead = _route.Where(s => !s.Done).ToList();

            var text = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(new Run("SUGGESTED ROUTE  ") { Foreground = Accent, FontWeight = FontWeights.Bold });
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
                    Text = "Gold: high value   ✓ mapped   Green dot: high value moon", Foreground = TextDim, FontSize = 10.5,
                    Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
                });
            }

            return new Border
            {
                Background = Panel2, BorderBrush = BorderSoft, BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(16, 7, 16, 7), Child = panel,
            };
        }

        private UIElement RouteChip(ExplorationRoute.Stop s)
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
                           (moon ? " · has a high value moon" : "");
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
