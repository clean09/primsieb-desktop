using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using PrimSieb.Ui;

namespace PrimSieb;

/// <summary>
/// Bewegung im Hauptfenster: fließende Navigationsmarke, Warp-Ebene beim Seitenwechsel, Intro beim Start, kreisförmiger
/// Designwechsel, HUD-Rahmen um die 3D-Ansichten, hochzählende Kennzahlen und kleine Spielereien (π-Logo, Knöpfe).
/// Die eigentlichen Bausteine liegen in <see cref="Motion"/> und <see cref="TransitionFx"/>.
/// </summary>
public partial class MainWindow
{
    TransitionFx _fx;
    Canvas _navLayer;
    Border _navMark, _navBar;
    RadioButton _navMarkAt;

    void InitMotion()
    {
        Motion.Level = Math.Clamp(_cfg.Motion, 0, 2);
        CkIntro.IsChecked = _cfg.Intro;                 // zuerst, sonst speichert das Setzen der Stufe „kein Intro“
        (Motion.Level switch { 0 => MoOff, 1 => MoCalm, _ => MoFull }).IsChecked = true;
        Motion.SmoothScrolling(this);

        // Warp-Ebene ganz hinten im Seitenbereich
        var pages = (Grid)PageHome.Parent;
        pages.ClipToBounds = true;                 // hereinfahrende Seiten nicht über die Sensorleiste
        _fx = new TransitionFx { ClipToBounds = true };
        pages.Children.Insert(0, _fx);

        // Navigationsmarke: eine Pille, die zwischen den Einträgen gleitet und sich dabei streckt
        var dock = (UIElement)SideBar.Child;
        SideBar.Child = null;
        var host = new Grid();
        _navLayer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        _navMark = new Border { Height = 40 };
        _navMark.Res(Border.BackgroundProperty, "Selected").Res(Border.CornerRadiusProperty, "RadS");
        _navBar = new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        _navBar.Res(Border.BackgroundProperty, "Pop");
        _navMark.Child = _navBar;
        _navLayer.Children.Add(_navMark);
        host.Children.Add(_navLayer);
        host.Children.Add(dock);
        SideBar.Child = host;
        NavScroll.ScrollChanged += (_, _) => MoveNavMark(_navMarkAt, false);
        SideBar.SizeChanged += (_, _) => MoveNavMark(_navMarkAt, false);
        Loaded += (_, _) => MoveNavMark(FindNav().FirstOrDefault(r => r.IsChecked == true), false);

        // HUD-Rahmen um die 3D- und Bildansichten
        if (BhViewBorder.Child is Grid bg) bg.Children.Add(new CornerFrame { Label = "LIVE · RAYTRACING" });
        if (ArtView.Child is Grid ag) ag.Children.Add(new CornerFrame { Label = "CPPN · FP16" });
        PageStar.AddHud(new CornerFrame { Label = "STERNENLEBEN · 3D" });
        PageSolar.AddHud(new CornerFrame { Label = "SONNENSYSTEM · ECHTER MASSSTAB" });

        // Startseite: Reiter blenden ihre Karten gestaffelt ein, Hintergrund folgt dem Scrollen (Parallaxe)
        if (FindHomeScroll() is ScrollViewer hs)
            hs.ScrollChanged += (_, e) =>
            {
                double y = -hs.VerticalOffset * 0.35;
                foreach (var b in new UIElement[] { HomeSpace, HomeAlt }) (b.RenderTransform as TranslateTransform ?? (TranslateTransform)(b.RenderTransform = new TranslateTransform())).Y = y;
            };

        // π-Logo: dreht sich beim Darüberfahren einmal um sich selbst
        if (LogoText.Parent is StackPanel lp && lp.Children[0] is Border logo)
        {
            logo.RenderTransformOrigin = new Point(0.5, 0.5);
            var rot = new RotateTransform();
            logo.RenderTransform = rot;
            logo.Cursor = Cursors.Hand;
            logo.ToolTip = "π = 3,14159 26535 89793 …";
            logo.MouseEnter += (_, _) => { if (Motion.On) rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { EasingFunction = Motion.Expo }); };
            logo.MouseLeftButtonUp += (_, _) => NavHome.IsChecked = true;
        }

        // große Kennzahlen zählen beim ersten Erscheinen hoch
        foreach (var tb in new[] { HeroAvg, AiHero, HomeBestPrime, HomeBestAi }) CountUpOnReveal(tb);

