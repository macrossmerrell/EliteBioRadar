using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace EliteBioRadar
{
    // System Map: a live orrery of the current system, built from the journal's own orbits (Scan: SemiMajorAxis, Eccentricity, OrbitalInclination,
    // Periapsis, AscendingNode, MeanAnomaly at the event's timestamp, OrbitalPeriod, Parents; ScanBaryCentre for the shared centres of pairs).
    // Bodies sit where the game has them now. Distances are compressed (log scale) so a moon a few thousand km out and a companion star thousands
    // of Ls away fit one screen; orbit shapes, tilts and phases are real. Only scanned bodies appear.
    public partial class SystemMapWindow : Window
    {
        private readonly EliteWatcherService _watcher;
        private readonly DispatcherTimer _watchTimer;
        private string _lastSignature = "";

        // Chrome blues follow the colour theme (Theme.MapChart); the meaning colours (bio, geo, footfall) pass through unchanged.
        private static SolidColorBrush CardBright => Frozen("#E6F1FB");
        private static SolidColorBrush CardMid    => Frozen("#B5D4F4");
        private static SolidColorBrush CardDim    => Frozen("#85B7EB");
        private static SolidColorBrush BioGreen   => Frozen("#97C459");
        private static SolidColorBrush GeoAmber   => Frozen("#FAC775");
        private static SolidColorBrush FfViolet   => Frozen("#AFA9EC");
        private static SolidColorBrush ButtonOn   => Frozen("#185FA5");
        private static SolidColorBrush ButtonOff  => Frozen("#08101c");

        private static readonly Dictionary<string, SolidColorBrush> _brushes = new(StringComparer.OrdinalIgnoreCase);
        private static Theme.Palette? _brushTheme;
        private static SolidColorBrush Frozen(string hex)
        {
            if (_brushTheme != Theme.Current) { _brushes.Clear(); _brushTheme = Theme.Current; }
            if (_brushes.TryGetValue(hex, out var b)) return b;
            b = new SolidColorBrush(Theme.MapChart(hex)); b.Freeze();
            return _brushes[hex] = b;
        }

        public SystemMapWindow(EliteWatcherService watcher)
        {
            InitializeComponent();
            _watcher = watcher;

            var saved = AppSettings.Load();
            if (saved.SystemMapLeft.HasValue && saved.SystemMapTop.HasValue)
            {
                double left = saved.SystemMapLeft.Value, top = saved.SystemMapTop.Value;
                double width = saved.SystemMapWidth ?? Width, height = saved.SystemMapHeight ?? Height;
                bool onScreen = System.Windows.Forms.Screen.AllScreens.Any(s =>
                    left < s.WorkingArea.Right && left + width > s.WorkingArea.Left &&
                    top < s.WorkingArea.Bottom && top + height > s.WorkingArea.Top);
                if (onScreen)
                {
                    Left = left; Top = top; Width = width; Height = height;
                    WindowStartupLocation = WindowStartupLocation.Manual;
                }
            }

            orrery.SelectionChanged += ShowCard;
            orrery.BioDone = _watcher.CompletedBioCount;
            orrery.GeoFound = _watcher.FoundGeoCount;
            orrery.FrameDrawn += () =>
            {
                txtClock.Text = orrery.SimTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + (orrery.Speed == 1 ? "  LIVE" : "");
                txtZoom.Text = $"zoom {orrery.Zoom:0.0}×";
            };
            UpdateSpeedButtons();

            Rebuild();
            orrery.SpreadLevel = saved.SystemMapSpreadLevel;
            orrery.RouteMode = Math.Clamp(saved.SystemMapRouteMode, 0, 2);
            UpdateRouteButton();
            UpdateSpreadButton();
            _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _watchTimer.Tick += (_, __) =>
            {
                var sig = Signature();
                if (sig != _lastSignature) Rebuild();
                orrery.CurrentBodyName = _watcher.CurrentBody ?? "";
                if (orrery.Selected != null) ShowCard();   // keeps the distance from you and what is left to do current
            };
            _watchTimer.Start();

            Action onTheme = () =>
            {
                UpdateSpeedButtons();
                UpdateSpreadButton();
                if (orrery.Selected != null) ShowCard();
                orrery.InvalidateVisual();
            };
            Theme.Changed += onTheme;

            Closed += (_, __) =>
            {
                Theme.Changed -= onTheme;
                _watchTimer.Stop();
                orrery.Stop();
                var s = AppSettings.Load();
                s.SystemMapLeft = Left; s.SystemMapTop = Top; s.SystemMapWidth = Width; s.SystemMapHeight = Height;
                AppSettings.Save(s);
            };
        }

        private void Header_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (header == null || headerTitle == null || headerTools == null) return;
            double need = headerTitle.DesiredSize.Width + headerTools.Children.OfType<FrameworkElement>().Sum(c => c.DesiredSize.Width);
            bool below = need > header.ActualWidth;
            if (below == (Grid.GetRow(headerTools) == 1)) return;
            Grid.SetRow(headerTools, below ? 1 : 0);
            Grid.SetColumn(headerTools, below ? 0 : 1);
            Grid.SetColumnSpan(headerTools, below ? 2 : 1);
            headerTools.Margin = new Thickness(0, below ? 8 : 0, 0, 0);
        }

        private List<BodyScanDetail> SystemBodies()
        {
            var list = _watcher.GetCurrentSystemBodyDetails();
            var star = _watcher.CurrentStarDetail;
            if (star != null && !list.Any(b => string.Equals(b.BodyName, star.BodyName, StringComparison.OrdinalIgnoreCase))) list.Add(star);
            string sys = _watcher.StarSystem ?? "";
            return list.Where(b => !b.IsBelt && b.BodyID >= 0 &&
                    (string.Equals(b.BodyName, sys, StringComparison.OrdinalIgnoreCase) || b.BodyName.StartsWith(sys + " ", StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        private string Signature()
        {
            string sys = _watcher.StarSystem ?? "";
            var bodies = SystemBodies();
            return sys + "#" + _watcher.LastVisitedBody + "#" + _watcher.CurrentBody + "#" + bodies.Count + "#" + _watcher.GetBaryCentreOrbits(sys).Count + "#" +
                   string.Join(",", bodies.OrderBy(b => b.BodyID).Select(b => $"{b.BodyID}:{b.BioSignalCount}:{b.GeoSignalCount}:{b.WasFootfalled}:{b.IsMapped}"));
        }

        private void Rebuild()
        {
            _lastSignature = Signature();
            string sys = _watcher.StarSystem ?? "";
            txtSysName.Text = string.IsNullOrEmpty(sys) ? "—" : sys.ToUpperInvariant();
            var bodies = SystemBodies();
            orrery.SetSystem(sys, bodies, _watcher.GetBaryCentreOrbits(sys));
            orrery.CurrentBodyName = _watcher.CurrentBody ?? "";
            PlanRoute(sys, bodies);
            txtEmpty.Visibility = bodies.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowCard();
        }

        private void BtnSpeed_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && double.TryParse(b.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s)) orrery.Speed = s;
            UpdateSpeedButtons();
        }

        private void BtnNow_Click(object sender, RoutedEventArgs e)
        {
            orrery.Speed = 1;
            orrery.ResetTime();
            UpdateSpeedButtons();
        }

        private void BtnFit_Click(object sender, RoutedEventArgs e) => orrery.ResetView();

        // Spread: cycles the distance curve from full log compression towards true spacing; remembered between sessions.
        private void BtnSpread_Click(object sender, RoutedEventArgs e)
        {
            orrery.SpreadLevel = (orrery.SpreadLevel + 1) % OrreryView.SpreadLevels.Length;
            UpdateSpreadButton();
            var s = AppSettings.Load(); s.SystemMapSpreadLevel = orrery.SpreadLevel; AppSettings.Save(s);
        }

        private void UpdateSpreadButton() => btnSpread.Content = orrery.SpreadLevel == 0 ? "Spread: log" : $"Spread: {orrery.SpreadLevel}";

        // Route: off, the next stop only, or the whole suggested route; remembered between sessions.
        private void BtnRoute_Click(object sender, RoutedEventArgs e)
        {
            orrery.RouteMode = (orrery.RouteMode + 1) % 3;
            UpdateRouteButton();
            var s = AppSettings.Load(); s.SystemMapRouteMode = orrery.RouteMode; AppSettings.Save(s);
        }

        private void UpdateRouteButton() => btnRoute.Content = orrery.RouteMode switch { 1 => "Route: next", 2 => "Route: full", _ => "Route: off" };

        // The same order as the System Scan window's Suggested Route.
        private void PlanRoute(string system, List<BodyScanDetail> bodies)
        {
            var plan = ExplorationRoute.Build(_watcher, system, bodies, orrery, SystemScanWindow.IsWorthMapping);
            orrery.RouteFromId = plan.FromId;
            orrery.RouteIds = plan.Stops.Where(s => !s.Done).Select(s => s.Body.BodyID).ToList();
        }

        private void UpdateSpeedButtons()
        {
            foreach (var b in new[] { btnSpeedLive, btnSpeed10m, btnSpeed30m, btnSpeed1h, btnSpeed4h, btnSpeed8h, btnSpeed1d, btnSpeed10d })
            {
                bool on = double.TryParse(b.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s == orrery.Speed;
                b.Background = on ? ButtonOn : ButtonOff;
                b.Foreground = on ? CardBright : CardDim;
            }
        }

        // The info card for the selected body (or barycentre).
        private void ShowCard()
        {
            var n = orrery.Selected;
            infoStack.Children.Clear();
            if (n == null) { infoCard.Visibility = Visibility.Collapsed; return; }
            infoCard.Visibility = Visibility.Visible;

            void Line(string text, Brush brush, double size = 12, bool bold = false) =>
                infoStack.Children.Add(new TextBlock { Text = text, Foreground = brush, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) });

            var d = n.Detail;
            Line(n.Label, CardBright, 13, true);
            if (n.IsBary)
            {
                Line("Barycentre", CardMid);
                Line("members: " + string.Join(", ", n.Kids.Select(k => k.Label)), CardDim);
            }
            else if (d == null)
            {
                Line(n.IsStar ? "Star (not scanned)" : "Body (not scanned)", CardMid);
            }
            else if (d.IsStar)
            {
                Line(StarClassNames.GetDisplayName(d.StarType) + $" · {d.StarType}{d.Subclass} {d.Luminosity}".TrimEnd(), CardMid);
                if (d.StellarMass > 0) Line($"mass {d.StellarMass:0.###} sol · {d.SurfaceTemperature:N0} K", CardDim);
            }
            else
            {
                Line(d.PlanetClass + (string.Equals(d.TerraformState, "Terraformable", StringComparison.OrdinalIgnoreCase) ? " · terraformable" : ""), CardMid);
                string atmo = d.AtmosphereType is "" or "None" ? "no atmosphere" : d.AtmosphereType;
                Line($"{d.SurfaceGravity / 9.80665:0.00} g · {d.SurfaceTemperature:N0} K · {atmo}", CardDim);
                if (d.Landable) Line("landable", CardDim);
            }

            var o = n.Orbit;
            if (d != null && d.DistanceFromArrivalLS > 0) Line($"{d.DistanceFromArrivalLS:N0} Ls from arrival", CardDim);
            var you = orrery.YouNode;
            if (you == n) Line("◉ you are here", CardBright);
            else if (orrery.DistanceFromYouLs(n, out bool approx) is double ls0)
            {
                string dist = ls0 >= 1 ? $"{ls0:N0} Ls" : $"{ls0 * 299792.458:N0} km";
                Line($"{(approx ? "≈ " : "")}{dist} from you ({you!.Label})", CardBright);
            }
            if (o != null && o.SemiMajorAxis > 0)
            {
                double ls = o.SemiMajorAxis / 299792458.0;
                string a = ls >= 1 ? $"{ls:N0} Ls" : $"{o.SemiMajorAxis / 1000:N0} km";
                Line($"orbit {a} · ecc {o.Eccentricity:0.00} · inc {o.OrbitalInclination:0}°", CardDim);
                double days = Math.Abs(o.OrbitalPeriod) / 86400.0;
                if (days > 0) Line("period " + (days >= 730 ? $"{days / 365.25:0.0} yr" : days >= 2 ? $"{days:0.0} d" : $"{days * 24:0.0} h"), CardDim);
            }
            else if (n.Approximate && !n.IsRoot) Line("orbit not scanned · position estimated", CardDim);

            var worth = orrery.WorthReasons(n);
            if (worth.Count > 0)
            {
                Line("WORTH A VISIT", CardMid, 11, true);
                foreach (var (text, col) in worth) { var br = new SolidColorBrush(col); br.Freeze(); Line("• " + text, br); }
            }
            if (d != null && !d.IsStar)
            {
                if (d.BioSignalCount > 0) Line($"◆ {d.BioSignalCount} biological signal{(d.BioSignalCount == 1 ? "" : "s")}", BioGreen);
                if (d.GeoSignalCount > 0) Line($"▲ {d.GeoSignalCount} geological signal{(d.GeoSignalCount == 1 ? "" : "s")}", GeoAmber);
            }
            var moons = n.Kids.Where(k => !k.IsBary && !k.IsStar).Select(k => k.Label).ToList();
            foreach (var bary in n.Kids.Where(k => k.IsBary)) moons.AddRange(bary.Kids.Select(k => k.Label));
            if (moons.Count > 0 && !(d?.IsStar ?? n.IsStar) && !n.IsBary) Line("moons: " + string.Join(", ", moons), CardDim);
        }
    }

    // The orrery itself: a custom-drawn element redrawn every frame (CompositionTarget.Rendering) while the window is open.
    public class OrreryView : FrameworkElement
    {
        public class Node
        {
            public int Id;
            public bool IsBary, IsStar, IsRoot, MoonLevel, Approximate;
            public double SubScale = 1;
            public bool StarLevel;                 // a star, or a barycentre holding stars, orbiting another star or barycentre
            public double Boost = 1;               // star-level only: how far its orbit is pushed out so its planet family clears its partners
            public BodyScanDetail? Detail;
            public BodyScanDetail? Orbit;          // the orbital elements in use (the body's own, the ScanBaryCentre's, or an estimate)
            public Node? Parent;
            public Basis Plane = Basis.Identity;  // the axes this node's orbit is given in, in system space
            public Basis Frame = Basis.Identity;  // this orbit's own axes in system space; the orbits of its children are given inside it
            public readonly List<Node> Kids = new();
            public string Label = "";
            public Color Colour;
            public double BaseRadius;
            // per frame
            public Vec Pos;
            public Point Screen;
            public double Depth, Rpx;
            public bool Visible;
            public List<(string Text, Color Col)> Worth = new();   // refreshed about once a second
        }

        public struct Vec
        {
            public double X, Y, Z;
            public Vec(double x, double y, double z) { X = x; Y = y; Z = z; }
            public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static Vec operator *(Vec a, double s) => new(a.X * s, a.Y * s, a.Z * s);
            public double Len => Math.Sqrt(X * X + Y * Y + Z * Z);
        }

        // Three axis vectors: a rotation. Identity at a root.
        public struct Basis
        {
            public Vec X, Y, Z;
            public static Basis Identity => new() { X = new Vec(1, 0, 0), Y = new Vec(0, 1, 0), Z = new Vec(0, 0, 1) };
            public Vec Apply(Vec v) => X * v.X + Y * v.Y + Z * v.Z;
            public Basis Then(Basis inner) => new() { X = Apply(inner.X), Y = Apply(inner.Y), Z = Apply(inner.Z) };
        }

        private const double LightSecond = 299792458.0;
        private const double GMsun = 1.32712440018e20;

        private readonly List<Node> _nodes = new();
        private readonly List<Node> _roots = new();
        private string _system = "";
        private double[,] _ref = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };   // turns the system's average orbital plane flat
        private double _extent = 4;

        // camera: V = shown, T = target (eased towards each frame)
        private double _yaw = 0.6, _pitch = 55 * Math.PI / 180, _zoom = 1;
        private double _tYaw = 0.6, _tPitch = 55 * Math.PI / 180, _tZoom = 1;
        private Vec _centre, _tCentre;
        private double _panX, _panY;
        private Node? _follow;

        private DateTime _lastFrame = DateTime.UtcNow;
        private DateTime _worthStamp;
        private double _simOffsetSec;
        public double Speed { get; set; } = 1;
        public DateTime SimTimeUtc => DateTime.UtcNow.AddSeconds(_simOffsetSec);
        public double Zoom => _zoom;
        public Node? Selected { get; private set; }
        public string CurrentBodyName { get; set; } = "";
        public event Action? SelectionChanged;
        public event Action? FrameDrawn;
        public int RouteMode { get; set; }                 // 0 off, 1 next stop, 2 full route
        public int RouteFromId { get; set; } = -1;         // where the route starts when you are not at a body
        public List<int> RouteIds { get; set; } = new();   // planets still to map, in flying order

        private Point _dragStart;
        private MouseButton? _dragButton;
        private bool _dragMoved;
        private double _dragYaw, _dragPitch, _dragPanX, _dragPanY;

        // palette
        // chrome (follows the colour theme)
        private static Color OrbitCol => Theme.MapChart("#378ADD");
        private static Color OrbitSel => Theme.MapChart("#B5D4F4");
        private static Color RingCol  => Theme.MapChart("#185FA5");
        private static Color LabelCol => Theme.MapChart("#E6F1FB");
        private static Color LeadCol  => Theme.MapChart("#378ADD");
        private static Color YouCol   => Theme.MapChart("#85B7EB");
        // meaning colours (never themed)
        private static readonly Color BioCol     = C("#97C459");
        private static readonly Color FfCol      = C("#AFA9EC");
        private static readonly Color GeoCol     = C("#FAC775");
        private static readonly Color MapCol     = C("#5DCAA5");
        private static readonly Typeface Face = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private readonly Dictionary<(string, Color, double), FormattedText> _textCache = new();

        private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        public OrreryView()
        {
            Focusable = true;
            ClipToBounds = true;
            CompositionTarget.Rendering += OnFrame;
        }

        public void Stop() => CompositionTarget.Rendering -= OnFrame;

        // A body's real position in metres at time t (after SetSystem); the origin when it is not in the system.
        public Vec PositionOf(int bodyId, DateTime t)
        {
            var node = _nodes.FirstOrDefault(n => n.Id == bodyId);
            bool approx = false;
            return node == null ? new Vec(0, 0, 0) : TruePos(node, t, ref approx);
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            var now = DateTime.UtcNow;
            double dt = Math.Min(0.25, (now - _lastFrame).TotalSeconds);
            _lastFrame = now;
            _simOffsetSec += dt * (Speed - 1);
            InvalidateVisual();
        }

        public void ResetTime() => _simOffsetSec = 0;

        // Fit: frames what is actually drawn. Every orbit path (round its parent's current place) and body is projected with the camera's
        // angle, and the zoom and centre are set so that box fills the window (a margin left for labels). The old fit used a worst-case
        // sum of orbit sizes, which in nested multi-star systems left the map in the middle third of the window.
        private bool _fitPending;
        public void ResetView()
        {
            _follow = null;
            _panX = _panY = 0;
            _tPitch = 55 * Math.PI / 180;
            if (ActualWidth < 10 || ActualHeight < 10 || _nodes.Count == 0) { _tCentre = new Vec(0, 0, 0); _tZoom = 1; _fitPending = true; return; }
            _fitPending = false;
            UpdatePositions(SimTimeUtc);
            double cy = Math.Cos(_tYaw), sy = Math.Sin(_tYaw), cp = Math.Cos(_tPitch), sp = Math.Sin(_tPitch);
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            void Add(Vec p)
            {
                double x = p.X * cy - p.Y * sy, y = p.X * sy + p.Y * cy, y2 = y * cp - p.Z * sp;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y2); maxY = Math.Max(maxY, y2);
            }
            foreach (var n in _nodes)
            {
                Add(n.Pos);
                if (n.IsRoot || n.Parent == null || n.Orbit == null || n.Orbit.SemiMajorAxis <= 0) continue;
                for (int k = 0; k < 48; k++) Add(n.Parent.Pos + Ref(OrbitPoint(n.Orbit, n, k / 48.0 * 2 * Math.PI)));
            }
            double w = Math.Max(maxX - minX, 1e-6), h = Math.Max(maxY - minY, 1e-6);
            double fit = Math.Min((ActualWidth - 90) / w, (ActualHeight - 70) / h);
            _tZoom = Math.Clamp(fit / BaseScale, 0.05, 400);
            // the box's middle, turned back from screen axes into a point on the depth-0 plane, becomes the centre
            double mx = (minX + maxX) / 2, my = (minY + maxY) / 2;
            double yy = my * cp, zz = -my * sp;
            _tCentre = new Vec(mx * cy + yy * sy, -mx * sy + yy * cy, zz);
        }

        // ---------------------------------------------------------------- model

        public void SetSystem(string system, List<BodyScanDetail> bodies, Dictionary<int, BodyScanDetail> barys)
        {
            bool newSystem = !string.Equals(system, _system, StringComparison.OrdinalIgnoreCase);
            int selectedId = Selected?.Id ?? -1, followId = _follow?.Id ?? -1;
            _system = system;
            _nodes.Clear(); _roots.Clear();
            var byId = new Dictionary<int, Node>();

            Node Get(int id, string kind)
            {
                if (!byId.TryGetValue(id, out var n))
                {
                    n = new Node { Id = id, IsBary = kind == "Null", IsStar = kind == "Star" };
                    byId[id] = n; _nodes.Add(n);
                }
                return n;
            }

            foreach (var b in bodies)
            {
                var n = Get(b.BodyID, b.IsStar ? "Star" : "Planet");
                n.Detail = b; n.IsStar = b.IsStar; n.IsBary = false;
            }
            foreach (var b in bodies)
            {
                var chain = b.ParentChain;
                if (chain.Count == 0) continue;
                var self = byId[b.BodyID];
                for (int k = 0; k < chain.Count; k++)
                {
                    if (chain[k].Kind == "Ring") continue;
                    var p = Get(chain[k].Id, chain[k].Kind);
                    if (self.Parent == null && p != self) { self.Parent = p; p.Kids.Add(self); }
                    self = p;
                }
            }
            foreach (var n in _nodes) if (n.Parent == null) { n.IsRoot = true; _roots.Add(n); }

            // orbits
            foreach (var n in _nodes)
            {
                if (n.IsRoot) { n.Approximate = true; continue; }
                if (n.Detail != null && (n.Detail.SemiMajorAxis > 0 || n.Detail.OrbitalPeriod != 0)) n.Orbit = n.Detail;
                else if (n.IsBary && barys.TryGetValue(n.Id, out var bo)) n.Orbit = bo;
                else { n.Approximate = true; n.Orbit = Estimate(n); }
            }
            foreach (var n in _nodes)
            {
                var p = n.Parent;
                n.MoonLevel = p != null && !n.IsStar && ((!p.IsStar && !p.IsBary) || (p.IsBary && p.Kids.Any(k => !k.IsStar && !k.IsBary) && !p.Kids.Any(k => k.IsStar)));
                if (n.MoonLevel && p != null && p.MoonLevel) n.SubScale = 0.45;
                if (n.IsBary && n.Kids.Count > 0 && n.Kids.All(k => !k.IsStar) && p != null && !p.IsStar && !p.IsBary) n.MoonLevel = true;
                n.Label = LabelFor(n);
                n.Colour = ColourFor(n);
                n.BaseRadius = RadiusFor(n);
            }
            static bool HasStar(Node x) => x.IsStar || x.Kids.Any(HasStar);
            foreach (var n in _nodes) n.StarLevel = !n.IsRoot && !n.MoonLevel && n.Parent != null && HasStar(n);
            foreach (var r in _roots) ComputeFrames(r, Basis.Identity);
            ComputeReferencePlane();
            ComputeBoosts();
            _extent = ComputeExtent();

            Selected = byId.TryGetValue(selectedId, out var sel) && !newSystem ? sel : null;
            _follow = byId.TryGetValue(followId, out var fol) && !newSystem ? fol : null;
            if (newSystem) ResetView();
            SelectionChanged?.Invoke();
        }

        // A node with no orbit of its own in the journal (a barycentre without ScanBaryCentre, an unscanned parent): a circular orbit at the members'
        // distance from arrival when it hangs off the root, else sitting on its parent. Tilt taken from a member, phase from its id.
        private BodyScanDetail Estimate(Node n)
        {
            var est = new BodyScanDetail { BodyID = n.Id, ScanTime = DateTime.UtcNow };
            var members = n.Kids.Where(k => k.Detail != null).Select(k => k.Detail!).ToList();
            if (n.Parent != null && n.Parent.IsRoot && members.Count > 0)
            {
                double ls = members.Average(m => m.DistanceFromArrivalLS);
                if (n.Parent.Detail != null && n.Parent.Detail.IsStar) est.SemiMajorAxis = ls * LightSecond;
                else est.SemiMajorAxis = ls * LightSecond;
            }
            var tilt = members.FirstOrDefault(m => m.OrbitalPeriod != 0);
            if (tilt != null) { est.OrbitalInclination = tilt.OrbitalInclination; est.AscendingNode = tilt.AscendingNode; }
            est.MeanAnomaly = (n.Id * 137.5) % 360;
            double mass = ParentMass(n.Parent);
            if (est.SemiMajorAxis > 0) est.OrbitalPeriod = 2 * Math.PI * Math.Sqrt(Math.Pow(est.SemiMajorAxis, 3) / (GMsun * mass));
            return est;
        }

        // The journal gives each orbit relative to the orbit above it, so the rotations nest. Round a barycentre, the pair that makes it (the
        // first member and any with its period) sit in the barycentre's own axes, but whatever circles the pair from outside (a planet round two
        // stars) is given relative to the first member's orbit. An estimated orbit is a guess, so it adds no turn of its own.
        private static void ComputeFrames(Node n, Basis plane)
        {
            n.Plane = n.Frame = plane;
            if (!n.IsRoot && !n.Approximate && n.Orbit != null) n.Frame = plane.Then(Rotation(n.Orbit));

            var members = n.IsBary ? n.Kids.Where(k => !k.Approximate && k.Orbit != null && k.Orbit.SemiMajorAxis > 0).OrderBy(k => k.Id).ToList() : null;
            var first = members != null && members.Count >= 3 ? members[0].Orbit : null;
            foreach (var k in n.Kids)
            {
                bool outside = first != null && members!.Contains(k) && Math.Abs(k.Orbit!.OrbitalPeriod - first.OrbitalPeriod) > 1e-4 * Math.Abs(first.OrbitalPeriod);
                ComputeFrames(k, outside ? n.Frame.Then(Rotation(first!)) : n.Frame);
            }
        }

        // An orbit's axes inside its parent's. The journal's periapsis and ascending node turn the other way to the textbook angles (checked
        // against DistanceFromArrivalLS across the player's journals).
        private static Basis Rotation(BodyScanDetail o)
        {
            double w = -Rad(o.Periapsis), i = Rad(o.OrbitalInclination), W = -Rad(o.AscendingNode);
            double cw = Math.Cos(w), sw = Math.Sin(w), ci = Math.Cos(i), si = Math.Sin(i), cW = Math.Cos(W), sW = Math.Sin(W);
            return new Basis
            {
                X = new Vec(cW * cw - sW * sw * ci, sW * cw + cW * sw * ci, sw * si),
                Y = new Vec(-cW * sw - sW * cw * ci, -sW * sw + cW * cw * ci, cw * si),
                Z = new Vec(sW * si, -cW * si, ci),
            };
        }

        private static double ParentMass(Node? p)
        {
            if (p == null) return 1;
            if (p.Detail != null && p.Detail.IsStar && p.Detail.StellarMass > 0) return p.Detail.StellarMass;
            double m = p.Kids.Where(k => k.Detail != null && k.Detail.IsStar).Sum(k => k.Detail!.StellarMass);
            return m > 0 ? m : 1;
        }

        private string LabelFor(Node n)
        {
            if (n.IsBary) return "barycentre " + n.Id;
            string name = n.Detail?.BodyName ?? "";
            if (name.Length == 0) return (n.IsStar ? "star " : "body ") + n.Id;
            if (string.Equals(name, _system, StringComparison.OrdinalIgnoreCase)) return "A";
            if (name.StartsWith(_system + " ", StringComparison.OrdinalIgnoreCase)) return name.Substring(_system.Length + 1);
            return name;
        }

        private static Color ColourFor(Node n)
        {
            var d = n.Detail;
            if (n.IsBary) return OrbitCol;
            if (d == null) return C("#4c6a8a");
            if (d.IsStar)
            {
                string t = d.StarType ?? "";
                if (t.StartsWith("D")) return C("#E6F1FB");
                if (t == "N") return C("#B5D4F4");
                if (t == "H" || t == "SupermassiveBlackHole") return C("#2a2a38");
                if (t.StartsWith("W")) return C("#9bb0ff");
                if (t.StartsWith("C") || t == "MS" || t == "S") return C("#ff8a50");
                if (t == "TTS" || t == "AeBe") return C("#ffcc88");
                return (t.Length > 0 ? t[0] : 'G') switch
                {
                    'O' => C("#9bb0ff"), 'B' => C("#aabfff"), 'A' => C("#cad7ff"), 'F' => C("#f8f7ff"), 'G' => C("#fff1d0"),
                    'K' => C("#ffc98a"), 'M' => C("#ff9f5c"), 'L' => C("#ff7a5c"), 'T' => C("#d0607a"), 'Y' => C("#9a4f78"),
                    _ => C("#fff1d0"),
                };
            }
            string pc = (d.PlanetClass ?? "").ToLowerInvariant();
            if (pc.Contains("earthlike")) return C("#4f9fd8");
            if (pc.Contains("water world")) return C("#4a7ec8");
            if (pc.Contains("ammonia world")) return C("#a87a4c");
            if (pc.Contains("water giant")) return C("#6aa0d8");
            if (pc.Contains("gas giant")) return C("#d9a66c");
            if (pc.Contains("rocky ice")) return C("#b8c4c8");
            if (pc.Contains("icy")) return C("#d6e8f4");
            if (pc.Contains("high metal")) return C("#c0905e");
            if (pc.Contains("metal rich")) return C("#8a8078");
            if (pc.Contains("rocky")) return C("#a89a88");
            return C("#b0b8c0");
        }

        private static double RadiusFor(Node n)
        {
            var d = n.Detail;
            if (n.IsBary) return 0;
            if (d == null) return 3;
            if (d.IsStar)
            {
                if (d.StarType == "N" || (d.StarType ?? "").StartsWith("D")) return 4;
                double sol = d.Radius > 0 ? d.Radius / 6.957e8 : 1;
                return Math.Clamp(9 + 3 * Math.Log10(sol), 5, 15);
            }
            double r = d.Radius > 0 ? d.Radius : 2e6;
            return Math.Clamp(1.5 + 1.7 * Math.Log10(r / 1e5), 2, 9);
        }

        // ---------------------------------------------------------------- orbit maths

        private static double Rad(double deg) => deg * Math.PI / 180;

        // Distance spread. The curve is log10(1 + x / knee), x in light-seconds: linear inside the knee, log beyond it. With a 1 Ls knee
        // (level 0) every planet from ~100 to ~3000 Ls lands in a narrow band of rings near the edge; a wider knee spreads those rings across
        // the disc, and also keeps each star's planet family small next to the (still log) gaps between far stars.
        public static readonly double[] SpreadLevels = { 1, 10, 40, 150 };
        private double _knee = 1;
        public int SpreadLevel
        {
            get => Math.Max(0, Array.IndexOf(SpreadLevels, _knee));
            set { _knee = SpreadLevels[Math.Clamp(value, 0, SpreadLevels.Length - 1)]; ComputeBoosts(); _extent = ComputeExtent(); ResetView(); }
        }

        // Star families: on the log curve a far companion star sits barely outside its own planets, so families overlap (Scheau Phoe: D's
        // planets over the BC barycentre). Each star-level orbit is pushed out until, even at its periapsis, its whole family (planets,
        // moons, inner stars, all as drawn) clears the barycentre with a margin; its partner on the far side gets the same, so the two
        // families sit apart. Worked bottom-up, so inner pairs are settled before the pairs that hold them. Planet spacing is untouched.
        private void ComputeBoosts()
        {
            foreach (var n in _nodes) n.Boost = 1;
            foreach (var r in _roots) FamilyRadius(r);
        }

        private double FamilyRadius(Node n)
        {
            double R = 0;
            foreach (var k in n.Kids)
            {
                double rk = FamilyRadius(k);
                if (k.Orbit == null || k.Orbit.SemiMajorAxis <= 0) { R = Math.Max(R, rk); continue; }
                double a = k.Orbit.SemiMajorAxis, e = Math.Clamp(k.Orbit.Eccentricity, 0, 0.99);
                if (k.StarLevel && rk > 0)
                {
                    double peri = Shown(a * (1 - e), k);
                    double need = rk * 1.12 + 0.35 * Unit;
                    if (peri > 0 && peri < need) k.Boost = need / peri;
                }
                R = Math.Max(R, Shown(a * (1 + e), k) + rk);
            }
            return R;
        }

        // ---------------------------------------------------------------- distance from you, worth a visit

        // Real position in metres (no compression), summed up the orbit chain, at time t. approx turns true if any orbit on the way was estimated.
        private Vec TruePos(Node n, DateTime t, ref bool approx)
        {
            if (n.Approximate && !n.IsRoot) approx = true;
            if (n.IsRoot || n.Parent == null || n.Orbit == null || n.Orbit.SemiMajorAxis <= 0) return n.Parent == null ? new Vec(0, 0, 0) : TruePos(n.Parent, t, ref approx);
            return TruePos(n.Parent, t, ref approx) + OrbitPoint(n.Orbit, n, EccentricAnomaly(n.Orbit, t), true);
        }

        public Node? YouNode => CurrentBodyName.Length == 0 ? null
            : _nodes.FirstOrDefault(n => n.Detail != null && string.Equals(n.Detail.BodyName, CurrentBodyName, StringComparison.OrdinalIgnoreCase));

        // Straight-line distance in light-seconds from the body you are at to n, at live time (not the sped-up map time). Null when you are
        // not at a body of this system or n is that body.
        public double? DistanceFromYouLs(Node n, out bool approx)
        {
            approx = false;
            var you = YouNode;
            if (you == null || you == n) return null;
            var t = DateTime.UtcNow;
            return (TruePos(n, t, ref approx) - TruePos(you, t, ref approx)).Len / LightSecond;
        }

        // What is still to do on a body: species left to analyse, geo sites left, first footfall open, first map open on a valuable world.
        public Func<string, int>? BioDone, GeoFound;
        public List<(string Text, Color Col)> WorthReasons(Node n)
        {
            var list = new List<(string, Color)>();
            var d = n.Detail;
            if (d == null || d.IsStar) return list;
            int bioLeft = d.BioSignalCount - (BioDone?.Invoke(d.BodyName) ?? 0);
            if (bioLeft > 0) list.Add(($"{bioLeft} species left to analyse", BioCol));
            int geoLeft = d.GeoSignalCount - (GeoFound?.Invoke(d.BodyName) ?? 0);
            if (geoLeft > 0) list.Add(($"{geoLeft} geo site type{(geoLeft == 1 ? "" : "s")} not yet found", GeoCol));
            if (d.Landable && d.WasFootfalled == false && !DiscoveryIndex.IsMyFootfall(d.BodyName)) list.Add(("first footfall open", FfCol));
            bool valuable = d.PlanetClass is "Earthlike body" or "Water world" or "Ammonia world" ||
                            string.Equals(d.TerraformState, "Terraformable", StringComparison.OrdinalIgnoreCase);
            if (valuable && d.WasMapped == false && !d.IsMapped) list.Add(("first to map it (high value)", MapCol));
            return list;
        }

        // Shown size for x light-seconds out from the parent, and how that compares with level 0 at a typical planet distance (for moons).
        private double Curve(double x) => Math.Log10(1 + x / _knee);
        private double Unit => Curve(1000) / Math.Log10(1001);

        // Shown distance for a true distance r (metres). Planets and stars: the spread curve. Moons: their own, much smaller, log scale,
        // scaled with the planet unit so moon systems keep their size against the planet orbits.
        private double Shown(double r, Node n)
        {
            if (r <= 0) return 0;
            if (n.MoonLevel) return n.SubScale * (0.012 + 0.022 * Math.Max(0, Math.Log10(r) - 6.3)) * Unit;
            return (0.2 * Unit + Curve(r / LightSecond)) * n.Boost;
        }

        // Position on the orbit at eccentric anomaly E, relative to the parent, already compressed.
        private Vec OrbitPoint(BodyScanDetail o, Node n, double E, bool trueScale = false)
        {
            double a = o.SemiMajorAxis, e = Math.Clamp(o.Eccentricity, 0, 0.99);
            if (a <= 0) return new Vec(0, 0, 0);
            double x = a * (Math.Cos(E) - e), y = a * Math.Sqrt(1 - e * e) * Math.Sin(E);
            double r = Math.Sqrt(x * x + y * y);
            double s = trueScale ? 1 : Shown(r, n) / r;
            x *= s; y *= s;
            var own = Rotation(o);
            var local = own.X * x + own.Y * y;
            return n.Plane.Apply(local);
        }

        private static double EccentricAnomaly(BodyScanDetail o, DateTime t)
        {
            double P = Math.Abs(o.OrbitalPeriod);
            double M = Rad(o.MeanAnomaly);
            if (P > 0) M += 2 * Math.PI * ((t - o.ScanTime).TotalSeconds / P);
            if (o.OrbitalPeriod < 0) M = Rad(o.MeanAnomaly) - (M - Rad(o.MeanAnomaly));
            M %= 2 * Math.PI;
            double e = Math.Clamp(o.Eccentricity, 0, 0.99), E = e > 0.8 ? Math.PI : M;
            for (int k = 0; k < 12; k++) E -= (E - e * Math.Sin(E) - M) / (1 - e * Math.Cos(E));
            return E;
        }

        // Rotation that lays the system's average orbital plane flat (the game measures inclination against its own frame, so whole systems
        // often come out near 90° and would open edge-on).
        private void ComputeReferencePlane()
        {
            double nx = 0, ny = 0, nz = 0;
            Vec? first = null;
            foreach (var n in _nodes)
            {
                if (n.MoonLevel || n.Approximate || n.Orbit == null || n.Orbit.SemiMajorAxis <= 0) continue;
                var v = n.Frame.Z;                 // the orbit plane's normal
                first ??= v;
                if (v.X * first.Value.X + v.Y * first.Value.Y + v.Z * first.Value.Z < 0) v = v * -1;
                nx += v.X; ny += v.Y; nz += v.Z;
            }
            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len < 1e-9) { _ref = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } }; return; }
            nx /= len; ny /= len; nz /= len;
            // Rodrigues: rotate n onto z
            double kx = ny, ky = -nx, s = Math.Sqrt(kx * kx + ky * ky), c = nz;
            if (s < 1e-9) { _ref = c > 0 ? new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } } : new double[,] { { 1, 0, 0 }, { 0, -1, 0 }, { 0, 0, -1 } }; return; }
            kx /= s; ky /= s;
            double v1 = 1 - c;
            _ref = new double[,]
            {
                { c + kx * kx * v1, kx * ky * v1,      ky * s },
                { ky * kx * v1,     c + ky * ky * v1, -kx * s },
                { -ky * s,          kx * s,            c },
            };
        }

        private Vec Ref(Vec v) => new(
            _ref[0, 0] * v.X + _ref[0, 1] * v.Y + _ref[0, 2] * v.Z,
            _ref[1, 0] * v.X + _ref[1, 1] * v.Y + _ref[1, 2] * v.Z,
            _ref[2, 0] * v.X + _ref[2, 1] * v.Y + _ref[2, 2] * v.Z);

        private double ComputeExtent()
        {
            double max = 1;
            foreach (var n in _nodes)
            {
                double sum = 0;
                for (var m = n; m != null && !m.IsRoot; m = m.Parent)
                    if (m.Orbit != null && m.Orbit.SemiMajorAxis > 0) sum += Shown(m.Orbit.SemiMajorAxis * (1 + Math.Clamp(m.Orbit.Eccentricity, 0, 0.99)), m);
                max = Math.Max(max, sum);
            }
            return max;
        }

        private void UpdatePositions(DateTime t)
        {
            foreach (var r in _roots) Place(r, new Vec(0, 0, 0), t);
        }

        private void Place(Node n, Vec parentPos, DateTime t)
        {
            n.Pos = parentPos;
            if (!n.IsRoot && n.Orbit != null && n.Orbit.SemiMajorAxis > 0)
                n.Pos = parentPos + Ref(OrbitPoint(n.Orbit, n, EccentricAnomaly(n.Orbit, t)));
            foreach (var k in n.Kids) Place(k, n.Pos, t);
        }

        // ---------------------------------------------------------------- camera

        private double BaseScale => 0.45 * Math.Min(ActualWidth, ActualHeight) / Math.Max(1, _extent);

        private Point Project(Vec p, out double depth)
        {
            var q = p - _centre;
            double cy = Math.Cos(_yaw), sy = Math.Sin(_yaw);
            double x = q.X * cy - q.Y * sy, y = q.X * sy + q.Y * cy;
            double cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);
            double y2 = y * cp - q.Z * sp;
            depth = y * sp + q.Z * cp;
            double s = BaseScale * _zoom;
            return new Point(ActualWidth / 2 + x * s + _panX, ActualHeight / 2 + y2 * s + _panY);
        }

        // ---------------------------------------------------------------- drawing

        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
            if (_nodes.Count == 0) { FrameDrawn?.Invoke(); return; }
            if (_fitPending && W >= 10 && H >= 10) ResetView();

            // ease the camera
            const double ease = 0.15;
            _yaw += (_tYaw - _yaw) * ease; _pitch += (_tPitch - _pitch) * ease; _zoom += (_tZoom - _zoom) * ease;
            var t = SimTimeUtc;
            UpdatePositions(t);
            if (_follow != null) { _tCentre = _follow.Pos; _panX *= 1 - ease; _panY *= 1 - ease; }
            _centre = _centre + (_tCentre - _centre) * ease;

            double scale = BaseScale * _zoom;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // distance rings on the reference plane, around the root
            var ringPen = MakePen(RingCol, 1, 0.45);
            // (left out once star families are pushed apart: the rings would no longer match where those stars are drawn)
            bool pushed = _nodes.Any(n => n.Boost > 1.05);
            foreach (double ls in pushed ? Array.Empty<double>() : new[] { 10.0, 100.0, 1000.0, 10000.0, 100000.0 })
            {
                double r = 0.2 * Unit + Curve(ls);
                if (r > _extent * 1.6) break;
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    for (int k = 0; k <= 96; k++)
                    {
                        double a = k / 96.0 * 2 * Math.PI;
                        var p = Project(new Vec(Math.Cos(a) * r, Math.Sin(a) * r, 0), out _);
                        if (k == 0) ctx.BeginFigure(p, false, false); else ctx.LineTo(p, true, false);
                    }
                }
                g.Freeze();
                dc.DrawGeometry(null, ringPen, g);
                var lp = Project(new Vec(r * 0.72, r * 0.70, 0), out _);
                dc.DrawText(Text(ls >= 1000 ? $"{ls / 1000:0}k Ls" : $"{ls:0} Ls", RingCol, 11, dpi, 0.9), lp);
            }

            // orbits
            foreach (var n in _nodes)
            {
                if (n.IsRoot || n.Orbit == null || n.Orbit.SemiMajorAxis <= 0 || n.Parent == null) continue;
                double shownR = Shown(n.Orbit.SemiMajorAxis, n) * scale;
                if (shownR < 3) continue;
                bool sel = n == Selected || (Selected != null && n.Parent == Selected && n.MoonLevel);
                Color col = sel ? OrbitSel : (n.Detail?.IsStar == true ? C("#ED93B1") : OrbitCol);
                double alpha = sel ? 0.95 : n.MoonLevel ? 0.45 : 0.6;
                var pen = MakePen(col, sel ? 1.5 : 1, alpha, n.Approximate);
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    int N = n.MoonLevel ? 72 : 160;
                    for (int k = 0; k <= N; k++)
                    {
                        var p = Project(n.Parent.Pos + Ref(OrbitPoint(n.Orbit, n, k / (double)N * 2 * Math.PI)), out _);
                        if (k == 0) ctx.BeginFigure(p, false, false); else ctx.LineTo(p, true, false);
                    }
                }
                g.Freeze();
                dc.DrawGeometry(null, pen, g);
            }

            // bodies, far to near
            if ((DateTime.UtcNow - _worthStamp).TotalSeconds >= 1)
            {
                _worthStamp = DateTime.UtcNow;
                foreach (var n in _nodes) n.Worth = WorthReasons(n);
            }
            foreach (var n in _nodes)
            {
                n.Screen = Project(n.Pos, out n.Depth);
                double grow = Math.Min(2.5, Math.Sqrt(Math.Max(1, _zoom)));
                n.Rpx = n.BaseRadius * (n.Detail?.IsStar == true ? Math.Min(1.6, grow) : grow);
                // a moon is drawn once it clears its parent's disc
                n.Visible = !n.MoonLevel || n.Parent == null || (n.Screen - n.Parent.Screen).Length > (n.Parent.BaseRadius + 1.5);
            }
            foreach (var n in _nodes.OrderBy(n => n.Depth))
            {
                if (!n.Visible) continue;
                var p = n.Screen;
                if (n.IsBary)
                {
                    var bp = MakePen(OrbitCol, 1, 0.7);
                    dc.DrawLine(bp, new Point(p.X - 3, p.Y), new Point(p.X + 3, p.Y));
                    dc.DrawLine(bp, new Point(p.X, p.Y - 3), new Point(p.X, p.Y + 3));
                    if (n == Selected) dc.DrawEllipse(null, MakePen(LabelCol, 1, 0.9), p, 8, 8);
                    continue;
                }
                var fill = new SolidColorBrush(n.Colour); fill.Freeze();
                if (n.Detail == null)
                    dc.DrawEllipse(null, MakePen(n.Colour, 1, 0.8), p, n.Rpx, n.Rpx);
                else
                    dc.DrawEllipse(fill, null, p, n.Rpx, n.Rpx);
                if (n.Detail != null && !n.Detail.IsStar && n.Detail.Rings.Count > 0)
                    dc.DrawEllipse(null, MakePen(n.Colour, 1, 0.6), p, n.Rpx * 2, n.Rpx * 0.6);
                if (n == Selected) dc.DrawEllipse(null, MakePen(LabelCol, 1, 0.95), p, n.Rpx + 5, n.Rpx + 5);
                // worth a visit: a slow-breathing halo in the colour of the top reason (bio, geo, footfall, first map)
                if (n.Worth.Count > 0)
                {
                    double breathe = 0.5 + 0.5 * Math.Sin(DateTime.UtcNow.TimeOfDay.TotalSeconds * 1.6 + n.Id);
                    var halo = new RadialGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0, 0, 0, 0));
                    var hc = n.Worth[0].Col;
                    halo.GradientStops.Clear();
                    double hr = n.Rpx + 10, inner = n.Rpx / hr;   // the glow starts at the body's edge, never over its disc
                    halo.GradientStops.Add(new GradientStop(Color.FromArgb(0, hc.R, hc.G, hc.B), inner));
                    halo.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(70 + 60 * breathe), hc.R, hc.G, hc.B), inner + (1 - inner) * 0.25));
                    halo.GradientStops.Add(new GradientStop(Color.FromArgb(0, hc.R, hc.G, hc.B), 1));
                    halo.Freeze();
                    dc.DrawEllipse(halo, null, p, hr, hr);
                }

                if (n.Detail != null && CurrentBodyName.Length > 0 && string.Equals(n.Detail.BodyName, CurrentBodyName, StringComparison.OrdinalIgnoreCase))
                {
                    double pulse = 0.5 + 0.5 * Math.Sin(DateTime.UtcNow.TimeOfDay.TotalSeconds * 3);
                    dc.DrawEllipse(null, MakePen(YouCol, 1.2, 0.4 + 0.5 * pulse), p, n.Rpx + 9 + 2 * pulse, n.Rpx + 9 + 2 * pulse);
                    dc.DrawText(Text("YOU", YouCol, 10, dpi), new Point(p.X - n.Rpx - 32, p.Y - 6));
                }

                // label: stars and planets always; moons once they are spread out enough to read
                bool label = !n.MoonLevel || n == Selected || (n.Parent != null && (n.Screen - n.Parent.Screen).Length > 26);
                if (!label) continue;
                DrawLabel(dc, n, dpi);
            }

            DrawRoute(dc, dpi);

            FrameDrawn?.Invoke();
        }

        // The suggested route, over the bodies: a moving dashed leg to the next stop; in full mode the later legs and step numbers too.
        private void DrawRoute(DrawingContext dc, double dpi)
        {
            if (RouteMode == 0 || RouteIds.Count == 0) return;
            var stops = RouteIds.Select(id => _nodes.FirstOrDefault(n => n.Id == id)).Where(n => n != null).Select(n => n!).ToList();
            if (stops.Count == 0) return;
            var from = YouNode ?? _nodes.FirstOrDefault(n => n.Id == RouteFromId);
            var next = stops[0];
            var col = MapCol;

            // one leg, trimmed clear of both bodies, with an arrow head
            void Leg(Node a, Node b, bool live)
            {
                var v = b.Screen - a.Screen;
                double len = v.Length;
                if (len < a.Rpx + b.Rpx + 20) return;
                v.Normalize();
                var p1 = a.Screen + v * (a.Rpx + 9);
                var p2 = b.Screen - v * (b.Rpx + 7);
                var brush = new SolidColorBrush(Color.FromArgb((byte)(live ? 255 : 120), col.R, col.G, col.B)); brush.Freeze();
                var pen = new Pen(brush, live ? 2 : 1);
                if (live) pen.DashStyle = new DashStyle(new double[] { 3, 2 }, -(DateTime.UtcNow.TimeOfDay.TotalSeconds * 8 % 5));
                dc.DrawLine(pen, p1, p2);
                var side = new System.Windows.Vector(-v.Y, v.X) * 4;
                var head = new StreamGeometry();
                using (var ctx = head.Open())
                {
                    ctx.BeginFigure(p2, true, true);
                    ctx.LineTo(p2 - v * 8 + side, false, false);
                    ctx.LineTo(p2 - v * 8 - side, false, false);
                }
                head.Freeze();
                dc.DrawGeometry(brush, null, head);
            }

            if (from != null && from != next) Leg(from, next, true);
            dc.DrawEllipse(null, MakePen(col, 1.5, 1), next.Screen, next.Rpx + 6, next.Rpx + 6);

            if (RouteMode == 1)
            {
                bool approx = false;
                string dist = "";
                if (from != null && from != next)
                {
                    var t = DateTime.UtcNow;
                    double ls = (TruePos(next, t, ref approx) - TruePos(from, t, ref approx)).Len / LightSecond;
                    dist = ls >= 1 ? $" · {ls:N0} Ls" : $" · {ls * 299792.458:N0} km";
                }
                var text = Text("NEXT" + dist, col, 11, dpi);
                dc.DrawText(text, new Point(next.Screen.X - text.Width / 2, next.Screen.Y + next.Rpx + 9));
                return;
            }

            for (int i = 1; i < stops.Count; i++) Leg(stops[i - 1], stops[i], false);
            for (int i = stops.Count - 1; i >= 0; i--)
            {
                var at = new Point(stops[i].Screen.X - stops[i].Rpx - 7, stops[i].Screen.Y + stops[i].Rpx + 7);
                var fill = new SolidColorBrush(i == 0 ? col : C("#05080F")); fill.Freeze();
                dc.DrawEllipse(fill, MakePen(col, 1, 1), at, 8, 8);
                var number = Text((i + 1).ToString(CultureInfo.InvariantCulture), i == 0 ? C("#05181b") : col, 11, dpi);
                dc.DrawText(number, new Point(at.X - number.Width / 2, at.Y - number.Height / 2));
            }
        }

        private void DrawLabel(DrawingContext dc, Node n, double dpi)
        {
            var p = n.Screen;
            double lx = p.X + n.Rpx + 6, ly = p.Y - n.Rpx - 6;
            var d = n.Detail;
            int moonCount = n.Kids.Count(k => !k.IsStar && !k.IsBary) + n.Kids.Where(k => k.IsBary).Sum(b => b.Kids.Count);
            string name = n.Label + (moonCount > 0 && !(d?.IsStar ?? false) && !n.IsBary ? $" +{moonCount}" : "");
            if (d != null && d.IsStar) name += "  " + d.StarType;
            var nameText = Text(name, LabelCol, 11, dpi);
            double x = lx + 2, w = nameText.WidthIncludingTrailingWhitespace + 4;
            var parts = new List<FormattedText> { nameText };
            if (d != null && !d.IsStar && d.BioSignalCount > 0)
            {
                int done = Math.Min(d.BioSignalCount, BioDone?.Invoke(d.BodyName) ?? 0);
                parts.Add(done >= d.BioSignalCount ? Text("◆✓", BioCol, 11, dpi, 0.45)
                        : Text("◆" + (done > 0 ? $"{done}/{d.BioSignalCount}" : $"{d.BioSignalCount}"), BioCol, 11, dpi));
            }
            if (d != null && !d.IsStar && d.GeoSignalCount > (GeoFound?.Invoke(d.BodyName) ?? 0)) parts.Add(Text("▲" + d.GeoSignalCount, GeoCol, 11, dpi));
            if (d != null && !d.IsStar && d.Landable && d.WasFootfalled == false && !DiscoveryIndex.IsMyFootfall(d.BodyName)) parts.Add(Text("FF", FfCol, 11, dpi));
            double total = parts.Sum(t => t.WidthIncludingTrailingWhitespace) + 6 * (parts.Count - 1) + 4;
            var lead = MakePen(LeadCol, 1, 0.6);
            dc.DrawLine(lead, new Point(p.X + n.Rpx * 0.7, p.Y - n.Rpx * 0.7), new Point(lx, ly + 2));
            dc.DrawLine(lead, new Point(lx, ly + 2), new Point(lx + total, ly + 2));
            foreach (var part in parts)
            {
                dc.DrawText(part, new Point(x, ly - part.Height + 1));
                x += part.WidthIncludingTrailingWhitespace + 6;
            }
        }

        private FormattedText Text(string s, Color c, double size, double dpi, double alpha = 1)
        {
            var key = (s, Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B), size);
            if (_textCache.TryGetValue(key, out var ft)) return ft;
            if (_textCache.Count > 600) _textCache.Clear();
            var brush = new SolidColorBrush(key.Item2); brush.Freeze();
            ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush, dpi);
            _textCache[key] = ft;
            return ft;
        }

        private readonly Dictionary<(Color, double, double, bool), Pen> _penCache = new();
        private Pen MakePen(Color c, double thick, double alpha, bool dashed = false)
        {
            var key = (c, thick, Math.Round(alpha, 2), dashed);
            if (_penCache.TryGetValue(key, out var pen)) return pen;
            if (_penCache.Count > 200) _penCache.Clear();
            var b = new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(alpha, 0, 1) * 255), c.R, c.G, c.B)); b.Freeze();
            pen = new Pen(b, thick);
            if (dashed) pen.DashStyle = new DashStyle(new double[] { 3, 3 }, 0);
            pen.Freeze();
            _penCache[key] = pen;
            return pen;
        }

        // ---------------------------------------------------------------- input

        private Node? HitTest(Point pt)
        {
            Node? best = null; double bd = 14;
            foreach (var n in _nodes)
            {
                if (!n.Visible) continue;
                double d = (n.Screen - pt).Length - n.Rpx;
                if (d < bd) { bd = d; best = n; }
            }
            return best;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            var pt = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
            {
                var hit = HitTest(pt);
                if (hit != null)
                {
                    Selected = hit; SelectionChanged?.Invoke();
                    _follow = hit;
                    double moonExtent = hit.Kids.Select(k => k.Orbit != null ? Shown(k.Orbit.SemiMajorAxis * (1 + k.Orbit.Eccentricity), k) + k.Kids.Select(g => g.Orbit != null ? Shown(g.Orbit.SemiMajorAxis, g) : 0).DefaultIfEmpty(0).Max() : 0).DefaultIfEmpty(0).Max();
                    if (moonExtent <= 0) moonExtent = 0.05;
                    _tZoom = Math.Clamp(0.35 * Math.Min(ActualWidth, ActualHeight) / (moonExtent * BaseScale), 2, 400);
                }
                else ResetView();
                _dragButton = null;
                return;
            }
            _dragStart = pt; _dragButton = e.ChangedButton; _dragMoved = false;
            _dragYaw = _tYaw; _dragPitch = _tPitch; _dragPanX = _panX; _dragPanY = _panY;
            CaptureMouse();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragButton == null) return;
            var pt = e.GetPosition(this);
            double dx = pt.X - _dragStart.X, dy = pt.Y - _dragStart.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 3) _dragMoved = true;
            if (!_dragMoved) return;
            if (_dragButton == MouseButton.Right || _dragButton == MouseButton.Middle)
            {
                if (_follow != null) { _tCentre = _follow.Pos; _follow = null; }
                _panX = _dragPanX + dx; _panY = _dragPanY + dy;
            }
            else if (_dragButton == MouseButton.Left)
            {
                _tYaw = _dragYaw - dx * 0.008;
                _tPitch = Math.Clamp(_dragPitch - dy * 0.008, 0, 89 * Math.PI / 180);
                _yaw = _tYaw; _pitch = _tPitch;
            }
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragButton == MouseButton.Left && !_dragMoved && e.ChangedButton == MouseButton.Left)
            {
                Selected = HitTest(e.GetPosition(this));
                SelectionChanged?.Invoke();
            }
            if (_dragButton == e.ChangedButton) { _dragButton = null; ReleaseMouseCapture(); }
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            double f = e.Delta > 0 ? 1.2 : 1 / 1.2;
            double nz = Math.Clamp(_tZoom * f, 0.1, 400);
            if (_follow == null)
            {
                var pt = e.GetPosition(this);
                double mx = pt.X - ActualWidth / 2, my = pt.Y - ActualHeight / 2;
                _panX = mx - (mx - _panX) * nz / _tZoom;
                _panY = my - (my - _panY) * nz / _tZoom;
                _zoom = nz;   // pan and zoom change together, so no easing here (it would drift off the cursor)
            }
            _tZoom = nz;
            e.Handled = true;
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) { base.OnMouseRightButtonUp(e); e.Handled = true; }
    }
}
