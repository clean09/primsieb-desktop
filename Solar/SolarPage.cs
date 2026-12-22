using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PrimSieb.Ui;

namespace PrimSieb.Solar;

/// <summary>
/// Seite „Sonnensystem“ – randlose 3D-Bühne, alle Bedienelemente schweben als Glas-Panels darüber (Vorbild: aktuelle
/// awwwards-Seiten: Vollbild-WebGL, übergroße Typografie, Lauftext, Entschlüsseln/Aufsteigen beim Wechsel).
///  • oben links: Name des Ziels groß, darüber Kategorie, darunter Live-Werte
///  • links „Navigator“: Körper · Missionen · Ereignisse
///  • rechts: Info · Mathematik · Mission
///  • unten: Zeit, Zeitraffer, Missions-Kapitel, Darstellung; darüber ein Lauftext mit Live-Werten
/// </summary>
public sealed class SolarPage : Grid
{
    static readonly List<Body> B = SolarCatalog.Bodies;
    readonly SolarView _view = new();
    readonly FrameHook _hook;
    readonly Grid _stage = new();
    readonly StackPanel _list = new(), _facts = new(), _missionList = new(), _eventList = new(), _phaseList = new();
    readonly TextBox _search;
    readonly TextBlock _date, _local, _rateTxt, _type, _text, _live, _eyebrow, _bigName, _subline, _hud, _marquee, _phaseText, _phaseTitle, _missionTitle, _missionInfo;
    readonly Slider _rate;
    readonly Button _play;
    readonly Border _left, _right, _bottom;
    readonly ContentControl _leftContent = new(), _rightContent = new();
    readonly FrameworkElement _infoTab, _mathTab, _missionTab;
    readonly MathPanel _math = new();
    readonly Image _phaseImg; readonly Border _phaseImgBox;
    readonly MissionTrack _track = new() { Height = 26, Visibility = Visibility.Collapsed };
    readonly RadioButton _tabInfo, _tabMath, _tabMission, _navBodies, _navMissions, _navEvents;
    readonly CheckBox _autopilot;
    Button _flyBtn, _standBtn;
    StackPanel _surfPanel;
    Slider _altSlider;
    TextBlock _altVal;
    static bool CanStand(Body b) => b.Rendered && b.Kind is not (BodyKind.Star or BodyKind.Probe or BodyKind.Stream);
    readonly Dictionary<int, Border> _rows = new();
    readonly List<Border> _phaseRows = new();
    int _shown = -1, _titleBody = -1;
    double _uiTimer, _marqueeX;
    DateTime _last = DateTime.UtcNow;

    // Zeitraffer-Stufen (Tage je Sekunde)
    static readonly (double rate, string name)[] Rates =
    {
        (-3652.5, "−10 Jahre/s"), (-365.25, "−1 Jahr/s"), (-30.44, "−1 Monat/s"), (-7, "−1 Woche/s"), (-1, "−1 Tag/s"), (-1 / 24.0, "−1 Stunde/s"), (-1 / 1440.0, "−1 Minute/s"),
        (-1 / 86400.0, "rückwärts, Echtzeit"), (1 / 86400.0, "Echtzeit"), (1 / 1440.0, "1 Minute/s"), (1 / 24.0, "1 Stunde/s"), (1, "1 Tag/s"), (7, "1 Woche/s"), (30.44, "1 Monat/s"),
        (365.25, "1 Jahr/s"), (3652.5, "10 Jahre/s"),
    };
    const int RealIdx = 8;

