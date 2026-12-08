using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4606 — the game's combat (<see cref="CombatState"/>,
/// <see cref="Majik.Core.Game.Game.Combat"/>): who attacks what, who blocks
/// whom and which attackers are blocked, as data of the game, named by object
/// (CR 506-511, 802). Three seats, so "the defender" is never one player.
/// </summary>
public sealed class CombatStateTests : IDisposable
{
    private readonly TestGame _game = new(carol: new());
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;

    public void Dispose() => _game.Dispose();

    private Creature Bear(Player owner, string name = "Bear") =>
        _game.Place(owner, new Creature(name, "{1}{G}", 2, 2) { Owner = owner, Controller = owner });

    private Planeswalker Walker(Player owner) =>
        _game.Place(owner, new Planeswalker("Walker", "{3}", 4) { Owner = owner, Controller = owner });

    // ------------------------------------------------------------------
    // No combat
    // ------------------------------------------------------------------

    [Fact]
    public void OutsideCombat_TheGameHasNoCombat_AndNothingIsAttackingOrBlocking()
    {
        var bear = Bear(Alice);

        _game.Game.Combat.Should().BeNull("no creature is attacking");
        bear.IsAttacking().Should().BeFalse();
        bear.IsBlocking().Should().BeFalse();
        bear.IsAttackingOrBlocking().Should().BeFalse();
        bear.IsBlocked().Should().BeFalse();
        bear.IsUnblocked().Should().BeFalse();
        CombatStatus.AttackingCreatures(Alice).Should().BeEmpty();
        CombatStatus.AttackingOrBlocking(Alice).Should().BeEmpty();
    }

    [Fact]
    public void EndingTheCombat_RemovesEveryCreatureFromIt()
    {
        // CR 511.3 — as the end of combat step ends.
        var attacker = Bear(Alice);
        var blocker = Bear(Bob);
        LiveAttack.Declare(Alice, Bob, attacker);
        LiveAttack.Block(blocker, attacker);

        _game.Game.EndCombat();

        _game.Game.Combat.Should().BeNull();
        attacker.IsAttackingOrBlocking().Should().BeFalse();
        blocker.IsAttackingOrBlocking().Should().BeFalse();
        CombatStatus.AttackingOrBlocking(Bob).Should().BeEmpty();
    }

    // ------------------------------------------------------------------
    // Attackers, each with what it attacks (CR 508.1b, 802.2a)
    // ------------------------------------------------------------------

    [Fact]
    public void EachAttackerHasItsOwnTarget_AndTheDefendingPlayersAreDerived()
    {
        var atBob = Bear(Alice, "At Bob");
        var atCarol = Bear(Alice, "At Carol");
        var atWalker = Bear(Alice, "At Walker");
        var idle = Bear(Alice, "Idle");
        var walker = Walker(Carol);

        var combat = LiveAttack.Declare(Alice, Bob, atBob);
        LiveAttack.Declare(Alice, Carol, atCarol);
        LiveAttack.Declare(Alice, walker, atWalker);

        _game.Game.Combat.Should().BeSameAs(combat);
        combat.AttackingPlayer.Should().BeSameAs(Alice);
        combat.AttackingCreatures().Should().Equal(new Permanent[] { atBob, atCarol, atWalker },
            "in the order they were declared");
        idle.IsAttacking().Should().BeFalse();

        combat.DefenderOf(atBob).Should().BeSameAs(Bob);
        combat.DefenderOf(atCarol).Should().BeSameAs(Carol);
        combat.DefenderOf(atWalker).Should().BeSameAs(walker, "CR 508.1b — it attacks the planeswalker");
        combat.DefendingPlayerOf(atWalker).Should().BeSameAs(Carol,
            "CR 802.2a — the controller of the planeswalker it attacks");
        combat.AttackOf(atWalker)!.Target.Should().Be(AttackTarget.Planeswalker(walker));
        combat.AttackOf(atBob)!.Target.IsPlayer.Should().BeTrue();

        combat.DefendingPlayers.Should().Equal(Bob, Carol);
        combat.AttackedPlayers.Should().Equal(Bob, Carol);
        combat.AttackingCreatures(Bob).Should().Equal(atBob);
        combat.AttackingCreatures(Carol).Should().Equal(new Permanent[] { atCarol, atWalker },
            "CR 802.4a — a creature attacking a player's planeswalker is among those they may block");
    }

