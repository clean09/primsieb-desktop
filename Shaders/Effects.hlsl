// ============================================================================================================
// Singularität – Partikel, Hochskalierung (Ein-/Ausgabe des neuronalen Netzes) und Nachbearbeitung
// Alle Puffer sind strukturierte Puffer (Root-Deskriptoren); je Durchgang 16 Root-Konstanten in b1.
// ============================================================================================================

cbuffer Pass : register(b1)
{
    uint4 U0;     // meist: Quelle W, H, Ziel W, H
    uint4 U1;
    float4 F0;
    float4 F1;
};

RWStructuredBuffer<float4> Src0 : register(u3);         // Eingänge ebenfalls als UAV (alle Puffer bleiben im UAV-Zustand)
RWStructuredBuffer<float4> Src1 : register(u4);
RWStructuredBuffer<uint>   SrcU : register(u5);
RWStructuredBuffer<float4> Dst0 : register(u0);
RWStructuredBuffer<float4> Dst1 : register(u1);
RWStructuredBuffer<uint>   DstU : register(u2);

#define PI 3.14159265
#define DISK_OUT 18.0

uint hash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
float rnd(uint x) { return (float)(hash(x) & 0xFFFFFF) / 16777216.0; }

// ------------------------------------------------------------------------------------------------ Partikel
// Paczyński-Wiita-Potential (M = 0,5, r_s = 1). U0.x = Anzahl, U0.y = Bild, F0.x = dt, F0.y = r_in. Dst0 = Ort, Dst1 = Tempo
[numthreads(256, 1, 1)]
void particles(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= U0.x) return;
    float3 x = Dst0[i].xyz, v = Dst1[i].xyz;
    float dt = F0.x;
    [unroll] for (int s = 0; s < 4; ++s)
    {
        float r = length(x);
        float3 a = -0.5 / ((r - 1.0) * (r - 1.0)) * x / r;
        a -= 0.002 * v;
        a.y -= 0.02 * x.y;
        v += a * dt * 0.25;
        x += v * dt * 0.25;
    }
    float r = length(x);
    if (r < max(F0.y, 1.3) * 0.95 || r > DISK_OUT + 4.0 || isnan(r))
    {
        uint h = hash(i * 747796405u + U0.y * 2891336453u);
        float rr = 7.0 + 10.0 * rnd(h), ph = 2.0 * PI * rnd(h ^ 77u);
        x = float3(rr * cos(ph), 0.05 * (rnd(h ^ 99u) - 0.5), rr * sin(ph));
        float vc = sqrt(0.5 * rr) / (rr - 1.0);
        v = vc * float3(-sin(ph), 0.0, cos(ph)) * (0.97 + 0.05 * rnd(h ^ 5u));
    }
    Dst0[i] = float4(x, 1.0);
    Dst1[i] = float4(v, 0.0);
}

// Partikel in die Dichtetextur eintragen. U0.x = Anzahl, U0.z = TexR, U0.w = TexP, F0.y = r_in. Src0 = Ort
[numthreads(256, 1, 1)]
void deposit(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= U0.x) return;
    float3 x = Src0[i].xyz;
    float r = length(x.xz);
    float rin = F0.y;
    if (r < rin || r >= DISK_OUT) return;
    float phi = atan2(x.z, x.x);
    int ir = (int)((r - rin) / (DISK_OUT - rin) * U0.z);
    int ip = (int)((phi + PI) / (2.0 * PI) * U0.w);
    InterlockedAdd(DstU[clamp(ir, 0, (int)U0.z - 1) * U0.w + clamp(ip, 0, (int)U0.w - 1)], 64u);
}

