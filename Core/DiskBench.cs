using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PrimSieb.Core;

/// <summary>
/// Datenträger-Benchmark (ähnlich CrystalDiskMark): sequenziell 1 MiB (Q8) und zufällig 4 KiB (Q32, Q1), je Lesen/Schreiben.
/// Ungepuffert (FILE_FLAG_NO_BUFFERING + WRITE_THROUGH) → misst den Datenträger, nicht den Windows-Cache.
/// Jeder 4-KiB-Block trägt seine Blocknummer und ein festes Zufallsmuster → beim Lesen wird die Integrität geprüft.
/// </summary>
public sealed unsafe class DiskBench
{
    public sealed record Result(string Name, bool Write, double MBps, double Iops, int Queue, int BlockKiB);

    const int Block4K = 4096, Block1M = 1 << 20, PatternBytes = 64 << 20;
    const FileOptions NoBuffering = (FileOptions)0x20000000;

    public readonly string Dir, FilePath;
    public readonly long FileBytes;
    public volatile string Phase = "";
    public volatile bool Writing, RandomIo;
    public volatile int Queue;
    public double CurMBps, CurIops;
    public long IntegrityErrors, BlocksVerified;
    /// <summary>Erledigte Anfragen je Warteschlangen-Platz (Abstand 16 → eigene Cache-Zeile), für die Anzeige.</summary>
    public readonly long[] SlotOps = new long[64 * 16];
    byte* _pattern;

    public DiskBench(string root, long fileBytes)
    {
        var sys = Path.GetPathRoot(Environment.SystemDirectory);
        Dir = string.Equals(Path.GetPathRoot(root), sys, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Path.GetTempPath(), "PrimSieb_Disk")
            : Path.Combine(root, "PrimSieb_Disk");
        FilePath = Path.Combine(Dir, "testdatei.bin");
        FileBytes = fileBytes / Block1M * Block1M;
    }

