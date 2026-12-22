using System.Diagnostics;
using PrimSieb.Ai;

namespace PrimSieb.Singularity;

/// <summary>
/// Trainiert das Hochskalier-Netz auf Bildern des eigenen Renderers (wie DLSS: gelernt wird aus dem Spiel selbst).
/// Eingabe: halbe Auflösung, wenige Strahlen pro Pixel. Ziel: doppelte Auflösung, 64 Strahlen pro Pixel.
/// Beides Reinhard-komprimiert; das Netz lernt nur den Rest zur bikubischen Vergrößerung (Residuum).
/// Rechnung auf der CPU: jede Faltung als Matrixmultiplikation (im2col + GEMM), Adam-Optimierer, L1-Verlust.
/// </summary>
public sealed class SrTrainer
{
    public const int Patch = 48, Border = 6;
    readonly List<float[]> _in = new(), _res = new(), _base = new();   // je Ausschnitt: LR [3,P,P], Residuum/Basis HR [3,2P,2P]
    readonly Random _rnd = new(11);
    public Action<string> Log = _ => { };

    // ------------------------------------------------------------------------------------------------ Daten
    static float Comp(float v) { v = Math.Max(v, 0); return v / (1 + v); }

    /// <summary>Catmull-Rom wie im Shader (srOut): HR-Pixel x ↔ LR-Position (x + 0,5)/2 − 0,5, Rand geklemmt.</summary>
    static float[] Bicubic(float[] lr, int w, int h)
    {
        int W = w * 2, H = h * 2;
        var o = new float[3 * W * H];
        static void Wts(float t, Span<float> w) { float t2 = t * t, t3 = t2 * t; w[0] = -0.5f * t3 + t2 - 0.5f * t; w[1] = 1.5f * t3 - 2.5f * t2 + 1; w[2] = -1.5f * t3 + 2 * t2 + 0.5f * t; w[3] = 0.5f * t3 - 0.5f * t2; }
        Parallel.For(0, H, Y =>
        {
            Span<float> wx = stackalloc float[4], wy = stackalloc float[4];
            float py = (Y + 0.5f) * 0.5f - 0.5f; int iy = (int)MathF.Floor(py); Wts(py - iy, wy);
            for (int X = 0; X < W; X++)
            {
                float px = (X + 0.5f) * 0.5f - 0.5f; int ix = (int)MathF.Floor(px); Wts(px - ix, wx);
                for (int c = 0; c < 3; c++)
                {
                    float s = 0;
                    for (int j = 0; j < 4; j++)
                    {
                        int yy = Math.Clamp(iy - 1 + j, 0, h - 1);
                        float row = 0;
                        for (int i = 0; i < 4; i++) row += lr[(c * h + yy) * w + Math.Clamp(ix - 1 + i, 0, w - 1)] * wx[i];
                        s += row * wy[j];
                    }
                    o[(c * H + Y) * W + X] = s;
                }
            }
        });
        return o;
    }

