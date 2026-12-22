using System.Runtime.InteropServices;
using System.Text;

namespace PrimSieb.Core;

/// <summary>Minimale OpenCL-Anbindung über OpenCL.dll (kommt mit jedem GPU-Treiber, alle Hersteller).</summary>
public static unsafe class CL
{
    const string D = "OpenCL.dll";

    public const uint PLATFORM_NAME = 0x0902, PLATFORM_VENDOR = 0x0903;
    public const ulong DEVICE_TYPE_CPU = 1 << 1, DEVICE_TYPE_GPU = 1 << 2, DEVICE_TYPE_ACCELERATOR = 1 << 3, DEVICE_TYPE_ALL = 0xFFFFFFFF;
    public const uint DEVICE_TYPE = 0x1000, DEVICE_MAX_COMPUTE_UNITS = 0x1002, DEVICE_MAX_WORK_GROUP_SIZE = 0x1004,
        DEVICE_MAX_CLOCK_FREQUENCY = 0x100C, DEVICE_GLOBAL_MEM_SIZE = 0x101F, DEVICE_LOCAL_MEM_SIZE = 0x1023,
        DEVICE_NAME = 0x102B, DEVICE_VENDOR = 0x102C, DRIVER_VERSION = 0x102D, DEVICE_VERSION = 0x102F;
    public const uint PROGRAM_BUILD_LOG = 0x1183, KERNEL_WORK_GROUP_SIZE = 0x11B0;
    public const ulong MEM_READ_WRITE = 1, MEM_WRITE_ONLY = 2, MEM_READ_ONLY = 4;

    [DllImport(D)] public static extern int clGetPlatformIDs(uint num, IntPtr* platforms, uint* n);
    [DllImport(D)] public static extern int clGetPlatformInfo(IntPtr p, uint param, nuint size, void* val, nuint* ret);
    [DllImport(D)] public static extern int clGetDeviceIDs(IntPtr plat, ulong type, uint num, IntPtr* devs, uint* n);
    [DllImport(D)] public static extern int clGetDeviceInfo(IntPtr dev, uint param, nuint size, void* val, nuint* ret);
    [DllImport(D)] public static extern IntPtr clCreateContext(IntPtr props, uint n, IntPtr* devs, IntPtr cb, IntPtr ud, int* err);
    [DllImport(D)] public static extern IntPtr clCreateCommandQueue(IntPtr ctx, IntPtr dev, ulong props, int* err);
    [DllImport(D)] public static extern IntPtr clCreateProgramWithSource(IntPtr ctx, uint count, byte** src, nuint* lens, int* err);
    [DllImport(D)] public static extern int clBuildProgram(IntPtr prog, uint n, IntPtr* devs, byte* opts, IntPtr cb, IntPtr ud);
    [DllImport(D)] public static extern int clGetProgramBuildInfo(IntPtr prog, IntPtr dev, uint param, nuint size, void* val, nuint* ret);
    [DllImport(D)] public static extern IntPtr clCreateKernel(IntPtr prog, byte* name, int* err);
    [DllImport(D)] public static extern int clSetKernelArg(IntPtr k, uint idx, nuint size, void* val);
    [DllImport(D)] public static extern int clGetKernelWorkGroupInfo(IntPtr k, IntPtr dev, uint param, nuint size, void* val, nuint* ret);
    [DllImport(D)] public static extern IntPtr clCreateBuffer(IntPtr ctx, ulong flags, nuint size, void* host, int* err);
    [DllImport(D)] public static extern int clEnqueueWriteBuffer(IntPtr q, IntPtr buf, uint blocking, nuint off, nuint size, void* ptr, uint nev, IntPtr* evs, IntPtr* ev);
    [DllImport(D)] public static extern int clEnqueueReadBuffer(IntPtr q, IntPtr buf, uint blocking, nuint off, nuint size, void* ptr, uint nev, IntPtr* evs, IntPtr* ev);
    [DllImport(D)] public static extern int clEnqueueNDRangeKernel(IntPtr q, IntPtr k, uint dim, nuint* off, nuint* global, nuint* local, uint nev, IntPtr* evs, IntPtr* ev);
    [DllImport(D)] public static extern int clFlush(IntPtr q);
    [DllImport(D)] public static extern int clFinish(IntPtr q);
    [DllImport(D)] public static extern int clWaitForEvents(uint n, IntPtr* evs);
    [DllImport(D)] public static extern int clReleaseEvent(IntPtr e);
    [DllImport(D)] public static extern int clReleaseMemObject(IntPtr m);
    [DllImport(D)] public static extern int clReleaseKernel(IntPtr k);
    [DllImport(D)] public static extern int clReleaseProgram(IntPtr p);
    [DllImport(D)] public static extern int clReleaseCommandQueue(IntPtr q);
    [DllImport(D)] public static extern int clReleaseContext(IntPtr c);

