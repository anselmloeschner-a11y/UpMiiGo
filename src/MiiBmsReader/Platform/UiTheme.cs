using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using Orientation = Android.Widget.Orientation;

namespace MiiBmsReader.Platform;

/// <summary>
/// Farben und Hilfsfunktionen. Hell oder dunkel (einstellbar, Standard: wie System) und mit wählbarer
/// Akzentfarbe. Alles im Code, damit keine XML-Ressourcen nötig sind. <see cref="Init"/> wird beim Start
/// der Activity aufgerufen; nach einer Änderung baut sich die Activity neu auf.
/// </summary>
public static class UiTheme
{
    public enum Mode { System, Light, Dark }

    /// <summary>Akzentfarben: Name, Ton für helles Design (auch App-Leiste), Ton für dunkles Design.</summary>
    public static readonly (string Name, Color Light, Color Dark)[] Accents =
    [
        ("Blau",    Color.Rgb(0x15, 0x65, 0xC0), Color.Rgb(0x64, 0xB5, 0xF6)),
        ("Petrol",  Color.Rgb(0x00, 0x7C, 0x89), Color.Rgb(0x4D, 0xD0, 0xE1)),
        ("Grün",    Color.Rgb(0x2E, 0x7D, 0x32), Color.Rgb(0x81, 0xC7, 0x84)),
        ("Violett", Color.Rgb(0x6A, 0x1B, 0x9A), Color.Rgb(0xCE, 0x93, 0xD8)),
        ("Orange",  Color.Rgb(0xD8, 0x43, 0x15), Color.Rgb(0xFF, 0xAB, 0x91)),
        ("Grau",    Color.Rgb(0x45, 0x5A, 0x64), Color.Rgb(0xB0, 0xBE, 0xC5)),
    ];

    private const string Prefs = "upmiigo";
    public static Mode ThemeMode { get; private set; } = Mode.System;
    public static int AccentIndex { get; private set; }
    public static bool IsDark { get; private set; }

    // Grundfarben (werden von Init gesetzt; Startwerte = helles Design, Blau)
    /// <summary>Akzentfarbe für Text, Rahmen, Linien und gefüllte Flächen.</summary>
    public static Color Primary { get; private set; } = Color.Rgb(0x15, 0x65, 0xC0);
    /// <summary>Text/Symbole auf einer mit <see cref="Primary"/> gefüllten Fläche.</summary>
    public static Color OnPrimary { get; private set; } = Color.White;
    /// <summary>App-Leiste (immer kräftiger Akzentton, weiße Schrift).</summary>
    public static Color AppBar { get; private set; } = Color.Rgb(0x15, 0x65, 0xC0);
    public static Color PrimaryDark { get; private set; } = Color.Rgb(0x0D, 0x47, 0xA1); // Statusleiste
    public static Color PrimarySoft { get; private set; } = Color.Rgb(0xE3, 0xF2, 0xFD);
    public static Color Background { get; private set; } = Color.Rgb(0xF4, 0xF7, 0xFB);
    public static Color Surface { get; private set; } = Color.White;
    public static Color Outline { get; private set; } = Color.Rgb(0xDD, 0xE3, 0xEA);
    public static Color TextPrimary { get; private set; } = Color.Rgb(0x1A, 0x24, 0x33);
    public static Color TextSecondary { get; private set; } = Color.Rgb(0x60, 0x6F, 0x80);

    // Diagramm / Markierungen
    public static Color Bar { get; private set; } = Color.Rgb(0x90, 0xCA, 0xF9);
    public static Color MaxMark { get; private set; } = Color.Rgb(0xE5, 0x39, 0x35); // Rot
    public static Color MinMark { get; private set; } = Color.Rgb(0xF5, 0x7C, 0x00); // Orange
    public static Color Good { get; private set; } = Color.Rgb(0x2E, 0x7D, 0x32);
    public static Color Warn { get; private set; } = Color.Rgb(0xEF, 0x6C, 0x00);
    public static Color Bad { get; private set; } = Color.Rgb(0xC6, 0x28, 0x28);
    /// <summary>Hintergrund für Hinweis-/Warnkästen.</summary>
    public static Color WarnSoft { get; private set; } = Color.Rgb(0xFF, 0xF3, 0xE0);
    /// <summary>Halbtransparenter Hintergrund für Beschriftungen in Diagrammen.</summary>
    public static Color OverlayBg { get; private set; } = Color.Argb(235, 255, 255, 255);

