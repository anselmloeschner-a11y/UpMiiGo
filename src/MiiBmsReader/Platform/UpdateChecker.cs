using System.Net.Http.Headers;
using Android.Content;
using MiiBmsReader.Core;

namespace MiiBmsReader.Platform;

/// <summary>
/// Fragt https://upmiigo.de/download/version.json ab (bei jedem App-Start und in den Einstellungen
/// von Hand). Gesendet wird nur die normale Web-Anfrage, keine Kennung und keine Fahrzeugdaten.
/// Das letzte Ergebnis wird gemerkt, damit die Einstellungen es ohne neue Anfrage anzeigen können.
/// </summary>
public static class UpdateChecker
{
    private const string Prefs = "upmiigo";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    static UpdateChecker()
    {
        Http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UpMiiGo", "1"));
        Http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
    }

    /// <summary>Neues Ergebnis (automatisch oder von Hand) – z. B. um die Einstellungen neu zu zeichnen.</summary>
    public static event Action? Changed;

    private static ISharedPreferences P(Context ctx) => ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;

    public static int Sdk => (int)Android.OS.Build.VERSION.SdkInt;

    /// <summary>Build-Nummer (versionCode) der installierten App.</summary>
    public static long InstalledVersionCode(Context ctx)
    {
        try
        {
#pragma warning disable CS0618, CA1422
            var pi = ctx.PackageManager!.GetPackageInfo(ctx.PackageName!, 0)!;
            return OperatingSystem.IsAndroidVersionAtLeast(28) ? pi.LongVersionCode : pi.VersionCode;
#pragma warning restore CS0618, CA1422
        }
        catch (Exception) { return long.MaxValue; } // im Zweifel nie einen Hinweis zeigen
    }

    /// <summary>Zuletzt gelesene version.json (oder null, wenn noch nie erfolgreich geprüft).</summary>
    public static AppUpdateInfo? LastInfo(Context ctx) =>
        P(ctx).GetString("updLastJson", null) is { } json ? AppUpdate.Parse(json) : null;

    /// <summary>Zeitpunkt der letzten erfolgreichen Prüfung (UTC).</summary>
    public static DateTime? LastCheckUtc(Context ctx) =>
        P(ctx).GetLong("updLastCheckTicks", 0) is var t && t != 0 ? new DateTime(t, DateTimeKind.Utc) : null;

    /// <summary>Gibt es laut letzter Prüfung eine neuere Version für dieses Gerät?</summary>
    public static AppUpdateInfo? Available(Context ctx) =>
        LastInfo(ctx) is { } i && AppUpdate.IsNewer(i, InstalledVersionCode(ctx), Sdk) ? i : null;

    /// <summary>Popup für diese Version gezeigt – nicht noch einmal.</summary>
    public static void MarkAnnounced(Context ctx, long versionCode) =>
        P(ctx).Edit()!.PutLong("updAnnouncedCode", versionCode)!.Apply();

    /// <summary>
    /// Automatische Prüfung bei jedem App-Start, Fehler (offline usw.) still – dann zählt das letzte Ergebnis.
    /// Gibt die neue Version zurück, wenn das Popup dafür noch nicht kam, sonst null.
    /// </summary>
    public static async Task<AppUpdateInfo?> CheckOnStartAsync(Context ctx)
    {
        var info = await FetchAsync(ctx).ConfigureAwait(false) ?? LastInfo(ctx);
        return PendingPopup(ctx, info);
    }

    private static AppUpdateInfo? PendingPopup(Context ctx, AppUpdateInfo? info) =>
        AppUpdate.ShouldPopup(info, InstalledVersionCode(ctx), Sdk, P(ctx).GetLong("updAnnouncedCode", 0)) ? info : null;

    /// <summary>„Auf Update prüfen“: sofort nachsehen. Null bei Fehler (offline, Datei kaputt).</summary>
    public static Task<AppUpdateInfo?> CheckNowAsync(Context ctx) => FetchAsync(ctx);

    private static async Task<AppUpdateInfo?> FetchAsync(Context ctx)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var json = await Http.GetStringAsync(AppUpdate.VersionUrl).ConfigureAwait(false);
            var info = AppUpdate.Parse(json);
            if (info is null) return null;
            P(ctx).Edit()!.PutString("updLastJson", json)!.PutLong("updLastCheckTicks", DateTime.UtcNow.Ticks)!.Apply();
            Changed?.Invoke();
            return info;
        }
        catch (Exception) { return null; }
        finally { Gate.Release(); }
    }
}
