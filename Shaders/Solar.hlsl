// ============================================================================================================
// Sonnensystem – Raytracer für Körper in echtem Maßstab (Direct3D 12, Compute-Shader)
//
//  • Alle Orte kommen kamerabezogen (Kamera im Ursprung, Einheit 1000 km) als float vom Prozessor, der sie in double
//    rechnet – so bleiben Abstände von Metern bis Lichtjahren genau.
//  • Körper: Ellipsoide (Abplattung) analytisch, unregelmäßige Körper (Asteroiden, Kometenkerne) als Distanzfeld.
//    Oberflächen prozedural je Typ (Krater, Bänder, Wolken, Kontinente …) in Körperkoordinaten → drehen sich mit.
//  • Licht: Sonne als Scheibe – weiche Schatten anderer Körper (Finsternisse), Schatten der Ringe, Atmosphären mit
//    Einfachstreuung, Ringe mit gemessenem Profil der optischen Tiefe, Kometen als Volumen (Koma, Ionen-, Staubschweif).
//  • Kleinkörper (Asteroiden, Kuipergürtel, Oortsche Wolke, Meteorströme) und zu kleine Körper: Punkte, die ein
//    Vorpass (solarDots) mit ihrem echten Lichtstrom in einen Puffer einträgt.
//  • Helligkeit physikalisch: weiße Fläche in 1 AE senkrecht beschienen = 1, Sonnenscheibe = (AE/R☉)² ≈ 46 000;
//    die Belichtung (Sol[1].x) wird hier angewandt, Himmel und Sterne bleiben fest (Auge an die Dunkelheit gewöhnt).
// ============================================================================================================

cbuffer Frame : register(b0)
{
    float4 CamPos, CamF, CamR, CamU;
    float  TanHalf, Aspect, Time, Temp;
    uint   W, H, FrameIdx, MaxSteps;
    uint   Flags, Seed, NMet, NHot;
    float  Spin, Rin, Rplus, EscapeR;
    float  Jet, TScale, AccumAlpha, Density;
    uint   TexR, TexP, Quality, SampleIdx;
    float4 BeltN;
    float  BeltIn, BeltOut, BeltH, Glow;
    float2 Jitter; float SkyBoost, DiskOutR;
};

StructuredBuffer<float4> Sol    : register(t3);      // Kopf (8) + Körper (je 10) + Kometen (je 4)
StructuredBuffer<float4> DotsIn : register(t4);      // je Punkt 2 × float4: Ort, Lichtstrom (Farbe) in Abstand 1
RWStructuredBuffer<float4> Accum : register(u0);
RWStructuredBuffer<uint>   DotAcc : register(u2);    // je Pixel R, G, B (Festkomma ×256), kleinster Abstand (float-Bits)
RWStructuredBuffer<float4> SkyDir : register(u3);
Texture3D<float> NoiseTex : register(t0, space1);
SamplerState LinWrap : register(s0);

#define PI 3.14159265
#define BODY0 12
// Echte Karten (Solar System Scope, CC BY 4.0): Ebenen des Arrays siehe SolarTextures.cs; Himmel in galaktischen Koordinaten
Texture2DArray<float4> PlanetTex : register(t7, space1);
Texture2D<float4> SkyTex : register(t8, space1);
#define HAS_TEX (Sol[6].z > 0.5)
#define HAS_SKY (Sol[6].w > 0.5)
#define BSTRIDE 10
#define CSTRIDE 4
#define MAXB 64

