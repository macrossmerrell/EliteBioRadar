using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace EliteBioRadar
{
    // The star panel: clicking a star's header (or an attached star's card) in System Scan opens the side panel with everything the journal says about the
    // star - class, temperature, mass, radius, magnitude, age, rotation - a few derived figures (luminosity, habitable zone, frost line, scoopable, value),
    // its shared orbit when it is one of a pair (partner, separation, period, mass split, a scale drawing, and what the pair itself orbits), and the
    // bodies that orbit it, each one opening its own panel.
    public partial class SystemScanWindow
    {
        private const double SolarRadiusM = 695_700_000.0, SolarMassToJupiter = 1047.6, LightSecondM = 299_792_458.0, AuM = 1.495978707e11;

        private void BuildStarDetailContent(BodyScanDetail b)
        {
            var s = detailStack;
            var inv = CultureInfo.InvariantCulture;
            string Short(BodyScanDetail x) => EliteWatcherService.GetShortBodyName(x.BodyName, _watcher.StarSystem).ToUpperInvariant();

            // Header: name, class, close button.
            var head = new DockPanel();
            var close = new Button
            {
                Content = "✕", Width = 22, Height = 22, Padding = new Thickness(0), Background = Brush("#0a1616"), Foreground = TextMid,
                BorderBrush = BorderC, BorderThickness = new Thickness(1), FontFamily = new FontFamily("Consolas"), FontSize = 12,
            };
            close.Click += (_, __) => CloseBodyDetail();
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            var nameStack = new StackPanel();
            nameStack.Children.Add(DText(Short(b), TextBright, 20, true));
            nameStack.Children.Add(DText(StarClassNames.GetDisplayName(b.StarType) + (b.ParentChain.Count == 0 ? "  ·  primary star" : ""), ClassText, 11.5, false, new Thickness(0, 1, 0, 0)));
            head.Children.Add(nameStack);
            s.Children.Add(head);

            // Chips.
            var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            bool scoop = IsScoopable(b.StarType);
            chips.Children.Add(Chip(scoop ? "scoopable" : "not scoopable", scoop ? Accent : Brush("#ff7b72"), null));
            if (b.WasDiscovered == false) chips.Children.Add(Chip("first discovery", ValueColor, null));
            else if (b.WasDiscovered == true) chips.Children.Add(Chip("discovered before", TextMid, null));
            if (StarRenderer.IsBlackHole(b.StarType) || b.StarType == "N") chips.Children.Add(Chip(b.StarType == "N" ? "neutron star: jet cone boost" : "black hole", Brush("#b978ff"), null));
            else if (b.StarType.StartsWith("D", StringComparison.OrdinalIgnoreCase)) chips.Children.Add(Chip("white dwarf: jet cone boost", Brush("#b978ff"), null));
            s.Children.Add(chips);

            // Hero: the star render beside its numbers.
            var hero = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var thumb = new Grid { Width = 128, Height = 128, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
            var render = GetCachedThumb("s|" + b.BodyName + "|128", ThumbSignature(b, 128), () => TryBuildStarShaderThumb(b, 128));
            if (render != null) thumb.Children.Add(render);
            else thumb.Children.Add(new Image { Source = StarRenderer.GetStarThumbFrame(b, 140, 140), Width = 128, Height = 128, Stretch = Stretch.Uniform });
            Grid.SetColumn(thumb, 0);
            hero.Children.Add(thumb);

            var kv = new Grid();
            kv.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            kv.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            void KV(Grid g, string k, string v, Brush? vc = null)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int r = g.RowDefinitions.Count - 1;
                var kt = DText(k, TextDim, 11.5, false, new Thickness(0, 1, 12, 1)); Grid.SetRow(kt, r); Grid.SetColumn(kt, 0); g.Children.Add(kt);
                var vt = DText(v, vc ?? TextBright, 11.5, false, new Thickness(0, 1, 0, 1)); Grid.SetRow(vt, r); Grid.SetColumn(vt, 1); g.Children.Add(vt);
                row++;
            }
            string cls = b.StarType.Length > 0 ? b.StarType.Split('_')[0] + (b.Subclass > 0 || b.StarType.Length <= 2 ? b.Subclass.ToString(inv) : "") : "?";
            if (!string.IsNullOrEmpty(b.Luminosity)) cls += " " + b.Luminosity + "  (" + LuminosityClassName(b.Luminosity) + ")";
            KV(kv, "Class", cls);
            if (b.SurfaceTemperature > 0) KV(kv, "Temperature", $"{b.SurfaceTemperature:N0} K");
            if (b.StellarMass > 0) KV(kv, "Mass", b.StellarMass < 0.1 ? $"{b.StellarMass:F3} Sol  ({b.StellarMass * SolarMassToJupiter:N0} Jupiters)" : $"{b.StellarMass:F2} Sol");
            if (b.Radius > 0) KV(kv, "Radius", b.Radius / SolarRadiusM >= 0.01 ? $"{b.Radius / SolarRadiusM:F2} Sol  ({b.Radius / 1000.0:N0} km)" : $"{b.Radius / 1000.0:N0} km");
            var lum = ScanValueEstimator.LuminositySuns(b);
            if (lum is > 0) KV(kv, "Luminosity", lum.Value >= 0.01 ? $"{lum.Value:N2} Sol" : $"{lum.Value:E1} Sol");
            KV(kv, "Abs. magnitude", b.AbsoluteMagnitude.ToString("F2", inv));
            if (b.AgeMY > 0) KV(kv, "Age", b.AgeMY >= 1000 ? $"{b.AgeMY / 1000.0:F1} billion years" : $"{b.AgeMY:N0} million years");
            if (b.RotationPeriod != 0) KV(kv, "Rotation", FormatPeriod(Math.Abs(b.RotationPeriod)) + (b.AxialTilt != 0 ? $"  ·  tilt {Math.Abs(b.AxialTilt) * 180 / Math.PI:F0}°" : ""));
            if (b.DistanceFromArrivalLS >= 1) KV(kv, "From arrival", $"{b.DistanceFromArrivalLS:N0} ls");
            Grid.SetColumn(kv, 1);
            hero.Children.Add(kv);
            s.Children.Add(hero);

            // Zones (worked out from the luminosity, so marked as estimates).
            var hz = ScanValueEstimator.HabitableZoneAU(b);
            if (lum is > 0)
            {
                s.Children.Add(DSection("ZONES  (ESTIMATED)"));
                var z = new Grid();
                z.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                z.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (hz.HasValue) KV(z, "Habitable zone", $"{Ls(hz.Value.innerAU * AuM)} – {Ls(hz.Value.outerAU * AuM)}", HzColor);
                KV(z, "Frost line", "from " + Ls(2.7 * Math.Sqrt(lum.Value) * AuM));
                s.Children.Add(z);
            }

            // Shared orbit: the star is one of a pair (or more) round a barycentre, or orbits another body directly.
            var byId = _detailBodies.Where(x => x.BodyID >= 0).GroupBy(x => x.BodyID).ToDictionary(g => g.Key, g => g.First());
            if (b.ParentChain.Count > 0)
            {
                var (kind, pid) = b.ParentChain[0];
                if (kind == "Null") AddSharedOrbitSection(s, b);
                else
                {
                    s.Children.Add(DSection("ORBIT"));
                    var g = new Grid();
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    KV(g, "Orbits", byId.TryGetValue(pid, out var parent) ? Short(parent) : $"body {pid}");
                    if (b.SemiMajorAxis > 0) KV(g, "Distance", Ls(b.SemiMajorAxis) + (b.SemiMajorAxis > 0.05 * AuM ? $"  ({b.SemiMajorAxis / AuM:F2} AU)" : ""));
                    if (b.OrbitalPeriod != 0) KV(g, "Period", FormatPeriod(Math.Abs(b.OrbitalPeriod)));
                    KV(g, "Eccentricity", b.Eccentricity.ToString("0.###", inv));
                    s.Children.Add(g);
                }
            }

            // What orbits it: planets (moons sit under them), belts, and stars that orbit it.
            bool subStar = IsSubStar(b, byId);   // a star in a numbered position: what goes round it are its moons
            var planets = _detailBodies.Where(x => !x.IsStar && !x.IsBelt && (subStar ? x.ParentBodyID == b.BodyID : !IsSatellite(x, byId) && RootStarBodyId(x, byId) == b.BodyID)).OrderBy(x => x.SemiMajorAxis).ToList();
            var moons = _detailBodies.Count(x => !x.IsStar && !x.IsBelt && !subStar && IsSatellite(x, byId) && RootStarBodyId(x, byId) == b.BodyID);
            var belts = b.Rings.Where(r => r.Name.Contains("Belt", StringComparison.OrdinalIgnoreCase)).ToList();
            var rings = b.Rings.Where(r => !r.Name.Contains("Belt", StringComparison.OrdinalIgnoreCase)).ToList();
            var subStars = _detailBodies.Where(x => x.IsStar && x.ParentBodyID == b.BodyID).ToList();
            if (planets.Count + belts.Count + rings.Count + subStars.Count > 0)
            {
                s.Children.Add(DSection("ORBITING IT"));
                var parts = new List<string>();
                if (planets.Count > 0) parts.Add($"{planets.Count} {(subStar ? "moon" : "planet")}{(planets.Count == 1 ? "" : "s")}");
                if (moons > 0) parts.Add($"{moons} moon{(moons == 1 ? "" : "s")}");
                if (belts.Count > 0) parts.Add($"{belts.Count} belt{(belts.Count == 1 ? "" : "s")}");
                if (subStars.Count > 0) parts.Add($"{subStars.Count} star{(subStars.Count == 1 ? "" : "s")}");
                s.Children.Add(DText(string.Join("  ·  ", parts) + (planets.Count > 0 ? "  (scanned so far)" : ""), TextMid, 11.5));
                var wrap = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
                foreach (var x in subStars.Concat(planets))
                {
                    var chip = (Border)Chip(Short(x), x.IsStar ? HzColor : TextBright, null);
                    chip.Cursor = Cursors.Hand;
                    chip.ToolTip = "Open its panel";
                    var target = x;
                    chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowBodyDetail(target); };
                    wrap.Children.Add(chip);
                }
                s.Children.Add(wrap);
                foreach (var r in belts) s.Children.Add(DText($"{MainWindow.FormatRingClass(r.RingClass)} belt  ·  {Ls(r.InnerRad)} to {Ls(r.OuterRad)}", TextMid, 11, false, new Thickness(0, 2, 0, 0)));
                foreach (var r in rings) s.Children.Add(DText($"{MainWindow.FormatRingClass(r.RingClass)} ring  ·  {r.InnerRad / 1000.0:N0} to {r.OuterRad / 1000.0:N0} km", TextMid, 11, false, new Thickness(0, 2, 0, 0)));
            }

            // Value (the standard star formula: k + mass x k / 66.25; first discovery pays about 2.6 times as much).
            double k = StarRenderer.IsBlackHole(b.StarType) || b.StarType == "N" ? 22628 : b.StarType.StartsWith("D", StringComparison.OrdinalIgnoreCase) ? 14057 : 1200;
            double value = k + b.StellarMass * k / 66.25;
            s.Children.Add(DSection("VALUE"));
            s.Children.Add(DText($"scan ≈ {PayoutData.FormatCredits((long)value)}" + (b.WasDiscovered == false ? $"   ·   with first discovery ≈ {PayoutData.FormatCredits((long)(value * 2.6))}" : ""), ValueColor));
        }

        // Shared orbit (stars and, since 2026-12-05, planets and moons): the body is one of a pair (or more) round a barycentre, its first parent being a Null.
        // Partner, separation, mass split (from the distances to the centre; planets also show their own masses), pair period, eccentricity, inclination,
        // what the pair itself orbits (the barycentre's ScanBaryCentre line) and a to-scale drawing. Returns false when the body has no shared centre.
        private bool AddSharedOrbitSection(StackPanel s, BodyScanDetail b)
        {
            if (b.ParentChain.Count == 0 || b.ParentChain[0].Item1 != "Null") return false;
            int pid = b.ParentChain[0].Item2;
            var inv = CultureInfo.InvariantCulture;
            string Short(BodyScanDetail x) => EliteWatcherService.GetShortBodyName(x.BodyName, _watcher.StarSystem).ToUpperInvariant();
            void KV(Grid g, string k, string v, Brush? vc = null)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int r = g.RowDefinitions.Count - 1;
                var kt = DText(k, TextDim, 11.5, false, new Thickness(0, 1, 12, 1)); Grid.SetRow(kt, r); Grid.SetColumn(kt, 0); g.Children.Add(kt);
                var vt = DText(v, vc ?? TextBright, 11.5, false, new Thickness(0, 1, 0, 1)); Grid.SetRow(vt, r); Grid.SetColumn(vt, 1); g.Children.Add(vt);
            }
            var byId = _detailBodies.Where(x => x.BodyID >= 0).GroupBy(x => x.BodyID).ToDictionary(g => g.Key, g => g.First());
            bool currentSystem = !string.IsNullOrEmpty(_watcher.StarSystem) && b.BodyName.StartsWith(_watcher.StarSystem, StringComparison.OrdinalIgnoreCase);
            var baryOrbits = currentSystem ? _watcher.GetBaryCentreOrbits(_watcher.StarSystem) : new Dictionary<int, BodyScanDetail>();

            var partners = _detailBodies.Where(x => !ReferenceEquals(x, b) && x.BodyID != b.BodyID && x.ParentChain.Count > 0 && x.ParentChain[0] == ("Null", pid)).OrderBy(x => x.BodyID).ToList();
            s.Children.Add(DSection("SHARED ORBIT"));
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (partners.Count == 0) KV(grid, "Partner", "not scanned yet", TextMid);
            else KV(grid, partners.Count == 1 ? "Partner" : "Partners", string.Join(", ", partners.Select(p => Short(p) + (p.IsStar ? $" ({p.StarType.Split('_')[0]}{(p.StarType.Length <= 2 ? p.Subclass.ToString(inv) : "")})" : ""))));
            var p1 = partners.Count == 1 ? partners[0] : null;
            if (p1 != null && b.SemiMajorAxis > 0 && p1.SemiMajorAxis > 0)
            {
                double sep = b.SemiMajorAxis + p1.SemiMajorAxis;
                KV(grid, "Separation", $"{Ls(sep)}" + (sep > 0.05 * AuM ? $"  ({sep / AuM:F2} AU)" : $"  ({sep / 1000.0:N0} km)"));
                // Each one's distance from the shared centre goes inversely with its mass.
                double share = p1.SemiMajorAxis / sep;
                KV(grid, "Mass split", $"{Short(b)} {share:P0}  ·  {Short(p1)} {1 - share:P0}");
                if (!b.IsStar && !p1.IsStar && b.MassEM > 0 && p1.MassEM > 0)
                    KV(grid, "Masses", $"{Short(b)} {FormatEarthMass(b.MassEM)}  ·  {Short(p1)} {FormatEarthMass(p1.MassEM)}");
            }
            else if (b.SemiMajorAxis > 0) KV(grid, "Distance from centre", Ls(b.SemiMajorAxis));
            if (b.OrbitalPeriod != 0) KV(grid, "Pair period", FormatPeriod(Math.Abs(b.OrbitalPeriod)));
            KV(grid, "Eccentricity", b.Eccentricity.ToString("0.###", inv) + (b.Eccentricity < 0.05 ? "  (near circle)" : b.Eccentricity > 0.5 ? "  (very elongated)" : ""));
            if (b.OrbitalInclination != 0) KV(grid, "Inclination", $"{b.OrbitalInclination:F1}°");
            // What the pair itself goes round: the barycentre's own orbit line (ScanBaryCentre), and the next parent in the chain.
            if (b.ParentChain.Count > 1)
            {
                var (k2, id2) = b.ParentChain[1];
                string outer = byId.TryGetValue(id2, out var ob) ? Short(ob) : k2 == "Null" ? "the system's centre" : $"body {id2}";
                string per = baryOrbits.TryGetValue(pid, out var bo) && bo.OrbitalPeriod != 0 ? " every " + FormatPeriod(Math.Abs(bo.OrbitalPeriod)) : "";
                string dist = bo != null && bo.SemiMajorAxis > 0 ? $"  ·  {Ls(bo.SemiMajorAxis)} out" : "";
                KV(grid, "Pair orbits", outer + per + dist);
            }
            s.Children.Add(grid);
            if (p1 != null && b.SemiMajorAxis > 0 && p1.SemiMajorAxis > 0) s.Children.Add(BuildPairDrawing(b, p1, Short(b), Short(p1)));
            return true;
        }

        private static string FormatEarthMass(double em) => em >= 0.01 ? $"{em:F3} Earth" : $"{em:E2} Earth";

        // A to-scale sketch of a pair round its shared centre: each orbit drawn at its own distance, the two bodies on opposite sides, the centre marked.
        private UIElement BuildPairDrawing(BodyScanDetail a, BodyScanDetail b, string nameA, string nameB)
        {
            const double W = 380, H = 100, Cx = W / 2, Cy = 52, MaxR = 160;
            var c = new Canvas { Width = W, Height = H, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            double big = Math.Max(a.SemiMajorAxis, b.SemiMajorAxis), scale = MaxR / big;
            double ra = Math.Max(4, a.SemiMajorAxis * scale), rb = Math.Max(4, b.SemiMajorAxis * scale);
            var ringPen = Brush("#1d4a4a");
            foreach (var r in new[] { ra, rb })
            {
                var e = new Ellipse { Width = r * 2, Height = r * 0.62, Stroke = ringPen, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 } };
                Canvas.SetLeft(e, Cx - r); Canvas.SetTop(e, Cy - r * 0.31); c.Children.Add(e);
            }
            c.Children.Add(new Line { X1 = Cx - 5, Y1 = Cy, X2 = Cx + 5, Y2 = Cy, Stroke = Accent, StrokeThickness = 1 });
            c.Children.Add(new Line { X1 = Cx, Y1 = Cy - 5, X2 = Cx, Y2 = Cy + 5, Stroke = Accent, StrokeThickness = 1 });
            void Body(BodyScanDetail x, double px, string label)
            {
                Color col = Color.FromRgb(0xcf, 0xe8, 0xe8);
                if (x.IsStar && !StarRenderer.IsBlackHole(x.StarType)) { var (core, _, _) = StarRenderer.GetStarColors(x.SurfaceTemperature > 0 ? x.SurfaceTemperature : 5700, x.StarType); col = core; }
                else if (StarRenderer.IsBlackHole(x.StarType)) col = Colors.Black;
                double d = x.IsStar ? 12 : 8;
                var dot = new Ellipse { Width = d, Height = d, Fill = new SolidColorBrush(col), Stroke = x.IsStar && StarRenderer.IsBlackHole(x.StarType) ? Brush("#ffb347") : null };
                Canvas.SetLeft(dot, px - d / 2); Canvas.SetTop(dot, Cy - d / 2); c.Children.Add(dot);
                var t = new TextBlock { Text = label, Foreground = TextBright, FontSize = 11 };
                t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(t, Math.Max(0, Math.Min(W - t.DesiredSize.Width, px - t.DesiredSize.Width / 2))); Canvas.SetTop(t, Cy + 10); c.Children.Add(t);
            }
            Body(a, Cx - ra, nameA);
            Body(b, Cx + rb, nameB);
            return c;
        }

        private static string Ls(double metres)
        {
            if (metres <= 0) return "—";
            double ls = metres / LightSecondM;
            if (ls >= 10) return $"{ls:N0} ls";
            if (ls >= 0.1) return $"{ls:N1} ls";
            return $"{metres / 1000.0:N0} km";
        }

        private static string FormatPeriod(double seconds)
        {
            double h = seconds / 3600.0, d = h / 24.0, y = d / 365.25;
            if (y >= 2) return y >= 1000 ? $"{y:N0} years" : $"{y:N1} years";
            if (d >= 2) return $"{d:N1} days";
            return $"{h:N1} hours";
        }

        // Fuel scooping works on the main-sequence and giant classes K, G, B, F, O, A and M (the "KGBFOAM" rule), not on dwarfs, white dwarfs, neutron stars or black holes.
        private static bool IsScoopable(string starType)
        {
            // Plain classes are one letter ("K"); giants carry a suffix ("K_OrangeGiant", "M_RedSuperGiant"). MS, AeBe and the like are other classes, not scoopable.
            if (string.IsNullOrEmpty(starType) || "KGBFOAM".IndexOf(char.ToUpperInvariant(starType[0])) < 0) return false;
            return starType.Length == 1 || starType[1] == '_';
        }

        private static string LuminosityClassName(string lum)
        {
            string r = new string(lum.TakeWhile(ch => ch == 'I' || ch == 'V' || ch == '0').ToArray());
            return r switch
            {
                "0" => "hypergiant", "I" or "Ia0" => "supergiant", "II" => "bright giant", "III" => "giant", "IV" => "subgiant",
                "V" => "main sequence", "VI" => "subdwarf", "VII" => "white dwarf", _ => lum.StartsWith("I") ? "supergiant" : "",
            };
        }
    }
}
