using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.Core.Targeting;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4302 — guard for the whole group-grant class (Agatha's Soul Cauldron,
/// Chromatic Lantern, Enduring Vitality, Innkeeper's Talent, Insidious Roots,
/// Kataki, Serra's Emissary, Svyelun of Sea and Sky: every user of
/// <see cref="GrantAbilityToGroupLifecycle"/>). The grant follows the source's
/// own zone, so a source that is put onto the battlefield without a
/// <see cref="CardMovedEvent"/> (a position a game starts from) grants exactly
/// as one that entered (CR 611.3a), and loses the grant when it leaves.
/// </summary>
public class GrantAbilityToGroupLifecyclePlacementTests
{
    private readonly TestGame _game = new();

    private static IReadOnlyList<IAbility> Granted(Permanent bearer) =>
        new IAbility[] { new ManaAbility(bearer, bearer.Controller!, ManaCost.Parse("G")) };

    [Fact]
    public void ASourcePlacedOnTheBattlefield_WithNoMoveEvent_GrantsAndRevokes()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var source = new Artifact("Source", "{2}");
        source.SetOwner(alice);
        source.SetController(alice);
        var bear = new Creature("Bear", "{1}{G}", 2, 2);
        bear.SetOwner(alice);
        bear.SetController(alice);
        var lifecycle = new GrantAbilityToGroupLifecycle(
            source, effects, bus,
            ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl,
            GrantedAbility.ActivatedSet("a mana ability", Granted),
            membershipProvider: () => alice.Zones.Battlefield.GetCards().OfType<Permanent>().ToList());
        lifecycle.Attach();
        lifecycle.IsActive.Should().BeFalse("the source is not on the battlefield yet");

        // Placed, not moved: no CardMovedEvent is published.
        _game.Place(alice, bear);
        _game.Place(alice, source);

        lifecycle.IsActive.Should().BeTrue("the source's own zone change registers the grant");
        effects.Compute(bear);
        bear.Abilities.OfType<IManaAbility>().Should().HaveCount(1);

        _game.Services.Zones.MoveCard(source, ZoneType.Battlefield, ZoneType.Graveyard);
        lifecycle.IsActive.Should().BeFalse();
        bear.Abilities.OfType<IManaAbility>().Should().BeEmpty("the grant ends when the source leaves (CR 613.6e)");
    }
}
