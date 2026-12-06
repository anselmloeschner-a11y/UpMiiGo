namespace MiiBmsReader.Core;

/// <summary>
/// Antriebs- und Fahrzeugwerte von VW e-up! / Seat Mii electric / Skoda Citigo e iV.
/// Quelle: OVMS vehicle_vweup (MIT-Lizenz), vweup_obd.h / vweup_obd.cpp.
/// </summary>
public static class DriveDids
{
    // Motorelektronik (Steuergerät 01): MiiBmsDids.MotorElectronics
    public const ushort Speed        = 0xF40D; // km/h, 1 Byte
    public const ushort MotorPower   = 0x147E; // int16 / 250 → kW
    public const ushort Acceleration = 0x12B0; // int16 / 1000 → m/s²
    public const ushort Gear         = 0x14CB; // int8: -1 R, 0 N, 1 D (nur Gen2)
    public const ushort AmbientTemp  = 0xF446; // Byte - 40 → °C

    // BMS: MiiBmsDids.Bms
    public const ushort Odometer     = 0x02BD; // uint24 ab Byte 1 → km

    /// <summary>OBD-II Mode 01: Fahrpedalstellung D (A·100/255 %). Ob das Auto antwortet, ist offen.</summary>
    public const byte PedalPid = 0x49;
}

public static class DriveDecoder
{
    public static double? Speed(byte[] d) => d[0] < 250 ? d[0] : null;
    public static double MotorPower(byte[] d) => (short)((d[0] << 8) | d[1]) / 250.0;
    public static double Acceleration(byte[] d) => (short)((d[0] << 8) | d[1]) / 1000.0;
    public static double Gear(byte[] d) => (sbyte)d[0];
    public static double? AmbientTemp(byte[] d) => d[0] is > 0 and < 255 ? d[0] - 40.0 : null;
    public static double? Odometer(byte[] d)
    {
        var km = (d[1] << 16) | (d[2] << 8) | d[3];
        return km < 10_000_000 ? km : null;
    }
    public static double Pedal(byte[] d) => d[0] * 100.0 / 255.0;
}

/// <summary>Momentaufnahme der Antriebswerte. Null = nicht verfügbar.</summary>
public sealed class DriveSnapshot
{
    public double? SpeedKmh { get; set; }
    public double? MotorPowerKw { get; set; }
    public double? AccelerationMs2 { get; set; }
    public double? Gear { get; set; }
    public double? AmbientTempC { get; set; }
    public double? OdometerKm { get; set; }
    public double? PedalPercent { get; set; }
}

/// <summary>
/// Liest Antriebswerte. Steuergeräte, die nicht antworten (z. B. beim Laden),
/// liefern einfach null – Fehler brechen nichts ab.
/// </summary>
public sealed class DriveReader(Elm327Client elm)
{
    private bool? _pedalSupported; // null = noch nicht probiert

    public bool? PedalSupported => _pedalSupported;

    public async Task ReadAsync(DriveSnapshot s, CancellationToken ct = default)
    {
        var mot = MiiBmsDids.MotorElectronics;
        s.SpeedKmh        = await Try(mot, DriveDids.Speed, DriveDecoder.Speed, ct);
        s.MotorPowerKw    = await Try(mot, DriveDids.MotorPower, d => DriveDecoder.MotorPower(d), ct);
        s.AccelerationMs2 = await Try(mot, DriveDids.Acceleration, d => DriveDecoder.Acceleration(d), ct);
        s.Gear            = await Try(mot, DriveDids.Gear, d => DriveDecoder.Gear(d), ct);
        s.AmbientTempC    = await Try(mot, DriveDids.AmbientTemp, DriveDecoder.AmbientTemp, ct);

        if (_pedalSupported != false)
        {
            try
            {
                s.PedalPercent = DriveDecoder.Pedal(await elm.ReadObdPidAsync(mot, DriveDids.PedalPid, ct));
                _pedalSupported = true;
            }
            catch (Exception ex) when (ex is ObdException or TimeoutException or IndexOutOfRangeException)
            {
                s.PedalPercent = null;
                _pedalSupported ??= false; // nur beim ersten Versuch endgültig abschalten
            }
        }

        s.OdometerKm = await Try(MiiBmsDids.Bms, DriveDids.Odometer, DriveDecoder.Odometer, ct);
    }

    private async Task<double?> Try(EcuAddress ecu, ushort did, Func<byte[], double?> decode, CancellationToken ct)
    {
        try
        {
            return decode(await elm.ReadDidAsync(ecu, did, ct));
        }
        catch (Exception ex) when (ex is ObdException or TimeoutException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
