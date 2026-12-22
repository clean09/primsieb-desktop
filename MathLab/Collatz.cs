using System.Diagnostics;
using System.Numerics;
using PrimSieb.Core;

namespace PrimSieb.MathLab;

/// <summary>
/// Collatz-Folge (n → n/2 bzw. 3n+1) für alle Startwerte ab 1: Schritte bis zur 1 zählen,
/// Rekorde (längste Folgen) und Verteilung der Schrittzahlen sammeln.
/// Kontrolle: bekannte Rekordhalter (OEIS A006877) an den Grenzen 10^6 … 10^12.
/// 64-Bit-Überläufe (Zwischenwerte über 1,8·10^19) werden auf der CPU mit 128 Bit nachgerechnet.
/// </summary>
public sealed class Collatz : IDisposable
{
    public static readonly (long limit, long n, int steps)[] Records =
    {
        (1_000_000, 837_799, 524),
        (10_000_000, 8_400_511, 685),
        (100_000_000, 63_728_127, 949),
        (1_000_000_000, 670_617_279, 986),
        (10_000_000_000, 9_780_657_630, 1132),
        (100_000_000_000, 75_128_138_247, 1228),
        (1_000_000_000_000, 989_345_275_647, 1348),
    };

    public const int Bins = 2048;
    public readonly long[] Histogram = new long[Bins];
    public long Next = 1;                // nächster ungeprüfter Startwert
    public long BestN = 1;
    public int BestSteps;
    public readonly List<(long n, int steps)> RecordLog = new();
    public long Overflows;
    public readonly bool Gpu;

    ClRuntime _cl;
    IntPtr _bMax, _bHist, _bOvf, _bOvfCount;
    int _wg;

    const string Src = @"
#define LIMIT (0xFFFFFFFFFFFFFFFFul - 1ul) / 3ul
__kernel void collatz(const ulong base, const uint count, __global uint* gmax, __global uint* hist,
                      __global ulong* ovf, __global uint* ovfCount)
{
    __local uint lmax;
    __local uint larg;
    __local uint lhist[BINS];
    uint lid = get_local_id(0), lsz = get_local_size(0);
    if (lid == 0) { lmax = 0; larg = 0xFFFFFFFFu; }
    for (uint b = lid; b < BINS; b += lsz) lhist[b] = 0;
    barrier(CLK_LOCAL_MEM_FENCE);
    uint gid = get_global_id(0);
    uint steps = 0;
    ulong start = base + gid;
    bool valid = gid < count;
    if (valid) {
        ulong n = start;
        while (n != 1ul) {
            if (n & 1ul) {
                if (n > LIMIT) { uint k = atomic_inc(ovfCount); if (k < 4096) ovf[k] = start; valid = false; break; }
                n = 3ul * n + 1ul; steps++;
            }
            uint tz = (uint)(63 - clz(n & (0ul - n)));
            n >>= tz; steps += tz;
        }
    }
    if (valid) {
        atomic_max(&lmax, steps);
        atomic_inc(&lhist[min(steps, (uint)(BINS - 1))]);
    }
    barrier(CLK_LOCAL_MEM_FENCE);
    if (valid && steps == lmax) atomic_min(&larg, gid);
    barrier(CLK_LOCAL_MEM_FENCE);
    for (uint b = lid; b < BINS; b += lsz) if (lhist[b]) atomic_add(&hist[b], lhist[b]);
    if (lid == 0) { uint g = get_group_id(0); gmax[2 * g] = lmax; gmax[2 * g + 1] = larg; }
}";

    public Collatz(bool gpu, ClDevice dev = null)
    {
        Next = 2;                                   // 1 hat 0 Schritte
        RecordLog.Add((1, 0));
        Gpu = gpu;
        if (gpu)
        {
            _cl = new ClRuntime(dev ?? ClDevice.Find(""), Src, $"-DBINS={Bins}");
            _wg = Math.Min(256, _cl.MaxWorkGroup("collatz"));
            _bHist = _cl.Buffer(Bins * 4L);
            _bOvf = _cl.Buffer(4096 * 8L);
            _bOvfCount = _cl.Buffer(4);
        }
    }

    /// <summary>Anzahl Schritte bis 1 (exakt, mit 128 Bit).</summary>
    public static int Steps(UInt128 n)
    {
        int s = 0;
        while (n != 1)
        {
            if ((n & 1) != 0) { n = 3 * n + 1; s++; }
            int tz = (int)UInt128.TrailingZeroCount(n);
            n >>= tz; s += tz;
        }
        return s;
    }

