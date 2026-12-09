using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4970 — CR 701.9: a player who discards a card chooses it (701.9a) unless the
/// effect says otherwise, and a "you may" draw is the player's to decline. Real
/// games through <see cref="GameFacade"/>: the discarding player's own seat is
/// asked, and what it answers is what leaves the hand.
/// </summary>
public sealed class DiscardChoiceInAGameTests
{
    private static Permanent On(LiveTable t, string name) => (Permanent)t.In(t.Alice, ZoneType.Battlefield, name);

    /// <summary>The prompts that offer a seat cards of its hand to choose from (the only such choice in these games is the discard).</summary>
    internal static bool IsDiscardQuestion(PromptDto p) =>
        p.ExpectedKinds.Contains(nameof(ChoiceCommand)) && p.Label == "choose from hand";

    private static LiveTable CopterTable()
    {
        return LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears", "Lightning Bolt"], Battlefield: ["Smuggler's Copter", "Memnite"]),
            new Seat());
    }

    private static async Task<(LiveTable Table, List<PromptDto> DiscardQuestions)> PlayCopterAttackAsync(
        Action<LiveTable> arrange)
    {
        var t = CopterTable();
        arrange(t);
        var copter = On(t, "Smuggler's Copter");
        t.Attack.Add(copter.InstanceId);
        var crewed = false;
        await t.RunAsync(p =>
        {
            if (crewed || !t.AliceTurn || !t.IsMain || t.StackCount > 0 || p.LegalActions is null) return null;
            var crew = p.LegalActions.ActivatableAbilities
                .FirstOrDefault(a => a.PermanentInstanceId == copter.InstanceId && a.Kind == "Activated");
            if (crew is null) return null;
            crewed = true;
            return new ActivateAbilityCommand(copter.InstanceId, crew.AbilityId);
        });
        t.Problems.Should().BeEmpty();
        crewed.Should().BeTrue("crew 1 is payable with the Memnite");
        List<PromptDto> asked;
        lock (t.Prompts) asked = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && IsDiscardQuestion(p)).ToList();
        return (t, asked);
    }

    [Fact]
    public async Task Rule701_9a_SmugglersCopterLoot_ThePlayerChoosesWhichCardToDiscard()
    {
        var (t, asked) = await PlayCopterAttackAsync(x => x.PreferNames.Add("Lightning Bolt"));

        asked.Should().HaveCount(1, "Alice is asked which card to discard");
        asked[0].Candidates!.Select(c => c.Name).Should().Contain(["Grizzly Bears", "Lightning Bolt"]);
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Equal("Lightning Bolt");
        t.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears", "the card she did not choose stays");
    }

    [Fact]
    public async Task Rule701_9a_SmugglersCopterLoot_ADifferentChoiceDiscardsADifferentCard()
    {
        var (t, _) = await PlayCopterAttackAsync(x => x.PreferNames.Add("Grizzly Bears"));

        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Equal("Grizzly Bears");
        t.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Contain("Lightning Bolt");
    }

    [Fact]
    public async Task Rule603_1_SmugglersCopterLoot_ThePlayerMayDecline_NothingIsDrawnOrDiscarded()
    {
        // "You may draw a card. If you do, discard a card": declined, the hand is as it was.
        var (t, asked) = await PlayCopterAttackAsync(x => x.YesNoAnswer = false);

        asked.Should().BeEmpty("no card was drawn, so there is nothing to discard");
        t.Alice.Zones.Graveyard.GetCards().Should().BeEmpty();
        t.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Grizzly Bears", "Lightning Bolt"]);
    }

    // ── Bandit's Talent: each opponent discards two cards unless they discard a nonland card ──

    /// <summary>Casts Bandit's Talent as Alice; Bob answers the discard questions with <paramref name="bob"/>, one list of card names for each question.</summary>
    private static async Task<(LiveTable Table, List<PromptDto> BobsQuestions)> CastBanditsTalentAsync(
        string[] bobsHand, params string[][] bob)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bandit's Talent"], Battlefield: ["Swamp", "Swamp"]),
            new Seat(Hand: bobsHand));
        var answers = new Queue<string[]>(bob);
        t.ChoiceAnswer = p =>
        {
            if (p.PlayerId != t.Bob.Id || !IsDiscardQuestion(p)) return null;
            var names = answers.Count > 0 ? answers.Dequeue() : [];
            var ids = names.Select(n => p.Candidates!.First(c => c.Name == n).InstanceId).ToList();
            return new ChoiceCommand(p.ChoiceView!.Kind, ids);
        };
        var talent = (Card)t.In(t.Alice, ZoneType.Hand, "Bandit's Talent");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(talent)));
        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Contain("Bandit's Talent", "the Class resolved");
        List<PromptDto> asked;
        lock (t.Prompts) asked = t.Prompts.Where(p => p.PlayerId == t.Bob.Id && IsDiscardQuestion(p)).ToList();
        return (t, asked);
    }

    [Fact]
    public async Task Rule701_9a_BanditsTalent_TheOpponentChoosesTheNonlandCardToDiscardInsteadOfTwo()
    {
        var (t, asked) = await CastBanditsTalentAsync(
            ["Mountain", "Grizzly Bears", "Forest"],
            ["Grizzly Bears"]);

        asked.Should().HaveCount(1, "Bob is asked whether to discard a nonland card instead, and picks one");
        asked[0].Candidates!.Select(c => c.Name).Should().Equal(new[] { "Grizzly Bears" }, "only a nonland card is offered");
        t.Bob.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Equal("Grizzly Bears");
        t.Bob.Zones.Hand.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Mountain", "Forest"]);
    }

    [Fact]
    public async Task Rule701_9a_BanditsTalent_AnOpponentWhoDeclinesChoosesTwoCardsToDiscard()
    {
        var (t, asked) = await CastBanditsTalentAsync(
            ["Mountain", "Grizzly Bears", "Forest"],
            [],                       // decline the nonland card
            ["Mountain"], ["Forest"]); // then choose two cards

        asked.Should().HaveCount(3, "decline, then one question for each of the two cards");
        t.Bob.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Mountain", "Forest"]);
        t.Bob.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal(new[] { "Grizzly Bears" }, "the card Bob did not choose stays");
    }

    // ── A stolen permanent: its controller discards, not its owner ──

    [Fact]
    public async Task Rule109_5_AStolenOverlordOfTheFloodpits_LootsForItsControllerWhoChoosesTheDiscard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Whispers", "Lightning Bolt", "Grizzly Bears"], Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat(Hand: ["Forest", "Giant Growth"], Battlefield: ["Overlord of the Floodpits"]));
        var overlord = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Overlord of the Floodpits");
        var whispers = (Card)t.In(t.Alice, ZoneType.Hand, "Malevolent Whispers");
        t.PreferTargets.Add(overlord.InstanceId);
        t.PreferNames.Add("Lightning Bolt");
        t.Attack.Add(overlord.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(whispers)));

        t.Problems.Should().BeEmpty();
        List<PromptDto> asked;
        lock (t.Prompts) asked = t.Prompts.Where(IsDiscardQuestion).ToList();
        asked.Should().ContainSingle().Which.PlayerId.Should().Be(t.Alice.Id, "the controller of the Overlord discards, not its owner");
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain("Lightning Bolt");
        t.Bob.Zones.Graveyard.GetCards().Select(c => c.Name).Should().NotContain(["Forest", "Giant Growth"]);
        t.Bob.Zones.Hand.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Forest", "Giant Growth"]);
    }
}
