using System.Numerics;
using System.Runtime.CompilerServices;

namespace PrimSieb.Core;

/// <summary>
/// Segmentiertes Sieb des Eratosthenes auf der CPU.
/// Bit-Array nur für ungerade Zahlen (Bit i = base + 2i, 1 = zusammengesetzt).
/// Primzahlen 3..61 werden wortweise mit vorberechneten Mustern gesiebt,
/// alle anderen in L1-großen Blöcken.
/// </summary>
public static class SieveMath
{
    public const long MaxN = 1L << 62;                 // p*p passt sicher in long
    public static readonly long[] Small = { 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43, 47, 53, 59, 61 };
    public const int PatStride = 64;
    public static readonly ulong[] Patterns = BuildPatterns();

    static ulong[] BuildPatterns()
    {
        // Patterns[k*64 + r]: Bit i gesetzt, wenn (i + r) % p == 0
        var pat = new ulong[Small.Length * PatStride];
        for (int k = 0; k < Small.Length; k++)
        {
            int p = (int)Small[k];
            for (int r = 0; r < p; r++)
            {
                ulong w = 0;
                for (int i = 0; i < 64; i++)
                    if ((i + r) % p == 0) w |= 1UL << i;
                pat[k * PatStride + r] = w;
            }
        }
        return pat;
    }

    /// <summary>Alle ungeraden Primzahlen &lt;= limit.</summary>
    public static long[] SimpleSieve(long limit)
    {
        if (limit < 3) return Array.Empty<long>();
        long n = (limit - 1) / 2;
        var comp = new bool[n + 1];
        for (long i = 1; (2 * i + 1) * (2 * i + 1) <= limit; i++)
        {
            if (comp[i]) continue;
            long p = 2 * i + 1;
            for (long j = (p * p - 1) / 2; j <= n; j += p) comp[j] = true;
        }
        var list = new List<long>((int)Math.Min(int.MaxValue / 2, n / 4 + 16));
        for (long i = 1; i <= n; i++) if (!comp[i]) list.Add(2 * i + 1);
        return list.ToArray();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long FirstIndex(long @base, long p)
    {
        long r = @base % p;
        long t = r == 0 ? 0 : p - r;
        if ((t & 1) != 0) t += p;
        return t >> 1;
    }

    /// <summary>Wandelt ein Bit-Array (1 = zusammengesetzt) in Primzahlen um.</summary>
    public static void BitsToPrimes(long lo, long hi, ReadOnlySpan<byte> bits, long nbits, Action<long> emit)
    {
        long @base = lo | 1;
        if (lo <= 2 && 2 < hi) emit(2);
        long nbytes = (nbits + 7) / 8;
        for (long b = 0; b < nbytes; b++)
        {
            int v = ~bits[(int)b] & 0xFF;
            while (v != 0)
            {
                int t = BitOperations.TrailingZeroCount(v);
                long idx = b * 8 + t;
                if (idx >= nbits) break;
                emit(@base + 2 * idx);
                v &= v - 1;
            }
        }
    }
}

public readonly record struct SegResult(long Count, long Last, long NBits);

/// <summary>Pro Thread eine Instanz (eigene Puffer).</summary>
public sealed unsafe class CpuSiever
{
    const long L1Bits = 32 * 1024 * 8;
    public static bool SplitLarge = true;
    ulong[] _bits;
    long[] _nxt = new long[1024];

    public CpuSiever(long segSize) => _bits = new ulong[segSize / 128 + 4];

    public ulong[] Bits => _bits;

    public SegResult Sieve(long lo, long hi, long[] primes)
    {
        if (_nxt.Length < primes.Length) _nxt = new long[primes.Length * 2];
        long need = (hi - lo) / 128 + 4;
        if (_bits.Length < need) _bits = new ulong[need * 2];
        fixed (ulong* bits = _bits)
        fixed (long* nxt = _nxt)
        fixed (long* pr = primes)
        fixed (ulong* pat = SieveMath.Patterns)
            return Run(lo, hi, pr, primes.Length, bits, nxt, pat);
    }

