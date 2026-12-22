using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PrimSieb.Ui;

/// <summary>
/// Leisten und Seitenspalten, die man breiter/schmaler ziehen und ganz einklappen kann. Die Größen werden in
/// layout.json (neben der Konfiguration) gemerkt und beim nächsten Start wiederhergestellt.
/// </summary>
public static class Panels
{
    static readonly string FilePath = Path.Combine(Path.GetDirectoryName(Core.AppConfig.ConfigPath)!, "layout.json");
    static Dictionary<string, double> _store;

    static Dictionary<string, double> Store
    {
        get
        {
            if (_store != null) return _store;
            try { _store = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(FilePath)) : null; } catch { }
            return _store ??= new();
        }
    }

    public static double Get(string key, double def) => Store.TryGetValue(key, out var v) ? v : def;

    public static void Set(string key, double v)
    {
        Store[key] = v;
        if (Core.AppConfig.ReadOnly) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, JsonSerializer.Serialize(Store)); } catch { }
    }

    /// <summary>Runder Knopf mit Symbol (Segoe Fluent Icons).</summary>
    public static Button IconButton(string glyph, string tip)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 10, Foreground = (Brush)Application.Current.FindResource("Sub") },
            Width = 22, Height = 22, Cursor = Cursors.Hand, ToolTip = Loc.T(tip), Focusable = false,
        };
        b.Template = new ControlTemplate(typeof(Button))
        {
            VisualTree = Factory(),
        };
        static FrameworkElementFactory Factory()
        {
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            bd.SetValue(Border.BackgroundProperty, Application.Current.FindResource("Card2"));
            bd.SetValue(Border.BorderBrushProperty, Application.Current.FindResource("Stroke"));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            return bd;
        }
        return b;
    }

    static void SetGlyph(Button b, string g) => ((TextBlock)b.Content).Text = g;

    /// <summary>
    /// Griff zum Ziehen: GridSplitter mit eigener Vorlage – durchgehend durchsichtige, aber anklickbare Fläche und eine
    /// dünne Linie, die beim Darüberfahren aufleuchtet. (Die Vorlage steht fest, damit der Griff auch auf Seiten
    /// funktioniert, die beim Start noch unsichtbar sind.)
    /// </summary>
    public static GridSplitter Splitter(bool vertical)
    {
        var root = new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var line = new FrameworkElementFactory(typeof(Border), "L");
        line.SetValue(Border.BackgroundProperty, Application.Current.FindResource("Accent"));
        line.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        line.SetValue(UIElement.OpacityProperty, 0.0);
        if (vertical) { line.SetValue(FrameworkElement.WidthProperty, 3.0); line.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 10, 0, 10)); }
        else { line.SetValue(FrameworkElement.HeightProperty, 3.0); line.SetValue(FrameworkElement.MarginProperty, new Thickness(30, 0, 30, 0)); }
        root.AppendChild(line);
        var tpl = new ControlTemplate(typeof(GridSplitter)) { VisualTree = root };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.8, "L"));
        tpl.Triggers.Add(hover);
        var drag = new Trigger { Property = Thumb.IsDraggingProperty, Value = true };
        drag.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "L"));
        tpl.Triggers.Add(drag);
        return new GridSplitter
        {
            Template = tpl, Background = Brushes.Transparent, ShowsPreview = false, Focusable = false,
            Cursor = vertical ? Cursors.SizeWE : Cursors.SizeNS,
            ResizeDirection = vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows,
        };
    }

    /// <summary>
    /// Einstellungsspalte einer Seite (Spalten: [Karte][Abstand][Inhalt]) ziehbar und einklappbar machen.
    /// </summary>
    public static void SettingsColumn(FrameworkElement card, string key)
    {
        if (card.Parent is not Grid g || g.ColumnDefinitions.Count < 3) return;
        var col = g.ColumnDefinitions[0];
        double def = col.Width.Value;
        col.MinWidth = 0; col.MaxWidth = 640;
        double width = Math.Clamp(Get(key + ".w", def), 220, 640);
        bool hidden = Get(key + ".hidden", 0) > 0;
        var sp = Splitter(true);
        sp.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
        Grid.SetColumn(sp, 1);
        sp.HorizontalAlignment = HorizontalAlignment.Stretch;
        g.Children.Add(sp);
        var btn = IconButton("", "Einstellungen ein-/ausklappen");
        btn.HorizontalAlignment = HorizontalAlignment.Center; btn.VerticalAlignment = VerticalAlignment.Top; btn.Margin = new Thickness(-2, 2, -2, 0);
        Grid.SetColumn(btn, 1);
        g.Children.Add(btn);
        void Apply()
        {
            card.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            col.Width = new GridLength(hidden ? 0 : width);
            sp.IsEnabled = !hidden;
            SetGlyph(btn, hidden ? "" : "");                  // ChevronRight / ChevronLeft
        }
        sp.DragCompleted += (_, _) =>
        {
            g.UpdateLayout();                                          // erst neu anordnen, sonst stimmt die Breite noch nicht
            width = col.ActualWidth;
            if (width < 160) { hidden = true; width = def; Set(key + ".hidden", 1); }
            Set(key + ".w", width);
            Apply();
        };
        btn.Click += (_, _) => { hidden = !hidden; Set(key + ".hidden", hidden ? 1 : 0); Apply(); };
        Apply();
    }

    /// <summary>Untere Leiste (letzte Zeile eines Grids mit Zeilen [*][Leiste]) in der Höhe ziehbar und einklappbar machen.</summary>
    public static void BottomRow(FrameworkElement strip, string key, double def)
    {
        if (strip.Parent is not Grid g || g.RowDefinitions.Count < 2) return;
        int r = Grid.GetRow(strip);
        var row = g.RowDefinitions[r];
        strip.Height = double.NaN;
        var m = strip.Margin; strip.Margin = new Thickness(m.Left, 14, m.Right, m.Bottom);
        double height = Math.Clamp(Get(key + ".h", def), 90, 420);
        bool hidden = Get(key + ".hidden", 0) > 0;
        var sp = Splitter(false);
        sp.ResizeBehavior = GridResizeBehavior.PreviousAndCurrent;
        sp.VerticalAlignment = VerticalAlignment.Top; sp.HorizontalAlignment = HorizontalAlignment.Stretch; sp.Height = 12;
        Grid.SetRow(sp, r);
        g.Children.Add(sp);
        var btn = IconButton("", "Leiste ein-/ausklappen");
        btn.HorizontalAlignment = HorizontalAlignment.Right; btn.VerticalAlignment = VerticalAlignment.Top; btn.Margin = new Thickness(0, -6, 6, 0);
        Grid.SetRow(btn, r);
        Panel.SetZIndex(btn, 10);
        g.Children.Add(btn);
        void Apply()
        {
            strip.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            row.Height = new GridLength(hidden ? 16 : height);
            sp.IsEnabled = !hidden;
            SetGlyph(btn, hidden ? "" : "");                  // ChevronUp / ChevronDown
        }
        sp.DragCompleted += (_, _) =>
        {
            g.UpdateLayout();
            height = row.ActualHeight;
            if (height < 70) { hidden = true; height = def; Set(key + ".hidden", 1); }
            Set(key + ".h", height);
            Apply();
        };
        btn.Click += (_, _) => { hidden = !hidden; Set(key + ".hidden", hidden ? 1 : 0); Apply(); };
        Apply();
    }
}