    /// <summary>Szenen rendern und Ausschnitte sammeln. lrW × lrH = Eingabegröße (Ziel doppelt so groß).</summary>
    public void Generate(SingRenderer r, int scenes, int lrW, int lrH, int patchesPerScene)
    {
        var sw = Stopwatch.StartNew();
        for (int s = 0; s < scenes; s++)
        {
            var sc = RandomScene();
            int spp = new[] { 1, 2, 2, 4 }[_rnd.Next(4)];
            var lr = r.RenderHdr(sc, lrW, lrH, spp, 1);
            var hr = r.RenderHdr(sc, lrW * 2, lrH * 2, 16, 4);
            for (int i = 0; i < lr.Length; i++) lr[i] = Comp(lr[i]);
            for (int i = 0; i < hr.Length; i++) hr[i] = Comp(hr[i]);
            var up = Bicubic(lr, lrW, lrH);
            int W = lrW * 2;
            for (int k = 0; k < patchesPerScene; k++)
            {
                int x0 = _rnd.Next(lrW - Patch), y0 = _rnd.Next(lrH - Patch);
                var pi = new float[3 * Patch * Patch];
                var pr = new float[3 * 4 * Patch * Patch];
                var pb = new float[3 * 4 * Patch * Patch];
                for (int c = 0; c < 3; c++)
                {
                    for (int y = 0; y < Patch; y++)
                        Array.Copy(lr, (c * lrH + y0 + y) * lrW + x0, pi, (c * Patch + y) * Patch, Patch);
                    for (int y = 0; y < 2 * Patch; y++)
                        for (int x = 0; x < 2 * Patch; x++)
                        {
                            int src = (c * lrH * 2 + 2 * y0 + y) * W + 2 * x0 + x, dst = (c * 2 * Patch + y) * 2 * Patch + x;
                            pr[dst] = hr[src] - up[src];
                            pb[dst] = up[src];
                        }
                }
                _in.Add(pi); _res.Add(pr); _base.Add(pb);
            }
            if (s % 10 == 9) Log($"Daten: {s + 1}/{scenes} Szenen, {_in.Count} Ausschnitte ({sw.Elapsed.TotalSeconds:F0} s)");
        }
    }

    SingScene RandomScene()
    {
        var s = new SingScene
        {
            Time = _rnd.NextDouble() * 200, Spin = _rnd.Next(3) switch { 0 => 0, 1 => 0.9, _ => 0.99 * _rnd.NextDouble() },
            Jet = _rnd.NextDouble() < 0.35 ? 0.5 + _rnd.NextDouble() : 0, Quality = 1, FreezeParticles = true,
            Exposure = 0.6 + 0.6 * _rnd.NextDouble(), Temperature = 4500 + 5000 * _rnd.NextDouble(), Fov = (float)(40 + 30 * _rnd.NextDouble()),
            Doppler = _rnd.NextDouble() < 0.85,
        };
        double dist = 8 + Math.Pow(_rnd.NextDouble(), 1.5) * 70;
        s.Orbit(dist, _rnd.NextDouble() * Math.PI * 2, (_rnd.NextDouble() - 0.5) * 1.2);
        // Blickrichtung etwas neben das Loch, damit auch Sterne, Scheibenrand und Gürtel vorkommen
        s.CamTarget = new System.Numerics.Vector3((float)(_rnd.NextDouble() - 0.5) * 12, (float)(_rnd.NextDouble() - 0.5) * 6, (float)(_rnd.NextDouble() - 0.5) * 12);
        return s;
    }

    // ------------------------------------------------------------------------------------------------ Netz (CPU)
    sealed class Layer
    {
        public int Cin, Cout, K;
        public float[] W, B, gW, gB, mW, vW, mB, vB;
    }

    static void Im2Col(float[] x, int C, int H, int Wd, int K, int nImg, float[] cols)
    {
        // x: [nImg][C][H][W] → cols: [C·K·K][nImg·H·W]
        int P = H * Wd, N = nImg * P, pad = K / 2;
        Parallel.For(0, C * K * K, row =>
        {
            int c = row / (K * K), ky = row / K % K, kx = row % K;
            int o = row * N;
            for (int n = 0; n < nImg; n++)
            {
                int bx = (n * C + c) * P;
                for (int y = 0; y < H; y++)
                {
                    int sy = y + ky - pad;
                    int dst = o + n * P + y * Wd;
                    if (sy < 0 || sy >= H) { Array.Clear(cols, dst, Wd); continue; }
                    for (int xx = 0; xx < Wd; xx++)
                    {
                        int sx = xx + kx - pad;
                        cols[dst + xx] = sx >= 0 && sx < Wd ? x[bx + sy * Wd + sx] : 0f;
                    }
                }
            }
        });
    }

