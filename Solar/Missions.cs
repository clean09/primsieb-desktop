namespace PrimSieb.Solar;

/// <summary>3D-Modelle der Raumfahrzeuge (Nummern wie sdCraft in Solar.hlsl) und ihr Begrenzungsradius in km (mit Flamme größer).</summary>
public static class Craft
{
    public const int SaturnV = 0, CSM = 1, Capsule = 2, LM = 3, Voyager = 4, Cassini = 5, Webb = 6, Orion = 7, Rosetta = 8, Rover = 9, NewHorizons = 10, SLS = 11, ISS = 12, Aeroshell = 13, Rocket = 14;
    static readonly double[] R = { 0.056, 0.0086, 0.0027, 0.006, 0.0135, 0.0116, 0.0118, 0.0097, 0.0163, 0.003, 0.0024, 0.05, 0.062, 0.0027, 0.026 };
    public static double Radius(int model, bool plume) => plume && model is SaturnV or SLS ? 0.14 : plume && model == Rocket ? 0.07 : R[model];
}

/// <summary>Bahnmechanik für Missionen: Lambert-Problem und Kepler-Bahn aus einem Zustandsvektor.</summary>
public static class OrbitMath
{
    // Stumpff-Funktionen (Reihen nahe 0 gegen Auslöschung)
    static double C(double z) => Math.Abs(z) < 1e-3 ? 0.5 - z / 24 + z * z / 720
        : z > 0 ? (1 - Math.Cos(Math.Sqrt(z))) / z : (Math.Cosh(Math.Sqrt(-z)) - 1) / -z;
    static double S(double z)
    {
        if (Math.Abs(z) < 1e-3) return 1.0 / 6 - z / 120 + z * z / 5040;
        if (z > 0) { double s = Math.Sqrt(z); return (s - Math.Sin(s)) / (s * s * s); }
        double t = Math.Sqrt(-z); return (Math.Sinh(t) - t) / (t * t * t);
    }

    /// <summary>
    /// Lambert-Problem (universelle Variablen, nach Curtis): Geschwindigkeit am Start, um in dt Sekunden von r1 nach r2 zu
    /// kommen (km, km³/s²). nref legt den Umlaufsinn fest (Bahnnormale zeigt in diese Richtung) – so wird je nach Lage der
    /// kurze oder der lange Weg gewählt. Die Funktion F(z) wächst mit z → Bisektion ist robust (auch hyperbolisch).
    /// </summary>
    public static DVec Lambert(DVec r1, DVec r2, double dt, double mu, DVec nref)
    {
        double R1 = r1.Len, R2 = r2.Len;
        double cos = Math.Clamp(r1.Dot(r2) / (R1 * R2), -1, 1);
        double th = Math.Acos(cos);
        if (r1.Cross(r2).Dot(nref) < 0) th = 2 * Math.PI - th;
        double A = Math.Sin(th) * Math.Sqrt(R1 * R2 / Math.Max(1 - cos, 1e-12));
        double Y(double z) => R1 + R2 + A * (z * S(z) - 1) / Math.Sqrt(C(z));
        double F(double z)
        {
            double y = Y(z);
            if (y < 0 || double.IsNaN(y)) return double.NegativeInfinity;
            return Math.Pow(y / C(z), 1.5) * S(z) + A * Math.Sqrt(y) - Math.Sqrt(mu) * dt;
        }
        double lo = -4e4, hi = 4 * Math.PI * Math.PI - 1e-9;
        for (int k = 0; k < 200; k++)
        {
            double m = 0.5 * (lo + hi), f = F(m);
            if (double.IsNaN(f) || f > 0) hi = m; else lo = m;
        }
        double zz = 0.5 * (lo + hi), yv = Y(zz);
        double fl = 1 - yv / R1, g = A * Math.Sqrt(yv / mu);
        return (r2 - r1 * fl) / g;
    }

    /// <summary>Kepler-Bahn (Ellipse oder Hyperbel) aus Ort (km) und Geschwindigkeit (km/s) zur Zeit t0 (JD).</summary>
    public sealed class Conic
    {
        readonly DVec _p, _q;
        readonly double _a, _e, _n, _m0, _t0;
        public Conic(DVec r, DVec v, double mu, double t0)
        {
            _t0 = t0;
            var h = r.Cross(v);
            var ev = v.Cross(h) / mu - r / r.Len;
            _e = ev.Len;
            double energy = v.Len2 / 2 - mu / r.Len;
            _a = -mu / (2 * energy);
            if (_e < 1e-9) { _p = r.Norm; _e = 0; } else _p = ev / _e;
            _q = h.Norm.Cross(_p);
            double nu = Math.Atan2(r.Dot(_q), r.Dot(_p));
            if (_e < 1)
            {
                double E = 2 * Math.Atan(Math.Sqrt((1 - _e) / (1 + _e)) * Math.Tan(nu / 2));
                _m0 = E - _e * Math.Sin(E);
            }
            else
            {
                double H = 2 * Math.Atanh(Math.Clamp(Math.Sqrt((_e - 1) / (_e + 1)) * Math.Tan(nu / 2), -0.999999999, 0.999999999));
                _m0 = _e * Math.Sinh(H) - H;
            }
            _n = Math.Sqrt(mu / Math.Pow(Math.Abs(_a), 3));
        }
        public DVec At(double jd)
        {
            double M = _m0 + _n * (jd - _t0) * 86400;
            double x, y;
            if (_e < 1)
            {
                double E = Astro.SolveKepler(M, _e);
                x = _a * (Math.Cos(E) - _e); y = _a * Math.Sqrt(1 - _e * _e) * Math.Sin(E);
            }
            else
            {
                double H = Astro.SolveKepler(M, _e), aa = Math.Abs(_a);
                x = aa * (_e - Math.Cosh(H)); y = aa * Math.Sqrt(_e * _e - 1) * Math.Sinh(H);
            }
            return _p * x + _q * y;
        }
    }

    /// <summary>Vektor v (senkrecht zu n) um die Achse n drehen.</summary>
    public static DVec Rot(DVec v, DVec n, double ang) => v * Math.Cos(ang) + n.Cross(v) * Math.Sin(ang);
}

/// <summary>Ein Abschnitt im Ablauf einer Mission (Zeitpunkt, Titel, Erklärung, Kamera und Zeitraffer für den Autopiloten).</summary>
public sealed record MissionPhase(double Jd, string Title, string Text, string Look, double Rate, double Dist);

