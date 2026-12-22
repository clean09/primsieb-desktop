namespace PrimSieb.Singularity;

/// <summary>
/// „Sternfresser“: Ein Schwarzes Loch frisst einen Überriesen. Ablauf in vier Phasen:
///  1. Massentransfer – der Stern füllt seine Roche-Grenze und ist zur Tropfenform verzogen. Gas strömt über den inneren
///     Lagrange-Punkt L1 und fällt auf einer von der Corioliskraft gekrümmten Bahn auf den Rand der Scheibe (Aufprallfleck).
///     Beim blauen Überriesen (wie HDE 226868 bei Cygnus X-1) ist es ein breiter, fokussierter Sternwind.
///  2. Spiralflug – die Bahn schrumpft, der Stern wird stärker verformt, der Strom dichter, die Scheibe heller.
///  3. Zerreißen – die Gezeitenkraft übersteigt die Eigengravitation, der Stern wird zum Loch hin gestreckt.
///  4. Spaghettifizierung – der Stern zerfällt in einen Trümmerschlauch aus 64 Testteilchen im Paczyński-Wiita-Potential.
///     Die innere Hälfte ist stärker gebunden und stürzt ein, die äußere läuft hinterher; jeder Einschlag heizt die Scheibe
///     auf – das Aufflackern eines „Tidal Disruption Events“.
/// Der Gasstrom wird je Bild im mitrotierenden Bezugssystem integriert (Schwerkraft beider Körper, Zentrifugal- und
/// Corioliskraft). Maßstab stark verkürzt (in Wahrheit wäre der Stern Millionen Mal größer als das Loch), die Bahnbewegung
/// läuft im Zeitraffer. Alles hängt nur vom Ablauf τ ab (die Trümmer werden beim Zurückspulen neu integriert).
///
/// Gezeichnet wird der Stern aus ≈ 270 000 Gas-Teilchen (Shaders/Particles.hlsl): Jedes Teilchen hat seinen festen Platz
/// im mitrotierenden, gezeitenverformten Stern und wird zu einem festen Zeitpunkt frei – zuerst die äußeren Schichten an der
/// L1-Spitze (Strom), beim Zerreißen der ganze Körper. Freie Teilchen fliegen ballistisch im Feld von Loch und Reststern.
/// Hier entstehen dafür die Tabelle (Bahn, Radius, Streckung, Freigabe-Schwelle je Ablaufschritt) und das Volumen.
/// </summary>
public sealed class GiantStar
{
    public const int MaxNodes = 384, Node0 = 32, Chunk = 16;
    /// <summary>Kantenlänge des Teilchengitters (Lat³ Plätze, davon die in der Kugel benutzt).</summary>
    public const int Lat = 80;
    /// <summary>Stern aus Teilchen (sonst: Fläche + Röhren wie früher).</summary>
    public bool Particles = true;
    const int NStream = 40, NDebris = 96;
    public const double TTransfer = 170, TSpiral = 220, TTear = 45, TDebris = 340;
    public const double Total = TTransfer + TSpiral + TTear + TDebris;
    const double TDisrupt = TTransfer + TSpiral + TTear;
    const double K = 4.0;                                       // Zeitraffer der Bahnbewegung gegenüber der Scheibe
    const double M = 0.5;                                       // GM des Lochs (r_s = 1, c = 1)
    const double RJoin = 17.5;                                  // Strom trifft den Scheibenrand
    /// <summary>Gasströmung aktiv: der Strom und die einfallenden Trümmer werden im Gitter gerechnet statt als Röhren.</summary>
    public bool Hydro;
    /// <summary>Gasmenge (Regler „Gasmenge der Scheibe“).</summary>
    public double Amount = 1;
    const double RAccrete = 12.0;                               // Trümmer erreichen die Scheibe (zählen ab da als eingefangen)
    const double RPlunge = 2.2;                                 // innerhalb der innersten stabilen Bahn stürzt das Gas ins Loch
    double _xL1;                                                // innerer Lagrange-Punkt (Abstand vom Loch, Gitter-Einheiten)

    /// <summary>Q = Masse Stern / Loch, A0/AEnd = Bahnradius am Anfang/beim Zerreißen, Fill = Anteil der Roche-Grenze.</summary>
    sealed record Kind(string Name, double Q, double A0, double AEnd, double Fill, double Teff, double Bright, double Nose,
                       double HaloS, double HaloH, double HaloT, double W0, double W1, double Dens, double T0, double T1,
                       double I0, double I1, double Release, double EdgeS, double EdgeH);

    static readonly Kind[] Kinds =
    {
        new("Roter Überriese", 0.6, 90, 52, 1.00, 3300, 1.8, 1.00, 0.010, 0.07, 2300, 1.7, 1.2, 1.0, 3300, 7000, 0.25, 1.1, 0.004, 0.022, 0.07),
        new("Blauer Überriese", 1.0, 78, 48, 0.82, 27000, 2.1, 0.35, 0.005, 0.30, 25000, 5.5, 3.6, 0.07, 25000, 32000, 2.2, 3.0, 0.012, 0.010, 0.035),
    };

    public int KindIndex { get; private set; }
    Kind P => Kinds[KindIndex];
    public string KindName => P.Name;
    /// <summary>Ablauf in Zeit-Einheiten der Szene (0 … <see cref="Total"/>).</summary>
    public double Tau;
    public double Progress => Math.Clamp(Tau / Total, 0, 1);

    /// <summary>Ergebnis für Scheibe und Anzeige.</summary>
    public double GlowBoost = 1, TempBoost = 1;
    /// <summary>Die Scheibe wächst mit dem eingefangenen Gas (Außenrand in r_s), wird dichter; bei zu viel Zufluss bläst das
    /// Loch den Überschuss in Jets aus (Eddington-Grenze überschritten).</summary>
    public double DiskOuter = 18, DensityBoost = 1, JetOut, Inflow;
    public string Phase = "", Info = "";

    double[] _phi;                                              // Bahnwinkel über τ
    const double PhiStep = 0.5;
    double _impR = RJoin, _impAng;                              // Aufprallpunkt des Stroms (mitrotierend)
    double _rJoin = RJoin;                                      // Scheibenrand in Welt-Einheiten (wächst mit)
    /// <summary>Masse des Lochs im Verhältnis zum Anfang: jedes geschluckte Gas macht es schwerer, der Schatten wächst.</summary>
    public double MassFactor = 1;

