// ============================================================================================================
// Singularität – Gasströmung der Akkretionsscheibe (2D-Hydrodynamik in der Scheibenebene, Direct3D 12 Compute)
//
//  • Kompressible Euler-Gleichungen in Zylinderkoordinaten (r, φ) auf einem Gitter mit logarithmischen Radien
//    (192 × 384 Zellen, nahezu quadratisch): Dichte Σ, Radialimpuls Σ·v_r, Drehimpuls ℓ = Σ·r·v_φ, innere Energie Σ·e.
//  • Finite Volumen, MUSCL-Rekonstruktion (minmod) und Rusanov-Flüsse, Heun-Zeitschritt (2 Stufen).
//  • Schwerkraft: Loch als Paczyński-Wiita-Potential (wächst mit seiner Masse m), Begleitstern samt indirektem Term
//    (das Loch wird selbst zum Stern hin beschleunigt), dazu eine zufällige Turbulenz-Anregung (wie in Scheiben-
//    simulationen üblich, ersetzt die magnetische Turbulenz) und β-Kühlung zur Gleichgewichtstemperatur.
//  • Quellen: Gas vom Stern (L1-Strom, Trümmer) und – ohne Stern – ein schwacher Zufluss am Außenrand.
//  • Innen ist die Scheibe offen: Gas, das die innerste stabile Bahn unterschreitet, stürzt ins Loch.
// Gezeichnet wird das Ergebnis in Singularity.hlsl: Σ als Dichte, die Temperatur bestimmt Helligkeit und Dicke.
// ============================================================================================================

// Gittergröße, Innenrand und Schwerefeld kommen zur Laufzeit (P[31]): x = NR, y = NP, z = rg (Radius des Potentials,
// so gewählt, dass die innerste stabile Bahn 3·rg zum Spin passt: Kerr reicht weiter nach innen), w = Innenrand
#define NR ((int)P[31].x)
#define NP ((int)P[31].y)
#define RG (P[31].z)
#define RMIN (P[31].w)
#define RMAX 64.0
#define PI 3.14159265
#define GAMMA 1.6666667
#define DX (log(RMAX / RMIN) / NR)
#define DP (2.0 * PI / NP)

// P[0]: dt, Zeit, Masse m des Lochs, β (Kühlzeit in Umläufen/2π)
// P[1]: Stern x, z, Masse q, Weichheit (≈ Sternradius)      P[2]: indirekte Beschleunigung x, z, Turbulenz, Zufluss außen
// P[3]: h (Dicke/Radius im Gleichgewicht), Dichte-Untergrenze, Radius des Zuflusses, Anzahl Quellen
// P[4 + 2k]: Quelle k: Ort x, z, Tempo x, z · P[5 + 2k]: Rate, Breite, Temperaturfaktor, –
cbuffer HP : register(b0) { float4 P[32]; };
cbuffer Pass : register(b1) { uint4 U0; uint4 U1; float4 F0; float4 F1; };    // U0.x = Stufe (0 oder 1)

RWStructuredBuffer<float4> Out : register(u0);
RWStructuredBuffer<float4> Src : register(u3);    // Zustand, aus dem die Änderung berechnet wird
RWStructuredBuffer<float4> Old : register(u4);    // Zustand am Anfang des Schritts (Stufe 2)
RWStructuredBuffer<uint> Flux : register(u1);     // Massenstrom durch die innerste stabile Bahn (Festkomma, für die Jets)

uint hash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
float rnd(uint x) { return (float)(hash(x) & 0xFFFFFF) / 16777216.0; }

float rC(int i) { return RMIN * exp((i + 0.5) * DX); }

// Konservativ ↔ primitiv (Σ, v_r, v_φ, e)
float4 Prim(float4 U, float r) { float S = max(U.x, 1e-9); return float4(S, U.y / S, U.z / (S * r), max(U.w / S, 0.0)); }
float4 Cons(float4 W, float r) { return float4(W.x, W.x * W.y, W.x * r * W.z, W.x * W.w); }

float4 LoadW(int i, int j)
{
    j = (j % NP + NP) % NP;
    if (i < 0) { float4 W = Prim(Src[j], rC(0)); W.y = min(W.y, 0.0); return W; }                       // innen: nur Einströmen ins Loch
    if (i >= NR) { float4 W = Prim(Src[(NR - 1) * NP + j], rC(NR - 1)); W.y = max(W.y, 0.0); return W; } // außen: nur Ausströmen
    return Prim(Src[i * NP + j], rC(i));
}

