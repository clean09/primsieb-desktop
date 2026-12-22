using System.Numerics;

namespace PrimSieb.Solar;

/// <summary>Zustand aller Körper zu einem Zeitpunkt: Ort (heliozentrisch, km) und Körperachsen (Nullmeridian, Nordpol, Osten).</summary>
public sealed class SolarState
{
    public double Jd = double.NaN;
    public readonly DVec[] Pos, Ex, Ey, Ez;
    public SolarState(int n) { Pos = new DVec[n]; Ex = new DVec[n]; Ey = new DVec[n]; Ez = new DVec[n]; }
}

/// <summary>Ephemeriden: Bahnen aus Bahnelementen (doppelte Genauigkeit), Körperachsen, Kleinkörper-Wolken.</summary>
public static class Ephem
{
    static readonly List<Body> B = SolarCatalog.Bodies;
    static readonly DVec EqNorth = Astro.EqToEcl(new DVec(0, 0, 1));
    static readonly DVec[] _pole = new DVec[B.Count];
    static readonly double[] _rotW0 = new double[B.Count], _rotWd = new double[B.Count];

    static Ephem()
    {
        foreach (var b in B)
        {
            var rnd = new Random((int)(b.Seed * 1000) + 7);
            if (!double.IsNaN(b.PoleRa)) { _pole[b.Index] = Astro.EqToEcl(b.PoleRa, b.PoleDec); _rotW0[b.Index] = b.W0; _rotWd[b.Index] = b.Wd; }
            else
            {
                // ohne Messwerte: zufällige Achse (leicht bevorzugt zur Ekliptik-Normalen), Drehung in 5–25 h
                double th = Math.Acos(1 - rnd.NextDouble() * 1.2), ph = rnd.NextDouble() * 2 * Math.PI;
                _pole[b.Index] = new DVec(Math.Sin(th) * Math.Cos(ph), Math.Sin(th) * Math.Sin(ph), Math.Cos(th));
                _rotW0[b.Index] = rnd.NextDouble() * 360; _rotWd[b.Index] = 360 * 24 / (5 + 20 * rnd.NextDouble());
            }
        }
    }

    /// <summary>Bahnebene → Ekliptik: Laplace-/Äquatorebene (Pol gegeben) oder Äquator des Mutterkörpers, sonst unverändert.</summary>
    static DVec ToFrame(Body b, DVec v)
    {
        var o = b.Orbit;
        if (!double.IsNaN(o.LapRa)) { var (q, r, p) = PlaneBasis(Astro.EqToEcl(o.LapRa, o.LapDec)); return q * v.X + r * v.Y + p * v.Z; }
        if (o.Equatorial && b.Parent >= 0) { var (q, r, p) = EquatorBasis(b.Parent); return q * v.X + r * v.Y + p * v.Z; }
        return v;
    }
    /// <summary>Basis einer Ebene mit Pol p: aufsteigender Knoten auf dem Himmelsäquator, 90° weiter, Pol.</summary>
    static (DVec q, DVec r, DVec p) PlaneBasis(DVec p)
    {
        var q = EqNorth.Cross(p);
        q = q.Len < 1e-9 ? Astro.EqToEcl(90, 0) : q.Norm;
        return (q, p.Cross(q), p);
    }

    /// <summary>Äquatorbasis des Körpers in Ekliptik-Koordinaten: (Knoten auf dem Himmelsäquator, 90° weiter, Pol).</summary>
    public static (DVec q, DVec r, DVec p) EquatorBasis(int i) => PlaneBasis(_pole[i]);

