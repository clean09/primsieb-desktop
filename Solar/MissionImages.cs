using System.Windows.Media.Imaging;

namespace PrimSieb.Solar;

/// <summary>
/// Simulierte Aufnahmen je Missionsabschnitt (mit dem eigenen Renderer erzeugt: <c>--missionphotos</c>),
/// eingebettet als Solar/Bilder/mission_MM_KK.jpg. Fehlt ein Bild, liefert Get null.
/// </summary>
public static class MissionImages
{
    static readonly Dictionary<(int, int, int), BitmapImage> _cache = new();

    public static BitmapImage Get(Mission m, int phase, int decodeWidth = 0)
    {
        int mi = MissionCatalog.All.IndexOf(m);
        if (mi < 0 || phase < 0) return null;
        var key = (mi, phase, decodeWidth);
        if (_cache.TryGetValue(key, out var bmp)) return bmp;
        using var s = typeof(MissionImages).Assembly.GetManifestResourceStream($"PrimSieb.Solar.Bilder.mission_{mi:00}_{phase:00}.jpg");
        if (s != null)
        {
            bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = s;
            bmp.EndInit();
            bmp.Freeze();
        }
        _cache[key] = bmp;
        return bmp;
    }
}
