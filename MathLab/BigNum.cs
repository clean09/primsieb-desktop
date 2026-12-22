using System.Runtime.CompilerServices;

namespace PrimSieb.MathLab;

/// <summary>
/// Natürliche Zahl in Basis 10^9 (Ziffern direkt dezimal, keine Umwandlung nötig).
/// Multiplikation: Schulmethode für kleine, NTT mit drei Primzahlen + CRT für große Zahlen.
/// Jede NTT-Multiplikation wird modulo 2^61−1 gegengeprüft (erkennt Rechen- und Hardwarefehler).
/// </summary>
public sealed class Nat
{
    public const uint B = 1_000_000_000;
    public uint[] D;          // little endian
    public int Len;           // ohne führende Nullen (0 → Len 0)

    public Nat(int cap) { D = new uint[Math.Max(1, cap)]; }
    public Nat(uint[] d, int len) { D = d; Len = len; Trim(); }

    public static Nat Zero => new(1);
    public bool IsZero => Len == 0;

    public static Nat From(UInt128 v)
    {
        var n = new Nat(5);
        while (v != 0) { n.D[n.Len++] = (uint)(v % B); v /= B; }
        return n;
    }

    public void Trim() { while (Len > 0 && D[Len - 1] == 0) Len--; }

    public static int Compare(Nat a, Nat b)
    {
        if (a.Len != b.Len) return a.Len.CompareTo(b.Len);
        for (int i = a.Len - 1; i >= 0; i--) if (a.D[i] != b.D[i]) return a.D[i].CompareTo(b.D[i]);
        return 0;
    }

    public static Nat Add(Nat a, Nat b)
    {
        if (a.Len < b.Len) (a, b) = (b, a);
        var r = new Nat(a.Len + 1);
        uint c = 0;
        for (int i = 0; i < a.Len; i++)
        {
            uint s = a.D[i] + (i < b.Len ? b.D[i] : 0) + c;
            if (s >= B) { s -= B; c = 1; } else c = 0;
            r.D[i] = s;
        }
        r.D[a.Len] = c;
        r.Len = a.Len + 1;
        r.Trim();
        return r;
    }

    /// <summary>a − b, verlangt a ≥ b.</summary>
    public static Nat Sub(Nat a, Nat b)
    {
        var r = new Nat(a.Len);
        long c = 0;
        for (int i = 0; i < a.Len; i++)
        {
            long s = (long)a.D[i] - (i < b.Len ? b.D[i] : 0) - c;
            if (s < 0) { s += B; c = 1; } else c = 0;
            r.D[i] = (uint)s;
        }
        r.Len = a.Len;
        r.Trim();
        return r;
    }

    public static Nat MulSmall(Nat a, uint m)
    {
        var r = new Nat(a.Len + 2);
        ulong c = 0;
        for (int i = 0; i < a.Len; i++)
        {
            ulong t = (ulong)a.D[i] * m + c;
            r.D[i] = (uint)(t % B);
            c = t / B;
        }
        int n = a.Len;
        while (c > 0) { r.D[n++] = (uint)(c % B); c /= B; }
        r.Len = n;
        r.Trim();
        return r;
    }

    /// <summary>Verschiebt um k Limbs nach links (× 10^(9k)).</summary>
    public static Nat ShiftUp(Nat a, int k)
    {
        if (a.IsZero || k == 0) return a;
        var r = new Nat(a.Len + k);
        Array.Copy(a.D, 0, r.D, k, a.Len);
        r.Len = a.Len + k;
        return r;
    }

    /// <summary>Schneidet die unteren k Limbs ab (÷ 10^(9k), abgerundet).</summary>
    public static Nat ShiftDown(Nat a, int k)
    {
        if (k <= 0) return a;
        if (k >= a.Len) return Zero;
        var r = new Nat(a.Len - k);
        Array.Copy(a.D, k, r.D, 0, a.Len - k);
        r.Len = a.Len - k;
        return r;
    }

