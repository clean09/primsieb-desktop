using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PrimSieb.Ui;

/// <summary>
/// Hintergrund der Startseite für die Designs ohne Kamerafahrt (die hat <see cref="SpaceFlight"/>):
///  • Observatorium – ein Astrolabium: feste Gradskala, darüber die langsam drehende Sternscheibe (Rete) mit Sternbildern,
///  • Labor – die Ulam-Spirale: Zahlen spiralförmig im Raster, Primzahlen leuchten; ein Abtaststrahl läuft die Spirale entlang,
///  • Papier – Millimeterpapier mit Tinten-Diagrammen (π(x) gegen x/ln x, eine Kepler-Bahn), einmal eingezeichnet, dann still.
/// Unveränderliches wird nur bei Größen- oder Designwechsel neu gezeichnet; bewegt wird eine kleine Ebene mit eigenem,
/// gedrosseltem Takt – und nur, solange die Startseite zu sehen ist und kein Test läuft.
/// </summary>
public sealed class HomeBackdrop : Grid
{
    readonly Layer _static, _anim;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    bool _paused;

    public HomeBackdrop()
    {
        ClipToBounds = true;
        _static = new Layer(this, false);
        _anim = new Layer(this, true);
        Children.Add(_static);
        Children.Add(_anim);
        // links etwas abdunkeln bzw. aufhellen, damit der Text der Startseite ruhig steht
        var shade = new Border { IsHitTestVisible = false };
        Children.Add(shade);
        void Shade()
        {
            var t = Theme.Current ?? Theme.Nebel;
            shade.Background = new LinearGradientBrush(Theme.A(t.Bg, 0xE6), Theme.A(t.Bg, 0), new Point(0, 0), new Point(0.62, 0));
            Background = new SolidColorBrush(t.Bg);
        }
        Shade();
        _timer.Tick += (_, _) => _anim.InvalidateVisual();
        IsVisibleChanged += (_, _) => Update();
        Theme.Changed += () =>
        {
            Shade(); _ulamCache = null; _rete = null;
            if (Theme.Current?.Backdrop == Backdrop.Paper) _clock.Restart();      // Diagramme neu „einzeichnen“
            _static.InvalidateVisual(); _anim.InvalidateVisual(); Update();
        };
    }

    public bool Paused { get => _paused; set { _paused = value; Update(); } }
    double T => _clock.Elapsed.TotalSeconds;

    void Update()
    {
        var mode = Theme.Current?.Backdrop ?? Backdrop.Space;
        bool run = IsVisible && !_paused && mode is Backdrop.Astrolabe or Backdrop.Ulam or Backdrop.Type || IsVisible && !_paused && mode == Backdrop.Paper && T < 6;
        _timer.Interval = TimeSpan.FromMilliseconds(mode == Backdrop.Ulam || mode == Backdrop.Type ? 33 : 50);
        if (run) _timer.Start(); else _timer.Stop();
    }

