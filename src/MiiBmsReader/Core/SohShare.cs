using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MiiBmsReader.Core;

/// <summary>
/// Anonymer SOH-Vergleich (freiwillig): Was hochgeladen wird, wie es gerundet wird und
/// welche Werte als plausibel gelten. Die gleichen Grenzen prüft der Server (server/src/api.js).
/// Hochgeladen werden nur: SOH-Schätzung, km-Stand auf 1000 gerundet, Akku-Variante und das
/// Adaptermodell aus einer festen Liste (nie der frei wählbare Bluetooth-Name, nie die MAC-Adresse) und freiwillig
/// das Fahrzeugjahr (Erstzulassung oder Modelljahr aus der FIN, nur das Jahr).
/// Keine FIN, kein Ort, keine Zeitstempel außer dem Monat, den der Server selbst setzt.
/// </summary>
public static class SohShare
{
    /// <summary>Serveradresse, fest im Code. Für einen anderen Server hier ändern und neu bauen.</summary>
    public const string ServerUrl = "https://api.upmiigo.de";

    /// <summary>Schlüssel der aktuellen Akku-Variante: "36.8kWh" (ab 2020) oder "18.7kWh" (e-up! 2013–2019).</summary>
    public static string BatteryVariant => BatteryVariants.Current.Key;

    public const double MinSoh = 50, MaxSoh = 110;
    public const double MaxKm = 500_000;
    public const double KmStep = 1000;

    /// <summary>Frühestes Fahrzeugjahr (e-up! ab 2013). Gleiche Grenze im Server.</summary>
    public const int MinYear = 2013;

    /// <summary>Spätestes plausibles Jahr: das laufende plus eins (Modelljahre beginnen im Vorjahr).</summary>
    public static int MaxYear(DateTime nowUtc) => nowUtc.Year + 1;

    public static bool IsPlausibleYear(int year, DateTime nowUtc) => year >= MinYear && year <= MaxYear(nowUtc);

    /// <summary>Jahr für den Upload: Erstzulassung, wenn angegeben, sonst Modelljahr aus der FIN; unplausibel = keins.</summary>
    public static int? ShareYear(int? registrationYear, int? vinModelYear, DateTime nowUtc)
    {
        var y = registrationYear ?? vinModelYear;
        return y is { } v && IsPlausibleYear(v, nowUtc) ? v : null;
    }

    /// <summary>Höchstens so oft wird ein unveränderter Wert erneut gesendet (hält den Monat aktuell).</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromDays(7);

    /// <summary>Höchstens einmal in diesem Abstand wird gesendet, auch wenn sich der Wert öfter ändert.</summary>
    public static readonly TimeSpan MinUploadInterval = TimeSpan.FromDays(1);

    /// <summary>„Später erinnern“ fragt nach so vielen Tagen erneut.</summary>
    public static readonly TimeSpan RemindAfter = TimeSpan.FromDays(7);

    public static double RoundKm(double km) => Math.Round(km / KmStep, MidpointRounding.AwayFromZero) * KmStep;

    /// <summary>SOH auf 0,5 %p runden: genauer ist die Schätzung ohnehin nicht.</summary>
    public static double RoundSoh(double soh) => Math.Round(soh * 2, MidpointRounding.AwayFromZero) / 2;

    public static bool IsPlausible(double soh, double km) =>
        soh is >= MinSoh and <= MaxSoh && km is >= 0 and <= MaxKm && !double.IsNaN(soh) && !double.IsNaN(km);

    /// <summary>
    /// Baut den Datensatz aus den lokalen SOH-Punkten. Null, solange es keine eigene Schätzung
    /// oder keinen km-Stand gibt oder die Werte unplausibel sind.
    /// </summary>
    public static SohShareData? BuildData(IReadOnlyList<SohPoint> points, double minDeltaSoc,
                                          string? adapterName = null, bool? adapterIsBle = null, int? year = null)
    {
        var r = SohCalculator.Compute(points, minDeltaSoc);
        if (r.SohPercent is not { } soh) return null;
        var km = points.OrderBy(p => p.TimestampUtc).LastOrDefault(p => p.OdometerKm is not null)?.OdometerKm;
        if (km is null) return null;
        var data = new SohShareData
        {
            Soh = RoundSoh(soh),
            SohErr = r.ErrorPp is { } e ? Math.Round(Math.Min(e, 30), 1) : null,
            BmsSoh = r.BmsSohPercent is { } b && b is >= MinSoh and <= MaxSoh ? Math.Round(b) : null,
            Km = RoundKm(km.Value),
            Battery = BatteryVariant,
            Adapter = adapterName is null && adapterIsBle is null ? null : AdapterModels.Normalize(adapterName),
            AdapterConn = adapterIsBle is { } ble ? (ble ? "ble" : "classic") : null,
            Year = year,
        };
        return IsPlausible(data.Soh, data.Km) ? data : null;
    }

