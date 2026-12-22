using System.Diagnostics;

namespace PrimSieb.MathLab;

/// <summary>
/// Fibonacci-Zahl F(n) für riesige n per „Fast Doubling“:
///   F(2k) = F(k)·(2·F(k+1) − F(k)),   F(2k+1) = F(k)² + F(k+1)²
/// Kontrolle: F(n) modulo drei 61-Bit-Primzahlen, unabhängig mit 128-Bit-Arithmetik berechnet.
/// </summary>
public static class FibCalc
{
    public sealed class Result
    {
        public long N;
        public int DigitCount;
        public string Head = "", Tail = "";
        public double Seconds;
        public bool Verified;
        public string Check = "";
        public Nat Value;
    }

    static readonly ulong[] CheckPrimes = { 2305843009213693951UL, 2305843009213693921UL, 2305843009213693907UL };

    /// <summary>Zuletzt fertig berechnetes F(k) während einer Rechnung: Index, führende Ziffern, Stellenzahl (für die Animation).</summary>
    public static volatile Tuple<long, string, long> LiveBox;
    static (long k, string head, long digits) Live { set => LiveBox = Tuple.Create(value.k, value.head, value.digits); }

    public static Result Compute(long n, Action<string, double> progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        Nat a = Nat.Zero, b = Nat.From(1);              // (F(k), F(k+1)) mit k = 0
        int bits = 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)Math.Max(1, n));
        for (int i = bits - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            // c = F(2k), d = F(2k+1)
            Nat twoB = Nat.Add(b, b);
            Nat c = null, aa = null, bb = null;
            Parallel.Invoke(
                () => c = Nat.Mul(a, Nat.Sub(twoB, a)),
                () => aa = Nat.Square(a),
                () => bb = Nat.Square(b));
            Nat d = Nat.Add(aa, bb);
            if (((n >> i) & 1) == 0) { a = c; b = d; }
            else { a = d; b = Nat.Add(c, d); }
            progress?.Invoke($"Bit {bits - i} von {bits}", (double)(bits - i) / bits);
            long k = n >> i;                                   // jetzt bekannt: F(k)
            Live = (k, a.Len <= 2 ? a.ToString() : TopDigits(a, 14), a.DigitCount);
        }
        double secs = sw.Elapsed.TotalSeconds;
        var r = new Result { N = n, Value = a, Seconds = secs, DigitCount = a.DigitCount };
        string s = a.Len <= 3 ? a.ToString() : null;
        r.Head = s != null ? s[..Math.Min(40, s.Length)] : TopDigits(a, 40);
        r.Tail = s != null ? s[^Math.Min(40, s.Length)..] : BottomDigits(a, 40);

        // Kontrolle modulo großer Primzahlen
        bool ok = true;
        foreach (var p in CheckPrimes) ok &= a.Mod(p) == FibMod(n, p);
        // Stellenzahl ≈ n·log10(φ) − log10(√5)
        double expDigits = n * Math.Log10((1 + Math.Sqrt(5)) / 2) - Math.Log10(Math.Sqrt(5));
        ok &= n < 10 || Math.Abs(Math.Floor(expDigits) + 1 - r.DigitCount) <= 1;
        ok &= Ntt.CheckedFailed == 0;
        r.Verified = ok;
        r.Check = ok ? "F(n) mod 3 Primzahlen (61 Bit) ✓, Stellenzahl ≈ n·log₁₀φ ✓, Multiplikationen geprüft ✓" : "Kontrolle fehlgeschlagen!";
        return r;
    }

    static ulong FibMod(long n, ulong p)
    {
        UInt128 a = 0, b = 1;
        for (int i = 62; i >= 0; i--)
        {
            UInt128 c = a * ((2 * b + p - a) % p) % p;
            UInt128 d = (a * a + b * b) % p;
            if (((n >> i) & 1) == 0) { a = c; b = d; } else { a = d; b = (c + d) % p; }
        }
        return (ulong)a;
    }

    static string TopDigits(Nat x, int k)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(x.D[x.Len - 1]);
        for (int i = x.Len - 2; i >= 0 && sb.Length < k; i--) sb.Append(x.D[i].ToString("D9"));
        return sb.ToString(0, Math.Min(k, sb.Length));
    }

    static string BottomDigits(Nat x, int k)
    {
        var sb = new System.Text.StringBuilder();
        int limbs = (k + 8) / 9;
        for (int i = Math.Min(limbs, x.Len) - 1; i >= 0; i--) sb.Append(x.D[i].ToString("D9"));
        var s = sb.ToString();
        return s[^Math.Min(k, s.Length)..];
    }
}

/// <summary>
/// Suche nach Fibonacci-Primzahlen: F(n) kann nur für n = 4 oder n prim eine Primzahl sein
/// (F(a) teilt F(ab)). Getestet wird mit Miller-Rabin (4 Basen, „wahrscheinlich prim“), parallel.
/// Kontrolle: bekannte Indizes laut OEIS A001605.
/// </summary>
public static class FibPrimes
{
    /// <summary>Zuletzt getesteter Index (für die Animation).</summary>
    public static volatile int LiveTested;

    public static readonly int[] Known =
        { 3, 4, 5, 7, 11, 13, 17, 23, 29, 43, 47, 83, 131, 137, 359, 431, 433, 449, 509, 569, 571,
          2971, 4723, 5387, 9311, 9677, 14431, 25561, 30757, 35999, 37511, 50833, 81839, 104911, 130021, 148091, 201107 };
    /// <summary>Bis hierhin ist die Liste vollständig (OEIS A001605).</summary>
    public const int KnownUpTo = 201107;

