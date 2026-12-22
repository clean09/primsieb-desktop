using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PrimSieb.Core;
using PrimSieb.MathLab;
using PrimSieb.Ui;

namespace PrimSieb;

/// <summary>Singularität: Laser-Modus (Lichtbahn in gekrümmter Raumzeit), Voreinstellungen, Vollbild.</summary>
public partial class MainWindow
{
    bool _laser;
    Point? _laserAim;
    Geodesic.Path _laserPath;
    readonly List<Geodesic.Path> _laserFrozen = new();
    static readonly Color[] LaserColors =
        { Color.FromRgb(0xFF, 0x3B, 0x30), Color.FromRgb(0x30, 0xFF, 0x7A), Color.FromRgb(0x3D, 0xA5, 0xFF), Color.FromRgb(0xFF, 0x3D, 0xE0), Color.FromRgb(0xFF, 0xD6, 0x3D) };
    FullscreenHost _bhFull, _nbFull;

    // ------------------------------------------------------------ Voreinstellungen
    void BhPresetStd_Click(object sender, RoutedEventArgs e)
    {
        if (CbBhSs == null || CbBhSs.Items.Count == 0) return;           // beim Laden der Oberfläche
        _bhApplyingPreset = true;
        BhSchwarz.IsChecked = true; CkBhDoppler.IsChecked = true; CkBhBloom.IsChecked = true; CkBhJet.IsChecked = false;
        SlBhTemp.Value = 6200; SlBhExp.Value = 0.85; if (SlBhThick != null) SlBhThick.Value = 1;
        var s = _bhSet; s.Distance = 28; s.Pitch = 0.16; s.Yaw = 0.6; s.Fov = 55;
        _bhApplyingPreset = false;
        BhPresetStd.IsChecked = true;
        BhSetting_Changed(null, null);
    }

    void BhPresetGargantua_Click(object sender, RoutedEventArgs e)
    {
        if (CbBhSs == null || CbBhSs.Items.Count == 0) return;
        // Interstellar: a/M ≈ 0,999, im Film ohne Doppler/Rotverschiebung, warm-weiße dünne Scheibe, fast seitlicher Blick
        _bhApplyingPreset = true;
        BhKerr.IsChecked = true; SlBhSpin.Value = 0.999;
        CkBhDoppler.IsChecked = false; CkBhBloom.IsChecked = true; CkBhJet.IsChecked = false;
        // Interstellar: dünne, weite Scheibe, Teleobjektiv knapp über der Scheibenebene → der Schatten beherrscht das Bild
        SlBhTemp.Value = 6500; SlBhExp.Value = 1.25; if (SlBhThick != null) SlBhThick.Value = 0.3;
        var s = _bhSet; s.Distance = 26; s.Pitch = 0.10; s.Yaw = 0.6; s.Fov = 34;
        _bhApplyingPreset = false;
        BhPresetGarg.IsChecked = true;
        BhSetting_Changed(null, null);
    }

    // ------------------------------------------------------------ Kamera wie im Renderer
    (double[] pos, double[] f, double[] r, double[] u, double tanHalf) BhCamera()
    {
        var s = _bhSet;
        double cp = Math.Cos(s.Pitch), sp = Math.Sin(s.Pitch);
        var pos = new[] { s.Distance * cp * Math.Cos(s.Yaw), s.Distance * sp, s.Distance * cp * Math.Sin(s.Yaw) };
        double l = Math.Sqrt(pos[0] * pos[0] + pos[1] * pos[1] + pos[2] * pos[2]);
        var f = new[] { -pos[0] / l, -pos[1] / l, -pos[2] / l };
        var r = new[] { -f[2], 0.0, f[0] };
        double rl = Math.Sqrt(r[0] * r[0] + r[2] * r[2]); r[0] /= rl; r[2] /= rl;
        var u = new[] { r[1] * f[2] - r[2] * f[1], r[2] * f[0] - r[0] * f[2], r[0] * f[1] - r[1] * f[0] };
        return (pos, f, r, u, Math.Tan(s.Fov * Math.PI / 360));
    }

    /// <summary>Wo liegt das gerenderte Bild innerhalb der Ansicht (Stretch = Uniform)?</summary>
    (double ox, double oy, double dw, double dh) BhImageRect()
    {
        double cw = BhViewBorder.ActualWidth, ch = BhViewBorder.ActualHeight;
        double W = Math.Max(1, _bhFw), H = Math.Max(1, _bhFh);
        double sc = Math.Min(cw / W, ch / H);
        return ((cw - W * sc) / 2, (ch - H * sc) / 2, W * sc, H * sc);
    }

