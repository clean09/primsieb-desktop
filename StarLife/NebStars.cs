using System;
using System.Numerics;

namespace PrimSieb.StarLife;

/// <summary>Junge, eingebettete Sterne in einem Sternentstehungsgebiet (Massen nach Salpeter).</summary>
public readonly record struct EmbeddedStar(Vector3 Pos, float Brightness, float Temperature);

public static class NebStars
{
    /// Erzeugt count Sterne, reproduzierbar aus seed (new Random(seed)).
    /// - Anteil clusterFraction (0..1) liegt in einem Haufen um clusterCenter: jede Koordinate normalverteilt mit Standardabweichung clusterSpread (Box-Muller: sqrt(-2 ln u1) * cos(2 pi u2), u1 = 1 - NextDouble()).
    /// - Der Rest gleichverteilt in einer Kugel mit Radius radius * 0.85 (Rejection Sampling im Würfel [-1,1]^3, dann skalieren).
    /// - Masse nach Salpeter (alpha = 2.35) zwischen 0.3 und 40: m = (a + u * (b - a))^(1/(1 - alpha)) mit a = 0.3^(1 - alpha), b = 40^(1 - alpha), u = NextDouble().
    /// - Brightness = (float)Math.Pow(m / 40.0, 1.2)  (0..1).
    /// - Temperature = (float)Math.Clamp(5772 * Math.Pow(m, 0.55), 3000, 40000).
    /// - Ergebnis absteigend nach Brightness sortiert (Array.Sort mit Vergleich), als Array zurückgeben.
    /// - count <= 0: leeres Array.
    public static EmbeddedStar[] Generate(int seed, int count, float radius, Vector3 clusterCenter, float clusterSpread, float clusterFraction)
    {
        if (count <= 0)
        {
            return Array.Empty<EmbeddedStar>();
        }

        Random rng = new Random(seed);
        EmbeddedStar[] stars = new EmbeddedStar[count];

        float alpha = 2.35f;
        float a = (float)Math.Pow(0.3, 1 - alpha);
        float b = (float)Math.Pow(40, 1 - alpha);
        float exponent = 1 / (1 - alpha);

        for (int i = 0; i < count; i++)
        {
            Vector3 pos;

            if (rng.NextDouble() < clusterFraction)
            {
                // Box-Muller, je Achse eine eigene Normalzufallszahl (sonst lägen alle Sterne auf einer Diagonalen)
                double Gauss() => Math.Sqrt(-2.0 * Math.Log(1.0 - rng.NextDouble())) * Math.Cos(2.0 * Math.PI * rng.NextDouble());
                pos = clusterCenter + new Vector3((float)Gauss(), (float)Gauss(), (float)Gauss()) * clusterSpread;
            }
            else
            {
                // Rejection Sampling in Kugel
                float x, y, z;
                float r_limit = radius * 0.85f;
                do
                {
                    x = (float)(rng.NextDouble() * 2 - 1);
                    y = (float)(rng.NextDouble() * 2 - 1);
                    z = (float)(rng.NextDouble() * 2 - 1);
                } while (x * x + y * y + z * z > 1.0f);

                pos = new Vector3(x * r_limit, y * r_limit, z * r_limit);
            }

            double u = rng.NextDouble();
            float m = (float)Math.Pow(a + u * (b - a), exponent);
            
            float brightness = (float)Math.Pow(m / 40.0f, 1.2f);
            float temperature = (float)Math.Clamp(5772 * Math.Pow(m, 0.55), 3000, 40000);

            stars[i] = new EmbeddedStar(pos, brightness, temperature);
        }

        // Sort descending by Brightness
        Array.Sort(stars, (s1, s2) => s2.Brightness.CompareTo(s1.Brightness));

        return stars;
    }
}
