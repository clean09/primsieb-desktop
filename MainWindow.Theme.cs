using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using PrimSieb.Ui;

namespace PrimSieb;

/// <summary>
/// Erscheinungsbild: Auswahl auf der Einstellungsseite (Vorschaukarten in den Farben des jeweiligen Designs) und alles,
/// was beim Umschalten neu aufgebaut werden muss – Code-Bausteine, selbstgezeichnete Grafiken, Hintergrund der Startseite.
/// </summary>
public partial class MainWindow
{
    void InitTheme()
    {
        Theme.Changed += OnThemeChanged;
        InitEyebrows();
        ApplyThemeExtras();
        BuildThemeCards();
    }

    void SetTheme(Theme t)
    {
        if (Theme.Current == t) return;
        _cfg.Theme = t.Key;
        try { _cfg.Save(); } catch { }
        Theme.Apply(t);
    }

    void OnThemeChanged()
    {
        ApplyThemeExtras();
        RefreshHome();
        RefreshBoard();
        BuildInfoText();
        if (_aiResults.Count > 0) RenderAiResults(_aiResults);
        if (_checkResult != null) ShowFindings(_checkResult);
        BuildThemeCards();
        UpdateSettingsUi();
        InvalidateAll(this);
    }

    /// <summary>Was nicht über Ressourcen läuft: Startseiten-Hintergrund, Leuchten des Titels, Diagrammfarben.</summary>
    void ApplyThemeExtras()
    {
        var t = Theme.Current ?? Theme.Nebel;
        bool space = t.Backdrop == Backdrop.Space;
        HomeSpace.Visibility = space ? Visibility.Visible : Visibility.Collapsed;
        HomeAlt.Visibility = space ? Visibility.Collapsed : Visibility.Visible;
        HomeTitleGlow.Color = t.Accent;
        HomeTitleGlow.Opacity = t.Light ? 0 : t.Backdrop == Backdrop.Ulam ? 0.9 : 0.6;
        HomeTitleGlow.BlurRadius = t.Backdrop == Backdrop.Ulam ? 18 : 34;
        HomeTitle.Text = t.Backdrop switch { Backdrop.Ulam => "PRIMSIEB_", Backdrop.Astrolabe => "PrimSieb", Backdrop.Paper => "PrimSieb.", Backdrop.Type => "PrimSieb®", _ => "PRIMSIEB" };
        HomeTitle.FontSize = t.Backdrop == Backdrop.Type ? 92 : 76;
        HomeTitle.Margin = new Thickness(t.Backdrop == Backdrop.Type ? -4 : 0, 0, 0, t.Backdrop == Backdrop.Type ? -6 : 0);
        foreach (var c in new[] { PrimeChart, AiChart, BhTempChart, BhPowerChart }) c.LineColor = c == AiChart ? t.Ai : t.Accent;
    }

    /// <summary>Alle selbstgezeichneten Elemente neu zeichnen lassen (auch auf gerade unsichtbaren Seiten).</summary>
    static void InvalidateAll(DependencyObject root)
    {
        if (root is FrameworkElement fe && fe.GetType().Namespace?.StartsWith("PrimSieb") == true) fe.InvalidateVisual();
        foreach (var child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject d) InvalidateAll(d);
    }

    // ------------------------------------------------------------------------------------------- Vorschaukarten
    void BuildThemeCards()
    {
        if (ThemeCards == null) return;
        ThemeCards.Children.Clear();
        foreach (var t in Theme.All) ThemeCards.Children.Add(ThemeCard(t));
    }

