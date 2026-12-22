using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PrimSieb.Ai;
using PrimSieb.Core;
using PrimSieb.Ui;

namespace PrimSieb;

public partial class MainWindow : Window
{
    AppConfig _cfg;
    readonly List<ClDevice> _clDevs;
    readonly List<AiAdapter> _aiAdapters;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    // Primzahl-Lauf
    JobControl _job;
    Task<JobResult> _jobTask;
    int _checksOk, _checksTotal;

    // KI-Lauf
    volatile bool _aiStop;
    Task _aiTask;
    volatile string _aiCurName = "";
    double _aiCurTops, _aiFrac, _aiT0;
    readonly Stopwatch _aiClock = new();
    readonly List<AiResult> _aiResults = new();

    // Zahltest
    CancellationTokenSource _testCts;
    double _testProgress;

    Brush B(string key) => (Brush)FindResource(key);

    /// <summary>Meldung (übersetzt).</summary>
    MessageBoxResult Msg(string text, string caption = "PrimSieb", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        // In Testläufen (außerhalb des Bildschirms) niemals ein Fenster öffnen – nur protokollieren
        if (App.TestMode) { App.TestLog("Meldung: " + text); return buttons == MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.OK; }
        return MessageBox.Show(this, Loc.T(text), Loc.T(caption), buttons, image);
    }

