using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrimSieb.Singularity;

namespace PrimSieb.StarLife;

/// <summary>Kamera der 3D-Ansicht (Kugel um den Stern).</summary>
public sealed class LifeCam
{
    public double Yaw = 0.35, Pitch = 0.18, Zoom = 1;
    public bool Auto = true;
}

/// <summary>Was unter dem Mauszeiger liegt (für die Info-Einblendung).</summary>
public readonly record struct LifePick(string Title, string Text);

/// <summary>
/// Übersetzt den Zustand des Sternmodells in eine Szene für den Raytracer (Modus „Sternenleben“, gerade Lichtstrahlen).
/// Maßstab: Szenenradius = 6 · (R / R_Hauptreihe)^0,55 – gestaucht, aber monoton: Riesen werden sichtbar größer, weiße
/// Zwerge und Neutronensterne winzig. Die Kamera bleibt stehen und weicht nur zurück, wenn ein Objekt nicht mehr ins
/// Bild passt (bei kompakten Überresten fährt sie langsam heran). Übergänge verwandeln das Objekt: der Nebel beginnt an
/// der Oberfläche des Riesen, die Supernova an der des Überriesen, der Rest der Explosion verblasst um den Neutronenstern.
/// </summary>
public static class LifeScene
{
    public const double Base = 6;

    /// <summary>Echter Maßstab: Radien und Abstände linear (ein Überriese ist wirklich 1000× größer als die Sonne); sonst gestaucht (R^0,55).</summary>
    public static bool TrueScale;
    /// <summary>Planetenbahnen des Sonnensystems einblenden; ihre Radien in Szeneneinheiten (für die Beschriftung).</summary>
    public static bool Orbits = true;
    public static readonly string[] OrbitNames = { "Merkur", "Venus", "Erde", "Mars", "Jupiter", "Saturn", "Neptun" };
    public static readonly double[] OrbitAU = { 0.387, 0.723, 1.0, 1.524, 5.203, 9.537, 30.07 };
    public static readonly double[] OrbitScene = new double[7];
    public static double OrbitAlpha;

    public static double SceneR(StellarModel m, double R)
    {
        double rref = Math.Max(StellarModel.RZams(Math.Max(m.M0, 0.08), m.Z), 0.05);
        return TrueScale ? Base * Math.Max(R, 1e-9) / rref : Base * Math.Pow(Math.Max(R, 1e-9) / rref, 0.55);
    }

    static void Set(float[] o, int i, double x, double y, double z, double w)
    { o[4 * i] = (float)x; o[4 * i + 1] = (float)y; o[4 * i + 2] = (float)z; o[4 * i + 3] = (float)w; }

    /// <summary>Fest im Raum liegende Schnittebene (Normale) – man kann um den aufgeschnittenen Stern herumgehen.</summary>
    public static readonly Vector3 CutNormal = Vector3.Normalize(new Vector3(1, 0, 0.35f));

