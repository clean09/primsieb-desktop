using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrimSieb.Core;
using PrimSieb.MathLab;
using PrimSieb.Singularity;

namespace PrimSieb;

/// <summary>
/// Seite „Singularität“: Schwarzes Loch in Direct3D 12 (gekrümmte Lichtstrahlen, Volumenscheibe, RT-Asteroiden,
/// KI-Hochskalierung). Drei Arten zu starten: Erkunden (im Programm, interaktiv), Test (Vollbild, 75 s, Punkte) und
/// Stresstest (Vollbild in Schleife unter Volllast).
/// </summary>
public partial class MainWindow
{
    static readonly (string name, int w, int h)[] BhRes =
        { ("Fenstergröße", 0, 0), ("1280 × 720", 1280, 720), ("1920 × 1080", 1920, 1080), ("2560 × 1440", 2560, 1440), ("3840 × 2160 (4K)", 3840, 2160) };
    static readonly int[] BhSs = { 1, 2, 4, 8, 16 };
    static readonly int[] BhSteps = { 500, 900, 1500, 3000 };
    static readonly (string name, int w, int h)[] BhPresets =
        { ("Standard · 1920 × 1080", 1920, 1080), ("Extrem · 2560 × 1440", 2560, 1440), ("Ultra · 3840 × 2160 (4K)", 3840, 2160), ("Bildschirmauflösung", 0, 0) };
    static readonly string[] BhQualities = { "Schnell", "Normal", "Hoch" };
    static readonly (string name, int w, int h, int frames)[] BhRenderModes =
    {
        ("3840 × 2160 (4K) · 256 Strahlen/Pixel", 3840, 2160, 64),
        ("5120 × 2880 (5K) · 256 Strahlen/Pixel", 5120, 2880, 64),
        ("7680 × 4320 (8K) · 128 Strahlen/Pixel", 7680, 4320, 32),
    };

    /// <summary>Kamera auf der Kugel um das Loch (Maus schreibt, Renderthread liest).</summary>
    sealed class BhState { public double Distance = 28, Yaw = 0.6, Pitch = 0.16, Fov = 55; }
    volatile BhState _bhSet = new();
    volatile SingScene _bhLook = new();
    volatile bool _bhCamMoved, _bhStop, _bhDone, _bhCheckOk, _bhAdaptive = true, _bhRenderBusy;
    volatile string _bhCheckText = "", _bhRtInfo, _bhRenderStatus, _bhResult;
    volatile RenderRequest _bhRenderReq;
    sealed record RenderRequest(int w, int h, int frames, string path);

    Thread _bhThread, _bhTestThread;
    readonly object _bhLock = new();
    byte[] _bhFrame;
    int _bhFw, _bhFh, _bhW = 1280, _bhH = 720;
    volatile bool _bhNewFrame;
    WriteableBitmap _bhBmp;
    double _bhFps, _bhRate, _bhTelLast;
    volatile int _bhRpp, _bhRefineN;
    Point _bhLast;
    bool _bhDrag, _bhRightDrag, _bhApplyingPreset;
    readonly Stopwatch _bhClock = new();
    Ui.FrameHook _bhPresentHook;
    readonly MeteorField _meteors = new();
    bool _meteorMode;

    double _bhTestFps, _bhTestSteps;
    bool BhRunning => _bhThread != null || _bhTestThread != null;
    bool BhTesting => _bhTestThread != null;

    void InitBh()
    {
        foreach (var r in BhRes) CbBhRes.Items.Add(r.name);
        CbBhRes.SelectedIndex = 1;
        foreach (var s in BhSs) CbBhSs.Items.Add(s == 1 ? "1 (schnell)" : s.ToString());
        CbBhSs.SelectedIndex = 1;
        foreach (var s in BhSteps) CbBhSteps.Items.Add(Fmt.N(s));
        CbBhSteps.SelectedIndex = 1;
        foreach (var p in BhPresets) CbBhPreset.Items.Add(p.name);
        CbBhPreset.SelectedIndex = 0;
        foreach (var q in BhQualities) CbBhQuality.Items.Add(q);
        CbBhQuality.SelectedIndex = 1;
        foreach (var m in BhRenderModes) CbBhRender.Items.Add(m.name);
        CbBhRender.SelectedIndex = 0;
        InitScenes();
        BhSlider_Changed(null, null);
        BhMetSpeed_Changed(null, null);
        _bhPresentHook = new Ui.FrameHook(BhPresent);
        BhRtInfo.Text = "Direct3D 12 · Raytracing-Kerne und KI-Hochskalierung werden beim Start erkannt.";
    }