    /// <summary>Karte mit einer kleinen Nachbildung der Oberfläche – in den Farben, Schriften und Rundungen des Designs selbst.</summary>
    Border ThemeCard(Theme t)
    {
        bool sel = Theme.Current == t;
        Brush Bk(Color c) => Theme.Brush(c);
        var mini = new Canvas { Width = 248, Height = 140, ClipToBounds = true, Background = Bk(t.Bg) };
        // Seitenleiste mit Einträgen
        mini.Children.Add(Place(new Border { Width = 58, Height = 140, Background = Bk(t.Side), BorderBrush = Bk(t.Stroke), BorderThickness = new Thickness(0, 0, 1, 0) }, 0, 0));
        mini.Children.Add(Place(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(t.RadiusSmall), Background = new LinearGradientBrush(t.Accent, t.Accent2, 45) }, 8, 8));
        for (int i = 0; i < 6; i++)
        {
            bool on = i == 1;
            if (on) mini.Children.Add(Place(new Border { Width = 50, Height = 12, CornerRadius = new CornerRadius(t.RadiusSmall), Background = Bk(t.Selected) }, 4, 30 + i * 16));
            mini.Children.Add(Place(new Border { Width = on ? 30 : 26, Height = 3, CornerRadius = new CornerRadius(1.5), Background = Bk(on ? t.Text : t.Muted) }, 10, 34.5 + i * 16));
        }
        // Kopfzeile + Akzentknopf
        mini.Children.Add(Place(new TextBlock { Text = "Primzahlen", FontSize = 11, FontFamily = new FontFamily(t.DisplayFont), FontWeight = t.DisplayWeight, Foreground = Bk(t.Text) }, 68, 8));
        mini.Children.Add(Place(new Border { Width = 34, Height = 14, CornerRadius = new CornerRadius(t.RadiusSmall), Background = new LinearGradientBrush(t.Accent, t.Accent2, 45) }, 204, 9));
        // Kennzahl-Karte mit Verlauf
        var hero = new Border
        {
            Width = 172, Height = 40, CornerRadius = new CornerRadius(t.Radius * 0.6), BorderBrush = Bk(t.Stroke), BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush(new GradientStopCollection { new(Theme.Mix(t.Card, t.Accent, t.Light ? 0.1 : 0.22), 0), new(t.Card, 0.72) }, 0),
            Child = new StackPanel
            {
                Margin = new Thickness(7, 4, 0, 0),
                Children =
                {
                    new TextBlock { Text = Loc.T("PUNKTE"), FontSize = 6.5, FontWeight = FontWeights.SemiBold, Foreground = Bk(t.Accent) },
                    new TextBlock { Text = "8.412", FontSize = 17, FontFamily = new FontFamily(t.NumFont), FontWeight = t.NumWeight, Foreground = Bk(t.Text), Margin = new Thickness(0, -1, 0, 0) },
                },
            },
        };
        mini.Children.Add(Place(hero, 68, 28));
        // drei Kacheln
        for (int i = 0; i < 3; i++)
            mini.Children.Add(Place(new Border { Width = 54, Height = 22, CornerRadius = new CornerRadius(t.Radius * 0.5), Background = Bk(t.Card), BorderBrush = Bk(t.Stroke), BorderThickness = new Thickness(1),
                Child = new Border { Width = 26, Height = 3, Margin = new Thickness(6, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Background = Bk(new[] { t.Cpu, t.Ai, t.Good }[i]) } }, 68 + i * 59, 74));
        // Diagramm
        var chart = new Border { Width = 172, Height = 36, CornerRadius = new CornerRadius(t.Radius * 0.5), Background = Bk(t.Card), BorderBrush = Bk(t.Stroke), BorderThickness = new Thickness(1) };
        mini.Children.Add(Place(chart, 68, 100));
        var pts = new PointCollection();
        for (int i = 0; i <= 30; i++) pts.Add(new Point(72 + i * 5.4, 128 - 14 * (0.5 + 0.5 * Math.Sin(i * 0.45) * Math.Exp(-i * 0.02)) - i * 0.25));
        mini.Children.Add(new System.Windows.Shapes.Polyline { Points = pts, Stroke = Bk(t.Accent), StrokeThickness = 1.6 });
        // rechte Spalte: Hinweis auf den Startseiten-Hintergrund
        mini.Children.Add(Place(new TextBlock
        {
            Text = t.Backdrop switch { Backdrop.Astrolabe => "", Backdrop.Ulam => "", Backdrop.Paper => "", _ => "" },
            FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, Foreground = Bk(t.Accent),
        }, 225, 112));

        var name = new TextBlock { Text = t.Name, FontSize = 17, FontFamily = new FontFamily(t.DisplayFont), FontWeight = t.DisplayWeight, Margin = new Thickness(0, 12, 0, 4) };
        name.Res(TextBlock.ForegroundProperty, "Text");
        var desc = new TextBlock { Text = Loc.T(t.Description), FontSize = 12, TextWrapping = TextWrapping.Wrap, Height = 50 };
        desc.Res(TextBlock.ForegroundProperty, "Sub");
        var state = new TextBlock { Text = Loc.T(sel ? "✓ Aktiv" : "Auswählen"), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        state.Res(TextBlock.ForegroundProperty, sel ? "Good" : "Accent");
        var frame = new Border { CornerRadius = new CornerRadius(Math.Max(2, t.Radius * 0.6)), ClipToBounds = true, Child = mini, BorderBrush = Bk(t.Stroke), BorderThickness = new Thickness(1) };
        var card = new Border
        {
            Width = 282, Margin = new Thickness(0, 0, 14, 14), Padding = new Thickness(16), Cursor = Cursors.Hand,
            Child = new StackPanel { Children = { frame, name, desc, state } },
            BorderThickness = new Thickness(sel ? 2 : 1),
        };
        card.Res(Border.BackgroundProperty, "Card");
        card.Res(Border.CornerRadiusProperty, "Rad");
        card.Res(Border.BorderBrushProperty, sel ? "Accent" : "Stroke");
        card.MouseEnter += (_, _) => { if (!sel) card.Res(Border.BorderBrushProperty, "Sub"); };
        card.MouseLeave += (_, _) => { if (!sel) card.Res(Border.BorderBrushProperty, "Stroke"); };
        card.MouseLeftButtonUp += (_, e) => SetThemeAnimated(t, e.GetPosition((IInputElement)Content));
        return card;
    }

    static UIElement Place(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); return e; }