    // Trümmer (Bahnebene y = 0 → zweidimensional)
    readonly double[] _x = new double[NDebris], _z = new double[NDebris], _vx = new double[NDebris], _vz = new double[NDebris];
    readonly double[] _w0 = new double[NDebris], _accTau = new double[NDebris], _accR = new double[NDebris], _accPhi = new double[NDebris];
    readonly bool[] _dead = new bool[NDebris];                  // ins Loch gestürzt (aus der Rechnung entfernt)
    readonly bool[] _acc = new bool[NDebris];                   // hat die Scheibe erreicht (kreist aber weiter, bis es sich einordnet)
    double _dTau = -1, _l0 = 1;

    public GiantStar(int kind = 0) => SetKind(kind);

    /// <summary>Masse des Lochs zu Beginn dieses Sterns (wächst im Endlos-Modus von Stern zu Stern weiter, höchstens 3-fach).</summary>
    public double MassBase = 1;

    /// <summary>Endlos-Modus: nächster Stern, Scheibe und Lochmasse bleiben (abwechselnd rot und blau).</summary>
    public void NextStar()
    {
        double m = MassFactor;
        SetKind(1 - KindIndex);
        MassBase = Math.Min(3, m);
    }

    public void SetKind(int kind)
    {
        KindIndex = Math.Clamp(kind, 0, Kinds.Length - 1);
        Tau = 0;
        _dTau = -1;
        MassBase = 1;
        _phi = new double[(int)(Total / PhiStep) + 2];
        for (int i = 1; i < _phi.Length; i++)
        {
            double t = (i - 0.5) * PhiStep;
            _phi[i] = _phi[i - 1] + 2 * K * Omega(A(t)) * PhiStep;
        }
        BuildParticleTable();
    }

    // ------------------------------------------------------------------------------------------------ Teilchen-Stern
    /// <summary>Tabelle für den Shader: je Ablaufschritt (a, φ, R, Schwelle) (Streckung, Spitze, –, Restmasse).</summary>
    public float[] ParticleTable = Array.Empty<float>();
    public int TableVersion { get; private set; } = -1;
    static int _tableCounter;

    static uint Hash(uint x) { unchecked { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; } }
    static float Rnd(uint x) => (Hash(x) & 0xFFFFFF) / 16777216f;
    double LooseF(double c) => KindIndex == 0 ? 0.45 + 0.55 * Math.Pow(Math.Max(c, 0), 6) + 0.25 * Math.Pow(Math.Max(-c, 0), 6)
                                              : 0.45 + 0.55 * Math.Max(c, 0) * Math.Max(c, 0) * Math.Max(c, 0);

    /// <summary>Anteil des Sterns, der bis τ frei geworden ist: im Massentransfer ∝ ∫Ṁ dτ, beim Zerreißen der Rest.</summary>
    double[] _released = Array.Empty<double>();
    double ReleasedAt(double t) { int k = Math.Clamp((int)(t / PhiStep), 0, _released.Length - 1); return _released.Length == 0 ? 0 : _released[k]; }

    /// <summary>Innerer Lagrange-Punkt (Abstand vom Loch) für den Bahnradius a – Gleichgewicht im mitrotierenden System.</summary>
    double XL1(double a)
    {
        double q = P.Q, om2 = M * (1 + q) / (a * a * a), xc = a * q / (1 + q);
        double F(double x) => -M / ((x - 1) * (x - 1)) + M * q / ((a - x) * (a - x)) + om2 * (x - xc);
        double lo = 3, hi = a - 0.5;
        for (int i = 0; i < 60; i++) { double m = 0.5 * (lo + hi); if (F(m) < 0) lo = m; else hi = m; }
        return 0.5 * (lo + hi);
    }

    void BuildParticleTable()
    {
        // Lockerheit ψ aller Teilchen (gleiche Formeln und Zufallszahlen wie im Shader) → Schwelle, ab der ein gewünschter
        // Anteil frei ist: wird ψ größer als die Schwelle, löst sich das Teilchen
        var psi = new List<float>(300_000);
        for (uint i = 0; i < (uint)(Lat * Lat * Lat); i++)
        {
            uint ix = i % Lat, iy = i / Lat % Lat, iz = i / (Lat * Lat);
            uint h = Hash(unchecked(i * 747796405u + 2891336453u));
            float jx = Rnd(h) - 0.5f, jy = Rnd(h ^ 0x9E3779B9u) - 0.5f, jz = Rnd(h ^ 0x85EBCA6Bu) - 0.5f;
            float x = (ix + 0.5f + 0.8f * jx) / Lat * 2 - 1, y = (iy + 0.5f + 0.8f * jy) / Lat * 2 - 1, z = (iz + 0.5f + 0.8f * jz) / Lat * 2 - 1;
            float hr = MathF.Sqrt(x * x + y * y + z * z);
            if (hr > 1) continue;
            psi.Add((float)(hr * hr * hr * LooseF(x / Math.Max(hr, 1e-5f)) * (0.94f + 0.12f * Rnd(Hash(unchecked(i * 747796405u + 2891336453u)) ^ 0x27d4eb2du))));
        }
        psi.Sort();
        int N = psi.Count, nt = _phi.Length;
        double fs = KindIndex == 0 ? 0.10 : 0.16, tA = TTransfer + TSpiral;
        var cum = new double[nt];
        double Burst(double t) => Math.Max(0.15, 1 + 0.55 * Math.Sin(t * 0.21) * Math.Sin(t * 0.077 + 1.3) + 0.35 * Math.Sin(t * 0.53 + 0.4));
        for (int k = 1; k < nt; k++) { double t = (k - 0.5) * PhiStep; cum[k] = cum[k - 1] + Mdot(t) * Burst(t) * PhiStep; }
        double cumA = cum[Math.Min((int)(tA / PhiStep), nt - 1)];
        _released = new double[nt];
        var tab = new float[nt * 8];
        for (int k = 0; k < nt; k++)
        {
            double t = k * PhiStep;
            double fr = t <= tA ? fs * cum[k] / cumA : fs + (1 - fs) * Math.Pow(S(tA, TDisrupt, t), 1.3);
            fr = Math.Clamp(fr, 0, 1);
            _released[k] = fr;
            double thr = fr <= 1e-6 ? psi[N - 1] + 1e-4 : fr >= 0.9999 ? -1 : psi[Math.Clamp(N - 1 - (int)(fr * N), 0, N - 1)];
            int b = 8 * k;
            tab[b] = (float)A(t); tab[b + 1] = (float)Phi(t); tab[b + 2] = (float)Radius(t); tab[b + 3] = (float)thr;
            tab[b + 4] = (float)Stretch(t); tab[b + 5] = (float)(P.Nose * (1 + 0.6 * S(TTransfer, TDisrupt, t)));
            tab[b + 6] = (float)XL1(A(t)); tab[b + 7] = (float)(P.Q * (1 - fr) * (1 - S(TDisrupt, TDisrupt + 30, t)));
        }
        ParticleTable = tab;
        TableVersion = Interlocked.Increment(ref _tableCounter);
    }

