// ============================================================================================================
// Singularität – Raytracer für ein Schwarzes Loch (Direct3D 12, Compute-Shader)
//
//  • Jeder Lichtstrahl folgt einer Null-Geodäte: Schwarzschild (x'' = −3/2·h²·x/r⁵, RK4) oder Kerr
//    (Hamilton-Gleichungen in Kerr-Schild-Koordinaten, RK4). Einheiten: r_s = 1, M = 0,5.
//  • Akkretionsscheibe als echtes Volumen: Dichte = Gauß-Profil in der Höhe × Turbulenz (3D-Rauschen), Emission
//    nach Novikov-Thorne, Doppler + gravitative Rotverschiebung (I ∝ g⁴), Emission/Absorption entlang des Strahls.
//    Das Rauschen ist periodisch im Umlaufwinkel (über cos/sin) → keine Naht bei φ = ±180°.
//  • Relativistische Jets, Meteoriten, Einschlag-Flecken, Partikeldichte; alles wird mit der Raumzeit gelinst.
//  • RT=1: Asteroidengürtel als BVH, jedes Strahlstück per RayQuery auf den Raytracing-Kernen geprüft,
//    Treffer mit der Scheibe als Flächenlicht beleuchtet (Schatten ebenfalls per RayQuery).
// ============================================================================================================

// FULL = 0: schlanke Variante (normales Loch ohne Gitter und Teilchen-Jets, z. B. im Benchmark) – ohne den Code für
// Teilchenvolumen, Jets und Gitter braucht der Shader weniger Register und läuft deutlich schneller
#ifndef FULL
#define FULL 1
#endif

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
    float2 Jitter; float SkyBoost, DiskOutR;              // SkyBoost: 1 = tiefschwarzes All, > 1 = prächtiger Himmel · DiskOutR: Außenrand der Scheibe (wächst mit eingefangenem Gas)
    float DiskThick; float HydroM, HydroOn, HydroPad;     // Dicke der Scheibe · Gasströmung: Masse des Lochs im Gitter, an/aus
    float4 HydroG;                                        // Gasströmung: Zellen radial, Zellen im Winkel, rg, Innenrand
    float4 GridP;                                         // Gravitationsgitter: Höhe der Fläche (0 = aus), Tiefe der Trichter, Linienabstand, Ausdehnung
    float4 StarBoxMin;                                    // Stern aus Teilchen: untere Ecke des Volumens, w = an
    float4 StarBoxSize;                                   // Ausdehnung, w = Teilchenabstand im Stern (Dichte 1 = Sterninneres)
    uint4  StarDims;                                      // Zellen des Volumens
    float4 JetV;                                          // Teilchen-Jets: Länge, Breite W(y) = y0 + y1·|y|, Helligkeit (0 = aus)
};

#if RT
RaytracingAccelerationStructure Scene : register(t0);
StructuredBuffer<float3> Verts : register(t1);
StructuredBuffer<uint3>  Tris  : register(t2);
#endif
RWStructuredBuffer<uint> DiskTex : register(u2);        // Partikeldichte (TexR × TexP)
StructuredBuffer<float4> Met     : register(t3);        // je Meteorit 6 × float4
StructuredBuffer<float4> Hot     : register(t4);        // Einschlag-Flecken (r, φ0, t0, Stärke)
RWStructuredBuffer<float4> Accum : register(u0);        // HDR, interne Auflösung
RWStructuredBuffer<uint>   Stats : register(u1);        // je Durchgang: Schritte, RayQueries
RWStructuredBuffer<float4> SkyDir : register(u3);
RWStructuredBuffer<float4> Hydro : register(u5);        // Gasströmung (Hydro.hlsl): je Zelle Σ, Σ·v_r, ℓ, Σ·e
RWStructuredBuffer<float4> HotTex : register(u4);       // Einschlag-Flecken in Scheibenkoordinaten (r, φ), je Bild vorab gerechnet       // Fluchtrichtung zum Himmel + Durchlässigkeit (für Sterne in voller Auflösung)

#define PI 3.14159265
#define DISK_OUT DiskOutR
#define TEX_OUT 18.0                                        // Partikel- und Flecken-Texturen reichen fest bis r = 18 (Effects.hlsl)
#define F_DOPPLER 1
#define F_DISK 2
#define F_STARS 4
#define F_KERR 16
#define F_BELT 64
#define F_STARS_POST 128                                 // Sterne erst nach dem Hochskalieren einsetzen
#define F_GIANT 256
#define F_PULSAR 512
#define F_SHIP 1024
#define SHIP (OBJ + 32 + 384 * 3)                      // Raumschiff-Daten hinter den Szene-Objekten
#define MM 0.5

// ------------------------------------------------------------------------------------------------ Hilfen
uint hash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
float rnd(uint x) { return (float)(hash(x) & 0xFFFFFF) / 16777216.0; }

// Wertrauschen: Zufallswerte auf einem 128³-Gitter liegen in einer 3D-Textur (wiederholt sich alle 128 Zellen).
// Die Textureinheiten interpolieren trilinear; vorher wird die Position innerhalb der Zelle mit der Glättungskurve
// 3f² − 2f³ verschoben – das ergibt dieselbe weiche Kurve wie acht Hash-Werte von Hand, aber mit einem Zugriff.
Texture3D<float> NoiseTex : register(t0, space1);
SamplerState LinWrap : register(s0);
float vnoise3(float3 p)
{
    float3 i = floor(p), f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    return NoiseTex.SampleLevel(LinWrap, (i + f + 0.5) / 128.0, 0);
}
// Turbulentes Gasvolumen aus einer Strömungssimulation (Blender/Mantaflow, nahtlos kachelbar): Wirbel, Schlieren, Lücken
Texture3D<float> GasTex : register(t1, space1);
float gas(float3 p) { return GasTex.SampleLevel(LinWrap, p, 0); }
float gas2(float3 p) { return 0.65 * gas(p) + 0.35 * gas(p * 2.9 + 0.37); }      // zwei Größen übereinander
// Volumen aus den Teilchen-Systemen (Particles.hlsl): Stern (Dichte, Temperatur) und Jets (Dichte), Belegung je 8³-Block
Texture3D<float4> StarTex : register(t2, space1);
// Nebel-Engine (Sternenleben): Feld (Gas, Staub, Stoßfront, Synchrotron) und Licht (ionisiert, Staub-Durchlässigkeit, U)
Texture3D<float4> NebField : register(t4, space1);
Texture3D<float4> NebLight : register(t5, space1);
RWTexture3D<float4> NebFieldW : register(u2, space1);
RWTexture3D<float4> NebLightW : register(u3, space1);
Texture3D<float4> NebFlow : register(t6, space1);          // Strömung (Curl-Noise + Ausströmen), 64³
RWTexture3D<float4> NebFlowW : register(u4, space1);
#define NEB_N 256
#define FLOW_N 64
Texture3D<float>  JetTex  : register(t3, space1);
SamplerState LinClamp : register(s1);
StructuredBuffer<uint> StarBricks : register(t6);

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

// Licht des Riesensterns an einem Punkt (Farbe × Helligkeit × (R/d)²) – damit beleuchtet er Gas, Staub und Scheibe
#define OBJ 96
float3 giantLight(float3 p)
{
    float4 G0 = Met[OBJ], G2 = Met[OBJ + 2];
    float d2 = max(dot(p - G0.xyz, p - G0.xyz), G0.w * G0.w);
    return blackbody(G2.x) * G2.y * G0.w * G0.w / d2;
}

// ------------------------------------------------------------------------------------------------ Himmel
// Tiefschwarzes All: eine schmale, kontrastreiche Milchstraße mit leuchtendem Kern, fast lichtdichte Staubbahnen und
// große Dunkelwolken, die Sterne verschlucken, schwache Emissionsnebel und eine ferne Spiralgalaxie.
// Die Sterne selbst werden erst in Zielauflösung gesetzt (Effects.hlsl); ext gibt an, wie viel Staub davor liegt.
#define BAND_N float3(-0.01381, -0.77434, -0.63261)          // Normale der Milchstraßen-Ebene
#define CORE_D float3(-0.97392, -0.13287, 0.18390)         // Richtung zum galaktischen Zentrum
#define GAL_D  float3(-0.42071, -0.33650, 0.84248)        // ferne Spiralgalaxie

float3 galaxy(float3 d)
{
    float cz = dot(d, GAL_D);
    if (cz < 0.97) return 0;
    float3 t1 = normalize(cross(GAL_D, float3(0, 1, 0))), t2 = cross(GAL_D, t1);
    float2 p = float2(dot(d, t1), dot(d, t2)) / cz;
    const float s = 0.47, c = 0.88;                     // Lage der großen Achse
    float2 q = float2(p.x * c - p.y * s, (p.x * s + p.y * c) / 0.38) / 0.1;   // schräg gesehen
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
    // Staub: dünne Bahnen in der Ebene + große, weiche Dunkelwolken auch außerhalb
    float lane = smoothstep(0.44, 0.60, fbm3(d * 8.0 + 3.1, 5)) * saturate(band * 1.6);
    float cloud = smoothstep(0.50, 0.66, fbm3(d * 2.6 + 11.0, 4)) * (0.35 + 0.65 * wide);
    float dark = max(lane, cloud * 0.9);
    ext = max(1.0 - 0.97 * dark, 0.02);
    float3 mwCol = lerp(float3(0.50, 0.60, 1.0), float3(1.0, 0.86, 0.66), saturate(bulge * 2.0 + pow(saturate(cd), 4.0) * 0.3));
    float glow = band * (0.004 + 0.22 * n * n * n * (0.4 + 1.2 * fine)) + bulge * (0.015 + 0.30 * n * n * fine);
    float3 col = glow * mwCol * (1.0 - 0.985 * dark) * SkyBoost;
    // Emissionsnebel: selten, tiefrot (H-alpha) und kaltes Türkis, vom Staub teils verdeckt
    float neb = pow(saturate(fbm3(d * 2.2 + 7.3, 4) - 0.56) * 3.2, 3.0);
    col += neb * lerp(float3(0.34, 0.03, 0.07), float3(0.03, 0.16, 0.22), fbm3(d * 1.3, 2)) * 0.07 * (1.0 - 0.8 * dark) * SkyBoost * SkyBoost;
    col += galaxy(d) * (1.0 - 0.9 * cloud) * (0.5 + 0.5 * SkyBoost);
    return col;
}

// Strahl entkommt ins All: Himmel liefern und Richtung + Durchlässigkeit (Gas × Staub) für die Sterne merken
#if FULL
float3 lifeNearStars(float3 d);                                    // weiter unten (Sternenleben)
#endif
float3 escapeSky(float3 d, float trans, out float4 esc)
{
    float ext;
    float3 c = sky(d, ext);
#if FULL
    if (Flags & 2048) c += lifeNearStars(d);                             // Sternenleben: Nachbarsterne mit echter Tiefe
#endif
    esc = float4(d, trans * sqrt(ext));
    return trans * c;
}

// ------------------------------------------------------------------------------------------------ Scheibe
float diskT0(float r, float rin) { float x = rin / r; return pow(x, 0.75) * pow(max(1.0 - sqrt(x), 0.0), 0.25) / 0.4880; }
// Novikov-Thorne, auf die innerste stabile Bahn normiert. Kerr: innen heißer (die Bahn reicht weiter hinein), außen aber
// nicht kühler als beim nicht drehenden Loch – sonst wäre fast die ganze Scheibe ein dunkles Braun
float diskT(float r) { return Rin < 2.99 ? max(diskT0(r, Rin), diskT0(r, 3.0)) : diskT0(r, Rin); }

float gSchwarzschild(float3 p, float3 photonDir)
{
    if (!(Flags & F_DOPPLER)) return 1.0;
    float r = max(length(p.xz), 1.05);
    float beta = min(sqrt(0.5 / (r - 1.0)), 0.85);                // im Sturzbereich nahe am Horizont begrenzt (sonst Glitzerpunkte)
    float gam = rsqrt(max(1.0 - beta * beta, 1e-4));
    float3 vhat = normalize(float3(-p.z, 0.0, p.x));
    return sqrt(1.0 - 1.0 / r) / (gam * (1.0 - beta * dot(vhat, photonDir)));
}

// Kerr: prograde Kreisbahn, Boyer-Lindquist-Metrik in der Äquatorebene; pw = Impuls des rückwärts verfolgten Strahls
float gKerr(float3 xw, float3 pw, float r)
{
    if (!(Flags & F_DOPPLER)) return 1.0;
    float lam = -(xw.x * pw.z - xw.z * pw.x);
    float a = Spin, sM = sqrt(MM);
    float Om = sM / (pow(r, 1.5) + a * sM);
    float gtt = -(1.0 - 2.0 * MM / r), gtp = -2.0 * MM * a / r, gpp = r * r + a * a + 2.0 * MM * a * a / r;
    float nrm = -(gtt + 2.0 * Om * gtp + Om * Om * gpp);
    if (nrm <= 0.0) return 1.0;
    return sqrt(nrm) / (1.0 - Om * lam);
}

// ---------------------------------------------------------------- Gasströmung (Gitter aus Hydro.hlsl)
#define H_NR ((uint)HydroG.x)
#define H_NP ((uint)HydroG.y)
#define H_RMIN HydroG.w
#define H_RMAX 64.0
// Gitterzustand am Ort (ro, φ) – ro in Einheiten des Lochs zu Beginn (das Gitter wächst nicht mit). Rückgabe:
// x = Dichte Σ, y = Dicke/Radius (Schallgeschwindigkeit / Kreisbahngeschwindigkeit), z = Radialgeschwindigkeit
static float gHydOmR = 1.0;
float3 hydroAt(float ro, float phi)
{
    float fx = clamp(log(ro / H_RMIN) / (log(H_RMAX / H_RMIN) / H_NR) - 0.5, 0.0, H_NR - 1.001);
    float fp = (phi + PI) / (2.0 * PI) * H_NP - 0.5;
    uint i0 = (uint)fx; float tx = fx - i0; uint i1 = min(i0 + 1, H_NR - 1);
    int jf = (int)floor(fp); float tp = fp - jf;
    int np = (int)H_NP;
    uint j0 = (uint)((jf % np + np) % np), j1 = (j0 + 1) % H_NP;
    float4 a = Hydro[i0 * H_NP + j0], b = Hydro[i0 * H_NP + j1], c = Hydro[i1 * H_NP + j0], d = Hydro[i1 * H_NP + j1];
    float4 U = lerp(lerp(a, b, tp), lerp(c, d, tp), tx);
    float S = max(U.x, 1e-9);
    float m = HydroM;
    float vK = sqrt(0.5 * m * ro) / max(ro - HydroG.z * m, 0.05);
    float cs = sqrt(1.6666667 * 0.6666667 * max(U.w / S, 0.0));
    gHydOmR = clamp(U.z / (S * ro) / max(vK, 1e-4), 0.3, 1.6);       // v_φ / v_Kepler der simulierten Strömung
    return float3(S, cs / vK, U.y / S);
}

// Ein Band von Wirbelmustern mit fester Lebensdauer: zwei Schichten entstehen abwechselnd neu (Überblenden mit sin²).
// Die Muster werden mit der simulierten Strömung mitgeführt: Winkelgeschwindigkeit und Einströmen kommen aus dem Gitter –
// so zieht der Strudel im Zentrum die Strukturen wirklich mit sich hinein, statt nur die Helligkeit zu ändern.
void eddyBand(float LIFE, float phi, float r, float mw, float omF, float vrF, float yh, float ay, float rw,
              inout float eddy, inout float fineA, inout float laneA, inout float plumeA, inout float patch, inout float wsum, float wb)
{
    float ph0 = Time / LIFE + 2.5 * vnoise3(float3(rw * 0.22 + 40.0, cos(phi) * 1.3, sin(phi) * 1.3)) + LIFE * 0.013;
    [unroll] for (int k = 0; k < 2; ++k)
    {
        float phk = ph0 + 0.5 * k, cyc = floor(phk), f = phk - cyc;
        float w = sin(PI * f); w *= w; w *= wb;
        float te = f * LIFE;                                          // Alter dieses Musters
        float thk = phi - omF * 2.0 * te;                             // mit der Strömung umlaufend …
        float rk = max(r - vrF * 2.0 * te, 0.5);                      // … und mit ihr nach innen gezogen
        float ruk = 12.0 * log(1.0 + rk * mw / 12.0);
        uint hc = hash((uint)(int)cyc * 2u + k + 977u + (uint)LIFE * 131u);
        float3 off = float3(rnd(hc), rnd(hc ^ 0x5bd1e995u), rnd(hc ^ 0x1b873593u)) * 60.0;
        float3 qk = float3(ruk * 2.0 + yh * 0.55, cos(thk) * 4.2, sin(thk) * 4.2) + off;
        float3 wv = float3(vnoise3(qk * 0.6 + 3.1), vnoise3(qk * 0.6 + 8.3), vnoise3(qk * 0.6 + 1.7)) - 0.5;
        float3 qw = qk + wv * 2.6;
        eddy += w * (fbm3(qw, Quality >= 2 ? 4 : 3) - 0.5);
        fineA += w * (fbm3(qw * 3.1 + 11.0, Quality >= 2 ? 3 : 2) - 0.5);
        float tl = thk + wv.y * 1.8;
        laneA += w * smoothstep(0.3, 0.8, fbm3(float3(ruk * 5.0 + 4.0 * wv.x + yh * 0.3, cos(tl) * 1.7, sin(tl) * 1.7) + off * 0.5, 3));
        plumeA += w * vnoise3(float3(ruk * 1.5 + (ay - Time * 0.35) * 0.3, cos(thk) * 3.2, sin(thk) * 3.2) + off * 0.3 + 3.0);
        patch += w * (vnoise3(qk * 0.3 + 7.0) - 0.5);
        wsum += w * w;
    }
}

// Dichte (normiert: senkrechter Durchgang ≈ 1) und Emission eines Punktes der Scheibe. dir = Richtung des verfolgten
// Strahls (zum Beobachter läuft das Licht entgegengesetzt); gt: Doppler der turbulenten Eigenbewegung (Faktor auf g)
void diskPoint(float3 p, float g, float3 dir, out float rho, out float3 S)
{
    rho = 0; S = 0;
    float r = sqrt(max(p.x * p.x + p.z * p.z - Spin * Spin, 0.0));
    float rCut = HydroOn > 0.5 ? Rplus * 1.03 : Rin * 0.9;          // Strömung: Gas stürzt sichtbar bis zum Horizont
    if (r < rCut || r > DISK_OUT + 2.0) return;
    float phi = atan2(p.z, p.x);
    // Gasströmung: Dichte und Temperatur aus dem Gitter; die Dicke folgt der Temperatur (H = c_s/Ω) → heißes Gas bläht
    // sich auf, kühles bleibt flach – so wird die 2D-Rechnung zu einem plastischen Volumen
    bool hyd = HydroOn > 0.5;
    float3 hs = hyd ? hydroAt(r * HydroM, phi) : float3(1, 0.05, 0);
    float aspect = clamp(hs.y, 0.02, 0.14);
    float omega = sqrt(MM) / (pow(r, 1.5) + Spin * sqrt(MM));
    float th = phi - omega * Time * 2.0;
    // großräumige Schwankung der Scheibendicke (Wülste und Mulden laufen mit dem Gas um) – vorab, weil sie die Höhe bestimmt
    // Muster und Dicke in festen Weltkoordinaten (Einheiten des Lochs zu Beginn): wächst das Loch, wächst nur der Kern
    float mw = max(HydroM, 0.2), rw = r * mw;
    float ru = 12.0 * log(1.0 + rw / 12.0);                              // Radius für die Muster: außen gestaucht
    float nlow = vnoise3(float3(rw * 0.55, cos(th) * 1.6, sin(th) * 1.6));
    // dünn und sauber wie zuvor; nur wo die Strömung das Gas aufheizt (Stoßfronten, Einschläge), wölbt es sich auf
    float Hh = (hyd ? (0.018 * rw * clamp(sqrt(aspect / 0.05), 0.8, 2.2) + 0.04) : (0.024 * rw + 0.05)) * DiskThick / mw;
    Hh *= 0.78 + 0.47 * nlow;
    float yh = p.y / Hh;
    if (abs(yh) > 3.5) return;
    float rEdge = min(DISK_OUT, H_RMAX / HydroM);
    float radial = hyd ? smoothstep(Rplus * 1.08, Rplus * 1.5, r) * (1.0 - smoothstep(0.75 * rEdge, rEdge, r))
                       : smoothstep(Rin * 0.92, Rin + 0.35, r) * (1.0 - smoothstep(DISK_OUT - 5.0, DISK_OUT + 2.0, r));
    // Wirbel mit begrenzter Lebensdauer: Turbulenz entsteht in echten Scheiben laufend neu (magnetische Instabilität), ein
    // einmal gezeichnetes Muster würde von der differentiellen Rotation dagegen zu immer feineren, gleichmäßigen Ringen
    // geschert. Zwei Musterschichten entstehen abwechselnd neu und werden überblendet (Gewicht sin² – beim Neuentstehen 0);
    // der Zeitpunkt ist fleckig über die Scheibe verteilt, damit nicht alles gleichzeitig „umspringt“.
    // Lebensdauer nach der Umlaufzeit: innen (schneller Umlauf) kurz, außen lang – so wird überall etwa gleich stark geschert
    // und Kern und Scheibe zeigen dieselbe Art Turbulenz. Zwei Bänder, je nach Radius weich überblendet.
    float n = 0.0, eddy = 0.0, fineA = 0.0, laneA = 0.0, plumeA = 0.0, patch = 0.0, wsum = 0.0;
    float ay = abs(yh);
    float omF = omega * (hyd ? gHydOmR : 1.0);
    float vrF = hyd ? clamp(-hs.z, -0.05, 0.25) / mw : 0.0;          // Einströmgeschwindigkeit (positiv = nach innen)
    vrF = -vrF;                                                       // r − v_r·t mit v_r < 0 beim Einströmen
    float wIn = 1.0 - smoothstep(5.0, 11.0, rw);
    if (wIn > 0.01) eddyBand(22.0, phi, r, mw, omF, vrF, yh, ay, rw, eddy, fineA, laneA, plumeA, patch, wsum, wIn);
    if (wIn < 0.99) eddyBand(90.0, phi, r, mw, omF, vrF, yh, ay, rw, eddy, fineA, laneA, plumeA, patch, wsum, 1.0 - wIn);
    float th0 = th;
    // Überblenden ohne Kontrastverlust (zwei unabhängige Muster gemittelt wären flauer): auf gleiche Streuung normieren
    float nrm = rsqrt(max(wsum, 0.25));
    eddy = saturate(0.5 + eddy * nrm * 1.3);
    float fine = saturate(0.5 + fineA * nrm * 1.2);
    float pat = smoothstep(-0.18, 0.22, patch * nrm);            // aussetzende Turbulenz: aufgewühlte neben ruhigen Zonen
    n = eddy * eddy * (0.5 + 1.0 * pat) + 0.28 * fine;
    float lanes = lerp(laneA, 0.5, 0.45 * (1.0 - pat));
    float plume = smoothstep(0.48, 0.8, plumeA) * (0.3 + 0.7 * pat);
    float3 q = float3(ru * 2.2 + yh * 0.45, cos(th) * 5.0, sin(th) * 5.0);
    // Eigenbewegung des Gases (radial aus der Strömung + Wirbel, senkrecht in den Fahnen) → zusätzlicher Doppler-Effekt:
    // auf den Beobachter zu strömendes Gas leuchtet heller und bläulicher – so werden die 3D-Strömungen sichtbar
    if (Flags & F_DOPPLER)
    {
        float3 rh = float3(p.x, 0.0, p.z) / max(r, 1e-3);
        float vr = (hyd ? clamp(hs.z, -0.3, 0.3) : 0.0) + 0.05 * (eddy - 0.5);
        float vy = (0.09 * plume + 0.03 * (nlow - 0.5)) * (p.y >= 0.0 ? 1.0 : -1.0);
        g /= max(1.0 + dot(rh * vr + float3(0.0, vy, 0.0), dir), 0.5);
    }
    float dens = 0.0;
    // Partikeldichte (Kepler-Scheibe aus der Partikel-Simulation)
    if (TScale > 0.0)
    {
        float fr = clamp((r - Rin) / (TEX_OUT - Rin) * TexR - 0.5, 0.0, (float)(TexR - 1));
        float fp = (phi + PI) / (2.0 * PI) * TexP - 0.5;
        uint ir = (uint)fr; float tr = fr - ir; uint ir2 = min(ir + 1, TexR - 1);
        int ipi = (int)floor(fp); float tp = fp - ipi;
        uint ip = (uint)((ipi % (int)TexP + (int)TexP) % (int)TexP), ip2 = (ip + 1) % TexP;
        float d00 = DiskTex[ir * TexP + ip], d01 = DiskTex[ir * TexP + ip2], d10 = DiskTex[ir2 * TexP + ip], d11 = DiskTex[ir2 * TexP + ip2];
        dens = lerp(lerp(d00, d01, tp), lerp(d10, d11, tp), tr) * TScale;
    }
    // Einschläge: heiße Flecken (einmal pro Bild in eine Textur gerechnet, siehe Effects.hlsl „hotspots“)
    if (NHot > 0)
    {
        float fr = clamp((r - Rin) / (TEX_OUT - Rin) * TexR - 0.5, 0.0, (float)(TexR - 1));
        float fp = (phi + PI) / (2.0 * PI) * TexP - 0.5;
        uint ir = (uint)fr; float tr = fr - ir; uint ir2 = min(ir + 1, TexR - 1);
        int ipi = (int)floor(fp); float tp = fp - ipi;
        uint ip = (uint)((ipi % (int)TexP + (int)TexP) % (int)TexP), ip2 = (ip + 1) % TexP;
        dens += lerp(lerp(HotTex[ir * TexP + ip].x, HotTex[ir * TexP + ip2].x, tp), lerp(HotTex[ir2 * TexP + ip].x, HotTex[ir2 * TexP + ip2].x, tp), tr);
    }
    // Filigrane Strömungsfäden aus dem Blender-Gasvolumen (mitrotierend, periodisch im Winkel); die Höhe geht mit ein,
    // damit die Scheibe nach oben und unten ausfranst statt glatt zu enden
    // feine Fasern: Grate der Schlieren (das Blender-Volumen ist hier ungeeignet – seine Kachelgrenzen ergäben Ringe)
    float fil = 1.0 - abs(2.0 * fine - 1.0);
    n *= 0.4 + 1.3 * fil * fil;
    // Begleitstern: seine Gezeitenkraft regt in der äußeren Scheibe zwei Spiralarme (Stoßfronten) an – wie bei echten
    // Doppelsternen; sie stehen fest zur Richtung des Sterns
    if (!hyd && (Flags & F_GIANT) && Met[OBJ].w > 0.02)
    {
        float ps = phi - Met[OBJ + 3].x;
        float arm = pow(0.5 + 0.5 * cos(2.0 * ps - 2.6 * log(r)), 6.0);
        n *= 1.0 + 1.3 * arm * smoothstep(0.35 * DISK_OUT, 0.8 * DISK_OUT, r);
    }
    // Gasströmung: Dichte allein aus der Simulation (kein Sockel – wo kein Gas ist, ist auch nichts zu sehen)
    float flowD = 1.0;
    if (hyd) { float sd = hs.x / 0.9; flowD = sd / (1.0 + 0.35 * sd); }
    float prof = (exp(-0.5 * yh * yh) + 0.55 * plume * saturate(flowD) * exp(-ay / 1.25)) / (Hh * 2.5066283);
    float T = diskT(max(r, Rin));
    // innerhalb der innersten stabilen Bahn: das Gas stürzt in Spiralen hinein, bleibt heiß (Kompression) und leuchtet,
    // wird aber immer dünner – so sieht man es sichtbar in den Schatten eintauchen
    if (hyd && r < 1.35 * Rin) T = max(T, diskT(1.35 * Rin) * (0.55 + 0.45 * saturate((r - Rplus) / (Rin - Rplus))));
    float Tloc, I;
    if (hyd)
    {
        // Strömungsstruktur kommt aus der Simulation; das Rauschen liefert nur noch feine Körnung
        float heat = clamp((aspect / 0.05) * (aspect / 0.05), 0.4, 6.0);    // e / e_Gleichgewicht
        // feine Ringe und Bahnen wie bei der klassischen Scheibe, moduliert von der Dichte der Strömung (Spiralarme,
        // Wirbel, Lücken) – so bleibt das Bild sauber und hat trotzdem die echte, ungleichmäßige Struktur
        float flow = saturate(flowD);
        rho = prof * radial * flowD * 1.25 * (0.3 + 1.4 * n * n) * (0.7 + 0.45 * lanes) * (1.0 + 1.5 * dens) * Density;
        Tloc = Temp * T * pow(heat, 0.25) * (1.0 + 0.25 * dens) * (1.0 - 0.12 * min(yh * yh, 4.0));
        I = T * T * T * 1.3 * (0.45 + 1.2 * n) * (0.35 + 1.4 * lanes * lanes) * (0.6 + 0.5 * flow) * sqrt(heat) * (1.0 + 2.5 * dens);
        // Gas weit draußen (Sternstrom, Trümmer) ist nicht scheibenheiß, glüht aber selbst (≈ 3000–5000 K) und wird von
        // Stoßfronten aufgeheizt – sonst wäre es nach der Scheibenformel unsichtbar
        float Ifloor = 0.075 * sqrt(heat) * (0.7 + 0.8 * flow);
        // Wind des blauen Riesen: nur nahe am Stern von dessen UV-Licht aufgeheizt (bläulich) – weiter innen heizt sich das
        // Gas wie jede Scheibe durch Reibung auf (vorher war die ganze Scheibe pauschal blau-weiß)
        float blueGas = 0.0;
        if ((Flags & F_GIANT) && Met[OBJ + 2].w > 0.5 && Met[OBJ].w > 0.02)
            blueGas = saturate((dot(giantLight(p), float3(0.3, 0.4, 0.3)) - 0.5) * 1.0);
        Ifloor *= (1.0 + 0.4 * blueGas) * (1.0 + 0.6 * saturate((heat - 1.0) / 3.0));
        // stoßgeheiztes Gas (eingefallene Trümmer, Strom) glüht heller und gelber als ruhiges, kühles Außengas
        if (I < Ifloor) { I = Ifloor; Tloc = lerp(3900.0 + 1900.0 * saturate((heat - 1.0) / 3.0), 6500.0, 0.5 * blueGas); }   // warm-orange statt braun   // Sterngas: tief rot-orange wie der Strom
    }
    else
    {
        rho = prof * radial * (0.25 + 1.5 * n * n) * (0.45 + 0.9 * lanes) * (1.0 + 1.5 * dens) * Density;
        // oben/unten etwas kühler → rötlicher Rand, die Scheibe wirkt plastisch
        Tloc = Temp * T * (1.0 + 0.25 * dens) * (1.0 - 0.12 * min(yh * yh, 4.0));
        I = T * T * T * 1.3 * (0.45 + 1.2 * n) * (0.35 + 1.4 * lanes * lanes) * (1.0 + 2.5 * dens);
    }
    float g4 = g * g * g * g;
    S = blackbody(Tloc * g) * I * g4 * 2.4 * Glow;
    // Riesenstern beleuchtet die Scheibe von außen (gestreutes Sternlicht)
    // (der grelle blaue Riese nur schwach – sonst wirkt ein Teil der Scheibe wie angestrahlt)
    if ((Flags & F_GIANT) && Met[OBJ].w > 0.02) S += giantLight(p) * float3(1.0, 0.7, 0.45) * (Met[OBJ + 2].w > 0.5 ? 0.025 : 0.1);   // gestreutes Sternlicht (rötlich, schwach)
}

