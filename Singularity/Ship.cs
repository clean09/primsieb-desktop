using System.Numerics;

namespace PrimSieb.Singularity;

/// <summary>
/// Raumschiff nach dem Vorbild der „Endurance“ aus Interstellar: zwölf Module im Ring um eine Nabe, der Ring dreht sich
/// (künstliche Schwerkraft). Es umkreist das Loch auf einer leicht geneigten Kepler-Bahn – zum Größenvergleich: Selbst
/// stark vergrößert (Ringdurchmesser 0,25 r_s) ist es winzig gegen das Loch. In Wahrheit wäre es bei einem Loch wie
/// Gargantua (r_s ≈ 3 · 10⁸ km) noch einmal milliardenfach kleiner.
/// </summary>
public static class Ship
{
    public const double OrbitR = 13, Incl = 0.22, RingR = 0.12;
    public const int Modules = 12;

    public readonly record struct State(Vector3 Pos, Vector3 Fwd, Vector3 Up, Vector3 Right, double Spin);

    /// <summary>Lage zur Szenenzeit t (Zeit wie die Scheibe: Kepler-Winkelgeschwindigkeit × 2t).</summary>
    public static State At(double t)
    {
        double om = Math.Sqrt(0.5) / Math.Pow(OrbitR, 1.5);
        double a = om * t * 2 + 1.0;
        // Bahnebene um Incl gegen die Scheibe gekippt (um die x-Achse)
        Vector3 Rot(double x, double y, double z) => new((float)x, (float)(y * Math.Cos(Incl) - z * Math.Sin(Incl)), (float)(y * Math.Sin(Incl) + z * Math.Cos(Incl)));
        var pos = Rot(OrbitR * Math.Cos(a), 0, OrbitR * Math.Sin(a));
        var vel = Vector3.Normalize(Rot(-Math.Sin(a), 0, Math.Cos(a)));
        var n = Vector3.Normalize(Rot(0, 1, 0));
        // die Ringachse zeigt in Flugrichtung; „oben“ = Normale der Bahn
        var right = Vector3.Normalize(Vector3.Cross(vel, n));
        return new State(pos, vel, n, right, t * 0.6);
    }

    /// <summary>Daten für den Shader: (Mitte, Hüllradius), (Flugrichtung, Ringradius), (oben, Drehwinkel), (rechts, Module).</summary>
    public static void Fill(float[] o, double t)
    {
        var s = At(t);
        void Set(int i, Vector3 v, double w) { o[4 * i] = v.X; o[4 * i + 1] = v.Y; o[4 * i + 2] = v.Z; o[4 * i + 3] = (float)w; }
        Set(0, s.Pos, RingR * 1.6);
        Set(1, s.Fwd, RingR);
        Set(2, s.Up, s.Spin);
        Set(3, s.Right, Modules);
    }
}
