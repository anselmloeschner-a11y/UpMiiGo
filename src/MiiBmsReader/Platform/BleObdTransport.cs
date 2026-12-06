using System.Collections.Concurrent;
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.Runtime;
using MiiBmsReader.Core;
using Java.Util;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Bluetooth Low Energy (GATT) – z. B. Veepeak OBDCheck BLE+, vLinker, viele ELM327-BLE-Klone.
/// Der Adapter wird nicht gekoppelt, sondern per Scan gefunden. Die ELM-Befehle laufen über
/// eine Schreib- und eine Benachrichtigungs-Charakteristik und werden dann genau wie bei
/// Bluetooth Classic über <see cref="StreamTransport"/> verarbeitet.
/// </summary>
public static class BleObdTransport
{
    private static UUID U16(string short16) => UUID.FromString($"0000{short16}-0000-1000-8000-00805f9b34fb")!;
    private static readonly UUID Cccd = U16("2902");

    /// <summary>Bekannte Profile: Service, Notify-Charakteristik, Write-Charakteristik.</summary>
    private static readonly (UUID Service, UUID Notify, UUID Write)[] KnownProfiles =
    [
        (U16("fff0"), U16("fff1"), U16("fff2")),   // Veepeak OBDCheck BLE / BLE+, viele Klone
        (U16("ffe0"), U16("ffe1"), U16("ffe1")),   // HM-10-basierte Adapter
        (U16("18f0"), U16("2af0"), U16("2af1")),   // vLinker, OBDLink CX
        (UUID.FromString("e7810a71-73ae-499d-8c15-faa9aef0c3f2")!,
         UUID.FromString("bef8d6c9-9c21-4c9e-b632-bd58c1009f9f")!,
         UUID.FromString("bef8d6c9-9c21-4c9e-b632-bd58c1009f9f")!), // iOS-Vlink u. a.
    ];

    /// <summary>Service-UUIDs, an denen ein Scan einen OBD-Adapter erkennt.</summary>
    public static IReadOnlyList<UUID> KnownServices => KnownProfiles.Select(p => p.Service).ToList();

    private static readonly string[] NameHints = ["OBD", "VEEPEAK", "VLINK", "ELM", "V-LINK", "KONNWEI", "VGATE"];

    /// <summary>Sieht der Name nach einem OBD-Adapter aus?</summary>
    public static bool LooksLikeObd(string? name, IEnumerable<UUID>? services = null)
    {
        var n = (name ?? "").ToUpperInvariant();
        if (NameHints.Any(n.Contains)) return true;
        return services?.Any(s => KnownProfiles.Any(p => p.Service.Equals(s))) == true;
    }

    // ---------------------------------------------------------------- Scan

    public sealed record ScanHit(BluetoothDevice Device, string Name, int Rssi, bool LooksLikeObd);

    /// <summary>Sucht BLE-Geräte. Liefert alle Geräte mit Namen, OBD-artige zuerst.</summary>
    public static async Task<List<ScanHit>> ScanAsync(Context ctx, TimeSpan duration, CancellationToken ct = default)
    {
        var adapter = ((BluetoothManager?)ctx.GetSystemService(Context.BluetoothService))?.Adapter;
        var scanner = adapter?.BluetoothLeScanner;
        if (scanner is null) return [];

        var hits = new ConcurrentDictionary<string, ScanHit>();
        var cb = new ScanCb(r =>
        {
            var dev = r.Device;
            if (dev?.Address is null) return;
            var name = r.ScanRecord?.DeviceName ?? SafeName(dev);
            if (string.IsNullOrWhiteSpace(name)) return;
            var uuids = r.ScanRecord?.ServiceUuids?.Select(p => p.Uuid!).Where(u => u is not null);
            hits[dev.Address] = new ScanHit(dev, name, r.Rssi, LooksLikeObd(name, uuids));
        });
        var settings = new ScanSettings.Builder().SetScanMode(Android.Bluetooth.LE.ScanMode.LowLatency)!.Build();
        scanner.StartScan(null, settings, cb);
        try
        {
            await Task.Delay(duration, ct);
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { scanner.StopScan(cb); } catch (Exception) { }
        }
        return hits.Values.OrderByDescending(h => h.LooksLikeObd).ThenByDescending(h => h.Rssi).ToList();
    }

    private static string? SafeName(BluetoothDevice d)
    {
        try { return d.Name; } catch (Java.Lang.SecurityException) { return null; }
    }

    private sealed class ScanCb(Action<ScanResult> onResult) : ScanCallback
    {
        public override void OnScanResult([GeneratedEnum] ScanCallbackType callbackType, ScanResult? result)
        {
            if (result is not null) onResult(result);
        }

        public override void OnBatchScanResults(IList<ScanResult>? results)
        {
            if (results is null) return;
            foreach (var r in results) onResult(r);
        }
    }

    // ---------------------------------------------------------------- Verbinden