    /// <summary>Teilchen-Stern für das nächste Bild: Ablauf, Kennwerte und das Volumen (Hüllquader in Gitter-Einheiten).</summary>
    public void FillParticles(SingRenderer r)
    {
        var st = r.Star;
        st.On = Particles;
        if (!Particles) return;
        double tau = Math.Clamp(Tau, 0, Total);
        st.Tau = tau; st.K2 = 2 * K; st.Teff = P.Teff; st.Bright = P.Bright; st.Kind = KindIndex; st.Q = P.Q;
        st.Release = P.Release; st.Wind = KindIndex == 1 ? 0.004 : 0.003; st.TearA = TTransfer + TSpiral; st.TearB = TDisrupt;
        st.Table = ParticleTable; st.TableVersion = TableVersion; st.TableLen = _phi.Length; st.TabStep = PhiStep;
        st.MassFactor = MassFactor;
        double R = Radius(tau);
        st.L0 = 2 * R / Lat;
        // Hüllquader: Stern (gestreckt), Strom bis in die Scheibe, eingefangenes Gas, Trümmer
        double x0 = double.MaxValue, x1 = double.MinValue, z0 = double.MaxValue, z1 = double.MinValue, yh = 6;
        void Add(double x, double z, double m) { x0 = Math.Min(x0, x - m); x1 = Math.Max(x1, x + m); z0 = Math.Min(z0, z - m); z1 = Math.Max(z1, z + m); }
        double a = A(tau), ph = Phi(tau), str = Stretch(tau);
        double tear = S(TTransfer + TSpiral, TDisrupt, tau);
        if (tau < TDisrupt + 40)
        {
            double rb = R * (1.4 + 0.31 * P.Nose) * (1 + str) * (1 + 0.8 * tear) + 3;
            Add(a * Math.Cos(ph), a * Math.Sin(ph), rb);
            yh = Math.Max(yh, R * 1.15 + 3);
        }
        if (ReleasedAt(tau) > 0.001 && tau < TDisrupt + 120)
        {
            Add(0, 0, RAccrete + 4);
            foreach (var (x, z) in _streamWorld) Add(x, z, R * 0.3 + 3);
        }
        if (tau >= TDisrupt)
        {
            yh = Math.Max(yh, R * 0.9 + 3);
            for (int i = 0; i < NDebris; i++)
                if (!_dead[i] && (!_acc[i] || tau - _accTau[i] < 40)) Add(_x[i], _z[i], R * 0.45 + 4);
        }
        // was die GPU zuletzt tatsächlich gemessen hat (etwas großzügiger, die Teilchen laufen weiter)
        if (st.Measured && st.MeasuredMax.X > st.MeasuredMin.X)
        {
            double mx = 0.08 * (st.MeasuredMax.X - st.MeasuredMin.X) + 4, mz = 0.08 * (st.MeasuredMax.Z - st.MeasuredMin.Z) + 4;
            x0 = Math.Min(x0, st.MeasuredMin.X - mx); x1 = Math.Max(x1, st.MeasuredMax.X + mx);
            z0 = Math.Min(z0, st.MeasuredMin.Z - mz); z1 = Math.Max(z1, st.MeasuredMax.Z + mz);
            yh = Math.Max(yh, Math.Max(-st.MeasuredMin.Y, st.MeasuredMax.Y) * 1.08 + 2);
        }
        if (x0 > x1) { x0 = -10; x1 = 10; z0 = -10; z1 = 10; }
        const double Cap = 262;
        yh = Math.Min(yh, 120);
        st.BoxMin = new((float)Math.Max(x0, -Cap), (float)-yh, (float)Math.Max(z0, -Cap));
        st.BoxMax = new((float)Math.Min(x1, Cap), (float)yh, (float)Math.Min(z1, Cap));
    }
    readonly List<(double x, double z)> _streamWorld = new();

    // ------------------------------------------------------------------------------------------------ Verlauf
    static double S(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }

    double A(double t) => P.A0 + (P.AEnd - P.A0) * S(TTransfer, TTransfer + TSpiral, t);
    double Omega(double a) => Math.Sqrt(M * (1 + P.Q) / (a * a * a));
    double Phi(double t)
    {
        double f = Math.Clamp(t, 0, Total) / PhiStep;
        int i = Math.Min((int)f, _phi.Length - 2);
        return _phi[i] + (_phi[i + 1] - _phi[i]) * (f - i);
    }
    /// <summary>Roche-Grenze nach Eggleton (1983): Radius der volumengleichen Kugel.</summary>
    double RocheLobe(double a) { double q3 = Math.Cbrt(P.Q), q23 = q3 * q3; return a * 0.49 * q23 / (0.6 * q23 + Math.Log(1 + q3)); }
    /// <summary>Streckung, begrenzt so, dass die Spitze des Sterns nicht bis ans Loch reicht (höchstens 80 % des Abstands).</summary>
    double Stretch(double t)
    {
        double a = A(t), R = Radius(t), nose = P.Nose * (1 + 0.6 * S(TTransfer, TDisrupt, t));
        double max = 0.8 * a / (R * (1.05 + 0.31 * nose)) - 1;
        return Math.Clamp(StretchRaw(t), 0, Math.Max(max, 0));
    }

    double Radius(double t) => RocheLobe(A(t)) * P.Fill * (1 - 0.12 * S(TTransfer, TDisrupt, t));
    /// <summary>Gezeitenverformung: wächst schon im Spiralflug langsam, beim Zerreißen stark (länglicher Körper vor dem Strom).</summary>
    static double StretchRaw(double t) => 0.35 * S(TTransfer, TTransfer + TSpiral, t) + 1.6 * Math.Pow(S(TTransfer + TSpiral, TDisrupt, t), 1.5);
    static double Mdot(double t) =>
        t < TTransfer ? 0.6 + 0.2 * t / TTransfer
        : t < TTransfer + TSpiral ? 0.8 + 1.4 * S(TTransfer, TTransfer + TSpiral, t)
        : t < TDisrupt ? 2.2 + 1.5 * S(TTransfer + TSpiral, TDisrupt, t)
        : 3.7 * (1 - S(TDisrupt, TDisrupt + 10, t));

    static double Wrap(double a) => a - 2 * Math.PI * Math.Floor((a + Math.PI) / (2 * Math.PI));

