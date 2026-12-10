using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Services;

/// <summary>
/// #4425 review — CR 614.12 / 122.6: a permanent's entry counters are checked
/// against the counter-placement replacements as it would exist on the
/// battlefield, before it is there. A replacement from the entering permanent
/// itself (Winding Constrictor, Conclave Mentor: "a creature you control")
/// does not yet apply. The synchronous move path must agree with the async one.
/// </summary>
public class EntryCountersSyncPathTests
{
    [Fact]
    public void SyncMove_EnteringWindingConstrictor_DoesNotBumpItsOwnEntryCounters()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bus = game.Services.Replacements;
        var constrictor = game.Place(alice, "Winding Constrictor", ZoneType.Library);
        // "enters with a +1/+1 counter" from elsewhere (Grumgully-style).
        bus.Register(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, constrictor) && i.ToZone == ZoneType.Battlefield,
            (i, _) => i with { PlusOneCountersOnEnter = i.PlusOneCountersOnEnter + 1 }));
        var zones = game.Services.Zones;

        zones.MoveCard(constrictor, ZoneType.Library, ZoneType.Battlefield, alice);

        constrictor.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)constrictor).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "Winding Constrictor is not on the battlefield while its own entry counters are put (CR 614.12)");
    }
}