    /// <summary>Wert modulo 2^61−1 (Horner über die Limbs).</summary>
    public ulong ModM61()
    {
        ulong h = 0;
        for (int i = Len - 1; i >= 0; i--)
        {
            h = Ntt.MulM61(h, B) + D[i];
            if (h >= Ntt.M61) h -= Ntt.M61;
        }
        return h;
    }

    public ulong Mod(ulong p)
    {
        UInt128 h = 0;
        for (int i = Len - 1; i >= 0; i--) h = (h * B + D[i]) % p;
        return (ulong)h;
    }

    public static Nat Mul(Nat a, Nat b)
    {
        if (a.IsZero || b.IsZero) return Zero;
        if (Math.Min(a.Len, b.Len) <= 48 || (long)a.Len * b.Len <= 20000) return School(a, b);
        return Ntt.Multiply(a, b);
    }

    public static Nat Square(Nat a) => Mul(a, a);

    static Nat School(Nat a, Nat b)
    {
        if (a.Len < b.Len) (a, b) = (b, a);
        var r = new Nat(a.Len + b.Len + 1);
        var acc = new ulong[a.Len + b.Len + 1];
        for (int j = 0; j < b.Len; j++)
        {
            ulong bj = b.D[j];
            if (bj == 0) continue;
            ulong c = 0;
            for (int i = 0; i < a.Len; i++)
            {
                ulong t = acc[i + j] + a.D[i] * bj + c;
                acc[i + j] = t % B;
                c = t / B;
            }
            int k = j + a.Len;
            while (c > 0) { ulong t = acc[k] + c; acc[k] = t % B; c = t / B; k++; }
        }
        int n = a.Len + b.Len;
        for (int i = 0; i < n; i++) r.D[i] = (uint)acc[i];
        r.Len = n;
        r.Trim();
        return r;
    }

    /// <summary>Dezimalstring (für kleine bis mittlere Zahlen oder Ausschnitte).</summary>
    public override string ToString()
    {
        if (Len == 0) return "0";
        var sb = new System.Text.StringBuilder(Len * 9);
        sb.Append(D[Len - 1]);
        for (int i = Len - 2; i >= 0; i--) sb.Append(D[i].ToString("D9"));
        return sb.ToString();
    }

    public int DigitCount => Len == 0 ? 1 : (Len - 1) * 9 + D[Len - 1].ToString().Length;
}

/// <summary>Zahlentheoretische Transformation mit drei Primzahlen &lt; 2^31, Montgomery-Arithmetik, parallel.</summary>
public static class Ntt
{
    public const ulong M61 = (1UL << 61) - 1;
    public static long Multiplications, CheckedOk, CheckedFailed;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong MulM61(ulong a, ulong b)
    {
        UInt128 t = (UInt128)a * b;
        ulong lo = (ulong)t & M61, hi = (ulong)(t >> 61);
        ulong s = lo + hi;
        return s >= M61 ? s - M61 : s;
    }