    // ------------------------------------------------------------------------------------------------ Ausgabe
    static void Set(float[] o, int i, double x, double y, double z, double w)
    {
        o[4 * i] = (float)x; o[4 * i + 1] = (float)y; o[4 * i + 2] = (float)z; o[4 * i + 3] = (float)w;
    }

    /// <summary>Objektdaten für den Shader schreiben und eigene Aufprallflecken an hot anhängen (ab nHot).</summary>
    /// <summary>
    /// Jet-Knoten: jeder Materieschub (Trümmerstück schlägt ein, Klumpen im Strom) schickt eine Stoßfront mit ≈ 0,9 c die
    /// Jets hinaus; sie dehnt sich aus und verblasst. Schreibt Anzahl + (Höhe, Größe, Stärke) in knots.
    /// </summary>
    public void FillKnots(float[] knots, double mass)
    {
        Array.Clear(knots);
        double tau = Math.Clamp(Tau, 0, Total);
        var list = new List<(double age, double str)>();
        if (tau >= TDisrupt)
            for (int i = 0; i < NDebris; i++) if (_acc[i]) list.Add((tau - _accTau[i], 0.35));
        const double Every = 7;
        for (int k = (int)(tau / Every); k >= 0 && list.Count < 40; k--)
        {
            double tk = k * Every;
            if (tau - tk > 90) break;
            if (tk < TDisrupt + 6) list.Add((tau - tk, 0.06 * Math.Min(Mdot(tk), 4) * (0.5 + 0.5 * Math.Sin(k * 2.3))));
        }
        int n = 0;
        foreach (var (age, str) in list.Where(x => x.age * 1.8 < 150).OrderBy(x => x.age).Take(12))
        {
            double y = (2.5 + age * 1.8) / mass;                           // 0,9 c, in Einheiten des Lochs
            int b = 4 * (1 + n++);
            knots[b] = (float)y; knots[b + 1] = (float)((1.2 + 0.09 * age * 1.8) / mass);
            knots[b + 2] = (float)(str * Math.Exp(-age / 60.0));
        }
        knots[0] = n;
    }

    /// <summary>
    /// Schwerkraft des Sterns und Gasquellen für die Strömung (Gitter-Einheiten = Einheiten des Lochs zu Beginn):
    /// L1-Strom mit dem Anfangstempo des Gases (im Inertialsystem), dazu Trümmerstücke, die gerade ins Gitter stürzen.
    /// </summary>
    /// <summary>Gesamtmaß der Einspeisung: so, dass die Scheibe beim Fressen auf Σ ≈ 5–20 anwächst (normale Scheibe ≈ 1).</summary>
    const double InjScale = 1.0;

    public void FillHydro(SingRenderer r)
    {
        double tau = Math.Clamp(Tau, 0, Total), a = A(tau), phi = Phi(tau), q = P.Q;
        double gone = S(TDisrupt, TDisrupt + 30, tau);
        double sx = a * Math.Cos(phi), sz = a * Math.Sin(phi), d3 = a * a * a;
        r.StarX = (float)sx; r.StarZ = (float)sz; r.StarQ = (float)(q * (1 - gone)); r.StarSoft = (float)Math.Max(Radius(tau) * 0.6, 2);
        r.IndX = (float)(-0.5 * q * (1 - gone) * sx / d3); r.IndZ = (float)(-0.5 * q * (1 - gone) * sz / d3);
        r.HydroSpeed = K; r.HydroMass = MassFactor; r.HydroFeed = false;
        int n = 0;
        void Inj(double x, double z, double vx, double vz, double rate, double sig, double heat)
        {
            if (n >= SingRenderer.MaxInj) return;
            int b = n++ * 8;
            r.HydroInj[b] = (float)x; r.HydroInj[b + 1] = (float)z; r.HydroInj[b + 2] = (float)vx; r.HydroInj[b + 3] = (float)vz;
            r.HydroInj[b + 4] = (float)(rate * InjScale); r.HydroInj[b + 5] = (float)sig; r.HydroInj[b + 6] = (float)heat; r.HydroInj[b + 7] = 0;
        }
        double fade = 1 - S(TDisrupt, TDisrupt + 10, tau);
        if (fade > 0.01 && _xL1 > 3)
        {
            double om = Omega(a), c = Math.Cos(phi), s = Math.Sin(phi);
            double lx = _xL1 * c, lz = _xL1 * s;
            // Tempo am L1: kleine Ausströmgeschwindigkeit zum Loch hin (mitrotierend) + Mitrotation Ω × r
            double vx = -P.Release * 4 * c - om * lz, vz = -P.Release * 4 * s + om * lx;
            Inj(lx, lz, vx, vz, 0.03 * Mdot(tau) * fade * (KindIndex == 1 ? 6 : 1) * Amount, KindIndex == 1 ? 4.5 : 1.6, KindIndex == 1 ? 3.0 : 2.0);
            // Gezeitenverformung: beim Strecken verliert der Stern Gas über seine ganze zum Loch gewandte Spitze
            // – dasselbe Gas wie in der Scheibe, damit Stern, Strom und Scheibe ineinander übergehen
            double st = Stretch(tau);
            if (st > 0.15)
            {
                double R = Radius(tau);
                for (int k = 1; k <= 4; k++)
                {
                    double d = a - R * (0.6 + 0.25 * k) * (1 + st) * 0.9;     // entlang der Spitze zum Loch hin
                    double side = (k % 2 == 0 ? 1 : -1) * R * 0.25;
                    double px = d * c - side * s, pz = d * s + side * c;
                    Inj(px, pz, -om * pz, om * px, 0.02 * st * Amount, R * 0.35, 0.9);
                }
            }
        }
        if (tau >= TDisrupt && tau < TDisrupt + 30 && n < SingRenderer.MaxInj)
        {
            // der zerfallende Sternkörper selbst geht als Gas in die Strömung über
            double ph0 = Phi(TDisrupt), aE = P.AEnd, om0 = Omega(aE);
            double x0 = aE * Math.Cos(ph0), z0 = aE * Math.Sin(ph0);
            Inj(x0, z0, -om0 * z0, om0 * x0, 0.08 * (1 - S(TDisrupt, TDisrupt + 30, tau)) * Amount, Radius(TDisrupt) * 0.6, 1.0);
        }
        if (tau >= TDisrupt)
        {
            // Trümmer im Bereich des Gitters geben laufend Gas ab (Stoß beim Eintauchen in die Scheibe) – je 5 gleichmäßig
            // über das einfallende Stück verteilt; das Gas wird dann von der Strömung aufgenommen und verwirbelt
            var inGrid = Enumerable.Range(0, NDebris).Where(i => !_dead[i] && _x[i] * _x[i] + _z[i] * _z[i] < 58 * 58).ToList();
            int nk = Math.Min(SingRenderer.MaxInj - n, inGrid.Count);
            for (int k = 0; k < nk; k++)
            {
                int i = inGrid[k * inGrid.Count / nk];
                Inj(_x[i], _z[i], _vx[i], _vz[i], 0.05 * 10 / Math.Max(nk, 1) * Amount, 2.8, 4.0);
            }
        }
        r.HydroInjCount = n;
    }

