using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for Usher of the Fallen (Kaldheim, {W}, 2/1 Spirit Warrior) — the
/// Boast-keyword (CR 702.135) cluster card this deferral unblocks. Verifies the
/// printed shape, the Boast activated ability and the white Human Warrior token.
/// The "attacked this turn / only once each turn" gate and Birgi's "boast twice"
/// are proved in games (OnceEachTurnCardsInAGameTests).
/// </summary>
public class UsherOfTheFallenFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Creature Usher()
    {
        var u = UsherOfTheFallenFactory.Create(_alice);
        _game.Place(_alice, u);
        return u;
    }

    private ActivatedAbility BoastOf(Creature u) =>
        u.Abilities.OfType<ActivatedAbility>().Single();

    [Fact]
    public void Usher_HasPrintedShape_SpiritWarrior_2_1_W()
    {
        var u = UsherOfTheFallenFactory.Create(_alice);

        u.Name.Should().Be("Usher of the Fallen");
        u.Power.Should().Be(2);
        u.Toughness.Should().Be(1);
        u.HasSubtype(CardSubtype.Spirit).Should().BeTrue();
        u.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
        u.ManaCost.Should().Be("{W}");
    }

    [Fact]
    public void Usher_CarriesBoastKeyword_AndActivatedAbilityWithCost()
    {
        var u = UsherOfTheFallenFactory.Create(_alice);

        u.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword)
            .Should().Contain("Boast");
        BoastOf(u).Costs.Should().ContainSingle().Which.Should().BeOfType<ManaCostCost>();
    }

    [Fact]
    public void Boast_CreatesWhiteHumanWarriorToken()
    {
        var token = UsherOfTheFallenFactory.CreateHumanWarriorToken(_alice);

        token.Name.Should().Be("Human Warrior");
        token.Power.Should().Be(1);
        token.Toughness.Should().Be(1);
        token.HasSubtype(CardSubtype.Human).Should().BeTrue();
        token.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
        Majik.Core.Cards.CardColors.GetColors(token).Should().Contain(ManaColor.White);
    }

    [Fact]
    public void Boast_EffectMintsTokenOntoBattlefield()
    {
        var u = Usher();
        var boast = BoastOf(u);

        var before = _alice.Zones.Battlefield.GetCards().Count();
        foreach (var eff in boast.Effects) eff.Execute();
        var after = _alice.Zones.Battlefield.GetCards().Count();

        after.Should().Be(before + 1);
        _alice.Zones.Battlefield.GetCards().OfType<Creature>()
            .Should().Contain(c => c.Name == "Human Warrior");
    }
}