    public static async Task<IObdTransport> ConnectAsync(Context ctx, BluetoothDevice device, CancellationToken ct = default)
    {
        // Status 133 beim ersten Versuch ist bei Android-BLE leider normal → einmal wiederholen
        try
        {
            return await ConnectOnceAsync(ctx, device, ct);
        }
        catch (ObdException) when (!ct.IsCancellationRequested)
        {
            await Task.Delay(600, ct);
            return await ConnectOnceAsync(ctx, device, ct);
        }
    }

    private static async Task<IObdTransport> ConnectOnceAsync(Context ctx, BluetoothDevice device, CancellationToken ct)
    {
        var cb = new GattCb();
        BluetoothGatt? gatt = OperatingSystem.IsAndroidVersionAtLeast(23)
            ? device.ConnectGatt(ctx, false, cb, BluetoothTransports.Le)
            : device.ConnectGatt(ctx, false, cb);
        if (gatt is null) throw new ObdException(T("BLE-Verbindung konnte nicht gestartet werden."));
        cb.Gatt = gatt;

        try
        {
            await Wait(cb.Connected.Task, TimeSpan.FromSeconds(15), T("BLE-Verbindung"), ct);

            // Größere Pakete (Standard sind 20 Byte); wenn der Adapter nicht will, bleibt es bei 20
            if (gatt.RequestMtu(185))
            {
                try { await Wait(cb.Mtu.Task, TimeSpan.FromSeconds(3), "MTU", ct); }
                catch (ObdException) { }
            }

            if (!gatt.DiscoverServices()) throw new ObdException(T("BLE: Dienste konnten nicht abgefragt werden."));
            await Wait(cb.Discovered.Task, TimeSpan.FromSeconds(10), T("BLE-Dienste"), ct);

            var (notify, write) = FindCharacteristics(gatt)
                ?? throw new ObdException(T("BLE-Gerät hat keine bekannte OBD-Schnittstelle (kein ELM327-Adapter?)."));

            // Benachrichtigungen einschalten (Notify oder Indicate)
            gatt.SetCharacteristicNotification(notify, true);
            var desc = notify.GetDescriptor(Cccd);
            if (desc is not null)
            {
                bool indicate = (notify.Properties & GattProperty.Indicate) != 0
                                && (notify.Properties & GattProperty.Notify) == 0;
                var value = indicate
                    ? BluetoothGattDescriptor.EnableIndicationValue!.ToArray()
                    : BluetoothGattDescriptor.EnableNotificationValue!.ToArray();
                cb.DescriptorWritten = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool started;
                if (OperatingSystem.IsAndroidVersionAtLeast(33))
                    started = gatt.WriteDescriptor(desc, value) == 0;
                else
                {
#pragma warning disable CA1422
                    desc.SetValue(value);
                    started = gatt.WriteDescriptor(desc);
#pragma warning restore CA1422
                }
                if (started) await Wait(cb.DescriptorWritten.Task, TimeSpan.FromSeconds(5), T("BLE-Benachrichtigung"), ct);
            }

            var input = new QueueReadStream(cb.Incoming);
            var output = new GattWriteStream(gatt, write, cb);
            return new StreamTransport(input, output, onDispose: () =>
            {
                cb.Incoming.CompleteAdding();
                try { gatt.Disconnect(); } catch { }
                try { gatt.Close(); } catch { }
            });
        }
        catch
        {
            try { gatt.Disconnect(); } catch { }
            try { gatt.Close(); } catch { }
            throw;
        }
    }

    private static (BluetoothGattCharacteristic Notify, BluetoothGattCharacteristic Write)? FindCharacteristics(BluetoothGatt gatt)
    {
        foreach (var (svcId, nId, wId) in KnownProfiles)
        {
            var svc = gatt.GetService(svcId);
            var n = svc?.GetCharacteristic(nId);
            var w = svc?.GetCharacteristic(wId);
            if (n is not null && w is not null) return (n, w);
        }

        // Unbekanntes Profil: ersten Dienst mit Notify- und Write-Charakteristik nehmen
        foreach (var svc in gatt.Services ?? [])
        {
            var chars = svc.Characteristics ?? [];
            var n = chars.FirstOrDefault(c => (c.Properties & (GattProperty.Notify | GattProperty.Indicate)) != 0);
            var w = chars.FirstOrDefault(c => (c.Properties & (GattProperty.Write | GattProperty.WriteNoResponse)) != 0);
            if (n is not null && w is not null) return (n, w);
        }
        return null;
    }

    private static async Task Wait(Task t, TimeSpan timeout, string what, CancellationToken ct)
    {
        var done = await Task.WhenAny(t, Task.Delay(timeout, ct));
        ct.ThrowIfCancellationRequested();
        if (done != t) throw new ObdException(Tf("{0}: keine Antwort (Zeitlimit).", what));
        await t; // wirft ggf. die Fehlermeldung aus dem Callback
    }