    SingScene BhFromUi()
    {
        var s = new SingScene
        {
            Samples = BhSs[Math.Max(0, CbBhSs.SelectedIndex)], MaxSteps = BhSteps[Math.Max(0, CbBhSteps.SelectedIndex)],
            Quality = Math.Max(0, CbBhQuality.SelectedIndex),
            Doppler = CkBhDoppler.IsChecked == true, Disk = CkBhDisk.IsChecked == true, Stars = CkBhStars.IsChecked == true,
            Particles = false, Hydro = CkBhParticles.IsChecked == true, Belt = CkBhRt.IsChecked == true && CkBhBelt?.IsChecked != false, Neural = CkBhNeural.IsChecked == true,
            Temperature = SlBhTemp.Value, Exposure = SlBhExp.Value, Spin = BhKerr.IsChecked == true ? SlBhSpin.Value : 0,
            Jet = CkBhJet.IsChecked == true ? 1 : 0, FullLoad = CkBhFull.IsChecked == true, Refine = CkBhRefine.IsChecked == true,
            DiskThick = SlBhThick?.Value ?? 1, HydroLevel = Math.Max(0, CbBhHydroRes?.SelectedIndex ?? 0), HydroFeed = CkBhFeed?.IsChecked != false, Density = SlBhAmount?.Value ?? 1, Grid = CkBhGrid?.IsChecked == true, DiskOuter = 18 / (SlBhMass?.Value ?? 1), Ship = CkBhShip?.IsChecked == true, ShipCam = BhShipCam, Smooth = CkBhSmooth?.IsChecked != false, Mode = BhMode, GiantKind = BhGiantBlue?.IsChecked == true ? 1 : 0, PulsarSpeed = SlPulsarSpeed?.Value ?? 1,
            Focus = BhFocusIndex, PulsarField = CkPulsarField?.IsChecked != false, PulsarWind = CkPulsarWind?.IsChecked != false, PulsarPlanets = CkPulsarPlanets?.IsChecked != false,
        };
        if (CkBhBloom.IsChecked != true) { s.Bloom = 0; s.Flare = 0; s.Streak = 0; s.Grain = 0; s.Chroma = 0; s.Vignette = 0.15; }
        return s;
    }

