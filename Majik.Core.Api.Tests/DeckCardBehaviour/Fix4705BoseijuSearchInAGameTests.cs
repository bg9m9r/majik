using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4705 — Boseiju's channel offers the search after destroying an artifact or
/// an enchantment too, and the opponent can decline it, answered over the wire
/// as the client does (CR 701.8, 701.23).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class Fix4705BoseijuSearchInAGameTests
{
    [Theory]
    [InlineData("Mind Stone", true)]
    [InlineData("Intangible Virtue", true)]
    [InlineData("Mind Stone", false)]
    [Validates("Boseiju, Who Endures", 2)]
    public async Task Boseiju_Channel_OnAnArtifactOrEnchantment_ItsControllerMaySearch(string target, bool accepts)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Boseiju, Who Endures"], Battlefield: ["Forest", "Wastes"]),
            new Seat(Battlefield: [target], Library: ["Swamp"]));
        t.YesNoAnswer = accepts;
        var boseiju = t.In(t.Alice, ZoneType.Hand, "Boseiju, Who Endures");
        var permanent = t.In(t.Bob, ZoneType.Battlefield, target);
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var r = p.LegalActions?.ActivatableAbilities
                .FirstOrDefault(a => a.PermanentInstanceId == boseiju.InstanceId && a.Kind == "Activated");
            if (r is null) return null;
            sent = true;
            return new ActivateAbilityCommand(boseiju.InstanceId, r.AbilityId);
        });

        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue();
        permanent.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).Should()
            .Equal(accepts ? new[] { "Swamp" } : Array.Empty<string>());
    }
}
