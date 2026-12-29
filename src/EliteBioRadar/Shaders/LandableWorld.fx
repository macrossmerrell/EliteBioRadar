// Landable rocky world shader (ps_3_0) for WPF ShaderEffect - landable High Metal Content bodies
// first. Compiled with Shaders\compile.ps1 -> LandableWorld.ps.
//
// Built from real in-game references of airless / very thin-atmosphere bodies: sharp-edged
// highland and basin patches, fine regolith grain, rust-coloured streaks, pale frost/regolith
// patches, impact craters (some with bright radial rays), glowing orange flecks on magma-volcanic
// bodies, hard terminator and a barely-there limb haze. Noise comes from the shared tileable
// texture (sampler 1).

sampler2D Input : register(s0);   // unused (required by WPF)
sampler2D Noise : register(s1);   // tileable value-noise, R/G/B = three independent fields
sampler2D Even  : register(s2);   // the same noise without its column and row bands (ground shading only)

float  Time      : register(c0);   // seconds
float  Seed      : register(c1);
float2 Center    : register(c2);   // sphere centre in element UV
float2 Radius    : register(c3);   // sphere radius in element UV
float4 ColLight  : register(c4);   // highland tone, sRGB 0..1
float4 ColDark   : register(c5);   // basin tone
float4 ColAccent : register(c6);   // rust streaks
float4 ColBright : register(c7);   // pale regolith patches
float4 ColIce    : register(c8);   // frost
float4 ColHot    : register(c9);   // glowing flecks
float  Contrast  : register(c10);  // 0.4..1.4 highland/basin contrast
float  CraterAmt : register(c11);  // 0..1 how many craters
float  RayAmt    : register(c12);  // 0..1 share of craters with bright rays
float  RustAmt   : register(c13);  // 0..1
float  BrightAmt : register(c14);  // 0..1 pale patches (0 = none)
float  IceAmt    : register(c15);  // 0..1 frost (0 = none)
float  HotAmt    : register(c16);  // 0..1 glowing flecks (0 = none)
float  AtmGlow   : register(c17);  // 0..1 thin-atmosphere rim (0 = airless)
float  Tilt      : register(c18);
float  Pitch     : register(c19);
float3 LightDir  : register(c20);  // normalized, view space
float  Mottle    : register(c21);  // pattern scale multiplier
float  SpecAmt   : register(c22);  // 0..1 glossy sun-glint (icy surfaces are shiny, bare rock is not)
float  LineFine  : register(c24);  // 0..1 thin, wandering, broken cracks plus a second set of hairline cracks (0 = the bold arcs)
float  LineAmt   : register(c23);  // 0..1 long thin fracture lines drawn in ColIce (icy crevasses; 0 = none)
float  Flow      : register(c25);  // extra turn of the whole surface in radians, added to the slow Time spin (the descent drives it so the ground streams toward the viewer)
float4 Crust     : register(c26);  // icy crust (2026-12-03): x = lineae (belts of fine near-parallel scratches, drawn in ColIce), y = coloured regions in ColRegion, z = smooth the cloudy mottle (0 = as before)
float4 ColRegion : register(c27);  // icy crust: colour of the large regions (orange, salmon, tan)
float4 CrackP    : register(c28);  // icy cracks (2026-12-19): x = crack network share (zones of thin smooth cracks), y = long straight fractures, z = width scale, w = brown stains along the fractures
float4 ColCrack  : register(c29);  // colour of those cracks
float4 ColStain  : register(c30);  // colour of the stains
float  CrackStyle : register(c31); // icy cracks drawn as: 0 = the old long arcs, 1 = clusters of short wandering cracks, 2 = fine network with a few long curves, 3 = clusters (with pale ray craters)
float  Haze       : register(c32); // 0..1 argon veil: the ground is seen through a flat grey-teal haze, as from space in game (2026-12-27)
float  Branch     : register(c33); // 0..1 branching tan patches on two-tone ice (2026-12-29)
float  Drift      : register(c34); // 0 = none, 1 = grey drift ice, 2 = drift ice with two great ray craters (2026-12-29)

static const float PI  = 3.14159265;
static const float TAU = 6.28318531;
static float FPX = 0.0;   // on-screen size of one pixel in the ps (longitude/latitude) units, set in main
// 2026-12-20: how well a noise read at frequency F is resolved at this render size (1 = fully, 0 = finer than a pixel). The 256 px noise texture read at 9, 17 or 41 times its size is
// finer than a pixel on a 440 px disc and aliased into a pixel-level jitter ("ground mesh over-done"); such reads now fade to their mean when the disc is small and keep their detail when it is large.
float Res(float F) { return 1.0 - smoothstep(0.5, 2.0, F * FPX * 16.0); }

// ps.x runs -1..1 round the globe, so a noise read repeats cleanly only if it is stretched by a multiple of 0.5 east to west; any other value leaves a
// vertical line down the longitude where the two ends meet (seen 2026-12-27). Only the east-west stretch is rounded; north-south keeps k.
float2 Wrap(float k) { return float2(max(1.0, round(k * 2.0)) * 0.5, k); }

float3 TexE(float2 p)
{
    return tex2D(Even, frac(p)).rgb;
}

float3 Tex(float2 p)
{
    return tex2D(Noise, frac(p)).rgb;
}

// F2 - F1 distance of a wrapped cellular field (2026-12-19): 0 along the edges between cells, so thin smooth lines there are a polygonal crack network. period is the number of cells round the globe.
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

