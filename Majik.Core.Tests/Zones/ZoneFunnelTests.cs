using Majik.TestSupport;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #3929 — a direct add to a player's graveyard, exile or battlefield in a
/// live game (a zone service registered for the zone's player) is a move the
/// zone service makes: replacements consulted (CR 614), one zone change
/// (CR 400.7: <see cref="Card.ZoneChangeCount"/> bumps exactly once, never on
/// a reorder or a control change), announced once with last-known controller
/// (CR 603.10a). A caller's own <c>SetZone</c> before or after the add is not
/// a zone change. (#3928 keys object identity on the zone-change count.)
/// </summary>
public sealed class ZoneFunnelTests : IDisposable
{
    private readonly IDisposable _scope = ZoneServiceRegistry.PushScope();
    private readonly TestGame _game = new();
    private IEventBus _bus => _game.Services.EventBus;
    private ReplacementBus _replacements => _game.Services.Replacements;
    private readonly List<CardMovedEvent> _moves = new();
    private readonly List<(ICard Card, ZoneType From, ZoneType To)> _outside = new();
    private readonly List<object> _skipped = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public ZoneFunnelTests()
    {
        var zones = _game.Services.Zones;
        ZoneServiceRegistry.Set(_alice, zones);
        ZoneServiceRegistry.Set(_bob, zones);
        _bus.Subscribe<CardMovedEvent>(_moves.Add);
        zones.ZoneChangedOutsideCommit += (c, f, t) => _outside.Add((c, f, t));
        zones.ChoiceReplacementSkipped += (_, r) => _skipped.Add(r);
    }

    public void Dispose() => _scope.Dispose();

    private Creature OnBattlefield(Player controller, Player? owner = null)
    {
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bears.SetOwner(owner ?? controller);
        bears.SetController(controller);
        using (Unlive())
        {
            controller.Zones.Battlefield.AddCard(bears);
        }
        return bears;
    }

    private Creature In(Player owner, ZoneType zone)
    {
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bears.SetOwner(owner);
        bears.SetController(owner);
        using (Unlive())
        {
            owner.Zones.GetZone(zone).AddCard(bears);
        }
        return bears;
    }

    /// <summary>Set up a position outside any live game.</summary>
    private static IDisposable Unlive() => ZoneServiceRegistry.PushScope();

    [Fact]
    public void ADirectExile_FromTheBattlefield_IsOneZoneChange_AnnouncedOnce_WithItsLastKnownController()
    {
        var stolen = OnBattlefield(_bob, owner: _alice);
        var before = stolen.ZoneChangeCount;

        _bob.Zones.Battlefield.RemoveCard(stolen);
        _alice.Zones.Exile.AddCard(stolen);
        stolen.SetZone(ZoneType.Exile);

        stolen.ZoneChangeCount.Should().Be(before + 1);
        _moves.Should().ContainSingle();
        _moves[0].FromZone.Should().Be(ZoneType.Battlefield);
        _moves[0].ToZone.Should().Be(ZoneType.Exile);
        _moves[0].LkiController.Should().BeSameAs(_bob, "CR 603.10a: as it last existed on the battlefield");
        stolen.Controller.Should().BeSameAs(_alice, "off the battlefield its controller is its owner (CR 110.2)");
        _outside.Should().BeEmpty();
    }

