using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Core;

// =====================================================================================
// Kanäle (Spalten einer Aufzeichnung)
// =====================================================================================

public enum ChannelGroup { Gps, Battery, Drive, Cells }

/// <summary>Eine aufgezeichnete Größe, z. B. "speed" in km/h.</summary>
public sealed record RecordChannel(string Key, string Label, string Unit, int Decimals, ChannelGroup Group)
{
    /// <summary>Einzelzellen/-sensoren tauchen in der Diagrammauswahl nicht auf (zu viele).</summary>
    public bool Chartable => Group != ChannelGroup.Cells;
    /// <summary>Übersetzte Bezeichnung (Label ist der deutsche Schlüssel).</summary>
    public string Name => Loc.T(Label);
    public string Display => Unit.Length > 0 ? $"{Name} [{Unit}]" : Name;
}

public static class RecordChannels
{
    public const string Lat = "lat", Lon = "lon", GpsSpeed = "gps_speed", GpsAlt = "gps_alt", GpsAcc = "gps_acc";
    public const string Soc = "soc", SocAbs = "soc_abs", PackV = "pack_v", PackA = "pack_a", PackKw = "pack_kw",
                        BatTemp = "bat_temp", CellMax = "cell_max", CellMin = "cell_min", CellDelta = "cell_delta";
    public const string Speed = "speed", MotorKw = "motor_kw", Accel = "accel", Gear = "gear",
                        Ambient = "ambient", Odometer = "odometer", Pedal = "pedal";

    public static string Cell(int i) => $"cell{i + 1:00}";
    public static string Temp(int i) => $"temp{i + 1:00}";

    public static readonly IReadOnlyList<RecordChannel> All = Build();

    private static List<RecordChannel> Build()
    {
        var l = new List<RecordChannel>
        {
            new(Lat, "Breite", "°", 6, ChannelGroup.Gps),
            new(Lon, "Länge", "°", 6, ChannelGroup.Gps),
            new(GpsSpeed, "GPS-Geschwindigkeit", "km/h", 1, ChannelGroup.Gps),
            new(GpsAlt, "Höhe", "m", 0, ChannelGroup.Gps),
            new(GpsAcc, "GPS-Genauigkeit", "m", 0, ChannelGroup.Gps),

            new(Soc, "SoC", "%", 1, ChannelGroup.Battery),
            new(SocAbs, "SoC absolut", "%", 1, ChannelGroup.Battery),
            new(PackV, "Spannung", "V", 1, ChannelGroup.Battery),
            new(PackA, "Strom", "A", 1, ChannelGroup.Battery),
            new(PackKw, "Batterieleistung", "kW", 2, ChannelGroup.Battery),
            new(BatTemp, "Batterietemperatur", "°C", 1, ChannelGroup.Battery),
            new(CellMax, "Zelle max", "V", 3, ChannelGroup.Battery),
            new(CellMin, "Zelle min", "V", 3, ChannelGroup.Battery),
            new(CellDelta, "Zell-Differenz", "mV", 0, ChannelGroup.Battery),

            new(Speed, "Geschwindigkeit", "km/h", 0, ChannelGroup.Drive),
            new(MotorKw, "Motorleistung", "kW", 1, ChannelGroup.Drive),
            new(Accel, "Beschleunigung", "m/s²", 2, ChannelGroup.Drive),
            new(Gear, "Gang (-1 R, 0 N, 1 D)", "", 0, ChannelGroup.Drive),
            new(Ambient, "Außentemperatur", "°C", 0, ChannelGroup.Drive),
            new(Odometer, "Kilometerstand", "km", 0, ChannelGroup.Drive),
            new(Pedal, "Fahrpedal", "%", 0, ChannelGroup.Drive),
        };
        for (int i = 0; i < MiiBmsDids.CellCount; i++)
            l.Add(new(Cell(i), $"Zelle {i + 1}", "V", 3, ChannelGroup.Cells));
        for (int i = 0; i < MiiBmsDids.TempSensorCount; i++)
            l.Add(new(Temp(i), $"Temp.-Sensor {i + 1}", "°C", 1, ChannelGroup.Cells));
        return l;
    }

