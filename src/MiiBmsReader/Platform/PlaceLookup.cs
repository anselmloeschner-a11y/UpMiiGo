using Android.Content;
using Android.Locations;
using MiiBmsReader.Core;

namespace MiiBmsReader.Platform;

/// <summary>
/// Ermittelt Start- und Zielort einer Aufzeichnung über den Android-Geocoder
/// (kostenlos, ohne API-Key; braucht in der Regel eine Internetverbindung).
/// </summary>
public static class PlaceLookup
{
    /// <summary>Füllt StartPlace/EndPlace, falls noch leer und GPS-Daten vorhanden sind. Blockiert – im Hintergrund aufrufen.</summary>
    public static bool FillPlaces(Context ctx, RecordingStore store, string id)
    {
        try
        {
            if (!Geocoder.IsPresent) return false;
            var meta = store.TryLoadMeta(id);
            if (meta is null || (meta.StartPlace is not null && meta.EndPlace is not null)) return false;

            var fix = RecordingSeries.FirstLastFix(store.LoadSamples(id));
            if (fix is not { } f) return false;

            var geocoder = new Geocoder(ctx, Java.Util.Locale.Germany!);
            meta.StartPlace ??= Describe(geocoder, f.Start.Lat, f.Start.Lon);
            meta.EndPlace ??= Describe(geocoder, f.End.Lat, f.End.Lon);
            if (meta.StartPlace is null && meta.EndPlace is null) return false;

            // Nur speichern, wenn die Aufzeichnung inzwischen nicht gelöscht wurde
            var current = store.TryLoadMeta(id);
            if (current is null) return false;
            current.StartPlace = meta.StartPlace;
            current.EndPlace = meta.EndPlace;
            store.SaveMeta(current);
            return true;
        }
        catch (Exception)
        {
            return false; // kein Netz, kein Geocoder-Dienst o. Ä. – Orte bleiben leer
        }
    }

#pragma warning disable CS0618, CA1422 // synchrone Variante ist ab Android 13 veraltet, läuft hier im Hintergrund
    private static string? Describe(Geocoder g, double lat, double lon)
    {
        var a = g.GetFromLocation(lat, lon, 1)?.FirstOrDefault();
        if (a is null) return null;
        var street = a.Thoroughfare is { Length: > 0 } t
            ? (a.SubThoroughfare is { Length: > 0 } n ? $"{t} {n}" : t)
            : null;
        var town = a.Locality ?? a.SubAdminArea ?? a.AdminArea;
        var parts = new[] { street, town }.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        return parts.Length > 0 ? string.Join(", ", parts) : a.GetAddressLine(0);
    }
#pragma warning restore CS0618, CA1422
}
