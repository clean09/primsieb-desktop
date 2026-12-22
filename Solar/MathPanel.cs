using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PrimSieb.Solar;

/// <summary>
/// „Mathematik“: Bahnelemente des gewählten Körpers aus Ort und Geschwindigkeit (relativ zum Mutterkörper), dazu die
/// Gesetze, mit denen man sie ausrechnet – jeweils mit den aktuellen Zahlen eingesetzt.
/// </summary>
public sealed class MathPanel : StackPanel
{
    static readonly List<Body> B = SolarCatalog.Bodies;
    readonly OrbitDiagram _diag = new() { Height = 210, Margin = new Thickness(0, 4, 0, 8) };
    readonly StackPanel _cards = new();
    int _body = -1;
    readonly List<Action<El>> _updaters = new();

    /// <summary>Bahnelemente eines Körpers zum Zeitpunkt jd (aus dem Zustandsvektor, Kepler-Zweikörperproblem).</summary>
    public sealed class El
    {
        public Body Body, Parent; public double Mu, R, V, A, E, H, Nu, Q, Qa, T, Vp, Va, Jd;
        public bool Open => E >= 1;
    }

    public static El Compute(Body b, double jd)
    {
        if (b.Index == 0 || b.Kind == BodyKind.Stream) return null;
        int pi = Math.Max(b.Parent, 0);
        var par = B[pi];
        var r = Ephem.Abs(b, jd) - Ephem.Abs(par, jd);
        var v = (Ephem.Vel(b, jd, 0.002) - Ephem.Vel(par, jd, 0.002)) / 86400;
        double mu = (pi == 0 ? Astro.GMSun : par.GM) + b.GM;
        var h = r.Cross(v);
        var ev = v.Cross(h) / mu - r / r.Len;
        double e = ev.Len, energy = v.Len2 / 2 - mu / r.Len, a = -mu / (2 * energy);
        var p = e > 1e-9 ? ev / e : r.Norm; var q = h.Norm.Cross(p);
        var el = new El { Body = b, Parent = par, Mu = mu, R = r.Len, V = v.Len, A = a, E = e, H = h.Len, Nu = Math.Atan2(r.Dot(q), r.Dot(p)), Jd = jd };
        el.Q = Math.Abs(a) * Math.Abs(1 - e);
        el.Qa = e < 1 ? a * (1 + e) : double.PositiveInfinity;
        el.T = e < 1 ? 2 * Math.PI * Math.Sqrt(a * a * a / mu) : double.PositiveInfinity;
        el.Vp = Math.Sqrt(mu * (2 / el.Q - 1 / a));
        el.Va = e < 1 ? Math.Sqrt(mu * (2 / el.Qa - 1 / a)) : double.NaN;
        return el;
    }

    public MathPanel()
    {
        Children.Add(_diag);
        Children.Add(_cards);
    }

