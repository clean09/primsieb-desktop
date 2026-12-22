using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace PrimSieb.Ai;

/// <summary>
/// KI-Benchmark auf der CPU: Matrix-Multiplikation C = A·B mit SIMD.
///  FP32: FMA-Mikrokern 6×16 (AVX2) bzw. 6×32 (AVX-512), gepackte Blöcke, alle Kerne.
///  INT8: Werte als 16 Bit, VPMADDWD (je 2 Produkte + Summe pro Befehl), 32-Bit-Summen.
///  „ohne SIMD“: dieselbe Rechnung skalar als Vergleich.
/// Werte aus {−1, 0, 1} → das Ergebnis ist exakt und wird stichprobenartig geprüft.
/// </summary>
public static unsafe class CpuGemm
{
    const int MR = 6, KC = 256, MC = 96;

    public static string SimdName =>
        Avx512F.IsSupported ? "AVX-512 + FMA" : Fma.IsSupported ? "AVX2 + FMA" : "SSE";

    public static AiResult Run(string precision, bool simd, int n, double seconds, Func<bool> stop, Action<double, double> progress)
    {
        try
        {
            if (precision == "fp16")
                return new AiResult(precision, simd, 0, false, "FP16-Rechenwerke hat diese CPU nicht", 0);
            if (simd && !Fma.IsSupported) return new AiResult(precision, simd, 0, false, "CPU ohne AVX2/FMA", 0);
            if (!simd) n = Math.Min(n, 512);                // skalar: kleinere Matrix, sonst dauert ein Durchlauf Minuten
            var rnd = new Random(12345);
            var a = new sbyte[n * n];
            var b = new sbyte[n * n];
            for (int i = 0; i < a.Length; i++) { a[i] = (sbyte)rnd.Next(-1, 2); b[i] = (sbyte)rnd.Next(-1, 2); }
            Func<bool> check;
            Action once;
            if (precision == "fp32")
            {
                var A = a.Select(x => (float)x).ToArray();
                var B = b.Select(x => (float)x).ToArray();
                var C = new float[n * n];
                once = simd ? () => GemmF32(A, B, C, n) : () => ScalarF32(A, B, C, n);
                check = () => Verify(a, b, n, (r, c) => C[r * n + c]);
            }
            else
            {
                var C = new int[n * n];
                once = simd ? () => GemmI16(a, b, C, n) : () => ScalarI8(a, b, C, n);
                check = () => Verify(a, b, n, (r, c) => C[r * n + c]);
            }
            once();                                          // Warm-up / JIT
            if (!check()) return new AiResult(precision, simd, 0, false, "Ergebnis falsch", 0);
            double opsPer = 2.0 * n * n * n, ops = 0;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds && !stop())
            {
                double t0 = sw.Elapsed.TotalSeconds;
                once();
                ops += opsPer;
                progress?.Invoke(Math.Min(1, sw.Elapsed.TotalSeconds / seconds), opsPer / (sw.Elapsed.TotalSeconds - t0) / 1e12);
            }
            double total = sw.Elapsed.TotalSeconds;
            bool ok = check();
            return new AiResult(precision, simd, ops / total / 1e12, ok, ok ? null : "Ergebnis falsch", total);
        }
        catch (Exception ex) { return new AiResult(precision, simd, 0, false, ex.Message, 0); }
    }

    static bool Verify(sbyte[] a, sbyte[] b, int n, Func<int, int, double> got)
    {
        var r = new Random(7);
        for (int s = 0; s < 256; s++)
        {
            int i = r.Next(n), j = r.Next(n);
            long e = 0;
            for (int k = 0; k < n; k++) e += a[i * n + k] * b[k * n + j];
            if (Math.Abs(got(i, j) - e) > 0.5) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ skalar
    static void ScalarF32(float[] A, float[] B, float[] C, int n)
    {
        Parallel.For(0, n, i =>
        {
            for (int j = 0; j < n; j++) C[i * n + j] = 0;
            for (int k = 0; k < n; k++)
            {
                float av = A[i * n + k];
                for (int j = 0; j < n; j++) C[i * n + j] += av * B[k * n + j];
            }
        });
    }

    static void ScalarI8(sbyte[] A, sbyte[] B, int[] C, int n)
    {
        Parallel.For(0, n, i =>
        {
            for (int j = 0; j < n; j++) C[i * n + j] = 0;
            for (int k = 0; k < n; k++)
            {
                int av = A[i * n + k];
                for (int j = 0; j < n; j++) C[i * n + j] += av * B[k * n + j];
            }
        });
    }

    // ------------------------------------------------------------------ FP32 SIMD
    static void GemmF32(float[] A, float[] B, float[] C, int n)
    {
        bool wide = Avx512F.IsSupported && PreferWide;
        int NR = wide ? 32 : 16;
        int npan = (n + NR - 1) / NR;
        Array.Clear(C);
        var Bp = new float[(long)KC * npan * NR];
        for (int kb = 0; kb < n; kb += KC)
        {
            int kc = Math.Min(KC, n - kb);
            // B-Block packen: [Panel][k][NR]
            Parallel.For(0, npan, p =>
            {
                fixed (float* bp = &Bp[(long)p * KC * NR])
                    for (int k = 0; k < kc; k++)
                        for (int j = 0; j < NR; j++)
                        {
                            int col = p * NR + j;
                            bp[k * NR + j] = col < n ? B[(kb + k) * n + col] : 0f;
                        }
            });
            int mblocks = (n + MC - 1) / MC;
            Parallel.For(0, mblocks, mbi =>
            {
                int m0 = mbi * MC, mc = Math.Min(MC, n - m0);
                int mpan = (mc + MR - 1) / MR;
                var Ap = new float[mpan * MR * KC];
                fixed (float* ap = Ap)
                {
                    for (int pi = 0; pi < mpan; pi++)
                        for (int k = 0; k < kc; k++)
                            for (int i = 0; i < MR; i++)
                            {
                                int row = m0 + pi * MR + i;
                                ap[pi * MR * KC + k * MR + i] = row < n ? A[row * n + kb + k] : 0f;
                            }
                    fixed (float* bpAll = Bp)
                    fixed (float* c = C)
                        for (int p = 0; p < npan; p++)
                            for (int pi = 0; pi < mpan; pi++)
                            {
                                int r0 = m0 + pi * MR, c0 = p * NR;
                                if (wide) Kernel512(ap + pi * MR * KC, bpAll + (long)p * KC * NR, kc, c, n, r0, c0);
                                else Kernel256(ap + pi * MR * KC, bpAll + (long)p * KC * NR, kc, c, n, r0, c0);
                            }
                }
            });
        }
    }

    /// <summary>Allgemeine FP32-Matrixmultiplikation C[M×N] = A[M×K] · B[K×N] (zeilenweise), alle Kerne.</summary>
    public static void GemmRect(float[] A, float[] B, float[] C, int M, int K, int N)
    {
        bool wide = Avx512F.IsSupported && PreferWide;
        int NR = wide ? 32 : 16;
        int npan = (N + NR - 1) / NR;
        Array.Clear(C, 0, M * N);
        var Bp = new float[(long)KC * npan * NR];
        for (int kb = 0; kb < K; kb += KC)
        {
            int kc = Math.Min(KC, K - kb);
            Parallel.For(0, npan, p =>
            {
                fixed (float* bp = &Bp[(long)p * KC * NR])
                    for (int k = 0; k < kc; k++)
                        for (int j = 0; j < NR; j++)
                        {
                            int col = p * NR + j;
                            bp[k * NR + j] = col < N ? B[(kb + k) * N + col] : 0f;
                        }
            });
            int mblocks = (M + MC - 1) / MC;
            Parallel.For(0, mblocks, mbi =>
            {
                int m0 = mbi * MC, mc = Math.Min(MC, M - m0);
                int mpan = (mc + MR - 1) / MR;
                var Ap = new float[mpan * MR * KC];
                fixed (float* ap = Ap)
                {
                    for (int pi = 0; pi < mpan; pi++)
                        for (int k = 0; k < kc; k++)
                            for (int i = 0; i < MR; i++)
                            {
                                int row = m0 + pi * MR + i;
                                ap[pi * MR * KC + k * MR + i] = row < M ? A[(long)row * K + kb + k] : 0f;
                            }
                    fixed (float* bpAll = Bp)
                    fixed (float* c = C)
                        for (int p = 0; p < npan; p++)
                            for (int pi = 0; pi < mpan; pi++)
                            {
                                int r0 = m0 + pi * MR, c0 = p * NR;
                                if (wide) Kernel512(ap + pi * MR * KC, bpAll + (long)p * KC * NR, kc, c, N, r0, c0, M);
                                else Kernel256(ap + pi * MR * KC, bpAll + (long)p * KC * NR, kc, c, N, r0, c0, M);
                            }
                }
            });
        }
    }

    /// <summary>512-Bit-Kerne verwenden, wenn verfügbar (auf Zen 4 gemessen ≈ 25 % schneller als 256 Bit).</summary>
    public static bool PreferWide = true;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Kernel256(float* ap, float* bp, int kc, float* c, int n, int r0, int c0, int rows = -1)
    {
        Vector256<float> c00 = default, c01 = default, c10 = default, c11 = default, c20 = default, c21 = default,
                         c30 = default, c31 = default, c40 = default, c41 = default, c50 = default, c51 = default;
        for (int k = 0; k < kc; k++)
        {
            var b0 = Avx.LoadVector256(bp); var b1 = Avx.LoadVector256(bp + 8);
            var a = Vector256.Create(ap[0]); c00 = Fma.MultiplyAdd(a, b0, c00); c01 = Fma.MultiplyAdd(a, b1, c01);
            a = Vector256.Create(ap[1]); c10 = Fma.MultiplyAdd(a, b0, c10); c11 = Fma.MultiplyAdd(a, b1, c11);
            a = Vector256.Create(ap[2]); c20 = Fma.MultiplyAdd(a, b0, c20); c21 = Fma.MultiplyAdd(a, b1, c21);
            a = Vector256.Create(ap[3]); c30 = Fma.MultiplyAdd(a, b0, c30); c31 = Fma.MultiplyAdd(a, b1, c31);
            a = Vector256.Create(ap[4]); c40 = Fma.MultiplyAdd(a, b0, c40); c41 = Fma.MultiplyAdd(a, b1, c41);
            a = Vector256.Create(ap[5]); c50 = Fma.MultiplyAdd(a, b0, c50); c51 = Fma.MultiplyAdd(a, b1, c51);
            ap += MR; bp += 16;
        }
        Store256(c, n, r0 + 0, c0, c00, c01, rows); Store256(c, n, r0 + 1, c0, c10, c11, rows); Store256(c, n, r0 + 2, c0, c20, c21, rows);
        Store256(c, n, r0 + 3, c0, c30, c31, rows); Store256(c, n, r0 + 4, c0, c40, c41, rows); Store256(c, n, r0 + 5, c0, c50, c51, rows);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Store256(float* c, int n, int r, int c0, Vector256<float> x0, Vector256<float> x1, int rows)
    {
        if (r >= (rows < 0 ? n : rows)) return;
        float* p = c + (long)r * n + c0;
        if (c0 + 16 <= n)
        {
            Avx.Store(p, Avx.Add(Avx.LoadVector256(p), x0));
            Avx.Store(p + 8, Avx.Add(Avx.LoadVector256(p + 8), x1));
        }
        else
            for (int j = 0; j < 16 && c0 + j < n; j++) p[j] += j < 8 ? x0.GetElement(j) : x1.GetElement(j - 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Kernel512(float* ap, float* bp, int kc, float* c, int n, int r0, int c0, int rows = -1)
    {
        Vector512<float> c00 = default, c01 = default, c10 = default, c11 = default, c20 = default, c21 = default,
                         c30 = default, c31 = default, c40 = default, c41 = default, c50 = default, c51 = default;
        for (int k = 0; k < kc; k++)
        {
            var b0 = Avx512F.LoadVector512(bp); var b1 = Avx512F.LoadVector512(bp + 16);
            var a = Vector512.Create(ap[0]); c00 = Avx512F.FusedMultiplyAdd(a, b0, c00); c01 = Avx512F.FusedMultiplyAdd(a, b1, c01);
            a = Vector512.Create(ap[1]); c10 = Avx512F.FusedMultiplyAdd(a, b0, c10); c11 = Avx512F.FusedMultiplyAdd(a, b1, c11);
            a = Vector512.Create(ap[2]); c20 = Avx512F.FusedMultiplyAdd(a, b0, c20); c21 = Avx512F.FusedMultiplyAdd(a, b1, c21);
            a = Vector512.Create(ap[3]); c30 = Avx512F.FusedMultiplyAdd(a, b0, c30); c31 = Avx512F.FusedMultiplyAdd(a, b1, c31);
            a = Vector512.Create(ap[4]); c40 = Avx512F.FusedMultiplyAdd(a, b0, c40); c41 = Avx512F.FusedMultiplyAdd(a, b1, c41);
            a = Vector512.Create(ap[5]); c50 = Avx512F.FusedMultiplyAdd(a, b0, c50); c51 = Avx512F.FusedMultiplyAdd(a, b1, c51);
            ap += MR; bp += 32;
        }
        Store512(c, n, r0 + 0, c0, c00, c01, rows); Store512(c, n, r0 + 1, c0, c10, c11, rows); Store512(c, n, r0 + 2, c0, c20, c21, rows);
        Store512(c, n, r0 + 3, c0, c30, c31, rows); Store512(c, n, r0 + 4, c0, c40, c41, rows); Store512(c, n, r0 + 5, c0, c50, c51, rows);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Store512(float* c, int n, int r, int c0, Vector512<float> x0, Vector512<float> x1, int rows)
    {
        if (r >= (rows < 0 ? n : rows)) return;
        float* p = c + (long)r * n + c0;
        if (c0 + 32 <= n)
        {
            Avx512F.Store(p, Avx512F.Add(Avx512F.LoadVector512(p), x0));
            Avx512F.Store(p + 16, Avx512F.Add(Avx512F.LoadVector512(p + 16), x1));
        }
        else
            for (int j = 0; j < 32 && c0 + j < n; j++) p[j] += j < 16 ? x0.GetElement(j) : x1.GetElement(j - 16);
    }

    // ------------------------------------------------------------------ INT8 über 16-Bit-Multiply-Add
    /// <summary>
    /// A und B als int16. B gepackt in k-Paaren: für Spalte j das Paar (B[k][j], B[k+1][j]) als 2×int16 nebeneinander.
    /// A-Paar (A[i][k], A[i][k+1]) wird als int32 gesendet → VPMADDWD rechnet a0·b0 + a1·b1 in 32 Bit.
    /// </summary>
    static void GemmI16(sbyte[] A, sbyte[] B, int[] C, int n)
    {
        bool wide = Avx512BW.IsSupported && PreferWide;
        int NR = wide ? 32 : 16;                            // 2 × 8 bzw. 2 × 16 int32
        int npan = (n + NR - 1) / NR;
        int kp = (n + 1) / 2;                               // Anzahl k-Paare
        Array.Clear(C);
        var Bp = new short[(long)npan * kp * NR * 2];
        int nr = NR;
        Parallel.For(0, npan, p =>
        {
            for (int q = 0; q < kp; q++)
                for (int j = 0; j < nr; j++)
                {
                    int col = p * nr + j, k0 = 2 * q, k1 = 2 * q + 1;
                    long o = ((long)p * kp + q) * nr * 2 + j * 2;
                    Bp[o] = col < n ? B[k0 * n + col] : (short)0;
                    Bp[o + 1] = col < n && k1 < n ? B[k1 * n + col] : (short)0;
                }
        });
        int mblocks = (n + MC - 1) / MC;
        Parallel.For(0, mblocks, mbi =>
        {
            int m0 = mbi * MC, mc = Math.Min(MC, n - m0);
            int mpan = (mc + MR - 1) / MR;
            var Ap = new int[mpan * MR * kp];                // je (Zeile, k-Paar) zwei int16 in einem int32
            for (int pi = 0; pi < mpan; pi++)
                for (int q = 0; q < kp; q++)
                    for (int i = 0; i < MR; i++)
                    {
                        int row = m0 + pi * MR + i, k0 = 2 * q, k1 = 2 * q + 1;
                        short lo = row < n ? A[row * n + k0] : (short)0;
                        short hi = row < n && k1 < n ? A[row * n + k1] : (short)0;
                        Ap[(pi * kp + q) * MR + i] = (ushort)lo | (hi << 16);
                    }
            fixed (int* ap = Ap)
            fixed (short* bp = Bp)
            fixed (int* c = C)
                for (int p = 0; p < npan; p++)
                    for (int pi = 0; pi < mpan; pi++)
                        if (wide) KernelI16W(ap + pi * kp * MR, bp + (long)p * kp * NR * 2, kp, c, n, m0 + pi * MR, p * NR);
                        else KernelI16(ap + pi * kp * MR, bp + (long)p * kp * NR * 2, kp, c, n, m0 + pi * MR, p * NR);
        });
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void KernelI16(int* ap, short* bp, int kp, int* c, int n, int r0, int c0)
    {
        Vector256<int> c00 = default, c01 = default, c10 = default, c11 = default, c20 = default, c21 = default,
                       c30 = default, c31 = default, c40 = default, c41 = default, c50 = default, c51 = default;
        for (int q = 0; q < kp; q++)
        {
            var b0 = Avx.LoadVector256(bp); var b1 = Avx.LoadVector256(bp + 16);
            var a = Vector256.Create(ap[0]).AsInt16(); c00 = Avx2.Add(c00, Avx2.MultiplyAddAdjacent(a, b0)); c01 = Avx2.Add(c01, Avx2.MultiplyAddAdjacent(a, b1));
            a = Vector256.Create(ap[1]).AsInt16(); c10 = Avx2.Add(c10, Avx2.MultiplyAddAdjacent(a, b0)); c11 = Avx2.Add(c11, Avx2.MultiplyAddAdjacent(a, b1));
            a = Vector256.Create(ap[2]).AsInt16(); c20 = Avx2.Add(c20, Avx2.MultiplyAddAdjacent(a, b0)); c21 = Avx2.Add(c21, Avx2.MultiplyAddAdjacent(a, b1));
            a = Vector256.Create(ap[3]).AsInt16(); c30 = Avx2.Add(c30, Avx2.MultiplyAddAdjacent(a, b0)); c31 = Avx2.Add(c31, Avx2.MultiplyAddAdjacent(a, b1));
            a = Vector256.Create(ap[4]).AsInt16(); c40 = Avx2.Add(c40, Avx2.MultiplyAddAdjacent(a, b0)); c41 = Avx2.Add(c41, Avx2.MultiplyAddAdjacent(a, b1));
            a = Vector256.Create(ap[5]).AsInt16(); c50 = Avx2.Add(c50, Avx2.MultiplyAddAdjacent(a, b0)); c51 = Avx2.Add(c51, Avx2.MultiplyAddAdjacent(a, b1));
            ap += MR; bp += 32;
        }
        StoreI(c, n, r0 + 0, c0, c00, c01); StoreI(c, n, r0 + 1, c0, c10, c11); StoreI(c, n, r0 + 2, c0, c20, c21);
        StoreI(c, n, r0 + 3, c0, c30, c31); StoreI(c, n, r0 + 4, c0, c40, c41); StoreI(c, n, r0 + 5, c0, c50, c51);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void KernelI16W(int* ap, short* bp, int kp, int* c, int n, int r0, int c0)
    {
        Vector512<int> c00 = default, c01 = default, c10 = default, c11 = default, c20 = default, c21 = default,
                       c30 = default, c31 = default, c40 = default, c41 = default, c50 = default, c51 = default;
        for (int q = 0; q < kp; q++)
        {
            var b0 = Avx512BW.LoadVector512(bp); var b1 = Avx512BW.LoadVector512(bp + 32);
            var a = Vector512.Create(ap[0]).AsInt16(); c00 = Avx512F.Add(c00, Avx512BW.MultiplyAddAdjacent(a, b0)); c01 = Avx512F.Add(c01, Avx512BW.MultiplyAddAdjacent(a, b1));
            a = Vector512.Create(ap[1]).AsInt16(); c10 = Avx512F.Add(c10, Avx512BW.MultiplyAddAdjacent(a, b0)); c11 = Avx512F.Add(c11, Avx512BW.MultiplyAddAdjacent(a, b1));
            a = Vector512.Create(ap[2]).AsInt16(); c20 = Avx512F.Add(c20, Avx512BW.MultiplyAddAdjacent(a, b0)); c21 = Avx512F.Add(c21, Avx512BW.MultiplyAddAdjacent(a, b1));
            a = Vector512.Create(ap[3]).AsInt16(); c30 = Avx512F.Add(c30, Avx512BW.MultiplyAddAdjacent(a, b0)); c31 = Avx512F.Add(c31, Avx512BW.MultiplyAddAdjacent(a, b1));
            a = Vector512.Create(ap[4]).AsInt16(); c40 = Avx512F.Add(c40, Avx512BW.MultiplyAddAdjacent(a, b0)); c41 = Avx512F.Add(c41, Avx512BW.MultiplyAddAdjacent(a, b1));
            a = Vector512.Create(ap[5]).AsInt16(); c50 = Avx512F.Add(c50, Avx512BW.MultiplyAddAdjacent(a, b0)); c51 = Avx512F.Add(c51, Avx512BW.MultiplyAddAdjacent(a, b1));
            ap += MR; bp += 64;
        }
        StoreIW(c, n, r0 + 0, c0, c00, c01); StoreIW(c, n, r0 + 1, c0, c10, c11); StoreIW(c, n, r0 + 2, c0, c20, c21);
        StoreIW(c, n, r0 + 3, c0, c30, c31); StoreIW(c, n, r0 + 4, c0, c40, c41); StoreIW(c, n, r0 + 5, c0, c50, c51);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void StoreIW(int* c, int n, int r, int c0, Vector512<int> x0, Vector512<int> x1)
    {
        if (r >= n) return;
        int* p = c + (long)r * n + c0;
        if (c0 + 32 <= n)
        {
            Avx512F.Store(p, Avx512F.Add(Avx512F.LoadVector512(p), x0));
            Avx512F.Store(p + 16, Avx512F.Add(Avx512F.LoadVector512(p + 16), x1));
        }
        else
            for (int j = 0; j < 32 && c0 + j < n; j++) p[j] += j < 16 ? x0.GetElement(j) : x1.GetElement(j - 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void StoreI(int* c, int n, int r, int c0, Vector256<int> x0, Vector256<int> x1)
    {
        if (r >= n) return;
        int* p = c + (long)r * n + c0;
        if (c0 + 16 <= n)
        {
            Avx.Store(p, Avx2.Add(Avx.LoadVector256(p), x0));
            Avx.Store(p + 8, Avx2.Add(Avx.LoadVector256(p + 8), x1));
        }
        else
            for (int j = 0; j < 16 && c0 + j < n; j++) p[j] += j < 8 ? x0.GetElement(j) : x1.GetElement(j - 8);
    }
}
