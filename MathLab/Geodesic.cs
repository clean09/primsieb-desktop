namespace PrimSieb.MathLab;

/// <summary>
/// Lichtbahn (Null-Geodäte) um ein Schwarzes Loch – für den Laser-Modus, doppelt genau auf der CPU.
/// Dieselben Gleichungen wie im GPU-Raytracer: Kerr-Schild-Koordinaten, Hamilton-Formulierung, RK4.
/// a = 0 → Schwarzschild. Einheiten: r_s = 1 (M = 0,5), Spin-Achse = −y.
/// </summary>
public static class Geodesic
{
    const double M = 0.5;

    public sealed class Path
    {
        public List<(double x, double y, double z)> Points = new();
        public int Fate;             // 0 = verschluckt, 1 = entkommt, 2 = offen (Schritte aufgebraucht)
        public double Impact;        // Stoßparameter b = |x × d|
        public double Deflection;    // Ablenkwinkel in Grad (nur bei Entkommen)
        public double Orbits;        // Umläufe um das Loch
        public double ClosestR;      // nächster Abstand (Boyer-Lindquist-r)
    }

    static void Deriv(double[] xw, double[] pw, double a, double pt, double[] dxw, double[] dpw, out double rOut)
    {
        double X = xw[0], Y = xw[2], Z = -xw[1];
        double pX = pw[0], pY = pw[2], pZ = -pw[1];
        double a2 = a * a;
        double R2 = X * X + Y * Y + Z * Z, w = R2 - a2;
        double D = Math.Max(Math.Sqrt(w * w + 4 * a2 * Z * Z), 1e-12);
        double r2 = Math.Max(0.5 * (w + D), 1e-12), r = Math.Sqrt(r2), r3 = r2 * r;
        double den = r2 + a2, Q = r2 * r2 + a2 * Z * Z;
        double f = 2 * M * r3 / Q;
        double lX = (r * X + a * Y) / den, lY = (r * Y - a * X) / den, lZ = Z / r;
        double A = -pt + lX * pX + lY * pY + lZ * pZ;
        double dX = pX - f * A * lX, dY = pY - f * A * lY, dZ = pZ - f * A * lZ;
        double grX = X * r / D, grY = Y * r / D, grZ = Z * den / (r * D);
        double dQX = 4 * r3 * grX, dQY = 4 * r3 * grY, dQZ = 4 * r3 * grZ + 2 * a2 * Z;
        double gfX = 2 * M * (3 * r2 * grX * Q - r3 * dQX) / (Q * Q);
        double gfY = 2 * M * (3 * r2 * grY * Q - r3 * dQY) / (Q * Q);
        double gfZ = 2 * M * (3 * r2 * grZ * Q - r3 * dQZ) / (Q * Q);
        double S = X * pX + Y * pY, N = (r * X + a * Y) * pX + (r * Y - a * X) * pY;
        double dNX = grX * S + r * pX - a * pY, dNY = grY * S + a * pX + r * pY, dNZ = grZ * S;
        double d2 = den * den;
        double gX = (dNX * den - N * 2 * r * grX) / d2 + pZ * (-Z * grX) / r2;
        double gY = (dNY * den - N * 2 * r * grY) / d2 + pZ * (-Z * grY) / r2;
        double gZ = (dNZ * den - N * 2 * r * grZ) / d2 + pZ * (r - Z * grZ) / r2;
        double dpX = 0.5 * A * A * gfX + f * A * gX, dpY = 0.5 * A * A * gfY + f * A * gY, dpZ = 0.5 * A * A * gfZ + f * A * gZ;
        dxw[0] = dX; dxw[1] = -dZ; dxw[2] = dY;
        dpw[0] = dpX; dpw[1] = -dpZ; dpw[2] = dpY;
        rOut = r;
    }

    static double KerrR(double[] x, double a)
    {
        double Z = -x[1], w = x[0] * x[0] + x[1] * x[1] + x[2] * x[2] - a * a;
        return Math.Sqrt(Math.Max(0.5 * (w + Math.Sqrt(w * w + 4 * a * a * Z * Z)), 1e-12));
    }