    static void Col2Im(float[] cols, int C, int H, int Wd, int K, int nImg, float[] dx)
    {
        int P = H * Wd, N = nImg * P, pad = K / 2;
        Array.Clear(dx);
        Parallel.For(0, nImg * C, nc =>
        {
            int n = nc / C, c = nc % C, bx = nc * P;
            for (int ky = 0; ky < K; ky++)
                for (int kx = 0; kx < K; kx++)
                {
                    int o = ((c * K + ky) * K + kx) * N + n * P;
                    for (int y = 0; y < H; y++)
                    {
                        int sy = y + ky - pad;
                        if (sy < 0 || sy >= H) continue;
                        for (int xx = 0; xx < Wd; xx++)
                        {
                            int sx = xx + kx - pad;
                            if (sx >= 0 && sx < Wd) dx[bx + sy * Wd + sx] += cols[o + y * Wd + xx];
                        }
                    }
                }
        });
    }

    static float[] Transpose(float[] a, int rows, int cols)
    {
        var t = new float[a.Length];
        Parallel.For(0, rows, r => { for (int c = 0; c < cols; c++) t[(long)c * rows + r] = a[(long)r * cols + c]; });
        return t;
    }

    /// <summary>Trainieren; Rückgabe: Gewichte. Die letzten 10 % der Ausschnitte dienen zur Kontrolle.</summary>
    public SrWeights Train(int channels, int steps, int batch = 8)
    {
        var w0 = SrWeights.Random(channels);
        var L = new Layer[4];
        for (int l = 0; l < 4; l++)
            L[l] = new Layer
            {
                Cin = w0.Cin[l], Cout = w0.Cout[l], K = SrWeights.K[l], W = w0.Wt[l], B = w0.Bias[l],
                gW = new float[w0.Wt[l].Length], gB = new float[w0.Bias[l].Length], mW = new float[w0.Wt[l].Length], vW = new float[w0.Wt[l].Length],
                mB = new float[w0.Bias[l].Length], vB = new float[w0.Bias[l].Length],
            };
        int nVal = Math.Max(8, _in.Count / 10), nTrain = _in.Count - nVal;
        int P = Patch, PP = P * P;
        var sw = Stopwatch.StartNew();
        double lossAvg = 0;
        for (int step = 1; step <= steps; step++)
        {
            var idx = Enumerable.Range(0, batch).Select(_ => _rnd.Next(nTrain)).ToArray();
            // zufällig spiegeln/drehen (Datenvermehrung) ist bei gerichteter Scheibe/Doppler nicht sinnvoll → nur Originale
            var x = new float[batch * 3 * PP];
            for (int b = 0; b < batch; b++) Array.Copy(_in[idx[b]], 0, x, b * 3 * PP, 3 * PP);
            var (loss, _) = ForwardBackward(L, x, idx.Select(i => _res[i]).ToArray(), batch, true);
            lossAvg = step == 1 ? loss : 0.98 * lossAvg + 0.02 * loss;
            double lr = 1e-3 * (step < steps * 0.6 ? 1 : step < steps * 0.85 ? 0.3 : 0.1);
            Adam(L, lr, step);
            if (step % 100 == 0) Log($"Schritt {step}/{steps}: L1 {lossAvg:F5} ({sw.Elapsed.TotalSeconds:F0} s)");
        }
        // Kontrolle: Netz gegen bikubisch (PSNR auf komprimierten Werten, innerer Bereich)
        double mseNet = 0, mseBic = 0; long cnt = 0;
        for (int v = nTrain; v < _in.Count; v += batch)
        {
            int nb = Math.Min(batch, _in.Count - v);
            var x = new float[nb * 3 * PP];
            for (int b = 0; b < nb; b++) Array.Copy(_in[v + b], 0, x, b * 3 * PP, 3 * PP);
            var (_, pred) = ForwardBackward(L, x, Enumerable.Range(v, nb).Select(i => _res[i]).ToArray(), nb, false);
            int H2 = 2 * P;
            for (int b = 0; b < nb; b++)
                for (int c = 0; c < 3; c++)
                    for (int y = 2 * Border; y < H2 - 2 * Border; y++)
                        for (int xx = 2 * Border; xx < H2 - 2 * Border; xx++)
                        {
                            int i = (c * H2 + y) * H2 + xx;
                            float t = _res[v + b][i], pr = pred[b][i];
                            mseNet += (pr - t) * (pr - t); mseBic += t * t; cnt++;
                        }
        }
        double psnrNet = 10 * Math.Log10(1 / (mseNet / cnt)), psnrBic = 10 * Math.Log10(1 / (mseBic / cnt));
        Log($"Kontrolle ({nVal} Ausschnitte): bikubisch {psnrBic:F2} dB → Netz {psnrNet:F2} dB (+{psnrNet - psnrBic:F2} dB)");
        w0.TrainedIterations = steps; w0.TrainLoss = psnrNet; w0.BicubicLoss = psnrBic;
        return w0;
    }