// ------------------------------------------------------------------------------------------------ Hilfen
uint hash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
float rnd(uint x) { return (float)(hash(x) & 0xFFFFFF) / 16777216.0; }
float3 rnd3(int3 c, uint salt)
{
    uint h = hash((uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ (uint)c.z * 83492791u ^ salt);
    return float3(rnd(h), rnd(h ^ 0x9E3779B9u), rnd(h ^ 0x7F4A7C15u));
}
float vnoise3(float3 p)
{
    float3 i = floor(p), f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    return NoiseTex.SampleLevel(LinWrap, (i + f + 0.5) / 128.0, 0);
}
float fbm3(float3 p, int oct)
{
    float s = 0.0, a = 0.5, n = 0.0;
    for (int i = 0; i < oct; ++i) { s += a * vnoise3(p); n += a; p = p * 2.03 + float3(17.1, 9.2, 4.7); a *= 0.5; }
    return s / n;
}
float3 blackbody(float T)
{
    float t = clamp(T, 1000.0, 40000.0) / 100.0;
    float r = t <= 66.0 ? 1.0 : 1.2929362 * pow(t - 60.0, -0.1332048);
    float g = t <= 66.0 ? 0.3900816 * log(t) - 0.6318414 : 1.1298909 * pow(t - 60.0, -0.0755148);
    float b = t >= 66.0 ? 1.0 : (t <= 19.0 ? 0.0 : 0.5432068 * log(t - 10.0) - 1.1962541);
    float3 c = saturate(float3(r, g, b));
    return c * c;
}
float lum(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

// ------------------------------------------------------------------------------------------------ Himmel (wie Singularity.hlsl)
#define BAND_N float3(-0.01381, -0.77434, -0.63261)
#define CORE_D float3(-0.97392, -0.13287, 0.18390)
#define GAL_D  float3(-0.42071, -0.33650, 0.84248)
float3 galaxy(float3 d)
{
    float cz = dot(d, GAL_D);
    if (cz < 0.97) return 0;
    float3 t1 = normalize(cross(GAL_D, float3(0, 1, 0))), t2 = cross(GAL_D, t1);
    float2 p = float2(dot(d, t1), dot(d, t2)) / cz;
    const float s = 0.47, c = 0.88;
    float2 q = float2(p.x * c - p.y * s, (p.x * s + p.y * c) / 0.38) / 0.1;
    float r = length(q), th = atan2(q.y, q.x);
    float arm = pow(0.5 + 0.5 * cos(2.0 * th - 5.0 * log(r + 0.02)), 4.0);
    float mott = 0.55 + 0.9 * vnoise3(d * 420.0);
    float disk = exp(-r * 2.6) * (0.08 + 0.9 * arm * mott) * smoothstep(1.6, 0.9, r);
    float bulge = exp(-r * r * 60.0);
    return disk * float3(0.55, 0.68, 1.0) * 0.11 + bulge * float3(1.0, 0.78, 0.52) * 0.9;
}
float3 sky(float3 d, out float ext)
{
    float b = dot(d, BAND_N);
    float band = exp(-b * b * 26.0), wide = exp(-b * b * 6.0);
    float cd = dot(d, CORE_D);
    float bulge = pow(saturate(cd), 24.0) * exp(-b * b * 14.0);
    float n = fbm3(d * 5.0, 5);
    float fine = fbm3(d * 23.0 + 5.3, 3);
    float lane = smoothstep(0.44, 0.60, fbm3(d * 8.0 + 3.1, 5)) * saturate(band * 1.6);
    float cloud = smoothstep(0.50, 0.66, fbm3(d * 2.6 + 11.0, 4)) * (0.35 + 0.65 * wide);
    float dark = max(lane, cloud * 0.9);
    ext = max(1.0 - 0.97 * dark, 0.02);
    float3 mwCol = lerp(float3(0.50, 0.60, 1.0), float3(1.0, 0.86, 0.66), saturate(bulge * 2.0 + pow(saturate(cd), 4.0) * 0.3));
    float glow = band * (0.004 + 0.22 * n * n * n * (0.4 + 1.2 * fine)) + bulge * (0.015 + 0.30 * n * n * fine);
    float3 col = glow * mwCol * (1.0 - 0.985 * dark) * SkyBoost;
    float neb = pow(saturate(fbm3(d * 2.2 + 7.3, 4) - 0.56) * 3.2, 3.0);
    col += neb * lerp(float3(0.34, 0.03, 0.07), float3(0.03, 0.16, 0.22), fbm3(d * 1.3, 2)) * 0.07 * (1.0 - 0.8 * dark) * SkyBoost * SkyBoost;
    col += galaxy(d) * (1.0 - 0.9 * cloud) * (0.5 + 0.5 * SkyBoost);
    return col;
}

// ------------------------------------------------------------------------------------------------ Szene
#define SUNP   Sol[0].xyz
#define SUNR   Sol[0].w
#define EXPO   Sol[1].x
#define NBODY  ((int)Sol[1].y)
#define NCOMET ((int)Sol[1].z)
#define SUNL   Sol[1].w
#define AUU    Sol[5].y
#define SKYGAIN Sol[5].w

struct BodyD
{
    float3 c; float R;
    float3 ex; float type;
    float3 ey; float flat;
    float3 ez; float seed;
    float3 col1; float alb;
    float3 col2; float var;
    float3 atmoCol; float atmoH;
    float ringIn, ringOut, ringKind, atmoDen;
    float3 ax; float bilobe;
    float draw, parent, pad0, pad1;
};
BodyD loadBody(int i)
{
    int o = BODY0 + i * BSTRIDE;
    BodyD b;
    float4 a = Sol[o], e1 = Sol[o + 1], e2 = Sol[o + 2], e3 = Sol[o + 3], c1 = Sol[o + 4], c2 = Sol[o + 5], at = Sol[o + 6], rg = Sol[o + 7], ax = Sol[o + 8], m = Sol[o + 9];
    b.c = a.xyz; b.R = a.w; b.ex = e1.xyz; b.type = e1.w; b.ey = e2.xyz; b.flat = e2.w; b.ez = e3.xyz; b.seed = e3.w;
    b.col1 = c1.rgb; b.alb = c1.w; b.col2 = c2.rgb; b.var = c2.w; b.atmoCol = at.rgb; b.atmoH = at.w;
    b.ringIn = rg.x; b.ringOut = rg.y; b.ringKind = rg.z; b.atmoDen = rg.w; b.ax = ax.xyz; b.bilobe = ax.w;
    b.draw = m.x; b.parent = m.y; b.pad0 = m.z; b.pad1 = m.w;
    return b;
}
float3 toLocal(BodyD b, float3 v) { return float3(dot(v, b.ex), dot(v, b.ey), dot(v, b.ez)); }
float3 toWorld(BodyD b, float3 v) { return b.ex * v.x + b.ey * v.y + b.ez * v.z; }

// Strahl gegen abgeplattetes Ellipsoid (numerisch stabil über den nächsten Punkt); liefert t und Kugelrichtung im Körper
bool hitEllipsoid(BodyD b, float3 ro, float3 rd, out float t, out float3 s)
{
    float3 sc = float3(1.0, 1.0 / (1.0 - b.flat), 1.0) / b.R;
    float3 o = toLocal(b, ro - b.c) * sc, d = toLocal(b, rd) * sc;
    float k = length(d); float3 dn = d / k;
    float tc = -dot(o, dn);
    float3 h = o + dn * tc;
    float disc = 1.0 - dot(h, h);
    t = 0; s = 0;
    if (disc < 0.0) return false;
    float tn = tc - sqrt(disc);
    if (tn < 0.0) { tn = tc + sqrt(disc); if (tn < 0.0) return false; }
    t = tn / k;
    s = normalize(o + dn * tn);
    return true;
}
bool sphereSpan(float3 c, float R, float3 ro, float3 rd, out float t0, out float t1)
{
    float3 oc = ro - c;
    float tc = -dot(oc, rd);
    float3 h = oc + rd * tc;
    float d2 = R * R - dot(h, h);
    t0 = 0; t1 = 0;
    if (d2 < 0.0) return false;
    float q = sqrt(d2);
    t0 = tc - q; t1 = tc + q;
    return t1 > 0.0;
}

// ------------------------------------------------------------------------------------------------ Unregelmäßige Körper (Distanzfeld)
// Lokale Koordinaten in Einheiten von R; Ellipsoid (ax) bzw. zwei verschmolzene Klumpen, mit Rauschen verbeult
float sdIrr(float3 q, float3 ax, float bilobe, float seed)
{
    float d;
    if (bilobe > 0.5)
    {
        float3 a1 = ax * float3(0.55, 1.0, 1.0), a2 = ax * float3(0.42, 0.82, 0.85);
        float3 p1 = q - float3(ax.x * 0.45, 0, 0), p2 = q + float3(ax.x * 0.55, 0, 0);
        float d1 = (length(p1 / a1) - 1.0) * min(a1.x, min(a1.y, a1.z));
        float d2 = (length(p2 / a2) - 1.0) * min(a2.x, min(a2.y, a2.z));
        float k = 0.18 * ax.y;
        float hh = saturate(0.5 + 0.5 * (d2 - d1) / k);
        d = lerp(d2, d1, hh) - k * hh * (1.0 - hh);
    }
    else d = (length(q / ax) - 1.0) * min(ax.x, min(ax.y, ax.z));
    d += (fbm3(q * 2.2 + seed, 4) - 0.5) * 0.22 * ax.y + (vnoise3(q * 9.0 + seed) - 0.5) * 0.03 * ax.y;
    return d;
}
bool hitIrregular(BodyD b, float3 ro, float3 rd, out float t, out float3 q, out float3 n)
{
    t = 0; q = 0; n = 0;
    float t0, t1;
    if (!sphereSpan(b.c, b.R * 1.15, ro, rd, t0, t1)) return false;
    float3 o = toLocal(b, ro - b.c) / b.R, d = toLocal(b, rd);
    float tt = max(t0, 0.0) / b.R, te = t1 / b.R;
    [loop] for (int i = 0; i < 90; ++i)
    {
        float3 p = o + d * tt;
        float ds = sdIrr(p, b.ax, b.bilobe, b.seed);
        if (ds < 0.0006) { q = p; break; }
        tt += max(ds * 0.7, 0.0004);
        if (tt > te) return false;
        if (i == 89) return false;
    }
    float e = 0.004;
    float3 g = float3(sdIrr(q + float3(e, 0, 0), b.ax, b.bilobe, b.seed) - sdIrr(q - float3(e, 0, 0), b.ax, b.bilobe, b.seed),
                      sdIrr(q + float3(0, e, 0), b.ax, b.bilobe, b.seed) - sdIrr(q - float3(0, e, 0), b.ax, b.bilobe, b.seed),
                      sdIrr(q + float3(0, 0, e), b.ax, b.bilobe, b.seed) - sdIrr(q - float3(0, 0, e), b.ax, b.bilobe, b.seed));
    n = normalize(toWorld(b, g));
    t = tt * b.R;
    return true;
}

// ------------------------------------------------------------------------------------------------ Raumfahrzeuge
// Formen in Metern (y = Längsachse, Ursprung ≈ Mitte), echte Abmessungen; Material-Nummer für Farbe und Glanz:
// 0 weißer Lack, 1 Aluminium, 2 Goldfolie, 3 schwarz, 4 Solarzellen, 5 orangefarbener Schaum, 6 dunkles Metall, 7 Antennenschüssel, 8 Goldspiegel, 9 Flamme, 10 rot
float sdCyl(float3 p, float h, float r) { float2 d = abs(float2(length(p.xz), p.y)) - float2(r, h); return min(max(d.x, d.y), 0.0) + length(max(d, 0.0)); }
float sdCylX(float3 p, float h, float r) { return sdCyl(p.yxz, h, r); }
float sdCylZ(float3 p, float h, float r) { return sdCyl(p.xzy, h, r); }
float sdBox(float3 p, float3 b) { float3 q = abs(p) - b; return length(max(q, 0.0)) + min(max(q.x, max(q.y, q.z)), 0.0); }
float sdCone(float3 p, float h, float r1, float r2)              // Kegelstumpf: unten (y = −h) Radius r1, oben r2
{
    float2 q = float2(length(p.xz), p.y), k1 = float2(r2, h), k2 = float2(r2 - r1, 2.0 * h);
    float2 ca = float2(q.x - min(q.x, q.y < 0.0 ? r1 : r2), abs(q.y) - h);
    float2 cb = q - k1 + k2 * clamp(dot(k1 - q, k2) / dot(k2, k2), 0.0, 1.0);
    float s = (cb.x < 0.0 && ca.y < 0.0) ? -1.0 : 1.0;
    return s * sqrt(min(dot(ca, ca), dot(cb, cb)));
}
float sdHex(float3 p, float r, float h)                         // Sechseckprisma, Achse z
{
    const float3 k = float3(-0.8660254, 0.5, 0.57735);
    p = abs(p);
    p.xy -= 2.0 * min(dot(k.xy, p.xy), 0.0) * k.xy;
    float2 d = float2(length(p.xy - float2(clamp(p.x, -k.z * r, k.z * r), r)) * sign(p.y - r), p.z - h);
    return min(max(d.x, d.y), 0.0) + length(max(d, 0.0));
}
void U(inout float d, inout float m, float d2, float m2) { if (d2 < d) { d = d2; m = m2; } }

float sdCraft(float3 p, int model, bool plume, out float mat)
{
    float d = 1e9; mat = 0;
    if (model == 0 || model == 11)                              // Saturn V (110 m) bzw. SLS (98 m)
    {
        float3 q = p + float3(0, model == 0 ? 55.0 : 49.0, 0);  // Fuß bei y = 0
        if (model == 0)
        {
            float ang = atan2(q.z, q.x);
            bool roll = (q.y > 8.0 && q.y < 30.0 && frac(ang / (PI * 0.5)) < 0.5) || (q.y > 42 && q.y < 46);
            U(d, mat, sdCyl(q - float3(0, 21, 0), 21, 5.05), roll ? 3 : 0);                       // S-IC
            U(d, mat, sdCyl(q - float3(0, 54.5, 0), 12.5, 5.05), 0);                              // S-II
            U(d, mat, sdCone(q - float3(0, 69, 0), 2.0, 5.05, 3.3), 0);
            U(d, mat, sdCyl(q - float3(0, 80, 0), 9.0, 3.3), (q.y < 74 && frac(ang / (PI * 0.5)) < 0.5) ? 3 : 0);   // S-IVB
            U(d, mat, sdCyl(q - float3(0, 89.5, 0), 0.5, 3.3), 3);                                // Instrumentenring
            U(d, mat, sdCone(q - float3(0, 94.5, 0), 4.5, 3.3, 1.95), 1);                         // Adapter mit Mondfähre
            U(d, mat, sdCone(q - float3(0, 100.8, 0), 1.8, 1.95, 0.25), 1);                       // Kommandokapsel
            U(d, mat, sdCyl(q - float3(0, 106, 0), 3.5, 0.35), 10);                               // Rettungsturm
            for (int f = 0; f < 4; ++f) { float a = f * PI * 0.5 + PI * 0.25; float2 o = float2(cos(a), sin(a)) * 5.6;
                U(d, mat, sdBox(q - float3(o.x, 3.0, o.y), float3(0.9, 3.0, 0.15)), 3); }        // Flossen
            for (int e = 0; e < 5; ++e) { float2 o = e == 0 ? 0 : float2(cos(e * PI * 0.5 + PI * 0.25), sin(e * PI * 0.5 + PI * 0.25)) * 3.0;
                U(d, mat, sdCone(q - float3(o.x, -2.9, o.y), 2.9, 1.9, 0.9), 6); }               // F-1-Triebwerke
        }
        else
        {
            U(d, mat, sdCyl(q - float3(0, 32.5, 0), 32.5, 4.2), 5);                               // orangefarbene Kernstufe
            U(d, mat, sdCyl(q - float3(6.6, 26, 0), 26, 1.85), 0); U(d, mat, sdCyl(q - float3(-6.6, 26, 0), 26, 1.85), 0);   // Feststoffbooster
            U(d, mat, sdCone(q - float3(6.6, 55, 0), 3, 1.85, 0.3), 0); U(d, mat, sdCone(q - float3(-6.6, 55, 0), 3, 1.85, 0.3), 0);
            U(d, mat, sdCone(q - float3(0, 67, 0), 2, 4.2, 2.6), 0);
            U(d, mat, sdCyl(q - float3(0, 75, 0), 6, 2.6), 0);                                    // Oberstufe
            U(d, mat, sdCone(q - float3(0, 84, 0), 3, 2.6, 0.6), 0);                              // Orion unter der Verkleidung
            U(d, mat, sdCyl(q - float3(0, 91, 0), 4, 0.35), 3);
            for (int e = 0; e < 4; ++e) { float2 o = float2(cos(e * PI * 0.5 + PI * 0.25), sin(e * PI * 0.5 + PI * 0.25)) * 1.8; U(d, mat, sdCone(q - float3(o.x, -1.6, o.y), 1.6, 1.2, 0.6), 6); }
        }
        if (plume)
        {
            float pl = sdCone(q - float3(0, -40, 0), 38, 2.0, model == 0 ? 7.0 : 5.0);
            U(d, mat, pl, 9);
            if (model == 11) { U(d, mat, sdCone(q - float3(6.6, -30, 0), 28, 1.5, 3.0), 9); U(d, mat, sdCone(q - float3(-6.6, -30, 0), 28, 1.5, 3.0), 9); }
        }
    }
    else if (model == 1 || model == 2)                          // Apollo-Raumschiff (CSM, 11 m) bzw. nur Kapsel
    {
        if (model == 1)
        {
            U(d, mat, sdCyl(p - float3(0, -1.5, 0), 3.7, 1.95), 1);                               // Versorgungsteil
            U(d, mat, sdCone(p - float3(0, -6.6, 0), 1.4, 2.0, 0.5), 6);                          // Triebwerksglocke
            U(d, mat, sdBox(p - float3(2.6, -3.0, 0), float3(0.7, 0.05, 0.7)), 7);                // Antenne
        }
        U(d, mat, sdCone(p - float3(0, model == 1 ? 3.8 : 0.0, 0), 1.6, 1.95, 0.25), model == 1 ? 1 : 6);   // Kommandokapsel
    }
    else if (model == 3)                                        // Mondfähre (7 m hoch, 9,4 m mit Beinen)
    {
        U(d, mat, sdCyl(p - float3(0, -1.0, 0), 0.85, 2.1), 2);                                   // Abstiegsstufe (Goldfolie)
        U(d, mat, sdBox(p - float3(0, 1.3, 0), float3(1.5, 1.3, 1.4)), 1);                        // Aufstiegsstufe
        U(d, mat, sdBox(p - float3(0, 1.6, 1.42), float3(0.5, 0.35, 0.05)), 3);                   // Fenster
        for (int l = 0; l < 4; ++l)
        {
            float a = l * PI * 0.5; float2 o = float2(cos(a), sin(a));
            float3 a0 = float3(o.x * 2.0, -1.2, o.y * 2.0), a1 = float3(o.x * 4.2, -3.1, o.y * 4.2);
            float3 pa = p - a0, ba = a1 - a0; float h = saturate(dot(pa, ba) / dot(ba, ba));
            U(d, mat, length(pa - ba * h) - 0.09, 1);
            U(d, mat, sdCyl(p - float3(o.x * 4.25, -3.15, o.y * 4.25), 0.05, 0.45), 1);           // Teller
        }
    }
    else if (model == 4)                                        // Voyager
    {
        U(d, mat, sdCyl(p, 0.24, 0.95), 1);                                                       // Zehneck-Bus
        U(d, mat, sdCone(p - float3(0, 0.75, 0), 0.25, 0.3, 1.85), 7);                            // 3,7-m-Schüssel
        U(d, mat, sdCylX(p - float3(6.5, -0.3, 0), 6.5, 0.04), 1);                                // Magnetometer-Ausleger
        U(d, mat, sdCylZ(p - float3(0, -0.2, -2.0), 1.2, 0.07), 1);
        U(d, mat, sdCyl(p - float3(0, -0.2, -3.2), 0.5, 0.25), 6);                                // RTG
    }
    else if (model == 5)                                        // Cassini (6,8 m)
    {
        U(d, mat, sdCyl(p - float3(0, -1.2, 0), 2.2, 1.95), 2);
        U(d, mat, sdCyl(p - float3(0, 1.6, 0), 0.6, 1.4), 1);
        U(d, mat, sdCone(p - float3(0, 2.8, 0), 0.4, 0.4, 2.0), 7);                               // 4-m-Hauptantenne
        U(d, mat, sdCylX(p - float3(5.5, -0.5, 0), 5.5, 0.04), 1);
        U(d, mat, sdCylX(p - float3(-1.6, -2.2, 0), 0.6, 0.25), 6);
    }
    else if (model == 6)                                        // James Webb: Sonnenschild 21 × 14 m, Spiegel 6,5 m
    {
        float3 q = p; float c = 0.7071;
        float2 xz = float2(q.x * c - q.z * c, q.x * c + q.z * c);
        float kite = max(abs(q.x) / 10.5 + abs(q.z) / 7.0 - 1.0, abs(q.y + 1.0) - 0.35) * 5.0;
        U(d, mat, kite, 1);
        U(d, mat, sdHex(float3(q.x, q.y - 4.0, q.z - 1.0).xzy * float3(1, 1, 1), 3.2, 0.15), 8);   // Spiegel (aus Hexsegmenten)
        U(d, mat, sdBox(q - float3(0, 1.0, -2.0), float3(0.8, 1.2, 0.8)), 3);
    }
    else if (model == 7)                                        // Orion mit Servicemodul und X-Solarflügeln (19 m)
    {
        U(d, mat, sdCone(p - float3(0, 2.4, 0), 1.65, 2.5, 0.6), 0);
        U(d, mat, sdCyl(p - float3(0, -0.8, 0), 1.6, 2.05), 1);
        U(d, mat, sdCone(p - float3(0, -3.0, 0), 0.6, 0.9, 0.3), 6);
        for (int w = 0; w < 4; ++w) { float a = w * PI * 0.5 + PI * 0.25; float2 o = float2(cos(a), sin(a));
            float3 q = p - float3(o.x * 5.5, -0.5, o.y * 5.5); float3 qq = float3(dot(q.xz, o), q.y, dot(q.xz, float2(-o.y, o.x)));
            U(d, mat, sdBox(qq, float3(3.4, 0.03, 1.0)), 4); }
    }
    else if (model == 8)                                        // Rosetta: Kasten 2,8 m, Solarflügel je 14 m
    {
        U(d, mat, sdBox(p, float3(1.4, 1.0, 1.05)), 2);
        U(d, mat, sdBox(p - float3(9.0, 0, 0), float3(7.0, 1.1, 0.03)), 4); U(d, mat, sdBox(p + float3(9.0, 0, 0), float3(7.0, 1.1, 0.03)), 4);
        U(d, mat, sdCone(p - float3(0, 0, 1.4), 0.2, 0.2, 1.1).xxx.x, 7);
    }
    else if (model == 9)                                        // Perseverance (3 m)
    {
        U(d, mat, sdBox(p - float3(0, 1.1, 0), float3(1.3, 0.35, 1.0)), 0);
        for (int w = 0; w < 6; ++w) { float x = (w % 3 - 1) * 1.05; float z = w < 3 ? 1.25 : -1.25; U(d, mat, sdCylZ(p - float3(x, 0.26, z), 0.2, 0.26), 6); }
        U(d, mat, sdCyl(p - float3(1.0, 1.9, 0.6), 0.6, 0.06), 1);
        U(d, mat, sdBox(p - float3(1.0, 2.55, 0.6), float3(0.25, 0.12, 0.12)), 0);              // Kameramast
        U(d, mat, sdCylX(p - float3(-1.6, 1.3, 0), 0.4, 0.3), 3);                                 // RTG
    }
    else if (model == 10)                                       // New Horizons
    {
        U(d, mat, sdBox(p, float3(1.0, 0.35, 1.3)), 2);
        U(d, mat, sdCone(p - float3(0, 0.6, 0), 0.25, 0.25, 1.05), 7);
        U(d, mat, sdCylX(p - float3(-1.6, -0.2, 0.4), 0.6, 0.2), 6);
    }
    else if (model == 12)                                       // ISS: Gitterträger 109 m, Solarflügel, Module
    {
        U(d, mat, sdBox(p, float3(54, 0.8, 0.8)), 1);
        for (int k = 0; k < 4; ++k)
        {
            float x = (k < 2 ? -1.0 : 1.0) * (k % 2 == 0 ? 36.0 : 49.0);
            U(d, mat, sdBox(p - float3(x, 0, 17), float3(5.8, 0.05, 16.0)), 4);
            U(d, mat, sdBox(p - float3(x, 0, -17), float3(5.8, 0.05, 16.0)), 4);
        }
        U(d, mat, sdCylZ(p - float3(0, -2.5, 2), 26.0, 2.1), 0);
        U(d, mat, sdCylX(p - float3(0, -2.5, -14), 7.0, 2.1), 0);
        U(d, mat, sdBox(p - float3(0, 6, 0), float3(2, 5, 0.05)), 4);
    }
    else if (model == 14)                                       // Trägerrakete (Titan IIIE / Atlas V / Ariane 5, ≈ 50 m)
    {
        float3 q = p + float3(0, 25.0, 0);
        U(d, mat, sdCyl(q - float3(0, 20, 0), 20, 2.0), 0);                                       // Kernstufe
        U(d, mat, sdCyl(q - float3(0, 43, 0), 3, 2.6), 0);                                        // Nutzlastverkleidung
        U(d, mat, sdCone(q - float3(0, 48.5, 0), 2.5, 2.6, 0.3), 0);
        U(d, mat, sdCyl(q - float3(3.4, 14, 0), 14, 1.3), 1); U(d, mat, sdCyl(q - float3(-3.4, 14, 0), 14, 1.3), 1);   // Booster
        U(d, mat, sdCone(q - float3(3.4, 29, 0), 1.2, 1.3, 0.2), 1); U(d, mat, sdCone(q - float3(-3.4, 29, 0), 1.2, 1.3, 0.2), 1);
        U(d, mat, sdCone(q - float3(0, -1.2, 0), 1.2, 1.4, 0.7), 6);
        if (plume) { U(d, mat, sdCone(q - float3(0, -22, 0), 21, 1.2, 3.5), 9); U(d, mat, sdCone(q - float3(3.4, -18, 0), 18, 0.9, 2.5), 9); U(d, mat, sdCone(q - float3(-3.4, -18, 0), 18, 0.9, 2.5), 9); }
    }
    else                                                        // 13: Hitzeschild-Kapsel (Mars-Landung)
    {
        U(d, mat, sdCone(p - float3(0, -0.3, 0), 0.5, 2.25, 1.0), 6);
        U(d, mat, sdCone(p - float3(0, 0.6, 0), 0.5, 1.9, 0.9), 0);
    }
    return d;
}

bool hitCraft(BodyD b, float3 ro, float3 rd, out float t, out float3 n, out float mat)
{
    t = 0; n = 0; mat = 0;
    float t0, t1;
    if (!sphereSpan(b.c, b.R * 1.05, ro, rd, t0, t1)) return false;
    int model = (int)floor(b.var); bool plume = frac(b.var) > 0.25;
    float Rm = b.R * 1.0e6;                                    // Meter je Einheit R (Shader-Einheit = 1000 km)
    float3 o = toLocal(b, ro - b.c) / b.R, d = toLocal(b, rd);
    float tt = max(t0, 0.0) / b.R, te = t1 / b.R;
    float3 q = 0; bool found = false;
    [loop] for (int i = 0; i < 128; ++i)
    {
        q = o + d * tt;
        float m;
        float ds = sdCraft(q * Rm, model, plume, m) / Rm;
        if (ds < 0.0004) { found = true; break; }
        tt += max(ds * 0.9, 0.0002);
        if (tt > te) return false;
    }
    if (!found) return false;
    float e = 0.02 / Rm, m2;
    float3 g = float3(sdCraft((q + float3(e, 0, 0)) * Rm, model, plume, m2) - sdCraft((q - float3(e, 0, 0)) * Rm, model, plume, m2),
                      sdCraft((q + float3(0, e, 0)) * Rm, model, plume, m2) - sdCraft((q - float3(0, e, 0)) * Rm, model, plume, m2),
                      sdCraft((q + float3(0, 0, e)) * Rm, model, plume, m2) - sdCraft((q - float3(0, 0, e)) * Rm, model, plume, m2));
    n = normalize(toWorld(b, g));
    sdCraft(q * Rm, model, plume, mat);
    t = tt * b.R;
    return true;
}

// Farbe, Glanz und Eigenleuchten je Material
float3 craftMat(float m, float3 p, out float spec, out float3 emis)
{
    spec = 0.1; emis = 0;
    int k = (int)(m + 0.5);
    float crinkle = 0.75 + 0.5 * vnoise3(p * 3.0);
    if (k == 0) return float3(0.78, 0.78, 0.76);
    if (k == 1) { spec = 0.6; return float3(0.55, 0.56, 0.58); }
    if (k == 2) { spec = 0.9; return float3(0.78, 0.55, 0.20) * crinkle; }
    if (k == 3) return float3(0.035, 0.035, 0.04);
    if (k == 4) { spec = 0.5; return float3(0.025, 0.04, 0.10); }
    if (k == 5) return float3(0.62, 0.28, 0.08) * (0.9 + 0.2 * vnoise3(p * 0.8));
    if (k == 6) { spec = 0.4; return float3(0.13, 0.12, 0.11); }
    if (k == 7) return float3(0.82, 0.82, 0.80);
    if (k == 8) { spec = 1.6; return float3(0.85, 0.60, 0.20); }
    if (k == 9) { emis = float3(1.0, 0.75, 0.4) * 60.0; return 0; }
    return float3(0.5, 0.05, 0.04);
}

// ------------------------------------------------------------------------------------------------ Krater// Je Zelle eines 3D-Gitters ein Krater (Zufallsort, -größe); Profil Schüssel + Wall. Liefert Höhe, Gradient (3D) und Boden-Anteil.
float craterField(float3 p, float scale, float dens, uint salt, inout float3 grad, inout float floorAmt)
{
    float3 g = p * scale;
    int3 base = (int3)floor(g - 0.5);
    float h = 0;
    [unroll] for (int k = 0; k < 8; ++k)
    {
        int3 cell = base + int3(k & 1, (k >> 1) & 1, k >> 2);
        float3 r = rnd3(cell, salt);
        if (r.x > dens) continue;
        float3 c = cell + 0.2 + 0.6 * rnd3(cell, salt ^ 0x55u);
        float rad = 0.12 + 0.33 * r.y * r.y;
        float3 v = g - c;
        float dd = length(v) / rad;
        if (dd > 1.5) continue;
        float depth = 0.35 * rad;
        float hp, dh;
        if (dd < 1.0) { hp = (dd * dd - 1.0) * depth + 0.25 * depth; dh = 2.0 * dd * depth; floorAmt = max(floorAmt, (1.0 - dd) * r.z); }
        else { float x = (dd - 1.0) / 0.5; hp = 0.25 * depth * (1.0 - x) * (1.0 - x); dh = -depth * (1.0 - x); }
        h += hp;
        grad += dh * normalize(v + 1e-6) / rad;
    }
    return h;
}
// Mehrere Größen; Ergebnis: Normale kippen, Albedo-Faktor
void craters(float3 s, float seed, float amount, int scales, inout float3 nl, inout float albF)
{
    float3 gr = 0; float fl = 0;
    float freq = 3.0;
    [loop] for (int i = 0; i < scales; ++i)
    {
        craterField(s + seed * 0.37, freq, 0.55 * amount, (uint)i * 7919u + (uint)(seed * 100.0), gr, fl);
        freq *= 2.6;
    }
    gr -= s * dot(gr, s);
    nl = normalize(nl - gr * 0.45 * amount);
    albF *= 1.0 - 0.18 * fl * amount;
}

// ------------------------------------------------------------------------------------------------ Karten
// Erde: 3 Ebenen à 1024 × 512 Bytes (Land, Trockenheit, Eis), je 4 Bytes in einem uint (EarthMap.cs)
StructuredBuffer<uint> EarthTex : register(t5);
float earthTexel(int x, int y, int plane)
{
    x = (x + 1024) & 1023; y = clamp(y, 0, 511);
    uint idx = (uint)plane * 524288u + (uint)y * 1024u + (uint)x;
    return ((EarthTex[idx >> 2] >> ((idx & 3u) * 8u)) & 255u) / 255.0;
}
float earthMap(float lon, float lat, int plane)
{
    float u = (lon / (2.0 * PI) + 0.5) * 1024.0 - 0.5, v = (0.5 - lat / PI) * 512.0 - 0.5;
    int x0 = (int)floor(u), y0 = (int)floor(v); float fx = u - x0, fy = v - y0;
    return lerp(lerp(earthTexel(x0, y0, plane), earthTexel(x0 + 1, y0, plane), fx), lerp(earthTexel(x0, y0 + 1, plane), earthTexel(x0 + 1, y0 + 1, plane), fx), fy);
}
// Mars: Albedo-Merkmale (Länge Ost, Breite, Halbachsen in Grad) und Stärke (> 0 dunkel, < 0 hell); Vulkane (Länge, Breite, Radius °, Höhe)
static const float4 MarsF[21] =
{
    float4(69, 9, 9, 13), float4(0, -3, 14, 4), float4(25, -8, 20, 4), float4(-30, 46, 18, 10), float4(-40, -25, 28, 9), float4(-25, -10, 8, 7), float4(-50, -14, 9, 4),
    float4(-88, -26, 6, 4), float4(-155, -30, 25, 7), float4(145, -22, 22, 9), float4(100, -18, 18, 8), float4(115, 45, 22, 10), float4(-175, 42, 15, 6), float4(80, -55, 30, 6),
    float4(70, -42, 17, 12), float4(-43, -50, 9, 7), float4(147, 25, 8, 8), float4(-110, 5, 25, 20), float4(25, 22, 20, 12), float4(-120, -50, 40, 8), float4(160, 10, 14, 8),
};
static const float MarsS[21] = { 0.9, 0.8, 0.75, 0.8, 0.7, 0.7, 0.6, 0.7, 0.7, 0.8, 0.75, 0.4, 0.5, 0.45, -0.6, -0.5, -0.3, -0.4, -0.3, 0.35, -0.2 };
static const float4 MarsV[5] = { float4(-134, 18.6, 5.0, 1.0), float4(-104.4, 11.8, 2.5, 0.8), float4(-112.8, 0.8, 2.5, 0.8), float4(-120.5, -8.3, 2.8, 0.8), float4(147, 25, 2.0, 0.5) };
// Mond: die großen Mare (selenografische Länge/Breite, Halbachsen in Grad)
static const float4 Maria[14] =
{
    float4(-16, 33, 17, 11), float4(17, 28, 9, 8), float4(31, 8, 11, 9), float4(59, 17, 6, 5), float4(51, -8, 7, 9), float4(35, -15, 5, 5), float4(-17, -21, 9, 7),
    float4(-39, -24, 5, 5), float4(-55, 15, 14, 24), float4(5, 56, 32, 4), float4(4, 13, 4, 3), float4(-23, -10, 6, 4), float4(-31, 7, 7, 5), float4(-60, -3, 8, 7),
};
float moonMaria(float lon, float lat, float3 s)
{
    float lo = lon / PI * 180.0, la = lat / PI * 180.0, m = 0;
    float edge = (fbm3(s * 6.0 + 2.3, 4) - 0.5) * 0.5;
    [unroll] for (int k = 0; k < 14; ++k)
    {
        float4 M = Maria[k];
        float dl = lo - M.x; dl -= 360.0 * floor((dl + 180.0) / 360.0);
        float dx = dl * cos(lat) / M.z, dy = (la - M.y) / M.w;
        m = max(m, 1.0 - smoothstep(0.8, 1.05, sqrt(dx * dx + dy * dy) + edge));
    }
    return m;
}

// ------------------------------------------------------------------------------------------------ Feinstruktur
// Nah am Boden (Standpunkt, Tiefflug): weitere Rauschoktaven für Höhe und Helligkeit, je nach Größe eines Bildpunkts
// (gFoot = Bildpunkt in Körperradien) – aus der Ferne bricht die Schleife sofort ab.
static float gFoot = 1.0;
void detail(float3 s, float seed, inout float3 nl, inout float3 c, float amp)
{
    float f = 48.0;
    [loop] for (int k = 0; k < 8; ++k)
    {
        float fade = saturate(1.5 - f * gFoot * 3.0);
        if (fade <= 0.0) break;
        float3 p = s * f + seed * 3.1 + k * 17.0;
        float n0 = vnoise3(p); const float e = 0.3;
        float3 g = float3(vnoise3(p + float3(e, 0, 0)), vnoise3(p + float3(0, e, 0)), vnoise3(p + float3(0, 0, e))) - n0;
        g -= s * dot(g, s);
        nl = normalize(nl - g / e * amp * fade * 0.35);
        c *= 1.0 + (n0 - 0.5) * 0.35 * fade;
        f *= 3.0;
    }
}

// ------------------------------------------------------------------------------------------------ Oberflächen
// s: Richtung im Körper (x Nullmeridian, y Nordpol, z Osten), nl: Normale (Körper), Ergebnis: Albedo-Farbe; emis: Eigenleuchten
// Karte im Körpersystem abtasten (Länge Ost, Mitte = Nullmeridian); Mip-Stufe aus der Größe eines Bildpunkts (gFoot)
float4 planetTex(int slice, float lat, float lon)
{
    float2 uv = float2(0.5 + lon / (2.0 * PI), 0.5 - lat / PI);
    float lod = log2(max(gFoot * 2048.0 / (2.0 * PI), 1.0));
    return PlanetTex.SampleLevel(LinWrap, float3(uv, slice), lod);
}

float3 surface(BodyD b, float3 s, inout float3 nl, float nDotL, out float3 emis, out float spec)
{
    int type = (int)b.type, v = (int)(b.var + 0.5);
    float seed = b.seed;
    emis = 0; spec = 0;
    float lat = asin(clamp(s.y, -1.0, 1.0)), lon = atan2(s.z, s.x);
    int tex = (int)b.pad0;
    if (tex >= 0 && HAS_TEX)
    {
        float3 tc = planetTex(tex, lat, lon).rgb;
        if (type == 3)
        {
            // Erde: Tageskarte, Wolkenkarte, Stadtlichter der Nachtkarte; Meere glänzen (Blau überwiegt, dunkel)
            float cl = saturate(lum(planetTex(5, lat, lon).rgb) * 1.25);
            float ocean = saturate((tc.b - max(tc.r, tc.g) * 0.9) * 12.0) * (1.0 - smoothstep(0.08, 0.2, lum(tc)));
            spec = ocean * (1.0 - cl);
            float3 night = planetTex(4, lat, lon).rgb;
            emis = night * (1.0 - cl) * 0.02 * smoothstep(0.05, -0.15, nDotL);
            return lerp(tc * 1.15, float3(0.95, 0.95, 0.97), cl);
        }
        if (type == 1 || type == 4) { float3 g = 0; float fl = 0; craterField(s, 60.0, 0.6, 31u, g, fl); g -= s * dot(g, s); nl = normalize(nl - g * 0.25); }
        return tc;
    }
    float n1 = fbm3(s * 2.0 + seed, 5), n2 = fbm3(s * 7.0 + seed * 1.7, 4);
    float3 c = b.col1;
    float albF = 1.0;
    if (type == 1)                                                        // Gestein
    {
        if (v == 1)                                                       // Mond: Mare auf der Vorderseite
        {
            float mare = moonMaria(lon, lat, s);
            c = lerp(b.col1, b.col2, mare);
            craters(s, seed, 1.0 - 0.6 * mare, 4, nl, albF);
            // junge Strahlenkrater (Tycho, Kopernikus)
            float ray = pow(saturate(1.0 - length(s - normalize(float3(0.85, -0.68, -0.1))) * 2.2), 3.0) * (0.5 + 0.5 * vnoise3(s * 60.0));
            c *= 1.0 + 0.8 * ray;
        }
        else if (v == 3)                                                  // Ceres: dunkel, helle Salzflecken (Occator)
        {
            c = lerp(b.col1, b.col2, n1);
            craters(s, seed, 0.9, 3, nl, albF);
            float occ = smoothstep(0.9975, 0.9995, dot(s, normalize(float3(-0.48, 0.34, -0.81))));
            c = lerp(c, float3(1.2, 1.2, 1.15) * 4.0, occ);
        }
        else if (v == 4)                                                  // Kallisto: dunkel, dicht mit hellen Kratern
        {
            c = lerp(b.col1, b.col2 * 0.8, smoothstep(0.55, 0.75, n2));
            float3 gr = 0; float fl = 0;
            craterField(s, 14.0, 0.8, 11u, gr, fl); craterField(s, 34.0, 0.8, 13u, gr, fl);
            c = lerp(c, b.col2 * 1.4, saturate(fl * 2.0));
            craters(s, seed, 1.2, 3, nl, albF);
        }
        else if (v == 5)                                                  // Ganymed: dunkle alte Regionen, helles gefurchtes Eis
        {
            float dark = smoothstep(0.48, 0.56, n1);
            float groove = 0.5 + 0.5 * sin(dot(s, float3(0.3, 0.8, 0.5)) * 160.0 + n2 * 30.0);
            c = lerp(b.col1 * (0.9 + 0.2 * groove), b.col2, dark);
            craters(s, seed, 0.7, 3, nl, albF);
        }
        else if (v == 6)                                                  // Vesta: Rheasilvia am Südpol
        {
            c = lerp(b.col1, b.col2, n1);
            float basin = smoothstep(-0.55, -0.95, s.y);
            nl = normalize(nl + float3(0, 0.3, 0) * basin * (1.0 - basin) * 2.0);
            craters(s, seed, 1.0, 3, nl, albF);
        }
        else
        {
            c = lerp(b.col1, b.col2, smoothstep(0.42, 0.62, n1) * (v == 2 ? 0.6 : 1.0));
            craters(s, seed, v == 2 ? 1.3 : 1.0, 4, nl, albF);
        }
        c *= 0.85 + 0.3 * n2;
    }
    else if (type == 2)                                                   // Venus: Wolkendecke mit Y-förmigen Streifen
    {
        float sw = fbm3(float3(s.x * 1.5, s.y * 5.0 + 1.5 * abs(s.y) * sin(lon * 1.0), s.z * 1.5) + seed, 5);
        c = lerp(b.col1, b.col2, smoothstep(0.35, 0.75, sw) * 0.7);
    }
    else if (type == 3)                                                   // Erde: echte Küsten (EarthMap), Klimazonen, Wolkengürtel
    {
        float latd = lat / PI * 180.0, alat = abs(latd);
        bool hasMap = Sol[6].y > 0.5;
        float m0 = hasMap ? earthMap(lon, lat, 0) : smoothstep(0.5, 0.53, fbm3(s * 1.6 + 2.0, 7));
        float coastN = (fbm3(s * 18.0 + 4.1, 5) - 0.5) * 0.9 + (vnoise3(s * 70.0) - 0.5) * 0.3;
        float land = smoothstep(0.46, 0.54, m0 + coastN * 4.0 * m0 * (1.0 - m0));
        float dry = (hasMap ? earthMap(lon, lat, 1) : 0.0) * (0.7 + 0.6 * n2);
        float iceM = hasMap ? earthMap(lon, lat, 2) : smoothstep(0.80, 0.86, abs(s.y));
        float seaIce = (1.0 - land) * smoothstep(74.0, 80.0, latd + 5.0 * (n2 - 0.5));
        float3 trop = float3(0.030, 0.075, 0.022), sav = float3(0.16, 0.14, 0.065), temp = float3(0.055, 0.095, 0.032), bor = float3(0.030, 0.055, 0.028),
               tun = float3(0.14, 0.13, 0.10), des = float3(0.50, 0.39, 0.25), icec = float3(0.82, 0.85, 0.89);
        float3 lc = lerp(trop, sav, smoothstep(8.0, 18.0, alat));
        lc = lerp(lc, temp, smoothstep(28.0, 38.0, alat));
        lc = lerp(lc, bor, smoothstep(48.0, 56.0, alat));
        lc = lerp(lc, tun, smoothstep(63.0, 70.0, alat));
        lc = lerp(lc, des, saturate(dry * 1.3));
        lc *= 0.7 + 0.6 * fbm3(s * 25.0 + 1.7, 4);
        lc = lerp(lc, icec, saturate(iceM * 1.2));
        float3 ocean = lerp(float3(0.006, 0.022, 0.065), float3(0.014, 0.055, 0.085), smoothstep(0.12, 0.45, m0)) * (0.9 + 0.2 * n2);
        c = lerp(ocean, lc, land);
        c = lerp(c, icec * 0.95, seaIce);
        // Wolken: Tropen (ITCZ) und Westwindzonen bewölkt, Wendekreise klar
        float cov = 0.35 + 0.35 * exp(-(latd / 8.0) * (latd / 8.0)) + 0.4 * exp(-((alat - 55.0) / 12.0) * ((alat - 55.0) / 12.0)) - 0.3 * exp(-((alat - 24.0) / 8.0) * ((alat - 24.0) / 8.0));
        float3 cw = s + 0.35 * float3(fbm3(s * 3.0, 4), fbm3(s * 3.0 + 4.0, 4), fbm3(s * 3.0 + 8.0, 4)) - 0.175;
        float cn = fbm3(cw * 4.0, 6) * 0.75 + fbm3(cw * 15.0 + 3.0, 4) * 0.25;
        float cl = smoothstep(0.60 - 0.2 * cov, 0.76 - 0.16 * cov, cn);
        spec = (1.0 - land) * (1.0 - seaIce) * (1.0 - cl);
        c = lerp(c, float3(0.95, 0.95, 0.97), cl);
        // Stadtlichter auf der Nachtseite
        float city = land * (1.0 - iceM) * (1.0 - saturate(dry * 1.5)) * (1.0 - cl) * pow(saturate(fbm3(s * 40.0 + 2.0, 3) * 1.6 - 0.55), 2.0) * smoothstep(62.0, 45.0, alat);
        emis = float3(1.0, 0.68, 0.32) * city * 0.006 * smoothstep(0.05, -0.15, nDotL);
        albF = 1.0;
    }
    else if (type == 4)                                                   // Mars: echte Albedo-Merkmale, Vulkane, Valles Marineris
    {
        float lo = lon / PI * 180.0, la = lat / PI * 180.0;
        float edge = (fbm3(s * 5.0 + seed, 5) - 0.5) * 0.7;
        float dark = 0.15 * smoothstep(0.45, 0.65, fbm3(s * 9.0 + seed, 4));
        [unroll] for (int k = 0; k < 21; ++k)
        {
            float4 F = MarsF[k];
            float dl = lo - F.x; dl -= 360.0 * floor((dl + 180.0) / 360.0);
            float dx = dl * cos(lat) / F.z, dy = (la - F.y) / F.w;
            float g = 1.0 - smoothstep(0.6, 1.2, sqrt(dx * dx + dy * dy) + edge);
            dark += MarsS[k] * g;
        }
        dark += 0.35 * exp(-((la - 68.0) / 6.0) * ((la - 68.0) / 6.0)) + 0.3 * exp(-((la + 62.0) / 7.0) * ((la + 62.0) / 7.0));
        c = lerp(b.col1, b.col2, saturate(dark) * 0.85) * (1.0 + 0.25 * saturate(-dark));
        craters(s, seed, 0.5, 3, nl, albF);
        // Tharsis-Vulkane: flache Kegel mit Caldera
        [unroll] for (int vI = 0; vI < 5; ++vI)
        {
            float4 V = MarsV[vI];
            float3 vc = float3(cos(V.y * PI / 180.0) * cos(V.x * PI / 180.0), sin(V.y * PI / 180.0), cos(V.y * PI / 180.0) * sin(V.x * PI / 180.0));
            float ang = acos(clamp(dot(s, vc), -1.0, 1.0)) / PI * 180.0;
            float rr = ang / V.z;
            if (rr < 1.0)
            {
                float3 tdir = normalize(s - vc * dot(s, vc) + 1e-6);
                nl = normalize(nl + tdir * 0.35 * V.w * (1.0 - rr));
                c *= 1.0 - 0.35 * smoothstep(0.12, 0.05, rr);
            }
        }
        // Valles Marineris: Grabenbruch von 95° W bis 40° W bei ≈ 8–13° S
        float u = saturate((lo + 95.0) / 55.0);
        float vy = la - lerp(-6.5, -13.0, u) - 1.2 * sin(u * 9.0);
        float trench = smoothstep(1.4, 0.3, abs(vy)) * smoothstep(-97.0, -92.0, lo) * smoothstep(-36.0, -41.0, lo);
        c *= 1.0 - 0.45 * trench;
        nl = normalize(nl + float3(0, 1, 0) * sign(vy) * trench * 0.25);
        float cap = smoothstep(0.90, 0.95, abs(s.y) + 0.03 * (n2 - 0.5) + (s.y > 0 ? 0.0 : 0.02));
        c = lerp(c, float3(0.92, 0.92, 0.95), cap);
    }
    else if (type == 5)                                                   // Gasriesen: Bänder nach echter Breite, Turbulenz, Großer Roter Fleck
    {
        float tb = fbm3(float3(s.x * 3.0, s.y * 22.0, s.z * 3.0) + seed, 5);
        float tf = fbm3(float3(s.x * 9.0, s.y * 50.0, s.z * 9.0) + seed * 2.0, 4);
        float3 w2 = float3(s.x * 6.0, s.y * 30.0, s.z * 6.0) + 0.6 * float3(fbm3(s * 8.0 + 1.0, 3), 0, fbm3(s * 8.0 + 5.0, 3));
        float edd = fbm3(w2 + seed, 4);
        float la = lat / PI * 180.0 + (tb - 0.5) * 3.0 + (edd - 0.5) * 2.0;
        if (v == 1)
        {
            // NEB, SEB, NTB, STB, NNTB, SSTB
            float belt = 0.95 * exp(-pow((la - 13.0) / 5.0, 2.0)) + 0.9 * exp(-pow((la + 14.0) / 5.5, 2.0)) + 0.6 * exp(-pow((la - 27.0) / 2.8, 2.0))
                       + 0.55 * exp(-pow((la + 30.0) / 3.0, 2.0)) + 0.4 * exp(-pow((la - 36.0) / 2.5, 2.0)) + 0.4 * exp(-pow((la + 40.0) / 2.5, 2.0));
            belt = saturate(belt * (0.75 + 0.5 * tf));
            float3 zone = float3(0.95, 0.90, 0.80), beltC = float3(0.62, 0.44, 0.31), eq = float3(0.93, 0.83, 0.66);
            c = lerp(lerp(zone, eq, exp(-la * la / 30.0) * 0.6), beltC, belt);
            // Girlanden (dunkle, bläuliche Festons) am Südrand des NEB
            float fest = smoothstep(0.62, 0.75, edd) * exp(-pow((la - 7.5) / 1.5, 2.0));
            c = lerp(c, float3(0.35, 0.38, 0.45), fest * 0.7);
            float pol = smoothstep(42.0, 60.0, abs(la));
            c = lerp(c, float3(0.56, 0.55, 0.56) * (0.85 + 0.3 * edd), pol * 0.8);
            c *= 0.9 + 0.2 * tf;
            // Großer Roter Fleck bei 22° Süd
            float dl = lon - 1.2; dl = dl - 2.0 * PI * floor((dl + PI) / (2.0 * PI));
            float2 q = float2(dl * cos(lat) / 0.12, (lat + 0.39) / 0.055);
            float e = dot(q, q);
            float swirl = vnoise3(float3(q * 2.0 + float2(atan2(q.y, q.x) * 1.5, 0), seed));
            c = lerp(c, lerp(float3(0.75, 0.40, 0.25), float3(0.88, 0.58, 0.42), swirl), smoothstep(1.2, 0.6, e));
            c = lerp(c, float3(0.96, 0.92, 0.84), smoothstep(1.6, 1.25, e) * smoothstep(1.0, 1.25, e) * 0.5);
        }
        else
        {
            float belt = 0.5 * exp(-pow((abs(la) - 22.0) / 5.0, 2.0)) + 0.35 * exp(-pow((abs(la) - 36.0) / 4.0, 2.0)) + 0.3 * exp(-pow((abs(la) - 52.0) / 5.0, 2.0));
            c = lerp(b.col1, b.col2, saturate(belt * (0.8 + 0.4 * tf)));
            c *= 0.95 + 0.1 * tf;
            float ang = atan2(s.z, s.x); float hx = cos(PI / 6.0) / cos(fmod(abs(ang) + PI / 6.0, PI / 3.0) - PI / 6.0);
            c = lerp(c, float3(0.55, 0.6, 0.62), (s.y > 0 ? 1.0 : 0.0) * smoothstep(0.03, 0.0, abs(acos(s.y) - 0.21 * hx)) * 0.6);
            c = lerp(c, c * float3(0.75, 0.82, 0.95), smoothstep(0.88, 0.97, s.y));
        }
    }
    else if (type == 6)                                                   // Eisriesen
    {
        float tb = fbm3(float3(s.x * 2.0, s.y * 14.0, s.z * 2.0) + seed, 4);
        if (v == 1) c = lerp(b.col1, b.col2, 0.4 + 0.3 * sin(lat * 8.0 + tb)) * (1.0 + 0.12 * smoothstep(0.5, 0.9, abs(s.y)));
        else
        {
            c = lerp(b.col1, b.col2, 0.5 + 0.5 * sin(lat * 7.0 + tb * 2.0));
            float dl = lon + 0.8; dl = dl - 2.0 * PI * floor((dl + PI) / (2.0 * PI));
            float2 q = float2(dl * cos(lat) / 0.16, (lat + 0.35) / 0.08);
            c = lerp(c, float3(0.08, 0.12, 0.35), smoothstep(1.0, 0.5, dot(q, q)));
            float cir = smoothstep(0.68, 0.85, fbm3(float3(s.x * 6.0, s.y * 40.0, s.z * 6.0) + 3.0, 4)) * smoothstep(0.1, 0.0, abs(abs(lat) - 0.45));
            c = lerp(c, float3(0.95, 0.97, 1.0), cir);
        }
    }
    else if (type == 7 || type == 14 || type == 15 || type == 16)         // Eismonde
    {
        c = lerp(b.col1, b.col2, smoothstep(0.45, 0.7, n1) * 0.6);
        float amount = 1.0;
        if (type == 14)                                                   // Enceladus: Tigerstreifen am Südpol
        {
            float st = sin(dot(s.xz, float2(0.8, 0.6)) * 40.0 + n2 * 2.0);
            c = lerp(c, b.col2 * 0.75, smoothstep(-0.72, -0.82, s.y) * smoothstep(0.85, 1.0, st));
            amount = 0.5 * saturate(s.y + 0.6);
        }
        if (type == 15) c = lerp(b.col1, b.col2, smoothstep(-0.15, 0.25, -s.z + 0.25 * (n1 - 0.5)) * (1.0 - smoothstep(0.75, 0.9, abs(s.y))));   // Iapetus
        if (type == 16)                                                   // Triton: rosa Südpolkappe, „Melonenschale“
        {
            float cap = smoothstep(-0.05, -0.3, s.y + 0.1 * (n2 - 0.5));
            float cell = smoothstep(0.3, 0.7, fbm3(s * 18.0 + seed, 3));
            c = lerp(b.col2 * (0.85 + 0.3 * cell), b.col1 * 1.1, cap);
            float streak = smoothstep(0.7, 0.9, vnoise3(float3(s.x * 30.0, s.y * 4.0, s.z * 30.0))) * cap;
            c *= 1.0 - 0.4 * streak;
            amount = 0.3;
        }
        if (v == 1) c = lerp(c, b.col2, smoothstep(0.80, 0.92, s.y + 0.04 * n2));                       // Charon: Mordor Macula
        if (v == 2) { float3 hc = normalize(float3(0.2, 0.0, 0.98)); float dd = 1.0 - dot(s, hc); nl = normalize(nl + (s - hc) * smoothstep(0.12, 0.0, dd) * 2.0); c *= 1.0 - 0.15 * smoothstep(0.12, 0.08, dd); }   // Mimas: Herschel
        if (v == 3) c = lerp(c, b.col1 * 1.25, smoothstep(0.7, 0.9, vnoise3(float3(s.x * 20.0, s.y * 3.0, s.z * 20.0) + n1 * 3.0)) * smoothstep(0.1, -0.4, s.z));  // Schlieren
        if (v == 4) { float band = sin(dot(s, float3(0.6, 0.3, 0.74)) * 60.0 + n1 * 12.0); c = lerp(c, b.col2, smoothstep(0.6, 0.9, band) * smoothstep(0.45, 0.6, n1)); }   // Miranda
        craters(s, seed, amount, 4, nl, albF);
    }
    else if (type == 8)                                                   // Io: Schwefel, Vulkane
    {
        c = lerp(b.col1, float3(0.95, 0.92, 0.75), smoothstep(0.5, 0.7, n2));
        c = lerp(c, b.col2, smoothstep(0.55, 0.75, n1) * 0.7);
        c = lerp(c, float3(0.55, 0.45, 0.25), smoothstep(0.8, 0.95, abs(s.y)) * 0.6);
        float3 gr = 0; float fl = 0;
        craterField(s + 3.0, 9.0, 0.5, 77u, gr, fl);
        c = lerp(c, float3(0.06, 0.04, 0.03), smoothstep(0.55, 0.8, fl));
        c = lerp(c, float3(0.8, 0.25, 0.1), smoothstep(0.15, 0.3, fl) * smoothstep(0.55, 0.3, fl) * 0.6);
        emis = float3(1.0, 0.35, 0.08) * smoothstep(0.85, 0.95, fl) * 0.002;
    }
    else if (type == 9)                                                   // Titan: dichter Dunst
    {
        c = lerp(b.col1, b.col2, 0.5 + 0.5 * sin(lat * 3.0 + n1));
        c = lerp(c, c * 0.8, smoothstep(0.7, 0.95, s.y));
    }
    else if (type == 10)                                                  // Europa: Eis mit braunen Linien
    {
        float lines = 0;
        [unroll] for (int k = 0; k < 6; ++k)
        {
            float3 dir = normalize(rnd3(int3(k, 3, 7), 99u) * 2.0 - 1.0);
            float ln = abs(sin(dot(s, dir) * (12.0 + k * 5.0) + n1 * 6.0 + k));
            lines = max(lines, smoothstep(0.06, 0.0, ln));
        }
        float chaos = smoothstep(0.55, 0.7, n1);
        c = lerp(b.col1, b.col2, lines * 0.8 + chaos * 0.4);
        c *= 0.92 + 0.16 * n2;
    }
    else if (type == 11)                                                  // Pluto-artige: Herz, Cthulhu
    {
        c = lerp(b.col1 * 0.85, b.col1, n2);
        if (v == 0)
        {
            // Tombaugh Regio: zwei Lappen um Länge 180°, Breite 20° N
            float3 h1 = normalize(float3(-0.85, 0.35, 0.25)), h2 = normalize(float3(-0.85, 0.30, -0.35));
            float heart = max(smoothstep(0.90, 0.95, dot(s, h1) + 0.03 * n1), smoothstep(0.91, 0.96, dot(s, h2) + 0.03 * n1));
            float cth = smoothstep(0.35, 0.15, abs(s.y + 0.05 + 0.08 * (n1 - 0.5))) * smoothstep(-0.2, 0.3, s.x + 0.4 * (n2 - 0.5));
            c = lerp(c, b.col2, cth * 0.85);
            c = lerp(c, float3(1.0, 0.97, 0.94), heart);
            c = lerp(c, c * float3(0.9, 0.8, 0.65), smoothstep(0.6, 0.9, s.y));
            craters(s, seed, 0.5 * (1.0 - heart), 3, nl, albF);
        }
        else
        {
            c = lerp(b.col1, b.col2, smoothstep(0.4, 0.7, n1));
            craters(s, seed, 0.6, 3, nl, albF);
        }
    }
    else if (type == 12 || type == 13)                                    // unregelmäßig / Kometenkern
    {
        c = lerp(b.col1, b.col2, smoothstep(0.35, 0.7, n1));
        c *= 0.8 + 0.4 * n2;
    }
    return c * albF;
}

// ------------------------------------------------------------------------------------------------ Ringe
// Optische Tiefe τ und Farbe in Abhängigkeit vom Abstand (Einheiten); kind 1 Saturn (Cassini-Profil), 2 Uranus, 3 Neptun, 4 Jupiter, 5 Haumea
// fp: Breite eines Bildpunkts in Planetenradien (Feinstruktur ausblenden, wenn sie feiner als ein Pixel ist – sonst Flimmern)
float ringNoise(float x, float f, float y, float fp) { return lerp(0.5, vnoise3(float3(x * f, y, 0.5)), saturate(1.0 - fp * f * 1.5)); }
float ringTau(BodyD b, float r, out float3 col, float fp = 0.0)
{
    int k = (int)b.ringKind;
    float x = r / b.R;
    col = float3(0.8, 0.75, 0.68);
    float tau = 0;
    if (k == 1)
    {
        float fine = 0.55 + 0.9 * ringNoise(x, 900.0, 0.5, fp) * (0.6 + 0.4 * ringNoise(x, 130.0, 3.5, fp));
        if (x < 1.11) tau = 0;
        else if (x < 1.236) { tau = 0.002; col = float3(0.5, 0.48, 0.45); }
        else if (x < 1.527) { tau = 0.08 + 0.06 * smoothstep(1.4, 1.5, x); col = float3(0.42, 0.39, 0.35); tau *= 0.6 + 0.8 * ringNoise(x, 300.0, 1.5, fp); }
        else if (x < 1.95) { float u = (x - 1.527) / 0.423; tau = lerp(1.0, 2.8, smoothstep(0.0, 0.35, u)) * (u > 0.75 ? lerp(1.0, 1.5, (u - 0.75) * 4.0) : 1.0); col = float3(0.9, 0.80, 0.64); }
        else if (x < 2.025) { tau = 0.08 * (0.5 + ringNoise(x, 600.0, 2.5, fp)); col = float3(0.45, 0.42, 0.38); }
        else if (x < 2.27)
        {
            tau = 0.55 * (x < 2.09 ? 0.8 : 1.0) * (x > 2.20 ? 0.75 : 1.0); col = float3(0.80, 0.74, 0.65);
            if (abs(x - 2.2143) < 0.0027) tau = 0.003;                           // Encke-Lücke (325 km)
            if (abs(x - 2.2650) < 0.0004) tau = 0.0;                             // Keeler-Lücke
        }
        else if (abs(x - 2.3260) < 0.0012) { tau = 0.4; col = float3(0.85, 0.82, 0.78); }        // F-Ring
        tau *= (k == 1 && x > 1.527 && x < 1.95) ? 0.85 + 0.3 * fine : fine;
        // Farbe aus der echten Ringkarte (innen C-Ring 74 510 km … außen A-Ring 140 390 km)
        if (HAS_TEX)
        {
            float u = (x * 60268.0 - 74510.0) / (140390.0 - 74510.0);
            if (u > 0.0 && u < 1.0) col = PlanetTex.SampleLevel(LinWrap, float3(u, 0.5, 12), 0).rgb * 1.3;
        }
    }
    else if (k == 2)
    {
        static const float rr[9] = { 41837, 42234, 42571, 44718, 45661, 47176, 47627, 48300, 51149 };
        static const float ww[9] = { 3, 3, 3, 8, 8, 2, 2, 4, 40 };
        float km = x * 25559.0;
        [unroll] for (int i = 0; i < 9; ++i) { float d = (km - rr[i]) / ww[i]; tau += 1.2 * exp(-d * d); }
        col = float3(0.12, 0.12, 0.12);
    }
    else if (k == 3)
    {
        float km = x * 24764.0;
        float d1 = (km - 62933.0) / 25.0, d2 = (km - 53200.0) / 60.0;
        tau = 0.08 * exp(-d1 * d1) + 0.02 * exp(-d2 * d2) + 0.0005 * smoothstep(41900, 43000, km) * smoothstep(53000, 52000, km);
        col = float3(0.3, 0.28, 0.27);
    }
    else if (k == 4) { tau = 2e-5 * smoothstep(1.71, 1.72, x) * smoothstep(1.81, 1.80, x); col = float3(0.25, 0.2, 0.17); }
    else if (k == 5) { float d = (x - (2287.0 / 1050.0)) / 0.03; tau = 0.5 * exp(-d * d); col = float3(0.6, 0.6, 0.62); }
    return tau;
}

// ------------------------------------------------------------------------------------------------ Licht und Schatten
// Anteil der Sonnenscheibe, der von Punkt p aus sichtbar ist (andere Körper als Scheiben, Ringe mit ihrer Durchlässigkeit)
float sunVis(float3 p, int self)
{
    float3 toS = SUNP - p;
    float ds = length(toS); float3 L = toS / ds;
    float as = SUNR / ds;
    float vis = 1.0;
    int nb = NBODY;
    for (int j = 0; j < nb; ++j)
    {
        float4 a = Sol[BODY0 + j * BSTRIDE];
        int tj = (int)Sol[BODY0 + j * BSTRIDE + 1].w;
        if (tj == 0 || tj == 17) continue;                            // Sonne selbst; Raumfahrzeuge werfen keine (Kugel-)Schatten
        float3 v = a.xyz - p;
        float dv = dot(v, L);
        if (j != self && dv > 0.0 && dv < ds)
        {
            float lv = length(v);
            float aj = a.w / lv;
            float th = acos(clamp(dv / lv, -1.0, 1.0));
            if (th < aj + as)
            {
                float ov = saturate((aj + as - th) / (2.0 * min(aj, as) + 1e-12));
                ov = ov * ov * (3.0 - 2.0 * ov);
                vis *= 1.0 - ov * saturate((aj * aj) / (as * as));
            }
        }
        float4 rg = Sol[BODY0 + j * BSTRIDE + 7];
        if (rg.z > 0.5)
        {
            float3 ey = Sol[BODY0 + j * BSTRIDE + 2].xyz;
            float den = dot(L, ey);
            if (abs(den) > 1e-5)
            {
                float t = dot(a.xyz - p, ey) / den;
                if (t > 2e-3 * a.w && t < ds)                          // Abstand: kein Selbstschatten eines Ringpunkts durch Rundung
                {
                    float r = length(p + L * t - a.xyz);
                    if (r > rg.x && r < rg.y)
                    {
                        BodyD b = loadBody(j); float3 cc;
                        vis *= exp(-ringTau(b, r, cc) / max(abs(den), 0.02));
                    }
                }
            }
        }
    }
    return vis;
}
float irradiance(float3 p) { float3 v = SUNP - p; return AUU * AUU / max(dot(v, v), 1e-20); }

// ------------------------------------------------------------------------------------------------ Atmosphäre
// Farbabhängige Schwächung: Gas (Erde, Eisriesen, Pluto – Himmel bläulich) streut Blau → Blau wird stark geschwächt (Abendrot);
// Staub und Dunst (Mars, Titan, Venus – Himmel gelb/orange) schlucken Blau → ebenfalls Blau stärker, aber Himmel bleibt warm
float3 atmoExt(float3 col)
{
    return col.b > col.r ? 0.25 + col * 0.75 : 1.35 - col * 0.6;
}
// Einfachstreuung entlang [t0, t1] in der Hülle; Durchlässigkeit für das, was dahinter liegt
float3 atmosphere(BodyD b, float3 ro, float3 rd, float tEnd, inout float3 trans)
{
    float Ra = b.R + b.atmoH;
    float t0, t1;
    if (!sphereSpan(b.c, Ra, ro, rd, t0, t1)) return 0;
    t0 = max(t0, 0.0); t1 = min(t1, tEnd);
    if (t1 <= t0) return 0;
    float Hs = b.atmoH * 0.18;
    float sigma = b.atmoDen / max(b.atmoH, 1e-9) * 1.2;
    float3 ext = atmoExt(b.atmoCol);
    float3 Ls = normalize(SUNP - b.c);
    float irr = irradiance(b.c);
    float dt = (t1 - t0) / 12.0;
    float3 acc = 0;
    float mu = dot(rd, Ls), ph = 0.75 * (1.0 + mu * mu) + 0.6 * pow(saturate(mu), 8.0);
    [unroll] for (int i = 0; i < 12; ++i)
    {
        float3 x = ro + rd * (t0 + (i + 0.5) * dt);
        float3 rel = x - b.c;
        float rl = length(rel);
        float h = max(rl - b.R * (1.0 - b.flat * abs(dot(rel / rl, b.ey))), 0.0);
        float den = exp(-h / Hs);
        float cosS = dot(rel / rl, Ls);
        float light = smoothstep(-0.18, 0.08, cosS);
        float3 tSun = exp(-sigma * ext * Hs * den * 6.0 / max(cosS + 0.2, 0.08));       // Sonnenlicht verliert Blau im flachen Einfall → Abendrot
        float3 dTau = sigma * ext * den * dt;
        acc += trans * (1.0 - exp(-dTau)) / ext * b.atmoCol * light * tSun * ph;
        trans *= exp(-dTau);
    }
    return acc * irr;
}

// ------------------------------------------------------------------------------------------------ Kometen
float3 comets(float3 ro, float3 rd, float tEnd, uint seed)
{
    float3 sum = 0;
    int base = BODY0 + NBODY * BSTRIDE;
    for (int c = 0; c < NCOMET; ++c)
    {
        float4 k0 = Sol[base + c * CSTRIDE], k1 = Sol[base + c * CSTRIDE + 1], k2 = Sol[base + c * CSTRIDE + 2], k3 = Sol[base + c * CSTRIDE + 3];
        float3 N = k0.xyz; float Rc = k0.w;
        float3 I = k1.xyz; float Li = k1.w; float3 D = k2.xyz; float Ld = k2.w; float3 V = k3.xyz; float Bc = k3.w;
        float reach = max(max(Li, Ld) * 1.1, Rc * 6.0);
        float t0, t1;
        if (!sphereSpan(N, reach, ro, rd, t0, t1)) continue;
        t0 = max(t0, 0.0); t1 = min(t1, tEnd);
        if (t1 <= t0) continue;
        // Koma analytisch nah am Kern (sonst wäre sie bei großem Bereich zu grob abgetastet)
        float3 oc = ro - N;
        float tc = clamp(-dot(oc, rd), t0, t1);
        float bmin = length(oc + rd * tc);
        sum += float3(0.72, 0.92, 0.86) * Bc * (PI * Rc / max(bmin, Rc * 0.15)) * exp(-bmin / (3.0 * Rc)) * 0.6 * (tc > t0 && tc < t1 ? 1.0 : 0.3);
        const int NS = 64;
        float dt = (t1 - t0) / NS;
        float j = rnd(seed ^ (uint)c * 977u);
        [loop] for (int i = 0; i < NS; ++i)
        {
            float3 p = ro + rd * (t0 + (i + j) * dt) - N;
            // Ionenschweif: gerade von der Sonne weg, schmal, bläulich, mit Strähnen
            float s = dot(p, I);
            if (s > 0.0)
            {
                float3 q = p - I * s;
                float wi = Rc * 0.6 + s * 0.035;
                float pr = length(q) / wi;
                float str = 0.5 + 0.9 * vnoise3(float3(q.x / wi * 3.0, q.y / wi * 3.0 + s / Li * 3.0, q.z / wi * 3.0 - s / Li * 12.0));
                sum += float3(0.30, 0.55, 1.0) * Bc * 0.5 * exp(-pr * pr) * exp(-s / Li) * str * dt / wi;
            }
            // Staubschweif: gekrümmt (bleibt hinter der Bahnbewegung zurück), breit, gelblich
            float sd = dot(p, D);
            if (sd > 0.0)
            {
                float3 q = p - D * sd + V * (sd * sd / max(Ld, 1e-9) * 0.4);
                float wd = Rc * 0.8 + sd * 0.16;
                float pr = length(q) / wd;
                sum += float3(1.0, 0.88, 0.70) * Bc * 0.7 * exp(-pr * pr) * exp(-sd / Ld) * dt / wd;
            }
        }
    }
    return sum;
}

// ------------------------------------------------------------------------------------------------ Hauptpass
[numthreads(8, 8, 1)]
void solarCS(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= W || id.y >= H) return;
    uint seed = hash(id.x * 1973u + id.y * 9277u + Seed * 26699u);
    float2 jt = Jitter + float2(rnd(seed ^ 0x51ED270Bu), rnd(seed ^ 0x3C6EF372u)) * 0.25 - 0.125;
    float u = ((id.x + 0.5 + jt.x) / W * 2.0 - 1.0) * TanHalf * Aspect;
    float v = (1.0 - (id.y + 0.5 + jt.y) / H * 2.0) * TanHalf;
    float3 rd = normalize(CamF.xyz + u * CamR.xyz + v * CamU.xyz);
    float3 ro = 0;
    float expo = EXPO;

    // --- nächster Körper
    int nb = NBODY;
    float tHit = 1e30; int hit = -1; float3 hs = 0, hn = 0;
    for (int i = 0; i < nb; ++i)
    {
        float4 a = Sol[BODY0 + i * BSTRIDE];
        if (Sol[BODY0 + i * BSTRIDE + 9].x < 0.5) continue;               // nur Schattenwerfer
        float t0, t1;
        float bound = a.w * max(1.0, max(Sol[BODY0 + i * BSTRIDE + 8].x, max(Sol[BODY0 + i * BSTRIDE + 8].y, Sol[BODY0 + i * BSTRIDE + 8].z))) * 1.2;
        if (!sphereSpan(a.xyz, bound, ro, rd, t0, t1) || t0 > tHit) continue;
        BodyD b = loadBody(i);
        float t; float3 s, n;
        if ((int)b.type == 17)
        {
            float mt;
            if (hitCraft(b, ro, rd, t, n, mt) && t < tHit) { tHit = t; hit = i; hs = float3(mt, 0, 0); hn = n; }
        }
        else if ((int)b.type == 12 || (int)b.type == 13)
        {
            if (hitIrregular(b, ro, rd, t, s, n) && t < tHit) { tHit = t; hit = i; hs = s; hn = n; }
        }
        else if (hitEllipsoid(b, ro, rd, t, s) && t < tHit)
        {
            tHit = t; hit = i; hs = s;
            hn = normalize(toWorld(b, s * float3(1.0, 1.0 / (1.0 - b.flat), 1.0)));
        }
    }

    float3 col = 0;
    float3 trans = 1;
    float visHit = 1, skyGlow = 0;
    float skyTrans = 1;
    if (hit >= 0)
    {
        BodyD b = loadBody(hit);
        float3 p = rd * tHit;
        int type = (int)b.type;
        if (type == 0)
        {
            // Sonne: Randverdunkelung, Granulation, Flecken
            float mu = saturate(dot(hn, -rd));
            float3 sl = hs;
            float gran = fbm3(sl * 160.0 + Time * 0.0005, 3);
            float sf = fbm3(sl * 9.0 + b.seed, 4), belt = smoothstep(0.35, 0.1, abs(abs(sl.y) - 0.25));
            float spots = smoothstep(0.80, 0.86, sf) * belt, pen = smoothstep(0.76, 0.80, sf) * belt;
            float3 bb = blackbody(5772.0); bb /= lum(bb);
            float3 limb = float3(1.0 - 0.55 * (1.0 - pow(mu, 0.9)), 1.0 - 0.65 * (1.0 - pow(mu, 0.8)), 1.0 - 0.78 * (1.0 - pow(mu, 0.7)));
            col = SUNL * bb * limb * (0.9 + 0.2 * gran) * (1.0 - 0.35 * pen - 0.5 * spots);
        }
        else if (type == 17)
        {
            // Raumfahrzeug: Material aus der Form, Lambert + Glanz, Schatten der Himmelskörper (z. B. im Erdschatten dunkel)
            float spec; float3 emis;
            float3 lp = toLocal(b, p - b.c) * 1.0e6;                     // Meter im Fahrzeug
            float3 alb = craftMat(hs.x, lp, spec, emis);
            float3 L = normalize(SUNP - p);
            float ndl = dot(hn, L);
            float vis = ndl > -0.05 ? sunVis(p, hit) : 0.0;
            float irr = irradiance(p);
            col = alb * irr * saturate(ndl) * vis;
            float3 hv = normalize(L - rd);
            col += spec * (pow(saturate(dot(hn, hv)), 120.0) * 2.0 + pow(saturate(dot(hn, hv)), 12.0) * 0.08) * irr * vis * saturate(ndl * 4.0);
            if (b.parent >= 0.0)
            {
                BodyD pb = loadBody((int)b.parent);
                float3 toP = pb.c - p; float dp = length(toP);
                col += alb * irradiance(pb.c) * pb.alb * 0.4 * (pb.R * pb.R) / (dp * dp) * saturate(dot(hn, toP / dp));
            }
            col += emis;
        }
        else
        {
            float3 sl = hs;                                                // Kugelrichtung (Körper)
            float3 nl = toLocal(b, hn);
            if (type == 12 || type == 13) { sl = normalize(hs); }
            float3 L = normalize(SUNP - p);
            float ndl0 = dot(hn, L);
            float3 emis; float spec;
            gFoot = tHit * 2.0 * TanHalf / H / b.R;
            float3 alb = surface(b, sl, nl, ndl0, emis, spec) * b.alb;
            if (type != 2 && type != 5 && type != 6 && type != 9) detail(sl, b.seed, nl, alb, type == 3 ? 0.12 : type == 12 || type == 13 ? 0.9 : 0.6);
            float3 n = (type == 12 || type == 13) ? hn : normalize(toWorld(b, nl));
            float ndl = dot(n, L);
            float vis = ndl > -0.05 ? sunVis(p, hit) : 0.0;
            visHit = vis;
            float irr = irradiance(p);
            // Lommel-Seeliger/Lambert-Mischung: atmosphärelose Körper wirken flacher („Vollmond ohne Randverdunkelung“)
            float mu0 = saturate(ndl), mu = saturate(dot(n, -rd));
            bool airless = b.atmoH <= 0.0 && type != 5 && type != 6;
            float brdf = airless ? lerp(mu0, 2.0 * mu0 / (mu0 + mu + 1e-4), 0.6) : mu0;
            col = alb * irr * brdf * vis;
            if (b.atmoH > 0.0)
            {
                // direktes Sonnenlicht durch die Luftmasse: flach einfallend rot und schwach (Abendrot am Boden)
                float mu0g = dot(normalize(p - b.c), L);
                float am = 1.0 / (max(mu0g, 0.0) + 0.035);
                float sig = b.atmoDen / max(b.atmoH, 1e-9) * 1.2, Hs0 = b.atmoH * 0.18;
                col *= exp(-sig * Hs0 * min(am, 30.0) * atmoExt(b.atmoCol) * 0.5);
            }
            if (spec > 0.0)
            {
                float3 hv = normalize(L - rd);
                col += float3(1.0, 0.95, 0.85) * spec * (pow(saturate(dot(n, hv)), 400.0) * 0.5 + pow(saturate(dot(n, hv)), 40.0) * 0.06) * irr * vis * saturate(ndl * 4.0);
            }
            col += emis;
            // Licht des Mutterplaneten (Erdschein): schwaches Fülllicht
            if (b.parent >= 0.0)
            {
                BodyD pb = loadBody((int)b.parent);
                float3 toP = pb.c - p; float dp = length(toP);
                float phaseP = 0.5 + 0.5 * dot(normalize(SUNP - pb.c), -toP / dp);
                col += alb * irradiance(pb.c) * pb.alb * 0.6 * (pb.R * pb.R) / (dp * dp) * saturate(dot(n, toP / dp)) * phaseP;
            }
        }
        skyTrans = 0;
    }

    // --- Ringe (vor dem Körper oder statt Himmel)
    for (int r = 0; r < nb; ++r)
    {
        float4 rg = Sol[BODY0 + r * BSTRIDE + 7];
        if (rg.z < 0.5 || Sol[BODY0 + r * BSTRIDE + 9].x < 0.5) continue;
        float3 c = Sol[BODY0 + r * BSTRIDE].xyz, ey = Sol[BODY0 + r * BSTRIDE + 2].xyz;
        float den = dot(rd, ey);
        if (abs(den) < 1e-7) continue;
        float t = dot(c, ey) / den;
        if (t <= 0.0 || t > tHit) continue;
        float3 p = rd * t;
        float rr = length(p - c);
        if (rr < rg.x || rr > rg.y) continue;
        BodyD b = loadBody(r);
        float3 rc;
        float tau = ringTau(b, rr, rc, 2.0 * TanHalf / H * t / max(abs(den), 0.05) / b.R);
        if (tau <= 0.0) continue;
        float muv = max(abs(den), 0.02);
        float a = 1.0 - exp(-tau / muv);
        float3 L = normalize(SUNP - p);
        float mus = dot(L, ey);
        bool litSide = (mus > 0.0) == (dot(-rd, ey) > 0.0);
        float vis = sunVis(p, -1);
        // beleuchtete Seite: Reflexion; Rückseite: nur durchscheinendes Licht (dünne Stellen leuchten, dichte bleiben dunkel)
        float refl = litSide ? (1.0 - exp(-tau / max(abs(mus), 0.02))) * 0.9 : exp(-tau / max(abs(mus), 0.02)) * (1.0 - exp(-tau)) * 1.6;
        float fwd = pow(saturate(dot(rd, L)), 6.0) * ((int)b.ringKind == 3 || (int)b.ringKind == 4 ? 8.0 : 0.6);
        float3 rcol = rc * irradiance(p) * vis * (refl + fwd) * 0.6;
        col = col * (1.0 - a) + rcol * (a > 1e-4 ? 1.0 : 0.0) * 1.0;
        trans *= 1.0 - a;
        skyTrans *= 1.0 - a;
        break;
    }

    // --- Atmosphären
    for (int q = 0; q < nb; ++q)
    {
        if (Sol[BODY0 + q * BSTRIDE + 6].w <= 0.0 || Sol[BODY0 + q * BSTRIDE + 9].x < 0.5) continue;
        BodyD b = loadBody(q);
        float3 tr = 1;
        float3 ins = atmosphere(b, ro, rd, tHit, tr);
        if (q == hit) ins *= lerp(1.0, visHit, 0.9);
        skyGlow += lum(ins);
        col = col * tr + ins;
        skyTrans *= lum(tr);
    }

    col *= expo;

    // --- Himmel, Sonnenkorona, Punkte
    float3 dsky = float3(dot(Sol[2].xyz, rd), dot(Sol[3].xyz, rd), dot(Sol[4].xyz, rd));
    float ext = 1;
    float sunD = length(SUNP);
    if (hit < 0 || tHit > sunD)
    {
        float3 sDir = SUNP / sunD;
        float cth = dot(rd, sDir);
        float th = acos(clamp(cth, -1.0, 1.0)), ths = SUNR / sunD;
        if (th > ths && cth > 0.0)
        {
            float x = th / ths;
            float ang = atan2(dot(rd, normalize(cross(sDir, float3(0, 1, 0)))), dot(rd, normalize(cross(sDir, cross(sDir, float3(0, 1, 0))))));
            float streamer = 0.6 + 0.8 * pow(vnoise3(float3(ang * 3.0, 0.5, 0.5)), 2.0) * (0.6 + 0.4 * smoothstep(0.3, 0.9, abs(sin(ang))));
            float corona = 1.2e-6 * pow(x, -2.6) * streamer + 2e-7 * pow(x, -1.6);
            col += SUNL * corona * float3(1.0, 0.95, 0.9) * trans * expo * smoothstep(60.0, 20.0, x);
        }
    }
    // heller Taghimmel überstrahlt Milchstraße und Sterne
    float dayDim = 1.0 / (1.0 + 400.0 * skyGlow * expo);
    if (skyTrans > 1e-3)
    {
        float3 skyCol;
        if (HAS_SKY)
        {
            // Panorama in galaktischen Koordinaten: Länge l wächst nach links, Mitte = galaktisches Zentrum
            float3 g = float3(dot(Sol[7].xyz, rd), dot(Sol[8].xyz, rd), dot(Sol[9].xyz, rd));
            float gl = atan2(g.y, g.x), gb = asin(clamp(g.z, -1.0, 1.0));
            float lodS = log2(max(4096.0 / (2.0 * PI) * 2.0 * TanHalf / H, 1.0));
            skyCol = SkyTex.SampleLevel(LinWrap, float2(0.5 - gl / (2.0 * PI), 0.5 - gb / PI), lodS).rgb * Sol[7].w;
        }
        else skyCol = sky(dsky, ext);
        col += skyCol * SKYGAIN * skyTrans * lum(trans) * dayDim;
    }
    uint o = id.y * W + id.x;
    if (SampleIdx == 0)
    {
        float dd = asfloat(DotAcc[o * 4 + 3]);
        if (dd < tHit) col += float3(DotAcc[o * 4], DotAcc[o * 4 + 1], DotAcc[o * 4 + 2]) / 2048.0 * Sol[6].x * (hit < 0 ? lum(trans) * dayDim : 1.0);
    }
    col += comets(ro, rd, tHit, seed) * expo;
    col = min(col, 400.0);
    float4 cur = float4(col, 1);
    Accum[o] = AccumAlpha >= 0.999 ? cur : lerp(Accum[o], cur, AccumAlpha);
    if (SampleIdx == 0) SkyDir[o] = float4(dsky, skyTrans * sqrt(ext) * Sol[5].z * dayDim);
}

// ------------------------------------------------------------------------------------------------ Punkte
[numthreads(256, 1, 1)]
void solarClear(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= W * H) return;
    DotAcc[id.x * 4] = 0; DotAcc[id.x * 4 + 1] = 0; DotAcc[id.x * 4 + 2] = 0; DotAcc[id.x * 4 + 3] = 0x7F7FFFFFu;
}

