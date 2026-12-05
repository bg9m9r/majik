using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.Core.Api.Tests.DeckValidation;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3710 — Expedition Map: "{2}, {T}, Sacrifice this artifact: Search your
/// library for a land card, reveal it, put it into your hand, then shuffle."
/// The ability is offered only when {2} can be paid (CR 602.2b). Real games
/// through <see cref="GameFacade"/>, deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ExpeditionMapInAGameTests
{
    private static readonly string[] None = Array.Empty<string>();

    [Validates("Expedition Map", 1)]
    [Fact]
    public async Task WithOneOtherLand_TheAbilityIsNotOffered()
    {
        var t = LiveTable.Create(new Seat(None, new[] { "Expedition Map", "Forest" }, None, None), new Seat(None, None, None, None));
        var map = t.In(t.Alice, ZoneType.Battlefield, "Expedition Map");
        var sawMain = false;
        var offered = false;

        await t.RunAsync(t.InMain(() => { sawMain = true; offered |= Offered(t, map); return null; }), null, maxTurns: 1);

        sawMain.Should().BeTrue();
        offered.Should().BeFalse("one land cannot pay {2}");
        map.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Validates("Expedition Map", 1)]
    [Fact]
    public async Task WithTwoOtherLands_TheAbilityIsOffered_AndFindsALand()
    {
        var t = LiveTable.Create(
            new Seat(None, new[] { "Expedition Map", "Forest", "Forest" }, None, None),
            new Seat(None, None, None, None));
        var map = t.In(t.Alice, ZoneType.Battlefield, "Expedition Map");
        var offered = false;
        var landsInHandBefore = -1;
        int LandsInHand() => t.Alice.Zones.Hand.GetCards().Count(c => c.HasType(Majik.Core.Cards.Types.CardType.Land));

        await t.RunAsync(t.InMain(() =>
        {
            if (map.Zone != ZoneType.Battlefield) return null;
            offered = Offered(t, map);
            if (offered) landsInHandBefore = LandsInHand();
            return offered ? Activate(map) : null;
        }), null, maxTurns: 1);

        offered.Should().BeTrue("two Forests pay {2}");
        map.Zone.Should().Be(ZoneType.Graveyard, "the Map is sacrificed as a cost");
        LandsInHand().Should().Be(landsInHandBefore + 1, "the search put a land card into the hand");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.Name == "Forest")
            .Should().OnlyContain(f => f.IsTapped, "both Forests paid the {2}");
        t.Problems.Should().BeEmpty();
    }

    private static bool Offered(LiveTable t, ICard card)
        => t.Prompts.LastOrDefault()?.LegalActions?.ActivatableAbilities
            .Any(a => a.PermanentInstanceId == card.InstanceId && a.Kind == PriorityLegalActions.ActivatedKind) == true;

    private static ActivateAbilityCommand Activate(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }
}
