// ============================================================================================================
// Singularität – Teilchen-Systeme (Direct3D 12 Compute)
//
//  • Jets: Materie, die die Scheibe ins Loch verliert (gemessen als Massenstrom durch die innerste stabile Bahn), wird zum
//    Teil entlang der Drehachse ausgestoßen. Jedes Teilchen wird am Innenrand der Scheibe geboren, von den Magnetfeldern
//    im Trichter zur Achse gezogen, schraubt sich hoch und wird auf ≈ 0,9 c beschleunigt. Die Teilchen werden in ein
//    Volumen in Jet-Koordinaten eingetragen (quer mit der Höhe aufgeweitet), das der Raytracer gelinst durchläuft.
//  • Stern aus Teilchen: der Riesenstern ist ein Gitter aus ≈ 270 000 Gas-Teilchen. Gebundene Teilchen sitzen auf ihrer
//    Stelle im (gezeitenverformten, mitrotierenden) Stern; jedes wird zu einem festen Zeitpunkt frei (äußere Schichten an
//    der L1-Spitze zuerst, beim Zerreißen der ganze Körper) und fliegt danach ballistisch im Schwerefeld von Loch und
//    Reststern. So entstehen Strom, Spaghettifizierung und Trümmerschweif aus demselben Material wie der Stern.
//    Eintrag in ein 3D-Gitter (Dichte, Temperatur) → 3D-Textur, mit Belegungsblöcken für das Überspringen leerer Bereiche.
// ============================================================================================================

#define PI 3.14159265

uint hash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
float rnd(uint x) { return (float)(hash(x) & 0xFFFFFF) / 16777216.0; }
float Sm(float a, float b, float x) { float t = saturate((x - a) / (b - a)); return t * t * (3.0 - 2.0 * t); }

// ------------------------------------------------------------------------------------------------ Jets
#if JET
cbuffer JetCb : register(b0)
{
    uint  J_N, J_Head, J_Count, J_Seed;      // Teilchen, Ring-Anfang und Anzahl der neu geborenen, Zufall
    float J_Dt, J_Rin, J_Bright, J_Time;     // Zeitschritt (r_s/c), Innenrand der Scheibe, Helligkeit je Teilchen
    float J_YMax, J_W0, J_W1, J_Mass;        // Länge, Breite des Volumens W(y) = W0 + W1·|y|, Masse des Lochs
    uint  J_NX, J_NY, J_NZ, J_Pad;
};

RWStructuredBuffer<float4> JetP   : register(u0);   // je Teilchen 2 × float4: (Weg s, Winkel, r0, Alter) (Breite u, Helligkeit, Seite, Phase)
RWStructuredBuffer<uint>   JetAcc : register(u1);   // Eintrag (Festkomma)
RWTexture3D<float>         JetVol : register(u1, space1);

void jetSplat(float3 p, float w)
{
    float ay = abs(p.y);
    float W = J_W0 + J_W1 * ay;
    float3 g = float3((p.x / W * 0.5 + 0.5) * J_NX, (p.y + J_YMax) / (2.0 * J_YMax) * J_NY, (p.z / W * 0.5 + 0.5) * J_NZ) - 0.5;
    int3 i0 = (int3)floor(g); float3 f = g - i0;
    [unroll] for (int k = 0; k < 8; ++k)
    {
        int3 o = int3(k & 1, (k >> 1) & 1, k >> 2);
        int3 c = i0 + o;
        if (any(c < 0) || c.x >= (int)J_NX || c.y >= (int)J_NY || c.z >= (int)J_NZ) continue;
        float3 ww = o ? f : 1.0 - f;
        float wt = ww.x * ww.y * ww.z * w;
        if (wt > 1e-5) InterlockedAdd(JetAcc[(c.z * J_NY + c.y) * J_NX + c.x], (uint)(wt * 1024.0 + 0.5));
    }
}

[numthreads(256, 1, 1)]
void jetSim(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= J_N) return;
    float4 P = JetP[2 * i], V = JetP[2 * i + 1];
    if ((i + J_N - J_Head) % J_N < J_Count)
    {
        // Geburt am Innenrand der Scheibe: zufälliger Umlaufwinkel, Seite (oben/unten), Breite im Strahl
        uint h = hash(i * 9781u + J_Seed * 6271u + 13u);
        float side = rnd(h) < 0.5 ? -1.0 : 1.0;
        float r0 = J_Rin * (1.0 + 0.7 * rnd(h ^ 0x1u));
        float u = sqrt(-2.0 * log(max(rnd(h ^ 0x3u), 1e-6))) * 0.55;              // Rayleigh: dichter Kern, weicher Rand
        P = float4(rnd(h ^ 0x4u) * 0.4, rnd(h ^ 0x2u) * 2.0 * PI, r0, 0.0);
        V = float4(u, J_Bright * (0.5 + rnd(h ^ 0x5u)), side, rnd(h ^ 0x6u) * 2.0 * PI);
        JetP[2 * i + 1] = V;
    }
    if (P.w < 0.0) return;                                                         // tot
    float s = P.x, ph = P.y, r0 = P.z, age = P.w;
    int n = (int)ceil(J_Dt / 0.2);
    float hdt = J_Dt / max(n, 1);
    for (int k = 0; k < n; ++k)
    {
        // Beschleunigung im Trichter: erst langsam (vom Magnetfeld angehoben), dann fast Lichtgeschwindigkeit
        float v = 0.03 + 0.89 * tanh(s / 6.0);
        // Drehung: anfangs mit der Scheibe (Kepler am Geburtsort), mit der Höhe nimmt sie ab → Schraubenbahn
        float om = sqrt(0.5 * J_Mass / (r0 * r0 * r0)) * exp(-s / 2.2) + 0.02 / (1.0 + 0.05 * s);
        s += v * hdt; ph += om * hdt; age += hdt;
    }
    if (s > J_YMax - 2.0) { JetP[2 * i] = float4(s, ph, r0, -1.0); return; }
    JetP[2 * i] = float4(s, ph, r0, age);
    // Ort: zur Achse gezogen (Trichter), dann mit dem Öffnungswinkel aufgeweitet; leichte Knicke (Kink-Instabilität)
    float core = 0.25 + 0.1 * s;
    float R = r0 * exp(-s / 1.6) + core * V.x * (1.0 + 0.18 * sin(s * 0.17 + V.w));
    float3 p = float3(R * cos(ph), V.z * (s + 0.5), R * sin(ph));
    // Synchrotron kühlt mit der Zeit ab; ganz unten (noch in der Scheibe) noch kaum Leuchten
    float b = V.y * exp(-s / 120.0) * Sm(0.5, 6.0, s);
    jetSplat(p, b);
}