// Einschlag-Flecken in Scheibenkoordinaten: je Texel (r, φ) alle Flecken aufsummieren – einmal pro Bild statt für jeden
// Abtastpunkt jedes Strahls. Flecken laufen mit der Kepler-Geschwindigkeit um (innen schneller → werden zu Spiralarmen).
// U0.x = TexR, U0.y = TexP, U0.z = Anzahl Flecken, F0.x = Zeit, F0.y = r_in. Dst0.x = Dichte
StructuredBuffer<float4> HotIn : register(t4);
[numthreads(64, 4, 1)]
void hotspots(uint3 id : SV_DispatchThreadID)
{
    uint TexR = U0.x, TexP = U0.y;
    if (id.x >= TexP || id.y >= TexR) return;
    float rin = F0.y, time = F0.x;
    float r = rin + (id.y + 0.5) / TexR * (DISK_OUT - rin);
    float phi = -PI + (id.x + 0.5) / TexP * 2.0 * PI;
    float om = sqrt(0.5 / (r * r * r));
    float dens = 0.0;
    for (uint k = 0; k < U0.z; ++k)
    {
        float4 hs = HotIn[k];
        float age = time - hs.z;
        if (age < 0.0) continue;
        float ph = phi - (hs.y + om * age);
        ph -= 2.0 * PI * floor((ph + PI) / (2.0 * PI));
        float dr = r - hs.x;
        float sr = 0.35 + 0.012 * age, st = 0.5 + 0.03 * age;
        dens += hs.w * exp(-dr * dr / (sr * sr) - (ph * r) * (ph * r) / (st * st)) * exp(-age / 90.0);
    }
    Dst0[id.y * TexP + id.x] = float4(dens, 0, 0, 0);
}

// Dichte langsam abklingen lassen. U0.x = Anzahl Texel
[numthreads(256, 1, 1)]
void decay(uint3 id : SV_DispatchThreadID)
{
    if (id.x < U0.x) { uint v = DstU[id.x]; DstU[id.x] = v - (v >> 3); }
}

