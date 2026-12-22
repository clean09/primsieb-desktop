using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PrimSieb.Core;
using PrimSieb.MathLab;

namespace PrimSieb;

/// <summary>Seite „Mathe-Labor“: π, Fibonacci, N-Körper, Collatz.</summary>
public partial class MainWindow
{
    Task _mathTask;
    CancellationTokenSource _mathCts;
    volatile string _mathPhase = "";
    double _mathFrac;
    readonly ConcurrentQueue<string> _mathLog = new();
    readonly Dictionary<string, TextBlock> _mathTileVals = new();
    readonly ConcurrentDictionary<string, string> _mathTileNew = new();
    volatile string _mathCheck = "";
    volatile bool _mathCheckOk = true;
    Action _mathOnDone;

    // N-Körper-Anzeige
    readonly object _nbLock = new();
    float[] _nbPos, _nbVel;
    int _nbN;
    volatile bool _nbFrame;
    // Collatz-Anzeige
    volatile long[] _colHist;

    // 0 = endlos
    static readonly int[] PiSizes = { 100_000, 1_000_000, 10_000_000, 25_000_000, 0 };
    static readonly long[] FibSizes = { 1_000_000, 10_000_000, 100_000_000, 300_000_000, 0 };
    static readonly int[] NBodySizes = { 8_192, 16_384, 32_768, 65_536, 131_072, 262_144, 524_288 };
    static readonly int[] FibPrimeLimits = { 5_000, 10_000, 20_000, 0 };

    bool FibPrimeTask => FibTaskPrime.IsChecked == true;

    void FibTask_Changed(object sender, RoutedEventArgs e)
    {
        if (FibBigPanel == null || FibPrimePanel == null) return;
        FibBigPanel.Visibility = FibPrimeTask ? Visibility.Collapsed : Visibility.Visible;
        FibPrimePanel.Visibility = FibPrimeTask ? Visibility.Visible : Visibility.Collapsed;
        MathTab_Changed(null, null);
    }

    void FibView_Changed(object sender, RoutedEventArgs e)
    {
        if (VisFib == null) return;
        VisFib.Sunflower = FibViewFlower.IsChecked == true;
        VisFib.Refresh();
    }
    static readonly int[] Durations = { 20, 30, 60, 120, 0 };          // 0 = endlos (bis Stopp)

    string MathKind => MtFib.IsChecked == true ? "fib" : MtNBody.IsChecked == true ? "nbody" : MtCollatz.IsChecked == true ? "collatz" : "pi";

    void InitMath()
    {
        foreach (var d in PiSizes) CbPiDigits.Items.Add(d == 0 ? "Endlos: immer mehr Stellen (ohne Wertung)" : $"{Fmt.N(d)} Stellen");
        CbPiDigits.SelectedIndex = 1;
        foreach (var n in FibSizes) CbFibN.Items.Add(n == 0 ? "Endlos: n verdoppeln (ohne Wertung)" : $"n = {Fmt.N(n)}  (≈ {Fmt.N((long)(n * 0.20898764))} Stellen)");
        CbFibN.SelectedIndex = 2;
        foreach (var n in FibPrimeLimits) CbFibPrimeLimit.Items.Add(n == 0 ? "Endlos: ohne Obergrenze" : $"n ≤ {Fmt.N(n)}" + (n >= 20000 ? "  (einige Minuten)" : ""));
        CbFibPrimeLimit.SelectedIndex = 1;
        foreach (var n in NBodySizes) CbNBodyN.Items.Add($"{Fmt.N(n)} Körper" + (n >= 262_144 ? "  (nur GPU, sehr fordernd)" : ""));
        foreach (var sc in NBody.Scenarios) CbNbScene.Items.Add(sc);
        CbNbScene.SelectedIndex = 0;
        foreach (var c in new[] { "Galaxie", "Geschwindigkeit", "Heißes Gas" }) CbNbColor.Items.Add(c);
        CbNbColor.SelectedIndex = 0;
        CbNBodyN.SelectedIndex = 2;
        foreach (var s in Durations) { var t = s == 0 ? "Endlos (bis Stopp, ohne Wertung)" : $"{s} s"; CbNBodySec.Items.Add(t); CbCollatzSec.Items.Add(t); }
        CbNBodySec.SelectedIndex = 1; CbCollatzSec.SelectedIndex = 2;
        MathTab_Changed(null, null);
        // Neue N-Körper-Positionen bei jeder Bildschirmaktualisierung übernehmen (flüssig) – nur solange die Ansicht sichtbar ist
        _nbPumpHook = new Ui.FrameHook(NbPump);
        NbHost.IsVisibleChanged += (_, _) => _nbPumpHook.On = NbHost.IsVisible;
    }