/// <summary>
/// Raumflug-Mission: Bahn als Folge von Zeitfenstern, jedes mit einer Ortsfunktion (heliozentrisch, km). Die Abschnitte
/// schließen lückenlos aneinander an: Übergänge zwischen Bahnen sind Transferbahnen, die genau am Ende des einen und am Anfang
/// des nächsten Abschnitts liegen (Lambert-Lösung) – Geschwindigkeitssprünge dazwischen sind die Triebwerkszündungen.
/// </summary>
public sealed class Mission
{
    public string Name, Info, Trail = "Sonne", Route;
    public int Craft = -1;
    public readonly List<(double t0, double t1, Func<double, DVec> f)> Seg = new();
    public readonly List<MissionPhase> Phases = new();
    /// <summary>3D-Modell des Raumfahrzeugs ab Zeitpunkt t (Craft.Models), mit Triebwerksflamme.</summary>
    public readonly List<(double t, int model, bool plume)> Models = new();
    public (int model, bool plume) ModelAt(double jd)
    {
        var r = Models.Count > 0 ? (Models[0].model, Models[0].plume) : (4, false);
        foreach (var m in Models) if (m.t <= jd) r = (m.model, m.plume);
        return r;
    }
    public double Start => Seg[0].t0;
    public double End => Seg[^1].t1;
    public DVec At(double jd)
    {
        if (jd <= Seg[0].t0) return Seg[0].f(jd);
        foreach (var s in Seg) if (jd <= s.t1) return s.f(jd);
        return Seg[^1].f(jd);
    }
    public int PhaseAt(double jd) { int k = -1; for (int i = 0; i < Phases.Count; i++) if (Phases[i].Jd <= jd) k = i; return k; }
}

/// <summary>Die Missionen mit echten Zeitpunkten (UTC), Startplätzen, Landestellen und Vorbeiflug-Abständen.</summary>
public static class MissionCatalog
{
    static readonly List<Mission> _all = new();
    /// <summary>Alle Missionen (der Katalog der Himmelskörper legt sie beim ersten Zugriff an).</summary>
    public static List<Mission> All { get { _ = SolarCatalog.Bodies.Count; return _all; } }
    static List<Body> B => SolarCatalog.Bodies;                       // Eigenschaft: SolarCatalog ruft Build() aus seinem statischen Konstruktor

    static double T(string s) => Astro.ToJd(DateTime.SpecifyKind(DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc));
    static int I(string n) => SolarCatalog.Find(n).Index;
    static DVec Pos(string n, double jd) => Ephem.Abs(B[I(n)], jd);
    static double Mu(string n) => n == "Sonne" ? Astro.GMSun : B[I(n)].GM;
    const double S = 1.0 / 86400, Min = 1.0 / 1440, Hr = 1.0 / 24;

    // ---------------------------------------------------------------- Bausteine (Ortsfunktionen)
    static Func<double, DVec> Site(string body, double lat, double lon, double alt = 0) { int i = I(body); return t => Ephem.SurfacePoint(i, lat, lon, alt, t); }

    /// <summary>Kreisbahn, die zur Zeit tref über dem Punkt refDir (Richtung vom Körper aus) steht; Normale ≈ nHint; Umlauf = period (Tage, 0 = Kepler).</summary>
    static Func<double, DVec> Circ(string body, double altKm, double tref, Func<DVec> refDir, Func<DVec> nHint, double period = 0)
    {
        int bi = I(body);
        double r = B[bi].R + altKm, w = period > 0 ? 2 * Math.PI / (period * 86400) : Math.Sqrt(B[bi].GM / (r * r * r));
        DVec d0 = default, n = default; bool init = false;
        return t =>
        {
            if (!init) { d0 = refDir().Norm; var nh = nHint(); n = (nh - d0 * nh.Dot(d0)).Norm; init = true; }
            return Ephem.Abs(B[bi], t) + OrbitMath.Rot(d0, n, w * (t - tref) * 86400) * r;
        };
    }

    /// <summary>Parkbahn nach dem Start: Ebene aus Startort und Startazimut, Bahn steht zur Zeit tref um downrange (Grad) hinter dem Startort.</summary>
    static Func<double, DVec> Parking(string body, double altKm, double tref, double lat, double lon, double azDeg, double downrangeDeg, out Func<DVec> normal)
    {
        int bi = I(body);
        DVec N = default, start = default; bool ok = false;
        void Init()
        {
            if (ok) return;
            var (ex, ey, ez) = Ephem.Frame(bi, tref);
            double la = lat * Astro.Deg, lo = lon * Astro.Deg;
            var s = (ex * (Math.Cos(la) * Math.Cos(lo)) + ey * Math.Sin(la) + ez * (Math.Cos(la) * Math.Sin(lo))).Norm;
            var east = ey.Cross(s).Norm; var north = s.Cross(east);
            var v = east * Math.Sin(azDeg * Astro.Deg) + north * Math.Cos(azDeg * Astro.Deg);
            N = s.Cross(v).Norm; ok = true;
            start = OrbitMath.Rot(s, N, downrangeDeg * Astro.Deg);
        }
        normal = () => { Init(); return N; };
        double r = B[bi].R + altKm, w = Math.Sqrt(B[bi].GM / (r * r * r));
        return t => { Init(); return Ephem.Abs(B[bi], t) + OrbitMath.Rot(start, N, w * (t - tref) * 86400) * r; };
    }

    /// <summary>Transferbahn um den Zentralkörper: von a(ta) nach b(tb), Kepler-Bahn aus der Lambert-Lösung.</summary>
    static Func<double, DVec> Transfer(string center, Func<double, DVec> a, double ta, Func<double, DVec> b, double tb, Func<DVec> nref = null)
    {
        int ci = I(center); double mu = Mu(center);
        OrbitMath.Conic conic = null;
        return t =>
        {
            if (conic == null)
            {
                var r1 = a(ta) - Ephem.Abs(B[ci], ta); var r2 = b(tb) - Ephem.Abs(B[ci], tb);
                var n = nref?.Invoke() ?? DVec.UnitZ;
                var v1 = OrbitMath.Lambert(r1, r2, (tb - ta) * 86400, mu, n);
                conic = new OrbitMath.Conic(r1, v1, mu, ta);
            }
            return Ephem.Abs(B[ci], t) + conic.At(t);
        };
    }

    static Func<double, DVec> Blend(Func<double, DVec> a, Func<double, DVec> b, double t0, double t1) => t =>
    {
        double u = Math.Clamp((t - t0) / (t1 - t0), 0, 1); u = u * u * (3 - 2 * u);
        return DVec.Lerp(a(t), b(t), u);
    };

    /// <summary>Vorbeiflugpunkt: neben dem Körper im Abstand dist (km, vom Mittelpunkt), seitlich zur Bahnbewegung.</summary>
    static Func<double, DVec> Flyby(string body, double dist, double side = 1)
    {
        var bb = B[I(body)];
        return t => { var p = Ephem.Abs(bb, t); var v = Ephem.Vel(bb, t); return p + v.Cross(DVec.UnitZ).Norm * (dist * side); };
    }
    static Func<double, DVec> Follow(string body, DVec offset) { var bb = B[I(body)]; return t => Ephem.Abs(bb, t) + offset; }
    static Func<double, DVec> Radial(Orbit o) => t => o.Dir * (o.R0 + o.V * (t - o.Epoch));
    static Func<DVec> PoleOf(string body) { int i = I(body); return () => Ephem.Frame(i, Astro.J2000).ey; }

