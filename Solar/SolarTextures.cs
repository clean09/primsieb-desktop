using System.IO.Compression;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrimSieb.Solar;

/// <summary>
/// Echte Daten für das Sonnensystem (eingebettet, siehe Solar/Daten):
///  • Oberflächenkarten der Planeten und des Mondes (Solar System Scope, CC BY 4.0, nach NASA-Daten) – Texturarray 2048 × 1024
///  • Milchstraßen-Panorama in galaktischen Koordinaten (gleiche Quelle) – 4096 × 2048
///  • Yale Bright Star Catalogue, 5. Ausgabe (≈ 9 100 Sterne: Ort J2000, V-Helligkeit, B−V-Farbe)
/// Alles einmal geladen (≈ 1 s, im Hintergrund), mit Mipmaps (sonst flimmern kleine Planeten).
/// </summary>
public sealed class SolarTextures
{
    public const int W = 2048, H = 1024, SkyW = 4096, SkyH = 2048;
    /// <summary>Ebenen des Texturarrays.</summary>
    public static readonly string[] Slices =
    {
        "2k_mercury.jpg", "2k_venus_surface.jpg", "2k_venus_atmosphere.jpg", "2k_earth_daymap.jpg", "2k_earth_nightmap.jpg", "2k_earth_clouds.jpg",
        "2k_moon.jpg", "2k_mars.jpg", "2k_jupiter.jpg", "2k_saturn.jpg", "2k_uranus.jpg", "2k_neptune.jpg", "2k_saturn_ring_alpha.png",
    };
    public const int Mercury = 0, VenusSurface = 1, VenusClouds = 2, EarthDay = 3, EarthNight = 4, EarthClouds = 5, Moon = 6, Mars = 7, Jupiter = 8, Saturn = 9,
                     Uranus = 10, Neptune = 11, SaturnRing = 12;

    /// <summary>Je Ebene alle Mip-Stufen (RGBA8, sRGB), dazu die mittlere lineare Helligkeit (für die Albedo).</summary>
    public byte[][][] Mips;
    public float[] MeanLum;
    public byte[][] SkyMips;
    public (Vector3 dir, float vmag, float bv)[] Stars = Array.Empty<(Vector3, float, float)>();

    static SolarTextures _inst; static readonly object _lk = new();
    static Task<SolarTextures> _task;
    /// <summary>Laden im Hintergrund anstoßen; null, solange noch nicht fertig (oder keine Daten eingebettet).</summary>
    public static SolarTextures TryGet()
    {
        lock (_lk)
        {
            _task ??= Task.Run(() => { try { return Load(); } catch { return null; } });
            return _task.IsCompleted ? _task.Result : null;
        }
    }
    public static SolarTextures Wait() { TryGet(); return _task.Result; }

    static Stream Res(string name) => typeof(SolarTextures).Assembly.GetManifestResourceStream("PrimSieb.Solar.Daten." + name);

    static SolarTextures Load()
    {
        var t = new SolarTextures { Mips = new byte[Slices.Length][][], MeanLum = new float[Slices.Length] };
        Parallel.For(0, Slices.Length, i =>
        {
            using var s = Res(Slices[i]);
            if (s == null) return;
            var px = Decode(s, W, H);
            t.MeanLum[i] = MeanLinearLum(px);
            t.Mips[i] = BuildMips(px, W, H);
        });
        using (var s = Res("8k_stars_milky_way.jpg")) if (s != null) t.SkyMips = BuildMips(Decode(s, SkyW, SkyH), SkyW, SkyH);
        t.Stars = LoadStars();
        return t.Mips.All(m => m == null) ? null : t;
    }

    /// <summary>Bild → RGBA8 in Zielgröße (WPF-Dekoder, hochwertig skaliert).</summary>
    static byte[] Decode(Stream s, int w, int h)
    {
        var frame = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        BitmapSource src = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        if (src.PixelWidth != w || src.PixelHeight != h)
            src = new TransformedBitmap(src, new ScaleTransform((double)w / src.PixelWidth, (double)h / src.PixelHeight));
        var bgra = new byte[w * h * 4];
        src.CopyPixels(bgra, w * 4, 0);
        for (int i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);    // → RGBA
        return bgra;
    }

