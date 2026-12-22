using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace PrimSieb;

/// <summary>
/// Übersetzung der Oberfläche. Deutsch ist die Grundsprache; ist Windows nicht auf Deutsch eingestellt (oder in den
/// Einstellungen „English“ gewählt), werden alle Texte beim Anzeigen ins Englische übertragen:
///  • genaue Treffer aus der Wörterbuch-Liste (Loc.En.cs),
///  • Vorlagen mit Platzhaltern („Läuft auf {0} …“ → „Running on {0} …“), die Platzhalter werden selbst übersetzt,
///  • Teilstücke in zusammengesetzten Texten.
/// Angebunden wird das zentral: jedes TextBlock-, Button-, CheckBox- … Element wird beim Laden übersetzt und bei
/// jeder späteren Änderung erneut – der übrige Code bleibt einsprachig.
/// </summary>
public static partial class Loc
{
    public static bool En { get; private set; }
    public static CultureInfo Culture { get; private set; } = new("de-DE");

    static readonly Dictionary<string, string> Exact = new();
    static readonly List<(Regex re, string en, string key)> Templates = new();
    static readonly List<(string de, string en)> Phrases = new();
    static readonly ConcurrentDictionary<string, string> Cache = new();
    static readonly Regex Letters = new(@"[A-Za-zÄÖÜäöüß]{2}", RegexOptions.Compiled);

