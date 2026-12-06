using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Core;

/// <summary>
/// Ein Datenpunkt für die SOH-Schätzung: Stand der Lebenszeit-Zähler und des SoC zu einem Zeitpunkt.
/// Null = nicht gelesen / nicht verfügbar.
/// </summary>
public sealed class SohPoint
{
    public DateTime TimestampUtc { get; set; }
    /// <summary>"Hintergrund", "Verbinden", "Trennen" …</summary>
    public string Source { get; set; } = "";
    public double? OdometerKm { get; set; }
    public double? SocAbsolute { get; set; }
    public double? SocDisplay { get; set; }
    public double? AhCharged { get; set; }
    public double? AhDischarged { get; set; }
    public double? KWhCharged { get; set; }
    public double? KWhDischarged { get; set; }
    public double? AmbientC { get; set; }
    public double? PackTempC { get; set; }
    public double? PackVoltageV { get; set; }
    public double? PackCurrentA { get; set; }
    public double? Aux12V { get; set; }
    public double? BmsCapacityAh { get; set; }
    public double? BmsSohPercent { get; set; }

    [JsonIgnore]
    public bool IsUsable => SocAbsolute is not null && AhCharged is not null && AhDischarged is not null;
}

/// <summary>Ein Paar von Datenpunkten, aus dem eine Kapazität geschätzt wurde.</summary>
public sealed record SohPair(SohPoint From, SohPoint To, double DeltaSoc, double NetAh, double CapacityAh, double SohPercent);

/// <summary>Was sich zwischen zwei aufeinanderfolgenden Datenpunkten geändert hat (für die Liste).</summary>
public sealed record SohStep(double? DistanceKm, double? DeltaSoc, double? NetAh, double? ConsumptionKWhPer100Km);

public sealed class SohResult
{
    public double? SohPercent { get; init; }
    /// <summary>Fehlerbereich in Prozentpunkten (±).</summary>
    public double? ErrorPp { get; init; }
    public double? CapacityAh { get; init; }
    public IReadOnlyList<SohPair> Pairs { get; init; } = [];
    /// <summary>Letzter SOH, den das BMS selbst meldet (zum Vergleich).</summary>
    public double? BmsSohPercent { get; init; }
    public int PointCount { get; init; }
    /// <summary>Warum (noch) kein Wert berechnet werden kann.</summary>
    public string? Reason { get; init; }
}

/// <summary>
/// Experimentelle SOH-Schätzung:
/// Zwischen zwei Datenpunkten mit mindestens minDeltaSoc % SoC-Unterschied
/// gilt  Kapazität = netto entnommene Ah / ΔSoC.  SOH = Kapazität / Nennkapazität.
/// Mehrere Paare werden mit ΔSoC² gewichtet gemittelt (der Messfehler eines Paares sinkt mit 1/ΔSoC,
/// große Hübe zählen also deutlich mehr). Die gewichtete Streuung ergibt den Fehlerbereich.
/// </summary>
public static class SohCalculator
{
    /// <summary>Standard-Mindest-SoC-Hub eines Paares in Prozent (einstellbar).</summary>
    public const double DefaultMinDeltaSoc = 10;
    public static readonly int[] MinDeltaSocChoices = [5, 10, 15, 20, 30];
    /// <summary>Punkte mit mehr Strom (A) gelten als "unter Last" und werden nicht als Paar-Ende genutzt.</summary>
    public const double MaxCurrentA = 30;
    /// <summary>Nur die jüngsten Paare gehen ein, damit der Wert der Alterung folgt.</summary>
    public const int MaxPairs = 20;
    /// <summary>Auflösung des absoluten SoC (1 / 2,5 %).</summary>
    public const double SocResolution = 0.4;

    public static bool IsRestPoint(SohPoint p) =>
        p.IsUsable && (p.PackCurrentA is null || Math.Abs(p.PackCurrentA.Value) <= MaxCurrentA);

