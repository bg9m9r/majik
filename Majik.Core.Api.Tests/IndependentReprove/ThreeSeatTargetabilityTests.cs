using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Xunit;

namespace Majik.Core.Api.Tests.IndependentReprove;

/// <summary>
/// #5299 — shroud on a non-creature permanent at a table of three, played
/// through the wire only (<see cref="WireTable"/>). The middle seat controls
/// Sterling Grove ("Other enchantments you control have shroud"), Leyline of
/// Sanctity and three Mind Stones. Each seat casts Disenchant ("Destroy target
/// artifact or enchantment") on its own turn: neither opponent, nor the
/// Leyline's own controller, is offered the Leyline (CR 702.18a: shroud has no
/// exception for its controller), and each destroys a Mind Stone.
/// </summary>
public class ThreeSeatTargetabilityTests
{
    [Fact]
    public async Task ThreeSeats_NoSeatCanTargetAShroudedEnchantment()
    {
        string[] plains = ["Plains", "Plains"];
        using var t = WireTable.Commander(
            new WireSeat("Isamaru, Hound of Konda", Hand: ["Disenchant"], Battlefield: plains),
            new WireSeat("Yargle, Glutton of Urborg", Hand: ["Disenchant"],
                Battlefield: [.. plains, "Sterling Grove", "Leyline of Sanctity", "Mind Stone", "Mind Stone", "Mind Stone"]),
            new WireSeat("Ragavan, Nimble Pilferer", Hand: ["Disenchant"], Battlefield: plains));

        const int grove = 1;
        var board = t.State(0).Players[grove].Battlefield.Cards;
        var leyline = board.Single(c => c.Name == "Leyline of Sanctity").InstanceId;
        t.PreferTargets.AddRange(board.Where(c => c.Name == "Mind Stone").Select(c => c.InstanceId));
        var cast = new HashSet<int>();

        t.Act = (seat, prompt) =>
        {
            if (cast.Contains(seat) || t.Facade.ActivePlayerId != t.Ids[seat]) return null;
            var state = t.State(seat);
            if (state.Stack.Count > 0) return null;
            var disenchant = state.Players[seat].Hand.Cards.FirstOrDefault(c => c.Name == "Disenchant");
            if (disenchant is null || prompt.LegalActions?.CastableCardIds.Contains(disenchant.InstanceId) != true) return null;
            cast.Add(seat);
            return new CastSpellCommand(disenchant.InstanceId, Array.Empty<Guid>(), null, null, null);
        };

        await t.RunAsync(maxTurns: 3);

        t.Problems.Should().BeEmpty();
        cast.Should().BeEquivalentTo(new[] { 0, 1, 2 });
        List<PromptDto> targetPrompts;
        lock (t.Prompts) targetPrompts = t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).ToList();
        targetPrompts.Select(p => t.SeatOf(p.PlayerId)).Should().BeEquivalentTo(new[] { 0, 1, 2 });
        foreach (var p in targetPrompts)
        {
            var offered = (p.Candidates ?? []).Select(c => c.InstanceId).ToList();
            offered.Should().NotContain(leyline, $"seat {t.SeatOf(p.PlayerId)} can't target an enchantment with shroud (CR 702.18a)");
            (p.Candidates ?? []).Select(c => c.Name).Should().Contain("Sterling Grove", "the Grove gives only other enchantments shroud");
        }

        var after = t.State(0).Players[grove].Battlefield.Cards;
        after.Should().Contain(c => c.InstanceId == leyline);
        after.Count(c => c.Name == "Mind Stone").Should().Be(0, "each seat's Disenchant destroyed a Mind Stone");
    }
}
