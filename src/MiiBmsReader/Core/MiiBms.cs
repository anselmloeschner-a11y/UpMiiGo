using System.Buffers.Binary;

namespace MiiBmsReader.Core;

/// <summary>
/// Adressen und Umrechnungen für das HV-Batteriemanagement von
/// VW e-up! / Seat Mii electric / Skoda Citigo e iV (Gen2, ab Modelljahr 2020).
///
/// Quelle: Open Vehicle Monitoring System (OVMS), vehicle_vweup (MIT-Lizenz),
/// Dateien vweup_obd.h / vweup_obd.cpp.
/// </summary>
public static class MiiBmsDids
{
    public static readonly EcuAddress Bms = new(0x7E5, 0x7ED);
    /// <summary>Motorelektronik (Steuergerät 01) – liefert u. a. die VIN.</summary>
    public static readonly EcuAddress MotorElectronics = new(0x7E0, 0x7E8);
    /// <summary>HV-Lademanagement (Steuergerät BD) – liefert den SoC wie im Kombiinstrument.</summary>
    public static readonly EcuAddress ChargeManagement = new(0x765, 0x7CF);

    /// <summary>SoC wie im Kombiinstrument angezeigt (Lademanagement, 1 Byte / 2).</summary>
    public const ushort SocDisplay     = 0x1DD0;
    /// <summary>VIN laut OVMS (Motorelektronik, erstes Byte überspringen).</summary>
    public const ushort VinVw          = 0xF802;
    /// <summary>VIN nach UDS-Standard, als Rückfallebene.</summary>
    public const ushort VinStandard    = 0xF190;

    public const ushort PackVoltage    = 0x1E3B;
    public const ushort PackCurrent    = 0x1E3D;
    public const ushort SocAbsolute    = 0x028C;
    public const ushort CellVoltageMax = 0x1E33;
    public const ushort CellVoltageMin = 0x1E34;
    public const ushort PackTemp       = 0x2A0B;
    public const ushort EnergyCounters = 0x1E32;
    public const ushort CapacitySoh    = 0x74CB;
    public const ushort CellVoltageBase = 0x1E40; // + 0..83
    public const ushort CellTempBase    = 0x1EAE; // + 0..15

    // Gen2: 2P84S in 14 Modulen à 6 Zellen, 120 Ah brutto
    public const int CellCount = 84;
    public const int ModuleCount = 14;
    public const int CellsPerModule = 6;
    /// <summary>Nennkapazität der aktuellen Akku-Variante (120 Ah bzw. 50 Ah bei 18,7 kWh).</summary>
    public static double NominalCapacityAh => BatteryVariants.Current.NominalAh;

    /// <summary>
    /// OVMS fragt 16 Temperatur-DIDs ab (0x1EAE–0x1EBD). Ob Gen2 alle 16 belegt,
    /// ist nicht dokumentiert – nicht vorhandene Sensoren antworten mit NRC und bleiben leer.
    /// </summary>
    public const int TempSensorCount = 16;

    /// <summary>
    /// Die Zell-DIDs sind „transponiert“ angeordnet: DID-Index → Zellnummer (0-basiert).
    /// OVMS: vi = (pi % cmods) * 6 + (pi / cmods)
    /// </summary>
    public static int CellIndexFromDidIndex(int didIndex) =>
        (didIndex % ModuleCount) * CellsPerModule + didIndex / ModuleCount;
}

