using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace PrimSieb.Core;

/// <summary>Live-Stand eines Laufs (von der GUI per Timer gelesen).</summary>
public sealed class LiveState
{
    public string Phase = "";
    public long Numbers, Start, Count, Last, CpuNumbers, GpuNumbers;
    public double Elapsed, TotalTime, Fraction = -1;
    /// <summary>Ø Mio Zahlen/s seit Start dieser Phase.</summary>
    public double AvgRate;
    /// <summary>Mio Zahlen/s der letzten ~2 s.</summary>
    public double CurRate;
    public double PeakRate;
}

public sealed class JobResult
{
    public string Mode = "";
    public bool Valid, Aborted, Complete;
    public List<string> Reasons = new();
    public ScoreEntry Entry;
    public long Numbers, Count, First, Last;
    public double Elapsed, AvgRate;
    public string File, Error;
}

public sealed class JobControl
{
    public volatile bool StopRequested;
    public readonly ConcurrentQueue<string> Log = new();
    volatile LiveState _state = new();

    public void Post(string text) => Log.Enqueue(text);
    /// <summary>Der Rechenthread ersetzt den Stand immer komplett, daher ist Lesen ohne Lock sicher.</summary>
    public LiveState Snapshot() => _state;
    public void Set(LiveState s) => _state = s;
}

/// <summary>Gleitende Rate über ~2 Sekunden.</summary>
sealed class RateMeter
{
    readonly Queue<(double t, long n)> _q = new();
    public double Peak;
    public double Add(double t, long n)
    {
        _q.Enqueue((t, n));
        while (_q.Count > 2 && t - _q.Peek().t > 2.0) _q.Dequeue();
        var (t0, n0) = _q.Peek();
        double r = t - t0 > 0.25 ? (n - n0) / (t - t0) / 1e6 : 0;
        if (t > 3 && r > Peak) Peak = r;
        return r;
    }
}

public static class Jobs
{
    public static readonly Dictionary<long, long> Reference = new()
    {
        [100_000_000] = 5_761_455,
        [1_000_000_000] = 50_847_534,
        [10_000_000_000] = 455_052_511,
        [100_000_000_000] = 4_118_054_813,
        [1_000_000_000_000] = 37_607_912_018,
        [10_000_000_000_000] = 346_065_536_839,
        [100_000_000_000_000] = 3_204_941_750_802,
    };

    /// <summary>Segmentgrößen, die 10^8 teilen (Kontrollwerte fallen genau auf Grenzen).</summary>
    public static readonly long[] SegmentSizes =
        { 1_000_000, 2_000_000, 4_000_000, 5_000_000, 10_000_000, 20_000_000, 25_000_000, 50_000_000, 100_000_000 };

    /// <summary>Standard-Benchmark: fest 3 Minuten; Kurztest 30 s (nicht gewertet).</summary>
    public const int BenchSeconds = 180, ShortSeconds = 30;
    /// <summary>1 Punkt = 10 Mio Zahlen pro Sekunde.</summary>
    public static double Points(double mioPerSecond) => mioPerSecond / 10;   // (alt, nur noch intern)
    /// <summary>Punkte = Summe der Punkte jeder Sekunde = geprüfte Zahlen in Milliarden (fester 3-Minuten-Lauf).</summary>
    public static double TotalPoints(long numbers) => numbers / 1e9;
    public const string Version = "3.4";

    public static JobResult Run(AppConfig cfg, JobControl ctl)
    {
        try
        {
            return cfg.Mode switch
            {
                "benchmark" => RunBenchmark(cfg, ctl),
                "unendlich" => RunInfinite(cfg, ctl),
                _ => RunRange(cfg, ctl),
            };
        }
        catch (Exception ex)
        {
            return new JobResult { Mode = cfg.Mode, Error = ex.InnerException?.Message is string im ? ex.Message + "\n" + im : ex.Message };
        }
    }

