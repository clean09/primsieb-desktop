using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrimSieb.Ai;
using PrimSieb.Core;

namespace PrimSieb;

/// <summary>KI-Seite, Bereich „Bildgenerierung“: CPPN-Netz auf GPU (DirectML) oder CPU.</summary>
public partial class MainWindow
{
    static readonly int[] ArtRes = { 512, 1024, 2048 };
    static readonly (string name, int depth, int hidden)[] ArtNets =
        { ("klein · 6 × 128", 6, 128), ("mittel · 8 × 256", 8, 256), ("groß · 8 × 512", 8, 512), ("riesig · 10 × 1024", 10, 1024) };
    static readonly int[] ArtSecs = { 15, 30, 60 };

    Thread _artThread;
    volatile bool _artStop, _artDone, _artFrame;
    readonly object _artLock = new();
    byte[] _artPixels;
    int _artW;
    WriteableBitmap _artBmp;
    int _artSeed = 42;
    double _artFps, _artTflops;
    string _artResult, _artCheck;
    bool _artCheckOk;
    bool ArtRunning => _artThread != null;

    void InitArt()
    {
        foreach (var r in ArtRes) CbArtRes.Items.Add($"{r} × {r}");
        CbArtRes.SelectedIndex = 1;
        foreach (var n in ArtNets) CbArtNet.Items.Add(n.name);
        CbArtNet.SelectedIndex = 1;
        foreach (var s in ArtSecs) CbArtSec.Items.Add($"{s} s");
        CbArtSec.SelectedIndex = 1;
    }

    void AiMode_Changed(object sender, RoutedEventArgs e)
    {
        if (AiMatrixPanel == null || ArtView == null) return;
        bool art = AiModeArt.IsChecked == true;
        AiMatrixPanel.Visibility = art ? Visibility.Collapsed : Visibility.Visible;
        AiArtPanel.Visibility = art ? Visibility.Visible : Visibility.Collapsed;
        ArtView.Visibility = art ? Visibility.Visible : Visibility.Collapsed;
        AiChartBox.Visibility = art ? Visibility.Collapsed : Visibility.Visible;
        AiResultsBox.Visibility = art ? Visibility.Collapsed : Visibility.Visible;
        AiHeroTitle.Text = art ? "BILDGENERIERUNG · NEURONALES NETZ" : "KI-SCORE · FP16 MIT KI-KERNEN";
        AiHero.Text = "–";
        AiHeroSub.Text = art ? "Bilder pro Sekunde (Ø über die Testdauer)" : "Billionen Rechenoperationen pro Sekunde (Ø über die Testdauer)";
    }

    void ArtNewSeed_Click(object sender, RoutedEventArgs e) => _artSeed = Random.Shared.Next(1, 1_000_000);

    void ArtStart()
    {
        if (Busy) return;
        if (!CollectConfig()) return;
        var cfg = _cfg.Clone();
        bool cpu = cfg.AiAdapter >= _aiAdapters.Count;
        int res = ArtRes[Math.Max(0, CbArtRes.SelectedIndex)];
        if (cpu) res = Math.Min(res, 512);                 // CPU: 512² genügt, sonst < 1 Bild/s
        var net = ArtNets[Math.Max(0, CbArtNet.SelectedIndex)];
        int secs = ArtSecs[Math.Max(0, CbArtSec.SelectedIndex)];
        int seed = _artSeed;
        // Speicherbedarf: GPU 3 Zwischenpuffer (FP16), CPU 2 Puffer (FP32)
        double gb = cpu ? (double)res * res * net.hidden * 4 * 2 / 1e9 : (double)res * res * net.hidden * 2 * 3 / 1e9;
        double limit = cpu ? 4 : 0.6 * (_clDevs.FirstOrDefault(d => d.IsGpu)?.GlobalMem ?? 8_000_000_000) / 1e9;
        if (gb > limit)
        {
            Msg($"Diese Kombination bräuchte etwa {gb:0.0} GB {(cpu ? "Arbeitsspeicher" : "Grafikspeicher")}. Bitte eine kleinere Bildgröße oder ein kleineres Netz wählen.", "PrimSieb");
            return;
        }
        int adapter = cpu ? -1 : _aiAdapters[cfg.AiAdapter].Index;
        string devName = cpu ? HardwareInfo.CpuName : _aiAdapters[cfg.AiAdapter].Name;
        _artStop = false; _artDone = false;
        _artResult = null; _artCheck = null;
        BtnAiStop.IsEnabled = true; AiSettings.IsEnabled = false;
        AiStatus.Text = $"Bildgenerierung auf {devName} · {res} × {res} · Netz {net.name}" + (cpu ? " (CPU: 512 × 512)" : "") + " …";
        AiHero.Text = "–";
        SensorHub.Instance.BeginRecording();
        _artThread = new Thread(() => ArtLoop(cfg, cpu, adapter, devName, res, net.depth, net.hidden, secs, seed)) { IsBackground = true, Name = "KI-Bild" };
        _artThread.Start();
    }

