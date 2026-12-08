using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4606, #4192 — the events of a whole declaration in a real game. The
/// combat flow publishes <see cref="AttackersDeclaredEvent"/> once the
/// attackers are declared (CR 508.1m), <see cref="BlockersDeclaredEvent"/> once
/// the blockers are (CR 509.1h) and <see cref="CombatEndedEvent"/> as combat
/// ends (CR 511.3), each once and each with the game's combat. Before, only a
/// combat manager no game built published them, so "whenever you attack" and
/// "whenever ~ becomes blocked" abilities that listen for them never
/// triggered.
/// </summary>
public sealed class CombatDeclarationEventsInAGameTests
{
    private static TestGame NewGame() => new(
        alice: new(Deck: ["Mountain", "Mountain", "Mountain", "Mountain"]),
        bob: new(Deck: ["Mountain", "Mountain"]));

    private static CombatPlan Attack(object defender, params Permanent[] attackers) =>
        new(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList());

    // CR 508.1m, 509.1h, 511.3 — one event per declaration and one as combat
    // ends, read as they are published: the attackers with what they attack,
    // the block, and the attacking player.
    [Fact]
    public async Task ACombat_PublishesEachDeclarationOnce_WithTheGamesCombat()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var courser = (Permanent)game.Place(alice, "Centaur Courser");
        var memnite = (Permanent)game.Place(bob, "Memnite");
        game.Script(alice).QueueAttackers(Attack(bob, bears, courser));
        game.Script(bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(memnite, bears)]));
        var attacks = new List<(bool IsTheGames, List<Permanent> Attackers, List<Player> Defending, int Tally)>();
        var blocks = new List<(bool IsTheGames, List<Permanent> Blockers, bool BearsBlocked, bool CourserUnblocked)>();
        var ends = new List<(bool IsTheGames, Guid Attacking)>();
        var bus = game.Services.EventBus;
        bus.Subscribe<AttackersDeclaredEvent>(e => attacks.Add((ReferenceEquals(e.Combat, game.Game.Combat),
            e.Combat.AttackingCreatures().ToList(), e.Combat.DefendingPlayers.ToList(),
            game.Services.TurnState.AttackersDeclaredThisCombat)));
        bus.Subscribe<BlockersDeclaredEvent>(e => blocks.Add((ReferenceEquals(e.Combat, game.Game.Combat),
            e.Combat.BlockingCreatures().ToList(), e.Combat.IsBlocked(bears), e.Combat.IsUnblocked(courser))));
        bus.Subscribe<CombatEndedEvent>(e => ends.Add((ReferenceEquals(e.Combat, game.Game.Combat),
            e.Combat.AttackingPlayerId)));

        await game.RunTurnAsync(alice);

        attacks.Should().ContainSingle("CR 508.1m — the declaration is one event, whatever the number of attackers");
        attacks[0].IsTheGames.Should().BeTrue();
        attacks[0].Attackers.Should().Equal(bears, courser);
        attacks[0].Defending.Should().Equal(bob);
        game.Services.TurnState.AttackersDeclaredThisTurn.Should().Be(2, "the turn's tally reads the declaration");
        blocks.Should().ContainSingle("CR 509.1h — the block declaration is one event");
        blocks[0].IsTheGames.Should().BeTrue();
        blocks[0].Blockers.Should().Equal(memnite);
        blocks[0].BearsBlocked.Should().BeTrue();
        blocks[0].CourserUnblocked.Should().BeTrue();
        ends.Should().ContainSingle("CR 511.3 — combat ends once");
        ends[0].Should().Be((true, alice.Id), "the event is published while the game is still in that combat");
        game.Game.Combat.Should().BeNull();
        bob.LifeTotal.Should().Be(17, "the Centaur Courser was not blocked");
    }

    // CR 508.8 — no creature is declared: there was no declaration, no block
    // and no combat to end.
    [Fact]
    public async Task ATurnWithNoAttack_PublishesNoDeclaration()
    {
        using var game = NewGame();
        game.Place(game.Alice, "Grizzly Bears");
        var attacks = game.Record<AttackersDeclaredEvent>();
        var blocks = game.Record<BlockersDeclaredEvent>();
        var ends = game.Record<CombatEndedEvent>();

        await game.RunTurnAsync(game.Alice);

        attacks.Should().BeEmpty();
        blocks.Should().BeEmpty();
        ends.Should().BeEmpty();
        game.Services.TurnState.AttackersDeclaredThisTurn.Should().Be(0);
    }

    // CR 508.1m, 603.2 — Hired Claw: "Whenever you attack with one or more
    // Lizards, this creature deals 1 damage to target opponent." It listens
    // for the declaration: the opponent takes 1 from the ability and 1 in
    // combat.
    [Fact]
    public async Task WheneverYouAttack_TriggersOnTheDeclaration_HiredClaw()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var claw = (Permanent)game.Place(alice, "Hired Claw");
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, claw));
        script.QueueTargets([bob]);

        await game.RunTurnAsync(alice);

        bob.LifeTotal.Should().Be(18, "1 from the attack trigger and 1 combat damage from the 1/1");
    }

    // The same ability when its controller does not attack with a Lizard:
    // the declaration is published and the ability does not trigger.
    [Fact]
    public async Task WheneverYouAttackWithALizard_DoesNotTrigger_WhenNoLizardAttacks()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        game.Place(alice, "Hired Claw");
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        game.Script(alice).QueueAttackers(Attack(bob, bears));

        await game.RunTurnAsync(alice);

        bob.LifeTotal.Should().Be(18, "only the Grizzly Bears' combat damage");
    }

    // CR 509.1h, 509.3c — Ichorclaw Myr: "Whenever this creature becomes
    // blocked, it gets +2/+2 until end of turn." The 1/1 is blocked by a 2/2:
    // as a 3/3 it survives the block and its infect damage kills the blocker
    // (CR 702.90b, 704.5f).
    [Fact]
    public async Task WheneverThisBecomesBlocked_TriggersOnTheBlockDeclaration_IchorclawMyr()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var myr = (Permanent)game.Place(alice, "Ichorclaw Myr");
        var bears = (Permanent)game.Place(bob, "Grizzly Bears");
        game.Script(alice).QueueAttackers(Attack(bob, myr));
        game.Script(bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(bears, myr)]));

        await game.RunTurnAsync(alice);

        myr.Zone.Should().Be(ZoneType.Battlefield, "a 3/3 survives 2 damage");
        bears.Zone.Should().Be(ZoneType.Graveyard, "three -1/-1 counters on a 2/2");
        bob.LifeTotal.Should().Be(20);
    }

    // The same creature unblocked: the block declaration is published and
    // the ability does not trigger, so it deals 1 infect damage (CR 702.90c).
    [Fact]
    public async Task WheneverThisBecomesBlocked_DoesNotTrigger_WhenItIsNotBlocked()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var myr = (Permanent)game.Place(alice, "Ichorclaw Myr");
        game.Place(bob, "Grizzly Bears");
        game.Script(alice).QueueAttackers(Attack(bob, myr));
        var blocks = game.Record<BlockersDeclaredEvent>();

        await game.RunTurnAsync(alice);

        blocks.Should().ContainSingle("blockers were declared: none");
        bob.PoisonCounters.Should().Be(1, "1 infect damage, not 3");
        bob.LifeTotal.Should().Be(20);
    }

    // #3953 — CR 702.139a, 603.12, 702.139c — Glorybringer: "You may exert
    // this creature as it attacks. When you do, it deals 4 damage to target
    // non-Dragon creature an opponent controls." Its controller is asked as
    // it attacks and the reflexive ability kills the 2/2. That the exerted
    // creature does not untap in its controller's next untap step is #4836.
    [Fact]
    public async Task ExertAsItAttacks_AsksInAGame_AndDealsItsDamage_Glorybringer()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var glorybringer = (Permanent)game.Place(alice, "Glorybringer");
        var bears = (Permanent)game.Place(bob, "Grizzly Bears");
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, glorybringer));
        script.QueueYesNo(true);
        script.QueueTargets([bears]);

        await game.RunTurnAsync(alice);

        bears.Zone.Should().Be(ZoneType.Graveyard, "4 damage from the exert ability");
        bob.LifeTotal.Should().Be(16, "Glorybringer was not blocked");
        glorybringer.IsTapped.Should().BeTrue();

        await game.RunTurnAsync(bob, turn: 3);
        bool? tappedInUpkeep = null;
        script.QueuePriorityAt(StepStateType.Upkeep, _ =>
        {
            tappedInUpkeep = glorybringer.IsTapped;
            return PriorityAction.Pass;
        });
        await game.RunTurnAsync(alice, turn: 4);

        // The factory lifts "doesn't untap" as that untap step begins, before
        // the untap (#4836, a class of eight factories): the printed outcome.
        ExpectedFailure.Because(4836, () => tappedInUpkeep.Should().BeTrue(
            "an exerted creature does not untap during its controller's next untap step"));
    }

    // The same creature when its controller declines: no damage, and it
    // untaps as usual.
    [Fact]
    public async Task ExertAsItAttacks_Declined_DoesNothing_Glorybringer()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var glorybringer = (Permanent)game.Place(alice, "Glorybringer");
        var bears = (Permanent)game.Place(bob, "Grizzly Bears");
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, glorybringer));
        script.QueueYesNo(false);

        await game.RunTurnAsync(alice);

        bears.Zone.Should().Be(ZoneType.Battlefield);
        bob.LifeTotal.Should().Be(16);

        await game.RunTurnAsync(bob, turn: 3);
        bool? tappedInUpkeep = null;
        script.QueuePriorityAt(StepStateType.Upkeep, _ =>
        {
            tappedInUpkeep = glorybringer.IsTapped;
            return PriorityAction.Pass;
        });
        await game.RunTurnAsync(alice, turn: 4);

        tappedInUpkeep.Should().BeFalse("it was not exerted");
    }

    // #3953 — CR 702.139a, 500.8, 506.1 — Combat Celebrant: "If this creature
    // hasn't been exerted this turn, you may exert it as it attacks. When you
    // do, untap all other creatures you control and after this phase, there
    // is an additional combat phase." The other attacker untaps and attacks
    // again in the second combat.
    [Fact]
    public async Task ExertAsItAttacks_GivesAnAdditionalCombatPhase_CombatCelebrant()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var celebrant = (Permanent)game.Place(alice, "Combat Celebrant");
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, celebrant, bears));
        script.QueueYesNo(true);
        script.QueueAttackers(Attack(bob, bears));
        var declarations = new List<List<Permanent>>();
        game.Services.EventBus.Subscribe<AttackersDeclaredEvent>(e =>
            declarations.Add(e.Combat.AttackingCreatures().ToList()));

        await game.RunTurnAsync(alice);

        declarations.Should().HaveCount(2, "there are two combat phases, each with its declaration");
        declarations[0].Should().Equal(celebrant, bears);
        declarations[1].Should().Equal(new[] { bears }, "the Grizzly Bears untapped; the exerted Celebrant stays tapped");
        bob.LifeTotal.Should().Be(12, "4 + 2 in the first combat and 2 in the second");
    }
}
