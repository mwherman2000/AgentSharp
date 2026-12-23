using AgentSharpLib.Context;

namespace AgentSharp.Tests.Context;

/// <summary>The groups of a call are rules over the superprompt text, so these tests read the built-in prompts, not any field.</summary>
public class PersonaGroupTests
{
    private static PersonaCatalog Catalog => PersonaRegistry.Current;

    [Fact]
    public void MenAndWomen_CoverEveryBuiltInPersona_WithNoOverlap()
    {
        var men = PersonaGroups.Expand("men", Catalog)!;
        var women = PersonaGroups.Expand("women", Catalog)!;

        Assert.Contains("andy", men);
        Assert.Contains("airia", women);   // her text carries the sentence only because the rule reads it
        Assert.Contains("erica", women);
        Assert.Empty(men.Intersect(women));
        Assert.Equal(Catalog.Keys.Count, men.Count + women.Count);
    }

    [Fact]
    public void RegionGroups_FollowTheTimeZoneTheSuperpromptStates()
    {
        var canada = PersonaGroups.Expand("canada", Catalog)!;
        var usa = PersonaGroups.Expand("usa", Catalog)!;
        var europe = PersonaGroups.Expand("europe", Catalog)!;
        var asia = PersonaGroups.Expand("asia", Catalog)!;

        Assert.All(new[] { "andy", "alchemist", "angie", "lesley", "robin", "tomasz" }, k => Assert.Contains(k, canada)); // Edmonton, Toronto
        Assert.All(new[] { "donald", "ray", "fed", "cody" }, k => Assert.Contains(k, usa));                         // New York, Los Angeles
        Assert.All(new[] { "connie", "claudai" }, k => Assert.Contains(k, europe));                                 // Madrid, Lisbon
        Assert.Empty(canada.Intersect(usa).Union(canada.Intersect(europe)).Union(usa.Intersect(europe)).Union(asia.Intersect(canada.Concat(usa).Concat(europe))));
        Assert.Contains("pope7", usa);   // Seattle: Pacific time
        Assert.All(new[] { "chinai", "fr-chin", "fr-chow" }, k => Assert.Contains(k, asia));   // Shanghai, Hong Kong
        Assert.DoesNotContain("chinai", canada.Concat(usa).Concat(europe));
    }

    [Fact]
    public void AZoneInNoRegion_PutsThePersonaInNoRegionGroup()
    {
        var mexico = new Persona("m", [], "M", "Your time zone is America/Mexico_City.", "m", false, 1, PersonaSource.User, "m.md");

        Assert.Equal("America/Mexico_City", PersonaTraits.TimeZone(mexico));
        var hongKong = mexico with { Prompt = "Your time zone is Hong Kong time (Asia/Hong_Kong)." };
        Assert.Equal("Asia/Hong_Kong", PersonaTraits.TimeZone(hongKong));   // a label of two words is read too
        Assert.Equal("asia", PersonaTraits.Region(hongKong));
        Assert.Null(PersonaTraits.Region(mexico));
    }

    [Theory]
    [InlineData("America/Panama", "central-america")]
    [InlineData("America/Costa_Rica", "central-america")]
    [InlineData("America/Sao_Paulo", "south-america")]
    [InlineData("America/Argentina/Buenos_Aires", "south-america")]
    [InlineData("America/Bogota", "south-america")]
    [InlineData("Africa/Nairobi", "africa")]
    [InlineData("Africa/Johannesburg", "africa")]
    [InlineData("America/Mexico_City", null)]   // Mexico is North America, and in none of the groups
    public void TheOtherRegions_AreRecognisedFromTheZone(string zone, string? region)
    {
        var persona = new Persona("p", [], "P", $"Your time zone is {zone}.", "p", false, 1, PersonaSource.User, "p.md");

        Assert.Equal(region, PersonaTraits.Region(persona));
        if (region is not null)
            Assert.True(PersonaGroups.IsGroup(region));   // and the catalog expands it, to nobody yet: no built-in is there
    }

    [Fact]
    public void TheNewRegionGroups_AreEmptyForTheBuiltIns_AndNotMissing()
    {
        foreach (var group in new[] { "africa", "central-america", "south-america" })
            Assert.Empty(PersonaGroups.Expand(group, Catalog)!);
    }

    [Fact]
    public void EuAndEasternEurope_AreRulesOverTheSameStatedTimeZones_AndSitInsideEurope()
    {
        var europe = PersonaGroups.Expand("europe", Catalog)!;
        var eu = PersonaGroups.Expand("eu", Catalog)!;
        var eastern = PersonaGroups.Expand("eastern-europe", Catalog)!;

        Assert.All(new[] { "claudai", "connie", "keeper", "devman", "erica", "erica2", "lucy", "maxine", "raquel" }, k => Assert.Contains(k, eu));
        Assert.DoesNotContain("uu3c", eu);              // Zurich: in Europe, not in the EU
        Assert.Equal(["raquel"], eastern);              // Warsaw
        Assert.True(eu.Concat(eastern).All(europe.Contains));
        Assert.Contains("raquel", eu);                  // the two overlap
    }

    [Theory]
    [InlineData("Europe/Paris", true, false)]
    [InlineData("Europe/Warsaw", true, true)]
    [InlineData("Europe/Kyiv", false, true)]        // Ukraine: eastern, not in the EU
    [InlineData("Europe/Moscow", false, true)]
    [InlineData("Europe/London", false, false)]     // the United Kingdom left
    [InlineData("Europe/Zurich", false, false)]
    [InlineData("America/Toronto", false, false)]
    public void TheEuAndEasternEuropeRules_ReadTheZone(string zone, bool eu, bool eastern)
    {
        var persona = new Persona("p", [], "P", $"Your time zone is {zone}.", "p", false, 1, PersonaSource.User, "p.md");

        Assert.Equal(eu, PersonaTraits.InEu(persona));
        Assert.Equal(eastern, PersonaTraits.InEasternEurope(persona));
    }

    [Fact]
    public void World_IsEveryone_AndANonGroupIsNull()
    {
        Assert.Equal(Catalog.Keys, PersonaGroups.Expand("WORLD", Catalog));
        Assert.Null(PersonaGroups.Expand("ray", Catalog));
        Assert.Equal(["world", "men", "women", "canada", "usa", "europe", "asia", "africa", "central-america", "south-america", "eu", "eastern-europe"], PersonaGroups.Names);
    }

    [Fact]
    public void TheRules_ReadOnlyTheText_SoAPersonaWithNoSuchSentenceIsInNoGroup()
    {
        var plain = new Persona("plain", [], "Plain", "You are a plain persona.", "plain", false, 1, PersonaSource.User, "x.md");
        var told = plain with { Prompt = "You are female (she/her). Your time zone is Eastern time (America/Toronto)." };
        var europeAnother = plain with { Prompt = "You are male (he/him). Your time zone is Europe/Paris." };

        Assert.Null(PersonaTraits.Sex(plain));
        Assert.Null(PersonaTraits.Region(plain));
        Assert.Equal("female", PersonaTraits.Sex(told));
        Assert.Equal("America/Toronto", PersonaTraits.TimeZone(told));
        Assert.Equal("canada", PersonaTraits.Region(told));
        Assert.Equal("male", PersonaTraits.Sex(europeAnother));
        Assert.Equal("europe", PersonaTraits.Region(europeAnother));
    }
}
