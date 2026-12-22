using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PrimSieb.Ui;

/// <summary>
/// Bewegung der Oberfläche – angelehnt an preisgekrönte Webseiten (EDOLUS u. a.): Seitenwechsel als kurze Kamerafahrt
/// in Navigationsrichtung, Titel steigen aus einer Maske auf, Labels „entschlüsseln“ sich, Karten fliegen gestaffelt ein,
/// Scrollen gleitet nach und blendet Inhalte beim Hereinkommen ein, Karten folgen der Maus mit einem Lichtkegel.
/// Alles läuft über Transformationen und Deckkraft (von der Grafikkarte zusammengesetzt) und nur, solange es sich bewegt.
/// Stufen: 0 aus, 1 ruhig (nur weiche Übergänge), 2 voll. In Testläufen immer aus (Bilder sollen nicht mitten im Übergang entstehen).
/// </summary>
public static class Motion
{
    public static int Level = 2;
    /// <summary>Für Testbilder der Bewegung (--shot … motion): Animationen trotz Testlauf.</summary>
    public static bool ForceInTest;
    public static bool On => Level > 0 && (!App.TestMode || ForceInTest) && SystemParameters.ClientAreaAnimation;
    public static bool Full => On && Level >= 2;

    public static readonly IEasingFunction Expo = Freeze(new ExponentialEase { Exponent = 6, EasingMode = EasingMode.EaseOut });
    public static readonly IEasingFunction Quart = Freeze(new PowerEase { Power = 4, EasingMode = EasingMode.EaseOut });
    static IEasingFunction Freeze(IEasingFunction e) { (e as Freezable)?.Freeze(); return e; }

    // ------------------------------------------------------------------------------------------- Grundbausteine
    static TranslateTransform Tr(UIElement e)
    {
        if (e.RenderTransform is TranslateTransform t && !t.IsFrozen) return t;
        if (e.RenderTransform is TransformGroup g && !g.IsFrozen)
            foreach (var c in g.Children) if (c is TranslateTransform tt && !tt.IsFrozen) return tt;
        if (e.RenderTransform == null || e.RenderTransform == Transform.Identity) { var n = new TranslateTransform(); e.RenderTransform = n; return n; }
        return null;    // eigene Transformation vorhanden – dann nur Deckkraft
    }

    /// <summary>Animation, die den Startwert schon während der Wartezeit hält und danach sauber aufräumt.</summary>
    static void Run(IAnimatable target, DependencyProperty dp, double from, double to, double ms, double delay, IEasingFunction ease, Action done = null)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        // vor dem Start: Startwert halten (sonst blitzt das Element kurz in der Endlage auf)
        if (delay > 0) target.BeginAnimation(dp, new DoubleAnimation(from, from, TimeSpan.Zero) { FillBehavior = FillBehavior.HoldEnd });
        a.Completed += (_, _) =>
        {
            if (target is DependencyObject d) d.SetValue(dp, to);
            target.BeginAnimation(dp, null);
            done?.Invoke();
        };
        target.BeginAnimation(dp, a, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>Einblenden und aus der Richtung <paramref name="dy"/> heranschweben.</summary>
    public static void Rise(UIElement e, double dy, double ms, double delay, double dx = 0)
    {
        if (!On) return;
        Run(e, UIElement.OpacityProperty, 0, 1, ms * 0.8, delay, Quart);
        var t = Tr(e);
        if (t == null) return;
        if (dy != 0) Run(t, TranslateTransform.YProperty, dy, 0, ms, delay, Expo);
        if (dx != 0) Run(t, TranslateTransform.XProperty, dx, 0, ms, delay, Expo);
    }

    /// <summary>Titel steigt aus einer Maske (der umgebende Rahmen schneidet ab).</summary>
    public static void MaskRise(FrameworkElement e, double delay)
    {
        if (!On) return;
        var t = Tr(e);
        if (t == null) return;
        double h = Math.Max(e.ActualHeight, 30) * 1.05;
        Run(t, TranslateTransform.YProperty, h, 0, Full ? 900 : 500, delay, Expo);
    }

    /// <summary>Text „entschlüsselt“ sich: zufällige Zeichen, die von links nach rechts zum echten Text werden.</summary>
    public static void Scramble(TextBlock tb, double ms = 650, double delay = 0)
    {
        if (!Full || tb == null) return;
        string final = tb.Text;
        if (string.IsNullOrEmpty(final)) return;
        const string glyphs = "01#%&*+=<>/\\ABCDEFXYZ0123456789πΣΔ";
        var rnd = new Random(final.GetHashCode());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(28) };
        tb.Tag = "scrambling";
        timer.Tick += (_, _) =>
        {
            double t = (sw.Elapsed.TotalMilliseconds - delay) / ms;
            if (t >= 1 || tb.Tag as string != "scrambling") { timer.Stop(); tb.Text = final; tb.Tag = null; return; }
            int shown = Math.Max(0, (int)(t * final.Length * 1.15) - 2);
            var ch = final.ToCharArray();
            for (int i = Math.Max(0, shown); i < ch.Length; i++)
                if (!char.IsWhiteSpace(ch[i]) && ch[i] != '—') ch[i] = t < 0 ? ' ' : glyphs[rnd.Next(glyphs.Length)];
            tb.Text = new string(ch);
        };
        timer.Start();
    }

