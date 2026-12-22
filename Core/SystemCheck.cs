using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Microsoft.Win32;

namespace PrimSieb.Core;

public enum Sev { Ok, Info, Hint, Problem }

/// <summary>Ein Ergebnis des Systemchecks: Bereich, Befund, Details und – falls sinnvoll – ein Vorschlag.</summary>
public sealed record Finding(Sev Sev, string Area, string Title, string Detail, string Advice = "");

/// <summary>
/// Systemcheck: prüft Arbeitsspeicher (Takt, XMP/EXPO, Kanäle, Bandbreite), Prozessor unter Last (Takt, Temperatur,
/// Drosselung), Energieplan, Grafikkarte (Treiberalter, Resizable BAR, PCIe-Anbindung, Last-Test), Datenträger,
/// Windows-Einstellungen, Hintergrundlast und die Rechenkorrektheit von CPU und GPU.
/// </summary>
public static class SystemCheck
{
    public static List<Finding> Run(Action<string, double> progress, CancellationToken ct)
    {
        var f = new List<Finding>();
        var steps = new (string name, Action act)[]
        {
            ("Arbeitsspeicher", () => Memory(f)),
            ("Speicherbandbreite", () => Bandwidth(f, ct)),
            ("Hintergrundlast", () => Background(f)),
            ("Prozessor unter Last", () => CpuLoad(f, ct)),
            ("Energieplan", () => Power(f)),
            ("Grafikkarte", () => Gpu(f, ct)),
            ("Datenträger", () => Disks(f)),
            ("Windows", () => Windows(f)),
            ("Rechenkorrektheit", () => Correctness(f, ct)),
        };
        for (int i = 0; i < steps.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(steps[i].name, (double)i / steps.Length);
            try { steps[i].act(); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { f.Add(new Finding(Sev.Info, steps[i].name, "Konnte nicht vollständig geprüft werden", ex.Message)); }
        }
        progress?.Invoke("Fertig", 1);
        return f;
    }

    static IEnumerable<ManagementObject> Wmi(string query, string scope = null)
    {
        using var s = scope == null ? new ManagementObjectSearcher(query) : new ManagementObjectSearcher(scope, query);
        foreach (ManagementObject o in s.Get()) yield return o;
    }

    static T Get<T>(ManagementObject o, string prop, T def = default)
    {
        try { var v = o[prop]; return v == null ? def : (T)Convert.ChangeType(v, typeof(T)); } catch { return def; }
    }

    // ------------------------------------------------------------------ Arbeitsspeicher
    static int _dimms, _mts;
    static void Memory(List<Finding> f)
    {
        var mods = Wmi("SELECT Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, DeviceLocator, BankLabel, PartNumber, Manufacturer FROM Win32_PhysicalMemory").ToList();
        _dimms = mods.Count;
        if (mods.Count == 0) { f.Add(new Finding(Sev.Info, "Arbeitsspeicher", "Module nicht auslesbar", "Windows liefert keine Moduldaten.")); return; }
        double gb = mods.Sum(m => (double)Get<ulong>(m, "Capacity")) / 1073741824.0;
        int type = Get<int>(mods[0], "SMBIOSMemoryType");
        string typ = type switch { 34 => "DDR5", 26 => "DDR4", 24 => "DDR3", 35 => "LPDDR5", 30 => "LPDDR4", _ => "RAM" };
        int rated = mods.Max(m => Get<int>(m, "Speed")), conf = mods.Min(m => Get<int>(m, "ConfiguredClockSpeed"));
        _mts = conf > 0 ? conf : rated;
        var parts = mods.Select(m => (Get<string>(m, "PartNumber") ?? "").Trim()).Distinct().ToList();
        string slots = string.Join(", ", mods.Select(m => $"{Get<string>(m, "BankLabel")} {Get<string>(m, "DeviceLocator")} ({Get<ulong>(m, "Capacity") / 1073741824} GB)".Trim()));
        var chans = mods.Select(m => System.Text.RegularExpressions.Regex.Match(Get<string>(m, "BankLabel") ?? "", @"CHANNEL\s*([A-Z])", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value)
                        .Where(c => c != "").ToList();
        bool sameChannel = mods.Count >= 2 && chans.Count == mods.Count && chans.Distinct().Count() == 1;
        f.Add(new Finding(Sev.Ok, "Arbeitsspeicher", $"{gb:0} GB {typ}, {mods.Count} Modul(e), {conf} MT/s", $"Steckplätze: {slots}. Module: {string.Join(" / ", parts)}"));
        if (mods.Count == 1)
            f.Add(new Finding(Sev.Problem, "Arbeitsspeicher", "Nur ein Speichermodul (Single-Channel)",
                "Mit einem Modul läuft der Speicher nur einkanalig – die Speicherbandbreite ist halb so groß. Das bremst Spiele, integrierte Grafik und speicherlastige Rechnungen deutlich.",
                "Ein zweites, baugleiches Modul einsetzen (Dual-Channel). Im Handbuch steht, welche Steckplätze (meist A2 + B2) zu verwenden sind."));
        else if (sameChannel)
        {
            _dimms = 1;
            f.Add(new Finding(Sev.Problem, "Arbeitsspeicher", $"Alle Module im selben Kanal ({chans[0]})",
                "Die Module stecken in Steckplätzen desselben Speicherkanals – der Speicher läuft dann nur einkanalig mit halber Bandbreite.",
                "Module laut Mainboard-Handbuch umstecken (meist A2 + B2)."));
        }
        else if (mods.Count == 3)
            f.Add(new Finding(Sev.Hint, "Arbeitsspeicher", "Drei Module – ungleichmäßige Bestückung", "Ein Teil des Speichers läuft dann nur einkanalig.", "2 oder 4 gleiche Module verwenden."));
        if (parts.Count > 1)
            f.Add(new Finding(Sev.Hint, "Arbeitsspeicher", "Unterschiedliche Module gemischt", "Gemischte Module laufen oft nur mit dem langsamsten gemeinsamen Takt und lockeren Timings.", "Möglichst ein Kit aus baugleichen Modulen nutzen."));
        // XMP / EXPO: Standardtakte (JEDEC) laut Typ
        int jedecMax = typ == "DDR5" ? 4800 : typ == "DDR4" ? 2400 : 0;
        if (conf > 0 && rated > 0 && conf < rated * 0.97)
            f.Add(new Finding(Sev.Hint, "Arbeitsspeicher", $"Speicher läuft langsamer als möglich ({conf} statt {rated} MT/s)",
                "Die Module können mehr, laufen aber mit reduziertem Takt.", "Im BIOS/UEFI das Speicherprofil (Intel XMP bzw. AMD EXPO) aktivieren."));
        else if (jedecMax > 0 && conf > 0 && conf <= jedecMax)
            f.Add(new Finding(Sev.Info, "Arbeitsspeicher", $"Speicher im Standardtakt ({conf} MT/s)",
                $"{conf} MT/s ist der JEDEC-Standardtakt für {typ}. Viele Module haben ein schnelleres Profil (z. B. {typ} {(typ == "DDR5" ? "6000" : "3200")}), das erst im BIOS eingeschaltet werden muss.",
                "Prüfen, ob die Module ein XMP-/EXPO-Profil haben (Aufkleber/Datenblatt), und es im BIOS aktivieren."));
        // Auslastung jetzt
        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref ms) && ms.dwMemoryLoad >= 85)
            f.Add(new Finding(Sev.Hint, "Arbeitsspeicher", $"Arbeitsspeicher zu {ms.dwMemoryLoad} % belegt", "Wenig freier Speicher führt zu Auslagerung auf den Datenträger – das kostet viel Tempo.",
                "Nicht benötigte Programme schließen (siehe Hintergrundlast) oder mehr RAM einbauen."));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    // ------------------------------------------------------------------ Speicherbandbreite
    static unsafe void Bandwidth(List<Finding> f, CancellationToken ct)
    {
        const long Bytes = 1L << 30;
        byte* buf = (byte*)NativeMemory.AlignedAlloc((nuint)Bytes, 4096);
        try
        {
            Parallel.For(0, 64, i => new Span<byte>(buf + i * (Bytes / 64), (int)(Bytes / 64)).Fill((byte)i));
            int threads = Environment.ProcessorCount;
            double best = 0;
            for (int pass = 0; pass < 4; pass++)
            {
                ct.ThrowIfCancellationRequested();
                var sw = Stopwatch.StartNew();
                long chunk = Bytes / threads / 32 * 32;
                Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
                {
                    var acc = Vector256<ulong>.Zero;
                    var p = (Vector256<ulong>*)(buf + t * chunk);
                    long n = chunk / 32;
                    for (long k = 0; k + 3 < n; k += 4) acc ^= p[k] + p[k + 1] + p[k + 2] + p[k + 3];
                    if (acc == Vector256<ulong>.AllBitsSet) Console.Write("");         // Ergebnis „benutzen“
                });
                best = Math.Max(best, Bytes / sw.Elapsed.TotalSeconds / 1e9);
            }
            int ch = Math.Clamp(_dimms, 1, 2);
            double theory = _mts > 0 ? ch * 8.0 * _mts / 1000 : 0;
            double ratio = theory > 0 ? best / theory : 0;
            string det = theory > 0 ? $"Gemessen {best:0.0} GB/s lesend, theoretisch {theory:0} GB/s ({ch} Kanal/Kanäle × {_mts} MT/s) → {ratio * 100:0} %." : $"Gemessen {best:0.0} GB/s lesend.";
            if (theory > 0 && ratio < 0.45)
                f.Add(new Finding(Sev.Hint, "Arbeitsspeicher", $"Speicherbandbreite niedrig ({best:0} GB/s)", det,
                    "Module in die empfohlenen Steckplätze für Dual-Channel stecken, XMP/EXPO aktivieren, Hintergrundlast prüfen."));
            else f.Add(new Finding(Sev.Ok, "Arbeitsspeicher", $"Speicherbandbreite {best:0.0} GB/s", det + " Üblich sind 55–85 % des theoretischen Werts."));
        }
        finally { NativeMemory.AlignedFree(buf); }
    }

