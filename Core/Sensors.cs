using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace PrimSieb.Core;

/// <summary>Ein Messwert-Satz. null = nicht verfügbar.</summary>
public sealed class SensorSnapshot
{
    public double? CpuTemp, CpuClock, CpuPower, CpuLoad;
    public double? GpuTemp, GpuClock, GpuPower, GpuMemTemp, GpuFan, GpuLoad;
    public string CpuSource = "", GpuSource = "";
}

/// <summary>
/// Sammelt Sensorwerte einmal pro Sekunde aus mehreren Quellen:
///  • Windows-Leistungsindikatoren (ohne Treiber): CPU-Takt, CPU-Auslastung, CPU-Leistung (RAPL)
///  • Intel IGCL (ControlLib.dll, ohne Treiber): Arc/Iris-GPU Temperatur, Takt, Leistung
///  • LibreHardwareMonitor (Admin + PawnIO-Treiber): CPU-Temperatur, NVIDIA/AMD-GPUs
/// </summary>
public sealed class SensorHub : IDisposable
{
    public static SensorHub Instance { get; } = new();

    volatile SensorSnapshot _latest = new();
    public SensorSnapshot Latest => _latest;
    public string Status { get; private set; } = "";
    public bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    public bool LhmActive { get; private set; }
    public bool CpuTempAvailable => _latest.CpuTemp != null;

    Thread _thread;
    volatile bool _stop;
    PdhCpu _pdh;
    IgclGpu _igcl;
    LhmSource _lhm;

    // Mittelwerte während eines Laufs
    readonly object _recLock = new();
    List<SensorSnapshot> _rec;

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Sensoren", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void BeginRecording() { lock (_recLock) _rec = new List<SensorSnapshot>(); }

    /// <summary>PCIe/Resizable BAR einer Intel-Grafikkarte (über IGCL), sonst null.</summary>
    public (int maxGen, int maxWidth, int curGen, int curWidth, bool rebarSupported, bool rebarEnabled)? IntelPci() => _igcl?.Pci();

    /// <summary>Beendet die Aufzeichnung und liefert Ø-Leistung und Maximaltemperaturen.</summary>
    public (double? cpuW, double? gpuW, double? cpuTmax, double? gpuTmax) EndRecording()
    {
        List<SensorSnapshot> r;
        lock (_recLock) { r = _rec; _rec = null; }
        if (r == null || r.Count == 0) return (null, null, null, null);
        double? Avg(Func<SensorSnapshot, double?> f) { var v = r.Select(f).Where(x => x != null).ToList(); return v.Count > 0 ? Math.Round(v.Average(x => x.Value), 1) : null; }
        double? Max(Func<SensorSnapshot, double?> f) { var v = r.Select(f).Where(x => x != null).ToList(); return v.Count > 0 ? Math.Round(v.Max(x => x.Value), 1) : null; }
        return (Avg(s => s.CpuPower), Avg(s => s.GpuPower), Max(s => s.CpuTemp), Max(s => s.GpuTemp));
    }

    void Loop()
    {
        try { _pdh = new PdhCpu(); } catch { _pdh = null; }
        try { _igcl = IgclGpu.TryCreate(); } catch { _igcl = null; }
        if (IsAdmin)
        {
            try { _lhm = new LhmSource(); LhmActive = true; } catch (Exception ex) { _lhm = null; Status = "LibreHardwareMonitor: " + ex.Message; }
        }
        while (!_stop)
        {
            var s = new SensorSnapshot();
            try { _pdh?.Read(s); } catch { }
            try { _igcl?.Read(s); } catch { }
            try { _lhm?.Read(s); } catch { }
            _latest = s;
            lock (_recLock) _rec?.Add(s);
            for (int i = 0; i < 10 && !_stop; i++) Thread.Sleep(100);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(1500);
        _pdh?.Dispose(); _igcl?.Dispose(); _lhm?.Dispose();
    }
}

// ============================================================================ Windows PDH
/// <summary>Windows-Leistungsindikatoren über englische Namen (funktioniert auch auf deutschem Windows).</summary>
sealed class PdhCpu : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string src, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterValue(IntPtr counter, uint fmt, IntPtr type, out PDH_FMT_COUNTERVALUE value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint fmt, ref uint bufSize, out uint count, IntPtr buffer);

