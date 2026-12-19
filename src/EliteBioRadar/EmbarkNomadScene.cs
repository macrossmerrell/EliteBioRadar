using System;
using System.Windows;
using System.Windows.Media;

namespace EliteBioRadar
{
    // Boarding the Nomad: its cockpit powers up, on the same timing as the SRV boot. Drawn on a 320 x 200 canvas, mirrored about x = 160: the canopy arms close in,
    // the four overhead monitors light one by one, the HUD settles over the horizon, the three dash consoles and the two side panels come alive, then NOMAD ONLINE.
    public sealed partial class EmbarkVisual
    {
        private static SolidColorBrush Rgb(uint rgb, byte a = 255) => (SolidColorBrush)Frozen(Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        private static Pen Stroke(uint rgb, double w = 0.8, byte a = 255) => FrozenPen(Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), w);

        private static readonly Brush NSky = Rgb(0x1d272c), NGround = Rgb(0x7a3f25), NRise = Rgb(0x8e4c30), NFrame = Rgb(0x0b0d10), NDashBack = Rgb(0x16110f), NMetal = Rgb(0x8f8780), NStrut = Rgb(0x4a423e),
            NScreenBox = Rgb(0x15191e), NScreenOn = Rgb(0x0d2630), NScreenOff = Rgb(0x05080a), NRed = Rgb(0xe0262a), NWhite = Rgb(0xc8cdd0), NGrey = Rgb(0x8a9094), NLampOff = Rgb(0x2a1416), NKey = Rgb(0x4a5054),
            NBezel = Rgb(0x14181c), NWell = Rgb(0x0a0b0d), NAmberOff = Rgb(0x3a2a10), NHolo = Rgb(0xbe1e1a, 204), NHoloInk = Rgb(0xdff6ff), NGlass = Rgb(0xb4dcff, 36), NPanel = Rgb(0x14100e, 219),
            NPip = Rgb(0xf2902b), NText = Rgb(0xcfe6ff), NWhiteText = Rgb(0xe6e9ee), NDim = Rgb(0x8fb0b8), NGear = Rgb(0x5fd8d0), NHeading = Rgb(0x0d1c28), NPct = Rgb(0xffe2c0), NBlue = Rgb(0x3aa0ff), NPlate = Rgb(0x050b07, 219);
        private static readonly Pen NEdge = Stroke(0x4a3630), NMetalEdge = Stroke(0xd8cfc4), NMetalThick = Stroke(0xd8cfc4, 1.2), NBlueLine = Stroke(0x3aa0ff), NBlueThin = Stroke(0x3aa0ff, 0.5), NBlueHalo = Stroke(0x3aa0ff, 0.5, 115),
            NShip = Stroke(0x5fb8d0, 0.6), NGrid = Stroke(0x17404c, 0.4), NOrange = Stroke(0xf2902b), NGlassEdge = Stroke(0xcfe6ff, 0.7), NSweep = Stroke(0x55f2ff), NAtmos = Stroke(0x55f2ff, 0.7, 120),
            NIcon = Stroke(0x8a6a50, 0.6, 153), NFuel = Stroke(0xf2b84b), NPlateEdge = Stroke(0x55f2ff, 1, 89);

        private static readonly Geometry NArm = Poly(new[] { (0.0, 14.0), (58, 34), (110, 80), (94, 142), (66, 200), (46, 200), (80, 139), (93, 83), (47, 45), (0, 28) }),
            NSill = Poly(new[] { (0.0, 90.0), (90, 94), (88, 103), (0, 110) }),
            NRiseShape = Poly(new[] { (0.0, 0.0), (60, -3), (130, 1), (200, -2), (320, 1), (320, 5), (0, 5) }),
            NDashShape = Poly(new[] { (70.0, 200.0), (96, 138), (224, 138), (250, 200) }),
            NHood = Poly(new[] { (66.0, 32.0), (254, 32), (250, 36), (70, 36) }),
            NConsole = Poly(new[] { (139.0, 166.0), (181, 166), (188, 184), (178, 192), (142, 192), (132, 184) }),
            NPod = Poly(new[] { (-13.0, 172.0), (13, 172), (11, 190), (-11, 190) }),
            NCraft = Poly(new[] { (151.0, 152.0), (155, 147), (165, 147), (169, 152) }),
            NWireShip = Poly(new[] { (193.0, 163.0), (201, 156), (217, 157), (212, 165), (200, 167) }),
            NMonShip = Poly(new[] { (-13.0, 2.0), (-7, -3), (6, -4), (13, 0), (8, 4), (-8, 4) }),
            NMonBig = Poly(new[] { (-12.0, 3.0), (-3, -6), (11, -3), (7, 5), (-5, 7) });

