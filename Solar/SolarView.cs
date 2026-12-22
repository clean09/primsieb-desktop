using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrimSieb.Singularity;

namespace PrimSieb.Solar;

/// <summary>
/// Szene des Sonnensystems ohne Oberfläche: Zeit, Kamera, Flüge, Belichtung und die Puffer für Solar.hlsl.
/// Alles wird in double gerechnet und erst kamerabezogen zu float. Wird von <see cref="SolarView"/> und den Testbildern benutzt.
/// </summary>
public sealed class SolarScene
{
    const double Unit = 1000;                                       // km je Shader-Einheit
    static readonly List<Body> B = SolarCatalog.Bodies;
    public readonly object Lock = new();

    // ---------------------------------------------------------------- Zeit
    /// <summary>Simulationszeit (Julianisches Datum) und Zeitraffer (Tage je Sekunde).</summary>
    public double Jd = Astro.ToJd(DateTime.UtcNow), Rate = 1.0 / 86400;
    public bool Paused;

    // ---------------------------------------------------------------- Kamera
    public int Focus { get; private set; } = SolarCatalog.Find("Erde").Index;
    public int Selected { get; private set; } = SolarCatalog.Find("Erde").Index;
    double _dist = 40_000, _yaw = 0.8, _pitch = 0.35, _fov = 50;
    // Flug
    int _flyFrom = -1, _flyTo = -1; double _flyT, _flyDur, _flyD0, _flyD1, _flySpeed, _flyYaw0, _flyYaw1, _flyPitch0, _flyPitch1; DVec _flyStart; bool _flyLinear;
    bool _init;
    /// <summary>Reisegeschwindigkeit (km/s) für Flüge; 0 = Kamerafahrt (wenige Sekunden).</summary>
    public double TravelSpeed;
    public bool Flying => _flyTo >= 0;
    public string FlightInfo { get; private set; } = "";
    public double ExposureBias;                                     // Blenden (log2)
    public bool ShowOrbits = true, ShowLabels = true, ShowSmallOrbits, Highlight = true;
    public int DotMode = 2;                                         // 0 aus, 1 echt, 2 hervorgehoben
    public event Action<int> SelectionChanged;
    public event Action<int> FocusChanged;

    // letzter Zustand (für Oberfläche)
    readonly SolarState _uiState = new(B.Count);
    DVec _uiCam;
    public DVec CamPos { get { lock (Lock) return _uiCam; } }
    public double CamDistance => _dist;

    /// <summary>Diagnose (Testbilder): Helligkeit und Lage der als Punkt gezeichneten Körper.</summary>
    public List<string> DebugDots;
    public void Rotate(double dyaw, double dpitch)
    {
        lock (Lock)
        {
            if (OnSurface) { _sAz -= dyaw * 0.8; _sEl = Math.Clamp(_sEl - dpitch * 0.8, -1.5, 1.5); return; }
            _yaw += dyaw; _pitch = Math.Clamp(_pitch + dpitch, -1.55, 1.55);
        }
    }

    // ---------------------------------------------------------------- Standpunkt auf der Oberfläche
    /// <summary>Kamera steht auf dem Körper (dreht sich mit), schaut frei umher; Mausrad = Höhe über Grund.</summary>
    public bool OnSurface { get; private set; }
    double _sLat, _sLon, _sAlt = 0.3, _sAz, _sEl;
    bool _sInit; int _lookAt = -1; double _lookTilt;
    public double SurfaceAltitude => _sAlt;
    public (double lat, double lon) SurfacePos => (_sLat / Astro.Deg, _sLon / Astro.Deg);
    public void StandOn(int i)
    {
        lock (Lock)
        {
            Focus = i; Selected = i; _flyTo = -1; OnSurface = true; _sInit = false; _fov = 55;
            var b = B[i];
            _sAlt = b.Kind is BodyKind.Planet && b.Surf is PrimSieb.Solar.Surf.Gas or PrimSieb.Solar.Surf.IceGiant ? 300 : b.Bound < 50 ? Math.Max(b.Bound * 0.02, 0.05) : 0.3;
        }
        SelectionChanged?.Invoke(i);
    }
    /// <summary>An einem bestimmten Ort stehen (Breite, Länge Ost in Grad) und in Himmelsrichtung az (0 = Nord, 90 = Ost) mit Höhe el schauen.</summary>
    public void StandAt(int i, double latDeg, double lonDeg, double azDeg, double elDeg)
    {
        StandOn(i);
        lock (Lock) { _sInit = true; _lookAt = -1; _sLat = latDeg * Astro.Deg; _sLon = lonDeg * Astro.Deg; _sAz = azDeg * Astro.Deg; _sEl = elDeg * Astro.Deg; _sAlt = 0.3; _fov = 70; }
    }
    public void SetAltitude(double km) { lock (Lock) _sAlt = Math.Clamp(km, 0.02, Math.Max(B[Focus].Bound * 3, 1)); }
    public double Fov => _fov;
    /// <summary>Blick auf der Oberfläche um Winkel (Grad) gegenüber jetzt drehen (Testbilder).</summary>
    public void TurnView(double dAzDeg, double dElDeg) { lock (Lock) { _sAz += dAzDeg * Astro.Deg; _sEl = Math.Clamp(_sEl + dElDeg * Astro.Deg, -1.5, 1.5); } }
    public void LeaveSurface() { lock (Lock) { if (!OnSurface) return; OnSurface = false; _dist = ViewDist(Focus); _fov = 50; } }
    /// <summary>Auf der Oberfläche: Blick zu einem anderen Körper drehen.</summary>
    public void LookAt(int j) { lock (Lock) _lookAt = j; }
    /// <summary>Kleinkörper vorbereiten (einmalig, ≈ 0,1 s).</summary>
    public void Prepare() => _dots ??= Ephem.BuildDots();
    public void Zoom(double f)
    {
        lock (Lock)
        {
            if (Flying) return;
            if (OnSurface) { _fov = Math.Clamp(_fov * f, 1, 100); return; }       // am Boden: Mausrad = Fernglas
            UserZoomed();
            _dist = Math.Clamp(_dist * f, MinDist(Focus), 3e13);
        }
    }

    static double MinDist(int i)
    {
        var b = B[i];
        if (!b.Rendered) return 0.05;
        return b.Bound * 1.003 + Math.Min(b.AtmoH * 0.05, 3) + 0.0005;
    }

    /// <summary>Guter Betrachtungsabstand für einen Körper.</summary>
    public static double ViewDist(int i)
    {
        var b = B[i];
        return b.Kind switch
        {
            BodyKind.Star => b.R * 5,
            BodyKind.Probe => b.Surf == PrimSieb.Solar.Surf.Craft ? Math.Max(b.Bound * 7, 0.03) : 5e6,
            BodyKind.Stream => 4e7,
            BodyKind.Comet => Math.Max(b.R * 6, 3e6),
            _ => Math.Max(b.Bound * (b.RingOut > 0 ? b.RingOut / b.R * 2.2 : 3.6), 0.05),
        };
    }

    public void Select(int i) { Selected = i; SelectionChanged?.Invoke(i); }

    /// <summary>Hinfliegen (Kamerafahrt oder mit Reisegeschwindigkeit).</summary>
    public void FlyTo(int i)
    {
        Select(i);
        if (OnSurface && i != Focus) { LookAt(i); return; }
        lock (Lock)
        {
            if (i == Focus && !Flying) { _dist = ViewDist(i); return; }
            _flyFrom = Focus; _flyTo = i; _flyT = 0; _flyD0 = _dist; _flyD1 = ViewDist(i);
            _flyStart = _uiCam; _flyLinear = TravelSpeed > 0; _flySpeed = TravelSpeed;
            // Ankunft von der Tagseite: Blickwinkel während des Flugs zur Sonnenseite des Ziels drehen
            _flyYaw0 = _yaw; _flyPitch0 = _pitch;
            double sy = SunYaw(i) + 0.6;
            _flyYaw1 = _yaw + Math.IEEERemainder(sy - _yaw, 2 * Math.PI); _flyPitch1 = B[i].RingOut > 0 ? 0.35 : 0.25;
            double sep = (_uiState.Pos[i] - _uiState.Pos[Focus]).Len;
            _flyDur = Math.Clamp(2.2 + 0.45 * Math.Abs(Math.Log10(Math.Max(sep, 1) / Math.Max(Math.Min(_flyD0, _flyD1), 1))), 2.5, 7.5);
        }
    }