public static class MiiBmsDecoder
{
    private static ushort U16(byte[] d, int o = 0) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(o, 2));
    private static short I16(byte[] d, int o = 0) => BinaryPrimitives.ReadInt16BigEndian(d.AsSpan(o, 2));
    private static int I32(byte[] d, int o) => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(o, 4));

    /// <summary>Packspannung in V.</summary>
    public static double PackVoltage(byte[] d) => U16(d) / 4.0;

    /// <summary>Packstrom in A. Positiv = Entladen (Fahren), negativ = Laden/Rekuperation.</summary>
    public static double PackCurrent(byte[] d) => -((U16(d) - 2044.0) / 4.0);

    /// <summary>Absoluter SoC in % (bezogen auf Brutto-Kapazität).</summary>
    public static double SocAbsolute(byte[] d) => d[0] / 2.5;

    /// <summary>SoC wie im Kombiinstrument in %.</summary>
    public static double SocDisplay(byte[] d) => d[0] / 2.0;

    /// <summary>
    /// VIN aus der Antwort: die letzten 17 gültigen VIN-Zeichen (A–Z ohne I/O/Q, 0–9).
    /// Vorangestellte Zähl-/Füllbytes werden so automatisch ignoriert.
    /// </summary>
    public static string? Vin(byte[] d)
    {
        var chars = d.Select(b => (char)b)
                     .Where(c => c is >= '0' and <= '9' || (c is >= 'A' and <= 'Z' && c is not ('I' or 'O' or 'Q')))
                     .ToArray();
        return chars.Length >= 17 ? new string(chars[^17..]) : null;
    }

    /// <summary>Zellspannung in V (gilt für Einzelzellen sowie Min/Max).</summary>
    public static double CellVoltage(byte[] d) => U16(d) / 4096.0;

    /// <summary>Batterietemperatur in °C.</summary>
    public static double PackTemp(byte[] d) => I16(d) / 64.0;

    /// <summary>
    /// Modultemperatur in °C. OVMS liest unsigned; hier signed, damit
    /// Minusgrade im Winter nicht als ~1000 °C erscheinen.
    /// </summary>
    public static double CellTemp(byte[] d) => I16(d) / 64.0;

    /// <summary>Kapazität (Ah), SoH (%) und SoH pro Zelle (%).</summary>
    public static (double CapacityAh, double SohPercent, double?[] CellSoh) CapacitySoh(byte[] d)
    {
        var raw = U16(d);
        var capacityAh = raw / 100.0;
        var soh = raw / MiiBmsDids.NominalCapacityAh;   // = Ah / Nennkapazität * 100 %
        var cells = new double?[MiiBmsDids.CellCount];
        const double soh100 = 240.0;                      // Rohwert für 100 % (Gen2)
        for (int i = 0; i < MiiBmsDids.CellCount && 4 + i < d.Length; i++)
        {
            int ci = MiiBmsDids.CellIndexFromDidIndex(i);
            cells[ci] = Math.Round(d[4 + i] / soh100 * 100.0, 1);
        }
        return (capacityAh, soh, cells);
    }

    /// <summary>Lebenszeit-Zähler: geladene/entnommene Ah und kWh.</summary>
    public static (double AhCharged, double AhDischarged, double KWhCharged, double KWhDischarged) EnergyCounters(byte[] d)
    {
        const double coulombFactor = 0.0018204444;
        const double energyFactor = 0.0001165084;
        return (
            I32(d, 0) * coulombFactor,
            -I32(d, 4) * coulombFactor,
            I32(d, 8) * energyFactor,
            -I32(d, 12) * energyFactor);
    }
}

/// <summary>Momentaufnahme aller gelesenen BMS-Werte. Null = (noch) nicht gelesen.</summary>
public sealed class BmsSnapshot
{
    public double? PackVoltage { get; set; }
    public double? PackCurrent { get; set; }
    public double? PowerKw => PackVoltage * PackCurrent / 1000.0;
    public double? SocAbsolute { get; set; }
    /// <summary>SoC wie im Kombiinstrument (nutzbarer Bereich).</summary>
    public double? SocDisplay { get; set; }
    public DateTime? SocDisplayReadUtc { get; set; }
    public string? Vin { get; set; }
    public double? PackTemp { get; set; }
    public double? CellVoltageMax { get; set; }
    public double? CellVoltageMin { get; set; }
    public double? CellVoltageDelta => CellVoltageMax - CellVoltageMin;