    static SegResult Run(long lo, long hi, long* primes, int np, ulong* bits, long* nxt, ulong* pat)
    {
        long @base = lo | 1;
        if (hi <= @base)
        {
            bool two = lo <= 2 && 2 < hi;
            return new SegResult(two ? 1 : 0, two ? 2 : 0, 0);
        }
        long nbits = (hi - @base + 1) >> 1;
        long nwords = (nbits + 63) >> 6;
        var small = SieveMath.Small;

        // Phase A: kleine Primzahlen per Wort-Muster
        new Span<ulong>(bits, (int)nwords).Clear();
        for (int k = 0; k < small.Length; k++)
        {
            long p = small[k];
            if (p * p >= hi) break;
            long j0 = SieveMath.FirstIndex(@base, p);
            long r = (p - j0 % p) % p;
            long step = 64 % p;
            ulong* row = pat + k * SieveMath.PatStride;
            for (long w = 0; w < nwords; w++)
            {
                bits[w] |= row[r];
                r += step;
                if (r >= p) r -= p;
            }
        }
        if (@base <= 61)
            foreach (long p in small)
                if (p >= @base && p < hi)
                {
                    long j = (p - @base) >> 1;
                    bits[j >> 6] &= ~(1UL << (int)(j & 63));
                }

        // Phase B: restliche Primzahlen, blockweise
        int used = 0;
        for (int k = 0; k < np; k++)
        {
            long p = primes[k];
            if (p <= 61) { nxt[k] = nbits; continue; }
            long pp = p * p;
            if (pp >= hi) break;
            nxt[k] = pp >= @base ? (pp - @base) >> 1 : SieveMath.FirstIndex(@base, p);
            used = k + 1;
        }
        // Primzahlen ≥ Blockgröße treffen jeden Block höchstens einmal: statt sie in jedem Block zu prüfen,
        // in einem Durchgang über das ganze Segment sieben (das Segment liegt im L2-Cache).
        int split = used;
        if (SplitLarge)
        {
            split = 0;
            while (split < used && primes[split] < L1Bits) split++;
            for (int k = split; k < used; k++)
            {
                long p = primes[k];
                for (long j = nxt[k]; j < nbits; j += p) bits[j >> 6] |= 1UL << (int)j;
            }
        }
        for (long blk = 0; blk < nbits; blk += L1Bits)
        {
            long end = Math.Min(blk + L1Bits, nbits);
            for (int k = 0; k < split; k++)
            {
                long j = nxt[k];
                if (j >= end) continue;
                long p = primes[k];
                for (; j < end; j += p) bits[j >> 6] |= 1UL << (int)j;
                nxt[k] = j;
            }
        }
        if (@base == 1) bits[0] |= 1UL;

        // Zählen + letzte Primzahl
        int tail = (int)(nbits & 63);
        if (tail != 0) bits[nwords - 1] |= ~((1UL << tail) - 1);
        long composite = 0;
        for (long w = 0; w < nwords; w++) composite += BitOperations.PopCount(bits[w]);
        long cnt = nwords * 64 - composite;
        long last = 0;
        for (long w = nwords - 1; w >= 0; w--)
        {
            ulong inv = ~bits[w];
            if (inv != 0) { last = @base + 2 * (w * 64 + 63 - BitOperations.LeadingZeroCount(inv)); break; }
        }
        if (lo <= 2 && 2 < hi) { cnt++; if (last == 0) last = 2; }
        return new SegResult(cnt, last, nbits);
    }
}

/// <summary>Basisprimzahlen bis sqrt(hi), wächst bei Bedarf (thread-sicher).</summary>
public sealed class BasePrimes
{
    readonly object _lock = new();
    public long Limit { get; private set; }
    public long[] Primes { get; private set; } = Array.Empty<long>();

    public BasePrimes() => Ensure(1L << 32);

    public long[] Ensure(long hi)
    {
        long need = (long)Math.Sqrt((double)Math.Max(hi, 4)) + 2;
        if (need <= Limit) return Primes;
        lock (_lock)
        {
            if (need > Limit)
            {
                long nl = Math.Max(need * 2, 1L << 16);
                nl = Math.Min(nl, (long)Math.Sqrt((double)SieveMath.MaxN) + 2);
                nl = Math.Max(nl, need);
                Primes = SieveMath.SimpleSieve(nl);
                Limit = nl;
            }
            return Primes;
        }
    }
}
