using Android.Content;
using Android.Graphics;
using Android.Views;
using MiiBmsReader.Core;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Liniendiagramm für Aufzeichnungen: bis zu zwei Parameter (linke/rechte Y-Achse),
/// X-Achse wahlweise Zeit (min) oder Strecke (km). Antippen/Ziehen zeigt die Werte an der Stelle.
/// </summary>
public class LineChartView : View
{
    public enum XAxis { Time, Distance }

    private IReadOnlyList<RecordSample> _samples = [];
    private double[] _x = [];
    private RecordChannel? _a, _b;
    private XAxis _xMode = XAxis.Time;
    private float? _touchX;

    private readonly float _d;
    private readonly Paint _lineA, _lineB, _grid, _axisA, _axisB, _axisX, _info, _cursor, _infoBg, _dotA, _dotB;

    public LineChartView(Context ctx) : base(ctx)
    {
        _d = ctx.Resources!.DisplayMetrics!.Density;
        _lineA = Stroke(UiTheme.Primary, 2f);
        _lineB = Stroke(UiTheme.MinMark, 2f);
        _grid = Stroke(UiTheme.Outline, 1f);
        _cursor = Stroke(UiTheme.TextSecondary, 1f);
        _axisA = Text(10, UiTheme.Primary, Paint.Align.Right!);
        _axisB = Text(10, UiTheme.MinMark, Paint.Align.Left!);
        _axisX = Text(10, UiTheme.TextSecondary, Paint.Align.Center!);
        _info = Text(12, UiTheme.TextPrimary, Paint.Align.Left!);
        _infoBg = new Paint { Color = UiTheme.OverlayBg, AntiAlias = true };
        _dotA = new Paint { Color = UiTheme.Primary, AntiAlias = true };
        _dotB = new Paint { Color = UiTheme.MinMark, AntiAlias = true };
    }

    private Paint Stroke(Color c, float w)
    {
        var p = new Paint { Color = c, StrokeWidth = w * _d, AntiAlias = true };
        p.SetStyle(Paint.Style.Stroke);
        p.StrokeJoin = Paint.Join.Round;
        return p;
    }

    private Paint Text(float sp, Color c, Paint.Align align) =>
        new() { Color = c, TextSize = sp * _d, AntiAlias = true, TextAlign = align };

    public void SetData(IReadOnlyList<RecordSample> samples, RecordChannel? a, RecordChannel? b, XAxis xMode)
    {
        _samples = samples;
        _a = a;
        _b = b;
        _xMode = xMode;
        if (xMode == XAxis.Distance)
            _x = RecordingSeries.CumulativeDistanceKm(samples);
        else
        {
            var t0 = samples.Count > 0 ? samples[0].TimeUtc : DateTime.MinValue;
            _x = samples.Select(s => (s.TimeUtc - t0).TotalMinutes).ToArray();
        }
        _touchX = null;
        Invalidate();
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec) =>
        SetMeasuredDimension(MeasureSpec.GetSize(widthMeasureSpec), (int)(300 * _d));

    private RectF Plot => new(48 * _d, 34 * _d, Width - (_b is null ? 10 : 48) * _d, Height - 22 * _d);

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        if (e.Action is MotionEventActions.Down or MotionEventActions.Move)
        {
            _touchX = e.GetX();
            Parent?.RequestDisallowInterceptTouchEvent(true);
            Invalidate();
            return true;
        }
        return base.OnTouchEvent(e);
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var r = Plot;
        if (_samples.Count < 2 || _a is null)
        {
            _info.Color = UiTheme.TextSecondary;
            canvas.DrawText(T("Zu wenige Messpunkte für ein Diagramm."), 8 * _d, Height / 2f, _info);
            return;
        }

        double xMin = _x[0], xMax = Math.Max(_x[^1], xMin + 1e-6);
        float X(double v) => r.Left + (float)((v - xMin) / (xMax - xMin)) * r.Width();

        // X-Achse
        string xUnit = _xMode == XAxis.Time ? "min" : "km";
        for (int k = 0; k <= 4; k++)
        {
            double v = xMin + (xMax - xMin) * k / 4;
            float x = X(v);
            canvas.DrawLine(x, r.Top, x, r.Bottom, _grid);
            canvas.DrawText(FormatX(v) + (k == 4 ? " " + xUnit : ""), Math.Min(x, Width - 20 * _d), Height - 6 * _d, _axisX);
        }

        var rangeA = Range(_a);
        DrawAxis(canvas, r, rangeA, _a, _axisA, left: true);
        if (_b is not null)
        {
            var rangeB = Range(_b);
            DrawAxis(canvas, r, rangeB, _b, _axisB, left: false);
            DrawSeries(canvas, r, X, _b, rangeB, _lineB);
        }
        DrawSeries(canvas, r, X, _a, rangeA, _lineA);