    public double?[] CellVoltages { get; private set; } = new double?[MiiBmsDids.CellCount];
    public double?[] CellTemps { get; private set; } = new double?[MiiBmsDids.TempSensorCount];
    public double?[] CellSoh { get; set; } = new double?[MiiBmsDids.CellCount];

    /// <summary>
    /// Zell-/Fühleranzahl umstellen (Fahrzeugwechsel: e-up! 84/16, i-MiEV 88/66).
    /// Bei Änderung werden die Zellwerte geleert, sonst bleibt alles stehen.
    /// </summary>
    public void UseLayout(int cellCount, int tempCount)
    {
        if (CellVoltages.Length != cellCount)
        {
            CellVoltages = new double?[cellCount];
            CellSoh = new double?[cellCount];
            CellsReadAt = null;
            CellVoltageMax = CellVoltageMin = null;
        }
        if (CellTemps.Length != tempCount) CellTemps = new double?[tempCount];
    }


    public double? CapacityAh { get; set; }
    public double? SohPercent { get; set; }
    public (double AhCharged, double AhDischarged, double KWhCharged, double KWhDischarged)? Counters { get; set; }

    public DateTime? CellsReadAt { get; set; }
}

/// <summary>Liest gruppenweise Werte aus dem BMS in einen <see cref="BmsSnapshot"/>.</summary>
public sealed class BmsReader(Elm327Client elm)
{
    private static readonly EcuAddress Bms = MiiBmsDids.Bms;

    /// <summary>Schnelle Übersicht: Spannung, Strom, SoC, Temperatur, Zell-Min/Max (6 Anfragen).</summary>
    public async Task ReadSummaryAsync(BmsSnapshot s, CancellationToken ct = default)
    {
        s.PackVoltage    = await TryRead(MiiBmsDids.PackVoltage, MiiBmsDecoder.PackVoltage, ct);
        s.PackCurrent    = await TryRead(MiiBmsDids.PackCurrent, MiiBmsDecoder.PackCurrent, ct);
        s.SocAbsolute    = await TryRead(MiiBmsDids.SocAbsolute, MiiBmsDecoder.SocAbsolute, ct);
        s.PackTemp       = await TryRead(MiiBmsDids.PackTemp, MiiBmsDecoder.PackTemp, ct);
        s.CellVoltageMax = await TryRead(MiiBmsDids.CellVoltageMax, MiiBmsDecoder.CellVoltage, ct);
        s.CellVoltageMin = await TryRead(MiiBmsDids.CellVoltageMin, MiiBmsDecoder.CellVoltage, ct);
        // Das Lademanagement antwortet nicht immer – dann kurz den letzten Wert behalten (nur für die Anzeige),
        // aber nie länger als 30 s, sonst würde ein alter Wert in Aufzeichnungen weitergeschrieben
        var socDisp = await TryReadOptional(MiiBmsDids.ChargeManagement, MiiBmsDids.SocDisplay, MiiBmsDecoder.SocDisplay, ct);
        if (socDisp is not null) { s.SocDisplay = socDisp; s.SocDisplayReadUtc = DateTime.UtcNow; }
        else if (s.SocDisplayReadUtc is not { } t || DateTime.UtcNow - t > TimeSpan.FromSeconds(30)) s.SocDisplay = null;
    }

    /// <summary>Fahrzeugdaten (VIN). Erst VW-spezifisch, dann UDS-Standard.</summary>
    public async Task ReadVehicleInfoAsync(BmsSnapshot s, CancellationToken ct = default)
    {
        foreach (var did in new[] { MiiBmsDids.VinVw, MiiBmsDids.VinStandard })
        {
            try
            {
                var vin = MiiBmsDecoder.Vin(await elm.ReadDidAsync(MiiBmsDids.MotorElectronics, did, ct));
                if (vin is not null) { s.Vin = vin; return; }
            }
            catch (ObdException) { }
            catch (TimeoutException) { }
        }
    }