// ------------------------------------------------------------------------------------------------ Sterne in Zielauflösung
// Der Raytracer merkt sich je Pixel die Richtung, in der der (gekrümmte) Strahl ins All entkommt. Hier wird sie auf die
// Zielauflösung interpoliert und das Sternenfeld erst dann ausgewertet → gestochen scharfe, trotzdem gelinste Sterne.
float3 blackbody(float T)
{
    float t = clamp(T, 1000.0, 40000.0) / 100.0;
    float r = t <= 66.0 ? 1.0 : 1.2929362 * pow(t - 60.0, -0.1332048);
    float g = t <= 66.0 ? 0.3900816 * log(t) - 0.6318414 : 1.1298909 * pow(t - 60.0, -0.0755148);
    float b = t >= 66.0 ? 1.0 : (t <= 19.0 ? 0.0 : 0.5432068 * log(t - 10.0) - 1.1962541);
    float3 c = saturate(float3(r, g, b));
    return c * c;
}
// sharp: Schärfe des Sternscheibchens (in Zellen), halo: schwacher Lichthof um helle Sterne
// Ein Stern je Zelle eines Würfelnetzes. pix = Größe eines Bildpunkts (rad): Sterne werden nie kleiner als ≈ 1 Bildpunkt
// gezeichnet (sonst flimmern sie als einzelne harte Pixel), die Helligkeit bleibt dabei erhalten. Die 2 × 2 nächsten Zellen
// werden ausgewertet, damit Sterne und Lichthöfe nicht an Zellgrenzen abgeschnitten werden (sonst eckig).
float3 starLayer(float3 d, float K, uint salt, float density, float bright, float sharp, float halo, float pix)
{
    float3 a = abs(d);
    uint face; float2 uv;
    if (a.x >= a.y && a.x >= a.z) { face = d.x > 0 ? 0 : 1; uv = d.yz / a.x; }
    else if (a.y >= a.z) { face = d.y > 0 ? 2 : 3; uv = d.xz / a.y; }
    else { face = d.z > 0 ? 4 : 5; uv = d.xy / a.z; }
    float2 g = uv * K;
    float pc = pix * K * 0.5;                                        // Bildpunkt in Zellen (Zelle ≈ 2/K rad)
    float sh = min(sharp, 0.9 / max(pc * pc, 1e-6)), gain = sh / sharp;
    float2 base = floor(g - 0.5);
    float3 sum = 0;
    [unroll] for (int k = 0; k < 4; ++k)
    {
        float2 cell = base + float2(k & 1, k >> 1);
        uint h = hash((uint)(int)cell.x * 1973u ^ (uint)(int)cell.y * 9277u ^ face * 26699u ^ salt);
        if ((float)(h & 1023u) >= density) continue;
        float2 c = cell + 0.25 + 0.5 * float2(rnd(h ^ 1u), rnd(h ^ 2u));
        float d2 = dot(g - c, g - c);
        float br = (pow(rnd(h ^ 3u), 12.0) * 9.0 + 0.25) * bright;
        sum += blackbody(2800.0 + 10000.0 * pow(rnd(h ^ 4u), 1.5)) * br * (gain * exp(-d2 * sh) + halo * exp(-d2 * 7.0));
    }
    return sum;
}
float3 starsAt(uint SW, uint SH, float2 p, float boost, float scale)
{
    int2 i = (int2)floor(p); float2 f = p - i;
    int x0 = clamp(i.x, 0, (int)SW - 1), x1 = clamp(i.x + 1, 0, (int)SW - 1), y0 = clamp(i.y, 0, (int)SH - 1), y1 = clamp(i.y + 1, 0, (int)SH - 1);
    float4 a = Src1[y0 * SW + x0], b = Src1[y0 * SW + x1], c = Src1[y1 * SW + x0], d = Src1[y1 * SW + x1];
    float4 e;
    bool smooth = min(min(a.w, b.w), min(c.w, d.w)) > 0.0 && min(min(dot(a.xyz, b.xyz), dot(a.xyz, c.xyz)), dot(a.xyz, d.xyz)) > 0.9995;
    if (smooth) e = lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
    else e = f.y < 0.5 ? (f.x < 0.5 ? a : b) : (f.x < 0.5 ? c : d);            // an Kanten (Photonenring, Scheibe): nächster Nachbar
    if (e.w <= 0.0) return 0;
    float3 dir = normalize(e.xyz);
    // Winkelgröße eines Zielbildpunkts aus dem Abstand benachbarter Richtungen (gilt auch, wo die Raumzeit stark linst)
    float pix = smooth ? max(length(normalize(b.xyz) - normalize(a.xyz)), length(normalize(c.xyz) - normalize(a.xyz))) * scale : 0.0004;
    float bw = dot(dir, float3(-0.01381, -0.77434, -0.63261));
    float band = exp(-bw * bw * 20.0);
    // e.w = Durchlässigkeit von Gas und Staub (Wurzel) → hinter Dunkelwolken verschwinden die Sterne fast ganz
    float m = boost - 1.0;                                           // > 0: prächtiger Himmel (dichter, mehr helle Sterne)
    float3 s = starLayer(dir, 220.0, 0u, 12.0 + 10.0 * m, 1.0, 16.0, 0.0, pix)
             + starLayer(dir, 520.0, 777u, (16.0 + 50.0 * band) * (1.0 + m), 0.30, 16.0, 0.0, pix)
             + starLayer(dir, 1100.0, 4099u, (14.0 + 110.0 * band) * (1.0 + 1.5 * m), 0.12, 20.0, 0.0, pix)
             + starLayer(dir, 60.0, 9173u, 3.0 + 2.0 * m, 5.0, 110.0, 0.012 * (1.0 + m), pix);        // wenige, grelle Riesen mit Lichthof
    return s * e.w * e.w;
}

// ------------------------------------------------------------------------------------------------ Hochskalierung
// Belichtetes HDR wird für das Netz umkehrbar komprimiert: y = x / (1 + x) (Reinhard), danach wieder entpackt.
// srIn: Src0 (interne Auflösung, U0.xy) → DstU = FP16-Tensor NCHW [1, 3, H, W] (je uint zwei Werte). F0.x = Belichtung
[numthreads(8, 8, 1)]
void srIn(uint3 id : SV_DispatchThreadID)
{
    uint W = U0.x, H = U0.y;
    uint x = id.x * 2, y = id.y;
    if (x >= W || y >= H) return;
    float3 a = max(Src0[y * W + x].rgb * F0.x, 0.0), b = max(Src0[y * W + min(x + 1, W - 1)].rgb * F0.x, 0.0);
    a = a / (1.0 + a); b = b / (1.0 + b);
    uint plane = W * H, base = (y * W + x) >> 1;
    DstU[base]                  = f32tof16(a.r) | (f32tof16(b.r) << 16);
    DstU[base + (plane >> 1)]   = f32tof16(a.g) | (f32tof16(b.g) << 16);
    DstU[base + plane]          = f32tof16(a.b) | (f32tof16(b.b) << 16);
}

