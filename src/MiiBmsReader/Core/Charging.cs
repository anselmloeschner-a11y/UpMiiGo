using System.Globalization;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Core;

// =====================================================================================
// Ladekurve: Ladevorgänge automatisch erkennen und wie Fahrten aufzeichnen
// =====================================================================================

/// <summary>
/// Erkennt Beginn und Ende eines Ladevorgangs aus dem Akku-Strom.
/// Beginn: Strom mindestens <see cref="StartHoldSeconds"/> lang unter <see cref="StartCurrentA"/>
/// und das Auto steht (Geschwindigkeit 0 oder nicht lesbar – beim Laden schläft das Motorsteuergerät meist).
/// Ende: Strom <see cref="EndHoldSeconds"/> lang über <see cref="EndCurrentA"/> (oder kein Wert mehr).
/// Den Gangwahlhebel nutzen wir nicht: Das Motorsteuergerät antwortet beim Laden nicht und kennt kein „P“.
/// </summary>
public sealed class ChargeDetector
{
    public const double StartCurrentA = -5;
    public const double EndCurrentA = -1;
    public const double StartHoldSeconds = 30;
    public const double EndHoldSeconds = 120;

    public enum Event { None, Started, Ended }

    public bool IsCharging { get; private set; }
    /// <summary>Zeitpunkt, seit dem die Startbedingung erfüllt ist (Kandidat), sonst null.</summary>
    public DateTime? CandidateSinceUtc { get; private set; }
    public bool IsCandidate => CandidateSinceUtc is not null;
    /// <summary>Von Hand gestartet: endet nicht automatisch, nur per <see cref="ForceStop"/>.</summary>
    public bool Manual { get; private set; }
    /// <summary>Nach einem Stopp von Hand: erst wieder erkennen, wenn zwischendurch kein Ladestrom floss.</summary>
    public bool SuppressUntilIdle { get; private set; }

    /// <summary>Ladevorgang von Hand starten (z. B. wenn die Erkennung nicht anspringt).</summary>
    public void ForceStart(DateTime utc)
    {
        IsCharging = true;
        Manual = true;
        SuppressUntilIdle = false;
        CandidateSinceUtc = null;
        LastChargingUtc = utc;
    }

    /// <summary>Ladevorgang von Hand beenden. Die Erkennung startet erst nach dem nächsten Ladeende neu.</summary>
    public void ForceStop()
    {
        Reset();
        SuppressUntilIdle = true;
    }

    /// <summary>Zurück in den Ruhezustand (z. B. nach Verbindungsverlust).</summary>
    public void Reset()
    {
        IsCharging = false;
        Manual = false;
        CandidateSinceUtc = null;
    }
    /// <summary>Letzter Zeitpunkt, an dem noch geladen wurde (Ende der Ladung).</summary>
    public DateTime? LastChargingUtc { get; private set; }

    public Event Feed(DateTime utc, double? currentA, double? speedKmh)
    {
        bool charging = currentA is { } a && a < StartCurrentA;
        bool standing = speedKmh is null || speedKmh < 1;

        if (!IsCharging)
        {
            // Einzelne fehlende Antwort (Batteriesteuergerät kurz beschäftigt, Kollision mit anderer Abfrage)
            // setzt den Start-Zähler nicht zurück – nur ein gemessener Strom über der Schwelle oder Fahren.
            if (currentA is null) return Event.None;
            if (SuppressUntilIdle)
            {
                if (currentA >= EndCurrentA) SuppressUntilIdle = false;
                return Event.None;
            }
            if (charging && standing)
            {
                CandidateSinceUtc ??= utc;
                if ((utc - CandidateSinceUtc.Value).TotalSeconds >= StartHoldSeconds)
                {
                    IsCharging = true;
                    LastChargingUtc = utc;
                    return Event.Started;
                }
            }
            else CandidateSinceUtc = null;
            return Event.None;
        }

        // läuft: Ende erst, wenn länger kein nennenswerter Ladestrom mehr fließt
        if (currentA is { } c && c < EndCurrentA)
        {
            LastChargingUtc = utc;
            return Event.None;
        }
        if (Manual) return Event.None; // von Hand gestartet → nur von Hand beenden
        if ((utc - LastChargingUtc!.Value).TotalSeconds >= EndHoldSeconds)
        {
            IsCharging = false;
            CandidateSinceUtc = null;
            return Event.Ended;
        }
        return Event.None;
    }
}

