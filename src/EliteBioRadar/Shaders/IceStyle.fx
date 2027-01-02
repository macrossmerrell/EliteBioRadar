// Icy styles taken from game shots (2026-12-30): 1 veined ice, 2 pale ice with teal and tan mottling, 3 grey patches that blend into each other.
// Its own small shader because LandableWorld.fx has no registers left. Only the noise without column and row bands is read: the banded one showed as vertical lines.
sampler2D Input : register(s0);
sampler2D Noise : register(s1);
sampler2D Even  : register(s2);
float  Time : register(c0);
float  Seed : register(c1);
float2 Center : register(c2);
float2 Radius : register(c3);
float4 ColLight : register(c4);
float4 ColDark : register(c5);
float4 ColAccent : register(c6);
float4 ColBright : register(c7);
float4 ColRegion : register(c8);
float4 ColCrack : register(c9);
float  Style : register(c10);
float  Tilt : register(c11);
float  Pitch : register(c12);
static const float PI = 3.14159265;
float2 Wrap(float k) { return float2(max(1.0, round(k * 2.0)) * 0.5, k); }
float3 TexE(float2 p)
{
    return tex2D(Even, frac(p)).rgb;
}
float VorEdge(float2 p, float period)
{
    float2 ci = floor(p);
    float d1 = 9.0, d2 = 9.0;
    for (int j = -1; j <= 1; j++)
    {
        for (int i = -1; i <= 1; i++)
        {
            float2 c = ci + float2(i, j);
            float2 cw = float2(fmod(c.x + period * 4.0, period), c.y);
            float2 hh = frac(sin(float2(dot(cw, float2(127.1, 311.7)), dot(cw, float2(269.5, 183.3)))) * 43758.5453);
            float2 dv = c + hh - p;
            float dd = dot(dv, dv);
            if (dd < d1) { d2 = d1; d1 = dd; } else if (dd < d2) { d2 = dd; }
        }
    }
    return sqrt(d2) - sqrt(d1);
}

// Small bowl craters for the rift styles: one to a cell, lit from the upper left. Returns a brightness offset.
float Craters(float2 p, float period)
{
    float2 ci = floor(p);
    float2 cw = float2(fmod(ci.x + period * 4.0, period), ci.y);
    float3 hh = frac(sin(float3(dot(cw, float2(127.1, 311.7)), dot(cw, float2(269.5, 183.3)), dot(cw, float2(419.2, 371.9)))) * 43758.5453);
    float rad = 0.07 + 0.22 * hh.z * hh.z;
    float2 d = frac(p) - (0.3 + 0.4 * hh.xy);
    float k = length(d) / rad;
    float side = dot(d, float2(0.7, 0.7)) / rad;
    return step(0.45, hh.x + hh.y * 0.3) * (k < 1.0 ? -side * 0.17 * smoothstep(0.25, 0.9, k) : side * 0.10 * smoothstep(1.35, 1.0, k));
}

