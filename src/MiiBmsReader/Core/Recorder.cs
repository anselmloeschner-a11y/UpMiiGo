using static MiiBmsReader.Core.Loc;
namespace MiiBmsReader.Core;

/// <summary>GPS-Position zum Zeitpunkt <see cref="TimeUtc"/>.</summary>
public readonly record struct GpsFix(double Lat, double Lon, double? SpeedKmh, double? AltitudeM, double? AccuracyM, DateTime TimeUtc);

/// <summary>Liefert die jeweils letzte bekannte Position (Android: LocationManager).</summary>
public interface ILocationSource
{
    GpsFix? Latest { get; }
}

/// <summary>
/// Standortquelle, die während einer laufenden Aufzeichnung nachgereicht werden kann
/// (z. B. wenn die Fahrt im Hintergrund ohne Standortzugriff begann und die App später geöffnet wird).
/// </summary>
public sealed class SwitchableLocationSource : ILocationSource
{
    private volatile ILocationSource? _inner;

    public ILocationSource? Inner { get => _inner; set => _inner = value; }
    public bool HasSource => _inner is not null;
    public GpsFix? Latest => _inner?.Latest;
}

/// <summary>Liest pro Messpunkt alle Fahrzeugwerte und legt sie in einem <see cref="RecordSample"/> ab.</summary>
public sealed class VehicleSampler(Elm327Client elm, BmsSnapshot battery)
{
    private readonly BmsReader _bms = new(elm);
    private readonly DriveReader _drive = new(elm);
    private DateTime _lastCellsUtc = DateTime.MinValue;

    public DriveSnapshot Drive { get; } = new();
    public BmsSnapshot Battery => battery;
    public bool? PedalSupported => _drive.PedalSupported;

    /// <summary>Kürzester Abstand für das Lesen aller 84 Zellen + Temperatursensoren.</summary>
    public const int MinCellsEverySeconds = 60;
    private int _cellsEvery = 60;

    /// <summary>
    /// Alle 84 Zellen + Temperatursensoren nur in diesem Abstand lesen (0 = nie, sonst mindestens 60 s).
    /// Dazwischen wird der zuletzt gelesene Wert erneut aufgezeichnet.
    /// </summary>
    public int CellsEverySeconds
    {
        get => _cellsEvery;
        set => _cellsEvery = value <= 0 ? 0 : Math.Max(MinCellsEverySeconds, value);
    }

    public async Task FillAsync(RecordSample s, CancellationToken ct)
    {
        if (SprintLink.Running)
        {
            // Beschleunigungslauf: nichts selbst lesen, um die Messung nicht zu stören.
            // Geschwindigkeit + Leistung kommen aus der Messschleife, der Rest sind die letzten Werte.
            if (SprintLink.Last is { } l && (s.TimeUtc - l.Utc).TotalSeconds <= 3)
            {
                Drive.SpeedKmh = l.SpeedKmh;
                Drive.MotorPowerKw = l.PowerKw;
            }
        }
        else
        {
            await _bms.ReadSummaryAsync(battery, ct);
            await _drive.ReadAsync(Drive, ct);
        }

        s[RecordChannels.Soc] = battery.SocDisplay;
        s[RecordChannels.SocAbs] = battery.SocAbsolute;
        s[RecordChannels.PackV] = battery.PackVoltage;
        s[RecordChannels.PackA] = battery.PackCurrent;
        s[RecordChannels.PackKw] = battery.PowerKw;
        s[RecordChannels.BatTemp] = battery.PackTemp;
        s[RecordChannels.CellMax] = battery.CellVoltageMax;
        s[RecordChannels.CellMin] = battery.CellVoltageMin;
        s[RecordChannels.CellDelta] = battery.CellVoltageDelta * 1000;

        s[RecordChannels.Speed] = Drive.SpeedKmh;
        s[RecordChannels.MotorKw] = Drive.MotorPowerKw;
        s[RecordChannels.Accel] = Drive.AccelerationMs2;
        s[RecordChannels.Gear] = Drive.Gear;
        s[RecordChannels.Ambient] = Drive.AmbientTempC;
        s[RecordChannels.Odometer] = Drive.OdometerKm;
        s[RecordChannels.Pedal] = Drive.PedalPercent;

        // Zellen (84 Anfragen, mehrere Sekunden) nicht, solange die Beschleunigungsmessung bereit ist
        if (CellsEverySeconds > 0 && !SprintLink.Armed && (s.TimeUtc - _lastCellsUtc).TotalSeconds >= CellsEverySeconds)
        {
            await _bms.ReadCellVoltagesAsync(battery, null, ct);
            await _bms.ReadTemperaturesAsync(battery, ct);
            _lastCellsUtc = s.TimeUtc;
        }

        // Zellwerte: zuletzt gelesene Werte bei jedem Messpunkt mitschreiben
        if (CellsEverySeconds > 0 && _lastCellsUtc != DateTime.MinValue)
        {
            for (int i = 0; i < MiiBmsDids.CellCount; i++) s[RecordChannels.Cell(i)] = battery.CellVoltages[i];
            for (int i = 0; i < MiiBmsDids.TempSensorCount; i++) s[RecordChannels.Temp(i)] = battery.CellTemps[i];
        }
    }
}

