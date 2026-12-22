using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrimSieb.Core;

namespace PrimSieb.Singularity;

/// <summary>
/// Der Test im eigenen Vollbildfenster (wie 3DMark): Win32-Fenster mit Swapchain, das fertige Bild wird direkt von der
/// Grafikkarte präsentiert (kein Umweg über die CPU). Läuft komplett auf einem eigenen Thread: Fenster, Renderer, HUD.
/// Benchmark = fester Kameraflug über 75 s, Punkte nach Bildern pro Sekunde. Stresstest = Flug in Schleife, Volllast.
/// </summary>
public sealed class SingWindow
{
    public sealed class Options
    {
        public int Width = 1920, Height = 1080;
        public bool Neural = true, Stress, Rt = true;
        public int Quality = 1, Samples = 2;
        public string PresetName = "Standard";
        public SingScene Look = new();
        public Rect Monitor;                             // Bildschirm in physischen Pixeln
    }

    public sealed class Result
    {
        public bool Completed, CheckOk;
        public string Error, Device = "", Neural = "", CheckText;
        public double Seconds, AvgFps, MinFps, Points, GigaSteps;
        public long Frames;
        public double? AvgGpuW, MaxGpuT;
        /// <summary>Letztes Bild des Flugs (BGRA) für die Vorschau im Programm.</summary>
        public byte[] Preview;
        public int PreviewW, PreviewH;
    }

    // ------------------------------------------------------------------------------------------------ Win32
    delegate IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG m, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int ShowCursor(bool show);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
    [DllImport("user32.dll")] static extern IntPtr LoadCursorW(IntPtr inst, IntPtr name);
    const uint WS_POPUP = 0x80000000, WS_VISIBLE = 0x10000000, WM_KEYDOWN = 0x0100, WM_CLOSE = 0x0010, WM_DESTROY = 0x0002, PM_REMOVE = 1;
    const int WS_EX_TOPMOST = 0x8, VK_ESCAPE = 0x1B, VK_SPACE = 0x20;

    static WndProc _proc;                                       // Delegat am Leben halten
    static volatile bool _abort;
    static bool _registered;

    public static volatile bool AbortRequested;
    /// <summary>Laufender Zustand für die Programmseite (Diagramme, Anzeige).</summary>
    public static volatile string Status = "";
    /// <summary>Akkretionsrate im Stresstest (0…1).</summary>
    public static double Accretion;

    /// <summary>Test in eigenem Thread starten; done wird auf diesem Thread aufgerufen.</summary>
    public static Thread Start(Options o, Action<Result> done)
    {
        var th = new Thread(() => done(Run(o))) { IsBackground = true, Name = "Singularität (Vollbild)" };
        th.SetApartmentState(ApartmentState.STA);                  // für das HUD (WPF-Zeichnung)
        th.Start();
        return th;
    }