    /// <summary>Verarbeitet count Startwerte ab Next. Gibt neue Rekorde über RecordLog aus.</summary>
    public void Batch(long count)
    {
        // nie über eine Rekordgrenze hinweg rechnen → Kontrolle bleibt exakt
        foreach (var (limit, _, _) in Records)
            if (Next < limit && Next + count > limit) { count = limit - Next; break; }
        count = Math.Min(count, uint.MaxValue - 1024);
        long start = Next;
        int localMax = 0; long localArg = 0;
        var hist = new long[Bins];
        if (Gpu)
        {
            long groups = (count + _wg - 1) / _wg;
            if (_bMax == IntPtr.Zero || _maxGroups < groups) { _bMax = _cl.Buffer(groups * 8); _maxGroups = groups; }
            _cl.Write(_bHist, new uint[Bins]);
            _cl.Write(_bOvfCount, new uint[1]);
            _cl.Arg("collatz", 0, (ulong)start); _cl.Arg("collatz", 1, (uint)count);
            _cl.Arg("collatz", 2, _bMax); _cl.Arg("collatz", 3, _bHist); _cl.Arg("collatz", 4, _bOvf); _cl.Arg("collatz", 5, _bOvfCount);
            _cl.Run("collatz", groups * _wg, _wg);
            var gm = new uint[groups * 2];
            var h = new uint[Bins];
            var oc = new uint[1];
            _cl.Read(_bMax, gm); _cl.Read(_bHist, h); _cl.Read(_bOvfCount, oc);
            for (long g = 0; g < groups; g++)
            {
                int s = (int)gm[2 * g];
                long arg = start + gm[2 * g + 1];
                if (s > localMax || (s == localMax && arg < localArg)) { localMax = s; localArg = arg; }
            }
            for (int b = 0; b < Bins; b++) hist[b] = h[b];
            int novf = (int)Math.Min(oc[0], 4096u);
            if (oc[0] > 4096) throw new InvalidOperationException("Zu viele 64-Bit-Überläufe in einem Batch.");
            if (novf > 0)
            {
                var ov = new ulong[novf];
                _cl.Read(_bOvf, ov);
                foreach (var o in ov)
                {
                    int s = Steps(o);
                    hist[Math.Min(s, Bins - 1)]++;
                    if (s > localMax || (s == localMax && (long)o < localArg)) { localMax = s; localArg = (long)o; }
                }
                Overflows += novf;
            }
        }
        else
        {
            int parts = Environment.ProcessorCount * 4;
            long chunk = (count + parts - 1) / parts;
            object lk = new();
            Parallel.For(0, parts, p =>
            {
                long a = start + p * chunk, b = Math.Min(start + count, a + chunk);
                var lh = new long[Bins];
                int bm = 0; long ba = 0;
                for (long s0 = a; s0 < b; s0++)
                {
                    int st;
                    ulong n = (ulong)s0;
                    st = 0;
                    bool ovf = false;
                    while (n != 1)
                    {
                        if ((n & 1) != 0)
                        {
                            if (n > (ulong.MaxValue - 1) / 3) { ovf = true; break; }
                            n = 3 * n + 1; st++;
                        }
                        int tz = BitOperations.TrailingZeroCount(n);
                        n >>= tz; st += tz;
                    }
                    if (ovf) { st = Steps((UInt128)s0); Interlocked.Increment(ref Overflows); }
                    lh[Math.Min(st, Bins - 1)]++;
                    if (st > bm) { bm = st; ba = s0; }
                }
                lock (lk)
                {
                    for (int i = 0; i < Bins; i++) hist[i] += lh[i];
                    if (bm > localMax || (bm == localMax && ba < localArg)) { localMax = bm; localArg = ba; }
                }
            });
        }
        for (int i = 0; i < Bins; i++) Histogram[i] += hist[i];
        if (localMax > BestSteps)
        {
            BestSteps = localMax; BestN = localArg;
            lock (RecordLog) RecordLog.Add((localArg, localMax));
        }
        Next = start + count;
    }
    long _maxGroups;

    /// <summary>Bekannte Rekorde, deren Grenze erreicht wurde: stimmt der gefundene Wert?</summary>
    public List<(long limit, bool ok, long n, int steps, long gotN, int gotSteps)> Checks()
    {
        var list = new List<(long, bool, long, int, long, int)>();
        foreach (var (limit, n, steps) in Records)
        {
            if (Next <= limit) break;
            (long n, int steps) best = (0, 0);
            lock (RecordLog)
                foreach (var r in RecordLog) if (r.n < limit && r.steps > best.steps) best = r;
            list.Add((limit, best.n == n && best.steps == steps, n, steps, best.n, best.steps));
        }
        return list;
    }

    public void Dispose() => _cl?.Dispose();
}
