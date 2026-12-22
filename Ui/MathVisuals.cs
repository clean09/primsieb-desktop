using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrimSieb.Core;

namespace PrimSieb.Ui;

/// <summary>Additiver Leucht-Puffer (float RGB) mit weichen Punkten/Linien und Tonemapping in ein Bitmap.</summary>
sealed class GlowBuffer
{
    public int W, H;
    public float[] Acc = Array.Empty<float>();
    public WriteableBitmap Bmp;

    /// <summary>true, wenn neu angelegt (Inhalt leer).</summary>
    public bool Ensure(int w, int h, double dpiX, double dpiY)
    {
        w = Math.Max(8, w); h = Math.Max(8, h);
        if (Bmp != null && W == w && H == h) return false;
        W = w; H = h;
        Acc = new float[w * h * 3];
        Bmp = new WriteableBitmap(w, h, 96 * dpiX, 96 * dpiY, PixelFormats.Pbgra32, null);
        return true;
    }

    public void Clear() => Array.Clear(Acc);

    public void Splat(float x, float y, float r, float g, float b)
    {
        int px = (int)MathF.Floor(x), py = (int)MathF.Floor(y);
        if (px < 0 || py < 0 || px >= W - 1 || py >= H - 1) return;
        float fx = x - px, fy = y - py;
        Add(px, py, r, g, b, (1 - fx) * (1 - fy)); Add(px + 1, py, r, g, b, fx * (1 - fy));
        Add(px, py + 1, r, g, b, (1 - fx) * fy); Add(px + 1, py + 1, r, g, b, fx * fy);
    }

    void Add(int x, int y, float r, float g, float b, float w)
    {
        int o = (y * W + x) * 3;
        Acc[o] += r * w; Acc[o + 1] += g * w; Acc[o + 2] += b * w;
    }

    public void Line(float x0, float y0, float x1, float y1, float r, float g, float b)
    {
        float dx = x1 - x0, dy = y1 - y0;
        int n = Math.Max(1, (int)(MathF.Sqrt(dx * dx + dy * dy) / 0.7f));
        for (int i = 0; i < n; i++) { float t = (i + 0.5f) / n; Splat(x0 + dx * t, y0 + dy * t, r, g, b); }
    }

    /// <summary>Tonemapping (1 − e^−x) in das Bitmap, Hintergrund transparent.</summary>
    public unsafe void Present(float exposure)
    {
        if (Bmp == null) return;
        Bmp.Lock();
        byte* p = (byte*)Bmp.BackBuffer;
        int stride = Bmp.BackBufferStride, w = W;
        var acc = Acc;
        System.Threading.Tasks.Parallel.For(0, H, y =>
        {
            byte* q = p + y * stride;
            int o = y * w * 3;
            for (int x = 0; x < w; x++, o += 3, q += 4)
            {
                float r = 1 - MathF.Exp(-acc[o] * exposure), g = 1 - MathF.Exp(-acc[o + 1] * exposure), b = 1 - MathF.Exp(-acc[o + 2] * exposure);
                float a = MathF.Max(r, MathF.Max(g, b));
                q[0] = (byte)(b * 255); q[1] = (byte)(g * 255); q[2] = (byte)(r * 255); q[3] = (byte)(a * 255);   // vormultipliziertes Alpha
            }
        });
        Bmp.AddDirtyRect(new Int32Rect(0, 0, W, H));
        Bmp.Unlock();
    }
}

