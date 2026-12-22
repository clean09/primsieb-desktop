namespace PrimSieb.StarLife;

/// <summary>Elemente, deren Massenanteil im Kern verfolgt wird.</summary>
public enum El { H, He, C, N, O, Ne, Mg, Si, S, Fe }

/// <summary>Wie eine Phase gezeichnet wird.</summary>
public enum Look { Cloud, Proto, Star, Flash, Nebula, WhiteDwarf, BrownDwarf, Supernova, NeutronStar, Magnetar, BlackHole, Nothing, Collapse }

/// <summary>Eine Schale im Sterninneren (von innen nach außen): Anteil an der Masse, Hauptelement, brennt sie gerade?</summary>
public readonly record struct Shell(double MassFrac, El Main, string Label, bool Burning);

/// <summary>Ein Lebensabschnitt mit Anfangs- und Endzustand (dazwischen wird interpoliert).</summary>
public sealed class Segment
{
    public string Name = "", Text = "", Core = "", ShellBurn = "";
    public double Years, T0;
    /// <summary>Weg im HR-Diagramm: (Anteil der Phase, Leuchtkraft in L☉, Temperatur in K).</summary>
    public (double f, double L, double T)[] Path = Array.Empty<(double, double, double)>();
    public double M0, M1, Tc0, Tc1, Rho0, Rho1;
    public double[] Core0 = new double[10], Core1 = new double[10];
    public string[] Reactions = Array.Empty<string>();
    public Shell[] Onion = Array.Empty<Shell>();
    public Look Look = Look.Star;
    /// <summary>Fester Radius in R☉ (kompakte Objekte); sonst aus Leuchtkraft und Temperatur.</summary>
    public double RFixed = -1;
    /// <summary>Pulsationen (thermische Pulse, Cepheiden): Stärke der Helligkeitsschwankung.</summary>
    public double Pulse;
    public double Weight = 1;
    public bool Event;                                     // kurzes Ereignis (Helium-Blitz, Kollaps, Supernova)
    public int Group;                                      // 0 Entstehung, 1 Hauptreihe, 2 Riese, 3 spätes Brennen, 4 Ende, 5 Überrest
}

/// <summary>Zustand zu einem Zeitpunkt.</summary>
public struct StarState
{
    public double Age, L, T, R, M, Tc, Rho, Prog;
    public double[] Core;
    /// <summary>Schalen in diesem Moment: wachsen/schrumpfen fließend von der vorigen Phase in die jetzige.</summary>
    public Shell[] Onion;
    /// <summary>Stärke der Pulsation (0 … 1, weich ein- und ausgeblendet).</summary>
    public double Pulse;
    public int Seg;
}

/// <summary>
/// Glatte Kurve einer Größe über die Lebenszeit (u = Phase + Anteil): stückweise monotone kubische Interpolation, damit
/// es an Phasengrenzen keine Knicke gibt; nur an echten Sprüngen (Kollaps, Supernova, Überrest) wird neu angesetzt.
/// </summary>
sealed class Track
{
    readonly List<(double[] x, double[] y, double[] m)> _pieces = new();
    readonly List<double> _starts = new();

    /// <summary>Knoten (u, Wert) in steigender Reihenfolge; <paramref name="breakBefore"/> = an diesem Knoten neu ansetzen.</summary>
    public Track(IEnumerable<(double u, double v, bool breakBefore)> knots)
    {
        var xs = new List<double>(); var ys = new List<double>();
        void Flush()
        {
            if (xs.Count == 0) return;
            if (xs.Count == 1) { xs.Add(xs[0] + 1e-6); ys.Add(ys[0]); }
            var x = xs.ToArray(); var y = ys.ToArray();
            _pieces.Add((x, y, Smooth.Slopes(x, y))); _starts.Add(x[0]);
            xs.Clear(); ys.Clear();
        }
        foreach (var (u, v, br) in knots)
        {
            if (br) Flush();
            if (xs.Count > 0 && u <= xs[^1] + 1e-9) { if (br) { } continue; }      // doppelter Knoten an der Phasengrenze
            xs.Add(u); ys.Add(v);
        }
        Flush();
    }

    public double At(double u)
    {
        int i = _starts.Count - 1;
        while (i > 0 && u < _starts[i]) i--;
        var (x, y, m) = _pieces[i];
        return Smooth.Eval(x, y, m, u);
    }
}

/// <summary>
/// Vereinfachtes, aber physikalisch begründetes Modell des Lebens eines Sterns. Aus Anfangsmasse, Metallizität und
/// Rotation entsteht eine Folge von Phasen: Entstehung aus einer Gaswolke, Vorhauptreihe (Kelvin-Helmholtz-Kontraktion),
/// Hauptreihe (Wasserstoffbrennen: pp-Kette oder CNO-Zyklus), Riesenphasen mit Schalenbrennen, Heliumbrennen
/// (Helium-Blitz bei entartetem Kern), bei massereichen Sternen Kohlenstoff-, Neon-, Sauerstoff- und Siliziumbrennen bis
/// zum Eisenkern – und je nach Masse das Ende: Brauner Zwerg, weißer Zwerg (He, C/O, O/Ne) mit planetarischem Nebel,
/// Elektroneneinfang- oder Kernkollaps-Supernova (II-P, IIb, Ib, Ic) mit Neutronenstern, Magnetar oder Schwarzem Loch,
/// Paarinstabilitäts-Supernova (kein Überrest), direkter Kollaps, Kollapsar mit Gammablitz.
/// Grundlagen: Masse-Leuchtkraft- und Masse-Radius-Beziehungen, Lebensdauer ∝ M/L, Anfangs-End-Massen-Beziehung weißer
/// Zwerge (Kalirai 2008), Heliumkernmassen und Überreste nach Woosley/Heger/Fryer (stark vereinfacht).
/// </summary>
public sealed class StellarModel
{
    public double M0 { get; }
    public double Z { get; }
    public double Rot { get; }
    public readonly List<Segment> Segs = new();
    public string Ending = "", EndingShort = "", Remnant = "";
    public double RemnantMass, TotalYears;
    public double[] Init = new double[10];

    public const double TSun = 5772, LSunW = 3.828e26, RSunKm = 695_700, C = 2.998e8;

    /// <summary>Was-wäre-wenn: Faktor auf die Fusionsrate (Energieerzeugung) und auf die Sternwinde.</summary>
    public double Fusion { get; } = 1;
    public double Wind { get; } = 1;

    /// <summary>Begleitstern: Masse in M☉ (0 = keiner, höchstens so schwer wie der Stern selbst) und Bahnabstand in AE.</summary>
    public double CompM { get; }
    public double Sep { get; }
    /// <summary>Roche-Grenze des Sterns in R☉ (unendlich ohne Begleiter): wächst er darüber, fließt seine Hülle zum Begleiter.</summary>
    public double RocheR { get; private set; } = double.PositiveInfinity;
    /// <summary>Hülle ganz oder teilweise an den Begleiter verloren (für Text und Nebelform).</summary>
    public bool Stripped { get; private set; }
    /// <summary>Nebel wird bipolar (Begleiter oder schnelle Rotation formen den Auswurf).</summary>
    public bool Bipolar => Rot > 0.35 || (CompM > 0 && Sep < 30);
    /// <summary>Zufalls-Seed für alles, was in der Natur zufällig ist (Klumpen, Neigung, Asymmetrie des Nebels). Ändert die Entwicklung nicht.</summary>
    public int Seed { get; set; } = 1;
    /// <summary>Supernova-Typ dieses Lebens (leer, wenn keine), z. B. „II-P“, „IIb“, „Ib“, „Ic“, „Ia“, „ECSN“, „PISN“.</summary>
    public string SnType
    {
        get
        {
            var sn = Segs.FirstOrDefault(x => x.Look == Look.Supernova)?.Name ?? "";
            return sn.Contains("Ia") ? "Ia" : sn.Contains("Elektroneneinfang") ? "ECSN" : sn.Contains("Paarinstabilit") ? "PISN"
                 : sn.Contains("IIb") ? "IIb" : sn.Contains("Ic") ? "Ic" : sn.Contains("Ib") ? "Ib" : sn.Contains("pekuliar") ? "II-pec" : sn.Contains("II") ? "II-P" : "";
        }
    }

    public StellarModel(double m0, double z, double rot, double fusion = 1, double wind = 1, double comp = 0, double sep = 0)
    {
        M0 = Math.Clamp(m0, 0.02, 300); Z = Math.Clamp(z, 1e-5, 0.04); Rot = Math.Clamp(rot, 0, 0.95);
        Fusion = Math.Clamp(fusion, 0.1, 10); Wind = Math.Clamp(wind, 0, 5);
        CompM = comp > 0.05 && sep > 0 ? Math.Min(comp, M0) : 0;
        Sep = CompM > 0 ? Math.Clamp(sep, 0.01, 1e4) : 0;
        if (CompM > 0)
        {
            // Eggleton (1983): Radius der Roche-Kugel des Sterns (q = M/M_Begleiter), Abstand in R☉ (1 AE = 215 R☉)
            double q = M0 / CompM, q3 = Math.Pow(q, 1.0 / 3);
            RocheR = Sep * 215 * 0.49 * q3 * q3 / (0.6 * q3 * q3 + Math.Log(1 + q3));
        }
        Build();
        if (Math.Abs(Fusion - 1) > 1e-3)
        {
            // schnellere Fusion: mehr Energie → der Stern bläht sich auf (kühlere Oberfläche) und verbraucht seinen Brennstoff
            // entsprechend schneller (Lebensdauer ∝ 1/Fusionsrate); das Ende hängt weiter von der Masse ab
            foreach (var sg in Segs.Where(x => x.Group is >= 1 and <= 3 && x.RFixed < 0 && !x.Event))
            {
                sg.Path = sg.Path.Select(q => (q.f, q.L * Fusion, q.T * Math.Pow(Fusion, -0.12))).ToArray();
                sg.Years /= Fusion;
                sg.Tc0 *= Math.Pow(Fusion, 0.1); sg.Tc1 *= Math.Pow(Fusion, 0.1);
            }
            if (Segs.Count > 0 && Segs[0].Look == Look.Cloud && Segs.Count > 1) { var p = Segs[1].Path; p[^1] = (1, p[^1].L * Fusion, p[^1].T * Math.Pow(Fusion, -0.12)); }
        }
        double t = 0;
        foreach (var s in Segs) { s.T0 = t; t += s.Years; s.Weight = s.Event ? 1.3 : Math.Clamp(1 + 0.3 * Math.Log10(1 + s.Years), 1, 4.5); }
        TotalYears = t;
        BuildTracks();
    }