    /// <summary>Feste helle Farben, z. B. für den Bildexport der Karte (bleibt immer hell).</summary>
    public static (Color Primary, Color Surface, Color Outline, Color TextPrimary, Color TextSecondary) LightColors =>
        (Accents[AccentIndex].Light, Color.White, Color.Rgb(0xDD, 0xE3, 0xEA), Color.Rgb(0x1A, 0x24, 0x33), Color.Rgb(0x60, 0x6F, 0x80));

    /// <summary>Einstellungen lesen und die Farben für Hell/Dunkel + Akzent setzen.</summary>
    public static void Init(Context ctx)
    {
        var p = ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!;
        ThemeMode = (Mode)Math.Clamp(p.GetInt("themeMode", 0), 0, 2);
        AccentIndex = Math.Clamp(p.GetInt("accent", 0), 0, Accents.Length - 1);
        bool systemDark = ((int)(ctx.Resources!.Configuration!.UiMode & UiMode.NightMask)) == (int)UiMode.NightYes;
        IsDark = ThemeMode == Mode.Dark || (ThemeMode == Mode.System && systemDark);

        var acc = Accents[AccentIndex];
        AppBar = acc.Light;
        PrimaryDark = Blend(acc.Light, Color.Black, 0.25);
        if (!IsDark)
        {
            Primary = acc.Light;
            OnPrimary = Color.White;
            Background = Color.Rgb(0xF4, 0xF7, 0xFB);
            Surface = Color.White;
            Outline = Color.Rgb(0xDD, 0xE3, 0xEA);
            TextPrimary = Color.Rgb(0x1A, 0x24, 0x33);
            TextSecondary = Color.Rgb(0x60, 0x6F, 0x80);
            MaxMark = Color.Rgb(0xE5, 0x39, 0x35);
            MinMark = Color.Rgb(0xF5, 0x7C, 0x00);
            Good = Color.Rgb(0x2E, 0x7D, 0x32);
            Warn = Color.Rgb(0xEF, 0x6C, 0x00);
            Bad = Color.Rgb(0xC6, 0x28, 0x28);
            WarnSoft = Color.Rgb(0xFF, 0xF3, 0xE0);
            PrimarySoft = Blend(Surface, Primary, 0.12);
            Bar = Blend(Surface, Primary, 0.45);
            OverlayBg = Color.Argb(235, 255, 255, 255);
        }
        else
        {
            Primary = acc.Dark;
            OnPrimary = Color.Rgb(0x10, 0x14, 0x18);
            Background = Color.Rgb(0x12, 0x14, 0x17);
            Surface = Color.Rgb(0x1E, 0x22, 0x27);
            Outline = Color.Rgb(0x33, 0x3A, 0x43);
            TextPrimary = Color.Rgb(0xE6, 0xEA, 0xF0);
            TextSecondary = Color.Rgb(0x9A, 0xA5, 0xB1);
            MaxMark = Color.Rgb(0xEF, 0x53, 0x50);
            MinMark = Color.Rgb(0xFF, 0xA7, 0x26);
            Good = Color.Rgb(0x81, 0xC7, 0x84);
            Warn = Color.Rgb(0xFF, 0xB7, 0x4D);
            Bad = Color.Rgb(0xEF, 0x9A, 0x9A);
            WarnSoft = Color.Rgb(0x3A, 0x2C, 0x16);
            PrimarySoft = Blend(Surface, Primary, 0.18);
            Bar = Blend(Surface, Primary, 0.55);
            OverlayBg = Color.Argb(235, 0x1E, 0x22, 0x27);
        }
    }