    /// <summary>
    /// Alle 84 Zellspannungen (84 Einzelanfragen, dauert einige Sekunden).
    /// Achtung: Die Werte sind nicht zeitgleich gemessen – unter Last besser im Stand/Laden lesen.
    /// </summary>
    public async Task ReadCellVoltagesAsync(BmsSnapshot s, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        for (int pi = 0; pi < MiiBmsDids.CellCount; pi++)
        {
            var did = (ushort)(MiiBmsDids.CellVoltageBase + pi);
            s.CellVoltages[MiiBmsDids.CellIndexFromDidIndex(pi)] = await TryRead(did, MiiBmsDecoder.CellVoltage, ct);
            progress?.Report(pi + 1);
        }
        s.CellsReadAt = DateTime.Now;
    }

    /// <summary>
    /// Nur jede <paramref name="groupCount"/>-te Zelle lesen (Zellnummer mod groupCount == group).
    /// Der Live-Modus liest so pro Durchlauf eine Gruppe und bleibt flüssig.
    /// </summary>
    public async Task ReadCellVoltageGroupAsync(BmsSnapshot s, int group, int groupCount = 4, CancellationToken ct = default)
    {
        for (int pi = 0; pi < MiiBmsDids.CellCount; pi++)
        {
            int ci = MiiBmsDids.CellIndexFromDidIndex(pi);
            if (ci % groupCount != group) continue;
            var did = (ushort)(MiiBmsDids.CellVoltageBase + pi);
            s.CellVoltages[ci] = await TryRead(did, MiiBmsDecoder.CellVoltage, ct);
        }
        s.CellsReadAt = DateTime.Now;
    }

    public async Task ReadTemperaturesAsync(BmsSnapshot s, CancellationToken ct = default)
    {
        for (int ti = 0; ti < MiiBmsDids.TempSensorCount; ti++)
        {
            var did = (ushort)(MiiBmsDids.CellTempBase + ti);
            s.CellTemps[ti] = await TryRead(did, MiiBmsDecoder.CellTemp, ct);
        }
    }

    public async Task ReadCapacityAsync(BmsSnapshot s, CancellationToken ct = default)
    {
        try
        {
            var d = await elm.ReadDidAsync(Bms, MiiBmsDids.CapacitySoh, ct);
            (s.CapacityAh, s.SohPercent, s.CellSoh) = MiiBmsDecoder.CapacitySoh(d);
        }
        catch (ObdException) { /* nicht verfügbar */ }

        try
        {
            var d = await elm.ReadDidAsync(Bms, MiiBmsDids.EnergyCounters, ct);
            s.Counters = MiiBmsDecoder.EnergyCounters(d);
        }
        catch (ObdException) { }
        catch (ArgumentOutOfRangeException) { } // Antwort kürzer als erwartet
    }

    /// <summary>
    /// Wie TryRead, aber für andere Steuergeräte: Fehler (NO DATA, Timeout …) führen nur zu null,
    /// damit z. B. ein schlafendes Lademanagement den Rest nicht abbricht.
    /// </summary>
    private async Task<double?> TryReadOptional(EcuAddress ecu, ushort did, Func<byte[], double> decode, CancellationToken ct)
    {
        try
        {
            return decode(await elm.ReadDidAsync(ecu, did, ct));
        }
        catch (ObdException) { return null; }
        catch (TimeoutException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }

    private async Task<double?> TryRead(ushort did, Func<byte[], double> decode, CancellationToken ct)
    {
        try
        {
            var d = await elm.ReadDidAsync(Bms, did, ct);
            return decode(d);
        }
        // Einzelne fehlende Werte (NRC, NO DATA, Timeout) dürfen nicht den ganzen Messpunkt abbrechen
        catch (ObdException) { return null; }
        catch (TimeoutException) { return null; }
        catch (ArgumentOutOfRangeException) { return null; } // zu kurze Antwort
        catch (IndexOutOfRangeException) { return null; }
    }
}