    Point? Project(double x, double y, double z)
    {
        var (pos, f, r, u, th) = BhCamera();
        var (ox, oy, dw, dh) = BhImageRect();
        double aspect = dw / Math.Max(1, dh);
        double rx = x - pos[0], ry = y - pos[1], rz = z - pos[2];
        double depth = rx * f[0] + ry * f[1] + rz * f[2];
        if (depth < 0.05) return null;
        double sx = (rx * r[0] + ry * r[1] + rz * r[2]) / depth / (th * aspect);
        double sy = (rx * u[0] + ry * u[1] + rz * u[2]) / depth / th;
        if (Math.Abs(sx) > 20 || Math.Abs(sy) > 20) return null;
        return new Point(ox + (sx + 1) / 2 * dw, oy + (1 - sy) / 2 * dh);
    }

    // ------------------------------------------------------------ Laser
    void BhLaser_Click(object sender, RoutedEventArgs e)
    {
        _laser = !_laser;
        if (_laser && _meteorMode) BhMeteor_Click(null, null);
        BtnBhLaser.Background = _laser ? new SolidColorBrush(Color.FromRgb(0xB3, 0x26, 0x1E)) : (Brush)FindResource("Card2");
        BtnBhLaser.Content = _laser ? "Laser an" : "Laser";
        BhViewBorder.Cursor = _laser ? Cursors.Cross : Cursors.SizeAll;
        BhLaserInfoBox.Visibility = _laser ? Visibility.Visible : Visibility.Collapsed;
        BhLaserInfo.Text = "Maus bewegen = zielen · Klick = Strahl festhalten · Entf = löschen · rechte Maustaste = drehen";
        if (!_laser) { _laserPath = null; }
        BhDrawLaser();
    }

    /// <summary>Strahl vom „Werfer“ (unten rechts vor der Kamera) zum Punkt unter der Maus in Loch-Entfernung.</summary>
    (double[] o, double[] dir) BhAimRay(Point p)
    {
        var (pos, f, r, u, th) = BhCamera();
        var (ox, oy, dw, dh) = BhImageRect();
        double aspect = dw / Math.Max(1, dh);
        double nx = (p.X - ox) / dw * 2 - 1, ny = 1 - (p.Y - oy) / dh * 2;
        var d = new double[3];
        for (int i = 0; i < 3; i++) d[i] = f[i] + nx * th * aspect * r[i] + ny * th * u[i];
        double D = _bhSet.Distance;
        double depth = 0.22 * D;
        var o = new double[3];
        for (int i = 0; i < 3; i++) o[i] = pos[i] + depth * (f[i] + 0.78 * th * aspect * r[i] - 0.72 * th * u[i]);
        var dir = new double[3];
        double dl = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        for (int i = 0; i < 3; i++) dir[i] = pos[i] + d[i] / dl * D - o[i];
        return (o, dir);
    }

    void BhLaserAim(Point p)
    {
        _laserAim = p;
        var (pos, f, r, u, th) = BhCamera();
        var (ox, oy, dw, dh) = BhImageRect();
        double aspect = dw / Math.Max(1, dh);
        double nx = (p.X - ox) / dw * 2 - 1, ny = 1 - (p.Y - oy) / dh * 2;
        var d = new double[3];
        for (int i = 0; i < 3; i++) d[i] = f[i] + nx * th * aspect * r[i] + ny * th * u[i];
        double D = _bhSet.Distance;
        // Laser sitzt unten rechts im Bild, ein Stück vor der Kamera, und zielt auf den Punkt unter der Maus in Loch-Entfernung
        double depth = 0.22 * D;
        var o = new double[3];
        for (int i = 0; i < 3; i++) o[i] = pos[i] + depth * (f[i] + 0.78 * th * aspect * r[i] - 0.72 * th * u[i]);
        var dir = new double[3];
        double dl = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        for (int i = 0; i < 3; i++) dir[i] = pos[i] + d[i] / dl * D - o[i];
        double chi = BhKerr.IsChecked == true ? SlBhSpin.Value : 0;
        _laserPath = Geodesic.Trace(o, dir, chi);
        _laserPath.Impact = ImpactFromCenter(o, dir);
        BhLaserInfo.Text = LaserText(_laserPath, chi);
        BhDrawLaser();
    }

