namespace MiiBmsReader.Core;

/// <summary>
/// Akku-Varianten von VW e-up! / Seat Mii electric / Skoda Citigo e iV.
/// Gen1: e-up! 2013–2019, 18,7 kWh brutto, 50 Ah, 102 Zellen in 17 Modulen.
/// Gen2: alle drei Modelle ab Modelljahr 2020, 36,8 kWh brutto, 120 Ah, 84 Zellen in 14 Modulen.
/// Beide nutzen dasselbe Batteriesteuergerät (gleiche Adressen und DIDs, siehe OVMS vehicle_vweup,
/// das ebenfalls über das Modelljahr und die Zellzahl unterscheidet).
/// </summary>
public sealed record BatteryVariant(string Key, string Label, double GrossKWh, double UsableKWh,
                                    double NominalAh, int CellCount, int ModuleCount);

public static class BatteryVariants
{
    public static readonly BatteryVariant Gen2 = new("36.8kWh", "36,8 kWh", 36.8, 32.3, 120.0, 84, 14);
    public static readonly BatteryVariant Gen1 = new("18.7kWh", "18,7 kWh", 18.7, 16.4, 50.0, 102, 17);

    public static readonly BatteryVariant[] All = [Gen2, Gen1];

    /// <summary>Gilt für Berechnungen in der ganzen App. Wird beim Laden der Einstellungen gesetzt.</summary>
    public static BatteryVariant Current { get; set; } = Gen2;

    public static BatteryVariant? ByKey(string? key) => All.FirstOrDefault(v => v.Key == key);

    /// <summary>Grenze zwischen den Varianten: Gen1 hat neu 50 Ah, Gen2 120 Ah (auch stark gealtert weit über 75 Ah).</summary>
    public const double CapacityThresholdAh = 75;

    /// <summary>
    /// Erkennung: zuerst die vom BMS gemeldete Kapazität (eindeutig), sonst das Modelljahr aus der FIN
    /// (bis 2019 = 18,7 kWh, ab 2020 = 36,8 kWh). Null, wenn nichts davon bekannt ist.
    /// </summary>
    public static BatteryVariant? Detect(double? bmsCapacityAh, int? vinModelYear)
    {
        if (bmsCapacityAh is { } ah && ah > 5)
            return ah < CapacityThresholdAh ? Gen1 : Gen2;
        if (vinModelYear is { } y)
            return y <= 2019 ? Gen1 : Gen2;
        return null;
    }

    /// <summary>Wirksame Variante: von Hand gewählt, sonst erkannt, sonst 36,8 kWh.</summary>
    public static BatteryVariant Effective(string? manualKey, string? detectedKey) =>
        ByKey(manualKey) ?? ByKey(detectedKey) ?? Gen2;
}
