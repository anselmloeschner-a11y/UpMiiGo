using Android.Bluetooth;
using MiiBmsReader.Core;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Bluetooth Classic (SPP/RFCOMM) – das Profil des OBDLink LX.
/// Der Adapter muss vorher in den Android-Einstellungen gekoppelt sein
/// (Pair-Taste am OBDLink LX drücken).
/// </summary>
public static class BluetoothSppTransport
{
    private static readonly Java.Util.UUID SppUuid =
        Java.Util.UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;

    public static async Task<IObdTransport> ConnectAsync(BluetoothDevice device, CancellationToken ct = default)
    {
        var socket = device.CreateRfcommSocketToServiceRecord(SppUuid)
                     ?? throw new ObdException(T("RFCOMM-Socket konnte nicht erstellt werden."));
        // socket.Connect() blockiert und kennt kein CancellationToken. Abbrechen (z. B. Zeitlimit beim
        // automatischen Neuverbinden) schließt den Socket, dann bricht Connect() mit einer IOException ab.
        // Ohne das konnte ein hängender Verbindungsaufbau das Neuverbinden für immer blockieren.
        using (ct.Register(() => { try { socket.Close(); } catch { } }))
        {
            try
            {
                await Task.Run(socket.Connect);
            }
            catch (Java.IO.IOException ex)
            {
                try { socket.Close(); } catch { }
                ct.ThrowIfCancellationRequested();
                throw new ObdException(Tf("Verbindung zu {0} fehlgeschlagen: {1}", device.Name, ex.Message));
            }
        }
        if (ct.IsCancellationRequested)
        {
            try { socket.Close(); } catch { }
            ct.ThrowIfCancellationRequested();
        }

        return new StreamTransport(
            socket.InputStream ?? throw new ObdException(T("Kein InputStream")),
            socket.OutputStream ?? throw new ObdException(T("Kein OutputStream")),
            onDispose: () => socket.Close());
    }
}
