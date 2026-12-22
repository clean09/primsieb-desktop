using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using PrimSieb.Core;

namespace PrimSieb.MathLab;

/// <summary>
/// N-Körper-Gravitationssimulation (alle Paare, O(N²)): zwei kollidierende Scheibengalaxien.
/// GPU: OpenCL mit Kacheln im Local Memory. CPU: AVX, alle Kerne.
/// Leistung in Interaktionen/s; üblich sind 20 Rechenoperationen pro Interaktion (GFLOPS).
/// Kontrolle: Beschleunigungen gegen doppelt genaue CPU-Rechnung, Energieerhaltung.
/// </summary>
public sealed class NBody : IDisposable
{
    public const double FlopsPerInteraction = 20;
    public readonly int N;
    public readonly bool Gpu;
    public readonly float[] Pos;       // x,y,z,m je Körper
    public readonly float[] Vel;       // vx,vy,vz,Gruppe
    const float Eps2 = 0.05f;
    public float Dt = 0.01f;

    ClRuntime _cl;
    IntPtr _p0, _p1, _v, _acc;
    int _wg;
    bool _flip;
    // CPU: SoA
    float[] _x, _y, _z, _m, _vx, _vy, _vz;

    const string Src = @"
__kernel void step(__global const float4* pos, __global float4* npos, __global float4* vel,
                   const int n, const float dt, const float eps2, __local float4* tile)
{
    int i = get_global_id(0), lid = get_local_id(0), lsz = get_local_size(0);
    float4 p = i < n ? pos[i] : (float4)(0);
    float3 acc = (float3)(0);
    for (int t = 0; t < n; t += lsz) {
        tile[lid] = t + lid < n ? pos[t + lid] : (float4)(0);
        barrier(CLK_LOCAL_MEM_FENCE);
        for (int j = 0; j < lsz; ++j) {
            float4 q = tile[j];
            float3 d = q.xyz - p.xyz;
            float r2 = dot(d, d) + eps2;
            float inv = native_rsqrt(r2);
            acc += d * (q.w * inv * inv * inv);
        }
        barrier(CLK_LOCAL_MEM_FENCE);
    }
    if (i < n) {
        float4 v = vel[i];
        v.xyz += acc * dt;
        p.xyz += v.xyz * dt;
        vel[i] = v;
        npos[i] = p;
    }
}
__kernel void accel(__global const float4* pos, __global float4* out, const int n, const float eps2, __local float4* tile)
{
    int i = get_global_id(0), lid = get_local_id(0), lsz = get_local_size(0);
    float4 p = i < n ? pos[i] : (float4)(0);
    float3 acc = (float3)(0);
    for (int t = 0; t < n; t += lsz) {
        tile[lid] = t + lid < n ? pos[t + lid] : (float4)(0);
        barrier(CLK_LOCAL_MEM_FENCE);
        for (int j = 0; j < lsz; ++j) {
            float4 q = tile[j];
            float3 d = q.xyz - p.xyz;
            float r2 = dot(d, d) + eps2;
            float inv = native_rsqrt(r2);
            acc += d * (q.w * inv * inv * inv);
        }
        barrier(CLK_LOCAL_MEM_FENCE);
    }
    if (i < n) out[i] = (float4)(acc, 0);
}";

    public static readonly string[] Scenarios =
        { "Galaxienkollision", "Schwarzes Loch + Galaxie", "Galaxienhaufen (6)", "Kalter Kollaps", "Ring-Galaxie (Wagenrad)" };

    public NBody(int n, bool gpu, ClDevice dev = null, int scenario = 0)
    {
        N = n; Gpu = gpu;
        Pos = new float[n * 4];
        Vel = new float[n * 4];
        switch (scenario)
        {
            case 1: InitBlackHoleGalaxy(); break;
            case 2: InitCluster(); break;
            case 3: InitColdCollapse(); break;
            case 4: InitRingGalaxy(); break;
            default: InitGalaxies(); break;
        }
        if (gpu)
        {
            _cl = new ClRuntime(dev ?? ClDevice.Find(""), Src, "-cl-fast-relaxed-math");
            _wg = 256;
            while (_wg > _cl.MaxWorkGroup("step") || N % _wg != 0) _wg /= 2;
            _p0 = _cl.Buffer(n * 16L); _p1 = _cl.Buffer(n * 16L); _v = _cl.Buffer(n * 16L); _acc = _cl.Buffer(n * 16L);
            _cl.Write(_p0, Pos); _cl.Write(_v, Vel);
        }
        else
        {
            _x = new float[n]; _y = new float[n]; _z = new float[n]; _m = new float[n];
            _vx = new float[n]; _vy = new float[n]; _vz = new float[n];
            for (int i = 0; i < n; i++)
            {
                _x[i] = Pos[4 * i]; _y[i] = Pos[4 * i + 1]; _z[i] = Pos[4 * i + 2]; _m[i] = Pos[4 * i + 3];
                _vx[i] = Vel[4 * i]; _vy[i] = Vel[4 * i + 1]; _vz[i] = Vel[4 * i + 2];
            }
        }
    }