    /// <summary>Sofort ans Ziel (Testbilder, Start).</summary>
    public void Jump(int i, double dist = double.NaN, double yaw = double.NaN, double pitch = double.NaN)
    {
        lock (Lock)
        {
            Focus = i; Selected = i; _flyTo = -1;
            _dist = double.IsNaN(dist) ? ViewDist(i) : dist;
            if (!double.IsNaN(yaw)) { _yaw = yaw; _init = true; }
            if (!double.IsNaN(pitch)) _pitch = pitch;
        }
    }
    /// <summary>Gierwinkel, unter dem die Sonne vom Körper aus steht (für Ansichten „von der Tagseite“).</summary>
    public double SunYaw(int i) { var p = Ephem.Abs(B[i], Jd); return Math.Atan2(-p.Y, -p.X); }
    public void StopFlight() { lock (Lock) if (Flying) { Focus = _flyTo; _flyTo = -1; } }

    // ================================================================ Renderschleife
    sealed class Item { public int I; public DVec Rel; public double D, Px; public bool Draw; }

    /// <summary>Szene für ein Bild aufbauen (auch für Testbilder ohne Fenster).</summary>
    public static SingScene NewLook() => new()
    {
        Mode = SingScene.ModeSolar, Samples = 2, Disk = false, Belt = false, Particles = false, Hydro = false, Ship = false, Jet = 0, Grid = false, Stars = true,
        Neural = false, Exposure = 1, Bloom = 0.9, BloomThreshold = 1.4, Flare = 0.25, Streak = 0.2, Grain = 0.01, Vignette = 0.2, Chroma = 0.15, Temporal = 1, Fov = 50,
    };

    double _logExpo = double.NaN;
    readonly SolarState _st = new(B.Count);
    Ephem.Dots _dots;
    readonly Dictionary<int, (double jd, DVec[] pts)> _orbitCache = new();

