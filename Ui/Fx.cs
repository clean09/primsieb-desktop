using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PrimSieb.Ui;

/// <summary>
/// Übergangs-Ebene hinter allen Seiten: beim Seitenwechsel ein kurzer Effekt im Stil des Designs – Warp-Sterne (Nebel),
/// goldene Sternspuren (Observatorium), Abtastzeile über dem Raster (Labor), Haarlinien-Wischer (Papier, Studio).
/// Zeichnet nur während der ≈ 0,8 s, danach nichts (keine Last).
/// </summary>
public sealed class TransitionFx : FrameworkElement
{
    readonly FrameHook _hook;
    readonly System.Diagnostics.Stopwatch _sw = new();
    int _dir = 1;
    const double Dur = 0.85;
    readonly (double x, double y, double z, double s)[] _p;

    public TransitionFx()
    {
        IsHitTestVisible = false;
        _hook = new FrameHook(() => { if (_sw.Elapsed.TotalSeconds > Dur) { _hook.On = false; _sw.Reset(); } InvalidateVisual(); });
        var r = new Random(5);
        _p = Enumerable.Range(0, 170).Select(_ => (r.NextDouble(), r.NextDouble(), 0.2 + r.NextDouble() * 0.8, r.NextDouble())).ToArray();
    }

    public void Fire(int dir)
    {
        if (!Motion.Full) return;
        _dir = dir == 0 ? 1 : dir;
        _sw.Restart();
        _hook.On = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_sw.IsRunning) return;
        double w = ActualWidth, h = ActualHeight, t = _sw.Elapsed.TotalSeconds / Dur;
        if (t >= 1 || w < 10) return;
        var th = Theme.Current ?? Theme.Nebel;
        double env = Math.Sin(Math.PI * Math.Min(1, t * 1.15));          // an- und abschwellen
        double speed = 1 - Math.Pow(1 - t, 3);
        switch (th.Backdrop)
        {
            case Backdrop.Space:
            case Backdrop.Astrolabe:
            {
                // Sterne ziehen als Striche gegen die Fahrtrichtung vorbei (vom Fluchtpunkt weg)
                var col = th.Backdrop == Backdrop.Astrolabe ? th.AccentHi : Colors.White;
                var c = new Point(w * 0.55, _dir > 0 ? h * 0.15 : h * 0.85);
                foreach (var (x, y, z, s) in _p)
                {
                    var p0 = new Point(x * w, y * h);
                    var v = p0 - c;
                    double len = (18 + 160 * z) * env;
                    var dirv = v / Math.Max(1, v.Length);
                    var a = p0 + dirv * (speed * 140 * z);
                    var b = a + dirv * len;
                    dc.DrawLine(Theme.Pen(Theme.A(col, (byte)(env * (60 + 150 * s))), 0.6 + 1.4 * z * z), a, b);
                }
                break;
            }
            case Backdrop.Ulam:
            {
                // Abtastzeile mit Nachleuchten, Raster blitzt kurz auf
                double y = _dir > 0 ? speed * h : (1 - speed) * h;
                var g = new LinearGradientBrush(Theme.A(th.Accent, 0), Theme.A(th.Accent, (byte)(140 * env)), _dir > 0 ? 90 : 270);
                dc.DrawRectangle(g, null, new Rect(0, _dir > 0 ? y - 140 : y, w, 140));
                dc.DrawRectangle(Theme.Brush(th.AccentHi, (byte)(230 * env)), null, new Rect(0, y - 1, w, 2));
                var gp = Theme.Pen(Theme.A(th.Accent, (byte)(40 * env)), 1);
                for (double x = 0; x < w; x += 32) dc.DrawLine(gp, new Point(x, 0), new Point(x, h));
                for (double yy = 0; yy < h; yy += 32) dc.DrawLine(gp, new Point(0, yy), new Point(w, yy));
                var lab = new FormattedText($"SCAN {(int)(speed * 100):00} %", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(th.MonoFont), 11, Theme.Brush(th.AccentHi, (byte)(220 * env)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(lab, new Point(w - lab.Width - 20, Math.Clamp(y - 18, 4, h - 20)));
                break;
            }
            default:
            {
                // Haarlinien-Wischer: drei feine Linien laufen versetzt über die Seite
                for (int k = 0; k < 3; k++)
                {
                    double tk = Math.Clamp(t * 1.4 - k * 0.12, 0, 1);
                    double e2 = 1 - Math.Pow(1 - tk, 4);
                    double y = _dir > 0 ? e2 * h : (1 - e2) * h;
                    var col = k == 1 && th.Pop != null ? th.Pop.Value : th.Text;
                    dc.DrawRectangle(Theme.Brush(col, (byte)(Math.Sin(Math.PI * tk) * (k == 1 ? 255 : 90))), null, new Rect(0, y, w, k == 1 ? 3 : 1));
                }
                break;
            }
        }
    }
}

/// <summary>Eckklammern wie in einem Sucher (HUD) um Bildausschnitte – Farbe aus dem Design, fahren beim Erscheinen auseinander.</summary>
public sealed class CornerFrame : FrameworkElement
{
    public string Label { get; set; } = "";
    double _open = 1;

    public CornerFrame()
    {
        IsHitTestVisible = false;
        Theme.Changed += InvalidateVisual;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible || !Motion.Full) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var hook = default(FrameHook);
            hook = new FrameHook(() =>
            {
                double t = Math.Min(1, sw.Elapsed.TotalSeconds / 0.9);
                _open = 1 - Math.Pow(1 - t, 5);
                InvalidateVisual();
                if (t >= 1) hook.On = false;
            });
            _open = 0; hook.On = true;
        };
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40) return;
        var th = Theme.Current ?? Theme.Nebel;
        double m = 10 + (1 - _open) * 40, L = 22;
        var pen = Theme.Pen(Theme.A(th.Backdrop == Backdrop.Space ? Colors.White : th.AccentHi, (byte)(170 * _open)), 1.4);
        void C(double x, double y, double sx, double sy)
        {
            dc.DrawLine(pen, new Point(x, y), new Point(x + sx * L, y));
            dc.DrawLine(pen, new Point(x, y), new Point(x, y + sy * L));
        }
        C(m, m, 1, 1); C(w - m, m, -1, 1); C(m, h - m, 1, -1); C(w - m, h - m, -1, -1);
        // kleine Fadenkreuz-Marke in der Mitte oben und unten
        dc.DrawLine(pen, new Point(w / 2 - 6, m), new Point(w / 2 + 6, m));
        dc.DrawLine(pen, new Point(w / 2 - 6, h - m), new Point(w / 2 + 6, h - m));
        if (Label != "")
        {
            var ft = new FormattedText(Loc.T(Label), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(th.MonoFont), 10,
                Theme.Brush(Colors.White, (byte)(150 * _open)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point(w - m - ft.Width, m + 6));        // oben rechts – unten stehen oft Bedienhinweise
        }
    }
}
