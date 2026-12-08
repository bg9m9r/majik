using FluentAssertions;
using Majik.Bot.Diagnostics;
using Majik.Bot.Heuristic;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4784 — the heuristic bot at a table of four (Commander design 5.2): one
/// threat score per opponent, attacks and choices that follow it, no attack
/// that leaves it dead to the return, and nothing aimed at a player who left.
/// Alice is the bot.
/// </summary>
public sealed class BotAtATableTests : IDisposable
{
    private TestGame _game = Table();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;
    private Player Dave => _game.Players[3];

    private static TestGame Table(int alice = 20, int bob = 20, int carol = 20, int dave = 20) => new(
        // A card to draw, for the tests that run a whole turn.
        alice: new(Life: alice, Deck: ["Mountain"]), bob: new(Life: bob, Deck: ["Mountain"]), carol: new(Life: carol), dave: new(Life: dave));

    private void Reseat(int alice = 20, int bob = 20, int carol = 20, int dave = 20)
    {
        _game.Dispose();
        _game = Table(alice, bob, carol, dave);
    }

    public void Dispose() => _game.Dispose();

    private Creature Add(Player player, string name, int power, int toughness)
    {
        var creature = new Creature(name, manaCost: string.Empty, power: power, toughness: toughness);
        creature.ChangeOwner(player);
        return _game.Place(player, creature);
    }

    private BotPlayerAgent Bot(IBotDecisionSink? sink = null, string strategy = "heuristic")
    {
        var bot = BotSeat.Create(Alice, BotSeat.ConfigFor("Default", seed: 1, strategy) with { DecisionSink = sink });
        _game.SetAgent(Alice, bot);
        return bot;
    }

    private IReadOnlyList<(string Attacker, Player Defender)> Attacks(params Permanent[] eligible) =>
        Bot().DeclareAttackersAsync(_game.Context(Alice), eligible).GetAwaiter().GetResult()
            .Attackers.Select(a => (a.Attacker.Name, (Player)a.DefendingPlayerOrPlaneswalker)).ToList();

    // ----- the score ------------------------------------------------------

    [Fact]
    public void TheScore_RanksTheBiggerBoardAndHandHigher()
    {
        Add(Carol, "Giant", 6, 6);
        Add(Dave, "Bear", 2, 2);

        OpponentThreat.Rank(_game.Context(Alice), Alice).Select(r => r.Opponent)
            .Should().Equal(Carol, Dave, Bob);
    }

    [Fact]
    public void TheScore_PutsAnOpponentWhoCanKillTheBotFirst()
    {
        Reseat(alice: 3);
        Add(Bob, "Wall of Bodies", 2, 12);
        Add(Dave, "Raider", 3, 1);

        OpponentThreat.CanWinSoon(Alice, Dave).Should().BeTrue();
        OpponentThreat.Top(_game.Context(Alice), Alice).Should().BeSameAs(Dave);
    }

    [Fact]
    public void ATie_GoesToTheNextPlayerInTurnOrder() =>
        OpponentThreat.Rank(_game.Context(Alice), Alice).Select(r => r.Opponent)
            .Should().Equal(Bob, Carol, Dave);

    // ----- attacks --------------------------------------------------------

