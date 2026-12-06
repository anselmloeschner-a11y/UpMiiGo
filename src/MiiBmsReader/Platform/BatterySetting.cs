using Android.Content;
using MiiBmsReader.Core;

namespace MiiBmsReader.Platform;

/// <summary>
/// Akku-Variante (36,8 kWh oder 18,7 kWh): von Hand gewählt oder automatisch erkannt.
/// Erkennung über die Kapazität, die das BMS meldet, sonst über das Modelljahr aus der FIN.
/// Setzt <see cref="BatteryVariants.Current"/>, das alle Berechnungen nutzen.
/// </summary>
public static class BatterySetting
{
    private const string Prefs = "upmiigo";
    private static ISharedPreferences P(Context ctx) => ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;

    public static event Action? Changed;

    /// <summary>Von Hand gewählter Schlüssel, null = automatisch.</summary>
    public static string? Manual(Context ctx) => P(ctx).GetString("batteryManual", null);

    /// <summary>Zuletzt erkannter Schlüssel und woher er stammt ("bms" oder "vin").</summary>
    public static (string? Key, string? Source) Detected(Context ctx) =>
        (P(ctx).GetString("batteryDetected", null), P(ctx).GetString("batteryDetectedBy", null));

    /// <summary>Wirksame Variante setzen (beim Laden der Einstellungen und nach jeder Änderung).</summary>
    public static void Apply(Context ctx)
    {
        var (det, _) = Detected(ctx);
        var detected = det ?? BatteryVariants.Detect(null, SohShareClient.VinModelYear(ctx))?.Key;
        BatteryVariants.Current = BatteryVariants.Effective(Manual(ctx), detected);
    }

    public static void SetManual(Context ctx, string? key)
    {
        var e = P(ctx).Edit()!;
        if (BatteryVariants.ByKey(key) is null) e.Remove("batteryManual"); else e.PutString("batteryManual", key);
        e.Apply();
        Update(ctx);
    }

    /// <summary>Nach dem Lesen der BMS-Kapazität aufrufen. Die Kapazität ist das sicherste Merkmal.</summary>
    public static void OnBmsCapacity(Context ctx, double? capacityAh)
    {
        if (BatteryVariants.Detect(capacityAh, null) is not { } v) return;
        var (key, by) = Detected(ctx);
        if (key == v.Key && by == "bms") return;
        P(ctx).Edit()!.PutString("batteryDetected", v.Key)!.PutString("batteryDetectedBy", "bms")!.Apply();
        Update(ctx);
    }

    /// <summary>Nach dem Lesen der FIN aufrufen. Überschreibt keine Erkennung über das BMS.</summary>
    public static void OnVinModelYear(Context ctx, int? modelYear)
    {
        if (BatteryVariants.Detect(null, modelYear) is not { } v) return;
        var (key, by) = Detected(ctx);
        if (by == "bms" || key == v.Key) return;
        P(ctx).Edit()!.PutString("batteryDetected", v.Key)!.PutString("batteryDetectedBy", "vin")!.Apply();
        Update(ctx);
    }

    private static void Update(Context ctx)
    {
        var before = BatteryVariants.Current;
        Apply(ctx);
        if (before != BatteryVariants.Current) Changed?.Invoke();
    }
}
