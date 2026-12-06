using Android.Content;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// Übersicht, ganz unten: „Fun Facts über dein Auto“ aus Kilometerstand und Energiezählern.
/// Die zuletzt gelesenen Werte werden gemerkt, damit die Fakten auch ohne Verbindung sichtbar sind.
/// </summary>
public partial class MainActivity
{
    private const string FunPrefs = "funfacts";
    private LinearLayout _funList = null!;
    private TextView _funInfo = null!;
    private double? _funOdo, _funCharged, _funDischarged;
    private DateTime? _funReadUtc;

    private void AddFunFactsSection(LinearLayout page)
    {
        page.AddView(UiTheme.SectionTitle(this, T("Fun Facts über dein Auto")));
        var card = UiTheme.Card(this);
        _funList = new LinearLayout(this) { Orientation = Orientation.Vertical };
        card.AddView(_funList);
        _funInfo = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _funInfo.SetPadding(0, Dp(8), 0, 0);
        card.AddView(_funInfo);
        page.AddView(card);

        LoadFunValues();
        RenderFunFacts();
    }

    private void LoadFunValues()
    {
        var p = GetSharedPreferences(FunPrefs, FileCreationMode.Private)!;
        static double? D(ISharedPreferences p, string k) => p.Contains(k) ? p.GetFloat(k, 0) : null;
        _funOdo = D(p, "odo");
        _funCharged = D(p, "charged");
        _funDischarged = D(p, "discharged");
        long ticks = p.GetLong("ticks", 0);
        _funReadUtc = ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
    }

    /// <summary>Neue Werte übernehmen (null = unverändert) und merken.</summary>
    private void UpdateFunValues(double? odometerKm, double? kWhCharged, double? kWhDischarged)
    {
        if (odometerKm is null && kWhCharged is null && kWhDischarged is null) return;
        _funOdo = odometerKm ?? _funOdo;
        _funCharged = kWhCharged ?? _funCharged;
        _funDischarged = kWhDischarged ?? _funDischarged;
        _funReadUtc = DateTime.UtcNow;
        var e = GetSharedPreferences(FunPrefs, FileCreationMode.Private)!.Edit()!;
        if (_funOdo is { } o) e.PutFloat("odo", (float)o);
        if (_funCharged is { } c) e.PutFloat("charged", (float)c);
        if (_funDischarged is { } d) e.PutFloat("discharged", (float)d);
        e.PutLong("ticks", _funReadUtc.Value.Ticks);
        e.Apply();
        RunOnUiThread(RenderFunFacts);
    }

    /// <summary>Kilometerstand vom Batteriesteuergerät lesen (für die Fun Facts).</summary>
    private async Task ReadOdometerForFunAsync(Elm327Client elm)
    {
        try
        {
            var km = DriveDecoder.Odometer(await elm.ReadDidAsync(MiiBmsDids.Bms, DriveDids.Odometer));
            UpdateFunValues(km, null, null);
        }
        catch (Exception ex) when (ex is ObdException or TimeoutException or IOException or IndexOutOfRangeException) { }
    }

    private void RenderFunFacts()
    {
        if (_funList is null) return;
        _funList.RemoveAllViews();
        var facts = FunFacts.Build(_funOdo, _funCharged, _funDischarged);
        if (facts.Count == 0)
        {
            var empty = UiTheme.Text(this, 13, UiTheme.TextSecondary);
            empty.Text = T("Verbinde dich und tippe auf „Alles lesen“, dann erscheinen hier Fakten aus Kilometerstand und Energiezählern.");
            _funList.AddView(empty);
            _funInfo.Visibility = ViewStates.Gone;
            return;
        }
        for (int i = 0; i < facts.Count; i++)
        {
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            row.SetGravity(GravityFlags.CenterVertical);

            var icon = new TextView(this) { Text = facts[i].Icon, Gravity = GravityFlags.Center };
            icon.SetTextSize(Android.Util.ComplexUnitType.Sp, 20);
            icon.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 22);
            icon.ImportantForAccessibility = ImportantForAccessibility.No;
            row.AddView(icon, new LinearLayout.LayoutParams(Dp(44), Dp(44)) { RightMargin = Dp(12) });

            var text = UiTheme.Text(this, 14, UiTheme.TextPrimary);
            text.Text = facts[i].Text;
            row.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

            var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
            if (i > 0) lp.TopMargin = Dp(10);
            _funList.AddView(row, lp);
        }
        _funInfo.Visibility = ViewStates.Visible;
        var parts = new List<string>();
        if (_funOdo is { } km) parts.Add(Tf("{0} km", km.ToString("N0", Loc.Culture)));
        if (_funCharged is { } ch) parts.Add(Tf("{0} kWh geladen", ch.ToString("N0", Loc.Culture)));
        _funInfo.Text = Tf("Grundlage: {0}", string.Join(" · ", parts))
                        + (_funReadUtc is { } t ? Tf(" · Stand {0}", DateTimeText(t.ToLocalTime())) : "")
                        + T(" · Vergleichswerte: Benziner 5 l/100 km, Haushalt 3.500 kWh/Jahr.");
    }
}
