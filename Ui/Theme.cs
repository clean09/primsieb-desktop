using System.Windows;
using System.Windows.Media;

namespace PrimSieb.Ui;

/// <summary>Hintergrund der Startseite – jedes Erscheinungsbild hat sein eigenes, passend zum Charakter.</summary>
public enum Backdrop { Space, Astrolabe, Ulam, Paper, Type }

/// <summary>
/// Erscheinungsbild der ganzen Oberfläche. Alles Sichtbare holt seine Farben, Schriften und Rundungen von hier:
///  • XAML über DynamicResource (Schlüssel siehe <see cref="Apply"/>) – ändert sich sofort beim Umschalten,
///  • selbstgezeichnete Grafiken (Diagramme, Hardware-Pläne, Mathe-Bilder) über <see cref="Current"/> in OnRender,
///  • Code-Bausteine (Karten, Listen) werden bei <see cref="Changed"/> neu aufgebaut.
/// Die 3D-Bilder (Raytracer) bleiben physikalisch – nur ihre Einblendungen folgen dem Design.
/// </summary>
public sealed class Theme
{
    public string Key = "", Name = "", Description = "";
    public bool Light;
    public Backdrop Backdrop;

    // Flächen
    public Color Bg, Side, Card, Card2, Stroke, Hover, Selected, Glass, GlassStroke, Scrim;
    // Text
    public Color Text, Sub, Muted, NavGroup, OnAccent;
    // Akzente und Bedeutungen
    public Color Accent, Accent2, AccentHi, Ai, Ai2, Cpu, Good, Bad, Warn, Stop;
    // Datenreihen (Lesen, Schreiben, Kopieren, Prüfen)
    public Color Read, Write, Copy, Density;
    // Bildschirme der Visualisierungen (Hardware-Pläne, Mathe-Bilder, Diagramm-Hintergründe)
    public Color VizBg, VizPanel, VizPanel2, VizText, VizSub, Board, BoardLine, Trace, Grid;
    // Schriften
    public string UiFont = "Segoe UI Variable Text, Segoe UI", DisplayFont = "Segoe UI Variable Display, Segoe UI",
                  NumFont = "Segoe UI Variable Display, Segoe UI", MonoFont = "Cascadia Mono, Consolas";
    public FontWeight DisplayWeight = FontWeights.SemiBold, NumWeight = FontWeights.SemiBold, HomeTitleWeight = FontWeights.Light;
    public string HomeTitleFont = "Segoe UI Variable Display Light, Segoe UI Light";
    public double Radius = 10, RadiusSmall = 6, RadiusLarge = 16, RadiusButton = -1;
    /// <summary>Signalfarbe für kleine Akzente (Markierung der Navigation, Seiten-Labels); sonst der Akzent.</summary>
    public Color? Pop;
    /// <summary>Gruppen- und Kachelüberschriften in Großbuchstaben (Labor-Look).</summary>
    public bool Caps;

    public static Theme Current { get; private set; }
    /// <summary>Nach jedem Umschalten (auf dem UI-Thread).</summary>
    public static event Action Changed;