    Ui.FrameHook _nbPumpHook;
    void NbPump()
    {
        if (!_nbFrame) return;
        lock (_nbLock)
        {
            _nbFrame = false;
            VisNBody.Label = $"{Fmt.N(_nbN)} Körper";
            VisNBody.SetData(_nbPos, _nbVel, _nbN);
        }
    }

    void NbView_Changed(object sender, RoutedEventArgs e)
    {
        if (VisNBody == null || CbNbColor == null || SlNbTrail == null || CkNbGlow == null) return;
        VisNBody.ColorMode = Math.Max(0, CbNbColor.SelectedIndex);
        VisNBody.Trail = SlNbTrail.Value;
        VisNBody.Glow = CkNbGlow.IsChecked == true;
        VisNBody.Redraw();
    }

    void NbDev_Changed(object sender, RoutedEventArgs e)
    {
        if (CbNBodyN == null) return;
        CbNBodyN.SelectedIndex = NbCpu.IsChecked == true ? 1 : 2;
    }

    void MathTab_Changed(object sender, RoutedEventArgs e)
    {
        if (MsPi == null || VisPiWalk == null) return;
        string k = MathKind;
        MsPi.Visibility = k == "pi" ? Visibility.Visible : Visibility.Collapsed;
        MsFib.Visibility = k == "fib" ? Visibility.Visible : Visibility.Collapsed;
        MsNBody.Visibility = k == "nbody" ? Visibility.Visible : Visibility.Collapsed;
        MsCollatz.Visibility = k == "collatz" ? Visibility.Visible : Visibility.Collapsed;
        VisPiWalk.Visibility = k == "pi" ? Visibility.Visible : Visibility.Collapsed;
        VisPiFreq.Visibility = k == "pi" ? Visibility.Visible : Visibility.Collapsed;
        VisFib.Visibility = k == "fib" ? Visibility.Visible : Visibility.Collapsed;
        NbHost.Visibility = k == "nbody" ? Visibility.Visible : Visibility.Collapsed;
        BtnNbFull.Visibility = k == "nbody" ? Visibility.Visible : Visibility.Collapsed;
        VisCollatz.Visibility = k == "collatz" ? Visibility.Visible : Visibility.Collapsed;
        if (_mathTask == null)
            SetMathTiles(k switch
            {
                "pi" => new[] { "Rechenzeit", "Stellen pro Sekunde", "Multiplikationen", "Prüfung" },
                "fib" => FibPrimeTask ? new[] { "Rechenzeit", "Gefunden", "Größte (Stellen)", "Prüfung" }
                                      : new[] { "Rechenzeit", "Stellen von F(n)", "Stellen pro Sekunde", "Prüfung" },
                "nbody" => new[] { "GFLOPS", "Kräfte pro Sekunde", "Zeitschritte", "Energie-Abweichung" },
                _ => new[] { "Geprüft bis", "Startwerte pro Sekunde", "Längste Folge", "Kontrollen" },
            });
    }

