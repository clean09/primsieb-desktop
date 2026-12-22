using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using PrimSieb.Core;

namespace PrimSieb.Ui;

/// <summary>
/// Der echte Arbeitsspeicher dieses Rechners (Aufbau aus dem BIOS, siehe <see cref="MemTopology"/>):
///  • Prozessor mit seinen echten Kernen (je zwei Threads bei SMT) – jede Kachel leuchtet so hell, wie viele Bytes ihr
///    Mess-Thread gerade bewegt (die Bandbreiten-Threads sind fest an je einen logischen Prozessor gebunden).
///  • Speicher-Controller mit einem Anschluss je Kanal, je Kanal 64 Datenleitungen (DDR5: zwei 32-Bit-Teilkanäle).
///  • Alle Steckplätze, belegt oder frei; jeder Riegel liegend mit seinen Speicherchips (obere Reihe = Rang 1, untere = Rang 2).
///  • Pakete, Leitungen und Chips leuchten nach der gemessenen Bandbreite im Verhältnis zur theoretischen Spitze; die
///    Adressen sind über alle Kanäle und Chips verschränkt (Interleaving), deshalb sind sie gleichmäßig beteiligt.
///  • Latenz: ein einzelner Zugriff läuft hin und zurück – jedes Mal an eine andere, zufällige Stelle.
///  • Dichte-Test: das Zellenfeld der 64-MiB-Blöcke (grau leer, bernstein beschrieben, türkis geprüft, rot Fehler).
/// </summary>
public sealed class MemoryVis : FrameworkElement
{
    public bool Running;
    public RamBench.Stage Stage;
    public double GBps, LatencyNs;
    public byte[] Blocks = Array.Empty<byte>();
    public long[] ThreadBytes = Array.Empty<long>();
    public long Errors, Passes, DensityBytes;
    public string Phase = "";
    /// <summary>Anzeige nach dem Lauf (statt des Momentanwerts).</summary>
    public string Summary = "";

    readonly MemTopology _topo = MemTopology.Get();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Random _r = new(7);
    readonly List<(double t, double speed, int ch, int sub, bool toCpu)> _packets = new();
    double[] _rate = Array.Empty<double>(), _target = Array.Empty<double>(), _prevBytes = Array.Empty<double>();
    double _last = -1, _ping, _scope, _glitch, _total, _rateT;
    int _pingCh, _pingSub, _pingChip;
    long _lastErrors;

    Color StageColor => Stage switch
    {
        RamBench.Stage.Read => Viz.Dk(0x5C, 0xD0, 0xFF),
        RamBench.Stage.Write => Viz.Dk(0xFF, 0xA8, 0x40),
        RamBench.Stage.Copy => Viz.Dk(0xB8, 0x8C, 0xFF),
        RamBench.Stage.Latency => Viz.Dk(0xE8, 0xF0, 0xFF),
        RamBench.Stage.Density => Viz.Dk(0x4C, 0xE0, 0xB0),
        _ => Viz.Dk(0x70, 0x78, 0x88),
    };

    double Shown => Stage is RamBench.Stage.Read or RamBench.Stage.Write or RamBench.Stage.Copy ? GBps : _total;
    double Util => _topo.PeakGBps > 0 ? Math.Clamp(Shown / _topo.PeakGBps, 0, 1) : 0;