    public static SohStep Step(SohPoint prev, SohPoint cur)
    {
        double? km = cur.OdometerKm - prev.OdometerKm;
        if (km < 0) km = null;
        double? dSoc = cur.SocAbsolute - prev.SocAbsolute;
        double? netAh = (cur.AhDischarged - prev.AhDischarged) - (cur.AhCharged - prev.AhCharged);
        double? cons = null;
        // Verbrauch nur, wenn gefahren wurde und der SoC gesunken ist (sonst wurde vermutlich geladen)
        if (km >= 5 && dSoc < 0)
        {
            // Energie = netto entnommene Ah × mittlere Packspannung. Die Ah-Zähler sind über die
            // SOH-Schätzung plausibilisiert; die kWh-Zähler des BMS lieferten im Auto ~4× zu wenig.
            double? kwh = null;
            if (netAh is { } ah && cur.PackVoltageV is { } v1 && prev.PackVoltageV is { } v0)
                kwh = ah * (v0 + v1) / 2 / 1000.0;
            else if (cur.KWhDischarged is not null && prev.KWhDischarged is not null
                     && cur.KWhCharged is not null && prev.KWhCharged is not null)
                kwh = (cur.KWhDischarged - prev.KWhDischarged) - (cur.KWhCharged - prev.KWhCharged);
            if (kwh > 0) cons = kwh / km * 100.0;
        }
        return new SohStep(km, dSoc, netAh, cons);
    }

    /// <summary>Gewicht eines Paares: ΔSoC² (inverse Varianz des Auflösungsfehlers).</summary>
    public static double Weight(SohPair p) => p.DeltaSoc * p.DeltaSoc;

    /// <summary>Durchschnittsverbrauch über alle Abschnitte mit Verbrauchswert, gewichtet nach Strecke.</summary>
    public static double? AverageConsumption(IReadOnlyList<SohPoint> points)
    {
        var ordered = points.OrderBy(p => p.TimestampUtc).ToList();
        double km = 0, kwh = 0;
        for (int i = 1; i < ordered.Count; i++)
        {
            var st = Step(ordered[i - 1], ordered[i]);
            if (st.ConsumptionKWhPer100Km is { } c && st.DistanceKm is { } d)
            {
                km += d;
                kwh += c * d / 100.0;
            }
        }
        return km > 0 ? kwh / km * 100.0 : null;
    }