    public static void Check(int err, string what)
    {
        if (err != 0) throw new InvalidOperationException($"OpenCL-Fehler {err} bei {what}");
    }

    public static string DevStr(IntPtr dev, uint param)
    {
        nuint n;
        if (clGetDeviceInfo(dev, param, 0, null, &n) != 0 || n == 0) return "";
        var buf = new byte[(int)n];
        fixed (byte* b = buf) clGetDeviceInfo(dev, param, n, b, null);
        return Encoding.UTF8.GetString(buf).TrimEnd('\0').Trim();
    }

    public static ulong DevU64(IntPtr dev, uint param)
    {
        ulong v = 0;
        clGetDeviceInfo(dev, param, 8, &v, null);
        return v;
    }

    public static uint DevU32(IntPtr dev, uint param)
    {
        uint v = 0;
        clGetDeviceInfo(dev, param, 4, &v, null);
        return v;
    }

    public static string PlatStr(IntPtr p, uint param)
    {
        nuint n;
        if (clGetPlatformInfo(p, param, 0, null, &n) != 0 || n == 0) return "";
        var buf = new byte[(int)n];
        fixed (byte* b = buf) clGetPlatformInfo(p, param, n, b, null);
        return Encoding.UTF8.GetString(buf).TrimEnd('\0').Trim();
    }
}

/// <summary>Ein OpenCL-Gerät (beliebiger Hersteller).</summary>
public sealed class ClDevice
{
    [System.Text.Json.Serialization.JsonIgnore] public IntPtr Platform, Device;
    public string Name = "", Vendor = "", PlatformName = "", Version = "", Driver = "";
    public ulong Type, GlobalMem, LocalMem;
    public uint ComputeUnits, ClockMHz, MaxWorkGroup;

    public string Key => $"{PlatformName}|{Name}";
    public bool IsGpu => (Type & CL.DEVICE_TYPE_GPU) != 0;
    public string TypeText => IsGpu ? "GPU" : (Type & CL.DEVICE_TYPE_CPU) != 0 ? "CPU (OpenCL)" : "Beschleuniger";
    public override string ToString() => $"{Name}  ({TypeText}, {PlatformName})";

    static List<ClDevice> _cache;

