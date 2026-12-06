using Android.Content;
using Android.Graphics;
using Android.Views;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Balkendiagramm aller Zellspannungen.
/// - Skala automatisch um Min/Max, Y-Achse in Volt
/// - höchste Zelle rot, niedrigste orange, jeweils mit gestrichelter Linie und Beschriftung
/// - Modulgrenzen als dünne Linien, Modulnummern unter der X-Achse
/// - Antippen eines Balkens zeigt Zellnummer, Modul und Spannung
/// </summary>
public class CellBarView : View
{
    private double?[] _values = [];
    private int _cellsPerModule = 6;
    private int? _selected;

    private readonly float _d; // Density
    private readonly Paint _bar, _barMax, _barMin, _barSel, _grid, _module, _axisText, _moduleText,
                           _infoText, _lineMax, _lineMin, _labelMax, _labelMin, _labelBg;

    public CellBarView(Context context) : base(context)
    {
        _d = context.Resources!.DisplayMetrics!.Density;

        _bar     = Fill(UiTheme.Bar);
        _barMax  = Fill(UiTheme.MaxMark);
        _barMin  = Fill(UiTheme.MinMark);
        _barSel  = Fill(UiTheme.Primary);
        _grid    = new Paint { Color = UiTheme.Outline, StrokeWidth = 1 * _d, AntiAlias = true };
        _module  = new Paint { Color = UiTheme.WithAlpha(UiTheme.TextSecondary, 90), StrokeWidth = 1 * _d, AntiAlias = true };
        _module.SetPathEffect(new DashPathEffect([2 * _d, 3 * _d], 0));

        _axisText   = TextPaint(10, UiTheme.TextSecondary, Paint.Align.Right!);
        _moduleText = TextPaint(10, UiTheme.TextSecondary, Paint.Align.Center!);
        _infoText   = TextPaint(13, UiTheme.TextPrimary, Paint.Align.Left!);

        _lineMax = DashLine(UiTheme.MaxMark);
        _lineMin = DashLine(UiTheme.MinMark);
        _labelMax = TextPaint(11, UiTheme.MaxMark, Paint.Align.Center!, bold: true);
        _labelMin = TextPaint(11, UiTheme.MinMark, Paint.Align.Center!, bold: true);
        _labelBg = Fill(UiTheme.OverlayBg);
    }

    private static Paint Fill(Color c) => new() { Color = c, AntiAlias = true };

    private Paint DashLine(Color c)
    {
        var p = new Paint { Color = c, StrokeWidth = 1.2f * _d, AntiAlias = true };
        p.SetStyle(Paint.Style.Stroke);
        p.SetPathEffect(new DashPathEffect([5 * _d, 4 * _d], 0));
        return p;
    }

