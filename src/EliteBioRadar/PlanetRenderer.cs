using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace EliteBioRadar
{
    // Procedural planet art — replaces the flat per-class PNG icons with a render generated
    // from each body's own real scan data, instead of one fixed image shared by every body
    // that scans the same class. Gas-giant family first (Sudarsky I-V, the "with X based
    // life" variants, Helium, Water Giant), including real ring geometry and ring-hotspot
    // glints — this is the full scene from the approved "Planet Render Concept" mockups, not
    // just the sphere.
    //
    // Every render is baked once per body into a cached RenderTargetBitmap and reused until
    // that body's detail object changes — never redrawn per frame — matching the "How this
    // maps to WPF" note carried through every one of those concepts. Two frames (slightly
    // different cloud-band phase) are cross-faded by MainWindow for the cloud-drift motion
    // the concepts had, without redrawing the actual bitmap every frame.
    public static class PlanetRenderer
    {
        private static readonly Dictionary<string, RenderTargetBitmap> _cache =
            new Dictionary<string, RenderTargetBitmap>(StringComparer.OrdinalIgnoreCase);

        public static bool IsGasGiantFamily(string? iconCode) =>
            iconCode != null && (iconCode.StartsWith("GG", StringComparison.Ordinal) || iconCode == "WTG");

        public static void ClearCache() => _cache.Clear();

        // Split into a static layer (rings, sphere base, limb darkening, ring front-sliver,
        // atmosphere glow — none of it depends on cloud phase) and a separate cloud-band-only
        // layer (the only thing that's actually supposed to move). The single-bake version
        // this replaced cross-faded the WHOLE scene via opacity — since every static element is
        // pixel-IDENTICAL between frame A and frame B, stacking two semi-transparent copies of
        // the same content doesn't reproduce the same look as one opaque layer (alpha
        // compositing math), so the rings/glow/limb all visibly "breathed" over the animation
        // cycle even though nothing about them ever changed. Only the cloud layer cross-fades
        // now; everything else renders once and sits still.
        public static (BitmapSource baseLayer, BitmapSource cloudA, BitmapSource cloudB, BitmapSource topLayer) GetGasGiantLayers(
            BodyScanDetail detail, string iconCode, int width = 620, int height = 460)
        {
            var baseKey = detail.BodyName + "|scene|" + iconCode + "|" + width + "x" + height;
            if (!_cache.TryGetValue(baseKey + "|base", out var baseLayer)) { baseLayer = RenderGasGiantBase(detail, iconCode, width, height); _cache[baseKey + "|base"] = baseLayer; }
            // Cloud phase — was a single 1.1 shift, barely moving the band sine arguments frame
            // to frame, which is why the drift read as a faint pulse instead of visible motion.
            // Pi (~3.14) puts the wobble/band sine terms at the opposite point in their own
            // cycle from frame A — the largest possible frame-to-frame difference the same
            // 2-frame cross-fade technique can produce. Revert to 1.1 (paired with the 9s
            // duration in MainWindow.xaml.cs) for the original subtle drift.
            if (!_cache.TryGetValue(baseKey + "|cloudA", out var cloudA)) { cloudA = RenderGasGiantClouds(detail, iconCode, width, height, 0); _cache[baseKey + "|cloudA"] = cloudA; }
            if (!_cache.TryGetValue(baseKey + "|cloudB", out var cloudB)) { cloudB = RenderGasGiantClouds(detail, iconCode, width, height, Math.PI); _cache[baseKey + "|cloudB"] = cloudB; }
            if (!_cache.TryGetValue(baseKey + "|top", out var topLayer)) { topLayer = RenderGasGiantTop(detail, iconCode, width, height); _cache[baseKey + "|top"] = topLayer; }
            return (baseLayer, cloudA, cloudB, topLayer);
        }

        // ---- GPU shader path (GasGiantShaderEffect). The shader draws the sphere itself, so the
        // static layers around it are just the ring back-pass and the front-sliver/atmosphere
        // layer WITHOUT the CPU limb darkening (the shader does its own). ----
        public static (BitmapSource? ringBack, BitmapSource top) GetGasGiantShaderStaticLayers(
            BodyScanDetail detail, string iconCode, int width, int height, bool shaderRings = false)
        {
            var baseKey = detail.BodyName + "|ggshader" + (shaderRings ? "R" : "") + "|" + iconCode + "|" + width + "x" + height;
            // With shader rings the ring back-pass and front sliver both come from RingShaderEffect, so only the glow stays here.
            RenderTargetBitmap? ring = null;
            if (!shaderRings && !_cache.TryGetValue(baseKey + "|ring", out ring)) { ring = RenderGasGiantBase(detail, iconCode, width, height, includeSphere: false); _cache[baseKey + "|ring"] = ring; }
            if (!_cache.TryGetValue(baseKey + "|top", out var top)) { top = RenderGasGiantTop(detail, iconCode, width, height, includeLimb: false, includeRings: !shaderRings); _cache[baseKey + "|top"] = top; }
            return (ring, top);
        }

        // Sphere center/radius in scene pixels (same geometry the CPU layers use).
        public static (double cx, double cy, double sphereR) GetGasGiantSphere(BodyScanDetail detail, int width, int height)
        {
            var (cx, cy, R, rings) = ComputeGeometry(detail, width, height);
            return (cx, cy, rings.Count > 0 ? R * 0.85 : R);
        }

        // Ring shader inputs (RingShaderEffect): planet centre/radius plus up to three bands in scene pixels.
        // A terrain planet's drawn sphere is the full R from GetTerrainGeometry (a gas giant's is 0.85 R), so its bands are measured against that radius; before, they were measured
        // against the gas giant's smaller one, which put the inner edge inside the planet disc (ring drawn over the planet, hardly any gap).
        internal static (double cx, double cy, double sphereR, List<RingBand> bands) GetRingShaderGeometry(BodyScanDetail detail, int width, int height, bool terrain = false)
        {
            if (terrain)
            {
                var (tcx, tcy, tR) = GetTerrainGeometry(width, height, detail);
                double minPx = tR * 1.3, maxPx = Math.Min(width, height) * 0.46;
                var real = detail.Rings.Where(r => r.OuterRad > 0 && r.InnerRad > 0).ToList();
                if (detail.Radius > 0 && real.Count > 0)
                {
                    minPx = Math.Max(real.Min(r => r.InnerRad / detail.Radius) * tR, 1.3 * tR);
                    maxPx = Math.Min(real.Max(r => r.OuterRad / detail.Radius) * tR, maxPx);
                }
                return (tcx, tcy, tR, ComputeRingBands(detail, minPx, Math.Max(maxPx, minPx + tR * 0.3)));
            }
            var (cx, cy, R, rings) = ComputeGeometry(detail, width, height);
            return (cx, cy, rings.Count > 0 ? R * 0.85 : R, rings);
        }

        // string.GetHashCode is randomized per process in .NET, which would give a body a
        // different seed (and so a different look) every launch.
        // A second scramble of the name hash. StableHash barely changes its middle bits between names that differ only in the last character, so sibling moons
        // ("7 b" to "7 e") all drew the same look. Use this wherever a choice should differ between siblings.
        private static int Mix(int hash)
        {
            unchecked
            {
                uint x = (uint)hash;
                x ^= x >> 16; x *= 0x85ebca6b; x ^= x >> 13; x *= 0xc2b2ae35; x ^= x >> 16;
                return (int)(x & 0x7FFFFFFF);
            }
        }

        internal static int StableHash(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char c in s ?? "") h = (h ^ c) * 16777619;
                return (int)(h & 0x7FFFFFFF);
            }
        }

        // ---- GPU landable worlds (Shaders\LandableWorld.fx) ----
        // Classes the landable-world shader has a look for. Used for non-landable bodies that no atmosphere shader covers (airless, or Metal-rich).
        public static bool HasLandableShader(string iconCode) =>
            iconCode == "HMC" || iconCode == "ICY" || iconCode == "RBD" || iconCode == "MRB" || iconCode == "RIB";

        public static bool IsLandableWorld(BodyScanDetail detail, string iconCode) =>
            HasLandableShader(iconCode) && detail.Landable;

        // Calibrated against five real landable HMC screenshots (matched to their journal scans).
        // All five carry the same composition (iron ~22%, nickel ~17%, sulphur ~16%) yet look
        // completely different, so colour comes from five curated looks. Which look a body gets is a
        // best guess from temperature (the hottest is dark rust with glowing flecks, mid-heat bodies
        // are grey/beige, the cold ammonia ones are grey-green or salmon) and then a stable hash of
        // the name picks within that group - treat the temperature mapping as a hypothesis to refine
        // as more bodies come in.
        // Starlight tint. In game the surface colour looks like albedo x the star's light colour: one Metal-rich class was brick red under an M0 star and
        // blue-grey under a B7 star. The colour of a blackbody at the star's temperature is raised to 1.2 and scaled to keep the overall brightness. Only
        // stars hot enough to matter (A, B, O) are applied to the existing looks, since those were tuned from bodies of F, G, K and M stars.
        // Hot B and O stars only (10000 K and up). Two bodies of the same A5 star (8642 K) at Qiedea JC-U d3-1 looked different: A 1 neutral dark grey and A 2 a warm
        // cream-tan, so A stars are not tinted; the four bodies of the B7 star (16430 K) were all blue-grey.
        public const double StarTintMinK = 10000;
        // Rings are tinted from A stars up: the rocky rings of Qiedea JC-U d3-1 A 3 (A5 star) read cream-white and tan in game, lighter than their class colours.
        public const double RingTintMinK = 8000;   // an A9 (7712 K, Qiedea OS-T d3-2) had plain brown-tan rings
        // The coolest stars (L dwarfs, about 1500 K): the body is lit almost purely red and reads monochrome red-pink (real: Qiedea TU-M c8-0 B 1, an L6 star at 1521 K, 6 ls away).
        public const double LowStarTintMaxK = 2000;   // 2027-01-01: was 1990; the L dwarf C of Scheau Phoe RB-K b1-0 (1995 K) lit its planets deep maroon. 2026-11-26: was 1950; Qiedea GD-D a53-0 A (L0, 1967 K) lights its planets pink-red in person (A 4: dark maroon), and the app drew them grey. 2026-11-23: was 2100; Qiedea QJ-F a38-0 3 (M9, 2008 K) was plain white snow in game, while the L1 dwarfs at 1866 and 1879 K did tint pink-red. Before that 2400 (1800 before that): the L1 dwarfs of Qiedea DL-N c7-0 (1866 K) and ES-P c7-2 (1879 K) tint their bodies pink-red, but the very cool M dwarfs of YT-D b17-0 (2262 K) and SS-F b16-0 (2233 K) lit white icy bodies plain white in game

        public static (double r, double g, double b) StarLightTint(double kelvin)
        {
            if (kelvin <= 0) return (1, 1, 1);
            double t = Math.Clamp(kelvin, 1000, 40000) / 100.0;
            double r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
            double g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
            double b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
            if (kelvin < 3000) { g = Math.Max(g, 0.45 * 255); b = Math.Max(b, 0.50 * 255); }   // a real red star is not pure red in game: a floor keeps the pink
            r = Math.Pow(Math.Clamp(r, 0, 255) / 255.0, 1.2); g = Math.Pow(Math.Clamp(g, 0, 255) / 255.0, 1.2); b = Math.Pow(Math.Clamp(b, 0, 255) / 255.0, 1.2);
            double lum = 0.30 * r + 0.59 * g + 0.11 * b;
            return (Math.Min(r / lum, 1.5), Math.Min(g / lum, 1.5), Math.Min(b / lum, 1.5));
        }

        private static Color Tinted(Color c, (double r, double g, double b) k) => Color.FromRgb(
            (byte)Math.Clamp(c.R * k.r, 0, 255), (byte)Math.Clamp(c.G * k.g, 0, 255), (byte)Math.Clamp(c.B * k.b, 0, 255));

        // Around an L dwarf the light falls off visibly with distance: at Qiedea TU-M c8-0 the bodies went from a light red-pink (6 light-seconds from the L6)
        // to red-pink (17) to a deep dark red (23). Brightness is scaled by the square root of (reference distance / distance), floored, for bodies whose
        // orbit round the star is known (a pair on a barycentre reports only its own tiny orbit, so it is left alone).
        private const double RedDwarfReferenceDistM = 1.86e9;
        private static void ApplyRedDwarfDistance(LandableWorldLook l, double starK, double starDistM)
        {
            if (!(starK > 0 && starK < LowStarTintMaxK) || starDistM < 3e8) return;
            double k = Math.Clamp(Math.Sqrt(RedDwarfReferenceDistM / starDistM), 0.6, 1.0);   // floor raised from 0.45: the icy bodies of the L6 dwarf in Qiedea DL-N c7-0 C (2e11 to 8e11 m out) were mostly brighter in game than the old floor
            (double, double, double) m = (k, k, k);
            l.Light = Tinted(l.Light, m); l.Dark = Tinted(l.Dark, m); l.Accent = Tinted(l.Accent, m); l.Bright = Tinted(l.Bright, m);
        }

        // Far from its star a body is simply dimmer. Real: the five planets of the K0 star Qiedea FW-L c8-0 (flux 0.011 down to 0.0017 Earth-Sun units):
        // the nearest read a normal grey, the next a dim slate, the next two almost black, the farthest a dark grey even though it is an icy body. The
        // brightness goes with the square root of the flux (the same shape the L-dwarf rule above uses), from 0.011 down, floored at 0.3. Not for
        // L dwarfs, which have their own rule.
        // starFlux here is relative to the full-brightness level of the lighting star (1 = full), see EliteWatcherService.PrimaryStarFlux.
        private static void ApplyStarFlux(LandableWorldLook l, double starK, double flux)
        {
            if (flux <= 0 || l.GameLit) return;
            double k = Math.Clamp(Math.Sqrt(flux), 0.2, 1.0);
            if (k >= 0.999) return;
            (double, double, double) m = (k, k, k);
            l.Light = Tinted(l.Light, m); l.Dark = Tinted(l.Dark, m); l.Accent = Tinted(l.Accent, m); l.Bright = Tinted(l.Bright, m); l.Ice = Tinted(l.Ice, m);
            if (l.RegionAmt > 0) l.Region = Tinted(l.Region, m);
        }

        // Atmosphere worlds around an L dwarf are lit red too (real: the thick-atmosphere icy bodies B 1 and B 2 of the L1 dwarf B in Qiedea DL-N c7-0 were rose-pink).
        public static void ApplyAtmoStarTint(AtmoWorldLook l, double starK)
        {
            // The warm ivory ice shell came from M and K dwarf systems (CLOSE under stars up to 4300 K); under hot stars it was WRONG and the cool grey-white shell with cyclones matched
            // (real: Eafots QR-N d6-5 5, G star 6002 K; Qiedea SA-U d4-21 4 a, 5837 K), so from 5000 K up the same shell is drawn cool grey-white (cyclones, cracks and flecks as before).
            if (starK >= 5000 && l.Surf0 == Color.FromRgb(206, 208, 198) && l.Surf1 == Color.FromRgb(232, 234, 224))
            {
                l.Surf0 = Color.FromRgb(196, 204, 206); l.Surf1 = Color.FromRgb(226, 232, 234); l.Haze = Color.FromRgb(206, 216, 220); l.Glow = Color.FromRgb(132, 150, 190);
            }
            if (!(starK > 0 && starK < LowStarTintMaxK)) return;
            var k = StarLightTint(starK);
            l.Surf0 = Tinted(l.Surf0, k); l.Surf1 = Tinted(l.Surf1, k); l.Haze = Tinted(l.Haze, k); l.Cloud = Tinted(l.Cloud, k); l.Cap = Tinted(l.Cap, k); l.Glow = Tinted(l.Glow, k);
        }

        // Atmosphere worlds are dimmed by the same relative-flux rule as the landable worlds, with a lower floor: Qiedea DL-N c7-0 B 8 (a neon-rich icy world
        // 7 AU from the L1 dwarf B, 315 AU from the M0 primary A) was almost black in game, with only a faint sliver lit on the A side, while the app drew it
        // fully lit. (Two stars lighting it from opposite sides is not modelled: one light, from the star that gives the most.)
        // 2026-12-20, from 183 game / app pairs: the atmosphere worlds the app draws are a median 1.32 times brighter than the game's (56 bodies). Surface, haze, cloud and cap colours
        // are dimmed to AtmoDim of that; the limb glow is left alone (it was already too faint). Done on purpose although it moves the 25 RIGHT atmosphere bodies (user, 2026-12-20): revert AtmoDim to 1.0 if it makes things worse.
        private const double AtmoDim = 0.8;
        public static void ApplyAtmoStarFlux(AtmoWorldLook l, double flux)
        {
            double k = flux > 0 ? Math.Clamp(Math.Sqrt(flux), 0.12, 1.0) : 1.0;
            (double, double, double) d = (AtmoDim, AtmoDim, AtmoDim);
            l.Surf0 = Tinted(l.Surf0, d); l.Surf1 = Tinted(l.Surf1, d); l.Haze = Tinted(l.Haze, d); l.Cloud = Tinted(l.Cloud, d); l.Cap = Tinted(l.Cap, d);
            if (k >= 0.999) return;
            (double, double, double) m = (k, k, k);
            l.Surf0 = Tinted(l.Surf0, m); l.Surf1 = Tinted(l.Surf1, m); l.Haze = Tinted(l.Haze, m); l.Cloud = Tinted(l.Cloud, m); l.Cap = Tinted(l.Cap, m); l.Glow = Tinted(l.Glow, m);
        }

        // Gas giants are otherwise neither tinted nor dimmed, but round an L, T or Y dwarf they take its light: Qiedea IG-R a45-0 10 (Class I, 8 K, 0.006 of full light from the
        // L dwarf) was a dark maroon-brown with faint lighter bands in game, where the app drew its bright lilac very-cold look. The lilac is replaced by a neutral grey (the red
        // light leaves no blue to show), then tinted, then dimmed with a higher floor (0.5) than the terrain bodies. One real body so far.
        public static void ApplyGasGiantRedDwarfLight(GasGiantLook g, BodyScanDetail d, string iconCode, double starK, double flux)
        {
            if (!(starK > 0 && starK < LowStarTintMaxK)) return;
            Color rgb(int r, int gr, int b) => Color.FromRgb((byte)r, (byte)gr, (byte)b);
            bool veryColdGG1 = iconCode == "GG1" && d.SurfaceTemperature > 0 && d.SurfaceTemperature < 60;
            // 2026-11-26: two more very cold Class I giants, neither of them dark. Qiedea XV-G a51-1 3 (28 K, L3 1749 K, 0.6 of full light) was a purple-mauve, about (91, 51, 85), with
            // faint orange streaks: the lilac look under a muted red light. Qiedea BC-F a52-1 3 (5 K, T4 1050 K, 0.002 of full light) was a pale pink-lilac with white streaky bands,
            // about (175, 138, 149). So neither is dimmed by distance; IG-R a45-0 10 (dark maroon-brown) keeps the rule below.
            if (veryColdGG1 && d.BodyName != "Qiedea IG-R a45-0 10")
            {
                if (starK >= 700 && starK < 1300)   // T dwarf
                {
                    g.C0 = rgb(150, 112, 124); g.C1 = rgb(172, 134, 146); g.C2 = rgb(200, 168, 178); g.C3 = rgb(226, 204, 212); g.Band4 = rgb(132, 96, 108); g.Glow = rgb(200, 170, 182);
                }
                else
                {
                    // the old lilac base (very cold Class I is deep blue under an ordinary star now), which the L-dwarf light turns purple-mauve
                    g.C0 = rgb(0x60, 0x50, 0x80); g.C1 = rgb(0x80, 0x6c, 0xa0); g.C2 = rgb(0xb0, 0x9c, 0xc4); g.C3 = rgb(0xd0, 0xbe, 0xd8); g.Band4 = rgb(0x4c, 0x3e, 0x6c); g.Glow = rgb(0xa8, 0x98, 0xc0);
                    (double, double, double) lm = (0.74, 0.48, 0.56);
                    g.C0 = Tinted(g.C0, lm); g.C1 = Tinted(g.C1, lm); g.C2 = Tinted(g.C2, lm); g.C3 = Tinted(g.C3, lm); g.Band4 = Tinted(g.Band4, lm); g.Glow = Tinted(g.Glow, lm);
                }
                return;
            }
            if (veryColdGG1)
            {
                g.C0 = rgb(80, 74, 74); g.C1 = rgb(104, 98, 98); g.C2 = rgb(130, 122, 120); g.C3 = rgb(146, 138, 136); g.Band4 = rgb(66, 60, 60); g.Glow = rgb(130, 122, 120);
            }
            var k = StarLightTint(starK);
            double dim = flux > 0 ? Math.Clamp(Math.Sqrt(flux), 0.5, 1.0) : 1.0;
            (double, double, double) m = (k.r * dim, k.g * dim, k.b * dim);
            g.C0 = Tinted(g.C0, m); g.C1 = Tinted(g.C1, m); g.C2 = Tinted(g.C2, m); g.C3 = Tinted(g.C3, m); g.Band4 = Tinted(g.Band4, m); g.Glow = Tinted(g.Glow, m);
        }

        // Rim glow of a landable body's thin atmosphere (2026-12-05): the game barely shows one below about 1 kPa and a faint one below 10 kPa, where the app drew a strong
        // blue rim on every body with any atmosphere (real: Eafots SO-Q b32-3 3 and 4, 165-259 Pa; TO-Q b32-2 2-5, 1-51 Pa; RT-Q b32-3 2, 5.6 kPa, "a bit bright, but I like
        // seeing it"). Bodies marked right before the change keep the full glow.
        private static readonly HashSet<string> ThinGlowOld = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Emptied 2026-12-05 on the owner's say-so: the 30 bodies marked right before the change are softened too (they had wanted a little more glow, some were invisible).
        };
        private static double ThinAtmGlow(BodyScanDetail d, double full)
        {
            double p = d.SurfacePressure;
            if (p <= 0) return 0.0;
            if (ThinGlowOld.Contains(d.BodyName ?? "")) return full;
            return p < 1000 ? full * 0.3 : p < 10000 ? full * 0.6 : full;
        }

        private static void ApplyStarTint(LandableWorldLook l, double starK)
        {
            if (l.Pretinted) return;
            if (starK < StarTintMinK && !(starK > 0 && starK < LowStarTintMaxK)) return;
            var k = StarLightTint(starK);
            l.Light = Tinted(l.Light, k); l.Dark = Tinted(l.Dark, k); l.Accent = Tinted(l.Accent, k); l.Bright = Tinted(l.Bright, k); l.Ice = Tinted(l.Ice, k);
            if (l.RegionAmt > 0) l.Region = Tinted(l.Region, k);
        }

        // T Tauri light: pale ice reads lilac-pink and dark ground dark mauve under a TTS star in game (real: Eafots EM-D b26-1 A 4, 2051 K, pale pink ice with blue veins; A 3 dark mauve),
        // where the same temperature on an ordinary M dwarf gives plain white. So the star type, not just the temperature, picks the tint. One system so far (Eafots PT-Y b28-0 is the next to check).
        private static readonly (double r, double g, double b) TtsTint = (0.88, 0.70, 0.84);
        public static void ApplyAtmoTtsLight(AtmoWorldLook l, BodyScanDetail d, double starK)
        {
            if (!d.LitByTts || starK < LowStarTintMaxK) return;
            l.Surf0 = Tinted(l.Surf0, TtsTint); l.Surf1 = Tinted(l.Surf1, TtsTint); l.Haze = Tinted(l.Haze, TtsTint); l.Cloud = Tinted(l.Cloud, TtsTint); l.Cap = Tinted(l.Cap, TtsTint);
        }

        private const double PatchSoft = 0.7;

        // 2026-12-27, from the 54 icy bodies with a game shot: the less light a body gets, the more often it is dark (every one of the 10 below 0.3 of full light,
        // about 4 in 10 up to 2, 2 in 9 up to 10, 1 in 10 above), and the light ones read about 180 where the app drew about 235. Which body of a band is dark does
        // not show in the scan, so the name picks. Dark colours are the game's own (grey, slate, plum, brown), so no further tint or dimming goes on them.
        private const string DarkIceFrom = "2026-12-27T20:30";
        // 2026-12-28, measured on 82 icy game shots: what makes one dark is an atmosphere together with weak light (under 0.75 of full), not weak light alone. Airless icy bodies
        // were light in 20 of 23 shots, so most of the dark looks the picker gives them are lifted too.
        private const string IceAirRuleFrom = "2026-12-29T00:00";
        private static void AddDarkIce(LandableWorldLook l, BodyScanDetail detail, double starK, double flux)
        {
            if (l.GameLit || (starK > 0 && starK < LowStarTintMaxK) || ConfirmedLooks.RightBefore(detail.BodyName, IceAirRuleFrom)) return;
            double lum = (l.Light.R * 3 + l.Light.G * 6 + l.Light.B) / 10.0;
            bool air = !string.IsNullOrEmpty(detail.AtmosphereType) && !detail.AtmosphereType.Equals("None", StringComparison.OrdinalIgnoreCase);
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            uint h = (uint)Mix(StableHash(detail.BodyName + "#dark"));
            int share = !air ? 10 : flux > 0 && flux < 0.75 ? 90 : 12;
            bool dark = h % 100 < share;
            if (lum < 100)
            {   // already a dark look: kept, except on an airless body not picked to be dark
                if (dark) return;
                if (air)
                {   // Well lit (2026-12-29, CF-U b9-0 3 a: 5 times full light, 482 Pa, pale blue-grey in game, drawn dark brown): pale ice. Judged bodies keep their look.
                    if (!(flux >= 0.75) || ConfirmedLooks.JudgedBefore(detail.BodyName, WellLitFrom)) return;
                    (l.Light, l.Dark, l.Bright) = (rgb(188, 194, 200), rgb(150, 158, 168), rgb(218, 222, 226));
                    l.Accent = rgb(124, 132, 142); l.Ice = l.Accent; l.StainCol = l.Accent; l.RegionAmt = 0; l.CrackNet = 0; l.RustAmt = 0.2; l.Contrast = 0.4; l.Smooth = 0.5; l.BrightAmt = 0.55;
                    SetDriftIce(l, detail);
                    return;
                }
                double up = Math.Min(3.2, 170.0 / Math.Max(lum, 1));
                (double, double, double) k = (up, up, up);
                l.Light = Tinted(l.Light, k); l.Dark = Tinted(l.Dark, k); l.Accent = Tinted(l.Accent, k); l.Bright = Tinted(l.Bright, k); l.Ice = Tinted(l.Ice, k); l.StainCol = Tinted(l.StainCol, k);
                if (l.RegionAmt > 0) l.Region = Tinted(l.Region, k);
                return;
            }
            if (!dark)
            {
                if (!air || lum < 150) return;
                (double, double, double) m = (0.8, 0.8, 0.8);
                l.Light = Tinted(l.Light, m); l.Dark = Tinted(l.Dark, m); l.Accent = Tinted(l.Accent, m); l.Bright = Tinted(l.Bright, m); l.Ice = Tinted(l.Ice, m);
                if (l.RegionAmt > 0) l.Region = Tinted(l.Region, m);
                return;
            }
            SetDarkIceTone(l, h, flux);
        }

        private static void SetDarkIceTone(LandableWorldLook l, uint h, double flux)
        {
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            int tone = (int)((h >> 8) % 20);
            (l.Light, l.Dark, l.Bright) = tone < 7 ? (rgb(74, 73, 74), rgb(42, 41, 43), rgb(130, 130, 132))      // neutral charcoal
                                        : tone < 11 ? (rgb(70, 80, 90), rgb(42, 49, 58), rgb(122, 134, 146))    // slate blue
                                        : tone < 17 ? (rgb(82, 66, 72), rgb(50, 39, 46), rgb(136, 116, 122))    // plum
                                        : (rgb(88, 74, 62), rgb(54, 45, 38), rgb(142, 126, 110));               // brown
            if (flux > 0 && flux < 0.3) { (double, double, double) m = (0.7, 0.7, 0.7); l.Light = Tinted(l.Light, m); l.Dark = Tinted(l.Dark, m); l.Bright = Tinted(l.Bright, m); }
            l.Accent = Tinted(l.Dark, (0.65, 0.65, 0.65)); l.Ice = l.Accent; l.CrackCol = Color.FromRgb(14, 13, 14); l.StainCol = l.Accent; l.Region = l.Bright; l.RegionAmt = 0;
            l.Contrast = 0.55; l.Smooth = 0.3; l.RustAmt = 0.25; l.BrightAmt = 0.4; l.Lineae *= 0.4; l.SpecAmt = Math.Min(l.SpecAmt, 0.25);
            if ((h >> 16) % 3 == 0) { l.RayAmt = Math.Max(l.RayAmt, 0.75); l.CraterAmt = Math.Max(l.CraterAmt, 0.4); }   // pale ray craters show up well on several of the dark ones
            l.GameLit = true;
        }

        // Grey drift ice (2026-12-29, the user's pick B after CF-U b9-0 3 a), for planets still to be found: about a third of the light icy looks without patches, and every
        // well-lit moon the dark-ice rule turns pale. About half of them carry two great ray craters.
        private const string DriftFrom = "2026-12-29T19:56";
        private static void SetDriftIce(LandableWorldLook l, BodyScanDetail detail)
        {
            var ice = l.Light;
            l.Light = Tinted(ice, (0.66, 0.68, 0.70)); l.Dark = Tinted(ice, (0.57, 0.59, 0.61)); l.Bright = Tinted(ice, (0.92, 0.94, 0.94));   // from the ice tone, so star tint and dimming carry over
            l.Drift = (uint)Mix(StableHash(detail.BodyName + "#greatrays")) % 2 == 0 ? 2 : 1;
            l.Lineae = 0; l.LineAmt = 0; l.CrackNet = 0; l.CrackLine = 0; l.RustAmt = 0; l.Stain = 0; l.BrightAmt = 0; l.RayAmt = 0; l.IceAmt = 0; l.RegionAmt = 0;
            l.SpecAmt = Math.Min(l.SpecAmt, 0.25);
        }

        private static void AddDriftIce(LandableWorldLook l, BodyScanDetail detail)
        {
            if (l.GameLit || l.Drift > 0 || l.RegionAmt > 0 || ConfirmedLooks.JudgedBefore(detail.BodyName, DriftFrom)) return;
            if ((l.Light.R * 3 + l.Light.G * 6 + l.Light.B) / 10.0 < 120) return;
            if ((uint)Mix(StableHash(detail.BodyName + "#drift")) % 100 < 35) SetDriftIce(l, detail);
        }

        // Branching patches (2026-12-29, the user's pick from three mock-ups, after FL-S b10-1 3). A design for planets still to be found: a body already judged keeps the look it was judged with.
        // Every light icy look that had the old solid patches takes it, and about a third of the other light ones, by name.
        private const string BranchFrom = "2026-12-29T19:30";
        private const string WellLitFrom = "2026-12-29T19:51";
        private static void AddBranchingPatches(LandableWorldLook l, BodyScanDetail detail)
        {
            if (l.GameLit || l.Drift > 0 || ConfirmedLooks.JudgedBefore(detail.BodyName, BranchFrom)) return;
            if ((l.Light.R * 3 + l.Light.G * 6 + l.Light.B) / 10.0 < 120) return;
            if (l.RegionAmt <= 0)
            {
                if ((uint)Mix(StableHash(detail.BodyName + "#branch")) % 100 >= 35) return;
                l.Region = Tinted(l.Light, (0.90, 0.72, 0.53));   // from the ice tone, so star tint and dimming carry over
            }
            l.Branch = 1.0; l.RegionAmt = 0;
            l.Lineae = 0; l.LineAmt = 0; l.CrackNet = 0; l.CrackLine = 0; l.RustAmt = 0; l.Stain = 0;   // the game shot had no scratches or cracks
            l.BrightAmt *= 0.4;
        }

        // 2026-12-27, from the user's verdict batch. Bodies marked RIGHT before the change keep the look they were marked with.
        private const string NewLooksFrom = "2026-12-27T21:00";
        private static void AddCrackStyleAndHaze(LandableWorldLook l, BodyScanDetail detail, string iconCode)
        {
            if (ConfirmedLooks.RightBefore(detail.BodyName, NewLooksFrom)) return;
            // Icy cracks: the three styles the user picked, one per body by name (nothing in the scan says which a planet has).
            if (iconCode is "ICY" or "RIB" && (l.LineAmt > 0 || l.CrackLine > 0))
            {
                l.CrackStyle = 1 + Mix(StableHash(detail.BodyName + "#cracks")) % 3;
                if (l.CrackStyle == 3) { l.RayAmt = Math.Max(l.RayAmt, 0.75); l.CraterAmt = Math.Max(l.CraterAmt, 0.4); }
            }
            // Argon air greys rocky, high-metal and rocky-ice ground from space, more as it thickens (seen at 0.4 to 3.5 kPa).
            if (iconCode is "HMC" or "RBD" or "RIB" && detail.Landable && detail.SurfacePressure > 0
                && string.Equals(detail.AtmosphereType, "Argon", StringComparison.OrdinalIgnoreCase))
                l.Haze = Math.Clamp(0.75 + 0.15 * Math.Log10(detail.SurfacePressure / 400.0), 0.5, 0.9);
        }

        // Ground under a warm L dwarf is deep maroon in game whatever its class (Scheau Phoe RB-K b1-0 C 1, C 3 and C 4): the star tint at a little over half
        // brightness, icy ground redder still. Rocky ice has had a version of this since Hypoae Ain ZO-V b29-2 B 1. A body marked RIGHT keeps its look.
        private const string MaroonFrom = "2027-01-02T03:00";
        private const double MaroonMinK = 1900;   // the shots behind this are of 1979 and 1995 K stars; cooler L dwarfs keep the looks tuned from their own shots
        private static void AddMaroonLight(LandableWorldLook l, BodyScanDetail detail, string iconCode, double starK)
        {
            if (l.GameLit || ConfirmedLooks.RightBefore(detail.BodyName, MaroonFrom)) return;
            ApplyStarTint(l, starK);   // does nothing to a look that already carries the red light
            // To a set brightness, not a share of the starting colour: the shots read about the same whatever the ground (a pale pick was drawn twice too bright).
            double k = Math.Min(1.0, 66.0 / Math.Max(1, (l.Light.R * 3 + l.Light.G * 6 + l.Light.B) / 10.0));
            if (starK < 1300) k *= 0.8;   // the T dwarf shots are dimmer still
            (double, double, double) m = iconCode == "ICY" ? (k, k * 0.77, k * 0.77) : (k, k, k);
            l.Light = Tinted(l.Light, m); l.Dark = Tinted(l.Dark, m); l.Accent = Tinted(l.Accent, m); l.Bright = Tinted(l.Bright, m); l.Ice = Tinted(l.Ice, m);
            if (l.RegionAmt > 0) l.Region = Tinted(l.Region, m);
            l.Pretinted = true;
        }

        // The look for a landable-world body, tinted by the colour of its star when the star is hot (see StarLightTint).
        public static LandableWorldLook GetLandableWorldLook(BodyScanDetail detail, string iconCode = "HMC", double starK = 0, double starDistM = 0, double starFlux = 0)
        {
            var look = GetLandableWorldLookCore(detail, iconCode, starK);
            look.PatchShapes = iconCode is "HMC" or "RBD";
            // Rocky ice round an L dwarf: Hypoae Ain ZO-V b29-2 B 1 (L6, 123 K, thin argon) was a deep maroon-red in person, about half the brightness the tinted look gave.
            if (iconCode == "RIB" && starK >= 1300 && starK < LowStarTintMaxK)
            {
                ApplyStarTint(look, starK);
                (double, double, double) half = (0.5, 0.5, 0.5);
                look.Light = Tinted(look.Light, half); look.Dark = Tinted(look.Dark, half); look.Accent = Tinted(look.Accent, half); look.Bright = Tinted(look.Bright, half);
                look.Pretinted = true;
            }
            // 2026-12-20: the app's rocky and high-metal ground varies about twice as much as the game's at the patch scale and finer (16 bodies: 0.094 against 0.044), and the user
            // marked "patches", "surface detail" and the grey patchwork on dozens of them. Contrast goes to PatchSoft of its value and the pale and rust patches to half-way back to full.
            // Done on purpose although it moves bodies marked RIGHT: set PatchSoft to 1.0 to revert.
            if (iconCode is "HMC" or "RBD" && detail.Landable)
            {
                look.Contrast *= PatchSoft; look.BrightAmt *= 0.5 + 0.5 * PatchSoft; look.RustAmt *= 0.5 + 0.5 * PatchSoft;
            }
            if (iconCode == "HMC") AddMutedHotMetal(look, detail, starK);
            ApplySeenLook(look, detail.BodyName);
            if (iconCode == "HMC" && !ConfirmedLooks.JudgedBefore(detail.BodyName, StudyFrom)) LeanBrown(look, detail);
            bool coolStar = starK >= MaroonMinK && starK < LowStarTintMaxK;
            // A T dwarf close by lights high-metal ground the same dim maroon (Scheau Phoe AO-G b3-1 B 1 to B 3, OV-L b0 B 1 and B 2).
            bool closeDwarf = iconCode == "HMC" && starK >= 1200 && starK < 1300 && starFlux >= 1000;
            if (closeDwarf || (coolStar && iconCode is "HMC" or "RBD" or "ICY")) AddMaroonLight(look, detail, iconCode, starK);
            ApplyStarTint(look, starK);
            if (detail.LitByTts && starK >= LowStarTintMaxK && !look.GameLit)
            {
                look.Light = Tinted(look.Light, TtsTint); look.Dark = Tinted(look.Dark, TtsTint); look.Accent = Tinted(look.Accent, TtsTint); look.Bright = Tinted(look.Bright, TtsTint); look.Ice = Tinted(look.Ice, TtsTint);
                if (look.RegionAmt > 0) look.Region = Tinted(look.Region, TtsTint);
            }
            // (the old L-dwarf distance rule is replaced by the relative-flux rule below, which covers every star)
            ApplyStarFlux(look, starK, starFlux);
            if (iconCode == "ICY") AddIcyCracks(look, detail, starK);   // after the dimming: the tone it sorts on is the one that is drawn
            AddCrackStyleAndHaze(look, detail, iconCode);
            bool studyIce = iconCode == "ICY" && !ConfirmedLooks.JudgedBefore(detail.BodyName, StudyFrom);
            if (studyIce) AddLightRule(look, detail, starK, starFlux);
            else if (iconCode == "ICY") AddDarkIce(look, detail, starK, starFlux);
            if (iconCode == "ICY") AddDriftIce(look, detail);
            if (iconCode == "ICY") AddBranchingPatches(look, detail);
            if (studyIce) TrimTan(look, detail);
            if (studyIce && !(coolStar && look.Pretinted)) AddShotStyle(look, detail, starFlux);   // its fixed colours would paint over the red light
            if (iconCode is "ICY" or "RIB") AddRifts(look, detail, coolStar ? 0 : starFlux);   // no lift to pale ice under a red dwarf
            return look;
        }

        // 2026-12-30, from 354 game shots set against the journal. For planets still to be found; a body already judged keeps the look it was judged with.
        private const string StudyFrom = "2026-12-30T20:00";

        // Icy bodies: under half of full light they were dim in game 24 times in 29, at half or more only 5 times in 98, with air or without.
        private static void AddLightRule(LandableWorldLook l, BodyScanDetail detail, double starK, double flux)
        {
            if (l.GameLit) return;
            double lum = (l.Light.R * 3 + l.Light.G * 6 + l.Light.B) / 10.0;
            uint h = (uint)Mix(StableHash(detail.BodyName + "#dim"));
            if (flux > 0 && flux < 0.5)
            {
                if (h % 100 < 83 && lum >= 100) SetDarkIceTone(l, (uint)Mix(StableHash(detail.BodyName + "#dark")), flux);
                return;
            }
            // Well lit: a dark pick is lifted, save the few in the game's maroon. The red dwarfs' own dim looks stay as the star tint made them.
            if (lum >= 100 || h % 100 < 8 || (starK > 0 && starK < LowStarTintMaxK)) return;
            double up = Math.Min(3.2, 170.0 / Math.Max(lum, 1));
            (double, double, double) k = (up, up, up);
            l.Light = Tinted(l.Light, k); l.Dark = Tinted(l.Dark, k); l.Accent = Tinted(l.Accent, k); l.Bright = Tinted(l.Bright, k); l.Ice = Tinted(l.Ice, k); l.StainCol = Tinted(l.StainCol, k);
            if (l.RegionAmt > 0) l.Region = Tinted(l.Region, k);
        }

        // High-metal bodies were brown or rust in 65% of game shots against 52% of the app's, with nothing in the scan to say which: some of the pale and grey picks turn brown.
        private static void LeanBrown(LandableWorldLook l, BodyScanDetail detail)
        {
            if (l.GameLit || l.HotAmt > 0) return;
            double r = (l.Light.R + l.Dark.R) / 2.0, g = (l.Light.G + l.Dark.G) / 2.0, b = (l.Light.B + l.Dark.B) / 2.0;
            double y = 0.3 * r + 0.59 * g + 0.11 * b;
            if (y < 36 || r - b > 18 || b - r > 8) return;   // already dark, brown or blue
            if ((uint)Mix(StableHash(detail.BodyName + "#brown")) % 100 >= (y > 105 ? 55 : 30)) return;
            Color rgb(int cr, int cg, int cb) => Color.FromRgb((byte)cr, (byte)cg, (byte)cb);
            (l.Light, l.Dark, l.Accent, l.Bright) = ((uint)Mix(StableHash(detail.BodyName + "#browntone")) % 3) switch
            {
                0 => (rgb(150, 110, 88), rgb(62, 40, 32), rgb(140, 64, 40), rgb(190, 170, 155)),    // rust brown with tan
                1 => (rgb(190, 140, 102), rgb(122, 90, 70), rgb(98, 74, 56), rgb(214, 172, 124)),   // orange-tan
                _ => (rgb(98, 74, 62), rgb(52, 44, 40), rgb(74, 76, 62), rgb(118, 110, 96)),        // dark rust
            };
            l.RustAmt = Math.Max(l.RustAmt, 0.4);
        }

        // Torn dark rifts (2027-01-01, the user's three mock-ups, one per body by name). They replace the old look of pale flakes on dark mottle, which the
        // user called uniform and artificial; the shots showed smooth ice cut by dark branching rifts. Judged bodies keep their look.
        private const string RiftFrom = "2027-01-02T02:00";
        private static void AddRifts(LandableWorldLook l, BodyScanDetail detail, double flux)
        {
            if (l.Style > 0 || l.Drift > 0 || l.Branch > 0 || l.CrackStyle > 0 || l.BrightAmt <= 0.05 || ConfirmedLooks.JudgedBefore(detail.BodyName, RiftFrom)) return;
            var ice = l.Light;
            double lum = Math.Max(1, (ice.R * 3 + ice.G * 6 + ice.B) / 10.0);
            if (flux >= 0.75 && lum < 150) { double up = 165 / lum; ice = Tinted(ice, (up, up, up)); lum = 165; }   // well-lit ice read pale in the shots
            int kind = Mix(StableHash(detail.BodyName + "#rifts")) % 3;
            double rustScale = Math.Min(1.2, lum / 140);
            l.Style = 4 + kind;
            l.Light = ice; l.Dark = Tinted(ice, (0.86, 0.87, 0.88));
            l.CrackCol = Tinted(ice, kind switch { 0 => (0.20, 0.29, 0.29), 1 => (0.18, 0.13, 0.13), _ => (0.26, 0.15, 0.18) });
            l.Accent = Tinted(Color.FromRgb(118, 72, 44), (rustScale, rustScale, rustScale));
        }

        // Three icy looks from the 2026-12-30 shots, for airless, well-lit ice: veined about 3 in 10 (8 of 25 in that batch), blended grey 1 in 10, teal mottle 1 in 16.
        private static void AddShotStyle(LandableWorldLook l, BodyScanDetail detail, double flux)
        {
            if (l.GameLit || detail.SurfacePressure > 0 || (flux > 0 && flux < 0.5)) return;
            uint pick = (uint)Mix(StableHash(detail.BodyName + "#style")) % 100;
            if (pick >= 46) return;
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            uint tone = (uint)Mix(StableHash(detail.BodyName + "#styletone"));
            if (pick < 30)
            {
                l.Style = 1;
                (l.Light, l.Dark, l.CrackCol) = (tone % 3) switch
                {
                    0 => (rgb(201, 199, 196), rgb(175, 173, 171), rgb(74, 44, 42)),    // maroon veins
                    1 => (rgb(180, 182, 178), rgb(154, 156, 150), rgb(57, 66, 44)),    // green
                    _ => (rgb(189, 188, 192), rgb(163, 162, 169), rgb(44, 58, 85)),    // navy
                };
            }
            else if (pick < 40)
            {
                l.Style = 3;
                (l.Light, l.Dark, l.Bright, l.Region, l.Accent) = tone % 2 == 0
                    ? (rgb(140, 138, 136), rgb(92, 90, 92), rgb(201, 199, 195), rgb(138, 118, 122), rgb(181, 142, 116))
                    : (rgb(151, 146, 140), rgb(100, 95, 92), rgb(210, 206, 200), rgb(126, 112, 114), rgb(173, 132, 104));
            }
            else
            {
                l.Style = 2;
                (l.Light, l.Dark, l.Region, l.Accent) = tone % 2 == 0
                    ? (rgb(210, 212, 208), rgb(188, 192, 189), rgb(150, 184, 180), rgb(190, 176, 152))
                    : (rgb(202, 205, 202), rgb(176, 181, 179), rgb(140, 176, 173), rgb(182, 162, 138));
            }
            l.RegionAmt = 0; l.Branch = 0; l.Drift = 0;
        }

        // Tan or salmon showed on only 12 of 127 icy bodies in game, far fewer than the app drew: warm patches on an otherwise cool look turn grey, one in four keeping them.
        private static void TrimTan(LandableWorldLook l, BodyScanDetail detail)
        {
            static bool Warm(Color c) => c.R - c.B > 25;
            static Color Cool(Color c)
            {
                double y = (c.R * 3 + c.G * 6 + c.B) / 10.0;
                return Color.FromRgb((byte)(y * 0.95), (byte)y, (byte)Math.Min(255, y * 1.05));
            }
            if (l.GameLit || Warm(l.Light) || (uint)Mix(StableHash(detail.BodyName + "#tan")) % 4 == 0) return;   // a warm ground is a maroon or salmon world, left alone
            if (Warm(l.Region)) l.Region = Cool(l.Region);
            if (Warm(l.Accent)) l.Accent = Cool(l.Accent);
            if (Warm(l.Ice)) l.Ice = Cool(l.Ice);
            if (Warm(l.StainCol)) l.StainCol = Cool(l.StainCol);
        }

        // Landable bodies seen in person whose look no hash share reproduces: the game colours (disc mean / 0.75, the app's render-to-Light ratio) with the matching surface detail.
        // These are game-lit, so neither the star tint nor the distance dimming goes on top. From the 2026-11-29 verdict batch.
        private sealed record SeenLook((int, int, int) L, (int, int, int) D, (int, int, int) A, (int, int, int) B, double Con, double Rust, double BrAmt, double Crater, double Ray,
            double Ice = 0, (int, int, int)? IceC = null, double Line = 0, double Spec = -1,
            double Lin = 0, double Reg = 0, (int, int, int)? RegC = null, double Smo = 0);   // icy crust: lineae (in IceC), regions (in RegC), mottle smoothing
        private static readonly Dictionary<string, SeenLook> SeenLooks = new(StringComparer.OrdinalIgnoreCase)
        {
            // High metal content, airless
            ["Qiedea YM-Q d6-27 C 1"]          = new((156, 143, 133), (112, 104, 98), (70, 64, 60), (214, 212, 208), 0.6, 0.3, 0.6, 0.2, 0.0),          // pale grey, white patches, fine dark cracks (918 K)
            ["Qiedea CR-D c15-3 1"]            = new((172, 166, 156), (130, 124, 116), (104, 104, 60), (190, 186, 178), 0.7, 0.55, 0.3, 0.15, 0.0),     // pale cream, olive-green streaks (174 K)
            ["Qiedea CR-D c15-3 3"]            = new((206, 154, 114), (150, 108, 80), (120, 84, 60), (222, 176, 134), 0.6, 0.5, 0.3, 0.3, 0.0),        // orange-tan, brown mottling (125 K)
            ["Scheau Phoe HS-D c15-5 A 1"]     = new((236, 190, 152), (160, 120, 94), (128, 96, 74), (240, 204, 170), 0.6, 0.5, 0.4, 0.4, 0.0),        // salmon-tan, darker brown patches (692 K)
            ["Scheau Phoe HS-D c15-5 A 2"]     = new((92, 88, 78), (70, 68, 60), (80, 78, 66), (100, 98, 88), 0.3, 0.15, 0.05, 0.15, 0.0),             // dark grey-olive, almost featureless (523 K)
            ["Scheau Phoe HS-D c15-5 A 3"]     = new((96, 80, 68), (60, 50, 44), (54, 44, 40), (110, 94, 80), 0.6, 0.5, 0.15, 0.3, 0.0),               // dark brown, darker patches (465 K)
            ["Scheau Phoe HS-D c15-5 B 1"]     = new((100, 80, 64), (52, 44, 38), (36, 32, 30), (200, 196, 90), 0.8, 0.6, 0.12, 0.2, 0.0),             // dark brown, black patches, yellow-green glints (590 K, metallic magma)
            // Rocky
            ["Qiedea YM-Q d6-27 ABC 1 a"]      = new((188, 184, 176), (150, 146, 140), (120, 114, 108), (210, 208, 202), 0.45, 0.3, 0.3, 0.4, 0.0),     // pale grey-white, faint mottles (230 K)
            ["Qiedea YM-Q d6-27 ABC 1 f a"]    = new((104, 102, 76), (66, 66, 50), (84, 84, 62), (170, 170, 150), 0.55, 0.3, 0.3, 0.3, 0.0, 0.25),     // dark olive-grey, pale flecks, white cap (170 K)
            ["Qiedea YM-Q d6-27 ABC 1 f"]      = new((188, 152, 106), (146, 112, 80), (120, 94, 70), (200, 166, 120), 0.45, 0.4, 0.2, 0.08, 0.0),      // smooth tan-orange, soft brown patches (thin ammonia, 172 K)
            ["Qiedea YM-Q d6-27 ABC 2 c"]      = new((206, 166, 138), (150, 128, 112), (118, 104, 94), (222, 186, 156), 0.55, 0.5, 0.3, 0.5, -1.0),    // peach-salmon, grey-brown patches, big dark-rayed crater (thin CO2)
            ["Qiedea YM-Q d6-27 ABC 2 d"]      = new((98, 88, 88), (60, 54, 54), (80, 70, 70), (200, 200, 200), 0.6, 0.3, 0.25, 0.3, 0.0),             // very dark grey-brown, white flecks (thin CO2)
            ["Qiedea CR-D c15-3 3 a"]          = new((76, 66, 64), (46, 40, 40), (88, 70, 72), (96, 88, 88), 0.7, 0.5, 0.2, 0.35, 0.0),                // dark charcoal-mauve, mottled (111 K)
            ["Scheau Phoe HS-D c15-5 A 3 a"]   = new((122, 94, 82), (96, 74, 66), (110, 84, 78), (132, 104, 92), 0.3, 0.2, 0.05, 0.12, 0.0),           // muted brown-mauve, featureless (465 K, silicate geysers)
            // Rocky ice and icy
            ["Hypoae Ain ZO-V b29-2 B 1"]      = new((116, 52, 56), (78, 36, 40), (96, 44, 48), (130, 64, 68), 0.5, 0.4, 0.2, 0.3, 0.0, 0.35, (220, 150, 160)),   // deep maroon-red, pink caps (L6)
            ["Hypoae Ain ZO-V b29-4 1 a"]      = new((122, 108, 112), (92, 82, 86), (70, 60, 64), (190, 156, 112), 0.5, 0.45, 0.5, 0.2, 0.05, 0, (40, 34, 38), 1.0, 0.3),   // mauve-grey, tan patches, dark cracks
            // Icy, 2026-12-02 batch (Eafots QD-S b31-1, K star, 81-93 K)
            ["Eafots QD-S b31-1 1 a"]          = new((248, 246, 246), (212, 206, 208), (96, 52, 54), (176, 166, 170), 0.3, 0.8, 0.5, 0.3, 0.0, 0, (80, 50, 52), 0.8, 0.3),       // white, maroon fleck clusters and scratches, mauve-grey basins
            ["Eafots QD-S b31-1 1 b"]          = new((246, 246, 244), (214, 216, 216), (228, 140, 100), (200, 204, 204), 0.3, 0.6, 0.5, 0.45, 0.0, 0, (214, 150, 118), 0.3, 0.4), // off-white, grey patches, sparse orange flecks
            ["Eafots QD-S b31-1 1 c"]          = new((246, 248, 248), (214, 218, 220), (92, 128, 176), (132, 168, 204), 0.35, 0.4, 0.9, 0.8, 0.0),                                // white, wide blue and teal patches, many small craters
            ["Eafots QD-S b31-1 1 d"]          = new((248, 248, 246), (222, 222, 220), (104, 58, 62), (240, 240, 238), 0.25, 0.85, 0.0, 0.15, 0.0),                               // white, streaky maroon fleck clusters, one plain crater
            ["Eafots QD-S b31-1 1 e"]          = new((130, 90, 86), (84, 58, 56), (60, 44, 42), (222, 170, 140), 0.6, 0.4, 0.75, 0.3, -1.0, Spec: 0.3),                            // dark maroon-brown, peach-tan patches, dark-rayed craters
            ["Eafots QD-S b31-1 1 f"]          = new((240, 242, 242), (208, 212, 214), (70, 70, 74), (222, 228, 232), 0.3, 0.55, 0.3, 0.5, 0.0, 0, (80, 80, 84), 0.6, 0.4),       // white-grey, charcoal crack clusters
            ["Eafots QD-S b31-1 1 f a"]        = new((232, 232, 230), (196, 198, 198), (110, 112, 112), (184, 190, 194), 0.3, 0.1, 0.6, 0.4, 0.0, 0, (120, 124, 128), 0.5, 0.3),  // pale grey-white, soft grey basins, faint cracks
            // 2026-12-03 batch (Eafots QD-S b31-3: hot HMCs round star C; icy moons of the gas giant ABCD 1, 38-43 K, medium grey this far out rather than white)
            ["Eafots QD-S b31-3 C 1"]          = new((236, 128, 78), (196, 104, 64), (120, 40, 30), (240, 150, 96), 0.5, 0.85, 0.5, 0.15, 0.0),                                   // saturated rust-orange, sharp dark maroon fleck clusters, lighter tan patches (684 K)
            ["Eafots QD-S b31-3 C 2"]          = new((150, 66, 60), (112, 46, 44), (96, 40, 38), (180, 96, 86), 0.45, 0.3, 0.6, 0.15, 0.0),                                       // dim brick red, soft lighter salmon patches, smooth (639 K)
            ["Eafots QD-S b31-3 ABCD 1 a"]     = new((164, 164, 166), (130, 130, 132), (100, 100, 102), (186, 186, 188), 0.4, 0.2, 0.4, 0.7, 0.9),                               // medium grey lunar, soft patches, thin pale-rayed craters
            ["Eafots QD-S b31-3 ABCD 1 b"]     = new((194, 192, 196), (170, 168, 172), (60, 90, 140), (70, 110, 96), 0.3, 0.25, 0.75, 0.4, 0.0),                                 // light grey, large dark teal-green blotches, small blue flecks
            ["Eafots QD-S b31-3 ABCD 1 c"]     = new((224, 224, 228), (190, 190, 196), (40, 52, 40), (110, 160, 200), 0.3, 0.5, 0.35, 0.2, 0.0, 0, (36, 48, 36), 1.0, 0.3),      // white-grey, dark green cracks and patches, a blue patch
            ["Eafots QD-S b31-3 ABCD 1 d"]     = new((70, 70, 72), (46, 46, 48), (30, 28, 28), (110, 110, 112), 0.6, 0.3, 0.6, 0.6, 0.0, Spec: 0.8),                              // near-black charcoal, grey patches, glossy
            ["Eafots QD-S b31-3 ABCD 1 e"]     = new((158, 158, 160), (132, 132, 134), (40, 40, 42), (176, 176, 178), 0.35, 0.85, 0.3, 0.2, 0.0, 0, (44, 44, 46), 0.5, 0.3),     // mid grey, black ragged vein clusters
            ["Eafots QD-S b31-1 2 b"]          = new((246, 248, 246), (212, 216, 214), (70, 104, 76), (236, 238, 236), 0.3, 0.75, 0.0, 0.6, 0.0, 0, (120, 132, 128), 0.8, 0.4),   // white, dark green clusters, long grey cracks, thin methane
            // 2026-12-04 batch (Eafots QD-S b31-2): two warm HMCs, then the icy moons drawn with the crust layers (Lin = scratch belts in IceC, Reg = regions in RegC)
            ["Eafots QD-S b31-2 1"]            = new((150, 112, 86), (120, 88, 68), (214, 140, 70), (170, 130, 100), 0.5, 0.8, 0.2, 0.3, 0.0),                                    // grainy brown-tan, orange fleck clusters (352 K)
            ["Eafots QD-S b31-2 2"]            = new((128, 118, 104), (98, 92, 82), (80, 76, 66), (98, 108, 84), 0.45, 0.3, 0.6, 0.3, -1.0),                                    // grey-brown, sharp olive-green patches, a dark-rayed crater (318 K)
            ["Eafots QD-S b31-2 4"]            = new((140, 78, 64), (108, 60, 50), (80, 44, 38), (156, 96, 80), 0.45, 0.5, 0.2, 0.2, 0.0, 0, (70, 40, 34), Spec: 0.4, Lin: 0.4, Smo: 0.4),          // smooth rust-brown, faint dark streaks (223 K)
            ["Eafots QD-S b31-2 4 a"]          = new((236, 240, 240), (210, 218, 222), (150, 156, 160), (200, 212, 220), 0.3, 0.0, 0.5, 0.15, 0.0, 0, (150, 150, 150), Lin: 0.1, Smo: 0.8),     // white, soft blue-grey blotches (223 K)
            ["Eafots QD-S b31-2 6"]            = new((244, 244, 242), (222, 222, 222), (96, 58, 54), (230, 230, 230), 0.2, 0.7, 0.0, 0.2, 0.0, Smo: 0.8),                                     // white, sparse dark maroon fleck clusters (154 K)
            ["Eafots QD-S b31-2 12 a"]         = new((234, 232, 230), (206, 204, 204), (80, 60, 56), (220, 220, 220), 0.25, 0.3, 0.0, 0.15, 0.0, 0, (70, 52, 48), Lin: 0.85, Reg: 0.8, RegC: (226, 140, 100), Smo: 0.75),   // white, dark scratch belts, salmon-orange regions
            ["Eafots QD-S b31-2 12 b"]         = new((104, 52, 44), (76, 38, 34), (60, 30, 26), (206, 160, 112), 0.5, 0.3, 0.65, 0.35, 0.0, 0, (54, 28, 24), Spec: 0.5, Lin: 0.4, Smo: 0.4),     // dark maroon-brown, tan patches, glossy
            ["Eafots QD-S b31-2 12 c"]         = new((232, 224, 222), (212, 204, 202), (80, 52, 40), (86, 54, 40), 0.2, 0.2, 0.85, 0.1, 0.0, 0, (90, 62, 50), Lin: 0.6, Smo: 0.8),             // pinkish white, big dark-brown slab patches, scratches
            ["Eafots QD-S b31-2 12 d"]         = new((226, 224, 222), (200, 198, 196), (90, 62, 50), (214, 212, 210), 0.3, 0.4, 0.2, 0.15, 0.0, 0, (96, 64, 52), Lin: 0.9, Smo: 0.75),          // grey-white, brown scratch belts, small dark clusters
            ["Eafots QD-S b31-2 13 a"]         = new((212, 208, 206), (184, 180, 178), (190, 110, 80), (220, 220, 220), 0.3, 0.4, 0.0, 0.15, 0.0, 0, (196, 104, 72), Lin: 0.9, Reg: 0.35, RegC: (214, 150, 124), Smo: 0.7),   // grey-white, orange-red scratched streaks
            ["Eafots QD-S b31-2 13 b"]         = new((98, 98, 100), (76, 76, 78), (50, 46, 46), (176, 178, 180), 0.5, 0.2, 0.65, 0.35, 0.0, 0, (60, 40, 36), Lin: 0.5, Reg: 0.85, RegC: (210, 118, 84), Smo: 0.4),   // dark grey, pale grey patches, an orange cracked region
            ["Eafots QD-S b31-2 13 d"]         = new((236, 234, 232), (212, 210, 208), (84, 56, 46), (226, 226, 226), 0.25, 0.45, 0.0, 0.1, 0.0, 0, (88, 58, 48), Lin: 1.0, Smo: 0.8),          // white, dense brown scratch belts, dark grain clusters
            ["Eafots QD-S b31-2 13 e"]         = new((214, 216, 214), (196, 198, 198), (150, 150, 150), (202, 206, 208), 0.25, 0.0, 0.35, 0.15, 0.0, 0, (160, 160, 160), Lin: 0.25, Smo: 0.85),   // pale grey-white, plain, faint scratches
            // 2026-12-05 batch (Eafots SO-Q b32-3, TO-Q b32-2, TO-Q b32-0, RT-Q b32-3)
            ["Eafots SO-Q b32-3 3"]            = new((52, 52, 54), (40, 40, 42), (60, 60, 62), (200, 202, 204), 0.4, 0.1, 0.7, 0.1, 0.0),                                             // dark charcoal, large sharp white patch regions (rocky ice, 165 Pa)
            ["Eafots SO-Q b32-3 4"]            = new((92, 58, 58), (68, 42, 44), (52, 32, 34), (150, 110, 110), 0.5, 0.4, 0.1, 0.1, 0.0, Spec: 0.5, Smo: 0.4),                          // dim maroon-brown, darker streaky mottle, glossy (rocky ice)
            ["Eafots SO-Q b32-3 7 a"]          = new((206, 204, 202), (184, 182, 180), (74, 50, 40), (74, 50, 40), 0.25, 0.2, 0.45, 0.15, 0.0, 0, (60, 40, 34), 0.6, Lin: 0.6, Reg: 0.45, RegC: (190, 130, 100), Smo: 0.75),   // grey-white, dark brown patches, cracks, orange-tan regions
            ["Eafots SO-Q b32-3 7 b"]          = new((70, 68, 66), (50, 48, 48), (40, 38, 38), (120, 118, 116), 0.5, 0.1, 0.45, 0.2, 0.0, 0, (28, 26, 26), 0.6, Lin: 0.6, Smo: 0.3),   // dark charcoal, lighter grey patches, dark cracks
            ["Eafots SO-Q b32-3 7 c"]          = new((40, 38, 36), (30, 28, 28), (24, 22, 22), (70, 68, 66), 0.4, 0.1, 0.4, 0.2, 0.0, 0, (20, 20, 20), Lin: 0.3, Smo: 0.3),           // near-black, faint lighter patches
            ["Eafots SO-Q b32-3 7 d"]          = new((78, 74, 68), (56, 54, 50), (90, 96, 70), (128, 128, 120), 0.5, 0.3, 0.6, 0.3, 0.0, Smo: 0.3),                                   // dark charcoal-brown, mottled lighter grey patches, faint olive flecks
            ["Hypoae Ain OF-W c15-7 3 c"]      = new((224, 224, 220), (204, 204, 200), (96, 60, 50), (240, 240, 238), 0.22, 0.4, 0.0, 0.5, 0.6, Smo: 0.8),  // pale grey-white, smooth, dark brown fleck clusters, fine pink hairlines, two white-rayed craters (92 K, 12-06; app drew blotchy grey cloud)
            // 2026-12-06 batch: Hypoae Ain IC-P b33-2 (M dwarf, 2563 K: its icy bodies read dark maroon-brown, one white), OF-W c15-7 (K star) and GX-L d7-27 (F star)
            ["Hypoae Ain IC-P b33-2 1"]        = new((96, 60, 70), (70, 44, 52), (140, 110, 120), (226, 226, 230), 0.3, 0.2, 0.1, 0.0, 0.0, Smo: 0.5),  // dark purple-maroon, a white cap patch at the top (68 K, 2.6 kPa argon; app: too busy, too bright, glow too strong)
            ["Hypoae Ain IC-P b33-2 2"]        = new((112, 70, 62), (84, 52, 50), (214, 160, 100), (150, 100, 80), 0.5, 0.5, 0.1, 0.0, 0.0, Reg: 0.45, RegC: (214, 160, 102), Smo: 0.3),  // dark maroon-brown with orange-tan streak patches (58 K)
            ["Hypoae Ain IC-P b33-2 3"]        = new((120, 74, 70), (96, 58, 56), (150, 100, 96), (230, 220, 214), 0.25, 0.2, 0.02, 0.3, 0.4, Smo: 0.6),  // smooth rust-maroon, one small white-rayed crater (49 K)
            ["Hypoae Ain IC-P b33-2 4"]        = new((226, 226, 224), (206, 206, 204), (92, 60, 52), (240, 240, 238), 0.2, 0.4, 0.0, 0.3, 0.3, Smo: 0.8),  // white, clusters of dark brown flecks (41 K)
            ["Hypoae Ain IC-P b33-2 5"]        = new((62, 36, 36), (44, 26, 28), (90, 56, 52), (190, 170, 160), 0.3, 0.1, 0.02, 0.2, 0.0, Smo: 0.6),  // near-black maroon (29 K)
            ["Hypoae Ain IC-P b33-2 6"]        = new((36, 24, 24), (26, 18, 18), (50, 34, 32), (80, 60, 56), 0.2, 0.05, 0.0, 0.0, 0.0, Smo: 0.7),  // almost black (23 K)
            ["Hypoae Ain IC-P b33-2 7"]        = new((96, 82, 80), (74, 64, 62), (36, 48, 110), (130, 120, 118), 0.3, 0.5, 0.0, 0.0, 0.0, 0, (36, 48, 110), 1.0, Smo: 0.5),  // dim grey-brown, dark blue vein network (20 K)
            ["Hypoae Ain OF-W c15-7 1 a"]      = new((122, 110, 102), (98, 88, 82), (84, 76, 70), (150, 140, 132), 0.3, 0.1, 0.0, 0.3, 0.0),  // dim grey-brown lunar (225 K, airless)
            ["Hypoae Ain OF-W c15-7 1 b"]      = new((116, 92, 90), (96, 76, 76), (100, 80, 80), (140, 120, 118), 0.2, 0.1, 0.0, 0.1, 0.0),  // dim mauve-brown, smooth (191 K, airless)
            ["Hypoae Ain OF-W c15-7 2 a"]      = new((96, 88, 86), (72, 66, 66), (150, 96, 92), (170, 150, 146), 0.4, 0.4, 0.0, 0.2, 0.0, 0, (60, 54, 54), 0.4, Reg: 0.4, RegC: (146, 92, 88), Smo: 0.3),  // dark grey-brown, pinkish-maroon patches, fine cracks (114 K)
            ["Hypoae Ain OF-W c15-7 3 a"]      = new((220, 226, 230), (200, 208, 214), (170, 184, 194), (240, 244, 246), 0.18, 0.1, 0.0, 0.3, 0.0, Smo: 0.8),  // pale blue-white, smooth, faint cracks (108 K)
            ["Hypoae Ain OF-W c15-7 3 b"]      = new((228, 230, 226), (210, 214, 208), (150, 190, 150), (240, 242, 238), 0.18, 0.15, 0.0, 0.1, 0.0, Reg: 0.4, RegC: (186, 214, 184), Smo: 0.8),  // near-white, pale green patches (98 K)
            ["Hypoae Ain OF-W c15-7 3 d"]      = new((226, 226, 224), (206, 206, 204), (96, 58, 46), (240, 240, 238), 0.2, 0.55, 0.0, 0.2, 0.0, Smo: 0.8),  // white, many dark brown fleck clusters (88 K)
            ["Hypoae Ain OF-W c15-7 3 e"]      = new((146, 148, 148), (112, 114, 114), (190, 190, 190), (200, 202, 202), 0.5, 0.3, 0.0, 0.3, 0.0, Smo: 0.3),  // grey rocky crust with lighter flecks (85 K)
            ["Hypoae Ain GX-L d7-27 6 a"]      = new((150, 100, 70), (110, 70, 50), (206, 152, 84), (216, 170, 110), 0.4, 0.5, 0.15, 0.0, 0.0),  // dim rust-orange-brown, fine tan fleck patches (193 K, 1.7 kPa CO2; app: too vivid, too busy)
            // 2026-12-06 batch 2: Soul Sector NS-U c2-6 (K star, 4227 K). Its icy bodies come in dark maroon, pale grey with dark flecks, mint and blue patches, peach-salmon and tan
            ["Soul Sector NS-U c2-6 1"]        = new((109, 86, 72), (84, 64, 54), (70, 48, 40), (136, 96, 80), 0.4, 0.3, 0.4, 0.1, 0.0, Smo: 0.7),  // dark red-brown, faint darker blotches (979 K, airless; app: too orange, cloudy)
            ["Soul Sector NS-U c2-6 2"]        = new((104, 84, 72), (80, 64, 54), (64, 46, 40), (128, 92, 78), 0.4, 0.3, 0.4, 0.1, 0.0, Smo: 0.7),  // the same dark red-brown (777 K, airless; app drew tan with white rays)
            ["Soul Sector NS-U c2-6 5 a"]      = new((160, 122, 84), (120, 90, 62), (70, 52, 40), (176, 140, 100), 0.5, 0.5, 0.15, 0.3, 0.0, 0, (90, 60, 46), Lin: 0.5, Smo: 0.3),  // ochre-tan, dark brown patches, fine cracks (171 K, 326 Pa ammonia; app: dark red-brown with white veins)
            ["Soul Sector NS-U c2-6 5 b"]      = new((220, 222, 222), (196, 198, 198), (120, 100, 92), (120, 100, 92), 0.3, 0.2, 0.5, 0.2, 0.0, 0, (130, 110, 100), Lin: 0.3, Smo: 0.75),  // white-grey with grey-brown patches (152 K, airless; the app had the colours reversed)
            ["Soul Sector NS-U c2-6 5 d"]      = new((108, 76, 76), (84, 58, 58), (70, 46, 46), (140, 104, 100), 0.3, 0.2, 0.1, 0.1, 0.0, Smo: 0.4),  // dark maroon, nearly plain (133 K)
            ["Soul Sector NS-U c2-6 5 e"]      = new((104, 72, 70), (78, 54, 52), (206, 164, 104), (190, 150, 110), 0.5, 0.55, 0.2, 0.1, 0.0, 0, (196, 156, 104), Lin: 0.35, Smo: 0.3),  // dark maroon with ochre-cream veins and fleck clusters (119 K)
            ["Soul Sector NS-U c2-6 5 f"]      = new((232, 234, 234), (206, 208, 208), (70, 92, 84), (220, 222, 222), 0.3, 0.4, 0.0, 0.1, 0.0, Smo: 0.8),  // pale grey-white, dark green-grey fleck clusters (111 K; app drew orange patches)
            ["Soul Sector NS-U c2-6 6 b"]      = new((206, 160, 112), (176, 134, 96), (60, 44, 36), (176, 196, 210), 0.45, 0.2, 0.6, 0.2, 0.0, 0, (70, 48, 36), Lin: 0.5, Smo: 0.3),  // orange-tan, pale blue-grey patches, dark cracks (132 K)
            ["Soul Sector NS-U c2-6 6 c"]      = new((222, 226, 228), (196, 202, 206), (104, 150, 196), (104, 150, 196), 0.3, 0.1, 0.55, 0.15, 0.0, 0, (120, 150, 180), Lin: 0.2, Smo: 0.7),  // pale grey with blue patches (123 K; app: teal-green, too warm)
            ["Soul Sector NS-U c2-6 6 d"]      = new((224, 226, 226), (198, 200, 200), (70, 82, 84), (222, 224, 224), 0.3, 0.3, 0.0, 0.15, 0.0, 0, (90, 100, 100), Lin: 0.2, Smo: 0.8),  // pale grey, sparse dark flecks, no colour (114 K; app: tan patches)
            ["Soul Sector NS-U c2-6 6 e"]      = new((104, 80, 80), (82, 62, 62), (60, 40, 40), (140, 110, 106), 0.3, 0.1, 0.15, 0.1, 0.0, Smo: 0.5),  // dark maroon, faint streaks (107 K; app drew white)
            ["Soul Sector NS-U c2-6 6 f"]      = new((136, 132, 130), (100, 96, 94), (110, 56, 50), (214, 212, 210), 0.5, 0.5, 0.5, 0.3, 0.6, Smo: 0.3),  // mid grey, maroon patches, white rayed cracks (99 K)
            ["Soul Sector NS-U c2-6 6 g"]      = new((214, 222, 220), (190, 198, 196), (130, 200, 180), (130, 200, 180), 0.3, 0.0, 0.6, 0.2, 0.5, Smo: 0.6),  // pale grey, mint patches, white rays and a small crater (95 K)
            ["Soul Sector NS-U c2-6 6 h"]      = new((228, 230, 230), (202, 204, 204), (70, 76, 78), (222, 224, 224), 0.3, 0.3, 0.0, 0.25, 0.4, Smo: 0.8),  // pale grey, dark flecks, faint rays (91 K)
            ["Soul Sector NS-U c2-6 6 i"]      = new((228, 172, 136), (196, 142, 108), (210, 160, 130), (240, 220, 196), 0.45, 0.3, 0.5, 0.35, 0.6, Smo: 0.3),  // peach-salmon, cream blotches, a rayed crater (91 K; app had it dark rust with cream)
            ["Soul Sector NS-U c2-6 6 j"]      = new((232, 234, 232), (208, 212, 208), (150, 166, 160), (224, 228, 226), 0.25, 0.15, 0.2, 0.2, 0.0, Smo: 0.8),  // pale grey-green, few craters (86 K)
            ["Soul Sector NS-U c2-6 6 k"]      = new((104, 84, 92), (84, 70, 76), (150, 80, 74), (190, 170, 176), 0.4, 0.4, 0.1, 0.15, 0.0, Smo: 0.4),  // dim maroon-mauve with reddish patches (77 K, 2.4 kPa argon; app: pale blue-grey, glow too strong)
            ["Eafots TO-Q b32-2 2"]            = new((232, 232, 226), (214, 214, 208), (160, 160, 60), (226, 226, 220), 0.2, 0.6, 0.0, 0.25, 0.3, 0, (160, 160, 60), 1.0, Smo: 0.8),  // white, yellow-green vein network, a faint rayed crater
            ["Eafots TO-Q b32-2 3"]            = new((110, 110, 108), (84, 84, 84), (70, 70, 70), (172, 172, 170), 0.55, 0.2, 0.6, 0.8, 0.0, Smo: 0.3),                               // mid-dark grey, pale grey patches, many small craters
            ["Eafots TO-Q b32-2 4"]            = new((150, 150, 148), (118, 118, 118), (110, 190, 180), (130, 206, 196), 0.5, 0.3, 0.55, 0.3, 0.0, 0, (110, 190, 180), 0.8, Smo: 0.5),   // grey, aqua vein-patches
            ["Eafots TO-Q b32-2 5"]            = new((238, 238, 238), (214, 216, 218), (50, 90, 160), (230, 230, 232), 0.25, 0.8, 0.0, 0.1, 0.0, 0, (50, 90, 160), 1.0, Smo: 0.8),    // white, deep blue vein clusters
            ["Eafots RT-Q b32-3 7"]            = new((66, 40, 34), (48, 30, 26), (40, 24, 20), (190, 150, 110), 0.5, 0.1, 0.3, 0.15, 0.0, 0, (40, 24, 20), Spec: 0.4, Lin: 0.3, Smo: 0.4),   // dark maroon-brown, sparse tan patches (45 K, 126 Pa)
            ["Eafots TO-Q b32-0 A 1"]          = new((206, 150, 100), (170, 120, 80), (120, 84, 60), (220, 170, 120), 0.5, 0.5, 0.2, 0.4, -1.0),                                    // orange-tan, brown mottling, big dark-rayed craters (377 K)
            ["Eafots TO-Q b32-0 A 2"]          = new((96, 66, 56), (76, 52, 44), (60, 40, 34), (130, 96, 84), 0.45, 0.3, 0.6, 0.2, 0.0),                                             // dark brown, lighter brown patches (290 K)
            ["Eafots TO-Q b32-0 A 3"]          = new((112, 52, 44), (84, 40, 36), (150, 70, 56), (170, 80, 64), 0.5, 0.6, 0.7, 0.1, 0.0),                                             // dark rust-red, brighter red speckled mottle (246 K, 1.4 kPa)
            ["Eafots TO-Q b32-0 A 3 a"]        = new((70, 66, 52), (56, 52, 42), (50, 46, 38), (80, 76, 60), 0.4, 0.1, 0.1, 0.3, 0.0),                                               // dark olive-brown, near featureless (rocky, 214 K)
            ["Eafots TO-Q b32-0 A 6 a"]        = new((178, 168, 156), (150, 140, 128), (120, 110, 100), (204, 196, 184), 0.4, 0.2, 0.55, 0.15, 0.0, Smo: 0.5),                       // pale taupe-grey, lighter patches (rocky, 104 K)
            ["Eafots RT-Q b32-3 2"]            = new((84, 98, 80), (66, 78, 62), (60, 70, 56), (168, 172, 156), 0.45, 0.2, 0.6, 0.15, 0.0),                                          // dark sage green, pale patches (HMC, 5.6 kPa)
            ["Eafots QD-S b31-2 13 f"]       = new((236, 232, 228), (214, 210, 206), (70, 46, 36), (76, 48, 36), 0.2, 0.2, 0.6, 0.1, 0.0, 0, (72, 46, 36), Lin: 1.0, Reg: 0.55, RegC: (220, 190, 150), Smo: 0.8),   // white, dark-brown slab patches, dense scratches, a tan region
        };

        private static void ApplySeenLook(LandableWorldLook l, string? name)
        {
            if (string.IsNullOrEmpty(name) || !SeenLooks.TryGetValue(name, out var s)) return;
            Color c((int r, int g, int b) v) => Color.FromRgb((byte)v.r, (byte)v.g, (byte)v.b);
            l.Light = c(s.L); l.Dark = c(s.D); l.Accent = c(s.A); l.Bright = c(s.B);
            l.Contrast = s.Con; l.RustAmt = s.Rust; l.BrightAmt = s.BrAmt; l.CraterAmt = s.Crater; l.RayAmt = s.Ray;
            l.IceAmt = s.Ice; if (s.IceC is { } ic) l.Ice = c(ic);
            l.LineAmt = s.Line; l.LineFine = s.Line > 0 ? 1.0 : l.LineFine;
            if (s.Spec >= 0) l.SpecAmt = s.Spec;
            l.Lineae = s.Lin; l.RegionAmt = s.Reg; l.Smooth = s.Smo; if (s.RegC is { } rc) l.Region = c(rc);
            l.HotAmt = 0; l.Pretinted = true; l.GameLit = true;
            if (SeenGlowScale.TryGetValue(name, out var gs)) l.AtmGlow *= gs;
        }
        // Bodies whose rim glow was too strong in game next to their thin-air value (Verdict tag "glow too strong")
        private static readonly Dictionary<string, double> SeenGlowScale = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Soul Sector NS-U c2-6 6 k"] = 0.4,
        };

        // Partners on one barycentre (Parents [{"Null":1},{"Star":0}]: Qiedea IR-V d2-0 1 and 2, DL-N c7-0 B 1 and B 2, B 4 and B 5) came out in one look family in game,
        // so the generic landable pick uses a hash of the pair (the name without its last token, and the barycentre) instead of each body's own name. The seed and
        // everything else keep the body's own hash, so the two never share a pattern.
        private static int PairPickHash(BodyScanDetail d, int own)
        {
            if (d.PairBarycenterID < 0 || d.ParentBodyID < 0 || d.IsStar || d.IsMoon || string.IsNullOrEmpty(d.BodyName)) return own;   // no real parent: a planet round a binary star pair, not a partner
            int cut = d.BodyName.LastIndexOf(' ');
            string stem = cut > 0 ? d.BodyName[..cut] : d.BodyName;
            return StableHash($"{stem}|{d.ParentBodyID}|{d.PairBarycenterID}");
        }

        private const uint SiblingLeanOutOfTen = 7;

        // Keep the body's own look when it is already in the wanted family, else draw again (from the body's name) until one is.
        private static int LeanToFamily(int own, int family, string bodyName, Func<int, int> pick)
        {
            if (ConfirmedLooks.Family(own) == family) return own;
            for (int i = 1; i <= 40; i++)
            {
                int again = pick(Mix(StableHash(bodyName + "#" + i)));
                if (ConfirmedLooks.Family(again) == family) return again;
            }
            return own;
        }

        // High-metal bodies marked RIGHT in the verdict log (2026-11-23): the airless-dulling rule below never moves their look.
        private static readonly HashSet<string> HmcRightKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Qiedea ER-U d3-7 1", "Qiedea ES-P c7-2 AB 5", "Qiedea IY-N c8-1 A 1 a", "Qiedea IY-N c8-1 A 2", "Qiedea HD-O c8-2 3", "Qiedea WY-D b17-0 AB 4", "Qiedea UP-V d3-0 C 4", "Qiedea UP-V d3-0 C 12",
            "Qiedea UP-V d3-31 B 7", "Qiedea UP-V d3-31 B 4", "Qiedea UP-V d3-3 2", "Qiedea NK-R c7-4 2", "Qiedea NK-R c7-4 1", "Qiedea NK-R c7-4 3", "Qiedea UP-V d3-5 B 3", "Qiedea UP-V d3-5 B 2",
            "Qiedea UP-V d3-5 C 8", "Qiedea UP-V d3-5 C 2", "Qiedea XP-H b16-1 B 5", "Qiedea TA-G b17-3 A 2", "Qiedea KG-O c9-0 A 5", "Qiedea KG-O c9-0 A 4", "Qiedea KG-O c9-0 C 3",
            "Qiedea TA-U d4-50 AB 1", "Qiedea TA-U d4-50 AB 2", "Qiedea TA-U d4-50 AB 3", "Qiedea TA-U d4-50 D 7",
        };

        private static readonly Dictionary<string, int> HmcAirlessPins = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Qiedea EI-O c8-1 A 3"] = 6,      // grey-brown, pale mottling, long dark ray streaks
            ["Qiedea NK-R c7-4 4"] = 29,       // warm orange-tan sand, grey-brown patches, no craters
            ["Qiedea UP-V d3-0 C 5"] = 28,     // dark brick red with grey-tan patches (look 28's reference)
            ["Qiedea UP-V d3-31 A 1"] = 30,    // pale grey-cream, pink-brown patches, olive streaks
            ["Qiedea UP-V d3-31 B 1"] = 29,    // rust-orange with olive-grey blotches
            ["Qiedea UP-V d3-3 1"] = 18,       // plain medium grey-taupe, flat
            ["Qiedea UP-V d3-5 C 3"] = 13,     // mustard yellow-olive with yellow-green flecks
            ["Qiedea IY-N c8-1 A 4"] = 25,     // look 25's references: moderate brown-grey, big dark-rayed crater
            ["Qiedea IY-N c8-1 A 5"] = 25,
            ["Qiedea TA-U d4-50 D 6"] = 8,     // no look recorded: keeps its old pick
        };

        // Icy bodies round L dwarfs marked RIGHT in the verdict log (to 2026-11-25): the L-dwarf look shares in GetIcyLandableLook never move them.
        private static readonly HashSet<string> LDwarfIcyRight = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Qiedea BO-W a42-1 2", "Qiedea BO-W a42-1 6", "Qiedea BO-W a42-1 11", "Qiedea GL-V b22-2 B 4", "Qiedea YH-Y a41-0 1", "Qiedea YH-Y a41-0 2",
            "Qiedea TA-G b17-3 B 2", "Qiedea TA-G b17-3 B 4", "Qiedea TA-G b17-3 B 5", "Qiedea IG-R a45-0 2", "Qiedea IG-R a45-0 5", "Qiedea IG-R a45-0 6", "Qiedea IG-R a45-0 7",
        };

        // 2026-12-19: hot airless high-metal bodies (500 K and up) are muted in game: one dull hue (tan, rust, grey-brown, olive-grey or maroon) with faint, ragged, low-contrast
        // mottling and a big tone-on-tone ray crater, not vivid orange with strong patches (real: Eafots HN-A b28-0 A 1 to 8, M dwarf, 900 to 89,000 times the flux). Nothing in the scan
        // picks the hue, so the name does. The colours are the game's own, so neither the star tint nor the distance dimming goes on top.
        private static readonly HashSet<string> MetalKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Qiedea IY-N c8-1 A 2", "Qiedea NK-R c7-4 3", "Qiedea TA-U d4-50 AB 1", "Qiedea YM-Q d6-27 C 2" };   // RIGHT hot airless high-metal bodies that keep their look (filled from the LookHarness check)
        private static void AddMutedHotMetal(LandableWorldLook l, BodyScanDetail detail, double starK)
        {
            if (detail.SurfaceTemperature < 500 || detail.SurfacePressure >= 1.0 || starK >= StarTintMinK || (starK >= MaroonMinK && starK < LowStarTintMaxK && !ConfirmedLooks.RightBefore(detail.BodyName, MaroonFrom)) || MetalKeep.Contains(detail.BodyName ?? "")) return;
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            int hash = StableHash(detail.BodyName);
            switch ((hash >> 6) % 5)
            {
                case 0: l.Light = rgb(218, 184, 134); l.Dark = rgb(168, 128, 88); l.Accent = rgb(190, 150, 110); l.Bright = rgb(224, 192, 146); l.Contrast = 0.45; break;   // tan
                case 1: l.Light = rgb(164, 98, 70); l.Dark = rgb(132, 74, 52); l.Accent = rgb(122, 72, 54); l.Bright = rgb(176, 108, 80); l.Contrast = 0.25; break;       // rust
                case 2: l.Light = rgb(150, 146, 140); l.Dark = rgb(84, 76, 72); l.Accent = rgb(98, 86, 80); l.Bright = rgb(178, 174, 168); l.Contrast = 0.55; break;      // grey-brown
                case 3: l.Light = rgb(96, 96, 86); l.Dark = rgb(62, 64, 58); l.Accent = rgb(80, 78, 66); l.Bright = rgb(118, 118, 106); l.Contrast = 0.35; break;          // olive-grey
                default: l.Light = rgb(108, 74, 66); l.Dark = rgb(74, 50, 46); l.Accent = rgb(90, 60, 54); l.Bright = rgb(124, 88, 80); l.Contrast = 0.30; break;         // dark maroon
            }
            l.RustAmt = 0.10; l.BrightAmt = 0.0; l.CraterAmt = 0.30; l.RayAmt = 0.45; l.HotAmt = 0.0; l.Pretinted = true; l.GameLit = true;
        }

        private static LandableWorldLook GetLandableWorldLookCore(BodyScanDetail detail, string iconCode, double starK)
        {
            int hash = StableHash(detail.BodyName);
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            double temp = detail.SurfaceTemperature;
            // Non-landable bodies this shader draws (airless, or Metal-rich) and are very hot: near-black navy with glowing red lava patches (real: Qiedea
            // EB-X e1-0 2, Metal-rich, 1427 K, thin silicate vapour; the landable Metal-rich body at 1153 K had no glow, so the line is somewhere between).
            if (!detail.Landable && temp >= 1130)
                return new LandableWorldLook
                {
                    Light = rgb(34, 38, 52), Dark = rgb(16, 18, 28), Accent = rgb(44, 42, 54), Bright = rgb(52, 58, 72),
                    Ice = rgb(206, 226, 238), Hot = rgb(255, 64, 28),
                    Seed = (hash % 5000) / 100.0 + 1.0,
                    Tilt = (((hash >> 3) % 100) / 100.0 - 0.5) * 0.35,
                    Pitch = (((hash >> 12) % 9) - 4) * 0.08,
                    Mottle = 0.85 + ((hash >> 7) % 40) / 100.0,
                    AtmGlow = ThinAtmGlow(detail, 0.25),
                    Contrast = 0.4, RustAmt = 0.0, BrightAmt = 0.15, CraterAmt = 0.3, RayAmt = 0.0, HotAmt = 0.9, SpecAmt = 0.0,
                };
            if (iconCode == "ICY") return GetIcyLandableLook(detail, hash, temp, starK);
            if (iconCode == "RBD") return GetRockyLandableLook(detail, hash);
            if (iconCode == "MRB") return GetMetalRichLandableLook(detail, hash, starK);
            if (iconCode == "RIB") return GetRockyIceLandableLook(detail, hash);

            // Colour does not follow temperature (13 real bodies from 450 K to 900 K ranged over every look), so it is
            // picked from the name hash across all eleven looks.
            // Bodies around the same star tend to share a family of looks (reported from play), so the star group
            // ("<system> <star letters>", the name up to the first number) picks a window of five looks and the
            // body picks within it.
            int pickHash = PairPickHash(detail, hash);
            bool redLit = starK > 0 && starK < LowStarTintMaxK;
            int Pick(int seed)
            {
                int look = (seed >> 4) % 11;   // by name alone: a star-group window did not hold up against real rocky bodies
                // Three looks added from a 40-body review of real screenshots. The blue-grey one appeared only on landables with a thin
                // atmosphere (3 of 6 of those, 0 of 17 airless), so it takes about half of them; the pale grey-white and the yellow-green
                // (and the warm cream one) each turned up on about 1 in 13 bodies, so a small slice of the others is diverted to them (the rest keep their old pick).
                // The share was lowered from 50% to 35% after more thin-atmosphere landables came in (5 of 14 had the dark blue-grey look; the first estimate was 3 of 6).
                if (detail.SurfacePressure > 0 && ((seed >> 20) % 20) < 7) look = 11;
                else
                {
                    // The share of bodies diverted to the looks added from the real-screenshot reviews (pale grey-cream, pale with big dark basins, yellow-green,
                    // warm cream, very dark, olive-lavender camouflage); the other 60% keep the original eleven.
                    int slice = (seed >> 18) % 20;
                    if (slice == 0) look = 12;
                    else if (slice == 1) look = HmcRightKeep.Contains(detail.BodyName ?? "") ? 12 : 30;   // 2026-11-28: half of the pale grey-white share goes to the olive-patched version (real: Qiedea ZK-F c14-3 B 1, EU-K c10-0 A 1)
                    else if (slice == 2) look = 13;   // sulphur-yellow patches on olive: three real bodies now (GI-X b19-0 3, AH-T d4-6 B 2 a, MH-V d2-2 4); the share was halved by mistake when the olive misdraws were really the rocky picker's look 4
                    else if (slice == 3) look = 14;
                    else if (slice == 4) look = 27;   // dark grey-brown with maroon patches and pale flecks (real: Qiedea HD-O c8-2 1, 579 K)
                    else if (slice <= 5) look = 16;
                    else if (slice == 6) look = (((seed >> 24) & 1) == 0) ? 15 : 25;   // half of the very-dark slice now takes the lighter taupe/olive look: two real HMC partners (Qiedea IY-N c8-1 A 4 and A 5) drew the near-black one but were moderate brown-grey with a big dark-rayed crater in game
                    else if (slice == 7) look = 17;
                    else if (slice >= 10 && slice <= 11) look = 18;
                    else if (slice == 12) look = 19;   // salmon-rose with large sage-green patches (one real body so far)
                    else if (slice == 13 && ((seed >> 24) & 1) == 0) look = 20;   // half share since 2026-11-13: three airless misses drew it (UP-V d3-5 C 5, C 6, XP-H b16-1 B 2) against a plain dull game look; dark maroon with rose patches and big white patches (one real body so far)
                    else if (slice == 14) look = 21;   // dark olive-charcoal with big golden-tan patches (one real body so far)
                    else if (slice == 15 && detail.SurfacePressure > 0) look = 22;   // dusky blue-grey with salmon patches (one real body so far: Qiedea ER-U d3-6 1)
                    else if (slice == 16 && detail.SurfacePressure > 0) look = 23;   // blue-grey with white frost patches and long dark-rayed craters (one real body: ER-U d3-6 3)
                    else if (slice == 17) look = 24;   // pale peach with grey-brown blotches (one real body: ER-U d3-6 4)
                    else if (slice == 18) look = 28;   // dark brick red with grey-tan patches (real: Qiedea UP-V d3-0 C 5, UG-P c8-4 A 2)
                    else if (slice == 8) look = 26;   // even pale grey-tan with grey blotches and tiny red flecks (real: Qiedea HD-O c8-2 2, 439 K)
                    else if (slice <= 9) look = 8;   // the dark rust-brown family keeps turning up in game (TD-Z 1, SU-M C 7, TU-M A 2), so it gets a larger share
                }
                // Around an L dwarf the body reads monochrome red (see LowStarTintMaxK): start from the flat neutral grey-brown and let the tint colour it.
                if (redLit) look = 18;
                // Airless bodies were dull in game (Qiedea KG-O c9-0 A 2, 3, 6, 7 at 355-665 K: very dark rust-brown, or grey-taupe with rust flecks; earlier UP-V d3-5 C 5, C 6 and XP-H b16-1 B 2 the same),
                // while the bright and saturated looks (salmon, rust red, rose with white patches, sandy cream, olive with yellow) kept being drawn for them. Six in ten of those picks move to a dull look.
                // Airless bodies of 700-1130 K: Qiedea UU-H b16-3 1 (814 K, minor metallic magma volcanism) was a Mars-like rust-orange with dark charcoal patches and hardly a crater, so two in five of them draw that.
                if (detail.SurfacePressure <= 0 && !redLit && temp >= 700 && temp < 1130 && !HmcRightKeep.Contains(detail.BodyName ?? "") && ((uint)seed >> 14) % 10 < 4) look = 29;
                if (detail.SurfacePressure <= 0 && temp > 0 && temp < 700 && !HmcRightKeep.Contains(detail.BodyName ?? "")
                    && look != 8 && look != 29 && look != 28 && look != 26 && look != 15 && look != 18 && look != 27 && look != 25 && look != 30
                    && (((uint)seed >> 12) % 10) < 7)
                    look = new[] { 29, 8, 28, 8, 24, 5, 30, 15 }[((uint)seed >> 8) % 8];   // 2026-11-23 Qiedea TA-U d4-50: seven of eight airless D bodies (314-542 K) were rust-brown to orange, blotchy, fine-grained, few craters - the grey remap targets were wrong.
                    // 2026-11-29: six more airless ones under 700 K (Qiedea CR-D c15-3 1 and 3, Scheau Phoe HS-D c15-5 A 1, A 2, A 3, B 1) were pale cream, orange-tan, salmon-tan, dark grey-olive and dark brown, none red,
                    // so the rust and brick-red share drops from three in five to one in four, the dark brown keeps a quarter and the rest go to peach, orange-tan, pale olive-patched and near-black.
                // 2026-11-28, Qiedea ZK-F c14-3 (M7 star, in person): B 1 (276 K, airless) was pale grey-white with dark grey and olive-green patches, where the app drew brick red; B 2 (197 K, airless)
                // was the flat grey-brown with soft darker streaks that its right neighbour B 3 draws, not the near-black one with frost.
                // Earlier WRONG bodies the 2026-11-29 remap moved, each fixed to the look nearest its recorded game look (or its old pick when none was recorded).
                if (HmcAirlessPins.TryGetValue(detail.BodyName ?? "", out int pinned)) look = pinned;
                if (detail.BodyName == "Qiedea ZK-F c14-3 B 1") look = 30;
                else if (detail.BodyName == "Qiedea ZK-F c14-3 B 2") look = 18;
                // A thin ammonia atmosphere: Qiedea ZK-F c14-3 B 4 (164 K, 312 Pa) was a flat, almost featureless dark olive-grey with only a faint rim. One real body: a hypothesis for the rest.
                if (detail.Landable && !redLit && detail.SurfacePressure > 0 && (detail.AtmosphereType ?? "").Contains("Ammonia", StringComparison.OrdinalIgnoreCase)) look = 31;
                return look;
            }
            // A body marked right draws as it was confirmed; an unjudged one leans to its system's confirmed bodies (see ConfirmedLooks).
            var held = iconCode == "HMC" ? ConfirmedLooks.Get(detail.BodyName) : null;
            int look = held?.Look ?? Pick(pickHash);
            var lean = held is null && iconCode == "HMC" && !redLit && !HmcRightKeep.Contains(detail.BodyName ?? "") && !HmcAirlessPins.ContainsKey(detail.BodyName ?? "")
                && (uint)Mix(hash ^ 0x5A17) % 10 < SiblingLeanOutOfTen ? ConfirmedLooks.Siblings(detail.BodyName) : null;
            if (lean is not null) look = LeanToFamily(look, lean.Value.Family, detail.BodyName!, Pick);

            var l = new LandableWorldLook
            {
                Ice = rgb(206, 226, 238), Hot = rgb(255, 120, 40),
                Seed = (hash % 5000) / 100.0 + 1.0,
                Tilt = (((hash >> 3) % 100) / 100.0 - 0.5) * 0.35,
                Pitch = (((hash >> 12) % 9) - 4) * 0.08,
                Mottle = 0.85 + ((hash >> 7) % 40) / 100.0,
                AtmGlow = ThinAtmGlow(detail, 0.35),
            };
            switch (look)
            {
                case 0: // dark rust brown, tan patches
                    l.Light = rgb(150, 110, 88); l.Dark = rgb(62, 40, 32); l.Accent = rgb(140, 64, 40); l.Bright = rgb(190, 170, 155);
                    l.Contrast = 0.7; l.RustAmt = 0.6; l.BrightAmt = 0.2; l.CraterAmt = 0.7; l.RayAmt = 0.3; break;
                case 1: // grey with pale regolith patches and rust streaks (dimmed: real greys such as UH-V B 2 / B 4 and Qiedea ZW-R d5-22 BC 1 are much darker and flatter)
                    l.Light = rgb(116, 108, 102); l.Dark = rgb(66, 60, 57); l.Accent = rgb(104, 48, 42); l.Bright = rgb(158, 152, 146);
                    l.Contrast = 0.8; l.RustAmt = 0.7; l.BrightAmt = 0.45; l.CraterAmt = 0.6; l.RayAmt = 0.2; break;
                case 2: // lunar grey-beige
                    l.Light = rgb(122, 114, 107); l.Dark = rgb(76, 72, 66); l.Accent = rgb(100, 76, 58); l.Bright = rgb(150, 144, 136);
                    l.Contrast = 0.7; l.RustAmt = 0.1; l.BrightAmt = 0.0; l.CraterAmt = 0.9; l.RayAmt = 0.3; break;
                case 3: // dim smooth grey-green
                    l.Light = rgb(84, 90, 78); l.Dark = rgb(58, 64, 56); l.Accent = rgb(84, 80, 60); l.Bright = rgb(150, 156, 144);
                    l.Contrast = 0.35; l.RustAmt = 0.0; l.BrightAmt = 0.0; l.CraterAmt = 0.4; l.RayAmt = 0.0; break;
                case 5: // orange-tan, large smooth pale patches, dark brown flecks and big dark-spoked craters (real: DG-F b25-0 B 1, Qiedea FX-S d4-0 4)
                    l.Light = rgb(190, 140, 102); l.Dark = rgb(122, 90, 70); l.Accent = rgb(98, 74, 56); l.Bright = rgb(214, 172, 124);
                    l.Contrast = 0.55; l.RustAmt = 0.3; l.BrightAmt = 0.7; l.CraterAmt = 0.8; l.RayAmt = -0.9; break;
                case 6: // grey-brown with olive-grey basins and a dark-rayed crater (B 2)
                    l.Light = rgb(110, 100, 92); l.Dark = rgb(74, 72, 64); l.Accent = rgb(88, 78, 72); l.Bright = rgb(128, 112, 100);
                    l.Contrast = 0.65; l.RustAmt = 0.15; l.BrightAmt = 0.3; l.CraterAmt = 0.5; l.RayAmt = -0.6; break;
                case 7: // olive-tan with green patches, dark-rayed craters (C 3)
                    l.Light = rgb(150, 138, 112); l.Dark = rgb(104, 106, 78); l.Accent = rgb(100, 112, 70); l.Bright = rgb(108, 128, 70);
                    l.Contrast = 0.7; l.RustAmt = 0.2; l.BrightAmt = 0.55; l.CraterAmt = 0.6; l.RayAmt = -0.9; break;
                case 8: // dark rust-brown with charcoal blotches and grey-tan flakes (C 4; real: Qiedea GI-X b19-0 4, TD-Z b17-0 1 - dimmer than first drawn)
                    l.Light = rgb(98, 74, 62); l.Dark = rgb(52, 44, 40); l.Accent = rgb(74, 76, 62); l.Bright = rgb(118, 110, 96);   // darker and less orange again after Qiedea TU-M c8-0 C 1 and C 2
                    l.Contrast = 0.6; l.RustAmt = 0.4; l.BrightAmt = 0.55; l.CraterAmt = 0.7; l.RayAmt = -0.9; break;
                case 9: // salmon with grey-green flecks and big dark-rayed craters (C 2; darkened after TD-Z b17-0 1 was far dimmer in game)
                    l.Light = rgb(180, 130, 100); l.Dark = rgb(118, 90, 72); l.Accent = rgb(78, 84, 60); l.Bright = rgb(190, 160, 134);
                    l.Contrast = 0.6; l.RustAmt = 0.45; l.BrightAmt = 0.25; l.CraterAmt = 0.8; l.RayAmt = -1.0; break;
                case 10: // rust red with rayed craters (C 1)
                    l.Light = rgb(176, 88, 58); l.Dark = rgb(110, 62, 48); l.Accent = rgb(96, 64, 56); l.Bright = rgb(150, 112, 120);
                    l.Contrast = 0.8; l.RustAmt = 0.3; l.BrightAmt = 0.3; l.CraterAmt = 0.8; l.RayAmt = -0.9; break;
                case 11: // very dark blue-grey with muted maroon-rust patches under a blue limb (real: Qiedea ZW-R d5-22 BC 2, BO-M c9-1 B 2, DJ-M c9-1 3)
                    l.Light = rgb(72, 68, 76); l.Dark = rgb(38, 38, 46); l.Accent = rgb(112, 64, 52); l.Bright = rgb(128, 92, 84);
                    l.Contrast = 0.8; l.RustAmt = 0.7; l.BrightAmt = 0.1; l.CraterAmt = 0.4; l.RayAmt = 0.3; l.AtmGlow = Math.Max(l.AtmGlow, 0.55);
                    if (((hash >> 8) & 1) == 1)   // the browner end of the family (real: Qiedea AU-Y b17-0 A 4, maroon-brown with a navy limb)
                    { l.Light = rgb(86, 66, 62); l.Dark = rgb(46, 38, 38); l.Accent = rgb(124, 72, 56); }
                    l.NoFrost = true;   // none of the real thin-atmosphere ones had any (PK-L c9-1 B 2, AU-Y b17-0 A 4)
                    break;
                case 15: // very dark, near-black grey-brown, almost featureless (real: Qiedea SU-M c8-1 C 4 and C 5, dim and flat)
                    l.Light = rgb(76, 72, 66); l.Dark = rgb(50, 48, 44); l.Accent = rgb(68, 56, 50); l.Bright = rgb(92, 88, 82);
                    l.Contrast = 0.35; l.RustAmt = 0.2; l.BrightAmt = 0.1; l.CraterAmt = 0.25; l.RayAmt = 0.0; break;
                case 16: // pale warm grey-white ground with large sharp-edged dark basins and swirling dark flow lines (real: SU-M c8-1 C 6)
                    l.Light = rgb(206, 200, 192); l.Dark = rgb(84, 76, 66); l.Accent = rgb(68, 60, 52); l.Bright = rgb(226, 222, 214);
                    l.Contrast = 1.3; l.RustAmt = 0.55; l.BrightAmt = 0.2; l.CraterAmt = 0.25; l.RayAmt = 0.0; 
                    if (((hash >> 9) & 1) == 1)   // the warm-tan version: tan ground with the same hard dark basins (real: Qiedea TU-M c8-0 C 4; FX-S d4-0 1 and 2)
                    { l.Light = rgb(192, 150, 108); l.Dark = rgb(94, 68, 52); l.Accent = rgb(78, 58, 46); l.Bright = rgb(214, 176, 134); }
                    break;
                case 18: // flat medium grey-brown with soft darker blotches, strong relief and one small dark-rayed crater, no colour (real: Qiedea TU-M c8-0 A 5 and A 6, SU-M c8-1 B 1 and B 4)
                    l.Light = rgb(112, 104, 98); l.Dark = rgb(86, 80, 76); l.Accent = rgb(96, 80, 74); l.Bright = rgb(126, 118, 112);
                    l.Contrast = 0.45; l.RustAmt = 0.15; l.BrightAmt = 0.1; l.CraterAmt = 0.35; l.RayAmt = -0.8; l.NoFrost = true; break;   // none of the six real ones showed frost (TU-M A 5, A 6; SU-M B 1, B 4; KC-U d3-1 7)
                case 19: // salmon-rose base with large sage-green and dark-green patches and peach patches, a small crater, no frost (real: Qiedea AQ-N c7-0 A 3, 498 K)
                    l.Light = rgb(158, 110, 100); l.Dark = rgb(88, 104, 76); l.Accent = rgb(118, 124, 90); l.Bright = rgb(218, 148, 124);
                    l.Contrast = 0.9; l.RustAmt = 0.3; l.BrightAmt = 0.5; l.CraterAmt = 0.25; l.RayAmt = 0.0; l.NoFrost = true; break;
                case 20: // dark brown-black ground with rose-red patches and large streaky white patches (real: Qiedea IR-V d2-0 3, 699 K, metallic magma volcanism)
                    l.Light = rgb(150, 70, 66); l.Dark = rgb(60, 46, 44); l.Accent = rgb(118, 52, 50); l.Bright = rgb(232, 228, 220);
                    l.Contrast = 1.2; l.RustAmt = 0.6; l.BrightAmt = 0.9; l.CraterAmt = 0.2; l.RayAmt = 0.0; l.NoFrost = true; break;
                case 21: // dark olive-charcoal ground with large golden-tan patches covering about half of it (real: Qiedea IR-V d2-0 4, 516 K, silicate vapour geysers)
                    l.Light = rgb(72, 74, 58); l.Dark = rgb(44, 46, 38); l.Accent = rgb(98, 92, 60); l.Bright = rgb(216, 174, 108);
                    l.Contrast = 1.2; l.RustAmt = 0.15; l.BrightAmt = 0.95; l.CraterAmt = 0.15; l.RayAmt = 0.0; l.NoFrost = true; break;
                case 25: // moderate taupe-brown with darker patches and a big dark-rayed crater (real: Qiedea IY-N c8-1 A 5, 595 K); the body's own hash picks the olive-green variant (A 4: grey-brown with olive-green patches and orange-brown flecks)
                    if (((hash >> 8) & 1) == 0)
                    { l.Light = rgb(122, 108, 96); l.Dark = rgb(84, 92, 66); l.Accent = rgb(112, 84, 62); l.Bright = rgb(98, 110, 74);
                      l.Contrast = 0.9; l.RustAmt = 0.35; l.BrightAmt = 0.5; l.CraterAmt = 0.5; l.RayAmt = -0.9; }
                    else
                    { l.Light = rgb(140, 124, 112); l.Dark = rgb(92, 84, 76); l.Accent = rgb(104, 92, 82); l.Bright = rgb(158, 140, 126);
                      l.Contrast = 0.7; l.RustAmt = 0.2; l.BrightAmt = 0.3; l.CraterAmt = 0.5; l.RayAmt = -0.9; }
                    l.NoFrost = true; break;
                case 29: // Mars-like rust-orange with dark charcoal patches and almost no craters (real: Qiedea UU-H b16-3 1, 814 K, airless)
                    l.Light = rgb(176, 92, 60); l.Dark = rgb(120, 64, 48); l.Accent = rgb(62, 52, 50); l.Bright = rgb(196, 116, 84);
                    l.Contrast = 0.8; l.RustAmt = 0.55; l.BrightAmt = 0.25; l.CraterAmt = 0.1; l.RayAmt = 0.1; l.NoFrost = true; break;
                case 28: // dark brick red with ragged grey-tan patches and few craters (real: Qiedea UP-V d3-0 C 5, 475 K, airless; UG-P c8-4 A 2, 201 K, thin atmosphere: rust-red and tan patchwork)
                    l.Light = rgb(132, 62, 52); l.Dark = rgb(84, 42, 40); l.Accent = rgb(150, 128, 112); l.Bright = rgb(176, 156, 136);
                    l.Contrast = 0.9; l.RustAmt = 0.5; l.BrightAmt = 0.6; l.CraterAmt = 0.25; l.RayAmt = -0.8; l.NoFrost = true; break;
                case 22: // dusky blue-grey ground with ragged salmon-orange patches, a ray crater and a blue limb (real: Qiedea ER-U d3-6 1, 361 K, thin SO2)
                    l.Light = rgb(104, 102, 116); l.Dark = rgb(70, 68, 84); l.Accent = rgb(86, 80, 90); l.Bright = rgb(212, 138, 104);
                    l.Contrast = 0.8; l.RustAmt = 0.4; l.BrightAmt = 0.8; l.CraterAmt = 0.3; l.RayAmt = -0.8; l.NoFrost = true; l.AtmGlow = Math.Max(l.AtmGlow, 0.55); break;
                case 23: // blue-grey with white frost-like patches and big craters with long dark rays (real: Qiedea ER-U d3-6 3, 310 K, thin SO2)
                    l.Light = rgb(120, 126, 142); l.Dark = rgb(86, 92, 108); l.Accent = rgb(60, 70, 66); l.Bright = rgb(226, 230, 236);
                    l.Contrast = 0.7; l.RustAmt = 0.15; l.BrightAmt = 0.8; l.CraterAmt = 0.9; l.RayAmt = -1.0; l.NoFrost = true; l.AtmGlow = Math.Max(l.AtmGlow, 0.5); break;
                case 24: // pale peach with grey-brown blotches and one rayed crater (real: Qiedea ER-U d3-6 4, 308 K, thin SO2)
                    l.Light = rgb(214, 162, 126); l.Dark = rgb(150, 118, 96); l.Accent = rgb(118, 100, 86); l.Bright = rgb(234, 202, 166);
                    l.Contrast = 0.55; l.RustAmt = 0.25; l.BrightAmt = 0.55; l.CraterAmt = 0.6; l.RayAmt = -0.9; l.NoFrost = true; break;
                case 26: // even pale grey-tan ground with grey blotches, tiny red-brown flecks and a big crater with long dark rays (real: Qiedea HD-O c8-2 2, HMC, 439 K, 0.27 g)
                    l.Light = rgb(152, 140, 128); l.Dark = rgb(118, 114, 106); l.Accent = rgb(110, 56, 48); l.Bright = rgb(166, 152, 138);
                    l.Contrast = 0.45; l.RustAmt = 0.25; l.BrightAmt = 0.1; l.CraterAmt = 0.35; l.RayAmt = -0.9; l.NoFrost = true; break;
                case 27: // dark grey-brown with maroon patches and small pale flecks, fine grain (real: Qiedea HD-O c8-2 1, HMC, 579 K, 0.10 g)
                    l.Light = rgb(92, 84, 80); l.Dark = rgb(58, 52, 50); l.Accent = rgb(104, 46, 46); l.Bright = rgb(180, 176, 170);
                    l.Contrast = 0.8; l.RustAmt = 0.7; l.BrightAmt = 0.45; l.CraterAmt = 0.3; l.RayAmt = 0.0; l.NoFrost = true; break;
                case 17: // olive base with lavender-grey and tan-pink patches, a fine camouflage pattern (real: SU-M c8-1 B 2)
                    l.Light = rgb(128, 126, 94); l.Dark = rgb(94, 98, 68); l.Accent = rgb(118, 108, 128); l.Bright = rgb(160, 140, 114);
                    l.Contrast = 0.6; l.RustAmt = 0.5; l.BrightAmt = 0.6; l.CraterAmt = 0.2; l.RayAmt = 0.0; break;
                case 30: // pale grey-white with ragged dark grey and olive-green patches, few craters (real: Qiedea ZK-F c14-3 B 1, 276 K, airless; EU-K c10-0 A 1 was the same family)
                    l.Light = rgb(160, 154, 146); l.Dark = rgb(108, 102, 96); l.Accent = rgb(100, 100, 60); l.Bright = rgb(180, 176, 168);
                    l.Contrast = 0.8; l.RustAmt = 0.55; l.BrightAmt = 0.3; l.CraterAmt = 0.15; l.RayAmt = 0.0; l.NoFrost = true; break;
                case 31: // flat dark olive-grey, almost featureless, faint rim (real: Qiedea ZK-F c14-3 B 4, thin ammonia, 164 K)
                    l.Light = rgb(74, 80, 64); l.Dark = rgb(58, 64, 50); l.Accent = rgb(62, 70, 56); l.Bright = rgb(82, 88, 70);
                    l.Contrast = 0.3; l.RustAmt = 0.2; l.BrightAmt = 0.05; l.CraterAmt = 0.05; l.RayAmt = 0.0; l.NoFrost = true; l.AtmGlow = 0.15; break;
                case 12: // pale grey-white with small rust-brown streaks and many tiny craters (real: Qiedea EU-K c10-0 A 1, DJ-M c9-2 2)
                    l.Light = rgb(198, 194, 188); l.Dark = rgb(150, 146, 140); l.Accent = rgb(118, 78, 68); l.Bright = rgb(230, 228, 222);
                    l.Contrast = 0.5; l.RustAmt = 0.8; l.BrightAmt = 0.4; l.CraterAmt = 0.8; l.RayAmt = 0.1; break;
                case 13: // olive-green with large bright sulphur-yellow patches and dark brown blotches (real: Qiedea GI-X b19-0 3, AH-T d4-6 B 2 a)
                    l.Light = rgb(120, 118, 70); l.Dark = rgb(82, 90, 52); l.Accent = rgb(70, 56, 40); l.Bright = rgb(224, 218, 112);   // darker olive base: the first version was yellow overall
                    l.Contrast = 0.9; l.RustAmt = 0.5; l.BrightAmt = 0.5; l.CraterAmt = 0.3; l.RayAmt = 0.3; break;
                case 14: // warm sandy cream-tan with grey-brown and rust patches and a rayed crater (real: Qiedea FX-S d4-0 1 paler, 2 more tan)
                    l.Light = rgb(208, 178, 140); l.Dark = rgb(152, 130, 106); l.Accent = rgb(122, 92, 72); l.Bright = rgb(232, 210, 178);
                    l.Contrast = 0.55; l.RustAmt = 0.5; l.BrightAmt = 0.5; l.CraterAmt = 0.9; l.RayAmt = 0.9; break;
                default: // salmon-orange with brown mottling, grey-green flakes and dark-spoked craters (real: Qiedea FX-S d4-0 3 was darker and greyer)
                    l.Light = rgb(156, 116, 90); l.Dark = rgb(80, 60, 48); l.Accent = rgb(90, 92, 70); l.Bright = rgb(138, 128, 104);
                    l.Contrast = 0.6; l.RustAmt = 0.35; l.BrightAmt = 0.35; l.CraterAmt = 0.9; l.RayAmt = -0.9; break;
            }

            if (held is not null) l.CraterAmt = held.Value.Crater;
            else if (lean is not null) l.CraterAmt = 0.25 * l.CraterAmt + 0.75 * lean.Value.Crater;
            if (iconCode == "HMC") ConfirmedLooks.Drawn(detail.BodyName, look, l.CraterAmt);
            if (redLit) l.NoFrost = true;
            // Airless high-metal bodies round an L dwarf: Qiedea GL-V b22-2 B 1 (196 K, 0 Pa, L 1421 K) was a bright Mars-like orange-red with darker rust patches, fine grain and a
            // dark-rayed crater, while its neighbours B 2 and B 3 with a trace of atmosphere were right as the flat red-tinted grey-brown. Game colours, so no tint on top.
            if (redLit && iconCode == "HMC" && detail.SurfacePressure <= 0 && starK >= 1300 && !HmcRightKeep.Contains(detail.BodyName ?? ""))
            {
                l.Light = rgb(204, 96, 70); l.Dark = rgb(166, 72, 54); l.Accent = rgb(136, 56, 42); l.Bright = rgb(222, 124, 92);
                l.Contrast = 0.5; l.RustAmt = 0.45; l.BrightAmt = 0.45; l.CraterAmt = 0.3; l.RayAmt = -0.8; l.Pretinted = true;
            }
            // Frost on the cold bodies: small polar patches at most. The first version covered whole hemispheres, but the real airless cold bodies
            // (Qiedea FX-S d4-0 4, 5 and 6 at 232 / 196 / 173 K) showed none or one small polar patch.
            if (temp > 0 && temp < 250 && !l.NoFrost)
                l.IceAmt = 0.08 + 0.22 * (((hash >> 9) % 100) / 100.0);
            // No glowing flecks on hot magma-volcanic landable bodies: two real ones (Qiedea ZW-R d5-22 C 1, 864 K, and the Metal-rich B 1, 1153 K) show none in
            // game. (The non-landable lava worlds above 1,500 K keep their glow - that one was matched to a real body.)
            return l;
        }

        // Landable METAL-RICH bodies. One real example so far - Qiedea ZW-R d5-22 B 1 (airless, tidally locked, 1153 K, 100% metal, iron 35% / nickel
        // 26% / chromium 16%, metallic magma volcanism): a deep red-brown surface with dark charcoal patches, a cracked polygon texture and one big
        // crater with long soft rays - and no glowing flecks even though it is far above 1000 K. Treated as the default look for the class
        // (a hypothesis), with a small name-hash shift in redness so neighbours do not look cloned.
        private static LandableWorldLook GetMetalRichLandableLook(BodyScanDetail detail, int hash, double starK = 0)
        {
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            int shift = (hash >> 5) % 5 - 2;   // -2..2: redder or browner
            var l = new LandableWorldLook
            {
                Light = rgb(142 + shift * 4, 66 - shift * 2, 56 - shift * 3), Dark = rgb(104 + shift * 3, 52, 48),
                Accent = rgb(58, 52, 50), Bright = rgb(168, 86, 76), Ice = rgb(206, 226, 238), Hot = rgb(255, 120, 40),
                Seed = (hash % 5000) / 100.0 + 1.0,
                Tilt = (((hash >> 3) % 100) / 100.0 - 0.5) * 0.35,
                Pitch = (((hash >> 12) % 9) - 4) * 0.08,
                Mottle = 0.85 + ((hash >> 7) % 40) / 100.0,
                AtmGlow = ThinAtmGlow(detail, 0.30),
                Contrast = 0.5, RustAmt = 0.55, BrightAmt = 0.0, CraterAmt = 0.6, RayAmt = 0.9, HotAmt = 0.0,
            };
            // The brick red is a grey metal seen under an M0 star's red light (Qiedea ZW-R d5-22 B 1). Under a hot blue-white star the same class is blue-grey
            // (Qiedea EB-X e1-0 3 a and 3 b, B7), so for hot stars start from the neutral grey and let ApplyStarTint colour it.
            if (starK >= StarTintMinK)
            {
                l.Light = rgb(150, 146, 142); l.Dark = rgb(96, 92, 90); l.Accent = rgb(62, 60, 60); l.Bright = rgb(176, 172, 168);
                l.Contrast = 0.55; l.RustAmt = 0.2; l.CraterAmt = 0.7; l.RayAmt = 0.4;
            }
            // Under an A star cooler than the tint line (a real A9, 7712 K: Qiedea OS-T d3-2 1, 1030 K, 68 ls away) the body is neither brick red nor blue-grey but a dark mauve-grey
            // with muted red-brown flecks, pale pink-grey patches and big craters with long pale rays.
            else if (starK >= 6500)
            {
                l.Light = rgb(126, 112, 118); l.Dark = rgb(82, 70, 76); l.Accent = rgb(134, 80, 72); l.Bright = rgb(184, 156, 164);
                l.Contrast = 0.7; l.RustAmt = 0.5; l.BrightAmt = 0.35; l.CraterAmt = 0.9; l.RayAmt = 0.9;
            }
            // About half of them are patchy (real: Qiedea TU-M c8-0 A 1, 1167 K): a darker brick-red base with charcoal basins and scattered bright
            // orange-salmon patches, a big shallow crater and no rays; the other half stay plain (ZW-R d5-22 B 1). Not under hot blue-white stars (neutral base above).
            if (starK < 6500 && ((hash >> 10) & 1) == 1)
            {
                l.Light = rgb(114, 58, 48); l.Dark = rgb(62, 40, 38); l.Accent = rgb(50, 46, 46); l.Bright = rgb(216, 134, 94);
                l.Contrast = 0.85; l.RustAmt = 0.3; l.BrightAmt = 0.2; l.CraterAmt = 0.5; l.RayAmt = 0.0;
            }
            // A third look for about a quarter of them: a brown-grey base with tan-salmon patches, olive-grey blotches, small red flecks and pale-rayed craters
            // (real: Qiedea MH-V d2-2 2, 1135 K, G7 star; its neighbour MH-V d2-2 1 was the patchy brick red above).
            else if (starK < 6500 && ((hash >> 11) & 1) == 1)
            {
                l.Light = rgb(118, 98, 92); l.Dark = rgb(76, 62, 58); l.Accent = rgb(112, 84, 70); l.Bright = rgb(196, 158, 132);
                l.Contrast = 0.8; l.RustAmt = 0.55; l.BrightAmt = 0.45; l.CraterAmt = 0.6; l.RayAmt = 0.4;
            }
            // 2026-11-23, from the verdict log. Small metal-rich bodies were lumpy grey-tan, not brick red (Qiedea UP-V d3-0 C 1, 246 km; EB-X e1-0 3 a, 187 km, blue-grey), while the brick-red matches
            // were 550 km and up. Some mid-size ones were grey-brown (Qiedea IY-N c8-1 A 1, plain; EI-O c8-1 A 1, with ragged brick-red blotches and no craters), so two in five of those draw that.
            bool mrMatched = detail.BodyName is "Qiedea ZW-R d5-22 B 1" or "Qiedea TU-M c8-0 A 1" or "Qiedea ST-P c6-0 B 1" or "Qiedea MH-V d2-2 1" or "Qiedea MH-V d2-2 2";
            double radKm = detail.Radius / 1000.0;
            if (!mrMatched && starK < StarTintMinK && radKm > 0 && radKm < 350)
            {
                l.Light = rgb(142, 132, 118); l.Dark = rgb(96, 88, 78); l.Accent = rgb(112, 100, 86); l.Bright = rgb(172, 162, 148);
                l.Contrast = 0.6; l.RustAmt = 0.15; l.BrightAmt = 0.2; l.CraterAmt = 0.8; l.RayAmt = 0.9;
            }
            else if (!mrMatched && starK < 6500 && radKm >= 900 && radKm <= 3000 && ((hash >> 13) % 10) < 4)
            {
                l.Light = rgb(114, 102, 94); l.Dark = rgb(72, 64, 60); l.Accent = rgb(142, 66, 54); l.Bright = rgb(150, 80, 64);
                l.Contrast = 0.7; l.RustAmt = 0.65; l.BrightAmt = 0.3; l.CraterAmt = 0.05; l.RayAmt = 0.0;
            }
            if (detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 250)
                l.IceAmt = 0.08 + 0.22 * (((hash >> 9) % 100) / 100.0);   // small polar patches only (the first version gave a big cap: Qiedea TU-M c8-0 C 5 a has none)
            return l;
        }

        // Landable ICY bodies, calibrated against nine real in-game screenshots (matched to journal scans).
        // All nine carry the same composition (about 69% ice; sulphur ~23%, carbon ~19%, iron ~16%) yet
        // range from near-white to a dark charcoal, so - as with the landable HMC bodies - colour comes
        // from curated looks picked by a stable name hash (only the coldest bodies, ~27 K, lean towards the
        // light grey cratered look). The coloured blotches of real icy worlds (teal, mint, tan, gold) are
        // rendered through the shader's "pale patch" layer, and icy surfaces are glossy, so every look also
        // carries a sun-glint.
        // Icy bodies whose legacy look was marked "render looks right" in game: they keep it (Qiedea GN-P c7-0 B 8 and B 1).
        // Icy bodies marked RIGHT in the verdict log whose picks must not be moved by later weight changes.
        private static readonly HashSet<string> IcyKeepLook = new HashSet<string> { "Qiedea PN-E b17-1 2", "Qiedea AL-W d2-5 6", "Qiedea IY-N c8-1 AB 1 a", "Qiedea GN-P c7-0 A 1", "Qiedea GN-P c7-0 B 8", "Qiedea GN-P c7-0 B 1" };
        // Hot thick-atmosphere bodies marked right or close before the 2026-12-19 cloud-deck rule: they keep the older looks.
        private static readonly HashSet<string> PastelKeep = new HashSet<string> { "Eafots QD-S b31-3 D 1" };   // RIGHT or CLOSE cold thick-atmosphere bodies that keep their older looks
        private static readonly HashSet<string> StormRampKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { };   // RIGHT bodies that keep their older storm ground colour (filled from the LookHarness check)
        private static readonly HashSet<string> StormKeep = new HashSet<string> { "Qiedea UP-V d3-3 2", "Qiedea UP-V d3-5 B 2", "Qiedea UP-V d3-5 B 3", "Qiedea XP-H b16-1 B 5", "Scheau Phoe RT-O d7-0 AB 6" };   // RIGHT or CLOSE thin-atmosphere high-metal bodies that keep the old surface style
        private static readonly HashSet<string> HotDeckKeep =new HashSet<string> { "Qiedea SA-U d4-21 1", "Qiedea TA-U d4-50 AB 3", "Soul Sector MX-U c2-16 A 2", "Soul Sector JM-W d1-80 2", "Eafots TC-M d7-32 A 3" };
        private static readonly HashSet<string> IcyConfirmedLegacy = new HashSet<string> { "Qiedea GN-P c7-0 B 8", "Qiedea GN-P c7-0 B 1" };

        // Icy bodies marked RIGHT on a parametric look (verdict log, 2026-11-23): the three newer tones below never replace theirs.
        private static readonly HashSet<string> IcyRightKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Qiedea ZK-H b16-0 4", "Qiedea BW-F b17-0 8 a", "Qiedea XP-H b16-1 A 3 a", "Qiedea TA-G b17-2 B 3", "Qiedea TA-G b17-2 B 4", "Qiedea TA-G b17-3 B 2", "Qiedea TA-G b17-3 B 5",
            "Qiedea TA-G b17-3 B 4", "Qiedea MR-K a35-0 7", "Qiedea OX-I a36-0 1", "Qiedea QD-H a37-0 5", "Qiedea XV-B a40-1 7",
        };

        // Icy bodies marked right before the 2026-12-02 white-family change: they keep the old white looks and the old one-in-two white share (filled from the LookHarness check).
        private static readonly HashSet<string> IcyWhiteOldLook = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Hypoae Ain ZO-V b29-2 B 4", "Qiedea GL-V b22-2 B 4" };
        private static readonly HashSet<string> IcyWhiteOldShare = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Hypoae Ain ZO-V b29-2 B 4", "Qiedea GL-V b22-2 B 4" };

        // Icy bodies marked right before the 2026-12-03 crust family: they keep the pick they had (filled from the LookHarness check).
        private static readonly HashSet<string> IcyPreCrust = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { };

        // Icy crust family (2026-12-03), the overhaul after the Eafots QD-S b31-2 moons (31-223 K, every one wrong or close). Across b31-1, b31-2 and b31-3 the game's icy
        // moons were bright, smooth crust whatever the temperature, and the detail was never the app's grey cloud and spoke craters: it was belts of fine, nearly straight,
        // nearly parallel dark scratches (lineae), large dark-brown patches broken into slabs, wide orange-salmon or tan regions full of scratches, sparse dark fleck clusters,
        // and now and then blue patches. A minority were grey, dark maroon or rust-brown. Craters are few and small, rays rare. Base colours, so the star tint applies.
        // Crust-family bodies marked right before the 2026-12-05 reweighting: they keep the first weights (filled from the LookHarness check).
        private static readonly HashSet<string> IcyCrustV1 = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Eafots TO-Q b32-2 7" };
        // Icy bodies under a thick atmosphere marked right before the 2026-12-05 white-shell change: they keep the old shell (and thin argon its ivory).
        private static readonly HashSet<string> IcyAtmoWhiteOld = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { };

        private static void ApplyIcyCrustLook(LandableWorldLook l, int hash, string? bodyName = null)
        {
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            uint m = (uint)hash * 0x27D4EB2Fu; m ^= m >> 15; m *= 0x85EBCA6Bu; m ^= m >> 13;
            int Roll(int shift, int n) => (int)((m >> shift) % (uint)n);
            double R(int shift) => Roll(shift, 1000) / 1000.0;
            int Pick(int roll, params int[] w) { int t = 0; for (int i = 0; i < w.Length; i++) { t += w[i]; if (roll < t) return i; } return w.Length - 1; }

            l.Light = rgb(242, 242, 240); l.Dark = rgb(216, 218, 220); l.Contrast = 0.20 + 0.12 * R(3); l.Smooth = 0.75;
            l.Bright = rgb(226, 228, 230); l.BrightAmt = 0; l.Accent = rgb(90, 62, 54); l.RustAmt = 0;
            l.LineAmt = 0; l.LineFine = 1.0; l.IceAmt = 0; l.Lineae = 0; l.RegionAmt = 0;
            l.SpecAmt = 0.35; l.CraterAmt = 0.08 + 0.22 * R(6); l.RayAmt = Roll(9, 100) < 6 ? 0.4 : 0.0;
            Color[] scratch = { rgb(92, 60, 50), rgb(112, 64, 58), rgb(74, 68, 68), rgb(120, 82, 62) };   // dark brown, maroon, charcoal, umber
            l.Ice = scratch[Pick(Roll(12, 100), 45, 20, 20, 15)];
            // 2026-12-05 weights: the Eafots SO-Q b32-3, TO-Q b32-2 and RT-Q b32-3 moons were dark charcoal or brown 4 times in 9 (the first weights gave dark about 1 in 6),
            // and three of the light ones carried coloured vein networks (blue, aqua, yellow-green), so two cases were added and the white ones trimmed.
            int caseNo = IcyCrustV1.Contains(bodyName ?? "")
                ? Pick(Roll(16, 100), 18, 22, 14, 12, 12, 6, 8, 8)
                : Pick(Roll(16, 100), 14, 16, 10, 10, 8, 4, 12, 8, 8, 10);
            switch (caseNo)
            {
                case 8: // coloured vein networks: ragged branching veins with grain clusters, on white or (1 in 3) grey (TO-Q b32-2 5 blue, 4 aqua on grey, 2 yellow-green)
                    {
                        Color[] vein = { rgb(58, 96, 168), rgb(112, 196, 184), rgb(168, 168, 70) };
                        Color vc = vein[Pick(Roll(22, 100), 45, 30, 25)];
                        if (Roll(25, 100) < 33) { l.Light = rgb(168, 168, 166); l.Dark = rgb(140, 140, 140); l.Contrast = 0.45; l.Smooth = 0.5; }
                        l.Ice = vc; l.LineAmt = 1.0; l.LineFine = 1.0; l.Accent = vc; l.RustAmt = 0.65 + 0.25 * R(20); l.Lineae = 0;
                    }
                    break;
                case 9: // dark charcoal or brown-charcoal ice with lighter grey mottled patches and dark cracks (SO-Q b32-3 7 b, 7 c, 7 d)
                    {
                        bool brown = Roll(22, 100) < 35, black = Roll(25, 100) < 30;
                        l.Light = black ? rgb(52, 50, 48) : brown ? rgb(84, 72, 64) : rgb(80, 78, 76); l.Dark = black ? rgb(38, 36, 36) : brown ? rgb(60, 52, 46) : rgb(58, 56, 56);
                        l.Contrast = 0.5; l.Smooth = 0.3; l.Bright = rgb(122, 120, 118); l.BrightAmt = 0.5 + 0.2 * R(20); l.Ice = rgb(26, 24, 24); l.Lineae = 0.5;
                        l.SpecAmt = 0.3; l.CraterAmt = 0.25 + 0.3 * R(6);
                    }
                    break;
                case 0: // plain, soft blue-grey blotches, a few faint scratches (b31-2 4 a, 13 e)
                    l.Bright = rgb(214, 220, 226); l.BrightAmt = 0.45; l.Lineae = 0.25 * R(20); l.Contrast = 0.25 + 0.10 * R(3); break;
                case 1: // dense belts of dark scratches, small dark grain clusters (b31-2 12 d, 13 d, 3)
                    l.Lineae = 0.75 + 0.25 * R(20); l.Accent = l.Ice; l.RustAmt = 0.3; break;
                case 2: // wide orange-salmon or tan regions full of scratches (b31-2 12 a, 13 a)
                    {
                        Color[] reg = { rgb(232, 150, 110), rgb(224, 128, 96), rgb(214, 184, 150) };
                        l.Region = reg[Pick(Roll(22, 100), 45, 30, 25)]; l.RegionAmt = 0.6 + 0.3 * R(25); l.Lineae = 0.5 + 0.4 * R(20);
                    }
                    break;
                case 3: // large dark-brown patches broken into slabs, scratched; sometimes a tan region too (b31-2 12 c, 13 f)
                    l.Bright = rgb(86, 56, 44); l.BrightAmt = 0.55 + 0.35 * R(22); l.Lineae = 0.7 + 0.3 * R(20); l.Ice = rgb(80, 52, 42);
                    if (Roll(25, 100) < 40) { l.Region = rgb(222, 196, 160); l.RegionAmt = 0.5; }
                    break;
                case 4: // sparse dark fleck clusters (b31-2 6, b31-1 1 a and 1 d)
                    l.Accent = Roll(22, 100) < 60 ? rgb(96, 56, 52) : rgb(70, 66, 66); l.RustAmt = 0.6 + 0.3 * R(25); l.Lineae = 0.2 * R(20); break;
                case 5: // blue or teal patches (b31-1 1 c)
                    l.Bright = Roll(22, 100) < 60 ? rgb(132, 166, 204) : rgb(128, 178, 176); l.BrightAmt = 0.7; l.Lineae = 0.3; l.Ice = rgb(96, 120, 150); break;
                case 6: // grey crust with pale patches, sometimes an orange region (b31-2 13 b, b31-3 ABCD 1 a and e)
                    {
                        int tone = Roll(22, 100); bool dk = tone < 12, pale = tone >= 12 && tone < 50;   // the dark grey was WRONG on 9 of 11 bodies (QR-N d6-5 5 a, EC-C A 9 d: pale in game; A 8 c: tan), so most of its share is pale ice now
                        l.Light = dk ? rgb(112, 112, 114) : rgb(168, 168, 170); l.Dark = dk ? rgb(84, 84, 86) : rgb(138, 138, 140); l.Contrast = 0.5; l.Smooth = 0.4;
                        l.Bright = rgb(206, 208, 210); l.BrightAmt = 0.6; l.Ice = rgb(50, 46, 46); l.Lineae = 0.4 * R(20); l.CraterAmt = 0.3 + 0.4 * R(6);
                        if (pale) { l.Light = rgb(234, 234, 232); l.Dark = rgb(212, 214, 216); l.Contrast = 0.3; l.Smooth = 0.7; l.Bright = rgb(222, 224, 226); l.BrightAmt = 0.4; l.Lineae = 0.1 * R(20); l.CraterAmt = 0.1 + 0.2 * R(6); }
                        else if (Roll(25, 100) < 45) { l.Region = rgb(214, 120, 86); l.RegionAmt = 0.75; l.Lineae = 0.6; }
                    }
                    break;
                default: // dark maroon or rust-brown with tan patches (b31-2 12 b, 4)
                    {
                        bool rust = Roll(22, 100) < 45;
                        l.Light = rust ? rgb(150, 84, 70) : rgb(112, 58, 52); l.Dark = rust ? rgb(116, 64, 54) : rgb(78, 40, 38); l.Contrast = 0.5; l.Smooth = 0.4;
                        l.Bright = rgb(214, 170, 120); l.BrightAmt = rust ? 0.2 : 0.6; l.Ice = rgb(60, 34, 30); l.Lineae = 0.35; l.SpecAmt = 0.5; l.CraterAmt = 0.3 + 0.3 * R(6);
                    }
                    break;
            }
        }

        // Parametric icy look: base tone x accent colour x accent form x crater density, all from the name hash. Weights follow the 21 icy moons of QB-C b17-0
        // (near-white 6, pale grey 6, mid grey 3, charcoal 1, dark red-brown 1, dark teal 1, plus mixes): a guess at the real spread, not a measured one.
        // Dim mauve-purple ice with black cracks: the look of icy bodies lit by a Y dwarf (real: Qiedea XV-B a40-1 5, Y 461 K; AI-Y a41-2 4, Y 576 K). The colours are as seen in game, so no star tint on top.
        private static void SetRedLitPurple(LandableWorldLook l)
        {
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            l.Light = rgb(100, 70, 92); l.Dark = rgb(66, 44, 60); l.Bright = rgb(122, 90, 114); l.BrightAmt = 0.4; l.Accent = rgb(24, 14, 20); l.RustAmt = 0.55;
            l.Ice = rgb(16, 8, 12); l.LineAmt = 1.0; l.LineFine = 1.0; l.Contrast = 0.7; l.CraterAmt = 0.1; l.RayAmt = 0.05; l.SpecAmt = 0.3; l.Pretinted = true;
            // Already as dim as the game drew them (both real ones are far out from a Y dwarf), so no distance dimming on top.
            l.GameLit = true;
        }

        // useSalmonWhite: set when the pick should be the white-with-salmon-patches look (9) instead; the caller draws that one.
        private static void ApplyParametricIcyLook(LandableWorldLook l, int hash, out bool useSalmonWhite, string? bodyName = null, bool coldWhite = false, double starK = 0)
        {
            useSalmonWhite = false;
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            bool redLit = starK > 0 && starK < LowStarTintMaxK;
            uint m = (uint)hash * 2654435761u; m ^= m >> 15; m *= 2246822519u; m ^= m >> 13;
            int Roll(int shift, int n) => (int)((m >> shift) % (uint)n);
            int Pick(int roll, params int[] w) { int t = 0; for (int i = 0; i < w.Length; i++) { t += w[i]; if (roll < t) return i; } return w.Length - 1; }

            // near-white, pale grey, mid grey, charcoal, dark red-brown, dark teal; then the coloured grounds added from the 2026-10-27/28 pairs:
            // peach-tan, grey-taupe, blue-grey, mint-white, dark slate
            int tone = Pick(Roll(0, 100), 20, 20, 12, 6, 6, 6, 7, 7, 7, 5, 4);
            Color[] light = { rgb(236, 235, 232), rgb(214, 216, 214), rgb(176, 178, 178), rgb(120, 120, 118), rgb(118, 76, 70), rgb(96, 110, 112),
                              rgb(208, 166, 130), rgb(152, 142, 132), rgb(146, 156, 168), rgb(226, 232, 232), rgb(104, 112, 118) };
            Color[] dark = { rgb(214, 213, 210), rgb(170, 172, 172), rgb(120, 122, 122), rgb(70, 70, 70), rgb(70, 48, 46), rgb(54, 60, 60),
                             rgb(152, 118, 94), rgb(112, 106, 100), rgb(102, 112, 126), rgb(186, 200, 204), rgb(62, 70, 76) };
            // Three looks added 2026-11-23 from the wrong marks of Qiedea QJ-F a38-0 3, XV-B a40-1 5 and WV-B a40-1 4 (about 19% of icy bodies between them). Drawn through the same
            // organic shader layers as the other tones (ragged patches, wandering fine cracks), not with hard shapes.
            {
                uint m2 = (uint)hash * 0x9E3779B1u; m2 ^= m2 >> 16; m2 *= 0x85EBCA6Bu; m2 ^= m2 >> 13;
                int nr = (int)(m2 % 100);
                // 2026-12-02, the eight icy moons of Eafots QD-S b31-1 (81-93 K, K star): seven were bright, smooth near-white ice; what varied was a sparse accent in sharp fine-grained
                // clusters (maroon flecks on 1 a and 1 d, orange on 1 b, wide blue-teal patches on 1 c, dark green on 2 b, charcoal crack clusters on 1 f, soft grey basins on 1 f a),
                // small plain craters and hardly any rays. The app drew grey cloudy mottle and stark white spoke craters. Bodies already marked right keep the older white looks.
                if (coldWhite && !IcyWhiteOldLook.Contains(bodyName ?? ""))
                {
                    l.Light = rgb(238, 238, 236); l.Dark = rgb(214, 215, 216); l.Bright = rgb(240, 240, 238); l.BrightAmt = 0.0; l.Accent = rgb(56, 54, 54); l.RustAmt = 0.0;
                    l.Ice = rgb(48, 48, 50); l.LineAmt = 0.0; l.LineFine = 1.0; l.Contrast = 0.22 + 0.12 * Roll(3, 100) / 100.0;
                    l.SpecAmt = 0.4; l.CraterAmt = 0.15 + 0.35 * Roll(6, 100) / 100.0; l.RayAmt = Roll(9, 100) < 20 ? 0.3 : 0.0;
                    switch (Pick(Roll(21, 100), 24, 16, 12, 12, 18, 18))
                    {
                        case 0: // maroon-brown fleck clusters, sometimes over soft mauve-grey basins (1 a, 1 d)
                            l.Accent = rgb(104, 58, 60); l.RustAmt = 0.65 + 0.25 * Roll(8, 100) / 100.0;
                            if (Roll(15, 100) < 45) { l.Bright = rgb(186, 178, 180); l.BrightAmt = 0.45; }
                            break;
                        case 1: // wide blue and teal patches (1 c)
                            l.Bright = Roll(15, 100) < 60 ? rgb(132, 166, 204) : rgb(128, 178, 176); l.BrightAmt = 0.75 + 0.2 * Roll(8, 100) / 100.0;
                            l.Accent = rgb(92, 124, 168); l.RustAmt = 0.35; break;
                        case 2: // sparse orange-salmon flecks (1 b)
                            l.Accent = rgb(226, 142, 100); l.RustAmt = 0.55 + 0.2 * Roll(8, 100) / 100.0; l.Bright = rgb(206, 208, 208); l.BrightAmt = 0.4; break;
                        case 3: // dark green clusters with long grey cracks (2 b)
                            l.Accent = rgb(78, 108, 82); l.RustAmt = 0.7; l.Ice = rgb(120, 130, 128); l.LineAmt = 0.6; break;
                        case 4: // charcoal crack clusters (1 f)
                            l.Accent = rgb(66, 66, 70); l.RustAmt = 0.6; l.Ice = rgb(84, 84, 88); l.LineAmt = 0.7; break;
                        default: // plain, with soft blue-grey basins and faint cracks (1 f a)
                            l.Bright = rgb(196, 202, 208); l.BrightAmt = 0.55; l.Ice = rgb(150, 156, 160); l.LineAmt = 0.45; break;
                    }
                    return;
                }
                if (coldWhite)
                {
                    // Icy bodies of 40-125 K were white or grey-white in game every time (Qiedea YT-D b17-0 6, SS-F b16-0 4, QJ-F a38-0 3 with brown veins, KG-O c9-0 C 9 with blue crevasse patches and a rayed crater).
                    l.SpecAmt = 0.4; l.RayAmt = ((hash >> 20) & 1) == 1 ? 0.8 : 0.05; l.CraterAmt = 0.15;
                    if (((hash >> 19) & 1) == 0)
                    {
                        l.Light = rgb(236, 235, 232); l.Dark = rgb(204, 205, 204); l.Bright = rgb(214, 220, 224); l.BrightAmt = 0.4; l.Accent = rgb(108, 72, 64); l.RustAmt = 0.55;
                        l.Ice = rgb(104, 68, 60); l.LineAmt = 1.0; l.LineFine = 1.0; l.Contrast = 0.4;
                    }
                    else
                    {
                        l.Light = rgb(184, 184, 190); l.Dark = rgb(150, 152, 160); l.Bright = rgb(78, 126, 162); l.BrightAmt = 0.55; l.Accent = rgb(70, 100, 130); l.RustAmt = 0.45;
                        l.Ice = rgb(70, 110, 150); l.LineAmt = 0.9; l.LineFine = 1.0; l.Contrast = 0.45;
                    }
                    return;
                }
                if (nr < 19 && !IcyRightKeep.Contains(bodyName ?? ""))
                {
                    l.SpecAmt = 0.4; l.RayAmt = 0.05;
                    if (nr < 8)   // white snow with dark brown ragged veins (real: QJ-F a38-0 3, 47 K)
                    {
                        l.Light = rgb(236, 235, 232); l.Dark = rgb(204, 205, 204); l.Bright = rgb(214, 220, 224); l.BrightAmt = 0.4; l.Accent = rgb(108, 72, 64); l.RustAmt = 0.55;
                        l.Ice = rgb(104, 68, 60); l.LineAmt = 1.0; l.LineFine = 1.0; l.Contrast = 0.4; l.CraterAmt = 0.1;
                    }
                    // 2026-11-25: the purple and red-brown tones came from bodies lit by a Y dwarf (XV-B a40-1, 461 K) and an L dwarf (WV-B a40-1, 1472 K). Under an ordinary star
                    // (Qiedea SA-U d4-21 5 a, G star, 83 K) the purple pick was wrong: that body was neutral grey with dark charcoal patches and a rayed crater, so that is what they draw there.
                    else if (!redLit)
                    {
                        l.Light = rgb(172, 172, 172); l.Dark = rgb(124, 124, 124); l.Bright = rgb(222, 224, 224); l.BrightAmt = 0.5; l.Accent = rgb(58, 58, 58); l.RustAmt = 0.6;
                        l.Ice = rgb(48, 48, 50); l.Contrast = 0.75; l.CraterAmt = 0.3; l.RayAmt = 0.7; l.SpecAmt = 0.3;
                    }
                    else if (nr < 13 && starK < 1300)   // purple with black cracks (real: XV-B a40-1 5, 20 K, Y dwarf); L dwarfs light ice pink, so they take the red-brown below
                        SetRedLitPurple(l);
                    else   // red-brown with pale rose patches and rayed craters (real: WV-B a40-1 4, 21 K): game colours, so no tint on top
                    {
                        l.Light = rgb(160, 94, 90); l.Dark = rgb(108, 62, 60); l.Bright = rgb(198, 144, 138); l.BrightAmt = 0.7; l.Accent = rgb(82, 44, 42); l.RustAmt = 0.5;
                        l.Contrast = 0.8; l.CraterAmt = 0.6; l.RayAmt = 0.9; l.Ice = rgb(48, 48, 50); l.Pretinted = true;
                    }
                    return;
                }
            }
            // Round an L dwarf the charcoal ground is wrong: Qiedea BO-W a42-1 1 (43 K, L 1689 K, close in) drew dark red from it but was bright pink with orange-red streaks in game,
            // the white-with-salmon-patches look under the red light (as its right neighbour BO-W a42-1 2 draws).
            if (redLit && starK >= 1300 && tone == 3) { useSalmonWhite = true; return; }
            l.Light = light[tone]; l.Dark = dark[tone];
            l.Accent = rgb(56, 54, 54); l.Ice = rgb(48, 48, 50); l.Bright = rgb(240, 240, 238);
            l.Contrast = tone <= 1 ? 0.30 + 0.15 * Roll(3, 100) / 100.0 : tone == 2 ? 0.55 : 0.80;
            l.SpecAmt = tone == 4 ? 0.9 : 0.4;
            l.CraterAmt = 0.25 + 0.75 * Roll(6, 100) / 100.0;
            l.RayAmt = Roll(9, 100) < 45 ? 0.4 + 0.6 * Roll(12, 100) / 100.0 : 0.05;

            if (tone >= 6)
            {
                switch (tone)
                {
                    case 6: // peach-tan with dark purple-brown ragged patches, pale patches and long dark cracks (real: Qiedea NW-A b18-0 A 5 g, 55 K)
                        l.Bright = rgb(214, 220, 224); l.BrightAmt = 0.45; l.Accent = rgb(70, 44, 52); l.RustAmt = 0.65;
                        l.Ice = rgb(58, 40, 44); l.LineAmt = 1.0; l.LineFine = 1.0; l.Contrast = 0.7; l.CraterAmt = 0.15; l.SpecAmt = 0.6; break;
                    case 7: // grey-taupe with teal-green patches and veins, glossy (real: Qiedea HD-O c8-2 11 e, 54 K)
                        l.Bright = rgb(70, 128, 118); l.BrightAmt = 0.75; l.Accent = rgb(60, 56, 52); l.RustAmt = 0.3;
                        l.Ice = rgb(64, 120, 110); l.LineAmt = 0.8; l.LineFine = 1.0; l.Contrast = 0.5; l.CraterAmt = 0.3; l.SpecAmt = 0.7; break;
                    case 8: // blue-grey mottled with pale patches, small tan patches and big rayed craters (real: Qiedea NW-A b18-0 A 4 i, 90 K)
                        l.Bright = rgb(198, 206, 214); l.BrightAmt = 0.7; l.Accent = rgb(214, 170, 130); l.RustAmt = 0.3;
                        l.Contrast = 0.7; l.CraterAmt = 0.7; l.RayAmt = 0.9; l.SpecAmt = 0.5; break;
                    case 9: // white-grey with wide mint-green and blue-grey patches and fine cracks (real: Qiedea NW-A b18-0 A 5 e, 55 K)
                        l.Bright = rgb(140, 208, 184); l.BrightAmt = 0.9; l.Accent = rgb(92, 120, 160); l.RustAmt = 0.4;
                        l.Ice = rgb(92, 120, 150); l.LineAmt = 0.6; l.LineFine = 1.0; l.Contrast = 0.4; l.CraterAmt = 0.2; l.SpecAmt = 0.7; break;
                    default: // dark slate with ragged mauve-pink patches and dark speckled frost, glossy (real: Qiedea SW-B b17-0 1, 121 K)
                        l.Bright = rgb(168, 126, 128); l.BrightAmt = 0.8; l.Accent = rgb(36, 40, 44); l.RustAmt = 0.5;
                        l.Contrast = 0.8; l.CraterAmt = 0.15; l.SpecAmt = 0.6; break;
                }
                return;
            }
            if (tone >= 3)
            {
                // Dark grounds: pale frost patches and dark flecks (3 b rust-brown and glossy, 4 d teal, 2 c charcoal in game).
                l.Bright = tone == 3 ? rgb(200, 202, 202) : tone == 4 ? rgb(176, 150, 144) : rgb(140, 172, 172);
                l.BrightAmt = 0.70 + 0.20 * Roll(15, 100) / 100.0;
                l.Accent = tone == 4 ? rgb(40, 28, 28) : rgb(30, 30, 30);
                l.RustAmt = 0.35 + 0.25 * Roll(18, 100) / 100.0;
                return;
            }

            // Light grounds: an accent colour in one or two forms.
            int acc = Pick(Roll(21, 100), 16, 8, 20, 28, 10, 18);   // blue, teal, orange-tan, maroon-brown, olive, none
            Color[] ac = { rgb(92, 146, 188), rgb(108, 168, 166), rgb(216, 160, 106), rgb(98, 54, 46), rgb(152, 160, 72), rgb(62, 62, 64) };
            int form = Pick(Roll(24, 100), 35, 35, 30);               // ragged patches, thin cracks, fleck clusters
            int second = Roll(27, 100) < 30 ? Pick(Roll(2, 100), 0, 60, 40) : -1;   // sometimes a second form (cracks or flecks) as well
            // A second form is often dark charcoal against the first form's colour (real: Qiedea NW-A b18-0 A 5 f, near-white with tan patches and dark ragged cracks).
            bool darkSecond = Roll(11, 100) < 60;
            void Use(int f, bool isSecond)
            {
                Color c = isSecond && darkSecond ? rgb(80, 76, 74) : ac[acc];
                if (f == 0 && acc != 5) { l.Bright = c; l.BrightAmt = 0.55 + 0.35 * Roll(5, 100) / 100.0; }
                else if (f == 1 || (f == 0 && acc == 5)) { l.Ice = c; l.LineAmt = 1.0; l.LineFine = 1.0; }
                else { l.Accent = c; l.RustAmt = 0.45 + 0.20 * Roll(8, 100) / 100.0; }
            }
            Use(form, false);
            if (second >= 0 && second != form) Use(second, true);
        }

        // 2026-12-19: icy cracks, from Eafots KI-A b28-1 5 and 7 (dark ground: a net of thin smooth black cracks in zones) and IN-A b28-1 B 3 a (pale ice: long thin fractures with brown
        // stains). Chosen by the ground tone the icy look already has: dark gets the network, warm brown a sparser one, pale the fractures, the middle band nothing.
        // Mock-up settings the user picked: network 45%, width 85%, fractures and stains 100%.
        private static readonly HashSet<string> CrackKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Qiedea IY-N c8-1 AB 1 a", "Qiedea PN-E b17-1 2", "Qiedea XP-H b16-1 A 3 a", "Hypoae Ain OF-W c15-7 3 c a" };   // RIGHT bodies that must keep their look (filled from the LookHarness check)
        private static LandableWorldLook AddIcyCracks(LandableWorldLook l, BodyScanDetail detail, double starK)
        {
            if (CrackKeep.Contains(detail.BodyName ?? "") || (starK > 0 && starK < LowStarTintMaxK)) return l;   // ice lit by a brown dwarf has its own looks
            double lum = 0.5 * ((l.Light.R * 0.30 + l.Light.G * 0.59 + l.Light.B * 0.11) + (l.Dark.R * 0.30 + l.Dark.G * 0.59 + l.Dark.B * 0.11));
            bool warm = (l.Light.R + l.Dark.R) > (l.Light.B + l.Dark.B) + 30;
            if (lum < 80) { l.CrackNet = 0.54; l.CrackCol = Color.FromRgb(8, 8, 10); l.CraterAmt = Math.Max(l.CraterAmt, 0.5); l.RayAmt = Math.Max(l.RayAmt, 0.7); }   // dark ice: big pale ray craters (Eafots KI-A b28-1 4)
            else if (lum < 150 && warm) { l.CrackNet = 0.40; l.CrackCol = Color.FromRgb(14, 10, 8); }
            else if (lum >= 190 && !(l.BrightAmt > 0.3 && Math.Max(l.Bright.R, Math.Max(l.Bright.G, l.Bright.B)) - Math.Min(l.Bright.R, Math.Min(l.Bright.G, l.Bright.B)) > 40)) { l.CrackLine = 0.6; l.Stain = 0.5; l.CrackCol = Color.FromRgb(58, 44, 40); l.StainCol = Color.FromRgb(104, 72, 64); }
            else if (lum >= 190)   // pale ice with coloured (teal, salmon, tan) patches draws plain pale grey instead: the game showed none on with faint scratches and no coloured patches (Eafots GE-A c14-2 13 b)
            {
                l.Light = Color.FromRgb(204, 210, 212); l.Dark = Color.FromRgb(190, 198, 202); l.BrightAmt = 0; l.IceAmt = 0; l.RustAmt = Math.Min(l.RustAmt, 0.1);
                l.CrackLine = 0.35; l.CrackCol = Color.FromRgb(150, 158, 162); l.CrackWidth = 0.85; return l;
            }
            else return l;
            l.CrackWidth = 0.85;
            return l;
        }

        private static LandableWorldLook GetIcyLandableLook(BodyScanDetail detail, int hash, double temp, double starK = 0)
        {
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            var l = new LandableWorldLook
            {
                Ice = rgb(206, 226, 238), Hot = rgb(255, 120, 40),
                Seed = (hash % 5000) / 100.0 + 1.0,
                Tilt = (((hash >> 3) % 100) / 100.0 - 0.5) * 0.35,
                Pitch = (((hash >> 12) % 9) - 4) * 0.08,
                Mottle = 0.85 + ((hash >> 7) % 40) / 100.0,
                AtmGlow = ThinAtmGlow(detail, 0.20),
                IceAmt = 0.0, HotAmt = 0.0, SpecAmt = 0.8,
                LightDir = new System.Windows.Media.Media3D.Vector3D(-0.30, 0.30, 0.90),   // real icy shots are nearly full-lit
            };

            int look = hash % 7;
            if (((hash >> 19) % 9) == 0) look = 10;   // about 1 in 9: dark maroon-brown with golden crack lines and patches (real: Qiedea KP-G b14-0 2 and 3, thin neon-rich, round an M0 star)
            if (((hash >> 17) % 9) == 0) look = 9;   // about 1 in 9: white ice with salmon-orange patches (one real body: Qiedea KD-P c7-1 1 b)
            if (((hash >> 21) % 12) == 0) look = 11;   // about 1 in 12: peach-tan ice with pale blue patches, dark cracks and rayed craters (one real body: Qiedea IY-N c8-1 AB 1 b)
            if (((hash >> 22) % 12) == 0) look = 12;   // about 1 in 12: white ice with orange-tan and sage patches and a network of white cracks (one real body: IY-N c8-1 AB 1 d a)
            if (((hash >> 13) % 12) == 0) look = 13;   // about 1 in 12: pale grey-white ice with a big white-rayed crater, dark branching cracks and dark grey mottled basins (one real body: Qiedea QB-C b17-0 1 c)
            if (((hash >> 16) % 7) == 0) look = 7;   // ~1 in 7 bodies: white ice with blue crevasses (kept off the main modulus so existing bodies keep their look)
            if (temp > 0 && temp < 35 && (hash % 10) < 7) look = 2;   // the coldest lean towards light grey, cratered
            if (((hash >> 19) % 5) == 0) look = 8;   // about 1 in 5: plain pale grey with fine dark flecks (three real bodies of Qiedea ZK-M c8-0 A 2, none with the big teal blotches)
            // 2026-11-08: Qiedea EB-H b16-1 6 b and 6 d (54-55 K) were dark maroon with grey frost scratches, and the app had no pick for them above the 1-in-9 of look 10, so one more in six takes it.
            // Bodies marked "render looks right" on their current look are left alone.
            if (((hash >> 24) % 6) == 0 && !IcyKeepLook.Contains(detail.BodyName ?? "")) look = 10;
            // Ice lit by an L dwarf (real: Qiedea ES-P c7-2 C 2, 3, 4 and 6 a, 79-94 K round a 1,879 K L1 star): four of the five airless ones were pale pink with dark maroon patches,
            // which is the white-ice-with-salmon-patches look seen through the red light, so three in four take it. (The fifth, C 1, was Metal-rich.)
            if (starK > 0 && starK < LowStarTintMaxK && ((hash >> 6) % 4) != 0) look = 9;
            bool icyRedLit = starK > 0 && starK < LowStarTintMaxK;
            // The other one in four round a Y or T dwarf (under 1300 K; L dwarfs light their ice pink): dim mauve-purple with black cracks (real: Qiedea AI-Y a41-2 4, XV-B a40-1 5;
            // AI-Y a41-2 3 beside it was pink and right, and keeps its look).
            if (icyRedLit && starK < 1300 && detail.BodyName != "Qiedea AI-Y a41-2 3" && (((hash >> 6) % 4) == 0 || detail.BodyName == "Qiedea AI-Y a41-2 4") && !IcyKeepLook.Contains(detail.BodyName ?? "") && !IcyRightKeep.Contains(detail.BodyName ?? "") && !IcyConfirmedLegacy.Contains(detail.BodyName ?? ""))
            {
                SetRedLitPurple(l);
                return l;
            }
            // Round an L dwarf (1300-1950 K) the game showed three icy looks: pink-white (the salmon-white look under the red light, most of them), white with dark charcoal
            // ragged veins and patches (real: Qiedea IG-R a45-0 1 and 3, 28-33 K) and a dark maroon-brown (GL-V b22-2 B 5, IG-R a45-0 4; BO-W a42-1 6 and 11). The pair
            // IG-R 3 and 4 showed one of each, so nothing in the scan decides it: a hash share (2 in 8 veined, 1 in 8 maroon), with the real ones fixed and the right ones left alone.
            bool lDwarf = icyRedLit && starK >= 1300;
            bool icyKeepAny = IcyKeepLook.Contains(detail.BodyName ?? "") || IcyRightKeep.Contains(detail.BodyName ?? "") || IcyConfirmedLegacy.Contains(detail.BodyName ?? "");
            bool lDwarfFree = lDwarf && !icyKeepAny && !LDwarfIcyRight.Contains(detail.BodyName ?? "");
            int ldPick = -1;   // 0 veined, 1 maroon
            if (lDwarfFree)
            {
                // (ES-P c7-2 C 2, 3, 4 and 6 a were pale pink with dark maroon patches in game: the veined look under the red light)
                if (detail.BodyName is "Qiedea IG-R a45-0 1" or "Qiedea IG-R a45-0 3" or "Qiedea ES-P c7-2 C 2" or "Qiedea ES-P c7-2 C 3" or "Qiedea ES-P c7-2 C 4" or "Qiedea ES-P c7-2 C 6 a") ldPick = 0;
                else if (detail.BodyName is "Qiedea IG-R a45-0 4" or "Qiedea GL-V b22-2 B 5") ldPick = 1;
                else if (detail.BodyName is "Qiedea BO-W a42-1 1" or "Qiedea BO-W a42-1 9" or "Qiedea BO-W a42-1 10") ldPick = -1;   // pink-white in game (9 and 10 dimmed)
                else { uint r = ((uint)hash >> 26) % 8; ldPick = r < 2 ? 0 : r == 2 ? 1 : -1; }
            }
            if (ldPick == 0)
            {
                l.Light = rgb(236, 235, 232); l.Dark = rgb(214, 212, 208); l.Bright = rgb(226, 196, 160); l.BrightAmt = 0.35; l.Accent = rgb(52, 44, 46); l.RustAmt = 0.55;
                l.Ice = rgb(44, 36, 38); l.LineAmt = 1.0; l.LineFine = 1.0; l.Contrast = 0.35; l.CraterAmt = 0.2; l.RayAmt = 0.1; l.SpecAmt = 0.5;
                return l;
            }
            if (ldPick == 1) look = 10;
            // The tuned real looks (7-13) and the very cold light-grey look keep their picks; everything else (the old guessed looks 0-6) is now generated from the name hash,
            // because the 21 icy moons of Qiedea QB-C b17-0 (one star, 47-117 K) were all different combinations of base tone, accent colour, accent form and crater density.
            bool coldKeep = look == 2 && temp > 0 && temp < 35;
            // 2026-12-03: every other icy body (not lit by a brown dwarf, not marked right on an older pick) draws the crust family.
            if (!icyRedLit && !icyKeepAny && !IcyWhiteOldLook.Contains(detail.BodyName ?? "") && !IcyPreCrust.Contains(detail.BodyName ?? ""))
            {
                ApplyIcyCrustLook(l, hash, detail.BodyName);
                return l;
            }
            // Half of the icy bodies of 40-125 K draw the white family, whatever look the hash had picked (the salmon and maroon picks kept missing there).
            // (2026-12-02: four in five, was one in two, after seven of the eight Eafots QD-S b31-1 moons were white; bodies marked right before that keep the old share.)
            if (ldPick != 1 && temp >= 40 && temp <= 125 && ((hash >> 5) % 10) < (IcyWhiteOldShare.Contains(detail.BodyName ?? "") ? 5 : 8) &&!IcyKeepLook.Contains(detail.BodyName ?? "") && !IcyRightKeep.Contains(detail.BodyName ?? "") && !IcyConfirmedLegacy.Contains(detail.BodyName ?? ""))
            {
                ApplyParametricIcyLook(l, hash, out _, detail.BodyName, true, starK);
                return l;
            }
            bool icyKeep = icyKeepAny;
            if (look <= 6 && !coldKeep && !IcyConfirmedLegacy.Contains(detail.BodyName ?? ""))
            {
                ApplyParametricIcyLook(l, hash, out bool salmonWhite, detail.BodyName, false, starK);
                if (!salmonWhite) return l;
                // Keep-set bodies keep their parametric look: run it again without the star (past the redirect, nothing in it depends on the star).
                if (icyKeep) { ApplyParametricIcyLook(l, hash, out _, detail.BodyName, false, 0); return l; }
                look = 9;   // falls through to the switch (nothing of the parametric look was set)
            }
            // Round an L dwarf the plain pale grey look is wrong: Qiedea GL-V b22-2 B 5 (88 K, L 1421 K) drew pale pink from it but was a dark maroon-brown with darker blotches in game,
            // the dark maroon look under the red light (as BO-W a42-1 6 and 11 draw, right).
            bool maroonFromGrey = (look == 8 && icyRedLit && starK >= 1300 && !icyKeep) || ldPick == 1;
            if (maroonFromGrey) look = 10;
            switch (look)
            {
                case 0: // white with teal-green blotches
                    l.Light = rgb(236, 238, 238); l.Dark = rgb(198, 206, 208); l.Accent = rgb(60, 72, 74); l.Bright = rgb(58, 128, 118);
                    l.Contrast = 0.45; l.RustAmt = 0.35; l.BrightAmt = 0.75; l.CraterAmt = 0.5; l.RayAmt = 0.2; break;
                case 1: // pale mint-white, soft seafoam patches
                    l.Light = rgb(222, 228, 226); l.Dark = rgb(184, 196, 194); l.Accent = rgb(120, 128, 128); l.Bright = rgb(150, 214, 200);
                    l.Contrast = 0.40; l.RustAmt = 0.20; l.BrightAmt = 0.90; l.CraterAmt = 0.4; l.RayAmt = 0.1; break;
                case 2: // light grey with rayed craters and dark brown flecks
                    l.Light = rgb(196, 196, 194); l.Dark = rgb(158, 158, 156); l.Accent = rgb(92, 70, 62); l.Bright = rgb(226, 226, 224);
                    l.Contrast = 0.50; l.RustAmt = 0.50; l.BrightAmt = 0.30; l.CraterAmt = 0.9; l.RayAmt = 0.8; break;
                case 3: // near-white with strong dark flecks
                    l.Light = rgb(240, 240, 238); l.Dark = rgb(212, 212, 210); l.Accent = rgb(70, 66, 64); l.Bright = rgb(250, 250, 250);
                    l.Contrast = 0.30; l.RustAmt = 0.70; l.BrightAmt = 0.20; l.CraterAmt = 0.6; l.RayAmt = 0.4; break;
                case 4: // blue-grey with tan patches
                    l.Light = rgb(150, 162, 176); l.Dark = rgb(100, 112, 126); l.Accent = rgb(70, 76, 86); l.Bright = rgb(232, 196, 156);
                    l.Contrast = 0.90; l.RustAmt = 0.50; l.BrightAmt = 0.70; l.CraterAmt = 0.6; l.RayAmt = 0.3; break;
                case 5: // dark charcoal with mixed-colour speckle
                    l.Light = rgb(88, 84, 80); l.Dark = rgb(50, 48, 46); l.Accent = rgb(150, 100, 100); l.Bright = rgb(140, 130, 120);
                    l.Contrast = 0.80; l.RustAmt = 0.20; l.BrightAmt = 0.30; l.CraterAmt = 0.5; l.RayAmt = 0.1; l.SpecAmt = 1.0; break;
                case 7: // white ice with long blue crevasses and small blue patches (real: DG-F b25-0 A 2 a)
                    l.Light = rgb(238, 240, 240); l.Dark = rgb(226, 229, 230); l.Accent = rgb(150, 156, 160); l.Bright = rgb(120, 170, 200); l.Ice = rgb(66, 128, 176);
                    l.Contrast = 0.12; l.RustAmt = 0.10; l.BrightAmt = 0.05; l.CraterAmt = 0.25; l.RayAmt = 0.1; l.LineAmt = 1.0; l.SpecAmt = 0.3; break;
                case 11: // peach-tan ice with soft pale blue patches, thin dark crack lines and craters with pale rays (real: Qiedea IY-N c8-1 AB 1 b, 105 K)
                    l.Light = rgb(214, 172, 132); l.Dark = rgb(186, 146, 112); l.Accent = rgb(92, 76, 70); l.Bright = rgb(198, 212, 224);
                    l.Contrast = 0.45; l.RustAmt = 0.30; l.BrightAmt = 0.70; l.CraterAmt = 0.8; l.RayAmt = 0.8; l.SpecAmt = 0.2; break;
                case 12: // white ice with orange-tan and sage-grey patches and a network of long white cracks (real: Qiedea IY-N c8-1 AB 1 d a, 100 K)
                    l.Light = rgb(232, 230, 226); l.Dark = rgb(210, 206, 198); l.Accent = rgb(150, 158, 140); l.Bright = rgb(226, 178, 130); l.Ice = rgb(248, 248, 246);
                    l.Contrast = 0.40; l.RustAmt = 0.25; l.BrightAmt = 0.90; l.CraterAmt = 0.4; l.RayAmt = 0.0; l.LineAmt = 1.0; l.SpecAmt = 0.4; break;
                case 13: // pale grey-white ice, mid-grey mottled basins, many small bowl craters, a big crater with long pale rays, thin dark branching cracks (real: Qiedea QB-C b17-0 1 c, 111 K, round an M dwarf)
                    l.Light = rgb(216, 220, 218); l.Dark = rgb(146, 148, 148); l.Accent = rgb(52, 54, 54); l.Bright = rgb(236, 239, 238); l.Ice = rgb(44, 46, 48);
                    l.Contrast = 0.75; l.RustAmt = 0.45; l.BrightAmt = 0.55; l.CraterAmt = 1.0; l.RayAmt = 1.0; l.LineAmt = 1.0; l.LineFine = 1.0; l.SpecAmt = 0.3; break;
                case 10: // dark maroon-brown ground with thin golden-tan crack lines and ragged golden patches, a faint blue rim, dim (real: Qiedea KP-G b14-0 2 and 3)
                    // 2026-11-08 (EB-H b16-1 6 b and 6 d): a plum-maroon ground with grey frost scratches and peach-cream speckle, glossy; lighter purple and finer lines than the first pair.
                    l.Light = rgb(104, 64, 70); l.Dark = rgb(60, 42, 48); l.Accent = rgb(150, 112, 80); l.Bright = rgb(226, 190, 140); l.Ice = rgb(168, 166, 170);
                    l.Contrast = 0.8; l.RustAmt = 0.5; l.BrightAmt = 0.6; l.CraterAmt = 0.3; l.RayAmt = 0.15; l.LineAmt = 0.8; l.LineFine = 1.0; l.SpecAmt = 0.6; break;
                case 9: // bright white ice with large salmon-orange patches, small craters and fine scratches (real: Qiedea KD-P c7-1 1 b, 167 K)
                    // 2026-11-08: EB-H b16-1 6 e (white frost with soft peach patches, about 15%) showed the patches were too strong and too saturated: milder colour and amount.
                    l.Light = rgb(238, 236, 232); l.Dark = rgb(214, 210, 206); l.Accent = rgb(214, 150, 120); l.Bright = rgb(226, 168, 128);
                    l.Contrast = 0.35; l.RustAmt = 0.25; l.BrightAmt = 0.6; l.CraterAmt = 0.7; l.RayAmt = 0.2; l.SpecAmt = 0.5; break;
                case 8: // pale grey, fine darker-grey mottling and small dark teal-charcoal flecks, thin scratches, no colour (real: ZK-M c8-0 A 2 a, b and c)
                    // Lifted and softened after Qiedea IY-N c8-1 AB 1 c and d: white and pale grey-white (210-230) in game, where the first three real ones read 172 grey (was Light 172, Dark 138, Bright 150, Contrast 0.55, RustAmt 0.45).
                    // 2026-11-08: EB-H b16-1 6 f was near-white (about 230) with a few small blue patches and few craters, so it is lifted again, with fewer craters and a touch of blue.
                    l.Light = rgb(210, 212, 212); l.Dark = rgb(186, 188, 188); l.Accent = rgb(44, 58, 56); l.Bright = rgb(150, 184, 212);
                    l.Contrast = 0.34; l.RustAmt = 0.30; l.BrightAmt = 0.16; l.CraterAmt = 0.25; l.RayAmt = 0.3; l.SpecAmt = 0.6; break;
                default: // dark rust-pink with gold flecks
                    l.Light = rgb(136, 98, 92); l.Dark = rgb(86, 64, 60); l.Accent = rgb(74, 62, 48); l.Bright = rgb(214, 176, 96);
                    l.Contrast = 0.90; l.RustAmt = 0.30; l.BrightAmt = 0.25; l.CraterAmt = 0.5; l.RayAmt = 0.1; l.SpecAmt = 0.9; break;
            }
            if (maroonFromGrey) l.LineAmt = 0.0;   // GL-V b22-2 B 5 showed blotches, no crack lines
            // Blue crevasses do not show blue under an L dwarf's red light: Qiedea IG-R a45-0 8 (20 K) was dim mauve with a black crack network in game, where the app drew blue-violet streaks.
            if (look == 7 && lDwarfFree) { l.Ice = rgb(30, 22, 26); l.Bright = rgb(150, 140, 142); l.BrightAmt = 0.3; l.Contrast = 0.35; }
            return l;
        }

        // Landable ROCKY ICE bodies (composition about 43-49% ice, 34-38% rock, 17-19% metal), airless, 128-238 K. Four real examples, four different
        // looks (Qiedea FX-S d4-0 7; Qiedea TD-Z b17-0 3, 4 and 5), so a name hash picks one of four. All four carry frost at the poles.
        private static LandableWorldLook GetRockyIceLandableLook(BodyScanDetail detail, int hash)
        {
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            var l = new LandableWorldLook
            {
                Ice = rgb(226, 230, 236), Hot = rgb(255, 120, 40),
                Seed = (hash % 5000) / 100.0 + 1.0,
                Tilt = (((hash >> 3) % 100) / 100.0 - 0.5) * 0.35,
                Pitch = (((hash >> 12) % 9) - 4) * 0.08,
                Mottle = 0.85 + ((hash >> 7) % 40) / 100.0,
                AtmGlow = 0.0, HotAmt = 0.0, SpecAmt = 0.25,
            };
            int rk = (hash >> 4) % 5;
            if (((hash >> 14) % 6) == 0) rk = 5;   // about one in six: the dark rust-brown with small teal patches and a white cap (one real body so far)
            // 2026-11-23: two landable rocky ice bodies were dark chocolate rust-brown with pinkish-tan patches and frost only at a pole (Qiedea UP-V d3-3 5 a, 158 K; ES-P c7-2 AB 4 a, 116 K), where the app drew grey-white frosted ones; half of them take the dark chocolate look.
            if (((hash >> 8) % 10) < 5) rk = 1;
            // 2026-12-12: cold airless ones are often pale grey with brown patches (Soul Sector SY-S c3-1 3, 117 K, and c3-2 2, 76 K, both drawn chocolate; none of four airless
            // rocky ice bodies had ever matched), so half of those below 200 K take that look.
            if (detail.SurfacePressure <= 0 && detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 200 && (Mix(hash) & 1) == 0) rk = 6;
            switch (rk)
            {
                case 0: // sandy orange-tan with grey-brown patches, fine white speckles and a large polar cap (real: FX-S d4-0 7)
                    l.Light = rgb(198, 150, 108); l.Dark = rgb(142, 108, 82); l.Accent = rgb(104, 82, 66); l.Bright = rgb(236, 230, 222);
                    l.Contrast = 0.6; l.RustAmt = 0.35; l.BrightAmt = 0.2; l.CraterAmt = 0.5; l.RayAmt = 0.0; l.IceAmt = 0.50; break;
                case 1: // dark chocolate-brown, fine grain, faint pinkish streaks, small frost caps (real: TD-Z b17-0 3)
                    l.Light = rgb(98, 72, 62); l.Dark = rgb(62, 50, 46); l.Accent = rgb(128, 92, 82); l.Bright = rgb(150, 112, 104);
                    l.Contrast = 0.45; l.RustAmt = 0.6; l.BrightAmt = 0.1; l.CraterAmt = 0.2; l.RayAmt = 0.0; l.IceAmt = 0.36; break;
                case 2: // pale grey-white frost with green-grey wavy ridges and large dark grey basins (real: TD-Z b17-0 4)
                    l.Light = rgb(192, 200, 196); l.Dark = rgb(92, 98, 98); l.Accent = rgb(128, 146, 134); l.Bright = rgb(234, 238, 236);
                    l.Contrast = 1.0; l.RustAmt = 0.8; l.BrightAmt = 0.6; l.CraterAmt = 0.3; l.RayAmt = 0.0; l.IceAmt = 0.0; l.AtmGlow = 0.2; break;
                case 4: // dark charcoal-olive ground with white frost patches over about a sixth of the surface and a big white polar cap (real: Qiedea KC-U d3-1 9)
                    l.Light = rgb(96, 98, 86); l.Dark = rgb(50, 52, 48); l.Accent = rgb(70, 66, 58); l.Bright = rgb(120, 122, 110);
                    l.Ice = rgb(236, 238, 238); l.Contrast = 0.8; l.RustAmt = 0.2; l.BrightAmt = 0.15; l.CraterAmt = 0.3; l.RayAmt = 0.0; l.IceAmt = 0.62; l.SpecAmt = 0.1; break;
                case 5: // dark rust-brown ground with small scattered teal-green patches and a white frost cap at one pole, dim (real: Qiedea QY-P c6-0 B 4 a, 100 K, round an M3 star)
                    l.Light = rgb(94, 62, 52); l.Dark = rgb(52, 38, 34); l.Accent = rgb(112, 72, 58); l.Bright = rgb(108, 170, 162);
                    l.Ice = rgb(240, 242, 242); l.Contrast = 0.8; l.RustAmt = 0.4; l.BrightAmt = 0.3; l.CraterAmt = 0.25; l.RayAmt = 0.0; l.IceAmt = 0.4; l.SpecAmt = 0.1; break;
                case 6: // pale grey-tan ground with ragged grey-brown patches and pale frost (real: Soul Sector SY-S c3-1 3 and c3-2 2)
                    l.Light = rgb(180, 172, 162); l.Dark = rgb(120, 104, 94); l.Accent = rgb(136, 114, 100); l.Bright = rgb(216, 210, 202);
                    l.Contrast = 0.9; l.RustAmt = 0.35; l.BrightAmt = 0.4; l.CraterAmt = 0.3; l.RayAmt = 0.0; l.IceAmt = 0.25; l.SpecAmt = 0.1; break;
                default: // rust-brown with a network of pale vein-like cracks and a strong blue limb (real: TD-Z b17-0 5)
                    l.Light = rgb(134, 86, 72); l.Dark = rgb(80, 58, 54); l.Accent = rgb(120, 80, 72); l.Bright = rgb(150, 112, 104);
                    l.Ice = rgb(168, 162, 168); l.Contrast = 0.7; l.RustAmt = 0.4; l.BrightAmt = 0.15; l.CraterAmt = 0.2; l.RayAmt = 0.0; l.LineAmt = 1.0; l.IceAmt = 0.3; l.AtmGlow = 0.45; break;
            }
            // A thin atmosphere (real: Qiedea KC-U d3-1 11, argon 2.5 kPa) puts a blue limb on the body and makes the ground's pale patches grey-pink streaks
            // rather than white frost, with a white cap still at the pole.
            if (detail.SurfacePressure > 0)
            {
                l.AtmGlow = Math.Max(l.AtmGlow, 0.4);
                l.Bright = rgb(176, 164, 162); l.BrightAmt = Math.Max(l.BrightAmt, 0.6);
            }
            return l;
        }

        // Landable ROCKY bodies, calibrated against six real screenshots (ZM-D c12-0 A 5 a; RR-N d6-47 A 3 and A 4 moons). All
        // of them share one composition (rock 86-91%, iron ~19-21%, sulphur ~19%), yet they range from pale grey with a frost cap
        // to rust-orange, charcoal, salmon, dark olive-green and tan - so, as with HMC, the look comes from the star group
        // (a window of three looks) and then the body name.
        private static LandableWorldLook GetRockyLandableLook(BodyScanDetail detail, int hash)
        {
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            var l = new LandableWorldLook
            {
                Ice = rgb(226, 232, 238), Hot = rgb(255, 120, 40),
                Seed = (hash % 5000) / 100.0 + 1.0,
                Tilt = (((hash >> 3) % 100) / 100.0 - 0.5) * 0.35,
                Pitch = (((hash >> 12) % 9) - 4) * 0.08,
                Mottle = 0.85 + ((hash >> 7) % 40) / 100.0,
                // A thin atmosphere gives the limb a pale blue-teal glow in game (real: Qiedea AH-T d4-6 A 5 b, thin CO2 at 2.6 kPa), airless ones none.
                AtmGlow = ThinAtmGlow(detail, 0.35), SpecAmt = 0.0,
            };
            int look = (hash >> 4) % 6;   // by name alone: a star-group window did not hold up (4E was grey beside orange 3 moons)
            // Two looks from the UP-V d3-0 C rocky bodies, each a quarter share with the six above: deep brick red with tan-gold patches (C 10 f, and C 10 g rust with grey-lavender patches), and pale grey with orange-gold patches and veins (C 11 b).
            { int r8 = (hash >> 4) % 8; if (r8 == 6) look = 10; else if (r8 == 7) look = 11; }
            if (((hash >> 21) % 10) == 0) look = 8;   // about 1 in 10: bright ochre-yellow with white frost patches (one real body so far)
            if (((hash >> 16) % 8) == 0) look = ((hash >> 12) & 1) == 1 ? 9 : 7;   // about 1 in 8, half of them the grey-white-patched look 9 (real: Qiedea HD-O c8-2 2 a drew look 7 and was pale in game); look 7 is: very dark with dull red patches and small yellow flecks (one real body: Qiedea KD-P c7-1 1 c)
            if (detail.SurfacePressure > 0 && ((hash >> 20) % 20) < 2) look = 6;   // about one in ten of the thin-atmosphere ones: the very dark blue-grey (AB 6 f a was a match; AB 9 g and MH-V d2-2 6 d were not, so the share came down from a quarter)
            else if (detail.SurfacePressure > 0 && ((hash >> 20) % 20) < 10) look = new[] { 1, 3, 5 }[(hash >> 24) % 3];   // about 40% of the thin-atmosphere ones take a warm orange-tan look: nearly all of them did in game (Qiedea II-P c7-1 1 c and 1 d, MH-V d2-2 6 c and 6 d, AB 6 a, YK-M c8-0 1 d)
            // 2026-11-23, from the verdict log: cold thin-atmosphere rocky bodies (156-175 K, 0.4-6 kPa: UP-V d3-0 C 10 f, C 10 g, C 11 b, UP-V d3-5 A 6 a, A 6 b, XP-H b16-1 B 4 a) were warm rust-orange or brick red with
            // maroon patches, hardly any craters and pale frost, or pale grey-white and smooth, where the app drew grey-blue or tan-orange cratered ones. Airless rocky bodies at 410-515 K were bright sulphur-yellow
            // or very dark grey-brown with olive patches, not the tan-orange crumpled look.
            bool rockyKeep = detail.BodyName is "Qiedea AL-W d2-5 3 a" or "Qiedea KP-R c7-7 5 a";
            bool slateCap = false;   // moved to the dark slate look by the cold thin-atmosphere rule below: those carry a white cap
            if (!rockyKeep)
            {
                double tp = detail.SurfaceTemperature, pr = detail.SurfacePressure;
                if (tp > 0 && tp < 200 && pr > 0 && pr < 10000)
                {
                    int cr = detail.BodyName == "Qiedea NM-M c10-6 A 2 d" ? 3 : Mix(hash) % 10;   // A 2 d was marked right with look 12
                    look = cr < 3 ? 10 : cr < 7 ? 12 : cr < 8 ? 13 : cr < 9 ? 16 : 11;   // 16 took half of 13's share on 2026-11-28 (Qiedea ZK-F c14-3 B 4 a)
                    // 2026-11-25: Qiedea NM-M c10-6 A 2 e (166 K, 2.7 kPa CO2) was the very dark slate blue-grey look 6 with a white polar cap (as AB 6 f a was), where the app drew brick red;
                    // half of the brick-red share goes to it. (Its partner A 2 d, 173 K, drew the rust-orange look 12 and was right.)
                    if (look == 10 && (((hash >> 15) & 1) == 0 || detail.BodyName == "Qiedea NM-M c10-6 A 2 e") && detail.BodyName != "Qiedea XP-H b16-1 B 4 a") { look = 6; slateCap = true; }   // XP-H B 4 a was rust-orange (look 12's reference)
                    if (detail.BodyName == "Qiedea XP-H b16-1 B 4 a") look = 12;
                }
                else if (pr <= 0 && tp >= 300 && tp <= 600)
                {
                    bool rockyMagma = (detail.Volcanism ?? "").Contains("rocky magma", StringComparison.OrdinalIgnoreCase);   // the sulphur-yellow one had rocky magma; TA-U d4-50 D 7 a (minor metallic magma, 346 K) was very dark brown-grey with fine rust patches
                    if (rockyMagma && ((hash >> 10) % 10) < 5) look = 14;
                    else if ((detail.Volcanism ?? "").Contains("metallic magma", StringComparison.OrdinalIgnoreCase)) look = 15;
                    else if ((look == 1 || look == 3 || look == 5 || look == 2) && ((hash >> 8) % 10) < 5) look = 15;
                }
                // Cold airless bodies with silicate vapour geysers: Qiedea YM-Q d6-53 A 4 d a (218 K) was very dark charcoal with bright sulphur-yellow streaks, the look of Qiedea KD-P c7-1 1 c
                // (189 K, the same volcanism); two of two, so all of them.
                else if (pr <= 0 && tp > 0 && tp < 300 && (detail.Volcanism ?? "").Contains("silicate vapour", StringComparison.OrdinalIgnoreCase)) look = 7;
            }
            // 2026-12-12: hot airless rocky bodies with silicate vapour geysers lean yellow or sand (Qiedea AH-T d4-6 B 2 a, 624 K; Hypoae Ain PF-W c15-14 2 a, 626 K; Soul Sector
            // JM-W d1-18 5 a, 408 K; two other hot ones were not), so 6 in 10 take one of three such looks.
            if (detail.SurfacePressure <= 0 && detail.SurfaceTemperature >= 400 && detail.SurfaceTemperature <= 700 && (detail.Volcanism ?? "").Contains("silicate vapour", StringComparison.OrdinalIgnoreCase))
            {
                int sv = Mix(hash) % 10;
                if (sv < 6) look = sv < 2 ? 14 : sv < 4 ? 17 : 18;
            }
            // 2026-11-28, in person: Qiedea YM-Q d6-53 A 4 d (218 K, airless, F4 star) was orange-tan with cream patches and a dark-spoked crater, where the app drew mauve-grey;
            // Qiedea ZK-F c14-3 B 5 a (170 K, 1.3 kPa CO2) was deep rust-brown with maroon and tan patches, pale flecks and a white polar cap, where the app drew pale grey.
            bool capPin = false;
            if (detail.BodyName == "Qiedea YM-Q d6-53 A 4 d") look = 1;
            else if (detail.BodyName == "Qiedea ZK-F c14-3 B 4 a") look = 16;
            else if (detail.BodyName == "Qiedea ZK-F c14-3 B 5 a") { look = 10; capPin = true; }
            switch (look)
            {
                case 0: // pale grey, pink-brown patches, frost (cold bodies)
                    l.Light = rgb(158, 154, 148); l.Dark = rgb(98, 82, 84); l.Accent = rgb(112, 84, 86); l.Bright = rgb(196, 192, 188);
                    l.Contrast = 1.0; l.RustAmt = 0.7; l.BrightAmt = 0.2; l.CraterAmt = 0.6; l.RayAmt = 0.0; l.Mottle = 0.62; break;
                case 1: // rust-orange with tan patches, dark-rayed crater
                    l.Light = rgb(178, 112, 74); l.Dark = rgb(122, 80, 56); l.Accent = rgb(150, 88, 58); l.Bright = rgb(216, 168, 122);
                    l.Contrast = 0.75; l.RustAmt = 0.4; l.BrightAmt = 0.6; l.CraterAmt = 0.7; l.RayAmt = -0.7; break;
                case 2: // dark charcoal with rust patches
                    l.Light = rgb(98, 86, 82); l.Dark = rgb(52, 44, 42); l.Accent = rgb(122, 58, 46); l.Bright = rgb(132, 120, 114);
                    l.Contrast = 0.8; l.RustAmt = 0.9; l.BrightAmt = 0.3; l.CraterAmt = 0.5; l.RayAmt = 0.0; break;
                case 3: // salmon-tan with grey-brown patches
                    l.Light = rgb(206, 152, 114); l.Dark = rgb(150, 128, 108); l.Accent = rgb(124, 102, 86); l.Bright = rgb(224, 182, 142);
                    l.Contrast = 0.6; l.RustAmt = 0.2; l.BrightAmt = 0.3; l.CraterAmt = 0.8; l.RayAmt = 0.0; break;
                case 4: // pale silvery blue-grey with lighter frost-like patches, pink-brown mottling and small craters (real: Qiedea MX-T d3-2 AB 7 a, SO2 0.2 kPa, 153 K; replaces a dark olive look no real body had)
                    l.Light = rgb(150, 154, 160); l.Dark = rgb(116, 112, 116); l.Accent = rgb(126, 106, 104); l.Bright = rgb(202, 208, 216);
                    l.Contrast = 0.8; l.RustAmt = 0.4; l.BrightAmt = 0.8; l.CraterAmt = 0.5; l.RayAmt = 0.0; break;
                case 8: // bright ochre-yellow ground with brown flecks and a few white frost patches (real: Qiedea AL-W d2-5 3 a, SO2 0.3 kPa, 232 K, F7 star)
                    l.Light = rgb(206, 160, 90); l.Dark = rgb(150, 110, 62); l.Accent = rgb(120, 70, 56); l.Bright = rgb(236, 232, 224);
                    l.Contrast = 0.6; l.RustAmt = 0.5; l.BrightAmt = 0.45; l.CraterAmt = 0.3; l.RayAmt = 0.0; l.IceAmt = 0.3; break;
                case 12: // warm rust-orange with maroon patches, a big rayed crater and pale frost at the limb, almost no other craters (real: UP-V d3-5 A 6 a, XP-H b16-1 B 4 a, 156-175 K)
                    l.Light = rgb(186, 108, 70); l.Dark = rgb(130, 76, 56); l.Accent = rgb(122, 58, 58); l.Bright = rgb(222, 176, 128);
                    l.Contrast = 0.8; l.RustAmt = 0.6; l.BrightAmt = 0.5; l.CraterAmt = 0.1; l.RayAmt = 0.5; l.IceAmt = 0.25; break;
                case 13: // pale grey-white, smooth, with faint tan patches (real: UP-V d3-5 A 6 b, 158 K, 0.6 kPa)
                    l.Light = rgb(200, 198, 194); l.Dark = rgb(172, 168, 164); l.Accent = rgb(170, 140, 108); l.Bright = rgb(226, 214, 190);
                    l.Contrast = 0.4; l.RustAmt = 0.3; l.BrightAmt = 0.4; l.CraterAmt = 0.15; l.RayAmt = 0.0; break;
                case 16: // pale grey with ragged olive-brown and dark olive-green patches, few craters, hardly a rim (real: Qiedea ZK-F c14-3 B 4 a, 163 K, 27 Pa)
                    l.Light = rgb(150, 142, 130); l.Dark = rgb(104, 98, 88); l.Accent = rgb(90, 88, 56); l.Bright = rgb(170, 162, 150);
                    l.Contrast = 0.8; l.RustAmt = 0.6; l.BrightAmt = 0.3; l.CraterAmt = 0.15; l.RayAmt = 0.0; l.AtmGlow = Math.Min(l.AtmGlow, 0.1); break;
                case 17: // yellow-tan with dark red-brown flows and patches, few craters (real: Hypoae Ain PF-W c15-14 2 a, 626 K)
                    l.Light = rgb(204, 168, 96); l.Dark = rgb(110, 58, 42); l.Accent = rgb(122, 52, 40); l.Bright = rgb(226, 196, 128);
                    l.Contrast = 0.9; l.RustAmt = 0.6; l.BrightAmt = 0.3; l.CraterAmt = 0.2; l.RayAmt = 0.0; break;
                case 18: // smooth pale sandy tan, faint darker ground, a few craters (real: Soul Sector JM-W d1-18 5 a, 408 K)
                    l.Light = rgb(196, 166, 114); l.Dark = rgb(166, 136, 94); l.Accent = rgb(170, 132, 88); l.Bright = rgb(214, 190, 140);
                    l.Contrast = 0.4; l.RustAmt = 0.15; l.BrightAmt = 0.2; l.CraterAmt = 0.4; l.RayAmt = 0.0; break;
                case 14: // bright sulphur-yellow with brown blotches and small pits (real: UP-V d3-5 B 2 a, 410 K, airless, major rocky magma volcanism)
                    l.Light = rgb(206, 186, 74); l.Dark = rgb(150, 126, 52); l.Accent = rgb(108, 74, 42); l.Bright = rgb(232, 218, 120);
                    l.Contrast = 0.7; l.RustAmt = 0.55; l.BrightAmt = 0.4; l.CraterAmt = 0.35; l.RayAmt = 0.0; break;
                case 15: // very dark grey-brown with olive-green patches, small craters, dim (real: UP-V d3-31 B 2 a, 515 K, airless)
                    l.Light = rgb(72, 70, 62); l.Dark = rgb(46, 46, 40); l.Accent = rgb(86, 92, 62); l.Bright = rgb(112, 116, 84);
                    l.Contrast = 0.6; l.RustAmt = 0.25; l.BrightAmt = 0.5; l.CraterAmt = 0.45; l.RayAmt = 0.0; break;
                case 10: // deep brick red with ragged tan-gold patches and a few pale patches, almost no craters (real: Qiedea UP-V d3-0 C 10 f, 174 K, 1.6 kPa)
                    l.Light = rgb(146, 66, 54); l.Dark = rgb(98, 48, 44); l.Accent = rgb(190, 148, 92); l.Bright = rgb(226, 186, 112);
                    l.Contrast = 0.9; l.RustAmt = 0.5; l.BrightAmt = 0.7; l.CraterAmt = 0.15; l.RayAmt = 0.0; break;
                case 11: // pale grey ground with orange-gold patches and veins, a few small craters (real: Qiedea UP-V d3-0 C 11 b, 158 K, 0.6 kPa)
                    l.Light = rgb(168, 166, 164); l.Dark = rgb(136, 134, 134); l.Accent = rgb(150, 126, 100); l.Bright = rgb(214, 152, 78);
                    l.Contrast = 0.6; l.RustAmt = 0.3; l.BrightAmt = 0.8; l.CraterAmt = 0.3; l.RayAmt = 0.0; break;
                case 7: // very dark charcoal-brown with dull red patches and small bright-yellow flecks, a couple of craters (real: Qiedea KD-P c7-1 1 c, silicate vapour geysers, 189 K)
                    l.Light = rgb(70, 60, 58); l.Dark = rgb(44, 38, 38); l.Accent = rgb(112, 46, 44); l.Bright = rgb(214, 196, 70);
                    l.Contrast = 0.7; l.RustAmt = 0.7; l.BrightAmt = 0.35; l.CraterAmt = 0.5; l.RayAmt = 0.0; break;
                case 9: // ragged white-grey patches (about half the surface) over a red-brown ground with dense small craters (real: Qiedea HD-O c8-2 2 a, 439 K, 0.06 g, silicate vapour geysers)
                    l.Light = rgb(116, 76, 66); l.Dark = rgb(74, 56, 52); l.Accent = rgb(130, 80, 66); l.Bright = rgb(186, 182, 176);
                    l.Contrast = 1.1; l.RustAmt = 0.3; l.BrightAmt = 0.95; l.CraterAmt = 1.0; l.RayAmt = 0.0; break;
                case 6: // very dark dim blue-grey with grey-green and cream-grey patches under a thick blue limb (real: AB 6 f a, CO2 1.7 kPa, 166 K, far from its star)
                    l.Light = rgb(74, 82, 94); l.Dark = rgb(46, 50, 58); l.Accent = rgb(84, 90, 76); l.Bright = rgb(122, 126, 130);
                    l.Contrast = 0.6; l.RustAmt = 0.3; l.BrightAmt = 0.4; l.CraterAmt = 0.4; l.RayAmt = 0.0; l.AtmGlow = 0.6; break;
                default: // tan-orange, crumpled
                    l.Light = rgb(202, 142, 102); l.Dark = rgb(148, 102, 78); l.Accent = rgb(160, 112, 82); l.Bright = rgb(224, 178, 134);
                    l.Contrast = 0.7; l.RustAmt = 0.3; l.BrightAmt = 0.4; l.CraterAmt = 0.9; l.RayAmt = -0.4; break;
            }
            double temp = detail.SurfaceTemperature;
            if (temp > 0 && temp < 160) l.IceAmt = 0.10 + 0.20 * (((hash >> 9) % 100) / 100.0);   // frost cap on the coldest ones
            if (slateCap) l.IceAmt = Math.Max(l.IceAmt, 0.3);   // the dark slate ones carry a clear white cap (NM-M c10-6 A 2 e, 166 K)
            if (look == 16) l.IceAmt = 0;   // ZK-F c14-3 B 4 a had none
            if (capPin) { l.IceAmt = 0.22; l.Light = rgb(130, 82, 64); l.Dark = rgb(88, 56, 48); l.Accent = rgb(104, 48, 44); l.Bright = rgb(186, 150, 104); l.RustAmt = 0.6; }   // browner than look 10's brick red
            return l;
        }

        // ---- GPU thick-atmosphere worlds (Shaders\AtmoWorld.fx) ----
        // Non-landable High Metal Content bodies with no rings: a tinted surface seen through a haze,
        // clouds and cyclones. Everything else (and any body with rings) keeps the CPU terrain scene.
        public static bool IsAtmoWorld(BodyScanDetail detail, string iconCode) =>
            (iconCode == "HMC" || iconCode == "ICY" || iconCode == "RIB" || iconCode == "WTR" || iconCode == "ELW" || iconCode == "AMW" || iconCode == "RBD") && !detail.Landable && detail.SurfacePressure > 0;

        // Calibrated against 12 real in-game non-landable HMC screenshots matched to their journal
        // scans (see the surface palettes below). Findings that drive this:
        //  - surface colour is NOT set by composition (every body reads iron/nickel/sulphur ~22/17/16),
        //    it varies per body - so it is picked from a curated palette by a stable hash of the name
        //  - surface pressure sets how much haze hides the surface: ~14 MPa and ~650 kPa CO2 bodies
        //    are a smooth pale blue-grey, bodies under ~400 kPa show the surface and storms
        //  - ice caps appear on a minority of bodies, bigger on the very cold ones
        public static AtmoWorldLook GetAtmoWorldLook(BodyScanDetail detail, string iconCode = "HMC")
        {
            var look = PickAtmoWorldLook(detail, iconCode);
            // Water, Earth-like and thickly hazed worlds keep their smooth cloud (the game shots the new style came from were dry ground under thin air), and so does a body marked right before it.
            if (look.LandAmt > 0 || look.GlintAmt > 0 || look.HazeAmt >= 0.7 || ConfirmedLooks.RightBefore(detail.BodyName, "2026-12-29T00:00")) look.CloudStyle = 0;
            // 2027-01-01: icy worlds not marked right before it take the storm style drawn from the shots of AO-G b3-1 C 2 and C 3, OV-L b0 AB 1 and KW-C d2 B 1 a.
            look.StormStyle = iconCode == "ICY" && look.LandAmt <= 0 && look.GlintAmt <= 0 && look.HazeAmt < 0.7 && look.SmudgeAmt <= 0 && !ConfirmedLooks.RightBefore(detail.BodyName, "2027-01-02T05:00");
            return look;
        }

        private static AtmoWorldLook PickAtmoWorldLook(BodyScanDetail detail, string iconCode)
        {
            int hash = StableHash(detail.BodyName);
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);

            double logP = Math.Log10(Math.Max(detail.SurfacePressure, 1.0));
            double haze = Math.Pow(Math.Clamp((logP - 5.1) / 0.8, 0.0, 1.0), 1.5);

            int denseVariant = 0;
            bool ochreFlat = false;   // the muted ochre-tan version of the hot thick CO2 look
            bool sulphurFlat = false;   // pale sulphur-cream version of the hot thick CO2 look (real: Qiedea UP-V d3-0 C 6 and C 7)
            bool orangeFlat = false;   // hot thick CO2 of 1000 K and up: smooth orange-red with hardly any veil
            bool waterOrange = false;   // thick-water rust-orange look: keeps its cyclones and a thinner veil (Qiedea KC-U d3-1 2)
            bool darkCyclone = false;   // the very dark navy cyclone look (real: five mid-pressure bodies, plus Qiedea JC-U d3-1 B 3): navy ground, teal-green limb
            bool rockyMars = false;   // cold rocky body with a moderate atmosphere: ochre-tan Mars look with a big white cap (real: Qiedea NM-M c10-6 A 2 d a)
            bool icyWhite = false;    // icy body under a thin-to-moderate atmosphere (methane too since 2026-12-06): white ice shell with cyclones and cracks (real: Qiedea SA-U d4-21 4 a, 6)
            bool argonTan = false;    // cold thick argon-rich: muted tan-brown under a lilac veil (real: Qiedea SA-U d4-21 3)
            bool marsCap = false;     // cold thin CO2: clear rust-orange Mars with big white caps (real: Qiedea ZK-F c14-3 B 5)
            bool icyKeep = IcyKeepLook.Contains(detail.BodyName ?? "") || IcyConfirmedLegacy.Contains(detail.BodyName ?? "") || IcyRightKeep.Contains(detail.BodyName ?? "");   // icy bodies marked right: later icy atmosphere changes leave them alone
            int pick = hash % 10;
            Color s0, s1;
            double contrast = 1.0;
            bool icy = iconCode == "ICY";
            bool rockyIce = iconCode == "RIB";
            bool water = iconCode == "WTR";
            bool elw = iconCode == "ELW";
            bool amw = iconCode == "AMW";
            bool rocky = iconCode == "RBD";
            if (rocky && haze <= 0.80)
            {
                int rk = hash % 3;
                if (rk == 0)      { s0 = rgb(118, 96, 72);  s1 = rgb(206, 180, 138); }   // tan
                else if (rk == 1) { s0 = rgb(116, 108, 98); s1 = rgb(198, 190, 178); }   // grey-tan
                else              { s0 = rgb(160, 162, 164); s1 = rgb(228, 230, 230); }   // pale grey-white
                contrast = 0.7;
                // 2026-11-25: Qiedea NM-M c10-6 A 2 d a (41 kPa CO2, 213 K, silicate vapour geysers) was Mars-like ochre-tan with a big white cap and white streaky cloud, not grey-tan:
                // two in three of the cold rocky ones with 10 kPa and more take it.
                if (detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 260 && detail.SurfacePressure >= 10000 && (((hash >> 3) % 3) != 0 || detail.BodyName == "Qiedea NM-M c10-6 A 2 d a"))
                { s0 = rgb(166, 118, 66); s1 = rgb(222, 180, 112); contrast = 0.6; rockyMars = true; }
                // 2026-12-19: rocky bodies under a CO2 atmosphere of 30 kPa and more were a cool blue-grey with white blotches in game, where the app drew tan: Eafots TC-M d7-32 A 4 a
                // (280 K, 55 kPa) and GE-A c14-2 6 a (539 K, 308 kPa), both tagged too warm; earlier too-warm tags on thick-atmosphere rocky bodies agree.
                else if ((detail.AtmosphereType ?? "").Contains("CarbonDioxide", StringComparison.OrdinalIgnoreCase) && detail.SurfacePressure >= 30000 && detail.BodyName != "Qiedea GL-V b22-2 B 3 a")
                { s0 = rgb(116, 128, 146); s1 = rgb(198, 208, 222); contrast = 0.6; }
            }
            else if (water)
            {
                s0 = rgb(20, 34, 50); s1 = rgb(58, 86, 110); contrast = 0.5;   // deep ocean blue, slightly lighter in places
                // Always blue (2026-12-29): the brown-olive ocean once used for 290-315 K, from one shot, drew green water worlds.
            }
            else if (elw)
            {
                s0 = rgb(8, 28, 62); s1 = rgb(22, 62, 112); contrast = 0.45;  // open ocean: deep blue, a little lighter in places
            }
            else if (amw)
            {
                s0 = rgb(52, 28, 24); s1 = rgb(92, 52, 40); contrast = 0.35;   // dark maroon-brown basins
            }
            else if (rockyIce)
            {
                // Rocky ice worlds (real: XR-D c12-3 A 6/A 8/A 9, ZM-D c12-0 A 6 - all non-landable at tens to
                // hundreds of MPa): a smooth pale blue-grey / aqua / lavender-white shell with fine cracks.
                int rp = hash % 3;
                if (rp == 0)      { s0 = rgb(150, 170, 178); s1 = rgb(196, 210, 214); }
                else if (rp == 1) { s0 = rgb(140, 170, 172); s1 = rgb(186, 212, 210); }
                else              { s0 = rgb(160, 172, 184); s1 = rgb(204, 212, 222); }
                // Thinner atmospheres (real: DG-F b25-0 A 1, methane 305 kPa; A 2, helium 44 kPa) let the surface
                // show: pale cream (methane) or mint-white ice, so blend from the dense smooth shell towards that.
                bool methane = (detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase);
                Color lowS0 = methane ? rgb(216, 210, 192) : rgb(204, 222, 216);
                Color lowS1 = methane ? rgb(248, 244, 232) : rgb(240, 248, 244);
                if ((detail.AtmosphereType ?? "").Contains("Argon", StringComparison.OrdinalIgnoreCase) || detail.AtmosphereComposition.Any(g => g.Percent >= 50 && g.Name.Contains("Argon", StringComparison.OrdinalIgnoreCase))) { lowS0 = rgb(224, 218, 200); lowS1 = rgb(246, 242, 230); }   // cream-ivory under argon (real: Qiedea UU-H b16-3 3, 99% argon, 28 kPa)
                Color Blend(Color a, Color b, double t) => Color.FromRgb(
                    (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
                s0 = Blend(lowS0, s0, haze);
                s1 = Blend(lowS1, s1, haze);
                contrast = 0.45;
            }
            else if (icy)
            {
                // Icy worlds with a real atmosphere: cool slate / teal-grey / lavender-grey ice under the haze.
                // (Real example: XR-D c12-3 B 4, methane 562 kPa, 148 K - a pale blue-grey, cracked ice shell.)
                int ip = hash % 3;
                // Methane atmospheres tint the shell mint-aqua (real: PW-N d6-2 9, 1.3 GPa, and XR-D c12-3 B 4) - hypothesis.
                bool icyMethane = (detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase);
                if (icyMethane) ip = 1;
                if (ip == 0)      { s0 = rgb(110, 128, 140); s1 = rgb(164, 184, 194); }
                else if (ip == 1) { s0 = icyMethane ? rgb(150, 188, 180) : rgb(96, 130, 130); s1 = icyMethane ? rgb(204, 232, 224) : rgb(152, 188, 186); }
                else              { s0 = rgb(118, 120, 140); s1 = rgb(170, 172, 192); }
                // Methane mint lifted towards white: Qiedea SA-U d4-21 5 (1.4 GPa) was pale mint-white with long dark crevasses. Bodies marked right keep the old mint (AL-W d2-5 6).
                if (icyMethane && !icyKeep) { s0 = rgb(172, 204, 198); s1 = rgb(218, 238, 234); }
                contrast = 0.55;
                // Argon-rich atmospheres tint the shell warm ivory (real: PW-N d6-2 9 a, 704 kPa, 103 K) - hypothesis.
                // (2026-12-05: only from 300 kPa up; Eafots TO-Q b32-0 A 7, argon-rich 129 kPa, 83 K, was the white shell with storm rings, so thinner argon takes the white branch)
                if ((detail.AtmosphereType ?? "").Contains("Argon", StringComparison.OrdinalIgnoreCase) && (detail.SurfacePressure >= 300000 || IcyAtmoWhiteOld.Contains(detail.BodyName ?? "")))
                { s0 = rgb(188, 184, 166); s1 = rgb(234, 232, 216); }
                // 2026-11-25: under a thin-to-moderate nitrogen or helium atmosphere (Qiedea SA-U d4-21 4 a, 186 kPa nitrogen, 94 K; SA-U d4-21 6, 46 kPa helium, 71 K) the shell was
                // white with a mint tint, rough grey-blue patches, cyclones and fine red-brown cracks, where the app drew a slate blue-grey.
                else if (detail.SurfacePressure < 1.0e6 && !icyKeep)   // 2026-12-06: methane too (Hypoae Ain OF-W c15-7 4 a-f, 20-33 kPa and 433 kPa, 105-149 K: pale blue-grey shell, violet storm rings; the app drew mint cloud)
                { s0 = rgb(176, 190, 194); s1 = rgb(236, 242, 240); contrast = 0.7; icyWhite = true; }
            }
            else if (haze > 0.80)
            {
                // Very dense atmospheres come in three real looks (PW-N d6-2 1/2/3, all 16-28 MPa CO2 and hot, yet orange-red,
                // near-black and pale blue-grey; the 14 MPa UA-L d9-45 2 is pale blue-grey too), so a name hash picks one.
                denseVariant = (hash >> 2) % 4;
                if (denseVariant == 3) denseVariant = 5;   // 4 is reserved for the very-hot lava look
                // Very dense and cold (under 300 K): dark navy basins on cream land under a huge ice cap (real: Qiedea AQ-N c7-0 A 7, 31 MPa of argon-rich nitrogen, 254 K) or on red-orange land with almost no cap (its barycentre partner A 6, 11 MPa, 244 K); both of the two seen, so three in four.
                if (detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 300 && detail.SurfacePressure >= 5.0e6 && ((hash >> 13) % 4) != 3) denseVariant = 9;
                // Cold and dense but under 5 MPa: a smooth pale lilac-grey veil over the whole disc about six times in ten (real: Qiedea QY-P c6-0 B 2, argon-rich 1.26 MPa, 173 K).
                else if (detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 300 && (detail.SurfaceTemperature < 200 || ((hash >> 13) % 10) < 6)) denseVariant = 6;   // under 200 K always the veil: Qiedea KG-O c9-0 C 2 (128 K, 1.9 MPa nitrogen) was a smooth pale blue-grey haze with no caps, where the ochre-tan Mars look came from bodies of 214 K and up
                // Extremely hot bodies (real: RR-N d6-47 A 1, 2,154 K) are near-black with glowing red lava patches.
                bool veryHot = detail.SurfaceTemperature >= 1500;
                // Methane-rich: one real example (PW-N d6-2 8, 2.9 MPa, 372 K) was olive-green under a teal haze - a guess
                // that methane tints the surface that way, to be confirmed with more methane bodies.
                // Two real methane bodies, two looks: PW-N d6-2 8 was olive-green under a teal haze, Qiedea JC-U d3-1 A 10 (hot thick methane-rich, 11.5 MPa, 577 K)
                // a pale blue-grey veil with pink and blue patches and a pale cap. The body name picks.
                if ((detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase)) { int mv = (hash >> 6) % 3; denseVariant = mv == 0 ? 3 : mv == 1 ? 6 : 9; if (detail.SurfaceTemperature >= 550 && detail.BodyName != "Qiedea TA-U d4-50 AB 6") denseVariant = 6; }   // AB 6 (550 K, 4 MPa) was khaki land with dark teal basins and a white cap in game   // hot thick methane (577 K, 627 K: JC-U d3-1 A 10, UP-V d3-0 AB 1) was a smooth pale blue-grey shell both times   // 9: khaki land under a beige haze with dark navy basins (real: Qiedea MX-T d3-0 7, 19.9 MPa, 467 K)
                if (detail.BodyName == "Qiedea TA-U d4-50 AB 6") denseVariant = 9;
                if (rocky) denseVariant = 0;   // real dense rocky bodies (RR-N d6-47 A 2 a, 3.3 MPa) were a pale blue-grey shell
                // Cold thick atmospheres (real: Qiedea ZW-R d5-22 A 5, 3.49 MPa nitrogen/argon, 214 K): a Mars-like ochre-tan surface under a thin
                // lavender haze with white polar caps. One data point - a hypothesis that the cold ones look like this.
                if (detail.SurfaceTemperature >= 200 && detail.SurfaceTemperature < 300 && !rocky && (detail.AtmosphereType ?? "").IndexOf("Methane", StringComparison.OrdinalIgnoreCase) < 0
                    && (detail.AtmosphereType ?? "").IndexOf("Water", StringComparison.OrdinalIgnoreCase) < 0) denseVariant = 7;
                // Water atmospheres (steam): pale blue-grey, as steam clouds are. One real body so far - Qiedea ZW-R d5-22 A 3,
                // hot thick water, 951 kPa, 659 K: a pale blue-grey veil with faint brown showing through - a hypothesis for the rest.
                if ((detail.AtmosphereType ?? "").Contains("Water", StringComparison.OrdinalIgnoreCase) && !(detail.SurfaceTemperature >= 1500)) denseVariant = 6;
                // 2026-11-25, Qiedea SA-U d4-21: thick ammonia (2: ammonia/nitrogen/methane, 1.7 MPa, 450 K) was a warm mauve-brown ground under grey-white swirling cloud with a
                // peach limb and a cream cap, not the pale blue-grey shell; cold thick argon-rich (3: 4.5 MPa, 139 K) was a muted tan-brown ground under a thin lilac veil with grey-white
                // wisps. (QY-P c6-0 B 2, argon-rich 1.26 MPa 173 K, was the lilac-grey veil, so the argon look takes half of them.)
                bool ammoniaThick = !rocky && (detail.AtmosphereType ?? "").Contains("Ammonia", StringComparison.OrdinalIgnoreCase) && !veryHot;
                if (ammoniaThick) denseVariant = 10;
                else if (!rocky && denseVariant == 6 && detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 200 && detail.SurfacePressure < 5.0e6 && (detail.AtmosphereType ?? "").Contains("Argon", StringComparison.OrdinalIgnoreCase)
                    && detail.BodyName != "Qiedea QY-P c6-0 B 2" && (((hash >> 17) & 1) == 0 || detail.BodyName == "Qiedea SA-U d4-21 3"))   // only the cold veil picks: the argon-rich references AQ-N c7-0 A 6/A 7 (navy basins) and ZW-R d5-22 A 5 (ochre) keep theirs
                { denseVariant = 7; argonTan = true; }
                if (veryHot)                { denseVariant = 4; s0 = rgb(14, 14, 17); s1 = rgb(34, 33, 38); contrast = 0.8; }
                else if (denseVariant == 10) { s0 = rgb(104, 80, 72); s1 = rgb(170, 140, 122); contrast = 0.8; }   // warm mauve-brown (ammonia)
                else if (argonTan)          { s0 = rgb(140, 106, 82); s1 = rgb(204, 166, 130); contrast = 0.6; }   // muted tan-brown (cold argon)
                else if (denseVariant == 6) { s0 = rgb(112, 98, 98); s1 = rgb(146, 162, 188); contrast = 0.75; }   // faint brown-grey under a pale blue-grey steam veil (see the atmoLook override below)
                else if (denseVariant == 7) { s0 = rgb(176, 120, 66); s1 = rgb(230, 182, 108); contrast = 0.45; }   // ochre-tan, Mars-like (atmoLook override below)
                else if (denseVariant == 3) { s0 = rgb(74, 78, 44); s1 = rgb(132, 130, 78); contrast = 0.5; }   // olive-green
                else if (denseVariant == 1) { s0 = rgb(150, 70, 40); s1 = rgb(206, 104, 58); contrast = 0.5; }   // orange-red
                else if (denseVariant == 9) { s0 = rgb(44, 50, 72); s1 = (detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase) ? rgb(184, 166, 134) : (haze <= 0.80 || ((hash >> 5) & 1) == 1) ? rgb(224, 112, 86) : rgb(234, 212, 166); contrast = 1.6; }   // cream or red-orange land, dark navy basins
                else if (denseVariant == 5) { s0 = rgb(150, 126, 70); s1 = rgb(236, 208, 128); contrast = 0.9; }   // pale blue-grey with a yellow wash (real: RR-N d6-47 B 3)
                else if (denseVariant == 2) { s0 = rgb(24, 26, 32);  s1 = rgb(46, 50, 58);  contrast = 0.5; }   // near-black
                else                        { s0 = rgb(112, 124, 140); s1 = rgb(162, 174, 188); contrast = 0.7; }   // slate
            }
            else if (iconCode == "HMC" && !detail.Landable && detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 260 && detail.SurfacePressure is >= 100000 and <= 1000000 && ((hash >> 11) % 3) != 0)
            {
                // Cold mid-pressure HMC: pale sandy ochre-tan under a bright teal limb with a big white cap and rough white bumps (real: Qiedea ER-U d3-6 10, 218 K, 235 kPa;
                // the dense cold ZW-R d5-22 A 5 was the same Mars-like family). Two in three, one real body of its own so far.
                s0 = rgb(170, 132, 84); s1 = rgb(226, 198, 146); contrast = 0.5;
            }
            else if (iconCode == "HMC" && !detail.Landable && haze <= 0.80 && detail.SurfacePressure is >= 20000 and <= 1000000 && ((hash >> 15) % 10) < 2)
            {
                // Red-orange Mars-like land with dark navy basins, a pale cap and white cyclones at mid pressure (real: Qiedea IR-V d2-1 2, water-rich nitrogen at 128 kPa and 346 K);
                // the same look as the very dense cold worlds, about one in five of them.
                denseVariant = 9; s0 = rgb(44, 50, 72); s1 = rgb(224, 112, 86); contrast = 1.6;
            }
            else if (iconCode == "HMC" && (detail.AtmosphereType ?? "").Contains("Nitrogen", StringComparison.OrdinalIgnoreCase))
            {
                // Nitrogen atmospheres on HMC planets are one of two looks, picked by the body name: ochre-gold with white cyclones (Qiedea ZW-R d5-22 BC 4 and A 5,
                // BO-M c9-1 A 1) or very dark navy with white cyclones (Qiedea JC-U d3-1 A 7, 196 kPa); no pressure separates them.
                if (((hash >> 4) & 1) == 0) { s0 = rgb(178, 120, 62); s1 = rgb(240, 194, 108); contrast = 0.55; }
                else { s0 = rgb(18, 24, 34); s1 = rgb(46, 58, 74); contrast = 1.2; darkCyclone = true; }
            }
            else if (iconCode == "HMC" && !detail.Landable && detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 260 && (detail.AtmosphereType ?? "").Contains("CarbonDioxide", StringComparison.OrdinalIgnoreCase)
                && detail.SurfacePressure is >= 5000 and < 100000 && detail.BodyName != "Qiedea ER-U d3-6 7" && (((hash >> 7) % 3) != 0 || detail.BodyName == "Qiedea ZK-F c14-3 B 5" || detail.BodyName == "Qiedea UG-P c8-4 A 3"))
            {
                // 2026-11-28: Qiedea ZK-F c14-3 B 5 (196 K, 9.9 kPa CO2, in person) was a clear Mars: rust-orange with a few dark spots and big ragged white polar caps, no clouds and
                // hardly any haze, where the app drew dark olive-brown with white cyclones. Qiedea UG-P c8-4 A 3 (206 K, 18 kPa) was the same with white clouds and cyclones, so half of
                // them keep their weather. Two in three of the cold thin-CO2 ones (ER-U d3-6 7, the dark cyclone reference, stays out).
                s0 = rgb(124, 60, 32); s1 = rgb(172, 94, 54); contrast = 0.6; marsCap = true;
            }
            else if (iconCode == "HMC" && (detail.AtmosphereType ?? "").Contains("CarbonDioxide", StringComparison.OrdinalIgnoreCase)
                && detail.SurfacePressure is >= 5000 and <= 100000 && ((hash >> 4) & 3) == 0)
            {
                // Mid-pressure CO2: gold-ochre for about a quarter (Qiedea TU-M c8-0 C 5); the rest keep the ordinary pick.
                s0 = rgb(178, 120, 62); s1 = rgb(240, 194, 108); contrast = 0.55;
            }
            else if (iconCode == "HMC" && !detail.Landable && haze <= 0.80 && detail.SurfacePressure is >= 5000 and <= 600000 && ((hash >> 5) % 20) < 3)   // lower bound was 20000: ER-U d3-6 7 (10 kPa, oxygen-rich) was the dark cyclone look too
            {
                // The very dark navy cyclone look turned up on five bodies of mid pressure and very different gas (CO2 36 and 132 kPa, argon 44, nitrogen 196, water 499:
                // Qiedea DJ-M c9-1 5, PK-L c9-1 B 3, JC-U d3-1 A 7 and B 1, SU-M c8-1 B 6), so about three in ten of them draw it.
                s0 = rgb(18, 24, 34); s1 = rgb(46, 58, 74); contrast = 1.2; darkCyclone = true;
            }
            else if (pick <= 3)     { s0 = rgb(176, 106, 56);  s1 = rgb(232, 152, 92); }                   // ochre / orange (brightened to match a real orange Mars-like body, Qiedea ZW-R d5-22 BC 4)
            else if (pick == 4)     { s0 = rgb(92, 40, 30);    s1 = rgb(150, 72, 52); }                      // rust red
            else if (pick <= 6)     { s0 = rgb(66, 52, 44);    s1 = rgb(118, 96, 80); }                      // brown
            else if (pick == 7 || pick == 8) { s0 = rgb(94, 76, 40); s1 = rgb(164, 130, 72); }                     // olive-gold (was greener; real: Qiedea TU-M c8-0 C 5, golden ochre)
            else                    { s0 = rgb(18, 24, 34);    s1 = rgb(46, 58, 74); contrast = 1.2; darkCyclone = true; }       // dark charcoal with a faint rust undertone (real: PW-N d6-2 6, 63 kPa, 242 K)

            // Ice caps: about one body in five, larger on the cold ones (the first version gave 40% a big one; real ones such as K: B 3, C 8 and C 3 had none).
            bool hasCap = ((hash >> 5) % 10) < 2;
            double cold = detail.SurfaceTemperature > 0 ? Math.Clamp((330 - detail.SurfaceTemperature) / 200.0, 0, 1) : 0;
            double cap = hasCap ? (0.22 + 0.28 * (((hash >> 9) % 100) / 100.0) + 0.14 * cold) * (haze < 0.6 ? 0.6 : 1.0) : 0.0;

            // Hot bodies. Real: Qiedea EB-X e1-0 3 (sulphur dioxide, 404 kPa, 1176 K) is near-black with scattered glowing red patches, as are the hot
            // Metal-rich body 2 (1427 K) and RR-N d6-47 A 1 (2154 K); Qiedea GI-X b19-0 5 at 1086 K was still a smooth orange-red, so the line is taken
            // at 1130 K. Silicate-vapour atmospheres are the exception: their cloud layer is pale (EB-X e1-0 1 at 6879 K, GH-U d3-6 1 at 4007 K).
            if (!icy && !rockyIce && !water && !elw)
            {
                bool silicate = (detail.AtmosphereType ?? "").IndexOf("Silicate", StringComparison.OrdinalIgnoreCase) >= 0;
                // Above about 2500 K the cloud layer is pale whatever the gas (Qiedea EB-X e1-0 13, water with silicates, 3002 K: white; GH-U d3-6 1, 4007 K: cream;
                // EB-X e1-0 1, 6879 K: yellow-green), while RR-N d6-47 A 1 at 2154 K and EB-X e1-0 3 at 1176 K were near-black.
                // Thick hot atmospheres are pale too (OS-T d3-2 3: hot water at 265 MPa and 1480 K, pale yellow-cream; the near-black ones, EB-X e1-0 3 and RR-N A 1, had thin or moderate atmospheres).
                bool co2Thick = (detail.AtmosphereType ?? "").IndexOf("Carbon", StringComparison.OrdinalIgnoreCase) >= 0 && detail.SurfacePressure >= 5.0e6;
                // Above 2500 K it takes a really thick atmosphere (about 500 MPa up: EB-X e1-0 13 at 1.94 GPa, GH-U d3-6 1 at 908 MPa) to make the cloud pale; UP-V d3-4 C 1 (CO2-rich with 71% silicates in
                // the mix, but not a silicate-vapour atmosphere type) at 3058 K and 136 MPa was near-black with glowing red lava patches, so under that pressure the lava look applies.
                bool veryThick = detail.SurfacePressure >= 5.0e8;
                if (silicate || (detail.SurfaceTemperature >= 2500 && (veryThick || detail.SurfacePressure <= 0)) || (detail.SurfaceTemperature >= 1130 && detail.SurfaceTemperature < 2000 && detail.SurfacePressure >= 5.0e6 && !co2Thick)) denseVariant = 8;   // 2026-12-19: pale up to 2000 K, not 2500: Eafots GE-A c14-2 6 (hot thick water, 2290 K, 3 GPa) was near-black with a few red sparks in game; RR-N d6-47 A 1 (2154 K) the same
                else if (detail.SurfaceTemperature >= 2500) { denseVariant = 4; s0 = rgb(14, 14, 17); s1 = rgb(34, 33, 38); contrast = 0.8; }
                // 2026-11-29: hot thick CO2 at 2000 K and up is a lava world too: Qiedea YM-Q d6-27 C 3 (2101 K, 485 MPa, silicate vapour geysers) was dark charcoal-brown with glowing red
                // lava patches in game, where the app drew the pale sulphur-ochre cloud. A browner ground than the near-black lava look.
                else if (co2Thick && detail.SurfaceTemperature >= 2000) { denseVariant = 4; s0 = rgb(28, 20, 16); s1 = rgb(58, 42, 32); contrast = 0.8; }
                // Hot thick CO2 of 1000 K and up stays a smooth saturated orange-red (real: Qiedea IR-V d2-0 5, 27 MPa, 1276 K; GI-X b19-0 5 at 1086 K earlier): a thin veil, dark red flecks.
                else if (co2Thick && detail.SurfaceTemperature >= 1000) { denseVariant = 1; s0 = rgb(160, 72, 38); s1 = rgb(214, 102, 52); contrast = 0.6; orangeFlat = true;
                    // Half of them are a muted ochre-tan with pale cloud patches instead (real: Qiedea AL-W d2-5 1 and 2, F7 star, 1031 to 1212 K at 28 to 30 MPa: dim ochre-brown and beige-tan, not orange-red).
                    int hv = (hash >> 9) % 3;   // a third of them are smooth sulphur-ochre to pale cream with soft dark patches and black pits (real: Qiedea UP-V d3-0 C 6, 1060 K, 9 MPa, and C 7, 1404 K, 99 MPa)
                    if (hv == 1) { s0 = rgb(92, 74, 50); s1 = rgb(178, 150, 108); contrast = 0.6; ochreFlat = true; }
                    else if (hv == 2) { s0 = rgb(150, 124, 62); s1 = rgb(232, 208, 128); contrast = 0.5; ochreFlat = true; sulphurFlat = true; } }
                else if (detail.SurfaceTemperature >= 1130)
                {
                    denseVariant = 4; s0 = rgb(14, 14, 17); s1 = rgb(34, 33, 38); contrast = 0.8;
                }
            }

            // Hot thick CO2 worlds of 600-1130 K: a pale blue-grey veil over salmon-pink patches (real: Qiedea OS-T d3-3 2 and 3, CA-P c6-0 4: 705 K, 923 K and 844 K at 9 to 12 MPa),
            // the orange-red veil look with a pinker surface and a thicker veil; about seven in ten of them, from 1 MPa up (a fourth body, AQ-N c7-0 A 4 at 1.5 MPa and 853 K, was almost all veil).
            bool salmonVeil = false;
            if (iconCode == "HMC" && !detail.Landable && !rocky && detail.SurfaceTemperature >= 600 && detail.SurfaceTemperature < 1000 && detail.SurfacePressure >= 1.0e6
                && (detail.AtmosphereType ?? "").IndexOf("Carbon", StringComparison.OrdinalIgnoreCase) >= 0 && ((hash >> 11) % 10) < 9
                && ((hash >> 11) % 10) < 6 && detail.BodyName != "Qiedea TA-U d4-50 AB 4")   // 2026-11-23: six in ten, not nine; Qiedea TA-U d4-50 AB 4 (707 K, 7.2 MPa) was cream-yellow with grey-blue patches and dark pits
            {
                denseVariant = 1; s0 = rgb(176, 100, 88); s1 = rgb(238, 148, 128); contrast = 0.5; salmonVeil = true;
                // One in three has a cream-orange surface under the veil instead of salmon-pink (real: Qiedea UP-V d3-3 3, 987 K, 16.5 MPa: pale blue-white veil over cream-orange clouds, a few dark navy spots).
                if (((hash >> 14) % 3) == 0) { s0 = rgb(186, 142, 104); s1 = rgb(238, 196, 146); }
            }

            if (iconCode == "HMC" && !detail.Landable && !rocky && detail.SurfaceTemperature >= 600 && detail.SurfaceTemperature < 1000 && detail.SurfacePressure >= 1.0e6
                && (detail.AtmosphereType ?? "").IndexOf("Carbon", StringComparison.OrdinalIgnoreCase) >= 0 && !salmonVeil && (((hash >> 11) % 10) < 9 || detail.BodyName == "Qiedea TA-U d4-50 AB 4"))
            {
                denseVariant = 1; s0 = rgb(150, 124, 62); s1 = rgb(232, 208, 128); contrast = 0.7; ochreFlat = true; sulphurFlat = true;   // the thinly veiled cream-yellow look
            }

            // Thick water atmospheres (about 0.1-0.6 MPa) come in four real looks (gold ochre added from Qiedea KC-U d3-1 4) with no pressure or temperature rule between them: a dusty brown
            // (AU-Y b17-0 A 2), rust-orange under a pale blue-grey veil (SU-M c8-1 B 5; C 3 without the veil) and very dark with white cyclones (SU-M c8-1 B 6).
            // B 5 and B 6 were a near-identical pair with opposite looks, so the body name picks. The thickest steam (ZW-R d5-22 A 3) keeps its pale veil.
            if (iconCode == "HMC" && !detail.Landable && haze <= 0.80 && detail.SurfacePressure >= 100000 && detail.SurfaceTemperature < 1130
                && (detail.AtmosphereType ?? "").IndexOf("Water", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int wv = (hash >> 3) % 4;
                if (wv == 1) { s0 = rgb(150, 70, 40); s1 = rgb(206, 104, 58); contrast = 0.5; denseVariant = 1; waterOrange = true; }
                else if (wv == 2) { s0 = rgb(18, 24, 34); s1 = rgb(46, 58, 74); contrast = 1.2; darkCyclone = true; }
                else if (wv == 3) { s0 = rgb(178, 120, 62); s1 = rgb(240, 194, 108); contrast = 0.55; }   // golden ochre (Qiedea KC-U d3-1 4)
            }

            var atmoLook = new AtmoWorldLook
            {
                Surf0 = s0, Surf1 = s1,
                Haze = rgb(152, 168, 186), Cloud = rgb(238, 244, 250), Cap = rgb(238, 230, 214), Glow = rgb(150, 190, 230),
                HazeAmt = haze,
                SurfContrast = contrast,
                CycloneAmt = haze > 0.8 ? 0.0 : 0.35 + 0.65 * (1.0 - haze),   // very dense atmospheres show no storms
                CloudAmt = 0.55 + 0.35 * (1.0 - haze),
                CapAmt = Math.Clamp(cap, 0, 0.95),
                Tilt = (((hash >> 3) % 100) / 100.0 - 0.5) * 0.35,
                Pitch = (((hash >> 12) % 9) - 4) * 0.08,
                Seed = (hash % 5000) / 100.0 + 1.0,
            };
            if (marsCap)
            {
                bool clear = detail.BodyName == "Qiedea ZK-F c14-3 B 5" || (detail.BodyName != "Qiedea UG-P c8-4 A 3" && ((hash >> 9) & 1) == 0);
                atmoLook.HazeAmt = 0.06; atmoLook.CloudAmt = clear ? 0.05 : 0.45; atmoLook.CycloneAmt = clear ? 0.0 : 0.5;
                atmoLook.Cap = rgb(228, 228, 230); atmoLook.CapAmt = 0.42; atmoLook.Glow = rgb(120, 140, 170);
            }
            if (darkCyclone && !icy && !rockyIce)
            {
                // Four dark-cyclone looks, picked by the name: navy-teal (Qiedea JC-U d3-1 B 3), warm charcoal-brown (KC-U d3-1 3, DJ-M c9-1 5), dark olive-brown
                // with a blue-white rim (BA-P c6-0 1, a K0 star) and dark plum with a lilac rim (BA-P c6-0 4).
                // Argon-rich atmospheres: dark mauve-brown ground with white cyclones and a pale lilac-white rim (real: Qiedea KG-O c9-0 C 1, 133 K, 34 kPa argon; C 3, 19.5 kPa argon, was marked right and keeps its pick).
                bool argonDark = detail.BodyName != "Qiedea KG-O c9-0 C 3" && ((detail.AtmosphereType ?? "").Contains("Argon", StringComparison.OrdinalIgnoreCase) || detail.AtmosphereComposition.Any(g => g.Percent >= 50 && g.Name.Contains("Argon", StringComparison.OrdinalIgnoreCase)));
                int dcv = argonDark ? 4 : (hash >> 9) % 4;
                switch (dcv)
                {
                    case 4: atmoLook.Surf0 = rgb(46, 34, 38); atmoLook.Surf1 = rgb(100, 78, 80); atmoLook.Haze = rgb(150, 136, 154); atmoLook.Glow = rgb(170, 160, 200); atmoLook.Cloud = rgb(236, 238, 246); atmoLook.CloudAmt = 0.6; break;
                    case 0: atmoLook.Haze = rgb(96, 128, 150); atmoLook.Glow = rgb(92, 168, 186); break;
                    case 1: atmoLook.Surf0 = rgb(34, 28, 30); atmoLook.Surf1 = rgb(72, 66, 70); break;
                    case 2: atmoLook.Surf0 = rgb(40, 31, 16); atmoLook.Surf1 = rgb(98, 78, 44); break;
                    default: atmoLook.Surf0 = rgb(38, 28, 42); atmoLook.Surf1 = rgb(80, 64, 84); atmoLook.Haze = rgb(124, 108, 150); atmoLook.Glow = rgb(150, 130, 182); break;
                }
            }
            if (!icy && !rockyIce && denseVariant == 7)
            {
                // Thin lavender-blue haze that shows mostly at the limb, soft low-contrast dark spots, and white caps (cold).
                atmoLook.Haze = rgb(150, 140, 186); atmoLook.Glow = rgb(150, 156, 222);
                atmoLook.Cloud = rgb(214, 204, 206); atmoLook.CycloneAmt = 0.0; atmoLook.CloudAmt = 0.12;
                atmoLook.HazeAmt = 0.28; atmoLook.SurfContrast = 0.8;
                atmoLook.Cap = rgb(232, 230, 236); atmoLook.CapAmt = Math.Clamp(0.10 + (300.0 - detail.SurfaceTemperature) / 800.0, 0.10, 0.30);
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.35, 0.30, 0.89);
                if (argonTan) { atmoLook.Haze = rgb(170, 160, 196); atmoLook.Glow = rgb(184, 176, 220); atmoLook.HazeAmt = 0.36; atmoLook.Cloud = rgb(210, 212, 224); atmoLook.CloudAmt = 0.35; atmoLook.CapAmt = 0; atmoLook.FleckAmt = 0.6; }
            }
            else if (!icy && !rockyIce && denseVariant == 10)
            {
                // Thick ammonia: mauve-brown ground showing through grey-white swirling cloud, a peach-tan limb and a cream polar cap (real: Qiedea SA-U d4-21 2).
                atmoLook.Haze = rgb(184, 156, 140); atmoLook.Glow = rgb(224, 176, 138);
                atmoLook.Cloud = rgb(178, 180, 194); atmoLook.CycloneAmt = 0.0; atmoLook.CloudAmt = 0.75; atmoLook.CloudScale = 1.6;
                atmoLook.HazeAmt = 0.42; atmoLook.SurfContrast = 0.9;
                atmoLook.Cap = rgb(228, 216, 198); atmoLook.CapAmt = 0.22;
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.25, 0.25, 0.93);
            }
            else
            if (!icy && !rockyIce && denseVariant == 6)
            {
                // Steam veil: a thick, soft, pale blue-grey cloud layer with the brownish surface only just showing in blotches.
                atmoLook.Haze = rgb(168, 184, 204); atmoLook.Glow = rgb(170, 200, 232);
                atmoLook.Cloud = rgb(168, 186, 210); atmoLook.CycloneAmt = 0.0; atmoLook.CloudAmt = 0.6; atmoLook.CapAmt = 0;
                atmoLook.HazeAmt = 0.62; atmoLook.SurfContrast = 1.0;
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.20, 0.20, 0.96);
            }
            else
            if (!icy && !rockyIce && denseVariant == 5)
            {
                atmoLook.Haze = rgb(150, 170, 188); atmoLook.Glow = rgb(130, 170, 205);
                atmoLook.Cloud = rgb(222, 224, 226); atmoLook.CycloneAmt = 0.0; atmoLook.CloudAmt = 0.2; atmoLook.CapAmt = 0;
                atmoLook.HazeAmt = 0.80; atmoLook.FleckAmt = 1.0;   // small dark blotches show through the haze
            }
            else if (!icy && !rockyIce && denseVariant == 4)
            {
                atmoLook.Haze = rgb(34, 34, 40); atmoLook.Glow = rgb(70, 90, 112);
                atmoLook.Cloud = rgb(120, 100, 82); atmoLook.CycloneAmt = 0.0; atmoLook.CloudAmt = 0.18; atmoLook.CapAmt = 0;
                atmoLook.HazeAmt = 0.35;
                atmoLook.HotAmt = Math.Clamp((detail.SurfaceTemperature - 1300.0) / 900.0, 0.45, 1.0);
                if (detail.SurfaceTemperature >= 2000 && detail.SurfaceTemperature < 2500 && detail.SurfacePressure >= 5.0e6 && (detail.AtmosphereType ?? "").IndexOf("Carbon", StringComparison.OrdinalIgnoreCase) < 0) atmoLook.HotAmt = Math.Min(atmoLook.HotAmt, 0.3);   // 2026-12-19: GE-A c14-2 6 (hot thick water) showed only a few red sparks
            }
            else if (!icy && !rockyIce && denseVariant == 9)
            {
                // A huge white ice cap over the top (and a thinner band at the bottom), cream-tan land and dark navy basins, a thin pale-blue rim, no storms.
                atmoLook.Haze = rgb(204, 212, 228); atmoLook.Glow = rgb(150, 190, 232); atmoLook.Cloud = rgb(240, 244, 250);
                atmoLook.CycloneAmt = haze > 0.80 ? 0.0 : 0.5; atmoLook.CloudAmt = haze > 0.80 ? 0.08 : 0.35; atmoLook.HazeAmt = 0.15;
                atmoLook.Cap = rgb(244, 244, 248); atmoLook.CapAmt = haze <= 0.80 ? 0.35 : ((hash >> 5) & 1) == 0 ? 0.85 : 0.10; atmoLook.SurfContrast = 1.6;   // the cream version has the huge cap, the red-orange one almost none
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.20, 0.20, 0.96);
                if ((detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase))
                {
                    // The methane version: khaki land seen through a beige haze, dark navy basins, a teal limb, a small pale cap at the top.
                    atmoLook.Haze = rgb(176, 160, 134); atmoLook.HazeAmt = 0.42; atmoLook.Glow = rgb(96, 172, 192); atmoLook.Cloud = rgb(214, 204, 184); atmoLook.CloudAmt = 0.25;
                    atmoLook.CapAmt = 0.14; atmoLook.SurfContrast = 1.7;
                }
            }
            else if (!icy && !rockyIce && denseVariant == 8)
            {
                // Silicate vapour atmosphere (real: Qiedea EB-X e1-0 1, 6879 K: smooth pale yellow-green cream with olive cloud blotches and a few dark flecks;
                // Qiedea GH-U d3-6 1, 4007 K: pale cream with dark veins and a few red patches). Even frontal light, no rim, no storms, no caps.
                // The hue varies per body: cream, yellow-green or white-grey.
                switch ((hash >> 6) % 3)
                {
                    case 0:  // cream (GH-U d3-6 1)
                        atmoLook.Surf0 = rgb(120, 102, 80); atmoLook.Surf1 = rgb(214, 198, 160);
                        atmoLook.Haze = rgb(214, 200, 166); atmoLook.Glow = rgb(220, 208, 180); atmoLook.Cloud = rgb(238, 230, 208); break;
                    case 1 when detail.BodyName != "Qiedea EB-X e1-0 1" && ((hash >> 9) & 1) == 1:
                        // khaki-tan (Qiedea YM-Q d6-22 1, 8849 K: tan with soft brown cloud blotches, a few dark flecks and grey-blue patches), half of the yellow-green slot
                        atmoLook.Surf0 = rgb(112, 86, 50); atmoLook.Surf1 = rgb(206, 178, 118);
                        atmoLook.Haze = rgb(200, 176, 124); atmoLook.Glow = rgb(196, 176, 130); atmoLook.Cloud = rgb(222, 204, 160); break;
                    case 1:  // yellow-green (EB-X e1-0 1)
                        atmoLook.Surf0 = rgb(122, 122, 84); atmoLook.Surf1 = rgb(208, 208, 160);
                        atmoLook.Haze = rgb(206, 206, 164); atmoLook.Glow = rgb(214, 216, 176); atmoLook.Cloud = rgb(232, 234, 204); break;
                    default: // white-grey (EB-X e1-0 13)
                        atmoLook.Surf0 = rgb(104, 104, 108); atmoLook.Surf1 = rgb(226, 228, 230);
                        atmoLook.Haze = rgb(214, 218, 224); atmoLook.Glow = rgb(200, 212, 228); atmoLook.Cloud = rgb(242, 244, 246); break;
                }
                atmoLook.CycloneAmt = 0.0; atmoLook.CloudAmt = 0.45; atmoLook.CapAmt = 0;
                atmoLook.HazeAmt = 0.50; atmoLook.SurfContrast = 0.9; atmoLook.FleckAmt = 0.6;
                atmoLook.HotAmt = detail.SurfaceTemperature < 5000 ? 0.5 : 0.0;
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.20, 0.20, 0.96);
            }
            else if (!icy && !rockyIce && denseVariant == 3)
            {
                atmoLook.Haze = rgb(118, 128, 96); atmoLook.Glow = rgb(96, 168, 176);
                atmoLook.Cloud = rgb(200, 214, 214); atmoLook.CycloneAmt = 0.05; atmoLook.CloudAmt = 0.10;
                atmoLook.HazeAmt = 0.55;
                atmoLook.Cap = rgb(214, 228, 232); atmoLook.CapAmt = 0.45;
            }
            else             if (!icy && !rockyIce && denseVariant == 1)
            {
                // Real example: Eafots JJ-B c13-2 A 1 (CO2, 4.45 MPa, 808 K) - an orange-red surface seen through a pale blue-grey haze
                // veil that lets the surface show in patches, with a distinct pale rim all the way round and an even, frontal light.
                atmoLook.Haze = rgb(156, 172, 194); atmoLook.Glow = rgb(178, 202, 226);
                atmoLook.Cloud = rgb(160, 178, 202); atmoLook.CycloneAmt = 0.0; atmoLook.CloudAmt = 0.85; atmoLook.CapAmt = 0;   // the blue-grey comes in streaky patches over the orange
                // The veil thickness varies by body: patchy (Eafots JJ-B c13-2 A 1) to almost total (Qiedea JC-U d3-1 B 2, 9.5 MPa, a pale pink-grey cloud layer).
                atmoLook.HazeAmt = 0.28 + 0.38 * (((hash >> 7) % 100) / 100.0); atmoLook.SurfContrast = 1.1;
                if (salmonVeil) atmoLook.HazeAmt = 0.6 + 0.35 * (((hash >> 7) % 100) / 100.0);
                if (ochreFlat) { atmoLook.HazeAmt = 0.22; atmoLook.CloudAmt = 0.35; atmoLook.Cloud = rgb(226, 214, 190); atmoLook.SurfContrast = 1.1; atmoLook.CycloneAmt = 0.0; }
                if (sulphurFlat) { atmoLook.Cloud = rgb(240, 230, 180); atmoLook.HazeAmt = 0.16; atmoLook.CloudAmt = 0.18; atmoLook.SurfContrast = 0.7; }
                if (orangeFlat) { atmoLook.HazeAmt = 0.10; atmoLook.CloudAmt = 0.18; atmoLook.SurfContrast = 0.9; }   // smooth saturated orange-red, hardly any veil   // the thicker veil of the salmon-pink hot CO2 worlds
                if (waterOrange) { atmoLook.HazeAmt = 0.28 + 0.12 * (((hash >> 7) % 100) / 100.0); atmoLook.CycloneAmt = 0.6; }   // water version: stronger colour, round white cyclones
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.20, 0.20, 0.96);
            }
            else if (!icy && !rockyIce && denseVariant == 2)
            {
                atmoLook.Haze = rgb(40, 44, 52); atmoLook.Glow = rgb(70, 88, 110);
                atmoLook.Cloud = rgb(150, 158, 190); atmoLook.CycloneAmt = 0.0; atmoLook.CloudAmt = 0.15; atmoLook.CapAmt = 0;
                atmoLook.HazeAmt = 0.8;
            }
            // 2026-12-19: hot thick atmospheres (600-2000 K, 1 MPa and up) are an opaque, smooth cloud deck in game, not patched ground seen through a veil: Eafots TC-M d7-32 A 1-A 4 and
            // GE-A c14-2 5-7 (693 to 1352 K, 1.8 MPa to 1 GPa) were all marked wrong, "cloud cover missing". The deck colour is not set by anything in the scan (one system gave pale
            // blue-grey, dusty rose, dark red-brown, brick red, mustard and two near-blacks), so the name picks it from those. Bodies marked right or close under the old rules keep them.
            if (iconCode == "HMC" && !detail.Landable && !rocky && !icy && !rockyIce && denseVariant != 4 && denseVariant != 9
                && detail.SurfaceTemperature >= 600 && detail.SurfaceTemperature < 2000 && detail.SurfacePressure >= 1.0e6
                && (detail.AtmosphereType ?? "").IndexOf("Silicate", StringComparison.OrdinalIgnoreCase) < 0 && !HotDeckKeep.Contains(detail.BodyName ?? ""))
            {
                // Under 1000 K mostly the pale blue-grey veil colours (and rose-grey); from 1000 K up the oranges, ochres and the dark ones (from the scans seen so far; a weak trend, not a rule).
                Color[] pal = { rgb(150, 170, 190), rgb(170, 104, 98), rgb(92, 46, 38), rgb(158, 66, 38), rgb(188, 158, 74), rgb(216, 198, 146), rgb(52, 36, 30), rgb(30, 25, 27), rgb(142, 114, 78), rgb(184, 192, 218) };
                // 0 pale blue-grey (TC-M A 2), 1 dusty rose-grey (A 3), 2 dark red-brown (A 1), 3 brick red (A 4), 4 mustard (GE-A 5), 5 pale cream-ochre, 6 near-black brown (GE-A 7), 7 charcoal, 8 khaki-tan
                int[] palLow = { 0, 0, 0, 9, 9, 1, 2, 8, 4, 6 }, palHigh = { 3, 3, 2, 4, 9, 5, 6, 7, 8, 9 };   // 9: pastel lilac-blue with faint rose smudges (Eafots OW-N d6-29 2, 763 K, 6.5 MPa)
                int di = (detail.SurfaceTemperature < 1000 ? palLow : palHigh)[(hash >> 4) % 10];
                // 2026-12-19: judged hot decks under 1000 K at 4 MPa or more were all pale blue (A 2, TC-M A 3, MX-U A 2, JM-W 2, SA-U 1); 5 bodies, so keep an eye on it
                if (detail.SurfaceTemperature < 1000 && detail.SurfacePressure >= 4.0e6) di = 9;
                Color deck = pal[di];
                bool dark = di == 6 || di == 7;
                Color Mul(Color c, double k) => Color.FromRgb((byte)Math.Clamp(c.R * k, 0, 255), (byte)Math.Clamp(c.G * k, 0, 255), (byte)Math.Clamp(c.B * k, 0, 255));
                Color Lift(Color c, double t) => Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
                atmoLook.Surf0 = Mul(deck, 0.80); atmoLook.Surf1 = Mul(deck, 1.14); atmoLook.SurfContrast = 0.7;
                atmoLook.Haze = deck; atmoLook.HazeAmt = 0.88;
                atmoLook.Cloud = Lift(deck, dark ? 0.10 : 0.16); atmoLook.CloudAmt = 0.45;
                atmoLook.Glow = Lift(deck, 0.45);
                atmoLook.CycloneAmt = 0; atmoLook.CapAmt = 0; atmoLook.FleckAmt = 0; atmoLook.CrackAmt = 0;
                atmoLook.HotAmt = dark && detail.SurfaceTemperature >= 1300 ? 0.25 : 0;   // a few red sparks on the very hot dark ones (GE-A 6)
                // 2026-12-19: the lighter decks of the 1-3 MPa band carry big soft dark blue-grey smudges with crumbly specks inside them (Eafots OW-N d6-29 1: cream, 790 K, 2.2 MPa).
                if ((di == 5 || di == 4 || di == 8) && detail.SurfacePressure < 3.0e6) { atmoLook.SmudgeAmt = 0.9; atmoLook.Smudge = rgb(92, 90, 102); }
                if (di == 9)   // the pastel deck: faint rose showing through, a pale blue limb
                {
                    atmoLook.HazeAmt = 0.72; atmoLook.Surf0 = rgb(206, 162, 170); atmoLook.Surf1 = rgb(180, 192, 220); atmoLook.SurfContrast = 0.7;
                    atmoLook.Smudge = rgb(160, 172, 204); atmoLook.SmudgeAmt = 0.3; atmoLook.Glow = rgb(176, 196, 226); atmoLook.RimAmt = 1.4; atmoLook.Cloud = rgb(208, 216, 234);
                }
            }
            // 2026-12-19: cold bodies under a thick atmosphere (under 400 K, 1 MPa and up) are a pastel cloud deck in game: lavender-grey with grey-blue blotches that have jagged crumbly edges
            // and a tan limb (Eafots OW-N d6-29 5), pale blue with faint rose smudges (d6-29 2), smooth lilac-blue (d6-29 6), or the dark brown-grey deck (Eafots KI-A b28-1 1). Nothing in the
            // scan picks which, so the name does. Methane-rich bodies keep their own looks (d6-29 7 was olive with dark lakes); bodies marked right keep theirs.
            if (iconCode == "HMC" && !detail.Landable && !rocky && !icy && !rockyIce && detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 400 && detail.SurfacePressure >= 4.0e5
                && denseVariant != 4 && (detail.AtmosphereType ?? "").IndexOf("Methane", StringComparison.OrdinalIgnoreCase) < 0 && !PastelKeep.Contains(detail.BodyName ?? ""))
            {
                switch ((hash >> 5) % 4)
                {
                    case 0:   // lavender-grey, cream patches, jagged grey-blue blotches, tan limb
                        atmoLook.Haze = rgb(176, 184, 206); atmoLook.HazeAmt = 0.72; atmoLook.Surf0 = rgb(198, 184, 160); atmoLook.Surf1 = rgb(178, 186, 208); atmoLook.SurfContrast = 0.6;
                        atmoLook.Smudge = rgb(132, 148, 184); atmoLook.SmudgeAmt = 0.95; atmoLook.SmudgeJag = 0.9; atmoLook.Glow = rgb(196, 176, 124); atmoLook.RimAmt = 1.5;
                        atmoLook.Cloud = rgb(206, 212, 226); atmoLook.CloudAmt = 0.35; break;
                    case 1:   // pale blue with faint rose smudges
                        atmoLook.Haze = rgb(178, 190, 218); atmoLook.HazeAmt = 0.72; atmoLook.Surf0 = rgb(206, 160, 168); atmoLook.Surf1 = rgb(180, 192, 220); atmoLook.SurfContrast = 0.7;
                        atmoLook.Smudge = rgb(160, 172, 204); atmoLook.SmudgeAmt = 0.3; atmoLook.SmudgeJag = 0; atmoLook.Glow = rgb(176, 196, 226); atmoLook.RimAmt = 1.4;
                        atmoLook.Cloud = rgb(208, 216, 234); atmoLook.CloudAmt = 0.45; break;
                    case 2:   // smooth lilac-blue, faint fine lines
                        atmoLook.Haze = rgb(184, 192, 216); atmoLook.HazeAmt = 0.80; atmoLook.Surf0 = rgb(190, 184, 222); atmoLook.Surf1 = rgb(184, 192, 216); atmoLook.SurfContrast = 0.4;
                        atmoLook.Smudge = rgb(164, 178, 206); atmoLook.SmudgeAmt = 0.4; atmoLook.SmudgeJag = 0; atmoLook.Glow = rgb(196, 188, 230); atmoLook.RimAmt = 1.4;
                        atmoLook.Cloud = rgb(210, 216, 232); atmoLook.CloudAmt = 0.35; atmoLook.CrackAmt = 0.3; break;
                    default:  // the dark brown-grey deck with a blue-grey limb
                        atmoLook.Haze = rgb(88, 80, 80); atmoLook.HazeAmt = 0.86; atmoLook.Surf0 = rgb(70, 62, 62); atmoLook.Surf1 = rgb(100, 90, 88); atmoLook.SurfContrast = 0.5;
                        atmoLook.Smudge = rgb(56, 50, 52); atmoLook.SmudgeAmt = 0.9; atmoLook.SmudgeJag = 0.2; atmoLook.Glow = rgb(112, 140, 156); atmoLook.RimAmt = 1.7;
                        atmoLook.Cloud = rgb(112, 102, 100); atmoLook.CloudAmt = 0.3; break;
                }
                atmoLook.CycloneAmt = 0; atmoLook.CapAmt = 0; atmoLook.FleckAmt = 0; atmoLook.HotAmt = 0; atmoLook.RaggedAmt = 0;
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.20, 0.20, 0.96);
            }
            if (rocky && haze <= 0.80 && denseVariant != 4 && denseVariant != 8)
            {
                // Rocky bodies with a thin-to-moderate atmosphere (real: PW-N d6-2 8 a, RR-N d6-47 A 2 b/c/d, 28-84 kPa): tan or grey-tan ground
                // under puffy white cloud and cyclones; dense ones fall through to the pale blue-grey shell below.
                atmoLook.Haze = rgb(160, 176, 192); atmoLook.Glow = rgb(130, 170, 205); atmoLook.Cloud = rgb(236, 242, 248);
                atmoLook.HazeAmt = Math.Min(haze, 0.3);
                atmoLook.CycloneAmt = 0.7; atmoLook.CloudAmt = 0.8; atmoLook.CrackAmt = 0.0;
                atmoLook.Cap = rgb(232, 232, 230); atmoLook.CapAmt = ((hash >> 5) % 10) < 5 ? 0.25 + 0.2 * (((hash >> 9) % 100) / 100.0) : 0.0;
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.40, 0.38, 0.84);
                if (rockyMars) { atmoLook.CapAmt = 0.42; atmoLook.CloudAmt = 0.35; atmoLook.CycloneAmt = 0.5; atmoLook.Haze = rgb(150, 170, 196); atmoLook.HazeAmt = 0.18; }   // a big white cap, sparse white streak cloud
            }
            else if (water)
            {
                // Water worlds (real: PW-N d6-2 4/5/7, 64-77 kPa nitrogen, 223-290 K): a dark ocean under scattered puffy cloud,
                // white cyclones with dark eyes and ice caps that grow with cold (the 223 K one has large caps at both poles).
                atmoLook.Haze = rgb(70, 100, 126); atmoLook.Glow = rgb(120, 170, 205);
                atmoLook.Cloud = rgb(226, 234, 242);
                atmoLook.HazeAmt = Math.Min(haze, 0.25);
                atmoLook.CycloneAmt = 0.85; atmoLook.CloudAmt = 0.85; atmoLook.CrackAmt = 0.0;   // cloud 0.70 -> 0.85: Qiedea UU-H b16-3 2 had big puffy white cloud masses
                // Caps grow steeply with cold: the 223 K world had large caps at both poles, the 251 K one (Qiedea JC-U d3-1 B 4) showed none from the front.
                double wcold = detail.SurfaceTemperature > 0 ? 0.55 * Math.Clamp((265.0 - detail.SurfaceTemperature) / 45.0, 0.0, 1.3) : 0.2;
                atmoLook.Cap = rgb(226, 232, 236); atmoLook.CapAmt = Math.Clamp(wcold, 0.30, 0.72);   // floor 0.30: UU-H b16-3 2 (274 K) had pale cloud caps at both poles
                atmoLook.CloudScale = 2.2;   // big soft cloud masses, as in the game (Qiedea UU-H b16-3 2), not small streaks
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.40, 0.38, 0.84);
            }
            else if (elw)
            {
                // Earth-like worlds (references: web screenshots + 9 scanned bodies, 56-415 kPa, 269-309 K): a blue ocean with
                // olive-green land, tan-orange coasts, scattered white cloud and hurricane-style cyclones, a broad sun glint on
                // the water and ice caps that grow with cold. Land colour and coverage come from the name hash; the colder
                // ones go grey-green with bigger caps (real: Drojia EM-C c29-4 6, 266 K).
                atmoLook.Haze = rgb(96, 136, 176); atmoLook.Glow = rgb(104, 176, 232);
                atmoLook.Cloud = rgb(232, 238, 246);
                atmoLook.HazeAmt = Math.Clamp(haze, 0.24, 0.34);   // Earth-likes always carry a visible atmosphere (real shot: strong blue limb, soft haze over the land)
                atmoLook.CycloneAmt = 0.90; atmoLook.CloudAmt = 0.62; atmoLook.CrackAmt = 0.0;
                int lv = (hash >> 6) % 4;
                bool chilly = detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 278;
                if (lv == 1)      { atmoLook.Land0 = rgb(48, 80, 42);  atmoLook.Land1 = rgb(126, 108, 64); }    // greener
                else if (lv == 2) { atmoLook.Land0 = rgb(78, 86, 50);  atmoLook.Land1 = rgb(138, 104, 62); }    // drier, browner
                else              { atmoLook.Land0 = rgb(56, 76, 40);  atmoLook.Land1 = rgb(140, 104, 58); }    // olive with tan
                if (chilly)       { atmoLook.Land0 = rgb(76, 84, 66);  atmoLook.Land1 = rgb(128, 118, 96); }
                atmoLook.LandAmt = 0.14 + 0.16 * (((hash >> 9) % 100) / 100.0);
                double ecold = detail.SurfaceTemperature > 0 ? (300.0 - detail.SurfaceTemperature) / 90.0 : 0.2;
                atmoLook.Cap = rgb(232, 236, 240); atmoLook.CapAmt = Math.Clamp(0.08 + ecold * 0.8, 0.08, 0.7);
                atmoLook.SurfContrast = 0.25;
                atmoLook.GlintAmt = 0.3;   // the ocean is only faintly glossy in game
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.40, 0.38, 0.84);
            }
            else if (amw)
            {
                // Ammonia worlds (references: 5 web screenshots; scans show 3-4 MPa nitrogen/argon, ~180 K): dark maroon-brown
                // basins with grey-olive and tan rough-textured patches over about half the surface, a glossy sheen on the dark
                // areas, a few white storms and an amber-to-olive atmosphere rim. They range from dark and sooty to bright
                // orange-tan, and from clear to a thick yellow-brown haze; a name hash picks the variant.
                int av = (hash >> 5) % 4;
                atmoLook.Cloud = rgb(222, 222, 226);
                atmoLook.CycloneAmt = 0.55; atmoLook.CloudAmt = 0.30; atmoLook.CrackAmt = 0.0; atmoLook.CapAmt = 0.0;
                atmoLook.GlintAmt = 0.75;
                atmoLook.LandAmt = 0.18 + 0.14 * (((hash >> 9) % 100) / 100.0);
                if (av == 0)      // standard: grey-olive on maroon
                {
                    atmoLook.Land0 = rgb(78, 74, 60);  atmoLook.Land1 = rgb(150, 120, 84);
                    atmoLook.Haze = rgb(150, 124, 86); atmoLook.Glow = rgb(190, 150, 90); atmoLook.HazeAmt = 0.18;
                }
                else if (av == 1) // bright orange-tan
                {
                    atmoLook.Land0 = rgb(128, 102, 80); atmoLook.Land1 = rgb(186, 142, 96);
                    atmoLook.Haze = rgb(190, 140, 84); atmoLook.Glow = rgb(214, 160, 90); atmoLook.HazeAmt = 0.22;
                }
                else if (av == 2) // thick yellow-brown haze (real: very hazy, soft-edged patches)
                {
                    atmoLook.Land0 = rgb(112, 98, 72); atmoLook.Land1 = rgb(160, 130, 90);
                    atmoLook.Haze = rgb(166, 138, 82); atmoLook.Glow = rgb(206, 180, 110); atmoLook.HazeAmt = 0.55;
                    atmoLook.CycloneAmt = 0.15;
                }
                else              // dark and sooty
                {
                    atmoLook.Land0 = rgb(54, 46, 40);  atmoLook.Land1 = rgb(120, 92, 68);
                    atmoLook.Haze = rgb(110, 86, 62);  atmoLook.Glow = rgb(170, 120, 70); atmoLook.HazeAmt = 0.14;
                }
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.40, 0.38, 0.84);
            }
            else if (rockyIce)
            {
                bool methaneAtm = (detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase);
                Color BlendC(Color a, Color b, double t) => Color.FromRgb(
                    (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
                atmoLook.Haze = BlendC(methaneAtm ? rgb(214, 206, 188) : rgb(196, 214, 208), rgb(176, 196, 204), haze);
                atmoLook.Glow = rgb(140, 170, 195);
                // Storm / geyser ovals: tan on methane worlds, blue-grey otherwise (real DG-F b25-0 A 1 and
                // A 2); they fade out as the atmosphere thickens into the smooth shell of the very dense worlds.
                atmoLook.Cloud = BlendC(methaneAtm ? rgb(206, 176, 134) : rgb(168, 184, 212), rgb(238, 244, 250), haze);
                atmoLook.CycloneAmt = 0.95 * (1.0 - haze);
                atmoLook.CloudAmt = 0.05;
                atmoLook.FleckAmt = 0.9 * (1.0 - haze);
                // Thin atmospheres barely tint the surface; only the very dense ones go fully into the haze.
                double hz = haze * 0.45;
                double smoothT = Math.Clamp((haze - 0.7) / 0.3, 0, 1);
                smoothT = smoothT * smoothT * (3 - 2 * smoothT);
                atmoLook.HazeAmt = hz + (0.88 - hz) * smoothT;
                atmoLook.CrackAmt = 0.55 + 0.25 * (1.0 - haze);
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.28, 0.28, 0.92);   // real rocky-ice shots are nearly full-lit
                // Faint pinkish polar tint on some of the dense worlds.
                atmoLook.Cap = rgb(214, 192, 190);
                atmoLook.CapAmt = (((hash >> 5) % 10) < 6 ? 0.30 + 0.15 * (((hash >> 9) % 100) / 100.0) : 0.0) * haze;
            }
            else if (icy)
            {
                atmoLook.CrackAmt = 0.45;
                atmoLook.LightDir = new System.Windows.Media.Media3D.Vector3D(-0.30, 0.30, 0.90);
                // Real icy atmospheres show a cracked ice shell through a cool haze, with few storms.
                // Pressure still decides how hidden the shell is; the haze/glow are cooler than HMC's.
                atmoLook.Haze = ((detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase)) ? rgb(176, 208, 202)
                              : ((detail.AtmosphereType ?? "").Contains("Argon", StringComparison.OrdinalIgnoreCase)) ? rgb(214, 210, 192) : rgb(146, 166, 176);
                atmoLook.Glow = rgb(112, 160, 172);
                atmoLook.CycloneAmt = 0.12 * (1.0 - haze);
                atmoLook.CloudAmt = 0.30 * (1.0 - 0.6 * haze);
                atmoLook.CapAmt = 0.0;
                atmoLook.HazeAmt = Math.Clamp(haze * 0.80 + 0.12, 0, 1);
                if (icyWhite) { atmoLook.Haze = rgb(196, 212, 216); atmoLook.HazeAmt = Math.Min(atmoLook.HazeAmt, 0.18); atmoLook.CycloneAmt = 0.4; atmoLook.CloudAmt = 0.3; atmoLook.Cloud = rgb(226, 232, 236); atmoLook.CrackAmt = 0.7; atmoLook.FleckAmt = 0.5; }
                // 2026-12-05: the white shell under neon, nitrogen and thin argon (Eafots TO-Q b32-2 1 and 6, 17-23 kPa; TO-Q b32-0 A 7, 129 kPa; RT-Q b32-3 3 and 4, 362-525 kPa)
                // was smooth white-blue with round blue-grey storm rings, clusters of dark blue-grey streaks and long thin cracks; the app drew a cloudy mottle. Less mottle and cloud,
                // blue-grey storms, more cracks and streaks. Bodies marked right before keep the old shell.
                if (icyWhite && !IcyAtmoWhiteOld.Contains(detail.BodyName ?? ""))
                {
                    atmoLook.SurfContrast = 0.35; atmoLook.Surf0 = rgb(206, 208, 198); atmoLook.Surf1 = rgb(232, 234, 224); atmoLook.Haze = rgb(212, 214, 204); atmoLook.Glow = rgb(190, 160, 154);   // 2026-12-19: warm ivory, grey storms (KI-A b28-1 3, IN-A b28-1 B 3)
                    atmoLook.Cloud = rgb(132, 134, 134); atmoLook.CloudAmt = 0.12; atmoLook.CycloneAmt = 0.65; atmoLook.CrackAmt = 0.8; atmoLook.FleckAmt = 0.75;
                }
                if ((detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase) && !icyKeep) atmoLook.CrackAmt = 0.75;   // long dark crevasses through the haze (SA-U d4-21 5)
                // 2026-12-28: under methane the shell is pale blue-grey with a teal limb and big blue-grey storms, not warm ivory (Scheau Phoe IR-Q b11-1 4 c, d, e and 5 b).
                if (icyWhite && (detail.AtmosphereType ?? "").Contains("Methane", StringComparison.OrdinalIgnoreCase) && !IcyAtmoWhiteOld.Contains(detail.BodyName ?? "")
                    && !ConfirmedLooks.RightBefore(detail.BodyName, IceAirRuleFrom))
                {
                    atmoLook.Surf0 = rgb(178, 196, 206); atmoLook.Surf1 = rgb(208, 222, 230); atmoLook.Haze = rgb(176, 196, 208); atmoLook.Glow = rgb(120, 172, 180);
                    atmoLook.Cloud = rgb(106, 124, 152); atmoLook.CycloneAmt = 0.9; atmoLook.FleckAmt = 0.4;
                }
            }
            // 2026-12-19: non-landable high-metal worlds under a thin or medium atmosphere (20-620 kPa) are a flat base colour with soft blotches, ragged white cloud fragments gathered in
            // regions, compact cyclones with a small dark eye and a bright blue limb in game; the app drew dark ground with orange patches and white polar caps (Eafots OW-N d6-29 3,
            // HN-A b28-0 A 9, OW-N d6-7 C 1, IN-A b28-1 B 1: "a render type we don't have"). The base colour is still the existing pick; only the surface style changes.
            // Cloud cover stays low (the user's tuning: nothing like heavier cover is seen in game).
            if (iconCode == "HMC" && !detail.Landable && !rocky && !icy && !rockyIce && !water && !elw && !amw && haze <= 0.80 && detail.SurfacePressure >= 20000 && !(detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 400 && detail.SurfacePressure >= 4.0e5 && (detail.AtmosphereType ?? "").IndexOf("Methane", StringComparison.OrdinalIgnoreCase) < 0 && !PastelKeep.Contains(detail.BodyName ?? ""))
                && detail.SurfaceTemperature < 1130 && denseVariant != 4 && denseVariant != 8 && !marsCap && !StormKeep.Contains(detail.BodyName ?? ""))
            {
                atmoLook.RaggedAmt = 1.0;
                atmoLook.CloudAmt = 0.36 + 0.18 * (((hash >> 8) % 100) / 100.0);
                atmoLook.CycloneAmt = 0.55 + 0.35 * (((hash >> 10) % 100) / 100.0);
                atmoLook.CapAmt = 0.0;
                atmoLook.HazeAmt = Math.Min(atmoLook.HazeAmt, 0.03);
                atmoLook.SurfContrast = Math.Min(atmoLook.SurfContrast, 0.5);
                atmoLook.FleckAmt = Math.Max(atmoLook.FleckAmt, 0.12);
                atmoLook.RimAmt = 2.0;
                // 2026-12-19: the ground colour follows the temperature (five seen bodies, in game, cold to hot: KI-A b28-1 2 106 K mustard tan, OW-N d6-7 C 1 136 K olive-brown, OW-N d6-29 3
                // 266 K orange-red, IN-A b28-1 B 1 460 K dark brown-slate, HN-A b28-0 A 9 612 K near-black navy). A hypothesis from five points: Qiedea JC-U d3-1 A 7 (236 K) was dark navy.
                if (detail.SurfaceTemperature > 0 && !StormRampKeep.Contains(detail.BodyName ?? ""))
                {
                    double[] rt = { 106, 136, 266, 460, 612 };
                    int[][] rl = { new[] { 206, 160, 92 }, new[] { 126, 102, 56 }, new[] { 198, 88, 48 }, new[] { 74, 60, 58 }, new[] { 22, 26, 38 } };
                    int[][] rd = { new[] { 120, 76, 42 }, new[] { 84, 66, 34 }, new[] { 132, 60, 40 }, new[] { 48, 40, 40 }, new[] { 14, 16, 24 } };
                    double tt = Math.Max(rt[0], Math.Min(rt[4], detail.SurfaceTemperature));
                    int ri = 0; while (ri < 3 && tt > rt[ri + 1]) ri++;
                    double rf = (tt - rt[ri]) / (rt[ri + 1] - rt[ri]);
                    Color RampCol(int[][] a) => rgb((int)(a[ri][0] + (a[ri + 1][0] - a[ri][0]) * rf), (int)(a[ri][1] + (a[ri + 1][1] - a[ri][1]) * rf), (int)(a[ri][2] + (a[ri + 1][2] - a[ri][2]) * rf));
                    atmoLook.Surf0 = RampCol(rl); atmoLook.Surf1 = RampCol(rd);
                    atmoLook.Haze = RampCol(rl); atmoLook.SurfContrast = 0.85;
                }
            }
            ApplySeenAtmoLook(atmoLook, detail.BodyName);
            atmoLook.GroundShapes = iconCode is "HMC" or "RBD";
            return atmoLook;
        }

        // Thick-atmosphere bodies seen in person whose look no rule reproduces (2026-11-29 verdict batch). Scheau Phoe RT-O d7-0 AB 1-4 are four hot thick CO2 worlds of one system
        // (829-1236 K, 16-34 MPa) with four different looks, so nothing in the scan picks them; each is set from its own shot.
        private static void ApplySeenAtmoLook(AtmoWorldLook a, string? name)
        {
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
            void Calm() { a.CycloneAmt = 0; a.CapAmt = 0; a.HotAmt = 0; a.CrackAmt = 0; }
            switch (name)
            {
                case "Hypoae Ain GX-L d7-27 7":   // very dark navy-black with white cloud and cyclones (HMC, 149 K, 248 kPa nitrogen)
                    Calm(); a.Surf0 = rgb(14, 20, 30); a.Surf1 = rgb(40, 52, 68); a.SurfContrast = 1.2;
                    a.Haze = rgb(60, 90, 110); a.HazeAmt = 0.15; a.Cloud = rgb(226, 232, 238); a.CloudAmt = 0.65; a.CycloneAmt = 0.8; a.Glow = rgb(110, 150, 180); a.FleckAmt = 0; break;
                case "Hypoae Ain GX-L d7-27 6":   // rust-red with white cyclones and a white cap at the bottom (HMC, 232 K, 156 kPa CO2)
                    Calm(); a.Surf0 = rgb(150, 58, 34); a.Surf1 = rgb(206, 96, 58); a.SurfContrast = 0.5;
                    a.Haze = rgb(190, 110, 90); a.HazeAmt = 0.1; a.Cloud = rgb(232, 236, 240); a.CloudAmt = 0.45; a.CycloneAmt = 0.8; a.Cap = rgb(232, 234, 236); a.CapAmt = 0.25; a.Glow = rgb(150, 180, 200); a.FleckAmt = 0; break;
                case "Hypoae Ain GX-L d7-27 3":   // brown (not orange) with white cyclones (HMC, 480 K, 127 kPa SO2)
                    Calm(); a.Surf0 = rgb(70, 54, 40); a.Surf1 = rgb(128, 100, 72); a.SurfContrast = 0.5;
                    a.Haze = rgb(150, 130, 110); a.HazeAmt = 0.2; a.Cloud = rgb(226, 232, 240); a.CloudAmt = 0.6; a.CycloneAmt = 0.8; a.Glow = rgb(150, 170, 200); a.FleckAmt = 0; break;
                case "Hypoae Ain GX-L d7-27 1":   // smooth pale blue-teal veil, a few faint orange dots (HMC, 874 K, 2.4 MPa CO2)
                    Calm(); a.Surf0 = rgb(120, 150, 160); a.Surf1 = rgb(160, 190, 198); a.SurfContrast = 0.3;
                    a.Haze = rgb(170, 200, 208); a.HazeAmt = 0.85; a.Cloud = rgb(180, 208, 214); a.CloudAmt = 0.3; a.Glow = rgb(150, 200, 220); a.FleckAmt = 0; break;
                case "Hypoae Ain GX-L d7-27 2":   // pale cream-yellow with a few dark brown spots (HMC, 1013 K, 33 MPa CO2)
                    Calm(); a.Surf0 = rgb(170, 150, 100); a.Surf1 = rgb(232, 220, 176); a.SurfContrast = 0.6;
                    a.Haze = rgb(226, 214, 170); a.HazeAmt = 0.45; a.Cloud = rgb(236, 228, 196); a.CloudAmt = 0.35; a.Glow = rgb(210, 200, 160); a.FleckAmt = 0.5; break;
                case "Hypoae Ain GX-L d7-27 4":   // pale grey-tan, smooth, faint dark spots (HMC, 727 K, 7.5 MPa CO2)
                    Calm(); a.Surf0 = rgb(150, 130, 112); a.Surf1 = rgb(206, 188, 170); a.SurfContrast = 0.4;
                    a.Haze = rgb(200, 196, 190); a.HazeAmt = 0.4; a.Cloud = rgb(214, 208, 200); a.CloudAmt = 0.2; a.Glow = rgb(170, 196, 216); a.FleckAmt = 0.35; break;
                case "Soul Sector NS-U c2-6 3":   // pale lavender-grey haze over rose blotches, the ground in view (HMC, 683 K, 632 kPa SO2; app: peach with white wisps, air hid the surface)
                    Calm(); a.Surf0 = rgb(120, 100, 112); a.Surf1 = rgb(176, 140, 146); a.SurfContrast = 0.9;
                    a.Haze = rgb(176, 168, 188); a.HazeAmt = 0.3; a.Cloud = rgb(196, 190, 208); a.CloudAmt = 0.25; a.Glow = rgb(176, 176, 214); a.FleckAmt = 0; break;
                case "Soul Sector NS-U c2-6 6 a":   // smooth pale blue-grey shell, fine cracks and a little relief (icy, 426 K, 8 MPa CO2; app: too blotchy)
                    Calm(); a.Surf0 = rgb(196, 208, 218); a.Surf1 = rgb(230, 236, 242); a.SurfContrast = 0.25;
                    a.Haze = rgb(212, 224, 234); a.HazeAmt = 0.2; a.Cloud = rgb(220, 230, 238); a.CloudAmt = 0.08; a.CrackAmt = 0.4; a.Glow = rgb(190, 214, 232); a.FleckAmt = 0; break;
                case "Hypoae Ain OF-W c15-7 1 d a":   // pale white-blue smooth shell, fine cracks (icy, 413 K, 8 MPa CO2)
                    Calm(); a.Surf0 = rgb(204, 218, 226); a.Surf1 = rgb(240, 246, 248); a.SurfContrast = 0.3;
                    a.Haze = rgb(222, 234, 240); a.HazeAmt = 0.2; a.Cloud = rgb(226, 236, 240); a.CloudAmt = 0.15; a.CrackAmt = 0.3; a.Glow = rgb(190, 220, 236); a.FleckAmt = 0; break;
                case "Eafots TO-Q b32-0 A 8":   // white shell, blue-grey cloud streaks, thin dark cracks (icy, 320 K, 220 MPa methane)
                    Calm(); a.Surf0 = rgb(200, 206, 214); a.Surf1 = rgb(240, 242, 244); a.SurfContrast = 0.4;
                    a.Haze = rgb(220, 228, 236); a.HazeAmt = 0.25; a.Cloud = rgb(160, 170, 196); a.CloudAmt = 0.3; a.Glow = rgb(170, 200, 220); a.FleckAmt = 0; a.CrackAmt = 0.5; break;
                case "Eafots TO-Q b32-0 A 4":   // dark navy, white swirl cloud and cyclones (HMC, 206 K, 291 kPa)
                    Calm(); a.Surf0 = rgb(20, 34, 56); a.Surf1 = rgb(40, 62, 90); a.SurfContrast = 0.5;
                    a.Haze = rgb(90, 130, 150); a.HazeAmt = 0.15; a.Cloud = rgb(230, 236, 240); a.CloudAmt = 0.7; a.CycloneAmt = 0.8; a.Glow = rgb(120, 180, 200); a.FleckAmt = 0; break;
                case "Eafots TO-Q b32-0 A 5":   // red-orange, white swirl cloud and cyclones (HMC, 125 K, 79 kPa)
                    Calm(); a.Surf0 = rgb(168, 64, 34); a.Surf1 = rgb(200, 86, 46); a.SurfContrast = 0.5;
                    a.Haze = rgb(200, 110, 80); a.HazeAmt = 0.1; a.Cloud = rgb(232, 236, 240); a.CloudAmt = 0.6; a.CycloneAmt = 0.8; a.Glow = rgb(150, 170, 200); a.FleckAmt = 0; break;
                case "Eafots TO-Q b32-0 A 6":   // dark slate grey-blue under a pale haze, white polar cap (HMC, 233 K, 905 kPa)
                    Calm(); a.Surf0 = rgb(58, 62, 70); a.Surf1 = rgb(90, 96, 106); a.SurfContrast = 0.5;
                    a.Haze = rgb(150, 166, 180); a.HazeAmt = 0.45; a.Cloud = rgb(190, 198, 206); a.CloudAmt = 0.35; a.Glow = rgb(170, 200, 220);
                    a.Cap = rgb(236, 238, 240); a.CapAmt = 0.3; a.FleckAmt = 0; break;
                case "Eafots RT-Q b32-3 1":     // dark maroon-brown, white swirl cloud and cyclones (HMC, 125 K, 86 kPa)
                    Calm(); a.Surf0 = rgb(50, 30, 30); a.Surf1 = rgb(80, 52, 48); a.SurfContrast = 0.5;
                    a.Haze = rgb(110, 80, 90); a.HazeAmt = 0.15; a.Cloud = rgb(220, 226, 236); a.CloudAmt = 0.55; a.CycloneAmt = 0.8; a.Glow = rgb(170, 150, 180); a.FleckAmt = 0; break;
                case "Eafots QD-S b31-2 3":   // bright white crust in plain view, thin dark red-brown cracks, hardly any haze (1368 K, 135 MPa)
                    Calm(); a.Surf0 = rgb(222, 222, 224); a.Surf1 = rgb(242, 242, 242); a.SurfContrast = 0.4;
                    a.Haze = rgb(226, 228, 232); a.HazeAmt = 0.1; a.Cloud = rgb(236, 236, 238); a.CloudAmt = 0.1; a.Glow = rgb(200, 206, 220); a.FleckAmt = 0; a.CrackAmt = 0.5; break;
                case "Eafots QD-S b31-2 7":   // pale grey-lavender cloud with faint soft swirls (190 K, 72 MPa)
                    Calm(); a.Surf0 = rgb(170, 174, 190); a.Surf1 = rgb(200, 204, 218); a.SurfContrast = 0.5;
                    a.Haze = rgb(196, 200, 216); a.HazeAmt = 0.6; a.Cloud = rgb(214, 218, 230); a.CloudAmt = 0.5; a.Glow = rgb(200, 196, 224); a.FleckAmt = 0; break;
                case "Scheau Phoe RT-O d7-0 AB 1":   // dark murky charcoal-brown under a faint blue-grey haze (1236 K, 31 MPa)
                    Calm(); a.Surf0 = rgb(40, 32, 24); a.Surf1 = rgb(80, 64, 46); a.SurfContrast = 0.8;
                    a.Haze = rgb(90, 100, 116); a.HazeAmt = 0.3; a.Cloud = rgb(110, 104, 96); a.CloudAmt = 0.2; a.Glow = rgb(90, 110, 140); a.FleckAmt = 0; break;
                case "Scheau Phoe RT-O d7-0 AB 2":   // salmon-rust ground in plain view with dark spots (961 K, 16 MPa, major rocky magma)
                    Calm(); a.Surf0 = rgb(130, 76, 58); a.Surf1 = rgb(196, 124, 94); a.SurfContrast = 0.8;
                    a.Haze = rgb(170, 180, 196); a.HazeAmt = 0.12; a.Cloud = rgb(190, 140, 118); a.CloudAmt = 0.1; a.Glow = rgb(180, 190, 210); a.FleckAmt = 0.8; break;
                case "Scheau Phoe RT-O d7-0 AB 3":   // smooth pale blue-grey cloud (928 K, 34 MPa)
                    Calm(); a.Surf0 = rgb(112, 120, 132); a.Surf1 = rgb(150, 164, 184); a.SurfContrast = 0.6;
                    a.Haze = rgb(150, 166, 188); a.HazeAmt = 0.75; a.Cloud = rgb(160, 176, 198); a.CloudAmt = 0.6; a.Glow = rgb(170, 196, 226); a.FleckAmt = 0; break;
                case "Scheau Phoe RT-O d7-0 AB 4":   // pale grey-white with soft yellow patches (829 K, 30 MPa)
                    Calm(); a.Surf0 = rgb(176, 166, 120); a.Surf1 = rgb(226, 218, 180); a.SurfContrast = 0.7;
                    a.Haze = rgb(196, 198, 200); a.HazeAmt = 0.55; a.Cloud = rgb(214, 214, 212); a.CloudAmt = 0.5; a.Glow = rgb(190, 204, 220); a.FleckAmt = 0; break;
                case "Scheau Phoe RT-O d7-0 AB 5":   // pale cream-tan with olive-brown patches, a thin blue rim, no caps (250 K, 7.9 bar nitrogen)
                    a.CapAmt = 0; a.Surf0 = rgb(120, 110, 74); a.Surf1 = rgb(214, 196, 150); a.Glow = rgb(140, 170, 210); break;
                case "Scheau Phoe RT-O d7-0 AB 7":   // dark rust-orange with faint darker streaks (1120 K, 4190 bar water)
                    Calm(); a.Surf0 = rgb(84, 46, 18); a.Surf1 = rgb(130, 72, 30); a.SurfContrast = 0.6;
                    a.Haze = rgb(110, 70, 40); a.HazeAmt = 0.2; a.Cloud = rgb(120, 76, 44); a.CloudAmt = 0.15; a.Glow = rgb(150, 100, 60); a.FleckAmt = 0; break;
                case "Qiedea CR-D c15-3 2":          // cream-yellow land, dark navy basins, a white cap on top (397 K, 3.6 MPa CO2): the navy-basin look of the dense cold worlds
                    Calm(); a.Surf0 = rgb(40, 46, 66); a.Surf1 = rgb(214, 190, 128); a.SurfContrast = 1.6;
                    a.Haze = rgb(204, 212, 228); a.HazeAmt = 0.15; a.Cloud = rgb(240, 244, 250); a.CloudAmt = 0.08; a.Glow = rgb(150, 190, 232);
                    a.Cap = rgb(244, 244, 248); a.CapAmt = 0.35; a.FleckAmt = 0; break;
            }
        }

        // Per-class look, tuned against real in-game screenshots of each Sudarsky class. Several
        // classes genuinely vary in game (Class I is dark olive OR cream; Class IV pale beige OR
        // maroon) so those pick a variant from the body name.
        public static GasGiantLook GetGasGiantLook(BodyScanDetail detail, string iconCode)
        {
            var look = PickGasGiantLook(detail, iconCode);
            // 2027-01-01: Class I giants not marked right before it take one of two styles drawn from game shots. The very cold blue ones (under 75 K) keep theirs.
            if (iconCode == "GG1" && (detail.SurfaceTemperature <= 0 || detail.SurfaceTemperature >= 75) && !ConfirmedLooks.RightBefore(detail.BodyName, "2027-01-02T08:00"))
                look.BandStyle = 1 + (int)((uint)Mix(StableHash(detail.BodyName + "#bands")) % 2);
            return look;
        }

        private static GasGiantLook PickGasGiantLook(BodyScanDetail detail, string iconCode)
        {
            int hash = StableHash(detail.BodyName);
            double seed = (hash % 5000) / 100.0 + 1.0;
            bool variantB = ((hash >> 8) & 1) == 1 || detail.BodyName == "Qiedea YM-Q d6-27 ABC 1" || detail.BodyName == "Soul Sector NS-U c2-6 5";   // NS-U c2-6 5 (Class IV, 946 K, 12-06) was dark red-brown with brown rings in game   // 2026-11-29: ABC 1 (Class IV, 842 K) was the maroon-brown banded look in game
            // 2026-12-03: Eafots QD-S b31-3 ABCD 1 (Class I, 82 K) was the dark olive-khaki banded look with white storm swirls in game, not the pale grey-beige.
            bool darkOliveSeen = detail.BodyName == "Eafots QD-S b31-3 ABCD 1";
            if (darkOliveSeen) variantB = false;
            double tiltJitter = (((hash >> 4) % 100) / 100.0 - 0.5) * 0.30;
            Color rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);

            var look = new GasGiantLook { Seed = seed, BandCount = 10, Turb = 1.0, StormAmt = 0.5, BigStorm = 0, Contrast = 1.0, Tilt = -0.35 + tiltJitter, Pitch = 0 };
            switch (iconCode)
            {
                case "GG1":
                    if (detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 60)
                    {   // very cold Class I: deep royal blue with pale wispy streak bands and the odd small white oval (real: Eafots QD-S b31-2 12 and 13, 36-41 K, 2026-12-03;
                        // the earlier lilac-purple, from Qiedea WA-G b17-1 1, was wrong in game too). Round a brown dwarf the lilac is still the base (see ApplyGasGiantRedDwarfLight).
                        look.C0 = rgb(0x16, 0x22, 0x6e); look.C1 = rgb(0x22, 0x34, 0x92); look.C2 = rgb(0x5a, 0x74, 0xc4);
                        look.C3 = rgb(0x9c, 0xb0, 0xe2); look.Band4 = rgb(0x10, 0x18, 0x58); look.Glow = rgb(0x50, 0x6a, 0xc0);
                        look.BandCount = 16; look.Turb = 0.5; look.StormAmt = 0.1; look.Contrast = 0.55;
                    }
                    else if (detail.SurfaceTemperature >= 60 && detail.SurfaceTemperature < 75 && !darkOliveSeen)
                    {   // dark navy with soft, low-contrast streaks and no storms (real: Eafots FX-B b27-1 1, 64 K, and Scheau Phoe IR-Q b11-1 5, 71 K; the pale wispy blue below 60 K stays as it was)
                        look.C0 = rgb(0x06, 0x08, 0x24); look.C1 = rgb(0x0e, 0x12, 0x4a); look.C2 = rgb(0x1c, 0x26, 0x76);
                        look.C3 = rgb(0x24, 0x30, 0x8c); look.Band4 = rgb(0x04, 0x05, 0x1a); look.Glow = rgb(0x1c, 0x26, 0x70);
                        look.BandCount = 13; look.Turb = 0.9; look.StormAmt = 0.0; look.Contrast = 0.5; look.Soft = 1.0;
                    }
                    else if (detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 140 && !darkOliveSeen && (detail.BodyName == "Hypoae Ain OF-W c15-7 4" || ((hash >> 14) % 5) == 0))
                    {   // cold sepia: soft tan bands with dark brown belts and a few small pale ovals (real: Eafots EC-C b27-0 A 9, 92 K, 2026-12-20; this slot was a lilac-navy look
                        // from Hypoae Ain OF-W c15-7 4 that drew wrong on that body and on A 9). Soft = the fine streak noise is sampled low so it stops aliasing into dots and stripes.
                        look.C0 = rgb(0x4a, 0x3e, 0x32); look.C1 = rgb(0x96, 0x8a, 0x70); look.C2 = rgb(0xcc, 0xbc, 0x96);
                        look.C3 = rgb(0xe2, 0xd8, 0xbc); look.Band4 = rgb(0x38, 0x2e, 0x26); look.Glow = rgb(0xc8, 0xb8, 0x98);
                        look.BandCount = 11; look.Turb = 1.0; look.StormAmt = 0.3; look.Contrast = 0.9; look.Soft = 1.0;
                    }
                    else                     if (((hash >> 12) % 3) == 0 && !darkOliveSeen)
                    {   // dark red-brown belts between cream zones, many tiny oval storms (real: RR-N d6-47 B 5)
                        look.C0 = rgb(0x2a, 0x0f, 0x08); look.C1 = rgb(0x5a, 0x24, 0x12); look.C2 = rgb(0xb8, 0xb0, 0xa2);
                        look.C3 = rgb(0xdc, 0xd6, 0xc8); look.Band4 = rgb(0x18, 0x08, 0x04); look.Glow = rgb(0xc4, 0xb8, 0xa4);
                        look.BandCount = 9; look.Turb = 0.30; look.StormAmt = 1.0; look.Contrast = 1.35;   // tilt left at the default diagonal (preferred by the user)
                    }
                    else if (!variantB)
                    {   // dark olive / taupe
                        look.C0 = rgb(0x3b, 0x2e, 0x24); look.C1 = rgb(0x7a, 0x6c, 0x58); look.C2 = rgb(0xb5, 0xa8, 0x8e);
                        look.C3 = rgb(0xd8, 0xcf, 0xb8); look.Band4 = rgb(0x1e, 0x16, 0x10); look.Glow = rgb(0xc8, 0xb8, 0x98);
                        if (detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 140 && detail.BodyName != "Qiedea ER-U d3-7 6" && !darkOliveSeen)
                        {   // the cold ones are a soft khaki-tan (real: Scheau Phoe DN-V b22-2 1, 100 K, 2026-12-27; the grey-tan used before drew WRONG)
                            look.C0 = rgb(0x6e, 0x5c, 0x42); look.C1 = rgb(0x90, 0x7e, 0x5c); look.C2 = rgb(0xae, 0x9c, 0x74); look.C3 = rgb(0xbc, 0xac, 0x86); look.Band4 = rgb(0x54, 0x44, 0x30); look.Glow = rgb(0xb4, 0xa4, 0x84); look.Contrast = 0.75;
                        }
                        look.BandCount = 11; look.Turb = 1.1; look.StormAmt = 0.9; look.Contrast = 1.0;
                    }
                    else
                    {   // cream / tan
                        look.C0 = rgb(0x8c, 0x66, 0x44); look.C1 = rgb(0xbc, 0xa2, 0x84); look.C2 = rgb(0xee, 0xec, 0xe8);
                        look.C3 = rgb(0xdd, 0xd6, 0xc8); look.Band4 = rgb(0x7a, 0x62, 0x48); look.Glow = rgb(0xe8, 0xe4, 0xdc);
                        look.BandCount = 11; look.Turb = 0.9; look.StormAmt = 0.55; look.Contrast = 0.85;
                        if (detail.SurfaceTemperature > 0 && detail.SurfaceTemperature < 140 && detail.BodyName != "Qiedea ER-U d3-7 6")
                        {   // the cold ones are a light khaki-tan with brown ovals (real: Scheau Phoe XF-H c13-7 2, 98 K, 2026-12-27)
                            look.C0 = rgb(0x84, 0x6e, 0x50); look.C1 = rgb(0xa8, 0x94, 0x6e); look.C2 = rgb(0xc6, 0xb4, 0x90); look.C3 = rgb(0xb8, 0xa6, 0x82); look.Band4 = rgb(0x68, 0x50, 0x38); look.Glow = rgb(0xcc, 0xbc, 0x9c); look.Contrast = 0.7;
                        }
                    }
                    break;
                case "GG2":
                    look.C0 = rgb(0xb8, 0xa8, 0x94); look.C1 = rgb(0xd8, 0xd2, 0xca); look.C2 = rgb(0xf2, 0xf1, 0xef);
                    look.C3 = rgb(0xe6, 0xdf, 0xd2); look.Band4 = rgb(0x9a, 0x86, 0x6e); look.Glow = rgb(0xf0, 0xee, 0xea);
                    look.BandCount = 16; look.Turb = 0.6; look.StormAmt = 0.25; look.Contrast = 0.50;
                    break;
                case "GG3":
                    look.C0 = rgb(0x4a, 0x70, 0xc8); look.C1 = rgb(0x52, 0x84, 0xee); look.C2 = rgb(0x6a, 0x9a, 0xf4);
                    look.C3 = rgb(0x28, 0x86, 0xff); look.Band4 = rgb(0x48, 0x62, 0xa8); look.Glow = rgb(0xa8, 0xd0, 0xff);
                    look.BandCount = 9; look.Turb = 0.9; look.StormAmt = 0.0; look.Contrast = 0.30; look.Tilt = 0.45 + tiltJitter;
                    if (variantB || ((hash >> 8) % 4) != 0)   // deep navy, now the common one (real: two ringed Class IIIs, Qiedea JC-U d3-1 A 6 too; game blue about 22,24,65 in shade and ~30,40,125 lit)
                    {
                        look.C0 = rgb(0x14, 0x1c, 0x6a); look.C1 = rgb(0x1c, 0x28, 0x86); look.C2 = rgb(0x26, 0x36, 0xa2);
                        look.C3 = rgb(0x18, 0x34, 0xb4); look.Band4 = rgb(0x0e, 0x14, 0x52); look.Glow = rgb(0x5a, 0x7a, 0xd0);
                        look.Contrast = 0.35;
                    }
                    if (detail.SurfaceTemperature >= 600)
                    {   // a hot Class III as a mottled red-mauve ball with pale blotches, no banding (real: Qiedea KP-R c7-7 5, 662 K; the 492 K one was navy)
                        look.C0 = rgb(0x5c, 0x2e, 0x34); look.C1 = rgb(0x8c, 0x4e, 0x50); look.C2 = rgb(0xb0, 0x82, 0x80);
                        look.C3 = rgb(0xc6, 0xa0, 0x9c); look.Band4 = rgb(0x42, 0x20, 0x24); look.Glow = rgb(0xa8, 0x70, 0x70);
                        look.BandCount = 6; look.Turb = 2.4; look.StormAmt = 0.0; look.Contrast = 0.9;
                    }
                    break;
                case "GG4":
                    if (!variantB)
                    {   // pale pink-beige with dark brown bands and big swirling storms
                        look.C0 = rgb(0x5a, 0x3e, 0x38); look.C1 = rgb(0x9a, 0x7e, 0x74); look.C2 = rgb(0xe0, 0xd0, 0xc8);
                        look.C3 = rgb(0xf0, 0xe4, 0xdc); look.Band4 = rgb(0x3a, 0x26, 0x24); look.Glow = rgb(0xf0, 0xe0, 0xd8);
                        look.BandCount = 9; look.Turb = 1.3; look.StormAmt = 0.35; look.BigStorm = 1; look.Contrast = 1.15; look.Tilt = 0.03 + tiltJitter * 0.2;
                    }
                    else
                    {   // dark maroon (checked against an earlier real screenshot)
                        look.C0 = rgb(0x44, 0x1a, 0x12); look.C1 = rgb(0x80, 0x32, 0x24); look.C2 = rgb(0xa4, 0x4a, 0x38);
                        look.C3 = rgb(0xc4, 0x8a, 0x78); look.Band4 = rgb(0x1a, 0x0c, 0x08); look.Glow = rgb(0xa4, 0x4a, 0x38);
                        look.BandCount = 10; look.Turb = 1.0; look.StormAmt = 0.4; look.Contrast = 0.7;
                    }
                    break;
                case "GG5":
                    look.C0 = rgb(0x8a, 0x94, 0x84); look.C1 = rgb(0xb8, 0xc4, 0xb4); look.C2 = rgb(0xe0, 0xe8, 0xdc);
                    look.C3 = rgb(0xc8, 0xd4, 0xc4); look.Band4 = rgb(0x6a, 0x72, 0x68); look.Glow = rgb(0xd8, 0xe4, 0xd4);
                    look.BandCount = 20; look.Turb = 0.35; look.StormAmt = 0.08; look.Contrast = 0.85; look.Tilt = -0.2 + tiltJitter * 0.3;
                    break;
                case "GGH":
                    // Dark mauve-brown belts between cream-grey zones, nearly horizontal, with chunky pale storm swirls (real: Qiedea MX-T d3-2 A 1, 3668 K,
                    // 8 ls from its star; the first helium-rich giant seen - the earlier dark sandy, streaky look was a guess)
                    look.C0 = rgb(0x3a, 0x26, 0x26); look.C1 = rgb(0x5e, 0x42, 0x42); look.C2 = rgb(0xb4, 0xae, 0x9c);
                    look.C3 = rgb(0xd2, 0xcc, 0xb8); look.Band4 = rgb(0x2a, 0x1a, 0x1a); look.Glow = rgb(0xb4, 0xaa, 0x98);
                    look.BandCount = 9; look.Turb = 0.45; look.StormAmt = 0.6; look.Contrast = 1.3; look.Tilt = 0.02 + tiltJitter * 0.2;
                    break;
                case "GGA":
                    look.C0 = rgb(0x08, 0x06, 0x04); look.C1 = rgb(0x1c, 0x16, 0x10); look.C2 = rgb(0x6a, 0x58, 0x3c);
                    look.C3 = rgb(0x8a, 0x76, 0x52); look.Band4 = rgb(0x04, 0x03, 0x02); look.Glow = rgb(0x6a, 0x58, 0x3c);
                    look.BandCount = 12; look.Turb = 1.1; look.StormAmt = 0.85; look.Contrast = 1.1; look.Tilt = -0.45 + tiltJitter * 0.3;   // real B6 shows many small dark and pale storms
                    break;
                case "GGW":
                    // A normal giant, never seen pole-on (the app never draws a giant with its pole facing the view): a pale grey-white
                    // giant with tan belts and small pale/tan oval storms (real: A3, 242 K), or dark-brown / tan with dark belts.
                    bool ggwRinged = detail.Rings.Any(rg => rg.OuterRad > 0 && rg.InnerRad > 0 && !rg.Name.Contains("Belt", StringComparison.OrdinalIgnoreCase));
                    look.C0 = rgb(0x6e, 0x6e, 0x6a); look.C1 = rgb(0x96, 0x98, 0x94); look.C2 = rgb(0xc8, 0xca, 0xc6);
                    look.C3 = rgb(0xd2, 0xac, 0x84); look.Band4 = rgb(0x78, 0x68, 0x58); look.Glow = rgb(0xbe, 0xc0, 0xbc);
                    look.BandCount = 12; look.Turb = 0.9; look.StormAmt = 0.9; look.Contrast = 0.55; look.Pitch = 0.0; look.Tilt = 0.02;   // real A3 bands run dead horizontal
                    if (variantB || ggwRinged)   // dark-brown / tan with dark belts (real: ringed A4, 176 K); ringed water-life giants are always brown
                    {
                        look.C0 = rgb(0x24, 0x16, 0x10); look.C1 = rgb(0x50, 0x34, 0x22); look.C2 = rgb(0x8c, 0x6a, 0x46);
                        look.C3 = rgb(0xaa, 0x86, 0x5c); look.Band4 = rgb(0x14, 0x0a, 0x06); look.Glow = rgb(0x7a, 0x5c, 0x3c);
                        look.Contrast = 0.85; look.Turb = 1.1;
                    }
                    break;
                case "WTG":
                    look.C0 = rgb(0x04, 0x06, 0x18); look.C1 = rgb(0x0a, 0x12, 0x34); look.C2 = rgb(0x2a, 0x3a, 0x80);
                    look.C3 = rgb(0x6a, 0x80, 0xc8); look.Band4 = rgb(0x02, 0x03, 0x0c); look.Glow = rgb(0x30, 0x40, 0x90);
                    look.BandCount = 12; look.Turb = 0.8; look.StormAmt = 0.45; look.Contrast = 0.55; look.Tilt = 0.04;
                    if (variantB)   // dark chocolate-brown with fine tan bands and many small white oval storms (real: Qiedea UP-V d3-5 A 8, 162 K; the navy look has no real body yet)
                    {
                        look.C0 = rgb(0x1c, 0x12, 0x0c); look.C1 = rgb(0x3e, 0x2a, 0x1a); look.C2 = rgb(0x6e, 0x4e, 0x2c);
                        look.C3 = rgb(0xd8, 0xd4, 0xcc); look.Band4 = rgb(0x10, 0x08, 0x04); look.Glow = rgb(0x6a, 0x4c, 0x2c);
                        look.BandCount = 14; look.Turb = 1.0; look.StormAmt = 1.0; look.Contrast = 0.9;
                    }
                    break;
                default:
                    var pal = GetPalette(iconCode);
                    look.C0 = pal.c0; look.C1 = pal.c1; look.C2 = pal.c2; look.C3 = pal.c3; look.Band4 = pal.band4; look.Glow = pal.glow;
                    break;
            }
            // A ringed giant's cloud bands run parallel to its rings (real: a ringed Class III), so the band tilt follows the
            // ring tilt used by the ring renderer.
            if (detail.Rings.Any(r => r.OuterRad > 0 && r.InnerRad > 0 && !r.Name.Contains("Belt", StringComparison.OrdinalIgnoreCase)))
            {
                look.Tilt = RingTilt;
                look.Pitch = -Math.Asin(RingSquash);   // bands bow like the ring ellipse (near side lower), matching the ring plane; never pole-on
            }
            return look;
        }

        private static double Seeded(double i)
        {
            var x = Math.Sin(i * 999.7) * 43758.5453;
            return x - Math.Floor(x);
        }

        // Per-class band palette: B7 ("gas giant with water based life") set the teal/gold
        // GGW look; Water Giant drops the life tint for pale blue-white; Sudarsky I-V follow
        // real astronomical convention (I ammonia-cream, II water-cloud white-blue, III
        // cloudless deep blue, IV hot tan/charcoal, V hot dark red) rather than one generic
        // "gas giant" look.
        private static (Color c0, Color c1, Color c2, Color c3, Color band4, Color glow) GetPalette(string iconCode) => iconCode switch
        {
            "GGW" => (Color.FromRgb(0x0b,0x3b,0x3f), Color.FromRgb(0x1f,0x7a,0x70), Color.FromRgb(0x8f,0xd9,0xc4), Color.FromRgb(0xd9,0xc9,0x8a), Color.FromRgb(0x12,0x50,0x55), Color.FromRgb(0x8f,0xd9,0xc4)),
            "GGA" => (Color.FromRgb(0x4a,0x2e,0x1e), Color.FromRgb(0x7a,0x3a,0x2e), Color.FromRgb(0xd8,0xb8,0x90), Color.FromRgb(0x5a,0x3a,0x24), Color.FromRgb(0x3a,0x1e,0x14), Color.FromRgb(0xe0,0x8a,0x4e)),
            "WTG" => (Color.FromRgb(0x3a,0x5a,0x64), Color.FromRgb(0x7f,0x9c,0xa6), Color.FromRgb(0xd6,0xe4,0xe8), Color.FromRgb(0xee,0xf4,0xf6), Color.FromRgb(0x5a,0x7a,0x84), Color.FromRgb(0xb4,0xd7,0xe6)),
            "GG1" => (Color.FromRgb(0x6a,0x5a,0x3a), Color.FromRgb(0x9a,0x86,0x5e), Color.FromRgb(0xe8,0xdc,0xc0), Color.FromRgb(0xc9,0xb0,0x80), Color.FromRgb(0x4a,0x3e,0x28), Color.FromRgb(0xe0,0xd0,0xa8)),
            "GG2" => (Color.FromRgb(0x2a,0x4a,0x5e), Color.FromRgb(0x5a,0x82,0x9a), Color.FromRgb(0xd8,0xe8,0xf0), Color.FromRgb(0xa8,0xc8,0xd8), Color.FromRgb(0x1a,0x30,0x40), Color.FromRgb(0xa8,0xd0,0xe8)),
            "GG3" => (Color.FromRgb(0x0e,0x1e,0x3a), Color.FromRgb(0x1e,0x38,0x62), Color.FromRgb(0x4a,0x6a,0x9a), Color.FromRgb(0x2a,0x4a,0x7a), Color.FromRgb(0x06,0x10,0x22), Color.FromRgb(0x4a,0x6a,0xb0)),
            // Shifted more red/maroon than the original tan-brown — checked against a real
            // in-game screenshot of a Class IV giant, whose sphere reads as a fairly uniform
            // dark maroon/red-brown, not the more yellow-brown tan this palette had before.
            "GG4" => (Color.FromRgb(0x3a,0x1c,0x14), Color.FromRgb(0x6a,0x30,0x22), Color.FromRgb(0x8a,0x48,0x36), Color.FromRgb(0x2a,0x14,0x0e), Color.FromRgb(0x1a,0x0c,0x08), Color.FromRgb(0x8a,0x48,0x36)),
            "GG5" => (Color.FromRgb(0x2a,0x0e,0x0a), Color.FromRgb(0x4a,0x1a,0x14), Color.FromRgb(0x6a,0x28,0x1e), Color.FromRgb(0x3a,0x12,0x0e), Color.FromRgb(0x1a,0x08,0x06), Color.FromRgb(0x8a,0x30,0x20)),
            "GGH" => (Color.FromRgb(0x3a,0x3a,0x4a), Color.FromRgb(0x6a,0x6a,0x8a), Color.FromRgb(0xc8,0xc8,0xe0), Color.FromRgb(0x9a,0x9a,0xc0), Color.FromRgb(0x22,0x22,0x30), Color.FromRgb(0xa8,0xa8,0xe0)),
            _     => (Color.FromRgb(0x2a,0x4a,0x5e), Color.FromRgb(0x5a,0x82,0x9a), Color.FromRgb(0xd8,0xe8,0xf0), Color.FromRgb(0xa8,0xc8,0xd8), Color.FromRgb(0x1a,0x30,0x40), Color.FromRgb(0xa8,0xd0,0xe8)),
        };

        // Real ring material tint, from the actual eRingClass_* value — Icy pale blue-white,
        // Rocky tan/brown, Metallic grey-silver, MetalRich warm gold/copper. Previously every
        // ring rendered the same tan regardless of its real class.
        // internal — SystemScanWindow reuses this for its own attached-star ring icon.
        internal static Color GetRingColor(string ringClass) => ringClass switch
        {
            "eRingClass_Icy"       => Color.FromRgb(0x90, 0xae, 0xc6),   // slate blue-grey (real: Scheau Phoe XF-H c13-7 1 and 2, DN-V b22-2 1, 2026-12-27; was a near-white)
            "eRingClass_Metalic"   => Color.FromRgb(0x9a, 0x9c, 0xa0),
            // Was 0xd4aa5c — a fairly saturated gold that read as "too yellow" against a real
            // MetalRich ring. Shifted to a more muted copper/tan, still warmer than plain
            // Rocky's tan but not a gold/amber tone.
            // Real ringed giants (RR-N d6-47 A 2 and A 4, MetalRich inner + Rocky outer): the thin metal-rich band reads pale
            // grey-tan and the wide rocky band dark brown, not copper / cream.
            "eRingClass_MetalRich" => Color.FromRgb(0xb8, 0xaf, 0x98),
            "eRingClass_Rocky"     => Color.FromRgb(0x6a, 0x4a, 0x32),
            _                      => Color.FromRgb(0xc9, 0xb2, 0x87),
        };

        // Shades one ring band by its position among the body's other rings — inner bands
        // darker, outer bands brighter — so a multi-ring system where every band shares the
        // same real RingClass (a common case; B7's two rings are both Rocky) still reads as
        // visually distinct bands instead of one indistinguishable slab of color.
        private static Color ShadeRing(Color c, int index, int total)
        {
            if (total <= 1) return c;
            double t = (double)index / (total - 1);
            double factor = 0.76 + t * 0.4; // 0.76 (innermost) .. 1.16 (outermost)
            byte Adj(byte ch) => (byte)Math.Clamp(ch * factor, 0, 255);
            return Color.FromRgb(Adj(c.R), Adj(c.G), Adj(c.B));
        }

        private static Geometry MakeRingAnnulus(double cx, double cy, double rIn, double rOut, double tilt, double squash)
        {
            var outerE = new EllipseGeometry(new Point(cx, cy), rOut, rOut);
            var innerE = new EllipseGeometry(new Point(cx, cy), rIn, rIn);
            var annulus = new CombinedGeometry(GeometryCombineMode.Exclude, outerE, innerE);
            var xf = new TransformGroup();
            xf.Children.Add(new ScaleTransform(1, squash, cx, cy));
            xf.Children.Add(new RotateTransform(tilt * 180 / Math.PI, cx, cy));
            annulus.Transform = xf;
            return annulus;
        }

        // Real gas-giant rings (checked against an actual in-game screenshot of a Class IV
        // giant) show fine multi-band texture — many alternating light/dark stripes, like
        // Saturn's real banding — even though the journal only ever reports one flat Ring
        // entry per real ring. Subdividing each real band into several thinner sub-annuli with
        // seeded brightness variation approximates that texture; sub-band count scales with the
        // band's own actual pixel width (targeting a roughly constant stripe thickness) rather
        // than a fixed count, since a real ring system's bands can differ hugely in width (one
        // real Class IV giant's outer ring reaches 8x its own planet radius while the inner
        // ring sits under 2.5x — a fixed sub-band count would make the wide band's stripes look
        // much coarser than the narrow band's).
        internal static void DrawRingBandTextured(DrawingContext dc, double cx, double cy, RingBand band,
            double tilt, double squash, double seedBase, int bandIndex, double planetR)
        {
            double totalWidth = band.OuterPx - band.InnerPx;
            double targetSubWidth = planetR * 0.035;
            int subBands = (int)Math.Clamp(Math.Round(totalWidth / targetSubWidth), 5, 26);
            double subWidth = totalWidth / subBands;
            for (int i = 0; i < subBands; i++)
            {
                double subInner = band.InnerPx + i * subWidth;
                double subOuter = subInner + subWidth + 0.5; // slight overlap so no hairline seams
                double shade = 0.72 + Seeded(seedBase + bandIndex * 97 + i * 7.3) * 0.56; // ~0.72x-1.28x
                byte R2 = (byte)Math.Clamp(band.Color.R * shade, 0, 255);
                byte G2 = (byte)Math.Clamp(band.Color.G * shade, 0, 255);
                byte B2 = (byte)Math.Clamp(band.Color.B * shade, 0, 255);
                var geo = MakeRingAnnulus(cx, cy, subInner, subOuter, tilt, squash);
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(R2, G2, B2)), null, geo);
            }
        }

        // internal — StarRenderer reuses this (plus ComputeRingBands/DrawRingBandTextured/
        // RingTilt/RingSquash below) to draw real rings around a ringed dim star, same
        // technique as a gas giant's own rings.
        internal class RingBand
        {
            public double InnerPx, OuterPx;
            public Color Color;
            public string Name = "";
            public string RingClass = "";
        }

        internal const double RingTilt = -0.16, RingSquash = 0.30;

        // Shared by RenderScene and GetRingMiningAnchor so the badge anchor math can never
        // drift out of sync with what's actually drawn.
        //
        // Real ring geometry — inner/outer radius scaled against this body's own real
        // physical Radius, not an arbitrary band. Rings with no radius data (never fully
        // resolved) are skipped rather than guessed.
        //
        // A flat per-radius clamp (the previous approach) broke down for a ring system whose
        // real span is wide: B7's two adjacent bands run from 1.75x to 2.93x the planet's own
        // radius, but clamping each ratio to a fixed max (1.85x) collapsed the far band down
        // to almost the same edge as the near one, rendering as one thin ring instead of the
        // real wide double band. Instead, the body's own actual min/max ratio (however wide or
        // narrow it really is) is linearly mapped onto a fixed pixel range that fits the
        // canvas — this preserves the real proportions between multiple rings on the same
        // body while still always fitting inside the scene and always staying outside the
        // sphere's own silhouette.
        // Shared by the gas giant renderer and the terrain renderer (RenderTerrainScene) —
        // real ring geometry, scaled against this body's own real physical Radius, mapped
        // linearly onto a caller-supplied [minPx, maxPx] pixel range rather than a fixed
        // per-radius clamp (a flat clamp broke down for a body whose real ring span is wide:
        // one real ring system ran from 1.75x to 2.93x the planet's own radius, and clamping
        // each ratio to a fixed max collapsed the far band down to almost the same edge as the
        // near one). minPx/maxPx are passed in rather than computed here because the gas giant
        // and terrain families need very different values for the same reason described where
        // each one calls this — their sphere sizes take up very different fractions of the
        // canvas, so a shared fixed formula doesn't fit both.
        internal static List<RingBand> ComputeRingBands(BodyScanDetail detail, double minPx, double maxPx)
        {
            var rings = new List<RingBand>();
            if (detail.Radius <= 0) return rings;

            var defs = detail.Rings.Where(r => r.OuterRad > 0 && r.InnerRad > 0).ToList();
            if (defs.Count == 0) return rings;

            double minRatio = defs.Min(r => r.InnerRad / detail.Radius);
            double maxRatio = defs.Max(r => r.OuterRad / detail.Radius);
            if (maxRatio <= minRatio) maxRatio = minRatio + 0.01;
            double Scale(double ratio) =>
                minPx + (ratio - minRatio) / (maxRatio - minRatio) * (maxPx - minPx);

            for (int i = 0; i < defs.Count; i++)
            {
                var r = defs[i];
                var innerPx = Scale(r.InnerRad / detail.Radius);
                var outerPx = Scale(r.OuterRad / detail.Radius);
                if (outerPx <= innerPx) outerPx = innerPx + (maxPx - minPx) * 0.08;
                rings.Add(new RingBand
                {
                    InnerPx = innerPx,
                    OuterPx = outerPx,
                    // Adjacent bands sharing the same real RingClass (B7's two rings are both
                    // Rocky) rendered as one indistinguishable band — shade each band by its
                    // position in the sequence (inner darker, outer brighter) so multiple rings
                    // actually read as separate bands.
                    Color = ShadeRing(GetRingColor(r.RingClass), i, defs.Count),
                    Name = r.Name,
                    RingClass = r.RingClass,
                });
            }
            return rings;
        }

        private static (double cx, double cy, double R, List<RingBand> rings) ComputeGeometry(
            BodyScanDetail detail, int width, int height)
        {
            double cx = width / 2.0, cy = height / 2.0 + height * 0.02;
            // Tied to min(width,height), not height alone — the scene isn't always square,
            // and R being computed only from height is exactly how the ring math went back to
            // not fitting after an earlier width-only change. 0.23 leaves real room for a wide
            // ring to extend beyond the sphere inside whatever canvas is passed in.
            double R = Math.Min(width, height) * 0.23;
            // A very wide ring system (real: Qiedea IY-N c8-1 AB 1, out to 3.5 planet radii) used to be squeezed into the same span as a narrow one, so it drew as a close, thin ring.
            // Now the planet shrinks to give it room, down to 0.155 of the scene, and the ring keeps its true reach as far as that allows.
            double minPx = R * 1.4, maxPx = Math.Min(width, height) * 0.46;   // stays inside the bitmap edge
            if (detail.Radius > 0)
            {
                var real = detail.Rings.Where(r => r.OuterRad > 0 && r.InnerRad > 0).ToList();
                if (real.Count > 0)
                {
                    // True proportions for every ringed giant: the rings' inner and outer edges sit at their real multiples of the planet's radius (the drawn sphere is 0.85 R), so a narrow
                    // ring looks narrow and a wide one wide. (Before, every ring system was stretched to fill the same 1.4 R .. scene-edge span, so they all looked alike.)
                    double lo = real.Min(r => r.InnerRad / detail.Radius), hi = real.Max(r => r.OuterRad / detail.Radius);
                    R = Math.Max(Math.Min(width, height) * 0.075, Math.Min(R, Math.Min(width, height) * 0.46 / (0.85 * hi)));   // floor was 0.155; Qiedea KP-R c7-7 5's rings run out to 6.9 planet radii, which the old floor squeezed to about 3.6
                    double s = 0.85 * R;
                    minPx = Math.Max(lo * s, 1.08 * s);
                    maxPx = Math.Min(hi * s, Math.Min(width, height) * 0.46);
                }
            }
            var rings = ComputeRingBands(detail, minPx, maxPx);
            return (cx, cy, R, rings);
        }

        // Anchor point for the ring-mining badge, in the same unscaled scene coordinates as
        // the render itself (caller adds its own sceneX/sceneY offset). Previously a fixed
        // pixel offset from the scene's own corner — that only ever lined up with the ring by
        // accident, and broke completely once ring geometry started varying per body. Uses the
        // OUTERMOST ring's midline (was the innermost) directly to the left of the planet —
        // sitting on the near/inner ring put the badge right up against the sphere, colliding
        // with the surface-mining badge on bodies that have both; out on the far ring keeps it
        // clearly separated from the planet itself.
        public static Point? GetRingMiningAnchor(BodyScanDetail detail, int width, int height)
        {
            var (cx, cy, _, rings) = ComputeGeometry(detail, width, height);
            if (rings.Count == 0) return null;
            var band = rings[rings.Count - 1];
            double rr = (band.InnerPx + band.OuterPx) / 2.0;
            const double ang = Math.PI; // due left
            double x = Math.Cos(ang) * rr, y = Math.Sin(ang) * rr * RingSquash;
            double rad = RingTilt;
            double rx = x * Math.Cos(rad) - y * Math.Sin(rad);
            double ry = x * Math.Sin(rad) + y * Math.Cos(rad);
            return new Point(cx + rx, cy + ry);
        }

        // Storm ovals scattered among the cloud bands — 1-3 per body, seeded so the same body
        // always shows the same storms in the same places. Mid-latitude biased (real storms
        // rarely sit right at a pole or dead on the equator), horizontally elongated like real
        // Jovian storm ovals, alternating between the palette's own lighter and darker band
        // tones rather than one fixed storm color.
        private static void DrawGasGiantStorms(DrawingContext dc, double cx, double cy, double sphereR,
            double seedBase, Color lightColor, Color darkColor)
        {
            // A real zoomed screenshot showed 15-20+ small storm ovals visible at once, each
            // with a distinct darker/lighter RING outline around a contrasting filled core —
            // nowhere near the 1-3 large soft blobs this had before, which read as "a pale
            // spot" against the bands. Many small ringed ovals, not a couple of big fuzzy ones.
            // Dialed back from 12-21 (which read as overwhelming) — 1-10, still enough variety
            // for some bodies to look busy and others sparse, without carpeting every giant in
            // storm ovals.
            int stormCount = 1 + (int)(Seeded(seedBase + 600) * 10); // 1-10
            for (int i = 0; i < stormCount; i++)
            {
                double latFrac = (Seeded(seedBase + i * 41 + 601) - 0.5) * 1.5;
                double lonFrac = (Seeded(seedBase + i * 53 + 601) - 0.5) * 1.7;
                double sx = cx + lonFrac * sphereR;
                double sy = cy + latFrac * sphereR * 0.5;

                double stormR = sphereR * (0.02 + Seeded(seedBase + i * 17 + 601) * 0.035);
                double squash = 0.8 + Seeded(seedBase + i * 23 + 601) * 0.2;

                // The ring outline and the core often read as opposite tones (a dark rim around
                // a pale eye, or the reverse) — a flat single-color blob doesn't have that
                // contrast at all.
                bool ringIsDark = Seeded(seedBase + i * 31 + 601) < 0.55;
                var ringColor = ringIsDark ? darkColor : lightColor;
                var coreColor = ringIsDark ? lightColor : darkColor;

                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(150, coreColor.R, coreColor.G, coreColor.B)),
                    null, new Point(sx, sy), stormR * 0.65, stormR * 0.65 * squash);
                var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(210, ringColor.R, ringColor.G, ringColor.B)), stormR * 0.24);
                dc.DrawEllipse(null, ringPen, new Point(sx, sy), stormR, stormR * squash);
            }
        }

        // ---- static layer: ring back-pass + sphere base gradient only (no bands, no limb
        // darkening yet — limb darkening has to sit ON TOP of the animated cloud layer, so it
        // belongs in RenderGasGiantTop instead, drawn after that layer composites). ----
        private static RenderTargetBitmap RenderGasGiantBase(BodyScanDetail detail, string iconCode, int width, int height, bool includeSphere = true)
        {
            var (cx, cy, R, rings) = ComputeGeometry(detail, width, height);
            var pal = GetPalette(iconCode);
            const double TILT = RingTilt, SQUASH = RingSquash;
            double sphereR = rings.Count > 0 ? R * 0.85 : R;
            // Body-derived, not phase-derived — ring texture is static (same convention as
            // this whole layer), and RenderGasGiantTop needs the SAME seed so its front-sliver
            // pass shows identical sub-band texture at the same physical radius as this back
            // pass, not an unrelated random pattern.
            double ringSeed = (Math.Abs(detail.BodyName.GetHashCode()) % 10000) * 0.01;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                for (int i = 0; i < rings.Count; i++)
                    DrawRingBandTextured(dc, cx, cy, rings[i], TILT, SQUASH, ringSeed, i, R);

                if (includeSphere)
                {
                    dc.PushClip(new EllipseGeometry(new Point(cx, cy), sphereR, sphereR));
                    var baseBrush = new RadialGradientBrush
                    {
                        GradientOrigin = new Point(0.32, 0.28), Center = new Point(0.5, 0.5),
                        RadiusX = 0.75, RadiusY = 0.75,
                    };
                    baseBrush.GradientStops.Add(new GradientStop(pal.c2, 0.0));
                    baseBrush.GradientStops.Add(new GradientStop(pal.c1, 0.4));
                    baseBrush.GradientStops.Add(new GradientStop(pal.c0, 0.75));
                    baseBrush.GradientStops.Add(new GradientStop(Color.FromRgb(0x04, 0x08, 0x08), 1.0));
                    dc.DrawRectangle(baseBrush, null, new Rect(cx - sphereR, cy - sphereR, sphereR * 2, sphereR * 2));
                    dc.Pop();
                }
            }

            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        // ---- dynamic layer: cloud bands only, on an otherwise transparent bitmap — the ONLY
        // thing that's supposed to actually cross-fade between frame A and frame B. ----
        private static RenderTargetBitmap RenderGasGiantClouds(BodyScanDetail detail, string iconCode, int width, int height, double phase)
        {
            var (cx, cy, R, rings) = ComputeGeometry(detail, width, height);
            var pal = GetPalette(iconCode);
            // Storms use the body-only seed (no phase) so they land in the exact same spot in
            // both cross-faded frames — sharing the band wobble's own phase-shifted seed would
            // reroll their position almost entirely between frame A and B (Seeded() is far too
            // sensitive to a shift this large to read as "drift"), producing a storm that
            // visibly teleports during the cross-fade instead of sitting still while the bands
            // wobble around it.
            double stormSeed = (Math.Abs(detail.BodyName.GetHashCode()) % 10000) * 0.01;
            double seedBase = stormSeed + phase;
            double sphereR = rings.Count > 0 ? R * 0.85 : R;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushClip(new EllipseGeometry(new Point(cx, cy), sphereR, sphereR));
                var bandColors = new[] { pal.c0, pal.c1, pal.c2, pal.c3, pal.band4 };
                const int bandCount = 26;
                for (int b = 0; b < bandCount; b++)
                {
                    double yFrac = (double)b / bandCount;
                    double y = cy - sphereR + yFrac * sphereR * 2;
                    double wobble = Math.Sin(yFrac * 14 + seedBase) * sphereR * 0.05 + Math.Sin(yFrac * 3 - seedBase * 0.4) * sphereR * 0.03;

                    var geo = new StreamGeometry();
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(cx - sphereR, y + wobble), false, false);
                        var pts = new List<Point>();
                        for (double x = -sphereR; x <= sphereR; x += 8)
                            pts.Add(new Point(cx + x, y + wobble + Math.Sin(x * 0.04 + yFrac * 20 + seedBase) * 3));
                        gc.PolyLineTo(pts, true, false);
                    }
                    var brush = new SolidColorBrush(bandColors[b % bandColors.Length]) { Opacity = 0.5 };
                    dc.DrawGeometry(null, new Pen(brush, sphereR * 2 / bandCount * 1.05), geo);
                }

                // Real gas giants show storm ovals (Jupiter's Great Red Spot and its smaller
                // cousins) among the bands, not just uniform striping — checked against a real
                // gas giant screenshot. Colored from the same per-class palette as the bands
                // themselves, not an invented color.
                DrawGasGiantStorms(dc, cx, cy, sphereR, stormSeed, pal.c2, pal.c3);

                dc.Pop();
            }

            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        // ---- static layer: limb darkening (sits over the cloud layer beneath it), ring
        // front-sliver, atmosphere glow — none of this depends on cloud phase either, so it
        // renders once and composites on top of both the base and cloud layers, staying rock
        // still regardless of the cross-fade animating underneath it. ----
        private static RenderTargetBitmap RenderGasGiantTop(BodyScanDetail detail, string iconCode, int width, int height, bool includeLimb = true, bool includeRings = true)
        {
            var (cx, cy, R, rings) = ComputeGeometry(detail, width, height);
            var pal = GetPalette(iconCode);
            const double TILT = RingTilt, SQUASH = RingSquash;
            double sphereR = rings.Count > 0 ? R * 0.85 : R;
            // Same body-derived seed as RenderGasGiantBase, so this front-sliver pass's texture
            // matches the back pass's at the same physical radius instead of drawing an
            // unrelated random pattern.
            double ringSeed = (Math.Abs(detail.BodyName.GetHashCode()) % 10000) * 0.01;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                if (includeLimb)
                {
                    dc.PushClip(new EllipseGeometry(new Point(cx, cy), sphereR, sphereR));
                    var limbBrush = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
                    limbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 4, 10, 14), 0.6));
                    limbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(140, 4, 10, 14), 1.0));
                    dc.DrawRectangle(limbBrush, null, new Rect(cx - sphereR, cy - sphereR, sphereR * 2, sphereR * 2));
                    dc.Pop();
                }

                // ---- ring front sliver — same bands again, clipped to (planet circle) ∩
                // (front half-plane), the classic ring-passes-in-front-of-the-near-limb
                // illusion ----
                if (rings.Count > 0 && includeRings)
                {
                    var planetCircle = new EllipseGeometry(new Point(cx, cy), sphereR, sphereR);
                    // The ring's true "equator" cut: a half-plane through the ring's own
                    // center (cx,cy), rotated by the SAME tilt as the ring geometry itself —
                    // everything below this line is the ring's near/front half. The previous
                    // version used a fixed axis-aligned rectangle offset below center that
                    // never rotated with the ring at all; that only looked right by accident
                    // at the old, much-narrower ring radii — once the ring got proportionally
                    // wider/thicker, the mismatch between the ring's real tilted plane and
                    // this un-rotated rectangle produced a jagged, ill-fitting notch instead
                    // of the mockup's clean diagonal cut.
                    var halfPlane = new RectangleGeometry(new Rect(cx - R * 4, cy, R * 8, R * 4));
                    halfPlane.Transform = new RotateTransform(TILT * 180 / Math.PI, cx, cy);
                    var sliverClip = new CombinedGeometry(GeometryCombineMode.Intersect, planetCircle, halfPlane);
                    dc.PushClip(sliverClip);
                    for (int i = 0; i < rings.Count; i++)
                        DrawRingBandTextured(dc, cx, cy, rings[i], TILT, SQUASH, ringSeed, i, R);
                    dc.Pop();
                }

                // ---- atmosphere glow, drawn last so it sits over the ring too ----
                // Shader path (includeLimb false): the shader draws its own rim, so keep this halo
                // faint and tinted from the same per-class look instead of the old palette.
                var glowColor = includeLimb ? pal.glow : GetGasGiantLook(detail, iconCode).Glow;
                byte glowAlpha = includeLimb ? (byte)110 : (byte)38;
                var glowBrush = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
                glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(glowAlpha, glowColor.R, glowColor.G, glowColor.B), 0.83));
                glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, glowColor.R, glowColor.G, glowColor.B), 1.0));
                dc.DrawEllipse(glowBrush, null, new Point(cx, cy), sphereR * 1.2, sphereR * 1.2);
            }

            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        // ==================== Terrain bodies (High Metal Content first) ====================
        // The "High Metal Content Render Concept" mockup — real impact craters (soft bowl
        // gradients, sparse/scattered not confetti), glowing fissures gated on the body's own
        // real Volcanism field, surface tint from its own real Materials list, a tidal-lock
        // terminator when TidalLock is true, and a hot/cold airless-limb shimmer driven by real
        // SurfaceTemperature, and real rings when the body has them (added later — see
        // RenderTerrainScene's own ring back-pass/front-sliver). No clouds, no cross-fade
        // animation — this family is a single static bake per body.
        public static bool IsTerrainFamily(string? iconCode) =>
            iconCode == "HMC" || iconCode == "ICY" || iconCode == "RBD" || iconCode == "RIB" || iconCode == "WTR" || iconCode == "MRB" || iconCode == "ELW" || iconCode == "AMW";

        // systemPopulation gates Earthlike city lights (only an inhabited system would show
        // any) — it's real per-SYSTEM data, not on the body's own BodyScanDetail, so it comes
        // in as its own parameter rather than living on `detail`.
        public static BitmapSource GetTerrainSceneFrame(BodyScanDetail detail, string iconCode, int width = 620, int height = 460, long systemPopulation = 0, bool shaderRings = false)
        {
            var key = detail.BodyName + "|terrain|" + iconCode + "|" + width + "x" + height + "|" + (systemPopulation > 0 ? "pop" : "nopop") + (shaderRings ? "|sr" : "");
            if (!_cache.TryGetValue(key, out var bmp)) { bmp = RenderTerrainScene(detail, iconCode, width, height, systemPopulation, shaderRings); _cache[key] = bmp; }
            return bmp;
        }

        // Real per-material tint — same convention as the mockup's own 5-material list, plus
        // the rest of the common rocky/HMC material set so anything a real scan reports has a
        // sensible color rather than falling through to one generic default every time.
        // Small RGB<->HSL pair used only to widen HMC's base-tone variety (see isHmc below) —
        // real report + screenshot: HMC bodies rendered in a narrow band of muddy brown/grey
        // (every real material's own fixed tint color happens to sit there), when real HMC
        // screenshots range from vivid Mars-like red/orange through to blue-grey, almost
        // Earthlike-looking. Rotating hue/boosting saturation in HSL space (not just lerping
        // toward a fixed color) is what actually reaches those other families while still
        // starting from the body's own real dominant material.
        private static (double h, double s, double l) RgbToHsl(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double l = (max + min) / 2, h = 0, s = 0;
            if (max != min)
            {
                double d = max - min;
                s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
                if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
                else if (max == g) h = (b - r) / d + 2;
                else h = (r - g) / d + 4;
                h *= 60;
            }
            return (h, s, l);
        }
        private static Color HslToRgb(double h, double s, double l)
        {
            h = ((h % 360) + 360) % 360;
            if (s <= 0) { byte v = (byte)Math.Round(l * 255); return Color.FromRgb(v, v, v); }
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            double p = 2 * l - q;
            double Hue(double t)
            {
                t = ((t % 360) + 360) % 360;
                if (t < 60) return p + (q - p) * t / 60;
                if (t < 180) return q;
                if (t < 240) return p + (q - p) * (240 - t) / 60;
                return p;
            }
            byte R = (byte)Math.Round(Math.Clamp(Hue(h + 120), 0, 1) * 255);
            byte G = (byte)Math.Round(Math.Clamp(Hue(h), 0, 1) * 255);
            byte B = (byte)Math.Round(Math.Clamp(Hue(h - 120), 0, 1) * 255);
            return Color.FromRgb(R, G, B);
        }

        private static Color GetMaterialTintColor(string material) => material.ToLowerInvariant() switch
        {
            "iron"        => Color.FromRgb(0x8a, 0x4a, 0x34),
            "nickel"      => Color.FromRgb(0x6d, 0x65, 0x60),
            "sulphur"     => Color.FromRgb(0xc9, 0xa2, 0x4a),
            "carbon"      => Color.FromRgb(0x2a, 0x21, 0x1c),
            "chromium"    => Color.FromRgb(0x9c, 0x7a, 0x5c),
            "phosphorus"  => Color.FromRgb(0xb8, 0xa8, 0x88),
            "manganese"   => Color.FromRgb(0x8a, 0x78, 0x68),
            "zinc"        => Color.FromRgb(0x9a, 0xa0, 0xa0),
            "arsenic"     => Color.FromRgb(0x8a, 0x9a, 0x6a),
            "germanium"   => Color.FromRgb(0x7a, 0x8a, 0x9a),
            "vanadium"    => Color.FromRgb(0x6a, 0x7a, 0x8a),
            "zirconium"   => Color.FromRgb(0xa8, 0x98, 0x78),
            "cadmium"     => Color.FromRgb(0xc9, 0xa8, 0x78),
            "mercury"     => Color.FromRgb(0xb8, 0xb8, 0xc0),
            "molybdenum"  => Color.FromRgb(0x7a, 0x6a, 0x5a),
            "niobium"     => Color.FromRgb(0x8a, 0x7a, 0x6a),
            "tin"         => Color.FromRgb(0xb0, 0xa8, 0x98),
            "tungsten"    => Color.FromRgb(0x5a, 0x50, 0x48),
            "antimony"    => Color.FromRgb(0x9a, 0x8a, 0x7a),
            "polonium"    => Color.FromRgb(0xb0, 0x4a, 0x3a),
            "ruthenium"   => Color.FromRgb(0x7a, 0x7a, 0x8a),
            "selenium"    => Color.FromRgb(0xb8, 0x98, 0x5a),
            "technetium"  => Color.FromRgb(0x6a, 0x5a, 0x7a),
            "tellurium"   => Color.FromRgb(0x9a, 0x8a, 0x9a),
            "yttrium"     => Color.FromRgb(0x8a, 0xb0, 0xa0),
            _             => Color.FromRgb(0x8a, 0x52, 0x36), // neutral rust/ochre default
        };

        // Same "3 offset radial gradients" trick as the mockup — a cheap fake for an irregular,
        // non-circular surface patch instead of one perfectly round gradient, which read as
        // airbrushed against real in-game screenshots.
        private static void DrawSurfaceBlob(DrawingContext dc, double px, double py, double baseR, Color color, double alphaFrac, double seedBase)
        {
            byte a = (byte)Math.Clamp(alphaFrac * 255, 0, 255);
            for (int k = 0; k < 3; k++)
            {
                double offAng = Seeded(seedBase + k * 17) * Math.PI * 2;
                double offDist = baseR * 0.35 * Seeded(seedBase + k * 23);
                double rr = baseR * (0.6 + Seeded(seedBase + k * 29) * 0.6);
                double gx = px + Math.Cos(offAng) * offDist, gy = py + Math.Sin(offAng) * offDist;
                var g = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
                g.GradientStops.Add(new GradientStop(Color.FromArgb(a, color.R, color.G, color.B), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0));
                dc.DrawEllipse(g, null, new Point(gx, gy), rr, rr);
            }
        }

        // count/sizeMul default to the original fixed values — every existing call site (the
        // System Scan thumb included) is unaffected unless it explicitly passes something else.
        private static void DrawGrain(DrawingContext dc, double cx, double cy, double R, double seedBase, int count = 1400, double sizeMul = 1.0)
        {
            for (int i = 0; i < count; i++)
            {
                double ang = Seeded(seedBase + i * 2.7 + 71) * Math.PI * 2;
                double dist = Math.Sqrt(Seeded(seedBase + i * 4.3 + 71)) * R; // sqrt so specks distribute evenly by area
                double x = cx + Math.Cos(ang) * dist, y = cy + Math.Sin(ang) * dist;
                bool light = Seeded(seedBase + i * 6.1 + 71) > 0.5;
                var color = light ? Color.FromArgb(13, 255, 255, 255) : Color.FromArgb(15, 0, 0, 0);
                double s = (0.6 + Seeded(seedBase + i * 8.3 + 71) * 1.1) * sizeMul;
                dc.DrawEllipse(new SolidColorBrush(color), null, new Point(x, y), s, s);
            }
        }

        private static void DrawCrater(DrawingContext dc, double x, double y, double r)
        {
            var bowl = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
            bowl.GradientStops.Add(new GradientStop(Color.FromArgb(128, 15, 8, 6), 0.0));
            bowl.GradientStops.Add(new GradientStop(Color.FromArgb(46, 15, 8, 6), 0.7));
            bowl.GradientStops.Add(new GradientStop(Color.FromArgb(0, 15, 8, 6), 1.0));
            dc.DrawEllipse(bowl, null, new Point(x, y), r, r);
        }

        // Sparse, seeded-per-body scatter (2 large basins + 8 small) instead of the mockup's
        // fixed hand-placed list — every body gets its own distinct but deterministic crater
        // layout, the same "seeded per body" convention as the gas-giant cloud phase.
        //
        // Two real bugs fixed here: (1) `Seeded() * maxDist` is a naive polar sample — a
        // uniform radius draw puts disproportionately MORE points per unit area near the
        // center than near the edge (the same reason DrawGrain already takes a sqrt of its own
        // radius draw; craters never got that same correction). (2) maxDist itself topped out
        // at 0.4R/0.65R, so craters could never reach the visible edge at all, let alone past
        // it. Both together made every body's craters look centrally clumped no matter how the
        // angle/seed varied.
        //
        // Per-body "personality" on top of that fix: some worlds keep craters loosely
        // clustered around one or two impact-heavy regions, others scatter them uniformly
        // across the whole disc (edge and slightly past it — naturally clipped by the sphere's
        // own silhouette, same foreshortening a real limb crater would show) — varied by a
        // per-body seed roll instead of every body getting the same distribution shape.
        private static List<(double x, double y, double r)> BuildCraters(double seedBase)
        {
            double clusterRoll = Seeded(seedBase + 500);
            int clusterCount = clusterRoll > 0.72 ? 2 : clusterRoll > 0.4 ? 1 : 0; // 0 = fully scattered, no clustering
            var clusters = new List<(double x, double y)>();
            for (int i = 0; i < clusterCount; i++)
            {
                double cAng = Seeded(seedBase + 600 + i * 41.3) * Math.PI * 2;
                double cDist = Math.Sqrt(Seeded(seedBase + 600 + i * 23.7)) * 0.7; // uniform-by-area, kept mostly on-disc
                clusters.Add((Math.Cos(cAng) * cDist, Math.Sin(cAng) * cDist));
            }

            (double x, double y) PlaceOne(double sb, double maxDist)
            {
                if (clusters.Count > 0 && Seeded(sb + 3) < 0.75) // most (not all) craters follow the cluster pull
                {
                    var c = clusters[(int)(Seeded(sb + 7) * clusters.Count) % clusters.Count];
                    double ang = Seeded(sb + 11) * Math.PI * 2;
                    // sum of two uniforms for a softer, more natural falloff than a flat disc
                    double spread = (Seeded(sb + 13) + Seeded(sb + 17)) * 0.5 * 0.35;
                    return (c.x + Math.Cos(ang) * spread, c.y + Math.Sin(ang) * spread);
                }
                double freeAng = Seeded(sb + 19) * Math.PI * 2;
                double freeDist = Math.Sqrt(Seeded(sb + 23)) * maxDist; // uniform-by-area across the WHOLE disc
                return (Math.Cos(freeAng) * freeDist, Math.Sin(freeAng) * freeDist);
            }

            var list = new List<(double x, double y, double r)>();
            for (int i = 0; i < 2; i++)
            {
                var (x, y) = PlaceOne(seedBase + i * 11.3, 1.05); // large basins can reach just past the limb
                double r = 0.22 + Seeded(seedBase + i * 3.7) * 0.10;
                list.Add((x, y, r));
            }
            for (int i = 0; i < 8; i++)
            {
                var (x, y) = PlaceOne(seedBase + 100 + i * 9.7, 1.15); // small craters range further past the edge
                double r = 0.05 + Seeded(seedBase + 100 + i * 2.9) * 0.08;
                list.Add((x, y, r));
            }
            return list;
        }

        // Ports the mockup's branching crack-walk almost verbatim — a long, mostly-consistent
        // sweep with a slow curve (not a jagged zigzag), occasionally forking a shorter child
        // branch. Points are relative to the sphere's own center; the caller offsets by cx/cy.
        // trunkCount defaults to 2 (HMC's own "minor volcanism" case) — Rocky/Rocky Ice's
        // "major" volcanism case uses 3, per the locked mockup's own more-fissures rule.
        private static List<(List<Point> pts, int depth)> BuildFissures(double R, double seedBase, int trunkCount = 2)
        {
            var result = new List<(List<Point> pts, int depth)>();

            void BuildCrack(double x0, double y0, double angle0, double len, double sb, int depth)
            {
                var pts = new List<Point> { new Point(x0, y0) };
                double x = x0, y = y0, angle = angle0;
                int steps = 16 + (int)(Seeded(sb) * 8);
                double stepLen = len / steps;
                for (int s = 0; s < steps; s++)
                {
                    angle += (Seeded(sb + s * 1.7) - 0.5) * 0.3;
                    x += Math.Cos(angle) * stepLen;
                    y += Math.Sin(angle) * stepLen;
                    pts.Add(new Point(x, y));
                    if (depth < 1 && Seeded(sb + s * 3.1 + 9) < 0.18)
                    {
                        double childAngle = angle + (Seeded(sb + s * 5) - 0.5) * 1.8;
                        BuildCrack(x, y, childAngle, len * 0.4, sb + s * 13 + 50, depth + 1);
                    }
                }
                result.Add((pts, depth));
            }

            for (int i = 0; i < trunkCount; i++)
            {
                double a0 = Seeded(seedBase + i * 31.7) * Math.PI * 2;
                double startR = R * 0.75; // start near the limb so the walk has room to cross the disc
                double x0 = Math.Cos(a0) * startR, y0 = Math.Sin(a0) * startR;
                double towardCenter = Math.Atan2(-y0, -x0) + (Seeded(seedBase + i * 9) - 0.5) * 0.6;
                BuildCrack(x0, y0, towardCenter, R * (1.5 + Seeded(seedBase + i * 7) * 0.5), seedBase + i * 97 + 1, 0);
            }
            return result;
        }

        // Real per-volcanism-type fissure tint for whatever's left after the caller has
        // already routed "metallic" to lava pools and "magma"/"rocky" to the flow-network
        // terrain stain (both confirmed against real screenshots to look nothing like a
        // glowing fissure line) — water-ice volcanism reads cool pale cyan, silicate vapor
        // reads pale lavender-grey, matching the locked Rocky/Rocky-Ice mockup's own colors.
        private static Color GetFissureColor(string volcanism)
        {
            var v = volcanism.ToLowerInvariant();
            if (v.Contains("water")) return Color.FromRgb(0x7f, 0xd9, 0xd9);
            if (v.Contains("silicate")) return Color.FromRgb(0xc9, 0xa8, 0xd9);
            if (v.Contains("nitrogen") || v.Contains("ammonia") || v.Contains("methane")) return Color.FromRgb(0xa8, 0xc8, 0xe8);
            return Color.FromRgb(0xff, 0x7a, 0x3d); // default — HMC's original warm-amber glow
        }

        private static void DrawFissure(DrawingContext dc, double cx, double cy, List<Point> pts, int depth, Color glow)
        {
            if (pts.Count < 2) return;
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(new Point(cx + pts[0].X, cy + pts[0].Y), false, false);
                gc.PolyLineTo(pts.Skip(1).Select(p => new Point(cx + p.X, cy + p.Y)).ToList(), true, false);
            }
            // Single clean core line, no fake multi-pass glow — checked against a real
            // in-game screenshot, which showed the old "3 progressively wider, fainter passes"
            // approximation as a stack of hard-edged concentric bands ("sharp pencil lines"),
            // not an actual soft glow. RenderTerrainScene now wraps the whole fissure layer in
            // a real Gaussian BlurEffect instead (the same technique the signal badges already
            // use), which is what actually produces a soft glow; brighter core opacity here
            // since that real blur will spread/dim it, unlike the old fake approach.
            double coreWidth = depth == 0 ? 2.6 : 1.8;
            double coreOpacity = depth == 0 ? 0.8 : 0.55;
            var corePen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(coreOpacity * 255), glow.R, glow.G, glow.B)), coreWidth)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(null, corePen, geo);
        }

        // Real Gaussian blur for a layer drawn via `draw` — WPF's DrawingContext/Pen has no
        // per-stroke blur of its own (the fake "several progressively wider, fainter passes"
        // approximation this replaced just stacked hard-edged concentric bands, which is
        // exactly what read as "sharp pencil lines" against a real screenshot). BlurEffect only
        // applies during a UIElement's own render pass, not a bare DrawingVisual, so this bakes
        // the sharp content to its own bitmap first, wraps it in an Image with the effect
        // applied, then re-renders THAT — the same technique the signal badges already use for
        // their glow rim, just applied to a whole layer instead of one shape.
        private static BitmapSource RenderBlurredLayer(int width, int height, Action<DrawingContext> draw, double blurRadius)
        {
            var sharpVisual = new DrawingVisual();
            using (var dc = sharpVisual.RenderOpen())
                draw(dc);
            var sharpBmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            sharpBmp.Render(sharpVisual);
            sharpBmp.Freeze();

            var img = new Image
            {
                Source = sharpBmp, Width = width, Height = height,
                Effect = new BlurEffect { Radius = blurRadius, KernelType = KernelType.Gaussian },
            };
            img.Measure(new Size(width, height));
            img.Arrange(new Rect(0, 0, width, height));

            var blurredBmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            blurredBmp.Render(img);
            blurredBmp.Freeze();
            return blurredBmp;
        }

        // Real Metal Rich bodies (checked against an actual in-game screenshot) don't show
        // "metallic magma" as long glowing fissure lines at all — they show small, isolated
        // glowing red-orange lava pools scattered across the surface, sitting in a dense fine
        // dark crack web rather than a couple of long branching cracks. Used only when the
        // real Volcanism text says "metallic" specifically; other magma/geyser types keep the
        // existing branching-fissure look until a real screenshot says otherwise for them too.
        private static List<(double x, double y, double r)> BuildLavaPools(double seedBase, int count)
        {
            var list = new List<(double x, double y, double r)>();
            for (int i = 0; i < count; i++)
            {
                double ang = Seeded(seedBase + i * 17.3 + 700) * Math.PI * 2;
                double dist = Math.Sqrt(Seeded(seedBase + i * 9.7 + 700)) * 0.85; // uniform-by-area
                double r = 0.035 + Seeded(seedBase + i * 5.3 + 700) * 0.05;
                list.Add((Math.Cos(ang) * dist, Math.Sin(ang) * dist, r));
            }
            return list;
        }

        private static void DrawLavaPool(DrawingContext dc, double x, double y, double r)
        {
            // Bright near-white-hot core cooling to deep red-orange, fading to transparent —
            // matches the real screenshot's look far better than a paler "metallic" tint would.
            var g = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
            g.GradientStops.Add(new GradientStop(Color.FromRgb(0xff, 0xdc, 0xb0), 0.0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(230, 0xd8, 0x2a, 0x12), 0.4));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0xd8, 0x2a, 0x12), 1.0));
            dc.DrawEllipse(g, null, new Point(x, y), r, r);
        }

        // Real "rocky magma" volcanism (checked against an actual in-game screenshot) isn't a
        // couple of long independent glowing fissure lines OR isolated glowing pools either —
        // it's a dense, dendritic network of rust-orange flow-staining channels, all radiating
        // outward from one or two volcanic vents, covering much of the surface. The prominent
        // "starburst" a real screenshot showed at one vent is this same radiating-branch
        // pattern, not an impact crater (major volcanism still correctly suppresses those).
        // Unlike the fissure/pool layers, this reads as solidified colored TERRAIN, not
        // actively glowing lava — moderate opacity, blended in with only a light blur, no glow.
        private static List<(List<Point> pts, int depth)> BuildLavaFlowNetwork(double R, double seedBase, int ventCount, int branchesPerVent)
        {
            var result = new List<(List<Point> pts, int depth)>();

            void BuildBranch(double x0, double y0, double angle0, double len, double sb, int depth)
            {
                var pts = new List<Point> { new Point(x0, y0) };
                double x = x0, y = y0, angle = angle0;
                int steps = 10 + (int)(Seeded(sb) * 6);
                double stepLen = len / steps;
                for (int s = 0; s < steps; s++)
                {
                    angle += (Seeded(sb + s * 1.7) - 0.5) * 0.5;
                    x += Math.Cos(angle) * stepLen;
                    y += Math.Sin(angle) * stepLen;
                    pts.Add(new Point(x, y));
                    if (depth < 2 && Seeded(sb + s * 3.1 + 9) < 0.28)
                    {
                        double childAngle = angle + (Seeded(sb + s * 5) - 0.5) * 2.0;
                        BuildBranch(x, y, childAngle, len * 0.55, sb + s * 13 + 50, depth + 1);
                    }
                }
                result.Add((pts, depth));
            }

            for (int v = 0; v < ventCount; v++)
            {
                double ventAng = Seeded(seedBase + v * 53.1 + 300) * Math.PI * 2;
                double ventDist = Math.Sqrt(Seeded(seedBase + v * 29.3 + 300)) * 0.35 * R; // vents skew toward center, not the limb
                double vx = Math.Cos(ventAng) * ventDist, vy = Math.Sin(ventAng) * ventDist;
                for (int b = 0; b < branchesPerVent; b++)
                {
                    double dirAngle = Seeded(seedBase + v * 977 + b * 31.7 + 300) * Math.PI * 2;
                    double len = R * (0.55 + Seeded(seedBase + v * 977 + b * 7 + 300) * 0.75);
                    BuildBranch(vx, vy, dirAngle, len, seedBase + v * 977 + b * 131 + 301, 0);
                }
            }
            return result;
        }

        private static void DrawLavaFlowChannel(DrawingContext dc, double cx, double cy, List<Point> pts, int depth, Color color)
        {
            if (pts.Count < 2) return;
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(new Point(cx + pts[0].X, cy + pts[0].Y), false, false);
                gc.PolyLineTo(pts.Skip(1).Select(p => new Point(cx + p.X, cy + p.Y)).ToList(), true, false);
            }
            double width = depth == 0 ? 5.0 : depth == 1 ? 3.0 : 1.8;
            double opacity = depth == 0 ? 0.5 : depth == 1 ? 0.36 : 0.24;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), color.R, color.G, color.B)), width)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(null, pen, geo);
        }

        // Fine dark crack-vein texture — many short scattered segments approximating the real
        // dry-lakebed weathering visible across a whole Metal Rich surface, not just the
        // stippled grain every other body in this family already has.
        private static void DrawCrackWeb(DrawingContext dc, double cx, double cy, double R, double seedBase)
        {
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(90, 20, 14, 10)), 1.0);
            for (int i = 0; i < 220; i++)
            {
                double ang = Seeded(seedBase + i * 2.3 + 500) * Math.PI * 2;
                double dist = Math.Sqrt(Seeded(seedBase + i * 4.1 + 500)) * R * 0.96;
                double x = cx + Math.Cos(ang) * dist, y = cy + Math.Sin(ang) * dist;
                double segAngle = Seeded(seedBase + i * 6.7 + 500) * Math.PI * 2;
                double segLen = R * (0.05 + Seeded(seedBase + i * 8.3 + 500) * 0.09);
                dc.DrawLine(pen, new Point(x, y), new Point(x + Math.Cos(segAngle) * segLen, y + Math.Sin(segAngle) * segLen));
            }
        }

        // Real volcanism intensity, not just presence/absence — reconciles the two locked
        // mockups: HMC's own example had "minor" volcanism and showed BOTH craters AND a few
        // fissures (partial resurfacing); the Rocky/Rocky-Ice "major" examples show NO craters
        // at all, just more/brighter fissures (full resurfacing erases old impacts). None means
        // craters only, no fissures.
        private enum VolcanismLevel { None, Minor, Major }
        private static VolcanismLevel ClassifyVolcanism(string volcanism)
        {
            if (string.IsNullOrWhiteSpace(volcanism) || volcanism.Equals("No volcanism", StringComparison.OrdinalIgnoreCase))
                return VolcanismLevel.None;
            return volcanism.Contains("major", StringComparison.OrdinalIgnoreCase) ? VolcanismLevel.Major : VolcanismLevel.Minor;
        }

        // Base tone fallback for a non-landable body (no Materials list at all — real per the
        // Rocky/Rocky-Ice mockup's own note: atmosphere-bearing bodies of this class usually
        // land as non-landable). Blends representative rock/metal/ice tones by this body's own
        // real Composition split instead of guessing a single fixed color.
        private static Color GetCompositionBaseColor(BodyScanDetail detail)
        {
            double rock = detail.RockComposition, metal = detail.MetalComposition, ice = detail.IceComposition;
            double total = rock + metal + ice;
            if (total <= 0) return Color.FromRgb(0x8a, 0x52, 0x36); // no composition data at all — same neutral rust/ochre default
            var rockC = Color.FromRgb(0xa8, 0x94, 0x78);
            var metalC = Color.FromRgb(0x6d, 0x65, 0x60);
            var iceC = Color.FromRgb(0xcd, 0xc6, 0xbb);
            byte Blend(byte r, byte m, byte i) => (byte)Math.Clamp((r * rock + m * metal + i * ice) / total, 0, 255);
            return Color.FromRgb(Blend(rockC.R, metalC.R, iceC.R), Blend(rockC.G, metalC.G, iceC.G), Blend(rockC.B, metalC.B, iceC.B));
        }

        // Real materials are rarely dominated by just the single top one — checked against a
        // real Icy body's screenshot: its top material was sulphur (23.3%, a warm gold) alone,
        // which rendered nowhere near the actual dark reddish-brown look, but its next two
        // (carbon 19.6%, near-black; iron 16.1%, rust-brown) are nearly as prevalent and pull
        // the real composite color much darker/muddier than sulphur alone suggests. Weighted
        // blend of the top 3 by their own real %, not a winner-take-all pick.
        private static Color GetBlendedMaterialColor(List<(string Name, double Percent)> materials, int topN = 3)
        {
            var top = materials.Take(topN).ToList();
            double total = top.Sum(m => m.Percent);
            if (total <= 0) return GetMaterialTintColor(materials.Count > 0 ? materials[0].Name : "");
            double r = 0, g = 0, b = 0;
            foreach (var (name, pct) in top)
            {
                var c = GetMaterialTintColor(name);
                r += c.R * pct; g += c.G * pct; b += c.B * pct;
            }
            return Color.FromRgb((byte)Math.Clamp(r / total, 0, 255), (byte)Math.Clamp(g / total, 0, 255), (byte)Math.Clamp(b / total, 0, 255));
        }

        // Icy body base tone — every body was rendering the exact same fixed pale grey-white
        // regardless of its own real makeup, which is exactly the "they all seem white" gap:
        // real icy moons range from near-white through grey to blue depending on composition.
        // Blends the same real Ice/Rock/Metal split as GetCompositionBaseColor, but with an
        // icy-appropriate ramp (pale blue-white ice, neutral warm-grey rock, cool slate metal),
        // then applies a small seeded hue nudge — toward blue, toward neutral grey, or left
        // alone — so two bodies with near-identical composition percentages still don't render
        // as visually identical worlds.
        private static Color GetIcyBaseColor(BodyScanDetail detail, double seedBase)
        {
            double ice = detail.IceComposition, rock = detail.RockComposition, metal = detail.MetalComposition;
            double total = ice + rock + metal;
            var iceC = Color.FromRgb(0xd8, 0xe2, 0xe6);
            var rockC = Color.FromRgb(0xa8, 0x98, 0x80);
            var metalC = Color.FromRgb(0x78, 0x82, 0x8a);
            Color blended;
            if (total > 0)
            {
                byte Blend(byte i0, byte r0, byte m0) => (byte)Math.Clamp((i0 * ice + r0 * rock + m0 * metal) / total, 0, 255);
                blended = Color.FromRgb(Blend(iceC.R, rockC.R, metalC.R), Blend(iceC.G, rockC.G, metalC.G), Blend(iceC.B, rockC.B, metalC.B));
            }
            else
            {
                blended = iceC; // no composition data at all — pure ice tone
            }

            double hueRoll = Seeded(seedBase + 800);
            if (hueRoll < 0.33)
            {
                // Cool blue nudge.
                blended = Color.FromRgb((byte)(blended.R * 0.94), blended.G, (byte)Math.Min(255, blended.B * 1.08));
            }
            else if (hueRoll < 0.66)
            {
                // Neutral grey nudge — desaturate slightly toward mid grey.
                byte avg = (byte)((blended.R + blended.G + blended.B) / 3);
                blended = Color.FromRgb((byte)((blended.R + avg) / 2), (byte)((blended.G + avg) / 2), (byte)((blended.B + avg) / 2));
            }
            // else: leave as-is — the composition blend alone already covers this third case.
            return blended;
        }

        // Wind-constrained haze dabs — same technique as the water-world clouds this app's
        // mockup phase already locked: stretched/rotated soft ellipses along one shared wind
        // direction, so the layer reads as one atmosphere instead of random overlapping
        // streaks. Static (no drift animation) — this scene is a single bake, not cross-faded
        // like the gas-giant clouds.
        private static List<(double x, double y, double r, double stretch, double rot)> BuildHaze(double seedBase, double windAngle, int count)
        {
            var list = new List<(double, double, double, double, double)>();
            for (int i = 0; i < count; i++)
            {
                double x = (Seeded(seedBase + i * 7.1) - 0.5) * 1.7;
                double y = (Seeded(seedBase + i * 11.3) - 0.5) * 1.5;
                double r = 0.22 + Seeded(seedBase + i * 3.7) * 0.32;
                double stretch = 1.3 + Seeded(seedBase + i * 41) * 1.5;
                double rot = windAngle + (Seeded(seedBase + i * 47) - 0.5) * 0.5;
                list.Add((x, y, r, stretch, rot));
            }
            return list;
        }

        private static void DrawHazeDab(DrawingContext dc, double gx, double gy, double rr, double stretch, double rotRad, Color color, double alphaMul = 1.0)
        {
            dc.PushTransform(new RotateTransform(rotRad * 180 / Math.PI, gx, gy));
            var g = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(200 * alphaMul), color.R, color.G, color.B), 0.0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(64 * alphaMul), color.R, color.G, color.B), 0.6));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0));
            dc.DrawEllipse(g, null, new Point(gx, gy), rr * stretch, rr / stretch);
            dc.Pop();
        }

        // A storm cyclone — a bright core plus several progressively smaller, fainter dabs
        // trailing outward along a logarithmic-spiral arc, all built from the SAME dab technique
        // as the scattered cloud cover rather than one clean mathematical spiral curve. A
        // previous attempt at a storm feature used exactly that (a single smooth parametric
        // spiral) tied to Volcanism, and it read as too artificial — pulled after review. This
        // is a different mechanism entirely: real, driven by Surface Pressure (weather, not
        // geology), and built from an organic cluster of soft dabs so it blends into the
        // existing cloud cover instead of looking like a decorative sticker on top of it.
        private static List<(double x, double y, double r, double stretch, double rot, double alphaMul)> BuildStormSwirl(
            double cx0, double cy0, double baseR, double seedBase)
        {
            var list = new List<(double, double, double, double, double, double)>
            {
                (cx0, cy0, baseR * 0.24, 1.0, 0.0, 1.0), // bright core
            };
            int armPoints = 6 + (int)(Seeded(seedBase + 5) * 4);
            double angle0 = Seeded(seedBase + 1) * Math.PI * 2;
            double spiralTightness = 2.2 + Seeded(seedBase + 2) * 1.5;
            bool clockwise = Seeded(seedBase + 3) < 0.5;
            for (int i = 0; i < armPoints; i++)
            {
                double t = (i + 1) / (double)armPoints;
                double ang = angle0 + t * spiralTightness * Math.PI * (clockwise ? 1 : -1);
                double dist = baseR * (0.35 + t * 1.15);
                double x = cx0 + Math.Cos(ang) * dist;
                double y = cy0 + Math.Sin(ang) * dist;
                double r = Math.Max(baseR * 0.05, baseR * (0.17 - t * 0.09) + Seeded(seedBase + 10 + i * 3) * baseR * 0.04);
                double stretch = 1.3 + Seeded(seedBase + 20 + i * 3) * 0.9;
                double rot = ang + Math.PI / 2; // tangent to the spiral, so each dab elongates along the arm
                double alphaMul = Math.Max(0.3, 1.0 - t * 0.65);
                list.Add((x, y, r, stretch, rot, alphaMul));
            }
            return list;
        }

        // Icy body's "linea" fracture network — visually similar walk to HMC's fissures but a
        // structurally distinct feature: always drawn (not gated on Volcanism), no glow, more
        // numerous/finer trunks (7, not 2) and one deeper branch level (real icy moons like
        // Europa show a genuinely branching network, not a couple of long single cracks).
        private static List<(List<Point> pts, int depth)> BuildIcyCrackNetwork(double R, double seedBase)
        {
            var result = new List<(List<Point> pts, int depth)>();

            void BuildCrack(double x0, double y0, double angle0, double len, double sb, int depth)
            {
                var pts = new List<Point> { new Point(x0, y0) };
                double x = x0, y = y0, angle = angle0;
                int steps = 10 + (int)(Seeded(sb) * 8);
                double stepLen = len / steps;
                for (int s = 0; s < steps; s++)
                {
                    angle += (Seeded(sb + s * 1.7) - 0.5) * 0.55;
                    x += Math.Cos(angle) * stepLen;
                    y += Math.Sin(angle) * stepLen;
                    pts.Add(new Point(x, y));
                    if (depth < 2 && Seeded(sb + s * 3.1 + 9) < 0.22)
                    {
                        double childAngle = angle + (Seeded(sb + s * 5) - 0.5) * 1.8;
                        BuildCrack(x, y, childAngle, len * 0.45, sb + s * 13 + 50, depth + 1);
                    }
                }
                result.Add((pts, depth));
            }

            for (int i = 0; i < 7; i++)
            {
                double a0 = Seeded(seedBase + i * 31.7) * Math.PI * 2;
                double startR = Seeded(seedBase + i * 17.3) * R * 0.7;
                double x0 = Math.Cos(a0) * startR, y0 = Math.Sin(a0) * startR;
                double dirAngle = Seeded(seedBase + i * 41.1) * Math.PI * 2;
                double len = R * (0.8 + Seeded(seedBase + i * 7) * 0.6);
                BuildCrack(x0, y0, dirAngle, len, seedBase + i * 97 + 1, 0);
            }
            return result;
        }

        // Real icy-moon fracture networks don't all read the same color — Europa's lineae are
        // a warm tan/rust, Enceladus's "tiger stripes" are a cool blue, other moons show a
        // greenish frost tint — but every body was rendering the identical fixed tan before.
        // Picked once per body (seeded), not per crack, so a body's whole network reads as one
        // coherent feature rather than a mix of random colors.
        private static Color GetIcyCrackColor(double seedBase)
        {
            var palette = new[]
            {
                Color.FromRgb(0x96, 0x6e, 0x50), // warm tan/rust (Europa-style)
                Color.FromRgb(0x5a, 0x8f, 0xa8), // cool blue (Enceladus tiger-stripe style)
                Color.FromRgb(0x6a, 0x9a, 0x7a), // pale green (frost/tholin tint)
                Color.FromRgb(0x7a, 0x7a, 0xa0), // cool violet-grey
            };
            int idx = (int)(Seeded(seedBase + 900) * palette.Length) % palette.Length;
            return palette[idx];
        }

        private static void DrawIcyCrack(DrawingContext dc, double cx, double cy, List<Point> pts, int depth, Color color)
        {
            if (pts.Count < 2) return;
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(new Point(cx + pts[0].X, cy + pts[0].Y), false, false);
                gc.PolyLineTo(pts.Skip(1).Select(p => new Point(cx + p.X, cy + p.Y)).ToList(), true, false);
            }
            double opacity = depth == 0 ? 0.4 : 0.22;
            double width = depth == 0 ? 1.4 : 0.8;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), color.R, color.G, color.B)), width)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(null, pen, geo);
        }

        // Sphere center/radius for the terrain scene — a pure function of the box size (no
        // per-body ring rescaling like the gas-giant family needs). Exposed publicly so
        // MainWindow can anchor badges to the sphere's own actual edge instead of a fixed
        // offset from the scene box's corner, which only ever lined up by coincidence and fell
        // apart for a body type whose sphere doesn't fill nearly as much of its box as the
        // gas-giant scene's does.
        // detail is optional (existing callers that never deal with rings pass nothing, get the
        // old unshrunk behavior exactly as before) — pass it whenever the caller can, so a
        // ringed body's sphere shrinks consistently for EVERYONE who asks about its geometry,
        // not just internally inside RenderTerrainScene. This has to live HERE (not as a local
        // variable only inside RenderTerrainScene) because badge placement elsewhere
        // (MainWindow's Planet tab and Deorbit view) calls this same method separately to anchor
        // itself to the sphere's real edge — if only the internal render shrank, badges would
        // float outside the now-smaller visible sphere instead of sitting on it.
        //
        // Went through a couple of tuning passes here (real screenshots each time): first tried
        // a modest 0.85x shrink of this family's own 0.34 fraction with a family-specific ring
        // range, which wasn't nearly enough gap/reach compared to a real in-game ringed world;
        // then tried widening the render canvas itself for extra ring headroom. Both were solving
        // the wrong problem — direct feedback settled it: a ringed gas giant ALREADY looks right
        // at the exact same square canvas size this family already shares with it (MainWindow's
        // Planet tab renders both at the same 370x420), so canvas shape was never the issue.
        // Simplest fix, and the one that's actually correct: when a terrain body has rings, just
        // use the gas giant's own sphere fraction (0.23) and ring math outright instead of
        // maintaining a second, separately-tuned set of constants for this family.
        public static (double cx, double cy, double R) GetTerrainGeometry(int width, int height, BodyScanDetail? detail = null)
        {
            double cx = width / 2.0, cy = height / 2.0 + height * 0.02;
            bool hasRings = detail != null && detail.Rings.Any(r => r.OuterRad > 0 && r.InnerRad > 0);
            // No rings competing for room here, so the sphere can take up much more of the box
            // than the gas-giant scene's own 0.23 — 0.34 matches the mockup's own R=170 on a
            // 640x500 (min 500) canvas. Ringed: literally the gas giant's own fraction, not a
            // family-specific shrink of this one — see the comment above.
            double R = Math.Min(width, height) * (hasRings ? 0.23 : 0.34);
            // A wide ring system (real: about 3 planet radii) shrinks the planet to give it room, as a ringed gas giant does, down to 0.155 of the scene; otherwise the ring was squeezed to about 2 radii.
            if (hasRings && detail!.Radius > 0)
            {
                double hi = detail.Rings.Where(r => r.OuterRad > 0 && r.InnerRad > 0).Max(r => r.OuterRad / detail.Radius);
                R = Math.Max(Math.Min(width, height) * 0.075, Math.Min(R, Math.Min(width, height) * 0.46 / hi));
            }
            return (cx, cy, R);
        }

        private static RenderTargetBitmap RenderTerrainScene(BodyScanDetail detail, string iconCode, int width, int height, long systemPopulation = 0, bool shaderRings = false)
        {
            // detail passed through here so a ringed body's R already comes back at the gas
            // giant's own sphere fraction (see GetTerrainGeometry's own comment) — everything
            // below that treats R as "the sphere's radius" (the clip circle, every
            // blob/crater/frost/grain placement) automatically draws a proportionally smaller
            // sphere with no other changes needed.
            var (cx, cy, R) = GetTerrainGeometry(width, height, detail);
            double seedBase = (Math.Abs(detail.BodyName.GetHashCode()) % 10000) * 0.01;

            var materials = detail.Materials.Count > 0
                ? detail.Materials.OrderByDescending(m => m.Percent).Take(5).ToList()
                : new List<(string Name, double Percent)>();

            // Real gap this fixed: this whole family never rendered rings at all, even when a
            // body genuinely had them (real report: a ringed High Metal Content world showed no
            // ring whatsoever). Same back-pass/front-sliver technique, and now literally the
            // SAME min/max ring-pixel formula, as the gas giant renderer (ComputeGeometry) —
            // R already reflects the gas giant's own 0.23 fraction when this body has rings (see
            // GetTerrainGeometry), so reusing its exact 1.4x/0.46x constants here produces the
            // same proportions a ringed gas giant already gets, rather than a separately-tuned
            // (and, per two rounds of real feedback, worse-looking) set of terrain-only numbers.
            double ringMinPx = R * 1.4;
            double ringMaxPx = Math.Min(width, height) * 0.46;
            var terrainRings = ComputeRingBands(detail, ringMinPx, ringMaxPx);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                if (!shaderRings) for (int i = 0; i < terrainRings.Count; i++)
                    DrawRingBandTextured(dc, cx, cy, terrainRings[i], RingTilt, RingSquash, seedBase, i, R);

                dc.PushClip(new EllipseGeometry(new Point(cx, cy), R, R));

                bool isIcy = iconCode == "ICY";
                bool isWaterWorld = iconCode == "WTR";
                bool isMetalRich = iconCode == "MRB";
                bool isEarthlike = iconCode == "ELW";
                bool isAmmonia = iconCode == "AMW";
                bool isHmc = iconCode == "HMC";

                // Base gradient. Icy bodies get a real, per-body varied tone now — blended from
                // this body's own Ice/Rock/Metal Composition (the mockup's fixed pale grey-white
                // was every icy body rendering identically, which is exactly what looked wrong:
                // real icy moons range from near-white through grey to blue depending on their
                // actual makeup) plus a small seeded hue nudge so even two bodies with similar
                // composition still read as individually distinct worlds. The real materials
                // still show up separately in the soft regional zones below, not here.
                // HMC keeps its own dominant-real-material tint (rust/ochre fallback with none).
                Color baseLight, baseMid, baseDark;
                if (isIcy)
                {
                    // Checked against a real 68.5%-ice body's screenshot: it rendered a DARK
                    // reddish-brown/grey base, not pale, because its real materials (sulphur
                    // 23.3%, carbon 19.6%, iron 16.1% — nearly evenly split, not one dominant
                    // winner) actually drive the visible color far more than a high ice
                    // fraction alone does. Landable icy bodies now prefer a real material blend
                    // first, same convention as every other body in this family — the
                    // composition-hue-nudge blend drops back to being the non-landable fallback
                    // only, not the default for every icy body regardless of data. Blending the
                    // top 3 (not just picking the single winner) matters here specifically:
                    // sulphur alone rendered a pale gold nowhere near the real dark look: its
                    // near-black carbon and rust-brown iron are nearly as prevalent and pull the
                    // real composite color much darker/muddier than sulphur alone suggests.
                    baseMid = materials.Count > 0 ? GetBlendedMaterialColor(materials) : GetIcyBaseColor(detail, seedBase);
                    baseLight = Color.FromRgb(
                        (byte)Math.Clamp(baseMid.R + (255 - baseMid.R) * 0.55, 0, 255),
                        (byte)Math.Clamp(baseMid.G + (255 - baseMid.G) * 0.55, 0, 255),
                        (byte)Math.Clamp(baseMid.B + (255 - baseMid.B) * 0.55, 0, 255));
                    // Gentler darken than the rust-toned bodies (0.45 vs 0.28) — an icy limb
                    // should stay pale grey-blue, not go near-black like a rocky terminator.
                    baseDark = Color.FromRgb(
                        (byte)(baseMid.R * 0.45), (byte)(baseMid.G * 0.45), (byte)(baseMid.B * 0.48));
                }
                else if (isWaterWorld)
                {
                    // Fixed ocean blue, matching the locked mockup — not composition/material
                    // tinted, since this is water, not rock. Cloud cover (below) is where this
                    // body's real data (Surface Pressure) actually drives the look.
                    baseLight = Color.FromRgb(0x6f, 0xb3, 0xd6);
                    baseMid   = Color.FromRgb(0x2f, 0x6f, 0x9e);
                    baseDark  = Color.FromRgb(0x0e, 0x2c, 0x48);
                }
                else if (isEarthlike)
                {
                    // Same real ocean blue as Water World — Earthlike bodies never carry a
                    // Materials list (never landable) and always show 0% real Ice composition,
                    // so there's no per-body data to blend a base tone from anyway; the
                    // continents (below) are where this body's own individuality shows up.
                    baseLight = Color.FromRgb(0x6f, 0xb3, 0xd6);
                    baseMid   = Color.FromRgb(0x2f, 0x6f, 0x9e);
                    baseDark  = Color.FromRgb(0x0e, 0x2c, 0x48);
                }
                else if (isAmmonia)
                {
                    // Locked mockup's own finding, confirmed against real scan data: Ammonia
                    // World is "the Earthlike concept, recolored" — same rock/metal-only
                    // composition (66.6%/33.4%, never landable, 0% ice, identical in kind to
                    // Earthlike's own numbers), same continents/cloud technique, just browns
                    // and dark reds ("dusty tan-brown deepening to dark red-brown") instead of
                    // blue ocean.
                    baseLight = Color.FromRgb(0xc9, 0x9a, 0x6e);
                    baseMid   = Color.FromRgb(0x8a, 0x52, 0x36);
                    baseDark  = Color.FromRgb(0x3a, 0x1e, 0x14);
                }
                else if (isMetalRich)
                {
                    // Fixed metallic-silver-with-warm-iron-undertone base, matching the locked
                    // mockup — NOT material-tinted like HMC's base. The real materials still
                    // show up in the surface blobs/patches below, same as every other body in
                    // this family; only the base sphere color itself stays fixed here.
                    baseLight = Color.FromRgb(0xe8, 0xdc, 0xcd);
                    baseMid   = Color.FromRgb(0x9a, 0x85, 0x70);
                    baseDark  = Color.FromRgb(0x24, 0x1d, 0x18);
                }
                else
                {
                    // Materials list when this body is landable (HMC's own convention); when
                    // it isn't — real for the Rocky/Rocky-Ice family, whose own mockup notes
                    // atmosphere-bearing bodies of this class usually land as non-landable — a
                    // blend of this body's real Ice/Rock/Metal Composition split instead.
                    baseMid = materials.Count > 0 ? GetMaterialTintColor(materials[0].Name) : GetCompositionBaseColor(detail);

                    // HMC-only: picks a target hue from a curated real-world palette instead of
                    // freely rotating the material tint's own hue. Real report + a reference
                    // strip of ~20 real HMC thumbnails: a blind ±75° rotation could start from a
                    // material tint that already sat in a green-ish band (e.g. yttrium ~160°,
                    // vanadium ~210°) and rotate into visible green/yellow-green — a hue that
                    // real HMC worlds never actually show (the reference strip is entirely red,
                    // rust, orange, tan, brown, grey, blue-grey, and muted mauve/purple). Each
                    // family below is a real color FROM that reference, picked by weighted seeded
                    // roll (red/rust/orange/brown most common, blue-grey and mauve rarer, matching
                    // how the reference strip actually skews warm) — not derived from the body's
                    // own material hue at all, so it can never land somewhere the reference never
                    // shows. Lightness still comes from the body's own material tint, so bodies
                    // keep some real per-material variation in how light/dark they read.
                    if (isHmc)
                    {
                        var (_, _, l) = RgbToHsl(baseMid);
                        var families = new (double hue, double satMin, double satMax, double weight)[]
                        {
                            (10,  0.35, 0.55, 3), // red/rust
                            (22,  0.40, 0.60, 3), // orange
                            (32,  0.30, 0.50, 3), // brown
                            (40,  0.20, 0.38, 2), // tan
                            (0,   0.00, 0.06, 2), // neutral grey (hue irrelevant at ~0 saturation)
                            (208, 0.12, 0.28, 1), // blue-grey
                            (288, 0.14, 0.30, 1), // muted mauve/purple
                        };
                        double totalWeight = families.Sum(f => f.weight);
                        double roll = Seeded(seedBase + 480) * totalWeight;
                        var pick = families[0];
                        foreach (var f in families) { if (roll < f.weight) { pick = f; break; } roll -= f.weight; }
                        double sat = pick.satMin + Seeded(seedBase + 481) * (pick.satMax - pick.satMin);
                        double lNudge = 0.85 + Seeded(seedBase + 482) * 0.3; // keep some per-body lightness spread
                        baseMid = HslToRgb(pick.hue, sat, Math.Clamp(l * lNudge, 0.15, 0.7));
                    }

                    baseLight = Color.FromRgb(
                        (byte)Math.Clamp(baseMid.R + (255 - baseMid.R) * 0.55, 0, 255),
                        (byte)Math.Clamp(baseMid.G + (255 - baseMid.G) * 0.55, 0, 255),
                        (byte)Math.Clamp(baseMid.B + (255 - baseMid.B) * 0.55, 0, 255));
                    baseDark = Color.FromRgb(
                        (byte)(baseMid.R * 0.28), (byte)(baseMid.G * 0.28), (byte)(baseMid.B * 0.28));
                }
                var baseBrush = new RadialGradientBrush
                {
                    GradientOrigin = new Point(0.35, 0.32), Center = new Point(0.5, 0.5),
                    RadiusX = 0.75, RadiusY = 0.75,
                };
                baseBrush.GradientStops.Add(new GradientStop(baseLight, 0.0));
                baseBrush.GradientStops.Add(new GradientStop(baseMid, 0.55));
                baseBrush.GradientStops.Add(new GradientStop(baseDark, 1.0));
                dc.DrawRectangle(baseBrush, null, new Rect(cx - R, cy - R, R * 2, R * 2));

                if (isIcy)
                {
                    // Real icy moons (Europa/Enceladus) aren't scattered crater blotches — a
                    // few large, very soft regional tint zones from the body's own real
                    // dominant materials, plus a branching fracture ("linea") network as the
                    // actual signature feature. No grain texture either — the mockup's surface
                    // reads smooth, not the HMC regolith's grainy look.
                    var zoneDefs = new (double x, double y, double r)[] { (-0.35, -0.2, 0.85), (0.4, 0.3, 0.7), (0.1, -0.5, 0.55) };
                    for (int i = 0; i < Math.Min(materials.Count, zoneDefs.Length); i++)
                    {
                        var color = GetMaterialTintColor(materials[i].Name);
                        var (zx, zy, zr) = zoneDefs[i];
                        var g = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
                        g.GradientStops.Add(new GradientStop(Color.FromArgb(51, color.R, color.G, color.B), 0.0)); // '33' hex ≈ 0.2 alpha
                        g.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0));
                        dc.DrawEllipse(g, null, new Point(cx + zx * R, cy + zy * R), zr * R, zr * R);
                    }

                    // Real frost/albedo patches from this body's own Ice composition — same
                    // convention as the rust family (checked against a real Icy body's
                    // screenshot showing one bright patch standing out against an otherwise
                    // dark reddish-brown base). Icy bodies can be ice-dominant by composition
                    // yet still read mostly dark if their real materials are dark ones, so this
                    // is what actually accounts for the one bright deposit rather than assuming
                    // a high ice fraction alone makes the whole sphere pale.
                    if (detail.IceComposition > 0.05)
                    {
                        var frostColor = Color.FromRgb(0xdc, 0xea, 0xf2); // cool blue-white ice tint (was a warm near-white with poor hue contrast against a warm base)
                        int frostPatches = 1 + (int)(Seeded(seedBase + 700) * 2); // 1-2
                        for (int i = 0; i < frostPatches; i++)
                        {
                            double ang = Seeded(seedBase + i * 13.1 + 701) * Math.PI * 2;
                            double dist = Seeded(seedBase + i * 7.7 + 701) * 0.4;
                            double zr = 0.4 + Seeded(seedBase + i * 5.3 + 701) * 0.35 + detail.IceComposition * 0.5;
                            double alphaFrac = Math.Clamp(0.35 + detail.IceComposition * 0.9, 0.35, 0.85);
                            DrawSurfaceBlob(dc, cx + Math.Cos(ang) * dist * R, cy + Math.Sin(ang) * dist * R, R * zr, frostColor, alphaFrac, i * 211 + 701);
                        }
                    }

                    // Real bodies vary — craters and a crack network can each show up (or not)
                    // somewhat independently, not "icy bodies always get cracks and never
                    // craters." Volcanism level still weights the odds (matches the rust-family
                    // rule below) but doesn't force either one on or off. Geo Signals still
                    // gets its own real-Volcanism sub-line in the HUD regardless either way.
                    var icyVolLevel = ClassifyVolcanism(detail.Volcanism);
                    double icyCraterChance = icyVolLevel switch { VolcanismLevel.Major => 0.15, VolcanismLevel.Minor => 0.5, _ => 0.6 };
                    double icyCrackChance = icyVolLevel switch { VolcanismLevel.Major => 0.9, VolcanismLevel.Minor => 0.75, _ => 0.55 };
                    if (Seeded(seedBase + 950) < icyCraterChance)
                        foreach (var c in BuildCraters(seedBase))
                            DrawCrater(dc, cx + c.x * R, cy + c.y * R, c.r * R);
                    if (Seeded(seedBase + 960) < icyCrackChance)
                    {
                        var crackColor = GetIcyCrackColor(seedBase);
                        foreach (var (pts, depth) in BuildIcyCrackNetwork(R, seedBase))
                            DrawIcyCrack(dc, cx, cy, pts, depth, crackColor);
                    }
                }
                else if (isWaterWorld)
                {
                    // No terrain at all — it's an ocean. Cloud cover (drawn below, alongside the
                    // real-atmosphere haze layer shared with Rocky/Rocky-Ice) is the only visual
                    // differentiator the locked mockup uses; no invented wave texture on top of
                    // what wasn't in that mockup.
                }
                else if (isEarthlike)
                {
                    // Real Earthlike continents — several large irregular green/tan/brown
                    // landmasses over the ocean base, checked against real screenshots. Same
                    // "3 offset blobs" irregular-patch technique already used for material
                    // surface variation, just with a land palette and covering a real chunk of
                    // the disc rather than a few small accent patches.
                    var landColors = new[]
                    {
                        Color.FromRgb(0x5a, 0x7a, 0x3a), // green
                        Color.FromRgb(0x8a, 0x7a, 0x4a), // tan/khaki
                        Color.FromRgb(0x6a, 0x5a, 0x3a), // brown
                    };
                    int continentCount = 3 + (int)(Seeded(seedBase + 800) * 3); // 3-5
                    for (int i = 0; i < continentCount; i++)
                    {
                        var color = landColors[i % landColors.Length];
                        double ang = Seeded(seedBase + i * 17.3 + 801) * Math.PI * 2;
                        double dist = Seeded(seedBase + i * 9.1 + 801) * 0.7;
                        double zr = 0.22 + Seeded(seedBase + i * 5.7 + 801) * 0.28;
                        DrawSurfaceBlob(dc, cx + Math.Cos(ang) * dist * R, cy + Math.Sin(ang) * dist * R, R * zr, color, 0.85, i * 137 + 801);
                    }

                    // Polar ice caps — real Earthlikes range from none to prominent ("some have
                    // ice caps"). Driven by real SurfaceTemperature, not Composition — every
                    // real Earthlike scan reports 0% Ice composition regardless of how cold the
                    // body actually is, unlike every other terrain class where Ice% is real and
                    // meaningful. Continuous, not a random roll: colder bodies just have bigger
                    // caps, the same way real planets work.
                    double capFrac = Math.Clamp((285 - detail.SurfaceTemperature) / 70.0, 0, 1);
                    if (capFrac > 0.05)
                    {
                        double capSize = 0.15 + capFrac * 0.25;
                        double capAlpha = 0.35 + capFrac * 0.45;
                        DrawSurfaceBlob(dc, cx, cy - R * 0.82, R * capSize, Colors.White, capAlpha, 811);
                        DrawSurfaceBlob(dc, cx, cy + R * 0.82, R * capSize, Colors.White, capAlpha, 812);
                    }

                    // City lights — only when this system's own real Population is actually > 0
                    // (an inhabited system). Scattered warm dots over the continents as a
                    // stylized "someone lives here" marker rather than a physically-accurate
                    // day/night lit-city map — this renderer has no day/night terminator at all
                    // for a non-tidally-locked body (real Earthlikes never report TidalLock).
                    if (systemPopulation > 0)
                    {
                        int lightClusters = 3 + (int)(Seeded(seedBase + 820) * 5);
                        var lightColor = Color.FromRgb(0xff, 0xd8, 0x8a);
                        for (int i = 0; i < lightClusters; i++)
                        {
                            double ang = Seeded(seedBase + i * 19.3 + 821) * Math.PI * 2;
                            double dist = Seeded(seedBase + i * 11.1 + 821) * 0.55;
                            double lx = cx + Math.Cos(ang) * dist * R, ly = cy + Math.Sin(ang) * dist * R;
                            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(210, lightColor.R, lightColor.G, lightColor.B)),
                                null, new Point(lx, ly), R * 0.012, R * 0.012);
                        }
                    }
                }
                else if (isAmmonia)
                {
                    // Locked mockup's own note: "exactly the Earthlike concept locked in last
                    // round — same soft multi-layer landmasses... just recolored" — dark
                    // red/maroon/umber instead of green/tan/brown, matching real screenshots.
                    // No ice caps (not in the mockup, no evidence for one in real screenshots)
                    // and no city lights (never an inhabited class).
                    var landColors = new[]
                    {
                        Color.FromRgb(0x7a, 0x3a, 0x2e), // dark red
                        Color.FromRgb(0x5a, 0x3a, 0x24), // umber
                        Color.FromRgb(0x6e, 0x2f, 0x28), // maroon
                        Color.FromRgb(0x4a, 0x2e, 0x1e), // dark brown
                    };
                    int continentCount = 3 + (int)(Seeded(seedBase + 800) * 3); // 3-5
                    for (int i = 0; i < continentCount; i++)
                    {
                        var color = landColors[i % landColors.Length];
                        double ang = Seeded(seedBase + i * 17.3 + 801) * Math.PI * 2;
                        double dist = Seeded(seedBase + i * 9.1 + 801) * 0.7;
                        double zr = 0.22 + Seeded(seedBase + i * 5.7 + 801) * 0.28;
                        DrawSurfaceBlob(dc, cx + Math.Cos(ang) * dist * R, cy + Math.Sin(ang) * dist * R, R * zr, color, 0.85, i * 137 + 801);
                    }
                }
                else
                {
                    // Real material surface variation — irregular tinted patches per material,
                    // sized/weighted by its own real %, plus a handful of smaller secondary specks.
                    for (int i = 0; i < materials.Count; i++)
                    {
                        var (name, pct) = materials[i];
                        var color = GetMaterialTintColor(name);
                        double ang = Seeded(i * 13.7 + 2) * Math.PI * 2;
                        double dist = Seeded(i * 7.3 + 2) * 0.45;
                        double zr = 0.5 + Seeded(i * 5.1 + 2) * 0.5;
                        double alphaFrac = Math.Min(0.34, 0.12 + (pct / 45.0) * 0.3);
                        DrawSurfaceBlob(dc, cx + Math.Cos(ang) * dist * R, cy + Math.Sin(ang) * dist * R, R * zr, color, alphaFrac, i * 97 + 2);
                    }
                    if (materials.Count > 0)
                        for (int i = 0; i < 7; i++)
                        {
                            var (name, _) = materials[i % materials.Count];
                            var color = GetMaterialTintColor(name);
                            double ang = Seeded(i * 23.1 + 31) * Math.PI * 2;
                            double dist = Seeded(i * 11.7 + 31) * 0.75;
                            double zr = 0.18 + Seeded(i * 3.3 + 31) * 0.22;
                            DrawSurfaceBlob(dc, cx + Math.Cos(ang) * dist * R, cy + Math.Sin(ang) * dist * R, R * zr, color, 0.125, i * 151 + 31);
                        }

                    // HMC-only: dark basin/"sea" patches — the other half of the reference
                    // screenshot that motivated the hue-varied base tone above: large, solid-
                    // reading dark blue-green-black lowland regions against the warm base, the
                    // same Mars-with-maria look. Not on every body (~40% chance, seeded) — the
                    // reference is one specific look among several real HMC variations, not the
                    // only one. Higher opacity than the material patches above (those are meant
                    // to read as a tint; these are meant to read as a real distinct region).
                    if (isHmc && Seeded(seedBase + 490) < 0.4)
                    {
                        var seaColor = Color.FromRgb(0x0e, 0x2a, 0x2c);
                        int seaPatches = 1 + (int)(Seeded(seedBase + 491) * 3); // 1-3
                        for (int i = 0; i < seaPatches; i++)
                        {
                            double ang = Seeded(seedBase + i * 17.9 + 492) * Math.PI * 2;
                            double dist = Seeded(seedBase + i * 9.3 + 492) * 0.5;
                            double zr = 0.28 + Seeded(seedBase + i * 6.1 + 492) * 0.3;
                            DrawSurfaceBlob(dc, cx + Math.Cos(ang) * dist * R, cy + Math.Sin(ang) * dist * R, R * zr, seaColor, 0.8, i * 233 + 492);
                        }
                    }

                    // Real frost/albedo patches from this body's own Ice composition — checked
                    // against a real Rocky Ice screenshot showing a large pale patch that its
                    // dominant material (sulphur, a warm tan-gold) couldn't explain at all. Ice
                    // isn't itself a Materials-list entry (that list is metals/rock elements),
                    // so this needed its own pass keyed off Composition instead — larger and
                    // more opaque the more real ice the body actually has.
                    if (detail.IceComposition > 0.05)
                    {
                        // Opacity was topping out at ~0.2 for a modest-ice body like the real
                        // 12.4% example that motivated this — nowhere near visible enough
                        // against a vivid orange/tan base to read as an actual patch. Pushed the
                        // whole curve up so even modest real ice is clearly visible, not just
                        // ice-dominant bodies.
                        var frostColor = Color.FromRgb(0xdc, 0xea, 0xf2); // cool blue-white ice tint (was a warm near-white with poor hue contrast against a warm base)
                        int frostPatches = 1 + (int)(Seeded(seedBase + 700) * 2); // 1-2
                        for (int i = 0; i < frostPatches; i++)
                        {
                            double ang = Seeded(seedBase + i * 13.1 + 701) * Math.PI * 2;
                            double dist = Seeded(seedBase + i * 7.7 + 701) * 0.4;
                            double zr = 0.4 + Seeded(seedBase + i * 5.3 + 701) * 0.35 + detail.IceComposition * 0.5;
                            double alphaFrac = Math.Clamp(0.35 + detail.IceComposition * 0.9, 0.35, 0.85);
                            DrawSurfaceBlob(dc, cx + Math.Cos(ang) * dist * R, cy + Math.Sin(ang) * dist * R, R * zr, frostColor, alphaFrac, i * 211 + 701);
                        }
                    }

                    // Denser/larger grain on the big views — the Planet tab (370x420) and the
                    // Deorbit landing view (~1000px) — vs the System Scan thumb (~60-90px,
                    // depending on card/moon), which is exactly what made the same fixed-
                    // count/fixed-size grain look sparse/smooth at one size and dense/textured at
                    // the other (see DrawGrain — speck size/count were never scaled to R at all).
                    // Started as a one-class experiment on Rocky Ice, confirmed good ("I love
                    // it"), then Icy body too ("looks good"), then widened to every terrain class
                    // and to the Deorbit view per direct follow-up request.
                    //
                    // Gates on R (the actual rendered sphere radius) rather than width/height
                    // directly — R is what actually determines whether this is "a big enough
                    // view to benefit", and stays correct regardless of a ringed body's own
                    // smaller sphere fraction (0.23 vs 0.34 — see GetTerrainGeometry). 68 is the
                    // same cutoff an unringed "width >= 200" square canvas works out to
                    // (R = 0.34 × 200); a ringed thumbnail's own 140x140 box (R = 0.23 × 140 ≈
                    // 32) correctly stays under it, same as before.
                    if (R >= 68)
                        DrawGrain(dc, cx, cy, R, seedBase, count: 2600, sizeMul: 1.6);
                    else
                        DrawGrain(dc, cx, cy, R, seedBase);

                    // Specular sheen — Metal Rich only. A soft bright diagonal band selling
                    // "polished/molten metal" rather than matte rock; nothing else in this
                    // family has one.
                    if (isMetalRich)
                    {
                        var sheen = new LinearGradientBrush
                        {
                            StartPoint = new Point(cx - R * 0.6, cy - R * 0.9),
                            EndPoint = new Point(cx + R * 0.3, cy - R * 0.1),
                            MappingMode = BrushMappingMode.Absolute,
                        };
                        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 250, 240), 0.0));
                        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(41, 255, 250, 240), 0.5)); // .16*255≈41
                        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 250, 240), 1.0));
                        dc.DrawRectangle(sheen, null, new Rect(cx - R, cy - R, R * 2, R * 2));

                        // Dense fine crack web — checked against a real in-game screenshot,
                        // which showed this covering the whole surface, not just the stippled
                        // grain every other body in this family already has. Drawn sharp then
                        // lightly blurred as its own layer (same technique as the fissure glow
                        // below) — undrawn straight to `dc`, these read as sharp hard-edged
                        // scratches instead of weathered cracks; a real screenshot confirmed
                        // this was the actual "sharp pencil lines" complaint, not the (already
                        // properly blurred) glowing fissure itself.
                        var crackWebBlurred = RenderBlurredLayer(width, height,
                            ldc => DrawCrackWeb(ldc, cx, cy, R, seedBase), R * 0.018);
                        dc.DrawImage(crackWebBlurred, new Rect(0, 0, width, height));
                    }

                    // Real volcanism INTENSITY weights the odds, but real bodies show more
                    // variety than a rigid switch — craters and a crack network can each show
                    // up (or not) somewhat independently of each other and of volcanism, across
                    // every class in this family (confirmed: this isn't just an Icy-vs-rust
                    // distinction). Major volcanism makes craters less likely and cracks more
                    // likely; none makes the reverse true; neither is forced to zero or 100%.
                    var volLevel = ClassifyVolcanism(detail.Volcanism);
                    double craterChance = volLevel switch { VolcanismLevel.Major => 0.15, VolcanismLevel.Minor => 0.65, _ => 0.8 };
                    double crackChance = volLevel switch { VolcanismLevel.Major => 0.95, VolcanismLevel.Minor => 0.75, _ => 0.35 };
                    if (Seeded(seedBase + 950) < craterChance)
                        foreach (var c in BuildCraters(seedBase))
                            DrawCrater(dc, cx + c.x * R, cy + c.y * R, c.r * R);
                    if (Seeded(seedBase + 960) < crackChance)
                    {
                        if (volLevel == VolcanismLevel.None)
                        {
                            // A crack roll can succeed even with no real Volcanism at all — an
                            // old, dormant structural crack network rather than an actively
                            // molten one. Reuses the Icy family's own crack generator/palette
                            // (plain lines, no glow) instead of inventing a second one.
                            var crackColor = GetIcyCrackColor(seedBase);
                            var crackNetwork = BuildIcyCrackNetwork(R, seedBase);
                            var blurredCrack = RenderBlurredLayer(width, height, ldc =>
                            {
                                foreach (var (pts, depth) in crackNetwork)
                                    DrawIcyCrack(ldc, cx, cy, pts, depth, crackColor);
                            }, R * 0.015);
                            dc.DrawImage(blurredCrack, new Rect(0, 0, width, height));
                        }
                        // Real "metallic magma" (checked against an actual in-game screenshot)
                        // shows small isolated glowing red-orange lava pools, not long branching
                        // glowing fissure lines — other magma/geyser types keep the fissure-line
                        // look until a real screenshot says otherwise for them too. Both layers
                        // render sharp first, then get a real Gaussian blur applied to the whole
                        // layer at once — much cheaper than blurring every fissure/pool
                        // individually, and the softening reads as one coherent glow instead of
                        // per-shape halos.
                        else if (detail.Volcanism.Contains("metallic", StringComparison.OrdinalIgnoreCase))
                        {
                            int poolCount = volLevel == VolcanismLevel.Major ? 9 : 5;
                            var pools = BuildLavaPools(seedBase, poolCount);
                            var blurred = RenderBlurredLayer(width, height, ldc =>
                            {
                                foreach (var (px, py, pr) in pools)
                                    DrawLavaPool(ldc, cx + px * R, cy + py * R, pr * R);
                            }, R * 0.05);
                            dc.DrawImage(blurred, new Rect(0, 0, width, height));
                        }
                        else if (detail.Volcanism.Contains("magma", StringComparison.OrdinalIgnoreCase)
                            || detail.Volcanism.Contains("rocky", StringComparison.OrdinalIgnoreCase))
                        {
                            // Real "rocky magma" (checked against an actual in-game screenshot)
                            // reads as solidified rust-orange flow-staining, not a glow — so
                            // this gets its own dedicated color rather than GetFissureColor's
                            // (which was tuned for the OLD glowing-line look).
                            int ventCount = volLevel == VolcanismLevel.Major ? 2 : 1;
                            int branchesPerVent = volLevel == VolcanismLevel.Major ? 12 : 7;
                            var flowColor = Color.FromRgb(0xc9, 0x6a, 0x3a);
                            var branches = BuildLavaFlowNetwork(R, seedBase, ventCount, branchesPerVent);
                            var blurred = RenderBlurredLayer(width, height, ldc =>
                            {
                                foreach (var (pts, depth) in branches)
                                    DrawLavaFlowChannel(ldc, cx, cy, pts, depth, flowColor);
                            }, R * 0.02);
                            dc.DrawImage(blurred, new Rect(0, 0, width, height));
                        }
                        else
                        {
                            int trunkCount = volLevel == VolcanismLevel.Major ? 3 : 2;
                            var fissureColor = GetFissureColor(detail.Volcanism);
                            var fissures = BuildFissures(R, seedBase, trunkCount);
                            var blurred = RenderBlurredLayer(width, height, ldc =>
                            {
                                foreach (var (pts, depth) in fissures)
                                    DrawFissure(ldc, cx, cy, pts, depth, fissureColor);
                            }, R * 0.06);
                            dc.DrawImage(blurred, new Rect(0, 0, width, height));
                        }
                    }
                }

                // Two separate questions, deliberately not the same flag anymore:
                //  - hasAnyAtmosphere: does this body have a real atmosphere AT ALL (any named
                //    AtmosphereType, whatever its pressure)? Decides the edge glow below.
                //  - hasRealAtmosphere: is that atmosphere dense enough for actual visible haze/
                //    cloud puffs? Still pressure-gated, unchanged. A trace atmosphere (e.g. 1,834
                //    Pa argon) is real but negligible — no clouds — yet real ED screenshots still
                //    show a visible glow around its limb, which is exactly what got missed: this
                //    used to be ONE flag, so a thin (genuinely common — checked against a real
                //    player's own journals: nearly every atmosphere-bearing body they'd scanned
                //    sat at 100-2,000 Pa) atmosphere fell all the way through to the plain
                //    airless-shimmer rendering below, same as a body with no atmosphere at all.
                // Icy bodies keep their own simpler glow-only treatment for the haze specifically
                // (no mockup shows the elaborate haze on one) — gated off here, still applied
                // after the sphere clip pops below.
                bool hasAnyAtmosphere = !string.IsNullOrEmpty(detail.AtmosphereType)
                    && !detail.AtmosphereType.Equals("None", StringComparison.OrdinalIgnoreCase);
                const double hazeMinPressurePa = 5000;
                bool hasRealAtmosphere = hasAnyAtmosphere && detail.SurfacePressure >= hazeMinPressurePa;
                if (hasRealAtmosphere && !isIcy)
                {
                    double windAngle = Seeded(seedBase + 9) * Math.PI * 2;
                    if (isWaterWorld)
                    {
                        // Cloud coverage scales directly with real Surface Pressure — the
                        // locked mockup's own rule (real meteorology: a denser atmosphere holds
                        // more moisture aloft), calibrated against its 3 actual bodies (3 clouds
                        // at 14,236 Pa, 9 at 49,842 Pa, 22 at 304,331 Pa — a sqrt curve, not
                        // linear, fits those three points much better than a straight line).
                        // Plain white, not gas-tinted — real clouds over an ocean, not a colored
                        // haze obscuring rock.
                        // Real report + screenshot: a "hot thick water rich atmosphere" body
                        // (724 K, 18.8M Pa — the game's own descriptor literally says "hot") had
                        // heavy visible cloud cover in this render but shows essentially clear,
                        // smooth blue in-game. The 3-body pressure calibration this formula is
                        // based on (14,236/49,842/304,331 Pa) never distinguished hot from
                        // temperate water worlds, and pressure alone can't explain a real,
                        // visible difference — physically, a hot enough water world's surface
                        // water never cools enough to condense into visible cloud droplets in
                        // the first place, however much of it the atmosphere is carrying, so
                        // cloud cover needs its own temperature gate independent of pressure.
                        // Fades from the pressure-driven count (unchanged for an ordinary
                        // temperate water world) down to fully clear between 400 K and 700 K.
                        //
                        // Real report: even a non-hot water world was reading as "largely white
                        // with hints of color" — the ocean blue base was barely visible under the
                        // cloud layer. The old ceiling (26 dabs, each ~78% opaque at its core)
                        // compounds fast once dabs overlap, which they do constantly at a real
                        // planet's scale. Lowered the ceiling and softened each dab so the ocean
                        // reads through even under heavy pressure-driven coverage.
                        double heatFrac = Math.Clamp((detail.SurfaceTemperature - 400) / 300.0, 0, 1);
                        int cloudCount = (int)Math.Round(
                            Math.Clamp(Math.Round(0.03 * Math.Sqrt(detail.SurfacePressure) - 1.5), 2, 14) * (1 - heatFrac));
                        foreach (var (hx, hy, hr, stretch, rot) in BuildHaze(seedBase, windAngle, cloudCount))
                            DrawHazeDab(dc, cx + hx * R, cy + hy * R, hr * R, stretch, rot, Colors.White, 0.65);
                    }
                    else if (isAmmonia)
                    {
                        // Real report + screenshot: this render was showing the generic branch's
                        // plain WHITE haze — calibrated against real HMC screenshots, never
                        // against an Ammonia World — plus, at this class's typically extreme
                        // real pressure (this body: 34.3M Pa), the generic branch's pale white-
                        // grey extreme wash on top. Together those bleached the warm amber/brown
                        // continents toward washed-out pale grey. The real screenshot shows a
                        // consistently warm gold-brown haze over the whole disc instead — no
                        // separate pale wash layer, no distinct storm swirls, just thick warm
                        // cloud. Uses the same pressure-driven dab-count curve as the plain-white
                        // branch (an ammonia atmosphere is real, dense gas too, same physics),
                        // just tinted to match — this class's known-warm identity (see its own
                        // continent/base colors above) rather than the neutral white finding
                        // that held for every real HMC body checked.
                        // Per feedback, three rounds: flat tan (too pale/uniform) -> 4-color even
                        // cycle (wanted more orange/red) -> orange/red weighted 2x over a single
                        // brown/amber (wanted more brown back, without losing the orange/red).
                        // Brown now matches orange/red's own 2x weight instead of trailing them
                        // as a single accent, and uses a deeper, more assertive brown so it reads
                        // as a real presence in the mix rather than getting visually lost next to
                        // the more saturated orange/red. Amber stays the sole single-weight accent.
                        var ammoniaHazeColors = new[]
                        {
                            Color.FromRgb(0xe0, 0x5a, 0x1c), // vivid orange
                            Color.FromRgb(0xc2, 0x2e, 0x22), // vivid red
                            Color.FromRgb(0x6e, 0x44, 0x26), // deep brown
                            Color.FromRgb(0xe0, 0x5a, 0x1c), // vivid orange
                            Color.FromRgb(0xc2, 0x2e, 0x22), // vivid red
                            Color.FromRgb(0x6e, 0x44, 0x26), // deep brown
                            Color.FromRgb(0xc0, 0x7a, 0x3a), // deep amber
                        };
                        int ammoniaCloudCount = (int)Math.Clamp(4 + detail.SurfacePressure / 15000.0, 4, 20);
                        int ci = 0;
                        foreach (var (hx, hy, hr, stretch, rot) in BuildHaze(seedBase, windAngle, ammoniaCloudCount))
                            DrawHazeDab(dc, cx + hx * R, cy + hy * R, hr * R, stretch, rot, ammoniaHazeColors[ci++ % ammoniaHazeColors.Length]);

                        double ammoniaExtremeFrac = Math.Clamp((detail.SurfacePressure - 300000) / 2000000.0, 0, 1);
                        if (ammoniaExtremeFrac > 0)
                            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(ammoniaExtremeFrac * 130), 0xc7, 0x44, 0x1f)),
                                null, new Rect(cx - R, cy - R, R * 2, R * 2));
                    }
                    else
                    {
                        // Plain white, not gas-tinted — checked against 7 real HMC bodies
                        // across 4 different real gases (SO2, CO2, ammonia-rich, nitrogen):
                        // every one of them showed white cloud puffs. The rock BASE underneath
                        // (material/composition-tinted, unrelated to atmosphere) is what
                        // actually carries the body's color, matching real clouds — condensed
                        // droplets read as white/pale regardless of the surrounding gas, the
                        // same reason Water World's own clouds are plain white above.
                        //
                        // Real report: HMC bodies were reading as "largely white with hints of
                        // color" — this got worse once HMC's own base tone became more varied and
                        // colorful (see isHmc's hue-rotated base above), since the same cloud
                        // layer that was tolerable over a muddy brown base now buries a vivid
                        // red/orange/blue one. HMC gets a lighter version (lower ceiling, softer
                        // dabs) so its own new base color actually shows; Rocky/Rocky Ice keep the
                        // original numbers, calibrated against their own real screenshots.
                        int hazeCount = isHmc
                            ? (int)Math.Clamp(2 + detail.SurfacePressure / 30000.0, 2, 10)
                            : (int)Math.Clamp(4 + detail.SurfacePressure / 15000.0, 4, 20);
                        double hazeAlpha = isHmc ? 0.55 : 1.0;
                        foreach (var (hx, hy, hr, stretch, rot) in BuildHaze(seedBase, windAngle, hazeCount))
                            DrawHazeDab(dc, cx + hx * R, cy + hy * R, hr * R, stretch, rot, Colors.White, hazeAlpha);

                        // Storm cyclones — real screenshots showed actual rotating storm cells
                        // at moderate-high (not extreme) pressure, a genuinely different visual
                        // regime from either the light scattered puffs at low pressure or the
                        // fully-obscuring uniform wash at extreme pressure below. 1 cyclone above
                        // 200,000 Pa, 2 above 1,000,000 — real pressure-driven weather, not tied
                        // to Volcanism like the previous (rejected) storm attempt was.
                        if (detail.SurfacePressure > 200000)
                        {
                            int stormCount = detail.SurfacePressure > 1000000 ? 2 : 1;
                            for (int s = 0; s < stormCount; s++)
                            {
                                double stormAng = Seeded(seedBase + s * 61.3 + 400) * Math.PI * 2;
                                double stormDist = Math.Sqrt(Seeded(seedBase + s * 37.1 + 400)) * R * 0.55;
                                double sx = cx + Math.Cos(stormAng) * stormDist, sy = cy + Math.Sin(stormAng) * stormDist;
                                double stormR = R * (0.18 + Seeded(seedBase + s * 19 + 400) * 0.08);
                                foreach (var (x, y, r, stretch, rot, alphaMul) in BuildStormSwirl(sx, sy, stormR, seedBase + s * 777 + 400))
                                    DrawHazeDab(dc, x, y, r, stretch, rot, Colors.White, alphaMul * hazeAlpha);
                            }
                        }

                        // The dab count above maxes out at 20 well before real pressure does —
                        // checked against a real Rocky Ice body at 25,016,064 Pa (~2.7x Venus's
                        // own real surface pressure, two orders of magnitude past the mockup's
                        // own calibration, which topped out around 300,000 Pa). Its screenshot
                        // showed a smooth, uniformly hazy sphere, not patchier clouds than a
                        // merely-thick ~300K Pa body — real Venus looks the same way: a
                        // featureless, fully-obscuring haze, not visible cloud puffs. A uniform
                        // wash layered on top (fading in gradually past the mockup's own range,
                        // not a hard cutoff) covers that extreme case the patchy dabs alone
                        // can't represent. Pale neutral white-grey, not gas-tinted, matching the
                        // white-cloud finding above and a real 14.2M Pa HMC body's screenshot
                        // (pale blue-grey, not tinted toward its real CO2's usual tan).
                        // HMC gets a much weaker version of this wash — per the same feedback
                        // above, a real high-pressure HMC (the reference screenshot that prompted
                        // the hue-varied base tone) still reads as a clearly colored world, not a
                        // pale grey-white sphere. Rocky/Rocky Ice keep the full strength, still
                        // grounded in their own real 25M Pa screenshot.
                        double extremeFrac = Math.Clamp((detail.SurfacePressure - 300000) / 2000000.0, 0, 1);
                        if (extremeFrac > 0)
                            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(extremeFrac * (isHmc ? 45 : 150)), 235, 238, 240)),
                                null, new Rect(cx - R, cy - R, R * 2, R * 2));
                    }
                }

                // Tidal-lock terminator — only when the body's own real TidalLock is true.
                if (detail.TidalLock)
                {
                    var term = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
                    term.GradientStops.Add(new GradientStop(Color.FromArgb(0, 4, 2, 1), 0.0));
                    term.GradientStops.Add(new GradientStop(Color.FromArgb(0, 4, 2, 1), 0.62));
                    term.GradientStops.Add(new GradientStop(Color.FromArgb(178, 4, 2, 1), 1.0));
                    dc.DrawRectangle(term, null, new Rect(cx - R, cy - R, R * 2, R * 2));
                }

                var limbBrush = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
                limbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 10, 4, 2), 0.75));
                limbBrush.GradientStops.Add(new GradientStop(Color.FromArgb(102, 10, 4, 2), 1.0));
                dc.DrawRectangle(limbBrush, null, new Rect(cx - R, cy - R, R * 2, R * 2));

                dc.Pop(); // sphere clip

                // ---- ring front sliver — same bands again, clipped to (planet circle) ∩
                // (front half-plane), the classic ring-passes-in-front-of-the-near-limb
                // illusion — see the gas giant renderer's own front-sliver pass for the same
                // technique explained in more detail. Drawn before the atmosphere/limb glow
                // below so that glow sits over the ring too, same ordering as the gas giant one.
                if (terrainRings.Count > 0 && !shaderRings)
                {
                    var planetCircle = new EllipseGeometry(new Point(cx, cy), R, R);
                    var halfPlane = new RectangleGeometry(new Rect(cx - R * 4, cy, R * 8, R * 4));
                    halfPlane.Transform = new RotateTransform(RingTilt * 180 / Math.PI, cx, cy);
                    var sliverClip = new CombinedGeometry(GeometryCombineMode.Intersect, planetCircle, halfPlane);
                    dc.PushClip(sliverClip);
                    for (int i = 0; i < terrainRings.Count; i++)
                        DrawRingBandTextured(dc, cx, cy, terrainRings[i], RingTilt, RingSquash, seedBase, i, R);
                    dc.Pop();
                }

                // Terrain bodies aren't always airless — any real (even thin/trace) atmosphere
                // gets a soft pale edge glow around the whole limb, not just the ones dense
                // enough for visible haze/clouds (hasRealAtmosphere, still used above for those).
                // The HUD text already shows AtmosphereType via FormatAtmosphere, so the render
                // has to agree: the mockup's sharp airless shimmer is only for bodies that
                // genuinely have none — showing "Atmosphere: Argon" in the text next to a crisp
                // airless rim in the art would be a real, visible contradiction. Deliberately one
                // plain pale color for every gas (not GetAtmosphereHazeColor's per-gas tint) —
                // per feedback, this is meant to read as "this body has air", not communicate
                // which gas it is.
                if (hasAnyAtmosphere)
                {
                    // Scales with real SurfacePressure, log-mapped between a genuinely thin
                    // atmosphere (100 Pa — common; most of a real player's own scanned bodies
                    // sat in the low hundreds) and a dense one (2,000,000 Pa — the same reference
                    // point the extreme-haze wash above already uses), clamped at both ends so a
                    // trace atmosphere still reads as visibly present rather than vanishing, and
                    // an extreme one (real data: up to ~130,000,000 Pa) doesn't keep growing
                    // past a sensible cap. Both brightness AND size scale together — a thin
                    // atmosphere should look thin, not just dim at the same size.
                    double pT = Math.Clamp(
                        (Math.Log10(Math.Max(detail.SurfacePressure, 1)) - Math.Log10(100)) /
                        (Math.Log10(2_000_000) - Math.Log10(100)), 0, 1);
                    byte glowAlpha = (byte)(50 + pT * 100);       // 50 (trace) .. 150 (dense)
                    double glowRadiusMul = 1.08 + pT * 0.14;      // R*1.08 (trace) .. R*1.22 (dense)
                    double innerStop = 0.90 - pT * 0.10;          // 0.90 (thin sliver) .. 0.80 (thicker band)

                    var glowBrush = new RadialGradientBrush { Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
                    glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(glowAlpha, 0xcf, 0xe0, 0xe6), innerStop));
                    glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0xcf, 0xe0, 0xe6), 1.0));
                    dc.DrawEllipse(glowBrush, null, new Point(cx, cy), R * glowRadiusMul, R * glowRadiusMul);
                }
                else
                {
                    // Airless limb shimmer — color driven by this body's own real
                    // SurfaceTemperature rather than one fixed style: hot bodies get the
                    // mockup's warm shimmer, cooler ones a neutral-to-cool rim instead.
                    Color limbColor = detail.SurfaceTemperature >= 500 ? Color.FromRgb(0xff, 0xbe, 0x8c)
                        : detail.SurfaceTemperature >= 250 ? Color.FromRgb(0xd8, 0xe8, 0xec)
                        : Color.FromRgb(0xb0, 0xd8, 0xf0);
                    var limbPen = new Pen(new SolidColorBrush(Color.FromArgb(102, limbColor.R, limbColor.G, limbColor.B)), 1.4);
                    dc.DrawEllipse(null, limbPen, new Point(cx, cy), R, R);
                }
            }

            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }
    }
}