// Bikubisch (Catmull-Rom) – ohne Netz bzw. zum Vergleich. Src0 (U0.xy) → Dst0 (U0.zw), F0.x = Belichtung
float3 fetch(uint W, uint H, int x, int y) { return Src0[clamp(y, 0, (int)H - 1) * W + clamp(x, 0, (int)W - 1)].rgb; }
float4 cr(float t) { float t2 = t * t, t3 = t2 * t; return float4(-0.5 * t3 + t2 - 0.5 * t, 1.5 * t3 - 2.5 * t2 + 1.0, -1.5 * t3 + 2.0 * t2 + 0.5 * t, 0.5 * t3 - 0.5 * t2); }
[numthreads(8, 8, 1)]
void upscale(uint3 id : SV_DispatchThreadID)
{
    uint SW = U0.x, SH = U0.y, DW = U0.z, DH = U0.w;
    if (id.x >= DW || id.y >= DH) return;
    float2 p = (float2(id.xy) + 0.5) * float2(SW, SH) / float2(DW, DH) - 0.5;
    int2 i = (int2)floor(p); float2 f = p - i;
    float4 wx = cr(f.x), wy = cr(f.y);
    float3 s = 0;
    [unroll] for (int y = 0; y < 4; ++y)
    {
        float3 row = 0;
        [unroll] for (int x = 0; x < 4; ++x) row += fetch(SW, SH, i.x - 1 + x, i.y - 1 + y) * wx[x];
        s += row * wy[y];
    }
    float3 st = F0.y > 0.0 ? starsAt(SW, SH, p, F0.y, (float)SW / DW) : 0;
    Dst0[id.y * DW + id.x] = float4((max(s, 0.0) + st) * F0.x, 1);
}

// srOut: Netz-Ausgang (Residuum, FP16-Tensor [1,3,H2,W2], SrcU) + bikubische Vergrößerung des komprimierten Eingangs
// (Src0, interne Auflösung U0.xy) → Dst0 = belichtetes HDR in Zielauflösung (U0.zw). F0.x = Belichtung
float3 comp(float3 c) { c = max(c * F0.x, 0.0); return c / (1.0 + c); }
float3 cubicComp(uint SW, uint SH, float2 p)
{
    int2 i = (int2)floor(p); float2 f = p - i;
    float4 wx = cr(f.x), wy = cr(f.y);
    float3 s = 0;
    [unroll] for (int y = 0; y < 4; ++y)
    {
        float3 row = 0;
        [unroll] for (int x = 0; x < 4; ++x) row += comp(fetch(SW, SH, i.x - 1 + x, i.y - 1 + y)) * wx[x];
        s += row * wy[y];
    }
    return s;
}
[numthreads(8, 8, 1)]
void srOut(uint3 id : SV_DispatchThreadID)
{
    uint SW = U0.x, SH = U0.y, W = U0.z, H = U0.w;
    uint x = id.x * 2, y = id.y;
    if (x >= W || y >= H) return;
    uint plane = W * H, base = (y * W + x) >> 1;
    uint r = SrcU[base], g = SrcU[base + (plane >> 1)], b = SrcU[base + plane];
    float3 res0 = float3(f16tof32(r & 0xFFFF), f16tof32(g & 0xFFFF), f16tof32(b & 0xFFFF));
    float3 res1 = float3(f16tof32(r >> 16), f16tof32(g >> 16), f16tof32(b >> 16));
    float2 sc = float2(SW, SH) / float2(W, H);
    float3 a = clamp(cubicComp(SW, SH, (float2(x, y) + 0.5) * sc - 0.5) + res0, 0.0, 0.995);
    float3 c = clamp(cubicComp(SW, SH, (float2(x + 1, y) + 0.5) * sc - 0.5) + res1, 0.0, 0.995);
    float3 s0 = 0, s1 = 0;
    if (F0.y > 0.0) { s0 = starsAt(SW, SH, (float2(x, y) + 0.5) * sc - 0.5, F0.y, sc.x) * F0.x; s1 = starsAt(SW, SH, (float2(x + 1, y) + 0.5) * sc - 0.5, F0.y, sc.x) * F0.x; }
    Dst0[y * W + x] = float4(a / (1.0 - a) + s0, 1);
    if (x + 1 < W) Dst0[y * W + x + 1] = float4(c / (1.0 - c) + s1, 1);
}

