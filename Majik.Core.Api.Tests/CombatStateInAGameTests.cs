using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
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
/// #4606 — the game's combat (<see cref="CombatState"/>) in whole turns of a
/// real game: what leaves combat and what stays in it is decided by the
/// objects the combat names, with no removal call (CR 506.4, 400.7, 509.1h),
/// and each attacker has its own target (CR 508.1b, 802.2a).
/// </summary>
public sealed class CombatStateInAGameTests
{
    private static TestGame NewGame(bool threeSeats = false) => new(
        alice: new(Deck: ["Plains", "Plains", "Plains", "Plains"]),
        bob: new(Deck: ["Plains", "Plains"]),
        carol: threeSeats ? new(Deck: ["Plains", "Plains"]) : null);

    private static CombatPlan Attack(object defender, params Permanent[] attackers) =>
        new(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList());

    private static PriorityAction Cast(ICard spell, params object[] targets) =>
        new PriorityAction.CastSpell(spell, targets);

    // CR 506.4, 400.7 — a creature that leaves the battlefield and returns is
    // a new object: it was never declared, so it is not attacking, and nothing
    // had to remove it from combat. The other attacker goes on.
    [Fact]
    public async Task AnAttackerThatIsFlickered_IsOutOfCombat_AndTheRestGoesOn()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var flickered = (Permanent)game.Place(alice, "Grizzly Bears");
        var other = (Permanent)game.Place(alice, "Centaur Courser");
        var cloudshift = game.Place(alice, "Cloudshift", ZoneType.Hand);
        game.Place(alice, "Plains");
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, flickered, other));
        script.QueueTargets([flickered]);
        var declared = (Attacking: new List<Permanent>(), Ref: default(ObjectRef));
        var afterFlicker = (Attacking: new List<Permanent>(), IsAttacking: true, Zone: ZoneType.None, Tapped: true);
        script.QueuePriorityAt(StepStateType.DeclareAttackers, _ =>
        {
            declared = (game.Game.Combat!.AttackingCreatures().ToList(), flickered.Ref);
            return Cast(cloudshift, flickered);
        });
        script.QueuePriorityAt(StepStateType.DeclareAttackers, _ => PriorityAction.Pass);
        script.QueuePriorityAt(StepStateType.DeclareAttackers, _ =>
        {
            afterFlicker = (game.Game.Combat!.AttackingCreatures().ToList(), flickered.IsAttacking(),
                flickered.Zone, flickered.IsTapped);
            return PriorityAction.Pass;
        });
        IReadOnlyList<Permanent>? atBlocks = null;
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            atBlocks = game.Game.Combat!.AttackingCreatures();
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        declared.Attacking.Should().Equal(flickered, other);
        afterFlicker.Zone.Should().Be(ZoneType.Battlefield, "Cloudshift returned it");
        flickered.Ref.Should().NotBe(declared.Ref, "it is a new object (CR 400.7)");
        afterFlicker.IsAttacking.Should().BeFalse("the creature that was declared is gone (CR 506.4)");
        afterFlicker.Tapped.Should().BeFalse("the new object was never tapped to attack");
        afterFlicker.Attacking.Should().Equal(other);
        atBlocks.Should().Equal(other);
        bob.LifeTotal.Should().Be(17, "only the Centaur Courser (3) dealt combat damage");
        game.Game.Combat.Should().BeNull("CR 511.3 — combat is over");
    }

    // CR 508.8 — the only attacker is flickered: no creature is attacking, so
    // there are no declare blockers and combat damage steps.
    [Fact]
    public async Task WhenTheOnlyAttackerIsFlickered_NoBlockersAreDeclaredAndNoDamageIsDealt()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var cloudshift = game.Place(alice, "Cloudshift", ZoneType.Hand);
        game.Place(alice, "Plains");
        var steps = game.Record<Majik.Core.Events.StepStartedEvent>();
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, bears));
        script.QueueTargets([bears]);
        script.QueuePriorityAt(StepStateType.DeclareAttackers, _ => Cast(cloudshift, bears));

        await game.RunTurnAsync(alice);

        bears.Zone.Should().Be(ZoneType.Battlefield);
        bob.LifeTotal.Should().Be(20);
        steps.Select(s => s.StepType).Should().NotContain(StepStateType.DeclareBlockers)
            .And.NotContain(StepStateType.CombatDamage);
    }

    // CR 509.1h — "it remains a blocked creature even if all the creatures
    // blocking it are removed from combat": the blocker dies in the declare
    // blockers step and the attacker, with no trample, deals no damage.
    [Fact]
    public async Task ABlockedAttacker_StaysBlocked_WhenItsBlockerDies()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var courser = (Permanent)game.Place(alice, "Centaur Courser");
        var memnite = (Permanent)game.Place(bob, "Memnite");
        var shock = game.Place(alice, "Shock", ZoneType.Hand);
        game.Place(alice, "Mountain");
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, courser));
        script.QueueTargets([memnite]);
        game.Script(bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(memnite, courser)]));
        var blocked = (Blocked: false, Blockers: new List<Permanent>());
        var afterShock = (Blocked: false, Unblocked: true, Blockers: new List<Permanent>(), Blocking: true);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            var combat = game.Game.Combat!;
            blocked = (combat.IsBlocked(courser), combat.BlockersOf(courser).ToList());
            return Cast(shock, memnite);
        });
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => PriorityAction.Pass);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            var combat = game.Game.Combat!;
            afterShock = (combat.IsBlocked(courser), combat.IsUnblocked(courser),
                combat.BlockersOf(courser).ToList(), memnite.IsBlocking());
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        blocked.Blocked.Should().BeTrue();
        blocked.Blockers.Should().Equal(memnite);
        memnite.Zone.Should().Be(ZoneType.Graveyard, "Shock killed it");
        afterShock.Blocking.Should().BeFalse("it left the battlefield (CR 506.4)");
        afterShock.Blockers.Should().BeEmpty();
        afterShock.Blocked.Should().BeTrue("CR 509.1h");
        afterShock.Unblocked.Should().BeFalse();
        bob.LifeTotal.Should().Be(20, "a blocked creature with no trample assigns no damage to the player (CR 510.1c)");
    }

    // CR 506.4c — the planeswalker a creature attacks leaves the battlefield
    // and returns: it is a new object, so the creature is still attacking but
    // attacks nothing, and deals no combat damage.
    [Fact]
    public async Task AnAttackedPlaneswalkerThatLeavesAndReturns_IsNoLongerAttacked()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var walker = game.Place(bob, new Planeswalker("Walker", "{3}", 4));
        var script = game.Script(alice);
        script.QueueAttackers(Attack(walker, bears));
        object? attackedAsDeclared = null;
        script.QueuePriorityAt(StepStateType.DeclareAttackers, _ =>
        {
            attackedAsDeclared = game.Game.Combat!.DefenderOf(bears);
            // Bob's blink: "exile target permanent you control, then return it".
            game.PushSpell(bob, new Instant("Blink", "{0}"), new Effect("blink", () =>
            {
                game.Services.Zones.MoveCard(walker, ZoneType.Battlefield, ZoneType.Exile);
                game.Services.Zones.MoveCard(walker, ZoneType.Exile, ZoneType.Battlefield);
            }));
            return PriorityAction.Pass;
        });
        var afterBlink = (Attacking: false, Attacked: (object?)walker, DefendingPlayer: (Player?)null);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            var combat = game.Game.Combat!;
            afterBlink = (combat.IsAttacking(bears), combat.DefenderOf(bears), combat.DefendingPlayerOf(bears));
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        attackedAsDeclared.Should().BeSameAs(walker);
        walker.Zone.Should().Be(ZoneType.Battlefield, "it came back");
        afterBlink.Attacking.Should().BeTrue("the creature itself has not left combat");
        afterBlink.Attacked.Should().BeNull("the planeswalker it attacked is gone (CR 506.4c, 400.7)");
        afterBlink.DefendingPlayer.Should().BeSameAs(bob, "CR 508.5 — the defending player for it is unchanged");
        walker.Loyalty.Should().Be(4, "it is not the planeswalker that was attacked: it is dealt no combat damage");
        bob.LifeTotal.Should().Be(20, "nor is its controller (CR 506.4c)");
    }

    // CR 508.1b, 802.2, 802.2a — with three players each attacker has what it
    // attacks, and the defending players are read from the combat, not stored.
    [Fact]
    public async Task InAThreePlayerGame_TheCombatSaysWhatEachCreatureAttacks()
    {
        using var game = NewGame(threeSeats: true);
        var (alice, bob, carol) = (game.Alice, game.Bob, game.Carol);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var walker = game.Place(carol, new Planeswalker("Walker", "{3}", 4));
        var courser = (Permanent)game.Place(alice, "Centaur Courser");
        var script = game.Script(alice);
        script.QueueAttackers(new CombatPlan(
        [
            new AttackerDeclaration(bears, carol),
            new AttackerDeclaration(courser, walker),
        ]));
        var seen = (Defending: new List<Player>(), Attacked: new List<Player>(), AtCarol: new List<Permanent>(),
            Bears: (object?)null, Courser: (object?)null, CourserPlayer: (Player?)null);
        script.QueuePriorityAt(StepStateType.DeclareAttackers, _ =>
        {
            var combat = game.Game.Combat!;
            seen = (combat.DefendingPlayers.ToList(), combat.AttackedPlayers.ToList(),
                combat.AttackingCreatures(carol).ToList(),
                combat.DefenderOf(bears), combat.DefenderOf(courser), combat.DefendingPlayerOf(courser));
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        seen.Defending.Should().Equal(bob, carol);
        seen.Attacked.Should().Equal(carol);
        seen.AtCarol.Should().Equal(bears, courser);
        seen.Bears.Should().BeSameAs(carol);
        seen.Courser.Should().BeSameAs(walker);
        seen.CourserPlayer.Should().BeSameAs(carol);
        carol.LifeTotal.Should().Be(18, "the Bears attacked Carol");
        walker.Loyalty.Should().Be(1, "the Courser attacked her planeswalker (CR 510.1b)");
        bob.LifeTotal.Should().Be(20);
    }

    // CR 506.1, 511.3 — the game has a combat from the declaration of the
    // first attacker until the end of combat step ends, and at no other time.
    [Fact]
    public async Task OutsideCombat_TheGameHasNoCombat()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var script = game.Script(alice);
        var inMain = (Combat: (CombatState?)null, Attacking: true);
        script.QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            inMain = (game.Game.Combat, bears.IsAttacking());
            return PriorityAction.Pass;
        });
        script.QueueAttackers(Attack(game.Bob, bears));
        var afterCombat = (Combat: (CombatState?)null, Attacking: true);
        script.QueuePriorityAt(StepStateType.PostCombatMain, _ =>
        {
            afterCombat = (game.Game.Combat, bears.IsAttacking());
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        inMain.Combat.Should().BeNull("no creature is attacking before the declaration");
        inMain.Attacking.Should().BeFalse();
        game.Bob.LifeTotal.Should().Be(18);
        afterCombat.Combat.Should().BeNull("CR 511.3 — every creature was removed from combat");
        afterCombat.Attacking.Should().BeFalse();
    }
}
