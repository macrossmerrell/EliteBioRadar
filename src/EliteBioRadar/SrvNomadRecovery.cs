using System;
using System.Windows;
using System.Windows.Media;

namespace EliteBioRadar
{
    // The Nomad being recovered (the journal's DockSRV, named "Nomad"): cyan guide frames light up toward the ship's underside, the docking platform hangs from the hull on its struts,
    // the Nomad (seen from behind) flies in from the bottom centre and stops on the platform, then the struts draw it up into the hull and the hatch closes. The first 3.3 s are skipped (the scene opens with the Nomad on the platform), so about 4.4 seconds.
    public sealed partial class SrvVisual
    {
        // The journal only reports the dock once the Nomad is already in the bay (about 15 s after the game takes over), so the scene opens at "on platform" and skips the fly-in.
        private const double NHull = 52, NPlatform = 112, NFadeOut = 3.8, NSkip = 3.3;

        private static SolidColorBrush Rgb(uint rgb, byte a = 255) => (SolidColorBrush)Frozen(Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        private static Pen Stroke(uint rgb, double w) => FrozenPen(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), w);
        private static double Io(double x) => x < 0.5 ? 2 * x * x : 1 - Math.Pow(-2 * x + 2, 2) / 2;

        private static readonly Brush NAmberB = Rgb(0xf2b84b), NCyanB = Rgb(0x55f2ff), NSky = Rgb(0x8a7a3c), NGround = Rgb(0x5e6a62), NRise = Rgb(0x6e7a70), NPatch = Rgb(0x3a443e, 64), NHullB = Rgb(0x0b0d10), NHullLip = Rgb(0x12161a), NBay = Rgb(0x05080a),
            NSlab = Rgb(0x10151a), NLight = Rgb(0xcfe6ff), NStrut = Rgb(0x9aa39c), NCollar = Rgb(0x2a2f33), NLeg = Rgb(0x2a2220), NBody = Rgb(0xa9b3a8), NRoof = Rgb(0x6c7468), NYellow = Rgb(0xb59b4a),
            NVent = Rgb(0x3a4038), NRed = Rgb(0xc4201c), NGreen = Rgb(0x2fbf55), NPod = Rgb(0x7d857a), NHole = Rgb(0x15191c), NPlate = Rgb(0x050b07, 219), NMute = Rgb(0x8fb0b8);
        private static readonly Pen NSlabEdge = Stroke(0x4a5a62, 0.9), NSeam = Stroke(0x2a3238, 0.8), NBodyEdge = Stroke(0xd8e0d6, 1.2), NPodEdge = Stroke(0xd8e0d6, 1), NRing = Stroke(0xb59b4a, 2),
            NGuide = Stroke(0x2fb4e8, 1), NGuideBig = Stroke(0x2fb4e8, 1.6), NPlateEdge = FrozenPen(Color.FromArgb(89, 0x55, 0xf2, 0xff), 1);
        private static readonly Geometry NHullShape = Poly(new[] { (0.0, 52.0), (320, 52), (320, 60), (0, 60) }), NSlabShape = Poly(new[] { (-1.25, 0.0), (1.25, 0), (1.05, 1), (-1.05, 1) }),
            NBodyShape = Poly(new[] { (-30.0, -8.0), (-14, -22), (14, -22), (30, -8), (34, 24), (-34, 24) }), NRoofShape = Poly(new[] { (-14.0, -22.0), (14, -22), (22, -14), (-22, -14) }),
            NRiseShape = Poly(new[] { (0.0, 96.0), (70, 93), (150, 97), (230, 94), (320, 96), (320, 100), (0, 100) });

        private void NText(DrawingContext dc, string s, double size, Brush b, double yMid, double a) => DrawText(dc, s, MonoFace, size, b, 160, yMid - size * 0.6, a, TextAlignment.Center);

