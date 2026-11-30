using FluentAssertions;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4191 review — the class: a "you may" triggered ability
/// (<c>TriggeredAbility.OptionalPrompt</c>, CR 603.5) asks its controller as
/// it resolves. It used the intent-only yes/no, whose default answers "yes"
/// for an upside without reaching a person, so a player was never asked.
/// Curiosity is proved in <see cref="AuraSpellsInAGameTests"/>.
/// </summary>
public sealed class OptionalTriggerPromptInAGameTests
{
    /// <summary>Sun Titan attacks: "you may return target permanent card
    /// with mana value 3 or less from your graveyard to the battlefield."
    /// Alice is asked; on yes the Grizzly Bears return, on no they stay.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SunTitan_AsksYouMay_WhenItAttacks(bool yes)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Sun Titan" }, Graveyard: new[] { "Grizzly Bears" }),
            new Seat());
        t.YesNoAnswer = yes;
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Sun Titan").InstanceId);
        await t.RunAsync(t.InMain(), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(14);
        t.Prompts.Count(p => p.PlayerId == t.Alice.Id
                && (p.YesNoView?.Question ?? (p.ChoiceView?.Kind == "YesNo" ? p.Label : null))?.Contains("Return target permanent card") == true)
            .Should().Be(1, "\"you may\" is asked of Sun Titan's controller");
        t.Alice.Zones.Battlefield.GetCards().Any(c => c.Name == "Grizzly Bears").Should().Be(yes);
        t.Alice.Zones.Graveyard.GetCards().Any(c => c.Name == "Grizzly Bears").Should().Be(!yes);
    }
}
