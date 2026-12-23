using System.Text.RegularExpressions;

namespace AgentSharpLib.Context;

/// <summary>
/// What the groups of a call select on, worked out by rule from a persona's own superprompt text, so a persona file has no field for it:
/// its sex from the "(he/him)" or "(she/her)" it states about itself, its time zone from the "Your time zone is ..." sentence, and the
/// region (Canada, the USA, Europe, Asia, Africa, Central America or South America) from that time zone. A persona whose text says nothing is in no such group.
/// </summary>
public static partial class PersonaTraits
{
    public const string Male = "male", Female = "female";

    [GeneratedRegex(@"\((he/him|she/her)\)")]
    private static partial Regex SexMarker();

    [GeneratedRegex(@"Your time zone is (?:[A-Za-z ]+ time \()?([A-Za-z_]+(?:/[A-Za-z0-9_+-]+)+)")]
    private static partial Regex ZoneSentence();

    /// <summary>"male" or "female": the first "(he/him)" or "(she/her)" in the persona's prompt, or null if it has neither.</summary>
    public static string? Sex(Persona persona) => SexMarker().Match(persona.Prompt) is { Success: true } m
        ? m.Groups[1].Value == "he/him" ? Male : Female
        : null;

    /// <summary>The IANA time zone the prompt states ("Your time zone is Alberta time (America/Edmonton)."), or null.</summary>
    public static string? TimeZone(Persona persona) => ZoneSentence().Match(persona.Prompt) is { Success: true } m ? m.Groups[1].Value : null;

