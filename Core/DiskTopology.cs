using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PrimSieb.Core;

/// <summary>
/// Was hinter einem Laufwerksbuchstaben steckt (Windows-Speicherverwaltung + Geräte-Eigenschaften):
/// Modell, Art (NVMe-SSD, SATA-SSD, Festplatte, USB, Speicherplatz), Größe, Drehzahl, und bei PCIe-Geräten die echte
/// Anbindung – Generation und Zahl der Lanes, jeweils aktuell und maximal. Bei Speicherplätzen (Storage Spaces) die
/// darin gebündelten Laufwerke. Kanäle und Speicherchips einer SSD meldet Windows nicht – dafür eine kleine Tabelle
/// bekannter Controller, sonst typische Werte (als „geschätzt“ gekennzeichnet).
/// </summary>
public sealed class DiskTopology
{
    public enum Kind { Nvme, SataSsd, Hdd, Usb, Pool, Unknown }
    public Kind Type = Kind.Unknown;
    public string Model = "", Letter = "";
    public long Bytes;
    public int Rpm;
    public int PcieGen, PcieLanes, PcieMaxGen, PcieMaxLanes;
    public int NandChannels = 4, NandPackages = 2;
    public bool HasDram;
    public bool NandKnown;
    public List<string> PoolMembers = new();

    /// <summary>Theoretische Spitze der Anbindung in MB/s (PCIe: GT/s × Lanes × 128/130 / 8; SATA III: 600 MB/s).</summary>
    public double LinkMBps => Type switch
    {
        Kind.Nvme => PcieLanes * GenGTs(PcieGen) * 1000 / 8 * (PcieGen >= 3 ? 128.0 / 130 : 0.8),
        Kind.SataSsd or Kind.Hdd => 600,
        Kind.Usb => 1000,
        _ => 0,
    };
    static double GenGTs(int g) => g switch { 1 => 2.5, 2 => 5, 3 => 8, 4 => 16, 5 => 32, 6 => 64, _ => 8 };
    public string KindName => Type switch
    {
        Kind.Nvme => "NVMe-SSD", Kind.SataSsd => "SATA-SSD", Kind.Hdd => "Festplatte", Kind.Usb => "USB-Laufwerk", Kind.Pool => "Speicherplatz", _ => "Laufwerk",
    };

    static readonly Dictionary<string, DiskTopology> Cache = new();

    public static DiskTopology For(string root)
    {
        string letter = root.Substring(0, 1).ToUpperInvariant();
        lock (Cache) if (Cache.TryGetValue(letter, out var c)) return c;
        var t = new DiskTopology { Letter = letter };
        try { t.Load(letter); } catch { }
        lock (Cache) Cache[letter] = t;
        return t;
    }

    void Load(string letter)
    {
        // Buchstabe → Datenträgernummer
        int disk = -1;
        using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '{letter}'"))
            foreach (ManagementObject o in q.Get()) disk = Convert.ToInt32(o["DiskNumber"]);
        if (disk < 0) return;
        string pnp = "";
        using (var q = new ManagementObjectSearcher($"SELECT Model, PNPDeviceID, Size FROM Win32_DiskDrive WHERE Index = {disk}"))
            foreach (ManagementObject o in q.Get()) { Model = (o["Model"] as string ?? "").Trim(); pnp = o["PNPDeviceID"] as string ?? ""; Bytes = Convert.ToInt64(o["Size"] ?? 0L); }
        if (pnp.StartsWith(@"STORAGE\DISK", StringComparison.OrdinalIgnoreCase) || Model.Contains("Storage Space"))
        {
            Type = Kind.Pool;
            // gebündelte Laufwerke: physische Datenträger, die Windows nicht als eigenen Datenträger zeigt
            var visible = new HashSet<string>();
            using (var q = new ManagementObjectSearcher("SELECT Index FROM Win32_DiskDrive")) foreach (ManagementObject o in q.Get()) visible.Add(Convert.ToString(o["Index"]));
            using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, FriendlyName FROM MSFT_PhysicalDisk"))
                foreach (ManagementObject o in q.Get())
                    if (!visible.Contains(Convert.ToString(o["DeviceId"]))) PoolMembers.Add((o["FriendlyName"] as string ?? "").Trim());
            return;
        }
        int media = 0, bus = 0;
        using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT MediaType, BusType, SpindleSpeed, FriendlyName FROM MSFT_PhysicalDisk WHERE DeviceId = '{disk}'"))
            foreach (ManagementObject o in q.Get())
            {
                media = Convert.ToInt32(o["MediaType"] ?? 0); bus = Convert.ToInt32(o["BusType"] ?? 0);
                long sp = Convert.ToInt64(o["SpindleSpeed"] ?? 0L);
                if (sp > 0 && sp < 30000) Rpm = (int)sp;
                if (o["FriendlyName"] is string fn && fn.Trim() != "") Model = fn.Trim();
            }
        Type = bus == 17 ? Kind.Nvme : bus == 7 ? Kind.Usb : media == 3 ? Kind.Hdd : media == 4 ? Kind.SataSsd : bus == 11 ? (Model.Contains("SSD", StringComparison.OrdinalIgnoreCase) ? Kind.SataSsd : Kind.Hdd) : Kind.Unknown;
        if (Type == Kind.Hdd && Rpm == 0) Rpm = GuessRpm(Model);
        // PCIe-Anbindung des Controllers (Elterngerät des Datenträgers)
        string parent = DevProp.String(pnp, DevProp.Parent);
        if (Type == Kind.Nvme && parent != "")
        {
            (PcieGen, PcieLanes, PcieMaxGen, PcieMaxLanes) = DevProp.Link(parent);
        }
        if (Type == Kind.Nvme && PcieLanes == 0) { PcieGen = 3; PcieLanes = 4; }
        // NAND-Aufbau: bekannte Controller, sonst typisch
        double tb = Bytes / 1e12;
        NandPackages = Math.Clamp((int)Math.Round(tb * 2), 1, 8);
        (NandChannels, HasDram, NandKnown) = Model.ToUpperInvariant() switch
        {
            var m when m.Contains("SN770") || m.Contains("SN7100") || m.Contains("SN580") || m.Contains("SN5000") => (4, false, true),
            var m when m.Contains("SN850") || m.Contains("SN8100") => (8, true, true),
            var m when m.Contains("990 PRO") || m.Contains("980 PRO") || m.Contains("970 EVO") || m.Contains("9100 PRO") => (8, true, true),
            var m when m.Contains("990 EVO") || m.Contains("980") => (4, false, true),
            var m when m.Contains("T500") || m.Contains("T700") || m.Contains("T705") => (Model.Contains("T500") ? 4 : 8, true, true),
            _ => (Type == Kind.SataSsd ? 4 : Type == Kind.Nvme ? (tb >= 1.9 ? 8 : 4) : 0, Type == Kind.SataSsd, false),
        };
    }

