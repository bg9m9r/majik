using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4814 — every "each player" line of a playable implemented card, at a
/// table of three: Alice, Bob and Carol are each affected (CR 101.4 where they
/// choose), and "each player's upkeep" comes round for every seat. Carol, the
/// third seat, is the one a "you and the opponent" shortcut misses. Each proof
/// plays the card built by name in a real game and is claimed in
/// <c>three-seat-proofs.tsv</c>.
/// </summary>
public class ThreeSeatEachPlayerTests
{
    private const OpponentWordings Each = OpponentWordings.EachPlayer;

    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;
    private Player[] Everyone => [Alice, Bob, Carol];

    private void GiveLibrary(Player player, int cards, string name = "Island")
    {
        for (var i = 0; i < cards; i++) _game.Place(player, name, ZoneType.Library);
    }

    private Dictionary<Player, Card> GiveEach(string name, ZoneType zone = ZoneType.Battlefield) =>
        Everyone.ToDictionary(p => p, p => _game.Place(p, name, zone));

    private void EveryoneIsAt(int life)
    {
        foreach (var player in Everyone) player.LifeTotal.Should().Be(life, $"{player.Name} is a player too");
    }

    private async Task CastAsync(string spell, string mana, params object[] targets)
    {
        var card = _game.Place(Alice, spell, ZoneType.Hand);
        _game.AddMana(Alice, mana);
        (await _game.CastAsync(Alice, card, targets)).Should().BeTrue($"{spell} is cast");
        await _game.ResolveAsync();
    }

    private static IActivatedAbility Activated(Card card) =>
        card.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

    private async Task UpkeepOfAsync(Player player, int turn)
    {
        _game.SetTurn(player, StepStateType.Untap, turn);
        await _game.BeginStepAsync(StepStateType.Upkeep);
    }

    // ── Spells ──────────────────────────────────────────────────────────

    [Theory]
    [ThreeSeatCase("Flame Rift", 1, Each, "1R", 4)]
    public async Task ASpell_DamagesEachPlayer(string spell, string mana, int damage)
    {
        await CastAsync(spell, mana);

        EveryoneIsAt(20 - damage);
    }

    [Fact]
    [ThreeSeatProof("Slagstorm", 3, Each)]
    public async Task Slagstorm_SecondMode_DamagesEachPlayer()
    {
        _game.Script(Alice).QueueMode(1);

        await CastAsync("Slagstorm", "1RR");

        EveryoneIsAt(17);
    }

