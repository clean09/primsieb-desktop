using System.Windows;
using PrimSieb.Core;

namespace PrimSieb;

/// <summary>Seite „Arbeitsspeicher“: Bandbreite, Latenz und Stabilität, dargestellt als Datenbus zwischen Prozessor und Speicher.</summary>
public partial class MainWindow
{
    static readonly (string name, double seconds)[] RamDensityModes =
        { ("aus – nur messen (~20 s)", 0), ("1 Minute", 60), ("5 Minuten", 300), ("15 Minuten", 900), ("endlos (bis Stopp)", -1) };
    static readonly double[] RamFractions = { 0.25, 0.5, 0.75 };
    Thread _ramThread;
    RamBench _ram;
    CancellationTokenSource _ramCts;
    volatile bool _ramDone;
    string _ramError;
    bool RamRunning => _ramThread != null;

    void InitRam()
    {
        foreach (var m in RamDensityModes) CbRamDensity.Items.Add(m.name);
        CbRamDensity.SelectedIndex = 1;
        foreach (var f in RamFractions) CbRamFraction.Items.Add($"{f * 100:0} % des freien Speichers");
        CbRamFraction.SelectedIndex = 1;
        var hook = new Ui.FrameHook(() => VisMem.Tick());
        VisMem.IsVisibleChanged += (_, _) => hook.On = VisMem.IsVisible;     // nur animieren, solange die Seite zu sehen ist
        RamInfo();
    }

    void RamInfo()
    {
        var (total, avail) = RamBench.Memory();
        RamMemInfo.Text = $"{total / 1e9:0.0} GB eingebaut, {avail / 1e9:0.0} GB frei · {HardwareInfo.Threads} Threads · {(RamBench.HasAvx2 ? "AVX2" : "ohne AVX2")}";
    }