        private string _place = "";

        // One overhead monitor's picture, drawn about its own centre.
        private static void MonitorPicture(DrawingContext dc, int k)
        {
            switch (k)
            {
                case 0:
                    dc.DrawGeometry(null, NShip, NMonShip); dc.DrawLine(NShip, new Point(-8, 0), new Point(10, 0)); break;
                case 1:
                    dc.DrawRectangle(null, NShip, new Rect(-6, -5, 12, 8));
                    dc.DrawLine(NShip, new Point(-11, -2), new Point(-6, -2)); dc.DrawLine(NShip, new Point(6, -2), new Point(11, -2));
                    dc.DrawRectangle(null, NShip, new Rect(-12, 0, 4, 6)); dc.DrawRectangle(null, NShip, new Rect(8, 0, 4, 6)); break;
                case 2:
                    dc.DrawRectangle(null, NShip, new Rect(-5, -8, 10, 16));
                    foreach (int dx in new[] { -10, 6 }) { dc.DrawRectangle(null, NShip, new Rect(dx, -7, 4, 5)); dc.DrawRectangle(null, NShip, new Rect(dx, 2, 4, 5)); }
                    break;
                default:
                    dc.DrawGeometry(null, NShip, NMonBig); dc.DrawLine(NShip, new Point(-3, -6), new Point(-2, 6)); dc.DrawLine(NShip, new Point(2, -1), new Point(10, 1)); break;
            }
        }

        private void NText_(DrawingContext dc, string s, double size, Brush b, double x, double yMid, double a, TextAlignment al) => DrawText(dc, s, MonoFace, size, b, x, yMid - size * 0.6, a, al);

        // A side panel line, shrunk when a long body name would run out of the box.
        private void PanelLine(DrawingContext dc, string s, double y, Brush b, double a) => NText_(dc, s, Math.Min(5.6, 80 / (Math.Max(1, s.Length) * 0.55)), b, 10, y, a, TextAlignment.Left);

        // The planet under the Nomad, in its own ground colour: mottled, lit from the upper left.
        private void DrawPlanetGlobe(DrawingContext dc, Point c, double r)
        {
            var info = _place.Split('|');
            var ground = Color.FromRgb(0x8a, 0x7a, 0x6a);
            if (info.Length > 2 && info[2].Length == 6 && int.TryParse(info[2], System.Globalization.NumberStyles.HexNumber, null, out int rgb))
                ground = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            SolidColorBrush Shade(double f, byte a = 255) => new(Color.FromArgb(a, (byte)Math.Min(255, ground.R * f), (byte)Math.Min(255, ground.G * f), (byte)Math.Min(255, ground.B * f)));
            dc.DrawEllipse(Shade(1.0), null, c, r, r);
            dc.PushClip(new EllipseGeometry(c, r, r));
            foreach (var (dx, dy, rx, ry, f) in new[] { (-0.35, -0.25, 0.45, 0.28, 1.3), (0.25, 0.15, 0.55, 0.3, 0.72), (-0.3, 0.55, 0.4, 0.2, 0.8), (0.45, -0.5, 0.3, 0.2, 1.2), (-0.65, 0.15, 0.2, 0.25, 0.68) })
                dc.DrawEllipse(Shade(f), null, new Point(c.X + dx * r, c.Y + dy * r), rx * r, ry * r);
            dc.DrawEllipse(Rgb(0x000000, 120), null, new Point(c.X + r * 0.85, c.Y + r * 0.45), r * 0.95, r * 1.15);   // the night side
            dc.Pop();
            dc.DrawEllipse(null, NAtmos, c, r, r);
        }

