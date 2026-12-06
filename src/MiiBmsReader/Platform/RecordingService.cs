using Android.Content;
using Android.Content.PM;
using Android.OS;
using MiiBmsReader.Core;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Vordergrund-Dienst für die Aufzeichnung: hält App, GPS und Bluetooth am Laufen,
/// auch wenn der Bildschirm aus ist. Zeigt dabei eine Benachrichtigung.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeLocation | ForegroundService.TypeConnectedDevice)]
public class RecordingService : Service
{
    public const string ActionStart = "de.upmiigo.RECORD_START";
    public const string ActionStop = "de.upmiigo.RECORD_STOP";
    /// <summary>GPS nachträglich einschalten (Fahrt begann im Hintergrund ohne Standortzugriff).</summary>
    public const string ActionAttachLocation = "de.upmiigo.RECORD_ATTACH_LOCATION";
    private const string ChannelId = "recording";
    /// <summary>Stiller Kanal, wenn der Nutzer die Benachrichtigung abgeschaltet hat (in Android ganz abschaltbar).</summary>
    public const string QuietChannelId = "recording_quiet";
    private const int NotificationId = 1;

    /// <summary>Laufender Dienst (für das Umschalten der Benachrichtigung aus den Einstellungen).</summary>
    private static RecordingService? _instance;

    private bool _hasLocation;
    private PowerManager.WakeLock? _wakeLock;

    public static void Start(Context ctx)
    {
        var i = new Intent(ctx, typeof(RecordingService)).SetAction(ActionStart);
        ctx.StartForegroundService(i);
    }

    public static void Stop(Context ctx)
    {
        var i = new Intent(ctx, typeof(RecordingService)).SetAction(ActionStop);
        ctx.StartService(i);
    }

    /// <summary>
    /// Läuft eine Aufzeichnung ohne GPS (im Hintergrund gestartet), GPS jetzt nachholen.
    /// Aus der sichtbaren App aufrufen, denn nur dann erlaubt Android den Standortzugriff.
    /// </summary>
    public static void AttachLocationIfMissing(Context ctx)
    {
        if (!AppSession.IsRecording || AppSession.RecordingLocation.HasSource) return;
        try { ctx.StartService(new Intent(ctx, typeof(RecordingService)).SetAction(ActionAttachLocation)); }
        catch (Exception) { }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            _ = StopAsync();
            return StartCommandResult.NotSticky;
        }
        if (intent?.Action == ActionAttachLocation)
        {
            if (AppSession.IsRecording) TryAttachLocation(upgradeForeground: true);
            return StartCommandResult.NotSticky;
        }