    // ---------------------------------------------------------------- Bausteine
    static TextBlock T(string s, double size, string brushKey = null, bool math = false, bool bold = false)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromArgb(235, 236, 240, 248)) };
        if (math) { t.FontFamily = new FontFamily("Cambria Math, Cambria, Segoe UI"); t.FontSize = size + 1.5; }
        if (bold) t.FontWeight = FontWeights.SemiBold;
        if (brushKey == "sub") t.Foreground = new SolidColorBrush(Color.FromArgb(170, 200, 208, 222));
        if (brushKey == "acc") t.Res(TextBlock.ForegroundProperty, "Accent");
        return t;
    }

    void Card(string title, string formula, Func<El, string> values, string text)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        sp.Children.Add(T(title, 12.5, null, bold: true));
        if (formula != null)
        {
            var fb = new Border { Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 5, 0, 5) };
            fb.Child = T(formula, 13.5, math: true);
            sp.Children.Add(fb);
        }
        var val = T("", 12, "acc", math: true);
        sp.Children.Add(val);
        if (text != null) sp.Children.Add(new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = new SolidColorBrush(Color.FromArgb(160, 200, 208, 222)), LineHeight = 16.5 });
        _cards.Children.Add(sp);
        _updaters.Add(el => val.Text = values(el));
    }

    static string Km(double km) => Astro.Km(km);
    static string F(double x, string f = "0.###") => x.ToString(f, Loc.Culture);
    static string Kms(double v) => F(v, "0.00") + " km/s";
    static string Days(double s) => Astro.Duration(s / 86400);
    static string Sci(double x) { if (x == 0) return "0"; int ex = (int)Math.Floor(Math.Log10(Math.Abs(x))); double m = x / Math.Pow(10, ex); return $"{F(m, "0.###")}·10{Sup(ex)}"; }
    static string Sup(int n) => string.Concat(n.ToString().Select(c => c switch { '-' => '⁻', '0' => '⁰', '1' => '¹', '2' => '²', '3' => '³', '4' => '⁴', '5' => '⁵', '6' => '⁶', '7' => '⁷', '8' => '⁸', _ => '⁹' }));

    /// <summary>Inhalt für einen Körper aufbauen (bei Wechsel) und Zahlen aktualisieren (laufend).</summary>
    public void Update(int bodyIndex, double jd)
    {
        var b = B[bodyIndex];
        var el = Compute(b, jd);
        if (bodyIndex != _body)
        {
            _body = bodyIndex;
            _cards.Children.Clear(); _updaters.Clear();
            Build(b, el);
        }
        _diag.El = el;
        _diag.Visibility = el == null ? Visibility.Collapsed : Visibility.Visible;
        if (el != null) foreach (var u in _updaters) u(el);
        else foreach (var u in _updaters) u(null);
    }

    static string L(string de, string en) => Loc.En ? en : de;
    static string N(Body b) => Loc.T(b.Name);

    void Build(Body b, El el)
    {
        string par = el != null ? N(el.Parent) : "";
        if (b.Index == 0)
        {
            Card(L("Leuchtkraft und Strahlung", "Luminosity and radiation"), "L = 4π R² σ T⁴", _ => "L = 4π·(695 700 km)²·σ·(5 772 K)⁴ ≈ 3,83·10²⁶ W",
                 L("Stefan-Boltzmann: Jeder Quadratmeter der Oberfläche strahlt σT⁴ ab (σ = 5,67·10⁻⁸ W/m²K⁴).", "Stefan–Boltzmann: every square metre of the surface radiates σT⁴ (σ = 5.67·10⁻⁸ W/m²K⁴)."));
            Card(L("Solarkonstante", "Solar constant"), "S = L / (4π d²)", _ => L("S(1 AE) ≈ 1 361 W/m²", "S(1 AU) ≈ 1,361 W/m²"),
                 L("Die Leistung verteilt sich auf eine Kugel mit Radius d – doppelter Abstand, ein Viertel des Lichts. Darum ist es bei Neptun 900-mal dunkler als bei uns.",
                   "The power spreads over a sphere of radius d – twice the distance, a quarter of the light. That is why it is 900 times darker at Neptune than here."));
            Card(L("Fluchtgeschwindigkeit", "Escape velocity"), "v = √(2GM / R)", _ => "v = √(2 · 1,327·10¹¹ km³/s² / 695 700 km) ≈ 617,7 km/s", null);
            return;
        }
        if (el == null) return;
        Card(L("1. Keplersches Gesetz – Kegelschnitt", "Kepler's 1st law – conic section"), "r(ν) = a (1 − e²) / (1 + e · cos ν)",
            e => e == null ? "" : e.Open
                ? L($"e = {F(e.E, "0.#####")} ≥ 1 → offene Bahn (Hyperbel): {N(e.Body)} kommt nur einmal vorbei.\nkleinster Abstand q = {Km(e.Q)}",
                    $"e = {F(e.E, "0.#####")} ≥ 1 → open orbit (hyperbola): {N(e.Body)} passes only once.\nclosest distance q = {Km(e.Q)}")
                : L($"a = {Km(e.A)}   e = {F(e.E, "0.#####")}\nPerizentrum q = a(1−e) = {Km(e.Q)}\nApozentrum Q = a(1+e) = {Km(e.Qa)}\njetzt: ν = {F(e.Nu / Astro.Deg, "0.0")}°, r = {Km(e.R)}",
                    $"a = {Km(e.A)}   e = {F(e.E, "0.#####")}\nperiapsis q = a(1−e) = {Km(e.Q)}\napoapsis Q = a(1+e) = {Km(e.Qa)}\nnow: ν = {F(e.Nu / Astro.Deg, "0.0")}°, r = {Km(e.R)}"),
            L($"Jede Bahn um {par} ist ein Kegelschnitt mit {par} in einem Brennpunkt: Kreis (e = 0), Ellipse (e < 1), Parabel (e = 1) oder Hyperbel (e > 1). Die wahre Anomalie ν ist der Winkel seit dem nächsten Punkt.",
              $"Every orbit around {par} is a conic section with {par} at one focus: circle (e = 0), ellipse (e < 1), parabola (e = 1) or hyperbola (e > 1). The true anomaly ν is the angle since the closest point."));
        Card(L("2. Keplersches Gesetz – Flächensatz", "Kepler's 2nd law – equal areas"), L("dA/dt = h / 2 = ½ · |r × v| = konstant", "dA/dt = h / 2 = ½ · |r × v| = constant"),
            e => e == null ? "" : L($"h = |r × v| = {Sci(e.H)} km²/s\n→ in jeder Sekunde überstreicht der Fahrstrahl {Sci(e.H / 2)} km²",
                                    $"h = |r × v| = {Sci(e.H)} km²/s\n→ every second the radius vector sweeps {Sci(e.H / 2)} km²"),
            L("Der Drehimpuls bleibt erhalten. Darum ist ein Körper nah am Zentralkörper schnell und weit weg langsam – die farbigen Flächen oben sind alle gleich groß und werden in gleichen Zeiten überstrichen.",
              "Angular momentum is conserved. That is why a body is fast close to the central body and slow far away – the coloured areas above are all equal and are swept in equal times."));
        Card(L("3. Keplersches Gesetz – Umlaufzeit", "Kepler's 3rd law – orbital period"), "T = 2π · √(a³ / G(M + m))",
            e => e == null ? "" : e.Open ? L("offene Bahn – keine Umlaufzeit", "open orbit – no period")
                : $"T = 2π · √(({Km(e.A)})³ / {Sci(e.Mu)} km³/s²)\n  = {Days(e.T)}" + (e.Parent.Index == 0
                    ? L($"\nT²/a³ = {F(Math.Pow(e.T / 86400 / 365.25, 2) / Math.Pow(e.A / Astro.AU, 3), "0.0000")} Jahr²/AE³ (für alle Planeten ≈ 1)",
                        $"\nT²/a³ = {F(Math.Pow(e.T / 86400 / 365.25, 2) / Math.Pow(e.A / Astro.AU, 3), "0.0000")} yr²/AU³ (≈ 1 for every planet)") : ""),
            L("Kepler fand T² ∝ a³ an den Planeten; Newton zeigte, warum: Schwerkraft ∝ 1/r². Mit der Formel wiegt man Himmelskörper – aus der Umlaufzeit eines Mondes folgt die Masse des Planeten.",
              "Kepler found T² ∝ a³ from the planets; Newton showed why: gravity ∝ 1/r². The formula weighs celestial bodies – a moon's period gives the mass of its planet."));
        Card(L("Vis-viva-Gleichung – die Geschwindigkeit", "Vis-viva equation – the speed"), "v² = GM · (2/r − 1/a)",
            e => e == null ? "" : L($"jetzt: r = {Km(e.R)} → v = {Kms(Math.Sqrt(e.Mu * (2 / e.R - 1 / e.A)))} (gemessen {Kms(e.V)})\nim Perizentrum: {Kms(e.Vp)}" + (e.Open ? "" : $"   im Apozentrum: {Kms(e.Va)}"),
                                    $"now: r = {Km(e.R)} → v = {Kms(Math.Sqrt(e.Mu * (2 / e.R - 1 / e.A)))} (measured {Kms(e.V)})\nat periapsis: {Kms(e.Vp)}" + (e.Open ? "" : $"   at apoapsis: {Kms(e.Va)}")),
            L("Energieerhaltung: Bewegungsenergie + Lageenergie = konstant. Je näher am Zentralkörper, desto schneller.",
              "Conservation of energy: kinetic + potential energy = constant. The closer to the central body, the faster."));
        if (b.Rendered && b.Mass > 1e10 && b.R > 0.5)
            Card(L($"Schwerkraft auf {N(b)}", $"Gravity on {N(b)}"), L("g = GM / R²     v_Flucht = √(2GM / R)", "g = GM / R²     v_escape = √(2GM / R)"),
                _ =>
                {
                    double gm = b.GM, R = b.R;
                    return L($"g = {F(gm / (R * R) * 1000, "0.###")} m/s² ({F(gm / (R * R) * 1000 / 9.81, "0.###")} g)\nKreisbahn dicht über dem Boden: {Kms(Math.Sqrt(gm / R))}\nFluchtgeschwindigkeit: {Kms(Math.Sqrt(2 * gm / R))}",
                             $"g = {F(gm / (R * R) * 1000, "0.###")} m/s² ({F(gm / (R * R) * 1000 / 9.81, "0.###")} g)\ncircular orbit just above the ground: {Kms(Math.Sqrt(gm / R))}\nescape velocity: {Kms(Math.Sqrt(2 * gm / R))}");
                },
                L($"Wie schwer man auf {N(b)} wäre und wie schnell eine Rakete sein muss, um ihn zu verlassen. Auf der Erde: 9,81 m/s², 11,2 km/s.",
                  $"How heavy you would be on {N(b)} and how fast a rocket must be to leave it. On Earth: 9.81 m/s², 11.2 km/s."));
        if (el.Parent.Index == 0 && b.Name != "Erde" && !el.Open)
        {
            Card(L("Hohmann-Transfer von der Erde", "Hohmann transfer from Earth"), "a_t = (r₁ + r₂)/2     t = π · √(a_t³ / GM☉)",
                e =>
                {
                    double r1 = Astro.AU, r2 = e.A, mu = Astro.GMSun, at = (r1 + r2) / 2;
                    double t = Math.PI * Math.Sqrt(at * at * at / mu);
                    double dv1 = Math.Sqrt(mu / r1) * (Math.Sqrt(2 * r2 / (r1 + r2)) - 1), dv2 = Math.Sqrt(mu / r2) * (1 - Math.Sqrt(2 * r1 / (r1 + r2)));
                    return L($"a_t = {Km(at)} → Flugzeit {Days(t)}\nΔv₁ = {Kms(Math.Abs(dv1))} beim Abflug, Δv₂ = {Kms(Math.Abs(dv2))} bei Ankunft",
                             $"a_t = {Km(at)} → flight time {Days(t)}\nΔv₁ = {Kms(Math.Abs(dv1))} at departure, Δv₂ = {Kms(Math.Abs(dv2))} at arrival");
                },
                L("Die sparsamste Bahn zwischen zwei Kreisbahnen: eine halbe Ellipse, die beide berührt. So (oder fast so) fliegen Sonden zu Mars oder Venus – darum öffnet sich ein Startfenster nur alle paar Jahre.",
                  "The most economical path between two circular orbits: half an ellipse touching both. Probes fly (almost) like this to Mars or Venus – which is why a launch window opens only every few years."));
            Card(L("Synodische Periode", "Synodic period"), L("1/S = |1/T_Erde − 1/T|", "1/S = |1/T_Earth − 1/T|"),
                e => { double te = 365.256, tp = e.T / 86400; return $"S = 1 / |1/{F(te, "0.0")} − 1/{F(tp, "0.0")}| = {Astro.Duration(1 / Math.Abs(1 / te - 1 / tp))}"; },
                L("So lange dauert es, bis Erde, Sonne und der Körper wieder gleich zueinander stehen – z. B. von einer Mars-Opposition zur nächsten oder von Startfenster zu Startfenster.",
                  "The time until Earth, Sun and the body line up the same way again – e.g. from one Mars opposition to the next, or from launch window to launch window."));
        }
        if (b.Kind is BodyKind.Planet or BodyKind.Moon or BodyKind.Dwarf && b.Mass > 1e15 && !el.Open)
            Card(L("Hill-Sphäre – Reich der Schwerkraft", "Hill sphere – realm of gravity"), "r_H ≈ a(1−e) · ∛(m / 3M)",
                e => $"r_H ≈ {Km(e.A * (1 - e.E) * Math.Cbrt(b.Mass / (3 * (e.Parent.Index == 0 ? 1.989e30 : e.Parent.Mass))))}",
                L($"Innerhalb dieses Abstands kann {N(b)} eigene Monde halten; weiter draußen zieht {par} sie fort.",
                  $"Within this distance {N(b)} can keep moons of its own; farther out, {par} pulls them away."));
        Card(L("Lichtlaufzeit", "Light travel time"), "t = d / c     c = 299 792,458 km/s",
            e => { var d = (Ephem.Abs(b, e?.Jd ?? 0) - Ephem.Abs(SolarCatalog.Find("Erde"), e?.Jd ?? 0)).Len; return L($"Erde → {N(b)}: t = {Km(d)} / c = {Astro.LightTime(d)}", $"Earth → {N(b)}: t = {Km(d)} / c = {Astro.LightTime(d)}"); },
            L("Was wir sehen, ist immer Vergangenheit. Funkbefehle an Sonden brauchen genauso lange – darum landen Marsrover vollautomatisch.",
              "What we see is always the past. Radio commands to probes take just as long – which is why Mars rovers land fully automatically."));
    }
}

/// <summary>Bahn in ihrer Ebene: Ellipse/Hyperbel, Brennpunkt, Peri-/Apozentrum, aktueller Ort und Flächenstücke gleicher Zeit (wandern mit).</summary>
public sealed class OrbitDiagram : FrameworkElement
{
    public MathPanel.El El;
    readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
    public OrbitDiagram() { CompositionTargetHook(); }
    void CompositionTargetHook()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => { if (IsVisible && El != null) InvalidateVisual(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) timer.Start(); else timer.Stop(); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        var el = El;
        double W = ActualWidth, H = ActualHeight;
        if (el == null || W < 20) return;
        var line = new Pen(new SolidColorBrush(Color.FromArgb(150, 220, 228, 240)), 1.2); line.Freeze();
        var faint = new Pen(new SolidColorBrush(Color.FromArgb(60, 220, 228, 240)), 1); faint.Freeze();
        var acc = (Brush)Application.Current.TryFindResource("Accent") ?? Brushes.Orange;
        double e = el.E;
        // Punkte der Bahn in der Bahnebene (Brennpunkt im Ursprung, Perizentrum nach rechts)
        Point P(double nu) { double p = Math.Abs(el.A) * Math.Abs(1 - e * e); double r = p / (1 + e * Math.Cos(nu)); return new Point(r * Math.Cos(nu), r * Math.Sin(nu)); }
        double nuMax = e < 1 ? Math.PI : Math.Acos(-1 / e) * 0.92;
        var pts = new List<Point>();
        for (int k = 0; k <= 240; k++) pts.Add(P(-nuMax + 2 * nuMax * k / 240));
        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        if (e >= 1) { maxX = Math.Max(maxX, el.Q * 3); minX = Math.Min(minX, -el.Q * 6); maxY = Math.Min(maxY, el.Q * 8); minY = Math.Max(minY, -el.Q * 8); }
        double s = Math.Min((W - 30) / (maxX - minX), (H - 30) / (maxY - minY));
        double ox = W / 2 - (minX + maxX) / 2 * s, oy = H / 2 + (minY + maxY) / 2 * s;
        Point M(Point p) => new(ox + p.X * s, oy - p.Y * s);
        // Flächenstücke gleicher Zeit: 8 Stück (Ellipse: je T/8), Startpunkt läuft langsam mit
        if (e < 1)
        {
            double t0 = _sw.Elapsed.TotalSeconds * 0.05;
            for (int k = 0; k < 8; k++)
            {
                double Ma = (k / 8.0 + t0) * 2 * Math.PI, Mb = ((k + 0.5) / 8.0 + t0) * 2 * Math.PI;
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(M(new Point(0, 0)), true, true);
                    for (int j = 0; j <= 16; j++)
                    {
                        double Mm = Ma + (Mb - Ma) * j / 16, E = Astro.SolveKepler(Mm, e);
                        double nu = 2 * Math.Atan2(Math.Sqrt(1 + e) * Math.Sin(E / 2), Math.Sqrt(1 - e) * Math.Cos(E / 2));
                        c.LineTo(M(P(nu)), true, false);
                    }
                }
                g.Freeze();
                var fill = acc.Clone(); fill.Opacity = 0.22; fill.Freeze();
                dc.DrawGeometry(fill, null, g);
            }
        }
        var orbit = new StreamGeometry();
        using (var c = orbit.Open()) { c.BeginFigure(M(pts[0]), false, e < 1); foreach (var p in pts.Skip(1)) c.LineTo(M(p), true, false); }
        orbit.Freeze();
        dc.DrawGeometry(null, line, orbit);
        // Achse, Brennpunkt, Peri-/Apozentrum, Ort
        dc.DrawLine(faint, M(P(0)), e < 1 ? M(P(Math.PI)) : M(new Point(minX, 0)));
        var white = new SolidColorBrush(Color.FromArgb(230, 255, 240, 200));
        dc.DrawEllipse(white, null, M(new Point(0, 0)), 5, 5);
        var tf = new Typeface("Segoe UI");
        void Label(string t, Point p, double dx, double dy)
        {
            var ft = new FormattedText(t, Loc.Culture, FlowDirection.LeftToRight, tf, 10.5, new SolidColorBrush(Color.FromArgb(190, 220, 228, 240)), 1.0);
            dc.DrawText(ft, new Point(p.X + dx - (dx < 0 ? ft.Width : 0), p.Y + dy));
        }
        Label(Loc.T(el.Parent.Name), M(new Point(0, 0)), 7, 4);
        Label(Loc.T("Perizentrum"), M(P(0)), 5, -16);
        if (e < 1) Label(Loc.T("Apozentrum"), M(P(Math.PI)), -5, -16);
        var cur = M(P(el.Nu));
        dc.DrawLine(new Pen(acc, 1), M(new Point(0, 0)), cur);
        dc.DrawEllipse(acc, new Pen(Brushes.White, 1.2), cur, 5, 5);
        Label(Loc.T(el.Body.Name), cur, 8, -8);
    }
}