    void SetMathTiles(string[] titles)
    {
        MathTiles.Children.Clear();
        _mathTileVals.Clear();
        foreach (var t in titles)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = t, Style = (Style)FindResource("TileTitle") });
            var v = new TextBlock { Text = "–", Style = (Style)FindResource("TileValue") };
            sp.Children.Add(v);
            _mathTileVals[t] = v;
            MathTiles.Children.Add(new Border { Style = (Style)FindResource("Tile"), Child = sp });
        }
    }

    void Tile(string title, string value) => _mathTileNew[title] = value;
    void MLog(string s) => _mathLog.Enqueue(s);

    void MathStop_Click(object sender, RoutedEventArgs e)
    {
        _mathCts?.Cancel();
        BtnMathStop.IsEnabled = false;
        MathStatus.Text = "Stoppe …";
    }

    void MathStart_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (!CollectConfig()) return;
        string kind = MathKind;
        if ((kind == "nbody" && NbGpu.IsChecked == true || kind == "collatz" && CoGpu.IsChecked == true) && _clDevs.Count == 0)
        {
            Msg("Keine OpenCL-Grafikkarte gefunden – bitte CPU wählen.", "PrimSieb");
            return;
        }
        MathTab_Changed(null, null);
        MathLog.Clear();
        _mathCheck = ""; _mathCheckOk = true;
        MathCheck.Text = ""; MathProg.Value = 0; MathProg.Visibility = Visibility.Visible; MathLog.Visibility = Visibility.Visible; _mathFrac = 0;
        _mathCts = new CancellationTokenSource();
        var ct = _mathCts.Token;
        var cfg = _cfg.Clone();
        BtnMathStop.IsEnabled = true;
        MathSettings.IsEnabled = false;
        MathStatus.Text = "Läuft …";
        _mathOnDone = null;
        SensorHub.Instance.BeginRecording();
        // Auswahl hier (UI-Thread) lesen – die Rechnung läuft in einem anderen Thread
        int piDigits = PiSizes[Math.Max(0, CbPiDigits.SelectedIndex)];
        long fibN = FibSizes[Math.Max(0, CbFibN.SelectedIndex)];
        int nbN = NBodySizes[Math.Max(0, CbNBodyN.SelectedIndex)];
        int nbSec = Durations[Math.Max(0, CbNBodySec.SelectedIndex)], coSec = Durations[Math.Max(0, CbCollatzSec.SelectedIndex)];
        bool piSave = CkPiSave.IsChecked == true, fibSave = CkFibSave.IsChecked == true;
        bool fibPrime = FibPrimeTask;
        int fibLimit = FibPrimeLimits[Math.Max(0, CbFibPrimeLimit.SelectedIndex)];
        bool nbGpu = NbGpu.IsChecked == true, coGpu = CoGpu.IsChecked == true;
        int nbScene = Math.Max(0, CbNbScene.SelectedIndex);
        VisNBody.DeviceKey = cfg.ClDeviceKey;
        if (!nbGpu && nbN > 131_072) { Msg("Mehr als 131.072 Körper nur auf der GPU – auf der CPU würde ein Schritt Minuten dauern.", "PrimSieb"); _mathTask = null; MathSettings.IsEnabled = true; BtnMathStop.IsEnabled = false; SensorHub.Instance.EndRecording(); return; }
        _mathEndless = kind switch
        {
            "pi" => piDigits == 0,
            "fib" => fibPrime ? fibLimit == 0 : fibN == 0,
            "nbody" => nbSec == 0,
            _ => coSec == 0,
        };
        while (_mathUi.TryDequeue(out _)) { }
        if (kind == "collatz") VisCollatzLive.Reset();
        if (kind == "fib") { FibCalc.LiveBox = null; FibPrimes.LiveTested = 0; _fibFound = null; VisFib.Primes = null; }
        _mathTask = kind switch
        {
            "pi" => piDigits == 0 ? Task.Run(() => RunPiEndless(ct)) : Task.Run(() => RunPi(piDigits, piSave, cfg, ct)),
            "fib" => fibPrime ? (fibLimit == 0 ? Task.Run(() => RunFibPrimesEndless(ct)) : Task.Run(() => RunFibPrimes(fibLimit, cfg, ct)))
                              : (fibN == 0 ? Task.Run(() => RunFibEndless(ct)) : Task.Run(() => RunFib(fibN, fibSave, cfg, ct))),
            "nbody" => RunNBodyAsync(nbGpu, nbN, nbSec, cfg, ct, nbScene),
            _ => Task.Run(() => RunCollatz(coGpu, coSec, cfg, ct)),
        };
    }

    void SaveMath(AppConfig cfg, ScoreEntry e)
    {
        var s = SensorHub.Instance.EndRecording();
        e.AvgCpuW = s.cpuW; e.AvgGpuW = e.Device == "gpu" ? s.gpuW : null; e.MaxCpuTemp = s.cpuTmax; e.MaxGpuTemp = s.gpuTmax;
        e.Time = DateTime.Now.ToString("s"); e.Cpu = HardwareInfo.CpuName; e.Version = Jobs.Version;
        if (e.Valid) e.Append(cfg.ScoresPath);
    }

    // ------------------------------------------------------------------ π
    void RunPi(int digits, bool save, AppConfig cfg, CancellationToken ct)
    {
        MLog($"π auf {Fmt.N(digits)} Nachkommastellen (Chudnovsky, {Environment.ProcessorCount} Threads) …");
        var r = PiCalc.Compute(digits, (ph, f) => { _mathPhase = ph; _mathFrac = f; }, ct);
        bool tailOk = true;
        if (digits == 1_000_000)
        {
            tailOk = r.Fraction.EndsWith("5779458151");
            MLog($"Bekannte Endziffern der 1. Million „…5779458151“: {(tailOk ? "✓" : "✗")}");
        }
        bool ok = r.Verified && tailOk;
        Tile("Rechenzeit", $"{r.Seconds:0.00} s");
        Tile("Stellen pro Sekunde", Fmt.Rate(digits / r.Seconds / 1e6));
        Tile("Multiplikationen", Fmt.N(r.Multiplications));
        Tile("Prüfung", ok ? "✓ korrekt" : "✗ Fehler");
        _mathCheck = r.Check; _mathCheckOk = ok;
        MLog($"Fertig: {r.Seconds:0.00} s (Reihe {r.SeriesSeconds:0.00} s, Wurzel/Kehrwert {r.FinalSeconds:0.00} s)");
        MLog($"3,{r.Fraction[..60]}…");
        MLog($"…{r.Fraction[^60..]}");
        if (save)
        {
            Directory.CreateDirectory(cfg.SaveDir);
            var path = Path.Combine(cfg.SaveDir, $"pi_{digits}.txt");
            File.WriteAllText(path, "3." + r.Fraction);
            MLog("Gespeichert: " + path);
        }
        var counts = new double[10];
        foreach (char c in r.Fraction) counts[c - '0']++;
        _mathOnDone = () =>
        {
            VisPiWalk.Set(r.Fraction, 400_000);
            VisPiFreq.Reference = digits / 10.0;
            VisPiFreq.Set(counts, Enumerable.Range(0, 10).Select(i => i.ToString()).ToArray());
        };
        SaveMath(cfg, new ScoreEntry
        {
            Kind = "pi", Device = "cpu", Threads = Environment.ProcessorCount, Score = Math.Round(digits / r.Seconds / 1e6, 3),
            Unit = "Mio Stellen/s", DurationS = Math.Round(r.Seconds, 3), Numbers = digits, Detail = $"{Fmt.N(digits)} Stellen", Valid = ok,
        });
    }

    // ------------------------------------------------------------------ Fibonacci
    void RunFib(long n, bool save, AppConfig cfg, CancellationToken ct)
    {
        MLog($"F({Fmt.N(n)}) per Fast Doubling …");
        var r = FibCalc.Compute(n, (ph, f) => { _mathPhase = ph; _mathFrac = f; }, ct);
        Tile("Rechenzeit", $"{r.Seconds:0.000} s");
        Tile("Stellen von F(n)", Fmt.N(r.DigitCount));
        Tile("Stellen pro Sekunde", Fmt.Rate(r.DigitCount / Math.Max(r.Seconds, 1e-6) / 1e6));
        Tile("Prüfung", r.Verified ? "✓ korrekt" : "✗ Fehler");
        _mathCheck = r.Check; _mathCheckOk = r.Verified;
        MLog($"F({Fmt.N(n)}) hat {Fmt.N(r.DigitCount)} Stellen, berechnet in {r.Seconds:0.000} s");
        MLog($"Anfang: {r.Head}…");
        MLog($"Ende:   …{r.Tail}");
        if (save)
        {
            Directory.CreateDirectory(cfg.SaveDir);
            var path = Path.Combine(cfg.SaveDir, $"fibonacci_{n}.txt");
            File.WriteAllText(path, r.Value.ToString());
            MLog("Gespeichert: " + path);
        }
        _mathOnDone = () =>
        {
            VisFib.Info = $"F({Fmt.N(n)}) = {r.Head[..Math.Min(16, r.Head.Length)]}…\n{Fmt.N(r.DigitCount)} Stellen – F(n+1)/F(n) trifft φ auf ≈ {Fmt.N(r.DigitCount * 2L)} Stellen genau.";
            VisFib.Refresh();
        };
        SaveMath(cfg, new ScoreEntry
        {
            Kind = "fib", Device = "cpu", Threads = Environment.ProcessorCount, Score = Math.Round(r.DigitCount / Math.Max(r.Seconds, 1e-6) / 1e6, 3),
            Unit = "Mio Stellen/s", DurationS = Math.Round(r.Seconds, 3), Numbers = n, Detail = $"F({Fmt.N(n)}), {Fmt.N(r.DigitCount)} Stellen", Valid = r.Verified,
        });
    }

    void RunFibPrimes(int limit, AppConfig cfg, CancellationToken ct)
    {
        MLog($"Suche Fibonacci-Primzahlen F(n) bis n = {Fmt.N(limit)} auf {Environment.ProcessorCount} Threads …");
        var sw = Stopwatch.StartNew();
        int count = 0, maxDigits = 0;
        var found = new List<int>();
        var r = FibPrimes.Search(limit,
            (k, total) => { _mathFrac = (double)k / total; _mathPhase = $"{Fmt.N(k)} / {Fmt.N(total)} Indizes"; Tile("Rechenzeit", $"{sw.Elapsed.TotalSeconds:0.0} s"); },
            (n, d) =>
            {
                lock (found) { found.Add(n); count++; maxDigits = Math.Max(maxDigits, d); }
                MLog($"Fibonacci-Primzahl: F({Fmt.N(n)}) mit {Fmt.N(d)} Stellen");
                Tile("Gefunden", count.ToString());
                Tile("Größte (Stellen)", Fmt.N(maxDigits));
                _fibFound = found.ToArray();
            }, ct);
        Tile("Rechenzeit", $"{r.Seconds:0.0} s");
        Tile("Gefunden", r.Found.Count.ToString());
        Tile("Größte (Stellen)", Fmt.N(r.Found.Count > 0 ? r.Found.Max(f => f.digits) : 0));
        Tile("Prüfung", r.Verified ? "✓ korrekt" : "✗ Fehler");
        _mathCheck = r.Check; _mathCheckOk = r.Verified;
        MLog($"Fertig: {r.Found.Count} Fibonacci-Primzahlen, {Fmt.N(r.Tested)} Indizes geprüft ({Fmt.N(r.TrialEliminated)} per Teilertest ausgeschlossen) in {r.Seconds:0.0} s");
        MLog("Indizes: " + string.Join(", ", r.Found.Select(f => f.n)));
        _fibFound = r.Found.Select(f => f.n).ToArray();
        _mathOnDone = () => { VisFib.Primes = _fibFound; VisFib.Info = $"{r.Found.Count} Fibonacci-Primzahlen bis n = {Fmt.N(limit)}"; VisFib.Refresh(); };
        SaveMath(cfg, new ScoreEntry
        {
            Kind = "fibprime", Device = "cpu", Threads = Environment.ProcessorCount, Score = Math.Round(r.Seconds, 2), Unit = "s",
            DurationS = Math.Round(r.Seconds, 2), Numbers = limit, Detail = $"bis n = {Fmt.N(limit)}, {r.Found.Count} gefunden", Valid = r.Verified && !ct.IsCancellationRequested,
        });
    }
    volatile int[] _fibFound;

    // ------------------------------------------------------------------ N-Körper
    Task RunNBodyAsync(bool gpu, int n, int seconds, AppConfig cfg, CancellationToken ct, int scene) => Task.Run(() =>
    {
        _mathPhase = "Aufbau";
        MLog($"N-Körper „{NBody.Scenarios[scene]}“: {Fmt.N(n)} Körper auf {(gpu ? "GPU (OpenCL)" : "CPU (AVX, alle Kerne)")} …");
        using var sim = new NBody(n, gpu, gpu ? ClDevice.Find(cfg.ClDeviceKey) : null, scene);
        lock (_nbLock) { _nbN = n; _nbPos = (float[])sim.Pos.Clone(); _nbVel = (float[])sim.Vel.Clone(); _nbFrame = true; }
        var (accOk, accErr) = sim.VerifyAccel();
        MLog($"Kraft-Kontrolle (256 Körper gegen double): max. Fehler {accErr:E1} {(accOk ? "✓" : "✗")}");
        bool energy = n <= 32_768;
        double e0 = energy ? sim.Energy() : 0;
        long steps = 0;
        int k = 1;
        var sw = Stopwatch.StartNew();
        double lastFrame = 0;
        bool endless = seconds == 0;
        while ((endless || sw.Elapsed.TotalSeconds < seconds) && !ct.IsCancellationRequested)
        {
            double t0 = sw.Elapsed.TotalSeconds;
            sim.Steps(k);
            steps += k;
            double dt = sw.Elapsed.TotalSeconds - t0;
            if (dt < 0.02) k = Math.Min(k * 2, 1000); else if (dt > 0.06 && k > 1) k /= 2;
            double el = sw.Elapsed.TotalSeconds;
            double ips = (double)n * n * steps / el;
            _mathFrac = endless ? el % 60 / 60 : Math.Min(1, el / seconds);
            _mathPhase = endless ? $"Endlos · {Fmt.Time(el)}" : $"Simulation · {el:0} / {seconds} s";
            Tile("GFLOPS", Fmt.N((long)(ips * NBody.FlopsPerInteraction / 1e9)));
            Tile("Kräfte pro Sekunde", Fmt.Rate(ips / 1e6));
            Tile("Zeitschritte", Fmt.N(steps));
            if (el - lastFrame > 1.0 / 50)
            {
                lastFrame = el;
                sim.Fetch();
                lock (_nbLock) { Array.Copy(sim.Pos, _nbPos, _nbPos.Length); Array.Copy(sim.Vel, _nbVel, _nbVel.Length); _nbFrame = true; }
            }
        }
        double total = sw.Elapsed.TotalSeconds;
        double gflops = (double)n * n * steps / total * NBody.FlopsPerInteraction / 1e9;
        double drift = 0;
        if (energy)
        {
            _mathPhase = "Energie-Kontrolle";
            double e1 = sim.Energy();
            drift = Math.Abs((e1 - e0) / e0) * 100;
            Tile("Energie-Abweichung", $"{drift:0.000} %");
            MLog($"Energie vorher {e0:0.000000}, nachher {e1:0.000000} → Abweichung {drift:0.0000} %");
        }
        else Tile("Energie-Abweichung", "n. geprüft");
        bool ok = accOk && drift < 1.0;
        bool full = !ct.IsCancellationRequested && !endless;
        _mathCheck = $"Kräfte ✓ (Fehler {accErr:E1})" + (energy ? $", Energieerhaltung {(drift < 1 ? "✓" : "✗")} ({drift:0.000} %)" : ", Energie bei > 32.768 Körpern nicht geprüft");
        _mathCheckOk = ok;
        MLog($"Ergebnis: {Fmt.N((long)gflops)} GFLOPS, {Fmt.N(steps)} Schritte in {total:0.0} s");
        SaveMath(cfg, new ScoreEntry
        {
            Kind = "nbody", Device = gpu ? "gpu" : "cpu", Threads = gpu ? 0 : Environment.ProcessorCount, Score = Math.Round(gflops, 1),
            Unit = "GFLOPS", DurationS = Math.Round(total, 1), Numbers = n, Detail = $"{Fmt.N(n)} Körper, {NBody.Scenarios[scene]}, {Fmt.N(steps)} Schritte",
            Gpu = gpu ? ClDevice.Find(cfg.ClDeviceKey)?.Name ?? "" : "", Valid = ok && full,
        });
    });

    // ------------------------------------------------------------------ Collatz
    void RunCollatz(bool gpu, int seconds, AppConfig cfg, CancellationToken ct)
    {
        MLog($"Collatz auf {(gpu ? "GPU (OpenCL)" : "CPU")}: alle Startwerte ab 1, {seconds} s …");
        using var c = new Collatz(gpu, gpu ? ClDevice.Find(cfg.ClDeviceKey) : null);
        var sw = Stopwatch.StartNew();
        int shownRecords = 1, shownChecks = 0;
        long batch = gpu ? 1L << 24 : 1L << 21;
        bool endless = seconds == 0;
        while ((endless || sw.Elapsed.TotalSeconds < seconds) && !ct.IsCancellationRequested)
        {
            double t0 = sw.Elapsed.TotalSeconds;
            long from = c.Next;
            c.Batch(batch);
            _colRange = (from, c.Next);
            double dt = sw.Elapsed.TotalSeconds - t0;
            if (dt < 0.1 && batch < (1L << 31)) batch *= 2; else if (dt > 0.4 && batch > 1 << 16) batch /= 2;
            double el = sw.Elapsed.TotalSeconds;
            _mathFrac = endless ? el % 60 / 60 : Math.Min(1, el / seconds);
            _mathPhase = endless ? $"Endlos · {Fmt.Time(el)}" : $"{el:0} / {seconds} s";
            Tile("Geprüft bis", Fmt.N(c.Next - 1));
            Tile("Startwerte pro Sekunde", Fmt.Rate((c.Next - 2) / el / 1e6));
            Tile("Längste Folge", $"{c.BestSteps} Schritte");
            lock (c.RecordLog)
                for (; shownRecords < c.RecordLog.Count; shownRecords++)
                    if (c.RecordLog[shownRecords].n > 1000) MLog($"Neuer Rekord: {Fmt.N(c.RecordLog[shownRecords].n)} braucht {c.RecordLog[shownRecords].steps} Schritte");
            var checks = c.Checks();
            for (; shownChecks < checks.Count; shownChecks++)
            {
                var ch = checks[shownChecks];
                MLog($"Kontrolle < {Fmt.N(ch.limit)}: {Fmt.N(ch.gotN)} mit {ch.gotSteps} Schritten {(ch.ok ? "✓" : $"✗ erwartet {Fmt.N(ch.n)}/{ch.steps}")}");
            }
            Tile("Kontrollen", checks.Count == 0 ? "–" : $"{checks.Count(x => x.ok)} / {checks.Count} {(checks.All(x => x.ok) ? "✓" : "✗")}");
            _colHist = (long[])c.Histogram.Clone();
            lock (c.RecordLog) _colRecord = c.RecordLog.Count > 0 ? c.RecordLog[^1].n : 27;
        }
        double total = sw.Elapsed.TotalSeconds;
        var fin = c.Checks();
        bool ok = fin.Count >= 3 && fin.All(x => x.ok);
        double rate = (c.Next - 2) / total / 1e6;
        _mathCheck = $"{fin.Count(x => x.ok)} von {fin.Count} Rekord-Kontrollen ✓" + (c.Overflows > 0 ? $", {Fmt.N(c.Overflows)} Überläufe exakt nachgerechnet" : "");
        _mathCheckOk = ok;
        MLog($"Ergebnis: bis {Fmt.N(c.Next - 1)} geprüft, {Fmt.Rate(rate)} Startwerte/s, alle Folgen endeten bei 1.");
        SaveMath(cfg, new ScoreEntry
        {
            Kind = "collatz", Device = gpu ? "gpu" : "cpu", Threads = gpu ? 0 : Environment.ProcessorCount, Score = Math.Round(rate, 1),
            Unit = "Mio Startwerte/s", DurationS = Math.Round(total, 1), Numbers = c.Next - 1,
            Detail = $"bis {Fmt.N(c.Next - 1)}, Rekord {Fmt.N(c.BestN)} ({c.BestSteps} Schritte)",
            Gpu = gpu ? ClDevice.Find(cfg.ClDeviceKey)?.Name ?? "" : "", Valid = ok && !ct.IsCancellationRequested && !endless,
        });
    }
    volatile object _colRangeBox;
    (long from, long to) _colRange { get => _colRangeBox is ValueTuple<long, long> v ? v : (1, 1); set => _colRangeBox = value; }
    long _colRecord = 27;

    // ------------------------------------------------------------------ Anzeige
    void MathTick()
    {
        while (_mathLog.TryDequeue(out var l)) { MathLog.AppendText($"{DateTime.Now:HH:mm:ss}  {Loc.T(l)}\n"); MathLog.ScrollToEnd(); }
        foreach (var kv in _mathTileNew.ToArray())
            if (_mathTileVals.TryGetValue(kv.Key, out var tb)) tb.Text = kv.Value;
        _mathTileNew.Clear();
        while (_mathUi.TryDequeue(out var act)) act();
        bool running = _mathTask != null;
        // Fibonacci-Animation folgt der echten Rechnung (gestoppt: Stillstand)
        bool fibRun = running && MathKind == "fib";
        VisFib.Running = fibRun;
        if (fibRun)
        {
            VisFib.Progress = _mathFrac;
            if (!FibPrimeTask && FibCalc.LiveBox is { } lb) VisFib.SetLive(lb.Item1, lb.Item2, lb.Item3);
            else if (FibPrimeTask && FibPrimes.LiveTested > 0) VisFib.SetLive(FibPrimes.LiveTested, null, 0);
            if (FibPrimeTask && _fibFound != null && VisFib.Primes != _fibFound) VisFib.Primes = _fibFound;
        }
        VisCollatzLive.Running = running && MathKind == "collatz";
        if (VisCollatzLive.Running) { var (a0, b0) = _colRange; VisCollatzLive.From = a0; VisCollatzLive.To = b0; VisCollatzLive.Record = _colRecord; }
        if (_colHist is long[] h)
        {
            _colHist = null;
            int max = Array.FindLastIndex(h, x => x > 0) + 1;
            int bins = Math.Min(120, Math.Max(1, max));
            int per = Math.Max(1, (max + bins - 1) / bins);
            var v = new double[(max + per - 1) / per];
            for (int i = 0; i < max; i++) v[i / per] += h[i];
            VisCollatzHist.Set(v, Enumerable.Range(0, v.Length).Select(i => (i * per).ToString()).ToArray());
        }
        if (_mathTask == null) return;
        MathProg.Value = _mathFrac;
        MathProgText.Text = _mathPhase;
        if (_mathTask.IsCompleted)
        {
            var t = _mathTask;
            _mathTask = null;
            while (_mathLog.TryDequeue(out var l)) { MathLog.AppendText($"{DateTime.Now:HH:mm:ss}  {Loc.T(l)}\n"); MathLog.ScrollToEnd(); }
            foreach (var kv in _mathTileNew.ToArray())
                if (_mathTileVals.TryGetValue(kv.Key, out var tb)) tb.Text = kv.Value;
            BtnMathStop.IsEnabled = false;
            MathSettings.IsEnabled = true;
            if (t.IsFaulted)
            {
                var ex = t.Exception?.InnerException;
                SensorHub.Instance.EndRecording();
                if (ex is OperationCanceledException || _mathCts?.IsCancellationRequested == true) MathStatus.Text = "Abgebrochen.";
                else { MathStatus.Text = "Fehler: " + ex?.Message; MathLog.AppendText("FEHLER: " + ex + "\n"); }
                return;
            }
            if (t.IsCanceled) { MathStatus.Text = "Abgebrochen."; SensorHub.Instance.EndRecording(); return; }
            _mathOnDone?.Invoke();
            MathProg.Value = 1;
            MathProgText.Text = "";
            MathCheck.Text = _mathCheck;
            MathCheck.Foreground = _mathCheckOk ? B("Good") : B("Bad");
            MathStatus.Text = _mathEndless ? "Endlos-Lauf beendet – ohne Wertung (nicht in der Bestenliste)."
                            : _mathCheckOk ? "Fertig – Ergebnis geprüft und gespeichert." : "Fertig – Kontrolle fehlgeschlagen oder abgebrochen, nicht gespeichert.";
            RefreshBoard();
        }
    }
}