[numthreads(4, 8, 4)]
void jetResolve(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= J_NX || id.y >= J_NY || id.z >= J_NZ) return;
    uint idx = (id.z * J_NY + id.y) * J_NX + id.x;
    float a = JetAcc[idx] / 1024.0;
    JetAcc[idx] = 0;
    float y = ((id.y + 0.5) / J_NY * 2.0 - 1.0) * J_YMax;
    float W = J_W0 + J_W1 * abs(y);
    float cell = (2.0 * W / J_NX) * (2.0 * W / J_NZ) * (2.0 * J_YMax / J_NY);
    JetVol[id] = a / cell;
}

#endif

// ------------------------------------------------------------------------------------------------ Stern aus Teilchen
#if STAR
cbuffer StarCb : register(b0)
{
    float  S_TauPrev, S_TauNow, S_K2, S_M;       // Ablauf vorher/jetzt, 2K (Ablauf → Zeit in r_s/c), GM des Lochs
    float  S_Teff, S_Bright, S_Kind, S_Q;        // Oberflächentemperatur, Helligkeit, Art (0 rot, 1 blau), Massenverhältnis
    float4 S_BoxMin;                              // Eintragsgitter: untere Ecke, w = 1 → alles neu beginnen
    float4 S_BoxInv;                              // 1 / Zellgröße, w = Schritt der Tabelle (in Ablauf-Einheiten)
    float  S_NTab, S_Release, S_RAcc, S_RPlunge; // Tabellenlänge, Ausströmtempo an L1, Scheibe erreicht, ins Loch gestürzt
    uint   S_NX, S_NY, S_NZ, S_Lat;              // Gitter, Teilchengitter (S_Lat³)
    float  S_Wind, S_TearA, S_TearB, S_Fade;     // Sternwind, Beginn/Ende des Zerreißens, Auflösen in der Scheibe
};

RWStructuredBuffer<float4> StarP   : register(u0);   // je Teilchen 2 × float4: (Ort, Zustand) (Tempo, eigener Ablauf)
RWStructuredBuffer<uint>   StarAcc : register(u1);   // je Zelle 3 × uint: Dichte, Dichte·Temperatur, Dichte gebundenen Gases
RWStructuredBuffer<float4> Tab     : register(u2);   // je Ablaufschritt 2 × float4: (a, φ, R, Schwelle) (Streckung, Spitze, –, Restmasse)
RWStructuredBuffer<uint>   Bricks  : register(u3);   // Belegung je 8³-Block
RWStructuredBuffer<uint>   Box     : register(u4);   // gemessener Hüllquader aller Teilchen (für das nächste Bild): min xyz, max xyz
RWTexture3D<float4>        StarVol : register(u0, space1);

// float ↔ uint mit gleicher Ordnung (für atomares Min/Max)
uint ordU(float f) { uint u = asuint(f); return (u & 0x80000000u) ? ~u : u | 0x80000000u; }
void boxAdd(float3 p, bool on)
{
    float3 mn = on ? p : 1e9, mx = on ? p : -1e9;
    mn = float3(WaveActiveMin(mn.x), WaveActiveMin(mn.y), WaveActiveMin(mn.z));
    mx = float3(WaveActiveMax(mx.x), WaveActiveMax(mx.y), WaveActiveMax(mx.z));
    if (WaveIsFirstLane() && WaveActiveAnyTrue(on))
    {
        InterlockedMin(Box[0], ordU(mn.x)); InterlockedMin(Box[1], ordU(mn.y)); InterlockedMin(Box[2], ordU(mn.z));
        InterlockedMax(Box[3], ordU(mx.x)); InterlockedMax(Box[4], ordU(mx.y)); InterlockedMax(Box[5], ordU(mx.z));
    }
}

#define BX ((S_NX + 7) / 8)
#define BY ((S_NY + 7) / 8)
#define BZ ((S_NZ + 7) / 8)

