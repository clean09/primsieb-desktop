using System.Collections.Concurrent;
using System.Diagnostics;
using PrimSieb.Core;
using PrimSieb.MathLab;

namespace PrimSieb;

/// <summary>Mathe-Labor: Endlos-Modi (π immer mehr Stellen, F(n) immer größer, Fibonacci-Primzahlsuche ohne Grenze).</summary>
public partial class MainWindow
{
    /// <summary>Aufträge an die Oberfläche während eines laufenden Endlos-Laufs (werden im Timer ausgeführt).</summary>
    readonly ConcurrentQueue<Action> _mathUi = new();
    volatile bool _mathEndless;

    static long AvailableBytes()
    {
        try { return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes; } catch { return 8L << 30; }
    }

    // ------------------------------------------------------------------ π endlos
    void RunPiEndless(CancellationToken ct)
    {
        long maxDigits = Math.Clamp(AvailableBytes() / 160, 1_000_000, 64_000_000);
        MLog($"π endlos: jede Runde doppelt so viele Stellen (bis {Fmt.N(maxDigits)}, dann gleich bleibend), jede Runde wird mit der vorigen verglichen …");
        int d = 250_000, round = 0;
        string prev = null;
        bool allOk = true;
        var total = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            round++;
            int rr = round, dd = d;
            MLog($"Runde {round}: {Fmt.N(d)} Stellen …");
            PiCalc.Result r;
            try { r = PiCalc.Compute(d, (ph, f) => { _mathPhase = $"Runde {rr} · {Fmt.N(dd)} Stellen · {ph}"; _mathFrac = f; }, ct); }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            int cmp = prev == null ? 0 : Math.Max(0, prev.Length - 10);
            bool prefix = prev == null || r.Fraction.AsSpan(0, cmp).SequenceEqual(prev.AsSpan(0, cmp));
            bool ok = r.Verified && prefix;
            allOk &= ok;
            Tile("Rechenzeit", $"{r.Seconds:0.00} s");
            Tile("Stellen pro Sekunde", Fmt.Rate(d / r.Seconds / 1e6));
            Tile("Multiplikationen", Fmt.N(r.Multiplications));
            Tile("Prüfung", allOk ? $"✓ {round} Runden" : "✗ Fehler");
            MLog($"  fertig in {r.Seconds:0.00} s · {(prev == null ? "Kontrolle ✓" : prefix ? $"die ersten {Fmt.N(cmp)} Stellen stimmen mit der vorigen Runde überein ✓" : "WEICHT VON DER VORIGEN RUNDE AB ✗")} · …{r.Fraction[^30..]}");
            var frac = r.Fraction;
            var counts = new double[10];
            foreach (char c in frac) counts[c - '0']++;
            _mathUi.Enqueue(() =>
            {
                VisPiWalk.Set(frac, Math.Min(frac.Length, 3_000_000));
                VisPiFreq.Reference = frac.Length / 10.0;
                VisPiFreq.Set(counts, Enumerable.Range(0, 10).Select(i => i.ToString()).ToArray());
            });
            prev = frac;
            if (r.Seconds * 2.4 < 120 && d * 2L <= maxDigits) d *= 2;
        }
        _mathCheck = $"Endlos-Lauf: {round} Runden in {Fmt.Time(total.Elapsed.TotalSeconds)}, zuletzt {Fmt.N(prev?.Length ?? 0)} Stellen – " + (allOk ? "alle Kontrollen ✓" : "Fehler ✗");
        _mathCheckOk = allOk;
        SensorHub.Instance.EndRecording();
    }

    // ------------------------------------------------------------------ Fibonacci endlos
    void RunFibEndless(CancellationToken ct)
    {
        long maxN = Math.Clamp(AvailableBytes() / 3, 10_000_000, 4_000_000_000);
        MLog($"F(n) endlos: n verdoppelt sich jede Runde (bis {Fmt.N(maxN)}, dann gleich bleibend), jede Runde wird unabhängig geprüft …");
        long n = 1_000_000;
        int round = 0;
        bool allOk = true;
        var total = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            round++;
            int rr = round; long nn = n;
            FibCalc.Result r;
            try { r = FibCalc.Compute(n, (ph, f) => { _mathPhase = $"Runde {rr} · F({Fmt.N(nn)}) · {ph}"; _mathFrac = f; }, ct); }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            allOk &= r.Verified;
            Tile("Rechenzeit", $"{r.Seconds:0.000} s");
            Tile("Stellen von F(n)", Fmt.N(r.DigitCount));
            Tile("Stellen pro Sekunde", Fmt.Rate(r.DigitCount / Math.Max(r.Seconds, 1e-6) / 1e6));
            Tile("Prüfung", allOk ? $"✓ {round} Runden" : "✗ Fehler");
            MLog($"Runde {round}: F({Fmt.N(n)}) mit {Fmt.N(r.DigitCount)} Stellen in {r.Seconds:0.000} s {(r.Verified ? "✓" : "✗")} · {r.Head[..Math.Min(20, r.Head.Length)]}…{r.Tail[^Math.Min(20, r.Tail.Length)..]}");
            string info = $"Runde {round}: F({Fmt.N(n)}) = {r.Head[..Math.Min(16, r.Head.Length)]}…\n{Fmt.N(r.DigitCount)} Stellen";
            _mathUi.Enqueue(() => { VisFib.Info = info; VisFib.Refresh(); });
            if (r.Seconds * 2.4 < 120 && n * 2 <= maxN) n *= 2;
        }
        _mathCheck = $"Endlos-Lauf: {round} Runden in {Fmt.Time(total.Elapsed.TotalSeconds)}, zuletzt F({Fmt.N(n)}) – " + (allOk ? "alle Kontrollen ✓" : "Fehler ✗");
        _mathCheckOk = allOk;
        SensorHub.Instance.EndRecording();
    }

    void RunFibPrimesEndless(CancellationToken ct)
    {
        MLog($"Fibonacci-Primzahlen endlos: Suchbereich verdoppelt sich immer wieder, bekannte Werte bis n = {Fmt.N(FibPrimes.KnownUpTo)} werden geprüft …");
        int from = 0, limit = 5_000;
        var all = new List<int>();
        int maxDigits = 0;
        bool allOk = true;
        var total = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            int f0 = from, l0 = limit;
            FibPrimes.Result r;
            try
            {
                r = FibPrimes.Search(from, limit,
                    (k, tot) => { _mathFrac = (double)k / tot; _mathPhase = $"Bereich {Fmt.N(f0)} … {Fmt.N(l0)} · {Fmt.N(k)} / {Fmt.N(tot)}"; Tile("Rechenzeit", Fmt.Time(total.Elapsed.TotalSeconds)); },
                    (n, d) =>
                    {
                        lock (all) { all.Add(n); maxDigits = Math.Max(maxDigits, d); }
                        MLog($"Fibonacci-Primzahl: F({Fmt.N(n)}) mit {Fmt.N(d)} Stellen" + (n > FibPrimes.KnownUpTo ? "  (jenseits der geprüften Liste)" : ""));
                        Tile("Gefunden", all.Count.ToString());
                        Tile("Größte (Stellen)", Fmt.N(maxDigits));
                        lock (all) _fibFound = all.OrderBy(x => x).ToArray();
                    }, ct);
            }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            if (ct.IsCancellationRequested) break;
            allOk &= r.Verified;
            Tile("Prüfung", allOk ? "✓ korrekt" : "✗ Fehler");
            MLog($"Bereich {Fmt.N(from)} … {Fmt.N(limit)} fertig: {r.Found.Count} gefunden, {r.Check}");
            var found = _fibFound;
            _mathUi.Enqueue(() => { VisFib.Primes = found; VisFib.Info = $"{found?.Length ?? 0} Fibonacci-Primzahlen bis n = {Fmt.N(l0)}"; VisFib.Refresh(); });
            from = limit;
            if (limit > int.MaxValue / 2) break;
            limit *= 2;
        }
        _mathCheck = $"Endlos-Lauf: bis n = {Fmt.N(from)} gesucht, {all.Count} Fibonacci-Primzahlen – " + (allOk ? "alle bekannten gefunden, keine falschen ✓" : "Abweichung ✗");
        _mathCheckOk = allOk;
        SensorHub.Instance.EndRecording();
    }
}
