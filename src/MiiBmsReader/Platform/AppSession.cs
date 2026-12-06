using Android.Content;
using MiiBmsReader.Core;

namespace MiiBmsReader.Platform;

/// <summary>
/// Zustand, der Activity und Aufzeichnungsdienst gemeinsam nutzen:
/// Adapterverbindung, aktuelle Messwerte, laufende Aufzeichnung.
/// Lebt so lange wie der App-Prozess (der Dienst hält ihn beim Aufzeichnen am Leben).
/// </summary>
public static class AppSession
{
    private const string Prefs = "upmiigo";

    public static Elm327Client? Elm { get; private set; }
    public static BmsReader? Reader { get; private set; }
    public static VehicleSampler? Sampler { get; private set; }
    public static BmsSnapshot Snapshot { get; } = new();

    // ---------------------------------------------------------------- Standort (gemeinsam genutzt)

    private static AndroidLocationSource? _location;
    private static int _locationUsers;

    /// <summary>Startet GPS (falls nötig) und zählt die Nutzer mit. Mit <see cref="ReleaseLocation"/> wieder freigeben.</summary>
    public static AndroidLocationSource AcquireLocation(Context ctx)
    {
        if (_location is null)
        {
            var loc = new AndroidLocationSource(ctx.ApplicationContext!);
            loc.Start(); // wirft SecurityException ohne Berechtigung
            _location = loc;
        }
        _locationUsers++;
        return _location;
    }

    public static void ReleaseLocation()
    {
        if (_locationUsers > 0) _locationUsers--;
        if (_locationUsers == 0 && _location is not null)
        {
            _location.Stop();
            _location = null;
        }
    }

    public static AndroidLocationSource? Location => _location;

    /// <summary>Standort der laufenden Aufzeichnung; kann nachgereicht werden (siehe RecordingService).</summary>
    public static SwitchableLocationSource RecordingLocation { get; } = new();

    private static RecordingStore? _store;
    public static RecordingStore Store(Context ctx) =>
        _store ??= new RecordingStore(System.IO.Path.Combine(ctx.FilesDir!.AbsolutePath, "recordings"));

    private static SohStore? _soh;
    public static SohStore Soh(Context ctx) =>
        _soh ??= new SohStore(System.IO.Path.Combine(ctx.FilesDir!.AbsolutePath, "soh", "points.json"));

    /// <summary>Ergebnis der letzten Hintergrundabfrage (Zeit + Text), für die SOH-Seite.</summary>
    public static (DateTime Utc, string Text)? LastSohAttempt(Context ctx)
    {
        var p = ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;
        var ticks = p.GetLong("sohLastTicks", 0);
        return ticks == 0 ? null : (new DateTime(ticks, DateTimeKind.Utc), p.GetString("sohLastText", "") ?? "");
    }

    public static void SetLastSohAttempt(Context ctx, string text)
    {
        ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!.Edit()!
            .PutLong("sohLastTicks", DateTime.UtcNow.Ticks)!
            .PutString("sohLastText", text)!
            .Apply();
        SohAttempted?.Invoke();
    }

    public static event Action? SohAttempted;

    /// <summary>True, solange die Hintergrundabfrage den Adapter belegt.</summary>
    public static volatile bool SohJobBusy;