void tabAt(float tau, out float4 A, out float4 B)
{
    float f = clamp(tau / S_BoxInv.w, 0.0, S_NTab - 1.001);
    uint k = (uint)f; float t = f - k;
    A = lerp(Tab[2 * k], Tab[2 * k + 2], t);
    B = lerp(Tab[2 * k + 1], Tab[2 * k + 3], t);
}

// Lockerheit eines Teilchens (0 … 1): außen liegende Teilchen an der L1-Spitze gehen zuerst verloren (roter Riese);
// der blaue Riese verliert Gas als fokussierten Wind über die ganze, dem Loch zugewandte Halbkugel
float looseF(float c) { return S_Kind < 0.5 ? 0.45 + 0.55 * pow(max(c, 0.0), 6.0) + 0.25 * pow(max(-c, 0.0), 6.0) : 0.45 + 0.55 * max(c, 0.0) * max(c, 0.0) * max(c, 0.0); }

// Lage im Stern (Teilchen-Gitter, gezittert), Einheit: Sternradius
float3 latticePos(uint i)
{
    uint L = S_Lat;
    uint ix = i % L, iy = (i / L) % L, iz = i / (L * L);
    uint h = hash(i * 747796405u + 2891336453u);
    float3 j = float3(rnd(h), rnd(h ^ 0x9E3779B9u), rnd(h ^ 0x85EBCA6Bu)) - 0.5;
    return ((float3(ix, iy, iz) + 0.5 + 0.8 * j) / L) * 2.0 - 1.0;
}

// erster Ablauf τ, ab dem die Schwelle unter psi fällt (Teilchen wird frei); 1e9 = nie (bleibt bis zum Ende gebunden)
float releaseTau(float psi)
{
    uint lo = 0, hi = (uint)S_NTab - 1;
    if (Tab[2 * hi].w > psi) return 1e9;
    if (Tab[0].w <= psi) return 0.0;
    [loop] while (hi - lo > 1) { uint m = (lo + hi) / 2; if (Tab[2 * m].w > psi) lo = m; else hi = m; }
    float a = Tab[2 * lo].w, b = Tab[2 * hi].w;
    float t = a > b ? saturate((a - psi) / (a - b)) : 0.0;
    return (lo + t) * S_BoxInv.w;
}

// Ort eines noch gebundenen Teilchens zur Zeit τ: im mitrotierenden Stern, Oberfläche wird beim Abtragen der äußeren
// Schichten nachgeführt (der Stern bleibt rund, das Gas strömt an der Spitze ab), beim Zerreißen zerfällt der Körper
float3 boundPos(float3 h, float psi, float tau)
{
    float4 A, B; tabAt(tau, A, B);
    float a = A.x, phi = A.y, R = A.z, thr = A.w, st = B.x, nose = B.y;
    float3 C = float3(a * cos(phi), 0.0, a * sin(phi));
    float3 eH = -C / max(a, 1e-3), eT = float3(-eH.z, 0.0, eH.x);
    float hr = length(h);
    float3 n = h / max(hr, 1e-5);
    float c = n.x;
    float hf = min(pow(max(thr, 0.0) / looseF(c), 0.3333333), 1.0);
    float tear = Sm(S_TearA, S_TearB, tau);
    float rho = min(hr / max(lerp(hf, 1.0, tear), 1e-3), 1.0);
    // Roche-Überlauf (roter Riese): Gas, das sich bald löst, gleitet vorher über die Oberfläche zur L1-Spitze und verlässt
    // den Stern durch diese „Düse“ – so wird der Strom schmal und dicht statt breit gefächert
    if (S_Kind < 0.5)
    {
        float near = saturate((psi - thr * 0.97) / (thr * 0.03 + 1e-4)) * (1.0 - tear);
        n = normalize(lerp(n, float3(1, 0, 0), 0.9 * near));
        c = n.x;
        rho = lerp(rho, 1.0, near);
    }
    float cp = max(c, 0.0), c4 = cp * cp * cp * cp;
    float shape = 0.98 + 0.07 * c * c + nose * (0.12 * c4 + 0.05 * c4 * c4 * c4 * c4) - 0.05 * n.y * n.y;
    // roter Riese: Tropfenform, deren Spitze genau bis zum Lagrange-Punkt L1 reicht – dort setzt der Strom nahtlos an
    if (S_Kind < 0.5)
    {
        float dTip = max(a - B.z, 1.9 * R);                           // Spitze: am L1-Punkt, mindestens 1,6 R (deutlicher Tropfen)
        float kT = max(dTip / (R * (1.0 + st)) - shape, 0.0);
        float u = 0.5 + 0.5 * c, u2 = u * u, u8 = u2 * u2 * u2 * u2;
        shape = shape * (1.0 - 0.06 * u2 * (1.0 - tear)) + kT * (0.45 * u2 + 0.55 * u8) * (1.0 - tear);   // hinten rund, zur Spitze verjüngt
    }
    float3 d = R * rho * shape * n;                       // lokal: x zum Loch, y oben, z in Bahnrichtung
    float s1 = 1.0 + st, sq = rsqrt(s1);
    // beim Zerreißen drücken die Gezeiten den Stern senkrecht zur Bahnebene zusammen („Pancake“) → flache Spaghetti
    return C + eH * (d.x * s1) + float3(0, 1, 0) * (d.y * sq * lerp(1.0, S_Kind < 0.5 ? 0.6 : 0.8, tear)) + eT * (d.z * sq);
}