    void Set(int i, double x, double y, double z, double m, double vx, double vy, double vz, int group)
    {
        Pos[4 * i] = (float)x; Pos[4 * i + 1] = (float)y; Pos[4 * i + 2] = (float)z; Pos[4 * i + 3] = (float)m;
        Vel[4 * i] = (float)vx; Vel[4 * i + 1] = (float)vy; Vel[4 * i + 2] = (float)vz; Vel[4 * i + 3] = group;
    }

    /// <summary>
    /// Scheibengalaxie aus count Sternen ab Index start (exponentielle Scheibe, Kreisbahnen um die eingeschlossene Masse).
    /// centralMass: zusätzliche Punktmasse im Zentrum (wird nicht hier gesetzt, nur für die Bahngeschwindigkeit).
    /// </summary>
    void AddDisk(Random r, int start, int count, double mass, double scale, double cx, double cy, double cz,
                 double vx, double vy, double vz, double tiltX, double tiltZ, int group, double centralMass = 0, double thick = 0.1)
    {
        double mi = mass / count;
        for (int k = 0; k < count; k++)
        {
            double rad = -Math.Log(1 - r.NextDouble() * 0.985) * scale + 0.05;
            double ang = r.NextDouble() * Math.PI * 2;
            double x = rad * Math.Cos(ang), z = rad * Math.Sin(ang), y = (r.NextDouble() - 0.5) * thick * scale;
            double menc = mass * (1 - Math.Exp(-rad / scale) * (1 + rad / scale)) + centralMass;
            double v = Math.Sqrt(menc / Math.Sqrt(rad * rad + Eps2));
            double ux = -v * Math.Sin(ang), uz = v * Math.Cos(ang), uy = 0;
            Rot(ref x, ref y, ref z, tiltX, tiltZ); Rot(ref ux, ref uy, ref uz, tiltX, tiltZ);
            Set(start + k, x + cx, y + cy, z + cz, mi, ux + vx, uy + vy, uz + vz, group);
        }
    }

    static void Rot(ref double x, ref double y, ref double z, double ax, double az)
    {
        double y1 = y * Math.Cos(ax) - z * Math.Sin(ax), z1 = y * Math.Sin(ax) + z * Math.Cos(ax);
        double x2 = x * Math.Cos(az) - y1 * Math.Sin(az), y2 = x * Math.Sin(az) + y1 * Math.Cos(az);
        x = x2; y = y2; z = z1;
    }

    /// <summary>Supermassereiches Schwarzes Loch (halbe Gesamtmasse) mit Sternscheibe und Bulge.</summary>
    void InitBlackHoleGalaxy()
    {
        var r = new Random(7);
        Set(0, 0, 0, 0, 0.35, 0, 0, 0, 5);
        int bulge = N / 8;
        for (int k = 1; k <= bulge; k++)
        {
            // kleine, heiße Kugel um das Loch
            double rad = 0.4 + 1.2 * Math.Pow(r.NextDouble(), 0.7);
            double th = Math.Acos(2 * r.NextDouble() - 1), ph = r.NextDouble() * 2 * Math.PI;
            double x = rad * Math.Sin(th) * Math.Cos(ph), y = rad * Math.Cos(th) * 0.6, z = rad * Math.Sin(th) * Math.Sin(ph);
            double v = Math.Sqrt(0.35 / Math.Sqrt(rad * rad + Eps2)) * 0.8;
            double ux = -v * Math.Sin(ph), uz = v * Math.Cos(ph);
            Set(k, x, y, z, 0.1 / bulge, ux + (r.NextDouble() - 0.5) * 0.2 * v, (r.NextDouble() - 0.5) * 0.3 * v, uz, 4);
        }
        AddDisk(r, bulge + 1, N - bulge - 1, 0.55, 2.8, 0, 0, 0, 0, 0, 0, 0.25, 0.1, 0, 0.45, 0.05);
    }

