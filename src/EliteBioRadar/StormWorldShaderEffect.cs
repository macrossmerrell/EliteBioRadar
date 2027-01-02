using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace EliteBioRadar
{
    // Icy worlds under a thick atmosphere (Shaders\StormWorld.fx): mountain ground, cracks, cloud veil and soft storms. Takes the same look as
    // AtmoWorldShaderEffect, so the star tint and dimming rules apply unchanged.
    public sealed class StormWorldShaderEffect : ShaderEffect
    {
        private static readonly PixelShader _shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/Shaders/StormWorld.ps", UriKind.Absolute),
        };

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(StormWorldShaderEffect), 0);
        public static readonly DependencyProperty EvenProperty = RegisterPixelShaderSamplerProperty("Even", typeof(StormWorldShaderEffect), 1);

        private static DependencyProperty Reg<T>(string name, int register, T def) =>
            DependencyProperty.Register(name, typeof(T), typeof(StormWorldShaderEffect), new UIPropertyMetadata(def, PixelShaderConstantCallback(register)));

        public static readonly DependencyProperty TimeProperty = Reg("Time", 0, 0.0);
        private static readonly DependencyProperty SeedProperty = Reg("Seed", 1, 1.0);
        private static readonly DependencyProperty CenterProperty = Reg("Center", 2, new Point(0.5, 0.5));
        private static readonly DependencyProperty RadiusProperty = Reg("Radius", 3, new Point(0.25, 0.25));
        private static readonly DependencyProperty Surf0Property = Reg("Surf0", 4, Colors.Gray);
        private static readonly DependencyProperty Surf1Property = Reg("Surf1", 5, Colors.White);
        private static readonly DependencyProperty HazeColProperty = Reg("HazeCol", 6, Colors.White);
        private static readonly DependencyProperty GlowColProperty = Reg("GlowCol", 7, Colors.White);
        private static readonly DependencyProperty HazeAmtProperty = Reg("HazeAmt", 8, 0.3);
        private static readonly DependencyProperty TiltProperty = Reg("Tilt", 9, 0.0);
        private static readonly DependencyProperty PitchProperty = Reg("Pitch", 10, 0.0);
        private static readonly DependencyProperty LightDirProperty = Reg("LightDir", 11, new Vector3D(-0.55, 0.55, 0.63));
        private static readonly DependencyProperty RimAmtProperty = Reg("RimAmt", 12, 1.0);
        private static readonly DependencyProperty[] StormProperties =
        {
            Reg("Storm0", 13, new Point4D()), Reg("Storm1", 14, new Point4D()), Reg("Storm2", 15, new Point4D()),
            Reg("Storm3", 16, new Point4D()), Reg("Storm4", 17, new Point4D()),
        };

        public static StormWorldShaderEffect Create(AtmoWorldLook look, Point center, Point radius)
        {
            var e = new StormWorldShaderEffect { PixelShader = _shader };
            e.UpdateShaderValue(InputProperty);
            e.SetValue(EvenProperty, GasGiantShaderEffect.EvenNoiseBrush);
            e.UpdateShaderValue(EvenProperty);
            void Set(DependencyProperty p, object v) { e.SetValue(p, v); e.UpdateShaderValue(p); }
            Set(TimeProperty, 0.0);
            Set(SeedProperty, look.Seed);
            Set(CenterProperty, center);
            Set(RadiusProperty, radius);
            Set(Surf0Property, look.Surf0);
            Set(Surf1Property, look.Surf1);
            Set(HazeColProperty, look.Haze);
            Set(GlowColProperty, look.Glow);
            Set(HazeAmtProperty, look.HazeAmt);
            Set(TiltProperty, look.Tilt);
            Set(PitchProperty, look.Pitch);
            Set(LightDirProperty, look.LightDir);
            Set(RimAmtProperty, look.RimAmt > 0 ? look.RimAmt : 1.0);

            // Two to five storms spread round the globe, about one in three trailing bands.
            int count = look.CycloneAmt <= 0 ? 0 : Math.Clamp((int)Math.Round(look.CycloneAmt * 7), 2, 5);
            var rnd = new Random((int)(look.Seed * 1000));
            double turn = rnd.NextDouble() * Math.PI * 2;
            for (int i = 0; i < StormProperties.Length; i++)
            {
                double lat = (rnd.NextDouble() - 0.5) * 1.3, lon = turn + i * 2.4 + rnd.NextDouble() * 0.6;
                bool tail = i == 0 || rnd.Next(4) == 0;
                double size = i >= count ? 0 : tail ? -(0.17 + 0.05 * rnd.NextDouble()) : 0.12 + 0.06 * rnd.NextDouble();
                Set(StormProperties[i], new Point4D(Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat), Math.Cos(lat) * Math.Cos(lon), size));
            }
            return e;
        }
    }
}