    /// <summary>Szene füllen; liefert den gewünschten Kameraabstand und den Sternradius in Szenen-Einheiten.</summary>
    public static (double camDist, double rs) Apply(SingRenderer r, SingScene s, StellarModel m, StarState st, bool cut, double time)
    {
        var seg = m.Segs[st.Seg];
        var o = r.Life;
        Array.Clear(o);
        double f = st.Prog;
        s.Mode = SingScene.ModeLife; s.Disk = false; s.Hydro = false; s.Particles = false; s.Belt = false; s.Jet = 0; s.Ship = false; s.Grid = false;
        s.Doppler = false; s.Spin = 0; s.Exposure = 1.0; s.Time = time;
        r.LifeVolumeOn = false; r.LifeBox = 46; r.NebOn = false; r.NebErodeTarget = 0; Shake = 0;
        double R = SceneR(m, st.R);
        int kind = 0;
        double cs = Math.Clamp(6.5 * Math.Pow(Math.Max(st.R, 1e-3), -0.25), 2.6, 9);
        // Oberflächenaktivität aus dem Zustand, mit weichen Übergängen (keine Sprünge, wenn der Stern wächst oder heißer wird):
        // sonnenartige Flecken/Fackeln, aktive rote Zwerge, ausgedehnte Riesen, heiße Sterne mit Wind statt Protuberanzen
        static double Lp(double a, double b, double t) => a + (b - a) * t;
        double wSun = Smooth.Step(3300, 3500, st.T) * (1 - Smooth.Step(7300, 7700, st.T)) * (1 - Smooth.Step(5, 7, st.R));
        double wDwarf = (1 - Smooth.Step(0.5, 0.7, st.R)) * (1 - Smooth.Step(4000, 4400, st.T));
        double wGiant = Smooth.Step(25, 35, st.R), wHot = Smooth.Step(13000, 17000, st.T);
        double spots = wSun, prom = Lp(0.6, 1, wSun), flare = Lp(0.3 * wSun, 1, wDwarf), field = 0;   // Flares nur bei aktiven, kühlen Zwergsternen
        prom = Lp(prom, 1.2, wDwarf);
        double corona = Lp(0.1, 0.25, wGiant), coronaH = Lp(0.06, 0.1, wGiant); prom = Lp(prom, 0, wGiant);   // Protuberanzen nur bei sonnenartigen Sternen
        corona = Lp(corona, 0.3, wHot); coronaH = Lp(coronaH, 0.15, wHot); prom = Lp(prom, 0, wHot);
        double flash = 0, flashR = 1, flashT = 12000, beam = 0;
        int scheme = 0; double emis = 0, absb = 0;
        double cam = Math.Max(30, R * 2.7);

        // Zustand am Ende der vorigen Phase (für Übergänge)
        double Rprev = st.Seg > 0 ? SceneR(m, m.At(st.Seg - 1e-4).R) : R;
        var prevLook = st.Seg > 0 ? m.Segs[st.Seg - 1].Look : seg.Look;

        switch (seg.Look)
        {
            case Look.Cloud:
                R = 0; cam = 230; prom = 0; corona = 0;
                Cloud(r, o, m, 75, f, 0);
                break;
            case Look.Proto:
            {
                kind = 4; corona = 0.35; coronaH = 0.25; prom = 0;
                // Protostern im Zentrum der verdichteten Wolke: Scheibe, Jets, die Wolke wird von innen ausgehöhlt
                double rw = Math.Max(45, 4 * R);
                cam = Math.Max(cam, rw * 2.4);
                Cloud(r, o, m, rw, f, Math.Clamp(1.3 - 0.6 * f, 0.4, 1));
                break;
            }
            case Look.Nebula:
            {
                // Die Hülle des Riesen wird abgestoßen: der Nebel beginnt an seiner Oberfläche und dehnt sich aus, darin
                // schrumpft der freigelegte heiße Kern
                double rn = Rprev * (1 + 0.15 * f) + (Math.Max(120, Rprev * 5) - Rprev) * Math.Pow(f, 0.7);
                double core = SceneR(m, Math.Max(st.R, 0.02));
                R = core + (Rprev - core) * Math.Pow(1 - Math.Clamp(f / 0.2, 0, 1), 2);
                kind = f < 0.2 ? 0 : 1;
                PlanetaryNebula(r, o, m, st, rn, Rprev * 1.15, Math.Clamp(f * 6, 0, 1));
                corona = 0.05; prom = 0;
                cam = Math.Max(rn * 2.8, LastBox * 1.9);
                break;
            }
            case Look.Supernova:
            case Look.Nothing:
            {
                double ff = seg.Look == Look.Nothing ? 1 : f;
                double r0 = Math.Max(Rprev, 6), rmax = Math.Max(150, r0 * 5);
                double rs = r0 + (rmax - r0) * Math.Pow(ff, 0.6);
                R = 0; cam = rs * 2.7;
                bool live = seg.Look == Look.Supernova;
                double lc = live ? LightCurve(m.SnType, ff) : 0;
                // Schockausbruch: ganz am Anfang ein greller, kurzer Blitz, danach die Lichtkurve (Zerfall von Ni-56 → Co-56 → Fe-56)
                double breakout = live ? Math.Exp(-ff / 0.006) : 0;
                flash = 18 * Math.Pow(lc, 1.6) + 30 * breakout;                     // Maximum grell, im Plateau sieht man die Trümmer
                flashR = r0 * 0.6 + rs * 0.25; flashT = 6000 + 24000 * Math.Exp(-ff * 8) + 20000 * breakout;
                // Trümmer erst als heißer Feuerball (Photosphäre kühlt ab), die Linienemission des Überrests setzt später ein
                Remnant(r, o, m, st.Seg, rs, ff, seg.Look == Look.Nothing ? 0.6 : Smooth.Step(0.08, 0.45, ff));
                cam = Math.Max(cam, LastBox * 1.8);                              // Durchbrüche mit ins Bild
                if (live)
                {
                    double tDeb = 5000 + 25000 * Math.Exp(-ff * 6);
                    Set(o, 28, rs * (1.06 + 0.04 * ff), 1.6 * Math.Exp(-ff * 2.5) + 0.06, tDeb, 0.12 * lc / Math.Max(rs / 70, 0.3));
                    // Bloom und Augen-Anpassung folgen der Helligkeit, die Kamera bebt beim Ausbruch
                    s.Bloom *= 1 + 1.6 * lc + 2 * breakout; s.Flare *= 1 + 2 * lc; s.Exposure = 1 / (1 + 0.5 * lc + 1.5 * breakout);
                    Shake = Math.Max(Shake, 1.2 * Math.Exp(-ff / 0.04) + 0.15 * lc);
                }
                break;
            }
            case Look.Collapse:
                flash = f > 0.85 ? (f - 0.85) / 0.15 * 6 : 0; flashR = R * 0.4; flashT = 20000;
                R *= 1 - 0.04 * f;
                Shake = Smooth.Step(0.6, 1, f) * 0.35;                         // Grollen: der Kern stürzt ein
                // Kollaps zum Schwarzen Loch ohne echte Explosion: zwei Jets brechen durch die Hülle, kaum Auswurf
                if (m.Remnant.Contains("Schwarzes Loch") && !m.Segs.Any(x => x.Look == Look.Supernova) && f > 0.4)
                {
                    double rj = Math.Max(R * 4, 60);
                    Jets(r, o, m, rj, (f - 0.4) / 0.6);
                    cam = Math.Max(cam, rj * 2.2);
                }
                break;
            case Look.Flash:
                flash = Math.Exp(-Math.Pow((f - 0.3) / 0.12, 2)) * (cut ? 30 : 4); flashR = R * 0.18; flashT = 30000;
                break;
            case Look.WhiteDwarf: kind = 1; corona = 0.05; flare = 0; spots = 0; prom = 0; break;
            case Look.NeutronStar: case Look.Magnetar:
                kind = 2; corona = 0.25; coronaH = 0.5; prom = 0; field = seg.Look == Look.Magnetar ? 1.6 : 0.7; beam = seg.Look == Look.Magnetar ? 0.6 : 1.4;
                break;
            case Look.BrownDwarf: kind = 3; corona = 0; flare = 0; spots = 0; prom = 0; break;
        }
        // kompakte Überreste: die Kamera fährt langsam heran, der Rest des Nebels bzw. der Explosion verblasst darum
        if (seg.Look is Look.WhiteDwarf or Look.NeutronStar or Look.Magnetar)
        {
            double near = Math.Max(R * 7, 0.02);
            double k = Math.Pow(Math.Clamp(f / 0.35, 0, 1), 0.5);
            double far = prevLook == Look.Nebula ? Math.Max(120, Rprev * 5) * 3.2 : prevLook is Look.Supernova ? Math.Max(150, Rprev * 5) * 3.2 : cam;
            cam = Math.Exp(Math.Log(far) + (Math.Log(near) - Math.Log(far)) * k);
            double fade = 1 - Math.Clamp(f / 0.3, 0, 1);
            if (fade > 0 && prevLook == Look.Nebula)
                PlanetaryNebula(r, o, m, st, Math.Max(120, Rprev * 5) * (1 + 0.1 * f), Math.Max(120, Rprev * 5) / 4.4, fade);
            else if (fade > 0 && prevLook is Look.Supernova)
                Remnant(r, o, m, st.Seg - 1, Math.Max(150, Math.Max(SceneR(m, m.At(st.Seg - 1.0001).R), 6) * 5) * (1 + 0.1 * f), 1, fade);
        }
        // Protostern → Hauptreihe: die Staubscheibe verschwindet am Anfang der Hauptreihe
        if (seg.Name == "Hauptreihe" && f < 0.04)
        {
            double rw = Math.Max(45, 4 * R), k = f / 0.04;
            Cloud(r, o, m, rw, 1, 0.4 * (1 - k), (1 - k));
            cam = Math.Max(cam, rw * 2.4 * (1 - k) + Math.Max(30, R * 2.7) * k);
        }
        // heiße, massereiche Sterne bliesen die Geburtswolke zu einer leuchtenden Blase aus (H-II-Region); Wolf-Rayet-Sterne
        // umgibt eine dünne, klumpige Windblase
        else if (seg.Look == Look.Star && seg.Group == 1 && st.T > 28000)
        {
            double rh = Math.Max(cam, 30) * 5.0;
            HiiRegion(r, o, m, st, rh, f);
            cam = Math.Max(cam, rh * 0.55);                                 // etwas zurück: der Stern vor seiner leuchtenden Höhlung
        }
        else if (seg.Look == Look.Star && seg.Group is 2 or 3 && st.T > 40000)
        {
            WrBubble(r, o, m, st, Math.Max(cam, 30) * 1.3);
            cam = Math.Max(cam, LastBox * 1.7);                               // die ganze Windblase im Bild
        }
        if (ShapeOverride > 0) cam = Override(r, o, m, st, cam, R, f);
        // Granulation aus der Physik: Zellgröße ∝ Druckskalenhöhe H_p ∝ T·R²/M, also Zellen rundum ∝ M/(T·R).
        // Sonne ≈ 4000 Granulen am Umfang, Beteigeuze ≈ 80, AGB-Stern ≈ 10 (wenige Riesenzellen wie auf ESO-Bildern von π¹ Gru).
        // Feiner als ≈ 6 Pixel je Zelle lässt sich nichts zeigen: dann gröber zeichnen, aber den Kontrast senken (die Oberfläche
        // wirkt aus der Ferne glatt). Heiße Sterne (> 8000 K) haben keine Konvektionszone an der Oberfläche → fast glatt.
        double xg = Math.Max(st.M, 0.05) / (st.T / StellarModel.TSun * Math.Max(st.R, 1e-3));
        double csPhys = 4000 * Math.Pow(xg, 1.15) / (2 * Math.PI);
        double pixR = Math.Max(R, 1e-3) / (Math.Max(cam, 1e-3) * Math.Tan(25 * Math.PI / 180)) * 0.5 * Math.Max(r.OutH, 360);
        double csMax = Math.Max(pixR / 6, 1.5);
        cs = Math.Clamp(Math.Min(csPhys, csMax), 1.2, 80);
        double gcon = Math.Clamp(Math.Sqrt(csMax / csPhys), 0.12, 1) * (0.12 + 0.88 * (1 - Smooth.Step(7000, 9500, st.T)));
        bool showCut = cut && st.Onion.Length > 0 && seg.Look is Look.Star or Look.Flash or Look.Collapse;
        // Pulsation (Mira/Cepheide): Radius schwingt (AGB bis ±20 %), groß = kühler, klein = heißer – Leuchtkraft folgt daraus
        double pr = st.Pulse > 0 ? st.Pulse * 0.8 * Math.Sin(time * 1.3) : 0;
        double Rp = R * (1 + pr), Tp = st.T * (1 - 0.6 * pr);
        bool starLike = seg.Look is Look.Star or Look.Flash or Look.Collapse;
        Set(o, 0, Rp, Tp, (int)seg.Look, f);
        Set(o, 1, time, cs, 0, showCut ? 1 : 0);
        // Sternwind aus dem Massenverlust: kühle Riesen nach Reimers (η = 0,5; AGB am Ende als Superwind), heiße Sterne
        // linienbeschleunigt (∝ L^1,5, stark von der Metallizität abhängig), Wolf-Rayet-Sterne ≈ 10⁻⁵ M☉/Jahr
        if (starLike && R > 0)
        {
            double cool = 1 - Smooth.Step(5500, 7500, st.T);
            double mdotCool = 2e-13 * st.L * st.R / Math.Max(st.M, 0.05) * (1 + 8 * st.Pulse / 0.25 * f);
            double mdotHot = 1e-6 * Math.Pow(st.L / 1e5, 1.5) * Math.Pow(m.Z / 0.014, 0.85);
            bool wr = st.T > 40000 && seg.Group is 2 or 3;
            if (wr) mdotHot = Math.Max(mdotHot, 1e-5 * Math.Pow(m.Z / 0.014, 0.5));
            double mdot = (cool * mdotCool + (1 - cool) * mdotHot) * Math.Max(m.Wind, 0.05);
            double ws = Math.Clamp((Math.Log10(Math.Max(mdot, 1e-20)) + 8.5) / 3.5, 0, 1.2);
            ws *= cool + (1 - cool) * (wr ? 1.0 : 0.35);                 // dünne Winde heißer Sterne sieht man im Licht kaum
            Set(o, 16, ws, cool > 0.5 ? 0.06 : 0.25, 1 - cool, wr ? 2.6 : cool > 0.5 ? 4.5 : 3.0);
        }
        // Begleitstern auf seiner Bahn (Abstand im gleichen logarithmischen Maßstab wie der Stern, höchstens 140 Einheiten)
        if (m.CompM > 0 && seg.Look is not (Look.Cloud or Look.Proto or Look.BlackHole))
        {
            double rcPhys = StellarModel.RZams(m.CompM, m.Z), tc = StellarModel.Teff(StellarModel.LZams(m.CompM, m.Z), rcPhys);
            double rc = SceneR(m, rcPhys);
            double dist = Math.Max(Math.Min(SceneR(m, m.Sep * 215), 140), Rp * 1.08 + rc * 1.5);
            double phi = time * 0.08;
            // Massenstrom, solange der Stern seine Roche-Grenze füllt
            double stream = double.IsFinite(m.RocheR) ? Smooth.Step(0.85, 0.98, st.R / m.RocheR) : 0;
            if (seg.Name == "Massenübertragung") stream = Math.Max(stream, 1 - Smooth.Step(0.6, 1, f));
            if (!starLike) stream = 0;
            Set(o, 17, dist * Math.Cos(phi), 0, dist * Math.Sin(phi), rc);
            Set(o, 18, tc, 2.4 * 1.1, stream, stream > 0 ? Math.Min(rc * 4, (dist - Rp) * 0.45) : 0);
        }
        Set(o, 2, st.Onion.Length, 2.4, time * 0.05, kind);
        for (int i = 0; i < Math.Min(8, st.Onion.Length); i++)
        {
            var sh = st.Onion[i];
            var c = SL.ElColor[(int)sh.Main];
            double fr = ShellR(st.Onion, i);
            Set(o, 3 + i, sh.Burning ? -fr : fr, c.R / 255.0, c.G / 255.0, c.B / 255.0);
        }
        Set(o, 11, CutNormal.X, CutNormal.Y, CutNormal.Z, gcon);
        // Planetenbahnen (gleicher Maßstab wie der Stern): bei Sternen und Nebeln, nicht in der Wolke
        OrbitAlpha = Orbits && seg.Look is not (Look.Cloud or Look.Proto or Look.BlackHole) ? 1 : 0;
        for (int i = 0; i < 7; i++) OrbitScene[i] = SceneR(m, OrbitAU[i] * 215.03);
        Set(o, 78, OrbitScene[0], OrbitScene[1], OrbitScene[2], OrbitScene[3]);
        Set(o, 79, OrbitScene[4], OrbitScene[5], OrbitScene[6], OrbitAlpha);
        r.LifeEscape = OrbitAlpha > 0 ? OrbitScene[6] * 1.05 : 0;
        Set(o, 12, corona, coronaH, flare, spots);
        Set(o, 13, flash, flashR, flashT, prom);
        Set(o, 14, beam, 0.45, time * 6, field);
        Set(o, 15, emis, absb, scheme, seg.Look == Look.Cloud ? (m.M0 * 7.3) % 1 : 0.12);
        r.LifeProg = (float)f;
        return (cam, R);
    }