[numthreads(256, 1, 1)]
void solarDots(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)Sol[5].x) return;
    float4 a = DotsIn[id.x * 2], f = DotsIn[id.x * 2 + 1];
    float3 p = a.xyz;
    float z = dot(p, CamF.xyz);
    if (z <= 0.0) return;
    float x = dot(p, CamR.xyz) / (z * TanHalf * Aspect), y = dot(p, CamU.xyz) / (z * TanHalf);
    if (abs(x) > 1.02 || abs(y) > 1.02) return;
    float px = (x + 1.0) * 0.5 * W - 0.5, py = (1.0 - y) * 0.5 * H - 0.5;
    float pix = 2.0 * TanHalf / H;
    float d2 = dot(p, p);
    float3 val = f.rgb / (d2 * pix * pix) * EXPO;
    val = min(val, 5.0e4);
    int2 i0 = int2((int)floor(px), (int)floor(py)); float2 fr = float2(px, py) - float2(i0);
    uint depth = asuint(sqrt(d2));
    // benannte Körper (Planeten, große Monde): kleiner Lichthof, Mitte so hell wie berechnet → heben sich von Sternen ab
    if (f.w > 0.0)
    {
        int2 c0 = int2((int)floor(px + 0.5), (int)floor(py + 0.5));
        for (int dy = -3; dy <= 3; ++dy)
            for (int dx = -3; dx <= 3; ++dx)
            {
                int2 q = c0 + int2(dx, dy);
                if (q.x < 0 || q.y < 0 || q.x >= (int)W || q.y >= (int)H) continue;
                float2 dd = float2(q) - float2(px, py);
                float r2 = dot(dd, dd);
                float wgt = 0.55 * exp(-r2 / (f.w * f.w)) + 0.08 * exp(-r2 / (4.0 * f.w * f.w));
                uint3 v = (uint3)(min(val * 0.6, 40.0) * wgt * 2048.0 + 0.5);
                if (v.x + v.y + v.z == 0) continue;
                uint o = (uint)q.y * W + (uint)q.x;
                InterlockedAdd(DotAcc[o * 4], v.x); InterlockedAdd(DotAcc[o * 4 + 1], v.y); InterlockedAdd(DotAcc[o * 4 + 2], v.z);
                InterlockedMin(DotAcc[o * 4 + 3], depth);
            }
    }
    [unroll] for (int k = 0; k < 4; ++k)
    {
        int2 q = i0 + int2(k & 1, k >> 1);
        if (q.x < 0 || q.y < 0 || q.x >= (int)W || q.y >= (int)H) continue;
        float w = ((k & 1) ? fr.x : 1.0 - fr.x) * ((k >> 1) ? fr.y : 1.0 - fr.y);
        uint o = (uint)q.y * W + (uint)q.x;
        uint3 v = (uint3)(val * w * 2048.0 + 0.5);
        if (v.x + v.y + v.z == 0) continue;
        InterlockedAdd(DotAcc[o * 4], v.x); InterlockedAdd(DotAcc[o * 4 + 1], v.y); InterlockedAdd(DotAcc[o * 4 + 2], v.z);
        InterlockedMin(DotAcc[o * 4 + 3], depth);
    }
}