    // ------------------------------------------------------------------ Bahnen
    /// <summary>Ort relativ zum Mutterkörper (km, Ekliptik J2000).</summary>
    public static DVec Rel(Body b, double jd, SolarState s = null)
    {
        var o = b.Orbit;
        if (o == null) return DVec.Zero;
        double d = jd - Astro.J2000;
        switch (o.Kind)
        {
            case Orbit.K.Jpl:
            {
                double T = d / 36525;
                double a = o.A + o.dA * T, e = o.E + o.dE * T, I = (o.I + o.dI * T) * Astro.Deg, L = o.L0 + o.dL * T, w = o.Varpi + o.dVarpi * T, W = (o.Node + o.dNode * T) * Astro.Deg;
                double M = (L - w) * Astro.Deg, om = w * Astro.Deg - W;
                return Kepler(a * Astro.AU, e, I, W, om, M);
            }
            case Orbit.K.Kepler:
            {
                double n = o.N > 0 ? o.N * Astro.Deg : MeanMotion(b);
                double M = o.M0 * Astro.Deg + n * (jd - o.Epoch);
                return ToFrame(b, Kepler(o.A, o.E, o.I * Astro.Deg, o.Node * Astro.Deg, o.Peri * Astro.Deg, M));
            }
            case Orbit.K.Moon: return MoonGeo(jd);
            case Orbit.K.MeanLon:
            {
                double l = (o.L0 + o.N * d) * Astro.Deg;
                var v = new DVec(Math.Cos(l), Math.Sin(l), 0);
                var p = _pole[b.Parent];
                v = (v - p * v.Dot(p)).Norm;
                return v * o.A;
            }
            case Orbit.K.Radial: return o.Dir * (o.R0 + o.V * (jd - o.Epoch));
            case Orbit.K.Mission: return o.Mission.At(jd) - (b.Parent > 0 ? Abs(B[b.Parent], jd) : DVec.Zero);
            case Orbit.K.L2:
            {
                // Halo-Bahn um L2: 1,5 Mio. km hinter der Erde, ≈ 800 000 km Umlaufradius, 6 Monate
                var earth = s != null ? s.Pos[b.Parent] : Abs(B[b.Parent], jd);
                var u = earth.Norm; var side = DVec.UnitZ.Cross(u).Norm;
                double ph = 2 * Math.PI * d / 182.6;
                return u * 1.5e6 + side * (8e5 * Math.Cos(ph)) + DVec.UnitZ * (4e5 * Math.Sin(ph));
            }
        }
        return DVec.Zero;
    }

    static double MeanMotion(Body b)
    {
        double gm = b.Parent < 0 || b.Parent == 0 ? Astro.GMSun : B[b.Parent].GM + b.GM;
        double a = Math.Abs(b.Orbit.A);
        return Math.Sqrt(gm / (a * a * a)) * 86400;           // rad/Tag
    }

    /// <summary>Umlaufzeit in Tagen (∞ bei offenen Bahnen).</summary>
    public static double Period(Body b)
    {
        var o = b.Orbit;
        if (o == null) return double.PositiveInfinity;
        if (o.Kind == Orbit.K.Jpl) return 360 / (o.dL / 36525);
        if (o.Kind == Orbit.K.Moon) return 27.321661;
        if (o.Kind == Orbit.K.MeanLon) return 360 / o.N;
        if (o.Kind == Orbit.K.Kepler && o.E < 1) return 2 * Math.PI / (o.N > 0 ? o.N * Astro.Deg : MeanMotion(b));
        return double.PositiveInfinity;
    }

    public static DVec Kepler(double a, double e, double I, double W, double om, double M)
    {
        double x, y;
        if (e < 1)
        {
            double E = Astro.SolveKepler(M, e);
            x = a * (Math.Cos(E) - e); y = a * Math.Sqrt(1 - e * e) * Math.Sin(E);
        }
        else
        {
            double H = Astro.SolveKepler(M, e), aa = Math.Abs(a);
            x = aa * (e - Math.Cosh(H)); y = aa * Math.Sqrt(e * e - 1) * Math.Sinh(H);
        }
        return Rotate(x, y, I, W, om);
    }

    static DVec Rotate(double x, double y, double I, double W, double om)
    {
        double cw = Math.Cos(om), sw = Math.Sin(om), cW = Math.Cos(W), sW = Math.Sin(W), ci = Math.Cos(I), si = Math.Sin(I);
        return new DVec((cw * cW - sw * sW * ci) * x + (-sw * cW - cw * sW * ci) * y,
                        (cw * sW + sw * cW * ci) * x + (-sw * sW + cw * cW * ci) * y,
                        sw * si * x + cw * si * y);
    }