    public void Fill(float[] o, float[] hot, ref int nHot, double sceneTime, double isco = 3)
    {
        Array.Clear(o);
        var p = P;
        double tau = Math.Clamp(Tau, 0, Total);
        double a = A(tau), phi = Phi(tau), om = Omega(a), mdot = Mdot(tau);
        double R = Radius(tau), str = Stretch(tau);
        double gone = S(TDisrupt, TDisrupt + 30, tau);             // der Stern zerfällt fleckig, der Trümmerschlauch tritt hervor
        double c = Math.Cos(phi), s = Math.Sin(phi);
        Set(o, 0, a * c, 0, a * s, gone > 0.995 ? 0 : R * (1 - 0.2 * gone));
        Set(o, 1, -c, 0, -s, p.Nose * (1 + 0.6 * S(TTransfer, TDisrupt, tau)));
        Set(o, 2, p.Teff, p.Bright, 1 - gone, KindIndex);
        // Hülle und Korona sind kugelförmig gerechnet → beim Strecken ausblenden (sonst runder Schein um einen länglichen Stern)
        double round = (1 - gone) / (1 + 2.5 * str + 12 * str * str) * (Particles ? Math.Exp(-6 * str) : 1);
        Set(o, 3, phi, om, p.HaloS * round * 0.6, p.HaloH);
        Set(o, 6, p.HaloT, p.EdgeS * round * 0.7, p.EdgeH, 0);
        Set(o, 7, 0.02 * round, KindIndex == 0 ? 0.55 : 0.8, p.Q * (1 - gone), 0);   // Korona: Stärke, Skalenhöhe (in R) · Masse (Gitter)

        // Knoten: Gasstrom über L1, dann (getrennt durch eine Lücke) der Trümmerschlauch
        int n = 0;
        double streamFade = 1 - S(TDisrupt, TDisrupt + 10, tau);
        if (streamFade > 0.01 && R > 0.5)
        {
            int n0 = n;
            n = BuildStream(o, n, a, phi, mdot * streamFade);
            if (Hydro || Particles) n = n0;                          // L1 und Aufprallpunkt werden gebraucht, die Röhre nicht (Teilchen zeigen den Strom)
            // das eingefangene Gas spiralt über die Scheibe bis ins Loch – von Anfang an, immer stärker
            if (!Hydro) n = Spiral(o, n, _impR, Wrap(phi + _impAng), isco * MassFactor, mdot * streamFade, 0);
        }
        int flareN = 0, alive = 0; double flare = 0;
        if (tau >= TDisrupt)
        {
            Debris(tau);
            if (!Particles)
            {
                if (n > 0) Set(o, Node0 + 3 * n++, 0, 0, 0, 0);          // Lücke
                n = DebrisNodes(o, n);
            }
            // Trümmer, die die Scheibe erreichen, spiralen ebenfalls hinein (vom innersten noch lebenden Stück aus)
            int inner = Enumerable.Range(0, NDebris).Where(i => !_dead[i]).DefaultIfEmpty(-1).First();
            double rIn = inner >= 0 ? Math.Sqrt(_x[inner] * _x[inner] + _z[inner] * _z[inner]) : 0;
            double fl = Enumerable.Range(0, NDebris).Where(i => _acc[i]).Sum(i => Math.Exp(-(tau - _accTau[i]) / 60));
            if (!Hydro && inner >= 0 && rIn < 2.2 * _rJoin) n = Spiral(o, n, rIn, Math.Atan2(_z[inner], _x[inner]), isco * MassFactor, Math.Min(4, 0.6 + fl * 0.25), 1);
            for (int i = 0; i < NDebris; i++)
            {
                if (_acc[i]) { flare += Math.Exp(-(tau - _accTau[i]) / 90) * 5.0 / NDebris; flareN++; }
                if (!_dead[i]) alive++;
            }
        }
        // Hüllkugel aller Knoten
        if (n > 0)
        {
            double cx = 0, cz = 0; int m = 0;
            for (int i = 0; i < n; i++) if (o[4 * (Node0 + 3 * i) + 3] > 0) { cx += o[4 * (Node0 + 3 * i)]; cz += o[4 * (Node0 + 3 * i) + 2]; m++; }
            cx /= Math.Max(m, 1); cz /= Math.Max(m, 1);
            double rad = 0;
            for (int i = 0; i < n; i++)
            {
                int b = 4 * (Node0 + 3 * i);
                if (o[b + 3] <= 0) continue;
                double dx = o[b] - cx, dz = o[b + 2] - cz;
                rad = Math.Max(rad, Math.Sqrt(dx * dx + dz * dz) + 3 * o[b + 3]);
            }
            Set(o, 5, cx, 0, cz, rad + 1);
        }
        // Blöcke: je 16 Knoten (plus der erste des nächsten Blocks) eine Hüllkugel
        for (int ck = 0; ck * Chunk < n && ck < 24; ck++)
        {
            int i0 = ck * Chunk, i1 = Math.Min(i0 + Chunk, n - 1);
            double sx = 0, sz = 0; int m = 0;
            for (int i = i0; i <= i1; i++) { int b = 4 * (Node0 + 3 * i); if (o[b + 3] > 0) { sx += o[b]; sz += o[b + 2]; m++; } }
            if (m == 0) { Set(o, 8 + ck, 0, 0, 0, 0); continue; }
            sx /= m; sz /= m;
            double rr = 0;
            for (int i = i0; i <= i1; i++) { int b = 4 * (Node0 + 3 * i); if (o[b + 3] > 0) rr = Math.Max(rr, Math.Sqrt(Math.Pow(o[b] - sx, 2) + Math.Pow(o[b + 2] - sz, 2)) + 3 * o[b + 3]); }
            Set(o, 8 + ck, sx, 0, sz, rr + 0.5);
        }
        Set(o, 4, str, sceneTime * 0.35, 0.5 + 0.3 * Math.Min(mdot, 4), n);

        // Aufprallflecken: der Strom trifft immer an derselben Stelle (im mitrotierenden System) auf, das Gas wird dann von
        // der Scheibe mitgerissen und zu Spiralen geschert; eingestürzte Trümmer schlagen dort ein, wo sie die Scheibe erreichen.
        int max = hot.Length / 4;
        const double Every = 7;
        for (int k = (int)(tau / Every), cnt = 0; k >= 0 && cnt < 14 && nHot < max; k--)
        {
            double tk = k * Every, age = tau - tk;
            if (age > 160) break;
            if (tk > TDisrupt + 6) continue;
            Hot(hot, nHot++, _impR, Wrap(Phi(tk) + _impAng), sceneTime - age, 0.9 * Mdot(tk));
            cnt++;
        }
        if (tau >= TDisrupt)
            foreach (int i in Enumerable.Range(0, NDebris).Where(i => _acc[i]).OrderByDescending(i => _accTau[i]).Take(20))
            {
                if (nHot >= max) break;
                Hot(hot, nHot++, _accR[i], _accPhi[i], sceneTime - (tau - _accTau[i]), 0.9);
            }

        double fed = 0.35 * S(0, TDisrupt, tau) + 0.65 * (flareN / (double)NDebris);   // eingefangener Anteil des Sterns
        DiskOuter = 18 + 9 * fed;
        // Massenzuwachs: etwa die Hälfte des Sterns wird verschluckt (der Rest fliegt davon) → Loch bis 1,5-mal schwerer
        double mf = Math.Min(3, MassBase * (1 + 0.5 * fed));
        MassFactor = mf;
        _rJoin = (DiskOuter - 0.5) * mf;
        // alles in Einheiten des (gewachsenen) Lochs umrechnen: der Schatten wird größer, alles andere relativ kleiner
        if (mf > 1.0001)
        {
            double k = 1 / mf;
            void Sc(int i, bool w) { o[4 * i] *= (float)k; o[4 * i + 1] *= (float)k; o[4 * i + 2] *= (float)k; if (w) o[4 * i + 3] *= (float)k; }
            Sc(0, true); Sc(5, true);
            o[4 * 3 + 1] *= (float)mf;                                  // Bahn-Winkelgeschwindigkeit (gleiche echte Geschwindigkeit)
            for (int i = 8; i < Node0; i++) Sc(i, true);
            for (int i = 0; i < n; i++) Sc(Node0 + 3 * i, true);
            for (int i = 0; i < nHot; i++) hot[4 * i] = (float)Math.Min(hot[4 * i] * k, 17.9);
        }
        DensityBoost = 1 + 0.9 * fed;
        // Jets folgen dem Zufluss ins Loch (Leistung ∝ Akkretionsrate) – schwach schon beim Massentransfer, stark beim Einsturz
        Inflow = 0.25 * Math.Min(mdot, 4) * streamFade + flare;
        JetOut = Math.Clamp(0.15 * Inflow + Math.Max(0, Inflow - 1.0) * 0.9, 0, 1.6);
        GlowBoost = 1 + 0.2 * Math.Min(mdot, 4) + 0.9 * flare;
        TempBoost = 1 + 0.05 * Math.Min(mdot, 4) + 0.22 * Math.Min(flare, 2.5);
        bool red = KindIndex == 0;
        Phase = tau < TTransfer ? (red ? "Massentransfer über L1" : "Fokussierter Sternwind")
              : tau < TTransfer + TSpiral ? "Spiralflug – die Bahn schrumpft"
              : tau < TDisrupt ? "Gezeitenkräfte zerreißen den Stern"
              : tau < TDisrupt + 220 ? "Spaghettifizierung – die Trümmer stürzen ein"
              : "Nachglühen der Scheibe";
        Info = tau < TDisrupt
            ? $"Abstand {a / mf:0} r_s · Sternradius {R / mf:0.0} r_s · Massenstrom {mdot:0.0}×"
            : $"{flareN} von {NDebris} Trümmerstücken verschluckt · Scheibe {GlowBoost:0.0}× heller, Rand bei {DiskOuter:0} r_s";
        if (mf > 1.01) Info += $" · Loch {mf:0.00}-fach schwerer";
        if (JetOut > 0.4) Info += " · zu viel Zufluss: Überschuss wird in Jets ausgestoßen";
    }

