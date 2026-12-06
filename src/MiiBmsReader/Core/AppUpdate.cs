using System.Text.Json;

namespace MiiBmsReader.Core;

/// <summary>
/// Inhalt von https://upmiigo.de/download/version.json – beschreibt die neueste APK auf der Webseite:
/// <code>
/// { "versionCode": 997444, "versionName": "1.3",
///   "apk": "https://upmiigo.de/download/upmiigo-1.3.apk", "sha256": "e7fa3dbb…",
///   "size": 31959900, "minSdk": 26, "published": "2026-11-24",
///   "page": "https://upmiigo.de/#bezug", "pageEn": "https://upmiigo.de/en/#get" }
/// </code>
/// </summary>
public sealed record AppUpdateInfo(long VersionCode, string VersionName, string Apk, string? Sha256,
                                   long? Size, int MinSdk, DateTime? Published, string? Page, string? PageEn)
{
    /// <summary>Wohin der Download-Knopf führt: Download-Seite in der Sprache, sonst die APK direkt.</summary>
    public string DownloadUrl(bool german) =>
        (german ? Page : PageEn ?? Page) ?? Apk;

    /// <summary>Läuft die neue Version auf diesem Android (API-Level)?</summary>
    public bool RunsOn(int sdk) => sdk >= MinSdk;
}

/// <summary>Update-Prüfung ohne Android: Datei lesen, vergleichen, Prüfabstand.</summary>
public static class AppUpdate
{
    /// <summary>Wo die App nachsieht. Liegt neben der APK auf der Webseite.</summary>
    public const string VersionUrl = "https://upmiigo.de/download/version.json";

    /// <summary>
    /// version.json lesen. Null, wenn die Datei kaputt ist oder Pflichtfelder (versionCode, apk) fehlen.
    /// Links müssen https sein; ein unsicherer page-/pageEn-Link wird einfach ignoriert.
    /// </summary>
    public static AppUpdateInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;

            long code = Num(r, "versionCode") ?? 0;
            if (code <= 0) return null;
            var apk = Https(Str(r, "apk"));
            if (apk is null) return null;

            DateTime? published = Str(r, "published") is { } p &&
                DateTime.TryParseExact(p, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var d) ? d : null;

            return new AppUpdateInfo(
                code,
                Str(r, "versionName") ?? code.ToString(System.Globalization.CultureInfo.InvariantCulture),
                apk,
                Str(r, "sha256"),
                Num(r, "size") is long s && s > 0 ? s : null,
                (int)Math.Clamp(Num(r, "minSdk") ?? 0, 0, 1000),
                published,
                Https(Str(r, "page")),
                Https(Str(r, "pageEn")));
        }
        catch (JsonException) { return null; }
    }

    private static string? Str(JsonElement r, string name) =>
        r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim() is { Length: > 0 } s
            ? s : null;

    private static long? Num(JsonElement r, string name) =>
        !r.TryGetProperty(name, out var v) ? null : v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(v.GetString(), out var n) => n,
            _ => null,
        };

    private static string? Https(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? url : null;

    /// <summary>Ist die Version auf der Webseite neuer als die installierte und läuft sie auf diesem Gerät?</summary>
    public static bool IsNewer(AppUpdateInfo? info, long installedCode, int sdk) =>
        info is not null && info.VersionCode > installedCode && info.RunsOn(sdk);

    /// <summary>Popup zeigen? Nur einmal pro neuer Version (gemerkt wird die zuletzt angekündigte Build-Nummer).</summary>
    public static bool ShouldPopup(AppUpdateInfo? info, long installedCode, int sdk, long alreadyAnnouncedCode) =>
        IsNewer(info, installedCode, sdk) && info!.VersionCode != alreadyAnnouncedCode;
}