    Track _lL = null!, _lT = null!, _M = null!, _lTc = null!, _lRho = null!;

    /// <summary>Echter Sprung zwischen Phase k−1 und k (Explosion, kompakter Überrest, Wolke → Protostern)?</summary>
    bool Break(int k)
    {
        if (k == 0) return true;
        Segment a = Segs[k - 1], b = Segs[k];
        if ((a.RFixed > 0) != (b.RFixed > 0)) return true;
        if (b.Look is Look.Supernova or Look.Nothing or Look.BlackHole || a.Look is Look.Supernova or Look.Cloud) return true;
        var pa = a.Path[^1]; var pb = b.Path[0];
        return Math.Abs(Math.Log10(pa.L / pb.L)) > 0.02 || Math.Abs(Math.Log10(pa.T / pb.T)) > 0.01;
    }

    void BuildTracks()
    {
        var kL = new List<(double, double, bool)>(); var kT = new List<(double, double, bool)>();
        var kM = new List<(double, double, bool)>(); var kTc = new List<(double, double, bool)>(); var kR = new List<(double, double, bool)>();
        for (int k = 0; k < Segs.Count; k++)
        {
            var s = Segs[k]; bool br = Break(k);
            for (int j = 0; j < s.Path.Length; j++)
            {
                kL.Add((k + s.Path[j].f, Math.Log10(Math.Max(s.Path[j].L, 1e-12)), br && j == 0));
                kT.Add((k + s.Path[j].f, Math.Log10(Math.Max(s.Path[j].T, 1)), br && j == 0));
            }
            // Masse, Kerntemperatur und -dichte: neu ansetzen, wo sie wirklich springen
            bool bm = k == 0 || Math.Abs(Segs[k - 1].M1 - s.M0) > 1e-3 * Math.Max(s.M0, 1e-3);
            bool bc = k == 0 || Math.Abs(Math.Log10(Segs[k - 1].Tc1 / s.Tc0)) > 0.01 || Math.Abs(Math.Log10(Segs[k - 1].Rho1 / s.Rho0)) > 0.01;
            kM.Add((k, s.M0, bm)); kM.Add((k + 1, s.M1, false));
            kTc.Add((k, Math.Log10(Math.Max(s.Tc0, 1)), bc)); kTc.Add((k + 1, Math.Log10(Math.Max(s.Tc1, 1)), false));
            kR.Add((k, Math.Log10(Math.Max(s.Rho0, 1e-30)), bc)); kR.Add((k + 1, Math.Log10(Math.Max(s.Rho1, 1e-30)), false));
        }
        _lL = new Track(kL); _lT = new Track(kT); _M = new Track(kM); _lTc = new Track(kTc); _lRho = new Track(kR);
    }

    // ------------------------------------------------------------------------------------------------ Zustand
    public double TotalWeight => Segs.Sum(s => s.Weight);

    /// <summary>Zustand an der Stelle u (Segment + Anteil, 0 … Segs.Count).</summary>
    public StarState At(double u)
    {
        int k = Math.Clamp((int)Math.Floor(u), 0, Segs.Count - 1);
        double f = Math.Clamp(u - k, 0, 1);
        var s = Segs[k];
        var st = new StarState { Seg = k, Prog = f, Age = s.T0 + s.Years * f };
        // Weg im HR-Diagramm: eine glatte Kurve über alle zusammenhängenden Phasen (Leuchtkraft und Temperatur logarithmisch)
        double uu = k + f;
        st.T = Math.Pow(10, _lT.At(uu));
        // Pulsation weich ein- und ausblenden, damit sie nicht an der Phasengrenze anspringt
        st.Pulse = s.Pulse * Smooth.Step(0, 0.15, f) * (1 - Smooth.Step(0.85, 1, f));
        if (s.RFixed > 0)
        {
            st.R = s.RFixed;
            st.L = st.R * st.R * Math.Pow(st.T / TSun, 4);
        }
        else
        {
            st.L = Math.Pow(10, _lL.At(uu));
            if (st.Pulse > 0) st.L *= 1 + st.Pulse * Math.Sin(f * 40 * Math.PI) * Math.Sin(f * 7);
            st.R = Math.Sqrt(st.L) * Math.Pow(TSun / st.T, 2);
        }
        st.M = Math.Max(_M.At(uu), 0);
        st.Tc = Math.Pow(10, _lTc.At(uu));
        st.Rho = Math.Pow(10, _lRho.At(uu));
        st.Core = new double[10];
        double fc = Smooth.Step(0, 1, f);                                   // Zusammensetzung ohne Knick an den Grenzen
        for (int i = 0; i < 10; i++) st.Core[i] = Lerp(s.Core0[i], s.Core1[i], fc);
        // Schalen: neue wachsen aus dem Nichts, alte werden dünner – in der ersten Hälfte der Phase
        var prev = k > 0 && !Break(k) ? Segs[k - 1].Onion : Array.Empty<Shell>();
        st.Onion = prev.Length > 0 && s.Onion.Length > 0 ? Smooth.BlendOnion(prev, s.Onion, Smooth.Step(0, 0.5, f)) : s.Onion;
        return st;
    }

    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    // ------------------------------------------------------------------------------------------------ Grundgrößen
    /// <summary>Leuchtkraft auf der Nullalter-Hauptreihe (L☉).</summary>
    public static double LZams(double m, double z)
    {
        // rote Zwerge: 0,3 M☉ ≈ 0,011 L☉, 0,1 M☉ ≈ 0,0005 L☉ (Baraffe 2015), stetig an m⁴ bei 0,43
        double L = m < 0.43 ? 0.034 * Math.Pow(m / 0.43, 3.0) : m < 2 ? Math.Pow(m, 4) : m < 20 ? 1.4 * Math.Pow(m, 3.5) : 1.4 * Math.Pow(20, 3.5) * Math.Pow(m / 20, 2);
        return L * Math.Pow(0.014 / Math.Max(z, 1e-5), 0.035);               // metallarm: durchsichtiger → heller
    }
    /// <summary>Radius auf der Nullalter-Hauptreihe (R☉); rote Zwerge R ≈ M (0,3 M☉ → 0,28 R☉).</summary>
    public static double RZams(double m, double z) => (m < 1 ? Math.Pow(m, 0.8 + 0.25 * Math.Clamp((0.8 - m) / 0.5, 0, 1)) : Math.Pow(m, 0.57)) * Math.Pow(Math.Max(z, 1e-5) / 0.014, 0.06);
    public static double Teff(double L, double R) => TSun * Math.Pow(L / (R * R), 0.25);
    public static double Rad(double L, double T) => Math.Sqrt(L) * Math.Pow(TSun / T, 2);
    public static double Lum(double R, double T) => R * R * Math.Pow(T / TSun, 4);

    static double[] Comp(double h, double he, double c = 0, double n = 0, double o = 0, double ne = 0, double mg = 0, double si = 0, double s = 0, double fe = 0)
        => new[] { h, he, c, n, o, ne, mg, si, s, fe };

    double[] Metals(double[] b, double scale = 1)
    {
        var r = (double[])b.Clone();
        for (int i = 2; i < 10; i++) r[i] = Init[i] * scale;
        return r;
    }

    static double[] Norm(double[] a) { double s = a.Sum(); return a.Select(x => x / Math.Max(s, 1e-12)).ToArray(); }

    Segment Add(string name, double years, Look look, int group, params (double f, double L, double T)[] path)
    {
        var s = new Segment { Name = name, Years = years, Look = look, Group = group, Path = path };
        if (Segs.Count > 0)
        {
            var p = Segs[^1];
            s.M0 = p.M1; s.M1 = p.M1; s.Tc0 = p.Tc1; s.Tc1 = p.Tc1; s.Rho0 = p.Rho1; s.Rho1 = p.Rho1;
            s.Core0 = (double[])p.Core1.Clone(); s.Core1 = (double[])p.Core1.Clone();
        }
        Segs.Add(s);
        return s;
    }

