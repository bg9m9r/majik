using Majik.TestSupport;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #3933 — a direct add to a player's library in a live game is a move the
/// zone service makes, as #3929 made graveyard, exile and battlefield adds:
/// replacements consulted (CR 614), one zone change (CR 400.7), announced once
/// with last-known information (CR 603.10a), at the position the caller asked
/// for (top, bottom, N-th from the top: CR 401.7). Putting a card already in
/// the library back into it (scry, surveil, "the rest on the bottom", a
/// shuffle) is not a move. A token comes from no zone (CR 111.1-2, 111.6):
/// it never passes through a library.
/// </summary>
public sealed class LibraryFunnelTests : IDisposable
{
    private readonly IDisposable _scope = ZoneServiceRegistry.PushScope();
    private readonly TestGame _game = new();
    private IEventBus _bus => _game.Services.EventBus;
    private ReplacementBus _replacements => _game.Services.Replacements;
    private ZoneService _zones => _game.Services.Zones;
    private readonly List<CardMovedEvent> _moves = new();
    private readonly List<(ICard Card, ZoneType From, ZoneType To)> _outside = new();
    private Player _alice => _game.Alice;

    public LibraryFunnelTests()
    {
        ZoneServiceRegistry.Set(_alice, _zones);
        _bus.Subscribe<CardMovedEvent>(_moves.Add);
        _zones.ZoneChangedOutsideCommit += (c, f, t) => _outside.Add((c, f, t));
    }

    public void Dispose() => _scope.Dispose();

    private Creature In(ZoneType zone, string name = "Grizzly Bears")
    {
        var bears = new Creature(name, "{1}{G}", 2, 2);
        bears.SetOwner(_alice);
        bears.SetController(_alice);
        using (ZoneServiceRegistry.PushScope())
        {
            _alice.Zones.GetZone(zone).AddCard(bears);
        }
        return bears;
    }

    private List<ICard> Library() => _alice.Zones.Library.GetCards().ToList();

    [Fact]
    public void AGraveyardCardPutOnTheBottom_IsOneZoneChange_AnnouncedOnce()
    {
        var top = In(ZoneType.Library, "Forest");
        var wolf = In(ZoneType.Graveyard, "Young Wolf");
        var before = wolf.ZoneChangeCount;

        // Endurance's shape: take it out, add it (AddCard appends: the bottom).
        _alice.Zones.Graveyard.RemoveCard(wolf);
        _alice.Zones.Library.AddCard(wolf);

        wolf.Zone.Should().Be(ZoneType.Library);
        wolf.ZoneChangeCount.Should().Be(before + 1);
        Library().Should().Equal(top, wolf);
        _moves.Should().ContainSingle();
        _moves[0].Card.Should().BeSameAs(wolf);
        _moves[0].FromZone.Should().Be(ZoneType.Graveyard);
        _moves[0].ToZone.Should().Be(ZoneType.Library);
        _outside.Should().BeEmpty();
    }

    [Fact]
    public void ACardPutOnTop_OrNthFromTheTop_KeepsItsPosition()
    {
        var a = In(ZoneType.Library, "A");
        var b = In(ZoneType.Library, "B");
        var c = In(ZoneType.Library, "C");
        var onTop = In(ZoneType.Battlefield, "On Top");
        var third = In(ZoneType.Hand, "Third");

        _alice.Zones.Battlefield.RemoveCard(onTop);
        _alice.Zones.Library.InsertCardAt(0, onTop);
        _alice.Zones.Hand.RemoveCard(third);
        _alice.Zones.Library.InsertCardAt(2, third);

        Library().Should().Equal(onTop, a, third, b, c);
        _moves.Select(m => (m.Card, m.FromZone, m.ToZone)).Should().Equal(
            ((ICard)onTop, ZoneType.Battlefield, ZoneType.Library),
            ((ICard)third, ZoneType.Hand, ZoneType.Library));
    }

