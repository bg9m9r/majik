using System.Linq;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="CombatCelebrantFactory"/>.
///
/// Combat Celebrant — {2}{R} Creature — Human Warrior 4/1:
///   "If this creature hasn't been exerted this turn, you may exert it as it
///    attacks. When you do, untap all other creatures you control and after
///    this phase, there is an additional combat phase. (An exerted creature
///    won't untap during your next untap step.)"
/// </summary>
[Trait("Color", "R")]
public class CombatCelebrantFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void CombatCelebrant_IsRedHumanWarrior_4_1()
    {
        var card = CombatCelebrantFactory.Create(_alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Combat Celebrant");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasSubtype(CardSubtype.Human).Should().BeTrue();
        card.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
        card.BasePower.Should().Be(4);
        card.BaseToughness.Should().Be(1);
        card.ManaCostValue.TotalValue.Should().Be(3, "{2}{R} is mana value 3");
        CardColors.GetColors(card).Should().Contain(ManaColor.Red);
    }

    [Fact]
    public void DispatchesThroughNamedFactory()
    {
        var card = NamedCardFactory.Create("Combat Celebrant", _alice);
        card.Should().NotBeNull();
        card!.Name.Should().Be("Combat Celebrant");
    }
}