float3 accel(float3 p, float tau)
{
    float r = max(length(p), 1.02);
    float3 acc = -S_M / ((r - 1.0) * (r - 1.0) * r) * p;                  // Paczyński-Wiita
    float4 A, B; tabAt(tau, A, B);
    if (B.w > 1e-4)
    {
        float3 C = float3(A.x * cos(A.y), 0.0, A.x * sin(A.y));
        float3 d = p - C;
        float e2 = dot(d, d) + 0.36 * A.z * A.z;                         // Reststern (weich, ≈ Sternradius)
        // blauer Riese: der Strahlungsdruck seines UV-Lichts hebt die Anziehung für das Windgas fast auf (sonst bliebe der
        // Wind als Wolke um den Stern hängen)
        acc -= S_M * B.w * (S_Kind < 0.5 ? 1.0 : 0.08) * d / (e2 * sqrt(e2));
    }
    return acc;
}

float starTemp(float3 p, float rho, bool free)
{
    if (!free) return S_Teff * (0.92 + 0.35 * (1.0 - rho) * (1.0 - rho));    // innen heißer → Randverdunkelung von selbst
    float r = length(p);
    float shock = exp(-(r - S_RAcc * 1.25) * (r - S_RAcc * 1.25) / 30.0);        // Aufprall auf den Scheibenrand
    return max(S_Teff * 0.9, 7000.0 * pow(6.0 / max(r, 2.0), 1.2)) + 5500.0 * shock;   // + Kompression beim Einsturz
}

// Eintrag mit Zeltfunktion über K³ Zellen (K = 3: gebundenes Gas, K = 4: freies, ausgedehntes Gas)
void starSplatK(float3 p, float w, float T, float bound, int K, float RAD)
{
    float3 g = (p - S_BoxMin.xyz) * S_BoxInv.xyz - 0.5;
    int3 i0 = K == 3 ? (int3)floor(g + 0.5) - 1 : (int3)floor(g) - 1;
    float wx[4], wy[4], wz[4]; float sx = 0, sy = 0, sz = 0;
    [unroll] for (int k = 0; k < 4; ++k)
    {
        float3 dd = abs((float3)(i0 + k) - g);
        bool on = k < K;
        wx[k] = on ? max(RAD - dd.x, 0.0) : 0.0; wy[k] = on ? max(RAD - dd.y, 0.0) : 0.0; wz[k] = on ? max(RAD - dd.z, 0.0) : 0.0;
        sx += wx[k]; sy += wy[k]; sz += wz[k];
    }
    float norm = w / max(sx * sy * sz, 1e-6);
    [loop] for (int z = 0; z < K; ++z)
    [loop] for (int y = 0; y < K; ++y)
    [unroll] for (int x = 0; x < 4; ++x)
    {
        int3 c = i0 + int3(x, y, z);
        float wt = wx[x] * wy[y] * wz[z] * norm;
        if (wt < 1e-4 || any(c < 0) || c.x >= (int)S_NX || c.y >= (int)S_NY || c.z >= (int)S_NZ) continue;
        uint idx = ((c.z * S_NY + c.y) * S_NX + c.x) * 3;
        InterlockedAdd(StarAcc[idx], (uint)(wt * 4096.0 + 0.5));
        InterlockedAdd(StarAcc[idx + 1], (uint)(wt * T * 16.0 + 0.5));
        if (bound > 0.0) InterlockedAdd(StarAcc[idx + 2], (uint)(wt * 4096.0 * bound + 0.5));
    }
}

void starSplat3(float3 p, float w, float T) { starSplatK(p, w, T, 1.0, 4, 2.0); }
void starSplat4(float3 p, float w, float T) { starSplatK(p, w, T, 0.0, 4, 2.0); }

