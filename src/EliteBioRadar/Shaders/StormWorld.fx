// Icy worlds under a thick atmosphere, drawn from the 2027-01-01 game shots (ps_3_0): raised crumbly dark ground in chains, long thin cracks, a pale
// veil drawn out along the wind, and soft lumpy storms (some trailing curved bands) that everything on the ground bends round. No spiral pinwheels:
// the game has none. Its own shader because AtmoWorld.fx is full of other styles.
sampler2D Input : register(s0);   // unused (required by WPF)
sampler2D Even  : register(s1);   // tileable value noise without row and column bands

float  Time : register(c0);
float  Seed : register(c1);
float2 Center : register(c2);
float2 Radius : register(c3);
float4 Surf0 : register(c4);
float4 Surf1 : register(c5);
float4 HazeCol : register(c6);
float4 GlowCol : register(c7);
float  HazeAmt : register(c8);
float  Tilt : register(c9);
float  Pitch : register(c10);
float3 LightDir : register(c11);
float  RimAmt : register(c12);
// Storms: xyz = place on the globe, w = size (negative = trails bands, 0 = none).
float4 Storm0 : register(c13);
float4 Storm1 : register(c14);
float4 Storm2 : register(c15);
float4 Storm3 : register(c16);
float4 Storm4 : register(c17);

float3 Tap(float2 uv) { return tex2Dlod(Even, float4(frac(uv), 0, 0)).rgb; }

// Noise on the sphere without seams or pinched poles: the tile read along the three axes and blended. Three independent fields.
float3 T3(float3 p, float3 w)
{
    float3 v = Tap(p.yz * 0.25) * w.x + Tap(p.zx * 0.25 + 0.37) * w.y + Tap(p.xy * 0.25 + 0.71) * w.z;
    return 0.5 + (v - 0.5) * (0.75 / length(w));
}

// Raised dark ground. f is the place on the globe after the wind has bent it.
float Ground(float3 f, float3 w)
{
    float3 wp = f + 0.16 * (T3(f * 4.0, w) - 0.5);
    float cl = smoothstep(0.55, 0.70, T3(wp * float3(2.2, 5.5, 2.2) + 2.0, w).x);
    float3 fine = T3(wp * float3(11.0, 17.0, 11.0), w);
    float3 ridge = T3(f * 19.0 + 3.0, w);
    float d = fine.x + (ridge.y - 0.5) * 0.45;
    float m = smoothstep(0.57, 0.63, d + (cl - 0.5) * 0.25);
    return m * smoothstep(0.02, 0.30, cl) * (0.35 + 1.3 * max(0.0, ridge.z - 0.25));
}

// Everything drawn on the ground bends round the storms.
float3 Bend(float3 p, float4 s)
{
    float size = abs(s.w);
    if (size < 0.001) return p;
    float d = distance(p, s.xyz) / (size * 2.6);
    float a = (s.y >= 0.0 ? 0.55 : -0.55) * exp(-d * d * 1.4) * step(d, 1.8);
    float ca = cos(a), sa = sin(a);
    return p * ca + cross(s.xyz, p) * sa + s.xyz * dot(s.xyz, p) * (1.0 - ca);
}