// Volumen-Integration über ein Strahlstück [x0, x1]: Emission/Absorption mit nS Stützstellen
void diskSegment(float3 x0, float3 x1, float3 m, bool kerr, uint seed, inout float3 col, inout float trans)
{
    float HM = 3.5 * ((HydroOn > 0.5 ? 0.05 : 0.031) * (DISK_OUT + 2.0) + 0.065) * max(DiskThick, 0.1);
    if (min(x0.y, x1.y) > HM || max(x0.y, x1.y) < -HM) return;
    float ra = length(x0.xz), rb = length(x1.xz);
    if (max(ra, rb) < (HydroOn > 0.5 ? Rplus : Rin * 0.85) || min(ra, rb) > DISK_OUT + 3.0) return;
    uint nS = Quality >= 2 ? 6 : Quality == 1 ? 4 : 3;
    float L = length(x1 - x0), ds = L / nS;
    float j = rnd(seed);
    float3 dir = (x1 - x0) / max(L, 1e-6);
    for (uint k = 0; k < nS; ++k)
    {
        float3 p = lerp(x0, x1, (k + j) / nS);
        float r = kerr ? sqrt(max(p.x * p.x + p.z * p.z - Spin * Spin, 0.0)) : length(p.xz);
        float g = kerr ? gKerr(p, m, max(r, Rin)) : gSchwarzschild(p, -dir);
        float rho; float3 S;
        diskPoint(p, g, dir, rho, S);
        if (rho <= 1e-5) continue;
        float dtau = (HydroOn > 0.5 ? 3.2 : 1.6) * rho * ds * sqrt(2.0 * Rin / max(r, Rin));     // außen optisch dünner (Strömung: dichter, damit man nicht durchsieht)
        float e = 1.0 - exp(-dtau);
        col += trans * S * e;
        trans *= 1.0 - e;
        if (trans < 0.01) return;
    }
}

// ------------------------------------------------------------------------------------------------ Jets
// Kollimiertes Synchrotron-Leuchten entlang ±y, nach außen wandernde Knoten, Doppler-Beaming (β = 0,6)
// Knoten (Stoßfronten) im Jet: K0.x = Anzahl, danach je Knoten (Höhe entlang der Achse, Größe, Stärke, –) – von der CPU
// bei jedem Materieschub ausgesandt; sie laufen mit ≈ 0,9 c hinaus und dehnen sich aus
#define KNOTS (SHIP + 4)
#define MAX_KNOTS 12
float3 jetGlow(float3 a, float3 b)
{
    float3 d = b - a;
    float dd = dot(d.xz, d.xz);
    float t = dd > 1e-12 ? saturate(-dot(a.xz, d.xz) / dd) : 0.0;
    float3 p = a + t * d;
    float ay = abs(p.y);
    if (ay < 1.0 || ay > 150.0) return 0;
    float w = 0.3 + 0.1 * ay;                                        // Öffnungswinkel ≈ 6°
    float rho2 = dot(p.xz, p.xz);
    if (rho2 > 9.0 * w * w) return 0;
    float L = length(d);
    float3 dir = d / max(L, 1e-6);
    float hf = max(sqrt(dd) / max(L, 1e-6), 0.02);
    float path = min(L, 1.772 * w / hf);
    float on = smoothstep(1.0, 3.0, ay) * (1.0 - smoothstep(80.0, 150.0, ay));
    float ang = atan2(p.z, p.x), side = p.y > 0 ? 0.0 : 0.5;
    // turbulente, nach außen strömende Struktur (Blender-Gas), dazu ein schwacher Drall
    float tu = gas2(float3(ay * 0.012 - Time * 0.03 + side, cos(ang + ay * 0.05) * 0.08, sin(ang + ay * 0.05) * 0.08));
    float I0 = Jet * (0.25 + 1.6 * tu * tu);
    // Knoten aus Materieschüben
    uint nk = min((uint)Met[KNOTS].x, MAX_KNOTS);
    float kn = 0.0;
    for (uint k = 0; k < nk; ++k)
    {
        float4 K = Met[KNOTS + 1 + k];
        float dy = ay - K.x;
        kn += K.z * exp(-dy * dy / (K.y * K.y));
    }
    float cosT = -dir.y * (p.y > 0.0 ? 1.0 : -1.0);
    float D = 1.0 / (1.25 * (1.0 - 0.6 * cosT));                    // Doppler-Beaming (β ≈ 0,6)
    float core = exp(-2.0 * rho2 / (w * w));
    float I = (I0 + kn * (0.6 + 0.8 * core)) * exp(-rho2 / (w * w)) * path / w * on * D * D * D * 0.9 / (1.0 + 0.05 * ay);
    return I * lerp(float3(0.32, 0.48, 1.0), float3(0.9, 0.93, 1.0), saturate(core + 0.3 * kn));
}

// Jets aus Teilchen: Materie, die ins Loch gefallen ist, zum Teil entlang der Achse ausgestoßen (Particles.hlsl). Das
// Volumen liegt in Jet-Koordinaten (quer mit der Höhe aufgeweitet) und wird entlang des Strahlstücks abgetastet.
float3 jetVolume(float3 a, float3 b, uint seed)
{
    float YM = JetV.x;
    float ya = abs(a.y), yb = abs(b.y);
    if (min(ya, yb) > YM && a.y * b.y > 0.0) return 0;
    float3 d = b - a;
    float dd = dot(d.xz, d.xz);
    float t = dd > 1e-12 ? saturate(-dot(a.xz, d.xz) / dd) : 0.0;
    float3 pc = a + t * d;
    float Wm = JetV.y + JetV.z * min(max(ya, yb), YM);
    if (dot(pc.xz, pc.xz) > Wm * Wm) return 0;
    float L = length(d);
    uint ns = clamp((uint)(L / 0.6), 2u, 12u);
    float j = rnd(seed);
    float3 dir = d / max(L, 1e-6);
    float3 sum = 0;
    for (uint k = 0; k < ns; ++k)
    {
        float3 p = a + d * ((k + j) / ns);
        float ay = abs(p.y);
        if (ay > YM || ay < 0.2) continue;
        float W = JetV.y + JetV.z * ay;
        float3 uvw = float3(p.x / W * 0.5 + 0.5, (p.y + YM) / (2.0 * YM), p.z / W * 0.5 + 0.5);
        if (any(uvw < 0.0) || any(uvw > 1.0)) continue;
        float rho = JetTex.SampleLevel(LinClamp, uvw, 0);
        if (rho <= 1e-6) continue;
        // Doppler-Beaming: das Gas wird auf dem Weg nach oben schneller → vorne heller, hinten dunkler
        float beta = 0.62 * tanh(ay / 6.0);
        float cosT = -dir.y * (p.y > 0.0 ? 1.0 : -1.0);
        float D = sqrt(1.0 - beta * beta) / (1.0 - beta * cosT);
        float side = p.y > 0.0 ? 0.0 : 0.5;
        float tu = gas2(float3(ay * 0.018 - Time * 0.03 + side, p.x * 0.06, p.z * 0.06));
        float hot = exp(-ay / 22.0);                                      // unten heißes, weißes Plasma, oben bläulich
        sum += rho * D * D * D * (0.45 + 1.1 * tu) * lerp(float3(0.32, 0.48, 1.0), float3(1.0, 0.93, 0.95), saturate(hot + 0.02 * rho));
    }
    return sum * (L / ns) * JetV.w;
}

// ------------------------------------------------------------------------------------------------ Meteoriten
float segSegDist2(float3 p1, float3 q1, float3 p2, float3 q2)
{
    float3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
    float a = dot(d1, d1), e = dot(d2, d2), f = dot(d2, r);
    float sN, tN;
    if (a <= 1e-9 && e <= 1e-9) return dot(r, r);
    if (a <= 1e-9) { sN = 0.0; tN = saturate(f / e); }
    else
    {
        float c = dot(d1, r);
        if (e <= 1e-9) { tN = 0.0; sN = saturate(-c / a); }
        else
        {
            float b = dot(d1, d2), den = a * e - b * b;
            sN = den > 1e-9 ? saturate((b * f - c * e) / den) : 0.0;
            tN = (b * sN + f) / e;
            if (tN < 0.0) { tN = 0.0; sN = saturate(-c / a); }
            else if (tN > 1.0) { tN = 1.0; sN = saturate((b - c) / a); }
        }
    }
    float3 dd = (p1 + d1 * sN) - (p2 + d2 * tN);
    return dot(dd, dd);
}

float3 meteorGlow(float3 a, float3 b, out float occ)
{
    float3 sum = 0;
    occ = 0.0;
    float3 ab = b - a;
    float L2 = dot(ab, ab), L = sqrt(L2);
    for (uint k = 0; k < NMet; ++k)
    {
        float4 bd = Met[k * 6 + 5];
        float3 c = a - bd.xyz;
        float rr = bd.w + L;
        if (dot(c, c) > rr * rr) continue;
        float4 col = Met[k * 6 + 4];
        float4 h = Met[k * 6];
        float th = saturate(dot(h.xyz - a, ab) / max(L2, 1e-12));
        float3 dh = a + th * ab - h.xyz;
        float rad = h.w, dh2 = dot(dh, dh), dist = sqrt(dh2);
        float w = min(L, 1.772 * rad) * exp(-dh2 / (rad * rad)) / rad;
        float rc = 0.42 * rad;
        float rim = exp(-(dist - rc) * (dist - rc) / (0.04 * rad * rad)) * min(L, 0.6 * rad) / rad;
        sum += col.xyz * col.w * w + float3(0.85, 0.97, 1.0) * col.w * rim * 2.2;
        occ = max(occ, 0.96 * (1.0 - smoothstep(rc * 0.7, rc, dist)));
        float3 prev = h.xyz;
        float fade = 0.5;
        for (int j = 1; j <= 3; ++j)
        {
            float4 p = Met[k * 6 + j];
            float d2 = segSegDist2(a, b, prev, p.xyz);
            float tr = p.w;
            sum += col.xyz * col.w * fade * min(L, 1.772 * tr) * exp(-d2 / (tr * tr)) / tr;
            prev = p.xyz;
            fade *= 0.55;
        }
    }
    return sum;
}

// ------------------------------------------------------------------------------------------------ Asteroiden (RT)
#if RT
struct Hit { bool hit; float t; float3 n; float3 p; };

Hit TraceRocks(float3 o, float3 d, float tmax)
{
    Hit h; h.hit = false; h.t = tmax; h.n = 0; h.p = 0;
    RayDesc ray; ray.Origin = o; ray.Direction = d; ray.TMin = 1e-4; ray.TMax = tmax;
    RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
    q.TraceRayInline(Scene, RAY_FLAG_NONE, 0xFF, ray);
    q.Proceed();
    if (q.CommittedStatus() == COMMITTED_TRIANGLE_HIT)
    {
        uint tri = q.CommittedInstanceID() + q.CommittedPrimitiveIndex();
        uint3 ix = Tris[tri];
        float3x4 m = q.CommittedObjectToWorld3x4();
        float3 v0 = mul(m, float4(Verts[ix.x], 1)), v1 = mul(m, float4(Verts[ix.y], 1)), v2 = mul(m, float4(Verts[ix.z], 1));
        float3 n = normalize(cross(v1 - v0, v2 - v0));
        if (dot(n, d) > 0) n = -n;
        h.hit = true; h.t = q.CommittedRayT(); h.n = n; h.p = o + d * h.t;
    }
    return h;
}

bool Occluded(float3 o, float3 d, float tmax)
{
    RayDesc ray; ray.Origin = o; ray.Direction = d; ray.TMin = 1e-3; ray.TMax = tmax;
    RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
    q.TraceRayInline(Scene, RAY_FLAG_NONE, 0xFF, ray);
    q.Proceed();
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT;
}

bool HitsHorizon(float3 o, float3 d, float tmax)
{
    float b = dot(o, d), c = dot(o, o) - 1.0, disc = b * b - c;
    if (disc < 0) return false;
    float t = -b - sqrt(disc);
    return t > 0 && t < tmax;
}

// Abstrahlung der Scheibe als Lichtquelle (ohne Blickrichtungs-Doppler), pro Fläche
float3 diskEmission(float r)
{
    if (r < Rin || r > DISK_OUT) return 0;
    float T = diskT(r);
    float edge = smoothstep(Rin, Rin + 0.4, r) * (1.0 - smoothstep(DISK_OUT - 5.0, DISK_OUT, r));
    return blackbody(Temp * T) * T * T * 2.4 * 0.7 * edge * Glow;
}

// Brocken beleuchtet von der Scheibe (Flächenlicht, 1 Stichprobe mit Schatten) + etwas Sternenlicht
float3 ShadeRock(float3 p, float3 n, uint seed, inout uint rq)
{
    const float3 albedo = float3(0.62, 0.53, 0.45);
    float3 L = 0;
    float u1 = rnd(seed), u2 = rnd(seed ^ 0x9E3779B9u);
    float r = Rin * pow(DISK_OUT / Rin, u1);
    float ph = 2 * PI * u2;
    float3 lp = float3(r * cos(ph), 0, r * sin(ph));
    float3 dl = lp - p; float dist2 = dot(dl, dl); float dist = sqrt(dist2); dl /= dist;
    float cosP = dot(n, dl), cosL = abs(dl.y);
    if (cosP > 0 && cosL > 1e-3 && !HitsHorizon(p, dl, dist))
    {
        rq++;
        if (!Occluded(p + n * 2e-3, dl, dist - 1e-2))
        {
            float invPdf = 2 * PI * r * r * log(DISK_OUT / Rin);
            L += albedo / PI * diskEmission(r) * cosP * cosL / dist2 * invPdf * 3.0;
        }
    }
    // Streulicht der Scheibe (weich, ohne Schatten) und etwas Sternenlicht
    L += albedo * (0.012 * saturate(0.4 + 0.6 * dot(n, normalize(-p))) + 0.003);
    return L;
}
#endif

// ------------------------------------------------------------------------------------------------ Objekte
// Szene-Objekte liegen im Meteoritenpuffer ab float4-Index OBJ (von der CPU je Bild gefüllt):
//  F_GIANT  – roter/blauer Überriese, der seine Roche-Grenze füllt; Gasstrom über L1 bzw. Trümmerschlauch nach dem Zerreißen
//  F_PULSAR – Neutronenstern mit Polkappen, Dipol-Magnetosphäre, Strahlkegeln, gestreiftem Wind und Planeten (PSR B1257+12)
// Feste Oberflächen werden je Strahlstück exakt geschnitten, Gas und Plasma als Volumen entlang des gekrümmten Strahls integriert.

// erf nach Winitzki (Fehler < 1e-3) – für Gauß-Profile, die über ein Strahlstück integriert werden
float erfA(float x) { float x2 = x * x, ax2 = 0.147 * x2; return sign(x) * sqrt(1.0 - exp(-x2 * (1.2732395 + ax2) / (1.0 + ax2))); }
// ∫ exp(−(t − tc)²·k²) dt über [0, L]
float gaussInt(float tc, float L, float k) { return 0.8862269 / k * (erfA((L - tc) * k) - erfA(-tc * k)); }

// Strahlstück a → b gegen Kugel (c, R): Parameterbereich [t0, t1] ⊂ [0, 1]
bool segSphere(float3 a, float3 b, float3 c, float R, out float t0, out float t1)
{
    float3 d = b - a, oc = a - c;
    float A = dot(d, d), B = dot(oc, d), C = dot(oc, oc) - R * R;
    float disc = B * B - A * C;
    t0 = 2.0; t1 = 2.0;
    if (disc <= 0.0 || A < 1e-12) return false;
    float s = sqrt(disc);
    t0 = (-B - s) / A; t1 = (-B + s) / A;
    if (t1 < 0.0 || t0 > 1.0) return false;
    t0 = max(t0, 0.0); t1 = min(t1, 1.0);
    return true;
}