    /// <summary>Verfolgt einen Laserstrahl von origin in Richtung dir (vorwärts in der Zeit).</summary>
    public static Path Trace(double[] origin, double[] dir, double chi, double maxR = 250, int maxSteps = 20000)
    {
        double a = chi * M, rplus = M + Math.Sqrt(Math.Max(M * M - a * a, 0));
        double dl = Math.Sqrt(dir[0] * dir[0] + dir[1] * dir[1] + dir[2] * dir[2]);
        var d = new[] { dir[0] / dl, dir[1] / dl, dir[2] / dl };
        var x = (double[])origin.Clone();
        // Anfangsimpuls lichtartig (H = 0), p_t = −1
        double pt = -1;
        {
            double X = x[0], Y = x[2], Z = -x[1];
            double r = KerrR(x, a), den = r * r + a * a, f = 2 * M * r * r * r / (r * r * r * r + a * a * Z * Z);
            double c = ((r * X + a * Y) * d[0] + (r * Y - a * X) * d[2]) / den + Z / r * (-d[1]);
            double q = 1 - f * c * c;
            double k = (-f * c * pt + Math.Sqrt(f * f * c * c + q * (1 + f))) / q;
            d = new[] { k * d[0], k * d[1], k * d[2] };
        }
        var p = d;
        var path = new Path();
        var cx = x[1] * dir[2] - x[2] * dir[1]; var cy = x[2] * dir[0] - x[0] * dir[2]; var cz = x[0] * dir[1] - x[1] * dir[0];
        path.Impact = Math.Sqrt(cx * cx + cy * cy + cz * cz) / dl;
        path.ClosestR = double.MaxValue;
        double lastAng = Math.Atan2(x[2], x[0]), swept = 0;
        var k1x = new double[3]; var k1p = new double[3]; var k2x = new double[3]; var k2p = new double[3];
        var k3x = new double[3]; var k3p = new double[3]; var k4x = new double[3]; var k4p = new double[3];
        var tx = new double[3]; var tp = new double[3];
        path.Points.Add((x[0], x[1], x[2]));
        double R0 = Math.Sqrt(x[0] * x[0] + x[1] * x[1] + x[2] * x[2]);
        for (int i = 0; i < maxSteps; i++)
        {
            Deriv(x, p, a, pt, k1x, k1p, out double r);
            path.ClosestR = Math.Min(path.ClosestR, r);
            if (r < rplus * 1.001) { path.Fate = 0; break; }
            double R = Math.Sqrt(x[0] * x[0] + x[1] * x[1] + x[2] * x[2]);
            if (R > Math.Max(maxR, R0 * 1.5) && x[0] * k1x[0] + x[1] * k1x[1] + x[2] * k1x[2] > 0) { path.Fate = 1; break; }
            double speed = Math.Sqrt(k1x[0] * k1x[0] + k1x[1] * k1x[1] + k1x[2] * k1x[2]);
            double h = 0.01 * R * Math.Clamp((r - rplus) * 2, 0.02, 1) / Math.Max(speed, 0.2);
            for (int j = 0; j < 3; j++) { tx[j] = x[j] + 0.5 * h * k1x[j]; tp[j] = p[j] + 0.5 * h * k1p[j]; }
            Deriv(tx, tp, a, pt, k2x, k2p, out _);
            for (int j = 0; j < 3; j++) { tx[j] = x[j] + 0.5 * h * k2x[j]; tp[j] = p[j] + 0.5 * h * k2p[j]; }
            Deriv(tx, tp, a, pt, k3x, k3p, out _);
            for (int j = 0; j < 3; j++) { tx[j] = x[j] + h * k3x[j]; tp[j] = p[j] + h * k3p[j]; }
            Deriv(tx, tp, a, pt, k4x, k4p, out _);
            for (int j = 0; j < 3; j++)
            {
                x[j] += h / 6 * (k1x[j] + 2 * k2x[j] + 2 * k3x[j] + k4x[j]);
                p[j] += h / 6 * (k1p[j] + 2 * k2p[j] + 2 * k3p[j] + k4p[j]);
            }
            double ang = Math.Atan2(x[2], x[0]);
            double dAng = ang - lastAng;
            if (dAng > Math.PI) dAng -= 2 * Math.PI; else if (dAng < -Math.PI) dAng += 2 * Math.PI;
            swept += dAng; lastAng = ang;
            if (i % 3 == 0) path.Points.Add((x[0], x[1], x[2]));
            path.Fate = 2;
        }
        path.Points.Add((x[0], x[1], x[2]));
        path.Orbits = Math.Abs(swept) / (2 * Math.PI);
        if (path.Fate == 1)
        {
            Deriv(x, p, a, pt, k1x, k1p, out _);
            double s = Math.Sqrt(k1x[0] * k1x[0] + k1x[1] * k1x[1] + k1x[2] * k1x[2]);
            double dot = (k1x[0] * dir[0] + k1x[1] * dir[1] + k1x[2] * dir[2]) / (s * dl);
            path.Deflection = Math.Acos(Math.Clamp(dot, -1, 1)) * 180 / Math.PI;
        }
        return path;
    }
}
