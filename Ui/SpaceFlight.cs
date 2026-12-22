using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrimSieb.Ui;

/// <summary>
/// Hintergrund der Startseite: eine langsame Kamerafahrt durchs All. Schichten von hinten nach vorn:
///  1. ferner Nebel (prozedural, einmal beim Start berechnet), zoomt kaum – sehr weit weg,
///  2. ein Schwarzes Loch in der Ferne, einmalig mit dem eigenen Raytracer gerendert (zwischengespeichert),
///  3. nahe Staubschleier, die mit Überblenden endlos auf die Kamera zukommen (Parallaxe),
///  4. Sternenflug: ≈ 2000 Sterne im Raum, die an der Kamera vorbeiziehen (eigene Bitmap, halbe Auflösung).
/// Gezeichnet wird nur, solange die Startseite sichtbar ist und kein Test läuft (<see cref="Paused"/>) – dann hängt
/// nichts an der Bildschirmaktualisierung und es entsteht keine Last.
/// </summary>
public sealed class SpaceFlight : Grid
{
    readonly Image _far = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    readonly Image _hero = new() { Stretch = Stretch.Uniform, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
    readonly Image _dustA = new() { Stretch = Stretch.UniformToFill, Opacity = 0 }, _dustB = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    readonly Image _stars = new() { Stretch = Stretch.Fill };
    readonly ScaleTransform _farS = new(), _heroS = new(), _dustAS = new(), _dustBS = new();
    readonly TranslateTransform _farT = new(), _heroT = new();
    // eigener 30-Hz-Takt statt der Bildschirmschleife: die Fahrt ist langsam, halbe Bildrate spart die Hälfte der Last
    readonly System.Windows.Threading.DispatcherTimer _timer = new(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    WriteableBitmap _bmp;
    int _bw, _bh;
    float[] _acc;
    readonly Star[] _st = new Star[2000];
    readonly Random _rnd = new(11);
    DateTime _last = DateTime.UtcNow;
    double _t, _fade;
    bool _paused, _loaded;

    struct Star { public float X, Y, Z, R, G, B, Size; }

    public SpaceFlight()
    {
        ClipToBounds = true;
        Background = new SolidColorBrush(Color.FromRgb(3, 4, 8));
        _far.RenderTransformOrigin = new Point(0.5, 0.5);
        _far.RenderTransform = new TransformGroup { Children = { _farS, _farT } };
        _hero.RenderTransformOrigin = new Point(0.5, 0.5);
        _hero.RenderTransform = new TransformGroup { Children = { _heroS, _heroT } };
        _hero.Margin = new Thickness(0, -70, -110, 0);
        foreach (var (img, s) in new[] { (_dustA, _dustAS), (_dustB, _dustBS) }) { img.RenderTransformOrigin = new Point(0.5, 0.5); img.RenderTransform = s; }
        RenderOptions.SetBitmapScalingMode(_stars, BitmapScalingMode.Linear);
        Children.Add(_far); Children.Add(_hero); Children.Add(_dustA); Children.Add(_dustB); Children.Add(_stars);
        // Vignette: Ränder abdunkeln, links etwas mehr (dort steht der Text)
        Children.Add(new Border
        {
            Background = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0, 0, 0, 0), 0.45), new(Color.FromArgb(150, 0, 0, 0), 1.0),
            }) { RadiusX = 0.75, RadiusY = 0.8, Center = new Point(0.6, 0.45), GradientOrigin = new Point(0.6, 0.45) },
            IsHitTestVisible = false,
        });
        Children.Add(new Border
        {
            Background = new LinearGradientBrush(Color.FromArgb(170, 3, 4, 8), Color.FromArgb(0, 3, 4, 8), new Point(0, 0), new Point(0.65, 0)),
            IsHitTestVisible = false,
        });
        for (int i = 0; i < _st.Length; i++) _st[i] = NewStar(true);
        _timer.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => Update();
        SizeChanged += (_, _) => Resize();
        Loaded += (_, _) => { if (!_loaded) { _loaded = true; _ = LoadAsync(); } Update(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>Während Tests: Animation anhalten (keine Last für CPU und Grafikkarte).</summary>
    public bool Paused { get => _paused; set { _paused = value; Update(); } }

    void Update()
    {
        bool run = IsVisible && !_paused && Window.GetWindow(this)?.WindowState != WindowState.Minimized;
        if (run && !_timer.IsEnabled) _last = DateTime.UtcNow;
        if (run) _timer.Start(); else _timer.Stop();
    }

    Star NewStar(bool anywhere)
    {
        // Farbe nach Spektralklasse: meist weißlich-blau, einige gelb/orange, selten rot
        double k = _rnd.NextDouble();
        (float r, float g, float b) = k < 0.55 ? (0.78f, 0.86f, 1f) : k < 0.8 ? (1f, 0.95f, 0.85f) : k < 0.95 ? (1f, 0.8f, 0.55f) : (1f, 0.6f, 0.45f);
        float br = (float)Math.Pow(_rnd.NextDouble(), 3) * 1.6f + 0.15f;
        return new Star
        {
            X = (float)(_rnd.NextDouble() * 2 - 1) * 60, Y = (float)(_rnd.NextDouble() * 2 - 1) * 36,
            Z = anywhere ? (float)(_rnd.NextDouble() * 99 + 1) : 100,
            R = r * br, G = g * br, B = b * br, Size = 0.6f + (float)_rnd.NextDouble() * 0.9f,
        };
    }

    void Resize()
    {
        int w = Math.Max(64, (int)(ActualWidth / 2)), h = Math.Max(64, (int)(ActualHeight / 2));
        if (w == _bw && h == _bh) return;
        _bw = w; _bh = h;
        _bmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
        _acc = new float[w * h * 3];
        _stars.Source = _bmp;
    }

    unsafe void Tick()
    {
        var now = DateTime.UtcNow;
        double dt = Math.Min((now - _last).TotalSeconds, 0.1);
        _last = now;
        _t += dt;
        if (_bmp == null) Resize();
        if (_bmp == null) return;
        // ---- Kamerabewegung: langsame Fahrt vorwärts mit leichtem Schwenk
        double yaw = 0.25 * Math.Sin(_t * 0.031), pitch = 0.12 * Math.Sin(_t * 0.023 + 1);
        _fade = Math.Min(1, _fade + dt * 0.5);
        _farS.ScaleX = _farS.ScaleY = 1.12 + 0.04 * Math.Sin(_t * 0.017);
        _farT.X = -yaw * 40; _farT.Y = pitch * 30;
        _heroS.ScaleX = _heroS.ScaleY = 0.92 + 0.12 * (0.5 - 0.5 * Math.Cos(_t * 0.012));
        _heroT.X = -yaw * 70; _heroT.Y = pitch * 50;
        // nahe Schleier: zwei Kopien, die nacheinander heranzoomen und wieder verblassen → endlose Fahrt
        for (int k = 0; k < 2; k++)
        {
            double f = (_t / 38.0 + k * 0.5) % 1.0;
            var s = k == 0 ? _dustAS : _dustBS;
            s.ScaleX = s.ScaleY = 1.0 + 1.6 * f * f;
            (k == 0 ? _dustA : _dustB).Opacity = _dustA.Source == null ? 0 : Math.Sin(Math.PI * f) * 0.55 * _fade;
        }
        if (_far.Source != null) _far.Opacity = _fade;
        if (_hero.Source != null) _hero.Opacity = Math.Min(_hero.Opacity + dt * 0.4, 0.95);

        // ---- Sterne
        Array.Clear(_acc);
        int W = _bw, H = _bh;
        float focal = H * 0.9f, cx = W * 0.5f + (float)(yaw * W * 0.25), cy = H * 0.5f - (float)(pitch * H * 0.25);
        float speed = 6f * (float)dt;
        for (int i = 0; i < _st.Length; i++)
        {
            ref var s = ref _st[i];
            float z0 = s.Z;
            s.Z -= speed;
            if (s.Z < 0.6f) { s = NewStar(false); continue; }
            float sx = cx + focal * s.X / s.Z, sy = cy + focal * s.Y / s.Z;
            if (sx < -20 || sy < -20 || sx > W + 20 || sy > H + 20) { if (s.Z < 60) s = NewStar(false); continue; }
            float near = Math.Clamp(1 - s.Z / 100, 0, 1);
            float br = near * near * 1.4f + 0.05f;
            float rad = s.Size * (0.5f + 2.2f * near * near);
            // Bewegungsspur: Strecke vom vorigen Ort (nahe Sterne ziehen kurze Striche)
            float px = cx + focal * s.X / z0, py = cy + focal * s.Y / z0;
            float len = MathF.Sqrt((sx - px) * (sx - px) + (sy - py) * (sy - py));
            int steps = Math.Clamp((int)(len / 0.7f), 1, 10);
            for (int j = 0; j < steps; j++)
            {
                float u = steps == 1 ? 0 : j / (float)(steps - 1);
                Splat(px + (sx - px) * u, py + (sy - py) * u, rad, s.R * br / steps * (0.4f + 0.6f * u), s.G * br / steps * (0.4f + 0.6f * u), s.B * br / steps * (0.4f + 0.6f * u));
            }
        }
        _bmp.Lock();
        var p = (uint*)_bmp.BackBuffer;
        int stride = _bmp.BackBufferStride / 4;
        for (int y = 0; y < H; y++)
        {
            uint* row = p + y * stride;
            int o = y * W * 3;
            for (int x = 0; x < W; x++, o += 3)
            {
                float r = _acc[o], g = _acc[o + 1], b = _acc[o + 2];
                if (r + g + b < 0.004f) { row[x] = 0; continue; }
                // weiche Sättigung, vormultipliziert: Alpha = hellster Kanal
                r = r / (1 + r); g = g / (1 + g); b = b / (1 + b);
                float a = Math.Max(r, Math.Max(g, b));
                row[x] = ((uint)(a * 255) << 24) | ((uint)(r * 255) << 16) | ((uint)(g * 255) << 8) | (uint)(b * 255);
            }
        }
        _bmp.AddDirtyRect(new Int32Rect(0, 0, W, H));
        _bmp.Unlock();
    }

    void Splat(float x, float y, float rad, float r, float g, float b)
    {
        int W = _bw, H = _bh;
        int x0 = (int)MathF.Floor(x - rad - 1), x1 = (int)MathF.Ceiling(x + rad + 1), y0 = (int)MathF.Floor(y - rad - 1), y1 = (int)MathF.Ceiling(y + rad + 1);
        float inv = 1f / (rad * rad * 0.5f + 0.25f);
        for (int yy = Math.Max(y0, 0); yy <= Math.Min(y1, H - 1); yy++)
            for (int xx = Math.Max(x0, 0); xx <= Math.Min(x1, W - 1); xx++)
            {
                float dx = xx + 0.5f - x, dy = yy + 0.5f - y;
                float w = MathF.Exp(-(dx * dx + dy * dy) * inv);
                if (w < 0.01f) continue;
                int o = (yy * W + xx) * 3;
                _acc[o] += r * w; _acc[o + 1] += g * w; _acc[o + 2] += b * w;
            }
    }

    // ------------------------------------------------------------------------------------------------ Bilder
    async Task LoadAsync()
    {
        var (far, dust) = await Task.Run(() => (Nebula(960, 540, 3, false), Nebula(960, 540, 17, true)));
        _far.Source = far; _dustA.Source = dust; _dustB.Source = dust;
        var hero = await Task.Run(LoadHero);
        if (hero != null) _hero.Source = hero;
        _hero.Height = Math.Max(260, ActualHeight * 0.62);
        SizeChanged += (_, _) => _hero.Height = Math.Max(260, ActualHeight * 0.62);
    }

    static string HeroPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrimSieb", "start_loch_v2.png");

    /// <summary>Wird von der Startseite angestoßen, solange nichts läuft: Schwarzes Loch einmalig rendern (≈ 2 s Grafikkarte).</summary>
    public static Func<bool> MayRender = () => true;

    static BitmapSource LoadHero()
    {
        try
        {
            if (!File.Exists(HeroPath))
            {
                if (!MayRender()) return null;
                RenderHero(HeroPath);
            }
            var dec = new PngBitmapDecoder(new Uri(HeroPath), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var src = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[w * h * 4];
            src.CopyPixels(px, w * 4, 0);
            // schwarzer Himmel → durchsichtig (Helligkeit als Deckkraft), zum Rand hin weich ausblenden; der Schatten des
            // Lochs (Stoßparameter ≈ 2,6) bleibt aber schwarz und deckend
            double shadow = 2.6 / (HeroDist * Math.Tan(HeroFov * Math.PI / 360)) * h / 2;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    double ex = Math.Min(Math.Min(x, w - 1 - x) / (0.12 * w), 1), ey = Math.Min(Math.Min(y, h - 1 - y) / (0.15 * h), 1);
                    double edge = ex * ey;
                    byte b = px[o], g = px[o + 1], r = px[o + 2];
                    double dc = Math.Sqrt((x - w / 2.0) * (x - w / 2.0) + (y - h / 2.0) * (y - h / 2.0));
                    double core = Math.Clamp((shadow * 0.97 - dc) / (shadow * 0.08), 0, 1);
                    byte a = (byte)Math.Max(Math.Max(r, Math.Max(g, b)), core * 255);
                    px[o] = (byte)(b * edge); px[o + 1] = (byte)(g * edge); px[o + 2] = (byte)(r * edge); px[o + 3] = (byte)(a * edge);
                }
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) { try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(HeroPath)!, "fehler.log"), $"{DateTime.Now}: Startbild: {ex}\n"); } catch { } return null; }
    }

    /// <summary>Gargantua-artiger Blick auf ein Schwarzes Loch (dünne Scheibe, flach von der Seite) ohne Sterne.</summary>
    const double HeroDist = 44, HeroFov = 30;

    public static void RenderHero(string path)
    {
        using var r = new Singularity.SingRenderer();
        const int W = 1280, H = 960;
        r.Resize(W, H, false, 1.0);
        var s = new Singularity.SingScene
        {
            Samples = 4, Quality = 2, Time = 40, Stars = false, Hydro = false, Particles = false, Belt = false, Jet = 0,
            DiskThick = 0.35, Fov = (float)HeroFov, Spin = 0.6, Temperature = 6400, Exposure = 1.0, FreezeParticles = true,
            Flare = 0.15, Streak = 0.2, Grain = 0, Vignette = 0, Chroma = 0, Neural = false, MaxSteps = 1500,
        };
        s.Orbit(HeroDist, 0.9, 0.09);
        var img = new byte[r.OutW * r.OutH * 4];
        const int frames = 12;
        for (int i = 0; i <= frames; i++) { s.Accumulate = 1f / (i + 1); r.Render(s, img); }
        s.Accumulate = 1f / (frames + 2);
        r.Render(s, img);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SelfTest.SavePng(img, r.OutW, r.OutH, path);
    }

    // ---- Nebel: verzerrtes Wertrauschen (fbm), Farbverlauf Violett → Blau → Türkis mit warmen Inseln, dunkle Staubbahnen
    static uint Hash(uint x) { unchecked { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; } }
    static double Lat(int x, int y, uint seed) => (Hash((uint)x * 73856093u ^ (uint)y * 19349663u ^ seed) & 0xFFFFFF) / 16777216.0;
    static double Noise(double x, double y, uint seed)
    {
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        double fx = x - ix, fy = y - iy;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        double a = Lat(ix, iy, seed), b = Lat(ix + 1, iy, seed), c = Lat(ix, iy + 1, seed), d = Lat(ix + 1, iy + 1, seed);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }
    static double Fbm(double x, double y, uint seed, int oct)
    {
        double s = 0, amp = 0.5, n = 0;
        for (int i = 0; i < oct; i++) { s += amp * Noise(x, y, seed + (uint)i * 101); n += amp; x = x * 2.03 + 17.1; y = y * 2.03 + 9.2; amp *= 0.5; }
        return s / n;
    }

    static BitmapSource Nebula(int w, int h, uint seed, bool dust)
    {
        var px = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                double u = x / (double)h * 3.0, v = y / (double)h * 3.0;
                double wx = Fbm(u + 3.1, v, seed + 7, 4), wy = Fbm(u, v + 5.7, seed + 13, 4);
                double n = Fbm(u + 1.8 * wx, v + 1.8 * wy, seed, 6);
                double r, g, b, a;
                if (!dust)
                {
                    double neb = Math.Pow(Math.Clamp((n - 0.38) * 2.2, 0, 1), 2.2);
                    double hue = Fbm(u * 0.6 + 9, v * 0.6, seed + 29, 3);
                    double warm = Math.Pow(Math.Clamp((Fbm(u * 1.4 + 2, v * 1.4 + 4, seed + 41, 4) - 0.55) * 4, 0, 1), 2);
                    // Grundfarben: tiefes Violett, kaltes Blau, Türkis; warme Gasinseln (H-alpha/OIII)
                    r = neb * (0.30 * (1 - hue) + 0.05 * hue) + warm * neb * 0.55;
                    g = neb * (0.06 * (1 - hue) + 0.22 * hue) + warm * neb * 0.18;
                    b = neb * (0.55 * (1 - hue) + 0.42 * hue) + warm * neb * 0.08;
                    // Staubbahnen schlucken Licht
                    double lane = Math.Clamp((Fbm(u * 2.2 + 5, v * 2.2, seed + 53, 5) - 0.52) * 5, 0, 1);
                    r *= 1 - 0.85 * lane; g *= 1 - 0.85 * lane; b *= 1 - 0.85 * lane;
                    // ferne, schwache Sternwolke
                    double sw = Math.Pow(Fbm(u * 0.8 + 11, v * 0.8 + 3, seed + 67, 4), 3) * 0.12;
                    r += sw * 0.8; g += sw * 0.8; b += sw;
                    a = 1;
                }
                else
                {
                    // nahe Schleier: dünne, helle Fasern mit Durchsicht
                    double f = Math.Pow(Math.Clamp((n - 0.5) * 3.0, 0, 1), 2.5);
                    r = f * 0.35; g = f * 0.42; b = f * 0.7; a = f * 0.9;
                }
                int o = (y * w + x) * 4;
                double k = 255;
                px[o] = (byte)Math.Clamp(b * k, 0, 255); px[o + 1] = (byte)Math.Clamp(g * k, 0, 255); px[o + 2] = (byte)Math.Clamp(r * k, 0, 255);
                px[o + 3] = (byte)Math.Clamp(a * k, 0, 255);
            }
        });
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
        bmp.Freeze();
        return bmp;
    }
}