    // ------------------------------------------------------------------------------------------------ Nebel-Engine
    /// <summary>Reproduzierbare Zufallszahl 0…1 aus dem Seed des Sterns (k = welche Eigenschaft).</summary>
    static double Rnd(int seed, int k)
    {
        uint h = (uint)seed * 0x9E3779B9u ^ (uint)k * 0x85EBCA6Bu;
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return (h & 0xFFFFFF) / 16777216.0;
    }

    /// <summary>Zufällige Richtung (gleichverteilt auf der Kugel).</summary>
    static Vector3 RndDir(int seed, int k)
    {
        double ph = 2 * Math.PI * Rnd(seed, k), cz = 2 * Rnd(seed, k + 1) - 1, sz = Math.Sqrt(1 - cz * cz);
        return new Vector3((float)(sz * Math.Cos(ph)), (float)cz, (float)(sz * Math.Sin(ph)));
    }

    static void Neb(SingRenderer r, float[] o, int shape, double R, double age, double th, double el, double bip, double seed, double asym, double fil, double turb,
                    double sq, double tStar, double gain, double dust, double pwn, double shock, double o3, double waist,
                    Vector3 axis, double halo, double hRich, double oRich, Vector3 light = default, double cavity = 0, double variant = 0, double proto = 0, double reflect = 0, double eta = 0, double erodeFloor = 0.03, double ext = 1.45)
    {
        r.NebOn = true; r.LifeVolumeOn = false;
        // echter Maßstab: Staub ist je Länge angegeben – auf die gestauchte Größe umrechnen, sonst schluckt ein 10× größerer
        // Nebel 10× mehr Licht (ein planetarischer Nebel wurde zur schwarzen Kugel)
        if (TrueScale && R > Base) dust *= Base * Math.Pow(R / Base, 0.55) / R;
        // größere Nebel sind nicht undurchsichtiger: gleiche Masse auf größerem Raum → Staubsäule ∝ 1/R (Wolke und H-II
        // beziehen ihren Staub schon selbst auf die Größe)
        double rc = TrueScale && R > Base ? Base * Math.Pow(R / Base, 0.55) : R;
        if (shape is not (3 or 4)) dust *= Math.Min(1, 100 / Math.Max(rc, 1));
        Set(o, 15, 0, 0, 0, 0);                                            // alte Volumen-Schemata aus
        Set(o, 19, 1, shape, R * ext, age);
        LastBox = R * ext;
        Set(o, 20, R, th, el, bip);
        Set(o, 21, seed, asym, fil, turb);
        Set(o, 22, sq, tStar, gain, dust);
        Set(o, 23, pwn, shock, o3, waist);
        Set(o, 24, axis.X, axis.Y, axis.Z, halo);
        Set(o, 25, hRich, oRich, variant, proto);
        Set(o, 26, light.X, light.Y, light.Z, cavity);
        // Fließen: Weg je Flow-Map-Periode in Zellen, nach Form (Ausströmen schneller, Wolken ruhiger)
        double flow = Flow ? shape switch { 1 => 5, 2 => 6, 5 => 5, 6 => 9, 7 => 5, _ => 3.5 } : 0;
        Set(o, 27, reflect, eta, erodeFloor, flow);
        Set(o, 29, Palette, 0, Massive, 0);
    }