    void ArtLoop(AppConfig cfg, bool cpu, int adapter, string devName, int res, int depth, int hidden, int secs, int seed)
    {
        NeuralArtGpu g = null;
        try
        {
            var net = new NeuralArt(res, res, depth, hidden, seed);
            var outp = new float[net.Pixels * 4];
            var bgra = new byte[net.Pixels * 4];
            NeuralArtCpu c = null;
            if (cpu) c = new NeuralArtCpu(net); else g = new NeuralArtGpu(net, adapter);

            // Kontrolle vorab
            net.SetTime(0.7);
            if (cpu) { c.Run(); Array.Copy(c.Output, outp, outp.Length); } else g.Run(outp);
            var rnd = new Random(3); double maxErr = 0;
            for (int k = 0; k < 64; k++)
            {
                int px = rnd.Next(net.Pixels);
                var r = net.Reference(px, !cpu);
                for (int ch = 0; ch < 3; ch++) maxErr = Math.Max(maxErr, Math.Abs(r[ch] - outp[px * 4 + ch]));
            }
            bool ok = maxErr < 0.02;
            _artCheck = $"64 Pixel gegen doppelt genaue CPU-Rechnung: max. Abweichung {maxErr:0.0000} {(ok ? "✓" : "✗")}";
            _artCheckOk = ok;

            var sw = Stopwatch.StartNew();
            long frames = 0;
            double lastShow = -1, lastStat = 0; long statFrames = 0;
            while (sw.Elapsed.TotalSeconds < secs && !_artStop)
            {
                double t = sw.Elapsed.TotalSeconds;
                net.SetTime(t * 0.8);
                bool show = t - lastShow >= 0.1;        // Anzeige ~10 Bilder/s, gerechnet wird jedes Bild
                if (cpu) { c.Run(); if (show) Array.Copy(c.Output, outp, outp.Length); }
                else g.Run(show ? outp : null);
                frames++; statFrames++;
                if (show)
                {
                    lastShow = t;
                    NeuralArt.ToBgra(outp, bgra, net.Pixels);
                    lock (_artLock) { _artPixels = (byte[])bgra.Clone(); _artW = res; _artFrame = true; }
                }
                double now = sw.Elapsed.TotalSeconds;
                if (now - lastStat > 0.5)
                {
                    _artFps = statFrames / (now - lastStat);
                    _artTflops = _artFps * net.FlopsPerImage / 1e12;
                    lastStat = now; statFrames = 0;
                }
            }
            double total = sw.Elapsed.TotalSeconds;
            double fps = frames / total, tflops = fps * net.FlopsPerImage / 1e12;
            var sens = SensorHub.Instance.EndRecording();
            bool full = !_artStop;
            _artResult = $"{fps:0.0} Bilder/s · {Fmt.F(tflops, 2)} TFLOPS · {Fmt.F(fps * net.Pixels / 1e6, 1)} Mio Pixel/s ({res}², Netz {depth} × {hidden})"
                       + (full ? "" : " – abgebrochen");
            var e = new ScoreEntry
            {
                Kind = "ai", Precision = "bild", Device = cpu ? "cpu" : "gpu", Score = Math.Round(fps, 2), Unit = "Bilder/s",
                DurationS = Math.Round(total, 1), Matrix = res, Detail = $"{res}², Netz {depth} × {hidden}, {Fmt.F(tflops, 2)} TFLOPS",
                Gpu = cpu ? "" : devName, Cpu = HardwareInfo.CpuName, Version = Jobs.Version, Time = DateTime.Now.ToString("s"),
                AvgCpuW = sens.cpuW, AvgGpuW = cpu ? null : sens.gpuW, MaxCpuTemp = sens.cpuTmax, MaxGpuTemp = sens.gpuTmax,
                Valid = ok && full && secs >= 15,
            };
            if (e.Valid) e.Append(cfg.ScoresPath);
        }
        catch (Exception ex) { _artResult = "Fehler: " + ex.Message; SensorHub.Instance.EndRecording(); }
        finally { g?.Dispose(); _artDone = true; }
    }

    void ArtTick()
    {
        if (_artThread == null) return;
        if (_artFrame)
        {
            lock (_artLock)
            {
                _artFrame = false;
                if (_artBmp == null || _artBmp.PixelWidth != _artW)
                {
                    _artBmp = new WriteableBitmap(_artW, _artW, 96, 96, PixelFormats.Bgra32, null);
                    ArtImage.Source = _artBmp;
                }
                _artBmp.WritePixels(new Int32Rect(0, 0, _artW, _artW), _artPixels, _artW * 4, 0);
            }
        }
        AiHero.Text = $"{_artFps:0.0} Bilder/s";
        AiCurTest.Text = "Bildgenerierung";
        AiCurVal.Text = $"{Fmt.F(_artTflops, 1)} TFLOPS";
        ArtOverlay.Text = $"{_artW} × {_artW}  ·  {_artFps:0.0} Bilder/s  ·  {Fmt.F(_artTflops, 2)} TFLOPS effektiv";
        if (_artDone)
        {
            _artThread = null;
            BtnAiStop.IsEnabled = false; AiSettings.IsEnabled = true;
            AiStatus.Text = (_artResult ?? "Beendet.") + (_artCheck != null ? "  ·  " + _artCheck : "");
            if (_artResult != null && !_artResult.StartsWith("Fehler")) AiHero.Text = _artResult.Split(" · ")[0];
            AiStatus.Foreground = _artCheckOk ? B("Sub") : B("Bad");
            AiCurTest.Text = "–"; AiCurVal.Text = "–";
            RefreshBoard();
        }
    }
}