    sealed class Layer : FrameworkElement
    {
        readonly HomeBackdrop _o; readonly bool _anim;
        public Layer(HomeBackdrop o, bool anim) { _o = o; _anim = anim; IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 50 || h < 50) return;
            var t = Theme.Current ?? Theme.Nebel;
            switch (t.Backdrop)
            {
                case Backdrop.Astrolabe: if (_anim) _o.AstroRete(dc, w, h, t); else _o.AstroBase(dc, w, h, t); break;
                case Backdrop.Ulam: if (_anim) _o.UlamScan(dc, w, h, t); else _o.UlamBase(dc, w, h, t); break;
                case Backdrop.Paper: if (_anim) _o.PaperInk(dc, w, h, t); else _o.PaperBase(dc, w, h, t); break;
                case Backdrop.Type: if (_anim) _o.TypeNumber(dc, w, h, t); else _o.TypeBase(dc, w, h, t); break;
            }
        }
    }

    // ============================================================================================ Hilfen
    static FormattedText Txt(Visual v, string s, double size, Color c, string font = "Segoe UI", bool italic = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(font), italic ? FontStyles.Italic : FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size, Theme.Brush(c), VisualTreeHelper.GetDpi(v).PixelsPerDip);

    static uint Hash(uint x) { unchecked { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; } }
    static double R01(uint i) => (Hash(i) & 0xFFFFFF) / 16777216.0;

    static void StarField(DrawingContext dc, double w, double h, Color c, int n, uint seed)
    {
        for (int i = 0; i < n; i++)
        {
            double x = R01(seed + (uint)i * 3) * w, y = R01(seed + (uint)i * 3 + 1) * h, m = Math.Pow(R01(seed + (uint)i * 3 + 2), 4);
            dc.DrawEllipse(Theme.Brush(c, (byte)(30 + 170 * m)), null, new Point(x, y), 0.5 + 1.3 * m, 0.5 + 1.3 * m);
        }
    }

    // ============================================================================================ Astrolabium
    (Point c, double r) AstroGeo(double w, double h) => (new Point(w * 0.70, h * 0.46), Math.Min(h * 0.50, w * 0.36));

    void AstroBase(DrawingContext dc, double w, double h, Theme t)
    {
        StarField(dc, w, h, t.AccentHi, 260, 77);
        var (c, r) = AstroGeo(w, h);
        // warmer Schein hinter der Scheibe
        dc.DrawEllipse(new RadialGradientBrush(Theme.A(t.Accent, 0x30), Theme.A(t.Accent, 0)), null, c, r * 1.35, r * 1.35);
        var brass = t.Accent;
        // Mutterscheibe (Mater): Ringe und Gradskala
        dc.DrawEllipse(Theme.Brush(t.Bg, 0xC0), Theme.Pen(Theme.A(brass, 0xB0), 2.2), c, r, r);
        dc.DrawEllipse(null, Theme.Pen(Theme.A(brass, 0x70), 1), c, r * 0.94, r * 0.94);
        dc.DrawEllipse(null, Theme.Pen(Theme.A(brass, 0x50), 1), c, r * 0.86, r * 0.86);
        for (int d = 0; d < 360; d++)
        {
            double a = d * Math.PI / 180, len = d % 10 == 0 ? 0.06 : d % 5 == 0 ? 0.04 : 0.02;
            var p0 = new Point(c.X + Math.Cos(a) * r, c.Y + Math.Sin(a) * r);
            var p1 = new Point(c.X + Math.Cos(a) * r * (1 - len), c.Y + Math.Sin(a) * r * (1 - len));
            dc.DrawLine(Theme.Pen(Theme.A(brass, (byte)(d % 10 == 0 ? 0xC0 : 0x70)), d % 10 == 0 ? 1.2 : 0.8), p0, p1);
            if (d % 30 == 0)
            {
                var ft = Txt(this, (d / 30 == 0 ? 12 : d / 30).ToString(), Math.Max(10, r * 0.045), Theme.A(brass, 0xD0), t.DisplayFont);
                var pl = new Point(c.X + Math.Cos(a) * r * 0.90 - ft.Width / 2, c.Y + Math.Sin(a) * r * 0.90 - ft.Height / 2);
                dc.DrawText(ft, pl);
            }
        }
        // Höhenkreise (Almukantarate) und Horizont: exzentrische Kreise wie auf der Einlegescheibe (Tympanon)
        for (int k = 0; k < 9; k++)
        {
            double rr = r * (0.18 + 0.075 * k), off = r * 0.22 * (1 - k / 12.0);
            dc.DrawEllipse(null, Theme.Pen(Theme.A(brass, (byte)(k == 8 ? 0x90 : 0x38)), k == 8 ? 1.2 : 0.8), new Point(c.X, c.Y - off), rr, rr);
        }
        dc.DrawLine(Theme.Pen(Theme.A(brass, 0x40), 0.8), new Point(c.X - r * 0.86, c.Y), new Point(c.X + r * 0.86, c.Y));
        dc.DrawLine(Theme.Pen(Theme.A(brass, 0x40), 0.8), new Point(c.X, c.Y - r * 0.86), new Point(c.X, c.Y + r * 0.86));
        // Aufhängering oben
        dc.DrawEllipse(null, Theme.Pen(Theme.A(brass, 0xA0), 3), new Point(c.X, c.Y - r - r * 0.07), r * 0.06, r * 0.06);
    }

    // helle Sterne der Rete: (Rektaszension in °, Abstand vom Pol 0..1, Name)
    static readonly (double ra, double d, string n)[] ReteStars =
    {
        (101, 0.74, "Sirius"), (279, 0.30, "Wega"), (213, 0.58, "Arktur"), (79, 0.38, "Capella"), (88, 0.60, "Beteigeuze"),
        (78, 0.68, "Rigel"), (114, 0.52, "Prokyon"), (297, 0.58, "Atair"), (310, 0.32, "Deneb"), (152, 0.56, "Regulus"),
        (201, 0.80, "Spika"), (247, 0.86, "Antares"), (69, 0.50, "Aldebaran"), (116, 0.38, "Pollux"), (37, 0.05, "Polaris"),
    };

    Drawing _rete; double _reteR; Theme _reteTheme;

    void AstroRete(DrawingContext dc, double w, double h, Theme t)
    {
        var (c, r) = AstroGeo(w, h);
        if (_rete == null || Math.Abs(_reteR - r) > 0.5 || _reteTheme != t) { _rete = BuildRete(r, t); _reteR = r; _reteTheme = t; }
        dc.PushTransform(new TranslateTransform(c.X, c.Y));
        dc.PushTransform(new RotateTransform(T * 0.6));     // eine Umdrehung in zehn Minuten
        dc.DrawDrawing(_rete);
        dc.Pop();
        // Zeiger (Regel) dreht gegenläufig, etwas schneller
        dc.PushTransform(new RotateTransform(-T * 1.5));
        var rule = Theme.Pen(Theme.A(t.AccentHi, 0x90), 1.6);
        dc.DrawLine(rule, new Point(-r * 0.97, 0), new Point(r * 0.97, 0));
        dc.DrawEllipse(Theme.Brush(t.Accent), null, new Point(0, 0), r * 0.025, r * 0.025);
        dc.Pop();
        dc.Pop();
    }

    Drawing BuildRete(double r, Theme t)
    {
        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            var brass = t.Accent;
            // Ekliptik: exzentrischer Ring mit Tierkreis-Teilung
            var ec = new Point(0, -r * 0.23); double er = r * 0.62;
            dc.DrawEllipse(null, Theme.Pen(Theme.A(brass, 0xC0), 2.0), ec, er, er);
            dc.DrawEllipse(null, Theme.Pen(Theme.A(brass, 0x80), 1.0), ec, er * 0.9, er * 0.9);
            for (int k = 0; k < 72; k++)
            {
                double a = k * Math.PI / 36, l = k % 6 == 0 ? 0.1 : 0.04;
                dc.DrawLine(Theme.Pen(Theme.A(brass, 0x90), 0.8), new Point(ec.X + Math.Cos(a) * er, ec.Y + Math.Sin(a) * er),
                    new Point(ec.X + Math.Cos(a) * er * (1 - l), ec.Y + Math.Sin(a) * er * (1 - l)));
            }
            // filigrane Ranken: Bögen zwischen den Sternzeigern
            var pts = ReteStars.Select(s => new Point(Math.Cos(s.ra * Math.PI / 180) * s.d * r * 0.86, Math.Sin(s.ra * Math.PI / 180) * s.d * r * 0.86)).ToArray();
            var fil = Theme.Pen(Theme.A(brass, 0x55), 1.1);
            for (int i = 0; i < pts.Length; i++)
            {
                var a = pts[i]; var b = pts[(i + 3) % pts.Length];
                var mid = new Point((a.X + b.X) * 0.35, (a.Y + b.Y) * 0.35);
                var geo = new StreamGeometry();
                using (var s = geo.Open()) { s.BeginFigure(a, false, false); s.QuadraticBezierTo(mid, b, true, true); }
                geo.Freeze();
                dc.DrawGeometry(null, fil, geo);
            }
            // Sternzeiger: kleine Flammen mit Spitze am Stern
            for (int i = 0; i < pts.Length; i++)
            {
                var p = pts[i]; double ang = Math.Atan2(p.Y, p.X);
                var n = new Vector(Math.Cos(ang), Math.Sin(ang)); var q = new Vector(-n.Y, n.X);
                var tip = p; var b1 = p - n * r * 0.05 + q * r * 0.012; var b2 = p - n * r * 0.05 - q * r * 0.012;
                var geo = new StreamGeometry();
                using (var s = geo.Open()) { s.BeginFigure(tip, true, true); s.LineTo(b1, true, true); s.QuadraticBezierTo(p - n * r * 0.03, b2, true, true); }
                geo.Freeze();
                dc.DrawGeometry(Theme.Brush(brass, 0xD0), null, geo);
                dc.DrawEllipse(Theme.Brush(t.AccentHi), null, tip, 2.2, 2.2);
                var ft = Txt(this, ReteStars[i].n, Math.Max(9, r * 0.032), Theme.A(t.Sub, 0xC0), t.DisplayFont, true);
                dc.DrawText(ft, new Point(p.X + 5, p.Y - ft.Height - 1));
            }
        }
        g.Freeze();
        return g;
    }

    // ============================================================================================ Ulam-Spirale
    const int UlamN = 160 * 160;
    static bool[] _sieve;
    static Point[] _spiral;
    static int[] _primeIndex;
    Drawing _ulamCache; double _ulamCell; Size _ulamSize;

    static void UlamInit()
    {
        if (_sieve != null) return;
        var comp = new bool[UlamN + 1]; comp[0] = comp[1] = true;
        for (int i = 2; i * i <= UlamN; i++) if (!comp[i]) for (int j = i * i; j <= UlamN; j += i) comp[j] = true;
        var pos = new Point[UlamN + 1];
        int x = 0, y = 0, dx = 1, dy = 0, seg = 1, done = 0, turns = 0;
        for (int n = 1; n <= UlamN; n++)
        {
            pos[n] = new Point(x, y);
            x += dx; y += dy; done++;
            if (done == seg) { done = 0; (dx, dy) = (-dy, dx); if (++turns % 2 == 0) seg++; }
        }
        var idx = new int[UlamN + 1];
        for (int n = 2, k = 0; n <= UlamN; n++) { if (!comp[n]) k++; idx[n] = k; }
        _sieve = comp; _spiral = pos; _primeIndex = idx;
    }

    (Point c, double cell) UlamGeo(double w, double h) => (new Point(w * 0.68, h * 0.48), Math.Max(4, Math.Min(w, h) / 92));

    void UlamBase(DrawingContext dc, double w, double h, Theme t)
    {
        UlamInit();
        var (c, cell) = UlamGeo(w, h);
        // Raster
        var gp = Theme.Pen(Theme.A(t.Accent, 0x0E), 1);
        for (double x = c.X % (cell * 4); x < w; x += cell * 4) dc.DrawLine(gp, new Point(x, 0), new Point(x, h));
        for (double y = c.Y % (cell * 4); y < h; y += cell * 4) dc.DrawLine(gp, new Point(0, y), new Point(w, y));
        // alle Primzahlen schwach
        if (_ulamCache == null || _ulamCell != cell || _ulamSize != new Size(w, h))
        {
            var g = new DrawingGroup();
            using (var d = g.Open())
            {
                var b = Theme.Brush(t.Accent, 0x48);
                double s = cell * 0.62;
                for (int n = 2; n <= UlamN; n++)
                {
                    if (_sieve[n]) continue;
                    var p = _spiral[n];
                    double px = c.X + p.X * cell, py = c.Y - p.Y * cell;
                    if (px < -cell || py < -cell || px > w + cell || py > h + cell) continue;
                    d.DrawRectangle(b, null, new Rect(px - s / 2, py - s / 2, s, s));
                }
            }
            g.Freeze();
            _ulamCache = g; _ulamCell = cell; _ulamSize = new Size(w, h);
        }
        dc.DrawDrawing(_ulamCache);
        // Beschriftung wie an einem Messgerät
        var lab = Txt(this, "ULAM  n ≤ " + UlamN.ToString("N0", CultureInfo.InvariantCulture) + "   π(n) = " + _primeIndex[UlamN].ToString("N0", CultureInfo.InvariantCulture),
            11, Theme.A(t.Accent, 0x90), t.MonoFont);
        dc.DrawText(lab, new Point(w - lab.Width - 24, h - lab.Height - 18));
        // Bildschirmzeilen
        var sl = Theme.Brush(Colors.Black, 0x22);
        for (double y = 0; y < h; y += 3) dc.DrawRectangle(sl, null, new Rect(0, y, w, 1));
    }

    void UlamScan(DrawingContext dc, double w, double h, Theme t)
    {
        UlamInit();
        var (c, cell) = UlamGeo(w, h);
        // Abtaststrahl: läuft die Spirale nach außen; frisch erreichte Primzahlen glühen auf und klingen ab
        int span = UlamN - 2;
        double head = 2 + (T * 140) % span;
        const int trail = 900;
        double s = cell * 0.78;
        for (int k = 0; k < trail; k++)
        {
            int n = (int)head - k;
            if (n < 2) break;
            if (_sieve[n]) continue;
            double f = 1 - k / (double)trail;
            var p = _spiral[n];
            double px = c.X + p.X * cell, py = c.Y - p.Y * cell;
            if (px < -cell || py < -cell || px > w + cell || py > h + cell) continue;
            var col = Theme.Mix(t.Accent, t.AccentHi, f * f);
            dc.DrawRectangle(Theme.Brush(col, (byte)(40 + 215 * f * f)), null, new Rect(px - s / 2, py - s / 2, s, s));
            if (k < 60) dc.DrawEllipse(Theme.Brush(t.Accent, (byte)(60 * f)), null, new Point(px, py), cell * 1.6, cell * 1.6);
        }
        // Kopf des Strahls
        var hp = _spiral[(int)head];
        var hc = new Point(c.X + hp.X * cell, c.Y - hp.Y * cell);
        dc.DrawEllipse(new RadialGradientBrush(Theme.A(t.AccentHi, 0xC0), Theme.A(t.Accent, 0)), null, hc, cell * 3, cell * 3);
        int lastP = (int)head; while (lastP > 2 && _sieve[lastP]) lastP--;
        var lab = Txt(this, $"p = {lastP,6}   #{_primeIndex[lastP]}", 11, Theme.A(t.AccentHi, 0xD0), t.MonoFont);
        dc.DrawText(lab, new Point(hc.X + cell * 2, hc.Y - lab.Height - cell));
    }

    // ============================================================================================ Papier
    void PaperBase(DrawingContext dc, double w, double h, Theme t)
    {
        // Millimeterpapier: 1-mm-, 5-mm- und 10-mm-Linien
        double mm = 4.2;
        var fine = Theme.Pen(Theme.A(t.Accent, 0x10), 0.6);
        var mid = Theme.Pen(Theme.A(t.Accent, 0x1C), 0.8);
        var bold = Theme.Pen(Theme.A(t.Accent, 0x30), 1.0);
        int i = 0;
        for (double x = 0; x < w; x += mm, i++) dc.DrawLine(i % 10 == 0 ? bold : i % 5 == 0 ? mid : fine, new Point(x, 0), new Point(x, h));
        i = 0;
        for (double y = 0; y < h; y += mm, i++) dc.DrawLine(i % 10 == 0 ? bold : i % 5 == 0 ? mid : fine, new Point(0, y), new Point(w, y));
    }

    /// <summary>Die Tinten-Diagramme werden in den ersten Sekunden „gezeichnet“, danach steht alles still.</summary>
    void PaperInk(DrawingContext dc, double w, double h, Theme t)
    {
        double prog = Math.Clamp(T / 5.0, 0, 1);
        prog = 1 - Math.Pow(1 - prog, 3);
        var ink = t.Accent; var red = t.Bad;
        // ---- Diagramm 1: π(x) und x/ln x (Primzahlsatz)
        var box = new Rect(w * 0.60, h * 0.07, Math.Min(w * 0.32, 520), Math.Min(h * 0.24, 230));
        var axis = Theme.Pen(Theme.A(t.Text, 0xA0), 1.2);
        dc.DrawLine(axis, box.BottomLeft, box.BottomRight);
        dc.DrawLine(axis, box.BottomLeft, box.TopLeft);
        const int X = 1000;
        int cnt = 0; var pi = new List<Point>(); var li = new List<Point>();
        double yMax = 180;
        for (int x = 2; x <= X; x++)
        {
            bool p = true; for (int d = 2; d * d <= x; d++) if (x % d == 0) { p = false; break; }
            if (p) cnt++;
            if (x / (double)X > prog) break;
            double px = box.Left + box.Width * x / X;
            pi.Add(new Point(px, box.Bottom - box.Height * cnt / yMax));
            li.Add(new Point(px, box.Bottom - box.Height * (x / Math.Log(x)) / yMax));
        }
        void Poly(List<Point> pts, Pen pen, bool step)
        {
            if (pts.Count < 2) return;
            var geo = new StreamGeometry();
            using (var s = geo.Open())
            {
                s.BeginFigure(pts[0], false, false);
                for (int k = 1; k < pts.Count; k++) { if (step) s.LineTo(new Point(pts[k].X, pts[k - 1].Y), true, false); s.LineTo(pts[k], true, false); }
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }
        Poly(li, new Pen(Theme.Brush(red, 0xC0), 1.6) { DashStyle = new DashStyle(new double[] { 5, 3 }, 0) }, false);
        Poly(pi, Theme.Pen(Theme.A(ink, 0xE0), 1.8), true);
        string serif = "Georgia";
        dc.DrawText(Txt(this, "π(x)", 15, Theme.A(ink, 0xE0), serif, true), new Point(box.Right - 40, box.Top + box.Height * 0.02));
        dc.DrawText(Txt(this, "x / ln x", 13, Theme.A(red, 0xD0), serif, true), new Point(box.Right - 58, box.Top + box.Height * 0.20));
        dc.DrawText(Txt(this, "Fig. 1 — Primzahlsatz, x ≤ 1000", 12, Theme.A(t.Sub, 0xD0), serif, true), new Point(box.Left, box.Bottom + 6));
        for (int k = 0; k <= 4; k++)
        {
            double y = box.Bottom - box.Height * k / 4;
            dc.DrawLine(axis, new Point(box.Left - 4, y), new Point(box.Left, y));
            var ft = Txt(this, (k * 45).ToString(), 10, Theme.A(t.Sub, 0xC0), serif);
            dc.DrawText(ft, new Point(box.Left - ft.Width - 7, y - ft.Height / 2));
        }

        // ---- Diagramm 2: Kepler-Bahn mit Brennpunkt und überstrichenen Flächen
        double a = Math.Min(w * 0.17, 230), e = 0.6, b = a * Math.Sqrt(1 - e * e);
        var ce = new Point(w * 0.70, h * 0.74);
        var focus = new Point(ce.X + a * e, ce.Y);
        int segs = (int)(180 * prog);
        var orb = new StreamGeometry();
        using (var s = orb.Open())
        {
            for (int k = 0; k <= segs; k++)
            {
                double E = k / 180.0 * 2 * Math.PI;
                var p = new Point(ce.X + a * Math.Cos(E), ce.Y + b * Math.Sin(E));
                if (k == 0) s.BeginFigure(p, false, false); else s.LineTo(p, true, false);
            }
        }
        orb.Freeze();
        dc.DrawGeometry(null, Theme.Pen(Theme.A(ink, 0xD0), 1.5), orb);
        if (prog > 0.6)
        {
            byte al = (byte)(Math.Clamp((prog - 0.6) / 0.4, 0, 1) * 0x40);
            foreach (var (e0, e1) in new[] { (-0.35, 0.35), (2.6, 3.6) })
            {
                var sec = new StreamGeometry();
                using (var s = sec.Open())
                {
                    s.BeginFigure(focus, true, true);
                    for (int k = 0; k <= 24; k++) { double E = e0 + (e1 - e0) * k / 24; s.LineTo(new Point(ce.X + a * Math.Cos(E), ce.Y + b * Math.Sin(E)), true, false); }
                }
                sec.Freeze();
                dc.DrawGeometry(Theme.Brush(red, al), Theme.Pen(Theme.A(red, (byte)(al * 2)), 0.8), sec);
            }
        }
        dc.DrawEllipse(Theme.Brush(t.Warn), Theme.Pen(Theme.A(t.Text, 0x80), 0.8), focus, 5, 5);
        dc.DrawText(Txt(this, "Fig. 2 — gleiche Flächen in gleichen Zeiten", 12, Theme.A(t.Sub, 0xD0), serif, true), new Point(ce.X - a, ce.Y + b + 10));
    }

    // ============================================================================================ Typo (Studio)
    /// <summary>Raster aus Haarlinien wie ein Layout-Gitter: zwölf Spalten, oben eine Maßzeile.</summary>
    void TypeBase(DrawingContext dc, double w, double h, Theme t)
    {
        var hair = Theme.Pen(Theme.A(t.Text, 0x14), 1);
        for (int i = 1; i < 12; i++) { double x = Math.Round(w * i / 12) + 0.5; dc.DrawLine(hair, new Point(x, 0), new Point(x, h)); }
        var lab = Txt(this, "PRIMES / INDEX / GAP", 11, Theme.A(t.Text, 0x80), t.MonoFont);
        dc.DrawText(lab, new Point(w - lab.Width - 28, h - lab.Height - 16));
    }

    static readonly List<int> _typePrimes = Enumerable.Range(2, 200000).Where(n => { for (int d = 2; d * d <= n; d++) if (n % d == 0) return false; return true; }).ToList();

    /// <summary>Übergroße Primzahl, rechts angeschnitten; alle 2,4 s rollt die nächste herein. Darunter Index und Abstand.</summary>
    void TypeNumber(DrawingContext dc, double w, double h, Theme t)
    {
        const double period = 2.4;
        int k = 9000 + (int)(T / period);
        double f = T / period % 1, ease = f < 0.18 ? 1 - Math.Pow(1 - f / 0.18, 3) : 1;
        int p = _typePrimes[k % _typePrimes.Count], prev = _typePrimes[(k - 1) % _typePrimes.Count];
        double size = Math.Min(h * 0.30, w * 0.19);
        var face = new Typeface(new FontFamily(t.HomeTitleFont), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        FormattedText Big(int n, byte a) => new(n.ToString("N0", CultureInfo.GetCultureInfo("de-DE")), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            face, size, Theme.Brush(t.Text, a), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double line = h * 0.06 + size * 1.08;      // Haarlinie unter der Zahl
        double baseY = line - size * 1.12;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, line)));
        // alte Zahl rollt nach oben weg, neue kommt von unten
        var old = Big(prev, (byte)(0x18 * (1 - ease)));
        var cur = Big(p, 0x10);
        double x0 = w * 0.60;
        dc.DrawText(old, new Point(x0, baseY - size * 0.9 * ease));
        dc.DrawText(cur, new Point(x0, baseY + size * 0.9 * (1 - ease)));
        // Umriss obendrauf: nur die Kontur in Schwarz (Haarlinie), wie Display-Typo im Netz
        var geo = cur.BuildGeometry(new Point(x0, baseY + size * 0.9 * (1 - ease)));
        dc.DrawGeometry(null, Theme.Pen(Theme.A(t.Text, 0x55), 1.2), geo);
        dc.Pop();
        // Signalpunkt + Kennzahlen unten links der Zahl
        var pop = t.Pop ?? t.Accent;
        dc.DrawLine(Theme.Pen(Theme.A(t.Text, 0x40), 1), new Point(x0, line + 0.5), new Point(w, line + 0.5));
        dc.DrawEllipse(Theme.Brush(pop), Theme.Pen(Theme.A(t.Text, 0x60), 1), new Point(x0 + 6, line + 16), 6, 6);
        var info = Txt(this, $"PRIMZAHL #{k + 1}    ABSTAND {p - prev}", 11, Theme.A(t.Text, 0xB0), t.MonoFont);
        dc.DrawText(info, new Point(x0 + 20, line + 9));
    }
}