    /// <summary>Sechs kleine Galaxien fallen zu einem Haufen zusammen.</summary>
    void InitCluster()
    {
        var r = new Random(11);
        int g = 6, per = N / g;
        for (int k = 0; k < g; k++)
        {
            int count = k == g - 1 ? N - per * (g - 1) : per;
            double th = Math.Acos(2 * r.NextDouble() - 1), ph = r.NextDouble() * 2 * Math.PI, d = 8 + 6 * r.NextDouble();
            double cx = d * Math.Sin(th) * Math.Cos(ph), cy = d * Math.Cos(th) * 0.6, cz = d * Math.Sin(th) * Math.Sin(ph);
            AddDisk(r, k * per, count, 1.0 / g, 0.9, cx, cy, cz, -cz * 0.012, (r.NextDouble() - 0.5) * 0.05, cx * 0.012,
                    r.NextDouble() * 3, r.NextDouble() * 3, k);
        }
    }

    /// <summary>Gleichmäßige, ruhende Kugel – stürzt in sich zusammen und bildet einen Haufen mit Halo.</summary>
    void InitColdCollapse()
    {
        var r = new Random(5);
        for (int k = 0; k < N; k++)
        {
            double rad = 10 * Math.Cbrt(r.NextDouble());
            double th = Math.Acos(2 * r.NextDouble() - 1), ph = r.NextDouble() * 2 * Math.PI;
            double x = rad * Math.Sin(th) * Math.Cos(ph), y = rad * Math.Cos(th), z = rad * Math.Sin(th) * Math.Sin(ph);
            Set(k, x, y, z, 1.0 / N, -z * 0.004, 0, x * 0.004, rad < 5 ? 0 : 1);
        }
    }

    /// <summary>Kompakte Zwerggalaxie fällt senkrecht durch eine Scheibe → ringförmige Dichtewelle (Wagenrad-Galaxie).</summary>
    void InitRingGalaxy()
    {
        var r = new Random(3);
        int intr = N / 6;
        AddDisk(r, 0, N - intr, 0.75, 2.4, 0, 0, 0, 0, 0, 0, 0.35, 0.0, 0);
        for (int k = N - intr; k < N; k++)
        {
            // Plummer-Kugel (Radius 0,6) oberhalb der Scheibe, fällt nach unten
            double u = r.NextDouble() * 0.99, rad = 0.6 / Math.Sqrt(Math.Pow(u, -2.0 / 3) - 1);
            rad = Math.Min(rad, 3);
            double th = Math.Acos(2 * r.NextDouble() - 1), ph = r.NextDouble() * 2 * Math.PI;
            double x = rad * Math.Sin(th) * Math.Cos(ph), y = rad * Math.Cos(th), z = rad * Math.Sin(th) * Math.Sin(ph);
            Rot(ref x, ref y, ref z, 0.35, 0);
            Set(k, x, y + 11 * Math.Cos(0.35), z + 11 * Math.Sin(0.35), 0.25 / intr, 0, -0.55 * Math.Cos(0.35), -0.55 * Math.Sin(0.35), 1);
        }
    }

    /// <summary>Zwei rotierende Scheibengalaxien auf Kollisionskurs (G = 1).</summary>
    void InitGalaxies()
    {
        var r = new Random(42);
        double totalMass = 1.0;
        float mi = (float)(totalMass / N);
        for (int i = 0; i < N; i++)
        {
            int g = i < N / 2 ? 0 : 1;
            double cx = g == 0 ? -6 : 6, cy = g == 0 ? -1.5 : 1.5, cvx = g == 0 ? 0.08 : -0.08;
            double tilt = g == 0 ? 0.3 : -0.5;
            // exponentielle Scheibe
            double rad = -Math.Log(1 - r.NextDouble() * 0.98) * 1.2 + 0.05;
            double ang = r.NextDouble() * Math.PI * 2;
            double x = rad * Math.Cos(ang), y = rad * Math.Sin(ang), z = (r.NextDouble() - 0.5) * 0.1;
            double menc = 0.5 * totalMass * (1 - Math.Exp(-rad / 1.2) * (1 + rad / 1.2));
            double v = Math.Sqrt(menc / Math.Sqrt(rad * rad + Eps2)) * 1.0;
            double vx = -v * Math.Sin(ang), vy = v * Math.Cos(ang), vz = 0;
            if (g == 1) { vx = -vx; vy = -vy; }
            // Neigung um die x-Achse
            double y2 = y * Math.Cos(tilt) - z * Math.Sin(tilt), z2 = y * Math.Sin(tilt) + z * Math.Cos(tilt);
            double vy2 = vy * Math.Cos(tilt) - vz * Math.Sin(tilt), vz2 = vy * Math.Sin(tilt) + vz * Math.Cos(tilt);
            Pos[4 * i] = (float)(x + cx); Pos[4 * i + 1] = (float)(y2 + cy); Pos[4 * i + 2] = (float)z2; Pos[4 * i + 3] = mi;
            Vel[4 * i] = (float)(vx + cvx); Vel[4 * i + 1] = (float)vy2; Vel[4 * i + 2] = (float)vz2; Vel[4 * i + 3] = g;
        }
    }

