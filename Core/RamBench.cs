using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace PrimSieb.Core;

/// <summary>
/// Arbeitsspeicher-Test:
///  • Bandbreite Lesen / Schreiben / Kopieren über 1 GiB, alle Threads, 256-Bit-Vektoren,
///    Schreiben mit Non-Temporal-Stores (am Cache vorbei, wie bei AIDA64/STREAM).
///  • Latenz: Zeigerverfolgung durch einen zufälligen Zyklus (Sattolo) über 512 MiB. Jeder Schritt hängt
///    vom vorigen ab → kein Vorausladen möglich, gemessen wird die echte Zugriffszeit (inkl. TLB-Fehlgriffen).
///  • Dichte – Stabilitätstest: ein großer Teil des freien Speichers wird in 64-MiB-Blöcken mit adressabhängigen Mustern
///    gefüllt und geprüft, jeder Durchgang mit neuem Muster (abwechselnd invertiert). Findet Bitkipper und Adressfehler,
///    z. B. bei zu scharfem XMP/EXPO-Profil.
/// </summary>
public sealed unsafe class RamBench
{
    public const long BlockBytes = 64L << 20;
    public enum Stage { Idle, Read, Write, Copy, Latency, Density }

    public volatile Stage Current = Stage.Idle;
    public volatile string Phase = "";
    public double CurGBps, CurLatencyNs;
    public double ReadGBps, WriteGBps, CopyGBps, LatencyNs;
    // Dichte-Test
    public long BytesVerified, Errors, Passes, DensityBytes;
    /// <summary>Zustand je Block: 0 = leer, 1 = beschrieben, 2 = geprüft (in Ordnung), 3 = Fehler gefunden.</summary>
    public byte[] BlockState = Array.Empty<byte>();
    public volatile string FirstError;
    public static bool HasAvx2 => Avx2.IsSupported;

    static readonly int Threads = Environment.ProcessorCount;
    /// <summary>Bewegte Bytes je Thread (Abstand 16 → eigene Cache-Zeile): für die Anzeige der echten Aktivität je Kern.</summary>
    public readonly long[] ThreadBytes = new long[Environment.ProcessorCount * 16];
    public static int ThreadCount => Threads;

