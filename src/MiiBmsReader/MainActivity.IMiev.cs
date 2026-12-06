using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// Mitsubishi i-MiEV / Citroën C-Zero / Peugeot iOn: Fahrzeugwahl, passives Lesen und Darstellung
/// von 88 Zellen in 12 Modulen (Module 6 und 12 mit nur 4 Zellen) und 66 Temperaturfühlern.
/// </summary>
public partial class MainActivity
{
    /// <summary>Temperaturen je Modul (ersetzt beim i-MiEV die 16 Kacheln des e-up!).</summary>
    private TextView _imievTemps = null!;
    /// <summary>Achsenbeschriftung unter dem Zelldiagramm (je nach Fahrzeug).</summary>
    private TextView _cellLegend = null!;

    private View BuildIMievTempView()
    {
        var card = UiTheme.Card(this);
        _imievTemps = UiTheme.Text(this, 12, UiTheme.TextPrimary);
        _imievTemps.Typeface = Typeface.Monospace;
        _imievTemps.SetTextIsSelectable(true);
        card.AddView(_imievTemps);
        card.Visibility = ViewStates.Gone;
        return card;
    }

    // ---------------------------------------------------------------- Lesen

    /// <summary>Ein Mithör-Durchgang (Pack-Werte, optional Zellen/Temperaturen) mit Statusmeldung.</summary>
    private async Task ReadIMievOnceAsync(bool cells, CancellationToken ct = default)
    {
        if (_elm is not { } elm) return;
        SetStatus(cells ? T("Höre CAN-Bus mit (Akku und Zellen) …") : T("Höre CAN-Bus mit …"));
        var r = await new IMievReader(elm).ReadAsync(_snapshot, cells, ct);
        RunOnUiThread(RenderSnapshot);
        SetStatus(Tf("Fertig · {0:HH:mm:ss} · {1}", DateTime.Now, IMievReader.Describe(r)));
    }

    // ---------------------------------------------------------------- Einstellungen

    private View BuildVehicleSettings()
    {
        var card = UiTheme.Card(this);
        var kinds = new[] { VehicleKind.VwEup, VehicleKind.IMiev };
        var sp = MakeSpinner(kinds.Select(VehicleLabel));
        sp.SetSelection(Math.Max(0, Array.IndexOf(kinds, AppSession.Vehicle)));
        var info = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        info.SetLineSpacing(0, 1.15f);
        info.SetPadding(0, Dp(6), 0, Dp(8));
        void RenderInfo() => info.Text = AppSession.IsIMiev
            ? T("Testmodus: Die App hört nur mit, was das Auto ohnehin auf dem CAN-Bus sendet (Strom, Spannung, SoC, " +
                "88 Zellspannungen, 66 Temperaturen), und schickt keine Anfragen ans Auto. Fahrten, Ladekurve, " +
                "0–100 und SOH sind in diesem Modus ausgeblendet.")
            : T("Abfrage per OBD (UDS) wie bisher, alle Funktionen verfügbar.");
        RenderInfo();
        sp.ItemSelected += (_, e) =>
        {
            if (kinds[e.Position] == AppSession.Vehicle) return;
            _ = SwitchVehicleAsync(kinds[e.Position]);
            RenderInfo();
        };
        card.AddView(LabeledRow(T("Fahrzeug"), sp));
        card.AddView(info);
        return card;
    }

    private static string VehicleLabel(VehicleKind k) => k switch
    {
        VehicleKind.IMiev => T("i-MiEV / C-Zero / iOn (Test)"),
        _ => T("e-up! / Mii / Citigo e iV"),
    };

    private async Task SwitchVehicleAsync(VehicleKind kind)
    {
        // Laufende Verbindung gehört zum alten Fahrzeug → zuerst trennen (noch mit den alten Regeln)
        if (_elm is not null) await DisconnectAsync();
        AppSession.Vehicle = kind;
        AppSession.SaveSettings(this);
        AppSession.ApplyVehicle();
        AppSession.ClearSnapshotValues();
        SohCapture.Apply(this); // Hintergrunddienste passend starten/stoppen
        ApplyExpertMode();      // Reiter ein-/ausblenden
        RenderSnapshot();
        SetStatus(Tf("Fahrzeug: {0}", VehicleLabel(kind)));
    }

