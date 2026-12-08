using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4768 — a person is asked whether their commander goes to the command zone
/// (CR 903.9), through the wire's yes/no prompt: the engine never answers for
/// them. Full games through <see cref="GameFacade"/> with both seats answered
/// over prompts and commands, as a client answers them.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CommanderReturnThroughTheFacadeTests
{
    private const string Isamaru = "Isamaru, Hound of Konda";
    private const string Ragavan = "Ragavan, Nimble Pilferer";

    /// <summary>Alice's Isamaru is on the battlefield; Bob holds one spell and
    /// the lands to cast it, and casts it on Isamaru in Alice's first main phase.</summary>
    private static async Task<(LiveTable Table, ICard Commander)> BobCastsOnIsamaruAsync(
        string spell, string[] lands, bool answer)
    {
        var t = LiveTable.CreateCommander(
            new Seat(), Isamaru,
            new Seat(Hand: [spell], Battlefield: lands), Ragavan);
        var isamaru = t.Alice.Zones.Command.GetCards().Single();
        t.Facade.Place(t.Alice, isamaru, ZoneType.Battlefield);
        var card = t.In(t.Bob, ZoneType.Hand, spell);
        t.PreferTargets.Add(isamaru.InstanceId);
        t.YesNoAnswer = answer;

        var cast = false;
        await t.RunAsync(
            alice: _ => null,
            bob: _ =>
            {
                if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                cast = true;
                return LiveTable.Cast(card);
            });

        cast.Should().BeTrue();
        t.Problems.Should().BeEmpty();
        return (t, isamaru);
    }

    private static IReadOnlyList<PromptDto> YesNoPrompts(LiveTable t)
    {
        lock (t.Prompts) return t.Prompts.Where(p => p.YesNoView is not null).ToList();
    }

    [Theory]
    [InlineData(true, ZoneType.Command)]
    [InlineData(false, ZoneType.Graveyard)]
    public async Task ADeadCommander_ItsOwnerIsAskedOnce_AndTheAnswerDecides(bool answer, ZoneType ends)
    {
        var (t, isamaru) = await BobCastsOnIsamaruAsync("Doom Blade", ["Swamp", "Swamp"], answer);

        var prompt = YesNoPrompts(t).Should().ContainSingle("asked once for that arrival").Subject;
        prompt.PlayerId.Should().Be(t.Alice.Id, "the owner is asked (CR 903.9a)");
        prompt.YesNoView!.Question.Should().Be(CommandZoneReturn.QuestionFrom(Isamaru, ZoneType.Graveyard));
        prompt.YesNoView.SourceCardName.Should().Be(Isamaru);
        isamaru.Zone.Should().Be(ends);
    }

    [Theory]
    [InlineData(true, ZoneType.Command)]
    [InlineData(false, ZoneType.Hand)]
    public async Task ACommanderReturnedToHand_ItsOwnerIsAsked_BeforeItMoves(bool answer, ZoneType ends)
    {
        var (t, isamaru) = await BobCastsOnIsamaruAsync("Unsummon", ["Island"], answer);

        var prompt = YesNoPrompts(t).Should().ContainSingle().Subject;
        prompt.PlayerId.Should().Be(t.Alice.Id, "the owner is asked (CR 903.9b)");
        prompt.YesNoView!.Question.Should().Be(CommandZoneReturn.QuestionInsteadOf(Isamaru, ZoneType.Hand));
        isamaru.Zone.Should().Be(ends);
        t.ChoiceSkips.Should().BeEmpty("the choice is asked, never skipped");
    }

    /// <summary>CR 732.1 — a cast that is backed out of is reversed: the card
    /// is back in the hand as if the cast had not begun. That is no event, so
    /// nothing replaces it and the owner is not asked (CR 614.1, 903.9b).</summary>
    [Fact]
    public async Task ACommanderCastFromTheHand_AndBackedOutOf_IsBackInTheHand_AndNobodyIsAsked()
    {
        var t = LiveTable.CreateCommander(
            new Seat(Battlefield: ["Plains"]), Isamaru,
            new Seat(), Ragavan);
        var isamaru = t.Alice.Zones.Command.GetCards().Single();
        t.StartInHand(t.Alice, isamaru);
        var cancelled = 0;
        t.CancelAt = _ => cancelled++ == 0;

        var cast = false;
        await t.RunAsync(
            alice: _ =>
            {
                if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                cast = true;
                return LiveTable.Cast(isamaru);
            },
            bob: _ => null);

        cast.Should().BeTrue();
        t.Problems.Should().BeEmpty();
        cancelled.Should().BeGreaterThan(0, "the cast reached a prompt it can be backed out of");
        YesNoPrompts(t).Should().BeEmpty("a reversed cast is not a move to the hand");
        isamaru.Zone.Should().Be(ZoneType.Hand);
    }
}