    // ------------------------------------------------------------------------------------------------ Aufbau
    void Build()
    {
        double m = M0, z = Z;
        double Y = 0.248 + 1.4 * z, X = 1 - Y - z;
        Init = Comp(X, Y, 0.17 * z, 0.05 * z, 0.43 * z, 0.10 * z, 0.06 * z, 0.07 * z, 0.04 * z, 0.08 * z);

        double L0 = LZams(m, z), R0 = RZams(m, z), T0 = Teff(L0, R0);
        // Hauptreihen-Lebensdauer ∝ Brennstoff / Leuchtkraft; voll konvektive Zwerge verbrennen fast allen Wasserstoff,
        // die Sonne nur ≈ 10 %; Rotation mischt frischen Wasserstoff in den Kern (≈ +25 %)
        // schwere Sterne: großer konvektiver Kern → ein viel größerer Anteil des Wasserstoffs wird verbrannt
        double fuel = m < 0.35 ? 8 : m < 0.8 ? 2.5 - 1.5 * (m - 0.35) / 0.45 : 1 + 3 * Math.Clamp((Math.Log10(m) - 0.15) / 1.9, 0, 1);
        double tMS = 1e10 * m / L0 * fuel * (1 + 0.3 * Rot);
        bool cno = m > 1.3;
        double TcMS = 1.57e7 * Math.Pow(m, 0.35), rhoMS = 150 * Math.Pow(m, -1.1);

        // ---- 1. Gaswolke
        var cloud = Add("Molekülwolke", 5e5 * Math.Pow(m, -0.15), Look.Cloud, 0, (0, L0 * 0.01, 20), (1, L0 * 0.05, 40));
        cloud.M0 = m * 1.6; cloud.M1 = m * 1.2; cloud.Tc0 = 10; cloud.Tc1 = 3e3; cloud.Rho0 = 1e-20; cloud.Rho1 = 1e-10;
        cloud.Core0 = (double[])Init.Clone(); cloud.Core1 = (double[])Init.Clone();
        cloud.Text = "Eine kalte (10 K), dichte Wolke aus Wasserstoff, Helium und Staub zieht sich unter ihrer eigenen Schwerkraft zusammen – " +
                     "oft angestoßen von der Druckwelle einer nahen Supernova. Sie zerfällt in Klumpen; aus einem davon entsteht dieser Stern.";
        cloud.Core = "Keine Fusion – Energie aus der Kontraktion (Gravitation → Wärme)";

        // ---- Brauner Zwerg / Planet
        if (m < 0.075)
        {
            var bd = Add("Protostern", 2e6, Look.Proto, 0, (0, 0.05, 2600), (1, 0.003, 2700));
            bd.M1 = m; bd.Tc1 = m > 0.013 ? 1e6 : 3e5; bd.Rho1 = 50;
            bd.Text = "Der Klumpen verdichtet sich und heizt sich auf, doch er ist zu leicht: Der Kern erreicht nie die ≈ 3 Mio. K für Wasserstofffusion.";
            bd.Core = "Kontraktion";
            if (m > 0.013)
            {
                var d = Add("Deuteriumbrennen", 3e7 * Math.Pow(m / 0.05, -1), Look.BrownDwarf, 1, (0, 0.003, 2700), (1, 0.001, 2500));
                d.Reactions = new[] { "²H + ¹H → ³He + γ  (5,5 MeV)" };
                d.Core = "Deuterium-Fusion (nur der geringe Vorrat an schwerem Wasserstoff)";
                d.Text = "Über 13 Jupitermassen kann der Kern wenigstens Deuterium fusionieren – ein kurzes Aufflackern, kein echtes Sternleben.";
                d.RFixed = 0.1;
            }
            var cool = Add("Brauner Zwerg", 1e10, Look.BrownDwarf, 5, (0, 2.3e-4, 2400), (0.3, 3e-5, 1300), (1, 1e-6, 500));
            cool.RFixed = 0.1; cool.Tc1 = 2e5;
            cool.Text = "Ein „gescheiterter Stern“: Er leuchtet nur noch von der Restwärme seiner Entstehung, kühlt über Milliarden Jahre aus und wird " +
                        "immer röter (Spektraltypen M → L → T → Y). Größe etwa wie Jupiter, aber 13–80-mal schwerer.";
            cool.Core = "Keine Fusion – Auskühlen";
            Ending = m > 0.013 ? "Brauner Zwerg" : "Planetenartiges Objekt (frei fliegend)";
            EndingShort = "Brauner Zwerg"; Remnant = Ending; RemnantMass = m;
            return;
        }

        // ---- 2. Protostern (Hayashi-, dann Henyey-Weg)
        double tKH = Math.Clamp(3e7 * Math.Pow(m, -2.5), 3e4, 1e9);
        var pro = Add("Protostern", tKH, Look.Proto, 0,
            (0, Math.Max(L0 * 8, 2), 3600), (0.6, Math.Max(L0 * 1.2, 0.6), Math.Min(T0 * 0.85, 4300)), (1, L0, T0));
        pro.M1 = m; pro.Tc1 = TcMS * 0.95; pro.Rho1 = rhoMS * 0.8;
        pro.Text = "Im Zentrum der einstürzenden Wolke entsteht ein glühender Protostern, umgeben von einer Gas- und Staubscheibe (daraus können " +
                   "Planeten werden). Er leuchtet nur durch Kontraktion – bis der Kern heiß genug für die Wasserstofffusion wird. Starke Ausflüsse (Jets) " +
                   "fegen die Umgebung frei.";
        pro.Core = "Kontraktion, gegen Ende erste Fusion (Deuterium, dann Wasserstoff)";

        // ---- 3. Hauptreihe
        double LTams = L0 * (m < 0.5 ? 1.3 : m < 1.3 ? 1.8 : 1.6), TTams = m < 1.3 ? T0 * 1.0 : T0 * 0.78;
        var ms = Add("Hauptreihe", tMS, Look.Star, 1, (0, L0, T0), (0.5, Math.Sqrt(L0 * LTams) * 0.95, (T0 + TTams) / 2 * 1.01), (1, LTams, TTams));
        ms.Tc0 = TcMS; ms.Tc1 = TcMS * 1.35; ms.Rho0 = rhoMS; ms.Rho1 = rhoMS * 1.8;
        double hLeft = m < 0.35 ? 0.05 : 0.0;
        var tams = Comp(hLeft, X + Y - hLeft + 0.0);
        if (cno) tams = Comp(hLeft, X + Y - hLeft, Init[2] * 0.1, Init[2] * 0.9 + Init[3] + Init[4] * 0.6, Init[4] * 0.4, Init[5], Init[6], Init[7], Init[8], Init[9]);
        else for (int i = 2; i < 10; i++) tams[i] = Init[i];
        ms.Core1 = Norm(tams);
        ms.Reactions = cno
            ? new[] { "CNO-Zyklus: ¹²C + 4 ¹H → ¹²C + ⁴He  (C, N, O nur als Katalysator)", $"pp-Kette: ≈ {100 * Math.Max(0.02, 1.3 / m * 0.2):0} %", "4 ¹H → ⁴He + 2 e⁺ + 2 ν + 26,7 MeV" }
            : new[] { "pp-Kette: ¹H + ¹H → ²H + e⁺ + ν", "²H + ¹H → ³He + γ", "³He + ³He → ⁴He + 2 ¹H", "netto: 4 ¹H → ⁴He + 26,7 MeV (0,7 % der Masse wird Energie)" };
        ms.Core = cno ? "Wasserstoffbrennen (CNO-Zyklus) im konvektiven Kern" : "Wasserstoffbrennen (pp-Kette)";
        string transport = m < 0.35 ? "Der ganze Stern ist konvektiv – er mischt sich durch und verbrennt fast seinen ganzen Wasserstoff."
                         : m < 1.3 ? "Innen wird die Energie durch Strahlung transportiert, außen brodelt eine Konvektionszone (wie bei der Sonne)."
                         : "Der Kern ist konvektiv (der CNO-Zyklus ist extrem temperaturempfindlich), die Hülle strahlt.";
        ms.Text = $"Die längste Phase: Im Kern verschmilzt Wasserstoff zu Helium. Der Strahlungsdruck hält der Schwerkraft genau die Waage – der Stern ist stabil. " +
                  $"{transport} Je schwerer der Stern, desto heißer und verschwenderischer: Ein Stern mit {m:0.##} Sonnenmassen strahlt {L0:0.###} L☉ und " +
                  $"bleibt ≈ {Fmt(tMS)} auf der Hauptreihe." + (tMS > 1.38e10 ? " Das ist länger als das heutige Alter des Universums (13,8 Mrd. Jahre) – kein solcher Stern hat sie bisher verlassen." : "");
        ms.Onion = m < 0.35 ? new[] { new Shell(1, El.H, "H/He – voll konvektiv", true) }
                 : new[] { new Shell(cno ? 0.2 : 0.1, El.He, "Kern: H → He", true), new Shell(1, El.H, "Hülle: H, He", false) };

        // ---- Endwege
        if (m < 0.5) LowMass(m, LTams, TTams);
        else if (m < 9.5 - 1.5 * Rot) Intermediate(m, LTams, TTams, tMS);
        else Massive(m, LTams, TTams, tMS);
    }

    // ------------------------------------------------------------------------------------------------ Rote Zwerge
    void LowMass(double m, double L1, double T1)
    {
        var blue = Add("Blauer Zwerg", 5e9 * Math.Pow(m / 0.2, -1), Look.Star, 2, (0, L1, T1), (1, L1 * 8, Math.Min(T1 * 2.2, 9000)));
        blue.Core1 = Metals(Comp(0, 1 - Z), 1); blue.Core1 = Norm(blue.Core1); blue.Tc1 = blue.Tc0 * 1.5; blue.Rho1 = blue.Rho0 * 10;
        blue.Reactions = new[] { "letzter Wasserstoff: 4 ¹H → ⁴He" };
        blue.Core = "Wasserstoffbrennen bis zum letzten Rest";
        blue.Text = "Rote Zwerge werden nie zu Riesen: Weil sie voll durchmischt sind, verbrennen sie fast ihren gesamten Wasserstoff. Am Ende werden sie " +
                    "heißer und blauer („blauer Zwerg“) – ein rein theoretisches Stadium, denn das Universum ist dafür noch viel zu jung.";
        blue.Onion = new[] { new Shell(0.9, El.He, "Helium", false), new Shell(1, El.H, "Rest-H brennt", true) };
        var wd = WhiteDwarf(Math.Max(0.6 * m, 0.08), "Helium", 1e5, L1);
        wd.Onion = new[] { new Shell(1, El.He, "entartetes Helium", false) };
        Ending = "Weißer Zwerg aus Helium (ohne Nebel)"; EndingShort = "He-Weißer Zwerg";
    }