    public void Tick()
    {
        double t = _clock.Elapsed.TotalSeconds;
        double dt = _last < 0 ? 0 : Math.Min(0.1, t - _last);
        _last = t;
        // echte Aktivität je Thread aus den Byte-Zählern des Tests (alle ~0,15 s neu, weich nachgeführt)
        int nT = Math.Max(1, ThreadBytes.Length / 16);
        if (_rate.Length != nT) { _rate = new double[nT]; _target = new double[nT]; _prevBytes = new double[nT]; _rateT = t; }
        if (t - _rateT >= 0.15)
        {
            double span = t - _rateT; _rateT = t;
            for (int i = 0; i < nT; i++)
            {
                double b = ThreadBytes.Length > i * 16 ? Interlocked.Read(ref ThreadBytes[i * 16]) : 0;
                double r = Math.Max(0, b - _prevBytes[i]) / span / 1e9;
                _prevBytes[i] = b;
                _target[i] = Running ? r : 0;
            }
        }
        // jedes Bild weich zum Messwert gleiten (keine Sprünge im 0,15-s-Takt)
        double sum = 0, ease = Math.Min(1, dt * 6);
        for (int i = 0; i < nT; i++) { _rate[i] += (_target[i] - _rate[i]) * ease; sum += _rate[i]; }
        _total = sum;
        bool flow = Running && Stage is RamBench.Stage.Read or RamBench.Stage.Write or RamBench.Stage.Copy or RamBench.Stage.Density;
        int nCh = Math.Max(1, _topo.PopulatedChannels), nSub = _topo.Ddr5 ? 2 : 1;
        int want = flow ? (int)Math.Clamp(6 + Shown * 1.6, 6, 180) : 0;
        while (_packets.Count < want) _packets.Add(NewPacket(nCh, nSub, _r.NextDouble()));
        while (_packets.Count > want) _packets.RemoveAt(_packets.Count - 1);
        double v = 0.35 + 1.3 * Util;
        for (int i = 0; i < _packets.Count; i++)
        {
            var p = _packets[i];
            p.t += v * p.speed * dt;
            _packets[i] = p.t >= 1 ? NewPacket(nCh, nSub, p.t - 1) : p;
        }
        if (Running && Stage == RamBench.Stage.Latency)
        {
            double before = _ping;
            _ping = (_ping + dt * 0.7) % 1.0;
            if (_ping < before)                                      // neuer Zugriff: zufällige Adresse → anderer Kanal/Chip
            {
                _pingCh = _r.Next(nCh); _pingSub = _r.Next(nSub); _pingChip = _r.Next(16);
            }
            _scope += dt * 60;
        }
        if (Errors > _lastErrors) { _glitch = 1; _lastErrors = Errors; }
        if (!Running && Errors == 0) _lastErrors = 0;
        _glitch = Math.Max(0, _glitch - dt * 0.8);
        InvalidateVisual();
    }

    (double, double, int, int, bool) NewPacket(int nCh, int nSub, double t)
    {
        bool toCpu = Stage == RamBench.Stage.Read || ((Stage == RamBench.Stage.Copy || Stage == RamBench.Stage.Density) && _r.NextDouble() < 0.5);
        return (t, 0.75 + 0.5 * _r.NextDouble(), _r.Next(nCh), _r.Next(nSub), toCpu);
    }

