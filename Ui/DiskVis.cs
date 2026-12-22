using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using PrimSieb.Core;

namespace PrimSieb.Ui;

/// <summary>
/// Der echte Datenträger hinter dem gewählten Laufwerk (<see cref="DiskTopology"/>):
///  • links die Warteschlange des Rechners – je gleichzeitiger Anfrage ein Platz, der bei jeder erledigten Anfrage aufblitzt,
///  • in der Mitte die echte Anbindung: bei NVMe die PCIe-Lanes (Generation und Zahl, wie sie gerade laufen), bei SATA
///    die eine serielle Leitung; Pakete laufen beim Lesen zum Rechner, beim Schreiben zum Laufwerk – lang bei 1-MiB-Blöcken,
///    winzig bei 4 KiB,
///  • rechts das Laufwerk: SSD mit Controller, (DRAM) und NAND-Bausteinen an ihren Kanälen; Festplatte mit drehender
///    Scheibe und Schreib-/Lesekopf, der bei Zufallszugriffen springt; Speicherplatz mit seinen gebündelten Laufwerken.
/// </summary>
public sealed class DiskVis : FrameworkElement
{
    public bool Running, Writing, RandomIo;
    public double MBps, Iops;
    public int Queue, BlockKiB = 1024;
    public string Phase = "", Summary = "";
    public long[] SlotOps = Array.Empty<long>();
    public DiskTopology Topo;

    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Random _r = new(5);
    readonly List<(double t, int lane, bool toHost)> _packets = new();
    readonly double[] _slotGlow = new double[64];
    readonly long[] _slotPrev = new long[64];
    readonly double[] _dieGlow = new double[64];
    double _last = -1, _spin, _head = 0.3, _headTarget = 0.3, _seekAcc, _dieAcc;

    Color Col => !Running ? Viz.Dk(0x70, 0x78, 0x88) : Writing ? Viz.Dk(0xFF, 0xA8, 0x40) : Viz.Dk(0x5C, 0xD0, 0xFF);
    int Lanes => Topo == null ? 1 : Topo.Type == DiskTopology.Kind.Nvme ? Math.Max(1, Topo.PcieLanes) : 1;
    double Util => Topo != null && Topo.LinkMBps > 0 ? Math.Clamp(MBps / Topo.LinkMBps, 0, 1) : 0;

    public void Tick()
    {
        double t = _clock.Elapsed.TotalSeconds;
        double dt = _last < 0 ? 0 : Math.Min(0.1, t - _last);
        _last = t;
        // Warteschlange: jeder Platz blitzt bei erledigten Anfragen auf
        for (int i = 0; i < 64; i++)
        {
            long v = SlotOps.Length > i * 16 ? Interlocked.Read(ref SlotOps[i * 16]) : 0;
            if (v != _slotPrev[i]) { _slotGlow[i] = Math.Min(1, _slotGlow[i] + 0.25 + 0.02 * (v - _slotPrev[i])); _slotPrev[i] = v; }
            _slotGlow[i] = Math.Max(0, _slotGlow[i] - dt * 4);
        }
        // Pakete auf der Anbindung: Anzahl nach Durchsatz, Richtung nach Lesen/Schreiben
        int want = Running ? (int)Math.Clamp(RandomIo ? 6 + Iops / 400 : 4 + MBps / 120, 3, 140) : 0;
        while (_packets.Count < want) _packets.Add((_r.NextDouble(), _r.Next(Lanes), !Writing));
        while (_packets.Count > want) _packets.RemoveAt(_packets.Count - 1);
        double v2 = 0.35 + 1.2 * Util;
        for (int i = 0; i < _packets.Count; i++)
        {
            var p = _packets[i];
            p.t += v2 * dt;
            _packets[i] = p.t >= 1 ? (p.t - 1, _r.Next(Lanes), !Writing) : p;
        }
        // NAND: bei Zufallszugriffen einzelne Chips (Rate ∝ IOPS), bei sequenziell alle gleichmäßig
        int dies = Math.Min(64, (Topo?.NandPackages ?? 2) * 4);
        if (Running && RandomIo)
        {
            _dieAcc += Iops * dt / 200;
            while (_dieAcc >= 1) { _dieAcc -= 1; _dieGlow[_r.Next(dies)] = 1; }
        }
        for (int i = 0; i < 64; i++) _dieGlow[i] = Math.Max(Running && !RandomIo ? Util * 0.8 : 0, _dieGlow[i] - dt * 3);
        // Festplatte: Drehzahl (stark verlangsamt), Kopf wandert (sequenziell) oder springt (zufällig, so oft wie IOPS)
        if (Topo?.Type == DiskTopology.Kind.Hdd)
        {
            _spin += dt * (Running ? 3.0 : 0.6);
            if (Running && RandomIo)
            {
                _seekAcc += Iops * dt;
                if (_seekAcc >= 1) { _seekAcc = 0; _headTarget = 0.1 + 0.85 * _r.NextDouble(); }
            }
            else if (Running) _headTarget = Math.Min(0.95, _headTarget + dt * 0.01 * MBps / 100);
            _head += (_headTarget - _head) * Math.Min(1, dt * 18);
        }
        InvalidateVisual();
    }

