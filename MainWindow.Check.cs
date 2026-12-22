using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PrimSieb.Core;

namespace PrimSieb;

/// <summary>Seite „Systemcheck“: Befunde mit Ampelfarben und konkreten Verbesserungsvorschlägen.</summary>
public partial class MainWindow
{
    Task<List<Finding>> _checkTask;
    CancellationTokenSource _checkCts;
    volatile string _checkPhase = "";
    double _checkFrac;
    List<Finding> _checkResult;
    DateTime _checkStart;

    void CheckStart_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        _checkCts = new CancellationTokenSource();
        var ct = _checkCts.Token;
        CheckList.Children.Clear();
        CheckEmpty.Visibility = Visibility.Collapsed;
        VisSys.Reset();
        CkOk.Text = CkHint.Text = CkBad.Text = "–";
        BtnCheckStop.IsEnabled = true; BtnCheckSave.IsEnabled = false;
        CheckStatus.Text = "Prüfung läuft – CPU und Grafikkarte werden dabei kurz voll belastet …";
        _checkStart = DateTime.Now;
        _checkTask = Task.Run(() => SystemCheck.Run((n, f) => { _checkPhase = n; _checkFrac = f; }, ct));
    }

    void CheckStop_Click(object sender, RoutedEventArgs e) { _checkCts?.Cancel(); BtnCheckStop.IsEnabled = false; }

    void CheckSave_Click(object sender, RoutedEventArgs e)
    {
        if (_checkResult == null) return;
        try
        {
            Directory.CreateDirectory(_cfg.SaveDir);
            var path = Path.Combine(_cfg.SaveDir, $"systemcheck_{DateTime.Now:yyyy-MM-dd_HHmm}.txt");
            File.WriteAllText(path, SystemCheck.Report(_checkResult));
            CheckStatus.Text = "Bericht gespeichert: " + path;
        }
        catch (Exception ex) { CheckStatus.Text = "Speichern fehlgeschlagen: " + ex.Message; }
    }

    void CheckTick()
    {
        if (_checkTask == null) return;
        CheckProg.Value = _checkFrac;
        CkPhase.Text = _checkPhase;
        VisSys.Current = _checkPhase;
        if (!_checkTask.IsCompleted) return;
        var t = _checkTask;
        _checkTask = null;
        BtnCheckStop.IsEnabled = false;
        if (t.IsFaulted || t.IsCanceled)
        {
            CheckStatus.Text = _checkCts.IsCancellationRequested ? "Abgebrochen." : "Fehler: " + t.Exception?.InnerException?.Message;
            CkPhase.Text = "–";
            VisSys.Current = "";
            return;
        }
        _checkResult = t.Result;
        ShowFindings(_checkResult);
        VisSys.Current = "";
        VisSys.SetFindings(_checkResult);
        BtnCheckSave.IsEnabled = true;
        int bad = _checkResult.Count(x => x.Sev == Sev.Problem), hint = _checkResult.Count(x => x.Sev == Sev.Hint);
        CheckStatus.Text = $"Fertig nach {(DateTime.Now - _checkStart).TotalSeconds:0} s – " +
            (bad + hint == 0 ? "alles in Ordnung, keine Verbesserungen nötig." : $"{bad} Problem(e) und {hint} Hinweis(e) mit Verbesserungsvorschlägen.");
        CkPhase.Text = "fertig";
    }

    void ShowFindings(List<Finding> list)
    {
        CheckList.Children.Clear();
        CkOk.Text = list.Count(x => x.Sev == Sev.Ok).ToString();
        CkHint.Text = list.Count(x => x.Sev == Sev.Hint).ToString();
        CkBad.Text = list.Count(x => x.Sev == Sev.Problem).ToString();
        // Wichtigstes zuerst
        var important = list.Where(x => x.Sev is Sev.Problem or Sev.Hint).OrderByDescending(x => x.Sev).ToList();
        if (important.Count > 0) AddSection("Das solltest du dir ansehen", important);
        foreach (var g in list.GroupBy(x => x.Area)) AddSection(g.Key, g.ToList());
    }

    void AddSection(string title, List<Finding> items)
    {
        CheckList.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("H2"), Margin = new Thickness(0, 10, 0, 8) });
        var card = new StackPanel();
        foreach (var f in items)
        {
            var (glyph, brush) = f.Sev switch
            {
                Sev.Ok => ("", B("Good")),
                Sev.Info => ("", (Brush)new SolidColorBrush(Color.FromRgb(0x5C, 0xA8, 0xFF))),
                Sev.Hint => ("", B("Warn")),
                _ => ("", B("Bad")),
            };
            var row = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromArgb(0x30, ((SolidColorBrush)brush).Color.R, ((SolidColorBrush)brush).Color.G, ((SolidColorBrush)brush).Color.B)),
                Child = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            row.Children.Add(icon);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = f.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (f.Detail != "") sp.Children.Add(new TextBlock { Text = f.Detail, FontSize = 12.5, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            if (f.Advice != "") sp.Children.Add(new TextBlock { Text = "→ " + f.Advice, FontSize = 12.5, Foreground = brush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            Grid.SetColumn(sp, 1);
            row.Children.Add(sp);
            card.Children.Add(row);
        }
        CheckList.Children.Add(new Border { Style = (Style)FindResource("CardBox"), Child = card, Margin = new Thickness(0, 0, 0, 4) });
    }
}
