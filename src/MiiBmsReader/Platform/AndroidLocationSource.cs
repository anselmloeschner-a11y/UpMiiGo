using Android.Content;
using Android.Locations;
using Android.OS;
using Android.Runtime;
using MiiBmsReader.Core;

namespace MiiBmsReader.Platform;

/// <summary>GPS über den Android-LocationManager, Updates etwa jede Sekunde, plus Satellitenstatus.</summary>
public sealed class AndroidLocationSource : Java.Lang.Object, ILocationSource, ILocationListener
{
    private readonly LocationManager _lm;
    private volatile object? _latest; // GpsFix geboxt, damit Lesen/Schreiben atomar ist
    private SatelliteCallback? _gnss;

    /// <summary>Satelliten, die für die aktuelle Position benutzt werden / insgesamt sichtbar sind.</summary>
    public int SatellitesUsed { get; private set; }
    public int SatellitesVisible { get; private set; }
    public bool GpsEnabled => _lm.IsProviderEnabled(LocationManager.GpsProvider);

    public AndroidLocationSource(Context ctx)
    {
        _lm = (LocationManager)ctx.GetSystemService(Context.LocationService)!;
    }

    public GpsFix? Latest => _latest as GpsFix?;

    /// <summary>
    /// Startet die Updates. Berechtigung ACCESS_FINE_LOCATION muss vorliegen.
    /// Zum Start wird einmal aggressiv gesucht: GPS, Fused-Ortung (GPS + WLAN/Mobilfunk + Sensoren)
    /// und Netzwerkortung gleichzeitig, frische Hilfsdaten (A-GPS) anfordern und eine
    /// gerade erst ermittelte Position sofort übernehmen.
    /// </summary>
    public void Start()
    {
        var providers = _lm.AllProviders ?? [];
        // GPS auch anmelden, wenn es gerade ausgeschaltet ist: Android liefert dann ab dem Einschalten
        if (providers.Contains(LocationManager.GpsProvider))
        {
            RequestAssistanceData();
            _lm.RequestLocationUpdates(LocationManager.GpsProvider, 1000, 0f, this, Looper.MainLooper);
        }
        // Fused-Ortung (Android 12+): findet meist deutlich schneller die erste genaue Position
        if (OperatingSystem.IsAndroidVersionAtLeast(31) && providers.Contains(LocationManager.FusedProvider))
        {
            try { _lm.RequestLocationUpdates(LocationManager.FusedProvider, 1000, 0f, this, Looper.MainLooper); }
            catch (Java.Lang.IllegalArgumentException) { }
        }
        // Netzwerkortung als Ergänzung (z. B. im Parkhaus), wird von GPS überschrieben
        if (providers.Contains(LocationManager.NetworkProvider))
        {
            try { _lm.RequestLocationUpdates(LocationManager.NetworkProvider, 5000, 0f, this, Looper.MainLooper); }
            catch (Java.Lang.IllegalArgumentException) { }
        }
        SeedFromLastKnown(providers);

        _gnss = new SatelliteCallback(this);
        try { _lm.RegisterGnssStatusCallback(_gnss, new Handler(Looper.MainLooper!)); }
        catch (Java.Lang.SecurityException) { _gnss = null; }
    }

    /// <summary>Frische Bahn- und Zeitdaten für den GPS-Chip anfordern (schnellerer erster Fix).</summary>
    private void RequestAssistanceData()
    {
        foreach (var cmd in new[] { "force_time_injection", "force_psds_injection", "force_xtra_injection" })
        {
            try { _lm.SendExtraCommand(LocationManager.GpsProvider, cmd, null); }
            catch (Exception) { } // nicht jeder Chip/Hersteller kennt jeden Befehl
        }
    }

    /// <summary>Eine wenige Sekunden alte Position (z. B. aus Navi oder Karten-App) sofort übernehmen.</summary>
    private void SeedFromLastKnown(IList<string> providers)
    {
        foreach (var p in new[] { LocationManager.GpsProvider, LocationManager.NetworkProvider })
        {
            if (!providers.Contains(p)) continue;
            Location? l;
            try { l = _lm.GetLastKnownLocation(p); }
            catch (Exception) { continue; }
            if (l is null) continue;
            var ageS = (Android.OS.SystemClock.ElapsedRealtimeNanos() - l.ElapsedRealtimeNanos) / 1e9;
            if (ageS is >= 0 and <= 10 && (l.HasAccuracy ? l.Accuracy : 999) <= 50)
            {
                _latest = new GpsFix(l.Latitude, l.Longitude, l.HasSpeed ? l.Speed * 3.6 : null,
                    l.HasAltitude ? l.Altitude : null, l.HasAccuracy ? l.Accuracy : null,
                    DateTime.UtcNow.AddSeconds(-ageS));
                return;
            }
        }
    }

    public void Stop()
    {
        try { _lm.RemoveUpdates(this); } catch { }
        if (_gnss is not null)
        {
            try { _lm.UnregisterGnssStatusCallback(_gnss); } catch { }
            _gnss = null;
        }
    }

    private sealed class SatelliteCallback(AndroidLocationSource owner) : GnssStatus.Callback
    {
        public override void OnSatelliteStatusChanged(GnssStatus status)
        {
            int used = 0;
            for (int i = 0; i < status.SatelliteCount; i++)
                if (status.UsedInFix(i)) used++;
            owner.SatellitesUsed = used;
            owner.SatellitesVisible = status.SatelliteCount;
        }

        public override void OnStopped()
        {
            owner.SatellitesUsed = 0;
            owner.SatellitesVisible = 0;
        }
    }

    public void OnLocationChanged(Location location)
    {
        // Netzwerk-/Fused-Ortung nicht über eine frische, genauere GPS-Position schreiben
        if (location.Provider != LocationManager.GpsProvider && Latest is { } cur
            && (DateTime.UtcNow - cur.TimeUtc).TotalSeconds < 5
            && (cur.AccuracyM ?? 999) < (location.HasAccuracy ? location.Accuracy : 999))
            return;

        _latest = new GpsFix(
            location.Latitude,
            location.Longitude,
            location.HasSpeed ? location.Speed * 3.6 : null,
            location.HasAltitude ? location.Altitude : null,
            location.HasAccuracy ? location.Accuracy : null,
            DateTime.UtcNow);
    }

    public void OnProviderDisabled(string provider) { }
    public void OnProviderEnabled(string provider) { }
    public void OnStatusChanged(string? provider, [GeneratedEnum] Availability status, Bundle? extras) { }
}
