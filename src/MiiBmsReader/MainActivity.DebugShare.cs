#if DEBUG
using System.Globalization;
using Android.Text;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;

namespace MiiBmsReader;

/// <summary>
/// Nur in der Debug-Version (#if DEBUG, fehlt im Release-Build komplett):
/// beliebige SOH-Werte mit einer eigenen Test-Kennung an den Server senden und wieder löschen.
/// Texte bewusst ohne Übersetzung (nur für die Entwicklung).
/// </summary>
public partial class MainActivity
{
    private void ShowDebugShare()
    {
        var dlg = new Dialog(this, Android.Resource.Style.ThemeDeviceDefaultLightNoActionBarFullscreen);
        var scroll = new ScrollView(this);
        scroll.SetBackgroundColor(UiTheme.Surface);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetPadding(Dp(16), Dp(12), Dp(16), Dp(24));
        scroll.AddView(root);

        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        var title = UiTheme.Text(this, 18, UiTheme.TextPrimary, bold: true);
        title.Text = "Debug: Test-Upload";
        head.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var close = UiTheme.StyledButton(this, "Schließen", UiTheme.ButtonStyle.Outlined);
        close.Click += (_, _) => dlg.Dismiss();
        head.AddView(close, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(40)));
        root.AddView(head);

        var note = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        note.SetLineSpacing(0, 1.15f);
        note.Text = "Nur in der Debug-Version. Gesendet wird mit einer eigenen Test-Kennung und \"test\": true. " +
                    "Testeinträge erscheinen nicht im öffentlichen Vergleich und nicht in der Adapterliste. " +
                    "Der Server prüft die Werte wie sonst auch (422 = unplausibel). Leere Felder werden weggelassen. " +
                    "Grenze: 5 neue Kennungen je Anschluss und Tag.";
        root.AddView(note, TopMargin(6));

        // Vorbelegung mit den eigenen Werten, sonst Beispielwerte
        var own = SohShare.BuildData(AppSession.Soh(this).Load(), AppSession.SohMinDeltaSoc);
        var soh = DbgField(root, "SOH (%)", own?.Soh.ToString(CultureInfo.InvariantCulture) ?? "92.5", numeric: true);
        var km = DbgField(root, "Kilometerstand", own?.Km.ToString(CultureInfo.InvariantCulture) ?? "40000", numeric: true);
        var err = DbgField(root, "Fehlerbereich ± %p (leer = weglassen)", own?.SohErr?.ToString(CultureInfo.InvariantCulture) ?? "", numeric: true);
        var bms = DbgField(root, "BMS-SOH (leer = weglassen)", own?.BmsSoh?.ToString(CultureInfo.InvariantCulture) ?? "", numeric: true);
        var year = DbgField(root, "Fahrzeugjahr (leer = weglassen)", SohShareClient.YearToShare(this)?.ToString() ?? "2021", numeric: true);
        var battery = DbgField(root, "Akku-Variante", SohShare.BatteryVariant, numeric: false);

        var adapterChoices = new List<string> { "(weglassen)" };
        adapterChoices.AddRange(AdapterModels.Keys);
        adapterChoices.Add("Freitext (wird verworfen)");
        var adapter = DbgChoice(root, "Adapter", adapterChoices, AdapterModels.Normalize(AppSession.AdapterName));
        var conn = DbgChoice(root, "Verbindung", ["(weglassen)", "classic", "ble"], AppSession.AdapterIsBle ? "ble" : "classic");

        var idInfo = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        idInfo.SetTextIsSelectable(true);
        idInfo.SetPadding(0, Dp(10), 0, 0);
        root.AddView(idInfo);
        void RenderIds()
        {
            var ids = SohShareDebug.TestIds(this);
            idInfo.Text = ids.Count == 0
                ? "Noch keine Test-Kennung (wird beim ersten Hochladen angelegt)."
                : $"Aktuelle Test-Kennung: {ids[^1].Id}\nTest-Kennungen insgesamt: {ids.Count}";
        }
        RenderIds();

        var output = UiTheme.Text(this, 12, UiTheme.TextPrimary);
        output.SetTextIsSelectable(true);
        output.Typeface = Android.Graphics.Typeface.Monospace;

        SohShareDebug.Report Read() => new(
            DbgNum(soh), DbgNum(km), DbgStr(battery), DbgNum(err), DbgNum(bms),
            adapter.SelectedItemPosition switch
            {
                0 => null,
                var i when i == adapterChoices.Count - 1 => "Annas Testadapter",
                var i => adapterChoices[i],
            },
            conn.SelectedItemPosition == 0 ? null : (string)conn.SelectedItem!,
            DbgNum(year) is { } y ? (int)Math.Round(y) : null);