    /// <summary>k Zeitschritte.</summary>
    public void Steps(int k)
    {
        if (Gpu)
        {
            for (int s = 0; s < k; s++)
            {
                var src = _flip ? _p1 : _p0; var dst = _flip ? _p0 : _p1;
                _cl.Arg("step", 0, src); _cl.Arg("step", 1, dst); _cl.Arg("step", 2, _v);
                _cl.Arg("step", 3, N); _cl.Arg("step", 4, Dt); _cl.Arg("step", 5, Eps2); _cl.LocalArg("step", 6, _wg * 16L);
                _cl.Run("step", N, _wg);
                _flip = !_flip;
            }
            _cl.Finish();
        }
        else
            for (int s = 0; s < k; s++) CpuStep();
    }

    /// <summary>Aktuelle Positionen nach Pos holen (für die Anzeige).</summary>
    public void Fetch()
    {
        if (Gpu) { _cl.Read(_flip ? _p1 : _p0, Pos); _cl.Read(_v, Vel); }
        else
            for (int i = 0; i < N; i++)
            {
                Pos[4 * i] = _x[i]; Pos[4 * i + 1] = _y[i]; Pos[4 * i + 2] = _z[i];
                Vel[4 * i] = _vx[i]; Vel[4 * i + 1] = _vy[i]; Vel[4 * i + 2] = _vz[i];
            }
    }

    unsafe void CpuStep()
    {
        var ax = new float[N]; var ay = new float[N]; var az = new float[N];
        CpuAccel(ax, ay, az);
        float dt = Dt;
        Parallel.For(0, N, i =>
        {
            _vx[i] += ax[i] * dt; _vy[i] += ay[i] * dt; _vz[i] += az[i] * dt;
        });
        Parallel.For(0, N, i => { _x[i] += _vx[i] * dt; _y[i] += _vy[i] * dt; _z[i] += _vz[i] * dt; });
    }

    unsafe void CpuAccel(float[] ax, float[] ay, float[] az)
    {
        int n = N;
        int chunk = 64;
        Parallel.For(0, (n + chunk - 1) / chunk, c =>
        {
            fixed (float* X = _x, Y = _y, Z = _z, M = _m)
            {
                for (int i = c * chunk; i < Math.Min(n, (c + 1) * chunk); i++)
                {
                    var px = Vector256.Create(X[i]); var py = Vector256.Create(Y[i]); var pz = Vector256.Create(Z[i]);
                    var eps = Vector256.Create(Eps2);
                    Vector256<float> sx = default, sy = default, sz = default;
                    var half = Vector256.Create(0.5f); var three = Vector256.Create(1.5f);
                    for (int j = 0; j + 8 <= n; j += 8)
                    {
                        var dx = Avx.Subtract(Avx.LoadVector256(X + j), px);
                        var dy = Avx.Subtract(Avx.LoadVector256(Y + j), py);
                        var dz = Avx.Subtract(Avx.LoadVector256(Z + j), pz);
                        var r2 = Fma.MultiplyAdd(dx, dx, Fma.MultiplyAdd(dy, dy, Fma.MultiplyAdd(dz, dz, eps)));
                        var inv = Avx.ReciprocalSqrt(r2);
                        // ein Newton-Schritt: inv·(1.5 − 0.5·r2·inv²)
                        inv = Avx.Multiply(inv, Fma.MultiplyAddNegated(Avx.Multiply(half, r2), Avx.Multiply(inv, inv), three));
                        var s = Avx.Multiply(Avx.LoadVector256(M + j), Avx.Multiply(inv, Avx.Multiply(inv, inv)));
                        sx = Fma.MultiplyAdd(dx, s, sx); sy = Fma.MultiplyAdd(dy, s, sy); sz = Fma.MultiplyAdd(dz, s, sz);
                    }
                    float rx = Vector256.Sum(sx), ry = Vector256.Sum(sy), rz = Vector256.Sum(sz);
                    for (int j = n & ~7; j < n; j++)
                    {
                        float dx = X[j] - X[i], dy = Y[j] - Y[i], dz = Z[j] - Z[i];
                        float r2 = dx * dx + dy * dy + dz * dz + Eps2;
                        float inv = 1f / MathF.Sqrt(r2);
                        float s = M[j] * inv * inv * inv;
                        rx += dx * s; ry += dy * s; rz += dz * s;
                    }
                    ax[i] = rx; ay[i] = ry; az[i] = rz;
                }
            }
        });
    }

