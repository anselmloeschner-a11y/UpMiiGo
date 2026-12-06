using System.Globalization;
using Android.Graphics;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>Seite „0–100“: Beschleunigungstest mit automatischer Starterkennung.</summary>
public partial class MainActivity
{
    private TextView _spSpeed = null!, _spStatus = null!, _spRate = null!, _spChartTitle = null!;
    private Button _spArm = null!, _spDelete = null!;
    private SprintChartView _spChart = null!;
    private LinearLayout _spList = null!;
    private CancellationTokenSource? _sprintCts;
    private SprintDetector? _detector;
    private SprintRun? _spSelected;
    private long _spLastUi;
    private string? _spLastMessage;

    private SprintStore? _sprintStore;
    private SprintStore Sprints => _sprintStore ??=
        new SprintStore(System.IO.Path.Combine(FilesDir!.AbsolutePath, "sprints"));

    private View BuildSprintPage()
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };

        // Live
        var live = UiTheme.Card(this);
        live.SetGravity(GravityFlags.CenterHorizontal);
        _spSpeed = UiTheme.Text(this, 56, UiTheme.Primary, bold: true);
        _spSpeed.Gravity = GravityFlags.Center;
        _spSpeed.Text = T("– km/h");
        live.AddView(_spSpeed);
        _spStatus = UiTheme.Text(this, 15, UiTheme.TextPrimary, bold: true);
        _spStatus.Gravity = GravityFlags.Center;
        live.AddView(_spStatus);
        _spRate = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _spRate.Gravity = GravityFlags.Center;
        live.AddView(_spRate);
        _spArm = UiTheme.StyledButton(this, T("Messung bereit machen"), UiTheme.ButtonStyle.Filled);
        _spArm.Click += (_, _) => ToggleSprint();
        live.AddView(_spArm, TopMargin(10));
        var hint = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        hint.SetLineSpacing(0, 1.15f);
        hint.Text = Tf("Bereit machen, anhalten (0 km/h), dann voll beschleunigen. Der Start wird automatisch erkannt. " +
                    "Gespeichert werden Läufe, die 30 km/h in höchstens {0:0} s erreichen. " +
                    "Nur auf abgesperrter Strecke oder wo es sicher und erlaubt ist – Augen auf die Straße!", SprintDetector.MaxT30);
        live.AddView(hint, TopMargin(10));
        page.AddView(live, TopMargin(8));
        page.AddView(BuildSprintExplanation(), TopMargin(10));

        // Diagramm
        page.AddView(UiTheme.SectionTitle(this, T("Diagramm")));
        var chartCard = UiTheme.Card(this);
        _spChartTitle = UiTheme.Text(this, 13, UiTheme.TextSecondary);
        chartCard.AddView(_spChartTitle);
        _spChart = new SprintChartView(this);
        chartCard.AddView(_spChart, TopMargin(6));
        var legend = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        legend.Text = T("Blau: Geschwindigkeit (km/h, links) · Orange: Motorleistung (kW, rechts)");
        chartCard.AddView(legend, TopMargin(4));
        _spDelete = UiTheme.StyledButton(this, T("Lauf löschen"), UiTheme.ButtonStyle.Outlined);
        _spDelete.SetTextColor(UiTheme.Bad);
        _spDelete.Background = UiTheme.Pressable(this, UiTheme.Surface, 22, UiTheme.Bad);
        _spDelete.Click += (_, _) => ConfirmDeleteSprint();
        chartCard.AddView(_spDelete, TopMargin(8));
        page.AddView(chartCard);

        page.AddView(UiTheme.SectionTitle(this, T("Beschleunigungsläufe")));
        _spList = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.AddView(_spList);

        RenderSprintControls();
        return page;
    }

    // ---------------------------------------------------------------- Erklärung (ausblendbar)

    private const string SprintHelpPref = "sprintHelpCollapsed";

    /// <summary>Kurze Erklärung, was und wie gemessen wird. Auf-/zuklappbar, Zustand wird gemerkt.</summary>
    private View BuildSprintExplanation()
    {
        var prefs = GetSharedPreferences("upmiigo", Android.Content.FileCreationMode.Private)!;
        var card = UiTheme.Card(this);
        var head = UiTheme.Text(this, 14, UiTheme.Primary, bold: true);
        card.AddView(head);
        var body = UiTheme.Text(this, 13, UiTheme.TextPrimary);
        body.SetLineSpacing(0, 1.2f);
        body.Text =
            Tf("Was wird gemessen?\n" +
            "Die Zeit von 0 auf 30, 50 und 100 km/h. Dazu die Motorleistung (kW) im Diagramm.\n\n" +
            "Woher kommen die Werte?\n" +
            "Direkt aus der Motorelektronik des Autos über den OBD-Adapter: die Geschwindigkeit, die auch der Tacho bekommt " +
            "(ganze km/h), und die Motorleistung. GPS wird nicht verwendet.\n\n" +
            "Wie läuft die Messung?\n" +
            "• Solange die Messung bereit ist, fragt die App nur noch diese beiden Werte ab – so schnell der Adapter kann " +
            "(Geschwindigkeit bei jeder Anfrage, Leistung bei jeder zweiten). Die erreichte Rate steht oben unter dem Status.\n" +
            "• Start: Das Auto muss stehen (0 km/h). Sobald es schneller als {0:0} km/h wird, beginnt der Lauf. " +
            "Der genaue Losfahrzeitpunkt wird aus den ersten Messpunkten auf 0 km/h zurückgerechnet.\n" +
            "• Die Zeitpunkte für 30/50/100 km/h werden zwischen zwei Messpunkten linear interpoliert.\n" +
            "• Ende: Die Geschwindigkeit sinkt um {1:0} km/h oder steigt {2:0} s lang nicht mehr.\n" +
            "• Gültig ist ein Lauf nur, wenn 30 km/h in höchstens {3:0} s erreicht werden – normales Anfahren zählt nicht. " +
            "Mehrere Läufe hintereinander werden ohne Neustart erkannt.\n\n" +
            "Wie genau ist das?\n" +
            "Die Genauigkeit hängt von der Messrate ab: Bei 5–10 Messungen pro Sekunde liegt sie etwa bei ±0,1–0,2 s. " +
            "Lücken über {4:0.0} s verwerfen den Lauf. Die Werte sind Vergleichswerte für dein Auto, keine geeichte Messung – " +
            "Reifen, Beladung, Akkustand und Temperatur beeinflussen das Ergebnis.", SprintDetector.ReadyBelowKmh, SprintDetector.DropKmh, SprintDetector.StallSeconds, SprintDetector.MaxT30, SprintDetector.MaxGapSeconds);
        card.AddView(body, TopMargin(6));

        void Apply(bool collapsed)
        {
            body.Visibility = collapsed ? ViewStates.Gone : ViewStates.Visible;
            head.Text = (collapsed ? "▸ " : "▾ ") + T("So wird gemessen") + (collapsed ? T(" (antippen)") : "");
        }
        bool collapsed = prefs.GetBoolean(SprintHelpPref, false);
        Apply(collapsed);
        head.Click += (_, _) =>
        {
            collapsed = !collapsed;
            Apply(collapsed);
            prefs.Edit()!.PutBoolean(SprintHelpPref, collapsed)!.Apply();
        };
        return card;
    }

    // ---------------------------------------------------------------- Messen

    private void ToggleSprint()
    {
        if (_sprintCts is not null)
        {
            StopSprint();
            return;
        }
        if (_elm is not { } elm)
        {
            SetStatus(T("Bitte zuerst verbinden."));
            return;
        }
        _liveCts?.Cancel(); // Live-Modus würde die Messrate halbieren

        var det = new SprintDetector();
        det.RunCompleted += OnSprintCompleted;
        det.RunDiscarded += reason => _spLastMessage = reason;
        _detector = det;
        _spLastMessage = null;
        var cts = new CancellationTokenSource();
        _sprintCts = cts;
        RenderSprintControls();

        _ = Task.Run(async () =>
        {
            try
            {
                await SprintSampler.RunAsync(elm, det, OnSprintSample, cts.Token);
            }
            catch (System.OperationCanceledException) { }
            catch (Exception ex)
            {
                _spLastMessage = T("Fehler: ") + ex.Message;
            }
            RunOnUiThread(() =>
            {
                if (_sprintCts == cts) _sprintCts = null;
                RenderSprintControls();
            });
        });
    }

    private void StopSprint()
    {
        _sprintCts?.Cancel();
        _sprintCts = null;
        _detector = null;
        SprintLink.Reset(); // Aufzeichnung/SOH sofort wieder normal
        RenderSprintControls();
    }

    private void OnSprintSample(double speed, double? power, double rateHz)
    {
        // UI höchstens 10× pro Sekunde aktualisieren
        long now = Environment.TickCount64;
        if (now - _spLastUi < 100) return;
        _spLastUi = now;
        var det = _detector;
        RunOnUiThread(() =>
        {
            _spSpeed.Text = $"{speed:0} km/h";
            _spRate.Text = Tf("{0:0.0} Messungen/s", rateHz) + (power is { } p ? Tf(" · {0:0} kW", p) : "");
            if (det is null) return;
            _spStatus.Text = (det.State switch
            {
                SprintDetector.Phase.WaitingForStop => T("Warte auf Stillstand …"),
                SprintDetector.Phase.Ready => T("Bereit – Gas!"),
                _ => T("Messung läuft …"),
            }) + (_spLastMessage is { } m && det.State != SprintDetector.Phase.Running ? $"\n({m})" : "");
            _spStatus.SetTextColor(det.State == SprintDetector.Phase.Ready ? UiTheme.Good : UiTheme.TextPrimary);
            if (det.State == SprintDetector.Phase.Running)
            {
                _spChartTitle.Text = T("Laufende Messung");
                _spChart.SetRun(det.CurrentSamples);
            }
        });
    }

    private void OnSprintCompleted(SprintRun run)
    {
        run.SocAtStart = _snapshot.SocDisplay ?? _snapshot.SocAbsolute;
        try { Sprints.Save(run); }
        catch (IOException ex) { _spLastMessage = T("Speichern fehlgeschlagen: ") + ex.Message; }
        _spLastMessage = T("Gespeichert: ") + run.Summary();
        RunOnUiThread(() =>
        {
            _spSelected = run;
            RenderSprints();
        });
    }

    // ---------------------------------------------------------------- Anzeige

    private void RenderSprintControls()
    {
        if (_spArm is null) return;
        bool armed = _sprintCts is not null;
        _spArm.Text = armed ? T("Messung beenden") : T("Messung bereit machen");
        UiTheme.ApplyButtonStyle(_spArm, armed ? UiTheme.ButtonStyle.Outlined : UiTheme.ButtonStyle.Filled);
        UiTheme.SetEnabledVisual(_spArm, armed || _elm is not null);
        if (!armed)
        {
            _spStatus.Text = _elm is null ? T("Nicht verbunden") : (_spLastMessage ?? T("Messung aus"));
            _spStatus.SetTextColor(UiTheme.TextPrimary);
            _spRate.Text = T("Liest nur Geschwindigkeit und Motorleistung, so schnell der Adapter kann.");
        }
    }

    private void RenderSprints()
    {
        if (_spList is null) return;
        var runs = Sprints.List();
        _spSelected ??= runs.FirstOrDefault();
        if (_spSelected is { } sel && runs.All(r => r.Id != sel.Id)) _spSelected = runs.FirstOrDefault();

        if (_spSelected is { } s)
        {
            _spChartTitle.Text = $"{DateTimeText(s.StartUtc.ToLocalTime(), seconds: true)} · {s.Summary()}";
            _spChart.SetRun(s.Samples, s.T30, s.T50, s.T100);
            _spDelete.Visibility = ViewStates.Visible;
        }
        else if (_sprintCts is null || _detector?.State != SprintDetector.Phase.Running)
        {
            _spChartTitle.Text = T("Noch kein Lauf gespeichert.");
            _spChart.SetRun([]);
            _spDelete.Visibility = ViewStates.Gone;
        }

        _spList.RemoveAllViews();
        if (runs.Count == 0)
        {
            var empty = UiTheme.Text(this, 13, UiTheme.TextSecondary);
            empty.Text = T("Noch keine Läufe.");
            _spList.AddView(empty);
            return;
        }

        // Bestzeiten markieren
        var best = SprintRun.Targets.ToDictionary(k => k, k => runs.Select(r => r.TimeTo(k)).Where(t => t is not null).DefaultIfEmpty().Min());
        var de = MiiBmsReader.Core.Loc.Culture;
        foreach (var r in runs)
        {
            var card = UiTheme.Card(this);
            bool selected = r.Id == _spSelected?.Id;
            if (selected) card.Background = UiTheme.Rounded(this, UiTheme.PrimarySoft, 14, UiTheme.Primary);
            var head = UiTheme.Text(this, 14, UiTheme.TextPrimary, bold: true);
            head.Text = DateTimeText(r.StartUtc.ToLocalTime());
            card.AddView(head);

            var times = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            foreach (var k in SprintRun.Targets)
            {
                var t = r.TimeTo(k);
                bool isBest = t is not null && best[k] is { } b && Math.Abs(t.Value - b) < 1e-9 && runs.Count > 1;
                var cell = UiTheme.Text(this, 15, isBest ? UiTheme.Good : UiTheme.Primary, bold: true);
                cell.Text = Tf("0–{0}\n{1}{2}", k, (t is { } v ? v.ToString("0.0", de) + " s" : "–"), (isBest ? " ★" : ""));
                times.AddView(cell, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            }
            card.AddView(times, TopMargin(4));

            var sub = UiTheme.Text(this, 12, UiTheme.TextSecondary);
            var parts = new List<string> { Tf("max. {0:0} km/h", r.MaxSpeedKmh) };
            if (r.MaxPowerKw is { } p) parts.Add(Tf("max. {0} kW", p.ToString("0", de)));
            if (r.SocAtStart is { } soc) parts.Add(Tf("SoC {0} %", soc.ToString("0", de)));
            parts.Add(Tf("{0} Messungen/s", r.SampleRateHz.ToString("0.0", de)));
            sub.Text = string.Join(" · ", parts);
            card.AddView(sub, TopMargin(4));

            var run = r;
            card.Clickable = true;
            card.Click += (_, _) =>
            {
                _spSelected = run;
                RenderSprints();
            };
            _spList.AddView(card, TopMargin(8));
        }
    }

    private void ConfirmDeleteSprint()
    {
        if (_spSelected is not { } run) return;
        new AlertDialog.Builder(this)
            .SetTitle(T("Lauf löschen?"))!
            .SetMessage($"{DateTimeText(run.StartUtc.ToLocalTime())} · {run.Summary()}")!
            .SetPositiveButton(T("Löschen"), (_, _) =>
            {
                Sprints.Delete(run.Id);
                _spSelected = null;
                RenderSprints();
            })!
            .SetNegativeButton(T("Abbrechen"), (_, _) => { })!
            .Show();
    }
}