float4 minmod(float4 a, float4 b) { return (sign(a) == sign(b)) * sign(a) * min(abs(a), abs(b)); }
float cs(float4 W) { return sqrt(GAMMA * (GAMMA - 1.0) * W.w); }

float4 FluxR(float4 W, float rf)
{
    float Pr = (GAMMA - 1.0) * W.x * W.w;
    return float4(W.x * W.y, W.x * W.y * W.y + Pr, W.x * rf * W.z * W.y, W.x * W.w * W.y);
}
float4 FluxP(float4 W, float r)
{
    float Pr = (GAMMA - 1.0) * W.x * W.w;
    return float4(W.x * W.z, W.x * W.y * W.z, r * (W.x * W.z * W.z + Pr), W.x * W.w * W.z);
}
float4 Rusanov(float4 WL, float4 WR, float r, bool radial)
{
    float4 FL = radial ? FluxR(WL, r) : FluxP(WL, r), FR = radial ? FluxR(WR, r) : FluxP(WR, r);
    float a = max(abs(radial ? WL.y : WL.z) + cs(WL), abs(radial ? WR.y : WR.z) + cs(WR));
    return 0.5 * (FL + FR) - 0.5 * a * (Cons(WR, r) - Cons(WL, r));
}

// Turbulenz-Anregung: Potentialstörungen mit zufälliger Lage, Wellenzahl und Lebensdauer, mit der Scheibe umlaufend
float turbPhi(float r, float ph, float t)
{
    float s = 0.0;
    [unroll] for (uint k = 0; k < 14; ++k)
    {
        float life = 50.0 + 60.0 * frac(k * 0.618034);
        float tk = t / life + k * 0.37;
        uint w = (uint)floor(tk);
        float f = frac(tk);
        uint hh = hash(w * 7919u + k * 104729u + 17u);
        float rk = 3.0 * exp(rnd(hh) * log(RMAX / 3.0) * 0.8);
        float mk = 2.0 + floor(rnd(hh ^ 1u) * 12.0);
        float pk = rnd(hh ^ 2u) * 2.0 * PI;
        float sig = 0.18 * rk;
        float omk = sqrt(0.5 / (rk * rk * rk));
        float dr = (r - rk) / sig;
        s += (0.5 / rk) * sin(PI * f) * cos(mk * (ph - omk * t) - pk) * exp(-dr * dr);
    }
    return s;
}

