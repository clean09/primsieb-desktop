using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrimSieb.Ui;

namespace PrimSieb.StarLife;

/// <summary>Farben und Hilfen für die Sternenleben-Seite.</summary>
static class SL
{
    public static readonly Color[] ElColor =
    {
        Color.FromRgb(0x6F, 0xA8, 0xFF), Color.FromRgb(0xFF, 0xD5, 0x4A), Color.FromRgb(0x9A, 0x9A, 0x9A), Color.FromRgb(0x4D, 0xD0, 0xE1),
        Color.FromRgb(0x5C, 0xC9, 0x6B), Color.FromRgb(0xFF, 0x70, 0x43), Color.FromRgb(0xC0, 0x7C, 0xE8), Color.FromRgb(0xC8, 0x9B, 0x6E),
        Color.FromRgb(0xF0, 0xE6, 0x6A), Color.FromRgb(0xE0, 0x5A, 0x4E),
    };
    public static readonly string[] ElName = { "H", "He", "C", "N", "O", "Ne", "Mg", "Si", "S", "Fe" };
    public static readonly string[] ElLong = { "Wasserstoff", "Helium", "Kohlenstoff", "Stickstoff", "Sauerstoff", "Neon", "Magnesium", "Silizium", "Schwefel", "Eisen/Nickel" };
    public static readonly Color[] GroupColor =
    {
        Color.FromRgb(0x8A, 0x6F, 0xD8), Color.FromRgb(0x3D, 0x9B, 0xFF), Color.FromRgb(0xFF, 0x9B, 0x3D), Color.FromRgb(0xFF, 0x5A, 0x52),
        Color.FromRgb(0xFF, 0xE0, 0x80), Color.FromRgb(0x8C, 0x96, 0xAA),
    };

    /// <summary>Farbe eines schwarzen Strahlers (wie im Raytracer), auf den hellsten Kanal normiert.</summary>
    public static Color Blackbody(double T, double bright = 1)
    {
        double t = Math.Clamp(T, 1000, 40000) / 100;
        double r = t <= 66 ? 1 : 1.2929362 * Math.Pow(t - 60, -0.1332048);
        double g = t <= 66 ? 0.3900816 * Math.Log(t) - 0.6318414 : 1.1298909 * Math.Pow(t - 60, -0.0755148);
        double b = t >= 66 ? 1 : t <= 19 ? 0 : 0.5432068 * Math.Log(t - 10) - 1.1962541;
        r = Math.Clamp(r, 0, 1); g = Math.Clamp(g, 0, 1); b = Math.Clamp(b, 0, 1);
        double mx = Math.Max(r, Math.Max(g, b));
        r /= mx; g /= mx; b /= mx;
        return Color.FromRgb((byte)(255 * Math.Clamp(r * bright, 0, 1)), (byte)(255 * Math.Clamp(g * bright, 0, 1)), (byte)(255 * Math.Clamp(b * bright, 0, 1)));
    }
    public static Color A(Color c, double a) => Color.FromArgb((byte)(255 * Math.Clamp(a, 0, 1)), c.R, c.G, c.B);
    public static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static readonly Typeface FaceB = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    public static FormattedText Txt(string s, double size, Brush b, bool bold = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? FaceB : Face, size, b, 1.25);
    public static string Sci(double v, string unit)
    {
        if (v == 0) return "0 " + unit;
        double e = Math.Floor(Math.Log10(Math.Abs(v)));
        if (e >= -2 && e < 5) return v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : v >= 1 ? "0.00" : "0.000") + " " + unit;
        double mant = v / Math.Pow(10, e);
        return $"{mant:0.0} · 10{Sup((int)e)} {unit}";
    }
    static string Sup(int e) => string.Concat(e.ToString().Select(ch => ch switch { '-' => '⁻', '0' => '⁰', '1' => '¹', '2' => '²', '3' => '³', '4' => '⁴', '5' => '⁵', '6' => '⁶', '7' => '⁷', '8' => '⁸', _ => '⁹' }));
}

// ======================================================================================================== Sternansicht
/// <summary>
/// Zeichnet den Stern im passenden Maßstab (die Ansicht zoomt weich mit; Vergleichsobjekte wie Erde, Sonne, Erdbahn
/// geben die Größe an), wahlweise mit aufgeschnittenem Inneren (Schalen, brennende Schalen leuchten), und die
/// Sonderfälle: Gaswolke, Protostern mit Scheibe und Jets, planetarischer Nebel, Supernova, Neutronenstern, Schwarzes Loch.
/// </summary>
sealed class StarView : FrameworkElement
{
    public StellarModel Model;
    public StarState S;
    public bool Cut = true;
    public double Time;
    /// <summary>Nur Vergleichsobjekte und Maßstab zeichnen (über der 3D-Ansicht), mit vorgegebenem Maßstab.</summary>
    public bool OverlayOnly;
    public double ExternalPpr = double.NaN;
    /// <summary>3D-Ansicht: Projektion Szene → Bild und Kameraort (für die Beschriftung der Planetenbahnen), Sternradius in Szeneneinheiten.</summary>
    public Func<System.Numerics.Vector3, (double x, double y)?> Project;
    public System.Numerics.Vector3 CamPos3;
    public double StarSceneR;
    double _logScale = double.NaN;                         // log10(Pixel je R☉)
    readonly (double x, double y, double z, double s, double a)[] _cloud;
    readonly (double x, double y, double b)[] _bg;
    readonly ImageBrush _gran;

    public StarView()
    {
        var r = new Random(5);
        _cloud = Enumerable.Range(0, 520).Select(_ =>
        {
            double rr = Math.Pow(r.NextDouble(), 0.6), a = r.NextDouble() * Math.PI * 2, h = (r.NextDouble() - 0.5) * 1.2;
            return (rr * Math.Cos(a), h * rr, rr * Math.Sin(a), 0.03 + 0.09 * r.NextDouble(), 0.15 + 0.4 * r.NextDouble());
        }).ToArray();
        _bg = Enumerable.Range(0, 260).Select(_ => (r.NextDouble(), r.NextDouble(), Math.Pow(r.NextDouble(), 4))).ToArray();
        _gran = new ImageBrush(Granulation()) { Stretch = Stretch.Fill };
        _gran.Freeze();
        ClipToBounds = true;
    }