    /// <summary>Unter ≈ 4500 K kondensiert im Gas eines kühlen Riesen Staub (dunkel, absorbierend), darüber verdampft er.</summary>
    static double Dust(double T) => Math.Clamp((5200 - T) / 1800, 0, 0.9);

    static void Hot(float[] h, int i, double r, double phi, double t0, double strength)
    {
        h[4 * i] = (float)r; h[4 * i + 1] = (float)phi; h[4 * i + 2] = (float)t0; h[4 * i + 3] = (float)strength;
    }

    // ------------------------------------------------------------------------------------------------ Gasstrom über L1
    /// <summary>Ballistische Bahn eines Gaspakets ab L1 im mitrotierenden System; Rückgabe: Anzahl Knoten.</summary>
    int BuildStream(float[] o, int n, double a, double phi, double mdot)
    {
        var p = P;
        double q = p.Q, om2 = M * (1 + q) / (a * a * a), om = Math.Sqrt(om2), xc = a * q / (1 + q);
        double F(double x) => -M / ((x - 1) * (x - 1)) + M * q / ((a - x) * (a - x)) + om2 * (x - xc);
        double lo = 3, hi = a - 0.5;
        for (int i = 0; i < 60; i++) { double m = 0.5 * (lo + hi); if (F(m) < 0) lo = m; else hi = m; }
        double xL1 = 0.5 * (lo + hi);
        _xL1 = xL1;

        void Acc(double x, double z, double vx, double vz, out double ax, out double az)
        {
            double r = Math.Sqrt(x * x + z * z), g1 = M / ((r - 1) * (r - 1) * r);
            double dx = x - a, r2 = Math.Sqrt(dx * dx + z * z), g2 = M * q / (r2 * r2 * r2);
            ax = -g1 * x - g2 * dx + om2 * (x - xc) + 2 * om * vz;
            az = -g1 * z - g2 * z + om2 * z - 2 * om * vx;
        }
        var pts = new List<(double x, double z, double vx, double vz)> { (xL1 + 0.04 * a, 0, -p.Release * 0.5, 0) };
        double X = xL1 - 0.004 * a, Z = 0, VX = -p.Release, VZ = 0;
        const double h = 0.12;
        for (int st = 0; st < 40000; st++)
        {
            if (st % 4 == 0) pts.Add((X, Z, VX, VZ));
            double r = Math.Sqrt(X * X + Z * Z);
            if (r < _rJoin || r > 1.6 * a) break;
            Acc(X, Z, VX, VZ, out var a1x, out var a1z);
            Acc(X + 0.5 * h * VX, Z + 0.5 * h * VZ, VX + 0.5 * h * a1x, VZ + 0.5 * h * a1z, out var a2x, out var a2z);
            Acc(X + 0.5 * h * (VX + 0.5 * h * a1x), Z + 0.5 * h * (VZ + 0.5 * h * a1z), VX + 0.5 * h * a2x, VZ + 0.5 * h * a2z, out var a3x, out var a3z);
            Acc(X + h * (VX + 0.5 * h * a2x), Z + h * (VZ + 0.5 * h * a2z), VX + h * a3x, VZ + h * a3z, out var a4x, out var a4z);
            X += h * (VX + h / 6 * (a1x + a2x + a3x));
            Z += h * (VZ + h / 6 * (a1z + a2z + a3z));
            VX += h / 6 * (a1x + 2 * a2x + 2 * a3x + a4x);
            VZ += h / 6 * (a1z + 2 * a2z + 2 * a3z + a4z);
        }
        pts.Add((X, Z, VX, VZ));
        _impR = Math.Clamp(Math.Sqrt(X * X + Z * Z), 3.5, 17.9);
        _impAng = Math.Atan2(Z, X);
        {
            double cc = Math.Cos(phi), ss = Math.Sin(phi);
            _streamWorld.Clear();
            for (int i = 0; i < pts.Count; i += 6) _streamWorld.Add((pts[i].x * cc - pts[i].z * ss, pts[i].x * ss + pts[i].z * cc));
            _streamWorld.Add((X * cc - Z * ss, X * ss + Z * cc));
        }

        // nach Bogenlänge gleichmäßig auf NStream Knoten verteilen
        var arc = new double[pts.Count];
        for (int i = 1; i < pts.Count; i++) arc[i] = arc[i - 1] + Math.Sqrt(Math.Pow(pts[i].x - pts[i - 1].x, 2) + Math.Pow(pts[i].z - pts[i - 1].z, 2));
        double total = arc[^1], c = Math.Cos(phi), s = Math.Sin(phi);
        int j = 0;
        for (int k = 0; k < NStream; k++)
        {
            double want = total * k / (NStream - 1);
            while (j < pts.Count - 2 && arc[j + 1] < want) j++;
            double f = (want - arc[j]) / Math.Max(arc[j + 1] - arc[j], 1e-9);
            var A = pts[j]; var B = pts[j + 1];
            double x = A.x + (B.x - A.x) * f, z = A.z + (B.z - A.z) * f;
            double vx = A.vx + (B.vx - A.vx) * f - om * z, vz = A.vz + (B.vz - A.vz) * f + om * x;   // + Ω × r → Inertialsystem
            double u = k / (double)(NStream - 1), u15 = Math.Pow(u, 1.5);
            double w = (p.W0 + (p.W1 - p.W0) * u) * (0.8 + 0.2 * Math.Min(mdot, 3)) * (1 + 1.8 * S(0.85, 1, u)) * (k == 0 ? 0.7 : 1);
            double dens = p.Dens * mdot * (1 - S(0.88, 1, u));
            int b = Node0 + 3 * n++;
            Set(o, b, x * c - z * s, 0, x * s + z * c, w);
            Set(o, b + 1, vx * c - vz * s, 0, vx * s + vz * c, dens);
            double Ts = p.T0 + (p.T1 - p.T0) * u15;
            Set(o, b + 2, Ts, p.I0 + (p.I1 - p.I0) * u15, Dust(Ts), 0);
        }
        return n;
    }

