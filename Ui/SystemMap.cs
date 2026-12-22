using System.Diagnostics;
using System.Management;
using System.Windows;
using System.Windows.Media;
using PrimSieb.Core;

namespace PrimSieb.Ui;

/// <summary>
/// Systemplan für den Systemcheck: der echte Aufbau dieses Rechners als Platine – Prozessor mit seinen Kernen,
/// Speicher-Steckplätze (belegt/frei), Grafikkarte mit ihrer tatsächlichen PCIe-Anbindung, Laufwerke mit ihrer
/// Anbindung (NVMe-Lanes, SATA) und Windows. Während der Prüfung leuchtet der gerade getestete Teil, danach trägt
/// jeder Teil die Farbe seines schlechtesten Befunds (grün = in Ordnung, gelb = Hinweis, rot = Problem).
/// </summary>
public sealed class SystemMap : FrameworkElement
{
    public sealed record Gpu(string Name, int Gen, int Lanes, int MaxGen, int MaxLanes);

    /// <summary>Gerade laufender Prüfschritt (Name wie in <see cref="SystemCheck"/>), leer = keiner.</summary>
    public string Current = "";
    readonly Dictionary<string, Sev> _sev = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    MemTopology _mem;
    List<Gpu> _gpus = new();
    List<DiskTopology> _disks = new();
    bool _loaded;