    static double ImpactFromCenter(double[] o, double[] dir)
    {
        double l = Math.Sqrt(dir[0] * dir[0] + dir[1] * dir[1] + dir[2] * dir[2]);
        double cx = o[1] * dir[2] - o[2] * dir[1], cy = o[2] * dir[0] - o[0] * dir[2], cz = o[0] * dir[1] - o[1] * dir[0];
        return Math.Sqrt(cx * cx + cy * cy + cz * cz) / l;
    }

    static string LaserText(Geodesic.Path p, double chi)
    {
        string crit = chi < 1e-4 ? "Photonensphäre: 2,60 r_s" : $"kritisch: {PrimSieb.Singularity.SingScene.CriticalB(chi).pro:0.00}–{PrimSieb.Singularity.SingScene.CriticalB(chi).retro:0.00} r_s";
        string fate = p.Fate switch
        {
            0 => $"vom Ereignishorizont verschluckt nach {p.Orbits:0.00} Umläufen",
            1 => $"entkommt · abgelenkt um {p.Deflection:0.0}°" + (p.Orbits > 0.4 ? $" · {p.Orbits:0.00} Umläufe" : ""),
            _ => $"kreist nahe der Photonensphäre ({p.Orbits:0.0} Umläufe)",
        };
        return $"Stoßparameter b = {p.Impact:0.00} r_s ({crit})  →  {fate}   ·   nächster Abstand {p.ClosestR:0.00} r_s";
    }

    void BhLaserFreeze()
    {
        if (_laserPath == null) return;
        _laserFrozen.Add(_laserPath);
        if (_laserFrozen.Count > 10) _laserFrozen.RemoveAt(0);
        BhDrawLaser();
    }

    void BhLaserKeys(KeyEventArgs e)
    {
        if (e.Key == Key.Delete || e.Key == Key.Back) { _laserFrozen.Clear(); BhDrawLaser(); e.Handled = true; }
    }

    void BhDrawLaser()
    {
        BhLaserCanvas.Children.Clear();
        if (!_laser) return;
        int ci = 1;
        foreach (var p in _laserFrozen) DrawBeam(p, LaserColors[ci++ % LaserColors.Length], 0.75);
        if (_laserPath != null) DrawBeam(_laserPath, LaserColors[0], 1.0);
    }

    /// <summary>
    /// Sichtbarkeit eines Laserpunkts von der Kamera aus (gerade Sichtlinie): 0 = frei, 1 = hinter der leuchtenden Scheibe
    /// (nur schwach durchscheinend), 2 = verdeckt – hinter dem Schatten des Lochs oder einem Stern/Planeten.
    /// </summary>
    int Visibility3(double[] cam, double x, double y, double z)
    {
        double dx = x - cam[0], dy = y - cam[1], dz = z - cam[2], L2 = dx * dx + dy * dy + dz * dz;
        if (L2 < 1e-9) return 0;
        var look = _bhLook;
        // Schatten: scheinbarer Radius ≈ kritischer Stoßparameter 2,6 r_s – nur, wenn der Punkt dahinter liegt
        double t = -(cam[0] * dx + cam[1] * dy + cam[2] * dz) / L2;
        if (look.Mode != PrimSieb.Singularity.SingScene.ModePulsar && t > 0 && t < 1)
        {
            double cx = cam[0] + t * dx, cy = cam[1] + t * dy, cz = cam[2] + t * dz;
            if (cx * cx + cy * cy + cz * cz < 2.6 * 2.6) return 2;
        }
        foreach (var (ox, oy, oz, r) in _occluders)
        {
            double tt = ((ox - cam[0]) * dx + (oy - cam[1]) * dy + (oz - cam[2]) * dz) / L2;
            if (tt <= 0 || tt >= 1) continue;
            double px = cam[0] + tt * dx - ox, py = cam[1] + tt * dy - oy, pz = cam[2] + tt * dz - oz;
            if (px * px + py * py + pz * pz < r * r) return 2;
        }
        // Scheibe: Sichtlinie kreuzt die Ebene y = 0 zwischen innerster Bahn und Außenrand
        if (look.Disk && look.Mode != PrimSieb.Singularity.SingScene.ModePulsar && cam[1] * y < 0)
        {
            double tc = cam[1] / (cam[1] - y);
            double rx = cam[0] + tc * dx, rz = cam[2] + tc * dz, rr = Math.Sqrt(rx * rx + rz * rz);
            double rin = PrimSieb.Singularity.SingScene.Isco(look.Spin);
            double rout = look.Mode == PrimSieb.Singularity.SingScene.ModeGiant ? _giant.DiskOuter : look.DiskOuter;
            if (rr > rin && rr < rout) return 1;
        }
        return 0;
    }

