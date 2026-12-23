namespace AgentSharpLib.Context;

/// <summary>
/// The magic names a call accepts in place of a persona: <c>world</c> is every persona; <c>men</c> and <c>women</c> are chosen by sex, and
/// <c>canada</c>, <c>usa</c>, <c>europe</c>, <c>asia</c>, <c>africa</c>, <c>central-america</c>, <c>south-america</c>, <c>eu</c> and <c>eastern-europe</c> by time zone (the last two are parts of <c>europe</c>, so they overlap it). The last eleven are rules over the persona's own text (see
/// <see cref="PersonaTraits"/>), not fields in its file, so a persona whose text says nothing is in none of them. A group can be most of
/// the catalog, so a call runs at most <see cref="AgentSession.MaxParallelCalls"/> of them at a time.
/// </summary>
public static class PersonaGroups
{
    public const string World = "world", Men = "men", Women = "women", Canada = "canada", Usa = "usa", Europe = "europe", Asia = "asia", Africa = "africa", CentralAmerica = "central-america", SouthAmerica = "south-america", Eu = "eu", EasternEurope = "eastern-europe";

    /// <summary>The group names, for listing.</summary>
    public static IReadOnlyList<string> Names { get; } = [World, Men, Women, Canada, Usa, Europe, Asia, Africa, CentralAmerica, SouthAmerica, Eu, EasternEurope];

    /// <summary>What each group stands for, in the words the help uses. One line each, in the order of <see cref="Names"/>.</summary>
    public static IReadOnlyList<(string Name, string Meaning)> Descriptions { get; } =
    [
        (World, "every Pando Intellectual"),
        (Men, "the male ones"),
        (Women, "the female ones"),
        (Canada, "those whose time zone is in Canada"),
        (Usa, "in the USA"),
        (Europe, "in Europe"),
        (Asia, "in Asia"),
        (Africa, "in Africa"),
        (CentralAmerica, "in Central America"),
        (SouthAmerica, "in South America"),
        (Eu, "in a European Union member state"),
        (EasternEurope, "in Eastern Europe"),
    ];

    /// <summary>The groups on one line for a help text: "world (every Pando Intellectual), men (the male ones), ...".</summary>
    public static string Summary => string.Join(", ", Descriptions.Select(d => $"{d.Name} ({d.Meaning})"));

    public static bool IsGroup(string name) =>
        Names.Contains(name.Trim().ToLowerInvariant());

    /// <summary>The keys in the group, in catalog order, or null if <paramref name="name"/> is not a group name.</summary>
    public static IReadOnlyList<string>? Expand(string name, PersonaCatalog catalog)
    {
        var group = name.Trim().ToLowerInvariant();
        return group switch
        {
            World => catalog.Keys,
            Men => Select(catalog, p => PersonaTraits.Sex(p) == PersonaTraits.Male),
            Women => Select(catalog, p => PersonaTraits.Sex(p) == PersonaTraits.Female),
            Eu => Select(catalog, PersonaTraits.InEu),
            EasternEurope => Select(catalog, PersonaTraits.InEasternEurope),
            Canada or Usa or Europe or Asia or Africa or CentralAmerica or SouthAmerica => Select(catalog, p => PersonaTraits.Region(p) == group),
            _ => null,
        };
    }

    private static List<string> Select(PersonaCatalog catalog, Func<Persona, bool> rule) =>
        catalog.Personas.Where(rule).Select(p => p.Key).ToList();
}
