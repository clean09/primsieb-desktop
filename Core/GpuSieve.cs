using System.Runtime.InteropServices;
using System.Text;

namespace PrimSieb.Core;

/// <summary>
/// Segmentiertes Sieb auf OpenCL (Intel, AMD, NVIDIA …).
/// Jede Work-Group siebt einen Chunk im Local Memory. 64-Bit-Startwert pro
/// Chunk, markiert wird mit 32-Bit-Indizes. start mod p per Barrett-Reduktion
/// mit mul_hi (128-Bit-Zwischenergebnis), ohne 64-Bit-Division.
/// </summary>
public sealed unsafe class GpuSiever : IDisposable
{
    public const string Kernel = @"
#define NSMALL 17
inline uint mod_barrett(ulong x, uint p, ulong inv)
{
    ulong q = mul_hi(x, inv);
    ulong r = x - q * (ulong)p;
    while (r >= p) r -= p;
    return (uint)r;
}
inline uint first_index(ulong base, uint p, ulong inv)
{
    uint r = mod_barrett(base, p, inv);
    uint t = r ? p - r : 0;
    if (t & 1u) t += p;
    return t >> 1;
}
inline uint start_index(ulong cbase, ulong pp, uint p, ulong inv)
{
    if (pp >= cbase) {
        ulong d = (pp - cbase) >> 1;
        return d > 0xFFFFFFFFul ? 0xFFFFFFFFu : (uint)d;
    }
    return first_index(cbase, p, inv);
}
__kernel void sieve(
    __global const ulong *seg_base, __global const uint *seg_nbits,
    __global const uint *primes, __global const ulong *pinv,
    const uint nprimes, const uint kmed, const uint chunks_per_seg,
    __global uint *counts, __global int *lasts, __global uint *bits_out, const uint want_bits,
    const uint klarge, const uint use_global)
{
    __local uint sm[LOCAL_WORDS];
    __local uint l_count;
    __local int  l_last;
    const uint lid = get_local_id(0), lsz = get_local_size(0);
    const uint c = get_group_id(0), s = get_group_id(1);
    const uint g = s * chunks_per_seg + c;
    const uint nbits = seg_nbits[s];
    const uint cstart = c * (uint)CHUNK_BITS;
    if (cstart >= nbits) { if (lid == 0) { counts[g] = 0; lasts[g] = -1; } return; }
    const uint len = min((uint)CHUNK_BITS, nbits - cstart);
    const uint nwords = (len + 31u) >> 5;
    const ulong cbase = seg_base[s] + 2ul * (ulong)cstart;
    const ulong chi = cbase + 2ul * (ulong)len;
    if (lid == 0) { l_count = 0; l_last = -1; }

    uint fk[NSMALL]; uint dk[NSMALL]; uint ns = 0;
    for (uint k = 0; k < NSMALL && k < nprimes; ++k) {
        uint p = primes[k];
        if ((ulong)p * p >= chi) break;
        uint j0 = first_index(cbase, p, pinv[k]);
        fk[k] = (j0 % p + p - (32u * lid) % p) % p;
        dk[k] = (32u * lsz) % p;
        ns = k + 1;
    }
    for (uint w = lid; w < LOCAL_WORDS; w += lsz) {
        uint v = 0;
        for (uint k = 0; k < ns; ++k) {
            uint p = primes[k];
            for (uint b = fk[k]; b < 32u; b += p) v |= 1u << b;
            uint f = fk[k];
            fk[k] = f >= dk[k] ? f - dk[k] : f + p - dk[k];
        }
        if (use_global) v |= bits_out[(ulong)s * chunks_per_seg * LOCAL_WORDS + (ulong)c * LOCAL_WORDS + w];
        sm[w] = v;
    }
    barrier(CLK_LOCAL_MEM_FENCE);
    if (lid == 0 && cbase <= 61ul) {
        for (uint k = 0; k < ns; ++k) {
            ulong p = primes[k];
            if (p >= cbase && p < chi) { uint j = (uint)((p - cbase) >> 1); atomic_and(&sm[j >> 5], ~(1u << (j & 31u))); }
        }
    }
    if (lid == 0 && cbase == 1ul) atomic_or(&sm[0], 1u);
    barrier(CLK_LOCAL_MEM_FENCE);

    uint k = NSMALL;
    for (; k < kmed && k < nprimes; ++k) {
        uint p = primes[k];
        ulong pp = (ulong)p * p;
        if (pp >= chi) break;
        uint j = start_index(cbase, pp, p, pinv[k]) + lid * p;
        uint stp = lsz * p;
        for (; j < len; j += stp) atomic_or(&sm[j >> 5], 1u << (j & 31u));
    }
    for (uint q = max(k, kmed) + lid; q < klarge; q += lsz) {
        uint p = primes[q];
        ulong pp = (ulong)p * p;
        if (pp >= chi) break;
        uint j = start_index(cbase, pp, p, pinv[q]);
        for (; j < len; j += p) atomic_or(&sm[j >> 5], 1u << (j & 31u));
    }
    barrier(CLK_LOCAL_MEM_FENCE);

    uint cnt = 0; int last = -1;
    for (uint w = lid; w < nwords; w += lsz) {
        uint inv = ~sm[w];
        if (w == nwords - 1u && (len & 31u)) inv &= (1u << (len & 31u)) - 1u;
        cnt += popcount(inv);
        if (inv) last = (int)(w * 32u + 31u - clz(inv));
        if (want_bits) bits_out[(ulong)s * chunks_per_seg * LOCAL_WORDS + (ulong)c * LOCAL_WORDS + w] = sm[w];
    }
    atomic_add(&l_count, cnt);
    if (last >= 0) atomic_max(&l_last, last);
    barrier(CLK_LOCAL_MEM_FENCE);
    if (lid == 0) { counts[g] = l_count; lasts[g] = l_last; }
}

// Große Primzahlen (treffen ein Chunk höchstens selten): einmal pro Segment den Startindex berechnen,
// dann direkt im globalen Bit-Puffer markieren. Spart je Chunk eine 64-Bit-Modulo-Rechnung pro Primzahl.
__kernel void large(__global const ulong *seg_base, __global const uint *seg_nbits,
                    __global const uint *primes, __global const ulong *pinv,
                    const uint klarge, const uint nprimes, const uint seg_words, __global uint *gbits)
{
    uint q = klarge + get_global_id(0);
    uint s = get_global_id(1);
    if (q >= nprimes) return;
    uint p = primes[q];
    ulong base = seg_base[s];
    uint nbits = seg_nbits[s];
    ulong hi = base + 2ul * (ulong)nbits;
    ulong pp = (ulong)p * p;
    if (pp >= hi) return;
    uint j = start_index(base, pp, p, pinv[q]);
    __global uint *seg = gbits + (ulong)s * seg_words;
    for (; j < nbits; j += p) atomic_or(&seg[j >> 5], 1u << (j & 31u));
}

__kernel void zero(__global uint4 *buf, const ulong n4)
{
    ulong i = get_global_id(0);
    if (i < n4) buf[i] = (uint4)(0);
}";