    /// <summary>Kurzer Fingerabdruck der Werte, um unveränderte Daten nicht ständig neu zu senden.</summary>
    public static string Fingerprint(SohShareData d) =>
        string.Create(CultureInfo.InvariantCulture, $"{d.Soh:0.0}|{d.SohErr:0.0}|{d.BmsSoh:0}|{d.Km:0}|{d.Battery}|{d.Adapter}|{d.AdapterConn}|{d.Year}");

    /// <summary>Muss jetzt gesendet werden? (neu, geändert oder länger nicht aufgefrischt)</summary>
    /// <remarks>Neu: sofort. Geändert: höchstens einmal am Tag. Unverändert: einmal pro Woche zur Bestätigung.</remarks>
    public static bool NeedsUpload(SohShareData d, string? lastFingerprint, DateTime? lastUploadUtc, DateTime nowUtc)
    {
        if (lastUploadUtc is null) return true;
        var since = nowUtc - lastUploadUtc.Value;
        if (since < MinUploadInterval) return false;
        return lastFingerprint != Fingerprint(d) || since >= RefreshInterval;
    }

    /// <summary>
    /// Fester Versatz je Fahrzeug für die Grafik (−500 … +499 km), damit die auf 1.000 km gerundeten Werte
    /// keine senkrechten Streifen bilden. Abgeleitet aus der Kennung, also bei jedem Abruf gleich und nicht
    /// herausmittelbar. Rechnet genauso wie der Server (server/src/api.js, jitterKm).
    /// </summary>
    public static double JitterKm(string id, double roundedKm)
    {
        var h = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id));
        uint v = (uint)(h[0] << 24 | h[1] << 16 | h[2] << 8 | h[3]);
        return Math.Max(0, roundedKm + (v % 1000) - 500.0);
    }

    /// <summary>Zufällige Kennung (ID oder Geheimnis) als Hex-Text. Wird nur auf dem Handy erzeugt.</summary>
    public static string NewToken(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();

    public static string ReportJson(string id, string secret, SohShareData d) =>
        JsonSerializer.Serialize(new SohShareReport
        {
            Id = id, Secret = secret, Soh = d.Soh, SohErr = d.SohErr, BmsSoh = d.BmsSoh, Km = d.Km, Battery = d.Battery,
            Adapter = d.Adapter, AdapterConn = d.AdapterConn, Year = d.Year,
        }, SohShareJson.Default.SohShareReport);

    public static string DeleteJson(string id, string secret) =>
        JsonSerializer.Serialize(new SohShareDelete { Id = id, Secret = secret }, SohShareJson.Default.SohShareDelete);

    /// <summary>Antwort von GET /v1/points lesen. Unplausible Punkte werden verworfen.</summary>
    public static List<SohComparePoint> ParsePoints(string json)
    {
        var resp = JsonSerializer.Deserialize(json, SohShareJson.Default.SohPointsResponse);
        var list = new List<SohComparePoint>();
        foreach (var p in resp?.Points ?? [])
        {
            if (p.Length < 2 || p[0] is not { } km || p[1] is not { } soh) continue;
            if (!IsPlausible(soh, km)) continue;
            int? year = p.Length >= 3 && p[2] is { } y && y is >= MinYear and <= 2100 ? (int)y : null;
            list.Add(new SohComparePoint(km, soh, year));
        }
        return list;
    }
}

/// <summary>Die Werte, die geteilt werden (ohne ID/Geheimnis).</summary>
public sealed class SohShareData
{
    public double Soh { get; init; }
    public double? SohErr { get; init; }
    public double? BmsSoh { get; init; }
    public double Km { get; init; }
    public string Battery { get; init; } = SohShare.BatteryVariant;
    /// <summary>Schlüssel aus <see cref="AdapterModels.Keys"/>, z. B. "obdlink-lx".</summary>
    public string? Adapter { get; init; }
    /// <summary>"classic" oder "ble".</summary>
    public string? AdapterConn { get; init; }
    /// <summary>Erstzulassung oder Modelljahr (nur das Jahr), freiwillig.</summary>
    public int? Year { get; init; }
}