// One storm: x = height of the cloud, y = how dark the collar and bands round it are.
float2 StormAt(float3 p, float4 s, float nz, float nz2, float bandN)
{
    float size = abs(s.w);
    if (size < 0.001 || dot(p, s.xyz) < 0.6) return float2(0.0, 0.0);
    float3 e1 = normalize(cross(float3(0, 1, 0), s.xyz)), e2 = cross(s.xyz, e1);
    float2 q = float2(dot(p, e1), dot(p, e2)) / size;
    float hm = s.y >= 0.0 ? 1.0 : -1.0;
    float rr = length(q);
    float H, D;
    if (s.w > 0.0)
    {
        float r = length(q * float2(1.0, 1.25)) + nz * 0.8 + nz2 * 0.35;
        float swirl = sin(atan2(q.y, q.x) * 2.0 * hm + rr * 8.0 + nz * 5.0);
        H = smoothstep(0.95, 0.15, r) * (0.8 + 0.12 * swirl);
        D = smoothstep(1.75, 1.05, r) * smoothstep(0.45, 0.95, r) * (0.85 + 0.6 * nz2) + smoothstep(0.16, 0.03, rr) * 0.5;
        float band = smoothstep(0.55, 0.9, sin(rr * 9.0 + atan2(q.y, q.x) * hm * 1.5 + nz * 4.0)) * smoothstep(2.5, 1.8, r) * smoothstep(1.1, 1.6, r) * smoothstep(0.45, 0.65, bandN);
        D += band * 0.7;
        H += band * 0.12;
    }
    else
    {
        float a = 0.30 * hm, ca = cos(a), sa = sin(a);
        float2 e = float2(ca * q.x + sa * q.y, -sa * q.x + ca * q.y);
        float r = length(float2(e.x * 0.62, (e.y - 0.08 * e.x * e.x * hm) * 1.5)) + nz * 0.8 + nz2 * 0.35;
        float swirl = sin(e.y * 9.0 + e.x * 2.0 + nz * 6.0);
        H = smoothstep(0.95, 0.15, r) * (0.8 + 0.10 * swirl);
        D = smoothstep(1.65, 1.0, r) * smoothstep(0.45, 0.95, r) * (0.85 + 0.6 * nz2);
        float span = smoothstep(-2.4, -1.2, e.x) * smoothstep(5.2, 1.0, e.x);
        float base = e.y - hm * (0.85 - 0.05 * (e.x + 0.4) * (e.x + 0.4)) + nz * 0.5 + nz2 * 0.25;
        float broken = smoothstep(0.32, 0.62, bandN);
        float s0 = smoothstep(0.17, 0.0, abs(base)) * span * broken;
        float s1 = smoothstep(0.17, 0.0, abs(base - hm * (0.34 - 0.008 * (e.x + 0.4) * (e.x + 0.4)))) * span * (1.0 - broken * 0.6);
        float s2 = smoothstep(0.17, 0.0, abs(base - hm * (0.68 - 0.016 * (e.x + 0.4) * (e.x + 0.4)))) * span * broken;
        D += s0 * 1.0 + s1 * 0.8 + s2 * 0.6;
        H += (s0 + s1 + s2) * 0.22;
    }
    return float2(H, D);
}

float Crack(float3 p, float k, float nz, float nz2, float patchy)
{
    float3 d = normalize((frac(sin(float3(k * 12.9 + Seed, k * 78.2 + Seed, k * 37.7 + Seed)) * 43758.5453) - 0.5) * float3(1.0, 0.25, 1.0));
    float offset = (frac(sin(k * 91.7 + Seed * 3.1) * 24634.6345) - 0.5) * 0.9;
    float v = dot(p, d) - offset + nz * 0.05 + nz2 * 0.008;
    return (1.0 - smoothstep(0.0012, 0.0045, abs(v))) * patchy;
}

float3 ToBody(float3 v)
{
    float ct = cos(Tilt), st = sin(Tilt);
    float3 a = float3(v.x * ct - v.y * st, v.x * st + v.y * ct, v.z);
    float cp = cos(Pitch), sp = sin(Pitch);
    float3 b = float3(a.x, a.y * cp - a.z * sp, a.y * sp + a.z * cp);
    float spin = -Time * 0.010, cs = cos(spin), ss = sin(spin);
    return float3(b.x * cs + b.z * ss, b.y, -b.x * ss + b.z * cs);
}