    // ------------------------------------------------------------------ GPU
    public static GpuSiever CreateGpu(AppConfig cfg, JobControl ctl)
    {
        if (cfg.Device == "cpu") return null;
        var dev = ClDevice.Find(cfg.ClDeviceKey)
                  ?? throw new InvalidOperationException("Kein OpenCL-Gerät gefunden. Ist ein aktueller Grafiktreiber installiert?");
        string tuneKey = TuneVersion + dev.Key;
        if (!cfg.GpuTuning.TryGetValue(tuneKey, out var tune))
        {
            ctl?.Post($"Auto-Tuning für {dev.Name} (einmalig) …");
            tune = AutoTune(dev, ctl);
            cfg.GpuTuning[tuneKey] = tune;
            var saved = AppConfig.Load();
            saved.GpuTuning.Remove(dev.Key);                 // alter Eintrag (vor dem Bucket-Kernel)
            saved.GpuTuning[tuneKey] = tune;
            saved.Save();
        }
        var parts = tune.Split(',');
        var g = new GpuSiever(dev, int.Parse(parts[0]), int.Parse(parts[1]));
        ctl?.Post($"GPU: {dev.Name} – Local Memory {g.LocalWords * 4 / 1024} KB, Work-Group {g.Wg}");
        return g;
    }

    /// <summary>Tuning-Version: ändert sich, wenn der Kernel sich ändert → wird neu gemessen.</summary>
    const string TuneVersion = "v3|";

    /// <summary>Probiert Local-Memory- und Work-Group-Größen durch und nimmt die schnellste (gemessen dort, wo der Benchmark die meiste Zeit verbringt).</summary>
    public static string AutoTune(ClDevice dev, JobControl ctl)
    {
        var cands = new List<(int lb, int wg)>();
        foreach (int lb in new[] { 16384, 32768, 65536 })
            foreach (int wg in new[] { 128, 256, 512, 1024 })
                if ((ulong)lb + 1024 <= dev.LocalMem && wg <= dev.MaxWorkGroup) cands.Add((lb, wg));
        if (cands.Count == 0) cands.Add((16384, 128));
        var bp = new BasePrimes();
        var primes = bp.Ensure(20_000_000_000_000);
        string best = $"{cands[0].lb},{cands[0].wg}";
        double bestRate = 0;
        foreach (var (lb, wg) in cands)
        {
            try
            {
                using var g = new GpuSiever(dev, lb, wg);
                if (g.Wg != wg) continue;          // Gerät erlaubt diese Größe nicht
                g.SetPrimes(primes);
                double rate = 0;
                foreach (long start in new[] { 100_000_000_000L, 1_000_000_000_000L, 10_000_000_000_000L })
                {
                    var segs = Enumerable.Range(0, 200).Select(i => (start + i * 10_000_000L, start + (i + 1) * 10_000_000L)).ToArray();
                    g.Collect(g.Enqueue(0, segs, false));               // Warm-up
                    var sw = Stopwatch.StartNew();
                    g.Collect(g.Enqueue(0, segs, false));
                    rate += 2e9 / sw.Elapsed.TotalSeconds / 1e9;
                }
                ctl?.Post($"   {lb / 1024,3} KB / WG {wg,4}: Ø {rate / 3:F1} Mrd/s");
                if (rate > bestRate) { bestRate = rate; best = $"{lb},{wg}"; }
            }
            catch (Exception ex) { ctl?.Post($"   {lb / 1024} KB / WG {wg}: nicht möglich ({ex.Message.Split('\n')[0]})"); }
        }
        return best;
    }

    // ------------------------------------------------------------ Benchmark
    sealed class RunStats
    {
        public long Numbers, Count, Last, Cpu, Gpu;
        public double Elapsed, Peak;
        public bool Aborted;
        public Dictionary<string, CheckResult> Checks = new();
    }

