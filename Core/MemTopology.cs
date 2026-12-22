using System.Management;

namespace PrimSieb.Core;

/// <summary>
/// Aufbau des Arbeitsspeichers, wie ihn das BIOS meldet (SMBIOS über WMI): Steckplätze, Kanäle, Riegel, Ränge, Takt, Typ.
/// Daraus abgeleitet: Busbreite (64 Bit je Kanal; bei DDR5 zwei unabhängige 32-Bit-Teilkanäle je Riegel), theoretische
/// Spitzenbandbreite und die Zahl der Speicherchips je Riegel (aus Kapazität je Rang und üblicher Chipdichte – die genaue
/// Bestückung meldet das BIOS nicht, deshalb „geschätzt“).
/// </summary>
public sealed class MemTopology
{
    public sealed record Module(string Slot, string Channel, long Bytes, int Ranks, int SpeedMTs, int ConfiguredMTs,
                                int TotalWidth, string Part)
    {
        public double GB => Bytes / (double)(1L << 30);
    }

    public List<Module> Modules { get; } = new();
    /// <summary>Steckplätze auf dem Board (belegt + frei).</summary>
    public int Slots { get; private set; }
    /// <summary>Speicherkanäle des Prozessors (Kanäle mit Riegel + leere Kanäle, soweit erkennbar).</summary>
    public int Channels { get; private set; }
    public List<string> ChannelNames { get; } = new();
    public bool Ddr5 { get; private set; }
    public string TypeName { get; private set; } = "DDR";
    public int Cores { get; private set; } = Environment.ProcessorCount;
    public int Threads { get; } = Environment.ProcessorCount;
    public string CpuName { get; private set; } = "";

    public int PopulatedChannels => Modules.Select(m => m.Channel).Distinct().Count();
    public int MTs => Modules.Count == 0 ? 0 : Modules.Min(m => m.ConfiguredMTs > 0 ? m.ConfiguredMTs : m.SpeedMTs);
    /// <summary>Datenleitungen zwischen Prozessor und Speicher (ohne ECC).</summary>
    public int DataLines => PopulatedChannels * 64;
    /// <summary>Theoretische Spitze: Kanäle × 8 Byte × Transfers/s.</summary>
    public double PeakGBps => PopulatedChannels * 8.0 * MTs / 1000.0;

    /// <summary>Chips je Rang (geschätzt): DDR5 mit 16-Gbit-Chips → 16 GB je Rang = 8 × x8, 8 GB je Rang = 4 × x16; dazu ECC.</summary>
    public int ChipsPerRank(Module m)
    {
        double perRank = m.GB / Math.Max(1, m.Ranks);
        int data = perRank >= (Ddr5 ? 15.5 : 7.5) ? 8 : 4;
        int ecc = m.TotalWidth > 64 ? (Ddr5 ? 2 : 1) : 0;
        return data + ecc;
    }

    public string ChipNote(Module m)
    {
        double perRank = m.GB / Math.Max(1, m.Ranks);
        int data = ChipsPerRank(m) - (m.TotalWidth > 64 ? (Ddr5 ? 2 : 1) : 0);
        double gbit = perRank * 8 / data;
        return $"{data} × {gbit:0} Gbit ×{(data == 8 ? 8 : 16)}";
    }

    static MemTopology _cached;
    public static MemTopology Get() => _cached ??= Load();

    static MemTopology Load()
    {
        var t = new MemTopology();
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT BankLabel, DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, TotalWidth, SMBIOSMemoryType, Attributes, PartNumber FROM Win32_PhysicalMemory"))
                foreach (ManagementObject o in q.Get())
                {
                    string bank = (o["BankLabel"] as string ?? "").Trim(), loc = (o["DeviceLocator"] as string ?? "").Trim();
                    int type = Convert.ToInt32(o["SMBIOSMemoryType"] ?? 0);
                    if (type == 34) t.Ddr5 = true;
                    t.TypeName = type switch { 34 => "DDR5", 26 => "DDR4", 24 => "DDR3", 35 => "LPDDR5", 30 => "LPDDR4", _ => t.TypeName };
                    t.Modules.Add(new Module(loc, ChannelOf(bank, loc), Convert.ToInt64(o["Capacity"] ?? 0L), Math.Max(1, Convert.ToInt32(o["Attributes"] ?? 1) & 15),
                                             Convert.ToInt32(o["Speed"] ?? 0), Convert.ToInt32(o["ConfiguredClockSpeed"] ?? 0),
                                             Convert.ToInt32(o["TotalWidth"] ?? 64), (o["PartNumber"] as string ?? "").Trim()));
                }
            using (var q = new ManagementObjectSearcher("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray"))
                foreach (ManagementObject o in q.Get()) t.Slots += Convert.ToInt32(o["MemoryDevices"] ?? 0);
            using (var q = new ManagementObjectSearcher("SELECT Name, NumberOfCores FROM Win32_Processor"))
                foreach (ManagementObject o in q.Get()) { t.Cores = Convert.ToInt32(o["NumberOfCores"] ?? t.Cores); t.CpuName = (o["Name"] as string ?? "").Trim(); }
        }
        catch { }
        if (t.Modules.Count == 0)                                  // nichts gemeldet: ein Riegel mit der Gesamtgröße
        {
            var (total, _) = RamBench.Memory();
            t.Modules.Add(new Module("DIMM", "A", (long)total, 1, 0, 0, 64, ""));
        }
        t.Slots = Math.Max(t.Slots, t.Modules.Count);
        foreach (var c in t.Modules.Select(m => m.Channel).Distinct().OrderBy(c => c)) t.ChannelNames.Add(c);
        // Desktop-Boards: 2 Kanäle bei 2 oder 4 Steckplätzen – auch wenn nur einer belegt ist
        t.Channels = Math.Max(t.ChannelNames.Count, t.Slots >= 2 ? 2 : 1);
        for (char c = 'A'; t.ChannelNames.Count < t.Channels; c++) if (!t.ChannelNames.Contains(c.ToString())) t.ChannelNames.Add(c.ToString());
        t.ChannelNames.Sort();
        return t;
    }

    /// <summary>„P0 CHANNEL A“, „ChannelB-DIMM0“, „DIMM_A2“ … → „A“.</summary>
    static string ChannelOf(string bank, string loc)
    {
        foreach (var s in new[] { bank, loc })
        {
            var m = System.Text.RegularExpressions.Regex.Match(s, @"CHANNEL\s*([A-H])|Channel([A-H])|DIMM[_\s]?([A-H])\d", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) return (m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).ToUpperInvariant();
        }
        return "A";
    }
}
