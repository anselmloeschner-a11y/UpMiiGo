using System.Globalization;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Core;

/// <summary>Welches Auto die App ausliest.</summary>
public enum VehicleKind
{
    /// <summary>VW e-up! / Seat Mii electric / Skoda Citigo e iV (Gen2): Abfragen per UDS 0x22.</summary>
    VwEup = 0,
    /// <summary>Mitsubishi i-MiEV / Citroën C-Zero / Peugeot iOn: nur passives Mithören auf dem CAN-Bus.</summary>
    IMiev = 1,
}

/// <summary>
/// Mitsubishi i-MiEV / Citroën C-Zero / Peugeot iOn (16 kWh, 88 Zellen LEV50, 12 Module).
/// Die Batteriewerte sendet das Auto von selbst auf den CAN-Bus. Die App hört nur zu
/// (ELM327 „AT MA“ mit Hardware-Filter) und sendet dabei nichts aufs Auto.
///
/// Quelle: Open Vehicle Monitoring System (OVMS), vehicle_mitsubishi.cpp (MIT-Lizenz),
/// sowie myimiev.com (CAN-Dekodierung, CMU-Zellformel).
/// </summary>
public static class IMievCan
{
    /// <summary>Packstrom/-spannung (ca. 100 Hz).</summary>
    public const int PackFrame = 0x373;
    /// <summary>SoC (ca. 10 Hz): Byte 0 = SoC des BMU, Byte 1 = SoC wie im Display.</summary>
    public const int SocFrame = 0x374;
    /// <summary>Zellmodule (CMU): 0x6E1–0x6E4, Byte 0 = Modulnummer 1–12.</summary>
    public const int CmuFirst = 0x6E1, CmuLast = 0x6E4;

    /// <summary>Hardware-Filter für den ELM: 0x370–0x377 (enthält 0x373 und 0x374).</summary>
    public const int PackFilter = 0x370, PackMask = 0x7F8;
    /// <summary>Hardware-Filter für den ELM: 0x6E0–0x6E7 (enthält 0x6E1–0x6E4).</summary>
    public const int CmuFilter = 0x6E0, CmuMask = 0x7F8;

    public const int ModuleCount = 12;
    public const int CellCount = 88;
    public const int TempSensorCount = 66;
    /// <summary>Module 6 und 12 haben nur 4 Zellen (und 3 Temperaturfühler), alle anderen 8 (und 6).</summary>
    public static readonly int[] CellsPerModule = [8, 8, 8, 8, 8, 4, 8, 8, 8, 8, 8, 4];
    public static readonly int[] TempsPerModule = [6, 6, 6, 6, 6, 3, 6, 6, 6, 6, 6, 3];
    /// <summary>Nennkapazität der LEV50-Zellen.</summary>
    public const double NominalCapacityAh = 50.0;

    /// <summary>Erste Zelle (0-basiert) eines Moduls (0-basiert).</summary>
    public static int FirstCellOfModule(int module) => CellsPerModule.Take(module).Sum();

    /// <summary>Modul (0-basiert) einer Zelle (0-basiert).</summary>
    public static int ModuleOfCell(int cell)
    {
        for (int m = 0, start = 0; m < ModuleCount; start += CellsPerModule[m], m++)
            if (cell < start + CellsPerModule[m]) return m;
        return ModuleCount - 1;
    }

    public static bool IsSmallModule(int cmuId) => cmuId is 6 or 12;
}