/// <summary>
/// Bluetooth-Namen auf ein bekanntes Adaptermodell abbilden. Der Name kann vom Nutzer gesetzt sein
/// (z. B. „Annas Auto“), deshalb wird er nie selbst gesendet: Unbekanntes wird zu "other".
/// Die gleiche Liste prüft der Server (server/src/api.js, ADAPTERS).
/// </summary>
public static class AdapterModels
{
    public static readonly string[] Keys =
    [
        "obdlink-lx", "obdlink-mx", "obdlink-cx", "obdlink-other",
        "veepeak", "vgate-icar", "vgate-vlinker", "elm327-generic", "other",
    ];

    public static string Normalize(string? bluetoothName)
    {
        var n = (bluetoothName ?? "").ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
        if (n.Contains("obdlink"))
        {
            if (n.Contains("mx")) return "obdlink-mx";
            if (n.Contains("cx")) return "obdlink-cx";
            if (n.Contains("lx")) return "obdlink-lx";
            return "obdlink-other";
        }
        if (n.Contains("veepeak") || n.Contains("obdcheck")) return "veepeak";
        if (n.Contains("vlinker")) return "vgate-vlinker";
        if (n.Contains("iosvlink") || n.Contains("androidvlink") || n.Contains("icar")) return "vgate-icar";
        if (n.Contains("elm327") || n.Contains("obdii") || n.Contains("obd2") || n.Contains("vlink") || n.Contains("obd"))
            return "elm327-generic";
        return "other";
    }
}

/// <summary>Ein fremder (oder eigener) Punkt in der Vergleichsgrafik.</summary>
public sealed record SohComparePoint(double Km, double Soh, int? Year = null);

public sealed class SohShareReport
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("secret")] public string Secret { get; set; } = "";
    [JsonPropertyName("soh")] public double Soh { get; set; }
    [JsonPropertyName("soh_err")] public double? SohErr { get; set; }
    [JsonPropertyName("bms_soh")] public double? BmsSoh { get; set; }
    [JsonPropertyName("km")] public double Km { get; set; }
    [JsonPropertyName("battery")] public string Battery { get; set; } = "";
    [JsonPropertyName("adapter")] public string? Adapter { get; set; }
    [JsonPropertyName("adapter_conn")] public string? AdapterConn { get; set; }
    [JsonPropertyName("year")] public int? Year { get; set; }
}

public sealed class SohShareDelete
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("secret")] public string Secret { get; set; } = "";
}

public sealed class SohPointsResponse
{
    /// <summary>[km, soh, jahr] je Fahrzeug; jahr kann null sein (ältere Server: nur [km, soh]).</summary>
    [JsonPropertyName("points")] public List<double?[]> Points { get; set; } = [];
    [JsonPropertyName("count")] public int Count { get; set; }
}

[JsonSerializable(typeof(SohShareReport))]
[JsonSerializable(typeof(SohShareDelete))]
[JsonSerializable(typeof(SohPointsResponse))]
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class SohShareJson : JsonSerializerContext;

/// <summary>
/// Modelljahr aus der 10. Stelle der FIN (Fahrzeug-Identifizierungsnummer). VW belegt diese Stelle auch bei
/// europäischen Fahrzeugen mit dem Modelljahr. Die Codes wiederholen sich alle 30 Jahre; gewählt wird das
/// jüngste Jahr, das nicht nach dem laufenden Jahr + 1 liegt. Die FIN selbst verlässt das Handy nie.
/// </summary>
public static class VinYear
{
    private const string Codes = "ABCDEFGHJKLMNPRSTVWXY123456789"; // 1980 (bzw. 2010) bis 2009 (bzw. 2039)

    public static int? ModelYear(string? vin, DateTime nowUtc)
    {
        if (vin is null) return null;
        vin = vin.Trim().ToUpperInvariant();
        if (vin.Length != 17) return null;
        int i = Codes.IndexOf(vin[9]);
        if (i < 0) return null;
        int year = 1980 + i;
        int max = nowUtc.Year + 1;
        while (year + 30 <= max) year += 30;
        return year;
    }
}