    static IntPtr Proc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == WM_KEYDOWN && ((int)w == VK_ESCAPE)) { _abort = true; return IntPtr.Zero; }
        if (msg == WM_CLOSE) { _abort = true; return IntPtr.Zero; }
        return DefWindowProcW(h, msg, w, l);
    }

    static Result Run(Options o)
    {
        var res = new Result();
        IntPtr hwnd = IntPtr.Zero;
        SingRenderer r = null;
        SwapTarget swap = null;
        bool cursorHidden = false;
        _abort = false; AbortRequested = false;
        try
        {
            var inst = GetModuleHandleW(null);
            if (!_registered)
            {
                _proc = Proc;
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = inst,
                    hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512), lpszClassName = "PrimSiebSingularity",
                };
                RegisterClassExW(ref wc);
                _registered = true;
            }
            var m = o.Monitor.Width > 0 ? o.Monitor : new Rect(0, 0, o.Width, o.Height);
            hwnd = CreateWindowExW(WS_EX_TOPMOST, "PrimSiebSingularity", "PrimSieb – Singularität", WS_POPUP | WS_VISIBLE,
                                   (int)m.X, (int)m.Y, (int)m.Width, (int)m.Height, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            SetForegroundWindow(hwnd);
            ShowCursor(false); cursorHidden = true;
            Pump();

            r = new SingRenderer(-1, o.Rt);
            res.Device = r.AdapterName;
            (res.CheckOk, res.CheckText) = r.Check();
            r.Resize(o.Width, o.Height, o.Neural);
            res.Neural = r.NeuralActive ? r.NeuralInfo : "bikubisch";
            swap = r.CreateSwapChain(hwnd, r.OutW, r.OutH);

            var look = o.Look.Clone();
            look.Quality = o.Quality; look.Samples = o.Samples; look.Neural = o.Neural;
            look.FullLoad = o.Stress; look.FreezeParticles = false; look.Accumulate = 1;
            var demo = new SingDemo();
            var hud = new HudImage();
            var hudR = new HudRenderer(r.OutH);
            var clock = Stopwatch.StartNew();
            double lastHud = -1, lastSec = 0, minFps = double.MaxValue, runStart = 0, accretion = 0.2, maxClock = 0, lastAcc = 0, shownFps = 0;
            long frames = 0, secFrames = 0, steps = 0;
            SensorHub.Instance.BeginRecording();
            bool showResult = false; double resultUntil = 0;
            while (!_abort && !AbortRequested)
            {
                Pump();
                double t = clock.Elapsed.TotalSeconds;
                double demoT = o.Stress ? (t - runStart) % SingDemo.Length : t - runStart;
                if (!o.Stress && !showResult && demoT >= SingDemo.Length)
                {
                    // Ergebnis
                    res.Seconds = demoT; res.Frames = frames; res.AvgFps = frames / demoT; res.MinFps = minFps == double.MaxValue ? 0 : minFps;
                    res.Points = Math.Round(res.AvgFps * 100);
                    res.GigaSteps = steps / demoT / 1e9;
                    res.Completed = true;
                    var sens = SensorHub.Instance.EndRecording();
                    res.AvgGpuW = sens.gpuW; res.MaxGpuT = sens.gpuTmax;
                    showResult = true; resultUntil = t + 6;
                    try
                    {
                        var pv = new byte[r.OutW * r.OutH * 4];
                        var ps = demo.At(SingDemo.Length - 0.01, look, r); ps.FullLoad = false;
                        r.Render(ps, pv, swap); r.Render(ps, pv, swap);                 // Pipeline: zweites Bild liefert das erste zurück
                        res.Preview = pv; res.PreviewW = r.OutW; res.PreviewH = r.OutH;
                    }
                    catch { }
                }
                if (showResult && t >= resultUntil) break;
                var s = demo.At(showResult ? SingDemo.Length - 0.01 : demoT, look, r);
                if (showResult) s.FullLoad = false;
                if (o.Stress)
                {
                    // Volllast: gemessene Auslastung (Aktivität × Takt/Höchsttakt) = Akkretionsrate. Die Scheibe heizt sich auf
                    // (Shakura-Sunyaev: T ∝ ṁ^¼), an der „Eddington-Grenze“ zünden die Jets.
                    var sn = SensorHub.Instance.Latest;
                    double load = sn.GpuLoad is double gl ? gl / 100 : 1, clk = 1;
                    if (sn.GpuClock is double gc && gc > 0) { maxClock = Math.Max(maxClock, gc); clk = gc / maxClock; }
                    double dtA = Math.Clamp(t - lastAcc, 0, 0.2); lastAcc = t;
                    accretion += (Math.Clamp(load * clk, 0, 1) - accretion) * (1 - Math.Exp(-dtA / 1.5));
                    double x = Math.Clamp((accretion - 0.85) / 0.12, 0, 1);
                    s.Jet = Math.Max(s.Jet, 1.3 * x * x * (3 - 2 * x));
                    s.Temperature *= Math.Pow(Math.Max(0.25, accretion), 0.25);
                    Accretion = accretion;
                }
                if (t - lastHud >= 0.25)
                {
                    lastHud = t;
                    var sn = SensorHub.Instance.Latest;
                    double fps = shownFps;
                    hudR.Draw(hud, showResult ? null : SingDemo.ChapterAt(demoT), demoT, o, r, fps, sn, showResult ? res : null);
                    Status = $"{SingDemo.ChapterAt(demoT).Title} · {fps:0.0} FPS";
                }
                long st = r.Render(s, null, swap, hud);
                if (st > 0 && !showResult) steps += st;
                if (!showResult) { frames++; secFrames++; }
                if (t - lastSec >= 1.0)
                {
                    double f = secFrames / (t - lastSec);
                    shownFps = f;
                    if (t - runStart > 2 && !showResult) minFps = Math.Min(minFps, f);
                    lastSec = t; secFrames = 0;
                }
            }
            if (!res.Completed)
            {
                double el = clock.Elapsed.TotalSeconds - runStart;
                res.Seconds = el; res.Frames = frames; res.AvgFps = frames / Math.Max(el, 1e-3);
                var sens = SensorHub.Instance.EndRecording();
                res.AvgGpuW = sens.gpuW; res.MaxGpuT = sens.gpuTmax;
                res.GigaSteps = steps / Math.Max(el, 1e-3) / 1e9;
            }
        }
        catch (Exception ex) { res.Error = ex.Message; try { SensorHub.Instance.EndRecording(); } catch { } }
        finally
        {
            try { r?.Drain(); } catch { }
            swap?.Dispose();
            r?.Dispose();
            if (cursorHidden) ShowCursor(true);
            if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
            Pump();
            Status = "";
        }
        return res;
    }

    static void Pump()
    {
        while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE)) { TranslateMessage(ref msg); DispatchMessageW(ref msg); }
    }

    // ------------------------------------------------------------------------------------------------ HUD
    /// <summary>Zeichnet die Einblendung mit WPF in ein Bild (vormultipliziertes BGRA).</summary>
    sealed class HudRenderer
    {
        readonly double _k;
        readonly Typeface _face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        readonly Typeface _bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Brush Accent = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0x6B, 0xFF)));
        static readonly Brush White = Brushes.White, Sub = Frozen(new SolidColorBrush(Color.FromArgb(0xCC, 0xE8, 0xEC, 0xF5)));
        static readonly Brush Panel = Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0x05, 0x06, 0x0B)));
        static Brush Frozen(Brush b) { b.Freeze(); return b; }

        public HudRenderer(int outH) => _k = Math.Max(0.6, outH / 1080.0);

        FormattedText T(string s, double size, Brush b, bool bold = false, double maxW = 0)
        {
            var ft = new FormattedText(Loc.T(s), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? _bold : _face, size * _k, b, 1.0);
            if (maxW > 0) ft.MaxTextWidth = maxW;
            return ft;
        }

        public void Draw(HudImage hud, SingDemo.Chapter ch, double t, Options o, SingRenderer r, double fps, SensorSnapshot sn, Result result)
        {
            int w = (int)(760 * _k), h = (int)(result != null ? 250 * _k : 196 * _k);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                double p = 18 * _k;
                dc.DrawRoundedRectangle(Panel, null, new Rect(0, 0, w, h), 10 * _k, 10 * _k);
                dc.DrawRectangle(Accent, null, new Rect(0, 0, 4 * _k, h));
                if (result == null)
                {
                    int idx = Array.IndexOf(SingDemo.Chapters, ch) + 1;
                    dc.DrawText(T("SINGULARITÄT", 13, Accent, true), new Point(p, p * 0.8));
                    var head = T(o.Stress ? $"{Loc.T("Stresstest")} · {Loc.T(ch.Title)}" : $"{idx} / {SingDemo.Chapters.Length} · {Loc.T(ch.Title)}", 24, White, true);
                    dc.DrawText(head, new Point(p, p * 0.8 + 20 * _k));
                    dc.DrawText(T(Loc.T(ch.Caption), 13.5, Sub, false, w - 2 * p), new Point(p, p * 0.8 + 58 * _k));
                    string sens = (sn.GpuPower is double gw ? $" · GPU {gw:0} W" : "") + (sn.GpuTemp is double gt ? $" · {gt:0} °C" : "") + (sn.GpuClock is double gc ? $" · {gc:0} MHz" : "");
                    string mode = r.NeuralActive ? Loc.T($"intern {r.InW} × {r.InH}, KI-Hochskalierung") : Loc.T("nativ");
                    dc.DrawText(T($"{fps:0.0} FPS · {r.OutW} × {r.OutH} ({mode}) · {r.LastSamples} {Loc.T("Strahl(en)/Pixel")}{sens}", 13, White, false, w - 2 * p),
                        new Point(p, h - 52 * _k));
                    // Fortschritt
                    double fr = Math.Clamp(t / SingDemo.Length, 0, 1);
                    dc.DrawRoundedRectangle(Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF))), null, new Rect(p, h - 22 * _k, w - 2 * p, 5 * _k), 2.5 * _k, 2.5 * _k);
                    dc.DrawRoundedRectangle(Accent, null, new Rect(p, h - 22 * _k, (w - 2 * p) * fr, 5 * _k), 2.5 * _k, 2.5 * _k);
                }
                else
                {
                    dc.DrawText(T("SINGULARITÄT · ERGEBNIS", 13, Accent, true), new Point(p, p * 0.8));
                    dc.DrawText(T($"{result.Points:N0} {Loc.T("Punkte")}", 44, White, true), new Point(p, p * 0.8 + 22 * _k));
                    dc.DrawText(T($"Ø {result.AvgFps:0.0} FPS · {Loc.T("Minimum")} {result.MinFps:0.0} FPS · {Loc.T(o.PresetName)} ({r.OutW} × {r.OutH})", 15, White, false, w - 2 * p), new Point(p, p * 0.8 + 90 * _k));
                    dc.DrawText(T($"{result.GigaSteps:0.0} {Loc.T("Mrd. Geodäten-Schritte/s")} · {res(result)}", 13.5, Sub, false, w - 2 * p), new Point(p, p * 0.8 + 120 * _k));
                    dc.DrawText(T("Fenster schließt gleich – Esc beendet sofort.", 12.5, Sub), new Point(p, h - 34 * _k));
                    static string res(Result x) => (x.AvgGpuW is double gw ? $"GPU Ø {gw:0} W" : "") + (x.MaxGpuT is double gt ? $", max. {gt:0} °C" : "");
                }
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var px = new byte[w * h * 4];
            bmp.CopyPixels(px, w * 4, 0);
            hud.Pbgra = px; hud.W = w; hud.H = h; hud.X = (int)(28 * _k); hud.Y = (int)(28 * _k); hud.Version++;
        }
    }
}