    // ------------------------------------------------------------------------------------------------ Sonnenähnlich bis mittelschwer
    void Intermediate(double m, double L1, double T1, double tMS)
    {
        bool flash = m < 2.1;                                  // entarteter Heliumkern → Helium-Blitz
        double mWD = Math.Clamp((0.109 * m + 0.394) * Math.Pow(Math.Max(Wind, 0.05), -0.08), 0.45, 1.39);   // starker Wind: Hülle früher weg, Kern kleiner
        bool oNe = m > 7.0 - Rot;
        // schwerere Sterne kreuzen die Hertzsprung-Lücke bei fast gleicher Leuchtkraft; metallarme Riesen sind heißer
        double zT = Math.Pow(Math.Clamp(Z / 0.014, 1e-3, 3), -0.04);
        double Lsg = flash ? L1 * 1.6 : L1 * 1.05, Tsg = flash ? 5000 : 4600;
        var sg = Add("Unterriese", (flash ? 0.08 : 0.01) * tMS, Look.Star, 2, (0, L1, T1), (1, Lsg, Tsg));
        sg.Core1 = (double[])sg.Core0.Clone(); sg.Tc1 = sg.Tc0 * 1.4; sg.Rho1 = flash ? 1e4 : sg.Rho0 * 20;
        sg.Reactions = new[] { "Schalenbrennen: 4 ¹H → ⁴He um den Heliumkern" };
        sg.Core = "Heliumkern ohne Fusion, zieht sich zusammen"; sg.ShellBurn = "Wasserstoff-Schalenbrennen";
        sg.Text = "Der Wasserstoff im Kern ist verbraucht. Der Heliumkern zieht sich zusammen und heizt sich auf, Wasserstoff brennt nun in einer Schale " +
                  "darum herum. Die Hülle bläht sich auf und kühlt ab." + (flash ? "" : " Bei schweren Sternen geht das so schnell, dass man kaum welche in diesem Zustand sieht (Hertzsprung-Lücke).");
        sg.Onion = new[] { new Shell(0.12, El.He, "He-Kern (inaktiv)", false), new Shell(0.16, El.H, "H-Schale", true), new Shell(1, El.H, "Hülle", false) };

        // Spitze des Riesenasts: entartete Kerne zünden Helium immer bei ≈ 0,47 M☉ (L ≈ 2500 L☉, R ≈ 170 R☉);
        // schwerere zünden früher, nur ≈ 1,5× über dem Hauptreihenende (8 M☉: ≈ 6000 L☉, 150 R☉)
        double Ltip = flash ? 2400 * Math.Pow(m, 0.3) : L1 * 1.5, Ttip = (flash ? 3300 : 4300 - 350 * Math.Log10(m / 3)) * zT;
        double mRgb = m - (flash ? 0.2 * m * Math.Pow(Z / 0.014, 0.2) : 0.05 * m);
        var rg = flash
            ? Add("Roter Riese", 0.08 * tMS, Look.Star, 2, (0, Lsg, Tsg), (0.4, Lsg * 6, Tsg * 0.87), (1, Ltip, Ttip))
            : Add("Roter Riese", 0.02 * tMS, Look.Star, 2, (0, Lsg, Tsg), (0.35, Lsg * 0.85, Ttip * 1.03), (1, Ltip, Ttip));
        rg.M1 = mRgb; rg.Tc1 = flash ? 9e7 : 1.0e8; rg.Rho1 = flash ? 1e6 : 2e4;
        rg.Reactions = new[] { "H-Schale: 4 ¹H → ⁴He (CNO-Zyklus)", "Kern: noch keine Fusion" };
        rg.Core = flash ? "entarteter Heliumkern (Elektronendruck hält ihn)" : "Heliumkern heizt sich auf"; rg.ShellBurn = "Wasserstoff-Schalenbrennen";
        rg.Text = $"Der Stern bläht sich auf das {Math.Sqrt(Ltip) * Math.Pow(TSun / Ttip, 2):0}-Fache des Sonnenradius auf – die Sonne wird dabei Merkur und Venus " +
                  "verschlucken. Die Oberfläche kühlt auf ≈ 3500 K ab (rot), die Leuchtkraft steigt auf das Tausendfache. Konvektion holt Fusionsprodukte an die Oberfläche " +
                  "(erste Ausbaggerung), ein starker Wind trägt Masse ab.";
        rg.Onion = new[] { new Shell(0.25, El.He, flash ? "He-Kern (entartet)" : "He-Kern", false), new Shell(0.28, El.H, "H-Schale", true), new Shell(1, El.H, "riesige konvektive Hülle", false) };
        if (!flash) rg.Text = $"Die Hülle bläht sich auf ≈ {Rad(Ltip, Ttip):0} Sonnenradien auf und kühlt ab – ein orangeroter Riese. Lange bleibt er nicht: " +
                              "Der Heliumkern ist nicht entartet und zündet ruhig, sobald er heiß genug ist.";

        // Begleiter: wächst der Riese über seine Roche-Grenze, fließt die Hülle zum Begleiter ab
        // schwerere Sterne: passt schon der frühe AGB nicht mehr in die Roche-Grenze, wird die Hülle ebenfalls vorher abgestreift
        double Rtip = flash ? Rad(Ltip, Ttip) : Math.Max(Rad(Ltip, Ttip), Rad(L1 * 2.1, 3800 * zT));
        if (RocheR < Rtip) { StripGiant(m, flash, rg, Lsg, Tsg, Ltip, Ttip, tMS); return; }

        double cFrac = 0.3;
        var heEnd = Norm(Comp(0, 0, cFrac, 0, 1 - cFrac - Z, Init[3] + Init[2] + Init[4] * 0.0, Init[6], Init[7], Init[8], Init[9]));
        if (flash)
        {
            var hf = Add("Helium-Blitz", 1e4, Look.Flash, 2, (0, Ltip, Ttip), (1, Ltip * 0.6, Ttip * 1.03));
            hf.Event = true; hf.Tc1 = 1.1e8; hf.Rho1 = 5e4;
            hf.Reactions = new[] { "3 ⁴He → ¹²C + 7,3 MeV (Drei-Alpha-Prozess, zündet schlagartig)" };
            hf.Core = "Helium zündet explosionsartig im entarteten Kern";
            hf.Text = "Bei 100 Mio. K zündet das Helium – in einem entarteten Kern explosionsartig: Für Sekunden setzt der Kern so viel Energie frei wie eine " +
                      "ganze Galaxie. Nach außen dringt davon nichts; die Energie hebt die Entartung auf, der Kern dehnt sich aus. Danach schrumpft der Stern.";
            hf.Onion = rg.Onion;
        }
        // Heliumbrennen: Horizontalast (metallarm: blau) bzw. roter Klumpen; schwere Sterne mit Blauer Schleife (Cepheiden)
        double fHe = Math.Clamp(0.01 * Math.Pow(m, 1.3), 0.01, 0.12);
        double Lhb = flash ? 50 * Math.Pow(m, 0.4) : L1 * 1.4, Thb = flash ? (Z < 0.002 ? 12000 : Z < 0.006 ? 7000 : 4900) : 4500;
        bool loop = !flash && m > 3;
        var hb = loop
            ? Add("Heliumbrennen (Blaue Schleife)", fHe * tMS, Look.Star, 2, (0, Lhb, 4200), (0.3, Lhb * 1.1, 4600), (0.55, Lhb * 1.25, Math.Min(T1 * 0.5, 9000)), (0.8, Lhb * 1.3, 4800), (1, Lhb * 1.4, 4000))
            : Add(flash ? (Thb > 6000 ? "Horizontalast" : "Roter Klumpen") : "Heliumbrennen", fHe * tMS, Look.Star, 2, (0, Ltip * 0.6, Ttip), (0.15, Lhb, Thb), (0.9, Lhb * 1.2, Thb * 0.97), (1, Lhb * 1.5, Thb * 0.9));
        hb.Tc0 = 1.1e8; hb.Tc1 = 2e8; hb.Rho0 = 2e4; hb.Rho1 = 1e5; hb.Core1 = heEnd;
        hb.Reactions = new[] { "3 ⁴He → ¹²C + 7,3 MeV (Drei-Alpha-Prozess)", "¹²C + ⁴He → ¹⁶O + γ", "Schale: 4 ¹H → ⁴He" };
        hb.Core = "Heliumbrennen zu Kohlenstoff und Sauerstoff"; hb.ShellBurn = "Wasserstoff-Schalenbrennen";
        hb.Text = flash
            ? "Ruhiges Heliumbrennen im Kern, Wasserstoff in einer Schale darum. Der Stern ist kleiner und heißer als zuvor. " + (Thb > 6000 ? "Metallarme Sterne sind dabei bläulich (Horizontalast in Kugelsternhaufen)." : "Mit vielen schweren Elementen sammeln sie sich als „roter Klumpen“ im HR-Diagramm.")
            : "Helium brennt im Kern zu Kohlenstoff und Sauerstoff. " + (loop ? "Der Stern läuft dabei eine „Blaue Schleife“: Er wird kurz heißer und kreuzt den Instabilitätsstreifen – dort pulsiert er als Cepheide, deren Periode seine Leuchtkraft verrät (Entfernungsmessung im Universum!)." : "");
        if (loop) hb.Pulse = 0.08;
        hb.Onion = new[] { new Shell(0.08, El.C, "Kern: He → C, O", true), new Shell(0.14, El.He, "Helium", false), new Shell(0.17, El.H, "H-Schale", true), new Shell(1, El.H, "Hülle", false) };

        double Lagb = Math.Min(3000 + 4000 * m, 6e4), Tagb = 3000 * zT;
        double Lagb0 = Lhb * 1.5, Ragb = Rad(Lagb, Tagb);
        bool agbCut = RocheR < Ragb;
        if (agbCut)
        {
            // Begleiter nimmt die AGB-Hülle früh ab: der Riese bleibt kleiner, der Kern wächst weniger
            double T2 = Tagb * Math.Pow(Ragb / RocheR, 0.1), L2 = Math.Max(Lum(RocheR, T2), Lagb0 * 1.05);
            double share = Math.Log(L2 / Lagb0) / Math.Log(Lagb / Lagb0);
            mWD = Math.Max(0.5, mWD * (0.85 + 0.15 * share));
            Lagb = L2; Tagb = Teff(L2, Math.Max(RocheR, Rad(L2, 4500)));
            Stripped = true;
        }
        var agb = Add("Asymptotischer Riesenast", 0.15 * fHe * tMS, Look.Star, 2, (0, Lhb * 1.5, hb.Path[^1].T), (0.5, Math.Max(Lagb * 0.4, Math.Sqrt(Lagb * Lagb0)), Math.Max(3300 * zT, Tagb)), (1, Lagb, Tagb));
        agb.M1 = mWD * 1.05; agb.Tc1 = 3e8; agb.Rho1 = 1e6; agb.Pulse = 0.25; agb.Core1 = heEnd;
        agb.Reactions = new[] { "He-Schale: 3 ⁴He → ¹²C (in Blitzen, „thermische Pulse“)", "H-Schale: 4 ¹H → ⁴He", "s-Prozess: langsamer Neutroneneinfang erzeugt Barium, Blei, …" };
        agb.Core = oNe ? "entarteter Kern aus Sauerstoff, Neon, Magnesium" : "entarteter Kohlenstoff-Sauerstoff-Kern"; agb.ShellBurn = "Helium- und Wasserstoffschale (abwechselnd)";
        agb.Text = "Zwei Schalen brennen abwechselnd um den toten Kern – das Heliumbrennen setzt in Pulsen ein, der Stern pulsiert stark (Mira-Veränderliche). " +
                   "Hier entsteht etwa die Hälfte aller Elemente schwerer als Eisen (s-Prozess). Kohlenstoff wird nach oben gebaggert (Kohlenstoffsterne), und ein " +
                   "dichter, staubiger Wind bläst die Hülle davon – bis zu einer Zehntausendstel Sonnenmasse pro Jahr.";
        if (agbCut)
        {
            agb.Years *= 0.5;
            agb.Text += $" Hier wird er aber schon bei ≈ {RocheR:0} Sonnenradien gebremst: Der Begleitstern ({CompM:0.##} M☉, {Sep:0.##} AE entfernt) " +
                        "zieht die Hülle über den inneren Lagrange-Punkt ab – sie sammelt sich in der Bahnebene.";
        }
        if (oNe) { agb.Core1 = Norm(Comp(0, 0, 0.02, 0, 0.6, 0.3, 0.08)); }
        agb.Onion = new[] { new Shell(mWD / Math.Max(m, 1e-3) * 0.9, oNe ? El.Ne : El.C, oNe ? "O-Ne-Mg-Kern" : "C-O-Kern (entartet)", false), new Shell(0.6, El.He, "He-Schale", true), new Shell(0.62, El.H, "H-Schale", true), new Shell(1, El.H, "Hülle (wird abgeblasen)", false) };

        // Elektroneneinfang-Supernova an der Grenze zu den massereichen Sternen
        if (m > 8.6 - Rot)
        {
            var c = Add("Kernkollaps (Elektroneneinfang)", 1e-7, Look.Collapse, 4, (0, Lagb, Tagb), (1, Lagb, Tagb));
            c.Event = true; c.Tc1 = 1e10; c.Rho1 = 1e10;
            c.Reactions = new[] { "²⁴Mg + e⁻ → ²⁴Na + ν, ²⁰Ne + e⁻ → ²⁰F + ν (Elektronen werden eingefangen)" };
            c.Core = "Der O-Ne-Mg-Kern verliert seinen Elektronendruck und stürzt ein";
            c.Text = "Im O-Ne-Mg-Kern fangen Atomkerne Elektronen ein – der Druck, der den Kern trägt, bricht weg. Der Kern stürzt in Millisekunden zu einem Neutronenstern zusammen.";
            Supernova("Elektroneneinfang-Supernova", "schwache Supernova (wie SN 1054 → Krebsnebel)", m - 1.35, Lagb);
            NeutronStar(1.35, false);
            Ending = "Elektroneneinfang-Supernova → Neutronenstern"; EndingShort = "ECSN → Neutronenstern";
            return;
        }

        var pagb = Add("Planetarischer Nebel", 3e4, Look.Nebula, 4, (0, Lagb, Tagb), (0.25, Lagb * 0.9, 10000), (0.7, Lagb * 0.8, 80000), (1, Lagb * 0.4, 130000));
        pagb.M1 = mWD; pagb.Tc1 = 2e8; pagb.Rho1 = 1e6;
        pagb.Reactions = new[] { "letztes Schalenbrennen erlischt", "UV-Licht ionisiert den Nebel: O III (grün), H-α (rot), N II" };
        pagb.Core = "Nackter Kern wird sichtbar"; pagb.ShellBurn = "erlischt";
        pagb.Text = $"Die abgestoßene Hülle ({m - mWD:0.0} Sonnenmassen) dehnt sich mit ≈ 20 km/s aus. Der freigelegte, über 100 000 K heiße Kern bringt sie mit seinem UV-Licht " +
                    "zum Leuchten – ein planetarischer Nebel (mit Planeten hat er nichts zu tun, der Name stammt von alten Teleskopen). Nach ≈ 20 000 Jahren verblasst er. " +
                    "Das ausgestoßene Gas, angereichert mit Kohlenstoff, Stickstoff und s-Elementen, wird zum Baumaterial neuer Sterne und Planeten.";
        pagb.Onion = new[] { new Shell(1, oNe ? El.Ne : El.C, oNe ? "O-Ne-Mg" : "C-O", false) };
        var wd = WhiteDwarf(mWD, oNe ? "Sauerstoff-Neon" : "Kohlenstoff-Sauerstoff", 1.3e5, Lagb * 0.4);
        wd.Onion = new[] { new Shell(0.98, oNe ? El.Ne : El.C, oNe ? "O-Ne-Mg (entartet)" : "C-O (entartet, kristallisiert)", false), new Shell(1, El.He, "dünne He/H-Haut", false) };
        if (Bipolar) pagb.Text += " Weil " + (CompM > 0 ? "ein Begleiter das Gas in der Bahnebene staut" : "der Stern schnell rotierte") +
                                  ", kann es nur entlang der Pole entweichen – der Nebel wird zweilappig (bipolar), wie der Schmetterlingsnebel.";
        Ending = $"Planetarischer Nebel → {(oNe ? "O-Ne" : "C-O")}-Weißer Zwerg ({mWD:0.00} M☉)";
        EndingShort = "Nebel → Weißer Zwerg";
        if (!oNe) MaybeIa(wd, mWD);
    }