    sealed class Prime
    {
        public readonly uint P, PInv, R2, G;
        public Prime(uint p, uint g)
        {
            P = p; G = g;
            uint inv = p;                                  // Newton: p·inv ≡ 1 mod 2^32
            for (int i = 0; i < 5; i++) inv *= 2 - p * inv;
            PInv = (uint)(0 - inv);                        // −p^−1
            R2 = (uint)(((UInt128)1 << 64) % p);
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Reduce(ulong t)
        {
            uint m = (uint)t * PInv;
            uint u = (uint)((t + (ulong)m * P) >> 32);
            return u >= P ? u - P : u;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Mul(uint a, uint b) => Reduce((ulong)a * b);
        public uint ToMont(uint a) => Mul(a % P, R2);
        public uint FromMont(uint a) => Reduce(a);
        public uint PowPlain(ulong b, ulong e)
        {
            ulong r = 1; b %= P;
            while (e > 0) { if ((e & 1) != 0) r = r * b % P; b = b * b % P; e >>= 1; }
            return (uint)r;
        }

        // Einheitswurzeln je Stufe s (Länge 2^s) – unabhängig von der Gesamtlänge, einmal berechnet
        readonly uint[][] _fwd = new uint[28][], _inv = new uint[28][];
        public uint[][] Roots(int logn, bool inverse)
        {
            var tab = inverse ? _inv : _fwd;
            lock (tab)
            {
                for (int s = 1; s <= logn; s++)
                {
                    if (tab[s] != null) continue;
                    int len = 1 << s, half = len >> 1;
                    uint w = PowPlain(G, (P - 1) / (uint)len);
                    if (inverse) w = PowPlain(w, P - 2);
                    var t = new uint[half];
                    ulong cur = 1;
                    for (int j = 0; j < half; j++) { t[j] = ToMont((uint)cur); cur = cur * w % P; }
                    tab[s] = t;
                }
            }
            return tab;
        }
    }

    // p = c·2^k + 1 mit großem k; Produkt ≈ 2^90 > n·10^18 für n ≤ 2^26
    static readonly Prime[] Primes =
    {
        new(2013265921, 31),   // 15·2^27 + 1
        new(1811939329, 13),   // 27·2^26 + 1
        new(469762049, 3),     //  7·2^26 + 1
    };

    /// <summary>DIF-Vorwärtstransformation (Ausgabe in Bitumkehr-Reihenfolge).</summary>
    static void Forward(uint[] a, int logn, Prime pr)
    {
        var roots = pr.Roots(logn, false);
        for (int s = logn; s >= 1; s--) RunStage(a, logn, s, roots[s], pr, true);
    }

    /// <summary>DIT-Rücktransformation (Eingabe in Bitumkehr-Reihenfolge).</summary>
    static void Inverse(uint[] a, int logn, Prime pr)
    {
        var roots = pr.Roots(logn, true);
        for (int s = 1; s <= logn; s++) RunStage(a, logn, s, roots[s], pr, false);
    }

    static void RunStage(uint[] a, int logn, int s, uint[] w, Prime pr, bool dif)
    {
        int n = 1 << logn, len = 1 << s, half = len >> 1, blocks = n / len;
        if (n < (1 << 16)) { Blocks(a, w, pr, dif, len, half, 0, blocks, 0, half); return; }
        int workers = Environment.ProcessorCount * 2;
        if (blocks >= workers)
        {
            int chunk = (blocks + workers - 1) / workers;
            Parallel.For(0, workers, c => Blocks(a, w, pr, dif, len, half, c * chunk, Math.Min(blocks, (c + 1) * chunk), 0, half));
        }
        else
        {
            int per = workers / blocks;
            int chunk = (half + per - 1) / per;
            Parallel.For(0, blocks * per, c =>
            {
                int b = c / per, part = c % per;
                Blocks(a, w, pr, dif, len, half, b, b + 1, part * chunk, Math.Min(half, (part + 1) * chunk));
            });
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static unsafe void Blocks(uint[] arr, uint[] warr, Prime pr, bool dif, int len, int half, int b0, int b1, int j0, int j1)
    {
        uint p = pr.P, pinv = pr.PInv;
        fixed (uint* a = arr) fixed (uint* w = warr)
        {
            for (int b = b0; b < b1; b++)
            {
                uint* x = a + (long)b * len, y = x + half;
                if (dif)
                    for (int j = j0; j < j1; j++)
                    {
                        uint u = x[j], v = y[j];
                        uint sum = u + v; if (sum >= p) sum -= p;
                        uint d = u >= v ? u - v : u + p - v;
                        ulong t = (ulong)d * w[j];
                        uint m = (uint)t * pinv;
                        uint r = (uint)((t + (ulong)m * p) >> 32);
                        x[j] = sum;
                        y[j] = r >= p ? r - p : r;
                    }
                else
                    for (int j = j0; j < j1; j++)
                    {
                        ulong t = (ulong)y[j] * w[j];
                        uint m = (uint)t * pinv;
                        uint v = (uint)((t + (ulong)m * p) >> 32);
                        if (v >= p) v -= p;
                        uint u = x[j];
                        uint sum = u + v; if (sum >= p) sum -= p;
                        x[j] = sum;
                        y[j] = u >= v ? u - v : u + p - v;
                    }
            }
        }
    }

    public static Nat Multiply(Nat x, Nat y)
    {
        bool square = ReferenceEquals(x, y);
        int need = x.Len + y.Len;
        int logn = 1;
        while ((1 << logn) < need) logn++;
        if (logn > 26) throw new InvalidOperationException("Zahl zu groß für die NTT (max. 2^26 Limbs).");
        int n = 1 << logn;
        var res = new uint[3][];
        Parallel.For(0, 3, k =>
        {
            var pr = Primes[k];
            var fa = new uint[n];
            for (int i = 0; i < x.Len; i++) fa[i] = pr.ToMont(x.D[i]);
            Forward(fa, logn, pr);
            if (square)
                for (int i = 0; i < n; i++) fa[i] = pr.Mul(fa[i], fa[i]);
            else
            {
                var fb = new uint[n];
                for (int i = 0; i < y.Len; i++) fb[i] = pr.ToMont(y.D[i]);
                Forward(fb, logn, pr);
                for (int i = 0; i < n; i++) fa[i] = pr.Mul(fa[i], fb[i]);
            }
            Inverse(fa, logn, pr);
            uint ninv = pr.ToMont(pr.PowPlain((uint)n, pr.P - 2));
            for (int i = 0; i < need; i++) fa[i] = pr.FromMont(pr.Mul(fa[i], ninv));
            res[k] = fa;
        });

        // CRT (Garner) → x = q·10^9 + r, danach Überträge
        uint p1 = Primes[0].P, p2 = Primes[1].P, p3 = Primes[2].P;
        ulong inv12 = Primes[1].PowPlain(p1, p2 - 2);                         // p1^−1 mod p2
        ulong inv123 = Primes[2].PowPlain((ulong)p1 * p2 % p3, p3 - 2);        // (p1 p2)^−1 mod p3
        UInt128 p12 = (UInt128)p1 * p2;
        var q = new ulong[need];
        var r = new uint[need];
        Parallel.For(0, (need + 65535) / 65536, c =>
        {
            int i0 = c * 65536, i1 = Math.Min(need, i0 + 65536);
            for (int i = i0; i < i1; i++)
            {
                ulong a1 = res[0][i], a2 = res[1][i], a3 = res[2][i];
                ulong t2 = (a2 + p2 - a1 % p2) % p2 * inv12 % p2;
                UInt128 v12 = a1 + (UInt128)t2 * p1;                            // mod p1·p2
                ulong v12m3 = (ulong)(v12 % p3);
                ulong t3 = (a3 + p3 - v12m3) % p3 * inv123 % p3;
                UInt128 v = v12 + p12 * t3;
                q[i] = (ulong)(v / Nat.B);
                r[i] = (uint)(v % Nat.B);
            }
        });
        var outD = new uint[need + 3];
        ulong carry = 0;
        for (int i = 0; i < need; i++)
        {
            ulong acc = carry + r[i];
            outD[i] = (uint)(acc % Nat.B);
            carry = acc / Nat.B + q[i];
        }
        int len = need;
        while (carry > 0) { outD[len++] = (uint)(carry % Nat.B); carry /= Nat.B; }
        var result = new Nat(outD, len);

        // Gegenprüfung modulo 2^61−1
        Interlocked.Increment(ref Multiplications);
        if (MulM61(x.ModM61(), y.ModM61()) == result.ModM61()) Interlocked.Increment(ref CheckedOk);
        else { Interlocked.Increment(ref CheckedFailed); throw new InvalidOperationException("Multiplikationsprüfung fehlgeschlagen – Rechenfehler!"); }
        return result;
    }
}

/// <summary>Festkommazahl ±M·10^(9·E) für Newton-Iterationen.</summary>
public readonly struct Fx
{
    public readonly Nat M; public readonly int E; public readonly bool Neg;
    public Fx(Nat m, int e, bool neg = false) { M = m; E = e; Neg = neg && !m.IsZero; }

    public static Fx Mul(Fx a, Fx b) => new(Nat.Mul(a.M, b.M), a.E + b.E, a.Neg ^ b.Neg);

    /// <summary>Behält die obersten p Limbs.</summary>
    public Fx Trunc(int p)
    {
        int drop = M.Len - p;
        return drop > 0 ? new Fx(Nat.ShiftDown(M, drop), E + drop, Neg) : this;
    }

    public static Fx Add(Fx a, Fx b)
    {
        int e = Math.Min(a.E, b.E);
        var am = Nat.ShiftUp(a.M, a.E - e);
        var bm = Nat.ShiftUp(b.M, b.E - e);
        if (a.Neg == b.Neg) return new Fx(Nat.Add(am, bm), e, a.Neg);
        int c = Nat.Compare(am, bm);
        return c >= 0 ? new Fx(Nat.Sub(am, bm), e, a.Neg) : new Fx(Nat.Sub(bm, am), e, b.Neg);
    }

    public static Fx Sub(Fx a, Fx b) => Add(a, new Fx(b.M, b.E, !b.Neg));
    public static Fx Int(uint v) => new(Nat.From(v), 0);
    public Fx Half() => new(Nat.MulSmall(M, 500_000_000), E - 1, Neg);  // ×(10^9/2)/10^9

    static Fx RecipStep(Fx x, Fx y, int p)
    {
        // y1 = y + y·(1 − x·y)
        var xy = Mul(x.Trunc(p + 2), y).Trunc(p + 2);
        var e = Sub(Int(1), xy).Trunc(p / 2 + 3);
        return Add(y, Mul(y, e).Trunc(p + 2)).Trunc(p + 2);
    }

    /// <summary>Kehrwert mit p Limbs Genauigkeit (Newton, Genauigkeit verdoppelt sich je Schritt).</summary>
    public static Fx Recip(Fx x, int p)
    {
        if (p <= 4)
        {
            // Startwert aus den obersten 2 Limbs (≥ 1 Limb genau), dann 3 Schritte auf 6 Limbs
            var t = x.Trunc(2);
            UInt128 X = t.M.Len > 1 ? (UInt128)t.M.D[1] * Nat.B + t.M.D[0] : t.M.D[0];
            UInt128 y0 = UInt128.Parse("1000000000000000000000000000000000000") / X;   // 10^36
            var y = new Fx(Nat.From(y0), -4 - t.E, x.Neg);
            for (int i = 0; i < 3; i++) y = RecipStep(x, y, 6);
            return y;
        }
        return RecipStep(x, Recip(x, p / 2 + 1), p);
    }

    static Fx InvSqrtStep(uint a, Fx y, int p)
    {
        // y1 = y + y·(1 − a·y²)/2
        var y2 = Mul(y, y).Trunc(p + 2);
        var e = Sub(Int(1), new Fx(Nat.MulSmall(y2.M, a), y2.E, y2.Neg)).Trunc(p / 2 + 3);
        return Add(y, Mul(y, e).Trunc(p + 2).Half()).Trunc(p + 2);
    }

    /// <summary>1/√a mit p Limbs Genauigkeit.</summary>
    public static Fx InvSqrt(uint a, int p)
    {
        if (p <= 4)
        {
            ulong v = (ulong)(1.0 / Math.Sqrt(a) * 1e18);
            var y = new Fx(Nat.From(v), -2);
            for (int i = 0; i < 3; i++) y = InvSqrtStep(a, y, 6);
            return y;
        }
        return InvSqrtStep(a, InvSqrt(a, p / 2 + 1), p);
    }
}
