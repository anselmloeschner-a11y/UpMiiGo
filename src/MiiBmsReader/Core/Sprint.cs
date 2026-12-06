using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Core;

/// <summary>Ein Messpunkt eines Beschleunigungslaufs. T in Sekunden ab dem Losfahren.</summary>
public sealed record SprintSample(double T, double SpeedKmh, double? PowerKw);

/// <summary>Ein gespeicherter Beschleunigungslauf.</summary>
public sealed class SprintRun
{
    public string Id { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public List<SprintSample> Samples { get; set; } = [];
    public double? T30 { get; set; }
    public double? T50 { get; set; }
    public double? T100 { get; set; }
    public double MaxSpeedKmh { get; set; }
    public double? MaxPowerKw { get; set; }
    /// <summary>Messungen pro Sekunde (Geschwindigkeit).</summary>
    public double SampleRateHz { get; set; }
    public double? SocAtStart { get; set; }
    public double? AmbientC { get; set; }

    public static readonly int[] Targets = [30, 50, 100];

    public double? TimeTo(int kmh) => kmh switch { 30 => T30, 50 => T50, 100 => T100, _ => null };

    public string Summary()
    {
        var de = Loc.Culture;
        string F(double? t) => t is { } v ? v.ToString("0.0", de) + " s" : "–";
        return $"0–30: {F(T30)} · 0–50: {F(T50)} · 0–100: {F(T100)}";
    }
}

/// <summary>Auswertung: Zeitpunkte, an denen eine Geschwindigkeit erreicht wurde (linear interpoliert).</summary>
public static class SprintAnalysis
{
    public static double? CrossingTime(IReadOnlyList<SprintSample> s, double targetKmh)
    {
        for (int i = 1; i < s.Count; i++)
        {
            if (s[i].SpeedKmh < targetKmh) continue;
            var a = s[i - 1];
            var b = s[i];
            if (a.SpeedKmh >= targetKmh) return a.T;
            double f = (targetKmh - a.SpeedKmh) / (b.SpeedKmh - a.SpeedKmh);
            return a.T + f * (b.T - a.T);
        }
        return null;
    }

    public static void Evaluate(SprintRun run)
    {
        var s = run.Samples;
        run.T30 = CrossingTime(s, 30);
        run.T50 = CrossingTime(s, 50);
        run.T100 = CrossingTime(s, 100);
        run.MaxSpeedKmh = s.Count > 0 ? s.Max(x => x.SpeedKmh) : 0;
        run.MaxPowerKw = s.Where(x => x.PowerKw is not null).Select(x => x.PowerKw!.Value).DefaultIfEmpty().Max() is var p && p > 0 ? p : null;
        var moving = s.Where(x => x.T > 0).ToList();
        run.SampleRateHz = moving.Count >= 2 ? (moving.Count - 1) / (moving[^1].T - moving[0].T) : 0;
    }
}

/// <summary>
/// Erkennt Beschleunigungsläufe selbstständig:
/// Stillstand (&lt; 5 km/h, mindestens ein Messpunkt mit 0 km/h) → Geschwindigkeit steigt über 5 km/h → Lauf.
/// Der Lauf endet, wenn die Geschwindigkeit wieder sinkt oder 2 s lang nicht mehr steigt.
/// Gespeichert wird er nur, wenn 30 km/h zügig (≤ <see cref="MaxT30"/> s) erreicht wurden –
/// normales Anfahren an der Ampel zählt also nicht.
/// </summary>
public sealed class SprintDetector
{
    public enum Phase { WaitingForStop, Ready, Running }

    public const double ReadyBelowKmh = 5;
    public const double MaxT30 = 5.0;
    public const double StallSeconds = 2.0;
    public const double DropKmh = 3;
    public const double MaxGapSeconds = 1.5;
    public const double MaxRunSeconds = 40;

    private readonly List<(double T, double V, double? P)> _pre = []; // Stillstandsphase (absolute Zeit)
    private readonly List<(double T, double V, double? P)> _run = [];
    private double _maxV, _tMax;

    public Phase State { get; private set; } = Phase.WaitingForStop;
    public double? T0 { get; private set; }
    public DateTime StartUtc { get; private set; }

