using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Moq;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// Unit tests for CombatManager service.
/// Tests combat flow, damage assignment, and event publishing.
/// </summary>
public class CombatManagerTests
{
    private readonly Mock<IEventBus> _eventBusMock;
    private readonly StateBasedActions _stateBasedActions;
    private readonly ZoneService _zoneService;
    private readonly CombatManager _combatManager;

    public CombatManagerTests()
    {
        _eventBusMock = new Mock<IEventBus>();
        _stateBasedActions = new StateBasedActions(_eventBusMock.Object);
        _zoneService = new ZoneService(_eventBusMock.Object);
        _combatManager = new CombatManager(_eventBusMock.Object, _stateBasedActions, _zoneService);
    }

    [Fact]
    public void StartCombat_ValidPlayer_StartsCombat()
    {
        // Arrange
        var player = new Player("Alice", 20);

        // Act
        _combatManager.StartCombat(player);

        // Assert
        _combatManager.IsInCombat.Should().BeFalse(); // No attackers declared yet
        _eventBusMock.Verify(x => x.Publish(It.IsAny<CombatStartedEvent>()), Times.Once);
    }

    [Fact]
    public void StartCombat_NullPlayer_ThrowsException()
    {
        // Act & Assert
        _combatManager.Invoking(c => c.StartCombat(null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void StartCombat_AlreadyInCombat_ThrowsException()
    {
        // Arrange
        var player = new Player("Alice", 20);
        var targetPlayer = new Player("Bob", 20);
        var creature = new Creature("Grizzly Bears", "1G", 2, 2) { Controller = player };
        creature.SetZone(ZoneType.Battlefield);
        creature.HasSummoningSickness = false;
        _combatManager.StartCombat(player);
        _combatManager.DeclareAttackers(player, new[]
        {
            new AttackerDeclaration(creature, targetPlayer)
        });

        // Act & Assert
        _combatManager.Invoking(c => c.StartCombat(player))
            .Should().Throw<InvalidGameStateException>();
    }

    [Fact]
    public void DeclareAttackers_ValidAttackers_CreatesCombat()
    {
        // Arrange
        var activePlayer = new Player("Alice", 20);
        var targetPlayer = new Player("Bob", 20);
        var creature = new Creature("Grizzly Bears", "1G", 2, 2) { Controller = activePlayer };
        creature.SetZone(ZoneType.Battlefield);
        creature.HasSummoningSickness = false;
        _combatManager.StartCombat(activePlayer);

        // Act
        _combatManager.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(creature, targetPlayer)
        });

        // Assert
        _combatManager.IsInCombat.Should().BeTrue();
        _combatManager.CurrentCombat.Should().NotBeNull();
        _combatManager.CurrentCombat!.Attackers.Should().HaveCount(1);
        creature.IsTapped.Should().BeTrue(); // Attacker should be tapped
        _eventBusMock.Verify(x => x.Publish(It.IsAny<AttackersDeclaredEvent>()), Times.Once);
    }

    [Fact]
    public void DeclareAttackers_InvalidAttacker_ThrowsException()
    {
        // Arrange
        var activePlayer = new Player("Alice", 20);
        var targetPlayer = new Player("Bob", 20);
        var creature = new Creature("Grizzly Bears", "1G", 2, 2) { Controller = activePlayer };
        creature.SetZone(ZoneType.Hand); // Not on battlefield
        _combatManager.StartCombat(activePlayer);

        // Act & Assert
        _combatManager.Invoking(c => c.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(creature, targetPlayer)
        })).Should().Throw<InvalidPlayerActionException>();
    }

    [Fact]
    public void DeclareBlockers_ValidBlockers_AddsBlockers()
    {
        // Arrange
        var activePlayer = new Player("Alice", 20);
        var defendingPlayer = new Player("Bob", 20);
        var attackerCreature = new Creature("Grizzly Bears", "1G", 2, 2) { Controller = activePlayer };
        var blockerCreature = new Creature("Lightning Bolt", "R", 1, 1) { Controller = defendingPlayer };
        attackerCreature.SetZone(ZoneType.Battlefield);
        blockerCreature.SetZone(ZoneType.Battlefield);
        attackerCreature.HasSummoningSickness = false;
        _combatManager.StartCombat(activePlayer);
        _combatManager.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(attackerCreature, defendingPlayer)
        });
        var attacker = _combatManager.CurrentCombat!.Attackers[0];

        // Act
        _combatManager.DeclareBlockers(defendingPlayer, new[]
        {
            new BlockerDeclaration(blockerCreature, attacker)
        });

        // Assert
        attacker.Blockers.Should().HaveCount(1);
        _eventBusMock.Verify(x => x.Publish(It.IsAny<BlockersDeclaredEvent>()), Times.Once);
    }

    [Fact]
    public void DeclareBlockers_NoCombat_ThrowsException()
    {
        // Arrange
        var defendingPlayer = new Player("Bob", 20);
        var blockerCreature = new Creature("Lightning Bolt", "R", 1, 1) { Controller = defendingPlayer };
        var attacker = new Attacker(new Creature("Grizzly Bears", "1G", 2, 2), defendingPlayer);

        // Act & Assert
        _combatManager.Invoking(c => c.DeclareBlockers(defendingPlayer, new[]
        {
            new BlockerDeclaration(blockerCreature, attacker)
        })).Should().Throw<InvalidGameStateException>();
    }

    [Fact]
    public void AssignCombatDamage_UnblockedAttacker_DealsDamageToPlayer()
    {
        // Arrange
        var activePlayer = new Player("Alice", 20);
        var targetPlayer = new Player("Bob", 20);
        var creature = new Creature("Grizzly Bears", "1G", 2, 2) { Controller = activePlayer };
        creature.SetZone(ZoneType.Battlefield);
        creature.HasSummoningSickness = false;
        _combatManager.StartCombat(activePlayer);
        _combatManager.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(creature, targetPlayer)
        });
        _combatManager.DeclareBlockers(targetPlayer, Array.Empty<BlockerDeclaration>());

        // Act
        _combatManager.AssignCombatDamage();

        // Assert
        targetPlayer.LifeTotal.Should().Be(18); // 20 - 2 = 18
        _eventBusMock.Verify(x => x.Publish(It.Is<CombatDamageDealtEvent>(e => 
            e.Source == creature && e.TargetPlayer == targetPlayer && e.Amount == 2)), Times.Once);
    }

    [Fact]
    public void AssignCombatDamage_BlockedAttacker_DealsDamageToBlocker()
    {
        // Arrange
        var activePlayer = new Player("Alice", 20);
        var defendingPlayer = new Player("Bob", 20);
        var attackerCreature = new Creature("Grizzly Bears", "1G", 2, 2) { Controller = activePlayer };
        var blockerCreature = new Creature("Lightning Bolt", "R", 1, 1) { Controller = defendingPlayer };
        attackerCreature.SetZone(ZoneType.Battlefield);
        blockerCreature.SetZone(ZoneType.Battlefield);
        attackerCreature.HasSummoningSickness = false;
        _combatManager.StartCombat(activePlayer);
        _combatManager.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(attackerCreature, defendingPlayer)
        });
        var attacker = _combatManager.CurrentCombat!.Attackers[0];
        _combatManager.DeclareBlockers(defendingPlayer, new[]
        {
            new BlockerDeclaration(blockerCreature, attacker)
        });

        // Act
        _combatManager.AssignCombatDamage();

        // Assert
        blockerCreature.AsItLeft()!.MarkedDamage.Should().Be(2); // Takes 2 damage from attacker, and dies of it
        attackerCreature.Damage.Should().Be(1); // Takes 1 damage from blocker
        _eventBusMock.Verify(x => x.Publish(It.Is<CombatDamageDealtEvent>(e => 
            e.Source == attackerCreature && e.Target == blockerCreature)), Times.Once);
        _eventBusMock.Verify(x => x.Publish(It.Is<CombatDamageDealtEvent>(e => 
            e.Source == blockerCreature && e.Target == attackerCreature)), Times.Once);
    }

    [Fact]
    public void AssignCombatDamage_NoCombat_ThrowsException()
    {
        // Act & Assert
        _combatManager.Invoking(c => c.AssignCombatDamage())
            .Should().Throw<InvalidGameStateException>();
    }

    [Fact]
    public void EndCombat_EndsCombat()
    {
        // Arrange
        var activePlayer = new Player("Alice", 20);
        var targetPlayer = new Player("Bob", 20);
        var creature = new Creature("Grizzly Bears", "1G", 2, 2) { Controller = activePlayer };
        creature.SetZone(ZoneType.Battlefield);
        creature.HasSummoningSickness = false;
        _combatManager.StartCombat(activePlayer);
        _combatManager.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(creature, targetPlayer)
        });

        // Act
        _combatManager.EndCombat();

        // Assert
        _combatManager.IsInCombat.Should().BeFalse();
        _combatManager.CurrentCombat.Should().BeNull();
        _eventBusMock.Verify(x => x.Publish(It.IsAny<CombatEndedEvent>()), Times.Once);
    }

    [Fact]
    public void EndCombat_NoCombat_DoesNothing()
    {
        // Act
        _combatManager.EndCombat();

        // Assert
        _combatManager.IsInCombat.Should().BeFalse();
        _combatManager.CurrentCombat.Should().BeNull();
    }

    [Fact]
    public void AssignCombatDamage_LethalDamage_KillsCreature()
    {
        // Arrange
        var activePlayer = new Player("Alice", 20);
        var defendingPlayer = new Player("Bob", 20);
        var attackerCreature = new Creature("Grizzly Bears", "1G", 2, 2) { Controller = activePlayer };
        var blockerCreature = new Creature("Lightning Bolt", "R", 1, 1) { Controller = defendingPlayer };
        attackerCreature.SetZone(ZoneType.Battlefield);
        blockerCreature.SetZone(ZoneType.Battlefield);
        attackerCreature.HasSummoningSickness = false;
        _combatManager.StartCombat(activePlayer);
        _combatManager.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(attackerCreature, defendingPlayer)
        });
        var attacker = _combatManager.CurrentCombat!.Attackers[0];
        _combatManager.DeclareBlockers(defendingPlayer, new[]
        {
            new BlockerDeclaration(blockerCreature, attacker)
        });

        // Act
        _combatManager.AssignCombatDamage();

        // Assert
        blockerCreature.Zone.Should().Be(ZoneType.Graveyard); // 1 toughness, 2 damage
        blockerCreature.AsItLeft()!.MarkedDamage.Should().Be(2);
        _eventBusMock.Verify(x => x.Publish(It.IsAny<StateBasedActionExecutedEvent>()), Times.AtLeastOnce);
    }

    // -----------------------------------------------------------------------
    // AddBlockingToken (CR 509.1 — create a token blocking a specific attacker)
    // -----------------------------------------------------------------------

    [Fact]
    public void AddBlockingToken_SplicesTokenAsBlockerOfChosenAttacker()
    {
        var activePlayer = new Player("Alice", 20);
        var defendingPlayer = new Player("Bob", 20);
        var attackerCreature = new Creature("Ogre", "2R", 3, 3) { Controller = activePlayer };
        attackerCreature.SetZone(ZoneType.Battlefield);
        attackerCreature.HasSummoningSickness = false;
        _combatManager.StartCombat(activePlayer);
        _combatManager.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(attackerCreature, defendingPlayer)
        });

        var token = new Creature("Cat Soldier", "", 1, 1)
        { Owner = defendingPlayer, Controller = defendingPlayer, IsToken = true };
        token.SetZone(ZoneType.Battlefield);

        var blocker = _combatManager.AddBlockingToken(token, attackerCreature);

        blocker.Should().NotBeNull("a token can be created blocking the attacker");
        var attacker = _combatManager.CurrentCombat!.Attackers
            .Single(a => ReferenceEquals(a.Creature, attackerCreature));
        attacker.Blockers.Select(b => b.Creature).Should().Contain(token,
            "the token is now blocking the chosen attacker");
        token.IsTapped.Should().BeFalse("blocking does not tap (CR 509.1)");
    }

    [Fact]
    public void AddBlockingToken_NoCombat_ReturnsNull()
    {
        var defendingPlayer = new Player("Bob", 20);
        var attacker = new Creature("Ogre", "2R", 3, 3) { Controller = new Player("Alice", 20) };
        var token = new Creature("Cat Soldier", "", 1, 1) { Controller = defendingPlayer };

        // No StartCombat / DeclareAttackers — nothing to splice into.
        _combatManager.AddBlockingToken(token, attacker).Should().BeNull();
    }

    [Fact]
    public void AddBlockingToken_AttackerNotInCombat_ReturnsNull()
    {
        var activePlayer = new Player("Alice", 20);
        var defendingPlayer = new Player("Bob", 20);
        var realAttacker = new Creature("Ogre", "2R", 3, 3) { Controller = activePlayer };
        realAttacker.SetZone(ZoneType.Battlefield);
        realAttacker.HasSummoningSickness = false;
        _combatManager.StartCombat(activePlayer);
        _combatManager.DeclareAttackers(activePlayer, new[]
        {
            new AttackerDeclaration(realAttacker, defendingPlayer)
        });

        // A creature that is NOT attacking can't be blocked.
        var notAttacking = new Creature("Bear", "1G", 2, 2) { Controller = activePlayer };
        var token = new Creature("Cat Soldier", "", 1, 1) { Controller = defendingPlayer };

        _combatManager.AddBlockingToken(token, notAttacking).Should().BeNull();
    }
}