    /// <summary>Ein Bild vorbereiten: Ephemeriden, Kamera, Puffer für den Shader, Einblendung. Aufruf unter _lock.</summary>
    public SolarOverlay.Snapshot Frame(SingRenderer r, SingScene s, double dt, int w, int h, bool overlay)
    {
        Ephem.Compute(Jd, _st);
        var P = _st.Pos;
        if (!_init) { _init = true; _yaw = SunYaw(Focus) + 0.7; }
        UpdateCraft(Jd);
        StepAutopilot(dt);
        _dots ??= Ephem.BuildDots();

        // --- Kamera
        DVec center, cam;
        DVec Off(double dist) => new DVec(Math.Cos(_pitch) * Math.Cos(_yaw), Math.Cos(_pitch) * Math.Sin(_yaw), Math.Sin(_pitch)) * dist;
        if (Flying)
        {
            _flyT += dt;
            var p0 = P[_flyFrom]; var p1 = P[_flyTo];
            if (!_flyLinear)
            {
                double u = Math.Clamp(_flyT / _flyDur, 0, 1);
                double e = SmoothStep(0.12, 0.88, u), z = SmoothStep(0, 1, u);
                double sep = (p1 - p0).Len;
                double l0 = Math.Log(_flyD0), l1 = Math.Log(_flyD1), lm = Math.Log(Math.Max(sep * 1.1, 1));
                double bump = Math.Max(0, lm - 0.5 * (l0 + l1)) * Math.Sin(Math.PI * u);
                _dist = Math.Exp(l0 + (l1 - l0) * z + bump);
                _yaw = _flyYaw0 + (_flyYaw1 - _flyYaw0) * z; _pitch = _flyPitch0 + (_flyPitch1 - _flyPitch0) * z;
                center = DVec.Lerp(p0, p1, e);
                cam = center + Off(_dist);
                FlightInfo = $"Flug zu {B[_flyTo].Name} · noch {Astro.Km((p1 - cam).Len)}";
                if (u >= 1) { Focus = _flyTo; _flyTo = -1; _dist = _flyD1; FlightInfo = ""; FocusChanged?.Invoke(Focus); }
            }
            else
            {
                // feste Reisegeschwindigkeit: gerade auf den Haltepunkt vor dem Ziel zu, am Ende sanft abbremsen
                var goal = p1 + (_flyStart - p1).Norm * _flyD1;
                var toGoal = goal - _flyStart;
                double total = toGoal.Len, travelled = _flySpeed * _flyT;
                double u = total > 0 ? Math.Min(travelled / total, 1) : 1;
                cam = _flyStart + toGoal * u;
                center = p1;
                var off = cam - p1; _dist = Math.Max(off.Len, MinDist(_flyTo));
                double remain = Math.Max(total - travelled, 0);
                FlightInfo = $"Reise zu {B[_flyTo].Name} mit {SpeedName(_flySpeed)} · noch {Astro.Km(remain)} · Ankunft in {Astro.Duration(remain / _flySpeed / 86400)}";
                if (u >= 1)
                {
                    var o = off.Norm;
                    _pitch = Math.Asin(Math.Clamp(o.Z, -1, 1)); _yaw = Math.Atan2(o.Y, o.X);
                    Focus = _flyTo; _flyTo = -1; FlightInfo = ""; FocusChanged?.Invoke(Focus);
                }
            }
        }
        else if (OnSurface)
        {
            cam = SurfaceCamera(out var dirS, out var upS);
            center = cam + dirS * Math.Max(_sAlt * 20, 50);
            s.Up = upS.ToShader();
            FlightInfo = "";
        }
        else if (_photo is { } ph)
        {
            // feste Kamera für Missionsbilder: Ort und Blickpunkt aus Körperpositionen (zur aktuellen Zeit) berechnet
            var (cp, lp, upv) = ph(P);
            cam = cp; center = lp; s.Up = upv.ToShader(); _dist = (lp - cp).Len;
            FlightInfo = "";
        }
        else if (_craftGround.TryGetValue(Focus, out var gUp) && gUp.Len > 0.5)
        {
            // Fahrzeug am Boden: um das Fahrzeug kreisen, aber im örtlichen Horizontsystem (Horizont waagrecht, nie unter den Boden)
            _dist = Math.Max(_dist, MinDist(Focus));
            center = P[Focus];
            var east = gUp.Cross(DVec.UnitZ); east = east.Len < 1e-6 ? new DVec(1, 0, 0) : east.Norm; var north = gUp.Cross(east) * -1;
            double pp = Math.Clamp(_pitch, 0.02, 1.5);
            cam = center + (north * (Math.Cos(pp) * Math.Cos(_yaw)) + east * (Math.Cos(pp) * Math.Sin(_yaw)) + gUp * Math.Sin(pp)) * _dist;
            s.Up = gUp.ToShader();
            FlightInfo = "";
        }
        else
        {
            _dist = Math.Max(_dist, MinDist(Focus));
            center = P[Focus];
            cam = center + Off(_dist);
            FlightInfo = "";
        }

        // Blickrichtung: auf das Ziel; Oben = ekliptischer Norden (bzw. Ortsvertikale auf der Oberfläche)
        var fwdD = (center - cam).Norm;
        s.CamPos = Vector3.Zero;
        s.CamTarget = fwdD.ToShader();
        s.Fov = (float)_fov;
        var (fw, right, up) = s.Basis();
        double tan = Math.Tan(_fov * Math.PI / 360), aspect = (double)w / h, pixAng = 2 * tan / h;

        // --- Belichtung: auf das Ziel abgestimmt, weich nachgeführt
        int fi = Flying ? _flyTo : Focus;
        var fb = B[fi];
        double irrF = Math.Pow(Astro.AU / Math.Max(P[fi].Len, 1e4), 2);
        double target = fb.Kind == BodyKind.Star ? 2.2 / Astro.SunRadiance
                      : 0.5 / (Math.Max(Math.Min(fb.Kind == BodyKind.Comet ? 0.6 : fb.Albedo, 0.9), 0.05) * Math.Max(irrF, 1e-6));   // Kometen: auf die helle Koma belichten
        if (fi != 0 && (cam - P[0]).Len < 6 * B[0].R && fb.Kind != BodyKind.Star) target = 2.2 / Astro.SunRadiance;
        if (OnSurface) target *= 0.45;                                   // am Boden: heller Grund füllt das Bild, nicht nur eine Scheibe
        // Ziel klein im Bild (z. B. Sonne aus großer Ferne): belichten wie für einen typischen Körper am Ort der Kamera
        double pxF = (fb.Rendered ? fb.Bound : 1) / Math.Max((P[fi] - cam).Len, 1e-9) / pixAng;
        double camT = 0.5 / (0.3 * Math.Max(Math.Pow(Astro.AU / Math.Max(cam.Len, 1e5), 2), 1e-9));
        double wF = fb.Rendered ? SmoothStep(4, 30, pxF) : 0;
        double lt = Math.Log(camT) * (1 - wF) + Math.Log(target) * wF + ExposureBias * Math.Log(2);
        _logExpo = double.IsNaN(_logExpo) ? lt : _logExpo + (lt - _logExpo) * Math.Min(1, dt * 2.5);
        double expo = Math.Exp(_logExpo);

        // --- Körper sortieren: zeichnen (≥ 0,6 Pixel) oder als Punkt
        var items = new List<Item>();
        foreach (var b in B)
        {
            if (!b.Rendered) continue;
            var rel = P[b.Index] - cam;
            double d = rel.Len;
            double ext = Math.Max(b.Bound, b.RingOut) + b.AtmoH;
            items.Add(new Item { I = b.Index, Rel = rel, D = d, Px = ext / Math.Max(d, 1e-9) / pixAng, Draw = ext / Math.Max(d, 1e-9) / pixAng >= 1.5 && Vector3.Dot(rel.Norm.ToShader(), fw) > -ext / Math.Max(d, 1e-9) - 0.01 });
        }
        // Schattenwerfer: Körper desselben Planetensystems wie ein gezeichneter Körper
        static int Root(int i) { while (B[i].Parent > 0) i = B[i].Parent; return i; }
        var sysDrawn = new HashSet<int>(items.Where(x => x.Draw && x.I != 0).Select(x => Root(x.I)));
        var sel = items.Where(x => x.Draw || (x.I != 0 && sysDrawn.Contains(Root(x.I)) && B[x.I].R > 50)).OrderByDescending(x => x.Draw).ThenBy(x => x.D).Take(64).ToList();
        var idxOf = new Dictionary<int, int>();
        for (int k = 0; k < sel.Count; k++) idxOf[sel[k].I] = k;

        // --- Kopf
        var S = r.Solar;
        Array.Clear(S, 0, 12 * 4);
        var tex = SolarTextures.TryGet();
        var sunRel = (P[0] - cam).ToShader(1 / Unit);
        Put(S, 0, sunRel, (float)(B[0].R / Unit));
        Put(S, 1, new Vector3((float)expo, sel.Count, 0), (float)Astro.SunRadiance);
        var (r0, r1, r2) = SkyRotation;
        Put(S, 2, r0, 0); Put(S, 3, r1, 0); Put(S, 4, r2, 0);
        double sunAng = B[0].R / Math.Max((P[0] - cam).Len, 1);
        float glare = (float)Math.Clamp(1.0 - 0.9 * Math.Min(1, sunAng * 25), 0.1, 1);
        bool sunInView = Vector3.Dot(Vector3.Normalize(sunRel), fw) > Math.Cos(_fov * Math.PI / 180 * 0.7);
        if (sunInView) glare *= 0.6f;
        Put(S, 5, new Vector3(0, (float)(Astro.AU / Unit), r.SolarHasTex && tex?.Stars.Length > 0 ? 0 : glare), 0.9f);   // echte Sterne: keine Zufallssterne
        // galaktische Achsen (Panorama): x → Zentrum, y → l = 90°, z → galaktischer Nordpol; w = Helligkeit des Panoramas
        Put(S, 7, Gc, 2.6f); Put(S, 8, Vector3.Cross(Gnp, Gc), 0); Put(S, 9, Gnp, 0);
        r.SolarEarthMap ??= EarthMap.Map;
        Put(S, 6, new Vector3(s.Samples, 1, r.SolarHasTex ? 1 : 0), r.SolarHasSky ? 1 : 0);
        // --- Körper
        for (int k = 0; k < sel.Count; k++)
        {
            var it = sel[k]; var b = B[it.I];
            int o = (12 + k * 10);
            int slice = TexSlice(b);
            Put(S, o, it.Rel.ToShader(1 / Unit), (float)(b.R / Unit));
            Put(S, o + 1, _st.Ex[it.I].ToShader(), b.Surf);
            Put(S, o + 2, _st.Ey[it.I].ToShader(), (float)b.Flat);
            Put(S, o + 3, _st.Ez[it.I].ToShader(), b.Seed);
            float l1 = Math.Max(0.05f, 0.2126f * b.Col1.X + 0.7152f * b.Col1.Y + 0.0722f * b.Col1.Z);
            float alb = b.Surf == Surf.Earth ? 1f : b.Surf == Surf.Sun ? 1f : (float)(Math.Min(b.Albedo, 0.99) / l1);
            if (slice >= 0 && r.SolarHasTex && b.Surf != Surf.Earth) alb = (float)(Math.Min(b.Albedo, 0.99) / Math.Max(tex.MeanLum[slice], 0.02));
            if (!r.SolarHasTex) slice = -1;
            Put(S, o + 4, b.Col1, alb);
            Put(S, o + 5, b.Col2, b.Var);
            Put(S, o + 6, b.AtmoCol, (float)(b.AtmoH / Unit));
            Put(S, o + 7, new Vector3((float)(b.RingIn / Unit), (float)(b.RingOut / Unit), b.RingKind), (float)b.AtmoDen);
            Put(S, o + 8, new Vector3((float)b.Ax, (float)b.Ay, (float)b.Az), b.Bilobed ? 1 : 0);
            Put(S, o + 9, new Vector3(it.Draw ? 1 : 0, b.Parent > 0 && idxOf.TryGetValue(b.Parent, out int pi) ? pi : -1, slice), 0);
        }
        // --- Kometen
        int nc = 0, cbase = 12 + sel.Count * 10;
        foreach (var b in B)
        {
            if (b.Kind != BodyKind.Comet || nc >= 8) continue;
            double rAu = P[b.Index].Len / Astro.AU;
            double act = b.Activity * Math.Pow(rAu, -2.2) * SmoothStep(5.5, 2.0, rAu);
            if (act < 0.003) continue;
            var vel = Ephem.Vel(b, Jd);
            var anti = P[b.Index].Norm;
            var vdir = vel.Norm;
            var dust = (anti * 1.0 - vdir * 0.35).Norm;
            double rc = 6e4 * Math.Sqrt(Math.Min(act, 20)) + 1e4, li = 1.2e7 * Math.Pow(Math.Min(act, 20), 0.5), ld = 0.7e7 * Math.Pow(Math.Min(act, 20), 0.5);
            int o = cbase + nc * 4;
            Put(S, o, (P[b.Index] - cam).ToShader(1 / Unit), (float)(rc / Unit));
            Put(S, o + 1, anti.ToShader(), (float)(li / Unit));
            Put(S, o + 2, dust.ToShader(), (float)(ld / Unit));
            Put(S, o + 3, vdir.ToShader(),(float)(0.006 * Math.Min(act, 20) * Math.Pow(Astro.AU / P[b.Index].Len, 2) / Math.Max(rc / 1e5, 0.3)));
            nc++;
        }
        S[1 * 4 + 2] = nc;
        r.SolarLen = (cbase + nc * 4) * 4;

        // --- Punkte: Kleinkörper + nicht gezeichnete Körper
        var D = r.SolarDots; int nd = 0;
        double pixSA = pixAng * pixAng;
        float Vis(double fluxAt1, double d, bool named)
        {
            // Lichtstrom in Abstand 1 → Bildhelligkeit. „Hervorgehoben“: unabhängig von der Belichtung (wie Sterne), der riesige
            // Helligkeitsumfang zusammengestaucht – Bezug: 10-km-Asteroid aus 2 AE ≈ 0,08, Jupiter von der Erde ≈ 1
            double E = fluxAt1 / (d * d);
            double v = E / pixSA * expo;
            if (named) v = Math.Max(v, Math.Clamp(Math.Pow(E / 5e-10, 0.2), 0.3, 3));
            else if (DotMode == 2) v = Math.Max(v, Math.Min(0.6, 0.1 * Math.Pow(E / 1e-17, 0.2)));
            return (float)(v * d * d * pixSA / expo);
        }
        foreach (var it in items)
        {
            if (it.Draw || nd >= SingRenderer.SolarDotMax) continue;
            var b = B[it.I];
            double du = it.D / Unit;
            double flux;
            if (b.Kind == BodyKind.Star) flux = Astro.SunRadiance * Math.PI * Math.Pow(b.R / Unit, 2);
            else
            {
                var toSun = (P[0] - P[it.I]).Norm; var toCam = (-it.Rel).Norm;
                double alpha = Math.Acos(Math.Clamp(toSun.Dot(toCam), -1, 1));
                double irr = Math.Pow(Astro.AU / Math.Max(P[it.I].Len, 1), 2);
                flux = 2.0 / 3 * Math.PI * Math.Min(b.Albedo, 1) * irr * Math.Pow(b.R / Unit, 2) * Astro.LambertPhase(alpha);
            }
            bool named = b.Kind is BodyKind.Planet or BodyKind.Dwarf or BodyKind.Star || (b.Kind == BodyKind.Moon && b.R > 1000);
            float f = Vis(flux, du, named && Highlight);
            var c = b.Kind == BodyKind.Star ? new Vector3(1, 0.97f, 0.92f) : Vector3.Normalize(b.Col1 + new Vector3(0.15f)) * 1.2f;
            DebugDots?.Add($"{b.Name}: v={f / (du * du) / pixSA * expo:G3} rel={it.Rel.ToShader(1 / Unit)} fw={fw}");
            PutDot(D, nd++, it.Rel.ToShader(1 / Unit), c * f, named && Highlight ? 1.1f : 0);
        }
        // echte Sterne (Yale Bright Star Catalogue): Richtung fest, Helligkeit aus der V-Größe (zusammengestaucht wie fürs Auge), Farbe aus B−V
        if (r.SolarHasTex && tex?.Stars.Length > 0)
        {
            var st = tex.Stars;
            for (int i = 0; i < st.Length && nd < SingRenderer.SolarDotMax; i++)
            {
                var (dir, vm, bv) = st[i];
                const double far = 1e9;
                double v = 2.2 * Math.Pow(Math.Pow(10, -0.4 * (vm + 1.0)), 0.6);
                float f = (float)(v * far * far * pixSA / expo);
                PutDot(D, nd++, dir * (float)far, StarColor(bv) * f, vm < 1.5f ? 0.9f : 0);
            }
        }
        if (DotMode > 0)
        {
            Ephem.UpdateDots(_dots, Jd);
            var dd = _dots;
            int n0 = nd, cnt = Math.Min(dd.Count, SingRenderer.SolarDotMax - nd);
            var camF = new Vector3(fw.X, fw.Y, fw.Z);
            var sunP = P[0];
            Parallel.For(0, (cnt + 1023) / 1024, ch =>
            {
                int end = Math.Min(cnt, (ch + 1) * 1024);
                for (int i = ch * 1024; i < end; i++)
                {
                    var rel = dd.Pos[i] - cam;
                    double d = rel.Len / Unit;
                    var rs = rel.ToShader(1 / Unit);
                    double rsun = Math.Max(dd.Pos[i].Len, 1e5);
                    double irr = Math.Pow(Astro.AU / rsun, 2);
                    double cosA = Math.Clamp(dd.Pos[i].Dot(rel) / (rsun * Math.Max(rel.Len, 1)), -1, 1);    // Sonne→Körper · Körper←Kamera
                    double flux = 2.0 / 3 * Math.PI * dd.Alb[i] * irr * Math.Pow(dd.Size[i] / Unit, 2) * Astro.LambertPhase(Math.Acos(-cosA));
                    float f = Vis(flux, Math.Max(d, 1e-6), false);
                    if (dd.Group[i] == 8) f *= 0.35f;
                    PutDot(D, n0 + i, rs, dd.Col[i] * f);
                }
            });
            nd += cnt;
        }
        r.SolarDotCount = nd;
        S[5 * 4] = nd;

        // --- für die Oberfläche
        Array.Copy(_st.Pos, _uiState.Pos, B.Count);
        _uiCam = cam;
        if (!overlay) return null;
        return BuildOverlay(cam, center, fw, right, up, tan, aspect, w, h, items);
    }

