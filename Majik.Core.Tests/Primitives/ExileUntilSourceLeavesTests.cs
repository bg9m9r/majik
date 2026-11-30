using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Primitives;

/// <summary>
/// #4120 — the one mechanism for "exile … until this leaves the battlefield"
/// (<see cref="ExileUntilSourceLeaves"/>): the exile happens only while the
/// source is the object its ability triggered for (CR 610.3c, 400.7), and the
/// return happens at once when the source leaves, without the stack (CR 610.3).
/// </summary>
public sealed class ExileUntilSourceLeavesTests
{
    private readonly EventBus _bus = new();
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly TriggerManager _triggers;
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    public ExileUntilSourceLeavesTests()
    {
        _stack = new Majik.Core.Stack.Stack(_bus);
        _triggers = new TriggerManager(_stack, _bus);
    }

    private static void Put(ICard card, Player player, ZoneType zone)
    {
        foreach (var p in new[] { player, card.Owner, (card as Permanent)?.Controller })
        {
            if (p is null) continue;
            foreach (var z in new[] { ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Library })
                p.Zones.GetZone(z).RemoveCard(card);
        }
        player.Zones.GetZone(zone).AddCard(card);
        card.SetZone(zone);
    }

    /// <summary>A source on Alice's battlefield whose enters ability has
    /// triggered (and so is stamped), with the mechanism and a Bob's creature.</summary>
    private (Enchantment Source, TriggeredAbility Enters, ExileUntilSourceLeaves Until, Creature Bears) Setup()
    {
        var source = new Enchantment("Test Light", "{2}{W}");
        source.SetOwner(_alice);
        source.SetController(_alice);
        var until = ExileUntilSourceLeaves.For(source, _alice, _triggers);
        var enters = new TriggeredAbility(source, _alice, Triggers.OnEnterBattlefieldSelf(source),
            activeZones: new[] { ZoneType.Battlefield });
        _triggers.RegisterTriggeredAbility(enters);

        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bears.SetOwner(_bob);
        bears.SetController(_bob);
        Put(bears, _bob, ZoneType.Battlefield);

        Put(source, _alice, ZoneType.Hand);
        Put(source, _alice, ZoneType.Battlefield);
        _bus.Publish(new CardMovedEvent(source, ZoneType.Hand, ZoneType.Battlefield));
        _triggers.PendingCount.Should().Be(1, "the enters ability triggered");
        enters.SourceZoneChangesWhenTriggered.Should().Be(source.ZoneChangeCount);
        return (source, enters, until, bears);
    }

    private void Leave(Enchantment source, ZoneType to)
    {
        Put(source, _alice, to);
        _bus.Publish(new CardMovedEvent(source, ZoneType.Battlefield, to, _alice));
    }

    [Fact]
    public void WhileTheSourceIsTheObjectThatTriggered_TheCardIsExiled()
    {
        var (_, enters, until, bears) = Setup();

        until.Exile(enters, bears).Should().BeTrue();

        bears.Zone.Should().Be(ZoneType.Exile);
        until.Exiled.Should().ContainSingle().Which.Should().BeSameAs(bears);
    }

    [Fact]
    public void WhenTheSourceHasLeft_NothingIsExiled()
    {
        var (source, enters, until, bears) = Setup();
        Leave(source, ZoneType.Graveyard);

        until.Exile(enters, bears).Should().BeFalse("CR 610.3c: the event the exile lasts until has happened");

        bears.Zone.Should().Be(ZoneType.Battlefield);
        until.Exiled.Should().BeEmpty();
    }

