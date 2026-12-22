using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrimSieb.Core;

namespace PrimSieb.Ui;

static class Viz
{
    // Farben und Schrift kommen aus dem Design (Theme) – beim Umschalten werden alle Grafiken neu gezeichnet
    static Theme Th => Theme.Current ?? Theme.Nebel;
    static Theme _cached;
    static Typeface _face, _bold;
    static Brush _sub, _muted, _text, _vizText, _vizSub;
    static Pen _grid;
    static void Sync()
    {
        if (_cached == Th) return;
        _cached = Th;
        var ff = new FontFamily(Th.UiFont);
        _face = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _bold = new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        _sub = Theme.Brush(Th.Sub); _muted = Theme.Brush(Th.Muted); _text = Theme.Brush(Th.Text);
        _vizText = Theme.Brush(Th.VizText); _vizSub = Theme.Brush(Th.VizSub);
        _grid = Theme.Pen(Th.Grid, 1);
    }
    public static Typeface Face { get { Sync(); return _face; } }
    /// <summary>Text auf Kartenflächen.</summary>
    public static Brush Sub { get { Sync(); return _sub; } }
    public static Brush Muted { get { Sync(); return _muted; } }
    public static Brush Text0 { get { Sync(); return _text; } }
    /// <summary>Text auf den „Bildschirmen“ der Visualisierungen.</summary>
    public static Brush VText { get { Sync(); return _vizText; } }
    public static Brush VSub { get { Sync(); return _vizSub; } }
    public static Pen Grid { get { Sync(); return _grid; } }
    public static Theme T => Th;
    public static Typeface BoldFace { get { Sync(); return _bold; } }

    public static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    // ---- Farben der „Bildschirme“ (Hardware-Pläne, Mathe-Bilder): ursprünglich für das dunkle Grund-Design gewählt,
    //      werden sie hier ins aktuelle Design übertragen – Graustufen über ihre Helligkeit auf die Flächen des Designs,
    //      Platinengrün, Leiterbahn-Gold und Bedeutungsfarben (Lesen, Schreiben …) auf ihre Gegenstücke.
    static readonly Dictionary<(Theme, uint), Color> _dk = new();
    public static Color Dk(byte r, byte g, byte b) => Dk(255, r, g, b);
    public static Color Dk(byte a, byte r, byte g, byte b)
    {
        var t = Th;
        if (t == Theme.Nebel) return Color.FromArgb(a, r, g, b);
        uint key = (uint)(r << 16 | g << 8 | b);
        if (!_dk.TryGetValue((t, key), out var c)) _dk[(t, key)] = c = MapDark(t, Color.FromRgb(r, g, b));
        return Color.FromArgb(a, c.R, c.G, c.B);
    }
    public static SolidColorBrush DkB(byte r, byte g, byte b) => new(Dk(r, g, b));

