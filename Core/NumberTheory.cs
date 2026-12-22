using System.Numerics;

namespace PrimSieb.Core;

/// <summary>Einzeltests für große Zahlen: Miller-Rabin und Lucas-Lehmer (Mersenne).</summary>
public static class NumberTheory
{
    static readonly int[] DetBases = { 2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37, 41 };
    static readonly BigInteger DetLimit = BigInteger.Parse("3317044064679887385961981");

    /// <summary>(prim?, deterministisch?)</summary>
    public static (bool prime, bool deterministic) MillerRabin(BigInteger n, int extraRounds = 16, CancellationToken ct = default)
    {
        if (n < 2) return (false, true);
        foreach (int p in DetBases)
        {
            if (n == p) return (true, true);
            if (n % p == 0) return (false, true);
        }
        BigInteger d = n - 1;
        int s = 0;
        while (d.IsEven) { d >>= 1; s++; }

        bool Witness(BigInteger a)
        {
            var x = BigInteger.ModPow(a, d, n);
            if (x.IsOne || x == n - 1) return false;
            for (int i = 1; i < s; i++)
            {
                ct.ThrowIfCancellationRequested();
                x = x * x % n;
                if (x == n - 1) return false;
            }
            return true;
        }

        foreach (int a in DetBases) if (Witness(a)) return (false, true);
        if (n < DetLimit) return (true, true);
        var rng = Random.Shared;
        var bytes = n.ToByteArray();
        for (int r = 0; r < extraRounds; r++)
        {
            ct.ThrowIfCancellationRequested();
            rng.NextBytes(bytes);
            bytes[^1] &= 0x7F;
            var a = new BigInteger(bytes) % (n - 4) + 2;
            if (Witness(a)) return (false, true);
        }
        return (true, false);
    }

    /// <summary>True, wenn 2^p - 1 prim ist.</summary>
    public static bool LucasLehmer(int p, Action<double> progress = null, CancellationToken ct = default)
    {
        if (p == 2) return true;
        if (p < 2 || !MillerRabin(p).prime) return false;
        var m = (BigInteger.One << p) - 1;
        BigInteger s = 4;
        for (int i = 0; i < p - 2; i++)
        {
            if ((i & 63) == 0) { ct.ThrowIfCancellationRequested(); progress?.Invoke((double)i / (p - 2)); }
            s = s * s - 2;
            s = (s & m) + (s >> p);      // Reduktion mod 2^p-1 ohne Division
            if (s >= m) s -= m;
        }
        return s.IsZero;
    }

    /// <summary>Eingabe: Zahl, Ausdruck (2^127-1, 10^18+3, Klammern) oder „M127“.</summary>
    public static string Check(string text, Action<double> progress = null, CancellationToken ct = default)
    {
        var t = new string(text.Where(c => !char.IsWhiteSpace(c) && c != '.' && c != ',' && c != '_' && c != '\'').ToArray());   // Tausendertrennzeichen (de/en) ignorieren
        if (t.Length == 0) return "Bitte eine Zahl eingeben.";
        if ((t[0] == 'M' || t[0] == 'm') && int.TryParse(t[1..], out int mp))
        {
            if (mp > 2_000_000) return "Exponent zu groß (max. 2.000.000).";
            bool ok = LucasLehmer(mp, progress, ct);
            return $"M{mp} = 2^{mp} − 1 ist {(ok ? "PRIM" : "nicht prim")}  (Lucas-Lehmer)";
        }
        BigInteger n;
        try { n = new ExprParser(t).Parse(); }
        catch (Exception ex) { return "Ungültige Eingabe: " + ex.Message; }
        var (prime, det) = MillerRabin(n, ct: ct);
        int digits = n.IsZero ? 1 : BigInteger.Abs(n).ToString().Length;
        return $"{digits} Ziffern: {(prime ? "PRIM" : "nicht prim")}  (Miller-Rabin, {(det ? "sicher" : "probabilistisch, Fehler < 4⁻¹⁶")})";
    }

    /// <summary>Kleiner Parser für + − * ^ und Klammern.</summary>
    sealed class ExprParser
    {
        readonly string _s; int _i;
        public ExprParser(string s) { _s = s.Replace("**", "^"); }
        public BigInteger Parse()
        {
            var v = Sum();
            if (_i != _s.Length) throw new FormatException($"unerwartetes Zeichen „{_s[_i]}“");
            return v;
        }
        BigInteger Sum()
        {
            var v = Prod();
            while (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-'))
            {
                char op = _s[_i++];
                var r = Prod();
                v = op == '+' ? v + r : v - r;
            }
            return v;
        }
        BigInteger Prod()
        {
            var v = Pow();
            while (_i < _s.Length && _s[_i] == '*') { _i++; v *= Pow(); }
            return v;
        }
        BigInteger Pow()
        {
            var b = Atom();
            if (_i < _s.Length && _s[_i] == '^')
            {
                _i++;
                var e = Pow();
                if (e < 0 || e > 10_000_000 || (BigInteger.Abs(b) > 1 && (double)e * BigInteger.Log(BigInteger.Abs(b), 2) > 20_000_000))
                    throw new FormatException("Zahl zu groß");
                return BigInteger.Pow(b, (int)e);
            }
            return b;
        }
        BigInteger Atom()
        {
            if (_i < _s.Length && _s[_i] == '(') { _i++; var v = Sum(); if (_i >= _s.Length || _s[_i++] != ')') throw new FormatException("„)“ fehlt"); return v; }
            if (_i < _s.Length && _s[_i] == '-') { _i++; return -Atom(); }
            int st = _i;
            while (_i < _s.Length && char.IsDigit(_s[_i])) _i++;
            if (st == _i) throw new FormatException("Zahl erwartet");
            return BigInteger.Parse(_s[st.._i]);
        }
    }
}
