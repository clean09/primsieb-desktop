using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using PrimSieb.Core;
using PrimSieb.Ui;

namespace PrimSieb;

/// <summary>
/// Startseite: Kamerafahrt durchs All im Hintergrund (<see cref="SpaceFlight"/>, steht still, sobald ein Test läuft),
/// darüber drei Reiter – Benchmarks, Simulationen, System &amp; Ergebnisse – mit großen Glas-Karten, die direkt an die
/// richtige Stelle springen (z. B. Singularität mit der Szene „Riesenstern“).
/// </summary>
public partial class MainWindow
{
    void InitHome()
    {
        SpaceFlight.MayRender = () => Dispatcher.Invoke(() => !Busy);
        StateChanged += (_, _) => HomeSpace.Paused = Busy;
        HomeMachine.Text = $"{HardwareInfo.CpuName} · {HardwareInfo.Threads} Threads"
                         + (_clDevs.FirstOrDefault(d => d.IsGpu) is { } g ? $" · {g.Name}" : "");
        BuildHomeCards();
    }

    void HomeTab_Changed(object sender, RoutedEventArgs e)
    {
        if (HomePaneBench == null) return;
        HomePaneBench.Visibility = HomeTabBench.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HomePaneSim.Visibility = HomeTabSim.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HomePaneSys.Visibility = HomeTabSys.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        // Karten des neuen Reiters fliegen gestaffelt herein
        var pane = HomeTabBench.IsChecked == true ? HomePaneBench : HomeTabSim.IsChecked == true ? HomePaneSim : HomePaneSys;
        if (IsLoaded)
            Dispatcher.BeginInvoke(() => Motion.Stagger(Motion.FindAll<Border>(pane, b => b.Tag as string == "card" || b.Style == (Style)FindResource("GlassBox") || b.Style == (Style)FindResource("Tile")).Cast<UIElement>().Take(16)),
                System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Animation nur auf der sichtbaren Startseite und nie während eines Tests (vom Oberflächen-Takt aufgerufen).</summary>
    void HomeTick(bool busy)
    {
        if (HomeSpace.Paused != busy) HomeSpace.Paused = busy;
        if (HomeAlt.Paused != busy) HomeAlt.Paused = busy;
    }

    int _homeCardNo;

    void BuildHomeCards()
    {
        if (HomeBenchCards == null) return;
        string best = HomeBestPrime.Text is { Length: > 1 } bp ? Loc.T($"Bestwert: {bp}") : Loc.T("Noch kein Ergebnis");
        string bestAi = HomeBestAi.Text is { Length: > 1 } ba ? Loc.T($"Bestwert: {ba}") : Loc.T("Noch kein Ergebnis");
        HomeBenchCards.Children.Clear();
        _homeCardNo = 0;
        HomeBenchCards.Children.Add(HomeCard("\uE9D9", "#FF2F9BFF", "Primzahl-Benchmark",
            "Zählt Primzahlen mit einem segmentierten Sieb auf CPU, GPU oder beiden – der klassische Vergleich.", best,
            () => { NavPrime.IsChecked = true; ModeBench.IsChecked = true; }));
        HomeBenchCards.Children.Add(HomeCard("\uE945", "#FFB07CFF", "KI-Leistung",
            "Matrix-Durchsatz der KI-Einheiten (XMX, Tensor Cores) über DirectML und Bildgenerierung.", bestAi,
            () => NavAi.IsChecked = true));
        HomeBenchCards.Children.Add(HomeCard("\uE7F4", "#FFFF9B3D", "GPU-Raytracing-Test",
            "75 s Vollbild-Kamerafahrt um ein Schwarzes Loch: gekrümmte Lichtstrahlen, neuronales Hochskalieren. Punkte = Ø Bilder/s.", null,
            () => { NavBh.IsChecked = true; BhSceneHole.IsChecked = true; }));
        HomeBenchCards.Children.Add(HomeCard("\uEDA2", "#FF3DD6C4", "Datenträger",
            "Lesen und Schreiben – sequentiell, zufällig, mit echter Anbindung (PCIe-Lanes) jedes Laufwerks.", null,
            () => NavDisk.IsChecked = true));
        HomeBenchCards.Children.Add(HomeCard("\uE964", "#FF34C77B", "Arbeitsspeicher",
            "Bandbreite, Latenz und Stabilität des RAM, mit Aufbau der Module und Last je Thread.", null,
            () => NavRam.IsChecked = true));
        HomeBenchCards.Children.Add(HomeCard("\uE9F5", "#FFFFD54A", "Mathe-Labor",
            "π, Fibonacci, N-Körper und Collatz als Rechen-Benchmarks mit Live-Visualisierung.", null,
            () => NavMath.IsChecked = true));

        HomeSimCards.Children.Clear();
        _homeCardNo = 0;
        HomeSimCards.Children.Add(HomeCard("\uEA3A", "#FFFF9B3D", "Schwarzes Loch",
            "Gekrümmte Raumzeit in Echtzeit: Akkretionsscheibe als Gasströmung, Jets aus eingefallener Materie, Kerr-Rotation.", null,
            () => { NavBh.IsChecked = true; BhSceneHole.IsChecked = true; }));
        HomeSimCards.Children.Add(HomeCard("\uE706", "#FFFF5A52", "Sternfresser",
            "Ein Überriese aus 270 000 Gas-Teilchen wird über L1 angezapft, zerrissen und spaghettifiziert.", null,
            () => { NavBh.IsChecked = true; BhSceneGiant.IsChecked = true; }));
        HomeSimCards.Children.Add(HomeCard("", "#FFFFC857", "Sternenleben",
            "Das ganze Leben eines Sterns – von der Gaswolke über Fusion bis zu weißem Zwerg, Supernova oder Schwarzem Loch. Masse, Metallizität und Rotation frei wählbar.", null,
            () => NavStar.IsChecked = true));
        HomeSimCards.Children.Add(HomeCard("\uE909", "#FF7FD4FF", "Sonnensystem",
            "Alle Planeten, Monde, Asteroiden und Kometen in echtem Maßstab auf echten Bahnen – mit Finsternissen, Saturnringen und Zeitraffer. Reise mit Lichtgeschwindigkeit.", null,
            () => NavSolar.IsChecked = true));
        HomeSimCards.Children.Add(HomeCard("\uE701", "#FF6FB6FF", "Pulsar Lich",
            "PSR B1257+12 mit Magnetosphäre, Strahlkegeln, Pulsarwind und seinen drei Planeten.", null,
            () => { NavBh.IsChecked = true; BhScenePulsar.IsChecked = true; }));
        HomeSimCards.Children.Add(HomeCard("\uE909", "#FFFFD54A", "Galaxien-Kollision",
            "N-Körper-Simulation: Zehntausende Sterne verschmelzen zu einer neuen Galaxie.", null,
            () => { NavMath.IsChecked = true; MtNBody.IsChecked = true; }));
        HomeSimCards.Children.Add(HomeCard("\uE80A", "#FF8C7CFF", "Gravitationsgitter",
            "Das „Gummituch“ der Raumzeit: zeigt, wie stark jede Masse den Raum krümmt.", null,
            () => { NavBh.IsChecked = true; if (CkBhGrid != null) { CkBhGrid.IsChecked = true; BhSetting_Changed(CkBhGrid, null); } }));
    }

    /// <summary>Große Glas-Karte: Symbol im leuchtenden Kreis, Titel, Beschreibung, optional Bestwert; Klick führt hin.
    /// Farben und Rundungen kommen aus dem Design (die Kategoriefarbe wird mit <see cref="Theme.Map"/> übertragen).</summary>
    Border HomeCard(string glyph, string color, string title, string text, string sub, Action open)
    {
        var th = Theme.Current ?? Theme.Nebel;
        var accent = Theme.Map((Color)ColorConverter.ConvertFromString(color));
        var acc = new SolidColorBrush(accent);
        bool round = th.Radius >= 8;
        var icon = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(round ? 23 : th.RadiusSmall + 2), HorizontalAlignment = HorizontalAlignment.Left,
            Background = new RadialGradientBrush(Theme.A(accent, (byte)(th.Light ? 60 : 150)), Theme.A(accent, (byte)(th.Light ? 18 : 30))),
            BorderBrush = new SolidColorBrush(Theme.A(accent, 140)), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 20, Foreground = th.Light ? acc : Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            Effect = th.Light ? null : new DropShadowEffect { Color = accent, BlurRadius = 22, ShadowDepth = 0, Opacity = th.Backdrop == Backdrop.Ulam ? 0.9 : 0.7 },
        };
        var sp = new StackPanel();
        // Kopfzeile: Symbol links, laufende Nummer rechts (wie die Kapitel im Register)
        var no = new TextBlock { Text = (++_homeCardNo).ToString("00"), FontSize = 11, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) }
            .Res(TextBlock.FontFamilyProperty, "MonoFont").Res(TextBlock.ForegroundProperty, "Muted");
        var top = new DockPanel();
        DockPanel.SetDock(no, Dock.Right);
        top.Children.Add(no); top.Children.Add(icon);
        sp.Children.Add(top);
        sp.Children.Add(new TextBlock { Text = Loc.T(title), FontSize = 19, Margin = new Thickness(0, 14, 0, 6) }
            .Res(TextBlock.ForegroundProperty, "Text").Res(TextBlock.FontFamilyProperty, "DisplayFont").Res(TextBlock.FontWeightProperty, "DisplayWeight"));
        sp.Children.Add(new TextBlock { Text = Loc.T(text), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 18, Height = 56 }.Res(TextBlock.ForegroundProperty, "Sub"));
        var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        var go = new TextBlock { Text = Loc.T("Öffnen") + "  →", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = acc };
        DockPanel.SetDock(go, Dock.Right);
        foot.Children.Add(go);
        if (sub != null) foot.Children.Add(new TextBlock { Text = sub, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 }.Res(TextBlock.ForegroundProperty, "Muted"));
        sp.Children.Add(foot);
        var card = new Border
        {
            Width = 296, Margin = new Thickness(0, 0, 16, 16), Padding = new Thickness(22, 20, 22, 18), CornerRadius = new CornerRadius(th.RadiusLarge),
            BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = sp, RenderTransform = new TranslateTransform(),
        };
        card.Res(Border.BackgroundProperty, "Glass").Res(Border.BorderBrushProperty, "GlassStroke");
        card.Tag = "card";
        Motion.Spotlight(card, () => accent);
        card.MouseEnter += (_, _) =>
        {
            card.BorderBrush = new SolidColorBrush(Theme.A(accent, 0xC0));
            card.Background = new LinearGradientBrush(Theme.A(Theme.Mix(th.Card, accent, th.Light ? 0.08 : 0.16), th.Glass.A), th.Glass, 45);
            ((TranslateTransform)card.RenderTransform).Y = -3;
            card.Effect = th.Light ? new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 3, Opacity = 0.12 }
                                   : new DropShadowEffect { Color = accent, BlurRadius = 30, ShadowDepth = 0, Opacity = 0.35 };
        };
        card.MouseLeave += (_, _) =>
        {
            card.Res(Border.BackgroundProperty, "Glass").Res(Border.BorderBrushProperty, "GlassStroke");
            ((TranslateTransform)card.RenderTransform).Y = 0;
            card.Effect = null;
        };
        card.MouseLeftButtonUp += (_, _) => open();
        return card;
    }
}