    /// <summary>Granulations-Textur: helle Zellen mit dunklen Fugen (Alphamaske), einmal berechnet.</summary>
    static BitmapSource Granulation()
    {
        const int N = 256;
        var px = new byte[N * N * 4];
        var rnd = new Random(3);
        var pts = Enumerable.Range(0, 260).Select(_ => (rnd.NextDouble() * N, rnd.NextDouble() * N)).ToArray();
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                double d1 = 1e9, d2 = 1e9;
                foreach (var (px0, py0) in pts)
                    for (int oy = -1; oy <= 1; oy++)
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            double dx = x - px0 - ox * N, dy = y - py0 - oy * N, d = dx * dx + dy * dy;
                            if (d < d1) { d2 = d1; d1 = d; } else if (d < d2) d2 = d;
                        }
                double edge = Math.Clamp((Math.Sqrt(d2) - Math.Sqrt(d1)) / 11, 0, 1);
                double cx = x - N / 2.0, cy = y - N / 2.0, rr = Math.Sqrt(cx * cx + cy * cy) / (N / 2.0);
                byte a = rr > 1 ? (byte)0 : (byte)(130 * (1 - edge) * (1 - edge) * (1 - rr * rr * 0.6));
                int o = (y * N + x) * 4;
                px[o + 3] = a;
            }
        var b = BitmapSource.Create(N, N, 96, 96, PixelFormats.Pbgra32, null, px, N * 4);
        b.Freeze();
        return b;
    }

    /// <summary>Für die Zeitleiste: Ansicht einmal neu auf den Stern einstellen (kein langsames Heranzoomen).</summary>
    public void SnapZoom() => _logScale = double.NaN;

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (W < 10 || H < 10 || Model == null) return;
        if (OverlayOnly)
        {
            var sg = Model.Segs[S.Seg];
            if (!double.IsNaN(ExternalPpr) && ExternalPpr > 0 && sg.Look is not (Look.Cloud or Look.Supernova or Look.Nebula or Look.Nothing or Look.Proto))
                DrawRefs(dc, new Point(W / 2, H / 2), ExternalPpr, Math.Min(W, H), S.R * ExternalPpr * (sg.Look == Look.BlackHole ? 2.6 : 1));
            // Planetenbahnen beschriften (auf der Kameraseite der Bahn, damit die Schrift vor dem Stern steht)
            if (Project != null && LifeScene.OrbitAlpha > 0)
            {
                double az = Math.Atan2(CamPos3.Z, CamPos3.X) + 0.35;
                double lastY = double.NaN;
                for (int i = 6; i >= 0; i--)
                {
                    double r = LifeScene.OrbitScene[i];
                    if (r < StarSceneR * 1.02) continue;                   // im Stern: verschluckt (steht in den Werten)
                    var pp = Project(new System.Numerics.Vector3((float)(r * Math.Cos(az)), 0, (float)(r * Math.Sin(az))));
                    if (pp is not { } q || q.x < 0.02 || q.x > 0.95 || q.y < 0.05 || q.y > 0.95) continue;
                    double px = q.x * W, py = q.y * H;
                    if (!double.IsNaN(lastY) && Math.Abs(py - lastY) < 14) continue;   // nicht übereinander schreiben
                    lastY = py;
                    var col = i == 2 ? Color.FromArgb(230, 140, 215, 255) : Color.FromArgb(200, 175, 185, 210);
                    dc.DrawText(SL.Txt(LifeScene.OrbitNames[i], 11, new SolidColorBrush(col)), new Point(px + 4, py - 14));
                }
            }
            return;
        }
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(3, 4, 9)), null, new Rect(0, 0, W, H));
        foreach (var (x, y, b) in _bg)
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(40 + 200 * b), 220, 225, 255)), null, new Point(x * W, y * H), 0.6 + b, 0.6 + b);
        var seg = Model.Segs[S.Seg];
        // mit Innenansicht etwas nach links (rechts stehen die Beschriftungen der Schalen)
        var c = new Point(Cut && S.Onion.Length > 0 ? W * 0.4 : W / 2, H / 2 + 20);
        double vmin = Math.Min(W, H);
        // Zoom: der Stern füllt etwa 30 % der Höhe; schwarze Löcher: der Schatten (2,6 r_s)
        double Rdisp = seg.Look == Look.BlackHole ? S.R * 2.6 : S.R;
        double target = Math.Log10(0.30 * vmin / Math.Max(Rdisp, 1e-9));
        if (double.IsNaN(_logScale)) _logScale = target;
        _logScale += (target - _logScale) * 0.08;
        double ppr = Math.Pow(10, _logScale);                    // Pixel je Sonnenradius
        double R = S.R * ppr;
        if (Cut && S.Onion.Length > 0 && seg.Look is Look.Star or Look.Flash or Look.Collapse)
        {
            // Platz für die Beschriftungen rechts: Stern so weit nach links, dass sie ins Bild passen
            double lw = S.Onion.Max(o => SL.Txt(o.Label + (o.Burning ? " · brennt" : ""), 11.5, Brushes.White, o.Burning).Width);
            c.X = Math.Clamp(W - R - 30 - lw, R + 8, W / 2);
        }

        switch (seg.Look)
        {
            case Look.Cloud: DrawCloud(dc, c, vmin, S.Prog); break;
            case Look.Proto: DrawProto(dc, c, R, vmin, S.Prog); break;
            case Look.Nebula: DrawNebula(dc, c, R, vmin, S.Prog, seg); break;
            case Look.Supernova: DrawSupernova(dc, c, vmin, S.Prog); break;
            case Look.NeutronStar: case Look.Magnetar: DrawNeutron(dc, c, R, seg.Look == Look.Magnetar); break;
            case Look.BlackHole: DrawBlackHole(dc, c, S.R * ppr); break;
            case Look.Nothing: DrawRemnantCloud(dc, c, vmin, 1, 0.5); break;
            default: DrawStar(dc, c, R, seg); break;
        }
        if (seg.Look is not (Look.Cloud or Look.Supernova or Look.Nebula or Look.Nothing)) DrawRefs(dc, c, ppr, vmin, Rdisp * ppr);
    }

    // ---------------------------------------------------------------- Stern
    void DrawStar(DrawingContext dc, Point c, double R, Segment seg)
    {
        var col = SL.Blackbody(S.T);
        bool bd = seg.Look == Look.BrownDwarf, wd = seg.Look == Look.WhiteDwarf;
        // Lichthof
        double glow = Math.Clamp(0.25 + 0.08 * Math.Log10(Math.Max(S.L, 1e-6) + 1), 0.15, 0.7);
        var halo = new RadialGradientBrush(new GradientStopCollection { new(SL.A(col, glow), 0.0), new(SL.A(col, glow * 0.35), 0.5), new(SL.A(col, 0), 1.0) });
        dc.DrawEllipse(halo, null, c, R * 2.4 + 6, R * 2.4 + 6);
        // Scheibe mit Randverdunkelung
        var disc = new RadialGradientBrush(new GradientStopCollection
        {
            new(Mix(col, Colors.White, 0.35), 0), new(col, 0.55), new(Darken(col, bd ? 0.35 : 0.6), 0.92), new(Darken(col, 0.35), 1.0),
        });
        dc.DrawEllipse(disc, null, c, R, R);
        if (R > 18 && seg.Look is Look.Star or Look.Flash or Look.Proto or Look.Collapse or Look.Nebula or Look.BrownDwarf)
        {
            // Granulation (große Zellen bei Riesen), langsam drehend
            double sc = seg.Group >= 2 ? 1.0 : 2.6;
            dc.PushClip(new EllipseGeometry(c, R, R));
            dc.PushTransform(new RotateTransform(Time * 1.5, c.X, c.Y));
            for (int k = 0; k < (sc > 1 ? 4 : 1); k++)
            {
                double s2 = R * 2 / Math.Sqrt(sc > 1 ? 4 : 1);
                int ix = k % 2, iy = k / 2;
                var rect = sc > 1 ? new Rect(c.X - R + ix * s2, c.Y - R + iy * s2, s2, s2) : new Rect(c.X - R, c.Y - R, 2 * R, 2 * R);
                dc.PushOpacity(bd ? 0.2 : 0.4);
                dc.DrawRectangle(_gran, null, rect);
                dc.Pop();
            }
            dc.Pop();
            if (bd)
            {
                // Wolkenbänder wie bei Jupiter
                for (int k = -4; k <= 4; k++)
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, 60, 10, 20)), null, new Rect(c.X - R, c.Y + k * R * 0.22 + 0.05 * R * Math.Sin(Time + k), 2 * R, R * 0.09));
            }
            dc.Pop();
        }
        if (Cut && S.Onion.Length > 0 && R > 30) DrawOnion(dc, c, R, seg);
        if (seg.Look == Look.Flash && Cut)
        {
            double fl = Math.Exp(-Math.Pow((S.Prog - 0.3) / 0.12, 2));
            var br = new RadialGradientBrush(Color.FromArgb((byte)(255 * fl), 255, 255, 240), Color.FromArgb(0, 255, 230, 160));
            dc.DrawEllipse(br, null, c, R * 0.35, R * 0.35);
        }
        if (seg.Look == Look.Collapse && Cut)
        {
            double f = S.Prog;
            var br = new RadialGradientBrush(Color.FromArgb((byte)(200 * f), 200, 230, 255), Color.FromArgb(0, 120, 160, 255));
            dc.DrawEllipse(br, null, c, R * 0.25 * (1 - 0.8 * f) + 3, R * 0.25 * (1 - 0.8 * f) + 3);
        }
    }

    void DrawOnion(DrawingContext dc, Point c, double R, Segment seg)
    {
        // rechte Hälfte aufgeschnitten; Radius der Schalen übertrieben (∝ √Massenanteil), sonst wären Kerne unsichtbar klein
        var shells = S.Onion;
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(235, 14, 10, 18)), null, HalfDisc(c, R));
        double prev = 0;
        var labels = new List<(double r0, double r1, Shell sh)>();
        for (int i = shells.Length - 1; i >= 0; i--)
        {
            var sh = shells[i];
            double rr = R * Math.Sqrt(Math.Clamp(sh.MassFrac, 0, 1)) * 0.97 + (i == shells.Length - 1 ? R * 0.03 : 0);
            var col = SL.ElColor[(int)sh.Main];
            var br = new RadialGradientBrush(new GradientStopCollection { new(Mix(col, Colors.White, 0.25), 0), new(col, 0.7), new(Darken(col, 0.6), 1) })
            { Center = c, GradientOrigin = c, RadiusX = rr, RadiusY = rr, MappingMode = BrushMappingMode.Absolute };
            dc.DrawGeometry(br, new Pen(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), 1), HalfDisc(c, rr));
            if (sh.Burning)
            {
                double pulse = 0.6 + 0.4 * Math.Sin(Time * 5 + i);
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(200 * pulse), 255, 190, 80)), Math.Max(2, R * 0.015)), HalfArc(c, rr));
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(70 * pulse), 255, 220, 120)), Math.Max(6, R * 0.05)), HalfArc(c, rr));
            }
        }
        // Beschriftungen rechts neben dem Stern
        double y0 = c.Y - shells.Length * 9;
        for (int i = 0; i < shells.Length; i++)
        {
            var sh = shells[i];
            double rr = R * Math.Sqrt(Math.Clamp(sh.MassFrac, 0, 1)) * 0.97;
            double rin = i == 0 ? 0 : R * Math.Sqrt(Math.Clamp(shells[i - 1].MassFrac, 0, 1)) * 0.97;
            double rm = (rr + rin) / 2;
            var p0 = new Point(c.X + rm, c.Y);
            var ft = SL.Txt(sh.Label + (sh.Burning ? " · brennt" : ""), 11.5, new SolidColorBrush(sh.Burning ? Color.FromRgb(255, 190, 90) : SL.ElColor[(int)sh.Main]), sh.Burning);
            double ly = y0 + i * 18;
            var p1 = new Point(c.X + R + 18, ly + 7);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(110, 200, 210, 230)), 0.8);
            dc.DrawLine(pen, p0, new Point(c.X + R + 8, ly + 7));
            dc.DrawLine(pen, new Point(c.X + R + 8, ly + 7), p1);
            dc.DrawEllipse(Brushes.White, null, p0, 1.6, 1.6);
            dc.DrawText(ft, new Point(p1.X + 4, ly));
        }
    }

    static Geometry HalfDisc(Point c, double r)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c.X, c.Y - r), true, true);
            x.ArcTo(new Point(c.X, c.Y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
    static Geometry HalfArc(Point c, double r)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c.X, c.Y - r), false, false);
            x.ArcTo(new Point(c.X, c.Y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    // ---------------------------------------------------------------- Wolke, Protostern
    void DrawCloud(DrawingContext dc, Point c, double vmin, double f)
    {
        double size = vmin * 0.45 * (1 - 0.55 * f), rot = Time * 0.08 + f * 2.5;
        double cr = Math.Cos(rot), sr = Math.Sin(rot);
        foreach (var (x, y, z, s, a) in _cloud)
        {
            double fall = Math.Pow(Math.Sqrt(x * x + z * z + y * y), 1 + 2 * f);   // innen stürzt es schneller ein
            double px = (x * cr - z * sr) * fall, py = y * fall * (1 - 0.6 * f), pz = x * sr + z * cr;
            var p = new Point(c.X + px * size, c.Y + py * size + pz * size * 0.15);
            double heat = Math.Clamp(1 - fall * 1.6, 0, 1) * f;
            var col = Mix(Color.FromRgb(70, 45, 60), Color.FromRgb(255, 140, 70), heat);
            dc.DrawEllipse(new RadialGradientBrush(SL.A(col, a * (0.5 + heat)), SL.A(col, 0)), null, p, s * size, s * size);
        }
        if (f > 0.5)
        {
            double g2 = (f - 0.5) * 2;
            dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb((byte)(180 * g2), 255, 170, 110), Color.FromArgb(0, 255, 120, 60)), null, c, 30 * g2 + 4, 30 * g2 + 4);
        }
    }

    void DrawProto(DrawingContext dc, Point c, double R, double vmin, double f)
    {
        double D = vmin * 0.42;
        // Staubhülle (lichtet sich), Scheibe, Jets, glühender Kern
        dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb((byte)(160 * (1 - f)), 90, 50, 50), Color.FromArgb(0, 40, 20, 30)), null, c, D, D * 0.8);
        var jet = new LinearGradientBrush(Color.FromArgb((byte)(200 * (1 - 0.6 * f)), 170, 200, 255), Color.FromArgb(0, 120, 160, 255), 90);
        double jl = D * (0.6 + 0.3 * Math.Sin(Time * 0.7));
        dc.DrawGeometry(jet, null, Cone(c, -jl, D * 0.06)); dc.DrawGeometry(jet, null, Cone(c, jl, D * 0.06));
        var disk = new RadialGradientBrush(new GradientStopCollection { new(Color.FromArgb(0, 0, 0, 0), 0.0), new(Color.FromArgb(220, 255, 170, 90), 0.12), new(Color.FromArgb(170, 150, 80, 50), 0.5), new(Color.FromArgb(0, 60, 30, 30), 1) });
        dc.PushTransform(new ScaleTransform(1, 0.22, c.X, c.Y));
        dc.DrawEllipse(disk, null, c, D * 0.9, D * 0.9);
        dc.Pop();
        DrawStar(dc, c, Math.Clamp(R, 6, D * 0.25), Model.Segs[S.Seg]);
    }

    static Geometry Cone(Point c, double len, double w)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c.X - w * 0.2, c.Y), true, true);
            x.LineTo(new Point(c.X - w, c.Y + len), true, false);
            x.LineTo(new Point(c.X + w, c.Y + len), true, false);
            x.LineTo(new Point(c.X + w * 0.2, c.Y), true, false);
        }
        g.Freeze();
        return g;
    }

    // ---------------------------------------------------------------- Nebel, Supernova
    void DrawNebula(DrawingContext dc, Point c, double R, double vmin, double f, Segment seg)
    {
        double rn = vmin * (0.08 + 0.38 * Math.Sqrt(f));
        bool bipolar = Model.M0 > 2.5;
        double fade = f < 0.85 ? 1 : (1 - f) / 0.15 * 0.7 + 0.3;
        void Ring(double r, double aspect, double ang, Color col, double a, double thick)
        {
            dc.PushTransform(new RotateTransform(ang, c.X, c.Y));
            dc.PushTransform(new ScaleTransform(1, aspect, c.X, c.Y));
            var br = new RadialGradientBrush(new GradientStopCollection { new(SL.A(col, 0), 1 - thick - 0.1), new(SL.A(col, a), 1 - thick * 0.5), new(SL.A(col, 0), 1) });
            dc.DrawEllipse(br, null, c, r, r);
            dc.Pop(); dc.Pop();
        }
        // innen O III (blaugrün), außen H-α / N II (rot) – unregelmäßige Ringe
        var rnd = new Random(11);
        for (int k = 0; k < 9; k++)
        {
            double ang = rnd.NextDouble() * 180, asp = bipolar ? 0.45 + 0.25 * rnd.NextDouble() : 0.75 + 0.2 * rnd.NextDouble();
            double s = 0.75 + 0.35 * rnd.NextDouble();
            Ring(rn * s, asp, ang, Color.FromRgb(255, 70, 90), 0.35 * fade, 0.25);
            Ring(rn * s * 0.65, asp, ang + 20, Color.FromRgb(70, 230, 210), 0.3 * fade, 0.4);
        }
        dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb((byte)(90 * fade), 120, 210, 255), Color.FromArgb(0, 80, 150, 255)), null, c, rn * 0.5, rn * 0.5);
        // Zentralstern: anfangs noch die abgestoßene Hülle, dann der nackte, heiße Kern
        if (f < 0.25) DrawStar(dc, c, Math.Max(R * (1 - f * 3.5), 4), seg);
        var col = SL.Blackbody(S.T);
        dc.DrawEllipse(new RadialGradientBrush(Colors.White, SL.A(col, 0)), null, c, 7, 7);
    }

    void DrawSupernova(DrawingContext dc, Point c, double vmin, double f)
    {
        // Lichtblitz, dann eine sich ausbreitende, faserige Hülle aus neu erbrüteten Elementen
        double flash = f < 0.08 ? f / 0.08 : Math.Exp(-(f - 0.08) * 5);
        double rf = vmin * (0.05 + 0.6 * flash);
        dc.DrawEllipse(new RadialGradientBrush(new GradientStopCollection { new(Color.FromArgb((byte)(255 * flash), 255, 255, 255), 0), new(Color.FromArgb((byte)(180 * flash), 200, 220, 255), 0.3), new(Color.FromArgb(0, 120, 160, 255), 1) }), null, c, rf, rf);
        DrawRemnantCloud(dc, c, vmin, Math.Min(1, f * 1.4), 1 - 0.5 * f);
    }

    void DrawRemnantCloud(DrawingContext dc, Point c, double vmin, double f, double a)
    {
        double rs = vmin * (0.06 + 0.4 * f);
        var rnd = new Random(23);
        var cols = new[] { Color.FromRgb(255, 90, 80), Color.FromRgb(90, 200, 255), Color.FromRgb(120, 255, 140), Color.FromRgb(255, 210, 90) };
        for (int k = 0; k < 140; k++)
        {
            double ang = rnd.NextDouble() * Math.PI * 2, rr = rs * (0.75 + 0.35 * rnd.NextDouble());
            double len = rs * (0.05 + 0.15 * rnd.NextDouble());
            var col = cols[k % 4];
            var p0 = new Point(c.X + Math.Cos(ang) * (rr - len), c.Y + Math.Sin(ang) * (rr - len));
            var p1 = new Point(c.X + Math.Cos(ang) * rr, c.Y + Math.Sin(ang) * rr);
            dc.DrawLine(new Pen(new SolidColorBrush(SL.A(col, 0.5 * a)), 1.5 + 2 * rnd.NextDouble()), p0, p1);
        }
        dc.DrawEllipse(new RadialGradientBrush(new GradientStopCollection { new(Color.FromArgb(0, 0, 0, 0), 0.6), new(Color.FromArgb((byte)(80 * a), 160, 120, 255), 0.92), new(Color.FromArgb(0, 0, 0, 0), 1) }), null, c, rs * 1.1, rs * 1.1);
    }

    // ---------------------------------------------------------------- kompakte Überreste
    void DrawNeutron(DrawingContext dc, Point c, double R, bool magnetar)
    {
        double rot = Time * (magnetar ? 1.2 : 6);
        var beamCol = magnetar ? Color.FromRgb(200, 120, 255) : Color.FromRgb(150, 200, 255);
        // Magnetfeldlinien bzw. Strahlkegel
        dc.PushTransform(new RotateTransform(25 * Math.Sin(rot) , c.X, c.Y));
        for (int k = 1; k <= 3; k++)
        {
            var pen = new Pen(new SolidColorBrush(SL.A(beamCol, 0.25)), 1.2);
            dc.DrawEllipse(null, pen, new Point(c.X - R * 1.2 * k, c.Y), R * 1.2 * k, R * 0.9 * k);
            dc.DrawEllipse(null, pen, new Point(c.X + R * 1.2 * k, c.Y), R * 1.2 * k, R * 0.9 * k);
        }
        var beam = new LinearGradientBrush(SL.A(beamCol, 0.7), SL.A(beamCol, 0), 90);
        dc.DrawGeometry(beam, null, Cone(c, -R * 7, R * 1.4));
        dc.DrawGeometry(beam, null, Cone(c, R * 7, R * 1.4));
        dc.Pop();
        dc.DrawEllipse(new RadialGradientBrush(SL.A(beamCol, 0.6), SL.A(beamCol, 0)), null, c, R * 3, R * 3);
        DrawStar(dc, c, R, Model.Segs[S.Seg]);
    }

    void DrawBlackHole(DrawingContext dc, Point c, double rs)
    {
        double sh = rs * 2.6;
        // Akkretionsscheibe hinten, Photonenring, Schatten, Scheibe vorne
        var diskBr = new RadialGradientBrush(new GradientStopCollection { new(Color.FromArgb(0, 0, 0, 0), 0.35), new(Color.FromArgb(230, 255, 210, 140), 0.45), new(Color.FromArgb(160, 255, 120, 50), 0.7), new(Color.FromArgb(0, 120, 40, 20), 1) });
        dc.PushTransform(new ScaleTransform(1, 0.25, c.X, c.Y));
        dc.DrawEllipse(diskBr, null, c, sh * 2.6, sh * 2.6);
        dc.Pop();
        // gelinstes Bild der Scheibe hinter dem Loch (Bogen über und unter dem Schatten)
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 190, 110)), sh * 0.25), c, sh * 1.25, sh * 1.1);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(230, 255, 240, 210)), 1.5), c, sh * 1.02, sh * 1.02);
        dc.DrawEllipse(Brushes.Black, null, c, sh, sh);
        dc.PushClip(new RectangleGeometry(new Rect(c.X - sh * 3, c.Y, sh * 6, sh * 3)));
        dc.PushTransform(new ScaleTransform(1, 0.25, c.X, c.Y));
        dc.DrawEllipse(diskBr, null, c, sh * 2.6, sh * 2.6);
        dc.Pop(); dc.Pop();
    }

    // ---------------------------------------------------------------- Größenvergleich
    static readonly (string name, double r)[] Refs =
    {
        ("Großstadt (Ø 25 km)", 12.5 / StellarModel.RSunKm), ("Erde", 6371 / StellarModel.RSunKm), ("Jupiter", 69911 / StellarModel.RSunKm), ("Sonne", 1),
        ("Merkurbahn", 83), ("Erdbahn", 215), ("Marsbahn", 328), ("Jupiterbahn", 1118), ("Saturnbahn", 2051),
    };
    void DrawRefs(DrawingContext dc, Point c, double ppr, double vmin, double Rpx)
    {
        int shown = 0;
        foreach (var (name, r) in Refs.Reverse())
        {
            double px = r * ppr;
            if (px > vmin * 0.47 || px < 9 || (px < Rpx * 1.04 && (px > Rpx * 0.3 || OverlayOnly))) continue;   // vom Stern verdeckt
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(120, 170, 190, 220)), 1) { DashStyle = new DashStyle(new double[] { 4, 4 }, 0) };
            dc.DrawEllipse(null, pen, c, px, px);
            var ft = SL.Txt(name, 11, new SolidColorBrush(Color.FromArgb(200, 170, 190, 220)));
            dc.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - px - 15));
            if (++shown >= 2) break;
        }
        // Maßstabsbalken
        double bar = vmin * 0.2, val = bar / ppr * StellarModel.RSunKm;
        var bp = new Pen(new SolidColorBrush(Color.FromArgb(180, 200, 210, 230)), 1.5);
        double x0 = 18, y0 = RenderSize.Height - 22;
        dc.DrawLine(bp, new Point(x0, y0), new Point(x0 + bar, y0));
        dc.DrawLine(bp, new Point(x0, y0 - 4), new Point(x0, y0 + 4)); dc.DrawLine(bp, new Point(x0 + bar, y0 - 4), new Point(x0 + bar, y0 + 4));
        string lbl = val >= 1.496e8 * 0.5 ? $"{val / 1.496e8:0.##} AE" : val >= 1e6 ? $"{val / 1e6:0.##} Mio. km" : val >= 1000 ? $"{val:#,0} km" : $"{val:0.#} km";
        dc.DrawText(SL.Txt(lbl, 11, bp.Brush), new Point(x0, y0 - 18));
    }

    static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    static Color Darken(Color a, double k) => Color.FromRgb((byte)(a.R * k), (byte)(a.G * k), (byte)(a.B * k));
}

