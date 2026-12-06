using System.Globalization;
using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Car.App;
using AndroidX.Car.App.Model;
using AndroidX.Car.App.Validation;
using AndroidX.Lifecycle;
using MiiBmsReader.Core;
using CarAction = AndroidX.Car.App.Model.Action;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Platform;

/// <summary>
/// Android-Auto-Einstieg (Car App Library). Android Auto erlaubt nur feste Vorlagen;
/// die App erscheint in der Kategorie "IOT". Eigene Zeichnungen (Diagramme, Karte) sind dort nicht möglich.
/// Ohne Play-Store-Freigabe nur mit Android Auto → Entwicklereinstellungen → "Unbekannte Quellen".
/// Debug-Builds lassen jeden Host zu (Desktop Head Unit), Release-Builds nur die Google-Hosts.
/// </summary>
[Service(Exported = true, Label = "UpMiiGo")]
[IntentFilter(["androidx.car.app.CarAppService"], Categories = ["androidx.car.app.category.IOT"])]
public sealed class UpMiiGoCarAppService : CarAppService
{
    public override HostValidator CreateHostValidator()
    {
#if DEBUG
        // Entwicklung: jeden Host zulassen (Desktop Head Unit zum Testen)
        return HostValidator.AllowAllHostsValidator!;
#else
        // Release: nur die offiziellen Android-Auto-Hosts von Google (Liste aus der Car App Library).
        // AllowAllHostsValidator ist laut Google nur zum Testen gedacht.
        int list = Resources!.GetIdentifier("hosts_allowlist_sample", "array", PackageName);
        if (list == 0) return HostValidator.AllowAllHostsValidator!; // sollte nie passieren
        return new HostValidator.Builder(ApplicationContext!).AddAllowedHosts(list)!.Build()!;
#endif
    }

    public override Session OnCreateSession() => new UpMiiGoCarSession();
}

internal sealed class UpMiiGoCarSession : Session
{
    public override Screen OnCreateScreen(Intent? intent)
    {
        AppLanguage.Apply(CarContext!);
        return new BatteryCarScreen(CarContext!);
    }
}

/// <summary>
/// Akku-Übersicht im Auto: wichtigste Werte als Liste, Aktionen Verbinden/Trennen.
/// Ist das Auto verbunden, werden die Werte alle 2 s gelesen, solange der Bildschirm sichtbar ist.
/// </summary>
internal sealed class BatteryCarScreen : Screen
{
    private static CultureInfo De => MiiBmsReader.Core.Loc.Culture;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private readonly Handler _main = new(Looper.MainLooper!);
    private CancellationTokenSource? _loop;
    private bool _busy;
    private string? _message;

    public BatteryCarScreen(CarContext ctx) : base(ctx)
    {
        Lifecycle!.AddObserver(new LifecycleWatcher(OnLifecycle));
        AppSession.ConnectionChanged += Refresh;
        AppSession.RecordingStateChanged += Refresh;
    }

    private void OnLifecycle(Lifecycle.Event e)
    {
        if (e == Lifecycle.Event.OnStart) StartLoop();
        else if (e == Lifecycle.Event.OnStop) StopLoop();
        else if (e == Lifecycle.Event.OnDestroy)
        {
            StopLoop();
            AppSession.ConnectionChanged -= Refresh;
            AppSession.RecordingStateChanged -= Refresh;
        }
    }

    private CarContext Ctx => CarContext!;

    private void Refresh() => _main.Post(Invalidate);

    // ---------------------------------------------------------------- Vorlage

    public override ITemplate OnGetTemplate()
    {
        var s = AppSession.Snapshot;
        bool connected = AppSession.Elm is not null;

        var list = new ItemList.Builder();
        if (!connected)
        {
            list.SetNoItemsMessage(_message ?? T("Nicht verbunden. Tippe auf „Verbinden“."));
        }
        else
        {
            list.AddItem(Row(T("Ladestand"),
                Tf("{0} % Anzeige · {1} % absolut", N(s.SocDisplay, "0"), N(s.SocAbsolute, "0.0"))));
            list.AddItem(Row(T("Leistung"),
                Tf("{0} kW · {1} V · {2} A", N(s.PowerKw, "0.0"), N(s.PackVoltage, "0"), N(s.PackCurrent, "0.0"))));
            list.AddItem(Row(T("Zellen"),
                Tf("min {0} V · max {1} V · Δ {2} mV", N(s.CellVoltageMin, "0.000"), N(s.CellVoltageMax, "0.000"), N(s.CellVoltageDelta * 1000, "0"))));
            list.AddItem(Row(T("Akkutemperatur"), $"{N(s.PackTemp, "0.0")} °C"));
            list.AddItem(Row(T("SOH (Schätzung)"), SohText()));
            var rec = AppSession.IsRecording && AppSession.CurrentRecording is { } m
                ? Tf("Aufzeichnung läuft · {0} km · {1} Punkte", m.EffectiveDistanceKm.ToString("0.0", De), m.SampleCount)
                : (_message ?? T("Live-Werte alle 2 s"));
            list.AddItem(Row(T("Status"), rec));
        }

        var strip = new ActionStrip.Builder()
            .AddAction(new CarAction.Builder()
                .SetTitle(connected ? T("Trennen") : T("Verbinden"))!
                .SetOnClickListener(new Click(() => _ = ToggleConnectionAsync()))!
                .Build()!)!
            .Build()!;

        // Header-API erst ab Car-API 7; die älteren Methoden laufen auf allen Android-Auto-Versionen
#pragma warning disable CS0618
        return new ListTemplate.Builder()
            .SetTitle(T("UpMiiGo – Akku"))!
            .SetHeaderAction(CarAction.AppIcon!)!
            .SetActionStrip(strip)!
            .SetLoading(_busy && !connected)!
            .Let(b => _busy && !connected ? b : b.SetSingleList(list.Build()!)!)
            .Build()!;
#pragma warning restore CS0618
    }