    /// <summary>Alle OpenCL-Geräte. GPUs zuerst. Leere Liste, wenn kein OpenCL-Treiber existiert.</summary>
    public static unsafe List<ClDevice> All()
    {
        if (_cache != null) return _cache;
        var list = new List<ClDevice>();
        try
        {
            uint np = 0;
            if (CL.clGetPlatformIDs(0, null, &np) == 0 && np > 0)
            {
                var plats = stackalloc IntPtr[(int)np];
                CL.clGetPlatformIDs(np, plats, null);
                for (int i = 0; i < np; i++)
                {
                    uint nd = 0;
                    if (CL.clGetDeviceIDs(plats[i], CL.DEVICE_TYPE_ALL, 0, null, &nd) != 0 || nd == 0) continue;
                    var devs = new IntPtr[nd];
                    fixed (IntPtr* d = devs) CL.clGetDeviceIDs(plats[i], CL.DEVICE_TYPE_ALL, nd, d, null);
                    string pname = CL.PlatStr(plats[i], CL.PLATFORM_NAME);
                    foreach (var d in devs)
                        list.Add(new ClDevice
                        {
                            Platform = plats[i], Device = d, PlatformName = pname,
                            Name = CL.DevStr(d, CL.DEVICE_NAME), Vendor = CL.DevStr(d, CL.DEVICE_VENDOR),
                            Version = CL.DevStr(d, CL.DEVICE_VERSION), Driver = CL.DevStr(d, CL.DRIVER_VERSION),
                            Type = CL.DevU64(d, CL.DEVICE_TYPE), GlobalMem = CL.DevU64(d, CL.DEVICE_GLOBAL_MEM_SIZE),
                            LocalMem = CL.DevU64(d, CL.DEVICE_LOCAL_MEM_SIZE),
                            ComputeUnits = CL.DevU32(d, CL.DEVICE_MAX_COMPUTE_UNITS),
                            ClockMHz = CL.DevU32(d, CL.DEVICE_MAX_CLOCK_FREQUENCY),
                            MaxWorkGroup = (uint)CL.DevU64(d, CL.DEVICE_MAX_WORK_GROUP_SIZE),
                        });
                }
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        _cache = list.OrderBy(d => d.IsGpu ? 0 : 1).ToList();
        return _cache;
    }

    // ------------------------------------------------------------------ Geräteliste ohne Treiber im Prozess
    // Der OpenCL-Treiber belegt beim ersten Aufruf ~110 MB Arbeitsspeicher, auch wenn danach nichts rechnet.
    // Für die Oberfläche reicht die Liste der Namen: Sie wird von einem kurzen Hilfsprozess („--cllist“)
    // ermittelt und zwischengespeichert. Geladen wird der Treiber erst, wenn wirklich etwas auf der GPU läuft.
    static readonly System.Text.Json.JsonSerializerOptions ListOpts = new() { IncludeFields = true };
    static string ListPath => Path.Combine(Path.GetDirectoryName(AppConfig.ConfigPath)!, "opencl_geraete.json");

    public static void WriteListing(string path)
    {
        var l = All().Select(d => new ClDevice
        {
            PlatformName = d.PlatformName, Name = d.Name, Vendor = d.Vendor, Version = d.Version, Driver = d.Driver, Type = d.Type,
            GlobalMem = d.GlobalMem, LocalMem = d.LocalMem, ComputeUnits = d.ComputeUnits, ClockMHz = d.ClockMHz, MaxWorkGroup = d.MaxWorkGroup,
        }).ToList();
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(l, ListOpts));
    }

    static List<ClDevice> ReadListing()
    {
        try { return File.Exists(ListPath) ? System.Text.Json.JsonSerializer.Deserialize<List<ClDevice>>(File.ReadAllText(ListPath), ListOpts) : null; }
        catch { return null; }
    }

    static bool RefreshListing(int waitMs)
    {
        try
        {
            string exe = Environment.ProcessPath;
            if (exe == null || Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(ListPath)!);
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, $"--cllist \"{ListPath}\"") { UseShellExecute = false, CreateNoWindow = true });
            return p != null && (waitMs == 0 || p.WaitForExit(waitMs) && p.ExitCode == 0);
        }
        catch { return false; }
    }

    /// <summary>Geräte für die Anzeige (ohne Handles). Aus dem Zwischenspeicher, im Hintergrund aktualisiert.</summary>
    public static List<ClDevice> Listing()
    {
        if (_cache != null) return _cache;
        var l = ReadListing();
        if (l != null) { RefreshListing(0); return l; }
        if (RefreshListing(15000) && ReadListing() is { } fresh) return fresh;
        return All();                                           // Hilfsprozess nicht möglich → direkt
    }

    public static ClDevice Find(string key)
    {
        var all = All();
        return all.FirstOrDefault(d => d.Key == key) ?? all.FirstOrDefault(d => d.IsGpu) ?? all.FirstOrDefault();
    }
}
