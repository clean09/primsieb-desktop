using System.Numerics;

namespace PrimSieb.Singularity;

/// <summary>Alles, was ein einzelnes Bild der Singularität beschreibt: Kamera, Physik, Qualität, Nachbearbeitung.</summary>
public sealed class SingScene
{
    // ---------------------------------------------------------------- Kamera (Einheiten: r_s)
    public Vector3 CamPos = new(20, 4.5f, 18), CamTarget = Vector3.Zero;
    public float Roll, Fov = 55;
    /// <summary>Oben der Kamera (Standard: Weltachse y; Sonnensystem auf einer Oberfläche: Ortsvertikale).</summary>
    public Vector3 Up = Vector3.UnitY;

    // ---------------------------------------------------------------- Physik
    /// <summary>Zeit der Scheibe (Umlauf, Jets, Brocken).</summary>
    public double Time;
    /// <summary>Spin a/M (0 = Schwarzschild, bis 0,999).</summary>
    public double Spin;
    public double Temperature = 6200, Exposure = 0.85, Glow = 1.0, Density = 1.0;
    /// <summary>Helligkeit der relativistischen Jets (0 = aus).</summary>
    public double Jet;
    public bool Doppler = true, Disk = true, Stars = true, Belt = true, Particles = true;
    /// <summary>Außenrand der Scheibe in r_s (wächst, wenn ein Stern gefressen wird).</summary>
    public double DiskOuter = 18;
    /// <summary>Dicke der Scheibe (1 = normal, kleiner = dünner wie im Film Interstellar).</summary>
    public double DiskThick = 1;
    /// <summary>Gravitationsgitter („Gummituch“) unter der Szene einblenden.</summary>
    public bool Grid;
    /// <summary>Gasströmung (2D-Hydrodynamik) statt Teilchen-Scheibe.</summary>
    public bool Hydro = true;
    /// <summary>Auflösung der Gasströmung: 0 = normal (192 × 384), 1 = hoch (288 × 576), 2 = sehr hoch (384 × 768).</summary>
    public int HydroLevel;
    /// <summary>Ständiger Gaszufluss von außen (Schwarzes Loch).</summary>
    public bool HydroFeed = true;
    /// <summary>Partikel nicht weiterbewegen (Standbilder, Trainingsdaten).</summary>
    public bool FreezeParticles;

    // ---------------------------------------------------------------- Szene
    /// <summary>0 = Schwarzes Loch, 1 = Loch frisst einen Riesenstern (<see cref="GiantStar"/>), 2 = Pulsar Lich (<see cref="Pulsar"/>).</summary>
    public int Mode;
    public const int ModeHole = 0, ModeGiant = 1, ModePulsar = 2, ModeLife = 3, ModeSolar = 4;
    /// <summary>Riesenstern: 0 = roter, 1 = blauer Überriese.</summary>
    public int GiantKind;
    /// <summary>Pulsar: Drehtempo der Zeitlupe, Feldlinien, Wind, Planeten.</summary>
    public double PulsarSpeed = 1;
    public bool PulsarField = true, PulsarWind = true, PulsarPlanets = true;
    /// <summary>Pulsar: Blickziel (0 = Neutronenstern, 1…3 = Planet Draugr, Poltergeist, Phobetor).</summary>
    public int Focus;
    /// <summary>Raumschiff zum Größenvergleich; Kamera: 0 = frei, 1 = hinter dem Schiff, 2 = im Cockpit.</summary>
    public bool Ship;
    public int ShipCam;

    /// <summary>Kamera-Grenzen und Startansicht je Szene (Abstand, Gier-, Nickwinkel, Bildwinkel).</summary>
    public static (double min, double max, double dist, double yaw, double pitch, double fov) ModeView(int mode) => mode switch
    {
        ModeGiant => (2.2, 600, 175, 2.35, 0.22, 55),
        ModePulsar => (5, 750, 55, 0.6, 0.22, 55),
        ModeLife => (5, 400, 45, 0.6, 0.2, 50),
        _ => (2.2, 150, 28, 0.6, 0.16, 55),
    };