// ------------------------------------------------------------------------------------------------ Bloom
float3 bil(RWStructuredBuffer<float4> b, uint W, uint H, float2 uv)
{
    float2 p = uv * float2(W, H) - 0.5;
    int2 i = (int2)floor(p); float2 f = p - i;
    int x0 = clamp(i.x, 0, (int)W - 1), x1 = clamp(i.x + 1, 0, (int)W - 1), y0 = clamp(i.y, 0, (int)H - 1), y1 = clamp(i.y + 1, 0, (int)H - 1);
    return lerp(lerp(b[y0 * W + x0].rgb, b[y0 * W + x1].rgb, f.x), lerp(b[y1 * W + x0].rgb, b[y1 * W + x1].rgb, f.x), f.y);
}

// 13-Tap-Verkleinerung (wie in Call of Duty/Unreal). U0.xy Quelle, U0.zw Ziel, U1.x = 1: erste Stufe mit weicher Schwelle
[numthreads(8, 8, 1)]
void bloomDown(uint3 id : SV_DispatchThreadID)
{
    uint SW = U0.x, SH = U0.y, DW = U0.z, DH = U0.w;
    if (id.x >= DW || id.y >= DH) return;
    float2 uv = (float2(id.xy) + 0.5) / float2(DW, DH), t = 1.0 / float2(SW, SH);
    float3 a = bil(Src0, SW, SH, uv + t * float2(-2, -2)), b = bil(Src0, SW, SH, uv + t * float2(0, -2)), c = bil(Src0, SW, SH, uv + t * float2(2, -2));
    float3 d = bil(Src0, SW, SH, uv + t * float2(-1, -1)), e = bil(Src0, SW, SH, uv + t * float2(1, -1));
    float3 f = bil(Src0, SW, SH, uv + t * float2(-2, 0)), g = bil(Src0, SW, SH, uv), h = bil(Src0, SW, SH, uv + t * float2(2, 0));
    float3 i = bil(Src0, SW, SH, uv + t * float2(-1, 1)), j = bil(Src0, SW, SH, uv + t * float2(1, 1));
    float3 k = bil(Src0, SW, SH, uv + t * float2(-2, 2)), l = bil(Src0, SW, SH, uv + t * float2(0, 2)), m = bil(Src0, SW, SH, uv + t * float2(2, 2));
    float3 s = (d + e + i + j) * 0.125 + (a + c + k + m) * 0.03125 + (b + f + h + l) * 0.0625 + g * 0.125;
    if (U1.x == 1)
    {
        float br = max(s.r, max(s.g, s.b)), knee = 0.5, th = F0.x;
        float soft = clamp(br - th + knee, 0.0, 2.0 * knee);
        soft = soft * soft / (4.0 * knee + 1e-4);
        s *= max(soft, br - th) / max(br, 1e-4);
    }
    Dst0[id.y * DW + id.x] = float4(s, 1);
}

// Vergrößern mit 3×3-Zeltfilter und aufaddieren: Dst0 (U0.zw) += Zelt(Src0 (U0.xy)) · F0.x
[numthreads(8, 8, 1)]
void bloomUp(uint3 id : SV_DispatchThreadID)
{
    uint SW = U0.x, SH = U0.y, DW = U0.z, DH = U0.w;
    if (id.x >= DW || id.y >= DH) return;
    float2 uv = (float2(id.xy) + 0.5) / float2(DW, DH), t = 1.0 / float2(SW, SH);
    float3 s = bil(Src0, SW, SH, uv) * 4.0;
    s += (bil(Src0, SW, SH, uv + t * float2(-1, 0)) + bil(Src0, SW, SH, uv + t * float2(1, 0)) + bil(Src0, SW, SH, uv + t * float2(0, -1)) + bil(Src0, SW, SH, uv + t * float2(0, 1))) * 2.0;
    s += bil(Src0, SW, SH, uv + t * float2(-1, -1)) + bil(Src0, SW, SH, uv + t * float2(1, -1)) + bil(Src0, SW, SH, uv + t * float2(-1, 1)) + bil(Src0, SW, SH, uv + t * float2(1, 1));
    uint o = id.y * DW + id.x;
    Dst0[o] = float4(Dst0[o].rgb + s / 16.0 * F0.x, 1);
}

