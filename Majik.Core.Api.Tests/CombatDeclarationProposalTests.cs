using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Decisions;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.TestSupport;
using Xunit;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4607 — attack and block declarations are proposals (CR 508.1, 509.1):
/// the choice is checked, every cost is totalled and paid once, and only then
/// does anything attack or block. A declaration that is not paid for is
/// reversed (CR 732.1). Whole turns of real games.
/// </summary>
public sealed class CombatDeclarationProposalTests
{
    private static TestGame NewGame(bool threeSeats = false) => new(
        alice: new(Deck: ["Plains", "Plains", "Plains", "Plains"]),
        bob: new(Deck: ["Plains", "Plains"]),
        carol: threeSeats ? new(Deck: ["Plains", "Plains"]) : null);

    private static CombatPlan Attack(object defender, params Permanent[] attackers) =>
        new(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList());

    private static BlockPlan Block(Permanent blocker, Permanent attacker) =>
        new([new BlockerDeclaration(blocker, attacker)]);

    private static string Fingerprint(TestGame game) =>
        StateFingerprint.Of(game.Game.Players, game.Services.Stack, 0);

    private static List<Permanent> Lands(TestGame game, Player owner, int count) =>
        Enumerable.Range(0, count).Select(_ => (Permanent)game.Place(owner, "Wastes")).ToList();