        private void RenderNomad(DrawingContext dc, double w, double h, double t)
        {
            double tb = _launch ? 10 : t;
            var (fadeOut, env, u, W, H) = LayoutScene(w, h, t, _launch ? 6.0 : SrvFadeOut);
            if (env <= 0) return;
            double a = Clamp01(t / 0.3) * fadeOut, k = Math.Min(1.25, (W - 40) / SceneW), px = (W - SceneW * k) / 2, py = (H - SceneH * k) / 2;
            dc.PushTransform(new ScaleTransform(u, u));
            dc.DrawRectangle(Level(Backdrops, BackdropOpacity * env), null, new Rect(-40, -40, W + 80, H + 80));
            if (a < 0.999) dc.PushOpacity(a);
            dc.PushTransform(new TranslateTransform(px, py));
            dc.PushTransform(new ScaleTransform(k * 0.75, k * 0.75));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, 320, 200)));

            // Horizon, bobbing as the craft settles.
            double bob = _launch ? 0 : Math.Sin(t * 9) * 4 * Math.Max(0, 1 - Phase(t, 0.2, 1.8)) * Clamp01(t / 0.2), hy = 104 + bob;
            double rel = Phase(t, 2.9, 0.9), dsc = Phase(t, 2.9, 2.3);
            if (_launch) hy = 104 - EaseOut(Phase(t, 3.3, 1.6)) * 34;
            dc.DrawRectangle(NSky, null, new Rect(0, 0, 320, hy));
            dc.DrawRectangle(NGround, null, new Rect(0, hy, 320, 200 - hy));
            dc.PushTransform(new TranslateTransform(0, hy)); dc.DrawGeometry(NRise, null, NRiseShape); dc.Pop();
            if (_launch) DrawLaunchView(dc, t, hy, rel);

            // Canopy arms in from both sides (the right one is the left mirrored), dash up from below.
            double o = 1 - EaseOut(Phase(t, 0.05, 0.9));
            foreach (bool right in new[] { false, true })
            {
                dc.PushTransform(right ? new MatrixTransform(-1, 0, 0, 1, 320 + o * 120, 0) : new MatrixTransform(1, 0, 0, 1, -o * 120, 0));
                dc.DrawGeometry(NFrame, NEdge, NArm); dc.DrawGeometry(NFrame, NEdge, NSill);
                dc.Pop();
            }
            dc.PushTransform(new TranslateTransform(0, o * 70)); dc.DrawGeometry(NDashBack, NEdge, NDashShape); dc.Pop();

            // Heading tape and the two pitch ladders.
            double b = Phase(tb, 0.8, 0.7);
            if (b > 0)
            {
                dc.PushOpacity(b);
                dc.DrawLine(NBlueThin, new Point(130, 66), new Point(190, 66));
                for (int i = -4; i <= 4; i++) dc.DrawLine(NBlueThin, new Point(160 + i * 7.5, 64), new Point(160 + i * 7.5, 68));
                for (int i = 0; i < 4; i++)
                {
                    double y = hy - 22 + i * 13; string v = (5 - i * 5).ToString();
                    if (y < 70 || y > 130) continue;
                    dc.DrawLine(NBlueLine, new Point(141, y), new Point(147, y)); dc.DrawLine(NBlueLine, new Point(173, y), new Point(179, y));
                    NText_(dc, v, 6, NText, 138, y, 1, TextAlignment.Right); NText_(dc, v, 6, NText, 182, y, 1, TextAlignment.Left);
                }
                if (!_launch || (dsc > 0 && NomadLive.Altitude > 0)) dc.DrawRectangle(NHeading, null, new Rect(_launch ? 140 : 152, 54, _launch ? 40 : 16, 8));
                if (!_launch) NText_(dc, "298", 6, NWhiteText, 160, 58, 1, TextAlignment.Center);
                else if (dsc > 0 && NomadLive.Altitude > 0) NText_(dc, "ALT " + NomadLive.AltitudeText(), 6, NWhiteText, 160, 58, 1, TextAlignment.Center);
                dc.Pop();
            }
            double br = Phase(tb, 1.2, 0.5);
            if (br > 0)
            {
                dc.PushOpacity(br);
                foreach (var (x, tick) in new[] { (113.0, 4.0), (207.0, -4.0) })
                {
                    dc.DrawLine(NBlueLine, new Point(x, 71), new Point(x, 126));
                    dc.DrawLine(NBlueLine, new Point(x, 71), new Point(x + tick, 71)); dc.DrawLine(NBlueLine, new Point(x, 126), new Point(x + tick, 126));
                }
                NText_(dc, "SECONDARY A", 5.5, NBlue, 117, 75, 1, TextAlignment.Left); NText_(dc, "PRIMARY A", 5.5, NBlue, 203, 75, 1, TextAlignment.Right);
                dc.Pop();
            }

            // The overhead rail and its four monitors.
            dc.PushTransform(new TranslateTransform(0, -o * 60));
            dc.DrawRectangle(NFrame, null, new Rect(0, 0, 320, 12));
            dc.DrawGeometry(NFrame, NEdge, NHood);
            for (int m = 0; m < 4; m++)
            {
                double x = 100 + m * 40, on = Phase(tb, 1.5 + m * 0.35, 0.3);
                dc.DrawRectangle(NScreenBox, null, new Rect(x - 19, 6, 38, 29));
                dc.DrawRectangle(on > 0 ? NScreenOn : NScreenOff, null, new Rect(x - 13, 9, 26, 20));
                if (on > 0)
                {
                    dc.PushOpacity(on);
                    for (int i = -10; i < 11; i += 4) dc.DrawLine(NGrid, new Point(x + i, 9), new Point(x + i, 29));
                    dc.PushTransform(new TranslateTransform(x, 19)); MonitorPicture(dc, m); dc.Pop();
                    dc.Pop();
                }
                for (int j = 0; j < 4; j++)
                {
                    bool blink = on >= 1 && (j + m + (int)Math.Floor(t * 2.2)) % 3 == 0;
                    dc.DrawRectangle(on > 0 ? (blink ? NRed : NWhite) : NLampOff, null, new Rect(x - 17, 10 + j * 5, 3, 3));
                    dc.DrawRectangle(on > 0 ? (!blink && j % 2 == 1 ? NRed : NGrey) : NLampOff, null, new Rect(x + 14, 10 + j * 5, 3, 3));
                }
                for (int j = 0; j < 5; j++) dc.DrawRectangle(on > 0 && (j + m) % 3 == 0 ? NRed : NKey, null, new Rect(x - 12 + j * 5.5, 31, 2, 3));
            }
            dc.Pop();

            // The three dash consoles.
            double dd = Phase(tb, 2.4, 0.5), p = EaseOut(Phase(tb, 2.7, 1.2));
            dc.PushTransform(new TranslateTransform(0, o * 70));
            dc.DrawRectangle(NStrut, null, new Rect(128, 170, 12, 5)); dc.DrawRectangle(NStrut, null, new Rect(180, 170, 12, 5));
            foreach (double x in new[] { 115.0, 205.0 })
            {
                dc.PushTransform(new TranslateTransform(x, 0)); dc.DrawGeometry(NMetal, NMetalEdge, NPod); dc.Pop();
                dc.DrawEllipse(NBezel, NMetalThick, new Point(x, 170), 13, 6);
            }
            dc.DrawGeometry(NMetal, NMetalEdge, NConsole);
            dc.DrawEllipse(NWell, NMetalThick, new Point(160, 170), 22, 8);
            dc.DrawEllipse(t > 2.2 ? AmberBrush : NAmberOff, null, new Point(160, 187), 2, 2);
            if (dd > 0)
            {
                dc.PushOpacity(dd);
                dc.DrawEllipse(NHolo, NOrange, new Point(160, 156), 24, 8);
                dc.DrawGeometry(NHoloInk, NSweep, NCraft);
                dc.DrawRectangle(CyanBrush, null, new Rect(149, 151, 3, 3)); dc.DrawRectangle(CyanBrush, null, new Rect(168, 151, 3, 3));
                dc.DrawEllipse(NGlass, NGlassEdge, new Point(115, 160), 10, 10);
                DrawPlanetGlobe(dc, new Point(115, 160), 8.5);
                dc.DrawEllipse(null, NBlueLine, new Point(205, 162), 15, 8);
                dc.DrawEllipse(null, NBlueHalo, new Point(205, 162), 18, 10);
                dc.Pop();
                double wire = Phase(tb, 2.8, 1.4);
                if (wire > 0)
                {
                    dc.PushOpacity(wire);
                    dc.DrawGeometry(null, NOrange, NWireShip);
                    dc.DrawLine(NOrange, new Point(201, 156), new Point(203, 167)); dc.DrawLine(NOrange, new Point(207, 160), new Point(215, 161));
                    dc.Pop();
                }
                NText_(dc, Math.Round(21 * p).ToString("0") + "%", 5.5, NPct, 160, 159, dd, TextAlignment.Center);
                NText_(dc, Math.Round(100 * p).ToString("0") + "%", 6, NWhiteText, 205, 181, dd, TextAlignment.Center);
                var info = _place.Split('|');
                if (info.Length > 3) NText_(dc, info[3], 5.5, NWhiteText, 115, 181, dd, TextAlignment.Center);
            }
            dc.Pop();

            // Lower left: where we are, left aligned.
            double li = Phase(tb, 3.0, 0.5);
            if (li > 0)
            {
                dc.PushOpacity(li); dc.DrawRectangle(NPanel, null, new Rect(4, 147, 90, 46)); dc.DrawLine(NBlueLine, new Point(10, 160), new Point(88, 160)); dc.Pop();
                var parts = _place.Split('|');
                string body = parts[0].ToUpperInvariant(), system = parts.Length > 1 ? parts[1].ToUpperInvariant() : "";
                PanelLine(dc, body.Length > 0 ? body : "SURFACE", 154, NText, li);
                if (system.Length > 0) PanelLine(dc, system, 167, NWhiteText, Phase(tb, 3.35, 0.3));
                PanelLine(dc, "NOMAD", 176, NWhiteText, Phase(tb, 3.6, 0.3));
                PanelLine(dc, _launch ? (t < 2.9 ? "IN SHIP BAY" : "LEAVING SHIP") : "ON SURFACE", 185, _launch && t >= 2.9 ? AmberBrush : NWhiteText, Phase(tb, 3.85, 0.3));
            }

            // Lower right: power pips on the left; icons, fuel and landing gear to their right.
            double pb = Phase(tb, 3.2, 1.2);
            if (pb > 0)
            {
                double pa0 = Math.Min(1, pb * 2);
                dc.PushOpacity(pa0); dc.DrawRectangle(NPanel, null, new Rect(226, 147, 90, 46)); dc.Pop();
                string[] names = { "SYS", "ENG", "WEP" }; int[] tall = { 21, 27, 18 };
                for (int i = 0; i < 3; i++)
                {
                    double x = 235 + i * 10, hh = tall[i] * EaseOut(Clamp01(pb * 1.4 - i * 0.2));
                    for (int y = 0; y < hh; y += 3) dc.DrawRectangle(NPip, null, new Rect(x - 3, 181 - y, 6, 2));
                    dc.DrawRectangle(NText, null, new Rect(x - 3, 184, 6, 1.5));
                    NText_(dc, names[i], 5, NDim, x, 189, pa0, TextAlignment.Center);
                }
            }
            double ic = Phase(tb, 3.5, 0.6);
            if (ic > 0)
            {
                dc.PushOpacity(ic);
                for (int i = 0; i < 3; i++) dc.DrawEllipse(null, NIcon, new Point(270 + i * 8, 156), 3, 3);
                dc.DrawRectangle(null, NIcon, new Rect(294, 153, 5, 6)); dc.DrawRectangle(null, NIcon, new Rect(302, 153, 8, 6));
                dc.DrawLine(NBlueThin, new Point(264, 163), new Point(312, 163));
                dc.Pop();
            }
            double fu = Phase(tb, 3.6, 0.8);
            if (fu > 0)
            {
                NText_(dc, "FUEL", 5.5, NText, 265, 170, fu, TextAlignment.Left); NText_(dc, "0.33/h", 5.5, NText, 312, 170, fu, TextAlignment.Right);
                dc.PushOpacity(fu); dc.DrawLine(NFuel, new Point(264, 175), new Point(264 + 48 * fu, 175)); dc.DrawLine(NBlueThin, new Point(264, 178), new Point(312, 178)); dc.Pop();
            }
            double c = Phase(tb, 4.0, 0.3);
            if (c > 0)
            {
                dc.PushOpacity(c); dc.DrawRectangle(NGear, null, new Rect(265, 182.5, 4, 4)); dc.Pop();
                NText_(dc, "LANDING GEAR", 5.5, NText, 272, 184.5, c, TextAlignment.Left);
            }

            // BOOTING UP while it comes alive, then the plate.
            if (_launch) LaunchOverlay(dc, t, rel);
            else NText_(dc, "BOOTING UP", 10.5, AmberBrush, 160, 46, Phase(t, 0.3, 0.3) * (1 - Phase(t, 4.8, 0.3)), TextAlignment.Center);
            double pa = _launch ? 0 : Phase(t, 5.0, 0.4);
            if (pa > 0)
            {
                dc.PushOpacity(pa); dc.DrawRectangle(NPlate, NPlateEdge, new Rect(70, 78, 180, 42)); dc.Pop();
                NText_(dc, "NOMAD ONLINE", 13, GreenB, 160, 93, pa, TextAlignment.Center);
                NText_(dc, "ALL SYSTEMS NOMINAL", 9, NDim, 160, 109, Phase(t, 5.3, 0.4), TextAlignment.Center);
            }
            dc.Pop();
            dc.Pop(); dc.Pop();
            if (a < 0.999) dc.Pop();
            dc.Pop();
        }
    }
}
