namespace MiiBmsReader.Core;

/// <summary>
/// Erkennt den Beginn einer Fahrt aus der Geschwindigkeit des Motorsteuergeräts:
/// <see cref="StartChecks"/> Prüfungen in Folge mit mindestens <see cref="StartSpeedKmh"/>.
/// Keine Antwort (Steuergerät schläft) oder langsamer → Zähler zurück.
/// </summary>
public sealed class TripStartDetector
{
    public const double StartSpeedKmh = 5;
    public const int StartChecks = 2;
    /// <summary>Abstand der Prüfungen bei verbundener App.</summary>
    public const int CheckSeconds = 5;

    public int Hits { get; private set; }

    /// <summary>True, sobald eine Fahrt erkannt ist (danach <see cref="Reset"/>).</summary>
    public bool Feed(double? speedKmh)
    {
        Hits = speedKmh is { } v && v >= StartSpeedKmh ? Hits + 1 : 0;
        return Hits >= StartChecks;
    }

    public void Reset() => Hits = 0;
}

/// <summary>
/// Erkennt das Ende einer Fahrt, damit eine Aufzeichnung nicht endlos weiterläuft
/// (z. B. Auto abgeschlossen, Adapter steckt noch und bleibt verbunden).
///
/// Ende, wenn <see cref="SilentMinutes"/> lang nichts mehr auf ein benutztes Auto hindeutet:
/// keine Antwort vom Motorsteuergerät, keine Bewegung (Fahrzeug oder GPS ≥ 3 km/h) und kein nennenswerter
/// Batteriestrom (|I| unter 1 A, d. h. weder Laden noch Verbraucher wie Heizung). Typisch: Auto abgeschlossen
/// und eingeschlafen, oder Adapter getrennt und man steht.
/// Nur mit <see cref="EndWhenStanding"/> (automatisch gestartete Fahrten) zusätzlich nach
/// <see cref="StandingMinutes"/> ohne Bewegung, auch wenn das Auto noch wach ist oder lädt
/// (einen Ladevorgang zeichnet die Ladeerkennung getrennt auf).
/// </summary>
public sealed class TripEndDetector
{
    public const double SilentMinutes = 3;
    public const double StandingMinutes = 10;
    public const double MovingKmh = 3;
    public const double IdleCurrentA = 1;

    public bool EndWhenStanding { get; init; }

    private DateTime? _lastAlive;    // Auto antwortet / bewegt sich / Strom fließt
    private DateTime? _lastMoving;   // Bewegung oder Laden

    /// <summary>"silent" oder "standing", sobald <see cref="Feed"/> true geliefert hat.</summary>
    public string? Reason { get; private set; }

    public bool Feed(DateTime utc, double? speedKmh, double? gpsSpeedKmh, double? packCurrentA)
    {
        _lastAlive ??= utc;
        _lastMoving ??= utc;
        bool moving = speedKmh >= MovingKmh || gpsSpeedKmh >= MovingKmh;
        if (moving) _lastMoving = utc;
        if (moving || speedKmh is not null || (packCurrentA is { } a && Math.Abs(a) >= IdleCurrentA)) _lastAlive = utc;

        if ((utc - _lastAlive.Value).TotalMinutes >= SilentMinutes) { Reason = "silent"; return true; }
        if (EndWhenStanding && (utc - _lastMoving.Value).TotalMinutes >= StandingMinutes) { Reason = "standing"; return true; }
        return false;
    }
}