    // ---------------------------------------------------------------- Darstellung

    /// <summary>
    /// Für die Balkenanzeige: 12 Module × 8 Plätze, bei Modul 6 und 12 bleiben die hinteren 4 leer.
    /// So stehen die Modulgrenzen richtig. <paramref name="slotToCell"/>: Platz → Zellindex (−1 = leer).
    /// </summary>
    private static double?[] IMievBarSlots(double?[] cells, out int[] slotToCell)
    {
        var slots = new double?[IMievCan.ModuleCount * 8];
        slotToCell = Enumerable.Repeat(-1, slots.Length).ToArray();
        for (int m = 0; m < IMievCan.ModuleCount; m++)
        {
            int first = IMievCan.FirstCellOfModule(m);
            for (int k = 0; k < IMievCan.CellsPerModule[m]; k++)
            {
                if (first + k >= cells.Length) continue;
                slots[m * 8 + k] = cells[first + k];
                slotToCell[m * 8 + k] = first + k;
            }
        }
        return slots;
    }

    /// <summary>Tabelle Modul × Zelle in Volt (8 Spalten), höchste Zelle rot, niedrigste orange.</summary>
    private static SpannableStringBuilder BuildIMievModuleTable(BmsSnapshot s, int maxIdx, int minIdx)
    {
        var sb = new SpannableStringBuilder();
        sb.Append(T("V      Z1    Z2    Z3    Z4    Z5    Z6    Z7    Z8") + "\n");
        for (int m = 0; m < IMievCan.ModuleCount; m++)
        {
            sb.Append($"M{m + 1,-3} ");
            int first = IMievCan.FirstCellOfModule(m);
            for (int k = 0; k < IMievCan.CellsPerModule[m]; k++)
            {
                int i = first + k;
                string txt = i < s.CellVoltages.Length && s.CellVoltages[i] is double v ? $"{v:F3} " : "  –   ";
                int start = sb.Length();
                sb.Append(txt);
                if (i == maxIdx || i == minIdx)
                {
                    var c = i == maxIdx ? UiTheme.MaxMark : UiTheme.MinMark;
                    sb.SetSpan(new ForegroundColorSpan(c), start, start + 5, SpanTypes.ExclusiveExclusive);
                    sb.SetSpan(new StyleSpan(TypefaceStyle.Bold), start, start + 5, SpanTypes.ExclusiveExclusive);
                }
            }
            if (m < IMievCan.ModuleCount - 1) sb.Append("\n");
        }
        return sb;
    }

    /// <summary>Temperaturen je Modul (°C), dazu Min/Max/Mittel über alle Fühler.</summary>
    private static string IMievTempText(BmsSnapshot s)
    {
        var known = s.CellTemps.Where(t => t.HasValue).Select(t => t!.Value).ToArray();
        if (known.Length == 0) return T("Noch keine Temperaturen – „Alles lesen“ oder „Live“ antippen.");
        var sb = new System.Text.StringBuilder();
        sb.Append(Tf("Min {0:0} °C · Max {1:0} °C · Mittel {2:0.0} °C ({3} von {4} Fühlern)",
            known.Min(), known.Max(), known.Average(), known.Length, IMievCan.TempSensorCount)).Append("\n\n");
        sb.Append(T("°C    T1  T2  T3  T4  T5  T6")).Append('\n');
        for (int m = 0, ti = 0; m < IMievCan.ModuleCount; ti += IMievCan.TempsPerModule[m], m++)
        {
            sb.Append($"M{m + 1,-3} ");
            for (int k = 0; k < IMievCan.TempsPerModule[m]; k++)
                sb.Append(ti + k < s.CellTemps.Length && s.CellTemps[ti + k] is double t ? $"{t,3:0} " : "  – ");
            if (m < IMievCan.ModuleCount - 1) sb.Append('\n');
        }
        return sb.ToString();
    }
}