    /// <summary>
    /// Standpunkt: Ort aus Breite/Länge im Körpersystem (dreht sich mit), Blick aus Azimut/Höhe im Horizontsystem.
    /// Beim Betreten: Monde schauen zu ihrem Planeten (er steht dort hoch am Himmel), Planeten in einen Sonnenuntergang.
    /// </summary>
    DVec SurfaceCamera(out DVec dir, out DVec upW)
    {
        int i = Focus; var b = B[i]; var P = _st.Pos;
        DVec ex = _st.Ex[i], ey = _st.Ey[i], ez = _st.Ez[i];
        DVec Loc(DVec w) => new DVec(w.Dot(ex), w.Dot(ey), w.Dot(ez));
        DVec World(DVec l) => ex * l.X + ey * l.Y + ez * l.Z;
        if (!_sInit)
        {
            _sInit = true;
            var sunL = Loc((P[0] - P[i]).Norm);
            DVec n;
            if (b.Kind == BodyKind.Moon && b.Parent > 0)
            {
                var tp = Loc((P[b.Parent] - P[i]).Norm);
                var side = sunL - tp * sunL.Dot(tp); side = side.Len < 1e-6 ? new DVec(0, 1, 0) : side.Norm;
                n = (tp * Math.Cos(62 * Astro.Deg) + side * Math.Sin(62 * Astro.Deg)).Norm;    // Planet ≈ 28° über dem Horizont
                _lookAt = b.Parent; _lookTilt = -0.2;
            }
            else
            {
                // östlich des Unterpunkts der Sonne, kurz vor dem Abend-Terminator, in mittleren Breiten → Sonnenuntergang
                var eastL = sunL.Cross(new DVec(0, 1, 0)); eastL = eastL.Len < 1e-6 ? new DVec(0, 0, 1) : eastL.Norm;
                n = (sunL * Math.Cos(83 * Astro.Deg) + eastL * Math.Sin(83 * Astro.Deg)).Norm;
                n = (n * Math.Cos(25 * Astro.Deg) + new DVec(0, 1, 0) * Math.Sin(25 * Astro.Deg)).Norm;
                _lookAt = 0;
            }
            _sLat = Math.Asin(Math.Clamp(n.Y, -1, 1)); _sLon = Math.Atan2(n.Z, n.X);
        }
        var nl = new DVec(Math.Cos(_sLat) * Math.Cos(_sLon), Math.Sin(_sLat), Math.Cos(_sLat) * Math.Sin(_sLon));
        var N = World(nl);
        // Radius am Standort: Abplattung bzw. Halbachsen des unregelmäßigen Körpers (+ Puffer für dessen Beulen)
        double rs = b.Surf is PrimSieb.Solar.Surf.Irregular or PrimSieb.Solar.Surf.Nucleus
            ? b.R / Math.Sqrt(Math.Pow(nl.X / b.Ax, 2) + Math.Pow(nl.Y / b.Ay, 2) + Math.Pow(nl.Z / b.Az, 2)) + 0.12 * b.R * b.Ay
            : b.R * (1 - b.Flat * nl.Y * nl.Y);
        var cam = P[i] + N * (rs + _sAlt);
        var east = ey.Cross(N); east = east.Len < 1e-9 ? ex : east.Norm;
        var northW = N.Cross(east);
        if (_lookAt >= 0)
        {
            var d = (P[_lookAt] - cam).Norm;
            _sEl = Math.Asin(Math.Clamp(d.Dot(N), -1, 1)) - (_lookAt == 0 ? 0.04 : 0.0) + _lookTilt; _lookTilt = 0;
            _sAz = Math.Atan2(d.Dot(east), d.Dot(northW));
            _lookAt = -1;
        }
        dir = (northW * (Math.Cos(_sEl) * Math.Cos(_sAz)) + east * (Math.Cos(_sEl) * Math.Sin(_sAz)) + N * Math.Sin(_sEl)).Norm;
        upW = N;
        _dist = rs + _sAlt;
        return cam;
    }