// Zellrauschen (Worley) mit wandernden Zellkernen → brodelnde Konvektionszellen.
// x = Abstand zum nächsten Kern, y = zum zweitnächsten (y − x ≈ 0 auf den dunklen Zwischenbahnen), z = Helligkeit der Zelle
float3 worley(float3 p, float t)
{
    float3 i = floor(p), f = p - i;
    float d1 = 9.0, d2 = 9.0, br = 0.5, br2 = 0.5;
    for (int z = -1; z <= 1; ++z)
        for (int y = -1; y <= 1; ++y)
            for (int x = -1; x <= 1; ++x)
            {
                float3 o = float3(x, y, z);
                int3 c = (int3)(i + o);
                uint h = hash((uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ (uint)c.z * 83492791u);
                float3 ph = float3(rnd(h), rnd(h ^ 0x68E31DA4u), rnd(h ^ 0xB5297A4Du)) * 6.2831853;
                float3 k = 0.5 + 0.36 * sin(t * (0.5 + 0.5 * float3(rnd(h ^ 11u), rnd(h ^ 12u), rnd(h ^ 13u))) + ph);
                float3 r = o + k - f;
                float dd = dot(r, r);
                float b = 0.5 + 0.5 * sin(t * 0.6 + ph.x * 3.0);
                if (dd < d1) { d2 = d1; br2 = br; d1 = dd; br = b; }
                else if (dd < d2) { d2 = dd; br2 = b; }
            }
    // Zellhelligkeit an der Grenze zur Nachbarzelle weich überblenden (sonst Flächen mit harten, geraden Kanten)
    float s1 = sqrt(d1), s2 = sqrt(d2);
    return float3(s1, s2, lerp(0.5 * (br + br2), br, saturate((s2 - s1) * 5.0)));
}

// ---------------------------------------------------------------- Riesenstern
// G0: Mittelpunkt, R0 · G1: Richtung zum Loch, Stärke der L1-Spitze · G2: T_eff, Helligkeit, Deckkraft, Art (0 rot, 1 blau)
// G3: Bahnwinkel, Winkelgeschwindigkeit der Bahn, Halo-Stärke, Halo-Skalenhöhe (in R0)
// G4: Streckung zum Loch, Konvektionszeit, Einstrahlung der Scheibe, Anzahl Knoten · G5: Hüllkugel des Gases · G6.x: Halo-Temperatur
// Blöcke ab OBJ + 8 (je Hüllkugel von 16 Knoten), Knoten ab OBJ + 32, je drei float4: (Ort, Breite), (Tempo, Dichte), (Temperatur, Helligkeit, Staubanteil, –); Breite 0 = Lücke
float giantField(float3 p)                                   // < 0: im Stern
{
    float4 G0 = Met[OBJ], G1 = Met[OBJ + 1];
    float3 q = p - G0.xyz;
    float along = dot(q, G1.xyz), st = Met[OBJ + 4].x;
    // Gezeiten: zum Loch hin gestreckt (1 + s), quer dazu zusammengedrückt (1/√(1 + s)) – das Volumen bleibt gleich
    float3 perp = q - along * G1.xyz;
    q = along / (1.0 + st) * G1.xyz + perp * sqrt(1.0 + st);
    float l = length(q);
    float3 n = q / max(l, 1e-5);
    float c = dot(n, G1.xyz), cp = max(c, 0.0), c4 = cp * cp * cp * cp;
    // Roche-Fläche genähert: Gezeiten-Ellipsoid, zur L1-Spitze ausgezogen, leicht abgeplattet (gebundene Rotation)
    float shape = 0.98 + 0.07 * c * c + G1.w * (0.12 * c4 + 0.18 * c4 * c4 * c4 * c4) - 0.05 * n.y * n.y;
    return l - G0.w * shape;
}

float giantHit(float3 a, float3 b, out float3 hp)
{
    hp = 0;
    float4 G0 = Met[OBJ];
    float Rb = G0.w * (1.06 + 0.31 * Met[OBJ + 1].w) * (1.0 + Met[OBJ + 4].x) + 0.05;
    float t0, t1;
    if (G0.w < 0.02 || !segSphere(a, b, G0.xyz, Rb, t0, t1)) return 2.0;
    float tp = t0;
    if (giantField(lerp(a, b, t0)) < 0.0) { if (giantField(a) < 0.0) return 2.0; hp = lerp(a, b, t0); return t0; }
    const int N = 14;
    for (int k = 1; k <= N; ++k)
    {
        float t = lerp(t0, t1, k / (float)N);
        if (giantField(lerp(a, b, t)) < 0.0)
        {
            float lo = tp, hi = t;
            for (int j = 0; j < 6; ++j) { float m = 0.5 * (lo + hi); if (giantField(lerp(a, b, m)) < 0.0) hi = m; else lo = m; }
            hp = lerp(a, b, hi);
            return hi;
        }
        tp = t;
    }
    return 2.0;
}

float3 giantSurface(float3 p, float3 dir)
{
    float4 G0 = Met[OBJ], G1 = Met[OBJ + 1], G2 = Met[OBJ + 2], G3 = Met[OBJ + 3], G4 = Met[OBJ + 4];
    float e = 0.01 * G0.w;
    float3 n = normalize(float3(giantField(p + float3(e, 0, 0)) - giantField(p - float3(e, 0, 0)),
                                giantField(p + float3(0, e, 0)) - giantField(p - float3(0, e, 0)),
                                giantField(p + float3(0, 0, e)) - giantField(p - float3(0, 0, e))));
    // Muster in ungestreckten Sternkoordinaten: beim Strecken wandert die Textur mit dem Material mit, statt verschmiert zu werden
    float3 q0 = p - G0.xyz; float al0 = dot(q0, G1.xyz);
    float3 q = normalize(al0 / (1.0 + G4.x) * G1.xyz + (q0 - al0 * G1.xyz) * sqrt(1.0 + G4.x));
    float mu = saturate(dot(n, -dir));
    bool blue = G2.w > 0.5;
    // gebundene Rotation: Muster in mitrotierenden Koordinaten
    float cph = cos(G3.x), sph = sin(G3.x);
    float3 ql = float3(q.x * cph + q.z * sph, q.y, -q.x * sph + q.z * cph);
    float t = G4.y, Tl = G2.x, I, Ish = 1.0;
    if (!blue)
    {
        // SpaceEngine-Stil für Riesen mit geringer Schwerkraft: riesige Konvektionszellen, deren Ränder als helles,
        // verwirbeltes Plasma-Netz leuchten, dazwischen kühle, dunkle Flecken – sehr hoher Kontrast. Das Gebiet wird stark
        // verwirbelt (die Zellen sollen nicht wie Mosaik aussehen) und mit der Blender-Turbulenz überlagert.
        float3 wq = ql + 0.45 * (float3(fbm3(ql * 2.2 + 1.7 + t * 0.02, 4), fbm3(ql * 2.2 + 9.2 - t * 0.02, 4), fbm3(ql * 2.2 + 4.4, 4)) - 0.5);
        float3 w1 = worley(wq * 3.0, t * 0.30);
        float3 w2 = worley(wq * 9.0 + 17.0, t * 0.8);
        float net = 1.0 - smoothstep(0.0, 0.35, w1.y - w1.x);              // Zellränder (Netz)
        float net2 = 1.0 - smoothstep(0.0, 0.25, w2.y - w2.x);
        float rid = 1.0 - abs(2.0 * fbm3(wq * 6.0 + t * 0.03, 5) - 1.0); rid *= rid * rid;   // Plasma-Adern
        float blot = smoothstep(0.35, 0.75, fbm3(wq * 2.2 - 3.0, 4));      // große kühle Flecken
        float turb = gas2(wq * 0.42 + 0.5 + float3(t * 0.003, 0.0, 0.0));   // um 0,5 abgetastet: keine Kachelgrenze auf dem Stern
        float h = saturate(0.42 * net + 0.18 * net2 + 0.35 * rid + 0.30 * turb + 0.12 * w1.z - 0.35 * blot);
        Tl *= 0.88 + 0.16 * h;                                // Farbe bleibt orange …
        Ish = 0.22 + 1.35 * h * h;                            // … der Kontrast steckt in der Helligkeit
        float x = 1.0 - mu;
        I = 1.0 - 0.50 * x - 0.20 * x * x;                    // Randverdunkelung (ausgedehnte Atmosphäre)
        Tl *= 0.85 + 0.15 * sqrt(mu);                         // am Rand sieht man kühlere, höhere Schichten → röter
    }
    else
    {
        // heißer, strahlungsdominierter Riese: kaum Granulation, nur feine Fleckung, schwache Randverdunkelung
        // höhere Schwerkraft → viel kleinere Zellen (wie in SpaceEngine): feine helle Körner mit dunklen Fugen
        float3 wqb = ql + 0.05 * (float3(fbm3(ql * 9.0 + 2.0, 3), fbm3(ql * 9.0 + 7.0, 3), fbm3(ql * 9.0 + 5.0, 3)) - 0.5);   // verwirbelt, kein Mosaik
        float3 wg = worley(wqb * 34.0, t * 1.4);
        float gran = smoothstep(0.0, 0.6, wg.y - wg.x) * (0.6 + 0.4 * wg.z);
        float plume = fbm3(ql * 7.0 + t * 0.04, 4);                         // helle Wolkenbänder des heißen Windes
        float mott = fbm3(ql * 4.0 - t * 0.03, 3);
        Tl *= 1.05 + 0.04 * gran + 0.10 * (mott - 0.5);
        Ish = 0.7 + 0.18 * gran + 0.9 * (plume - 0.5) + 0.4 * (mott - 0.5);
        float x = 1.0 - mu;
        I = 1.0 - 0.55 * x - 0.15 * x * x;                    // deutliche Randverdunkelung → kugelig
    }
    // Flares: magnetische Ausbrüche – in zufälligen Zellen blüht für kurze Zeit ein greller Fleck auf und verglimmt wieder
    {
        float3 wf = worley(ql * 3.2 + 41.0, t * 0.25);
        float life = pow(saturate(wf.z * 1.25 - 0.25), 18.0);                 // nur wenige Zellen gleichzeitig aktiv
        float spot = 1.0 - smoothstep(0.0, 0.32, wf.x);
        float fl = life * spot * (0.6 + 0.8 * fbm3(ql * 30.0 + t * 0.5, 2));
        Tl *= 1.0 + 0.35 * fl;
        Ish += 4.0 * fl;
    }
    // Schwerkraftverdunkelung (von Zeipel): an der Spitze zum Loch ist die effektive Schwerkraft schwach → kühler
    float c = dot(q, G1.xyz);
    Tl *= 1.0 - (blue ? 0.20 : 0.15) * pow(saturate(c), 3.0) * min(0.4 + G1.w + G4.x, 1.6);
    // Doppler + gravitative Rotverschiebung: die Oberfläche läuft mit der Bahn um das Loch
    float3 v = G3.y * float3(-p.z, 0.0, p.x);
    float g = 1.0;
    if (Flags & F_DOPPLER)
    {
        float b2 = min(dot(v, v), 0.8);
        g = sqrt(max(1.0 - 1.0 / length(p), 0.01)) * sqrt(1.0 - b2) / (1.0 - dot(v, -dir));
    }
    float rel = Tl / G2.x;
    // Farbe: die hellen Zellränder dürfen nicht nach Weiß ausbleichen – Farbtemperatur leicht nach unten (wie das Auge
    // Beteigeuze sieht: kräftig orange), Helligkeit bleibt
    float3 L = blackbody(Tl * g * (blue ? 1.0 : 0.88)) * G2.y * rel * rel * rel * rel * Ish * max(I, 0.0) * g * g * g * g;
    // die dem Loch zugewandte Seite wird von der inneren Scheibe aufgeheizt
    L += blackbody(Temp * 0.5) * G4.z * pow(saturate(c), 3.0) * (0.3 + 0.7 * mu) * 0.04 * Glow;
    return L;
}

// Ausgedehnte Hülle (roter Riese: Molekül- und Staubhülle, blauer Riese: heißer Wind) – Dichte ∝ exp(−(r − R)/H),
// längs des Strahls analytisch integriert (für H ≪ R gaußförmig um den nächsten Punkt)
void giantHalo(float3 a, float3 b, inout float3 col, float trans)
{
    float4 G0 = Met[OBJ], G3 = Met[OBJ + 3], G6 = Met[OBJ + 6];
    if (G0.w < 0.02 || G3.z <= 0.0) return;
    float3 d = b - a; float L = length(d); d /= max(L, 1e-6);
    float tc = dot(G0.xyz - a, d);
    float R = G0.w * (1.0 + 0.4 * Met[OBJ + 4].x);
    float3 cp = a + d * clamp(tc, 0.0, L) - G0.xyz;
    float b0 = length(a + d * tc - G0.xyz), bb = max(b0, R);
    // Strahl trifft die Scheibe: er durchquert die Hülle nur auf der Länge H/μ, nicht tangential
    float mu = b0 < R ? sqrt(max(1.0 - b0 * b0 / (R * R), 1e-6)) : 0.0;
    float3 u = cp / max(length(cp), 1e-4);
    bool blue = Met[OBJ + 2].w > 0.5;
    // 1. dünne, dichte Außenschicht: der weiche, diffuse Rand eines Überriesen (keine harte Kante)
    float Hi = G6.z * G0.w;
    if (bb - R < 9.0 * Hi)
    {
        float ci = exp(-(bb - R) / Hi) * gaussInt(tc, L, rsqrt(2.0 * bb * Hi));
        if (b0 < R) ci = min(ci, Hi / mu);
        float boil = gas2(u * 0.45 + 0.5 + float3(Met[OBJ + 4].y * 0.012, 0.0, 0.0));                // der Rand brodelt: Gasblasen steigen auf und fallen zurück
        ci *= 0.35 + 1.9 * boil * boil;
        col += trans * blackbody(Met[OBJ + 2].x * (blue ? 1.0 : 0.88)) * Met[OBJ + 2].y * G6.y * ci;
    }
    // 3. Korona: sehr weiter, weicher Lichtschein über mehrere Sternradien mit radialen Strahlen (wie in SpaceEngine)
    float4 G7 = Met[OBJ + 7];
    float Hc = G7.y * G0.w;
    if (G7.x > 0.0 && bb - R < 10.0 * Hc)
    {
        float cc = exp(-(bb - R) / Hc) * gaussInt(tc, L, rsqrt(2.0 * bb * Hc));
        if (b0 < R) cc = min(cc, Hc / mu);
        float st = gas2(u * 0.45 + 0.5 + length(cp) / G0.w * 0.02);
        col += trans * blackbody(Met[OBJ + 2].x) * Met[OBJ + 2].y * G7.x * cc / G0.w * (0.45 + 1.1 * st * st);
    }
    // 2. ausgedehnte Hülle: Molekül- und Staubfahnen (rot) bzw. Korona mit radialen Strahlen (blau)
    float H = G3.w * G0.w;
    if (bb - R > 9.0 * H) return;
    float column = exp(-(bb - R) / H) * gaussInt(tc, L, rsqrt(2.0 * bb * H));
    if (b0 < R) column = min(column, H / mu);
    float g = blue ? gas2(u * 0.45 + 0.5 + length(cp) / G0.w * 0.05) : gas2(cp / G0.w * 0.12 + 0.5);
    column *= blue ? 0.15 + 2.2 * g * g : 0.35 + 1.6 * g;
    col += trans * blackbody(G6.x) * G3.z * column;
}

// Gasstrom / Trümmerschlauch: Kette von Röhrenstücken mit Gauß-Querschnitt exp(−d²/w²). Je Stück wird der nächste Punkt
// zur Strahlgeraden gesucht und das Profil entlang des Strahls exakt (erf) integriert – kein Rauschen, kein Doppelzählen.
#define NODE0 (OBJ + 32)                               // Knoten ab hier; davor Kopf (8) und Blöcke (24)
#define CHUNK 16

// Ein Strang (zusammenhängende Kette zwischen zwei Lücken) wird als EIN Körper behandelt: je Strahlstück zählt das
// Röhrenstück, dem der Strahl am nächsten kommt (größte Säulendichte) – so gibt es an den Gelenken weder Rippen noch Lücken.
// Blöcke zu je 16 Knoten mit eigener Hüllkugel überspringen alles, was weit vom Strahl entfernt ist.
void giantStream(float3 a, float3 b, inout float3 col, inout float trans)
{
    uint n = (uint)Met[OBJ + 4].w;
    if (n < 2) return;
    float3 d = b - a; float L = length(d); d /= max(L, 1e-6);
    float4 G5 = Met[OBJ + 5];
    float tb = clamp(dot(G5.xyz - a, d), 0.0, L);
    if (length(a + d * tb - G5.xyz) > G5.w + 0.5 * L) return;
    float bestTau = 0.0; float3 bestS = 0;
    uint nc = (n + CHUNK - 1) / CHUNK;
    for (uint c = 0; c < nc; ++c)
    {
        float4 C = Met[OBJ + 8 + c];
        float tcc = clamp(dot(C.xyz - a, d), 0.0, L);
        if (C.w <= 0.0 || length(a + d * tcc - C.xyz) > C.w) continue;
        uint i1 = min(c * CHUNK + CHUNK, n - 1);
        for (uint i = c * CHUNK; i < i1; ++i)
        {
            float4 A = Met[NODE0 + 3 * i], B = Met[NODE0 + 3 + 3 * i];
            if (A.w <= 0.0 || B.w <= 0.0)
            {
                // Strangende: das Beste dieses Strangs eintragen
                if (bestTau > 1e-4) { float e1 = 1.0 - exp(-bestTau); col += trans * bestS * e1; trans *= 1.0 - e1; bestTau = 0.0; if (trans < 0.01) return; }
                continue;
            }
            float3 e = B.xyz - A.xyz; float le = length(e);
            float wmax = max(A.w, B.w);
            float3 mid = 0.5 * (A.xyz + B.xyz);
            float tm = clamp(dot(mid - a, d), 0.0, L);
            if (length(a + d * tm - mid) > 0.5 * le + 3.0 * wmax) continue;
            float3 eh = e / max(le, 1e-6), w0 = A.xyz - a;
            float bd = dot(d, eh), den = 1.0 - bd * bd;
            float s = den > 1e-5 ? (bd * dot(d, w0) - dot(eh, w0)) / den : 0.0;
            s = clamp(s, 0.0, le);
            float u = s / max(le, 1e-6);
            float3 Q = A.xyz + eh * s;
            float tc = dot(Q - a, d);
            float3 perp = a + d * tc - Q;
            float w = lerp(A.w, B.w, u), dist2 = dot(perp, perp);
            if (dist2 > 9.0 * w * w) continue;
            float sinA = max(sqrt(max(den, 0.0)), 0.08);
            float column = exp(-dist2 / (w * w)) * gaussInt(tc, L, sinA / w);
            float4 Am = Met[NODE0 + 1 + 3 * i], Bm = Met[NODE0 + 4 + 3 * i], At = Met[NODE0 + 2 + 3 * i], Bt = Met[NODE0 + 5 + 3 * i];
            float tau0 = lerp(Am.w, Bm.w, u) * column;
            if (tau0 < 1e-4 || tau0 < bestTau * 0.5) continue;
            float3 v = lerp(Am.xyz, Bm.xyz, u);
            float g = 1.0;
            if (Flags & F_DOPPLER)
            {
                float b2 = min(dot(v, v), 0.8);
                g = sqrt(max(1.0 - 1.0 / max(length(Q), 1.05), 0.01)) * sqrt(1.0 - b2) / (1.0 - dot(v, -d));
            }
            // Fasern und Klumpen: das Gas liegt flach in der Bahnebene → Muster in dieser Ebene auswerten (wo der Strahl die
            // Höhe des Stroms kreuzt). An einer Stelle des Strahls ausgewertet würde es in Blickrichtung zu Streifen gezogen.
            float sig = w / sinA;
            float tp = abs(d.y) > 0.15 ? clamp((Q.y - a.y) / d.y, tc - sig, tc + sig) : tc;
            float3 pp = a + d * tp + float3(0.0, Time * 0.02, 0.0);      // langsame Drift (mit v·t mitgeführt würde das Muster über die Zeit zu Querstreifen gestaucht)
            // entlang der Strömung gestreckt → Fasern in Flussrichtung
            float along = dot(pp, eh);
            float cn = gas2((pp - eh * along) * float3(0.16, 0.05, 0.16) + eh * (along * 0.035));
            float tau = tau0 * (0.15 + 2.6 * cn * cn);                 // in Fasern und Klumpen zerrissen
            if (tau <= bestTau) continue;
            // kühles Gas kondensiert zu Staub: schluckt Licht, leuchtet kaum → dunkle Bahnen vor Scheibe und Stern
            float dust = lerp(At.z, Bt.z, u);
            float3 S = blackbody(lerp(At.x, Bt.x, u) * g) * lerp(At.y, Bt.y, u) * g * g * g * g;
            float3 lit = Met[OBJ].w > 0.02 ? giantLight(Q) * (0.12 + 0.5 * dust) * float3(1.0, 0.85, 0.7) : 0;
            bestTau = tau; bestS = lerp(S, S * float3(0.22, 0.12, 0.07), dust) + lit;
        }
    }
    if (bestTau > 1e-4) { float e1 = 1.0 - exp(-bestTau); col += trans * bestS * e1; trans *= 1.0 - e1; }
}

// Stern aus Teilchen (Particles.hlsl): Dichte und Temperatur in einem 3D-Gitter um Stern und Strom. Gebundenes Gas ist
// so dicht, dass es undurchsichtig wird – seine Oberfläche bekommt Konvektionszellen, Randverdunkelung und Flares; freies
// Gas (Strom, Trümmer) ist faserig und durchscheinend, wird vom Stern beleuchtet und beim Einsturz aufgeheizt.
// Leere 8³-Blöcke werden übersprungen.
static bool gHaveSurf;                                   // Oberfläche einmal je Strahl auswerten (sonst Kanten an den Strahlstücken)
static float3 gSurf;
void giantVolume(float3 a, float3 b, uint seed, inout float3 col, inout float trans)
{
    float3 bmin = StarBoxMin.xyz, ext = StarBoxSize.xyz;
    float3 d = b - a;
    float3 dsafe = abs(d) > 1e-9 ? d : 1e-9;
    float3 t0v = (bmin - a) / dsafe, t1v = (bmin + ext - a) / dsafe;
    float3 tn = min(t0v, t1v), tf = max(t0v, t1v);
    float te = max(max(tn.x, tn.y), max(tn.z, 0.0)), tx = min(min(tf.x, tf.y), min(tf.z, 1.0));
    if (te >= tx) return;
    float L = length(d); float3 dn = d / max(L, 1e-6);
    float3 dims = float3(StarDims.xyz);
    float3 vox = ext / dims;
    float vmin = min(vox.x, min(vox.y, vox.z));
    float l0 = StarBoxSize.w;
    float nrm = l0 * l0 * l0 / (vox.x * vox.y * vox.z);          // Teilchen je Zelle → relative Dichte (1 = Sterninneres)
    uint3 nb = (StarDims.xyz + 7) / 8;
    float t = te * L + vmin * 0.6 * rnd(seed), tEnd = tx * L;
    float4 G0 = Met[OBJ], G2 = Met[OBJ + 2];
    float keep = G0.w > 0.02 ? G2.z : 0.0;
    bool blue = G2.w > 0.5;
    [loop] for (int it = 0; it < 420 && t < tEnd; ++it)
    {
        float3 p = a + dn * t;
        float3 g = (p - bmin) / vox;
        uint3 bi = min((uint3)max(g / 8.0, 0.0), nb - 1);
        if (StarBricks[(bi.z * nb.y + bi.y) * nb.x + bi.x] == 0)
        {
            float3 lo = bmin + float3(bi) * 8.0 * vox, hi = lo + 8.0 * vox;
            float3 bound = lerp(lo, hi, step(0.0, dn));
            float3 ex = abs(dn) > 1e-7 ? (bound - p) / (abs(dn) > 1e-7 ? dn : 1.0) : 1e9;
            t += max(min(ex.x, min(ex.y, ex.z)), 0.0) + 0.05 * vmin;
            continue;
        }
        float4 v = StarTex.SampleLevel(LinClamp, g / dims, 0);
        float rel = v.x * nrm;
        float stp = vmin * (rel < 0.01 ? 2.5 : rel < 0.05 ? 1.4 : 0.55);
        if (rel > 0.002)
        {
            float T = max(v.y, 1500.0);
            float solid = keep * saturate((rel - 0.2) * 2.5) * saturate(v.z * 1.25 - 0.15);  // nur gebundenes Sterngas hat eine Oberfläche
            // dichtes, eben frei gewordenes Sterngas sieht noch aus wie Sternmaterie (Granulation, gleiche Helligkeit) und geht
            // erst mit abnehmender Dichte in faseriges Gas über – so gibt es keinen harten Rand zwischen Stern und Strom
            float dense = saturate((rel - 0.06) * 3.0);
            {
                float4 G1d = Met[OBJ + 1]; float std = Met[OBJ + 4].x;
                float3 qd = p - G0.xyz; float ald = dot(qd, G1d.xyz);
                float dn2 = length(ald / (1.0 + std) * G1d.xyz + (qd - ald * G1d.xyz) * sqrt(1.0 + std)) / max(G0.w, 1e-3);
                dense *= G0.w > 0.02 ? saturate(1.8 - dn2) : 0.0;           // nur dicht am (gestreckten) Stern
                dense *= saturate(v.z * 2.5);                                 // und nur, wo noch gebundenes Sterngas beigemischt ist
            }
            // freies Gas: Fasern und Klumpen, kühles Gas des roten Riesen kondensiert zu dunklem Staub
            float fib = 0.6 * gas2(p * 0.05 + 0.5 + float3(0.0, Time * 0.002, 0.0)) + 0.4 * gas2(p * 0.16 + 3.1);
            fib = saturate((fib - 0.25) * 1.6);                               // höherer Kontrast: Klumpen und Lücken
            float dust = blue ? 0.0 : saturate((5200.0 - T) / 1800.0) * 0.55;
            float3 gs = blackbody(T * (blue ? 1.0 : 0.88)) * G2.y * min(pow(T / G2.x, 1.2), 3.0) * (0.3 + 1.4 * fib * fib);
            gs = lerp(gs, gs * float3(0.22, 0.12, 0.07), dust);
            float windK = blue ? 0.3 : 1.0;                                   // heißer Wind: sehr dünn, kaum Leuchten
            gs *= windK;
            if (G0.w > 0.02) gs += giantLight(p) * (0.1 + 0.35 * dust) * float3(1.0, 0.85, 0.7);
            if (dense > 0.0)
            {
                float Rs = max(G0.w, StarBoxSize.w * 30.0);
                float3 pr = p / Rs;
                float gr = fbm3(pr * 5.5 + float3(0.0, Time * 0.004, 0.0), 4);
                float rid = 1.0 - abs(2.0 * fbm3(pr * 11.0 + 5.0, 3) - 1.0); rid *= rid * rid;
                gr = smoothstep(0.3, 0.75, gr);
                float3 ds = blackbody(T * (0.84 + 0.12 * gr) * (blue ? 1.0 : 0.88)) * G2.y * min(pow(T / (0.92 * G2.x), 4.0), 4.0)
                          * (0.25 + 1.1 * gr * gr + 0.45 * rid);
                gs = lerp(gs, ds, dense);
            }
            float3 S = gs;
            if (solid > 0.0)
            {
                if (!gHaveSurf) { gSurf = giantSurface(p, dn); gHaveSurf = true; }
                S = lerp(gs, gSurf * min(pow(T / (0.92 * G2.x), 4.0), 4.0), solid);
            }
            // vereinzelte Teilchen (dünn verteiltes Gas) weich ausblenden – sonst sähe man sie als einzelne Wattebäusche
            float sparse = lerp(smoothstep(0.004, 0.05, rel), 1.0, solid);
            S *= sparse;
            float dtau = 2.0 * rel * stp / l0 * lerp((0.08 + 1.5 * fib * fib) * windK, 1.0, max(solid, dense * 0.8)) * sparse;   // freies Gas: faserig, durchscheinend
            float e = 1.0 - exp(-dtau);
            col += trans * S * e;
            trans *= 1.0 - e;
            if (trans < 0.01) return;
        }
        t += stp;
    }
}

#if FULL
// ---------------------------------------------------------------- Sternenleben (eigene Seite, gerade Lichtstrahlen)
// L0: Radius, T_eff, Art (Look), Fortschritt · L1: Zeit, Zellen je Umfang, Pulsation, Schnitt an
// L2: Anzahl Schalen, Helligkeit, Drehwinkel, Typ (0 Stern, 1 weißer Zwerg, 2 Neutronenstern, 3 Brauner Zwerg, 4 Protostern)
// L3 … L10: Schalen von innen (±Radiusanteil – negativ = brennt, Farbe rgb) · L11: Normale der Schnittebene
// L12: Korona (Stärke, Höhe in R, Flares, Flecken) · L13: Lichtblitz (Stärke, Radius, Farbtemperatur, Protuberanzen)
// L14: Strahlkegel (Stärke, Neigung, Drehphase, Feldlinien) · L15: Volumen (Emission, Absorption, Farbschema, –)
#define LIFE OBJ

float3 lifeStarFrame(float3 p)
{
    float a = Met[LIFE + 2].z, ca = cos(a), sa = sin(a);
    return float3(p.x * ca + p.z * sa, p.y, -p.x * sa + p.z * ca);
}

float3 lifeSurface(float3 p, float3 dir)
{
    float4 L0 = Met[LIFE], L1 = Met[LIFE + 1], L2 = Met[LIFE + 2], L12 = Met[LIFE + 12], L13 = Met[LIFE + 13];
    float3 n = normalize(p);
    float3 q = lifeStarFrame(n);                                          // mitdrehende Koordinaten
    float mu = saturate(dot(n, -dir));
    float T = L0.y, t = L1.x, cs = L1.y;
    uint kind = (uint)(L2.w + 0.5);
    float I = 1.0, Tl = T;
    if (kind == 3)
    {
        // Brauner Zwerg: Wolkenbänder wie bei Jupiter, verwirbelt, mit Sturmwirbeln
        float3 wq = q + 0.06 * (float3(fbm3(q * 4.0 + t * 0.01, 4), fbm3(q * 4.0 + 7.0, 4), fbm3(q * 4.0 + 3.0, 4)) - 0.5);
        float band = 0.5 + 0.5 * sin(wq.y * 22.0 + 3.0 * fbm3(wq * 5.0, 4));
        float storm = smoothstep(0.7, 0.82, fbm3(q * 2.2 + 11.0, 3));
        float swirl = fbm3(float3(wq.x * 12.0, wq.y * 40.0, wq.z * 12.0), 4);
        I = 0.45 + 0.4 * band + 0.25 * swirl + 0.5 * storm;
        Tl *= 0.9 + 0.14 * band;
    }
    else if (kind == 1 || kind == 2)
    {
        // kompakter Rest: glatt, sehr heiß; Neutronenstern mit heißen Polkappen und feiner Kruste
        float m = fbm3(q * 9.0 + t * 0.05, 4);
        I = 0.85 + 0.3 * m;
        if (kind == 2) { float cap = smoothstep(0.86, 0.97, abs(q.y)); I += 3.0 * cap; Tl *= 1.0 + 0.6 * cap; }
    }
    else
    {
        // Konvektion in drei Größen: Riesenzellen mit hellen Plasma-Netzen, Granulen, feine Körnung – stark verwirbelt
        // Verwirbelung mindestens mittelfein, sonst bleiben bei wenigen Riesenzellen gerade Voronoi-Kanten („Kristall“)
        float wf0 = max(cs, 3.0) * 0.8;
        float gcon = saturate(Met[LIFE + 11].w);
        float h = 0.85;
        // Leistung: kaum sichtbares Muster (zu fein aufgelöst oder heißer Stern ohne Konvektion) → nur grob bzw. gar nicht rechnen
        if (gcon > 0.05)
        {
            int oc = gcon < 0.4 ? 3 : 5;
            float3 wq = q + 0.9 / sqrt(cs) * (float3(fbm3(q * wf0 + 1.7 + t * 0.03, 3), fbm3(q * wf0 + 9.2 - t * 0.03, 3), fbm3(q * wf0 + 4.4, 3)) - 0.5);
            float3 w1 = worley(wq * cs, t * 0.35);
            float3 w2 = worley(wq * cs * 3.7 + 17.0, t * 0.9);
            // hoher Kontrast wie auf echten Aufnahmen: helle Granulen (Zellmitten), dunkle, unruhige Zwischenräume, großräumige
            // Helligkeitsflecken (Supergranulation) und feine, helle Plasmafäden
            float cell = smoothstep(0.0, 0.7, w1.y - w1.x) * (0.45 + 0.8 * w1.z);
            float gran = smoothstep(0.0, 0.5, w2.y - w2.x) * (0.5 + 0.7 * w2.z);
            float rid = 1.0 - abs(2.0 * fbm3(wq * cs * 1.3 + t * 0.05, oc) - 1.0); rid = rid * rid * rid * rid;
            float mott = fbm3(q * 2.4 + t * 0.01, 4);
            float turb = fbm3(wq * cs * 2.2 - t * 0.04, oc - 1);
            h = 0.18 + 0.55 * cell * (0.55 + 0.9 * mott) + 0.45 * gran * turb + 0.35 * rid + 0.5 * (mott - 0.5);
            h = pow(max(h, 0.02), 1.35) * 1.25;
            // Kontrast nach Auflösung und Konvektion (C#: zu feine Zellen bzw. heiße Sterne ohne Konvektionszone → fast glatt)
            h = lerp(0.85, h, gcon);
        }
        float umb = 0.0, fl = 0.0;
        // Magnetische Aktivität nur bei sonnenartigen Sternen und roten Zwergen (Flecken, Fackeln, Flares) – Riesen und heiße Sterne haben das nicht
        if (L12.w > 0.01 || L12.z > 0.01)
        {
            // Aktive Regionen (wie auf SDO-Bildern): helle Fackelfelder, darin Flecken; dazwischen lange, dunkle Filamente
            float act = smoothstep(0.52, 0.74, fbm3(q * 1.7 + float3(t * 0.002, 0.0, 0.0), 4)) * (0.35 + 0.65 * exp(-pow((abs(q.y) - 0.3) / 0.22, 2.0)));
            act *= saturate(L13.w + 0.3);
            float plage = act * (0.5 + 0.8 * fbm3(q * 14.0 + t * 0.02, 3));
            h += 0.55 * plage * (0.6 + 0.6 * (1.0 - mu));                   // Fackeln: am Rand besonders hell
            // Sonnenflecken: aktive Breiten, dunkler Kern (Umbra) mit Hof (Penumbra)
            float sp = fbm3(q * 2.6 + float3(t * 0.004, 0.0, 0.0), 4);
            float belt = exp(-pow((abs(q.y) - 0.28) / 0.16, 2.0));
            float pen = smoothstep(0.66, 0.70, sp) * belt * L12.w;
            umb = smoothstep(0.71, 0.74, sp) * belt * L12.w;
            h *= 1.0 - 0.45 * pen - 0.45 * umb;
            // Flares: kurz aufblühende, grelle Stellen über aktiven Regionen
            if (L12.z > 0.01)
            {
                float3 wf = worley(q * 3.0 + 41.0, t * 0.3);
                fl = pow(saturate(wf.z * 1.3 - 0.3), 20.0) * (1.0 - smoothstep(0.0, 0.3, wf.x)) * L12.z * (0.4 + act);
                h += 5.0 * fl;
            }
        }
        Tl *= (0.9 + 0.14 * saturate(h)) * (1.0 - 0.12 * umb) * (1.0 + 0.3 * fl);
        I = max(h, 0.05);
    }
    // Randverdunkelung; am Rand sieht man höhere, kühlere Schichten → röter
    float u = clamp(0.95 - T / 30000.0, 0.25, 0.85);
    I *= 1.0 - u * (1.0 - sqrt(mu)) * 1.1 - 0.1 * (1.0 - mu);
    Tl *= 0.78 + 0.22 * sqrt(mu);
    // reine Schwarzkörperfarbe (Weißpunkt ≈ 6600 K): Sonne gelblich-weiß, 3000 K orangerot, > 10 000 K bläulich.
    // Die Tonwertabbildung (AgX) bleicht helle Farben aus – kühle Sterne bekommen dagegen mehr Sättigung (nicht kühlere Temperatur)
    float3 c = blackbody(Tl);
    float lum = dot(c, float3(0.2126, 0.7152, 0.0722));
    c = max(lum + (c - lum) * (1.0 + 0.6 * (1.0 - smoothstep(3000.0, 6000.0, T))), 0.0);
    return c * max(I, 0.0) * L2.y * 1.1;
}

// ---------------------------------------------------------------- Sternwind, Begleitstern, Massenstrom
// L16: Wind (Stärke 0…1+, Muster-Tempo nach außen, Hitze 0 = kühler Staubwind … 1 = heißer Linienwind, Reichweite in R)
// L17: Begleiter (Mitte xyz, Radius) · L18: Begleiter (T, Helligkeit, Stärke des Massenstroms, Radius der Akkretionsscheibe)

// Wind: Dichte ∝ 1/r² (gleichmäßiger Ausfluss), verklumpt; Muster wandert nach außen. Kühle Riesen: Staub streut
// rötliches Sternlicht und dunkelt ab, AGB-Sterne zusätzlich in Schalen (Pulse). Heiße Sterne: dünnes, bläuliches Leuchten,
// bei Wolf-Rayet-Sternen so dicht, dass der Stern in einem leuchtenden Schleier sitzt.
void lifeWind(float3 a, float3 b, uint seed, inout float3 col, inout float trans)
{
    float4 W = Met[LIFE + 16], L0 = Met[LIFE], L1 = Met[LIFE + 1];
    if (W.x <= 0.0 || L0.x <= 0.0) return;
    float R = L0.x, Rw = R * W.w;
    float t0, t1;
    if (!segSphere(a, b, float3(0, 0, 0), Rw, t0, t1)) return;
    float3 d = b - a; float Ls = length(d); float3 dn = d / max(Ls, 1e-6);
    float s0 = t0 * Ls, s1 = t1 * Ls;
    if (s1 <= s0) return;
    float ds = R * 0.12;                                                 // feste Schrittweite im Raum (der Strahl kommt in vielen Teilstücken)
    int N = min((int)ceil((s1 - s0) / ds), 64); float s = s0 + ds * rnd(seed);
    float hot = saturate(W.z), time = L1.x;
    float3 Sc = lerp(blackbody(L0.y * 0.85) * float3(1.0, 0.7, 0.48), blackbody(L0.y) * float3(0.7, 0.85, 1.3), hot) * Met[LIFE + 2].y;
    [loop] for (int i = 0; i < N && s < s1; ++i, s += ds)
    {
        float3 p = a + dn * s;
        float r = length(p);
        if (r < R * 1.002) continue;
        float x = r / R;
        float3 u = lifeStarFrame(p / r);
        float ph = log(x) * 2.5 - time * W.y;
        float cl = fbm3(u * lerp(4.0, 9.0, hot) + float3(ph, 0.0, ph * 0.7), 4);
        float clump = pow(saturate(cl * 1.6 - 0.3), lerp(1.5, 2.2, hot)) * 2.0;
        float shells = lerp(0.5 + 0.5 * pow(0.5 + 0.5 * sin((x - time * W.y * 0.5) * 7.0), 3.0), 1.0, hot);
        float n = W.x / (x * x) * clump * shells * smoothstep(W.w, W.w * 0.55, x);
        float e = 1.0 - exp(-n * ds / R * lerp(0.16, 0.07, hot));             // Staubwind: τ ≈ 0,1–0,3 am Stern, nur ein Schleier
        col += trans * Sc * (lerp(0.45, 0.9, hot) / (x * x)) * e;
        trans *= 1.0 - e * lerp(0.55, 0.25, hot);
    }
}

// Begleitstern: einfache Kugel mit Schwarzkörperfarbe, Randverdunkelung und feiner Körnung
float lifeCompHit(float3 a, float3 b, out float3 L)
{
    L = 0;
    float4 C = Met[LIFE + 17], C2 = Met[LIFE + 18];
    if (C.w <= 0.0) return 2.0;
    float3 oc = a - C.xyz;
    if (dot(oc, oc) < C.w * C.w) return 2.0;
    float t0, t1;
    if (!segSphere(a, b, C.xyz, C.w, t0, t1)) return 2.0;
    float3 pe = lerp(a, b, t0);
    float3 n = normalize(pe - C.xyz), dir = normalize(b - a);
    float mu = saturate(dot(n, -dir));
    float3 w = worley(n * 11.0, Met[LIFE + 1].x * 0.3);
    float g = 0.82 + 0.25 * smoothstep(0.0, 0.5, w.y - w.x) * (1.0 - smoothstep(7000.0, 9500.0, C2.x));
    float I = (1.0 - 0.62 * (1.0 - sqrt(mu)) - 0.08 * (1.0 - mu)) * g;
    L = blackbody(C2.x * (0.8 + 0.2 * sqrt(mu))) * max(I, 0.0) * C2.y;
    return t0;
}

// Massenstrom vom Stern (innerer Lagrange-Punkt) zum Begleiter, durch die Bahnbewegung seitlich abgelenkt, und die
// Akkretionsscheibe um den Begleiter (innen heiß und weißblau, außen rötlich, mit Spiralstruktur)
void lifeStream(float3 a, float3 b, uint seed, inout float3 col, inout float trans)
{
    float4 C = Met[LIFE + 17], C2 = Met[LIFE + 18];
    if (C2.z <= 0.0 || C.w <= 0.0) return;
    float R = Met[LIFE].x, time = Met[LIFE + 1].x;
    float3 cp = C.xyz; float dC = length(cp);
    float3 ex = cp / max(dC, 1e-4), ez = normalize(cross(float3(0, 1, 0), ex));
    float3 bc = cp * 0.55; float br = dC * 0.55 + C2.w * 1.3;
    float t0, t1;
    if (!segSphere(a, b, bc, br, t0, t1)) return;
    float3 d = b - a; float Ls = length(d); float3 dn = d / max(Ls, 1e-6);
    float ds = max(0.05 * R, 0.01 * dC), sEnd = t1 * Ls;
    int N = min((int)ceil((t1 - t0) * Ls / ds), 96); float s = t0 * Ls + ds * rnd(seed);
    float x1 = dC - C2.w * 0.7;                                           // Strom trifft den Scheibenrand
    float3 Sst = blackbody(Met[LIFE].y * 1.1) * Met[LIFE + 2].y;
    [loop] for (int i = 0; i < N && s < sEnd; ++i, s += ds)
    {
        float3 p = a + dn * s;
        // Strom: Kurve vom Sternrand zum Scheibenrand, in der Bahnebene seitlich ausgebaucht
        float sx = dot(p, ex);
        float u = saturate((sx - R) / max(x1 - R, 1e-4));
        float3 cpt = ex * lerp(R, x1, u) + ez * (sin(u * 3.1416) * 0.22 * (x1 - R) + u * u * 0.35 * C2.w);
        float wd = lerp(0.10 * R, 0.035 * dC, u) * (1.0 + 0.3 * fbm3(p * 3.0 / R + time * 0.2, 3));
        float dd = length(p - cpt);
        float ns = exp(-dd * dd / (wd * wd)) * step(R * 0.97, sx) * step(sx, x1) * C2.z * 2.5;
        // Scheibe um den Begleiter
        float3 q = p - cp; float rq = length(q.xz);
        float hz = 0.05 * rq + 0.02 * C.w;
        float ang = atan2(q.z, q.x);
        float spiral = 0.55 + 0.6 * fbm3(float3(ang * 1.6 + log(max(rq, 1e-3) / C.w) * 4.0 - time * 0.6, rq / C.w * 0.4, 1.7), 3);
        float nd = rq > C.w * 1.1 && rq < C2.w ? exp(-q.y * q.y / (hz * hz)) * (1.0 - rq / C2.w) * spiral * C2.z * 1.6 : 0.0;
        float3 Sd = blackbody(lerp(16000.0, 3500.0, saturate((rq - C.w) / max(C2.w - C.w, 1e-4)))) * Met[LIFE + 2].y * 1.4;
        float e1 = 1.0 - exp(-ns * ds / R * 3.0), e2 = 1.0 - exp(-nd * ds / C.w * 1.5);
        col += trans * (Sst * e1 + Sd * e2);
        trans *= 1.0 - 0.5 * (e1 + e2);
        if (trans < 0.02) return;
    }
}

// ---------------------------------------------------------------- Nebel-Engine
// L19: an, Form (1 planetarischer Nebel, 2 Supernova-Überrest), halbe Kantenlänge B des Würfels, Alter (0…1)
// L20: Radius, Schalendicke (Anteil), Streckung entlang der Polachse (y), bipolar (0…1)
// L21: Seed, Asymmetrie, Filamente, Turbulenz
// L22: Photonenbudget Sq (Strömgren: ∫ n² r² dr bis zur Ionisationsgrenze), T des Sterns, Linienhelligkeit, Staubmenge
// L23: Pulsarwind (Synchrotron), Stoßanregung, O-III-Anteil des Sternlichts, Ringbetonung (Taille)
// L24: Achse des Nebels (xyz; Polachse bzw. Richtung der Asymmetrie), Stärke des AGB-Halos · L25: Wasserstoff-, Sauerstoffanteil (Überreste), PN-Variante (0 frei, 1 Ring), Protostern (0…1)
// L26: Lichtquelle (xyz; 0 = Stern in der Mitte, sonst Nachbarsterne außerhalb), Hohlraum-Radius (H-II-Blase)
// L27: zusätzliches Streulicht am Staub (Reflexionsnebel; Molekülwolken sieht man vor allem so)
// L28: Supernova – Radius der Schockwelle, ihre Stärke, Temperatur der Trümmer (Feuerball), Stärke ihres Glühens
// L29: Farbdarstellung (0 Echtfarben, 1 Hubble SHO, 2 HOO, 3 JWST-Infrarot), Anzahl eingebetteter Sterne, Massivität
// L30 + 2k: eingebetteter Stern k (Ort xyz, Helligkeit) · L31 + 2k: (Temperatur, –, –, –)
// Formen: 1 planetarischer Nebel, 2 Supernova-Überrest, 3 Molekülwolke/Protostern, 4 H-II-Region, 5 Wolf-Rayet-Blase, 6 Kollaps mit Jets, 7 Paarinstabilität

float nebRidge(float3 c, int oct) { float v = 1.0 - abs(2.0 * fbm3(c, oct) - 1.0); return v * v; }

// Molekülwolke: lognormal verteilte Dichte (exp eines Rauschfelds), Filamente als Grate, Globulen als dichte Klumpen
float nebCloud(float3 c, float3 cw, float fil)
{
    float b = fbm3(cw * 0.7, 5);
    float rid = nebRidge(cw * 1.3 + 7.0, 5);
    float d = exp(3.2 * (b - 0.5)) * (0.25 + 1.4 * rid * fil);
    float3 wg = worley(c * 2.2 + 11.0, 0.0);
    d += 2.5 * smoothstep(0.22, 0.05, wg.x) * fil;                         // Globulen (Bok-Globulen)
    // wenige große, sehr dichte Kerne: sie halten der Photoverdampfung lange stand und werden zu Säulenköpfen
    float3 wc = worley(c * 0.9 + 23.0, 0.0);
    d += 7.0 * smoothstep(0.16, 0.03, wc.x);
    return d * smoothstep(1.35, 0.8, length(c));                          // vor dem Würfelrand auslaufen (sonst gerade Kante)
}

// Feld an einem Punkt: x = Gasdichte, y = Staub, z = Stoßfront (Ionisation durch Stoß), w = Synchrotron
float4 nebFieldAt(float3 p)
{
    float4 N0 = Met[LIFE + 19], N1 = Met[LIFE + 20], N2 = Met[LIFE + 21], N4 = Met[LIFE + 23];
    uint shape = (uint)(N0.y + 0.5);
    float R = max(N1.x, 1e-3), th = N1.y, el = N1.z, bip = N1.w;
    float seed = N2.x * 97.0, asym = N2.y, fil = N2.z, turb = N2.w;
    // in das Achsensystem des Nebels drehen (y = Polachse)
    float4 N5 = Met[LIFE + 24];
    float3 ay = normalize(N5.xyz + float3(0.0, 1e-4, 0.0));
    float3 ax = normalize(cross(ay, abs(ay.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0))), az = cross(ax, ay);
    p = float3(dot(p, ax), dot(p, ay), dot(p, az));
    float r = length(p); float3 pn = p / max(r, 1e-4);
    float t = 0.0;                                                        // Feld steht; Bewegung macht die Strömung beim Zeichnen
    // Muster strömt nach außen (curl-artig verwirbelt, keine Fluidsimulation)
    float3 c = p / R * 2.2 - pn * t + seed;
    float3 warp = (float3(fbm3(c * 0.9, 4), fbm3(c * 0.9 + 17.3, 4), fbm3(c * 0.9 + 31.7, 4)) - 0.5) * turb;
    float3 cw = c + warp * 2.0;
    float4 F = 0;
    if (shape == 1)
    {
        // Planetarischer Nebel: Radius hängt vom Polwinkel ab – elliptisch bzw. zweilappig mit schmaler Taille
        float ct = abs(pn.y), st2 = 1.0 - ct * ct;
        float rEll = R * rsqrt(st2 + ct * ct / (el * el));
        // Varianten (L25.z): 0 frei, 1 Ring, 2 Schmetterling (sehr lange, sich weitende Flügel wie NGC 6302),
        // 3 multipolar (mehrere Lappenpaare in verschiedene Richtungen wie NGC 2440), 4 punktsymmetrische S-Jets (Katzenauge)
        uint pv = (uint)(Met[LIFE + 25].z + 0.5);
        float lobeL = pv == 2 ? 3.4 : pv == 3 ? 2.2 : 1.7;
        float rBip = R * (N4.w + (1.0 - N4.w) * lobeL * pow(ct, pv == 2 ? 1.1 : 1.6));
        float Rt = lerp(rEll, rBip, bip);
        if (pv == 3)
        {
            [unroll] for (int k = 0; k < 2; ++k)
            {
                float tk = 0.55 + 0.35 * k, fk = N2.x * 6.2832 + 2.4 * k;
                float3 ak = float3(sin(tk) * cos(fk), cos(tk), sin(tk) * sin(fk));
                float ck = abs(dot(pn, ak));
                Rt = max(Rt, R * (0.3 + 0.7 * (1.9 - 0.4 * k) * pow(ck, 2.4)));
            }
        }
        Rt *= (1.0 + 0.12 * asym * pn.x) * (1.0 + 0.18 * (fbm3(cw * 0.7, 3) - 0.5));
        float x = r / max(Rt, 1e-3);
        // scharfer, heller Innenrand (vom heißen Wind zusammengeschoben) + schwächere, angehängte Schale außen
        float rim = 1.4 * exp(-pow((x - 1.0) / max(th * 0.6, 0.02), 2.0)) + 0.35 * exp(-pow((x - 1.12) / max(th * 1.6, 0.05), 2.0));
        float inner = 0.05 * smoothstep(1.0, 0.3, x);                       // heiße, dünne Blase innen
        // AGB-Halo mit scharfen, konzentrischen Ringen (wie beim Katzenaugennebel: Pulse des Riesen alle paar hundert Jahre)
        float halo = x > 1.15 ? 0.06 * N5.w * exp(-(x - 1.15) * 2.0 / max(N5.w, 0.3)) * (0.3 + 0.7 * pow(0.5 + 0.5 * sin(x * 36.0 + seed * 3.0), 4.0)) : 0.0;
        float torus = 1.0 + 1.6 * bip * pow(st2, 6.0);                      // dichter Gürtel in der Bahnebene
        if (Met[LIFE + 25].z > 0.5) torus *= 0.25 + 2.2 * pow(st2, 2.5);    // Ringnebel: dickes Fass, an den Polen offen
        float fils = lerp(1.0, 0.35 + 1.3 * nebRidge(cw * 1.7, 4), fil);
        float n = (rim * torus * fils + inner + halo) * (0.6 + 0.8 * fbm3(cw * 3.0, 3));
        // Kometenknoten (wie im Helixnebel): dichter Kopf am Innenrand, Schweif radial nach außen (Zellen entlang r gestreckt)
        float3 wk = worley(float3(pn * 22.0 + seed) + float3(0.0, 0.0, x * 0.35), 0.0);
        float knot = smoothstep(0.17, 0.04, wk.x) * smoothstep(0.78, 0.9, x) * smoothstep(1.35, 0.95, x) * fil;
        // FLIERs/Ansae (Katzenauge, NGC 7009): zwei kompakte, schwach ionisierte Knoten auf der Polachse außerhalb der Schale
        float3 fa = float3(0.0, 1.3 * R * el, 0.0);
        float flier = (exp(-dot(p - fa, p - fa) / (R * R * 0.005)) + exp(-dot(p + fa, p + fa) / (R * R * 0.005))) * step(0.45, frac(N2.x * 13.7));
        if (pv == 4)
        {
            // präzedierender Jet: die Richtung dreht sich mit der Höhe → S-förmig, punktsymmetrisch, mit Knoten
            float sj = abs(p.y) / (R * 2.6);
            float aj = N2.x * 6.2832 + 4.0 * sj;
            float2 cxz = sign(p.y) * R * 0.6 * sj * float2(cos(aj), sin(aj));
            float dj = length(p.xz - cxz), wj = R * (0.05 + 0.07 * sj);
            float kj = 0.4 + 1.6 * pow(0.5 + 0.5 * sin(sj * 38.0 + seed * 9.0), 4.0);
            float jet = exp(-dj * dj / (wj * wj)) * step(sj, 1.0) * smoothstep(0.12, 0.3, sj) * kj;
            n += 1.6 * jet; flier += 0.5 * jet;                               // Jets sind schwach ionisiert → rot (N II, S II)
        }
        F.x = n + 1.5 * knot + 2.0 * flier;
        F.y = 0.08 * knot + 0.5 * halo + 0.04 * rim;
        F.z = 0.12 * rim * smoothstep(0.9, 1.1, x) + 0.9 * flier;           // Ränder und FLIERs: N II / S II (rot)
    }
    else if (shape == 2)
    {
        // Supernova-Überrest: dünne, zerfaserte Stoßschale (Rayleigh-Taylor-Finger), asymmetrisch; innen Auswurfklumpen
        float3 ad = float3(0.0, 1.0, 0.0);                                  // Asymmetrie entlang der (zufälligen) Achse
        float jA = Met[LIFE + 25].w;                                        // Stärke der Durchbrüche
        float blow = jA * pow(abs(pn.y), 14.0) * (0.7 + 0.6 * fbm3(pn * 9.0 + seed, 3)) + 0.25 * jA * pow(abs(pn.x), 20.0);
        float Rt = R * (1.0 + 0.22 * asym * dot(pn, ad) + blow) * (1.0 + 0.08 * (fbm3(pn * 3.0 + seed, 3) - 0.5));
        float fing = nebRidge(float3(pn * 6.0 + seed) + warp, 5);
        float Rs = Rt * (1.0 - 0.14 * fing * fil);
        float x = r / max(Rs, 1e-3);
        float shell = exp(-pow((x - 1.0) / max(th, 0.02), 2.0));
        float web = lerp(1.0, 0.25 + 1.6 * nebRidge(cw * 2.2, 5) * nebRidge(cw * 0.8 + 5.0, 3), fil);
        float n = shell * web * (0.5 + 0.9 * fbm3(cw * 4.0, 3));
        float3 wk = worley(pn * 9.0 + seed + float3(0, 0, r / R * 3.0), 0.0);
        float ej = smoothstep(0.35, 0.1, wk.x) * smoothstep(0.35, 0.6, x) * smoothstep(1.0, 0.85, x) * (1.0 - N4.x * 0.6);
        F.x = n + 0.9 * ej;
        F.z = saturate(shell * 1.2 + ej);
        F.y = 0.05 * n;
        // Pulsarwindnebel (Krebsnebel): ellipsoid gefüllt mit Synchrotronlicht, darum ein Käfig aus Filamenten
        if (N4.x > 0.0)
        {
            float3 q = p / (R * 0.42 * float3(1.0, 1.35, 1.0));
            float rq = length(q);
            float syn = saturate(1.0 - rq * rq) * (0.55 + 0.6 * fbm3(cw * 2.5, 4)) * N4.x;
            float cage = exp(-pow((rq - 0.95) / 0.12, 2.0)) * (0.2 + 1.6 * nebRidge(cw * 2.6 + 9.0, 4)) * N4.x;
            F.w = syn;
            F.x += cage * 0.6; F.z = max(F.z, cage * 0.7); F.y += 0.05 * cage;
        }
    }
    else if (shape == 3 || shape == 4)
    {
        // Molekülwolke (3) bzw. H-II-Region (4): dieselbe Wolke; die H-II-Region hat einen vom heißen Stern freigeblasenen Hohlraum,
        // an dessen Wand dichte Klumpen als Säulen stehen bleiben (Spitze zum Stern, Schweif nach außen)
        float3 cc = p / R;
        float d = nebCloud(cc, cw, fil);
        float4 N7 = Met[LIFE + 26];
        if (shape == 4)
        {
            // Blister (wie der Orionnebel): die Wolke liegt hinter dem Stern (−y im Achsensystem), ihre Oberfläche ist
            // wellig; der Stern frisst eine Schüssel hinein, man schaut von vorn in die leuchtende Höhlung
            float surf = -0.08 * R + 0.3 * R * (fbm3(float3(p.x, 0.0, p.z) / R * 1.6 + seed, 4) - 0.5);
            d *= smoothstep(surf + 0.12 * R, surf - 0.1 * R, p.y);
            float Rc = N7.w * (1.0 + 0.25 * (fbm3(pn * 2.5 + seed, 3) - 0.5));
            float xr = r / max(Rc, 1e-3);
            float wall = smoothstep(0.75, 1.05, xr);
            d = d * wall + 0.1 * (1.0 - wall) * (0.3 + 1.4 * fbm3(cw * 1.5, 4));     // Hohlraum: dünnes, verwirbeltes, ionisiertes Gas; Säulen formt die Photoverdampfung
        }
        // Protostern: Verdichtung im Zentrum, abgeplattete Scheibe, bipolare Jets mit Knoten, ausgehöhlte Kegel
        float pr = Met[LIFE + 25].w;
        if (pr > 0.0)
        {
            float rs = max(N7.w, 1e-3);
            float rho = length(p.xz), ay2 = abs(p.y);
            float hd = 0.08 * rho + 0.02 * rs;
            float disk = exp(-p.y * p.y / (hd * hd)) * smoothstep(rs * 1.2, rs * 0.2, rho) * 6.0 * pr;
            float cone = smoothstep(0.35, 0.15, rho / max(ay2, 1e-3)) * smoothstep(rs * 0.1, rs * 0.4, ay2);
            d = d * (1.0 - 0.9 * cone * pr) + disk + 0.8 * pr * exp(-r * r / (rs * rs * 0.6));
            float jw = 0.025 * R + 0.06 * ay2;
            float knots = 0.4 + 1.6 * pow(0.5 + 0.5 * sin(ay2 / R * 40.0 - Time * 0.4), 6.0);
            float jet = exp(-rho * rho / (jw * jw)) * smoothstep(R * 1.6, R * 0.2, ay2) * knots * pr;
            F.z = jet;
            F.x = d + 1.2 * jet;
            F.y = d * 0.4 + disk * 0.5;                                     // Hülle durchscheinend: Licht des Protosterns streut nach außen
        }
        else { F.x = d; F.y = d * 0.9; }
    }
    else if (shape == 5)
    {
        // Wolf-Rayet-Blase (NGC 6888, M1-67): dünne, klumpige Windschale, sichelförmig hell zur Bewegungsrichtung, innen weitere Bögen
        float Rt = R * (1.0 + 0.2 * asym * pn.y) * (1.0 + 0.1 * (fbm3(pn * 3.0 + seed, 3) - 0.5));
        float x = r / Rt;
        float sh = exp(-pow((x - 1.0) / max(th, 0.02), 2.0)) + 0.35 * exp(-pow((x - 0.78) / 0.05, 2.0)) + 0.2 * exp(-pow((x - 0.6) / 0.05, 2.0));
        float clump = 0.3 + 1.5 * nebRidge(cw * 2.4 + 3.0, 4) * nebRidge(cw * 0.9, 3) * fil;      // Filamente, keine Einzelklumpen
        float crescent = 1.0 + 1.2 * asym * saturate(pn.y);
        float3 wkn = worley(pn * 14.0 + seed + float3(0.0, 0.0, x * 3.0), 0.0);
        F.x = sh * clump * crescent * (0.6 + 0.8 * nebRidge(cw * 1.8, 4)) * (1.0 + 2.5 * smoothstep(0.18, 0.04, wkn.x));   // helle, dichte Knoten
        F.y = 0.08 * F.x;
        F.z = 0.3 * exp(-pow((x - 1.0) / 0.03, 2.0)) * crescent;             // Stoß am Außenrand: O III-Haut
    }
    else if (shape == 6)
    {
        // Kollaps zum Schwarzen Loch: kaum Auswurf, zwei schmale Jets mit Knoten, dünne, schwache Restschale
        float rho = length(p.xz), ay2 = abs(p.y);
        float jw = 0.02 * R + 0.035 * ay2;
        float knots = 0.5 + 1.5 * pow(0.5 + 0.5 * sin(ay2 / R * 25.0 - Time * 2.0), 4.0);
        float jet = exp(-rho * rho / (jw * jw)) * smoothstep(R * 1.4, R * 0.05, ay2) * knots;
        float shell = 0.15 * exp(-pow((r / R - 0.5) / 0.06, 2.0)) * (0.4 + 1.2 * fbm3(cw * 3.0, 3));
        F.x = jet * 1.5 + shell; F.z = saturate(jet * 2.0 + shell * 3.0); F.w = jet * 0.6;
    }
    else if (shape == 7)
    {
        // Paarinstabilität: riesige, dicke, fast runde Schale (Dutzende Sonnenmassen Auswurf), sanfte Finger, kein Überrest
        float fing = nebRidge(float3(pn * 4.0 + seed) + warp, 4);
        float Rs = R * (1.0 - 0.06 * fing) * (1.0 + 0.05 * (fbm3(pn * 2.0 + seed, 3) - 0.5));
        float x = r / Rs;
        float n = exp(-pow((x - 0.92) / 0.14, 2.0)) * (0.6 + 0.8 * fbm3(cw * 2.5, 4)) + 0.1 * smoothstep(1.0, 0.3, x);
        F.x = n; F.z = saturate(exp(-pow((x - 1.0) / 0.05, 2.0)) * 1.5 + 0.2 * n); F.y = 0.08 * n;
    }
    return max(F, 0.0);
}

float3 nebVoxel(uint3 id) { float B = Met[LIFE + 19].z; return ((float3(id) + 0.5) / NEB_N * 2.0 - 1.0) * B; }

[numthreads(8, 8, 4)]
void nebGenCS(uint3 id : SV_DispatchThreadID)
{
    if (any(id >= NEB_N)) return;
    NebFieldW[id] = nebFieldAt(nebVoxel(id));
}

// Licht vom Stern (Mitte) zu jeder Zelle: Photonenbilanz ∫ n² r² dr (Strömgren) → ionisiert, solange das Budget reicht;
// Staub schluckt Sternlicht (Reflexion), Ionisationsparameter U = Restfluss / (r² n) entscheidet O III gegenüber S II
[numthreads(8, 8, 4)]
void nebLightCS(uint3 id : SV_DispatchThreadID)
{
    if (any(id >= NEB_N)) return;
    float B = Met[LIFE + 19].z, Sq = Met[LIFE + 22].x;
    float3 p = nebVoxel(id);
    float3 src = Met[LIFE + 26].xyz;                                     // Lichtquelle (0 = Stern in der Mitte)
    // Nachbarsterne außerhalb sind ein ausgedehnter Haufen, kein Punkt: Quelle je Zelle etwas versetzt → weiche Schatten
    // (wie die 9 Lichtrichtungen im NebelLabor) statt haarfeiner Streifen
    if (dot(src, src) > 1e-6)
    {
        uint hs = id.x * 2654435761u ^ id.y * 2246822519u ^ id.z * 3266489917u;
        src += (float3(rnd(hs), rnd(hs ^ 0x9E37u), rnd(hs ^ 0x7F4Au)) - 0.5) * B * 0.35;
    }
    float r = length(p - src);
    const int M = 48;
    float dr = r / M, rec = 0.0, tau = 0.0;
    float jit = rnd(id.x * 73856093u ^ id.y * 19349663u ^ id.z * 83492791u);   // weicht harte Schattenspeichen auf
    [loop] for (int i = 0; i < M; ++i)
    {
        float3 q = lerp(src, p, (i + jit) / M);
        if (any(abs(q) > B)) continue;                                      // außerhalb des Würfels ist leerer Raum
        float4 F = NebField.SampleLevel(LinClamp, (q / B) * 0.5 + 0.5, 0);
        float rq = length(q - src);
        rec += F.x * F.x * rq * rq * dr;
        tau += F.y * dr * Met[LIFE + 22].w * 0.08;
    }
    float4 Fp = NebField.SampleLevel(LinClamp, (p / B) * 0.5 + 0.5, 0);
    float x = Sq > 0.0 ? 1.0 - smoothstep(0.8, 1.15, rec / Sq) : 0.0;
    float flux = max(Sq - rec, 0.0) / max(r * r, 1e-3);
    float U = min(flux / max(Fp.x, 1e-3), 6e4);
    NebLightW[id] = float4(x, exp(-tau), U, Sq > 0.0 ? rec / Sq : 1e4);              // w: verbrauchter Anteil des Budgets (für O III)
}

// Photoverdampfung (wie NebelLabor/nebel_feld.py, jetzt auf der GPU): Wo ionisierende Photonen absorbiert werden, verdampft
// Gas. Absorbierter Anteil des Strahls in dieser Zelle A = f_ein − f_aus (aus dem verbrauchten Budget C = rec/Sq des
// Lichtdurchgangs und dem Eigenverbrauch der Zelle). Dichte Kerne halten lange, beschatten das Gas dahinter → Säulen
// entstehen von selbst und zeigen zur Lichtquelle. Das abdampfende Gas leuchtet als Saum an der Front (Kanal z).
[numthreads(8, 8, 4)]
void nebErodeCS(uint3 id : SV_DispatchThreadID)
{
    if (any(id >= NEB_N)) return;
    float Sq = Met[LIFE + 22].x, eta = Met[LIFE + 27].y;
    if (Sq <= 0.0 || eta <= 0.0) return;
    float4 F = NebFieldW[id];
    float4 Lt = NebLight.Load(int4(id, 0));
    float B = Met[LIFE + 19].z;
    float3 p = nebVoxel(id), src = Met[LIFE + 26].xyz;
    float cell = 2.0 * B / NEB_N;
    float tauC = F.x * F.x * dot(p - src, p - src) * cell / Sq;           // Anteil des Budgets, den diese Zelle selbst verbraucht
    float C = Lt.w;
    float A = max(saturate(1.0 - (C - tauC)) - saturate(1.0 - C), 0.0);
    // abgedampftes Gas: strömt bei äußerer Beleuchtung weg (wenig bleibt), füllt bei einem Stern in der Mitte den Hohlraum
    // als heißes, ionisiertes Plasma, das selbst Photonen verbraucht → die Front bleibt beim Strömgren-Radius stehen
    float floorv = min(F.x, max(Met[LIFE + 27].z, 0.03));
    float n1 = max(F.x - eta * A, floorv);
    float k = F.x > 1e-5 ? n1 / F.x : 1.0;
    F.z = min(F.z * 0.88 + (F.x - n1) * 1.8, 1.0);                        // Abdampfgas an der Front: Hα und S II
    F.y *= k * k;                                                         // Staub im verdampften Gas zerstört bzw. mitgerissen
    F.x = n1;
    NebFieldW[id] = F;
}

// Planetenbahnen des Sonnensystems im selben Maßstab wie der Stern (Bahnebene y = 0): zeigen, wie groß er wirklich ist.
// L78: Merkur, Venus, Erde, Mars · L79: Jupiter, Saturn, Neptun, Deckkraft. Linienbreite ≈ konstant in Pixeln.
void lifeOrbits(float3 a, float3 b, inout float3 col, float trans)
{
    float4 O1 = Met[LIFE + 78], O2 = Met[LIFE + 79];
    if (O2.w <= 0.0 || (a.y > 0.0) == (b.y > 0.0)) return;               // Bahnebene in diesem Teilstück nicht gekreuzt
    float3 q = lerp(a, b, a.y / (a.y - b.y));
    float rho = length(q.xz);
    float w = max(0.0011 * length(q - CamPos.xyz), 1e-5);
    float r[7] = { O1.x, O1.y, O1.z, O1.w, O2.x, O2.y, O2.z };
    float3 s = 0;
    [unroll] for (int k = 0; k < 7; ++k)
    {
        float g = exp(-pow((rho - r[k]) / w, 2.0));
        s += g * (k == 2 ? float3(0.45, 0.85, 1.0) * 1.6 : float3(0.6, 0.65, 0.8));   // Erdbahn hervorgehoben
    }
    col += trans * s * O2.w * 0.4;
}

// Nachbarsterne an festen Orten im Raum (statt auf einer unendlich fernen Kugel): wenn die Kamera beim Wachsen des Sterns
// zurückfährt oder sich dreht, verschieben sie sich gegeneinander – man spürt Tiefe und Größe. Abstände 400 … 24 000 Einheiten.
float3 lifeNearStars(float3 d)
{
    float3 c = 0;
    [loop] for (uint k = 0; k < 48; ++k)
    {
        uint h = hash(k * 2654435761u + 977u);
        float ph = rnd(h) * 6.2831853, cz = rnd(h ^ 0x51u) * 2.0 - 1.0, sz = sqrt(1.0 - cz * cz);
        float dist = 400.0 * pow(60.0, rnd(h ^ 0xA7u));
        float3 v = float3(sz * cos(ph), cz, sz * sin(ph)) * dist - CamPos.xyz;
        float t = dot(v, d);
        if (t <= 0.0) continue;
        float ang = length(v - d * t) / t;
        float wang = 0.0016;
        if (ang > wang * 6.0) continue;
        float lum = 0.4 + 6.0 * pow(rnd(h ^ 0x3Cu), 6.0);                 // wenige helle, viele schwache
        float bright = lum * min(2.0e6 / (t * t), 40.0);                  // näher = heller
        float T = 3200.0 + 9000.0 * pow(rnd(h ^ 0x1Fu), 2.0);
        c += blackbody(T) * bright * (exp(-ang * ang / (wang * wang)) + 0.04 * exp(-ang / (wang * 3.0)));
    }
    return c;
}

// Eingebettete junge Sterne und der anstrahlende Haufen: helle Punkte mit weichem Hof (Licht am Staub gestreut)
void lifeNebStars(float3 a, float3 b, inout float3 col, float trans)
{
    float4 P = Met[LIFE + 29];
    uint n = (uint)(P.y + 0.5);
    if (n == 0 || Met[LIFE + 19].x < 0.5) return;
    float B = Met[LIFE + 19].z;
    float3 d = b - a; float Lg = length(d); d /= max(Lg, 1e-6);
    float wc = B * 0.0035, wh = B * 0.025;
    [loop] for (uint k = 0; k < n && k < 24; ++k)
    {
        float4 S = Met[LIFE + 30 + 2 * k];
        float T = Met[LIFE + 31 + 2 * k].x;
        float tc = dot(S.xyz - a, d);
        float b0 = length(a + d * tc - S.xyz);
        if (b0 > wh * 4.0) continue;
        float core = exp(-b0 * b0 / (wc * wc)) * gaussInt(tc, Lg, 1.0 / wc) / wc;
        float halo = exp(-b0 * b0 / (wh * wh)) * gaussInt(tc, Lg, 1.0 / wh) / wh;
        col += trans * blackbody(T) * S.w * (core * 2.5 + halo * 0.08);
    }
}

// Strömungsfeld: Curl eines Rausch-Potentials (divergenzfrei → wirbelt, ohne Gas zu erzeugen oder zu vernichten), dazu
// Ausströmen nach außen (planetarische Nebel, Überreste, Windblasen) bzw. Abdampfen von den Fronten zur Lichtquelle
// (Wolken, H-II). Länge ≈ 1; gezeichnet wird damit als Flow-Map (siehe lifeNebula).
float3 nebPot(float3 c) { return float3(fbm3(c, 3), fbm3(c + 31.7, 3), fbm3(c + 57.1, 3)); }
[numthreads(8, 8, 4)]
void nebFlowCS(uint3 id : SV_DispatchThreadID)
{
    if (any(id >= FLOW_N)) return;
    float B = Met[LIFE + 19].z, R = max(Met[LIFE + 20].x, 1e-3);
    uint shape = (uint)(Met[LIFE + 19].y + 0.5);
    float3 p = ((float3(id) + 0.5) / FLOW_N * 2.0 - 1.0) * B;
    float3 c = p / R * 1.4 + Met[LIFE + 21].x * 97.0;
    float h = 0.08;
    float3 dx = nebPot(c + float3(h, 0, 0)) - nebPot(c - float3(h, 0, 0));
    float3 dy = nebPot(c + float3(0, h, 0)) - nebPot(c - float3(0, h, 0));
    float3 dz = nebPot(c + float3(0, 0, h)) - nebPot(c - float3(0, 0, h));
    float3 curl = float3(dy.z - dz.y, dz.x - dx.z, dx.y - dy.x) / (2.0 * h);
    curl *= 1.0 / 2.5;                                                    // typische Länge ≈ 1
    float3 pn = p / max(length(p), 1e-3);
    float3 v = curl;
    if (shape == 1 || shape == 2 || shape == 5 || shape == 7) v += pn * 0.7;          // Ausströmen
    else if (shape == 6) v += float3(0.0, sign(p.y), 0.0) * 1.2;                      // Jets
    else
    {
        float3 src = Met[LIFE + 26].xyz;                                              // Abdampfen zur Lichtquelle
        v += normalize(src - p + 1e-3) * 0.6;
    }
    NebFlowW[id] = float4(v, 0.0);
}

// Raymarching durch den Würfel: Linienemission (gemeinsame Normierung!), Staub mit Rötung und gestreutem Sternlicht
void lifeNebula(float3 a, float3 b, uint seed, inout float3 col, inout float trans)
{
    float4 N0 = Met[LIFE + 19], N3 = Met[LIFE + 22], N4 = Met[LIFE + 23];
    if (N0.x < 0.5) return;
    float B = N0.z;
    float3 d = b - a;
    float3 ds3 = abs(d) > 1e-9 ? d : 1e-9;
    float3 t0v = (-B - a) / ds3, t1v = (B - a) / ds3;
    float3 tn = min(t0v, t1v), tf = max(t0v, t1v);
    float te = max(max(tn.x, tn.y), max(tn.z, 0.0)), tx = min(min(tf.x, tf.y), min(tf.z, 1.0));
    if (te >= tx) return;
    float L = length(d); float3 dn = d / max(L, 1e-6);
    float ds = 2.0 * B / NEB_N, sEnd = tx * L;                          // eine Zelle je Schritt
    int STEPS = min((int)ceil((tx - te) * L / ds), 400); float s = te * L + ds * rnd(seed);
    float3 Ts = blackbody(N3.y);
    float3 tauC = 0;                                                     // Rötung auf diesem Strahlstück (farbig)
    float gain = N3.z, dustK = N3.w;
    float st = ds;
    // Fließen (Flow-Map): Weg je Periode in Zellen (L27.w), zwei versetzte Phasen
    float flowA = Met[LIFE + 27].w * ds, fph1 = frac(Time * 0.08), fph2 = frac(Time * 0.08 + 0.5), fbl = abs(2.0 * fph1 - 1.0);
    [loop] for (int i = 0; i < STEPS && s < sEnd; ++i, s += st)
    {
        float3 p = a + dn * s;
        float3 uvw = (p / B) * 0.5 + 0.5;
        float4 F = NebField.SampleLevel(LinClamp, uvw, 0);
        st = ds;
        if (F.x + F.y + F.w < 1e-4) { st = ds * 3.0; continue; }            // leerer Raum: drei Zellen weiter
        if (flowA > 0.0)
        {
            // Flow-Map: das Feld wird entlang der Strömung verschoben, in zwei um eine halbe Periode versetzten Phasen,
            // die sich überblenden – so fließt der Nebel stetig, ohne sich mit der Zeit zu verzerren
            float3 fv = NebFlow.SampleLevel(LinClamp, uvw, 0).xyz * flowA;
            float4 Fa = NebField.SampleLevel(LinClamp, ((p - fv * (fph1 - 0.5)) / B) * 0.5 + 0.5, 0);
            float4 Fb = NebField.SampleLevel(LinClamp, ((p - fv * (fph2 - 0.5)) / B) * 0.5 + 0.5, 0);
            F = lerp(Fa, Fb, fbl);
        }
        float4 Lt = NebLight.SampleLevel(LinClamp, uvw, 0);
        float n = F.x, x = saturate(max(Lt.x, F.z * N4.y)), U = Lt.z;
        float em = n * min(n, 2.0);                                         // sehr dichte Klumpen: nur die Haut leuchtet, nicht n²
        // Linien: Hα (656 nm, tiefrot) + Hβ (486 nm, blau, Hα/2,86) → rosa; O III (501 nm, türkis) braucht harte Photonen
        // und viel Fluss (oder Stoß); S II (672 nm) am Rand der Ionisationsfront und in Stößen
        // Stoßfronten: schnelle Stöße leuchten in O III, langsame in Hα/S II – je Filament verschieden (wie im Cirrusnebel)
        float vmix = smoothstep(0.38, 0.62, fbm3(p / B * 5.0 + 3.1, 3));
        // O III: eigene Strömgren-Zone der harten Photonen (> 35 eV, Anteil N4.z) – scharf innen, außen nur noch Hα/N II
        float o3 = saturate((1.0 - smoothstep(0.8, 1.15, Lt.w / max(N4.z, 1e-4))) * step(1e-3, N4.z) + F.z * N4.y * vmix * 0.9);
        float s2 = saturate(x * (1.0 - x) * 4.0 + F.z * N4.y * (1.0 - vmix) * 0.9) * (1.0 - smoothstep(3.0, 40.0, U));
        float4 N6 = Met[LIFE + 25];
        float hR = lerp(1.0, N6.x, saturate(F.z * 2.0)), oR = lerp(1.0, N6.y * 1.6, saturate(F.z * 2.0));   // Zusammensetzung zählt nur im Stoß (Auswurf)
        // Linienstärken (gemeinsame Skala – nie einzeln normieren); dichte Kerne heller als dünnes Gas → massiver Eindruck
        float mass = Met[LIFE + 29].z;
        float dens = lerp(1.0, 0.55 + 0.9 * smoothstep(0.15, 1.3, n), saturate(mass));
        float Ha = x * hR * em * dens, O3 = x * o3 * 2.6 * oR * em * dens, S2 = s2 * 0.45 * em * dens;
        float3 E;
        uint pal = (uint)(Met[LIFE + 29].x + 0.5);
        if (pal == 1)      E = float3(S2 * 2.4 + Ha * 0.06, Ha * 0.8, O3 * 1.15);                         // Hubble SHO: Gold aus S II + Hα, Türkis aus Hα + O III
        else if (pal == 2) E = float3(Ha, O3 * 0.9 + Ha * 0.04, O3);                                       // HOO: Hα rot, O III türkis
        else if (pal == 3) E = Ha * float3(1.0, 0.72, 0.38) + O3 * float3(0.3, 0.5, 1.0) * 0.45 + S2 * float3(1.0, 0.55, 0.25) * 0.5;   // JWST: Paschen/Brackett gelb-orange
        else               E = float3(1.0, 0.05, 0.10) * Ha + float3(0.0, 0.22, 1.0) * Ha * 0.32 + float3(0.04, 1.0, 0.70) * O3 + float3(1.0, 0.02, 0.05) * S2;   // Echtfarben
        E += F.w * N4.x * float3(0.55, 0.68, 1.0) * 0.12;                // Synchrotron: bläulich-weißes Kontinuum
        // Staub: gestreutes Sternlicht (blau verstärkt, fällt mit dem Abstand), Extinktion nach Cardelli (Blau stärker);
        // „massiv“: dichtes Gas und Staub schatten stärker ab, beleuchtete Seiten streuen mehr
        float r = length(p);
        float3 scat = Ts * Lt.y * F.y * smoothstep(0.03, 0.35, F.y) * dustK * 0.07 * (1.0 + Met[LIFE + 27].x) * (1.0 + 0.6 * mass) * float3(0.75, 0.9, 1.2) / (1.0 + dot(p - Met[LIFE + 26].xyz, p - Met[LIFE + 26].xyz) / (B * B * 0.04));
        float3 k = float3(0.72, 1.0, 1.38) * F.y * dustK * 0.06 * (1.0 + 0.7 * mass) + 0.004 * n * min(dustK, 1.0);   // ionisiertes Gas fast durchsichtig; je Länge wie der Staub skaliert
        if (pal == 3)
        {
            // Infrarot: warmer Staub leuchtet selbst (orange-braun, heller wo er beleuchtet ist), Staub ist fast durchsichtig
            E += float3(1.0, 0.42, 0.12) * F.y * dustK * (0.25 + 0.75 * Lt.y) * 0.05 / max(gain, 1e-5) * gain;
            scat *= 0.15; k *= 0.3;
        }
        // Supernova-Trümmer: am Anfang ein heißer, dichter Feuerball (Schwarzkörper), der abkühlt – leuchtet in den Filamenten
        float4 L28 = Met[LIFE + 28];
        float3 hotD = L28.w > 0.0 ? blackbody(L28.z) * F.x * L28.w : 0.0;
        col += trans * exp(-tauC) * (E * gain + scat + hotD) * ds;
        tauC += k * ds;
        trans *= exp(-dot(k, float3(0.3, 0.4, 0.3)) * ds);
        if (trans < 0.01) return;
    }
}

// Inneres (Schnittfläche): Schale nach Radius, brennende Schalen glühen
float3 lifeInterior(float3 p, float R)
{
    float4 L1 = Met[LIFE + 1], L2 = Met[LIFE + 2];
    float f = length(p) / R;
    uint ns = (uint)L2.x;
    float3 col = 0.05; float prevR = 0.0; bool burn = false; float rIn = 0.0, rOut = 1.0;
    [loop] for (uint k = 0; k < ns && k < 8; ++k)
    {
        float4 S = Met[LIFE + 3 + k];
        float ro = abs(S.x);
        if (f <= ro) { col = S.yzw; burn = S.x < 0.0; rIn = prevR; rOut = ro; break; }
        prevR = ro;
    }
    float3 ps = lifeStarFrame(p) / R;
    // glühendes Plasma: Farbe des Elements, gemischt mit der Glut nach Temperatur (innen weißgelb, außen rot)
    float3 dirp = ps / max(f, 1e-4);
    float conv = fbm3(dirp * 7.0 + float3(0.0, 0.0, f * 30.0 - L1.x * 0.15), 4);      // radial aufsteigende Fahnen
    float swirl = fbm3(ps * 14.0 + L1.x * 0.03, 3);
    // Elementfarbe trägt das Bild (man soll H, He, C, O, Ne, Si, Fe unterscheiden), Hitze macht sie innen heller;
    // ein Hauch Glut nach Temperatur hält es lebendig
    float3 glow = blackbody(2800.0 + 11000.0 * (1.0 - f) * (1.0 - f)) * (0.25 + 1.6 * exp(-f * 3.0));
    float heat = exp(-f * 2.2);
    float3 c = (col * col * (0.5 + 1.1 * heat) + glow * 0.12) * (0.55 + 0.75 * conv * conv + 0.2 * swirl) * 0.7;
    if (burn)
    {
        float pulse = 0.75 + 0.25 * sin(L1.x * 3.0 + f * 20.0);
        float edge = exp(-pow((f - rOut) / max(0.012, (rOut - rIn) * 0.25), 2.0));
        c += float3(1.0, 0.62, 0.25) * (0.22 + 2.2 * edge) * pulse * (0.7 + 0.6 * conv);
    }
    c *= 0.6 + 0.4 * smoothstep(0.0, 0.006, abs(f - prevR));
    return c * L2.y * 0.9;
}

float lifeHit(float3 a, float3 b, out float3 L)
{
    L = 0;
    float4 L0 = Met[LIFE], L1 = Met[LIFE + 1];
    float R = L0.x * (1.0 + L1.z);
    if (R <= 0.0) return 2.0;
    float t0, t1;
    if (!segSphere(a, b, float3(0, 0, 0), R, t0, t1)) return 2.0;
    float3 dir = normalize(b - a);
    bool cut = L1.w > 0.5 && Met[LIFE + 2].x > 0.5;
    float3 cn = Met[LIFE + 11].xyz;
    float3 pe = lerp(a, b, t0);
    bool outside = dot(a, a) > R * R;
    if (!cut || dot(pe, cn) <= 0.0)
    {
        if (!outside) return 2.0;
        L = lifeSurface(pe, dir);
        return t0;
    }
    float da = dot(a, cn), db = dot(b, cn);
    if (da > 0.0 && db <= 0.0)
    {
        float tp = da / (da - db);
        if (tp >= t0 && tp <= t1) { L = lifeInterior(lerp(a, b, tp), R); return tp; }
    }
    return 2.0;
}

// Leuchtende Hüllen: Korona (mit Strahlen), Chromosphäre (dünne, ausgefranste rote Haut mit Spikulen), Lichtblitz,
// Strahlkegel; abgetastet: Protuberanzen (Plasmabögen über aktiven Regionen) und Magnetfeldlinien (Magnetar)
void lifeGlow(float3 a, float3 b, uint seed, inout float3 col, float trans)
{
    float4 L0 = Met[LIFE], L1 = Met[LIFE + 1], L12 = Met[LIFE + 12], L13 = Met[LIFE + 13], L14 = Met[LIFE + 14];
    float3 d = b - a; float Lg = length(d); d /= max(Lg, 1e-6);
    float tc = dot(-a, d);
    float3 cp = a + d * clamp(tc, 0.0, Lg);
    float b0 = length(a + d * tc), R = L0.x;
    if (L12.x > 0.0 && R > 0.0)
    {
        float bb = max(b0, R);
        float mu = b0 < R ? sqrt(max(1.0 - b0 * b0 / (R * R), 1e-6)) : 0.0;
        float3 u = lifeStarFrame(cp / max(length(cp), 1e-4));
        float H = L12.y * R;
        if (bb - R < 10.0 * H)
        {
            float column = exp(-(bb - R) / H) * gaussInt(tc, Lg, rsqrt(2.0 * bb * H));
            if (b0 < R) column = min(column, H / mu);
            float str = gas2(u * 0.45 + 0.5 + length(cp) / R * 0.03);
            col += trans * blackbody(L0.y * 1.1) * L12.x * column / R * (0.35 + 1.4 * str * str);
        }
        // Chromosphäre: sehr dünn, mit Spikulen (Höhe schwankt fein über die Oberfläche) – macht den Rand weich und lebendig
        float Hc = 0.018 * R;
        if (bb - R < 12.0 * Hc)
        {
            float spic = vnoise3(u * 160.0 + L1.x * 0.2) * 0.6 + vnoise3(u * 45.0 - L1.x * 0.05) * 0.4;
            float Hs = Hc * (0.6 + 2.2 * spic * spic);
            float column = exp(-(bb - R) / Hs) * gaussInt(tc, Lg, rsqrt(2.0 * bb * Hs));
            if (b0 < R) column = min(column, Hs / mu) * 0.3;
            float3 chromCol = lerp(blackbody(L0.y * 1.15), float3(1.0, 0.35, 0.3), L0.y < 9000.0 ? 0.45 : 0.1);
            col += trans * chromCol * L12.x * 9.0 * column / R * (0.4 + spic);
        }
    }
    // Schockwelle der Supernova: dünne, heiße Schale vor den Trümmern – randhell (am Rand sieht man sie der Länge nach)
    float4 L28 = Met[LIFE + 28];
    if (L28.y > 0.0)
    {
        float Rsh = L28.x, s0, s1;
        if (segSphere(a, b, float3(0, 0, 0), Rsh, s0, s1))
        {
            float2 tt = float2(dot(a, a) > Rsh * Rsh ? s0 : 2.0, dot(b, b) > Rsh * Rsh ? s1 : 2.0);
            [unroll] for (int k = 0; k < 2; ++k)
            {
                if (tt[k] > 1.0) continue;
                float3 pp = lerp(a, b, tt[k]);
                float mu = abs(dot(normalize(pp), d));
                float3 u = lifeStarFrame(normalize(pp));
                // nur fleckig sichtbar, wo der Stoß auf dichteres Gas trifft
                float tex = pow(saturate(fbm3(u * 7.0 + L1.x * 0.08, 4) * 1.5 - 0.35), 2.5) * 2.5;
                col += trans * blackbody(40000.0) * L28.y * tex * 0.012 / max(mu, 0.15);
            }
        }
    }
    if (L13.x > 0.0)
    {
        float r = L13.y;
        float g = exp(-b0 * b0 / (r * r)) * gaussInt(tc, Lg, 1.0 / r);
        col += trans * blackbody(L13.z) * L13.x * g / r;
    }
    if (L14.x > 0.0 && R > 0.0)
    {
        float al = L14.y, ph = L14.z;
        float3 m = float3(sin(al) * cos(ph), cos(al), sin(al) * sin(ph));
        uint ns = 6; float3 s = 0;
        for (uint k = 0; k < ns; ++k)
        {
            float3 p = lerp(a, b, (k + 0.5) / ns);
            float r = length(p);
            if (r < R * 1.2) continue;
            float c = abs(dot(p / r, m));
            float beam = exp(-(1.0 - c) / 0.012) * exp(-r / (R * 40.0));
            float tn = gas2(p / R * 0.02 + 0.5);
            s += beam * (0.4 + 1.6 * tn) * float3(0.55, 0.75, 1.0);
        }
        col += trans * s * (Lg / ns) * L14.x / R;
    }
    float prom = L13.w, field = L14.w;
    if (R > 0.0 && (prom > 0.0 || field > 0.0))
    {
        float rOut = R * (field > 0.0 ? 7.0 : 1.4), t0, t1;
        if (segSphere(a, b, float3(0, 0, 0), rOut, t0, t1))
        {
            // feste Schrittweite im Raum (pro Teilstück nur so viele Proben wie seine Länge braucht – sonst ~100× zu viel)
            float dsP = R * (field > 0.0 ? 0.12 : 0.035);
            uint NS = (uint)clamp(ceil((t1 - t0) * Lg / dsP), 1.0, 22.0);
            float j = rnd(seed ^ 0x7F4A7C15u);
            float3 sum = 0;
            float al = L14.y, ph = L14.z * 0.15;
            float3 m = float3(sin(al) * cos(ph), cos(al), sin(al) * sin(ph));
            float3 e1 = normalize(cross(m, float3(0.0, 0.0, 1.0))), e2 = cross(m, e1);
            [loop] for (uint k = 0; k < NS; ++k)
            {
                float3 p = lerp(a, b, t0 + (t1 - t0) * (k + j) / NS);
                float r = length(p);
                if (r < R) continue;
                if (prom > 0.0)
                {
                    float3 ps = lifeStarFrame(p);
                    [unroll] for (uint l = 0; l < 6; ++l)
                    {
                        float ph2 = L1.x * 0.015 + l * 0.37;
                        uint hl = hash(l * 7919u + (uint)(int)floor(ph2) * 104729u + 5u);
                        float lat = (rnd(hl) * 2.0 - 1.0) * 0.5, lon = rnd(hl ^ 1u) * 6.2831853;
                        float3 c = float3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon));
                        float3 tt = normalize(cross(c, float3(0, 1, 0)));
                        float an = rnd(hl ^ 2u) * PI;
                        tt = tt * cos(an) + cross(c, tt) * sin(an);
                        float3 bq = cross(c, tt);
                        float rl = R * (0.05 + 0.14 * rnd(hl ^ 3u));
                        float3 qv = ps - R * c;
                        float x = dot(qv, tt), y = dot(qv, c), z = dot(qv, bq);
                        if (y < -0.01 * R) continue;
                        float rr = sqrt(x * x + y * y), w = rl * (0.10 + 0.08 * rnd(hl ^ 4u));
                        float dist2 = (rr - rl) * (rr - rl) + z * z;
                        if (dist2 > 9.0 * w * w) continue;
                        float life = sin(frac(ph2) * PI);
                        float strand = 0.3 + 1.4 * vnoise3(ps / R * 70.0 + l * 13.0 + L1.x * 0.05);
                        sum += float3(1.0, 0.38, 0.28) * exp(-dist2 / (w * w)) * life * strand * (6.0 / max(w / R, 0.004)) * 0.002;
                    }
                }
                if (field > 0.0)
                {
                    // Dipolfeld: Feldlinien r = L·sin²θ; feine, leuchtende Fäden in vielen Ebenen um die Magnetachse
                    float cth = dot(p / r, m), s2 = max(1.0 - cth * cth, 1e-3);
                    float Ls = r / (R * s2);
                    if (Ls < 9.0)
                    {
                        float psi = atan2(dot(p, e2), dot(p, e1));
                        float lines = pow(0.5 + 0.5 * cos(psi * 28.0 + 5.0 * vnoise3(float3(Ls * 0.7, psi * 2.0, 3.0))), 24.0);
                        float shells = pow(0.5 + 0.5 * cos(log2(Ls) * 11.0 + psi * 3.0), 8.0);
                        float fil = 0.6 + 0.8 * vnoise3(p / R * 9.0 + L1.x * 0.3);
                        float fade = exp(-(r / R - 1.0) / 1.8) * smoothstep(9.0, 4.0, Ls);
                        sum += float3(0.3, 0.55, 1.0) * (lines * shells * 4.0 * fil + 0.06) * fade * field;
                    }
                }
            }
            col += trans * sum * ((t1 - t0) * Lg / NS) / R;
        }
    }
}

