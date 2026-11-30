using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace EliteBioRadar
{
    // The colour theme for the pop-up animations and First Discovery: a GPU pass (Shaders\ThemeRemap.fx) that applies Theme.Map's teal-to-theme
    // rule to every pixel the animation draws. AnimationVisual attaches it at each Start; under the Teal theme nothing is attached at all.
    public sealed class ThemeRemapEffect : ShaderEffect
    {
        private static readonly PixelShader _shader = MakeShader();
        private static PixelShader MakeShader()
        {
            var s = new PixelShader { UriSource = new Uri("pack://application:,,,/Shaders/ThemeRemap.ps", UriKind.Absolute) };
            s.Freeze();
            return s;
        }

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(ThemeRemapEffect), 0);

        private static DependencyProperty Reg(string name, int register) =>
            DependencyProperty.Register(name, typeof(Point4D), typeof(ThemeRemapEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(register)));

        private static readonly DependencyProperty[] Regs =
        {
            Reg("T0", 0), Reg("T1", 1), Reg("T2", 2), Reg("T3", 3), Reg("T4", 4), Reg("T5", 5),
            Reg("M0", 6), Reg("M1", 7), Reg("M2", 8), Reg("M3", 9), Reg("M4", 10), Reg("M5", 11),
            Reg("Acc", 12), Reg("TAcc", 13),
        };

        private ThemeRemapEffect(Theme.Palette p)
        {
            PixelShader = _shader;
            UpdateShaderValue(InputProperty);
            var t = Theme.All[0];
            var tChain = new[] { t.Bg, t.Panel, t.Border, t.Mid, t.Dim, t.Text };
            var mChain = new[] { p.Bg, p.Panel, p.Border, p.Mid, p.Dim, p.Text };
            for (int i = 0; i < 6; i++)
            {
                var (_, ts, tl) = Theme.Hsl(tChain[i]);
                var (mh, ms, ml) = Theme.Hsl(mChain[i]);
                SetValue(Regs[i], new Point4D(ts, tl, 0, 0));
                SetValue(Regs[6 + i], new Point4D(mh, ms, ml, 0));
            }
            var (ah, as_, al) = Theme.Hsl(p.Accent);
            var (_, tas, tal) = Theme.Hsl(t.Accent);
            SetValue(Regs[12], new Point4D(ah, as_, al, tas));
            SetValue(Regs[13], new Point4D(tal, 0, 0, 0));
            foreach (var r in Regs) UpdateShaderValue(r);
        }

        private static Theme.Palette? _for;
        private static Effect? _cached;

        // The effect for the current theme (shared and frozen), or null under Teal.
        public static Effect? ForCurrentTheme()
        {
            if (Theme.IsTeal) return null;
            if (_cached != null && ReferenceEquals(_for, Theme.Current)) return _cached;
            var e = new ThemeRemapEffect(Theme.Current);
            if (e.CanFreeze) e.Freeze();
            _for = Theme.Current;
            return _cached = e;
        }
    }
}
