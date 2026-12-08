using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="GlorybringerFactory"/> (Amonkhet, {3}{R}{R}).
///
/// Creature — Dragon 4/4. Oracle text (verified against Scryfall):
///   "Flying, haste
///    You may exert this creature as it attacks. When you do, it deals 4
///    damage to target non-Dragon creature an opponent controls. (An
///    exerted creature won't untap during your next untap step.)"
///
/// Covers:
///   - Identity / shape / NamedCardFactory dispatch.
///   - Flying + Haste keyword markers (CR 702.9 / 702.10).
/// The exert line is proved in real games
/// (<c>Majik.Core.Api.Tests/Families</c>).
/// </summary>
[Trait("Color", "R")]
public class GlorybringerFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    // -------------------------------------------------------------------------
    // Identity
    // -------------------------------------------------------------------------

    [Fact]
    public void Create_ShipsDragonShape()
    {
        var dragon = GlorybringerFactory.Create(_alice);

        dragon.Should().BeOfType<Creature>();
        dragon.Name.Should().Be("Glorybringer");
        dragon.Power.Should().Be(4);
        dragon.Toughness.Should().Be(4);
        dragon.ManaCost.Should().Be("{3}{R}{R}");
        dragon.ManaCostValue.TotalValue.Should().Be(5);
        dragon.HasSubtype(CardSubtype.Dragon).Should().BeTrue();
        dragon.Owner.Should().BeSameAs(_alice);
        dragon.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void Create_AttachesFlying_Haste()
    {
        var dragon = GlorybringerFactory.Create(_alice);

        var keywords = dragon.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword)
            .ToList();
        keywords.Should().Contain("Flying");
        keywords.Should().Contain("Haste");
    }
}
