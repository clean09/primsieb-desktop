using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PrimSieb.Core;

namespace PrimSieb;

/// <summary>Seite „Datenträger“: Lese-/Schreibtest, dargestellt mit dem echten Aufbau des Laufwerks (Anbindung, Controller, Speicher).</summary>
public partial class MainWindow
{
    static readonly long[] DiskSizes = { 256L << 20, 1L << 30, 4L << 30 };
    static readonly int[] DiskSecs = { 3, 5, 10 };
    List<(string root, string label, long free)> _drives = new();
    Thread _diskThread;
    DiskBench _disk;
    CancellationTokenSource _diskCts;
    volatile bool _diskDone;
    readonly System.Collections.Concurrent.ConcurrentQueue<DiskBench.Result> _diskResults = new();
    string _diskError;
    bool DiskRunning => _diskThread != null;

    void InitDisk()
    {
        _drives = DiskBench.Drives();
        foreach (var d in _drives) CbDiskDrive.Items.Add(d.label);
        if (_drives.Count == 0) CbDiskDrive.Items.Add("Keine Laufwerke gefunden");
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
        CbDiskDrive.SelectedIndex = Math.Max(0, _drives.FindIndex(d => string.Equals(d.root, sysRoot, StringComparison.OrdinalIgnoreCase)));
        foreach (var s in DiskSizes) CbDiskSize.Items.Add(s >= 1L << 30 ? $"{s >> 30} GB" : $"{s >> 20} MB");
        CbDiskSize.SelectedIndex = 1;
        foreach (var s in DiskSecs) CbDiskSec.Items.Add($"{s} s");
        CbDiskSec.SelectedIndex = 1;
        CbDiskDrive.SelectionChanged += (_, _) => DiskTopo();
        DiskTopo();
        var hook = new Ui.FrameHook(() => VisDisk.Tick());
        VisDisk.IsVisibleChanged += (_, _) => hook.On = VisDisk.IsVisible;      // nur animieren, solange die Seite zu sehen ist
    }