/// <summary>Basis: zeichnet bei jeder Bildschirmaktualisierung neu, solange sichtbar und Animate() true liefert.</summary>
public abstract class AnimatedElement : FrameworkElement
{
    bool _hooked;
    int _idle;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _last;
    protected AnimatedElement()
    {
        IsVisibleChanged += (_, _) => { if (IsVisible) Wake(); else Sleep(); };
    }
    /// <summary>Animation (wieder) starten – z. B. wenn neue Daten kommen. Schläft von selbst ein, wenn sich nichts mehr tut.</summary>
    protected void Wake()
    {
        _idle = 0;
        if (!IsVisible || _hooked) return;
        CompositionTarget.Rendering += Frame; _hooked = true; _last = _clock.Elapsed.TotalSeconds;
    }
    void Sleep() { if (_hooked) { CompositionTarget.Rendering -= Frame; _hooked = false; } }
    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); Wake(); }
    void Frame(object s, EventArgs e)
    {
        double t = _clock.Elapsed.TotalSeconds, dt = Math.Clamp(t - _last, 0, 0.1);
        _last = t;
        if (Animate(dt)) { InvalidateVisual(); _idle = 0; }
        else if (++_idle > 45) Sleep();                 // nichts mehr zu tun → WPF muss nicht ständig neu zeichnen
    }
    /// <summary>Zustand fortschreiben. Rückgabe: neu zeichnen?</summary>
    protected abstract bool Animate(double dt);
    protected (double sx, double sy) Dpi() { var d = VisualTreeHelper.GetDpi(this); return (d.DpiScaleX, d.DpiScaleY); }
}

/// <summary>π-Spaziergang: jede Ziffer d dreht die Richtung auf d·36°. Wird animiert gezeichnet, mit leuchtender Spitze.</summary>
public sealed class PiWalk : AnimatedElement
{
    string _digits = "";
    int _count, _drawn;
    double[] _xs, _ys;
    double _minx, _maxx, _miny, _maxy;
    readonly GlowBuffer _buf = new();
    double _scale, _ox, _oy;
    bool _needLayout;

    public void Set(string digits, int maxSteps = 300_000)
    {
        _digits = digits ?? "";
        _count = Math.Min(maxSteps, _digits.Length);
        _xs = new double[_count + 1]; _ys = new double[_count + 1];
        double x = 0, y = 0; _minx = _maxx = _miny = _maxy = 0;
        for (int i = 0; i < _count; i++)
        {
            double a = (_digits[i] - '0') * Math.PI / 5;
            x += Math.Cos(a); y += Math.Sin(a);
            _xs[i + 1] = x; _ys[i + 1] = y;
            _minx = Math.Min(_minx, x); _maxx = Math.Max(_maxx, x); _miny = Math.Min(_miny, y); _maxy = Math.Max(_maxy, y);
        }
        _drawn = 0; _needLayout = true;
        InvalidateVisual();
        Wake();
    }

    protected override bool Animate(double dt)
    {
        if (_count < 2 || ActualWidth < 40) return false;
        var (dx, dy) = Dpi();
        int W = (int)(ActualWidth * dx), H = (int)(ActualHeight * dy);
        if (_buf.Ensure(W, H, dx, dy) || _needLayout)
        {
            _buf.Clear(); _drawn = 0; _needLayout = false;
            double top = 26 * dy, pad = 10 * dx;
            _scale = Math.Min((W - 2 * pad) / Math.Max(1, _maxx - _minx), (H - top - pad) / Math.Max(1, _maxy - _miny));
            _ox = (W - (_maxx - _minx) * _scale) / 2 - _minx * _scale;
            _oy = top + (H - top - pad - (_maxy - _miny) * _scale) / 2 - _miny * _scale;
        }
        if (_drawn >= _count) return false;
        int chunk = Math.Max(150, _count / 200);                          // ~3–4 s für den ganzen Weg
        int end = Math.Min(_count, _drawn + chunk);
        float bright = (float)Math.Clamp(60000.0 / _count, 0.12, 0.9);
        for (int i = _drawn; i < end; i++)
        {
            var c = Viz.Hsv(200 + 160.0 * i / _count, 0.8, 1);
            _buf.Line((float)(_ox + _xs[i] * _scale), (float)(_oy + _ys[i] * _scale), (float)(_ox + _xs[i + 1] * _scale), (float)(_oy + _ys[i + 1] * _scale),
                      c.R / 255f * bright, c.G / 255f * bright, c.B / 255f * bright);
        }
        _drawn = end;
        _buf.Present(1.6f);
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        if (_count < 2) { Viz.Empty(dc, this, w, h, "π-Spaziergang erscheint nach der Berechnung"); return; }
        if (_buf.Bmp != null) dc.DrawImage(_buf.Bmp, new Rect(0, 0, w, h));
        if (_drawn > 0 && _drawn <= _count && _scale > 0)
        {
            var (dx, dy) = Dpi();
            var head = new Point((_ox + _xs[_drawn] * _scale) / dx, (_oy + _ys[_drawn] * _scale) / dy);
            if (_drawn < _count)
            {
                dc.DrawEllipse(new RadialGradientBrush(Viz.Dk(0xC0, 0xFF, 0xFF, 0xFF), Viz.Dk(0, 0x80, 0xC0, 0xFF)), null, head, 16, 16);
                string tail = _digits.Substring(Math.Max(0, _drawn - 24), Math.Min(24, _drawn));
                var t = Viz.Text(this, "…" + tail, 12, Viz.VText);
                dc.DrawText(t, new Point(Math.Min(head.X + 14, w - t.Width - 4), Math.Max(24, head.Y - 22)));
            }
        }
        dc.DrawText(Viz.Text(this, $"π-Spaziergang: {Fmt.N(_drawn)} von {Fmt.N(_count)} Ziffern, Richtung = Ziffer · 36°", 12, Viz.VSub), new Point(0, 0));
    }
}