    [Fact]
    public void AMoveIntoALibrary_ConsultsReplacements()
    {
        _replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => i.ToZone == ZoneType.Library,
            (i, _) => i with { ToZone = ZoneType.Exile }));
        var bears = In(ZoneType.Graveyard);

        _alice.Zones.Graveyard.RemoveCard(bears);
        _alice.Zones.Library.InsertCardAt(0, bears);

        bears.Zone.Should().Be(ZoneType.Exile);
        _alice.Zones.Exile.ContainsCard(bears).Should().BeTrue();
        _alice.Zones.Library.ContainsCard(bears).Should().BeFalse();
        _moves.Should().ContainSingle().Which.ToZone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public void PuttingALibraryCardBackIntoTheLibrary_IsNotAMove()
    {
        var a = In(ZoneType.Library, "A");
        var b = In(ZoneType.Library, "B");
        var before = a.ZoneChangeCount;

        // Scry 1, bottom; then a shuffle.
        _alice.Zones.Library.RemoveCard(a);
        _alice.Zones.Library.AddCard(a);
        _alice.Zones.Library.Shuffle(new Majik.Core.Random.GameRandom(1));

        a.ZoneChangeCount.Should().Be(before, "the same object in the same zone (CR 400.7)");
        _alice.Zones.Library.Count.Should().Be(2);
        _moves.Should().BeEmpty();
        _outside.Should().BeEmpty();
        b.Zone.Should().Be(ZoneType.Library);
    }

    [Fact]
    public void ACallersSetZoneToLibrary_WithNoAdd_IsNotAZoneChange()
    {
        var bears = In(ZoneType.Graveyard);
        var before = bears.ZoneChangeCount;

        bears.SetZone(ZoneType.Library);

        bears.Zone.Should().Be(ZoneType.Graveyard, "the graveyard's list still holds it");
        bears.ZoneChangeCount.Should().Be(before);
        _moves.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATokenComesFromNoZone_NotFromALibrary(bool passZoneService)
    {
        var token = TokenFactory.CreateOnBattlefield(
            new TokenFactory.TokenSpec("Spirit", 1, 1), _alice, passZoneService ? _zones : null);

        token.Zone.Should().Be(ZoneType.Battlefield);
        token.ZoneChangeCount.Should().Be(1);
        token.WasPlacedFromLibrary.Should().BeFalse("a token is not put onto the battlefield from a library");
        _alice.Zones.Library.Count.Should().Be(0);
        _moves.Should().ContainSingle();
        _moves[0].FromZone.Should().Be(ZoneType.None, "CR 111.1-2: a token is created on the battlefield");
        _moves[0].ToZone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void AnEffectThatStopsCreatureCardsFromLibraries_DoesNotStopACreatureToken()
    {
        // Grafdigger's Cage's replacement (CR 111.6: a token is not a card,
        // and it does not come from a library).
        var cage = new Artifact("Grafdigger's Cage", "{1}");
        cage.SetOwner(_alice);
        cage.SetController(_alice);
        using (ZoneServiceRegistry.PushScope()) _alice.Zones.Battlefield.AddCard(cage);
        new GrafdiggersCageStaticEffect(cage, _replacements, _bus).Attach();
        var card = In(ZoneType.Library);
        _zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, _alice);
        card.Zone.Should().Be(ZoneType.Library, "the Cage stops a creature card from a library");

        var token = TokenFactory.CreateOnBattlefield(new TokenFactory.TokenSpec("Zombie", 2, 2), _alice, _zones);

        token.Zone.Should().Be(ZoneType.Battlefield);
        _alice.Zones.Battlefield.ContainsCard(token).Should().BeTrue();
    }

    [Fact]
    public void AMulliganReturn_IsOneZoneChange_NotAnnounced()
    {
        var card = In(ZoneType.Hand);
        var before = card.ZoneChangeCount;

        ZoneService.PutIntoLibraryForMulligan(card, _alice);

        card.Zone.Should().Be(ZoneType.Library);
        _alice.Zones.Hand.ContainsCard(card).Should().BeFalse();
        Library().Should().Equal(card);
        card.ZoneChangeCount.Should().Be(before + 1);
        _moves.Should().BeEmpty("CR 103.5: the opening hand's return is not a move a client shows");
        _outside.Should().BeEmpty();
    }
}