        CreateChannels(this);
        var notification = BuildNotification(this, T("Aufzeichnung läuft …"));
        // Automatisch im Hintergrund gestartet (App geschlossen): Android erlaubt dann meist keinen
        // Standortzugriff → ohne GPS als „verbundenes Gerät“ weiter, nur Fahrzeugdaten
        bool locationAllowed = true;
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            try { StartForeground(NotificationId, notification, ForegroundService.TypeLocation); }
            catch (Java.Lang.SecurityException)
            {
                locationAllowed = false;
                StartForeground(NotificationId, notification, ForegroundService.TypeConnectedDevice);
            }
        }
        else
            StartForeground(NotificationId, notification);

        var pm = (PowerManager)GetSystemService(PowerService)!;
        _wakeLock = pm.NewWakeLock(WakeLockFlags.Partial, "UpMiiGo:Recording");
        _wakeLock?.Acquire();

        // Ohne Standort erst einmal nur Fahrzeugdaten; GPS wird nachgereicht, sobald es geht
        var location = AppSession.RecordingLocation;
        if (!AppSession.IsRecording) location.Inner = null;
        if (locationAllowed) TryAttachLocation(upgradeForeground: false);

        _instance = this;
        AppSession.SampleRecorded -= OnSample;
        AppSession.SampleRecorded += OnSample;
        AppSession.StartRecording(this, location);
        return StartCommandResult.NotSticky;
    }

    /// <summary>Startet GPS für die laufende Aufzeichnung. False, wenn Android es (noch) nicht erlaubt.</summary>
    private bool TryAttachLocation(bool upgradeForeground)
    {
        if (_hasLocation) return true;
        try
        {
            if (upgradeForeground && OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                // Dienst um den Typ „Standort“ erweitern, sonst liefert Android im Hintergrund keine Positionen
                StartForeground(NotificationId, BuildNotification(this, T("Aufzeichnung läuft …")),
                    ForegroundService.TypeLocation | ForegroundService.TypeConnectedDevice);
            }
            AppSession.RecordingLocation.Inner = AppSession.AcquireLocation(this);
            _hasLocation = true;
            return true;
        }
        catch (Java.Lang.SecurityException) { return false; }
        catch (Java.Lang.IllegalStateException) { return false; } // z. B. ForegroundServiceStartNotAllowedException
    }

    private void OnSample(Core.RecordSample s, Core.RecordingMeta m)
    {
        if (!AppSession.NotifyRecording) return; // ausgeblendet: nicht ständig aktualisieren
        var text = Tf("{0:hh\\:mm\\:ss} · {1:F1} km · {2} Punkte", m.Duration, m.EffectiveDistanceKm, m.SampleCount);
        var nm = (NotificationManager)GetSystemService(NotificationService)!;
        nm.Notify(NotificationId, BuildNotification(this, text));
    }

    /// <summary>Nach Änderung der Einstellung die laufende Benachrichtigung in den passenden Kanal verschieben.</summary>
    public static void RefreshNotification(Context ctx)
    {
        if (_instance is null) return;
        CreateChannels(ctx);
        var nm = (NotificationManager)ctx.GetSystemService(NotificationService)!;
        nm.Notify(NotificationId, BuildNotification(_instance, T("Aufzeichnung läuft …")));
    }

    private async Task StopAsync()
    {
        AppSession.SampleRecorded -= OnSample;
        if (_instance == this) _instance = null;
        await AppSession.StopRecordingAsync();
        ReleaseLocation();
        if (_wakeLock?.IsHeld == true) _wakeLock.Release();
        _wakeLock = null;
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            StopForeground(StopForegroundFlags.Remove);
        else
            StopForeground(true);
        StopSelf();
    }

    public override void OnDestroy()
    {
        AppSession.SampleRecorded -= OnSample;
        if (_instance == this) _instance = null;
        ReleaseLocation();
        if (_wakeLock?.IsHeld == true) _wakeLock.Release();
        base.OnDestroy();
    }

    private void ReleaseLocation()
    {
        AppSession.RecordingLocation.Inner = null;
        if (!_hasLocation) return;
        _hasLocation = false;
        AppSession.ReleaseLocation();
    }

    /// <summary>Normaler Kanal und stiller Kanal (Wichtigkeit „minimal“: kein Symbol in der Statusleiste, kein Ton).</summary>
    public static void CreateChannels(Context ctx)
    {
        var nm = (NotificationManager)ctx.GetSystemService(NotificationService)!;
        if (nm.GetNotificationChannel(ChannelId) is null)
            nm.CreateNotificationChannel(new NotificationChannel(ChannelId, T("Aufzeichnung"), NotificationImportance.Low)
            {
                Description = T("Zeigt an, dass UpMiiGo eine Fahrt aufzeichnet.")
            });
        if (nm.GetNotificationChannel(QuietChannelId) is null)
            nm.CreateNotificationChannel(new NotificationChannel(QuietChannelId, T("Aufzeichnung (ausgeblendet)"), NotificationImportance.Min)
            {
                Description = T("Wird verwendet, wenn die Benachrichtigung in UpMiiGo abgeschaltet ist. Hier ausschalten, um sie ganz auszublenden.")
            });
    }

    private static Notification BuildNotification(Context ctx, string text)
    {
        var open = PendingIntent.GetActivity(ctx, 0,
            new Intent(ctx, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var stop = PendingIntent.GetService(ctx, 1,
            new Intent(ctx, typeof(RecordingService)).SetAction(ActionStop),
            PendingIntentFlags.Immutable);

        return new Notification.Builder(ctx, AppSession.NotifyRecording ? ChannelId : QuietChannelId)
            .SetContentTitle(T("UpMiiGo zeichnet auf"))!
            .SetContentText(text)!
            .SetSmallIcon(Resource.Drawable.ic_stat_record)!
            .SetOngoing(true)!
            .SetContentIntent(open)!
            .AddAction(new Notification.Action.Builder((Android.Graphics.Drawables.Icon?)null, T("Stopp"), stop).Build())!
            .Build()!;
    }
}