    static double Lum(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
    static Color MapDark(Theme t, Color c)
    {
        var n = Theme.Nebel;
        int mx = Math.Max(c.R, Math.Max(c.G, c.B)), mn = Math.Min(c.R, Math.Min(c.G, c.B));
        double sat = mx == 0 ? 0 : (mx - mn) / (double)mx, L = Lum(c);
        bool Near(Color a, double tol) => Math.Abs(a.R - c.R) + Math.Abs(a.G - c.G) + Math.Abs(a.B - c.B) < tol;
        // Platine, Bahnen, Leiterbahnen
        if (c.G > c.R + 10 && c.G >= c.B && L < 0.25) return Theme.Mix(t.Board, t.BoardLine, Math.Clamp((L - 0.08) * 1.5, 0, 0.35));
        if (Near(Color.FromRgb(0x60, 0xB0, 0x90), 90) || Near(Color.FromRgb(0x80, 0xD0, 0xA8), 60)) return t.BoardLine;
        if (Near(Color.FromRgb(0xC8, 0xA0, 0x40), 60) || Near(Color.FromRgb(0xB8, 0x92, 0x38), 60)) return t.Trace;
        if (sat < 0.28 || mx - mn < 40)      // dunkle Töne sind relativ „bunt“, aber praktisch grau
        {
            // Graustufe: zwischen den Ankern des Grund-Designs auf die des aktuellen Designs übertragen
            (double l, Color to)[] anchors =
            {
                (0, t.VizBg), (Lum(n.VizBg), t.VizBg), (Lum(n.VizPanel), t.VizPanel), (Lum(n.VizPanel2), t.VizPanel2),
                (Lum(n.VizSub), t.VizSub), (1, t.VizText),
            };
            for (int i = 1; i < anchors.Length; i++)
                if (L <= anchors[i].l)
                {
                    double f = (L - anchors[i - 1].l) / Math.Max(1e-6, anchors[i].l - anchors[i - 1].l);
                    return Theme.Mix(anchors[i - 1].to, anchors[i].to, Math.Clamp(f, 0, 1));
                }
            return t.VizText;
        }
        return Theme.Map(c);
    }
    static Pen FreezePen(Pen p) { p.Freeze(); return p; }

    public static FormattedText Text(Visual v, string s, double size, Brush b, bool bold = false) =>
        new(Loc.T(s), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            bold ? BoldFace : Face,
            size, b, VisualTreeHelper.GetDpi(v).PixelsPerDip);

    public static Color Hsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    public static void Empty(DrawingContext dc, Visual v, double w, double h, string msg)
    {
        var t = Text(v, msg, 13, Muted);
        dc.DrawText(t, new Point((w - t.Width) / 2, (h - t.Height) / 2));
    }
}

/// <summary>Balkendiagramm (π-Ziffernhäufigkeit, Collatz-Verteilung).</summary>
public sealed class BarChart : FrameworkElement
{
    double[] _v = Array.Empty<double>();
    string[] _labels;
    public string Title { get; set; } = "";
    public Color BarColor { get; set; } = Color.FromRgb(0x2F, 0x9B, 0xFF);
    public double? Reference { get; set; }       // z. B. erwartete Gleichverteilung
    public string XLabel { get; set; } = "";

    public void Set(double[] values, string[] labels = null) { _v = values; _labels = labels; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        dc.DrawText(Viz.Text(this, Title, 12, Viz.Sub), new Point(0, 0));
        if (_v.Length == 0) { Viz.Empty(dc, this, w, h, "Noch keine Daten"); return; }
        double top = 22, bottom = h - (_labels != null ? 20 : 16), left = 0, right = w;
        double max = Math.Max(_v.Max(), Reference ?? 0) * 1.1;
        if (max <= 0) max = 1;
        int n = _v.Length;
        double bw = (right - left) / n;
        var bc = Theme.Map(BarColor);
        var brush = new LinearGradientBrush(bc, Color.FromArgb(0x90, bc.R, bc.G, bc.B), 90);
        for (int i = 0; i < n; i++)
        {
            double bh = (bottom - top) * _v[i] / max;
            dc.DrawRoundedRectangle(brush, null, new Rect(left + i * bw + bw * 0.12, bottom - bh, Math.Max(1, bw * 0.76), bh), bw > 12 ? 3 : 0, bw > 12 ? 3 : 0);
            if (_labels != null && (n <= 20 || i % (n / 10) == 0))
            {
                var t = Viz.Text(this, _labels[i], 11, Viz.Sub);
                dc.DrawText(t, new Point(left + i * bw + (bw - t.Width) / 2, bottom + 3));
            }
        }
        if (Reference is double r)
        {
            double y = bottom - (bottom - top) * r / max;
            dc.DrawLine(new Pen(Viz.Text0, 1) { DashStyle = DashStyles.Dash }, new Point(left, y), new Point(right, y));
        }
        if (XLabel != "")
        {
            var t = Viz.Text(this, XLabel, 11, Viz.Muted);
            dc.DrawText(t, new Point(right - t.Width, 2));
        }
    }
}

/// <summary>
/// Live-Ansicht der N-Körper-Simulation mit frei beweglicher 3D-Kamera.
/// Links ziehen = um das Ziel drehen, Mausrad drücken + ziehen = umschauen, rechts ziehen = verschieben, Rad = zoomen,
/// WASD / Pfeiltasten = fliegen, Q/E (oder Bild↓/Bild↑) = runter/hoch, Shift = schneller, Doppelklick = zurück.
/// Gezeichnet wird auf der GPU (StarRenderer), ohne OpenCL auf der CPU.
/// </summary>
public sealed class NBodyView : FrameworkElement
{
    WriteableBitmap _bmp;
    byte[] _frame;
    float[] _pos, _vel;
    int _n;
    public double Yaw = 0.5, Pitch = 0.45, Distance = 34;
    double _tx, _ty, _tz;
    double _vx, _vy, _vz;                     // Fluggeschwindigkeit der Kamera
    public bool AutoRotate = true;
    public string Label = "";
    public int ColorMode;                     // 0 Galaxie, 1 Geschwindigkeit, 2 heißes Gas
    public double Trail = 0.6;                // 0 = keine Spuren, 0,95 = lange Spuren
    public bool Glow = true;
    public string DeviceKey = "";
    Point _last;
    bool _drag, _pan, _look;
    StarRenderer _gpu;
    bool _gpuTried, _dirty, _hooked;
    int _idle;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _lastT, _fpsT;
    int _fpsFrames;
    public double Fps;
    float[] _pP, _pF;                         // Kamera des letzten Bildes (bewegt → keine Spuren)