    void DrawBeam(Geodesic.Path path, Color c, double opacity)
    {
        var (cam, _, _, _, _) = BhCamera();
        // in Stücke gleicher Sichtbarkeit zerlegen (an Übergängen überlappend, damit keine Lücke entsteht)
        var segs = new List<(PointCollection pts, int vis)>();
        PointCollection cur = null; int curVis = -1; Point? last = null; int lastVis = 0;
        foreach (var (x, y, z) in path.Points)
        {
            var pt = Project(x, y, z);
            if (pt == null) { cur = null; last = null; continue; }
            int v = Visibility3(cam, x, y, z);
            if (cur == null || v != curVis)
            {
                cur = new PointCollection();
                if (last != null) cur.Add(last.Value);
                segs.Add((cur, v)); curVis = v;
            }
            cur.Add(pt.Value);
            last = pt; lastVis = v;
        }
        foreach (var (seg, vis) in segs)
        {
            if (seg.Count < 2 || vis == 2) continue;
            double op = vis == 1 ? opacity * 0.22 : opacity;
            BhLaserCanvas.Children.Add(new Polyline
            {
                Points = seg, Stroke = new SolidColorBrush(Color.FromArgb(0x90, c.R, c.G, c.B)), StrokeThickness = 7, Opacity = op,
                StrokeLineJoin = PenLineJoin.Round, Effect = new BlurEffect { Radius = 8 },
            });
            BhLaserCanvas.Children.Add(new Polyline
            {
                Points = seg, Stroke = new SolidColorBrush(Color.FromRgb((byte)((c.R + 255) / 2), (byte)((c.G + 255) / 2), (byte)((c.B + 255) / 2))),
                StrokeThickness = 1.8, Opacity = op, StrokeLineJoin = PenLineJoin.Round,
            });
        }
        // Endpunkt: Blitz am Horizont (nur wenn sichtbar)
        if (path.Fate == 0 && last != null && lastVis != 2)
        {
            var e = last.Value;
            var flash = new Ellipse { Width = 22, Height = 22, Fill = new RadialGradientBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), Color.FromArgb(0, c.R, c.G, c.B)), Opacity = lastVis == 1 ? opacity * 0.3 : opacity };
            Canvas.SetLeft(flash, e.X - 11); Canvas.SetTop(flash, e.Y - 11);
            BhLaserCanvas.Children.Add(flash);
        }
    }

    // ------------------------------------------------------------ Vollbild
    void BhFullscreen_Click(object sender, RoutedEventArgs e)
    {
        if (_bhFull != null) { _bhFull.Close(); return; }
        var tools = new List<FrameworkElement>
        {
            FullscreenHost.MakeButton("", "Erkunden / Stopp", () => { if (BhRunning) BhStop_Click(null, null); else BhStart(); }),
            FullscreenHost.MakeButton("", "Laser", () => BhLaser_Click(null, null)),
            FullscreenHost.MakeButton("", "Meteor", () => BhMeteor_Click(null, null)),
            FullscreenHost.MakeButton(null, "Schauer", () => BhShower_Click(null, null)),
        };
        _bhFull = FullscreenHost.Show(BhViewBorder, this, BhLaserKeys, BhSettingsCard, tools);
        _bhFull.Closed += (_, _) => { _bhFull = null; BhViewBorder.Focus(); };
    }

    void BhView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (BhRunning && !BhTesting && CbBhRes.SelectedIndex == 0) { BhApplyResolution(); _bhCamMoved = true; }
        BhDrawLaser();
    }

    void NbFullscreen_Click(object sender, RoutedEventArgs e)
    {
        if (_nbFull != null) { _nbFull.Close(); return; }
        var tools = new List<FrameworkElement>
        {
            FullscreenHost.MakeButton("", "Start / Stopp", () => { if (_mathTask != null) MathStop_Click(null, null); else MathStart_Click(null, null); }),
        };
        _nbFull = FullscreenHost.Show(NbHost, this, null, MathSettingsCard, tools);
        _nbFull.Closed += (_, _) => _nbFull = null;
    }
}