void starStep(uint i, out float3 bp, out bool bon)
{
    bp = 0; bon = false;
    uint L = S_Lat;
    if (i >= L * L * L) return;
    float3 h = latticePos(i);
    float hr = length(h);
    if (hr > 1.0) return;                                     // außerhalb der Kugel: unbenutzt
    float4 P = StarP[2 * i], V = StarP[2 * i + 1];
    if (S_BoxMin.w > 0.5) { P = 0; V = 0; }
    float psi = hr * hr * hr * looseF(h.x / max(hr, 1e-5)) * (0.94 + 0.12 * rnd(hash(i * 747796405u + 2891336453u) ^ 0x27d4eb2du));
    float tau = S_TauNow;
    if (P.w < 0.5)
    {
        float tRel = releaseTau(psi);
        if (tau < tRel)
        {
            // gebunden: Ort folgt dem Stern
            float3 p = boundPos(h, psi, tau);
            float4 A, B; tabAt(tau, A, B);
            float hf = min(pow(max(A.w, 0.0) / looseF(h.x / max(hr, 1e-5)), 0.3333333), 1.0);
            float rho = saturate(hr / max(lerp(hf, 1.0, Sm(S_TearA, S_TearB, tau)), 1e-3));
            starSplat3(p, 1.0, starTemp(p, rho, false));
            bp = p; bon = true;
            return;
        }
        // eben frei geworden: Ort und Tempo des gebundenen Teilchens zu diesem Zeitpunkt, dazu Ausströmen
        // Tempo: Mitrotation mit der Bahn (gebundene Rotation) + Dehnung entlang der Achse zum Loch. Das Gleiten zur Düse und
        // das Nachführen der Oberfläche laufen im Zeitraffer und gehören nicht dazu (sonst ein unphysikalischer Schub)
        float3 p0 = boundPos(h, psi, tRel);
        float4 A, B, A2, B2; tabAt(tRel, A, B); tabAt(tRel + 0.5, A2, B2);
        float om = (A2.y - A.y) / (0.5 * S_K2);
        // beim Zerreißen fällt die Anziehung des Sterns weg: die Trümmer laufen etwa mit Kreisbahntempo um das Loch weiter
        om = lerp(om, sqrt(S_M * A.x) / ((A.x - 1.0) * A.x), Sm(S_TearA, S_TearB, tRel));
        float3 C = float3(A.x * cos(A.y), 0.0, A.x * sin(A.y));
        float3 eH = -C / max(A.x, 1e-3);
        float3 v = om * float3(-p0.z, 0.0, p0.x);
        float al = dot(p0 - C, eH);
        v += eH * al * (B2.x - B.x) / (0.5 * S_K2) / (1.0 + B.x) * 0.5;
        float3 nrm = normalize(p0 - C);
        // roter Riese (Roche-Überlauf): das Gas verlässt den Stern durch den Lagrange-Punkt L1, ruhend im mitrotierenden
        // System – dort halten sich die Anziehung von Stern und Loch die Waage; ab dem Zerreißen löst sich der ganze Körper
        if (S_Kind < 0.5)
        {
            float tr = Sm(S_TearA - 20.0, S_TearB, tRel);
            uint hj = hash(i * 1597334677u + 3u);
            float3 jit = (float3(rnd(hj), rnd(hj ^ 0x51ED270Bu), rnd(hj ^ 0x3C6EF372u)) - 0.5) * A.z * float3(0.16, 0.08, 0.16);
            float3 pL1 = C + eH * max(A.x - B.z, 1.9 * A.z) + jit - eH * dot(jit, eH);   // an der Spitze des Tropfens
            float3 vL1 = om * float3(-pL1.z, 0.0, pL1.x);
            p0 = lerp(pL1, p0, tr);
            v = lerp(vL1, v, tr);
        }
        v += eH * S_Release * (S_Kind < 0.5 ? 2.5 : 3.0) + nrm * S_Wind;   // kleiner Schub: Corioliskraft krümmt den Strom
        {
            uint hv = hash(i * 2654435761u + 911u);
            float3 rv = float3(rnd(hv), rnd(hv ^ 0x68E31DA4u), rnd(hv ^ 0xB5297A4Du)) * 2.0 - 1.0;
            float vorb = length(v);
            v += rv * vorb * (S_Kind < 0.5 ? 0.06 : 0.07) * float3(1.0, 0.6, 1.0);
        }
        P = float4(p0, 1.0); V = float4(v, tRel);
    }
    if (P.w > 2.9) return;                                    // ins Loch gestürzt bzw. davongeflogen
    // ballistisch weiter: Leapfrog mit Schrittweite nach Abstand (nahe am Loch feiner), höchstens 4000 Schritte je Bild
    float3 x = P.xyz, v = V.xyz;
    float tp = V.w;
    float state = P.w;
    [loop] for (int k = 0; k < 4000 && tp < tau - 1e-5; ++k)
    {
        float r = length(x);
        float hp = clamp(0.035 * r * sqrt(r), 0.05, 0.6);            // in r_s/c
        float dtau = min(hp / S_K2, tau - tp);
        hp = dtau * S_K2;
        float3 a1 = accel(x, tp);
        v += 0.5 * hp * a1;
        x += hp * v;
        float3 a2 = accel(x, tp + dtau);
        v += 0.5 * hp * a2;
        // turbulente Durchmischung (Zufallsstöße alle ≈ 2 r_s/c): der Strom weitet sich auf, zerfasert und wird diffuser
        if (floor(tp * 0.25) != floor((tp + dtau) * 0.25))
        {
            uint hk = hash(i * 0x9E3779B9u ^ (uint)(int)floor((tp + dtau) * 0.25) * 0x85EBCA6Bu);
            // erst mit Abstand vom Stern (an der Düse würde sonst eine Wolke aufquellen)
            float4 Ak, Bk; tabAt(tp, Ak, Bk);
            float3 Ck = float3(Ak.x * cos(Ak.y), 0.0, Ak.x * sin(Ak.y));
            float away = saturate((length(x - Ck) - (Ak.x - Bk.z) * 1.15) / max(Ak.z, 1.0));
            v += (float3(rnd(hk), rnd(hk ^ 0x68E31DA4u), rnd(hk ^ 0xB5297A4Du)) - 0.5) * float3(1.0, 0.5, 1.0) * (S_Kind < 0.5 ? 0.0032 : 0.0022) * away;
        }
        tp += dtau;
        r = length(x);
        if (state < 1.5 && r < S_RAcc) state = 2.0 + tp / 1000.0;    // erreicht die Scheibe (Zeitpunkt merken)
        if (r < S_RPlunge || r > 260.0) { state = 3.0; break; }
        // fällt das Gas in den (noch intakten) Stern zurück, gehört es wieder zu ihm – ohne Druck würde es hindurchfliegen
        if (tp < S_TearA && (k & 7) == 0)
        {
            float4 A, B; tabAt(tp, A, B);
            float3 C = float3(A.x * cos(A.y), 0.0, A.x * sin(A.y)), eH = -C / max(A.x, 1e-3);
            float3 q = x - C; float al = dot(q, eH); float3 pe = q - al * eH;
            float s1 = 1.0 + B.x;
            if (al * al / (s1 * s1) + dot(pe, pe) * s1 < 0.85 * A.z * A.z) { state = 3.0; break; }
        }
    }
    StarP[2 * i] = float4(x, state); StarP[2 * i + 1] = float4(v, tp);
    if (state > 2.9) return;
    // in der Scheibe angekommenes Gas löst sich nach und nach in ihr auf (übernimmt die Gasströmung)
    float w = state < 1.5 ? 1.0 : exp(-(tau - (state - 2.0) * 1000.0) * S_K2 / S_Fade);
    w *= Sm(S_RPlunge, S_RPlunge + 1.5, length(x)) * (1.0 - Sm(190.0, 255.0, length(x)));   // weit draußen ausblenden
    // freies Gas dehnt sich aus: breiter eingetragen und entlang der Bahn verschmiert (zwei Stellen) → zusammenhängende Fäden
    bp = x; bon = w > 0.01;
    if (w > 0.01)
    {
        float T = starTemp(x, 1.0, true);
        starSplat4(x, 0.5 * w, T);
        starSplat4(x - v * 1.8, 0.5 * w, T);
    }
}