    // ------------------------------------------------------------------ Hintergrundlast
    static void Background(List<Finding> f)
    {
        var self = Process.GetCurrentProcess().Id;
        var t0 = new Dictionary<int, (string name, TimeSpan cpu)>();
        foreach (var p in Process.GetProcesses())
            try { if (p.Id != self && p.Id != 0) t0[p.Id] = (p.ProcessName, p.TotalProcessorTime); } catch { } finally { p.Dispose(); }
        var sw = Stopwatch.StartNew();
        Thread.Sleep(2500);
        double el = sw.Elapsed.TotalSeconds;
        var load = new List<(string name, double pct, long mem)>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (t0.TryGetValue(p.Id, out var a))
                    load.Add((a.name, (p.TotalProcessorTime - a.cpu).TotalSeconds / el / Environment.ProcessorCount * 100, p.WorkingSet64));
            }
            catch { }
            finally { p.Dispose(); }
        }
        double total = load.Sum(x => x.pct);
        var top = load.OrderByDescending(x => x.pct).Take(4).Where(x => x.pct >= 0.5).ToList();
        string topTxt = top.Count == 0 ? "keine nennenswerte Last" : string.Join(", ", top.Select(x => $"{x.name} {x.pct:0.0} %"));
        var mem = load.GroupBy(x => x.name).Select(g => (name: g.Key, mem: g.Sum(x => x.mem))).OrderByDescending(x => x.mem).Take(4)
                      .Select(x => $"{x.name} {x.mem / 1073741824.0:0.0} GB");
        if (total >= 12)
            f.Add(new Finding(Sev.Hint, "Hintergrundlast", $"Andere Programme belegen {total:0} % der CPU", $"Größte Verbraucher: {topTxt}.",
                "Für Benchmarks und Spiele diese Programme schließen – sie verfälschen Messungen und kosten Leistung."));
        else f.Add(new Finding(Sev.Ok, "Hintergrundlast", $"Leerlauf sauber ({total:0.0} % CPU durch andere Programme)", $"Größte Verbraucher: {topTxt}. Größter Speicherbedarf: {string.Join(", ", mem)}."));
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (up.TotalDays >= 14)
            f.Add(new Finding(Sev.Info, "Windows", $"Seit {up.TotalDays:0} Tagen nicht neu gestartet", "Lange Laufzeiten sammeln Speicherlecks und halb installierte Updates an.", "Gelegentlich neu starten."));
    }

    // ------------------------------------------------------------------ Prozessor
    static void CpuLoad(List<Finding> f, CancellationToken ct)
    {
        string name = HardwareInfo.CpuName;
        int baseMhz = Wmi("SELECT MaxClockSpeed FROM Win32_Processor").Select(o => Get<int>(o, "MaxClockSpeed")).FirstOrDefault();
        var hub = SensorHub.Instance;
        var idle = hub.Latest;
        var clocks = new List<double>(); var temps = new List<double>(); var watts = new List<double>();
        using var stop = new CancellationTokenSource();
        int threads = Environment.ProcessorCount;
        var workers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
        {
            double a = 1.0000001, b = 0.9999999, c = 0;
            while (!stop.IsCancellationRequested) for (int k = 0; k < 100000; k++) c = Math.FusedMultiplyAdd(a, c, b);
            if (c == 42) Console.Write("");
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
        workers.ForEach(w => w.Start());
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 8 && !ct.IsCancellationRequested)
        {
            Thread.Sleep(500);
            if (sw.Elapsed.TotalSeconds < 2) continue;                       // Anlaufphase
            var s = hub.Latest;
            if (s.CpuClock is double cl) clocks.Add(cl);
            if (s.CpuTemp is double tp) temps.Add(tp);
            if (s.CpuPower is double w) watts.Add(w);
        }
        stop.Cancel();
        workers.ForEach(w => w.Join());
        ct.ThrowIfCancellationRequested();
        double avg = clocks.Count > 0 ? clocks.Average() : 0;
        string det = $"{name}, Basistakt {baseMhz} MHz. Unter Volllast auf allen {threads} Threads: Ø {avg:0} MHz"
                   + (watts.Count > 0 ? $", {watts.Average():0} W" : "") + (temps.Count > 0 ? $", max. {temps.Max():0} °C" : ", Temperatur nicht verfügbar (PawnIO + Admin)") + ".";
        if (avg > 0 && baseMhz > 0 && avg < baseMhz * 0.93)
            f.Add(new Finding(Sev.Problem, "Prozessor", $"CPU taktet unter Last unter dem Basistakt ({avg:0} MHz)", det,
                "Ursachen: Energiesparplan/Energiemodus, zu hohe Temperatur (Kühler, Wärmeleitpaste, Lüfter) oder zu niedrige Leistungsgrenzen im BIOS."));
        else f.Add(new Finding(Sev.Ok, "Prozessor", $"Takt unter Last in Ordnung (Ø {avg:0} MHz)", det));
        if (temps.Count > 0 && temps.Max() >= 95)
            f.Add(new Finding(Sev.Problem, "Prozessor", $"CPU sehr heiß ({temps.Max():0} °C)", "Die CPU erreicht ihre Temperaturgrenze und drosselt.",
                "Kühler prüfen (sitzt fest? Lüfter drehen? Staub?), Wärmeleitpaste erneuern, Gehäuselüftung verbessern."));
        else if (temps.Count > 0 && temps.Max() >= 88)
            f.Add(new Finding(Sev.Hint, "Prozessor", $"CPU warm unter Volllast ({temps.Max():0} °C)", "Noch im erlaubten Bereich, aber mit wenig Reserve.", "Staub entfernen, Lüfterkurve im BIOS etwas steiler einstellen."));
    }

    // ------------------------------------------------------------------ Energieplan
    static void Power(List<Finding> f)
    {
        string guid = "";
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
            guid = (k?.GetValue("ActivePowerScheme") as string ?? "").ToLowerInvariant();
        }
        catch { }
        string nm = guid switch
        {
            "a1841308-3541-4fab-bc81-f71556f20b4a" => "Energiesparmodus",
            "381b4222-f694-41f0-9685-ff5bb260df2e" => "Ausbalanciert",
            "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "Höchstleistung",
            "e9a42b02-d5df-448d-aa00-03f14749eb61" => "Ultimative Leistung",
            _ => "eigener Plan",
        };
        switch (guid)
        {
            case "a1841308-3541-4fab-bc81-f71556f20b4a":
                f.Add(new Finding(Sev.Problem, "Energieplan", $"Energiesparplan aktiv ({nm})", "Der Energiesparmodus senkt Takt und Leistung stark.", "Systemsteuerung → Energieoptionen → „Ausbalanciert“ oder „Höchstleistung“ wählen."));
                break;
            case "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c": case "e9a42b02-d5df-448d-aa00-03f14749eb61":
                f.Add(new Finding(Sev.Ok, "Energieplan", $"Leistungsplan aktiv ({nm})", "Die CPU darf jederzeit voll takten."));
                break;
            default:
                f.Add(new Finding(Sev.Ok, "Energieplan", $"Energieplan: {(nm == "" ? "unbekannt" : nm)}", "„Ausbalanciert“ ist für die meisten Systeme richtig – die CPU taktet bei Last trotzdem voll hoch."));
                break;
        }
        // Windows-11-Energiemodus (Überlagerung): beste Energieeffizienz bremst
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
            string ov = (k?.GetValue("ActiveOverlayAcPowerScheme") as string ?? "").ToLowerInvariant();
            if (ov == "961cc777-2547-4f9d-8174-7d86181b8a7a")
                f.Add(new Finding(Sev.Hint, "Energieplan", "Energiemodus „Beste Energieeffizienz“", "Windows begrenzt damit die Leistung.", "Einstellungen → System → Netzbetrieb und Akku → Energiemodus „Ausbalanciert“ oder „Beste Leistung“."));
        }
        catch { }
        if (GetSystemPowerStatus(out var ps) && ps.BatteryFlag != 128 && ps.ACLineStatus == 0)
            f.Add(new Finding(Sev.Hint, "Energieplan", "Akkubetrieb", "Im Akkubetrieb drosseln Notebooks CPU und GPU deutlich.", "Für Benchmarks das Netzteil anschließen."));
    }

    [StructLayout(LayoutKind.Sequential)] struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

    // ------------------------------------------------------------------ Grafikkarte
    static void Gpu(List<Finding> f, CancellationToken ct)
    {
        foreach (var v in Wmi("SELECT Name, DriverVersion, DriverDate, PNPDeviceID FROM Win32_VideoController"))
        {
            string name = Get<string>(v, "Name") ?? "";
            if (name.Contains("Basic", StringComparison.OrdinalIgnoreCase) || name.Contains("Remote", StringComparison.OrdinalIgnoreCase) || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) continue;
            string ver = Get<string>(v, "DriverVersion") ?? "";
            DateTime? date = null;
            try { var d = Get<string>(v, "DriverDate"); if (!string.IsNullOrEmpty(d)) date = ManagementDateTimeConverter.ToDateTime(d); } catch { }
            int ageDays = date is DateTime dt ? (int)(DateTime.Now - dt).TotalDays : -1;
            string det = $"Treiber {ver}" + (date is DateTime d2 ? $" vom {d2:dd.MM.yyyy}" : "");
            if (ageDays > 240)
                f.Add(new Finding(Sev.Hint, "Grafikkarte", $"{name}: Treiber ist {ageDays / 30} Monate alt", det,
                    "Aktuellen Treiber vom Hersteller installieren (Intel Arc Control / NVIDIA App / AMD Adrenalin) – neue Treiber bringen oft spürbar mehr Leistung."));
            else f.Add(new Finding(Sev.Ok, "Grafikkarte", $"{name}", det + (ageDays >= 0 ? $" ({ageDays} Tage alt)" : "")));
            // PCIe-Anbindung (für alle Hersteller aus dem Gerätebaum)
            var link = PciLink(Get<string>(v, "PNPDeviceID"));
            if (link is { } lk && lk.maxWidth > 1 && SensorHub.Instance.IntelPci() == null)   // ×1 = interne Brücke, Intel: genauer über IGCL
            {
                var (cg, cw, mg, mw) = lk;
                f.Add(new Finding(cw < mw ? Sev.Hint : Sev.Ok, "Grafikkarte", $"PCIe-Anbindung: Gen {cg} ×{cw} (möglich Gen {mg} ×{mw})",
                    cw < mw ? "Die Karte ist mit weniger Leitungen angebunden als sie kann – steckt sie im richtigen (obersten) Steckplatz?" : "Im Leerlauf schalten viele Karten die PCIe-Generation zum Stromsparen herunter; das ist normal.",
                    cw < mw ? "Grafikkarte in den obersten x16-Steckplatz setzen; M.2-SSDs teilen sich auf manchen Boards Leitungen mit dem GPU-Steckplatz." : ""));
            }
        }
        // Intel: Resizable BAR über IGCL (Arc-Karten verlieren ohne ReBAR oft viel Leistung)
        var pci = SensorHub.Instance.IntelPci();
        if (pci is { } pv)
        {
            var (mg2, mw2, cg2, cw2, sup, on) = pv;
            if (on) f.Add(new Finding(Sev.Ok, "Grafikkarte", "Resizable BAR ist aktiv", $"Laut Intel-Treiber: Karte angebunden mit PCIe Gen {mg2} ×{mw2}" + (cg2 > 0 ? $", gerade Gen {cg2} ×{cw2}." : ".")));
            else if (sup) f.Add(new Finding(Sev.Problem, "Grafikkarte", "Resizable BAR ist AUS", "Intel-Arc-Karten verlieren ohne Resizable BAR in Spielen oft 20–40 % Leistung und ruckeln stärker.",
                "Im BIOS/UEFI „Above 4G Decoding“ und „Re-Size BAR Support“ einschalten (dafür muss CSM/Legacy aus sein)."));
            else f.Add(new Finding(Sev.Hint, "Grafikkarte", "Resizable BAR wird nicht unterstützt", "Mainboard oder CPU bieten kein Resizable BAR – Intel Arc läuft damit spürbar langsamer.", "BIOS-Update prüfen, danach „Re-Size BAR“ einschalten."));
        }
        // Last-Test: 6 s Raytracing auf der GPU, Temperatur/Takt/Leistung beobachten
        var dev = ClDevice.Find("");
        if (dev == null) { f.Add(new Finding(Sev.Hint, "Grafikkarte", "Keine OpenCL-Grafikkarte", "GPU-Tests und GPU-Benchmarks sind nicht möglich.", "Aktuellen Grafiktreiber installieren – er bringt OpenCL mit.")); return; }
        try
        {
            using var bh = new PrimSieb.Singularity.SingRenderer();
            bh.Resize(1920, 1080, true);
            var s = new PrimSieb.Singularity.SingScene { Samples = 2, Time = 30 };
            double yaw = 0.6;
            var sw = Stopwatch.StartNew();
            var temps = new List<double>(); var clocks = new List<double>(); var watts = new List<double>();
            int frames = 0; double lastS = 0;
            while (sw.Elapsed.TotalSeconds < 7 && !ct.IsCancellationRequested)
            {
                s.Time += 0.1; yaw += 0.01; s.Orbit(28, yaw, 0.16);
                if (bh.Render(s, null) >= 0) frames++;
                if (sw.Elapsed.TotalSeconds - lastS > 0.5 && sw.Elapsed.TotalSeconds > 2)
                {
                    lastS = sw.Elapsed.TotalSeconds;
                    var sn = SensorHub.Instance.Latest;
                    if (sn.GpuTemp is double t) temps.Add(t);
                    if (sn.GpuClock is double c) clocks.Add(c);
                    if (sn.GpuPower is double w) watts.Add(w);
                }
            }
            var pciLoad = SensorHub.Instance.IntelPci();
            string det = $"{bh.AdapterName}: {frames / sw.Elapsed.TotalSeconds:0} Bilder/s (Singularität 1080p, Direct3D 12)"
                       + (clocks.Count > 0 ? $", Ø {clocks.Average():0} MHz" : "") + (watts.Count > 0 ? $", Ø {watts.Average():0} W" : "")
                       + (temps.Count > 0 ? $", max. {temps.Max():0} °C" : "") + (pciLoad is { } pl && pl.curGen > 0 ? $", PCIe unter Last Gen {pl.curGen} ×{pl.curWidth}" : "") + ".";
            if (temps.Count > 0 && temps.Max() >= 90)
                f.Add(new Finding(Sev.Hint, "Grafikkarte", $"GPU wird sehr warm ({temps.Max():0} °C)", det, "Gehäuselüftung verbessern, Staub entfernen, ggf. Lüfterkurve anpassen."));
            else f.Add(new Finding(Sev.Ok, "Grafikkarte", "GPU unter Last stabil", det));
            if (pciLoad is { } px && px.curGen > 0 && px.maxGen > 0 && px.curGen < px.maxGen)
                f.Add(new Finding(Sev.Hint, "Grafikkarte", $"PCIe läuft unter Last nur mit Gen {px.curGen} (möglich Gen {px.maxGen})", "Das Mainboard/der Steckplatz bietet nicht die volle PCIe-Generation.", "BIOS: PCIe-Modus des Steckplatzes auf „Auto“/„Gen4“ stellen; oberen Steckplatz nutzen."));
        }
        catch (Exception ex) { f.Add(new Finding(Sev.Problem, "Grafikkarte", "GPU-Lasttest fehlgeschlagen", ex.Message, "Grafiktreiber neu installieren.")); }
    }

    // PCIe-Link aus dem Gerätebaum (DEVPKEY_PciDevice_*), falls vorhanden
    [StructLayout(LayoutKind.Sequential)] struct DEVPROPKEY { public Guid fmtid; public uint pid; }
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint dev, string id, int flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint dev, int flags);
    [DllImport("cfgmgr32.dll")] static extern unsafe int CM_Get_DevNode_PropertyW(uint dev, ref DEVPROPKEY key, out uint type, byte* buf, ref uint size, int flags);
    static readonly Guid PciKey = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");

    static unsafe (int curGen, int curWidth, int maxGen, int maxWidth)? PciLink(string pnp)
    {
        if (string.IsNullOrEmpty(pnp) || !pnp.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)) return null;
        if (CM_Locate_DevNodeW(out uint dn, pnp, 0) != 0) return null;
        uint Read(uint node, uint pid)
        {
            var k = new DEVPROPKEY { fmtid = PciKey, pid = pid };
            uint v = 0, size = 4;
            return CM_Get_DevNode_PropertyW(node, ref k, out _, (byte*)&v, ref size, 0) == 0 ? v : 0;
        }
        // Manche Karten (z. B. Intel Arc) haben eine interne PCIe-Brücke: die echte Steckplatz-Anbindung steht weiter oben
        // im Gerätebaum. Genommen wird der Knoten mit der breitesten möglichen Anbindung.
        (int, int, int, int)? best = null;
        uint node = dn;
        for (int lvl = 0; lvl < 4; lvl++)
        {
            uint cs = Read(node, 9), cw = Read(node, 10), ms = Read(node, 11), mw = Read(node, 12);
            if (mw > 0 && (best == null || mw > best.Value.Item4)) best = ((int)cs, (int)cw, (int)ms, (int)mw);
            if (CM_Get_Parent(out uint parent, node, 0) != 0) break;
            node = parent;
        }
        return best;
    }

    // ------------------------------------------------------------------ Datenträger
    static void Disks(List<Finding> f)
    {
        var sys = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        double freePct = 100.0 * sys.AvailableFreeSpace / sys.TotalSize;
        var det = $"Laufwerk {sys.Name.TrimEnd('\\')}: {sys.AvailableFreeSpace / 1e9:0} GB von {sys.TotalSize / 1e9:0} GB frei ({freePct:0} %).";
        if (freePct < 8) f.Add(new Finding(Sev.Problem, "Datenträger", $"Systemlaufwerk fast voll ({freePct:0} % frei)", det, "Platz schaffen: Datenträgerbereinigung, große Downloads/Spiele verschieben. SSDs werden fast voll deutlich langsamer."));
        else if (freePct < 15) f.Add(new Finding(Sev.Hint, "Datenträger", $"Wenig Platz auf dem Systemlaufwerk ({freePct:0} % frei)", det, "Mindestens 15–20 % frei lassen."));
        else f.Add(new Finding(Sev.Ok, "Datenträger", $"Genug Platz auf dem Systemlaufwerk ({freePct:0} % frei)", det));
        try
        {
            foreach (var d in Wmi("SELECT FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
            {
                string n = Get<string>(d, "FriendlyName") ?? "?";
                int media = Get<int>(d, "MediaType"), bus = Get<int>(d, "BusType"), health = Get<int>(d, "HealthStatus");
                string mt = media switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "unbekannt" };
                string bt = bus switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 10 => "SAS", _ => "" };
                if (bus == 7) continue;                                          // USB-Sticks/Kartenleser
                string info = $"{n}: {mt}{(bt != "" ? " · " + bt : "")}, {Get<ulong>(d, "Size") / 1e9:0} GB";
                if (health == 1) f.Add(new Finding(Sev.Hint, "Datenträger", $"{n}: Warnung zum Zustand", info, "Daten sichern und den Datenträger mit dem Hersteller-Tool prüfen."));
                else if (health == 2) f.Add(new Finding(Sev.Problem, "Datenträger", $"{n}: fehlerhaft!", info, "Sofort Daten sichern – der Datenträger meldet einen Defekt."));
                else f.Add(new Finding(Sev.Ok, "Datenträger", $"{n} gesund", info));
            }
            // System auf HDD?
            string letter = sys.Name[..1];
            foreach (var part in Wmi($"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '{letter}'", @"root\Microsoft\Windows\Storage"))
            {
                uint num = Get<uint>(part, "DiskNumber");
                foreach (var pd in Wmi($"SELECT MediaType, FriendlyName FROM MSFT_PhysicalDisk WHERE DeviceId = '{num}'", @"root\Microsoft\Windows\Storage"))
                    if (Get<int>(pd, "MediaType") == 3)
                        f.Add(new Finding(Sev.Problem, "Datenträger", "Windows läuft von einer Festplatte (HDD)", $"{Get<string>(pd, "FriendlyName")} – HDDs sind bei kleinen Zugriffen ~100× langsamer als SSDs.", "Windows auf eine SSD umziehen – die spürbarste Beschleunigung überhaupt."));
            }
        }
        catch { }
    }

    // ------------------------------------------------------------------ Windows
    static void Windows(List<Finding> f)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            int hags = k?.GetValue("HwSchMode") is int v ? v : 0;
            f.Add(new Finding(hags == 2 ? Sev.Ok : Sev.Info, "Windows", hags == 2 ? "Hardwarebeschleunigte GPU-Planung an" : "Hardwarebeschleunigte GPU-Planung aus",
                "Überlässt die Planung der GPU-Aufgaben der Grafikkarte selbst (weniger Verzögerung).",
                hags == 2 ? "" : "Einstellungen → System → Anzeige → Grafik → Standardgrafikeinstellungen ändern → einschalten (Neustart nötig)."));
        }
        catch { }
        try
        {
            using var g = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar");
            bool gm = !(g?.GetValue("AutoGameModeEnabled") is int gv && gv == 0);
            f.Add(new Finding(gm ? Sev.Ok : Sev.Info, "Windows", gm ? "Spielmodus an" : "Spielmodus aus", "Der Spielmodus gibt Spielen Vorrang vor Hintergrundaufgaben.", gm ? "" : "Einstellungen → Spielen → Spielmodus einschalten."));
        }
        catch { }
        try
        {
            foreach (var d in Wmi("SELECT VirtualizationBasedSecurityStatus FROM Win32_DeviceGuard", @"root\Microsoft\Windows\DeviceGuard"))
                if (Get<int>(d, "VirtualizationBasedSecurityStatus") == 2)
                    f.Add(new Finding(Sev.Info, "Windows", "Speicherintegrität / VBS aktiv",
                        "Virtualisierungsbasierte Sicherheit schützt Windows vor Schadsoftware, kostet in manchen Spielen und Benchmarks aber einige Prozent.",
                        "Nur ausschalten, wenn dir die Leistung wichtiger ist als der zusätzliche Schutz (Windows-Sicherheit → Gerätesicherheit → Kernisolierung)."));
        }
        catch { }
        f.Add(new Finding(Sev.Info, "Windows", $"Windows {Environment.OSVersion.Version.Build switch { >= 22000 => "11", _ => "10" }} (Build {Environment.OSVersion.Version.Build})",
            ".NET " + Environment.Version + ", " + (Environment.Is64BitOperatingSystem ? "64 Bit" : "32 Bit")));
        // Schnittstellen und Sensoren
        var cl = ClDevice.Listing();
        f.Add(new Finding(cl.Count > 0 ? Sev.Ok : Sev.Hint, "Treiber & Sensoren", cl.Count > 0 ? $"OpenCL: {string.Join(", ", cl.Select(d => d.Name))}" : "Kein OpenCL", "OpenCL wird für alle GPU-Benchmarks gebraucht."));
        var hub = SensorHub.Instance;
        var sn = hub.Latest;
        if (sn.CpuTemp == null)
            f.Add(new Finding(Sev.Info, "Treiber & Sensoren", "CPU-Temperatur nicht verfügbar",
                hub.IsAdmin ? "PrimSieb läuft als Administrator, aber es kommt kein Temperaturwert (PawnIO fehlt oder die CPU wird nicht erkannt)." : "Dafür braucht es Administratorrechte und den PawnIO-Treiber.",
                hub.IsAdmin ? "PawnIO installieren (Übersicht → Sensoren)." : "Übersicht → „Immer mit Adminrechten starten“ anhaken."));
        else f.Add(new Finding(Sev.Ok, "Treiber & Sensoren", $"CPU-Temperatur verfügbar ({sn.CpuTemp:0} °C)", "über LibreHardwareMonitor + PawnIO"));
    }

    // ------------------------------------------------------------------ Korrektheit
    static void Correctness(List<Finding> f, CancellationToken ct)
    {
        var bp = new BasePrimes();
        var primes = bp.Ensure(10_000_000_000);
        long tot = 0;
        var sw = Stopwatch.StartNew();
        Parallel.For(0, 1000, new ParallelOptions { CancellationToken = ct }, () => new CpuSiever(1 << 20), (i, _, sv) =>
        {
            Interlocked.Add(ref tot, sv.Sieve(i * 10_000_000L, (i + 1) * 10_000_000L, primes).Count);
            return sv;
        }, _ => { });
        bool cpuOk = tot == 455_052_511;
        f.Add(new Finding(cpuOk ? Sev.Ok : Sev.Problem, "Rechenkorrektheit", cpuOk ? "CPU rechnet korrekt" : "CPU RECHNET FALSCH",
            $"Primzahlen bis 10¹⁰ auf allen Kernen: {tot:N0} (richtig: 455.052.511), {1e10 / sw.Elapsed.TotalSeconds / 1e9:0.0} Mrd. Zahlen/s.",
            cpuOk ? "" : "Instabile Übertaktung/Undervolting oder defekter RAM – Übertaktung zurücknehmen und den RAM mit MemTest86 prüfen."));
        var dev = ClDevice.Find("");
        if (dev == null) return;
        try
        {
            using var g = new GpuSiever(dev, 32768, 512);
            var bigPrimes = bp.Ensure(2_000_000_000_000_000);
            g.SetPrimes(bigPrimes);
            var rnd = new Random(7);
            var segs = Enumerable.Range(0, 24).Select(_ => { long a = rnd.NextInt64(0, 1_000_000_000_000_000); return (a, a + rnd.Next(1, 4_000_000)); }).ToArray();
            var bits = new byte[segs.Length][];
            var res = g.Collect(g.Enqueue(0, segs, true), bits);
            var cpu = new CpuSiever(1 << 23);
            int bad = 0;
            for (int i = 0; i < segs.Length; i++)
            {
                var c = cpu.Sieve(segs[i].Item1, segs[i].Item2, bigPrimes);
                if (c.Count != res[i].Count || c.Last != res[i].Last) bad++;
            }
            var s2 = Enumerable.Range(0, 1000).Select(i => (i * 10_000_000L, (i + 1) * 10_000_000L)).ToArray();
            long gt = 0;
            for (int b = 0; b < 5; b++) foreach (var r in g.Collect(g.Enqueue(b % 2, s2.Skip(b * 200).Take(200).ToArray(), false))) gt += r.Count;
            bool ok = bad == 0 && gt == 455_052_511;
            f.Add(new Finding(ok ? Sev.Ok : Sev.Problem, "Rechenkorrektheit", ok ? "GPU rechnet korrekt" : "GPU RECHNET FALSCH",
                $"{segs.Length - bad}/{segs.Length} zufällige Bereiche bis 10¹⁸ stimmen mit der CPU überein, π(10¹⁰) = {gt:N0}.",
                ok ? "" : "GPU-Übertaktung zurücknehmen, Treiber neu installieren; bei Serienfehlern kann der Grafikspeicher defekt sein."));
        }
        catch (Exception ex) { f.Add(new Finding(Sev.Problem, "Rechenkorrektheit", "GPU-Prüfung fehlgeschlagen", ex.Message)); }
    }

    /// <summary>Bericht als Text.</summary>
    public static string Report(List<Finding> f)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Loc.T($"PrimSieb Systemcheck – {DateTime.Now:g}"));
        sb.AppendLine($"{HardwareInfo.CpuName}");
        sb.AppendLine();
        foreach (var g in f.GroupBy(x => x.Area))
        {
            sb.AppendLine("== " + Loc.T(g.Key));
            foreach (var x in g)
            {
                sb.AppendLine($"[{x.Sev switch { Sev.Ok => "OK", Sev.Info => "Info", Sev.Hint => Loc.En ? "Hint" : "Hinweis", _ => "PROBLEM" }}] {Loc.T(x.Title)}");
                if (x.Detail != "") sb.AppendLine("    " + Loc.T(x.Detail));
                if (x.Advice != "") sb.AppendLine("    → " + Loc.T(x.Advice));
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