// ======================================================================================================== HR-Diagramm
/// <summary>Hertzsprung-Russell-Diagramm: Temperatur (heiß links) gegen Leuchtkraft, mit Hauptreihe, Regionen, Weg des Sterns.</summary>
sealed class HrView : FrameworkElement
{
    public StellarModel Model;
    public StarState S;
    List<(double lt, double ll, int seg)> _track = new();
    StellarModel _built;
    const double TMax = 5.3, TMin = 3.3, LMin = -5, LMax = 7;

    void BuildTrack()
    {
        _built = Model; _track = new();
        for (int k = 0; k < Model.Segs.Count; k++)
        {
            var s = Model.Segs[k];
            if (s.Look is Look.Cloud or Look.Supernova or Look.BlackHole or Look.Nothing or Look.NeutronStar or Look.Magnetar or Look.Collapse) continue;
            int n = s.Pulse > 0 ? 160 : 40;
            for (int i = 0; i <= n; i++)
            {
                var st = Model.At(k + i / (double)n);
                _track.Add((Math.Log10(st.T), Math.Log10(Math.Max(st.L, 1e-9)), k));
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (W < 50 || Model == null) return;
        if (_built != Model) BuildTrack();
        const double ml = 40, mr = 8, mt = 8, mb = 30;
        var plot = new Rect(ml, mt, W - ml - mr, H - mt - mb);
        Point P(double lt, double ll) => new(plot.Left + (TMax - lt) / (TMax - TMin) * plot.Width, plot.Bottom - (ll - LMin) / (LMax - LMin) * plot.Height);
        dc.DrawRectangle(new SolidColorBrush(Viz.Dk(8, 9, 14)), new Pen(new SolidColorBrush(Viz.Dk(44, 46, 54)), 1), plot);
        dc.PushClip(new RectangleGeometry(plot));
        var grid = new Pen(new SolidColorBrush(Theme.A(Viz.T.VizText, 40)), 0.6);
        for (int e = -4; e <= 6; e += 2) dc.DrawLine(grid, P(TMax, e), P(TMin, e));
        foreach (double t in new[] { 3000.0, 5000, 10000, 20000, 50000, 100000 }) dc.DrawLine(grid, P(Math.Log10(t), LMin), P(Math.Log10(t), LMax));
        // Instabilitätsstreifen (Cepheiden, RR Lyrae)
        var strip = new StreamGeometry();
        using (var x = strip.Open())
        {
            x.BeginFigure(P(Math.Log10(7600), 0.5), true, true);
            x.LineTo(P(Math.Log10(6100), 5.5), true, false); x.LineTo(P(Math.Log10(5000), 5.5), true, false); x.LineTo(P(Math.Log10(6200), 0.5), true, false);
        }
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(28, 255, 220, 120)), null, strip);
        // Hauptreihe (für die aktuelle Metallizität)
        var msGeo = new StreamGeometry();
        using (var x = msGeo.Open())
        {
            bool first = true;
            for (double lm = Math.Log10(0.08); lm <= Math.Log10(150); lm += 0.03)
            {
                double m = Math.Pow(10, lm), L = StellarModel.LZams(m, Model.Z), T = StellarModel.Teff(L, StellarModel.RZams(m, Model.Z));
                var p = P(Math.Log10(T), Math.Log10(L));
                if (first) { x.BeginFigure(p, false, false); first = false; } else x.LineTo(p, true, true);
            }
        }
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(60, 140, 190, 255)), 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, msGeo);
        var lab = new SolidColorBrush(Theme.A(Viz.T.VizSub, 150));
        dc.DrawText(SL.Txt("Hauptreihe", 11, lab), P(4.25, -0.2));
        dc.DrawText(SL.Txt("Riesen", 11, lab), P(3.72, 2.2));
        dc.DrawText(SL.Txt("Überriesen", 11, lab), P(3.85, 5.6));
        dc.DrawText(SL.Txt("Weiße Zwerge", 11, lab), P(4.45, -3.3));
        dc.DrawText(SL.Txt("Sonne heute", 10, lab), P(3.70, 0.12));
        dc.DrawEllipse(null, new Pen(lab, 1), P(Math.Log10(5772), 0), 3, 3);
        // Weg: vergangen hell, zukünftig blass
        double u = S.Seg + S.Prog;
        for (int i = 1; i < _track.Count; i++)
        {
            var a = _track[i - 1]; var b = _track[i];
            if (a.seg != b.seg) continue;
            var s = Model.Segs[b.seg];
            bool past = b.seg < S.Seg || (b.seg == S.Seg && i < _track.Count && IndexFrac(i, b.seg) <= S.Prog);
            var col = SL.GroupColor[s.Group];
            dc.DrawLine(new Pen(new SolidColorBrush(SL.A(col, past ? 0.95 : 0.25)), past ? 2 : 1.2), P(a.lt, a.ll), P(b.lt, b.ll));
        }
        // aktueller Punkt
        var segNow = Model.Segs[S.Seg];
        if (segNow.Look is not (Look.Cloud or Look.Supernova or Look.BlackHole or Look.Nothing or Look.NeutronStar or Look.Magnetar))
        {
            var p = P(Math.Log10(S.T), Math.Log10(Math.Max(S.L, 1e-9)));
            var c = SL.Blackbody(S.T);
            dc.DrawEllipse(new RadialGradientBrush(SL.A(c, 0.8), SL.A(c, 0)), null, p, 14, 14);
            dc.DrawEllipse(new SolidColorBrush(c), new Pen(Viz.VText, 1.2), p, 4.5, 4.5);
        }
        dc.Pop();
        // Achsen
        var ax = Viz.Muted;
        for (int e = -4; e <= 6; e += 2)
        {
            var ft = SL.Txt(e == 0 ? "1" : $"10{Sup(e)}", 10, ax);
            dc.DrawText(ft, new Point(ml - ft.Width - 4, P(TMax, e).Y - 7));
        }
        foreach (double t in new[] { 3000.0, 5000, 10000, 20000, 50000 })
        {
            var ft = SL.Txt(t >= 10000 ? $"{t / 1000:0} 000" : $"{t:0}", 10, ax);
            var p = P(Math.Log10(t), LMin);
            dc.DrawText(ft, new Point(p.X - ft.Width / 2, plot.Bottom + 2));
        }
        // Farbleiste der Temperatur
        for (int i = 0; i < (int)plot.Width; i += 2)
        {
            double lt = TMax - i / plot.Width * (TMax - TMin);
            dc.DrawRectangle(new SolidColorBrush(SL.Blackbody(Math.Pow(10, lt))), null, new Rect(plot.Left + i, plot.Bottom + 16, 2, 3));
        }
        dc.DrawText(SL.Txt("Temperatur (K) →  kühler", 10, ax), new Point(plot.Right - 130, plot.Bottom + 18));
        var lt2 = SL.Txt("Leuchtkraft (L☉)", 10, ax);
        dc.PushTransform(new RotateTransform(-90, 10, plot.Top + plot.Height / 2));
        dc.DrawText(lt2, new Point(10 - lt2.Width / 2, plot.Top + plot.Height / 2 - 12));
        dc.Pop();
    }

    double IndexFrac(int i, int seg)
    {
        int first = _track.FindIndex(t => t.seg == seg), last = _track.FindLastIndex(t => t.seg == seg);
        return last > first ? (i - first) / (double)(last - first) : 1;
    }
    static string Sup(int e) => string.Concat(e.ToString().Select(ch => ch switch { '-' => '⁻', '0' => '⁰', '1' => '¹', '2' => '²', '3' => '³', '4' => '⁴', '5' => '⁵', '6' => '⁶', '7' => '⁷', '8' => '⁸', _ => '⁹' }));
}