    static SolidColorBrush B(byte a, Color c) => new(Color.FromArgb(a, c.R, c.G, c.B));
    static Color Lerp(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 200 || h < 160) return;
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(8, 10, 15)), null, new Rect(0, 0, w, h), 8, 8);
        double shake = _glitch > 0 ? Math.Sin(_last * 90) * 4 * _glitch : 0;
        var col = StageColor;
        var topo = _topo;
        bool density = Blocks.Length > 0 && (Stage == RamBench.Stage.Density || !Running);
        double u = Running ? Util : 0;
        int nSub = topo.Ddr5 ? 2 : 1;

        // Platine
        var grid = new Pen(B(0x0E, Viz.Dk(0x60, 0xB0, 0x90)), 1);
        for (double x = 12; x < w; x += 24) dc.DrawLine(grid, new Point(x, 30), new Point(x, h - 10));
        for (double y = 30; y < h - 10; y += 24) dc.DrawLine(grid, new Point(10, y), new Point(w - 10, y));

        double top = 50, areaH = Math.Clamp(h * 0.46, 150, 300);
        // ---------------------------------------------------------------- Prozessor
        var cpu = new Rect(w * 0.04 + shake, top, w * 0.22, areaH);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x20, 0x24, 0x2E)), new Pen(B(0x50, col), 1.2), cpu, 6, 6);
        var die = new Rect(cpu.X + 10, cpu.Y + 10, cpu.Width - 20, cpu.Height * 0.66 - 10);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x2C, 0x30, 0x3A)), null, die, 3, 3);
        int cores = Math.Max(1, topo.Cores), smt = Math.Max(1, topo.Threads / cores);
        int cc = (int)Math.Ceiling(Math.Sqrt(cores * die.Width / die.Height)), cr = (cores + cc - 1) / cc;
        double tw = die.Width / cc, th = die.Height / cr;
        double maxRate = Math.Max(0.5, _rate.Length > 0 ? _rate.Max() : 0);
        for (int c = 0; c < cores; c++)
        {
            var tile = new Rect(die.X + (c % cc) * tw + 2, die.Y + (c / cc) * th + 2, tw - 4, th - 4);
            dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x36, 0x3B, 0x47)), null, tile, 2, 2);
            for (int s = 0; s < smt; s++)
            {
                int ti = c * smt + s;                                   // Windows nummeriert SMT-Geschwister nebeneinander
                double a = ti < _rate.Length ? Math.Clamp(_rate[ti] / maxRate, 0, 1) : 0;
                var lt = new Rect(tile.X + 3 + s * (tile.Width - 6) / smt, tile.Y + 3, (tile.Width - 6) / smt - 2, tile.Height - 6);
                dc.DrawRoundedRectangle(B((byte)(25 + 200 * a), Lerp(Viz.Dk(0x50, 0x58, 0x68), col, a)), null, lt, 2, 2);
            }
        }
        var cn = Viz.Text(this, $"{cores} Kerne · {topo.Threads} Threads", 11, Viz.Muted);
        dc.DrawText(cn, new Point(cpu.X + (cpu.Width - cn.Width) / 2, cpu.Bottom + 4));
        // Speicher-Controller mit einem Anschluss je Kanal
        var imc = new Rect(cpu.X + 10, die.Bottom + 8, cpu.Width - 20, cpu.Bottom - die.Bottom - 18);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x26, 0x30, 0x34)), new Pen(B((byte)(0x40 + 0xA0 * u), col), 1), imc, 3, 3);
        var it = Viz.Text(this, "Speicher-Controller", 10.5, Viz.VSub);
        if (it.Width < imc.Width - 4) dc.DrawText(it, new Point(imc.X + (imc.Width - it.Width) / 2, imc.Y + 3));

        // ---------------------------------------------------------------- Steckplätze (liegend, je Kanal eine Gruppe)
        int nCh = Math.Max(1, topo.Channels);
        int perCh = Math.Max(1, (int)Math.Ceiling(topo.Slots / (double)nCh));
        double sx0 = w * 0.62, sx1 = w - 16;
        double groupGap = 18, slotGap = 6;
        double slotH = Math.Min(44, (areaH - (nCh - 1) * groupGap - nCh * (perCh - 1) * slotGap) / (nCh * perCh));
        double usedH = nCh * perCh * slotH + nCh * (perCh - 1) * slotGap + (nCh - 1) * groupGap;
        double sy = top + (areaH - usedH) / 2;
        var chActive = new bool[nCh];
        var chY = new double[nCh];                                   // Mitte der Gruppe (Ziel der Leitungen)
        var chX = new double[nCh];
        for (int ch = 0; ch < nCh; ch++)
        {
            string name = ch < topo.ChannelNames.Count ? topo.ChannelNames[ch] : ((char)('A' + ch)).ToString();
            var mods = topo.Modules.Where(m => m.Channel == name).ToList();
            chActive[ch] = mods.Count > 0;
            double gy = sy + ch * (perCh * slotH + (perCh - 1) * slotGap + groupGap);
            chY[ch] = gy + (perCh * slotH + (perCh - 1) * slotGap) / 2;
            chX[ch] = sx0;
            for (int sl = 0; sl < perCh; sl++)
            {
                var r = new Rect(sx0 + shake, gy + sl * (slotH + slotGap), sx1 - sx0, slotH);
                dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x16, 0x18, 0x1E)), new Pen(B(0x50, Viz.Dk(0x80, 0x88, 0x98)), 1), r, 3, 3);
                // belegt wie vom Board empfohlen: zweiter Platz je Kanal zuerst (A2/B2)
                int modIndex = perCh >= 2 ? (sl == perCh - 1 ? 0 : sl + 1) : sl;
                if (modIndex < mods.Count) DrawModule(dc, mods[modIndex], r, col, u, ActiveIndex(chActive, ch), nSub);
                else
                {
                    var ft = Viz.Text(this, "frei", 10.5, Viz.Muted);
                    dc.DrawText(ft, new Point(r.X + (r.Width - ft.Width) / 2, r.Y + (r.Height - ft.Height) / 2));
                }
                var st = Viz.Text(this, $"{name}{sl + 1}", 10.5, chActive[ch] ? Viz.VSub : Viz.Muted);
                dc.DrawText(st, new Point(r.X - st.Width - 4, r.Y + (r.Height - st.Height) / 2));
            }
        }

        // ---------------------------------------------------------------- Bus: 64 Datenleitungen je Kanal
        double bx0 = imc.Right, bx1 = sx0 - 30;
        for (int ch = 0; ch < nCh; ch++)
        {
            double yA = imc.Y + imc.Height * (ch + 0.5) / nCh;          // Anschluss am Controller
            double yB = chY[ch];
            double bandA = Math.Min(imc.Height * 0.8 / nCh, 40), bandB = Math.Min(perCh * slotH + (perCh - 1) * slotGap, 64 * 1.2);
            var linePen = new Pen(B((byte)(chActive[ch] ? 0x30 + 0x90 * u : 0x18), chActive[ch] ? Lerp(Viz.Dk(0xC8, 0xA0, 0x40), col, u) : Viz.Dk(0x50, 0x50, 0x50)), 0.6);
            double Off(int k) => (k + (nSub == 2 && k >= 32 ? 3 : 0)) / (64.0 + (nSub - 1) * 3) - 0.5;
            for (int k = 0; k < 64; k++)
            {
                double y0 = yA + Off(k) * bandA, y1 = yB + Off(k) * bandB;
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(bx0, y0), false, false);
                    double mx = (bx0 + bx1) / 2;
                    ctx.BezierTo(new Point(mx, y0), new Point(mx, y1), new Point(bx1, y1), true, false);
                    ctx.LineTo(new Point(sx0 - 24, y1), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(null, linePen, g);
            }
            var lab = Viz.Text(this, $"Kanal {(ch < topo.ChannelNames.Count ? topo.ChannelNames[ch] : "?")} · 64 Leitungen" + (nSub == 2 ? " (2 × 32)" : ""), 10.5, chActive[ch] ? Viz.VSub : Viz.Muted);
            dc.DrawText(lab, new Point(bx1 - lab.Width, yB - bandB / 2 - lab.Height - 1));
            if (!chActive[ch]) continue;
            int ai = ActiveIndex(chActive, ch);
            (double x, double y) OnBus(double s, int subi)
            {
                double off = nSub == 2 ? (subi == 0 ? -0.25 : 0.25) : 0;
                double y0 = yA + off * bandA, y1 = yB + off * bandB;
                double total = 1.25;                                    // Kurve + gerades Stück bis zum Steckplatz
                double sc = s * total;
                if (sc > 1) return (bx1 + (sx0 - 24 - bx1) * (sc - 1) / (total - 1), y1);
                double mx = (bx0 + bx1) / 2, q = 1 - sc;
                return (q * q * q * bx0 + 3 * q * q * sc * mx + 3 * q * sc * sc * mx + sc * sc * sc * bx1,
                        q * q * q * y0 + 3 * q * q * sc * y0 + 3 * q * sc * sc * y1 + sc * sc * sc * y1);
            }
            double hgt = bandB * (nSub == 2 ? 0.40 : 0.85);
            foreach (var (pt, _, pch, psub, toCpu) in _packets)
            {
                if (pch != ai) continue;
                var (px, py) = OnBus(toCpu ? 1 - pt : pt, psub);
                var pc = Stage is RamBench.Stage.Copy or RamBench.Stage.Density ? (toCpu ? Viz.Dk(0x5C, 0xD0, 0xFF) : Viz.Dk(0xFF, 0xA8, 0x40)) : col;
                // Leuchtspur hinter dem Paket
                for (int tr = 3; tr >= 1; tr--)
                {
                    double back = (toCpu ? 1 - pt : pt) - (toCpu ? -1 : 1) * tr * 0.012;
                    if (back < 0 || back > 1) continue;
                    var (tx, ty) = OnBus(back, psub);
                    dc.DrawRoundedRectangle(B((byte)(0x50 / tr), pc), null, new Rect(tx - 1.5, ty - hgt / 2, 3, hgt), 1, 1);
                }
                dc.DrawRoundedRectangle(B(0x40, pc), null, new Rect(px - 4, py - hgt / 2 - 2, 8, hgt + 4), 3, 3);
                dc.DrawRoundedRectangle(B(0xE0, pc), null, new Rect(px - 1.5, py - hgt / 2, 3, hgt), 1, 1);
            }
            if (Running && Stage == RamBench.Stage.Latency && ai == _pingCh % Math.Max(1, topo.PopulatedChannels))
            {
                var (px, py) = OnBus(_ping < 0.5 ? _ping * 2 : 2 - _ping * 2, _pingSub);
                dc.DrawEllipse(new RadialGradientBrush(Viz.Dk(255, 255, 255), Viz.Dk(0, 0xE8, 0xF0, 0xFF)), null, new Point(px, py), 12, 12);
                dc.DrawEllipse(Viz.VText, null, new Point(px, py), 3.5, 3.5);
            }
        }

        // ---------------------------------------------------------------- Messwert und Aufbau
        string big = !Running ? (Summary != "" ? Summary : "bereit")
                   : Stage == RamBench.Stage.Latency ? $"{LatencyNs:0.0} ns"
                   : Stage == RamBench.Stage.Density ? $"{DensityBytes / 1e9:0.0} GB · Durchgang {Passes + 1}"
                   : $"{Fmt.F(GBps, 1)} GB/s";
        var bt = Viz.Text(this, big, 28, Viz.VText, true);
        double my = top + areaH + 26, mid = w / 2;
        dc.DrawText(bt, new Point(mid - bt.Width / 2, my));
        double below = my + bt.Height + 2;
        string sub = Running && Stage != RamBench.Stage.Latency && topo.PeakGBps > 0
            ? $"{Fmt.F(Shown, 1)} GB/s von {Fmt.F(topo.PeakGBps, 1)} GB/s möglich ({u * 100:0} %)" + (Phase != "" ? "  ·  " + Phase : "")
            : Phase;
        if (Errors > 0) sub += $"  ·  {Fmt.N(Errors)} FEHLER";
        if (sub != "")
        {
            var st = Viz.Text(this, sub, 12.5, Errors > 0 ? new SolidColorBrush(Viz.Dk(0xFF, 0x5A, 0x52)) : Viz.VSub);
            dc.DrawText(st, new Point(mid - st.Width / 2, below));
            below += st.Height + 4;
        }
        var m0 = topo.Modules[0];
        string info = $"{topo.Modules.Count} × {m0.GB:0} GB {topo.TypeName}-{topo.MTs} · {topo.Modules.Count} von {topo.Slots} Steckplätzen · "
                    + $"{topo.PopulatedChannels} {(topo.PopulatedChannels == 1 ? "Kanal" : "Kanäle")} × 64 Bit = {topo.DataLines} Datenleitungen"
                    + (topo.Ddr5 ? $" ({topo.PopulatedChannels * 2} Teilkanäle à 32 Bit)" : "")
                    + $" · {m0.Ranks} Rang · {topo.ChipsPerRank(m0) * m0.Ranks} Chips je Riegel ({topo.ChipNote(m0)}, geschätzt)";
        var itx = Viz.Text(this, info, 11, Viz.Muted);
        itx.MaxTextWidth = w - 32;
        dc.DrawText(itx, new Point(16, below));
        below += itx.Height + 8;

        // Dichte-Test: Zellenfeld
        if (density)
        {
            int n = Blocks.Length;
            double areaW = w - 32, gh = Math.Max(24, h - below - 12);
            int cols = Math.Max(8, (int)Math.Ceiling(Math.Sqrt(n * areaW / gh)));
            int rows = (n + cols - 1) / cols;
            double cell = Math.Min(areaW / cols, gh / Math.Max(rows, 1));
            double ox = 16 + (areaW - cols * cell) / 2;
            for (int i = 0; i < n; i++)
            {
                var bc = Blocks[i] switch
                {
                    1 => Viz.Dk(0xE0, 0xA0, 0x40), 2 => Viz.Dk(0x4C, 0xE0, 0xB0), 3 => Viz.Dk(0xFF, 0x3B, 0x30),
                    _ => Viz.Dk(0x2A, 0x30, 0x3C),
                };
                dc.DrawRectangle(new SolidColorBrush(bc), null, new Rect(ox + (i % cols) * cell + shake, below + (i / cols) * cell, Math.Max(cell - 1.5, 1), Math.Max(cell - 1.5, 1)));
            }
        }
        else if (Stage == RamBench.Stage.Latency || LatencyNs > 0)
        {
            // Oszilloskop: Zugriffe im Abstand der Latenz
            double y0 = h - 36, ox0 = 16, ox1 = w - 16;
            dc.DrawLine(new Pen(B(0x40, Viz.Dk(255, 255, 255)), 1), new Point(ox0, y0), new Point(ox1, y0));
            double gp = Math.Clamp(LatencyNs * 1.6, 14, 400);
            double off = (_scope * 20) % gp;
            var pp = new Pen(B((byte)(Stage == RamBench.Stage.Latency && Running ? 0xE0 : 0x60), Viz.Dk(0xE8, 0xF0, 0xFF)), 1.6);
            for (double x = ox1 - off; x > ox0; x -= gp)
            {
                dc.DrawLine(pp, new Point(x - 3, y0), new Point(x, y0 - 18));
                dc.DrawLine(pp, new Point(x, y0 - 18), new Point(x + 3, y0));
            }
            dc.DrawText(Viz.Text(this, $"Zugriffszeit: Abstand der Impulse = Latenz {(LatencyNs > 0 ? $"{LatencyNs:0.0} ns" : "–")}", 11, Viz.Muted), new Point(sx0, y0 + 4));
        }
        if (_glitch > 0) dc.DrawRoundedRectangle(B((byte)(90 * _glitch), Viz.Dk(0xFF, 0x30, 0x20)), null, new Rect(0, 0, w, h), 8, 8);

        var title = Viz.Text(this, "Dein Speicher, wie das BIOS ihn meldet – Kacheln = echte Last je Thread · Leitungen, Pakete und Chips = gemessene Bandbreite im Verhältnis zur Spitze", 11.5, Viz.Muted);
        title.MaxTextWidth = w - 24;
        dc.DrawText(title, new Point(12, 8));
    }

    /// <summary>Index des Kanals unter den belegten Kanälen (Pakete werden nur auf belegte Kanäle verteilt).</summary>
    static int ActiveIndex(bool[] active, int ch) { int k = 0; for (int i = 0; i < ch; i++) if (active[i]) k++; return k; }

    void DrawModule(DrawingContext dc, MemTopology.Module m, Rect slot, Color col, double u, int ai, int nSub)
    {
        var pcb = new Rect(slot.X + 4, slot.Y + 3, slot.Width - 8, slot.Height - 6);
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x12, 0x3A, 0x2C)), null, pcb, 2, 2);
        dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0xB8, 0x92, 0x38)), null, new Rect(pcb.X + 2, pcb.Bottom - 4, pcb.Width * 0.62, 3));
        int chips = _topo.ChipsPerRank(m), ranks = Math.Clamp(m.Ranks, 1, 2);
        var lab = Viz.Text(this, $"{m.GB:0} GB · {_topo.TypeName}-{(m.ConfiguredMTs > 0 ? m.ConfiguredMTs : m.SpeedMTs)}", 10, Viz.VSub);
        double labW = lab.Width + 10;
        double chipArea = pcb.Width - labW - 8;
        double cw = chipArea / chips - 4, chH = (pcb.Height - 9) / ranks - 2;
        double t = _last;
        for (int rk = 0; rk < ranks; rk++)
            for (int i = 0; i < chips; i++)
            {
                var r = new Rect(pcb.X + 4 + i * (cw + 4) + (nSub == 2 && i >= chips / 2 ? 2 : 0), pcb.Y + 3 + rk * (chH + 2), cw, chH);
                dc.DrawRectangle(new SolidColorBrush(rk == 0 ? Viz.Dk(0x18, 0x1A, 0x20) : Viz.Dk(0x10, 0x12, 0x16)), null, r);
                // jedes 64-Bit-Wort liegt über alle Chips des Rangs verteilt (je Chip 8 Bit) → alle gleich beteiligt; Flackern = Zugriffe
                double rankShare = ranks == 2 ? (Math.Sin(t * 9 + rk * Math.PI) > 0 ? 1 : 0.35) : 1;
                double a = u * rankShare * (0.55 + 0.45 * Math.Abs(Math.Sin(t * (13 + i * 1.7) + ai * 2.1 + i)));
                if (Running && Stage == RamBench.Stage.Latency && ActiveChannelMatch(ai) && i == _pingChip % chips && _ping > 0.38 && _ping < 0.62) a = 1;
                if (a > 0.02) dc.DrawRectangle(B((byte)(40 + 200 * a), col), null, r);
            }
        if (labW < pcb.Width * 0.5) dc.DrawText(lab, new Point(pcb.Right - labW + 4, pcb.Y + (pcb.Height - lab.Height) / 2));
    }

    bool ActiveChannelMatch(int ch) => _pingCh % Math.Max(1, _topo.PopulatedChannels) == ch;
}