    public MainWindow()
    {
        InitializeComponent();
        Title = Loc.T(Title);
        _cfg = AppConfig.Load();
        _clDevs = ClDevice.Listing();
        _aiAdapters = DmlBench.Adapters();

        SideCpu.Text = $"{HardwareInfo.CpuName} · {HardwareInfo.Threads} Threads";
        SideGpu.Text = _clDevs.FirstOrDefault(d => d.IsGpu)?.Name ?? "Keine OpenCL-GPU";
        SideVer.Text = $"v{Jobs.Version} · .NET {Environment.Version.Major}";

        foreach (var d in _clDevs) CbClDevice.Items.Add(d.ToString());
        if (_clDevs.Count == 0) CbClDevice.Items.Add("Keine OpenCL-Geräte gefunden");
        foreach (var s in Jobs.SegmentSizes) CbSeg.Items.Add(Fmt.N(s));
        foreach (var a in _aiAdapters) CbAiAdapter.Items.Add(a.ToString());
        CbAiAdapter.Items.Add($"CPU: {HardwareInfo.CpuName}  ({CpuGemm.SimdName})");
        foreach (var n in new[] { 1024, 2048, 4096, 8192 }) CbAiSize.Items.Add($"{n} × {n}");
        SlThreads.Maximum = HardwareInfo.Threads;

        ApplyConfig();
        InitMath();
        InitBh();
        InitArt();
        InitDisk();
        InitRam();
        InitLayout();
        InitHome();
        InitTheme();
        InitMotion();
        InitShell();
        SensorHub.Instance.Start();
        BtnAdmin.Visibility = SensorHub.Instance.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        BuildInfo();
        // Zahl prüfen: Beispiele als Knöpfe – ein Klick setzt die Zahl ein und prüft sofort
        foreach (var ex in new[] { "1000000007", "2^127-1", "10^18+9", "M4423", "M44497" })
        {
            var b = new Button { Style = (Style)FindResource("GhostButton"), Content = ex, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0), FontSize = 12.5 };
            b.Res(FontFamilyProperty, "MonoFont");
            b.Click += (_, _) => { if (_testCts != null) return; TbTest.Text = ex; Test_Click(null, null); };
            TestExamples.Children.Add(b);
        }
        RefreshHome();
        RefreshBoard();
        PreviewKeyDown += (_, e) => { if (PageBh.Visibility == Visibility.Visible && _laser) BhLaserKeys(e); };
        _timer.Tick += Tick;
        _timer.Start();
    }

    // =================================================================== Konfiguration
    void ApplyConfig()
    {
        var c = _cfg;
        (c.Mode switch { "unendlich" => ModeInf, "bereich" => ModeRange, _ => ModeBench }).IsChecked = true;
        (c.Device switch { "cpu" => DevCpu, "gpu" => DevGpu, _ => DevHybrid }).IsChecked = true;
        int ci = _clDevs.FindIndex(d => d.Key == c.ClDeviceKey);
        CbClDevice.SelectedIndex = ci >= 0 ? ci : 0;
        SlThreads.Value = Math.Clamp(c.Threads, 1, HardwareInfo.Threads);
        int si = Array.IndexOf(Jobs.SegmentSizes, c.SegmentSize);
        CbSeg.SelectedIndex = si >= 0 ? si : Array.IndexOf(Jobs.SegmentSizes, 10_000_000L);
        (c.ShortTest ? DurShort : DurStd).IsChecked = true;
        TbFrom.Text = Fmt.N(c.RangeStart);
        TbTo.Text = Fmt.N(c.RangeEnd);
        CkSavePrimes.IsChecked = c.SavePrimes;
        CkCheckpoint.IsChecked = c.Checkpoint;
        CkResume.IsChecked = c.Resume;
        TbCpInt.Text = c.CheckpointInterval.ToString();
        TbDir.Text = c.SaveDir;
        CbAiAdapter.SelectedIndex = Math.Clamp(c.AiAdapter, 0, Math.Max(0, CbAiAdapter.Items.Count - 1));
        int ai = Array.IndexOf(new[] { 1024, 2048, 4096, 8192 }, c.AiMatrix);
        CbAiSize.SelectedIndex = ai >= 0 ? ai : 2;
        SlAiDur.Value = Math.Clamp(c.AiSeconds, 3, 60);
        CkFp16.IsChecked = c.AiFp16; CkFp32.IsChecked = c.AiFp32; CkInt8.IsChecked = c.AiInt8; CkShader.IsChecked = c.AiCompareShader;
        UpdateSettingsUi();
    }

    /// <summary>Ganzzahl in jeder üblichen Schreibweise: 1000000, 1.000.000, 1,000,000, 1 000 000, 1e12, 1,5e12, 10^12.</summary>
    internal static long ParseLong(string s)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var t = s.Trim().Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "").Replace("_", "").Replace("'", "").ToLowerInvariant();
        if (t.Contains('^')) { var p = t.Split('^'); return checked((long)System.Numerics.BigInteger.Pow(long.Parse(p[0].Replace(".", "").Replace(",", ""), inv), int.Parse(p[1], inv))); }
        if (t.Contains('e')) { var p = t.Split('e'); return checked((long)(decimal.Parse(p[0].Replace(',', '.'), inv) * (decimal)Math.Pow(10, int.Parse(p[1], inv)))); }
        return long.Parse(t.Replace(".", "").Replace(",", ""), inv);                  // Tausendertrennzeichen beider Sprachen
    }

    bool CollectConfig()
    {
        var c = _cfg;
        c.Mode = ModeInf.IsChecked == true ? "unendlich" : ModeRange.IsChecked == true ? "bereich" : "benchmark";
        c.Device = DevCpu.IsChecked == true ? "cpu" : DevGpu.IsChecked == true ? "gpu" : "hybrid";
        if (CbClDevice.SelectedIndex >= 0 && CbClDevice.SelectedIndex < _clDevs.Count) c.ClDeviceKey = _clDevs[CbClDevice.SelectedIndex].Key;
        c.Threads = (int)SlThreads.Value;
        c.SegmentSize = Jobs.SegmentSizes[Math.Max(0, CbSeg.SelectedIndex)];
        c.ShortTest = DurShort.IsChecked == true;
        c.SavePrimes = CkSavePrimes.IsChecked == true;
        c.Checkpoint = CkCheckpoint.IsChecked == true;
        c.Resume = CkResume.IsChecked == true;
        c.SaveDir = string.IsNullOrWhiteSpace(TbDir.Text) ? AppConfig.DefaultDir : TbDir.Text.Trim();
        c.AiAdapter = Math.Max(0, CbAiAdapter.SelectedIndex);
        c.AiMatrix = new[] { 1024, 2048, 4096, 8192 }[Math.Max(0, CbAiSize.SelectedIndex)];
        c.AiSeconds = (int)SlAiDur.Value;
        c.AiFp16 = CkFp16.IsChecked == true; c.AiFp32 = CkFp32.IsChecked == true; c.AiInt8 = CkInt8.IsChecked == true;
        c.AiCompareShader = CkShader.IsChecked == true;
        try
        {
            c.RangeStart = ParseLong(TbFrom.Text);
            c.RangeEnd = ParseLong(TbTo.Text);
            c.CheckpointInterval = Math.Max(1, (int)ParseLong(TbCpInt.Text));
        }
        catch
        {
            Msg("Bitte gültige Ganzzahlen eingeben (z. B. 1000000, 1e12 oder 10^12).", "PrimSieb",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        c.Save();
        return true;
    }

    void UpdateSettingsUi()
    {
        if (!IsInitialized || PanelBench == null) return;
        PanelBench.Visibility = ModeBench.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelRange.Visibility = ModeRange.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelInf.Visibility = ModeInf.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelThreads.Visibility = DevGpu.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        PanelGpuSel.Visibility = DevCpu.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        ThreadsVal.Text = $"{(int)SlThreads.Value} von {HardwareInfo.Threads}";
        AiDurVal.Text = $"{(int)SlAiDur.Value} s" + ((int)SlAiDur.Value < MinAiSeconds ? "  · Testlauf" : "");
        AiDurVal.Foreground = (int)SlAiDur.Value < MinAiSeconds ? B("Warn") : B("Text");
        if (ModeInf.IsChecked == true)
        {
            var cp = Checkpoint.Load(Path.Combine(string.IsNullOrWhiteSpace(TbDir.Text) ? AppConfig.DefaultDir : TbDir.Text.Trim(), "checkpoint.json"));
            CpInfo.Text = cp != null
                ? $"Checkpoint vorhanden: weiter ab {Fmt.N(cp.NextStart)}\n{Fmt.N(cp.Count)} Primzahlen, zuletzt {Fmt.N(cp.LastPrime)} ({cp.Updated.Replace('T', ' ')})"
                : "Kein Checkpoint vorhanden – Start bei 2.";
        }
    }

    void Mode_Changed(object sender, RoutedEventArgs e) => UpdateSettingsUi();
    void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSettingsUi();

    void PickDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Speicherort wählen", InitialDirectory = TbDir.Text };
        if (dlg.ShowDialog(this) == true)
        {
            TbDir.Text = dlg.FolderName;
            TbDir_LostFocus(null, null);
        }
    }

    /// <summary>Speicherort (Einstellungen) übernehmen: speichern, Bestenliste und Startseite neu lesen.</summary>
    void TbDir_LostFocus(object sender, RoutedEventArgs e)
    {
        var dir = string.IsNullOrWhiteSpace(TbDir.Text) ? AppConfig.DefaultDir : TbDir.Text.Trim();
        if (dir == _cfg.SaveDir) return;
        _cfg.SaveDir = dir;
        try { _cfg.Save(); } catch { }
        UpdateSettingsUi();
        RefreshBoard();
        RefreshHome();
    }

    // =================================================================== Navigation
    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageHome == null) return;
        var pages = NavPages();
        int newIdx = pages.FindIndex(p => p.nav.IsChecked == true);
        if (newIdx < 0) return;
        var target = pages[newIdx].page;
        var old = pages.Select(p => p.page).FirstOrDefault(p => p != target && p.Visibility == Visibility.Visible && p.Tag as string != "leaving");
        int oldIdx = pages.FindIndex(p => p.page == old);
        int dir = oldIdx < 0 ? 1 : Math.Sign(newIdx - oldIdx);
        // alte Seite gleitet hinaus (oder verschwindet sofort, wenn keine Bewegung), neue fährt herein
        foreach (var (_, p) in pages)
            if (p != target && p != old) p.Visibility = Visibility.Collapsed;
        if (old != null)
        {
            old.Tag = "leaving";
            Motion.PageOut(old, dir, () => { if (old.Tag as string == "leaving") { old.Tag = null; if (old != CurrentPage) old.Visibility = Visibility.Collapsed; old.Opacity = 1; ResetY(old); } });
        }
        target.Tag = null;
        target.Visibility = Visibility.Visible;
        if (old != null && !Motion.On) old.Visibility = Visibility.Collapsed;
        if (NavRam.IsChecked == true && !RamRunning) RamInfo();
        if (NavHome.IsChecked == true) RefreshHome();
        if (NavBoard.IsChecked == true) RefreshBoard();
        if (NavPrime.IsChecked == true) UpdateSettingsUi();
        if (NavSettings.IsChecked == true) BuildThemeCards();
        MoveNavMark(pages[newIdx].nav, old != null);
        ShellSync();
        if (old != null)
        {
            _fx?.Fire(dir);
            Dispatcher.BeginInvoke(() => Motion.PageIn(target, dir), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    FrameworkElement CurrentPage => NavPages().FirstOrDefault(p => p.nav.IsChecked == true).page;

    static void ResetY(UIElement e) { if (e.RenderTransform is System.Windows.Media.TranslateTransform t && !t.IsFrozen) { t.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null); t.Y = 0; } }

    /// <summary>Seiten in der Reihenfolge der Navigation (bestimmt die Richtung der Kamerafahrt).</summary>
    List<(RadioButton nav, FrameworkElement page)> NavPages() => new()
    {
        (NavHome, PageHome), (NavPrime, PagePrime), (NavAi, PageAi), (NavRam, PageRam), (NavDisk, PageDisk), (NavMath, PageMath),
        (NavBh, PageBh), (NavStar, PageStar), (NavSolar, PageSolar), (NavCheck, PageCheck), (NavBoard, PageBoard), (NavTest, PageTest), (NavSettings, PageSettings),
    };

    void HomeStartPrime_Click(object sender, RoutedEventArgs e) { NavPrime.IsChecked = true; ModeBench.IsChecked = true; }
    void HomeStartAi_Click(object sender, RoutedEventArgs e) => NavAi.IsChecked = true;

    // =================================================================== Übersicht
    Border HwCard(string glyph, Brush accent, string title, string name, params string[] lines)
    {
        var sp = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 16, Foreground = accent, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = accent, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);
        sp.Children.Add(new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 6), TextWrapping = TextWrapping.Wrap });
        foreach (var l in lines) sp.Children.Add(new TextBlock { Text = l, FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(0, 1, 0, 0), TextWrapping = TextWrapping.Wrap });
        return new Border { Style = (Style)FindResource("GlassBox"), Child = sp, Width = 330, Margin = new Thickness(0, 0, 14, 14) };
    }

    void RefreshHome()
    {
        HomeHw.Children.Clear();
        HomeHw.Children.Add(HwCard("", B("Cpu"), "PROZESSOR", HardwareInfo.CpuName,
            $"{HardwareInfo.Threads} Threads", "Sieb: .NET, SIMD-Popcount, L1-Blöcke"));
        foreach (var d in _clDevs)
            HwCard("", B("Accent"), d.IsGpu ? "GRAFIKKARTE · OPENCL" : "OPENCL-GERÄT", d.Name,
                    $"{d.ComputeUnits} Compute Units · {d.ClockMHz} MHz", $"{d.GlobalMem / (1024.0 * 1024 * 1024):0.#} GB Speicher · {d.LocalMem / 1024} KB Local Memory",
                    $"{d.Version} · Treiber {d.Driver}")
                .Let(HomeHw.Children.Add);
        foreach (var a in _aiAdapters)
            HomeHw.Children.Add(HwCard("", B("Ai"), "KI-BESCHLEUNIGUNG · DIRECTML", a.Name,
                $"Hersteller: {a.Vendor}", $"{a.Vram / (1024.0 * 1024 * 1024):0.#} GB dedizierter Speicher",
                a.Vendor switch { "Intel" => "Matrix-Einheiten: XMX", "NVIDIA" => "Matrix-Einheiten: Tensor Cores", "AMD" => "Matrix-Einheiten: WMMA / Matrix Cores", _ => "" }));

        var all = ScoreEntry.ReadAll(_cfg.ScoresPath).Where(s => s.Valid).ToList();
        var bestPrime = all.Where(s => s.Kind == "prime").OrderByDescending(s => s.ShownPoints).FirstOrDefault();
        HomeBestPrime.Text = bestPrime != null ? $"{Fmt.N((long)Math.Round(bestPrime.ShownPoints))} Punkte" : "–";
        HomeBestPrimeSub.Text = bestPrime != null
            ? $"Ø {Fmt.Rate(bestPrime.Score)} Zahlen/s · {bestPrime.Device.ToUpper()} · {bestPrime.Time.Replace('T', ' ')}"
            : "Noch kein gültiger Lauf";
        var bestAi = all.Where(s => s.Kind == "ai" && s.Precision == "fp16" && s.Device != "cpu").OrderByDescending(s => s.Score).FirstOrDefault();
        HomeBestAi.Text = bestAi != null ? $"{Fmt.F(bestAi.Score, 1)} TFLOPS" : "–";
        HomeBestAiSub.Text = bestAi != null ? $"{bestAi.Gpu} · Matrix {bestAi.Matrix} · {bestAi.Time.Replace('T', ' ')}" : "Noch kein KI-Lauf";

        HomeBest.Children.Clear();
        foreach (var (dev, label) in new[] { ("cpu", "CPU"), ("gpu", "GPU"), ("hybrid", "Hybrid") })
        {
            var b = all.Where(s => s.Kind == "prime" && s.Device == dev).OrderByDescending(s => s.ShownPoints).FirstOrDefault();
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("TileTitle") });
            sp.Children.Add(new TextBlock { Text = b != null ? $"{Fmt.N((long)Math.Round(b.ShownPoints))} Punkte" : "–", Style = (Style)FindResource("TileValue") });
            sp.Children.Add(new TextBlock { Text = b != null ? $"Ø {Fmt.Rate(b.Score)} Zahlen/s · {b.Time.Replace('T', ' ')}" : "noch kein gewerteter Lauf – nur Standardläufe (3 min) zählen", Style = (Style)FindResource("Hint"), TextWrapping = TextWrapping.Wrap });
            HomeBest.Children.Add(new Border { Style = (Style)FindResource("Tile"), Child = sp });
        }
        HomeMath.Children.Clear();
        foreach (var (kind, label) in new[] { ("pi", "π-Stellen"), ("fib", "Fibonacci"), ("nbody", "N-Körper"), ("collatz", "Collatz"), ("singularity", "Singularität"), ("disk", "Datenträger"), ("ram", "Arbeitsspeicher") })
        {
            var b = all.Where(s => s.Kind == kind).OrderByDescending(s => s.Score).FirstOrDefault();
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("TileTitle") });
            sp.Children.Add(new TextBlock { Text = b != null ? MathValue(b) : "–", Style = (Style)FindResource("TileValue") });
            sp.Children.Add(new TextBlock { Text = b == null ? "noch kein Lauf" : b.Kind == "disk" ? $"SEQ Lesen · {b.Gpu}" : b.Kind == "ram" ? b.Detail : $"{b.Device.ToUpper()} · {b.Detail}", Style = (Style)FindResource("Hint"), TextTrimming = TextTrimming.CharacterEllipsis });
            HomeMath.Children.Add(new Border { Style = (Style)FindResource("Tile"), Child = sp });
        }
        HomeSensors.Children.Clear();
        void SL(string t, string fg = "Sub") => HomeSensors.Children.Add(new TextBlock { Text = t, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) }.Res(TextBlock.ForegroundProperty, fg));
        var hub = SensorHub.Instance;
        SL("CPU-Takt, CPU-Leistung (RAPL): Windows-Leistungsindikatoren – ohne Treiber ✓", "Text");
        SL("GPU-Temperatur, -Takt, -Leistung, Lüfter: " + (File.Exists(Path.Combine(Environment.SystemDirectory, "ControlLib.dll")) ? "Intel IGCL (Treiber-Schnittstelle) ✓" : "über LibreHardwareMonitor (NVIDIA/AMD, Admin)"), "Text");
        if (hub.IsAdmin && hub.CpuTempAvailable) SL("CPU-Temperatur: LibreHardwareMonitor mit PawnIO ✓", "Good");
        else if (hub.IsAdmin && PawnIoInstalled) SL("CPU-Temperatur: PawnIO ist installiert und PrimSieb läuft als Administrator – LibreHardwareMonitor findet aber keinen Temperatursensor für diese CPU.", "Warn");
        else if (hub.IsAdmin) SL("CPU-Temperatur: läuft als Administrator, aber der PawnIO-Treiber fehlt. Installiere ihn über die Schaltfläche rechts (offizieller Installer) und starte PrimSieb neu.", "Warn");
        else if (PawnIoInstalled) SL("CPU-Temperatur: PawnIO ist installiert ✓ – es fehlen nur noch Administratorrechte. „Als Administrator neu starten“ oder „Immer mit Adminrechten starten“ wählen.", "Warn");
        else SL("CPU-Temperatur: braucht Administratorrechte und den PawnIO-Treiber (für LibreHardwareMonitor). Ohne beides fehlt nur dieser eine Wert.", "Warn");
        BtnPawnIo.Visibility = PawnIoInstalled ? Visibility.Collapsed : Visibility.Visible;
        CkAlwaysAdmin.IsChecked = _cfg.AlwaysAdmin;
        BuildHomeCards();
    }

    // =================================================================== Primzahlen
    void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_jobTask != null || _aiTask != null) return;
        if (!CollectConfig()) return;
        if (_cfg.Device != "cpu" && _clDevs.Count == 0)
        {
            Msg("Keine OpenCL-Grafikkarte gefunden. Bitte „CPU“ wählen oder den Grafiktreiber aktualisieren.", "PrimSieb");
            return;
        }
        var cfg = _cfg.Clone();
        _job = new JobControl();
        _checksOk = _checksTotal = 0;
        PrimeChart.Clear();
        LogBox.Clear();
        foreach (var t in new[] { TNumbers, TCount, TLast, TTime, TShare, TChecks, HeroAvg, HeroCur, HeroPeak }) t.Text = "–";
        HeroAvg.Foreground = B("Text");
        Prog.Value = 0;
        Log($"Start: {cfg.Mode}, {cfg.Device.ToUpper()}, " + (cfg.Device == "gpu" ? "" : $"{cfg.Threads} Threads, ") + $"Segment {Fmt.N(cfg.SegmentSize)}");
        PrimeStatus.Text = "Läuft …";
        SetRunning(true);
        var job = _job;
        _jobTask = Task.Run(() => Jobs.Run(cfg, job));
    }

    void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_job == null) return;
        _job.StopRequested = true;
        BtnStop.IsEnabled = false;
        PrimeStatus.Text = "Stoppe – laufende Segmente werden fertig gerechnet …";
    }

    void SetRunning(bool on)
    {
        BtnStart.IsEnabled = !on;
        BtnStop.IsEnabled = on;
        PrimeSettings.IsEnabled = !on;
        BtnAiStart.IsEnabled = !on && _aiTask == null;
    }

    void Log(string s)
    {
        LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {Loc.T(s)}\n");
        LogBox.ScrollToEnd();
    }

    void Tick(object sender, EventArgs e)
    {
        if (_job != null)
        {
            while (_job.Log.TryDequeue(out var line))
            {
                Log(line);
                if (line.Contains("Kontrolle"))
                {
                    if (line.Contains("[Benchmark]") || !line.Contains("[Warm-up]")) { _checksTotal++; if (line.Contains('✓')) _checksOk++; }
                    TChecks.Text = _checksTotal == 0 ? "–" : $"{_checksOk} / {_checksTotal} {(_checksOk == _checksTotal ? "✓" : "✗")}";
                    TChecks.Foreground = _checksOk == _checksTotal ? B("Good") : B("Bad");
                }
            }
            ShowLive(_job.Snapshot());
            if (_jobTask != null && _jobTask.IsCompleted)
            {
                var r = _jobTask.Result;
                _jobTask = null;
                while (_job.Log.TryDequeue(out var line)) Log(line);
                _job = null;                    // kein veralteter Live-Stand mehr über dem Ergebnis
                ShowDone(r);
                SetRunning(false);
            }
        }
        if (_aiTask != null) AiTick();
        MathTick();
        BhTick();
        ArtTick();
        DiskTick();
        RamTick();
        CheckTick();
        if (_testCts != null) TestProg.Value = _testProgress;
        bool busy = Busy;
        HomeTick(busy);
        BtnStart.IsEnabled = !busy; BtnAiStart.IsEnabled = !busy; BtnMathStart.IsEnabled = !busy;
        BtnBhBench.IsEnabled = !busy; BtnBhEndless.IsEnabled = !busy; BtnBhStress.IsEnabled = !busy; BtnDiskStart.IsEnabled = !busy; BtnRamStart.IsEnabled = !busy; BtnCheckStart.IsEnabled = !busy;
        if ((_telTick++ % 4) == 0) UpdateTelemetry();
    }

    bool Busy => _jobTask != null || _aiTask != null || _mathTask != null || BhRunning || ArtRunning || DiskRunning || RamRunning || _checkTask != null;
    int _telTick;

    static string V(double? v, string fmt, string unit) => v is double d ? d.ToString(fmt) + unit : "–";

    void UpdateTelemetry()
    {
        var s = SensorHub.Instance.Latest;
        TelCpuTemp.Text = V(s.CpuTemp, "0", " °C");
        TelCpuClock.Text = s.CpuClock is double c ? $"{c / 1000:0.00} GHz" : "–";
        TelCpuPower.Text = V(s.CpuPower, "0", " W");
        TelCpuLoad.Text = s.CpuLoad is double l ? $"Last {l:0} %" : "";
        TelGpuTemp.Text = V(s.GpuTemp, "0", " °C");
        TelGpuClock.Text = s.GpuClock is double g ? $"{g / 1000:0.00} GHz" : "–";
        TelGpuPower.Text = V(s.GpuPower, "0", " W");
        TelGpuFan.Text = s.GpuFan is double f && f > 0 ? $"Lüfter {f:0} U/min" : "";
        TelGpuLoad.Text = s.GpuLoad is double gl ? $"Last {gl:0} %" : "";
        TelCpuTemp.ToolTip = s.CpuTemp == null ? "CPU-Temperatur: PrimSieb als Administrator starten und PawnIO installieren (siehe Übersicht)." : null;
        TelSource.Text = $"CPU: {(s.CpuSource == "" ? "–" : s.CpuSource)} · GPU: {(s.GpuSource == "" ? "–" : s.GpuSource)}";
        TelStack.ToolTip = Loc.T("Messquellen – ") + TelSource.Text;
    }

    void Admin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Environment.ProcessPath;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception) { /* Nutzer hat die UAC-Abfrage abgelehnt */ }
    }

    void AlwaysAdmin_Click(object sender, RoutedEventArgs e)
    {
        _cfg.AlwaysAdmin = CkAlwaysAdmin.IsChecked == true;
        try { _cfg.Save(); } catch { }
        if (_cfg.AlwaysAdmin && !SensorHub.Instance.IsAdmin && !Busy) Admin_Click(null, null);
    }

    /// <summary>Ist der PawnIO-Treiber installiert (Dienst vorhanden)?</summary>
    static bool PawnIoInstalled
    {
        get
        {
            try { using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"); return k != null; }
            catch { return false; }
        }
    }

    void PawnIo_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://pawnio.eu") { UseShellExecute = true }); } catch { }
    }

    void ShowLive(LiveState s)
    {
        if (string.IsNullOrEmpty(s.Phase)) return;
        PhasePill.Visibility = Visibility.Visible;
        PhaseText.Text = s.Phase;
        HeroAvg.Text = s.Phase == "Benchmark" ? Fmt.N((long)Math.Round(Jobs.TotalPoints(s.Numbers))) + " Punkte" : Fmt.Rate(s.AvgRate) + " /s";
        HeroCur.Text = s.CurRate > 0 ? Fmt.Rate(s.CurRate) + " /s" : "–";
        HeroPeak.Text = s.PeakRate > 0 ? Fmt.Rate(s.PeakRate) + " /s" : "–";
        HeroScore.Text = s.Phase == "Warm-up"
            ? $"Warm-up – zählt nicht  ·  Ø {Fmt.Rate(s.AvgRate)} Zahlen/s"
            : s.Phase == "Benchmark"
                ? $"+{Fmt.N((long)Math.Round(s.CurRate / 1000))} Punkte pro Sekunde gerade · Ø {Fmt.Rate(s.AvgRate)} Zahlen/s"
                : $"Ø {Fmt.Rate(s.AvgRate)} geprüfte Zahlen pro Sekunde  ({Fmt.F(s.AvgRate, 0)} Mio/s)";
        TNumbers.Text = Fmt.N(s.Numbers);
        TCount.Text = Fmt.N(s.Count);
        TLast.Text = s.Last > 0 ? Fmt.N(s.Last) : "–";
        TTime.Text = Fmt.Time(s.Elapsed) + (s.TotalTime > 0 ? $" / {Fmt.Time(s.TotalTime)}" : "");
        long tot = Math.Max(1, s.CpuNumbers + s.GpuNumbers);
        double cpu = (double)s.CpuNumbers / tot;
        TShare.Text = $"{cpu * 100:0} % / {(1 - cpu) * 100:0} %";
        ShareCpuCol.Width = new GridLength(Math.Max(0.0001, cpu), GridUnitType.Star);
        ShareGpuCol.Width = new GridLength(Math.Max(0.0001, 1 - cpu), GridUnitType.Star);
        if (s.Fraction >= 0) { Prog.IsIndeterminate = false; Prog.Value = s.Fraction; ProgText.Text = $"{s.Phase} · {s.Fraction * 100:0} %"; }
        else { Prog.IsIndeterminate = true; ProgText.Text = s.Phase; }
        if (s.Phase != "Warm-up") PrimeChart.Add(s.Elapsed, s.CurRate, s.AvgRate);
        else if (s.Elapsed < 0.5) PrimeChart.Clear();
        _lastPhase = s.Phase;
    }
    string _lastPhase;

    void ShowDone(JobResult r)
    {
        Prog.IsIndeterminate = false;
        PhasePill.Visibility = Visibility.Collapsed;
        if (r.Error != null)
        {
            Log("FEHLER: " + r.Error);
            PrimeStatus.Text = "Fehler – siehe Protokoll.";
            return;
        }
        TNumbers.Text = Fmt.N(r.Numbers);
        TCount.Text = Fmt.N(r.Count);
        if (r.Last > 0) TLast.Text = Fmt.N(r.Last);
        TTime.Text = Fmt.Time(r.Elapsed);
        if (r.Mode != "benchmark" || r.Entry != null)
        {
            HeroAvg.Text = r.Mode == "benchmark" ? Fmt.N((long)Math.Round(Jobs.TotalPoints(r.Numbers))) + " Punkte" : Fmt.Rate(r.AvgRate) + " /s";
            HeroScore.Text = $"Ø {Fmt.Rate(r.AvgRate)} geprüfte Zahlen pro Sekunde  ({Fmt.F(r.AvgRate, 0)} Mio/s)";
        }
        switch (r.Mode)
        {
            case "benchmark":
                Prog.Value = 1;
                if (r.Aborted && r.Entry == null) { PrimeStatus.Text = "Abgebrochen."; break; }
                Log($"Ergebnis: {Fmt.N((long)Math.Round(Jobs.TotalPoints(r.Numbers)))} Punkte = {Fmt.N(r.Numbers)} geprüfte Zahlen, Ø {Fmt.F(r.AvgRate, 1)} Mio Zahlen/s  ({Fmt.N(r.Numbers)} Zahlen in {r.Elapsed:0.0} s, {Fmt.N(r.Count)} Primzahlen)");
                if (r.Entry?.AvgCpuW != null || r.Entry?.AvgGpuW != null)
                    Log($"Leistungsaufnahme Ø: CPU {r.Entry.AvgCpuW?.ToString("0") ?? "–"} W, GPU {r.Entry.AvgGpuW?.ToString("0") ?? "–"} W; max. Temperatur CPU {r.Entry.MaxCpuTemp?.ToString("0") ?? "–"} °C, GPU {r.Entry.MaxGpuTemp?.ToString("0") ?? "–"} °C");
                if (r.Valid)
                {
                    PrimeStatus.Text = $"Fertig – gültiger Lauf gespeichert: {Fmt.N((long)Math.Round(Jobs.TotalPoints(r.Numbers)))} Punkte";
                    HeroAvg.Foreground = B("Good");
                }
                else PrimeStatus.Text = "Fertig – nicht gewertet: " + string.Join("; ", r.Reasons);
                RefreshBoard();
                break;
            case "unendlich":
                PrimeStatus.Text = $"Gestoppt bei {Fmt.N(r.Numbers)} – {Fmt.N(r.Count)} Primzahlen, zuletzt {Fmt.N(r.Last)}";
                UpdateSettingsUi();
                break;
            default:
                Prog.Value = r.Complete ? 1 : Prog.Value;
                var txt = $"{Fmt.N(r.Count)} Primzahlen · erste {(r.First > 0 ? Fmt.N(r.First) : "–")} · letzte {(r.Last > 0 ? Fmt.N(r.Last) : "–")} · {r.Elapsed:0.00} s";
                Log((r.Complete ? "Bereich fertig: " : "Bereich abgebrochen: ") + txt);
                if (r.File != null) Log("Datei: " + r.File);
                PrimeStatus.Text = txt;
                break;
        }
    }

    // =================================================================== KI-Leistung
    void AiStart_Click(object sender, RoutedEventArgs e)
    {
        if (AiModeArt.IsChecked == true) { ArtStart(); return; }
        if (_aiTask != null || _jobTask != null) return;
        if (!CollectConfig()) return;
        var cfg = _cfg.Clone();
        var tests = new List<(string prec, bool mu)>();
        bool cpu = cfg.AiAdapter >= _aiAdapters.Count;
        _aiCpu = cpu;
        foreach (var (on, p) in new[] { (cfg.AiFp16, "fp16"), (cfg.AiFp32, "fp32"), (cfg.AiInt8, "int8") })
        {
            if (!on || (cpu && p == "fp16")) continue;
            tests.Add((p, true));
            if (cfg.AiCompareShader) tests.Add((p, false));
        }
        if (tests.Count == 0) { Msg("Bitte mindestens eine Genauigkeit wählen.", "PrimSieb"); return; }
        string devName = cpu ? HardwareInfo.CpuName : _aiAdapters[cfg.AiAdapter].Name;
        int devIndex = cpu ? -1 : _aiAdapters[cfg.AiAdapter].Index;
        AiHeroTitle.Text = cpu ? $"KI-SCORE · INT8 MIT SIMD ({CpuGemm.SimdName})" : "KI-SCORE · FP16 MIT KI-KERNEN";
        _aiStop = false;
        _aiResults.Clear();
        AiResults.Children.Clear();
        AiChart.Clear();
        AiHero.Text = "–"; AiHero.Foreground = B("Text");
        AiStatus.Text = $"Läuft auf {devName} …" + (cpu && cfg.AiFp16 ? "  (FP16 entfällt: keine FP16-Rechenwerke in der CPU)" : "");
        BtnAiStart.IsEnabled = false; BtnAiStop.IsEnabled = true; AiSettings.IsEnabled = false; BtnStart.IsEnabled = false;
        _aiClock.Restart();
        _aiTask = Task.Run(() =>
        {
            for (int i = 0; i < tests.Count && !_aiStop; i++)
            {
                var (prec, mu) = tests[i];
                _aiCurName = $"{prec.ToUpper()} {(mu ? (cpu ? "SIMD" : "KI-Kerne") : (cpu ? "skalar" : "Shader"))}";
                _aiT0 = _aiClock.Elapsed.TotalSeconds;
                SensorHub.Instance.BeginRecording();
                Action<double, double> prog = (f, tops) => { _aiFrac = (i + f) / tests.Count; _aiCurTops = tops; };
                var r = cpu ? CpuGemm.Run(prec, mu, cfg.AiMatrix, cfg.AiSeconds, () => _aiStop, prog)
                            : DmlBench.Run(devIndex, prec, mu, cfg.AiMatrix, cfg.AiSeconds, () => _aiStop, prog);
                var sens = SensorHub.Instance.EndRecording();
                lock (_aiResults) _aiResults.Add(r);
                if (r.Error == null && r.Verified && mu && !_aiStop && cfg.AiSeconds >= MinAiSeconds && r.Seconds >= cfg.AiSeconds * 0.9)
                    new ScoreEntry
                    {
                        Kind = "ai", Time = DateTime.Now.ToString("s"), Device = cpu ? "cpu" : "gpu", Score = Math.Round(r.Tops, cpu ? 3 : 2),
                        DurationS = Math.Round(r.Seconds, 1), Precision = prec, Matrix = cfg.AiMatrix, Gpu = cpu ? "" : devName,
                        Cpu = HardwareInfo.CpuName, Version = Jobs.Version, Valid = true, Detail = cpu ? CpuGemm.SimdName : null,
                        AvgCpuW = sens.cpuW, AvgGpuW = cpu ? null : sens.gpuW, MaxCpuTemp = sens.cpuTmax, MaxGpuTemp = sens.gpuTmax,
                    }.Append(cfg.ScoresPath);
            }
        });
    }

    void AiStop_Click(object sender, RoutedEventArgs e) { _aiStop = true; _artStop = true; BtnAiStop.IsEnabled = false; }

    const int MinAiSeconds = 10;
    bool _aiCpu;
    int _aiShown;
    void AiTick()
    {
        AiCurTest.Text = _aiCurName;
        AiCurVal.Text = _aiCurTops > 0 ? $"{Fmt.F(_aiCurTops, 1)} T/s" : "–";
        AiProg.Value = _aiFrac;
        if (_aiCurTops > 0) AiChart.Add(_aiClock.Elapsed.TotalSeconds, _aiCurTops, _aiCurTops);
        List<AiResult> snap;
        lock (_aiResults) snap = _aiResults.ToList();
        if (snap.Count != _aiShown) { _aiShown = snap.Count; RenderAiResults(snap); }
        if (_aiTask.IsCompleted)
        {
            _aiTask = null;
            _aiCurTops = 0;
            BtnAiStop.IsEnabled = false; AiSettings.IsEnabled = true;
            AiStatus.Text = _aiStop ? "Abgebrochen." : (int)SlAiDur.Value >= MinAiSeconds
                ? "Fertig – Ergebnisse geprüft und in der Bestenliste gespeichert."
                : $"Fertig – Testlauf (unter {MinAiSeconds} s je Test wird nicht gespeichert).";
            AiCurTest.Text = "–"; AiCurVal.Text = "–";
            RenderAiResults(snap);
            RefreshBoard();
        }
    }

    void RenderAiResults(List<AiResult> res)
    {
        AiResults.Children.Clear();
        AiEmpty.Visibility = res.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var hero = res.FirstOrDefault(r => r.Precision == (_aiCpu ? "int8" : "fp16") && r.MatrixUnits && r.Error == null)
                   ?? res.FirstOrDefault(r => r.MatrixUnits && r.Error == null);
        if (hero != null)
        {
            AiHero.Text = hero.Tops < 1 ? $"{Fmt.N((long)(hero.Tops * 1000))} {(hero.Precision == "int8" ? "GOPS" : "GFLOPS")}" : $"{Fmt.F(hero.Tops, 1)} {(hero.Precision == "int8" ? "TOPS" : "TFLOPS")}";
            AiHero.Foreground = hero.Verified ? B("Text") : B("Bad");
        }
        double max = res.Count > 0 ? Math.Max(0.001, res.Max(r => r.Tops)) : 1;
        foreach (var grp in res.GroupBy(r => r.Precision))
        {
            var withMu = grp.FirstOrDefault(r => r.MatrixUnits);
            var without = grp.FirstOrDefault(r => !r.MatrixUnits);
            var box = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            var head = new DockPanel();
            string unit = grp.Key == "int8" ? "TOPS" : "TFLOPS";
            if (withMu != null && without != null && without.Tops > 0 && withMu.Error == null)
            {
                double f = withMu.Tops / without.Tops;
                var pill = new Border { Style = (Style)FindResource("Pill"), Background = f >= 1.5 ? new SolidColorBrush(Color.FromArgb(0x33, 0x34, 0xC7, 0x7B)) : B("Card2") };
                pill.Child = new TextBlock { Text = f >= 1.5 ? $"{(_aiCpu ? "SIMD" : "KI-Kerne")}: × {Fmt.F(f, 1)} schneller" : "KI-Kerne werden hier nicht genutzt", FontSize = 11.5 };
                DockPanel.SetDock(pill, Dock.Right);
                head.Children.Add(pill);
            }
            head.Children.Add(new TextBlock { Text = grp.Key.ToUpper(), FontSize = 14, FontWeight = FontWeights.SemiBold });
            box.Children.Add(head);
            foreach (var r in new[] { withMu, without })
            {
                if (r == null) continue;
                var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                row.Children.Add(new TextBlock { Text = r.MatrixUnits ? (_aiCpu ? "mit SIMD" : "mit KI-Kernen") : (_aiCpu ? "ohne SIMD (skalar)" : "ohne (Shader)"), Foreground = B("Sub"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
                var track = new Grid { Height = 10, VerticalAlignment = VerticalAlignment.Center };
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.002, r.Tops / max), GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.002, 1 - r.Tops / max), GridUnitType.Star) });
                var bar = new Border { CornerRadius = new CornerRadius(5), Background = r.MatrixUnits ? B("AiGrad") : B("Muted") };
                track.Children.Add(new Border { CornerRadius = new CornerRadius(5), Background = B("Card2") }.Also(b => Grid.SetColumnSpan(b, 2)));
                track.Children.Add(bar);
                Grid.SetColumn(track, 1);
                row.Children.Add(track);
                string val = r.Error != null ? "nicht unterstützt" : (r.Tops < 1 ? $"{Fmt.F(r.Tops * 1000, 0)} G{unit[1..]}" : $"{Fmt.F(r.Tops, 2)} {unit}") + $"  {(r.Verified ? "✓" : "✗ falsch")}";
                var vt = new TextBlock { Text = val, FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, ToolTip = r.Error };
                if (r.Error != null || !r.Verified) vt.Foreground = B("Warn");
                Grid.SetColumn(vt, 2);
                row.Children.Add(vt);
                box.Children.Add(row);
            }
            AiResults.Children.Add(box);
        }
    }

    // =================================================================== Bestenliste
    void BoardRefresh_Click(object sender, RoutedEventArgs e) => RefreshBoard();
    void BoardFilter_Changed(object sender, RoutedEventArgs e) => RefreshBoard();

    static string MathValue(ScoreEntry r) => r.Kind switch
    {
        "nbody" => $"{Fmt.N((long)r.Score)} GFLOPS",
        "collatz" => $"{Fmt.Rate(r.Score)} /s",
        "blackhole" => $"{Fmt.F(r.Score, 2)} Mrd./s",
        "singularity" => $"{Fmt.N((long)r.Score)} Punkte",
        "disk" => $"{Fmt.N((long)r.Score)} MB/s",
        "ram" => $"{Fmt.F(r.Score, 1)} GB/s",
        "pi" or "fib" => $"{r.DurationS:0.00} s",
        _ => Fmt.F(r.Score, 1),
    };

    void RefreshBoard()
    {
        if (BoardRows == null) return;
        var path = Path.Combine(string.IsNullOrWhiteSpace(TbDir?.Text) ? _cfg.SaveDir : TbDir.Text.Trim(), "scores.jsonl");
        BoardPath.Text = path;
        string kind = BkAi.IsChecked == true ? "ai" : BkPi.IsChecked == true ? "pi" : BkFib.IsChecked == true ? "fib"
                    : BkNBody.IsChecked == true ? "nbody" : BkCollatz.IsChecked == true ? "collatz" : BkBh.IsChecked == true ? "singularity"
                    : BkDisk.IsChecked == true ? "disk" : BkRam.IsChecked == true ? "ram" : "prime";
        string dev = BfCpu.IsChecked == true ? "cpu" : BfGpu.IsChecked == true ? "gpu" : BfHybrid.IsChecked == true ? "hybrid" : null;
        var rows = ScoreEntry.ReadAll(path).Where(s => s.Valid && (s.Kind == kind || kind == "fib" && s.Kind == "fibprime")).ToList();
        string DevOf(ScoreEntry r) => r.Device == "ai" ? "gpu" : r.Device;           // ältere KI-Einträge
        if (dev != null) rows = rows.Where(r => DevOf(r) == dev).ToList();
        rows = kind switch
        {
            "prime" => rows.OrderByDescending(r => r.ShownPoints).ToList(),
            // π/Fibonacci: gleiche Aufgabe = vergleichbar → nach Größe gruppiert, dann nach Zeit
            "pi" or "fib" => rows.OrderByDescending(r => r.Numbers).ThenBy(r => r.DurationS).ToList(),
            "ai" => rows.OrderBy(r => r.Precision switch { "fp16" => 0, "fp32" => 1, "int8" => 2, _ => 3 }).ThenByDescending(r => r.Score).ToList(),
            _ => rows.OrderByDescending(r => r.Score).ToList(),
        };
        rows = rows.Take(60).ToList();
        BoardRows.Children.Clear();

        Grid Row(bool header)
        {
            var g = new Grid { Margin = new Thickness(12, header ? 8 : 0, 12, 0), MinHeight = header ? 28 : 48 };
            foreach (var w in new[] { 44.0, 210, 96, -1, 160 })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
            return g;
        }
        TextBlock Cell(Grid g, int col, string text, Brush fg = null, double size = 13, bool bold = false)
        {
            var t = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
            if (fg != null) t.Foreground = fg;
            Grid.SetColumn(t, col);
            g.Children.Add(t);
            return t;
        }
        string valueHead = kind switch { "prime" => "Punkte", "ai" => "Leistung", "pi" or "fib" => "Rechenzeit", "nbody" => "GFLOPS", "blackhole" => "Geodäten-Schritte / s", "singularity" => "Punkte", "disk" => "SEQ Lesen", "ram" => "Lesen", _ => "Startwerte / s" };
        var h = Row(true);
        Cell(h, 0, "#", B("Muted"), 12); Cell(h, 1, valueHead, B("Muted"), 12); Cell(h, 2, "Gerät", B("Muted"), 12);
        Cell(h, 3, "Details", B("Muted"), 12); Cell(h, 4, "Datum", B("Muted"), 12);
        BoardRows.Children.Add(h);
        if (rows.Count == 0)
        {
            BoardRows.Children.Add(new TextBlock
            {
                Text = kind switch
                {
                    "prime" => "Noch keine gültigen Läufe. Primzahlen → Benchmark → Standard (3 Minuten) starten.",
                    "ai" => "Noch keine KI-Läufe (mindestens 10 s je Test).",
                    "singularity" => "Noch keine Läufe. Seite „Singularität“ → Test starten.",
                    "disk" => "Noch keine Läufe. Seite „Datenträger“ → Start.",
                    "ram" => "Noch keine Läufe. Seite „Arbeitsspeicher“ → Start.",
                    _ => "Noch keine Läufe. Seite „Mathe-Labor“ → Start.",
                },
                Foreground = B("Muted"), Margin = new Thickness(14, 16, 14, 16),
            });
            return;
        }
        string Watts(ScoreEntry r)
        {
            var parts = new List<string>();
            if (r.AvgCpuW != null) parts.Add($"CPU {r.AvgCpuW:0} W");
            if (r.AvgGpuW != null) parts.Add($"GPU {r.AvgGpuW:0} W");
            if (r.MaxCpuTemp != null) parts.Add($"CPU max {r.MaxCpuTemp:0} °C");
            if (r.MaxGpuTemp != null) parts.Add($"GPU max {r.MaxGpuTemp:0} °C");
            return parts.Count > 0 ? " · " + string.Join(", ", parts) : "";
        }
        int rank = 0;
        var podium = new List<(int rank, string big, string small, string dev, string time)>();
        foreach (var r in rows)
        {
            rank++;
            var g = Row(false);
            var bg = new Border { Background = rank % 2 == 1 ? B("Card2") : Brushes.Transparent, CornerRadius = new CornerRadius(6), Margin = new Thickness(-12, 2, -12, 2) };
            Grid.SetColumnSpan(bg, 5);
            g.Children.Add(bg);
            Cell(g, 0, rank.ToString(), rank <= 3 ? B("Warn") : B("Sub"), 14, true);
            var valuePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string big, small;
            switch (kind)
            {
                case "prime":
                    big = $"{Fmt.N((long)Math.Round(r.ShownPoints))} Punkte";
                    small = $"Ø {Fmt.Rate(r.Score)} Zahlen/s";
                    break;
                case "ai" when r.Precision == "bild":
                    big = $"{r.Score:0.0} Bilder/s";
                    small = "Bildgenerierung";
                    break;
                case "ai":
                    string unit = r.Precision == "int8" ? "TOPS" : "TFLOPS";
                    big = r.Score < 1 ? $"{Fmt.N((long)(r.Score * 1000))} G{unit[1..]}" : $"{Fmt.F(r.Score, 2)} {unit}";
                    small = r.Precision?.ToUpper();
                    break;
                case "pi" or "fib" when r.Kind == "fibprime":
                    big = $"{r.DurationS:0.0} s";
                    small = "Primzahlsuche";
                    break;
                case "pi" or "fib":
                    big = $"{r.DurationS:0.000} s";
                    small = $"{Fmt.Rate(r.Score)} Stellen/s";
                    break;
                case "nbody":
                    big = $"{Fmt.N((long)r.Score)} GFLOPS";
                    small = $"{Fmt.N(r.Numbers)} Körper";
                    break;
                case "singularity":
                    big = $"{Fmt.N((long)r.Score)} Punkte";
                    small = r.Detail;
                    break;
                case "disk":
                    big = $"{Fmt.N((long)r.Score)} MB/s";
                    small = r.Gpu;
                    break;
                case "ram":
                    big = $"{Fmt.F(r.Score, 1)} GB/s";
                    small = "Bandbreite Lesen";
                    break;
                default:
                    big = $"{Fmt.Rate(r.Score)} /s";
                    small = $"bis {Fmt.N(r.Numbers)}";
                    break;
            }
            valuePanel.Children.Add(new TextBlock { Text = big, FontSize = 14.5, FontWeight = FontWeights.SemiBold });
            valuePanel.Children.Add(new TextBlock { Text = small, FontSize = 11.5, Foreground = B("Sub") });
            Grid.SetColumn(valuePanel, 1);
            g.Children.Add(valuePanel);
            string d = DevOf(r);
            var pill = new Border { Style = (Style)FindResource("Pill"), VerticalAlignment = VerticalAlignment.Center };
            pill.Child = new TextBlock { Text = d.ToUpper(), FontSize = 11.5, Foreground = d == "cpu" ? B("Cpu") : d == "gpu" ? B("Accent") : B("Ai") };
            Grid.SetColumn(pill, 2);
            g.Children.Add(pill);
            string det = kind switch
            {
                "prime" => $"bis {Fmt.N(r.Numbers)} · " + (r.Device == "gpu" ? r.Gpu : r.Device == "cpu" ? $"{r.Threads} Threads" : $"{r.Threads} Thr. + {r.Gpu}")
                           + (r.PeakRate > 0 ? $" · Spitze {Fmt.Rate(r.PeakRate)}" : ""),
                "ai" when r.Precision == "bild" => (d == "cpu" ? r.Cpu : r.Gpu) + " · " + r.Detail,
                "ai" => (d == "cpu" ? $"{r.Cpu} · {r.Detail}" : r.Gpu) + $" · Matrix {r.Matrix}",
                _ => (d == "gpu" && !string.IsNullOrEmpty(r.Gpu) ? r.Gpu + " · " : "") + r.Detail,
            } + Watts(r);
            Cell(g, 3, det, B("Sub"), 12.5).ToolTip = det + $"\n{r.Cpu}";
            Cell(g, 4, r.Time.Replace('T', ' '), B("Sub"), 12.5);
            BoardRows.Children.Add(g);
            if (rank <= 3) podium.Add((rank, big, small, d.ToUpper(), r.Time.Replace('T', ' ')));
        }
        // Podium: die besten drei groß und nummeriert über der Tabelle
        if (podium.Count > 0)
        {
            var pg = new UniformGrid { Columns = 3, Margin = new Thickness(6, 6, 6, 14) };
            foreach (var (rk, bg2, sm, dv, dt) in podium)
            {
                var num = new TextBlock { Text = rk.ToString("00"), FontSize = 46, Margin = new Thickness(0, -6, 0, 0) }
                    .Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight").Res(TextBlock.ForegroundProperty, rk == 1 ? "Accent" : "Muted");
                var val = new TextBlock { Text = bg2, FontSize = 22, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) }
                    .Res(TextBlock.FontFamilyProperty, "NumFont").Res(TextBlock.FontWeightProperty, "NumWeight").Res(TextBlock.ForegroundProperty, "Text");
                var sub = new TextBlock { Text = sm, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }.Res(TextBlock.ForegroundProperty, "Sub");
                var meta = new TextBlock { Text = $"{dv} · {dt}", FontSize = 10.5, Margin = new Thickness(0, 10, 0, 0) }.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Muted");
                var card = new Border { Style = (Style)FindResource("CardBox"), Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(20, 16, 20, 16),
                                        Child = new StackPanel { Children = { num, val, sub, meta } } };
                if (rk == 1) card.Res(Border.BackgroundProperty, "HeroGrad").Res(Border.BorderBrushProperty, "Accent");
                pg.Children.Add(card);
            }
            BoardRows.Children.Insert(0, pg);
        }
    }

    // =================================================================== Zahl prüfen
    void TbTest_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Test_Click(sender, e); }

    async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_testCts != null) { _testCts.Cancel(); return; }
        var input = TbTest.Text.Trim();
        if (input.Length == 0) return;
        _testCts = new CancellationTokenSource();
        var ct = _testCts.Token;
        _testProgress = 0;
        BtnTest.Content = "Abbrechen";
        TestProg.Visibility = Visibility.Visible;
        var sw = Stopwatch.StartNew();
        string res;
        try { res = await Task.Run(() => NumberTheory.Check(input, p => _testProgress = p, ct)); }
        catch (OperationCanceledException) { res = "abgebrochen"; }
        catch (Exception ex) { res = "Fehler: " + ex.Message; }
        _testCts = null;
        BtnTest.Content = "Prüfen";
        TestProg.Visibility = Visibility.Hidden;

        bool prime = res.Contains("PRIM");
        var g = new Grid { Margin = new Thickness(12, 8, 12, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock
        {
            Text = prime ? "" : "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center,
        }.Res(TextBlock.ForegroundProperty, prime ? "Good" : "Sub"));
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = input.Length > 80 ? input[..80] + "…" : input, FontSize = 14, FontWeight = FontWeights.SemiBold });
        sp.Children.Add(new TextBlock { Text = res, FontSize = 12.5, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "Sub"));
        Grid.SetColumn(sp, 1);
        g.Children.Add(sp);
        var t = new TextBlock { Text = $"{sw.Elapsed.TotalSeconds:0.000} s", VerticalAlignment = VerticalAlignment.Center }.Res(TextBlock.ForegroundProperty, "Muted");
        Grid.SetColumn(t, 2);
        g.Children.Add(t);
        TestRows.Children.Insert(0, g);
        TestEmpty.Visibility = Visibility.Collapsed;
    }

    // =================================================================== Erklärungen
    internal void ShowHelp(string key)
    {
        if (!Help.Topics.TryGetValue(key, out var t)) return;
        HelpTitle.Text = t.title;
        HelpBody.Children.Clear();
        foreach (var para in t.text)
            HelpBody.Children.Add(new TextBlock { Text = para, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), LineHeight = 22 });
        HelpOverlay.Visibility = Visibility.Visible;
    }
    void Help_Click(object sender, RoutedEventArgs e) => ShowHelp((string)((FrameworkElement)sender).Tag);
    void HelpMath_Click(object sender, RoutedEventArgs e) => ShowHelp(MathKind);
    void HelpClose_Click(object sender, RoutedEventArgs e) => HelpOverlay.Visibility = Visibility.Collapsed;
    void HelpOverlay_Click(object sender, MouseButtonEventArgs e) => HelpOverlay.Visibility = Visibility.Collapsed;
    void HelpCard_Click(object sender, MouseButtonEventArgs e) => e.Handled = true;

    // =================================================================== Info
    void BuildInfo()
    {
        // Sprache
        CbLang.Items.Clear();
        foreach (var s in new[] { "Automatisch (Windows-Sprache)", "Deutsch", "English" }) CbLang.Items.Add(Loc.T(s));
        CbLang.SelectedIndex = _cfg.Language switch { "de" => 1, "en" => 2, _ => 0 };
        CbLang.SelectionChanged += (_, _) =>
        {
            _cfg.Language = CbLang.SelectedIndex switch { 1 => "de", 2 => "en", _ => "auto" };
            try { _cfg.Save(); } catch { }
            LangHint.Text = Loc.T("Die Sprache wird nach einem Neustart von PrimSieb übernommen.");
        };
        FilesInfo.Text = Loc.T($"Einstellungen: {AppConfig.ConfigPath}\nScores, Checkpoint, Primzahl-Dateien: gewählter Speicherort (Standard {AppConfig.DefaultDir})");
        BuildInfoText();
    }

    /// <summary>„Technik im Detail“ – wird beim Umschalten des Designs neu aufgebaut.</summary>
    void BuildInfoText()
    {
        InfoText.Children.Clear();
        void H(string s) => InfoText.Children.Add(new TextBlock { Text = s, FontSize = 15, Style = (Style)FindResource("H2"), Margin = new Thickness(0, 14, 0, 6) });
        void P(string s) => InfoText.Children.Add(new TextBlock { Text = s, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4), LineHeight = 20 }.Res(TextBlock.ForegroundProperty, "Sub"));
        H("Algorithmus");
        P("Segmentiertes Sieb des Eratosthenes. Nur ungerade Zahlen, 1 Bit pro Zahl. Die Primzahlen 3–61 werden wortweise über vorberechnete Bitmuster gesiebt, alle anderen in L1-Cache-großen Blöcken. Einzelne große Zahlen: Miller-Rabin, Mersenne-Zahlen: Lucas-Lehmer.");
        H("CPU, GPU, Hybrid – herstellerunabhängig");
        P("CPU: beliebiger x64-Prozessor (Intel, AMD), ein Thread pro gewähltem CPU-Thread. GPU: OpenCL – läuft auf Intel Arc/Iris, AMD Radeon und NVIDIA GeForce, sobald der normale Grafiktreiber installiert ist. Beim ersten Start pro Grafikkarte werden Local-Memory- und Work-Group-Größe automatisch ausgemessen (Auto-Tuning).");
        P("GPU-Technik: Jede Work-Group siebt ein Stück im Local Memory. Pro Stück ein 64-Bit-Startwert, innen wird mit 32-Bit-Indizes gerechnet (64-Bit ist auf vielen GPUs emuliert). Der Rest „Start mod p“ wird mit mul_hi (128-Bit-Zwischenergebnis) per Barrett-Reduktion berechnet.");
        P("Hybrid: gemeinsame Work-Queue mit atomarem Zähler. Die CPU-Threads holen sich einzelne Segmente, die GPU ganze Batches (Double-Buffering, ein eigener Thread füttert sie). Die Ergebnisse werden nach Startwert sortiert zusammengesetzt.");
        H("Punkte");
        P("Jede Sekunde kommen so viele Punkte dazu, wie in dieser Sekunde Milliarden Zahlen geprüft wurden – die Punkte werden aufaddiert. Am Ende gilt also: 1 Punkt = 1 Milliarde geprüfte Zahlen im festen 3-Minuten-Lauf ab 2. Gezählt werden Zahlen, nicht Primzahlen (die werden bei großen Zahlen seltener). Ein schnellerer Rechner kommt in den 3 Minuten weiter und sammelt mehr Punkte; weil die Dauer fest ist, sind alle Läufe direkt vergleichbar.");
        P("Gewertet wird nur, wenn der Lauf nicht abgebrochen wurde und alle erreichten Kontrollwerte stimmen: π(10⁸) = 5.761.455, π(10⁹) = 50.847.534, π(10¹⁰) … π(10¹⁴). Wegen dieser Kontrolle sind nur Segmentgrößen wählbar, die 10⁸ teilen. Der Kurztest (30 s) zeigt die Punkte an, wird aber nicht gespeichert.");
        H("Mathe-Labor");
        P("π-Nachkommastellen: Chudnovsky-Formel mit Binary Splitting, eigene Großzahl-Arithmetik in Basis 10⁹ mit NTT-Multiplikation (drei Primzahlen, chinesischer Restsatz) auf allen Kernen. Fibonacci: Fast Doubling mit derselben Arithmetik. N-Körper: Gravitation aller Paare, GPU per OpenCL mit Local-Memory-Kacheln, CPU mit AVX. Collatz: alle Startwerte ab 1, GPU und CPU, 64-Bit-Überläufe exakt mit 128 Bit.");
        P("Jeder Test prüft sein Ergebnis: Multiplikationen modulo 2⁶¹−1, π gegen die Machin-Formel, Fibonacci modulo großer Primzahlen, N-Körper über Kräfte und Energieerhaltung, Collatz über bekannte Rekordhalter.");
        H("GPU-Sieb: Bucket-Verfahren");
        P("Große Siebprimzahlen treffen ein Stück im Local Memory höchstens einmal. Statt dass jede Work-Group für jede dieser Primzahlen einen Rest berechnet, markiert ein eigener Kernel sie einmal pro Segment direkt im Grafikspeicher; die Work-Groups übernehmen diese Markierungen. Bei 10¹³ ist das GPU-Sieb damit etwa 70 % schneller.");
        H("Singularität");
        P("GPU-Raytracing eines Schwarzen Lochs: Jeder Lichtstrahl folgt einer Null-Geodäte der Schwarzschild-Metrik (RK4-Integration der exakten Bahngleichung x'' = −3/2·h²·x/r⁵). Dadurch entstehen Einstein-Ring, Photonenring und das über und unter dem Loch sichtbare Bild der Scheibe. Die Akkretionsscheibe beginnt an der innersten stabilen Bahn (3 r_s), ihre Temperatur folgt dem Novikov-Thorne-Profil, Doppler-Aufhellung und gravitative Rotverschiebung ergeben die typische helle Seite (Intensität ∝ g⁴). Partikel im Paczyński-Wiita-Potential heizen die Scheibe. Physik-Kontrolle: kritischer Stoßparameter 3√3/2 r_s und Lichtablenkung gegen die Formel 2/b + 15π/(16b²).");
        P("Endlos-Modus: läuft, bis man stoppt – mit Temperatur- und Leistungsverlauf, ideal als Stresstest. Benchmark: 60 s bei 1080p mit fester Kamerafahrt, Ergebnis in Geodäten-Schritten pro Sekunde. „Ray Reconstruction“ im Sinne von NVIDIA DLSS ist ein trainiertes KI-Netz und nicht nachbaubar; stattdessen gibt es Supersampling, zeitliche Akkumulation und eine progressive Standbild-Verfeinerung.");
        H("Hardware-Raytracing (DXR)");
        P("Im RT-Modus der Singularität läuft ein zweiter Renderer über DirectX Raytracing 1.1 (Inline-RayQuery, Shader Model 6.5). 40.000 Felsbrocken aus 8 Grundformen bilden eine BVH (Bottom-Level je Form, Top-Level mit allen Brocken, jedes Bild neu gebaut, weil sie mit Kepler-Geschwindigkeit umlaufen). Die gekrümmten Lichtstrahlen werden weiter Schritt für Schritt integriert; jedes gerade Teilstück, das den Gürtel berührt, wird per RayQuery von den Raytracing-Kernen gegen die BVH geprüft. Getroffene Brocken werden per Path-Tracing beleuchtet: eine Zufallsstichprobe auf der leuchtenden Scheibe mit Schattenstrahl, dazu ein indirekter Lichtsprung – über viele Bilder gemittelt entsteht ein rauschfreies Bild mit weichen Schatten.");
        H("Neuronale Bildgenerierung");
        P("Ein CPPN (Compositional Pattern Producing Network) berechnet für jedes Pixel aus Koordinaten-Merkmalen über mehrere vollständig verbundene Schichten eine Farbe. Auf der GPU läuft jede Schicht als FP16-Matrixmultiplikation über DirectML (KI-Kerne) plus tanh, auf der CPU mit AVX. Die Animation entsteht durch langsames Verschieben der ersten Schicht. Kontrolle: 64 Pixel werden unabhängig in doppelter Genauigkeit nachgerechnet.");
        H("Sensoren");
        P("CPU-Takt und CPU-Leistung (RAPL) kommen ohne Treiber aus den Windows-Leistungsindikatoren. Intel-Grafikkarten liefern Temperatur, Takt, Leistung und Lüfter über die Intel Graphics Control Library. Die CPU-Temperatur (und NVIDIA/AMD-GPUs) liest LibreHardwareMonitor – das braucht Administratorrechte und den PawnIO-Treiber. Während eines Benchmarks werden Ø-Leistung und Höchsttemperatur mitgeschrieben und in der Bestenliste gezeigt.");
        H("KI-Kerne");
        P("CPU: eigene Matrix-Multiplikation mit AVX-512/AVX2 und FMA (FP32) bzw. 16-Bit-Multiply-Add (INT8), verglichen mit derselben Rechnung ohne SIMD.");
        P("XMX (Intel), Tensor Cores (NVIDIA) und WMMA/Matrix Cores (AMD) multiplizieren kleine Matrizen in geringer Genauigkeit. Für das Sieb bringen sie nichts – es besteht aus Bit-Operationen. Deshalb gibt es einen eigenen KI-Benchmark: Matrix-Multiplikation über DirectML (Teil von Windows, alle Hersteller). DirectML leitet sie über „Metacommands“ des Treibers an die Matrix-Einheiten. Zum Vergleich läuft dieselbe Rechnung ohne Metacommands als normaler Shader. Jedes Ergebnis wird stichprobenartig gegen die CPU geprüft.");
    }

    // =================================================================== Ende
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        try { CollectConfigSilent(); } catch { }
        if (_job != null) _job.StopRequested = true;
        _aiStop = true;
        _mathCts?.Cancel();
        _bhStop = true;
        _artStop = true;
        _diskCts?.Cancel();
        _ramCts?.Cancel();
        _checkCts?.Cancel();
        _testCts?.Cancel();
        try { _jobTask?.Wait(TimeSpan.FromSeconds(8)); } catch { }   // Checkpoint schreiben lassen
        try { _aiTask?.Wait(TimeSpan.FromSeconds(5)); } catch { }
        try { _mathTask?.Wait(TimeSpan.FromSeconds(5)); } catch { }
        try { _bhThread?.Join(3000); } catch { }
        try { _artThread?.Join(3000); } catch { }
        try { _diskThread?.Join(8000); } catch { }                // Testdatei aufräumen lassen
        try { _ramThread?.Join(3000); } catch { }                 // belegten Speicher freigeben
        SensorHub.Instance.Dispose();
        base.OnClosing(e);
    }

    void CollectConfigSilent()
    {
        if (_jobTask != null) return;
        var c = _cfg;
        c.Mode = ModeInf.IsChecked == true ? "unendlich" : ModeRange.IsChecked == true ? "bereich" : "benchmark";
        c.Device = DevCpu.IsChecked == true ? "cpu" : DevGpu.IsChecked == true ? "gpu" : "hybrid";
        c.Threads = (int)SlThreads.Value;
        c.ShortTest = DurShort.IsChecked == true;
        c.SaveDir = string.IsNullOrWhiteSpace(TbDir.Text) ? AppConfig.DefaultDir : TbDir.Text.Trim();
        c.Save();
    }
}

static class UiExt
{
    /// <summary>Eigenschaft an eine Design-Ressource binden (folgt dem Umschalten des Erscheinungsbilds).</summary>
    public static T Res<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement { e.SetResourceReference(p, key); return e; }
    public static void Let<T>(this T v, Func<T, int> f) => f(v);
    public static T Also<T>(this T v, Action<T> f) { f(v); return v; }
}
