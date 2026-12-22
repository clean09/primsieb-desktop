using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PrimSieb.Core;

namespace PrimSieb.Ui;

/// <summary>
/// Verlaufsdiagramm mit beschrifteten Achsen: Fläche = aktueller Wert, gestrichelt = zweite Reihe (z. B. Ø oder CPU).
/// Links Werteachse mit Einheit, unten Zeitachse in Sekunden/Minuten.
/// </summary>
public sealed class RateChart : FrameworkElement
{
    readonly List<(double t, double cur, double avg)> _pts = new();
    public Color LineColor { get; set; } = Color.FromRgb(0x2F, 0x9B, 0xFF);
    public string Unit { get; set; } = "Zahlen/s";
    public string CurLabel { get; set; } = "aktuell";
    public string AvgLabel { get; set; } = "Ø";
    public string Title { get; set; } = "";
    /// <summary>Zweite (gestrichelte) Linie zeigen – aus, wenn es dafür keine Werte gibt.</summary>
    public bool ShowAvg { get; set; } = true;
    /// <summary>Werte in Mio; Anzeige als Mrd., wenn groß.</summary>
    public bool MioScale { get; set; } = true;

    public void Clear() { _pts.Clear(); InvalidateVisual(); }

    public void Add(double t, double cur, double avg)
    {
        if (_pts.Count > 0 && t <= _pts[^1].t) return;
        _pts.Add((t, cur, avg));
        if (_pts.Count > 3000) _pts.RemoveRange(0, 1000);
        InvalidateVisual();
    }

    static Typeface Face => Viz.Face;
    static Brush SubBrush => Viz.Sub;
    static Brush MutedBrush => Viz.Muted;

    string Label(double v) => MioScale ? Fmt.Rate(v) : v >= 100 ? Fmt.F(v, 0) : Fmt.F(v, 1);

    static string TimeLabel(double s) => s >= 120 ? $"{s / 60:0.#} min" : $"{s:0} s";

    static double Nice(double max)
    {
        if (max <= 0) return 1;
        double e = Math.Pow(10, Math.Floor(Math.Log10(max)));
        foreach (double m in new[] { 1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 })
            if (m * e >= max) return m * e;
        return 10 * e;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 60 || h < 50) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText T(string s, double size, Brush b) => new(Loc.T(s), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, b, dpi);

        bool empty = _pts.Count < 2;
        double max = _pts.Count > 0 ? _pts.Max(p => Math.Max(p.cur, ShowAvg ? p.avg : 0)) * 1.05 : 1;
        max = Nice(max);
        // ohne Daten keine Zahlen an der Achse (sonst stehen dort „1 Mio., 1 Mio., 0 Mio. …“)
        string AxisLabel(int i) => empty ? "" : Label(max * i / 4);
        double left = 6;
        for (int i = 0; i <= 4; i++) left = Math.Max(left, T(AxisLabel(i), 10.5, MutedBrush).Width + 8);
        double right = w - 4, top = 22, bottom = h - 18;

        string legend = (Title != "" ? Title + "   " : "") + $"—  {CurLabel}" + (ShowAvg ? $"    - - -  {AvgLabel}" : "") + $"      [{Unit}]";
        dc.DrawText(T(legend, 11.5, SubBrush), new Point(left, 2));

        var grid = Viz.Grid;
        for (int i = 0; i <= 4; i++)
        {
            double y = bottom - (bottom - top) * i / 4;
            dc.DrawLine(grid, new Point(left, y), new Point(right, y));
            var lt = T(AxisLabel(i), 10.5, MutedBrush);
            dc.DrawText(lt, new Point(left - lt.Width - 5, y - lt.Height / 2));
        }
        if (empty)
        {
            var ft0 = T("Noch keine Daten – Lauf starten", 12, MutedBrush);
            dc.DrawText(ft0, new Point((left + right - ft0.Width) / 2, (top + bottom - ft0.Height) / 2));
            return;
        }
        double t0 = _pts[0].t, t1 = _pts[^1].t, span = Math.Max(1e-9, t1 - t0);
        double step = new[] { 1.0, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 }.FirstOrDefault(s => span / s <= 6, 7200);
        for (double tt = Math.Ceiling(t0 / step) * step; tt <= t1 + 1e-9; tt += step)
        {
            double x = left + (right - left) * (tt - t0) / span;
            dc.DrawLine(grid, new Point(x, bottom), new Point(x, bottom + 3));
            var lt = T(TimeLabel(tt), 10.5, MutedBrush);
            dc.DrawText(lt, new Point(Math.Clamp(x - lt.Width / 2, left, Math.Max(left, right - lt.Width)), bottom + 3));
        }
        Point P(double t, double v) => new(left + (right - left) * (t - t0) / span, bottom - (bottom - top) * Math.Min(v, max) / max);

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(P(t0, 0), true, true);
            foreach (var p in _pts) g.LineTo(P(p.t, p.cur), true, true);
            g.LineTo(P(t1, 0), true, true);
        }
        var fill = new LinearGradientBrush(Color.FromArgb(0x70, LineColor.R, LineColor.G, LineColor.B),
                                           Color.FromArgb(0x05, LineColor.R, LineColor.G, LineColor.B), 90);
        dc.DrawGeometry(fill, null, geo);

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(P(t0, _pts[0].cur), false, false);
            foreach (var p in _pts) g.LineTo(P(p.t, p.cur), true, true);
        }
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(LineColor), 2) { LineJoin = PenLineJoin.Round }, line);

        if (ShowAvg)
        {
            var avg = new StreamGeometry();
            using (var g = avg.Open())
            {
                g.BeginFigure(P(t0, _pts[0].avg), false, false);
                foreach (var p in _pts) g.LineTo(P(p.t, p.avg), true, true);
            }
            dc.DrawGeometry(null, new Pen(Theme.Brush(Theme.Current?.Text ?? Colors.White, 0xC0), 1.3) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) }, avg);
        }
        var last = _pts[^1];
        var cv = T(Label(last.cur), 11, Viz.Text0);
        var pc = P(last.t, last.cur);
        dc.DrawText(cv, new Point(Math.Max(left, pc.X - cv.Width - 4), Math.Max(top, pc.Y - cv.Height - 2)));
    }
}