    public static SohResult Compute(IReadOnlyList<SohPoint> points, double minDeltaSoc = DefaultMinDeltaSoc,
                                    double? nominalAh = null)
    {
        double nominal = nominalAh ?? MiiBmsDids.NominalCapacityAh;
        var ordered = points.OrderBy(p => p.TimestampUtc).ToList();
        // BMS-SOH aus der gespeicherten Kapazität neu rechnen: stimmt auch, wenn die Akku-Variante
        // erst nach der Messung erkannt oder geändert wurde.
        var lastBms = ordered.LastOrDefault(p => p.BmsSohPercent is not null || p.BmsCapacityAh is not null);
        var bmsSoh = lastBms?.BmsCapacityAh is { } bmsCap ? bmsCap / nominal * 100.0 : lastBms?.BmsSohPercent;
        var rest = ordered.Where(IsRestPoint).ToList();

        var pairs = new List<SohPair>();
        SohPoint? anchor = rest.FirstOrDefault();
        foreach (var p in rest.Skip(1))
        {
            if (anchor is null) { anchor = p; continue; }
            // Zähler zurückgesetzt (z. B. Steuergerät getauscht)? Dann neu anfangen.
            if (p.AhCharged < anchor.AhCharged || p.AhDischarged < anchor.AhDischarged)
            {
                anchor = p;
                continue;
            }
            var dSoc = anchor.SocAbsolute!.Value - p.SocAbsolute!.Value;   // >0: entladen
            if (Math.Abs(dSoc) < minDeltaSoc) continue;
            var netAh = (p.AhDischarged!.Value - anchor.AhDischarged!.Value)
                      - (p.AhCharged!.Value - anchor.AhCharged!.Value);
            var cap = netAh / (dSoc / 100.0);
            if (cap is > 40 and < 160)  // offensichtlich unsinnige Paare verwerfen
                pairs.Add(new SohPair(anchor, p, dSoc, netAh, cap, cap / nominal * 100.0));
            anchor = p;
        }

        if (pairs.Count > MaxPairs) pairs = pairs.Skip(pairs.Count - MaxPairs).ToList();

        if (pairs.Count == 0)
        {
            string reason = rest.Count < 2
                ? T("Noch zu wenige Datenpunkte.")
                : Tf("Noch kein Abschnitt mit mindestens {0:0} % SoC-Unterschied.", minDeltaSoc);
            return new SohResult { BmsSohPercent = bmsSoh, PointCount = ordered.Count, Reason = reason };
        }

        double wSum = pairs.Sum(Weight);
        double mean = pairs.Sum(x => x.SohPercent * Weight(x)) / wSum;
        double capMean = pairs.Sum(x => x.CapacityAh * Weight(x)) / wSum;

        // Messauflösung: zwei SoC-Ablesungen mit je ±0,2 % → relativer Fehler √2·0,4/ΔSoC
        // Kombiniert über alle Paare (inverse Varianz): σ = 1/√Σ(1/σᵢ²)
        double resErr = 1.0 / Math.Sqrt(pairs.Sum(x =>
            1.0 / Math.Pow(mean * Math.Sqrt(2) * SocResolution / Math.Abs(x.DeltaSoc), 2)));
        double err;
        if (pairs.Count >= 2)
        {
            double var = pairs.Sum(x => Weight(x) * Math.Pow(x.SohPercent - mean, 2)) / wSum;
            double sd = Math.Sqrt(var);
            // Bei wenigen Paaren ist die Streuung selbst unsicher → großzügig aufrunden
            double factor = pairs.Count < 5 ? 1.5 : 1.0;
            err = Math.Max(Math.Max(sd * factor, resErr), 1.0); // systematische Fehler: mindestens ±1 %p
        }
        else
        {
            err = Math.Max(resErr, 3.0); // ein einzelnes Paar: mindestens ±3 %p
        }

        return new SohResult
        {
            SohPercent = mean,
            ErrorPp = err,
            CapacityAh = capMean,
            Pairs = pairs,
            BmsSohPercent = bmsSoh,
            PointCount = ordered.Count,
        };
    }

    public static string Format(SohResult r) =>
        r.SohPercent is { } s
            ? string.Format(Loc.Culture, "{0:0} % ± {1:0.#} %p", s, r.ErrorPp ?? 0)
            : "–";
}

[JsonSerializable(typeof(List<SohPoint>))]
[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class SohJsonContext : JsonSerializerContext;

/// <summary>Speichert die SOH-Datenpunkte als JSON-Datei. Thread-sicher.</summary>
public sealed class SohStore(string path)
{
    private readonly object _gate = new();

    /// <summary>Kürzerer Abstand zum letzten Punkt ohne nennenswerte Änderung → nicht speichern.</summary>
    public static readonly TimeSpan MinSpacing = TimeSpan.FromMinutes(10);

    public event Action? Changed;

    public List<SohPoint> Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(path)) return [];
                return JsonSerializer.Deserialize(File.ReadAllText(path), SohJsonContext.Default.ListSohPoint) ?? [];
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                return [];
            }
        }
    }

    /// <summary>Hängt einen Punkt an. Liefert false, wenn er als Duplikat verworfen wurde.</summary>
    public bool Add(SohPoint p)
    {
        lock (_gate)
        {
            var list = Load();
            var last = list.LastOrDefault();
            if (last is not null
                && p.TimestampUtc - last.TimestampUtc < MinSpacing
                && Math.Abs((p.SocAbsolute ?? 0) - (last.SocAbsolute ?? 0)) < 1.0
                && Math.Abs((p.OdometerKm ?? 0) - (last.OdometerKm ?? 0)) < 1.0)
                return false;
            list.Add(p);
            Save(list);
        }
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (File.Exists(path)) File.Delete(path);
        }
        Changed?.Invoke();
    }

    private void Save(List<SohPoint> list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, SohJsonContext.Default.ListSohPoint));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Liest einen <see cref="SohPoint"/> über eine bestehende Adapterverbindung.</summary>
