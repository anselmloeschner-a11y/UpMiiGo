using System.Globalization;
using Android.Content;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using AlertDialog = Android.App.AlertDialog;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// Seite „Ladekurve“: Ladevorgänge werden automatisch erkannt und aufgezeichnet
/// (siehe <see cref="ChargeMonitor"/>). Anzeige: Ladeleistung + SoC über der Zeit und Kennzahlen.
/// </summary>
public partial class MainActivity
{
    /// <summary>Abgeleiteter Kanal für das Diagramm: Ladeleistung positiv.</summary>
    private static readonly RecordChannel ChargeKwChannel = new("charge_kw", "Ladeleistung", "kW", 1, ChannelGroup.Battery);
    private static readonly RecordChannel ChargeSocChannel = new("charge_soc", "SoC", "%", 1, ChannelGroup.Battery);

    private TextView _chStatus = null!, _chStatusSub = null!, _chBgHint = null!;
    private Button _chBgEnable = null!, _chManual = null!;
    private TextView _chManualHint = null!;
    private LinearLayout _chDetail = null!, _chFacts = null!, _chList = null!;
    private TextView _chTitle = null!, _chDate = null!;
    private LineChartView _chChart = null!;
    private Button _chDelete = null!, _chShare = null!;
    private string? _chSelectedId;
    private long _chLastUi;