    const int NSmall = 17;
    public readonly ClDevice Dev;
    public readonly int LocalWords, ChunkBits, Wg;
    public string Name => Dev.Name;
    IntPtr _ctx, _q, _prog, _knl, _dPrimes, _dInv;
    uint _nprimes, _kmed, _klarge;
    IntPtr _knlLarge, _knlZero;
    /// <summary>Primzahlen ab LargeFactor · (Zahlen je Chunk) werden global markiert (Bucket-Verfahren).</summary>
    public static double LargeFactor = 1.0;
    long[] _uploaded;
    uint[] _p32;

    sealed class Slot
    {
        public IntPtr DBase, DNbits, DCounts, DLasts, DBits;
        public long CapK, CapGroups, CapBits;
        public bool HostBits;
        public ulong* HBase; public uint* HNbits; public uint* HCounts; public int* HLasts; public uint* HBits;
    }
    readonly Slot[] _slots = { new(), new() };

    public sealed class Batch
    {
        public (long lo, long hi)[] Segs;
        public int SlotIdx, Cps, Words;
        public bool WantBits;
        public IntPtr[] Events;
    }

    public GpuSiever(ClDevice dev, int localBytes = 32768, int wgSize = 512)
    {
        Dev = dev ?? throw new InvalidOperationException("Kein OpenCL-Gerät gefunden (Grafiktreiber prüfen).");
        localBytes = (int)Math.Min((ulong)localBytes, Math.Max(4096UL, dev.LocalMem - 1024));
        LocalWords = Math.Max(1024, localBytes / 4);
        ChunkBits = LocalWords * 32;
        int err;
        IntPtr d = dev.Device;
        _ctx = CL.clCreateContext(IntPtr.Zero, 1, &d, IntPtr.Zero, IntPtr.Zero, &err); CL.Check(err, "clCreateContext");
        _q = CL.clCreateCommandQueue(_ctx, d, 0, &err); CL.Check(err, "clCreateCommandQueue");
        var src = Encoding.ASCII.GetBytes(Kernel + "\0");
        fixed (byte* s = src)
        {
            byte* sp = s;
            _prog = CL.clCreateProgramWithSource(_ctx, 1, &sp, null, &err); CL.Check(err, "clCreateProgramWithSource");
        }
        var opts = Encoding.ASCII.GetBytes($"-DLOCAL_WORDS={LocalWords}u -DCHUNK_BITS={ChunkBits}u\0");
        fixed (byte* o = opts)
        {
            err = CL.clBuildProgram(_prog, 1, &d, o, IntPtr.Zero, IntPtr.Zero);
            if (err != 0)
            {
                nuint n; CL.clGetProgramBuildInfo(_prog, d, CL.PROGRAM_BUILD_LOG, 0, null, &n);
                var log = new byte[(int)n];
                fixed (byte* l = log) CL.clGetProgramBuildInfo(_prog, d, CL.PROGRAM_BUILD_LOG, n, l, null);
                throw new InvalidOperationException("OpenCL-Kernel konnte nicht gebaut werden:\n" + Encoding.UTF8.GetString(log));
            }
        }
        fixed (byte* kn = Encoding.ASCII.GetBytes("sieve\0")) _knl = CL.clCreateKernel(_prog, kn, &err);
        CL.Check(err, "clCreateKernel");
        fixed (byte* kn = Encoding.ASCII.GetBytes("large\0")) _knlLarge = CL.clCreateKernel(_prog, kn, &err);
        CL.Check(err, "clCreateKernel large");
        fixed (byte* kn = Encoding.ASCII.GetBytes("zero\0")) _knlZero = CL.clCreateKernel(_prog, kn, &err);
        CL.Check(err, "clCreateKernel zero");
        nuint kwg = 0;
        CL.clGetKernelWorkGroupInfo(_knl, d, CL.KERNEL_WORK_GROUP_SIZE, (nuint)sizeof(nuint), &kwg, null);
        int maxWg = (int)Math.Min(dev.MaxWorkGroup == 0 ? 256 : dev.MaxWorkGroup, kwg == 0 ? 256 : (uint)kwg);
        Wg = 1;
        while (Wg * 2 <= Math.Min(wgSize, maxWg)) Wg *= 2;
    }