/// <summary>Kennzahlen eines Ladevorgangs, aus den Messpunkten berechnet.</summary>
public sealed record ChargeStats(
    DateTime StartUtc, DateTime EndUtc, double EnergyKWh, double? PeakKw, double? AvgKw,
    double? SocStart, double? SocEnd, double? TempStart, double? TempEnd, double? TempMax,
    double? CellMaxV, double? Minutes10To80, bool IsDc)
{
    /// <summary>Bordladegerät schafft höchstens 7,2 kW – alles darüber ist DC.</summary>
    public const double DcThresholdKw = 7.5;

    public TimeSpan Duration => EndUtc - StartUtc;
    public string Kind => IsDc ? "DC" : "AC";

    /// <summary>Ladeleistung (positiv) eines Messpunkts in kW.</summary>
    public static double? ChargeKw(RecordSample s) => s[RecordChannels.PackKw] is { } kw ? -kw : null;

    private static double? Soc(RecordSample s) => s[RecordChannels.Soc] ?? s[RecordChannels.SocAbs];

    public static ChargeStats Compute(IReadOnlyList<RecordSample> samples)
    {
        if (samples.Count == 0)
            return new(DateTime.MinValue, DateTime.MinValue, 0, null, null, null, null, null, null, null, null, null, false);

        double kwh = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            if (ChargeKw(samples[i - 1]) is not { } p0 || ChargeKw(samples[i]) is not { } p1) continue;
            double h = (samples[i].TimeUtc - samples[i - 1].TimeUtc).TotalHours;
            if (h is > 0 and < 0.05) kwh += Math.Max(0, (p0 + p1) / 2) * h; // Lücken > 3 min auslassen
        }
        var kws = samples.Select(ChargeKw).Where(v => v is not null).Select(v => v!.Value).ToList();
        double? peak = kws.Count > 0 ? kws.Max() : null;
        var start = samples[0].TimeUtc;
        var end = samples[^1].TimeUtc;
        double hours = (end - start).TotalHours;
        double? avg = hours > 0.01 ? kwh / hours : kws.Count > 0 ? kws.Average() : null;

        var socs = samples.Where(s => Soc(s) is not null).ToList();
        var temps = samples.Select(s => s[RecordChannels.BatTemp]).Where(v => v is not null).Select(v => v!.Value).ToList();
        var cellMax = samples.Select(s => s[RecordChannels.CellMax]).Where(v => v is not null).Select(v => v!.Value).ToList();

        // Zeit von 10 auf 80 % – nur wenn der Vorgang bei höchstens 10 % begann und 80 % erreichte
        double? t1080 = null;
        if (socs.Count > 1 && Soc(socs[0]) <= 10 && socs.FirstOrDefault(s => Soc(s) >= 80) is { } at80)
        {
            var at10 = socs.Last(s => Soc(s) <= 10 && s.TimeUtc <= at80.TimeUtc);
            t1080 = (at80.TimeUtc - at10.TimeUtc).TotalMinutes;
        }

        return new ChargeStats(start, end, kwh, peak, avg,
            socs.Count > 0 ? Soc(socs[0]) : null, socs.Count > 0 ? Soc(socs[^1]) : null,
            temps.Count > 0 ? temps[0] : null, temps.Count > 0 ? temps[^1] : null, temps.Count > 0 ? temps.Max() : null,
            cellMax.Count > 0 ? cellMax.Max() : null, t1080, peak > DcThresholdKw);
    }
}

/// <summary>
/// Ergebnis einer Prüfung der Ladeerkennung – für die Diagnoseanzeige auf der Seite „Ladekurve“.
/// </summary>
/// <param name="CurrentA">Akku-Strom (negativ = Laden), null = keine Antwort.</param>
/// <param name="SpeedAsked">Geschwindigkeit wurde abgefragt (nur bei Ladestrom).</param>
/// <param name="SpeedKmh">Antwort des Motorsteuergeräts, null = keine Antwort (gilt als Stillstand).</param>
/// <param name="CandidateSeconds">So lange sind die Startbedingungen schon erfüllt.</param>
public sealed record ChargeCheck(DateTime Utc, double? CurrentA, bool SpeedAsked, double? SpeedKmh,
    double CandidateSeconds, bool Paused, string? Error);

/// <summary>
/// Überwacht über eine bestehende Adapterverbindung, ob geladen wird, und zeichnet den Ladevorgang auf.
/// Ohne Ladung wird alle 10 s nur der Akku-Strom gelesen (eine Anfrage), damit der Bus kaum belastet wird.
/// </summary>
public sealed class ChargeMonitor(RecordingStore store, Func<DateTime>? clock = null)
{
    public const int IntervalSeconds = 10;
    /// <summary>Hintergrundmodus: so lange ohne Ladebeginn warten, dann aufgeben.</summary>
    public static readonly TimeSpan BackgroundGiveUp = TimeSpan.FromMinutes(3);
    /// <summary>So viele Fehlversuche in Folge (≈ 1 min) beenden einen laufenden Ladevorgang.</summary>
    public const int MaxFailures = 6;

