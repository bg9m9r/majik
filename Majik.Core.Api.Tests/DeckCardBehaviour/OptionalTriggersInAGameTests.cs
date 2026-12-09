using Majik.Core.Game.Offering;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4141 — CR 603.5: only a printed "you may" trigger is optional. A keyword's
/// trigger is not: an evoked creature is sacrificed even when its controller
/// declines every yes/no (CR 702.74a).
/// </summary>
public sealed class OptionalTriggersInAGameTests
{
    [Fact]
    public async Task FoundationBreaker_Evoked_DecliningEveryYesNo_IsStillSacrificed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Foundation Breaker"], Battlefield: ["Forest", "Forest"]),
            new Seat(Battlefield: ["Memnite"]));
        t.YesNoAnswer = false;
        var breaker = t.In(t.Alice, ZoneType.Hand, "Foundation Breaker");
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == breaker.InstanceId && o.Id == CastOptions.EvokeId) != true) return null;
            sent = true;
            return new CastSpellCommand(breaker.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: CastOptions.EvokeId);
        });

        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue("evoke is offered");
        breaker.Zone.Should().Be(ZoneType.Graveyard, "evoke's sacrifice is not a \"you may\" (CR 702.74a)");
        t.In(t.Bob, ZoneType.Battlefield, "Memnite").Should().NotBeNull(
            "Alice declined the printed \"you may destroy\" (CR 603.5)");
    }
}