    // CR 508.1h-j — the costs of every declared attacker are one total, asked
    // and paid once.
    [Fact]
    public async Task TheCostsOfEveryAttacker_AreTotalledAndPaidOnce()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var courser = (Permanent)game.Place(alice, "Centaur Courser");
        var lands = Lands(game, alice, 4);
        game.Place(bob, "Propaganda");
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, bears, courser));
        script.QueueYesNo(true);

        await game.RunTurnAsync(alice);

        bob.LifeTotal.Should().Be(15);
        lands.Should().OnlyContain(l => l.IsTapped);
    }

    // CR 732.1 — a total that is not paid reverses the whole declaration: the
    // game is as it was, and the player declares again.
    [Fact]
    public async Task ADeclinedCost_ReversesTheDeclaration_AndThePlayerDeclaresAgain()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var courser = (Permanent)game.Place(alice, "Centaur Courser");
        var lands = Lands(game, alice, 4);
        game.Place(bob, "Propaganda");
        var script = game.Script(alice);
        string? first = null, second = null;
        script.QueueAttackers(_ =>
        {
            first = Fingerprint(game);
            return Attack(bob, bears, courser);
        });
        script.QueueYesNo(false);
        script.QueueAttackers(_ =>
        {
            second = Fingerprint(game);
            return Attack(bob, courser);
        });
        script.QueueYesNo(true);

        await game.RunTurnAsync(alice);

        second.Should().Be(first, "nothing was tapped or paid for the reversed declaration");
        script.ActionsReversed.Should().ContainSingle().Which.Should().Contain("508.1j");
        bob.LifeTotal.Should().Be(17, "only the Courser attacked");
        lands.Count(l => l.IsTapped).Should().Be(2);
    }

    // CR 732.1 — a seat that never pays cannot hold the game: after
    // DeclarationPipeline.MaxReversals reversals the declaration that makes
    // no choice is taken, which costs nothing.
    [Fact]
    public async Task ASeatThatNeverPays_GetsTheEmptyDeclaration_AfterTheCap()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var lands = Lands(game, alice, 2);
        game.Place(bob, "Propaganda");
        var script = game.Script(alice);
        for (var i = 0; i < Majik.Core.Combat.Declarations.DeclarationPipeline.MaxReversals; i++)
        {
            script.QueueAttackers(Attack(bob, bears));
            script.QueueYesNo(false);
        }

        await game.RunTurnAsync(alice);

        script.ActionsReversed.Should().HaveCount(Majik.Core.Combat.Declarations.DeclarationPipeline.MaxReversals);
        bob.LifeTotal.Should().Be(20, "the last try is the declaration that makes no choice");
        bears.IsTapped.Should().BeFalse();
        lands.Should().OnlyContain(l => !l.IsTapped);
    }

    // CR 508.1g, 732.1 — an exert chosen for an attack that is then reversed
    // is not paid: the creature is not exerted and its "when you do" ability
    // does not trigger.
    [Fact]
    public async Task AnExertChosenForAReversedAttack_IsNotPaid()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var glorybringer = (Permanent)game.Place(alice, "Glorybringer");
        var bears = (Permanent)game.Place(bob, "Grizzly Bears");
        var lands = Lands(game, alice, 2);
        game.Place(bob, "Propaganda");
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, glorybringer));
        script.QueueYesNo(true);   // exert
        script.QueueYesNo(false);  // decline {2}
        script.QueueAttackers(CombatPlan.None);

        await game.RunTurnAsync(alice);

        script.ActionsReversed.Should().ContainSingle();
        glorybringer.ExertedThisTurn.Should().BeFalse();
        glorybringer.IsTapped.Should().BeFalse();
        bears.Zone.Should().Be(Majik.Core.Zones.ZoneType.Battlefield);
        bob.LifeTotal.Should().Be(20);
        lands.Should().OnlyContain(l => !l.IsTapped);
    }

    private static void TaxBlocks(TestGame game) =>
        game.Services.AttackRestrictions.Register(new BlockCost((_, _) => 2));

    // CR 509.1d-f, 732.1 — block costs are one total, paid once; declined, the
    // whole block is reversed and the defending player declares again.
    [Fact]
    public async Task ADeclinedBlockCost_ReversesTheBlock_AndTheDefenderDeclaresAgain()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var courser = (Permanent)game.Place(alice, "Centaur Courser");
        var first = (Permanent)game.Place(bob, "Grizzly Bears");
        var second = (Permanent)game.Place(bob, "Grizzly Bears");
        var lands = Lands(game, bob, 4);
        TaxBlocks(game);
        game.Script(alice).QueueAttackers(Attack(bob, bears, courser));
        var script = game.Script(bob);
        script.QueueBlockers(new BlockPlan(
        [
            new BlockerDeclaration(first, bears),
            new BlockerDeclaration(second, courser),
        ]));
        script.QueueYesNo(false);
        script.QueueBlockers(Block(second, courser));
        script.QueueYesNo(true);

        await game.RunTurnAsync(alice);

        script.ActionsReversed.Should().ContainSingle().Which.Should().Contain("509.1f");
        lands.Count(l => l.IsTapped).Should().Be(2, "only the block that stood was paid for");
        bob.LifeTotal.Should().Be(18, "the Bears were not blocked in the end");
    }

    // CR 509.1d-f — two blockers at {2} each with 3 mana: both cannot be
    // declared.
    [Fact]
    [ExpectsRefusedAnswer(typeof(DeclareBlockers))]
    public async Task TwoBlockersWithManaForOne_AreRefused()
    {
        using var faults = Majik.Core.Game.EngineDiagnostics.Collect();
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var courser = (Permanent)game.Place(alice, "Centaur Courser");
        var first = (Permanent)game.Place(bob, "Grizzly Bears");
        var second = (Permanent)game.Place(bob, "Grizzly Bears");
        var lands = Lands(game, bob, 3);
        TaxBlocks(game);
        game.Script(alice).QueueAttackers(Attack(bob, bears, courser));
        game.Script(bob).QueueBlockers(new BlockPlan(
        [
            new BlockerDeclaration(first, bears),
            new BlockerDeclaration(second, courser),
        ]));
        game.Script(bob).QueueYesNo(true);

        await game.RunTurnAsync(alice);

        faults.Faults.Should().ContainSingle().Which.Exception.Message.Should().Contain("can't pay {4}");
        lands.Count(l => l.IsTapped).Should().Be(2, "the legal part, one block, was paid for");
        bob.LifeTotal.Should().Be(17);
    }

    // CR 509.1, 802.4, 802.4a — each attacked player declares their own
    // blockers against the creatures attacking them.
    [Fact]
    public async Task InAThreePlayerGame_EachAttackedPlayerDeclaresTheirOwnBlockers()
    {
        using var game = NewGame(threeSeats: true);
        var (alice, bob, carol) = (game.Alice, game.Bob, game.Carol);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var courser = (Permanent)game.Place(alice, "Centaur Courser");
        var bobsWall = (Permanent)game.Place(bob, "Grizzly Bears");
        var carolsWall = (Permanent)game.Place(carol, "Grizzly Bears");
        game.Script(alice).QueueAttackers(new CombatPlan(
        [
            new AttackerDeclaration(bears, bob),
            new AttackerDeclaration(courser, carol),
        ]));
        game.Script(bob).QueueBlockers(Block(bobsWall, bears));
        game.Script(carol).QueueBlockers(Block(carolsWall, courser));
        var blocked = new List<Permanent>();
        game.Script(alice).QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            var combat = game.Game.Combat!;
            blocked.AddRange(new[] { bears, courser }.Where(a => combat.IsBlocked(a)));
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        blocked.Should().Equal(bears, courser);
        bob.LifeTotal.Should().Be(20);
        carol.LifeTotal.Should().Be(20);
    }

    // CR 800.1, 802.4 — a player who is not attacked declares nothing, and the
    // one who is attacked is asked even though they are not next in turn order.
    [Fact]
    public async Task OnlyTheAttackedPlayer_IsAskedToBlock()
    {
        using var game = NewGame(threeSeats: true);
        var (alice, carol) = (game.Alice, game.Carol);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var wall = (Permanent)game.Place(carol, "Centaur Courser");
        game.Script(alice).QueueAttackers(Attack(carol, bears));
        game.Script(carol).QueueBlockers(Block(wall, bears));

        await game.RunTurnAsync(alice);

        carol.LifeTotal.Should().Be(20);
        bears.Zone.Should().Be(Majik.Core.Zones.ZoneType.Graveyard);
    }
}