    /// <summary>
    /// Planetarischer Nebel aus der Vorgeschichte: Ionisation vom Zentralstern (Photonen über 13,6 eV, O III erst bei
    /// heißem Kern), Staub ∝ Metallizität, Halo ∝ abgestoßener Masse, bipolar bei Begleiter/Rotation (Achse ⟂ Bahnebene),
    /// Streckung durch Rotation. Zufällig (Seed): Neigung eines Einzelsterns, Asymmetrie, Klumpen, Filamente, Taille.
    /// </summary>
    static void PlanetaryNebula(SingRenderer r, float[] o, StellarModel m, StarState st, double rn, double rn0, double bright)
    {
        int sd = m.Seed;
        // die Schale verdünnt sich beim Ausdehnen (n ∝ R⁻³) → Rekombinationen ∝ R⁻³: alte Nebel bleiben ionisiert, obwohl der Stern verblasst
        double q = NebPhysics.IonizingPhotonRate(st.L, st.T), qf = Math.Clamp(q / 3e47, 0.02, 30);
        double th = 0.08 + 0.05 * Rnd(sd, 1), hi = NebPhysics.HydrogenIonizing(st.T), grow = Math.Max(rn / Math.Max(rn0, 1e-3), 1);
        // Anteil der Photonen, die O⁺ zu O⁺⁺ ionisieren (Budget der O-III-Zone relativ zum Wasserstoff)
        double o3 = hi > 1e-6 ? Math.Clamp(NebPhysics.OxygenIII(st.T) / hi * 0.7, 0, 0.55) : 0;
        double bip = m.Bipolar ? 0.7 + 0.25 * Rnd(sd, 2) : m.M0 > 2.5 ? 0.3 + 0.3 * Rnd(sd, 2) : 0.05 + 0.2 * Rnd(sd, 2);
        // Form-Variante: mit Begleiter oder schneller Rotation Schmetterling / multipolar / S-Jets, sonst frei, Ring oder S-Jets
        double rv = Rnd(sd, 12);
        int variant = m.Bipolar ? (rv < 0.45 ? 2 : rv < 0.75 ? 3 : 4) : (rv < 0.25 ? 1 : rv < 0.45 ? 4 : 0);
        if (variant is 2 or 3) bip = 1;
        double el = 1.05 + 0.3 * Rnd(sd, 3) + 0.6 * m.Rot;
        double dust = Math.Clamp(Math.Pow(m.Z / 0.014, 0.7), 0.05, 2.5);
        double halo = Math.Clamp(Math.Max(m.M0 - m.RemnantMass, 0.05) / 2.0, 0.25, 1.6);
        // Achse: senkrecht zur Bahnebene des Begleiters (dessen Bahn liegt in x-z), sonst zufällig geneigt
        var axis = m.CompM > 0 ? Vector3.Normalize(new Vector3(0, 1, 0) + 0.15f * RndDir(sd, 10)) : RndDir(sd, 10);
        Neb(r, o, 1, rn, st.Prog, th, el, bip, Rnd(sd, 4), 0.2 + 0.6 * Rnd(sd, 5), 0.5 + 0.5 * Rnd(sd, 6), 0.3 + 0.5 * Rnd(sd, 7),
            rn * rn * rn * th * qf * 1.2 * grow * grow * grow, Math.Max(st.T, 3000), 0.5 * bright / Math.Max(rn, 20) * Math.Pow(grow, -1.5),
            dust, 0, 0.3, o3, 0.2 + 0.15 * Rnd(sd, 8), axis, halo * 1.6, 1, 1, default, 0, variant, 0, 0, 0, 0.03, PnExtent(variant));
    }

    /// <summary>Halbe Würfelkante eines planetarischen Nebels in Radien: lange Flügel und Jets brauchen Platz.</summary>
    static double PnExtent(int variant) => variant switch { 2 => 3.3, 3 => 2.5, 4 => 3.0, _ => 1.9 };

    /// <summary>
    /// Supernova-Überrest (stoßangeregt). Farben nach Typ: II-P wasserstoffreich (Hα), IIb/Ib/Ic zunehmend sauerstoffreich
    /// (O III, wie Cas A), Ia ohne Wasserstoff, rund und ohne Pulsar (wie Tycho/Kepler), Elektroneneinfang schwach mit
    /// kräftigem Pulsarwindnebel (Krebsnebel). Zufällig: Richtung und Stärke der Asymmetrie, Filamente.
    /// </summary>
    static void Remnant(SingRenderer r, float[] o, StellarModel m, int snSeg, double rs, double age, double bright)
    {
        int sd = m.Seed;
        var next = snSeg + 1 < m.Segs.Count ? m.Segs[snSeg + 1].Look : Look.Nothing;
        string t = m.SnType;
        double pwn = next is Look.NeutronStar ? (t == "ECSN" ? 1.3 : 0.7 + 0.3 * Rnd(sd, 21)) : next is Look.Magnetar ? 0.5 : 0;
        (double h, double ox) = t switch
        {
            "II-P" or "II-pec" or "ECSN" => (1.0, 0.45), "IIb" => (0.5, 0.8), "Ib" => (0.15, 0.95), "Ic" => (0.08, 1.0), "Ia" => (0.1, 0.4), "PISN" => (0.3, 1.0), _ => (0.8, 0.6),
        };
        bool ia = t == "Ia";
        if (t == "PISN")
        {
            // Paarinstabilität: riesige, dicke Schale, kein Überrest
            Neb(r, o, 7, rs * 1.15, age, 0.14, 1, 0, Rnd(sd, 24), 0.2, 0.6, 0.4, 0, 15000, 0.03 * bright / Math.Max(rs / 70, 0.3), 0.2, 0, 1.0, 0.5, 0,
                RndDir(sd, 26), 0, 0.3, 1.0);
            return;
        }
        double asym = ia ? 0.1 + 0.15 * Rnd(sd, 22) : 0.4 + 0.6 * Rnd(sd, 22);
        double fil = ia ? 0.4 + 0.2 * Rnd(sd, 23) : 0.75 + 0.25 * Rnd(sd, 23);
        double dust = ia ? 0.1 : 0.3 + 0.4 * Math.Clamp(m.Z / 0.014, 0, 2);
        // Durchbrüche: Kernkollaps wirft asymmetrisch aus, Materie schießt in Jets weit über die Schale hinaus (Cas A);
        // Typ Ia bleibt fast rund
        double jets = ia ? 0.05 : t == "ECSN" ? 0.2 : 0.5 + 0.9 * Rnd(sd, 27);
        Neb(r, o, 2, rs, age, ia ? 0.04 : 0.05, 1, 0, Rnd(sd, 24), asym, fil, 0.4 + 0.4 * Rnd(sd, 25),
            0, 12000, 0.025 * bright / Math.Max(rs / 70, 0.3), dust, pwn * bright, 1.0, 0.5, 0, RndDir(sd, 26), 0, h, ox,
            default, 0, 0, jets, 0, 0, 0.03, 1.45 * (1 + 0.8 * jets));
    }