    static RunStats OneRun(AppConfig cfg, JobControl ctl, GpuSiever gpu, string phase, double seconds)
    {
        var eng = new Engine(0, null, cfg.SegmentSize, cfg.Device, cfg.Threads, false, gpu, cfg.GpuBatchSeconds);
        var st = new RunStats();
        var meter = new RateMeter();
        var sw = Stopwatch.StartNew();
        double lastUi = -1;
        foreach (var s in eng.Segments())
        {
            st.Count += s.Count;
            if (s.Last != 0) st.Last = s.Last;
            st.Numbers = s.Hi;
            if (Reference.TryGetValue(s.Hi, out long exp))
            {
                bool ok = st.Count == exp;
                st.Checks[s.Hi.ToString()] = new CheckResult { Expected = exp, Got = st.Count, Ok = ok };
                ctl.Post($"[{phase}] Kontrolle π(10^{Math.Log10(s.Hi):0}) = {Fmt.N(st.Count)} {(ok ? "✓" : "✗ erwartet " + Fmt.N(exp))}");
            }
            double el = sw.Elapsed.TotalSeconds;
            if (el >= seconds || ctl.StopRequested) eng.Stop();
            if (el - lastUi >= 0.1)
            {
                lastUi = el;
                double cur = meter.Add(el, eng.DoneNumbers);
                ctl.Set(new LiveState
                {
                    Phase = phase, Numbers = st.Numbers, Count = st.Count, Last = st.Last, Elapsed = el, TotalTime = seconds,
                    Fraction = Math.Min(1, el / seconds), AvgRate = st.Numbers / el / 1e6, CurRate = cur, PeakRate = meter.Peak,
                    CpuNumbers = eng.CpuNumbers, GpuNumbers = eng.GpuNumbers,
                });
            }
        }
        st.Elapsed = sw.Elapsed.TotalSeconds;
        st.Aborted = ctl.StopRequested;
        st.Cpu = eng.CpuNumbers; st.Gpu = eng.GpuNumbers;
        st.Peak = meter.Peak;
        return st;
    }

    static JobResult RunBenchmark(AppConfig cfg, JobControl ctl)
    {
        using var gpu = CreateGpu(cfg, ctl);
        ctl.Post($"Warm-up ({cfg.Warmup} s): JIT, GPU-Takt, Kontrollwerte …");
        var w = OneRun(cfg, ctl, gpu, "Warm-up", cfg.Warmup);
        if (w.Aborted) return new JobResult { Mode = "benchmark", Aborted = true };
        if (!w.Checks.ContainsKey("100000000") || w.Checks.Values.Any(c => !c.Ok))
            throw new InvalidOperationException("Warm-up-Kontrolle fehlgeschlagen – Ergebnis wäre falsch.");

        int duration = cfg.ShortTest ? ShortSeconds : BenchSeconds;
        ctl.Post(cfg.ShortTest ? $"Kurztest: {duration} s ab 2 (wird nicht gewertet) …" : $"Benchmark: {duration} s ab 2 …");
        SensorHub.Instance.BeginRecording();
        var r = OneRun(cfg, ctl, gpu, "Benchmark", duration);
        var sens = SensorHub.Instance.EndRecording();
        double avg = r.Numbers / r.Elapsed / 1e6;
        var res = new JobResult { Mode = "benchmark", Aborted = r.Aborted, Numbers = r.Numbers, Count = r.Count, Last = r.Last, Elapsed = r.Elapsed, AvgRate = avg };
        if (r.Aborted) res.Reasons.Add("abgebrochen");
        if (cfg.ShortTest) res.Reasons.Add("Kurztest");
        if (!r.Checks.ContainsKey("1000000000")) res.Reasons.Add("10^9 nicht erreicht");
        var bad = r.Checks.Where(c => !c.Value.Ok).Select(c => c.Key).ToList();
        if (bad.Count > 0) res.Reasons.Add("Kontrollwert falsch: " + string.Join(", ", bad));
        res.Valid = res.Reasons.Count == 0;
        res.Entry = new ScoreEntry
        {
            Kind = "prime", Time = DateTime.Now.ToString("s"), Device = cfg.Device,
            Threads = cfg.Device == "gpu" ? 0 : cfg.Threads, SegmentSize = cfg.SegmentSize,
            DurationS = Math.Round(r.Elapsed, 2), Numbers = r.Numbers, Primes = r.Count, LastPrime = r.Last,
            Score = Math.Round(avg, 1), PeakRate = Math.Round(r.Peak, 1), Points = Math.Round(TotalPoints(r.Numbers)),
            AvgCpuW = cfg.Device == "gpu" ? null : sens.cpuW, AvgGpuW = cfg.Device == "cpu" ? null : sens.gpuW,
            MaxCpuTemp = sens.cpuTmax, MaxGpuTemp = sens.gpuTmax,
            CpuShare = Math.Round((double)r.Cpu / Math.Max(1, r.Numbers), 4),
            GpuShare = Math.Round((double)r.Gpu / Math.Max(1, r.Numbers), 4),
            Checks = r.Checks, Cpu = HardwareInfo.CpuName, Gpu = gpu?.Name ?? "", Version = Version, Valid = res.Valid,
        };
        if (res.Valid)
        {
            res.Entry.Append(cfg.ScoresPath);
            ctl.Post($"Gültiger Lauf gespeichert: {Fmt.N((long)Math.Round(TotalPoints(r.Numbers)))} Punkte (Ø {Fmt.F(avg, 0)} Mio Zahlen/s)");
        }
        else ctl.Post("Nicht gewertet: " + string.Join("; ", res.Reasons));
        return res;
    }