    public static List<(string root, string label, long free)> Drives()
    {
        var list = new List<(string, string, long)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                string model = Model(d.Name.Substring(0, 2));
                list.Add((d.Name, $"{d.Name.TrimEnd('\\')}  {(string.IsNullOrEmpty(d.VolumeLabel) ? "" : d.VolumeLabel + " · ")}{model}  ({d.AvailableFreeSpace / 1e9:0} GB frei)", d.AvailableFreeSpace));
            }
            catch { }
        }
        return list;
    }

    /// <summary>Modellname des physischen Laufwerks über WMI (C: → Partition → Laufwerk).</summary>
    public static string Model(string letter)
    {
        try
        {
            using var q1 = new System.Management.ManagementObjectSearcher($"ASSOCIATORS OF {{Win32_LogicalDisk.DeviceID='{letter}'}} WHERE AssocClass=Win32_LogicalDiskToPartition");
            foreach (System.Management.ManagementObject part in q1.Get())
            {
                using var q2 = new System.Management.ManagementObjectSearcher($"ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{part["DeviceID"]}'}} WHERE AssocClass=Win32_DiskDriveToDiskPartition");
                foreach (System.Management.ManagementObject disk in q2.Get()) return (disk["Model"] as string ?? "").Trim();
            }
        }
        catch { }
        return "";
    }

    void FillBlock(byte* dst, long blockIndex)
    {
        long off = blockIndex * Block4K % (PatternBytes - Block4K);
        Buffer.MemoryCopy(_pattern + off, dst, Block4K, Block4K);
        *(long*)dst = blockIndex;
        *(long*)(dst + Block4K - 8) = blockIndex ^ 0x5A5A5A5A5A5A5A5A;
    }

    bool CheckBlock(byte* src, long blockIndex)
    {
        if (*(long*)src != blockIndex || *(long*)(src + Block4K - 8) != (blockIndex ^ 0x5A5A5A5A5A5A5A5A)) return false;
        long off = blockIndex * Block4K % (PatternBytes - Block4K);
        return new ReadOnlySpan<byte>(src + 8, Block4K - 16).SequenceEqual(new ReadOnlySpan<byte>(_pattern + off + 8, Block4K - 16));
    }

    public List<Result> Run(double secondsPerTest, CancellationToken ct, Action<Result> onResult)
    {
        var results = new List<Result>();
        Directory.CreateDirectory(Dir);
        _pattern = (byte*)NativeMemory.AlignedAlloc(PatternBytes, 4096);
        var rnd = new Random(12345);
        rnd.NextBytes(new Span<byte>(_pattern, PatternBytes));
        try
        {
            using var h = File.OpenHandle(FilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
                                          FileOptions.WriteThrough | NoBuffering | FileOptions.Asynchronous, FileBytes);   // überlappend → echte Warteschlangentiefe
            void Add(Result r) { results.Add(r); onResult?.Invoke(r); }
            Add(Sequential(h, true, 8, secondsPerTest, ct)); ct.ThrowIfCancellationRequested();
            Add(Sequential(h, false, 8, secondsPerTest, ct)); ct.ThrowIfCancellationRequested();
            Add(RandomTest(h, true, 32, secondsPerTest, ct)); ct.ThrowIfCancellationRequested();
            Add(RandomTest(h, false, 32, secondsPerTest, ct)); ct.ThrowIfCancellationRequested();
            Add(RandomTest(h, true, 1, secondsPerTest, ct)); ct.ThrowIfCancellationRequested();
            Add(RandomTest(h, false, 1, secondsPerTest, ct));
        }
        finally
        {
            NativeMemory.AlignedFree(_pattern);
            try { File.Delete(FilePath); } catch { }
            try { Directory.Delete(Dir); } catch { }
        }
        return results;
    }

    /// <summary>1 MiB am Stück, q Anfragen gleichzeitig. Beim ersten Schreiben wird die ganze Datei gefüllt.</summary>
    Result Sequential(SafeFileHandle h, bool write, int q, double seconds, CancellationToken ct)
    {
        Phase = write ? "SEQ 1M Q8 · Schreiben" : "SEQ 1M Q8 · Lesen + Prüfen";
        Writing = write; RandomIo = false; Queue = q;
        long blocks = FileBytes / Block1M;
        long next = 0, bytes = 0, ops = 0;
        var sw = Stopwatch.StartNew();
        var threads = new Thread[q];
        for (int t = 0; t < q; t++)
        {
            int slot = t;
            threads[t] = new Thread(() =>
            {
                byte* buf = (byte*)NativeMemory.AlignedAlloc(Block1M, 4096);
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        long i = Interlocked.Increment(ref next) - 1;
                        long pass = i / blocks, bi = i % blocks;
                        double el = sw.Elapsed.TotalSeconds;
                        // Schreiben: Datei mindestens einmal ganz füllen (für die Lesetests), dann bis zur Testdauer
                        if (write ? pass >= 1 && el >= seconds : el >= seconds) break;
                        long off = bi * Block1M;
                        var span = new Span<byte>(buf, Block1M);
                        if (write)
                        {
                            for (int k = 0; k < Block1M / Block4K; k++) FillBlock(buf + k * Block4K, off / Block4K + k);
                            RandomAccess.Write(h, span, off);
                        }
                        else
                        {
                            RandomAccess.Read(h, span, off);
                            for (int k = 0; k < Block1M / Block4K; k++)
                                if (!CheckBlock(buf + k * Block4K, off / Block4K + k)) Interlocked.Increment(ref IntegrityErrors);
                            Interlocked.Add(ref BlocksVerified, Block1M / Block4K);
                        }
                        Interlocked.Add(ref bytes, Block1M);
                        Interlocked.Increment(ref ops);
                        Interlocked.Increment(ref SlotOps[slot * 16]);
                    }
                }
                finally { NativeMemory.AlignedFree(buf); }
            }) { IsBackground = true };
            threads[t].Start();
        }
        Meter(threads, sw, () => Interlocked.Read(ref bytes), () => Interlocked.Read(ref ops));
        double el = sw.Elapsed.TotalSeconds;
        return new Result(write ? "SEQ 1M Q8" : "SEQ 1M Q8", write, bytes / el / 1e6, ops / el, q, 1024);
    }

    /// <summary>Zufällige 4-KiB-Blöcke, q Anfragen gleichzeitig.</summary>
    Result RandomTest(SafeFileHandle h, bool write, int q, double seconds, CancellationToken ct)
    {
        Phase = $"RND 4K Q{q} · {(write ? "Schreiben" : "Lesen")}";
        Writing = write; RandomIo = true; Queue = q;
        long blocks = FileBytes / Block4K;
        long bytes = 0, ops = 0;
        var sw = Stopwatch.StartNew();
        var threads = new Thread[q];
        for (int t = 0; t < q; t++)
        {
            int seed = t * 7919 + (write ? 1 : 2), slot = t;
            threads[t] = new Thread(() =>
            {
                byte* buf = (byte*)NativeMemory.AlignedAlloc(Block4K, 4096);
                var r = new Random(seed);
                try
                {
                    while (!ct.IsCancellationRequested && sw.Elapsed.TotalSeconds < seconds)
                    {
                        long bi = r.NextInt64(blocks);
                        var span = new Span<byte>(buf, Block4K);
                        if (write) { FillBlock(buf, bi); RandomAccess.Write(h, span, bi * Block4K); }
                        else
                        {
                            RandomAccess.Read(h, span, bi * Block4K);
                            if (!CheckBlock(buf, bi)) Interlocked.Increment(ref IntegrityErrors);
                            Interlocked.Increment(ref BlocksVerified);
                        }
                        Interlocked.Add(ref bytes, Block4K);
                        Interlocked.Increment(ref ops);
                        Interlocked.Increment(ref SlotOps[slot * 16]);
                    }
                }
                finally { NativeMemory.AlignedFree(buf); }
            }) { IsBackground = true };
            threads[t].Start();
        }
        Meter(threads, sw, () => Interlocked.Read(ref bytes), () => Interlocked.Read(ref ops));
        double el = sw.Elapsed.TotalSeconds;
        return new Result($"RND 4K Q{q}", write, bytes / el / 1e6, ops / el, q, 4);
    }

    void Meter(Thread[] threads, Stopwatch sw, Func<long> bytes, Func<long> ops)
    {
        double lastT = 0; long lastB = 0, lastO = 0;
        while (threads.Any(t => t.IsAlive))
        {
            Thread.Sleep(200);
            double t = sw.Elapsed.TotalSeconds;
            long b = bytes(), o = ops();
            if (t - lastT > 0) { CurMBps = (b - lastB) / (t - lastT) / 1e6; CurIops = (o - lastO) / (t - lastT); }
            lastT = t; lastB = b; lastO = o;
        }
        foreach (var t in threads) t.Join();
    }
}