    /// <summary>
    /// Der Begleiter streift die Hülle des Riesen ab, bevor er die Spitze des Riesenasts erreicht. Entarteter Kern
    /// (bis ≈ 2 M☉): Kernmasse aus der Kernmasse-Radius-Beziehung der Riesen (Rappaport 1995), danach Helium-Weißer Zwerg ohne
    /// Helium-Blitz. Schwerere Sterne: nackter Heliumstern brennt Helium, dann C-O-Weißer Zwerg.
    /// </summary>
    void StripGiant(double m, bool flash, Segment rg, double Lsg, double Tsg, double Ltip, double Ttip, double tMS)
    {
        Stripped = true;
        double Rs = Math.Max(RocheR, Rad(Lsg, Tsg) * 1.02);
        double Ls, Mc;
        if (flash)
        {
            static double Rc(double mc) => 3.7e3 * Math.Pow(mc, 4) / (1 + Math.Pow(mc, 3) + 1.75 * Math.Pow(mc, 4));
            double lo = 0.1, hi = 0.47;
            for (int i = 0; i < 40; i++) { double mid = (lo + hi) / 2; if (Rc(mid) < Rs) lo = mid; else hi = mid; }
            Mc = Math.Max(0.12 + 0.05 * (m - 0.8), lo);
            Ls = Math.Clamp(2.3e5 * Math.Pow(Mc, 6), Lsg, Ltip);
        }
        else
        {
            Mc = 0.11 * Math.Pow(m, 1.2);
            Ls = Math.Max(Lsg * 0.85, Ltip * Math.Pow(Rs / Rad(Ltip, Ttip), 0.5));
        }
        double Ts = Teff(Ls, Rs);
        double share = Math.Clamp(Math.Log(Ls / Lsg) / Math.Log(Ltip / Lsg), 0.1, 1);
        rg.Years *= share;
        rg.Path = flash ? new[] { (0.0, Lsg, Tsg), (0.4, Math.Min(Lsg * 6, Ls), Tsg * 0.9), (1.0, Ls, Ts) } : new[] { (0.0, Lsg, Tsg), (1.0, Ls, Ts) };
        rg.M1 = m * 0.98;

        var mt = Add("Massenübertragung", 1e6 * Math.Pow(m, -0.5), Look.Star, 2, (0, Ls, Ts), (0.5, Ls * 0.8, Ts * 1.3), (1, Ls * 0.5, 20000));
        mt.M1 = Mc * 1.02;
        mt.Reactions = new[] { "H-Schale: 4 ¹H → ⁴He (erlischt, wenn die Hülle weg ist)" };
        mt.Core = flash ? "entarteter Heliumkern" : "Heliumkern"; mt.ShellBurn = "Wasserstoffschale erlischt";
        mt.Text = $"Bei ≈ {Rs:0} Sonnenradien füllt der Stern seine Roche-Grenze: Der Begleiter ({CompM:0.##} M☉, {Sep:0.##} AE entfernt) zieht die Hülle über den inneren " +
                  $"Lagrange-Punkt zu sich herüber – {m - Mc:0.##} Sonnenmassen wechseln in nur ≈ einer Million Jahren den Besitzer. Übrig bleibt der nackte, heiße Kern.";
        mt.Onion = new[] { new Shell(0.9, El.He, "He-Kern", false), new Shell(1, El.H, "Resthülle fließt ab", true) };
        if (flash)
        {
            var wd = WhiteDwarf(Mc, "Helium", 3e4, Ls * 0.5);
            wd.Onion = new[] { new Shell(1, El.He, "entartetes Helium", false) };
            Ending = $"Hülle an den Begleiter verloren → Helium-Weißer Zwerg ({Mc:0.00} M☉)"; EndingShort = "Begleiter → He-Weißer Zwerg";
            return;
        }
        double Lhe = Ltip * 0.4;
        var hs = Add("Nackter Heliumstern", Math.Clamp(0.01 * Math.Pow(m, 1.3), 0.01, 0.12) * tMS, Look.Star, 2, (0, Ls * 0.5, 20000), (0.15, Lhe, 32000), (1, Lhe * 1.3, 45000));
        hs.M1 = Mc; hs.Tc0 = 1.1e8; hs.Tc1 = 2e8; hs.Rho0 = 2e4; hs.Rho1 = 1e5;
        hs.Core1 = Norm(Comp(0, 0, 0.3, 0, 0.7 - Z, Init[2] + Init[3], Init[6], Init[7], Init[8], Init[9]));
        hs.Reactions = new[] { "3 ⁴He → ¹²C + 7,3 MeV", "¹²C + ⁴He → ¹⁶O + γ" };
        hs.Core = "Heliumbrennen"; hs.ShellBurn = "keine – die Wasserstoffhülle fehlt";
        hs.Text = "Ohne Hülle ist der Stern klein und blauweiß-heiß: ein nackter Heliumstern (Unterzwerg vom Typ sdO/sdB). Er brennt Helium zu Kohlenstoff und Sauerstoff " +
                  "und wird nie zum roten Riesen.";
        hs.Onion = new[] { new Shell(0.4, El.C, "Kern: He → C, O", true), new Shell(1, El.He, "Helium", false) };
        double mWD = Math.Clamp(0.5 + 0.25 * (Mc - 0.4), 0.5, 1.2);
        var w = WhiteDwarf(mWD, "Kohlenstoff-Sauerstoff", 8e4, Lhe);
        w.Onion = new[] { new Shell(0.99, El.C, "C-O (entartet)", false), new Shell(1, El.He, "He-Haut", false) };
        Ending = $"Hülle an den Begleiter verloren → Heliumstern → C-O-Weißer Zwerg ({mWD:0.00} M☉)"; EndingShort = "Begleiter → Weißer Zwerg";
        MaybeIa(w, mWD);
    }