// ======================================================================================================== Zusammensetzung
sealed class CompView : FrameworkElement
{
    public double[] Core = new double[10];
    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth;
        if (W < 20) return;
        double x = 0, h = 16;
        dc.DrawRoundedRectangle(new SolidColorBrush(Viz.Dk(20, 22, 28)), null, new Rect(0, 0, W, h), 4, 4);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, W, h), 4, 4));
        for (int i = 0; i < 10; i++)
        {
            double w = Core[i] * W;
            if (w <= 0.2) continue;
            dc.DrawRectangle(new SolidColorBrush(SL.ElColor[i]), null, new Rect(x, 0, w + 0.5, h));
            if (w > 26) { var ft = SL.Txt(SL.ElName[i], 10.5, Brushes.Black, true); dc.DrawText(ft, new Point(x + w / 2 - ft.Width / 2, 1)); }
            x += w;
        }
        dc.Pop();
        // Legende: alle Elemente ab 0,5 %
        double lx = 0, ly = h + 6;
        foreach (int i in Enumerable.Range(0, 10).Where(i => Core[i] >= 0.005).OrderByDescending(i => Core[i]))
        {
            string s = $"{SL.ElLong[i]} {Core[i] * 100:0.#} %";
            var ft = SL.Txt(s, 11, Viz.Sub);
            if (lx + ft.Width + 18 > W) { lx = 0; ly += 17; }
            dc.DrawRoundedRectangle(new SolidColorBrush(SL.ElColor[i]), null, new Rect(lx, ly + 3, 9, 9), 2, 2);
            dc.DrawText(ft, new Point(lx + 13, ly));
            lx += ft.Width + 24;
        }
        Height = ly + 20;
    }
}

