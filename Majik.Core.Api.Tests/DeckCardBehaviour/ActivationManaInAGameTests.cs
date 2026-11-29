using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3692 — an activated ability with a mana cost is offered to a player with
/// an empty mana pool when their untapped sources can pay it, and activating
/// it pays the mana from those sources, as casting a spell does (CR 601.2g-h,
/// 602.2b). Real games through <see cref="GameFacade"/>, deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ActivationManaInAGameTests
{
    private static readonly string[] None = Array.Empty<string>();

    [Fact]
    public async Task GrimLavamancer_WithAnEmptyPool_IsOfferedAndDealsTwoDamage()
    {
        // "{R}, {T}, Exile two cards from your graveyard: This creature deals
        // 2 damage to any target."
        var t = LiveTable.Create(
            new Seat(None, new[] { "Grim Lavamancer", "Mountain" }, new[] { "Opt", "Opt", "Opt", "Opt" }, None),
            new Seat(None, None, None, None));
        var lavamancer = t.In(t.Alice, ZoneType.Battlefield, "Grim Lavamancer");
        var mountain = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        t.PreferTargets.Add(t.Bob.Id);
        var offered = false;

        await t.RunAsync(t.InMain(
            () =>
            {
                offered = Offered(t, lavamancer);
                return offered ? Activate(lavamancer) : null;
            }), null, maxTurns: 1);

        offered.Should().BeTrue("the Mountain can pay {R}, so the ability is activatable with an empty pool (CR 602.2b)");
        t.Bob.LifeTotal.Should().Be(18, "the ability deals 2 damage to the chosen target");
        mountain.IsTapped.Should().BeTrue("the Mountain was tapped for the {R}");
        t.Alice.Zones.Graveyard.GetCards().Count(c => c.Name == "Opt").Should().Be(2, "two cards were exiled as a cost");
        t.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task StoneforgeMystic_WithAnEmptyPool_PutsAnEquipmentOntoTheBattlefield()
    {
        // "{1}{W}, {T}: You may put an Equipment card from your hand onto the battlefield."
        var t = LiveTable.Create(
            new Seat(new[] { "Batterskull" }, new[] { "Stoneforge Mystic", "Plains", "Plains" }, None, None),
            new Seat(None, None, None, None));
        var mystic = t.In(t.Alice, ZoneType.Battlefield, "Stoneforge Mystic");
        t.PreferNames.Add("Batterskull");
        var offered = false;

        await t.RunAsync(t.InMain(
            () =>
            {
                offered = Offered(t, mystic);
                return offered ? Activate(mystic) : null;
            }), null, maxTurns: 1);

        offered.Should().BeTrue("two Plains can pay {1}{W}");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Batterskull",
            "the ability puts the Equipment from the hand onto the battlefield");
        t.Problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(2, false)]
    public async Task CastleLocthwain_DoesNotPayItsOwnCostWithItsOwnMana(int swamps, bool expectOffered)
    {
        // "{1}{B}{B}, {T}: Draw a card, then you lose life equal to the number
        // of cards in your hand." The {T} is part of the cost, so the Castle
        // cannot also be tapped for mana to pay it (CR 602.2b, 605.3a).
        var battlefield = new[] { "Castle Locthwain" }.Concat(Enumerable.Repeat("Swamp", swamps)).ToArray();
        var t = LiveTable.Create(new Seat(None, battlefield, None, None), new Seat(None, None, None, None));
        var castle = t.In(t.Alice, ZoneType.Battlefield, "Castle Locthwain");
        var offered = false;

        await t.RunAsync(t.InMain(() => { offered = Offered(t, castle); return null; }), null, maxTurns: 1);

        offered.Should().Be(expectOffered);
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