    /// <summary>
    /// Molekülwolke (proto = 0) bzw. Protostern darin (proto > 0: Scheibe, Jets, ausgehöhlte Kegel, Licht aus der Mitte).
    /// Die Wolke wird von jungen Nachbarsternen außerhalb angestrahlt: ionisierte, rosa leuchtende Ränder auf der Lichtseite,
    /// dunkle Staubfilamente und Globulen. Staub ∝ Metallizität, Anteil heißer Nachbarn ∝ Masse.
    /// </summary>
    static void Cloud(SingRenderer r, float[] o, StellarModel m, double R, double age, double proto, double bright = 1)
    {
        int sd = m.Seed;
        // Säulenkörper dunkel und staubig, aber kein schwarzer Block; Staub je Länge auf die Größe bezogen (sonst wäre eine
        // 10× größere Wolke 10× undurchsichtiger – massereiche Protosterne verschwanden ganz)
        double dust = 0.45 * Math.Clamp(Math.Pow(m.Z / 0.014, 0.7), 0.08, 2.5) * 60 / Math.Max(R, 1);
        double B = R * 1.45, cell = 2 * B / SingRenderer.NebN;
        var light = proto > 0 ? Vector3.Zero : RndDir(sd, 30) * (float)(R * 2.2);
        // Photonenbudget wie im NebelLabor: die Front dringt ≈ 6 Zellen in Gas der Dichte 1 ein (Abstand zur Quelle ≈ 2,9 R);
        // massereichere Sterne entstehen in Wolken mit mehr heißen Nachbarn
        double sq = proto > 0 ? 6 * cell * Math.Pow(R * 0.3, 2) * proto : 6 * cell * Math.Pow(R * 2.9, 2) * Math.Clamp(Math.Log10(m.M0 * 4), 0.4, 1.5);
        // Photoverdampfung: die Nachbarsterne tragen die Wolke über ihr Leben ab → Säulen; der Protostern höhlt sie von innen aus
        r.NebErodeTarget = proto > 0 ? (int)(10 + 50 * Math.Clamp(age, 0, 1)) : (int)(30 + 150 * Math.Clamp(age, 0, 1));
        Neb(r, o, 3, R, age, 0.1, 1, 0, Rnd(sd, 31), 0.3, 0.7 + 0.3 * Rnd(sd, 32), 0.5 + 0.4 * Rnd(sd, 33),
            sq, proto > 0 ? 4200 : 32000, 0.7 * bright / Math.Max(R, 20), dust, 0, 1.0, 0.08, 0,
            m.CompM > 0 ? new Vector3(0, 1, 0) : Vector3.Normalize(new Vector3(0, 1, 0) + 0.4f * RndDir(sd, 34)), 0, 1, 1, light, R * 0.35, 0, proto,
            proto > 0 ? 7 : 12, 0.3);
        if (proto == 0) Stars(o, m, R, light, R * 0.12, 0.4, 20, bright);
    }

    /// <summary>H-II-Region um einen heißen Hauptreihenstern: ausgeblasener Hohlraum, ionisierte Wand, Säulen an der Grenze.</summary>
    static void HiiRegion(SingRenderer r, float[] o, StellarModel m, StarState st, double R, double age)
    {
        int sd = m.Seed;
        double q = NebPhysics.IonizingPhotonRate(st.L, st.T), qf = Math.Clamp(q / 1e49, 0.05, 5);
        double hi = NebPhysics.HydrogenIonizing(st.T);
        double o3 = hi > 1e-6 ? Math.Clamp(NebPhysics.OxygenIII(st.T) / hi * 0.7, 0, 0.5) : 0;
        double B = R * 1.45, cell = 2 * B / SingRenderer.NebN;
        // kleiner Anfangshohlraum (Wind des jungen Sterns), den Rest höhlt die Photoverdampfung aus: die Ionisationsfront frisst
        // sich in die Wolke, dichte Klumpen bleiben als Säulen mit der Spitze zum Stern stehen
        double rc0 = R * (0.18 + 0.25 * age), rf = R * (0.3 + 0.35 * age);
        r.NebErodeTarget = (int)(30 + 170 * Math.Clamp(age, 0, 1));
        // die offene Seite des Blisters zeigt zur Standardkamera (Gier 0,6, Nick 0,22): man schaut in die Schüssel
        var toCam = new Vector3((float)(Math.Cos(0.22) * Math.Cos(0.6)), (float)Math.Sin(0.22), (float)(Math.Cos(0.22) * Math.Sin(0.6)));
        var axis = Vector3.Normalize(toCam + 0.25f * RndDir(sd, 41));
        double dust = 0.25 * Math.Clamp(Math.Pow(m.Z / 0.014, 0.7), 0.08, 2.5);     // dunkle Staubbahnen (τ ≈ 2 durch die Wolke)
        // Budget: das Gas im Hohlraum (n ≈ 0,3) plus eine Haut von ≈ 10 Zellen in den Wänden
        double sq = (0.03 * rc0 * rc0 * rc0 + 10 * cell * rc0 * rc0) * Math.Sqrt(qf) * (rf / rc0) * (rf / rc0);
        Neb(r, o, 4, R, age, 0.1, 1, 0, Rnd(sd, 40), 0.4, 0.8, 0.5, sq, st.T, 3.0 / Math.Max(R, 20),
            dust, 0, 1.0, o3, 0, axis, 0, 1, 1, default, rc0, 0, 0, 1, 0.12, 0.06);   // langsamer Abtrag: Front rückt ≈ ¼ R vor
        Stars(o, m, R * 0.7, Vector3.Zero, R * 0.1, 0.5, 22, 0.6);
    }

    /// <summary>Wolf-Rayet-Windblase: dünne klumpige Schale, ionisiert vom extrem heißen Stern (viel O III), sichelförmig.</summary>
    static void WrBubble(SingRenderer r, float[] o, StellarModel m, StarState st, double R)
    {
        int sd = m.Seed;
        double q = NebPhysics.IonizingPhotonRate(st.L, st.T), qf = Math.Clamp(q / 1e49, 0.05, 5);
        Neb(r, o, 5, R, 0.5, 0.035, 1, 0, Rnd(sd, 50), 0.5 + 0.5 * Rnd(sd, 51), 0.8, 0.4, R * R * R * 0.6 * qf, st.T, 0.3 / Math.Max(R, 20),
            0.15, 0, 0.8, 0.5, 0, RndDir(sd, 52), 0, 0.7, 1.0);
    }

    /// <summary>Kollaps zum Schwarzen Loch: Jets durch die Hülle, kaum Auswurf.</summary>
    static void Jets(SingRenderer r, float[] o, StellarModel m, double R, double age)
    {
        int sd = m.Seed;
        Neb(r, o, 6, R, age, 0.05, 1, 0, Rnd(sd, 60), 0.2, 1, 0.3, 0, 20000, 0.06 * Math.Clamp(age * 3, 0, 1) / Math.Max(R / 60, 0.3), 0.1, 0.6, 1.0, 0.5, 0,
            m.Rot > 0.2 ? new Vector3(0, 1, 0) : RndDir(sd, 61), 0, 0.3, 1.0);
    }

    /// <summary>Halbe Kantenlänge des zuletzt gesetzten Nebelwürfels (für die Kamera).</summary>
    public static double LastBox;

    /// <summary>Nebel fließen (Curl-Noise-Strömung, Ausströmen, Abdampfen).</summary>
    public static bool Flow = true;

    /// <summary>Farbdarstellung der Nebel (Dropdown): 0 Echtfarben, 1 Hubble-Palette (SHO), 2 HOO, 3 JWST-Infrarot.</summary>
    public static int Palette;
    public static readonly string[] PaletteNames = { "Echtfarben (wie fürs Auge)", "Hubble-Palette (S II · Hα · O III)", "HOO (Hα rot, O III türkis)", "JWST-Infrarot (warmer Staub)" };
    /// <summary>Wie massiv Nebel wirken (0 = durchscheinend wie vorher, 1 = dichte Kerne heller, stärkere Abschattung).</summary>
    public static double Massive = 1;

    /// <summary>
    /// Junge Sterne im Sternentstehungsgebiet (Massen nach Salpeter: wenige helle, viele schwache) und der anstrahlende
    /// Haufen; als Lichtpunkte mit weichem Hof gezeichnet.
    /// </summary>
    static void Stars(float[] o, StellarModel m, double R, Vector3 cluster, double spread, double frac, int count, double bright)
    {
        var st = NebStars.Generate(m.Seed * 31 + 7, count, (float)R, cluster, (float)spread, (float)frac);
        int n = Math.Min(st.Length, 24);
        for (int k = 0; k < n; k++)
        {
            Set(o, 30 + 2 * k, st[k].Pos.X, st[k].Pos.Y, st[k].Pos.Z, (0.08 + 2.5 * st[k].Brightness) * bright);
            Set(o, 31 + 2 * k, st[k].Temperature, 0, 0, 0);
        }
        o[29 * 4 + 1] = n;
    }