// ======================================================================================================== Zeitleiste
/// <summary>Zeitleiste: Abschnitte nach Bedeutung (nicht nach echter Dauer – sonst wären späte Phasen unsichtbar), klicken/ziehen zum Springen.</summary>
sealed class Timeline : FrameworkElement
{
    public StellarModel Model;
    public double U;
    public event Action<double> Seek;
    bool _drag;

    double UFromX(double x)
    {
        double tw = Model.TotalWeight, acc = 0, pos = Math.Clamp(x / ActualWidth, 0, 0.99999) * tw;
        for (int k = 0; k < Model.Segs.Count; k++)
        {
            double w = Model.Segs[k].Weight;
            if (pos <= acc + w) return k + (pos - acc) / w;
            acc += w;
        }
        return Model.Segs.Count - 1e-6;
    }
    double XFromU(double u)
    {
        double tw = Model.TotalWeight, acc = 0;
        int k = Math.Clamp((int)u, 0, Model.Segs.Count - 1);
        for (int i = 0; i < k; i++) acc += Model.Segs[i].Weight;
        acc += Model.Segs[k].Weight * (u - k);
        return acc / tw * ActualWidth;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { _drag = true; CaptureMouse(); Seek?.Invoke(UFromX(e.GetPosition(this).X)); }
    protected override void OnMouseMove(MouseEventArgs e) { if (_drag) Seek?.Invoke(UFromX(e.GetPosition(this).X)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { _drag = false; ReleaseMouseCapture(); }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (Model == null || W < 20) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        double tw = Model.TotalWeight, x = 0;
        int curK = Math.Clamp((int)U, 0, Model.Segs.Count - 1);
        var th = Viz.T;
        // Beschriftung der aktuellen Phase zuerst festlegen (immer sichtbar, an den Rand geklemmt) …
        Rect curRect = Rect.Empty;
        FormattedText curName = null, curYears = null;
        {
            double cx = 0;
            for (int k = 0; k < curK; k++) cx += Model.Segs[k].Weight / tw * W;
            double cw = Model.Segs[curK].Weight / tw * W;
            curName = SL.Txt(Model.Segs[curK].Name, 10.5, Theme.Brush(th.Text), true);
            curYears = SL.Txt(StellarModel.Fmt(Model.Segs[curK].Years), 9.5, Theme.Brush(th.Sub));
            double lw = Math.Max(curName.Width, curYears.Width);
            double lx = Math.Clamp(cx + cw / 2 - lw / 2, 0, Math.Max(0, W - lw));
            curRect = new Rect(lx - 6, 22, lw + 12, 30);
        }
        for (int k = 0; k < Model.Segs.Count; k++)
        {
            var s = Model.Segs[k];
            double w = s.Weight / tw * W;
            var col = SL.GroupColor[s.Group];
            bool cur = k == curK;
            dc.DrawRoundedRectangle(new SolidColorBrush(SL.A(col, cur ? 0.95 : 0.45)), null, new Rect(x + 1, 6, Math.Max(w - 2, 1), 14), 3, 3);
            if (!cur)
            {
                // … die übrigen nur, wenn sie in ihren Abschnitt passen und die aktuelle nicht verdecken; Jahre nur unter einem Namen
                var ft = SL.Txt(s.Name, 10.5, Theme.Brush(th.Sub));
                var r = new Rect(x + w / 2 - ft.Width / 2, 24, ft.Width, 28);
                if (ft.Width < w - 4 && !r.IntersectsWith(curRect))
                {
                    dc.DrawText(ft, r.TopLeft);
                    var fd = SL.Txt(StellarModel.Fmt(s.Years), 9.5, Theme.Brush(th.Muted));
                    if (fd.Width < w - 4) dc.DrawText(fd, new Point(x + w / 2 - fd.Width / 2, 38));
                }
            }
            x += w;
        }
        dc.DrawText(curName, new Point(curRect.X + 6 + (curRect.Width - 12 - curName.Width) / 2, 24));
        dc.DrawText(curYears, new Point(curRect.X + 6 + (curRect.Width - 12 - curYears.Width) / 2, 38));
        double ux = XFromU(U);
        var mark = Theme.Brush(th.Text);
        dc.DrawRectangle(mark, null, new Rect(ux - 1, 0, 2, 22));
        dc.DrawEllipse(mark, Theme.Pen(th.Bg, 1.5), new Point(ux, 13), 5, 5);
    }
}

// ======================================================================================================== Seite
/// <summary>Seite „Sternenleben“: Einstellungen links, Stern in der Mitte, HR-Diagramm und Physik rechts, Zeitleiste unten.</summary>
public sealed class StarLifePage : Grid
{
    StellarModel _m;
    double _u, _speed = 1;
    bool _play = true;
    readonly StarView _view = new();
    readonly StarView _overlay = new() { OverlayOnly = true, IsHitTestVisible = false };
    readonly LifeView3D _view3d = new();
    readonly Image _fade2d = new() { Stretch = Stretch.Fill, IsHitTestVisible = false, Opacity = 0 };
    bool _3d = true, _whatIf;
    double _fusion = 1, _wind = 1;
    int _lastSeg = -1;
    TextBlock _hint3d;
    readonly HrView _hr = new();
    readonly CompView _comp = new();
    readonly Timeline _tl = new();
    readonly FrameHook _hook;
    DateTime _last = DateTime.UtcNow;
    readonly Slider _slMass, _slZ, _slRot, _slSpeed, _slComp, _slSep;
    readonly CheckBox _ckComp;
    readonly TextBox _seedBox;
    int _seed = Random.Shared.Next(1, 100000);
    readonly TextBlock _compVal, _sepVal;
    readonly TextBlock _massVal, _zVal, _rotVal, _speedVal, _ending, _life, _phase, _age, _stats, _coreTxt, _rx, _text, _phaseHead;
    readonly Button _btnPlay;
    int _shownSeg = -1;
    double _textTimer;

    static Style St(string k) => (Style)Application.Current.FindResource(k);
    Grid _viewHost;
    /// <summary>Einblendung über der Sternansicht (z. B. HUD-Rahmen des Hauptfensters).</summary>
    public void AddHud(UIElement e) => _viewHost.Children.Add(e);
    /// <summary>Abschnittsüberschrift in Schrift und Gewicht des Designs.</summary>
    static TextBlock Sec(string text, Thickness margin) =>
        new TextBlock { Text = text, FontSize = 15, Margin = margin }.Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight");

    public StarLifePage()
    {
        Margin = new Thickness(36, 24, 36, 24);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- Kopf
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        _btnPlay = new Button { Style = St("AccentButton"), Tag = "", Content = "Pause", Margin = new Thickness(10, 0, 0, 0) };
        _btnPlay.Click += (_, _) => { _play = !_play; if (_play && _u >= _m.Segs.Count - 0.001) _u = 0; UpdatePlay(); };
        var restart = new Button { Style = St("GhostButton"), Tag = "", Content = "Von vorn" };
        restart.Click += (_, _) => { _u = 0; _play = true; _view.SnapZoom(); UpdatePlay(); };
        var cut = new CheckBox { Content = "Innenansicht (Schalen)", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        cut.Click += (_, _) => _view.Cut = cut.IsChecked == true;
        var ck3d = new CheckBox { Content = "3D (Raytracing)", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
                                  ToolTip = "Stern, Gas und Explosionen dreidimensional mit dem Raytracer der Grafikkarte – aus: einfache 2D-Ansicht (läuft überall flüssig)" };
        ck3d.Click += (_, _) => { _3d = ck3d.IsChecked == true; Apply3D(); };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ckScale = new CheckBox { Content = "Echter Maßstab", IsChecked = LifeScene.TrueScale, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
                                     ToolTip = "Größen und Abstände linear statt gestaucht: ein Überriese ist dann wirklich 1000-mal so groß wie die Sonne, ein weißer Zwerg winzig." };
        ckScale.Click += (_, _) => { LifeScene.TrueScale = ckScale.IsChecked == true; _view3d.Snap(); if (_m != null) Refresh(true); };
        var ckOrb = new CheckBox { Content = "Planetenbahnen", IsChecked = LifeScene.Orbits, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
                                   ToolTip = "Bahnen von Merkur bis Neptun im selben Maßstab wie der Stern – so sieht man, was ein Riese verschlucken würde." };
        ckOrb.Click += (_, _) => { LifeScene.Orbits = ckOrb.IsChecked == true; if (_m != null) Refresh(true); };
        var ckFlow = new CheckBox { Content = "Nebel fließen", IsChecked = LifeScene.Flow, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
                                    ToolTip = "Strömung im Nebel: Wirbel (Curl-Noise), Ausströmen und Abdampfen zur Lichtquelle." };
        ckFlow.Click += (_, _) => { LifeScene.Flow = ckFlow.IsChecked == true; if (_m != null) Refresh(true); };
        btns.Children.Add(ck3d); btns.Children.Add(cut); btns.Children.Add(restart); btns.Children.Add(_btnPlay);
        DockPanel.SetDock(btns, Dock.Right);
        head.Children.Add(btns);
        var title = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock { Text = "Sternenleben", Style = St("H1") });
        var help = new Button { Style = St("HelpButton"), Margin = new Thickness(12, 2, 0, 0) };
        help.Click += (_, _) => (Application.Current.MainWindow as MainWindow)?.ShowHelp("star");
        titleRow.Children.Add(help);
        title.Children.Add(titleRow);
        title.Children.Add(new TextBlock { Text = "Von der Gaswolke bis zum Ende – Masse, Metallizität und Rotation bestimmen Weg und Schicksal eines Sterns.", Style = St("Hint"), FontSize = 13 });
        head.Children.Add(title);
        Children.Add(head);

        // ---- Mitte: Einstellungen | Ansicht | Physik
        var mid = new Grid();
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
        SetRow(mid, 1);
        Children.Add(mid);

        var set = new StackPanel { Margin = new Thickness(16, 12, 16, 16) };
        var setRoot = set;
        (Slider sl, TextBlock val) SliderRow(string label, double min, double max, double v)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 12, 0, 5) };
            var tv = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(8, 0, 0, 0) }.Res(TextBlock.FontFamilyProperty, "NumFont");
            DockPanel.SetDock(tv, Dock.Right);
            // lange Bezeichnung kürzen statt unter den Wert zu laufen; ganz im Tooltip
            dp.Children.Add(tv); dp.Children.Add(new TextBlock { Text = label, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = label }.Res(TextBlock.ForegroundProperty, "Sub"));
            set.Children.Add(dp);
            var sl = new Slider { Minimum = min, Maximum = max, Value = v };
            set.Children.Add(sl);
            return (sl, tv);
        }
        set.Children.Add(Sec("Vorhersage", new Thickness(0, 0, 0, 6)));
        _ending = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "Accent");
        _life = new TextBlock { Style = St("Hint"), FontSize = 12.5 };
        set.Children.Add(_ending); set.Children.Add(_life);
        set.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 14, 0, 12) }.Res(Border.BackgroundProperty, "Stroke"));
        set.Children.Add(Sec("Anfangsmasse", new Thickness(0, 0, 0, 2)));
        (_slMass, _massVal) = SliderRow("Masse (Sonnenmassen)", Math.Log10(0.03), Math.Log10(300), 0);
        set.Children[^2].SetValue(MarginProperty, new Thickness(0, 4, 0, 5));
        var presets = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (n, mm, tip) in new[]
        {
            ("Brauner Zwerg", 0.05, "Zu leicht für Wasserstofffusion"), ("Proxima Cen", 0.12, "Roter Zwerg, unser nächster Nachbar"), ("Sonne", 1.0, "Unsere Sonne"),
            ("Sirius A", 2.06, "Hellster Stern am Nachthimmel"), ("Wega", 5.0, "Mittelschwerer Stern → weißer Zwerg"), ("Beteigeuze", 18.0, "Roter Überriese → Supernova"),
            ("Rigel", 21.0, "Blauer Überriese"), ("η Carinae", 100.0, "Leuchtkräftiger Blauer Veränderlicher"), ("R136a1", 200.0, "Schwerster bekannter Stern"),
        })
        {
            var b = new Button { Style = St("GhostButton"), Content = n, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 6), FontSize = 11.5, ToolTip = tip };
            b.Click += (_, _) => _slMass.Value = Math.Log10(mm);
            presets.Children.Add(b);
        }
        set.Children.Add(presets);
        set.Children.Add(Sec("Weitere Eigenschaften", new Thickness(0, 16, 0, 0)));
        (_slZ, _zVal) = SliderRow("Metallizität (schwere Elemente)", Math.Log10(1e-5), Math.Log10(0.04), Math.Log10(0.014));
        set.Children.Add(new TextBlock { Text = "Sterne der ersten Generation (Pop. III) waren fast metallfrei: kaum Winde, heißer, blauer – und konnten als Paarinstabilitäts-Supernova enden.", Style = St("Hint") });
        (_slRot, _rotVal) = SliderRow("Rotation (Anteil der Zerreißgeschwindigkeit)", 0, 0.9, 0.1);
        set.Children.Add(new TextBlock { Text = "Schnelle Rotation mischt das Innere, verlängert das Leben und kann bei schweren Sternen einen Gammablitz oder einen Magnetar erzeugen.", Style = St("Hint") });
        _ckComp = new CheckBox { Content = "Begleitstern", Margin = new Thickness(0, 14, 0, 0), FontWeight = FontWeights.SemiBold,
                                 ToolTip = "Doppelstern: Wird der Stern größer als seine Roche-Grenze, fließt seine Hülle zum Begleiter." };
        set.Children.Add(_ckComp);
        var compPanel = new StackPanel { Visibility = Visibility.Collapsed };
        set.Children.Add(compPanel);
        var host0 = set; set = compPanel;
        (_slComp, _compVal) = SliderRow("Masse des Begleiters (Anteil der eigenen Masse)", 0.1, 1, 0.6);
        (_slSep, _sepVal) = SliderRow("Bahnabstand (AE)", Math.Log10(0.05), Math.Log10(3000), 0);
        set.Children.Add(new TextBlock { Text = "Eng: Der Begleiter streift die Hülle ab (gestrippte Sterne, Typ IIb/Ib/c, Helium-Weiße Zwerge). Mittel: bipolarer Nebel. " +
                                                "Ein schwerer weißer Zwerg in enger Bahn kann später als Typ-Ia-Supernova explodieren.", Style = St("Hint") });
        set = host0;
        set.Children.Add(Sec("Darstellung", new Thickness(0, 18, 0, 2)));
        foreach (var ck in new[] { ckScale, ckOrb, ckFlow }) { ck.Margin = new Thickness(0, 8, 0, 0); set.Children.Add(ck); }
        // Nebelform: automatisch aus Masse, Phase, Rotation, Begleiter – oder von Hand überschreiben
        set.Children.Add(new TextBlock { Text = "Nebelform", FontSize = 12, Margin = new Thickness(0, 14, 0, 5) }.Res(TextBlock.ForegroundProperty, "Sub"));
        var shapeBox = new ComboBox { FontSize = 12, ItemsSource = LifeScene.ShapeNames, SelectedIndex = LifeScene.ShapeOverride,
                                      ToolTip = "Automatisch wählt die Form aus den Sternwerten. Eine andere Wahl zeigt diese Form um das aktuelle Objekt." };
        shapeBox.SelectionChanged += (_, _) => { LifeScene.ShapeOverride = Math.Max(shapeBox.SelectedIndex, 0); if (_m != null) Refresh(true); };
        set.Children.Add(shapeBox);
        set.Children.Add(new TextBlock { Text = "Farbdarstellung der Nebel", FontSize = 12, Margin = new Thickness(0, 10, 0, 5) }.Res(TextBlock.ForegroundProperty, "Sub"));
        var palBox = new ComboBox { FontSize = 12, ItemsSource = LifeScene.PaletteNames, SelectedIndex = LifeScene.Palette,
                                    ToolTip = "Echtfarben wie fürs Auge, oder wie Astronomen Schmalband-Aufnahmen einfärben (Hubble), oder Infrarot wie das James-Webb-Teleskop" };
        palBox.SelectionChanged += (_, _) => { LifeScene.Palette = Math.Max(palBox.SelectedIndex, 0); if (_m != null) Refresh(true); };
        set.Children.Add(palBox);
        // Zufall: Seed für alles, was in der Natur zufällig ist (Form-Details des Nebels) – die Entwicklung bleibt gleich
        set.Children.Add(new TextBlock { Text = "Zufall (Seed) für den Nebel", FontSize = 12, Margin = new Thickness(0, 14, 0, 5) }.Res(TextBlock.ForegroundProperty, "Sub"));
        var seedRow = new DockPanel();
        var dice = new Button { Style = St("GhostButton"), Content = "Neu würfeln", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0), FontSize = 11.5,
                                ToolTip = "Gleicher Stern, anderer Zufall: Neigung, Klumpen, Filamente und Asymmetrie des Nebels" };
        DockPanel.SetDock(dice, Dock.Right);
        _seedBox = new TextBox { Text = _seed.ToString(), FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Eine Zahl merken, um denselben Nebel wiederzubekommen" };
        seedRow.Children.Add(dice); seedRow.Children.Add(_seedBox);
        set.Children.Add(seedRow);
        void ApplySeed() { if (_m != null) { _m.Seed = _seed; Refresh(true); } }
        dice.Click += (_, _) => { _seed = Random.Shared.Next(1, 100000); _seedBox.Text = _seed.ToString(); ApplySeed(); };
        _seedBox.LostFocus += (_, _) => { if (int.TryParse(_seedBox.Text, out int v)) { _seed = v; ApplySeed(); } else _seedBox.Text = _seed.ToString(); };
        _seedBox.KeyDown += (_, e) => { if (e.Key == Key.Enter && int.TryParse(_seedBox.Text, out int v)) { _seed = v; ApplySeed(); } };
        _ckComp.Click += (_, _) => { compPanel.Visibility = _ckComp.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; Rebuild(); };
        _slComp.ValueChanged += (_, _) => { if (_ckComp.IsChecked == true) Rebuild(); };
        _slSep.ValueChanged += (_, _) => { if (_ckComp.IsChecked == true) Rebuild(); };
        var wi = new CheckBox { Content = "Was-wäre-wenn-Modus", Margin = new Thickness(0, 16, 0, 0), FontWeight = FontWeights.SemiBold,
                                ToolTip = "Naturgesetze verstellen: Was passiert, wenn die Fusion schneller läuft oder die Winde stärker wehen?" };
        set.Children.Add(wi);
        var wiPanel = new StackPanel { Visibility = Visibility.Collapsed };
        set.Children.Add(wiPanel);
        var host = set; set = wiPanel;
        var (slF, fVal) = SliderRow("Fusionsrate (Energieerzeugung)", -2, 2, 0);
        set.Children.Add(new TextBlock { Text = "Mehr Energie bläht den Stern auf (kühler, röter) und verbrennt den Vorrat schneller – das Leben wird kürzer. Weniger Energie: kompakter, heißer, langlebiger.", Style = St("Hint") });
        var (slW, wVal) = SliderRow("Stärke der Sternwinde", 0, 3, 1);
        set.Children.Add(new TextBlock { Text = "Starke Winde tragen Masse ab: Schwere Sterne verlieren ihre Hülle (Wolf-Rayet), enden eher als Neutronenstern; weiße Zwerge werden leichter.", Style = St("Hint") });
        set = host;
        fVal.Text = "1×"; wVal.Text = "1×";
        slF.ValueChanged += (_, _) => { _fusion = Math.Pow(2, slF.Value); fVal.Text = $"{_fusion:0.##}×"; if (_whatIf) Rebuild(); };
        slW.ValueChanged += (_, _) => { _wind = slW.Value; wVal.Text = $"{_wind:0.##}×"; if (_whatIf) Rebuild(); };
        wi.Click += (_, _) => { _whatIf = wi.IsChecked == true; wiPanel.Visibility = _whatIf ? Visibility.Visible : Visibility.Collapsed; Rebuild(); };

        (_slSpeed, _speedVal) = SliderRow("Abspieltempo", -2, 3, 0);
        mid.Children.Add(new Border { Style = St("CardBox"), Padding = new Thickness(0), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = setRoot } });

        // Ansicht mit Einblendung
        var viewHost = _viewHost = new Grid();
        var stack = new Grid();
        stack.Children.Add(_view3d); stack.Children.Add(_view); stack.Children.Add(_fade2d); stack.Children.Add(_overlay);
        viewHost.Children.Add(new Border { BorderThickness = new Thickness(1), ClipToBounds = true, Child = stack, Background = Brushes.Black }
            .Res(Border.CornerRadiusProperty, "Rad").Res(Border.BorderBrushProperty, "Stroke"));
        _hint3d = new TextBlock { Text = "Ziehen: drehen · Mausrad: zoomen · Doppelklick: zurücksetzen", FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(150, 170, 180, 200)),
                                  HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 14, 8), IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap, MaxWidth = 200, TextAlignment = TextAlignment.Right };
        viewHost.Children.Add(_hint3d);
        var ov = new StackPanel { Margin = new Thickness(18, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        _phase = new TextBlock { FontSize = 24, Foreground = Brushes.White }.Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight");
        _age = new TextBlock { FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(170, 180, 200)) };
        _age.TextWrapping = TextWrapping.Wrap; _age.MaxWidth = 520;
        _stats = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 520, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(150, 160, 180)), Margin = new Thickness(0, 6, 0, 0) };
        ov.Children.Add(_phase); ov.Children.Add(_age); ov.Children.Add(_stats);
        viewHost.Children.Add(ov);
        Grid.SetColumn(viewHost, 2);
        mid.Children.Add(viewHost);

        // Physik
        var right = new StackPanel { Margin = new Thickness(16, 12, 16, 16) };
        right.Children.Add(Sec("Hertzsprung-Russell-Diagramm", new Thickness(0)));
        _hr.Height = 270; _hr.Margin = new Thickness(0, 6, 0, 0);
        right.Children.Add(_hr);
        right.Children.Add(Sec("Zusammensetzung des Kerns", new Thickness(0, 14, 0, 6)));
        _comp.Height = 60;
        right.Children.Add(_comp);
        right.Children.Add(Sec("Fusion", new Thickness(0, 12, 0, 4)));
        _coreTxt = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "Text");
        _rx = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), FontFamily = new FontFamily("Cambria Math, Segoe UI") }.Res(TextBlock.ForegroundProperty, "Warn");
        right.Children.Add(_coreTxt); right.Children.Add(_rx);
        _phaseHead = Sec("", new Thickness(0, 14, 0, 4));
        _text = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 18 }.Res(TextBlock.ForegroundProperty, "Sub");
        right.Children.Add(_phaseHead); right.Children.Add(_text);
        var rb = new Border { Style = St("CardBox"), Padding = new Thickness(0), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = right } };
        Grid.SetColumn(rb, 4);
        mid.Children.Add(rb);

        // ---- Zeitleiste
        _tl.Height = 54; _tl.Margin = new Thickness(0, 12, 0, 0); _tl.Cursor = Cursors.Hand;
        _tl.Seek += u => { _u = u; _view.SnapZoom(); _view3d.Snap(); Refresh(true); };
        SetRow(_tl, 2);
        Children.Add(_tl);

        _slMass.ValueChanged += (_, _) => Rebuild();
        _slZ.ValueChanged += (_, _) => Rebuild();
        _slRot.ValueChanged += (_, _) => Rebuild();
        _slSpeed.ValueChanged += (_, _) => { _speed = Math.Pow(2, _slSpeed.Value); _speedVal.Text = $"{_speed:0.##}×"; };
        _speedVal.Text = "1×";
        Rebuild();
        _hook = new FrameHook(Tick);
        IsVisibleChanged += (_, _) => { _hook.On = IsVisible; _last = DateTime.UtcNow; Apply3D(); };
        Collapsible(mid, 0, 1, 290, "star.left", true);
        Collapsible(mid, 4, 3, 380, "star.right", false);
    }

    /// <summary>Testbilder: Stern wählen, an eine Stelle (Anteil der Zeitleiste) springen.</summary>
    public void ShotSet(double m, double z) { _slZ.Value = Math.Log10(z); _slMass.Value = Math.Log10(m); _play = false; UpdatePlay(); }
    public void ShotCam(double yaw, double pitch) { if (double.IsNaN(yaw)) { _view3d.Cam.Auto = true; return; } _view3d.Cam.Auto = false; _view3d.Cam.Yaw = yaw; _view3d.Cam.Pitch = pitch; }
    public void ShotSeek(double f) { _u = f * _m.Segs.Count; _play = false; _view.SnapZoom(); _view3d.Snap(); Refresh(true); }

    void Apply3D()
    {
        bool on = _3d && IsVisible;
        _view3d.Active = on;
        _view3d.Visibility = _3d ? Visibility.Visible : Visibility.Collapsed;
        _view.Visibility = _3d ? Visibility.Collapsed : Visibility.Visible;
        _overlay.Visibility = _3d ? Visibility.Visible : Visibility.Collapsed;
        _hint3d.Visibility = _3d ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Weicher Übergang zwischen den Phasen: das letzte Bild verblasst über dem neuen.</summary>
    void CrossFade()
    {
        if (_3d) { _view3d.CrossFade(); return; }
        if (_view.ActualWidth < 10) return;
        var dpi = VisualTreeHelper.GetDpi(_view);
        var rtb = new RenderTargetBitmap((int)(_view.ActualWidth * dpi.DpiScaleX), (int)(_view.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        rtb.Render(_view);
        _fade2d.Source = rtb;
        _fade2d.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromSeconds(1.4)));
    }

    /// <summary>Seitenspalte einklappbar machen (Knopf in der Lücke daneben), Zustand wird gemerkt.</summary>
    static void Collapsible(Grid g, int col, int gapCol, double width, string key, bool left)
    {
        var card = g.Children.OfType<FrameworkElement>().First(c => Grid.GetColumn(c) == col);
        bool hidden = Panels.Get(key + ".hidden", 0) > 0;
        var btn = Panels.IconButton("", "Leiste ein-/ausklappen");
        btn.HorizontalAlignment = HorizontalAlignment.Center; btn.VerticalAlignment = VerticalAlignment.Top; btn.Margin = new Thickness(-4, 2, -4, 0);
        Grid.SetColumn(btn, gapCol);
        Panel.SetZIndex(btn, 10);
        g.Children.Add(btn);
        void Apply()
        {
            card.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            g.ColumnDefinitions[col].Width = new GridLength(hidden ? 0 : width);
            ((TextBlock)btn.Content).Text = (hidden ^ left) ? "\uE76C" : "\uE76B";       // Pfeil zur Leiste hin bzw. weg
        }
        btn.Click += (_, _) => { hidden = !hidden; Panels.Set(key + ".hidden", hidden ? 1 : 0); Apply(); };
        Apply();
    }

    /// <summary>Größe und Masse begreifbar: Vergleich mit Erde, Sonne und den Planetenbahnen.</summary>
    static string SizeText(double R, double M)
    {
        double au = R / 215.03, earths = R * 109.1;
        string size;
        if (R < 0.002) size = $"Durchmesser {2 * R * StellarModel.RSunKm:#,0} km – so groß wie eine Großstadt";
        else if (R < 0.05) size = $"so groß wie {earths:0.#} Erde{(earths >= 1.95 ? "n" : "")}";
        else if (au < 0.387 * 0.8) size = R < 1.5 ? $"{earths:0} Erden würden nebeneinander quer hineinpassen" : $"{R:0.#}-mal so groß wie die Sonne";
        else
        {
            int k = -1;
            for (int i = 0; i < LifeScene.OrbitAU.Length; i++) if (LifeScene.OrbitAU[i] <= au) k = i;
            size = k < 0 ? $"reicht fast bis zur Bahn des Merkur ({R:0}-mal die Sonne)"
                 : k >= 6 ? "größer als das ganze Planetensystem bis Neptun"
                 : $"würde alles bis zur Bahn {(LifeScene.OrbitNames[k] == "Erde" ? "der Erde" : "von " + LifeScene.OrbitNames[k])} verschlucken ({R:0}-mal die Sonne)";
        }
        return $"Größe: {size}   ·   Masse = {M * 332946:#,0} Erden";
    }

    void UpdatePlay()
    {
        _btnPlay.Content = Loc.T(_play ? "Pause" : "Abspielen");
        _btnPlay.Tag = _play ? "" : "";
    }

    void Rebuild()
    {
        if (_slMass == null || _slZ == null || _slRot == null) return;
        double m = Math.Pow(10, _slMass.Value), z = Math.Pow(10, _slZ.Value), rot = _slRot.Value;
        double frac = _m == null ? 0 : _u / _m.Segs.Count;
        int group = _m == null ? 0 : _m.Segs[Math.Clamp((int)_u, 0, _m.Segs.Count - 1)].Group;
        bool comp = _ckComp?.IsChecked == true;
        double cm = comp ? m * _slComp.Value : 0, sep = comp ? Math.Pow(10, _slSep.Value) : 0;
        _m = new StellarModel(m, z, rot, _whatIf ? _fusion : 1, _whatIf ? _wind : 1, cm, sep) { Seed = _seed };
        if (_compVal != null)
        {
            _compVal.Text = $"{_slComp.Value:0.00} · {cm:0.##} M☉";
            _sepVal.Text = (sep < 1 ? $"{sep:0.00} AE" : $"{sep:0} AE") + (double.IsFinite(_m.RocheR) ? $" · Roche {_m.RocheR:0} R☉" : "");
        }
        // an derselben Stelle des Lebens weitermachen (gleiche Lebensphase)
        int k = _m.Segs.FindIndex(s => s.Group >= group);
        _u = frac == 0 ? 0 : k >= 0 ? k : 0;
        _massVal.Text = m < 0.1 ? $"{m:0.000} M☉" : m < 10 ? $"{m:0.00} M☉" : $"{m:0} M☉";
        _zVal.Text = $"{z:0.#####}" + (z < 1e-4 ? " (Pop. III)" : z < 0.004 ? " (Pop. II)" : z > 0.02 ? " (metallreich)" : " (Pop. I, Sonne 0,014)");
        _rotVal.Text = $"{rot * 100:0} %";
        _ending.Text = _m.Ending + (_whatIf && (Math.Abs(_fusion - 1) > 0.01 || Math.Abs(_wind - 1) > 0.01) ? "  (Was-wäre-wenn)" : "");
        var ms = _m.Segs.FirstOrDefault(s => s.Name == "Hauptreihe");
        double toEnd = _m.Segs.Where(s => s.Group < 5).Sum(s => s.Years);
        _life.Text = (ms != null ? $"Hauptreihe: {StellarModel.Fmt(ms.Years)} · " : "") + $"Leben bis zum Ende: {StellarModel.Fmt(toEnd)}\nÜberrest: {_m.Remnant}";
        _view.Model = _m; _hr.Model = _m; _tl.Model = _m; _overlay.Model = _m;
        if (_lastSeg >= 0) CrossFade();
        _lastSeg = -1;
        _shownSeg = -1;
        _view.SnapZoom();
        Refresh(true);
    }

    void Tick()
    {
        var now = DateTime.UtcNow;
        double dt = Math.Min((now - _last).TotalSeconds, 0.1);
        _last = now;
        _view.Time += dt;
        if (_play)
        {
            var s = _m.Segs[Math.Clamp((int)_u, 0, _m.Segs.Count - 1)];
            // große Ereignisse (Helium-Blitz, Kollaps, Supernova, Nebel) laufen langsamer, damit man sie verfolgen kann
            double slow = s.Event || s.Look is Look.Nebula or Look.Supernova ? 0.35 : 1;
            _u += dt * _speed * slow / (3.2 * s.Weight);
            // letzter Abschnitt (Überrest) läuft endlos weiter, bleibt aber am Ende stehen
            if (_u >= _m.Segs.Count - 0.0001) { _u = _m.Segs.Count - 0.0001; _play = false; UpdatePlay(); }
        }
        _textTimer += dt;
        Refresh(_textTimer > 0.12);
    }

    void Refresh(bool texts)
    {
        var st = _m.At(_u);
        // Übergänge verwandeln das Objekt selbst; überblendet wird nur beim Wechsel zwischen Stern- und Lochszene bzw. in 2D
        // Überblenden nur, wenn sich die Art des Objekts ändert (Stern → Nebel, → Loch …); Phasen eines Sterns gehen fließend
        // ineinander über, weil Größe, Farbe und Schalen stetig aus dem Zustand folgen
        static int Kind(Look l) => l is Look.Star or Look.Flash or Look.Collapse ? 0 : 10 + (int)l;
        Look a = _m.Segs[st.Seg].Look, b = _lastSeg >= 0 ? _m.Segs[_lastSeg].Look : a;
        if (_lastSeg >= 0 && st.Seg != _lastSeg && (_3d ? (a == Look.BlackHole) != (b == Look.BlackHole) : Kind(a) != Kind(b))) CrossFade();
        _lastSeg = st.Seg;
        _view.S = st; _hr.S = st; _tl.U = _u; _comp.Core = st.Core; _overlay.S = st;
        if (_3d)
        {
            _view3d.Update(_m, st, _view.Cut, _view.Time); _overlay.ExternalPpr = _view3d.PixelsPerRsun;
            _overlay.Project = _view3d.Project; _overlay.CamPos3 = _view3d.CamPos; _overlay.StarSceneR = LifeScene.SceneR(_m, st.R);
            _overlay.InvalidateVisual();
        }
        else _view.InvalidateVisual();
        _hr.InvalidateVisual(); _tl.InvalidateVisual();
        if (!texts) return;
        _textTimer = 0;
        var seg = _m.Segs[st.Seg];
        _comp.InvalidateVisual();
        _phase.Text = seg.Name;
        _age.Text = $"Alter: {StellarModel.Fmt(st.Age)}   ·   in dieser Phase: {StellarModel.Fmt(seg.Years * st.Prog)} von {StellarModel.Fmt(seg.Years)}";
        double kgps = st.L * StellarModel.LSunW / (StellarModel.C * StellarModel.C);
        string rTxt = st.R < 0.01 ? $"{st.R * StellarModel.RSunKm:#,0} km" : $"{st.R:0.###} R☉";
        bool compact = seg.Look is Look.BlackHole or Look.Nothing;
        _stats.Text = compact
            ? $"Masse {st.M:0.##} M☉" + (seg.Look == Look.BlackHole ? $"   ·   Ereignishorizont Ø {2 * 2.95 * st.M:0} km" : "")
            : $"Radius {rTxt}   ·   Temperatur {st.T:#,0} K   ·   Leuchtkraft {SL.Sci(st.L, "L☉")}   ·   Masse {st.M:0.###} M☉\n{SizeText(st.R, st.M)}";
        if (_shownSeg != st.Seg)
        {
            _shownSeg = st.Seg;
            _phaseHead.Text = seg.Name;
            _text.Text = seg.Text;
            _rx.Text = seg.Reactions.Length > 0 ? string.Join("\n", seg.Reactions) : "";
        }
        _coreTxt.Text = $"Kern: {seg.Core}" + (seg.ShellBurn != "" ? $"\nSchale: {seg.ShellBurn}" : "") +
                        $"\nKerntemperatur {SL.Sci(st.Tc, "K")}   ·   Dichte {SL.Sci(st.Rho, "g/cm³")}" +
                        (compact || seg.Look is Look.WhiteDwarf or Look.NeutronStar or Look.Magnetar or Look.Cloud ? "" : $"\nStrahlt jede Sekunde {SL.Sci(kgps / 1000, "Tonnen")} Masse als Energie ab (E = mc²)");
    }
}
