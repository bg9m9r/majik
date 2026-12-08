using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Layers;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4585 — <see cref="TimestampAuthority"/> itself: every stamp it gives is
/// later than the one before, whatever it is for, and the objects that enter
/// inside <see cref="TimestampAuthority.Together"/> are in APNAP order when
/// the scope ends (CR 613.7m, 101.4).
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class TimestampAuthorityTests
{
    private readonly TestGame _game = new(carol: new());

    private TimestampAuthority Authority => _game.Game.Timestamps;

    private Card InGraveyard(Majik.Core.Players.Player owner, string name = "Grizzly Bears") =>
        _game.Place(owner, name, ZoneType.Graveyard);

    private void Return(params Card[] cards)
    {
        using var scope = _game.Game.EnterScope();
        foreach (var card in cards)
            _game.Services.Zones.MoveCard(card, card.Zone, ZoneType.Battlefield, card.Owner);
    }

    /// <summary>One sequence for effects, counters, entries, attachments, turned and transformed
    /// permanents: no two stamps are equal and a later request has the later stamp.</summary>
    [Fact]
    public void EveryStamp_IsLaterThanTheOneBefore_WhateverItIsFor()
    {
        var clock = new LogicalClock();
        var authority = new TimestampAuthority(() => clock);
        var card = InGraveyard(_game.Alice);

        Timestamp[] stamps =
        [
            authority.ForAnEffect(), authority.ForACounter(), authority.ForAnObjectEntering(card),
            authority.ForAnAttachment(), authority.ForATurnedPermanent(), authority.ForATransformedPermanent(),
            authority.ForAnEffect(),
        ];

        stamps.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        (stamps[0] > default(Timestamp)).Should().BeTrue("no stamp at all is earlier than any stamp");
    }

    /// <summary>CR 613.7a — the stamp of a static ability's effect is the later of its object's
    /// stamp and the stamp of the effect that gave the object the ability.</summary>
    [Fact]
    public void Rule613_7a_AStaticAbilitysStamp_IsTheLaterOfItsObjectsAndWhenItWasGained()
    {
        var earlier = Authority.ForAnEffect();
        var later = Authority.ForAnEffect();

        TimestampAuthority.OfAStaticAbility(earlier).Should().Be(earlier, "an ability of its own");
        TimestampAuthority.OfAStaticAbility(earlier, later).Should().Be(later, "gained after the object was stamped");
        TimestampAuthority.OfAStaticAbility(later, earlier).Should().Be(later, "the object was stamped again since");
    }

    /// <summary>Four objects of three players enter at once on Bob's turn, put in another order.
    /// When the scope ends Bob's is the earliest, then Carol's (next in turn order), then
    /// Alice's two in the order they were put. They have the same four stamps the entries gave
    /// out, so an effect stamped meanwhile stays later than all of them.</summary>
    [Fact]
    public void Rule613_7m_ObjectsEnteringTogether_AreInApnapOrder_WithTheStampsTheyWereGiven()
    {
        var a1 = InGraveyard(_game.Alice);
        var a2 = InGraveyard(_game.Alice, "Memnite");
        var b1 = InGraveyard(_game.Bob);
        var c1 = InGraveyard(_game.Carol);
        _game.SetTurn(_game.Bob);
        Card[] put = [a1, c1, b1, a2];

        var together = Authority.Together();
        Return(put);
        var given = put.Select(c => c.Timestamp).ToList();
        var meanwhile = Authority.ForAnEffect();
        given.Should().BeInAscendingOrder("until the scope ends the stamps are in the order the objects were put");
        together.Dispose();

        new[] { b1, c1, a1, a2 }.Select(c => c.Timestamp).Should().Equal(given, "APNAP order from Bob (CR 613.7m, 101.4)");
        (meanwhile > given.Max()).Should().BeTrue();
        together.Dispose();
        new[] { b1, c1, a1, a2 }.Select(c => c.Timestamp).Should().Equal(given, "ending the scope again changes nothing");
    }

    /// <summary>The order is the active player's at the time: the same entries on Alice's turn
    /// leave Alice's objects first.</summary>
    [Fact]
    public void Rule613_7m_OnAlicesTurn_AlicesObjectsAreFirst()
    {
        var a1 = InGraveyard(_game.Alice);
        var b1 = InGraveyard(_game.Bob);
        var c1 = InGraveyard(_game.Carol);
        _game.SetTurn(_game.Alice);

        using (Authority.Together()) Return(c1, b1, a1);

        new[] { a1, b1, c1 }.Select(c => c.Timestamp).Should().BeInAscendingOrder();
    }

    /// <summary>Without the scope, objects are stamped in the order they enter.</summary>
    [Fact]
    public void ObjectsEnteringOneAfterAnother_AreStampedInThatOrder()
    {
        var a1 = InGraveyard(_game.Alice);
        var b1 = InGraveyard(_game.Bob);
        _game.SetTurn(_game.Bob);

        Return(a1, b1);

        (a1.Timestamp < b1.Timestamp).Should().BeTrue();
    }

    /// <summary>An object that entered and was stamped again inside the scope takes part with
    /// the stamp it has now: the stamp of its first entry is not given to anything.</summary>
    [Fact]
    public void Rule613_7m_AnObjectStampedAgainInsideTheScope_TakesPartWithItsLastStamp()
    {
        var a1 = InGraveyard(_game.Alice);
        var b1 = InGraveyard(_game.Bob);
        _game.SetTurn(_game.Alice);

        var together = Authority.Together();
        Return(b1, a1);
        var bobs = b1.Timestamp;
        using (_game.Game.EnterScope())
            _game.Services.Zones.MoveCard(a1, ZoneType.Battlefield, ZoneType.Exile);
        Return(a1);
        var alicesLast = a1.Timestamp;
        together.Dispose();

        a1.Timestamp.Should().Be(bobs, "Alice is the active player: hers is the earlier of the two");
        b1.Timestamp.Should().Be(alicesLast);
    }

    /// <summary>A scope opened inside another joins it: the order is made once, when the outer
    /// one ends.</summary>
    [Fact]
    public void Rule613_7m_AScopeInsideAnother_JoinsIt()
    {
        var a1 = InGraveyard(_game.Alice);
        var b1 = InGraveyard(_game.Bob);
        _game.SetTurn(_game.Bob);

        var outer = Authority.Together();
        using (Authority.Together()) Return(a1, b1);
        (a1.Timestamp < b1.Timestamp).Should().BeTrue("the inner scope orders nothing");
        outer.Dispose();

        (b1.Timestamp < a1.Timestamp).Should().BeTrue("Bob is the active player");
    }

    /// <summary>An authority of no game (what is built outside any game) has no players to
    /// order by: its scope does nothing.</summary>
    [Fact]
    public void OutsideAGame_TheScopeDoesNothing()
    {
        var clock = new LogicalClock();
        var authority = new TimestampAuthority(() => clock);
        var card = InGraveyard(_game.Alice);

        Timestamp first, second;
        using (authority.Together())
        {
            first = authority.ForAnObjectEntering(card);
            second = authority.ForAnObjectEntering(card);
        }

        (first < second).Should().BeTrue();
        using (TimestampAuthority.Current.Together()) { }
    }
}
