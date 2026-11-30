// Colour-theme remap (ps_3_0) for WPF ShaderEffect: the pop-up animations and First Discovery draw their own colours frame by frame, so instead of
// touching every colour in ~100 files this pass moves each teal-family pixel onto the current theme with the same rule as Theme.Map in C#
// (lightness picks the pair of teal anchors it falls between, saturation how far it leans to the accent). Every other colour passes through.
// Not attached at all under the Teal theme, so the originals are untouched there.
// Compiled with Shaders\compile.ps1 -> ThemeRemap.ps (checked in; the build never runs fxc).

sampler2D Input : register(s0);

// Teal anchors: x = saturation, y = lightness (Bg, Panel, Border, Mid, Dim, Text).
float4 T0 : register(c0);
float4 T1 : register(c1);
float4 T2 : register(c2);
float4 T3 : register(c3);
float4 T4 : register(c4);
float4 T5 : register(c5);
// Theme anchors: x = hue (degrees), y = saturation, z = lightness.
float4 M0 : register(c6);
float4 M1 : register(c7);
float4 M2 : register(c8);
float4 M3 : register(c9);
float4 M4 : register(c10);
float4 M5 : register(c11);
// x = hue, y = saturation, z = lightness of the theme accent; w = saturation of the teal accent.
float4 Acc : register(c12);
// x = lightness of the teal accent.
float4 TAcc : register(c13);

float LerpHue(float x, float y, float f)
{
    float d = fmod(fmod(y - x, 360.0) + 540.0, 360.0) - 180.0;
    return fmod(x + d * f + 360.0, 360.0);
}

float3 ToHsl(float3 c)
{
    float mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b));
    float l = (mx + mn) * 0.5, d = mx - mn;
    if (d < 1e-6) return float3(0, 0, l);
    float s = l > 0.5 ? d / (2.0 - mx - mn) : d / (mx + mn);
    float h;
    if (mx == c.r) h = (c.g - c.b) / d + (c.g < c.b ? 6.0 : 0.0);
    else if (mx == c.g) h = (c.b - c.r) / d + 2.0;
    else h = (c.r - c.g) / d + 4.0;
    return float3(h * 60.0, s, l);
}

float Ch(float p, float q, float t)
{
    t = frac(t);
    if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
    if (t < 0.5) return q;
    if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
    return p;
}

float3 FromHsl(float h, float s, float l)
{
    float q = l < 0.5 ? l * (1.0 + s) : l + s - l * s, p = 2.0 * l - q;
    float hh = h / 360.0;
    return float3(Ch(p, q, hh + 1.0 / 3.0), Ch(p, q, hh), Ch(p, q, hh - 1.0 / 3.0));
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 px = tex2D(Input, uv);
    if (px.a < 0.004) return px;
    float3 c = saturate(px.rgb / px.a);

    // teal family: green and blue both above red and close to each other (0..255 scale, as in C#)
    float r = c.r * 255.0, g = c.g * 255.0, b = c.b * 255.0;
    float mxGB = max(g, b);
    if (!(min(g, b) > r + 0.5 && abs(g - b) <= max(3.0, 0.15 * mxGB) + 0.5)) return px;

    float3 hsl = ToHsl(c);
    float s = hsl.y, l = hsl.z;

    float4 t0 = T0, t1 = T1, m0 = M0, m1 = M1;
    if (l > T1.y) { t0 = T1; t1 = T2; m0 = M1; m1 = M2; }
    if (l > T2.y) { t0 = T2; t1 = T3; m0 = M2; m1 = M3; }
    if (l > T3.y) { t0 = T3; t1 = T4; m0 = M3; m1 = M4; }
    if (l > T4.y) { t0 = T4; t1 = T5; m0 = M4; m1 = M5; }

    float span = t1.y - t0.y;
    float f = abs(span) < 1e-6 ? 0.0 : (l - t0.y) / span;
    float fc = saturate(f);
    float cl = saturate(m0.z + (m1.z - m0.z) * f);
    float sRatio = lerp(m0.y / max(0.05, t0.x), m1.y / max(0.05, t1.x), fc);
    float cs = saturate(s * sRatio);
    float ch = LerpHue(m0.x, m1.x, fc);

    float a = saturate((s - 0.35) / 0.4);
    float accL = saturate(l * Acc.z / max(0.05, TAcc.x));
    float accS = saturate(s * Acc.y / max(0.05, Acc.w));

    float3 o = FromHsl(LerpHue(ch, Acc.x, a), lerp(cs, accS, a), lerp(cl, accL, a));
    return float4(o * px.a, px.a);
}