    private static readonly Dictionary<string, RecordChannel> ByKey = All.ToDictionary(c => c.Key);
    public static RecordChannel? Find(string key) => ByKey.GetValueOrDefault(key);
}

// =====================================================================================
// Messpunkt
// =====================================================================================

public sealed class RecordSample
{
    public DateTime TimeUtc { get; init; }
    public Dictionary<string, double?> Values { get; } = [];

    public double? this[string key]
    {
        get => Values.GetValueOrDefault(key);
        set => Values[key] = value;
    }
}

// =====================================================================================
// Metadaten + Statistik
// =====================================================================================

public sealed class RecordingMeta
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public int IntervalSeconds { get; set; }
    public int SampleCount { get; set; }

    public double DistanceKm { get; set; }          // aus GPS
    public double? OdometerStartKm { get; set; }
    public double? OdometerEndKm { get; set; }
    public double? SocStart { get; set; }
    public double? SocEnd { get; set; }
    public double? MaxSpeedKmh { get; set; }
    public double EnergyUsedKWh { get; set; }       // aus der Batterie entnommen
    public double EnergyRecoveredKWh { get; set; }  // Rekuperation / Laden
    /// <summary>Höchste Ladeleistung (Akkuleistung negativ) in kW, z. B. für die Einordnung AC/DC.</summary>
    public double? PeakChargeKw { get; set; }

    /// <summary>Start- und Zielort (Adresse aus GPS, nach dem Beenden ermittelt).</summary>
    public string? StartPlace { get; set; }
    public string? EndPlace { get; set; }

    [JsonIgnore] public TimeSpan Duration => (EndUtc ?? LastSampleUtc ?? StartUtc) - StartUtc;
    public DateTime? LastSampleUtc { get; set; }
    /// <summary>Messpunkte ohne Akku-Daten (Adapter getrennt oder Steuergerät antwortet nicht).</summary>
    public int SamplesWithoutVehicle { get; set; }
    public string? LastVehicleError { get; set; }
    [JsonIgnore] public double? OdometerDistanceKm => OdometerEndKm - OdometerStartKm;
    [JsonIgnore] public double NetEnergyKWh => EnergyUsedKWh - EnergyRecoveredKWh;

    /// <summary>Messpunkte mit brauchbarer GPS-Position (Genauigkeit innerhalb des Filters).</summary>
    public int GpsSamples { get; set; }

    /// <summary>
    /// True, wenn die Strecke aus dem Kilometerstand kommt, weil GPS fehlt oder deutlich zu wenig
    /// Strecke erfasst hat (z. B. kein Standortzugriff, kein Empfang über weite Teile der Fahrt).
    /// </summary>
    [JsonIgnore] public bool DistanceFromOdometer => DistanceChoice.UseOdometer(DistanceKm, OdometerDistanceKm);

    /// <summary>Angezeigte Strecke: GPS, wenn es plausibel ist, sonst Kilometerstand (Tacho).</summary>
    [JsonIgnore] public double EffectiveDistanceKm => DistanceFromOdometer ? OdometerDistanceKm!.Value : DistanceKm;

    /// <summary>Verbrauch in kWh/100 km auf Basis von <see cref="EffectiveDistanceKm"/>.</summary>
    [JsonIgnore]
    public double? ConsumptionKWhPer100Km
    {
        get
        {
            var km = EffectiveDistanceKm;
            return km > 0.5 ? NetEnergyKWh / km * 100 : null;
        }
    }

    public static string DefaultName(DateTime startLocal) => startLocal.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}

