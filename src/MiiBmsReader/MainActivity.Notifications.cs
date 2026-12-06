using Android.Content;
using Android.Views;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// Einstellungen → „Benachrichtigungen“: pro Art wählen, ob die dauerhafte Benachrichtigung sichtbar ist.
/// Vordergrunddienste brauchen unter Android immer eine Benachrichtigung. Abgeschaltet wandert sie daher in einen
/// eigenen stillen Kanal (kein Symbol in der Statusleiste, keine laufende Aktualisierung), den der Nutzer in den
/// Android-Einstellungen ganz ausschalten kann, ohne dass Aufzeichnung oder Prüfung stoppen.
/// </summary>
public partial class MainActivity
{
    private View BuildNotificationSettings()
    {
        var card = UiTheme.Card(this);
        card.AddView(SettingSwitch(T("Benachrichtigung bei Fahrtaufzeichnung"),
            T("Zeigt während einer Aufzeichnung Dauer, Strecke und einen Stopp-Knopf."),
            AppSession.NotifyRecording, on =>
            {
                AppSession.NotifyRecording = on;
                AppSession.SaveSettings(this);
                RecordingService.RefreshNotification(this);
                if (!on) OfferHideChannel(RecordingService.QuietChannelId, T("Aufzeichnung (ausgeblendet)"));
            }));
        card.AddView(Divider());
        card.AddView(SettingSwitch(T("Benachrichtigung der Hintergrundprüfung"),
            T("Zeigt das Ergebnis der minütlichen Prüfung (SOH-Erfassung, Ladevorgänge im Hintergrund, automatische Fahrten)."),
            AppSession.NotifyBackground, on =>
            {
                AppSession.NotifyBackground = on;
                AppSession.SaveSettings(this);
                SohMonitorService.RefreshNotification(this);
                if (!on) OfferHideChannel(SohMonitorService.QuietChannelId, T("Hintergrundprüfung (ausgeblendet)"));
            }));

        var hint = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        hint.Text = T("Android verlangt für laufende Hintergrunddienste eine Benachrichtigung. Ausgeschaltet erscheint sie nur noch still, " +
                      "ohne Symbol in der Statusleiste und ohne laufende Aktualisierung. Ganz ausblenden lässt sie sich dann in den " +
                      "Android-Einstellungen (Kanal „… (ausgeblendet)“ ausschalten). Aufzeichnung und Prüfung laufen trotzdem weiter.");
        hint.SetLineSpacing(0, 1.15f);
        hint.SetPadding(0, Dp(6), 0, Dp(8));
        card.AddView(hint);

        var open = UiTheme.StyledButton(this, T("Android-Benachrichtigungseinstellungen"), UiTheme.ButtonStyle.Outlined);
        open.Click += (_, _) => OpenNotificationSettings(null);
        card.AddView(open);
        return card;
    }

    /// <summary>Nach dem Abschalten anbieten, den stillen Kanal in Android ganz auszuschalten.</summary>
    private void OfferHideChannel(string channelId, string channelName)
    {
        new AlertDialog.Builder(this)
            .SetTitle(T("Benachrichtigung ausgeblendet"))!
            .SetMessage(Tf("Die Benachrichtigung erscheint jetzt nur noch still und ohne Symbol in der Statusleiste. " +
                           "Ganz abschalten: in den Android-Einstellungen den Kanal „{0}“ ausschalten. Die Funktion läuft trotzdem weiter.", channelName))!
            .SetPositiveButton(T("Android-Einstellungen"), (_, _) => OpenNotificationSettings(channelId))!
            .SetNegativeButton(T("OK"), (_, _) => { })!
            .Show();
    }

    /// <summary>Öffnet die Android-Einstellungen eines Kanals bzw. (ohne Kanal) alle Benachrichtigungen der App.</summary>
    private void OpenNotificationSettings(string? channelId)
    {
        // Kanäle anlegen, damit Android sie in den Einstellungen auch anzeigt
        RecordingService.CreateChannels(this);
        SohMonitorService.CreateChannels(this);
        var intent = new Intent(channelId is null
            ? Android.Provider.Settings.ActionAppNotificationSettings
            : Android.Provider.Settings.ActionChannelNotificationSettings);
        if (channelId is not null) intent.PutExtra(Android.Provider.Settings.ExtraChannelId, channelId);
        intent.PutExtra(Android.Provider.Settings.ExtraAppPackage, PackageName);
        try { StartActivity(intent); }
        catch (ActivityNotFoundException)
        {
            StartActivity(new Intent(Android.Provider.Settings.ActionApplicationDetailsSettings,
                Android.Net.Uri.Parse("package:" + PackageName)));
        }
    }
}
