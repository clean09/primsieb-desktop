using System.Diagnostics;
using System.Text;
using PrimSieb.Ai;
using PrimSieb.Core;

namespace PrimSieb;

/// <summary>
/// Kommandozeile ohne Fenster:
///   PrimSieb.exe --selftest  bericht.txt          Korrektheit + Kurzmessung
///   PrimSieb.exe --bench cpu|gpu|hybrid SEK datei  Benchmark (Ergebnis als Text)
///   PrimSieb.exe --ai datei                        KI-Benchmark (kurz)
/// </summary>
public static class SelfTest
{
    public static int Run(string[] args)
    {
        var sb = new StringBuilder();
        void W(string s) { sb.AppendLine(s); }
        string outFile = args.Length > 1 ? args[^1] : "selftest.txt";
        try
        {
            switch (args[0])
            {
                case "--selftest": Correctness(W); break;
                case "--sensors": SensorTest.Run(W); break;
                case "--check":
                {
                    SensorHub.Instance.Start();
                    Thread.Sleep(2500);
                    var fs = SystemCheck.Run((n, p) => File.AppendAllText(outFile + ".log", $"{p:P0} {n}" + Environment.NewLine), CancellationToken.None);
                    W(SystemCheck.Report(fs));
                    break;
                }
                case "--fib":
                    foreach (var n in args[1].Split(',').Select(long.Parse))
                    {
                        var r = PrimSieb.MathLab.FibCalc.Compute(n, null, CancellationToken.None);
                        W($"F({n:N0}): {r.DigitCount:N0} Stellen, {r.Seconds:F2} s, geprüft={r.Verified} {r.Check}  {r.Head}…{r.Tail}");
                    }
                    break;
                case "--nbody":
                    W(PrimSieb.MathLab.NBody.Quick(true, 32768, 5));
                    W(PrimSieb.MathLab.NBody.Quick(false, 16384, 5));
                    break;
                case "--collatz":
                    foreach (bool gpu in new[] { true, false })
                    {
                        using var c = new PrimSieb.MathLab.Collatz(gpu);
                        var sw = Stopwatch.StartNew();
                        while (sw.Elapsed.TotalSeconds < (gpu ? 20 : 10)) c.Batch(gpu ? 1L << 26 : 1L << 22);
                        double t = sw.Elapsed.TotalSeconds;
                        W($"Collatz {(gpu ? "GPU" : "CPU")}: bis {c.Next:N0} in {t:F1} s = {(c.Next - 2) / t / 1e6:F0} Mio/s, Rekord {c.BestN:N0} ({c.BestSteps} Schritte), Überläufe {c.Overflows}");
                        foreach (var ch in c.Checks()) W($"   <{ch.limit:N0}: erwartet {ch.n:N0}/{ch.steps}, gefunden {ch.gotN:N0}/{ch.gotSteps} {(ch.ok ? "✓" : "✗")}");
                    }
                    break;
                case "--cpusieve":
                {
                    // CPU-Sieb: Durchsatz je Startwert, alle Threads; Zählergebnis alt/neu vergleichen
                    var bp = new BasePrimes();
                    int th = Environment.ProcessorCount;
                    foreach (long start in new[] { 0L, 10_000_000_000L, 100_000_000_000L, 1_000_000_000_000L, 10_000_000_000_000L })
                    {
                        const long seg = 10_000_000, total = 2_400_000_000;
                        var primes = bp.Ensure(start + total);
                        string line = $"Start {start:E0}:";
                        foreach (bool split in new[] { false, true })
                        {
                            CpuSiever.SplitLarge = split;
                            long count = 0, next = 0;
                            var sw = Stopwatch.StartNew();
                            var ts = Enumerable.Range(0, th).Select(_ => new Thread(() =>
                            {
                                var sv = new CpuSiever(seg); long c = 0;
                                for (long i; (i = Interlocked.Increment(ref next) - 1) * seg < total;)
                                    c += sv.Sieve(start + i * seg, start + (i + 1) * seg, primes).Count;
                                Interlocked.Add(ref count, c);
                            })).ToList();
                            ts.ForEach(t => t.Start()); ts.ForEach(t => t.Join());
                            line += $"  {(split ? "neu" : "alt")} {total / sw.Elapsed.TotalSeconds / 1e9:F2} Mrd/s (π-Anteil {count})";
                        }
                        W(line);
                    }
                    CpuSiever.SplitLarge = true;
                    break;
                }
                case "--sieveprof":
                {
                    var dev = ClDevice.Find("");
                    var bp = new BasePrimes();
                    foreach (long start in new[] { 0L, 1_000_000_000_000L, 10_000_000_000_000L })
                    {
                        var primes = bp.Ensure(start + 3_000_000_000L);
                        foreach (double lf in new[] { 1e9, 4.0, 1.0, 0.5, 0.25, 0.125 })
                        {
                            GpuSiever.LargeFactor = lf;
                            using var g = new GpuSiever(dev, 32768, 512);
                            g.SetPrimes(primes);
                            var segs = Enumerable.Range(0, 200).Select(i => (start + i * 10_000_000L, start + (i + 1) * 10_000_000L)).ToArray();
                            g.Collect(g.Enqueue(0, segs, false));
                            var sw = Stopwatch.StartNew();
                            for (int r = 0; r < 3; r++) g.Collect(g.Enqueue(0, segs, false));
                            W($"Start {start:E0}, Schwelle {lf}×Chunk: {3 * 2e9 / sw.Elapsed.TotalSeconds / 1e9:F1} Mrd/s");
                        }
                    }
                    break;
                }
                case "--tune":
                {
                    var ctl = new JobControl();
                    var best = Jobs.AutoTune(ClDevice.Find(""), ctl);
                    while (ctl.Log.TryDequeue(out var l)) W(l);
                    W("Beste Einstellung: " + best);
                    break;
                }
                case "--art":
                {
                    foreach (bool gpu in new[] { true, false })
                    {
                        int res = gpu ? 1024 : 512;
                        var net = new PrimSieb.Ai.NeuralArt(res, res, 8, 256, 42);
                        var outp = new float[net.Pixels * 4];
                        var sw = Stopwatch.StartNew();
                        int frames = 0;
                        PrimSieb.Ai.NeuralArtGpu g = gpu ? new PrimSieb.Ai.NeuralArtGpu(net, 0) : null;
                        var c = gpu ? null : new PrimSieb.Ai.NeuralArtCpu(net);
                        double tInit = sw.Elapsed.TotalSeconds; sw.Restart();
                        while (sw.Elapsed.TotalSeconds < 5)
                        {
                            net.SetTime(frames * 0.05);
                            if (gpu) g.Run(frames % 10 == 0 ? outp : null); else c.Run();
                            frames++;
                        }
                        double t = sw.Elapsed.TotalSeconds;
                        net.SetTime(1.234);
                        if (gpu) g.Run(outp); else { c.Run(); outp = c.Output; }
                        var rnd = new Random(3); double maxErr = 0;
                        for (int k = 0; k < 64; k++)
                        {
                            int px = rnd.Next(net.Pixels);
                            var r = net.Reference(px, gpu);
                            for (int ch = 0; ch < 3; ch++) maxErr = Math.Max(maxErr, Math.Abs(r[ch] - outp[px * 4 + ch]));
                        }
                        W($"{(gpu ? "GPU" : "CPU")} {res}²: Init {tInit:F2} s, {frames / t:F1} Bilder/s, {net.FlopsPerImage * frames / t / 1e12:F2} TFLOPS, max. Pixelfehler {maxErr:F4}");
                        var bgra = new byte[net.Pixels * 4];
                        PrimSieb.Ai.NeuralArt.ToBgra(outp, bgra, net.Pixels);
                        SavePng(bgra, res, res, Path.Combine(Path.GetDirectoryName(outFile)!, gpu ? "art_gpu.png" : "art_cpu.png"));
                        g?.Dispose();
                    }
                    break;
                }
                case "--fibprime":
                    foreach (var lim in args[1].Split(',').Select(int.Parse))
                    {
                        var r = PrimSieb.MathLab.FibPrimes.Search(lim, null, null, CancellationToken.None);
                        W($"Limit {lim}: {r.Found.Count} gefunden in {r.Seconds:F1} s, {r.Tested} getestet – {r.Check}");
                        W("   " + string.Join(", ", r.Found.Select(f => $"{f.n}({f.digits})")));
                    }
                    break;
                case "--disk":
                {
                    foreach (var d in DiskBench.Drives()) W("Laufwerk: " + d.label);
                    var b = new DiskBench(Path.GetPathRoot(Environment.SystemDirectory), 512L << 20);
                    var res = b.Run(3, CancellationToken.None, null);
                    foreach (var r in res) W($"{r.Name} {(r.Write ? "Schreiben" : "Lesen")}: {r.MBps:F1} MB/s, {r.Iops:F0} IOPS");
                    W($"Integrität: {b.BlocksVerified} Blöcke geprüft, {b.IntegrityErrors} Fehler; Datei noch da: {File.Exists(b.FilePath)}");
                    break;
                }
                case "--laser":
                {
                    string T(double b, double chi) { var p = PrimSieb.MathLab.Geodesic.Trace(new[] { -500.0, 0, b }, new[] { 1.0, 0, 0 }, chi, 600, 400000); return $"b={b}: fate={p.Fate} Abl={p.Deflection:F4}° Umläufe={p.Orbits:F2}"; }
                    W("Schwarzschild: " + T(2.55, 0) + " | " + T(2.65, 0) + " | " + T(50, 0) + $" (Theorie {(2.0 / 50 + 15 * Math.PI / 16 / 2500) * 180 / Math.PI:F4}°)");
                    var (bp, br) = PrimSieb.Singularity.SingScene.CriticalB(0.9);
                    W($"Kerr 0,9 (pro {bp:F3}, retro {br:F3}): " + T(-bp + 0.03, 0.9) + " | " + T(-bp - 0.03, 0.9) + " | " + T(br - 0.03, 0.9) + " | " + T(br + 0.03, 0.9));
                    break;
                }
                case "--ram":
                {
                    var rb = new RamBench();
                    var (tot, av) = RamBench.Memory();
                    W($"RAM: {tot / 1e9:F1} GB gesamt, {av / 1e9:F1} GB frei, AVX2 {RamBench.HasAvx2}");
                    rb.RunBandwidth(3, CancellationToken.None);
                    W($"Bandbreite: Lesen {rb.ReadGBps:F1} GB/s · Schreiben {rb.WriteGBps:F1} GB/s · Kopieren {rb.CopyGBps:F1} GB/s");
                    rb.RunLatency(3, CancellationToken.None);
                    W($"Latenz: {rb.LatencyNs:F1} ns");
                    var sw = Stopwatch.StartNew();
                    rb.RunDensity(args.Length > 2 ? double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 0.25, 15, CancellationToken.None);
                    W($"Dichte: {rb.DensityBytes / 1e9:F1} GB, {rb.Passes} Durchgänge, {rb.BytesVerified / 1e9:F0} GB geprüft in {sw.Elapsed.TotalSeconds:F1} s = {rb.BytesVerified / sw.Elapsed.TotalSeconds / 1e9:F1} GB/s, Fehler {rb.Errors} {rb.FirstError}");
                    break;
                }
                case "--burn":
                {
                    // Obergrenze: reiner FMA-Kernel ohne Verzweigungen und Speicherzugriffe
                    SensorHub.Instance.Start();
                    Thread.Sleep(2500);
                    const string src = @"__kernel void burn(__global float4* o, const int iters) {
                        int i = get_global_id(0);
                        float4 a = (float4)(i * 1e-7f, 0.5f, 0.25f, 0.125f), b = a + 0.1f, c = a + 0.2f, d = a + 0.3f;
                        float4 m = (float4)(0.9999f), k = (float4)(1e-5f);
                        for (int n = 0; n < iters; ++n) { a = mad(a, m, k); b = mad(b, m, k); c = mad(c, m, k); d = mad(d, m, k);
                                                         a = mad(a, m, k); b = mad(b, m, k); c = mad(c, m, k); d = mad(d, m, k); }
                        o[i] = a + b + c + d; }";
                    using var cl = new ClRuntime(ClDevice.Find(""), src);
                    long n = cl.Dev.ComputeUnits * 2048L;
                    var ob = cl.Buffer(n * 16);
                    cl.Arg("burn", 0, ob); cl.Arg("burn", 1, 20000);
                    SensorHub.Instance.BeginRecording();
                    var sw = Stopwatch.StartNew(); int runs = 0;
                    while (sw.Elapsed.TotalSeconds < 12) { cl.Run("burn", n, 256); cl.Finish(); runs++; }
                    var sens = SensorHub.Instance.EndRecording();
                    double tf = runs * (double)n * 20000 * 8 * 4 * 2 / sw.Elapsed.TotalSeconds / 1e12;
                    W($"FMA-Burn: {tf:F2} TFLOPS  GPU Ø {sens.gpuW:F0} W  Takt {SensorHub.Instance.Latest.GpuClock:F0} MHz  Last {SensorHub.Instance.Latest.GpuLoad:F0} %  {sens.gpuTmax:F0} °C");
                    break;
                }
                case "--srtrain":
                {
                    // Netz trainieren: --srtrain szenen schritte kanäle datei → Gewichte neben die Ausgabedatei (sr_weights.bin)
                    int scenes = int.Parse(args[1]), steps = int.Parse(args[2]), ch = int.Parse(args[3]);
                    string dir = Path.GetDirectoryName(Path.GetFullPath(outFile))!;
                    using var sr = new PrimSieb.Singularity.SingRenderer();
                    var tr = new PrimSieb.Singularity.SrTrainer { Log = m => { W(m); File.AppendAllText(outFile + ".log", m + Environment.NewLine); } };
                    tr.Generate(sr, scenes, 480, 272, 36);
                    var wts = tr.Train(ch, steps);
                    wts.Save(Path.Combine(dir, "sr_weights.bin"));
                    break;
                }
                case "--srtest":
                {
                    // DirectML-Netz gegen CPU-Referenz: gleiche Eingabe (internes HDR des Renderers), Ausgabe vergleichen
                    using var sr = new PrimSieb.Singularity.SingRenderer();
                    if (!sr.NeuralAvailable) { W("keine Gewichte eingebettet"); break; }
                    sr.Resize(960, 544, true);
                    W($"Netz aktiv: {sr.NeuralActive} ({sr.NeuralInfo}), intern {sr.InW} × {sr.InH} {sr.NeuralError}");
                    var sc = new PrimSieb.Singularity.SingScene { Samples = 2, Time = 40, FreezeParticles = true, Stars = false };   // Sterne kommen erst nach dem Netz
                    sc.Orbit(28, 0.6, 0.14);
                    for (int i = 0; i < 4; i++) sr.Render(sc, null);
                    var (lr, hr) = sr.ReadAccumAndHi();
                    int w = sr.InW, h = sr.InH, W2 = sr.OutW, H2 = sr.OutH, n = w * h;
                    float e = (float)sc.Exposure;
                    var comp = new float[3 * n];
                    for (int i = 0; i < n; i++) for (int c = 0; c < 3; c++) { float v = Math.Max(lr[4 * i + c] * e, 0); comp[c * n + i] = v / (1 + v); }
                    var res = PrimSieb.Singularity.SrTrainer.CpuResidual(sr.Weights, comp, w, h);
                    var up = (float[])typeof(PrimSieb.Singularity.SrTrainer).GetMethod("Bicubic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, new object[] { comp, w, h })!;
                    double maxErr = 0, sumErr = 0, sumRes = 0; long cnt = 0;
                    for (int y = 0; y < H2; y++)
                        for (int x = 0; x < W2; x++)
                            for (int c = 0; c < 3; c++)
                            {
                                int i = (c * H2 + y) * W2 + x;
                                float cpu = Math.Clamp(up[i] + res[i], 0f, 0.995f);
                                float gv = hr[4 * (y * W2 + x) + c]; float gpu = gv / (1 + gv);
                                double d = Math.Abs(cpu - gpu);
                                maxErr = Math.Max(maxErr, d); sumErr += d; sumRes += Math.Abs(res[i]); cnt++;
                            }
                    W($"GPU (DirectML FP16) gegen CPU (FP32): mittlere Abweichung {sumErr / cnt:E2}, maximal {maxErr:E2}, mittleres Residuum {sumRes / cnt:E2}");
                    break;
                }
                case "--singperf":
                {
                    // Tempo und Leistungsaufnahme: nativ gegen KI-Hochskalierung, dazu Volllast
                    SensorHub.Instance.Start();
                    Thread.Sleep(2500);
                    using var sr = new PrimSieb.Singularity.SingRenderer();
                    int hydroLevel = 0;
                    void Run(string name, int w, int h, bool neural, double scale, int spp, bool full, bool belt = true, bool hydro = true)
                    {
                        sr.Resize(w, h, neural, scale);
                        var sc = new PrimSieb.Singularity.SingScene { Samples = spp, FullLoad = full, Time = 40, Belt = belt, Hydro = hydro, HydroLevel = hydroLevel };
                        double yaw = 0.6;
                        for (int i = 0; i < 20; i++) { yaw += 0.003; sc.Orbit(26, yaw, 0.12); sc.Time += 0.05; sr.Render(sc, null); }
                        SensorHub.Instance.BeginRecording();
                        var sw = Stopwatch.StartNew(); int n = 0; long steps = 0;
                        while (sw.Elapsed.TotalSeconds < 10) { yaw += 0.003; sc.Orbit(26, yaw, 0.12); sc.Time += 0.05; long r0 = sr.Render(sc, null); if (r0 > 0) steps += r0; n++; }
                        var sens = SensorHub.Instance.EndRecording(); var ls = SensorHub.Instance.Latest;
                        W($"{name,-36} {n / sw.Elapsed.TotalSeconds,6:F1} FPS  {steps / sw.Elapsed.TotalSeconds / 1e9,5:F2} Mrd/s  {sr.LastSamples,2} spp  GPU Ø {sens.gpuW,4:F0} W  Last {ls.GpuLoad,3:F0} %  {ls.GpuClock,5:F0} MHz  {sens.gpuTmax,3:F0} °C");
                    }
                    if (args.Contains("hydro"))
                    {
                        foreach (int lv in new[] { 0, 1, 2 }) { hydroLevel = lv; Run($"1080p KI 2 spp · Strömung Stufe {lv}", 1920, 1080, true, 1, 2, false, true, true); }
                        hydroLevel = 0;
                        Run("1080p KI 2 spp · ohne Strömung", 1920, 1080, true, 1, 2, false, true, false);
                        break;
                    }
                    Run("1080p nativ 2 spp", 1920, 1080, false, 1, 2, false);
                    Run("1080p KI (intern 540p) 2 spp", 1920, 1080, true, 1, 2, false);
                    Run("1080p bikubisch (540p) 2 spp", 1920, 1080, false, 0.5, 2, false);
                    Run("1080p KI ohne Gürtel", 1920, 1080, true, 1, 2, false, false);
                    Run("1440p KI 2 spp", 2560, 1440, true, 1, 2, false);
                    Run("1080p KI Volllast", 1920, 1080, true, 1, 2, true);
                    break;
                }
                case "--singdemo":
                {
                    // Test-Kapitel einzeln: FPS, Leistung, CPU-Zeit je Bild (Asteroiden, Meteore, Befehlsaufbau)
                    SensorHub.Instance.Start();
                    Thread.Sleep(2500);
                    using var sr = new PrimSieb.Singularity.SingRenderer();
                    sr.Resize(1920, 1080, !args.Contains("nativ"));
                    var demo = new PrimSieb.Singularity.SingDemo();
                    var look = new PrimSieb.Singularity.SingScene { Samples = 2 };
                    string only = args.FirstOrDefault(a => a.StartsWith("ch="))?.Substring(3);
                    bool noMet = args.Contains("nomet"), noJet = args.Contains("nojet"), noBelt = args.Contains("nobelt");
                    look.Belt = !noBelt;
                    foreach (var ch in PrimSieb.Singularity.SingDemo.Chapters.Where(c => only == null || c.Title.StartsWith(only)))
                    {
                        double t0 = (ch.Start + ch.End) / 2;
                        for (int i = 0; i < 10; i++) sr.Render(demo.At(t0 + i * 0.02, look, sr), null);
                        SensorHub.Instance.BeginRecording();
                        var sw = Stopwatch.StartNew(); int n = 0; double cpu = 0;
                        while (sw.Elapsed.TotalSeconds < 6)
                        {
                            var c0 = sw.Elapsed.TotalSeconds;
                            var sc = demo.At(t0 + sw.Elapsed.TotalSeconds * 0.3, look, sr);
                            if (noMet) { sr.MeteorCount = 0; sr.HotCount = 0; }
                            if (noJet) sc.Jet = 0;
                            cpu += sw.Elapsed.TotalSeconds - c0;
                            sr.Render(sc, null); n++;
                        }
                        var sens = SensorHub.Instance.EndRecording();
                        W($"{ch.Title,-20} {n / sw.Elapsed.TotalSeconds,5:F1} FPS  Szene (CPU) {cpu / n * 1000,5:F1} ms  {sr.LastSteps / 1e6,5:F0} Mio Schritte  {sr.LastRayQueries / 1e6,5:F1} Mio RQ  GPU Ø {sens.gpuW,4:F0} W");
                    }
                    break;
                }
                case "--lifeshot":
                {
                    var kv = args.Skip(1).Take(args.Length - 2).Select(a => a.Split('=')).Where(q => q.Length == 2).ToDictionary(q => q[0], q => q[1]);
                    double D(string k, double d) => kv.TryGetValue(k, out var v) ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : d;
                    string dir = Path.GetDirectoryName(Path.GetFullPath(outFile))!;
                    var sm = new PrimSieb.StarLife.StellarModel(D("m", 1), D("z", 0.014), D("rot", 0.1), 1, 1, D("comp", 0), D("sep", 0)) { Seed = (int)D("seed", 1) };
                    using var sr = new PrimSieb.Singularity.SingRenderer(-1, false);
                    int w = (int)D("w", 1280), h = (int)D("h", 720);
                    sr.Resize(w, h, D("neural", 0) > 0);
                    PrimSieb.StarLife.LifeScene.ShapeOverride = (int)D("shape", 0);
                    PrimSieb.StarLife.LifeScene.Palette = (int)D("pal", 0); PrimSieb.StarLife.LifeScene.Massive = D("massiv", 1);
                    PrimSieb.StarLife.LifeScene.TrueScale = D("echt", 0) > 0; PrimSieb.StarLife.LifeScene.Orbits = D("bahnen", 1) > 0; PrimSieb.StarLife.LifeScene.Flow = D("fluss", 1) > 0;
                    sr.NebErodePerFrame = 6;                                        // Testbilder: Abtrag schneller durchlaufen
                    var img = new byte[w * h * 4];
                    double u = kv.ContainsKey("seg") ? D("seg", 0) + D("f", 0.5) : D("prog", 0.5) * sm.Segs.Count;
                    var st = sm.At(u);
                    var sc = new PrimSieb.Singularity.SingScene { Samples = 4, Quality = 1, Bloom = 0.9, Flare = 0.2, Streak = 0.2, Grain = 0, Vignette = 0.25, Chroma = 0.3, MaxSteps = 600, Fov = 50 };
                    if (D("post", 1) == 0) { sc.Bloom = 0; sc.Flare = 0; sc.Streak = 0; sc.Chroma = 0; }
                    sc.Samples = (int)D("spp", 4);
                    double bloom0 = sc.Bloom, flare0 = sc.Flare;
                    for (int i = 0; i < 6; i++)
                    {
                        sc.Bloom = bloom0; sc.Flare = flare0; sc.Exposure = 1;          // Apply passt sie je Bild an (Supernova)
                        sc.Orbit(45, D("yaw", 0.6), D("pitch", 0.22));
                        var (cam, rs) = PrimSieb.StarLife.LifeScene.Apply(sr, sc, sm, st, D("cut", 1) > 0, D("t", 10) + i * 0.05);
                        sc.Bloom = bloom0; sc.Flare = flare0; sc.Exposure = 1;
                        sc.Orbit(cam * D("zoom", 1), D("yaw", 0.6), D("pitch", 0.22));
                        PrimSieb.StarLife.LifeScene.Apply(sr, sc, sm, st, D("cut", 1) > 0, D("t", 10) + i * 0.05);
                        // Diagnose: einzelne Effekte abschalten (Kosten messen)
                        if (D("wind", 1) == 0) sr.Life[16 * 4] = 0;
                        if (D("glow", 1) == 0) sr.Life[12 * 4] = 0;
                        if (D("surf", 1) == 0) { sr.Life[11 * 4 + 3] = 0; sr.Life[12 * 4 + 3] = 0; sr.Life[12 * 4 + 2] = 0; }
                        if (D("comp", 0) > 0 && D("stream", 1) == 0) sr.Life[18 * 4 + 2] = 0;
                        if (D("neb", 1) == 0) { sr.NebOn = false; sr.Life[19 * 4] = 0; }
                        if (sm.Segs[st.Seg].Look == PrimSieb.StarLife.Look.BlackHole) { PrimSieb.StarLife.LifeScene.ApplyHole(sc, false, 10); sc.Orbit(32, 0.6, 0.15); }
                        sr.Render(sc, img);
                    }
                    sr.Render(sc, img);
                    // Photoverdampfung braucht viele Schritte: vor dem Messen/Speichern weiterlaufen lassen (warm = Bilder)
                    for (int i = 0; i < (int)D("warm", 0); i++) sr.Render(sc, img);
                    var swr = Stopwatch.StartNew();
                    for (int i = 0; i < 4; i++) sr.Render(sc, img);
                    double msFrame = swr.Elapsed.TotalMilliseconds / 4;
                    SavePng(img, w, h, Path.Combine(dir, (kv.TryGetValue("name", out var nm) ? nm : "life") + ".png"));
                    W($"{sm.Segs[st.Seg].Name}: R={st.R:G3} T={st.T:0} · {msFrame:F0} ms/Bild · {sr.LastSteps / 1e6:F1} Mio Schritte · {sr.DebugBuffers()}");
                    break;
                }
                case "--missionphotos":
                {
                    // Bilder aller Missionsphasen: --missionphotos [w=800 h=450 spp=8] [nur=Name] ordner\datei
                    var kv = args.Skip(1).Take(args.Length - 2).Select(a => a.Split('=', 2)).Where(q => q.Length == 2).ToDictionary(q => q[0], q => q[1]);
                    var ic = System.Globalization.CultureInfo.InvariantCulture;
                    double D(string k, double d) => kv.TryGetValue(k, out var v) ? double.Parse(v, ic) : d;
                    string dir = Path.GetDirectoryName(Path.GetFullPath(outFile))!;
                    int w = (int)D("w", 800) / 4 * 4, h = (int)D("h", 450) / 4 * 4;
                    using var sr = new PrimSieb.Singularity.SingRenderer(-1, false);
                    sr.Resize(w, h, false);
                    if (PrimSieb.Solar.SolarTextures.Wait() is { } stx) sr.UploadSolarTextures(stx);
                    var img = new byte[sr.OutW * sr.OutH * 4];
                    var all = PrimSieb.Solar.MissionCatalog.All;
                    for (int mi = 0; mi < all.Count; mi++)
                    {
                        var m = all[mi];
                        if (kv.TryGetValue("nur", out var only) && !m.Name.StartsWith(only)) continue;
                        for (int k = 0; k < m.Phases.Count; k++)
                        {
                            // Zeitpunkt: beim Abheben 40 s danach, sonst der erste von mehreren Zeitpunkten, an dem das Fahrzeug in der Sonne ist
                            double jd0 = m.Phases[k].Jd, pick = jd0 + 2.0 / 1440;
                            var lookB = PrimSieb.Solar.SolarCatalog.Find(m.Phases[k].Look);
                            if (m.Phases[k].Title.StartsWith("Abheben") || m.Phases[k].Title.StartsWith("Start")) pick = jd0 + 40.0 / 86400;
                            else if (lookB != null && lookB.Index != m.Craft && lookB.Kind != PrimSieb.Solar.BodyKind.Probe)
                            {
                                double best = double.MaxValue, bt = jd0, span = Math.Min(60, (k + 1 < m.Phases.Count ? m.Phases[k + 1].Jd : jd0 + 60) - jd0);
                                for (int s = 0; s <= 600; s++) { double t = jd0 + span * s / 600; double dd = (m.At(t) - PrimSieb.Solar.Ephem.Abs(lookB, t)).Len; if (dd < best) { best = dd; bt = t; } }
                                for (int s = -50; s <= 50; s++) { double t = bt + span / 600 * s / 50; double dd = (m.At(t) - PrimSieb.Solar.Ephem.Abs(lookB, t)).Len; if (dd < best) { best = dd; bt = t; } }
                                pick = best < 60 * lookB.Bound ? bt - 30.0 / 1440 : jd0 + 2.0 / 1440;
                            }
                            else foreach (double off in new[] { 2.0, 10, 20, 35, 50, 70, 95 })
                            {
                                double t = jd0 + off / 1440; var p = m.At(t);
                                bool lit = true;
                                foreach (var n in new[] { "Erde", "Mond", "Mars" })
                                {
                                    var bb = PrimSieb.Solar.SolarCatalog.Find(n); var c = PrimSieb.Solar.Ephem.Abs(bb, t); var sd = (-c).Norm;
                                    var rel = p - c; double along = rel.Dot(sd);
                                    if (along < 0 && (rel - sd * along).Len < bb.R) lit = false;
                                }
                                if (lit) { pick = t; break; }
                            }
                            var sc = new PrimSieb.Solar.SolarScene { Jd = pick, Paused = true };
                            sc.SetupPhoto(m, k);
                            PrimSieb.Singularity.SingScene Fr()
                            {
                                var s = PrimSieb.Solar.SolarScene.NewLook(); s.Samples = (int)D("spp", 8);
                                lock (sc.Lock) sc.Frame(sr, s, 1.0, sr.OutW, sr.OutH, false);
                                return s;
                            }
                            for (int i = 0; i < 4; i++) sr.Render(Fr(), img);
                            string file = Path.Combine(dir, $"mission_{mi:00}_{k:00}.jpg");
                            SaveJpg(img, sr.OutW, sr.OutH, file, (int)D("q", 82));
                            W($"{m.Name} · {m.Phases[k].Title} → {Path.GetFileName(file)}");
                        }
                    }
                    break;
                }
                case "--missioncheck":
                {
                    // Bahnen der Missionen prüfen: je Phase Abstände, an Abschnittsgrenzen Sprünge (km) und Geschwindigkeit
                    var ic = System.Globalization.CultureInfo.InvariantCulture;
                    var Cat = PrimSieb.Solar.SolarCatalog.Find;
                    foreach (var m in PrimSieb.Solar.MissionCatalog.All)
                    {
                        W($"== {m.Name}");
                        foreach (var ph in m.Phases)
                        {
                            var p = m.At(ph.Jd);
                            string near = string.Join("  ", new[] { "Erde", "Mond", ph.Look }.Distinct().Where(n => Cat(n) != null && Cat(n).Kind != PrimSieb.Solar.BodyKind.Probe)
                                .Select(n => $"{n} {(p - PrimSieb.Solar.Ephem.Abs(Cat(n), ph.Jd)).Len - Cat(n).R:#,0} km"));
                            var v = (m.At(ph.Jd + 1e-4) - m.At(ph.Jd - 1e-4)) / (2e-4 * 86400);
                            W(string.Format(ic, "  {0:yyyy-MM-dd HH:mm} {1,-40} v={2,7:0.00} km/s  {3}", PrimSieb.Solar.Astro.FromJd(ph.Jd), ph.Title, v.Len, near));
                        }
                        foreach (var s in m.Seg.Skip(1))
                        {
                            double jump = (m.At(s.t0 - 1e-6) - m.At(s.t0 + 1e-6)).Len;
                            if (jump > 50) W(string.Format(ic, "  SPRUNG {0:#,0} km bei {1:yyyy-MM-dd HH:mm}", jump, PrimSieb.Solar.Astro.FromJd(s.t0)));
                        }
                    }
                    break;
                }
                case "--solartexts":
                {
                    // alle deutschen Texte der Himmelskörper (Typ, Info, Steckbrief-Werte) als Zeilen – für Übersetzungen
                    var seen = new HashSet<string>();
                    void Put(string s) { if (!string.IsNullOrWhiteSpace(s) && seen.Add(s)) W(s.Replace("\n", " ")); }
                    foreach (var b in PrimSieb.Solar.SolarCatalog.Bodies) { Put(b.Type); Put(b.Info); foreach (var (k, v) in b.Facts) { Put(k); Put(v); } }
                    if (args.Contains("missionen"))
                    {
                        seen.Clear();
                        foreach (var m in PrimSieb.Solar.MissionCatalog.All) { Put(m.Name); Put(m.Info); Put(m.Route); foreach (var p in m.Phases) { Put(p.Title); Put(p.Text); } }
                        var src = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Solar", "MathPanel.cs"));
                        foreach (System.Text.RegularExpressions.Match mm in System.Text.RegularExpressions.Regex.Matches(src, "\"([^\"{}]*[A-Za-zÄÖÜäöüß]{3}[^\"{}]*)\""))
                            if (!mm.Groups[1].Value.Contains("Segoe") && !mm.Groups[1].Value.StartsWith("Cambria") && mm.Groups[1].Value.Length > 3) Put(mm.Groups[1].Value);
                    }
                    break;
                }
                case "--solarinfo":
                {
                    // Ephemeriden prüfen: --solarinfo date=2026-08-12T17:46 [n=24 step=0.0417] datei → Winkel Sonne–Mond, Abstände
                    var kv = args.Skip(1).Take(args.Length - 2).Select(a => a.Split('=', 2)).Where(q => q.Length == 2).ToDictionary(q => q[0], q => q[1]);
                    var ic = System.Globalization.CultureInfo.InvariantCulture;
                    double D(string k, double d) => kv.TryGetValue(k, out var v) ? double.Parse(v, ic) : d;
                    var date = DateTime.Parse(kv["date"], ic, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
                    var C = PrimSieb.Solar.SolarCatalog.Find;
                    for (int k = 0; k < (int)D("n", 1); k++)
                    {
                        double jd = PrimSieb.Solar.Astro.ToJd(date) + k * D("step", 1.0 / 24);
                        var e = PrimSieb.Solar.Ephem.Abs(C("Erde"), jd); var m = PrimSieb.Solar.Ephem.Abs(C("Mond"), jd);
                        var toS = (-e).Norm; var toM = (m - e).Norm;
                        double sep = Math.Acos(Math.Clamp(toS.Dot(toM), -1, 1)) / PrimSieb.Solar.Astro.Deg;
                        double lonS = Math.Atan2(toS.Y, toS.X) / PrimSieb.Solar.Astro.Deg, lonM = Math.Atan2(toM.Y, toM.X) / PrimSieb.Solar.Astro.Deg, latM = Math.Asin(toM.Z) / PrimSieb.Solar.Astro.Deg;
                        W(string.Format(ic, "{0:yyyy-MM-dd HH:mm}  Sonne–Mond {1:0.000}°  λ☉ {2:0.00}  λ☾ {3:0.00} β☾ {4:0.000}  Mond {5:0} km  Sonne {6:0.0000} AE",
                            PrimSieb.Solar.Astro.FromJd(jd), sep, (lonS + 360) % 360, (lonM + 360) % 360, latM, (m - e).Len, e.Len / PrimSieb.Solar.Astro.AU));
                    }
                    foreach (var n in new[] { "Merkur", "Venus", "Mars", "Jupiter", "Saturn", "Uranus", "Neptun", "Pluto" })
                    {
                        double jd = PrimSieb.Solar.Astro.ToJd(date);
                        var g = PrimSieb.Solar.Ephem.Abs(C(n), jd) - PrimSieb.Solar.Ephem.Abs(C("Erde"), jd);
                        // geozentrisch äquatorial (RA/Dec) zum Vergleich mit Jahrbüchern
                        double ce = Math.Cos(PrimSieb.Solar.Astro.Obliquity), se = Math.Sin(PrimSieb.Solar.Astro.Obliquity);
                        double x = g.X, y = g.Y * ce - g.Z * se, z = g.Y * se + g.Z * ce;
                        double ra = (Math.Atan2(y, x) / PrimSieb.Solar.Astro.Deg + 360) % 360 / 15, dec = Math.Atan2(z, Math.Sqrt(x * x + y * y)) / PrimSieb.Solar.Astro.Deg;
                        W(string.Format(ic, "{0,-8} RA {1:0.000} h  Dec {2:+0.00;-0.00}°  Abstand {3:0.0000} AE", n, ra, dec, g.Len / PrimSieb.Solar.Astro.AU));
                    }
                    break;
                }
                case "--solarshot":
                {
                    // Sonnensystem-Testbild: --solarshot date=2026-08-12T17:46 target=Erde dist=30000 yaw=0.8 pitch=0.3 expo=0 dots=2 spp=2 name=x datei
                    var kv = args.Skip(1).Take(args.Length - 2).Select(a => a.Split('=', 2)).Where(q => q.Length == 2).ToDictionary(q => q[0], q => q[1]);
                    var ic = System.Globalization.CultureInfo.InvariantCulture;
                    double D(string k, double d) => kv.TryGetValue(k, out var v) ? double.Parse(v, ic) : d;
                    string dir = Path.GetDirectoryName(Path.GetFullPath(outFile))!;
                    var sc = new PrimSieb.Solar.SolarScene();
                    var date = kv.TryGetValue("date", out var ds)
                        ? DateTime.Parse(ds, ic, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal) : DateTime.UtcNow;
                    sc.Jd = PrimSieb.Solar.Astro.ToJd(date); sc.Paused = true;
                    string target = kv.TryGetValue("target", out var tg) ? tg : "Erde";
                    var body = PrimSieb.Solar.SolarCatalog.Find(target) ?? throw new ArgumentException("Unbekanntes Ziel: " + target);
                    sc.Jump(body.Index, D("dist", double.NaN), kv.ContainsKey("yaw") ? D("yaw", 0) : sc.SunYaw(body.Index) + D("syaw", 0.6), D("pitch", 0.3));
                    sc.ExposureBias = D("expo", 0); sc.DotMode = (int)D("dots", 2); sc.ShowSmallOrbits = D("klein", 0) > 0;
                    int w = (int)D("w", 1280) / 4 * 4, h = (int)D("h", 720) / 4 * 4;
                    using var sr = new PrimSieb.Singularity.SingRenderer(-1, false);
                    sr.Resize(w, h, false);
                    if (D("tex", 1) > 0 && PrimSieb.Solar.SolarTextures.Wait() is { } stx) sr.UploadSolarTextures(stx);
                    var img = new byte[sr.OutW * sr.OutH * 4];
                    PrimSieb.Singularity.SingScene Frame()
                    {
                        var s = PrimSieb.Solar.SolarScene.NewLook();
                        s.Samples = (int)D("spp", 2);
                        lock (sc.Lock) sc.Frame(sr, s, 1.0, sr.OutW, sr.OutH, false);
                        return s;
                    }
                    if (D("stand", 0) > 0)
                    {
                        // Standpunkt: stand=1 [alt=km] [lookat=Name] [turn=Grad] [tilt=Grad]
                        if (kv.ContainsKey("slat")) sc.StandAt(body.Index, D("slat", 0), D("slon", 0), D("az", 180), D("el", 30)); else sc.StandOn(body.Index);
                        if (kv.ContainsKey("alt")) sc.SetAltitude(D("alt", 0.3));
                        Frame();
                        if (kv.TryGetValue("lookat", out var la)) { sc.LookAt(PrimSieb.Solar.SolarCatalog.Find(la).Index); Frame(); }
                        sc.TurnView(D("turn", 0), D("tilt", 0));
                    }
                    for (int i = 0; i < 3; i++) sr.Render(Frame(), img);
                    var swr = Stopwatch.StartNew();
                    for (int i = 0; i < 4; i++) sr.Render(Frame(), img);
                    double msFrame = swr.Elapsed.TotalMilliseconds / 4;
                    SavePng(img, sr.OutW, sr.OutH, Path.Combine(dir, (kv.TryGetValue("name", out var nm) ? nm : "solar") + ".png"));
                    if (D("debug", 0) > 0) { sc.DebugDots = new(); Frame(); foreach (var l in sc.DebugDots) W(l); }
                    W($"{body.Name} {date:yyyy-MM-dd HH:mm} · {msFrame:F0} ms/Bild · Punkte {sr.SolarDotCount} · Floats {sr.SolarLen}");
                    break;
                }
                case "--lifesegs":
                {
                    // Phasenliste für Prüfraster: --lifesegs m=1 z=0.014 rot=0.1 datei  → Index;Name;Look;Gruppe;R;T;L
                    var kv = args.Skip(1).Take(args.Length - 2).Select(a => a.Split('=')).Where(q => q.Length == 2).ToDictionary(q => q[0], q => q[1]);
                    double D(string k, double d) => kv.TryGetValue(k, out var v) ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : d;
                    var sm = new PrimSieb.StarLife.StellarModel(D("m", 1), D("z", 0.014), D("rot", 0.1), 1, 1, D("comp", 0), D("sep", 0));
                    var ic = System.Globalization.CultureInfo.InvariantCulture;
                    for (int k = 0; k < sm.Segs.Count; k++)
                    {
                        var s = sm.Segs[k]; var a = sm.At(k + 0.5);
                        // größter Radius der Phase (für Prüfung gegen Entwicklungsspuren)
                        double rMax = Enumerable.Range(0, 41).Max(j => sm.At(k + j / 40.0 * 0.999).R);
                        W(string.Format(ic, "{0};{1};{2};{3};{4:G3};{5:0};{6:G3};{7:G3};{8:G3}", k, s.Name, s.Look, s.Group, a.R, a.T, a.L, rMax, a.M));
                    }
                    W("# " + sm.Ending + (sm.Stripped ? $" | Roche {sm.RocheR:G3} R☉" : "") + (sm.Bipolar ? " | bipolar" : ""));
                    break;
                }
                case "--lifetrack":
                {
                    // Verlauf in feinen Schritten (Sprung-/Knickprüfung): --lifetrack m=1 n=600 datei → u;Phase;L;T;R;M;Schalen(innerste Grenze)
                    var kv = args.Skip(1).Take(args.Length - 2).Select(a => a.Split('=')).Where(q => q.Length == 2).ToDictionary(q => q[0], q => q[1]);
                    double D(string k, double d) => kv.TryGetValue(k, out var v) ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : d;
                    var sm = new PrimSieb.StarLife.StellarModel(D("m", 1), D("z", 0.014), D("rot", 0.1), 1, 1, D("comp", 0), D("sep", 0));
                    var ic = System.Globalization.CultureInfo.InvariantCulture;
                    int n = (int)D("n", 600);
                    for (int j = 0; j <= n; j++)
                    {
                        double u = j * (sm.Segs.Count - 1e-6) / n;
                        var a = sm.At(u);
                        string sh = string.Join("|", a.Onion.Select(o => $"{o.Main}:{o.MassFrac:0.###}{(o.Burning ? "*" : "")}"));
                        W(string.Format(ic, "{0:0.0000};{1};{2:G4};{3:0};{4:G4};{5:G4};{6}", u, sm.Segs[a.Seg].Name, a.L, a.T, a.R, a.M, sh));
                    }
                    break;
                }
                case "--starlife":
                    foreach (double zz in new[] { 0.014, 0.002, 1e-5 })
                        foreach (double mm in new[] { 0.05, 0.1, 0.3, 0.8, 1, 2, 3, 5, 7.5, 9, 12, 15, 20, 25, 30, 40, 60, 100, 150, 250 })
                        {
                            var sm = new PrimSieb.StarLife.StellarModel(mm, zz, 0.1);
                            var msg = sm.Segs.FirstOrDefault(x => x.Name == "Hauptreihe");
                            W($"Z={zz,-7} M={mm,6}: HR {(msg != null ? PrimSieb.StarLife.StellarModel.Fmt(msg.Years) : "-"),-18} L0={PrimSieb.StarLife.StellarModel.LZams(mm, zz),10:G3}  → {sm.Ending}");
                        }
                    foreach (double rr in new[] { 0.0, 0.7 }) { var sm = new PrimSieb.StarLife.StellarModel(40, 0.002, rr); W($"40 M☉, Z=0,002, Rot {rr}: {sm.Ending}"); }
                    break;
                case "--hero":
                    PrimSieb.Ui.SpaceFlight.RenderHero(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outFile))!, "hero.png"));
                    break;
                case "--singshot":
                {
                    // Einzelbild mit Parametern: --singshot name=x dist=30 yaw=0.6 pitch=0.12 spin=0 q=1 spp=4 part=1 post=0 neural=0 w=1920 h=1080 datei
                    var kv = args.Skip(1).Take(args.Length - 2).Select(a => a.Split('=')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
                    double D(string k, double d) => kv.TryGetValue(k, out var v) ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : d;
                    string dir = Path.GetDirectoryName(Path.GetFullPath(outFile))!;
                    using var sr = new PrimSieb.Singularity.SingRenderer();
                    int w = (int)D("w", 1920), h = (int)D("h", 1080);
                    sr.Resize(w, h, D("neural", 0) > 0, D("scale", 1));
                    var sc = new PrimSieb.Singularity.SingScene
                    {
                        Samples = (int)D("spp", 4), Quality = (int)D("q", 1), Spin = D("spin", 0), Time = D("t", 40), Particles = D("part", 1) > 0,
                        Jet = D("jet", 0), Belt = D("belt", 1) > 0, Exposure = D("exp", 1), Fov = (float)D("fov", 55), Density = D("dens", 1), Glow = D("glow", 1),
                    };
                    if (D("post", 1) == 0) { sc.Bloom = 0; sc.Flare = 0; sc.Streak = 0; sc.Chroma = 0; sc.Grain = 0; sc.Vignette = 0; }
                    sc.Bloom = D("bloom", sc.Bloom); sc.Flare = D("flare", sc.Flare); sc.Streak = D("streak", sc.Streak); sc.Chroma = D("chroma", sc.Chroma);
                    sc.Grain = D("grain", sc.Grain); sc.Vignette = D("vig", sc.Vignette); sc.BloomThreshold = D("thr", sc.BloomThreshold);
                    sc.Orbit(D("dist", 30), D("yaw", 0.6), D("pitch", 0.12));
                    // Szenen: mode=1 Riesenstern (kind=0 rot/1 blau, prog=0…1), mode=2 Pulsar Lich (ph = Drehphase)
                    sc.Mode = (int)D("mode", 0); sc.GiantKind = (int)D("kind", 0);
                    sc.DiskThick = D("thick", 1); sc.Grid = D("grid", 0) > 0; sc.DiskOuter = 18 / D("mass", 1); if (sc.Mode == 0) { sr.HydroMass = D("mass", 1); sc.DiskOuter = 19 / D("mass", 1); } if (D("dop", 1) == 0) sc.Doppler = false;
                    PrimSieb.Singularity.GiantStar gsShot = null;
                    if (sc.Mode == 1)
                    {
                        var g = gsShot = new PrimSieb.Singularity.GiantStar(sc.GiantKind) { Tau = D("prog", 0.2) * PrimSieb.Singularity.GiantStar.Total, Particles = D("pstar", 1) > 0 };
                        g.Hydro = D("hydro", 1) > 0; g.Amount = sc.Density; sr.HydroAmount = sc.Density; int nh = 0; g.Fill(sr.Objects, sr.Hot, ref nh, sc.Time, PrimSieb.Singularity.SingScene.Isco(sc.Spin)); sr.HotCount = nh; if (g.Hydro) { g.FillHydro(sr); sc.DiskOuter = Math.Max(sc.DiskOuter, 64 / g.MassFactor * 0.8); } g.FillKnots(sr.Knots, g.MassFactor);
                        g.FillParticles(sr);
                        sc.Glow *= g.GlowBoost; sc.Temperature *= g.TempBoost;
                        sc.DiskOuter = g.Hydro ? 64 / g.MassFactor * 0.95 : g.DiskOuter; sc.Density *= g.Hydro ? 1 : g.DensityBoost; sc.Jet = Math.Max(sc.Jet, g.JetOut); sc.CamPos /= (float)g.MassFactor; sc.CamTarget /= (float)g.MassFactor;
                        W($"{g.KindName}: {g.Phase} · {g.Info}");
                        if (kv.ContainsKey("nostream")) sr.Objects[4 * 4 + 3] = 0;
                        if (kv.ContainsKey("nohalo")) { sr.Objects[4 * 3 + 2] = 0; sr.Objects[4 * 6 + 1] = 0; }
                        if (kv.ContainsKey("nostar")) sr.Objects[3] = 0;
                        if (kv.ContainsKey("nodes"))
                        {
                            var ob = sr.Objects; int nn = (int)ob[4 * 4 + 3];
                            for (int i = 0; i < nn; i++) { int b = 4 * (8 + 3 * i); W($"Knoten {i}: ({ob[b]:F1}, {ob[b + 2]:F1}) r={Math.Sqrt(ob[b] * ob[b] + ob[b + 2] * ob[b + 2]):F1} w={ob[b + 3]:F2} dens={ob[b + 7]:F3} T={ob[b + 8]:F0}"); }
                            W($"Stern ({ob[0]:F1}, {ob[2]:F1}) R={ob[3]:F1}, Hülle ({ob[20]:F1}, {ob[22]:F1}) r={ob[23]:F1}");
                        }
                    }
                    sc.PulsarField = D("pfield", 1) > 0; sc.PulsarWind = D("pwind", 1) > 0; sc.PulsarPlanets = D("pplan", 1) > 0;
                    PrimSieb.Singularity.Pulsar.BeamStrength = D("pbeam", 1);
                    if (D("ship", 0) > 0)
                    {
                        sc.Ship = true; sc.ShipCam = (int)D("shipcam", 0);
                        var st = PrimSieb.Singularity.Ship.At(sc.Time + 0.02 * D("frames", 8));
                        var q = System.Numerics.Quaternion.CreateFromAxisAngle(st.Up, (float)D("yaw", 0.3));
                        if (sc.ShipCam == 1) { var cdir = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(System.Numerics.Vector3.Normalize(st.Pos) + st.Up * (float)D("pitch", 0.2), q)); sc.CamPos = st.Pos + cdir * (float)D("dist", 0.5); sc.CamTarget = st.Pos; }
                        if (sc.ShipCam == 2) { var eye = st.Pos + st.Fwd * 0.095f; sc.CamPos = eye; sc.CamTarget = eye + System.Numerics.Vector3.Transform(System.Numerics.Vector3.Normalize(-st.Pos), q); }
                    }
                    sc.Focus = (int)D("focus", 0);
                    if (sc.Focus > 0) sc.Orbit(D("dist", 30), D("yaw", 0.6), D("pitch", 0.12), sc.FocusCenter(sc.Time + 0.02 * D("frames", 8)));
                    if (sc.Mode == 2) new PrimSieb.Singularity.Pulsar { Phase = D("ph", 0.5) }.Fill(sr.Objects, sc);
                    var img = new byte[w * h * 4];
                    sc.Hydro = D("hydro", 1) > 0; sc.HydroLevel = (int)D("hres", 0);
                    if (sc.Hydro && D("evolve", 0) > 0) sr.AdvanceHydro(sc, D("evolve", 0));      // Gasströmung vorspulen (r_s/c)
                    if (kv.ContainsKey("hdump"))
                    {
                        var hd = sr.ReadHydro(); int NR = sr.HydroNR, NP = sr.HydroNP;
                        double dx = Math.Log(64 / sr.HydroRMin) / NR, tot = 0;
                        for (int i = 0; i < NR; i += 12)
                        {
                            double r = sr.HydroRMin * Math.Exp((i + 0.5) * dx), mx = 0, sum = 0; int jm = 0;
                            for (int j = 0; j < NP; j++) { double S = hd[(i * NP + j) * 4]; sum += S; if (S > mx) { mx = S; jm = j; } }
                            W($"r={r:F1}: Ø Σ {sum / NP:G3}, max {mx:G3} bei φ={(jm + 0.5) * 2 * Math.PI / NP - Math.PI:F2}");
                        }
                        W($"Stern bei ({sr.StarX:F1},{sr.StarZ:F1}) φ={Math.Atan2(sr.StarZ, sr.StarX):F2}, Quellen {sr.HydroInjCount}: {sr.HydroInj[0]:F1},{sr.HydroInj[1]:F1} v=({sr.HydroInj[2]:F3},{sr.HydroInj[3]:F3}) Rate {sr.HydroInj[4]:G3}");
                    }
                    if (gsShot != null && kv.ContainsKey("live"))
                    {
                        // wie im Programm: Ablauf läuft Bild für Bild (0,12 je Bild) bis prog, Strömung und Teilchen laufen mit
                        double target = gsShot.Tau; gsShot.SetKind(sc.GiantKind); var bs = sc.Clone(); int nl = 0;
                        while (gsShot.Tau < target)
                        {
                            gsShot.Tau = Math.Min(target, gsShot.Tau + 0.12 * D("speed", 1));
                            var s2 = bs.Clone(); s2.Time = bs.Time + 0.12 * nl++;
                            int nh2 = 0; gsShot.Fill(sr.Objects, sr.Hot, ref nh2, s2.Time, PrimSieb.Singularity.SingScene.Isco(s2.Spin)); sr.HotCount = nh2;
                            gsShot.FillKnots(sr.Knots, gsShot.MassFactor); gsShot.FillParticles(sr); gsShot.FillHydro(sr);
                            s2.Glow *= gsShot.GlowBoost; s2.Temperature *= gsShot.TempBoost; s2.DiskOuter = 64 / gsShot.MassFactor * 0.95;
                            s2.CamPos /= (float)gsShot.MassFactor; s2.CamTarget /= (float)gsShot.MassFactor; s2.Samples = 1;
                            sr.Render(s2, (nl % 200) == 0 ? img : null);
                            sc.Time = s2.Time; sc.Glow = s2.Glow; sc.Temperature = s2.Temperature; sc.DiskOuter = s2.DiskOuter; sc.CamPos = s2.CamPos; sc.CamTarget = s2.CamTarget;
                        }
                        W($"live: {nl} Bilder bis Ablauf {gsShot.Progress:P0}, Zufluss {sr.LastInflow:G3}");
                        var hd = sr.ReadHydro(); int NR = sr.HydroNR, NP = sr.HydroNP; long nan = 0; double mxS = 0, mnE = 1e30;
                        for (int i = 0; i < NR * NP; i++) { float S0 = hd[4 * i], E0 = hd[4 * i + 3]; if (!float.IsFinite(S0) || !float.IsFinite(E0) || !float.IsFinite(hd[4 * i + 1]) || !float.IsFinite(hd[4 * i + 2])) nan++; else { mxS = Math.Max(mxS, S0); mnE = Math.Min(mnE, E0 / Math.Max(S0, 1e-9)); } }
                        double dx = Math.Log(64 / sr.HydroRMin) / NR;
                        for (int i = 0; i < NR; i += 16) { double r = sr.HydroRMin * Math.Exp((i + 0.5) * dx), sum = 0, mx = 0; for (int j = 0; j < NP; j++) { double S0 = hd[(i * NP + j) * 4]; if (double.IsFinite(S0)) { sum += S0; mx = Math.Max(mx, S0); } } W($"  r={r:F1}: Ø Σ {sum / NP:G3}, max {mx:G3}"); }
                        W($"Strömung: ungültige Zellen {nan}, max Σ {mxS:G3}, min e {mnE:G3}");
                    }
                    var swShot = Stopwatch.StartNew(); int nShot = (int)D("frames", 8);
                    for (int i = 0; i < nShot; i++) { if (i == nShot / 2) swShot.Restart(); sc.Time += D("dt", 0.02); gsShot?.FillParticles(sr); sr.Render(sc, img); }
                    if (nShot >= 20) W($"Zeit je Bild (zweite Hälfte): {swShot.Elapsed.TotalMilliseconds / (nShot - nShot / 2):F1} ms");
                    sr.Render(sc, img);
                    string name = kv.TryGetValue("name", out var nm) ? nm : "shot";
                    SavePng(img, w, h, Path.Combine(dir, $"{name}.png"));
                    W($"{name}: {sr.LastSteps / 1e6:F0} Mio Schritte, {sr.LastSamples} spp, Gerät: {sr.Device.DeviceRemovedReason}");
                    if (kv.ContainsKey("debug")) W(sr.DebugBuffers());
                    W($"Zufluss ins Loch {sr.LastInflow:G4} je r_s/c, Jet-Teilchen je Bild {sr.LastJetSpawn}");
                    if (kv.ContainsKey("jetdbg")) W(sr.DebugJets());
                    if (sc.Mode == 1) W($"Teilchen-Volumen {sr.Star.BoxMin} … {sr.Star.BoxMax}, gemessen {sr.Star.Measured}: {sr.Star.MeasuredMin} … {sr.Star.MeasuredMax}, Zufluss {sr.LastInflow:G3}, Jet-Teilchen/Bild {sr.LastJetSpawn}");
                    break;
                }
                case "--sing":
                {
                    // Neuer Renderer: Physik-Kontrolle, Standbilder aus mehreren Blickwinkeln, Volllast-Messung
                    SensorHub.Instance.Start();
                    string dir = Path.GetDirectoryName(Path.GetFullPath(outFile))!;
                    var swi = Stopwatch.StartNew();
                    using var sr = new PrimSieb.Singularity.SingRenderer();
                    W($"Gerät: {sr.AdapterName} · RT {sr.Rt} · Aufbau {swi.Elapsed.TotalSeconds:F1} s · Netz: {(sr.NeuralAvailable ? "ja" : "nein")}");
                    var chk = sr.Check();
                    W($"Physik ok={chk.ok}: {chk.text}");
                    bool neural = args.Contains("neural");
                    int w = 1920, h = 1080;
                    sr.Resize(w, h, neural);
                    W($"Intern {sr.InW} × {sr.InH} → {sr.OutW} × {sr.OutH}, Netz aktiv: {sr.NeuralActive} ({sr.NeuralInfo})");
                    var img = new byte[w * h * 4];
                    void Still(string name, PrimSieb.Singularity.SingScene sc, int frames)
                    {
                        var t0 = Stopwatch.StartNew();
                        for (int i = 0; i < frames + 1; i++) { sc.Time += 0.05; sr.Render(sc, img); }
                        W($"{name}: {frames / t0.Elapsed.TotalSeconds:F1} FPS, {sr.LastSteps / 1e6:F0} Mio Schritte/Bild, {sr.LastRayQueries / 1e6:F1} Mio RQ/Bild, {sr.LastSamples} Strahlen/Px");
                        SavePng(img, w, h, Path.Combine(dir, $"sing_{name}.png"));
                    }
                    var s = new PrimSieb.Singularity.SingScene { Samples = 4, Time = 40, Bloom = 0, Flare = 0, Streak = 0, Chroma = 0, Grain = 0, Vignette = 0 };
                    s.Orbit(30, 0.6, 0.12); Still("roh", s, 6);
                    if (args.Contains("roh")) break;
                    s = new PrimSieb.Singularity.SingScene { Samples = 4, Time = 40 };
                    s.Orbit(30, 0.6, 0.12); Still("standard", s, 12);
                    s = new() { Samples = 4, Time = 40 }; s.Orbit(26, 1.3, 0.03); Still("flach", s, 12);
                    s = new() { Samples = 4, Time = 40, Spin = 0.99, Fov = 45 }; s.Orbit(30, 0.6, 0.09); Still("kerr", s, 12);
                    s = new() { Samples = 4, Time = 40, Jet = 1 }; s.Orbit(60, 0.9, 0.35); Still("jets_weit", s, 12);
                    s = new() { Samples = 4, Time = 40 }; s.Orbit(9, 2.0, 0.02); Still("in_scheibe", s, 12);
                    s = new() { Samples = 4, Time = 40, Quality = 2 }; s.Orbit(38, 0.3, 0.22); Still("guertel", s, 12);
                    // Volllast
                    var fl = new PrimSieb.Singularity.SingScene { FullLoad = true, Jet = 1, Time = 40 };
                    for (int i = 0; i < 60; i++) { fl.Orbit(28, 0.6 + i * 0.003, 0.12); fl.Time += 0.05; sr.Render(fl, img); }
                    SensorHub.Instance.BeginRecording();
                    var tf = Stopwatch.StartNew(); int n = 0; long st = 0;
                    while (tf.Elapsed.TotalSeconds < 12) { fl.Orbit(28, 0.6 + n * 0.003, 0.12); fl.Time += 0.05; long r0 = sr.Render(fl, null); if (r0 > 0) st += r0; n++; }
                    var sens = SensorHub.Instance.EndRecording();
                    var ls = SensorHub.Instance.Latest;
                    W($"Volllast: {n / tf.Elapsed.TotalSeconds:F1} FPS, {st / tf.Elapsed.TotalSeconds / 1e9:F1} Mrd Schritte/s, {sr.LastSamples} Strahlen/Px, GPU Ø {sens.gpuW:F0} W, Last {ls.GpuLoad:F0} %, Takt {ls.GpuClock:F0} MHz, {sens.gpuTmax:F0} °C");
                    break;
                }
                case "--pi":
                    foreach (var d in args[1].Split(',').Select(int.Parse))
                    {
                        var r = PrimSieb.MathLab.PiCalc.Compute(d, null, CancellationToken.None);
                        W($"π {d:N0} Stellen: {r.Seconds:F2} s (Reihe {r.SeriesSeconds:F2} s, Rest {r.FinalSeconds:F2} s), geprüft={r.Verified}  {r.Check}");
                        W($"   Anfang 3,{r.Fraction[..50]}  … Ende {r.Fraction[^20..]}");
                    }
                    break;
                case "--cpuai":
                    foreach (bool wide in new[] { true, false })
                    {
                        CpuGemm.PreferWide = wide;
                        var r = CpuGemm.Run("fp32", true, 2048, 4, () => false, null);
                        W($"fp32 SIMD wide={wide}: {r.Tops * 1000:F1} GFLOPS ok={r.Verified} {r.Error}");
                        r = CpuGemm.Run("int8", true, 2048, 4, () => false, null);
                        W($"int8 SIMD wide={wide}: {r.Tops * 1000:F1} GOPS ok={r.Verified} {r.Error}");
                    }
                    foreach (var (p, s) in new[] { ("fp32", false) })
                    {
                        var r = CpuGemm.Run(p, s, 2048, 4, () => false, null);
                        W($"{p} simd={s}: {r.Tops * 1000:F1} G(FL)OPS ok={r.Verified} {r.Error}");
                    }
                    break;
                case "--bench":
                {
                    var cfg = AppConfig.Load();
                    cfg.Mode = "benchmark"; cfg.Device = args[1]; cfg.ShortTest = int.Parse(args[2]) < Jobs.BenchSeconds;
                    cfg.SaveDir = Path.GetDirectoryName(Path.GetFullPath(outFile))!;
                    var ctl = new JobControl();
                    var r = Jobs.Run(cfg, ctl);
                    while (ctl.Log.TryDequeue(out var l)) W(l);
                    W($"Fehler: {r.Error}\nØ {r.AvgRate:F1} Mio/s, Zahlen {r.Numbers}, π {r.Count}, gültig {r.Valid} ({string.Join(";", r.Reasons)})");
                    break;
                }
                case "--ai":
                    foreach (var a in DmlBench.Adapters()) W("Adapter: " + a);
                    foreach (var prec in new[] { "fp16", "fp32", "int8" })
                        foreach (bool mu in new[] { true, false })
                        {
                            var r = DmlBench.Run(0, prec, mu, 4096, 3, () => false, null);
                            W($"{prec} {(mu ? "Matrix-Einheiten" : "Shader")}: {r.Tops:F2} T(FL)OPS, geprüft {r.Verified}, {r.Error}");
                        }
                    break;
            }
        }
        catch (Exception ex) { W("AUSNAHME: " + ex); }
        File.WriteAllText(outFile, sb.ToString());
        return 0;
    }

    public static void SaveJpg(byte[] bgra, int w, int h, string path, int quality)
    {
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, bgra, w * 4);
        var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = quality };
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
    public static void SavePng(byte[] bgra, int w, int h, string path)
    {
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, bgra, w * 4);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    static void Correctness(Action<string> W)
    {
        // CPU gegen Brute-Force
        var rnd = new Random(1);
        var bp = new BasePrimes();
        var sv = new CpuSiever(1 << 20);
        bool IsPrime(long n) { if (n < 2) return false; for (long d = 2; d * d <= n; d++) if (n % d == 0) return false; return true; }
        int bad = 0;
        var ranges = new List<(long, long)> { (0, 100), (0, 2), (0, 3), (1, 3), (2, 3), (3, 4), (0, 1000), (990, 5000) };
        for (int i = 0; i < 300; i++) { long a = rnd.NextInt64(0, 2_000_000); ranges.Add((a, a + rnd.Next(1, 5000))); }
        foreach (var (lo, hi) in ranges)
        {
            var r = sv.Sieve(lo, hi, bp.Ensure(hi));
            var got = new List<long>();
            SieveMath.BitsToPrimes(lo, hi, System.Runtime.InteropServices.MemoryMarshal.AsBytes(sv.Bits.AsSpan()), r.NBits, got.Add);
            var exp = new List<long>();
            for (long x = lo; x < hi; x++) if (IsPrime(x)) exp.Add(x);
            if (r.Count != exp.Count || !got.SequenceEqual(exp) || r.Last != (exp.Count > 0 ? exp[^1] : 0)) { bad++; W($"CPU FALSCH {lo}-{hi}"); }
        }
        W($"CPU Brute-Force: {ranges.Count - bad}/{ranges.Count} ok");

        // π(10^9) CPU-Einzelthread + Tempo
        var sw = Stopwatch.StartNew();
        long tot = 0;
        for (int i = 0; i < 100; i++) tot += sv.Sieve(i * 10_000_000L, (i + 1) * 10_000_000L, bp.Ensure((i + 1) * 10_000_000L)).Count;
        W($"CPU 1 Thread π(1e9) = {tot} {(tot == 50_847_534 ? "OK" : "FALSCH")}  {1e9 / sw.Elapsed.TotalSeconds / 1e6:F0} Mio/s");

        // GPU gegen CPU
        foreach (var dev in ClDevice.All()) W($"OpenCL: {dev}  CU={dev.ComputeUnits} Local={dev.LocalMem} WG={dev.MaxWorkGroup}");
        var d = ClDevice.Find("");
        if (d != null)
        {
            using var g = new GpuSiever(d, 32768, 512);
            var primes = bp.Ensure(2_000_000_000_000_000);
            g.SetPrimes(primes);
            var segs = new List<(long, long)> { (0, 100), (0, 1000), (1, 3), (990, 5000), (12345, 99999) };
            for (int i = 0; i < 60; i++) { long a = rnd.NextInt64(0, 1_000_000_000_000_000); segs.Add((a, a + rnd.Next(1, 4_000_000))); }
            var arr = segs.ToArray();
            var bits = new byte[arr.Length][];
            var res = g.Collect(g.Enqueue(0, arr, true), bits);
            int gbad = 0;
            var big = new CpuSiever(1 << 23);
            for (int i = 0; i < arr.Length; i++)
            {
                var (lo, hi) = arr[i];
                var c = big.Sieve(lo, hi, primes);
                var p1 = new List<long>(); var p2 = new List<long>();
                SieveMath.BitsToPrimes(lo, hi, bits[i], res[i].NBits, p1.Add);
                SieveMath.BitsToPrimes(lo, hi, System.Runtime.InteropServices.MemoryMarshal.AsBytes(big.Bits.AsSpan()), c.NBits, p2.Add);
                if (c.Count != res[i].Count || c.Last != res[i].Last || !p1.SequenceEqual(p2)) { gbad++; W($"GPU FALSCH {lo}-{hi}: {res[i].Count} vs {c.Count}"); }
            }
            W($"GPU gegen CPU: {arr.Length - gbad}/{arr.Length} ok");
            var s2 = Enumerable.Range(0, 1000).Select(i => (i * 10_000_000L, (i + 1) * 10_000_000L)).ToArray();
            g.Collect(g.Enqueue(0, s2.Take(100).ToArray(), false));
            sw.Restart();
            long gt = 0;
            for (int b = 0; b < 5; b++) foreach (var r in g.Collect(g.Enqueue(b % 2, s2.Skip(b * 200).Take(200).ToArray(), false))) gt += r.Count;
            W($"GPU π(1e10) = {gt} {(gt == 455_052_511 ? "OK" : "FALSCH")}  {1e10 / sw.Elapsed.TotalSeconds / 1e9:F1} Mrd/s");
        }

        // Bereich über die Engine (hybrid)
        foreach (var devName in new[] { "cpu", "gpu", "hybrid" })
        {
            var cfg = new AppConfig { Mode = "bereich", Device = devName, RangeStart = 1_000_000_000_000, RangeEnd = 1_001_000_000_000, SaveDir = Path.GetTempPath() };
            var r = Jobs.Run(cfg, new JobControl());
            W($"Bereich {devName}: π = {r.Count} erste {r.First} letzte {r.Last} {r.Error}");
        }
        W("Miller-Rabin: " + NumberTheory.Check("2^127-1") + " | " + NumberTheory.Check("561") + " | " + NumberTheory.Check("M4423") + " | " + NumberTheory.Check("M4421"));
    }
}

public static class SensorTest
{
    public static void Run(Action<string> W)
    {
        var h = SensorHub.Instance;
        h.Start();
        for (int i = 0; i < 5; i++)
        {
            Thread.Sleep(1100);
            var s = h.Latest;
            W($"CPU: {s.CpuTemp}°C {s.CpuClock} MHz {s.CpuPower} W Last {s.CpuLoad:F0}% [{s.CpuSource}] | GPU: {s.GpuTemp}°C {s.GpuClock} MHz {s.GpuPower} W VRAM {s.GpuMemTemp}°C Lüfter {s.GpuFan} [{s.GpuSource}]  admin={h.IsAdmin} lhm={h.LhmActive} {h.Status} IGCL: {IgclGpu.Diag2}");
        }
    }
}

public static partial class SelfTestExt { }