/// <summary>
/// Fibonacci animiert: unendlicher Zoom durch die goldene Spirale (jede Stufe = Faktor φ und 90° Drehung, die Zahlen
/// in den Quadraten wachsen dabei immer weiter) oder eine wachsende Sonnenblume (goldener Winkel), rechts F(k+1)/F(k) → φ.
/// </summary>
public sealed class GoldenSpiral : AnimatedElement
{
    public long N;
    public string Info = "";
    public bool Sunflower;
    public int[] Primes;
    /// <summary>Nur während einer Rechnung bewegt sich die Ansicht; gestoppt steht sie still.</summary>
    bool _running;
    public bool Running { get => _running; set { if (value != _running) { _running = value; Wake(); } } }
    /// <summary>Fortschritt der laufenden Rechnung (0 … 1) – so weit ist die Sonnenblume gewachsen.</summary>
    public double Progress = 1;
    public void Refresh() { InvalidateVisual(); Wake(); }

    long _labelBase = 30, _live = -1, _liveDigits;
    string _liveHead;
    /// <summary>
    /// Aktueller Wert aus der Rechnung: F(index) mit führenden Ziffern. Das Bezugsquadrat der Spirale zeigt ab jetzt
    /// genau diesen Wert (die Beschriftung wird verschoben, die Bewegung bleibt fließend).
    /// </summary>
    public void SetLive(long index, string head, long digits)
    {
        if (index == _live && head == _liveHead) return;
        _live = index; _liveHead = head; _liveDigits = digits;
        _labelBase = index - (long)Math.Floor(_tau) + Big;
        InvalidateVisual();
        Wake();
    }

    static readonly double Phi = (1 + Math.Sqrt(5)) / 2;
    readonly List<(double x, double y, double s, int d)> _sq = new();
    double _poleX, _poleY;
    int _rotSign = 1;
    double _tau, _seeds = 1800, _spin;
    const int Big = 6;                                  // Anzahl Quadrate größer als das Bezugsquadrat