    /// <summary>Wird bei einem gültigen Lauf ausgelöst.</summary>
    public event Action<SprintRun>? RunCompleted;
    /// <summary>Wird bei einem verworfenen Lauf ausgelöst (Grund).</summary>
    public event Action<string>? RunDiscarded;

    /// <summary>Laufende Messpunkte des aktuellen Laufs (T relativ zu T0), für die Live-Anzeige.</summary>
    public IReadOnlyList<SprintSample> CurrentSamples =>
        T0 is { } t0 ? _run.Select(x => new SprintSample(x.T - t0, x.V, x.P)).ToList() : [];

    /// <param name="t">Monotone Zeit in Sekunden.</param>
    public void Feed(double t, double speedKmh, double? powerKw, DateTime utcNow)
    {
        switch (State)
        {
            case Phase.WaitingForStop:
                if (speedKmh < ReadyBelowKmh)
                {
                    State = Phase.Ready;
                    _pre.Clear();
                    _pre.Add((t, speedKmh, powerKw));
                }
                break;

            case Phase.Ready:
                if (speedKmh < ReadyBelowKmh)
                {
                    _pre.Add((t, speedKmh, powerKw));
                    // nur die letzten 5 s behalten
                    _pre.RemoveAll(x => x.T < t - 5);
                    break;
                }
                StartRun(t, speedKmh, powerKw, utcNow);
                break;

            case Phase.Running:
                if (_run.Count > 0 && t - _run[^1].T > MaxGapSeconds)
                {
                    Discard(T("Messlücke (Adapter zu langsam?)"));
                    return;
                }
                _run.Add((t, speedKmh, powerKw));
                if (speedKmh > _maxV) { _maxV = speedKmh; _tMax = t; }

                double rel = t - T0!.Value;
                if (_maxV < 30 && rel > MaxT30 + 1)
                {
                    Discard(T("Kein Sprint (30 km/h nicht zügig erreicht)"));
                    return;
                }
                if (speedKmh <= _maxV - DropKmh || t - _tMax >= StallSeconds || rel > MaxRunSeconds)
                    Finish();
                break;
        }
    }

    private void StartRun(double t, double v, double? p, DateTime utcNow)
    {
        // Ohne echten Stillstand (0 km/h) ist es kein 0-x-Lauf
        int zero = _pre.FindLastIndex(x => x.V <= 0.5);
        if (zero < 0)
        {
            State = Phase.WaitingForStop;
            RunDiscarded?.Invoke(T("Kein Stillstand vor dem Anfahren"));
            return;
        }

        var moving = _pre.Skip(zero + 1).Append((T: t, V: v, P: p)).ToList();
        var z = _pre[zero];
        // Losfahrzeitpunkt: aus den ersten beiden Punkten in Bewegung auf 0 km/h zurückrechnen
        double t0;
        if (moving.Count >= 2 && moving[1].V > moving[0].V)
        {
            double slope = (moving[1].V - moving[0].V) / (moving[1].T - moving[0].T);
            t0 = moving[0].T - moving[0].V / slope;
        }
        else
        {
            t0 = (z.T + moving[0].T) / 2;
        }
        t0 = Math.Clamp(t0, z.T, moving[0].T);

        T0 = t0;
        StartUtc = utcNow - TimeSpan.FromSeconds(t - t0);
        _run.Clear();
        _run.Add((t0, 0, z.P));
        _run.AddRange(moving.Where(m => m.T > t0));
        _maxV = _run.Max(x => x.V);
        _tMax = _run.First(x => x.V == _maxV).T;
        State = Phase.Running;
    }

    private void Finish()
    {
        var t0 = T0!.Value;
        var run = new SprintRun
        {
            Id = StartUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture),
            StartUtc = StartUtc,
            Samples = _run.Select(x => new SprintSample(Math.Round(x.T - t0, 3), x.V, x.P)).ToList(),
        };
        SprintAnalysis.Evaluate(run);
        Reset();
        if (run.T30 is null || run.T30 > MaxT30)
        {
            RunDiscarded?.Invoke(T("Kein Sprint (30 km/h nicht zügig erreicht)"));
            return;
        }
        RunCompleted?.Invoke(run);
    }

    private void Discard(string reason)
    {
        Reset();
        RunDiscarded?.Invoke(reason);
    }

    private void Reset()
    {
        State = Phase.WaitingForStop;
        T0 = null;
        _run.Clear();
        _pre.Clear();
    }
}