[numthreads(256, 1, 1)]
void starSim(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i < BX * BY * BZ) Bricks[i] = 0;
    float3 bp; bool bon;
    starStep(i, bp, bon);
    boxAdd(bp, bon);
}

[numthreads(8, 4, 8)]
void starResolve(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= S_NX || id.y >= S_NY || id.z >= S_NZ) return;
    uint idx = ((id.z * S_NY + id.y) * S_NX + id.x) * 3;
    uint a0 = StarAcc[idx], a1 = StarAcc[idx + 1], a2 = StarAcc[idx + 2];
    StarAcc[idx] = 0; StarAcc[idx + 1] = 0; StarAcc[idx + 2] = 0;
    float dens = a0 / 4096.0;
    float T = a0 > 0 ? a1 * 256.0 / a0 : 0.0;
    StarVol[id] = float4(dens, T, a0 > 0 ? saturate((float)a2 / a0) : 0.0, 0.0);
    if (dens > 0.003)
    {
        // Block belegen – an Blockrändern auch den Nachbarn (das lineare Filtern liest eine Zelle hinüber)
        int3 b = (int3)(id / 8), m = (int3)(id % 8);
        int3 lo = b - (m == 0 ? 1 : 0), hi = b + (m == 7 ? 1 : 0);
        for (int z = lo.z; z <= hi.z; ++z)
            for (int y = lo.y; y <= hi.y; ++y)
                for (int x = lo.x; x <= hi.x; ++x)
                    if (x >= 0 && y >= 0 && z >= 0 && x < (int)BX && y < (int)BY && z < (int)BZ)
                        Bricks[(z * BY + y) * BX + x] = 1;
    }
}
#endif

// ------------------------------------------------------------------------------------------------ Sternenleben
// Die Teilchen hängen nur vom Fortschritt der Phase ab (analytisch je Index) – so lässt sich beliebig spulen.
#if LIFE
cbuffer LifeCb : register(b0)
{
    uint   L_N, L_Look, L_Seed, L_Pad;
    float  L_Prog, L_Time, L_Rs, L_Bip;          // Fortschritt, Zeit, Sternradius, Bipolarität (Nebel)
    float4 L_BoxMin, L_BoxInv;                    // Volumen
    float4 L_P;                                   // Nebelradius, Supernova-Radius, Temperatur des Auswurfs, Hülle (Protostern)
    uint   L_NX, L_NY, L_NZ, L_Pad2;
};
RWStructuredBuffer<uint> LAcc    : register(u1);
RWStructuredBuffer<uint> LBricks : register(u3);

void lifeSplat(float3 p, float w, float T, float key)
{
    float3 g = (p - L_BoxMin.xyz) * L_BoxInv.xyz - 0.5;
    int3 i0 = (int3)floor(g + 0.5) - 1;
    float wx[3], wy[3], wz[3]; float sx = 0, sy = 0, sz = 0;
    [unroll] for (int k = 0; k < 3; ++k)
    {
        float3 dd = abs((float3)(i0 + k) - g);
        wx[k] = max(1.5 - dd.x, 0.0); wy[k] = max(1.5 - dd.y, 0.0); wz[k] = max(1.5 - dd.z, 0.0);
        sx += wx[k]; sy += wy[k]; sz += wz[k];
    }
    float norm = w / max(sx * sy * sz, 1e-6);
    [unroll] for (int z = 0; z < 3; ++z)
    [unroll] for (int y = 0; y < 3; ++y)
    [unroll] for (int x = 0; x < 3; ++x)
    {
        int3 c = i0 + int3(x, y, z);
        float wt = wx[x] * wy[y] * wz[z] * norm;
        if (wt < 1e-4 || any(c < 0) || c.x >= (int)L_NX || c.y >= (int)L_NY || c.z >= (int)L_NZ) continue;
        uint idx = ((c.z * L_NY + c.y) * L_NX + c.x) * 3;
        InterlockedAdd(LAcc[idx], (uint)(wt * 4096.0 + 0.5));
        InterlockedAdd(LAcc[idx + 1], (uint)(wt * T * 16.0 + 0.5));
        InterlockedAdd(LAcc[idx + 2], (uint)(wt * 4096.0 * key + 0.5));
    }
}