    public GoldenSpiral()
    {
        // Goldenes Rechteck zerlegen: Quadrat links, oben, rechts, unten … (Größe φ^Big … φ^−(n−Big))
        double x = 0, y = 0, h = Math.Pow(Phi, Big), w = h * Phi;
        for (int i = 0; i < 34; i++)                     // nicht weiter: die Zerlegung wird numerisch instabil (Fehler wächst ×φ je Schritt)
        {
            int d = i % 4;
            double s;
            switch (d)
            {
                case 0: s = h; if (i < 34) _sq.Add((x, y, s, d)); x += s; w -= s; break;
                case 1: s = w; if (i < 34) _sq.Add((x, y, s, d)); y += s; h -= s; break;
                case 2: s = h; if (i < 34) _sq.Add((x + w - s, y, s, d)); w -= s; break;
                default: s = w; if (i < 34) _sq.Add((x, y + h - s, s, d)); h -= s; break;
            }
        }
        _poleX = x + w / 2; _poleY = y + h / 2;
        // Drehsinn so wählen, dass Quadrat j+1 = Abbild von Quadrat j (Selbstähnlichkeit) → nahtloser Zoom
        double Err(int sign)
        {
            var (x0, y0, s0, _) = _sq[6]; var (x1, y1, s1, _) = _sq[7];
            double cx = x0 + s0 / 2 - _poleX, cy = y0 + s0 / 2 - _poleY;
            double rx = -sign * cy / Phi, ry = sign * cx / Phi;          // Drehung um 90° und Verkleinerung um φ
            return Math.Abs(rx - (x1 + s1 / 2 - _poleX)) + Math.Abs(ry - (y1 + s1 / 2 - _poleY));
        }
        _rotSign = Err(1) < Err(-1) ? 1 : -1;
    }

    protected override bool Animate(double dt)
    {
        // Samen = Fortschritt der Rechnung (gestoppt: fertige Blume)
        double seedsTarget = Running ? 1800 * Math.Clamp(Progress, 0, 1) : 1800;
        bool changed = Math.Abs(seedsTarget - _seeds) > 0.5;
        _seeds += (seedsTarget - _seeds) * Math.Min(1, dt * 4);
        if (!Running) return changed && Sunflower;
        _tau += dt * 0.45;
        _spin += dt * 0.04;
        return true;
    }

    static string FibText(long idx)
    {
        if (idx < 1) return "";
        if (idx <= 92) { long a = 0, b = 1; for (long i = 0; i < idx; i++) (a, b) = (b, a + b); return Fmt.N(a); }
        double lg = idx * Math.Log10(Phi) - Math.Log10(Math.Sqrt(5));
        long e = (long)Math.Floor(lg);
        double m = Math.Pow(10, lg - e);
        return $"{m:0.000}·10^{e}";
    }

