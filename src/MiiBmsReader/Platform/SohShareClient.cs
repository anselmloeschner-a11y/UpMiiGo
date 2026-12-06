using System.Net.Http.Headers;
using System.Text;
using Android.Content;
using MiiBmsReader.Core;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>Antwort auf die Frage nach dem anonymen SOH-Vergleich.</summary>
public enum ShareChoice { NotAsked = 0, Yes = 1, No = 2, Later = 3 }

/// <summary>
/// Anonymer SOH-Vergleich: Einwilligung, zufällige Kennung, Hochladen, Löschen, Vergleichsdaten.
/// ID und Geheimnis entstehen nur auf dem Handy. Mit dem Geheimnis kann nur dieses Handy
/// seinen Datensatz ändern oder löschen; ein Konto gibt es nicht.
/// </summary>
public static class SohShareClient
{
    private const string Prefs = "upmiigo";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    static SohShareClient()
    {
        Http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UpMiiGo", "1"));
    }

    private static ISharedPreferences P(Context ctx) => ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;

    // ------------------------------------------------------------ Einstellungen

    public static ShareChoice Choice(Context ctx) => (ShareChoice)P(ctx).GetInt("shareChoice", 0);
    public static bool IsOptedIn(Context ctx) => Choice(ctx) == ShareChoice.Yes;

    /// <summary>Fest im Code hinterlegt (nicht änderbar). Ein früher gespeicherter Wert „shareServer“ wird ignoriert.</summary>
    private static string ServerUrl(Context ctx) => SohShare.ServerUrl;

    /// <summary>Erste-Start-Frage fällig? (nie gefragt, oder „Später“ und die Frist ist um)</summary>
    public static bool ShouldAsk(Context ctx)
    {
        var c = Choice(ctx);
        if (c == ShareChoice.NotAsked) return true;
        if (c != ShareChoice.Later) return false;
        var ticks = P(ctx).GetLong("shareRemindTicks", 0);
        return ticks == 0 || DateTime.UtcNow.Ticks >= ticks;
    }

    public static void RemindLater(Context ctx) =>
        P(ctx).Edit()!.PutInt("shareChoice", (int)ShareChoice.Later)!
            .PutLong("shareRemindTicks", (DateTime.UtcNow + SohShare.RemindAfter).Ticks)!.Apply();

    public static void OptIn(Context ctx)
    {
        var p = P(ctx);
        var e = p.Edit()!.PutInt("shareChoice", (int)ShareChoice.Yes)!;
        if (string.IsNullOrEmpty(p.GetString("shareId", null)))
        {
            e.PutString("shareId", SohShare.NewToken(16));
            e.PutString("shareSecret", SohShare.NewToken(32));
        }
        e.Remove("shareLastFp");
        e.Remove("shareLastTicks");
        e.Apply();
        Changed?.Invoke();
    }

    /// <summary>Nein / ausschalten. Bereits hochgeladene Daten bleiben, bis „Meine Daten löschen“ gewählt wird.</summary>
    public static void OptOut(Context ctx)
    {
        P(ctx).Edit()!.PutInt("shareChoice", (int)ShareChoice.No)!.Apply();
        Changed?.Invoke();
    }

    /// <summary>Gibt es (vermutlich) einen Datensatz auf dem Server?</summary>
    public static bool HasUploaded(Context ctx) => P(ctx).GetLong("shareLastTicks", 0) != 0;

    public static DateTime? LastUploadUtc(Context ctx)
    {
        var t = P(ctx).GetLong("shareLastTicks", 0);
        return t == 0 ? null : new DateTime(t, DateTimeKind.Utc);
    }

    /// <summary>Eigene anonyme Kennung (nur bei Einwilligung vorhanden).</summary>
    public static string? InstallId(Context ctx) => P(ctx).GetString("shareId", null);

    public static event Action? Changed;

    // ------------------------------------------------------------ Fahrzeugjahr (freiwillig)

    /// <summary>Modelljahr aus der FIN, zuletzt gelesen. Gespeichert wird nur das Jahr, nie die FIN.</summary>
    public static int? VinModelYear(Context ctx)
    {
        int y = P(ctx).GetInt("vinModelYear", 0);
        return y == 0 ? null : y;
    }

    /// <summary>Nach dem Lesen der FIN aufrufen: merkt sich nur das Modelljahr.</summary>
    public static void RememberVin(Context ctx, string? vin)
    {
        if (VinYear.ModelYear(vin, DateTime.UtcNow) is not { } y || y == VinModelYear(ctx)) return;
        P(ctx).Edit()!.PutInt("vinModelYear", y)!.Apply();
        BatterySetting.OnVinModelYear(ctx, y);
        Changed?.Invoke();
    }

    /// <summary>Vom Nutzer eingetragenes Jahr der Erstzulassung (null = nicht angegeben).</summary>
    public static int? RegistrationYear(Context ctx)
    {
        int y = P(ctx).GetInt("registrationYear", 0);
        return y == 0 ? null : y;
    }