    public NBodyView()
    {
        Focusable = true;
        Cursor = System.Windows.Input.Cursors.SizeAll;
        ClipToBounds = true;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && !_hooked) { CompositionTarget.Rendering += OnFrame; _hooked = true; }
            else if (!IsVisible && _hooked) { CompositionTarget.Rendering -= OnFrame; _hooked = false; }
        };
    }

    public void Reset() { Yaw = 0.5; Pitch = 0.45; Distance = 34; _tx = _ty = _tz = 0; _vx = _vy = _vz = 0; AutoRotate = true; Redraw(); }

    /// <summary>Neue Positionen übernehmen (UI-Thread). Mit GPU sofort hochladen, sonst kopieren.</summary>
    public void SetData(float[] pos, float[] vel, int n)
    {
        EnsureGpu();
        if (_gpu != null)
        {
            try { _gpu.Upload(pos, vel, n); _n = n; _pos = pos; _vel = vel; _dirty = true; return; }
            catch { _gpu.Dispose(); _gpu = null; }
        }
        if (_pos == null || _pos.Length != pos.Length) { _pos = new float[pos.Length]; _vel = new float[vel.Length]; }
        Array.Copy(pos, _pos, pos.Length); Array.Copy(vel, _vel, vel.Length);
        _n = n; _dirty = true;
    }

    void EnsureGpu()
    {
        if (_gpuTried) return;
        _gpuTried = true;
        try
        {
            if (ClDevice.Listing().Count == 0) return;
            var dev = ClDevice.Find(DeviceKey);
            if (dev != null) _gpu = new StarRenderer(dev);
        }
        catch { _gpu = null; }
    }

    static bool IsMoveKey(System.Windows.Input.Key k) => k is System.Windows.Input.Key.W or System.Windows.Input.Key.A or System.Windows.Input.Key.S or System.Windows.Input.Key.D
        or System.Windows.Input.Key.Q or System.Windows.Input.Key.E or System.Windows.Input.Key.Up or System.Windows.Input.Key.Down
        or System.Windows.Input.Key.Left or System.Windows.Input.Key.Right or System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown or System.Windows.Input.Key.Space;

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (IsMoveKey(e.Key)) { e.Handled = true; AutoRotate = false; }      // nicht zum nächsten Bedienelement springen
    }

    protected override void OnMouseDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2 && e.ChangedButton == System.Windows.Input.MouseButton.Left) { Reset(); return; }
        _last = e.GetPosition(this);
        _drag = e.ChangedButton == System.Windows.Input.MouseButton.Left;
        _pan = e.ChangedButton == System.Windows.Input.MouseButton.Right;
        _look = e.ChangedButton == System.Windows.Input.MouseButton.Middle;
        if (_look) Cursor = System.Windows.Input.Cursors.ScrollAll;
        AutoRotate = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        _drag = _pan = _look = false;
        Cursor = System.Windows.Input.Cursors.SizeAll;
        ReleaseMouseCapture();
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        if (!_drag && !_pan && !_look) return;
        var p = e.GetPosition(this);
        double dx = p.X - _last.X, dy = p.Y - _last.Y;
        _last = p;
        if (_drag)
        {
            Yaw -= dx * 0.008;
            Pitch = Math.Clamp(Pitch + dy * 0.008, -1.55, 1.55);
        }
        else if (_look)
        {
            // Umschauen: Kamera bleibt stehen, nur die Blickrichtung dreht sich
            var (f0, _, _) = Basis();
            double px = _tx - f0[0] * Distance, py = _ty - f0[1] * Distance, pz = _tz - f0[2] * Distance;
            Yaw += dx * 0.004;
            Pitch = Math.Clamp(Pitch + dy * 0.004, -1.55, 1.55);
            var (f1, _, _) = Basis();
            _tx = px + f1[0] * Distance; _ty = py + f1[1] * Distance; _tz = pz + f1[2] * Distance;
        }
        else
        {
            var (_, r, u) = Basis();
            double k = Distance * 0.0015;
            _tx -= (r[0] * dx - u[0] * dy) * k; _ty -= (r[1] * dx - u[1] * dy) * k; _tz -= (r[2] * dx - u[2] * dy) * k;
        }
        _dirty = true;
    }

    protected override void OnMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
    {
        Distance = Math.Clamp(Distance * Math.Pow(0.88, e.Delta / 120.0), 0.3, 400);
        _dirty = true;
    }

    (double[] f, double[] r, double[] u) Basis()
    {
        double cp = Math.Cos(Pitch), sp = Math.Sin(Pitch);
        var f = new[] { -cp * Math.Cos(Yaw), -sp, -cp * Math.Sin(Yaw) };
        var r = new[] { -f[2], 0.0, f[0] };
        double l = Math.Sqrt(r[0] * r[0] + r[2] * r[2]);
        r[0] /= l; r[2] /= l;
        var u = new[] { r[1] * f[2] - r[2] * f[1], r[2] * f[0] - r[0] * f[2], r[0] * f[1] - r[1] * f[0] };
        return (f, r, u);
    }

    /// <summary>Jede Bildschirmaktualisierung: Tasten auswerten, Kamera bewegen, bei Bedarf neu zeichnen.</summary>
    void OnFrame(object sender, EventArgs e)
    {
        double t = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(t - _lastT, 0, 0.1);
        _lastT = t;
        bool moving = false;
        var win = Window.GetWindow(this);
        if (win != null && win.IsActive && (IsKeyboardFocusWithin || IsMouseOver))
        {
            static bool K(System.Windows.Input.Key k) => System.Windows.Input.Keyboard.IsKeyDown(k);
            double fwd = (K(System.Windows.Input.Key.W) ? 1 : 0) - (K(System.Windows.Input.Key.S) ? 1 : 0);
            double side = (K(System.Windows.Input.Key.D) || K(System.Windows.Input.Key.Right) ? 1 : 0) - (K(System.Windows.Input.Key.A) || K(System.Windows.Input.Key.Left) ? 1 : 0);
            double up = (K(System.Windows.Input.Key.E) || K(System.Windows.Input.Key.Up) || K(System.Windows.Input.Key.PageUp) || K(System.Windows.Input.Key.Space) ? 1 : 0)
                      - (K(System.Windows.Input.Key.Q) || K(System.Windows.Input.Key.Down) || K(System.Windows.Input.Key.PageDown) ? 1 : 0);
            double speed = Math.Max(Distance, 3) * 0.9 * (K(System.Windows.Input.Key.LeftShift) || K(System.Windows.Input.Key.RightShift) ? 3.5 : 1);
            var (f, r, u) = Basis();
            double wx = (f[0] * fwd + r[0] * side + u[0] * up) * speed, wy = (f[1] * fwd + r[1] * side + u[1] * up) * speed, wz = (f[2] * fwd + r[2] * side + u[2] * up) * speed;
            double a = Math.Min(1, dt * 7);
            _vx += (wx - _vx) * a; _vy += (wy - _vy) * a; _vz += (wz - _vz) * a;
            if (fwd != 0 || side != 0 || up != 0) AutoRotate = false;
        }
        else { double a = Math.Min(1, dt * 7); _vx -= _vx * a; _vy -= _vy * a; _vz -= _vz * a; }
        double vl = Math.Sqrt(_vx * _vx + _vy * _vy + _vz * _vz);
        if (vl > 1e-3 * Distance) { _tx += _vx * dt; _ty += _vy * dt; _tz += _vz * dt; moving = true; }
        if (AutoRotate && _pos != null) { Yaw += 0.12 * dt; moving = true; }
        if (_pos == null) return;
        if (_dirty || moving || _drag || _look || _pan) _idle = 0; else _idle++;
        if (_idle < 90) Redraw();                                  // danach steht das Bild (Spuren sind ausgeklungen)
        _dirty = false;
        _fpsFrames++;
        if (t - _fpsT >= 0.5) { Fps = _fpsFrames / (t - _fpsT); _fpsT = t; _fpsFrames = 0; }
    }

    public void Redraw()
    {
        if (_pos == null) { InvalidateVisual(); return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = Math.Max(64, (int)(ActualWidth * dpi.DpiScaleX)), h = Math.Max(64, (int)(ActualHeight * dpi.DpiScaleY));
        bool resized = false;
        if (_bmp == null || _bmp.PixelWidth != w || _bmp.PixelHeight != h)
        {
            _bmp = new WriteableBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Bgra32, null);
            _frame = new byte[w * h * 4];
            _acc = null;
            resized = true;
        }
        var (f, r, u) = Basis();
        double cx = _tx - f[0] * Distance, cy = _ty - f[1] * Distance, cz = _tz - f[2] * Distance;
        float[] P = { (float)cx, (float)cy, (float)cz }, F = F3(f), R = F3(r), U = F3(u);
        // Bewegt sich die Kamera, werden keine Spuren gezeichnet (sonst verschmiert das Bild); Spuren nur bei stehender Kamera.
        bool camMoved = _pP != null && (Math.Abs(P[0] - _pP[0]) + Math.Abs(P[1] - _pP[1]) + Math.Abs(P[2] - _pP[2]) > 1e-5 * Distance
                                        || Math.Abs(F[0] - _pF[0]) + Math.Abs(F[1] - _pF[1]) + Math.Abs(F[2] - _pF[2]) > 1e-5);
        _pP = P; _pF = F;
        float keep = camMoved || resized ? 0f : (float)Math.Clamp(Trail, 0, 0.97);
        if (_gpu != null)
        {
            // Helligkeit so, dass das Bild mit und ohne Spuren gleich hell ist (Summe der Nachleucht-Reihe = 1/(1 − keep))
            float gain = (float)(Math.Clamp(9000.0 / Math.Max(1, _n), 0.02, 2.5) * (1 - keep));
            try
            {
                var cam = new StarRenderer.Cam { P = P, F = F, R = R, U = U };
                _gpu.Render(cam, cam, false, w, h, _frame, (float)(h * 0.9), gain, (float)(Distance * Distance), ColorMode, keep, Glow, 0.006f, 1.0f);
                _bmp.WritePixels(new Int32Rect(0, 0, w, h), _frame, w * 4, 0);
            }
            catch { _gpu.Dispose(); _gpu = null; }
            InvalidateVisual();
            return;
        }
        RedrawCpu(w, h, resized, f, r, u, cx, cy, cz, keep);
    }

    static float[] F3(double[] a) => new[] { (float)a[0], (float)a[1], (float)a[2] };

    // ------------------------------------------------------------------ CPU-Ersatz (ohne OpenCL)
    float[] _acc, _small, _tmp;
    float[] _bgStars;
    static readonly (float r, float g, float b)[] GroupColors =
    {
        (1.0f, 0.55f, 0.25f), (0.35f, 0.65f, 1.0f), (0.55f, 1.0f, 0.55f), (1.0f, 0.4f, 0.85f), (1.0f, 0.9f, 0.45f), (1.0f, 1.0f, 1.0f),
    };

    void RedrawCpu(int w, int h, bool resized, double[] f, double[] r, double[] u, double cx, double cy, double cz, float keep)
    {
        if (_acc == null || _acc.Length != w * h * 3) { _acc = new float[w * h * 3]; resized = true; }
        if (keep <= 0.001f || resized) Array.Clear(_acc);
        else
        {
            var acc = _acc;
            System.Threading.Tasks.Parallel.For(0, h, y => { int o = y * w * 3; for (int k = 0; k < w * 3; k++) acc[o + k] *= keep; });
        }
        double focal = h * 0.9;
        float gain = (float)Math.Clamp(9000.0 / _n, 0.03, 2.5) * (1 - keep);
        var pos = _pos; var vel = _vel;
        for (int i = 0; i < _n; i++)
        {
            double x = pos[4 * i] - cx, y = pos[4 * i + 1] - cy, z = pos[4 * i + 2] - cz;
            double depth = x * f[0] + y * f[1] + z * f[2];
            if (depth < 0.05) continue;
            double sx = w / 2.0 + focal * (x * r[0] + y * r[1] + z * r[2]) / depth - 0.5;
            double sy = h / 2.0 - focal * (x * u[0] + y * u[1] + z * u[2]) / depth - 0.5;
            int px = (int)Math.Floor(sx), py = (int)Math.Floor(sy);
            if (px < 0 || py < 0 || px >= w - 1 || py >= h - 1) continue;
            float k = gain * (float)Math.Clamp(Distance * Distance / (depth * depth), 0.15, 8.0);
            if (pos[4 * i + 3] > 0.05f) k *= 25;
            float cr, cg, cb;
            if (ColorMode == 1)
            {
                double v = Math.Sqrt(vel[4 * i] * vel[4 * i] + vel[4 * i + 1] * vel[4 * i + 1] + vel[4 * i + 2] * vel[4 * i + 2]);
                var c = Viz.Hsv(240 - 240 * Math.Clamp(v / 1.2, 0, 1), 0.85, 1);
                cr = c.R / 255f; cg = c.G / 255f; cb = c.B / 255f;
            }
            else if (ColorMode == 2) { cr = 1.0f; cg = 0.45f; cb = 0.15f; }
            else { var gc = GroupColors[Math.Clamp((int)vel[4 * i + 3], 0, GroupColors.Length - 1)]; cr = gc.r; cg = gc.g; cb = gc.b; }
            float fx = (float)(sx - px), fy = (float)(sy - py);
            float w00 = (1 - fx) * (1 - fy) * k, w10 = fx * (1 - fy) * k, w01 = (1 - fx) * fy * k, w11 = fx * fy * k;
            int o = (py * w + px) * 3, o2 = o + w * 3;
            _acc[o] += cr * w00; _acc[o + 1] += cg * w00; _acc[o + 2] += cb * w00;
            _acc[o + 3] += cr * w10; _acc[o + 4] += cg * w10; _acc[o + 5] += cb * w10;
            _acc[o2] += cr * w01; _acc[o2 + 1] += cg * w01; _acc[o2 + 2] += cb * w01;
            _acc[o2 + 3] += cr * w11; _acc[o2 + 4] += cg * w11; _acc[o2 + 5] += cb * w11;
        }
        int sw = w / 4, sh = h / 4;
        if (Glow)
        {
            if (_small == null || _small.Length != sw * sh * 3) { _small = new float[sw * sh * 3]; _tmp = new float[sw * sh * 3]; }
            Array.Clear(_small);
            for (int y = 0; y < sh * 4; y++)
                for (int x = 0; x < sw * 4; x++)
                {
                    int o = (y * w + x) * 3, s = ((y >> 2) * sw + (x >> 2)) * 3;
                    _small[s] += _acc[o]; _small[s + 1] += _acc[o + 1]; _small[s + 2] += _acc[o + 2];
                }
            for (int pass = 0; pass < 2; pass++) { Blur(_small, _tmp, sw, sh, true); Blur(_tmp, _small, sw, sh, false); }
        }
        if (_bgStars == null || _bgStars.Length != w * h)
        {
            _bgStars = new float[w * h];
            var rnd = new Random(99);
            for (int k = 0; k < w * h / 900; k++) _bgStars[rnd.Next(w * h)] = (float)(0.04 + 0.12 * Math.Pow(rnd.NextDouble(), 3));
        }
        _bmp.Lock();
        unsafe
        {
            byte* p = (byte*)_bmp.BackBuffer;
            int stride = _bmp.BackBufferStride;
            bool glow = Glow;
            var acc = _acc; var small = _small; var bg = _bgStars;
            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                byte* q = p + y * stride;
                int o = y * w * 3;
                // Leuchten bilinear aus der ¼-Auflösung (keine Treppen)
                float gy = Math.Clamp((y + 0.5f) / 4f - 0.5f, 0, sh - 1);
                int y0 = (int)gy, y1 = Math.Min(y0 + 1, sh - 1); float ty = gy - y0;
                for (int x = 0; x < w; x++, o += 3, q += 4)
                {
                    float r0 = acc[o], g0 = acc[o + 1], b0 = acc[o + 2];
                    if (glow && sw > 1 && sh > 1)
                    {
                        float gx = Math.Clamp((x + 0.5f) / 4f - 0.5f, 0, sw - 1);
                        int x0 = (int)gx, x1 = Math.Min(x0 + 1, sw - 1); float tx = gx - x0;
                        for (int c = 0; c < 3; c++)
                        {
                            float v = (small[(y0 * sw + x0) * 3 + c] * (1 - tx) + small[(y0 * sw + x1) * 3 + c] * tx) * (1 - ty)
                                    + (small[(y1 * sw + x0) * 3 + c] * (1 - tx) + small[(y1 * sw + x1) * 3 + c] * tx) * ty;
                            if (c == 0) r0 += v * 0.09f; else if (c == 1) g0 += v * 0.09f; else b0 += v * 0.09f;
                        }
                    }
                    float bgv = bg[y * w + x];
                    r0 += bgv; g0 += bgv; b0 += bgv * 1.2f;
                    q[0] = (byte)Math.Max(10, (int)(255 * (1 - MathF.Exp(-b0))));
                    q[1] = (byte)Math.Max(9, (int)(255 * (1 - MathF.Exp(-g0))));
                    q[2] = (byte)Math.Max(8, (int)(255 * (1 - MathF.Exp(-r0))));
                    q[3] = 255;
                }
            });
        }
        _bmp.AddDirtyRect(new Int32Rect(0, 0, w, h));
        _bmp.Unlock();
        InvalidateVisual();
    }

    /// <summary>5-Punkt-Boxfilter horizontal oder vertikal.</summary>
    static void Blur(float[] src, float[] dst, int w, int h, bool horizontal)
    {
        System.Threading.Tasks.Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                {
                    float s = 0;
                    for (int k = -2; k <= 2; k++)
                    {
                        int xx = horizontal ? Math.Clamp(x + k, 0, w - 1) : x, yy = horizontal ? y : Math.Clamp(y + k, 0, h - 1);
                        s += src[(yy * w + xx) * 3 + c];
                    }
                    dst[(y * w + x) * 3 + c] = s / 5f;
                }
        });
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(10, 12, 14)), null, new Rect(0, 0, w, h), 6, 6);
        if (_bmp != null) dc.DrawImage(_bmp, new Rect(0, 0, w, h));
        else Viz.Empty(dc, this, w, h, "Simulation startet mit „Start“");
        if (_pos != null)
        {
            var info = Viz.Text(this, $"{Label}  ·  {Fps:0} FPS  ·  {(_gpu != null ? "GPU-Rendering" : "CPU-Rendering")}", 12, Brushes.White);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), null, new Rect(8, 56, info.Width + 12, info.Height + 6), 4, 4);
            dc.DrawText(info, new Point(14, 59));
        }
        var hint = Viz.Text(this, "Links ziehen: drehen · Mausrad drücken: umschauen · rechts: verschieben · Rad: zoomen · WASD/Pfeile: fliegen · Q/E: runter/hoch · Shift: schneller", 11, Viz.Muted);
        hint.MaxTextWidth = Math.Max(50, w - 20);
        dc.DrawText(hint, new Point(10, h - hint.Height - 6));
    }
}
