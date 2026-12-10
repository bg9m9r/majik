using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4921 — what an "up to …" target requirement does at resolution, in real
/// games: only the targets chosen and still legal are acted on (CR 115.1b,
/// 601.2c, 608.2b).
/// </summary>
public sealed class UpToTargetsResolveInAGameTests
{
    private static ChooseTargetsCommand Targets(params ICard[] cards) =>
        new(cards.Select(c => c.InstanceId).ToArray());

    private static bool Offers(PromptDto p, ICard card) =>
        p.Candidates?.Any(c => c.InstanceId == card.InstanceId) == true;

    /// <summary>Reveillark dies; Alice chooses both small creature cards, or
    /// none. With both chosen, Bob exiles one in response: the other, still
    /// legal, is returned (CR 608.2b).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reveillark_ReturnsOnlyTheChosenTargetsStillLegal(bool chooseBoth)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Lightning Bolt" },
                Battlefield: new[] { "Mountain", "Reveillark" },
                Graveyard: new[] { "Grizzly Bears", "Ornithopter", "Centaur Courser" }),
            new Seat(Hand: new[] { "Cremate" }, Battlefield: new[] { "Swamp" }, Graveyard: new[] { "Memnite" }));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var cremate = t.In(t.Bob, ZoneType.Hand, "Cremate");
        var lark = t.In(t.Alice, ZoneType.Battlefield, "Reveillark");
        var bears = t.In(t.Alice, ZoneType.Graveyard, "Grizzly Bears");
        var thopter = t.In(t.Alice, ZoneType.Graveyard, "Ornithopter");
        var courser = t.In(t.Alice, ZoneType.Graveyard, "Centaur Courser");
        var memnite = t.In(t.Bob, ZoneType.Graveyard, "Memnite");
        PromptDto? trigger = null;
        var cremated = false;
        t.TargetAnswer = p =>
        {
            if (p.PlayerId == t.Bob.Id) return Targets(bears);
            if (lark.Zone == ZoneType.Battlefield) return Targets(lark);
            trigger = p;
            return chooseBoth ? Targets(bears, thopter) : Targets();
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), _ =>
        {
            if (!chooseBoth || cremated || trigger is null || t.StackCount == 0) return null;
            cremated = true;
            return LiveTable.Cast(cremate);
        });

        t.Problems.Should().BeEmpty();
        trigger.Should().NotBeNull("Reveillark's leaves-the-battlefield trigger asks for its targets");
        trigger!.TargetsView!.MinTargets.Should().Be(0);
        Offers(trigger, bears).Should().BeTrue();
        Offers(trigger, thopter).Should().BeTrue();
        Offers(trigger, courser).Should().BeFalse("its power is 3");
        Offers(trigger, memnite).Should().BeFalse("it is in the opponent's graveyard");
        courser.Zone.Should().Be(ZoneType.Graveyard);
        if (chooseBoth)
        {
            bears.Zone.Should().Be(ZoneType.Exile, "Cremate exiled it in response");
            thopter.Zone.Should().Be(ZoneType.Battlefield, "the other target is still legal");
        }
        else
        {
            bears.Zone.Should().Be(ZoneType.Graveyard, "no target was chosen");
            thopter.Zone.Should().Be(ZoneType.Graveyard, "no target was chosen");
        }
    }

    /// <summary>Mortuary Mire played from hand: the chosen creature card goes
    /// on top of the library; "no target" (declining the "may") leaves the
    /// graveyard alone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MortuaryMire_PutsBackOnlyTheChosenCard(bool chooseIt)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Mortuary Mire" }, Graveyard: new[] { "Grizzly Bears" }),
            new Seat());
        var mire = t.In(t.Alice, ZoneType.Hand, "Mortuary Mire");
        var bears = t.In(t.Alice, ZoneType.Graveyard, "Grizzly Bears");
        PromptDto? trigger = null;
        t.TargetAnswer = p =>
        {
            trigger = p;
            return chooseIt ? Targets(bears) : Targets();
        };

        await t.RunAsync(t.InMain(() => new PlayLandCommand(mire.InstanceId)));

        t.Problems.Should().BeEmpty();
        trigger.Should().NotBeNull();
        bears.Zone.Should().Be(chooseIt ? ZoneType.Library : ZoneType.Graveyard);
    }

    /// <summary>Emperor of Bones at the beginning of combat: the chosen card in
    /// either graveyard is exiled; "no target" exiles nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmperorOfBones_ExilesOnlyTheChosenCard(bool chooseIt)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: new[] { "Emperor of Bones" }, Graveyard: new[] { "Centaur Courser" }),
            new Seat(Graveyard: new[] { "Grizzly Bears" }));
        var courser = t.In(t.Alice, ZoneType.Graveyard, "Centaur Courser");
        var bears = t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears");
        PromptDto? trigger = null;
        t.TargetAnswer = p =>
        {
            trigger = p;
            return chooseIt ? Targets(bears) : Targets();
        };

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        trigger.Should().NotBeNull();
        trigger!.TargetsView!.MinTargets.Should().Be(0);
        courser.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(chooseIt ? ZoneType.Exile : ZoneType.Graveyard);
    }
}
