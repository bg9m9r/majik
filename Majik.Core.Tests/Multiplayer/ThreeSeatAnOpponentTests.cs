using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4815 — the lines that say "an opponent" without targeting one, at a table
/// of three (CR 102.2, 102.3): "whenever an opponent …" sees each of the two
/// opponents and never the controller, and "that player" is the one who did
/// it; "if an opponent …" is true when the third seat alone makes it so; a
/// replacement for "an opponent's" cards covers both; and where an opponent
/// decides, both are asked or the controller chooses which. Each proof plays
/// the card built by name in a real game and is claimed in
/// <c>three-seat-proofs.tsv</c>.
/// </summary>
public class ThreeSeatAnOpponentTests
{
    private const OpponentWordings An = OpponentWordings.AnOpponent;

    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;
    private Player[] Everyone => [Alice, Bob, Carol];
    private Player[] Opponents => [Bob, Carol];

    [Fact]
    [ThreeSeatProof("Vorinclex, Monstrous Raider", 3, An)]
    public async Task Vorinclex_HalvesCountersPutByEitherOpponent()
    {
        _game.Enter(Alice, "Vorinclex, Monstrous Raider");
        foreach (var player in Everyone)
        {
            _game.Enter(player, "Whirler Virtuoso");
            await _game.ResolveAsync();
        }

        Alice.EnergyCounters.Should().Be(6);
        Bob.EnergyCounters.Should().Be(1);
        Carol.EnergyCounters.Should().Be(1);
    }

    private void GiveLibrary(Player player, int cards, string name = "Island")
    {
        for (var i = 0; i < cards; i++) _game.Place(player, name, ZoneType.Library);
    }

    private Dictionary<Player, Card> GiveEach(string name, ZoneType zone = ZoneType.Battlefield) =>
        Everyone.ToDictionary(p => p, p => _game.Place(p, name, zone));

    /// <summary>Something happens, by a spell of Alice's.</summary>
    private async Task DoAsync(Action what)
    {
        _game.PushSpell(Alice, new Sorcery("Probe", "{0}"), new Effect("probe", what));
        await _game.ResolveAsync();
    }

    /// <summary><paramref name="player"/> discards a card, by a spell of Alice's.</summary>
    private async Task DiscardOneAsync(Player player)
    {
        _game.PushSpell(Alice, new Sorcery("Probe", "{0}"), new Effect("probe", async rc =>
            await DiscardChoice.DiscardAsync(rc, player, 1)));
        await _game.ResolveAsync();
    }

