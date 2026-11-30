using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4118 — a spell's mana value on the stack counts each X as its announced
/// value (CR 202.3e): Walking Ballista ({X}{X}) cast with X = 1 has mana
/// value 2, with X = 2 mana value 4. Every card that reads a spell's mana
/// value reads it through one helper; before, each added X once. Real games:
/// Alice casts Walking Ballista; Bob has a card that reads its mana value.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SpellManaValueWithXInAGameTests
{
    /// <summary>Chalice of the Void with two charge counters counters a
    /// Walking Ballista cast with X = 1 (mana value 2), not one cast with
    /// X = 2 (mana value 4).</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task ChaliceOfTheVoid_OnTwo_CountersBallistaWithXOne(int x, bool countered)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Walking Ballista" }, Battlefield: Enumerable.Repeat("Wastes", 2 * x).ToArray()),
            new Seat(Battlefield: new[] { "Chalice of the Void" }));
        var ballista = t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        ((Permanent)t.In(t.Bob, ZoneType.Battlefield, "Chalice of the Void")).Counters.Add(CounterType.Charge, 2);
        t.XAnswer = x;

        await t.RunAsync(t.InMain(() => ballista.Zone == ZoneType.Hand ? LiveTable.Cast(ballista, x) : null), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        ballista.Zone.Should().Be(countered ? ZoneType.Graveyard : ZoneType.Battlefield,
            $"Walking Ballista with X = {x} has mana value {2 * x} on the stack (CR 202.3e); Chalice is on 2");
    }

    /// <summary>Spell Snare ("counter target spell with mana value 2") can
    /// target a Walking Ballista cast with X = 1, and Disdainful Stroke
    /// ("mana value 4 or greater") one cast with X = 2.</summary>
    [Theory]
    [InlineData("Spell Snare", new[] { "Island" }, 1)]
    [InlineData("Disdainful Stroke", new[] { "Island", "Island" }, 2)]
    public async Task ACounterspellReadingManaValue_CountersBallista(string counterName, string[] lands, int x)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Walking Ballista" }, Battlefield: Enumerable.Repeat("Wastes", 2 * x).ToArray()),
            new Seat(Hand: new[] { counterName }, Battlefield: lands));
        var ballista = t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        var counter = t.In(t.Bob, ZoneType.Hand, counterName);
        t.XAnswer = x;
        t.PreferTargets.Add(ballista.InstanceId);

        GameCommand? Bob(PromptDto p) =>
            counter.Zone == ZoneType.Hand && ballista.Zone == ZoneType.Stack && t.StackCount == 1 ? LiveTable.Cast(counter) : null;

        await t.RunAsync(t.InMain(() => ballista.Zone == ZoneType.Hand ? LiveTable.Cast(ballista, x) : null), Bob, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        counter.Zone.Should().Be(ZoneType.Graveyard, $"{counterName} can target Walking Ballista with X = {x}: mana value {2 * x} (CR 202.3e)");
        ballista.Zone.Should().Be(ZoneType.Graveyard, $"{counterName} countered it");
    }
}
