using System.Text.RegularExpressions;
using AgentSharpLib.Context;

namespace AgentSharp.Tests.Context;

/// <summary>The time zone is part of each built-in superprompt's own text ("Your time zone is ..."), not a setting in the code.</summary>
public class PersonaTimeZoneTests
{
    [Fact]
    public void EveryBuiltInSuperprompt_SaysOnce_ItsTimeZone()
    {
        foreach (var persona in PersonaRegistry.Current.Personas.Where(p => p.Source == PersonaSource.BuiltIn))
        {
            var said = Regex.Matches(persona.Prompt, @"Your time zone is (?:(?:Alberta|Eastern|Pacific|Hong Kong|Shanghai|French) time \()?((?:Europe|America|Asia)/[A-Za-z_]+)").ToList();
            Assert.True(said.Count == 1, $"{persona.Key} should state its time zone exactly once");
            Assert.True(TimeZoneInfo.TryFindSystemTimeZoneById(said[0].Groups[1].Value, out _), $"{persona.Key}: {said[0].Groups[1].Value} is not a time zone here");
        }
    }

    [Theory]
    [InlineData("angie", "Alberta time (America/Edmonton)")]
    [InlineData("connor", "Alberta time (America/Edmonton)")]
    [InlineData("lesley", "Alberta time (America/Edmonton)")]
    [InlineData("tracey", "Alberta time (America/Edmonton)")]
    [InlineData("rosie", "Alberta time (America/Edmonton)")]
    [InlineData("robin", "Eastern time (America/Toronto)")]
    [InlineData("tomasz", "Eastern time (America/Toronto)")]
    [InlineData("fed", "Eastern time (America/New_York)")]
    [InlineData("airia", "Eastern time (America/New_York)")]
    [InlineData("expert-steven", "Pacific time (America/Los_Angeles)")]
    [InlineData("jeff", "Pacific time (America/Los_Angeles)")]
    [InlineData("jeff-ray", "Pacific time (America/Los_Angeles)")]
    [InlineData("chinai", "Shanghai time (Asia/Shanghai)")]
    [InlineData("erica", "French time (Europe/Paris)")]   // Cap d'Agde
    [InlineData("erica2", "French time (Europe/Paris)")]
    [InlineData("pope7", "Pacific time (America/Los_Angeles)")]
    [InlineData("fr-chin", "Hong Kong time (Asia/Hong_Kong)")]
    [InlineData("fr-chow", "Hong Kong time (Asia/Hong_Kong)")]
    public void ThePersonasWithAPlaceInTheirPrompt_AreInThatPlacesTimeZone(string key, string zone)
    {
        Assert.Contains($"Your time zone is {zone}.", PersonaRegistry.Current.Find(key)!.Prompt);
    }

    [Theory]
    [InlineData("donald")]
    [InlineData("ray")]
    public void DonaldAndRay_AreOnEasternTime(string key)
    {
        Assert.Contains("Your time zone is Eastern time (America/New_York).", PersonaRegistry.Current.Find(key)!.Prompt);
    }

    [Theory]
    [InlineData("andy")]
    [InlineData("alchemist")]
    public void AndyAndTheAlchemist_AreOnAlbertaTime(string key)
    {
        Assert.Contains("Your time zone is Alberta time (America/Edmonton).", PersonaRegistry.Current.Find(key)!.Prompt);
    }
}