    private Paint TextPaint(float sp, Color c, Paint.Align align, bool bold = false)
    {
        var p = new Paint { Color = c, AntiAlias = true, TextSize = sp * _d, TextAlign = align };
        if (bold) p.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal));
        return p;
    }

    /// <summary>Optional: Platz → Zellindex (−1 = leer), wenn Module unterschiedlich viele Zellen haben (i-MiEV).</summary>
    public int[]? SlotToCell { get; set; }

    private int CellNo(int slot) => (SlotToCell is { } m && slot < m.Length && m[slot] >= 0 ? m[slot] : slot) + 1;

    public void SetValues(double?[] values, int cellsPerModule)
    {
        _values = values;
        _cellsPerModule = cellsPerModule;
        if (_selected is int s && (s >= values.Length || values[s] is null)) _selected = null;
        Invalidate();
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int width = MeasureSpec.GetSize(widthMeasureSpec);
        SetMeasuredDimension(width, (int)(280 * _d));
    }

    // Layout-Bereiche (in OnDraw und OnTouchEvent gleich berechnet)
    private float AxisW => 44 * _d;
    private float InfoH => 26 * _d;
    private float ModuleH => 18 * _d;
    private RectF ChartRect => new(AxisW, InfoH + 16 * _d, Width - 4 * _d, Height - ModuleH);

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || _values.Length == 0) return base.OnTouchEvent(e);
        if (e.Action == MotionEventActions.Down || e.Action == MotionEventActions.Move)
        {
            var r = ChartRect;
            int i = (int)((e.GetX() - r.Left) / (r.Width() / _values.Length));
            if (i >= 0 && i < _values.Length && _values[i].HasValue && i != _selected)
            {
                _selected = i;
                Invalidate();
            }
            Parent?.RequestDisallowInterceptTouchEvent(true); // ScrollView nicht scrollen lassen
            return true;
        }
        return base.OnTouchEvent(e);
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);

        var known = _values.Select((v, i) => (v, i)).Where(x => x.v.HasValue).ToArray();
        if (known.Length == 0)
        {
            _infoText.Color = UiTheme.TextSecondary;
            canvas.DrawText(T("Noch keine Zellspannungen – „Alles lesen“ antippen."), 4 * _d, Height / 2f, _infoText);
            return;
        }

        var maxE = known.MaxBy(x => x.v!.Value);
        var minE = known.MinBy(x => x.v!.Value);
        double vMax = maxE.v!.Value, vMin = minE.v!.Value;
        double range = Math.Max(vMax - vMin, 0.001);
        double pad = Math.Max(0.004, range * 0.25);
        double lo = vMin - pad, hi = vMax + pad;

        var r = ChartRect;
        float Y(double v) => r.Bottom - (float)((v - lo) / (hi - lo)) * r.Height();
        float w = r.Width() / _values.Length;

        // Info-Zeile oben: ausgewählte Zelle oder Hinweis
        string info;
        if (_selected is int s && _values[s] is double sv)
        {
            _infoText.Color = UiTheme.TextPrimary;
            info = Tf("Zelle {0} · Modul {1} · {2:F3} V  ({3:+0;-0;0} mV zur Min)", CellNo(s), s / _cellsPerModule + 1, sv, (sv - vMin) * 1000);
        }
        else
        {
            _infoText.Color = UiTheme.TextSecondary;
            info = T("Balken antippen für Details");
        }
        canvas.DrawText(info, 4 * _d, 16 * _d, _infoText);

        // Gitter + Y-Achse (5 Linien)
        for (int k = 0; k <= 4; k++)
        {
            double v = lo + (hi - lo) * k / 4.0;
            float y = Y(v);
            canvas.DrawLine(r.Left, y, r.Right, y, _grid);
            canvas.DrawText(v.ToString("F3"), r.Left - 6 * _d, y + 4 * _d, _axisText);
        }

        // Modulgrenzen + Modulnummern
        int modules = (int)Math.Ceiling(_values.Length / (double)_cellsPerModule);
        for (int m = 0; m < modules; m++)
        {
            float x0 = r.Left + m * _cellsPerModule * w;
            if (m > 0) canvas.DrawLine(x0, r.Top, x0, r.Bottom, _module);
            canvas.DrawText((m + 1).ToString(), x0 + _cellsPerModule * w / 2f, Height - 4 * _d, _moduleText);
        }

        // Balken
        float gap = Math.Min(1.5f * _d, w * 0.2f);
        float radius = Math.Min(2 * _d, w / 3f);
        for (int i = 0; i < _values.Length; i++)
        {
            if (_values[i] is not double v) continue;
            var paint = i == _selected ? _barSel
                      : i == maxE.i ? _barMax
                      : i == minE.i ? _barMin
                      : _bar;
            canvas.DrawRoundRect(r.Left + i * w + gap / 2, Y(v), r.Left + (i + 1) * w - gap / 2, r.Bottom,
                radius, radius, paint);
        }

        // Max/Min-Linien
        float yMax = Y(vMax), yMin = Y(vMin);
        canvas.DrawLine(r.Left, yMax, r.Right, yMax, _lineMax);
        canvas.DrawLine(r.Left, yMin, r.Right, yMin, _lineMin);

        // Beschriftungen an den markierten Balken
        DrawMarker(canvas, r, w, maxE.i, yMax, Tf("▲ Max Z{0} {1:F3}", CellNo(maxE.i), vMax), _labelMax, above: true);
        DrawMarker(canvas, r, w, minE.i, yMin, Tf("▼ Min Z{0} {1:F3}", CellNo(minE.i), vMin), _labelMin, above: false);
    }

    private void DrawMarker(Canvas canvas, RectF r, float w, int index, float y, string text, Paint paint, bool above)
    {
        float cx = r.Left + (index + 0.5f) * w;
        float half = paint.MeasureText(text) / 2 + 4 * _d;
        cx = Math.Clamp(cx, r.Left + half, r.Right - half);

        float ty = above ? y - 6 * _d : y + 16 * _d;
        ty = Math.Clamp(ty, r.Top - 4 * _d, r.Bottom - 4 * _d);
        canvas.DrawRoundRect(cx - half, ty - paint.TextSize, cx + half, ty + 4 * _d, 4 * _d, 4 * _d, _labelBg);
        canvas.DrawText(text, cx, ty, paint);
    }
}