    /// <summary>Design/Akzentfarbe speichern. Danach die Activity neu aufbauen (Recreate).</summary>
    public static void Save(Context ctx, Mode mode, int accent)
    {
        ctx.GetSharedPreferences(Prefs, FileCreationMode.Private)!.Edit()!
            .PutInt("themeMode", (int)mode)!
            .PutInt("accent", Math.Clamp(accent, 0, Accents.Length - 1))!
            .Apply();
    }

    /// <summary>Mischt <paramref name="b"/> zu Anteil <paramref name="f"/> in <paramref name="a"/>.</summary>
    public static Color Blend(Color a, Color b, double f) => Color.Rgb(
        (int)Math.Round(a.R + (b.R - a.R) * f),
        (int)Math.Round(a.G + (b.G - a.G) * f),
        (int)Math.Round(a.B + (b.B - a.B) * f));

    public static Color WithAlpha(Color c, int alpha) => Color.Argb(alpha, c.R, c.G, c.B);

    public static int Dp(Context ctx, float dp) =>
        (int)TypedValue.ApplyDimension(ComplexUnitType.Dip, dp, ctx.Resources!.DisplayMetrics);

    public static GradientDrawable Rounded(Context ctx, Color fill, float radiusDp, Color? stroke = null)
    {
        var d = new GradientDrawable();
        d.SetColor(fill);
        d.SetCornerRadius(Dp(ctx, radiusDp));
        if (stroke is Color s) d.SetStroke(Dp(ctx, 1), s);
        return d;
    }

    /// <summary>Hintergrund mit Ripple-Effekt beim Antippen.</summary>
    public static Drawable Pressable(Context ctx, Color fill, float radiusDp, Color? stroke = null)
    {
        var content = Rounded(ctx, fill, radiusDp, stroke);
        var ripple = ColorStateList.ValueOf(WithAlpha(Primary, 50));
        return new RippleDrawable(ripple, content, null);
    }

    public enum ButtonStyle { Filled, Outlined }

    public static Button StyledButton(Context ctx, string text, ButtonStyle style)
    {
        var b = new Button(ctx) { Text = text };
        b.SetAllCaps(false);
        b.SetTextSize(ComplexUnitType.Sp, 15);
        b.Typeface = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal);
        b.StateListAnimator = null; // kein Material-Schatten
        b.SetMinHeight(Dp(ctx, 44));
        b.SetMinimumHeight(Dp(ctx, 44));
        b.SetPadding(Dp(ctx, 8), 0, Dp(ctx, 8), 0);
        ApplyButtonStyle(b, style);
        return b;
    }

    public static void ApplyButtonStyle(Button b, ButtonStyle style)
    {
        var ctx = b.Context!;
        if (style == ButtonStyle.Filled)
        {
            b.Background = Pressable(ctx, Primary, 22);
            b.SetTextColor(OnPrimary);
        }
        else
        {
            b.Background = Pressable(ctx, Surface, 22, Primary);
            b.SetTextColor(Primary);
        }
    }

    /// <summary>Aktiviert/deaktiviert und blendet dabei sichtbar ab.</summary>
    public static void SetEnabledVisual(View v, bool enabled)
    {
        v.Enabled = enabled;
        v.Alpha = enabled ? 1f : 0.4f;
    }

    public static TextView Text(Context ctx, float sp, Color color, bool bold = false)
    {
        var t = new TextView(ctx);
        t.SetTextSize(ComplexUnitType.Sp, sp);
        t.SetTextColor(color);
        if (bold) t.Typeface = Typeface.Create("sans-serif-medium", TypefaceStyle.Normal);
        return t;
    }

    /// <summary>Karte (Fläche) mit dünnem Rand und abgerundeten Ecken.</summary>
    public static LinearLayout Card(Context ctx)
    {
        var card = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        card.Background = Rounded(ctx, Surface, 14, Outline);
        int p = Dp(ctx, 14);
        card.SetPadding(p, p, p, p);
        return card;
    }

    public static TextView SectionTitle(Context ctx, string text)
    {
        var t = Text(ctx, 13, TextSecondary, bold: true);
        t.Text = text.ToUpperInvariant();
        t.LetterSpacing = 0.06f;
        t.SetPadding(Dp(ctx, 4), Dp(ctx, 18), 0, Dp(ctx, 8));
        return t;
    }
}
