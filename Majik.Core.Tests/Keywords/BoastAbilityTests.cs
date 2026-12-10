using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Keywords;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Keywords;

/// <summary>
/// CR 702.142a — "Boast — [cost]: [effect]" is "[cost]: [effect]. Activate only
/// if this creature attacked this turn and only once each turn." The shape of
/// what <see cref="BoastAbility.Build"/> returns; the two limits are proved in
/// games (OnceEachTurnCardsInAGameTests).
/// </summary>
public class BoastAbilityTests
{
    [Fact]
    public void Build_ReturnsActivatedAbility_WithProvidedCost_AndStampsKeyword()
    {
        using var game = new TestGame();
        var berserker = new Creature("Boast Berserker", "{B}", 1, 2)
        {
            Owner = game.Alice,
            Controller = game.Alice,
        };
        game.Place(game.Alice, berserker);

        var ability = BoastAbility.Build(berserker, "{1}", new IEffect[] { new Effect("noop", () => { }) });

        ability.Costs.Should().ContainSingle().Which.Should().BeOfType<ManaCostCost>();
        ability.OnceEachTurn.Should().BeTrue();
        berserker.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword).Should().Contain("Boast");
    }
}