    public static void SetRegistrationYear(Context ctx, int? year)
    {
        if (year == RegistrationYear(ctx)) return;
        var e = P(ctx).Edit()!;
        if (year is { } y) e.PutInt("registrationYear", y); else e.Remove("registrationYear");
        e.Apply();
        Changed?.Invoke();
    }

    /// <summary>Ob das Fahrzeugjahr mitgesendet wird (Standard: ja, solange eins bekannt ist).</summary>
    public static bool ShareYearEnabled(Context ctx) => P(ctx).GetBoolean("shareYear", true);

    public static void SetShareYearEnabled(Context ctx, bool on)
    {
        P(ctx).Edit()!.PutBoolean("shareYear", on)!.Apply();
        Changed?.Invoke();
    }

    /// <summary>Das Jahr, das beim nächsten Upload mitgeht, oder null.</summary>
    public static int? YearToShare(Context ctx) =>
        ShareYearEnabled(ctx) ? SohShare.ShareYear(RegistrationYear(ctx), VinModelYear(ctx), DateTime.UtcNow) : null;

    // ------------------------------------------------------------ Server

    /// <summary>
    /// Sendet die eigene Schätzung, wenn eingewilligt, ein Wert vorliegt und er neu/geändert ist.
    /// Fehler (offline, Server weg) werden still geschluckt; beim nächsten Mal wird es erneut versucht.
    /// </summary>
    public static async Task<string?> SyncAsync(Context ctx, bool force = false)
    {
        if (!IsOptedIn(ctx)) return null;
        var data = SohShare.BuildData(AppSession.Soh(ctx).Load(), AppSession.SohMinDeltaSoc,
            AppSession.AdapterName, AppSession.AdapterAddress is null ? null : AppSession.AdapterIsBle, YearToShare(ctx));
        if (data is null) return T("Noch keine eigene SOH-Schätzung mit km-Stand – es wird noch nichts gesendet.");

        if (!await Gate.WaitAsync(0)) return null;
        try
        {
            var p = P(ctx);
            if (!force && !SohShare.NeedsUpload(data, p.GetString("shareLastFp", null), LastUploadUtc(ctx), DateTime.UtcNow))
                return null;
            var id = p.GetString("shareId", null);
            var secret = p.GetString("shareSecret", null);
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret)) return T("Keine Kennung vorhanden.");

            using var body = new StringContent(SohShare.ReportJson(id, secret, data), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(ServerUrl(ctx) + "/v1/report", body);
            if (!resp.IsSuccessStatusCode) return Tf("Server antwortet mit Fehler {0}.", (int)resp.StatusCode);
            p.Edit()!.PutString("shareLastFp", SohShare.Fingerprint(data))!
                .PutLong("shareLastTicks", DateTime.UtcNow.Ticks)!.Apply();
            Changed?.Invoke();
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return T("Server nicht erreichbar.");
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Löscht den eigenen Datensatz auf dem Server und vergisst danach ID und Geheimnis.
    /// Liefert null bei Erfolg, sonst eine Fehlermeldung (dann bleibt die Kennung erhalten, um es erneut zu versuchen).
    /// </summary>
    public static async Task<string?> DeleteMyDataAsync(Context ctx)
    {
        var p = P(ctx);
        var id = p.GetString("shareId", null);
        var secret = p.GetString("shareSecret", null);
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret))
        {
            OptOut(ctx);
            return null; // nie etwas gesendet
        }
        await Gate.WaitAsync();
        try
        {
            using var body = new StringContent(SohShare.DeleteJson(id, secret), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(ServerUrl(ctx) + "/v1/delete", body);
            // 404 = gibt es schon nicht mehr → auch gut
            if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 404)
                return Tf("Löschen fehlgeschlagen (Fehler {0}). Bitte später erneut versuchen.", (int)resp.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return T("Server nicht erreichbar. Bitte später erneut versuchen.");
        }
        finally
        {
            Gate.Release();
        }
        p.Edit()!.PutInt("shareChoice", (int)ShareChoice.No)!
            .Remove("shareId")!.Remove("shareSecret")!.Remove("shareLastFp")!.Remove("shareLastTicks")!.Apply();
        Changed?.Invoke();
        return null;
    }

    /// <summary>Alle anonymen Vergleichspunkte (nur bei Einwilligung abrufbar).</summary>
    public static async Task<(List<SohComparePoint> Points, string? Error)> LoadPointsAsync(Context ctx)
    {
        if (!IsOptedIn(ctx)) return ([], null);
        try
        {
            var url = ServerUrl(ctx) + "/v1/points?battery=" + Uri.EscapeDataString(SohShare.BatteryVariant);
#if DEBUG
            if (SohShareDebug.ShowTestPoints(ctx)) url += "&test=1"; // nur Debug-Version: Testeinträge mit anzeigen
#endif
            var json = await Http.GetStringAsync(url);
            return (SohShare.ParsePoints(json), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            return ([], T("Vergleichsdaten konnten nicht geladen werden (Server nicht erreichbar)."));
        }
    }
}
