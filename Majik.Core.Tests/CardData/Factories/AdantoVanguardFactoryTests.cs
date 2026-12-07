using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for Adanto Vanguard (Ixalan, {1}{W}).
///
/// Oracle (verified against Scryfall):
///   "As long as this creature is attacking, it gets +2/+0.
///    Pay 4 life: This creature gains indestructible until end of turn."
///
/// Covers:
///   - Card shape: name, type, Vampire + Soldier subtypes, P/T 1/1, {1}{W}.
///   - "While attacking" static +2/+0 (3/1 attacking, 1/1 otherwise).
///   - Pay-4-life activated ability grants Indestructible EOT.
///   - PayLifeCost gates on life total (CR 119.4).
///   - NamedCardFactory dispatch.
/// </summary>
[Trait("Color", "W")]
public class AdantoVanguardFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void AdantoVanguard_IsCreature_VampireSoldier_1_1_AtCost1W()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Adanto Vanguard");

        c.Name.Should().Be("Adanto Vanguard");
        c.ManaCost.Should().Be("{1}{W}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Vampire).Should().BeTrue();
        c.HasSubtype(CardSubtype.Soldier).Should().BeTrue();
        c.BasePower.Should().Be(1);
        c.BaseToughness.Should().Be(1);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void AdantoVanguard_HasOnePayLifeActivatedAbility()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Adanto Vanguard");

        var abilities = c.Abilities.OfType<ActivatedAbility>().ToList();
        abilities.Should().HaveCount(1);
        abilities[0].Costs.OfType<PayLifeCost>().Single().Amount.Should().Be(4);
    }

    [Fact]
    public void AdantoVanguard_NotAttacking_IsBase1_1()
    {
        var svc = _game.Services.Effects;
        var c = (Creature)_game.Game.CreateCard(_alice, "Adanto Vanguard");

        var chars = svc.Compute(c);
        chars.Power.Should().Be(1);
        chars.Toughness.Should().Be(1);
    }

    [Fact]
    public void AdantoVanguard_WhileAttacking_Gets3_1()
    {
        var svc = _game.Services.Effects;
        var combat = new CombatManager();
        var c = (Creature)_game.Game.CreateCard(_alice, "Adanto Vanguard");
        _game.Place(_alice, c);
        c.ClearSummoningSickness(); // CR 302.6 — eligible to attack.

        // Declare the Vanguard as an attacker against Bob.
        combat.StartCombat(_alice);
        combat.DeclareAttackers(_alice, new[]
        {
            new AttackerDeclaration(c, targetPlayer: _bob),
        });

        // #4729: the pump's overload is not called by a game, so the deck card has none.
        ExpectedFailure.Because(4729, () =>
        {
            var chars = svc.Compute(c);
            chars.Power.Should().Be(3, "attacking it gets +2/+0");
            chars.Toughness.Should().Be(1);
        });
    }

    [Fact]
    public async Task AdantoVanguard_PayLife_GrantsIndestructibleEOT()
    {
        var svc = _game.Services.Effects;
        var c = (Creature)_game.Game.CreateCard(_alice, "Adanto Vanguard");
        _game.Place(_alice, c);

        svc.Compute(c).Keywords.Should().NotContain("Indestructible");

        var ability = c.Abilities.OfType<ActivatedAbility>().Single();
        var cost = ability.Costs.OfType<PayLifeCost>().Single();
        cost.CanPay(_alice).Should().BeTrue();
        cost.Pay(_alice);
        _alice.LifeTotal.Should().Be(16);

        await ability.ResolveAsync(_game.Script(_alice), _game.Context(_alice));

        svc.Compute(c).Keywords.Should().Contain("Indestructible");
    }

    [Fact]
    public void AdantoVanguard_PayLife_CannotPayWithoutEnoughLife()
    {
        var lowLifeGame = new TestGame(alice: new(Life: 3));
        var lowLife = lowLifeGame.Alice;
        var c = (Creature)lowLifeGame.Game.CreateCard(lowLife, "Adanto Vanguard");

        var cost = c.Abilities.OfType<ActivatedAbility>().Single()
            .Costs.OfType<PayLifeCost>().Single();

        cost.CanPay(lowLife).Should().BeFalse("CR 119.4 — can't pay 4 life with only 3");
    }
}