    /// <summary>Hersteller-Kürzel: HGST HTS54… / WD…EZRZ = 5400 U/min, HTS72… / 7K… / WD…EZEX = 7200.</summary>
    static int GuessRpm(string m)
    {
        m = m.ToUpperInvariant();
        if (Regex.IsMatch(m, @"HTS54|HTE54|5K|EZRZ|EZAZ|EFRX|LPVX|ST\d+LM")) return 5400;
        if (Regex.IsMatch(m, @"HTS72|HTE72|7K|EZEX|DM00|ST\d+DM")) return 7200;
        return 7200;
    }

    /// <summary>Geräte-Eigenschaften über die Konfigurations-Manager-API (cfgmgr32).</summary>
    internal static class DevProp
    {
        [StructLayout(LayoutKind.Sequential)] public struct Key { public Guid G; public uint Pid; }
        public static readonly Key Parent = new() { G = new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), Pid = 8 };
        static readonly Guid Pci = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");
        public static readonly Key MaxLinkSpeed = new() { G = Pci, Pid = 11 }, MaxLinkWidth = new() { G = Pci, Pid = 12 },
                                   LinkSpeed = new() { G = Pci, Pid = 9 }, LinkWidth = new() { G = Pci, Pid = 10 };

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint inst, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint inst, ref Key key, out uint type, byte[] buf, ref uint size, uint flags);

        static byte[] Get(string id, Key key)
        {
            if (CM_Locate_DevNodeW(out uint inst, id, 0) != 0) return null;
            uint size = 0;
            CM_Get_DevNode_PropertyW(inst, ref key, out _, null, ref size, 0);
            if (size == 0) return null;
            var b = new byte[size];
            return CM_Get_DevNode_PropertyW(inst, ref key, out _, b, ref size, 0) == 0 ? b : null;
        }
        /// <summary>
        /// Echte PCIe-Anbindung eines Geräts: Manche Karten (z. B. Intel Arc) haben eine eigene PCIe-Brücke an Bord –
        /// das Gerät selbst meldet dann nur die interne Verbindung (oft 1.0 × 1). Deshalb die Elternkette hinauf (bis zum
        /// Root-Port des Prozessors) jeweils die breiteste/schnellste Verbindung nehmen.
        /// </summary>
        public static (int gen, int lanes, int maxGen, int maxLanes) Link(string id)
        {
            int gen = 0, lanes = 0, mg = 0, ml = 0;
            for (int depth = 0; depth < 5 && id != ""; depth++)
            {
                int w = Int(id, LinkWidth), g = Int(id, LinkSpeed);
                if (w > lanes || (w == lanes && g > gen)) { lanes = w; gen = g; }
                int mw = Int(id, MaxLinkWidth), mgg = Int(id, MaxLinkSpeed);
                if (mw > ml || (mw == ml && mgg > mg)) { ml = mw; mg = mgg; }
                id = String(id, Parent);
                if (!id.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)) break;
            }
            return (gen, lanes, mg, ml);
        }

        public static string String(string id, Key k) { var b = Get(id, k); return b == null ? "" : System.Text.Encoding.Unicode.GetString(b).TrimEnd('\0'); }
        public static int Int(string id, Key k) { var b = Get(id, k); return b == null || b.Length < 4 ? 0 : BitConverter.ToInt32(b, 0); }
    }
}
