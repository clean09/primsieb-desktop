namespace PrimSieb.StarLife;

/// <summary>Glatte Übergänge für die Sternentwicklung.</summary>
public static partial class Smooth
{
    /// Monotone kubische Hermite-Interpolation (Fritsch-Carlson / PCHIP). x streng steigend, Länge n >= 2.
    /// d[i] = (y[i+1]-y[i])/h[i], h[i] = x[i+1]-x[i].
    /// Innere Punkte i=1..n-2: wenn d[i-1]*d[i] <= 0 -> m[i]=0, sonst w1 = 2*h[i]+h[i-1], w2 = h[i]+2*h[i-1], m[i] = (w1+w2)/(w1/d[i-1] + w2/d[i]).
    /// n == 2: m[0] = m[1] = d[0].
    /// Endpunkt 0 (n >= 3): m0 = ((2*h[0]+h[1])*d[0] - h[0]*d[1])/(h[0]+h[1]); wenn Math.Sign(m0) != Math.Sign(d[0]) -> m0 = 0;
    /// sonst wenn Math.Sign(d[0]) != Math.Sign(d[1]) und |m0| > 3*|d[0]| -> m0 = 3*d[0].
    /// Endpunkt n-1 spiegelbildlich mit h[n-2], h[n-3], d[n-2], d[n-3].
    public static double[] Slopes(double[] x, double[] y)
    {
        int n = x.Length;
        double[] m = new double[n];
        double[] d = new double[n - 1];
        double[] h = new double[n - 1];

        for (int i = 0; i < n - 1; i++)
        {
            h[i] = x[i + 1] - x[i];
            d[i] = (y[i + 1] - y[i]) / h[i];
        }

        if (n == 2)
        {
            m[0] = d[0];
            m[1] = d[0];
            return m;
        }

        // Endpunkt 0
        double d0 = d[0];
        double d1 = d[1];
        double h0 = h[0];
        double h1 = h[1];
        double m0 = ((2 * h0 + h1) * d0 - h0 * d1) / (h0 + h1);

        if (Math.Sign(m0) != Math.Sign(d0))
        {
            m[0] = 0;
        }
        else if (Math.Sign(d0) != Math.Sign(d1) && Math.Abs(m0) > 3 * Math.Abs(d0))
        {
            m[0] = 3 * d0;
        }
        else
        {
            m[0] = m0;
        }

        // Innere Punkte
        for (int i = 1; i < n - 1; i++)
        {
            double di_prev = d[i - 1];
            double di = d[i];
            if (di_prev * di <= 0)
            {
                m[i] = 0;
            }
            else
            {
                double hi_prev = h[i - 1];
                double hi = h[i];
                double w1 = 2 * hi + hi_prev;
                double w2 = hi + 2 * hi_prev;
                m[i] = (w1 + w2) / (w1 / di_prev + w2 / di);
            }
        }

        // Endpunkt n-1 (Spiegelbildlich zu m0)
        // ANNAHME: Spiegelung erfolgt basierend auf den letzten zwei Intervallen wie bei m0.
        double dn_2 = d[n - 2];
        double dn_3 = d[n - 3];
        double hn_2 = h[n - 2];
        double hn_3 = h[n - 3];
        double mn_1 = ((2 * hn_2 + hn_3) * dn_2 - hn_2 * dn_3) / (hn_2 + hn_3);

        if (Math.Sign(mn_1) != Math.Sign(dn_2))
        {
            m[n - 1] = 0;
        }
        else if (Math.Sign(dn_2) != Math.Sign(dn_3) && Math.Abs(mn_1) > 3 * Math.Abs(dn_2))
        {
            m[n - 1] = 3 * dn_2;
        }
        else
        {
            m[n - 1] = mn_1;
        }

        return m;
    }

    /// Hermite-Kurve an xq. xq <= x[0] -> y[0]; xq >= x[n-1] -> y[n-1]. Intervall k per eigener binärer Suche
    /// (x[k] <= xq < x[k+1]). Mit h = x[k+1]-x[k], t = (xq-x[k])/h:
    /// h00 = 2t³-3t²+1, h10 = t³-2t²+t, h01 = -2t³+3t², h11 = t³-t²; Ergebnis = h00*y[k] + h10*h*m[k] + h01*y[k+1] + h11*h*m[k+1].
    public static double Eval(double[] x, double[] y, double[] m, double xq)
    {
        int n = x.Length;
        if (xq <= x[0]) return y[0];
        if (xq >= x[n - 1]) return y[n - 1];

        // Binäre Suche für Intervall k
        int low = 0;
        int high = n - 2;
        int k = 0;
        while (low <= high)
        {
            int mid = (low + high) / 2;
            if (x[mid] <= xq)
            {
                k = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        double h = x[k + 1] - x[k];
        double t = (xq - x[k]) / h;

        double h00 = 2 * Math.Pow(t, 3) - 3 * Math.Pow(t, 2) + 1;
        double h10 = Math.Pow(t, 3) - 2 * Math.Pow(t, 2) + t;
        double h01 = -2 * Math.Pow(t, 3) + 3 * Math.Pow(t, 2);
        double h11 = Math.Pow(t, 3) - Math.Pow(t, 2);

        return h00 * y[k] + h10 * h * m[k] + h01 * y[k + 1] + h11 * h * m[k + 1];
    }

    /// Smoothstep: x <= e0 -> 0, x >= e1 -> 1, sonst t*t*(3-2*t) mit t = (x-e0)/(e1-e0). Wenn e1 <= e0: x < e0 ? 0 : 1.
    public static double Step(double e0, double e1, double x)
    {
        if (e1 <= e0)
        {
            return x < e0 ? 0 : 1;
        }

        if (x <= e0) return 0;
        if (x >= e1) return 1;

        double t = (x - e0) / (e1 - e0);
        return t * t * (3 - 2 * t);
    }
}