[JsonSerializable(typeof(RecordingMeta))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class RecordingJsonContext : JsonSerializerContext;

/// <summary>Aktualisiert die Metadaten Messpunkt für Messpunkt.</summary>
public sealed class RecordingStats(RecordingMeta meta)
{
    private RecordSample? _last;
    private (double Lat, double Lon)? _lastFix;
    private DateTime _lastFixTime;

    /// <summary>GPS-Fixes mit schlechterer Genauigkeit werden für die Distanz ignoriert.</summary>
    public double MaxGpsAccuracyM { get; set; } = 50;

    public void Add(RecordSample s)
    {
        meta.SampleCount++;
        meta.LastSampleUtc = s.TimeUtc;

        var soc = s[RecordChannels.Soc] ?? s[RecordChannels.SocAbs];
        if (soc is double sc)
        {
            meta.SocStart ??= sc;
            meta.SocEnd = sc;
        }
        if (s[RecordChannels.Odometer] is double odo)
        {
            meta.OdometerStartKm ??= odo;
            meta.OdometerEndKm = odo;
        }
        var speed = s[RecordChannels.Speed] ?? s[RecordChannels.GpsSpeed];
        if (speed is double sp && sp > (meta.MaxSpeedKmh ?? double.MinValue))
            meta.MaxSpeedKmh = sp;

        if (s[RecordChannels.PackKw] is double pk && pk < 0 && -pk > (meta.PeakChargeKw ?? 0))
            meta.PeakChargeKw = -pk;

        // Energie: Batterieleistung über die Zeit integrieren (Lücken > 3 Intervalle auslassen)
        if (_last is not null && _last[RecordChannels.PackKw] is double p0 && s[RecordChannels.PackKw] is double p1)
        {
            double dtH = (s.TimeUtc - _last.TimeUtc).TotalHours;
            double maxGapH = Math.Max(meta.IntervalSeconds, 2) * 3 / 3600.0;
            if (dtH > 0 && dtH <= maxGapH)
            {
                double kWh = (p0 + p1) / 2 * dtH;
                if (kWh >= 0) meta.EnergyUsedKWh += kWh;
                else meta.EnergyRecoveredKWh -= kWh;
            }
        }

        // Distanz aus GPS (Ausreißer > 250 km/h verwerfen)
        if (s[RecordChannels.Lat] is double lat && s[RecordChannels.Lon] is double lon
            && (s[RecordChannels.GpsAcc] ?? 0) <= MaxGpsAccuracyM)
        {
            meta.GpsSamples++;
            if (_lastFix is var (la, lo))
            {
                double km = Geo.DistanceKm(la, lo, lat, lon);
                double h = (s.TimeUtc - _lastFixTime).TotalHours;
                if (h > 0 && km / h < 250) meta.DistanceKm += km;
            }
            _lastFix = (lat, lon);
            _lastFixTime = s.TimeUtc;
        }

        _last = s;
    }

    public static RecordingMeta Recompute(RecordingMeta template, IEnumerable<RecordSample> samples)
    {
        var m = new RecordingMeta
        {
            Id = template.Id, Name = template.Name, StartUtc = template.StartUtc,
            EndUtc = template.EndUtc, IntervalSeconds = template.IntervalSeconds,
            StartPlace = template.StartPlace, EndPlace = template.EndPlace,
        };
        var st = new RecordingStats(m);
        foreach (var s in samples) st.Add(s);
        return m;
    }
}

/// <summary>Hilfsfunktionen für Diagramme und Karte.</summary>
/// <summary>Entscheidet, ob die GPS-Strecke oder der Kilometerstand (Tacho) als Fahrtstrecke gilt.</summary>
public static class DistanceChoice
{
    /// <summary>
    /// Kilometerstand benutzen, wenn er eine Strecke zeigt und GPS nichts oder deutlich weniger erfasst hat.
    /// Der Kilometerstand hat nur ganze Kilometer, deshalb 1 km Spielraum, sonst mindestens 80 %.
    /// </summary>
    public static bool UseOdometer(double gpsKm, double? odometerKm) =>
        odometerKm is double odo && odo > 0 && (gpsKm < 0.05 || gpsKm < odo * 0.8 - 1);
}

public static class RecordingSeries
{
    /// <summary>
    /// Zurückgelegte Strecke bis zu jedem Messpunkt in km (GPS, gleiche Filter wie in der Statistik).
    /// Fehlt GPS oder hat es deutlich weniger erfasst als der Kilometerstand
    /// (siehe <see cref="DistanceChoice"/>), wird der Kilometerstand-Zuwachs benutzt.
    /// </summary>
    public static double[] CumulativeDistanceKm(IReadOnlyList<RecordSample> samples, double maxAccuracyM = 50)
    {
        var gps = new double[samples.Count];
        var odoSeries = new double[samples.Count];
        double km = 0, odoKm = 0;
        (double Lat, double Lon, DateTime T)? last = null;
        double? odoStart = null;

        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (s[RecordChannels.Lat] is double lat && s[RecordChannels.Lon] is double lon
                && (s[RecordChannels.GpsAcc] ?? 0) <= maxAccuracyM)
            {
                if (last is var (la, lo, t))
                {
                    double d = Geo.DistanceKm(la, lo, lat, lon);
                    double h = (s.TimeUtc - t).TotalHours;
                    if (h > 0 && d / h < 250) km += d;
                }
                last = (lat, lon, s.TimeUtc);
            }
            if (s[RecordChannels.Odometer] is double odo)
            {
                odoStart ??= odo;
                odoKm = odo - odoStart.Value;
            }
            gps[i] = km;
            odoSeries[i] = odoKm;
        }

        bool useOdo = last is null
            ? odoStart is not null
            : samples.Count > 0 && DistanceChoice.UseOdometer(km, odoStart is null ? null : odoKm);
        return useOdo ? odoSeries : gps;
    }

    /// <summary>Erste und letzte brauchbare GPS-Position (für Start-/Zielort).</summary>
    public static ((double Lat, double Lon) Start, (double Lat, double Lon) End)? FirstLastFix(
        IReadOnlyList<RecordSample> samples, double maxAccuracyM = 50)
    {
        (double, double)? first = null, last = null;
        foreach (var s in samples)
        {
            if (s[RecordChannels.Lat] is double lat && s[RecordChannels.Lon] is double lon
                && (s[RecordChannels.GpsAcc] ?? 0) <= maxAccuracyM)
            {
                first ??= (lat, lon);
                last = (lat, lon);
            }
        }
        return first is { } f && last is { } l ? (f, l) : null;
    }

    /// <summary>Geschwindigkeit eines Messpunkts: vom Auto, sonst GPS.</summary>
    public static double? Speed(RecordSample s) => s[RecordChannels.Speed] ?? s[RecordChannels.GpsSpeed];
}

