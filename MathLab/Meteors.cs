namespace PrimSieb.MathLab;

/// <summary>
/// Meteoriten, die man in das Schwarze Loch schießen kann.
/// Bahn: zeitartige Geodäten der Schwarzschild-Metrik (r_s = 1, M = ½), nach Eigenzeit τ integriert (RK4).
/// In kartesischer Form gilt exakt  x'' = −M·x/r³ − 3M·h²·x/r⁵  mit h = |x × x'| (Drehimpuls, erhalten) –
/// der zweite Term ist die relativistische Korrektur, die u. a. die Periheldrehung und das Einfangen unterhalb
/// von r = 2 r_s bewirkt. Einschläge in die Scheibe erzeugen heiße Flecken, verschluckte Meteoriten einen Flare.
/// Für einen fernen Beobachter verblassen und röten sich Meteoriten nahe am Horizont (Rotverschiebung √(1 − r_s/r)).
/// </summary>
public sealed class MeteorField
{
    sealed class Rock
    {
        public double[] X = new double[3], V = new double[3];
        public double H2, Tau, Heat, Size;
        public readonly List<(double x, double y, double z, double tau)> Trail = new();
        public bool Alive = true;
    }

    readonly List<Rock> _rocks = new();
    readonly List<(float r, float phi, float t0, float amp)> _hot = new();
    readonly object _lock = new();
    readonly Random _rnd = new();
    public int Swallowed, DiskHits, Escaped;
    /// <summary>Letztes Ereignis für die Anzeige (z. B. „verschluckt“).</summary>
    public volatile string LastEvent = "";

    public int Alive { get { lock (_lock) return _rocks.Count; } }

    /// <summary>Meteorit starten: Ort, Richtung (beliebig lang), Geschwindigkeit in Einheiten von c.</summary>
    public void Launch(double[] pos, double[] dir, double speed)
    {
        double l = Math.Sqrt(dir[0] * dir[0] + dir[1] * dir[1] + dir[2] * dir[2]);
        if (l < 1e-9) return;
        speed = Math.Clamp(speed, 0.01, 0.9);
        // Eigengeschwindigkeit u = γv (dx/dτ)
        double gam = 1 / Math.Sqrt(1 - speed * speed);
        var r = new Rock { Size = 0.8 + 0.5 * _rnd.NextDouble() };
        for (int i = 0; i < 3; i++) { r.X[i] = pos[i]; r.V[i] = dir[i] / l * speed * gam; }
        r.H2 = H2(r.X, r.V);
        lock (_lock)
        {
            if (_rocks.Count >= PrimSieb.Singularity.SingRenderer.MaxMeteors) _rocks.RemoveAt(0);
            _rocks.Add(r);
        }
    }

    /// <summary>Meteoritenschauer: mehrere Brocken aus zufälligen Richtungen, die knapp am Loch vorbei oder hinein fliegen.</summary>
    public void Shower(int count, double distance)
    {
        for (int k = 0; k < count; k++)
        {
            double th = _rnd.NextDouble() * Math.PI * 2, el = (_rnd.NextDouble() - 0.5) * 0.9;
            double d = distance * (0.9 + 0.4 * _rnd.NextDouble());
            var p = new[] { d * Math.Cos(el) * Math.Cos(th), d * Math.Sin(el), d * Math.Cos(el) * Math.Sin(th) };
            // Ziel: zufälliger Punkt nahe am Loch (Stoßparameter 0 … 7 r_s)
            var tgt = new[] { (_rnd.NextDouble() - 0.5) * 12, (_rnd.NextDouble() - 0.5) * 4, (_rnd.NextDouble() - 0.5) * 12 };
            Launch(p, new[] { tgt[0] - p[0], tgt[1] - p[1], tgt[2] - p[2] }, 0.12 + 0.2 * _rnd.NextDouble());
        }
    }

    public void Clear() { lock (_lock) { _rocks.Clear(); _hot.Clear(); } }

    static double H2(double[] x, double[] v)
    {
        double cx = x[1] * v[2] - x[2] * v[1], cy = x[2] * v[0] - x[0] * v[2], cz = x[0] * v[1] - x[1] * v[0];
        return cx * cx + cy * cy + cz * cz;
    }

    static void Acc(double[] x, double h2, double[] a)
    {
        double r2 = x[0] * x[0] + x[1] * x[1] + x[2] * x[2], r = Math.Sqrt(r2);
        double k = -0.5 / (r2 * r) - 1.5 * h2 / (r2 * r2 * r);
        a[0] = k * x[0]; a[1] = k * x[1]; a[2] = k * x[2];
    }