    public SystemMap()
    {
        // Intel Arc: die Karte meldet nur ihre interne Brücke (1.0 × 1) – die echte Anbindung kennt der Intel-Treiber (IGCL)
        IsVisibleChanged += (_, _) => { if (IsVisible) FixIntelLink(); };
        Task.Run(() =>
        {
            var mem = MemTopology.Get();
            var gpus = new List<Gpu>();
            try
            {
                using var q = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController");
                foreach (ManagementObject o in q.Get())
                {
                    string id = o["PNPDeviceID"] as string ?? "";
                    if (!id.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)) continue;      // keine virtuellen Anzeigen
                    var (g, l, mg, ml) = DiskTopology.DevProp.Link(id);
                    gpus.Add(new Gpu((o["Name"] as string ?? "").Trim(), g, l, mg, ml));
                }
            }
            catch { }
            var disks = DiskBench.Drives().Select(d => DiskTopology.For(d.root)).ToList();
            return (mem, gpus, disks);
        }).ContinueWith(t =>
        {
            if (t.Status != TaskStatus.RanToCompletion) return;
            (_mem, _gpus, _disks) = t.Result;
            _loaded = true;
            FixIntelLink();
            InvalidateVisual();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void FixIntelLink()
    {
        if (_gpus.Count == 0 || _gpus[0].Lanes > 1) return;
        try
        {
            if (SensorHub.Instance.IntelPci() is { } p && p.maxWidth > 1)
            {
                var g = _gpus[0];
                _gpus[0] = g with { Gen = p.curGen > 0 ? p.curGen : p.maxGen, Lanes = p.curWidth > 0 ? p.curWidth : p.maxWidth, MaxGen = p.maxGen, MaxLanes = p.maxWidth };
                InvalidateVisual();
            }
        }
        catch { }
    }

    /// <summary>Befunde übernehmen: je Bauteil der schlechteste.</summary>
    public void SetFindings(IEnumerable<Finding> list)
    {
        _sev.Clear();
        foreach (var f in list)
        {
            string k = Part(f.Area);
            if (f.Sev == Sev.Info && _sev.ContainsKey(k)) continue;
            if (!_sev.TryGetValue(k, out var s) || Rank(f.Sev) > Rank(s)) _sev[k] = f.Sev;
        }
        InvalidateVisual();
    }
    public void Reset() { _sev.Clear(); Current = ""; InvalidateVisual(); }
    static int Rank(Sev s) => s switch { Sev.Problem => 3, Sev.Hint => 2, Sev.Ok => 1, _ => 0 };

    /// <summary>Prüfschritt → Bauteil.</summary>
    static string Part(string area) => area switch
    {
        "Arbeitsspeicher" or "Speicherbandbreite" => "ram",
        "Prozessor unter Last" or "Hintergrundlast" or "Energieplan" or "Rechenkorrektheit" => "cpu",
        "Grafikkarte" => "gpu",
        "Datenträger" => "disk",
        "Windows" => "os",
        _ => area.Contains("Speicher") ? "ram" : area.Contains("Grafik") ? "gpu" : area.Contains("Daten") ? "disk" : "cpu",
    };

    public void Tick() { if (IsVisible) InvalidateVisual(); }

    static SolidColorBrush B(byte a, Color c) => new(Color.FromArgb(a, c.R, c.G, c.B));
    static Color Good => Viz.T.Good;
    static Color Warn => Viz.T.Warn;
    static Color Bad => Viz.T.Bad;
    static Color Info => Viz.Dk(0x5C, 0xA8, 0xFF);
    static Color Idle => Viz.Dk(0x5A, 0x62, 0x70);
    static Color Accent => Viz.T.Accent;

    /// <summary>Farbe und Leuchten eines Bauteils (läuft gerade → pulsierend blau).</summary>
    (Color c, double glow) State(string part)
    {
        if (Part(Current) == part && Current != "" && Current != "Fertig")
            return (Accent, 0.55 + 0.45 * Math.Sin(_clock.Elapsed.TotalSeconds * 6));
        if (_sev.TryGetValue(part, out var s))
            return (s switch { Sev.Ok => Good, Sev.Hint => Warn, Sev.Problem => Bad, _ => Info }, 0.35);
        return (Idle, 0);
    }

    void Part(DrawingContext dc, Rect r, string part, double radius = 6)
    {
        var (c, g) = State(part);
        if (g > 0) dc.DrawRoundedRectangle(B((byte)(70 * g), c), null, new Rect(r.X - 6, r.Y - 6, r.Width + 12, r.Height + 12), radius + 4, radius + 4);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x20, 0x24, 0x2E)), new Pen(new SolidColorBrush(c), g > 0 ? 2 : 1), r, radius, radius);
    }

    void Label(DrawingContext dc, string s, Point p, double size = 11, Brush b = null, bool center = true, double maxW = 0, bool oneLine = false)
    {
        var t = Viz.Text(this, s, size, b ?? Viz.VSub);
        if (maxW > 0) t.MaxTextWidth = maxW;
        if (oneLine) { t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; }
        dc.DrawText(t, center ? new Point(p.X - Math.Min(t.Width, maxW > 0 ? maxW : t.Width) / 2, p.Y) : p);
    }

    void Lanes(DrawingContext dc, Point a, Point b, int lanes, string part, bool vertical)
    {
        var (c, g) = State(part);
        bool active = part != "" && Part(Current) == part && Current != "" && Current != "Fertig";
        var pen = new Pen(B((byte)(0x50 + 0x80 * g), g > 0 ? c : Viz.Dk(0xC8, 0xA0, 0x40)), 1);
        int n = Math.Clamp(lanes, 1, 16);
        double spread = Math.Min(3.2 * n, 48), t = _clock.Elapsed.TotalSeconds;
        for (int i = 0; i < n; i++)
        {
            double o = n == 1 ? 0 : (i / (n - 1.0) - 0.5) * spread;
            var p0 = vertical ? new Point(a.X + o, a.Y) : new Point(a.X, a.Y + o);
            var p1 = vertical ? new Point(b.X + o, b.Y) : new Point(b.X, b.Y + o);
            dc.DrawLine(pen, p0, p1);
            // während der Prüfung: Datenpakete laufen über die Leitungen (je Leitung versetzt, mit Leuchtspur)
            if (active)
                for (int k = 0; k < 2; k++)
                {
                    double u = (t * 0.9 + i * 0.137 + k * 0.5) % 1.0;
                    for (int tr = 0; tr < 4; tr++)
                    {
                        double uu = u - tr * 0.025;
                        if (uu < 0) continue;
                        var pp = new Point(p0.X + (p1.X - p0.X) * uu, p0.Y + (p1.Y - p0.Y) * uu);
                        dc.DrawEllipse(B((byte)(220 - tr * 55), c), null, pp, 2.2 - tr * 0.4, 2.2 - tr * 0.4);
                    }
                }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 260 || h < 220) return;
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(8, 10, 15)), null, new Rect(0, 0, w, h), 8, 8);
        Label(dc, "Dein System – Teile leuchten während ihrer Prüfung, danach in der Farbe ihres Befunds", new Point(12, 8), 11.5, Viz.Muted, false, w - 24);
        if (!_loaded) { Label(dc, "Aufbau wird ermittelt …", new Point(w / 2, h / 2)); return; }
        // Platine
        var board = new Rect(16, 34, w - 32, h - 50);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x0F, 0x22, 0x1C)), new Pen(B(0x40, Viz.Dk(0x60, 0xB0, 0x90)), 1), board, 8, 8);
        var grid = new Pen(B(0x0C, Viz.Dk(0x60, 0xB0, 0x90)), 1);
        for (double x = board.X + 12; x < board.Right; x += 22) dc.DrawLine(grid, new Point(x, board.Y + 4), new Point(x, board.Bottom - 4));
        for (double y = board.Y + 12; y < board.Bottom; y += 22) dc.DrawLine(grid, new Point(board.X + 4, y), new Point(board.Right - 4, y));

        var mem = _mem;
        double tt = _clock.Elapsed.TotalSeconds;
        // Platinen-Details: Leiterbahnen, Kondensatoren, Stromanschluss
        var trace = new Pen(B(0x22, Viz.Dk(0x80, 0xD0, 0xA8)), 1.2);
        for (int i = 0; i < 9; i++)
        {
            double y = board.Y + 30 + i * (board.Height - 60) / 8;
            dc.DrawLine(trace, new Point(board.X + 8, y), new Point(board.X + 40 + 12 * (i % 3), y));
            dc.DrawLine(trace, new Point(board.X + 40 + 12 * (i % 3), y), new Point(board.X + 56 + 12 * (i % 3), y + 10));
        }
        var cap = new SolidColorBrush(Viz.Dk(0x2A, 0x2E, 0x36));
        var capTop = new SolidColorBrush(Viz.Dk(0x9C, 0xA4, 0xB0));
        // ---------------------------------------------------------------- Prozessor
        double cs = Math.Min(board.Width * 0.22, board.Height * 0.32);
        var cpu = new Rect(board.X + board.Width * 0.30 - cs / 2, board.Y + board.Height * 0.08, cs, cs);
        // Spannungswandler-Kondensatoren links vom Sockel
        for (int i = 0; i < 6; i++)
        {
            var cp = new Point(cpu.X - 16, cpu.Y + 10 + i * (cs - 20) / 5);
            dc.DrawEllipse(cap, null, cp, 6, 6);
            dc.DrawEllipse(capTop, null, cp, 3.5, 3.5);
            dc.DrawLine(new Pen(cap, 1), new Point(cp.X - 2, cp.Y), new Point(cp.X + 2, cp.Y));
        }
        Part(dc, cpu, "cpu");
        // Heatspreader: Prägung und Schriftzug
        dc.DrawRoundedRectangle(null, new Pen(B(0x30, Viz.Dk(255, 255, 255)), 1), new Rect(cpu.X + 6, cpu.Y + 6, cs - 12, cs - 12), 4, 4);
        int cores = Math.Max(1, mem.Cores), cc = (int)Math.Ceiling(Math.Sqrt(cores)), cr = (cores + cc - 1) / cc;
        var die = new Rect(cpu.X + cs * 0.18, cpu.Y + cs * 0.14, cs * 0.64, cs * 0.56);
        for (int i = 0; i < cores; i++)
        {
            double tw = die.Width / cc, th = die.Height / cr;
            dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x36, 0x3B, 0x47)), null, new Rect(die.X + (i % cc) * tw + 1.5, die.Y + (i / cc) * th + 1.5, tw - 3, th - 3), 2, 2);
        }
        Label(dc, $"{cores} Kerne · {mem.Threads} Threads", new Point(cpu.X + cs / 2, cpu.Bottom - cs * 0.24), 10);
        Label(dc, mem.CpuName, new Point(cpu.X + cs / 2, cpu.Bottom + 4), 10.5, Viz.VSub, true, cs * 1.6);

        // ---------------------------------------------------------------- Arbeitsspeicher (Steckplätze rechts vom Prozessor)
        int slots = Math.Max(1, mem.Slots);
        double sw = Math.Min(16, board.Width * 0.025), sh = cs * 1.15;
        double sx = cpu.Right + board.Width * 0.06;
        var ramArea = new Rect(sx - 8, cpu.Y - 6, slots * (sw + 10) + 6, sh + 12);
        Part(dc, ramArea, "ram", 4);
        int perCh = Math.Max(1, (int)Math.Ceiling(slots / (double)Math.Max(1, mem.Channels)));
        for (int s = 0; s < slots; s++)
        {
            int ch = s / perCh, idx = s % perCh;
            string chn = ch < mem.ChannelNames.Count ? mem.ChannelNames[ch] : "?";
            var mods = mem.Modules.Where(m => m.Channel == chn).ToList();
            int modIndex = perCh >= 2 ? (idx == perCh - 1 ? 0 : idx + 1) : idx;
            var r = new Rect(sx + s * (sw + 10), cpu.Y, sw, sh);
            dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0x16, 0x18, 0x1E)), null, r);
            if (modIndex < mods.Count)
            {
                dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0x12, 0x3A, 0x2C)), null, new Rect(r.X + 1, r.Y + 2, r.Width - 2, r.Height - 4));
                for (int k = 0; k < 8; k++) dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0x18, 0x1A, 0x20)), null, new Rect(r.X + 3, r.Y + 6 + k * (r.Height - 12) / 8, r.Width - 6, (r.Height - 12) / 8 - 3));
            }
            Label(dc, $"{chn}{idx + 1}", new Point(r.X + sw / 2, r.Bottom + 3), 9.5, Viz.Muted);
        }
        var m0 = mem.Modules[0];
        Label(dc, $"{mem.Modules.Count} × {m0.GB:0} GB {mem.TypeName}-{mem.MTs} · {mem.PopulatedChannels} Kanäle", new Point(ramArea.X + ramArea.Width / 2, ramArea.Bottom + 16), 10.5, Viz.VSub, true, 240);
        // Speicherbus: 64 Leitungen je Kanal (angedeutet)
        Lanes(dc, new Point(cpu.Right, cpu.Y + cs / 2), new Point(ramArea.X, cpu.Y + cs / 2), Math.Min(16, mem.PopulatedChannels * 8), "ram", false);

        // ---------------------------------------------------------------- Laufwerke (rechts) und Chipsatz
        var chipset = new Rect(board.Right - board.Width * 0.24, board.Bottom - board.Height * 0.22, board.Width * 0.14, board.Height * 0.14);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x24, 0x28, 0x30)), new Pen(B(0x60, Viz.Dk(0x90, 0x98, 0xA8)), 1), chipset, 4, 4);
        Label(dc, "Chipsatz", new Point(chipset.X + chipset.Width / 2, chipset.Y + chipset.Height / 2 - 7), 10, Viz.VSub);
        Lanes(dc, new Point(cpu.X + cs * 0.8, cpu.Bottom), new Point(cpu.X + cs * 0.8, chipset.Y + chipset.Height / 2), 4, "", true);
        Lanes(dc, new Point(cpu.X + cs * 0.8, chipset.Y + chipset.Height / 2), new Point(chipset.X, chipset.Y + chipset.Height / 2), 4, "", false);
        var disks = _disks.Where(d => d.Type != DiskTopology.Kind.Unknown).GroupBy(d => d.Model + d.Type).Select(g => g.First()).Take(5).ToList();
        double dx = board.Right - board.Width * 0.26, dw = board.Width * 0.24, dh = Math.Min(42, (chipset.Y - board.Y - 30) / Math.Max(1, disks.Count) - 10);
        for (int i = 0; i < disks.Count; i++)
        {
            var d = disks[i];
            var r = new Rect(dx, board.Y + 18 + i * (dh + 10), dw, dh);
            Part(dc, r, "disk", 4);
            string kind = d.Type switch
            {
                DiskTopology.Kind.Nvme => d.PcieLanes > 0 ? $"NVMe · PCIe {d.PcieGen}.0 × {d.PcieLanes}" : "NVMe",
                DiskTopology.Kind.SataSsd => "SATA-SSD", DiskTopology.Kind.Hdd => $"Festplatte · SATA · {d.Rpm} U/min",
                DiskTopology.Kind.Pool => "Speicherplatz: " + string.Join(", ", d.PoolMembers), _ => d.KindName,
            };
            Label(dc, $"{d.Letter}:  {(d.Type == DiskTopology.Kind.Pool ? "Speicherplatz" : d.Model)}", new Point(r.X + 8, r.Y + 3), 10.5, Viz.VText, false, r.Width - 12, true);
            Label(dc, kind, new Point(r.X + 8, r.Y + 3 + 15), 9.5, Viz.Muted, false, r.Width - 12, true);
            // NVMe hängt am Prozessor oder Chipsatz (das meldet Windows nicht), SATA immer am Chipsatz
            bool sata = d.Type is DiskTopology.Kind.Hdd or DiskTopology.Kind.SataSsd;
            Lanes(dc, new Point(r.X, r.Y + r.Height / 2), new Point(sata ? chipset.X + chipset.Width / 2 : ramArea.Right + 6, sata ? chipset.Y : r.Y + r.Height / 2),
                  d.Type == DiskTopology.Kind.Nvme ? Math.Max(1, d.PcieLanes) : 1, "disk", false);
        }

        // ---------------------------------------------------------------- Grafikkarte (PCIe-×16-Steckplatz unter dem Prozessor)
        double gy = cpu.Bottom + board.Height * 0.26;
        var slot = new Rect(board.X + board.Width * 0.08, gy, board.Width * 0.62, 10);
        dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0x14, 0x16, 0x1C)), new Pen(B(0x60, Viz.Dk(0x90, 0x98, 0xA8)), 1), slot);
        var g0 = _gpus.FirstOrDefault();
        var card = new Rect(slot.X, gy - board.Height * 0.16, slot.Width, board.Height * 0.16 - 4);
        Part(dc, card, "gpu", 4);
        if (g0 != null)
        {
            // zwei Lüfter: drehen sich während des Grafiktests schnell, sonst langsam
            bool gpuActive = Part(Current) == "gpu" && Current != "";
            double fr = Math.Min(card.Height * 0.42, 26);
            for (int k = 0; k < 2; k++)
            {
                var fc = new Point(card.X + card.Width * (0.27 + 0.46 * k), card.Y + card.Height * 0.58);
                dc.DrawEllipse(new SolidColorBrush(Viz.Dk(0x14, 0x16, 0x1C)), new Pen(B(0x60, Viz.Dk(0x90, 0x98, 0xA8)), 1), fc, fr, fr);
                double ang = tt * (gpuActive ? 14 : 1.2) * (k == 0 ? 1 : -1);
                for (int bl = 0; bl < 9; bl++)
                {
                    double a0 = ang + bl * Math.PI * 2 / 9;
                    var bg = new StreamGeometry();
                    using (var ctx = bg.Open())
                    {
                        ctx.BeginFigure(new Point(fc.X + fr * 0.2 * Math.Cos(a0), fc.Y + fr * 0.2 * Math.Sin(a0)), true, true);
                        ctx.QuadraticBezierTo(new Point(fc.X + fr * 0.7 * Math.Cos(a0 + 0.25), fc.Y + fr * 0.7 * Math.Sin(a0 + 0.25)),
                                              new Point(fc.X + fr * 0.92 * Math.Cos(a0 + 0.55), fc.Y + fr * 0.92 * Math.Sin(a0 + 0.55)), true, false);
                        ctx.LineTo(new Point(fc.X + fr * 0.92 * Math.Cos(a0 + 0.85), fc.Y + fr * 0.92 * Math.Sin(a0 + 0.85)), true, false);
                    }
                    bg.Freeze();
                    dc.DrawGeometry(B(0x90, Viz.Dk(0x50, 0x56, 0x62)), null, bg);
                }
                dc.DrawEllipse(new SolidColorBrush(Viz.Dk(0x30, 0x34, 0x3C)), null, fc, fr * 0.22, fr * 0.22);
            }
            Label(dc, g0.Name, new Point(card.X + card.Width / 2, card.Y + 4), 11, Viz.VText, true, card.Width - 10);
            string link = g0.Lanes > 0 ? $"PCIe {g0.Gen}.0 × {g0.Lanes}" + (g0.MaxLanes > 0 && (g0.MaxLanes != g0.Lanes || g0.MaxGen != g0.Gen) ? $" (Karte kann {g0.MaxGen}.0 × {g0.MaxLanes})" : "") + " · Steckplatz × 16" : "PCIe";
            Label(dc, link, new Point(card.X + card.Width / 2, slot.Bottom + 3), 10.5, Viz.VSub, true, card.Width);
            Lanes(dc, new Point(cpu.X + cs / 2, cpu.Bottom + 18), new Point(cpu.X + cs / 2, card.Y), Math.Max(1, g0.Lanes), "gpu", true);
        }
        else Label(dc, "keine Grafikkarte erkannt", new Point(card.X + card.Width / 2, card.Y + 6), 11, Viz.Muted);

        // ---------------------------------------------------------------- Windows
        var os = new Rect(board.X + 14, board.Bottom - 46, board.Width * 0.2, 32);
        Part(dc, os, "os", 4);
        Label(dc, "Windows-Einstellungen", new Point(os.X + os.Width / 2, os.Y + 8), 10.5, Viz.VSub, true, os.Width - 6);
    }
}
