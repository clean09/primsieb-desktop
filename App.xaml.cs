using System.Windows;

namespace PrimSieb;

public partial class App : Application
{
    /// <summary>Testmodus (--shot, --idle): keine Meldungsfenster, Meldungen gehen ins Testprotokoll.</summary>
    internal static bool TestMode;
    internal static string TestLogPath;
    internal static void TestLog(string s) { try { if (TestLogPath != null) File.AppendAllText(TestLogPath, $"{DateTime.Now:HH:mm:ss} {s}{Environment.NewLine}"); } catch { } }
    static string CrashLog => Path.Combine(Path.GetDirectoryName(Core.AppConfig.ConfigPath)!, "fehler.log");

    static void LogCrash(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLog)!);
            File.AppendAllText(CrashLog, $"{DateTime.Now:s}\n{ex}\n\n");
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool shotMode = e.Args.Length > 0 && e.Args[0].StartsWith("--");
        if (e.Args.Length > 0 && e.Args[0] is "--shot" or "--idle") Core.AppConfig.ReadOnly = true;
        var shown = new HashSet<string>();
        DispatcherUnhandledException += (_, ev) =>
        {
            ev.Handled = true;
            // Jeder Fehler wird nur einmal angezeigt (sonst stapeln sich bei Fehlern in der Bildschleife die Meldungen),
            // in Test-/Kommandozeilenmodi gar nicht – dort genügt das Protokoll.
            string key = ev.Exception.GetType().Name + ev.Exception.Message;
            bool first = shown.Add(key);
            if (first || shown.Count < 50) LogCrash(ev.Exception);
            if (!first || shotMode) return;
            MessageBox.Show(Loc.T("Unerwarteter Fehler:\n\n") + ev.Exception.Message + Loc.T("\n\nDetails: ") + CrashLog, "PrimSieb",
                MessageBoxButton.OK, MessageBoxImage.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => LogCrash(ev.ExceptionObject as Exception);
        // Erscheinungsbild vor dem ersten Fenster setzen (PRIMSIEB_THEME=nebel|observatorium|labor|papier überschreibt, z. B. für Testbilder)
        try { Ui.Theme.Apply(Ui.Theme.ByKey(Environment.GetEnvironmentVariable("PRIMSIEB_THEME") ?? Core.AppConfig.Load().Theme)); }
        catch (Exception ex) { LogCrash(ex); }

        if (e.Args.Length > 1 && e.Args[0] == "--cllist")
        {
            try { Core.ClDevice.WriteListing(e.Args[1]); } catch { Environment.Exit(1); }
            Environment.Exit(0);
        }
        if (e.Args.Length > 1 && e.Args[0] == "--makeicon")
        {
            IconMaker.Write(e.Args[1]);
            Shutdown();
            return;
        }
        if (e.Args.Length > 1 && e.Args[0] == "--shot")
        {
            TestMode = true;
            Directory.CreateDirectory(e.Args[1]);
            TestLogPath = Path.Combine(e.Args[1], "testlog.txt");
            try { Loc.Init(Environment.GetEnvironmentVariable("PRIMSIEB_LANG") ?? Core.AppConfig.Load().Language); Loc.Hook(); } catch { }
            var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowActivated = false };
            w.Show();
            w.RunScreenshots(e.Args[1], e.Args.Length > 2 ? e.Args[2] : "");
            return;
        }
        if (e.Args.Length > 1 && e.Args[0] == "--idle")
        {
            TestMode = true;
            // Speicherbedarf im Leerlauf messen (Fenster außerhalb des Bildschirms)
            var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowActivated = false };
            w.Show();
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                var pr = System.Diagnostics.Process.GetCurrentProcess();
                pr.Refresh();
                string Mb(long b) => $"{b / 1048576.0:0} MB";
                var before = $"Arbeitssatz {Mb(pr.WorkingSet64)} · privat {Mb(pr.PrivateMemorySize64)} · GC-Heap {Mb(GC.GetTotalMemory(false))}";
                var mods = string.Join(Environment.NewLine, pr.Modules.Cast<System.Diagnostics.ProcessModule>().OrderByDescending(m => m.ModuleMemorySize).Take(25)
                    .Select(m => $"{m.ModuleMemorySize / 1048576.0,7:0.0} MB  {m.ModuleName}"));
                File.WriteAllText(e.Args[1], before + Environment.NewLine + mods + Environment.NewLine);
                Shutdown();
            };
            t.Start();
            return;
        }
        if (e.Args.Length > 0 && e.Args[0].StartsWith("--"))
        {
            SelfTest.Run(e.Args);
            Shutdown();
            return;
        }
        // Sprache: Windows-Sprache oder Einstellung (PRIMSIEB_LANG=de|en überschreibt, z. B. für Tests)
        try { Loc.Init(Environment.GetEnvironmentVariable("PRIMSIEB_LANG") ?? Core.AppConfig.Load().Language); Loc.Hook(); } catch { }
        // Auf Wunsch immer mit Adminrechten (für die CPU-Temperatur über PawnIO)
        try
        {
            var cfg = Core.AppConfig.Load();
            bool admin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                         .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            if (cfg.AlwaysAdmin && !admin && e.Args.Length == 0 && Environment.ProcessPath is string exe)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
                Shutdown();
                return;
            }
        }
        catch (System.ComponentModel.Win32Exception) { /* UAC-Abfrage abgelehnt → normal weiter */ }
        catch { }
        new MainWindow().Show();
    }
}