    [StructLayout(LayoutKind.Sequential)]
    struct MemStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtVirtual; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);
    [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();

    public static (ulong total, ulong avail) Memory()
    {
        var m = new MemStatus { Length = (uint)sizeof(MemStatus) };
        return GlobalMemoryStatusEx(ref m) ? (m.TotalPhys, m.AvailPhys) : (0, 0);
    }

    // ------------------------------------------------------------------ Bandbreite
    /// <summary>Lesen, Schreiben, Kopieren – je <paramref name="seconds"/> Sekunden.</summary>
    public void RunBandwidth(double seconds, CancellationToken ct)
    {
        long total = Memory().avail > 6UL << 30 ? 1L << 30 : 256L << 20;
        long half = total / 2;
        byte* a = (byte*)NativeMemory.AlignedAlloc((nuint)total, 4096);
        try
        {
            // Seiten vorab belegen (erste Berührung kostet sonst Seitenfehler statt Bandbreite)
            Parallel.For(0, Threads, t => { var (o, n) = Slice(total, t); NativeMemory.Fill(a + o, (nuint)n, 1); });
            ct.ThrowIfCancellationRequested();
            ReadGBps = Measure(Stage.Read, "Bandbreite · Lesen", seconds, ct, (t, pass) => { var (o, n) = Slice(total, t); _sink ^= ReadKernel(a + o, n); return n; });
            WriteGBps = Measure(Stage.Write, "Bandbreite · Schreiben", seconds, ct, (t, pass) => { var (o, n) = Slice(total, t); WriteKernel(a + o, n, (ulong)pass); return n; });
            CopyGBps = Measure(Stage.Copy, "Bandbreite · Kopieren", seconds, ct, (t, pass) =>
            {
                var (o, n) = Slice(half, t);
                if ((pass & 1) == 0) CopyKernel(a + o, a + half + o, n); else CopyKernel(a + half + o, a + o, n);
                return n;
            });
        }
        finally { NativeMemory.AlignedFree(a); }
    }

    static (long off, long len) Slice(long total, int t)
    {
        long per = total / Threads / 4096 * 4096;
        long off = per * t;
        return (off, t == Threads - 1 ? total - off : per);
    }

    /// <summary>Alle Threads wiederholen <paramref name="work"/> (Rückgabe: Bytes) bis zur Testdauer; Ergebnis in GB/s.</summary>
    double Measure(Stage st, string phase, double seconds, CancellationToken ct, Func<int, long, long> work)
    {
        Current = st; Phase = phase;
        var bytes = ThreadBytes;                               // je Thread eigene Cache-Zeile
        long start = Sum(bytes);
        var sw = Stopwatch.StartNew();
        _stopWork = false;
        var ths = Enumerable.Range(0, Threads).Select(t => new Thread(() =>
        {
            if (t < 64) SetThreadAffinityMask(GetCurrentThread(), (UIntPtr)(1UL << t));   // Thread t ↔ logischer Prozessor t
            for (long pass = 0; !_stopWork; pass++) Interlocked.Add(ref bytes[t * 16], work(t, pass));
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }).ToList();
        ths.ForEach(x => x.Start());
        double lastT = 0; long lastB = start;
        while (sw.Elapsed.TotalSeconds < seconds && !ct.IsCancellationRequested)
        {
            Thread.Sleep(100);
            double t = sw.Elapsed.TotalSeconds; long b = Sum(bytes);
            if (t - lastT >= 0.2) { CurGBps = (b - lastB) / (t - lastT) / 1e9; lastT = t; lastB = b; }
        }
        _stopWork = true;
        ths.ForEach(x => x.Join());
        ct.ThrowIfCancellationRequested();
        return (Sum(bytes) - start) / sw.Elapsed.TotalSeconds / 1e9;
    }
    volatile bool _stopWork;
    static ulong _sink;                                        // Lese-Ergebnis „verwenden“, damit nichts wegoptimiert wird

    static long Sum(long[] b) { long s = 0; for (int i = 0; i < b.Length; i += 16) s += Interlocked.Read(ref b[i]); return s; }

    static ulong ReadKernel(byte* p, long n)
    {
        var x0 = Vector256<ulong>.Zero; var x1 = x0; var x2 = x0; var x3 = x0;
        byte* end = p + n;
        for (; p + 128 <= end; p += 128)
        {
            x0 ^= Vector256.LoadAligned((ulong*)p); x1 ^= Vector256.LoadAligned((ulong*)(p + 32));
            x2 ^= Vector256.LoadAligned((ulong*)(p + 64)); x3 ^= Vector256.LoadAligned((ulong*)(p + 96));
        }
        var s = x0 ^ x1 ^ x2 ^ x3;
        return s.GetElement(0) ^ s.GetElement(1) ^ s.GetElement(2) ^ s.GetElement(3);
    }

    static void WriteKernel(byte* p, long n, ulong v)
    {
        var x = Vector256.Create(v);
        byte* end = p + n;
        if (Avx.IsSupported)
            for (; p + 128 <= end; p += 128)
            {
                Avx.StoreAlignedNonTemporal((ulong*)p, x); Avx.StoreAlignedNonTemporal((ulong*)(p + 32), x);
                Avx.StoreAlignedNonTemporal((ulong*)(p + 64), x); Avx.StoreAlignedNonTemporal((ulong*)(p + 96), x);
            }
        else
            for (; p + 32 <= end; p += 32) x.StoreAligned((ulong*)p);
        if (Sse.IsSupported) Sse.StoreFence();
    }

    static void CopyKernel(byte* src, byte* dst, long n)
    {
        byte* end = src + n;
        if (Avx.IsSupported)
            for (; src + 128 <= end; src += 128, dst += 128)
            {
                var a = Vector256.LoadAligned((ulong*)src); var b = Vector256.LoadAligned((ulong*)(src + 32));
                var c = Vector256.LoadAligned((ulong*)(src + 64)); var d = Vector256.LoadAligned((ulong*)(src + 96));
                Avx.StoreAlignedNonTemporal((ulong*)dst, a); Avx.StoreAlignedNonTemporal((ulong*)(dst + 32), b);
                Avx.StoreAlignedNonTemporal((ulong*)(dst + 64), c); Avx.StoreAlignedNonTemporal((ulong*)(dst + 96), d);
            }
        else Buffer.MemoryCopy(src, dst, n, n);
        if (Sse.IsSupported) Sse.StoreFence();
    }

    // ------------------------------------------------------------------ Latenz
    public void RunLatency(double seconds, CancellationToken ct)
    {
        Current = Stage.Latency; Phase = "Latenz · zufällige Sprünge durch 512 MiB";
        const long bytes = 512L << 20;
        const int stride = 64;
        int n = (int)(bytes / stride);
        byte* a = (byte*)NativeMemory.AlignedAlloc((nuint)bytes, 4096);
        try
        {
            // Sattolo: eine einzige zufällige Runde durch alle Knoten → jeder Sprung landet in einer anderen Cache-Zeile
            var perm = new int[n];
            for (int i = 0; i < n; i++) perm[i] = i;
            var rnd = new Random(1234);
            for (int i = n - 1; i > 0; i--) { int j = rnd.Next(i); (perm[i], perm[j]) = (perm[j], perm[i]); }
            for (int i = 0; i < n; i++) *(int*)(a + (long)i * stride) = perm[i];
            ct.ThrowIfCancellationRequested();
            int idx = 0;
            for (int i = 0; i < 1_000_000; i++) idx = *(int*)(a + (long)idx * stride);   // Aufwärmen (TLB, Takt)
            var sw = Stopwatch.StartNew();
            long hops = 0;
            double lastT = 0; long lastH = 0;
            while (sw.Elapsed.TotalSeconds < seconds && !ct.IsCancellationRequested)
            {
                for (int i = 0; i < 1_000_000; i++) idx = *(int*)(a + (long)idx * stride);
                hops += 1_000_000;
                Interlocked.Add(ref ThreadBytes[0], 1_000_000L * 64);
                double t = sw.Elapsed.TotalSeconds;
                if (t - lastT >= 0.2) { CurLatencyNs = (t - lastT) * 1e9 / (hops - lastH); lastT = t; lastH = hops; }
            }
            ct.ThrowIfCancellationRequested();
            LatencyNs = sw.Elapsed.TotalSeconds * 1e9 / hops;
            GC.KeepAlive(idx);
        }
        finally { NativeMemory.AlignedFree(a); }
    }

    // ------------------------------------------------------------------ Dichte (Stabilität)
    /// <summary>
    /// Füllt <paramref name="fraction"/> des freien Speichers und prüft ihn Durchgang für Durchgang, bis
    /// <paramref name="seconds"/> vorbei sind (≤ 0: bis Abbruch). Es bleiben immer mindestens 1,5 GB frei.
    /// </summary>
    public void RunDensity(double fraction, double seconds, CancellationToken ct)
    {
        Current = Stage.Density; Phase = "Dichte · Speicher wird belegt …";
        var (_, avail) = Memory();
        long want = (long)Math.Min(avail * fraction, Math.Max(0, (double)avail - (1.5 * (1L << 30))));
        int nBlocks = (int)Math.Max(1, want / BlockBytes);
        var blocks = new List<IntPtr>();
        try
        {
            for (int i = 0; i < nBlocks && !ct.IsCancellationRequested; i++)
            {
                if (Memory().avail < 1UL << 30) break;                  // nie ins Auslagern treiben
                try { blocks.Add((IntPtr)NativeMemory.AlignedAlloc((nuint)BlockBytes, 4096)); }
                catch (OutOfMemoryException) { break; }
            }
            ct.ThrowIfCancellationRequested();
            BlockState = new byte[blocks.Count];
            DensityBytes = blocks.Count * BlockBytes;
            var sw = Stopwatch.StartNew();
            var po = new ParallelOptions { MaxDegreeOfParallelism = Threads, CancellationToken = ct };
            try
            {
            for (long pass = 0; seconds <= 0 || sw.Elapsed.TotalSeconds < seconds; pass++)
            {
                ulong seed = 0x9E3779B97F4A7C15UL * (ulong)(pass + 1);
                bool invert = (pass & 1) == 1;
                Phase = $"Dichte · Durchgang {pass + 1} · Muster schreiben";
                Parallel.For(0, blocks.Count, po, b => { FillBlock((ulong*)blocks[b], b, seed, invert); BlockState[b] = 1; Interlocked.Add(ref ThreadBytes[Slot() * 16], BlockBytes); });
                Phase = $"Dichte · Durchgang {pass + 1} · prüfen";
                Parallel.For(0, blocks.Count, po, b =>
                {
                    long bad = CheckBlock((ulong*)blocks[b], b, seed, invert, out long firstWord, out ulong xor);
                    if (bad > 0)
                    {
                        Interlocked.Add(ref Errors, bad);
                        BlockState[b] = 3;
                        FirstError ??= $"Block {b}, Wort {firstWord}: Bits 0x{xor:X16} gekippt (Durchgang {pass + 1})";
                    }
                    else if (BlockState[b] != 3) BlockState[b] = 2;
                    Interlocked.Add(ref BytesVerified, BlockBytes);
                    Interlocked.Add(ref ThreadBytes[Slot() * 16], BlockBytes);
                });
                Passes = pass + 1;
                // nach jedem Durchgang die Anzeige wieder auf „beschrieben“, Fehlerblöcke bleiben rot
                if (seconds <= 0 || sw.Elapsed.TotalSeconds < seconds)
                    for (int b = 0; b < BlockState.Length; b++) if (BlockState[b] == 2) BlockState[b] = 1;
            }
            }
            catch (OperationCanceledException) when (Passes > 0) { }      // Stopp nach mindestens einem vollen Durchgang = regulär beendet
        }
        finally
        {
            foreach (var p in blocks) NativeMemory.AlignedFree((void*)p);
        }
    }

    // Jeder Arbeiter-Thread bekommt beim ersten Aufruf einen festen Platz 0 … Threads−1
    [ThreadStatic] static int _slot;
    static int _slots;
    static int Slot() { if (_slot == 0) _slot = Interlocked.Increment(ref _slots) % Threads + 1; return _slot - 1; }

    // Muster: hängt vom globalen Wortindex ab (findet Adressfehler), jeder Durchgang ein anderes, jeder zweite invertiert
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    static ulong Pattern(ulong i, ulong seed) => BitOperations.RotateLeft(i * 0xD6E8FEB86659FD93UL ^ seed, (int)(i & 63));

    static void FillBlock(ulong* p, int block, ulong seed, bool invert)
    {
        long n = BlockBytes / 8;
        ulong b0 = (ulong)block * (ulong)n, inv = invert ? ulong.MaxValue : 0;
        for (long i = 0; i < n; i++) p[i] = Pattern(b0 + (ulong)i, seed) ^ inv;
    }

    static long CheckBlock(ulong* p, int block, ulong seed, bool invert, out long firstWord, out ulong xor)
    {
        long n = BlockBytes / 8, bad = 0;
        ulong b0 = (ulong)block * (ulong)n, inv = invert ? ulong.MaxValue : 0;
        firstWord = -1; xor = 0;
        for (long i = 0; i < n; i++)
        {
            ulong d = p[i] ^ Pattern(b0 + (ulong)i, seed) ^ inv;
            if (d != 0) { if (bad++ == 0) { firstWord = i; xor = d; } }
        }
        return bad;
    }
}