    /// <summary>Bahnebene (P → Perizentrum, Q → 90° weiter) in Ekliptik-Koordinaten.</summary>
    public static (DVec P, DVec Q) PlaneBasis(double I, double W, double om) => (Rotate(1, 0, I, W, om), Rotate(0, 1, I, W, om));

    /// <summary>Mond (geozentrisch, km) nach vereinfachter Mondtheorie (P. Schlyter) mit den wichtigsten Störungen.</summary>
    public static DVec MoonGeo(double jd)
    {
        double d = jd - 2451543.5;
        double N = 125.1228 - 0.0529538083 * d, i = 5.1454, w = 318.0634 + 0.1643573223 * d, e = 0.054900, M = 115.3654 + 13.0649929509 * d;
        double E = Astro.SolveKepler(M * Astro.Deg, e);
        double xv = 60.2666 * (Math.Cos(E) - e), yv = 60.2666 * Math.Sqrt(1 - e * e) * Math.Sin(E);
        double v = Math.Atan2(yv, xv), r = Math.Sqrt(xv * xv + yv * yv);
        double Nr = N * Astro.Deg, ir = i * Astro.Deg, vw = v + w * Astro.Deg;
        double xh = r * (Math.Cos(Nr) * Math.Cos(vw) - Math.Sin(Nr) * Math.Sin(vw) * Math.Cos(ir));
        double yh = r * (Math.Sin(Nr) * Math.Cos(vw) + Math.Cos(Nr) * Math.Sin(vw) * Math.Cos(ir));
        double zh = r * Math.Sin(vw) * Math.Sin(ir);
        double lon = Math.Atan2(yh, xh) / Astro.Deg, lat = Math.Atan2(zh, Math.Sqrt(xh * xh + yh * yh)) / Astro.Deg;
        // Störungen
        double Ms = 356.0470 + 0.9856002585 * d, ws = 282.9404 + 4.70935e-5 * d, Ls = Ms + ws, Lm = N + w + M, D = Lm - Ls, F = Lm - N;
        double R(double deg) => deg * Astro.Deg;
        lon += -1.274 * Math.Sin(R(M - 2 * D)) + 0.658 * Math.Sin(R(2 * D)) - 0.186 * Math.Sin(R(Ms)) - 0.059 * Math.Sin(R(2 * M - 2 * D)) - 0.057 * Math.Sin(R(M - 2 * D + Ms))
             + 0.053 * Math.Sin(R(M + 2 * D)) + 0.046 * Math.Sin(R(2 * D - Ms)) + 0.041 * Math.Sin(R(M - Ms)) - 0.035 * Math.Sin(R(D)) - 0.031 * Math.Sin(R(M + Ms))
             - 0.015 * Math.Sin(R(2 * F - 2 * D)) + 0.011 * Math.Sin(R(M - 4 * D));
        lat += -0.173 * Math.Sin(R(F - 2 * D)) - 0.055 * Math.Sin(R(M - F - 2 * D)) - 0.046 * Math.Sin(R(M + F - 2 * D)) + 0.033 * Math.Sin(R(F + 2 * D)) + 0.017 * Math.Sin(R(2 * M + F));
        r += -0.58 * Math.Cos(R(M - 2 * D)) - 0.46 * Math.Cos(R(2 * D));
        r *= 6378.14;
        double lo = lon * Astro.Deg, la = lat * Astro.Deg;
        return new DVec(r * Math.Cos(lo) * Math.Cos(la), r * Math.Sin(lo) * Math.Cos(la), r * Math.Sin(la));
    }

    static readonly int Earth = SolarCatalog.Find("Erde").Index, Moon = SolarCatalog.Find("Mond").Index;
    const double MoonFrac = 7.342e22 / (5.972e24 + 7.342e22);

    /// <summary>Heliozentrischer Ort eines einzelnen Körpers (rekursiv über die Mutterkörper).</summary>
    public static DVec Abs(Body b, double jd)
    {
        if (b.Index == 0) return DVec.Zero;
        if (b.Kind == BodyKind.Stream) return StreamPoint(b.Index, jd);
        var p = b.Parent >= 0 ? Abs(B[b.Parent], jd) : DVec.Zero;
        var r = Rel(b, jd);
        if (b.Index == Earth) r -= MoonGeo(jd) * MoonFrac;              // Tabelle gilt für den Schwerpunkt Erde–Mond
        return p + r;
    }