    /// <summary>Höchstens so viele Segmente pro Batch, dass der Bit-Puffer ≤ 1/8 des Grafikspeichers belegt.</summary>
    public int MaxBatchSegments(long segNumbers)
    {
        long bits = segNumbers / 2 + 1;
        long cps = (bits + ChunkBits - 1) / ChunkBits;
        long bytesPerSeg = cps * LocalWords * 4L;
        long budget = (long)Math.Max(256UL << 20, Dev.GlobalMem / 8);
        return (int)Math.Clamp(budget / bytesPerSeg, 4, 4000);
    }

    public void SetPrimes(long[] primes)
    {
        if (ReferenceEquals(primes, _uploaded)) return;
        var p32 = new uint[primes.Length];
        var inv = new ulong[primes.Length];
        for (int i = 0; i < primes.Length; i++)
        {
            p32[i] = (uint)primes[i];
            inv[i] = ulong.MaxValue / p32[i];
        }
        if (_dPrimes != IntPtr.Zero) { CL.clFinish(_q); CL.clReleaseMemObject(_dPrimes); CL.clReleaseMemObject(_dInv); }
        int err;
        fixed (uint* a = p32) _dPrimes = CL.clCreateBuffer(_ctx, CL.MEM_READ_ONLY | 32 /*COPY_HOST_PTR*/, (nuint)(4 * Math.Max(1, p32.Length)), a, &err);
        CL.Check(err, "clCreateBuffer(primes)");
        fixed (ulong* a = inv) _dInv = CL.clCreateBuffer(_ctx, CL.MEM_READ_ONLY | 32, (nuint)(8 * Math.Max(1, inv.Length)), a, &err);
        CL.Check(err, "clCreateBuffer(inv)");
        _nprimes = (uint)p32.Length;
        uint med = (uint)Math.Max(64, ChunkBits / Wg);
        int idx = Array.BinarySearch(p32, med);
        if (idx < 0) idx = ~idx;
        _kmed = (uint)Math.Max(NSmall, idx);
        uint large = (uint)Math.Min(uint.MaxValue, LargeFactor * 2.0 * ChunkBits);
        int li = Array.BinarySearch(p32, large);
        if (li < 0) li = ~li;
        _klarge = (uint)Math.Max(_kmed, li);
        _uploaded = primes;
        _p32 = p32;
    }