    [Fact]
    [ThreeSeatProof("Earthquake", 1, Each)]
    public async Task Earthquake_DamagesEachPlayerAndEachCreatureWithoutFlying()
    {
        var bears = GiveEach("Grizzly Bears");
        _game.Script(Alice).QueueX(2);

        await CastAsync("Earthquake", "2R");

        EveryoneIsAt(18);
        foreach (var bear in bears.Values) bear.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [ThreeSeatProof("All Is Dust", 1, Each)]
    public async Task AllIsDust_EachPlayerSacrificesTheirColoredPermanents()
    {
        var colored = GiveEach("Grizzly Bears");
        var colorless = GiveEach("Memnite");

        await CastAsync("All Is Dust", "7");

        foreach (var card in colored.Values) card.Zone.Should().Be(ZoneType.Graveyard);
        foreach (var card in colorless.Values) card.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [ThreeSeatProof("Smallpox", 1, Each)]
    public async Task Smallpox_EachPlayerLosesOneDiscardsAndSacrificesACreatureAndALand()
    {
        var held = GiveEach("Island", ZoneType.Hand);
        var creatures = GiveEach("Grizzly Bears");
        var lands = GiveEach("Forest");

        await CastAsync("Smallpox", "BB");

        EveryoneIsAt(19);
        foreach (var card in held.Values.Concat(creatures.Values).Concat(lands.Values))
            card.Zone.Should().Be(ZoneType.Graveyard, $"{card.Owner!.Name} is a player too");
    }

    [Fact]
    [ThreeSeatProof("Living End", 2, Each)]
    public async Task LivingEnd_EachPlayerSwapsTheirCreaturesWithTheirGraveyard()
    {
        var buried = GiveEach("Colossal Dreadmaw", ZoneType.Graveyard);
        var living = GiveEach("Grizzly Bears");
        // Living End has no mana cost: Violent Outburst's cascade casts it (CR 702.85a).
        _game.Place(Alice, "Living End", ZoneType.Library);
        _game.Script(Alice).QueueYesNo(true);

        await CastAsync("Violent Outburst", "1RG");

        foreach (var card in buried.Values) card.Zone.Should().Be(ZoneType.Battlefield, $"{card.Owner!.Name} is a player too");
        foreach (var card in living.Values) card.Zone.Should().Be(ZoneType.Graveyard, $"{card.Owner!.Name} is a player too");
    }

    // ── When this enters ────────────────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Fanatic of the Harrowing", 1, Each)]
    public async Task FanaticOfTheHarrowing_EachPlayerDiscards_AndYouDraw()
    {
        GiveLibrary(Alice, 1);
        var held = GiveEach("Forest", ZoneType.Hand);
        _game.Enter(Alice, "Fanatic of the Harrowing");

        await _game.ResolveAsync();

        foreach (var card in held.Values) card.Zone.Should().Be(ZoneType.Graveyard, $"{card.Owner!.Name} is a player too");
        Alice.Zones.Hand.Count.Should().Be(1, "Alice discarded, so she draws");
        Bob.Zones.Hand.Count.Should().Be(0);
        Carol.Zones.Hand.Count.Should().Be(0);
    }

    [Fact]
    [ThreeSeatProof("Plaguecrafter", 1, Each)]
    public async Task Plaguecrafter_EachPlayerSacrifices_AndAPlayerWhoCannotDiscards()
    {
        // Bob has a creature; Carol has none and discards. Alice sacrifices the Plaguecrafter.
        var bobs = _game.Place(Bob, "Grizzly Bears");
        var bobsCard = _game.Place(Bob, "Island", ZoneType.Hand);
        var carolsCard = _game.Place(Carol, "Island", ZoneType.Hand);
        var crafter = _game.Enter(Alice, "Plaguecrafter");

        await _game.ResolveAsync();

        crafter.Zone.Should().Be(ZoneType.Graveyard);
        bobs.Zone.Should().Be(ZoneType.Graveyard);
        bobsCard.Zone.Should().Be(ZoneType.Hand, "Bob sacrificed");
        carolsCard.Zone.Should().Be(ZoneType.Graveyard, "Carol could not sacrifice");
    }

    [Fact]
    [ThreeSeatProof("Sunspine Lynx", 3, Each)]
    public async Task SunspineLynx_DamagesEachPlayerForTheirNonbasicLands()
    {
        _game.Place(Bob, "Stomping Ground");
        _game.Place(Carol, "Stomping Ground");
        _game.Place(Carol, "Steam Vents");
        _game.Place(Alice, "Forest");
        _game.Enter(Alice, "Sunspine Lynx");

        await _game.ResolveAsync();

        Alice.LifeTotal.Should().Be(20, "a basic land does not count");
        Bob.LifeTotal.Should().Be(19);
        Carol.LifeTotal.Should().Be(18);
    }

    // ── Activated and loyalty abilities ─────────────────────────────────

    [Theory]
    [ThreeSeatCase("Geier Reach Sanitarium", 2, Each, 0)]
    [ThreeSeatCase("Mikokoro, Center of the Sea", 2, Each, 1)]
    public async Task ALand_EachPlayerDraws(string land, int kept)
    {
        foreach (var player in Everyone) GiveLibrary(player, 1);
        var card = _game.Place(Alice, land);
        _game.AddMana(Alice, "2");

        (await _game.ActivateAsync(Alice, Activated(card))).Should().BeTrue();
        await _game.ResolveAsync();

        foreach (var player in Everyone)
        {
            player.Zones.Library.Count.Should().Be(0, $"{player.Name} drew");
            player.Zones.Hand.Count.Should().Be(kept);
            player.Zones.Graveyard.Count.Should().Be(1 - kept);
        }
    }

    [Fact]
    [ThreeSeatProof("Faerie Mastermind", 4, Each)]
    public async Task FaerieMastermind_EachPlayerDraws()
    {
        foreach (var player in Everyone) GiveLibrary(player, 1);
        var mastermind = _game.Place(Alice, "Faerie Mastermind");
        _game.AddMana(Alice, "3U");

        (await _game.ActivateAsync(Alice, Activated(mastermind))).Should().BeTrue();
        await _game.ResolveAsync();

        foreach (var player in Everyone) player.Zones.Hand.Count.Should().Be(1, $"{player.Name} is a player too");
    }

    [Fact]
    [ThreeSeatProof("Liliana of the Veil", 1, Each)]
    public async Task LilianaOfTheVeil_PlusOne_EachPlayerDiscards()
    {
        var held = GiveEach("Island", ZoneType.Hand);
        var liliana = _game.Place(Alice, "Liliana of the Veil");
        var plusOne = liliana.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1);

        await _game.ActAsync(Alice, new PriorityAction.ActivateLoyaltyAbility(plusOne, []));
        await _game.ResolveAsync();

        foreach (var card in held.Values) card.Zone.Should().Be(ZoneType.Graveyard, $"{card.Owner!.Name} is a player too");
    }

    [Fact]
    [ThreeSeatProof("Field of Ruin", 2, Each)]
    [ThreeSeatProof("Field of Ruin", 2, OpponentWordings.AnOpponent)]
    public async Task FieldOfRuin_DestroysTheThirdSeatsLand_AndEachPlayerFetchesABasic()
    {
        foreach (var player in Everyone) GiveLibrary(player, 1, "Forest");
        var carols = _game.Place(Carol, "Stomping Ground");
        var field = _game.Place(Alice, "Field of Ruin");
        _game.AddMana(Alice, "2");

        (await _game.ActivateAsync(Alice, Activated(field), carols)).Should().BeTrue();
        await _game.ResolveAsync();

        carols.Zone.Should().Be(ZoneType.Graveyard, "a land an opponent controls: Carol is one");
        foreach (var player in Everyone)
            player.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Forest", $"{player.Name} searches too");
    }

    // ── At the beginning of each player's upkeep or draw step ───────────

    [Theory]
    [ThreeSeatCase("Roiling Vortex", 1, Each, 1)]
    [ThreeSeatCase("Sulfuric Vortex", 1, Each, 2)]
    public async Task AtEachPlayersUpkeep_ThatPlayerIsDealtDamage(string card, int damage)
    {
        _game.Place(Alice, card);

        await UpkeepOfAsync(Bob, 2);
        Bob.LifeTotal.Should().Be(20 - damage);
        Carol.LifeTotal.Should().Be(20, "it is Bob's upkeep");

        await UpkeepOfAsync(Carol, 3);
        Carol.LifeTotal.Should().Be(20 - damage, "Carol's upkeep is a player's upkeep too");

        await UpkeepOfAsync(Alice, 4);
        Alice.LifeTotal.Should().Be(20 - damage);
        Bob.LifeTotal.Should().Be(20 - damage, "once, at his own upkeep");
    }

    [Fact]
    [ThreeSeatProof("Gibbering Descent", 1, Each)]
    public async Task GibberingDescent_AtEachPlayersUpkeep_ThatPlayerLosesOneAndDiscards()
    {
        var held = GiveEach("Island", ZoneType.Hand);
        _game.Place(Alice, "Gibbering Descent");

        await UpkeepOfAsync(Bob, 2);
        held[Bob].Zone.Should().Be(ZoneType.Graveyard);
        Bob.LifeTotal.Should().Be(19);
        held[Carol].Zone.Should().Be(ZoneType.Hand, "it is Bob's upkeep");

        await UpkeepOfAsync(Carol, 3);
        held[Carol].Zone.Should().Be(ZoneType.Graveyard, "Carol's upkeep is a player's upkeep too");
        Carol.LifeTotal.Should().Be(19);
        Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    [ThreeSeatProof("Necrogoyf", 2, Each)]
    public async Task Necrogoyf_AtEachPlayersUpkeep_ThatPlayerDiscards()
    {
        var held = GiveEach("Island", ZoneType.Hand);
        _game.Place(Alice, "Necrogoyf");

        await UpkeepOfAsync(Bob, 2);
        held[Bob].Zone.Should().Be(ZoneType.Graveyard);
        held[Carol].Zone.Should().Be(ZoneType.Hand, "it is Bob's upkeep");

        await UpkeepOfAsync(Carol, 3);
        held[Carol].Zone.Should().Be(ZoneType.Graveyard, "Carol's upkeep is a player's upkeep too");

        await UpkeepOfAsync(Alice, 4);
        held[Alice].Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [ThreeSeatProof("Asylum Visitor", 1, Each)]
    public async Task AsylumVisitor_AtEachPlayersUpkeep_IfThatPlayerHasNoHand_YouDrawAndLoseOne()
    {
        GiveLibrary(Alice, 3);
        _game.Place(Bob, "Island", ZoneType.Hand);
        _game.Place(Alice, "Asylum Visitor");

        await UpkeepOfAsync(Bob, 2);
        Alice.Zones.Hand.Count.Should().Be(0, "Bob has a card in hand");

        await UpkeepOfAsync(Carol, 3);
        Alice.Zones.Hand.Count.Should().Be(1, "Carol's hand is empty at her upkeep");
        Alice.LifeTotal.Should().Be(19);
        Carol.LifeTotal.Should().Be(20, "you lose the life, not that player");
    }

    [Fact]
    [ThreeSeatProof("Howling Mine", 1, Each)]
    public async Task HowlingMine_AtEachPlayersDrawStep_ThatPlayerDrawsAnAdditionalCard()
    {
        foreach (var player in Everyone) GiveLibrary(player, 4);
        _game.Place(Alice, "Howling Mine");

        await _game.RunTurnAsync(Bob, 2);
        Bob.Zones.Hand.Count.Should().Be(2, "his draw and the Mine's");
        Carol.Zones.Hand.Count.Should().Be(0, "it was Bob's draw step");

        await _game.RunTurnAsync(Carol, 3);
        Carol.Zones.Hand.Count.Should().Be(2, "Carol's draw step is a player's draw step too");
        Alice.Zones.Hand.Count.Should().Be(0);
    }

    // ── Whenever this attacks ───────────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Etali, Primal Storm", 1, Each)]
    public async Task Etali_WhenItAttacks_ExilesTheTopCardOfEachPlayersLibrary()
    {
        var etali = (Creature)_game.Place(Alice, "Etali, Primal Storm");
        // Alice draws for her turn before she attacks: her Forest is second from the top.
        var drawn = _game.Place(Alice, "Swamp", ZoneType.Library);
        var tops = new Dictionary<Player, Card>();
        foreach (var player in Everyone)
        {
            tops[player] = _game.Place(player, "Forest", ZoneType.Library);
            GiveLibrary(player, 2);
        }
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(etali, Bob)]));

        await _game.RunTurnAsync(Alice);

        drawn.Zone.Should().Be(ZoneType.Hand);
        foreach (var player in Everyone)
            player.Zones.Exile.GetCards().Should().Equal([tops[player]], $"the top card of {player.Name}'s library");
    }

