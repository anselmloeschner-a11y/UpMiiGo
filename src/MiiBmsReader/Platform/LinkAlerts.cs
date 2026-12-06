using Android.Content;
using Android.Content.PM;
using Android.OS;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Debug-Hilfe „Verbindungsalarm“ (Einstellung <see cref="AppSession.DebugLinkAlerts"/>):
/// vibriert beim Verbinden zweimal und beim Trennen einmal kurz und zeigt bei jeder Verbindungsänderung
/// eine Benachrichtigung. Reagiert nur auf echte Wechsel verbunden ↔ getrennt, nicht auf jedes
/// ConnectionChanged (das feuert z. B. jede Sekunde im Reconnect-Countdown).
/// Darf die Verbindungslogik nie stören: alles in try/catch.
/// </summary>
public static class LinkAlerts
{
    private const string ChannelId = "link_status";
    /// <summary>Eigene ID, nicht 1 (RecordingService) oder 2 (SohJobService).</summary>
    private const int NotificationId = 3;

    private static Context? _ctx;
    private static bool? _connected;
    private static readonly object Gate = new();

    /// <summary>Einmal beim App-Start aufrufen (mehrfacher Aufruf schadet nicht).</summary>
    public static void Init(Context ctx)
    {
        lock (Gate)
        {
            if (_ctx is not null) return;
            _ctx = ctx.ApplicationContext ?? ctx;
            _connected = AppSession.Elm is not null;
        }
        AppSession.ConnectionChanged += OnConnectionChanged;
    }

    private static void OnConnectionChanged()
    {
        try
        {
            bool now = AppSession.Elm is not null;
            lock (Gate)
            {
                if (_connected == now) return;
                _connected = now;
            }
            if (!AppSession.DebugLinkAlerts || _ctx is not { } ctx) return;
            Vibrate(ctx, now);
            Notify(ctx, now);
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("UpMiiGo", "LinkAlerts: " + ex);
        }
    }

    /// <summary>Testvibration beim Umschalten des Schalters, unabhängig von Einstellung und Verbindung.</summary>
    public static void TestVibrate(Context ctx, bool connected)
    {
        try { Vibrate(ctx, connected); }
        catch (Exception ex) { Android.Util.Log.Warn("UpMiiGo", "LinkAlerts.TestVibrate: " + ex); }
    }

    private static void Vibrate(Context ctx, bool connected)
    {
        try
        {
            Vibrator? vib = OperatingSystem.IsAndroidVersionAtLeast(31)
                ? ((VibratorManager?)ctx.GetSystemService(Context.VibratorManagerService))?.DefaultVibrator
#pragma warning disable CA1422 // Vibrator-Dienst nur vor Android 12
                : (Vibrator?)ctx.GetSystemService(Context.VibratorService);
#pragma warning restore CA1422
            if (vib is null || !vib.HasVibrator) return;
            // Kurze Pulse, daher (wenn möglich) volle Stärke, sonst auf Xiaomi kaum spürbar
            int amp = vib.HasAmplitudeControl ? 255 : VibrationEffect.DefaultAmplitude;
            var effect = connected
                ? VibrationEffect.CreateWaveform(new long[] { 0, 50, 100, 50 }, new[] { 0, amp, 0, amp }, -1)
                : VibrationEffect.CreateOneShot(50, amp);
            if (effect is null) return;
            // Nutzungsart ALARM: ohne Nutzungsart bzw. als TOUCH verwirft Android/MIUI die Vibration,
            // wenn die Berührungsvibration aus ist („ignored_for_settings“).
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                vib.Vibrate(effect, VibrationAttributes.CreateForUsage((int)VibrationAttributesUsageType.Alarm));
            else
#pragma warning disable CA1422 // AudioAttributes-Variante nur vor Android 13
                vib.Vibrate(effect, new Android.Media.AudioAttributes.Builder()
                    .SetUsage(Android.Media.AudioUsageKind.Alarm)!.Build());
#pragma warning restore CA1422
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("UpMiiGo", "LinkAlerts.Vibrate: " + ex);
        }
    }

    private static void Notify(Context ctx, bool connected)
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33)
                &&ctx.CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Permission.Granted)
                return;
            var nm = (NotificationManager?)ctx.GetSystemService(Context.NotificationService);
            if (nm is null || !nm.AreNotificationsEnabled()) return;
            if (nm.GetNotificationChannel(ChannelId) is null)
                nm.CreateNotificationChannel(new NotificationChannel(ChannelId, T("Verbindungsstatus (Debug)"), NotificationImportance.Low));

            string text = connected
                ? Tf("Verbunden mit {0} · {1:HH:mm:ss}", AppSession.AdapterName ?? "Adapter", DateTime.Now)
                : AppSession.LinkLostUtc is not null
                    ? T("Verbindung verloren – verbinde automatisch neu …")
                    : Tf("Verbindung getrennt · {0:HH:mm:ss}", DateTime.Now);

            var open = PendingIntent.GetActivity(ctx, 3,
                new Intent(ctx, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop),
                PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

            var n = new Notification.Builder(ctx, ChannelId)
                .SetContentTitle(T("Verbindungsstatus (Debug)"))!
                .SetContentText(text)!
                .SetSmallIcon(Resource.Drawable.ic_stat_record)!
                .SetShowWhen(true)!
                .SetContentIntent(open)!
                .Build()!;
            nm.Notify(NotificationId, n);
        }
        catch (Exception ex)
        {
            Android.Util.Log.Warn("UpMiiGo", "LinkAlerts.Notify: " + ex);
        }
    }

    /// <summary>Schalter ausgeschaltet: Benachrichtigung entfernen.</summary>
    public static void Clear(Context ctx)
    {
        try { ((NotificationManager?)ctx.GetSystemService(Context.NotificationService))?.Cancel(NotificationId); }
        catch (Exception ex) { Android.Util.Log.Warn("UpMiiGo", "LinkAlerts.Clear: " + ex); }
    }
}