// Molekülwolke als sternbildendes Nebelgebiet (Vorgehen nach Samuel Krugs Nebel-Shader für Blender):
//  • Dichte: zwei Rauschgrößen → Rampe → × hoher Faktor + etwas Grunddichte; dazu drei Staubsäulen
//  • Verdrillung um (1,1,1) mit Winkel 0,1/(r+0,01) und Stauchung zur Mitte (r^0,5) → wirbelnde, organische Formen
//  • Kugelform mit weich auslaufenden Rändern
//  • Licht: je Abtastpunkt ein Lichtstrahl zur Lichtquelle mit Schattenschritten, dicht beim Punkt und grob in der Ferne
//    (Anteil des Schritts i: ((i+1)/N)^n − (i/N)^n), mit Zufallsversatz; Durchlässigkeit 0,5^Extinktion, farbig
//    (Blau wird stärker geschluckt → rötliches Inneres)
//  • Lichtquellen: Zentrum (der entstehende Protostern), eingebettete junge Sterne (Voronoi-Zellen, Zellgrenzen durch
//    Zufall verwischt) und ein ferner Sternhaufen außerhalb, der die Säulen anstrahlt – je Abtastpunkt zufällig eine,
//    gewichtet (das Mittel über die Bilder ergibt alle zusammen)
float3 nebTwist(float3 q)
{
    float r = length(q);
    float ang = 0.1 / (r + 0.01) * 0.35;
    float3 k = float3(0.57735, 0.57735, 0.57735);
    float c = cos(ang), s = sin(ang);
    q = q * c + cross(k, q) * s + k * dot(k, q) * (1.0 - c);                 // Drehung (Rodrigues)
    return q;
}