    [Fact]
    public void ADefendingPlayerNothingAttacks_IsNotAnAttackedPlayer()
    {
        // CR 802.2 — every opponent is a defending player; CR 802.4 — only
        // the attacked ones declare blockers.
        var combat = LiveAttack.Declare(Alice, Carol, Bear(Alice));

        combat.DefendingPlayers.Should().Equal(Bob, Carol);
        combat.AttackedPlayers.Should().Equal(Carol);
    }

    [Fact]
    public void TheDefendingPlayers_AreInTurnOrderAfterTheAttackingPlayer()
    {
        // CR 101.4 (APNAP). Bob attacks: Carol is next, then Alice.
        var combat = LiveAttack.Declare(Bob, Alice, Bear(Bob));
        LiveAttack.Declare(Bob, Carol, Bear(Bob));

        combat.DefendingPlayers.Should().Equal(Carol, Alice);
        combat.AttackedPlayers.Should().Equal(Carol, Alice);
    }

    [Fact]
    public void AnAttackedPlaneswalkerThatLeaves_LeavesItsAttackerAttackingNothing()
    {
        // CR 506.4c — the creature is still an attacking creature, attacking
        // neither a player nor a planeswalker; the defending player for it is
        // unchanged (CR 508.5).
        var attacker = Bear(Alice);
        var walker = Walker(Bob);
        var combat = LiveAttack.Declare(Alice, walker, attacker);

        _game.Services.Zones.MoveCard(walker, ZoneType.Battlefield, ZoneType.Graveyard);

        attacker.IsAttacking().Should().BeTrue();
        combat.DefenderOf(attacker).Should().BeNull();
        combat.DefendingPlayerOf(attacker).Should().BeSameAs(Bob);
    }

    // ------------------------------------------------------------------
    // Blockers, in order, and the blocked set (CR 509.1g, 509.1h)
    // ------------------------------------------------------------------

    [Fact]
    public void BeforeBlockersAreDeclared_AnAttackerIsNeitherBlockedNorUnblocked()
    {
        var attacker = Bear(Alice);
        var combat = LiveAttack.Declare(Alice, Bob, attacker);

        combat.BlockersDeclared.Should().BeFalse();
        attacker.IsBlocked().Should().BeFalse();
        attacker.IsUnblocked().Should().BeFalse("CR 509.1h — it becomes one as blockers are declared");
    }

    [Fact]
    public void DeclaredBlockers_AreOrderedPerAttacker_AndTheOtherAttackersAreUnblocked()
    {
        var blocked = Bear(Alice, "Blocked");
        var free = Bear(Alice, "Free");
        var first = Bear(Bob, "First");
        var second = Bear(Bob, "Second");
        var combat = LiveAttack.Declare(Alice, Bob, blocked, free);

        LiveAttack.Block(first, blocked);
        LiveAttack.Block(second, blocked);

        combat.BlockersDeclared.Should().BeTrue();
        combat.BlockersOf(blocked).Should().Equal(new Permanent[] { first, second }, "in declaration order");
        combat.BlockersOf(free).Should().BeEmpty();
        combat.AttackersBlockedBy(first).Should().Equal(blocked);
        first.IsBlocking().Should().BeTrue();
        first.IsAttacking().Should().BeFalse();
        blocked.IsBlocked().Should().BeTrue();
        blocked.IsUnblocked().Should().BeFalse();
        free.IsUnblocked().Should().BeTrue();
        free.IsBlocked().Should().BeFalse();
        combat.Blocked.Should().Equal(blocked.Ref);
        combat.BlockingCreatures().Should().Equal(new Permanent[] { first, second });
        combat.AttackingOrBlocking().Should().Equal(new Permanent[] { blocked, free, first, second });
    }