    /// <summary>Vorwärts (und bei train rückwärts) für einen Stapel. Rückgabe: L1-Verlust und Vorhersage (Residuum HR je Bild).</summary>
    static (double loss, float[][] pred) ForwardBackward(Layer[] L, float[] x0, float[][] target, int nb, bool train)
    {
        int P = Patch, PP = P * P, N = nb * PP;
        var acts = new float[5][];                      // acts[l] = Eingang von Schicht l in [n][C][P][P]
        var cols = new float[4][];
        var pre = new float[4][];                       // Ausgänge vor ReLU in [C][n·PP]
        acts[0] = x0;
        for (int l = 0; l < 4; l++)
        {
            var ly = L[l];
            int kk = ly.Cin * ly.K * ly.K;
            cols[l] = new float[(long)kk * N];
            Im2Col(acts[l], ly.Cin, P, P, ly.K, nb, cols[l]);
            var y = new float[(long)ly.Cout * N];
            CpuGemm.GemmRect(ly.W, cols[l], y, ly.Cout, kk, N);
            Parallel.For(0, ly.Cout, c => { float b = ly.B[c]; for (int i = 0; i < N; i++) y[(long)c * N + i] += b; });
            pre[l] = y;
            // [C][n·PP] → [n][C][PP], ReLU in den ersten drei Schichten
            var a = new float[(long)nb * ly.Cout * PP];
            bool relu = l < 3;
            Parallel.For(0, ly.Cout, c =>
            {
                for (int n = 0; n < nb; n++)
                    for (int i = 0; i < PP; i++)
                    {
                        float v = y[(long)c * N + n * PP + i];
                        a[((long)n * ly.Cout + c) * PP + i] = relu ? Math.Max(v, 0) : v;
                    }
            });
            acts[l + 1] = a;
        }
        // Tiefe → Raum (DCR): out[c][2y+i][2x+j] = in[(i·2+j)·3+c][y][x]
        int H2 = 2 * P;
        var pred = new float[nb][];
        double loss = 0; long cnt = 0;
        var dOut = new float[(long)nb * 12 * PP];
        for (int n = 0; n < nb; n++)
        {
            var o = new float[3 * H2 * H2];
            for (int c = 0; c < 3; c++)
                for (int y = 0; y < P; y++)
                    for (int xx = 0; xx < P; xx++)
                        for (int i = 0; i < 2; i++)
                            for (int j = 0; j < 2; j++)
                            {
                                int ch = (i * 2 + j) * 3 + c;
                                int hi = (c * H2 + 2 * y + i) * H2 + 2 * xx + j;
                                float v = acts[4][((long)n * 12 + ch) * PP + y * P + xx];
                                o[hi] = v;
                                bool inner = y >= Border && y < P - Border && xx >= Border && xx < P - Border;
                                if (inner)
                                {
                                    float d = v - target[n][hi];
                                    loss += Math.Abs(d); cnt++;
                                    if (train) dOut[((long)n * 12 + ch) * PP + y * P + xx] = Math.Sign(d);
                                }
                            }
            pred[n] = o;
        }
        loss /= Math.Max(1, cnt);
        if (!train) return (loss, pred);
        float scale = 1f / cnt;
        for (long i = 0; i < dOut.Length; i++) dOut[i] *= scale;

        // Rückwärts
        var dA = dOut;                                  // Gradient nach dem Ausgang von Schicht l in [n][C][PP]
        for (int l = 3; l >= 0; l--)
        {
            var ly = L[l];
            int kk = ly.Cin * ly.K * ly.K;
            // [n][C][PP] → dY [C][n·PP], ReLU-Maske
            var dY = new float[(long)ly.Cout * N];
            bool relu = l < 3;
            var y = pre[l];
            Parallel.For(0, ly.Cout, c =>
            {
                for (int n = 0; n < nb; n++)
                    for (int i = 0; i < PP; i++)
                    {
                        long yi = (long)c * N + n * PP + i;
                        float g = dA[((long)n * ly.Cout + c) * PP + i];
                        dY[yi] = relu && y[yi] <= 0 ? 0 : g;
                    }
            });
            // dW = dY · colsᵀ, dB = Σ dY
            var colsT = Transpose(cols[l], kk, N);
            CpuGemm.GemmRect(dY, colsT, ly.gW, ly.Cout, N, kk);
            for (int c = 0; c < ly.Cout; c++) { double s = 0; for (int i = 0; i < N; i++) s += dY[(long)c * N + i]; ly.gB[c] = (float)s; }
            if (l == 0) break;
            // dCols = Wᵀ · dY → dX
            var wT = Transpose(ly.W, ly.Cout, kk);
            var dCols = new float[(long)kk * N];
            CpuGemm.GemmRect(wT, dY, dCols, kk, ly.Cout, N);
            var dX = new float[(long)nb * ly.Cin * PP];
            Col2Im(dCols, ly.Cin, P, P, ly.K, nb, dX);
            dA = dX;
        }
        return (loss, pred);
    }