    [Fact]
    public async Task TheBot_AttacksTheTopThreat_WhenItIsSafe()
    {
        // Carol is the threat (a tapped giant and a bigger board); nobody can kill Alice.
        var giant = Add(Carol, "Giant", 6, 6);
        giant.Tap();
        Add(Alice, "Raider", 3, 3);
        Add(Alice, "Scout", 2, 2);
        Bot();

        await _game.RunTurnAsync(Alice);

        Carol.LifeTotal.Should().Be(15);
        Bob.LifeTotal.Should().Be(20);
        Dave.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task TheBot_DoesNotAttackIntoLethalReturnDamage()
    {
        // Between them Bob and Dave deal Alice's last 6 life unless the wall stays home.
        Reseat(alice: 6);
        Add(Bob, "Ogre", 3, 3);
        Add(Dave, "Brute", 3, 3);
        var wall = Add(Alice, "Wall", 2, 4);
        Bot();

        await _game.RunTurnAsync(Alice);

        wall.IsTapped.Should().BeFalse();
        new[] { Bob.LifeTotal, Carol.LifeTotal, Dave.LifeTotal }.Should().Equal(20, 20, 20);
    }

    private Creature AddMenace(Player player, string name, int power, int toughness)
    {
        var creature = Add(player, name, power, toughness);
        creature.AddAbility(new KeywordAbility("Menace", creature, player));
        return creature;
    }

    [Fact]
    public void TheBot_KeepsTwoBlockersHomeForAMenaceAttacker()
    {
        Reseat(alice: 3);
        AddMenace(Bob, "Menacer", 3, 3);
        var first = Add(Alice, "First", 2, 2);
        var second = Add(Alice, "Second", 2, 2);

        Attacks(first, second).Should().BeEmpty();
    }

    [Fact]
    public void TheBot_KeepsOnlyWhatItNeedsAtHome()
    {
        Reseat(alice: 3);
        Add(Bob, "Ogre", 3, 3);
        var wall = Add(Alice, "Wall", 1, 4);
        var raider = Add(Alice, "Raider", 4, 1);

        Attacks(wall, raider).Select(a => a.Attacker).Should().Equal("Raider");
    }

    [Fact]
    public void TheBot_AttacksAnyway_WhenItDiesWithEveryoneAtHome()
    {
        Reseat(alice: 1);
        Add(Bob, "Ogre", 3, 3);
        Add(Dave, "Brute", 3, 3);
        var scout = Add(Alice, "Scout", 2, 1);

        Attacks(scout).Should().NotBeEmpty();
    }

    [Fact]
    public async Task TheBot_FinishesOffAPlayerItCanKill_AheadOfTheTopThreat()
    {
        Reseat(dave: 3);
        var giant = Add(Carol, "Giant", 6, 6);
        giant.Tap();
        Add(Alice, "Raider", 3, 3);
        Add(Alice, "Scout", 2, 2);
        Bot();

        await _game.RunTurnAsync(Alice);

        Dave.HasLost.Should().BeTrue();
        Carol.LifeTotal.Should().BeLessThan(20, "the other attacker goes to the top threat");
    }

    [Fact]
    public async Task TheBot_NeverAttacksAPlayerWhoHasLeft()
    {
        Reseat(bob: 0);
        _game.CheckStateBasedActions();
        Bob.HasLost.Should().BeTrue();
        Add(Alice, "Raider", 3, 3);
        Bot();

        await _game.RunTurnAsync(Alice);

        (Carol.LifeTotal + Dave.LifeTotal).Should().Be(37);
    }

    [Fact]
    public void TheSamePosition_GivesTheSameDeclaration()
    {
        Add(Carol, "Giant", 4, 4);
        var raiders = new[] { Add(Alice, "Raider", 3, 3), Add(Alice, "Scout", 2, 2), Add(Alice, "Ace", 5, 5) };

        Attacks(raiders).Should().Equal(Attacks(raiders));
    }

    // ----- blocks ---------------------------------------------------------

    [Fact]
    public async Task AtATable_TheBotChumpBlocksRatherThanDie()
    {
        Reseat(alice: 5);
        var ogre = Add(Bob, "Ogre", 6, 6);
        var scout = Add(Alice, "Scout", 1, 1);
        _game.SetTurn(Bob, StepStateType.DeclareBlockers);

        var plan = await Bot().DeclareBlockersAsync(_game.Context(Alice), [ogre], [scout]);

        plan.Blockers.Should().ContainSingle().Which.Blocker.Should().BeSameAs(scout);
    }

    [Fact]
    public async Task AtATable_TheBotPutsTwoBlockersOnALethalMenaceAttacker()
    {
        Reseat(alice: 5);
        var menacer = AddMenace(Bob, "Menacer", 6, 6);
        var first = Add(Alice, "First", 1, 1);
        var second = Add(Alice, "Second", 1, 1);
        _game.SetTurn(Bob, StepStateType.DeclareBlockers);

        var plan = await Bot().DeclareBlockersAsync(_game.Context(Alice), [menacer], [first, second]);

        plan.Blockers.Select(b => b.Blocker).Should().BeEquivalentTo(new[] { first, second });
    }

    [Fact]
    public async Task AtATable_TheBotMovesABlockerToTheAttackThatWouldKillIt()
    {
        // The wall would hold the scout off, but the ogre is what kills.
        Reseat(alice: 6);
        var ogre = Add(Bob, "Ogre", 6, 6);
        var scout = Add(Bob, "Scout", 2, 2);
        var wall = Add(Alice, "Wall", 1, 3);
        _game.SetTurn(Bob, StepStateType.DeclareBlockers);

        var plan = await Bot().DeclareBlockersAsync(_game.Context(Alice), [ogre, scout], [wall]);

        plan.Blockers.Should().ContainSingle().Which.Attacker.Should().BeSameAs(ogre);
    }

    // ----- poison (#5096) --------------------------------------------------

    private Creature AddInfect(Player player, string name, int power, int toughness)
    {
        var creature = Add(player, name, power, toughness);
        creature.AddAbility(new KeywordAbility("Infect", creature, player));
        return creature;
    }

    private void AttacksTheBotWith(Player opponent, params Creature[] attackers) =>
        _game.Script(opponent).QueueAttackers(
            new CombatPlan(attackers.Select(a => new AttackerDeclaration(a, Alice)).ToList()));

    [Fact]
    public async Task TheBot_KeepsABlockerHome_AgainstALethalInfectReturn()
    {
        // Twenty life, but two more poison counters lose (CR 704.5c).
        Alice.AddPoisonCounters(8);
        var stinger = AddInfect(Bob, "Stinger", 2, 2);
        var wall = Add(Alice, "Wall", 2, 4);
        Bot();

        await _game.RunTurnAsync(Alice);

        wall.IsTapped.Should().BeFalse();

        AttacksTheBotWith(Bob, stinger);
        await _game.RunTurnAsync(Bob);

        Alice.HasLost.Should().BeFalse();
        Alice.PoisonCounters.Should().Be(8);
    }

    [Fact]
    public async Task AtATable_TheBotBlocksTheInfectAttackerThatWouldKillIt_NotTheBiggerOne()
    {
        // The giant costs life the bot has; the one point of infect is the last counter.
        Alice.AddPoisonCounters(9);
        var giant = Add(Bob, "Giant", 6, 6);
        var stinger = AddInfect(Bob, "Stinger", 1, 1);
        Add(Alice, "Scout", 1, 1);
        Bot();
        AttacksTheBotWith(Bob, giant, stinger);

        await _game.RunTurnAsync(Bob);

        Alice.HasLost.Should().BeFalse();
        Alice.PoisonCounters.Should().Be(9);
        Alice.LifeTotal.Should().Be(14);
    }

    [Theory]
    [InlineData("Infect", null, false, 8)]
    [InlineData("toxic", 1, false, 9)]
    // CR 702.4b, 702.164c — two damage steps, toxic both times.
    [InlineData("toxic", 1, true, 8)]
    public async Task TheBot_AttacksForAPoisonKill(string keyword, int? arg, bool doubleStrike, int already)
    {
        var giant = Add(Carol, "Giant", 6, 6);
        giant.Tap();
        Dave.AddPoisonCounters(already);
        var stinger = Add(Alice, "Stinger", 2, 2);
        stinger.AddAbility(new KeywordAbility(keyword, stinger, Alice, arg: arg));
        if (doubleStrike) stinger.AddAbility(new KeywordAbility("Double strike", stinger, Alice));
        Bot();

        await _game.RunTurnAsync(Alice);

        Dave.HasLost.Should().BeTrue();
    }

    [Fact]
    public async Task TheBot_CountsOnNoPoisonKill_WhenTheOnePoisonAttackerCanBeBlocked()
    {
        // Dave blocks the stinger, not the bigger ace, so the ace goes to the top threat.
        var giant = Add(Carol, "Giant", 6, 6);
        giant.Tap();
        Dave.AddPoisonCounters(9);
        Add(Dave, "Guard", 0, 3);
        Add(Alice, "Ace", 5, 5);
        AddInfect(Alice, "Stinger", 1, 1);
        Bot();

        await _game.RunTurnAsync(Alice);

        Carol.LifeTotal.Should().Be(15);
    }

    [Fact]
    public void TheScore_PutsAnOpponentWhoCanPoisonTheBotOutFirst()
    {
        Alice.AddPoisonCounters(8);
        Add(Carol, "Giant", 6, 6);
        AddInfect(Dave, "Stinger", 2, 2);

        OpponentThreat.CanWinSoon(Alice, Dave).Should().BeTrue();
        OpponentThreat.CanWinSoon(Alice, Carol).Should().BeFalse();
        OpponentThreat.Top(_game.Context(Alice), Alice).Should().BeSameAs(Dave);
    }

    // ----- targets and choices --------------------------------------------

    private static TargetRequest PlayerRequest(IReadOnlyList<object> candidates) =>
        new("target player", 1, 1, candidates) { Intent = BotIntent.Burn };

    [Fact]
    public void APlayerTarget_IsTheTopThreatThatIsLegal()
    {
        Add(Carol, "Giant", 6, 6);
        Add(Dave, "Bear", 2, 2);

        TargetPolicy.Pick(_game.Context(Alice), Alice, PlayerRequest([Alice, Bob, Carol, Dave]))
            .Should().Equal(Carol);
        TargetPolicy.Pick(_game.Context(Alice), Alice, PlayerRequest([Alice, Bob, Dave]))
            .Should().Equal(Dave);
    }

    [Fact]
    public void ADepartedPlayer_IsNeverTargetedOrChosen()
    {
        Reseat(bob: 0);
        _game.CheckStateBasedActions();
        var ctx = _game.Context(Alice);

        TargetPolicy.Pick(ctx, Alice, PlayerRequest([Bob, Carol])).Should().Equal(Carol);
        OpponentThreat.Rank(ctx, Alice).Select(r => r.Opponent).Should().NotContain(Bob);
        OpponentThreat.TryChoosePlayers(ctx, Choice([Bob, Carol, Dave]), out var chosen).Should().BeTrue();
        chosen.Should().Equal(Carol);
    }

    private static ChoiceRequest Choice(IReadOnlyList<object> candidates, BotIntent intent = BotIntent.None) =>
        new(ChoiceKind.PickOne, "Choose an opponent", 1, 1, candidates, intent);

    [Fact]
    public async Task ChooseAnOpponent_TakesTheTopThreat()
    {
        Add(Dave, "Giant", 6, 6);

        var chosen = await Bot().ChoosePlayerAsync(_game.Context(Alice), [Bob, Carol, Dave], "Choose an opponent");

        chosen.Should().BeSameAs(Dave);
    }

    [Fact]
    public async Task ChooseAPlayer_ForSomethingThatHelps_TakesTheBot()
    {
        var chosen = await Bot().ChoosePlayerAsync(
            _game.Context(Alice), [Bob, Alice, Carol], "Choose a player to draw", BotIntent.Draw);

        chosen.Should().BeSameAs(Alice);
    }

    // ----- the search strategy --------------------------------------------

    [Fact]
    public void TheSearchStrategy_IsRefusedAtATable_AndSaysSo()
    {
        var sink = new CapturingBotDecisionSink();

        var bot = Bot(sink, "mcts");

        bot.InstalledStrategy.Should().BeOfType<HeuristicStrategy>();
        bot.StrategyRefusal.Should().Contain("4 players").And.Contain("heuristic");
        sink.OfType("Strategy").Should().ContainSingle()
            .Which.Context["refusal"].Should().Be(bot.StrategyRefusal);
    }

    [Fact]
    public void TheSearchStrategy_IsStillOfferedToTwoPlayers()
    {
        using var duel = new TestGame();

        var bot = BotSeat.Create(duel.Alice, "Default", seed: 1, strategy: "mcts");

        bot.InstalledStrategy.Should().BeOfType<Majik.Bot.Search.SearchStrategy>();
        bot.StrategyRefusal.Should().BeNull();
    }
}
