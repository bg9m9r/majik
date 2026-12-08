using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4955 — CR 508.1a, 509.1a, 110.2: a player attacks and blocks with the
/// creatures they control, whoever owns them. Real games: the control change is
/// made by a card and the attack by the turn's own declare attackers step.
/// </summary>
public class ControlledCreaturesInCombatTests
{
    private static TestGame Table()
    {
        var library = Enumerable.Repeat("Mountain", 10).ToArray();
        var game = new TestGame(alice: new(Deck: library), bob: new(Deck: library));
        // Each player always has something to attack with, so each is always
        // asked to declare attackers.
        game.Place(game.Alice, "Memnite");
        game.Place(game.Bob, "Memnite");
        return game;
    }

    private static Creature Creature(TestGame game, Player owner, string name) =>
        (Creature)game.Place(owner, name);

    /// <summary>Cast a spell in the caster's precombat main of the turn about to be run.</summary>
    private static void CastInPrecombatMain(
        TestGame game, Player caster, string name, string mana, params object[] targets)
    {
        var spell = game.Place(caster, name, ZoneType.Hand);
        game.Script(caster).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            game.AddMana(caster, mana);
            return new PriorityAction.CastSpell(spell, []);
        });
        game.Script(caster).QueueTargets(targets);
    }

    /// <summary>Run <paramref name="player"/>'s turn, attacking <paramref name="defender"/>
    /// with <paramref name="attacker"/> if the engine offers it. Returns what was offered.</summary>
    private static async Task<IReadOnlyList<Permanent>> TurnAttackingWithAsync(
        TestGame game, Player player, Permanent attacker, Player defender, int turn)
    {
        IReadOnlyList<Permanent> offered = [];
        game.Script(player).QueueAttackers(eligible =>
        {
            offered = eligible.ToList();
            return eligible.Contains(attacker)
                ? new CombatPlan([new AttackerDeclaration(attacker, defender)])
                : CombatPlan.None;
        });
        await game.RunTurnAsync(player, turn);
        offered.Should().NotBeEmpty($"{player.Name} was asked to declare attackers");
        return offered;
    }

    private static void ShouldBeControlledBy(TestGame game, Permanent permanent, Player controller)
    {
        permanent.Controller.Should().BeSameAs(controller);
        foreach (var player in game.Game.Players)
        {
            player.Zones.Battlefield.ContainsCard(permanent).Should().Be(
                ReferenceEquals(player, controller), $"{player.Name}'s battlefield list is what {player.Name} controls");
        }
    }

    // ── Until end of turn ───────────────────────────────────────────────

    [Theory]
    [InlineData("Zealous Conscripts", "4R", 2)]
    [InlineData("Malevolent Whispers", "3R", 4)] // +2/+0
    public async Task AStolenCreature_AttacksItsOwnerForTheThief_AndIsTheOwnersToAttackWithAfterwards(
        string spell, string mana, int damage)
    {
        using var game = Table();
        var bears = Creature(game, game.Alice, "Grizzly Bears");
        CastInPrecombatMain(game, game.Bob, spell, mana, bears);
        Player? controllerInCombat = null;
        game.Script(game.Bob).QueuePriorityAt(StepStateType.BeginningOfCombat, _ =>
        {
            controllerInCombat = bears.Controller;
            return PriorityAction.Pass;
        });

        var offeredToBob = await TurnAttackingWithAsync(game, game.Bob, bears, game.Alice, turn: 2);

        controllerInCombat.Should().BeSameAs(game.Bob);
        offeredToBob.Should().Contain(bears, "CR 508.1a: Bob controls it, and it has haste");
        game.Alice.LifeTotal.Should().Be(20 - damage, "it dealt combat damage to its owner");
        ShouldBeControlledBy(game, bears, game.Alice); // CR 514.2

        var offeredToAlice = await TurnAttackingWithAsync(game, game.Alice, bears, game.Bob, turn: 3);

        offeredToAlice.Should().Contain(bears);
        game.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task TheOwner_IsNotOfferedAStolenCreature_AndCannotAttackWithIt()
    {
        using var game = Table();
        var bears = Creature(game, game.Alice, "Grizzly Bears");
        var giant = Creature(game, game.Alice, "Hill Giant");
        game.Script(game.Bob).QueueTargets([bears]);
        game.Enter(game.Bob, "Zealous Conscripts"); // on Alice's turn
        await game.ResolveAsync();
        ShouldBeControlledBy(game, bears, game.Bob);

        IReadOnlyList<Permanent> offered = [];
        game.Script(game.Alice).QueueAttackers(eligible =>
        {
            offered = eligible.ToList();
            return CombatPlan.None;
        });
        await game.RunTurnAsync(game.Alice, turn: 2);

        offered.Should().Contain(giant).And.NotContain(bears);
        game.Bob.LifeTotal.Should().Be(20);
        ShouldBeControlledBy(game, bears, game.Alice);
    }

    // ── No duration, and "for as long as" ───────────────────────────────

    [Fact]
    public async Task ACreatureTakenWithNoDuration_AttacksOnceItsNewControllerHasHadItATurn()
    {
        using var game = Table();
        var lions = Creature(game, game.Alice, "Savannah Lions");
        CastInPrecombatMain(game, game.Bob, "Archmage's Charm", "UUU", lions);
        game.Script(game.Bob).QueueMode(2);

        var thatTurn = await TurnAttackingWithAsync(game, game.Bob, lions, game.Alice, turn: 2);

        ShouldBeControlledBy(game, lions, game.Bob);
        thatTurn.Should().NotContain(lions, "CR 302.6: no haste");
        game.Alice.LifeTotal.Should().Be(20);

        var ownersTurn = await TurnAttackingWithAsync(game, game.Alice, lions, game.Bob, turn: 3);
        ownersTurn.Should().NotContain(lions);

        var nextTurn = await TurnAttackingWithAsync(game, game.Bob, lions, game.Alice, turn: 4);

        nextTurn.Should().Contain(lions);
        game.Alice.LifeTotal.Should().Be(18);
        ShouldBeControlledBy(game, lions, game.Bob);
    }

    [Fact]
    public async Task ACreatureTakenForAsLongAs_UntapsAndAttacksForTheThief_UntilTheSourceLeaves()
    {
        using var game = Table();
        var bears = Creature(game, game.Alice, "Grizzly Bears");
        bears.Tap();
        game.SetTurn(game.Bob, turn: 2);
        game.Script(game.Bob).QueueTargets([bears]);
        var sower = (Permanent)game.Enter(game.Bob, "Sower of Temptation");
        await game.ResolveAsync();
        ShouldBeControlledBy(game, bears, game.Bob);

        var offered = await TurnAttackingWithAsync(game, game.Bob, bears, game.Alice, turn: 4);

        offered.Should().Contain(bears, "CR 502.3: it untapped in Bob's untap step");
        game.Alice.LifeTotal.Should().Be(18);

        using (game.Game.EnterScope())
            game.Services.Zones.MoveCard(sower, ZoneType.Battlefield, ZoneType.Graveyard);
        ShouldBeControlledBy(game, bears, game.Alice);

        var offeredToAlice = await TurnAttackingWithAsync(game, game.Alice, bears, game.Bob, turn: 5);
        offeredToAlice.Should().Contain(bears);
        game.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task AStolenCreature_BlocksForItsNewController_AndDiesToItsOwnersGraveyard()
    {
        using var game = Table();
        var lions = Creature(game, game.Alice, "Savannah Lions"); // 2/1
        var giant = Creature(game, game.Alice, "Hill Giant");     // 3/3
        game.SetTurn(game.Bob, turn: 2);
        game.Script(game.Bob).QueueTargets([lions]);
        game.Enter(game.Bob, "Sower of Temptation");
        await game.ResolveAsync();

        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(giant, game.Bob)]));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(lions, giant)]));
        await game.RunTurnAsync(game.Alice, turn: 3);

        game.Bob.LifeTotal.Should().Be(20, "the giant was blocked");
        lions.Zone.Should().Be(ZoneType.Graveyard);
        game.Alice.Zones.Graveyard.ContainsCard(lions).Should().BeTrue("CR 400.3");
        game.Game.Players.Should().OnlyContain(p => !p.Zones.Battlefield.ContainsCard(lions));
    }

    // ── Entering under another player's control ─────────────────────────

    [Fact]
    public async Task ACreaturePutOntoTheBattlefieldUnderAnotherPlayersControl_IsThatPlayersToAttackWith()
    {
        using var game = Table();
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);
        using (game.Game.EnterScope())
            game.Services.Zones.MoveCard(bears, ZoneType.Graveyard, ZoneType.Battlefield, game.Bob);
        ShouldBeControlledBy(game, bears, game.Bob);

        var offered = await TurnAttackingWithAsync(game, game.Bob, bears, game.Alice, turn: 2);

        offered.Should().Contain(bears);
        game.Alice.LifeTotal.Should().Be(18);
    }

    // ── CR 506.4: a change of control removes from combat ───────────────

    [Fact]
    public async Task AnAttackingCreatureWhoseControllerChanges_IsRemovedFromCombat()
    {
        using var game = Table();
        var bears = Creature(game, game.Alice, "Grizzly Bears");
        LiveAttack.Declare(game.Alice, game.Bob, bears);

        game.Script(game.Bob).QueueTargets([bears]);
        game.Enter(game.Bob, "Zealous Conscripts");
        await game.ResolveAsync();

        bears.IsAttacking().Should().BeFalse();
    }

    [Fact]
    public async Task AnAttackedPlaneswalkerWhoseControllerChanges_IsNoLongerAttacked()
    {
        using var game = Table();
        var bears = Creature(game, game.Alice, "Grizzly Bears");
        var jace = (Planeswalker)game.Place(game.Bob, "Jace Beleren");
        LiveAttack.Declare(game.Alice, jace, bears);

        game.Script(game.Alice).QueueTargets([jace]);
        game.Enter(game.Alice, "Zealous Conscripts");
        await game.ResolveAsync();

        jace.Controller.Should().BeSameAs(game.Alice);
        bears.IsAttacking().Should().BeTrue("CR 506.4c: it is still attacking");
        game.Game.Combat!.DefenderOf(bears).Should().BeNull("it is attacking nothing");
    }

    // ── "You control" in card behaviour, and leaving the battlefield ────

    [Fact]
    public async Task AStolenCreature_IsOneOfTheCreaturesItsNewControllerControls()
    {
        using var game = Table();
        var vanguard = Creature(game, game.Alice, "Elite Vanguard"); // a Human
        game.Script(game.Bob).QueueTargets([vanguard]);
        game.Enter(game.Bob, "Zealous Conscripts");
        await game.ResolveAsync();

        // "put a +1/+1 counter on each other Human you control"
        game.Enter(game.Bob, "Thalia's Lieutenant");
        await game.ResolveAsync();

        vanguard.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    /// <summary>CR 400.7, 613.7d — a change of control moves a permanent to
    /// another player's list but is no zone change: the same object, the same
    /// timestamp, no move announced, no "enters" trigger.</summary>
    [Fact]
    public async Task AChangeOfControl_IsNotAZoneChange()
    {
        using var game = Table();
        var visionary = Creature(game, game.Alice, "Elvish Visionary"); // "When this enters, draw a card."
        var before = (visionary.Ref, visionary.Timestamp, visionary.ZoneChangeCount);
        var hands = (game.Alice.Zones.Hand.Count, game.Bob.Zones.Hand.Count);
        var moved = game.Record<Majik.Core.Events.CardMovedEvent>();

        game.Script(game.Bob).QueueTargets([visionary]);
        game.Enter(game.Bob, "Zealous Conscripts");
        await game.ResolveAsync();

        ShouldBeControlledBy(game, visionary, game.Bob);
        (visionary.Ref, visionary.Timestamp, visionary.ZoneChangeCount).Should().Be(before);
        moved.Should().NotContain(e => ReferenceEquals(e.Card, visionary));
        (game.Alice.Zones.Hand.Count, game.Bob.Zones.Hand.Count).Should().Be(hands);
    }

    [Fact]
    public async Task AStolenCreatureThatIsBounced_ReturnsToItsOwnersHand()
    {
        using var game = Table();
        var bears = Creature(game, game.Alice, "Grizzly Bears");
        game.SetTurn(game.Bob, turn: 2);
        game.Script(game.Bob).QueueTargets([bears]);
        game.Enter(game.Bob, "Zealous Conscripts");
        await game.ResolveAsync();

        var unsummon = game.Place(game.Bob, "Unsummon", ZoneType.Hand);
        game.AddMana(game.Bob, "U");
        (await game.CastAsync(game.Bob, unsummon, bears)).Should().BeTrue();
        await game.ResolveAsync();

        game.Alice.Zones.Hand.ContainsCard(bears).Should().BeTrue("CR 400.3");
        game.Game.Players.Should().OnlyContain(p => !p.Zones.Battlefield.ContainsCard(bears));
    }

    [Fact]
    public async Task OfTwoControlEffects_TheOneLeftDecidesTheController_InWhateverOrderTheyEnd()
    {
        var library = Enumerable.Repeat("Mountain", 10).ToArray();
        using var game = new TestGame(alice: new(Deck: library), bob: new(Deck: library), carol: new(Deck: library));
        var bears = Creature(game, game.Alice, "Grizzly Bears");
        game.Script(game.Bob).QueueTargets([bears]);
        game.Enter(game.Bob, "Zealous Conscripts");
        await game.ResolveAsync();
        game.Script(game.Carol).QueueTargets([bears]);
        game.Enter(game.Carol, "Zealous Conscripts");
        await game.ResolveAsync();
        ShouldBeControlledBy(game, bears, game.Carol);

        // Both end in this turn's cleanup, the earlier one first (CR 514.2).
        await game.RunTurnAsync(game.Alice, turn: 2);

        ShouldBeControlledBy(game, bears, game.Alice);
    }
}
