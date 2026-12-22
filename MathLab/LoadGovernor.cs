using System.Diagnostics;

namespace PrimSieb.MathLab;

/// <summary>
/// Regelt die Rechenmenge je Bild (Stufe q, z. B. Strahlen pro Pixel) so, dass ein Bild möglichst genau die
/// Ziel-Bildzeit braucht. Gemessen wird der Abstand zwischen zwei Aufrufen – bei einer vollen Pipeline ist das die
/// GPU-Zeit je Bild. Aus dem Mittelwert „Zeit je Arbeitseinheit“ wird die größte Stufe gewählt, die ins Ziel passt;
/// dadurch springt die Stufe nicht ständig hin und her.
/// </summary>
public sealed class LoadGovernor
{
    readonly int _min, _max;
    readonly Func<int, double> _work;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _last = -1, _costPerUnit = -1;
    int _q;

    /// <param name="min">kleinste Stufe</param>
    /// <param name="max">größte Stufe</param>
    /// <param name="work">Arbeit je Stufe (Standard: q², passend zu q × q Strahlen pro Pixel)</param>
    public LoadGovernor(int min, int max, Func<int, double> work = null)
    {
        _min = min; _max = max; _q = min;
        _work = work ?? (q => (double)q * q);
    }

    public int Current => _q;

    /// <summary>Stufe für das nächste Bild.</summary>
    public int Next(double targetSeconds)
    {
        double now = _clock.Elapsed.TotalSeconds;
        if (_last >= 0)
        {
            double dt = now - _last;
            if (dt < 1.0)                                          // Pausen (Fenster verschoben, Einstellungen) ignorieren
            {
                double c = dt / _work(_q);
                _costPerUnit = _costPerUnit < 0 ? c : 0.85 * _costPerUnit + 0.15 * c;
                int best = _min;
                for (int q = _min; q <= _max; q++)
                    if (_costPerUnit * _work(q) <= targetSeconds * 1.12) best = q;
                // höchstens eine Stufe pro Bild nach oben, damit ein Messfehler nicht sofort zur Riesenlast wird
                _q = best > _q ? _q + 1 : best;
            }
        }
        _last = now;
        return _q;
    }

    /// <summary>Nach einer Pause (Größenänderung, Standbild …) die nächste Messung verwerfen.</summary>
    public void Pause() => _last = -1;
}