    // ---------------------------------------------------------------- Missionen
    /// <summary>Gewählte Mission (Flugspur, Kapitel); Autopilot: Zeitraffer und Kamera folgen den Phasen.</summary>
    public Mission ActiveMission { get; private set; }
    public bool Autopilot;
    public int MissionPhase { get; private set; } = -1;
    public event Action<int> PhaseChanged;
    double _apDist = double.NaN;
    public void SetMission(Mission m, bool start)
    {
        lock (Lock)
        {
            ActiveMission = m; MissionPhase = -2; _apDist = double.NaN;
            if (m == null) { Autopilot = false; return; }
            if (start) { Jd = m.Phases[0].Jd - 2.0 / 1440; Paused = false; Autopilot = true; OnSurface = false; _fov = 50; }
        }
    }
    /// <summary>Zu einer Phase springen (Zeit setzen); der Autopilot übernimmt Kamera und Tempo.</summary>
    public void GotoPhase(int k)
    {
        lock (Lock) { if (ActiveMission == null) return; Jd = ActiveMission.Phases[k].Jd + 1e-6; MissionPhase = -2; Autopilot = true; Paused = false; }
    }
    void StepAutopilot(double dt)
    {
        var m = ActiveMission;
        if (m == null) return;
        int k = m.PhaseAt(Jd);
        if (k != MissionPhase)
        {
            bool first = MissionPhase == -2;
            MissionPhase = k;
            PhaseChanged?.Invoke(k);
            if (Autopilot && k >= 0)
            {
                var ph = m.Phases[k];
                Rate = ph.Rate;
                int target = SolarCatalog.Find(ph.Look)?.Index ?? m.Craft;
                OnSurface = false;
                // Blickwinkel je Phase: Körper von der Tagseite, Raumschiff auf langen Wegen von „oben“ (Bahn in der Ebene sichtbar)
                double yaw1 = _yaw, pitch1 = _pitch;
                if (target != m.Craft) { yaw1 = SunYaw(target) + 0.6; pitch1 = 0.3; }
                else if (ph.Dist >= 50_000) pitch1 = 1.2;
                yaw1 = _yaw + Math.IEEERemainder(yaw1 - _yaw, 2 * Math.PI);
                if (first) { Focus = target; Selected = target; _dist = ph.Dist; _yaw = yaw1; _pitch = pitch1; _flyTo = -1; SelectionChanged?.Invoke(target); }
                else
                {
                    Selected = target; _flyFrom = Focus; _flyTo = target; _flyT = 0; _flyD0 = _dist; _flyD1 = ph.Dist; _flyStart = _uiCam; _flyLinear = false;
                    _flyYaw0 = _yaw; _flyYaw1 = yaw1; _flyPitch0 = _pitch; _flyPitch1 = pitch1; _flyDur = 2.5; SelectionChanged?.Invoke(target);
                }
                _apDist = ph.Dist;
            }
        }
        // Abstand je Phase weich nachführen (nicht während eines Flugs)
        if (Autopilot && !Flying && !double.IsNaN(_apDist) && !OnSurface)
            _dist = Math.Exp(Math.Log(_dist) + (Math.Log(_apDist) - Math.Log(_dist)) * Math.Min(1, dt * 1.2));
    }
    /// <summary>Benutzer zoomt selbst: Autopilot hält den Abstand nicht mehr fest.</summary>
    void UserZoomed() => _apDist = double.NaN;

    /// <summary>Flugspur: Orte der Mission relativ zum Bezugskörper (bis jetzt durchgezogen, Rest gestrichelt).</summary>
    void AddTrail(SolarOverlay.Snapshot sn, Func<DVec, (double x, double y, double z)?> proj, double w, double h)
    {
        var m = ActiveMission;
        if (m == null) return;
        var center = SolarCatalog.Find(m.Trail);
        var cNow = _st.Pos[center.Index];
        var past = new List<Point>(); var future = new List<Point>();
        void Flush(List<Point> pts, bool done)
        {
            if (pts.Count > 1) sn.Paths.Add(new SolarOverlay.Path { Pts = pts.ToArray(), Col = Color.FromRgb(255, 196, 120), Alpha = done ? 0.9 : 0.35, Thick = done ? 1.8 : 1.0, Dash = !done });
            pts.Clear();
        }
        foreach (var s in m.Seg)
        {
            if (s.t1 - s.t0 > 365 * 50) continue;                          // ewiger Ruheabschnitt (Rover, Sonde im All)
            int n = Math.Clamp((int)((s.t1 - s.t0) * 24), 24, 160);
            for (int k = 0; k <= n; k++)
            {
                double t = s.t0 + (s.t1 - s.t0) * k / n;
                var rel = s.f(t) - Ephem.Abs(center, t);
                var pr = proj(cNow + rel);
                bool done = t <= Jd;
                var list = done ? past : future;
                if (!done && past.Count > 0) { Flush(past, true); }
                if (pr is { } v && Math.Abs(v.x) < w * 20 && Math.Abs(v.y) < h * 20) list.Add(new Point(v.x, v.y));
                else Flush(list, done);
            }
        }
        Flush(past, true); Flush(future, false);
    }

    /// <summary>Ebene der echten Oberflächenkarte (SolarTextures) für einen Körper, −1 = prozedural.</summary>
    static int TexSlice(Body b) => b.Name switch
    {
        "Merkur" => SolarTextures.Mercury, "Venus" => SolarTextures.VenusClouds, "Erde" => SolarTextures.EarthDay, "Mond" => SolarTextures.Moon, "Mars" => SolarTextures.Mars,
        "Jupiter" => SolarTextures.Jupiter, "Saturn" => SolarTextures.Saturn, "Uranus" => SolarTextures.Uranus, "Neptun" => SolarTextures.Neptune, _ => -1,
    };
    static readonly Vector3 Gc = Astro.EqToEcl(266.405, -28.936).ToShader(), Gnp = Vector3.Normalize(Astro.EqToEcl(192.859, 27.128).ToShader() - Gc * Vector3.Dot(Astro.EqToEcl(192.859, 27.128).ToShader(), Gc));
    /// <summary>Sternfarbe aus B−V über die Farbtemperatur (Schwarzkörper, auf Helligkeit 1 normiert).</summary>
    static Vector3 StarColor(float bv)
    {
        double T = Math.Clamp(SolarTextures.TempFromBV(bv), 2000, 30000) / 100;
        double rr = T <= 66 ? 1 : 1.2929 * Math.Pow(T - 60, -0.1332), gg = T <= 66 ? 0.3901 * Math.Log(T) - 0.6318 : 1.1299 * Math.Pow(T - 60, -0.0755), bb = T >= 66 ? 1 : T <= 19 ? 0 : 0.5432 * Math.Log(T - 10) - 1.1963;
        var c = new Vector3((float)Math.Clamp(rr, 0, 1), (float)Math.Clamp(gg, 0, 1), (float)Math.Clamp(bb, 0, 1));
        c *= c;
        float l = 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;
        return c / Math.Max(l, 0.05f);
    }