    /// <summary>
    /// Typ-Ia-Supernova: Ein schwerer C-O-Weißer Zwerg in enger Bahn sammelt Gas vom Begleiter, sobald dieser selbst zum Riesen
    /// wird, bis er die Chandrasekhar-Grenze erreicht und thermonuklear explodiert.
    /// </summary>
    void MaybeIa(Segment wd, double mWD)
    {
        if (CompM < 0.8 || Sep > 5 || mWD < 0.7) return;
        double age = Segs.Sum(s => s.Years) - wd.Years;
        double tComp = 1e10 * Math.Pow(CompM, -2.5);                    // Hauptreihendauer des Begleiters
        wd.Years = Math.Max(tComp - age, 5e7);
        var acc = Add("Akkretion vom Begleiter", 1e6, Look.WhiteDwarf, 4, (0, 1, 25000), (1, 1, 60000));
        acc.RFixed = wd.RFixed * 0.7; acc.M0 = mWD; acc.M1 = 1.38; acc.Tc0 = 3e7; acc.Tc1 = 7e8; acc.Rho1 = 2e9;
        acc.Reactions = new[] { "Wasserstoff vom Begleiter brennt auf der Oberfläche zu Helium", "im Kern: ¹²C + ¹²C glimmt (Simmern)" };
        acc.Core = "Kohlenstoff-Sauerstoff-Kern nähert sich 1,38 M☉";
        acc.Text = $"Jetzt ist der Begleiter ({CompM:0.##} M☉) zum Riesen geworden und schiebt Gas auf den weißen Zwerg. Der wird schwerer – und, weil Entartung so funktioniert, kleiner. " +
                   "Nahe der Chandrasekhar-Grenze zündet tief im Kern der Kohlenstoff.";
        acc.Onion = new[] { new Shell(0.97, El.C, "C-O (entartet)", false), new Shell(1, El.H, "aufgesammeltes Gas", true) };
        Supernova("Supernova Typ Ia", "thermonukleare Explosion – der weiße Zwerg zerreißt vollständig", 1.38, 5e9);
        var sn = Segs[^1];
        sn.Core1 = Norm(Comp(0, 0, 0.02, 0, 0.1, 0, 0.02, 0.2, 0.06, 0.6));
        sn.Text = "Eine Brennfront rast durch den weißen Zwerg und verwandelt in einer Sekunde etwa 0,6 Sonnenmassen in radioaktives Nickel. Weil alle Typ-Ia-Supernovae fast " +
                  "gleich hell sind, dienen sie als „Standardkerzen“ – mit ihnen wurde die beschleunigte Ausdehnung des Universums entdeckt (Nobelpreis 2011). Kein Wasserstoff im Spektrum, " +
                  "dafür Silizium. Der Begleiter fliegt mit Bahngeschwindigkeit davon.";
        Nothing("Übrig bleibt kein Sternrest – nur die sich ausdehnende Trümmerwolke voller Eisen und der fortgeschleuderte Begleitstern.");
        Ending = $"Weißer Zwerg + Begleiter → Supernova Typ Ia – kein Überrest"; EndingShort = "Typ-Ia-Supernova";
    }

    void Nothing(string text)
    {
        var nth = Add("Kein Überrest", 1e6, Look.Nothing, 5, (0, 1e-3, 3000), (1, 1e-3, 3000));
        nth.RFixed = 1e-9; nth.M0 = nth.M1 = 0;
        nth.Text = text;
        Remnant = "kein Überrest"; RemnantMass = 0;
    }

    Segment WhiteDwarf(double mWD, string kind, double T0, double Lprev)
    {
        double R = 0.0126 * Math.Pow(mWD, -1.0 / 3) * Math.Sqrt(Math.Max(1 - Math.Pow(mWD / 1.44, 4.0 / 3), 0.02));
        // nahtlos: der freigelegte Kern schrumpft am Ende der vorigen Phase genau auf die Größe des weißen Zwergs
        // (er läuft im HR-Diagramm auf die Abkühlspur, Leuchtkraft fällt bei gleicher Temperatur)
        if (Segs.Count > 0 && Segs[^1].RFixed < 0)
        {
            var p = Segs[^1].Path.ToList();
            var last = p[^1];
            p.RemoveAt(p.Count - 1);
            if (p.Count == 0 || p[^1].f < 0.85) p.Add((0.85, last.L, last.T));         // alter Endpunkt rückt etwas vor
            p.Add((1.0, Lum(R, T0), T0));
            Segs[^1].Path = p.ToArray();
        }
        var wd = Add("Weißer Zwerg", 1e10, Look.WhiteDwarf, 5, (0, 1, T0), (0.1, 1, 30000), (0.5, 1, 9000), (1, 1, 4000));
        wd.RFixed = R; wd.M1 = mWD; wd.M0 = mWD; wd.Tc0 = 1e8; wd.Tc1 = 3e6; wd.Rho0 = 1e6 * Math.Pow(mWD / 0.6, 2); wd.Rho1 = wd.Rho0;
        wd.Reactions = new[] { "keine Fusion mehr – nur Auskühlen" };
        wd.Core = $"entarteter Kern aus {kind}, getragen vom Druck der Elektronen";
        double earth = R * RSunKm / 6371;
        wd.Text = $"Übrig bleibt ein weißer Zwerg: {mWD:0.00} Sonnenmassen in einer Kugel von {R * RSunKm:0} km – nur {earth:0.0}-mal so groß wie die Erde. Ein Teelöffel davon " +
                  "wöge Tonnen. Ihn trägt allein der Quantendruck der Elektronen (Pauli-Prinzip), deshalb kann er höchstens 1,44 Sonnenmassen haben (Chandrasekhar-Grenze). " +
                  "Er kühlt über Milliarden Jahre aus, sein Kern kristallisiert zu einem „Diamanten“ – nach > 10¹⁵ Jahren wäre er ein schwarzer Zwerg.";
        wd.Core1 = wd.Core0;
        RemnantMass = mWD; Remnant = $"Weißer Zwerg ({kind}, {mWD:0.00} M☉)";
        return wd;
    }

