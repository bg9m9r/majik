using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for Heart of Kiran (Aether Revolt, {2}, Legendary Artifact —
/// Vehicle 4/4).
///
/// Covers:
///   - Identity (Legendary + Artifact + Creature, Vehicle subtype, 4/4, {2}).
///   - NamedCardFactory dispatches via the [CardName] generator.
///   - Flying + Vigilance keyword markers attached.
///   - Crew, and the loyalty cost paid instead, are proven in real games
///     (CrewInAGameTests).
/// </summary>
public class HeartOfKiranTests
{
    private readonly Player _alice = new("Alice", 20);

    [Fact]
    public void HeartOfKiran_Identity()
    {
        var c = HeartOfKiranFactory.Create(_alice);

        c.Name.Should().Be("Heart of Kiran");
        c.HasType(CardType.Artifact).Should().BeTrue();
        c.HasType(CardType.Creature).Should().BeTrue(
            "the v1 vehicle shell is a creature (bg9m9r/majik#4056)");
        c.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        c.HasSubtype(CardSubtype.Vehicle).Should().BeTrue();
        c.BasePower.Should().Be(4);
        c.BaseToughness.Should().Be(4);
        c.ManaCost.Should().Be("{2}");
    }

    [Fact]
    public void HeartOfKiran_DispatchesViaNamedCardFactory()
    {
        var c = NamedCardFactory.Create("Heart of Kiran", _alice);

        c.Should().BeOfType<Creature>();
        c.Name.Should().Be("Heart of Kiran");
        c.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        c.HasSubtype(CardSubtype.Vehicle).Should().BeTrue();
    }

    [Fact]
    public void HeartOfKiran_HasFlyingAndVigilance()
    {
        var c = HeartOfKiranFactory.Create(_alice);
        var keywords = c.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword).ToList();

        keywords.Should().Contain("Flying", "CR 702.9 — Flying marker attached");
        keywords.Should().Contain("Vigilance", "CR 702.20 — Vigilance marker attached");
    }
}
