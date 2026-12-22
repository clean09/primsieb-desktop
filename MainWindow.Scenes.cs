using System.Windows;
using PrimSieb.Core;
using PrimSieb.Singularity;

namespace PrimSieb;

/// <summary>Singularität: Szenen „Loch frisst Riesenstern“ und „Pulsar Lich“ – Auswahl, Ablauf, Anzeige.</summary>
public partial class MainWindow
{
    readonly GiantStar _giant = new();
    readonly Pulsar _pulsar = new();
    volatile bool _giantAuto = true;
    double _giantSeek = double.NaN;                     // vom Regler gewünschter Ablauf (0 … 1), NaN = keiner
    bool _giantUiSync;
    double _bhTimeNow = 30;                              // Szenenzeit des Renderthreads (für die Startansicht eines Planeten)

    void InitScenes()
    {
        foreach (var n in new[] { "Normal · 192 × 384 Zellen", "Hoch · 288 × 576 Zellen", "Sehr hoch · 384 × 768 Zellen" }) CbBhHydroRes.Items.Add(n);
        CbBhHydroRes.SelectedIndex = 0;
        BhPulsar_Changed(null, null);
        BhScene_Changed(null, null);
    }

    int BhMode => BhSceneGiant?.IsChecked == true ? SingScene.ModeGiant : BhScenePulsar?.IsChecked == true ? SingScene.ModePulsar : SingScene.ModeHole;

