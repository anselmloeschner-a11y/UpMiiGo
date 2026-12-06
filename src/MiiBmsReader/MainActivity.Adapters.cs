using Android.Graphics;
using Android.Views;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

// Hilfe in den Einstellungen → „OBD-Adapter“: welche Adapter passen und welche getestet sind.
public partial class MainActivity
{
    private enum AdapterTestState { Tested, Untested, NotRecommended, NotSupported }

    /// <summary>
    /// Adapterliste für die Hilfe. Neue Testergebnisse hier eintragen
    /// (Texte auf Deutsch, Übersetzung in Assets/i18n/en.json).
    /// </summary>
    private static readonly (string Name, string Connection, AdapterTestState State, string Note)[] AdapterList =
    [
        ("OBDLink LX", "Bluetooth Classic", AdapterTestState.Tested,
            "Funktioniert. Einmal in den Android-Bluetooth-Einstellungen koppeln."),
        ("Veepeak OBDCheck BLE+", "Bluetooth LE", AdapterTestState.Tested,
            "Funktioniert. Nicht koppeln, die App findet ihn selbst."),
        ("OBDLink MX+", "Bluetooth Classic", AdapterTestState.Untested,
            "Gleiche Technik wie der LX, sollte passen."),
        ("OBDLink CX", "Bluetooth LE", AdapterTestState.Untested,
            "Sollte passen."),
        ("Vgate iCar Pro BLE", "Bluetooth LE", AdapterTestState.Untested,
            "Sollte passen."),
        ("Günstige ELM327-Nachbauten (v1.5/v2.1)", "Bluetooth", AdapterTestState.NotRecommended,
            "Oft unvollständig: lange Antworten (z. B. Zellspannungen) fehlen oder die Verbindung bricht ab."),
        ("WLAN-Adapter", "WLAN", AdapterTestState.NotSupported,
            "Die App verbindet sich nur über Bluetooth."),
    ];

    private TextView AdapterHelpLink()
    {
        var link = UiTheme.Text(this, 13, UiTheme.Primary, bold: true);
        link.Text = T("Welche Adapter passen? Liste und Teststatus");
        link.PaintFlags |= PaintFlags.UnderlineText;
        link.SetPadding(0, Dp(2), 0, Dp(10));
        link.Click += (_, _) => ShowAdapterHelp();
        return link;
    }

    /// <summary>Fragt nach und öffnet dann eine Google-Suche im Standardbrowser des Systems.</summary>
    private void AskWebSearch(string query)
    {
        new AlertDialog.Builder(this)
            .SetTitle(T("Im Browser suchen?"))!
            .SetMessage(Tf("Google-Suche nach „{0}“ im Browser öffnen? Dabei verlässt du die App.", query))!
            .SetPositiveButton(T("Suchen"), (_, _) =>
            {
                var uri = Android.Net.Uri.Parse("https://www.google.com/search?q=" + Uri.EscapeDataString(query));
                try { StartActivity(new Android.Content.Intent(Android.Content.Intent.ActionView, uri)); }
                catch (Android.Content.ActivityNotFoundException) { SetStatus(T("Kein Browser gefunden.")); }
            })!
            .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
            .Show();
    }

    private void ShowAdapterHelp()
    {
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(Dp(24), Dp(8), Dp(24), Dp(8));

        var intro = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        intro.Text = T("Die App braucht einen ELM327-kompatiblen OBD-Adapter mit Bluetooth, der lange CAN-Antworten " +
                       "vollständig weitergibt. Zuverlässige Markenadapter sind meist die bessere Wahl.");
        intro.SetLineSpacing(0, 1.15f);
        intro.SetPadding(0, 0, 0, Dp(10));
        list.AddView(intro);

        foreach (var a in AdapterList)
        {
            var (label, color) = a.State switch
            {
                AdapterTestState.Tested => (T("✓ getestet"), UiTheme.Good),
                AdapterTestState.Untested => (T("ungetestet"), UiTheme.Warn),
                AdapterTestState.NotRecommended => (T("nicht empfohlen"), UiTheme.Bad),
                _ => (T("nicht unterstützt"), UiTheme.Bad),
            };

            var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            head.SetGravity(GravityFlags.CenterVertical);
            // Konkrete Modelle: Antippen → (nach Rückfrage) Google-Suche im Browser
            bool searchable = a.State is AdapterTestState.Tested or AdapterTestState.Untested;
            var name = UiTheme.Text(this, 15, searchable ? UiTheme.Primary : UiTheme.TextPrimary, bold: true);
            name.Text = T(a.Name);
            if (searchable)
            {
                name.PaintFlags |= PaintFlags.UnderlineText;
                var query = a.Name;
                name.Click += (_, _) => AskWebSearch(query);
            }
            head.AddView(name, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
            var badge = UiTheme.Text(this, 12, color, bold: true);
            badge.Text = label;
            badge.Background = UiTheme.Rounded(this, UiTheme.WithAlpha(color, 40), 10);
            badge.SetPadding(Dp(8), Dp(2), Dp(8), Dp(2));
            head.AddView(badge);
            list.AddView(head);

            var detail = UiTheme.Text(this, 13, UiTheme.TextSecondary);
            detail.Text = T(a.Connection) + " · " + T(a.Note);
            detail.SetLineSpacing(0, 1.1f);
            detail.SetPadding(0, Dp(2), 0, Dp(12));
            list.AddView(detail);
        }

        var outro = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        outro.Text = T("Tippe auf einen Namen, um im Browser danach zu suchen.") + "\n" +
                     T("Du hast einen anderen Adapter ausprobiert? Rückmeldungen helfen, die Liste zu ergänzen.");
        outro.SetLineSpacing(0, 1.15f);
        list.AddView(outro);

        var scroll = new ScrollView(this);
        scroll.AddView(list);
        new AlertDialog.Builder(this)
            .SetTitle(T("Passende Adapter"))!
            .SetView(scroll)!
            .SetPositiveButton(T("Schließen"), (_, _) => { })!
            .Show();
    }
}
