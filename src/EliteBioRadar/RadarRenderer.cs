using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace EliteBioRadar
{
    public class RadarRenderer
    {
        private static Color ColGridLine  => Theme.Map(Color.FromArgb(0x28, 0x00, 0xb8, 0xb8));
        private static Color ColGridRing  => Theme.Map(Color.FromArgb(0x55, 0x00, 0xe5, 0xff));
        private static Color ColNorthLine => Theme.Map(Color.FromArgb(0xaa, 0x66, 0xff, 0xff));
        private static readonly Color ColHeading   = Color.FromRgb(0x00, 0xff, 0xcc);
        private static readonly Color ColShip      = Color.FromRgb(0x00, 0xff, 0xcc);
        private static readonly Color ColScan1     = Color.FromRgb(0x00, 0xa3, 0xff);
        private static readonly Color ColScan2     = Color.FromRgb(0x00, 0xff, 0x44);
        private static readonly Color ColScanFull  = Color.FromRgb(0xff, 0xaa, 0x00);
        private static readonly Color ColGeo       = Color.FromRgb(0xff, 0xaa, 0x00); // matches GEO SURVEY sidebar text
        private static readonly Color ColDeparture = Color.FromRgb(0xff, 0x33, 0x33);
        private static readonly Color ColDepartureDone = Color.FromArgb(0x28, 0x55, 0x88, 0xaa); // matches completed-scan grey
        private static readonly Color ColSrvAnchor = Color.FromRgb(0xcc, 0x66, 0xff);

        // Pulse animation — one full expansion inner→outer every PulseCycleSecs (2.5 s)
        private readonly Stopwatch _pulse = Stopwatch.StartNew();
        private const double PulseCycleSecs = 2.5;

        private readonly Canvas _canvas;

        public RadarRenderer(Canvas canvas) => _canvas = canvas;

        // ---------------------------------------------------------------
        public void Draw(EliteStatus status, List<ScannedOrganism> organisms,
                         double scaleMetres, string? activeGenus = null, bool radarAnimation = true,
                         List<ScannedGeoSite>? geoSites = null,
                         AnchorPoint? shipAnchor = null, AnchorPoint? srvAnchor = null,
                         bool shipDepartureCrossed = false, double shipDepartureThresholdMetres = 1975,
                         bool inNomad = false)
        {
            _canvas.Children.Clear();

            double w = _canvas.ActualWidth;
            double h = _canvas.ActualHeight;
            if (w < 10 || h < 10) return;

            double cx = w / 2.0;
            double cy = h / 2.0;
            double r  = Math.Min(cx, cy) - 20;

            // Background disc
            DrawDisc(cx, cy, r, Theme.Map(Color.FromRgb(0x05, 0x10, 0x10)), Colors.Transparent);

            // Pulse phase — 0.0 to 1.0 sweeping inner→outer over PulseCycleSecs
            double pulsePhase = _pulse.Elapsed.TotalSeconds % PulseCycleSecs / PulseCycleSecs;
            double discR = radarAnimation ? pulsePhase * r : 0;

            // Expanding disc — only drawn when animation is enabled
            if (radarAnimation && discR > 1)
            {
                int steps = 32;
                for (int s = steps; s >= 1; s--)
                {
                    double stepR    = discR * s / steps;
                    double radial   = (double)s / steps;
                    double gradient = 0.3 + 0.7 * radial;
                    double edgeFade = Math.Max(0, 1.0 - Math.Max(0, (discR / r - 0.92) / 0.08));
                    byte   alpha    = (byte)(2.5 * gradient * edgeFade);
                    if (alpha < 2) continue;
                    DrawDisc(cx, cy, stepR,
                        Color.FromArgb(alpha, 0x00, 0xe5, 0xff),
                        Colors.Transparent);
                }
            }

            // Rotating sweep — a dim leading line with a short fading trail behind it. Only with
            // the radar animation on, drawn under the grid/contacts so it never hides anything.
            if (radarAnimation) DrawSweep(cx, cy, r);

            // Range rings — peak brightness when wave front is AT the ring, fade after
            for (int i = 1; i <= 4; i++)
            {
                double ringR       = r * i / 4.0;
                double distToFront = discR - ringR;

                double waveIntensity;
                if (distToFront < 0)
                    waveIntensity = Math.Max(0, 1.0 + distToFront / (r * 0.08));
                else
                    waveIntensity = Math.Max(0, 1.0 - distToFront / (r * 0.20));

                double edgeFade   = Math.Max(0, 1.0 - Math.Max(0, (discR / r - 0.92) / 0.08));
                waveIntensity    *= edgeFade;

                byte alpha   = (byte)Math.Min(0xff, 0x55 + waveIntensity * 0x22);
                double thick = 1.0 + waveIntensity * 0.4;
                DrawCircle(cx, cy, ringR, thick,
                    Color.FromArgb(alpha, 0x00, 0xe5, 0xff));

                double labelMetres = scaleMetres * i / 4.0;
                string labelStr = labelMetres >= 1000
                    ? $"{labelMetres / 1000:F1}km" : $"{labelMetres:F0}m";
                // On the lower-right diagonal just outside each ring (was on the horizontal axis,
                // where the innermost label collided with the ship/heading text at the centre).
                DrawText(cx + ringR * 0.707 + 3, cy + ringR * 0.707 - 6, labelStr, 9,
                    Theme.Map(Color.FromArgb(0x88, 0x00, 0xe5, 0xff)));
            }

                        // Crosshairs and diagonals
            DrawLine(cx, cy - r, cx, cy + r, 1, ColGridLine);
            DrawLine(cx - r, cy, cx + r, cy, 1, ColGridLine);
            DrawLine(cx - r * 0.707, cy - r * 0.707, cx + r * 0.707, cy + r * 0.707, 0.5, ColGridLine);
            DrawLine(cx + r * 0.707, cy - r * 0.707, cx - r * 0.707, cy + r * 0.707, 0.5, ColGridLine);

            // Disc border
            DrawCircle(cx, cy, r, 1.5, ColGridRing);

            DrawBezelTicks(cx, cy, r);

            // North indicator
            DrawText(cx - 5, cy - r - 18, "N", 11, ColNorthLine, bold: true);
            DrawLine(cx, cy - r - 1, cx, cy - r + 8, 1.5, ColNorthLine);

            double pixelsPerMetre = r / scaleMetres;

            // Organisms
            if (status.HasPosition)
            {
                lock (organisms)
                {
                    foreach (var org in organisms)
                        DrawOrganism(org, status, cx, cy, r, pixelsPerMetre, activeGenus);
                }
            }

            // Geological sites — amber X on-screen, dim grey dot clamped to the
            // radar edge when off-screen (same pattern as organism off-screen dots)
            if (status.HasPosition && geoSites != null)
            {
                lock (geoSites)
                {
                    foreach (var site in geoSites)
                        DrawGeoSite(site, status, cx, cy, r, pixelsPerMetre);
                }
            }

            // Ship Departure Range ring + vehicle anchor dots — only relevant while away
            // from the ship (SRV / on foot / fighter)
            bool awayFromShip = status.InSRV || status.OnFoot || status.InFighter;
            if (awayFromShip && status.HasPosition)
            {
                if (shipAnchor != null)
                {
                    if (status.OnFoot || (status.InSRV && !inNomad))   // the Nomad flies far from the ship, so no ring there; the ship can leave while the commander walks or drives away
                        DrawShipDepartureRing(shipAnchor, status, cx, cy, r, pixelsPerMetre,
                            shipDepartureCrossed, shipDepartureThresholdMetres);
                    if (!shipDepartureCrossed && !(status.InSRV && inNomad))   // the Nomad lands and takes off on its own, so the dot would not mark the ship
                        DrawAnchorDot(shipAnchor, status, cx, cy, r, pixelsPerMetre, ColShip, "SHIP");
                }
                if (srvAnchor != null)
                    DrawAnchorDot(srvAnchor, status, cx, cy, r, pixelsPerMetre, ColSrvAnchor, "SRV");
            }

            // Heading arrow — 1/10 of radius (1/3 of previous 0.3)
            DrawHeadingArrow(cx, cy, r, status.Heading);

            // Ship marker — dot only, no label
            DrawShipMarker(cx, cy);
        }

        // ---------------------------------------------------------------
        private void DrawOrganism(ScannedOrganism org, EliteStatus status,
                                  double cx, double cy, double r,
                                  double pixelsPerMetre, string? activeGenus)
        {
            if (!org.HasPosition) return;   // counted from the journal with no known spot: no dot
            double dist    = EliteWatcherService.DistanceMeters(
                status.Latitude, status.Longitude, org.Latitude, org.Longitude, status.PlanetRadius);
            double bearing = EliteWatcherService.BearingDeg(
                status.Latitude, status.Longitude, org.Latitude, org.Longitude);

            double angleRad = (bearing - 90) * Math.PI / 180.0;
            double px = dist * pixelsPerMetre * Math.Cos(angleRad);
            double py = dist * pixelsPerMetre * Math.Sin(angleRad);

            bool offscreen = (px * px + py * py) > r * r;
            if (offscreen)
            {
                double norm = Math.Sqrt(px * px + py * py);
                px = px / norm * (r - 8);
                py = py / norm * (r - 8);
            }

            double sx = cx + px;
            double sy = cy + py;

            bool completed = org.IsComplete;

            // IsComplete = journal confirmed all 3 scans → dim grey-blue
            // ScanCount=3 but not IsComplete = fresh 3rd dot → show orange briefly
            var col = completed
                ? Color.FromArgb(0x66, 0x55, 0x88, 0xaa)
                : org.ScanCount switch { 1 => ColScan1, 2 => ColScan2, _ => ColScanFull };

            // Only highlight active genus for incomplete scans
            bool isActive = !completed && !string.IsNullOrEmpty(activeGenus) &&
                string.Equals(org.Genus, activeGenus, StringComparison.OrdinalIgnoreCase);

            // Colony range ring — very faint for completed, normal for active
            double rangePixels = org.ColonyRange * pixelsPerMetre;
            if (!offscreen && rangePixels > 3)
            {
                if (completed)
                {
                    // Just a very faint dashed ring, no fill
                    DrawDashedCircle(sx, sy, rangePixels, Color.FromArgb(0x28, 0x55, 0x88, 0xaa));
                }
                else
                {
                    // Diagonal hatch fill matching the dot colour
                    DrawHatchedDisc(sx, sy, rangePixels, col);
                    DrawCircle(sx, sy, rangePixels, 1.5, Color.FromArgb(0xcc, col.R, col.G, col.B));
                }
            }

            // Dot marker — smaller and dim for completed, normal/larger for active
            double dotR = offscreen ? 3 : (completed ? 4 : (isActive ? 8 : 6));
            DrawDisc(sx, sy, dotR, Color.FromArgb(completed ? (byte)0x55 : (byte)0xcc, col.R, col.G, col.B), Colors.Transparent);
            if (isActive)
                DrawCircle(sx, sy, dotR + 3, 1, Color.FromArgb(0xaa, col.R, col.G, col.B));

            // Crosshair ticks — skip for completed
            if (!offscreen && !completed)
            {
                DrawLine(sx - 8, sy, sx + 8, sy, 1, col);
                DrawLine(sx, sy - 8, sx, sy + 8, 1, col);
            }

            // Labels — skip for completed off-screen, dim for completed on-screen
            if (!offscreen)
            {
                string label   = org.Genus.Length > 0
                    ? org.Genus.Substring(0, Math.Min(4, org.Genus.Length)).ToUpper() : "?";
                string distStr = dist < 1000 ? $"{dist:F0}m" : $"{dist / 1000:F2}km";
                if (!completed)
                {
                    DrawText(sx + 8, sy - 18, label,   9, col, bold: isActive);
                    DrawText(sx + 8, sy - 7,  distStr, 8, Color.FromArgb(0xcc, col.R, col.G, col.B));
                }
            }
            else if (!completed)
            {
                string distStr = dist < 1000 ? $"{dist:F0}m" : $"{dist / 1000:F2}km";
                DrawText(sx + 6, sy - 5, distStr, 8, Color.FromArgb(0xaa, col.R, col.G, col.B));
            }
        }

        // ---------------------------------------------------------------
        private void DrawGeoSite(ScannedGeoSite site, EliteStatus status,
                                 double cx, double cy, double r, double pixelsPerMetre)
        {
            double dist    = EliteWatcherService.DistanceMeters(
                status.Latitude, status.Longitude, site.Latitude, site.Longitude, status.PlanetRadius);
            double bearing = EliteWatcherService.BearingDeg(
                status.Latitude, status.Longitude, site.Latitude, site.Longitude);

            double angleRad = (bearing - 90) * Math.PI / 180.0;
            double px = dist * pixelsPerMetre * Math.Cos(angleRad);
            double py = dist * pixelsPerMetre * Math.Sin(angleRad);

            bool offscreen = (px * px + py * py) > r * r;
            if (offscreen)
            {
                double norm = Math.Sqrt(px * px + py * py);
                px = px / norm * (r - 8);
                py = py / norm * (r - 8);
            }

            double sx = cx + px;
            double sy = cy + py;

            if (offscreen)
            {
                // Off-screen — dim amber dot at the edge, same geo color family, not grey
                DrawDisc(sx, sy, 4, Color.FromArgb(0xaa, ColGeo.R, ColGeo.G, ColGeo.B), Colors.Transparent);
                return;
            }

            // On-screen — amber X matching the GEO SURVEY sidebar heading color
            double half = 7;
            DrawLine(sx - half, sy - half, sx + half, sy + half, 2, ColGeo);
            DrawLine(sx - half, sy + half, sx + half, sy - half, 2, ColGeo);

            string label   = site.Name.Length > 0
                ? site.Name.Substring(0, Math.Min(8, site.Name.Length)).ToUpper() : "GEO";
            string distStr = dist < 1000 ? $"{dist:F0}m" : $"{dist / 1000:F2}km";
            DrawText(sx + 10, sy - 14, label, 9, ColGeo);
            DrawText(sx + 10, sy - 2, distStr, 8, Color.FromArgb(0xaa, ColGeo.R, ColGeo.G, ColGeo.B));
        }

        // ---------------------------------------------------------------
        // Small filled dot pointing back at a remembered surface point (ship or SRV),
        // clamped to the radar edge when off-screen — same pattern as organisms/geo sites.
        private void DrawAnchorDot(AnchorPoint anchor, EliteStatus status,
                                   double cx, double cy, double r, double pixelsPerMetre,
                                   Color col, string label)
        {
            double dist    = EliteWatcherService.DistanceMeters(
                status.Latitude, status.Longitude, anchor.Latitude, anchor.Longitude, status.PlanetRadius);
            double bearing = EliteWatcherService.BearingDeg(
                status.Latitude, status.Longitude, anchor.Latitude, anchor.Longitude);

            double angleRad = (bearing - 90) * Math.PI / 180.0;
            double px = dist * pixelsPerMetre * Math.Cos(angleRad);
            double py = dist * pixelsPerMetre * Math.Sin(angleRad);

            bool offscreen = (px * px + py * py) > r * r;
            double ux = 0, uy = 0;
            if (offscreen)
            {
                double norm = Math.Sqrt(px * px + py * py);
                ux = px / norm; uy = py / norm;
                px = ux * (r - 8);
                py = uy * (r - 8);
            }

            double sx = cx + px;
            double sy = cy + py;

            DrawDisc(sx, sy, offscreen ? 4 : 6, Color.FromArgb(0xdd, col.R, col.G, col.B), Colors.Transparent);

            if (offscreen)
                DrawRimLabel(sx, sy, ux, uy, label, 9, col);   // the name only (no distance) on the rim, on the radar side of the dot
            else
            {
                string distStr = dist < 1000 ? $"{dist:F0}m" : $"{dist / 1000:F2}km";
                DrawText(sx + 8, sy - 16, label,   9, col, bold: true);
                DrawText(sx + 8, sy - 5,  distStr, 8, Color.FromArgb(0xcc, col.R, col.G, col.B));
            }
        }

        // ---------------------------------------------------------------
        // Ship Departure Range boundary — a fixed-radius ring around the ship's
        // touchdown point. Hidden until the player is within the reveal margin of
        // the threshold; turns grey and stays once actually crossed.
        private void DrawShipDepartureRing(AnchorPoint shipAnchor, EliteStatus status,
                                           double cx, double cy, double r, double pixelsPerMetre,
                                           bool crossed, double thresholdMetres)
        {
            double dist = EliteWatcherService.DistanceMeters(
                status.Latitude, status.Longitude, shipAnchor.Latitude, shipAnchor.Longitude, status.PlanetRadius);

            if (!crossed && dist < thresholdMetres - EliteWatcherService.ShipDepartureRevealMarginMetres)
                return;

            double bearing  = EliteWatcherService.BearingDeg(
                status.Latitude, status.Longitude, shipAnchor.Latitude, shipAnchor.Longitude);
            double angleRad = (bearing - 90) * Math.PI / 180.0;
            double ax = cx + dist * pixelsPerMetre * Math.Cos(angleRad);
            double ay = cy + dist * pixelsPerMetre * Math.Sin(angleRad);

            double ringRadius = thresholdMetres * pixelsPerMetre;
            var ringCol = crossed ? ColDepartureDone : ColDeparture;

            double ringLeft = ax - ringRadius;
            double ringTop  = ay - ringRadius;
            var ring = new Ellipse
            {
                Width  = ringRadius * 2,
                Height = ringRadius * 2,
                Stroke = new SolidColorBrush(Color.FromArgb(crossed ? ringCol.A : (byte)0xaa, ringCol.R, ringCol.G, ringCol.B)),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 6, 4 },
                Fill   = null,
                // Clip to the round radar disc (in the ellipse's own local coordinate space,
                // which is offset from canvas space by (ringLeft, ringTop)) — otherwise the
                // ring would show inside the square canvas corners outside the round disc.
                Clip   = new EllipseGeometry(new Point(cx - ringLeft, cy - ringTop), r, r),
            };
            Canvas.SetLeft(ring, ringLeft);
            Canvas.SetTop(ring,  ringTop);
            _canvas.Children.Add(ring);

            // Label at the point on the ring nearest the player (along the anchor→player bearing)
            double labelX = ax - ringRadius * Math.Cos(angleRad);
            double labelY = ay - ringRadius * Math.Sin(angleRad);
            if (labelX >= -50 && labelX <= cx * 2 + 50 && labelY >= -20 && labelY <= cy * 2 + 20)
                DrawText(labelX - 55, labelY - 8, "SHIP DEPARTURE RANGE", 10,
                    Color.FromArgb(0xcc, ringCol.R, ringCol.G, ringCol.B), bold: true);
        }

        // ---------------------------------------------------------------
        private const double SweepCycleSecs = 8.0;
        private const int    SweepSlices    = 24;
        private const double SweepSliceDeg  = 2.2;

        // The sweep is NOT redrawn with the rest of the radar: Draw() runs on a slow refresh tick,
        // which made the arm step visibly. Instead it's one cached element (built pointing straight
        // up) carrying a RotateTransform that a WPF animation spins on the compositor at the
        // display's full frame rate; each Draw() just re-adds that same element after Children.Clear().
        private readonly RotateTransform _sweepRotate = new RotateTransform();
        private Canvas? _sweepHost;
        private (double cx, double cy, double r) _sweepKey;

        private void EnsureSweepAnimation()
        {
            if (_sweepRotate.HasAnimatedProperties) return;
            _sweepRotate.BeginAnimation(RotateTransform.AngleProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(SweepCycleSecs))
                { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        }

        // Faint radar sweep: a thin leading line plus a trail of narrow wedges that fade out.
        private void DrawSweep(double cx, double cy, double r)
        {
            EnsureSweepAnimation();
            if (_sweepHost == null || _sweepKey != (cx, cy, r))
            {
                Point At(double deg) => new Point(
                    cx + r * Math.Sin(deg * Math.PI / 180.0),
                    cy - r * Math.Cos(deg * Math.PI / 180.0));

                var host = new Canvas { IsHitTestVisible = false, RenderTransform = _sweepRotate };
                for (int k = SweepSlices - 1; k >= 0; k--)
                {
                    double a0 = -(k + 1) * SweepSliceDeg;
                    double a1 = -k * SweepSliceDeg;
                    double fade = 1.0 - (double)k / SweepSlices;
                    byte alpha = (byte)(0x1c * fade * fade);
                    if (alpha < 1) continue;
                    host.Children.Add(new Polygon
                    {
                        Fill   = new SolidColorBrush(Color.FromArgb(alpha, 0x00, 0xe5, 0xff)),
                        Points = new PointCollection { new Point(cx, cy), At(a0), At(a1) },
                    });
                }
                var tip = At(0);
                host.Children.Add(new Line
                {
                    X1 = cx, Y1 = cy, X2 = tip.X, Y2 = tip.Y,
                    Stroke = new SolidColorBrush(Theme.Map(Color.FromArgb(0x40, 0x00, 0xe5, 0xff))), StrokeThickness = 1,
                });
                _sweepHost = host;
                _sweepKey = (cx, cy, r);
                _sweepRotate.CenterX = cx;
                _sweepRotate.CenterY = cy;
            }
            _canvas.Children.Add(_sweepHost);
        }

        // Degree ticks just inside the outer ring (small every 10°, longer every 30°) plus
        // E/S/W letters to go with the existing N marker.
        private void DrawBezelTicks(double cx, double cy, double r)
        {
            for (int deg = 0; deg < 360; deg += 10)
            {
                bool major = deg % 30 == 0;
                double len = major ? 8 : 4;
                double rad = deg * Math.PI / 180.0;
                double s = Math.Sin(rad), c = -Math.Cos(rad);
                DrawLine(cx + (r - len) * s, cy + (r - len) * c, cx + r * s, cy + r * c,
                    major ? 1.2 : 0.8, Color.FromArgb(major ? (byte)0x88 : (byte)0x55, 0x00, 0xe5, 0xff));
            }
            var dim = Theme.Map(Color.FromArgb(0x99, 0x00, 0xe5, 0xff));
            DrawText(cx + r + 6,  cy - 7,  "E", 10, dim);
            DrawText(cx - 4,      cy + r + 5, "S", 10, dim);
            DrawText(cx - r - 14, cy - 7,  "W", 10, dim);
        }

        // ---------------------------------------------------------------
        private void DrawHeadingArrow(double cx, double cy, double r, double headingDeg)
        {
            double angleRad = (headingDeg - 90) * Math.PI / 180.0;
            // Arrow is 1/10 of radius (was 0.3, now 0.1 = 1/3 of that)
            double arrowLen = r * 0.1;
            double ex = cx + arrowLen * Math.Cos(angleRad);
            double ey = cy + arrowLen * Math.Sin(angleRad);

            // Shaft
            DrawLine(cx, cy, ex, ey, 1.5, ColHeading);

            // Tiny solid filled arrowhead using a Polygon
            double tipSize = 5;
            double perpAngle1 = angleRad + Math.PI / 2;
            double perpAngle2 = angleRad - Math.PI / 2;
            double baseWidth  = 3;

            var tip   = new Point(ex, ey);
            var base1 = new Point(
                cx + (arrowLen - tipSize) * Math.Cos(angleRad) + baseWidth * Math.Cos(perpAngle1),
                cy + (arrowLen - tipSize) * Math.Sin(angleRad) + baseWidth * Math.Sin(perpAngle1));
            var base2 = new Point(
                cx + (arrowLen - tipSize) * Math.Cos(angleRad) + baseWidth * Math.Cos(perpAngle2),
                cy + (arrowLen - tipSize) * Math.Sin(angleRad) + baseWidth * Math.Sin(perpAngle2));

            var poly = new Polygon
            {
                Fill   = new SolidColorBrush(ColHeading),
                Stroke = null,
                Points = new PointCollection { tip, base1, base2 },
            };
            _canvas.Children.Add(poly);

            // Heading label near the tip
            DrawText(ex + 4, ey - 12, $"{headingDeg:F0}°", 8, ColHeading);
        }

        // ---------------------------------------------------------------
        private void DrawShipMarker(double cx, double cy)
        {
            // Outer glow only, no label
            DrawDisc(cx, cy, 8, Color.FromArgb(0x44, 0x00, 0xff, 0xcc), Colors.Transparent);
            DrawDisc(cx, cy, 4, Color.FromArgb(0xff, 0x00, 0xff, 0xcc), Colors.Transparent);
        }

        // ---------------------------------------------------------------
        private void DrawHatchedDisc(double cx, double cy, double radius, Color col)
        {
            // Build a diagonal line tile brush matching the dot colour
            var hatchColor = Color.FromArgb(0xbb, col.R, col.G, col.B);
            var drawing = new DrawingGroup();

            // Tile size — spacing between diagonal lines
            const double tile = 8.0;

            // Two lines per tile to create a clean diagonal pattern
            // Line from top-left to bottom-right of tile
            var lineGeom1 = new LineGeometry(new Point(0, 0), new Point(tile, tile));
            // Repeat shifted so lines are continuous across tiles
            var lineGeom2 = new LineGeometry(new Point(-tile, 0), new Point(0, tile));
            var lineGeom3 = new LineGeometry(new Point(0, -tile), new Point(tile, 0));

            var pen = new Pen(new SolidColorBrush(hatchColor), 1.0);

            drawing.Children.Add(new GeometryDrawing(null, pen, lineGeom1));
            drawing.Children.Add(new GeometryDrawing(null, pen, lineGeom2));
            drawing.Children.Add(new GeometryDrawing(null, pen, lineGeom3));

            var brush = new DrawingBrush
            {
                Drawing    = drawing,
                TileMode   = TileMode.Tile,
                Viewport   = new Rect(0, 0, tile, tile),
                ViewportUnits = BrushMappingMode.Absolute,
            };

            var el = new Ellipse
            {
                Width  = radius * 2,
                Height = radius * 2,
                Fill   = brush,
                Stroke = null,
            };
            Canvas.SetLeft(el, cx - radius);
            Canvas.SetTop(el,  cy - radius);
            _canvas.Children.Add(el);
        }

        private void DrawDisc(double cx, double cy, double radius, Color fill, Color stroke)
        {
            var el = new Ellipse
            {
                Width  = radius * 2,
                Height = radius * 2,
                Fill   = new SolidColorBrush(fill),
                Stroke = stroke == Colors.Transparent ? null : new SolidColorBrush(stroke),
            };
            Canvas.SetLeft(el, cx - radius);
            Canvas.SetTop(el,  cy - radius);
            _canvas.Children.Add(el);
        }

        private void DrawCircle(double cx, double cy, double radius, double thickness, Color col)
        {
            var el = new Ellipse
            {
                Width  = radius * 2,
                Height = radius * 2,
                Stroke = new SolidColorBrush(col),
                StrokeThickness = thickness,
                Fill   = null,
            };
            Canvas.SetLeft(el, cx - radius);
            Canvas.SetTop(el,  cy - radius);
            _canvas.Children.Add(el);
        }

        private void DrawDashedCircle(double cx, double cy, double radius, Color col)
        {
            var el = new Ellipse
            {
                Width  = radius * 2,
                Height = radius * 2,
                Stroke = new SolidColorBrush(Color.FromArgb(0xaa, col.R, col.G, col.B)),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 6, 4 },
                Fill   = null,
            };
            Canvas.SetLeft(el, cx - radius);
            Canvas.SetTop(el,  cy - radius);
            _canvas.Children.Add(el);
        }

        private void DrawLine(double x1, double y1, double x2, double y2,
                              double thickness, Color col)
        {
            var line = new Line
            {
                X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                Stroke = new SolidColorBrush(col),
                StrokeThickness = thickness,
            };
            _canvas.Children.Add(line);
        }

        private void DrawText(double x, double y, string text, double size,
                              Color col, bool bold = false)
        {
            // Was plain Consolas — first tab to pick up the app-wide embedded JetBrains Mono
            // swap. TrackLight (a hair space between letters, not the gas-giant HUD's full thin
            // space) keeps the same tracked-out look without the extra width breaking layout —
            // radar labels sit right up against a moving dot/ring, not in a spacious stat column.
            var tb = new TextBlock
            {
                Text       = AppFonts.TrackLight(text),
                Foreground = new SolidColorBrush(col),
                FontFamily = AppFonts.Mono,
                FontSize   = size,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            };
            Canvas.SetLeft(tb, x);
            Canvas.SetTop(tb,  y);
            _canvas.Children.Add(tb);
        }

        // A label for a dot pinned to the radar's rim: placed on the radar side of the dot, along the line to the centre, so it stays inside
        // the radar whichever way the dot sits (above, below, left or right of the dot, or anywhere between as it moves round the rim).
        private void DrawRimLabel(double dotX, double dotY, double ux, double uy, string text, double size, Color col)
        {
            var tb = new TextBlock
            {
                Text       = AppFonts.TrackLight(text),
                Foreground = new SolidColorBrush(col),
                FontFamily = AppFonts.Mono,
                FontSize   = size,
                FontWeight = FontWeights.Bold,
            };
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = tb.DesiredSize.Width, h = tb.DesiredSize.Height;
            // (ux, uy) = unit vector from the centre out to the dot; step inward far enough that the text box clears the dot.
            double gap = 7 + Math.Abs(ux) * w / 2 + Math.Abs(uy) * h / 2;
            Canvas.SetLeft(tb, dotX - ux * gap - w / 2);
            Canvas.SetTop(tb,  dotY - uy * gap - h / 2);
            _canvas.Children.Add(tb);
        }
    }
}