float4 main(float2 uv : TEXCOORD0) : COLOR0
{
    float2 q = (uv - Center) / Radius;
    float r = length(q);
    float z = sqrt(saturate(1.0 - r * r));
    float3 P = float3(q.x, -q.y, z);
    float ct = cos(Tilt), st = sin(Tilt);
    float3 Pz = float3(P.x * ct - P.y * st, P.x * st + P.y * ct, P.z);
    float cp = cos(Pitch), sp = sin(Pitch);
    float3 Pt = float3(Pz.x, Pz.y * cp - Pz.z * sp, Pz.y * sp + Pz.z * cp);
    float lat = asin(clamp(Pt.y, -0.999, 0.999));
    float lonW = atan2(Pt.x, Pt.z) - Time * 0.006;
    float2 ps = float2(lonW / PI, lat / PI * 2.0);
    float polar = smoothstep(1.20, 1.45, abs(lat));
    float polar2 = smoothstep(1.05, 1.42, abs(lat)) * 0.85;
    float grain = TexE(ps * 21.0 + 0.27).x;
    float fine = TexE(ps * 9.0 + 0.7).z;
    float fine2 = TexE(ps * 17.0 + 0.2).x;

    float2 sw = float2(TexE(ps * Wrap(1.0) + Seed * 0.05).y, TexE(ps * Wrap(1.0) + 0.53).z) - 0.5;
    sw += (float2(TexE(ps * 4.0 + 0.61).x, TexE(ps * 4.0 + 0.09).y) - 0.5) * 0.30;
    float2 sq = ps + sw * (Style > 2.5 ? 0.14 : 0.24) * (1.0 - polar);
    float n1 = TexE(sq * Wrap(1.1) + Seed * 0.23).x;
    float n2 = TexE(sq * Wrap(3.0) + 0.71).y;
    float n3 = (grain - 0.5) * 0.5 + (TexE(ps * Wrap(6.0) + 0.19).y - 0.5) * 0.6;
    float3 base;
    if (Style < 1.5)
    {
        base = lerp(ColDark.rgb, ColLight.rgb, smoothstep(0.30, 0.68, n1 * 0.55 + n2 * 0.45 + n3 * 0.12));
        float2 cw = sw * 0.75 + (float2(TexE(ps * 6.0 + 0.6).z, TexE(ps * 6.0 + 0.15).x) - 0.5) * 0.42;
        float v1 = VorEdge(ps * 5.5 + Seed * 0.7 + cw, 11.0);
        float v2 = VorEdge(ps * 12.0 + Seed * 1.3 + cw * 1.5 + 5.0, 24.0);
        float zn = smoothstep(0.22, 0.46, TexE(ps * Wrap(1.3) + Seed * 0.11).z);
        float wid = 0.035 + 0.075 * TexE(ps * Wrap(4.0) + 0.37).x;
        float vein = max(smoothstep(wid, wid * 0.3, v1 + n3 * 0.025), smoothstep(0.050, 0.012, v2) * 0.85 * smoothstep(0.38, 0.62, n2));
        base = lerp(base, ColCrack.rgb, saturate(vein * zn) * (1.0 - polar2) * 0.90);
    }
    else if (Style < 2.5)
    {
        // soft, faint washes: hard-edged spots read as blotchy
        base = lerp(ColDark.rgb, ColLight.rgb, smoothstep(0.28, 0.70, n1 + n3 * 0.10));
        float a = smoothstep(0.42, 0.72, n1 * 0.55 + n2 * 0.45 + n3 * 0.18);
        float b = smoothstep(0.52, 0.76, TexE(sq * Wrap(2.3) + Seed * 0.41).z * 0.75 + 0.125 + n3 * 0.20);
        base = lerp(base, ColRegion.rgb, a * (1.0 - polar2) * 0.55);
        base = lerp(base, ColAccent.rgb, b * (1.0 - polar2) * 0.40);
    }
    else if (Style < 3.5)
    {
        float t1 = smoothstep(0.22, 0.78, n1 + n3 * 0.18);
        float t2 = smoothstep(0.36, 0.70, n2 + n3 * 0.30);
        base = lerp(ColDark.rgb, ColLight.rgb, t1);
        base = lerp(base, ColBright.rgb, t2 * smoothstep(0.35, 0.75, TexE(sq * Wrap(2.0) + Seed * 0.37).z + n3 * 0.30) * 0.70);
        base = lerp(base, ColRegion.rgb, smoothstep(0.48, 0.70, TexE(sq * Wrap(1.6) + 0.13).y + n3 * 0.25) * 0.28);
        base = lerp(base, ColAccent.rgb, smoothstep(0.73, 0.80, TexE(sq * Wrap(4.0) + 0.91).z + n3 * 0.20) * 0.55);
    }
    if (Style > 3.5)
    {
        // Torn dark rifts on smooth ice (2027-01-01 mock-ups, all three picked): 4 open rifts, 5 wider with rust, 6 fine vein clusters.
        float rusty = step(4.5, Style) * step(Style, 5.5);
        float fineV = step(5.5, Style);
        float2 jit = float2(TexE(ps * Wrap(8.0) + Seed * 0.07).x, TexE(ps * Wrap(8.0) + 0.44).y) - 0.5;
        float2 rq = ps + (sw * 0.30 + jit * 0.04) * (1.0 - polar);
        float freq = lerp(0.9, 2.0, fineV);
        float region = TexE(rq * Wrap(1.4) + Seed * 0.31).z;
        float m = smoothstep(0.40, 0.62, region);
        float r1 = abs(TexE(rq * Wrap(freq) + Seed * 0.17).x - 0.5);
        float r2 = abs(TexE(rq * Wrap(freq * 2.2) + Seed * 0.53).y - 0.5);
        float sw1 = TexE(ps * Wrap(2.6) + Seed * 0.61).z;
        float wv = lerp(0.050, 0.075, rusty) * (1.0 - 0.25 * fineV) * (0.15 + 2.2 * sw1 * sw1) * (0.10 + m * 1.5);
        float k = smoothstep(wv, wv * 0.7, r1);
        k = max(k, smoothstep(wv * 0.65, wv * 0.4, r2) * m);
        float speck = TexE(rq * Wrap(5.0) + Seed * 0.29).x;
        k = max(k, smoothstep(0.80, 0.84, speck) * m);
        base = lerp(ColDark.rgb, ColLight.rgb, smoothstep(0.34, 0.66, n1 + n3 * 0.16));
        base *= 1.0 + 0.07 * smoothstep(0.55, 0.62, TexE(sq * Wrap(5.0) + 0.37).y);
        float rust = smoothstep(0.62, 0.70, TexE(rq * Wrap(2.2) + Seed * 0.47).x + n3 * 0.06) * smoothstep(0.35, 0.65, region + 0.05);
        base = lerp(base, ColAccent.rgb, rust * (rusty + fineV * 0.3) * (1.0 - polar2) * 0.9);
        base = lerp(base, ColCrack.rgb, smoothstep(wv * 2.6, wv, r1) * m * 0.20 * (1.0 - polar2));
        float3 deep = ColCrack.rgb * lerp(1.0, 0.6, smoothstep(0.45, 0.62, TexE(ps * Wrap(9.0) + 0.81).z));
        base = lerp(base, deep, k * (1.0 - polar2));
        float2 cp2 = ps + sw * 0.02;
        base *= 1.0 + (Craters(cp2 * 13.0 + Seed, 26.0) + Craters(cp2 * 29.0 + Seed * 2.0, 58.0) * 0.8) * (1.0 - polar);
        base *= 1.0 + (grain - 0.5) * 0.22;
    }
    base *= 0.96 + 0.08 * fine2 + 0.05 * (fine - 0.5);

    float ndl = dot(P, normalize(float3(-0.3, 0.3, 0.9)));
    float lit = lerp(0.05, 1.0, smoothstep(-0.18, 0.72, ndl));
    float limb = 0.80 + 0.20 * pow(max(z, 0.001), 0.5);
    float edge = 1.0 - smoothstep(0.985, 1.0, r);
    return float4(saturate(base * lit * limb) * edge, edge);
}