public static class SohSampler
{
    /// <summary>
    /// Bordnetzspannung, ab der das Auto als "wach" gilt (DC/DC-Wandler lädt die 12-V-Batterie).
    /// Darunter schickt der Hintergrunddienst keine CAN-Anfragen, um das Auto nicht zu wecken.
    /// </summary>
    public const double AwakeVoltage = 13.0;

    public static double? ParseVoltage(string atrv)
    {
        var num = atrv.Trim().TrimEnd('V', 'v').Trim().Replace(',', '.');
        return double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static async Task<SohPoint?> ReadAsync(Elm327Client elm, string source, CancellationToken ct = default)
    {
        var p = new SohPoint { TimestampUtc = DateTime.UtcNow, Source = source };
        try { p.Aux12V = ParseVoltage(await elm.SendRawAsync("ATRV", ct: ct)); }
        catch (Exception ex) when (ex is ObdException or TimeoutException) { }

        var bms = MiiBmsDids.Bms;
        p.SocAbsolute  = await Try(elm, bms, MiiBmsDids.SocAbsolute, MiiBmsDecoder.SocAbsolute, ct);
        if (p.SocAbsolute is null) return null; // BMS antwortet nicht → nicht weiter warten
        p.PackVoltageV = await Try(elm, bms, MiiBmsDids.PackVoltage, MiiBmsDecoder.PackVoltage, ct);
        p.PackCurrentA = await Try(elm, bms, MiiBmsDids.PackCurrent, MiiBmsDecoder.PackCurrent, ct);
        p.PackTempC    = await Try(elm, bms, MiiBmsDids.PackTemp, MiiBmsDecoder.PackTemp, ct);
        p.OdometerKm   = await Try(elm, bms, DriveDids.Odometer, DriveDecoder.Odometer, ct);

        try
        {
            var c = MiiBmsDecoder.EnergyCounters(await elm.ReadDidAsync(bms, MiiBmsDids.EnergyCounters, ct));
            (p.AhCharged, p.AhDischarged, p.KWhCharged, p.KWhDischarged) = c;
        }
        catch (Exception ex) when (ex is ObdException or TimeoutException or ArgumentOutOfRangeException or IndexOutOfRangeException) { }

        try
        {
            var (cap, soh, _) = MiiBmsDecoder.CapacitySoh(await elm.ReadDidAsync(bms, MiiBmsDids.CapacitySoh, ct));
            p.BmsCapacityAh = cap;
            p.BmsSohPercent = soh;
        }
        catch (Exception ex) when (ex is ObdException or TimeoutException or ArgumentOutOfRangeException or IndexOutOfRangeException) { }

        p.SocDisplay = await Try(elm, MiiBmsDids.ChargeManagement, MiiBmsDids.SocDisplay, MiiBmsDecoder.SocDisplay, ct);
        p.AmbientC   = await Try(elm, MiiBmsDids.MotorElectronics, DriveDids.AmbientTemp, DriveDecoder.AmbientTemp, ct);

        return p.IsUsable ? p : null;
    }

    private static Task<double?> Try(Elm327Client elm, EcuAddress ecu, ushort did, Func<byte[], double> decode, CancellationToken ct) =>
        Try(elm, ecu, did, d => (double?)decode(d), ct);

    private static async Task<double?> Try(Elm327Client elm, EcuAddress ecu, ushort did, Func<byte[], double?> decode, CancellationToken ct)
    {
        try { return decode(await elm.ReadDidAsync(ecu, did, ct)); }
        catch (Exception ex) when (ex is ObdException or TimeoutException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
