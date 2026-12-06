using System.Globalization;
using System.Text.Json;

namespace MiiBmsReader.Core;

/// <summary>
/// Übersetzungen. Im Code steht der deutsche Text; er ist zugleich der Schlüssel.
/// Für andere Sprachen lädt die App eine Datei <c>Assets/i18n/&lt;sprache&gt;.json</c>
/// ({"deutscher Text": "Übersetzung", …}). Fehlt ein Eintrag, bleibt der deutsche Text stehen.
/// Ohne geladene Sprache (z. B. in den Tests) ist alles Deutsch.
/// </summary>
public static class Loc
{
    private static Dictionary<string, string>? _map;

    /// <summary>Aktive Sprache ("de", "en", …).</summary>
    public static string Lang { get; private set; } = "de";

    /// <summary>Kultur für Zahlen und Datum passend zur Sprache.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("de-DE");

    public static bool IsGerman => Lang == "de";

    /// <summary>Sprache setzen. <paramref name="json"/> ist der Inhalt der Übersetzungsdatei (null für Deutsch).</summary>
    public static void Set(string lang, CultureInfo culture, string? json)
    {
        Lang = lang;
        Culture = culture;
        _map = json is null ? null : Parse(json);
    }

    public static Dictionary<string, string> Parse(string json)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        foreach (var p in doc.RootElement.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } v)
                map[p.Name] = v;
        return map;
    }

    /// <summary>Datum + Uhrzeit (Ortszeit) im Format der Sprache, z. B. "21.11.2026 14:05" bzw. "21/11/2026 14:05".</summary>
    public static string DateTimeText(DateTime local, bool seconds = false, string? weekday = null) =>
        local.ToString((weekday is null ? "" : weekday + " ") + Culture.DateTimeFormat.ShortDatePattern +
                       (seconds ? " HH:mm:ss" : " HH:mm"), Culture);

    /// <summary>Datum im Format der Sprache, optional mit Wochentag ("ddd" kurz, "dddd," lang).</summary>
    public static string DateText(DateTime local, string? weekday = null) =>
        local.ToString((weekday is null ? "" : weekday + " ") + Culture.DateTimeFormat.ShortDatePattern, Culture);

    /// <summary>Text übersetzen.</summary>
    public static string T(string german) =>
        _map is not null && _map.TryGetValue(german, out var s) ? s : german;

    /// <summary>
    /// Text mit Platzhaltern übersetzen und füllen: <c>Tf("{0} km · {1:0.0} kWh", km, e)</c>.
    /// Zahlen werden passend zur Sprache formatiert.
    /// </summary>
    public static string Tf(string germanFormat, params object?[] args) =>
        string.Format(Culture, T(germanFormat), args);
}