// ------------------------------------------------------------------------------------------------ Endbild
// AgX (Troy Sobotka, Annäherung von bwrensch): wie in Blender. Im Gegensatz zu ACES kippen helle Farben nicht in andere
// Farbtöne (helles Blau wird nicht lila, Orange nicht beige), sondern laufen sauber nach Weiß aus – für Sterne entscheidend.
float3 agxContrast(float3 x)
{
    float3 x2 = x * x, x4 = x2 * x2;
    return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
}
float3 agx(float3 c)
{
    const float3x3 M = float3x3(0.842479062253094, 0.0423282422610123, 0.0423756549057051,
                                0.0784335999999992, 0.878468636469772, 0.0784336,
                                0.0792237451477643, 0.0791661274605434, 0.879142973793104);
    const float3x3 Mi = float3x3(1.19687900512017, -0.0528968517574562, -0.0529716355144438,
                                 -0.0980208811401368, 1.15190312990417, -0.0980434501171241,
                                 -0.0990297440797205, -0.0989611768448433, 1.15107367264116);
    const float lo = -12.47393, hi = 4.026069;
    c = mul(max(c, 1e-10), M);
    c = (clamp(log2(c), lo, hi) - lo) / (hi - lo);
    c = agxContrast(c);
    // „Punchy“-Look: etwas mehr Sättigung und Kontrast
    float l = dot(c, float3(0.2126, 0.7152, 0.0722));
    c = pow(max(l + 1.6 * (c - l), 0.0), 1.25);
    return pow(saturate(mul(c, Mi)), 2.2);                  // linear (wird unten wieder gamma-codiert)
}

float3 aces(float3 x)
{
    // ACES (Narkowicz) mit leichtem Weißpunkt-Ausgleich
    return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
}