    /// <summary>Heliozentrische Geschwindigkeit (km/Tag), numerisch.</summary>
    public static DVec Vel(Body b, double jd, double h = 0.01) => (Abs(b, jd + h) - Abs(b, jd - h)) / (2 * h);

    /// <summary>Alle Orte und Achsen zum Zeitpunkt jd.</summary>
    public static void Compute(double jd, SolarState s)
    {
        s.Jd = jd;
        double d = jd - Astro.J2000;
        var moonGeo = MoonGeo(jd);
        for (int i = 0; i < B.Count; i++)
        {
            var b = B[i];
            if (i == 0) { s.Pos[0] = DVec.Zero; continue; }
            if (b.Kind == BodyKind.Stream) { s.Pos[i] = StreamPoint(i, jd); continue; }
            var r = i == Moon ? moonGeo : Rel(b, jd, s);
            if (i == Earth) r -= moonGeo * MoonFrac;
            s.Pos[i] = s.Pos[b.Parent] + r;
        }
        for (int i = 0; i < B.Count; i++) (s.Ex[i], s.Ey[i], s.Ez[i]) = Frame(i, jd, s);
    }

    /// <summary>Körperachsen (Nullmeridian, Nordpol, Osten) zur Zeit jd – drehen sich mit dem Körper.</summary>
    public static (DVec ex, DVec ey, DVec ez) Frame(int i, double jd, SolarState s = null)
    {
        var b = B[i];
        DVec P, M;
        if (b.Locked && b.Parent >= 0 && b.Orbit != null)
        {
            var r = Rel(b, jd, s);
            var rn = Rel(b, jd + 0.001, s) - r;
            P = r.Cross(rn).Norm;
            var toParent = -r;
            M = (toParent - P * toParent.Dot(P)).Norm;
        }
        else
        {
            P = _pole[i];
            // Knoten des Äquators auf dem Himmelsäquator (RA α0 + 90°); bei der Erde fallen beide zusammen → nach IAU RA 90°
            var q = EqNorth.Cross(P); q = q.Len < 1e-9 ? Astro.EqToEcl(90, 0) : q.Norm;
            double W = (_rotW0[i] + _rotWd[i] * (jd - Astro.J2000)) % 360 * Astro.Deg;
            M = q * Math.Cos(W) + P.Cross(q) * Math.Sin(W);
        }
        return (M, P, P.Cross(M));
    }

    /// <summary>Punkt auf/über der Oberfläche (Breite, Länge Ost in Grad, Höhe km), heliozentrisch zur Zeit jd.</summary>
    public static DVec SurfacePoint(int i, double latDeg, double lonDeg, double altKm, double jd)
    {
        var (ex, ey, ez) = Frame(i, jd);
        double la = latDeg * Astro.Deg, lo = lonDeg * Astro.Deg;
        var n = ex * (Math.Cos(la) * Math.Cos(lo)) + ey * Math.Sin(la) + ez * (Math.Cos(la) * Math.Sin(lo));
        return Abs(B[i], jd) + n * (B[i].R + altKm);
    }

    /// <summary>Meteorstrom: Punkt der Mutterbahn, an dem sie der Erdbahn (1 AE) am nächsten kommt.</summary>
    static readonly Dictionary<int, DVec> _streamPt = new();
    static DVec StreamPoint(int i, double jd)
    {
        if (_streamPt.TryGetValue(i, out var v)) return v;
        var src = B[SolarCatalog.StreamSource[i]].Orbit;
        var (P, Q) = PlaneBasis(src.I * Astro.Deg, src.Node * Astro.Deg, src.Peri * Astro.Deg);
        double p = src.A * (1 - src.E * src.E), best = double.MaxValue;
        foreach (double nu0 in new[] { -src.Peri, 180 - src.Peri })      // aufsteigender und absteigender Knoten
        {
            double nu = nu0 * Astro.Deg, r = p / (1 + src.E * Math.Cos(nu));
            if (r <= 0) continue;
            var pt = (P * Math.Cos(nu) + Q * Math.Sin(nu)) * r;
            double dd = Math.Abs(r - Astro.AU);
            if (dd < best) { best = dd; v = pt; }
        }
        return _streamPt[i] = v;
    }

