namespace PrimSieb.Singularity;

/// <summary>
/// Pulsar nach dem Vorbild von PSR B1257+12 „Lich“ (Sternbild Jungfrau, ≈ 2300 Lichtjahre): ein Millisekunden-Pulsar mit den
/// ersten je entdeckten Exoplaneten (Wolszczan &amp; Frail 1992) – Draugr, Poltergeist und Phobetor.
///  • Neutronenstern: 1,4 Sonnenmassen, Radius 11 km = 2,66 r_s. Licht wird so stark gebogen, dass man mehr als die halbe
///    Oberfläche sieht (die Strahlen laufen durch dieselbe Schwarzschild-Raumzeit wie beim Loch). Heiße Polkappen dort, wo
///    die offenen Feldlinien enden (Kappenradius R·√(R/R_LC) ≈ 2 km).
///  • Dreht sich 160,8-mal pro Sekunde (P = 6,219 ms); gezeigt wird stark verlangsamt. Der Lichtzylinder (dort liefe ein
///    mitrotierender Punkt mit Lichtgeschwindigkeit) liegt bei c·P/2π = 297 km = 72 r_s.
///  • Dipol-Magnetfeld, um α gegen die Drehachse geneigt: geschlossene Feldlinien voller Plasma, über den Polen die Strahlkegel.
///    Weiter draußen sieht man die Richtung, in die der Pulsar vor der Lichtlaufzeit zeigte → die Kegel winden sich zu Spiralen,
///    hinter dem Lichtzylinder liegt die gewellte Stromschicht des gestreiften Pulsarwinds.
///  • Planeten (Abstände und Größen stark verkürzt, Umlaufzeiten im richtigen Verhältnis, B und C nahe der 3:2-Resonanz).
/// </summary>
public sealed class Pulsar
{
    public const double Rns = 2.66, Rlc = 71.9, PeriodMs = 6.219, Alpha = 80 * Math.PI / 180;
    const double Core = 0.065, Cone = 0.15;                     // Strahl: Kern 4°, hohler Kegel bei 9°

    public sealed record Planet(string Name, string Letter, double Au, double Days, double MassEarth, double Ecc,
                                double A, double R, int Type, double Incl, double Node, double Phase0);

    public static readonly Planet[] Planets =
    {
        new("Draugr", "A", 0.19, 25.262, 0.020, 0.0, 128, 1.5, 0, 0.030, 0.4, 1.0),
        new("Poltergeist", "B", 0.36, 66.542, 4.3, 0.0186, 243, 6.2, 1, 0.012, 2.1, 3.3),
        new("Phobetor", "C", 0.46, 98.211, 3.9, 0.0252, 310, 5.9, 2, 0.020, 4.0, 5.2),
    };

    /// <summary>Drehphase (rad) – läuft mit der Szenenzeit, Tempo nach SingScene.PulsarSpeed.</summary>
    public double Phase;
    /// <summary>Wie stark gerade ein Strahlkegel über den jeweiligen Planeten streicht (0 … 1+).</summary>
    public readonly double[] Flash = new double[Planets.Length];
    /// <summary>Orte der Planeten im letzten Bild (für eine Kamera, die einem Planeten folgt).</summary>
    public readonly System.Numerics.Vector3[] Pos = new System.Numerics.Vector3[Planets.Length];
    /// <summary>Drehung in rad je Zeit-Einheit der Szene bei Tempo 1.</summary>
    public const double SpinPerTime = 0.9;
    /// <summary>Wie stark gerade ein Strahlkegel über die Kamera streicht – dann blitzt der Pulsar auf (der „Puls“).</summary>
    public double CamFlash;
    double _last = double.NaN;
    /// <summary>Helligkeit der Strahlkegel (Diagnose: 0 = aus).</summary>
    public static double BeamStrength = 1;

    static (double x, double y, double z) MagAxis(double ph)
    {
        double sa = Math.Sin(Alpha);
        return (sa * Math.Cos(ph), Math.Cos(Alpha), sa * Math.Sin(ph));
    }

    static double BeamProfile(double th)
    {
        double x = th / Core, y = (th - Cone) / (0.3 * Cone);
        return Math.Exp(-x * x) + 0.6 * Math.Exp(-y * y);
    }