    // ------------------------------------------------------------------------------------------- Seiten
    static Style _card, _tile, _glass;
    static readonly HashSet<Type> _vizTypes = new();

    /// <summary>Was beim Hereinkommen einer Seite gestaffelt einfliegt: Karten, Kacheln, Glas-Karten, große Grafiken.</summary>
    static List<FrameworkElement> Blocks(FrameworkElement page)
    {
        _card ??= (Style)Application.Current.FindResource("CardBox");
        _tile ??= (Style)Application.Current.FindResource("Tile");
        _glass ??= (Style)Application.Current.FindResource("GlassBox");
        var list = new List<FrameworkElement>();
        void Walk(DependencyObject o, bool inside)
        {
            bool take = false;
            if (o is FrameworkElement fe && fe.IsVisible && fe.ActualWidth > 20)
            {
                if (fe is Border b && (b.Style == _card || b.Style == _tile || b.Style == _glass || b.Tag as string == "card")) take = true;
                else if (fe.GetType().Namespace == "PrimSieb.Ui" && fe.ActualWidth > 200 && fe.ActualHeight > 140 && fe is not HomeBackdrop && fe is not SpaceFlight) take = true;
                else if (fe.Name is "BhViewBorder" or "ArtView") take = true;
            }
            if (take && !inside) list.Add((FrameworkElement)o);
            foreach (var c in LogicalTreeHelper.GetChildren(o))
                if (c is DependencyObject d) Walk(d, inside || take);
        }
        Walk(page, false);
        return list;
    }

    /// <summary>
    /// Seite kommt herein: Kamerafahrt in Navigationsrichtung (dir = +1 abwärts, −1 aufwärts), Label entschlüsselt sich,
    /// Titel steigt aus der Maske, danach fliegen Karten gestaffelt nach Position (oben links zuerst) ein.
    /// Karten unterhalb des sichtbaren Bereichs warten, bis sie hereingescrollt werden.
    /// </summary>
    public static void PageIn(FrameworkElement page, int dir)
    {
        if (!On || page == null) return;
        page.UpdateLayout();
        double dy = (Full ? 46 : 18) * (dir == 0 ? 1 : dir);
        // ganze Seite: leichtes Heranfahren
        Run(page, UIElement.OpacityProperty, 0, 1, 260, 0, Quart);
        var pt = Tr(page);
        if (pt != null) Run(pt, TranslateTransform.YProperty, dy * 0.6, 0, Full ? 700 : 400, 0, Expo);
        if (!Full) return;
        foreach (var eb in FindAll<TextBlock>(page, t => t.Style == Application.Current.TryFindResource("Eyebrow") as Style)) Scramble(eb, 600, 60);
        foreach (var mask in FindAll<Border>(page, b => b.Tag as string == "titlemask")) if (mask.Child is FrameworkElement t) MaskRise(t, 40);
        var blocks = Blocks(page);
        var withPos = blocks.Select(b => (b, p: SafePoint(b, page))).OrderBy(x => Math.Round(x.p.Y / 40)).ThenBy(x => x.p.X).ToList();
        int i = 0;
        foreach (var (b, p) in withPos)
        {
            var sv = FindParent<ScrollViewer>(b);
            if (sv != null && SafePoint(b, sv).Y > sv.ViewportHeight + 10) { Pending(sv, b); continue; }
            Rise(b, dy, 820, 90 + Math.Min(i, 14) * 45);
            i++;
        }
    }