    /// <summary>Kamerawackeln (0 … ~1,5), gesetzt in Apply, angewandt von der 3D-Ansicht.</summary>
    public static double Shake;

    /// <summary>
    /// Lichtkurve einer Supernova (relativ zum Maximum) über den Anteil der Phase: II-P mit langem Plateau (Wasserstoffhülle
    /// rekombiniert) und Absturz, Ia mit scharfem Maximum und schnellem Abfall, Ib/c/IIb dazwischen, Paarinstabilität monatelang hell.
    /// </summary>
    public static double LightCurve(string type, double ff)
    {
        double rise = type == "Ia" ? 0.06 : type is "Ib" or "Ic" or "IIb" ? 0.05 : type == "PISN" ? 0.15 : 0.03;
        if (ff < rise) return Math.Pow(ff / rise, 1.5);
        double x = ff - rise;
        return type switch
        {
            "II-P" or "II-pec" or "ECSN" => ff < 0.45 ? 0.55 + 0.45 * Math.Exp(-x * 25) : 0.55 * Math.Exp(-(ff - 0.45) * 9),
            "Ia" => Math.Exp(-x * 9),
            "PISN" => Math.Exp(-x * 2.5),
            _ => Math.Exp(-x * 6),
        };
    }

    /// <summary>Formwahl von Hand (Dropdown): 0 automatisch, sonst eine der Formen unabhängig von der Lebensphase.</summary>
    public static int ShapeOverride;
    public static readonly string[] ShapeNames =
    {
        "Automatisch (aus dem Stern)", "Kollabierende Wolke", "Protostern mit Scheibe und Jets", "H-II-Region (heißer Stern)", "Wolf-Rayet-Blase",
        "Planetarischer Nebel: Ring", "Planetarischer Nebel: bipolar", "Planetarischer Nebel: elliptisch", "Supernova-Überrest",
        "Supernova-Überrest mit Pulsarwind", "Kollaps zum Schwarzen Loch (Jets)", "Paarinstabilität",
        "Planetarischer Nebel: multipolar", "Planetarischer Nebel: S-förmige Jets",
    };

    /// <summary>Erzwungene Form um das aktuelle Objekt; Ionisation notfalls wie von einem heißen Stern, damit die Vorschau leuchtet.</summary>
    static double Override(SingRenderer r, float[] o, StellarModel m, StarState st, double cam, double R, double f)
    {
        double Rn = Math.Max(Math.Max(cam, 30) * 1.1, R * 3);
        var hot = st; if (hot.T < 60000) { hot.T = 90000; hot.L = Math.Max(hot.L, 3000); }
        int sd = m.Seed;
        switch (ShapeOverride)
        {
            case 1: Cloud(r, o, m, Rn, 0.5, 0); break;
            case 2: Cloud(r, o, m, Rn, 0.5, 1); break;
            case 3: { var h = st; if (h.T < 35000) { h.T = 40000; h.L = Math.Max(h.L, 2e5); } HiiRegion(r, o, m, h, Rn * 1.5, 0.5); return Math.Max(cam, 30); }
            case 4: WrBubble(r, o, m, hot, Rn); break;
            case 5: case 6: case 7: case 12: case 13:
            {
                int v = ShapeOverride switch { 5 => 1, 6 => 2, 12 => 3, 13 => 4, _ => 0 };
                double bip = v is 2 or 3 ? 1 : v == 1 ? 0.6 : v == 4 ? 0.3 : 0.05;
                double q = NebPhysics.IonizingPhotonRate(hot.L, hot.T), qf = Math.Clamp(q / 3e47, 0.02, 30);
                double hi = NebPhysics.HydrogenIonizing(hot.T), o3 = Math.Clamp(NebPhysics.OxygenIII(hot.T) / hi * 0.7, 0, 0.55);
                double th = 0.1;
                Neb(r, o, 1, Rn, 0.5, th, v == 0 ? 1.4 : 1.1, bip, Rnd(sd, 4), 0.3, 0.7, 0.4, Rn * Rn * Rn * th * qf * 1.2 * 3, hot.T,
                    0.5 / Rn, 1.0, 0, 0.3, o3, v == 1 ? 0.5 : 0.25, m.CompM > 0 || v != 0 ? new Vector3(0, 1, 0) : RndDir(sd, 10), 1.6, 1, 1, default, 0,
                    v, 0, 0, 0, 0.03, PnExtent(v));
                break;
            }
            case 8: case 9:
            {
                var sn = m.Segs.FindIndex(x => x.Look == Look.Supernova);
                double pwn = ShapeOverride == 9 ? 1 : 0;
                Neb(r, o, 2, Rn, 0.7, 0.05, 1, 0, Rnd(sd, 24), 0.6, 0.9, 0.6, 0, 12000, 0.025 / Math.Max(Rn / 70, 0.3), 0.4, pwn, 1.0, 0.5, 0,
                    RndDir(sd, 26), 0, 0.7, 0.7);
                break;
            }
            case 10: Jets(r, o, m, Rn, 0.7); break;
            case 11: Neb(r, o, 7, Rn, 0.7, 0.14, 1, 0, Rnd(sd, 24), 0.2, 0.6, 0.4, 0, 15000, 0.03 / Math.Max(Rn / 70, 0.3), 0.2, 0, 1.0, 0.5, 0,
                         RndDir(sd, 26), 0, 0.3, 1.0); break;
        }
        return Math.Max(cam, Math.Max(Rn * 2.6, LastBox * 1.9));
    }

    /// <summary>Äußerer Radius (Anteil am Sternradius) der Schale i – übertrieben (∝ √Massenanteil), sonst wären Kerne unsichtbar.</summary>
    public static double ShellR(Shell[] on, int i) => Math.Sqrt(Math.Clamp(on[i].MassFrac, 0, 1)) * (i == on.Length - 1 ? 1 : 0.97);

    /// <summary>Schwarzes Loch: die echte Lochszene (Lichtablenkung, Scheibe; bei einem Kollapsar Jets).</summary>
    public static void ApplyHole(SingScene s, bool grb, double time)
    {
        s.Mode = SingScene.ModeHole; s.Disk = true; s.Hydro = false; s.Particles = false; s.Belt = false; s.Ship = false; s.Grid = false;
        s.Doppler = true; s.Spin = grb ? 0.9 : 0.3; s.DiskThick = 0.4; s.Temperature = 6500; s.Jet = grb ? 1.2 : 0; s.Exposure = 0.9; s.Time = time; s.DiskOuter = 16;
    }

    // ------------------------------------------------------------------------------------------------ Infos zu Schichten
    static readonly string[] ElInfo =
    {
        "Wasserstoff – der Brennstoff der Sterne, ¾ der Masse des Universums, entstanden im Urknall.",
        "Helium – „Asche“ des Wasserstoffbrennens; ab 100 Mio. K selbst Brennstoff (Drei-Alpha-Prozess).",
        "Kohlenstoff – entsteht aus drei Heliumkernen; Grundlage allen Lebens. Brennt ab ≈ 600 Mio. K.",
        "Stickstoff – im CNO-Zyklus angereichert; der Stickstoff in deiner Luft kam aus solchen Sternen.",
        "Sauerstoff – aus Kohlenstoff + Helium; häufigstes Element der Erdkruste. Brennt ab ≈ 1,5 Mrd. K.",
        "Neon, Magnesium – aus dem Kohlenstoffbrennen.",
        "Magnesium – aus Kohlenstoff- und Neonbrennen.",
        "Silizium, Schwefel – aus dem Sauerstoffbrennen; Silizium brennt zuletzt (≈ 3,5 Mrd. K) zu Eisen.",
        "Schwefel – aus dem Sauerstoffbrennen.",
        "Eisen und Nickel – das Ende: Eisenkerne sind am festesten gebunden, Fusion liefert keine Energie mehr. Wächst der Eisenkern über ≈ 1,4 M☉, stürzt er ein.",
    };