    // ------------------------------------------------------------------------------------------------ Massereiche Sterne
    void Massive(double m, double L1, double T1, double tMS)
    {
        double zf = Math.Pow(Z / 0.014, 0.85);
        // Massenverlust bis zum Ende (Geneva-Modelle, Z☉): 15 M☉ ≈ 12 %, 25 ≈ 40 %, 40 ≈ 60 %, 60 ≈ 74 %, 150 ≈ 80 %
        double lm = Math.Log10(m);
        double loss = (m < 15 ? 0.05 + 0.012 * (m - 9)
                     : 0.12 + 0.62 * Math.Pow(Math.Clamp((lm - 1.1761) / 0.6021, 0, 1), 0.8) + 0.06 * Math.Clamp((lm - 1.7782) / 0.3979, 0, 1)) * zf + Rot * 0.08;
        loss = Math.Clamp(loss * Wind, 0, 0.95);
        double mf = m * (1 - loss);
        double mHe = 0.1077 * Math.Pow(m, 1.35) * (1 + 0.25 * Rot);
        if (mHe > mf) mHe = mf;
        // sehr schnelle Rotation bei wenig Metallen: der Stern mischt sich ganz durch (chemisch homogene Entwicklung) und wird
        // als Ganzes zu Helium – ohne Wasserstoffhülle, aber mit viel Drehimpuls (Kandidat für einen Gammablitz)
        if (Rot > 0.5 && Z < 0.004 && m > 20) mHe = mf;
        double env = mf - mHe;
        double mCO = 0.62 * Math.Pow(mHe, 1.05);
        double Lp = L1 * 1.3;
        // Begleiter: der Überriese würde größer als seine Roche-Grenze → Hülle fließt ab (fast ganz: Typ Ib/c, teilweise: Typ IIb)
        double Rsg = Rad(Lp * 1.4, 3600);
        if (RocheR < Rsg && env > 0.3)
        {
            Stripped = true;
            env = RocheR < 0.3 * Rsg ? 0 : Math.Min(env, 0.5);
            mf = mHe + env;
        }
        bool wr = env < 0.3, lbv = m > 40 && Z > 0.004 && !Stripped, blueEnd = Z < 0.004 && m > 12 && !wr;
        bool yellow = Stripped && !wr;                                          // halb abgestreift: gelber Überriese (Vorläufer von SN 1993J)
        double Tend = wr ? 90000 : yellow ? 8000 : blueEnd ? 16000 : 3600 * Math.Pow(Math.Clamp(Z / 0.014, 0.3, 3), -0.04);

        // Übergang nach dem Hauptreihenende
        var cr = Add("Übergang zum Überriesen", 0.012 * tMS, Look.Star, 2, (0, L1, T1), (1, Lp, blueEnd ? 20000 : wr && Stripped ? 30000 : 5000));
        cr.Tc1 = 9e7; cr.Rho1 = 500; cr.M1 = m - (m - mf) * 0.2;
        cr.Reactions = new[] { "H-Schale: 4 ¹H → ⁴He (CNO)" };
        cr.Core = "Heliumkern zieht sich zusammen"; cr.ShellBurn = "Wasserstoff-Schalenbrennen";
        cr.Text = "Der Wasserstoff im Kern ist nach nur " + Fmt(tMS) + " verbraucht. Der Stern kreuzt das HR-Diagramm in wenigen zehntausend Jahren – " +
                  "er bleibt fast gleich hell, bläht sich aber gewaltig auf.";
        cr.Onion = new[] { new Shell(mHe / mf * 0.7, El.He, "He-Kern", false), new Shell(mHe / mf, El.H, "H-Schale", true), new Shell(1, El.H, "Hülle", false) };

        string sgName = wr ? (Stripped && mHe < 8 ? "Nackter Heliumstern" : "Wolf-Rayet-Stern") : yellow ? "Gelber Überriese" : blueEnd ? "Blauer Überriese" : "Roter Überriese";
        var points = new List<(double, double, double)> { (0, Lp, cr.Path[^1].T) };
        if (lbv && !blueEnd)
        {
            // leuchtkräftiger blauer Veränderlicher: Ausbrüche schleudern Hülle ab, dann Wolf-Rayet
            points.Add((0.3, Lp * 1.2, 8000)); points.Add((0.4, Lp * 1.6, 20000)); points.Add((0.5, Lp * 1.3, 9000));
        }
        else if (wr && !Stripped)
        {
            // erst roter Überriese, der Wind trägt die Hülle ab, dann wandert der Stern zurück nach links (heiß)
            points.Add((0.08, Lp * 1.05, 3900)); points.Add((0.45, Lp * 1.15, 3800)); points.Add((0.7, Lp * 1.25, 20000));
        }
        else if (Stripped)
            points.Add((0.15, Lp * 1.05, wr ? 12000 : 6000));                   // die Hülle fließt schon beim Aufblähen ab
        else if (!blueEnd)
            points.Add((0.08, Lp * 1.05, Tend * 1.05));                          // die Lücke ist schnell durchquert, dann lange rot
        points.Add((1, Lp * 1.4, Tend));
        var he = Add(lbv && !blueEnd ? "Leuchtkräftiger Blauer Veränderlicher → " + sgName : wr && !Stripped ? "Roter Überriese → " + sgName : sgName, 0.1 * tMS, Look.Star, 2, points.ToArray());
        he.M1 = mf; he.Tc0 = 1.2e8; he.Tc1 = 3e8; he.Rho0 = 700; he.Rho1 = 3000;
        he.Core1 = Norm(Comp(0, 0, 0.2, 0, 0.75, Init[2] + Init[3] + Init[4] * 0.3, Init[6], Init[7], Init[8], Init[9]));
        he.Reactions = new[] { "3 ⁴He → ¹²C + 7,3 MeV", "¹²C + ⁴He → ¹⁶O + γ", "Schale: 4 ¹H → ⁴He" };
        he.Core = "Heliumbrennen"; he.ShellBurn = "Wasserstoff-Schalenbrennen";
        string why = Stripped ? $"Der Begleitstern ({CompM:0.##} M☉, {Sep:0.##} AE entfernt) hat die Hülle über den inneren Lagrange-Punkt abgezogen, als der Stern über " +
                                $"≈ {RocheR:0} Sonnenradien wuchs. " : "";
        he.Text = wr
            ? why + (Stripped ? "Übrig ist ein nackter, über 50 000 K heißer Heliumkern" + (mHe < 8 && Stripped ? " – zu leicht für die dichten Winde eines echten Wolf-Rayet-Sterns." : ", der als Wolf-Rayet-Stern weiter Masse abbläst.")
                              : "Erst ein roter Überriese, dann haben starke Winde" + (Rot > 0.3 ? " (und die schnelle Rotation)" : "") + " die ganze Wasserstoffhülle fortgeblasen: " +
                                "Ein Wolf-Rayet-Stern – ein nackter, über 50 000 K heißer Heliumkern, der pro Jahr fast eine Hunderttausendstel Sonnenmasse verliert.")
            : yellow ? why + "Mit nur noch einem dünnen Rest Wasserstoff bleibt er ein gelber Überriese – genau so ein Stern explodierte als SN 1993J (Typ IIb)."
            : blueEnd
                ? "Metallarm (wie in jungen Galaxien) bleibt der Stern kompakt und blau – auch der Vorgänger der Supernova 1987A war ein blauer Überriese."
                : $"Ein roter Überriese wie Beteigeuze oder Antares: ≈ {Math.Sqrt(Lp * 1.4) * Math.Pow(TSun / 3600, 2):0} Sonnenradien – an die Stelle der Sonne gesetzt, " +
                  "reichte er bis über die Bahn von Mars oder sogar Jupiter. Riesige Konvektionszellen brodeln an der Oberfläche." +
                  (lbv ? " Zuvor schleudert er als leuchtkräftiger Blauer Veränderlicher (wie η Carinae) in gewaltigen Ausbrüchen Hülle ab." : "");
        double sh = mHe / mf;
        he.Onion = new[] { new Shell(mCO / mf * 0.7, El.C, "Kern: He → C, O", true), new Shell(sh, El.He, "Helium", false), new Shell(Math.Min(1, sh * 1.03), El.H, "H-Schale", true), new Shell(1, El.H, wr ? "–" : "Hülle", false) };

        // späte Brennphasen
        double s25 = 25 / m;
        double Lb = Lp * 1.4;
        void Burn(string name, double yrs, double tc, double rho, double[] coreEnd, string[] rx, string core, string text, Shell[] onion)
        {
            var b = Add(name, yrs, Look.Star, 3, (0, Lb, Tend), (1, Lb * 1.05, Tend));
            b.Tc1 = tc; b.Rho1 = rho; b.Core1 = coreEnd; b.Reactions = rx; b.Core = core; b.Text = text; b.Onion = onion; b.ShellBurn = "mehrere Schalen gleichzeitig";
        }
        double f = 1 / mf;
        Shell[] Onion(int depth)
        {
            var list = new List<Shell>();
            double fe = 1.4 * f, si = 1.8 * f, o = mCO * 0.35 * f, ne = mCO * 0.6 * f, c = mCO * f;
            if (depth >= 5) list.Add(new Shell(fe, El.Fe, "Eisenkern", false));
            if (depth >= 4) list.Add(new Shell(si, El.Si, "Si, S", depth == 4));
            if (depth >= 3) list.Add(new Shell(o, El.O, "O", depth == 3));
            if (depth >= 2) list.Add(new Shell(ne, El.Ne, "O, Ne, Mg", depth == 2));
            list.Add(new Shell(c, El.C, "C, O", depth == 1));
            list.Add(new Shell(sh, El.He, "He", true));
            if (!wr) { list.Add(new Shell(Math.Min(1, sh * 1.02), El.H, "H-Schale", true)); list.Add(new Shell(1, El.H, "Hülle", false)); }
            return list.ToArray();
        }
        Burn("Kohlenstoffbrennen", 600 * s25 * s25, 8e8, 2e5, Norm(Comp(0, 0, 0.02, 0, 0.6, 0.3, 0.08)),
             new[] { "¹²C + ¹²C → ²⁰Ne + ⁴He", "¹²C + ¹²C → ²³Na + ¹H", "ab hier tragen Neutrinos die meiste Energie davon" },
             "Kohlenstoffbrennen", "Ab jetzt rast die Uhr: Der Kern verliert mehr Energie durch Neutrinos als durch Licht. Kohlenstoff brennt in wenigen hundert bis tausend Jahren zu Neon, Natrium und Magnesium – außen merkt man davon nichts.",
             Onion(1));
        Burn("Neonbrennen", 1.0 * Math.Pow(s25, 1.5), 1.5e9, 4e6, Norm(Comp(0, 0, 0, 0, 0.75, 0.02, 0.2, 0.03)),
             new[] { "²⁰Ne + γ → ¹⁶O + ⁴He (Photodesintegration)", "²⁰Ne + ⁴He → ²⁴Mg + γ" },
             "Neonbrennen", "Bei 1,5 Milliarden K zerschlagen energiereiche Gammastrahlen Neonkerne; die frei werdenden Heliumkerne lagern sich an andere an. Dauer: etwa ein Jahr.",
             Onion(2));
        Burn("Sauerstoffbrennen", 0.5 * Math.Pow(s25, 1.5), 2.1e9, 1e7, Norm(Comp(0, 0, 0, 0, 0.02, 0, 0.03, 0.6, 0.35)),
             new[] { "¹⁶O + ¹⁶O → ²⁸Si + ⁴He", "¹⁶O + ¹⁶O → ³¹P + ¹H, ³²S + γ" },
             "Sauerstoffbrennen", "Sauerstoff verschmilzt zu Silizium und Schwefel – in wenigen Monaten.",
             Onion(3));
        Burn("Siliziumbrennen", 1.0 / 365 * s25, 3.5e9, 1e8, Norm(Comp(0, 0, 0, 0, 0, 0, 0, 0.05, 0.03, 0.92)),
             new[] { "²⁸Si + 7 ⁴He → ⁵⁶Ni (Kette von Alpha-Einfängen)", "⁵⁶Ni → ⁵⁶Co → ⁵⁶Fe", "Eisen: höchste Bindungsenergie – Fusion liefert keine Energie mehr" },
             "Siliziumbrennen → Eisenkern", "In nur einem Tag wird Silizium zu Nickel und Eisen. Eisen ist das Ende der Kette: Seine Kerne sind am festesten gebunden, " +
             "aus ihrer Fusion lässt sich keine Energie mehr gewinnen. Der Eisenkern wächst – ohne Energiequelle.",
             Onion(4));

        // Ende
        var col = Add("Kernkollaps", 1e-8, Look.Collapse, 4, (0, Lb, Tend), (1, Lb, Tend));
        col.Event = true; col.Tc1 = 1e11; col.Rho1 = 3e14; col.Onion = Onion(5);
        col.Reactions = new[] { "⁵⁶Fe + γ → 13 ⁴He + 4 n (Photodesintegration)", "p + e⁻ → n + ν (Neutronisierung)", "10⁵⁸ Neutrinos tragen 99 % der Energie" };
        col.Core = "Eisenkern stürzt mit ¼ Lichtgeschwindigkeit ein";
        col.Text = "Hat der Eisenkern ≈ 1,4 Sonnenmassen, trägt ihn der Elektronendruck nicht mehr: Er stürzt in einer Zehntelsekunde von Erdgröße auf 20 km zusammen. " +
                   "Protonen und Elektronen verschmelzen zu Neutronen, bis die Kernmaterie hart wird und das einstürzende Material abprallt.";

        double rem; bool bh;
        string snType = env > 1 ? (blueEnd ? "Typ II (pekuliar, wie SN 1987A)" : "Typ II-P") : env > 0.1 ? "Typ IIb" : (m > 35 || Rot > 0.5 || (Stripped && m > 20) ? "Typ Ic" : "Typ Ib");
        if (mHe >= 133)
        {
            Add("Direkter Kollaps", 1e-5, Look.Collapse, 4, (0, Lb, Tend), (1, Lb, Tend)).Text =
                "Ein so gewaltiger Kern lässt sich durch nichts mehr aufhalten: Er stürzt direkt in ein Schwarzes Loch – ohne Explosion. Der Stern verschwindet einfach vom Himmel.";
            Segs[^1].Event = true;
            BlackHole(mf, false);
            Ending = $"Direkter Kollaps → Schwarzes Loch ({mf:0} M☉)"; EndingShort = "Direkter Kollaps → Schwarzes Loch";
            return;
        }
        if (mHe >= 64)
        {
            col.Name = "Paarinstabilität";
            col.Reactions = new[] { "γ + γ → e⁺ + e⁻ (Photonen werden zu Materie)", "explosives Sauerstoffbrennen: ¹⁶O + ¹⁶O → ²⁸Si …", "bis zu 50 M☉ radioaktives ⁵⁶Ni" };
            col.Text = "Im über einer Milliarde Grad heißen Kern werden Gammaphotonen so energiereich, dass sie sich in Elektron-Positron-Paare verwandeln. Dem Kern fehlt plötzlich Strahlungsdruck – " +
                       "er sackt zusammen, und der Sauerstoff zündet explosiv.";
            Supernova("Paarinstabilitäts-Supernova", "hellste Art von Supernova – zerreißt den Stern vollständig", mf, Lb * 30);
            var nth = Add("Kein Überrest", 1e6, Look.Nothing, 5, (0, 1e-3, 3000), (1, 1e-3, 3000));
            nth.RFixed = 1e-9; nth.M0 = nth.M1 = 0;
            nth.Text = "Nichts bleibt übrig – kein Neutronenstern, kein Schwarzes Loch. Alles Material, darunter Unmengen Eisen, fliegt ins All. Solche Riesensterne gab es vermutlich " +
                       "vor allem im frühen, metallarmen Universum (Population III).";
            Remnant = "kein Überrest"; RemnantMass = 0;
            Ending = "Paarinstabilitäts-Supernova – kein Überrest"; EndingShort = "Paarinstabilität – nichts bleibt";
            return;
        }
        if (mHe >= 32)
        {
            rem = Math.Min(mf, 45); bh = true;
            Supernova("Pulsierende Paarinstabilität + Kollaps", "mehrere Ausbrüche schleudern Hülle ab, dann stürzt der Kern ein", mf - rem, Lb * 8);
        }
        else if (mCO < 6.5)
        {
            rem = Math.Min(1.22 + 0.07 * mCO, 2.0); bh = false;
            Supernova($"Supernova {snType}", "Kernkollaps-Supernova", mf - rem, Lb * 1e3);
        }
        else if (mCO < 14)
        {
            double fb = Math.Pow((mCO - 6.5) / 7.5, 2);
            rem = 1.6 + (mf - 1.6) * fb; bh = rem > 2.3;
            Supernova($"Supernova {snType}" + (bh ? " (mit Rückfall)" : ""), bh ? "ein Teil des Materials fällt zurück" : "Kernkollaps-Supernova", mf - rem, Lb * 300);
        }
        else
        {
            rem = mf; bh = true;
            var fs = Add("Gescheiterte Supernova", 1e-3, Look.Collapse, 4, (0, Lb, Tend), (1, Lb * 0.5, Tend));
            fs.Event = true;
            fs.Text = "Die Stoßwelle bleibt stecken: Der Kern ist zu schwer, die Neutrinos schaffen es nicht, sie wiederzubeleben. Der Stern fällt fast vollständig in sich zusammen " +
                      "– nur ein schwaches Aufleuchten, dann ist er verschwunden. (Astronomen haben solche „verschwindenden Sterne“ tatsächlich beobachtet.)";
        }
        bool grb = bh && Rot > 0.5 && Z < 0.008 && env < 0.5;
        bool magnetar = !bh && Rot > 0.6;
        if (bh) BlackHole(rem, grb); else NeutronStar(rem, magnetar);
        string endKind = bh ? $"Schwarzes Loch ({rem:0.#} M☉)" : magnetar ? $"Magnetar ({rem:0.00} M☉)" : $"Neutronenstern/Pulsar ({rem:0.00} M☉)";
        string sn = Segs.FirstOrDefault(s => s.Look == Look.Supernova)?.Name ?? "Gescheiterte Supernova";
        Ending = (grb ? "Kollapsar mit Gammablitz, " : "") + sn + " → " + endKind;
        EndingShort = (bh ? "Supernova → Schwarzes Loch" : magnetar ? "Supernova → Magnetar" : "Supernova → Neutronenstern");
        if (sn == "Gescheiterte Supernova") EndingShort = "Kollaps → Schwarzes Loch";
    }

