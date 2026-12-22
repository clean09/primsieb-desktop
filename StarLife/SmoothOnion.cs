namespace PrimSieb.StarLife;

public static partial class Smooth
{
    struct Entry { public double Thickness; public Shell Template; public int FromIndex; }

    public static Shell[] BlendOnion(Shell[] from, Shell[] to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (from.Length == 0 || to.Length == 0 || t >= 1.0) return to;
        if (t <= 0.0) return from;

        int[] match = new int[to.Length];
        bool[] used = new bool[from.Length];
        for (int j = 0; j < to.Length; j++) match[j] = -1;

        for (int j = 0; j < to.Length; j++)
        {
            for (int i = 0; i < from.Length; i++)
            {
                if (!used[i] && from[i].Main == to[j].Main)
                {
                    match[j] = i;
                    used[i] = true;
                    break;
                }
            }
        }


        var entries = new System.Collections.Generic.List<Entry>();

        for (int j = 0; j < to.Length; j++)
        {
            double dFromActual = 0;
            if (match[j] >= 0)
            {
                int idx = match[j];
                dFromActual = from[idx].MassFrac - (idx == 0 ? 0 : from[idx - 1].MassFrac);
                double dTo = to[j].MassFrac - (j == 0 ? 0 : to[j - 1].MassFrac);
                
                entries.Add(new Entry
                {
                    Thickness = dFromActual + (dTo - dFromActual) * t,
                    Template = new Shell(0, to[j].Main, to[j].Label, t >= 0.5 ? to[j].Burning : from[idx].Burning),
                    FromIndex = idx
                });
            }
            else
            {
                double dTo = to[j].MassFrac - (j == 0 ? 0 : to[j - 1].MassFrac);
                entries.Add(new Entry
                {
                    Thickness = dTo * t,
                    Template = new Shell(0, to[j].Main, to[j].Label, to[j].Burning && t > 0.3),
                    FromIndex = -1
                });
            }
        }

        // Verschwindende Schalen einfügen
        for (int i = 0; i < from.Length; i++)
        {
            if (!used[i])
            {
                double dFrom = from[i].MassFrac - (i == 0 ? 0 : from[i - 1].MassFrac);
                Entry vanishing = new Entry
                {
                    Thickness = dFrom * (1 - t),
                    Template = new Shell(0, from[i].Main, from[i].Label, from[i].Burning && t < 0.5),
                    FromIndex = i
                };

                int insertPos = -1;
                for (int k = 0; k < entries.Count; k++)
                {
                    if (entries[k].FromIndex > i)
                    {
                        insertPos = k;
                        break;
                    }
                }

                if (insertPos == -1)
                    entries.Add(vanishing);
                else
                    entries.Insert(insertPos, vanishing);
            }
        }

        // Filtern und MassFrac berechnen
        var filtered = new System.Collections.Generic.List<Entry>();
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Thickness >= 1e-6)
            {
                filtered.Add(entries[i]);
            }
        }

        if (filtered.Count == 0) return to;

        Shell[] result = new Shell[filtered.Count];
        double currentMassFrac = 0;
        double totalThickness = 0;
        for (int i = 0; i < filtered.Count; i++) totalThickness += filtered[i].Thickness;

        // Zielwert berechnen
        double targetMassFrac = from[^1].MassFrac + (to[^1].MassFrac - from[^1].MassFrac) * t;
        double scale = (totalThickness > 0) ? targetMassFrac / totalThickness : 1.0;

        for (int i = 0; i < filtered.Count; i++)
        {
            currentMassFrac += filtered[i].Thickness;
            result[i] = new Shell(currentMassFrac * scale, filtered[i].Template.Main, filtered[i].Template.Label, filtered[i].Template.Burning);
        }

        return result;
    }
}