        private static void GuideFrame(DrawingContext dc, double cx, double cy, double w, double h, double alpha, bool big)
        {
            double c = w * 0.16, x = cx - w / 2, y = cy - h / 2;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(x + c, y), false, true);
                ctx.PolyLineTo(new[] { new Point(x + w - c, y), new Point(x + w, y + c), new Point(x + w, y + h), new Point(x, y + h), new Point(x, y + c) }, true, false);
            }
            g.Freeze();
            dc.PushOpacity(Clamp01(alpha)); dc.DrawGeometry(null, big ? NGuideBig : NGuide, g); dc.Pop();
        }

        private static void DrawNomad(DrawingContext dc, double cx, double cy, double s, double glow)
        {
            dc.PushTransform(new TranslateTransform(cx, cy)); dc.PushTransform(new ScaleTransform(s, s));
            dc.DrawRectangle(NLeg, null, new Rect(-14, 26, 6, 14)); dc.DrawRectangle(NLeg, null, new Rect(8, 26, 6, 14));
            dc.DrawGeometry(NBody, NBodyEdge, NBodyShape); dc.DrawGeometry(NRoof, null, NRoofShape);
            dc.DrawRectangle(NYellow, null, new Rect(-20, -8, 16, 10)); dc.DrawRectangle(NYellow, null, new Rect(4, -8, 16, 10));
            for (int i = 0; i < 6; i++) dc.DrawRectangle(NVent, null, new Rect(-12, 8 + i * 2.4, 24, 1.2));
            dc.DrawRectangle(NRed, null, new Rect(-20, -17, 5, 3)); dc.DrawRectangle(NGreen, null, new Rect(15, -17, 5, 3));
            var light = Rgb(0xffffff, (byte)(255 * Clamp01(0.5 + 0.5 * glow)));
            foreach (int d in new[] { -1, 1 })
            {
                var pod = new StreamGeometry();
                using (var ctx = pod.Open()) { ctx.BeginFigure(new Point(d * 30, -6), true, true); ctx.PolyLineTo(new[] { new Point(d * 46, -14), new Point(d * 50, 8), new Point(d * 34, 18) }, true, false); }
                pod.Freeze(); dc.DrawGeometry(NPod, NPodEdge, pod);
                foreach (var (x, y) in new[] { (d * 52.0, -8.0), (d * 56.0, 8.0), (d * 42.0, 16.0) })
                { dc.DrawEllipse(NHole, NRing, new Point(x, y), 7, 7); dc.DrawEllipse(light, null, new Point(x, y), 3.4, 3.4); }
            }
            dc.Pop(); dc.Pop();
        }

        private void RenderNomadRecovery(DrawingContext dc, double w, double h, double t)
        {
            var (fadeOut, env, u, W, H) = LayoutScene(w, h, t, NFadeOut);
            if (env <= 0) return;
            double a = Clamp01(t / 0.3) * fadeOut, k = Math.Min(1.25, (W - 40) / SceneW), px = (W - SceneW * k) / 2, py0 = (H - SceneH * k) / 2;
            t += NSkip;
            dc.PushTransform(new ScaleTransform(u, u));
            dc.DrawRectangle(Level(Backdrops, BackdropOpacity * env), null, new Rect(-40, -40, W + 80, H + 80));
            if (a < 0.999) dc.PushOpacity(a);
            dc.PushTransform(new TranslateTransform(px, py0)); dc.PushTransform(new ScaleTransform(k * 0.75, k * 0.75));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, 320, 200)));

            dc.DrawRectangle(NSky, null, new Rect(0, 0, 320, 200)); dc.DrawRectangle(NGround, null, new Rect(0, 96, 320, 104)); dc.DrawGeometry(NRise, null, NRiseShape);
            for (int i = 0; i < 8; i++) dc.DrawEllipse(NPatch, null, new Point(40 + i * 38, 130 + (i % 3) * 18), 26, 5);

            double drop = Io(Phase(t, 0.2, 1.1)), land = Io(Phase(t, 0.8, 2.5)), lift = Io(Phase(t, 3.9, 1.4)), hatch = Io(Phase(t, 5.3, 0.6));
            for (int i = 0; i < 6; i++)
            {
                double kk = i / 5.0, sc = 1 - kk * 0.78, pulse = Clamp01(1 - Math.Abs((t * 1.7 - i * 0.55) % 3.3 - 0.5) * 1.4), on = Phase(t, 0.2 + i * 0.12, 0.3);
                GuideFrame(dc, 160, 108 - kk * 34, 230 * sc, 100 * sc, on * (0.35 + 0.65 * pulse) * (1 - lift * 0.9), i == 0);
            }

            // Platform, struts and Nomad are only ever drawn below the hull: they disappear into it as they rise.
            double py = NHull + 8 + (NPlatform - NHull - 8) * drop - lift * (NPlatform - NHull + 14), ps = 0.5, pw = 70 * ps;
            dc.PushClip(new RectangleGeometry(new Rect(0, NHull, 320, 148)));
            foreach (int sx in new[] { -1, 1 })
                foreach (double o in new[] { 26.0, 40.0 })
                {
                    double x = 160 + sx * o * ps * 1.3;
                    dc.DrawRectangle(NStrut, null, new Rect(x - 1.4, NHull, 2.8, Math.Max(0, py - NHull)));
                    if (py - NHull > 14) dc.DrawRectangle(NCollar, null, new Rect(x - 2.4, py - 12, 4.8, 6));
                }
            dc.PushTransform(new TranslateTransform(160, py)); dc.PushTransform(new ScaleTransform(pw, 6));
            dc.DrawGeometry(NSlab, null, NSlabShape); dc.Pop(); dc.Pop();
            dc.DrawLine(NSlabEdge, new Point(160 - pw * 1.25, py), new Point(160 + pw * 1.25, py));
            dc.DrawRectangle(NLight, null, new Rect(160 - pw * 0.7, py + 1, pw * 0.4, 1.4)); dc.DrawRectangle(NLight, null, new Rect(160 + pw * 0.3, py + 1, pw * 0.4, 1.4));
            double landY = NPlatform - 40 * ps, ns = 1.45 + (ps - 1.45) * land, ny = 185 + (landY - 185) * land - lift * (NPlatform - NHull + 14);
            DrawNomad(dc, 160, ny, ns, land < 1 ? 1 : 0.15);
            dc.Pop();

            // The ship's underside, and the hatch that closes under the platform.
            dc.DrawRectangle(NHullB, null, new Rect(0, 0, 320, NHull)); dc.DrawGeometry(NHullLip, null, NHullShape);
            for (int i = 0; i < 3; i++) dc.DrawEllipse(null, NSeam, new Point(160, NHull), 70 - i * 14, 12 - i * 2.5);
            dc.DrawRectangle(NBay, null, new Rect(92, NHull - 2, 136, 5));
            if (hatch > 0) dc.DrawRectangle(NBay, null, new Rect(160 - 68 * hatch, NHull, 136 * hatch, 8));

            double cp = Clamp01((t - NSkip) / 0.3 + 0.4) * (1 - Phase(t, 5.2, 0.3));
            if (cp > 0) NText(dc, t < 3.9 ? "ON PLATFORM" : "HOISTING", 10, NCyanB, 16, cp);
            double pa = Phase(t, 5.4, 0.4);
            if (pa > 0)
            {
                dc.PushOpacity(pa); dc.DrawRectangle(NPlate, NPlateEdge, new Rect(70, 150, 180, 38)); dc.Pop();
                NText(dc, "NOMAD RECOVERED", 12, MintBrush, 163, pa); NText(dc, "SECURED IN SHIP BAY", 8.5, NMute, 178, Phase(t, 5.7, 0.4));
            }
            dc.Pop(); dc.Pop(); dc.Pop();
            if (a < 0.999) dc.Pop();
            dc.Pop();
        }
    }
}