        if (_cfg.Intro && Motion.Full) Loaded += (_, _) => PlayIntro();
    }

    void MotionSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (MoFull == null || CkIntro == null) return;
        int lv = MoOff.IsChecked == true ? 0 : MoCalm.IsChecked == true ? 1 : 2;
        bool changed = lv != _cfg.Motion || _cfg.Intro != (CkIntro.IsChecked == true);
        Motion.Level = _cfg.Motion = lv;
        _cfg.Intro = CkIntro.IsChecked == true;
        if (changed) try { _cfg.Save(); } catch { }
    }

    ScrollViewer FindHomeScroll() => PageHome.Children.OfType<ScrollViewer>().FirstOrDefault();

    // ------------------------------------------------------------------------------------------- Navigationsmarke
    void MoveNavMark(RadioButton rb, bool animate)
    {
        if (_navLayer == null || rb == null || !rb.IsVisible) { if (_navMark != null) _navMark.Visibility = rb == null ? Visibility.Collapsed : _navMark.Visibility; return; }
        _navMark.Visibility = Visibility.Visible;
        Point p;
        try { p = rb.TranslatePoint(new Point(0, 0), _navLayer); } catch { return; }
        // Inhalt des Knopfs (Rand im Stil: 10,2)
        double x = p.X, y = p.Y + (rb.ActualHeight - 40) / 2, w = rb.ActualWidth;
        _navMark.Width = w;
        Canvas.SetLeft(_navMark, x);
        double from = Canvas.GetTop(_navMark);
        bool moved = _navMarkAt != rb;
        _navMarkAt = rb;
        if (!animate || !Motion.On || double.IsNaN(from) || !moved)
        {
            _navMark.BeginAnimation(Canvas.TopProperty, null);
            _navMark.BeginAnimation(HeightProperty, null);
            Canvas.SetTop(_navMark, y); _navMark.Height = 40;
            return;
        }
        double dist = Math.Abs(y - from);
        var dur = TimeSpan.FromMilliseconds(Motion.Full ? 520 : 300);
        _navMark.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(from, y, dur) { EasingFunction = Motion.Expo });
        if (Motion.Full)
        {
            // wie ein Tropfen: unterwegs gestreckt, am Ziel wieder rund
            var h = new DoubleAnimationUsingKeyFrames { Duration = dur };
            h.KeyFrames.Add(new EasingDoubleKeyFrame(40, KeyTime.FromPercent(0)));
            h.KeyFrames.Add(new EasingDoubleKeyFrame(40 + Math.Min(dist * 0.45, 90), KeyTime.FromPercent(0.22)) { EasingFunction = Motion.Quart });
            h.KeyFrames.Add(new EasingDoubleKeyFrame(40, KeyTime.FromPercent(1)) { EasingFunction = Motion.Expo });
            _navMark.BeginAnimation(HeightProperty, h);
            _navBar.BeginAnimation(HeightProperty, new DoubleAnimation(4, 18, TimeSpan.FromMilliseconds(600)) { EasingFunction = Motion.Expo, BeginTime = TimeSpan.FromMilliseconds(120) });
        }
    }

    // ------------------------------------------------------------------------------------------- Kennzahlen
    /// <summary>Wechselt eine Kennzahl von „–“ auf einen Wert, zählt sie in 0,9 s von 0 hoch (Einheit bleibt stehen).</summary>
    void CountUpOnReveal(TextBlock tb)
    {
        string last = tb.Text;
        bool busy = false;
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(tb, (_, _) =>
        {
            if (busy) return;
            string now = tb.Text, before = last;
            last = now;
            if (!Motion.Full || before is not ("–" or "—" or "") || string.IsNullOrEmpty(now)) return;
            // führende Zahl (mit Tausenderpunkten/Komma) herauslösen
            var m = System.Text.RegularExpressions.Regex.Match(now, @"^([\d.,  ]+)(.*)$");
            if (!m.Success) return;
            string num = m.Groups[1].Value.TrimEnd(), rest = now[num.Length..];
            var c = CultureInfo.CurrentCulture;
            if (!double.TryParse(num.Replace(" ", "").Replace(" ", ""), NumberStyles.Number, c, out double target) || target <= 0) return;
            int dec = num.Contains(c.NumberFormat.NumberDecimalSeparator) ? num.Length - num.LastIndexOf(c.NumberFormat.NumberDecimalSeparator, StringComparison.Ordinal) - 1 : 0;
            bool group = num.Contains(c.NumberFormat.NumberGroupSeparator);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += (_, _) =>
            {
                if (tb.Text != last && !busy) { timer.Stop(); return; }   // inzwischen von außen geändert
                double t = Math.Min(1, sw.Elapsed.TotalMilliseconds / 900), e = 1 - Math.Pow(1 - t, 4);
                busy = true;
                tb.Text = (target * e).ToString((group ? "N" : "F") + dec, c) + rest;
                last = tb.Text;
                busy = false;
                if (t >= 1) { timer.Stop(); busy = true; tb.Text = now; last = now; busy = false; }
            };
            timer.Start();
        });
    }

    // ------------------------------------------------------------------------------------------- Designwechsel
    /// <summary>Neues Design breitet sich als Kreis vom Klickpunkt aus; darüber liegt so lange ein Standbild des alten.</summary>
    void SetThemeAnimated(Theme t, Point origin)
    {
        if (!Motion.On || Content is not Grid root || root.ActualWidth < 10) { SetTheme(t); return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(root);
        bmp.Freeze();
        var shot = new Image { Source = bmp, Stretch = Stretch.Fill, IsHitTestVisible = false };
        Grid.SetColumnSpan(shot, 2);
        Panel.SetZIndex(shot, 500);
        double rMax = new[] { new Point(0, 0), new Point(root.ActualWidth, 0), new Point(0, root.ActualHeight), new Point(root.ActualWidth, root.ActualHeight) }
            .Max(c => (c - origin).Length) + 20;
        var hole = new EllipseGeometry(origin, 0, 0);
        shot.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, root.ActualWidth, root.ActualHeight)), hole);
        root.Children.Add(shot);
        SetTheme(t);
        var dur = TimeSpan.FromMilliseconds(Motion.Full ? 900 : 450);
        var a = new DoubleAnimation(0, rMax, dur) { EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseInOut } };
        a.Completed += (_, _) => root.Children.Remove(shot);
        hole.BeginAnimation(EllipseGeometry.RadiusXProperty, a);
        hole.BeginAnimation(EllipseGeometry.RadiusYProperty, a);
    }

    // ------------------------------------------------------------------------------------------- Intro
    /// <summary>
    /// Kurzes Intro wie bei EDOLUS: Logo, darunter ein echter Primzahl-Zähler π(n) mit Fortschritt, dann hebt sich der
    /// Vorhang nach oben und die Startseite fährt herein. Klick oder Taste überspringt.
    /// </summary>
    void PlayIntro()
    {
        if (Content is not Grid root) return;
        var th = Theme.Current ?? Theme.Nebel;
        var curtain = new Grid { ClipToBounds = true };
        curtain.Res(Panel.BackgroundProperty, "Bg");
        Grid.SetColumnSpan(curtain, 2);
        Panel.SetZIndex(curtain, 400);
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = th.Backdrop == Backdrop.Ulam ? "PRIMSIEB_" : th.Backdrop is Backdrop.Space ? "PRIMSIEB" : "PrimSieb", FontSize = 64, HorizontalAlignment = HorizontalAlignment.Center };
        title.Res(TextBlock.FontFamilyProperty, "HomeTitleFont").Res(TextBlock.FontWeightProperty, "HomeTitleWeight").Res(TextBlock.ForegroundProperty, "Text");
        var mask = new Border { ClipToBounds = true, Child = title };
        var counter = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        counter.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Muted");
        var bar = new Border { Height = 1, Width = 0, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        bar.Res(Border.BackgroundProperty, "Accent");
        var barHost = new Border { Width = 260, Child = bar, HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(mask); stack.Children.Add(counter); stack.Children.Add(barHost);
        curtain.Children.Add(stack);
        root.Children.Add(curtain);
        Motion.MaskRise(title, 80);

        // echter Zähler: π(n) per Sieb, n wächst exponentiell bis 10⁷
        const int N = 10_000_000;
        var comp = new System.Collections.BitArray(N + 1);
        var prefix = new int[101];
        _ = Task.Run(() =>
        {
            for (int i = 2; (long)i * i <= N; i++) if (!comp[i]) for (int j = i * i; j <= N; j += i) comp[j] = true;
            int cnt = 0, k = 1;
            for (int n = 2; n <= N && k <= 100; n++)
            {
                if (!comp[n]) cnt++;
                while (k <= 100 && n >= (long)Math.Pow(10, 7 * k / 100.0)) { prefix[k] = cnt; k++; }
            }
        });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        const double total = 1.9;
        bool done = false;
        void Finish()
        {
            if (done) return;
            done = true;
            var tt = new TranslateTransform();
            curtain.RenderTransform = tt;
            var up = new DoubleAnimation(0, -root.ActualHeight, TimeSpan.FromMilliseconds(900)) { EasingFunction = new PowerEase { Power = 4, EasingMode = EasingMode.EaseInOut } };
            up.Completed += (_, _) => root.Children.Remove(curtain);
            tt.BeginAnimation(TranslateTransform.YProperty, up);
            Dispatcher.BeginInvoke(() => Motion.PageIn(PageHome, 1), System.Windows.Threading.DispatcherPriority.Background);
        }
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            double t = Math.Min(1, sw.Elapsed.TotalSeconds / total);
            int k = Math.Clamp((int)(t * 100), 1, 100);
            long n = (long)Math.Pow(10, 7 * k / 100.0);
            counter.Text = $"π({n:N0}) = {prefix[k]:N0}      {k,3} %";
            bar.Width = 260 * t;
            if (t >= 1) { timer.Stop(); Finish(); }
        };
        timer.Start();
        curtain.MouseLeftButtonDown += (_, _) => { timer.Stop(); Finish(); };
        KeyEventHandler skip = null;
        skip = (_, _) => { PreviewKeyDown -= skip; timer.Stop(); Finish(); };
        PreviewKeyDown += skip;
    }
}