    static SolidColorBrush B(byte a, Color c) => new(Color.FromArgb(a, c.R, c.G, c.B));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 200 || h < 160) return;
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(8, 10, 15)), null, new Rect(0, 0, w, h), 8, 8);
        var topo = Topo ?? new DiskTopology();
        var col = Col;
        double u = Running ? Util : 0;
        var grid = new Pen(B(0x0E, Viz.Dk(0x60, 0xB0, 0x90)), 1);
        for (double x = 12; x < w; x += 24) dc.DrawLine(grid, new Point(x, 30), new Point(x, h - 10));
        for (double y = 30; y < h - 10; y += 24) dc.DrawLine(grid, new Point(10, y), new Point(w - 10, y));
        double top = 52, areaH = Math.Clamp(h * 0.5, 160, 320);

        // ---------------------------------------------------------------- Rechner: Warteschlange
        var host = new Rect(w * 0.04, top, w * 0.2, areaH);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x20, 0x24, 0x2E)), new Pen(B(0x50, col), 1.2), host, 6, 6);
        var ht = Viz.Text(this, "Rechner", 12, Viz.VSub, true);
        dc.DrawText(ht, new Point(host.X + (host.Width - ht.Width) / 2, host.Y + 8));
        int q = Math.Clamp(Running ? Queue : 0, 0, 64);
        int shown = q > 0 ? q : 8;                                       // in Ruhe: ein paar leere Plätze andeuten
        int qc = (int)Math.Ceiling(Math.Sqrt(shown * 1.0)), qr = (shown + qc - 1) / qc;
        var qa = new Rect(host.X + 12, host.Y + 34, host.Width - 24, host.Height - 64);
        double cs = Math.Min(qa.Width / qc, qa.Height / Math.Max(qr, 1));
        for (int i = 0; i < shown; i++)
        {
            var r = new Rect(qa.X + (i % qc) * cs + 1.5, qa.Y + (i / qc) * cs + 1.5, cs - 3, cs - 3);
            dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x30, 0x35, 0x40)), null, r, 2, 2);
            if (i < q && _slotGlow[i] > 0) dc.DrawRoundedRectangle(B((byte)(40 + 210 * _slotGlow[i]), col), null, r, 2, 2);
        }
        var qt = Viz.Text(this, Running ? $"Warteschlange: {q} {(q == 1 ? "Anfrage" : "Anfragen")} gleichzeitig" : "Warteschlange", 10.5, Viz.Muted);
        qt.MaxTextWidth = host.Width - 8;
        dc.DrawText(qt, new Point(host.X + 6, host.Bottom - qt.Height - 6));

        // ---------------------------------------------------------------- Laufwerk
        var drive = new Rect(w * 0.60, top, w * 0.36, areaH);
        switch (topo.Type)
        {
            case DiskTopology.Kind.Hdd: DrawHdd(dc, drive, col, topo); break;
            case DiskTopology.Kind.Pool: DrawPool(dc, drive, col, topo, u); break;
            default: DrawSsd(dc, drive, col, topo, u); break;
        }

        // ---------------------------------------------------------------- Anbindung
        int lanes = Lanes;
        double bx0 = host.Right, bx1 = drive.X;
        double band = Math.Min(areaH * 0.7, lanes * 22);
        for (int l = 0; l < lanes; l++)
        {
            double y = top + areaH / 2 + (lanes == 1 ? 0 : (l / (lanes - 1.0) - 0.5) * band);
            // je Lane ein Leitungspaar: Senden und Empfangen (Differenzsignale)
            var pen = new Pen(B((byte)(0x40 + 0x90 * u), Viz.Dk(0xC8, 0xA0, 0x40)), 1.1);
            dc.DrawLine(pen, new Point(bx0, y - 3), new Point(bx1, y - 3));
            dc.DrawLine(pen, new Point(bx0, y + 3), new Point(bx1, y + 3));
        }
        foreach (var (pt, lane, toHost) in _packets)
        {
            double y = top + areaH / 2 + (lanes == 1 ? 0 : (lane / (lanes - 1.0) - 0.5) * band) + (toHost ? 3 : -3);
            double x = toHost ? bx1 - (bx1 - bx0) * pt : bx0 + (bx1 - bx0) * pt;
            double len = RandomIo ? 3 : 18;                               // 4 KiB winzig, 1 MiB lang
            for (int tr = 3; tr >= 1; tr--)                               // Leuchtspur
            {
                double bx = x + (toHost ? 1 : -1) * tr * (len * 0.6 + 4);
                if (bx < bx0 || bx > bx1) continue;
                dc.DrawRoundedRectangle(B((byte)(0x48 / tr), col), null, new Rect(bx - len / 2, y - 1.5, len, 3), 1.5, 1.5);
            }
            dc.DrawRoundedRectangle(B(0x50, col), null, new Rect(x - len / 2 - 2, y - 3.5, len + 4, 7), 3, 3);
            dc.DrawRoundedRectangle(new SolidColorBrush(col), null, new Rect(x - len / 2, y - 1.5, len, 3), 1.5, 1.5);
        }
        string link = topo.Type switch
        {
            DiskTopology.Kind.Nvme => $"PCIe {topo.PcieGen}.0 × {topo.PcieLanes}" + (topo.PcieMaxGen > 0 && (topo.PcieMaxGen != topo.PcieGen || topo.PcieMaxLanes != topo.PcieLanes) ? $" (möglich {topo.PcieMaxGen}.0 × {topo.PcieMaxLanes})" : "") + $" · {Fmt.F(topo.LinkMBps / 1000, 1)} GB/s",
            DiskTopology.Kind.SataSsd or DiskTopology.Kind.Hdd => "SATA III · 1 Leitung · 6 Gbit/s (600 MB/s)",
            DiskTopology.Kind.Usb => "USB",
            DiskTopology.Kind.Pool => "Speicherplatz (Windows bündelt mehrere Laufwerke)",
            _ => "",
        };
        var lt = Viz.Text(this, link, 11, Viz.VSub);
        dc.DrawText(lt, new Point((bx0 + bx1) / 2 - lt.Width / 2, top + areaH / 2 - band / 2 - lt.Height - 8));

        // ---------------------------------------------------------------- Messwert
        string big = !Running ? (Summary != "" ? Summary : "bereit")
                   : RandomIo ? $"{Fmt.N((long)Iops)} IOPS" : $"{Fmt.F(MBps, 0)} MB/s";
        var bt = Viz.Text(this, big, 28, Viz.VText, true);
        double my = top + areaH + 18;
        dc.DrawText(bt, new Point(w / 2 - bt.Width / 2, my));
        double below = my + bt.Height + 2;
        string sub = Running ? $"{Phase}  ·  {Fmt.F(MBps, RandomIo ? 1 : 0)} MB/s" + (topo.LinkMBps > 0 ? $" von {Fmt.F(topo.LinkMBps, 0)} MB/s Anbindung ({u * 100:0} %)" : "") : "";
        if (sub != "")
        {
            var st = Viz.Text(this, sub, 12.5, Viz.VSub);
            dc.DrawText(st, new Point(w / 2 - st.Width / 2, below));
            below += st.Height + 4;
        }
        string info = topo.Type == DiskTopology.Kind.Pool
            ? $"Laufwerk {topo.Letter}: · Windows-Speicherplatz aus {(topo.PoolMembers.Count > 0 ? string.Join(", ", topo.PoolMembers) : "unbekannten Laufwerken")}"
            : $"Laufwerk {topo.Letter}: · {topo.Model} · {topo.KindName} · {topo.Bytes / 1e12:0.00} TB"
              + (topo.Type == DiskTopology.Kind.Hdd ? $" · {topo.Rpm} U/min" : "")
              + (topo.Type is DiskTopology.Kind.Nvme or DiskTopology.Kind.SataSsd ? $" · {topo.NandChannels} NAND-Kanäle, {topo.NandPackages} Speicherbausteine{(topo.HasDram ? ", DRAM-Cache" : ", ohne DRAM (nutzt Arbeitsspeicher)")}{(topo.NandKnown ? "" : " (geschätzt)")}" : "");
        var it = Viz.Text(this, info, 11, Viz.Muted);
        it.MaxTextWidth = w - 32;
        dc.DrawText(it, new Point(16, below));

        var title = Viz.Text(this, "Dein Laufwerk, wie Windows es meldet – Warteschlange = gleichzeitige Anfragen · Leitungen = echte Anbindung · Pakete = Lesen (blau, zum Rechner) / Schreiben (orange)", 11.5, Viz.Muted);
        title.MaxTextWidth = w - 24;
        dc.DrawText(title, new Point(12, 8));
    }

    void DrawSsd(DrawingContext dc, Rect r, Color col, DiskTopology topo, double u)
    {
        // M.2-Platine (bzw. 2,5"-Gehäuse) mit Controller, optional DRAM, NAND-Bausteine an ihren Kanälen
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x10, 0x30, 0x26)), new Pen(B(0x50, col), 1), r, 5, 5);
        if (topo.Type == DiskTopology.Kind.Nvme)
            for (double y = r.Y + 10; y < r.Bottom - 10; y += 5)              // Kontakte des M.2-Steckers links
                dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0xB8, 0x92, 0x38)), null, new Rect(r.X + 2, y, 6, 3));
        var ctrl = new Rect(r.X + 16, r.Y + r.Height / 2 - 26, 52, 52);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x24, 0x28, 0x30)), new Pen(B((byte)(0x50 + 0xA0 * u), col), 1.2), ctrl, 4, 4);
        var ct = Viz.Text(this, "Controller", 9.5, Viz.VSub);
        dc.DrawText(ct, new Point(ctrl.X + (ctrl.Width - ct.Width) / 2, ctrl.Bottom + 3));
        if (Running) dc.DrawRoundedRectangle(B((byte)(30 + 120 * u), col), null, ctrl, 4, 4);
        if (topo.HasDram)
        {
            var dr = new Rect(ctrl.X, r.Y + 10, 52, 22);
            dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0x18, 0x1A, 0x20)), null, dr);
            dc.DrawText(Viz.Text(this, "DRAM", 9.5, Viz.Muted), new Point(dr.X + 10, dr.Y + 4));
        }
        int pk = Math.Max(1, topo.NandPackages), ch = Math.Max(1, topo.NandChannels);
        double nx = ctrl.Right + 26, nw = r.Right - nx - 10;
        int cols = pk <= 2 ? pk : (pk + 1) / 2, rows = (pk + cols - 1) / cols;
        double pw = nw / cols - 8, ph = Math.Min((r.Height - 20) / rows - 10, pw * 1.2);
        // Kanäle: Leitungen vom Controller zu den Bausteinen (je Kanal eine)
        var chPen = new Pen(B((byte)(0x30 + 0xA0 * u), Viz.Dk(0xC8, 0xA0, 0x40)), 1);
        for (int c = 0; c < ch; c++)
        {
            int target = c % pk;
            double tx = nx + (target % cols) * (pw + 8), ty = r.Y + 10 + (target / cols) * (ph + 10) + ph * (0.2 + 0.6 * (c / pk) / Math.Max(1.0, ch / (double)pk));
            double sy = ctrl.Y + 6 + (ctrl.Height - 12) * c / Math.Max(1, ch - 1);
            dc.DrawLine(chPen, new Point(ctrl.Right, sy), new Point(tx, ty));
        }
        for (int i = 0; i < pk; i++)
        {
            var p = new Rect(nx + (i % cols) * (pw + 8), r.Y + 10 + (i / cols) * (ph + 10), pw, ph);
            dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0x16, 0x18, 0x1E)), null, p);
            // je Baustein 4 Speicherchips (Dies) übereinander gestapelt – sichtbar als 2 × 2 Felder
            for (int d = 0; d < 4; d++)
            {
                var dr = new Rect(p.X + 4 + (d % 2) * (p.Width / 2 - 2), p.Y + 4 + (d / 2) * (p.Height / 2 - 2), p.Width / 2 - 6, p.Height / 2 - 6);
                double a = _dieGlow[(i * 4 + d) % 64];
                dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0x22, 0x25, 0x2C)), null, dr);
                if (a > 0.02) dc.DrawRectangle(B((byte)(30 + 210 * a), col), null, dr);
            }
            var nt = Viz.Text(this, "NAND", 9, Viz.Muted);
            if (nt.Width < p.Width) dc.DrawText(nt, new Point(p.X + (p.Width - nt.Width) / 2, p.Bottom - nt.Height - 1));
        }
    }

    void DrawHdd(DrawingContext dc, Rect r, Color col, DiskTopology topo)
    {
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x2A, 0x2E, 0x36)), new Pen(B(0x50, col), 1), r, 8, 8);
        double rad = Math.Min(r.Width, r.Height) * 0.42;
        var c = new Point(r.X + r.Width * 0.40, r.Y + r.Height / 2);
        // Scheibe mit Spuren; ein heller Sektor dreht sich (Drehzahl stark verlangsamt)
        dc.DrawEllipse(new RadialGradientBrush(Viz.Dk(0xB8, 0xC0, 0xCC), Viz.Dk(0x58, 0x60, 0x6C)), null, c, rad, rad);
        for (int k = 1; k <= 6; k++) dc.DrawEllipse(null, new Pen(B(0x30, Colors.Black), 0.6), c, rad * (0.3 + 0.115 * k), rad * (0.3 + 0.115 * k));
        double ang = _spin;
        var sec = new StreamGeometry();
        using (var g = sec.Open())
        {
            double a0 = ang, a1 = ang + 0.5;
            g.BeginFigure(new Point(c.X + rad * 0.28 * Math.Cos(a0), c.Y + rad * 0.28 * Math.Sin(a0)), true, true);
            g.LineTo(new Point(c.X + rad * Math.Cos(a0), c.Y + rad * Math.Sin(a0)), false, false);
            g.ArcTo(new Point(c.X + rad * Math.Cos(a1), c.Y + rad * Math.Sin(a1)), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
            g.LineTo(new Point(c.X + rad * 0.28 * Math.Cos(a1), c.Y + rad * 0.28 * Math.Sin(a1)), false, false);
        }
        sec.Freeze();
        dc.DrawGeometry(B(0x30, Viz.Dk(255, 255, 255)), null, sec);
        dc.DrawEllipse(new SolidColorBrush(Viz.Dk(0x30, 0x34, 0x3C)), null, c, rad * 0.22, rad * 0.22);
        // Kopfarm: dreht um eine Achse rechts unten; Spurradius = _head
        var pivot = new Point(r.Right - r.Width * 0.12, r.Bottom - r.Height * 0.14);
        double trackR = rad * (0.32 + 0.66 * _head);
        // Kopf liegt auf dem Spurkreis, auf der Seite zur Achse
        double dirA = Math.Atan2(pivot.Y - c.Y, pivot.X - c.X) - 0.55;
        var headP = new Point(c.X + trackR * Math.Cos(dirA), c.Y + trackR * Math.Sin(dirA));
        dc.DrawLine(new Pen(new SolidColorBrush(Viz.Dk(0x9C, 0xA4, 0xB0)), 5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, pivot, headP);
        dc.DrawEllipse(new SolidColorBrush(Viz.Dk(0x50, 0x56, 0x60)), null, pivot, 10, 10);
        dc.DrawEllipse(new SolidColorBrush(Running ? col : Viz.Dk(0x80, 0x88, 0x98)), null, headP, 4.5, 4.5);
        if (Running) dc.DrawEllipse(B(0x50, col), null, headP, 11, 11);
        var rt = Viz.Text(this, $"{topo.Rpm} U/min (hier verlangsamt)", 9.5, Viz.Muted);
        dc.DrawText(rt, new Point(r.X + 6, r.Bottom - rt.Height - 4));
    }

    void DrawPool(DrawingContext dc, Rect r, Color col, DiskTopology topo, double u)
    {
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x18, 0x1C, 0x26)), new Pen(B(0x50, col), 1), r, 8, 8);
        var names = topo.PoolMembers.Count > 0 ? topo.PoolMembers : new List<string> { "Laufwerk" };
        double rh = Math.Min(50, (r.Height - 20) / names.Count - 8);
        for (int i = 0; i < names.Count; i++)
        {
            var d = new Rect(r.X + 12, r.Y + 12 + i * (rh + 8), r.Width - 24, rh);
            dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x10, 0x30, 0x26)), null, d, 4, 4);
            if (Running) dc.DrawRoundedRectangle(B((byte)(30 + 160 * u * (0.6 + 0.4 * Math.Abs(Math.Sin(_last * 7 + i)))), col), null, d, 4, 4);
            var nt = Viz.Text(this, names[i], 11, Viz.VSub);
            dc.DrawText(nt, new Point(d.X + 8, d.Y + (d.Height - nt.Height) / 2));
        }
    }
}
