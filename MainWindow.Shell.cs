using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using PrimSieb.Ui;

namespace PrimSieb;

/// <summary>
/// Aufbau des Fensters in drei Varianten (Einstellung „Aufbau“, Config <c>layout</c>, Test: PRIMSIEB_LAYOUT):
///  • seite   – Seitenleiste links, Sensorleiste oben (klassisch),
///  • kopf    – schlanke Kopfleiste mit Gruppen-Menüs (Mega-Menü mit Beschreibungen), Sensoren als Statusleiste unten,
///  • kapitel – schmale Schiene mit Kapitelnummer und senkrechtem Seitennamen, Navigation über ein bildschirmfüllendes
///              Register mit großer Schrift; Seiten blättern wie Kapitel.
/// Quelle der Wahrheit bleiben die Navigationsknöpfe der Seitenleiste (auch wenn sie ausgeblendet ist) – alle anderen
/// Bedienelemente setzen nur deren IsChecked. Das Register (Strg+K) gibt es in jedem Aufbau.
/// </summary>
public partial class MainWindow
{
    sealed record PageInfo(RadioButton Nav, FrameworkElement Page, string Glyph, string Name, string Group, string Desc);

    List<PageInfo> _pinfo;
    string _layout = "seite";
    Border _topBar, _rail, _mega;
    Grid _index, _megaCatcher;
    StackPanel _topItems;
    Func<Key, bool> _indexKey;
    TextBlock _railNum, _railName;
    StackPanel _railDots;
    List<Border> _railDotList;

    List<PageInfo> PageInfos()
    {
        if (_pinfo != null) return _pinfo;
        string N(RadioButton r) => _navText.TryGetValue(r, out var c) && c is string s ? s : r.Content as string ?? r.ToolTip as string ?? "";
        PageInfo P(RadioButton r, FrameworkElement p, string g, string d) => new(r, p, r.Tag as string ?? "", N(r), g, d);
        return _pinfo = new()
        {
            P(NavHome, PageHome, "", "Überblick, Bestwerte und deine Hardware"),
            P(NavPrime, PagePrime, "BENCHMARKS", "Segmentiertes Sieb auf CPU, GPU oder beiden"),
            P(NavAi, PageAi, "BENCHMARKS", "Matrix-Durchsatz der KI-Kerne und Bildgenerierung"),
            P(NavRam, PageRam, "BENCHMARKS", "Bandbreite, Latenz und Stabilität des Speichers"),
            P(NavDisk, PageDisk, "BENCHMARKS", "Lesen und Schreiben – sequentiell und zufällig"),
            P(NavMath, PageMath, "BENCHMARKS", "π, Fibonacci, N-Körper und Collatz"),
            P(NavBh, PageBh, "SIMULATIONEN", "Schwarzes Loch, Riesenstern und Pulsar in Echtzeit"),
            P(NavStar, PageStar, "SIMULATIONEN", "Das ganze Leben eines Sterns – von der Wolke bis zum Ende"),
            P(NavSolar, PageSolar, "SIMULATIONEN", "Sonne, Planeten, Monde und Kometen in echtem Maßstab"),
            P(NavCheck, PageCheck, "WERKZEUGE", "Findet Engpässe und ungünstige Einstellungen"),
            P(NavBoard, PageBoard, "WERKZEUGE", "Alle gültigen Läufe, die besten zuerst"),
            P(NavTest, PageTest, "WERKZEUGE", "Miller-Rabin und Lucas-Lehmer für große Zahlen"),
            P(NavSettings, PageSettings, "", "Design, Bewegung, Aufbau, Sprache, Sensoren"),
        };
    }

    PageInfo CurrentInfo => PageInfos().FirstOrDefault(p => p.Nav.IsChecked == true) ?? PageInfos()[0];