    static void Set(float[] o, int i, double x, double y, double z, double w)
    {
        o[4 * i] = (float)x; o[4 * i + 1] = (float)y; o[4 * i + 2] = (float)z; o[4 * i + 3] = (float)w;
    }

    /// <summary>Ort des Planeten k zur Szenenzeit t (ohne Zustand – für die Kamera vor dem Füllen).</summary>
    public static System.Numerics.Vector3 PlanetAt(int k, double time)
    {
        var p = Planets[k];
        double th = p.Phase0 + 2 * Math.PI * time * 0.12 / p.Days;
        double r = p.A * (1 - p.Ecc * p.Ecc) / (1 + p.Ecc * Math.Cos(th));
        return new System.Numerics.Vector3((float)(r * Math.Cos(th)), (float)(r * Math.Sin(th - p.Node) * Math.Sin(p.Incl)), (float)(r * Math.Sin(th)));
    }

    public void Fill(float[] o, SingScene s)
    {
        if (!double.IsNaN(_last) && s.Time > _last) Phase += (s.Time - _last) * SpinPerTime * s.PulsarSpeed;
        _last = s.Time;
        Array.Clear(o);
        int np = s.PulsarPlanets ? Planets.Length : 0;
        Set(o, 0, Rns, Alpha, Phase, Rlc);
        Set(o, 1, BeamStrength, s.PulsarField ? 1 : 0, s.PulsarWind ? 1 : 0, np);
        // Oberfläche ≈ 10⁶ K (sichtbar: bläulich weiß), Kappen viel heißer; cos(Kappenradius) mit θ = asin(√(R/R_LC))
        {
            double cx = s.CamPos.X, cy = s.CamPos.Y, cz = s.CamPos.Z, cr = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            var (mx, my, mz) = MagAxis(Phase - Math.Max(cr - 0.2 * Rlc, 0) / Rlc);
            double c = cr > 0 ? Math.Abs((cx * mx + cy * my + cz * mz) / cr) : 0;
            CamFlash = Math.Min(1.5, BeamProfile(Math.Acos(Math.Min(c, 1))));
        }
        Set(o, 2, 1.0e6, 8.0 * (1 + 1.0 * CamFlash), 26.0 * (1 + 0.8 * CamFlash), Math.Cos(Math.Asin(Math.Sqrt(11.0 / 297.0))));
        Set(o, 3, 2 * Math.PI * 11.0 / (PeriodMs * 1e-3) / 299792.458, s.Time, Core, Cone);
        double days = s.Time * 0.12;
        for (int k = 0; k < np; k++)
        {
            var p = Planets[k];
            double th = p.Phase0 + 2 * Math.PI * days / p.Days;
            double r = p.A * (1 - p.Ecc * p.Ecc) / (1 + p.Ecc * Math.Cos(th));
            double x = r * Math.Cos(th), z = r * Math.Sin(th), y = r * Math.Sin(th - p.Node) * Math.Sin(p.Incl);
            // Strahlkegel am Ort des Planeten (verzögert um die Lichtlaufzeit)
            double lag = Math.Max(r - 0.2 * Rlc, 0) / Rlc;
            var (mx, my, mz) = MagAxis(Phase - lag);
            double c = Math.Abs((x * mx + y * my + z * mz) / Math.Sqrt(x * x + y * y + z * z));
            Flash[k] = BeamProfile(Math.Acos(Math.Min(c, 1)));
            Set(o, 4 + 2 * k, x, y, z, p.R);
            Pos[k] = new System.Numerics.Vector3((float)x, (float)y, (float)z);
            Set(o, 5 + 2 * k, p.Type, Flash[k], s.Time * 0.04 * (k + 1), p.Type == 0 ? 0 : 0.35);
        }
    }

    /// <summary>Wie viel langsamer als in Wirklichkeit sich der Pulsar bei fps Bildern pro Sekunde dreht.</summary>
    public static double SlowDown(double fps, double speed)
    {
        double revPerSec = SpinPerTime * speed * 0.12 * fps / (2 * Math.PI);
        return revPerSec > 1e-6 ? 1000.0 / PeriodMs / revPerSec : 0;
    }
}
