using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrimSieb;

/// <summary>
/// Testmodus â€ž--shot ORDNERâ€œ: Ã¶ffnet das Fenster auÃŸerhalb des sichtbaren Bereichs,
/// klickt die Seiten durch und rendert nur den eigenen Fensterinhalt in PNG-Dateien.
/// </summary>
public partial class MainWindow
{
    static IEnumerable<System.Windows.Controls.Button> FindButtons(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is System.Windows.Controls.Button b) yield return b;
            foreach (var x in FindButtons(c)) yield return x;
        }
    }

    internal async void RunScreenshots(string dir, string only = "")
    {
        Directory.CreateDirectory(dir);
        TbDir.Text = dir;
        async Task Wait(double s) => await Task.Delay(TimeSpan.FromSeconds(s));
        void Shot(string name)
        {
            UpdateLayout();
            var content = (FrameworkElement)Content;
            var dpi = VisualTreeHelper.GetDpi(this);
            var bmp = new RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY),
                                             dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle((Brush)FindResource("Bg"), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
                // fester Ausschnitt: Elemente, die gerade (animiert) über den Rand ragen, dürfen das Bild nicht stauchen
                dc.DrawRectangle(new VisualBrush(content) { Viewbox = new Rect(0, 0, content.ActualWidth, content.ActualHeight), ViewboxUnits = BrushMappingMode.Absolute,
                                                            Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                                 null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            }
            bmp.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(Path.Combine(dir, name + ".png"));
            enc.Save(fs);
        }
        try
        {
            async Task Until(Func<bool> done) { while (!done()) await Wait(0.5); await Wait(0.6); }
            if (only != "")
            {
                await Wait(2);
                await RunOnly(only, Shot, Wait, Until);
                Application.Current.Shutdown();
                return;
            }
            await Wait(2.5); Shot("01_home");
            NavPrime.IsChecked = true; ModeBench.IsChecked = true; DevHybrid.IsChecked = true; DurShort.IsChecked = true;
            await Wait(0.5);
            Start_Click(null, null);
            await Wait(35); Shot("02_prime_running");
            await Until(() => _jobTask == null); Shot("03_prime_done");
            NavAi.IsChecked = true; SlAiDur.Value = 3; CbAiAdapter.SelectedIndex = CbAiAdapter.Items.Count - 1;
            AiStart_Click(null, null);
            await Until(() => _aiTask == null); Shot("04_ai_cpu");
            NavMath.IsChecked = true; MtPi.IsChecked = true; CbPiDigits.SelectedIndex = 1;
            MathStart_Click(null, null);
            await Until(() => _mathTask == null); Shot("05_pi");
            MtFib.IsChecked = true; CbFibN.SelectedIndex = 2;
            MathStart_Click(null, null);
            await Until(() => _mathTask == null); Shot("06_fib");
            MtNBody.IsChecked = true; NbGpu.IsChecked = true; CbNBodyN.SelectedIndex = 2; CbNBodySec.SelectedIndex = 0;
            MathStart_Click(null, null);
            await Wait(12); Shot("07_nbody_running");
            await Until(() => _mathTask == null); Shot("08_nbody_done");
            MtCollatz.IsChecked = true; CoGpu.IsChecked = true; CbCollatzSec.SelectedIndex = 0;
            MathStart_Click(null, null);
            await Until(() => _mathTask == null); Shot("09_collatz");
            // N-KÃ¶rper: hineinzoomen
            MtNBody.IsChecked = true; CbNBodySec.SelectedIndex = 0;
            MathStart_Click(null, null);
            await Wait(8);
            VisNBody.AutoRotate = false; VisNBody.Distance = 9; VisNBody.Pitch = 0.9; VisNBody.Yaw = 1.8;
            await Wait(1.5); Shot("09b_nbody_zoom");
            await Until(() => _mathTask == null);
            // Fibonacci-Primzahlen + Sonnenblume
            MtFib.IsChecked = true; FibTaskPrime.IsChecked = true; CbFibPrimeLimit.SelectedIndex = 0; FibViewFlower.IsChecked = true;
            MathStart_Click(null, null);
            await Until(() => _mathTask == null); Shot("09c_fibprime");
            // ErklÃ¤rung â€ž?â€œ
            MtNBody.IsChecked = true; HelpMath_Click(null, null); await Wait(0.5); Shot("09d_help");
            HelpOverlay.Visibility = Visibility.Collapsed;
            // N-KÃ¶rper: anspruchsvolleres Szenario
            CbNbScene.SelectedIndex = CbNbScene.Items.Count - 1; CbNBodySec.SelectedIndex = 0;
            MathStart_Click(null, null);
            await Wait(10); Shot("09e_nbody_scene");
            await Until(() => _mathTask == null);
            CbNbScene.SelectedIndex = 0;
            // DatentrÃ¤ger (256 MB, 3 s je Test, ohne RÃ¼ckfrage)
            NavDisk.IsChecked = true; CbDiskSize.SelectedIndex = 0; CbDiskSec.SelectedIndex = 0; await Wait(0.5);
            DiskStart_Click(null, null);
            await Wait(9); Shot("18_disk_running");
            await Until(() => _diskThread == null); Shot("19_disk_done");
            // SingularitÃ¤t: Gargantua + Laser, Erkunden
            NavBh.IsChecked = true; await Wait(0.8);
            BhPresetGargantua_Click(null, null);
            BhStart();
            await Wait(10);
            BhLaser_Click(null, null);
            BhLaserAim(new Point(BhViewBorder.ActualWidth * 0.5, BhViewBorder.ActualHeight * 0.43)); BhLaserFreeze();
            BhLaserAim(new Point(BhViewBorder.ActualWidth * 0.62, BhViewBorder.ActualHeight * 0.38));
            await Wait(1.5); Shot("20_bh_gargantua_laser");
            BhLaser_Click(null, null);
            _bhStop = true; await Until(() => _bhThread == null);
            BhPresetStd_Click(null, null);
            BhStart();
            await Wait(10); Shot("13_bh_erkunden");
            _bhStop = true; await Until(() => _bhThread == null); Shot("15_bh_done");
            // KI-Bildgenerierung
            NavAi.IsChecked = true; AiModeArt.IsChecked = true; CbAiAdapter.SelectedIndex = 0; CbArtSec.SelectedIndex = 0;
            await Wait(0.5);
            AiStart_Click(null, null);
            await Wait(8); Shot("16_ai_art");
            await Until(() => _artThread == null); Shot("17_ai_art_done");
            NavBoard.IsChecked = true; BkBh.IsChecked = true; await Wait(0.5); Shot("10_board_bh");
            BkDisk.IsChecked = true; await Wait(0.5); Shot("10b_board_disk");
            BkAi.IsChecked = true; await Wait(0.5); Shot("11_board_ai");
            NavHome.IsChecked = true; await Wait(0.8); Shot("12_home_after");
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(dir, "shot_error.txt"), ex.ToString()); }
        Application.Current.Shutdown();
    }
    /// <summary>Gezielte Teil-Tests fÃ¼r --shot DIR &lt;teil&gt;.</summary>
    async Task RunOnly(string only, Action<string> Shot, Func<double, Task> Wait, Func<Func<bool>, Task> Until)
    {
        // Alle Seiten im Ruhezustand (fÃ¼r OberflÃ¤chen-PrÃ¼fung, ohne MesslÃ¤ufe)
        if (only.Split(',', ' ').Contains("pages"))
        {
            var navs = new (System.Windows.Controls.RadioButton b, string n)[] { (NavHome, "p01_home"), (NavPrime, "p02_prime"), (NavAi, "p03_ai"),
                (NavDisk, "p04_disk"), (NavRam, "p05_ram"), (NavBh, "p06_bh"), (NavStar, "p07_star"), (NavSolar, "p07b_solar"), (NavMath, "p08_math"),
                (NavCheck, "p09_check"), (NavBoard, "p10_board"), (NavTest, "p11_test"), (NavSettings, "p12_settings") };
            foreach (var (b, n) in navs) { b.IsChecked = true; await Wait(b == NavStar ? 4 : 1.2); Shot(n); }
            NavHome.IsChecked = true; HomeTabSim.IsChecked = true; await Wait(0.8); Shot("p01b_home_sim");
            HomeTabSys.IsChecked = true; await Wait(0.8); Shot("p01c_home_sys");
            return;
        }
        // Sonnensystem: Start, Flug, Ziel, Finsternis
        if (only.Split(',', ' ').Contains("solar"))
        {
            NavSolar.IsChecked = true; await Wait(5); Shot("s1_start");
            PageSolar.ShotFly("Saturn"); await Wait(2.5); Shot("s2_flug"); await Wait(7); Shot("s3_saturn");
            PageSolar.ShotSet(new DateTime(2026, 8, 12, 17, 46, 0, DateTimeKind.Utc), "Erde", 32_000, 0.0, 0.05); await Wait(4); Shot("s4_finsternis");
            PageSolar.ShotSet(new DateTime(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc), "Sonne", 6e8, 0.5, 0.9); await Wait(4); Shot("s5_innen");
            PageSolar.ShotStand("Mond", "Erde"); await Wait(4); Shot("s6_mond_boden");
            PageSolar.ShotStand("Mars", null); await Wait(4); Shot("s7_mars_boden");
            PageSolar.ShotSet(new DateTime(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc), "Jupiter", 4.5e6, 0.3, 0.25); await Wait(4); Shot("s8_jupitersystem");
            PageSolar.ShotTab(1); await Wait(2); Shot("s9_mathe_jupiter");
            PageSolar.ShotNav(1); PageSolar.ShotMission("Apollo 11", 4); await Wait(6); Shot("s10_apollo_flug");
            PageSolar.ShotMission("Apollo 11", 7); await Wait(6); Shot("s11_apollo_landung");
            PageSolar.ShotMission("Voyager 2", 3); await Wait(7); Shot("s12_voyager2");
            PageSolar.ShotNav(2); PageSolar.ShotMission("Cassini", 0, true); await Wait(5); Shot("s13_cassini_mathe");
            return;
        }
        // Aufbau-Varianten: je Variante Start, Primzahlen, Sternenleben und das jeweilige Menü
        if (only.Split(',', ' ').Contains("layouts"))
        {
            foreach (var mode in new[] { "seite", "kopf", "kapitel" })
            {
                ApplyLayout(mode); await Wait(0.8);
                NavHome.IsChecked = true; await Wait(1.2); Shot($"l_{mode}_1_home");
                NavPrime.IsChecked = true; await Wait(1.0); Shot($"l_{mode}_2_prime");
                NavStar.IsChecked = true; await Wait(3.0); Shot($"l_{mode}_3_star");
                NavBh.IsChecked = true; await Wait(1.0); Shot($"l_{mode}_4_bh");
                if (mode == "kopf" && _topItems != null) { ToggleMega((System.Windows.Controls.Border)_topItems.Children[1], "BENCHMARKS"); await Wait(0.6); Shot($"l_{mode}_5_menu"); CloseMega(); }
                OpenIndex(); await Wait(0.6); Shot($"l_{mode}_6_register"); CloseIndex();
            }
            return;
        }
        // Bewegung: Zwischenbilder von Seitenwechsel, Startseiten-Reiter und Designwechsel
        if (only.Split(',', ' ').Contains("motion"))
        {
            Ui.Motion.ForceInTest = true;
            await Wait(1);
            async Task Seq(string name, Action act, params int[] ms)
            {
                act();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                foreach (var t in ms)
                {
                    while (sw.ElapsedMilliseconds < t) await Task.Delay(5);
                    // erst ein Bild rendern lassen, sonst zeigt die Aufnahme den Stand von vor der letzten Aufnahme
                    var tcs = new TaskCompletionSource();
                    EventHandler h = null; h = (_, _) => { CompositionTarget.Rendering -= h; tcs.TrySetResult(); };
                    CompositionTarget.Rendering += h;
                    await tcs.Task; await Task.Delay(1);
                    Shot($"{name}_{sw.ElapsedMilliseconds:0000}");
                }
            }
            await Seq("m1_prime", () => NavPrime.IsChecked = true, 60, 160, 320, 600, 1200);
            await Seq("m2_home", () => NavHome.IsChecked = true, 80, 250, 500, 1200);
            await Seq("m3_tabsim", () => HomeTabSim.IsChecked = true, 80, 250, 600);
            NavSettings.IsChecked = true; await Wait(1.5);
            await Seq("m4_theme", () => SetThemeAnimated(Ui.Theme.Labor, new Point(600, 400)), 100, 300, 600, 1100);
            await Seq("m5_bh", () => NavBh.IsChecked = true, 100, 300, 700);
            NavHome.IsChecked = true; await Wait(1.5);
            await Seq("m6_intro", PlayIntro, 300, 1000, 2100, 2500, 3300);
            return;
        }
        // Diagnose: woher die Farben eines Fluent-Reglers kommen
        if (only.Split(',', ' ').Contains("reskeys"))
        {
            NavPrime.IsChecked = true; await Wait(1);
            void Walk(DependencyObject o, int d)
            {
                string info = o.GetType().Name;
                foreach (var dp in new[] { System.Windows.Shapes.Shape.FillProperty, System.Windows.Controls.Border.BackgroundProperty, System.Windows.Controls.Control.BackgroundProperty })
                {
                    if (o.GetValue(dp) is SolidColorBrush b)
                    {
                        var src = DependencyPropertyHelper.GetValueSource(o, dp);
                        var le = o.ReadLocalValue(dp);
                        info += $" {dp.Name}={b.Color} src={src.BaseValueSource} expr={src.IsExpression} local={le?.GetType().Name}";
                    }
                }
                App.TestLog(new string(' ', d * 2) + info);
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i), d + 1);
            }
            Walk(SlThreads, 0);
            var dicts = new List<ResourceDictionary>();
            void Col(ResourceDictionary d) { foreach (var m in d.MergedDictionaries) { dicts.Add(m); Col(m); } }
            Col(Application.Current.Resources);
            foreach (var d in dicts)
            {
                App.TestLog($"DICT {d.Source} keys={d.Keys.Count}");
                foreach (var k in d.Keys) { object v; try { v = d[k]; } catch { continue; } if (v is SolidColorBrush b && b.Color.B > 0xB0 && b.Color.R < 0x80) App.TestLog($"   {k} ({k.GetType().Name}) = {b.Color}"); if (v is Color c && c.B > 0xB0 && c.R < 0x80) App.TestLog($"   C {k} = {c}"); }
            }
            return;
        }
        // Leerlauf-Kosten je Seite: Prozess-CPU-Zeit und GPU-Last Ã¼ber 4 s
        if (only.Split(',', ' ').Contains("idle"))
        {
            var pr = System.Diagnostics.Process.GetCurrentProcess();
            foreach (var b in new[] { NavHome, NavPrime, NavAi, NavDisk, NavRam, NavBh, NavStar, NavSolar, NavMath, NavCheck, NavBoard, NavTest, NavSettings })
            {
                b.IsChecked = true; await Wait(2);
                pr.Refresh(); var c0 = pr.TotalProcessorTime; var t0 = DateTime.UtcNow;
                double gl = 0; int n = 0;
                for (int i = 0; i < 8; i++) { await Wait(0.5); if (Core.SensorHub.Instance.Latest.GpuLoad is double g) { gl += g; n++; } }
                pr.Refresh();
                double cpu = (pr.TotalProcessorTime - c0).TotalSeconds / (DateTime.UtcNow - t0).TotalSeconds * 100 / Environment.ProcessorCount;
                App.TestLog($"Leerlauf {b.Name,-9} CPU {cpu,5:0.0} %  GPU {(n > 0 ? gl / n : -1),5:0} %");
            }
            return;
        }
        if (only.Contains("nb"))
        {
            NavMath.IsChecked = true; MtNBody.IsChecked = true; await Wait(0.5);
            CbNbScene.SelectedIndex = 1; CbNBodyN.SelectedIndex = 3; CbNBodySec.SelectedIndex = 0;
            MathStart_Click(null, null);
            await Wait(6); Shot("nb1_auto");
            VisNBody.AutoRotate = false; VisNBody.Distance = 10; VisNBody.Pitch = 0.35; await Wait(1.5); Shot("nb2_nah");
            for (int i = 0; i < 12; i++) { VisNBody.Yaw += 0.03; await Task.Delay(20); }
            Shot("nb3_schlieren");
            CbNbColor.SelectedIndex = 1; await Wait(1); Shot("nb4_tempo");
            CbNbColor.SelectedIndex = 0;
            await Until(() => _mathTask == null); Shot("nb5_fertig");
        }
        if (only.Contains("bhtest"))
        {
            // Vollbild-Test in einem kleinen Fenster oben links (sonst wird der ganze Bildschirm belegt)
            NavBh.IsChecked = true; await Wait(0.8);
            BhStartTest(only.Contains("stress"), new Rect(0, 0, 960, 540));
            for (int i = 0; i < 20 && _bhTestThread != null; i++)
            {
                await Wait(5);
                var sn = Core.SensorHub.Instance.Latest;
                App.TestLog($"Test: {Singularity.SingWindow.Status} | GPU {sn.GpuPower} W, Last {sn.GpuLoad} %, Takt {sn.GpuClock} MHz, {sn.GpuTemp} Â°C");
                if (only.Contains("stress") && i == 5) BhStop_Click(null, null);
            }
            await Until(() => _bhTestThread == null); Shot("bt_fertig");
            App.TestLog("Ergebnis: " + BhStatus.Text + " | " + BhCheck.Text);
        }
        if (only.Split(',', ' ').Contains("ram"))
        {
            NavRam.IsChecked = true; await Wait(0.8); Shot("r0_bereit");
            CbRamDensity.SelectedIndex = 1; CbRamFraction.SelectedIndex = 0;
            RamStart_Click(null, null);
            await Wait(2.5); Shot("r1_lesen");
            await Wait(7); Shot("r2_kopieren");
            await Wait(4); Shot("r3_latenz");
            await Wait(12); Shot("r4_dichte");
            RamStop_Click(null, null);
            await Until(() => _ramThread == null); Shot("r5_fertig");
            App.TestLog($"RAM: {RamStatus.Text} | {RmCheck.Text.Replace('\n', ' ')}");
            NavBoard.IsChecked = true; BkRam.IsChecked = true; await Wait(0.6); Shot("r6_bestenliste");
        }
        if (only.Contains("bhgui"))
        {
            NavBh.IsChecked = true; await Wait(0.8);
            BhStart();
            for (int i = 0; i < 4; i++)
            {
                await Wait(5);
                var sn = Core.SensorHub.Instance.Latest;
                App.TestLog($"GUI Erkunden: {BhOverlay.Text.Replace('\n', ' ')} | GPU {sn.GpuPower} W, Last {sn.GpuLoad} %, Takt {sn.GpuClock} MHz");
            }
            Shot("g1_erkunden");
            _bhStop = true; await Until(() => _bhThread == null);
        }
        if (only.Contains("bh2"))
        {
            NavBh.IsChecked = true; await Wait(0.8);
            BhStart();
            await Wait(8); Shot("b1_standard");
            BhPresetGargantua_Click(null, null); await Wait(5); Shot("b2_gargantua");
            BhPresetStd_Click(null, null);
            BhShower_Click(null, null); await Wait(6); Shot("b3_meteore");
            BhMeteorClear_Click(null, null);
            CkBhJet.IsChecked = true; BhSetting_Changed(CkBhJet, null); await Wait(4); Shot("b4_jets");
            CbBhRender.SelectedIndex = 0; BhRender_Click(null, null);
            await Wait(1);
            await Until(() => !_bhRenderBusy); Shot("b5_render_fertig");
            App.TestLog("Render: " + BhRenderInfo.Text);
            _bhStop = true; await Until(() => _bhThread == null);
        }
        if (only.Contains("diskvis"))
        {
            // DatentrÃ¤ger-Darstellung: kleinste Testdatei, je Phase eine Aufnahme; danach die anderen Laufwerke im Ruhezustand
            NavDisk.IsChecked = true; CbDiskSize.SelectedIndex = 0; CbDiskSec.SelectedIndex = 0; await Wait(2.5);
            Shot("k0_bereit");
            DiskStart_Click(null, null);
            await Wait(1.5); Shot("k1_seq_schreiben");
            await Wait(3); Shot("k2_seq_lesen");
            await Wait(3); Shot("k3_rnd_q32");
            await Wait(6.5); Shot("k4_rnd_q1");
            await Until(() => _diskThread == null); Shot("k5_fertig");
            for (int i = 0; i < CbDiskDrive.Items.Count; i++) { CbDiskDrive.SelectedIndex = i; await Wait(3); Shot($"k6_laufwerk{i}"); }
        }
        if (only.Contains("sysvis"))
        {
            NavCheck.IsChecked = true; await Wait(4); Shot("s0_plan");
            CheckStart_Click(null, null);
            await Wait(6); Shot("s1_laeuft");
            await Until(() => _checkTask == null); await Wait(0.5); Shot("s2_fertig");
            App.TestLog("Systemcheck: " + CheckStatus.Text);
        }
        if (only.Contains("drag"))
        {
            // Ziehen simulieren: Griff-Ereignisse wie bei einer echten Mausbewegung, Breite vorher/nachher protokollieren
            NavBh.IsChecked = true; await Wait(1);
            static IEnumerable<System.Windows.Controls.GridSplitter> Splitters(DependencyObject r)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(r); i++)
                {
                    var c = VisualTreeHelper.GetChild(r, i);
                    if (c is System.Windows.Controls.GridSplitter g) yield return g;
                    foreach (var x in Splitters(c)) yield return x;
                }
            }
            foreach (var sp in Splitters(this).ToList())
            {
                if (!sp.IsVisible) continue;
                double before = BhSettingsCard.ActualWidth, side = SideCol.ActualWidth, charts = BhCharts.ActualHeight;
                bool hit = sp.InputHitTest(new Point(sp.ActualWidth / 2, sp.ActualHeight / 2)) != null;
                bool cols = sp.ResizeDirection == System.Windows.Controls.GridResizeDirection.Columns;
                sp.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0));
                sp.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(cols ? 60 : 0, cols ? 0 : -60));
                sp.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(cols ? 60 : 0, cols ? 0 : -60, false));
                await Wait(0.4);
                App.TestLog($"Griff {(cols ? "Spalten" : "Zeilen")} {sp.ActualWidth:0}Ã—{sp.ActualHeight:0} trifft Maus: {hit} Â· Einstellungen {before:0}â†’{BhSettingsCard.ActualWidth:0} Â· Navigation {side:0}â†’{SideCol.ActualWidth:0} Â· Diagramme {charts:0}â†’{BhCharts.ActualHeight:0}");
            }
            Shot("d1_gezogen");
        }
        if (only.Contains("layout"))
        {
            // Leisten einklappen, aufnehmen, wieder zurÃ¼cksetzen (layout.json bleibt wie vorher)
            NavBh.IsChecked = true; await Wait(1); Shot("l0_normal");
            SideToggle_Click(null, null); TelToggle_Click(null, null); await Wait(0.8);
            foreach (var b in FindButtons(PageBh)) if (b.ToolTip as string is string tt && (tt.Contains("Einstellungen") || tt.Contains("Leiste"))) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Wait(0.8); Shot("l1_eingeklappt");
            foreach (var b in FindButtons(PageBh)) if (b.ToolTip as string is string tt && (tt.Contains("Einstellungen") || tt.Contains("Leiste"))) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            SideToggle_Click(null, null); TelToggle_Click(null, null); await Wait(0.8); Shot("l2_zurueck");
        }
        if (only.Contains("memvis"))
        {
            // Darstellung der Arbeitsspeicher-Seite mit Beispielwerten (ohne echten Test)
            NavRam.IsChecked = true; await Wait(0.8);
            VisMem.Running = true; VisMem.Stage = Core.RamBench.Stage.Read; VisMem.GBps = 62; VisMem.Phase = "Lesen";
            await Wait(3); Shot("m1_lesen");
            VisMem.Stage = Core.RamBench.Stage.Copy; VisMem.GBps = 38; VisMem.Phase = "Kopieren"; await Wait(3); Shot("m2_kopieren");
            VisMem.Stage = Core.RamBench.Stage.Latency; VisMem.LatencyNs = 72; VisMem.Phase = "Latenz"; await Wait(3); Shot("m3_latenz");
            var bl = new byte[300]; for (int i = 0; i < bl.Length; i++) bl[i] = (byte)(i < 140 ? 2 : i < 220 ? 1 : 0); bl[77] = 3;
            VisMem.Stage = Core.RamBench.Stage.Density; VisMem.Blocks = bl; VisMem.DensityBytes = 19_200_000_000; VisMem.Phase = "Dichte-Test"; VisMem.Errors = 1;
            await Wait(1.2); Shot("m4_dichte");
            VisMem.Running = false;
        }
        if (only.Contains("scenes"))
        {
            // Szenen: Riesenstern (rot, blau, spÃ¤ter Ablauf) und Pulsar â€“ OberflÃ¤che und Bild
            NavBh.IsChecked = true; await Wait(0.8);
            Shot("c0_seite");
            BhSceneGiant.IsChecked = true; await Wait(0.3);
            BhStart();
            await Wait(8); Shot("c1_rot");
            SlGiantProg.Value = 80; await Wait(6); Shot("c2_rot_spaghetti");
            BhGiantBlue.IsChecked = true; await Wait(7); Shot("c3_blau");
            BhScenePulsar.IsChecked = true; await Wait(7); Shot("c4_pulsar");
            BhFocusPolter.IsChecked = true; await Wait(6); Shot("c5_poltergeist");
            App.TestLog("Szenen: " + BhOverlay.Text.Replace('\n', ' '));
            _bhStop = true; await Until(() => _bhThread == null);
        }
        if (only.Contains("sync"))
        {
            NavMath.IsChecked = true; MtFib.IsChecked = true; FibTaskBig.IsChecked = true; FibViewSpiral.IsChecked = true; await Wait(0.5);
            CbFibN.SelectedIndex = 3;                                    // F(300 Mio.)
            MathStart_Click(null, null);
            await Wait(4); Shot("s1_fib_lauf");
            await Until(() => _mathTask == null); await Wait(1); Shot("s2_fib_ende");
            await Wait(2); Shot("s3_fib_ende_spaeter");
            MtCollatz.IsChecked = true; CbCollatzSec.SelectedIndex = 0; await Wait(0.5);
            MathStart_Click(null, null);
            await Wait(8); Shot("s4_collatz_lauf");
            await Until(() => _mathTask == null); await Wait(1); Shot("s5_collatz_ende");
            await Wait(2); Shot("s6_collatz_ende_spaeter");
        }
        if (only.Split(',', ' ').Contains("starflash"))
        {
            NavStar.IsChecked = true; await Wait(4);
            PageStar.ShotSet(1, 0.014);
            foreach (double f in new[] { 0.47, 0.49, 0.5, 0.505 }) { PageStar.ShotSeek(f); await Wait(5); Shot($"sf_{(int)(f * 1000)}"); }
        }
        if (only.Split(',', ' ').Contains("star"))
        {
            NavStar.IsChecked = true; await Wait(5);
            var pg = PageStar;
            foreach (var (m, name) in new[] { (1.0, "sonne"), (18.0, "beteigeuze"), (0.3, "rotzwerg"), (120.0, "pop3") })
            {
                pg.ShotSet(m, name == "pop3" ? 1e-5 : 0.014);
                foreach (double f in new[] { 0.3, 0.5, 0.7, 0.85, 0.97 }) { pg.ShotSeek(f); await Wait(2.5); Shot($"st_{name}_{(int)(f * 100):00}"); }
                if (name == "sonne") { pg.ShotSeek(0.3); pg.ShotCam(2.4, 0.3); await Wait(2.5); Shot("st_sonne_rueckseite"); pg.ShotCam(double.NaN, 0); }
            }
        }
        if (only.Split(',', ' ').Contains("wobble"))
        {
            // Bildfolge bei angehaltener Zeit und fester Kamera: alles, was sich jetzt noch bewegt, ist Wackeln/Flimmern
            NavStar.IsChecked = true; await Wait(5);
            var pg = PageStar;
            foreach (var (m, f, name) in new[] { (1.0, 0.3, "sonne"), (18.0, 0.5, "riese"), (1.0, 0.85, "nebel") })
            {
                pg.ShotSet(m, 0.014); pg.ShotSeek(f); pg.ShotCam(0.6, 0.22); await Wait(3);
                for (int i = 0; i < 6; i++) { Shot($"wb_{name}_{i}"); await Wait(0.3); }
                pg.ShotCam(double.NaN, 0);
            }
        }
        if (only.Split(',', ' ').Contains("home"))
        {
            NavHome.IsChecked = true; await Wait(9); Shot("h1_bench");
            HomeTabSim.IsChecked = true; await Wait(1.5); Shot("h2_sim");
            HomeTabSys.IsChecked = true; await Wait(1.5); Shot("h3_sys");
            HomeTabBench.IsChecked = true; NavPrime.IsChecked = true; await Wait(0.8); Shot("h4_prime");
        }
        if (only.Contains("pages"))
        {
            await Wait(1.5); Shot("p01_home");
            NavPrime.IsChecked = true; await Wait(0.6); Shot("p02_prime");
            NavAi.IsChecked = true; await Wait(0.6); Shot("p03_ai");
            NavMath.IsChecked = true; MtNBody.IsChecked = true; await Wait(0.6); Shot("p04_math");
            HelpMath_Click(null, null); await Wait(0.5); Shot("p05_help"); HelpOverlay.Visibility = Visibility.Collapsed;
            NavBh.IsChecked = true; await Wait(0.6); Shot("p06_bh");
            NavDisk.IsChecked = true; await Wait(0.6); Shot("p07_disk");
            NavCheck.IsChecked = true; await Wait(0.3);
            CheckStart_Click(null, null);
            await Until(() => _checkTask == null); Shot("p08_check");
            NavBoard.IsChecked = true; await Wait(0.6); Shot("p09_board");
            NavSettings.IsChecked = true; await Wait(0.6); Shot("p10_settings");
        }
        if (only.Contains("math"))
        {
            NavMath.IsChecked = true; MtPi.IsChecked = true; await Wait(0.5);
            CbPiDigits.SelectedIndex = PiSizes.Length - 1;                     // endlos
            MathStart_Click(null, null);
            await Wait(9); Shot("m1_pi_endlos");
            await Wait(12); Shot("m2_pi_endlos2");
            MathStop_Click(null, null); await Until(() => _mathTask == null); Shot("m3_pi_ende");
            MtFib.IsChecked = true; FibTaskBig.IsChecked = true; FibViewSpiral.IsChecked = true; await Wait(3); Shot("m4_fib_zoom");
            await Wait(2.2); Shot("m5_fib_zoom2");
            FibViewFlower.IsChecked = true; await Wait(2.5); Shot("m6_sonnenblume");
            FibViewSpiral.IsChecked = true;
            CbFibN.SelectedIndex = FibSizes.Length - 1;
            MathStart_Click(null, null); await Wait(12); Shot("m7_fib_endlos");
            MathStop_Click(null, null); await Until(() => _mathTask == null);
            MtCollatz.IsChecked = true; await Wait(3); Shot("m8_collatz_idle");
            CbCollatzSec.SelectedIndex = 0;
            MathStart_Click(null, null); await Wait(10); Shot("m9_collatz_live");
            await Until(() => _mathTask == null); Shot("m10_collatz_fertig");
        }
    }

}

public static class IconMaker
{
    /// <summary>Rendert das Ï€-Logo in mehreren GrÃ¶ÃŸen und schreibt eine .ico-Datei (PNG-EintrÃ¤ge).</summary>
    public static void Write(string path)
    {
        var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
        var pngs = new List<byte[]>();
        foreach (int s in sizes)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var grad = new LinearGradientBrush(Color.FromRgb(0x2F, 0x9B, 0xFF), Color.FromRgb(0x00, 0x68, 0xB5), 45);
                double r = s * 0.22;
                dc.DrawRoundedRectangle(grad, null, new Rect(0, 0, s, s), r, r);
                var ft = new FormattedText("Ï€", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), s * 0.72, Brushes.White, 1.0);
                dc.DrawText(ft, new Point((s - ft.Width) / 2, (s - ft.Height) / 2 - s * 0.06));
            }
            var bmp = new RenderTargetBitmap(s, s, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            pngs.Add(ms.ToArray());
        }
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}