/// <summary>
/// Gemeinsamer Zustand der Beschleunigungsmessung, damit Fahrtaufzeichnung und SOH-Prüfung
/// Rücksicht nehmen können: Solange die Messung bereit ist, werden keine Zellen gelesen und keine
/// SOH-Punkte erfasst. Während eines Laufs übernimmt die Aufzeichnung Geschwindigkeit und Leistung
/// aus der Messschleife, statt selbst zu lesen.
/// </summary>
public static class SprintLink
{
    private static volatile bool _armed, _running;
    private static readonly object Gate = new();
    private static (double SpeedKmh, double? PowerKw, DateTime Utc)? _last;

    public static bool Armed { get => _armed; set => _armed = value; }
    public static bool Running { get => _running; set => _running = value; }

    public static (double SpeedKmh, double? PowerKw, DateTime Utc)? Last
    {
        get { lock (Gate) return _last; }
        set { lock (Gate) _last = value; }
    }

    public static void Reset()
    {
        _armed = false;
        _running = false;
        Last = null;
    }
}

/// <summary>
/// Schnelle Messschleife: liest nur aus der Motorelektronik (kein Steuergerätewechsel),
/// Geschwindigkeit bei jedem Durchlauf, Leistung bei jedem zweiten.
/// </summary>
public static class SprintSampler
{
    public static async Task RunAsync(Elm327Client elm, SprintDetector detector,
        Action<double, double?, double>? onSample, CancellationToken ct)
    {
        var mot = MiiBmsDids.MotorElectronics;
        var sw = Stopwatch.StartNew();
        SprintLink.Armed = true;
        try
        {
            await LoopAsync(elm, detector, onSample, mot, sw, ct);
        }
        finally
        {
            SprintLink.Reset();
        }
    }

    private static async Task LoopAsync(Elm327Client elm, SprintDetector detector,
        Action<double, double?, double>? onSample, EcuAddress mot, Stopwatch sw, CancellationToken ct)
    {
        double? power = null;
        long n = 0;
        double lastT = 0;
        while (!ct.IsCancellationRequested)
        {
            double tReq = sw.Elapsed.TotalSeconds;
            double? speed;
            try
            {
                speed = DriveDecoder.Speed(await elm.ReadDidAsync(mot, DriveDids.Speed, ct));
            }
            catch (Exception ex) when (ex is ObdException or TimeoutException)
            {
                await Task.Delay(200, ct);
                continue;
            }
            // Messzeitpunkt: Mitte zwischen Anfrage und Antwort
            double t = (tReq + sw.Elapsed.TotalSeconds) / 2;

            if (n++ % 2 == 1)
            {
                try { power = DriveDecoder.MotorPower(await elm.ReadDidAsync(mot, DriveDids.MotorPower, ct)); }
                catch (Exception ex) when (ex is ObdException or TimeoutException) { power = null; }
            }

            if (speed is { } v)
            {
                double rate = t > lastT ? 1.0 / (t - lastT) : 0;
                lastT = t;
                detector.Feed(t, v, power, DateTime.UtcNow);
                SprintLink.Last = (v, power, DateTime.UtcNow);
                SprintLink.Running = detector.State == SprintDetector.Phase.Running;
                onSample?.Invoke(v, power, rate);
            }
        }
    }
}

[JsonSerializable(typeof(SprintRun))]
[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class SprintJsonContext : JsonSerializerContext;

/// <summary>Speichert Beschleunigungsläufe als JSON-Dateien.</summary>
public sealed class SprintStore(string dir)
{
    public List<SprintRun> List()
    {
        if (!Directory.Exists(dir)) return [];
        var list = new List<SprintRun>();
        foreach (var f in Directory.GetFiles(dir, "*.json"))
        {
            try
            {
                var r = JsonSerializer.Deserialize(File.ReadAllText(f), SprintJsonContext.Default.SprintRun);
                if (r is not null) list.Add(r);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
        return list.OrderByDescending(r => r.StartUtc).ToList();
    }

    public void Save(SprintRun run)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, run.Id + ".json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(run, SprintJsonContext.Default.SprintRun));
        File.Move(tmp, path, overwrite: true);
    }

    public void Delete(string id)
    {
        var path = Path.Combine(dir, id + ".json");
        if (File.Exists(path)) File.Delete(path);
    }
}