    void BhScene_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton rb && rb.IsChecked != true) return;
        if (BhGiantPanel == null || BhSceneHint == null || CbBhSs == null || CbBhSs.Items.Count == 0) return;
        int m = BhMode;
        static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        BhHolePanel.Visibility = V(m == SingScene.ModeHole);
        BhGiantPanel.Visibility = V(m == SingScene.ModeGiant);
        BhPulsarPanel.Visibility = V(m == SingScene.ModePulsar);
        BhHoleSettings.Visibility = V(m != SingScene.ModePulsar);          // Loch und Scheibe: auch beim Riesenstern
        BhHoleObjects.Visibility = V(m != SingScene.ModePulsar);
        BhCockpit.Visibility = V(m != SingScene.ModePulsar && CkBhShip.IsChecked == true && BhShipCam == 2);
        BhSecMeteor.Visibility = V(m != SingScene.ModePulsar);
        BtnBhMeteor.Visibility = V(m != SingScene.ModePulsar);
        if (m == SingScene.ModePulsar && _meteorMode) BhMeteor_Click(null, null);
        BhSecScene.Header = m switch { SingScene.ModeGiant => "Riesenstern", SingScene.ModePulsar => "Pulsar Lich", _ => "Schwarzes Loch" };
        BhSceneHint.Text = m switch
        {
            SingScene.ModeGiant => "Der Stern füllt seine Roche-Grenze und verliert Gas über den Lagrange-Punkt L1. Die Bahn schrumpft, bis die Gezeitenkräfte ihn zerreißen: Die Trümmer werden zu Spaghetti gezogen, stürzen ein und lassen die Scheibe aufflackern. Maßstab stark verkürzt, Bahnbewegung im Zeitraffer.",
            SingScene.ModePulsar => "PSR B1257+12 „Lich“ (Jungfrau, ≈ 2300 Lichtjahre): Millisekunden-Pulsar mit den ersten entdeckten Exoplaneten (1992). Neutronenstern mit 1,4 Sonnenmassen und 11 km Radius, 160,8 Umdrehungen pro Sekunde. Die Strahlkegel winden sich durch die Lichtlaufzeit zu Spiralen; hinter dem Lichtzylinder (297 km) liegt die gewellte Stromschicht des Pulsarwinds. Abstände der Planeten stark verkürzt.",
            _ => "Kerr-Metrik: Frame-Dragging, abgeflachter Schatten, die Scheibe reicht bis zur spinabhängigen innersten Bahn – deutlich rechenintensiver.",
        };
        var v = BhViewLimits();
        var c = _bhSet; c.Distance = v.dist; c.Yaw = v.yaw; c.Pitch = v.pitch; c.Fov = v.fov;
        if (m == SingScene.ModePulsar) _meteors.Clear();
        BhStatus.Text = m switch
        {
            SingScene.ModeGiant => "Ein Überriese umkreist das Loch und wird Stück für Stück verschlungen – vom Gasstrom über L1 bis zur Spaghettifizierung.",
            SingScene.ModePulsar => "Pulsar Lich: ein rasend schnell drehender Neutronenstern, dessen Strahlkegel wie ein Leuchtturm über seine drei Planeten streichen.",
            _ => "Schwarzes Loch mit volumetrischer Akkretionsscheibe – jeder Lichtstrahl folgt der gekrümmten Raumzeit.",
        };
        BhSetting_Changed(null, null);
        BhDrawLaser();
    }

    int BhShipCam => BhShipChase?.IsChecked == true ? 1 : BhShipCockpit?.IsChecked == true ? 2 : 0;

    /// <summary>Kamera setzen: frei um das Loch, hinter dem Raumschiff oder im Cockpit (Maus dreht jeweils den Blick).</summary>
    void BhPlaceCamera(SingScene s, BhState cam, double time)
    {
        if (s.Ship && s.ShipCam > 0 && s.Mode != SingScene.ModePulsar)
        {
            var st = Ship.At(time);
            System.Numerics.Vector3 Turn(System.Numerics.Vector3 v)
            {
                v = System.Numerics.Vector3.Transform(v, System.Numerics.Quaternion.CreateFromAxisAngle(st.Up, (float)cam.Yaw));
                var side = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(v, st.Up));
                return System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(v, System.Numerics.Quaternion.CreateFromAxisAngle(side, (float)cam.Pitch)));
            }
            if (s.ShipCam == 1)
            {
                // hinter dem Schiff, Blick über das Schiff hinweg zum Loch
                var dir = Turn(System.Numerics.Vector3.Normalize(st.Pos));
                s.CamPos = st.Pos + dir * (float)cam.Distance; s.CamTarget = st.Pos;
            }
            else
            {
                var eye = st.Pos + st.Fwd * 0.095f + st.Up * 0.01f;
                s.CamPos = eye; s.CamTarget = eye + Turn(System.Numerics.Vector3.Normalize(-st.Pos));
            }
            s.Roll = 0;
            return;
        }
        s.Orbit(cam.Distance, cam.Yaw, cam.Pitch, s.FocusCenter(time));
    }

    void BhShip_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton rb && rb.IsChecked != true) return;
        if (CbBhSs == null || CbBhSs.Items.Count == 0 || BhSceneHint == null) return;
        if (BhShipCam > 0 && CkBhShip.IsChecked != true) CkBhShip.IsChecked = true;
        var v = BhViewLimits();
        var c = _bhSet; c.Distance = v.dist; c.Yaw = v.yaw; c.Pitch = v.pitch; c.Fov = v.fov;
        BhCockpit.Visibility = BhShipCam == 2 && CkBhShip.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BhSetting_Changed(null, null);
    }

    int BhFocusIndex => BhFocusDraugr?.IsChecked == true ? 1 : BhFocusPolter?.IsChecked == true ? 2 : BhFocusPhob?.IsChecked == true ? 3 : 0;

    /// <summary>Kamera-Grenzen und Startansicht – beim Pulsar je nach Blickziel (Planeten sind viel kleiner).</summary>
    (double min, double max, double dist, double yaw, double pitch, double fov) BhViewLimits()
    {
        var v = SingScene.ModeView(BhMode);
        if (BhMode != SingScene.ModePulsar && CkBhShip?.IsChecked == true && BhShipCam == 1) return (0.16, 10, 0.5, 0.35, 0.18, 62);
        if (BhMode != SingScene.ModePulsar && CkBhShip?.IsChecked == true && BhShipCam == 2) return (0.1, 0.1, 0.1, 0.0, 0.05, 80);
        int f = BhFocusIndex;
        if (BhMode == SingScene.ModePulsar && f > 0)
        {
            double R = Pulsar.Planets[f - 1].R;
            // auf der Tagseite starten: Kamera zwischen Planet und Pulsar, leicht seitlich (Halbphase zeigt das Relief)
            var P = Pulsar.PlanetAt(f - 1, _bhTimeNow);
            v = (R * 1.12, 750, R * 4.0, Math.Atan2(-P.Z, -P.X) + 0.9, 0.2, 50);
        }
        return v;
    }

    void BhFocus_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton rb && rb.IsChecked != true) return;
        if (CbBhSs == null || CbBhSs.Items.Count == 0 || BhSceneHint == null) return;
        var v = BhViewLimits();
        var c = _bhSet; c.Distance = v.dist; c.Yaw = v.yaw; c.Pitch = v.pitch; c.Fov = v.fov;
        BhSetting_Changed(null, null);
    }

    double _bhMassShown = 1;
    volatile bool _giantEndless;
    double _giantSpeed = 1;
    volatile bool _hydroRefill;

    void BhGiantSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SlGiantSpeed == null || BhGiantSpeedVal == null) return;
        _giantSpeed = SlGiantSpeed.Value;
        BhGiantSpeedVal.Text = $"{_giantSpeed:0.00}×";
    }
    void BhGiantEndless_Click(object sender, RoutedEventArgs e) => _giantEndless = CkGiantEndless.IsChecked == true;
    void BhRefill_Click(object sender, RoutedEventArgs e) => _hydroRefill = true;
    int _hydroMode = -1;

    /// <summary>
    /// Größe des Lochs: gleiche Scheibe (in km), aber schwereres Loch → in Einheiten des Lochs wird die Scheibe kleiner
    /// (18 r_s → 6 r_s bei 3-facher Masse). Die Kamera rückt mit, damit die Scheibe gleich groß bleibt und der Schatten wächst.
    /// </summary>
    void BhMass_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BhMassVal == null || SlBhMass == null) return;
        BhMassVal.Text = $"{SlBhMass.Value:0.00}×";
        double m = SlBhMass.Value;
        if (_bhSet != null && Math.Abs(m - _bhMassShown) > 1e-6) { _bhSet.Distance = Math.Max(2.5, _bhSet.Distance * _bhMassShown / m); _bhMassShown = m; }
        if (CbBhSs != null && CbBhSs.Items.Count > 0) BhSetting_Changed(null, null);
    }

    /// <summary>Kugeln, hinter denen der Laser verschwindet (vom Renderthread nach jedem Füllen gesetzt).</summary>
    volatile (double x, double y, double z, double r)[] _occluders = Array.Empty<(double, double, double, double)>();

    void BhGiantKind_Changed(object sender, RoutedEventArgs e)
    {
        if (CbBhSs == null || CbBhSs.Items.Count == 0) return;
        BhSetting_Changed(null, null);
    }

    void BhGiantProg_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BhGiantProgVal != null && SlGiantProg != null) BhGiantProgVal.Text = $"{SlGiantProg.Value:0} %";
        if (_giantUiSync || SlGiantProg == null) return;
        Volatile.Write(ref _giantSeek, SlGiantProg.Value / 100);
        _bhCamMoved = true;
    }

    void BhGiantAuto_Click(object sender, RoutedEventArgs e) => _giantAuto = CkGiantAuto.IsChecked == true;

    void BhGiantRestart_Click(object sender, RoutedEventArgs e)
    {
        Volatile.Write(ref _giantSeek, 0.0);
        CkGiantAuto.IsChecked = true; _giantAuto = true;
        _bhCamMoved = true;
    }

    void BhPulsar_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BhPulsarSpeedVal != null && SlPulsarSpeed != null) BhPulsarSpeedVal.Text = $"{SlPulsarSpeed.Value:0.0}×";
        if (CbBhSs != null && CbBhSs.Items.Count > 0) BhSetting_Changed(null, null);
    }

    /// <summary>Renderthread: Szene-Objekte für das nächste Bild füllen (nach den Meteoriten). still = Zeit angehalten.</summary>
    void BhFillScene(SingRenderer r, SingScene s, ref int nMet, ref int nHot, bool still)
    {
        if (s.Mode != _hydroMode) { r.ResetHydro(); _hydroMode = s.Mode; }
        if (_hydroRefill) { _hydroRefill = false; r.HydroBurst = 1; }
        r.HydroFeed = s.Mode == SingScene.ModeHole && s.HydroFeed;
        if (s.Mode == SingScene.ModeHole)
        {
            Array.Clear(r.Knots); _occluders = Array.Empty<(double, double, double, double)>();
            // Gasströmung ohne Stern: Masse des Lochs vom Regler, Zufluss am Außenrand hält die Scheibe am Leben
            r.StarQ = 0; r.IndX = r.IndZ = 0; r.HydroInjCount = 0; r.HydroSpeed = 1; r.HydroFeed = s.HydroFeed; r.HydroAmount = s.Density;
            r.HydroMass = 18 / Math.Max(s.DiskOuter, 1);
            if (s.Hydro) s.DiskOuter = 19 / r.HydroMass;
        }
        if (s.Mode == SingScene.ModeGiant)
        {
            _giant.Hydro = s.Hydro; _giant.Amount = s.Density; r.HydroAmount = s.Density;
            if (_giant.KindIndex != s.GiantKind) { _giant.SetKind(s.GiantKind); r.ResetHydro(); }
            double seek = Volatile.Read(ref _giantSeek);
            if (!double.IsNaN(seek))
            {
                Volatile.Write(ref _giantSeek, double.NaN);
                if (seek * GiantStar.Total < _giant.Tau - 1) r.ResetHydro();          // zurückgespult: Strömung neu beginnen
                _giant.Tau = seek * GiantStar.Total;
            }
            else if (_giantAuto && !still)
            {
                _giant.Tau = Math.Min(GiantStar.Total, _giant.Tau + 0.12 * _giantSpeed);
                if (_giant.Tau >= GiantStar.Total && _giantEndless) _giant.NextStar();     // nächster Stern, Scheibe bleibt
            }
            _giant.Fill(r.Objects, r.Hot, ref nHot, s.Time, SingScene.Isco(s.Spin));
            _giant.FillKnots(r.Knots, _giant.MassFactor);
            _giant.FillParticles(r);
            if (s.Hydro) { _giant.FillHydro(r); s.DiskOuter = Math.Max(s.DiskOuter, SingRenderer.HydroRMax / _giant.MassFactor * 0.8); }
            var o = r.Objects;
            _occluders = o[3] > 0.02 ? new[] { ((double)o[0], (double)o[1], (double)o[2], (double)o[3] * 1.1) } : Array.Empty<(double, double, double, double)>();
            BhApplyGiantBoost(s);
        }
        else if (s.Mode == SingScene.ModePulsar)
        {
            _pulsar.Fill(r.Objects, s);
            Array.Clear(r.Knots);
            var occ = new List<(double, double, double, double)> { (0, 0, 0, Pulsar.Rns) };
            if (s.PulsarPlanets) for (int k = 0; k < Pulsar.Planets.Length; k++) occ.Add((_pulsar.Pos[k].X, _pulsar.Pos[k].Y, _pulsar.Pos[k].Z, Pulsar.Planets[k].R));
            _occluders = occ.ToArray();
            s.Exposure *= 1 + 0.2 * _pulsar.CamFlash;          // der Puls: trifft der Strahl die Kamera, blitzt das ganze Bild auf
            nMet = 0; nHot = 0;
        }
    }

    void BhApplyGiantBoost(SingScene s)
    {
        if (s.Mode != SingScene.ModeGiant) return;
        s.Glow *= _giant.GlowBoost; s.Temperature *= _giant.TempBoost;
        s.DiskOuter = s.Hydro ? SingRenderer.HydroRMax / _giant.MassFactor * 0.95 : _giant.DiskOuter; s.Density *= s.Hydro ? 1 : _giant.DensityBoost; s.Jet = Math.Max(s.Jet, _giant.JetOut);
        // gewachsenes Loch: in seinen Einheiten rückt die Kamera näher – der Schatten erscheint größer
        s.CamPos /= (float)_giant.MassFactor; s.CamTarget /= (float)_giant.MassFactor;
    }

    /// <summary>Zeile für die Einblendung im Bild.</summary>
    string BhSceneLine(int mode) => mode switch
    {
        SingScene.ModeGiant => $"\n{_giant.KindName}: {_giant.Phase} · {_giant.Info}",
        SingScene.ModePulsar => $"\nPSR B1257+12 „Lich“ · P = 6,22 ms · hier ≈ {Fmt.N((long)Pulsar.SlowDown(_bhFps, _bhLook.PulsarSpeed))}-fach verlangsamt"
                                + string.Concat(Pulsar.Planets.Select((p, i) => _pulsar.Flash[i] > 0.3 ? $" · Strahl trifft {p.Name}" : "")),
        _ => "",
    };

    /// <summary>UI-Thread: Ablauf-Regler mit der Simulation abgleichen.</summary>
    void BhSyncScene()
    {
        if (BhMode != SingScene.ModeGiant || !double.IsNaN(Volatile.Read(ref _giantSeek))) return;
        _giantUiSync = true;
        SlGiantProg.Value = _giant.Progress * 100;
        _giantUiSync = false;
        BhGiantPhase.Text = _giant.Phase;
    }
}