public static class Geo
{
    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371.0088;
        double dLat = Rad(lat2 - lat1), dLon = Rad(lon2 - lon1);
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                 + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
    private static double Rad(double d) => d * Math.PI / 180;
}

// =====================================================================================
// Speicherung: ein Ordner pro Aufzeichnung mit meta.json + data.csv
// =====================================================================================

/// <summary>
/// Legt Aufzeichnungen im Dateisystem ab. data.csv wird Zeile für Zeile geschrieben,
/// damit bei einem Absturz nichts verloren geht. Format intern: Komma, Punkt als Dezimalzeichen, UTC.
/// </summary>
public sealed class RecordingStore(string baseDirectory)
{
    private const string MetaFile = "meta.json", DataFile = "data.csv";
    public string BaseDirectory { get; } = baseDirectory;

    private string Dir(string id) => Path.Combine(BaseDirectory, id);

    public IReadOnlyList<RecordingMeta> List()
    {
        if (!Directory.Exists(BaseDirectory)) return [];
        var list = new List<RecordingMeta>();
        foreach (var d in Directory.GetDirectories(BaseDirectory))
        {
            var m = TryLoadMeta(Path.GetFileName(d));
            if (m is not null) list.Add(m);
        }
        return list.OrderByDescending(m => m.StartUtc).ToList();
    }

