namespace PrimSieb.StarLife;

/// <summary>Photonen eines Sterns (Schwarzkörper) für die Ionisation von Nebeln.</summary>
public static class NebPhysics
{
    /// Anteil der Photonen eines Schwarzkörpers der Temperatur T (Kelvin) mit Energie über E (eV).
    /// x0 = E * 11604.5 / T. Formel: F = S / 2.4041138, mit S = Summe über k = 1..30 von exp(-k*x0) * (x0*x0/k + 2*x0/(k*k) + 2/(k*k*k)).
    /// Bei T <= 0 oder x0 > 700: 0 zurückgeben. Ergebnis auf [0,1] klemmen.
    public static double PhotonFractionAbove(double T, double eV)
    {
        if (T <= 0) return 0;

        double x0 = (eV * 11604.5) / T;
        if (x0 > 700) return 0;

        double S = 0;
        for (int k = 1; k <= 30; k++)
        {
            double term = Math.Exp(-k * x0) * (Math.Pow(x0, 2) / k + (2 * x0) / (k * k) + 2.0 / (k * k * k));
            S += term;
        }

        double F = S / 2.4041138;

        if (F < 0) return 0;
        if (F > 1) return 1;
        return F;
    }

    /// Anteil, der Wasserstoff ionisieren kann (13,6 eV).
    public static double HydrogenIonizing(double T) => PhotonFractionAbove(T, 13.6);

    /// Anteil, der O+ zu O++ ionisieren kann (35,1 eV) – Voraussetzung für die O-III-Linie.
    public static double OxygenIII(double T) => PhotonFractionAbove(T, 35.1);

    /// Photonen pro Sekunde, die Wasserstoff ionisieren: Q = L * 3.828e26 / (2.701 * 1.380649e-23 * T) * HydrogenIonizing(T).
    /// L in Sonnenleuchtkräften, T in Kelvin. Bei T <= 0: 0.
    public static double IonizingPhotonRate(double L, double T)
    {
        if (T <= 0) return 0;

        double Q = (L * 3.828e26) / (2.701 * 1.380649e-23 * T) * HydrogenIonizing(T);
        return Q;
    }
}