    static float MeanLinearLum(byte[] px)
    {
        double s = 0; int n = 0;
        for (int i = 0; i < px.Length; i += 4 * 37) { s += 0.2126 * Lin(px[i]) + 0.7152 * Lin(px[i + 1]) + 0.0722 * Lin(px[i + 2]); n++; }
        return (float)(s / Math.Max(n, 1));
    }
    static double Lin(byte v) { double c = v / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }

    /// <summary>Mip-Kette per 2×2-Mittel (linear gemittelt, damit Kanten nicht dunkler werden).</summary>
    static byte[][] BuildMips(byte[] top, int w, int h)
    {
        var lut = new float[256]; for (int i = 0; i < 256; i++) lut[i] = (float)Lin((byte)i);
        static byte Enc(float c) { c = Math.Clamp(c, 0, 1); double v = c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055; return (byte)(v * 255 + 0.5); }
        var list = new List<byte[]> { top };
        var cur = top;
        while (w > 1 || h > 1)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var nx = new byte[nw * nh * 4]; var src = cur; int sw = w, sh = h;
            Parallel.For(0, nh, y =>
            {
                for (int x = 0; x < nw; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int x0 = Math.Min(2 * x, sw - 1), x1 = Math.Min(2 * x + 1, sw - 1), y0 = Math.Min(2 * y, sh - 1), y1 = Math.Min(2 * y + 1, sh - 1);
                        byte a = src[(y0 * sw + x0) * 4 + c], b = src[(y0 * sw + x1) * 4 + c], d = src[(y1 * sw + x0) * 4 + c], e = src[(y1 * sw + x1) * 4 + c];
                        nx[(y * nw + x) * 4 + c] = c == 3 ? (byte)((a + b + d + e + 2) / 4) : Enc((lut[a] + lut[b] + lut[d] + lut[e]) * 0.25f);
                    }
            });
            list.Add(nx); cur = nx; w = nw; h = nh;
        }
        return list.ToArray();
    }

    /// <summary>Yale Bright Star Catalogue (V/50): Spalten nach ReadMe – RA 76–83, Dec 84–90 (J2000), V 103–107, B−V 110–114.</summary>
    static (Vector3, float, float)[] LoadStars()
    {
        using var s = Res("bsc5_catalog.gz");
        if (s == null) return Array.Empty<(Vector3, float, float)>();
        using var z = new GZipStream(s, CompressionMode.Decompress);
        using var r = new StreamReader(z);
        var list = new List<(Vector3, float, float)>();
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        string l;
        while ((l = r.ReadLine()) != null)
        {
            if (l.Length < 107) continue;
            string F(int a, int b) => l.Substring(a - 1, b - a + 1).Trim();
            if (F(76, 77).Length == 0 || F(103, 107).Length == 0) continue;
            double ra = (int.Parse(F(76, 77)) + int.Parse(F(78, 79)) / 60.0 + double.Parse(F(80, 83), ic) / 3600) * 15;
            double dec = int.Parse(F(85, 86)) + int.Parse(F(87, 88)) / 60.0 + int.Parse(F(89, 90)) / 3600.0;
            if (l[83] == '-') dec = -dec;
            float v = float.Parse(F(103, 107), ic);
            float bv = l.Length >= 114 && float.TryParse(F(110, 114), System.Globalization.NumberStyles.Float, ic, out var b) ? b : 0.6f;
            list.Add((Astro.EqToEcl(ra, dec).ToShader(), v, bv));
        }
        return list.ToArray();
    }

    /// <summary>Farbtemperatur aus B−V (Ballesteros 2012).</summary>
    public static double TempFromBV(double bv) => 4600 * (1 / (0.92 * bv + 1.7) + 1 / (0.92 * bv + 0.62));
}