    public RecordingMeta? TryLoadMeta(string id)
    {
        try
        {
            var json = File.ReadAllText(Path.Combine(Dir(id), MetaFile));
            return JsonSerializer.Deserialize(json, RecordingJsonContext.Default.RecordingMeta);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void SaveMeta(RecordingMeta meta)
    {
        Directory.CreateDirectory(Dir(meta.Id));
        var tmp = Path.Combine(Dir(meta.Id), MetaFile + ".tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(meta, RecordingJsonContext.Default.RecordingMeta));
        File.Move(tmp, Path.Combine(Dir(meta.Id), MetaFile), overwrite: true);
    }

    public void Rename(string id, string newName)
    {
        var m = TryLoadMeta(id) ?? throw new FileNotFoundException(id);
        m.Name = string.IsNullOrWhiteSpace(newName) ? RecordingMeta.DefaultName(m.StartUtc.ToLocalTime()) : newName.Trim();
        SaveMeta(m);
    }

    public void Delete(string id)
    {
        if (Directory.Exists(Dir(id))) Directory.Delete(Dir(id), recursive: true);
    }

    /// <summary>Startet eine neue Aufzeichnung und liefert einen Schreiber dafür.</summary>
    public RecordingWriter Create(DateTime startUtc, int intervalSeconds, string? name = null)
    {
        var id = startUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        while (Directory.Exists(Dir(id))) id += "x";
        var meta = new RecordingMeta
        {
            Id = id,
            Name = name ?? RecordingMeta.DefaultName(startUtc.ToLocalTime()),
            StartUtc = startUtc,
            IntervalSeconds = intervalSeconds,
        };
        SaveMeta(meta);
        return new RecordingWriter(this, meta, Path.Combine(Dir(id), DataFile));
    }

    public List<RecordSample> LoadSamples(string id)
    {
        var path = Path.Combine(Dir(id), DataFile);
        var result = new List<RecordSample>();
        if (!File.Exists(path)) return result;

        using var r = new StreamReader(path, Encoding.UTF8);
        var header = r.ReadLine()?.Split(',');
        if (header is null || header.Length == 0) return result;

        string? line;
        while ((line = r.ReadLine()) is not null)
        {
            var parts = line.Split(',');
            if (parts.Length < 1 || !DateTime.TryParse(parts[0], CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
                continue; // abgebrochene letzte Zeile o. ä.
            var s = new RecordSample { TimeUtc = t };
            for (int i = 1; i < header.Length && i < parts.Length; i++)
            {
                if (parts[i].Length > 0 && double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    s[header[i]] = v;
            }
            result.Add(s);
        }
        return result;
    }

    /// <summary>
    /// Exportiert eine Aufzeichnung als CSV-Datei.
    /// <paramref name="excelGerman"/>: Semikolon, Dezimalkomma, Ortszeit – öffnet sich in deutschem Excel direkt richtig.
    /// Spalten ohne einen einzigen Wert werden weggelassen.
    /// </summary>
    public string ExportCsv(string id, string targetDirectory, bool excelGerman = true)
    {
        var meta = TryLoadMeta(id) ?? throw new FileNotFoundException(id);
        var samples = LoadSamples(id);
        var used = RecordChannels.All.Where(c => samples.Any(s => s[c.Key].HasValue)).ToList();

        var culture = excelGerman ? CultureInfo.GetCultureInfo("de-DE") : CultureInfo.InvariantCulture;
        char sep = excelGerman ? ';' : ',';

        Directory.CreateDirectory(targetDirectory);
        var safeName = string.Concat(meta.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch == ':' ? '-' : ch));
        var path = Path.Combine(targetDirectory, $"UpMiiGo {safeName}.csv");

        using var w = new StreamWriter(path, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        w.WriteLine(string.Join(sep, new[] { excelGerman ? T("Zeit") : "time_utc" }
            .Concat(used.Select(c => excelGerman ? c.Display : c.Key))));
        foreach (var s in samples)
        {
            var time = excelGerman
                ? s.TimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", culture)
                : s.TimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            w.WriteLine(string.Join(sep, new[] { time }
                .Concat(used.Select(c => s[c.Key] is double v ? v.ToString("F" + c.Decimals, culture) : ""))));
        }
        return path;
    }

    internal static string FormatLine(RecordSample s, IReadOnlyList<RecordChannel> channels)
    {
        var sb = new StringBuilder(s.TimeUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        foreach (var c in channels)
        {
            sb.Append(',');
            if (s[c.Key] is double v && double.IsFinite(v))
                sb.Append(v.ToString("F" + c.Decimals, CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}

/// <summary>Schreibt eine laufende Aufzeichnung. Nicht threadsicher – nur aus einer Schleife benutzen.</summary>
public sealed class RecordingWriter : IDisposable
{
    private readonly RecordingStore _store;
    private readonly StreamWriter _writer;
    private readonly RecordingStats _stats;
    private DateTime _lastMetaSave = DateTime.MinValue;

    public RecordingMeta Meta { get; }

    internal RecordingWriter(RecordingStore store, RecordingMeta meta, string dataPath)
    {
        _store = store;
        Meta = meta;
        _stats = new RecordingStats(meta);
        _writer = new StreamWriter(dataPath, append: false, new UTF8Encoding(false));
        _writer.WriteLine(string.Join(',', new[] { "time_utc" }.Concat(RecordChannels.All.Select(c => c.Key))));
        _writer.Flush();
    }

    public void Append(RecordSample s)
    {
        _writer.WriteLine(RecordingStore.FormatLine(s, RecordChannels.All));
        _writer.Flush();
        _stats.Add(s);

        // Metadaten regelmäßig sichern, damit sie auch nach einem Absturz stimmen
        if ((DateTime.UtcNow - _lastMetaSave).TotalSeconds >= 30)
        {
            _store.SaveMeta(Meta);
            _lastMetaSave = DateTime.UtcNow;
        }
    }

    public void Complete(DateTime endUtc)
    {
        Meta.EndUtc = endUtc;
        _store.SaveMeta(Meta);
    }

    public void Dispose()
    {
        try { _writer.Dispose(); } catch { }
    }
}

/// <summary>Farbskala für den Track: weiß (0) → grün → gelb → rot (Maximum).</summary>
public static class SpeedColorScale
{
    private static readonly (double T, byte R, byte G, byte B)[] Stops =
    [
        (0.00, 255, 255, 255), // weiß
        (0.33,  67, 160,  71), // grün
        (0.66, 253, 216,  53), // gelb
        (1.00, 229,  57,  53), // rot
    ];

    /// <summary>Farbe für <paramref name="value"/> im Bereich 0 … <paramref name="max"/>.</summary>
    public static (byte R, byte G, byte B) Color(double value, double max)
    {
        double t = max > 0 ? Math.Clamp(value / max, 0, 1) : 0;
        for (int i = 1; i < Stops.Length; i++)
        {
            if (t <= Stops[i].T)
            {
                var a = Stops[i - 1];
                var b = Stops[i];
                double f = (t - a.T) / (b.T - a.T);
                return (Lerp(a.R, b.R, f), Lerp(a.G, b.G, f), Lerp(a.B, b.B, f));
            }
        }
        return (Stops[^1].R, Stops[^1].G, Stops[^1].B);
    }

    private static byte Lerp(byte a, byte b, double f) => (byte)Math.Round(a + (b - a) * f);
}