    static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    public static Color A(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
    public static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    public static SolidColorBrush Brush(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    public static SolidColorBrush Brush(Color c, byte a) => Brush(A(c, a));
    public static Pen Pen(Color c, double w) { var p = new Pen(Brush(c), w); p.Freeze(); return p; }

    // ------------------------------------------------------------------------------------------- die vier Designs
    public static readonly Theme Nebel = new()
    {
        Key = "nebel", Name = "Nebel", Backdrop = Backdrop.Space,
        Description = "Tiefes All, Glas und kühles Blau – die Kamerafahrt durch den Nebel im Hintergrund.",
        Bg = C(0xFF0B0D12), Side = C(0xFF11141A), Card = C(0xFF171A21), Card2 = C(0xFF1F232C), Stroke = C(0xFF2A2F3A),
        Hover = C(0x14FFFFFF), Selected = C(0x242F9BFF), Glass = C(0xB80D1018), GlassStroke = C(0x30FFFFFF), Scrim = C(0xB0000000),
        Text = C(0xFFF0F2F6), Sub = C(0xFFA3AAB8), Muted = C(0xFF6A7283), NavGroup = C(0xFF4F5666), OnAccent = C(0xFFFFFFFF),
        Accent = C(0xFF3D9EFF), Accent2 = C(0xFF0A6CC2), AccentHi = C(0xFF8CC8FF), Ai = C(0xFFB07CFF), Ai2 = C(0xFF6A3DE8), Cpu = C(0xFF3DD6C4),
        Good = C(0xFF34C77B), Bad = C(0xFFFF5A52), Warn = C(0xFFFFA826), Stop = C(0xFFB3261E),
        Read = C(0xFF5CD0FF), Write = C(0xFFFFA840), Copy = C(0xFFB88CFF), Density = C(0xFF4CE0B0),
        VizBg = C(0xFF080A0F), VizPanel = C(0xFF20242E), VizPanel2 = C(0xFF2C303A), VizText = C(0xFFFFFFFF), VizSub = C(0xFFA3A8B3),
        Board = C(0xFF0F221C), BoardLine = C(0xFF60B090), Trace = C(0xFFC8A040), Grid = C(0x28FFFFFF),
    };

    public static readonly Theme Observatorium = new()
    {
        Key = "observatorium", Name = "Observatorium", Backdrop = Backdrop.Astrolabe,
        Description = "Messing, Pergamentweiß und Serifen – wie ein altes Astrolabium. Warm, ruhig, edel.",
        Bg = C(0xFF0F0D0A), Side = C(0xFF14110D), Card = C(0xFF1A1611), Card2 = C(0xFF241E17), Stroke = C(0xFF3A3024),
        Hover = C(0x18E8C690), Selected = C(0x26D9A55B), Glass = C(0xC0120F0B), GlassStroke = C(0x40D9A55B), Scrim = C(0xC00A0806),
        Text = C(0xFFF2E7D3), Sub = C(0xFFBFAC8C), Muted = C(0xFF83735B), NavGroup = C(0xFF8A6E45), OnAccent = C(0xFF1A130A),
        Accent = C(0xFFDDAA5E), Accent2 = C(0xFFA8762E), AccentHi = C(0xFFF2D29A), Ai = C(0xFFD58FA3), Ai2 = C(0xFF9C4E66), Cpu = C(0xFF84BBA9),
        Good = C(0xFF97C46E), Bad = C(0xFFE0644F), Warn = C(0xFFE8A23A), Stop = C(0xFF9E3B2A),
        Read = C(0xFF8EC3D6), Write = C(0xFFE39B55), Copy = C(0xFFC9A3DA), Density = C(0xFF9CCB86),
        VizBg = C(0xFF0C0A07), VizPanel = C(0xFF241E16), VizPanel2 = C(0xFF31291E), VizText = C(0xFFF6EBD6), VizSub = C(0xFFBFAC8C),
        Board = C(0xFF1E1910), BoardLine = C(0xFFB89058), Trace = C(0xFFD9A55B), Grid = C(0x26E8C690),
        DisplayFont = "Cambria, Georgia, Segoe UI", NumFont = "Cambria, Georgia, Segoe UI", HomeTitleFont = "Cambria, Georgia",
        DisplayWeight = FontWeights.Bold, NumWeight = FontWeights.Bold, HomeTitleWeight = FontWeights.Normal,
        Radius = 4, RadiusSmall = 3, RadiusLarge = 6,
    };

    public static readonly Theme Labor = new()
    {
        Key = "labor", Name = "Labor", Backdrop = Backdrop.Ulam, Caps = true,
        Description = "Phosphorgrün auf Schwarz, Raster und Monospace – ein Messplatz. Im Hintergrund leuchtet die Ulam-Spirale der Primzahlen.",
        Bg = C(0xFF040706), Side = C(0xFF070B0A), Card = C(0xFF0A100E), Card2 = C(0xFF0F1815), Stroke = C(0xFF1B2B26),
        Hover = C(0x1446F2B0), Selected = C(0x2246F2B0), Glass = C(0xD0050907), GlassStroke = C(0x4046F2B0), Scrim = C(0xC0000000),
        Text = C(0xFFD6F5EA), Sub = C(0xFF8DB5A6), Muted = C(0xFF557366), NavGroup = C(0xFF2F8A68), OnAccent = C(0xFF02110B),
        Accent = C(0xFF46F2B0), Accent2 = C(0xFF15A673), AccentHi = C(0xFFA8FFDC), Ai = C(0xFFC3A6FF), Ai2 = C(0xFF7A5AD6), Cpu = C(0xFF7FE3FF),
        Good = C(0xFF46F2B0), Bad = C(0xFFFF5F56), Warn = C(0xFFFFC24B), Stop = C(0xFFA8231C),
        Read = C(0xFF7FE3FF), Write = C(0xFFFFC24B), Copy = C(0xFFC3A6FF), Density = C(0xFF46F2B0),
        VizBg = C(0xFF020403), VizPanel = C(0xFF0E1A16), VizPanel2 = C(0xFF15241F), VizText = C(0xFFD6F5EA), VizSub = C(0xFF8DB5A6),
        Board = C(0xFF06120D), BoardLine = C(0xFF46F2B0), Trace = C(0xFF46F2B0), Grid = C(0x2246F2B0),
        UiFont = "Segoe UI Variable Text, Segoe UI", DisplayFont = "Cascadia Mono, Consolas", NumFont = "Cascadia Mono, Consolas",
        HomeTitleFont = "Cascadia Mono, Consolas", HomeTitleWeight = FontWeights.Light,
        Radius = 2, RadiusSmall = 1, RadiusLarge = 3,
    };

    public static readonly Theme Papier = new()
    {
        Key = "papier", Name = "Papier", Backdrop = Backdrop.Paper, Light = true,
        Description = "Hell wie ein Fachbuch: Papierweiß, Tintenblau, Millimeterpapier. Für Tageslicht und Ausdrucke.",
        Bg = C(0xFFF2EFE7), Side = C(0xFFE9E5DA), Card = C(0xFFFCFBF8), Card2 = C(0xFFEFEBE1), Stroke = C(0xFFD9D2C3),
        Hover = C(0x10000000), Selected = C(0x1C1F5FBF), Glass = C(0xE6FCFBF8), GlassStroke = C(0x30000000), Scrim = C(0x80000000),
        Text = C(0xFF1C1B19), Sub = C(0xFF55514A), Muted = C(0xFF8A8478), NavGroup = C(0xFF9A9284), OnAccent = C(0xFFFFFFFF),
        Accent = C(0xFF1F5FBF), Accent2 = C(0xFF164A96), AccentHi = C(0xFF4E86DA), Ai = C(0xFF7A4FC9), Ai2 = C(0xFF5A35A0), Cpu = C(0xFF12857A),
        Good = C(0xFF2E8B57), Bad = C(0xFFC8372D), Warn = C(0xFFB8740A), Stop = C(0xFFC8372D),
        Read = C(0xFF1F7FBF), Write = C(0xFFD2691E), Copy = C(0xFF7A4FC9), Density = C(0xFF2E8B57),
        VizBg = C(0xFFFBFAF6), VizPanel = C(0xFFE9E5DB), VizPanel2 = C(0xFFDCD6C9), VizText = C(0xFF1C1B19), VizSub = C(0xFF6B665C),
        Board = C(0xFFE3EDE4), BoardLine = C(0xFF6E9C80), Trace = C(0xFFB08A3A), Grid = C(0x22000000),
        DisplayFont = "Georgia, Cambria, Segoe UI", NumFont = "Segoe UI Variable Display, Segoe UI", HomeTitleFont = "Georgia",
        DisplayWeight = FontWeights.Bold, HomeTitleWeight = FontWeights.Normal,
        Radius = 6, RadiusSmall = 4, RadiusLarge = 10,
    };

    /// <summary>Angelehnt an aktuelle Awwwards-Seiten: Hellgrau, tiefschwarze Schrift und Pillen-Knöpfe, ein einziger greller Akzent (Limette).</summary>
    public static readonly Theme Studio = new()
    {
        Key = "studio", Name = "Studio", Backdrop = Backdrop.Type, Light = true,
        Description = "Wie eine preisgekrönte Designseite: Hellgrau, Tiefschwarz, große Grotesk-Schrift, Pillen-Knöpfe – und Limette als einziger Farbtupfer.",
        Bg = C(0xFFE9E9E7), Side = C(0xFFE2E2DF), Card = C(0xFFF6F6F4), Card2 = C(0xFFE6E6E3), Stroke = C(0xFFD2D2CE),
        Hover = C(0x0F000000), Selected = C(0xFFD4F25A), Glass = C(0xEEF6F6F4), GlassStroke = C(0x26000000), Scrim = C(0x99000000),
        Text = C(0xFF111111), Sub = C(0xFF4E4E4B), Muted = C(0xFF8B8B86), NavGroup = C(0xFF9A9A95), OnAccent = C(0xFFFFFFFF),
        Accent = C(0xFF141414), Accent2 = C(0xFF141414), AccentHi = C(0xFF6B6B66), Ai = C(0xFF6E4CF0), Ai2 = C(0xFF4A2DC0), Cpu = C(0xFF0E8F7E),
        Good = C(0xFF2F8F4E), Bad = C(0xFFE0402B), Warn = C(0xFFC77A00), Stop = C(0xFFE0402B),
        Read = C(0xFF1F6FE0), Write = C(0xFFE0632B), Copy = C(0xFF6E4CF0), Density = C(0xFF2F8F4E),
        VizBg = C(0xFFF4F4F2), VizPanel = C(0xFFE4E4E1), VizPanel2 = C(0xFFD6D6D2), VizText = C(0xFF111111), VizSub = C(0xFF5E5E5A),
        Board = C(0xFFE8F0D8), BoardLine = C(0xFF7E9A4A), Trace = C(0xFF9AA43A), Grid = C(0x1E000000),
        DisplayFont = "Segoe UI Variable Display, Segoe UI", NumFont = "Segoe UI Variable Display, Segoe UI", HomeTitleFont = "Segoe UI Variable Display, Segoe UI",
        DisplayWeight = FontWeights.Bold, NumWeight = FontWeights.Bold, HomeTitleWeight = FontWeights.Bold,
        Radius = 14, RadiusSmall = 10, RadiusLarge = 18, RadiusButton = 22, Pop = C(0xFFD4F25A),
    };

    public static readonly Theme[] All = { Nebel, Studio, Observatorium, Labor, Papier };

    /// <summary>
    /// Feste Farbe aus dem Grund-Design (Nebel) in das aktuelle Design übertragen: die nächstliegende Bedeutungsfarbe
    /// (Akzent, KI, CPU, Gut, Warnung …) wird durch ihr Gegenstück ersetzt. Fremde Farben bleiben, wie sie sind.
    /// </summary>
    public static Color Map(Color c)
    {
        var t = Current ?? Nebel;
        if (t == Nebel) return c;
        Color[] from = { Nebel.Accent, Nebel.Ai, Nebel.Cpu, Nebel.Good, Nebel.Bad, Nebel.Warn, Nebel.Read, Nebel.Write, Nebel.Copy, Nebel.Density, Nebel.AccentHi, Color.FromRgb(0x2F, 0x9B, 0xFF) };
        Color[] to = { t.Accent, t.Ai, t.Cpu, t.Good, t.Bad, t.Warn, t.Read, t.Write, t.Copy, t.Density, t.AccentHi, t.Accent };
        int best = -1; double bd = 3000;
        for (int i = 0; i < from.Length; i++)
        {
            double d = Sq(c.R - from[i].R) + Sq(c.G - from[i].G) + Sq(c.B - from[i].B);
            if (d < bd) { bd = d; best = i; }
        }
        return best < 0 ? c : Color.FromArgb(c.A, to[best].R, to[best].G, to[best].B);
        static double Sq(double v) => v * v;
    }
    public static Theme ByKey(string k) => All.FirstOrDefault(t => t.Key == k) ?? Nebel;

    // ------------------------------------------------------------------------------------------- anwenden
    /// <summary>Setzt alle Ressourcen der Anwendung neu. Muss vor dem ersten Fenster einmal laufen.</summary>
    public static void Apply(Theme t)
    {
        Current = t;
        var app = Application.Current;
        if (app == null) return;
        var r = app.Resources;
#pragma warning disable WPF0001
        var mode = t.Light ? ThemeMode.Light : ThemeMode.Dark;
        // Beim Live-Wechsel das Fluent-Wörterbuch frisch laden: dessen Stile sind mit Kopien der alten Pinsel versiegelt.
        // Das neue wird unten sofort eingefärbt, bevor die Steuerelemente ihre Vorlagen neu aufbauen.
        if (app.ThemeMode == mode && _applied) app.ThemeMode = ThemeMode.None;
        if (app.ThemeMode != mode) app.ThemeMode = mode;
        _applied = true;
#pragma warning restore WPF0001
        void S(string k, Color c) { r[k] = Brush(c); r["C" + k] = c; }
        S("Bg", t.Bg); S("Side", t.Side); S("Card", t.Card); S("Card2", t.Card2); S("Stroke", t.Stroke);
        S("Hover", t.Hover); S("Selected", t.Selected); S("Glass", t.Glass); S("GlassStroke", t.GlassStroke); S("Scrim", t.Scrim);
        S("Text", t.Text); S("Sub", t.Sub); S("Muted", t.Muted); S("NavGroupFg", t.NavGroup); S("OnAccent", t.OnAccent);
        S("Accent", t.Accent); S("Accent2", t.Accent2); S("AccentHi", t.AccentHi); S("Ai", t.Ai); S("Cpu", t.Cpu);
        S("Good", t.Good); S("Bad", t.Bad); S("Warn", t.Warn); S("StopBg", t.Stop);
        S("Read", t.Read); S("Write", t.Write); S("Copy", t.Copy); S("Density", t.Density);
        S("VizBg", t.VizBg); S("VizText", t.VizText);
        r["AccentSoft"] = Brush(t.Accent, 0x33);
        r["AccentGrad"] = Grad(t.Light ? t.Accent : Mix(t.Accent, t.AccentHi, 0.15), t.Accent2);
        r["AiGrad"] = Grad(t.Ai, t.Ai2);
        // Kopf-Karten der Benchmarks: Akzent links → Karte
        r["HeroGrad"] = HGrad(Mix(t.Card, t.Accent, t.Light ? 0.10 : 0.22), t.Card);
        r["AiHeroGrad"] = HGrad(Mix(t.Card, t.Ai, t.Light ? 0.10 : 0.22), t.Card);
        r["UiFont"] = new FontFamily(t.UiFont);
        r["DisplayFont"] = new FontFamily(t.DisplayFont);
        r["NumFont"] = new FontFamily(t.NumFont);
        r["MonoFont"] = new FontFamily(t.MonoFont);
        r["HomeTitleFont"] = new FontFamily(t.HomeTitleFont);
        r["DisplayWeight"] = t.DisplayWeight;
        r["NumWeight"] = t.NumWeight;
        r["HomeTitleWeight"] = t.HomeTitleWeight;
        r["Rad"] = new CornerRadius(t.Radius);
        r["RadS"] = new CornerRadius(t.RadiusSmall);
        r["RadL"] = new CornerRadius(t.RadiusLarge);
        r["RadPill"] = new CornerRadius(t.Radius >= 8 ? 22 : t.RadiusSmall);
        r["RadBtn"] = new CornerRadius(t.RadiusButton >= 0 ? t.RadiusButton : t.RadiusSmall);
        var pop = t.Pop ?? t.Accent;
        r["Pop"] = Brush(pop); r["CPop"] = pop;
        // Seiten-Label: Signalfarbe nur, wenn sie auf der Fläche lesbar ist (Limette auf Hellgrau nicht)
        r["EyebrowFg"] = Brush(t.Pop != null && t.Light ? t.Text : t.Accent);
        r["HomeTitleFg"] = Brush(t.Light ? t.Text : Colors.White);
        r["HomeSubFg"] = Brush(t.Light ? t.Sub : Mix(t.Sub, Colors.White, 0.35));

        // Fluent-Steuerelemente (Regler, Auswahllisten, Häkchen, Textfelder) an den Akzent und die Flächen binden
        r["SystemAccentColor"] = t.Accent;
        foreach (var k in new[] { "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" }) r[k] = t.Light ? t.Accent2 : t.Accent;
        foreach (var k in new[] { "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3" }) r[k] = t.Light ? t.Accent : t.Accent2;
        r["AccentFillColorDefaultBrush"] = Brush(t.Accent);
        r["AccentFillColorSecondaryBrush"] = Brush(t.Accent, 0xE6);
        r["AccentFillColorTertiaryBrush"] = Brush(t.Accent, 0xCC);
        r["AccentTextFillColorPrimaryBrush"] = Brush(t.Light ? t.Accent2 : t.AccentHi);
        r["AccentTextFillColorSecondaryBrush"] = Brush(t.Light ? t.Accent2 : t.AccentHi);
        r["TextOnAccentFillColorPrimaryBrush"] = Brush(t.OnAccent);
        r["TextOnAccentFillColorSecondaryBrush"] = Brush(t.OnAccent, 0xB3);
        r["TextFillColorPrimaryBrush"] = Brush(t.Text);
        r["TextFillColorSecondaryBrush"] = Brush(t.Sub);
        r["TextFillColorTertiaryBrush"] = Brush(t.Muted);
        r["ControlFillColorDefaultBrush"] = Brush(t.Card2);
        r["ControlFillColorSecondaryBrush"] = Brush(Mix(t.Card2, t.Text, 0.05));
        r["ControlFillColorTertiaryBrush"] = Brush(Mix(t.Card2, t.Bg, 0.4));
        r["ControlFillColorInputActiveBrush"] = Brush(t.Light ? t.Card : t.Bg);
        r["ControlStrongStrokeColorDefaultBrush"] = Brush(Mix(t.Stroke, t.Sub, 0.5));
        r["CardStrokeColorDefaultBrush"] = Brush(t.Stroke);
        r["SubtleFillColorSecondaryBrush"] = Brush(t.Hover);
        r["SubtleFillColorTertiaryBrush"] = Brush(t.Selected);
        r["ControlStrokeColorDefaultBrush"] = Brush(t.Stroke);
        r["ControlStrokeColorSecondaryBrush"] = Brush(t.Stroke);
        r["ControlElevationBorderBrush"] = Brush(t.Stroke);
        r["CircleElevationBorderBrush"] = Brush(t.Stroke);
        r["SolidBackgroundFillColorBaseBrush"] = Brush(t.Bg);
        r["SolidBackgroundFillColorQuarternaryBrush"] = Brush(t.Card2);
        r["FlyoutBackgroundFillColorDefaultBrush"] = Brush(t.Card);
        r["AcrylicBackgroundFillColorDefaultBrush"] = Brush(t.Card);
        r["ComboBoxDropDownBackground"] = Brush(t.Card);
        r["ToolTipBackground"] = Brush(t.Card2);
        r["ToolTipForeground"] = Brush(t.Text);
        r["ToolTipBorderBrush"] = Brush(t.Stroke);
        r["ControlStrokeColorOnAccentDefaultBrush"] = Brush(Colors.Transparent);
        r["ControlStrokeColorOnAccentSecondaryBrush"] = Brush(Colors.Transparent);
        RemapFluentAccent(app, t);

        Changed?.Invoke();
    }

    /// <summary>
    /// Die Fluent-Vorlagen (Häkchen, Regler, Auswahl …) holen ihre Pinsel per StaticResource – ein Eintrag auf
    /// Anwendungsebene erreicht sie nicht. Deshalb werden im Fluent-Wörterbuch selbst alle Pinsel in einer
    /// Windows-Akzentstufe durch eigene, veränderliche Pinsel ersetzt (vor dem ersten Fenster). Bei jedem weiteren
    /// Designwechsel bekommen diese Pinsel nur eine neue Farbe – alle Regler und Häkchen folgen sofort.
    /// Stile werden dabei nicht angefasst (das würde sie mit den alten Pinseln versiegeln).
    /// </summary>
    static void RemapFluentAccent(Application app, Theme t)
    {
        var fluent = new List<ResourceDictionary>();
        void Collect(ResourceDictionary d) { foreach (var m in d.MergedDictionaries) { fluent.Add(m); Collect(m); } }
        Collect(app.Resources);
        string[] shades = { "SystemAccentColorDark3", "SystemAccentColorDark2", "SystemAccentColorDark1", "SystemAccentColor",
                            "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" };
        // Stufen des Design-Akzents: dunkel → hell
        var mine = new[]
        {
            Mix(t.Accent, Colors.Black, 0.55), Mix(t.Accent, Colors.Black, 0.38), Mix(t.Accent, Colors.Black, 0.2), t.Accent,
            Mix(t.Accent, Colors.White, 0.22), Mix(t.Accent, Colors.White, 0.42), Mix(t.Accent, Colors.White, 0.62),
        };
        // im hellen Modus nimmt Fluent die dunklen Stufen für Flächen – dort soll genau der Akzent erscheinen
        if (t.Light) { mine[2] = t.Accent; mine[1] = Mix(t.Accent, Colors.Black, 0.15); mine[0] = Mix(t.Accent, Colors.Black, 0.3); }
        var r = app.Resources;
        (ResourceKey col, ResourceKey br, int s)[] sys =
        {
            (SystemColors.AccentColorDark3Key, SystemColors.AccentColorDark3BrushKey, 0), (SystemColors.AccentColorDark2Key, SystemColors.AccentColorDark2BrushKey, 1),
            (SystemColors.AccentColorDark1Key, SystemColors.AccentColorDark1BrushKey, 2), (SystemColors.AccentColorKey, SystemColors.AccentColorBrushKey, 3),
            (SystemColors.AccentColorLight1Key, SystemColors.AccentColorLight1BrushKey, 4), (SystemColors.AccentColorLight2Key, SystemColors.AccentColorLight2BrushKey, 5),
            (SystemColors.AccentColorLight3Key, SystemColors.AccentColorLight3BrushKey, 6),
        };
        foreach (var (col, br, s) in sys) { r[col] = mine[s]; r[br] = Brush(mine[s]); }

        foreach (var old in _fluentMap.Keys.Where(k => !fluent.Contains(k)).ToList()) _fluentMap.Remove(old);   // abgelöste Wörterbücher
        foreach (var d in fluent)
        {
            if (!_fluentMap.TryGetValue(d, out var map))
            {
                // erstes Mal für dieses Wörterbuch: Pinsel in Akzentstufen suchen und ersetzen
                map = new Dictionary<string, (SolidColorBrush b, int shade, byte a)>();
                var orig = new Dictionary<Color, int>();
                for (int i = 0; i < shades.Length; i++)
                    if (d.Contains(shades[i]) && d[shades[i]] is Color c) orig.TryAdd(Color.FromRgb(c.R, c.G, c.B), i);
                if (orig.Count > 0)
                    foreach (var k in d.Keys.OfType<string>().ToList())
                    {
                        if (k.EndsWith("Style") || k.EndsWith("Template")) continue;
                        object v; try { v = d[k]; } catch { continue; }
                        if (v is SolidColorBrush b0 && orig.TryGetValue(Color.FromRgb(b0.Color.R, b0.Color.G, b0.Color.B), out int s))
                        {
                            var nb = new SolidColorBrush(b0.Color);
                            d[k] = nb;
                            map[k] = (nb, s, b0.Color.A);
                        }
                    }
                _fluentMap[d] = map;
            }
            foreach (var (_, (b, s, a)) in map) b.Color = A(mine[s], a);
        }
    }
    static readonly Dictionary<ResourceDictionary, Dictionary<string, (SolidColorBrush b, int shade, byte a)>> _fluentMap = new();
    static bool _applied;

    static LinearGradientBrush Grad(Color a, Color b)
    {
        var g = new LinearGradientBrush(a, b, new Point(0, 0), new Point(1, 1));
        g.Freeze();
        return g;
    }
    static LinearGradientBrush HGrad(Color a, Color b)
    {
        var g = new LinearGradientBrush(new GradientStopCollection { new(a, 0), new(b, 0.72) }, new Point(0, 0), new Point(1, 0));
        g.Freeze();
        return g;
    }
}