float pillarDist(float3 q, int k, bool fine)
{
    float3 b = float3(0.08 * (k - 1), -0.95, -0.5 + 0.47 * k);
    float3 ax = normalize(float3(0.06 * k - 0.05, 1.0, 0.12 - 0.1 * k));
    float l = k == 1 ? 1.25 : k == 0 ? 1.0 : 0.75;
    float u = clamp(dot(q - b, ax) / l, 0.0, 1.0);
    float r = (0.13 + 0.02 * k) * (1.0 - 0.5 * u) * (u > 0.92 ? 1.25 : 1.0);
    float dist = length(q - b - ax * u * l);
    dist += (fbm3(q * 5.0 + k * 7.0, fine ? 4 : 2) - 0.5) * r * 1.4;
    if (fine) dist += (fbm3(q * 17.0 + k, 3) - 0.5) * r * 0.5;
    return smoothstep(r, r * 0.35, dist);
}

// Dichte; fine = false: billige Fassung für die Schattenschritte. Feine, zerfaserte Staubschleier: verwirbeltes
// Rauschen in zwei Größen, dazu Grate (Fasern) – mit hoher Potenz, damit dichte Fetzen neben fast leerem Raum liegen
float cloudDens(float3 q, float s, bool fine)
{
    float r = length(q);
    float3 tq = nebTwist(q);
    float n1 = fbm3(tq * 4.0 + 3.0, fine ? 5 : 3);
    float3 w = tq * 13.0 + (n1 - 0.5) * 5.0;
    float n2 = fbm3(w, fine ? 4 : 2);
    float d = 0.55 * n1 + 0.45 * n2;
    if (fine)
    {
        float rid = 1.0 - abs(2.0 * fbm3(w * 2.7 + 11.0, 3) - 1.0);
        float rid2 = 1.0 - abs(2.0 * fbm3(w * 6.5 + 23.0, 2) - 1.0);
        d += 0.2 * (rid * rid * rid - 0.3) + 0.08 * (rid2 * rid2 - 0.5);
    }
    d = pow(smoothstep(0.5, 0.85, d), 2.0) * 6.0 + 0.002;
    d *= pow(saturate(1.0 - smoothstep(0.6, 1.0, r)), 1.5);                // Kugel, weiche Ränder
    d *= 1.0 - smoothstep(0.55, 0.95, s);
    float rc = 0.4 * (1.0 - 0.8 * s);
    d += exp(-r * r / (rc * rc)) * smoothstep(0.45, 1.0, s) * 3.0 * (0.6 + 0.6 * n1);   // kollabierender Kern
    return d;
}