    /// <summary>Sprache festlegen: "auto" (Windows-Sprache), "de" oder "en".</summary>
    public static void Init(string setting)
    {
        string lang = setting switch { "de" => "de", "en" => "en", _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en" };
        En = lang == "en";
        Culture = new CultureInfo(En ? "en-US" : "de-DE");
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        Thread.CurrentThread.CurrentCulture = Culture;
        Thread.CurrentThread.CurrentUICulture = Culture;
        if (!En) return;
        foreach (var (de, en) in EnglishEntries().Concat(SolarBodyEntries()).Concat(SolarEntries()))
        {
            if (de.Contains("{0}"))
            {
                // Vorlage → Regex: Literale maskieren, {n} → (?<pn>.+?)
                var parts = Regex.Split(de, @"(\{\d\})");
                var sb = new System.Text.StringBuilder("^");
                foreach (var p in parts)
                {
                    var m = Regex.Match(p, @"^\{(\d)\}$");
                    sb.Append(m.Success ? $"(?<p{m.Groups[1].Value}>.+?)" : Regex.Escape(p));
                }
                sb.Append('$');
                string key = parts.Where(p => !p.StartsWith("{")).OrderByDescending(p => p.Length).FirstOrDefault() ?? "";
                Templates.Add((new Regex(sb.ToString(), RegexOptions.Compiled | RegexOptions.Singleline), en, key));
            }
            else
            {
                Exact[de] = en;
                if (de.Length >= 8 || de.StartsWith(" ") || de.EndsWith(" ")) Phrases.Add((de, en));
            }
        }
        foreach (var (de, en) in EnglishFragments()) Phrases.Add((de, en));
        Phrases.Sort((a, b) => b.de.Length.CompareTo(a.de.Length));
        // Vorlagen mit langem Festtext zuerst (eindeutiger)
        Templates.Sort((a, b) => b.key.Length.CompareTo(a.key.Length));
    }

    /// <summary>Text übersetzen (bei Deutsch unverändert).</summary>
    public static string T(string s)
    {
        if (!En || string.IsNullOrEmpty(s) || !Letters.IsMatch(s)) return s;
        if (Cache.TryGetValue(s, out var c)) return c;
        string r = Translate(s, 0);
        if (Cache.Count > 20000) Cache.Clear();
        Cache[s] = r;
        return r;
    }

    static string Translate(string s, int depth)
    {
        if (Exact.TryGetValue(s, out var e)) return e;
        string trimmed = s.Trim();
        if (trimmed.Length != s.Length && Exact.TryGetValue(trimmed, out var et)) return s.Replace(trimmed, et);
        if (depth < 3)
        {
            foreach (var (re, en, key) in Templates)
            {
                if (key.Length > 0 && !s.Contains(key, StringComparison.Ordinal)) continue;
                var m = re.Match(s);
                if (!m.Success) continue;
                string res = en;
                for (int i = 0; i < 10; i++)
                {
                    var g = m.Groups["p" + i];
                    if (!g.Success) continue;
                    res = res.Replace("{" + i + "}", Translate(g.Value, depth + 1));
                }
                return res;
            }
        }
        // zusammengesetzte Texte: bekannte Teilstücke ersetzen
        string r = s;
        foreach (var (de, en) in Phrases)
            if (r.Contains(de, StringComparison.Ordinal)) r = r.Replace(de, en);
        // mehrzeilige Texte zeilenweise
        if (r == s && s.Contains('\n') && depth < 3)
            r = string.Join("\n", s.Split('\n').Select(l => Translate(l, depth + 1)));
        return r;
    }

    // ------------------------------------------------------------------ Anbindung an WPF
    static bool _hooked;
    static readonly DependencyPropertyDescriptor TextDpd = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
    static readonly DependencyPropertyDescriptor ContentDpd = DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl));
    static readonly DependencyPropertyDescriptor ToolTipDpd = DependencyPropertyDescriptor.FromProperty(FrameworkElement.ToolTipProperty, typeof(FrameworkElement));
    [ThreadStatic] static bool _busy;

    public static void Hook()
    {
        if (!En || _hooked) return;
        _hooked = true;
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.UnloadedEvent, new RoutedEventHandler(OnUnloaded), true);
        // Neue Elemente erfassen: nach jedem Layout-Durchgang (gedrosselt) den Elementbaum aller Fenster durchgehen
        // alle 250 ms (Timer statt Bildschirm-Takt, damit WPF im Leerlauf nicht ständig neu zeichnet)
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => ScanAll();
        timer.Start();
        Application.Current.Dispatcher.BeginInvoke(new Action(ScanAll), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    static void ScanAll()
    {
        try { foreach (Window w in Application.Current.Windows) Scan(w); }
        catch { }                                        // Übersetzen darf nie das Programm stören
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, object> Seen = new();

    /// <summary>Elementbaum durchgehen und noch nicht erfasste Elemente übersetzen/überwachen.</summary>
    public static void Scan(DependencyObject root)
    {
        if (!En || root == null) return;
        if (root is FrameworkElement fe && !Seen.TryGetValue(fe, out _))
        {
            Seen.Add(fe, null);
            Attach(fe);
        }
        // Nur echte Visuals haben Visual-Kinder (Textstücke wie Run nicht)
        int n = root is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetChildrenCount(root) : 0;
        for (int i = 0; i < n; i++) Scan(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
        // eingeklappte Seiten/Popups haben keine Visual-Kinder – logische Kinder auch besuchen
        if (n == 0 && root is FrameworkElement f2)
            foreach (var c in LogicalTreeHelper.GetChildren(f2)) if (c is FrameworkElement d) Scan(d);
    }

    static void OnLoaded(object sender, RoutedEventArgs e) { if (sender is FrameworkElement fe) Attach(fe); }

    static void Attach(FrameworkElement fe)
    {
        if (fe.Tag as string == "noloc") return;
        switch (fe)
        {
            case TextBlock tb when !BindingOperations.IsDataBound(tb, TextBlock.TextProperty) && tb.Inlines.Count <= 1:
                FixText(tb, EventArgs.Empty);
                TextDpd.AddValueChanged(tb, FixText);
                break;
            case ContentControl cc when cc.Content is string:
                FixContent(cc, EventArgs.Empty);
                ContentDpd.AddValueChanged(cc, FixContent);
                break;
            case ComboBox cb:
                for (int i = 0; i < cb.Items.Count; i++)
                    if (cb.Items[i] is string si) { var t = T(si); if (t != si) { int sel = cb.SelectedIndex; cb.Items[i] = t; cb.SelectedIndex = sel; } }
                break;
        }
        if (fe.ToolTip is string) { FixTip(fe, EventArgs.Empty); ToolTipDpd.AddValueChanged(fe, FixTip); }
    }

    static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        switch (sender)
        {
            case TextBlock tb: TextDpd.RemoveValueChanged(tb, FixText); break;
            case ContentControl cc: ContentDpd.RemoveValueChanged(cc, FixContent); break;
        }
        if (sender is FrameworkElement fe) ToolTipDpd.RemoveValueChanged(fe, FixTip);
    }

    static void FixText(object sender, EventArgs e)
    {
        if (_busy || sender is not TextBlock tb) return;
        var s = tb.Text; var t = T(s);
        if (t != s) { _busy = true; try { tb.Text = t; } finally { _busy = false; } }
    }

    static void FixContent(object sender, EventArgs e)
    {
        if (_busy || sender is not ContentControl cc || cc.Content is not string s) return;
        var t = T(s);
        if (t != s) { _busy = true; try { cc.Content = t; } finally { _busy = false; } }
    }

    static void FixTip(object sender, EventArgs e)
    {
        if (_busy || sender is not FrameworkElement fe || fe.ToolTip is not string s) return;
        var t = T(s);
        if (t != s) { _busy = true; try { fe.ToolTip = t; } finally { _busy = false; } }
    }
}