    void Supernova(string name, string sub, double ejecta, double Lpeak)
    {
        var sn = Add(name, 1.0, Look.Supernova, 4, (0, 1e8, 30000), (0.08, 1e9, 15000), (0.4, 1e8, 7000), (1, 1e7, 5000));
        sn.Event = true; sn.Tc1 = 1e9; sn.Rho1 = 1;
        sn.Reactions = new[] { "explosive Fusion in der Stoßwelle: ²⁸Si → ⁵⁶Ni", "r-Prozess? schneller Neutroneneinfang (Gold, Uran …)", "⁵⁶Ni → ⁵⁶Co → ⁵⁶Fe lässt das Licht monatelang nachglühen" };
        sn.Core = sub;
        sn.Text = $"Die Stoßwelle – von Neutrinos aus dem Kern neu angefacht – zerreißt den Stern: {ejecta:0.#} Sonnenmassen fliegen mit 10 000 km/s ins All. " +
                  "Für Wochen leuchtet die Supernova heller als ihre ganze Galaxie. In der Stoßwelle entstehen neue Elemente; Eisen, Calcium, Sauerstoff in deinem Körper " +
                  "stammen aus solchen Explosionen. Die Überreste bleiben Zehntausende Jahre als leuchtender Nebel sichtbar (wie der Krebsnebel).";
        sn.M1 = Math.Max(sn.M0 - ejecta, 0);
        sn.Onion = Array.Empty<Shell>();
        sn.Core1 = Norm(Comp(0, 0.3, 0.05, 0, 0.3, 0.05, 0.05, 0.1, 0.05, 0.1));
    }

    void NeutronStar(double mNS, bool magnetar)
    {
        var ns = Add(magnetar ? "Magnetar" : "Neutronenstern / Pulsar", 1e7, magnetar ? Look.Magnetar : Look.NeutronStar, 5, (0, 1, 1e6), (0.3, 1, 3e5), (1, 1, 8e4));
        ns.RFixed = 12.0 / RSunKm; ns.M0 = ns.M1 = mNS; ns.Tc0 = 1e11; ns.Tc1 = 1e8; ns.Rho0 = ns.Rho1 = 5e14;
        ns.Core0 = Comp(0, 0, 0, 0, 0, 0, 0, 0, 0, 1); ns.Core1 = ns.Core0;
        ns.Reactions = new[] { "keine Fusion – Materie aus Neutronen", "Kruste: Eisenkerne, Kern: Neutronenflüssigkeit (Suprafluid)" };
        ns.Core = "Neutronenmaterie, so dicht wie ein Atomkern";
        ns.Text = magnetar
            ? $"Ein Magnetar: {mNS:0.00} Sonnenmassen in 24 km Durchmesser mit einem Magnetfeld von 10¹¹ Tesla – dem stärksten im Universum. Sternbeben auf seiner Kruste lösen Gammablitze aus."
            : $"Ein Neutronenstern: {mNS:0.00} Sonnenmassen in einer Kugel von nur 24 km – eine Stadt voller Atomkernmaterie, ein Teelöffel wöge eine Milliarde Tonnen. " +
              "Er dreht sich (Drehimpulserhaltung!) viele Male pro Sekunde; seine Strahlkegel streichen wie ein Leuchtturm über die Erde – ein Pulsar. Den Neutronenstern hält der " +
              "Quantendruck der Neutronen; über ≈ 2,3 Sonnenmassen (Tolman-Oppenheimer-Volkoff-Grenze) würde er zum Schwarzen Loch.";
        Remnant = (magnetar ? "Magnetar" : "Neutronenstern") + $" ({mNS:0.00} M☉)"; RemnantMass = mNS;
    }

    void BlackHole(double mBH, bool grb)
    {
        double rs = 2.95 * mBH;
        var bh = Add(grb ? "Schwarzes Loch (Kollapsar)" : "Schwarzes Loch", 1e10, Look.BlackHole, 5, (0, 1e-3, 3000), (1, 1e-3, 3000));
        bh.RFixed = rs / RSunKm; bh.M0 = bh.M1 = mBH; bh.Tc0 = bh.Tc1 = 1; bh.Rho0 = bh.Rho1 = 1e16;
        bh.Core0 = new double[10]; bh.Core1 = bh.Core0;
        bh.Reactions = new[] { "keine – alle Materie ist hinter dem Ereignishorizont verschwunden" };
        bh.Core = "Singularität (nach der Allgemeinen Relativitätstheorie)";
        bh.Text = $"Nichts kann den Kollaps mehr aufhalten: Ein Schwarzes Loch mit {mBH:0.#} Sonnenmassen und einem Ereignishorizont von {2 * rs:0} km Durchmesser. Selbst Licht entkommt ihm nicht. " +
                  (grb ? "Weil der Stern schnell rotierte, bildete sich um das junge Loch eine Scheibe, die zwei Jets mit fast Lichtgeschwindigkeit durch den Stern schoss – ein Gammablitz, " +
                         "für Sekunden das hellste Ereignis im Universum." : "Es verrät sich nur durch seine Schwerkraft – etwa an einem Begleitstern, oder wenn es Gas verschlingt. (Siehe Seite „Singularität“.)");
        Remnant = $"Schwarzes Loch ({mBH:0.#} M☉)"; RemnantMass = mBH;
    }

    // ------------------------------------------------------------------------------------------------ Text
    public static string Fmt(double years)
    {
        if (years >= 1e9) return $"{years / 1e9:0.##} Mrd. Jahre";
        if (years >= 1e6) return $"{years / 1e6:0.##} Mio. Jahre";
        if (years >= 1e4) return $"{years / 1e3:0} 000 Jahre".Replace(" 000 000", " Mio.");
        if (years >= 2) return $"{years:0} Jahre";
        if (years >= 2.0 / 365) return $"{years * 365:0} Tage";
        if (years >= 2.0 / 8760) return $"{years * 8760:0} Stunden";
        if (years >= 2.0 / 525600) return $"{years * 525600:0} Minuten";
        return $"{years * 3.156e7:0.###} Sekunden";
    }
}
