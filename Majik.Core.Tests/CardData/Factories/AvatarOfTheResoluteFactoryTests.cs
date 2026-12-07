using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Services;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="AvatarOfTheResoluteFactory"/>.
///
/// Card: Avatar of the Resolute — Creature — Avatar {G}{G} 3/2 (Magic Origins).
///   "Reach, trample
///    This creature enters with a +1/+1 counter on it for each other creature
///    you control with a +1/+1 counter on it."
///
/// Covers:
///   - Identity (name, {G}{G}, 3/2, Avatar, green) + NamedCardFactory dispatch.
///   - Reach + Trample keyword markers (CR 702.17 / CR 702.19).
///   - #4050: no enters trigger; the counters are a replacement (CR 614.1c).
///   - The count is ONLY other creatures you control bearing a +1/+1
///     counter; non-counter creatures and the Avatar itself do not contribute;
///     an opponent's countered creature does not contribute.
/// </summary>
public class AvatarOfTheResoluteFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void Avatar_Identity()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Avatar of the Resolute");

        c.Name.Should().Be("Avatar of the Resolute");
        c.ManaCost.Should().Be("{G}{G}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Avatar).Should().BeTrue();
        c.Power.Should().Be(3);
        c.Toughness.Should().Be(2);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_Avatar()
    {
        var card = NamedCardFactory.Create("Avatar of the Resolute", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Avatar of the Resolute");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasSubtype(CardSubtype.Avatar).Should().BeTrue();
        card.ManaCost.Should().Be("{G}{G}");
    }

    [Fact]
    public void Avatar_HasReachAndTrampleMarkers()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Avatar of the Resolute");

        var keywords = c.Abilities.OfType<KeywordAbility>().ToList();
        keywords.Any(k => string.Equals(k.Keyword, "Reach", System.StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue("Avatar of the Resolute has Reach (CR 702.17)");
        keywords.Any(k => string.Equals(k.Keyword, "Trample", System.StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue("Avatar of the Resolute has Trample (CR 702.19)");
    }

    [Fact]
    public void Avatar_HasNoEntersTrigger()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Avatar of the Resolute");

        c.Abilities.OfType<TriggeredAbility>().Should().BeEmpty(
            "#4050: \"enters with ... counters\" is a replacement, not a trigger (CR 122.6, 614.1c)");
    }

    // -----------------------------------------------------------------------
    // Dynamic enters-with-counters (CR 614.1c, 614.12)
    // -----------------------------------------------------------------------

    private Creature StageCreature(Player controller, string name, int plusOneCounters)
    {
        var c = new Creature(name, "{1}{G}", power: 2, toughness: 2);
        c.SetOwner(controller);
        c.SetController(controller);
        _game.Place(controller, c);
        if (plusOneCounters > 0)
            c.Counters.Add(CounterType.PlusOnePlusOne, plusOneCounters);
        return c;
    }

    /// <summary>Move the Avatar from the stack onto the battlefield through a
    /// zone service carrying its replacement.</summary>
    private Creature Enter()
    {
        var bus = _game.Services.Replacements;
        var avatar = (Creature)_game.Game.CreateCard(_alice, "Avatar of the Resolute");
        _game.Place(_alice, avatar, ZoneType.Stack);
        _game.Services.Zones.MoveCard(avatar, ZoneType.Stack, ZoneType.Battlefield, _alice);
        avatar.Zone.Should().Be(ZoneType.Battlefield);
        return avatar;
    }

    [Fact]
    public void EntersWith_ACounterForEachOtherCreatureYouControlWithACounter()
    {
        // Two of Alice's creatures HAVE a +1/+1 counter (contribute).
        StageCreature(_alice, "Counter-A", plusOneCounters: 1);
        StageCreature(_alice, "Counter-B", plusOneCounters: 3);
        // One of Alice's creatures has NO counter (does not contribute).
        StageCreature(_alice, "Vanilla", plusOneCounters: 0);
        // Bob controls a creature WITH a counter — not "you control", no contribution.
        StageCreature(_bob, "Opp-Counter", plusOneCounters: 2);

        Enter().Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2,
            "exactly the two OTHER creatures Alice controls that bear a +1/+1 counter contribute, and it has them as it enters");
    }

    [Fact]
    public void NoOtherCounteredCreatures_EntersWithNone()
    {
        // A vanilla creature without a counter does not contribute.
        StageCreature(_alice, "Vanilla", plusOneCounters: 0);

        Enter().Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0,
            "no OTHER creature you control bears a +1/+1 counter -> enters as a vanilla 3/2");
    }
}