    [StructLayout(LayoutKind.Sequential)] struct PDH_FMT_COUNTERVALUE { public uint CStatus; public double Value; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct PDH_FMT_COUNTERVALUE_ITEM { public IntPtr Name; public PDH_FMT_COUNTERVALUE Value; }
    const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000;

    readonly IntPtr _q, _perf, _freq, _util, _energy;

    public PdhCpu()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _q) != 0) throw new InvalidOperationException("PDH");
        PdhAddEnglishCounterW(_q, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _perf);
        PdhAddEnglishCounterW(_q, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out _freq);
        PdhAddEnglishCounterW(_q, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out _util);
        PdhAddEnglishCounterW(_q, @"\Energy Meter(*)\Power", IntPtr.Zero, out _energy);
        PdhCollectQueryData(_q);
    }

    static double? Get(IntPtr c)
    {
        if (c == IntPtr.Zero) return null;
        return PdhGetFormattedCounterValue(c, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, IntPtr.Zero, out var v) == 0 && v.CStatus <= 1 ? v.Value : null;
    }

    public void Read(SensorSnapshot s)
    {
        PdhCollectQueryData(_q);
        var perf = Get(_perf);
        var freq = Get(_freq);
        if (perf != null && freq != null && freq > 0) { s.CpuClock = Math.Round(freq.Value * perf.Value / 100); s.CpuSource = "Windows"; }
        var util = Get(_util);
        if (util != null) s.CpuLoad = Math.Min(100, util.Value);
        s.CpuPower = PackagePower();
    }

    /// <summary>RAPL-Paketleistung (mW) aus „Energy Meter“ – z. B. rapl_package0_pkg.</summary>
    double? PackagePower()
    {
        if (_energy == IntPtr.Zero) return null;
        uint size = 0;
        PdhGetFormattedCounterArrayW(_energy, PDH_FMT_DOUBLE, ref size, out uint n, IntPtr.Zero);
        if (size == 0) return null;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(_energy, PDH_FMT_DOUBLE, ref size, out n, buf) != 0) return null;
            int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            double? pkg = null;
            for (int i = 0; i < n; i++)
            {
                var it = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + i * itemSize);
                string name = Marshal.PtrToStringUni(it.Name) ?? "";
                if (it.Value.CStatus > 1) continue;
                if (name.Contains("pkg", StringComparison.OrdinalIgnoreCase) || name.Contains("package", StringComparison.OrdinalIgnoreCase) && !name.Contains("core", StringComparison.OrdinalIgnoreCase))
                    pkg = (pkg ?? 0) + it.Value.Value / 1000.0;
            }
            return pkg != null ? Math.Round(pkg.Value, 1) : null;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void Dispose() { if (_q != IntPtr.Zero) PdhCloseQuery(_q); }
}

// ============================================================================ Intel IGCL
/// <summary>Intel Graphics Control Library (ControlLib.dll, kommt mit dem Intel-Grafiktreiber).</summary>
public sealed unsafe class IgclGpu : IDisposable
{
    const string D = "ControlLib.dll";
    [DllImport(D)] static extern int ctlInit(ref InitArgs args, out IntPtr api);
    [DllImport(D)] static extern int ctlClose(IntPtr api);
    [DllImport(D)] static extern int ctlEnumerateDevices(IntPtr api, ref uint count, IntPtr* devs);
    [DllImport(D)] static extern int ctlPowerTelemetryGet(IntPtr dev, ref PowerTelemetry t);
    [DllImport(D)] static extern int ctlPciGetProperties(IntPtr dev, ref PciProps p);
    [DllImport(D)] static extern int ctlPciGetState(IntPtr dev, ref PciState s);

    [StructLayout(LayoutKind.Sequential)] struct PciAddr { public uint Size; public byte Version; public uint Domain, Bus, Device, Function; }
    [StructLayout(LayoutKind.Sequential)] struct PciSpeed { public uint Size; public byte Version; public int Gen; public int Width; public long MaxBandwidth; }
    [StructLayout(LayoutKind.Sequential)] struct PciProps { public uint Size; public byte Version; public PciAddr Address; public PciSpeed MaxSpeed; public byte RebarSupported, RebarEnabled; }
    [StructLayout(LayoutKind.Sequential)] struct PciState { public uint Size; public byte Version; public PciSpeed Speed; }

