using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace EliteBioRadar
{
    // The shot-drawn Class I styles of Shaders\GasBands.fx (GasGiantLook.BandStyle > 0): flowing bands, smudged bands.
    public sealed class GasBandsShaderEffect : ShaderEffect
    {
        private static readonly PixelShader _shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/Shaders/GasBands.ps", UriKind.Absolute),
        };

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(GasBandsShaderEffect), 0);
        public static readonly DependencyProperty EvenProperty = RegisterPixelShaderSamplerProperty("Even", typeof(GasBandsShaderEffect), 1);

        private static DependencyProperty Reg<T>(string name, int register, T def) =>
            DependencyProperty.Register(name, typeof(T), typeof(GasBandsShaderEffect), new UIPropertyMetadata(def, PixelShaderConstantCallback(register)));

        public static readonly DependencyProperty TimeProperty = Reg("Time", 0, 0.0);
        private static readonly DependencyProperty SeedProperty = Reg("Seed", 1, 1.0);
        private static readonly DependencyProperty CenterProperty = Reg("Center", 2, new Point(0.5, 0.5));
        private static readonly DependencyProperty RadiusProperty = Reg("Radius", 3, new Point(0.25, 0.25));
        private static readonly DependencyProperty Col0Property = Reg("Col0", 4, Colors.Black);
        private static readonly DependencyProperty Col1Property = Reg("Col1", 5, Colors.Gray);
        private static readonly DependencyProperty Col2Property = Reg("Col2", 6, Colors.White);
        private static readonly DependencyProperty Col3Property = Reg("Col3", 7, Colors.White);
        private static readonly DependencyProperty Col4Property = Reg("Col4", 8, Colors.Black);
        private static readonly DependencyProperty GlowColProperty = Reg("GlowCol", 9, Colors.Gray);
        private static readonly DependencyProperty StyleProperty = Reg("Style", 10, 1.0);
        private static readonly DependencyProperty TiltProperty = Reg("Tilt", 11, 0.0);
        private static readonly DependencyProperty PitchProperty = Reg("Pitch", 12, 0.0);
        private static readonly DependencyProperty LightDirProperty = Reg("LightDir", 13, new Vector3D(-0.55, 0.55, 0.63));

        public static GasBandsShaderEffect Create(GasGiantLook look, Point center, Point radius)
        {
            var e = new GasBandsShaderEffect { PixelShader = _shader };
            e.UpdateShaderValue(InputProperty);
            e.SetValue(EvenProperty, GasGiantShaderEffect.EvenNoiseBrush);
            e.UpdateShaderValue(EvenProperty);
            void Set(DependencyProperty p, object v) { e.SetValue(p, v); e.UpdateShaderValue(p); }
            Set(TimeProperty, 0.0);
            Set(SeedProperty, look.Seed);
            Set(CenterProperty, center);
            Set(RadiusProperty, radius);
            Set(Col0Property, look.C0);
            Set(Col1Property, look.C1);
            Set(Col2Property, look.C2);
            Set(Col3Property, look.C3);
            Set(Col4Property, look.Band4);
            Set(GlowColProperty, look.Glow);
            Set(StyleProperty, (double)look.BandStyle);
            Set(TiltProperty, look.Tilt);
            Set(PitchProperty, look.Pitch);
            Set(LightDirProperty, new Vector3D(-0.55, 0.55, 0.63));
            return e;
        }
    }
}