    private async Task<bool> BoltAsync(Player caster, object target)
    {
        var bolt = _game.Place(caster, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(caster, "R");
        var cast = await _game.CastAsync(caster, bolt, target);
        await _game.ResolveAsync();
        return cast;
    }

    private static IActivatedAbility Activated(Card card) =>
        card.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

    private static int Power(Card card) => ((Creature)card).Power;

    /// <summary>Whether a request offered Carol's permanent, Bob's too, and not Alice's.</summary>
    private void OnlyTheOpponentsPermanentsWereOffered(Dictionary<Player, Card> each) =>
        _game.Script(Alice).TargetRequestsSeen
            .Where(r => r.LegalCandidates.Contains(each[Carol]))
            .Should().NotBeEmpty("Carol's permanent is one an opponent controls")
            .And.OnlyContain(r => r.LegalCandidates.Contains(each[Bob]) && !r.LegalCandidates.Contains(each[Alice]));

    // ── Whenever an opponent casts a spell ──────────────────────────────

    [Fact]
    [ThreeSeatProof("Cindervines", 1, An)]
    public async Task Cindervines_DamagesWhicheverOpponentCast()
    {
        _game.Place(Alice, "Cindervines");

        (await BoltAsync(Bob, Alice)).Should().BeTrue();
        Bob.LifeTotal.Should().Be(19);
        Carol.LifeTotal.Should().Be(20, "\"that player\" is Bob");

        (await BoltAsync(Carol, Alice)).Should().BeTrue();
        Carol.LifeTotal.Should().Be(19, "Carol is an opponent too");
        Bob.LifeTotal.Should().Be(19);

        (await BoltAsync(Alice, Bob)).Should().BeTrue();
        Alice.LifeTotal.Should().Be(14, "two Bolts; Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("Kambal, Consul of Allocation", 1, An)]
    public async Task Kambal_DrainsWhicheverOpponentCast()
    {
        _game.Place(Alice, "Kambal, Consul of Allocation");

        (await BoltAsync(Bob, Alice)).Should().BeTrue();
        Bob.LifeTotal.Should().Be(18);
        Carol.LifeTotal.Should().Be(20, "\"that player\" is Bob");
        Alice.LifeTotal.Should().Be(19);

        (await BoltAsync(Carol, Alice)).Should().BeTrue();
        Carol.LifeTotal.Should().Be(18, "Carol is an opponent too");
        Bob.LifeTotal.Should().Be(18);
        Alice.LifeTotal.Should().Be(18);

        (await BoltAsync(Alice, Bob)).Should().BeTrue();
        Alice.LifeTotal.Should().Be(18, "Alice is not her own opponent");
        Bob.LifeTotal.Should().Be(15, "the Bolt alone");
    }

    [Fact]
    [ThreeSeatProof("Painful Quandary", 1, An)]
    public async Task PainfulQuandary_CostsWhicheverOpponentCast()
    {
        _game.Place(Alice, "Painful Quandary");
        foreach (var opponent in Opponents) _game.Script(opponent).QueueYesNo(false);

        (await BoltAsync(Bob, Alice)).Should().BeTrue();
        Bob.LifeTotal.Should().Be(15);
        Carol.LifeTotal.Should().Be(20, "\"that player\" is Bob");

        (await BoltAsync(Carol, Alice)).Should().BeTrue();
        Carol.LifeTotal.Should().Be(15, "Carol is an opponent too");
        Bob.LifeTotal.Should().Be(15);

        // No answer is queued for Alice: being asked would throw.
        (await BoltAsync(Alice, Bob)).Should().BeTrue();
        Alice.LifeTotal.Should().Be(14, "two Bolts; Alice is not her own opponent");
        Bob.LifeTotal.Should().Be(12);
    }

    [Fact]
    [ThreeSeatProof("Taurean Mauler", 2, An)]
    public async Task TaureanMauler_GrowsWhenEitherOpponentCasts()
    {
        var mauler = _game.Place(Alice, "Taurean Mauler");
        _game.Script(Alice).QueueYesNo(true);
        _game.Script(Alice).QueueYesNo(true);

        await BoltAsync(Bob, Alice);
        Power(mauler).Should().Be(3);
        await BoltAsync(Carol, Alice);
        Power(mauler).Should().Be(4, "Carol is an opponent too");
        await BoltAsync(Alice, Bob);
        Power(mauler).Should().Be(4, "Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("Counterbalance", 1, An)]
    public async Task Counterbalance_CountersTheSpellOfEitherOpponent()
    {
        _game.Place(Alice, "Counterbalance");
        _game.Place(Alice, "Lightning Bolt", ZoneType.Library);
        _game.Script(Alice).QueueYesNo(true);
        _game.Script(Alice).QueueYesNo(true);

        await BoltAsync(Bob, Alice);
        await BoltAsync(Carol, Alice);

        Alice.LifeTotal.Should().Be(20, "both Bolts have the revealed card's mana value");

        await BoltAsync(Alice, Bob);
        Bob.LifeTotal.Should().Be(17, "Alice's own spell is not countered");
    }

    [Fact]
    [ThreeSeatProof("Boromir, Warden of the Tower", 2, An)]
    public async Task Boromir_CountersTheFreeSpellOfEitherOpponent()
    {
        _game.Place(Alice, "Boromir, Warden of the Tower");

        var turn = 1;
        foreach (var player in new[] { Bob, Carol, Alice })
        {
            _game.SetTurn(player, StepStateType.PreCombatMain, turn++);
            var memnite = _game.Place(player, "Memnite", ZoneType.Hand);
            (await _game.CastAsync(player, memnite)).Should().BeTrue();
            await _game.ResolveAsync();
            memnite.Zone.Should().Be(ReferenceEquals(player, Alice) ? ZoneType.Battlefield : ZoneType.Graveyard,
                $"{player.Name} spent no mana on it");
        }
    }

    [Fact]
    [ThreeSeatProof("Voice of Resurgence", 1, An)]
    public async Task VoiceOfResurgence_MakesATokenWhenEitherOpponentCastsOnYourTurn()
    {
        _game.Place(Alice, "Voice of Resurgence");
        _game.SetTurn(Alice, StepStateType.PreCombatMain);

        await BoltAsync(Bob, Alice);
        Alice.Zones.Battlefield.Count.Should().Be(2);
        await BoltAsync(Carol, Alice);
        Alice.Zones.Battlefield.Count.Should().Be(3, "Carol is an opponent too");
        await BoltAsync(Alice, Bob);
        Alice.Zones.Battlefield.Count.Should().Be(3, "Alice is not her own opponent");

        _game.SetTurn(Bob, StepStateType.PreCombatMain, 2);
        await BoltAsync(Carol, Alice);
        ExpectedFailure.Because(4443, () =>
            Alice.Zones.Battlefield.Count.Should().Be(3, "it is not Alice's turn"));
    }

    [Fact]
    [ThreeSeatProof("Brineborn Cutthroat", 2, An)]
    public async Task BrinebornCutthroat_GrowsOnEitherOpponentsTurn()
    {
        var cutthroat = _game.Place(Alice, "Brineborn Cutthroat");
        var before = Power(cutthroat);

        _game.SetTurn(Bob, StepStateType.PreCombatMain, 2);
        await BoltAsync(Alice, Bob);
        Power(cutthroat).Should().Be(before + 1);

        _game.SetTurn(Carol, StepStateType.PreCombatMain, 3);
        await BoltAsync(Alice, Carol);
        Power(cutthroat).Should().Be(before + 2, "Carol's turn is an opponent's turn too");

        _game.SetTurn(Alice, StepStateType.PreCombatMain, 4);
        await BoltAsync(Alice, Bob);
        Power(cutthroat).Should().Be(before + 2, "Alice's own turn is not");
    }

    [Fact]
    [ThreeSeatProof("Esper Sentinel", 1, An)]
    public async Task EsperSentinel_DrawsWhenEitherOpponentCastsTheirFirstNoncreatureSpell()
    {
        _game.Place(Alice, "Esper Sentinel");
        GiveLibrary(Alice, 3);
        foreach (var opponent in Opponents) _game.Script(opponent).QueueYesNo(false);

        await BoltAsync(Bob, Alice);
        Alice.Zones.Hand.Count.Should().Be(1);
        await BoltAsync(Carol, Alice);
        Alice.Zones.Hand.Count.Should().Be(2, "Carol is an opponent too, with a first spell of her own");
        await BoltAsync(Alice, Bob);
        Alice.Zones.Hand.Count.Should().Be(2, "Alice is not her own opponent");
    }

    // ── Whenever an opponent draws ──────────────────────────────────────

    [Theory]
    [ThreeSeatCase("Razorkin Needlehead", 2, An, 1)]
    public async Task WheneverAnOpponentDraws_ThatOpponentIsHurt(string card, int hurt)
    {
        _game.Place(Alice, card);
        foreach (var player in Everyone) GiveLibrary(player, 2);

        await DoAsync(() => Fx.DrawCards(Bob, 1));
        Bob.LifeTotal.Should().Be(20 - hurt);
        Carol.LifeTotal.Should().Be(20, "Bob drew");

        await DoAsync(() => Fx.DrawCards(Carol, 1));
        Carol.LifeTotal.Should().Be(20 - hurt, "Carol is an opponent too");
        Bob.LifeTotal.Should().Be(20 - hurt);

        await DoAsync(() => Fx.DrawCards(Alice, 1));
        Alice.LifeTotal.Should().BeGreaterThanOrEqualTo(20, "Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("Orcish Bowmasters", 2, An)]
    public async Task OrcishBowmasters_ShootsWhenEitherOpponentDraws()
    {
        _game.Place(Alice, "Orcish Bowmasters");
        foreach (var player in Everyone) GiveLibrary(player, 2);

        _game.Script(Alice).QueueTargets([Bob]);
        await DoAsync(() => Fx.DrawCards(Bob, 1));
        Bob.LifeTotal.Should().Be(19);

        _game.Script(Alice).QueueTargets([Carol]);
        await DoAsync(() => Fx.DrawCards(Carol, 1));
        Carol.LifeTotal.Should().Be(19, "Carol is an opponent too");

        // No answer is queued: a trigger for Alice's own draw would throw.
        await DoAsync(() => Fx.DrawCards(Alice, 1));
    }

    [Fact]
    [ThreeSeatProof("Faerie Mastermind", 3, An)]
    public async Task FaerieMastermind_DrawsWhenEitherOpponentDrawsTheirSecondCard()
    {
        _game.Place(Alice, "Faerie Mastermind");
        foreach (var player in Everyone) GiveLibrary(player, 3);

        await DoAsync(() => Fx.DrawCards(Bob, 2));
        Alice.Zones.Hand.Count.Should().Be(1);
        await DoAsync(() => Fx.DrawCards(Carol, 2));
        Alice.Zones.Hand.Count.Should().Be(2, "Carol is an opponent too, with a second card of her own");
        await DoAsync(() => Fx.DrawCards(Alice, 1));
        Alice.Zones.Hand.Count.Should().Be(3, "Alice's own second card draws nothing more");
    }

    // ── Whenever an opponent loses or gains life ────────────────────────

    [Theory]
    [ThreeSeatCase("Exquisite Blood", 1, An)]
    [ThreeSeatCase("Bloodthirsty Conqueror", 2, An)]
    public async Task WheneverAnOpponentLosesLife_YouGainThatMuch(string card)
    {
        _game.Place(Alice, card);

        await DoAsync(() => Fx.LoseLife(Bob, 2));
        Alice.LifeTotal.Should().Be(22);
        await DoAsync(() => Fx.LoseLife(Carol, 3));
        Alice.LifeTotal.Should().Be(25, "Carol is an opponent too");
        await DoAsync(() => Fx.LoseLife(Alice, 1));
        Alice.LifeTotal.Should().Be(24, "Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("Mindcrank", 1, An)]
    public async Task Mindcrank_MillsWhicheverOpponentLostLife()
    {
        _game.Place(Alice, "Mindcrank");
        foreach (var player in Everyone) GiveLibrary(player, 5);

        await DoAsync(() => Fx.LoseLife(Bob, 2));
        Bob.Zones.Graveyard.Count.Should().Be(2);
        Carol.Zones.Graveyard.Count.Should().Be(0, "\"that player\" is Bob");

        await DoAsync(() => Fx.LoseLife(Carol, 3));
        Carol.Zones.Graveyard.Count.Should().Be(3, "Carol is an opponent too");
        Bob.Zones.Graveyard.Count.Should().Be(2);

        await DoAsync(() => Fx.LoseLife(Alice, 1));
        Alice.Zones.Library.Count.Should().Be(5, "Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("Kavu Predator", 2, An)]
    public async Task KavuPredator_GrowsWhenEitherOpponentGainsLife()
    {
        var kavu = _game.Place(Alice, "Kavu Predator");
        var before = Power(kavu);

        await DoAsync(() => Fx.GainLife(Bob, 2));
        Power(kavu).Should().Be(before + 2);
        await DoAsync(() => Fx.GainLife(Carol, 3));
        Power(kavu).Should().Be(before + 5, "Carol is an opponent too");
        await DoAsync(() => Fx.GainLife(Alice, 4));
        Power(kavu).Should().Be(before + 5, "Alice is not her own opponent");
    }

    // ── Whenever an opponent discards or sacrifices; their creatures die ─

    [Fact]
    [ThreeSeatProof("Tourach, Dread Cantor", 3, An)]
    public async Task Tourach_GrowsWhenEitherOpponentDiscards()
    {
        var tourach = _game.Place(Alice, "Tourach, Dread Cantor");
        GiveEach("Island", ZoneType.Hand);
        var before = Power(tourach);

        await DiscardOneAsync(Bob);
        Power(tourach).Should().Be(before + 1);
        await DiscardOneAsync(Carol);
        Power(tourach).Should().Be(before + 2, "Carol is an opponent too");
        await DiscardOneAsync(Alice);
        Power(tourach).Should().Be(before + 2, "Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("It That Betrays", 2, An)]
    public async Task ItThatBetrays_TakesWhatEitherOpponentSacrifices()
    {
        _game.Place(Alice, "It That Betrays");
        var each = GiveEach("Grizzly Bears");

        await DoAsync(() => Fx.Sacrifice(each[Bob]));
        await DoAsync(() => Fx.Sacrifice(each[Carol]));
        await DoAsync(() => Fx.Sacrifice(each[Alice]));

        foreach (var opponent in Opponents)
        {
            each[opponent].Zone.Should().Be(ZoneType.Battlefield, $"{opponent.Name} is an opponent");
            ((Permanent)each[opponent]).Controller.Should().BeSameAs(Alice);
        }
        each[Alice].Zone.Should().Be(ZoneType.Graveyard, "Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("Vengeful Tracker", 1, An)]
    public async Task VengefulTracker_DamagesWhicheverOpponentSacrificedAnArtifact()
    {
        _game.Place(Alice, "Vengeful Tracker");
        var each = GiveEach("Memnite");

        await DoAsync(() => Fx.Sacrifice(each[Bob]));
        Bob.LifeTotal.Should().Be(18);
        Carol.LifeTotal.Should().Be(20, "\"them\" is Bob");

        await DoAsync(() => Fx.Sacrifice(each[Carol]));
        Carol.LifeTotal.Should().Be(18, "Carol is an opponent too");

        await DoAsync(() => Fx.Sacrifice(each[Alice]));
        Alice.LifeTotal.Should().Be(20, "Alice is not her own opponent");
    }

    [Fact]
    [ThreeSeatProof("The Meathook Massacre", 3, An)]
    public async Task TheMeathookMassacre_GainsLifeWhenACreatureOfEitherOpponentDies()
    {
        _game.Place(Alice, "The Meathook Massacre");
        var each = GiveEach("Grizzly Bears");

        await BoltAsync(Alice, each[Bob]);
        Alice.LifeTotal.Should().Be(21);
        await BoltAsync(Alice, each[Carol]);
        Alice.LifeTotal.Should().Be(22, "Carol is an opponent too");
        await BoltAsync(Alice, each[Alice]);
        Alice.LifeTotal.Should().Be(22, "Alice's own creature is not an opponent's");
    }

    // ── Bloodchief Ascension ────────────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Bloodchief Ascension", 1, An)]
    public async Task BloodchiefAscension_CountsTheThirdSeatsLostLife()
    {
        var ascension = (Permanent)_game.Place(Alice, "Bloodchief Ascension");
        _game.SetTurn(Alice, StepStateType.PostCombatMain);
        _game.Script(Alice).QueueYesNo(true);
        await DoAsync(() => Fx.LoseLife(Carol, 2));

        await _game.BeginStepAsync(StepStateType.End);
        await _game.ResolveAsync();

        ascension.Counters.Count(CounterType.Quest).Should().Be(1, "an opponent lost 2 life this turn: Carol");
    }

    [Fact]
    [ThreeSeatProof("Bloodchief Ascension", 2, An)]
    public async Task BloodchiefAscension_DrainsWhicheverOpponentsGraveyardGotACard()
    {
        var ascension = (Permanent)_game.Place(Alice, "Bloodchief Ascension");
        CountersService.Add(ascension, CounterType.Quest, 3, replacements: null);
        foreach (var player in Everyone) GiveLibrary(player, 2);
        _game.Script(Alice).QueueYesNo(true);
        _game.Script(Alice).QueueYesNo(true);

        await DoAsync(() => Fx.Mill(Carol, 1));
        Carol.LifeTotal.Should().Be(18);
        Bob.LifeTotal.Should().Be(20, "\"that player\" is Carol");
        Alice.LifeTotal.Should().Be(22);

        await DoAsync(() => Fx.Mill(Bob, 1));
        Bob.LifeTotal.Should().Be(18);
        Alice.LifeTotal.Should().Be(24);

        await DoAsync(() => Fx.Mill(Alice, 1));
        Alice.LifeTotal.Should().Be(24, "Alice's graveyard is not an opponent's");
    }

    // ── A spell or ability an opponent controls ─────────────────────────

    [Fact]
    [ThreeSeatProof("Leyline of Combustion", 2, An)]
    public async Task LeylineOfCombustion_DamagesWhicheverOpponentTargetedYou()
    {
        _game.Place(Alice, "Leyline of Combustion");
        var bears = _game.Place(Alice, "Grizzly Bears");

        await BoltAsync(Bob, Alice);
        Bob.LifeTotal.Should().Be(18);
        Carol.LifeTotal.Should().Be(20, "\"that player\" is Bob");

        await BoltAsync(Carol, bears);
        Carol.LifeTotal.Should().Be(18, "Carol is an opponent too");

        await BoltAsync(Alice, Alice);
        Alice.LifeTotal.Should().Be(14, "two Bolts at Alice; her own does not set it off");
    }

    [Fact]
    public async Task UnsettledMariner_CountersTheSpellOfEitherOpponent()
    {
        _game.Place(Alice, "Unsettled Mariner");
        foreach (var opponent in Opponents) _game.Script(opponent).QueueYesNo(false);

        await BoltAsync(Bob, Alice);
        await BoltAsync(Carol, Alice);

        Alice.LifeTotal.Should().Be(20, "neither opponent paid {1}");
        await BoltAsync(Alice, Alice);
        Alice.LifeTotal.Should().Be(17, "Alice's own spell is not countered");
    }

    [Fact]
    [ThreeSeatProof("Reality Smasher", 2, An)]
    public async Task RealitySmasher_CountersTheSpellOfEitherOpponent()
    {
        var smasher = _game.Place(Alice, "Reality Smasher");

        foreach (var opponent in Opponents)
        {
            _game.Script(opponent).QueueYesNo(false);
            var trophy = _game.Place(opponent, "Assassin's Trophy", ZoneType.Hand);
            _game.AddMana(opponent, "BG");
            (await _game.CastAsync(opponent, trophy, smasher)).Should().BeTrue();
            await _game.ResolveAsync();
            smasher.Zone.Should().Be(ZoneType.Battlefield, $"{opponent.Name} had no card to discard");
        }

        await BoltAsync(Alice, smasher);
        ((Creature)smasher).Damage.Should().Be(3, "Alice's own spell is not countered");
    }

    [Fact]
    [ThreeSeatProof("Surrak, Elusive Hunter", 3, An)]
    public async Task Surrak_DrawsWhenEitherOpponentTargetsYourCreature()
    {
        _game.Place(Alice, "Surrak, Elusive Hunter");
        var bears = new[] { _game.Place(Alice, "Grizzly Bears"), _game.Place(Alice, "Grizzly Bears") };
        GiveLibrary(Alice, 3);

        await BoltAsync(Bob, bears[0]);
        Alice.Zones.Hand.Count.Should().Be(1);
        await BoltAsync(Carol, bears[1]);
        Alice.Zones.Hand.Count.Should().Be(2, "Carol is an opponent too");
        await BoltAsync(Alice, _game.Place(Alice, "Grizzly Bears"));
        Alice.Zones.Hand.Count.Should().Be(2, "Alice is not her own opponent");
    }

    // ── Damage to an opponent ───────────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Curiosity", 2, An)]
    public async Task Curiosity_DrawsWhenTheCreatureDamagesTheThirdSeat()
    {
        var memnite = (Creature)_game.Place(Alice, "Memnite");
        var curiosity = _game.Place(Alice, "Curiosity", ZoneType.Hand);
        _game.AddMana(Alice, "U");
        (await _game.CastAsync(Alice, curiosity, memnite)).Should().BeTrue();
        await _game.ResolveAsync();
        GiveLibrary(Alice, 3);
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(memnite, Carol)]));
        _game.Script(Alice).QueueYesNo(true);

        await _game.RunTurnAsync(Alice);

        Carol.LifeTotal.Should().Be(19);
        Alice.Zones.Hand.Count.Should().Be(2, "the draw step's card and Curiosity's");
    }

    [Fact]
    [ThreeSeatProof("Questing Beast", 4, An)]
    public async Task QuestingBeast_DamagesAPlaneswalkerOfTheOpponentItHit()
    {
        var beast = (Creature)_game.Place(Alice, "Questing Beast");
        var bobs = _game.Place(Bob, "Liliana of the Veil");
        var carols = _game.Place(Carol, "Liliana of the Veil");
        GiveLibrary(Alice, 2);
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(beast, Carol)]));
        _game.Script(Alice).QueueTargets([carols]);

        await _game.RunTurnAsync(Alice);

        Carol.LifeTotal.Should().Be(16);
        carols.Zone.Should().Be(ZoneType.Graveyard, "4 damage to a planeswalker with 3 loyalty");
        bobs.Zone.Should().Be(ZoneType.Battlefield);
    }

    // ── If an opponent … ────────────────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Beza, the Bounding Spring", 1, An)]
    public async Task Beza_TheThirdSeatAloneHasMoreLands()
    {
        _game.Place(Carol, "Forest");
        _game.Enter(Alice, "Beza, the Bounding Spring");

        await _game.ResolveAsync();

        Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Treasure", "an opponent controls more lands: Carol");
        Alice.LifeTotal.Should().Be(20, "no opponent has more life");
        Alice.Zones.Battlefield.Count.Should().Be(2, "no opponent controls more creatures");
    }

    [Theory]
    [ThreeSeatCase("Blackbloom Rogue // Blackbloom Bog", 2, An, 3)]
    [ThreeSeatCase("Thieves' Guild Enforcer", 3, An, 2)]
    public async Task AsLongAsAnOpponentHasEightCardsInTheirGraveyard_TheThirdSeatAloneIsEnough(string card, int bonus)
    {
        var rogue = await _game.EnterAsync(Alice, card);
        await _game.ResolveAsync();
        var before = Power(rogue);
        GiveLibrary(Alice, 8);
        GiveLibrary(Carol, 12);
        await DoAsync(() => Fx.Mill(Alice, 8));
        Power(rogue).Should().Be(before, "Alice's own graveyard is not an opponent's");

        await DoAsync(() => Fx.Mill(Carol, 8));

        Power(rogue).Should().Be(before + bonus, "an opponent has eight cards in their graveyard: Carol");
    }

    [Fact]
    [ThreeSeatProof("Bloodghast", 2, An)]
    public async Task Bloodghast_HasHasteWhenTheThirdSeatAloneIsAtTenLife()
    {
        var ghast = (Permanent)_game.Place(Alice, "Bloodghast");
        ghast.HasEffectiveKeyword("Haste").Should().BeFalse();

        await DoAsync(() => Fx.LoseLife(Carol, 10));

        ghast.HasEffectiveKeyword("Haste").Should().BeTrue("an opponent has 10 or less life: Carol");
    }

    [Fact]
    [ThreeSeatProof("Hired Claw", 2, An)]
    public async Task HiredClaw_ActivatesWhenTheThirdSeatLostLife()
    {
        var claw = _game.Place(Alice, "Hired Claw");
        var before = Power(claw);
        _game.AddMana(Alice, "1R");

        (await _game.ActivateAsync(Alice, Activated(claw))).Should().BeFalse("no opponent lost life this turn");
        await DoAsync(() => Fx.LoseLife(Carol, 1));
        (await _game.ActivateAsync(Alice, Activated(claw))).Should().BeTrue("an opponent lost life this turn: Carol");
        await _game.ResolveAsync();

        Power(claw).Should().Be(before + 1);
    }

    [Theory]
    [ThreeSeatCase("Hagra Mauling // Hagra Broodpit", 1, An, false, true)]
    [ThreeSeatCase("Hagra Mauling // Hagra Broodpit", 1, An, true, false)]
    public async Task HagraMauling_CostsLessWhenTheThirdSeatAloneHasNoBasicLand(string card, bool carolHasABasic, bool castForThree)
    {
        _game.Place(Bob, "Forest");
        _game.Place(Carol, carolHasABasic ? "Forest" : "Mutavault");
        var bears = _game.Place(Bob, "Grizzly Bears");
        var mauling = _game.Place(Alice, card, ZoneType.Hand);
        _game.AddMana(Alice, "1BB");

        (await _game.CastAsync(Alice, mauling, bears)).Should().Be(castForThree,
            "the spell costs {1} less if an opponent controls no basic lands");
    }

    [Fact]
    [ThreeSeatProof("Knight of the White Orchid", 2, An)]
    public async Task KnightOfTheWhiteOrchid_TheThirdSeatAloneHasMoreLands()
    {
        _game.Place(Carol, "Forest");
        _game.Place(Alice, "Plains", ZoneType.Library);
        _game.Script(Alice).QueueYesNo(true);
        _game.Enter(Alice, "Knight of the White Orchid");

        await _game.ResolveAsync();

        Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Plains", "an opponent controls more lands: Carol");
    }

    [Theory]
    [ThreeSeatCase("Tectonic Edge", 2, An, 4, true)]
    [ThreeSeatCase("Tectonic Edge", 2, An, 3, false)]
    public async Task TectonicEdge_ActivatesWhenTheThirdSeatAloneHasFourLands(string card, int carolsLands, bool activates)
    {
        _game.Place(Bob, "Forest");
        var target = _game.Place(Carol, "Mutavault");
        for (var i = 1; i < carolsLands; i++) _game.Place(Carol, "Forest");
        var edge = _game.Place(Alice, card);
        _game.AddMana(Alice, "1");

        (await _game.ActivateAsync(Alice, Activated(edge), target)).Should().Be(activates);
        await _game.ResolveAsync();

        target.Zone.Should().Be(activates ? ZoneType.Graveyard : ZoneType.Battlefield);
    }

    [Fact]
    [ThreeSeatProof("Timely Reinforcements", 1, An)]
    public async Task TimelyReinforcements_ComparesWithTheThirdSeat()
    {
        await DoAsync(() => Fx.LoseLife(Bob, 10));
        await DoAsync(() => Fx.LoseLife(Alice, 5));
        _game.Place(Carol, "Grizzly Bears");
        var spell = _game.Place(Alice, "Timely Reinforcements", ZoneType.Hand);
        _game.AddMana(Alice, "2W");

        (await _game.CastAsync(Alice, spell)).Should().BeTrue();
        await _game.ResolveAsync();

        Alice.LifeTotal.Should().Be(21, "Alice has less life than an opponent: Carol, not Bob");
        Alice.Zones.Battlefield.Count.Should().Be(3, "Alice controls fewer creatures than an opponent: Carol, not Bob");
    }

    // ── A card bound for an opponent's graveyard ────────────────────────

    [Theory]
    [ThreeSeatCase("Leyline of the Void", 2, An)]
    [ThreeSeatCase("Dauthi Voidwalker", 2, An)]
    [ThreeSeatCase("Valgavoth, Terror Eater", 3, An)]
    [InlineData("Kalitas, Traitor of Ghet")] // not a proof: see #3930
    public async Task ACardBoundForEitherOpponentsGraveyard_IsExiled(string card)
    {
        _game.Place(Alice, card);
        var each = GiveEach("Grizzly Bears");

        foreach (var player in Everyone) await BoltAsync(Alice, each[player]);

        each[Bob].Zone.Should().Be(ZoneType.Exile);
        each[Carol].Zone.Should().Be(ZoneType.Exile, "Carol is an opponent too");
        each[Alice].Zone.Should().Be(ZoneType.Graveyard, "Alice's graveyard is not an opponent's");
    }

    [Fact]
    [ThreeSeatProof("Dauthi Voidwalker", 3, An)]
    public async Task DauthiVoidwalker_OffersTheExiledCardsOfBothOpponents()
    {
        var voidwalker = _game.Place(Alice, "Dauthi Voidwalker");
        var each = GiveEach("Grizzly Bears");
        foreach (var opponent in Opponents) await BoltAsync(Alice, each[opponent]);
        IReadOnlyList<object>? offered = null;
        _game.Script(Alice).QueueChoice(options => { offered = options; return [each[Carol]]; });
        _game.SetTurn(Alice, StepStateType.PreCombatMain);

        (await _game.ActivateAsync(Alice, Activated(voidwalker))).Should().BeTrue();
        await _game.ResolveAsync();

        offered.Should().BeEquivalentTo(new object[] { each[Bob], each[Carol] }, "a card an opponent owns: either of them");
    }

    // ── Damage to an opponent or to what an opponent controls ───────────

    [Theory]
    [ThreeSeatCase("Gisela, Blade of Goldnight", 2, An)]
    [ThreeSeatCase("Twinflame Tyrant", 2, An)]
    public async Task DamageToEitherOpponent_OrToTheirPermanents_IsDoubled(string card)
    {
        _game.Place(Alice, card);
        var each = GiveEach("Colossal Dreadmaw");

        await BoltAsync(Alice, Carol);
        await BoltAsync(Alice, Bob);
        await BoltAsync(Alice, each[Carol]);
        await BoltAsync(Alice, each[Bob]);

        Carol.LifeTotal.Should().Be(14, "Carol is an opponent too");
        Bob.LifeTotal.Should().Be(14);
        each[Carol].Zone.Should().Be(ZoneType.Graveyard, "6 damage to a 6/6 an opponent controls");
        each[Bob].Zone.Should().Be(ZoneType.Graveyard);

        await BoltAsync(Alice, each[Alice]);
        each[Alice].Zone.Should().Be(ZoneType.Battlefield, "Alice's own creature takes no doubled damage");
    }

    [Fact]
    [ThreeSeatProof("Soul-Scar Mage", 2, An)]
    public async Task SoulScarMage_WithersTheCreaturesOfBothOpponents()
    {
        _game.Place(Alice, "Soul-Scar Mage");
        var each = GiveEach("Colossal Dreadmaw");

        await BoltAsync(Alice, each[Bob]);
        await BoltAsync(Alice, each[Carol]);

        Power(each[Bob]).Should().Be(3);
        Power(each[Carol]).Should().Be(3, "Carol is an opponent too");
        await BoltAsync(Alice, each[Alice]);
        Power(each[Alice]).Should().Be(6, "Alice's own creature is damaged as usual");
    }

    // ── Both opponents set it off before either trigger resolves ─────────

    /// <summary>Casts without resolving, so the next player can respond.</summary>
    private async Task CastBoltInResponseAsync(Player caster, object target)
    {
        var bolt = _game.Place(caster, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(caster, "R");
        (await _game.CastAsync(caster, bolt, target)).Should().BeTrue();
    }

    /// <summary>CR 603.2c, 603.3 — each firing keeps its own "that player".</summary>
    [Theory]
    [InlineData("Cindervines", 14, 19)]
    [InlineData("Kambal, Consul of Allocation", 18, 18)]
    [InlineData("Painful Quandary", 14, 15)]
    [InlineData("Leyline of Combustion", 14, 18)]
    public async Task WhenOneOpponentRespondsToTheOther_EachTriggerHitsItsOwnPlayer(string card, int alice, int opponents)
    {
        _game.Place(Alice, card);
        if (card == "Painful Quandary")
            foreach (var opponent in Opponents) _game.Script(opponent).QueueYesNo(false);

        await CastBoltInResponseAsync(Bob, Alice);
        await CastBoltInResponseAsync(Carol, Alice);
        await _game.ResolveAsync();

        Bob.LifeTotal.Should().Be(opponents, "Bob's spell set off a trigger of its own");
        Carol.LifeTotal.Should().Be(opponents, "so did Carol's");
        Alice.LifeTotal.Should().Be(alice);
    }

    [Fact]
    public async Task EsperSentinel_WhenOneOpponentRespondsToTheOther_DrawsForEach()
    {
        _game.Place(Alice, "Esper Sentinel");
        GiveLibrary(Alice, 3);
        foreach (var opponent in Opponents) _game.Script(opponent).QueueYesNo(false);

        await CastBoltInResponseAsync(Bob, Alice);
        await CastBoltInResponseAsync(Carol, Alice);
        await _game.ResolveAsync();

        Alice.Zones.Hand.Count.Should().Be(2);
    }

    [Fact]
    public async Task RazorkinNeedlehead_WhenBothOpponentsDrawAtOnce_HurtsEach()
    {
        _game.Place(Alice, "Razorkin Needlehead");
        foreach (var player in Everyone) GiveLibrary(player, 2);

        await DoAsync(() => { Fx.DrawCards(Bob, 1); Fx.DrawCards(Carol, 1); });

        Bob.LifeTotal.Should().Be(19);
        Carol.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task BloodchiefAscension_WhenBothGraveyardsGetACardAtOnce_DrainsEach()
    {
        var ascension = (Permanent)_game.Place(Alice, "Bloodchief Ascension");
        CountersService.Add(ascension, CounterType.Quest, 3, replacements: null);
        foreach (var player in Everyone) GiveLibrary(player, 1);
        _game.Script(Alice).QueueYesNo(true);
        _game.Script(Alice).QueueYesNo(true);

        await DoAsync(() => { Fx.Mill(Bob, 1); Fx.Mill(Carol, 1); });

        Bob.LifeTotal.Should().Be(18);
        Carol.LifeTotal.Should().Be(18);
        Alice.LifeTotal.Should().Be(24);
    }

    [Fact]
    public async Task Counterbalance_WhenOneOpponentRespondsToTheOther_CountersBothSpells()
    {
        _game.Place(Alice, "Counterbalance");
        _game.Place(Alice, "Lightning Bolt", ZoneType.Library);
        _game.Script(Alice).QueueYesNo(true);
        _game.Script(Alice).QueueYesNo(true);

        await CastBoltInResponseAsync(Bob, Alice);
        await CastBoltInResponseAsync(Carol, Alice);
        await _game.ResolveAsync();

        Alice.LifeTotal.Should().Be(20, "each trigger counters the spell that set it off");
    }

    [Fact]
    public async Task Boromir_WhenOneOpponentRespondsToTheOther_CountersBothFreeSpells()
    {
        _game.Place(Alice, "Boromir, Warden of the Tower");
        _game.SetTurn(Bob, StepStateType.PreCombatMain, 2);
        var memnite = _game.Place(Bob, "Memnite", ZoneType.Hand);
        (await _game.CastAsync(Bob, memnite)).Should().BeTrue();
        // The response makes a token if it resolves, so each counter shows.
        var pact = _game.Place(Carol, "Pact of the Titan", ZoneType.Hand);
        (await _game.CastAsync(Carol, pact)).Should().BeTrue();

        await _game.ResolveAsync();

        memnite.Zone.Should().Be(ZoneType.Graveyard);
        pact.Zone.Should().Be(ZoneType.Graveyard);
        Carol.Zones.Battlefield.Count.Should().Be(0, "the Pact was countered, so it made no Giant");
    }

    [Fact]
    public async Task RealitySmasher_WhenOneOpponentRespondsToTheOther_CountersBothSpells()
    {
        var smasher = _game.Place(Alice, "Reality Smasher");
        foreach (var opponent in Opponents)
        {
            var trophy = _game.Place(opponent, "Assassin's Trophy", ZoneType.Hand);
            _game.AddMana(opponent, "BG");
            (await _game.CastAsync(opponent, trophy, smasher)).Should().BeTrue();
        }

        await _game.ResolveAsync();

        smasher.Zone.Should().Be(ZoneType.Battlefield, "neither opponent had a card to discard");
    }

    [Fact]
    public async Task ItThatBetrays_WhenBothOpponentsSacrificeAtOnce_TakesBoth()
    {
        _game.Place(Alice, "It That Betrays");
        var each = GiveEach("Grizzly Bears");

        await DoAsync(() =>
        {
            foreach (var opponent in Opponents) Fx.Sacrifice(each[opponent]);
        });

        foreach (var opponent in Opponents)
            ((Permanent)each[opponent]).Controller.Should().BeSameAs(Alice, $"{opponent.Name} sacrificed it");
    }

    // ── An opponent decides ─────────────────────────────────────────────

    [Fact]
    [ThreeSeatProof("Vexing Devil", 1, An)]
    public async Task VexingDevil_AnyOpponentMayTakeTheDamage()
    {
        _game.Script(Bob).QueueYesNo(false);
        _game.Script(Carol).QueueYesNo(true);
        var devil = _game.Enter(Alice, "Vexing Devil");

        await _game.ResolveAsync();

        Bob.LifeTotal.Should().Be(20, "Bob declined");
        Carol.LifeTotal.Should().Be(16, "any opponent may: Carol did");
        devil.Zone.Should().Be(ZoneType.Graveyard, "a player did, so it is sacrificed");
    }

    // ── Target a permanent an opponent controls ─────────────────────────

    [Fact]
    [ThreeSeatProof("Oko, Thief of Crowns", 3, An)]
    public async Task Oko_ExchangesWithACreatureOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        var wurm = _game.Place(Carol, "Craw Wurm");
        var oko = (Permanent)_game.Place(Alice, "Oko, Thief of Crowns");
        CountersService.Add(oko, CounterType.Loyalty, 2, replacements: null);
        var minusFive = oko.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -5);
        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        _game.Script(Alice).QueueTargets([each[Alice]]);
        _game.Script(Alice).QueueTargets([each[Carol]]);

        await _game.ActAsync(Alice, new PriorityAction.ActivateLoyaltyAbility(minusFive, []));
        await _game.ResolveAsync();

        OnlyTheOpponentsPermanentsWereOffered(each);
        _game.Script(Alice).TargetRequestsSeen.Should()
            .NotContain(r => r.LegalCandidates.Contains(wurm) && r.LegalCandidates.Contains(each[Bob]),
                "a 6/4 has more than 3 power");
        ((Permanent)each[Carol]).Controller.Should().BeSameAs(Alice, "Carol's creature was the target");
        ((Permanent)each[Bob]).Controller.Should().BeSameAs(Bob);
    }

    [Fact]
    [ThreeSeatProof("Teferi, Hero of Dominaria", 3, An)]
    public async Task TeferisEmblem_ExilesAPermanentOfEitherOpponent()
    {
        var each = GiveEach("Grizzly Bears");
        var teferi = (Permanent)_game.Place(Alice, "Teferi, Hero of Dominaria");
        CountersService.Add(teferi, CounterType.Loyalty, 4, replacements: null);
        var minusEight = teferi.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -8);
        _game.SetTurn(Alice, StepStateType.PreCombatMain);
        GiveLibrary(Alice, 1);
        (await _game.ActAsync(Alice, new PriorityAction.ActivateLoyaltyAbility(minusEight, []))).Should().BeTrue();
        await _game.ResolveAsync();
        _game.Script(Alice).QueueTargets([each[Carol]]);

        await DoAsync(() => Fx.DrawCards(Alice, 1));

        OnlyTheOpponentsPermanentsWereOffered(each);
        each[Carol].Zone.Should().Be(ZoneType.Exile, "Carol's permanent was the target");
        each[Bob].Zone.Should().Be(ZoneType.Battlefield);
    }

    // ── Abilities of a card in the graveyard: "if an opponent …" ────────

    private async Task<bool> ActivateFromGraveyardAsync(Card card)
    {
        _game.AddMana(Alice, "BBB");
        var activated = await _game.ActivateAsync(Alice, Activated(card));
        await _game.ResolveAsync();
        return activated;
    }

    [Fact]
    [ThreeSeatProof("Gutterbones", 2, An)]
    public async Task Gutterbones_ReturnsOnceTheThirdSeatAloneLostLife()
    {
        _game.SetTurn(Alice);
        var bones = _game.Place(Alice, "Gutterbones", ZoneType.Graveyard);

        (await BoltAsync(Bob, Alice)).Should().BeTrue();
        (await ActivateFromGraveyardAsync(bones)).Should().BeFalse("Alice is not her own opponent");

        (await BoltAsync(Alice, Carol)).Should().BeTrue();
        (await ActivateFromGraveyardAsync(bones)).Should().BeTrue("Carol lost life and Bob did not");
        bones.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    [ThreeSeatProof("Fleshless Gladiator", 1, An)]
    public async Task FleshlessGladiator_ReturnsForThePoisonOfTheThirdSeatAlone()
    {
        var gladiator = _game.Place(Alice, "Fleshless Gladiator", ZoneType.Graveyard);
        Alice.AddPoisonCounters(3);
        Bob.AddPoisonCounters(2);
        Carol.AddPoisonCounters(2);
        (await ActivateFromGraveyardAsync(gladiator)).Should().BeFalse("neither opponent has three, and Alice is not hers");

        Carol.AddPoisonCounters(1);
        (await ActivateFromGraveyardAsync(gladiator)).Should().BeTrue("Carol has three and Bob does not");
        gladiator.Zone.Should().Be(ZoneType.Battlefield);
    }
}