    void DrawZoom(DrawingContext dc, double w, double h)
    {
        double area = Math.Min(w * 0.6, w - 200);
        var clip = new Rect(0, 22, area, h - 22);
        dc.PushClip(new RectangleGeometry(clip, 8, 8));
        dc.DrawRectangle(new SolidColorBrush(Viz.Dk(0x0C, 0x0E, 0x12)), null, clip);
        long K = (long)Math.Floor(_tau);
        double fr = _tau - K;
        double cx = clip.X + clip.Width / 2, cy = clip.Y + clip.Height / 2;
        double baseScale = clip.Height * 0.38 * Math.Pow(Phi, -fr);
        double ang = _rotSign * Math.PI / 2 * fr;
        double ca = Math.Cos(ang), sa = Math.Sin(ang);
        Point T(double x, double y)
        {
            double dx = (x - _poleX) * baseScale, dy = (y - _poleY) * baseScale;
            return new Point(cx + dx * ca - dy * sa, cy + dx * sa + dy * ca);
        }
        var gold = new Pen(new SolidColorBrush(Viz.Dk(0xFF, 0xC4, 0x3D)), 2.4); gold.Freeze();
        var goldGlow = new Pen(new SolidColorBrush(Viz.Dk(0x50, 0xFF, 0xB0, 0x30)), 9) { LineJoin = PenLineJoin.Round }; goldGlow.Freeze();
        var edge = new Pen(new SolidColorBrush(Viz.Dk(0x70, 0xFF, 0xFF, 0xFF)), 1); edge.Freeze();
        for (int j = 0; j < _sq.Count; j++)
        {
            var (x, y, s, d) = _sq[j];
            double px = s * baseScale;
            if (px < 1.5) break;
            long idx = _labelBase + K - j;                           // Bezugsquadrat (j = Big) = Wert aus der Rechnung
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(T(x, y), true, true);
                c.LineTo(T(x + s, y), true, false); c.LineTo(T(x + s, y + s), true, false); c.LineTo(T(x, y + s), true, false);
            }
            g.Freeze();
            var col = Viz.Hsv(200 + idx * 29 % 160, 0.55, 0.5);
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x60, col.R, col.G, col.B)), edge, g);
            // Viertelbogen der Spirale
            (double ax, double ay, double a0) = d switch { 0 => (x + s, y + s, 180.0), 1 => (x, y + s, 270.0), 2 => (x, y, 0.0), _ => (x + s, y, 90.0) };
            var arc = new StreamGeometry();
            using (var c = arc.Open())
            {
                for (int k = 0; k <= 16; k++)
                {
                    double a = (a0 + 90.0 * k / 16) * Math.PI / 180;
                    var p = T(ax + s * Math.Cos(a), ay + s * Math.Sin(a));
                    if (k == 0) c.BeginFigure(p, false, false); else c.LineTo(p, true, true);
                }
            }
            arc.Freeze();
            dc.DrawGeometry(null, goldGlow, arc);
            dc.DrawGeometry(null, gold, arc);
            if (px > 34)
            {
                bool live = idx == _live && _liveHead != null;
                string label = live ? (_liveDigits > _liveHead.Length ? _liveHead[..Math.Min(10, _liveHead.Length)] + "…" : _liveHead) : FibText(idx);
                double fs = Math.Clamp(px / 7, 10, 30);
                var t = Viz.Text(this, label, fs, Viz.VText, px > 120);
                if (t.Width < px * 0.9)
                {
                    var m = T(x + s / 2, y + s / 2);
                    dc.DrawText(t, new Point(m.X - t.Width / 2, m.Y - t.Height / 2));
                    if (px > 90)
                    {
                        var ti = Viz.Text(this, live ? $"F({Fmt.N(idx)}) · {Fmt.N(_liveDigits)} Stellen" : $"F({Fmt.N(idx)})", Math.Max(9, fs * 0.45), live ? new SolidColorBrush(Viz.Dk(0xFF, 0xC4, 0x3D)) : Viz.VSub);
                        dc.DrawText(ti, new Point(m.X - ti.Width / 2, m.Y + t.Height / 2));
                    }
                }
            }
        }
        dc.Pop();
        string st = _live >= 0 ? (Running ? $"berechnet gerade F({Fmt.N(_live)})" : $"zuletzt F({Fmt.N(_live)})") : "Start rechnet F(n) – die Spirale zeigt die Werte live";
        dc.DrawText(Viz.Text(this, $"Goldene Spirale – jede Stufe: ×φ und 90° Drehung · {st}", 12, Viz.VSub), new Point(0, 0));
    }

    /// <summary>Phyllotaxis (Vogel-Modell): Samen k bei Winkel k·137,508° und Radius c·√k – wächst von innen nach außen.</summary>
    void DrawSunflower(DrawingContext dc, double w, double h)
    {
        double area = Math.Min(w * 0.6, h - 36);
        double cx = 10 + area / 2, cy = 28 + (h - 36) / 2;
        int n = (int)_seeds;
        const int Max = 1800;
        double c = area / 2 / Math.Sqrt(Max) * 0.98;
        double golden = Math.PI * (3 - Math.Sqrt(5));
        var prime = new HashSet<int>(Primes ?? Array.Empty<int>());
        double pulse = 0.5 + 0.5 * Math.Sin(_tau * 6);
        for (int k = 1; k <= n; k++)
        {
            double r = c * Math.Sqrt(k), a = k * golden + _spin;
            double x = cx + r * Math.Cos(a), y = cy + r * Math.Sin(a);
            bool fibIdx = IsFib(k), isPrime = prime.Contains(k);
            double grow = Math.Clamp((n - k) / 60.0, 0.2, 1);             // frische Samen wachsen noch
            var col = isPrime ? Viz.Dk(0xFF, 0x5A, 0x52) : fibIdx ? Viz.Dk(0xFF, 0xC4, 0x3D) : Viz.Hsv(30 + 40.0 * k / Max, 0.75, 0.55 + 0.4 * k / Max);
            double s = (isPrime || fibIdx ? 1.9 + 0.6 * pulse : 1.0) * (1.2 + 2.2 * Math.Sqrt((double)k / Max)) * grow;
            if (isPrime || fibIdx)
                dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(0x90, col.R, col.G, col.B), Color.FromArgb(0, col.R, col.G, col.B)), null, new Point(x, y), s * 3, s * 3);
            dc.DrawEllipse(new SolidColorBrush(col), null, new Point(x, y), s, s);
        }
        dc.DrawText(Viz.Text(this, $"Sonnenblume: {Fmt.N(n)} Samen im goldenen Winkel 137,5° – daraus entstehen 21, 34, 55 Spiralen" + (Running ? $" · wächst mit der Rechnung ({Progress * 100:0} %)" : ""), 12, Viz.VSub), new Point(0, 0));
        dc.DrawText(Viz.Text(this, "gelb = Fibonacci-Zahlen, rot = Indizes gefundener Fibonacci-Primzahlen", 11, Viz.Muted), new Point(0, h - 16));
    }

    static bool IsFib(int k) { long a = 1, b = 2; while (a < k) (a, b) = (b, a + b); return a == k; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || h < 80) return;
        if (Sunflower) DrawSunflower(dc, w, h); else DrawZoom(dc, w, h);
        DrawRatio(dc, w, h);
    }

    void DrawRatio(DrawingContext dc, double w, double h)
    {
        double px = Math.Min(w * 0.64, w - 190), pw = w - px - 6, py = 40, ph = Math.Max(40, h - 120);
        double phi = Phi;
        dc.DrawText(Viz.Text(this, "F(k+1) / F(k)  →  φ = 1,6180339887…", 12, Viz.VSub), new Point(px, 10));
        dc.DrawLine(Viz.Grid, new Point(px, py + ph / 2), new Point(px + pw, py + ph / 2));
        var line = new StreamGeometry();
        using (var c = line.Open())
        {
            for (int i = 1; i <= 16; i++)
            {
                double ratio = (double)F2(i + 1) / F2(i);
                double yy = py + ph / 2 - (ratio - phi) * ph * 0.9;
                var p = new Point(px + pw * (i - 1) / 15.0, Math.Clamp(yy, py, py + ph));
                if (i == 1) c.BeginFigure(p, false, false); else c.LineTo(p, true, true);
            }
        }
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Viz.Dk(0x2F, 0x9B, 0xFF)), 2), line);
        // wandernder Punkt auf der Kurve
        double tt = (_tau * 0.5) % 15;
        int i0 = (int)tt;
        double r0 = (double)F2(i0 + 2) / F2(i0 + 1), r1 = (double)F2(i0 + 3) / F2(i0 + 2);
        double fy = py + ph / 2 - ((r0 + (r1 - r0) * (tt - i0)) - phi) * ph * 0.9;
        dc.DrawEllipse(new RadialGradientBrush(Viz.Dk(0xFF, 0xFF, 0xFF, 0xFF), Viz.Dk(0, 0x2F, 0x9B, 0xFF)), null,
            new Point(px + pw * tt / 15.0, Math.Clamp(fy, py, py + ph)), 8, 8);
        dc.DrawText(Viz.Text(this, "φ", 13, Viz.VText, true), new Point(px + pw - 12, py + ph / 2 - 20));
        if (Info != "")
        {
            var t = Viz.Text(this, Info, 12, Viz.VSub);
            t.MaxTextWidth = pw;
            dc.DrawText(t, new Point(px, py + ph + 8));
        }
        static long F2(int n) { long a = 0, b = 1; for (int i = 0; i < n; i++) (a, b) = (b, a + b); return a; }
    }
}