    // ---------------------------------------------------------------- Qualität
    public int MaxSteps = 900;
    /// <summary>0 = schnell, 1 = normal, 2 = hoch (Stützstellen und Rauschoktaven in der Scheibe).</summary>
    public int Quality = 1;
    /// <summary>Strahlen pro Pixel (in interner Auflösung).</summary>
    public int Samples = 2;
    /// <summary>Volllast: Strahlen pro Pixel werden so geregelt, dass jedes Bild <see cref="TargetFrame"/> GPU-Zeit braucht.</summary>
    public bool FullLoad;
    public double TargetFrame = 1 / 30.0;
    /// <summary>Gewicht des neuen Bildes beim zeitlichen Mitteln (1 = kein Mitteln, 1/n = Standbild verfeinern).</summary>
    public float Accumulate = 1f;
    /// <summary>Zeitliche Glättung: Gewicht des neuen Bildes im laufenden Mittel (1 = aus). Nur bei ruhender Kamera sinnvoll.</summary>
    public float Temporal = 1f;
    public bool Smooth = true;
    /// <summary>Standbild verfeinern (Zeit anhalten, alle Bilder mitteln) – wertet die Programmseite aus.</summary>
    public bool Refine;

    // ---------------------------------------------------------------- Nachbearbeitung („Kamera-Look“)
    public double Bloom = 0.8, BloomThreshold = 1.6, Flare = 0.5, Streak = 0.5, Grain = 0.02, Vignette = 0.3, Chroma = 0.4;
    /// <summary>Hochskalieren mit dem neuronalen Netz (XMX/Tensor-Kerne) statt bikubisch.</summary>
    public bool Neural = true;

    public SingScene Clone() => (SingScene)MemberwiseClone();

    /// <summary>Kamera auf einer Kugel um das Loch (wie im alten Renderer: Abstand, Gier-, Nickwinkel).</summary>
    public void Orbit(double distance, double yaw, double pitch) => Orbit(distance, yaw, pitch, Vector3.Zero);

    /// <summary>Kamera auf einer Kugel um einen beliebigen Mittelpunkt (z. B. einen Planeten).</summary>
    public void Orbit(double distance, double yaw, double pitch, Vector3 center)
    {
        double cp = Math.Cos(pitch), sp = Math.Sin(pitch);
        CamPos = center + new Vector3((float)(distance * cp * Math.Cos(yaw)), (float)(distance * sp), (float)(distance * cp * Math.Sin(yaw)));
        CamTarget = center;
        Roll = 0;
    }

    /// <summary>Mittelpunkt der Kamerabahn zur Zeit time (Pulsar mit Planet als Blickziel, sonst der Ursprung).</summary>
    public Vector3 FocusCenter(double time) =>
        Mode == ModePulsar && Focus > 0 && PulsarPlanets ? Pulsar.PlanetAt(Focus - 1, time) : Vector3.Zero;

    public (Vector3 f, Vector3 r, Vector3 u) Basis()
    {
        var f = Vector3.Normalize(CamTarget - CamPos);
        var r = Vector3.Normalize(Vector3.Cross(f, Up));
        if (float.IsNaN(r.X)) r = Vector3.UnitX;
        var u = Vector3.Cross(r, f);
        if (Roll != 0)
        {
            float c = MathF.Cos(Roll), s = MathF.Sin(Roll);
            (r, u) = (r * c + u * s, u * c - r * s);
        }
        return (f, r, u);
    }

    /// <summary>Innerste stabile Kreisbahn (prograde) nach Bardeen–Press–Teukolsky, in r_s (M = 0,5).</summary>
    public static double Isco(double chi)
    {
        if (chi < 1e-4) return 3.0;
        double z1 = 1 + Math.Cbrt(1 - chi * chi) * (Math.Cbrt(1 + chi) + Math.Cbrt(1 - chi));
        double z2 = Math.Sqrt(3 * chi * chi + z1 * z1);
        return 0.5 * (3 + z2 - Math.Sqrt((3 - z1) * (3 + z1 + 2 * z2)));
    }

    /// <summary>Kritischer Stoßparameter für Photonen in der Äquatorebene (M = 0,5): prograd bzw. retrograd.</summary>
    public static (double pro, double retro) CriticalB(double chi)
    {
        double M = 0.5, a = chi * M;
        return (-a + 6 * M * Math.Cos(Math.Acos(-a / M) / 3), a + 6 * M * Math.Cos(Math.Acos(a / M) / 3));
    }
}