    [Fact]
    public void ARedirectedAdd_FollowedByTheCallersSetZone_StaysWhereTheReplacementSentIt_WithOneZoneChange()
    {
        _replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => i.ToZone == ZoneType.Graveyard,
            (i, _) => i with { ToZone = ZoneType.Exile }));
        var bears = OnBattlefield(_alice);
        var before = bears.ZoneChangeCount;

        // A sacrifice written by hand: remove, add, set the zone.
        _alice.Zones.Battlefield.RemoveCard(bears);
        _alice.Zones.Graveyard.AddCard(bears);
        bears.SetZone(ZoneType.Graveyard);

        bears.Zone.Should().Be(ZoneType.Exile, "the replacement exiled it; the caller's set does not pull it back");
        _alice.Zones.Exile.ContainsCard(bears).Should().BeTrue();
        _alice.Zones.Graveyard.ContainsCard(bears).Should().BeFalse();
        bears.ZoneChangeCount.Should().Be(before + 1, "one zone change, battlefield to exile");
        _moves.Should().ContainSingle().Which.ToZone.Should().Be(ZoneType.Exile);
        _outside.Should().BeEmpty();
    }

    [Fact]
    public void ASetZoneBeforeTheAdd_IsNotAZoneChange_TheAddIsTheMove()
    {
        var bears = In(_alice, ZoneType.Graveyard);
        var before = bears.ZoneChangeCount;

        _alice.Zones.Graveyard.RemoveCard(bears);
        bears.SetZone(ZoneType.Battlefield);
        bears.Zone.Should().Be(ZoneType.Graveyard, "nothing has moved it yet");
        bears.ZoneChangeCount.Should().Be(before);
        _alice.Zones.Battlefield.AddCard(bears);

        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.ZoneChangeCount.Should().Be(before + 1);
        _moves.Should().ContainSingle();
        _moves[0].FromZone.Should().Be(ZoneType.Graveyard);
        _moves[0].ToZone.Should().Be(ZoneType.Battlefield);
        _outside.Should().BeEmpty();
    }

    [Fact]
    public void ASetZoneWhileAnotherZonesListHoldsTheCard_IsIgnored()
    {
        var bears = OnBattlefield(_alice);
        var before = bears.ZoneChangeCount;

        bears.SetZone(ZoneType.Exile);

        bears.Zone.Should().Be(ZoneType.Battlefield, "the battlefield's list holds it: a zone flag alone is not a move");
        bears.ZoneChangeCount.Should().Be(before);
        _moves.Should().BeEmpty();
    }

    [Fact]
    public void AControlChange_AndAReorder_AreNotZoneChanges()
    {
        var bears = OnBattlefield(_alice);
        var card = In(_alice, ZoneType.Library);
        var bearsBefore = bears.ZoneChangeCount;
        var cardBefore = card.ZoneChangeCount;

        _alice.Zones.Battlefield.RemoveCard(bears);
        _bob.Zones.Battlefield.AddCard(bears);
        _alice.Zones.Library.RemoveCard(card);
        _alice.Zones.Library.InsertCardAt(0, card);

        bears.ZoneChangeCount.Should().Be(bearsBefore);
        card.ZoneChangeCount.Should().Be(cardBefore);
        _alice.Zones.Library.CardsView[0].Should().BeSameAs(card);
        _moves.Should().BeEmpty();
    }

    [Fact]
    public void ADirectBattlefieldEntry_AppliesItsEntersReplacementsOnce_UnderTheBattlefieldsPlayer()
    {
        var bears = In(_alice, ZoneType.Graveyard);
        var before = bears.ZoneChangeCount;
        _replacements.Register(new EntersWithCountersReplacement(bears, CounterType.PlusOnePlusOne, 2));
        _replacements.Register(new EntersTappedReplacement(bears));

        _alice.Zones.Graveyard.RemoveCard(bears);
        _bob.Zones.Battlefield.AddCard(bears);
        bears.SetZone(ZoneType.Battlefield);

        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2, "enters with two counters, once (CR 614.1c)");
        bears.IsTapped.Should().BeTrue("enters tapped (CR 614.1c)");
        bears.Controller.Should().BeSameAs(_bob, "put onto Bob's battlefield: Bob controls it (CR 110.2)");
        bears.ZoneChangeCount.Should().Be(before + 1);
        _moves.Should().ContainSingle();
    }

    [Fact]
    public void AReplacementThatNeedsAChoice_IsNotAskedOnADirectAdd_TakesIfYouDont_AndIsReported()
    {
        var land = new Land("Overgrown Tomb");
        land.SetOwner(_alice);
        land.SetController(_alice);
        using (Unlive()) _alice.Zones.Library.AddCard(land);
        var shock = new ShockLandReplacement(land);
        _replacements.Register(shock);

        _alice.Zones.Library.RemoveCard(land);
        _alice.Zones.Battlefield.AddCard(land);

        // #4710 — CR 614.1c: "you may pay 2 life. If you don't, it enters
        // tapped." Not asked, so nothing is paid, and the land does not enter
        // untapped for nothing.
        land.IsTapped.Should().BeTrue("not asked: 'if you don't, it enters tapped' (CR 614.1c)");
        _alice.LifeTotal.Should().Be(20);
        _skipped.Should().ContainSingle().Which.Should().BeSameAs(shock);
        _moves.Should().ContainSingle();
    }

    [Fact]
    public void OutsideALiveGame_AnAddIsAPlainListOperation()
    {
        using var _ = Unlive();
        var bears = In(_alice, ZoneType.Graveyard);

        _alice.Zones.Graveyard.RemoveCard(bears);
        _alice.Zones.Exile.AddCard(bears);

        bears.Zone.Should().Be(ZoneType.Exile);
        _moves.Should().BeEmpty();
    }
}