    static Style St(string k) => (Style)Application.Current.FindResource(k);
    static TextBlock Sec(string text, Thickness margin) =>
        new TextBlock { Text = text, FontSize = 15, Margin = margin }.Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight");
    static TextBlock Hint(string t) => new TextBlock { Text = t, Style = St("Hint"), TextWrapping = TextWrapping.Wrap };
    static TextBlock Mono(double size, byte alpha = 200) => new TextBlock { FontSize = size, Foreground = new SolidColorBrush(Color.FromArgb(alpha, 236, 240, 248)), IsHitTestVisible = false }
        .Res(TextBlock.FontFamilyProperty, "MonoFont");
    /// <summary>Schwebendes Glas-Panel im Design (Glas-Farbe des Designs, feine Kante, große Rundung).</summary>
    static Border Glass(UIElement child) => new Border { Child = child, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 12, 14, 12) }
        .Res(Border.BackgroundProperty, "Glass").Res(Border.BorderBrushProperty, "GlassStroke");

    /// <summary>Einblendung über der Ansicht (z. B. HUD-Rahmen des Hauptfensters).</summary>
    public void AddHud(UIElement e) { Panel.SetZIndex(e, 1); _stage.Children.Insert(2, e); }

    public SolarPage()
    {
        Margin = new Thickness(28, 18, 28, 20);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- schmaler Kopf (Seitentitel für Navigation und Register)
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 10) };
        head.Children.Add(new TextBlock { Text = "Sonnensystem", Style = St("H1"), FontSize = 26 });
        var help = new Button { Style = St("HelpButton"), Margin = new Thickness(12, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        help.Click += (_, _) => (Application.Current.MainWindow as MainWindow)?.ShowHelp("solar");
        head.Children.Add(help);
        head.Children.Add(new TextBlock { Text = "Sonne, Planeten, Monde, Asteroiden und Kometen in echtem Maßstab, auf ihren echten Bahnen – zur echten Zeit.", Style = St("Hint"),
                                          FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 2, 0, 0) });
        Children.Add(head);

        // ---- Bühne: 3D randlos, Verläufe für Lesbarkeit
        SetRow(_stage, 1);
        Children.Add(_stage);
        _stage.Children.Add(new Border { ClipToBounds = true, Child = _view, Background = Brushes.Black }.Res(Border.CornerRadiusProperty, "Rad"));
        _stage.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(150, 0, 0, 0), 0), new(Color.FromArgb(0, 0, 0, 0), 0.26), new(Color.FromArgb(0, 0, 0, 0), 0.78), new(Color.FromArgb(130, 0, 0, 0), 1),
            }, 90),
        }.Res(Border.CornerRadiusProperty, "Rad"));

        // Titel oben links: Kategorie · großer Name · Live-Werte
        var titleBlock = new StackPanel { Margin = new Thickness(30, 22, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        _eyebrow = Mono(11, 170); _eyebrow.Margin = new Thickness(2, 0, 0, 2);
        _bigName = new TextBlock { FontSize = 56, Foreground = Brushes.White, IsHitTestVisible = false, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.6 } }
            .Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight");
        _subline = new TextBlock { FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(215, 236, 240, 248)), Margin = new Thickness(2, 0, 0, 0) };
        _hud = Mono(11.5, 160); _hud.Margin = new Thickness(2, 8, 0, 0); _hud.TextWrapping = TextWrapping.Wrap; _hud.MaxWidth = 520;
        titleBlock.Children.Add(_eyebrow); titleBlock.Children.Add(_bigName); titleBlock.Children.Add(_subline); titleBlock.Children.Add(_hud);
        _stage.Children.Add(titleBlock);

        // ================================================================ Navigator (links)
        var nav = new DockPanel();
        var navTabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        RadioButton Tab(string t, string group) => new RadioButton { Style = St("Seg"), GroupName = group, Content = t, FontSize = 11.5, Padding = new Thickness(10, 4, 10, 4) };
        _navBodies = Tab("Körper", "solnav"); _navMissions = Tab("Missionen", "solnav"); _navEvents = Tab("Ereignisse", "solnav");
        navTabs.Children.Add(_navBodies); navTabs.Children.Add(_navMissions); navTabs.Children.Add(_navEvents);
        DockPanel.SetDock(navTabs, Dock.Top);
        nav.Children.Add(navTabs);
        nav.Children.Add(_leftContent);
        // Körper
        var bodies = new DockPanel();
        _search = new TextBox { FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8), ToolTip = "Name eingeben – Enter fliegt zum ersten Treffer" };
        _search.TextChanged += (_, _) => FillList();
        _search.KeyDown += (_, e) => { if (e.Key == Key.Enter) { var hit = B.FirstOrDefault(b => Match(b, _search.Text)); if (hit != null) _view.Sc.FlyTo(hit.Index); } };
        DockPanel.SetDock(_search, Dock.Top);
        bodies.Children.Add(_search);
        bodies.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
        var missionsView = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _missionList };
        var eventsView = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _eventList };
        void ShowNav(FrameworkElement c) { _leftContent.Content = c; Motion.Rise(c, 14, 320, 0); }
        _navBodies.Checked += (_, _) => ShowNav(bodies);
        _navMissions.Checked += (_, _) => ShowNav(missionsView);
        _navEvents.Checked += (_, _) => ShowNav(eventsView);
        _left = Glass(nav);
        _left.Width = 268; _left.HorizontalAlignment = HorizontalAlignment.Left; _left.Margin = new Thickness(16, 168, 0, 104);
        _stage.Children.Add(_left);

        // ================================================================ rechts: Info · Mathe · Mission
        var rightDock = new DockPanel();
        var rTabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        _tabInfo = Tab("Info", "solright"); _tabMath = Tab("Mathematik", "solright"); _tabMission = Tab("Mission", "solright");
        rTabs.Children.Add(_tabInfo); rTabs.Children.Add(_tabMath); rTabs.Children.Add(_tabMission);
        DockPanel.SetDock(rTabs, Dock.Top);
        rightDock.Children.Add(rTabs);
        rightDock.Children.Add(_rightContent);

        // Info
        var info = new StackPanel();
        _type = new TextBlock { FontSize = 12.5 }.Res(TextBlock.ForegroundProperty, "Accent");
        var btnRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
        _flyBtn = new Button { Style = St("AccentButton"), Tag = "", Content = "Hinfliegen", Margin = new Thickness(0, 0, 8, 6) };
        _flyBtn.Click += (_, _) =>
        {
            var sc = _view.Sc;
            if (sc.OnSurface && sc.Selected != sc.Focus) { sc.LookAt(sc.Selected); return; }
            sc.Autopilot = false; sc.LeaveSurface(); sc.FlyTo(sc.Selected);
        };
        _standBtn = new Button { Style = St("GhostButton"), Content = "Auf der Oberfläche stehen", Margin = new Thickness(0, 0, 8, 6),
                                 ToolTip = "Auf dem Körper stehen und in den Himmel schauen – Monde zeigen ihren Planeten, Planeten einen Sonnenuntergang" };
        _standBtn.Click += (_, _) =>
        {
            var sc = _view.Sc; sc.Autopilot = false;
            if (sc.OnSurface && sc.Selected == sc.Focus) sc.LeaveSurface();
            else if (CanStand(B[sc.Selected])) { sc.StandOn(sc.Selected); _altSlider.Value = Math.Log10(sc.SurfaceAltitude); }
        };
        var stop = new Button { Style = St("GhostButton"), Content = "Flug anhalten", Margin = new Thickness(0, 0, 8, 6) };
        stop.Click += (_, _) => _view.Sc.StopFlight();
        btnRow.Children.Add(_flyBtn); btnRow.Children.Add(_standBtn); btnRow.Children.Add(stop);
        _surfPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 4) };
        var altRow = new DockPanel();
        _altVal = new TextBlock { FontSize = 12 }.Res(TextBlock.FontFamilyProperty, "NumFont");
        DockPanel.SetDock(_altVal, Dock.Right);
        altRow.Children.Add(_altVal);
        altRow.Children.Add(new TextBlock { Text = "Höhe über Grund", FontSize = 12 }.Res(TextBlock.ForegroundProperty, "Sub"));
        _altSlider = new Slider { Minimum = Math.Log10(0.02), Maximum = 5, Value = Math.Log10(0.3), ToolTip = "Von 20 m bis 100 000 km" };
        _altSlider.ValueChanged += (_, _) => _view.Sc.SetAltitude(Math.Pow(10, _altSlider.Value));
        _surfPanel.Children.Add(altRow); _surfPanel.Children.Add(_altSlider);
        _surfPanel.Children.Add(Hint("Ziehen: umschauen · Mausrad: Fernglas (Zoom) · Klick auf ein Objekt und „Hinsehen“ oder Doppelklick: dorthin schauen"));
        _live = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 6, 0, 0) }.Res(TextBlock.ForegroundProperty, "Text");
        _text = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 18.5, Margin = new Thickness(0, 4, 0, 0) }.Res(TextBlock.ForegroundProperty, "Sub");
        info.Children.Add(_type); info.Children.Add(btnRow); info.Children.Add(_surfPanel);
        info.Children.Add(Sec("Jetzt", new Thickness(0, 6, 0, 0))); info.Children.Add(_live);
        info.Children.Add(Sec("Steckbrief", new Thickness(0, 14, 0, 4))); info.Children.Add(_facts);
        info.Children.Add(Sec("Wissenswertes", new Thickness(0, 14, 0, 0))); info.Children.Add(_text);
        _infoTab = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = info };
        // Mathematik
        var mathHost = new StackPanel();
        mathHost.Children.Add(Hint("Die Bahn des gewählten Körpers – berechnet aus seinem Ort und seiner Geschwindigkeit in diesem Augenblick."));
        mathHost.Children.Add(_math);
        _mathTab = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = mathHost };
        // Mission
        var mis = new StackPanel();
        _missionTitle = new TextBlock { FontSize = 20, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight");
        _missionInfo = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8), LineHeight = 17.5 }.Res(TextBlock.ForegroundProperty, "Sub");
        var misBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var restart = new Button { Style = St("AccentButton"), Tag = "", Content = "Von vorn", Margin = new Thickness(0, 0, 8, 6) };
        restart.Click += (_, _) => { if (_view.Sc.ActiveMission is { } m) { _view.Sc.SetMission(m, true); _rate.Value = RealIdx; } };
        var endMis = new Button { Style = St("GhostButton"), Content = "Mission beenden", Margin = new Thickness(0, 0, 8, 6) };
        endMis.Click += (_, _) => { _view.Sc.SetMission(null, false); _tabInfo.IsChecked = true; UpdateMissionUi(); };
        misBtns.Children.Add(restart); misBtns.Children.Add(endMis);
        _autopilot = new CheckBox { Content = "Autopilot (Kamera und Zeitraffer folgen dem Ablauf)", IsChecked = true, Margin = new Thickness(0, 0, 0, 10) };
        _autopilot.Click += (_, _) => _view.Sc.Autopilot = _autopilot.IsChecked == true;
        var phaseBox = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12) }.Res(Border.BackgroundProperty, "AccentSoft");
        var phaseStack = new StackPanel();
        _phaseImg = new Image { Stretch = Stretch.UniformToFill, Height = 170 };
        var imgGrid = new Grid();
        imgGrid.Children.Add(_phaseImg);
        imgGrid.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6), Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
            Child = new TextBlock { Text = "Simulation", FontSize = 9.5, Foreground = Brushes.White, Opacity = 0.85 } });
        _phaseImgBox = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(-4, -2, -4, 10), Child = imgGrid, Visibility = Visibility.Collapsed };
        _phaseImgBox.Clip = null;
        _phaseImgBox.SizeChanged += (_, e) => _phaseImgBox.Clip = new RectangleGeometry(new Rect(e.NewSize), 8, 8);
        phaseStack.Children.Add(_phaseImgBox);
        _phaseTitle = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "Text");
        _phaseText = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 18, Margin = new Thickness(0, 4, 0, 0) }.Res(TextBlock.ForegroundProperty, "Text");
        phaseStack.Children.Add(_phaseTitle); phaseStack.Children.Add(_phaseText);
        phaseBox.Child = phaseStack;
        mis.Children.Add(_missionTitle); mis.Children.Add(_missionInfo); mis.Children.Add(misBtns); mis.Children.Add(_autopilot); mis.Children.Add(phaseBox);
        mis.Children.Add(Sec("Ablauf", new Thickness(0, 0, 0, 4))); mis.Children.Add(_phaseList);
        _missionTab = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = mis };
        void ShowRight(FrameworkElement c) { _rightContent.Content = c; Motion.Rise(c, 14, 320, 0); }
        _tabInfo.Checked += (_, _) => ShowRight(_infoTab);
        _tabMath.Checked += (_, _) => { ShowRight(_mathTab); _math.Update(_view.Sc.Selected, _view.Sc.Jd); };
        _tabMission.Checked += (_, _) => ShowRight(_missionTab);
        _right = Glass(rightDock);
        _right.Width = 360; _right.HorizontalAlignment = HorizontalAlignment.Right; _right.Margin = new Thickness(0, 16, 16, 104);
        _stage.Children.Add(_right);

        // ================================================================ unten: Lauftext, Zeit, Kapitel
        var bottom = new StackPanel();
        var marqueeHost = new Canvas { Height = 16, ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8), IsHitTestVisible = false };
        _marquee = Mono(10.5, 120).Res(TextBlock.ForegroundProperty, "Sub"); _marquee.Opacity = 0.7;
        _marquee.RenderTransform = new TranslateTransform();
        marqueeHost.Children.Add(_marquee);
        bottom.Children.Add(marqueeHost);
        var tg = new Grid();
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) tg.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        bottom.Children.Add(tg);
        _track.Margin = new Thickness(0, 8, 0, 0);
        _track.Seek += k => _view.Sc.GotoPhase(k);
        bottom.Children.Add(_track);
        // Datum (Klick: eingeben)
        var dateStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 240, Cursor = Cursors.Hand, ToolTip = "Klicken, um ein Datum einzugeben", Background = Brushes.Transparent };
        _date = new TextBlock { FontSize = 18 }.Res(TextBlock.FontFamilyProperty, "NumFont").Res(TextBlock.ForegroundProperty, "Text");
        _local = new TextBlock { FontSize = 11 }.Res(TextBlock.ForegroundProperty, "Sub");
        dateStack.Children.Add(_date); dateStack.Children.Add(_local);
        var dateEdit = new TextBox { FontSize = 14, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, MinWidth = 220, ToolTip = "z. B. 12.08.2026 17:45 (UTC) – Enter übernimmt" };
        var dateHost = new Grid(); dateHost.Children.Add(dateStack); dateHost.Children.Add(dateEdit);
        dateStack.MouseLeftButtonUp += (_, _) =>
        {
            dateEdit.Text = Astro.FromJd(_view.Sc.Jd).ToString("dd.MM.yyyy HH:mm", Loc.Culture); dateStack.Visibility = Visibility.Collapsed; dateEdit.Visibility = Visibility.Visible;
            dateEdit.Focus(); dateEdit.SelectAll();
        };
        void EndEdit(bool take)
        {
            if (take && DateTime.TryParse(dateEdit.Text, Loc.Culture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var dt))
                SetDate(dt);
            dateEdit.Visibility = Visibility.Collapsed; dateStack.Visibility = Visibility.Visible;
        }
        dateEdit.KeyDown += (_, e) => { if (e.Key == Key.Enter) EndEdit(true); else if (e.Key == Key.Escape) EndEdit(false); };
        dateEdit.LostFocus += (_, _) => EndEdit(false);
        tg.Children.Add(dateHost);
        // Steuerung
        var ctl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 16, 0) };
        Button Ic(string glyph, string tip, Action a)
        {
            var b = new Button { Style = St("GhostButton"), Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 },
                                 Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip };
            b.Click += (_, _) => a();
            ctl.Children.Add(b);
            return b;
        }
        Ic("", "Langsamer / rückwärts", () => { _view.Sc.Autopilot = false; _rate.Value = Math.Max(_rate.Value - 1, 0); });
        _play = Ic("", "Anhalten / weiter", () => { _view.Sc.Paused = !_view.Sc.Paused; UpdatePlay(); });
        Ic("", "Schneller", () => { _view.Sc.Autopilot = false; _rate.Value = Math.Min(_rate.Value + 1, Rates.Length - 1); });
        var now = new Button { Style = St("GhostButton"), Content = "Jetzt", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Zur aktuellen Uhrzeit, Echtzeit" };
        now.Click += (_, _) => { _view.Sc.Autopilot = false; SetDate(DateTime.UtcNow); _rate.Value = RealIdx; _view.Sc.Rate = Rates[RealIdx].rate; _view.Sc.Paused = false; UpdatePlay(); };
        ctl.Children.Add(now);
        Grid.SetColumn(ctl, 1);
        tg.Children.Add(ctl);
        var rateCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _rateTxt = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 0, 0, 2) }.Res(TextBlock.ForegroundProperty, "Sub");
        _rate = new Slider { Minimum = 0, Maximum = Rates.Length - 1, Value = RealIdx, IsSnapToTickEnabled = true, TickFrequency = 1, ToolTip = "Zeitraffer: wie viel Zeit pro Sekunde vergeht" };
        _rate.ValueChanged += (_, _) => { _view.Sc.Rate = Rates[(int)_rate.Value].rate; UpdateRate(); };
        rateCol.Children.Add(_rateTxt); rateCol.Children.Add(_rate);
        Grid.SetColumn(rateCol, 2);
        tg.Children.Add(rateCol);
        // Darstellung (Aufklapp-Panel)
        var optBtn = new ToggleButton { Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 }, Padding = new Thickness(10, 6, 10, 6),
                                        Margin = new Thickness(14, 0, 0, 0), ToolTip = "Darstellung und Reisetempo", VerticalAlignment = VerticalAlignment.Center };
        var pop = new Popup { PlacementTarget = optBtn, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true, VerticalOffset = -10, Child = BuildOptions() };
        optBtn.Click += (_, _) => pop.IsOpen = optBtn.IsChecked == true;
        pop.Closed += (_, _) => optBtn.IsChecked = false;
        Grid.SetColumn(optBtn, 3);
        tg.Children.Add(optBtn);
        _bottom = Glass(bottom);
        _bottom.VerticalAlignment = VerticalAlignment.Bottom; _bottom.Margin = new Thickness(16, 0, 16, 16); _bottom.Padding = new Thickness(18, 8, 18, 12);
        _stage.Children.Add(_bottom);

        // ---- Verdrahtung
        _view.Sc.SelectionChanged += i => Dispatcher.BeginInvoke(() => ShowInfo(i, true));
        _view.Sc.FocusChanged += i => Dispatcher.BeginInvoke(() => ShowInfo(_view.Sc.Selected, true));
        _view.Sc.PhaseChanged += k => Dispatcher.BeginInvoke(() => { UpdateMissionUi(); SyncRate(); });
        FillList(); FillMissions(); FillEvents();
        _navBodies.IsChecked = true; _tabInfo.IsChecked = true;
        UpdateRate(); UpdatePlay(); UpdateMissionUi();
        ShowInfo(_view.Sc.Selected, true);
        _hook = new FrameHook(Tick);
        IsVisibleChanged += (_, _) =>
        {
            _hook.On = IsVisible; _view.Active = IsVisible;
            if (!IsVisible) return;
            // Auftritt: Bühne blendet aus Schwarz auf, Panels steigen gestaffelt auf, Titel entschlüsselt sich
            Motion.Rise(_left, 26, 600, 120, -18); Motion.Rise(_right, 26, 600, 200, 18); Motion.Rise(_bottom, 30, 600, 280);
            Motion.Scramble(_bigName, 700, 150);
        };
    }

    // ---------------------------------------------------------------- Darstellung (Aufklapp-Panel)
    FrameworkElement BuildOptions()
    {
        var opts = new StackPanel { Width = 300 };
        opts.Children.Add(Sec("Reisetempo", new Thickness(0, 0, 0, 5)));
        var speeds = new (double kms, string name, string tip)[]
        {
            (0, "Kamerafahrt", "Ein paar Sekunden, egal wie weit – der Abstand wird logarithmisch überbrückt"),
            (17, "Raumsonde (17 km/s)", "So schnell wie Voyager 1 – bis zum Mond 6 Stunden, bis Neptun 8 Jahre"),
            (Astro.C, "Lichtgeschwindigkeit", "Zum Mond 1,3 s, zur Sonne 8 min 20 s, zu Neptun 4 Stunden – so groß ist das Sonnensystem wirklich"),
            (Astro.C * 10, "10-fache Lichtgeschw.", "Nur in der Fantasie – ein Zehntel der Lichtlaufzeit"),
            (Astro.C * 100, "100-fache Lichtgeschw.", ""), (Astro.C * 1000, "1000-fache Lichtgeschw.", ""),
        };
        var spBox = new ComboBox { FontSize = 12, ItemsSource = speeds.Select(s => s.name).ToList(), SelectedIndex = 0, ToolTip = "Wie schnell beim Doppelklick oder „Hinfliegen“ gereist wird" };
        spBox.SelectionChanged += (_, _) => _view.Sc.TravelSpeed = speeds[Math.Max(spBox.SelectedIndex, 0)].kms;
        opts.Children.Add(spBox);
        opts.Children.Add(Sec("Darstellung", new Thickness(0, 14, 0, 2)));
        void Ck(string t, bool v, string tip, Action<bool> set)
        {
            var c = new CheckBox { Content = t, IsChecked = v, Margin = new Thickness(0, 6, 0, 0), ToolTip = tip };
            c.Click += (_, _) => set(c.IsChecked == true);
            opts.Children.Add(c);
        }
        Ck("Bahnen", true, "Umlaufbahnen der Planeten, Zwergplaneten und (in der Nähe) der Monde", v => _view.Sc.ShowOrbits = v);
        Ck("Namen", true, "Beschriftungen an den Körpern", v => _view.Sc.ShowLabels = v);
        Ck("Kleinkörper-Bahnen und -Namen", false, "Bahnen und Namen von Asteroiden, Kometen, Raumsonden und Meteorströmen", v => _view.Sc.ShowSmallOrbits = v);
        Ck("Ferne Planeten als Lichtpunkte", true, "In echter Helligkeit wären ferne Planeten oft unsichtbar – so leuchten sie wie am Nachthimmel", v => _view.Sc.Highlight = v);
        opts.Children.Add(new TextBlock { Text = "Asteroiden, Kuipergürtel, Oortsche Wolke", FontSize = 12, Margin = new Thickness(0, 10, 0, 4) }.Res(TextBlock.ForegroundProperty, "Sub"));
        var dots = new ComboBox { FontSize = 12, ItemsSource = new[] { "ausblenden", "echte Helligkeit (fast unsichtbar)", "hervorgehoben" }, SelectedIndex = 2,
                                  ToolTip = "≈ 60 000 Kleinkörper auf echten Bahnen: Hauptgürtel mit Kirkwood-Lücken, Trojaner, Hildas, Kuipergürtel, Oortsche Wolke, Meteorströme" };
        dots.SelectionChanged += (_, _) => _view.Sc.DotMode = Math.Max(dots.SelectedIndex, 0);
        opts.Children.Add(dots);
        var expRow = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
        var expVal = new TextBlock { FontSize = 12, Text = "auto" }.Res(TextBlock.FontFamilyProperty, "NumFont");
        DockPanel.SetDock(expVal, Dock.Right);
        expRow.Children.Add(expVal);
        expRow.Children.Add(new TextBlock { Text = "Belichtung", FontSize = 12 }.Res(TextBlock.ForegroundProperty, "Sub"));
        opts.Children.Add(expRow);
        var exp = new Slider { Minimum = -6, Maximum = 8, Value = 0, ToolTip = "Automatisch auf das Ziel abgestimmt; hier heller oder dunkler stellen (Blendenstufen). Hell: Korona, Sternbilder, Nachtseiten." };
        exp.ValueChanged += (_, _) => { _view.Sc.ExposureBias = exp.Value; expVal.Text = Math.Abs(exp.Value) < 0.05 ? "auto" : $"{exp.Value:+0.#;−0.#} Blenden"; };
        opts.Children.Add(exp);
        var g = Glass(opts);
        g.Res(Border.BackgroundProperty, "Card");
        return g;
    }

    void SetDate(DateTime utc) => _view.Sc.Jd = Astro.ToJd(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    // ---------------------------------------------------------------- Ereignisse
    List<(string name, string sub, Action go)> Events()
    {
        int I(string n) => SolarCatalog.Find(n).Index;
        void Go(DateTime utc, string target, double dist, double yaw, double pitch, int rateIdx = RealIdx)
        {
            _view.Sc.SetMission(null, false); UpdateMissionUi();
            SetDate(utc); _rate.Value = rateIdx; _view.Sc.Rate = Rates[rateIdx].rate; _view.Sc.Paused = false; UpdatePlay();
            _view.Sc.LeaveSurface();
            _view.Sc.Jump(I(target), dist, yaw, pitch);
            ShowInfo(I(target), true);
        }
        double SunSideYaw(DateTime utc) { var e = Ephem.Abs(SolarCatalog.Find("Erde"), Astro.ToJd(utc)); return Math.Atan2(-e.Y, -e.X); }
        void Stand(string target, string look)
        {
            _view.Sc.SetMission(null, false); UpdateMissionUi();
            _rate.Value = RealIdx; _view.Sc.Paused = false; UpdatePlay();
            int i = I(target);
            _view.Sc.Jump(i); _view.Sc.StandOn(i);
            if (look != null) _view.Sc.LookAt(I(look));
            ShowInfo(i, true);
        }
        void Night(DateTime utc, double lat, double lon, double az, double el)
        {
            _view.Sc.SetMission(null, false); UpdateMissionUi();
            SetDate(utc); _rate.Value = RealIdx; _view.Sc.Rate = Rates[RealIdx].rate; _view.Sc.Paused = false; UpdatePlay();
            int i = I("Erde");
            _view.Sc.Jump(i); _view.Sc.StandAt(i, lat, lon, az, el);
            ShowInfo(i, true);
        }
        var ecl26 = new DateTime(2026, 8, 12, 17, 46, 0, DateTimeKind.Utc);
        var ecl27 = new DateTime(2027, 8, 2, 10, 7, 0, DateTimeKind.Utc);
        return new()
        {
            ("Heute, jetzt", "Erde", () => Go(DateTime.UtcNow, "Erde", 60_000, SunSideYaw(DateTime.UtcNow) + 0.7, 0.35)),
            ("Nachthimmel über Deutschland: Orion und Wintersternbilder", "15.12.2026 · 22 Uhr", () => Night(new DateTime(2026, 12, 15, 21, 0, 0, DateTimeKind.Utc), 50.1, 8.7, 160, 32)),
            ("Nachthimmel im Sommer: Milchstraße und Sommerdreieck", "10.08.2026 · 23 Uhr", () => Night(new DateTime(2026, 8, 10, 21, 0, 0, DateTimeKind.Utc), 50.1, 8.7, 175, 45)),
            ("Südhimmel aus Chile: Kreuz des Südens und Magellansche Wolken", "Atacama", () => Night(new DateTime(2026, 6, 20, 3, 0, 0, DateTimeKind.Utc), -24.6, -70.4, 180, 35)),
            ("Am Boden: Erde über dem Mondhorizont", "Mond", () => Stand("Mond", "Erde")),
            ("Am Boden: Sonnenuntergang auf dem Mars", "Mars", () => Stand("Mars", null)),
            ("Am Boden: Sonnenuntergang auf der Erde", "Erde", () => Stand("Erde", null)),
            ("Am Boden: Jupiter über Io", "Io", () => Stand("Io", "Jupiter")),
            ("Am Boden: Saturn über Titan", "Titan", () => Stand("Titan", "Saturn")),
            ("Am Boden: Saturn über Enceladus", "Enceladus", () => Stand("Enceladus", "Saturn")),
            ("Totale Sonnenfinsternis 12.08.2026 (Spanien)", "12.08.2026", () => Go(ecl26, "Erde", 32_000, SunSideYaw(ecl26) + 0.5, 0.9, RealIdx + 1)),
            ("Totale Sonnenfinsternis 02.08.2027 (Ägypten)", "02.08.2027", () => Go(ecl27, "Erde", 32_000, SunSideYaw(ecl27) + 0.1, 0.35, RealIdx + 1)),
            ("Totale Mondfinsternis 03.03.2026", "03.03.2026", () => Go(new DateTime(2026, 3, 3, 11, 33, 0, DateTimeKind.Utc), "Mond", 12_000, 0.3, 0.1, RealIdx + 1)),
            ("Apophis rast an der Erde vorbei (13.04.2029)", "13.04.2029", () => Go(new DateTime(2029, 4, 12, 12, 0, 0, DateTimeKind.Utc), "Erde", 400_000, 1.0, 0.5, RealIdx + 2)),
            ("Halley kehrt zurück (Juli 2061)", "2061", () => Go(new DateTime(2061, 6, 1, 0, 0, 0, DateTimeKind.Utc), "Halley", 6e7, 0.5, 0.4, RealIdx + 3)),
            ("Komet Hale-Bopp (April 1997)", "1997", () => Go(new DateTime(1997, 3, 25, 0, 0, 0, DateTimeKind.Utc), "Hale-Bopp", 8e7, 2.0, 0.3, RealIdx + 3)),
            ("Komet Tsuchinshan-ATLAS (Okt. 2024)", "2024", () => Go(new DateTime(2024, 10, 1, 0, 0, 0, DateTimeKind.Utc), "Tsuchinshan-ATLAS", 4e7, 1.0, 0.3, RealIdx + 3)),
            ("Große Konjunktion Jupiter–Saturn (21.12.2020)", "21.12.2020", () => Go(new DateTime(2020, 12, 21, 18, 0, 0, DateTimeKind.Utc), "Erde", 2e5, 0.2, 0.1, RealIdx + 2)),
            ("Perseiden: Erde im Staubstrom (12.08.)", "August", () => { var t = new DateTime(DateTime.UtcNow.Year, 8, 12, 0, 0, 0, DateTimeKind.Utc); Go(t, "Perseiden", 6e7, 0.5, 0.6, RealIdx + 3); _view.Sc.DotMode = 2; }),
            ("Saturn-Tagundnachtgleiche (Ringe von der Kante, Mai 2025)", "Mai 2025", () => Go(new DateTime(2025, 5, 6, 0, 0, 0, DateTimeKind.Utc), "Saturn", 7e5, 0.6, 0.0, RealIdx + 2)),
            ("New Horizons fliegt an Pluto vorbei (14.07.2015)", "14.07.2015", () => Go(new DateTime(2015, 7, 14, 11, 50, 0, DateTimeKind.Utc), "Pluto", 12_000, 0.4, 0.3, RealIdx + 1)),
        };
    }

    void UpdatePlay() => ((TextBlock)_play.Content).Text = _view.Sc.Paused ? "" : "";
    void UpdateRate() => _rateTxt.Text = Loc.T("Zeitraffer: ") + Loc.T(Rates[(int)_rate.Value].name);
    /// <summary>Autopilot hat das Tempo gesetzt: Regler auf die nächste Stufe, Text mit dem genauen Wert.</summary>
    void SyncRate()
    {
        double r = _view.Sc.Rate;
        int best = 0;
        for (int i = 0; i < Rates.Length; i++) if (Math.Abs(Math.Log(Math.Abs(Rates[i].rate)) - Math.Log(Math.Max(Math.Abs(r), 1e-9))) < Math.Abs(Math.Log(Math.Abs(Rates[best].rate)) - Math.Log(Math.Max(Math.Abs(r), 1e-9))) && Math.Sign(Rates[i].rate) == Math.Sign(r)) best = i;
        if ((int)_rate.Value != best) { var keep = _view.Sc.Rate; _rate.Value = best; _view.Sc.Rate = keep; }
        _rateTxt.Text = Loc.T("Zeitraffer: ") + RateName(r);
    }
    static string RateName(double daysPerSec)
    {
        double s = daysPerSec * 86400;
        if (Math.Abs(s - 1) < 1e-6) return Loc.T("Echtzeit");
        string a = Math.Abs(s) < 120 ? $"{s:0.#} s/s" : Math.Abs(s) < 7200 ? $"{s / 60:0.#} min/s" : Math.Abs(s) < 172800 ? $"{s / 3600:0.#} h/s" : $"{s / 86400:0.#} d/s";
        return a;
    }

    // ---------------------------------------------------------------- Listen
    static bool Match(Body b, string q) => !string.IsNullOrWhiteSpace(q) && (b.Name.Contains(q.Trim(), StringComparison.CurrentCultureIgnoreCase) || Loc.T(b.Name).Contains(q.Trim(), StringComparison.CurrentCultureIgnoreCase));

    void FillList()
    {
        _list.Children.Clear(); _rows.Clear();
        string q = _search?.Text ?? "";
        bool filter = !string.IsNullOrWhiteSpace(q);
        void Group(string title, IEnumerable<Body> bodies, bool withMoons)
        {
            var items = bodies.ToList();
            if (filter) items = items.Where(b => Match(b, q) || (withMoons && B.Any(m => m.Parent == b.Index && m.Kind == BodyKind.Moon && Match(m, q)))).ToList();
            if (items.Count == 0) return;
            _list.Children.Add(new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 10, 0, 3) }.Res(TextBlock.ForegroundProperty, "NavGroupFg"));
            foreach (var b in items)
            {
                Row(b, 0);
                if (!withMoons) continue;
                foreach (var m in B.Where(m => m.Parent == b.Index && m.Kind == BodyKind.Moon))
                    if (!filter || Match(m, q) || Match(b, q)) Row(m, 1);
            }
        }
        Group("STERN", B.Where(b => b.Kind == BodyKind.Star), false);
        Group("PLANETEN", B.Where(b => b.Kind == BodyKind.Planet), true);
        Group("ZWERGPLANETEN", B.Where(b => b.Kind == BodyKind.Dwarf), true);
        Group("ASTEROIDEN", B.Where(b => b.Kind == BodyKind.Asteroid), false);
        Group("KOMETEN", B.Where(b => b.Kind == BodyKind.Comet), false);
        Group("METEORSTRÖME", B.Where(b => b.Kind == BodyKind.Stream), false);
        Group("RAUMSONDEN", B.Where(b => b.Kind == BodyKind.Probe), false);
        MarkSelected();
    }

    void Row(Body b, int indent)
    {
        var c = SolarScene.KindColor(b.Kind);
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = indent > 0 ? 5 : 8, Height = indent > 0 ? 5 : 8, Fill = new SolidColorBrush(c), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        sp.Children.Add(new TextBlock { Text = b.Name, FontSize = indent > 0 ? 12 : 13 }.Res(TextBlock.ForegroundProperty, indent > 0 ? "Sub" : "Text"));
        var row = new Border { Child = sp, Padding = new Thickness(8 + indent * 16, 4, 8, 4), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = Brushes.Transparent,
                               ToolTip = $"{b.Type} – Klick: Infos · Doppelklick: hinfliegen" };
        row.MouseLeftButtonUp += (_, _) => _view.Sc.Select(b.Index);
        row.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { _view.Sc.Autopilot = false; _view.Sc.FlyTo(b.Index); } };
        row.MouseEnter += (_, _) => { if (_view.Sc.Selected != b.Index) row.Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)); };
        row.MouseLeave += (_, _) => MarkSelected();
        _rows[b.Index] = row;
        _list.Children.Add(row);
    }

    void MarkSelected()
    {
        foreach (var (i, r) in _rows)
        {
            if (i == _view.Sc.Selected) r.Res(Border.BackgroundProperty, "AccentSoft");
            else { r.ClearValue(Border.BackgroundProperty); r.Background = Brushes.Transparent; }
        }
    }

    /// <summary>Missionen als Karten: Jahr groß, Name, eine Zeile; Klick startet sie mit Autopilot.</summary>
    void FillMissions()
    {
        _missionList.Children.Clear();
        foreach (var m in MissionCatalog.All)
        {
            var sp = new StackPanel();
            var top = new DockPanel();
            var year = new TextBlock { Text = Astro.FromJd(m.Phases[0].Jd).Year.ToString(), FontSize = 11, Margin = new Thickness(8, 2, 0, 0) }.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Accent");
            DockPanel.SetDock(year, Dock.Right);
            top.Children.Add(year);
            top.Children.Add(new TextBlock { Text = m.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }.Res(TextBlock.ForegroundProperty, "Text"));
            sp.Children.Add(top);
            sp.Children.Add(new TextBlock { Text = m.Route ?? string.Join(" → ", m.Phases.Select(p => p.Look).Where(l => SolarCatalog.Find(l)?.Kind != BodyKind.Probe).Distinct().Take(5).Select(Loc.T)),
                                            FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) }.Res(TextBlock.ForegroundProperty, "Sub"));
            var card = new Border { Child = sp, Padding = new Thickness(12, 9, 12, 10), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
                                    ToolTip = "Mission starten – Kamera und Zeitraffer folgen dem Ablauf" }
                .Res(Border.BorderBrushProperty, "GlassStroke");
            card.Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));
            card.MouseEnter += (_, _) => card.Res(Border.BackgroundProperty, "AccentSoft");
            card.MouseLeave += (_, _) => { card.ClearValue(Border.BackgroundProperty); card.Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)); };
            card.MouseLeftButtonUp += (_, _) => StartMission(m);
            _missionList.Children.Add(card);
        }
        _missionList.Children.Add(Hint("Die Bahnen sind aus den echten Start-, Vorbeiflug- und Landezeiten berechnet: Zwischen zwei Punkten fliegt das Raumschiff auf der Kepler-Bahn, die genau in der richtigen Zeit dorthin führt (Lambert-Problem)."));
    }

    void StartMission(Mission m)
    {
        _view.Sc.SetMission(m, true);
        _autopilot.IsChecked = true;
        _tabMission.IsChecked = true;
        UpdateMissionUi();
    }

    void FillEvents()
    {
        _eventList.Children.Clear();
        foreach (var (name, sub, go) in Events())
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = name, FontSize = 12.5, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "Text"));
            sp.Children.Add(new TextBlock { Text = sub, FontSize = 10.5, Margin = new Thickness(0, 1, 0, 0) }.Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Sub"));
            var row = new Border { Child = sp, Padding = new Thickness(10, 7, 10, 8), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            row.MouseEnter += (_, _) => row.Res(Border.BackgroundProperty, "AccentSoft");
            row.MouseLeave += (_, _) => { row.ClearValue(Border.BackgroundProperty); row.Background = Brushes.Transparent; };
            row.MouseLeftButtonUp += (_, _) => go();
            _eventList.Children.Add(row);
        }
    }

    // ---------------------------------------------------------------- Mission
    void UpdateMissionUi()
    {
        var m = _view.Sc.ActiveMission;
        _tabMission.Visibility = m != null ? Visibility.Visible : Visibility.Collapsed;
        _track.Visibility = m != null ? Visibility.Visible : Visibility.Collapsed;
        _track.Mission = m;
        if (m == null) { if (_tabMission.IsChecked == true) _tabInfo.IsChecked = true; return; }
        if (_missionTitle.Text != m.Name)
        {
            _missionTitle.Text = m.Name; _missionInfo.Text = m.Info;
            _phaseList.Children.Clear(); _phaseRows.Clear();
            for (int k = 0; k < m.Phases.Count; k++)
            {
                int kk = k; var p = m.Phases[k];
                var dp = new DockPanel();
                var tt = new TextBlock { Text = Astro.FromJd(p.Jd).ToString(p.Jd - m.Phases[0].Jd < 30 ? "dd.MM. HH:mm" : "dd.MM.yyyy", Loc.Culture), FontSize = 10.5, Width = 82, VerticalAlignment = VerticalAlignment.Center }
                    .Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Sub");
                DockPanel.SetDock(tt, Dock.Left);
                dp.Children.Add(tt);
                if (MissionImages.Get(m, k, 128) is { } thumb)
                {
                    var th = new Border { Width = 52, Height = 29, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                        Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill } };
                    DockPanel.SetDock(th, Dock.Left);
                    dp.Children.Add(th);
                }
                dp.Children.Add(new TextBlock { Text = p.Title, FontSize = 12.5, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "Text"));
                var row = new Border { Child = dp, Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Zu diesem Abschnitt springen" };
                row.MouseLeftButtonUp += (_, _) => { _view.Sc.GotoPhase(kk); _autopilot.IsChecked = true; };
                _phaseRows.Add(row);
                _phaseList.Children.Add(row);
            }
        }
        int cur = _view.Sc.MissionPhase;
        for (int k = 0; k < _phaseRows.Count; k++)
        {
            if (k == cur) _phaseRows[k].Res(Border.BackgroundProperty, "AccentSoft");
            else { _phaseRows[k].ClearValue(Border.BackgroundProperty); _phaseRows[k].Background = Brushes.Transparent; }
        }
        var ph = cur >= 0 && cur < m.Phases.Count ? m.Phases[cur] : null;
        string title = ph?.Title ?? Loc.T("Vor dem Start");
        if (_phaseTitle.Text != Loc.T(title))
        {
            _phaseTitle.Text = title; _phaseText.Text = ph?.Text ?? m.Info;
            var img = MissionImages.Get(m, Math.Max(cur, 0));
            _phaseImg.Source = img; _phaseImgBox.Visibility = img != null ? Visibility.Visible : Visibility.Collapsed;
            if (img != null) Motion.Rise(_phaseImgBox, 10, 420, 0);
            Motion.Rise(_phaseTitle, 10, 380, 0); Motion.Rise(_phaseText, 10, 420, 60);
        }
        _track.Current = cur;
        _track.InvalidateVisual();
    }

    // ---------------------------------------------------------------- Info
    void ShowInfo(int i, bool full)
    {
        var b = B[i];
        if (full || _shown != i)
        {
            _shown = i;
            _type.Text = b.Type + (b.Approx ? "  ·  Bahnlage ungefähr" : "");
            _text.Text = b.Info;
            _facts.Children.Clear();
            foreach (var (k, v) in b.Facts)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var kt = new TextBlock { Text = k, FontSize = 12, Width = 120, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "Sub");
                DockPanel.SetDock(kt, Dock.Left);
                dp.Children.Add(kt);
                dp.Children.Add(new TextBlock { Text = v, FontSize = 12, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "Text"));
                _facts.Children.Add(dp);
            }
            MarkSelected();
            if (_titleBody != i)
            {
                _titleBody = i;
                _bigName.Text = Loc.T(b.Name).ToUpper(Loc.Culture);
                _eyebrow.Text = (KindNo(b.Kind) + " — " + Loc.T(b.Type)).ToUpper(Loc.Culture);
                Motion.Scramble(_bigName, 600, 0); Motion.Rise(_eyebrow, 8, 360, 0); Motion.Rise(_subline, 8, 420, 80);
                if (_tabInfo.IsChecked == true && _infoTab is ScrollViewer { Content: Panel p }) Motion.Stagger(p.Children.Cast<UIElement>().Take(6), 14, 40);
                BuildMarquee(b);
            }
            if (_tabMath.IsChecked == true) _math.Update(i, _view.Sc.Jd);
        }
        UpdateLive();
    }

    static string KindNo(BodyKind k) => k switch
    {
        BodyKind.Star => "00", BodyKind.Planet => "01", BodyKind.Dwarf => "02", BodyKind.Moon => "03", BodyKind.Asteroid => "04", BodyKind.Comet => "05", BodyKind.Stream => "06", _ => "07",
    };

    /// <summary>Lauftext: Steckbrief und Live-Werte des Ziels, zweimal hintereinander (nahtlose Schleife).</summary>
    void BuildMarquee(Body b)
    {
        var parts = new List<string> { Loc.T(b.Name).ToUpper(Loc.Culture), Loc.T(b.Type).ToUpper(Loc.Culture) };
        parts.AddRange(b.Facts.Select(f => $"{Loc.T(f.k)} {Loc.T(f.v)}".ToUpper(Loc.Culture)));
        string s = string.Join("   ·   ", parts) + "   ·   ";
        _marquee.Text = s + s + s;
    }

    void UpdateLive()
    {
        var b = B[_shown < 0 ? 0 : _shown];
        double jd = _view.Sc.Jd;
        var p = Ephem.Abs(b, jd);
        var earth = Ephem.Abs(SolarCatalog.Find("Erde"), jd);
        var cam = _view.Sc.CamPos;
        var lines = new List<string>();
        string sub = "";
        if (b.Index != 0)
        {
            lines.Add($"Abstand zur Sonne: {Astro.Km(p.Len)}  ({Astro.LightTime(p.Len)} Licht)");
            if (b.Name != "Erde") lines.Add($"Abstand zur Erde: {Astro.Km((p - earth).Len)}  ({Astro.LightTime((p - earth).Len)} Licht)");
            if (b.Parent > 0 && b.Kind != BodyKind.Stream) lines.Add($"Abstand zu {B[b.Parent].Name}: {Astro.Km((p - Ephem.Abs(B[b.Parent], jd)).Len)}");
            if (b.Kind != BodyKind.Stream)
            {
                var v = b.Parent > 0 ? Ephem.Vel(b, jd, 0.001) - Ephem.Vel(B[b.Parent], jd, 0.001) : Ephem.Vel(b, jd);
                lines.Add($"Bahngeschwindigkeit: {v.Len / 86400:0.##} km/s");
                sub = b.Name == "Erde" ? $"{Astro.Km(p.Len)} · {v.Len / 86400:0.##} km/s · {Astro.LightTime(p.Len)} {Loc.T("Licht von der Sonne")}"
                                       : $"{Astro.Km(p.Len)} · {v.Len / 86400:0.##} km/s · {Astro.LightTime((p - earth).Len)} {Loc.T("Licht zur Erde")}";
            }
            double per = Ephem.Period(b);
            if (!double.IsInfinity(per) && b.Kind != BodyKind.Stream) lines.Add($"Umlaufzeit: {Astro.Duration(per)}");
        }
        else { lines.Add($"Abstand zur Erde: {Astro.Km(earth.Len)}  ({Astro.LightTime(earth.Len)} Licht)"); sub = "5 772 K · 1 391 400 km"; }
        bool standing = _view.Sc.OnSurface && _view.Sc.Focus == b.Index;
        double dc = standing ? _view.Sc.SurfaceAltitude : (p - cam).Len - (b.Rendered ? b.R : 0);
        lines.Add($"Kamera: {Astro.Km(Math.Max(dc, 0))} {(b.Rendered ? "über der Oberfläche" : "entfernt")}");
        if (b.Rendered && b.Kind != BodyKind.Star && dc > 0 && !standing)
        {
            double am = 2 * Math.Asin(Math.Min(1, b.R / (p - cam).Len)) / Astro.Deg * 60;
            lines.Add(am >= 120 ? $"Scheinbare Größe: {am / 60:0.#}° (Vollmond von der Erde ≈ 0,5°)" : $"Scheinbare Größe: {am:0.##}′ (Vollmond ≈ 31′)");
        }
        _live.Text = string.Join("\n", lines);
        _subline.Text = sub;
    }

    // ---------------------------------------------------------------- Takt
    void Tick()
    {
        var now = DateTime.UtcNow;
        double dt = (now - _last).TotalSeconds; _last = now;
        var t = Astro.FromJd(_view.Sc.Jd);
        _date.Text = t.ToString("dd.MM.yyyy  HH:mm:ss", Loc.Culture) + " UTC";
        // Lauftext gleitet stetig nach links
        if (_marquee.RenderTransform is TranslateTransform tt && _marquee.ActualWidth > 0)
        {
            _marqueeX -= dt * 38;
            if (-_marqueeX > _marquee.ActualWidth / 3) _marqueeX += _marquee.ActualWidth / 3;
            tt.X = _marqueeX;
        }
        _uiTimer += dt;
        if (_uiTimer < 0.25) return;
        _uiTimer = 0;
        var loc = DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime();
        _local.Text = $"{loc:dddd, dd. MMMM yyyy · HH:mm} Ortszeit".Replace("Ortszeit", Loc.T("Ortszeit"));
        var sc = _view.Sc;
        if (_view.Error != null) _hud.Text = "3D-Ansicht nicht verfügbar: " + _view.Error;
        else
        {
            var fb = B[sc.Focus];
            if (sc.OnSurface)
            {
                var (la, lo) = sc.SurfacePos;
                string onOff = fb.Surf is Surf.Gas or Surf.IceGiant ? "über den Wolken von" : "auf";
                _hud.Text = $"Standort {onOff} {fb.Name}: {Math.Abs(la):0.0}° {(la >= 0 ? "N" : "S")}, {Math.Abs(lo):0.0}° {(lo >= 0 ? (Loc.En ? "E" : "O") : "W")} · Höhe {Astro.Km(sc.SurfaceAltitude)} · Bildwinkel {sc.Fov:0.#}°";
            }
            else _hud.Text = sc.Flying ? "" : $"Ziel: {fb.Name} · Abstand {Astro.Km(Math.Max(sc.CamDistance - (fb.Rendered ? fb.R : 0), 0))}";
            bool here = sc.OnSurface && sc.Selected == sc.Focus;
            _standBtn.Content = Loc.T(here ? "Zurück in den Orbit" : "Auf der Oberfläche stehen");
            _standBtn.IsEnabled = here || CanStand(B[sc.Selected]);
            _flyBtn.Content = Loc.T(sc.OnSurface && sc.Selected != sc.Focus ? "Hinsehen" : "Hinfliegen");
            _surfPanel.Visibility = sc.OnSurface ? Visibility.Visible : Visibility.Collapsed;
            _altVal.Text = Astro.Km(sc.SurfaceAltitude);
            if (_autopilot.IsChecked != sc.Autopilot) _autopilot.IsChecked = sc.Autopilot;
        }
        if (_shown >= 0) UpdateLive();
        if (_tabMath.IsChecked == true) _math.Update(sc.Selected, sc.Jd);
        if (sc.ActiveMission != null) { _track.Jd = sc.Jd; _track.InvalidateVisual(); }
    }

    // ---------------------------------------------------------------- Testbilder
    public void ShotSet(DateTime utc, string target, double dist, double sunYaw, double pitch)
    {
        SetDate(utc); _view.Sc.Paused = true; UpdatePlay();
        _view.Sc.SetMission(null, false); UpdateMissionUi();
        _view.Sc.LeaveSurface();
        int i = SolarCatalog.Find(target).Index;
        _view.Sc.Jump(i, dist, _view.Sc.SunYaw(i) + sunYaw, pitch);
        ShowInfo(_view.Sc.Selected, true);
    }
    public void ShotStand(string target, string look)
    {
        int i = SolarCatalog.Find(target).Index;
        _view.Sc.Jump(i); _view.Sc.StandOn(i);
        if (look != null) _view.Sc.LookAt(SolarCatalog.Find(look).Index);
        ShowInfo(i, true);
    }
    public void ShotFly(string target) => _view.Sc.FlyTo(SolarCatalog.Find(target).Index);
    public void ShotMission(string name, int phase, bool math = false)
    {
        var m = MissionCatalog.All.First(x => x.Name.StartsWith(name));
        StartMission(m);
        if (phase > 0) _view.Sc.GotoPhase(phase);
        if (math) _tabMath.IsChecked = true;
    }
    public void ShotTab(int k) { (k == 0 ? _tabInfo : k == 1 ? _tabMath : _tabMission).IsChecked = true; }
    public void ShotNav(int k) { (k == 0 ? _navBodies : k == 1 ? _navMissions : _navEvents).IsChecked = true; }
}

