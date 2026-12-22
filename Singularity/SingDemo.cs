using System.Numerics;
using PrimSieb.MathLab;

namespace PrimSieb.Singularity;

/// <summary>
/// Der Test-Durchlauf (wie eine 3DMark-Szene): ein fester Kameraflug über 75 Sekunden in sechs Kapiteln.
/// Die Zeitachse ist fest – eine schnellere Grafikkarte zeigt dieselben Bilder, nur mehr davon pro Sekunde.
/// </summary>
public sealed class SingDemo
{
    public const double Length = 75;

    public sealed record Chapter(double Start, double End, string Title, string Caption);

    public static readonly Chapter[] Chapters =
    {
        new(0, 14, "Anflug", "Das Licht der Sterne wird um das Loch herumgebogen – der Himmel dahinter erscheint verzerrt und mehrfach."),
        new(14, 28, "Umlaufbahn", "Die Rückseite der Scheibe erscheint oben und unten über dem Schatten: Ihr Licht läuft um das Loch herum."),
        new(28, 40, "Durch die Scheibe", "Mitten durch das glühende Gas der Akkretionsscheibe – Tausende Grad heiß, fast mit Lichtgeschwindigkeit."),
        new(40, 54, "Kerr", "Das Loch beginnt zu rotieren und reißt den Raum mit: Der Schatten wird einseitig flach – wie bei Gargantua."),
        new(54, 66, "Eddington-Grenze", "Mehr Materie, als das Loch schlucken kann: Meteoriten schlagen ein, entlang der Drehachse zünden Jets."),
        new(66, 75, "Rückzug", "Ein Asteroidengürtel umkreist das Loch – jeder Brocken wird von den Raytracing-Kernen getroffen und beleuchtet."),
    };

    readonly MeteorField _met = new();
    double _lastT = -1;
    bool _shower;

    static double S(double t, double a, double b) { double x = Math.Clamp((t - a) / (b - a), 0, 1); return x * x * (3 - 2 * x); }
    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    public static Chapter ChapterAt(double t) => Chapters.LastOrDefault(c => t >= c.Start) ?? Chapters[0];

    /// <summary>Szene zur Zeit t (Sekunden seit Start). baseScene liefert Qualität und Nachbearbeitung.</summary>
    public SingScene At(double t, SingScene baseScene, SingRenderer r)
    {
        var s = baseScene.Clone();
        s.Time = 30 + t * 1.2;
        s.Jet = 0; s.Spin = 0; s.Fov = 55;
        double dist, yaw, pitch;
        if (t < 14)
        {
            double u = S(t, 0, 14);
            dist = Lerp(95, 34, u); yaw = Lerp(-0.6, 0.5, u); pitch = Lerp(0.42, 0.14, u);
            s.Fov = (float)Lerp(48, 55, u);
        }
        else if (t < 28)
        {
            double u = S(t, 14, 28);
            dist = Lerp(34, 21, u); yaw = Lerp(0.5, 1.9, u); pitch = Lerp(0.14, 0.035, u);
        }
        else if (t < 40)
        {
            // durch die Scheibe: von oben nach unten durch die Ebene, dabei näher heran
            double u = S(t, 28, 40);
            dist = Lerp(21, 15, Math.Sin(u * Math.PI)); yaw = Lerp(1.9, 3.1, u); pitch = Lerp(0.035, -0.22, u);
        }
        else if (t < 54)
        {
            double u = S(t, 40, 54);
            dist = Lerp(19, 30, u); yaw = Lerp(3.1, 3.6, u); pitch = Lerp(-0.22, 0.08, S(t, 40, 47));
            s.Spin = 0.99 * S(t, 41, 50);
            s.Fov = (float)Lerp(55, 42, S(t, 44, 54));
            s.Temperature = Lerp(baseScene.Temperature, 6500, S(t, 44, 54));
        }
        else if (t < 66)
        {
            double u = S(t, 54, 66);
            dist = Lerp(30, 58, u); yaw = Lerp(3.6, 4.4, u); pitch = Lerp(0.08, 0.5, u);
            s.Spin = 0.99; s.Fov = (float)Lerp(42, 50, u);
            s.Jet = 1.3 * S(t, 57, 62);
            s.Temperature = 6500 * (1 + 0.25 * S(t, 55, 60));
        }
        else
        {
            double u = S(t, 66, 75);
            dist = Lerp(58, 105, u); yaw = Lerp(4.4, 5.0, u); pitch = Lerp(0.5, 0.24, u);
            s.Spin = 0.99; s.Fov = 50; s.Jet = 1.3; s.Temperature = 8100;
        }
        s.Orbit(dist, yaw, pitch);
        // sanftes Schwanken wie eine Handkamera
        s.Roll = (float)(0.02 * Math.Sin(t * 0.37) + 0.012 * Math.Sin(t * 0.91));

        // Meteoritenschauer im Kapitel „Eddington-Grenze“
        if (!_shower && t >= 54.5) { _met.Shower(10, 30); _shower = true; }
        if (t < _lastT) { _met.Clear(); _shower = false; }
        double dt = _lastT < 0 ? 0 : Math.Clamp(t - _lastT, 0, 0.1);
        _lastT = t;
        double rin = SingScene.Isco(s.Spin);
        if (_met.Alive > 0) _met.Step(dt * 9, s.Time, rin);
        var (nm, nh) = _met.Fill(r.Meteors, r.Hot);
        r.MeteorCount = nm; r.HotCount = nh;
        return s;
    }
}
