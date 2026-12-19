using System;
using System.Windows;
using System.Windows.Media;

namespace EliteBioRadar
{
    // The Nomad's altitude, kept fresh by the watcher from Status.json so the launch readout follows the real value.
    internal static class NomadLive
    {
        public static double Altitude;
        public static string AltitudeText() => Altitude >= 10000 ? $"{Altitude / 1000:0.0} km" : $"{Altitude:N0} m";
    }

    public sealed partial class EmbarkVisual
    {
        private bool _launch;
        private static readonly Pen NStreak = FrozenPen(Color.FromArgb(140, 0x4a, 0x2a, 0x1c), 0.9), NHullRib = Stroke(0x171c20, 1), NBayRim = Stroke(0x2a3238, 1), NBayInner = Stroke(0x3a4a52, 1);
        private static readonly Brush NBayDark = Rgb(0x10151a), NCountInk = Rgb(0xcfe6ff, 230), NLampDim = Rgb(0x2a1416), NLampRed = Rgb(0xc4201c), NLampAmber = Rgb(0xf2b84b), NLampGreen = Rgb(0x2fbf55), NHullLit = Rgb(0xcfe6ff), NHullEdge = Rgb(0x12161a);

        // The view out of the cockpit: the ship's underside overhead with the lit bay opening; after release the hull falls away, the nose pitches down and the ground streams outward from the horizon.
        private void DrawLaunchView(DrawingContext dc, double t, double hy, double rel)
        {
            if (rel > 0)
            {
                dc.PushOpacity(0.55 * Clamp01(rel * 2));
                for (int k = 0; k < 14; k++)
                {
                    double an = k / 13.0 * Math.PI * 0.9 + Math.PI * 0.05, dx = Math.Cos(an), dy = Math.Sin(an);
                    for (int j = 0; j < 5; j++)
                    {
                        double r0 = Math.Pow((j / 5.0 + t * 0.55 + k * 0.07) % 1, 2), r1 = Math.Pow(((j + 0.35) / 5 + t * 0.55 + k * 0.07) % 1, 2);
                        if (r1 < r0) continue;
                        dc.DrawLine(NStreak, new Point(160 + dx * r0 * 260, hy + 4 + dy * r0 * 170), new Point(160 + dx * r1 * 260, hy + 4 + dy * r1 * 170));
                    }
                }
                dc.Pop();
            }
            double fall = EaseOut(rel), hb = 98 - fall * 125;
            if (hb <= -30) return;
            dc.DrawRectangle(NFrame, null, new Rect(0, -40, 320, 40 + hb));
            for (int i = 0; i < 5; i++) dc.DrawLine(NHullRib, new Point(20 + i * 70, 0), new Point(10 + i * 70, hb));
            dc.DrawEllipse(NBayDark, NBayRim, new Point(160, hb - 10), 62, 14); dc.DrawEllipse(NScreenOff, NBayInner, new Point(160, hb - 10), 44, 9);
            dc.DrawRectangle(NHullLit, null, new Rect(110, hb - 6, 100, 4));
            dc.DrawGeometry(NHullEdge, null, Poly(new[] { (60.0, hb), (260.0, hb), (250.0, hb - 8), (70.0, hb - 8) }));
        }

        // The clamp lights, the countdown and RELEASE IN. Everything else of the launch is the cockpit itself.
        private void LaunchOverlay(DrawingContext dc, double t, double rel)
        {
            Brush[] lit = { NLampRed, NLampRed, NLampAmber, NLampGreen };
            double lampA = Phase(t, 0.7, 0.3) * (1 - Phase(t, 3.8, 0.4));
            if (lampA > 0)
            {
                dc.PushOpacity(lampA);
                for (int i = 0; i < 4; i++)
                {
                    bool on = i < 3 ? t > 0.9 + i * 0.5 : t > 2.8;
                    dc.DrawEllipse(on ? lit[i] : NLampDim, null, new Point(142 + i * 12, 48), 3.4, 3.4);
                }
                dc.Pop();
            }
            string n = t < 1.2 ? "" : t < 1.9 ? "3" : t < 2.4 ? "2" : t < 2.9 ? "1" : "";
            if (n.Length > 0) NText_(dc, n, 32, NCountInk, 160, 100, 1, TextAlignment.Center);
            if (t < 2.9) NText_(dc, "RELEASE IN", 8.5, AmberBrush, 160, 36, Phase(t, 0.5, 0.3) * (0.7 + 0.3 * Math.Sin(t * 10)), TextAlignment.Center);
            double pa = Phase(t, 4.6, 0.4);
            if (pa > 0)
            {
                dc.PushOpacity(pa); dc.DrawRectangle(NPlate, NPlateEdge, new Rect(70, 78, 180, 42)); dc.Pop();
                NText_(dc, "NOMAD LAUNCHED", 13, GreenB, 160, 93, pa, TextAlignment.Center);
                NText_(dc, "CLEAR OF SHIP BAY", 9, NDim, 160, 109, Phase(t, 4.9, 0.4), TextAlignment.Center);
            }
        }
    }
}