    [Fact]
    public void WhenTheSourceWasFlickeredInResponse_NothingIsExiled_ByTheOldAbility()
    {
        var (source, enters, until, bears) = Setup();
        Leave(source, ZoneType.Exile);
        Put(source, _alice, ZoneType.Battlefield);

        source.Zone.Should().Be(ZoneType.Battlefield);
        until.Exile(enters, bears).Should().BeFalse("CR 400.7: the source is back as a new object, so the old ability's exile would last forever");

        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>CR 603.3 / 400.7 — the engine puts the same ability object on
    /// the stack once per firing. After a flicker the new object's firing
    /// re-stamps the ability; each stack entry must still resolve with its own
    /// firing's stamp: the new firing exiles, the old one does not.</summary>
    [Fact]
    public void TwoFiringsOfOneAbility_EachResolveWithTheirOwnObject()
    {
        var (source, enters, until, bears) = Setup();
        _triggers.PutPendingTriggersOnStack(_alice);

        Leave(source, ZoneType.Exile);
        Put(source, _alice, ZoneType.Battlefield);
        _bus.Publish(new CardMovedEvent(source, ZoneType.Exile, ZoneType.Battlefield));
        _triggers.PutPendingTriggersOnStack(_alice);
        _stack.Count.Should().Be(2, "both firings are on the stack");

        // #4130 — the second firing is its own stack object (CR 603.3, 113.7a).
        var newer = _stack.Pop().Should().BeOfType<TriggeredAbility>().Subject;
        newer.Should().NotBeSameAs(enters);
        until.CanExile(newer).Should().BeTrue("the newer firing triggered for the object now on the battlefield");
        _stack.Pop().Should().BeSameAs(enters);
        until.CanExile(enters).Should().BeFalse("the older firing triggered for the object that left (CR 400.7)");
        until.Exile(enters, bears).Should().BeFalse();
    }

    /// <summary>#4200 — countering one firing (CR 701.5a) leaves the other
    /// with its own source stamp: removing the older entry, the newer still
    /// exiles; removing the newer, the older still does not.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void RemovingOneFiring_LeavesTheOtherWithItsOwnStamp(int removed, bool otherExiles)
    {
        var (source, enters, until, _) = Setup();
        _triggers.PutPendingTriggersOnStack(_alice);
        Leave(source, ZoneType.Exile);
        Put(source, _alice, ZoneType.Battlefield);
        _bus.Publish(new CardMovedEvent(source, ZoneType.Exile, ZoneType.Battlefield));
        _triggers.PutPendingTriggersOnStack(_alice);
        var entries = _stack.TargetableEntries();
        var kept = entries[1 - removed];

        _stack.Remove(entries[removed]).Should().BeTrue();

        _stack.GetEntryIds().Should().Equal(kept.Id);
        // #4130 — each firing is its own stack object (CR 603.3, 113.7a): the
        // older firing is the registered ability, the newer one its copy.
        var remaining = _stack.Pop().Should().BeOfType<TriggeredAbility>().Subject;
        ReferenceEquals(remaining, enters).Should().Be(removed == 1, "removing the newer firing leaves the older one");
        until.CanExile(remaining).Should().Be(otherExiles);
    }

    [Fact]
    public void WhenTheSourceLeaves_TheCardReturnsAtOnce_WithoutTheStack()
    {
        var (source, enters, until, bears) = Setup();
        until.Exile(enters, bears);
        var pending = _triggers.PendingCount;

        Leave(source, ZoneType.Graveyard);

        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.Controller.Should().BeSameAs(_bob, "it returns under its owner's control");
        _triggers.PendingCount.Should().Be(pending, "the return is not a triggered ability: nothing waits for the stack");
        until.Exiled.Should().BeEmpty();
    }

    [Fact]
    public void AStolenPermanent_ReturnsUnderItsOwnersControl()
    {
        var (source, enters, until, bears) = Setup();
        _bob.Zones.Battlefield.RemoveCard(bears);
        bears.SetController(_alice);
        _alice.Zones.Battlefield.AddCard(bears);

        until.Exile(enters, bears).Should().BeTrue();
        _alice.Zones.Battlefield.GetCards().Should().NotContain(bears);
        Leave(source, ZoneType.Graveyard);

        bears.Controller.Should().BeSameAs(_bob);
        _bob.Zones.Battlefield.GetCards().Should().Contain(bears);
    }

    [Fact]
    public void AToken_DoesNotReturn()
    {
        var (source, enters, until, bears) = Setup();
        bears.MarkAsToken();
        until.Exile(enters, bears);

        Leave(source, ZoneType.Graveyard);

        bears.Zone.Should().NotBe(ZoneType.Battlefield, "CR 111.8: a token that left the battlefield has ceased to exist");
    }

    [Fact]
    public void ACardExiledFromAHand_ReturnsToItsOwnersHand()
    {
        var (source, enters, until, _) = Setup();
        var bolt = new Instant("Lightning Bolt", "{R}");
        bolt.SetOwner(_bob);
        Put(bolt, _bob, ZoneType.Hand);

        until.Exile(enters, bolt).Should().BeTrue();
        bolt.Zone.Should().Be(ZoneType.Exile);
        Leave(source, ZoneType.Hand);

        bolt.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Hand.GetCards().Should().Contain(bolt);
    }

    [Fact]
    public void ACardThatLeftExile_StaysWhereItIs()
    {
        var (source, enters, until, bears) = Setup();
        until.Exile(enters, bears);
        Put(bears, _bob, ZoneType.Graveyard);

        Leave(source, ZoneType.Graveyard);

        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    private Enchantment AuraOn(Creature host)
    {
        var aura = new Enchantment("Test Aura", "{W}", supertypes: null, subtypes: new[] { CardSubtype.Aura });
        aura.SetOwner(_bob);
        aura.SetController(_bob);
        Put(aura, _bob, ZoneType.Battlefield);
        aura.AttachTo(host);
        return aura;
    }

    /// <summary>CR 610.3 / 303.4g — an exiled Aura returns attached to the
    /// permanent it enchanted when that is still the same object.</summary>
    [Fact]
    public void AnAura_ReturnsAttachedToItsHost_WhenTheHostIsStillTheSameObject()
    {
        var (source, enters, until, bears) = Setup();
        var aura = AuraOn(bears);
        until.Exile(enters, aura).Should().BeTrue();

        Leave(source, ZoneType.Graveyard);

        aura.Zone.Should().Be(ZoneType.Battlefield);
        aura.AttachedTo.Should().BeSameAs(bears);
    }

    /// <summary>CR 400.7 / 303.4g — the host was flickered while the Aura was
    /// away: the permanent on the battlefield is a new object, not the one the
    /// Aura enchanted, so the Aura stays in exile (choosing another object to
    /// enchant, CR 303.4f, is #3577).</summary>
    [Fact]
    public void AnAura_StaysInExile_WhenItsHostCameBackAsANewObject()
    {
        var (source, enters, until, bears) = Setup();
        var aura = AuraOn(bears);
        until.Exile(enters, aura).Should().BeTrue();
        Put(bears, _bob, ZoneType.Exile);
        Put(bears, _bob, ZoneType.Battlefield);

        Leave(source, ZoneType.Graveyard);

        aura.Zone.Should().Be(ZoneType.Exile);
    }

    /// <summary>CR 614 — a replacement sends the card somewhere other than
    /// exile: it is not exiled with the source, so nothing is held for the
    /// return and the exile reports false.</summary>
    [Fact]
    public void ACardAReplacementSendsElsewhere_IsNotHeldForTheReturn()
    {
        var (source, enters, until, bears) = Setup();
        var replacements = new ReplacementBus();
        replacements.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, bears) && i.ToZone == ZoneType.Exile,
            (i, _) => i with { ToZone = ZoneType.Graveyard }));
        Majik.Core.Services.ZoneServiceRegistry.Set(_bob, new Majik.Core.Services.ZoneService(_bus, replacements));
        try
        {
            until.Exile(enters, bears).Should().BeFalse("the card went to the graveyard instead");
            bears.Zone.Should().Be(ZoneType.Graveyard);
            until.Exiled.Should().BeEmpty();
        }
        finally
        {
            Majik.Core.Services.ZoneServiceRegistry.Remove(_bob);
        }
    }

    [Fact]
    public void WithoutAStamp_OnlyTheZoneIsRead()
    {
        var source = new Enchantment("Test Light", "{2}{W}");
        source.SetOwner(_alice);
        Put(source, _alice, ZoneType.Battlefield);

        ExileUntilSourceLeaves.IsSameObjectOnTheBattlefield(source, null).Should().BeTrue();
        ExileUntilSourceLeaves.IsSameObjectOnTheBattlefield(source, source.ZoneChangeCount - 1).Should().BeFalse();
        Put(source, _alice, ZoneType.Graveyard);
        ExileUntilSourceLeaves.IsSameObjectOnTheBattlefield(source, null).Should().BeFalse();
    }
}