/// <summary>
/// Collatz live: links die „Collatz-Koralle“ (jede Folge rückwärts ab 1 als Ast: gerade → Linksknick, ungerade →
/// Rechtsknick; die Zahlen stammen aus dem gerade geprüften Bereich), rechts der Flug des aktuellen Rekordhalters
/// als Hagelkorn-Kurve (log₂ des Werts über den Schritten).
/// </summary>
public sealed class CollatzLive : AnimatedElement
{
    public long From = 1, To = 1_000_000;
    public long Record = 27;
    bool _running;
    public bool Running { get => _running; set { if (value != _running) { _running = value; Wake(); } } }
    readonly GlowBuffer _buf = new();
    readonly Random _rnd = new(5);
    int _paths;
    List<Point> _newest;
    double _newestAge;
    long _flightN, _pendingN;
    bool _shownIdle;
    double[] _flight;
    double _flightT, _flightMax;
    int _flightPeakAt;
    string _flightPeak = "";

    public void Reset() { _buf.Clear(); _paths = 0; _flightN = 0; Wake(); }

    static List<UInt128> Seq(UInt128 n)
    {
        var l = new List<UInt128> { n };
        while (n != 1 && l.Count < 5000) { n = (n & 1) == 0 ? n / 2 : 3 * n + 1; l.Add(n); }
        return l;
    }

