#if DEBUG
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Android.Content;
using MiiBmsReader.Core;

namespace MiiBmsReader.Platform;

/// <summary>
/// Nur in der Debug-Version: Test-Uploads mit eigenen Test-Kennungen (nie die echte Kennung).
/// Der Server kennzeichnet sie als Test ("test": true); sie erscheinen nicht im öffentlichen Vergleich.
/// </summary>
public static class SohShareDebug
{
    private const string Prefs = "upmiigo_debug";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    static SohShareDebug()
    {
        Http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UpMiiGo-Debug", "1"));
    }

    private static ISharedPreferences P(Context ctx) => ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;

    /// <summary>Alle angelegten Test-Kennungen als (id, secret), älteste zuerst.</summary>
    public static List<(string Id, string Secret)> TestIds(Context ctx) =>
        (P(ctx).GetString("ids", "") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split(':'))
            .Where(x => x.Length == 2)
            .Select(x => (x[0], x[1]))
            .ToList();

    private static void Save(Context ctx, List<(string Id, string Secret)> ids) =>
        P(ctx).Edit()!.PutString("ids", string.Join(";", ids.Select(x => $"{x.Id}:{x.Secret}")))!.Apply();

    /// <summary>Aktuelle Test-Kennung; legt eine an, wenn es noch keine gibt.</summary>
    public static (string Id, string Secret) Current(Context ctx)
    {
        var ids = TestIds(ctx);
        return ids.Count > 0 ? ids[^1] : NewTestId(ctx);
    }

    public static (string Id, string Secret) NewTestId(Context ctx)
    {
        var ids = TestIds(ctx);
        var t = (SohShare.NewToken(16), SohShare.NewToken(32));
        ids.Add(t);
        Save(ctx, ids);
        return t;
    }

    /// <summary>Testeinträge im Diagramm mit anzeigen (lädt /v1/points mit test=1).</summary>
    public static bool ShowTestPoints(Context ctx) => P(ctx).GetBoolean("showTest", false);
    public static void SetShowTestPoints(Context ctx, bool on) => P(ctx).Edit()!.PutBoolean("showTest", on)!.Apply();

    /// <summary>Werte für einen Test-Upload. Null = Feld weglassen.</summary>
    public sealed record Report(double? Soh, double? Km, string? Battery, double? SohErr, double? BmsSoh,
                                string? Adapter, string? AdapterConn, int? Year);

    public static string Json(string id, string secret, Report r)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteString("secret", secret);
            if (r.Soh is { } soh) w.WriteNumber("soh", soh);
            if (r.Km is { } km) w.WriteNumber("km", km);
            if (r.Battery is { } b) w.WriteString("battery", b);
            if (r.SohErr is { } e) w.WriteNumber("soh_err", e);
            if (r.BmsSoh is { } bms) w.WriteNumber("bms_soh", bms);
            if (r.Adapter is { } a) w.WriteString("adapter", a);
            if (r.AdapterConn is { } c) w.WriteString("adapter_conn", c);
            if (r.Year is { } y) w.WriteNumber("year", y);
            w.WriteBoolean("test", true);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Sendet an /v1/report und liefert HTTP-Status und Antworttext (0 = keine Verbindung).</summary>
    public static async Task<(int Status, string Body)> UploadAsync(Context ctx, Report r)
    {
        var (id, secret) = Current(ctx);
        return await PostAsync("/v1/report", Json(id, secret, r));
    }

    /// <summary>Löscht alle Test-Einträge auf dem Server und vergisst die Kennungen, die gelöscht wurden.</summary>
    public static async Task<string> DeleteAllAsync(Context ctx)
    {
        var ids = TestIds(ctx);
        if (ids.Count == 0) return "Keine Test-Kennungen vorhanden.";
        var keep = new List<(string, string)>();
        int ok = 0, gone = 0;
        var errors = new List<string>();
        foreach (var (id, secret) in ids)
        {
            var body = JsonSerializer.Serialize(new SohShareDelete { Id = id, Secret = secret }, SohShareJson.Default.SohShareDelete);
            var (status, text) = await PostAsync("/v1/delete", body);
            if (status == 200) ok++;
            else if (status == 404) gone++;
            else { keep.Add((id, secret)); errors.Add($"{id[..8]}…: {status} {text}"); }
        }
        Save(ctx, keep);
        var msg = $"Gelöscht: {ok}, nicht (mehr) vorhanden: {gone}, Fehler: {errors.Count}";
        return errors.Count == 0 ? msg : msg + "\n" + string.Join("\n", errors);
    }

    private static async Task<(int, string)> PostAsync(string path, string json)
    {
        try
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(SohShare.ServerUrl + path, content);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return (0, ex.Message);
        }
    }
}
#endif