/// <summary>
/// Aufzeichnungsschleife: alle <c>interval</c> Sekunden einen Messpunkt aus Fahrzeug + GPS.
/// Fällt die Verbindung zum Adapter aus, wird mit GPS weiter aufgezeichnet.
/// </summary>
public sealed class Recorder(RecordingStore store, Func<VehicleSampler?> sampler, ILocationSource location)
{
    public const int MinIntervalSeconds = 5;

    public event Action<RecordSample, RecordingMeta>? SampleRecorded;
    public event Action<string>? Error;

    public RecordingMeta? Current { get; private set; }

    /// <summary>Beendet die Aufzeichnung selbst, wenn die Fahrt vorbei ist (siehe <see cref="TripEndDetector"/>).</summary>
    public TripEndDetector? AutoEnd { get; set; }

    /// <summary>Grund, falls die Aufzeichnung durch <see cref="AutoEnd"/> beendet wurde, sonst null.</summary>
    public string? AutoEndReason { get; private set; }

    /// <summary>Metadaten der zuletzt beendeten Aufzeichnung (auch ohne Messpunkte).</summary>
    public RecordingMeta? LastCompleted { get; private set; }

    /// <summary>Läuft, bis <paramref name="ct"/> abgebrochen wird. Speichert dann die Endzeit.</summary>
    public async Task RunAsync(int intervalSeconds, CancellationToken ct, Func<DateTime>? clock = null)
    {
        clock ??= () => DateTime.UtcNow;
        intervalSeconds = Math.Max(MinIntervalSeconds, intervalSeconds);
        var interval = TimeSpan.FromSeconds(intervalSeconds);

        using var writer = store.Create(clock(), intervalSeconds);
        Current = writer.Meta;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var t0 = clock();
                var s = new RecordSample { TimeUtc = t0 };

                if (sampler() is { } v)
                {
                    try
                    {
                        await v.FillAsync(s, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                    catch (Exception ex) when (ex is ObdException or TimeoutException or IOException)
                    {
                        writer.Meta.LastVehicleError = ex.Message;
                        Error?.Invoke(ex.Message);
                    }
                }
                else
                {
                    writer.Meta.LastVehicleError = T("Keine Verbindung zum Adapter");
                }
                if (s[RecordChannels.SocAbs] is null && s[RecordChannels.PackV] is null)
                    writer.Meta.SamplesWithoutVehicle++;

                // GPS nur übernehmen, wenn die Position frisch genug ist
                if (location.Latest is { } fix
                    && (t0 - fix.TimeUtc).TotalSeconds <= Math.Max(10, intervalSeconds * 2))
                {
                    s[RecordChannels.Lat] = fix.Lat;
                    s[RecordChannels.Lon] = fix.Lon;
                    s[RecordChannels.GpsSpeed] = fix.SpeedKmh;
                    s[RecordChannels.GpsAlt] = fix.AltitudeM;
                    s[RecordChannels.GpsAcc] = fix.AccuracyM;
                }

                writer.Append(s);
                SampleRecorded?.Invoke(s, writer.Meta);

                if (AutoEnd is { } end && end.Feed(t0, s[RecordChannels.Speed], s[RecordChannels.GpsSpeed], s[RecordChannels.PackA]))
                {
                    AutoEndReason = end.Reason;
                    break;
                }

                var wait = t0 + interval - clock();
                if (wait > TimeSpan.Zero)
                {
                    try { await Task.Delay(wait, ct); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }
        finally
        {
            writer.Complete(clock());
            LastCompleted = writer.Meta;
            Current = null;
        }
    }
}