    // ------------------------------------------------------------------ Bahnlinien
    /// <summary>Punkte der Bahn relativ zum Mutterkörper (km) zum Zeitpunkt jd: n Stück über einen Umlauf bzw. einen Bogen der offenen Bahn.</summary>
    public static DVec[] OrbitPath(Body b, double jd, int n)
    {
        var o = b.Orbit;
        var pts = new DVec[n];
        if (o == null || o.Kind is Orbit.K.Radial or Orbit.K.Fixed or Orbit.K.L2 or Orbit.K.Mission) return Array.Empty<DVec>();
        double per = Period(b);
        if (o.Kind == Orbit.K.Kepler && o.E >= 0.6)
        {
            // stark exzentrisch: gleichmäßig in der exzentrischen bzw. hyperbolischen Anomalie (sonst Ecken am Perihel)
            double n0 = o.N > 0 ? o.N * Astro.Deg : MeanMotion(b);
            double Mnow = o.M0 * Astro.Deg + n0 * (jd - o.Epoch);
            for (int k = 0; k < n; k++)
            {
                double M;
                if (o.E < 1) { double E = (k / (double)(n - 1)) * 2 * Math.PI - Math.PI; M = E - o.E * Math.Sin(E); }
                else { double H = (k / (double)(n - 1) * 2 - 1) * Math.Acosh(Math.Max(1.0001, (1 + 60 * Astro.AU / Math.Abs(o.A)) / o.E)); M = o.E * Math.Sinh(H) - H; }
                var v = Kepler(o.A, o.E, o.I * Astro.Deg, o.Node * Astro.Deg, o.Peri * Astro.Deg, M);
                pts[k] = ToFrame(b, v);
            }
            return pts;
        }
        if (double.IsInfinity(per)) return Array.Empty<DVec>();
        for (int k = 0; k < n; k++)
        {
            double t = jd + per * k / (n - 1);
            pts[k] = Rel(b, t);
        }
        return pts;
    }

    // ------------------------------------------------------------------ Kleinkörper
    public static int MainBelt = 22000, Trojans = 4000, Hildas = 1500, Neos = 900, Kuiper = 9000, Plutinos = 2500, Scattered = 2500, Oort = 7000, StreamN = 2400;

    /// <summary>Wolke kleiner Körper: Bahnebenen vorab, je Bild nur die Kepler-Gleichung.</summary>
    public sealed class Dots
    {
        public int Count;
        public double[] A, E, N, M0, B;                  // km, –, rad/Tag, rad (J2000), kleine Halbachse
        public DVec[] P, Q;
        public float[] Size, Alb;
        public Vector3[] Col;
        public byte[] Group;
        public DVec[] Pos;                               // heliozentrisch, je Bild
    }

