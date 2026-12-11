using Majik.TestSupport;
using FluentAssertions;
using Majik.Core.CardData.Sagas;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4618 — a lore counter goes through the counter funnel, so a chapter
/// triggers for each counter actually put (CR 714.2b): none when something
/// stops it (CR 614.17), both when two are put at once.
/// </summary>
public sealed class SagaLoreCounterFunnelTests
{
    [Theory]
    [InlineData(0, new int[0])]
    [InlineData(1, new[] { 1 })]
    [InlineData(2, new[] { 1, 2 })]
    public void ChaptersTriggerForTheLoreCountersActuallyPut(int put, int[] chapters)
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var bus = game.Services.Replacements;
        var source = game.Place(alice, new Enchantment("Saga", "1W"));
        bus.Register<CounterAddIntent>(new LambdaReplacement<CounterAddIntent>(
            (_, _) => true, (i, _) => i with { Amount = put }));
        var fired = new List<int>();
        var saga = source.AddSagaChapters(3, fired.Add);

        var after = saga.PutLoreAndResolve();

        fired.Should().BeEquivalentTo(chapters);
        after.Should().Be(put);
        source.Counters.Count(CounterType.Lore).Should().Be(put);
    }
}