    public sealed class Result
    {
        public List<(int n, int digits)> Found = new();
        public int Tested, TrialEliminated;
        public double Seconds;
        public bool Verified;
        public string Check = "";
    }

    public static Result Search(int limit, Action<int, int> progress, Action<int, int> found, CancellationToken ct)
        => Search(0, limit, progress, found, ct);

    /// <summary>Sucht Fibonacci-Primzahlen F(n) mit from &lt; n ≤ limit.</summary>
    public static Result Search(int from, int limit, Action<int, int> progress, Action<int, int> found, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var sieve = new bool[limit + 1];
        var idx = new List<int>();
        if (from < 4 && limit >= 4) idx.Add(4);
        for (int i = 2; i <= limit; i++)
        {
            if (sieve[i]) continue;
            if (i >= 3 && i > from) idx.Add(i);
            for (long j = (long)i * i; j <= limit; j += i) sieve[j] = true;
        }
        idx.Sort();
        var res = new Result();
        var bag = new System.Collections.Concurrent.ConcurrentBag<(int, int)>();
        int done = 0;
        // Große Indizes zuerst verteilen (teuerste Tests), damit am Ende keine Kerne warten
        var order = idx.OrderByDescending(x => x).ToArray();
        // Kleine Primzahlen für den Teilertest (Teiler von F(p) haben die Form 2kp ± 1)
        const int Bound = 20_000_000;
        var comp = new bool[Bound + 1];
        for (int i = 2; (long)i * i <= Bound; i++)
            if (!comp[i]) for (int j = i * i; j <= Bound; j += i) comp[j] = true;
        int trial = 0;
        Parallel.ForEach(order, new ParallelOptions { CancellationToken = ct }, n =>
        {
            if (n > 5 && HasSmallFactor(n, comp, Bound))
            {
                Interlocked.Increment(ref trial);
                progress?.Invoke(Interlocked.Increment(ref done), order.Length);
                return;
            }
            LiveTested = n;
            var f = FibBig(n);
            if (IsProbablePrime(f))
            {
                int d = f.ToString().Length;
                bag.Add((n, d));
                found?.Invoke(n, d);
            }
            int k = Interlocked.Increment(ref done);
            progress?.Invoke(k, order.Length);
        });
        res.Found = bag.OrderBy(x => x.Item1).ToList();
        res.Tested = order.Length;
        res.TrialEliminated = trial;
        res.Seconds = sw.Elapsed.TotalSeconds;
        int checkTo = Math.Min(limit, KnownUpTo);
        var expected = Known.Where(k => k > from && k <= checkTo).ToList();
        res.Verified = res.Found.Select(x => x.n).Where(n => n <= checkTo).SequenceEqual(expected);
        string range = from > 0 ? $"{from:N0} < n ≤ {limit:N0}" : $"n ≤ {limit:N0}";
        res.Check = res.Verified
            ? (from >= KnownUpTo ? $"{range}: jenseits der bekannten Liste – Funde sind (wahrscheinlich) neue Rekordkandidaten"
                                 : $"alle {expected.Count} bekannten Fibonacci-Primzahlen für {range} gefunden, keine falschen ✓ (OEIS A001605)")
            : $"Abweichung von OEIS A001605! erwartet {string.Join(",", expected)}";
        return res;
    }

    /// <summary>Sucht einen Teiler q = 2kp ± 1 (q prim, q ≤ Bound) mit F(p) ≡ 0 mod q.</summary>
    static bool HasSmallFactor(int p, bool[] comp, int bound)
    {
        for (long m = 2L * p; m - 1 <= bound; m += 2L * p)
        {
            foreach (long q in new[] { m - 1, m + 1 })
                if (q <= bound && q > 5 && !comp[q] && FibMod(p, (ulong)q) == 0 && q != FibSmall(p))
                    return true;
        }
        return false;
    }

    static long FibSmall(int n)
    {
        if (n > 90) return -1;
        long a = 0, b = 1;
        for (int i = 0; i < n; i++) (a, b) = (b, a + b);
        return a;
    }

    static ulong FibMod(int n, ulong q)
    {
        ulong a = 0, b = 1;
        for (int i = 31; i >= 0; i--)
        {
            ulong c = a * ((2 * b + q - a) % q) % q;
            ulong d = (a * a + b * b) % q;
            if (((n >> i) & 1) == 0) { a = c; b = d; } else { a = d; b = (c + d) % q; }
        }
        return a;
    }

    static System.Numerics.BigInteger FibBig(int n)
    {
        System.Numerics.BigInteger a = 0, b = 1;
        for (int i = 31; i >= 0; i--)
        {
            var c = a * (2 * b - a);
            var d = a * a + b * b;
            if (((n >> i) & 1) == 0) { a = c; b = d; } else { a = d; b = c + d; }
        }
        return a;
    }

    static bool IsProbablePrime(System.Numerics.BigInteger n)
    {
        if (n < 2) return false;
        foreach (int p in new[] { 2, 3, 5, 7, 11, 13 }) { if (n == p) return true; if (n % p == 0) return false; }
        var d = n - 1; int s = 0;
        while (d.IsEven) { d >>= 1; s++; }
        foreach (int a in new[] { 2, 3, 5, 7 })
        {
            var x = System.Numerics.BigInteger.ModPow(a, d, n);
            if (x.IsOne || x == n - 1) continue;
            bool comp = true;
            for (int r = 1; r < s; r++) { x = x * x % n; if (x == n - 1) { comp = false; break; } }
            if (comp) return false;
        }
        return true;
    }
}