    static void Adam(Layer[] L, double lr, int t)
    {
        const double b1 = 0.9, b2 = 0.999, eps = 1e-8;
        double c1 = 1 - Math.Pow(b1, t), c2 = 1 - Math.Pow(b2, t);
        foreach (var ly in L)
            foreach (var (p, g, m, v) in new[] { (ly.W, ly.gW, ly.mW, ly.vW), (ly.B, ly.gB, ly.mB, ly.vB) })
                for (int i = 0; i < p.Length; i++)
                {
                    m[i] = (float)(b1 * m[i] + (1 - b1) * g[i]);
                    v[i] = (float)(b2 * v[i] + (1 - b2) * g[i] * g[i]);
                    p[i] -= (float)(lr * (m[i] / c1) / (Math.Sqrt(v[i] / c2) + eps));
                }
    }

    /// <summary>Referenz-Vorwärtsrechnung auf der CPU für ein ganzes Bild (zum Vergleich mit DirectML).</summary>
    public static float[] CpuResidual(SrWeights w, float[] lrComp, int wd, int ht)
    {
        float[] a = lrComp;
        int cin = 3;
        for (int l = 0; l < 4; l++)
        {
            int k = SrWeights.K[l], cout = w.Cout[l], kk = cin * k * k, N = wd * ht;
            var cols = new float[(long)kk * N];
            Im2Col(a, cin, ht, wd, k, 1, cols);
            var y = new float[(long)cout * N];
            CpuGemm.GemmRect(w.Wt[l], cols, y, cout, kk, N);
            for (int c = 0; c < cout; c++) for (int i = 0; i < N; i++) { float v = y[(long)c * N + i] + w.Bias[l][c]; y[(long)c * N + i] = l < 3 ? Math.Max(v, 0) : v; }
            a = y; cin = cout;
        }
        int W2 = wd * 2, H2 = ht * 2;
        var o = new float[3 * W2 * H2];
        for (int c = 0; c < 3; c++)
            for (int yy = 0; yy < ht; yy++)
                for (int xx = 0; xx < wd; xx++)
                    for (int i = 0; i < 2; i++)
                        for (int j = 0; j < 2; j++)
                            o[(c * H2 + 2 * yy + i) * W2 + 2 * xx + j] = a[((i * 2 + j) * 3 + c) * wd * ht + yy * wd + xx];
        return o;
    }
}