    /// <summary>Seite geht hinaus: kurz wegblenden und ein Stück gegen die Fahrtrichtung, danach <paramref name="done"/>.</summary>
    public static void PageOut(FrameworkElement page, int dir, Action done)
    {
        if (!On || page == null) { done(); return; }
        var pt = Tr(page);
        Run(page, UIElement.OpacityProperty, 1, 0, 170, 0, Quart, done);
        if (pt != null) Run(pt, TranslateTransform.YProperty, 0, -(Full ? 26 : 10) * (dir == 0 ? 1 : dir), 200, 0, Quart);
    }

    /// <summary>Gestaffeltes Einblenden einer Reihe (z. B. die Karten eines Startseiten-Reiters).</summary>
    public static void Stagger(IEnumerable<UIElement> items, double dy = 34, double step = 55)
    {
        if (!On) return;
        int i = 0;
        foreach (var e in items) Rise(e, Full ? dy : dy / 3, 760, 30 + i++ * (Full ? step : step / 2));
    }

    static Point SafePoint(UIElement e, UIElement rel) { try { return e.TranslatePoint(new Point(0, 0), rel); } catch { return new Point(); } }

    // ------------------------------------------------------------------------------------------- Einblenden beim Scrollen
    static readonly Dictionary<ScrollViewer, List<FrameworkElement>> _pending = new();
    static void Pending(ScrollViewer sv, FrameworkElement e)
    {
        e.Opacity = 0;
        if (!_pending.TryGetValue(sv, out var l))
        {
            _pending[sv] = l = new();
            sv.ScrollChanged += (_, _) => RevealPending(sv);
        }
        if (!l.Contains(e)) l.Add(e);
    }
    static void RevealPending(ScrollViewer sv)
    {
        if (!_pending.TryGetValue(sv, out var l) || l.Count == 0) return;
        int k = 0;
        foreach (var e in l.ToList())
            if (SafePoint(e, sv).Y < sv.ViewportHeight - 30)
            {
                l.Remove(e);
                Rise(e, 60, 900, k++ * 70);
            }
    }

    // ------------------------------------------------------------------------------------------- weiches Scrollen
    sealed class Glide { public double Target, Pos; }
    static readonly Dictionary<ScrollViewer, Glide> _glides = new();
    static FrameHook _glideHook;
    static DateTime _glideLast;

