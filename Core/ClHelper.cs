using System.Runtime.InteropServices;
using System.Text;

namespace PrimSieb.Core;

/// <summary>Kompakte OpenCL-Hülle für die Mathe-Benchmarks (Kontext, Queue, Programm, Puffer).</summary>
public sealed unsafe class ClRuntime : IDisposable
{
    public readonly ClDevice Dev;
    public IntPtr Ctx, Queue, Program;
    readonly List<IntPtr> _buffers = new();
    readonly Dictionary<string, IntPtr> _kernels = new();

    public ClRuntime(ClDevice dev, string source, string options = "")
    {
        Dev = dev ?? throw new InvalidOperationException("Kein OpenCL-Gerät gefunden.");
        int err;
        IntPtr d = dev.Device;
        Ctx = CL.clCreateContext(IntPtr.Zero, 1, &d, IntPtr.Zero, IntPtr.Zero, &err); CL.Check(err, "clCreateContext");
        Queue = CL.clCreateCommandQueue(Ctx, d, 0, &err); CL.Check(err, "clCreateCommandQueue");
        var src = Encoding.ASCII.GetBytes(source + "\0");
        fixed (byte* s = src) { byte* sp = s; Program = CL.clCreateProgramWithSource(Ctx, 1, &sp, null, &err); }
        CL.Check(err, "clCreateProgramWithSource");
        fixed (byte* o = Encoding.ASCII.GetBytes(options + "\0"))
        {
            err = CL.clBuildProgram(Program, 1, &d, o, IntPtr.Zero, IntPtr.Zero);
            if (err != 0)
            {
                nuint n; CL.clGetProgramBuildInfo(Program, d, CL.PROGRAM_BUILD_LOG, 0, null, &n);
                var log = new byte[(int)n];
                fixed (byte* l = log) CL.clGetProgramBuildInfo(Program, d, CL.PROGRAM_BUILD_LOG, n, l, null);
                throw new InvalidOperationException("OpenCL-Build fehlgeschlagen:\n" + Encoding.UTF8.GetString(log));
            }
        }
    }

    public IntPtr Kernel(string name)
    {
        if (_kernels.TryGetValue(name, out var k)) return k;
        int err;
        fixed (byte* n = Encoding.ASCII.GetBytes(name + "\0")) k = CL.clCreateKernel(Program, n, &err);
        CL.Check(err, "clCreateKernel " + name);
        return _kernels[name] = k;
    }

    public int MaxWorkGroup(string kernel)
    {
        nuint v = 0;
        CL.clGetKernelWorkGroupInfo(Kernel(kernel), Dev.Device, CL.KERNEL_WORK_GROUP_SIZE, (nuint)sizeof(nuint), &v, null);
        return (int)Math.Max(1, Math.Min((ulong)v, Dev.MaxWorkGroup));
    }

    /// <summary>Diagnose: SIMD-Breite (bevorzugtes Vielfaches der Gruppengröße) und privater Speicher je Arbeitselement (Spill).</summary>
    public (int simd, long privateBytes) KernelInfo(string kernel)
    {
        nuint simd = 0; ulong priv = 0;
        CL.clGetKernelWorkGroupInfo(Kernel(kernel), Dev.Device, 0x11B3, (nuint)sizeof(nuint), &simd, null);
        CL.clGetKernelWorkGroupInfo(Kernel(kernel), Dev.Device, 0x11B4, 8, &priv, null);
        return ((int)simd, (long)priv);
    }

    public IntPtr Buffer(long bytes)
    {
        int err;
        var b = CL.clCreateBuffer(Ctx, CL.MEM_READ_WRITE, (nuint)Math.Max(16, bytes), null, &err);
        CL.Check(err, "clCreateBuffer");
        _buffers.Add(b);
        return b;
    }

    public void Write<T>(IntPtr buf, T[] data, long offsetBytes = 0) where T : unmanaged
    {
        fixed (T* p = data) CL.Check(CL.clEnqueueWriteBuffer(Queue, buf, 1, (nuint)offsetBytes, (nuint)(data.Length * sizeof(T)), p, 0, null, null), "write");
    }

    public void Read<T>(IntPtr buf, T[] data, long offsetBytes = 0) where T : unmanaged
    {
        fixed (T* p = data) CL.Check(CL.clEnqueueReadBuffer(Queue, buf, 1, (nuint)offsetBytes, (nuint)(data.Length * sizeof(T)), p, 0, null, null), "read");
    }

    public void Arg(string kernel, uint idx, IntPtr buffer) => CL.Check(CL.clSetKernelArg(Kernel(kernel), idx, (nuint)IntPtr.Size, &buffer), "arg");
    public void Arg<T>(string kernel, uint idx, T value) where T : unmanaged => CL.Check(CL.clSetKernelArg(Kernel(kernel), idx, (nuint)sizeof(T), &value), "arg");
    public void LocalArg(string kernel, uint idx, long bytes) => CL.Check(CL.clSetKernelArg(Kernel(kernel), idx, (nuint)bytes, null), "local arg");

    public void Run(string kernel, long global, int local)
    {
        nuint g = (nuint)global, l = (nuint)local;
        CL.Check(CL.clEnqueueNDRangeKernel(Queue, Kernel(kernel), 1, null, &g, local > 0 ? &l : null, 0, null, null), "kernel " + kernel);
    }

    public void Run2D(string kernel, long gx, long gy, int lx, int ly)
    {
        nuint* g = stackalloc nuint[2] { (nuint)gx, (nuint)gy };
        nuint* l = stackalloc nuint[2] { (nuint)lx, (nuint)ly };
        CL.Check(CL.clEnqueueNDRangeKernel(Queue, Kernel(kernel), 2, null, g, l, 0, null, null), "kernel " + kernel);
    }

    public void Finish() => CL.clFinish(Queue);
    public void Flush() => CL.clFlush(Queue);

    /// <summary>Puffer sofort freigeben (z. B. bei neuer Auflösung).</summary>
    public void Release(IntPtr buf)
    {
        if (buf == IntPtr.Zero) return;
        if (_buffers.Remove(buf)) CL.clReleaseMemObject(buf);
    }

    /// <summary>Nicht blockierendes Lesen in festen (nicht verschiebbaren) Speicher. Rückgabe: Ereignis zum Warten.</summary>
    public IntPtr ReadAsync(IntPtr buf, void* dst, long bytes)
    {
        IntPtr ev;
        CL.Check(CL.clEnqueueReadBuffer(Queue, buf, 0, 0, (nuint)bytes, dst, 0, null, &ev), "read async");
        return ev;
    }

    public static void WaitAndRelease(IntPtr ev)
    {
        if (ev == IntPtr.Zero) return;
        CL.clWaitForEvents(1, &ev);
        CL.clReleaseEvent(ev);
    }

    public void Dispose()
    {
        if (Queue != IntPtr.Zero) CL.clFinish(Queue);
        foreach (var b in _buffers) CL.clReleaseMemObject(b);
        foreach (var k in _kernels.Values) CL.clReleaseKernel(k);
        if (Program != IntPtr.Zero) CL.clReleaseProgram(Program);
        if (Queue != IntPtr.Zero) CL.clReleaseCommandQueue(Queue);
        if (Ctx != IntPtr.Zero) CL.clReleaseContext(Ctx);
        Queue = Ctx = Program = IntPtr.Zero;
    }
}
