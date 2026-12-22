using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PrimSieb.Core;

public sealed record Segment(long Idx, long Lo, long Hi, long Count, long Last, byte[] Bits, long NBits, bool Gpu);

/// <summary>Gemeinsamer atomarer Segment-Zähler. Segment i = [start + i*S, start + (i+1)*S).</summary>
public sealed class WorkQueue
{
    readonly object _lk = new();
    public readonly long Start, Seg;
    public readonly long? End;
    readonly long _nseg;
    long _next;
    public volatile bool Closed;

    public WorkQueue(long start, long? end, long seg)
    {
        Start = start; End = end; Seg = seg;
        _nseg = end is long e ? Math.Max(0, (e - start + seg - 1) / seg) : long.MaxValue;
    }

    public bool Take(int n, out long first, out int count)
    {
        lock (_lk)
        {
            first = _next; count = 0;
            if (Closed) return false;
            long cnt = Math.Min(n, _nseg - _next);
            if (cnt <= 0) return false;
            if (Bounds(_next + cnt - 1).hi > SieveMath.MaxN) { Closed = true; return false; }
            count = (int)cnt;
            _next += cnt;
            return true;
        }
    }

    public void Close() { lock (_lk) Closed = true; }

    public (long lo, long hi) Bounds(long i)
    {
        long lo = Start + i * Seg, hi = lo + Seg;
        if (End is long e) hi = Math.Min(hi, e);
        return (lo, hi);
    }
}

/// <summary>
/// Verteilt Segmente auf CPU-Threads und GPU und liefert sie sortiert nach Startwert.
/// Die GPU wird von einem eigenen Thread gefüttert (2 Batches in der Queue = Double-Buffering),
/// die Batchgröße passt sich an (~150 ms pro Batch).
/// </summary>
public sealed class Engine
{
    public readonly WorkQueue Wq;
    readonly string _device;
    readonly int _threads;
    readonly bool _wantBits;
    readonly GpuSiever _gpu;
    readonly double _batchSeconds;
    readonly BasePrimes _base = new();
    readonly BlockingCollection<object> _results = new();
    volatile bool _abort;
    public long CpuNumbers, GpuNumbers;
    long _done;
    /// <summary>Fertig gerechnete Zahlen (auch noch nicht einsortierte) – Basis für die Momentan-Rate.</summary>
    public long DoneNumbers => Interlocked.Read(ref _done);

    public Engine(long start, long? end, long seg, string device, int threads, bool wantBits,
                  GpuSiever gpu, double batchSeconds = 0.15)
    {
        Wq = new WorkQueue(start, end, seg);
        _device = device; _threads = Math.Max(1, threads); _wantBits = wantBits;
        _gpu = gpu; _batchSeconds = batchSeconds;
        if (device != "cpu" && gpu == null) throw new InvalidOperationException("Keine GPU verfügbar.");
    }

    /// <summary>Keine neuen Segmente mehr ausgeben, laufende werden fertig gerechnet.</summary>
    public void Stop() => Wq.Close();

    void CpuWorker()
    {
        try
        {
            var sv = new CpuSiever(Wq.Seg);
            while (!_abort && Wq.Take(1, out long i, out _))
            {
                var (lo, hi) = Wq.Bounds(i);
                var r = sv.Sieve(lo, hi, _base.Ensure(hi));
                byte[] bits = null;
                if (_wantBits)
                {
                    bits = new byte[(r.NBits + 7) / 8];
                    MemoryMarshal.AsBytes(sv.Bits.AsSpan()).Slice(0, bits.Length).CopyTo(bits);
                }
                Interlocked.Add(ref _done, hi - lo);
                _results.Add(new Segment(i, lo, hi, r.Count, r.Last, bits, r.NBits, false));
            }
        }
        catch (Exception ex) { _abort = true; _results.Add(ex); }
        finally { _results.Add("done"); }
    }

    void GpuWorker()
    {
        try
        {
            int k = 8, slot = 0;
            int kMax = _gpu.MaxBatchSegments(Wq.Seg);
            var pending = new Queue<(long i0, int n, long t0, GpuSiever.Batch b)>();
            while (true)
            {
                if (pending.Count < 2 && !_abort && Wq.Take(k, out long i0, out int n))
                {
                    var segs = new (long, long)[n];
                    for (int j = 0; j < n; j++) segs[j] = Wq.Bounds(i0 + j);
                    _gpu.SetPrimes(_base.Ensure(segs[^1].Item2));
                    var b = _gpu.Enqueue(slot, segs, _wantBits);
                    slot ^= 1;
                    pending.Enqueue((i0, n, Stopwatch.GetTimestamp(), b));
                    continue;
                }
                if (pending.Count == 0) break;
                var (pi0, pn, t0, pb) = pending.Dequeue();
                var bits = _wantBits ? new byte[pn][] : null;
                var res = _gpu.Collect(pb, bits);
                double dt = Stopwatch.GetElapsedTime(t0).TotalSeconds;
                double per = dt / (pn * (pending.Count > 0 ? 2 : 1));
                if (per > 0) k = (int)Math.Clamp(0.7 * k + 0.3 * (_batchSeconds / per), 4, kMax);
                Interlocked.Add(ref _done, pb.Segs[^1].hi - pb.Segs[0].lo);
                for (int j = 0; j < pn; j++)
                {
                    var (lo, hi) = pb.Segs[j];
                    _results.Add(new Segment(pi0 + j, lo, hi, res[j].Count, res[j].Last, bits?[j], res[j].NBits, true));
                }
            }
        }
        catch (Exception ex) { _abort = true; _results.Add(ex); }
        finally { _results.Add("done"); }
    }

    public IEnumerable<Segment> Segments()
    {
        var workers = new List<ThreadStart>();
        if (_device is "gpu" or "hybrid") workers.Add(GpuWorker);
        if (_device is "cpu" or "hybrid") for (int t = 0; t < _threads; t++) workers.Add(CpuWorker);
        foreach (var w in workers)
            new Thread(w) { IsBackground = true, Name = "Sieb-Worker", Priority = ThreadPriority.AboveNormal }.Start();

        int alive = workers.Count;
        var pending = new Dictionary<long, Segment>();
        long next = 0;
        Exception error = null;
        while (alive > 0 || pending.Count > 0)
        {
            if (!_results.TryTake(out var msg, 200)) continue;
            switch (msg)
            {
                case string: alive--; break;
                case Exception ex: error ??= ex; _abort = true; Wq.Close(); break;
                case Segment s: pending[s.Idx] = s; break;
            }
            while (pending.Remove(next, out var seg))
            {
                if (seg.Gpu) GpuNumbers += seg.Hi - seg.Lo; else CpuNumbers += seg.Hi - seg.Lo;
                next++;
                yield return seg;
            }
            if (alive == 0 && pending.Count > 0) break;   // Lücke nur bei Fehler
        }
        if (error != null) throw new InvalidOperationException("Worker-Fehler: " + error.Message, error);
    }
}