    /// <summary>
    /// Raumfahrzeuge: Modell je Missionsabschnitt (Größe ändert sich mit), Ausrichtung – am Boden senkrecht, Antennensonden zur Erde,
    /// Webb mit dem Sonnenschild zur Sonne, die ISS quer zur Flugrichtung, sonst die Längsachse in Flugrichtung.
    /// </summary>
    readonly Dictionary<int, DVec> _craftGround = new();
    Func<DVec[], (DVec cam, DVec look, DVec up)> _photo;
    /// <summary>
    /// Kamera für das Bild einer Missionsphase: Fahrzeug von nah (am Boden im Horizontsystem, im All mit dem Himmelskörper
    /// dahinter) oder „über die Schulter“ des Fahrzeugs auf das Ziel; ferne Ziele von der Tagseite.
    /// </summary>
    public void SetupPhoto(Mission m, int k)
    {
        lock (Lock)
        {
            var ph = m.Phases[k];
            int craft = m.Craft, look = SolarCatalog.Find(ph.Look)?.Index ?? craft;
            int earth = SolarCatalog.Find("Erde").Index, moon = SolarCatalog.Find("Mond").Index, mars = SolarCatalog.Find("Mars").Index;
            Focus = look; Selected = look; OnSurface = false; _flyTo = -1; ActiveMission = m; Autopilot = false;
            _photo = P =>
            {
                var c = P[craft];
                double rc = B[craft].R;
                int near = earth; double alt = double.MaxValue;
                foreach (int b in new[] { earth, moon, mars }) { double a = (c - P[b]).Len - B[b].R; if (a < alt) { alt = a; near = b; } }
                var sun = (P[0] - c).Norm;
                if (look == craft || alt < 30)
                {
                    var up = (c - P[near]).Norm;
                    if (alt < 30)
                    {
                        // am Boden: Kamera auf der Sonnenseite in Augenhöhe, Fahrzeug füllt das Bild, Horizont sichtbar
                        var hs = sun - up * sun.Dot(up); hs = hs.Len < 1e-6 ? up.Cross(DVec.UnitZ).Norm : hs.Norm;
                        var side = up.Cross(hs);
                        double ground = alt < 0.2 ? Math.Max(alt, 0) : 0;
                        var dir = (hs * 0.85 + side * 0.5).Norm;
                        var camP = c + dir * rc * 4.5 + up * (alt < 0.2 ? 0.0017 - ground + rc * 0.1 : rc * 1.2);
                        return (camP, c + up * rc * 0.1, up);
                    }
                    // im All: Himmelskörper hinter dem Fahrzeug, Kamera halb zur Sonne gedreht (Fahrzeug beleuchtet)
                    int bg = (c - P[moon]).Len < 80_000 ? moon : (c - P[earth]).Len < 2e6 ? earth : near;
                    var away = (c - P[bg]).Norm;
                    var d2 = (away * 0.5 + sun * 0.85 + away.Cross(DVec.UnitZ).Norm * 0.3).Norm;
                    return (c + d2 * rc * 2.8, c, DVec.UnitZ);
                }
                double dB = (c - P[look]).Len;
                if (dB < 60 * B[look].R && dB > B[look].R * 1.0005)
                {
                    // über die Schulter: Fahrzeug vorne, Ziel dahinter
                    var to = (P[look] - c).Norm; var side = to.Cross(DVec.UnitZ); side = side.Len < 1e-6 ? new DVec(1, 0, 0) : side.Norm;
                    var camPos = c - to * rc * 6 + side * rc * 2.5 + to.Cross(side) * rc * 1.2;
                    return (camPos, c + to * Math.Min(dB * 0.5, rc * 400), DVec.UnitZ);
                }
                // fernes Ziel: von der Tagseite, Abstand der Phase
                var sdir = (P[0] - P[look]); sdir = sdir.Len < 1 ? new DVec(1, 0, 0) : sdir.Norm;
                var off = OrbitMath.Rot(sdir, DVec.UnitZ.Cross(sdir).Len < 1e-6 ? new DVec(1, 0, 0) : sdir.Cross(DVec.UnitZ).Norm.Cross(sdir).Norm, 0.0);
                var o2 = (sdir * Math.Cos(0.6) + sdir.Cross(DVec.UnitZ).Norm * Math.Sin(0.6) + DVec.UnitZ * 0.25).Norm;
                return (P[look] + o2 * Math.Min(ph.Dist, B[look].Bound * (B[look].RingOut > 0 ? 7.5 : 4.5)), P[look], DVec.UnitZ);
            };
        }
    }
    public void ClearPhoto() { lock (Lock) _photo = null; }
    void UpdateCraft(double jd)
    {
        var P = _st.Pos;
        int earth = SolarCatalog.Find("Erde").Index, moon = SolarCatalog.Find("Mond").Index, mars = SolarCatalog.Find("Mars").Index;
        foreach (var b in B)
        {
            if (b.Surf != PrimSieb.Solar.Surf.Craft) continue;
            var m = b.Orbit?.Mission;
            var (model, plume) = m != null ? m.ModelAt(jd) : (Craft.ISS, false);
            b.Var = model + (plume ? 0.5f : 0f);
            b.R = Craft.Radius(model, plume);
            var p = P[b.Index];
            // nächster großer Körper (Boden?) und der Körper, um den es gerade fliegt
            int near = earth; double alt = double.MaxValue;
            foreach (int c in new[] { earth, moon, mars }) { double a = (p - P[c]).Len - B[c].R; if (a < alt) { alt = a; near = c; } }
            int dom = (p - P[moon]).Len < 66_000 ? moon : (p - P[earth]).Len < 1.5e6 ? earth : (p - P[mars]).Len < 6e5 ? mars : 0;
            DVec Vel()
            {
                const double h = 1e-4;
                DVec At(double t) => m != null ? m.At(t) : Ephem.Abs(b, t);
                return (At(jd + h) - At(jd - h)) - (Ephem.Abs(B[dom], jd + h) - Ephem.Abs(B[dom], jd - h));
            }
            var up = (p - P[near]).Norm;
            DVec ey, exh;
            if (model == Craft.ISS) { ey = up; var v = Vel(); exh = up.Cross(v.Len > 0 ? v.Norm : new DVec(1, 0, 0)); }
            else if (alt < 5 || model == Craft.Rover || (model == Craft.LM && alt < 60)) { ey = up; exh = up.Cross(DVec.UnitZ); }
            else if (model is Craft.Voyager or Craft.Cassini or Craft.NewHorizons) { ey = (P[earth] - p).Norm; exh = ey.Cross(DVec.UnitZ); }
            else if (model == Craft.Webb) { ey = (p - P[0]).Norm; exh = ey.Cross(DVec.UnitZ); }
            else { var v = Vel(); ey = v.Len > 1e-9 ? v.Norm : up; exh = ey.Cross(up); }
            var ex = exh.Len < 1e-6 ? ey.Cross(new DVec(1, 0, 0)).Norm : exh.Norm;
            _st.Ex[b.Index] = ex; _st.Ey[b.Index] = ey; _st.Ez[b.Index] = ey.Cross(ex);
            _craftGround[b.Index] = alt < 30 ? up : DVec.Zero;
        }
    }

