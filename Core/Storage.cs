using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrimSieb.Core;

public sealed class AppConfig
{
    public string Mode { get; set; } = "benchmark";      // benchmark | unendlich | bereich
    public string Device { get; set; } = "hybrid";       // cpu | gpu | hybrid
    public string ClDeviceKey { get; set; } = "";
    public int Threads { get; set; } = Environment.ProcessorCount;
    public long SegmentSize { get; set; } = 10_000_000;
    public int Duration { get; set; } = 180;
    /// <summary>Kurztest (30 s) statt Standard-Benchmark (3 min) – wird nicht gewertet.</summary>
    public bool ShortTest { get; set; } = false;
    public int Warmup { get; set; } = 15;
    public string SaveDir { get; set; } = DefaultDir;
    public bool Checkpoint { get; set; } = true;
    public bool Resume { get; set; } = true;
    public int CheckpointInterval { get; set; } = 30;
    public long RangeStart { get; set; } = 0;
    public long RangeEnd { get; set; } = 1_000_000_000;
    public bool SavePrimes { get; set; } = false;
    public double GpuBatchSeconds { get; set; } = 0.15;
    /// <summary>Auto-Tuning je OpenCL-Gerät: Key -> "localBytes,wg".</summary>
    public Dictionary<string, string> GpuTuning { get; set; } = new();
    // KI-Benchmark
    public int AiAdapter { get; set; } = 0;
    public int AiMatrix { get; set; } = 4096;
    public int AiSeconds { get; set; } = 10;
    public bool AiFp16 { get; set; } = true;
    public bool AiFp32 { get; set; } = true;
    public bool AiInt8 { get; set; } = true;
    public bool AiCompareShader { get; set; } = true;
    /// <summary>Beim Start Administratorrechte anfordern (nötig für die CPU-Temperatur über PawnIO).</summary>
    public bool AlwaysAdmin { get; set; } = false;
    /// <summary>Sprache der Oberfläche: auto (Systemsprache), de oder en.</summary>
    public string Language { get; set; } = "auto";
    /// <summary>Erscheinungsbild (Ui.Theme.Key): nebel, observatorium, labor, papier.</summary>
    public string Theme { get; set; } = "nebel";
    /// <summary>Bewegung der Oberfläche: 0 aus, 1 ruhig, 2 voll (Kamerafahrten, Warp, Entschlüsseln).</summary>
    public int Motion { get; set; } = 2;
    /// <summary>Kurzes Intro beim Start (Logo und Primzahl-Zähler).</summary>
    public bool Intro { get; set; } = true;
    /// <summary>Aufbau des Fensters: seite (Seitenleiste), kopf (Kopfleiste mit Menüs), kapitel (Schiene + Vollbild-Menü).</summary>
    public string Layout { get; set; } = "kapitel";

    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PrimSieb");
    public static string ConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrimSieb", "config.json");

    public string CheckpointPath => Path.Combine(SaveDir, "checkpoint.json");
    public string ScoresPath => Path.Combine(SaveDir, "scores.jsonl");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), Json.Opts) ?? new AppConfig();
        }
        catch { }
        return new AppConfig();
    }

    /// <summary>In Testläufen (--shot, --idle) nie speichern – sonst landen Prüfordner und Testdesigns in der echten Konfiguration.</summary>
    public static bool ReadOnly;

    public void Save()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            Json.AtomicWrite(ConfigPath, JsonSerializer.Serialize(this, Json.Opts));
        }
        catch { }
    }

    public AppConfig Clone() => JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this, Json.Opts), Json.Opts);
}

public static class Json
{
    public static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    public static readonly JsonSerializerOptions Line = new(Opts) { WriteIndented = false };

    public static void AtomicWrite(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, true);
    }
}

public sealed class Checkpoint
{
    public long NextStart { get; set; }
    public long Count { get; set; }
    public long LastPrime { get; set; }
    public long SegmentSize { get; set; }
    public string Updated { get; set; } = "";

    public static Checkpoint Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Checkpoint>(File.ReadAllText(path), Json.Opts) : null; }
        catch { return null; }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Json.AtomicWrite(path, JsonSerializer.Serialize(this, Json.Opts));
    }
}

public sealed class CheckResult
{
    public long Expected { get; set; }
    public long Got { get; set; }
    public bool Ok { get; set; }
}

/// <summary>Eine Zeile in scores.jsonl (Primzahl- oder KI-Benchmark).</summary>
public sealed class ScoreEntry
{
    public string Kind { get; set; } = "prime";          // prime | ai | pi | fib | nbody | collatz
    public string Time { get; set; } = "";
    public string Device { get; set; } = "";              // cpu | gpu | hybrid | ai
    public int Threads { get; set; }
    public long SegmentSize { get; set; }
    public double DurationS { get; set; }
    public long Numbers { get; set; }
    public long Primes { get; set; }
    public long LastPrime { get; set; }
    /// <summary>Ø Mio Zahlen pro Sekunde (bzw. TFLOPS/TOPS beim KI-Benchmark).</summary>
    public double Score { get; set; }
    public double PeakRate { get; set; }
    /// <summary>Punkte: 1 Punkt = 1 Mrd. geprüfte Zahlen (Summe über den 3-Minuten-Lauf).</summary>
    public double Points { get; set; }
    public double? AvgCpuW { get; set; }
    public double? AvgGpuW { get; set; }
    public double? MaxCpuTemp { get; set; }
    public double? MaxGpuTemp { get; set; }
    /// <summary>Zusatzangaben der Mathe-Benchmarks (z. B. Stellen, N, Einheit).</summary>
    public string Detail { get; set; }
    public string Unit { get; set; }

    /// <summary>Immer aus der geprüften Zahlenmenge berechnet – so sind auch ältere Einträge vergleichbar.</summary>
    [JsonIgnore] public double ShownPoints => Numbers > 0 ? Numbers / 1e9 : Score * DurationS / 1000;
    public double CpuShare { get; set; }
    public double GpuShare { get; set; }
    public Dictionary<string, CheckResult> Checks { get; set; }
    public string Cpu { get; set; } = "";
    public string Gpu { get; set; } = "";
    public string Precision { get; set; }
    public int Matrix { get; set; }
    public string Version { get; set; } = "";
    public bool Valid { get; set; }

    public static List<ScoreEntry> ReadAll(string path)
    {
        var list = new List<ScoreEntry>();
        try
        {
            if (!File.Exists(path)) return list;
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var e = JsonSerializer.Deserialize<ScoreEntry>(line, Json.Line);
                    if (e != null) { e.Kind ??= "prime"; list.Add(e); }
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    public void Append(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, JsonSerializer.Serialize(this, Json.Line) + "\n");
    }
}
