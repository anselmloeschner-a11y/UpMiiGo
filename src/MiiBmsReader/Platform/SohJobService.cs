using Android.App.Job;
using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using MiiBmsReader.Core;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Eine Hintergrundprüfung für die SOH-Schätzung, gemeinsam genutzt von
/// <see cref="SohMonitorService"/> (jede Minute) und <see cref="SohJobService"/> (alle 15 Minuten).
///
/// Ablauf: Adapter verbinden → 12-V-Spannung prüfen → nur wenn das Auto wach ist (≥ 13 V)
/// BMS-Werte lesen → sofort wieder trennen. Ist die App ohnehin verbunden, wird deren Verbindung genutzt.
///
/// Gespeichert wird nicht jede Prüfung, sondern:
/// • der erste Punkt, wenn das Auto aufwacht ("Start"),
/// • während Fahrt/Laden höchstens alle 15 Minuten ein Zwischenpunkt,
/// • der letzte Punkt vor dem Einschlafen ("Ende").
/// </summary>
public static class SohCapture
{
    public static readonly TimeSpan IntermediateEvery = TimeSpan.FromMinutes(15);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _awake;
    private static SohPoint? _pending;
    private static DateTime _lastStoredUtc;

    public static async Task<string> RunOnceAsync(Context ctx, CancellationToken ct)
    {
        if (!await Gate.WaitAsync(0, ct)) return T("Vorherige Prüfung läuft noch");
        try
        {
            string text = await AttemptAsync(ctx, ct);
            AppSession.SetLastSohAttempt(ctx, text);
            return text;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<string> AttemptAsync(Context ctx, CancellationToken ct)
    {
        AppSession.LoadSettings(ctx); // Prozess kann frisch gestartet sein
        if (AppSession.IsIMiev) return T("i-MiEV-Modus: keine Hintergrundabfragen");
        if (!AppSession.SohEnabled && !AppSession.ChargeBackground && !AppSession.AutoTrip) return T("Erfassung ist ausgeschaltet");
        if (SprintLink.Armed) return T("Pausiert (Beschleunigungsmessung aktiv)");

        // App (oder ein laufendes Ladelog) ist verbunden → diese Verbindung nutzen
        if (AppSession.Elm is { } appElm)
        {
            string charge = AppSession.IsChargeLogging && AppSession.LastChargeSample is { } cs
                ? Tf("Ladevorgang wird aufgezeichnet ({0:0} %, {1:0.0} kW)", cs[RecordChannels.Soc] ?? cs[RecordChannels.SocAbs], -(cs[RecordChannels.PackKw] ?? 0))
                : "";
            if (!AppSession.SohEnabled) return charge.Length > 0 ? charge : T("Verbunden, kein Ladevorgang");
            var p = await SohSampler.ReadAsync(appElm, "Hintergrund", ct);
            var text = p is null ? T("Keine Antwort (bestehende Verbindung)") : Awake(ctx, p);
            return charge.Length > 0 ? charge + " · " + text : text;
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(31)
            && ctx.CheckSelfPermission(Android.Manifest.Permission.BluetoothConnect) != Permission.Granted)
            return T("Bluetooth-Berechtigung fehlt");

        var adapter = ((BluetoothManager?)ctx.GetSystemService(Context.BluetoothService))?.Adapter;
        if (adapter is null || !adapter.IsEnabled) return Asleep(ctx, T("Bluetooth ist aus"));

        var device = FindAdapter(adapter);
        if (device is null) return T("Kein OBD-Adapter bekannt (einmal manuell verbinden)");

        AppSession.SohJobBusy = true;
        Elm327Client? elm = null;
        try
        {
            IObdTransport transport;
            try
            {
                var connect = AdapterConnector.ConnectAsync(ctx, device, ct);
                var done = await Task.WhenAny(connect, Task.Delay(TimeSpan.FromSeconds(20), ct));
                if (done != connect)
                {
                    _ = connect.ContinueWith(t => { if (t.IsCompletedSuccessfully) _ = t.Result.DisposeAsync(); });
                    return Asleep(ctx, T("Adapter nicht erreichbar"));
                }
                transport = await connect;
            }
            catch (ObdException)
            {
                return Asleep(ctx, T("Adapter nicht erreichbar"));
            }

            elm = new Elm327Client(transport);
            await elm.InitializeAsync(ct);

            var v12 = SohSampler.ParseVoltage(await elm.SendRawAsync("ATRV", ct: ct));
            if (v12 is null || v12 < SohSampler.AwakeVoltage)
                return Asleep(ctx, v12 is null ? T("Bordspannung unbekannt") : Tf("Auto schläft ({0:0.0} V)", v12));

            var point = await SohSampler.ReadAsync(elm, "Hintergrund", ct);
            if (point is null) return Asleep(ctx, T("Auto antwortet nicht"));
            var result = AppSession.SohEnabled ? Awake(ctx, point) : Tf("Auto wach (SoC {0:0.0} %)", point.SocAbsolute);

            // Ladestrom? → Verbindung behalten und den Ladevorgang aufzeichnen lassen
            if (AppSession.ChargeBackground && point.PackCurrentA < ChargeDetector.StartCurrentA)
            {
                AppSession.SetConnection(elm, background: true);
                elm = null; // gehört jetzt dem Ladelog, nicht hier trennen
                result += T(" · Ladestrom erkannt, Ladelog startet");
            }
            // Fährt das Auto? → Verbindung behalten, die Fahrterkennung der App startet die Aufzeichnung
            else if (AppSession.AutoTrip && !AppSession.IsRecording)
            {
                double? speed = null;
                try { speed = DriveDecoder.Speed(await elm.ReadDidAsync(MiiBmsDids.MotorElectronics, DriveDids.Speed, ct)); }
                catch (Exception ex) when (ex is ObdException or TimeoutException or IOException or IndexOutOfRangeException) { }
                if (speed >= TripStartDetector.StartSpeedKmh)
                {
                    AppSession.SetConnection(elm, background: true);
                    elm = null; // gehört jetzt der Fahrtaufzeichnung
                    result += Tf(" · Fahrt erkannt ({0:0} km/h), Aufzeichnung startet", speed);
                }
            }
            return result;
        }
        finally
        {
            if (elm is not null)
            {
                try { await elm.DisposeAsync(); } catch { }
            }
            AppSession.SohJobBusy = false;
        }
    }

    private static string Awake(Context ctx, SohPoint p)
    {
        var store = AppSession.Soh(ctx);
        if (!_awake)
        {
            _awake = true;
            _pending = null;
            p.Source = "Start";
            Store(store, p);
            return Tf("Auto wach, Startpunkt gespeichert (SoC {0:0.0} %)", p.SocAbsolute);
        }
        if (DateTime.UtcNow - _lastStoredUtc >= IntermediateEvery)
        {
            p.Source = p.PackCurrentA < -1 ? "Laden" : "Unterwegs";
            _pending = null;
            Store(store, p);
            return Tf("Zwischenpunkt gespeichert (SoC {0:0.0} %)", p.SocAbsolute);
        }
        _pending = p;
        return Tf("Auto wach (SoC {0:0.0} %)", p.SocAbsolute);
    }

    private static string Asleep(Context ctx, string reason)
    {
        if (_awake && _pending is { } last)
        {
            last.Source = "Ende";
            Store(AppSession.Soh(ctx), last);
            reason += T(", Endpunkt gespeichert");
        }
        _awake = false;
        _pending = null;
        return reason;
    }

    private static void Store(SohStore store, SohPoint p)
    {
        if (store.Add(p)) _lastStoredUtc = DateTime.UtcNow;
    }

    private static AdapterCandidate? FindAdapter(BluetoothAdapter adapter)
    {
        // Zuletzt manuell verbundener Adapter (Classic oder BLE), sonst genau ein gekoppelter OBD-Adapter
        if (AdapterConnector.Stored(adapter, AdapterKind.Auto) is { } stored) return stored;
        var obd = AdapterConnector.BondedClassic(adapter).Where(c => c.LooksLikeObd).ToList();
        return obd.Count == 1 ? obd[0] : null;
    }

    /// <summary>
    /// Minütlicher Dauerdienst nötig? Ja, für die minütliche SOH-Prüfung und immer, wenn Ladevorgänge
    /// automatisch aufgezeichnet werden sollen (ein Ladelog braucht eine durchgehende Verbindung).
    /// </summary>
    public static bool NeedsMonitorService => AppSession.ChargeBackground || AppSession.AutoTrip || (AppSession.SohEnabled && AppSession.SohEveryMinute);

    /// <summary>Startet/stoppt Dienst bzw. Job passend zu den Einstellungen.</summary>
    public static void Apply(Context ctx)
    {
        if (NeedsMonitorService)
        {
            SohJobService.Cancel(ctx);
            SohMonitorService.Start(ctx);
        }
        else if (AppSession.SohEnabled)
        {
            SohMonitorService.Stop(ctx);
            SohJobService.Schedule(ctx);
        }
        else
        {
            SohJobService.Cancel(ctx);
            SohMonitorService.Stop(ctx);
        }
    }

    public static TimeSpan Interval => NeedsMonitorService ? SohMonitorService.Interval : SohJobService.Interval;
}

/// <summary>Periodischer Job (alle 15 Minuten, ohne Benachrichtigung).</summary>
[Service(Exported = true, Permission = "android.permission.BIND_JOB_SERVICE")]
public sealed class SohJobService : JobService
{
    public const int JobId = 4711;
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    private CancellationTokenSource? _cts;

    public static void Schedule(Context ctx)
    {
        var js = (JobScheduler)ctx.GetSystemService(JobSchedulerService)!;
        if (js.GetPendingJob(JobId) is not null) return;
        var info = new JobInfo.Builder(JobId, new ComponentName(ctx, Java.Lang.Class.FromType(typeof(SohJobService))))
            .SetPeriodic((long)Interval.TotalMilliseconds)!
            .SetPersisted(true)!   // übersteht Neustarts (RECEIVE_BOOT_COMPLETED)
            .Build()!;
        js.Schedule(info);
    }

    public static void Cancel(Context ctx)
    {
        var js = (JobScheduler)ctx.GetSystemService(JobSchedulerService)!;
        js.Cancel(JobId);
    }

    public override bool OnStartJob(JobParameters? args)
    {
        _cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            try { await SohCapture.RunOnceAsync(this, ct); }
            catch (Exception ex) { try { AppSession.SetLastSohAttempt(this, T("Fehler: ") + ex.Message); } catch { } }
            JobFinished(args, false);
        });
        return true; // Arbeit läuft asynchron weiter
    }