    /// <summary>
    /// Liest einen SOH-Datenpunkt über die bestehende Verbindung und speichert ihn
    /// (nur wenn die Erfassung eingeschaltet ist). Fehler werden geschluckt.
    /// </summary>
    public static async Task<bool> CaptureSohPointAsync(Context ctx, string source, CancellationToken ct = default)
    {
        if (!SohEnabled || IsIMiev || Elm is not { } elm || SprintLink.Armed) return false;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            var point = await SohSampler.ReadAsync(elm, source, cts.Token);
            return point is not null && Soh(ctx).Add(point);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- Verbindung

    /// <param name="background">
    /// true: Verbindung wurde vom Hintergrunddienst für einen Ladevorgang aufgebaut. Sie wird nach dem Laden
    /// automatisch wieder getrennt (außer die App übernimmt sie, siehe <see cref="AdoptBackgroundConnection"/>).
    /// </param>
    public static void SetConnection(Elm327Client? elm, bool background = false)
    {
        StopChargeMonitor();
        StopTripWatch();
        Elm = elm;
        Reader = elm is null ? null : new BmsReader(elm);
        Sampler = elm is null ? null : new VehicleSampler(elm, Snapshot) { CellsEverySeconds = CellsEverySeconds };
        ConnectionOwnedByBackground = elm is not null && background;
        // Überwachung zuerst starten: sie muss laufen, auch wenn unten etwas schiefgeht
        if (elm is not null) { LinkLostUtc = null; StartLinkWatch(elm); }
        else { _linkWatchCts?.Cancel(); _linkWatchCts = null; _watchedElm = null; }
        // i-MiEV: nur mithören – Ladeerkennung und Fahrtstart fragen per UDS ab und bleiben aus
        if (elm is not null && !IsIMiev) StartChargeMonitor(elm, background);
        if (elm is not null && !IsIMiev) StartTripWatch(elm);
        RaiseConnectionChanged();
    }

    public static event Action? ConnectionChanged;

    // ---------------------------------------------------------------- Verbindungsabriss / neu verbinden

    /// <summary>True, solange nach einem Abriss automatisch neu verbunden wird.</summary>
    public static bool Reconnecting => _reconnectCts is not null;
    public static int ReconnectAttempt { get; private set; }
    /// <summary>Gerade läuft ein Verbindungsversuch (Socket belegt).</summary>
    public static bool ReconnectBusy { get; private set; }
    /// <summary>Wann der nächste automatische Versuch startet (für den Countdown in der Statusleiste).</summary>
    public static DateTime? NextReconnectUtc { get; private set; }
    public static DateTime? LinkLostUtc { get; private set; }
    /// <summary>So lange wird nach einem Abriss automatisch weiter versucht, wenn die App nicht sichtbar ist.</summary>
    public static readonly TimeSpan ReconnectGiveUp = TimeSpan.FromMinutes(30);
    /// <summary>Zeitlimit für einen einzelnen Versuch (Bluetooth-Aufbau + ELM-Initialisierung).</summary>
    public static readonly TimeSpan ReconnectAttemptTimeout = TimeSpan.FromSeconds(25);
    /// <summary>True, solange die App im Vordergrund ist: dann wird ohne Zeitgrenze weiter neu verbunden.</summary>
    public static volatile bool AppVisible;

    private static CancellationTokenSource? _linkWatchCts, _reconnectCts, _reconnectWaitCts;
    private static Elm327Client? _watchedElm;
    private static int _linkLostBusy;
    private static DateTime? _seenDeadUtc;

    /// <summary>ConnectionChanged auslösen; ein fehlerhafter Empfänger darf die Verbindungslogik nicht abbrechen.</summary>
    private static void RaiseConnectionChanged()
    {
        if (ConnectionChanged is not { } h) return;
        foreach (var d in h.GetInvocationList())
        {
            try { ((Action)d)(); }
            catch (Exception ex) { Android.Util.Log.Warn("UpMiiGo", "ConnectionChanged: " + ex); }
        }
    }

    /// <summary>Prüft alle 2 s, ob die Verbindung abgerissen ist (Funk weg oder Adapter antwortet nicht mehr).</summary>
    private static void StartLinkWatch(Elm327Client elm)
    {
        _linkWatchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _linkWatchCts = cts;
        _watchedElm = elm;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested && Elm == elm)
                {
                    try { await Task.Delay(2000, cts.Token); } catch (OperationCanceledException) { return; }
                    if (Elm != elm) return;
                    bool dead;
                    try { dead = elm.IsLinkDead; } catch (Exception) { dead = true; }
                    if (dead) { OnLinkLost(elm); return; }
                }
            }
            catch (Exception ex) { Android.Util.Log.Warn("UpMiiGo", "LinkWatch: " + ex); }
            finally
            {
                if (_watchedElm == elm) _watchedElm = null;
            }
        });
    }

    /// <summary>
    /// Sicherheitsnetz (von der Statusleiste jede Sekunde aufgerufen): läuft für die aktuelle Verbindung
    /// keine Überwachung mehr, wird sie neu gestartet; ist die Verbindung tot, wird sofort reagiert.
    /// Ist die Verbindung weg, ohne dass neu verbunden wird, und die App sichtbar, startet das Neuverbinden.
    /// </summary>
    public static void EnsureLinkWatch()
    {
        if (Elm is { } elm)
        {
            if (_watchedElm != elm) StartLinkWatch(elm);
            bool dead;
            try { dead = elm.IsLinkDead; } catch (Exception) { dead = true; }
            if (!dead) _seenDeadUtc = null;
            else if (_seenDeadUtc is not { } since) _seenDeadUtc = DateTime.UtcNow;
            else if (DateTime.UtcNow - since > TimeSpan.FromSeconds(5)) OnLinkLost(elm); // Überwachung hätte längst reagieren müssen
            return;
        }
        _seenDeadUtc = null;
        ResumeReconnectIfLost();
    }

    /// <summary>App wieder sichtbar: nach einem Abriss (auch wenn schon aufgegeben wurde) wieder automatisch verbinden.</summary>
    public static void ResumeReconnectIfLost()
    {
        if (Elm is null && LinkLostUtc is not null && !Reconnecting && !ReconnectBusy && AppVisible && !SohJobBusy)
            StartReconnect();
    }

    private static void OnLinkLost(Elm327Client elm)
    {
        if (Interlocked.Exchange(ref _linkLostBusy, 1) == 1) return;
        try
        {
            if (Elm != elm) return;
            bool background = ConnectionOwnedByBackground;
            if (!background) LinkLostUtc = DateTime.UtcNow;
            // Tote Verbindung sofort freigeben. Eine laufende Fahrtaufzeichnung läuft mit GPS weiter
            // und bekommt nach dem Neuverbinden wieder Fahrzeugdaten.
            try { SetConnection(null); }
            catch (Exception ex)
            {
                Android.Util.Log.Warn("UpMiiGo", "SetConnection(null): " + ex);
                if (Elm == elm) { Elm = null; Reader = null; Sampler = null; ConnectionOwnedByBackground = false; }
            }
            // Alten Socket im Hintergrund schließen: BluetoothSocket.Close() kann auf manchen Geräten hängen
            // und hat früher das Neuverbinden blockiert. Der Neuaufbau wartet ohnehin erst 3 s.
            _ = Task.Run(async () => { try { await elm.DisposeAsync(); } catch { } });
            // Hintergrundverbindungen übernimmt wieder der minütliche Dienst
            if (!background) StartReconnect();
            RaiseConnectionChanged();
        }
        finally
        {
            Interlocked.Exchange(ref _linkLostBusy, 0);
        }
    }

    /// <summary>Wartezeit vor dem n-ten Versuch: erst 3 s, dann 10 s, nach 5 Minuten 30 s.</summary>
    private static TimeSpan ReconnectDelay(int attempt, TimeSpan sinceStart, bool immediate = false) =>
        attempt == 0 ? (immediate ? TimeSpan.Zero : TimeSpan.FromSeconds(3))
        : sinceStart < TimeSpan.FromMinutes(5) ? TimeSpan.FromSeconds(10)
        : TimeSpan.FromSeconds(30);

    /// <summary>
    /// Automatisch neu verbinden: erst nach 3 s, dann alle 10 s (nach 5 Minuten alle 30 s).
    /// Solange die App sichtbar ist ohne Zeitgrenze, sonst bis zu 30 Minuten.
    /// </summary>
    /// <param name="immediate">true: erster Versuch sofort statt nach 3 s (Automatik-Modus beim Öffnen der App).</param>
    private static void StartReconnect(bool immediate = false)
    {
        if (_appCtx is not { } ctx) return;
        StopReconnectLoop();
        var cts = new CancellationTokenSource();
        _reconnectCts = cts;
        ReconnectAttempt = 0;
        _ = Task.Run(async () =>
        {
            var started = DateTime.UtcNow;
            var lastVisible = DateTime.UtcNow;
            try
            {
                while (!cts.IsCancellationRequested && Elm is null)
                {
                    if (AppVisible) lastVisible = DateTime.UtcNow;
                    else if (DateTime.UtcNow - lastVisible > ReconnectGiveUp) break;

                    var wait = ReconnectDelay(ReconnectAttempt, DateTime.UtcNow - started, immediate);
                    NextReconnectUtc = DateTime.UtcNow + wait;
                    RaiseConnectionChanged();
                    using (var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
                    {
                        _reconnectWaitCts = waitCts;
                        try { await Task.Delay(wait, waitCts.Token); }
                        catch (OperationCanceledException) when (!cts.IsCancellationRequested) { } // „Jetzt versuchen“
                        finally { _reconnectWaitCts = null; }
                    }
                    cts.Token.ThrowIfCancellationRequested();
                    if (Elm is not null) break;
                    if (SohJobBusy) continue; // Hintergrundabfrage belegt den Adapter gerade
                    ReconnectAttempt++;
                    NextReconnectUtc = null;
                    RaiseConnectionChanged();
                    ReconnectBusy = true;
                    try { if (await TryReconnectOnceAsync(ctx, cts.Token)) return; }
                    finally { ReconnectBusy = false; }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Android.Util.Log.Warn("UpMiiGo", "Reconnect: " + ex); }
            finally
            {
                if (_reconnectCts == cts) _reconnectCts = null;
                NextReconnectUtc = null;
                RaiseConnectionChanged();
            }
        });
    }

    /// <summary>
    /// Automatik-Modus: sofort mit dem gespeicherten Adapter verbinden und es mit der Reconnect-Schleife
    /// weiter versuchen, bis es klappt. Setzt LinkLostUtc nicht (es gab keinen Abriss).
    /// </summary>
    public static void StartAutoConnect()
    {
        if (Elm is null && !Reconnecting && !ReconnectBusy && !SohJobBusy && AdapterAddress is not null)
            StartReconnect(immediate: true);
    }

    /// <summary>Wartezeit überspringen und sofort einen Versuch starten (Tippen auf die Statusleiste).</summary>
    public static void ReconnectNow()
    {
        if (Elm is not null) return;
        if (!Reconnecting)
        {
            if (LinkLostUtc is not null && !ReconnectBusy && !SohJobBusy) StartReconnect();
            return;
        }
        try { _reconnectWaitCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Beendet das automatische Neuverbinden (z. B. weil von Hand verbunden oder getrennt wird).
    /// Danach wird auch beim nächsten Öffnen der App nicht mehr von selbst neu verbunden.
    /// </summary>
    public static void CancelReconnect()
    {
        LinkLostUtc = null;
        StopReconnectLoop();
    }

    private static void StopReconnectLoop()
    {
        var c = _reconnectCts;
        _reconnectCts = null;
        NextReconnectUtc = null;
        try { c?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Wird nach erfolgreichem automatischem Neuverbinden ausgelöst (Protokoll der App anhängen usw.).</summary>
    public static event Action<Elm327Client>? Reconnected;

    private static async Task<bool> TryReconnectOnceAsync(Context ctx, CancellationToken ct)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(31)
            && ctx.CheckSelfPermission(Android.Manifest.Permission.BluetoothConnect) != Android.Content.PM.Permission.Granted)
            return false;
        var adapter = ((Android.Bluetooth.BluetoothManager?)ctx.GetSystemService(Context.BluetoothService))?.Adapter;
        if (adapter is null || !adapter.IsEnabled) return false;
        if (AdapterConnector.Stored(adapter, AdapterKind) is not { } device) return false;
        Elm327Client? elm = null;
        // Jeder Versuch hat ein festes Zeitlimit – ein hängender Bluetooth-Aufbau darf das Neuverbinden nicht blockieren
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attempt.CancelAfter(ReconnectAttemptTimeout);
        try
        {
            var transport = await AdapterConnector.ConnectAsync(ctx, device, attempt.Token);
            elm = new Elm327Client(transport);
            await elm.InitializeAsync(attempt.Token);
            if (ct.IsCancellationRequested || Elm is not null) { await elm.DisposeAsync(); return true; }
            LinkLostUtc = null;
            SetConnection(elm);
            try { Reconnected?.Invoke(elm); }
            catch (Exception ex) { Android.Util.Log.Warn("UpMiiGo", "Reconnected: " + ex); }
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Fehlschlag oder Zeitlimit dieses Versuchs → nächster Versuch nach der Wartezeit
            if (elm is not null) { var e = elm; _ = Task.Run(async () => { try { await e.DisposeAsync(); } catch { } }); }
            return false;
        }
    }

    /// <summary>True, wenn die aktuelle Verbindung dem Hintergrunddienst gehört (Ladevorgang bei geschlossener App).</summary>
    public static bool ConnectionOwnedByBackground { get; private set; }

    /// <summary>Die geöffnete App übernimmt eine Hintergrundverbindung (sie bleibt dann nach dem Laden bestehen).</summary>
    public static void AdoptBackgroundConnection()
    {
        if (!ConnectionOwnedByBackground) return;
        ConnectionOwnedByBackground = false;
        if (ChargeMon is { } m) m.StopWhenIdle = false;
    }

    /// <summary>
    /// Die App wird geschlossen, während geladen wird: Verbindung dem Hintergrund überlassen,
    /// er trennt sie nach dem Ladeende. Liefert false, wenn gerade nicht geladen wird.
    /// </summary>
    public static bool HandOverToBackground()
    {
        if (!IsChargeLogging || ChargeMon is not { } m) return false;
        ConnectionOwnedByBackground = true;
        m.StopWhenIdle = true;
        return true;
    }

    // ---------------------------------------------------------------- Ladekurve

    private static Context? _appCtx;
    private static RecordingStore? _charges;
    public static RecordingStore Charges(Context ctx) =>
        _charges ??= new RecordingStore(System.IO.Path.Combine(ctx.FilesDir!.AbsolutePath, "charges"));

    public static ChargeMonitor? ChargeMon { get; private set; }
    public static bool IsChargeLogging => ChargeMon?.Current is not null;
    public static RecordingMeta? CurrentCharge => ChargeMon?.Current;
    public static RecordSample? LastChargeSample => ChargeMon?.LastSample;

    /// <summary>Ladevorgang begonnen/beendet oder neuer Messpunkt (auf einem Hintergrund-Thread).</summary>
    public static event Action? ChargeChanged;
    /// <summary>Nach jeder Prüfung der Ladeerkennung (alle 10 s) – nur für die Diagnoseanzeige.</summary>
    public static event Action? ChargeChecked;
    /// <summary>Warum die Ladeerkennung zuletzt beendet wurde (null = läuft bzw. regulär beendet).</summary>
    public static string? ChargeMonError { get; private set; }

    private static CancellationTokenSource? _chargeCts;
    private static Android.OS.PowerManager.WakeLock? _chargeWakeLock;

    private static void StartChargeMonitor(Elm327Client elm, bool background)
    {
        if (_appCtx is not { } ctx) return;
        var mon = new ChargeMonitor(Charges(ctx)) { StopWhenIdle = background };
        mon.Started += m =>
        {
            AcquireChargeWakeLock(ctx);
            ChargeChanged?.Invoke();
            _ = CaptureSohPointAsync(ctx, "Ladebeginn");
        };
        mon.SampleRecorded += (_, _) => ChargeChanged?.Invoke();
        mon.Checked += _ => ChargeChecked?.Invoke();
        ChargeMonError = null;
        mon.Finished += m =>
        {
            ReleaseChargeWakeLock();
            ChargeChanged?.Invoke();
        };
        var cts = new CancellationTokenSource();
        _chargeCts = cts;
        ChargeMon = mon;
        _ = Task.Run(async () =>
        {
            try
            {
                await mon.RunAsync(elm, Snapshot, cts.Token, paused: () => SprintLink.Armed);
                // Ladeende: SOH-Punkt nach dem Laden (großer SoC-Hub → wertvoll für die Schätzung)
                if (!cts.IsCancellationRequested && Elm == elm) await CaptureSohPointAsync(ctx, "Ladeende");
            }
            catch (Exception ex) { ChargeMonError = ex.Message; /* Verbindung weg o. ä. – Aufzeichnung wurde im Monitor abgeschlossen */ }
            finally
            {
                ReleaseChargeWakeLock();
                if (ChargeMon == mon) ChargeMon = null;
                // Hintergrundverbindung nach dem Laden wieder freigeben
                if (!cts.IsCancellationRequested && ConnectionOwnedByBackground && Elm == elm && !IsRecording)
                {
                    SetConnection(null);
                    try { await elm.DisposeAsync(); } catch { }
                }
                ChargeChanged?.Invoke();
            }
        });
    }

    private static void StopChargeMonitor()
    {
        _chargeCts?.Cancel();
        _chargeCts = null;
        ChargeMon = null;
    }

    private static void AcquireChargeWakeLock(Context ctx)
    {
        if (_chargeWakeLock?.IsHeld == true) return;
        var pm = (Android.OS.PowerManager?)ctx.GetSystemService(Context.PowerService);
        _chargeWakeLock = pm?.NewWakeLock(Android.OS.WakeLockFlags.Partial, "UpMiiGo:Charge");
        _chargeWakeLock?.Acquire((long)TimeSpan.FromHours(6).TotalMilliseconds); // Sicherheitsgrenze
    }

    private static void ReleaseChargeWakeLock()
    {
        try { if (_chargeWakeLock?.IsHeld == true) _chargeWakeLock.Release(); } catch { }
        _chargeWakeLock = null;
    }

    // ---------------------------------------------------------------- Einstellungen

    public static int IntervalSeconds { get; set; } = 5;
    public static int CellsEverySeconds { get; set; } = 60;
    public static bool KeepScreenOn { get; set; } = true;
    public static bool CsvExcelGerman { get; set; } = true;
    /// <summary>Autonome SOH-Datenerfassung im Hintergrund.</summary>
    public static bool SohEnabled { get => _sohEnabled && !IsIMiev; set => _sohEnabled = value; }
    private static bool _sohEnabled, _chargeBackground, _autoTrip;

    /// <summary>Ausgelesenes Fahrzeug. i-MiEV / C-Zero / iOn: nur passives Mithören, VW-Funktionen aus.</summary>
    public static VehicleKind Vehicle { get; set; } = VehicleKind.VwEup;
    public static bool IsIMiev => Vehicle == VehicleKind.IMiev;

    /// <summary>Fahrzeugwahl wirksam machen: Anfragesperre im ELM-Client und Zell-Layout des Schnappschusses.</summary>
    public static void ApplyVehicle()
    {
        Elm327Client.BusRequestsBlocked = IsIMiev;
        if (IsIMiev) Snapshot.UseLayout(IMievCan.CellCount, IMievCan.TempSensorCount);
        else Snapshot.UseLayout(MiiBmsDids.CellCount, MiiBmsDids.TempSensorCount);
    }

    /// <summary>Messwerte des alten Fahrzeugs verwerfen (nach einem Fahrzeugwechsel).</summary>
    public static void ClearSnapshotValues()
    {
        var s = Snapshot;
        s.PackVoltage = s.PackCurrent = s.SocAbsolute = s.SocDisplay = s.PackTemp = null;
        s.CellVoltageMax = s.CellVoltageMin = s.CapacityAh = s.SohPercent = null;
        s.SocDisplayReadUtc = null;
        s.Counters = null;
        s.Vin = null;
        Array.Clear(s.CellVoltages);
        Array.Clear(s.CellTemps);
        Array.Clear(s.CellSoh);
        s.CellsReadAt = null;
    }
    /// <summary>True: Prüfung jede Minute (Dauerdienst), false: alle 15 Minuten (Job, ohne Benachrichtigung).</summary>
    public static bool SohEveryMinute { get; set; } = true;
    /// <summary>Mindest-SoC-Hub (%) eines Abschnitts für die SOH-Schätzung.</summary>
    public static int SohMinDeltaSoc { get; set; } = (int)SohCalculator.DefaultMinDeltaSoc;
    /// <summary>Bluetooth-Adresse des zuletzt verbundenen Adapters (für die Hintergrundabfrage).</summary>
    public static string? AdapterAddress { get; set; }
    public static bool AdapterIsBle { get; set; }
    public static string? AdapterName { get; set; }
    /// <summary>Gesuchte Adapterart: automatisch, Classic (OBDLink LX) oder BLE (Veepeak BLE+).</summary>
    public static AdapterKind AdapterKind { get; set; } = AdapterKind.Auto;
    /// <summary>
    /// Ladevorgänge auch bei geschlossener App erkennen und aufzeichnen (über den minütlichen Hintergrunddienst).
    /// Bei geöffneter, verbundener App wird immer automatisch aufgezeichnet.
    /// </summary>
    public static bool ChargeBackground { get => _chargeBackground && !IsIMiev; set => _chargeBackground = value; }
    /// <summary>
    /// Fahrten automatisch aufzeichnen: bei verbundener App startet die Aufzeichnung, sobald das Auto fährt;
    /// bei geschlossener App prüft der minütliche Hintergrunddienst. Das Ende erkennt <see cref="TripEndDetector"/>.
    /// </summary>
    public static bool AutoTrip { get => _autoTrip && !IsIMiev; set => _autoTrip = value; }
    /// <summary>Benachrichtigung der Fahrtaufzeichnung sichtbar (aus: stiller Kanal, ohne laufende Aktualisierung).</summary>
    public static bool NotifyRecording { get; set; } = true;
    /// <summary>Benachrichtigung der minütlichen Hintergrundprüfung sichtbar (aus: stiller Kanal, ohne laufende Aktualisierung).</summary>
    public static bool NotifyBackground { get; set; } = true;
    /// <summary>Linienbreite des Tracks auf der Karte (dp), gilt auch für den Bildexport.</summary>
    public static double MapLineWidth { get; set; } = TrackMapView.DefaultLineWidth;
    /// <summary>Expertenmodus: zeigt den Reiter „Log“ (Rohdaten, eigene Befehle an den Adapter).</summary>
    public static bool ExpertMode { get; set; }
    /// <summary>Debug: Vibration und Benachrichtigung bei jedem Wechsel verbunden ↔ getrennt (siehe <see cref="LinkAlerts"/>).</summary>
    public static bool DebugLinkAlerts { get; set; }
    /// <summary>Automatik-Modus: beim Öffnen der App sofort mit dem gespeicherten Adapter verbinden.</summary>
    public static bool AutoMode { get; set; }
    /// <summary>Live-Modus: Sekunden zwischen zwei Abfragen der Übersicht (schnellstens 1 s).</summary>
    public static int LiveIntervalSeconds { get; set; } = 2;
    public static readonly int[] LiveIntervalChoices = [1, 2, 5, 10];

    public static void LoadSettings(Context ctx)
    {
        _appCtx ??= ctx.ApplicationContext;
        AppLanguage.Apply(ctx); // Texte in der gewählten Sprache (auch für Dienste ohne Activity)
        var p = ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;
        IntervalSeconds = Math.Max(Recorder.MinIntervalSeconds, p.GetInt("interval", 5));
        CellsEverySeconds = p.GetInt("cellsEvery", 60);
        KeepScreenOn = p.GetBoolean("keepScreenOn", true);
        CsvExcelGerman = p.GetBoolean("csvExcelGerman", true);
        SohEnabled = p.GetBoolean("sohEnabled", false);
        SohEveryMinute = p.GetBoolean("sohEveryMinute", true);
        SohMinDeltaSoc = p.GetInt("sohMinDeltaSoc", (int)SohCalculator.DefaultMinDeltaSoc);
        AdapterAddress = p.GetString("adapterAddress", null);
        AdapterIsBle = p.GetBoolean("adapterIsBle", false);
        AdapterName = p.GetString("adapterName", null);
        AdapterKind = (AdapterKind)p.GetInt("adapterKind", (int)AdapterKind.Auto);
        ChargeBackground = p.GetBoolean("chargeBackground", false);
        AutoTrip = p.GetBoolean("autoTrip", false);
        NotifyRecording = p.GetBoolean("notifyRecording", true);
        NotifyBackground = p.GetBoolean("notifyBackground", true);
        MapLineWidth = p.GetFloat("mapLineWidth", (float)TrackMapView.DefaultLineWidth);
        ExpertMode = p.GetBoolean("expertMode", false);
        Vehicle = p.GetInt("vehicle", 0) == (int)VehicleKind.IMiev ? VehicleKind.IMiev : VehicleKind.VwEup;
        ApplyVehicle();
        LiveIntervalSeconds = Math.Clamp(p.GetInt("liveInterval", 2), 1, 60);
        DebugLinkAlerts = p.GetBoolean("debugLinkAlerts", false);
        AutoMode = p.GetBoolean("autoMode", false);
        if (_appCtx is not null) LinkAlerts.Init(_appCtx); // nur beim ersten Aufruf wirksam
        BatterySetting.Apply(ctx); // Akku-Variante (36,8 / 18,7 kWh) für alle Berechnungen
    }

    public static void SaveSettings(Context ctx)
    {
        var e = ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!.Edit()!;
        e.PutInt("interval", IntervalSeconds);
        e.PutInt("cellsEvery", CellsEverySeconds);
        e.PutBoolean("keepScreenOn", KeepScreenOn);
        e.PutBoolean("csvExcelGerman", CsvExcelGerman);
        e.PutBoolean("sohEnabled", _sohEnabled);
        e.PutBoolean("sohEveryMinute", SohEveryMinute);
        e.PutInt("sohMinDeltaSoc", SohMinDeltaSoc);
        e.PutString("adapterAddress", AdapterAddress);
        e.PutBoolean("adapterIsBle", AdapterIsBle);
        e.PutString("adapterName", AdapterName);
        e.PutInt("adapterKind", (int)AdapterKind);
        e.PutBoolean("chargeBackground", _chargeBackground);
        e.PutBoolean("autoTrip", _autoTrip);
        e.PutInt("vehicle", (int)Vehicle);
        e.PutBoolean("notifyRecording", NotifyRecording);
        e.PutBoolean("notifyBackground", NotifyBackground);
        e.PutFloat("mapLineWidth", (float)MapLineWidth);
        e.PutBoolean("expertMode", ExpertMode);
        e.PutInt("liveInterval", LiveIntervalSeconds);
        e.PutBoolean("debugLinkAlerts", DebugLinkAlerts);
        e.PutBoolean("autoMode", AutoMode);
        e.Apply();
        if (Sampler is not null) Sampler.CellsEverySeconds = CellsEverySeconds;
    }

    // ---------------------------------------------------------------- Aufzeichnung

    private static volatile bool _running;
    public static bool IsRecording => _running;
    public static Task? RecordingTask { get; private set; }
    public static RecordingMeta? CurrentRecording { get; private set; }
    public static RecordSample? LastSample { get; private set; }
    public static string? LastRecordingError { get; private set; }

    public static event Action? RecordingStateChanged;

    /// <summary>Nach dem Beenden einer Aufzeichnung (auf einem Hintergrund-Thread).</summary>
    public static event Action<RecordingMeta>? RecordingFinished;

    /// <summary>Beendete Aufzeichnung mit weniger als <see cref="MinSamplesToKeep"/> Punkten, über die noch entschieden werden muss.</summary>
    public static string? PendingSmallRecordingId { get; set; }
    public const int MinSamplesToKeep = 3;
    public static event Action<RecordSample, RecordingMeta>? SampleRecorded;

    private static CancellationTokenSource? _recCts;

    /// <summary>Startet die Aufzeichnungsschleife (vom Dienst aufgerufen).</summary>
    internal static void StartRecording(Context ctx, ILocationSource location)
    {
        if (IsRecording) return;
        bool auto = DateTime.UtcNow - _autoTripPendingUtc < TimeSpan.FromSeconds(30);
        _autoTripPendingUtc = DateTime.MinValue;
        var recorder = new Recorder(Store(ctx), () => Sampler, location)
        {
            // Jede Aufzeichnung endet, wenn das Auto abgeschlossen ist bzw. schläft;
            // automatisch gestartete zusätzlich nach längerem Stehen
            AutoEnd = new TripEndDetector { EndWhenStanding = auto }
        };
        IsAutoTrip = auto;
        LastAutoEndReason = null;
        recorder.SampleRecorded += (s, m) =>
        {
            LastSample = s;
            CurrentRecording = m;
            SampleRecorded?.Invoke(s, m);
        };
        recorder.Error += msg => LastRecordingError = msg;
        var appCtx = ctx.ApplicationContext!;

        _recCts = new CancellationTokenSource();
        LastSample = null;
        LastRecordingError = null;
        var token = _recCts.Token;
        _running = true;
        RecordingTask = Task.Run(async () =>
        {
            try { await recorder.RunAsync(IntervalSeconds, token); }
            finally
            {
                _running = false;
                CurrentRecording = null;
                if (recorder.AutoEndReason is { } why)
                {
                    // Fahrt selbst beendet: Dienst (Benachrichtigung, GPS) stoppen und eine
                    // Hintergrundverbindung wieder freigeben
                    LastAutoEndReason = why;
                    try { RecordingService.Stop(appCtx); } catch { }
                    if (ConnectionOwnedByBackground && !IsChargeLogging && Elm is { } bgElm)
                    {
                        SetConnection(null);
                        try { await bgElm.DisposeAsync(); } catch { }
                    }
                }
                if (recorder.LastCompleted is { } done)
                {
                    if (done.SampleCount < MinSamplesToKeep)
                        PendingSmallRecordingId = done.Id; // Benutzer fragen: behalten oder löschen
                    else
                        _ = Task.Run(() => PlaceLookup.FillPlaces(appCtx, Store(appCtx), done.Id));
                    RecordingFinished?.Invoke(done);
                }
                RecordingStateChanged?.Invoke();
            }
        });
        RecordingStateChanged?.Invoke();
    }

    /// <summary>True, wenn die laufende bzw. letzte Aufzeichnung automatisch gestartet wurde.</summary>
    public static bool IsAutoTrip { get; private set; }
    /// <summary>"silent"/"standing", wenn die letzte Aufzeichnung von selbst beendet wurde.</summary>
    public static string? LastAutoEndReason { get; private set; }
    /// <summary>Fehler beim automatischen Start (z. B. Android erlaubt den Dienst gerade nicht).</summary>
    public static string? AutoTripError { get; private set; }

    private static DateTime _autoTripPendingUtc = DateTime.MinValue;
    private static CancellationTokenSource? _tripCts;

    /// <summary>Prüft bei bestehender Verbindung alle 5 s, ob das Auto fährt, und startet dann die Aufzeichnung.</summary>
    private static void StartTripWatch(Elm327Client elm)
    {
        var cts = new CancellationTokenSource();
        _tripCts = cts;
        _ = Task.Run(async () =>
        {
            var det = new TripStartDetector();
            while (!cts.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(TripStartDetector.CheckSeconds), cts.Token); }
                catch (OperationCanceledException) { break; }
                if (!AutoTrip || IsRecording || IsChargeLogging || SprintLink.Armed || SprintLink.Running || Elm != elm)
                {
                    det.Reset();
                    continue;
                }
                double? v;
                try { v = DriveDecoder.Speed(await elm.ReadDidAsync(MiiBmsDids.MotorElectronics, DriveDids.Speed, cts.Token)); }
                catch (OperationCanceledException) { break; }
                catch (Exception) { v = null; } // Motorsteuergerät schläft o. ä.
                if (det.Feed(v))
                {
                    det.Reset();
                    StartAutoTrip();
                }
            }
        });
    }

    private static void StopTripWatch()
    {
        _tripCts?.Cancel();
        _tripCts = null;
    }

    private static void StartAutoTrip()
    {
        if (_appCtx is not { } ctx || IsRecording) return;
        _autoTripPendingUtc = DateTime.UtcNow;
        try
        {
            RecordingService.Start(ctx);
            AutoTripError = null;
        }
        catch (Exception ex)
        {
            _autoTripPendingUtc = DateTime.MinValue;
            AutoTripError = ex.Message;
            RecordingStateChanged?.Invoke();
        }
    }

    internal static async Task StopRecordingAsync()
    {
        _recCts?.Cancel();
        if (RecordingTask is { } t)
        {
            try { await t; } catch { /* Fehler wurden schon gemeldet */ }
        }
        RecordingTask = null;
        RecordingStateChanged?.Invoke();
    }
}
