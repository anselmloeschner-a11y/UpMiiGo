using static MiiBmsReader.Core.Loc;
namespace MiiBmsReader.Core;

/// <summary>
/// Abstrakte Verbindung zum ELM327-kompatiblen Adapter (Bluetooth, WLAN, USB, Simulator ...).
/// </summary>
public interface IObdTransport : IAsyncDisposable
{
    /// <summary>Schreibt einen Befehl (inkl. abschließendem '\r').</summary>
    Task WriteAsync(string text, CancellationToken ct);

    /// <summary>Liest, bis der ELM-Prompt '&gt;' kommt, und liefert alles davor.</summary>
    Task<string> ReadUntilPromptAsync(TimeSpan timeout, CancellationToken ct);

    /// <summary>True, sobald die Verbindung abgerissen ist (z. B. außer Reichweite).</summary>
    bool IsClosed => false;

    /// <summary>
    /// Sammelt alles, was in <paramref name="duration"/> ankommt, ohne auf den Prompt zu warten
    /// (für den Mithörmodus AT MA). Endet früher, sobald ein Prompt '&gt;' kommt (z. B. BUFFER FULL).
    /// </summary>
    Task<string> ReadForAsync(TimeSpan duration, CancellationToken ct) =>
        throw new NotSupportedException("ReadForAsync");
}

public class ObdException(string message) : Exception(message);

public sealed class UdsNegativeResponseException(ushort did, byte nrc)
    : ObdException(Tf("Negative Antwort auf DID 0x{0:X4}: NRC 0x{1:X2} ({2})", did, nrc, Describe(nrc)))
{
    public ushort Did { get; } = did;
    public byte Nrc { get; } = nrc;

    public static string Describe(byte nrc) => nrc switch
    {
        0x11 => T("Service nicht unterstützt"),
        0x12 => T("Sub-Funktion nicht unterstützt"),
        0x13 => T("falsche Länge"),
        0x22 => T("Bedingungen nicht erfüllt"),
        0x31 => T("DID nicht vorhanden"),
        0x33 => T("Zugriff verweigert"),
        0x7F => T("Service in aktueller Sitzung nicht unterstützt"),
        _ => T("unbekannt")
    };
}

/// <summary>11-bit-CAN-Adressen eines Steuergeräts (Anfrage / Antwort).</summary>
public readonly record struct EcuAddress(int TxId, int RxId);