    // ---------------------------------------------------------------- GATT-Callback

    private sealed class GattCb : BluetoothGattCallback
    {
        public BluetoothGatt? Gatt;
        public readonly TaskCompletionSource<bool> Connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Discovered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<int> Mtu = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> DescriptorWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool>? WriteDone;
        public readonly BlockingCollection<byte[]> Incoming = new();
        public int Payload = 20;

        public override void OnConnectionStateChange(BluetoothGatt? gatt, [GeneratedEnum] GattStatus status, [GeneratedEnum] ProfileState newState)
        {
            if (newState == ProfileState.Connected && status == GattStatus.Success)
            {
                Connected.TrySetResult(true);
                return;
            }
            var err = new ObdException(Tf("BLE-Verbindung getrennt (Status {0}).", (int)status));
            Connected.TrySetException(err);
            Discovered.TrySetException(err);
            DescriptorWritten.TrySetException(err);
            WriteDone?.TrySetException(err);
            Incoming.CompleteAdding(); // StreamTransport merkt "getrennt"
        }

        public override void OnMtuChanged(BluetoothGatt? gatt, int mtu, [GeneratedEnum] GattStatus status)
        {
            if (status == GattStatus.Success) Payload = Math.Max(20, mtu - 3);
            Mtu.TrySetResult(mtu);
        }

        public override void OnServicesDiscovered(BluetoothGatt? gatt, [GeneratedEnum] GattStatus status)
        {
            if (status == GattStatus.Success) Discovered.TrySetResult(true);
            else Discovered.TrySetException(new ObdException(Tf("BLE-Dienste: Fehler {0}", (int)status)));
        }

        public override void OnDescriptorWrite(BluetoothGatt? gatt, BluetoothGattDescriptor? descriptor, [GeneratedEnum] GattStatus status)
            => DescriptorWritten.TrySetResult(status == GattStatus.Success);

        public override void OnCharacteristicWrite(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic, [GeneratedEnum] GattStatus status)
            => WriteDone?.TrySetResult(status == GattStatus.Success);

        // Android 13+: Wert kommt als Parameter
        public override void OnCharacteristicChanged(BluetoothGatt gatt, BluetoothGattCharacteristic characteristic, byte[] value)
            => Add(value);

        // bis Android 12
        public override void OnCharacteristicChanged(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33)) return; // kommt dort über die neue Variante
#pragma warning disable CA1422
            Add(characteristic?.GetValue());
#pragma warning restore CA1422
        }

        private void Add(byte[]? data)
        {
            if (data is null || data.Length == 0 || Incoming.IsAddingCompleted) return;
            try { Incoming.Add((byte[])data.Clone()); } catch (InvalidOperationException) { }
        }
    }

    // ---------------------------------------------------------------- Streams für StreamTransport

    /// <summary>Liest die per Benachrichtigung eingegangenen Pakete (blockierend).</summary>
    private sealed class QueueReadStream(BlockingCollection<byte[]> q) : Stream
    {
        private byte[] _pending = [];
        private int _pos;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= _pending.Length)
            {
                try { _pending = q.Take(); } catch (InvalidOperationException) { return 0; }
                _pos = 0;
            }
            int n = Math.Min(count, _pending.Length - _pos);
            Array.Copy(_pending, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (!q.IsAddingCompleted) q.CompleteAdding();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => 0;
        public override void SetLength(long v) { }
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    /// <summary>Schreibt in Paketen der ausgehandelten Größe und wartet jeweils auf die Bestätigung.</summary>
    private sealed class GattWriteStream(BluetoothGatt gatt, BluetoothGattCharacteristic ch, GattCb cb) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            bool withResponse = (ch.Properties & GattProperty.Write) != 0;
            var writeType = withResponse ? GattWriteType.Default : GattWriteType.NoResponse;
            for (int i = 0; i < count; i += cb.Payload)
            {
                var chunk = buffer.AsSpan(offset + i, Math.Min(cb.Payload, count - i)).ToArray();
                cb.WriteDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool started;
                if (OperatingSystem.IsAndroidVersionAtLeast(33))
                    started = gatt.WriteCharacteristic(ch, chunk, (int)writeType) == 0;
                else
                {
#pragma warning disable CA1422
                    ch.WriteType = writeType;
                    ch.SetValue(chunk);
                    started = gatt.WriteCharacteristic(ch);
#pragma warning restore CA1422
                }
                if (!started) throw new ObdException(T("BLE: Schreiben nicht möglich (Verbindung getrennt?)."));
                bool ok;
                try { ok = cb.WriteDone.Task.Wait(TimeSpan.FromSeconds(3)) && cb.WriteDone.Task.Result; }
                catch (AggregateException) { ok = false; }
                if (!ok) throw new ObdException(T("BLE: Schreiben nicht bestätigt."));
            }
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => 0;
        public override void SetLength(long v) { }
    }
}