    void InitShell()
    {
        var right = (Grid)TelBar.Parent;
        if (right.RowDefinitions.Count < 3) right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PreviewKeyDown += (_, e) =>
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (_index?.Visibility == Visibility.Visible && e.Key == Key.Escape) { CloseIndex(); e.Handled = true; return; }
            if (_index?.Visibility == Visibility.Visible && _indexKey?.Invoke(e.Key) == true) { e.Handled = true; return; }
            if (_mega?.Visibility == Visibility.Visible && e.Key == Key.Escape) { CloseMega(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.K) { if (_index?.Visibility == Visibility.Visible) CloseIndex(); else OpenIndex(); e.Handled = true; }
            if (ctrl && e.Key is Key.PageDown or Key.PageUp) { StepPage(e.Key == Key.PageDown ? 1 : -1); e.Handled = true; }
        };
        var mode = Environment.GetEnvironmentVariable("PRIMSIEB_LAYOUT") ?? _cfg.Layout;
        (mode switch { "kopf" => LyTop, "kapitel" => LyChapter, _ => LySide }).IsChecked = true;
        ApplyLayout(mode);
    }

    void Layout_Changed(object sender, RoutedEventArgs e)
    {
        string mode = LyTop?.IsChecked == true ? "kopf" : LyChapter?.IsChecked == true ? "kapitel" : "seite";
        if (mode == _layout || _cfg == null || TelBar == null) return;
        _cfg.Layout = mode;
        try { _cfg.Save(); } catch { }
        ApplyLayout(mode);
    }

    void StepPage(int d)
    {
        var l = PageInfos();
        int i = l.IndexOf(CurrentInfo);
        l[(i + d + l.Count) % l.Count].Nav.IsChecked = true;
    }