    // ------------------------------------------------------------ Unendlich
    static JobResult RunInfinite(AppConfig cfg, JobControl ctl)
    {
        long start = 0, total = 0, last = 0;
        if (cfg.Resume && Checkpoint.Load(cfg.CheckpointPath) is Checkpoint cp)
        {
            start = cp.NextStart; total = cp.Count; last = cp.LastPrime;
            ctl.Post($"Checkpoint geladen: weiter ab {Fmt.N(start)} ({Fmt.N(total)} Primzahlen bisher)");
        }
        using var gpu = CreateGpu(cfg, ctl);
        var eng = new Engine(start, null, cfg.SegmentSize, cfg.Device, cfg.Threads, false, gpu, cfg.GpuBatchSeconds);
        var meter = new RateMeter();
        var sw = Stopwatch.StartNew();
        double lastCp = 0, lastUi = -1;
        long hi = start;
        void SaveCp() => new Checkpoint
        {
            NextStart = hi, Count = total, LastPrime = last, SegmentSize = cfg.SegmentSize, Updated = DateTime.Now.ToString("s"),
        }.Save(cfg.CheckpointPath);

        foreach (var s in eng.Segments())
        {
            total += s.Count;
            if (s.Last != 0) last = s.Last;
            hi = s.Hi;
            double el = sw.Elapsed.TotalSeconds;
            if (ctl.StopRequested) eng.Stop();
            if (cfg.Checkpoint && el - lastCp >= cfg.CheckpointInterval) { SaveCp(); lastCp = el; }
            if (el - lastUi >= 0.1)
            {
                lastUi = el;
                double cur = meter.Add(el, eng.DoneNumbers);
                ctl.Set(new LiveState
                {
                    Phase = "Unendlich", Numbers = hi, Start = start, Count = total, Last = last, Elapsed = el,
                    AvgRate = (hi - start) / el / 1e6, CurRate = cur, PeakRate = meter.Peak,
                    CpuNumbers = eng.CpuNumbers, GpuNumbers = eng.GpuNumbers,
                });
            }
        }
        if (cfg.Checkpoint) { SaveCp(); ctl.Post($"Checkpoint gespeichert: {cfg.CheckpointPath}"); }
        double t = sw.Elapsed.TotalSeconds;
        return new JobResult { Mode = "unendlich", Numbers = hi, Count = total, Last = last, Elapsed = t, AvgRate = (hi - start) / Math.Max(t, 1e-9) / 1e6 };
    }

