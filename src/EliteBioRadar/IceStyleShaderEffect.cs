using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace EliteBioRadar
{
    // The icy styles of Shaders\IceStyle.fx (LandableWorldLook.Style > 0): veined ice, teal and tan mottling, blended grey patches, torn dark rifts (4-6).
    public sealed class IceStyleShaderEffect : ShaderEffect
    {
        private static readonly PixelShader _shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/Shaders/IceStyle.ps", UriKind.Absolute),
        };

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(IceStyleShaderEffect), 0);
        public static readonly DependencyProperty NoiseProperty = RegisterPixelShaderSamplerProperty("Noise", typeof(IceStyleShaderEffect), 1);
        public static readonly DependencyProperty EvenProperty = RegisterPixelShaderSamplerProperty("Even", typeof(IceStyleShaderEffect), 2);

        private static DependencyProperty Reg<T>(string name, int register, T def) =>
            DependencyProperty.Register(name, typeof(T), typeof(IceStyleShaderEffect), new UIPropertyMetadata(def, PixelShaderConstantCallback(register)));

        public static readonly DependencyProperty TimeProperty = Reg("Time", 0, 0.0);
        private static readonly DependencyProperty SeedProperty = Reg("Seed", 1, 1.0);
        private static readonly DependencyProperty CenterProperty = Reg("Center", 2, new Point(0.5, 0.5));
        private static readonly DependencyProperty RadiusProperty = Reg("Radius", 3, new Point(0.25, 0.25));
        private static readonly DependencyProperty ColLightProperty = Reg("ColLight", 4, Colors.White);
        private static readonly DependencyProperty ColDarkProperty = Reg("ColDark", 5, Colors.Gray);
        private static readonly DependencyProperty ColAccentProperty = Reg("ColAccent", 6, Colors.Gray);
        private static readonly DependencyProperty ColBrightProperty = Reg("ColBright", 7, Colors.White);
        private static readonly DependencyProperty ColRegionProperty = Reg("ColRegion", 8, Colors.Gray);
        private static readonly DependencyProperty ColCrackProperty = Reg("ColCrack", 9, Colors.Black);
        private static readonly DependencyProperty StyleProperty = Reg("Style", 10, 1.0);
        private static readonly DependencyProperty TiltProperty = Reg("Tilt", 11, 0.0);
        private static readonly DependencyProperty PitchProperty = Reg("Pitch", 12, 0.0);

        public static IceStyleShaderEffect Create(LandableWorldLook look, Point center, Point radius)
        {
            var e = new IceStyleShaderEffect { PixelShader = _shader };
            e.UpdateShaderValue(InputProperty);
            e.SetValue(NoiseProperty, GasGiantShaderEffect.NoiseBrush);
            e.UpdateShaderValue(NoiseProperty);
            e.SetValue(EvenProperty, GasGiantShaderEffect.EvenNoiseBrush);
            e.UpdateShaderValue(EvenProperty);
            void Set(DependencyProperty p, object v) { e.SetValue(p, v); e.UpdateShaderValue(p); }
            Set(TimeProperty, 0.0);
            Set(SeedProperty, look.Seed);
            Set(CenterProperty, center);
            Set(RadiusProperty, radius);
            Set(ColLightProperty, look.Light);
            Set(ColDarkProperty, look.Dark);
            Set(ColAccentProperty, look.Accent);
            Set(ColBrightProperty, look.Bright);
            Set(ColRegionProperty, look.Region);
            Set(ColCrackProperty, look.CrackCol);
            Set(StyleProperty, look.Style);
            Set(TiltProperty, look.Tilt);
            Set(PitchProperty, look.Pitch);
            return e;
        }
    }
}
