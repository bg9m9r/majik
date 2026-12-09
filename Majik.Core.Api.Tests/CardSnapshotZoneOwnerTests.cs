using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>#4397 (zone fan step 1, CR 400.2): every card snapshot states its zone and owner.</summary>
public class CardSnapshotZoneOwnerTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private GameStateDto View(Player? viewer) =>
        StateSnapshotter.Snapshot(
            Guid.NewGuid(), 1, StepStateType.PreCombatMain, _alice,
            new[] { _alice, _bob }, _game.Services.Stack, viewer);

    private PlayerDto Of(GameStateDto s, Player p) => s.Players.Single(x => x.Id == p.Id);

    private Creature NewBear(Player owner, ZoneType zone)
    {
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = owner };
        _game.Place(owner, bear, ZoneType.Library);
        _game.Services.Zones.MoveCardTo(bear, zone, controller: owner);
        return bear;
    }

    [Fact]
    public void GraveyardCard_ReportsGraveyardAndOwner()
    {
        NewBear(_alice, ZoneType.Graveyard);
        var dto = Of(View(null), _alice).Graveyard.Cards.Single();
        dto.Zone.Should().Be("Graveyard");
        dto.OwnerId.Should().Be(_alice.Id);
    }

    [Fact]
    public void ExileCard_ReportsExile()
    {
        NewBear(_alice, ZoneType.Exile);
        var dto = Of(View(null), _alice).Exile.Cards.Single();
        dto.Zone.Should().Be("Exile");
        dto.OwnerId.Should().Be(_alice.Id);
    }

    [Fact]
    public void BattlefieldPermanent_ReportsBattlefield()
    {
        NewBear(_alice, ZoneType.Battlefield);
        var dto = Of(View(_bob), _alice).Battlefield.Cards.Single();
        dto.Zone.Should().Be("Battlefield");
        dto.OwnerId.Should().Be(_alice.Id);
    }

    [Fact]
    public void OwnHandCard_ReportsHand()
    {
        NewBear(_alice, ZoneType.Hand);
        var dto = Of(View(_alice), _alice).Hand.Cards.Single();
        dto.Zone.Should().Be("Hand");
        dto.OwnerId.Should().Be(_alice.Id);
    }

    [Fact]
    public void HiddenLibraryPlaceholders_CarryZoneAndOwnerOnly()
    {
        for (var i = 0; i < 3; i++)
            _game.Place(_alice, new Land($"Forest {i}") { Owner = _alice }, ZoneType.Library);
        var cards = Of(View(_alice), _alice).Library.Cards;
        cards.Should().HaveCount(3);
        cards.Should().OnlyContain(c =>
            c.InstanceId == Guid.Empty && c.Name == "(hidden)" && c.Zone == "Library" && c.OwnerId == _alice.Id);
    }

    [Fact]
    public void OpponentHiddenHandPlaceholder_CarryZoneAndOwnerOnly()
    {
        NewBear(_alice, ZoneType.Hand);
        var dto = Of(View(_bob), _alice).Hand.Cards.Single();
        dto.InstanceId.Should().Be(Guid.Empty);
        dto.Name.Should().Be("(hidden)");
        dto.Zone.Should().Be("Hand");
        dto.OwnerId.Should().Be(_alice.Id);
    }

    [Fact]
    public void FaceDownExile_ToNonLooker_ReportsExileWithoutIdentity()
    {
        var card = new Creature("Secret", "1G", 2, 2) { Owner = _alice };
        _game.Place(_alice, card, ZoneType.Library);
        _game.Services.Zones.ExileFaceDown(card, ZoneType.Library, new[] { _alice }, _alice);

        var dto = Of(View(_bob), _alice).Exile.Cards.Single();
        dto.IsFaceDown.Should().BeTrue();
        dto.Zone.Should().Be("Exile");
        dto.OwnerId.Should().Be(_alice.Id);
        dto.FaceDownCard.Should().BeNull();
        dto.Name.Should().NotBe("Secret");
    }

    [Fact]
    public void FaceDownPermanent_ToOpponent_ReportsBattlefieldWithoutIdentity()
    {
        var bear = NewBear(_alice, ZoneType.Battlefield);
        bear.MarkFaceDown();
        var dto = Of(View(_bob), _alice).Battlefield.Cards.Single();
        dto.IsFaceDown.Should().BeTrue();
        dto.Zone.Should().Be("Battlefield");
        dto.OwnerId.Should().Be(_alice.Id);
        dto.FaceDownCard.Should().BeNull();
    }

    [Fact]
    public void ImprintedCard_ReportsItsOwnZone()
    {
        var host = new Creature("Host", "2", 1, 1) { Owner = _alice };
        _game.Place(_alice, host, ZoneType.Library);
        _game.Services.Zones.MoveCardTo(host, ZoneType.Battlefield, controller: _alice);
        var imprinted = new Creature("Imprinted", "G", 1, 1) { Owner = _alice };
        _game.Place(_alice, imprinted, ZoneType.Library);
        _game.Services.Zones.MoveCardTo(imprinted, ZoneType.Exile);
        host.AddImprinted(imprinted);

        var dto = Of(View(null), _alice).Battlefield.Cards.Single();
        dto.Zone.Should().Be("Battlefield");
        dto.ImprintedCards!.Single().Zone.Should().Be("Exile");
    }

    [Fact]
    public void OwnerlessCard_HasNullOwnerId()
    {
        var token = new Creature("Token", "", 1, 1);
        // The harness' Place would give the card an owner; the game's does not.
        _game.Game.Place(_alice, token, ZoneType.Battlefield);
        var dto = Of(View(null), _alice).Battlefield.Cards.Single();
        dto.OwnerId.Should().BeNull();
    }

    // ── prompt candidates ───────────────────────────────────────────────

    private List<Land> Library(Player owner, int n)
    {
        var l = new List<Land>();
        for (var i = 0; i < n; i++)
        {
            var c = new Land($"Forest {i}") { Owner = owner };
            _game.Place(owner, c, ZoneType.Library);
            l.Add(c);
        }
        return l;
    }

    [Fact]
    public void LibrarySearchPrompt_CandidatesAndLibraryView_ReportLibrary()
    {
        var lib = Library(_alice, 5);
        var agent = new RemoteAgent(_alice);
        _ = agent.ChooseLibraryPickAsync(ctx: null, lib.Take(2).ToList<ICard>(), "land card", optional: true);

        var p = agent.PendingPayload!;
        p.Candidates!.Concat(p.LibraryView!).Should().OnlyContain(c => c.Zone == "Library" && c.OwnerId == _alice.Id);
    }

    [Fact]
    public void ScryPrompt_Cards_ReportLibrary()
    {
        var lib = Library(_alice, 3);
        var agent = new RemoteAgent(_alice);
        _ = agent.ChooseScryDecisionAsync(ctx: null, lib.Take(2).ToList<ICard>());
        agent.PendingPayload!.ScryView!.Should().OnlyContain(c => c.Zone == "Library" && c.OwnerId == _alice.Id);
    }

    [Fact]
    public void SurveilPrompt_Cards_ReportLibrary()
    {
        var lib = Library(_alice, 3);
        var agent = new RemoteAgent(_alice);
        _ = agent.ChooseSurveilDecisionAsync(ctx: null, lib.Take(2).ToList<ICard>());
        agent.PendingPayload!.SurveilView!.Should().OnlyContain(c => c.Zone == "Library" && c.OwnerId == _alice.Id);
    }

    [Fact]
    public void WishPrompt_Candidates_ReportSideboard()
    {
        var facade = GameFacade.Create("Alice", "Bob", Array.Empty<ICard>(), Array.Empty<ICard>());
        var wishes = new List<ICard> { new Instant("Wish A", "R"), new Instant("Wish B", "R") };
        facade.PopulateSideboard(facade.Alice, wishes);

        var agent = new RemoteAgent(facade.Alice);
        _ = agent.ChooseFromPileAsync(facade.Alice, facade.Alice.Zones.Sideboard.GetCards().ToList(), "choose a card from outside the game", optional: false, BotIntent.None);

        var p = agent.PendingPayload!;
        p.Candidates.Should().HaveCount(2);
        p.Candidates!.Should().OnlyContain(c => c.Zone == "Sideboard" && c.OwnerId == facade.Alice.Id);
    }

    [Fact]
    public void GraveyardTargetPrompt_Candidates_ReportGraveyard()
    {
        var dead = NewBear(_alice, ZoneType.Graveyard);
        var agent = new RemoteAgent(_alice, id => id == dead.InstanceId ? dead : null);
        var req = new Majik.Core.Players.Agents.TargetRequest(
            Description: "target card in a graveyard", MinTargets: 1, MaxTargets: 1,
            LegalCandidates: new object[] { dead }, Intent: BotIntent.None);
        var ctx = new Majik.Core.Game.GameContext(
            _alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _game.Services.Stack);
        _ = agent.ChooseTargetsAsync(ctx, req);

        agent.PendingPayload!.Candidates!.Should().ContainSingle()
            .Which.Should().Match<CardSnapshotDto>(c => c.Zone == "Graveyard" && c.OwnerId == _alice.Id);
    }
}
