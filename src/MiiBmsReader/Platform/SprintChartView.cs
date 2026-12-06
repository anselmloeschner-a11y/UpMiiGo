using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.Views;
using MiiBmsReader.Core;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Diagramm eines Beschleunigungslaufs: X = Zeit (s), Y links = Geschwindigkeit (km/h),
/// Y rechts = Motorleistung (kW). Markiert 30/50/100 km/h mit der jeweils erreichten Zeit.
/// </summary>
public class SprintChartView : View
{
    private static CultureInfo De => MiiBmsReader.Core.Loc.Culture;

    private IReadOnlyList<SprintSample> _s = [];
    private (int Kmh, double? T)[] _marks = [];
    private readonly float _d;
    private readonly Paint _speed, _power, _grid, _target, _markLine, _axisL, _axisR, _axisX, _markText, _empty;

    public SprintChartView(Context ctx) : base(ctx)
    {
        _d = ctx.Resources!.DisplayMetrics!.Density;
        _speed = Stroke(UiTheme.Primary, 2.5f);
        _power = Stroke(UiTheme.MinMark, 1.8f);
        _grid = Stroke(UiTheme.Outline, 1f);
        _target = Stroke(UiTheme.TextSecondary, 1f);
        _target.SetPathEffect(new DashPathEffect([6 * _d, 4 * _d], 0));
        _markLine = Stroke(UiTheme.Good, 1.2f);
        _axisL = Text(10, UiTheme.Primary, Paint.Align.Right!);
        _axisR = Text(10, UiTheme.MinMark, Paint.Align.Left!);
        _axisX = Text(10, UiTheme.TextSecondary, Paint.Align.Center!);
        _markText = Text(11, UiTheme.Good, Paint.Align.Left!);
        _markText.FakeBoldText = true;
        _empty = Text(13, UiTheme.TextSecondary, Paint.Align.Center!);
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

    public void SetRun(IReadOnlyList<SprintSample> samples, double? t30 = null, double? t50 = null, double? t100 = null)
    {
        _s = samples;
        _marks = [(30, t30), (50, t50), (100, t100)];
        Invalidate();
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec) =>
        SetMeasuredDimension(MeasureSpec.GetSize(widthMeasureSpec), (int)(260 * _d));

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var plot = new RectF(40 * _d, 12 * _d, Width - 40 * _d, Height - 22 * _d);
        if (_s.Count < 2)
        {
            canvas.DrawText(T("Noch keine Messung"), Width / 2f, Height / 2f, _empty);
            return;
        }

        double tMax = Math.Max(5, Math.Ceiling(_s[^1].T));
        double vMax = Math.Max(60, Math.Ceiling(_s.Max(x => x.SpeedKmh) / 20) * 20);
        double pMax = Math.Max(20, Math.Ceiling(_s.Where(x => x.PowerKw is not null).Select(x => x.PowerKw!.Value).DefaultIfEmpty(0).Max() / 10) * 10);

        float X(double t) => plot.Left + (float)(t / tMax) * plot.Width();
        float YV(double v) => plot.Bottom - (float)(v / vMax) * plot.Height();
        float YP(double p) => plot.Bottom - (float)(Math.Max(0, p) / pMax) * plot.Height();

        // Raster + Achsen
        for (int i = 0; i <= 4; i++)
        {
            float y = plot.Bottom - i / 4f * plot.Height();
            canvas.DrawLine(plot.Left, y, plot.Right, y, _grid);
            canvas.DrawText((vMax * i / 4).ToString("0", De), plot.Left - 4 * _d, y + 4 * _d, _axisL);
            canvas.DrawText((pMax * i / 4).ToString("0", De), plot.Right + 4 * _d, y + 4 * _d, _axisR);
        }
        int step = tMax <= 10 ? 1 : tMax <= 20 ? 2 : 5;
        for (int t = 0; t <= tMax; t += step)
            canvas.DrawText($"{t} s", X(t), plot.Bottom + 15 * _d, _axisX);
        canvas.DrawText("km/h", plot.Left - 4 * _d, plot.Top - 2 * _d + 10 * _d, _axisL);
        canvas.DrawText("kW", plot.Right + 4 * _d, plot.Top - 2 * _d + 10 * _d, _axisR);

        // Zielgeschwindigkeiten + erreichte Zeiten
        foreach (var (kmh, t) in _marks)
        {
            if (kmh > vMax) continue;
            float y = YV(kmh);
            canvas.DrawLine(plot.Left, y, plot.Right, y, _target);
            if (t is { } tt)
            {
                float x = X(tt);
                canvas.DrawLine(x, y, x, plot.Bottom, _markLine);
                canvas.DrawCircle(x, y, 3.5f * _d, _markText);
                canvas.DrawText($"0–{kmh}: {tt.ToString("0.0", De)} s", x + 5 * _d, y - 4 * _d, _markText);
            }
        }

        // Leistung (hinten), Geschwindigkeit (vorne)
        var pp = new Android.Graphics.Path();
        bool started = false;
        foreach (var s in _s)
        {
            if (s.PowerKw is not { } p) continue;
            if (!started) { pp.MoveTo(X(s.T), YP(p)); started = true; }
            else pp.LineTo(X(s.T), YP(p));
        }
        if (started) canvas.DrawPath(pp, _power);

        var vp = new Android.Graphics.Path();
        vp.MoveTo(X(_s[0].T), YV(_s[0].SpeedKmh));
        foreach (var s in _s.Skip(1)) vp.LineTo(X(s.T), YV(s.SpeedKmh));
        canvas.DrawPath(vp, _speed);
    }
}
