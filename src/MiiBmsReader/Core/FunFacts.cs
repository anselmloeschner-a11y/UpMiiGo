using static MiiBmsReader.Core.Loc;
namespace MiiBmsReader.Core;

/// <summary>Ein Fun Fact: Symbol (Emoji) und Text.</summary>
public sealed record FunFact(string Icon, string Text);

/// <summary>
/// Nerd-Fakten aus echten Fahrzeugdaten: Kilometerstand und Energiezähler des Batteriesteuergeräts.
/// Fakten ohne passende Daten entfallen.
/// </summary>
public static class FunFacts
{
    public const double EarthCircumferenceKm = 40_075;
    public const double MoonDistanceKm = 384_400;
    public const double LightKmPerSecond = 299_792.458;
    public const double LightYearKm = 9.4607e12;
    public const double MarathonKm = 42.195;
    /// <summary>Reifen 165/65 R14: Durchmesser ≈ 570 mm → Abrollumfang ≈ 1,79 m.</summary>
    public const double WheelCircumferenceM = 1.79;
    /// <summary>Nutzbarer Energieinhalt der aktuellen Akku-Variante (32,3 kWh ab 2020, ca. 16,4 kWh bei 18,7 kWh brutto).</summary>
    public static double UsableBatteryKWh => BatteryVariants.Current.UsableKWh;
    public const double SmartphoneChargeKWh = 0.015;
    public const double HouseholdKWhPerYear = 3_500;
    public const double CarMassKg = 1_235;
    /// <summary>Vergleichbarer Benziner (1,0 l, ≈ 5 l/100 km) und 2,37 kg CO₂ je Liter Benzin.</summary>
    public const double PetrolLitersPer100Km = 5;
    public const double Co2KgPerLiter = 2.37;

    public static List<FunFact> Build(double? odometerKm, double? kWhCharged, double? kWhDischarged)
    {
        var c = Loc.Culture;
        var list = new List<FunFact>();

        if (odometerKm is { } km && km > 0)
        {
            list.Add(new("🌍", Tf("Du hast die Erde schon {0}-mal umrundet.", (km / EarthCircumferenceKm).ToString("N2", c))));
            list.Add(km < MoonDistanceKm
                ? new("🌙", Tf("Du hast {0} % der Strecke bis zum Mond geschafft.", (km / MoonDistanceKm * 100).ToString("N1", c)))
                : new("🌙", Tf("Damit wärst du schon {0}-mal bis zum Mond gefahren.", (km / MoonDistanceKm).ToString("N2", c))));
            double ls = km / LightKmPerSecond;
            list.Add(new("✨", Tf("Licht bräuchte für deine Strecke nur {0} Sekunden. Du bist {1} Lichtjahre weit gefahren.",
                ls.ToString("N3", c), Tiny(km / LightYearKm, c))));
            list.Add(new("🏃", Tf("Das entspricht {0} Marathonläufen.", (km / MarathonKm).ToString("N0", c))));
            list.Add(new("🛞", Tf("Jedes Rad hat sich rund {0} Millionen Mal gedreht.",
                (km * 1000 / WheelCircumferenceM / 1e6).ToString("N1", c))));
            double liters = km * PetrolLitersPer100Km / 100;
            list.Add(new("⛽", Tf("Ein vergleichbarer Benziner hätte dafür rund {0} Liter Benzin verbrannt.", liters.ToString("N0", c))));
            list.Add(new("🌱", Tf("Das sind etwa {0} t CO₂, die nicht aus deinem Auspuff kamen.",
                (liters * Co2KgPerLiter / 1000).ToString("N1", c))));
        }

        if (kWhDischarged is { } dis && dis > 0)
            list.Add(new("🔋", Tf("Dein Akku hat {0} volle Ladungen abgegeben (je {1} kWh).",
                (dis / UsableBatteryKWh).ToString("N0", c), UsableBatteryKWh.ToString("N1", c))));

        if (kWhCharged is { } ch && ch > 0)
        {
            list.Add(new("📱", Tf("Mit deiner geladenen Energie könntest du ein Smartphone {0}-mal aufladen.",
                (ch / SmartphoneChargeKWh).ToString("N0", c))));
            list.Add(new("🏠", Tf("Sie würde einen Haushalt {0} Jahre lang mit Strom versorgen.",
                (ch / HouseholdKWhPerYear).ToString("N1", c))));
            double heightKm = ch * 3.6e6 / (CarMassKg * 9.81) / 1000;
            list.Add(new("🚀", heightKm > 100
                ? Tf("Damit ließe sich dein Auto {0} km senkrecht hochheben, weit über die Grenze zum Weltall.", heightKm.ToString("N0", c))
                : Tf("Damit ließe sich dein Auto {0} km senkrecht hochheben.", heightKm.ToString("N0", c))));
        }
        return list;
    }

    /// <summary>Sehr kleine Zahl mit zwei gültigen Stellen, ohne Exponentenschreibweise (z. B. 0,0000000053).</summary>
    public static string Tiny(double x, IFormatProvider c)
    {
        if (x <= 0) return 0.ToString(c);
        int dec = Math.Clamp((int)Math.Ceiling(-Math.Log10(x)) + 1, 0, 20);
        return x.ToString("F" + dec, c);
    }
}