    /// <summary>PCIe-Anbindung und Resizable BAR laut Intel-Treiber (null, wenn nicht abfragbar).</summary>
    public (int maxGen, int maxWidth, int curGen, int curWidth, bool rebarSupported, bool rebarEnabled)? Pci()
    {
        try
        {
            var p = new PciProps { Size = (uint)sizeof(PciProps), Version = 1 };
            p.Address.Size = (uint)sizeof(PciAddr); p.MaxSpeed.Size = (uint)sizeof(PciSpeed);
            int rc = ctlPciGetProperties(_dev, ref p);
            if (rc != 0) { p.Version = 0; rc = ctlPciGetProperties(_dev, ref p); }
            if (rc != 0) return null;
            var s = new PciState { Size = (uint)sizeof(PciState), Version = 1 };
            s.Speed.Size = (uint)sizeof(PciSpeed);
            int rs = ctlPciGetState(_dev, ref s);
            return (p.MaxSpeed.Gen, p.MaxSpeed.Width, rs == 0 ? s.Speed.Gen : -1, rs == 0 ? s.Speed.Width : -1, p.RebarSupported != 0, p.RebarEnabled != 0);
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct InitArgs
    {
        public uint Size; public byte Version; public uint AppVersion; public uint Flags; public uint SupportedVersion;
        public uint D1; public ushort D2, D3; public uint D4a, D4b;   // GUID ohne 8-Byte-Ausrichtung (C: 36 Byte)
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Item
    {
        public byte Supported; public int Units; public int Type; public ulong Value;
        public double? Get()
        {
            if (Supported == 0) return null;
            return Type switch
            {
                0 => (sbyte)Value, 1 => (byte)Value, 2 => (short)Value, 3 => (ushort)Value, 4 => (int)Value, 5 => (uint)Value,
                6 => (long)Value, 7 => Value, 8 => BitConverter.Int32BitsToSingle((int)Value), 9 => BitConverter.Int64BitsToDouble((long)Value),
                _ => null,
            };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Psu { public byte Supported; public int Type; public Item Energy; public Item Voltage; }

    [StructLayout(LayoutKind.Sequential)]
    struct PowerTelemetry
    {
        public uint Size; public byte Version;
        public Item TimeStamp, GpuEnergy, GpuVoltage, GpuClock, GpuTemp, GlobalActivity, RenderActivity, MediaActivity;
        public byte L1, L2, L3, L4, L5;
        public Item VramEnergy, VramVoltage, VramClock, VramEffClock, VramRead, VramWrite, VramTemp;
        public byte M1, M2, M3, M4, M5;
        public Item CardEnergy;
        public Psu P0, P1, P2, P3, P4;
        public Item Fan0, Fan1, Fan2, Fan3, Fan4;
        public Item GpuVrTemp, VramVrTemp, SaVrTemp, GpuEffClock, OverVoltPct, PowerPct, TempPct, VramReadBw, VramWriteBw;
    }

    IntPtr _api, _dev;
    double _lastT = -1, _lastAct = -1, _lastActT = -1;
    readonly double[] _lastEs = { -1, -1 };
    public static string Diag2 = "";

    public static string Diag = "";
    public static IgclGpu TryCreate()
    {
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, D))) return null;
        var g = new IgclGpu();
        var a = new InitArgs { Size = (uint)sizeof(InitArgs), Version = 0, AppVersion = (1u << 16) | 1, Flags = 1 };
        int rc = ctlInit(ref a, out g._api);
        Diag = $"init=0x{rc:X} size={sizeof(InitArgs)} tel={sizeof(PowerTelemetry)}";
        if (rc != 0 || g._api == IntPtr.Zero) return null;
        uint n = 0;
        rc = ctlEnumerateDevices(g._api, ref n, null);
        Diag += $" enum=0x{rc:X} n={n}";
        if (n == 0) { g.Dispose(); return null; }
        var devs = stackalloc IntPtr[(int)n];
        ctlEnumerateDevices(g._api, ref n, devs);
        g._dev = devs[0];
        return g;
    }

    public void Read(SensorSnapshot s)
    {
        var t = new PowerTelemetry { Size = (uint)sizeof(PowerTelemetry), Version = 1 };
        int rc = ctlPowerTelemetryGet(_dev, ref t);
        if (rc != 0) { Diag += $" tel=0x{rc:X}"; return; }
        s.GpuTemp = t.GpuTemp.Get() is double tp && tp > 0 ? Math.Round(tp, 1) : s.GpuTemp;
        s.GpuClock = t.GpuEffClock.Get() is double ce && ce > 0 ? Math.Round(ce)
                   : t.GpuClock.Get() is double c && c > 0 ? Math.Round(c) : s.GpuClock;
        s.GpuMemTemp = t.VramTemp.Get() is double vt && vt > 0 ? Math.Round(vt, 1) : null;
        s.GpuFan = t.Fan0.Get() is double f && f >= 0 ? f : null;
        // Leistung = Δ Energie / Δ Zeit. Nimmt den ersten Zähler, der sich bewegt (Karte, sonst GPU-Chip).
        double? ts = t.TimeStamp.Get();
        var energies = new[] { t.CardEnergy.Get(), t.GpuEnergy.Get() };
        Diag2 = $"card={energies[0]} gpu={energies[1]} ts={ts} pct={t.PowerPct.Get()}";
        if (ts != null)
        {
            if (_lastT > 0 && ts > _lastT)
                for (int i = 0; i < energies.Length; i++)
                    if (energies[i] is double e && _lastEs[i] >= 0 && e > _lastEs[i])
                    {
                        s.GpuPower = Math.Round((e - _lastEs[i]) / (ts.Value - _lastT), 1);
                        break;
                    }
            for (int i = 0; i < energies.Length; i++) _lastEs[i] = energies[i] ?? -1;
            _lastT = ts.Value;
        }
        // Auslastung = Δ Aktivitätszähler / Δ Zeit (zählt auch Compute/OpenCL – der Task-Manager zeigt standardmäßig nur „3D“)
        if (t.GlobalActivity.Get() is double act && ts is double tsa)
        {
            if (_lastAct >= 0 && tsa > _lastActT && act >= _lastAct)
            {
                double ratio = (act - _lastAct) / (tsa - _lastActT);
                if (ratio > 1.5) ratio /= 1e6;                    // Zähler in µs, Zeit in s
                if (ratio >= 0 && ratio <= 1.05) s.GpuLoad = Math.Round(Math.Min(1, ratio) * 100);
            }
            _lastAct = act; _lastActT = tsa;
        }
        s.GpuSource = "Intel IGCL";
    }

    public void Dispose() { if (_api != IntPtr.Zero) ctlClose(_api); _api = IntPtr.Zero; }
}

// ============================================================================ LibreHardwareMonitor
/// <summary>CPU-Temperatur (braucht Admin + PawnIO) sowie NVIDIA/AMD-GPUs.</summary>
sealed class LhmSource : IDisposable
{
    readonly LibreHardwareMonitor.Hardware.Computer _pc;

    public LhmSource()
    {
        _pc = new LibreHardwareMonitor.Hardware.Computer { IsCpuEnabled = true, IsGpuEnabled = true };
        _pc.Open();
    }

    public void Read(SensorSnapshot s)
    {
        foreach (var hw in _pc.Hardware)
        {
            hw.Update();
            var type = hw.HardwareType;
            if (type == LibreHardwareMonitor.Hardware.HardwareType.Cpu)
            {
                var temps = hw.Sensors.Where(x => x.SensorType == LibreHardwareMonitor.Hardware.SensorType.Temperature && x.Value is > 0 and < 150).ToList();
                var t = temps.FirstOrDefault(x => x.Name.Contains("Tctl") || x.Name.Contains("Package")) ?? temps.FirstOrDefault();
                if (t != null) { s.CpuTemp = Math.Round(t.Value!.Value, 1); s.CpuSource = "LibreHardwareMonitor"; }
                var p = hw.Sensors.FirstOrDefault(x => x.SensorType == LibreHardwareMonitor.Hardware.SensorType.Power && x.Name.Contains("Package") && x.Value > 0);
                if (p != null && s.CpuPower == null) s.CpuPower = Math.Round(p.Value!.Value, 1);
            }
            else if (type is LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia or LibreHardwareMonitor.Hardware.HardwareType.GpuAmd && s.GpuSource == "")
            {
                var t = hw.Sensors.FirstOrDefault(x => x.SensorType == LibreHardwareMonitor.Hardware.SensorType.Temperature && x.Name.Contains("Core") && x.Value > 0);
                var c = hw.Sensors.FirstOrDefault(x => x.SensorType == LibreHardwareMonitor.Hardware.SensorType.Clock && x.Name.Contains("Core") && x.Value > 0);
                var p = hw.Sensors.FirstOrDefault(x => x.SensorType == LibreHardwareMonitor.Hardware.SensorType.Power && x.Value > 0);
                if (t != null) s.GpuTemp = Math.Round(t.Value!.Value, 1);
                if (c != null) s.GpuClock = Math.Round(c.Value!.Value);
                if (p != null) s.GpuPower = Math.Round(p.Value!.Value, 1);
                s.GpuSource = "LibreHardwareMonitor";
            }
        }
    }

    public void Dispose() { try { _pc.Close(); } catch { } }
}