        // Hinweis bei lückenhaften Daten (z. B. Adapter während der Fahrt nicht verbunden)
        int na = _samples.Count(s => s[_a.Key].HasValue);
        if (na * 2 < _samples.Count)
        {
            _info.Color = UiTheme.TextSecondary;
            var hint = na == 0 ? Tf("{0}: keine Werte in dieser Fahrt", _a.Name)
                               : Tf("{0}: nur {1} von {2} Messpunkten mit Wert", _a.Name, na, _samples.Count);
            canvas.DrawText(hint, r.Left + 6 * _d, r.Bottom - 6 * _d, _info);
        }

        // Legende / Wert an der berührten Stelle
        if (_touchX is float tx)
        {
            double xv = xMin + (Math.Clamp(tx, r.Left, r.Right) - r.Left) / r.Width() * (xMax - xMin);
            int idx = Nearest(xv);
            float cx = X(_x[idx]);
            canvas.DrawLine(cx, r.Top, cx, r.Bottom, _cursor);
            var s = _samples[idx];
            var text = $"{FormatX(_x[idx])} {xUnit}:  {Val(_a, s)}" + (_b is null ? "" : $"  ·  {Val(_b, s)}");
            DrawInfo(canvas, text);
            if (s[_a.Key] is double va) canvas.DrawCircle(cx, YPos(r, va, rangeA), 4 * _d, _dotA);
            if (_b is not null && s[_b.Key] is double vb) canvas.DrawCircle(cx, YPos(r, vb, Range(_b)), 4 * _d, _dotB);
        }
        else
        {
            DrawInfo(canvas, _b is null ? _a.Display : $"{_a.Display}   ·   {_b.Display}", legend: true);
        }
    }

    private void DrawInfo(Canvas canvas, string text, bool legend = false)
    {
        float w = _info.MeasureText(text) + 12 * _d;
        canvas.DrawRoundRect(4 * _d, 4 * _d, 4 * _d + w, 26 * _d, 6 * _d, 6 * _d, _infoBg);
        _info.Color = legend ? UiTheme.TextSecondary : UiTheme.TextPrimary;
        canvas.DrawText(text, 10 * _d, 20 * _d, _info);
    }

    private static string Val(RecordChannel c, RecordSample s) =>
        s[c.Key] is double v ? $"{v.ToString("F" + Math.Min(c.Decimals, 2))} {c.Unit}" : "–";

    private string FormatX(double v) => _xMode == XAxis.Time
        ? (v >= 100 ? v.ToString("F0") : v.ToString("F1"))
        : (v >= 100 ? v.ToString("F0") : v.ToString("F2"));

    private int Nearest(double xv)
    {
        int idx = Array.BinarySearch(_x, xv);
        if (idx >= 0) return idx;
        idx = ~idx;
        if (idx <= 0) return 0;
        if (idx >= _x.Length) return _x.Length - 1;
        return xv - _x[idx - 1] < _x[idx] - xv ? idx - 1 : idx;
    }

    private (double Lo, double Hi) Range(RecordChannel c)
    {
        var vals = _samples.Select(s => s[c.Key]).Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        if (vals.Length == 0) return (0, 1);
        double lo = vals.Min(), hi = vals.Max();
        if (hi - lo < 1e-9) { lo -= 1; hi += 1; }
        double pad = (hi - lo) * 0.05;
        return (lo - pad, hi + pad);
    }

    private static float YPos(RectF r, double v, (double Lo, double Hi) range) =>
        r.Bottom - (float)((v - range.Lo) / (range.Hi - range.Lo)) * r.Height();

    private void DrawAxis(Canvas canvas, RectF r, (double Lo, double Hi) range, RecordChannel c, Paint p, bool left)
    {
        int dec = (range.Hi - range.Lo) switch { < 0.1 => 3, < 2 => 2, < 20 => 1, _ => 0 };
        for (int k = 0; k <= 4; k++)
        {
            double v = range.Lo + (range.Hi - range.Lo) * k / 4;
            float y = YPos(r, v, range);
            if (left) canvas.DrawLine(r.Left, y, r.Right, y, _grid);
            canvas.DrawText(v.ToString("F" + dec), left ? r.Left - 4 * _d : r.Right + 4 * _d, y + 4 * _d, p);
        }
    }

    private void DrawSeries(Canvas canvas, RectF r, Func<double, float> X, RecordChannel c, (double Lo, double Hi) range, Paint p)
    {
        using var path = new Android.Graphics.Path();
        using var dot = new Paint { Color = p.Color, AntiAlias = true };
        bool pen = false;
        for (int i = 0; i < _samples.Count; i++)
        {
            if (_samples[i][c.Key] is not double v) { pen = false; continue; } // Lücke
            float x = X(_x[i]), y = YPos(r, v, range);
            if (!pen) { path.MoveTo(x, y); pen = true; }
            else path.LineTo(x, y);
            // Einzelne Werte zwischen Lücken als Punkt zeichnen, sonst wären sie unsichtbar
            bool prev = i > 0 && _samples[i - 1][c.Key].HasValue;
            bool next = i + 1 < _samples.Count && _samples[i + 1][c.Key].HasValue;
            if (!prev && !next) canvas.DrawCircle(x, y, 2.5f * _d, dot);
        }
        canvas.DrawPath(path, p);
    }
}