    public static LifePick ShellPick(StellarModel m, StarState st, int i)
    {
        var seg = m.Segs[st.Seg];
        var sh = st.Onion[i];
        double rIn = i == 0 ? 0 : ShellR(st.Onion, i - 1), rOut = ShellR(st.Onion, i);
        double mIn = i == 0 ? 0 : st.Onion[i - 1].MassFrac;
        double mid = (rIn + rOut) / 2;
        double T = st.Tc * Math.Exp(-5.5 * mid * mid) + st.T * (1 - Math.Exp(-5.5 * mid * mid));
        string state = sh.Burning ? "Hier läuft gerade Fusion (Schalenbrennen) – die Schale liefert Energie." : "Hier läuft keine Fusion.";
        string text = $"{ElInfo[(int)sh.Main]}\n{state}\nAnteil an der Sternmasse: {(sh.MassFrac - mIn) * 100:0.#} % ({(sh.MassFrac - mIn) * st.M:0.###} M☉)\nTemperatur dort: ≈ {SL.Sci(T, "K")}";
        return new LifePick(sh.Label, text);
    }

    public static LifePick SurfacePick(StellarModel m, StarState st)
    {
        var seg = m.Segs[st.Seg];
        string what = seg.Look switch
        {
            Look.WhiteDwarf => "Oberfläche eines weißen Zwergs: eine dünne Haut aus Wasserstoff/Helium über dem entarteten Kern; Schwerkraft 100 000-mal stärker als auf der Erde.",
            Look.NeutronStar or Look.Magnetar => "Kruste des Neutronensterns: ein Gitter aus Eisenkernen, darunter Neutronenflüssigkeit. Berge sind höchstens Millimeter hoch.",
            Look.BrownDwarf => "Wolkenbänder aus Staub und Gas wie bei Jupiter – ohne Fusion leuchtet er nur von seiner Restwärme.",
            _ => "Photosphäre: die Schicht, aus der das Licht entweicht. Heißes Gas steigt in hellen Zellen auf, abgekühltes sinkt in den dunklen Fugen ab (Konvektion). Dunkle Flecken sind Gebiete mit starken Magnetfeldern.",
        };
        return new LifePick("Oberfläche", $"{what}\nTemperatur {st.T:#,0} K · Radius {(st.R < 0.01 ? $"{st.R * StellarModel.RSunKm:#,0} km" : $"{st.R:0.###} R☉")}");
    }
}

/// <summary>
/// 3D-Ansicht der Sternenleben-Seite: eigene Renderschleife (Thread) mit dem Raytracer, Bild als WriteableBitmap.
/// Ziehen dreht die Kamera frei um das Objekt, das Mausrad zoomt; Überfahren der Schichten zeigt Infos.
/// </summary>
public sealed class LifeView3D : Grid
{
    readonly Image _img = new() { Stretch = Stretch.UniformToFill };
    readonly Image _fade = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false, Opacity = 0 };
    readonly Border _tip = new() { Background = new SolidColorBrush(Color.FromArgb(225, 12, 14, 22)), BorderBrush = new SolidColorBrush(Color.FromArgb(120, 120, 160, 220)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 9), MaxWidth = 340, IsHitTestVisible = false, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock _tipTitle = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
    readonly TextBlock _tipText = new() { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(190, 198, 214)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    WriteableBitmap _bmp;
    Thread _thread;
    volatile bool _stop, _active;
    readonly object _lock = new();
    StellarModel _model; StarState _st; bool _cut; double _time;
    public readonly LifeCam Cam = new();
    public string Error { get; private set; }
    public double PixelsPerRsun { get; private set; } = double.NaN;
    public bool HoleView { get; private set; }
    int _w = 960, _h = 600;
    Point _drag; bool _dragging;
    double _camDist = double.NaN;
    volatile bool _snap;
    /// <summary>Beim Springen in der Zeitleiste: Kamera sofort auf den neuen Abstand.</summary>
    public void Snap() => _snap = true;
    // letzte Kamera (für die Mausauswahl)
    Vector3 _cp, _cf, _cr, _cu; double _tan, _aspect, _rs; bool _cutShown;
    /// <summary>Kameraposition (für Beschriftungen).</summary>
    public Vector3 CamPos => _cp;
    /// <summary>Punkt der Szene → Bildschirm (Anteil 0…1 der Ansicht); null, wenn hinter der Kamera.</summary>
    public (double x, double y)? Project(Vector3 p)
    {
        var v = p - _cp;
        double z = Vector3.Dot(v, _cf);
        if (z <= 1e-3 || _tan <= 0) return null;
        double x = Vector3.Dot(v, _cr) / (z * _tan * _aspect), y = Vector3.Dot(v, _cu) / (z * _tan);
        return ((x + 1) / 2, (1 - y) / 2);
    }

    public LifeView3D()
    {
        Background = Brushes.Black;
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.Linear);
        _tip.Child = new StackPanel { Children = { _tipTitle, _tipText } };
        Children.Add(_img); Children.Add(_fade); Children.Add(_tip);
        SizeChanged += (_, _) =>
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _w = Math.Max(320, (int)(ActualWidth * dpi.DpiScaleX)) / 4 * 4;
            _h = Math.Max(200, (int)(ActualHeight * dpi.DpiScaleY)) / 4 * 4;
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { Cam.Auto = true; Cam.Zoom = 1; return; }
            _drag = e.GetPosition(this); _dragging = true; Cam.Auto = false; CaptureMouse();
        };
        MouseLeftButtonUp += (_, _) => { _dragging = false; ReleaseMouseCapture(); };
        MouseMove += (_, e) =>
        {
            var p = e.GetPosition(this);
            if (_dragging)
            {
                Cam.Yaw -= (p.X - _drag.X) * 0.008; Cam.Pitch = Math.Clamp(Cam.Pitch + (p.Y - _drag.Y) * 0.006, -1.45, 1.45);
                _drag = p; _tip.Visibility = Visibility.Collapsed;
                return;
            }
            ShowPick(p);
        };
        MouseLeave += (_, _) => _tip.Visibility = Visibility.Collapsed;
        MouseWheel += (_, e) => Cam.Zoom = Math.Clamp(Cam.Zoom * Math.Pow(0.999, e.Delta), 0.04, 5);
        Cursor = Cursors.SizeAll;
    }

    /// <summary>Strahl durch den Mauszeiger mit Stern, Schnittfläche und Korona schneiden; Info einblenden.</summary>
    void ShowPick(Point p)
    {
        StellarModel m; StarState st;
        lock (_lock) { m = _model; st = _st; }
        if (m == null || HoleView || _rs <= 0 || ActualWidth < 10) { _tip.Visibility = Visibility.Collapsed; return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        double W = ActualWidth * dpi.DpiScaleX, H = ActualHeight * dpi.DpiScaleY;
        double sc = Math.Max(W / _w, H / _h);
        double ix = (p.X * dpi.DpiScaleX - (W - _w * sc) / 2) / sc, iy = (p.Y * dpi.DpiScaleY - (H - _h * sc) / 2) / sc;
        float u = (float)((ix / _w * 2 - 1) * _tan * _aspect), v = (float)((1 - iy / _h * 2) * _tan);
        var d = Vector3.Normalize(_cf + u * _cr + v * _cu);
        var o = _cp; double R = _rs;
        double b = Vector3.Dot(o, d), c = o.LengthSquared() - R * R, disc = b * b - c;
        LifePick? pick = null;
        var seg = m.Segs[st.Seg];
        if (disc > 0)
        {
            double t0 = -b - Math.Sqrt(disc), t1 = -b + Math.Sqrt(disc);
            var pe = o + d * (float)t0;
            var n = LifeScene.CutNormal;
            if (!_cutShown || Vector3.Dot(pe, n) <= 0) pick = LifeScene.SurfacePick(m, st);
            else
            {
                double da = Vector3.Dot(o, n), dd = Vector3.Dot(d, n);
                double tp = -da / dd;
                if (tp >= t0 && tp <= t1)
                {
                    double f = (o + d * (float)tp).Length() / R;
                    int i = 0;
                    while (i < st.Onion.Length - 1 && f > LifeScene.ShellR(st.Onion, i)) i++;
                    pick = LifeScene.ShellPick(m, st, i);
                }
            }
        }
        else
        {
            double bmin = Math.Sqrt(Math.Max(o.LengthSquared() - b * b, 0));
            if (bmin < R * 1.35 && seg.Look is Look.Star or Look.Flash)
                pick = new LifePick("Chromosphäre und Korona", "Über der Oberfläche: Die Chromosphäre (≈ 10 000 K) mit Spikulen und Protuberanzen – Bögen aus Plasma, die Magnetfelder hochheben – und die über eine Million Grad heiße Korona, die als Sternwind ins All strömt.");
        }
        if (pick is not { } pk) { _tip.Visibility = Visibility.Collapsed; return; }
        _tipTitle.Text = pk.Title; _tipText.Text = pk.Text;
        _tip.Visibility = Visibility.Visible;
        _tip.Margin = new Thickness(Math.Min(p.X + 16, Math.Max(ActualWidth - 350, 0)), Math.Min(p.Y + 12, Math.Max(ActualHeight - 150, 0)), 0, 0);
    }

    public bool Active
    {
        get => _active;
        set
        {
            _active = value;
            if (value && _thread == null) { _stop = false; _thread = new Thread(Loop) { IsBackground = true, Name = "Sternenleben-3D" }; _thread.Start(); }
            if (!value && _thread != null) { _stop = true; _thread = null; }
        }
    }

    public void Update(StellarModel m, StarState st, bool cut, double time) { lock (_lock) { _model = m; _st = st; _cut = cut; _time = time; } }

    /// <summary>Nur für Wechsel zwischen Stern- und Lochszene: das letzte Bild verblasst.</summary>
    public void CrossFade(double seconds = 1.4)
    {
        if (_bmp == null) return;
        _fade.Source = _bmp.Clone();
        _fade.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromSeconds(seconds)));
    }

