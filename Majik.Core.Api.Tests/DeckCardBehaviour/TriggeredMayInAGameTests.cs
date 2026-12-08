using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4370 — CR 603.5, 608.2d: a "you may" inside a triggered ability is its
/// controller's choice as the ability resolves, asked of their seat. Real games
/// with deck-built cards, beyond Matter Reshaper (EldraziTronCreaturesInAGameTests).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TriggeredMayInAGameTests
{
    private static void OnTop(Player p, params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var c = p.Zones.Library.GetCards().First(x => x.Name == names[i]);
            p.Zones.Library.RemoveCard(c);
            p.Zones.Library.InsertCardAt(i, c);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CoriSteelCutter_Flurry_AsksWhetherToAttachToTheMonk(bool attach)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Shock"], Battlefield: ["Mountain", "Mountain", "Cori-Steel Cutter"]), new Seat());
        var cutter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Cori-Steel Cutter");
        t.YesNoAnswer = attach;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt")),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock"))));

        t.Problems.Should().BeEmpty();
        var monk = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(c => c.Name == "Monk");
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.YesNoView != null && p.YesNoView.SourceCardName == "Cori-Steel Cutter",
            "the second spell's Flurry trigger asks Alice");
        if (attach) cutter.AttachedTo.Should().BeSameAs(monk, "she said yes");
        else cutter.AttachedTo.Should().BeNull("she said no: the Monk is still made, the Equipment stays unattached");
    }

    [Fact]
    public Task ThundertrapTrainer_Enters_ThePersonChoosesWhichNoncreatureNonlandCard_NotTheFirst() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Thundertrap Trainer", ThundertrapTrainer_Enters_ThePersonChoosesWhichNoncreatureNonlandCard_NotTheFirst_WhenCast);

    private async Task ThundertrapTrainer_Enters_ThePersonChoosesWhichNoncreatureNonlandCard_NotTheFirst_WhenCast()
    {
        // Top four: Memnite (creature), Lightning Bolt and Mind Stone (eligible), Mountain (land).
        var t = LiveTable.Create(
            new Seat(Hand: ["Thundertrap Trainer"], Battlefield: ["Island", "Island"],
                Library: ["Memnite", "Lightning Bolt", "Mountain", "Mind Stone"]),
            new Seat());
        var trainer = t.In(t.Alice, ZoneType.Hand, "Thundertrap Trainer");
        var bolt = t.In(t.Alice, ZoneType.Library, "Lightning Bolt");
        var stone = t.In(t.Alice, ZoneType.Library, "Mind Stone");
        t.PreferTargets.Add(stone.InstanceId);

        await t.RunAsync(t.InMain(() =>
        {
            OnTop(t.Alice, "Memnite", "Lightning Bolt", "Mountain", "Mind Stone");
            return LiveTable.Cast(trainer);
        }));

        t.Problems.Should().BeEmpty();
        var pick = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.Candidates is { Count: > 0 }
            && p.Candidates.Any(c => c.InstanceId == stone.InstanceId)).ToList();
        pick.Should().NotBeEmpty("Alice is offered the eligible cards");
        pick[0].Candidates!.Select(c => c.InstanceId).Should().BeEquivalentTo(new[] { bolt.InstanceId, stone.InstanceId },
            "only the noncreature, nonland cards may be chosen");
        stone.Zone.Should().Be(ZoneType.Hand, "she chose Mind Stone");
        bolt.Zone.Should().Be(ZoneType.Library, "the rest go to the bottom");
    }
}