    /// <summary>Alle Meteoriten um dτ weiterbewegen. diskTime = Zeit der Scheiben-Animation (für Einschlag-Flecken).</summary>
    public void Step(double dTau, double diskTime, double rin)
    {
        lock (_lock)
        {
            var a1 = new double[3]; var a2 = new double[3]; var a3 = new double[3]; var a4 = new double[3];
            var xt = new double[3]; var vt = new double[3];
            foreach (var m in _rocks)
            {
                double left = dTau;
                while (left > 0 && m.Alive)
                {
                    double r = Math.Sqrt(m.X[0] * m.X[0] + m.X[1] * m.X[1] + m.X[2] * m.X[2]);
                    double h = Math.Min(left, Math.Max(0.002, 0.03 * r * Math.Sqrt(r)));
                    double y0 = m.X[1];
                    // RK4
                    Acc(m.X, m.H2, a1);
                    for (int i = 0; i < 3; i++) { xt[i] = m.X[i] + 0.5 * h * m.V[i]; vt[i] = m.V[i] + 0.5 * h * a1[i]; }
                    Acc(xt, m.H2, a2);
                    var v2 = (double[])vt.Clone();
                    for (int i = 0; i < 3; i++) { xt[i] = m.X[i] + 0.5 * h * v2[i]; vt[i] = m.V[i] + 0.5 * h * a2[i]; }
                    Acc(xt, m.H2, a3);
                    var v3 = (double[])vt.Clone();
                    for (int i = 0; i < 3; i++) { xt[i] = m.X[i] + h * v3[i]; vt[i] = m.V[i] + h * a3[i]; }
                    Acc(xt, m.H2, a4);
                    var v4 = vt;
                    for (int i = 0; i < 3; i++)
                    {
                        m.X[i] += h / 6 * (m.V[i] + 2 * v2[i] + 2 * v3[i] + v4[i]);
                        m.V[i] += h / 6 * (a1[i] + 2 * a2[i] + 2 * a3[i] + a4[i]);
                    }
                    vt = new double[3];
                    m.Tau += h; left -= h;
                    double rn = Math.Sqrt(m.X[0] * m.X[0] + m.X[1] * m.X[1] + m.X[2] * m.X[2]);
                    // Durchgang durch die Scheibenebene → Einschlag
                    if (y0 * m.X[1] < 0)
                    {
                        double rho = Math.Sqrt(m.X[0] * m.X[0] + m.X[2] * m.X[2]);
                        if (rho > rin && rho < 18)
                        {
                            double sp = Math.Sqrt(m.V[0] * m.V[0] + m.V[1] * m.V[1] + m.V[2] * m.V[2]);
                            AddHot((float)rho, (float)Math.Atan2(m.X[2], m.X[0]), (float)diskTime, (float)(2.0 + 6 * sp * m.Size));
                            m.Heat += 1.5;
                            DiskHits++;
                            LastEvent = $"Einschlag in die Scheibe bei r = {rho:0.0} r_s";
                        }
                    }
                    if (rn < 1.0)
                    {
                        m.Alive = false; Swallowed++;
                        // Aufleuchten der innersten Scheibe
                        for (int k = 0; k < 5; k++) AddHot((float)(rin + 0.4 + _rnd.NextDouble() * 1.5), (float)(_rnd.NextDouble() * Math.PI * 2 - Math.PI), (float)diskTime, 2.5f);
                        LastEvent = "Meteorit hinter dem Ereignishorizont verschwunden";
                    }
                    else if (rn > 260) { m.Alive = false; Escaped++; LastEvent = "Meteorit ist entkommen"; }
                }
                if (m.Alive)
                {
                    m.Trail.Add((m.X[0], m.X[1], m.X[2], m.Tau));
                    while (m.Trail.Count > 400 || m.Trail.Count > 2 && m.Tau - m.Trail[0].tau > 40) m.Trail.RemoveAt(0);
                    m.Heat *= Math.Exp(-dTau / 25);
                }
            }
            _rocks.RemoveAll(m => !m.Alive);
            _hot.RemoveAll(h => diskTime - h.t0 > 450);
        }
    }

    void AddHot(float r, float phi, float t0, float amp)
    {
        if (_hot.Count >= PrimSieb.Singularity.SingRenderer.MaxHot) _hot.RemoveAt(0);
        _hot.Add((r, phi, t0, amp));
    }

    (double x, double y, double z) At(Rock m, double lag)
    {
        double want = m.Tau - lag;
        var tr = m.Trail;
        if (tr.Count == 0) return (m.X[0], m.X[1], m.X[2]);
        int lo = 0, hi = tr.Count - 1;
        if (tr[0].tau >= want) return (tr[0].x, tr[0].y, tr[0].z);
        while (hi - lo > 1) { int mid = (lo + hi) / 2; if (tr[mid].tau < want) lo = mid; else hi = mid; }
        var p = tr[hi];
        return (p.x, p.y, p.z);
    }