    void Loop()
    {
        SingRenderer r = null;
        try
        {
            r = new SingRenderer(-1, false);
            int w = 0, h = 0; byte[] buf = null;
            var look = new SingScene { Samples = 2, Quality = 1, Neural = true, Bloom = 1.0, BloomThreshold = 1.3, Flare = 0.15, Streak = 0.15, Grain = 0.012, Vignette = 0.25, Chroma = 0.25, Temporal = 0.5f, MaxSteps = 700 };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double last = 0, autoT = 0, prevTime = double.NaN, frameStart = 0;
            while (!_stop)
            {
                // Bildrate begrenzen: 60 Bilder/s, bei angehaltener Zeit 30 (die Kamera dreht dann nur langsam) –
                // vorher lief die Schleife ungebremst und hielt die Grafikkarte auch im Leerlauf bei ≈ 80 %
                {
                    double frameT = _time == prevTime ? 1 / 30.0 : 1 / 60.0;
                    double wait = frameT - (sw.Elapsed.TotalSeconds - frameStart);
                    if (wait > 0.002) Thread.Sleep((int)(wait * 1000));
                    prevTime = _time; frameStart = sw.Elapsed.TotalSeconds;
                }
                if (w != _w || h != _h) { w = _w; h = _h; r.Resize(w, h, true); buf = new byte[r.OutW * r.OutH * 4]; }
                StellarModel m; StarState st; bool cut; double time;
                lock (_lock) { m = _model; st = _st; cut = _cut; time = _time; }
                if (m == null) { Thread.Sleep(30); continue; }
                double t = sw.Elapsed.TotalSeconds, dt = Math.Min(t - last, 0.1); last = t;
                var s = look.Clone();
                var seg = m.Segs[st.Seg];
                bool hole = seg.Look == Look.BlackHole;
                // Automatik: mit Schnitt pendelt die Kamera vor der Schnittfläche, sonst kreist sie langsam
                if (Cam.Auto)
                {
                    autoT += dt;
                    bool showsCut = cut && st.Onion.Length > 0;
                    Cam.Yaw = showsCut ? 0.35 + 0.55 * Math.Sin(autoT * 0.07) : Cam.Yaw + dt * 0.05;
                }
                double target, rs = 1;
                if (hole) { LifeScene.ApplyHole(s, seg.Name.Contains("Kollapsar"), time * 6); target = 32; }
                else (target, rs) = LifeScene.Apply(r, s, m, st, cut, time);
                if (h > w) target *= (double)h / w;
                if (double.IsNaN(_camDist) || HoleView != hole) _camDist = target;
                // weich, im Logarithmus (große Sprünge wie Supernova → Neutronenstern fließend)
                if (_snap) { _camDist = target; _snap = false; }
                _camDist = Math.Exp(Math.Log(_camDist) + (Math.Log(target) - Math.Log(_camDist)) * Math.Min(1, dt * 2.5));
                if (!hole) _camDist = Math.Max(_camDist, rs * 1.6 / Math.Max(Cam.Zoom, 0.04));   // nie im Stern
                s.Orbit(_camDist * Cam.Zoom, Cam.Yaw, Cam.Pitch);
                if (!hole && LifeScene.Shake > 1e-3)
                {
                    // Beben: mehrere unregelmäßige Schwingungen, Stärke relativ zum Kameraabstand
                    float a = (float)(LifeScene.Shake * _camDist * Cam.Zoom * 0.012);
                    var off = new System.Numerics.Vector3((float)(Math.Sin(t * 23.1) + 0.6 * Math.Sin(t * 37.7 + 1.3)), (float)(Math.Sin(t * 29.3 + 2.1) + 0.5 * Math.Sin(t * 41.9)),
                                                          (float)(Math.Sin(t * 31.7 + 4.2) + 0.4 * Math.Sin(t * 53.3)));
                    s.CamPos += off * a; s.CamTarget += off * (a * 0.5f);
                }
                s.Fov = 50;
                if (hole) LifeScene.ApplyHole(s, seg.Name.Contains("Kollapsar"), time * 6);
                HoleView = hole;
                var (fw, right, up) = s.Basis();
                _cp = s.CamPos; _cf = fw; _cr = right; _cu = up; _tan = Math.Tan(s.Fov * Math.PI / 360); _aspect = (double)w / h; _rs = hole ? 0 : rs;
                _cutShown = cut && st.Onion.Length > 0 && seg.Look is Look.Star or Look.Flash or Look.Collapse;
                double pxPerUnit = h / 2.0 / (s.CamPos.Length() * _tan);
                PixelsPerRsun = hole ? pxPerUnit * 2.6 / (st.R * 2.6) : pxPerUnit * rs / Math.Max(st.R, 1e-9);
                r.Render(s, buf);
                var copy = buf;
                Dispatcher.Invoke(() =>
                {
                    if (_bmp == null || _bmp.PixelWidth != r.OutW || _bmp.PixelHeight != r.OutH)
                    { _bmp = new WriteableBitmap(r.OutW, r.OutH, 96, 96, PixelFormats.Bgra32, null); _img.Source = _bmp; }
                    _bmp.WritePixels(new Int32Rect(0, 0, r.OutW, r.OutH), copy, r.OutW * 4, 0);
                });
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrimSieb", "fehler.log"), $"{DateTime.Now}: Sternenleben-3D: {ex}" + Environment.NewLine); } catch { }
        }
        finally { r?.Dispose(); }
    }
}