    public static Dots BuildDots()
    {
        int total = MainBelt + Trojans + Hildas + Neos + Kuiper + Plutinos + Scattered + Oort + StreamN * 5;
        var d = new Dots
        {
            A = new double[total], E = new double[total], N = new double[total], M0 = new double[total], B = new double[total], P = new DVec[total], Q = new DVec[total],
            Size = new float[total], Alb = new float[total], Col = new Vector3[total], Group = new byte[total], Pos = new DVec[total],
        };
        var rnd = new Random(1234);
        double G() { double u1 = 1 - rnd.NextDouble(), u2 = rnd.NextDouble(); return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2); }
        double Ray(double s) => s * Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble()));
        double PowR(double rmin, double rmax, double q) { double u = rnd.NextDouble(); return Math.Min(rmax, rmin * Math.Pow(1 - u, -1 / q)); }
        var jup = B[SolarCatalog.Find("Jupiter").Index].Orbit; var nep = B[SolarCatalog.Find("Neptun").Index].Orbit;
        double lamJ = jup.L0, lamN = nep.L0, nJ = jup.dL / 36525 * Astro.Deg;
        int k = 0;
        void Put(byte g, double aAu, double e, double iDeg, double node, double peri, double M, double size, float alb, Vector3 col, double nOverride = 0)
        {
            double a = aAu * Astro.AU;
            d.A[k] = a; d.E[k] = e; d.B[k] = a * Math.Sqrt(Math.Max(1 - e * e, 0));
            d.N[k] = nOverride > 0 ? nOverride : Math.Sqrt(Astro.GMSun / (a * a * a)) * 86400;
            (d.P[k], d.Q[k]) = PlaneBasis(iDeg * Astro.Deg, node * Astro.Deg, peri * Astro.Deg);
            d.M0[k] = M * Astro.Deg; d.Size[k] = (float)size; d.Alb[k] = alb; d.Col[k] = col; d.Group[k] = g;
            k++;
        }
        var sType = new Vector3(0.62f, 0.55f, 0.47f); var cType = new Vector3(0.45f, 0.44f, 0.43f); var kbo = new Vector3(0.7f, 0.5f, 0.38f); var ice = new Vector3(0.75f, 0.8f, 0.9f);
        // Hauptgürtel mit Kirkwood-Lücken (Resonanzen 4:1, 3:1, 5:2, 7:3, 2:1 mit Jupiter)
        double[] gaps = { 2.06, 2.50, 2.82, 2.95, 3.27 };
        for (int i = 0; i < MainBelt; i++)
        {
            double a;
            do { a = 2.15 + Math.Pow(rnd.NextDouble(), 0.85) * 1.2; } while (gaps.Any(g => Math.Abs(a - g) < 0.025 * (1 - Math.Abs(a - g) / 0.025 * rnd.NextDouble())));
            bool outer = a > 2.7;
            Put(0, a, Math.Min(Ray(0.09), 0.35), Ray(7), rnd.NextDouble() * 360, rnd.NextDouble() * 360, rnd.NextDouble() * 360, PowR(1.5, 150, 2.3),
                outer ? 0.06f : 0.2f, outer ? cType : sType);
        }
        // Hildas: 3:2-Resonanz → Dreieck mit Ecken bei Jupiter und L4/L5
        for (int i = 0; i < Hildas; i++)
        {
            double e = 0.08 + rnd.NextDouble() * 0.22, varpi = rnd.NextDouble() * 360, node = rnd.NextDouble() * 360;
            double lam = (3 * lamJ - varpi) / 2 + (rnd.Next(2) * 180) + G() * 12;
            Put(1, 3.97, e, Ray(6), node, varpi - node, lam - varpi, PowR(2, 80, 2.3), 0.05f, cType, nJ * 1.5);
        }
        // Trojaner: auf Jupiters Bahn, 60° vor und hinter ihm
        for (int i = 0; i < Trojans; i++)
        {
            double node = rnd.NextDouble() * 360, varpi = rnd.NextDouble() * 360;
            double lam = lamJ + (rnd.Next(2) == 0 ? 60 : -60) + G() * 13;
            Put(2, 5.2026, Ray(0.06), Ray(12), node, varpi - node, lam - varpi, PowR(2, 120, 2.2), 0.06f, cType, nJ);
        }
        // Erdnahe Asteroiden
        for (int i = 0; i < Neos; i++)
        {
            double a = 0.8 + rnd.NextDouble() * 1.8, q = 0.6 + rnd.NextDouble() * 0.7, e = Math.Clamp(1 - q / a, 0.02, 0.85);
            Put(3, a, e, Ray(10), rnd.NextDouble() * 360, rnd.NextDouble() * 360, rnd.NextDouble() * 360, PowR(0.3, 20, 2.0), 0.18f, sType);
        }
        // Kuipergürtel: kalte klassische Objekte (flach, fast kreisförmig) und heiße (geneigt)
        for (int i = 0; i < Kuiper; i++)
        {
            bool cold = rnd.NextDouble() < 0.55;
            Put(4, 42 + rnd.NextDouble() * 5.5, cold ? Ray(0.03) : Ray(0.07), cold ? Ray(2) : Ray(14), rnd.NextDouble() * 360, rnd.NextDouble() * 360, rnd.NextDouble() * 360,
                PowR(20, 600, 2.5), cold ? 0.15f : 0.08f, cold ? kbo : new Vector3(0.6f, 0.55f, 0.5f));
        }
        // Plutinos: 3:2 mit Neptun (wie Pluto), Perihel weit weg von Neptun
        double nN = nep.dL / 36525 * Astro.Deg;
        for (int i = 0; i < Plutinos; i++)
        {
            double varpi = rnd.NextDouble() * 360, node = rnd.NextDouble() * 360;
            double lam = (2 * lamN + varpi + 180) / 3 + rnd.Next(3) * 120 + G() * 20;
            Put(5, 39.4, 0.1 + rnd.NextDouble() * 0.2, Ray(10), node, varpi - node, lam - varpi, PowR(20, 500, 2.5), 0.1f, kbo, nN * 2 / 3);
        }
        // Gestreute Scheibe
        for (int i = 0; i < Scattered; i++)
        {
            double a = 50 + Math.Pow(rnd.NextDouble(), 2) * 250, q = 32 + rnd.NextDouble() * 12;
            Put(6, a, 1 - q / a, Ray(18), rnd.NextDouble() * 360, rnd.NextDouble() * 360, rnd.NextDouble() * 360, PowR(30, 600, 2.5), 0.1f, kbo);
        }
        // Oortsche Wolke: kugelförmig, 2 000 – 100 000 AE
        for (int i = 0; i < Oort; i++)
        {
            double a = Math.Exp(Math.Log(2000) + rnd.NextDouble() * Math.Log(50)), e = Math.Sqrt(rnd.NextDouble()) * 0.9;
            Put(7, a, e, Math.Acos(1 - 2 * rnd.NextDouble()) / Astro.Deg, rnd.NextDouble() * 360, rnd.NextDouble() * 360, rnd.NextDouble() * 360, PowR(1, 50, 2.0), 0.05f, ice);
        }
        // Meteorströme: Staub entlang der Bahnen der Mutterkörper, gleichmäßig entlang des Bahnbogens innerhalb von 8 AE
        foreach (var src in new[] { "Swift-Tuttle", "Tempel-Tuttle", "Phaethon", "Halley", "Encke" })
        {
            var o = SolarCatalog.Find(src).Orbit;
            double aAu = o.A / Astro.AU;
            for (int i = 0; i < StreamN; i++)
            {
                double a = aAu * (1 + G() * 0.015), e = Math.Clamp(o.E + G() * 0.004, 0, 0.995);
                double nuMax = Math.Acos(Math.Clamp((a * (1 - e * e) / 8 - 1) / e, -1, 1));
                double nu = (rnd.NextDouble() * 2 - 1) * Math.Min(nuMax, Math.PI);
                double E = 2 * Math.Atan(Math.Sqrt((1 - e) / (1 + e)) * Math.Tan(nu / 2)), M = (E - e * Math.Sin(E)) / Astro.Deg;
                double nNow = Math.Sqrt(Astro.GMSun / Math.Pow(a * Astro.AU, 3)) * 86400;
                Put(8, a, e, o.I + G() * 0.8, o.Node + G() * 1.5, o.Peri + G() * 1.0, M - nNow / Astro.Deg * (2460600 - Astro.J2000), PowR(0.0005, 0.01, 3), 0.1f, new Vector3(0.8f, 0.82f, 0.9f));
            }
        }
        d.Count = k;
        return d;
    }

    public static void UpdateDots(Dots d, double jd)
    {
        double t = jd - Astro.J2000;
        Parallel.For(0, (d.Count + 2047) / 2048, c =>
        {
            int end = Math.Min(d.Count, (c + 1) * 2048);
            for (int i = c * 2048; i < end; i++)
            {
                double E = Astro.SolveKepler(d.M0[i] + d.N[i] * t, d.E[i]);
                d.Pos[i] = d.P[i] * (d.A[i] * (Math.Cos(E) - d.E[i])) + d.Q[i] * (d.B[i] * Math.Sin(E));
            }
        });
    }
}