    protected override bool Animate(double dt)
    {
        if (ActualWidth < 60 || ActualHeight < 60) return false;
        var (dx, dy) = Dpi();
        int W = (int)(ActualWidth * 0.6 * dx), H = (int)((ActualHeight - 24) * dy);
        if (_buf.Ensure(W, H, dx, dy)) _paths = 0;
        // neue Äste: im Lauf aus dem geprüften Bereich, sonst langsam kleine Zahlen
        int add = Running ? 6 : 0;                                   // gestoppt: nichts wächst mehr
        for (int k = 0; k < add; k++)
        {
            long lo = Running ? Math.Max(2, From) : 2, hi = Running ? Math.Max(lo + 1, To) : 2_000_000;
            long n = lo + (long)(_rnd.NextDouble() * (hi - lo));
            var seq = Seq((UInt128)n);
            seq.Reverse();
            double x = W * 0.42, y = H * 0.98, a = -Math.PI / 2 - 0.55;
            double L0 = H * 0.0105, L = L0;
            var hue = Viz.Hsv(175 + 160 * (Math.Log10(n) % 1.0), 0.75, 1);
            float br = 0.022f;
            var pts = new List<Point>(seq.Count);
            for (int i = 1; i < seq.Count; i++)
            {
                a += (seq[i] & 1) == 0 ? 0.135 : -0.27;
                double nx = x + Math.Cos(a) * L, ny = y + Math.Sin(a) * L;
                _buf.Line((float)x, (float)y, (float)nx, (float)ny, hue.R / 255f * br, hue.G / 255f * br, hue.B / 255f * br);
                pts.Add(new Point(nx / dx, ny / dy + 24));
                x = nx; y = ny;
                L *= 0.986;
            }
            _paths++;
            if (k == add - 1) { _newest = pts; _newestAge = 0; }
        }
        if (add > 0) _buf.Present(2.2f);
        _newestAge += dt;
        // Rekord-Flug: neuer Rekordhalter erst, wenn der laufende Flug gelandet ist
        if (Record != _flightN) _pendingN = Record;
        bool landed = _flight == null || !Running || _flightT > Math.Clamp(_flight.Length / 120.0, 2.5, 6) + 1.0;
        if (_pendingN != 0 && _pendingN != _flightN && landed)
        {
            _flightN = _pendingN; _pendingN = 0;
            var s = Seq((UInt128)Math.Max(1, Record));
            _flight = s.Select(v => Math.Log2((double)v)).ToArray();
            _flightMax = _flight.Max();
            _flightPeakAt = Array.IndexOf(_flight, _flightMax);
            _flightPeak = Fmt.N((long)Math.Min((double)long.MaxValue, (double)s[_flightPeakAt]));
            _flightT = 0;
        }
        if (!Running) { bool first = !_shownIdle; _shownIdle = true; _newest = null; return first; }   // Stillstand
        _shownIdle = false;
        _flightT += dt;
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 60 || h < 60) return;
        double cw = w * 0.6;
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(0x0C, 0x0E, 0x12)), null, new Rect(0, 24, cw, h - 24), 8, 8);
        if (_buf.Bmp != null) dc.DrawImage(_buf.Bmp, new Rect(0, 24, cw, h - 24));
        if (_paths == 0) { var e0 = Viz.Text(this, "Die Koralle wächst beim Start aus den gerade geprüften Zahlen", 13, Viz.Muted); dc.DrawText(e0, new Point((cw - e0.Width) / 2, 24 + (h - 24 - e0.Height) / 2)); }
        if (_newest != null && _newestAge < 0.8 && _newest.Count > 1)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(_newest[0], false, false); c.PolyLineTo(_newest.Skip(1).ToList(), true, false); }
            g.Freeze();
            byte al = (byte)(220 * (1 - _newestAge / 0.8));
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Viz.Dk(al, 0xFF, 0xF0, 0xC0)), 1.4), g);
        }
        var ct = Viz.Text(this, $"Collatz-Koralle · {Fmt.N(_paths)} Folgen als Äste" + (Running ? " (live aus dem geprüften Bereich)" : ""), 12, Viz.VSub);
        ct.MaxTextWidth = cw; ct.MaxLineCount = 1; ct.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(ct, new Point(0, 0));
        // Flug des Rekordhalters
        if (_flight == null || _flight.Length < 2) return;
        double fx = cw + 16, fw = w - fx - 4, top = 44, bot = h - 22;
        int len = _flight.Length;
        double dur = Math.Clamp(len / 120.0, 2.5, 6);
        double prog = Running ? Math.Min(1, _flightT / dur) : 1;         // gestoppt: ganze Bahn, keine Bewegung
        if (Running && _flightT > dur + 2.5) _flightT = 0;                // im Lauf wiederholen
        int shown = Math.Max(1, (int)(prog * (len - 1)));
        Point P(int i) => new(fx + fw * i / (len - 1), bot - (bot - top) * _flight[i] / Math.Max(1, _flightMax));
        dc.DrawLine(Viz.Grid, new Point(fx, bot), new Point(fx + fw, bot));
        var geo = new StreamGeometry();
        using (var c = geo.Open())
        {
            c.BeginFigure(P(0), false, false);
            var pts = new List<Point>(shown);
            for (int i = 1; i <= shown; i++) pts.Add(P(i));
            c.PolyLineTo(pts, true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Viz.Dk(0x50, 0x5C, 0xD0, 0xFF)), 6), geo);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Viz.Dk(0x5C, 0xD0, 0xFF)), 1.6), geo);
        var head = P(shown);
        dc.DrawEllipse(new RadialGradientBrush(Viz.Dk(0xFF, 0xFF, 0xFF, 0xFF), Viz.Dk(0, 0x5C, 0xD0, 0xFF)), null, head, 10, 10);
        if (shown >= _flightPeakAt)
        {
            var pk = P(_flightPeakAt);
            dc.DrawEllipse(new SolidColorBrush(Viz.Dk(0xFF, 0xC4, 0x3D)), null, pk, 3.5, 3.5);
            var t = Viz.Text(this, "Gipfel " + _flightPeak, 11, new SolidColorBrush(Viz.Dk(0xFF, 0xC4, 0x3D)));
            dc.DrawText(t, new Point(Math.Min(pk.X + 6, w - t.Width - 2), Math.Max(top - 16, pk.Y - 16)));
        }
        if (prog >= 1)
        {
            var t = Viz.Text(this, "landet bei 1 ✓", 12, new SolidColorBrush(Viz.Dk(0x34, 0xC7, 0x7B)), true);
            dc.DrawText(t, new Point(fx + fw - t.Width, bot - t.Height - 2));
        }
        dc.DrawText(Viz.Text(this, $"Flug von n = {Fmt.N(_flightN)}: {len - 1} Schritte", 12, Viz.VSub), new Point(fx, 0));
        dc.DrawText(Viz.Text(this, "Höhe = log₂(Wert) · aktueller Rekordhalter", 11, Viz.Muted), new Point(fx, 18));
        var sx = Viz.Text(this, "Schritt →", 10.5, Viz.Muted);
        dc.DrawText(sx, new Point(fx + fw - sx.Width, bot + 3));
    }
}
