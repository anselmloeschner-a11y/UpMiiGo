using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using MiiBmsReader.Core;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>Welche Adapterart gesucht wird (Einstellungen).</summary>
public enum AdapterKind
{
    /// <summary>Gespeicherten Adapter nehmen, sonst gekoppelte Classic-Adapter und BLE-Scan.</summary>
    Auto = 0,
    /// <summary>Bluetooth Classic / SPP, muss gekoppelt sein (z. B. OBDLink LX).</summary>
    Classic = 1,
    /// <summary>Bluetooth Low Energy, wird per Scan gefunden (z. B. Veepeak OBDCheck BLE+).</summary>
    Ble = 2,
}

public sealed record AdapterCandidate(BluetoothDevice Device, string Name, bool IsBle, bool LooksLikeObd)
{
    public string Label => $"{Name} ({(IsBle ? "BLE" : "Classic")})";
}

/// <summary>Findet und verbindet OBD-Adapter, egal ob Bluetooth Classic oder Low Energy.</summary>
public static class AdapterConnector
{
    public static readonly TimeSpan ScanDuration = TimeSpan.FromSeconds(5);

    public static async Task<IObdTransport> ConnectAsync(Context ctx, AdapterCandidate c, CancellationToken ct = default)
    {
        if (c.IsBle) return await BleObdTransport.ConnectAsync(ctx, c.Device, ct); // wiederholt selbst einmal
        // Classic: Nach einem Abriss (außer Reichweite) schlägt der erste Socket-Aufbau oft fehl,
        // weil Android die alte Verbindung noch nicht freigegeben hat → einmal kurz warten und wiederholen
        try
        {
            return await BluetoothSppTransport.ConnectAsync(c.Device, ct);
        }
        catch (ObdException) when (!ct.IsCancellationRequested)
        {
            await Task.Delay(1500, ct);
            return await BluetoothSppTransport.ConnectAsync(c.Device, ct);
        }
    }

    /// <summary>Zuletzt erfolgreich verbundener Adapter (passend zur gewählten Adapterart), sonst null.</summary>
    public static AdapterCandidate? Stored(BluetoothAdapter adapter, AdapterKind kind)
    {
        if (AppSession.AdapterAddress is not { } addr) return null;
        bool isBle = AppSession.AdapterIsBle;
        if (kind == AdapterKind.Classic && isBle || kind == AdapterKind.Ble && !isBle) return null;
        BluetoothDevice? dev;
        try { dev = adapter.GetRemoteDevice(addr); }
        catch (Java.Lang.IllegalArgumentException) { return null; }
        if (dev is null) return null;
        return new AdapterCandidate(dev, AppSession.AdapterName ?? addr, isBle, true);
    }

    public static void Remember(Context ctx, AdapterCandidate c)
    {
        if (AppSession.AdapterAddress == c.Device.Address && AppSession.AdapterIsBle == c.IsBle
            && AppSession.AdapterName == c.Name) return;
        AppSession.AdapterAddress = c.Device.Address;
        AppSession.AdapterIsBle = c.IsBle;
        AppSession.AdapterName = c.Name;
        AppSession.SaveSettings(ctx);
    }

    public static void Forget(Context ctx)
    {
        AppSession.AdapterAddress = null;
        AppSession.AdapterName = null;
        AppSession.AdapterIsBle = false;
        AppSession.SaveSettings(ctx);
    }

    /// <summary>Gekoppelte Classic-Geräte; OBD-artige Namen zuerst.</summary>
    public static List<AdapterCandidate> BondedClassic(BluetoothAdapter adapter)
    {
        var list = new List<AdapterCandidate>();
        foreach (var d in adapter.BondedDevices?.ToList() ?? [])
        {
            string name;
            BluetoothDeviceType type;
            try { name = d.Name ?? d.Address ?? "?"; type = d.Type; }
            catch (Java.Lang.SecurityException) { continue; }
            bool ble = type == BluetoothDeviceType.Le; // gekoppelte BLE-Geräte gehören zum BLE-Weg
            list.Add(new AdapterCandidate(d, name, ble, name.Contains("OBD", StringComparison.OrdinalIgnoreCase)
                                                        || BleObdTransport.LooksLikeObd(name)));
        }
        return list.OrderByDescending(c => c.LooksLikeObd).ToList();
    }

    public static bool CanScan(Context ctx) =>
        OperatingSystem.IsAndroidVersionAtLeast(31)
            ? ctx.CheckSelfPermission(Android.Manifest.Permission.BluetoothScan) == Permission.Granted
            : ctx.CheckSelfPermission(Android.Manifest.Permission.AccessFineLocation) == Permission.Granted;

    /// <summary>
    /// Sucht Adapter passend zur Adapterart: gekoppelte Classic-Geräte und/oder BLE-Scan.
    /// Liefert alle Kandidaten, OBD-artige zuerst.
    /// </summary>
    public static async Task<List<AdapterCandidate>> DiscoverAsync(Context ctx, BluetoothAdapter adapter, AdapterKind kind, CancellationToken ct = default)
    {
        var result = new List<AdapterCandidate>();
        var bonded = BondedClassic(adapter);
        if (kind != AdapterKind.Ble) result.AddRange(bonded.Where(c => !c.IsBle));
        if (kind != AdapterKind.Classic)
        {
            result.AddRange(bonded.Where(c => c.IsBle));
            if (CanScan(ctx))
            {
                foreach (var h in await BleObdTransport.ScanAsync(ctx, ScanDuration, ct))
                {
                    if (result.Any(r => r.Device.Address == h.Device.Address)) continue;
                    result.Add(new AdapterCandidate(h.Device, h.Name, true, h.LooksLikeObd));
                }
            }
        }
        return result.OrderByDescending(c => c.LooksLikeObd).ToList();
    }

    public static string KindLabel(AdapterKind k) => k switch
    {
        AdapterKind.Classic => T("Bluetooth Classic (z. B. OBDLink LX)"),
        AdapterKind.Ble => T("Bluetooth LE (z. B. Veepeak BLE+)"),
        _ => T("Automatisch erkennen"),
    };
}