    /// <summary>Mausrad am Fenster abfangen: der innerste ScrollViewer, der in diese Richtung noch scrollen kann, gleitet nach.</summary>
    public static void SmoothScrolling(Window w)
    {
        w.PreviewMouseWheel += (_, e) =>
        {
            if (!On || e.Handled) return;
            for (var o = e.OriginalSource as DependencyObject; o != null; o = Parent(o))
            {
                if (o is ComboBox or Slider) return;                               // eigenes Mausrad-Verhalten
                if (o is ScrollViewer sv && sv.ScrollableHeight > 0 && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                {
                    if (FindParent<TextBox>(sv) != null) return;                    // Textfelder (Protokolle) wie gewohnt
                    if (!_glides.TryGetValue(sv, out var g)) _glides[sv] = g = new Glide { Pos = sv.VerticalOffset, Target = sv.VerticalOffset };
                    if (Math.Abs(g.Pos - sv.VerticalOffset) > 2) g.Pos = g.Target = sv.VerticalOffset;  // Bildlaufleiste wurde gezogen
                    double nt = Math.Clamp(g.Target - e.Delta * 1.1, 0, sv.ScrollableHeight);
                    if (Math.Abs(nt - g.Target) < 0.5 && (nt <= 0 || nt >= sv.ScrollableHeight)) continue;  // am Ende: äußerer darf
                    g.Target = nt;
                    e.Handled = true;
                    _glideHook ??= new FrameHook(GlideTick);
                    if (!_glideHook.On) { _glideLast = DateTime.UtcNow; _glideHook.On = true; }
                    return;
                }
            }
        };
    }

    static void GlideTick()
    {
        var now = DateTime.UtcNow;
        double dt = Math.Min((now - _glideLast).TotalSeconds, 0.05);
        _glideLast = now;
        double k = 1 - Math.Exp(-dt * 13);
        bool any = false;
        foreach (var (sv, g) in _glides.ToList())
        {
            if (Math.Abs(g.Target - g.Pos) < 0.4) { g.Pos = g.Target; continue; }
            g.Pos += (g.Target - g.Pos) * k;
            sv.ScrollToVerticalOffset(g.Pos);
            any = true;
        }
        if (!any) _glideHook.On = false;
    }

    // ------------------------------------------------------------------------------------------- Lichtkegel-Hover
    /// <summary>Karte folgt der Maus ein wenig (magnetisch) und trägt einen weichen Lichtkegel an der Mausposition.</summary>
    public static void Spotlight(Border card, Func<Color> color)
    {
        if (card.Child is not UIElement content) return;
        var glow = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, RadiusX = 190, RadiusY = 190 };
        var light = new Border { IsHitTestVisible = false, Opacity = 0, Background = glow, Margin = new Thickness(-card.Padding.Left, -card.Padding.Top, -card.Padding.Right, -card.Padding.Bottom) };
        light.SetResourceReference(Border.CornerRadiusProperty, "RadL");
        card.Child = null;
        var g = new Grid();
        g.Children.Add(light);
        g.Children.Add(content);
        card.Child = g;
        card.MouseEnter += (_, _) =>
        {
            if (!On) return;
            var c = color();
            glow.GradientStops = new GradientStopCollection { new(Theme.A(c, (byte)((Theme.Current?.Light ?? false) ? 0x22 : 0x38)), 0), new(Theme.A(c, 0), 1) };
            light.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
        };
        card.MouseLeave += (_, _) =>
        {
            light.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(380)));
            if (card.RenderTransform is TranslateTransform t) { t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(450)) { EasingFunction = Expo }); }
        };
        card.MouseMove += (_, e) =>
        {
            if (!On) return;
            var p = e.GetPosition(g);
            glow.Center = glow.GradientOrigin = new Point(p.X + card.Padding.Left, p.Y + card.Padding.Top);
            if (Full && card.RenderTransform is TranslateTransform t)
            {
                t.BeginAnimation(TranslateTransform.XProperty, null);
                t.X = (p.X / Math.Max(1, g.ActualWidth) - 0.5) * 7;
            }
        };
    }

    // ------------------------------------------------------------------------------------------- Hilfen
    public static DependencyObject Parent(DependencyObject o) =>
        o is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(o) ?? LogicalTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o);

    public static T FindParent<T>(DependencyObject o) where T : DependencyObject
    {
        for (var p = o == null ? null : Parent(o); p != null; p = Parent(p)) if (p is T t) return t;
        return null;
    }

    public static IEnumerable<T> FindAll<T>(DependencyObject root, Func<T, bool> pred) where T : DependencyObject
    {
        if (root is T t && pred(t)) yield return t;
        foreach (var c in LogicalTreeHelper.GetChildren(root))
            if (c is DependencyObject d)
                foreach (var x in FindAll(d, pred)) yield return x;
    }
}