float4 main(float2 uv : TEXCOORD0) : COLOR0
{
    float2 q = (uv - Center) / Radius;
    float r2 = dot(q, q);
    float r  = sqrt(r2);
    float z  = sqrt(saturate(1.0 - r2));
    float3 P = float3(q.x, -q.y, z);

    float ct = cos(Tilt), st = sin(Tilt);
    float3 Pz = float3(P.x * ct - P.y * st, P.x * st + P.y * ct, P.z);
    float cp = cos(Pitch), sp = sin(Pitch);
    float3 Pt = float3(Pz.x, Pz.y * cp - Pz.z * sp, Pz.y * sp + Pz.z * cp);

    float lat = asin(clamp(Pt.y, -0.999, 0.999));
    float spin = Time * 0.006 + Flow;
    float lonW = atan2(Pt.x, Pt.z) - spin;
    float2 ps = float2(lonW / PI, lat / PI * 2.0);
    FPX = max(length(ddx(ps)), length(ddy(ps))); if (FPX > 0.1) FPX = 0.0;   // 0 across the longitude seam
    float polar = smoothstep(1.20, 1.45, abs(lat));       // hide the lat/lon pinch at the poles
    float polar2 = smoothstep(1.05, 1.42, abs(lat)) * 0.85;   // fade the fine detail out toward the pole, where the mapping streaks into a star: later and not fully, so the top is not a flat smooth cap

    // ---------------- terrain ----------------
    // Patch shapes (2026-12-13, option C against real shots): the terrain is read through a warped copy of the surface so patches flow and swirl,
    // edges are soft in places and sharp in others, bright patches gather in some areas, and large regions take a third tone.
    // Rocky and high-metal bodies only (Crust.w): on the icy looks marked right it put blotches over smooth ice.
    float shapes = Crust.w;
    float2 warp = float2(TexE(ps + Seed * 0.07).x, TexE(ps + float2(0.5, 0.3) + Seed * 0.11).y) - 0.5;
    warp += (float2(Tex(ps * 4.0 + 0.2).y, Tex(ps * 4.0 + 0.8).z) - 0.5) * 0.28;
    float2 pw = ps + warp * 0.55 * (1.0 - polar) * shapes;
    float big   = TexE(pw * Wrap(0.8 * Mottle) + Seed * 0.13).x;
    float mid   = lerp(TexE(pw * Wrap(2.2 * Mottle) + 0.31).y, 0.5, polar2);
    float fine  = lerp(lerp(0.5, Tex(ps * 9.0 + 0.7).z, Res(9.0)), 0.5, polar2);
    float fine2 = lerp(lerp(0.5, Tex(ps * 17.0 + 0.2).x, Res(17.0)), 0.5, polar2);
    float reg   = lerp(big * 0.6 + mid * 0.4, 0.5, polar);

    // Sharp-edged highlands vs basins, with ragged edges: the game's patches break up into fine fingers and islands (fine noise nudges the threshold).
    float edgeW = 0.04 + 0.10 / (0.5 + Contrast);
    float regE = reg + (fine - 0.5) * 0.16 + (fine2 - 0.5) * 0.09;
    edgeW *= lerp(1.0, lerp(0.35, 4.0, smoothstep(0.38, 0.66, TexE(ps + 0.4 + Seed * 0.05).z)), shapes);
    float hl = smoothstep(0.50 - edgeW, 0.50 + edgeW, regE);
    // Less cloudy mottle (2026-12-12): icy crust looks keep their own Crust.z; the others are smoothed by 0.6. The lifting of the basins toward
    // the light tone is held back on high-contrast looks (none from Contrast 0.9 up), so strong dark patches are not washed out.
    float soft = (Crust.z > 0.0) ? Crust.z : 0.6;
    float lift = (Crust.z > 0.0) ? Crust.z : 0.6 * saturate((0.9 - Contrast) / 0.45);
    float3 base = lerp(ColDark.rgb, ColLight.rgb, hl);
    base = lerp(lerp(ColDark.rgb, ColLight.rgb, 0.5), base, saturate(Contrast));
    base *= lerp(1.0, 0.86 + 0.28 * mid, saturate(Contrast + 0.25) * (1.0 - soft));   // low-contrast looks stay smooth; soft smooths it further
    base *= lerp(0.94 + 0.12 * fine2, 1.0, soft * 0.7);
    base = lerp(base, ColLight.rgb, lift * 0.45 * (1.0 - hl));   // smoothed looks: the basins are a fainter shade darker

    float lg = TexE(pw * 0.5 + Seed * 0.31).y * 0.75 + TexE(pw * 2.0 + 0.6).z * 0.25;
    float3 third = lerp(ColAccent.rgb, ColDark.rgb, 0.35);
    base = lerp(base, third * (0.9 + 0.2 * mid), smoothstep(0.52, 0.60, lg + (fine - 0.5) * 0.10) * 0.65 * (1.0 - polar2) * shapes * saturate(Contrast * 1.6 - 0.4) * lerp(0.35, 1.0, saturate(RustAmt * 2.0)));

    // Rust streaks: contour lines of a warped field.
    float rz = Tex(ps * Wrap(3.0 * Mottle) + float2(0.5, 0.1) + (mid - 0.5) * 0.6).z;
    float ridge = 1.0 - abs(rz * 2.0 - 1.0);
    // (was smoothstep(0.86, 0.96) at 0.85 strength: on pale and white looks the contour lines read as a layer of black pepper over the whole disc; now thinner, fewer and softer)
    float rust = smoothstep(0.915, 0.975, ridge) * RustAmt * (1.0 - hl * 0.4) * (1.0 - polar2);
    // 2026-12-03: the game's accent marks are clusters of fine sharp grains, not smooth strokes: the streaks break up into grains, and a ragged cluster of
    // grains surrounds them (real: Eafots QD-S b31-1 1 a and 1 d, b31-3 C 1). Tagged "patches" on nearly every verdict pair.
    float grain = lerp(0.5, Tex(ps * 41.0 + 0.27).x, Res(41.0));
    float rhalo = smoothstep(0.80, 0.93, ridge) * RustAmt * (1.0 - hl * 0.4) * (1.0 - polar2);
    rust = max(rust * lerp(0.55, 1.0, step(0.40, grain)), rhalo * step(0.66, grain) * 0.9);
    base = lerp(base, ColAccent.rgb, rust * 0.60);

    // Long fracture lines (icy crevasses): arcs of random great circles, wobbled by noise, broken into
    // segments and varying in width, drawn in ColIce. Rotates with the planet.
    float3 Pr = float3(Pt.x * cos(spin) - Pt.z * sin(spin), Pt.y, Pt.x * sin(spin) + Pt.z * cos(spin));   // turns the same way as the terrain (lonW above)
    float lines = 0.0;
    if (CrackStyle < 0.5)
    for (int ci = 0; ci < 7; ci++)
    {
        float3 hn = frac(sin(float3(Seed * 3.7 + ci * 12.9, Seed * 8.1 + ci * 7.3, Seed * 1.3 + ci * 21.7))
                         * float3(43758.5, 22578.1, 31415.9));
        float3 N = normalize(hn * 2.0 - 1.0 + 1e-3);
        float wob = (Tex(ps * Wrap(1.6) + ci * 0.37).x - 0.5) * 0.12 + (Tex(ps * 4.5 + ci * 0.19).y - 0.5) * 0.02;
        // LineFine: thin, wandering, broken cracks (many fine fractures) instead of a few bold near-straight arcs.
        wob += LineFine * ((Tex(ps * Wrap(3.1) + ci * 0.43).z - 0.5) * 0.20 + (Tex(ps * 9.0 + ci * 0.27).x - 0.5) * 0.05);
        float dcirc = abs(dot(Pr, N) + wob);
        float w = (0.014 + 0.012 * Tex(ps * 2.0 + ci * 0.51).z) * lerp(1.0, 0.30, LineFine);
        float seg = smoothstep(0.40, 0.62, Tex(ps * Wrap(2.2) + float2(ci * 0.31, 0.7)).y);
        seg = lerp(seg, smoothstep(0.46, 0.60, Tex(ps * 5.0 + float2(ci * 0.31, 0.7)).y), LineFine);
        lines += smoothstep(w, w * 0.35, dcirc) * seg;
    }
    if (LineFine > 0.0)
    {
        for (int cj = 0; cj < 6; cj++)
        {
            float3 hn2 = frac(sin(float3(Seed * 5.3 + cj * 9.1, Seed * 2.9 + cj * 17.3, Seed * 7.7 + cj * 3.9)) * float3(43758.5, 22578.1, 31415.9));
            float3 N2 = normalize(hn2 * 2.0 - 1.0 + 1e-3);
            float wob2 = (Tex(ps * Wrap(3.7) + cj * 0.29).x - 0.5) * 0.26 + (Tex(ps * 10.0 + cj * 0.13).y - 0.5) * 0.06;
            float d2 = abs(dot(Pr, N2) + wob2);
            float w2 = 0.0042 + 0.0028 * Tex(ps * 3.0 + cj * 0.47).z;
            float seg2 = smoothstep(0.50, 0.62, Tex(ps * 6.0 + float2(cj * 0.37, 0.2)).y);
            lines += smoothstep(w2, w2 * 0.35, d2) * seg2 * 0.85;
        }
    }
    // Crack styles (2026-12-27, the user: our straight arcs make star patterns, the game's cracks are short, wandering and clustered). One of the three per icy body.
    if (CrackStyle > 0.5 && (LineAmt > 0.0 || CrackP.y > 0.0))
    {
        float2 w1 = (float2(Tex(ps * 3.0 + Seed * 0.03).x, Tex(ps * 3.0 + 0.37).y) - 0.5) * 1.3 + (float2(Tex(ps * 11.0 + 0.6).z, Tex(ps * 11.0 + 0.15).x) - 0.5) * 0.45;
        float found = 0.0;
        if (CrackStyle > 1.5 && CrackStyle < 2.5)
        {
            float v1 = VorEdge(ps * 7.0 + Seed * 0.7 + w1, 14.0);
            float v2 = VorEdge(ps * 15.0 + Seed * 1.3 + w1 * 1.7 + 5.0, 30.0);
            float zn = smoothstep(0.36, 0.58, Tex(ps * Wrap(1.3) + Seed * 0.11).z);
            found = max(smoothstep(0.050, 0.012, v1), smoothstep(0.060, 0.015, v2) * 0.7) * zn;
            float longC = 0.0;
            for (int lc = 0; lc < 4; lc++)
            {
                float3 hc = frac(sin(float3(Seed * 6.1 + lc * 12.9, Seed * 3.3 + lc * 7.3, Seed * 9.7 + lc * 21.7)) * float3(43758.5, 22578.1, 31415.9));
                float dc = abs(dot(Pr, normalize(hc * 2.0 - 1.0 + 1e-3)) + (Tex(ps * 2.0 + lc * 0.37).x - 0.5) * 0.38 + (Tex(ps * 7.0 + lc * 0.19).y - 0.5) * 0.07);
                longC = max(longC, smoothstep(0.0075, 0.002, dc) * smoothstep(0.40, 0.58, Tex(ps * 4.0 + float2(lc * 0.31, 0.7)).y));
            }
            found = max(found, longC);
        }
        else
        {
            float v1 = VorEdge(ps * 9.0 + Seed * 0.7 + w1, 18.0);
            float v2 = VorEdge(ps * 16.0 + Seed * 1.9 + w1 * 1.5 + 3.0, 32.0);
            float zn = smoothstep(0.47, 0.60, Tex(ps * Wrap(2.3) + Seed * 0.11).z);              // the groups
            float s1 = smoothstep(0.42, 0.56, Tex(ps * 8.0 + 0.21).y);                           // short lengths, not whole cells
            float s2 = smoothstep(0.46, 0.58, Tex(ps * 13.0 + 0.67).x);
            found = max(smoothstep(0.075, 0.018, v1) * s1, smoothstep(0.080, 0.022, v2) * s2 * 0.8) * zn;
        }
        float3 lineCol = (LineAmt > 0.0) ? ColIce.rgb : ColCrack.rgb;
        base = lerp(base, lineCol, saturate(found) * (1.0 - polar2) * 0.88);
    }
    base = lerp(base, ColIce.rgb, saturate(lines) * LineAmt * (1.0 - polar) * 0.92);

    // Pale regolith patches, concentrated in the lighter ground.
    float bp = Tex(pw * Wrap(1.6 * Mottle) + 0.9).x * 0.6 + Tex(pw * 5.5 + 0.4).y * 0.4;
    float bthr = 0.78 - 0.20 * BrightAmt + (TexE(ps + 0.15 + Seed * 0.09).x - 0.5) * 0.45 * shapes;
    // Sharp, ragged edges (was a soft 0.07 ramp on two smooth fields: round blobs): fine noise roughens the outline, and just outside it the patch breaks into
    // a speckled fringe of grains, as the game's patches do.
    float bpE = bp + (fine - 0.5) * 0.10 + (fine2 - 0.5) * 0.08 + (grain - 0.5) * 0.06;
    float bcore = smoothstep(bthr, bthr + lerp(0.02, lerp(0.02, 0.14, smoothstep(0.4, 0.65, Tex(ps * 2.0 + 0.6).z)), shapes), bpE);
    float bfringe = smoothstep(bthr - 0.07, bthr, bpE) * step(0.60, lerp(0.5, Tex(ps * 29.0 + 0.53).y, Res(29.0)));
    float bmask = max(bcore, bfringe * 0.85) * step(0.001, BrightAmt) * (0.55 + 0.45 * hl) * (1.0 - polar2);
    base = lerp(base, ColBright.rgb * (0.90 + 0.10 * fine2), bmask * 0.90);

    // Icy crust (2026-12-03, from the Eafots QD-S b31-2 moons): the game's icy moons are bright crust crossed by belts of fine, nearly straight, nearly parallel
    // scratches (lineae), with wide orange-salmon or tan regions whose ground is itself full of scratches. Regions: a large-scale field with a grainy edge.
    float rmask = 0.0;
    if (Branch > 0.0)
    {
        // Branching patches (2026-12-29, from FL-S b10-1 3, the user's pick C): ragged tan regions that fray into thin branches, on ice of two tones.
        float2 bw = float2(Tex(ps * Wrap(1.0) + Seed * 0.03).y, Tex(ps * Wrap(1.0) + 0.41).z) - 0.5;
        float2 bq = ps + bw * 0.30 * (1.0 - polar);
        float breg = Tex(bq * Wrap(0.8) + Seed * 0.17).y;
        float bfine = (Tex(ps * Wrap(3.0) + 0.27).x - 0.5) * 0.6 + (grain - 0.5) * 0.4;
        float bv1 = 1.0 - abs(2.0 * Tex(bq * Wrap(1.8) + Seed * 0.29).x - 1.0);
        float bv2 = 1.0 - abs(2.0 * Tex(bq * Wrap(2.5) + 0.63).z - 1.0);
        float tan1 = smoothstep(0.55, 0.60, breg + bfine * 0.22);
        float tanV = max(smoothstep(0.82, 0.90, bv1 + bfine * 0.10) * smoothstep(0.34, 0.52, breg),
                         smoothstep(0.85, 0.93, bv2) * smoothstep(0.42, 0.54, breg));
        float btan = max(tan1, tanV) * (1.0 - 0.85 * smoothstep(0.60, 0.68, Tex(bq * Wrap(2.0) + 0.87).y)) * (1.0 - polar2);
        float tone2 = smoothstep(0.49, 0.53, Tex(bq * Wrap(1.4) + Seed * 0.41).x + bfine * 0.12);
        base = lerp(base, base * float3(0.83, 0.85, 0.87), tone2 * Branch);
        base = lerp(base, ColRegion.rgb * (0.88 + 0.18 * fine), btan * Branch * 0.95);
    }
    if (Crust.y > 0.0 && Branch <= 0.0)
    {
        float rf = Tex(ps * Wrap(0.7 * Mottle) + 0.15 + Seed * 0.07).y * 0.72 + Tex(ps * Wrap(3.2) + 0.8).x * 0.20 + (grain - 0.5) * 0.10;
        rmask = smoothstep(0.56, 0.64, rf) * (1.0 - polar2);
        base = lerp(base, ColRegion.rgb * (0.86 + 0.20 * fine), rmask * Crust.y * 0.88);
    }
    if (Crust.x > 0.0)
    {
        float lin = 0.0;
        for (int li = 0; li < 5; li++)
        {
            float3 hl3 = frac(sin(float3(Seed * 4.1 + li * 15.7, Seed * 6.3 + li * 5.9, Seed * 2.2 + li * 19.3)) * float3(43758.5, 22578.1, 31415.9));
            float3 NL = normalize(hl3 * 2.0 - 1.0 + 1e-3);
            float dl = dot(Pr, NL) + (Tex(ps * Wrap(1.3) + li * 0.41).x - 0.5) * 0.10;
            float belt = smoothstep(0.30, 0.08, abs(dl));                                  // each family fills a belt round its great circle
            float sl = dl * 46.0 + (Tex(ps * 3.5 + li * 0.23).y - 0.5) * 1.6;              // near-parallel scratches, wandering a little so they converge and split
            float idl = floor(sl);
            float keep = step(0.52, frac(sin(idl * 12.989 + li * 78.233 + Seed) * 43758.5));   // only some of the stripes are scratches
            float segl = smoothstep(0.42, 0.55, Tex(ps * Wrap(2.6) + float2(idl * 0.173, li * 0.31)).z);   // broken into lengths
            lin += smoothstep(0.16, 0.05, abs(frac(sl) - 0.5)) * keep * segl * belt;
        }
        lin = saturate(lin * (0.75 + 0.6 * rmask)) * (1.0 - polar);
        base = lerp(base, ColIce.rgb * (0.85 + 0.25 * fine2), lin * Crust.x * 0.85);
    }

    // Frost: favours the poles and low ground, ragged edges.
    float iceN = (Tex(ps * 3.0 + 0.6).x - 0.5) * 0.8 + (Tex(ps * 9.0 + 0.1).y - 0.5) * 0.25;   // not faded toward the poles: that is where the frost must show, and its coarse noise is not what streaks
    float ice = smoothstep(0.0, 0.10, IceAmt * (0.45 + abs(Pt.y) * 0.95) - 0.55 + iceN - hl * 0.10) * step(0.001, IceAmt);
    base = lerp(base, ColIce.rgb * (0.92 + 0.10 * fine2), ice * 0.92);

    // Icy cracks (2026-12-19, from Eafots KI-A b28-1 5 and 7 and IN-A b28-1 B 3 a): dark icy ground is crossed by a network of thin smooth black cracks that crowd into zones;
    // pale ice by long, thin, nearly straight fractures with brown rubble stains along them. The network is the contour lines of two warped noise fields, drawn a constant
    // width on screen (the distance to the contour is the field's distance from its level over its slope) so the edges are smooth at any size.
    if (CrackP.x > 0.0 || CrackP.y > 0.0)
    {
        float zoneN = smoothstep(lerp(0.58, 0.14, saturate(CrackP.x)), lerp(0.58, 0.14, saturate(CrackP.x)) + 0.16, Tex(ps * Wrap(1.2) + Seed * 0.05 + 0.30).z);
        float2 wpn = (float2(Tex(ps * 2.0 + 0.30).x, Tex(ps * 2.0 + 0.70).y) - 0.5) * 0.9;
        float vA = VorEdge(ps * 6.0 + Seed * 0.7 + wpn, 12.0);
        float vB = VorEdge(ps * 13.0 + Seed * 1.3 + wpn * 1.6 + 5.0, 26.0);
        float netW = 0.04 * CrackP.z;
        float net = max(smoothstep(netW, netW * 0.3, vA), smoothstep(netW * 1.2, netW * 0.35, vB) * 0.65 * zoneN) * zoneN * (1.0 - polar2) * step(0.001, CrackP.x);
        float fr = 0.0, dminF = 9.0;
        if (CrackStyle < 0.5)
        for (int fi = 0; fi < 12; fi++)
        {
            float3 hf = frac(sin(float3(Seed * 2.9 + fi * 11.3, Seed * 6.7 + fi * 5.9, Seed * 3.1 + fi * 17.1)) * float3(43758.5, 22578.1, 31415.9));
            float3 NF = normalize(hf * 2.0 - 1.0 + 1e-3);
            float dcf = abs(dot(Pr, NF) + (Tex(ps * Wrap(1.3) + fi * 0.33).x - 0.5) * 0.05 + (Tex(ps * 3.5 + fi * 0.17).y - 0.5) * 0.015);
            float segf = smoothstep(0.30, 0.42, Tex(ps * Wrap(2.2) + float2(fi * 0.29, 0.5)).y);
            float wf = 0.0075 * CrackP.z * (0.7 + 0.6 * Tex(ps * 2.0 + fi * 0.5).z);
            fr = max(fr, smoothstep(wf, wf * 0.3, dcf) * segf);
            dminF = min(dminF, lerp(9.0, dcf, step(0.3, segf)));
        }
        fr *= (1.0 - polar) * step(0.001, CrackP.y);
        float sn = Tex(ps * 5.5 + 0.20 + Seed * 0.03).x * 0.62 + Tex(ps * 17.0 + 0.60).y * 0.28 + Tex(ps * 47.0 + 0.30).z * 0.10;
        float stainM = smoothstep(0.575, 0.62, sn) * smoothstep(0.10, 0.015, dminF) * CrackP.w * (1.0 - polar2);
        base = lerp(base, ColStain.rgb * (0.85 + 0.30 * fine2), saturate(stainM) * 0.85);
        base = lerp(base, ColCrack.rgb, saturate(max(net, fr * CrackP.y)) * 0.88);
    }

    // ---------------- craters ----------------
    float shade = 1.0;
    float rays = 0.0;
    // Dark ray craters (2026-12-13, against real shots), rocky and high-metal only (Crust.w): the centre is ground coloured, the lines soft and
    // muted, and three such craters stand a third of a turn apart so one is always in view; pale rays on a dark-ray look are now rare.
    float paleBody = step(lerp(0.7, 0.92, Crust.w), frac(Seed * 0.6180339));
    float darkRaysG = step(RayAmt, 0.0) * (1.0 - paleBody);
    for (int i = 0; i < 9; i++)
    {
        float3 h = frac(sin(float3(Seed * 9.1 + i * 13.3, Seed * 4.7 + i * 27.9, Seed * 1.9 + i * 19.1))
                        * float3(43758.5, 22578.1, 31415.9));
        // The first crater is a guaranteed "feature" crater on every look that uses rays: real bodies nearly always show one big rayed crater (Qiedea IY-N c8-1 A 4 and A 5, ER-U d3-6 3 and 5, d3-7 3 a ...).
        float spread = darkRaysG * Crust.w;
        float first = (i == 0 || (spread > 0.5 && i < 3)) ? step(0.001, abs(RayAmt)) : 0.0;
        float exists = max(step(1.0 - 0.95 * CraterAmt, frac(h.z * 5.1 + 0.3)), first);
        float cLat = (h.x - 0.5) * (first > 0.5 ? 1.2 : 2.1);   // the feature crater stays nearer the middle of the disc than the limb
        float dLon = lonW - ((first * spread > 0.5) ? (Seed * 2.39 + i * 2.094) : (h.y * TAU - PI));
        dLon = (frac(dLon / TAU + 0.5) - 0.5) * TAU;
        float dx = dLon * cos(cLat);
        float dy = lat - cLat;
        // Small bowls: real rayed craters have a tiny bowl (the earlier ones were far too big).
        float R0 = lerp(0.035 + pow(h.z, 2.6) * 0.16, 0.07 + 0.05 * h.z, first) * lerp(1.0, 0.60, first * darkRaysG * Crust.w);
        float rr = sqrt(dx * dx + dy * dy) / R0;

        float bowl = smoothstep(1.0, 0.45, rr);
        float rim  = smoothstep(0.78, 1.0, rr) * smoothstep(1.28, 1.0, rr);
        // 12-06: only the feature crater keeps the dark bowl with a bright rim. On the other craters that symmetric disc-and-ring read as a raised dome ("Death Star",
        // Soul Sector NS-U c2-6 6 j), so they are a faint soft dip with no rim; the lit small craters below carry the crater detail.
        shade *= 1.0 - bowl * ((first > 0.5) ? lerp(0.36, 0.0, spread) : 0.10) * exists;
        shade -= rim * ((first > 0.5) ? lerp(-0.20, 0.10, spread) : 0.0) * exists;

        // Rays: many thin straight spokes, each with its own random length (a real rayed crater has about 40 of them, 1-3 px wide, running 2-3 crater
        // radii; the first version drew a few wide soft wedges). Negative RayAmt = dark spokes (HMC), positive = pale ones.
        float ang = atan2(dy, dx);
        float darkRays = darkRaysG;
        float nSp = 42.0;
        float tSp = ang / TAU * nSp + 0.5;                     // spoke cells are centred on whole numbers
        float iSp = floor(tSp);
        float3 rs = frac(sin(float3(iSp * 12.9898 + h.x * 78.233, iSp * 39.346 + h.y * 11.135, iSp * 73.156 + h.z * 51.7)) * 43758.5453);
        float da = (frac(tSp) - 0.5 + (rs.z - 0.5) * 0.5) * (TAU / nSp);   // angle off this spoke's slightly jittered centre
        float dperp = rr * R0 * abs(da);                       // sideways distance from the spoke line, in sphere radians
        float wSp = lerp(0.0045, lerp(0.0032, 0.0048, Crust.w), darkRays);
        // Spokes come in random groups of about 3-8: some groups are missing, some bunched, with their own length scale (the real ones are uneven).
        float gSp = floor(tSp / 5.5);
        float gr = frac(sin(gSp * 91.17 + h.y * 37.9 + h.x * 5.3) * 43758.5453);
        float lenSp = (2.0 + 4.0 * rs.y) * (0.6 + 0.8 * gr) * lerp(1.0, 1.7, first * darkRays * Crust.w);
        float wTap = wSp * lerp(1.7, 0.3, saturate((rr - 1.0) / max(lenSp - 1.0, 0.5)));   // each ray is wide at the crater and tapers to a point
        float spoke = lerp(1.0, 0.65 + 0.7 * Tex(ps * 23.0 + 0.4).x, Crust.w) * smoothstep(wTap * lerp(1.0, 2.0, Crust.w), wTap * lerp(0.35, -0.5, Crust.w), dperp) * step(0.30, rs.x) * step(0.25, gr) * smoothstep(lenSp, lenSp * 0.55, rr) * smoothstep(lerp(0.9, 0.75, Crust.w), lerp(1.3, 1.15, Crust.w), rr);
        float rayOn = max(step(1.0 - abs(RayAmt) * 0.55, frac(h.y * 3.7 + 0.11)), first);   // only some craters carry rays; the feature crater always does
        rays += spoke * rayOn * exists;
    }
    // Small craters: three layers of feature points on a 3D grid of the rotating sphere (no pole pinching; they turn with the planet). Each is a bowl with a raised
    // rim, lit from the light's side: the wall facing the light is dark, the far wall bright. Sizes about 11, 5 and 2.5 px on a 440 px disc; density follows CraterAmt.
    float3 Lw = normalize(LightDir);
    float cs = cos(spin), sn = sin(spin);
    float smallShade = 1.0;
    for (int k = 0; k < 3; k++)
    {
        float Ng = (k == 0) ? 6.0 : ((k == 1) ? 13.0 : 27.0);
        float3 gp = Pr * Ng + Seed * 3.1 + k * 7.7;
        float3 cell = floor(gp);
        float3 hh = frac(sin(float3(dot(cell, float3(127.1, 311.7, 74.7)), dot(cell, float3(269.5, 183.3, 246.1)), dot(cell, float3(113.5, 271.9, 124.6)))) * 43758.5453);
        float3 dd = gp - (cell + 0.3 + 0.4 * hh);
        float Rc = 0.13 + 0.17 * frac(hh.x * 17.0 + hh.y * 5.0);
        float pEx = (0.15 + 0.45 * CraterAmt) * ((k == 0) ? 1.0 : ((k == 1) ? 0.9 : 0.7));
        float ex = step(1.0 - pEx, frac(hh.z * 9.0 + 0.4));
        float t = length(dd) / Rc;
        float3 dv = float3(dd.x * cs + dd.z * sn, dd.y, -dd.x * sn + dd.z * cs);   // offset back out of the turning frame
        float3 d1 = float3(dv.x, dv.y * cp + dv.z * sp, -dv.y * sp + dv.z * cp);   // and out of the pitch and tilt, so it is in view space to compare with the light
        dv = float3(d1.x * ct + d1.y * st, -d1.x * st + d1.y * ct, d1.z);
        float2 rh = dv.xy / max(length(dv.xy), 1e-4);
        float slope = (t < 1.0 ? 1.1 * t : 0.0) - 1.6 * (t - 1.0) * exp(-(t - 1.0) * (t - 1.0) * 30.0);   // bowl wall rising outwards, then the rim falling off
        float wallLight = -slope * dot(rh, float2(Lw.x, Lw.y)) * 0.50 * smoothstep(2.0, 1.0, t);
        float bowlDark = smoothstep(1.0, 0.3, t) * 0.10;
        smallShade *= 1.0 + (wallLight - bowlDark) * ex;
    }
    shade *= lerp(1.0, smallShade, smoothstep(0.12, 0.40, z) * (1.0 - polar2 * 0.5));
    base *= shade;
    base = (darkRaysG > 0.5) ? lerp(base, base * lerp(0.68, 0.60, Crust.w), saturate(rays) * lerp(0.70, 0.90, Crust.w))
                          : lerp(base, base * 1.55 + 0.06, saturate(rays) * 0.85);

    // Grey drift ice (2026-12-29, from CF-U b9-0 3 a, the user's pick B): speckled pale drifts on two greys. Drift 2 adds two great ray craters.
    if (Drift > 0.0)
    {
        float2 dw = float2(Tex(ps * Wrap(1.0) + Seed * 0.05).y, Tex(ps * Wrap(1.0) + 0.53).z) - 0.5;
        dw += (float2(Tex(ps * 4.0 + 0.61).x, Tex(ps * 4.0 + 0.09).y) - 0.5) * 0.30;   // a finer second warp, or the noise grid showed as squared-off blocks
        float2 dq = ps + dw * 0.26 * (1.0 - polar);
        float speck = (Tex(ps * float2(4.5, 5.5) + dw * 0.35 + 0.19).y + TexE(float2(ps.x * 3.0 + ps.y * 2.3, ps.y * 3.7 - ps.x * 1.5) + dw * 0.2).x) * 0.8 - 0.8 + (grain - 0.5) * 0.25;   // two turned, warped copies: one plain repeat showed as a grid
        float band = TexE(dq * Wrap(0.9) + Seed * 0.23).x;
        float patchN = (TexE(dq * Wrap(2.6) + 0.71).y + TexE(float2(dq.x + dq.y, dq.y - dq.x * 0.5) * 3.0 + 0.33).z) * 0.5 - 0.5;   // a turned second copy hides the grid
        float drift = smoothstep(0.55, 0.65, band + patchN * 0.50 + speck * 0.45) * (1.0 - polar2);
        base = lerp(ColLight.rgb, ColDark.rgb, smoothstep(0.40, 0.62, TexE(dq * Wrap(1.7) + Seed * 0.47).z));
        base = lerp(base, ColBright.rgb, drift * 0.9);
        base *= 1.0 + speck * 0.20;
        if (Drift > 1.5)
        {
            for (int gc = 0; gc < 2; gc++)
            {
                float3 jit = frac(sin(float3(Seed * 5.7 + gc * 31.7, Seed * 3.9 + gc * 17.9, Seed * 8.3 + gc * 11.1)) * float3(43758.5, 22578.1, 31415.9)) - 0.5;
                float3 cn = normalize((gc == 0 ? float3(-0.62, 0.14, 0.78) : float3(0.04, -0.58, 0.81)) + jit * 0.30);
                float3 cu = normalize(cross(cn, float3(0.0, 1.0, 0.0)));
                float3 cv = cross(cn, cu);
                float ct2 = dot(Pr, cn);
                float th = acos(clamp(ct2, -1.0, 1.0));
                float crad = 0.075 - 0.01 * gc;
                if (th > crad)
                {
                    float sp = (atan2(dot(Pr, cv), dot(Pr, cu)) / TAU + 0.5) * 46.0;
                    float id = fmod(floor(sp), 46.0);
                    float3 hs = frac(sin(float3(id * 12.9 + gc * 71.3 + Seed, id * 7.7 + gc * 13.1, id * 3.3 + Seed * 2.0)) * float3(43758.5, 22578.1, 31415.9));
                    float len = 0.30 + 0.85 * hs.x * sqrt(hs.x);
                    float wid = 0.004 + 0.009 * hs.y;
                    float dist = abs(frac(sp) - 0.5 - (hs.z - 0.5) * 0.6) * (TAU / 46.0) * sin(th) + speck * 0.006;
                    float ray = (1.0 - smoothstep(wid * 0.5, wid * 1.4, dist)) * step(th, len) * (0.45 + 0.55 * (1.0 - smoothstep(len * 0.6, len, th)));
                    ray = max(ray, (1.0 - smoothstep(crad, crad * 2.6, th)) * 0.55);
                    base = lerp(base, ColBright.rgb * 1.06, ray * 0.92);
                }
                else
                {
                    base = lerp(ColDark.rgb * 0.82, ColBright.rgb * 0.94, drift * 0.6);
                }
                float rimd = (th - crad) / 0.009;
                float toward = dot(Pr - cn, float3(0.707, -0.707, 0.0));
                base *= 1.0 + exp(-rimd * rimd) * (toward > 0.0 ? 0.26 : -0.28);
            }
        }
    }

    // ---------------- relief (cheap bump shading from the mid-scale noise) ----------------
    float e = 0.012;
    float mx = lerp(TexE((ps + float2(e, 0.0)) * 2.2 * Mottle + 0.31).y, 0.5, polar2);
    float my = lerp(TexE((ps + float2(0.0, e)) * 2.2 * Mottle + 0.31).y, 0.5, polar2);
    float2 grad = float2(mx - mid, my - mid) / e;
    float2 L2 = normalize(LightDir.xy + 1e-4);
    float relief = saturate(0.5 + 0.5 * dot(grad * float2(1.0, -1.0), L2) * 0.06) * 2.0 - 1.0;
    // (2026-12-04: on the icy crust this bump shading was the grey cloud over the white; Smooth takes most of it away)
    base *= 1.0 + relief * (0.10 + 0.20 * saturate(Contrast)) * (1.0 - polar2) * (1.0 - soft * 0.85);

    // Argon haze (2026-12-27, real: Scheau Phoe GH-O c9-3 A 1 and c9-5 6, QU-A b20-2 1): from space the ground is a flat grey-teal, its pale patches mint, more so toward the limb.
    if (Haze > 0.0)
    {
        float lum = dot(base, float3(0.333, 0.333, 0.333));
        float3 veil = lerp(float3(0.204, 0.263, 0.282), float3(0.361, 0.478, 0.494), smoothstep(0.31, 0.67, lum));
        veil = lerp(veil, float3(0.180, 0.212, 0.251), smoothstep(0.45, 0.65, TexE(ps * 1.5 + 0.63).y) * 0.7);
        base = lerp(base, veil, saturate(Haze + 0.25 * (1.0 - z)));
    }

    // ---------------- lighting ----------------
    float ndl  = dot(P, normalize(LightDir));
    float lit  = lerp(0.05, 1.0, smoothstep(-0.18, 0.72, ndl));
    float limb = 0.80 + 0.20 * pow(z, 0.5);
    float3 col = base * lit * limb;

    // Glossy sun-glint on icy surfaces: a sparkly highlight where the surface mirrors the light back.
    float3 Hh = normalize(normalize(LightDir) + float3(0.0, 0.0, 1.0));
    // (was exponent 40, sparkle weight 0.35 + 1.1 * fine2 and 0.85 gain: a broad white blob the game does not show; now a tight, mostly-sparkle glint)
    float spec = pow(saturate(dot(P, Hh)), 160.0) * SpecAmt * (0.03 + 1.0 * fine2 * fine2 * fine2) * smoothstep(0.0, 0.25, ndl);
    col += float3(1.0, 1.0, 0.96) * spec * 0.22;

    // Glowing flecks on magma-volcanic bodies (emissive, so they survive the shading).
    float hotN = fine2 * 0.35 + Tex(ps * 4.0 + 0.3).y * 0.65;
    float hotMask = HotAmt * smoothstep(0.72, 0.84, hotN) * (1.0 - hl * 0.6) * (1.0 - polar);
    col += ColHot.rgb * hotMask * (0.55 + 0.45 * sin(Time * 1.3 + fine * 20.0)) * (0.45 + 0.55 * saturate(1.0 - lit + 0.3));

    // Faint haze rim for bodies with a trace atmosphere.
    // (12-02: the game shows the air from space as a clear pale-blue band round the limb; the old rim was gain 1.25 on pow 3 and the halo 0.95 falling off at 24, so it all but vanished. Now a wider, stronger rim and halo; AtmGlow still sets the amount per body.)
    float3 AtmCol = lerp(float3(0.30, 0.58, 0.76), float3(0.31, 0.47, 0.53), step(0.001, Haze));
    float rimGlow = pow(1.0 - z, 2.2) * AtmGlow * (Haze > 0.0 ? 0.7 : 1.0) * saturate(ndl * 0.8 + 0.4);
    col += AtmCol * rimGlow * 2.4;

    float2 dirOut = q / max(r, 1e-3);
    float side = saturate(dot(float2(dirOut.x, -dirOut.y), normalize(LightDir.xy + 1e-4)) * 0.5 + 0.6);
    // A crisp ring hugging the limb (about 3 to 4 per cent of the radius, as in game) over a faint wider haze; nearly even all round, a little brighter on the lit side.
    float dr = max(r - 1.0, 0.0);
    float halo = min(0.85, AtmGlow * (Haze > 0.0 ? 0.7 : 1.0) * (2.6 * exp(-dr * 30.0) + 0.5 * exp(-dr * 8.0)) * (0.60 + 0.40 * side));

    float edge = 1.0 - smoothstep(0.985, 1.0, r);
    float3 rgb = saturate(col) * edge + AtmCol * halo * (1.0 - edge);
    float alpha = saturate(edge + halo * (1.0 - edge));
    return float4(min(rgb, alpha + 0.0001), alpha);          // premultiplied alpha
}