    /// <summary>Daten für den Raytracer schreiben. Rückgabe: Anzahl Meteoriten bzw. Flecken.</summary>
    public (int met, int hot) Fill(float[] met, float[] hot)
    {
        lock (_lock)
        {
            int n = 0;
            foreach (var m in _rocks)
            {
                if (n >= PrimSieb.Singularity.SingRenderer.MaxMeteors) break;
                double r = Math.Sqrt(m.X[0] * m.X[0] + m.X[1] * m.X[1] + m.X[2] * m.X[2]);
                double sp = Math.Sqrt(m.V[0] * m.V[0] + m.V[1] * m.V[1] + m.V[2] * m.V[2]);
                double redshift = Math.Sqrt(Math.Max(0.0, 1 - 1 / r));             // was ein ferner Beobachter sieht
                // kühles Plasma (blau-grün) statt Glut – hebt sich vom orangen Licht der Scheibe ab; nahe am Horizont
                // rötet es sich durch die Rotverschiebung, frisch aufgeheizt wird es weißer
                double heat = Math.Clamp(m.Heat * 0.4 + 2.0 / r, 0, 1), red = 1 - redshift;
                double cr = 0.25 + 0.6 * heat + 0.8 * red, cg = 0.95 - 0.5 * red, cb = 0.9 + 0.1 * heat - 0.7 * red;
                double I = (0.9 + 14 / (r * r) + 1.6 * m.Heat) * Math.Pow(redshift, 3) * m.Size;
                double rad = 0.2 * m.Size * (1 + 0.3 * m.Heat);
                int o = n * 24;
                void P(int slot, double x, double y, double z, double w) { met[o + slot * 4] = (float)x; met[o + slot * 4 + 1] = (float)y; met[o + slot * 4 + 2] = (float)z; met[o + slot * 4 + 3] = (float)w; }
                P(0, m.X[0], m.X[1], m.X[2], rad);
                double tailScale = 1.0 + 3 * Math.Min(sp, 1);
                var p1 = At(m, 1.2 * tailScale); var p2 = At(m, 3.0 * tailScale); var p3 = At(m, 6.0 * tailScale);
                P(1, p1.x, p1.y, p1.z, rad * 0.8);
                P(2, p2.x, p2.y, p2.z, rad * 0.65);
                P(3, p3.x, p3.y, p3.z, rad * 0.5);
                P(4, cr, cg, cb, I);
                double cx = (m.X[0] + p3.x) / 2, cy = (m.X[1] + p3.y) / 2, cz = (m.X[2] + p3.z) / 2;
                double R = 0;
                foreach (var q in new[] { (m.X[0], m.X[1], m.X[2]), p1, p2, p3 })
                    R = Math.Max(R, Math.Sqrt((q.Item1 - cx) * (q.Item1 - cx) + (q.Item2 - cy) * (q.Item2 - cy) + (q.Item3 - cz) * (q.Item3 - cz)));
                P(5, cx, cy, cz, R + rad * 3.2);
                n++;
            }
            int h = 0;
            foreach (var s in _hot)
            {
                if (h >= PrimSieb.Singularity.SingRenderer.MaxHot) break;
                hot[h * 4] = s.r; hot[h * 4 + 1] = s.phi; hot[h * 4 + 2] = s.t0; hot[h * 4 + 3] = s.amp;
                h++;
            }
            return (n, h);
        }
    }

    /// <summary>Punkte der Bahnen (für die Anzeige der Flugbahn als Linie).</summary>
    public List<List<(double x, double y, double z)>> Paths()
    {
        lock (_lock) return _rocks.Select(m => m.Trail.Select(t => (t.x, t.y, t.z)).ToList()).ToList();
    }

    /// <summary>Schwarzkörperfarbe (normiert, linear) – wie im Raytracer.</summary>
    static (double r, double g, double b) Blackbody(double T)
    {
        double t = Math.Clamp(T, 1000, 40000) / 100;
        double r = t <= 66 ? 1 : 1.2929362 * Math.Pow(t - 60, -0.1332048);
        double g = t <= 66 ? 0.3900816 * Math.Log(t) - 0.6318414 : 1.1298909 * Math.Pow(t - 60, -0.0755148);
        double b = t >= 66 ? 1 : t <= 19 ? 0 : 0.5432068 * Math.Log(t - 10) - 1.1962541;
        r = Math.Clamp(r, 0, 1); g = Math.Clamp(g, 0, 1); b = Math.Clamp(b, 0, 1);
        return (r * r, g * g, b * b);
    }
}
