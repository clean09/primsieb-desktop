using System.Numerics;

namespace PrimSieb.Solar;

/// <summary>Vektor in doppelter Genauigkeit (km, ekliptikale Koordinaten J2000: x → Frühlingspunkt, z → ekliptikaler Nordpol).</summary>
public readonly struct DVec
{
    public readonly double X, Y, Z;
    public DVec(double x, double y, double z) { X = x; Y = y; Z = z; }
    public static readonly DVec Zero = new(0, 0, 0), UnitZ = new(0, 0, 1);
    public static DVec operator +(DVec a, DVec b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static DVec operator -(DVec a, DVec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static DVec operator -(DVec a) => new(-a.X, -a.Y, -a.Z);
    public static DVec operator *(DVec a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static DVec operator *(double s, DVec a) => new(a.X * s, a.Y * s, a.Z * s);
    public static DVec operator /(DVec a, double s) => new(a.X / s, a.Y / s, a.Z / s);
    public double Dot(DVec b) => X * b.X + Y * b.Y + Z * b.Z;
    public DVec Cross(DVec b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Len => Math.Sqrt(X * X + Y * Y + Z * Z);
    public double Len2 => X * X + Y * Y + Z * Z;
    public DVec Norm { get { double l = Len; return l > 0 ? this / l : new DVec(1, 0, 0); } }
    /// <summary>In Shader-Koordinaten (y nach oben = ekliptikaler Norden), skaliert.</summary>
    public Vector3 ToShader(double scale = 1) => new((float)(X * scale), (float)(Z * scale), (float)(-Y * scale));
    public static DVec FromShader(Vector3 v) => new(v.X, -v.Z, v.Y);
    public static DVec Lerp(DVec a, DVec b, double t) => a + (b - a) * t;
    public override string ToString() => $"({X:G4}, {Y:G4}, {Z:G4})";
}

public static class Astro
{
    public const double AU = 149_597_870.7, C = 299_792.458, J2000 = 2451545.0, Deg = Math.PI / 180;
    public const double GMSun = 1.32712440018e11;                 // km³/s²
    public const double G = 6.674e-20;                            // km³/(kg·s²)
    public const double Obliquity = 23.43928 * Deg;
    /// <summary>Strahldichte der Sonnenscheibe relativ zu einer weißen Lambert-Fläche, die in 1 AE senkrecht beschienen wird.</summary>
    public static readonly double SunRadiance = (AU / 695_700.0) * (AU / 695_700.0);

    /// <summary>Richtung aus Rektaszension/Deklination (äquatorial, ICRF) in ekliptikale Koordinaten.</summary>
    public static DVec EqToEcl(double raDeg, double decDeg)
    {
        double a = raDeg * Deg, d = decDeg * Deg;
        return EqToEcl(new DVec(Math.Cos(d) * Math.Cos(a), Math.Cos(d) * Math.Sin(a), Math.Sin(d)));
    }
    public static DVec EqToEcl(DVec v)
    {
        double c = Math.Cos(Obliquity), s = Math.Sin(Obliquity);
        return new DVec(v.X, v.Y * c + v.Z * s, -v.Y * s + v.Z * c);
    }

    public static double Wrap360(double a) { a %= 360; return a < 0 ? a + 360 : a; }

    /// <summary>Kepler-Gleichung: exzentrische (e &lt; 1) bzw. hyperbolische Anomalie (e &gt; 1) aus der mittleren Anomalie (rad).</summary>
    public static double SolveKepler(double M, double e)
    {
        if (e < 1)
        {
            M = Math.IEEERemainder(M, 2 * Math.PI);
            double E = e < 0.8 ? M : Math.PI * Math.Sign(M == 0 ? 1 : M);
            for (int i = 0; i < 30; i++)
            {
                double f = E - e * Math.Sin(E) - M, d = f / (1 - e * Math.Cos(E));
                E -= d;
                if (Math.Abs(d) < 1e-12) break;
            }
            return E;
        }
        double H = Math.Asinh(M / e);
        for (int i = 0; i < 50; i++)
        {
            double f = e * Math.Sinh(H) - H - M, d = f / (e * Math.Cosh(H) - 1);
            H -= d;
            if (Math.Abs(d) < 1e-12) break;
        }
        return H;
    }

    /// <summary>Julianisches Datum ↔ Kalenderdatum (UTC, der kleine Unterschied zu TDB wird vernachlässigt).</summary>
    public static double ToJd(DateTime utc) => utc.ToOADate() + 2415018.5;
    public static DateTime FromJd(double jd)
    {
        double oa = jd - 2415018.5;
        if (oa < -657434) oa = -657434; if (oa > 2958465) oa = 2958465;
        return DateTime.FromOADate(oa);
    }

    /// <summary>Lambert-Kugel: Anteil des Lichts in Richtung des Betrachters bei Phasenwinkel α (1 bei voller Phase).</summary>
    public static double LambertPhase(double alpha) => (Math.Sin(alpha) + (Math.PI - alpha) * Math.Cos(alpha)) / Math.PI;

    // ------------------------------------------------------------------ Formatierung
    public static string Km(double km)
    {
        double a = Math.Abs(km);
        bool en = Loc.En;
        if (a >= 0.1 * 63241.08 * AU) return $"{km / (63241.08 * AU):0.###} {(en ? "light years" : "Lichtjahre")}";
        if (a >= 0.1 * AU) return $"{km / AU:#,0.###} {(en ? "AU" : "AE")}";
        if (a >= 1e6) return $"{km / 1e6:#,0.##} {(en ? "million km" : "Mio. km")}";
        if (a >= 10) return $"{km:#,0} km";
        if (a >= 1) return $"{km:0.#} km";
        return $"{km * 1000:#,0} m";
    }
    public static string LightTime(double km)
    {
        double s = Math.Abs(km) / C;
        if (s < 1) return $"{s * 1000:0} ms";
        if (s < 120) return $"{s:0.#} s";
        if (s < 7200) return $"{s / 60:0.#} min";
        if (s < 86400 * 2) return $"{s / 3600:0.#} h";
        if (s < 86400 * 730) return $"{s / 86400:0.#} {(Loc.En ? "days" : "Tage")}";
        return $"{s / (86400 * 365.25):0.#} {(Loc.En ? "years" : "Jahre")}";
    }
    public static string Duration(double days)
    {
        double a = Math.Abs(days);
        if (a < 1.0 / 24) return $"{days * 1440:0.#} min";
        if (a < 2) return $"{days * 24:0.##} h";
        if (a < 700) return $"{days:0.##} {(Loc.En ? "days" : "Tage")}";
        return $"{days / 365.25:#,0.##} {(Loc.En ? "years" : "Jahre")}";
    }
}
