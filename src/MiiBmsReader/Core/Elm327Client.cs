using System.Text.RegularExpressions;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Core;

/// <summary>
/// Spricht einen ELM327-kompatiblen Adapter (z. B. OBDLink LX) an und
/// liest Daten per UDS-Service 0x22 (ReadDataByIdentifier).
/// Alle Anfragen laufen nacheinander – der ELM kann nichts parallel.
/// </summary>
public sealed partial class Elm327Client(IObdTransport transport) : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    /// <summary>
    /// Hält Steuergerät-Auswahl (ATSH/ATCRA) und Anfrage zusammen. Ohne diese Sperre konnten sich zwei
    /// gleichzeitige Nutzer (z. B. Live-Modus und Ladeerkennung) den Header gegenseitig umstellen –
    /// eine Anfrage landete dann beim falschen Steuergerät und lieferte keinen Wert.
    /// </summary>
    private readonly SemaphoreSlim _txLock = new(1, 1);
    private EcuAddress? _selectedEcu;

    /// <summary>
    /// Sperre für Anfragen ans Auto (alles außer AT-Befehlen). Gilt für alle Verbindungen, auch die der
    /// Hintergrunddienste. Im i-MiEV-Modus gesetzt: dort wird nur mitgehört (<see cref="MonitorAsync"/>),
    /// denn die OBD-Buchse hängt ohne Gateway direkt am Fahrzeug-CAN.
    /// </summary>
    public static volatile bool BusRequestsBlocked;

    /// <summary>Rohverkehr für die Log-Anzeige ("&gt; cmd" / "&lt; antwort").</summary>
    public event Action<string>? Log;

    public string? AdapterInfo { get; private set; }

    // ---- Verbindungsqualität (für die Statusleiste): Timeouts/Abbrüche des Adapters, nicht „NO DATA“ vom Auto
    private readonly Queue<DateTime> _linkErrors = new();
    /// <summary>Adapter-Aussetzer in Folge (Timeout, Bluetooth-Fehler); 0 nach jeder Antwort.</summary>
    public int ConsecutiveLinkErrors { get; private set; }
    public DateTime? LastLinkErrorUtc { get; private set; }
    public DateTime? LastLinkOkUtc { get; private set; }

    /// <summary>Beginn der aktuellen Aussetzer-Serie (erster Fehler nach der letzten Antwort), sonst null.</summary>
    public DateTime? FirstLinkErrorUtc { get; private set; }
    private long _pendingSinceTicks; // 0 = keine Anfrage unterwegs

    /// <summary>Seit wann die gerade laufende Anfrage auf Senden/Antwort wartet (null = keine).</summary>
    public DateTime? PendingSinceUtc
    {
        get
        {
            long t = Interlocked.Read(ref _pendingSinceTicks);
            return t == 0 ? null : new DateTime(t, DateTimeKind.Utc);
        }
    }

    /// <summary>
    /// Verbindung tot: Funkverbindung abgerissen, der Adapter antwortet mehrfach in Folge nicht,
    /// eine Aussetzer-Serie dauert schon länger als <see cref="DeadAfterSilence"/> oder eine einzelne
    /// Anfrage hängt länger als <see cref="DeadAfterHang"/> (z. B. blockierendes Schreiben auf einen toten Socket).
    /// </summary>
    public bool IsLinkDead
    {
        get
        {
            if (transport.IsClosed || ConsecutiveLinkErrors >= DeadAfterErrors) return true;
            var now = DateTime.UtcNow;
            if (ConsecutiveLinkErrors > 0 && FirstLinkErrorUtc is { } first && now - first > DeadAfterSilence) return true;
            return PendingSinceUtc is { } pending && now - pending > DeadAfterHang;
        }
    }
    public const int DeadAfterErrors = 3;
    public static readonly TimeSpan DeadAfterSilence = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan DeadAfterHang = TimeSpan.FromSeconds(25);

    /// <summary>Anzahl Adapter-Aussetzer im angegebenen Zeitraum bis jetzt.</summary>
    public int LinkErrorsWithin(TimeSpan span)
    {
        var since = DateTime.UtcNow - span;
        lock (_linkErrors) return _linkErrors.Count(t => t >= since);
    }

    private void NoteLinkError()
    {
        var now = DateTime.UtcNow;
        if (ConsecutiveLinkErrors == 0 || FirstLinkErrorUtc is null) FirstLinkErrorUtc = now;
        ConsecutiveLinkErrors++;
        LastLinkErrorUtc = now;
        lock (_linkErrors)
        {
            _linkErrors.Enqueue(now);
            while (_linkErrors.Count > 0 && now - _linkErrors.Peek() > TimeSpan.FromMinutes(10)) _linkErrors.Dequeue();
        }
    }

    /// <summary>
    /// False, wenn der Adapter keine eigenen Flow-Control-Header kann (viele günstige ELM327-Klone).
    /// Einzel-Frame-Antworten (bis 7 Byte) funktionieren trotzdem, nur längere Antworten
    /// von Steuergeräten mit "krummen" Adresspaaren (z. B. Lademanagement 765/7CF) fehlen dann.
    /// </summary>
    public bool FlowControlSupported { get; private set; } = true;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        // ATZ antwortet mit der Versionskennung, nicht mit OK
        AdapterInfo = Clean(await SendRawAsync("ATZ", TimeSpan.FromSeconds(5), ct));

        string[] setup =
        [
            "ATE0",   // Echo aus
            "ATL0",   // keine Linefeeds
            "ATS0",   // keine Leerzeichen
            "ATH1",   // CAN-IDs + PCI anzeigen (für eigenes ISO-TP-Parsing)
            "ATCAF1", // automatische Formatierung (PCI beim Senden, Flow Control)
            "ATSP6",  // ISO 15765-4 CAN, 11 bit, 500 kbit/s
        ];
        foreach (var cmd in setup)
            await ExpectOkAsync(cmd, ct);

        // Adaptives Timing ist nur eine Optimierung – manche Klone kennen es nicht
        await TryOkAsync("ATAT1", ct);

        FlowControlSupported = true;
        _selectedEcu = null;
    }

    /// <summary>Richtet Sende-Header und Empfangsfilter auf ein Steuergerät aus.</summary>
    public async Task SelectEcuAsync(EcuAddress ecu, CancellationToken ct = default)
    {
        if (_selectedEcu == ecu) return;
        await ExpectOkAsync($"ATSH{ecu.TxId:X3}", ct);
        await ExpectOkAsync($"ATCRA{ecu.RxId:X3}", ct);
        if (ecu.RxId - 8 == ecu.TxId)
        {
            // Standardfall (z. B. 7E5/7ED): ELM sendet Flow Control automatisch an RxId - 8
            if (FlowControlSupported) await TryOkAsync("ATFCSM0", ct);
        }
        else if (FlowControlSupported)
        {
            // Andere Paare (z. B. Lademanagement 765/7CF): Flow-Control-Header selbst setzen
            if (await TryOkAsync($"ATFCSH{ecu.TxId:X3}", ct))
            {
                await ExpectOkAsync("ATFCSD300000", ct);
                await ExpectOkAsync("ATFCSM1", ct);
            }
            else
            {
                FlowControlSupported = false;
                Log?.Invoke(Tf("! Adapter kann keine Flow-Control-Header (AT FC SH) – lange Antworten von " +
                            "{0:X3} sind nicht lesbar, kurze schon.", ecu.TxId));
            }
        }
        _selectedEcu = ecu;
    }

    /// <summary>
    /// UDS ReadDataByIdentifier. Gibt nur die Datenbytes (ohne 62 + DID) zurück.
    /// </summary>
    public async Task<byte[]> ReadDidAsync(EcuAddress ecu, ushort did, CancellationToken ct = default)
    {
        await _txLock.WaitAsync(ct);
        try { return await ReadDidCoreAsync(ecu, did, ct); }
        finally { _txLock.Release(); }
    }

    private async Task<byte[]> ReadDidCoreAsync(EcuAddress ecu, ushort did, CancellationToken ct)
    {
        await SelectEcuAsync(ecu, ct);
        var cmd = $"22{did:X4}";
        var raw = await SendRawAsync(cmd, TimeSpan.FromSeconds(3), ct);
        ThrowOnElmError(raw, cmd);

        byte? lastNrc = null;
        foreach (var p in IsoTpParser.Parse(raw, ecu.RxId))
        {
            if (p.Length >= 3 && p[0] == 0x7F && p[1] == 0x22)
            {
                lastNrc = p[2];
                continue; // 0x78 = "Response pending": echte Antwort folgt evtl. noch
            }
            if (p.Length >= 3 && p[0] == 0x62 && p[1] == (did >> 8) && p[2] == (did & 0xFF))
                return p[3..];
        }

        if (lastNrc is byte nrc)
            throw new UdsNegativeResponseException(did, nrc);
        throw new ObdException(Tf("Keine gültige Antwort auf {0}: {1}", cmd, Clean(raw)));
    }

    /// <summary>
    /// OBD-II Mode 01 (aktuelle Daten), z. B. PID 0x49 = Fahrpedalstellung D.
    /// Gibt nur die Datenbytes (ohne 41 + PID) zurück.
    /// </summary>
    public async Task<byte[]> ReadObdPidAsync(EcuAddress ecu, byte pid, CancellationToken ct = default)
    {
        await _txLock.WaitAsync(ct);
        try { return await ReadObdPidCoreAsync(ecu, pid, ct); }
        finally { _txLock.Release(); }
    }

    private async Task<byte[]> ReadObdPidCoreAsync(EcuAddress ecu, byte pid, CancellationToken ct)
    {
        await SelectEcuAsync(ecu, ct);
        var cmd = $"01{pid:X2}";
        var raw = await SendRawAsync(cmd, TimeSpan.FromSeconds(2), ct);
        ThrowOnElmError(raw, cmd);
        foreach (var p in IsoTpParser.Parse(raw, ecu.RxId))
        {
            if (p.Length >= 3 && p[0] == 0x41 && p[1] == pid)
                return p[2..];
        }
        throw new ObdException(Tf("Keine gültige Antwort auf {0}: {1}", cmd, Clean(raw)));
    }

    /// <summary>
    /// Hört für <paramref name="window"/> passiv auf dem CAN-Bus mit (AT MA) und liefert die Rohzeilen
    /// ("373" + Datenbytes, eine Botschaft pro Zeile). Es wird nichts ans Auto gesendet.
    /// Nur IDs mit (id &amp; mask) == (filter &amp; mask) kommen durch – der Filter läuft im Adapter,
    /// damit langsame (BLE-)Verbindungen nicht mit BUFFER FULL abbrechen.
    /// Danach sind Filter und Formatierung wieder wie nach <see cref="InitializeAsync"/>.
    /// </summary>
    public async Task<string> MonitorAsync(int filter, int mask, TimeSpan window, CancellationToken ct = default)
    {
        await _txLock.WaitAsync(ct);
        try
        {
            _selectedEcu = null;
            await ExpectOkAsync("ATCAF0", ct); // Rohdaten statt ISO-TP-Auswertung
            try
            {
                await ExpectOkAsync($"ATCF{filter:X3}", ct);
                await ExpectOkAsync($"ATCM{mask:X3}", ct);
                return await MonitorCoreAsync(window, ct);
            }
            finally
            {
                // Auch bei Abbruch zurückstellen; Fehler hier nicht über den eigentlichen Fehler legen
                try
                {
                    await SendRawAsync("ATCRA", null, CancellationToken.None); // setzt CF/CM zurück
                    await SendRawAsync("ATCAF1", null, CancellationToken.None);
                }
                catch (Exception ex) when (ex is ObdException or TimeoutException or IOException) { }
            }
        }
        finally
        {
            _txLock.Release();
        }
    }

    private async Task<string> MonitorCoreAsync(TimeSpan window, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            Log?.Invoke($"> ATMA ({window.TotalMilliseconds:0} ms)");
            Interlocked.Exchange(ref _pendingSinceTicks, DateTime.UtcNow.Ticks);
            var sb = new System.Text.StringBuilder();
            try
            {
                await transport.WriteAsync("ATMA\r", ct);
                try
                {
                    sb.Append(await transport.ReadForAsync(window, ct));
                }
                finally
                {
                    // Mithören beenden: jedes Zeichen stoppt den ELM. Kein '\r' – das würde am Prompt
                    // den letzten Befehl (ATMA) wiederholen, falls der Adapter schon selbst aufgehört hat.
                    if (!sb.ToString().Contains('>'))
                    {
                        await transport.WriteAsync(" ", CancellationToken.None);
                        sb.Append(await transport.ReadUntilPromptAsync(TimeSpan.FromSeconds(2), CancellationToken.None));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                NoteLinkError();
                throw;
            }
            finally
            {
                Interlocked.Exchange(ref _pendingSinceTicks, 0);
            }
            ConsecutiveLinkErrors = 0;
            FirstLinkErrorUtc = null;
            LastLinkOkUtc = DateTime.UtcNow;
            var raw = sb.ToString();
            var lines = raw.Split(['\r', '\n', '>'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Log?.Invoke(Tf("< {0} Zeilen: {1}", lines.Length, string.Join(" | ", lines.Take(6))));
            return raw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Sendet einen beliebigen Befehl und liefert die Rohantwort.</summary>
    public async Task<string> SendRawAsync(string cmd, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            // Manuelle Befehle (Log-Reiter) können Header/Filter umstellen → Auswahl beim nächsten Mal neu setzen
            var up = cmd.Replace(" ", "").ToUpperInvariant();
            if (up.StartsWith("ATSH") || up.StartsWith("ATCRA") || up.StartsWith("ATZ") || up.StartsWith("ATD")
                || up.StartsWith("ATWS") || up.StartsWith("ATFC") || up.StartsWith("ATSP")
                || up.StartsWith("ATCF") || up.StartsWith("ATCM") || up.StartsWith("ATCAF"))
                _selectedEcu = null;
            if (BusRequestsBlocked && !up.StartsWith("AT"))
                throw new ObdException(Tf("{0}: Anfragen ans Auto sind im i-MiEV-Modus gesperrt (nur Mithören).", cmd));
            Log?.Invoke("> " + cmd);
            string resp;
            Interlocked.Exchange(ref _pendingSinceTicks, DateTime.UtcNow.Ticks);
            try
            {
                await transport.WriteAsync(cmd + "\r", ct);
                resp = await transport.ReadUntilPromptAsync(timeout ?? TimeSpan.FromSeconds(2), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                NoteLinkError();
                throw;
            }
            finally
            {
                Interlocked.Exchange(ref _pendingSinceTicks, 0);
            }
            ConsecutiveLinkErrors = 0;
            FirstLinkErrorUtc = null;
            LastLinkOkUtc = DateTime.UtcNow;
            Log?.Invoke("< " + Clean(resp));
            return resp;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Sicherheitsfilter für manuelle Befehle aus der UI: nur AT-Befehle und
    /// UDS-Lesen (0x22). Schreib-/Steuer-Services (0x2E, 0x31, 0x10, 0x14 ...) sind gesperrt.
    /// </summary>
    public static bool IsSafeManualCommand(string cmd)
    {
        var c = cmd.Replace(" ", "").ToUpperInvariant();
        return SafeAtRegex().IsMatch(c) || SafeReadRegex().IsMatch(c);
    }

    [GeneratedRegex("^AT(I|Z|RV|DP|DPN|H[01]|S[01]|E[01]|L[01]|SH[0-9A-F]{3}|CRA[0-9A-F]{3}|AR|ST[0-9A-F]{2}|AT[012])$")]
    private static partial Regex SafeAtRegex();

    [GeneratedRegex("^22[0-9A-F]{4}$")]
    private static partial Regex SafeReadRegex();

    private async Task<bool> TryOkAsync(string cmd, CancellationToken ct)
    {
        var r = await SendRawAsync(cmd, null, ct);
        return r.Contains("OK", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ExpectOkAsync(string cmd, CancellationToken ct)
    {
        var r = await SendRawAsync(cmd, null, ct);
        if (!r.Contains("OK", StringComparison.OrdinalIgnoreCase))
            throw new ObdException(Tf("{0} fehlgeschlagen: {1}", cmd, Clean(r)));
    }

    private static void ThrowOnElmError(string raw, string cmd)
    {
        var r = raw.ToUpperInvariant();
        string[] errors = ["NO DATA", "CAN ERROR", "UNABLE TO CONNECT", "BUS ERROR", "BUFFER FULL", "STOPPED", "?"];
        foreach (var e in errors)
        {
            if (r.Contains(e))
            {
                var hint = e == "NO DATA" ? T(" – Zündung an? Steuergerät wach?") : "";
                throw new ObdException($"{cmd}: {e}{hint}");
            }
        }
    }

    private static string Clean(string s) =>
        string.Join(" | ", s.Split('\r', '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public ValueTask DisposeAsync() => transport.DisposeAsync();
}
