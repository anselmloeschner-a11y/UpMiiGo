using System.Globalization;
using Android.Content;
using MiiBmsReader.Core;

namespace MiiBmsReader.Platform;

/// <summary>
/// App-Sprache. Standard: Sprache des Handys (Deutsch, sonst Englisch).
/// Ab Android 13 lässt sich die Sprache auch in den System-Einstellungen pro App wählen
/// (Resources/xml/locales_config.xml); die Auswahl in der App setzt dieselbe Einstellung.
/// Bis Android 12 merkt sich die App die Auswahl selbst.
/// Übersetzungen liegen in Assets/i18n/&lt;sprache&gt;.json (Deutsch steht direkt im Code).
/// </summary>
public static class AppLanguage
{
    private const string Prefs = "upmiigo";
    private const string Key = "language";

    /// <summary>Unterstützte Sprachen (Code, Anzeigename in der eigenen Sprache).</summary>
    public static readonly (string Code, string Name)[] Supported = [("de", "Deutsch"), ("en", "English")];

    private static string? _loaded;

    /// <summary>Gewählte Sprache: "" = wie System, sonst Sprachcode.</summary>
    public static string Choice(Context ctx)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            var lm = (Android.App.LocaleManager?)ctx.GetSystemService(Java.Lang.Class.FromType(typeof(Android.App.LocaleManager)));
            var list = lm?.ApplicationLocales;
            return list is { IsEmpty: false } ? Normalize(list.Get(0)?.Language) ?? "" : "";
        }
        return ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!.GetString(Key, "") ?? "";
    }

    /// <summary>Sprache wählen ("" = wie System). Die Activity muss danach neu aufgebaut werden.</summary>
    public static void SetChoice(Context ctx, string code)
    {
        ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!.Edit()!.PutString(Key, code)!.Apply();
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            var lm = (Android.App.LocaleManager?)ctx.GetSystemService(Java.Lang.Class.FromType(typeof(Android.App.LocaleManager)));
            if (lm is not null)
                lm.ApplicationLocales = code.Length == 0
                    ? Android.OS.LocaleList.EmptyLocaleList
                    : Android.OS.LocaleList.ForLanguageTags(code);
        }
        _loaded = null;
        Apply(ctx);
    }

    /// <summary>Sprache und Zahlenformat für Texte setzen. Mehrfach aufrufbar.</summary>
    public static void Apply(Context ctx)
    {
        // Sprache des Systems bzw. (ab Android 13) die pro App gewählte – steckt in der Konfiguration
        var sys = ctx.Resources?.Configuration?.Locales is { IsEmpty: false } ll ? ll.Get(0) : Java.Util.Locale.Default;
        var sysLang = Normalize(sys?.Language);
        var choice = Choice(ctx);
        var lang = choice.Length > 0 ? choice : sysLang ?? "en";
        var stateKey = lang + "|" + sys?.ToLanguageTag();
        if (stateKey == _loaded) return;

        // Zahlen/Datum: Region des Handys, wenn die Sprache passt (z. B. de-AT, en-US), sonst Standard
        CultureInfo culture;
        try
        {
            culture = sysLang == lang && sys?.ToLanguageTag() is { } tag
                ? CultureInfo.GetCultureInfo(tag)
                : CultureInfo.GetCultureInfo(lang == "de" ? "de-DE" : "en-GB");
        }
        catch (CultureNotFoundException) { culture = CultureInfo.GetCultureInfo(lang == "de" ? "de-DE" : "en-GB"); }

        string? json = null;
        if (lang != "de")
        {
            try
            {
                using var s = ctx.Assets!.Open($"i18n/{lang}.json");
                using var r = new StreamReader(s);
                json = r.ReadToEnd();
            }
            catch (Exception) { /* keine Übersetzung → Deutsch */ }
        }
        Loc.Set(lang, culture, json);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        _loaded = stateKey;
    }

    /// <summary>Sprachcode auf eine unterstützte Sprache abbilden (alles außer Deutsch → Englisch).</summary>
    private static string? Normalize(string? code) =>
        string.IsNullOrEmpty(code) ? null : code.StartsWith("de", StringComparison.OrdinalIgnoreCase) ? "de" : "en";
}
