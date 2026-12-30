using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace EliteBioRadar
{
    // Per-body look for the landable world shader - everything the HLSL needs besides time.
    public sealed class LandableWorldLook
    {
        public Color Light, Dark, Accent, Bright, Ice, Hot;
        public double Contrast, CraterAmt, RayAmt, RustAmt, BrightAmt, IceAmt, HotAmt, AtmGlow, Tilt, Pitch, Mottle, Seed, SpecAmt, LineAmt, LineFine;
        // Icy crust (2026-12-03): belts of fine near-parallel scratches in Ice, large regions in Region, and how much of the cloudy mottle to smooth away.
        public double Lineae, RegionAmt, Smooth;
        public double Branch;   // branching tan patches on two-tone ice
        public double Drift;    // 1 = grey drift ice, 2 = with two great ray craters
        public double Style;    // above 0: drawn by IceStyle.fx instead (1 = veined ice, 2 = teal and tan mottle, 3 = blended patches)
        public double CrackStyle, Haze;   // 2026-12-27: which way icy cracks are drawn (0 = old arcs), and the argon veil
        internal bool PatchShapes;   // warped, mixed-size surface patches: rocky and high-metal bodies
        public Color Region = Color.FromRgb(232, 150, 110);
        // Icy cracks (2026-12-19): CrackNet = share of thin smooth crack-network zones (dark ground), CrackLine = long straight fractures (pale ice), CrackWidth scale (0 = 1), Stain = brown stains along the fractures.
        public double CrackNet, CrackLine, CrackWidth, Stain;
        public Color CrackCol = Color.FromRgb(10, 10, 12), StainCol = Color.FromRgb(104, 72, 64);
        public bool NoFrost;   // the frost rule leaves this look alone
        public bool Pretinted;   // colours were taken from game shots already lit by a red or brown dwarf: the star tint is not applied again
        public bool GameLit;     // colours are the game's brightness as well (taken from a dimly lit body): the distance dimming is not applied either
        public Vector3D LightDir = new Vector3D(-0.55, 0.55, 0.63);   // view space; more frontal = softer terminator
    }

    // GPU landable rocky world (Shaders\LandableWorld.fx -> LandableWorld.ps). Same host-rectangle
    // pattern as the gas giant / thick-atmosphere shaders, and it shares their noise texture.
    public sealed class LandableWorldShaderEffect : ShaderEffect
    {
        private static readonly PixelShader _shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/Shaders/LandableWorld.ps", UriKind.Absolute),
        };

        public static readonly DependencyProperty InputProperty =
            RegisterPixelShaderSamplerProperty("Input", typeof(LandableWorldShaderEffect), 0);
        public static readonly DependencyProperty NoiseProperty =
            RegisterPixelShaderSamplerProperty("Noise", typeof(LandableWorldShaderEffect), 1);
        public static readonly DependencyProperty EvenProperty =
            RegisterPixelShaderSamplerProperty("Even", typeof(LandableWorldShaderEffect), 2);

        private static DependencyProperty Reg<T>(string name, int register, T def) =>
            DependencyProperty.Register(name, typeof(T), typeof(LandableWorldShaderEffect),
                new UIPropertyMetadata(def, PixelShaderConstantCallback(register)));

        public static readonly DependencyProperty TimeProperty      = Reg("Time", 0, 0.0);
        public static readonly DependencyProperty SeedProperty      = Reg("Seed", 1, 1.0);
        public static readonly DependencyProperty CenterProperty    = Reg("Center", 2, new Point(0.5, 0.5));
        public static readonly DependencyProperty RadiusProperty    = Reg("Radius", 3, new Point(0.25, 0.25));
        public static readonly DependencyProperty ColLightProperty  = Reg("ColLight", 4, new Point4D(1, 1, 1, 1));
        public static readonly DependencyProperty ColDarkProperty   = Reg("ColDark", 5, new Point4D(0, 0, 0, 1));
        public static readonly DependencyProperty ColAccentProperty = Reg("ColAccent", 6, new Point4D(1, 0, 0, 1));
        public static readonly DependencyProperty ColBrightProperty = Reg("ColBright", 7, new Point4D(1, 1, 1, 1));
        public static readonly DependencyProperty ColIceProperty    = Reg("ColIce", 8, new Point4D(1, 1, 1, 1));
        public static readonly DependencyProperty ColHotProperty    = Reg("ColHot", 9, new Point4D(1, 0.5, 0.2, 1));
        public static readonly DependencyProperty ContrastProperty  = Reg("Contrast", 10, 1.0);
        public static readonly DependencyProperty CraterAmtProperty = Reg("CraterAmt", 11, 0.6);
        public static readonly DependencyProperty RayAmtProperty    = Reg("RayAmt", 12, 0.3);
        public static readonly DependencyProperty RustAmtProperty   = Reg("RustAmt", 13, 0.3);
        public static readonly DependencyProperty BrightAmtProperty = Reg("BrightAmt", 14, 0.0);
        public static readonly DependencyProperty IceAmtProperty    = Reg("IceAmt", 15, 0.0);
        public static readonly DependencyProperty HotAmtProperty    = Reg("HotAmt", 16, 0.0);
        public static readonly DependencyProperty AtmGlowProperty   = Reg("AtmGlow", 17, 0.0);
        public static readonly DependencyProperty TiltProperty      = Reg("Tilt", 18, 0.0);
        public static readonly DependencyProperty PitchProperty     = Reg("Pitch", 19, 0.0);
        public static readonly DependencyProperty LightDirProperty  = Reg("LightDir", 20, new Vector3D(-0.55, 0.55, 0.63));
        public static readonly DependencyProperty MottleProperty    = Reg("Mottle", 21, 1.0);
        public static readonly DependencyProperty SpecAmtProperty   = Reg("SpecAmt", 22, 0.0);
        public static readonly DependencyProperty LineAmtProperty   = Reg("LineAmt", 23, 0.0);
        public static readonly DependencyProperty LineFineProperty  = Reg("LineFine", 24, 0.0);
        public static readonly DependencyProperty FlowProperty      = Reg("Flow", 25, 0.0);
        public static readonly DependencyProperty CrustProperty     = Reg("Crust", 26, new Point4D(0, 0, 0, 0));
        public static readonly DependencyProperty ColRegionProperty = Reg("ColRegion", 27, new Point4D(0.9, 0.6, 0.4, 1));
        public static readonly DependencyProperty CrackPProperty    = Reg("CrackP", 28, new Point4D(0, 0, 1, 0));
        public static readonly DependencyProperty ColCrackProperty  = Reg("ColCrack", 29, new Point4D(0.04, 0.04, 0.05, 1));
        public static readonly DependencyProperty ColStainProperty  = Reg("ColStain", 30, new Point4D(0.4, 0.28, 0.25, 1));
        public static readonly DependencyProperty CrackStyleProperty = Reg("CrackStyle", 31, 0.0);
        public static readonly DependencyProperty HazeProperty      = Reg("Haze", 32, 0.0);
        public static readonly DependencyProperty BranchProperty    = Reg("Branch", 33, 0.0);
        public static readonly DependencyProperty DriftProperty     = Reg("Drift", 34, 0.0);

        public LandableWorldShaderEffect()
        {
            PixelShader = _shader;
            UpdateShaderValue(InputProperty);
            SetValue(NoiseProperty, GasGiantShaderEffect.NoiseBrush);
            UpdateShaderValue(NoiseProperty);
            SetValue(EvenProperty, GasGiantShaderEffect.EvenNoiseBrush);
            UpdateShaderValue(EvenProperty);
            foreach (var p in new[]
            {
                TimeProperty, SeedProperty, CenterProperty, RadiusProperty, ColLightProperty, ColDarkProperty,
                ColAccentProperty, ColBrightProperty, ColIceProperty, ColHotProperty, ContrastProperty,
                CraterAmtProperty, RayAmtProperty, RustAmtProperty, BrightAmtProperty, IceAmtProperty,
                HotAmtProperty, AtmGlowProperty, TiltProperty, PitchProperty, LightDirProperty, MottleProperty, SpecAmtProperty, LineAmtProperty, LineFineProperty, FlowProperty,
                CrustProperty, ColRegionProperty, CrackPProperty, ColCrackProperty, ColStainProperty, CrackStyleProperty, HazeProperty, BranchProperty, DriftProperty,
            })
                UpdateShaderValue(p);
        }

        public static LandableWorldShaderEffect Create(LandableWorldLook look, Point center, Point radius)
        {
            static Point4D C(Color c) => new Point4D(c.R / 255.0, c.G / 255.0, c.B / 255.0, 1.0);
            var e = new LandableWorldShaderEffect();
            e.SetValue(SeedProperty, look.Seed);
            e.SetValue(CenterProperty, center);
            e.SetValue(RadiusProperty, radius);
            e.SetValue(ColLightProperty, C(look.Light));
            e.SetValue(ColDarkProperty, C(look.Dark));
            e.SetValue(ColAccentProperty, C(look.Accent));
            e.SetValue(ColBrightProperty, C(look.Bright));
            e.SetValue(ColIceProperty, C(look.Ice));
            e.SetValue(ColHotProperty, C(look.Hot));
            e.SetValue(ContrastProperty, look.Contrast);
            e.SetValue(CraterAmtProperty, look.CraterAmt);
            e.SetValue(RayAmtProperty, look.RayAmt);
            e.SetValue(RustAmtProperty, look.RustAmt);
            e.SetValue(BrightAmtProperty, look.BrightAmt);
            e.SetValue(IceAmtProperty, look.IceAmt);
            e.SetValue(HotAmtProperty, look.HotAmt);
            e.SetValue(AtmGlowProperty, look.AtmGlow);
            e.SetValue(TiltProperty, look.Tilt);
            e.SetValue(PitchProperty, look.Pitch);
            e.SetValue(MottleProperty, look.Mottle);
            e.SetValue(SpecAmtProperty, look.SpecAmt);
            e.SetValue(LineAmtProperty, look.LineAmt);
            e.SetValue(LineFineProperty, look.LineFine);
            e.SetValue(LightDirProperty, look.LightDir);
            e.SetValue(CrustProperty, new Point4D(look.Lineae, look.RegionAmt, look.Smooth, look.PatchShapes ? 1 : 0));
            e.SetValue(ColRegionProperty, C(look.Region));
            e.SetValue(CrackPProperty, new Point4D(look.CrackNet, look.CrackLine, look.CrackWidth > 0 ? look.CrackWidth : 1.0, look.Stain));
            e.SetValue(ColCrackProperty, C(look.CrackCol));
            e.SetValue(ColStainProperty, C(look.StainCol));
            e.SetValue(CrackStyleProperty, look.CrackStyle);
            e.SetValue(HazeProperty, look.Haze);
            e.SetValue(BranchProperty, look.Branch);
            e.SetValue(DriftProperty, look.Drift);
            return e;
        }
    }
}
