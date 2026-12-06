using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>Seite „SOH“: experimentelle Schätzung des Batteriezustands aus Hintergrund-Datenpunkten.</summary>
public partial class MainActivity
{
    private static CultureInfo De => MiiBmsReader.Core.Loc.Culture;

    private LinearLayout _sohDisabledHint = null!;
    private TextView _sohValue = null!, _sohError = null!, _sohSub = null!, _sohLastAttempt = null!;
    private LinearLayout _sohPairs = null!, _sohPoints = null!;
    private Button _sohCaptureNow = null!;
    private Switch? _sohSwitch;

    private View BuildSohPage()
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };

        // Hinweis, wenn ausgeschaltet
        _sohDisabledHint = UiTheme.Card(this);
        _sohDisabledHint.Background = UiTheme.Rounded(this, UiTheme.WarnSoft, 14, UiTheme.Warn);
        var hint = UiTheme.Text(this, 14, UiTheme.TextPrimary);
        hint.Text = T("Die autonome Datenerfassung ist ausgeschaltet. Ohne sie kommen keine neuen Datenpunkte hinzu. " +
                    "Du kannst sie hier oder unter Einstellungen einschalten.");
        _sohDisabledHint.AddView(hint);
        var enable = UiTheme.StyledButton(this, T("Datenerfassung einschalten"), UiTheme.ButtonStyle.Filled);
        enable.Click += (_, _) => SetSohEnabled(true);
        _sohDisabledHint.AddView(enable, TopMargin(10));
        page.AddView(_sohDisabledHint, TopMargin(8));

        // Großer SOH-Wert
        var big = UiTheme.Card(this);
        big.SetGravity(GravityFlags.CenterHorizontal);
        var caption = UiTheme.Text(this, 13, UiTheme.TextSecondary, bold: true);
        caption.Text = T("GESCHÄTZTER SOH");
        caption.LetterSpacing = 0.06f;
        caption.Gravity = GravityFlags.Center;
        big.AddView(caption);
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.Center);
        _sohValue = UiTheme.Text(this, 56, UiTheme.Primary, bold: true);
        row.AddView(_sohValue);
        _sohError = UiTheme.Text(this, 22, UiTheme.TextSecondary, bold: true);
        _sohError.SetPadding(Dp(8), 0, 0, 0);
        row.AddView(_sohError);
        big.AddView(row);
        _sohSub = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _sohSub.Gravity = GravityFlags.Center;
        _sohSub.SetLineSpacing(0, 1.2f);
        big.AddView(_sohSub);
        page.AddView(big, TopMargin(12));

        // Anonymer Vergleich mit anderen Fahrzeugen (Punktwolke, antippen = Vollbild)
        AddCompareSection(page);

        // Experimenteller Charakter
        var warn = UiTheme.Card(this);
        warn.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 14);
        var warnText = UiTheme.Text(this, 12, UiTheme.TextPrimary);
        warnText.SetLineSpacing(0, 1.15f);
        warnText.Text =
            Tf("Experimentell: Der Wert ist eine eigene Schätzung und keine geprüfte Diagnose. " +
            "Für jeden Abschnitt mit mindestens {0} % SoC-Hub wird die nutzbare Kapazität " +
            "aus den vom BMS gezählten Amperestunden geteilt durch die SoC-Änderung berechnet und mit " +
            "{1:0} Ah Nennkapazität verglichen. Der SoC stammt selbst vom BMS, " +
            "Temperatur, Messauflösung und Ladeverluste verfälschen das Ergebnis. Abschnitte mit größerem SoC-Hub " +
            "zählen stärker (Gewicht ΔSoC²). Der Fehlerbereich ist die gewichtete Streuung der Abschnitte, " +
            "mindestens aber die Messauflösung. Bei wenigen Abschnitten ist er großzügig gewählt.", AppSession.SohMinDeltaSoc, MiiBmsDids.NominalCapacityAh);
        warn.AddView(warnText);
        page.AddView(warn, TopMargin(12));

        // Status und Aktionen
        page.AddView(UiTheme.SectionTitle(this, T("Datenerfassung")));
        var status = UiTheme.Card(this);
        _sohLastAttempt = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        _sohLastAttempt.SetLineSpacing(0, 1.15f);
        status.AddView(_sohLastAttempt);
        var buttons = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _sohCaptureNow = UiTheme.StyledButton(this, T("Jetzt erfassen"), UiTheme.ButtonStyle.Outlined);
        _sohCaptureNow.Click += async (_, _) => await CaptureSohNowAsync();
        buttons.AddView(_sohCaptureNow, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = Dp(6) });
        var reset = UiTheme.StyledButton(this, T("Daten zurücksetzen"), UiTheme.ButtonStyle.Outlined);
        reset.SetTextColor(UiTheme.Bad);
        reset.Background = UiTheme.Pressable(this, UiTheme.Surface, 22, UiTheme.Bad);
        reset.Click += (_, _) => ConfirmSohReset();
        buttons.AddView(reset, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { LeftMargin = Dp(6) });
        status.AddView(buttons, TopMargin(10));
        page.AddView(status);

        page.AddView(UiTheme.SectionTitle(this, T("Verwendete Abschnitte")));
        _sohPairs = UiTheme.Card(this);
        page.AddView(_sohPairs);

        page.AddView(UiTheme.SectionTitle(this, T("Datenpunkte")));
        _sohPoints = UiTheme.Card(this);
        page.AddView(_sohPoints);

        AppSession.SohAttempted += OnSohDataChanged;
        AppSession.Soh(this).Changed += OnSohDataChanged;
        return page;
    }

    private LinearLayout.LayoutParams TopMargin(int dp) =>
        new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(dp) };

    private void OnSohDataChanged() => RunOnUiThread(() =>
    {
        if (_currentPage == Page.Soh) RenderSoh();
    });

    private void RenderSoh()
    {
        if (_sohValue is null) return;
        _sohDisabledHint.Visibility = AppSession.SohEnabled ? ViewStates.Gone : ViewStates.Visible;
        UiTheme.SetEnabledVisual(_sohCaptureNow, _elm is not null && !_busy && AppSession.SohEnabled);

        var points = AppSession.Soh(this).Load().OrderBy(p => p.TimestampUtc).ToList();
        var r = SohCalculator.Compute(points, AppSession.SohMinDeltaSoc);

        if (r.SohPercent is { } soh)
        {
            _sohValue.Text = soh.ToString("0", De) + " %";
            _sohValue.SetTextColor(soh >= 85 ? UiTheme.Good : soh >= 70 ? UiTheme.Warn : UiTheme.Bad);
            _sohError.Text = "± " + (r.ErrorPp ?? 0).ToString("0.#", De) + " %p";
            _sohError.Visibility = ViewStates.Visible;
        }
        else
        {
            _sohValue.Text = "–";
            _sohValue.SetTextColor(UiTheme.TextSecondary);
            _sohError.Visibility = ViewStates.Gone;
        }

        var sub = new List<string>();
        if (r.CapacityAh is { } cap)
            sub.Add((r.Pairs.Count == 1 ? Tf("Nutzbare Kapazität ≈ {0} Ah · aus 1 Abschnitt", cap.ToString("0.0", De)) : Tf("Nutzbare Kapazität ≈ {0} Ah · aus {1} Abschnitten", cap.ToString("0.0", De), r.Pairs.Count)));
        else if (r.Reason is not null)
            sub.Add(r.Reason);
        sub.Add((r.PointCount == 1 ? T("1 Datenpunkt gespeichert") : Tf("{0} Datenpunkte gespeichert", r.PointCount)));
        if (SohCalculator.AverageConsumption(points) is { } avg)
            sub.Add(Tf("Ø Verbrauch {0} kWh/100 km (Akku, inkl. Rekuperation)", avg.ToString("0.0", De)));
        if (r.BmsSohPercent is { } bms)
            sub.Add(Tf("Zum Vergleich: BMS meldet {0} %", bms.ToString("0", De)));
        _sohSub.Text = string.Join("\n", sub);

        var last = AppSession.LastSohAttempt(this);
        _sohLastAttempt.Text =
            (AppSession.SohEnabled
                ? (AppSession.SohEveryMinute
                      ? T("Eingeschaltet · Prüfung jede Minute. Gespeichert werden Start, Ende und alle 15 Minuten ein Zwischenpunkt, zusätzlich beim Verbinden und Trennen. ")
                      : T("Eingeschaltet · Prüfung etwa alle 15 Minuten, zusätzlich beim Verbinden und Trennen. ")) +
                  Tf("Abgefragt wird nur, wenn die Bordspannung mindestens {0} V beträgt (Auto an oder lädt).", SohSampler.AwakeVoltage.ToString("0.0", De))
                : T("Ausgeschaltet")) +
            "\n" + (last is { } l
                ? Tf("Letzte Hintergrundabfrage: {0} · {1}", DateTimeText(l.Utc.ToLocalTime()), l.Text)
                : T("Noch keine Hintergrundabfrage."));

        RenderSohPairs(r);
        RenderSohPoints(points, r);
    }

    private void RenderSohPairs(SohResult r)
    {
        _sohPairs.RemoveAllViews();
        if (r.Pairs.Count == 0)
        {
            var t = UiTheme.Text(this, 13, UiTheme.TextSecondary);
            t.Text = Tf("Noch keine. Ein Abschnitt entsteht, sobald sich der SoC zwischen zwei Datenpunkten um mindestens {0} % geändert hat.", AppSession.SohMinDeltaSoc);
            _sohPairs.AddView(t);
            return;
        }
        bool first = true;
        foreach (var pr in r.Pairs.Reverse())
        {
            if (!first) _sohPairs.AddView(Divider());
            first = false;
            var line = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            line.SetGravity(GravityFlags.CenterVertical);
            var left = UiTheme.Text(this, 13, UiTheme.TextPrimary);
            left.SetLineSpacing(0, 1.15f);
            left.Text = $"{Fmt(pr.From.TimestampUtc)} → {Fmt(pr.To.TimestampUtc)}\n" +
                        Tf("SoC {0} → {1} % · " +
                        "{2} Ah {3}", pr.From.SocAbsolute?.ToString("0.0", De), pr.To.SocAbsolute?.ToString("0.0", De), Math.Abs(pr.NetAh).ToString("0.0", De), (pr.DeltaSoc > 0 ? T("entnommen") : T("geladen")));
            line.AddView(left, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            var right = UiTheme.Text(this, 16, UiTheme.Primary, bold: true);
            right.Text = pr.SohPercent.ToString("0.0", De) + " %";
            right.Gravity = GravityFlags.End;
            line.AddView(right);
            _sohPairs.AddView(line);
        }
    }

    private void RenderSohPoints(List<SohPoint> points, SohResult r)
    {
        _sohPoints.RemoveAllViews();
        if (points.Count == 0)
        {
            var t = UiTheme.Text(this, 13, UiTheme.TextSecondary);
            t.Text = T("Noch keine Datenpunkte.");
            _sohPoints.AddView(t);
            return;
        }

        var used = new HashSet<SohPoint>(r.Pairs.SelectMany(p => new[] { p.From, p.To }));
        const int maxShown = 100;
        for (int i = points.Count - 1; i >= 0 && i >= points.Count - maxShown; i--)
        {
            var p = points[i];
            if (i < points.Count - 1) _sohPoints.AddView(Divider());

            var head = UiTheme.Text(this, 14, UiTheme.TextPrimary, bold: true);
            head.Text = $"{(used.Contains(p) ? "● " : "")}{Fmt(p.TimestampUtc)} · {T(p.Source)}" +
                        (SohCalculator.IsRestPoint(p) ? "" : T(" · unter Last"));
            if (used.Contains(p)) head.SetTextColor(UiTheme.Primary);
            _sohPoints.AddView(head);

            var parts = new List<string>
            {
                Tf("SoC {0} % abs. / {1} % Anz.", N(p.SocAbsolute, "0.0"), N(p.SocDisplay, "0")),
                $"{N(p.OdometerKm, "0")} km",
            };
            if (p.AmbientC is not null) parts.Add(Tf("außen {0} °C", N(p.AmbientC, "0")));
            if (p.PackTempC is not null) parts.Add(Tf("Akku {0} °C", N(p.PackTempC, "0")));
            if (p.BmsSohPercent is not null) parts.Add(Tf("BMS-SOH {0} %", N(p.BmsSohPercent, "0")));

            if (i > 0)
            {
                var st = SohCalculator.Step(points[i - 1], p);
                var delta = new List<string>();
                if (st.DistanceKm is { } km && km > 0) delta.Add(Tf("+{0} km", km.ToString("0", De)));
                if (st.DeltaSoc is { } ds) delta.Add(Tf("SoC {0}{1} %", (ds >= 0 ? "+" : ""), ds.ToString("0.0", De)));
                if (st.NetAh is { } ah && Math.Abs(ah) >= 0.1) delta.Add($"{(-ah >= 0 ? "+" : "")}{(-ah).ToString("0.0", De)} Ah");
                if (st.ConsumptionKWhPer100Km is { } c) delta.Add(Tf("≈ {0} kWh/100 km", c.ToString("0.0", De)));
                if (delta.Count > 0) parts.Add(T("seit vorher: ") + string.Join(", ", delta));
            }

            var body = UiTheme.Text(this, 12, UiTheme.TextSecondary);
            body.SetLineSpacing(0, 1.15f);
            body.Text = string.Join(" · ", parts);
            _sohPoints.AddView(body);
        }
        if (points.Count > maxShown)
        {
            var more = UiTheme.Text(this, 12, UiTheme.TextSecondary);
            more.Text = Tf("… und {0} ältere Datenpunkte (fließen trotzdem ein).", points.Count - maxShown);
            _sohPoints.AddView(more, TopMargin(8));
        }
    }

    private static string Fmt(DateTime utc) => DateTimeText(utc.ToLocalTime());
    private static string N(double? v, string format) => v?.ToString(format, De) ?? "–";

    private async Task CaptureSohNowAsync()
    {
        if (_elm is null || _busy) return;
        SetStatus(T("Erfasse SOH-Datenpunkt …"));
        UiTheme.SetEnabledVisual(_sohCaptureNow, false);
        var ok = await AppSession.CaptureSohPointAsync(this, "Manuell");
        SetStatus(ok ? T("SOH-Datenpunkt gespeichert") : T("Kein neuer Datenpunkt (keine Antwort oder keine Änderung)"));
        RenderSoh();
    }

    private void ConfirmSohReset()
    {
        new AlertDialog.Builder(this)
            .SetTitle(T("SOH-Daten zurücksetzen?"))!
            .SetMessage(T("Alle gespeicherten Datenpunkte werden gelöscht. Die Schätzung beginnt danach von vorn."))!
            .SetPositiveButton(T("Löschen"), (_, _) =>
            {
                AppSession.Soh(this).Clear();
                RenderSoh();
            })!
            .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
            .Show();
    }

    // ---------------------------------------------------------------- Ein/Aus

    private static readonly (string Label, bool EveryMinute)[] SohIntervalOptions =
    [
        ("Jede Minute (mit Benachrichtigung)", true),
        ("Alle 15 Minuten (sparsamer)", false),
    ];

    private View BuildSohSetting()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.AddView(SettingSwitch(T("Autonome SOH-Datenerfassung"),
            T("Prüft im Hintergrund, ob das Auto an ist oder lädt, und speichert dann Datenpunkte für die SOH-Seite. " +
            "Bei ausgeschaltetem Auto werden keine Anfragen ans Fahrzeug geschickt."),
            AppSession.SohEnabled, on => SetSohEnabled(on), sw => _sohSwitch = sw));

        var interval = MakeSpinner(SohIntervalOptions.Select(o => T(o.Label)));
        interval.SetSelection(AppSession.SohEveryMinute ? 0 : 1);
        interval.ItemSelected += (_, e) =>
        {
            bool every = SohIntervalOptions[e.Position].EveryMinute;
            if (every == AppSession.SohEveryMinute) return;
            AppSession.SohEveryMinute = every;
            AppSession.SaveSettings(this);
            SohCapture.Apply(this);
            RenderSoh();
        };
        box.AddView(AppearanceGap());
        box.AddView(LabeledRow(T("Prüfintervall"), interval));

        var minSoc = MakeSpinner(SohCalculator.MinDeltaSocChoices.Select(v => $"{v} %"));
        minSoc.SetSelection(Math.Max(0, Array.IndexOf(SohCalculator.MinDeltaSocChoices, AppSession.SohMinDeltaSoc)));
        minSoc.ItemSelected += (_, e) =>
        {
            AppSession.SohMinDeltaSoc = SohCalculator.MinDeltaSocChoices[e.Position];
            AppSession.SaveSettings(this);
            RenderSoh();
        };
        box.AddView(AppearanceGap());
        box.AddView(LabeledRow(T("Min. SoC-Hub je Abschnitt"), minSoc));
        return box;
    }

    private void SetSohEnabled(bool on)
    {
        if (AppSession.SohEnabled == on)
        {
            if (_sohSwitch is not null && _sohSwitch.Checked != on) _sohSwitch.Checked = on;
            return;
        }
        if (on && !EnsurePermissions())
        {
            SetStatus(T("Bitte Bluetooth-Berechtigung erlauben und die Datenerfassung danach erneut einschalten."));
            if (_sohSwitch is not null) _sohSwitch.Checked = false;
            return;
        }
        AppSession.SohEnabled = on;
        AppSession.SaveSettings(this);
        SohCapture.Apply(this);
        if (_sohSwitch is not null && _sohSwitch.Checked != on) _sohSwitch.Checked = on;
        RenderSoh();
        if (on) AskIgnoreBatteryOptimizations();
    }

    /// <summary>Beim Einschalten einer Hintergrundoption: siehe <see cref="EnsureBackgroundAllowed"/>.</summary>
    private void AskIgnoreBatteryOptimizations() => EnsureBackgroundAllowed();

    /// <summary>Pro App-Start höchstens einmal nachfragen (auch wenn mehrere Optionen eingeschaltet werden).</summary>
    private static bool _backgroundAsked;
    private const string XiaomiHintShownKey = "xiaomiAutostartHintShown";

    private static bool IsXiaomi =>
        Build.Manufacturer is { } m && (m.Contains("xiaomi", StringComparison.OrdinalIgnoreCase)
                                        || m.Contains("redmi", StringComparison.OrdinalIgnoreCase)
                                        || m.Contains("poco", StringComparison.OrdinalIgnoreCase));

    private bool IsIgnoringBatteryOptimizations()
    {
        try { return ((PowerManager)GetSystemService(PowerService)!).IsIgnoringBatteryOptimizations(PackageName); }
        catch (Exception) { return false; }
    }

    private static bool AnyBackgroundOption =>
        AppSession.AutoMode || AppSession.ChargeBackground || AppSession.AutoTrip || AppSession.SohEnabled;

    /// <summary>
    /// Hintergrundbetrieb absichern: Ohne Ausnahme von der Akku-Optimierung lässt Android Dienst und Job oft
    /// stundenlang ausfallen. Fragt höchstens einmal pro App-Start; auf Xiaomi/Redmi/POCO zusätzlich einmalig
    /// den Hinweis auf „Autostart“ und „Keine Einschränkungen“.
    /// </summary>
    private void EnsureBackgroundAllowed()
    {
        if (_backgroundAsked) return;
        _backgroundAsked = true;
        bool needBattery = !IsIgnoringBatteryOptimizations();
        var prefs = GetSharedPreferences("upmiigo", FileCreationMode.Private)!;
        if (IsXiaomi && !prefs.GetBoolean(XiaomiHintShownKey, false))
        {
            prefs.Edit()!.PutBoolean(XiaomiHintShownKey, true)!.Apply();
            ShowXiaomiHint(() => { if (needBattery) RequestIgnoreBatteryOptimizations(); });
        }
        else if (needBattery)
            RequestIgnoreBatteryOptimizations();
        else if (NeedsExactAlarms && !CanUseExactAlarms())
            RequestExactAlarms(); // nur Play-Version ab Android 14 (sonst per USE_EXACT_ALARM erlaubt)
    }

    /// <summary>Minütliche Prüfung im Hintergrund nutzt einen exakten Wecker.</summary>
    private static bool NeedsExactAlarms => SohCapture.NeedsMonitorService;

    /// <summary>
    /// Exakte Wecker erlaubt? Die Play-Version hat nur SCHEDULE_EXACT_ALARM, das ab Android 14
    /// vom Nutzer erteilt werden muss. Ohne Erlaubnis läuft der Wecker ungenauer (im Ruhemodus seltener).
    /// </summary>
    private bool CanUseExactAlarms()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return true;
        try { return ((Android.App.AlarmManager)GetSystemService(AlarmService)!).CanScheduleExactAlarms(); }
        catch (Exception) { return true; }
    }

    private void RequestExactAlarms()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return;
        try
        {
            StartActivity(new Intent(Android.Provider.Settings.ActionRequestScheduleExactAlarm,
                Android.Net.Uri.Parse("package:" + PackageName)));
        }
        catch (Exception) { OpenAppDetails(); }
    }

    private void RequestIgnoreBatteryOptimizations()
    {
        try
        {
            StartActivity(new Intent(Android.Provider.Settings.ActionRequestIgnoreBatteryOptimizations,
                Android.Net.Uri.Parse("package:" + PackageName)));
        }
        catch (Exception)
        {
            try { StartActivity(new Intent(Android.Provider.Settings.ActionIgnoreBatteryOptimizationSettings)); }
            catch (Exception) { }
        }
    }

    private void OpenAutostartSettings()
    {
        try
        {
            StartActivity(new Intent().SetComponent(new ComponentName("com.miui.securitycenter",
                "com.miui.permcenter.autostart.AutoStartManagementActivity")));
        }
        catch (Exception)
        {
            OpenAppDetails();
        }
    }

    private void OpenAppDetails()
    {
        try
        {
            StartActivity(new Intent(Android.Provider.Settings.ActionApplicationDetailsSettings,
                Android.Net.Uri.Parse("package:" + PackageName)));
        }
        catch (Exception) { }
    }

    private void ShowXiaomiHint(Action? after = null)
    {
        new AlertDialog.Builder(this)
            .SetTitle(T("Hintergrundbetrieb"))!
            .SetMessage(T("Xiaomi beendet Hintergrund-Apps sehr streng. Bitte für UpMiiGo „Autostart“ einschalten und unter Akku „Keine Einschränkungen“ wählen."))!
            .SetPositiveButton(T("Autostart öffnen"), (_, _) => OpenAutostartSettings())!
            .SetNegativeButton(T("Später"), (_, _) => { })!
            .SetOnDismissListener(new DismissListener(() => after?.Invoke()))!
            .Show();
    }

    /// <summary>Einstellungen → „Hintergrundbetrieb prüfen“: Status zeigen und die Einstellungen erneut öffnen.</summary>
    private void ShowBackgroundCheck()
    {
        bool ignoring = IsIgnoringBatteryOptimizations();
        string msg = (ignoring
                ? T("Akku-Optimierung: aus – gut, UpMiiGo darf im Hintergrund laufen.")
                : T("Akku-Optimierung: an – Android kann Hintergrundprüfung und Ladelog stundenlang aussetzen."))
            + (NeedsExactAlarms && !CanUseExactAlarms()
                ? "\n\n" + T("Wecker und Erinnerungen: nicht erlaubt – die minütliche Prüfung im Hintergrund läuft ungenauer. Bitte unter „Wecker und Erinnerungen“ erlauben.")
                : "")
            + (IsXiaomi ? "\n\n" + T("Xiaomi beendet Hintergrund-Apps sehr streng. Bitte für UpMiiGo „Autostart“ einschalten und unter Akku „Keine Einschränkungen“ wählen.") : "");
        var b = new AlertDialog.Builder(this)
            .SetTitle(T("Hintergrundbetrieb prüfen"))!
            .SetMessage(msg)!
            .SetPositiveButton(T("Akku-Optimierung"), (_, _) =>
            {
                if (ignoring) OpenAppDetails(); else RequestIgnoreBatteryOptimizations();
            })!
            .SetNegativeButton(T("Schließen"), (_, _) => { })!;
        b.SetNeutralButton(IsXiaomi ? T("Autostart öffnen")
            : NeedsExactAlarms && !CanUseExactAlarms() ? T("Wecker erlauben") : T("App-Einstellungen"), (_, _) =>
        {
            if (IsXiaomi) OpenAutostartSettings();
            else if (NeedsExactAlarms && !CanUseExactAlarms()) RequestExactAlarms();
            else OpenAppDetails();
        });
        b.Show();
    }

    private sealed class DismissListener(Action onDismiss) : Java.Lang.Object, IDialogInterfaceOnDismissListener
    {
        public void OnDismiss(IDialogInterface? dialog) => onDismiss();
    }
}
