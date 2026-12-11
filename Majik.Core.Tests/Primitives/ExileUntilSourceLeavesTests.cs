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
using Majik.TestSupport;

namespace Majik.Core.Tests.Primitives;

/// <summary>
/// #4120 — the one mechanism for "exile … until this leaves the battlefield"
/// (<see cref="ExileUntilSourceLeaves"/>): the exile happens only while the
/// source is the object its ability triggered for (CR 610.3c, 400.7), and the
/// return happens at once when the source leaves, without the stack (CR 610.3).
/// </summary>
public sealed class ExileUntilSourceLeavesTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private TriggerManager _triggers => _game.Services.Triggers;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;
    private ResolutionContext Ctx => ResolutionContext.For(_alice, null, null, chosenTargets: null);


    private void Put(ICard card, Player player, ZoneType zone) => _game.Place(player, card, zone);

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

        var pending = _triggers.PendingCount;
        _game.Enter(_alice, source);
        _triggers.PendingCount.Should().Be(pending + 1, "the enters ability triggered");
        enters.SourceObject.Should().Be(source.Ref);
        return (source, enters, until, bears);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAuraCannotEnchantACreatureReturningInTheSameDepartureEvent(bool twoSources)
    {
        var first = Setup();
        var second = twoSources ? Setup() : first;
        if (twoSources) _game.Services.Zones.MoveCardTo(second.Bears, ZoneType.Hand);
        var aura = (Permanent)_game.Enter(_alice, "Pacifism");
        aura.AttachedTo.Should().BeSameAs(first.Bears);
        (await first.Until.ExileAsync(Ctx, first.Bears, first.Enters)).Should().BeTrue();
        (await second.Until.ExileAsync(Ctx, aura, second.Enters)).Should().BeTrue();

        if (twoSources)
            await _game.Services.Zones.MoveCardsToAsync([new(first.Source, ZoneType.Graveyard), new(second.Source, ZoneType.Graveyard)],
                ResolutionContext.For(_alice, null, null, chosenTargets: null));
        else await Leave(first.Source, ZoneType.Graveyard);

        first.Bears.Zone.Should().Be(ZoneType.Battlefield);
        aura.Zone.Should().Be(ZoneType.Exile);
    }

    private ValueTask Leave(Enchantment source, ZoneType to) =>
        _game.Services.Zones.MoveCardAsync(source, ZoneType.Battlefield, to, ResolutionContext.For(_alice, null, null, chosenTargets: null));

    [Fact]
    public async Task WhileTheSourceIsTheObjectThatTriggered_TheCardIsExiled()
    {
        var (_, enters, until, bears) = Setup();

        (await until.ExileAsync(Ctx, bears, enters)).Should().BeTrue();

        bears.Zone.Should().Be(ZoneType.Exile);
        until.Exiled.Should().ContainSingle().Which.Should().BeSameAs(bears);
    }

    [Fact]
    public async Task WhenTheSourceHasLeft_NothingIsExiled()
    {
        var (source, enters, until, bears) = Setup();
        await Leave(source, ZoneType.Graveyard);

        (await until.ExileAsync(Ctx, bears, enters)).Should().BeFalse("CR 610.3c: the event the exile lasts until has happened");

        bears.Zone.Should().Be(ZoneType.Battlefield);
        until.Exiled.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheSourceWasFlickeredInResponse_NothingIsExiled_ByTheOldAbility()
    {
        var (source, enters, until, bears) = Setup();
        await Leave(source, ZoneType.Exile);
        Put(source, _alice, ZoneType.Battlefield);

        source.Zone.Should().Be(ZoneType.Battlefield);
        (await until.ExileAsync(Ctx, bears, enters)).Should().BeFalse("CR 400.7: the source is back as a new object, so the old ability's exile would last forever");

        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>CR 603.3 / 400.7 — the engine puts the same ability object on
    /// the stack once per firing. After a flicker the new object's firing
    /// re-stamps the ability; each stack entry must still resolve with its own
    /// firing's stamp: the new firing exiles, the old one does not.</summary>
    [Fact]
    public async Task TwoFiringsOfOneAbility_EachResolveWithTheirOwnObject()
    {
        var (source, enters, until, bears) = Setup();
        _triggers.PutPendingTriggersOnStack(_alice);

        await Leave(source, ZoneType.Exile);
        _game.Services.Zones.MoveCard(source, ZoneType.Exile, ZoneType.Battlefield);
        _triggers.PutPendingTriggersOnStack(_alice);
        _stack.Count.Should().Be(2, "both firings are on the stack");

        // #4130 — the second firing is its own stack object (CR 603.3, 113.7a).
        var newer = _stack.Pop().Should().BeOfType<TriggeredAbility>().Subject;
        newer.Should().NotBeSameAs(enters);
        until.CanExile(newer).Should().BeTrue("the newer firing triggered for the object now on the battlefield");
        _stack.Pop().Should().BeSameAs(enters);
        until.CanExile(enters).Should().BeFalse("the older firing triggered for the object that left (CR 400.7)");
        (await until.ExileAsync(Ctx, bears, enters)).Should().BeFalse();
    }

    /// <summary>#4200 — countering one firing (CR 701.5a) leaves the other
    /// with its own source stamp: removing the older entry, the newer still
    /// exiles; removing the newer, the older still does not.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task RemovingOneFiring_LeavesTheOtherWithItsOwnStamp(int removed, bool otherExiles)
    {
        var (source, enters, until, _) = Setup();
        _triggers.PutPendingTriggersOnStack(_alice);
        await Leave(source, ZoneType.Exile);
        _game.Services.Zones.MoveCard(source, ZoneType.Exile, ZoneType.Battlefield);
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
    public async Task WhenTheSourceLeaves_TheCardReturnsAtOnce_WithoutTheStack()
    {
        var (source, enters, until, bears) = Setup();
        await until.ExileAsync(Ctx, bears, enters);
        var pending = _triggers.PendingCount;

        await Leave(source, ZoneType.Graveyard);

        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.Controller.Should().BeSameAs(_bob, "it returns under its owner's control");
        _triggers.PendingCount.Should().Be(pending, "the return is not a triggered ability: nothing waits for the stack");
        until.Exiled.Should().BeEmpty();
    }

    [Fact]
    public async Task AStolenPermanent_ReturnsUnderItsOwnersControl()
    {
        var (source, enters, until, bears) = Setup();
        _game.Place(_alice, bears);

        (await until.ExileAsync(Ctx, bears, enters)).Should().BeTrue();
        _alice.Zones.Battlefield.GetCards().Should().NotContain(bears);
        await Leave(source, ZoneType.Graveyard);

        bears.Controller.Should().BeSameAs(_bob);
        _bob.Zones.Battlefield.GetCards().Should().Contain(bears);
    }

    [Fact]
    public async Task AToken_DoesNotReturn()
    {
        var (source, enters, until, bears) = Setup();
        bears.MarkAsToken();
        await until.ExileAsync(Ctx, bears, enters);

        await Leave(source, ZoneType.Graveyard);

        bears.Zone.Should().NotBe(ZoneType.Battlefield, "CR 111.8: a token that left the battlefield has ceased to exist");
    }

    [Fact]
    public async Task ACardExiledFromAHand_ReturnsToItsOwnersHand()
    {
        var (source, enters, until, _) = Setup();
        var bolt = new Instant("Lightning Bolt", "{R}");
        bolt.SetOwner(_bob);
        Put(bolt, _bob, ZoneType.Hand);

        (await until.ExileAsync(Ctx, bolt, enters)).Should().BeTrue();
        bolt.Zone.Should().Be(ZoneType.Exile);
        await Leave(source, ZoneType.Hand);

        bolt.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Hand.GetCards().Should().Contain(bolt);
    }

    [Fact]
    public async Task ACardThatLeftExile_StaysWhereItIs()
    {
        var (source, enters, until, bears) = Setup();
        await until.ExileAsync(Ctx, bears, enters);
        Put(bears, _bob, ZoneType.Graveyard);

        await Leave(source, ZoneType.Graveyard);

        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    private Enchantment AuraOn(Creature host)
    {
        var aura = new Enchantment("Pacifism", "{W}", supertypes: null, subtypes: new[] { CardSubtype.Aura });
        aura.SetOwner(_bob);
        aura.SetController(_bob);
        Put(aura, _bob, ZoneType.Battlefield);
        aura.AttachTo(host);
        return aura;
    }

    /// <summary>CR 610.3 / 303.4g — an exiled Aura returns attached to the
    /// permanent it enchanted when that is still the same object.</summary>
    [Fact]
    public async Task AnAura_ReturnsAttachedToItsHost_WhenTheHostIsStillTheSameObject()
    {
        var (source, enters, until, bears) = Setup();
        var aura = AuraOn(bears);
        (await until.ExileAsync(Ctx, aura, enters)).Should().BeTrue();

        await Leave(source, ZoneType.Graveyard);

        aura.Zone.Should().Be(ZoneType.Battlefield);
        aura.AttachedTo.Should().BeSameAs(bears);
    }

    /// <summary>Rule 303.4f. The new creature is eligible even though its old object is gone.</summary>
    [Fact]
    public async Task AnAura_CanChooseItsFormerHostAsANewObject()
    {
        var (source, enters, until, bears) = Setup();
        var aura = AuraOn(bears);
        (await until.ExileAsync(Ctx, aura, enters)).Should().BeTrue();
        Put(bears, _bob, ZoneType.Exile);
        Put(bears, _bob, ZoneType.Battlefield);

        await Leave(source, ZoneType.Graveyard);

        aura.Zone.Should().Be(ZoneType.Battlefield);
        aura.AttachedTo.Should().BeSameAs(bears);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnExiledAuraChoosesAfreshWhenItsFormerHostIsGone(bool anotherHost)
    {
        var (source, enters, until, bears) = Setup();
        var aura = AuraOn(bears);
        (await until.ExileAsync(Ctx, aura, enters)).Should().BeTrue();
        _game.Services.Zones.MoveCardTo(bears, ZoneType.Graveyard);
        var other = anotherHost ? _game.Place(_alice, "Slippery Bogle") : null;
        await Leave(source, ZoneType.Hand);
        aura.Zone.Should().Be(anotherHost ? ZoneType.Battlefield : ZoneType.Exile);
        aura.Enchanted.Should().BeSameAs(other);
    }

    /// <summary>CR 614 — a replacement sends the card somewhere other than
    /// exile: it is not exiled with the source, so nothing is held for the
    /// return and the exile reports false.</summary>
    [Fact]
    public async Task ACardAReplacementSendsElsewhere_IsNotHeldForTheReturn()
    {
        var (source, enters, until, bears) = Setup();
        var replacements = _game.Services.Replacements;
        replacements.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, bears) && i.ToZone == ZoneType.Exile,
            (i, _) => i with { ToZone = ZoneType.Graveyard }));
        Majik.Core.Services.ZoneServiceRegistry.Set(_bob, _game.Services.Zones);
        try
        {
            (await until.ExileAsync(Ctx, bears, enters)).Should().BeFalse("the card went to the graveyard instead");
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

        var unstamped = ResolutionContext.Legacy;
        var forAnEarlierObject = unstamped with { SourceObject = source.Ref with { Incarnation = source.Ref.Incarnation - 1 } };
        unstamped.SourceIsStillThatPermanent(source).Should().BeTrue();
        forAnEarlierObject.SourceIsStillThatPermanent(source).Should().BeFalse();
        Put(source, _alice, ZoneType.Graveyard);
        unstamped.SourceIsStillThatPermanent(source).Should().BeFalse();
    }
}