float3 rdir(uint h) { float z = rnd(h) * 2.0 - 1.0, a = rnd(h ^ 0x9E3779B9u) * 6.2831853; float s = sqrt(1.0 - z * z); return float3(s * cos(a), z, s * sin(a)); }
float gauss(uint h) { return sqrt(-2.0 * log(max(rnd(h), 1e-6))) * cos(6.2831853 * rnd(h ^ 0x51ED270Bu)); }

[numthreads(256, 1, 1)]
void lifeSim(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    uint nb = ((L_NX + 7) / 8) * ((L_NY + 7) / 8) * ((L_NZ + 7) / 8);
    if (i < nb) LBricks[i] = 0;
    if (i >= L_N) return;
    uint h = hash(i * 747796405u + 2891336453u);
    float s = L_Prog, t = L_Time;
    float B = L_BoxInv.w > 0.0 ? L_BoxInv.w : 46.0;                    // halbe Kantenlänge des Volumens
    float3 p; float w = 1.0, T = 30.0, key = 0.0;
    if (L_Look == 0)
    {
        // Molekülwolke: Staubsäulen, die zum Licht der jungen Nachbarsterne zeigen (Photoverdampfung formt sie), dazu
        // zerrissene Fetzen; mit der Zeit kollabiert der dichteste Klumpen in der Mitte zum Protostern
        float3 La = normalize(float3(0.8, 0.55, 0.25));
        uint k = i % 160;
        if (rnd(h ^ 0x51u) < 0.75) k = i % 7;                              // der Großteil des Gases steckt in den Säulen
        bool diffuse = rnd(h ^ 0x77u) < 0.12;                              // dünnes, leuchtendes Gas ringsum
        uint hc = hash(k * 2654435761u + 7u);
        float3 base;
        float len, wid;
        if (k < 7)
        {
            // drei Säulen, deutlich getrennt: Fuß unten (breit), Spitze oben zum Licht
            uint kk = k % 3;
            base = float3(-0.42 + 0.4 * kk + 0.06 * rnd(hc), -0.8, (rnd(hc ^ 2u) - 0.5) * 0.3) * B;
            len = B * (1.0 + 0.3 * (kk == 1 ? 1.0 : rnd(hc ^ 3u)) - 0.35 * (kk == 2 ? 1.0 : 0.0)); wid = B * (0.11 + 0.03 * rnd(hc ^ 4u));
        }
        else
        {
            base = rdir(hc) * B * 0.75 * pow(rnd(hc ^ 3u), 0.5);
            len = B * 0.15 * rnd(hc ^ 5u); wid = B * (0.03 + 0.06 * rnd(hc ^ 4u));
        }
        float u = pow(rnd(h), k < 7 ? 0.8 : 1.0);
        float3 axis = k < 7 ? normalize(float3(0.25, 1.0, 0.05) + (float3(rnd(hc ^ 6u), 0.0, rnd(hc ^ 8u)) - 0.5) * 0.25) : normalize(La + (float3(rnd(hc ^ 6u), rnd(hc ^ 7u), rnd(hc ^ 8u)) - 0.5) * 0.5);
        float taper = k < 7 ? (1.0 - 0.6 * u) : 1.0;
        float3 off = float3(gauss(h ^ 1u), gauss(h ^ 2u), gauss(h ^ 3u)) * wid * taper;
        p = base + axis * u * len + off;
        if (k < 7 && u > 0.9) p += off * 1.5;                             // aufgefaserte Spitze
        // Verwirbelung (pseudo-Curl-Feld) und Kollaps zur Mitte
        p += float3(sin(p.y * 0.08 + t * 0.2), sin(p.z * 0.08 + t * 0.15), sin(p.x * 0.08 + t * 0.17)) * 2.0;
        float fall = lerp(1.0, 0.05 + 0.6 * pow(length(p) / B, 1.5), smoothstep(0.35, 1.0, s));
        p *= fall;
        p.y *= 1.0 - 0.7 * smoothstep(0.6, 1.0, s);
        T = 30.0 + 4000.0 * s * s * exp(-length(p) / (0.06 * B));
        w = k < 7 ? 1.4 : 0.8;
        if (diffuse) { p = (float3(rnd(h ^ 11u), rnd(h ^ 12u), rnd(h ^ 13u)) - 0.5) * 1.9 * B; w = 0.12; }
    }
    else if (L_Look == 1)
    {
        // Protostern: aufgeweitete Staubscheibe (Kepler), Jets mit Knoten, sich lichtende Hülle
        float disk = L_P.x, u = rnd(h ^ 9u);
        if (u < 0.62)
        {
            float rr = L_Rs * 1.5 + disk * pow(rnd(h), 1.3);
            float a = rnd(h ^ 1u) * 6.2831853 + t * 0.8 * pow(10.0 / rr, 1.5);
            float flare = 0.03 + 0.06 * rr / disk;                        // Scheibe wird nach außen dicker (aufgeweitet)
            p = float3(rr * cos(a), gauss(h ^ 2u) * flare * rr, rr * sin(a));
            T = 300.0; key = 0.0; w = 1.3 * L_P.z;
        }
        else if (u < 0.78)
        {
            float side = rnd(h ^ 3u) < 0.5 ? -1.0 : 1.0;
            float y = frac(rnd(h ^ 4u) + t * 0.05) * disk * 2.2 + L_Rs;
            float knot = 0.5 + 0.5 * cos(y * 0.4 - t * 2.0);
            float rad = (0.12 + 0.012 * y) * abs(gauss(h ^ 5u));
            float a = rnd(h ^ 6u) * 6.2831853;
            p = float3(rad * cos(a), side * y, rad * sin(a));
            T = 9000.0; key = 1.0; w = 0.9 * (0.4 + knot) * (1.0 - y / (disk * 2.4)) * L_P.w;
        }
        else
        {
            p = rdir(h ^ 7u) * disk * (0.9 + 0.6 * rnd(h ^ 8u));
            p.y *= 0.8;
            T = 60.0; key = 0.5; w = 0.1 * L_P.y;
        }
    }
    else if (L_Look == 4)
    {
        // Planetarischer Nebel (wie der Helixnebel): dicker Ring, innen eine blaue Blase, am Innenrand des Rings
        // radiale „Kometenknoten“, außen ein schwacher orangefarbener Halo; bei schwereren Sternen zwei Blasen (bipolar)
        float Rb = L_P.x;
        float3 ax = normalize(float3(0.25, 1.0, 0.15));
        float3 e1 = normalize(cross(ax, float3(0, 0, 1))), e2 = cross(ax, e1);
        float u = rnd(h ^ 9u);
        if (u < 0.5)
        {
            float a = rnd(h) * 6.2831853;
            float rr = Rb * (0.78 + 0.3 * pow(rnd(h ^ 1u), 0.7)) * (1.0 + 0.08 * sin(a * 3.0 + 1.0));
            float hgt = gauss(h ^ 2u) * Rb * 0.16;
            p = (e1 * cos(a) + e2 * sin(a)) * rr + ax * hgt + float3(gauss(h ^ 3u), gauss(h ^ 4u), gauss(h ^ 5u)) * Rb * 0.04;
            key = saturate((rr / Rb - 0.75) / 0.35) * 0.7 + 0.3;
        }
        else if (u < 0.65)
        {
            // Kometenknoten: kurze radiale Striche, Kopf innen
            uint kn = hash(i % 900u + 17u);
            float a = rnd(kn) * 6.2831853;
            float3 dr = normalize((e1 * cos(a) + e2 * sin(a)) + ax * gauss(kn ^ 1u) * 0.15);
            float l = rnd(h);
            p = dr * Rb * (0.68 + 0.14 * l) + float3(gauss(h ^ 3u), gauss(h ^ 4u), gauss(h ^ 5u)) * Rb * 0.006 * (1.0 + 2.0 * l);
            key = 0.45; w = 1.6 * (1.0 - l);
        }
        else if (u < 0.85)
        {
            float3 dr = rdir(h);
            float lobe = 1.0 + L_Bip * 0.9 * pow(abs(dot(dr, ax)), 2.0);
            p = dr * Rb * 0.7 * lobe * pow(rnd(h ^ 6u), 0.4);
            key = 0.05; w = 0.6;
        }
        else
        {
            float3 dr = rdir(h);
            p = dr * Rb * (1.2 + 0.35 * rnd(h ^ 7u));
            key = 1.0; w = 0.35;
        }
        T = 10000.0;
    }
    else
    {
        // Supernova-Überrest: dünne Stoßfront außen (Schlüssel 1), innen Klumpen und gekrümmte Filamente aus
        // verschiedenen Elementen (Rayleigh-Taylor-Finger reißen das Material in Strähnen)
        float Rs = L_P.y, u = rnd(h ^ 9u);
        if (u < 0.18)
        {
            float3 dr = rdir(h);
            float rip = 0.03 * sin(dr.x * 13.0 + dr.y * 9.0) * sin(dr.z * 11.0 + 2.0);
            p = dr * Rs * (0.985 + rip + 0.012 * gauss(h ^ 1u));
            key = 1.0; w = 0.8;
        }
        else
        {
            uint cl = hash(i % 160u + 101u);
            float3 c = rdir(cl);
            float3 tA = normalize(cross(c, rdir(cl ^ 5u)));
            float3 tB = cross(c, tA);
            float v = 0.5 + 0.42 * pow(rnd(cl ^ 1u), 0.5);
            float l = gauss(h) * 0.5;
            float curve = 0.25 * l * l;
            float len = Rs * (0.15 + 0.3 * rnd(cl ^ 2u));
            p = c * Rs * (v - curve * 0.15) + tA * l * len + tB * curve * len
              + float3(gauss(h ^ 1u), gauss(h ^ 2u), gauss(h ^ 3u)) * Rs * 0.009;
            float sel = rnd(cl ^ 3u);
            key = sel < 0.3 ? 0.1 : sel < 0.55 ? 0.33 : sel < 0.8 ? 0.58 : 0.82;
            w = 1.2;
        }
        T = L_P.z * (1.15 - 0.3 * length(p) / max(Rs, 1e-3));
    }
    if (L_Look == 4 || L_Look == 7)
    {
        // Verdrillung: um die Achse gedreht, je nach Höhe – leicht spiralige, organische Strukturen
        float tw = (L_Look == 4 ? 0.9 : 0.5) * p.y / max(B, 1e-3);
        float ct = cos(tw), st = sin(tw);
        p = float3(p.x * ct - p.z * st, p.y, p.x * st + p.z * ct);
    }
    lifeSplat(p, w, T, key);
}
#endif
