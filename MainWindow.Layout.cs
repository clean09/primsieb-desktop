using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PrimSieb.Ui;

namespace PrimSieb;

/// <summary>
/// Anpassbare Oberfläche: Navigationsleiste (breiter/schmaler ziehen, auf Symbole einklappen), Sensorleiste
/// (ausblenden), Einstellungsspalten und Diagrammleiste (ziehen und einklappen). Alles wird in layout.json gemerkt.
/// </summary>
public partial class MainWindow
{
    const double SideFull = 236, SideIcons = 72;
    Button _telShow;
    readonly Dictionary<RadioButton, object> _navText = new();

    void InitLayout()
    {
        var sysHook = new FrameHook(() => VisSys.Tick());
        VisSys.IsVisibleChanged += (_, _) => sysHook.On = VisSys.IsVisible;     // Systemplan: Lüfter und Datenfluss flüssig animieren
        Panels.SettingsColumn(BhSettingsCard, "bh.settings");
        Panels.SettingsColumn(RamSettingsCard, "ram.settings");
        Panels.BottomRow(BhCharts, "bh.charts", 160);
        // Systemcheck: Grenze zwischen Systemplan und Befunden verschieben
        var csp = Panels.Splitter(true);
        csp.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
        csp.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(csp, 1);
        CheckBody.Children.Add(csp);

        // Navigationsleiste: Knopf zum Einklappen + Griff am rechten Rand
        var icon = Panels.IconButton("", "Navigation ein-/ausklappen");
        BtnSide.Template = icon.Template; BtnSide.Content = icon.Content; BtnSide.Width = icon.Width; BtnSide.Height = icon.Height;
        BtnSide.Cursor = Cursors.Hand; BtnSide.ToolTip = icon.ToolTip; BtnSide.Focusable = false;
        var grip = Panels.Splitter(true);
        grip.Width = 6; grip.HorizontalAlignment = HorizontalAlignment.Right; grip.VerticalAlignment = VerticalAlignment.Stretch;
        grip.ResizeBehavior = GridResizeBehavior.CurrentAndNext;
        Grid.SetColumn(grip, 0);
        Panel.SetZIndex(grip, 20);
        ((Grid)SideBar.Parent).Children.Add(grip);
        SideCol.MinWidth = SideIcons; SideCol.MaxWidth = 360;
        grip.DragCompleted += (_, _) =>
        {
            ((Grid)SideBar.Parent).UpdateLayout();
            double wdt = SideCol.ActualWidth < 150 ? SideIcons : SideCol.ActualWidth;
            SideCol.Width = new GridLength(wdt);
            Panels.Set("side.w", wdt);
            SideApply();
        };
        SideCol.Width = new GridLength(Math.Clamp(Panels.Get("side.w", SideFull), SideIcons, 360));
        SideBar.SizeChanged += (_, _) => SideApply();
        foreach (var rb in FindNav()) rb.ToolTip ??= rb.Content;            // eingeklappt: Name als Tooltip
        SideApply();

        // Sensorleiste: ausblenden, dann ein kleiner Knopf oben rechts zum Wiederholen
        var th = Panels.IconButton("", "Sensorleiste ausblenden");
        BtnTelHide.Template = th.Template; BtnTelHide.Content = th.Content; BtnTelHide.Width = th.Width; BtnTelHide.Height = th.Height;
        BtnTelHide.Cursor = Cursors.Hand; BtnTelHide.ToolTip = th.ToolTip; BtnTelHide.Focusable = false;
        ((TextBlock)BtnTelHide.Content).Text = "";                   // Pfeil hoch
        _telShow = Panels.IconButton("", "Sensorleiste einblenden");
        ((TextBlock)_telShow.Content).Text = "";                     // Pfeil runter
        _telShow.HorizontalAlignment = HorizontalAlignment.Right; _telShow.VerticalAlignment = VerticalAlignment.Top; _telShow.Margin = new Thickness(0, 6, 10, 0);
        _telShow.Click += TelToggle_Click;
        var pages = (Grid)TelBar.Parent;
        Grid.SetRow(_telShow, 1);
        Panel.SetZIndex(_telShow, 30);
        pages.Children.Add(_telShow);
        TelApply(Panels.Get("tel.hidden", 0) > 0);
    }

    IEnumerable<RadioButton> FindNav() => NavStack.Children.OfType<RadioButton>().Append(NavSettings);

    void SideApply()
    {
        bool icons = SideCol.ActualWidth > 0 ? SideCol.ActualWidth < 150 : SideCol.Width.Value < 150;
        LogoText.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
        SideFooter.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
        SideFooterInner.Margin = icons ? new Thickness(24, 0, 0, 0) : new Thickness(20, 0, 16, 0);
        SideRule.Margin = icons ? new Thickness(16, 10, 16, 12) : new Thickness(20, 10, 16, 12);
        if (BtnSide.Content is TextBlock t) t.Text = icons ? "" : "";
        // Gruppen-Überschriften nur bei voller Breite
        foreach (var g in NavStack.Children.OfType<TextBlock>()) g.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
        // eingeklappt: Beschriftung weg (sonst schauen abgeschnittene Buchstaben heraus), Name bleibt als Tooltip
        foreach (var rb in FindNav())
        {
            if (rb.Tag is string glyph && !_navText.ContainsKey(rb)) _navText[rb] = rb.Content;
            rb.Content = icons ? null : _navText.TryGetValue(rb, out var c) ? c : rb.Content;
        }
    }

    void SideToggle_Click(object sender, RoutedEventArgs e)
    {
        bool icons = SideCol.ActualWidth < 150;
        double wdt = icons ? Math.Max(SideFull, Panels.Get("side.full", SideFull)) : SideIcons;
        if (!icons) Panels.Set("side.full", SideCol.ActualWidth);
        SideCol.Width = new GridLength(wdt);
        Panels.Set("side.w", wdt);
        SideApply();
    }

    void TelToggle_Click(object sender, RoutedEventArgs e)
    {
        bool hide = TelBar.Visibility == Visibility.Visible;
        Panels.Set("tel.hidden", hide ? 1 : 0);
        TelApply(hide);
    }

    void TelApply(bool hidden)
    {
        TelBar.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        if (_telShow != null) _telShow.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
    }
}