    void RamStart_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (!CollectConfig()) return;
        var cfg = _cfg.Clone();
        var mode = RamDensityModes[Math.Max(0, CbRamDensity.SelectedIndex)];
        double frac = RamFractions[Math.Max(0, CbRamFraction.SelectedIndex)];
        var bench = new RamBench();
        _ram = bench;
        _ramCts = new CancellationTokenSource();
        _ramDone = false; _ramError = null;
        foreach (var t in new[] { RmRead, RmWrite, RmCopy, RmLat, RmDensity }) t.Text = "–";
        RmCheck.Text = ""; RmCheck.Foreground = B("Sub");
        VisMem.Summary = "";
        BtnRamStop.IsEnabled = true; RamSettings.IsEnabled = false;
        RamStatus.Text = "Läuft – Bandbreite und Latenz werden gemessen, danach folgt der Dichte-Test.";
        SensorHub.Instance.BeginRecording();
        var ct = _ramCts.Token;
        _ramThread = new Thread(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                bench.RunBandwidth(4, ct);
                bench.RunLatency(4, ct);
                if (mode.seconds != 0) bench.RunDensity(frac, mode.seconds, ct);
                var sens = SensorHub.Instance.EndRecording();
                new ScoreEntry
                {
                    Kind = "ram", Device = "cpu", Score = Math.Round(bench.ReadGBps, 1), Unit = "GB/s",
                    Detail = $"Lesen {bench.ReadGBps:0.0} · Schreiben {bench.WriteGBps:0.0} · Kopieren {bench.CopyGBps:0.0} GB/s · Latenz {bench.LatencyNs:0.0} ns"
                             + (bench.Passes > 0 ? $" · Dichte {bench.DensityBytes / 1e9:0.0} GB × {bench.Passes}" : ""),
                    Numbers = bench.BytesVerified, DurationS = Math.Round(sw.Elapsed.TotalSeconds, 1),
                    AvgCpuW = sens.cpuW, MaxCpuTemp = sens.cpuTmax,
                    Time = DateTime.Now.ToString("s"), Cpu = HardwareInfo.CpuName, Version = Jobs.Version, Valid = bench.Errors == 0,
                }.Append(cfg.ScoresPath);
            }
            catch (OperationCanceledException) { SensorHub.Instance.EndRecording(); }
            catch (Exception ex) { _ramError = ex.Message; SensorHub.Instance.EndRecording(); }
            finally { bench.Current = RamBench.Stage.Idle; _ramDone = true; }
        }) { IsBackground = true, Name = "Arbeitsspeicher" };
        _ramThread.Start();
    }

    void RamStop_Click(object sender, RoutedEventArgs e) { _ramCts?.Cancel(); BtnRamStop.IsEnabled = false; }

    void RamTick()
    {
        var r = _ram;
        VisMem.Running = RamRunning && r != null && r.Current != RamBench.Stage.Idle;
        if (r == null) return;
        VisMem.Stage = r.Current;
        VisMem.GBps = r.CurGBps;
        VisMem.LatencyNs = r.Current == RamBench.Stage.Latency ? r.CurLatencyNs : r.LatencyNs;
        VisMem.Blocks = r.BlockState;
        VisMem.ThreadBytes = r.ThreadBytes;
        VisMem.Errors = Interlocked.Read(ref r.Errors);
        VisMem.Passes = r.Passes; VisMem.DensityBytes = r.DensityBytes;
        VisMem.Phase = RamRunning ? r.Phase : VisMem.Phase;
        if (r.ReadGBps > 0) RmRead.Text = $"{Fmt.F(r.ReadGBps, 1)} GB/s";
        if (r.WriteGBps > 0) RmWrite.Text = $"{Fmt.F(r.WriteGBps, 1)} GB/s";
        if (r.CopyGBps > 0) RmCopy.Text = $"{Fmt.F(r.CopyGBps, 1)} GB/s";
        if (r.LatencyNs > 0) RmLat.Text = $"{Fmt.F(r.LatencyNs, 1)} ns";
        if (r.Passes > 0 || r.DensityBytes > 0) RmDensity.Text = $"{Fmt.F(r.BytesVerified / 1e9, 0)} GB";
        if (r.DensityBytes > 0)
        {
            long err = Interlocked.Read(ref r.Errors);
            RmCheck.Text = $"Dichte-Test: {Fmt.F(r.DensityBytes / 1e9, 1)} GB belegt · {r.Passes} Durchgänge · {Fmt.F(r.BytesVerified / 1e9, 0)} GB geprüft · {Fmt.N(err)} Fehler"
                         + (r.FirstError != null ? $"\nErster Fehler: {r.FirstError}" : "");
            RmCheck.Foreground = err > 0 ? B("Bad") : B("Sub");
        }
        if (_ramDone && _ramThread != null)
        {
            _ramThread = null;
            BtnRamStop.IsEnabled = false; RamSettings.IsEnabled = true;
            long err = Interlocked.Read(ref r.Errors);
            bool cancelled = _ramCts.IsCancellationRequested;
            if (r.Passes > 0) RmCheck.Foreground = err == 0 ? B("Good") : B("Bad");
            RamStatus.Text = _ramError != null ? "Fehler: " + _ramError
                           : err > 0 ? $"Speicherfehler gefunden! {Fmt.N(err)} gekippte Wörter – Arbeitsspeicher ist instabil (XMP/EXPO-Profil, Takt oder Spannung prüfen)."
                           : cancelled && r.ReadGBps == 0 ? "Abgebrochen."
                           : r.Passes > 0 ? $"Fertig – {r.Passes} Durchgänge ohne einen einzigen Fehler ✓" + (cancelled ? " (vorzeitig beendet)" : "")
                           : "Fertig – Ergebnis gespeichert.";
            VisMem.Phase = err > 0 ? "Speicherfehler!" : r.Passes > 0 ? $"{r.Passes} Durchgänge · stabil ✓" : "";
            VisMem.Summary = r.ReadGBps > 0 ? $"{Fmt.F(r.ReadGBps, 1)} GB/s · {Fmt.F(r.LatencyNs, 1)} ns" : "";
            VisMem.Running = false;
            RamInfo();
            RefreshBoard();
        }
    }
}
