using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PrimSieb.Ui;

/// <summary>
/// Zeigt ein vorhandenes Element (z. B. die Singularität oder die N-Körper-Ansicht) randlos im Vollbild.
/// Das Element – und optional das Einstellungs-Menü – wird dafür vorübergehend umgehängt und beim Schließen
/// (Esc / F11) an seinen Platz zurückgesetzt. Tab oder „Menü“ blendet die Einstellungen links ein und aus.
/// </summary>
public sealed class FullscreenHost : Window
{
    readonly Action<KeyEventArgs> _keys;
    readonly Grid _root = new() { Background = Brushes.Black };
    readonly List<Action> _restore = new();
    readonly Border _menuBox;

    FullscreenHost(FrameworkElement el, Window owner, Action<KeyEventArgs> keys, FrameworkElement menu, IEnumerable<FrameworkElement> tools)
    {
        _keys = keys;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Black;
        ShowInTaskbar = false;
        _root.Children.Add(Detach(el));
        // Werkzeugleiste oben rechts
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 12, 0) };
        if (menu != null)
        {
            var mb = MakeButton("", "Menü  (Tab)", () => ToggleMenu());
            bar.Children.Add(mb);
        }
        foreach (var t in tools ?? Array.Empty<FrameworkElement>()) { t.Margin = new Thickness(8, 0, 0, 0); bar.Children.Add(t); }
        bar.Children.Add(MakeButton("", "Beenden  (Esc)", Close, 8));
        _root.Children.Add(bar);
        if (menu != null)
        {
            _menuBox = new Border
            {
                Width = 330, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(12, 56, 0, 12),
                Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x16, 0x18, 0x1D)), CornerRadius = new CornerRadius(10),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
                Child = Detach(menu), Visibility = Visibility.Collapsed,
            };
            _root.Children.Add(_menuBox);
        }
        Content = _root;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.F11) { Close(); e.Handled = true; return; }
            if (e.Key == Key.Tab && _menuBox != null && !(Keyboard.FocusedElement is TextBox)) { ToggleMenu(); e.Handled = true; return; }
            _keys?.Invoke(e);
        };
        Closed += (_, _) => { for (int i = _restore.Count - 1; i >= 0; i--) _restore[i](); };
        Loaded += (_, _) => { WindowState = WindowState.Maximized; Activate(); el.Focus(); };
    }

    void ToggleMenu() => _menuBox.Visibility = _menuBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Element aus seinem bisherigen Platz lösen und das Zurücksetzen merken.</summary>
    FrameworkElement Detach(FrameworkElement el)
    {
        switch (el.Parent)
        {
            case Panel p:
                int idx = p.Children.IndexOf(el);
                p.Children.Remove(el);
                _restore.Add(() => { (el.Parent as Panel)?.Children.Remove(el); if (el.Parent is Decorator dd) dd.Child = null; p.Children.Insert(Math.Min(idx, p.Children.Count), el); });
                break;
            case Decorator d:
                d.Child = null;
                _restore.Add(() => { (el.Parent as Panel)?.Children.Remove(el); if (el.Parent is Decorator d2) d2.Child = null; d.Child = el; });
                break;
        }
        return el;
    }

    public static Button MakeButton(string glyph, string text, Action click, double left = 0)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null) sp.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button
        {
            Content = sp, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(left, 0, 0, 0), Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x22, 0x25, 0x2C)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)),
            Cursor = Cursors.Hand, Focusable = false,
        };
        b.Click += (_, _) => click();
        return b;
    }

    public static FullscreenHost Show(FrameworkElement el, Window owner, Action<KeyEventArgs> keys = null,
                                      FrameworkElement menu = null, IEnumerable<FrameworkElement> tools = null)
    {
        var w = new FullscreenHost(el, owner, keys, menu, tools);
        w.Show();
        return w;
    }
}