    static IntPtr Buf(IntPtr ctx, ulong flags, long bytes)
    {
        int err;
        var b = CL.clCreateBuffer(ctx, flags, (nuint)Math.Max(16, bytes), null, &err);
        CL.Check(err, "clCreateBuffer");
        return b;
    }

    static void FreeSlot(Slot s)
    {
        foreach (var m in new[] { s.DBase, s.DNbits, s.DCounts, s.DLasts, s.DBits })
            if (m != IntPtr.Zero) CL.clReleaseMemObject(m);
        NativeMemory.Free(s.HBase); NativeMemory.Free(s.HNbits); NativeMemory.Free(s.HCounts);
        NativeMemory.Free(s.HLasts); NativeMemory.Free(s.HBits);
        s.DBase = s.DNbits = s.DCounts = s.DLasts = s.DBits = IntPtr.Zero;
        s.HBase = null; s.HNbits = null; s.HCounts = null; s.HLasts = null; s.HBits = null;
        s.CapK = s.CapGroups = s.CapBits = 0;
    }

    /// <summary>Reiht einen Batch ein (asynchron). Der Slot darf erst nach Collect wiederverwendet werden.</summary>
    public Batch Enqueue(int slotIdx, (long lo, long hi)[] segs, bool wantBits)
    {
        var s = _slots[slotIdx];
        int k = segs.Length;
        long maxBits = 0;
        foreach (var (lo, hi) in segs) maxBits = Math.Max(maxBits, Math.Max(0, (hi - (lo | 1) + 1) >> 1));
        int cps = (int)Math.Max(1, (maxBits + ChunkBits - 1) / ChunkBits);
        long groups = (long)k * cps;
        int words = cps * LocalWords;
        // Nur Primzahlen mit p² < größtes hi dieses Batches sind relevant
        long maxHi = 0;
        foreach (var (_, hi) in segs) maxHi = Math.Max(maxHi, hi);
        long lim = (long)Math.Sqrt((double)maxHi) + 2;
        int ne = Array.BinarySearch(_p32, (uint)Math.Min(uint.MaxValue, lim));
        uint nEff = (uint)(ne < 0 ? ~ne : ne + 1);
        bool useGlobal = _klarge < nEff;
        long bitsWords = wantBits || useGlobal ? (long)k * words : 1;
        if (s.CapK < k || s.CapGroups < groups || s.CapBits < bitsWords || (wantBits && !s.HostBits))
        {
            CL.clFinish(_q);
            FreeSlot(s);
            s.CapK = k; s.CapGroups = groups; s.CapBits = bitsWords;
            s.DBase = Buf(_ctx, CL.MEM_READ_ONLY, 8L * k);
            s.DNbits = Buf(_ctx, CL.MEM_READ_ONLY, 4L * k);
            s.DCounts = Buf(_ctx, CL.MEM_WRITE_ONLY, 4 * groups);
            s.DLasts = Buf(_ctx, CL.MEM_WRITE_ONLY, 4 * groups);
            s.DBits = Buf(_ctx, CL.MEM_READ_WRITE, (4 * bitsWords + 15) / 16 * 16);
            s.HBase = (ulong*)NativeMemory.Alloc((nuint)(8L * k));
            s.HNbits = (uint*)NativeMemory.Alloc((nuint)(4L * k));
            s.HCounts = (uint*)NativeMemory.Alloc((nuint)(4 * groups));
            s.HLasts = (int*)NativeMemory.Alloc((nuint)(4 * groups));
            s.HBits = wantBits ? (uint*)NativeMemory.Alloc((nuint)(4 * bitsWords)) : null;
            s.HostBits = wantBits;
        }
        for (int i = 0; i < k; i++)
        {
            var (lo, hi) = segs[i];
            s.HBase[i] = (ulong)(lo | 1);
            s.HNbits[i] = (uint)Math.Max(0, (hi - (lo | 1) + 1) >> 1);
        }
        CL.Check(CL.clEnqueueWriteBuffer(_q, s.DBase, 0, 0, (nuint)(8L * k), s.HBase, 0, null, null), "write base");
        CL.Check(CL.clEnqueueWriteBuffer(_q, s.DNbits, 0, 0, (nuint)(4L * k), s.HNbits, 0, null, null), "write nbits");

        if (useGlobal)
        {
            // Puffer leeren, dann große Primzahlen markieren
            IntPtr zb = s.DBits; ulong n4 = (ulong)((bitsWords + 3) / 4);
            CL.clSetKernelArg(_knlZero, 0, (nuint)IntPtr.Size, &zb); CL.clSetKernelArg(_knlZero, 1, 8, &n4);
            nuint zg = (nuint)((n4 + 255) / 256 * 256), zl = 256;
            CL.Check(CL.clEnqueueNDRangeKernel(_q, _knlZero, 1, null, &zg, &zl, 0, null, null), "zero");
            IntPtr b0 = s.DBase, b1 = s.DNbits, b2 = _dPrimes, b3 = _dInv, b7 = s.DBits;
            uint kl = _klarge, npr = nEff, sw = (uint)words;
            CL.clSetKernelArg(_knlLarge, 0, (nuint)IntPtr.Size, &b0); CL.clSetKernelArg(_knlLarge, 1, (nuint)IntPtr.Size, &b1);
            CL.clSetKernelArg(_knlLarge, 2, (nuint)IntPtr.Size, &b2); CL.clSetKernelArg(_knlLarge, 3, (nuint)IntPtr.Size, &b3);
            CL.clSetKernelArg(_knlLarge, 4, 4, &kl); CL.clSetKernelArg(_knlLarge, 5, 4, &npr); CL.clSetKernelArg(_knlLarge, 6, 4, &sw);
            CL.clSetKernelArg(_knlLarge, 7, (nuint)IntPtr.Size, &b7);
            nuint* lg = stackalloc nuint[2] { (nuint)((npr - kl + 63) / 64 * 64), (nuint)k };
            nuint* ll = stackalloc nuint[2] { 64, 1 };
            CL.Check(CL.clEnqueueNDRangeKernel(_q, _knlLarge, 2, null, lg, ll, 0, null, null), "large");
        }

        IntPtr a0 = s.DBase, a1 = s.DNbits, a2 = _dPrimes, a3 = _dInv, a7 = s.DCounts, a8 = s.DLasts, a9 = s.DBits;
        uint np = _nprimes, km = _kmed, c = (uint)cps, wb = wantBits ? 1u : 0u;
        nuint ps = (nuint)IntPtr.Size;
        CL.clSetKernelArg(_knl, 0, ps, &a0); CL.clSetKernelArg(_knl, 1, ps, &a1);
        CL.clSetKernelArg(_knl, 2, ps, &a2); CL.clSetKernelArg(_knl, 3, ps, &a3);
        CL.clSetKernelArg(_knl, 4, 4, &np); CL.clSetKernelArg(_knl, 5, 4, &km); CL.clSetKernelArg(_knl, 6, 4, &c);
        CL.clSetKernelArg(_knl, 7, ps, &a7); CL.clSetKernelArg(_knl, 8, ps, &a8); CL.clSetKernelArg(_knl, 9, ps, &a9);
        CL.clSetKernelArg(_knl, 10, 4, &wb);
        uint klg = _klarge, ug = useGlobal ? 1u : 0u;
        CL.clSetKernelArg(_knl, 11, 4, &klg); CL.clSetKernelArg(_knl, 12, 4, &ug);
        nuint* gws = stackalloc nuint[2] { (nuint)(cps * Wg), (nuint)k };
        nuint* lws = stackalloc nuint[2] { (nuint)Wg, 1 };
        CL.Check(CL.clEnqueueNDRangeKernel(_q, _knl, 2, null, gws, lws, 0, null, null), "kernel");

        var evs = new IntPtr[wantBits ? 3 : 2];
        IntPtr e;
        CL.Check(CL.clEnqueueReadBuffer(_q, s.DCounts, 0, 0, (nuint)(4 * groups), s.HCounts, 0, null, &e), "read counts"); evs[0] = e;
        CL.Check(CL.clEnqueueReadBuffer(_q, s.DLasts, 0, 0, (nuint)(4 * groups), s.HLasts, 0, null, &e), "read lasts"); evs[1] = e;
        if (wantBits)
        {
            CL.Check(CL.clEnqueueReadBuffer(_q, s.DBits, 0, 0, (nuint)(4 * bitsWords), s.HBits, 0, null, &e), "read bits");
            evs[2] = e;
        }
        CL.clFlush(_q);
        return new Batch { Segs = segs, SlotIdx = slotIdx, Cps = cps, Words = words, WantBits = wantBits, Events = evs };
    }