/// <summary>Kapitel einer Mission als Zeitleiste: Punkte je Phase (gleich verteilt), Fortschritt, Klick springt.</summary>
public sealed class MissionTrack : FrameworkElement
{
    public Mission Mission;
    public int Current = -1;
    public double Jd;
    public event Action<int> Seek;
    public MissionTrack()
    {
        Cursor = Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (Mission == null || ActualWidth < 10) return;
            double x = e.GetPosition(this).X;
            int n = Mission.Phases.Count, k = (int)Math.Round((x - 8) / Math.Max(ActualWidth - 16, 1) * (n - 1));
            Seek?.Invoke(Math.Clamp(k, 0, n - 1));
        };
    }
    protected override void OnRender(DrawingContext dc)
    {
        var m = Mission;
        if (m == null || ActualWidth < 20) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        int n = m.Phases.Count;
        double y = 8, x0 = 8, x1 = ActualWidth - 8;
        double X(int k) => x0 + (x1 - x0) * k / Math.Max(n - 1, 1);
        // Fortschritt innerhalb der aktuellen Phase (Zeitanteil bis zur nächsten)
        double prog = Current < 0 ? 0 : Current >= n - 1 ? x1 :
            X(Current) + (X(Current + 1) - X(Current)) * Math.Clamp((Jd - m.Phases[Current].Jd) / Math.Max(m.Phases[Current + 1].Jd - m.Phases[Current].Jd, 1e-9), 0, 1);
        var acc = (Brush)Application.Current.TryFindResource("Accent") ?? Brushes.Orange;
        var subB = (Brush)Application.Current.TryFindResource("Sub") ?? Brushes.Gray;
        var textB = (Brush)Application.Current.TryFindResource("Text") ?? Brushes.White;
        var dimB = subB.Clone(); dimB.Opacity = 0.35; dimB.Freeze();
        var dim = new Pen(dimB, 2);
        dc.DrawLine(dim, new Point(x0, y), new Point(x1, y));
        if (prog > x0) dc.DrawLine(new Pen(acc, 2), new Point(x0, y), new Point(prog, y));
        var tf = new Typeface("Segoe UI");
        for (int k = 0; k < n; k++)
        {
            bool done = k <= Current;
            dc.DrawEllipse(done ? acc : dimB, null, new Point(X(k), y), k == Current ? 5 : 3.2, k == Current ? 5 : 3.2);
            if (k == Current || n <= 8)
            {
                var ft = new FormattedText(Loc.T(m.Phases[k].Title), Loc.Culture, FlowDirection.LeftToRight, tf, 9.5, k == Current ? textB : subB, 1.0) { MaxTextWidth = 140, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                double tx = Math.Clamp(X(k) - ft.Width / 2, 0, ActualWidth - ft.Width);
                if (k == Current || n <= 6) dc.DrawText(ft, new Point(tx, y + 7));
            }
        }
    }
}