    // The zones of each country, by IANA name. A zone in none of them (Mexico City, say) puts its persona in no region group.
    private static readonly HashSet<string> CanadianZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "America/St_Johns", "America/Halifax", "America/Moncton", "America/Glace_Bay", "America/Goose_Bay", "America/Toronto", "America/Montreal",
        "America/Nipigon", "America/Thunder_Bay", "America/Iqaluit", "America/Winnipeg", "America/Rainy_River", "America/Regina", "America/Swift_Current",
        "America/Edmonton", "America/Cambridge_Bay", "America/Yellowknife", "America/Inuvik", "America/Vancouver", "America/Dawson_Creek",
        "America/Fort_Nelson", "America/Whitehorse", "America/Dawson", "America/Rankin_Inlet", "America/Resolute", "America/Pangnirtung",
    };

    private static readonly HashSet<string> AmericanZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "America/New_York", "America/Detroit", "America/Kentucky/Louisville", "America/Kentucky/Monticello", "America/Indiana/Indianapolis",
        "America/Indiana/Vincennes", "America/Indiana/Winamac", "America/Indiana/Marengo", "America/Indiana/Petersburg", "America/Indiana/Vevay",
        "America/Chicago", "America/Indiana/Tell_City", "America/Indiana/Knox", "America/Menominee", "America/North_Dakota/Center",
        "America/North_Dakota/New_Salem", "America/North_Dakota/Beulah", "America/Denver", "America/Boise", "America/Phoenix",
        "America/Los_Angeles", "America/Anchorage", "America/Juneau", "America/Sitka", "America/Metlakatla", "America/Yakutat", "America/Nome",
        "America/Adak", "Pacific/Honolulu",
    };

    // Central America is the seven countries between Mexico and Colombia; Mexico is North America and is in no group of its own.
    private static readonly HashSet<string> CentralAmericanZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "America/Belize", "America/Costa_Rica", "America/El_Salvador", "America/Guatemala", "America/Tegucigalpa", "America/Managua", "America/Panama",
    };

    private static readonly HashSet<string> SouthAmericanZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "America/Bogota", "America/Lima", "America/Caracas", "America/Santiago", "America/Punta_Arenas", "America/La_Paz", "America/Montevideo",
        "America/Asuncion", "America/Guayaquil", "America/Guyana", "America/Paramaribo", "America/Cayenne", "Atlantic/Stanley", "Pacific/Galapagos",
        "America/Buenos_Aires", "America/Argentina/Buenos_Aires", "America/Argentina/Cordoba", "America/Argentina/Salta", "America/Argentina/Jujuy",
        "America/Argentina/Tucuman", "America/Argentina/Catamarca", "America/Argentina/La_Rioja", "America/Argentina/San_Juan",
        "America/Argentina/Mendoza", "America/Argentina/San_Luis", "America/Argentina/Rio_Gallegos", "America/Argentina/Ushuaia",
        "America/Sao_Paulo", "America/Bahia", "America/Belem", "America/Fortaleza", "America/Recife", "America/Maceio", "America/Araguaina",
        "America/Manaus", "America/Cuiaba", "America/Campo_Grande", "America/Porto_Velho", "America/Boa_Vista", "America/Rio_Branco",
        "America/Eirunepe", "America/Noronha", "America/Santarem",
    };

    // The European Union by the zone of each member (a zone stands for its country: Europe/Paris is France). The United Kingdom, Switzerland,
    // Norway, Iceland and the rest of Europe are not in it. Overseas parts of members that have their own zones are left out.
    private static readonly HashSet<string> EuZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "Europe/Vienna", "Europe/Brussels", "Europe/Sofia", "Europe/Zagreb", "Europe/Nicosia", "Asia/Nicosia", "Europe/Prague", "Europe/Copenhagen",
        "Europe/Tallinn", "Europe/Helsinki", "Europe/Mariehamn", "Europe/Paris", "Europe/Berlin", "Europe/Busingen", "Europe/Athens", "Europe/Budapest",
        "Europe/Dublin", "Europe/Rome", "Europe/Riga", "Europe/Vilnius", "Europe/Luxembourg", "Europe/Malta", "Europe/Amsterdam", "Europe/Warsaw",
        "Europe/Lisbon", "Atlantic/Azores", "Atlantic/Madeira", "Europe/Bucharest", "Europe/Bratislava", "Europe/Ljubljana", "Europe/Madrid",
        "Africa/Ceuta", "Atlantic/Canary", "Europe/Stockholm",
    };

    // Eastern Europe as the United Nations geoscheme has it: Belarus, Bulgaria, Czechia, Hungary, Moldova, Poland, Romania, Russia, Slovakia and Ukraine.
    private static readonly HashSet<string> EasternEuropeZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "Europe/Minsk", "Europe/Sofia", "Europe/Prague", "Europe/Budapest", "Europe/Chisinau", "Europe/Tiraspol", "Europe/Warsaw", "Europe/Bucharest",
        "Europe/Bratislava", "Europe/Kyiv", "Europe/Kiev", "Europe/Uzhgorod", "Europe/Zaporozhye", "Europe/Simferopol", "Europe/Moscow",
        "Europe/Kaliningrad", "Europe/Samara", "Europe/Volgograd", "Europe/Saratov", "Europe/Astrakhan", "Europe/Ulyanovsk", "Europe/Kirov",
    };

    /// <summary>True if the persona's time zone is in a member state of the European Union.</summary>
    public static bool InEu(Persona persona) => TimeZone(persona) is { } zone && EuZones.Contains(zone);

    /// <summary>True if the persona's time zone is in Eastern Europe (the United Nations grouping).</summary>
    public static bool InEasternEurope(Persona persona) => TimeZone(persona) is { } zone && EasternEuropeZones.Contains(zone);

    /// <summary>"canada", "usa", "europe", "asia", "africa", "central-america" or "south-america" for the persona's time zone, or null when it has none or it is somewhere else.</summary>
    public static string? Region(Persona persona) => TimeZone(persona) is not { } zone ? null
        : CanadianZones.Contains(zone) ? "canada"
        : AmericanZones.Contains(zone) ? "usa"
        : zone.StartsWith("Europe/", StringComparison.OrdinalIgnoreCase) ? "europe"
        : zone.StartsWith("Asia/", StringComparison.OrdinalIgnoreCase) ? "asia"
        : zone.StartsWith("Africa/", StringComparison.OrdinalIgnoreCase) ? "africa"
        : CentralAmericanZones.Contains(zone) ? "central-america"
        : SouthAmericanZones.Contains(zone) ? "south-america"
        : null;
}