    /// <summary>Wartet auf den Batch. bitsOut[i] enthält die Bytes des Segments (nur bei WantBits).</summary>
    public SegResult[] Collect(Batch b, byte[][] bitsOut = null)
    {
        fixed (IntPtr* e = b.Events) CL.Check(CL.clWaitForEvents((uint)b.Events.Length, e), "wait");
        foreach (var ev in b.Events) CL.clReleaseEvent(ev);
        var s = _slots[b.SlotIdx];
        var res = new SegResult[b.Segs.Length];
        for (int i = 0; i < b.Segs.Length; i++)
        {
            var (lo, hi) = b.Segs[i];
            long cnt = 0, last = 0;
            int lastChunk = -1, lastIdx = 0;
            for (int c = 0; c < b.Cps; c++)
            {
                long g = (long)i * b.Cps + c;
                cnt += s.HCounts[g];
                if (s.HLasts[g] >= 0) { lastChunk = c; lastIdx = s.HLasts[g]; }
            }
            long nbits = s.HNbits[i];
            if (lastChunk >= 0) last = (long)s.HBase[i] + 2L * ((long)lastChunk * ChunkBits + lastIdx);
            if (lo <= 2 && 2 < hi) { cnt++; if (last == 0) last = 2; }
            res[i] = new SegResult(cnt, last, nbits);
            if (b.WantBits && bitsOut != null)
            {
                int nbytes = (int)((nbits + 7) / 8);
                var arr = new byte[nbytes];
                new ReadOnlySpan<byte>((byte*)(s.HBits + (long)i * b.Words), nbytes).CopyTo(arr);
                bitsOut[i] = arr;
            }
        }
        return res;
    }

    public void Dispose()
    {
        if (_q != IntPtr.Zero) CL.clFinish(_q);
        foreach (var s in _slots) FreeSlot(s);
        if (_dPrimes != IntPtr.Zero) { CL.clReleaseMemObject(_dPrimes); CL.clReleaseMemObject(_dInv); }
        if (_knl != IntPtr.Zero) CL.clReleaseKernel(_knl);
        if (_knlLarge != IntPtr.Zero) CL.clReleaseKernel(_knlLarge);
        if (_knlZero != IntPtr.Zero) CL.clReleaseKernel(_knlZero);
        if (_prog != IntPtr.Zero) CL.clReleaseProgram(_prog);
        if (_q != IntPtr.Zero) CL.clReleaseCommandQueue(_q);
        if (_ctx != IntPtr.Zero) CL.clReleaseContext(_ctx);
        _q = _ctx = _prog = _knl = _dPrimes = _dInv = IntPtr.Zero;
    }
}
