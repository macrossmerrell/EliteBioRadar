// Class I gas giants drawn from game shots (ps_3_0): 1 = wavy bands with curls, dark knots and thin white streaks (Eafots EC-C b27-0 A 9),
// 2 = ragged brown smudges with grey-blue gaps (Scheau Phoe IR-Q b11-1 1). No storm ovals or eyes. Colours come from the body's own palette.
sampler2D Input : register(s0);   // unused (required by WPF)
sampler2D Even  : register(s1);   // tileable value noise without row and column bands

float  Time : register(c0);
float  Seed : register(c1);
float2 Center : register(c2);
float2 Radius : register(c3);
float4 Col0 : register(c4);
float4 Col1 : register(c5);
float4 Col2 : register(c6);
float4 Col3 : register(c7);
float4 Col4 : register(c8);
float4 GlowCol : register(c9);
float  Style : register(c10);
float  Tilt : register(c11);
float  Pitch : register(c12);
float3 LightDir : register(c13);

float3 Tap(float2 uv) { return tex2Dlod(Even, float4(frac(uv), 0, 0)).rgb; }
float3 T3(float3 p, float3 w)
{
    float3 v = Tap(p.yz * 0.25) * w.x + Tap(p.zx * 0.25 + 0.37) * w.y + Tap(p.xy * 0.25 + 0.71) * w.z;
    return 0.5 + (v - 0.5) * (0.75 / length(w));
}
float Band(float t, float row) { return 0.5 + (Tap(float2(t * 0.25 + frac(Seed * 0.173), row)).x - 0.5) * 0.75; }

float4 main(float2 uv : TEXCOORD0) : COLOR0
{
    float2 q = (uv - Center) / Radius;
    float r = length(q);
    float z = sqrt(saturate(1.0 - r * r));
    float3 P = float3(q.x, -q.y, z);
    float ct = cos(Tilt), st = sin(Tilt);
    float3 Pz = float3(P.x * ct - P.y * st, P.x * st + P.y * ct, P.z);
    float cp = cos(Pitch), sp = sin(Pitch);
    float3 b0 = float3(Pz.x, Pz.y * cp - Pz.z * sp, Pz.y * sp + Pz.z * cp);
    float spin = -Time * 0.020, cs = cos(spin), ss = sin(spin);
    float3 g = float3(b0.x * cs + b0.z * ss, b0.y, -b0.x * ss + b0.z * cs);
    float3 w = g * g * g * g + 0.001;
    w /= w.x + w.y + w.z;

    float3 s = g * float3(4.0, 7.0, 4.0) + frac(Seed * float3(0.137, 0.291, 0.173)) * 4.0;
    float3 w1 = T3(s, w) - 0.5;
    float3 w2 = T3(s * 2.0 + w1 * 3.0, w) - 0.5;
    float y = g.y + w1.y * 0.10 + w2.y * 0.065 + (T3(g * float3(9.0, 13.0, 9.0) + w2 * 2.0, w).z - 0.5) * 0.022;
    float b = Band(y * 8.0, 0.21), b2 = Band(y * 23.0, 0.53) * 0.6 + Band(y * 9.0, 0.41) * 0.4, b3 = Band(y * 55.0, 0.83);
    float3 f = float3(g.x * 2.6, y * 22.0, g.z * 2.6) + w2 * 2.4;

    float3 col;
    if (Style < 1.5)
    {
        col = lerp(Col2.rgb, Col1.rgb, smoothstep(0.42, 0.60, b));
        col = lerp(col, Col0.rgb, smoothstep(0.52, 0.70, b2) * smoothstep(0.38, 0.60, b) * (0.35 + 0.65 * smoothstep(0.35, 0.65, T3(g * float3(2.0, 5.0, 2.0) + 7.0, w).x)));
        col *= 0.9 + 0.2 * b3;
        col *= 0.93 + 0.14 * T3(f, w).x;
        float knot = smoothstep(0.56, 0.68, T3(f * float3(1.2, 0.6, 1.2) + 11.0, w).y) * smoothstep(0.44, 0.60, b2);
        col = lerp(col, Col4.rgb, knot);
        float wisp = smoothstep(0.55, 0.68, T3(f * float3(1.3, 0.9, 1.3) + w1 * 4.0, w).z) * smoothstep(0.52, 0.66, Band(y * 14.0 + w2.x, 0.11));
        col = lerp(col, lerp(Col3.rgb, float3(1.0, 1.0, 0.97), 0.55), wisp);
    }
    else
    {
        col = lerp(Col2.rgb, Col1.rgb, smoothstep(0.40, 0.62, b));
        col *= 0.9 + 0.2 * b3;
        col *= 0.94 + 0.12 * T3(f, w).x;
        float3 m = float3(g.x * 2.6, y * 10.0, g.z * 2.6) + w2 * 2.2;
        float lum = dot(Col2.rgb, float3(0.3, 0.6, 0.1));
        col = lerp(col, float3(0.80, 0.83, 0.92) * lum, smoothstep(0.54, 0.64, T3(m + 21.0, w).y) * 0.85);
        float belt = smoothstep(0.40, 0.62, Band(g.y * 6.0, 0.67));
        col = lerp(col, Col0.rgb, smoothstep(0.50, 0.68, T3(m * float3(1.0, 1.3, 1.0), w).x) * belt);
        col = lerp(col, Col4.rgb, smoothstep(0.62, 0.72, T3(m * float3(1.6, 1.8, 1.6) + 3.0, w).z) * belt);
        col = lerp(col, Col3.rgb * 1.08, smoothstep(0.64, 0.76, T3(m * float3(1.3, 1.6, 1.3) + 31.0, w).x) * 0.7);
    }

    // Lighting and rim as in GasGiant.fx.
    float ndl = dot(P, normalize(LightDir));
    col *= lerp(0.16, 1.0, smoothstep(-0.30, 0.85, ndl)) * (0.55 + 0.45 * pow(z, 0.55));
    col += GlowCol.rgb * pow(1.0 - z, 3.0) * saturate(ndl * 0.8 + 0.5) * 0.45;
    float edge = 1.0 - smoothstep(0.985, 1.0, r);
    return float4(saturate(col) * edge, edge);
}
