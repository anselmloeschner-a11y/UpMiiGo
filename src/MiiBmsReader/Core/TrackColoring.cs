using static MiiBmsReader.Core.Loc;
namespace MiiBmsReader.Core;

/// <summary>Ein Wert, nach dem der Track auf der Karte eingefärbt werden kann.</summary>
public sealed record MapColorOption(string Key, string Label, string Unit, int Decimals, Func<RecordSample, double?> Value)
{
    /// <summary>Übersetzte Bezeichnung (Label ist der deutsche Schlüssel).</summary>
    public string Name => Loc.T(Label);
    public override string ToString() => Unit.Length > 0 ? $"{Name} ({Unit})" : Name;
}

/// <summary>
/// Farbskala für einen Wertebereich. Liegen die Werte nur auf einer Seite von 0:
/// weiß → grün → gelb → rot von Min bis Max. Gibt es negative und positive Werte
/// (z. B. Leistung mit Rekuperation): negative blau, 0 weiß, positive grün → gelb → rot.
/// </summary>
public readonly record struct ColorRange(double Min, double Max)
{
    public static readonly (byte R, byte G, byte B) Negative = (30, 136, 229); // blau

    public bool Diverging => Min < 0 && Max > 0;

    public (byte R, byte G, byte B) Color(double v)
    {
        if (Diverging)
        {
            if (v >= 0) return SpeedColorScale.Color(v, Max);
            double f = Math.Clamp(v / Min, 0, 1);
            return (Lerp(255, Negative.R, f), Lerp(255, Negative.G, f), Lerp(255, Negative.B, f));
        }
        return SpeedColorScale.Color(v - Min, Max - Min);
    }

    private static byte Lerp(byte a, byte b, double f) => (byte)Math.Round(a + (b - a) * f);
}

public static class TrackColoring
{
    /// <summary>Verbrauch eines Messpunkts in kWh/100 km (Batterieleistung / Geschwindigkeit), ab 5 km/h.</summary>
    public static double? Consumption(RecordSample s)
    {
        if (s[RecordChannels.PackKw] is not { } kw || RecordingSeries.Speed(s) is not { } v || v < 5) return null;
        return Math.Clamp(kw / v * 100.0, -100, 100);
    }

    private static MapColorOption Ch(string key, string? label = null)
    {
        var c = RecordChannels.Find(key)!;
        return new MapColorOption(key, label ?? c.Label, c.Unit, c.Decimals, s => s[key]);
    }

    /// <summary>
    /// Alle Färbungen: Geschwindigkeit (OBD, sonst GPS) und Verbrauch zuerst, danach dieselben Parameter
    /// wie in der Diagrammauswahl (ohne Einzelzellen und GPS-Koordinaten).
    /// </summary>
    public static IReadOnlyList<MapColorOption> All { get; } =
    [
        new("speed", "Geschwindigkeit", "km/h", 0, RecordingSeries.Speed),
        new("consumption", "Verbrauch", "kWh/100 km", 1, Consumption),
        .. RecordChannels.All
            .Where(c => (c.Chartable && c.Group != ChannelGroup.Gps || c.Key is RecordChannels.GpsSpeed or RecordChannels.GpsAlt)
                        && c.Key != RecordChannels.Speed)
            .Select(c => Ch(c.Key, c.Key == RecordChannels.Gear ? T("Gang") : null)),
    ];

    /// <summary>
    /// Färbungen, für die diese Aufzeichnung mindestens einen Wert hat – dieselbe Liste wie im Diagramm
    /// (plus Verbrauch). Geschwindigkeit steht immer an erster Stelle.
    /// </summary>
    public static List<MapColorOption> Available(IReadOnlyList<RecordSample> samples) =>
        All.Where(o => o.Key == "speed" || samples.Any(s => o.Value(s) is not null)).ToList();

    /// <summary>Anteil der Messpunkte mit Wert (0…1).</summary>
    public static double Coverage(IReadOnlyList<RecordSample> samples, MapColorOption o) =>
        samples.Count == 0 ? 0 : samples.Count(s => o.Value(s) is not null) / (double)samples.Count;

    /// <summary>
    /// Wertebereich für die Skala: 2.–98. Perzentil (Ausreißer stören nicht).
    /// Geschwindigkeit beginnt immer bei 0, wie bisher.
    /// </summary>
    public static ColorRange Range(IReadOnlyList<RecordSample> samples, MapColorOption o)
    {
        var v = samples.Select(o.Value).Where(x => x is not null).Select(x => x!.Value).OrderBy(x => x).ToList();
        if (v.Count == 0) return new ColorRange(0, 1);
        double lo = Percentile(v, 0.02), hi = Percentile(v, 0.98);
        if (o.Key == "speed") { lo = 0; hi = Math.Max(10, v[^1]); }
        if (hi - lo < 1e-9) hi = lo + 1;
        return new ColorRange(lo, hi);
    }

    private static double Percentile(List<double> sorted, double p)
    {
        double idx = p * (sorted.Count - 1);
        int i = (int)Math.Floor(idx);
        int j = Math.Min(sorted.Count - 1, i + 1);
        return sorted[i] + (sorted[j] - sorted[i]) * (idx - i);
    }
}