    /// <summary>
    /// Einströmendes Gas in der Scheibe: vom Rand (r0, φ0) als Spirale bis zur innersten stabilen Bahn – das Gas läuft mit
    /// der Scheibe um und wandert dabei nach innen, wird heißer und dünner. strength ∝ Zufluss.
    /// </summary>
    int Spiral(float[] o, int n, double r0, double phi0, double rIn, double strength, int kind)
    {
        const int N = 56;
        if (n + N + 1 >= MaxNodes || r0 <= rIn * 1.3 || strength < 0.01) return n;
        if (n > 0 && o[4 * (Node0 + 3 * (n - 1)) + 3] > 0) Set(o, Node0 + 3 * n++, 0, 0, 0, 0);
        double turns = 2.4;
        for (int k = 0; k < N; k++)
        {
            double t = k / (N - 1.0);
            double r = r0 * Math.Pow(rIn * 1.1 / r0, t);
            double ph = phi0 + 2 * Math.PI * turns * Math.Pow(t, 0.8);
            double x = r * Math.Cos(ph), z = r * Math.Sin(ph);
            double vc = Math.Sqrt(M / r) * r / (r - 1);                      // Kreisbahn im Paczyński-Wiita-Potential
            // Farbe wie die Scheibe an derselben Stelle (Novikov-Thorne ∝ r^-3/4), etwas heller → als leuchtende Bahn erkennbar
            double T = Math.Clamp(6500 * Math.Pow(4.0 / r, 0.75), 2800, 12000);
            double I = Math.Min(5, 0.9 * Math.Pow(T / 6000, 2.0)) * (kind == 1 ? 1.2 : 1);
            double w = (1.6 * Math.Sqrt(r / r0) + 0.25) * (0.7 + 0.15 * Math.Min(strength, 4));
            double dens = 0.3 * strength * (0.5 + 0.5 * t) * (k == 0 ? 0.2 : 1) * (1 - S(0.92, 1, t));
            int b = Node0 + 3 * n++;
            Set(o, b, x, (0.6 + 0.3 * Math.Sin(ph * 3)) * (1 - t), z, w);   // Gas strömt über die Scheibe (leicht darüber)
            Set(o, b + 1, -vc * Math.Sin(ph), 0, vc * Math.Cos(ph), dens);
            Set(o, b + 2, T, I, 0, 0);
        }
        return n;
    }

    // ------------------------------------------------------------------------------------------------ Trümmer
    void Spawn()
    {
        var p = P;
        double a = p.AEnd, phi = Phi(TDisrupt), R = Radius(TDisrupt), half = R * (1 + Stretch(TDisrupt)) * 0.92;
        double cx = a * Math.Cos(phi), cz = a * Math.Sin(phi), ex = -Math.Cos(phi), ez = -Math.Sin(phi);
        double omc = Math.Sqrt(M * a) / (a - 1) / a;               // Kreisbahn im Paczyński-Wiita-Potential, starr mitrotierend
        for (int i = 0; i < NDebris; i++)
        {
            double u = 1 - 2.0 * i / (NDebris - 1);                // +1 = dem Loch zugewandt
            _x[i] = cx + ex * u * half; _z[i] = cz + ez * u * half;
            _vx[i] = -omc * _z[i]; _vz[i] = omc * _x[i];
            _w0[i] = Math.Max(R * Math.Sqrt(Math.Max(1 - u * u, 0)) * 0.24, 0.35);   // schmaler, dichter Hauptstrom
            _dead[i] = false; _acc[i] = false;
        }
        _l0 = 2 * half / (NDebris - 1);
        _dTau = TDisrupt;
    }

