using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>CR 122.1b — a keyword counter gives its keyword, in layer 6 in
/// timestamp order (CR 613.1f, 613.7c).</summary>
public sealed class KeywordCounterTests
{
    [Fact]
    public void AKeywordCounter_GivesItsKeyword_WhileItIsThere()
    {
        using var game = new TestGame();
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        CombatAbilities.HasFlying(bears).Should().BeFalse();

        bears.Counters.Add(new CounterType("Flying"));
        CombatAbilities.HasFlying(bears).Should().BeTrue();
        bears.HasEffectiveKeyword("flying").Should().BeTrue();

        bears.Counters.Remove(new CounterType("Flying"));
        CombatAbilities.HasFlying(bears).Should().BeFalse();
    }

    [Fact]
    public void LosingAllAbilities_TakesAnEarlierCountersKeyword_NotALaterOnes()
    {
        using var game = new TestGame();
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        bears.Counters.Add(new CounterType("Flying"));
        // CR 613.7a — a static ability's effect has its source's timestamp.
        var source = (Creature)game.Place(game.Alice, "Memnite");
        game.Services.Effects.Register(new LoseAllAbilitiesEffect(source, [bears], c => ReferenceEquals(c, bears)));
        bears.Counters.Add(new CounterType("Trample"));

        CombatAbilities.HasFlying(bears).Should().BeFalse("its counter is older than the effect");
        CombatAbilities.HasTrample(bears).Should().BeTrue("its counter is newer than the effect");
        bears.HasEffectiveKeyword("Trample").Should().BeTrue();
        bears.HasEffectiveKeyword("Flying").Should().BeFalse();
    }
}
