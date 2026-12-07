using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4782 — card text that names opponents, at a table of three (CR 102.2,
/// 102.3). Carol, the third seat, is the one a "first other player" shortcut
/// never reaches.
/// </summary>
public class ThreeSeatOpponentTests
{
    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;

    // ── "each opponent" ─────────────────────────────────────────────────

    [Fact]
    public async Task CauldronFamiliar_EachOpponentLosesLife()
    {
        _game.Enter(Alice, "Cauldron Familiar");

        await _game.ResolveAsync();

        Bob.LifeTotal.Should().Be(19);
        Carol.LifeTotal.Should().Be(19);
        Alice.LifeTotal.Should().Be(21);
    }

    [Fact]
    public async Task GrayMerchant_EachOpponentLosesDevotion_AndYouGainWhatWasLost()
    {
        _game.Enter(Alice, "Gray Merchant of Asphodel");

        await _game.ResolveAsync();

        Bob.LifeTotal.Should().Be(18);
        Carol.LifeTotal.Should().Be(18);
        Alice.LifeTotal.Should().Be(24, "the life lost this way is Bob's and Carol's");
    }

    [Fact]
    public async Task GrayMerchant_SkipsAnOpponentWhoHasLeft()
    {
        // CR 800.4a — a player who has left the game is no longer an opponent.
        Bob.MarkLost();
        _game.Enter(Alice, "Gray Merchant of Asphodel");

        await _game.ResolveAsync();

        Bob.LifeTotal.Should().Be(20, "Bob has left the game");
        Carol.LifeTotal.Should().Be(18);
        Alice.LifeTotal.Should().Be(22, "only Carol's life was lost");
    }

    // ── "target opponent" ───────────────────────────────────────────────

    [Theory]
    [InlineData("Vito, Thorn of the Dusk Rose")]
    [InlineData("Enduring Tenacity")]
    public async Task LifegainDrain_OnlyTheTargetedOpponentLoses(string card)
    {
        _game.Place(Alice, card);
        _game.Script(Alice).QueueTargets([Carol]);

        // Published by hand: a life change does not announce itself yet (#4752).
        using (_game.Game.EnterScope())
            _game.Services.EventBus.Publish(new LifeChangedEvent(Alice, 20, 23));
        await _game.ResolveAsync();

        Carol.LifeTotal.Should().Be(17);
        Bob.LifeTotal.Should().Be(20, "one opponent was targeted, not each");
    }

    [Fact]
    [ThreeSeatProof("Abraded Bluffs", 2, OpponentWordings.TargetOpponent)]
    public async Task AbradedBluffs_DamagesTheTargetedOpponent()
    {
        _game.Script(Alice).QueueTargets([Carol]);
        _game.Enter(Alice, "Abraded Bluffs");

        await _game.ResolveAsync();

        Carol.LifeTotal.Should().Be(19);
        Bob.LifeTotal.Should().Be(20);
        Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task AbradedBluffs_DoesNotOfferAnOpponentWithHexproof()
    {
        // CR 702.11b / 115.4 — a player with hexproof (Leyline of Sanctity) can't
        // be the target of Alice's abilities, so Bob is the only opponent
        // offered. The grant is made directly: the card built by name does not
        // grant it yet (#3908).
        using (_game.Game.EnterScope())
            Majik.Core.Rules.PlayerStaticAbilities.AddHexproof(new object(), Carol);
        Carol.HasHexproof.Should().BeTrue();
        _game.Script(Alice).QueueTargets([Bob]);
        _game.Enter(Alice, "Abraded Bluffs");

        await _game.ResolveAsync();

        _game.Script(Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().Equal(Bob);
        Bob.LifeTotal.Should().Be(19);
        Carol.LifeTotal.Should().Be(20);
    }

    [Fact]
    [ThreeSeatProof("Forbidden Orchard", 2, OpponentWordings.TargetOpponent)]
    public async Task ForbiddenOrchard_TheTargetedOpponentGetsTheSpirit()
    {
        var orchard = _game.Place(Alice, "Forbidden Orchard");
        _game.Script(Alice).QueueTargets([Carol]);

        await _game.ActAsync(Alice, new PriorityAction.ActivateManaAbility(
            orchard, orchard.Abilities.OfType<ManaAbility>().First()));
        await _game.ResolveAsync();

        Carol.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Spirit");
        Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    // ── "target player" bound from oracle text ──────────────────────────

    [Theory]
    [InlineData("Sunscorched Desert")]
    [InlineData("Piranha Marsh")]
    public async Task BoundEtbAgainstAPlayer_ReachesTheChosenSeat(string land)
    {
        _game.Script(Alice).QueueTargets([Carol]);
        _game.Enter(Alice, land);

        await _game.ResolveAsync();

        Carol.LifeTotal.Should().Be(19);
        Bob.LifeTotal.Should().Be(20);
        Alice.LifeTotal.Should().Be(20);
    }

    // ── "an opponent" (not targeted): the controller chooses ────────────

    [Fact]
    [ThreeSeatProof("Tasigur, the Golden Fang", 2, OpponentWordings.AnOpponent)]
    public async Task Tasigur_YouChooseWhichOpponentPicks_AndThatSeatPicks()
    {
        var tasigur = _game.Place(Alice, "Tasigur, the Golden Fang");
        _game.Place(Alice, "Island", ZoneType.Library);
        _game.Place(Alice, "Island", ZoneType.Library);
        _game.Place(Alice, "Grizzly Bears", ZoneType.Graveyard);
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Graveyard);
        _game.AddMana(Alice, "GGGG");
        _game.Script(Alice).QueueChoice(players => players.Where(p => ReferenceEquals(p, Carol)).ToList());
        _game.Script(Carol).QueueChoice(cards => cards.Where(c => ReferenceEquals(c, bolt)).ToList());

        await _game.ActivateAsync(Alice, tasigur.Abilities.OfType<IActivatedAbility>().Single());
        await _game.ResolveAsync();

        bolt.Zone.Should().Be(ZoneType.Hand, "Carol was asked, and chose it");
    }

    [Fact]
    [ThreeSeatProof("Recross the Paths", 1, OpponentWordings.AnOpponent)]
    public async Task RecrossThePaths_YouChooseTheOpponentToClashWith()
    {
        _game.Place(Alice, "Forest", ZoneType.Library);
        _game.Place(Alice, "Colossal Dreadmaw", ZoneType.Library);
        _game.Place(Bob, "Emrakul, the Aeons Torn", ZoneType.Library);
        _game.Place(Carol, "Island", ZoneType.Library);
        var recross = _game.Place(Alice, "Recross the Paths", ZoneType.Hand);
        _game.AddMana(Alice, "2G");
        _game.Script(Alice).QueueChoice(players => players.Where(p => ReferenceEquals(p, Carol)).ToList());

        await _game.CastAsync(Alice, recross);
        await _game.ResolveAsync();

        recross.Zone.Should().Be(ZoneType.Hand,
            "the clash with Carol is won; against Bob, the first other seat, it would be lost");
    }

    // ── "an opponent controls" / "your opponents control" ───────────────

    [Fact]
    [ThreeSeatProof("Exotic Orchard", 1, OpponentWordings.AnOpponent)]
    public void ExoticOrchard_ReadsTheThirdSeatsLands()
    {
        var orchard = _game.Place(Alice, "Exotic Orchard");
        _game.Place(Bob, "Mountain");
        _game.Place(Carol, "Forest");

        var usable = orchard.Abilities.OfType<ManaAbility>().Where(a => a.CanActivate()).ToList();

        usable.Should().ContainSingle(a => a.ManaGenerated.Green == 1, "Carol's Forest could produce it");
        usable.Should().ContainSingle(a => a.ManaGenerated.Red == 1, "Bob's Mountain could produce it");
    }

    [Fact]
    [ThreeSeatProof("Banishing Light", 1, OpponentWordings.AnOpponent)]
    public async Task BanishingLight_MayExileTheThirdSeatsPermanent()
    {
        var theirs = _game.Place(Carol, "Grizzly Bears");
        _game.Script(Alice).QueueTargets([theirs]);
        _game.Enter(Alice, "Banishing Light");

        await _game.ResolveAsync();

        theirs.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    [ThreeSeatProof("Authority of the Consuls", 1, OpponentWordings.AnOpponent)]
    [ThreeSeatProof("Authority of the Consuls", 2, OpponentWordings.AnOpponent)]
    public async Task AuthorityOfTheConsuls_SeesTheThirdSeatsCreatureEnter()
    {
        _game.Place(Alice, "Authority of the Consuls");

        var theirs = (Creature)_game.Enter(Carol, "Grizzly Bears");
        await _game.ResolveAsync();

        theirs.IsTapped.Should().BeTrue();
        Alice.LifeTotal.Should().Be(21);
    }
}