    private View BuildChargePage()
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };

        // Status
        var status = UiTheme.Card(this);
        _chStatus = UiTheme.Text(this, 16, UiTheme.TextPrimary, bold: true);
        status.AddView(_chStatus);
        _chStatusSub = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _chStatusSub.SetLineSpacing(0, 1.15f);
        status.AddView(_chStatusSub, TopMargin(2));
        // Start/Stopp von Hand, falls die Erkennung nicht anspringt oder zu früh/spät endet
        _chManual = UiTheme.StyledButton(this, T("Ladeaufzeichnung starten"), UiTheme.ButtonStyle.Filled);
        _chManual.Click += (_, _) => ToggleChargeManually();
        status.AddView(_chManual, TopMargin(10));
        _chManualHint = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _chManualHint.Text = T("Erst mit dem Adapter verbinden, dann lässt sich die Aufzeichnung von Hand starten.");
        _chManualHint.Gravity = GravityFlags.CenterHorizontal;
        status.AddView(_chManualHint, TopMargin(4));
        _chBgHint = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _chBgHint.SetLineSpacing(0, 1.15f);
        _chBgHint.Text = T("Bei geschlossener App wird nur aufgezeichnet, wenn die Hintergrundaufzeichnung eingeschaltet ist " +
                         "(Einstellungen). Der Adapter muss dazu während des Ladens stecken.");
        status.AddView(_chBgHint, TopMargin(8));
        _chBgEnable = UiTheme.StyledButton(this, T("Im Hintergrund aufzeichnen"), UiTheme.ButtonStyle.Outlined);
        _chBgEnable.Click += (_, _) => SetChargeBackground(true);
        status.AddView(_chBgEnable, TopMargin(6));
        page.AddView(status, TopMargin(8));

        // Detail (gewählter oder laufender Ladevorgang)
        _chDetail = UiTheme.Card(this);
        _chTitle = UiTheme.Text(this, 16, UiTheme.Primary, bold: true);
        _chDetail.AddView(_chTitle);
        _chDate = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _chDetail.AddView(_chDate);
        _chFacts = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _chDetail.AddView(_chFacts, TopMargin(8));
        _chChart = new LineChartView(this);
        _chDetail.AddView(_chChart, TopMargin(8));
        var legend = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        legend.Text = T("Blau: Ladeleistung (kW, links) · Orange: SoC (%, rechts) · X-Achse: Minuten");
        _chDetail.AddView(legend, TopMargin(4));
        var actions = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _chShare = UiTheme.StyledButton(this, T("CSV teilen"), UiTheme.ButtonStyle.Outlined);
        _chShare.Click += (_, _) => ShareChargeCsv();
        actions.AddView(_chShare, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = Dp(6) });
        _chDelete = UiTheme.StyledButton(this, T("Löschen"), UiTheme.ButtonStyle.Outlined);
        _chDelete.SetTextColor(UiTheme.Bad);
        _chDelete.Background = UiTheme.Pressable(this, UiTheme.Surface, 22, UiTheme.Bad);
        _chDelete.Click += (_, _) => ConfirmDeleteCharge();
        actions.AddView(_chDelete, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { LeftMargin = Dp(6) });
        _chDetail.AddView(actions, TopMargin(10));
        page.AddView(_chDetail, TopMargin(10));

        page.AddView(UiTheme.SectionTitle(this, T("Ladevorgänge")));
        _chList = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.AddView(_chList);

        AppSession.ChargeChanged += OnChargeChanged;
        AppSession.ChargeChecked += OnChargeChecked;
        return page;
    }

    private void OnChargeChanged() => RunOnUiThread(() =>
    {
        _chManualPending = false;
        if (_currentPage != Page.Charge) return;
        // Messpunkte höchstens alle 2 s neu zeichnen
        long now = Environment.TickCount64;
        if (AppSession.IsChargeLogging && now - _chLastUi < 2000) { RenderChargeStatus(); return; }
        _chLastUi = now;
        RenderCharges();
    });

    private void OnChargeChecked() => RunOnUiThread(() =>
    {
        _chManualPending = false;
        if (_currentPage == Page.Charge && !AppSession.IsChargeLogging) RenderChargeStatus();
    });

    private void RenderCharges()
    {
        if (_chList is null) return;
        RenderChargeStatus();

        var store = AppSession.Charges(this);
        var list = store.List();
        // Laufender Vorgang zuerst anzeigen, sonst der gewählte bzw. neueste
        if (AppSession.CurrentCharge is { } cur && (_chSelectedId is null || _chSelectedId == cur.Id)) _chSelectedId = cur.Id;
        if (_chSelectedId is null || list.All(m => m.Id != _chSelectedId)) _chSelectedId = list.FirstOrDefault()?.Id;
        RenderChargeDetail(list.FirstOrDefault(m => m.Id == _chSelectedId));

        var de = MiiBmsReader.Core.Loc.Culture;
        _chList.RemoveAllViews();
        if (list.Count == 0)
        {
            var empty = UiTheme.Text(this, 13, UiTheme.TextSecondary);
            empty.Text = T("Noch keine Ladevorgänge aufgezeichnet.");
            _chList.AddView(empty);
            return;
        }
        foreach (var m in list)
        {
            bool running = AppSession.CurrentCharge?.Id == m.Id;
            var card = UiTheme.Card(this);
            if (m.Id == _chSelectedId) card.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 14, UiTheme.Primary);
            var head = UiTheme.Text(this, 14, UiTheme.TextPrimary, bold: true);
            var start = m.StartUtc.ToLocalTime();
            double peak = m.MaxChargeKw();
            string kind = peak > ChargeStats.DcThresholdKw ? "DC" : "AC";
            head.Text = $"{DateTimeText(start, weekday: "ddd")} · {kind}" + (running ? T(" · läuft") : "");
            card.AddView(head);
            var sub = UiTheme.Text(this, 13, UiTheme.TextSecondary);
            sub.Text = Tf("{0} · {1} kWh", FormatDuration(m.Duration), m.EnergyRecoveredKWh.ToString("0.0", de))
                       + (m.SocStart is { } s0 && m.SocEnd is { } s1 ? Tf(" · SoC {0:0} → {1:0} %", s0, s1) : "");
            card.AddView(sub);
            var id = m.Id;
            card.Click += (_, _) =>
            {
                _chSelectedId = id;
                RenderCharges();
                _scroll.SmoothScrollTo(0, 0);
            };
            _chList.AddView(card, TopMargin(6));
        }
    }

    private void RenderChargeStatus()
    {
        var de = MiiBmsReader.Core.Loc.Culture;
        if (AppSession.IsChargeLogging && AppSession.CurrentCharge is { } cur)
        {
            var s = AppSession.LastChargeSample;
            var kw = s is null ? null : ChargeStats.ChargeKw(s);
            var soc = s?[RecordChannels.Soc] ?? s?[RecordChannels.SocAbs];
            _chStatus.Text = T("Ladevorgang wird aufgezeichnet");
            _chStatus.SetTextColor(UiTheme.Good);
            _chStatusSub.Text = Tf("seit {0:HH:mm} · {1}", cur.StartUtc.ToLocalTime(), FormatDuration(DateTime.UtcNow - cur.StartUtc))
                                + (soc is { } so ? Tf(" · SoC {0} %", so.ToString("0", de)) : "")
                                + (kw is { } k ? Tf(" · {0} kW", k.ToString("0.0", de)) : "")
                                + (AppSession.ChargeMon?.Detector.Manual == true
                                    ? "\n" + T("Von Hand gestartet: endet erst mit „Ladeaufzeichnung beenden“ oder wenn die Verbindung abbricht.")
                                    : "");
        }
        else if (_elm is not null)
        {
            _chStatus.Text = T("Erkennung aktiv");
            _chStatus.SetTextColor(UiTheme.TextPrimary);
            _chStatusSub.Text = T("Sobald Ladestrom fließt (mind. 30 s, Auto steht), startet die Aufzeichnung automatisch. " +
                                "Sie endet, wenn 2 Minuten lang kein Strom mehr fließt.")
                                + "\n\n" + ChargeDiagnosticText();
        }
        else
        {
            _chStatus.Text = T("Nicht verbunden");
            _chStatus.SetTextColor(UiTheme.TextSecondary);
            _chStatusSub.Text = AppSession.ChargeBackground
                ? T("Der Hintergrunddienst prüft jede Minute, ob das Auto lädt, und zeichnet dann automatisch auf.")
                : T("Mit dem Adapter verbinden – dann werden Ladevorgänge automatisch erkannt.");
        }
        _chBgHint.Visibility = AppSession.ChargeBackground ? ViewStates.Gone : ViewStates.Visible;
        _chBgEnable.Visibility = _chBgHint.Visibility;

        bool logging = AppSession.IsChargeLogging;
        _chManual.Text = logging ? T("Ladeaufzeichnung beenden") : T("Ladeaufzeichnung starten");
        UiTheme.ApplyButtonStyle(_chManual, logging ? UiTheme.ButtonStyle.Outlined : UiTheme.ButtonStyle.Filled);
        // Immer sichtbar; ohne Verbindung ausgegraut mit Hinweis
        bool canUse = AppSession.ChargeMon is not null;
        UiTheme.SetEnabledVisual(_chManual, canUse && !_chManualPending);
        _chManualHint.Visibility = canUse ? ViewStates.Gone : ViewStates.Visible;
    }

    private bool _chManualPending;

    private void ToggleChargeManually()
    {
        if (AppSession.ChargeMon is not { } mon || _chManualPending) return;
        if (AppSession.IsChargeLogging)
        {
            new AlertDialog.Builder(this)
                .SetTitle(T("Ladeaufzeichnung beenden?"))!
                .SetMessage(T("Der Ladevorgang wird gespeichert. Die automatische Erkennung startet erst wieder, wenn zwischendurch kein Ladestrom geflossen ist."))!
                .SetPositiveButton(T("Beenden"), (_, _) => { _chManualPending = true; mon.RequestManualStop(); RenderChargeStatus(); })!
                .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
                .Show();
            return;
        }
        _chManualPending = true;
        mon.RequestManualStart();
        RenderChargeStatus();
    }

    /// <summary>Diagnose der Ladeerkennung: welche Startbedingung bei der letzten Prüfung erfüllt war.</summary>
    private string ChargeDiagnosticText()
    {
        var de = MiiBmsReader.Core.Loc.Culture;
        if (AppSession.ChargeMon is not { } mon)
            return AppSession.ChargeMonError is { } err
                ? Tf("Diagnose: Erkennung gestoppt ({0}). Bitte neu verbinden.", err)
                : T("Diagnose: Erkennung startet …");
        if (mon.LastCheck is not { } c) return T("Diagnose: erste Prüfung läuft …");
        var lines = new List<string> { Tf("Diagnose (letzte Prüfung {0:HH:mm:ss}, alle {1} s):", c.Utc.ToLocalTime(), ChargeMonitor.IntervalSeconds) };
        if (c.Paused)
        {
            lines.Add(T("⏸ Pausiert, solange die 0–100-Messung scharf ist."));
            return string.Join("\n", lines);
        }
        string ok(bool b) => b ? "✓" : "✗";
        bool currentOk = c.CurrentA is { } a && a < ChargeDetector.StartCurrentA;
        lines.Add(c.CurrentA is { } cur
            ? Tf("{0} Strom {1} A (nötig: unter {2} A)", ok(currentOk), cur.ToString("0.0", de), ChargeDetector.StartCurrentA.ToString("0", de))
            : T("✗ Strom: keine Antwort vom Batteriesteuergerät"));
        if (c.SpeedAsked)
            lines.Add(c.SpeedKmh is { } v
                ? Tf("{0} Geschwindigkeit {1} km/h (nötig: unter 1)", ok(v < 1), v.ToString("0", de))
                : T("✓ Geschwindigkeit: keine Antwort (zählt als stehend)"));
        else
            lines.Add(T("– Geschwindigkeit: nicht geprüft (erst bei Ladestrom)"));
        if (c.CandidateSeconds > 0 || currentOk)
            lines.Add(Tf("Bedingung erfüllt seit {0} s von {1} s", c.CandidateSeconds.ToString("0", de), ChargeDetector.StartHoldSeconds.ToString("0", de)));
        if (c.Error is { } e) lines.Add(Tf("⚠ Fehler: {0}", e));
        return string.Join("\n", lines);
    }

    private void RenderChargeDetail(RecordingMeta? m)
    {
        if (m is null)
        {
            _chDetail.Visibility = ViewStates.Gone;
            return;
        }
        _chDetail.Visibility = ViewStates.Visible;
        var samples = AppSession.Charges(this).LoadSamples(m.Id);
        foreach (var s in samples)
        {
            s[ChargeKwChannel.Key] = ChargeStats.ChargeKw(s);
            s[ChargeSocChannel.Key] = s[RecordChannels.Soc] ?? s[RecordChannels.SocAbs];
        }
        var st = ChargeStats.Compute(samples);
        var de = MiiBmsReader.Core.Loc.Culture;
        bool running = AppSession.CurrentCharge?.Id == m.Id;

        _chTitle.Text = Tf("{0}-Ladevorgang", (samples.Count > 0 ? st.Kind : "")) + (running ? T(" (läuft)") : "");
        var start = m.StartUtc.ToLocalTime();
        var end = (m.EndUtc ?? m.LastSampleUtc ?? m.StartUtc).ToLocalTime();
        _chDate.Text = $"{DateText(start, "dddd,")} · {start:HH:mm} – {(running ? "…" : end.ToString("HH:mm"))}";

        _chFacts.RemoveAllViews();
        void Fact(string label, string? value)
        {
            if (value is null) return;
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            var l = UiTheme.Text(this, 14, UiTheme.TextSecondary);
            l.Text = label;
            row.AddView(l, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            var v = UiTheme.Text(this, 14, UiTheme.TextPrimary, bold: true);
            v.Text = value;
            row.AddView(v);
            _chFacts.AddView(row, TopMargin(2));
        }
        string? F(double? v, string fmt, string unit) => v is { } x ? x.ToString(fmt, de) + unit : null;

        Fact(T("Dauer"), samples.Count > 1 ? FormatDuration(st.Duration) : null);
        Fact(T("Energie in den Akku"), samples.Count > 1 ? st.EnergyKWh.ToString("0.00", de) + " kWh" : null);
        Fact(T("Spitzenleistung"), F(st.PeakKw, "0.0", " kW"));
        Fact(T("Mittlere Leistung"), F(st.AvgKw, "0.0", " kW"));
        Fact("SoC", st.SocStart is { } a && st.SocEnd is { } b ? $"{a.ToString("0", de)} → {b.ToString("0", de)} % (+{(b - a).ToString("0", de)})" : null);
        Fact("10 → 80 %", F(st.Minutes10To80, "0", " min"));
        Fact(T("Akku-Temperatur"), st.TempStart is { } t0 && st.TempEnd is { } t1
            ? $"{t0.ToString("0", de)} → {t1.ToString("0", de)} °C" + (st.TempMax > Math.Max(t0, t1) + 0.5 ? Tf(" (max. {0})", st.TempMax!.Value.ToString("0", de)) : "")
            : null);
        Fact(T("Höchste Zellspannung"), F(st.CellMaxV, "0.000", " V"));

        _chChart.SetData(samples, ChargeKwChannel, ChargeSocChannel, LineChartView.XAxis.Time);
        _chDelete.Visibility = running ? ViewStates.Gone : ViewStates.Visible;
        _chShare.Visibility = samples.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
    }

    private void SetChargeBackground(bool on)
    {
        AppSession.ChargeBackground = on;
        AppSession.SaveSettings(this);
        SohCapture.Apply(this);
        if (on) AskIgnoreBatteryOptimizations();
        RenderChargeStatus();
        if (_chargeBgSwitch is { } sw && sw.Checked != on) sw.Checked = on;
    }

    private Switch? _chargeBgSwitch;

    private View BuildChargeSetting() =>
        SettingSwitch(T("Ladevorgänge im Hintergrund aufzeichnen"),
            T("Bei geöffneter, verbundener App werden Ladevorgänge immer automatisch aufgezeichnet. " +
            "Eingeschaltet prüft ein Hintergrunddienst jede Minute, ob das Auto lädt, und zeichnet dann auch bei geschlossener App auf " +
            "(dauerhafte, unauffällige Benachrichtigung; der Adapter muss stecken)."),
            AppSession.ChargeBackground, on => SetChargeBackground(on), sw => _chargeBgSwitch = sw);

    private void ConfirmDeleteCharge()
    {
        if (_chSelectedId is not { } id) return;
        new AlertDialog.Builder(this)
            .SetTitle(T("Ladevorgang löschen?"))!
            .SetMessage(T("Der Ladevorgang wird endgültig gelöscht."))!
            .SetPositiveButton(T("Löschen"), (_, _) =>
            {
                AppSession.Charges(this).Delete(id);
                _chSelectedId = null;
                RenderCharges();
            })!
            .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
            .Show();
    }

    private void ShareChargeCsv()
    {
        if (_chSelectedId is not { } id) return;
        try
        {
            var dir = CsvShareProvider.ExportDirectory(this);
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir)) File.Delete(f);
            var path = AppSession.Charges(this).ExportCsv(id, dir, AppSession.CsvExcelGerman);
            var uri = CsvShareProvider.UriFor(System.IO.Path.GetFileName(path));
            var send = new Intent(Intent.ActionSend);
            send.SetType("text/csv");
            send.PutExtra(Intent.ExtraStream, uri);
            send.PutExtra(Intent.ExtraSubject, System.IO.Path.GetFileNameWithoutExtension(path));
            send.ClipData = ClipData.NewRawUri("", uri);
            send.AddFlags(ActivityFlags.GrantReadUriPermission);
            StartActivity(Intent.CreateChooser(send, T("CSV teilen")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(T("Export fehlgeschlagen: ") + ex.Message);
        }
    }
}

internal static class ChargeMetaExtensions
{
    /// <summary>Spitzenleistung aus den Metadaten (ohne Messpunkte zu laden), für die Liste.</summary>
    public static double MaxChargeKw(this RecordingMeta m) => m.PeakChargeKw ?? 0;
}