    private readonly Func<DateTime> _clock = clock ?? (() => DateTime.UtcNow);

    public ChargeDetector Detector { get; } = new();
    public RecordingMeta? Current { get; private set; }
    public RecordSample? LastSample { get; private set; }
    /// <summary>Letzte Prüfung (für die Diagnoseanzeige).</summary>
    public ChargeCheck? LastCheck { get; private set; }
    /// <summary>Nach jeder Prüfung (alle 10 s).</summary>
    public event Action<ChargeCheck>? Checked;

    public event Action<RecordingMeta>? Started;
    public event Action<RecordSample, RecordingMeta>? SampleRecorded;
    public event Action<RecordingMeta>? Finished;

    private int _request; // 0 = nichts, 1 = Start von Hand, 2 = Stopp von Hand
    private CancellationTokenSource? _wakeCts;

    /// <summary>Ladeaufzeichnung sofort von Hand starten (bei der nächsten Gelegenheit, ohne 30-s-Prüfung).</summary>
    public void RequestManualStart() => Poke(1);

    /// <summary>Laufende Ladeaufzeichnung sofort beenden.</summary>
    public void RequestManualStop() => Poke(2);

    private void Poke(int request)
    {
        Interlocked.Exchange(ref _request, request);
        try { _wakeCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Warten, vorzeitig beendet durch einen Start-/Stopp-Wunsch.</summary>
    private async Task WaitAsync(TimeSpan t, CancellationToken ct)
    {
        using var w = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _wakeCts = w;
        try
        {
            if (Volatile.Read(ref _request) != 0) return;
            await Delay(t, w.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        finally { _wakeCts = null; }
    }

    /// <summary>Optionale Wartezeit (Tests ersetzen sie).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <summary>
    /// Hintergrundmodus: Die Schleife endet nach einem Ladevorgang oder wenn nach
    /// <see cref="BackgroundGiveUp"/> keiner begonnen hat. Kann während des Laufs umgeschaltet werden
    /// (z. B. wenn die App geschlossen wird, während geladen wird).
    /// </summary>
    public volatile bool StopWhenIdle;

    /// <summary>Läuft bis <paramref name="ct"/> abgebrochen wird (oder im Hintergrundmodus bis zum Ende, s. o.).</summary>
    public async Task RunAsync(Elm327Client elm, BmsSnapshot snapshot, CancellationToken ct, Func<bool>? paused = null)
    {
        var bms = new BmsReader(elm);
        var pre = new List<RecordSample>();
        var tail = new List<RecordSample>();
        RecordingWriter? writer = null;
        var since = _clock();
        int failures = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var t0 = _clock();
                switch (Interlocked.Exchange(ref _request, 0))
                {
                    case 1 when writer is null:
                        Detector.ForceStart(t0);
                        writer = store.Create(t0, IntervalSeconds, ChargeName(t0));
                        Current = writer.Meta;
                        pre.Clear();
                        tail.Clear();
                        Started?.Invoke(writer.Meta);
                        break;
                    case 2 when writer is not null:
                        Detector.ForceStop();
                        tail.Clear();
                        Finish(ref writer, t0);
                        if (StopWhenIdle) return;
                        break;
                }
                if (paused?.Invoke() == true && writer is null)
                {
                    pre.Clear();
                    Report(new ChargeCheck(t0, null, false, null, 0, true, null));
                    await WaitAsync(TimeSpan.FromSeconds(IntervalSeconds), ct);
                    continue;
                }

                var ev = ChargeDetector.Event.None;
                RecordSample? s = null;
                double? current = null, speed = null;
                bool speedAsked = false;
                string? error = null;
                try
                {
                    current = await ReadAsync(elm, MiiBmsDids.Bms, MiiBmsDids.PackCurrent, MiiBmsDecoder.PackCurrent, ct);
                    failures = current is null ? failures + 1 : 0;

                    if (Detector.IsCharging || current < ChargeDetector.StartCurrentA)
                    {
                        await bms.ReadSummaryAsync(snapshot, ct);
                        s = new RecordSample { TimeUtc = t0 };
                        s[RecordChannels.Soc] = snapshot.SocDisplay;
                        s[RecordChannels.SocAbs] = snapshot.SocAbsolute;
                        s[RecordChannels.PackV] = snapshot.PackVoltage;
                        s[RecordChannels.PackA] = snapshot.PackCurrent ?? current;
                        s[RecordChannels.PackKw] = snapshot.PowerKw;
                        s[RecordChannels.BatTemp] = snapshot.PackTemp;
                        s[RecordChannels.CellMax] = snapshot.CellVoltageMax;
                        s[RecordChannels.CellMin] = snapshot.CellVoltageMin;
                        s[RecordChannels.CellDelta] = snapshot.CellVoltageDelta * 1000;
                        current = s[RecordChannels.PackA];
                        // Steht das Auto? (Motorsteuergerät schläft beim Laden meist → null = steht)
                        if (!Detector.IsCharging)
                        {
                            speedAsked = true;
                            speed = await ReadNullableAsync(elm, MiiBmsDids.MotorElectronics, DriveDids.Speed, DriveDecoder.Speed, ct);
                        }
                    }

                    ev = Detector.Feed(t0, current, speed);
                    if (Detector.IsCandidate && !Detector.IsCharging && s is not null) pre.Add(s);
                    else if (!Detector.IsCharging) pre.Clear();

                    if (ev == ChargeDetector.Event.Started)
                    {
                        var startUtc = pre.Count > 0 ? pre[0].TimeUtc : t0;
                        writer = store.Create(startUtc, IntervalSeconds, ChargeName(startUtc));
                        Current = writer.Meta;
                        foreach (var p in pre) writer.Append(p);
                        if (s is not null) writer.Append(s);
                        pre.Clear();
                        LastSample = s;
                        Started?.Invoke(writer.Meta);
                        if (s is not null) SampleRecorded?.Invoke(s, writer.Meta);
                    }
                    else if (Detector.IsCharging && writer is not null && s is not null)
                    {
                        // Punkte ohne Ladestrom erst zurückhalten: Geht es weiter (z. B. kurze Pause der Säule),
                        // werden sie nachgetragen, endet der Vorgang, fallen sie weg.
                        if (Detector.LastChargingUtc == t0 || Detector.Manual)
                        {
                            foreach (var p in tail) writer.Append(p);
                            tail.Clear();
                            writer.Append(s);
                        }
                        else tail.Add(s);
                        LastSample = s;
                        SampleRecorded?.Invoke(s, writer.Meta);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Einzelner Fehler (z. B. Speichern, unerwartete Antwort) darf die Erkennung nicht beenden
                    error = ex.Message;
                    failures++;
                }
                Report(new ChargeCheck(t0, current, speedAsked, speed,
                    Detector.CandidateSinceUtc is { } cs ? (t0 - cs).TotalSeconds : 0, false, error));

                bool lost = failures >= MaxFailures;
                if (ev == ChargeDetector.Event.Ended || (lost && writer is not null))
                {
                    tail.Clear();
                    Detector.Reset();
                    Finish(ref writer, Detector.LastChargingUtc ?? t0);
                    if (StopWhenIdle) return;
                }
                if (StopWhenIdle && writer is null && !Detector.IsCandidate
                    && (lost || _clock() - since >= BackgroundGiveUp))
                    return;

                var wait = t0 + TimeSpan.FromSeconds(IntervalSeconds) - _clock();
                if (wait > TimeSpan.Zero) await WaitAsync(wait, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (writer is not null) Finish(ref writer, Detector.LastChargingUtc ?? _clock());
        }
    }

    private void Report(ChargeCheck c)
    {
        LastCheck = c;
        Checked?.Invoke(c);
    }

    private void Finish(ref RecordingWriter? writer, DateTime endUtc)
    {
        if (writer is null) return;
        writer.Complete(endUtc);
        var meta = writer.Meta;
        writer.Dispose();
        writer = null;
        Current = null;
        Finished?.Invoke(meta);
    }

    public static string ChargeName(DateTime startUtc) =>
        T("Laden ") + startUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static async Task<double?> ReadAsync(Elm327Client elm, EcuAddress ecu, ushort did, Func<byte[], double> decode, CancellationToken ct)
    {
        try { return decode(await elm.ReadDidAsync(ecu, did, ct)); }
        catch (ObdException) { return null; }
        catch (TimeoutException) { return null; }
        catch (IOException) { return null; }
        catch (ArgumentOutOfRangeException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }

    private static async Task<double?> ReadNullableAsync(Elm327Client elm, EcuAddress ecu, ushort did, Func<byte[], double?> decode, CancellationToken ct)
    {
        try { return decode(await elm.ReadDidAsync(ecu, did, ct)); }
        catch (ObdException) { return null; }
        catch (TimeoutException) { return null; }
        catch (IOException) { return null; }
        catch (ArgumentOutOfRangeException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }
}
