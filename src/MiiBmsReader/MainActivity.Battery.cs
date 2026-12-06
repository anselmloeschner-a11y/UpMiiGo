using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>Einstellung „Akku-Variante“: automatisch erkannt (BMS-Kapazität oder FIN-Modelljahr) oder von Hand.</summary>
public partial class MainActivity
{
    private TextView? _batteryInfo;
    private bool _batteryHooked;

    private View BuildBatterySetting()
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var title = UiTheme.Text(this, 15, UiTheme.TextPrimary, bold: true);
        title.Text = T("Akku-Variante");
        box.AddView(title);

        string[] keys = ["", BatteryVariants.Gen2.Key, BatteryVariants.Gen1.Key];
        var spinner = MakeSpinner([T("Automatisch erkennen"), T("36,8 kWh (ab Modelljahr 2020)"), T("18,7 kWh (e-up! 2013–2019)")]);
        spinner.SetSelection(Math.Max(0, Array.IndexOf(keys, BatterySetting.Manual(this) ?? "")));
        spinner.ItemSelected += (_, e) =>
        {
            var key = keys[e.Position];
            if ((BatterySetting.Manual(this) ?? "") == key) return;
            BatterySetting.SetManual(this, key.Length == 0 ? null : key);
            RenderBatterySetting();
        };
        box.AddView(spinner, TopMargin(4));

        _batteryInfo = UiTheme.Text(this, 12, UiTheme.TextSecondary);
        _batteryInfo.SetLineSpacing(0, 1.15f);
        _batteryInfo.SetPadding(0, Dp(4), 0, 0);
        box.AddView(_batteryInfo);

        if (!_batteryHooked)
        {
            _batteryHooked = true;
            BatterySetting.Changed += () => RunOnUiThread(() =>
            {
                RenderBatterySetting();
                if (_currentPage == Page.Soh) { RenderSoh(); RenderCompare(); }
            });
        }
        RenderBatterySetting();
        return box;
    }

    private void RenderBatterySetting()
    {
        if (_batteryInfo is null) return;
        var cur = BatteryVariants.Current;
        var (det, by) = BatterySetting.Detected(this);
        string source = BatterySetting.Manual(this) is not null ? T("von Hand gewählt")
            : by == "bms" ? T("erkannt an der Kapazität, die das Batteriesteuergerät meldet")
            : by == "vin" || SohShareClient.VinModelYear(this) is not null ? T("erkannt am Modelljahr aus der FIN")
            : T("noch nicht erkannt, Standard. Wird beim nächsten Verbinden mit dem Auto geprüft");
        var text = Tf("Aktiv: {0} ({1} Ah neu) · {2}.", cur.Label, cur.NominalAh.ToString("0", De), source);
        if (BatterySetting.Manual(this) is not null && BatteryVariants.ByKey(det) is { } d && d != cur)
            text += "\n" + Tf("Achtung: Erkannt wurde {0}.", d.Label);
        if (cur == BatteryVariants.Gen1)
            text += "\n" + T("Bei 18,7 kWh sind SOH, Kapazität und Vergleich angepasst. Die Einzelzellanzeige zeigt noch das Raster " +
                             "für 84 Zellen (18,7 kWh hat 102 Zellen) und ist dort nur eingeschränkt aussagekräftig.");
        _batteryInfo.Text = text;
    }
}