    [Fact]
    public void ACreatureBlockingTwoAttackers_IsListedOnce()
    {
        var one = Bear(Alice, "One");
        var two = Bear(Alice, "Two");
        var blocker = Bear(Bob);
        var combat = LiveAttack.Declare(Alice, Bob, one, two);

        LiveAttack.Block(blocker, one, two);

        combat.BlockingCreatures().Should().ContainSingle().Which.Should().BeSameAs(blocker);
        combat.AttackersBlockedBy(blocker).Should().Equal(new Permanent[] { one, two });
        combat.AttackingOrBlocking().Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void ABlockedAttacker_StaysBlocked_WhenItsBlockerLeavesTheBattlefield()
    {
        // CR 509.1h — "it remains a blocked creature even if all the creatures
        // blocking it are removed from combat."
        var attacker = Bear(Alice);
        var blocker = Bear(Bob);
        var combat = LiveAttack.Declare(Alice, Bob, attacker);
        LiveAttack.Block(blocker, attacker);

        _game.Services.Zones.MoveCard(blocker, ZoneType.Battlefield, ZoneType.Graveyard);

        attacker.IsBlocked().Should().BeTrue();
        attacker.IsUnblocked().Should().BeFalse();
        combat.BlockersOf(attacker).Should().BeEmpty("the blocker is gone");
        blocker.IsBlocking().Should().BeFalse();
    }

    [Fact]
    public void ABlockedAttacker_StaysBlocked_WhenItsBlockerIsRemovedFromCombat()
    {
        var attacker = Bear(Alice);
        var blocker = Bear(Bob);
        var combat = LiveAttack.Declare(Alice, Bob, attacker);
        LiveAttack.Block(blocker, attacker);

        blocker.RemoveFromCombat();

        blocker.IsBlocking().Should().BeFalse("CR 506.4");
        attacker.IsBlocked().Should().BeTrue("CR 509.1h");
        combat.BlockersOf(attacker).Should().BeEmpty();
    }

    // ------------------------------------------------------------------
    // Leaving combat (CR 506.4)
    // ------------------------------------------------------------------

    [Fact]
    public void ACreatureThatLeavesTheBattlefield_IsOutOfCombat_WithNoRemovalCall()
    {
        // CR 506.4 — the combat names the object; a permanent that has left
        // the battlefield is not that object (CR 400.7). Nothing told the
        // combat.
        var gone = Bear(Alice, "Gone");
        var stays = Bear(Alice, "Stays");
        var combat = LiveAttack.Declare(Alice, Bob, gone, stays);

        _game.Services.Zones.MoveCard(gone, ZoneType.Battlefield, ZoneType.Hand);

        gone.IsAttacking().Should().BeFalse();
        gone.IsAttackingOrBlocking().Should().BeFalse();
        combat.AttackingCreatures().Should().ContainSingle().Which.Should().BeSameAs(stays,
            "the rest of the combat goes on");
    }

    [Fact]
    public void ACreatureThatLeavesAndReturns_IsANewObject_OutOfCombat()
    {
        // CR 400.7, 506.4 — a flickered attacker is back on the battlefield,
        // but it is not the creature that was declared.
        var attacker = Bear(Alice);
        var blocker = Bear(Bob);
        var combat = LiveAttack.Declare(Alice, Bob, attacker);
        LiveAttack.Block(blocker, attacker);
        var declared = attacker.Ref;

        _game.Services.Zones.MoveCard(attacker, ZoneType.Battlefield, ZoneType.Exile);
        _game.Services.Zones.MoveCard(attacker, ZoneType.Exile, ZoneType.Battlefield);

        attacker.Zone.Should().Be(ZoneType.Battlefield);
        attacker.Ref.Should().NotBe(declared);
        attacker.IsAttacking().Should().BeFalse();
        attacker.IsBlocked().Should().BeFalse();
        combat.AttackingCreatures().Should().BeEmpty();
        combat.AttackersBlockedBy(blocker).Should().BeEmpty("the creature it blocked is gone");
        blocker.IsBlocking().Should().BeTrue("CR 506.4 — the blocker itself has not left combat");
        combat.DefendingPlayerOf(declared).Should().BeSameAs(Bob,
            "CR 508.5 — what the declared creature was attacking is still known");
    }

    [Fact]
    public void RemoveFromCombat_TakesOneCreatureOut_AndLeavesTheRest()
    {
        // CR 506.4, 701.19c.
        var attacker = Bear(Alice, "Attacker");
        var other = Bear(Alice, "Other");
        var blocker = Bear(Bob, "Blocker");
        var combat = LiveAttack.Declare(Alice, Bob, attacker, other);
        LiveAttack.Block(blocker, other);

        attacker.RemoveFromCombat();
        blocker.RemoveFromCombat();

        attacker.IsAttackingOrBlocking().Should().BeFalse("a creature removed from combat is no longer attacking");
        blocker.IsAttackingOrBlocking().Should().BeFalse("a creature removed from combat is no longer blocking");
        attacker.IsUnblocked().Should().BeFalse("CR 506.4 — it stops being an unblocked creature");
        other.IsAttacking().Should().BeTrue("removing one creature must not disturb the rest of the combat");
        combat.AttackingOrBlocking().Should().ContainSingle().Which.Should().BeSameAs(other);
    }

    [Fact]
    public void RemoveFromCombat_OfACreatureNotInIt_ChangesNothing()
    {
        var attacker = Bear(Alice);
        LiveAttack.Declare(Alice, Bob, attacker);

        Bear(Alice, "Never in combat").RemoveFromCombat();
        Bear(Bob, "Nor this one").RemoveFromCombat();

        attacker.IsAttacking().Should().BeTrue();
    }

    [Fact]
    public void RemoveFromCombat_OutsideCombat_DoesNothing()
    {
        var bear = Bear(Alice);

        var act = () => bear.RemoveFromCombat();

        act.Should().NotThrow();
    }

    // ------------------------------------------------------------------
    // Put onto the battlefield attacking or blocking (CR 508.4, 509.4)
    // ------------------------------------------------------------------

    [Fact]
    public void ACreaturePutAttacking_IsAttacking_ButWasNotDeclared()
    {
        var declared = Bear(Alice, "Declared");
        var arrived = Bear(Alice, "Arrived");
        var combat = LiveAttack.Declare(Alice, Bob, declared);

        combat.PutAttacking(arrived, AttackTarget.Player(Carol));

        arrived.IsAttacking().Should().BeTrue();
        combat.AttackOf(arrived)!.Declared.Should().BeFalse("CR 508.4 — it was never declared as an attacker");
        combat.AttackOf(declared)!.Declared.Should().BeTrue();
        combat.DefenderOf(arrived).Should().BeSameAs(Carol);
        combat.AttackingCreatures().Should().Equal(new Permanent[] { declared, arrived });
    }

    [Fact]
    public void ACreaturePutAttackingAfterBlockersWereDeclared_IsUnblocked()
    {
        // CR 508.4 (and 702.49c, ninjutsu).
        var declared = Bear(Alice, "Declared");
        var arrived = Bear(Alice, "Arrived");
        var combat = LiveAttack.Declare(Alice, Bob, declared);
        LiveAttack.NoBlocks(Alice);

        combat.PutAttacking(arrived, AttackTarget.Player(Bob));

        arrived.IsUnblocked().Should().BeTrue();
    }

    [Fact]
    public void ACreaturePutBlocking_MakesItsAttackerBlocked()
    {
        // CR 509.4, 509.1h.
        var attacker = Bear(Alice);
        var arrived = Bear(Bob);
        var combat = LiveAttack.Declare(Alice, Bob, attacker);
        LiveAttack.NoBlocks(Alice);
        attacker.IsUnblocked().Should().BeTrue();

        combat.PutBlocking(arrived, attacker);

        arrived.IsBlocking().Should().BeTrue();
        combat.Blocks.Should().ContainSingle().Which.Declared.Should().BeFalse();
        attacker.IsBlocked().Should().BeTrue();
        attacker.IsUnblocked().Should().BeFalse();
    }

    // ------------------------------------------------------------------
    // A copy of the game is in the same combat
    // ------------------------------------------------------------------

    [Fact]
    public void ACopyOfTheGame_IsInTheSameCombat_WithItsOwnObjects()
    {
        var atBob = Bear(Alice, "At Bob");
        var atWalker = Bear(Alice, "At Walker");
        var blocker = Bear(Bob, "Blocker");
        var walker = Walker(Carol);
        LiveAttack.Declare(Alice, Bob, atBob);
        LiveAttack.Declare(Alice, walker, atWalker);
        LiveAttack.Block(blocker, atBob);

        var copy = GameStateCloner.Clone(_game.Players);
        var combat = copy.Players[0].Game!.Combat;

        combat.Should().NotBeNull().And.NotBeSameAs(_game.Game.Combat);
        var copies = combat!.AttackingCreatures();
        copies.Select(c => c.Ref).Should().Equal(atBob.Ref, atWalker.Ref);
        copies.Should().NotContain(c => ReferenceEquals(c, atBob) || ReferenceEquals(c, atWalker),
            "the copy's attackers are the copy's creatures");
        var copyOfBob = copy.Players.Single(p => p.Id == Bob.Id);
        var copyOfCarol = copy.Players.Single(p => p.Id == Carol.Id);
        combat.AttackingPlayer.Should().BeSameAs(copy.Players.Single(p => p.Id == Alice.Id));
        combat.DefenderOf(copies[0]).Should().BeSameAs(copyOfBob);
        combat.DefenderOf(copies[1]).Should().BeOfType<Planeswalker>()
            .Which.Should().NotBeSameAs(walker, "it attacks the copy's planeswalker, not a player (CR 508.1b)");
        combat.DefendingPlayerOf(copies[1]).Should().BeSameAs(copyOfCarol);
        combat.IsBlocked(copies[0]).Should().BeTrue();
        combat.IsUnblocked(copies[1]).Should().BeTrue();
        combat.BlockersOf(copies[0]).Should().ContainSingle().Which.Ref.Should().Be(blocker.Ref);
    }

    [Fact]
    public void ACopysCombat_IsItsOwn()
    {
        var attacker = Bear(Alice);
        var blocker = Bear(Bob);
        LiveAttack.Declare(Alice, Bob, attacker);

        var copy = GameStateCloner.Clone(_game.Players);
        var copyGame = copy.Players[0].Game!;
        var copyOfBlocker = copy.Players.Single(p => p.Id == Bob.Id).Zones.Battlefield.GetCards()
            .OfType<Permanent>().Single(p => p.Ref == blocker.Ref);
        var copyOfAttacker = copyGame.Combat!.AttackingCreatures().Single();
        copyGame.Combat.DeclareBlockers(new[]
        {
            new Majik.Core.Players.Agents.BlockerDeclaration(copyOfBlocker, copyOfAttacker),
        });
        copyGame.EndCombat();

        attacker.IsAttacking().Should().BeTrue("ending the copy's combat does not end the game's");
        attacker.IsBlocked().Should().BeFalse("a block declared in the copy is not one in the game");
        _game.Game.Combat!.BlockersDeclared.Should().BeFalse();
    }

    [Fact]
    public void ACopyMadeOutsideCombat_HasNoCombat()
    {
        Bear(Alice);

        var copy = GameStateCloner.Clone(_game.Players);

        copy.Players[0].Game!.Combat.Should().BeNull();
    }
}