public static class IMievDecoder
{
    /// <summary>
    /// Eine Zeile aus dem ELM-Mithörmodus (ATH1, ATCAF0): 3 Hex-Zeichen CAN-ID, dann die Datenbytes.
    /// Leerzeichen (falls ATS0 nicht greift) werden ignoriert.
    /// </summary>
    public static bool TryParseMonitorLine(string line, out int id, out byte[] data)
    {
        id = 0;
        data = [];
        var s = line.Replace(" ", "").Trim().ToUpperInvariant();
        if (s.Length < 5 || (s.Length - 3) % 2 != 0 || s.Length > 3 + 16) return false;
        foreach (var c in s)
            if (!Uri.IsHexDigit(c)) return false;
        id = int.Parse(s[..3], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        data = Convert.FromHexString(s[3..]);
        return true;
    }

    /// <summary>Zellspannung der CMU-Botschaften: Rohwert × 5 mV + 2,1 V.</summary>
    public static double CellVoltage(byte hi, byte lo) => (hi * 256 + lo) * 0.005 + 2.1;

    /// <summary>Temperatur der CMU-Botschaften: Rohwert − 50 °C.</summary>
    public static double Temp(byte raw) => raw - 50.0;

    /// <summary>
    /// Packstrom in A nach App-Konvention (positiv = Entladen). OVMS: (raw − 32768) × 0,01 mit positiv = Laden.
    /// </summary>
    public static double PackCurrent(byte hi, byte lo) => -((hi * 256 + lo) - 32768) * 0.01;

    /// <summary>Packspannung in V.</summary>
    public static double PackVoltage(byte hi, byte lo) => (hi * 256 + lo) * 0.1;

    /// <summary>SoC in % aus 0x374 (Rohwert − 10) / 2. Werte ≤ 10 gelten als ungültig.</summary>
    public static double? Soc(byte raw) => raw > 10 ? (raw - 10) * 0.5 : null;

    /// <summary>
    /// Wendet eine CAN-Botschaft auf den Schnappschuss an. Liefert true, wenn sie bekannt war.
    /// Der Schnappschuss muss mit <see cref="BmsSnapshot.UseLayout"/> auf 88 Zellen / 66 Temperaturen stehen.
    /// </summary>
    public static bool Apply(int id, byte[] d, BmsSnapshot s)
    {
        switch (id)
        {
            case IMievCan.PackFrame when d.Length >= 6:
                s.PackCurrent = PackCurrent(d[2], d[3]);
                s.PackVoltage = PackVoltage(d[4], d[5]);
                return true;

            case IMievCan.SocFrame when d.Length >= 2:
                if (Soc(d[0]) is double bmu) s.SocAbsolute = bmu;
                if (Soc(d[1]) is double disp) { s.SocDisplay = disp; s.SocDisplayReadUtc = DateTime.UtcNow; }
                return true;

            case >= IMievCan.CmuFirst and <= IMievCan.CmuLast when d.Length >= 8:
                return ApplyCmu(id - IMievCan.CmuFirst, d, s);
        }
        return false;
    }

    /// <summary>
    /// CMU-Botschaft 0x6E1+pid: je 2 Zellspannungen (Byte 4–7) und bis zu 2 Temperaturen.
    /// Zuordnung wie OVMS: Modul 6 hat nur 4 Zellen / 3 Fühler, daher ab Modul 7 um 4 bzw. 3 verschoben.
    /// </summary>
    private static bool ApplyCmu(int pid, byte[] d, BmsSnapshot s)
    {
        int cmu = d[0] & 0x0F; // oberes Halbbyte enthält manchmal Statusbits
        if (cmu is < 1 or > IMievCan.ModuleCount) return false;
        bool small = IMievCan.IsSmallModule(cmu);
        if (small && pid >= 2) return false; // gibt es bei 4-Zellen-Modulen nicht

        int vi = (cmu - 1) * 8 + 2 * pid;
        int ti = (cmu - 1) * 6 + 2 * pid;
        if (cmu >= 7) { vi -= 4; ti -= 3; }

        SetCell(s, vi, CellVoltage(d[4], d[5]));
        SetCell(s, vi + 1, CellVoltage(d[6], d[7]));

        if (pid == 0)
        {
            SetTemp(s, ti, Temp(d[2]));
            SetTemp(s, ti + 1, Temp(d[3]));
        }
        else if (pid <= 2) // 0x6E4 trägt keine eigenen Fühler
        {
            SetTemp(s, ti, Temp(d[1]));
            if (!small) SetTemp(s, ti + 1, Temp(d[2]));
        }
        return true;
    }

    private static void SetCell(BmsSnapshot s, int i, double v)
    {
        // Plausibilität: Rohwert 0 (2,1 V) oder 0xFFFF (~330 V) heißt „kein Messwert“
        if (i >= 0 && i < s.CellVoltages.Length && v is > 2.2 and < 4.5) s.CellVoltages[i] = v;
    }

    private static void SetTemp(BmsSnapshot s, int i, double t)
    {
        if (i >= 0 && i < s.CellTemps.Length && t is > -40 and < 100) s.CellTemps[i] = t;
    }

    /// <summary>
    /// Wertet die komplette Ausgabe eines Mithör-Fensters aus. Liefert die Anzahl erkannter Botschaften.
    /// Fehlermeldungen des ELM (BUFFER FULL, CAN ERROR …) werden übersprungen.
    /// </summary>
    public static int ApplyMonitorOutput(string raw, BmsSnapshot s)
    {
        int n = 0;
        foreach (var line in raw.Split(['\r', '\n', '>'], StringSplitOptions.RemoveEmptyEntries))
            if (TryParseMonitorLine(line, out var id, out var d) && Apply(id, d, s)) n++;
        return n;
    }

    /// <summary>Aus Einzelzellen/Fühlern abgeleitete Werte (Min/Max, mittlere Temperatur) neu setzen.</summary>
    public static void UpdateDerived(BmsSnapshot s)
    {
        var cells = s.CellVoltages.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        s.CellVoltageMax = cells.Length > 0 ? cells.Max() : null;
        s.CellVoltageMin = cells.Length > 0 ? cells.Min() : null;
        var temps = s.CellTemps.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        s.PackTemp = temps.Length > 0 ? Math.Round(temps.Average(), 1) : null;
    }
}

/// <summary>Ergebnis eines Lesedurchgangs (für Statuszeile und Log).</summary>
public readonly record struct IMievReadResult(int PackFrames, int CmuFrames, int CellsKnown, int TempsKnown)
{
    public bool AnyData => PackFrames + CmuFrames > 0;
}

/// <summary>
/// Liest die i-MiEV-Werte rein passiv: zwei kurze Mithör-Fenster pro Durchgang.
/// Zellwerte bleiben zwischen den Durchgängen stehen und werden laufend überschrieben.
/// </summary>
public sealed class IMievReader(Elm327Client elm)
{
    /// <summary>0x373 kommt ~100×/s, 0x374 ~10×/s: 400 ms reichen sicher.</summary>
    public static TimeSpan PackWindow { get; set; } = TimeSpan.FromMilliseconds(400);
    /// <summary>
    /// Die 48 CMU-Botschaften (12 Module × 4) kommen laut OVMS je ID ~25×/s mit wechselnder Modulnummer,
    /// ein voller Umlauf dauert also ~0,5 s. 1,5 s lassen Reserve; am Auto prüfen.
    /// </summary>
    public static TimeSpan CmuWindow { get; set; } = TimeSpan.FromMilliseconds(1500);