    // --------------------------------------------------------------- Bereich
    public static long FirstPrimeFrom(long a, long b)
    {
        var sv = new CpuSiever(1 << 20);
        var bp = new BasePrimes();
        for (long lo = a; lo < b;)
        {
            long hi = Math.Min(b, lo + (1 << 20));
            var r = sv.Sieve(lo, hi, bp.Ensure(hi));
            if (r.Count > 0)
            {
                long first = 0;
                var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(sv.Bits.AsSpan());
                SieveMath.BitsToPrimes(lo, hi, bytes, r.NBits, p => { if (first == 0) first = p; });
                return first;
            }
            lo = hi;
        }
        return 0;
    }

    static JobResult RunRange(AppConfig cfg, JobControl ctl)
    {
        long a = Math.Max(0, cfg.RangeStart);
        long b = cfg.RangeEnd + 1;
        if (b > SieveMath.MaxN) throw new InvalidOperationException($"Obergrenze max. {Fmt.N(SieveMath.MaxN)}");
        if (b <= a) throw new InvalidOperationException("„Bis“ muss ≥ „Von“ sein.");
        using var gpu = CreateGpu(cfg, ctl);
        var eng = new Engine(a, b, cfg.SegmentSize, cfg.Device, cfg.Threads, cfg.SavePrimes, gpu, cfg.GpuBatchSeconds);
        StreamWriter fw = null;
        string path = null;
        if (cfg.SavePrimes)
        {
            Directory.CreateDirectory(cfg.SaveDir);
            path = Path.Combine(cfg.SaveDir, $"primes_{a}_{b - 1}.txt");
            fw = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 20);
        }
        var meter = new RateMeter();
        var sw = Stopwatch.StartNew();
        long total = 0, last = 0, hi = a;
        double lastUi = -1;
        try
        {
            foreach (var s in eng.Segments())
            {
                total += s.Count;
                if (s.Last != 0) last = s.Last;
                if (fw != null && s.Bits != null)
                    SieveMath.BitsToPrimes(s.Lo, s.Hi, s.Bits, s.NBits, p => fw.Write(p.ToString() + "\n"));
                hi = s.Hi;
                double el = sw.Elapsed.TotalSeconds;
                if (ctl.StopRequested) eng.Stop();
                if (el - lastUi >= 0.1)
                {
                    lastUi = el;
                    ctl.Set(new LiveState
                    {
                        Phase = "Bereich", Numbers = hi, Start = a, Count = total, Last = last, Elapsed = el,
                        Fraction = (double)(hi - a) / (b - a), AvgRate = (hi - a) / el / 1e6, CurRate = meter.Add(el, eng.DoneNumbers),
                        PeakRate = meter.Peak, CpuNumbers = eng.CpuNumbers, GpuNumbers = eng.GpuNumbers,
                    });
                }
            }
        }
        finally { fw?.Dispose(); }
        double t = sw.Elapsed.TotalSeconds;
        return new JobResult
        {
            Mode = "bereich", Count = total, Last = last, First = total > 0 ? FirstPrimeFrom(a, Math.Min(b, hi)) : 0,
            Numbers = hi, Complete = hi >= b, File = path, Elapsed = t, AvgRate = (hi - a) / Math.Max(t, 1e-9) / 1e6,
        };
    }
}

public static class Fmt
{
    static System.Globalization.CultureInfo C => Loc.Culture;
    public static string N(long v) => v.ToString("N0", C);
    public static string F(double v, int d = 1) => v.ToString("N" + d, C);
    public static string Time(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, s));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
    /// <summary>Mio/s lesbar: 79.602 Mio/s → „79,6 Mrd.“</summary>
    public static string Rate(double mio) => mio >= 1000 ? F(mio / 1000, 1) + (Loc.En ? " bn" : " Mrd.") : F(mio, 0) + (Loc.En ? " M" : " Mio.");
}