// Src0 = HDR (U0.xy = W, H), Src1 = Bloom-Stufe 0 (U0.zw = Größe), SrcU = HUD (U1.xy = Größe, U1.zw = Position)
// DstU = BGRA8, Zeilenabstand F1.w (in uint). F0: Bloom, Flare, Körnung, Vignette · F1: chrom. Aberration, Streifen, Bild
[numthreads(8, 8, 1)]
void composite(uint3 id : SV_DispatchThreadID)
{
    uint W = U0.x, H = U0.y, BW = U0.z, BH = U0.w;
    if (id.x >= W || id.y >= H) return;
    float2 uv = (float2(id.xy) + 0.5) / float2(W, H);
    float2 cc = uv - 0.5;
    uint fr = asuint(F1.z);
    // chromatische Aberration: Rot/Blau radial leicht versetzt
    float ca = F1.x * dot(cc, cc);
    float3 c;
    {
        // weich (bilinear) versetzt – ganzzahlig versetzte Farbkanäle zerlegen kleine Sterne in bunte Einzelpixel
        float4 m = Src0[id.y * W + id.x];
        c = float3(bil(Src0, W, H, uv - cc * ca).r, m.g, bil(Src0, W, H, uv + cc * ca).b);
    }
    // Bloom
    float3 bloom = bil(Src1, BW, BH, uv);
    c += bloom * F0.x;
    // Beugungsspitzen (neue Szenen): vier Strahlen wie bei einem Teleskop mit Fangspiegel-Streben – nur von grellen Quellen
    if (F1.y > 0.0 && ((fr >> 30) & 1))
    {
        float3 sp = 0;
        float2 dirs[4] = { float2(0.7071, 0.7071), float2(-0.7071, 0.7071), float2(0.7071, -0.7071), float2(-0.7071, -0.7071) };
        float2 asp = float2((float)H / W, 1.0);
        [unroll] for (int d = 0; d < 4; ++d)
            [unroll] for (int k = 1; k <= 10; ++k)
            {
                float3 b = bil(Src1, BW, BH, uv + dirs[d] * asp * (k * k * 0.0016));
                sp += max(b - 7.0, 0.0) * exp(-k * 0.32);       // nur grelle, kompakte Quellen (Neutronenstern, Polkappen)
            }
        c += sp * F1.y * 0.06;
    }
    // anamorphe Lichtstreifen: Bloom horizontal weit verschmiert, bläulich (nur Schwarzes Loch)
    else if (F1.y > 0.0 && !(fr >> 31))
    {
        float3 st = 0;
        [unroll] for (int k = 1; k <= 8; ++k)
        {
            float dx = k * k * 0.004;
            // nur grelle Spitzlichter ziehen Streifen (eigene, hohe Schwelle) – sonst legt sich die ganze Scheibe über den Schatten
            float3 a = bil(Src1, BW, BH, uv + float2(dx, 0)), b = bil(Src1, BW, BH, uv - float2(dx, 0));
            st += (max(a - 3.0, 0.0) + max(b - 3.0, 0.0)) * exp(-k * 0.45);
        }
        c += st * float3(0.35, 0.55, 1.0) * F1.y * 0.05;
    }
    // Linsen-Geister: gespiegelte, verkleinerte Kopien der hellen Stellen, farbig
    if (F0.y > 0.0)
    {
        float2 g = 1.0 - uv;
        float3 gh = 0;
        // nur weit außen (die Mitte bleibt frei, sonst hellt der Schatten auf), mit ringförmiger Blende
        float2 d1 = (g - 0.5) * 1.6, d2 = (g - 0.5) * -0.8;
        gh += bil(Src1, BW, BH, 0.5 + d1) * float3(1.0, 0.55, 0.3) * smoothstep(0.15, 0.35, length(d1));
        gh += bil(Src1, BW, BH, 0.5 + d2) * float3(0.35, 0.6, 1.0) * smoothstep(0.15, 0.35, length(d2));
        c += gh * F0.y * 0.02;
    }
    // Vignette
    c *= 1.0 - F0.w * smoothstep(0.35, 0.95, length(cc * float2(W / (float)H, 1.0)) * 1.1);
    // Farbsättigung vor der Tonwertabbildung anheben: ACES bleicht warme Mitteltöne sonst zu Beige aus
    { float l0 = dot(c, float3(0.2126, 0.7152, 0.0722)); c = max(l0 + (c - l0) * ((fr >> 31) ? 1.08 : 1.3), 0.0); }
    c = (fr >> 31) ? agx(c) : aces(c);
    c = pow(c, 1.0 / 2.2);
    // Filmkörnung (feines, zeitlich wechselndes Rauschen)
    // … aber nicht im tiefen Schwarz des Alls: dort bleibt das Bild wirklich schwarz
    float n = rnd(id.x * 1973u + id.y * 9277u + (fr & 0x3FFFFFFFu) * 26699u) - 0.5;
    float lum = dot(c, float3(0.2126, 0.7152, 0.0722));
    c = saturate(c + n * F0.z * (0.35 + 0.65 * (1.0 - c)) * smoothstep(0.01, 0.06, lum));
    // HUD darüberlegen (vormultipliziertes BGRA)
    uint hx = id.x - U1.z, hy = id.y - U1.w;
    if (U1.x > 0 && id.x >= U1.z && id.y >= U1.w && hx < U1.x && hy < U1.y)
    {
        uint p = SrcU[hy * U1.x + hx];
        float a = (p >> 24) / 255.0;
        float3 hc = float3((p >> 16) & 255, (p >> 8) & 255, p & 255) / 255.0;
        c = c * (1.0 - a) + hc;
    }
    // Dithering (dreieckverteilt, ±1 Stufe): verhindert Streifen in dunklen Verläufen von Gas und Himmel
    uint dh = hash(id.x * 7919u + id.y * 104729u + (fr & 0x3FFFFFFFu) * 31u);
    float dit = (rnd(dh) + rnd(dh ^ 0x5bd1e995u) - 1.0) / 255.0;
    uint3 b8 = (uint3)(saturate(c + dit) * 255.0 + 0.5);
    DstU[id.y * asuint(F1.w) + id.x] = b8.b | (b8.g << 8) | (b8.r << 16) | 0xFF000000u;
}
