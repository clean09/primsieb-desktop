using System.Diagnostics;
using System.Numerics;
using System.Text;

namespace PrimSieb.MathLab;

/// <summary>
/// π-Nachkommastellen mit der Chudnovsky-Formel (wie y-cruncher):
///   Binary Splitting der Reihe → P, Q, T (ganze Zahlen mit Millionen Stellen)
///   π = 426880 · √10005 · Q / T   (Wurzel und Kehrwert per Newton, nur Multiplikationen)
/// Kontrolle: jede große Multiplikation modulo 2^61−1, dazu die ersten 10.000 Stellen
/// gegen eine unabhängige Machin-Berechnung (16·arctan 1/5 − 4·arctan 1/239).
/// </summary>
public static class PiCalc
{
    public sealed class Result
    {
        public int Digits;
        public string Fraction = "";          // alle Nachkommastellen
        public double Seconds, SeriesSeconds, FinalSeconds;
        public bool Verified;
        public string Check = "";
        public long Multiplications;
    }

    readonly struct Pqt
    {
        public readonly Nat P, Q, T; public readonly bool TNeg;
        public Pqt(Nat p, Nat q, Nat t, bool neg) { P = p; Q = q; T = t; TNeg = neg; }
    }

    const ulong C3Over24 = 10939058860032000;            // 640320³ / 24

    public static Result Compute(int digits, Action<string, double> progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long mult0 = Ntt.Multiplications;
        int terms = (int)(digits / 14.181647462725477) + 2;
        long done = 0;
        progress?.Invoke("Reihe (Binary Splitting)", 0);

        Pqt Bs(int a, int b, int depth, bool needP)
        {
            ct.ThrowIfCancellationRequested();
            if (b - a == 1)
            {
                Nat p, q;
                if (a == 0) { p = Nat.From(1); q = Nat.From(1); }
                else
                {
                    UInt128 ka = (UInt128)a;
                    p = Nat.From((6 * ka - 5) * (2 * ka - 1) * (6 * ka - 1));
                    q = Nat.From(ka * ka * ka * C3Over24);
                }
                var t = Nat.Mul(p, Nat.From(13591409 + 545140134 * (UInt128)a));
                if ((Interlocked.Increment(ref done) & 1023) == 0) progress?.Invoke("Reihe (Binary Splitting)", (double)done / terms * 0.8);
                return new Pqt(p, q, t, (a & 1) == 1);
            }
            int m = (a + b) / 2;
            Pqt l = default, r = default;
            if (depth < 4 && b - a > 64)
                Parallel.Invoke(() => l = Bs(a, m, depth + 1, true), () => r = Bs(m, b, depth + 1, needP));
            else { l = Bs(a, m, depth + 1, true); r = Bs(m, b, depth + 1, needP); }
            Nat P = null, Q = null, T1 = null, T2 = null;
            // T = Q2·T1 + P1·T2
            Parallel.Invoke(
                () => P = needP ? Nat.Mul(l.P, r.P) : null,
                () => Q = Nat.Mul(l.Q, r.Q),
                () => T1 = Nat.Mul(r.Q, l.T),
                () => T2 = Nat.Mul(l.P, r.T));
            var (T, neg) = SignedAdd(T1, l.TNeg, T2, r.TNeg);
            return new Pqt(P, Q, T, neg);
        }

        var res = Bs(0, terms, 0, false);
        double tSeries = sw.Elapsed.TotalSeconds;
        ct.ThrowIfCancellationRequested();

        progress?.Invoke("Wurzel √10005 und Kehrwert (Newton)", 0.82);
        int L = digits / 9 + 4;
        Fx invSqrt = default, recipT = default;
        Parallel.Invoke(
            () => invSqrt = Fx.InvSqrt(10005, L),
            () => recipT = Fx.Recip(new Fx(res.T, 0, res.TNeg), L));
        ct.ThrowIfCancellationRequested();
        progress?.Invoke("Endmultiplikation", 0.93);
        // π = Q · 426880 · 10005 · (1/√10005) · (1/T)
        var num = new Fx(Nat.MulSmall(Nat.MulSmall(res.Q, 426880), 10005), 0);
        var pi = Fx.Mul(Fx.Mul(num, invSqrt).Trunc(L + 2), recipT).Trunc(L + 2);
        double tTotal = sw.Elapsed.TotalSeconds;

        progress?.Invoke("Ziffern + Prüfung", 0.97);
        string frac = FractionDigits(pi, digits, out string intPart);
        var r2 = new Result
        {
            Digits = digits, Fraction = frac, Seconds = tTotal, SeriesSeconds = tSeries, FinalSeconds = tTotal - tSeries,
            Multiplications = Ntt.Multiplications - mult0,
        };
        int n = Math.Min(digits, 10_000);
        string reference = Machin(n);
        bool ok = intPart == "3" && frac.AsSpan(0, n).SequenceEqual(reference.AsSpan(0, n)) && Ntt.CheckedFailed == 0;
        r2.Verified = ok;
        r2.Check = ok
            ? $"Ganzteil 3 ✓, erste {n:N0} Stellen = Machin-Formel ✓, {r2.Multiplications:N0} Multiplikationen mod 2^61−1 geprüft ✓"
            : "Kontrolle fehlgeschlagen!";
        progress?.Invoke("Fertig", 1);
        return r2;
    }

    static (Nat, bool) SignedAdd(Nat a, bool an, Nat b, bool bn)
    {
        if (an == bn) return (Nat.Add(a, b), an);
        int c = Nat.Compare(a, b);
        return c >= 0 ? (Nat.Sub(a, b), an) : (Nat.Sub(b, a), bn);
    }

    /// <summary>Nachkommastellen aus der Festkommazahl (Basis 10^9 → direkt Text).</summary>
    static string FractionDigits(Fx v, int digits, out string intPart)
    {
        var m = v.M;
        int fracLimbs = -v.E;                    // Limbs unterhalb des Kommas
        intPart = fracLimbs < m.Len ? Nat.ShiftDown(m, fracLimbs).ToString() : "0";
        var sb = new StringBuilder(fracLimbs * 9);
        for (int i = fracLimbs - 1; i >= 0 && sb.Length < digits; i--)
            sb.Append((i < m.Len ? m.D[i] : 0).ToString("D9"));
        return sb.Length > digits ? sb.ToString(0, digits) : sb.ToString();
    }

    /// <summary>Unabhängige Referenz: Machin-Formel mit .NET-BigInteger.</summary>
    public static string Machin(int digits)
    {
        var scale = BigInteger.Pow(10, digits + 12);
        BigInteger Atan(int x)
        {
            BigInteger sum = 0, term = scale / x, x2 = (BigInteger)x * x;
            int k = 1; bool neg = false;
            while (!term.IsZero)
            {
                sum += neg ? -(term / k) : term / k;
                term /= x2; k += 2; neg = !neg;
            }
            return sum;
        }
        var pi = 16 * Atan(5) - 4 * Atan(239);
        var s = pi.ToString();                   // "31415…"
        return s.Substring(1, digits);
    }
}