    static double SmoothStep(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
    static void Put(float[] S, int i, Vector3 v, float w) { S[i * 4] = v.X; S[i * 4 + 1] = v.Y; S[i * 4 + 2] = v.Z; S[i * 4 + 3] = w; }
    static void PutDot(float[] D, int i, Vector3 p, Vector3 c, float glow = 0) { int o = i * 8; D[o] = p.X; D[o + 1] = p.Y; D[o + 2] = p.Z; D[o + 3] = 0; D[o + 4] = c.X; D[o + 5] = c.Y; D[o + 6] = c.Z; D[o + 7] = glow; }

    public static string SpeedName(double kms) => kms switch
    {
        <= 0 => "Kamerafahrt",
        < 100 => $"{kms:0.#} km/s",
        < Astro.C * 0.99 => $"{kms:#,0} km/s",
        < Astro.C * 1.01 => "Lichtgeschwindigkeit",
        _ => $"{kms / Astro.C:#,0}-facher Lichtgeschwindigkeit",
    };

    /// <summary>Drehung Shader-Welt → Himmelsfunktion: galaktischer Nordpol und Zentrum an die Stellen der Milchstraße im Shader.</summary>
    static readonly (Vector3, Vector3, Vector3) SkyRotation = BuildSky();
    static (Vector3, Vector3, Vector3) BuildSky()
    {
        var gc = Astro.EqToEcl(266.405, -28.936).ToShader(); var gnp = Astro.EqToEcl(192.859, 27.128).ToShader();
        gc = Vector3.Normalize(gc - gnp * Vector3.Dot(gc, gnp));
        var a3 = Vector3.Cross(gc, gnp);
        var bc = new Vector3(-0.97392f, -0.13287f, 0.18390f); var bn = new Vector3(-0.01381f, -0.77434f, -0.63261f);
        bc = Vector3.Normalize(bc - bn * Vector3.Dot(bc, bn));
        var b3 = Vector3.Cross(bc, bn);
        // R = Σ b_k a_kᵀ
        Vector3 Row(int i) { float Bi(Vector3 v) => i == 0 ? v.X : i == 1 ? v.Y : v.Z; return gc * Bi(bc) + gnp * Bi(bn) + a3 * Bi(b3); }
        return (Row(0), Row(1), Row(2));
    }

    // ================================================================ Einblendung
    SolarOverlay.Snapshot BuildOverlay(DVec cam, DVec center, Vector3 fw, Vector3 right, Vector3 up, double tan, double aspect, int w, int h, List<Item> items)
    {
        var sn = new SolarOverlay.Snapshot { W = w, H = h, Selected = Selected, FlightInfo = FlightInfo };
        (double x, double y, double z)? Proj(DVec p)
        {
            var v = (p - cam).ToShader(1 / Unit);
            double z = Vector3.Dot(v, fw);
            if (z <= 1e-9) return null;
            double x = Vector3.Dot(v, right) / (z * tan * aspect), y = Vector3.Dot(v, up) / (z * tan);
            return ((x + 1) / 2 * w, (1 - y) / 2 * h, z);
        }
        var P = _st.Pos;
        double pixAng = 2 * tan / h;
        // Bahnen
        if (ShowOrbits && !OnSurface)
        {
            foreach (var b in B)
            {
                if (b.Orbit == null || b.Index == 0) continue;
                bool isSel = b.Index == Selected || b.Index == Focus;
                bool show = b.Kind switch
                {
                    BodyKind.Planet => true,
                    BodyKind.Dwarf => true,
                    BodyKind.Moon => (cam - P[b.Parent]).Len < Math.Abs(b.Orbit.A) * 60 || isSel,
                    BodyKind.Probe => isSel && b.Orbit.Kind == Orbit.K.Kepler,
                    BodyKind.Asteroid or BodyKind.Comet => ShowSmallOrbits || isSel,
                    _ => false,
                };
                if (!show) continue;
                // Kamera sitzt praktisch auf dieser Bahn (z. B. nahe der Erde): Linie liefe quer durchs Bild
                if (b.Orbit.Kind != Orbit.K.Radial && (cam - P[b.Index]).Len < 0.03 * Math.Abs(b.Orbit.Kind == Orbit.K.Jpl ? b.Orbit.A * Astro.AU : b.Orbit.A)) continue;
                if (b.Kind == BodyKind.Moon && Math.Abs(b.Orbit.A) / Math.Max((cam - P[b.Parent]).Len, 1) / pixAng < 6) continue;   // zu klein im Bild
                double per = Ephem.Period(b);
                double step = double.IsInfinity(per) ? 30 : Math.Max(per / 720, 1.0 / 1440);
                if (!_orbitCache.TryGetValue(b.Index, out var oc) || Math.Abs(oc.jd - Jd) > step)
                    _orbitCache[b.Index] = oc = (Jd, Ephem.OrbitPath(b, Jd, b.Kind == BodyKind.Comet || b.Orbit.E > 0.3 ? 360 : 240));
                var basePos = b.Parent >= 0 ? P[b.Parent] : DVec.Zero;
                var pts = new List<Point>(); var segs = new List<Point[]>();
                foreach (var q in oc.pts)
                {
                    var pr = Proj(basePos + q);
                    if (pr is { } v && Math.Abs(v.x) < w * 20 && Math.Abs(v.y) < h * 20) pts.Add(new Point(v.x, v.y));
                    else if (pts.Count > 1) { segs.Add(pts.ToArray()); pts.Clear(); }
                    else pts.Clear();
                }
                if (pts.Count > 1) segs.Add(pts.ToArray());
                var col = KindColor(b.Kind);
                // nah an einem Planeten: Bahnen der übrigen Sonnensystem-Körper fast ausblenden (liefen sonst quer durchs Bild)
                double fade = isSel || b.Kind == BodyKind.Moon ? 1 : 0.15 + 0.85 * SmoothStep(2e6, 4e7, _dist);
                foreach (var sg in segs) sn.Paths.Add(new SolarOverlay.Path { Pts = sg, Col = col, Alpha = (isSel ? 0.75 : b.Kind == BodyKind.Moon ? 0.28 : 0.32) * fade, Thick = isSel ? 1.6 : 1.0 });
            }
        }
        AddTrail(sn, Proj, w, h);
        // Markierungen
        foreach (var b in B)
        {
            var pr = Proj(P[b.Index]);
            if (pr is not { } v) continue;
            if (v.x < -50 || v.y < -50 || v.x > w + 50 || v.y > h + 50) continue;
            double d = (P[b.Index] - cam).Len;
            double rpx = b.Rendered ? b.Bound / Math.Max(d, 1e-9) / pixAng : 0;
            bool isSel = b.Index == Selected;
            bool show = b.Kind switch
            {
                BodyKind.Star or BodyKind.Planet => true,
                BodyKind.Dwarf => ShowSmallOrbits || d < 15 * Astro.AU || cam.Len > 25 * Astro.AU,
                BodyKind.Moon => (b.Parent == Focus || b.Parent == B[Focus].Parent || b.Index == Focus) && ParentSep(b, cam, pixAng) > 18,
                BodyKind.Comet => (P[b.Index].Len < 6 * Astro.AU) || ShowSmallOrbits,
                BodyKind.Asteroid => ShowSmallOrbits || d < 0.3 * Astro.AU,
                BodyKind.Probe => ActiveMission?.Craft == b.Index || (b.Parent == 0 ? ShowSmallOrbits : (b.Parent == Focus && ParentSep(b, cam, pixAng) > 18)),
                BodyKind.Stream => ShowSmallOrbits,
                _ => false,
            };
            if (!show && !isSel) continue;
            if (b.Index == Focus && rpx > 40) continue;                  // großes Ziel braucht keine Markierung
            // nicht hinter einem großen Körper
            bool hidden = false;
            foreach (var it in items)
            {
                if (it.I == b.Index || it.Px < 3 || it.D >= d) continue;
                var bb = B[it.I];
                var c = it.Rel; var dir = (P[b.Index] - cam).Norm;
                double tc = c.Dot(dir);
                if (tc > 0 && (c - dir * tc).Len < bb.Bound * (it.I == Focus && OnSurface ? 0.9995 : 0.98)) { hidden = true; break; }
            }
            if (hidden) continue;
            sn.Marks.Add(new SolarOverlay.Mark { Index = b.Index, X = v.x, Y = v.y, Rpx = rpx, Name = b.Name, Kind = b.Kind, Col = KindColor(b.Kind), Label = ShowLabels || isSel });
        }
        // Maßstab: runde Länge, die ≈ 120 Pixel lang ist (am Abstand des Ziels)
        double dc = (center - cam).Len;
        double kmPerPx = dc * pixAng;
        double want = kmPerPx * 120, mag = Math.Pow(10, Math.Floor(Math.Log10(want)));
        double nice = new[] { 1, 2, 5, 10 }.Select(k => k * mag).Last(k => k <= want * 1.0001);
        sn.ScalePx = nice / kmPerPx; sn.ScaleText = Astro.Km(nice);
        return sn;
    }

    double ParentSep(Body b, DVec cam, double pixAng)
    {
        var P = _st.Pos;
        double d = (P[b.Index] - cam).Len;
        return (P[b.Index] - P[b.Parent]).Len / Math.Max(d, 1) / pixAng;
    }

    public static Color KindColor(BodyKind k) => k switch
    {
        BodyKind.Star => Color.FromRgb(255, 214, 120),
        BodyKind.Planet => Color.FromRgb(120, 190, 255),
        BodyKind.Dwarf => Color.FromRgb(190, 160, 255),
        BodyKind.Moon => Color.FromRgb(170, 200, 210),
        BodyKind.Asteroid => Color.FromRgb(210, 170, 120),
        BodyKind.Comet => Color.FromRgb(120, 240, 210),
        BodyKind.Probe => Color.FromRgb(255, 140, 120),
        _ => Color.FromRgb(255, 230, 120),
    };
}

/// <summary>
/// 3D-Ansicht des Sonnensystems: eigene Renderschleife (Thread) mit Solar.hlsl, Bild als WriteableBitmap, darüber
/// Bahnen, Markierungen und Namen (WPF).
/// Kamera: kreist um das gewählte Ziel (Ziehen dreht, Mausrad zoomt von knapp über der Oberfläche bis Lichtjahre),
/// Doppelklick fliegt hin – als Kamerafahrt oder mit fester Reisegeschwindigkeit (z. B. Licht).
/// </summary>
public sealed class SolarView : Grid
{
    public readonly SolarScene Sc = new();
    long _lastInput;
    readonly Image _img = new() { Stretch = Stretch.UniformToFill };
    readonly SolarOverlay _ov = new() { IsHitTestVisible = false };
    WriteableBitmap _bmp;
    Thread _thread;
    volatile bool _stop, _active;
    int _w = 960, _h = 600;
    public string Error { get; private set; }
    public SolarView()
    {
        Background = Brushes.Black;
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.Linear);
        Children.Add(_img); Children.Add(_ov);
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, _) =>
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _w = Math.Max(320, (int)(ActualWidth * dpi.DpiScaleX)) / 4 * 4;
            _h = Math.Max(200, (int)(ActualHeight * dpi.DpiScaleY)) / 4 * 4;
        };
        Point drag = default; bool dragging = false, moved = false;
        MouseLeftButtonDown += (_, e) =>
        {
            Focus();
            if (e.ClickCount == 2) { int k = Pick(e.GetPosition(this)); if (k >= 0) Sc.FlyTo(k); return; }
            drag = e.GetPosition(this); dragging = true; moved = false; CaptureMouse();
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (dragging && !moved) { int k = Pick(e.GetPosition(this)); if (k >= 0) Sc.Select(k); }
            dragging = false; ReleaseMouseCapture();
        };
        MouseMove += (_, e) =>
        {
            var p = e.GetPosition(this);
            if (dragging)
            {
                if ((p - drag).Length > 3) moved = true;
                if (!moved) return;
                Sc.Rotate(-(p.X - drag.X) * 0.006, (p.Y - drag.Y) * 0.005); _lastInput = Environment.TickCount64;
                drag = p;
                return;
            }
            int k = Pick(p);
            _ov.Hover = k;
            Cursor = k >= 0 ? Cursors.Hand : Cursors.SizeAll;
        };
        MouseLeave += (_, _) => _ov.Hover = -1;
        MouseWheel += (_, e) => { Sc.Zoom(Math.Pow(0.9985, e.Delta)); _lastInput = Environment.TickCount64; };
        KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Add: case Key.OemPlus: Sc.Zoom(0.8); break;
                case Key.Subtract: case Key.OemMinus: Sc.Zoom(1.25); break;
                case Key.Left: Sc.Rotate(0.05, 0); break;
                case Key.Right: Sc.Rotate(-0.05, 0); break;
                case Key.Up: Sc.Rotate(0, 0.05); break;
                case Key.Down: Sc.Rotate(0, -0.05); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    public bool Active
    {
        get => _active;
        set
        {
            _active = value;
            if (value && _thread == null) { _stop = false; _thread = new Thread(Loop) { IsBackground = true, Name = "Sonnensystem-3D" }; _thread.Start(); }
            if (!value && _thread != null) { _stop = true; _thread = null; }
        }
    }

    // ================================================================ Auswahl
    int Pick(Point p)
    {
        var sn = _ov.Snap;
        if (sn == null || ActualWidth < 10) return -1;
        var (sx, sy, ox, oy) = _ov.Map(sn.W, sn.H, ActualWidth, ActualHeight);
        int best = -1; double bd = 15;
        foreach (var m in sn.Marks)
        {
            double x = m.X * sx + ox, y = m.Y * sy + oy;
            double d = Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y)) - m.Rpx * sx;
            double lim = m.Rpx * sx > 6 ? 0 : 12;
            if (d < lim && d < bd + (m.Kind <= BodyKind.Planet ? 4 : 0)) { bd = d; best = m.Index; }
            if (d < 0 && m.Rpx * sx > 6) { best = m.Index; bd = d; }
        }
        return best;
    }

    void Loop()
    {
        SingRenderer r = null;
        try
        {
            r = new SingRenderer(-1, false);
            SolarTextures.TryGet();                                          // Karten und Sterne im Hintergrund laden
            int w = 0, h = 0; byte[] buf = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double last = sw.Elapsed.TotalSeconds, frameStart = 0;
            Sc.Prepare();
            while (!_stop)
            {
                // 60 Bilder/s bei Bewegung (Flug, Eingabe, schneller Zeitraffer), sonst 30 – spart im Ruhezustand die Hälfte der GPU-Last
            bool moving = Sc.Flying || Environment.TickCount64 - _lastInput < 1500 || (!Sc.Paused && Math.Abs(Sc.Rate) > 1.0 / 1440);
            double wait = (moving ? 1 / 60.0 : 1 / 30.0) - (sw.Elapsed.TotalSeconds - frameStart);
                if (wait > 0.002) Thread.Sleep((int)(wait * 1000));
                frameStart = sw.Elapsed.TotalSeconds;
                if (w != _w || h != _h) { w = _w; h = _h; r.Resize(w, h, false); buf = new byte[r.OutW * r.OutH * 4]; }
                if (!r.SolarHasTex && SolarTextures.TryGet() is { } tx) r.UploadSolarTextures(tx);
                double t = sw.Elapsed.TotalSeconds, dt = Math.Min(t - last, 0.1); last = t;
                var s = SolarScene.NewLook();
                SolarOverlay.Snapshot snap;
                lock (Sc.Lock)
                {
                    if (!Sc.Paused) Sc.Jd = Math.Clamp(Sc.Jd + Sc.Rate * dt, 2378496.5, 2524593.5);     // 1800 … 2200
                    snap = Sc.Frame(r, s, dt, w, h, true);
                }
                r.Render(s, buf);
                var copy = buf;
                Dispatcher.Invoke(() =>
                {
                    if (_bmp == null || _bmp.PixelWidth != r.OutW || _bmp.PixelHeight != r.OutH)
                    { _bmp = new WriteableBitmap(r.OutW, r.OutH, 96, 96, PixelFormats.Bgra32, null); _img.Source = _bmp; }
                    _bmp.WritePixels(new Int32Rect(0, 0, r.OutW, r.OutH), copy, r.OutW * 4, 0);
                    _ov.Snap = snap; _ov.InvalidateVisual();
                });
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrimSieb", "fehler.log"), $"{DateTime.Now}: Sonnensystem-3D: {ex}" + Environment.NewLine); } catch { }
        }
        finally { r?.Dispose(); }
    }

}