float4 main(float2 uv : TEXCOORD0) : COLOR0
{
    float2 q = (uv - Center) / Radius;
    float r = length(q);
    float z = sqrt(saturate(1.0 - r * r));
    float3 P = float3(q.x, -q.y, z);
    float3 L = normalize(LightDir);
    float3 p = ToBody(P);
    float3 w = p * p * p * p + 0.001;
    w /= w.x + w.y + w.z;
    float3 Lb = ToBody(L);
    float3 tl = normalize(Lb - p * dot(Lb, p) + 0.0001);

    float3 ice = lerp(lerp(Surf0.rgb, Surf1.rgb, 0.68), HazeCol.rgb, HazeAmt * 0.7);
    float3 rock = ice * float3(0.66, 0.65, 0.79);
    float3 cloud = ice * float3(0.89, 0.88, 0.99);

    float3 f = Bend(Bend(Bend(Bend(Bend(p, Storm0), Storm1), Storm2), Storm3), Storm4);
    float3 seeded = f + frac(Seed * float3(0.137, 0.291, 0.173)) * 4.0;

    float3 col = ice * (0.95 + 0.10 * T3(p * 4.0 + Seed, w).y);
    float grain = T3(seeded * 13.0, w).x - T3((seeded + tl * 0.006) * 13.0, w).x;
    col *= 1.0 + grain * 0.16;

    float m = Ground(seeded, w);
    float mt = Ground(seeded + tl * 0.004, w);
    float ms = Ground(seeded + tl * 0.011, w);
    col = lerp(col, rock * (0.92 + 0.2 * T3(seeded * 20.0, w).y), saturate(m * 1.5) * 0.93);
    col *= 1.0 + clamp((m - mt) * 1.25, -0.34, 0.30);
    col *= 1.0 - saturate(ms - m) * 0.22;

    float3 n7 = T3(p * 7.0 + Seed, w) - 0.5;
    float3 n30 = T3(p * 18.0 + Seed, w) - 0.5;
    float patchy = smoothstep(0.40, 0.55, T3(p * 1.7 + Seed * 0.3, w).z);
    float ck = max(max(Crack(p, 1.0, n7.x, n30.x, patchy), Crack(p, 2.0, n7.y, n30.y, 1.0 - patchy)), max(Crack(p, 3.0, n7.z, n30.z, patchy), Crack(p, 4.0, n7.x, n30.y, 1.0 - patchy)));
    ck = max(ck, max(Crack(p, 5.0, n7.y, n30.x, patchy), Crack(p, 6.0, n7.z, n30.y, patchy)));
    col *= 1.0 - ck * 0.34;

    float3 v = seeded + 0.3 * (T3(seeded * 3.0 + 11.0, w) - 0.5);
    float veil = smoothstep(0.47, 0.74, T3(v * float3(3.0, 9.0, 3.0) + 5.0, w).x) * 0.75 + smoothstep(0.55, 0.78, T3(v * float3(7.0, 22.0, 7.0), w).y) * 0.35;
    col = lerp(col, ice * 1.07, min(veil, 0.72));

    float nz = T3(p * 14.0 + Seed, w).x - 0.5;
    float nz2 = T3(p * 22.0, w).y - 0.5;
    float bandN = T3(p * float3(9.0, 24.0, 9.0) + 3.0, w).z;
    float3 ps = p + tl * 0.012;
    float2 s = StormAt(p, Storm0, nz, nz2, bandN) + StormAt(p, Storm1, nz, nz2, bandN) + StormAt(p, Storm2, nz, nz2, bandN) + StormAt(p, Storm3, nz, nz2, bandN) + StormAt(p, Storm4, nz, nz2, bandN);
    float2 st = StormAt(ps, Storm0, nz, nz2, bandN) + StormAt(ps, Storm1, nz, nz2, bandN) + StormAt(ps, Storm2, nz, nz2, bandN) + StormAt(ps, Storm3, nz, nz2, bandN) + StormAt(ps, Storm4, nz, nz2, bandN);
    col = lerp(col, rock * 0.98, saturate(s.y) * 0.82);
    col = lerp(col, cloud * (0.97 + 0.1 * (nz2 + 0.5)), smoothstep(0.0, 0.75, s.x) * 0.94);
    col *= 1.0 + clamp((s.x - st.x) * 0.55 + (saturate(s.y) - saturate(st.y)) * 0.22, -0.25, 0.22);

    // ---------------- lighting, limb and halo (as in AtmoWorld.fx) ----------------
    float ndl = dot(P, L);
    col *= lerp(0.10, 1.0, smoothstep(-0.28, 0.80, ndl)) * (0.70 + 0.30 * sqrt(z));
    float rimGlow = pow(1.0 - z, 2.4 + (RimAmt - 1.0) * 1.2) * saturate(ndl * 0.8 + 0.45) * (0.45 + 0.55 * HazeAmt);
    col += GlowCol.rgb * rimGlow * RimAmt;

    float2 dirOut = q / max(r, 1e-3);
    float side = saturate(dot(float2(dirOut.x, -dirOut.y), normalize(L.xy + 1e-4)) * 0.5 + 0.6);
    float halo = exp(-max(r - 1.0, 0.0) * 24.0) * 0.50 * side * (0.55 + 0.45 * HazeAmt);
    float edge = 1.0 - smoothstep(0.985, 1.0, r);
    col += (frac(sin(dot(uv, float2(12.9898, 78.233)) * 977.0) * 43758.5453) - 0.5) * (1.5 / 255.0);
    float3 rgb = saturate(col) * edge + GlowCol.rgb * halo * (1.0 - edge);
    float alpha = saturate(edge + halo * (1.0 - edge));
    return float4(min(rgb, alpha + 0.0001), alpha);
}