    /// <summary>Aufbau des gewählten Laufwerks im Hintergrund ermitteln (WMI kann eine Weile dauern).</summary>
    void DiskTopo()
    {
        if (_drives.Count == 0) return;
        string root = _drives[Math.Max(0, CbDiskDrive.SelectedIndex)].root;
        if (!DiskRunning) VisDisk.Summary = "";
        Task.Run(() => DiskTopology.For(root)).ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) VisDisk.Topo = t.Result; }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void DiskStart_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || _drives.Count == 0) return;
        if (!CollectConfig()) return;
        var drive = _drives[Math.Max(0, CbDiskDrive.SelectedIndex)];
        long size = DiskSizes[Math.Max(0, CbDiskSize.SelectedIndex)];
        int secs = DiskSecs[Math.Max(0, CbDiskSec.SelectedIndex)];
        if (drive.free < size + (512L << 20))
        {
            Msg("Auf diesem Laufwerk ist nicht genug Platz für die Testdatei.", "PrimSieb");
            return;
        }
        var bench = new DiskBench(drive.root, size);
        if (sender != null && Msg($"Es wird eine Testdatei mit {(size >= 1L << 30 ? $"{size >> 30} GB" : $"{size >> 20} MB")} geschrieben:\n{bench.FilePath}\n\nSie wird geprüft und danach wieder gelöscht. Starten?",
                "Datenträger-Test", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var cfg = _cfg.Clone();
        _disk = bench;
        _diskCts = new CancellationTokenSource();
        _diskDone = false; _diskError = null;
        while (_diskResults.TryDequeue(out _)) { }
        foreach (var t in new[] { DkSeqR, DkSeqW, DkR32R, DkR32W, DkR1R, DkR1W }) t.Text = "–";
        DkCheck.Text = "";
        BtnDiskStop.IsEnabled = true; DiskSettings.IsEnabled = false;
        DiskStatus.Text = $"Läuft auf {drive.label} …";
        SensorHub.Instance.BeginRecording();
        var ct = _diskCts.Token;
        _diskThread = new Thread(() =>
        {
            try
            {
                var res = bench.Run(secs, ct, r => _diskResults.Enqueue(r));
                SensorHub.Instance.EndRecording();
                if (!ct.IsCancellationRequested && res.Count == 6)
                {
                    double F(string n, bool w) => res.First(r => r.Name == n && r.Write == w).MBps;
                    string model = DiskBench.Model(drive.root.Substring(0, 2));
                    new ScoreEntry
                    {
                        Kind = "disk", Device = "disk", Score = Math.Round(F("SEQ 1M Q8", false), 1), Unit = "MB/s",
                        Gpu = string.IsNullOrEmpty(model) ? drive.root : model, Numbers = size,
                        Detail = $"SEQ {F("SEQ 1M Q8", false):0}/{F("SEQ 1M Q8", true):0} · RND4K Q32 {F("RND 4K Q32", false):0}/{F("RND 4K Q32", true):0} · Q1 {F("RND 4K Q1", false):0}/{F("RND 4K Q1", true):0} MB/s (lesen/schreiben)",
                        DurationS = secs * 6, Time = DateTime.Now.ToString("s"), Cpu = HardwareInfo.CpuName, Version = Jobs.Version,
                        Valid = bench.IntegrityErrors == 0,
                    }.Append(cfg.ScoresPath);
                }
            }
            catch (OperationCanceledException) { SensorHub.Instance.EndRecording(); }
            catch (Exception ex) { _diskError = ex.Message; SensorHub.Instance.EndRecording(); }
            finally { _diskDone = true; }
        }) { IsBackground = true, Name = "Datenträger" };
        _diskThread.Start();
    }

    void DiskStop_Click(object sender, RoutedEventArgs e) { _diskCts?.Cancel(); BtnDiskStop.IsEnabled = false; }

    static string DiskText(DiskBench.Result r) => r.BlockKiB >= 1024 ? $"{Fmt.F(r.MBps, 0)} MB/s" : $"{Fmt.F(r.MBps, 1)} MB/s · {Fmt.N((long)r.Iops)} IOPS";

    void DiskTick()
    {
        var d = _disk;
        VisDisk.Running = DiskRunning && d != null;
        if (d != null && DiskRunning)
        {
            VisDisk.MBps = d.CurMBps; VisDisk.Iops = d.CurIops; VisDisk.Queue = d.Queue;
            VisDisk.Writing = d.Writing; VisDisk.RandomIo = d.RandomIo; VisDisk.Phase = d.Phase; VisDisk.BlockKiB = d.RandomIo ? 4 : 1024;
            VisDisk.SlotOps = d.SlotOps;
        }
        while (_diskResults.TryDequeue(out var r))
        {
            TextBlock t = (r.Name, r.Write) switch
            {
                ("SEQ 1M Q8", false) => DkSeqR, ("SEQ 1M Q8", true) => DkSeqW,
                ("RND 4K Q32", false) => DkR32R, ("RND 4K Q32", true) => DkR32W,
                ("RND 4K Q1", false) => DkR1R, _ => DkR1W,
            };
            t.Text = DiskText(r);
        }
        if (d != null && DiskRunning)
            DkCheck.Text = $"Integrität: {Fmt.N(d.BlocksVerified)} Blöcke geprüft, {Fmt.N(d.IntegrityErrors)} Fehler";
        if (_diskDone && _diskThread != null)
        {
            _diskThread = null;
            BtnDiskStop.IsEnabled = false; DiskSettings.IsEnabled = true;
            bool ok = d != null && d.IntegrityErrors == 0;
            DkCheck.Text = d == null ? "" : $"Integrität: {Fmt.N(d.BlocksVerified)} Blöcke geprüft, {Fmt.N(d.IntegrityErrors)} Fehler {(ok ? "✓" : "✗")} · Testdatei gelöscht";
            DkCheck.Foreground = ok ? B("Good") : B("Bad");
            DiskStatus.Text = _diskError != null ? "Fehler: " + _diskError : _diskCts.IsCancellationRequested ? "Abgebrochen – Testdatei gelöscht." : "Fertig – Ergebnis gespeichert.";
            VisDisk.Running = false;
            VisDisk.Summary = DkSeqR.Text != "–" ? $"{DkSeqR.Text.Split('·')[0].Trim()} lesen" : "";
            RefreshBoard();
        }
    }
}
