using System.Text;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Core;

/// <summary>
/// Transport auf Basis zweier Streams (z. B. Bluetooth-RFCOMM-Socket).
/// Ein Hintergrund-Thread liest blockierend, damit Timeouts zuverlässig funktionieren
/// (blockierende Java-Streams lassen sich nicht per CancellationToken abbrechen).
/// </summary>
public class StreamTransport : IObdTransport
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly Action? _onDispose;
    private readonly object _gate = new();
    private readonly StringBuilder _rx = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Thread _reader;
    private volatile bool _closed;
    public bool IsClosed => _closed;
    private Exception? _readerError;

    public StreamTransport(Stream input, Stream output, Action? onDispose = null)
    {
        _input = input;
        _output = output;
        _onDispose = onDispose;
        _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "ELM-Reader" };
        _reader.Start();
    }

    private void ReaderLoop()
    {
        var buf = new byte[512];
        try
        {
            while (!_closed)
            {
                int n = _input.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                lock (_gate) _rx.Append(Encoding.ASCII.GetString(buf, 0, n));
                _signal.Release();
            }
        }
        catch (Exception ex) when (!_closed)
        {
            _readerError = ex;
        }
        catch
        {
            // beim Schließen erwartet
        }
        finally
        {
            _closed = true;
            _signal.Release();
        }
    }

    public Task WriteAsync(string text, CancellationToken ct)
    {
        ThrowIfClosed();
        // Liegengebliebene Reste einer vorherigen (z. B. abgelaufenen) Antwort verwerfen
        lock (_gate) _rx.Clear();
        var bytes = Encoding.ASCII.GetBytes(text);
        return Task.Run(() =>
        {
            _output.Write(bytes, 0, bytes.Length);
            _output.Flush();
        }, ct);
    }

    public async Task<string> ReadUntilPromptAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            lock (_gate)
            {
                var s = _rx.ToString();
                int i = s.IndexOf('>');
                if (i >= 0)
                {
                    _rx.Remove(0, i + 1);
                    return s[..i];
                }
            }
            ThrowIfClosed();
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
                throw new TimeoutException(T("Keine Antwort vom Adapter (Timeout)."));
            await _signal.WaitAsync(remaining, ct).ConfigureAwait(false);
        }
    }

    public async Task<string> ReadForAsync(TimeSpan duration, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + duration;
        while (true)
        {
            lock (_gate)
            {
                if (_rx.ToString().Contains('>')) break; // Adapter hat selbst aufgehört (z. B. BUFFER FULL)
            }
            ThrowIfClosed();
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) break;
            await _signal.WaitAsync(remaining, ct).ConfigureAwait(false);
        }
        lock (_gate)
        {
            var s = _rx.ToString();
            _rx.Clear();
            return s;
        }
    }

    private void ThrowIfClosed()
    {
        if (_closed)
            throw new ObdException(T("Verbindung zum Adapter getrennt.")
                + (_readerError is null ? "" : " " + _readerError.Message));
    }

    public ValueTask DisposeAsync()
    {
        _closed = true;
        try { _input.Dispose(); } catch { }
        try { _output.Dispose(); } catch { }
        try { _onDispose?.Invoke(); } catch { }
        _signal.Release();
        return ValueTask.CompletedTask;
    }
}