    static Mission New(string name, string craft, string info, string trail, string route = null)
    {
        var m = new Mission { Name = name, Info = info, Trail = trail, Craft = I(craft), Route = route };
        _all.Add(m);
        return m;
    }
    static void Attach(Mission m)
    {
        var b = B[m.Craft];
        b.Orbit = new Orbit { Kind = Orbit.K.Mission, Mission = m };
        b.Parent = 0; b.Approx = false; b.Surf = PrimSieb.Solar.Surf.Craft; b.Albedo = 0.6;
    }

    public static void Build()
    {
        if (_all.Count > 0) return;
        var earthPole = () => Astro.EqToEcl(new DVec(0, 0, 1));

        // ============================================================== Apollo 11
        {
            var m = New("Apollo 11", "Apollo 11", "Die erste bemannte Mondlandung: Neil Armstrong und Buzz Aldrin landeten mit der Mondfähre Eagle im Meer der Ruhe, " +
                        "Michael Collins blieb in der Kommandokapsel Columbia im Mondorbit. Die Bahn hier folgt der Besatzung.", "Erde", "Erde → Mondumlauf → Landung im Meer der Ruhe → Erde");
            double launch = T("1969-07-16 13:32:00"), ins = T("1969-07-16 13:43:49"), tli = T("1969-07-16 16:22:13"), loi = T("1969-07-19 17:21:50"),
                   pdi = T("1969-07-20 20:05:00"), land = T("1969-07-20 20:17:40"), step = T("1969-07-21 02:56:15"), lift = T("1969-07-21 17:54:00"),
                   orb2 = lift + 7 * Min, tei = T("1969-07-22 04:55:42"), entry = T("1969-07-24 16:35:05"), splash = T("1969-07-24 16:50:35");
            var ksc = Site("Erde", 28.6082, -80.6041, 0.05);
            var park = Parking("Erde", 190, ins, 28.6082, -80.6041, 72, 18, out var parkN);
            var tb = Site("Mond", 0.67408, 23.47297, 0.005);
            int moon = I("Mond");
            var lo1 = Circ("Mond", 110, land, () => tb(land) - Pos("Mond", land), () => -Ephem.Frame(moon, land).ey);
            var lo2 = Circ("Mond", 110, orb2, () => OrbitMath.Rot((tb(lift) - Pos("Mond", lift)).Norm, -Ephem.Frame(moon, lift).ey, 3 * Astro.Deg), () => -Ephem.Frame(moon, lift).ey);
            var splashSite = Site("Erde", 13.32, -169.15, 0);
            var entryPt = Site("Erde", 2.5, -175.5, 122);
            var outb = Transfer("Erde", park, tli + 6 * Min, lo1, loi, earthPole);
            var back = Transfer("Erde", lo2, tei + 3 * Min, entryPt, entry, earthPole);
            m.Seg.Add((launch - 1, launch, ksc));
            m.Seg.Add((launch, ins, Blend(ksc, park, launch, ins)));
            m.Seg.Add((ins, tli + 6 * Min, park));
            m.Seg.Add((tli + 6 * Min, loi, outb));
            m.Seg.Add((loi, pdi, lo1));
            m.Seg.Add((pdi, land, Blend(lo1, tb, pdi, land)));
            m.Seg.Add((land, lift, tb));
            m.Seg.Add((lift, orb2, Blend(tb, lo2, lift, orb2)));
            m.Seg.Add((orb2, tei + 3 * Min, lo2));
            m.Seg.Add((tei + 3 * Min, entry, back));
            m.Seg.Add((entry, splash, Blend(back, splashSite, entry, splash)));
            m.Seg.Add((splash, splash + 1, splashSite));
            m.Models.AddRange(new[] { (0.0, Craft.SaturnV, false), (launch, Craft.SaturnV, true), (ins, Craft.CSM, false), (pdi, Craft.LM, false), (orb2, Craft.CSM, false), (entry, Craft.Capsule, false) });
            m.Phases.Add(new(launch - 3 * Min, "Countdown in Florida"
, "Die 110 m hohe Saturn V steht auf Startrampe 39A im Kennedy Space Center. Sie ist bis heute eine der stärksten Raketen, die je geflogen sind.", "Apollo 11", 10 * S, 900));
            m.Phases.Add(new(launch, "Abheben", "13:32 UTC: Die fünf F-1-Triebwerke der ersten Stufe verbrennen 13 Tonnen Treibstoff pro Sekunde. Nach 12 Minuten ist Apollo 11 in der Umlaufbahn.", "Apollo 11", 10 * S, 1500));
            m.Phases.Add(new(ins, "Parkbahn um die Erde", "In 190 km Höhe umkreist das Raumschiff die Erde in 88 Minuten. Die Besatzung prüft alle Systeme, bevor es zum Mond geht.", "Apollo 11", 2 * Min, 9000));
            m.Phases.Add(new(tli, "Einschuss in die Mondbahn (TLI)", "Die dritte Stufe zündet ein zweites Mal für 6 Minuten: von 7,8 auf 10,8 km/s. Das reicht fast zum Verlassen der Erde – die Bahn ist eine lange Ellipse, deren fernes Ende der Mond kreuzt.", "Apollo 11", 30 * Min, 60000));
            m.Phases.Add(new(tli + 0.3, "Flug zum Mond", "Drei Tage Freiflug. Die Erdanziehung bremst das Raumschiff ab – auf halbem Weg ist es nur noch gut 1 km/s schnell. Erst nahe am Mond zieht dessen Schwerkraft wieder an.", "Apollo 11", 2 * Hr, 480000));
            m.Phases.Add(new(loi, "Einschwenken in die Mondumlaufbahn", "Hinter dem Mond, ohne Funkkontakt zur Erde, bremst das Haupttriebwerk 6 Minuten lang. Apollo 11 wird vom Mond eingefangen und umkreist ihn alle 2 Stunden.", "Apollo 11", 10 * Min, 6000));
            m.Phases.Add(new(pdi, "Landeanflug", "Eagle senkt sich aus 15 km Höhe. Armstrong übernimmt von Hand, weil der Computer auf ein Geröllfeld zusteuert – bei der Landung sind nur noch Sekunden Treibstoff übrig.", "Apollo 11", 10 * S, 400));
            m.Phases.Add(new(land, "„The Eagle has landed“", "20:17:40 UTC: Landung im Meer der Ruhe (0,67° N, 23,47° O). Die Erde steht hoch über dem Horizont – vom Landeplatz aus bewegt sie sich am Himmel kaum.", "Mond", 1 * Min, 2500));
            m.Phases.Add(new(step, "Der erste Schritt", "02:56 UTC: „That's one small step for man, one giant leap for mankind.“ 600 Millionen Menschen sehen live zu. Armstrong und Aldrin sammeln 21,5 kg Mondgestein.", "Mond", 1 * Min, 2500));
            m.Phases.Add(new(lift, "Rückstart vom Mond", "Die Aufstiegsstufe startet, die Abstiegsstufe bleibt als Startrampe zurück. Nach 7 Minuten ist Eagle im Orbit und koppelt später an Columbia an.", "Apollo 11", 20 * S, 600));
            m.Phases.Add(new(tei, "Einschuss in die Rückflugbahn (TEI)", "Wieder hinter dem Mond zündet das Triebwerk: Apollo 11 verlässt den Mond und fällt zweieinhalb Tage lang zur Erde zurück.", "Apollo 11", 2 * Hr, 480000));
            m.Phases.Add(new(entry, "Wiedereintritt", "Mit 11 km/s trifft die Kapsel auf die Atmosphäre. Der Hitzeschild glüht bei 2 700 °C, die Besatzung erfährt 6,5 g.", "Apollo 11", 10 * S, 3000));
            m.Phases.Add(new(splash, "Wasserung im Pazifik", "16:50 UTC: Fallschirme bremsen die Kapsel, sie landet südwestlich von Hawaii. Die USS Hornet nimmt die Besatzung auf – nach 8 Tagen, 3 Stunden und 18 Minuten.", "Apollo 11", 1 * Min, 3000));
            Attach(m);
        }

        // ============================================================== Apollo 13
        {
            var m = New("Apollo 13", "Apollo 13", "„Houston, we've had a problem.“ Auf dem Weg zum Mond explodierte ein Sauerstofftank. Die Landung fiel aus; die Besatzung überlebte in der Mondfähre " +
                        "und kehrte auf einer freien Rückkehrbahn um den Mond herum zur Erde zurück.", "Erde", "Erde → um den Mond herum → Erde");
            double launch = T("1970-04-11 19:13:00"), ins = T("1970-04-11 19:25:39"), tli = T("1970-04-11 21:48:47"), boom = T("1970-04-14 03:07:53"),
                   peri = T("1970-04-15 00:21:00"), entry = T("1970-04-17 17:53:00"), splash = T("1970-04-17 18:07:41");
            var ksc = Site("Erde", 28.6082, -80.6041, 0.05);
            var park = Parking("Erde", 190, ins, 28.6082, -80.6041, 72, 18, out var parkN);
            var far = new Func<double, DVec>(t => { var mp = Pos("Mond", t); var e = Pos("Erde", t); return mp + (mp - e).Norm * (1737.4 + 254); });
            var splashSite = Site("Erde", -21.63, -165.37, 0);
            var entryPt = Site("Erde", -30, -172, 122);
            var outb = Transfer("Erde", park, tli + 6 * Min, far, peri, earthPole);
            var back = Transfer("Erde", far, peri, entryPt, entry, earthPole);
            m.Seg.Add((launch - 1, launch, ksc));
            m.Seg.Add((launch, ins, Blend(ksc, park, launch, ins)));
            m.Seg.Add((ins, tli + 6 * Min, park));
            m.Seg.Add((tli + 6 * Min, peri, outb));
            m.Seg.Add((peri, entry, back));
            m.Seg.Add((entry, splash, Blend(back, splashSite, entry, splash)));
            m.Seg.Add((splash, splash + 1, splashSite));
            m.Models.AddRange(new[] { (0.0, Craft.SaturnV, false), (launch, Craft.SaturnV, true), (ins, Craft.CSM, false), (entry, Craft.Capsule, false) });
            m.Phases.Add(new(launch, "Abheben", "Jim Lovell, Jack Swigert und Fred Haise starten zur dritten Mondlandung – Ziel ist das Hochland Fra Mauro.", "Apollo 13", 10 * S, 1500));
            m.Phases.Add(new(tli, "Auf dem Weg zum Mond", "Der Flug verläuft ruhig – so ruhig, dass die Fernsehsender die Live-Übertragungen nicht mehr senden.", "Apollo 13", 2 * Hr, 480000));
            m.Phases.Add(new(boom, "„Houston, we've had a problem“", "55 Stunden nach dem Start explodiert Sauerstofftank 2. Strom, Wasser und Atemluft der Kommandokapsel schwinden. Die drei ziehen in die Mondfähre Aquarius um – gebaut für 2 Personen und 2 Tage.", "Apollo 13", 1 * Hr, 150000));
            m.Phases.Add(new(peri, "Um den Mond herum", "In 254 km Höhe über der Rückseite – 400 171 km von der Erde: Rekord für die größte Entfernung, die Menschen je von der Erde hatten. Die Schwerkraft des Mondes lenkt das Raumschiff zur Erde um.", "Apollo 13", 20 * Min, 20000));
            m.Phases.Add(new(entry, "Heimkehr", "Mit improvisierten CO₂-Filtern aus Pappe und Klebeband überleben sie. Die Kapsel wird gerade rechtzeitig wieder hochgefahren.", "Apollo 13", 10 * S, 3000));
            m.Phases.Add(new(splash, "Wasserung", "Alle drei Astronauten kehren unversehrt zurück – „ein erfolgreicher Fehlschlag“.", "Apollo 13", 1 * Min, 3000));
            Attach(m);
        }

        // ============================================================== Artemis I
        {
            var m = New("Artemis I", "Artemis I", "Der unbemannte Testflug des Orion-Raumschiffs auf der SLS-Rakete – Vorbereitung für die Rückkehr von Menschen zum Mond. " +
                        "Orion flog in eine weite, „rückläufige“ Bahn um den Mond (DRO) und kam nach 25 Tagen zurück.", "Erde", "Erde → weite Mondbahn → Erde");
            double launch = T("2022-11-16 06:47:44"), ins = launch + 9 * Min, tli = T("2022-11-16 08:14:00"), fb1 = T("2022-11-21 12:44:00"), dri = T("2022-11-25 21:52:00"),
                   dro = T("2022-12-01 21:53:00"), fb2 = T("2022-12-05 16:43:00"), entry = T("2022-12-11 17:20:00"), splash = T("2022-12-11 17:40:00");
            var ksc = Site("Erde", 28.627, -80.621, 0.05);
            var park = Parking("Erde", 185, ins, 28.627, -80.621, 70, 18, out var parkN);
            int moon = I("Mond");
            Func<DVec> moonOrbN = () => { var r = Pos("Mond", fb1) - Pos("Erde", fb1); var r2 = Pos("Mond", fb1 + 0.01) - Pos("Erde", fb1 + 0.01); return r.Cross(r2).Norm; };
            var near1 = new Func<double, DVec>(t => { var mp = Pos("Mond", t); var e = Pos("Erde", t); return mp + (mp - e).Norm * (1737.4 + 130); });
            var near2 = new Func<double, DVec>(t => { var mp = Pos("Mond", t); var e = Pos("Erde", t); return mp + (mp - e).Norm * (1737.4 + 127); });
            var droOrb = Circ("Mond", 68000, dri, () => Pos("Mond", dri) - Pos("Erde", dri), () => -moonOrbN(), 12.5);
            var splashSite = Site("Erde", 28.6, -117.6, 0);
            var entryPt = Site("Erde", 20, -150, 122);
            m.Seg.Add((launch - 1, launch, ksc));
            m.Seg.Add((launch, ins, Blend(ksc, park, launch, ins)));
            m.Seg.Add((ins, tli + 18 * Min, park));
            m.Seg.Add((tli + 18 * Min, fb1, Transfer("Erde", park, tli + 18 * Min, near1, fb1, earthPole)));
            m.Seg.Add((fb1, dri, Transfer("Mond", near1, fb1, droOrb, dri, () => -moonOrbN())));
            m.Seg.Add((dri, dro, droOrb));
            m.Seg.Add((dro, fb2, Transfer("Mond", droOrb, dro, near2, fb2, () => -moonOrbN())));
            m.Seg.Add((fb2, entry, Transfer("Erde", near2, fb2, entryPt, entry, earthPole)));
            m.Seg.Add((entry, splash, Blend(entryPt, splashSite, entry, splash)));
            m.Seg.Add((splash, splash + 1, splashSite));
            m.Models.AddRange(new[] { (0.0, Craft.SLS, false), (launch, Craft.SLS, true), (ins, Craft.Orion, false), (entry, Craft.Capsule, false) });
            m.Phases.Add(new(launch, "Start der SLS", "06:47 UTC: Die stärkste Rakete seit der Saturn V hebt nachts in Florida ab – 8,8 Millionen Pfund Schub.", "Artemis I", 10 * S, 1500));
            m.Phases.Add(new(tli, "Einschuss in die Mondbahn", "Die Oberstufe ICPS schickt Orion zum Mond. An Bord: drei Puppen mit Strahlungsmessgeräten.", "Artemis I", 2 * Hr, 480000));
            m.Phases.Add(new(fb1, "Dicht am Mond vorbei", "130 km über der Rückseite holt Orion Schwung für die weite Mondbahn.", "Artemis I", 10 * Min, 8000));
            m.Phases.Add(new(dri, "Weite rückläufige Mondbahn (DRO)", "Rund 70 000 km über dem Mond, entgegen seiner Bahnrichtung – eine sehr stabile Bahn, die kaum Treibstoff kostet. Am 28.11. erreicht Orion 432 210 km Abstand zur Erde: Rekord für ein Raumschiff für Menschen.", "Artemis I", 4 * Hr, 400000));
            m.Phases.Add(new(fb2, "Rückflug-Vorbeiflug", "127 km über dem Mond – dann geht es zurück zur Erde.", "Artemis I", 10 * Min, 8000));
            m.Phases.Add(new(entry, "Wiedereintritt mit 40 000 km/h", "Erstmals ein „Hüpf-Eintritt“: Orion taucht in die Atmosphäre ein, steigt wieder auf und taucht erneut ein. Der Hitzeschild erreicht 2 800 °C.", "Artemis I", 10 * S, 3000));
            m.Phases.Add(new(splash, "Wasserung vor Baja California", "Nach 25,5 Tagen und 2,25 Millionen km landet Orion im Pazifik.", "Artemis I", 1 * Min, 3000));
            Attach(m);
        }

        // ============================================================== Voyager 1
        {
            var v = SolarCatalog.Find("Voyager 1"); var o = v.Orbit;
            var m = New("Voyager 1", "Voyager 1", "Gestartet 16 Tage nach Voyager 2, aber auf einer schnelleren Bahn: Sie erreichte Jupiter und Saturn zuerst. Nach Saturns Mond Titan " +
                        "verließ sie die Planetenebene nach Norden – heute ist sie das fernste Objekt, das Menschen gebaut haben.", "Sonne");
            double launch = T("1977-09-05 12:56:00"), dep = launch + 0.3, jup = T("1979-03-05 12:05:00"), sat = T("1980-11-12 23:46:00"), late = 2460676.5;
            var pad = Site("Erde", 28.53, -80.57, 0.05);
            var depPt = new Func<double, DVec>(t => Pos("Erde", t) + (Pos("Erde", t) - Pos("Sonne", t)).Norm.Cross(DVec.UnitZ) * -12000);
            var j = Flyby("Jupiter", 348_890); var s = Flyby("Saturn", 184_300, -1); var rad = Radial(o);
            var a1 = Transfer("Sonne", depPt, dep, j, jup); var a2 = Transfer("Sonne", j, jup, s, sat); var a3 = Transfer("Sonne", s, sat, rad, late);
            m.Seg.Add((launch - 1, launch, pad));
            m.Seg.Add((launch, dep, Blend(pad, a1, launch, dep)));
            m.Seg.Add((dep, jup, a1)); m.Seg.Add((jup, sat, a2)); m.Seg.Add((sat, late, a3)); m.Seg.Add((late, late + 365 * 200, rad));
            m.Models.AddRange(new[] { (0.0, Craft.Rocket, false), (launch, Craft.Rocket, true), (launch + 0.012, Craft.Voyager, false) });
            m.Phases.Add(new(launch, "Abheben", "Eine Titan-IIIE/Centaur bringt die 722 kg schwere Sonde auf den Weg. Die Planeten stehen günstig wie nur alle 175 Jahre.", "Voyager 1", 1 * Hr, 60000));
            m.Phases.Add(new(launch + 13, "Das erste Bild von Erde und Mond zusammen", "Aus 11,7 Mio. km nimmt Voyager 1 das erste Foto auf, das Erde und Mond gemeinsam als Sicheln zeigt.", "Voyager 1", 1, 2e7));
            m.Phases.Add(new(jup - 20, "Jupiter", "Am 5. März 1979 fliegt Voyager 1 in 349 000 km Abstand vorbei. Entdeckt: aktive Vulkane auf Io – der erste Nachweis von Vulkanismus außerhalb der Erde – und ein dünner Ring um Jupiter.", "Jupiter", 2 * Hr, 4e6));
            m.Phases.Add(new(sat - 15, "Saturn und Titan", "Voyager 1 fliegt dicht an Titan vorbei und sieht nur orangefarbenen Dunst. Die Bahn zum Titan schleudert sie aus der Ebene der Planeten – Pluto ist so nicht mehr erreichbar.", "Saturn", 2 * Hr, 3e6));
            m.Phases.Add(new(T("1990-02-14 04:48:00"), "Pale Blue Dot", "Aus 6 Mrd. km dreht sich die Kamera ein letztes Mal um: Die Erde ist ein blasser blauer Punkt, kleiner als ein Pixel. Carl Sagan: „Das ist hier. Das ist unser Zuhause. Das sind wir.“", "Voyager 1", 30, 5e8));
            m.Phases.Add(new(T("2012-08-25 00:00:00"), "Im interstellaren Raum", "In 121 AE überquert Voyager 1 die Heliopause: Der Sonnenwind endet, die Sonde misst das dichtere Plasma zwischen den Sternen.", "Voyager 1", 30, 5e8));
            Attach(m);
        }

        // ============================================================== Voyager 2
        {
            var v = SolarCatalog.Find("Voyager 2"); var o = v.Orbit;
            var m = New("Voyager 2", "Voyager 2", "Die „Grand Tour“: als einzige Sonde an allen vier Riesenplaneten vorbei. Jeder Vorbeiflug lenkte sie mit der Schwerkraft des Planeten " +
                        "zum nächsten um (Swing-by) – so dauerte der Weg zu Neptun 12 statt 30 Jahre.", "Sonne");
            double launch = T("1977-08-20 14:29:00"), dep = launch + 0.3, jup = T("1979-07-09 22:29:00"), sat = T("1981-08-26 03:24:00"), ura = T("1986-01-24 17:59:00"),
                   nep = T("1989-08-25 03:56:00"), late = 2460676.5;
            var pad = Site("Erde", 28.53, -80.57, 0.05);
            var depPt = new Func<double, DVec>(t => Pos("Erde", t) + (Pos("Erde", t) - Pos("Sonne", t)).Norm.Cross(DVec.UnitZ) * -12000);
            var j = Flyby("Jupiter", 721_670); var s = Flyby("Saturn", 161_000); var u = Flyby("Uranus", 107_000); var n = Flyby("Neptun", 29_240, -1); var rad = Radial(o);
            var a1 = Transfer("Sonne", depPt, dep, j, jup); var a2 = Transfer("Sonne", j, jup, s, sat); var a3 = Transfer("Sonne", s, sat, u, ura);
            var a4 = Transfer("Sonne", u, ura, n, nep); var a5 = Transfer("Sonne", n, nep, rad, late);
            m.Seg.Add((launch - 1, launch, pad));
            m.Seg.Add((launch, dep, Blend(pad, a1, launch, dep)));
            m.Seg.Add((dep, jup, a1)); m.Seg.Add((jup, sat, a2)); m.Seg.Add((sat, ura, a3)); m.Seg.Add((ura, nep, a4)); m.Seg.Add((nep, late, a5)); m.Seg.Add((late, late + 365 * 200, rad));
            m.Models.AddRange(new[] { (0.0, Craft.Rocket, false), (launch, Craft.Rocket, true), (launch + 0.012, Craft.Voyager, false) });
            m.Phases.Add(new(launch, "Abheben", "Voyager 2 startet zuerst – auf der langsameren Bahn, die den Weg zu Uranus und Neptun offenhält.", "Voyager 2", 1 * Hr, 60000));
            m.Phases.Add(new(jup - 20, "Jupiter", "Juli 1979: Bilder von Europas Rissen und Ganymeds Furchen. Jupiters Schwerkraft beschleunigt Voyager 2 Richtung Saturn.", "Jupiter", 2 * Hr, 5e6));
            m.Phases.Add(new(sat - 15, "Saturn", "August 1981: Speichen in den Ringen, Stürme und die Monde Enceladus und Tethys.", "Saturn", 2 * Hr, 3e6));
            m.Phases.Add(new(ura - 10, "Uranus", "Januar 1986: der einzige Besuch bei Uranus. Zehn neue Monde, zwei neue Ringe und Mirandas verrückte Landschaft.", "Uranus", 2 * Hr, 1.5e6));
            m.Phases.Add(new(nep - 10, "Neptun und Triton", "August 1989: 4 950 km über Neptuns Nordpol – der dichteste Vorbeiflug der Mission. Der Große Dunkle Fleck und die Stickstoff-Geysire auf Triton.", "Neptun", 1 * Hr, 1e6));
            m.Phases.Add(new(T("2018-11-05 00:00:00"), "Im interstellaren Raum", "In 119 AE überquert auch Voyager 2 die Heliopause.", "Voyager 2", 30, 5e8));
            Attach(m);
        }

        // ============================================================== New Horizons
        {
            var v = SolarCatalog.Find("New Horizons"); var o = v.Orbit;
            var m = New("New Horizons", "New Horizons", "Die schnellste Sonde beim Start (16,3 km/s): in 9 Stunden am Mond vorbei, nach 13 Monaten bei Jupiter, nach 9,5 Jahren bei Pluto.", "Sonne");
            double launch = T("2006-01-19 19:00:00"), dep = launch + 0.2, jup = T("2007-02-28 05:43:40"), plu = T("2015-07-14 11:49:57"), arr = T("2019-01-01 05:33:00"), late = 2460676.5;
            var pad = Site("Erde", 28.5, -80.57, 0.05);
            var depPt = new Func<double, DVec>(t => Pos("Erde", t) + (Pos("Erde", t) - Pos("Sonne", t)).Norm * 9000);
            var j = Flyby("Jupiter", 2_300_000); var p = Flyby("Pluto", 13_691); var a = Flyby("Arrokoth", 3_538); var rad = Radial(o);
            var a1 = Transfer("Sonne", depPt, dep, j, jup); var a2 = Transfer("Sonne", j, jup, p, plu); var a3 = Transfer("Sonne", p, plu, a, arr); var a4 = Transfer("Sonne", a, arr, rad, late);
            m.Seg.Add((launch - 1, launch, pad));
            m.Seg.Add((launch, dep, Blend(pad, a1, launch, dep)));
            m.Seg.Add((dep, jup, a1)); m.Seg.Add((jup, plu, a2)); m.Seg.Add((plu, arr, a3)); m.Seg.Add((arr, late, a4)); m.Seg.Add((late, late + 365 * 200, rad));
            m.Models.AddRange(new[] { (0.0, Craft.Rocket, false), (launch, Craft.Rocket, true), (launch + 0.012, Craft.NewHorizons, false) });
            m.Phases.Add(new(launch, "Abheben", "Eine Atlas V mit fünf Zusatzraketen und einer dritten Stufe gibt New Horizons die höchste Startgeschwindigkeit aller Zeiten.", "New Horizons", 1 * Hr, 60000));
            m.Phases.Add(new(jup - 10, "Jupiter-Schwung", "Der Vorbeiflug an Jupiter spart 3 Jahre Flugzeit – und liefert Filme vom Vulkanausbruch Tvashtar auf Io.", "Jupiter", 2 * Hr, 8e6));
            m.Phases.Add(new(plu - 2, "Pluto", "14. Juli 2015, 12 500 km über der Oberfläche: das Herz aus Stickstoffeis, Eisberge, blaue Dunstschichten. Die Daten brauchen 16 Monate bis zur Erde.", "Pluto", 10 * Min, 60000));
            m.Phases.Add(new(arr - 1, "Arrokoth", "Neujahr 2019: der fernste je besuchte Körper, ein unberührter „Schneemann“ aus der Entstehungszeit des Sonnensystems.", "Arrokoth", 5 * Min, 400));
            Attach(m);
        }

        // ============================================================== Cassini-Huygens
        {
            var m = New("Cassini-Huygens", "Cassini", "Sieben Jahre Anflug mit vier Schwung-Manövern (Venus, Venus, Erde, Jupiter), dann 13 Jahre im Saturnsystem. Die Landesonde Huygens " +
                        "landete auf Titan. Am Ende stürzte Cassini absichtlich in Saturn, um die Monde Enceladus und Titan nicht zu verschmutzen.", "Sonne");
            double launch = T("1997-10-15 08:43:00"), dep = launch + 0.2, v1 = T("1998-04-26 13:44:43"), v2 = T("1999-06-24 20:29:55"), ef = T("1999-08-18 03:28:00"),
                   jup = T("2000-12-30 10:05:00"), soi = T("2004-07-01 02:48:00"), huy = T("2005-01-14 10:13:00"), end = T("2017-09-15 10:31:00");
            var pad = Site("Erde", 28.47, -80.56, 0.05);
            var depPt = new Func<double, DVec>(t => Pos("Erde", t) + (Pos("Erde", t) - Pos("Sonne", t)).Norm * -9000);
            var fv1 = Flyby("Venus", 6_336); var fv2 = Flyby("Venus", 6_675, -1); var fe = Flyby("Erde", 7_542); var fj = Flyby("Jupiter", 9_723_000);
            // Saturnsystem: Ellipse (≈ 47 Tage) leicht gegen den Äquator geneigt, Perizentrum beim Einschwenken
            int sat = I("Saturn");
            OrbitMath.Conic loop = null;
            Func<double, DVec> sOrb = t =>
            {
                if (loop == null)
                {
                    var (ex, ey, ez) = Ephem.Frame(sat, soi);
                    var sunDir = (Pos("Sonne", soi) - Pos("Saturn", soi)).Norm;
                    var r0 = (sunDir - ey * sunDir.Dot(ey)).Norm * 80_000;
                    var nrm = OrbitMath.Rot(ey, r0.Norm, -10 * Astro.Deg);
                    double rp = 80_000, a = 2.6e6, mu = Mu("Saturn"), vp = Math.Sqrt(mu * (2 / rp - 1 / a));
                    loop = new OrbitMath.Conic(r0, nrm.Cross(r0.Norm) * vp, mu, soi);
                }
                return Pos("Saturn", t) + loop.At(t);
            };
            var a1 = Transfer("Sonne", depPt, dep, fv1, v1); var a2 = Transfer("Sonne", fv1, v1, fv2, v2); var a3 = Transfer("Sonne", fv2, v2, fe, ef);
            var a4 = Transfer("Sonne", fe, ef, fj, jup); var a5 = Transfer("Sonne", fj, jup, sOrb, soi);
            var plunge = Follow("Saturn", DVec.Zero);
            m.Seg.Add((launch - 1, launch, pad));
            m.Seg.Add((launch, dep, Blend(pad, a1, launch, dep)));
            m.Seg.Add((dep, v1, a1)); m.Seg.Add((v1, v2, a2)); m.Seg.Add((v2, ef, a3)); m.Seg.Add((ef, jup, a4)); m.Seg.Add((jup, soi, a5));
            m.Seg.Add((soi, end - 0.5, sOrb)); m.Seg.Add((end - 0.5, end, Blend(sOrb, plunge, end - 0.5, end))); m.Seg.Add((end, end + 1, plunge));
            m.Models.AddRange(new[] { (0.0, Craft.Rocket, false), (launch, Craft.Rocket, true), (launch + 0.012, Craft.Cassini, false) });
            m.Phases.Add(new(launch, "Abheben", "Mit 5,6 Tonnen eine der schwersten Planetensonden. Für den direkten Weg zu Saturn reichte keine Rakete – also Schwung holen.", "Cassini", 1 * Hr, 60000));
            m.Phases.Add(new(v1 - 3, "Zweimal Venus, einmal Erde", "Jeder Vorbeiflug „stiehlt“ dem Planeten ein wenig Bahnenergie. Beim Erdvorbeiflug 1999 rast Cassini mit 19 km/s 1 171 km über den Südpazifik.", "Cassini", 1, 2e7));
            m.Phases.Add(new(jup - 10, "Jupiter", "Gemeinsame Beobachtungen mit der Sonde Galileo, die gerade Jupiter umkreist.", "Jupiter", 2 * Hr, 2e7));
            m.Phases.Add(new(soi - 1, "Ankunft bei Saturn", "Durch eine Lücke in den Ringen hindurch zündet das Triebwerk 96 Minuten: Cassini wird von Saturn eingefangen.", "Saturn", 30 * Min, 2e6));
            m.Phases.Add(new(huy, "Huygens landet auf Titan", "Die europäische Kapsel schwebt 2,5 Stunden am Fallschirm durch den Dunst und landet auf gefrorenem Boden mit Kieseln aus Wassereis – die fernste Landung aller Zeiten.", "Titan", 10 * Min, 15000));
            m.Phases.Add(new(end - 5, "Grand Finale", "Nach 22 Tauchgängen zwischen Saturn und seinen Ringen stürzt Cassini am 15.09.2017 in die Atmosphäre und funkt bis zuletzt Messwerte.", "Saturn", 1 * Hr, 400000));
            Attach(m);
        }

        // ============================================================== Rosetta
        {
            var m = New("Rosetta", "Rosetta", "Zehn Jahre Anflug mit drei Erd- und einem Marsvorbeiflug, dann über zwei Jahre Begleitung des Kometen 67P/Tschurjumow-Gerassimenko. " +
                        "Der Lander Philae setzte als erstes Gerät auf einem Kometen auf.", "Sonne");
            double launch = T("2004-03-02 07:17:44"), dep = launch + 0.2, e1 = T("2005-03-04 22:09:00"), ma = T("2007-02-25 01:58:00"), e2 = T("2007-11-13 20:57:00"),
                   e3 = T("2009-11-13 07:45:00"), arr = T("2014-08-06 09:00:00"), phi = T("2014-11-12 15:34:00"), end = T("2016-09-30 10:39:00");
            var pad = Site("Erde", 5.236, -52.769, 0.05);
            var depPt = new Func<double, DVec>(t => Pos("Erde", t) + (Pos("Erde", t) - Pos("Sonne", t)).Norm * 9000);
            var f1 = Flyby("Erde", 8_325); var fm = Flyby("Mars", 3_640); var f2 = Flyby("Erde", 11_666, -1); var f3 = Flyby("Erde", 8_852);
            var comet = Follow("Tschurjumow-Gerassimenko", new DVec(30, 20, 10));
            var a1 = Transfer("Sonne", depPt, dep, f1, e1); var a2 = Transfer("Sonne", f1, e1, fm, ma); var a3 = Transfer("Sonne", fm, ma, f2, e2);
            // Erde → Erde in zwei Jahren ist ein voller Umlauf: Zwischenpunkt beim Asteroiden Šteins (05.09.2008, 2,14 AE)
            double st = T("2008-09-05 18:38:00");
            var steins = new Func<double, DVec>(t => OrbitMath.Rot(Pos("Erde", e2).Norm, DVec.UnitZ, 170 * Astro.Deg) * (2.14 * Astro.AU));
            var a4a = Transfer("Sonne", f2, e2, steins, st); var a4b = Transfer("Sonne", steins, st, f3, e3); var a5 = Transfer("Sonne", f3, e3, comet, arr);
            var crash = Follow("Tschurjumow-Gerassimenko", DVec.Zero);
            m.Seg.Add((launch - 1, launch, pad));
            m.Seg.Add((launch, dep, Blend(pad, a1, launch, dep)));
            m.Seg.Add((dep, e1, a1)); m.Seg.Add((e1, ma, a2)); m.Seg.Add((ma, e2, a3)); m.Seg.Add((e2, st, a4a)); m.Seg.Add((st, e3, a4b)); m.Seg.Add((e3, arr, a5));
            m.Seg.Add((arr, end - 0.6, comet)); m.Seg.Add((end - 0.6, end, Blend(comet, crash, end - 0.6, end))); m.Seg.Add((end, end + 1, crash));
            m.Models.AddRange(new[] { (0.0, Craft.Rocket, false), (launch, Craft.Rocket, true), (launch + 0.012, Craft.Rosetta, false) });
            m.Phases.Add(new(launch, "Start in Kourou", "Eine Ariane 5 startet in Französisch-Guayana. Rosetta ist benannt nach dem Stein von Rosette – sie soll helfen, die Entstehung des Sonnensystems zu entschlüsseln.", "Rosetta", 1 * Hr, 60000));
            m.Phases.Add(new(ma - 2, "Vorbeiflug am Mars", "Nur 250 km über der Oberfläche, 24 Minuten im Marsschatten ohne Sonnenstrom – ein riskantes Manöver.", "Mars", 20 * Min, 40000));
            m.Phases.Add(new(arr - 2, "Ankunft am Kometen", "Nach 6,4 Milliarden km erreicht Rosetta den 4 km großen Kometen – geformt wie eine Quietscheente.", "Tschurjumow-Gerassimenko", 30 * Min, 150));
            m.Phases.Add(new(phi, "Philae landet", "Die Harpunen zünden nicht, Philae hüpft zweimal über die Oberfläche und bleibt im Schatten einer Klippe liegen – misst aber 57 Stunden lang.", "Tschurjumow-Gerassimenko", 5 * Min, 60));
            m.Phases.Add(new(T("2015-08-13 02:03:00"), "Perihel", "Der Komet ist der Sonne am nächsten (1,24 AE) und am aktivsten: Gas- und Staubfontänen schießen aus der Oberfläche.", "Tschurjumow-Gerassimenko", 2 * Hr, 300));
            m.Phases.Add(new(end - 0.5, "Kontrollierte Landung", "Am Ende sinkt Rosetta langsam auf den Kometen und funkt Bilder bis zum Aufsetzen.", "Tschurjumow-Gerassimenko", 5 * Min, 40));
            Attach(m);
        }

        // ============================================================== Perseverance
        {
            var m = New("Perseverance (Mars 2020)", "Perseverance", "Der Rover sucht im Jezero-Krater, einem ehemaligen Flussdelta, nach Spuren früheren Lebens und sammelt Gesteinsproben " +
                        "für eine spätere Rückholung. Mit an Bord: der Hubschrauber Ingenuity – der erste Motorflug auf einem anderen Planeten.", "Sonne");
            double launch = T("2020-07-30 11:50:00"), dep = launch + 0.15, entry = T("2021-02-18 20:48:00"), land = T("2021-02-18 20:55:00");
            var pad = Site("Erde", 28.5618, -80.577, 0.05);
            var depPt = new Func<double, DVec>(t => Pos("Erde", t) + (Pos("Erde", t) - Pos("Sonne", t)).Norm.Cross(DVec.UnitZ) * 9000);
            var jez = Site("Mars", 18.4447, 77.4508, 0.002);
            var ent = Site("Mars", 18.0, 70.0, 125);
            var a1 = Transfer("Sonne", depPt, dep, ent, entry);
            m.Seg.Add((launch - 1, launch, pad));
            m.Seg.Add((launch, dep, Blend(pad, a1, launch, dep)));
            m.Seg.Add((dep, entry, a1)); m.Seg.Add((entry, land, Blend(a1, jez, entry, land))); m.Seg.Add((land, land + 365 * 200, jez));
            m.Models.AddRange(new[] { (0.0, Craft.Rocket, false), (launch, Craft.Rocket, true), (launch + 0.012, Craft.Aeroshell, false), (land, Craft.Rover, false) });
            m.Phases.Add(new(launch, "Abheben", "Eine Atlas V schickt den 1 Tonne schweren Rover auf eine 7 Monate lange Hohmann-ähnliche Bahn zum Mars.", "Perseverance", 1 * Hr, 60000));
            m.Phases.Add(new(launch + 3, "Flug zum Mars", "Auf einer Halb-Ellipse um die Sonne: Abflug, wenn die Erde der Bahn voraus ist, Ankunft, wenn der Mars genau dort steht.", "Perseverance", 2, 4e7));
            m.Phases.Add(new(entry - 0.2, "Sieben Minuten Terror", "Mit 20 000 km/h in die Marsatmosphäre, Hitzeschild, Überschall-Fallschirm, Radar und schließlich der Himmelskran, der den Rover an Seilen absetzt – alles automatisch, denn Funk braucht 11 Minuten zur Erde.", "Mars", 20 * S, 3000));
            m.Phases.Add(new(land, "Landung im Jezero-Krater", "18.02.2021, 20:55 UTC. Am 19.04.2021 fliegt Ingenuity 39 Sekunden lang – der Wright-Brothers-Moment auf dem Mars.", "Mars", 1 * Min, 3000));
            Attach(m);
        }

        // ============================================================== James Webb
        {
            var jw = SolarCatalog.Find("James Webb");
            var l2 = new Orbit { Kind = Orbit.K.L2 };
            int earth = I("Erde");
            var m = New("James-Webb-Weltraumteleskop", "James Webb", "Start am ersten Weihnachtstag 2021, dann ein Monat Flug zum Lagrange-Punkt L2 – und unterwegs das schwierigste Entfaltungsmanöver der Raumfahrt.", "Erde", "Erde → Lagrange-Punkt L2");
            double launch = T("2021-12-25 12:20:00"), dep = launch + 0.02, arr = T("2022-01-24 19:00:00");
            var pad = Site("Erde", 5.236, -52.769, 0.05);
            Func<double, DVec> l2f = t => Pos("Erde", t) + Ephem.Rel(new Body { Index = jw.Index, Parent = earth, Orbit = l2 }, t);
            var depPt = Site("Erde", 0, -20, 800);
            var a1 = Transfer("Erde", depPt, dep, l2f, arr, earthPole);
            m.Seg.Add((launch - 1, launch, pad));
            m.Seg.Add((launch, dep, Blend(pad, depPt, launch, dep)));
            m.Seg.Add((dep, arr, a1)); m.Seg.Add((arr, arr + 365 * 200, l2f));
            m.Models.AddRange(new[] { (0.0, Craft.Rocket, false), (launch, Craft.Rocket, true), (launch + 0.012, Craft.Webb, false) });
            m.Phases.Add(new(launch, "Start mit Ariane 5", "So präzise, dass Webb Treibstoff für weit über 10 statt 5 Jahre übrig hat.", "James Webb", 1 * Min, 9000));
            m.Phases.Add(new(launch + 1, "Entfalten", "Sonnenschild (Tennisplatz-groß, 5 Lagen dünner als ein Haar) und der 6,5-m-Spiegel aus 18 vergoldeten Segmenten falten sich auf – 344 Einzelschritte, die alle klappen mussten.", "James Webb", 2 * Hr, 600000));
            m.Phases.Add(new(arr, "Ankunft an L2", "1,5 Mio. km hinter der Erde kreist Webb auf einer Halo-Bahn um L2. Sonne, Erde und Mond liegen immer auf derselben Seite – der Spiegel kühlt auf −233 °C ab.", "Erde", 4 * Hr, 4e6));
            Attach(m);
        }
    }
}
