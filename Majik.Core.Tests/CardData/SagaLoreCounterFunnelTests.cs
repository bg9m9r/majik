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
        var alice = new Player("Alice", 20);
        var bus = new ReplacementBus();
        alice.AttachReplacementBus(bus);
        var source = new Enchantment("Saga", "1W");
        source.SetOwner(alice);
        source.SetController(alice);
        source.SetZone(ZoneType.Battlefield);
        bus.Register<CounterAddIntent>(new LambdaReplacement<CounterAddIntent>(
            (_, _) => true, (i, _) => i with { Amount = put }));
        var fired = new List<int>();
        var saga = new SagaState(source, finalChapter: 3, onChapter: fired.Add);

        var after = saga.AdvanceAndChapter();

        fired.Should().Equal(chapters);
        after.Should().Be(put);
        source.Counters.Count(CounterType.Loyalty).Should().Be(put);
    }
}