    /// <summary>Vergleicht die Beschleunigungen von 256 Körpern mit einer doppelt genauen Referenz.</summary>
    public (bool ok, double maxRelErr) VerifyAccel()
    {
        var ax = new float[N]; var ay = new float[N]; var az = new float[N];
        if (Gpu)
        {
            var src = _flip ? _p1 : _p0;
            _cl.Arg("accel", 0, src); _cl.Arg("accel", 1, _acc); _cl.Arg("accel", 2, N); _cl.Arg("accel", 3, Eps2); _cl.LocalArg("accel", 4, _wg * 16L);
            _cl.Run("accel", N, _wg);
            var outp = new float[N * 4];
            _cl.Read(_acc, outp);
            _cl.Read(src, Pos);
            for (int i = 0; i < N; i++) { ax[i] = outp[4 * i]; ay[i] = outp[4 * i + 1]; az[i] = outp[4 * i + 2]; }
        }
        else
        {
            CpuAccel(ax, ay, az);
            Fetch();
        }
        var rnd = new Random(3);
        double worst = 0;
        for (int s = 0; s < 256; s++)
        {
            int i = rnd.Next(N);
            double rx = 0, ry = 0, rz = 0;
            for (int j = 0; j < N; j++)
            {
                double dx = Pos[4 * j] - Pos[4 * i], dy = Pos[4 * j + 1] - Pos[4 * i + 1], dz = Pos[4 * j + 2] - Pos[4 * i + 2];
                double r2 = dx * dx + dy * dy + dz * dz + Eps2;
                double inv = 1 / Math.Sqrt(r2);
                double k = Pos[4 * j + 3] * inv * inv * inv;
                rx += dx * k; ry += dy * k; rz += dz * k;
            }
            double mag = Math.Sqrt(rx * rx + ry * ry + rz * rz);
            double err = Math.Sqrt(Math.Pow(ax[i] - rx, 2) + Math.Pow(ay[i] - ry, 2) + Math.Pow(az[i] - rz, 2)) / Math.Max(mag, 1e-9);
            worst = Math.Max(worst, err);
        }
        return (worst < 5e-3, worst);
    }

    /// <summary>Gesamtenergie (kinetisch + potentiell), doppelt genau, parallel.</summary>
    public double Energy()
    {
        Fetch();
        double kin = 0;
        for (int i = 0; i < N; i++)
            kin += 0.5 * Pos[4 * i + 3] * (Vel[4 * i] * (double)Vel[4 * i] + Vel[4 * i + 1] * (double)Vel[4 * i + 1] + Vel[4 * i + 2] * (double)Vel[4 * i + 2]);
        double pot = 0;
        object lk = new();
        Parallel.For(0, N, () => 0.0, (i, _, acc) =>
        {
            for (int j = i + 1; j < N; j++)
            {
                double dx = Pos[4 * j] - Pos[4 * i], dy = Pos[4 * j + 1] - Pos[4 * i + 1], dz = Pos[4 * j + 2] - Pos[4 * i + 2];
                acc -= Pos[4 * i + 3] * (double)Pos[4 * j + 3] / Math.Sqrt(dx * dx + dy * dy + dz * dz + Eps2);
            }
            return acc;
        }, a => { lock (lk) pot += a; });
        return kin + pot;
    }

    public void Dispose() => _cl?.Dispose();

    /// <summary>Kurzer Lauf ohne Anzeige (Selbsttest).</summary>
    public static string Quick(bool gpu, int n, double seconds)
    {
        using var sim = new NBody(n, gpu);
        var (ok, err) = sim.VerifyAccel();
        double e0 = sim.Energy();
        sim.Steps(2);
        var sw = Stopwatch.StartNew();
        long steps = 0;
        while (sw.Elapsed.TotalSeconds < seconds) { sim.Steps(gpu ? 10 : 1); steps += gpu ? 10 : 1; }
        double t = sw.Elapsed.TotalSeconds;
        double e1 = sim.Energy();
        double ips = (double)n * n * steps / t;
        return $"{(gpu ? "GPU" : "CPU")} N={n}: {ips / 1e9:F1} Mrd Interaktionen/s = {ips * FlopsPerInteraction / 1e9:F0} GFLOPS, Kraft-Fehler {err:E1} ok={ok}, Energie-Drift {(e1 - e0) / Math.Abs(e0) * 100:F3} % über {steps} Schritte";
    }
}
