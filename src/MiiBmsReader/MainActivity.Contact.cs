using Android.Content;
using MiiBmsReader.Platform;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// „Nachricht an den Entwickler“: öffnet das E-Mail-Programm des Nutzers (mailto).
/// Die App selbst sendet nichts. Datenschutz: Abschnitt 9 in Assets/datenschutz.txt.
/// </summary>
public partial class MainActivity
{
    /// <summary>Empfängeradresse für Nachrichten aus der App.</summary>
    private const string ContactEmail = "kontakt@upmiigo.de";

    private LinearLayout BuildContactSetting()
    {
        var box = new LinearLayout(this) { Orientation = Android.Widget.Orientation.Vertical };

        var info = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        info.SetLineSpacing(0, 1.15f);
        info.Text = T("Fragen, Fehler oder Ideen? Die App öffnet dein E-Mail-Programm. " +
                      "Wir sehen dann deine E-Mail-Adresse als Absender.");
        box.AddView(info);

        var write = UiTheme.StyledButton(this, T("Nachricht an den Entwickler"), UiTheme.ButtonStyle.Outlined);
        write.Click += (_, _) => OpenContactMail();
        box.AddView(write, TopMargin(8));

        box.AddView(PrivacyLink(), TopMargin(8));
        return box;
    }

    private void OpenContactMail()
    {
        string subject = T("UpMiiGo Feedback");
        string body = "\n\n\n---\n" +
                      T("Diese Angaben helfen bei der Fehlersuche. Du kannst sie vor dem Senden löschen.") + "\n" +
                      $"UpMiiGo {AppVersion()}\n" +
                      $"Android {Android.OS.Build.VERSION.Release} (API {(int)Android.OS.Build.VERSION.SdkInt}) · " +
                      $"{Android.OS.Build.Manufacturer} {Android.OS.Build.Model}\n";

        var uri = Android.Net.Uri.Parse(
            $"mailto:{ContactEmail}?subject={Android.Net.Uri.Encode(subject)}&body={Android.Net.Uri.Encode(body)}");
        var mail = new Intent(Intent.ActionSendto, uri);
        mail.PutExtra(Intent.ExtraEmail, new[] { ContactEmail });
        mail.PutExtra(Intent.ExtraSubject, subject);
        mail.PutExtra(Intent.ExtraText, body);
        try
        {
            StartActivity(mail);
        }
        catch (ActivityNotFoundException)
        {
            var text = UiTheme.Text(this, 15, UiTheme.TextPrimary);
            text.Text = Tf("Auf diesem Handy ist kein E-Mail-Programm eingerichtet. Du kannst uns direkt an {0} schreiben.", ContactEmail);
            text.SetTextIsSelectable(true);
            text.SetPadding(Dp(24), Dp(12), Dp(24), 0);
            new AlertDialog.Builder(this)
                .SetTitle(T("Kein E-Mail-Programm"))!
                .SetView(text)!
                .SetPositiveButton(T("OK"), (_, _) => { })!
                .Show();
        }
    }
}
