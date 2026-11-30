using FluentAssertions;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3829 — a card is cast for its printed mana cost (CR 202.1, 601.2f). Each
/// case gives Alice exactly the lands the printed cost needs and nothing else;
/// the cost the factory used to build could not be paid from them, so the
/// cast is rejected on main. The class guard is
/// <c>PrintedCostsGuardTests</c> in Majik.Core.Tests.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class PrintedCostsInAGameTests
{
    [Theory]
    // {1}{W}{B}; was built at {W}{B}{B}.
    [InlineData("Vindicate", new[] { "Plains", "Swamp", "Forest" })]
    // {2}{B}; was built at {1}{B}{B}.
    [InlineData("Painful Truths", new[] { "Swamp", "Forest", "Forest" })]
    // {3}{R}; was built at {2}{R}{R}.
    [InlineData("Manabarbs", new[] { "Mountain", "Forest", "Forest", "Forest" })]
    public async Task CastFromExactlyItsPrintedCost(string card, string[] lands)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [card], Battlefield: lands),
            new Seat(Battlefield: ["Grizzly Bears"]));
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
        var spell = t.In(t.Alice, ZoneType.Hand, card);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));

        t.Problems.Should().BeEmpty("the printed cost is payable from these lands");
        spell.Zone.Should().NotBe(ZoneType.Hand, $"{card} was cast");
        t.Alice.Zones.Battlefield.GetCards().OfType<Majik.Core.Cards.Permanent>().Where(c => lands.Contains(c.Name))
            .Should().OnlyContain(c => c.IsTapped, "every land paid part of the printed cost");
    }
}