// die zwei nächsten eingebetteten Sterne (Voronoi): Ort und Helligkeit (0 = keiner)
void nebStars(float3 q, out float4 s1, out float4 s2)
{
    const float cell = 0.2;
    float3 gi = floor(q / cell);
    float b1 = 1e9, b2 = 1e9; s1 = 0; s2 = 0;
    [unroll] for (int z = -1; z <= 1; ++z)
    [unroll] for (int y = -1; y <= 1; ++y)
    [unroll] for (int x = -1; x <= 1; ++x)
    {
        int3 c = (int3)(gi + float3(x, y, z));
        uint h = hash((uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ (uint)c.z * 83492791u ^ 0x5A17u);
        float3 fp = (float3(c) + 0.2 + 0.6 * float3(rnd(h), rnd(h ^ 1u), rnd(h ^ 2u))) * cell;
        float br = rnd(h ^ 3u) < 0.35 ? 0.08 + pow(rnd(h ^ 4u), 5.0) * 6.0 : 0.0;
        if (length(fp) > 0.85 || br <= 0.0) continue;
        float dd = dot(fp - q, fp - q);
        if (dd < b1) { b2 = b1; s2 = s1; b1 = dd; s1 = float4(fp, br); }
        else if (dd < b2) { b2 = dd; s2 = float4(fp, br); }
    }
}

// nächster eingebetteter Stern (Voronoi): Ort und Helligkeit (0 = Zelle ohne Stern)
float4 nebStar(float3 q, uint seed)
{
    const float cell = 0.3;
    float3 g = q / cell + (float3(rnd(seed), rnd(seed ^ 0x9E37u), rnd(seed ^ 0x7F4Au)) - 0.5) * 0.12;   // Grenzen verwischt
    float3 gi = floor(g);
    float best = 1e9; float4 res = 0;
    [unroll] for (int z = -1; z <= 1; ++z)
    [unroll] for (int y = -1; y <= 1; ++y)
    [unroll] for (int x = -1; x <= 1; ++x)
    {
        int3 c = (int3)(gi + float3(x, y, z));
        uint h = hash((uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ (uint)c.z * 83492791u ^ 0x5A17u);
        float3 fp = (float3(c) + 0.2 + 0.6 * float3(rnd(h), rnd(h ^ 1u), rnd(h ^ 2u))) * cell;
        float br = rnd(h ^ 3u) < 0.5 ? 0.3 + pow(rnd(h ^ 4u), 3.0) * 4.0 : 0.0;
        if (length(fp) > 0.85) br = 0.0;
        float dd = dot(fp - q, fp - q);
        if (br > 0.0 && dd < best) { best = dd; res = float4(fp, br); }
    }
    return res;
}

float3 nebStarColor(float3 fp)
{
    uint h = hash(asuint(fp.x * 131.0) ^ asuint(fp.z * 71.0));
    return blackbody(4500.0 + 18000.0 * pow(rnd(h), 2.0));
}

// Licht einer Punktquelle an q: Schattenschritte (dicht beim Punkt, grob zur Quelle, Zufallsversatz), farbige
// Extinktion 0,5^τ, Abfall 1/d²
float3 nebLight(float3 q, float3 lp, float s, float jit)
{
    const int NS = 6; const float NP = 3.5;
    float3 v = lp - q; float len = length(v);
    float ext = 0.0, acc = 0.0;
    [unroll] for (int k = 0; k < NS; ++k)
    {
        float f0 = pow((k + jit) / NS, NP), f1 = pow(min(k + 1.0 + jit, NS) / NS, NP), fr = f1 - f0;
        acc += fr;
        ext += cloudDens(q + v * acc, s, false) * fr * len;
    }
    return pow(0.5, ext * float3(0.55, 0.78, 1.0) * 30.0) / (len * len + 0.0004);
}

void lifeCloud(float3 a, float3 b, uint seed, inout float3 col, inout float trans)
{
    float B = StarBoxSize.x * 0.5;
    float s = Met[LIFE].w;
    float3 d = b - a;
    float3 dsafe = abs(d) > 1e-9 ? d : 1e-9;
    float3 t0v = (-B - a) / dsafe, t1v = (B - a) / dsafe;
    float3 tn = min(t0v, t1v), tf = max(t0v, t1v);
    float te = max(max(tn.x, tn.y), max(tn.z, 0.0)), tx = min(min(tf.x, tf.y), min(tf.z, 1.0));
    if (te >= tx) return;
    float L = length(d); float3 dn = d / max(L, 1e-6);
    float4 C = Met[LIFE + 15];                                           // Zusammensetzung: Staub, Ionisation, –, Farbton
    float stp = B * 0.0075, t = te * L + stp * rnd(seed), tEnd = tx * L;
    [loop] for (int it = 0; it < 420 && t < tEnd; ++it)
    {
        float3 p = a + dn * t;
        float3 q = p / B;
        uint hs = hash(seed + it * 7919u);
        // die zwei nächsten eingebetteten Sterne; ihr Licht läuft vor der Zellgrenze sanft aus (keine harten Kanten)
        float4 st, st2; nebStars(q, st, st2);
        float sd = length(st.xyz - q);
        if (st.w > 0.0)
        {
            float3 sc = nebStarColor(st.xyz);
            col += trans * sc * st.w * (exp(-sd * sd / 6e-6) * 40.0 + exp(-sd * sd / 3e-4) * 0.6) * stp / B * 40.0 * (1.0 - 0.7 * s);
        }
        float rho = cloudDens(q, s, true);
        if (rho > 0.006)
        {
            float jit = rnd(hs ^ 0x51ED270Bu);
            float3 light = 0;
            [unroll] for (int ks = 0; ks < 2; ++ks)
            {
                float4 sk = ks == 0 ? st : st2;
                if (sk.w <= 0.0) continue;
                float dk = length(sk.xyz - q);
                float win = 1.0 - smoothstep(0.05, 0.14, dk);
                if (win > 0.0) light += nebStarColor(sk.xyz) * sk.w * 0.0025 * win * nebLight(q, sk.xyz, s, jit);
            }
            if (s > 0.25) light += blackbody(2500.0 + 3000.0 * s) * (s * s) * 0.012 * nebLight(q, 0.0, s, jit);
            // Staub: angestrahlt warm-braun bis weiß, im Licht heißer Sterne bläulich; schwacher violetter Dunst
            // Zusammensetzung nach dem Stern: viele Metalle → viel Staub (braun, streut warm); schwere, heiße Sterne
            // ionisieren das Gas um sich → Emission von Wasserstoff (H-α, rosarot) und Sauerstoff (O III, türkis)
            float m = length(light);
            float3 dust = lerp(float3(0.55, 0.55, 0.62), float3(0.66, 0.42, 0.30), C.x);
            float ionz = C.y * saturate(m * 1.5) * (1.0 - 0.6 * C.x * saturate(rho));
            float3 emi = lerp(float3(1.0, 0.25, 0.42), float3(0.2, 0.85, 0.9), saturate(m * 0.4 - 0.1 + 0.3 * C.w));
            float3 S = dust * light * lerp(0.5, 2.2, saturate(m * 0.6)) * (0.4 + 0.8 * C.x)
                     + emi * light * ionz * 1.4
                     + lerp(float3(0.13, 0.10, 0.22), float3(0.22, 0.08, 0.14), C.y) * 0.03;
            // schwaches Umgebungslicht (ferne Sterne der Galaxie): die Staubstruktur bleibt auch im Dunkeln sichtbar,
            // dünne Ränder leuchten heller als dichte Kerne (Selbstabschattung angenähert)
            float3 Lb = normalize(float3(-0.4, 0.75, -0.5));
            float amb = 0.035 * exp(-cloudDens(q + Lb * 0.03, s, false) * 3.5) * (0.4 + fbm3(q * 30.0, 2));
            S += dust * amb;
            float core = exp(-dot(q, q) / 0.015) * smoothstep(0.45, 1.0, s);
            S += blackbody(1500.0 + 3500.0 * s) * core * 3.0;
            float dtau = rho * 22.0 * stp / B;
            float e = 1.0 - exp(-dtau);
            col += trans * S * e;
            trans *= 1.0 - e;
            if (trans < 0.01) return;
        }
        t += stp;
    }
}

// Teilchen-Volumen (Particles.hlsl, LIFE): Säulen-Wolke, Protosternscheibe mit Jets, planetarischer Nebel, Supernova-Rest.
// Dichte in StarTex.x, Temperatur in .y, Farbschlüssel in .z
void lifeVolume(float3 a, float3 b, uint seed, inout float3 col, inout float trans)
{
    float3 bmin = StarBoxMin.xyz, ext = StarBoxSize.xyz;
    float3 d = b - a;
    float3 dsafe = abs(d) > 1e-9 ? d : 1e-9;
    float3 t0v = (bmin - a) / dsafe, t1v = (bmin + ext - a) / dsafe;
    float3 tn = min(t0v, t1v), tf = max(t0v, t1v);
    float te = max(max(tn.x, tn.y), max(tn.z, 0.0)), tx = min(min(tf.x, tf.y), min(tf.z, 1.0));
    if (te >= tx) return;
    float L = length(d); float3 dn = d / max(L, 1e-6);
    float3 dims = float3(StarDims.xyz);
    float3 vox = ext / dims;
    float vmin = min(vox.x, min(vox.y, vox.z));
    uint3 nb = (StarDims.xyz + 7) / 8;
    float4 L15 = Met[LIFE + 15];
    uint scheme = (uint)(L15.z + 0.5);
    float sz = ext.x * 0.5;                                               // Größe des Volumens (für Muster und Licht)
    float3 Ld = normalize(float3(0.8, 0.55, 0.25));                       // Licht der jungen Nachbarsterne (Säulen)
    float t = te * L + vmin * rnd(seed), tEnd = tx * L;
    [loop] for (int it = 0; it < 320 && t < tEnd; ++it)
    {
        float3 p = a + dn * t;
        float3 g = (p - bmin) / vox;
        uint3 bi = min((uint3)max(g / 8.0, 0.0), nb - 1);
        if (StarBricks[(bi.z * nb.y + bi.y) * nb.x + bi.x] == 0)
        {
            float3 lo = bmin + float3(bi) * 8.0 * vox, hi = lo + 8.0 * vox;
            float3 bound = lerp(lo, hi, step(0.0, dn));
            float3 ex = (bound - p) / (abs(dn) > 1e-7 ? dn : 1e-7);
            t += max(min(ex.x, min(ex.y, ex.z)), 0.0) + 0.05 * vmin;
            continue;
        }
        float3 uv = g / float3(256.0, 96.0, 256.0);
        float4 v = StarTex.SampleLevel(LinClamp, uv, 0);
        float stp = vmin * 0.75;
        float rho = v.x * 0.12;
        if (rho > 1e-4)
        {
            float3 pq = p / sz;
            float fib = gas2(pq * 1.4 + 0.5) * 0.6 + gas2(pq * 4.2 + 0.5) * 0.4;
            float3 S; float kap = L15.y, k = v.z;
            if (scheme == 0 || scheme == 3)
            {
                // Staub: Gradient der Dichte = Flächennormale → angestrahlte Ränder leuchten (wie bei den „Säulen der Schöpfung“)
                float3 du = 1.5 / float3(256.0, 96.0, 256.0);
                float3 gr = float3(StarTex.SampleLevel(LinClamp, uv + float3(du.x, 0, 0), 0).x - v.x,
                                   StarTex.SampleLevel(LinClamp, uv + float3(0, du.y, 0), 0).x - v.x,
                                   StarTex.SampleLevel(LinClamp, uv + float3(0, 0, du.z), 0).x - v.x);
                float3 nrm = -gr / max(length(gr), 1e-6);
                if (scheme == 0)
                {
                    float lit = saturate(dot(nrm, Ld) * 1.4 - 0.1) * (0.4 + fib);
                    float3 dust = float3(0.32, 0.2, 0.14) * 0.08;
                    float3 rim = float3(1.0, 0.72, 0.42) * lit * lit * 0.7;
                    float3 haze = float3(0.12, 0.4, 0.5) * saturate(0.5 - rho * 4.0) * 0.5;      // ionisiertes Gas (O III, blaugrün)
                    float heat = saturate((v.y - 800.0) / 3000.0);
                    S = dust + rim + haze + blackbody(max(v.y, 1000.0)) * heat * 2.5;
                    kap *= 0.5 + 1.2 * fib;
                }
                else
                {
                    // Protostern: Scheibe (Schlüssel 0) dunkel mit angestrahlter Innenseite, Hülle (0,5) rötlich, Jets (1) bläulich
                    float r = length(p.xz);
                    float3 toStar = -normalize(p);
                    // Oberflächen der Scheibe streuen das Sternlicht (hell), die dichte Mittelebene schluckt es → dunkles Staubband
                    float lit = exp(-length(p) / (sz * 0.14)) * (0.5 + 0.5 * saturate(dot(nrm, toStar) + 0.5));
                    float3 dustS = float3(1.0, 0.62, 0.36) * lit * 1.6 * (0.5 + fib) + float3(0.35, 0.15, 0.1) * 0.03;
                    float3 jetS = lerp(float3(0.5, 0.65, 1.0), float3(1.0, 0.95, 0.9), saturate(1.0 - abs(p.y) / (sz * 0.3))) * (0.4 + 1.6 * fib) * 0.3;
                    S = lerp(dustS, jetS, smoothstep(0.6, 0.95, k));
                    kap *= lerp(1.0, 0.05, smoothstep(0.6, 0.95, k));
                }
            }
            else if (scheme == 1)
            {
                // planetarischer Nebel (Farben wie Hubble-Bilder des Helixnebels): innen blau, dann weißlich, außen orange-rot
                float3 inner = float3(0.2, 0.4, 1.0), mid = float3(1.0, 0.72, 0.42), outer = float3(1.0, 0.36, 0.08);
                S = (k < 0.5 ? lerp(inner, mid, k * 2.0) : lerp(mid, outer, k * 2.0 - 2.0 * 0.5)) * (0.15 + 2.4 * fib * fib);
            }
            else
            {
                // Supernova-Überrest (wie Kepler, Cas A): außen dünne, bläulich-violette Stoßfront (Synchrotron im Röntgenlicht),
                // innen Klumpen und Filamente verschiedener Elemente – Fe rot, Si/S gold, O grün, Ar/Ca türkis; heißes Inneres rosa
                float3 el = k > 0.92 ? float3(0.3, 0.42, 1.0)
                          : k < 0.2 ? float3(1.0, 0.22, 0.14) : k < 0.45 ? float3(1.0, 0.68, 0.18) : k < 0.7 ? float3(0.35, 1.0, 0.45) : float3(0.2, 0.85, 0.95);
                float pink = saturate(1.0 - k * 1.6) * 0.0;
                float fil = pow(saturate(fib * 1.5 - 0.25), 3.0);
                S = el * (0.03 + 4.0 * fil) * (k > 0.92 ? 1.4 : 1.0) + float3(1.0, 0.3, 0.9) * pink
                  + blackbody(max(v.y, 1000.0)) * saturate((v.y - 4000.0) / 12000.0) * 3.0;
            }
            if (scheme == 1 || scheme == 2)
            {
                // Schattenschritte zum Zentralstern: dichte Knoten schatten das Gas dahinter ab (radiale Schattenstrahlen),
                // die Leuchtkraft nimmt nach außen ab (Teilen durch den Abstand) – plastische Tiefe statt flacher Wolke
                float od = 0.0;
                [unroll] for (int j = 1; j <= 6; ++j)
                {
                    float3 pj = p * (1.0 - j / 7.0);
                    od += StarTex.SampleLevel(LinClamp, ((pj - bmin) / vox) / float3(256.0, 96.0, 256.0), 0).x;
                }
                float rr = length(p) / sz;
                float ion = exp(-od * 0.12 * length(p) / 7.0 * (scheme == 1 ? 2.2 : 1.2)) / (0.25 + 2.5 * rr * rr);
                S *= 0.25 + 1.6 * ion;
            }
            if (scheme == 1 || scheme == 2)
            {
                // Licht vom Zentralstern bzw. Überrest: Lichtweg mit Schattenschritten (dicht beim Punkt, grob zur Mitte,
                // Zufallsversatz), farbige Extinktion 0,5^τ, Abfall mit dem Abstandsquadrat – dichte Knoten werfen
                // radiale Schattenstrahlen nach außen, das Gas bekommt Tiefe
                const int NS = 6; const float NP = 3.5;
                float jit = rnd(seed ^ (uint)it * 0x9E3779B9u);
                float od = 0.0, acc = 0.0, len = length(p);
                [unroll] for (int j = 0; j < NS; ++j)
                {
                    float f0 = pow((j + jit) / NS, NP), f1 = pow(min(j + 1.0 + jit, NS) / NS, NP), fr = f1 - f0;
                    acc += fr;
                    float3 pj = p * (1.0 - acc);
                    od += StarTex.SampleLevel(LinClamp, ((pj - bmin) / vox) / float3(256.0, 96.0, 256.0), 0).x * 0.12 * fr * len;
                }
                float3 T = pow(0.5, od * float3(0.6, 0.8, 1.0) * (scheme == 1 ? 0.35 : 0.8));
                float rr = len / sz;
                float3 ion = T / ((scheme == 1 ? 0.35 : 0.12) + 3.0 * rr * rr);
                S *= 0.3 + 3.5 * ion;
                float m = length(S);
                S *= lerp(0.5, 1.8, saturate(m / 1.5));                     // mehr Detail in den hellen Gebieten
            }
            float dtau = kap * rho * stp;
            float e = 1.0 - exp(-dtau);
            col += trans * S * L15.x * rho * stp;
            trans *= 1.0 - e;
            if (trans < 0.01) return;
        }
        t += stp;
    }
}
#endif

// ---------------------------------------------------------------- Pulsar
// P0: Radius, Neigung α der Magnetachse, Drehphase, Lichtzylinder · P1: Strahl, Feldlinien, Wind, Anzahl Planeten
// P2: Temperatur, Helligkeit Oberfläche, Helligkeit Polkappen, cos(Kappenradius) · P3: β am Äquator, Zeit, Kern-, Kegelwinkel
// Planeten ab OBJ + 4, je zwei float4: (Ort, Radius), (Art, Strahl-Blitz, Drehwinkel, Polarlicht)
float3 magAxis(float alpha, float ph) { float sa = sin(alpha); return float3(sa * cos(ph), cos(alpha), sa * sin(ph)); }

float beamProfile(float th, float4 P3) { float x = th / P3.z, y = (th - P3.w) / (0.3 * P3.w); return exp(-x * x) + 0.6 * exp(-y * y); }

float3 pulsarSurface(float3 p, float3 dir)
{
    float4 P0 = Met[OBJ], P2 = Met[OBJ + 2], P3 = Met[OBJ + 3];
    float3 n = normalize(p);
    float cm = abs(dot(n, magAxis(P0.y, P0.z)));
    float cap = smoothstep(P2.w - 0.015, P2.w + 0.01, cm);
    float ring = exp(-pow((cm - P2.w) / 0.01, 2.0));                 // heißer Rand der Kappe (zurückströmende Teilchen)
    float cph = cos(P0.z), sph = sin(P0.z);
    float3 nl = float3(n.x * cph + n.z * sph, n.y, -n.x * sph + n.z * cph);
    float crust = fbm3(nl * 9.0 + P3.y * 0.15, 4), fine = fbm3(nl * 31.0 + 3.0 - P3.y * 0.6, 2);   // heißes Plasma wallt über die Kruste
    float mu = saturate(dot(n, -dir));
    float3 wc = worley(nl * 14.0, P3.y * 0.8);                                         // heiße Plasmazellen
    float cells = smoothstep(0.0, 0.35, wc.y - wc.x) * (0.5 + 0.7 * wc.z);
    float I = P2.y * (0.35 + 0.8 * crust * crust + 0.6 * cells + 0.2 * fine) * (0.55 + 0.45 * mu);     // Wasserstoff-Atmosphäre: leicht randverdunkelt
    // heiße Plasmazellen strahlen bläulich-weiß, die kühleren Fugen dazwischen tiefer blau – so sieht man die Oberfläche glühen
    float3 tint = lerp(float3(0.55, 0.65, 1.0), float3(1.0, 1.0, 1.0), saturate(cells * 0.8 + crust * 0.4));
    float crackle = 0.6 + 0.8 * pow(fbm3(nl * 45.0 + P3.y * 2.0, 2), 3.0) * 3.0;   // Kappen flimmern (Teilchenschauer)
    I += P2.z * (cap * (0.75 + 0.35 * fine) * crackle + 0.7 * ring * crackle);
    // gravitative Rotverschiebung an der Oberfläche (R = 2,66 r_s → g ≈ 0,79) und Doppler der echten Drehung (≈ 0,04 c)
    float g = sqrt(1.0 - 1.0 / P0.x);
    if (Flags & F_DOPPLER)
    {
        float3 v = P3.x * float3(-n.z, 0.0, n.x);
        g *= sqrt(1.0 - dot(v, v)) / (1.0 - dot(v, -dir));
    }
    return blackbody(P2.x * (1.0 + 1.5 * cap) * g) * tint * I * g * g * g * g;
}

// Krater (wie in SpaceEngine prozedural): je Zelle eines 3D-Gitters auf der Kugel höchstens ein Krater mit Schüssel,
// aufgeworfenem Wall und Auswurfdecke; junge Krater haben helle Strahlensysteme (wie Kuiper auf Merkur).
// Rückgabe: x = Höhe, y = Aufhellung durch frischen Auswurf
float2 craters(float3 p, float scale, uint salt, float prob)
{
    float3 q = p * scale, i = floor(q);
    float h = 0.0, ray = 0.0;
    for (int z = -1; z <= 1; ++z)
        for (int y = -1; y <= 1; ++y)
            for (int x = -1; x <= 1; ++x)
            {
                float3 c0 = i + float3(x, y, z);
                int3 ci = (int3)c0;
                uint hh = hash((uint)ci.x * 73856093u ^ (uint)ci.y * 19349663u ^ (uint)ci.z * 83492791u ^ salt);
                if (rnd(hh) > prob) continue;
                float3 c = c0 + 0.2 + 0.6 * float3(rnd(hh ^ 1u), rnd(hh ^ 2u), rnd(hh ^ 3u));
                float r = 0.12 + 0.38 * pow(rnd(hh ^ 4u), 2.0);         // viele kleine, wenige große
                float3 o = q - c;
                o -= dot(o, p) * p;                                       // in die Tangentialebene
                float d = length(o) / r;
                if (d > 3.0) continue;
                float bowl = d < 1.0 ? (d * d - 1.0) * 0.55 : 0.0;
                float rim = exp(-(d - 1.0) * (d - 1.0) / 0.035) * 0.22;
                float ejecta = d > 1.0 ? 0.08 * exp(-(d - 1.0) * 2.5) : 0.0;
                h += (bowl + rim + ejecta) * r;
                if (rnd(hh ^ 5u) < 0.2 && d > 0.9)                       // junger Krater: Strahlen
                {
                    float3 t1 = normalize(cross(p, abs(p.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), t2 = cross(p, t1);
                    float ang = atan2(dot(o, t2), dot(o, t1));
                    float rr = pow(saturate(0.5 + 0.5 * cos(ang * 11.0 + rnd(hh ^ 6u) * 40.0)) * saturate(0.5 + 0.5 * cos(ang * 7.0 + 3.0)), 3.0);
                    ray += rr * exp(-(d - 1.0) * 1.1) * 0.9 + exp(-(d - 0.9) * 4.0) * 0.3;
                }
            }
    return float2(h, ray);
}

float planetHeight(uint type, float3 nl, uint k, out float rays)
{
    float wq = 0.06 * (fbm3(nl * 4.0 + k, 3) - 0.5);                     // Krater nicht exakt rund
    float2 c1 = craters(nl + wq, 2.6, 11u + k * 101u, 0.42), c2 = craters(nl - wq, 8.0, 37u + k * 101u, 0.22);
    rays = type == 0 ? c1.y + 0.6 * c2.y : 0.3 * (c1.y + c2.y);
    float relief = fbm3(nl * 6.0 + k * 13.0, 5);
    // luftlos: Krater bleiben scharf; mit Atmosphäre und Eis sind sie abgetragen und weicher
    float cw = type == 0 ? 1.0 : type == 1 ? 0.55 : 0.35;
    return (c1.x + 0.5 * c2.x) * cw + 0.08 * relief;
}

float3 planetSurface(uint k, float3 p, float3 dir)
{
    float4 A = Met[OBJ + 4 + 2 * k], B = Met[OBJ + 5 + 2 * k];
    uint type = (uint)(B.x + 0.5);
    float3 n0 = normalize(p - A.xyz);
    float cs = cos(B.z), sn = sin(B.z);
    float3 nl = float3(n0.x * cs + n0.z * sn, n0.y, -n0.x * sn + n0.z * cs);
    // Relief als Normalenstörung (Gradient der Höhe in der Tangentialebene)
    float rays, rdum;
    float h0 = planetHeight(type, nl, k, rays);
    float3 t1 = normalize(cross(nl, abs(nl.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), t2 = cross(nl, t1);
    const float e = 0.004;
    float hx = planetHeight(type, normalize(nl + t1 * e), k, rdum), hy = planetHeight(type, normalize(nl + t2 * e), k, rdum);
    float3 nlb = normalize(nl - 1.1 * ((hx - h0) / e * t1 + (hy - h0) / e * t2));
    float3 n = float3(nlb.x * cs - nlb.z * sn, nlb.y, nlb.x * sn + nlb.z * cs);   // zurück in Weltkoordinaten
    float3 Ld = normalize(-A.xyz);
    float ndl = dot(n, Ld);
    float hcol = fbm3(nl * 2.5 + k * 5.0, 4), h2 = fbm3(nl * 18.0 + k * 7.0, 3);
    float3 alb;
    if (type == 0)        // Draugr: winzig, luftlos, grau wie Merkur, helle Strahlenkrater
        alb = lerp(float3(0.20, 0.19, 0.18), float3(0.36, 0.35, 0.33), hcol) * (0.8 + 0.4 * h2) + rays * float3(0.35, 0.34, 0.32);
    else if (type == 1)   // Poltergeist: dunkles, eisenreiches Gestein, rostige Ebenen
        alb = lerp(float3(0.10, 0.08, 0.07), float3(0.40, 0.27, 0.18), smoothstep(0.35, 0.68, hcol)) * (0.8 + 0.4 * h2) + rays * float3(0.12, 0.1, 0.08);
    else                  // Phobetor: dunkler Fels mit hellen Eisfeldern
        alb = lerp(float3(0.15, 0.16, 0.18), float3(0.72, 0.76, 0.82), smoothstep(0.5, 0.66, hcol + 0.15 * h0)) * (0.85 + 0.3 * h2) + rays * float3(0.15, 0.17, 0.2);
    // Licht: Wärmestrahlung des Neutronensterns (schwach, bläulich) + Strahlkegel-Blitz; harte Schlagschatten der Kraterwälle
    // entstehen über die gestörte Normale, der Terminator bleibt scharf (luftlos) bzw. weich (Atmosphäre)
    float soft = type == 0 ? 0.02 : 0.12;
    float lit = smoothstep(-soft, soft, dot(n0, Ld)) * saturate(ndl);
    float3 Lr = alb * float3(0.66, 0.78, 1.0) * lit * (0.35 + 2.5 * B.y);
    // Polarlichter: der Pulsarwind trifft auf die Magnetfelder der Planeten
    float lat = abs(nl.y);
    float curtain = pow(fbm3(float3(atan2(nl.z, nl.x) * 6.0, lat * 4.0, Time * 0.3), 3), 2.0) * 2.5;   // Vorhänge
    float oval = exp(-pow((lat - 0.92) / 0.018, 2.0)) * curtain * saturate(0.3 - dot(n0, normalize(-A.xyz)) * 2.0);  // nur nachts sichtbar
    float3 aur = type > 0 ? oval * (B.w + 1.5 * B.y) * float3(0.25, 1.0, 0.55) : 0;
    return Lr + aur;
}

// Atmosphäre der Planeten als dünne Hülle (Rayleigh: kurzwelliges Licht wird gestreut → bläulicher Saum auf der Tagseite)
void planetAtmo(float3 a, float3 b, inout float3 col, float trans)
{
    uint np = (uint)Met[OBJ + 1].w;
    float3 d = b - a; float L = length(d); d /= max(L, 1e-6);
    for (uint k = 0; k < np; ++k)
    {
        float4 A = Met[OBJ + 4 + 2 * k], B = Met[OBJ + 5 + 2 * k];
        if (B.x < 0.5) continue;                                  // Draugr ist luftlos
        float R = A.w, H = 0.035 * R;
        float tc = dot(A.xyz - a, d);
        float3 cp = a + d * tc - A.xyz;
        float b0 = length(cp), bb = max(b0, R);
        if (bb - R > 8.0 * H) continue;
        float mu = b0 < R ? sqrt(max(1.0 - b0 * b0 / (R * R), 1e-6)) : 0.0;
        float column = exp(-(bb - R) / H) * gaussInt(tc, L, rsqrt(2.0 * bb * H));
        if (b0 < R) column = min(column, H / mu);
        float3 Ld = normalize(-A.xyz);
        float day = saturate(dot(normalize(cp + A.xyz * 0.0), Ld) * 0.8 + 0.35);
        float3 tint = B.x < 1.5 ? float3(0.30, 0.45, 1.0) : float3(0.45, 0.62, 1.0);
        col += trans * tint * column / H * 0.05 * day * (0.25 + 2.5 * B.y);
    }
}

// Magnetosphäre und Strahlung als Volumen (optisch dünn): Stützstellen mit Zufallsversatz wie in der Scheibe
void pulsarVolume(float3 a, float3 b, uint seed, inout float3 col, float trans)
{
    float4 P0 = Met[OBJ], P1 = Met[OBJ + 1], P3 = Met[OBJ + 3];
    if (min(length(a), length(b)) > 400.0) return;
    uint nS = Quality >= 2 ? 6 : Quality == 1 ? 4 : 3;
    float L = length(b - a), ds = L / nS, j = rnd(seed);
    float Rns = P0.x, al = P0.y, ph0 = P0.z, Rlc = P0.w;
    float3 m = magAxis(al, ph0);
    float3 e1 = normalize(cross(float3(0, 1, 0), m)), e2 = cross(m, e1);
    float3 sum = 0;
    for (uint k = 0; k < nS; ++k)
    {
        float3 p = lerp(a, b, (k + j) / nS);
        float r = length(p);
        if (r < Rns * 1.01) continue;
        float3 u = p / r;
        // 0. gleißender Lichthof um den Stern (heißes Plasma dicht über der Oberfläche)
        float q = Rns / r;
        sum += float3(0.55, 0.72, 1.0) * (q * q * q * q * q * q) * Met[OBJ + 2].y * 0.12;
        // 1. geschlossene Dipol-Feldlinien r = L·sin²θ, starr mitrotierend, mit Plasma gefüllt (Goldreich-Julian)
        if (r < Rlc && P1.y > 0.0)
        {
            float cm = dot(u, m), Lf = r / max(1.0 - cm * cm, 1e-4);
            if (Lf < Rlc)
            {
                float psi = atan2(dot(u, e2), dot(u, e1));
                float shell = pow(0.5 + 0.5 * cos(6.2831853 * log2(Lf / Rns) * 1.7), 12.0);
                // wenige, breite Feldlinien-Bündel (gedreht mit der Höhe, damit von oben keine Speichen entstehen); die
                // Schleifenform kommt aus den Schalen L = const, die von oben als Ringe, von der Seite als Bögen erscheinen
                float az = pow(0.5 + 0.5 * cos(psi * 4.0 + cm * 2.5), 3.0);
                float glow = (shell * (0.35 + 0.9 * az) + 0.012) * smoothstep(Rlc, 0.6 * Rlc, Lf) * 2.5 / (r * r + 30.0);
                sum += glow * P1.y * lerp(float3(0.55, 0.35, 1.0), float3(0.35, 0.65, 1.0), saturate(Lf / 25.0));
            }
        }
        // 2. Strahlkegel über den Polen: in der Entfernung r sieht man die Richtung von vor (r − r_em)/c → Spirale
        float lag = max(r - 0.2 * Rlc, 0.0) / Rlc;
        float3 mr = magAxis(al, ph0 - lag);
        float th = acos(min(abs(dot(u, mr)), 1.0));
        float prof = beamProfile(th, P3);
        if (prof > 0.003)
        {
            float on = smoothstep(Rns * 1.3, 9.0, r) * exp(-r / 240.0);
            float tn = gas2((p - u * P3.y * 1.5) * 0.012); float turb = 0.15 + 2.6 * tn * tn;
            sum += prof * on * turb * P1.x * 0.04 / (1.0 + r * 0.06) * float3(0.55, 0.78, 1.0);
        }
        // 3. gestreifter Pulsarwind: die Stromschicht hinter dem Lichtzylinder (magnetischer Äquator, verzögert)
        if (r > 0.75 * Rlc && P1.z > 0.0)
        {
            float dw = dot(u, magAxis(al, ph0 - r / Rlc));
            float sheet = exp(-dw * dw / 0.0016) * smoothstep(0.75 * Rlc, 1.4 * Rlc, r) * exp(-r / 180.0);
            sum += sheet * P1.z * (0.3 + 1.4 * gas(p * 0.006)) * float3(0.55, 0.32, 0.95) * 0.004;
        }
    }
    col += trans * sum * ds;
}

// ---------------------------------------------------------------- Raumschiff (Endurance)
// S0: Mitte, Hüllradius · S1: Flugrichtung (= Ringachse), Ringradius · S2: oben, Drehwinkel des Rings · S3: rechts, Modulzahl
// Strahlstück gegen Quader (Mitte c, Achsen ax/ay/az, halbe Kanten h): Eintritt t ∈ [0,1] und Normale (Slab-Verfahren)
bool segBox(float3 a, float3 b, float3 c, float3 ax, float3 ay, float3 az, float3 h, out float tHit, out float3 n)
{
    float3 o = float3(dot(a - c, ax), dot(a - c, ay), dot(a - c, az));
    float3 d = float3(dot(b - a, ax), dot(b - a, ay), dot(b - a, az));
    float3 inv = 1.0 / (abs(d) > 1e-8 ? d : 1e-8);
    float3 t0 = (-h - o) * inv, t1 = (h - o) * inv;
    float3 tn = min(t0, t1), tf = max(t0, t1);
    float te = max(max(tn.x, tn.y), tn.z), tx = min(min(tf.x, tf.y), tf.z);
    tHit = te; n = 0;
    if (te > tx || tx < 0.0 || te > 1.0 || te < 0.0) return false;     // Start im Quader (Kamera im Cockpit) zählt nicht
    float3 sgn = -sign(d);
    n = te == tn.x ? ax * sgn.x : te == tn.y ? ay * sgn.y : az * sgn.z;
    return true;
}

// Strahlstück gegen endlichen Zylinder (Mitte c, Achse ax, Radius r, halbe Länge h; e1, e2 senkrecht zur Achse)
bool segCyl(float3 a, float3 b, float3 c, float3 ax, float3 e1, float3 e2, float r, float h, out float tHit, out float3 n)
{
    tHit = 2.0; n = 0;
    float3 o = a - c, d = b - a;
    float3 ol = float3(dot(o, e1), dot(o, e2), dot(o, ax)), dl = float3(dot(d, e1), dot(d, e2), dot(d, ax));
    float A = dot(dl.xy, dl.xy), B = dot(ol.xy, dl.xy), C = dot(ol.xy, ol.xy) - r * r;
    if (A > 1e-12)
    {
        float disc = B * B - A * C;
        if (disc >= 0.0)
        {
            float t = (-B - sqrt(disc)) / A;
            float z = ol.z + t * dl.z;
            if (t >= 0.0 && t <= 1.0 && abs(z) <= h) { tHit = t; float2 q = ol.xy + t * dl.xy; n = normalize(q.x * e1 + q.y * e2); }
        }
    }
    // Deckel
    if (abs(dl.z) > 1e-9)
    {
        [unroll] for (int s = -1; s <= 1; s += 2)
        {
            float t = (s * h - ol.z) / dl.z;
            float2 q = ol.xy + t * dl.xy;
            if (t >= 0.0 && t < tHit && dot(q, q) <= r * r) { tHit = t; n = ax * s; }
        }
    }
    return tHit <= 1.0;
}

// S0: Mitte, Hüllradius · S1: Flugrichtung (= Ringachse), Ringradius · S2: oben, Drehwinkel des Rings · S3: rechts, Modulzahl
// Endurance: zylindrische Nabe mit Andockring und angedocktem Ranger, vier Speichen, zwölf Module im Ring (Wohnmodule,
// Module mit goldener Isolierfolie, Triebwerksmodule mit Düsen), dazwischen kurze Verbindungstunnel.
float shipHit(float3 a, float3 b, out float3 L)
{
    L = 0;
    float4 S0 = Met[SHIP], S1 = Met[SHIP + 1], S2 = Met[SHIP + 2], S3 = Met[SHIP + 3];
    float tb0, tb1;
    if (!segSphere(a, b, S0.xyz, S0.w, tb0, tb1)) return 2.0;
    float3 F = S1.xyz, U = S2.xyz, Rt = S3.xyz;
    float RR = S1.w;
    float best = 2.0; float3 bn = 0; int kind = 0; float3 bc = S0.xyz, bax = F, bra = U, bta = Rt;
    float tt; float3 nn;
    // Nabe, Andockring vorne, Antriebsblock hinten
    if (segCyl(a, b, S0.xyz, F, U, Rt, 0.015, 0.05, tt, nn) && tt < best) { best = tt; bn = nn; kind = 1; }
    if (segCyl(a, b, S0.xyz + F * 0.046, F, U, Rt, 0.022, 0.005, tt, nn) && tt < best) { best = tt; bn = nn; kind = 2; }
    if (segCyl(a, b, S0.xyz - F * 0.052, F, U, Rt, 0.019, 0.008, tt, nn) && tt < best) { best = tt; bn = nn; kind = 6; }
    // angedockter Ranger: flacher, gestreckter Gleiter vor der Nabe
    if (segBox(a, b, S0.xyz + F * 0.068, F, U, Rt, float3(0.017, 0.0035, 0.011), tt, nn) && tt < best) { best = tt; bn = nn; kind = 7; }
    if (segBox(a, b, S0.xyz + F * 0.06 + U * 0.004, F, U, Rt, float3(0.008, 0.003, 0.006), tt, nn) && tt < best) { best = tt; bn = nn; kind = 7; }
    int nm = (int)S3.w;
    float dAng = 6.2831853 / nm;
    for (int k = 0; k < nm; ++k)
    {
        float ang = S2.w + k * dAng;
        float3 rad = U * cos(ang) + Rt * sin(ang), tan = -U * sin(ang) + Rt * cos(ang);
        float3 mc = S0.xyz + rad * RR;
        int type = k % 3;                                          // 0 Wohnmodul, 1 Folie, 2 Triebwerk
        if (segBox(a, b, mc, F, rad, tan, float3(0.019, 0.011, 0.024), tt, nn) && tt < best) { best = tt; bn = nn; kind = 3 + type; bc = mc; bra = rad; bta = tan; }
        // Aufsatz (Kühlkörper bzw. Kuppel) auf der Außenseite
        if (type != 2 && segBox(a, b, mc + rad * 0.013, F, rad, tan, float3(0.010, 0.003, 0.014), tt, nn) && tt < best) { best = tt; bn = nn; kind = 8; bc = mc; bra = rad; bta = tan; }
        // Triebwerksdüse nach hinten
        if (type == 2 && segCyl(a, b, mc - F * 0.026, F, rad, tan, 0.0075, 0.007, tt, nn) && tt < best) { best = tt; bn = nn; kind = 9; bc = mc; }
        // Verbindungstunnel zum Nachbarmodul
        float am = ang + 0.5 * dAng;
        float3 radm = U * cos(am) + Rt * sin(am), tanm = -U * sin(am) + Rt * cos(am);
        if (segCyl(a, b, S0.xyz + radm * RR * 0.992, tanm, F, radm, 0.0055, RR * 0.5 * dAng - 0.022, tt, nn) && tt < best) { best = tt; bn = nn; kind = 10; }
        // vier Speichen
        if ((k % 3) == 0 && segBox(a, b, S0.xyz + rad * RR * 0.52, F, rad, tan, float3(0.0035, RR * 0.4, 0.0035), tt, nn) && tt < best) { best = tt; bn = nn; kind = 11; bc = S0.xyz; bra = rad; bta = tan; }
    }
    if (best > 1.0) return 2.0;
    float3 p = lerp(a, b, best), dir = normalize(b - a);
    float3 V = -dir;
    // Licht: die Scheibe ist eine riesige, flache Lichtquelle unterhalb/innen (Richtung zum Loch, etwas aus der Ebene)
    float3 toBh = normalize(-p);
    float3 Ld = normalize(toBh + float3(0, -0.35 * sign(p.y + 1e-4), 0));
    float diff = saturate(dot(bn, Ld));
    float sky = 0.5 + 0.5 * dot(bn, toBh);
    float3 H = normalize(Ld + V);
    // Paneele im lokalen Raster des getroffenen Teils
    float3 lp = float3(dot(p - bc, F), dot(p - bc, bra), dot(p - bc, bta)) * 75.0;
    float3 fr = abs(frac(lp) - 0.5);
    float seam = smoothstep(0.465, 0.495, max(max(fr.x, fr.y), fr.z));
    float grain = vnoise3(p * 900.0);
    float3 alb; float spec = 0.25, rough = 40.0;
    if (kind == 4)        // goldene Mehrlagen-Isolierfolie, zerknittert → unruhiger Glanz
    {
        float cr = vnoise3(p * 520.0) * 0.6 + vnoise3(p * 1500.0) * 0.4;
        alb = float3(0.62, 0.42, 0.13) * (0.45 + 1.1 * cr * cr); spec = 1.2; rough = 10.0 + 90.0 * cr;
        bn = normalize(bn + 0.45 * (float3(vnoise3(p * 700.0), vnoise3(p * 700.0 + 7.0), vnoise3(p * 700.0 + 13.0)) - 0.5));   // Knitterfalten
    }
    else if (kind == 5 || kind == 9) { alb = float3(0.30, 0.31, 0.33); spec = 0.6; rough = 60.0; }    // Triebwerk, Düse: dunkles Metall
    else if (kind == 11 || kind == 10) { alb = float3(0.42, 0.43, 0.45); spec = 0.4; }               // Speichen, Tunnel
    else if (kind == 6) { alb = float3(0.36, 0.37, 0.40); spec = 0.5; }
    else if (kind == 7) { alb = float3(0.86, 0.86, 0.84); spec = 0.35; }                             // Ranger: weiß
    else if (kind == 8) { alb = float3(0.55, 0.56, 0.58); spec = 0.5; }
    else alb = float3(0.80, 0.80, 0.78);                                                             // weiße Hülle
    alb *= (1.0 - 0.18 * seam) * (0.92 + 0.16 * grain);
    float3 diskCol = blackbody(Temp * 0.75) * Glow * 1.4;
    float sp = pow(saturate(dot(bn, H)), rough) * spec * (rough + 2.0) / 8.0;
    float rim = pow(1.0 - saturate(dot(bn, V)), 4.0);
    L = alb * diskCol * (diff * 0.85 + 0.2 * sky) + diskCol * sp * diff + alb * 0.02 + diskCol * rim * 0.08;
    // Fenster der Wohnmodule (Band auf der Außen- und Seitenfläche), Fenster des Ranger-Cockpits
    if (kind == 3 && abs(lp.x) < 0.5 && frac(lp.z * 0.6) < 0.5 && dot(bn, bra) < 0.5) L += float3(1.0, 0.82, 0.55) * 0.7;
    if (kind == 7 && dot(bn, F) > 0.5 && abs(lp.z) < 1.0) L += float3(0.6, 0.8, 1.0) * 0.5;
    // Triebwerksdüsen glühen schwach blau
    if (kind == 9 && dot(bn, -F) > 0.9) L += float3(0.35, 0.6, 1.0) * 0.35;
    // Positionslichter: blinken an den Spitzen der Speichen
    if (kind == 11 && abs(dot(p - S0.xyz, bra) - RR * 0.9) < 0.004 && frac(Time * 0.8) < 0.12) L += float3(1.0, 0.2, 0.15) * 8.0;
    return best;
}

// ---------------------------------------------------------------- Gravitationsgitter
// Anschauungsbild der gekrümmten Raumzeit („Gummituch“): eine Fläche unter der Szene, in die jeder Körper einen Trichter
// drückt – Tiefe ∝ Masse, Breite ≈ Größe des Körpers. Die Fläche liegt im Raytracer und wird deshalb selbst gelinst.
// Höhe der Fläche ∝ Gravitationspotential aller Körper, als Summe (Superposition – so wirken Massen in der Newtonschen
// Näherung zusammen): Zwischen Loch und Stern entsteht ein Sattel (beim Lagrange-Punkt L1), ausgedehnte Körper haben innen
// das flachere Potential einer homogenen Kugel. Die Tiefe wird weich begrenzt (der Trichter des Lochs wäre sonst unendlich).
float spherePot(float d2, float R) { return d2 > R * R ? rsqrt(d2) : (3.0 * R * R - d2) / (2.0 * R * R * R); }
float gridHeight(float2 xz)
{
    float soft = 0.6 * GridP.z;                                          // Weichheit nach Maßstab der Szene (Linienabstand)
    float u = MM * rsqrt(dot(xz, xz) + soft * soft);                     // Loch bzw. Neutronenstern (Masse 1)
    if ((Flags & F_GIANT) && Met[OBJ].w > 0.02)
    {
        float4 G0 = Met[OBJ]; float q = Met[OBJ + 7].z;                  // Masse des Sterns im Verhältnis zum Loch
        float2 dd = xz - G0.xz;
        u += MM * q * spherePot(dot(dd, dd), G0.w);
    }
    if (Flags & F_PULSAR)
    {
        uint np = (uint)Met[OBJ + 1].w;
        for (uint k = 0; k < np; ++k)
        {
            float4 A = Met[OBJ + 4 + 2 * k];                           // Planeten: Masse winzig, zur Anschauung stark verstärkt
            float2 dd = xz - A.xz;
            u += MM * 0.03 * spherePot(dot(dd, dd), max(A.w * 1.5, 0.5 * soft));
        }
    }
    float k = 2.5 * GridP.z;                                             // halbe Tiefe etwa eine Gitterzelle neben dem Loch
    return GridP.x - GridP.y * (k * u) / (1.0 + k * u);
}

// Das Gitter zeigt nur die Schwerkraft (Trichter), nicht die Lichtablenkung: es wird mit dem geraden, ungekrümmten
// Kamerastrahl geschnitten. Verdeckt wird es trotzdem richtig – der gekrümmte Strahl trägt es erst ein, wenn er so weit
// gelaufen ist wie der gerade bis zur Fläche (was davor liegt – Scheibe, Stern, Schatten –, deckt es ab).
float3 gridColor(float3 p)
{
    float ext = GridP.w, sp = GridP.z;
    float fade = 1.0 - smoothstep(0.7 * ext, ext, length(p.xz));
    if (fade <= 0.0) return 0;
    // Linienbreite: mindestens ≈ 1 Bildpunkt (Abstand zur Kamera) → saubere, flimmerfreie Linien
    float pix = length(p - CamPos.xyz) * 2.0 * TanHalf / H;
    float2 g = abs(frac(p.xz / sp + 0.5) - 0.5) * sp;
    float dl = min(g.x, g.y), w = max(sp * 0.02, 1.2 * pix);
    float lw = saturate(1.0 - dl / w) * min(1.0, w / (1.2 * pix) * 0.5 + 0.5);
    float sub = 0.35 * saturate(1.0 - min(abs(frac(p.x / sp * 4.0 + 0.5) - 0.5), abs(frac(p.z / sp * 4.0 + 0.5) - 0.5)) * sp * 0.25 / max(pix, 1e-4));   // feine Unterteilung
    float depth = saturate((GridP.x - p.y) / max(GridP.y, 1e-3));
    float3 c = lerp(float3(0.20, 0.55, 1.0), float3(1.0, 0.45, 0.85), depth);   // tiefer im Trichter → wärmer
    return c * (lw * 0.9 + sub * 0.15 * (1.0 - depth)) * fade * 0.6;
}

// Schnitt des geraden Strahls o + t·d mit der Gitterfläche (Höhenfeld): Schrittweite ∝ Höhenabstand, dann Bisektion.
// Rückgabe: Weglänge bis zur Fläche (1e30 = kein Treffer) und Farbe der Linien dort
float gridStraight(float3 o, float3 d, out float3 gc)
{
    gc = 0;
    if (GridP.x == 0.0) return 1e30;
    float ext = GridP.w;
    float t = 0.0;
    // bis zur Grundhöhe vorspringen (darüber liegt die Fläche nie)
    float top = GridP.x + 0.5;
    if (o.y > top) { if (d.y >= -1e-4) return 1e30; t = (o.y - top) / -d.y; }
    float3 p = o + d * t;
    float f0 = p.y - gridHeight(p.xz);
    float tPrev = t, fPrev = f0;
    float tEnd = t + 3.0 * ext;
    [loop] for (int i = 0; i < 110; ++i)
    {
        float st = clamp(abs(fPrev) * 0.45, 0.02, ext * 0.05);
        t = tPrev + st;
        if (t > tEnd) return 1e30;
        p = o + d * t;
        if (dot(p.xz, p.xz) > ext * ext && dot(p.xz, d.xz) > 0.0) return 1e30;      // läuft aus dem Gitter hinaus
        float f = p.y - gridHeight(p.xz);
        if ((f > 0.0) != (f0 > 0.0))
        {
            float lo = tPrev, hi = t;
            [unroll] for (int k = 0; k < 10; ++k)
            {
                float m = 0.5 * (lo + hi);
                float3 pm = o + d * m;
                if (((pm.y - gridHeight(pm.xz)) > 0.0) == (f0 > 0.0)) lo = m; else hi = m;
            }
            float th = 0.5 * (lo + hi);
            gc = gridColor(o + d * th);
            return th;
        }
        tPrev = t; fPrev = f;
    }
    return 1e30;
}

// Feste Körper auf dem Strahlstück: Parameter des ersten Treffers (2 = keiner), Leuchtdichte und Deckkraft
float objectHit(float3 a, float3 b, out float3 L, out float op)
{
    L = 0; op = 1.0;
    float tb = 2.0, t0, t1;
    float3 dir = normalize(b - a);
    if (Flags & F_SHIP)
    {
        float3 Ls; float t = shipHit(a, b, Ls);
        if (t < tb) { tb = t; L = Ls; op = 1.0; }
    }
    if ((Flags & F_GIANT) && (!FULL || StarBoxMin.w < 0.5))
    {
        float3 hp; float t = giantHit(a, b, hp);
        if (t < tb)
        {
            // beim Zerreißen frisst sich die Gasstruktur fleckig durch den Stern (G2.z = 1 → intakt, 0 → aufgelöst)
            float keep = Met[OBJ + 2].z, o2 = 1.0;
            if (keep < 0.999)
            {
                float3 q = normalize(hp - Met[OBJ].xyz);
                float e = gas2(q * 0.9 + Met[OBJ + 4].y * 0.004);
                o2 = saturate((e - (1.0 - keep) * 1.05 + 0.02) * 7.0);
            }
            if (o2 > 0.02)
            {
                tb = t; L = giantSurface(hp, dir) * (1.0 + 2.0 * (1.0 - o2) * (1.0 - keep)); op = o2;   // Risskanten glühen auf
            }
        }
    }
    if (Flags & F_PULSAR)
    {
        float4 P0 = Met[OBJ];
        if (segSphere(a, b, float3(0, 0, 0), P0.x, t0, t1) && t0 < tb) { tb = t0; L = pulsarSurface(lerp(a, b, t0), dir); op = 1.0; }
        uint np = (uint)Met[OBJ + 1].w;
        for (uint k = 0; k < np; ++k)
        {
            float4 A = Met[OBJ + 4 + 2 * k];
            if (segSphere(a, b, A.xyz, A.w, t0, t1) && t0 < tb) { tb = t0; L = planetSurface(k, lerp(a, b, t0), dir); op = 1.0; }
        }
    }
    return tb;
}

// ------------------------------------------------------------------------------------------------ Geodäten
float3 accelg(float3 x, float h2) { float r2 = dot(x, x); float r = sqrt(r2); return -1.5 * h2 * x / (r2 * r2 * r); }

// Kerr-Schild: lokale Achse Z = −y (Welt), X = x, Y = z. H = ½(−p_t² + |p|² − f·A²)
void kerrDeriv(float3 xw, float3 pw, float a, float pt, out float3 dxw, out float3 dpw, out float rout)
{
    float X = xw.x, Y = xw.z, Z = -xw.y;
    float pX = pw.x, pY = pw.z, pZ = -pw.y;
    float a2 = a * a;
    float R2 = X * X + Y * Y + Z * Z;
    float w = R2 - a2;
    float D = sqrt(w * w + 4.0 * a2 * Z * Z);
    float r2 = max(0.5 * (w + D), 1e-8);
    float r = sqrt(r2);
    D = max(D, 1e-6);
    float den = r2 + a2;
    float Q = r2 * r2 + a2 * Z * Z;
    float r3 = r2 * r;
    float f = 2.0 * MM * r3 / Q;
    float lX = (r * X + a * Y) / den, lY = (r * Y - a * X) / den, lZ = Z / r;
    float A = -pt + lX * pX + lY * pY + lZ * pZ;
    float3 dx = float3(pX - f * A * lX, pY - f * A * lY, pZ - f * A * lZ);
    float3 gr = float3(X * r / D, Y * r / D, Z * den / (r * D));
    float3 dQ = 4.0 * r3 * gr + float3(0.0, 0.0, 2.0 * a2 * Z);
    float3 gf = 2.0 * MM * (3.0 * r2 * gr * Q - r3 * dQ) / (Q * Q);
    float S = X * pX + Y * pY;
    float N = (r * X + a * Y) * pX + (r * Y - a * X) * pY;
    float3 dN = gr * S + float3(r * pX - a * pY, a * pX + r * pY, 0.0);
    float3 dNd = (dN * den - N * 2.0 * r * gr) / (den * den);
    float3 dZr = pZ * (float3(0.0, 0.0, r) - Z * gr) / r2;
    float3 dp = 0.5 * A * A * gf + f * A * (dNd + dZr);
    dxw = float3(dx.x, -dx.z, dx.y);
    dpw = float3(dp.x, -dp.z, dp.y);
    rout = r;
}

float kerrR(float3 xw, float a)
{
    float Z = -xw.y;
    float w = dot(xw, xw) - a * a;
    return sqrt(max(0.5 * (w + sqrt(w * w + 4.0 * a * a * Z * Z)), 1e-8));
}

float3 kerrInitP(float3 xw, float3 d, float a, float pt)
{
    float X = xw.x, Y = xw.z, Z = -xw.y;
    float3 dl = float3(d.x, d.z, -d.y);
    float r = kerrR(xw, a);
    float a2 = a * a, den = r * r + a2;
    float f = 2.0 * MM * r * r * r / (r * r * r * r + a2 * Z * Z);
    float c = ((r * X + a * Y) * dl.x + (r * Y - a * X) * dl.y) / den + Z / r * dl.z;
    float q = 1.0 - f * c * c;
    float k = (-f * c * pt + sqrt(f * f * c * c + q * (1.0 + f))) / q;
    return k * d;
}

// Licht auf einem Strahlstück sammeln (Meteoriten, Jets, Scheibe, Asteroiden). true = Strahl zu Ende.
bool shadeSegment(float3 x, float3 xn, float3 m, bool kerr, uint seed, uint i, inout float3 col, inout float trans, inout uint rq)
{
    // Stern, Neutronenstern oder Planet im Weg? Dann endet das Stück dort (Gas davor wird noch mitgenommen)
#if FULL
    if (Flags & 2048)
    {
        // Sternenleben: Stern (Oberfläche oder aufgeschnittenes Inneres), Korona, Blitz, Strahlkegel, Teilchen-Volumen
        float3 Ls; float tl = lifeHit(x, xn, Ls);
        float3 Lc; float tc = lifeCompHit(x, xn, Lc);
        if (tc < tl) { tl = tc; Ls = Lc; }
        float3 xe = tl <= 1.0 ? lerp(x, xn, tl) : xn;
        lifeGlow(x, xe, seed ^ i * 0x2545F491u, col, trans);
        lifeWind(x, xe, seed ^ i * 0x1b873593u, col, trans);
        lifeStream(x, xe, seed ^ i * 0x85ebca6bu, col, trans);
        lifeNebStars(x, xe, col, trans);
        lifeOrbits(x, xe, col, trans);
        lifeNebula(x, xe, seed ^ i * 0xcc9e2d51u, col, trans);
        if (Met[LIFE + 15].z > 3.5) lifeCloud(x, xe, seed ^ i * 0x68bc21ebu, col, trans);
        else if (StarBoxMin.w > 0.5) lifeVolume(x, xe, seed ^ i * 0x68bc21ebu, col, trans);
        if (tl <= 1.0) { col += trans * Ls; return true; }
        return trans < 0.01;
    }
#endif
    float3 surf = 0; float op = 0.0, th = 2.0;
    if (Flags & (F_GIANT | F_PULSAR | F_SHIP))
    {
        th = objectHit(x, xn, surf, op);
        if (th <= 1.0) xn = lerp(x, xn, th);
        if (Flags & F_GIANT)
        {
            giantHalo(x, xn, col, trans);
#if FULL
            if (StarBoxMin.w > 0.5) giantVolume(x, xn, seed ^ i * 0x68bc21ebu, col, trans);
            else
#endif
            giantStream(x, xn, col, trans);
        }
        if (Flags & F_PULSAR) { pulsarVolume(x, xn, seed ^ i * 0x2545F491u, col, trans); planetAtmo(x, xn, col, trans); }
    }
    if (NMet > 0) { float occ; col += trans * meteorGlow(x, xn, occ); trans *= 1.0 - occ; }
#if FULL
    if (JetV.w > 0.0) col += trans * jetVolume(x, xn, seed ^ i * 0x2c1b3c6du);
    else
#endif
    if (Jet > 0.0) col += trans * jetGlow(x, xn);
#if RT
    if (Flags & F_BELT)
    {
        // der Gürtel liegt fest im Raum (Einheiten des Lochs zu Beginn): wächst das Loch, bleibt er, wo er ist
        float bsc = max(HydroM, 0.2);
        float3 xb = x * bsc, xnb = xn * bsc;
        float ya = dot(xb, BeltN.xyz), yb = dot(xnb, BeltN.xyz);
        float ra = length(xb - ya * BeltN.xyz), rb = length(xnb - yb * BeltN.xyz);
        if (max(ra, rb) > BeltIn - 1.0 && min(ra, rb) < BeltOut + 1.0 && min(ya, yb) < BeltH && max(ya, yb) > -BeltH)
        {
            float3 seg = xnb - xb; float segLen = length(seg);
            rq++;
            Hit hr = TraceRocks(xb, seg / segLen, segLen);
            if (hr.hit)
            {
                // Scheibe vor dem Brocken noch mitnehmen
                if (Flags & F_DISK) diskSegment(x, hr.p / bsc, m, kerr, seed ^ i * 0x27d4eb2du, col, trans);
                col += trans * ShadeRock(hr.p / bsc, hr.n, seed ^ (i * 0x165667b1u), rq);
                return true;
            }
        }
    }
#endif
    if (Flags & F_DISK) diskSegment(x, xn, m, kerr, seed ^ i * 0x27d4eb2du, col, trans);
    if (th <= 1.0) { col += trans * surf * op; trans *= 1.0 - op; return trans < 0.01 || op > 0.99; }
    return trans < 0.01;
}

float3 traceSchwarzschild(float3 x, float3 v, uint seed, float tg, float3 gc, inout uint steps, inout uint rq, out float4 esc)
{
    v = normalize(v);
    float3 Lv = cross(x, v);
    bool flat = (Flags & 4096) != 0;                          // Sternenleben: keine Lichtablenkung
    float h2 = flat ? 0.0 : dot(Lv, Lv);
    float3 col = 0; float trans = 1.0, path = 0.0;
    esc = 0;
    for (uint i = 0; i < MaxSteps; ++i)
    {
        float r = length(x);
        if (r < 1.0 && !flat) return col;
        if (r > EscapeR && dot(x, v) > 0.0) { if (tg < 1e29) col += trans * gc; return col + escapeSky(normalize(v), trans, esc); }
        // Sternenleben: Schritt wächst mit dem Abstand (echter Maßstab: Kamera tausende Einheiten weg); alle Effekte
        // dort rechnen ihre Teilstücke analytisch bzw. mit eigener Schrittweite
        float dt = flat ? max(0.1 * r, 0.5) : 0.07 * r * clamp((r - 1.0) * 1.5, 0.15, 1.0);
        float3 k1x = v,                   k1v = accelg(x, h2);
        float3 k2x = v + 0.5 * dt * k1v,  k2v = accelg(x + 0.5 * dt * k1x, h2);
        float3 k3x = v + 0.5 * dt * k2v,  k3v = accelg(x + 0.5 * dt * k2x, h2);
        float3 k4x = v + dt * k3v,        k4v = accelg(x + dt * k3x, h2);
        float3 xn = x + dt / 6.0 * (k1x + 2.0 * k2x + 2.0 * k3x + k4x);
        float3 vn = v + dt / 6.0 * (k1v + 2.0 * k2v + 2.0 * k3v + k4v);
        steps++;
        float sl = length(xn - x);
        if (path + sl >= tg) { col += trans * gc; tg = 1e30; }           // Gitter (gerader Strahl) an dieser Weglänge
        path += sl;
        if (shadeSegment(x, xn, 0.5 * (v + vn), false, seed, i, col, trans, rq)) return col;
        x = xn; v = vn;
    }
    if (length(x) < 6.0) return col;
    if (tg < 1e29) col += trans * gc;
    return col + escapeSky(normalize(v), trans, esc);
}

float3 traceKerr(float3 x, float3 d, uint seed, float tg, float3 gc, inout uint steps, inout uint rq, out float4 esc)
{
    float a = Spin;
    float3 p = kerrInitP(x, normalize(d), a, 1.0);
    float3 col = 0; float trans = 1.0, path = 0.0;
    esc = 0;
    float3 k1x, k1p, k2x, k2p, k3x, k3p, k4x, k4p; float r, rr;
    for (uint i = 0; i < MaxSteps; ++i)
    {
        kerrDeriv(x, p, a, 1.0, k1x, k1p, r);
        if (r < Rplus * 1.02) return col;
        float Rl = length(x);
        if (Rl > EscapeR && dot(x, k1x) > 0.0) { if (tg < 1e29) col += trans * gc; return col + escapeSky(normalize(k1x), trans, esc); }
        float h = 0.06 * Rl * clamp((r - Rplus) * 1.5, 0.08, 1.0) / max(length(k1x), 0.2);
        kerrDeriv(x + 0.5 * h * k1x, p + 0.5 * h * k1p, a, 1.0, k2x, k2p, rr);
        kerrDeriv(x + 0.5 * h * k2x, p + 0.5 * h * k2p, a, 1.0, k3x, k3p, rr);
        kerrDeriv(x + h * k3x, p + h * k3p, a, 1.0, k4x, k4p, rr);
        float3 xn = x + h / 6.0 * (k1x + 2.0 * k2x + 2.0 * k3x + k4x);
        float3 pn = p + h / 6.0 * (k1p + 2.0 * k2p + 2.0 * k3p + k4p);
        steps++;
        float sl = length(xn - x);
        if (path + sl >= tg) { col += trans * gc; tg = 1e30; }
        path += sl;
        if (shadeSegment(x, xn, 0.5 * (p + pn), true, seed, i, col, trans, rq)) return col;
        x = xn; p = pn;
    }
    if (length(x) < 6.0) return col;
    if (tg < 1e29) col += trans * gc;
    return col + escapeSky(normalize(p), trans, esc);
}

groupshared uint gsSteps, gsRq;

[numthreads(8, 8, 1)]
void trace(uint3 id : SV_DispatchThreadID, uint gi : SV_GroupIndex)
{
    if (gi == 0) { gsSteps = 0; gsRq = 0; }
    GroupMemoryBarrierWithGroupSync();
    uint steps = 0, rq = 0;
    if (id.x < W && id.y < H)
    {
        uint seed = hash(id.x * 1973u + id.y * 9277u + Seed * 26699u);
        float2 j = Jitter + float2(rnd(seed ^ 0x51ED270Bu), rnd(seed ^ 0x3C6EF372u)) * 0.25 - 0.125;
        float u = ((id.x + 0.5 + j.x) / W * 2.0 - 1.0) * TanHalf * Aspect;
        float v = (1.0 - (id.y + 0.5 + j.y) / H * 2.0) * TanHalf;
        float3 dir = normalize(CamF.xyz + u * CamR.xyz + v * CamU.xyz);
        float4 esc;
#if FULL
        float3 gc; float tg = gridStraight(CamPos.xyz, dir, gc);
        gHaveSurf = false; gSurf = 0;
#else
        float3 gc = 0; float tg = 1e30;
#endif
        float3 col = (Flags & F_KERR) ? traceKerr(CamPos.xyz, dir, seed, tg, gc, steps, rq, esc) : traceSchwarzschild(CamPos.xyz, dir, seed, tg, gc, steps, rq, esc);
        col = min(col, 60.0);                                   // einzelne Glühwürmchen kappen
        uint o = id.y * W + id.x;
        float4 cur = float4(col, 1);
        Accum[o] = AccumAlpha >= 0.999 ? cur : lerp(Accum[o], cur, AccumAlpha);
        if (SampleIdx == 0 && (Flags & F_STARS_POST)) SkyDir[o] = esc;
    }
    InterlockedAdd(gsSteps, steps);
    InterlockedAdd(gsRq, rq);
    GroupMemoryBarrierWithGroupSync();
    if (gi == 0) { InterlockedAdd(Stats[2 * SampleIdx], gsSteps); InterlockedAdd(Stats[2 * SampleIdx + 1], gsRq); }
}

// ------------------------------------------------------------------------------------------------ Physik-Kontrolle
// Strahlen aus großer Entfernung mit Stoßparameter b: Einfang/Entkommen und Ablenkwinkel (Ergebnis in Accum)
StructuredBuffer<float> ProbeB : register(t5);
[numthreads(64, 1, 1)]
void probe(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= W) return;                                        // W = Anzahl Proben
    float b = ProbeB[i];
    bool kerr = (Flags & F_KERR) != 0;
    float start = 2000.0, a = Spin;
    uint fate = 2;
    float3 vo = 0;
    if (!kerr)
    {
        float3 x = float3(-start, b, 0), v = float3(1, 0, 0);
        float3 Lv = cross(x, v); float h2 = dot(Lv, Lv);
        for (uint s = 0; s < 40000; ++s)
        {
            float r = length(x);
            if (r < 1.0) { fate = 0; break; }
            if (r > start * 1.01 && dot(x, v) > 0.0) { fate = 1; break; }
            float dt = 0.07 * r * clamp((r - 1.0) * 1.5, 0.15, 1.0);
            float3 k1x = v, k1v = accelg(x, h2);
            float3 k2x = v + 0.5 * dt * k1v, k2v = accelg(x + 0.5 * dt * k1x, h2);
            float3 k3x = v + 0.5 * dt * k2v, k3v = accelg(x + 0.5 * dt * k2x, h2);
            float3 k4x = v + dt * k3v, k4v = accelg(x + dt * k3x, h2);
            x += dt / 6.0 * (k1x + 2.0 * k2x + 2.0 * k3x + k4x);
            v += dt / 6.0 * (k1v + 2.0 * k2v + 2.0 * k3v + k4v);
        }
        vo = v;
    }
    else
    {
        // Äquatorebene, Versatz in z, vorwärts in der Zeit (p_t = −1)
        float3 x = float3(-start, 0, b);
        float rp = Rplus;
        float3 p = kerrInitP(x, float3(1, 0, 0), a, -1.0);
        float3 k1x, k1p, k2x, k2p, k3x, k3p, k4x, k4p; float r, rr;
        for (uint s = 0; s < 40000; ++s)
        {
            kerrDeriv(x, p, a, -1.0, k1x, k1p, r);
            if (r < rp * 1.02) { fate = 0; break; }
            float Rl = length(x);
            if (Rl > start * 1.01 && dot(x, k1x) > 0.0) { fate = 1; break; }
            float h = 0.06 * Rl * clamp((r - rp) * 1.5, 0.08, 1.0) / max(length(k1x), 0.2);
            kerrDeriv(x + 0.5 * h * k1x, p + 0.5 * h * k1p, a, -1.0, k2x, k2p, rr);
            kerrDeriv(x + 0.5 * h * k2x, p + 0.5 * h * k2p, a, -1.0, k3x, k3p, rr);
            kerrDeriv(x + h * k3x, p + h * k3p, a, -1.0, k4x, k4p, rr);
            x += h / 6.0 * (k1x + 2.0 * k2x + 2.0 * k3x + k4x);
            p += h / 6.0 * (k1p + 2.0 * k2p + 2.0 * k3p + k4p);
        }
        vo = p;
    }
    Accum[i] = float4(normalize(vo), (float)fate);
}
