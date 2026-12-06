using Android.Graphics;
using Android.Views;
using MiiBmsReader.Core;
using MiiBmsReader.Platform;
using Orientation = Android.Widget.Orientation;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader;

/// <summary>
/// Statusleiste unter dem Titel: zeigt immer den Verbindungszustand.
/// Rot = nicht verbunden, Orange = Verbindungsaufbau, Grün = verbunden, Gelb = Verbindungsaussetzer.
/// Feste, kräftige Farben – in hellem und dunklem Design gleich gut lesbar.
/// </summary>
public partial class MainActivity
{
    private enum LinkState { Disconnected, Connecting, Connected, Unstable }

    /// <summary>Zeitraum, in dem Aussetzer die Leiste gelb färben.</summary>
    private static readonly TimeSpan UnstableWindow = TimeSpan.FromMinutes(2);

    private static readonly Color LinkRed = Color.Rgb(0xC6, 0x28, 0x28);
    private static readonly Color LinkOrange = Color.Rgb(0xE6, 0x5C, 0x00);
    private static readonly Color LinkGreen = Color.Rgb(0x2E, 0x7D, 0x32);
    private static readonly Color LinkYellow = Color.Rgb(0xF9, 0xC0, 0x2D);

    private LinearLayout _linkBar = null!;
    private TextView _linkDot = null!;
    private TextView _linkText = null!;
    private volatile bool _connecting;
    private string? _connectingTo;
    private int _linkTickGen;

    private View BuildLinkBar()
    {
        _linkBar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _linkBar.SetGravity(GravityFlags.CenterVertical);
        _linkBar.SetPadding(Dp(16), Dp(7), Dp(16), Dp(7));

        _linkDot = UiTheme.Text(this, 14, Color.White, bold: true);
        _linkDot.Text = "●";
        _linkBar.AddView(_linkDot, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            RightMargin = Dp(8)
        });

        _linkText = UiTheme.Text(this, 13, Color.White, bold: true);
        _linkText.SetMaxLines(2);
        _linkBar.AddView(_linkText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        // Während des automatischen Neuverbindens: Tippen startet den nächsten Versuch sofort
        _linkBar.Click += (_, _) =>
        {
            if (_elm is null && (AppSession.Reconnecting || AppSession.LinkLostUtc is not null))
            {
                AppSession.ReconnectNow();
                RenderLinkBar();
            }
        };

        RenderLinkBar();
        return _linkBar;
    }

    /// <summary>Jede Sekunde neu bewerten (Aussetzer altern aus, Aufzeichnung startet im Hintergrund …).</summary>
    private void StartLinkTicker()
    {
        // Neuaufbau der Oberfläche (Design-Wechsel) startet einen neuen Takt, der alte endet
        int gen = ++_linkTickGen;
        var bar = _linkBar;
        void Tick()
        {
            if (gen != _linkTickGen || IsDestroyed) return;
            // Sicherheitsnetz: Überwachung läuft, tote Verbindung wird abgebaut, nach Abriss wird neu verbunden
            try { AppSession.EnsureLinkWatch(); } catch (Exception) { }
            RenderLinkBar();
            bar.PostDelayed(Tick, 1000);
        }
        bar.PostDelayed(Tick, 1000);
    }

    private int _connectDepth; // Suche und Verbindungsversuch können verschachtelt laufen

    private void SetConnecting(bool on, string? target = null)
    {
        int depth = Interlocked.Add(ref _connectDepth, on ? 1 : -1);
        _connecting = depth > 0;
        if (on && target is not null) _connectingTo = target;
        else if (!on) _connectingTo = null;
        RunOnUiThread(RenderLinkBar);
    }

    private LinkState CurrentLinkState(out string text)
    {
        var elm = _elm;
        if (_connecting && elm is null)
        {
            text = _connectingTo is { } dev ? Tf("Verbindungsaufbau mit {0} …", dev) : T("Verbindungsaufbau läuft …");
            return LinkState.Connecting;
        }
        // Ohne Abriss läuft die Schleife nur im Automatik-Modus (Verbinden beim Öffnen der App)
        string lost = AppSession.LinkLostUtc is { } lu ? Tf("Verbindung verloren um {0:HH:mm:ss}", lu.ToLocalTime()) : T("Automatik-Modus");
        if (elm is null && (AppSession.Reconnecting || AppSession.ReconnectBusy))
        {
            // Countdown bis zum nächsten Versuch, sonst der laufende Versuch
            text = AppSession.NextReconnectUtc is { } next && next > DateTime.UtcNow
                ? lost + Tf(" · Versuch {0} in {1} s", AppSession.ReconnectAttempt + 1,
                                Math.Ceiling((next - DateTime.UtcNow).TotalSeconds))
                       + T(" · Tippen = sofort")
                : lost + Tf(" · verbinde neu (Versuch {0}) …", Math.Max(1, AppSession.ReconnectAttempt));
            return LinkState.Connecting;
        }
        if (elm is null && AppSession.LinkLostUtc is not null)
        {
            // Automatisches Neuverbinden pausiert (App war lange im Hintergrund) – startet beim nächsten Takt wieder
            text = lost + T(" · Tippen = neu verbinden");
            return LinkState.Disconnected;
        }
        if (elm is null)
        {
            text = AppSession.ChargeBackground || AppSession.AutoTrip
                ? T("Nicht verbunden · Hintergrunddienst prüft jede Minute")
                : T("Nicht verbunden · Tippe auf „Verbinden“");
            return LinkState.Disconnected;
        }

        string extra = AppSession.IsRecording ? T(" · Aufzeichnung läuft")
                     : AppSession.IsChargeLogging ? T(" · Ladevorgang wird aufgezeichnet")
                     : "";
        if (elm.IsLinkDead)
        {
            // Nur kurz sichtbar: die Überwachung baut die tote Verbindung ab und verbindet automatisch neu
            var since = elm.FirstLinkErrorUtc ?? elm.PendingSinceUtc ?? elm.LastLinkErrorUtc ?? DateTime.UtcNow;
            text = Tf("Adapter antwortet nicht (seit {0:HH:mm:ss}) – Verbindung unterbrochen", since.ToLocalTime())
                   + T(" · Neuverbindung startet gleich") + extra;
            return LinkState.Unstable;
        }
        int errs = elm.LinkErrorsWithin(UnstableWindow);
        if (errs > 0)
        {
            text = (errs == 1
                ? T("Verbindung instabil · 1 Aussetzer in den letzten 2 Minuten")
                : Tf("Verbindung instabil · {0} Aussetzer in den letzten 2 Minuten", errs)) + extra;
            return LinkState.Unstable;
        }
        string name = AppSession.AdapterName ?? elm.AdapterInfo ?? T("Adapter");
        text = (AppSession.ConnectionOwnedByBackground
            ? Tf("Verbunden mit {0} (Hintergrund)", name)
            : Tf("Verbunden mit {0}", name)) + extra;
        return LinkState.Connected;
    }

    private void RenderLinkBar()
    {
        if (_linkBar is null) return;
        var state = CurrentLinkState(out var text);
        var (bg, fg) = state switch
        {
            LinkState.Connecting => (LinkOrange, Color.White),
            LinkState.Connected => (LinkGreen, Color.White),
            LinkState.Unstable => (LinkYellow, Color.Rgb(0x21, 0x21, 0x21)),
            _ => (LinkRed, Color.White),
        };
        _linkBar.SetBackgroundColor(bg);
        _linkDot.SetTextColor(fg);
        _linkText.SetTextColor(fg);
        _linkText.Text = text;
        _linkBar.ContentDescription = text;
    }
}