    // ------------------------------------------------------------------------------------------- umschalten
    void ApplyLayout(string mode)
    {
        _layout = mode;
        var root = (Grid)Content;
        var right = (Grid)TelBar.Parent;
        var grip = root.Children.OfType<GridSplitter>().FirstOrDefault();
        bool side = mode == "seite", top = mode == "kopf", chap = mode == "kapitel";
        SideBar.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        if (grip != null) grip.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        if (side)
        {
            SideCol.MinWidth = SideIcons;
            SideCol.Width = new GridLength(Math.Clamp(Panels.Get("side.w", SideFull), SideIcons, 360));
        }
        else { SideCol.MinWidth = 0; SideCol.Width = new GridLength(chap ? 78 : 0); }
        // Sensorleiste: oben (Seitenleiste) oder als Statusleiste unten
        Grid.SetRow(TelBar, side ? 0 : 2);
        TelBar.BorderThickness = side ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0);
        TelBar.Padding = side ? new Thickness(28, 7, 28, 7) : new Thickness(28, 5, 28, 5);
        if (_telShow != null) { _telShow.VerticalAlignment = side ? VerticalAlignment.Top : VerticalAlignment.Bottom; _telShow.Margin = side ? new Thickness(0, 6, 10, 0) : new Thickness(0, 0, 10, 6); }
        if (top) BuildTopBar(right);
        if (_topBar != null) _topBar.Visibility = top ? Visibility.Visible : Visibility.Collapsed;
        if (chap) BuildRail(root);
        if (_rail != null) _rail.Visibility = chap ? Visibility.Visible : Visibility.Collapsed;
        CloseMega();
        ShellSync();
        Dispatcher.BeginInvoke(() => MoveNavMark(FindNav().FirstOrDefault(r => r.IsChecked == true), false), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Kopfleiste, Schiene und Register an die aktuelle Seite anpassen (nach jedem Seitenwechsel).</summary>
    void ShellSync()
    {
        if (_pinfo == null && _topBar == null && _rail == null) return;
        var cur = CurrentInfo;
        if (_topItems != null)
            foreach (var b in _topItems.Children.OfType<Border>())
            {
                bool on = b.Tag is string g && (g == cur.Group || g == cur.Name && cur.Group == "");
                if (b.Child is StackPanel sp && sp.Children.Count >= 2)
                {
                    ((TextBlock)((StackPanel)sp.Children[0]).Children[0]).Res(TextBlock.ForegroundProperty, on ? "Text" : "Sub");
                    var bar = (Border)sp.Children[1];
                    bar.BeginAnimation(WidthProperty, Motion.On ? new DoubleAnimation(on ? 22 : 0, TimeSpan.FromMilliseconds(380)) { EasingFunction = Motion.Expo } : null);
                    if (!Motion.On) bar.Width = on ? 22 : 0;
                }
            }
        if (_rail != null)
        {
            int i = PageInfos().IndexOf(cur);
            _railNum.Text = (i == 0 ? 0 : i).ToString("00");
            string nm = Loc.T(cur.Name).ToUpperInvariant();
            if (_railName.Text != nm) { _railName.Text = nm; Motion.Scramble(_railName, 500); }
            int k = 0;
            foreach (var d in _railDotList)
            {
                bool on = k++ == i;
                d.Res(Border.BackgroundProperty, on ? "Pop" : "Stroke");
                d.BeginAnimation(HeightProperty, Motion.On ? new DoubleAnimation(on ? 18 : 6, TimeSpan.FromMilliseconds(400)) { EasingFunction = Motion.Expo } : null);
                if (!Motion.On) d.Height = on ? 18 : 6;
            }
        }
    }

    // ------------------------------------------------------------------------------------------- Kopfleiste
    void BuildTopBar(Grid right)
    {
        if (_topBar != null) return;
        var dock = new DockPanel { Height = 58, LastChildFill = false };
        // Logo
        var logo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        var tile = new Border { Width = 32, Height = 32, Child = new TextBlock { Text = "π", FontSize = 19, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -3, 0, 0) }.Res(TextBlock.ForegroundProperty, "OnAccent") };
        tile.Res(Border.BackgroundProperty, "AccentGrad").Res(Border.CornerRadiusProperty, "Rad");
        logo.Children.Add(tile);
        logo.Children.Add(new TextBlock { Text = "PrimSieb", FontSize = 18, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }
            .Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight"));
        logo.MouseLeftButtonUp += (_, _) => NavHome.IsChecked = true;
        DockPanel.SetDock(logo, Dock.Left);
        dock.Children.Add(logo);
        // rechts: Register und Einstellungen
        var rightBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        rightBox.Children.Add(TopIconButton("", "Register öffnen (Strg+K)", OpenIndex));
        rightBox.Children.Add(TopIconButton("", "Einstellungen", () => NavSettings.IsChecked = true));
        DockPanel.SetDock(rightBox, Dock.Right);
        dock.Children.Add(rightBox);
        // Mitte: Start und Gruppen
        _topItems = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(44, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
        _topItems.Children.Add(TopItem("Start", "Start", false, b => NavHome.IsChecked = true));
        foreach (var g in new[] { ("Benchmarks", "BENCHMARKS"), ("Simulationen", "SIMULATIONEN"), ("Werkzeuge", "WERKZEUGE") })
            _topItems.Children.Add(TopItem(g.Item1, g.Item2, true, b => ToggleMega(b, g.Item2)));
        dock.Children.Add(_topItems);
        _topBar = new Border { Child = dock, Padding = new Thickness(28, 0, 20, 0), BorderThickness = new Thickness(0, 0, 0, 1) };
        _topBar.Res(Border.BackgroundProperty, "Side").Res(Border.BorderBrushProperty, "Stroke");
        Grid.SetRow(_topBar, 0);
        right.Children.Add(_topBar);
    }

    Button TopIconButton(string glyph, string tip, Action click)
    {
        var b = new Button { Style = (Style)FindResource("GhostButton"), Tag = glyph, Content = "", Padding = new Thickness(12, 8, 4, 8), Margin = new Thickness(8, 0, 0, 0), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Eintrag der Kopfleiste: Text, darunter ein Strich in Signalfarbe, der bei der aktiven Gruppe aufwächst.</summary>
    Border TopItem(string text, string group, bool menu, Action<Border> click)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }.Res(TextBlock.ForegroundProperty, "Sub"));
        if (menu)
        {
            var chev = new TextBlock { Text = "", FontSize = 9, Margin = new Thickness(7, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontFamily = (FontFamily)FindResource("Icons") };
            chev.Res(TextBlock.ForegroundProperty, "Muted");
            row.Children.Add(chev);
        }
        var bar = new Border { Height = 2, Width = 0, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 7, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        bar.Res(Border.BackgroundProperty, "Pop");
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
        sp.Children.Add(row); sp.Children.Add(bar);
        var b = new Border { Child = sp, Padding = new Thickness(16, 0, 16, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, Tag = group };
        b.MouseEnter += (_, _) => ((TextBlock)row.Children[0]).Res(TextBlock.ForegroundProperty, "Text");
        b.MouseLeave += (_, _) => ShellSync();
        b.MouseLeftButtonUp += (_, _) => click(b);
        return b;
    }

    // ---- Mega-Menü: Karte unter der Kopfleiste mit allen Seiten der Gruppe (Symbol, Name, Beschreibung)
    void ToggleMega(Border anchor, string group)
    {
        if (_mega?.Visibility == Visibility.Visible && _mega.Tag as string == group) { CloseMega(); return; }
        var root = (Grid)Content;
        if (_megaCatcher == null)
        {
            _megaCatcher = new Grid { Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
            Grid.SetColumnSpan(_megaCatcher, 2); Panel.SetZIndex(_megaCatcher, 240);
            _megaCatcher.MouseLeftButtonDown += (_, _) => CloseMega();
            root.Children.Add(_megaCatcher);
            _mega = new Border { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(10), BorderThickness = new Thickness(1),
                                 Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Opacity = 0.35, Color = Colors.Black }, Visibility = Visibility.Collapsed };
            _mega.Res(Border.BackgroundProperty, "Card").Res(Border.BorderBrushProperty, "Stroke").Res(Border.CornerRadiusProperty, "RadL");
            Grid.SetColumnSpan(_mega, 2); Panel.SetZIndex(_mega, 250);
            root.Children.Add(_mega);
        }
        var wrap = new WrapPanel { MaxWidth = 600 };
        foreach (var p in PageInfos().Where(p => p.Group == group))
        {
            var icon = new Border { Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { Text = p.Glyph, FontSize = 17, FontFamily = (FontFamily)FindResource("Icons"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Res(TextBlock.ForegroundProperty, "Accent") };
            icon.Res(Border.BackgroundProperty, "AccentSoft").Res(Border.CornerRadiusProperty, "Rad");
            var txt = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
            txt.Children.Add(new TextBlock { Text = p.Name, FontSize = 14.5, FontWeight = FontWeights.SemiBold }.Res(TextBlock.ForegroundProperty, "Text"));
            txt.Children.Add(new TextBlock { Text = p.Desc, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }.Res(TextBlock.ForegroundProperty, "Sub"));
            var dp = new DockPanel(); DockPanel.SetDock(icon, Dock.Left); dp.Children.Add(icon); dp.Children.Add(txt);
            var item = new Border { Width = 285, Padding = new Thickness(12, 11, 12, 11), Margin = new Thickness(2), Cursor = Cursors.Hand, Child = dp, Background = Brushes.Transparent };
            item.Res(Border.CornerRadiusProperty, "Rad");
            if (p.Nav.IsChecked == true) item.Res(Border.BackgroundProperty, "Selected");
            item.MouseEnter += (_, _) => { if (p.Nav.IsChecked != true) item.Res(Border.BackgroundProperty, "Hover"); };
            item.MouseLeave += (_, _) => { if (p.Nav.IsChecked != true) item.Background = Brushes.Transparent; };
            item.MouseLeftButtonUp += (_, _) => { CloseMega(); p.Nav.IsChecked = true; };
            wrap.Children.Add(item);
        }
        _mega.Child = wrap;
        _mega.Tag = group;
        var pt = anchor.TranslatePoint(new Point(0, anchor.ActualHeight), root);
        _mega.Margin = new Thickness(Math.Max(12, pt.X - 8), pt.Y + 6, 0, 0);
        _megaCatcher.Visibility = Visibility.Visible;
        _mega.Visibility = Visibility.Visible;
        Motion.Rise(_mega, -10, 360, 0);
        Motion.Stagger(wrap.Children.OfType<UIElement>(), 12, 35);
    }

    void CloseMega()
    {
        if (_mega != null) _mega.Visibility = Visibility.Collapsed;
        if (_megaCatcher != null) _megaCatcher.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------------------------------------- Kapitel-Schiene
    void BuildRail(Grid root)
    {
        if (_rail != null) return;
        var g = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            g.RowDefinitions.Add(new RowDefinition { Height = h });
        // Logo
        var tile = new Border { Width = 36, Height = 36, Margin = new Thickness(0, 20, 0, 18), HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand,
                                Child = new TextBlock { Text = "π", FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -3, 0, 0) }.Res(TextBlock.ForegroundProperty, "OnAccent") };
        tile.Res(Border.BackgroundProperty, "AccentGrad").Res(Border.CornerRadiusProperty, "Rad");
        tile.MouseLeftButtonUp += (_, _) => NavHome.IsChecked = true;
        g.Children.Add(tile);
        // Menü-Knopf: drei Striche + MENÜ
        var burger = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        for (int i = 0; i < 3; i++)
        {
            var l = new Border { Height = 1.6, Width = i == 1 ? 14 : 22, Margin = new Thickness(0, 0, 0, 5), HorizontalAlignment = HorizontalAlignment.Center };
            l.Res(Border.BackgroundProperty, "Text");
            burger.Children.Add(l);
        }
        burger.Children.Add(new TextBlock { Text = "MENÜ", FontSize = 9.5, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center }
            .Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Muted"));
        burger.ToolTip = "Register (Strg+K)";
        burger.MouseLeftButtonUp += (_, _) => OpenIndex();
        burger.MouseEnter += (_, _) => { if (Motion.On) ((Border)burger.Children[1]).BeginAnimation(WidthProperty, new DoubleAnimation(22, TimeSpan.FromMilliseconds(260)) { EasingFunction = Motion.Expo }); };
        burger.MouseLeave += (_, _) => ((Border)burger.Children[1]).BeginAnimation(WidthProperty, new DoubleAnimation(14, TimeSpan.FromMilliseconds(260)) { EasingFunction = Motion.Expo });
        Grid.SetRow(burger, 1);
        g.Children.Add(burger);
        // Mitte: Kapitelnummer und senkrechter Seitenname
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _railNum = new TextBlock { FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center };
        _railNum.Res(TextBlock.FontFamilyProperty, "NumFont").Res(TextBlock.FontWeightProperty, "NumWeight").Res(TextBlock.ForegroundProperty, "Text");
        var tot = new TextBlock { Text = $"/{PageInfos().Count - 1:00}", FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, 22) };
        tot.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Muted");
        _railName = new TextBlock { FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, LayoutTransform = new RotateTransform(-90) };
        _railName.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Sub");
        mid.Children.Add(_railNum); mid.Children.Add(tot); mid.Children.Add(_railName);
        Grid.SetRow(mid, 2);
        g.Children.Add(mid);
        // Punkte: jede Seite ein Strich, die aktuelle lang (anklickbar)
        _railDots = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 16) };
        foreach (var p in PageInfos())
        {
            var d = new Border { Width = 4, Height = 6, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 5, 0, 5), Cursor = Cursors.Hand };
            d.Res(Border.BackgroundProperty, "Stroke");
            d.MouseLeftButtonUp += (_, _) => p.Nav.IsChecked = true;
            _railDots.Children.Add(new Border { Padding = new Thickness(8, 0, 8, 0), Background = Brushes.Transparent, Child = d });
        }
        // Hüllen geben eine größere Klickfläche; gemerkt werden die Striche selbst
        _railDotList = _railDots.Children.OfType<Border>().Select(hb => (Border)hb.Child).ToList();
        _railDots.Background = Brushes.Transparent;
        _railDots.MouseEnter += (_, _) => ShowRailPeek(true);
        _railDots.MouseLeave += (_, _) => ShowRailPeek(false);
        Grid.SetRow(_railDots, 3);
        g.Children.Add(_railDots);
        // Blättern
        var nav = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 18) };
        TextBlock Arrow(string glyph, string tip, int d)
        {
            var t = new TextBlock { Text = glyph, FontSize = 13, Cursor = Cursors.Hand, Padding = new Thickness(8, 6, 8, 6), ToolTip = tip, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = (FontFamily)FindResource("Icons"), Background = Brushes.Transparent };
            t.Res(TextBlock.ForegroundProperty, "Sub");
            t.MouseLeftButtonUp += (_, _) => StepPage(d);
            t.MouseEnter += (_, _) => t.Res(TextBlock.ForegroundProperty, "Accent");
            t.MouseLeave += (_, _) => t.Res(TextBlock.ForegroundProperty, "Sub");
            return t;
        }
        nav.Children.Add(Arrow("", "Voriges Kapitel (Strg+Bild↑)", -1));
        nav.Children.Add(Arrow("", "Nächstes Kapitel (Strg+Bild↓)", 1));
        Grid.SetRow(nav, 4);
        g.Children.Add(nav);
        _rail = new Border { Child = g, BorderThickness = new Thickness(0, 0, 1, 0) };
        _rail.Res(Border.BackgroundProperty, "Side").Res(Border.BorderBrushProperty, "Stroke");
        Grid.SetColumn(_rail, 0);
        root.Children.Add(_rail);
    }

    Canvas _railPeek;
    /// <summary>Beim Überfahren der Punkte stehen rechts daneben die Seitennamen – die aktuelle in Akzentfarbe.</summary>
    void ShowRailPeek(bool show)
    {
        var root = (Grid)Content;
        if (_railPeek == null)
        {
            _railPeek = new Canvas { IsHitTestVisible = false };
            Grid.SetColumnSpan(_railPeek, 2); Panel.SetZIndex(_railPeek, 260);
            root.Children.Add(_railPeek);
        }
        _railPeek.Children.Clear();
        if (!show) return;
        var all = PageInfos();
        var labels = new List<UIElement>();
        for (int i = 0; i < all.Count && i < _railDotList.Count; i++)
        {
            var dot = _railDotList[i];
            var pt = dot.TranslatePoint(new Point(dot.ActualWidth, dot.ActualHeight / 2), root);
            bool cur = all[i].Nav.IsChecked == true;
            var t = new TextBlock { Text = $"{i:00}  {Loc.T(all[i].Name)}", FontSize = 11.5, FontWeight = cur ? FontWeights.SemiBold : FontWeights.Normal };
            t.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, cur ? "Accent" : "Text");
            var b = new Border { Child = t, Padding = new Thickness(8, 1, 8, 2), RenderTransform = new TranslateTransform() };
            b.Res(Border.BackgroundProperty, "Glass").Res(Border.CornerRadiusProperty, "RadS");
            Canvas.SetLeft(b, pt.X + 14); Canvas.SetTop(b, pt.Y - 9);
            _railPeek.Children.Add(b);
            labels.Add(b);
        }
        Motion.Stagger(labels, 0, 18);
    }

