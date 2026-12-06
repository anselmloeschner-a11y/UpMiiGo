using Android.Content;
using Android.Graphics;
using Android.Views;

namespace MiiBmsReader.Platform;

/// <summary>
/// Kachel für einen Messwert: Bezeichnung oben, großer Wert mit Einheit,
/// optional eine kleine Zusatzzeile darunter.
/// </summary>
public class TileView : LinearLayout
{
    private readonly TextView _label;
    private readonly TextView _value;
    private readonly TextView _unit;
    private readonly TextView _sub;

    public TileView(Context context, string label, string unit, float valueSp = 26) : base(context)
    {
        Orientation = Orientation.Vertical;
        Background = UiTheme.Rounded(context, UiTheme.Surface, 14, UiTheme.Outline);
        int p = UiTheme.Dp(context, 14);
        SetPadding(p, UiTheme.Dp(context, 12), p, UiTheme.Dp(context, 12));

        _label = UiTheme.Text(context, 13, UiTheme.TextSecondary);
        _label.Text = label;
        AddView(_label);

        var row = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.Bottom);
        _value = UiTheme.Text(context, valueSp, UiTheme.TextPrimary, bold: true);
        _value.Text = "–";
        _value.SetSingleLine(true);
        _unit = UiTheme.Text(context, 14, UiTheme.TextSecondary);
        _unit.Text = unit;
        _unit.SetPadding(UiTheme.Dp(context, 4), 0, 0, UiTheme.Dp(context, 4));
        row.AddView(_value);
        row.AddView(_unit);
        AddView(row);

        _sub = UiTheme.Text(context, 12, UiTheme.TextSecondary);
        _sub.Visibility = ViewStates.Gone;
        AddView(_sub);
    }

    /// <summary>Setzt den Wert. <c>null</c> zeigt einen Strich.</summary>
    public void SetValue(string? value, string? sub = null, Color? valueColor = null)
    {
        _value.Text = value ?? "–";
        _value.SetTextColor(valueColor ?? UiTheme.TextPrimary);
        _unit.Visibility = value is null ? ViewStates.Invisible : ViewStates.Visible;
        _sub.Text = sub ?? "";
        _sub.Visibility = string.IsNullOrEmpty(sub) ? ViewStates.Gone : ViewStates.Visible;
    }

    /// <summary>Farbiger Rand, z. B. um Min/Max-Kacheln hervorzuheben.</summary>
    public void SetAccent(Color color)
    {
        Background = UiTheme.Rounded(Context!, UiTheme.Surface, 14, color);
        _label.SetTextColor(color);
    }
}