    private static Row Row(string title, string text) =>
        new Row.Builder().SetTitle(title)!.AddText(text)!.Build()!;

    private static string N(double? v, string f) => v?.ToString(f, De) ?? "–";

    private string SohText()
    {
        try
        {
            var r = SohCalculator.Compute(AppSession.Soh(Ctx).Load(), AppSession.SohMinDeltaSoc);
            if (r.SohPercent is not null) return SohCalculator.Format(r);
            return r.BmsSohPercent is { } b ? Tf("BMS meldet {0} %", b.ToString("0", De)) : T("noch keine Daten");
        }
        catch (Exception)
        {
            return "–";
        }
    }

    // ---------------------------------------------------------------- Verbinden

    private async Task ToggleConnectionAsync()
    {
        if (_busy) return;
        if (AppSession.Elm is { } elm)
        {
            if (AppSession.IsRecording)
            {
                await AppSession.StopRecordingAsync();
                RecordingService.Stop(Ctx);
            }
            StopLoop();
            await AppSession.CaptureSohPointAsync(Ctx, T("Trennen"));
            AppSession.SetConnection(null);
            try { await elm.DisposeAsync(); } catch { }
            _message = T("Getrennt.");
            Refresh();
            return;
        }

        _busy = true;
        _message = T("Verbinde …");
        Refresh();
        try
        {
            _message = await ConnectAsync();
        }
        catch (Exception ex)
        {
            _message = T("Fehler: ") + ex.Message;
        }
        finally
        {
            _busy = false;
            Refresh();
        }
        if (AppSession.Elm is not null) StartLoop();
    }

    private async Task<string> ConnectAsync()
    {
        var ctx = Ctx;
        if (OperatingSystem.IsAndroidVersionAtLeast(31)
            && ctx.CheckSelfPermission(Android.Manifest.Permission.BluetoothConnect) != Permission.Granted)
            return T("Bluetooth-Berechtigung fehlt. Bitte die App einmal am Handy öffnen.");

        var adapter = ((BluetoothManager?)ctx.GetSystemService(Context.BluetoothService))?.Adapter;
        if (adapter is null || !adapter.IsEnabled) return T("Bluetooth ist aus.");

        AppSession.LoadSettings(ctx);
        var device = AdapterConnector.Stored(adapter, AppSession.AdapterKind);
        if (device is null)
        {
            var obd = AdapterConnector.BondedClassic(adapter).Where(c => c.LooksLikeObd).ToList();
            device = obd.Count == 1 ? obd[0] : null;
        }
        if (device is null) return T("Kein Adapter gespeichert. Bitte einmal am Handy verbinden.");

        // Hintergrundprüfung (SOH) belegt den Adapter evtl. gerade kurz
        for (int i = 0; i < 60 && AppSession.SohJobBusy; i++) await Task.Delay(500);

        var transport = await AdapterConnector.ConnectAsync(ctx, device);
        var elm = new Elm327Client(transport);
        try
        {
            await elm.InitializeAsync();
        }
        catch
        {
            await elm.DisposeAsync();
            throw;
        }
        AppSession.SetConnection(elm);
        try { await AppSession.Reader!.ReadVehicleInfoAsync(AppSession.Snapshot); } catch (Exception) { }
        await AppSession.CaptureSohPointAsync(ctx, T("Verbinden"));
        return Tf("Verbunden mit {0}", device.Name);
    }

    // ---------------------------------------------------------------- Live-Werte

    private void StartLoop()
    {
        if (_loop is not null || AppSession.Elm is null) return;
        var cts = new CancellationTokenSource();
        _loop = cts;
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested && AppSession.Reader is { } reader)
            {
                try
                {
                    // Während einer Aufzeichnung liest der Aufzeichnungsdienst ohnehin mit
                    if (AppSession.IsIMiev && AppSession.Elm is { } ie)
                        await new IMievReader(ie).ReadAsync(AppSession.Snapshot, cells: false, cts.Token);
                    else if (!AppSession.IsRecording) await reader.ReadSummaryAsync(AppSession.Snapshot, cts.Token);
                    _message = null;
                }
                catch (System.OperationCanceledException) { break; }
                catch (Exception ex) when (ex is ObdException or TimeoutException)
                {
                    _message = T("Lesefehler: ") + ex.Message;
                }
                Refresh();
                try { await Task.Delay(Interval, cts.Token); } catch (System.OperationCanceledException) { break; }
            }
        });
    }

    private void StopLoop()
    {
        _loop?.Cancel();
        _loop = null;
    }

    // ---------------------------------------------------------------- Hilfsklassen

    private sealed class Click(System.Action onClick) : Java.Lang.Object, IOnClickListener
    {
        public void OnClick() => onClick();
    }

    private sealed class LifecycleWatcher(Action<Lifecycle.Event> onEvent) : Java.Lang.Object, ILifecycleEventObserver
    {
        public void OnStateChanged(ILifecycleOwner source, Lifecycle.Event e) => onEvent(e);
    }
}

internal static class BuilderExtensions
{
    public static T Let<T>(this T value, Func<T, T> f) => f(value);
}