    // ------------------------------------------------------------------------------------------- Register (Vollbild-Menü)
    /// <summary>
    /// Register über dem ganzen Fenster: links und Mitte alle Seiten in großer Schrift mit Kapitelnummer, rechts eine
    /// Vorschau (Symbol, Name, Beschreibung) der Seite unter der Maus. Esc oder Klick auf × schließt.
    /// </summary>
    void OpenIndex()
    {
        var root = (Grid)Content;
        CloseMega();
        if (_index == null)
        {
            _index = new Grid { Visibility = Visibility.Collapsed };
            Grid.SetColumnSpan(_index, 2); Panel.SetZIndex(_index, 300);
            root.Children.Add(_index);
        }
        _index.Children.Clear();
        var th = Theme.Current ?? Theme.Nebel;
        _index.Background = new SolidColorBrush(Theme.A(th.Bg, 0xFC));
        var grid = new Grid { Margin = new Thickness(72, 54, 64, 48) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // Kopf: Label + Schließen
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 30) };
        var close = new TextBlock { Text = "", FontSize = 18, Cursor = Cursors.Hand, FontFamily = (FontFamily)FindResource("Icons"), Padding = new Thickness(10), Background = Brushes.Transparent, ToolTip = "Schließen (Esc)" };
        close.Res(TextBlock.ForegroundProperty, "Text");
        close.MouseLeftButtonUp += (_, _) => CloseIndex();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        var esc = new TextBlock { Text = "ESC", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        esc.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Muted");
        DockPanel.SetDock(esc, Dock.Right);
        head.Children.Add(esc);
        var lab = new TextBlock { Text = "PRIMSIEB — REGISTER", Style = (Style)FindResource("Eyebrow"), VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(lab);
        Grid.SetColumnSpan(head, 3);
        grid.Children.Add(head);
        // Vorschau rechts
        var pvIcon = new TextBlock { FontSize = 96, FontFamily = (FontFamily)FindResource("Icons"), Margin = new Thickness(0, 0, 0, 18) };
        pvIcon.Res(TextBlock.ForegroundProperty, "Accent");
        var pvName = new TextBlock { FontSize = 28, TextWrapping = TextWrapping.Wrap };
        pvName.Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight").Res(TextBlock.ForegroundProperty, "Text");
        var pvDesc = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 18), LineHeight = 21 };
        pvDesc.Res(TextBlock.ForegroundProperty, "Sub");
        var pvKey = new TextBlock { Text = "↑ ↓ wählen · Enter öffnet · 0–9 springt", FontSize = 11 };
        pvKey.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Muted");
        var pv = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { pvIcon, pvName, pvDesc, pvKey } };
        var pvBox = new Border { Child = pv, Padding = new Thickness(32, 0, 0, 0), BorderThickness = new Thickness(1, 0, 0, 0) };
        pvBox.Res(Border.BorderBrushProperty, "Stroke");
        Grid.SetColumn(pvBox, 2); Grid.SetRow(pvBox, 1);
        grid.Children.Add(pvBox);
        void Preview(PageInfo p) { pvIcon.Text = p.Glyph; pvName.Text = Loc.T(p.Name); pvDesc.Text = Loc.T(p.Desc); }
        // Listen: links Start + Benchmarks, Mitte Simulationen, Werkzeuge, Einstellungen
        var cols = new[] { new StackPanel(), new StackPanel { Margin = new Thickness(24, 0, 24, 0) } };
        var items = new List<UIElement>();
        var hiList = new List<(PageInfo p, Action<bool> hi)>();
        int sel = -1;
        void Select(int i)
        {
            if (sel >= 0 && sel < hiList.Count && sel != i) hiList[sel].hi(false);
            sel = (i + hiList.Count) % hiList.Count;
            hiList[sel].hi(true);
        }
        // Tastatur: ↑/↓ wählt, Enter öffnet, Ziffern springen (0–9)
        _indexKey = k =>
        {
            if (k is Key.Down or Key.Up) { Select(sel < 0 ? PageInfos().IndexOf(CurrentInfo) : sel + (k == Key.Down ? 1 : -1)); return true; }
            if (k == Key.Enter && sel >= 0) { var target = hiList[sel].p; CloseIndex(); target.Nav.IsChecked = true; return true; }
            if (k is >= Key.D0 and <= Key.D9 || k is >= Key.NumPad0 and <= Key.NumPad9)
            {
                int n = k >= Key.NumPad0 ? k - Key.NumPad0 : k - Key.D0;
                if (n < hiList.Count) { var target = hiList[n].p; CloseIndex(); target.Nav.IsChecked = true; }
                return true;
            }
            return false;
        };
        string lastGroup = null;
        var all = PageInfos();
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            var col = cols[i < 6 ? 0 : 1];
            string grp = p.Group == "" ? (i == 0 ? "ÜBERBLICK" : "SYSTEM") : p.Group;
            if (grp != lastGroup)
            {
                var gl = new TextBlock { Text = grp, FontSize = 10.5, Margin = new Thickness(0, col.Children.Count == 0 ? 0 : 18, 0, 6) };
                gl.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Muted");
                col.Children.Add(gl); items.Add(gl);
                lastGroup = grp;
            }
            bool cur = p.Nav.IsChecked == true;
            var num = new TextBlock { Text = i.ToString("00"), FontSize = 12, Width = 40, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            num.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, cur ? "Accent" : "Muted");
            var name = new TextBlock { Text = p.Name, FontSize = 34, RenderTransform = new TranslateTransform() };
            name.Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight").Res(TextBlock.ForegroundProperty, cur ? "Accent" : "Text");
            var row = new DockPanel { Cursor = Cursors.Hand, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 2) };
            DockPanel.SetDock(num, Dock.Left);
            row.Children.Add(num); row.Children.Add(name);
            void Hi(bool on)
            {
                if (on) Preview(p);
                name.Res(TextBlock.ForegroundProperty, on || cur ? "Accent" : "Text");
                num.Res(TextBlock.ForegroundProperty, on || cur ? "Accent" : "Muted");
                ((TranslateTransform)name.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(on ? 16 : 0, TimeSpan.FromMilliseconds(on ? 320 : 420)) { EasingFunction = Motion.Expo });
            }
            int idx = hiList.Count;
            hiList.Add((p, Hi));
            row.MouseEnter += (_, _) => Select(idx);
            row.MouseLeave += (_, _) => Hi(false);
            row.MouseLeftButtonUp += (_, _) => { CloseIndex(); p.Nav.IsChecked = true; };
            col.Children.Add(row); items.Add(row);
        }
        for (int c = 0; c < 2; c++) { Grid.SetColumn(cols[c], c); Grid.SetRow(cols[c], 1); cols[c].VerticalAlignment = VerticalAlignment.Top; cols[c].Margin = new Thickness(c == 0 ? 0 : 24, 24, 24, 0); grid.Children.Add(cols[c]); }
        Preview(CurrentInfo);
        _index.Children.Add(grid);
        _index.Children.Add(new CornerFrame { Label = "INDEX · " + (all.Count - 1).ToString("00") });
        _index.Visibility = Visibility.Visible;
        if (Motion.On)
        {
            _index.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            Motion.Stagger(items, 40, 28);
            Motion.Rise(pvBox, 0, 700, 150, 30);
            Motion.Scramble(lab, 500);
        }
    }

    void CloseIndex()
    {
        if (_index == null || _index.Visibility != Visibility.Visible) return;
        if (!Motion.On) { _index.Visibility = Visibility.Collapsed; return; }
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        a.Completed += (_, _) => { _index.Visibility = Visibility.Collapsed; _index.BeginAnimation(OpacityProperty, null); _index.Opacity = 1; };
        _index.BeginAnimation(OpacityProperty, a);
    }
}