    void Debris(double tau)
    {
        if (_dTau < 0 || tau < _dTau) Spawn();
        double span = (tau - _dTau) * 2 * K;
        if (span <= 0) return;
        int steps = (int)Math.Ceiling(span / 0.4);
        double h = span / steps;
        static void Acc(double x, double z, out double ax, out double az)
        {
            double r = Math.Sqrt(x * x + z * z), g = M / ((r - 1) * (r - 1) * r);
            ax = -g * x; az = -g * z;
        }
        for (int i = 0; i < NDebris; i++)
        {
            if (_dead[i]) continue;
            double x = _x[i], z = _z[i], vx = _vx[i], vz = _vz[i];
            for (int st = 0; st < steps; st++)
            {
                Acc(x, z, out var a1x, out var a1z);
                Acc(x + 0.5 * h * vx, z + 0.5 * h * vz, out var a2x, out var a2z);
                Acc(x + 0.5 * h * (vx + 0.5 * h * a1x), z + 0.5 * h * (vz + 0.5 * h * a1z), out var a3x, out var a3z);
                Acc(x + h * (vx + 0.5 * h * a2x), z + h * (vz + 0.5 * h * a2z), out var a4x, out var a4z);
                x += h * (vx + h / 6 * (a1x + a2x + a3x));
                z += h * (vz + h / 6 * (a1z + a2z + a3z));
                vx += h / 6 * (a1x + 2 * a2x + 2 * a3x + a4x);
                vz += h / 6 * (a1z + 2 * a2z + 2 * a3z + a4z);
                double r = Math.Sqrt(x * x + z * z);
                if (r < RAccrete && !_acc[i])
                {
                    // erreicht die Scheibe – kreist aber mit seinem Drehimpuls weiter und ordnet sich erst nach und nach ein
                    _acc[i] = true;
                    _accTau[i] = _dTau + (st + 1) * h / (2 * K);
                    _accR[i] = r; _accPhi[i] = Math.Atan2(z, x);
                }
                if (r < RPlunge) { _dead[i] = true; break; }
            }
            _x[i] = x; _z[i] = z; _vx[i] = vx; _vz[i] = vz;
        }
        _dTau = tau;
    }

    int DebrisNodes(float[] o, int n)
    {
        var p = P;
        // zusammenhängende Stücke lebender Teilchen; jedes als glatte Kurve (Catmull-Rom) mit Zwischenpunkten
        var run = new List<(double x, double z, double vx, double vz, double w, double d, double T, double I)>();
        void Flush()
        {
            if (run.Count >= 2)
            {
                if (n > 0 && o[4 * (Node0 + 3 * (n - 1)) + 3] > 0 && n < MaxNodes) Set(o, Node0 + 3 * n++, 0, 0, 0, 0);   // Lücke
                for (int k = 0; k + 1 < run.Count && n < MaxNodes - 1; k++)
                {
                    var A = run[Math.Max(k - 1, 0)]; var B = run[k]; var C = run[k + 1]; var D = run[Math.Min(k + 2, run.Count - 1)];
                    double len = Math.Sqrt(Math.Pow(C.x - B.x, 2) + Math.Pow(C.z - B.z, 2));
                    int sub = Math.Clamp((int)Math.Ceiling(len / 1.6), 1, 5);
                    for (int j = 0; j < sub && n < MaxNodes - 1; j++)
                    {
                        double t = j / (double)sub, t2 = t * t, t3 = t2 * t;
                        double CR(double a, double b, double c, double d) => 0.5 * (2 * b + (-a + c) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (-a + 3 * b - 3 * c + d) * t3);
                        double L(double a, double b) => a + (b - a) * t;
                        int bi = Node0 + 3 * n++;
                        Set(o, bi, CR(A.x, B.x, C.x, D.x), 0, CR(A.z, B.z, C.z, D.z), L(B.w, C.w));
                        Set(o, bi + 1, L(B.vx, C.vx), 0, L(B.vz, C.vz), L(B.d, C.d));
                        Set(o, bi + 2, L(B.T, C.T), L(B.I, C.I), Dust(L(B.T, C.T)), 0);
                    }
                }
                var Z = run[^1];
                if (n < MaxNodes)
                {
                    int bi = Node0 + 3 * n++;
                    Set(o, bi, Z.x, 0, Z.z, Z.w); Set(o, bi + 1, Z.vx, 0, Z.vz, Z.d); Set(o, bi + 2, Z.T, Z.I, Dust(Z.T), 0);
                }
            }
            run.Clear();
        }
        for (int i = 0; i < NDebris; i++)
        {
            if (_dead[i]) { Flush(); continue; }
            // Dehnung: Abstand zu den Nachbarn gegen den Anfangsabstand → Schlauch wird dünner und weniger dicht
            double l = 0; int m = 0;
            if (i > 0 && !_dead[i - 1]) { l += Math.Sqrt(Math.Pow(_x[i] - _x[i - 1], 2) + Math.Pow(_z[i] - _z[i - 1], 2)); m++; }
            if (i < NDebris - 1 && !_dead[i + 1]) { l += Math.Sqrt(Math.Pow(_x[i] - _x[i + 1], 2) + Math.Pow(_z[i] - _z[i + 1], 2)); m++; }
            double stretch = m > 0 ? Math.Max(l / m / _l0, 1) : 1;
            double r = Math.Sqrt(_x[i] * _x[i] + _z[i] * _z[i]);
            double T = Math.Max(p.Teff, 16000 * Math.Pow(10 / r, 1.5));   // Aufheizen durch Kompression beim Einsturz
            double I = Math.Min(p.Bright * Math.Pow(T / p.Teff, 1.2), 8);
            run.Add((_x[i], _z[i], _vx[i], _vz[i], Math.Max(_w0[i] * Math.Pow(stretch, -0.25), 0.3),
                     // Material, das die Scheibe erreicht hat, löst sich mit der Zeit in ihr auf (zeitverzögert);
                     // innen fällt es über die innerste stabile Bahn hinweg ins Loch
                     2.6 * Math.Pow(stretch, -0.5) * (_acc[i] ? Math.Exp(-(_dTau - _accTau[i]) / 45) : 1) * S(RPlunge, RPlunge + 2, r), T, I));
        }
        Flush();
        return n;
    }
}
