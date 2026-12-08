using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// Unit tests for Permanent entity.
/// Tests tapping, untapping, and summoning sickness.
/// </summary>
public class PermanentTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void Constructor_CreatesUntappedPermanent()
    {
        // Act
        var permanent = new Permanent("Forest", "", new[] { CardType.Land });

        // Assert
        permanent.IsTapped.Should().BeFalse();
        permanent.HasSummoningSickness.Should().BeTrue();
    }

    [Fact]
    public void Tap_UntappedPermanent_TapsPermanent()
    {
        // Arrange
        var permanent = new Permanent("Forest", "", new[] { CardType.Land });

        // Act
        permanent.Tap();

        // Assert
        permanent.IsTapped.Should().BeTrue();
    }

    [Fact]
    public void Tap_AlreadyTapped_ThrowsException()
    {
        // Arrange
        var permanent = new Permanent("Forest", "", new[] { CardType.Land });
        permanent.Tap();

        // Act & Assert
        permanent.Invoking(p => p.Tap())
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*already tapped*");
    }

    [Fact]
    public void Untap_TappedPermanent_UntapsPermanent()
    {
        // Arrange
        var permanent = new Permanent("Forest", "", new[] { CardType.Land });
        permanent.Tap();

        // Act
        permanent.Untap();

        // Assert
        permanent.IsTapped.Should().BeFalse();
    }

    [Fact]
    public void Untap_NotTapped_ThrowsException()
    {
        // Arrange
        var permanent = new Permanent("Forest", "", new[] { CardType.Land });

        // Act & Assert
        permanent.Invoking(p => p.Untap())
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*not tapped*");
    }

    [Fact]
    public void HasSummoningSickness_CanBeSet()
    {
        // Arrange
        var permanent = new Permanent("Forest", "", new[] { CardType.Land });

        // Act
        permanent.HasSummoningSickness = false;

        // Assert
        permanent.HasSummoningSickness.Should().BeFalse();
    }

    // -----------------------------------------------------------------------
    // CR 702.49 — Imprint storage
    // -----------------------------------------------------------------------

    [Fact]
    public void Permanent_ImprintedCards_StartsEmpty()
    {
        var artifact = new Permanent("Test Artifact", "{2}", new[] { CardType.Artifact });

        artifact.ImprintedCards.Should().BeEmpty();
    }

    [Fact]
    public void Permanent_AddImprinted_StoresCard()
    {
        var artifact = ArtifactInPlay();
        var bear = _game.Place(_game.Alice, new Creature("Bear", "1G", 2, 2), ZoneType.Exile);

        artifact.AddImprinted(bear);

        artifact.ImprintedCards.Should().ContainSingle()
            .Which.Should().BeSameAs(bear);
    }

    [Fact]
    public void Permanent_AddImprinted_NullCard_Throws()
    {
        var artifact = ArtifactInPlay();

        artifact.Invoking(p => p.AddImprinted(null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Permanent_AddImprinted_MultipleCards_PreservesOrder()
    {
        var artifact = ArtifactInPlay();
        var cardX = _game.Place(_game.Alice, new Card("X", ""), ZoneType.Exile);
        var cardY = _game.Place(_game.Alice, new Card("Y", ""), ZoneType.Exile);

        artifact.AddImprinted(cardX);
        artifact.AddImprinted(cardY);

        artifact.ImprintedCards.Should().HaveCount(2);
        artifact.ImprintedCards[0].Should().BeSameAs(cardX);
        artifact.ImprintedCards[1].Should().BeSameAs(cardY);
    }

    [Fact]
    public void Permanent_ThatLeftAndReturned_HasNothingImprinted()
    {
        // CR 400.7 / 607.2a — the returned permanent is a new object; nothing
        // clears the link.
        var artifact = ArtifactInPlay();
        artifact.AddImprinted(_game.Place(_game.Alice, new Card("X", ""), ZoneType.Exile));
        artifact.AddImprinted(_game.Place(_game.Alice, new Card("Y", ""), ZoneType.Exile));

        _game.Services.Zones.MoveCard(artifact, ZoneType.Battlefield, ZoneType.Hand);
        _game.Services.Zones.MoveCard(artifact, ZoneType.Hand, ZoneType.Battlefield);

        artifact.ImprintedCards.Should().BeEmpty();
    }

    [Fact]
    public void Permanent_ImprintedCardThatLeftExile_IsNoLongerImprinted()
    {
        // CR 607.2a — "cards exiled with this" are cards in the exile zone.
        var artifact = ArtifactInPlay();
        var cardX = _game.Place(_game.Alice, new Card("X", ""), ZoneType.Exile);
        artifact.AddImprinted(cardX);

        _game.Services.Zones.MoveCard(cardX, ZoneType.Exile, ZoneType.Graveyard);
        _game.Services.Zones.MoveCard(cardX, ZoneType.Graveyard, ZoneType.Exile);

        artifact.ImprintedCards.Should().BeEmpty();
    }

    private Permanent ArtifactInPlay() =>
        _game.Place(_game.Alice, new Permanent("Test Artifact", "{2}", new[] { CardType.Artifact }));

    [Fact]
    public void ConsumeRegenerationShield_RemovesPermanentFromCombat()
    {
        // CR 701.19c — consuming a regeneration shield taps the permanent,
        // removes all damage, AND removes it from combat. The game's combat
        // (CombatState) must reflect that removal so an in-combat target gate
        // (Eiganjo, Seat of the Empire's channel) no longer treats a
        // regenerated attacker as a legal target.
        var creature = _game.Place(_game.Alice, new Majik.Core.Cards.Creature("Regenerator", "{1}{G}", 2, 2));
        var other = _game.Place(_game.Alice, new Majik.Core.Cards.Creature("Other", "{1}{G}", 2, 2));
        creature.AddRegenerationShield();

        LiveAttack.Declare(_game.Alice, _game.Bob, creature, other);
        Majik.Core.Combat.CombatStatus.IsAttacking(creature).Should().BeTrue();

        creature.ConsumeRegenerationShield().Should().BeTrue();

        Majik.Core.Combat.CombatStatus.IsAttackingOrBlocking(creature).Should().BeFalse(
            "consuming a regeneration shield removes the permanent from combat (CR 701.19c)");
        Majik.Core.Combat.CombatStatus.IsAttacking(other).Should().BeTrue("the rest of the combat goes on");
    }
}