    void BhApplyResolution()
    {
        var r = BhRes[Math.Max(0, CbBhRes.SelectedIndex)];
        if (r.w == 0)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _bhW = Math.Max(320, (int)(BhViewBorder.ActualWidth * dpi.DpiScaleX)) / 4 * 4;
            _bhH = Math.Max(200, (int)(BhViewBorder.ActualHeight * dpi.DpiScaleY)) / 4 * 4;
        }
        else { _bhW = r.w; _bhH = r.h; }
    }

    void BhSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (CbBhSs == null || SlBhExp == null || BhSpinPanel == null || CbBhQuality == null || SlBhTemp == null || BhKerr == null) return;
        if (sender != null && !_bhApplyingPreset && sender != CbBhRes && sender != CbBhSs && sender != CbBhSteps && sender != CbBhQuality
            && sender != CkBhNeural && sender != CkBhRt && sender != CkBhFull && sender is not null && !IsSceneControl(sender) && BhPresetOwn != null && CbBhSs.Items.Count > 0) BhPresetOwn.IsChecked = true;
        BhSpinPanel.Visibility = BhKerr.IsChecked == true && BhMode != SingScene.ModePulsar ? Visibility.Visible : Visibility.Collapsed;
        if (sender == CbBhRes) BhApplyResolution();
        _bhAdaptive = CkBhAdaptive.IsChecked == true;
        _bhLook = BhFromUi();
        _bhCamMoved = true;
    }

    bool IsSceneControl(object o) => o == BhFocusCenter || o == BhFocusDraugr || o == BhFocusPolter || o == BhFocusPhob || o == BhSceneHole || o == BhSceneGiant || o == BhScenePulsar || o == BhGiantRed || o == BhGiantBlue || o == SlPulsarSpeed
                                     || o == CkPulsarField || o == CkPulsarWind || o == CkPulsarPlanets;

    void BhSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BhTempVal == null || BhExpVal == null || SlBhTemp == null || SlBhExp == null || SlBhSpin == null || CbBhSs == null) return;
        BhTempVal.Text = $"{SlBhTemp.Value:0} K";
        if (BhThickVal != null && SlBhThick != null) BhThickVal.Text = $"{SlBhThick.Value:0.00}×";
        if (BhAmountVal != null && SlBhAmount != null) BhAmountVal.Text = $"{SlBhAmount.Value:0.00}×";
        BhExpVal.Text = $"{SlBhExp.Value:0.00}×";
        if (BhSpinVal != null) BhSpinVal.Text = $"{SlBhSpin.Value:0.000}";
        if (CbBhSs.Items.Count > 0) BhSetting_Changed(sender, null);
    }

    // ---------------------------------------------------------------- Maus
    void BhView_MouseDown(object sender, MouseButtonEventArgs e)
    {
        BhViewBorder.Focus();
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && !_laser && !_meteorMode)
        {
            var v = BhViewLimits();
            var s = _bhSet; s.Distance = v.dist; s.Yaw = v.yaw; s.Pitch = v.pitch; s.Fov = v.fov; _bhCamMoved = true; BhDrawLaser(); return;
        }
        if (_laser && e.ChangedButton == MouseButton.Left) { BhLaserFreeze(); return; }
        if (_meteorMode && e.ChangedButton == MouseButton.Left) { BhFireMeteor(e.GetPosition(BhViewBorder)); return; }
        _bhDrag = true; _bhRightDrag = e.ChangedButton == MouseButton.Right;
        _bhLast = e.GetPosition(BhViewBorder); BhViewBorder.CaptureMouse();
    }
    void BhView_MouseUp(object sender, MouseButtonEventArgs e) { _bhDrag = false; BhViewBorder.ReleaseMouseCapture(); }
    void BhView_MouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(BhViewBorder);
        if (_bhDrag)
        {
            var s = _bhSet;
            s.Yaw -= (p.X - _bhLast.X) * 0.006;
            s.Pitch = Math.Clamp(s.Pitch + (p.Y - _bhLast.Y) * 0.006, -1.5, 1.5);
            _bhLast = p;
            _bhCamMoved = true;
        }
        if (_laser) BhLaserAim(p);
    }
    void BhView_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var s = _bhSet;
        var lim = BhViewLimits();
        s.Distance = Math.Clamp(s.Distance * Math.Pow(0.9, e.Delta / 120.0), lim.min, lim.max);
        _bhCamMoved = true;
        if (_laser && _laserAim is Point a) BhLaserAim(a); else BhDrawLaser();
    }

    // ---------------------------------------------------------------- Test und Stresstest (Vollbild)
    void BhBench_Click(object sender, RoutedEventArgs e) => BhStartTest(false);
    void BhStress_Click(object sender, RoutedEventArgs e) => BhStartTest(true);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO mi);

    Rect MonitorRect()
    {
        var mi = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(MonitorFromWindow(new WindowInteropHelper(this).Handle, 2), ref mi);
        return new Rect(mi.Monitor.L, mi.Monitor.T, mi.Monitor.R - mi.Monitor.L, mi.Monitor.B - mi.Monitor.T);
    }

    /// <summary>Vollbild-Test starten (sichtbar auf dem Bildschirm des Programmfensters). monitor: für Tests überschreibbar.</summary>
    internal void BhStartTest(bool stress, Rect? monitor = null)
    {
        if (Busy) return;
        if (!CollectConfig()) return;
        var cfg = _cfg.Clone();
        var mon = monitor ?? MonitorRect();
        var p = BhPresets[Math.Max(0, CbBhPreset.SelectedIndex)];
        var o = new SingWindow.Options
        {
            Width = p.w > 0 ? p.w : (int)mon.Width, Height = p.h > 0 ? p.h : (int)mon.Height, Monitor = mon,
            Neural = CkBhNeural.IsChecked == true, Rt = CkBhRt.IsChecked == true, Quality = Math.Max(0, CbBhQuality.SelectedIndex),
            Stress = stress, PresetName = p.name.Split('·')[0].Trim(), Look = BhFromUi(),
        };
        o.Look.Mode = SingScene.ModeHole;                                            // Test und Stresstest: immer das Loch
        if (!stress) { o.Look = new SingScene(); o.Samples = 2; }                     // Test: feste Einstellungen → vergleichbar
        BtnBhStop.IsEnabled = true;
        BhSettings.IsEnabled = false;
        BhIdle.Visibility = Visibility.Collapsed;
        BhTempChart.Clear(); BhPowerChart.Clear();
        _bhTelLast = -1;
        _bhClock.Restart();
        _bhResult = null; _bhDone = false;
        BhStatus.Text = stress
            ? "Stresstest läuft im Vollbild – die Grafikkarte rechnet ohne Pause, ihre Auslastung speist das Loch. Esc beendet."
            : $"Test läuft im Vollbild ({o.Width} × {o.Height}) – 75 Sekunden, sechs Kapitel. Esc bricht ab.";
        _bhTestThread = SingWindow.Start(o, res =>
        {
            if (res.Error != null) _bhResult = "Fehler: " + res.Error;
            else if (stress)
                _bhResult = $"Stresstest beendet: {Fmt.Time(res.Seconds)}, Ø {res.AvgFps:0.0} Bilder/s, {res.GigaSteps:0.0} Mrd. Schritte/s"
                          + (res.AvgGpuW is double w ? $", GPU Ø {w:0} W" : "") + (res.MaxGpuT is double t ? $", max. {t:0} °C" : "") + " – keine Fehler.";
            else if (!res.Completed) _bhResult = "Test abgebrochen – nicht gewertet.";
            else
            {
                bool valid = res.CheckOk;
                _bhResult = $"Ergebnis: {res.Points:N0} Punkte · Ø {res.AvgFps:0.0} FPS (Minimum {res.MinFps:0.0}) · {o.PresetName} {o.Width} × {o.Height}"
                          + (valid ? "" : " – Physik-Kontrolle fehlgeschlagen, nicht gewertet");
                var entry = new ScoreEntry
                {
                    Kind = "singularity", Device = "gpu", Score = res.Points, Unit = "Punkte", DurationS = Math.Round(res.Seconds, 1), Numbers = res.Frames,
                    Detail = $"{o.PresetName} {o.Width} × {o.Height} · Ø {res.AvgFps:0.0} FPS · {(o.Neural ? "KI-Hochskalierung" : "nativ")}{(o.Rt ? " · RT" : "")}",
                    Gpu = res.Device, AvgGpuW = res.AvgGpuW, MaxGpuTemp = res.MaxGpuT,
                    Time = DateTime.Now.ToString("s"), Cpu = HardwareInfo.CpuName, Version = Jobs.Version, Valid = valid,
                };
                if (valid) entry.Append(cfg.ScoresPath);
            }
            _bhRtInfo = res.Device != "" ? $"{res.Device} · {res.Neural}" : null;
            _bhTestFps = res.AvgFps; _bhTestSteps = res.GigaSteps;
            if (res.Preview != null)
                lock (_bhLock) { _bhFrame = res.Preview; _bhFw = res.PreviewW; _bhFh = res.PreviewH; _bhNewFrame = true; }
            _bhCheckText = res.CheckText ?? ""; _bhCheckOk = res.CheckOk;
            _bhDone = true;
        });
    }

    // ---------------------------------------------------------------- Erkunden (im Programm)
    void BhEndless_Click(object sender, RoutedEventArgs e) => BhStart();

    void BhStop_Click(object sender, RoutedEventArgs e)
    {
        _bhStop = true;
        SingWindow.AbortRequested = true;
        BtnBhStop.IsEnabled = false;
    }

    internal void BhStart()
    {
        if (Busy) return;
        if (!CollectConfig()) return;
        _bhStop = false; _bhDone = false;
        _bhResult = null;
        BtnBhStop.IsEnabled = true;
        BhIdle.Visibility = Visibility.Collapsed;
        BhTempChart.Clear(); BhPowerChart.Clear();
        _bhTelLast = -1;
        BhApplyResolution();
        _bhLook = BhFromUi();
        _bhCamMoved = true;
        BhStatus.Text = "Erkunden – ziehen = umschauen, Mausrad = zoomen. Alle Einstellungen sind live änderbar. Stopp beendet.";
        _bhClock.Restart();
        SensorHub.Instance.BeginRecording();
        _bhPresentHook.On = true;
        _bhThread = new Thread(BhLoop) { IsBackground = true, Name = "Singularität" };
        _bhThread.Start();
    }

    void BhLoop()
    {
        SingRenderer r = null;
        try
        {
            r = new SingRenderer(-1, true);
            _bhRtInfo = $"{r.AdapterName} · Raytracing-Kerne {(r.Rt ? "✓" : "– (keine DXR-1.1-Unterstützung)")} · KI-Hochskalierung {(r.NeuralAvailable ? "✓" : "–")}";
            (_bhCheckOk, _bhCheckText) = r.Check();
            int w = 0, h = 0; bool neural = false;
            byte[] buf = null;
            var sw = Stopwatch.StartNew();
            long frames = 0;
            double lastStat = 0, statSteps = 0, statFrames = 0, lastT = 0, lastMove = -10, time = 30;
            int refineN = 0;
            while (!_bhStop)
            {
                double t = sw.Elapsed.TotalSeconds;
                double dtReal = Math.Min(0.1, t - lastT); lastT = t;
                var look = _bhLook;
                if (w != _bhW || h != _bhH || neural != look.Neural)
                {
                    w = _bhW; h = _bhH; neural = look.Neural;
                    r.Resize(w, h, neural);
                    buf = new byte[r.OutW * r.OutH * 4];
                    refineN = 0;
                }
                if (_bhCamMoved) { _bhCamMoved = false; refineN = 0; lastMove = t; }
                var cam = _bhSet;
                var s = look.Clone();
                s.Fov = (float)cam.Fov;
                BhPlaceCamera(s, cam, time);
                // hochauflösendes Standbild auf Anfrage
                if (_bhRenderReq is { } rq)
                {
                    _bhRenderReq = null;
                    s.Time = time;
                    BhApplyGiantBoost(s);
                    RenderStill(r, s, rq.w, rq.h, rq.frames, rq.path);
                    r.Resize(w, h, neural); refineN = 0;
                    buf = new byte[r.OutW * r.OutH * 4];
                    continue;
                }
                // Meteoriten
                if (_meteors.Alive > 0) _meteors.Step(dtReal * 9, time, SingScene.Isco(s.Spin));
                var (nm, nh) = _meteors.Fill(r.Meteors, r.Hot);
                // Standbild verfeinern: Zeit anhalten, alle Bilder gleich gewichtet mitteln
                bool still = look.Refine && _meteors.Alive == 0;
                if (still) { s.Accumulate = 1f / (refineN + 1); s.FreezeParticles = true; s.FullLoad = false; refineN++; }
                else { refineN = 0; time += 0.12; }
                s.Time = time; _bhTimeNow = time;
                if (s.Focus > 0 || (s.Ship && s.ShipCam > 0)) BhPlaceCamera(s, cam, time);   // dem Planeten bzw. Schiff folgen
                // Riesenstern bzw. Pulsar
                BhFillScene(r, s, ref nm, ref nh, still);
                r.MeteorCount = nm; r.HotCount = nh;
                _bhRefineN = still ? refineN : 0;
                // während die Kamera bewegt wird: 1 Strahl pro Pixel → flüssig
                if (_bhAdaptive && t - lastMove < 0.35 && !still) { s.Samples = 1; s.FullLoad = false; }
                // ruhige Kamera: Bilder zeitlich mitteln (Pulsar dreht schnell → weniger stark, sonst verschmieren die Strahlen)
                else if (!still && look.Smooth) s.Temporal = s.Mode == SingScene.ModePulsar ? 0.5f : 0.3f;
                long st = r.Render(s, buf);
                _bhRpp = r.LastSamples;
                if (st < 0) continue;
                frames++;
                statSteps += st; statFrames++;
                lock (_bhLock)
                {
                    if (_bhFrame == null || _bhFrame.Length != buf.Length) _bhFrame = new byte[buf.Length];
                    Buffer.BlockCopy(buf, 0, _bhFrame, 0, buf.Length);
                    _bhFw = r.OutW; _bhFh = r.OutH;
                    _bhNewFrame = true;
                }
                double now = sw.Elapsed.TotalSeconds;
                if (now - lastStat > 0.5)
                {
                    _bhFps = statFrames / (now - lastStat);
                    _bhRate = statSteps / (now - lastStat);
                    lastStat = now; statSteps = 0; statFrames = 0;
                }
            }
            double total = sw.Elapsed.TotalSeconds;
            var sens = SensorHub.Instance.EndRecording();
            _bhResult = $"Erkunden beendet: {Fmt.N(frames)} Bilder in {Fmt.Time(total)}, Ø {frames / Math.Max(total, 1e-3):0.0} Bilder/s"
                      + (sens.gpuTmax != null ? $", GPU max. {sens.gpuTmax:0} °C, Ø {sens.gpuW:0} W" : "") + " – keine Fehler.";
        }
        catch (Exception ex) { _bhResult = "Fehler: " + ex.Message; try { SensorHub.Instance.EndRecording(); } catch { } }
        finally { try { r?.Dispose(); } catch { } _bhRenderBusy = false; _bhDone = true; }
    }

    void BhRender_Click(object sender, RoutedEventArgs e)
    {
        var m = BhRenderModes[Math.Max(0, CbBhRender.SelectedIndex)];
        if (!CollectConfig()) return;
        Directory.CreateDirectory(_cfg.SaveDir);
        string path = Path.Combine(_cfg.SaveDir, $"singularitaet_{DateTime.Now:yyyy-MM-dd_HHmmss}_{m.w}x{m.h}.png");
        if (BhTesting) { BhRenderInfo.Text = Loc.T("Während des Tests nicht möglich."); return; }
        if (!BhRunning) { if (Busy) return; BhStart(); }
        _bhRenderBusy = true;
        _bhRenderReq = new RenderRequest(m.w, m.h, m.frames, path);
        BtnBhRender.IsEnabled = false;
        BhRenderInfo.Text = Loc.T("Rendern startet …");
    }

    /// <summary>Standbild in hoher Auflösung: nativ (ohne Hochskalieren), Zeit angehalten, frames × 4 Strahlen je Pixel gemittelt.</summary>
    void RenderStill(SingRenderer r, SingScene scene, int w, int h, int frames, string path)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var s = scene.Clone();
            s.Samples = 4; s.FullLoad = false; s.FreezeParticles = true; s.Quality = 2; s.MaxSteps = Math.Max(s.MaxSteps, 1500);
            r.Resize(w, h, false, 1.0);
            var img = new byte[r.OutW * r.OutH * 4];
            for (int i = 0; i <= frames && !_bhStop; i++)
            {
                s.Accumulate = 1f / (i + 1);
                r.Render(s, img);
                if (i % 4 == 0) _bhRenderStatus = Loc.T($"Rendere {w} × {h}: {i * 4} / {frames * 4} Strahlen pro Pixel …");
            }
            if (_bhStop) { _bhRenderStatus = Loc.T("Rendern abgebrochen."); return; }
            s.Accumulate = 1f / (frames + 2);
            r.Render(s, img);                                           // letztes fertiges Bild abholen (Pipeline)
            SelfTest.SavePng(img, r.OutW, r.OutH, path);
            _bhRenderStatus = Loc.T($"Gespeichert ({sw.Elapsed.TotalSeconds:0} s): {path}");
        }
        catch (Exception ex) { _bhRenderStatus = Loc.T("Rendern fehlgeschlagen: ") + ex.Message; }
        finally { _bhRenderBusy = false; }
    }

    // ---------------------------------------------------------------- Meteoriten
    void BhMeteor_Click(object sender, RoutedEventArgs e)
    {
        _meteorMode = !_meteorMode;
        if (_meteorMode && _laser) BhLaser_Click(null, null);
        BtnBhMeteor.Background = _meteorMode ? new SolidColorBrush(Color.FromRgb(0xB3, 0x5A, 0x12)) : (Brush)FindResource("Card2");
        BtnBhMeteor.Content = _meteorMode ? "Meteor an" : "Meteor";
        BhViewBorder.Cursor = _meteorMode ? Cursors.Cross : _laser ? Cursors.Cross : Cursors.SizeAll;
        if (_meteorMode && !BhRunning) BhStatus.Text = "Meteor-Modus: erst „Erkunden“ starten, dann ins Bild klicken.";
    }

    void BhFireMeteor(Point p)
    {
        if (BhMode == SingScene.ModePulsar) { BhStatus.Text = "Beim Pulsar gibt es keine Meteoriten – die Bahnen sind für ein Schwarzes Loch gerechnet."; return; }
        var (o, dir) = BhAimRay(p);
        _meteors.Launch(o, dir, SlMetSpeed.Value);
    }

    void BhShower_Click(object sender, RoutedEventArgs e) { if (BhMode != SingScene.ModePulsar) _meteors.Shower(8, 40); }
    void BhMeteorClear_Click(object sender, RoutedEventArgs e) => _meteors.Clear();

    void BhMetSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BhMetSpeedVal != null) BhMetSpeedVal.Text = $"{SlMetSpeed.Value:0.00} c";
    }

    // ---------------------------------------------------------------- Anzeige
    /// <summary>Bild auf den Bildschirm (jede Bildschirmaktualisierung).</summary>
    void BhPresent()
    {
        if (!_bhNewFrame) return;
        lock (_bhLock)
        {
            _bhNewFrame = false;
            if (_bhBmp == null || _bhBmp.PixelWidth != _bhFw || _bhBmp.PixelHeight != _bhFh)
            {
                _bhBmp = new WriteableBitmap(_bhFw, _bhFh, 96, 96, PixelFormats.Bgra32, null);
                BhImage.Source = _bhBmp;
            }
            _bhBmp.WritePixels(new Int32Rect(0, 0, _bhFw, _bhFh), _bhFrame, _bhFw * 4, 0);
        }
        if (_laser && _bhDrag && _laserAim is Point a) BhLaserAim(a);
    }

    void BhTick()
    {
        if (!BhRunning) return;
        if (_bhRtInfo is string ri) BhRtInfo.Text = ri;
        if (BhTesting)
        {
            string st = SingWindow.Status;
            BhOverlay.Text = st != "" ? $"Test im Vollbild: {st}\nLaufzeit {Fmt.Time(_bhClock.Elapsed.TotalSeconds)}" : "";
        }
        else
        {
            var s = _bhSet;
            BhFps.Text = $"{_bhFps:0.0}";
            BhRate.Text = $"{Fmt.F(_bhRate / 1e9, 2)} Mrd.";
            if (_bhRenderStatus is string rst)
            {
                BhRenderInfo.Text = rst;
                if (!_bhRenderBusy) _bhRenderStatus = null;
            }
            BtnBhRender.IsEnabled = !_bhRenderBusy;
            BhSyncScene();
            int rn = _bhRefineN, rpp = Math.Max(1, _bhRpp);
            var snl = SensorHub.Instance.Latest;
            BhOverlay.Text = $"{_bhFw} × {_bhFh}  ·  {(rn > 0 ? $"{Fmt.N((long)rn * rpp)} Strahlen/Pixel gemittelt" : $"{rpp} Strahl(en)/Pixel")}  ·  {_bhFps:0.0} FPS  ·  {Fmt.F(_bhRate / 1e9, 2)} Mrd. Schritte/s\n"
                           + $"Abstand {s.Distance:0.0} r_s  ·  Laufzeit {Fmt.Time(_bhClock.Elapsed.TotalSeconds)}"
                           + (snl.GpuLoad is double gl ? $"  ·  GPU-Auslastung {gl:0} %" : "")
                           + BhSceneLine(_bhLook.Mode)
                           + (_meteors.Alive + _meteors.Swallowed + _meteors.DiskHits > 0
                               ? $"\nMeteoriten: {_meteors.Alive} unterwegs · {_meteors.Swallowed} verschluckt · {_meteors.DiskHits} Scheibentreffer" + (_meteors.LastEvent != "" ? $"  –  {_meteors.LastEvent}" : "")
                               : "");
        }
        double t = _bhClock.Elapsed.TotalSeconds;
        if (t - _bhTelLast >= 1)
        {
            _bhTelLast = t;
            var sn = SensorHub.Instance.Latest;
            BhTempChart.ShowAvg = sn.CpuTemp != null;
            BhPowerChart.ShowAvg = sn.CpuPower != null;
            if (sn.GpuTemp is double gt) BhTempChart.Add(t, gt, sn.CpuTemp ?? gt);
            if (sn.GpuPower is double gp) BhPowerChart.Add(t, gp, sn.CpuPower ?? gp);
        }
        if (_bhDone)
        {
            _bhDone = false;
            _bhThread = null; _bhTestThread = null;
            BhPresent();
            _bhPresentHook.On = false;
            BtnBhStop.IsEnabled = false;
            BhSettings.IsEnabled = true;
            BtnBhRender.IsEnabled = true;
            BhStatus.Text = _bhResult ?? "Beendet.";
            BhCheck.Text = _bhCheckText;
            BhCheck.Foreground = _bhCheckOk ? B("Good") : B("Bad");
            BhOverlay.Text = "";
            if (_bhTestFps > 0) { BhFps.Text = $"{_bhTestFps:0.0}"; BhRate.Text = $"{Fmt.F(_bhTestSteps, 2)} Mrd."; _bhTestFps = 0; }
            RefreshBoard();
        }
    }
}
