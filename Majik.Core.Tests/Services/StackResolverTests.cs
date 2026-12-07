using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Stack;
using Majik.Core.Zones;
using Moq;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Services;

/// <summary>
/// Unit tests for StackResolver service.
/// Tests stack resolution, zone movement, and event publishing.
/// </summary>
public class StackResolverTests
{
    private readonly TestGame _game = new();
    private readonly Mock<IEventBus> _eventBusMock = new();
    private StackResolver _resolver => _game.Services.Resolver;

    public StackResolverTests()
    {
        // The game's own events, mirrored to the mock the tests verify.
        _game.Services.EventBus.Subscribe<StackObjectResolvedEvent>(_eventBusMock.Object.Publish);
    }

    [Fact]
    public void ResolveTop_EmptyStack_ReturnsNull()
    {
        // Arrange
        var stack = _game.Services.Stack;

        // Act
        var result = _resolver.ResolveTop(stack);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void ResolveTop_SpellOnStack_ResolvesAndMovesToGraveyard()
    {
        // Arrange
        var stack = _game.Services.Stack;
        var player = _game.Alice;
        var card = new Instant("Lightning Bolt", "R");
        var spell = _game.PushSpell(player, card);

        // Act
        var result = _resolver.ResolveTop(stack);

        // Assert
        result.Should().Be(spell);
        card.Zone.Should().Be(ZoneType.Graveyard);
        stack.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void ResolveTop_CreatureSpell_MovesToBattlefield()
    {
        // Arrange
        var stack = _game.Services.Stack;
        var player = _game.Alice;
        var card = new Creature("Grizzly Bears", "1G", 2, 2);
        var spell = _game.PushSpell(player, card);

        // Act
        _resolver.ResolveTop(stack);

        // Assert
        card.Zone.Should().Be(ZoneType.Battlefield);
        card.Controller.Should().Be(player);
    }

    [Fact]
    public void ResolveTop_PublishesResolvedEvent()
    {
        // Arrange
        var stack = _game.Services.Stack;
        var player = _game.Alice;
        var card = new Instant("Lightning Bolt", "R");
        var spell = _game.PushSpell(player, card);

        // Act
        _resolver.ResolveTop(stack);

        // Assert
        _eventBusMock.Verify(x => x.Publish(It.IsAny<StackObjectResolvedEvent>()), Times.Once);
    }

    [Fact]
    public void ResolveTop_NullStack_ThrowsException()
    {
        // Act & Assert
        _resolver.Invoking(r => r.ResolveTop(null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void CanResolve_EmptyStack_ReturnsFalse()
    {
        // Arrange
        var stack = _game.Services.Stack;

        // Act
        var result = _resolver.CanResolve(stack);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void CanResolve_NonEmptyStack_ReturnsTrue()
    {
        // Arrange
        var stack = _game.Services.Stack;
        var player = _game.Alice;
        var card = new Instant("Lightning Bolt", "R");
        var spell = _game.PushSpell(player, card);

        // Act
        var result = _resolver.CanResolve(stack);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void CanResolve_NullStack_ReturnsFalse()
    {
        // Act
        var result = _resolver.CanResolve(null!);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void ResolveAll_ResolvesAllObjects()
    {
        // Arrange
        var stack = _game.Services.Stack;
        var player = _game.Alice;
        var card1 = new Instant("Lightning Bolt", "R");
        var card2 = new Instant("Fireball", "2RR");
        _game.PushSpell(player, card1);
        _game.PushSpell(player, card2);

        // Act
        _resolver.ResolveAll(stack);

        // Assert
        stack.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void ResolveAll_NullStack_ThrowsException()
    {
        // Act & Assert
        _resolver.Invoking(r => r.ResolveAll(null!))
            .Should().Throw<ArgumentNullException>();
    }
}