/// <summary>Bahnen, Markierungen, Namen und Maßstab über dem gerenderten Bild.</summary>
public sealed class SolarOverlay : FrameworkElement
{
    public sealed class Mark { public int Index; public double X, Y, Rpx; public string Name; public BodyKind Kind; public Color Col; public bool Label; }
    public sealed class Path { public Point[] Pts; public Color Col; public double Alpha, Thick; public bool Dash; }
    public sealed class Snapshot
    {
        public int W, H, Selected;
        public readonly List<Mark> Marks = new();
        public readonly List<Path> Paths = new();
        public double ScalePx; public string ScaleText, FlightInfo;
    }
    public Snapshot Snap;
    int _hover = -1;
    public int Hover { get => _hover; set { if (_hover != value) { _hover = value; InvalidateVisual(); } } }
    readonly Dictionary<(string, double, Color), FormattedText> _txt = new();
    readonly Dictionary<Color, Pen> _pens = new();

    /// <summary>Bildpunkte des Renderbilds → Element (wie Stretch.UniformToFill).</summary>
    public (double sx, double sy, double ox, double oy) Map(int w, int h, double W, double H)
    {
        double s = Math.Max(W / w, H / h);
        return (s, s, (W - w * s) / 2, (H - h * s) / 2);
    }

    FormattedText Txt(string t, double size, Color c)
    {
        if (_txt.TryGetValue((t, size, c), out var f)) return f;
        if (_txt.Count > 600) _txt.Clear();
        f = new FormattedText(t, Loc.Culture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size,
                              new SolidColorBrush(c), 1.0);
        return _txt[(t, size, c)] = f;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var sn = Snap;
        if (sn == null || ActualWidth < 10) return;
        var (sx, sy, ox, oy) = Map(sn.W, sn.H, ActualWidth, ActualHeight);
        Point M(double x, double y) => new(x * sx + ox, y * sy + oy);
        foreach (var p in sn.Paths)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(M(p.Pts[0].X, p.Pts[0].Y), false, false);
                for (int i = 1; i < p.Pts.Length; i++) c.LineTo(M(p.Pts[i].X, p.Pts[i].Y), true, false);
            }
            g.Freeze();
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * p.Alpha), p.Col.R, p.Col.G, p.Col.B)), p.Thick);
            if (p.Dash) pen.DashStyle = new DashStyle(new[] { 3.0, 4.0 }, 0);
            pen.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
        foreach (var m in sn.Marks)
        {
            var c = M(m.X, m.Y);
            double rr = m.Rpx * sx;
            bool sel = m.Index == sn.Selected, hov = m.Index == _hover;
            var col = m.Col;
            var brush = new SolidColorBrush(Color.FromArgb((byte)(sel || hov ? 255 : 190), col.R, col.G, col.B));
            if (rr < 5)
            {
                var pen = new Pen(brush, sel ? 1.6 : 1.1);
                dc.DrawEllipse(null, pen, c, 5.5, 5.5);
            }
            if (sel)
            {
                // Eckklammern um das gewählte Objekt
                double a = Math.Max(rr + 6, 11), l = Math.Min(a * 0.5, 9);
                var pen = new Pen(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), 1.4);
                foreach (var (dx, dy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
                {
                    var corner = new Point(c.X + dx * a, c.Y + dy * a);
                    dc.DrawLine(pen, corner, new Point(corner.X - dx * l, corner.Y));
                    dc.DrawLine(pen, corner, new Point(corner.X, corner.Y - dy * l));
                }
            }
            if (m.Label || hov)
            {
                var ft = Txt(Loc.T(m.Name), m.Kind <= BodyKind.Planet ? 12.5 : 11.5, Color.FromArgb((byte)(sel || hov ? 255 : 215), (byte)Math.Min(255, col.R + 40), (byte)Math.Min(255, col.G + 40), (byte)Math.Min(255, col.B + 40)));
                double off = Math.Max(rr, 5) * 0.75 + 7;
                var tp = new Point(c.X + off, c.Y - off - ft.Height * 0.4);
                dc.DrawText(ft, tp);
            }
        }
        // Maßstab unten links
        if (sn.ScalePx > 0)
        {
            double x0 = 18, y0 = ActualHeight - 22, len = sn.ScalePx * sx;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(200, 220, 230, 245)), 1.3);
            dc.DrawLine(pen, new Point(x0, y0), new Point(x0 + len, y0));
            dc.DrawLine(pen, new Point(x0, y0 - 4), new Point(x0, y0 + 4));
            dc.DrawLine(pen, new Point(x0 + len, y0 - 4), new Point(x0 + len, y0 + 4));
            dc.DrawText(Txt(sn.ScaleText, 11, Color.FromArgb(220, 220, 230, 245)), new Point(x0, y0 - 19));
        }
        if (!string.IsNullOrEmpty(sn.FlightInfo))
        {
            var ft = Txt(Loc.T(sn.FlightInfo), 13, Color.FromArgb(240, 255, 255, 255));
            var r = new Rect(ActualWidth / 2 - ft.Width / 2 - 14, 16, ft.Width + 28, ft.Height + 12);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(170, 10, 14, 24)), null, r, 8, 8);
            dc.DrawText(ft, new Point(r.X + 14, r.Y + 6));
        }
    }
}