    // ── Each player can't ───────────────────────────────────────────────

    [Theory]
    [ThreeSeatCase("Eidolon of Rhetoric", 1, Each)]
    [ThreeSeatCase("Ethersworn Canonist", 1, Each)]
    public async Task EachPlayer_CastsOnlyOneSpellATurn(string card)
    {
        _game.Place(Alice, card);

        var turn = 1;
        foreach (var player in Everyone)
        {
            _game.SetTurn(player, StepStateType.PreCombatMain, turn++);
            var first = _game.Place(player, "Lightning Bolt", ZoneType.Hand);
            var second = _game.Place(player, "Lightning Bolt", ZoneType.Hand);
            _game.AddMana(player, "RR");
            var other = ReferenceEquals(player, Bob) ? Carol : Bob;

            (await _game.CastAsync(player, first, other)).Should().BeTrue($"{player.Name}'s first spell this turn");
            await _game.ResolveAsync();
            (await _game.CastAsync(player, second, other)).Should().BeFalse($"{player.Name} is a player too: no second spell this turn");
        }
    }

    // ── When you cast this spell ────────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Scourge of the Skyclaves", 2, Each)]
    public async Task ScourgeOfTheSkyclaves_Kicked_EachPlayerLosesHalfTheirLifeRoundedUp()
    {
        Bob.LifeTotal.Should().Be(20);
        var scourge = _game.Place(Alice, "Scourge of the Skyclaves", ZoneType.Hand);
        _game.AddMana(Alice, "1B4B");

        (await _game.ActAsync(Alice, new PriorityAction.CastSpell(scourge, [],
            AdditionalCosts: [Majik.Core.CardData.Factories.ScourgeOfTheSkyclavesFactory.BuildAdditionalCost(scourge)]))).Should().BeTrue();
        await _game.ResolveAsync();

        EveryoneIsAt(10);
    }

    [Fact]
    [ThreeSeatProof("Bringer of the Last Gift", 2, Each)]
    public async Task BringerOfTheLastGift_Cast_EachPlayerSacrificesTheirCreaturesAndReturnsTheirDead()
    {
        var buried = GiveEach("Colossal Dreadmaw", ZoneType.Graveyard);
        var living = GiveEach("Grizzly Bears");
        var bringer = _game.Place(Alice, "Bringer of the Last Gift", ZoneType.Hand);
        _game.AddMana(Alice, "6BB");

        (await _game.CastAsync(Alice, bringer)).Should().BeTrue();
        await _game.ResolveAsync();

        bringer.Zone.Should().Be(ZoneType.Battlefield);
        foreach (var card in living.Values) card.Zone.Should().Be(ZoneType.Graveyard, $"{card.Owner!.Name} is a player too");
        foreach (var card in buried.Values) card.Zone.Should().Be(ZoneType.Battlefield, $"{card.Owner!.Name} is a player too");
    }
}