[numthreads(64, 4, 1)]
void hydroStep(uint3 id : SV_DispatchThreadID)
{
    int j = id.x, i = id.y;
    if (j >= NP || i >= NR) return;
    uint idx = i * NP + j;
    float r = rC(i), rm = RMIN * exp(i * DX), rp = RMIN * exp((i + 1) * DX);
    float A = 0.5 * (rp * rp - rm * rm) * DP;
    float m = P[0].z;

    float4 W0 = LoadW(i, j);
    float4 Wa1 = LoadW(i - 1, j), Wa2 = LoadW(i - 2, j), Wb1 = LoadW(i + 1, j), Wb2 = LoadW(i + 2, j);
    float4 Wc1 = LoadW(i, j - 1), Wc2 = LoadW(i, j - 2), Wd1 = LoadW(i, j + 1), Wd2 = LoadW(i, j + 2);
    float4 s0 = minmod(W0 - Wa1, Wb1 - W0), sa = minmod(Wa1 - Wa2, W0 - Wa1), sb = minmod(Wb1 - W0, Wb2 - Wb1);
    float4 t0 = minmod(W0 - Wc1, Wd1 - W0), tc = minmod(Wc1 - Wc2, W0 - Wc1), td = minmod(Wd1 - W0, Wd2 - Wd1);
    float4 Frp = Rusanov(W0 + 0.5 * s0, Wb1 - 0.5 * sb, rp, true);
    float4 Frm = Rusanov(Wa1 + 0.5 * sa, W0 - 0.5 * s0, rm, true);
    float4 Fpp = Rusanov(W0 + 0.5 * t0, Wd1 - 0.5 * td, r, false);
    float4 Fpm = Rusanov(Wc1 + 0.5 * tc, W0 - 0.5 * t0, r, false);
    float4 dU = -(Frp * rp * DP - Frm * rm * DP + (Fpp - Fpm) * (rp - rm)) / A;

    // --- Quellen
    float S = W0.x, vr = W0.y, vp = W0.z, e = W0.w, Pr = (GAMMA - 1.0) * S * e;
    float ph = (j + 0.5) * DP - PI;
    float2 rh = float2(cos(ph), sin(ph)), phh = float2(-rh.y, rh.x), pos = r * rh;
    float rgm = RG * m;
    float dr0 = max(r - rgm, 0.15 * rgm);
    float ar = -0.5 * m / (dr0 * dr0), aph = 0.0;
    float2 acc = 0;
    if (P[1].z > 0.0)
    {
        float2 d = pos - P[1].xy;
        float d2 = dot(d, d) + P[1].w * P[1].w;
        acc += -0.5 * P[1].z * d / (d2 * sqrt(d2)) + P[2].xy;
    }
    if (P[2].z > 0.0)
    {
        float t = P[0].y;
        ar += -P[2].z * (turbPhi(r * 1.01, ph, t) - turbPhi(r * 0.99, ph, t)) / (0.02 * r);
        aph += -P[2].z * (turbPhi(r, ph + 0.01, t) - turbPhi(r, ph - 0.01, t)) / (0.02 * r);
    }
    ar += dot(acc, rh); aph += dot(acc, phh);
    dU.y += S * ar + (S * vp * vp + Pr) / r;
    dU.z += S * r * aph;
    // Kompressionsarbeit (heizt in Stoßfronten) und β-Kühlung zur Gleichgewichtstemperatur
    float divv = (rp * 0.5 * (W0.y + Wb1.y) - rm * 0.5 * (W0.y + Wa1.y)) / ((rp - rm) * r) + (Wd1.z - Wc1.z) / (2.0 * DP * r);
    dU.w += -Pr * divv;
    float vK = sqrt(0.5 * m * r) / max(r - rgm, 0.05), Om = vK / r;
    float h = P[3].x, e0 = (h * vK) * (h * vK) / (GAMMA * (GAMMA - 1.0));
    dU.w += -(S * e - S * e0) * Om / P[0].w;
    // Zufluss am Außenrand (hält die Scheibe ohne Stern am Leben)
    if (P[2].w > 0.0)
    {
        float rf = P[3].z, x = (r - rf) / (0.08 * rf);
        float dS = P[2].w * exp(-x * x);
        dU.x += dS; dU.z += dS * r * vK; dU.w += dS * e0;
    }
    // Gas vom Stern (L1-Strom, Trümmer)
    uint nI = (uint)P[3].w;
    for (uint k = 0; k < min(nI, 13u); ++k)
    {
        float4 I0 = P[4 + 2 * k], I1 = P[5 + 2 * k];
        float2 d = pos - I0.xy;
        float w = I1.x * exp(-dot(d, d) / (I1.y * I1.y));
        if (w < 1e-9) continue;
        dU.x += w; dU.y += w * dot(I0.zw, rh); dU.z += w * r * dot(I0.zw, phh); dU.w += w * e0 * I1.z;
    }

    // --- Zeitschritt (Heun)
    float dt = P[0].x;
    float4 Uc = Src[idx];
    float4 Un = U0.x == 0 ? Uc + dt * dU : 0.5 * (Old[idx] + Uc + dt * dU);
    float4 Wn = Prim(Un, r);
    float floorS = P[3].y;
    if (r < max(RMIN * 1.06, 1.3 * rgm) || !(Wn.x == Wn.x))           // Innenrand = kurz vor dem Horizont: im Loch verschwunden
        Wn = float4(floorS, -0.2, vK, e0);
    Wn.x = max(Wn.x, floorS);
    // überfüllte Zellen verlieren Gas (Wind, Strahlungsdruck jenseits der Eddington-Grenze) – Σ bleibt beschränkt
    const float SCAP = 30.0;
    if (Wn.x > SCAP) Wn.x = SCAP + (Wn.x - SCAP) * exp(-dt * 0.05);
    Wn.w = clamp(Wn.w, 0.05 * e0, 60.0 * e0);
    float v2 = Wn.y * Wn.y + Wn.z * Wn.z;
    if (v2 > 0.81) { float k = 0.9 / sqrt(v2); Wn.y *= k; Wn.z *= k; }
    Out[idx] = Cons(Wn, r);
}

// Massenstrom ins Loch: Σ·|v_r|·r·dφ über einen Ring (U0.y = Zellindex) – daraus speisen sich die Jets
[numthreads(64, 1, 1)]
void hydroInflow(uint3 id : SV_DispatchThreadID)
{
    int j = id.x;
    if (j >= NP) return;
    int i = clamp((int)U0.y, 0, NR - 1);
    float r = rC(i);
    float4 W = Prim(Src[i * NP + j], r);
    float f = max(-W.x * W.y, 0.0) * r * DP;
    InterlockedAdd(Flux[0], (uint)(f * 1e6 + 0.5));
}