    public async Task<IMievReadResult> ReadAsync(BmsSnapshot s, bool cells, CancellationToken ct = default)
    {
        s.UseLayout(IMievCan.CellCount, IMievCan.TempSensorCount);
        var raw = await elm.MonitorAsync(IMievCan.PackFilter, IMievCan.PackMask, PackWindow, ct);
        int pack = IMievDecoder.ApplyMonitorOutput(raw, s);
        int cmu = 0;
        if (cells)
        {
            raw = await elm.MonitorAsync(IMievCan.CmuFilter, IMievCan.CmuMask, CmuWindow, ct);
            cmu = IMievDecoder.ApplyMonitorOutput(raw, s);
            if (cmu > 0) s.CellsReadAt = DateTime.Now;
        }
        IMievDecoder.UpdateDerived(s);
        return new IMievReadResult(pack, cmu,
            s.CellVoltages.Count(v => v.HasValue), s.CellTemps.Count(v => v.HasValue));
    }

    /// <summary>Kurztext für die Statuszeile.</summary>
    public static string Describe(IMievReadResult r) => r.AnyData
        ? Tf("{0} von {1} Zellen, {2} von {3} Fühlern", r.CellsKnown, IMievCan.CellCount, r.TempsKnown, IMievCan.TempSensorCount)
        : T("Keine CAN-Botschaften empfangen – Zündung an (READY)?");
}
