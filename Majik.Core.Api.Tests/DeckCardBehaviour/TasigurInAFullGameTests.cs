using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3686 — Tasigur, the Golden Fang's "{2}{G/U}{G/U}: Mill two cards, then
/// return a nonland card of an opponent's choice from your graveyard to your
/// hand" in a full game (<see cref="GameFacade.StartFullGameAsync"/>) with
/// deck-built cards. Each hybrid pip is paid by one green or blue mana
/// (CR 107.4e); four Swamps cannot pay it, and the activation is refused.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TasigurInAFullGameTests
{
    [Theory]
    [InlineData("a Forest and an Island", new[] { "Forest", "Island", "Wastes", "Wastes" })]
    [InlineData("two Islands", new[] { "Island", "Island", "Swamp", "Swamp" })]
    public async Task Activated_EachHybridPipPaidByGreenOrBlue_MillsTwoAndReturnsACard(string payers, string[] lands)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Tasigur, the Golden Fang" }.Concat(lands).ToArray(),
                Graveyard: new[] { "Memnite" }),
            new Seat());
        var tasigur = t.In(t.Alice, ZoneType.Battlefield, "Tasigur, the Golden Fang");
        var memnite = t.In(t.Alice, ZoneType.Graveyard, "Memnite");
        var libraryBefore = t.Alice.Zones.Library.Count;
        var sent = false;

        await t.RunAsync(t.InMain(() => sent ? null : Activate(tasigur, () => sent = true)), maxTurns: 1);

        sent.Should().BeTrue();
        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsTapped)
            .Should().Be(4, $"{{2}}{{G/U}}{{G/U}} has mana value 4, its hybrid pips paid by {payers}");
        // Alice draws one card in her turn's draw step only if she is not on the play.
        t.Alice.Zones.Library.Count.Should().BeLessThanOrEqualTo(libraryBefore - 2, "two cards were milled (CR 701.13)");
        memnite.Zone.Should().Be(ZoneType.Hand, "Memnite is the one nonland card, so Bob's seat must choose it");
    }

    [Fact]
    public async Task Activated_WithFourSwamps_IsRefused()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Tasigur, the Golden Fang", "Swamp", "Swamp", "Swamp", "Swamp" },
                Graveyard: new[] { "Memnite" }),
            new Seat());
        var tasigur = t.In(t.Alice, ZoneType.Battlefield, "Tasigur, the Golden Fang");
        var memnite = t.In(t.Alice, ZoneType.Graveyard, "Memnite");
        var sent = false;

        await t.RunAsync(t.InMain(() => sent ? null : Activate(tasigur, () => sent = true)), maxTurns: 1);

        sent.Should().BeTrue();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().OnlyContain(p => !p.IsTapped,
            "Swamps pay neither half of {G/U}");
        memnite.Zone.Should().Be(ZoneType.Graveyard, "nothing was paid, so nothing resolved");
    }

    private static ActivateAbilityCommand Activate(ICard tasigur, Action onSend)
    {
        var ability = ((Permanent)tasigur).EffectiveAbilities.OfType<Majik.Core.Abilities.IActivatedAbility>()
            .Single(a => a is not Majik.Core.Abilities.IManaAbility);
        onSend();
        return new ActivateAbilityCommand(tasigur.InstanceId, ability.Id);
    }
}