        var send = UiTheme.StyledButton(this, "Hochladen (Test-Kennung)", UiTheme.ButtonStyle.Filled);
        send.Click += async (_, _) =>
        {
            send.Enabled = false;
            var r = Read();
            var (id, _) = SohShareDebug.Current(this);
            var json = SohShareDebug.Json(id, "…", r);
            output.Text = "Sende …\n" + json;
            var (status, body) = await SohShareDebug.UploadAsync(this, r);
            output.Text = $"Anfrage (Geheimnis ausgeblendet):\n{json}\n\nAntwort: {(status == 0 ? "keine Verbindung" : status.ToString())}\n{body}";
            send.Enabled = true;
            RenderIds();
            if (status == 200 && _currentPage == Page.Soh) RenderCompare();
        };
        root.AddView(send, TopMargin(12));

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var random = UiTheme.StyledButton(this, "Zufallswerte", UiTheme.ButtonStyle.Outlined);
        random.Click += (_, _) =>
        {
            var rnd = Random.Shared;
            double k = Math.Round(rnd.Next(1000, 120_000) / 1000.0) * 1000;
            double v = Math.Round((100 - k / 10_000 * 1.2 - rnd.NextDouble() * 4) * 2) / 2;
            soh.Text = v.ToString(CultureInfo.InvariantCulture);
            km.Text = k.ToString(CultureInfo.InvariantCulture);
            year.Text = rnd.Next(SohShare.MinYear, DateTime.UtcNow.Year + 1).ToString(CultureInfo.InvariantCulture);
        };
        row.AddView(random, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var newId = UiTheme.StyledButton(this, "Neue Test-Kennung", UiTheme.ButtonStyle.Outlined);
        newId.Click += (_, _) =>
        {
            SohShareDebug.NewTestId(this);
            RenderIds();
            output.Text = "Neue Test-Kennung angelegt. Der nächste Upload erzeugt einen weiteren Punkt.";
        };
        var lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { LeftMargin = Dp(8) };
        row.AddView(newId, lp);
        root.AddView(row, TopMargin(8));

        var delete = UiTheme.StyledButton(this, "Alle Testeinträge löschen", UiTheme.ButtonStyle.Outlined);
        delete.SetTextColor(UiTheme.Bad);
        delete.Click += async (_, _) =>
        {
            delete.Enabled = false;
            output.Text = "Lösche …";
            output.Text = await SohShareDebug.DeleteAllAsync(this);
            delete.Enabled = true;
            RenderIds();
            if (_currentPage == Page.Soh) RenderCompare();
        };
        root.AddView(delete, TopMargin(8));

        root.AddView(SettingSwitch("Testeinträge im Diagramm zeigen",
            "Lädt die Vergleichsdaten mit test=1. Wirkt nur, wenn der Vergleich eingeschaltet ist.",
            SohShareDebug.ShowTestPoints(this), on =>
            {
                SohShareDebug.SetShowTestPoints(this, on);
                if (_currentPage == Page.Soh) RenderCompare();
            }), TopMargin(10));

        root.AddView(output, TopMargin(12));

        scroll.SetOnApplyWindowInsetsListener(new InsetsListener((v, insets) =>
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;
            var bars = insets.GetInsets(WindowInsets.Type.SystemBars());
            v.SetPadding(0, bars.Top, 0, bars.Bottom);
        }));
        dlg.SetContentView(scroll);
        dlg.Show();
    }

    private EditText DbgField(LinearLayout parent, string label, string value, bool numeric)
    {
        var l = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        l.Text = label;
        parent.AddView(l, TopMargin(8));
        var e = new EditText(this) { Text = value };
        e.SetSingleLine(true);
        if (numeric) e.InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal | InputTypes.NumberFlagSigned;
        parent.AddView(e);
        return e;
    }

    private Spinner DbgChoice(LinearLayout parent, string label, List<string> items, string? selected)
    {
        var l = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        l.Text = label;
        parent.AddView(l, TopMargin(8));
        var s = new Spinner(this)
        {
            Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerDropDownItem, items),
        };
        int i = selected is null ? -1 : items.IndexOf(selected);
        if (i >= 0) s.SetSelection(i);
        parent.AddView(s);
        return s;
    }

    private static double? DbgNum(EditText e)
    {
        var t = (e.Text ?? "").Trim().Replace(',', '.');
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static string? DbgStr(EditText e)
    {
        var t = (e.Text ?? "").Trim();
        return t.Length == 0 ? null : t;
    }
}
#endif