    // ------------------------------------------------------------------------------------------- Seiten-Labels
    /// <summary>
    /// Über jeden Seitentitel ein kleines, nummeriertes Label in Monospace („01 — BENCHMARK“) – Nummern in der
    /// Reihenfolge der Navigation. Gibt den Seiten eine ruhige, redaktionelle Ordnung.
    /// </summary>
    void InitEyebrows()
    {
        var map = new (FrameworkElement page, string title, string label)[]
        {
            (PagePrime, "Primzahlen", "01 — BENCHMARK"), (PageAi, "KI-Leistung", "02 — BENCHMARK"), (PageRam, "Arbeitsspeicher", "03 — BENCHMARK"),
            (PageDisk, "Datenträger", "04 — BENCHMARK"), (PageMath, "Mathe-Labor", "05 — BENCHMARK"), (PageBh, "Singularität", "06 — SIMULATION"),
            (PageStar, "Sternenleben", "07 — SIMULATION"), (PageSolar, "Sonnensystem", "08 — SIMULATION"), (PageCheck, "Systemcheck", "09 — WERKZEUG"), (PageBoard, "Bestenliste", "10 — WERKZEUG"),
            (PageTest, "Zahl prüfen", "11 — WERKZEUG"), (PageSettings, "Einstellungen", "00 — SYSTEM"),
        };
        foreach (var (page, title, label) in map)
        {
            var h1 = FindTitle(page, title);
            if (h1 == null) continue;
            // Titel steht entweder in einer waagrechten Zeile (mit ?-Knopf) oder direkt im Kopf-Stapel
            FrameworkElement row = h1.Parent is StackPanel { Orientation: Orientation.Horizontal } r ? r : h1;
            if (row.Parent is not Panel host) continue;
            var eb = new TextBlock { Text = label, Style = (Style)FindResource("Eyebrow") };
            host.Children.Insert(host.Children.IndexOf(row), eb);
            // Titel in eine Maske legen: beim Seitenwechsel steigt er von unten herein
            if (h1.Parent is Panel tp)
            {
                int ix = tp.Children.IndexOf(h1);
                tp.Children.RemoveAt(ix);
                var mask = new Border { ClipToBounds = true, Tag = "titlemask", Child = h1, VerticalAlignment = h1.VerticalAlignment };
                tp.Children.Insert(ix, mask);
            }
        }
    }

    static TextBlock FindTitle(DependencyObject root, string title)
    {
        if (root is TextBlock tb && tb.Text == title && tb.FontSize >= 24) return tb;
        foreach (var c in LogicalTreeHelper.GetChildren(root))
            if (c is DependencyObject d && FindTitle(d, title) is { } f) return f;
        return null;
    }
}