    public override bool OnStopJob(JobParameters? args)
    {
        _cts?.Cancel();
        return true;
    }
}

/// <summary>
/// Dauerdienst für die minütliche Prüfung. Android erlaubt periodische Jobs nur alle 15 Minuten,
/// deshalb läuft hier ein Vordergrunddienst (mit dauerhafter, unauffälliger Benachrichtigung),
/// der sich per Wecker jede Minute aufwecken lässt – auch bei ausgeschaltetem Display.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class SohMonitorService : Service
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private const string ActionTick = "de.upmiigo.SOH_TICK";
    private const string ActionStop = "de.upmiigo.SOH_STOP";
    private const string ChannelId = "soh";
    /// <summary>Stiller Kanal, wenn der Nutzer die Benachrichtigung abgeschaltet hat (in Android ganz abschaltbar).</summary>
    public const string QuietChannelId = "soh_quiet";
    private const int NotificationId = 2;

    private bool _running;
    /// <summary>Laufender Dienst (für das Umschalten der Benachrichtigung aus den Einstellungen).</summary>
    private static SohMonitorService? _instance;

    public static void Start(Context ctx)
    {
        var i = new Intent(ctx, typeof(SohMonitorService)).SetAction(ActionTick);
        try { ctx.StartForegroundService(i); }
        catch (Exception) { /* Start aus dem Hintergrund verboten → beim nächsten App-Start */ }
    }

    public static void Stop(Context ctx)
    {
        CancelAlarm(ctx);
        ctx.StopService(new Intent(ctx, typeof(SohMonitorService)));
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        AppSession.LoadSettings(this);
        CreateChannels(this);
        var n = BuildNotification(this, LastText(this));
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
                StartForeground(NotificationId, n, ForegroundService.TypeConnectedDevice);
            else
                StartForeground(NotificationId, n);
        }
        catch (Exception)
        {
            StopSelf(); // z. B. Bluetooth-Berechtigung fehlt
            return StartCommandResult.NotSticky;
        }

        _instance = this;
        if (intent?.Action == ActionStop || !SohCapture.NeedsMonitorService)
        {
            CancelAlarm(this);
            StopForegroundCompat();
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        ScheduleNext(this); // nächste Minute schon vormerken, falls diese Prüfung hängt
        if (!_running) _ = TickAsync();
        return StartCommandResult.Sticky;
    }

    private async Task TickAsync()
    {
        _running = true;
        var pm = (PowerManager)GetSystemService(PowerService)!;
        var wl = pm.NewWakeLock(WakeLockFlags.Partial, "UpMiiGo:SohTick");
        wl?.Acquire((long)TimeSpan.FromSeconds(90).TotalMilliseconds);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(80));
            await Task.Run(() => SohCapture.RunOnceAsync(this, cts.Token));
        }
        catch (Exception ex)
        {
            try { AppSession.SetLastSohAttempt(this, T("Fehler: ") + ex.Message); } catch { }
        }
        finally
        {
            if (wl?.IsHeld == true) wl.Release();
            _running = false;
        }
        if (!AppSession.NotifyBackground) return; // ausgeblendet: nicht jede Minute aktualisieren
        var nm = (NotificationManager)GetSystemService(NotificationService)!;
        nm.Notify(NotificationId, BuildNotification(this, LastText(this)));
    }

    private static string LastText(Context ctx)
    {
        var last = AppSession.NotifyBackground ? AppSession.LastSohAttempt(ctx) : null;
        return last is { } l ? $"{l.Utc.ToLocalTime():HH:mm} · {l.Text}" : T("Prüft jede Minute, ob das Auto wach ist oder lädt");
    }

    /// <summary>Nach Änderung der Einstellung die laufende Benachrichtigung in den passenden Kanal verschieben.</summary>
    public static void RefreshNotification(Context ctx)
    {
        if (_instance is null) return;
        CreateChannels(ctx);
        var nm = (NotificationManager)ctx.GetSystemService(NotificationService)!;
        nm.Notify(NotificationId, BuildNotification(_instance, LastText(ctx)));
    }

    private static PendingIntent TickIntent(Context ctx) =>
        PendingIntent.GetForegroundService(ctx, 10,
            new Intent(ctx, typeof(SohMonitorService)).SetAction(ActionTick),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

    private static void ScheduleNext(Context ctx)
    {
        var am = (AlarmManager)ctx.GetSystemService(AlarmService)!;
        long at = SystemClock.ElapsedRealtime() + (long)Interval.TotalMilliseconds;
        var pi = TickIntent(ctx);
        if (!OperatingSystem.IsAndroidVersionAtLeast(31) || am.CanScheduleExactAlarms())
            am.SetExactAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, at, pi);
        else
            am.SetAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, at, pi);
    }

    private static void CancelAlarm(Context ctx)
    {
        var am = (AlarmManager)ctx.GetSystemService(AlarmService)!;
        am.Cancel(TickIntent(ctx));
    }

    private void StopForegroundCompat()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) StopForeground(StopForegroundFlags.Remove);
        else
        {
#pragma warning disable CA1422
            StopForeground(true);
#pragma warning restore CA1422
        }
    }

    public override void OnDestroy()
    {
        if (_instance == this) _instance = null;
        AppSession.LoadSettings(this);
        if (!SohCapture.NeedsMonitorService) CancelAlarm(this);
        base.OnDestroy();
    }

    /// <summary>Normaler Kanal und stiller Kanal (in Android getrennt abschaltbar).</summary>
    public static void CreateChannels(Context ctx)
    {
        var nm = (NotificationManager)ctx.GetSystemService(NotificationService)!;
        if (nm.GetNotificationChannel(ChannelId) is null)
            nm.CreateNotificationChannel(new NotificationChannel(ChannelId, T("Hintergrundprüfung (SOH, Laden)"), NotificationImportance.Min)
            {
                Description = T("Zeigt an, dass UpMiiGo im Hintergrund jede Minute nach dem Auto schaut (SOH-Daten, Ladevorgänge).")
            });
        if (nm.GetNotificationChannel(QuietChannelId) is null)
            nm.CreateNotificationChannel(new NotificationChannel(QuietChannelId, T("Hintergrundprüfung (ausgeblendet)"), NotificationImportance.Min)
            {
                Description = T("Wird verwendet, wenn die Benachrichtigung in UpMiiGo abgeschaltet ist. Hier ausschalten, um sie ganz auszublenden.")
            });
    }

    private static Notification BuildNotification(Context ctx, string text)
    {
        var open = PendingIntent.GetActivity(ctx, 0,
            new Intent(ctx, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        bool show = AppSession.NotifyBackground;
        return new Notification.Builder(ctx, show ? ChannelId : QuietChannelId)
            .SetContentTitle(show && AppSession.IsChargeLogging ? T("Ladevorgang wird aufgezeichnet") : T("UpMiiGo prüft im Hintergrund"))!
            .SetContentText(text)!
            .SetSmallIcon(Resource.Drawable.ic_stat_record)!
            .SetOngoing(true)!
            .SetOnlyAlertOnce(true)!
            .SetContentIntent(open)!
            .Build()!;
    }
}

/// <summary>Startet die minütliche Erfassung nach einem Neustart oder App-Update wieder.</summary>
[BroadcastReceiver(Exported = true, Enabled = true)]
[IntentFilter([Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced])]
public sealed class SohBootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null) return;
        AppSession.LoadSettings(context);
        if (SohCapture.NeedsMonitorService) SohMonitorService.Start(context);
    }
}
