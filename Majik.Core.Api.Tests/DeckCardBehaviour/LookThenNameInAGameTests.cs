using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4394 — "As this enters, look at an opponent's hand, then choose any card
/// name" (Sorcerous Spyglass, Anointed Peacekeeper). CR 614.12: both happen as
/// the permanent enters, so before it is on the battlefield. CR 400.2: the hand
/// is hidden, and a look shows it to the looking player alone.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class LookThenNameInAGameTests
{
    /// <summary>What happened, in order: a card looked at, or the name prompt.</summary>
    private sealed record Step(EventEnvelope? Look, PromptDto? Prompt);

    private static string Text(EventDto e, string property) =>
        e.Payload.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static bool Hidden(EventDto e) =>
        e.Payload.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True;

    private static IReadOnlyList<CardSnapshotDto> HandOf(LiveTable t, Guid owner, Guid viewer) =>
        t.Facade.GetStateFor(viewer)!.Players.Single(p => p.Id == owner).Hand.Cards;

    [Theory]
    [InlineData("Sorcerous Spyglass", new[] { "Wastes", "Wastes" })]
    [InlineData("Anointed Peacekeeper", new[] { "Plains", "Plains", "Plains" })]
    public async Task AsItEnters_ItsControllerAloneSeesTheOpponentsHand_ThenNamesACard(string card, string[] lands)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [card], Battlefield: lands),
            new Seat(Hand: ["Lightning Bolt", "Grizzly Bears"], Library: ["Emrakul, the Aeons Torn"], Wastes: 20));
        var permanent = t.In(t.Alice, ZoneType.Hand, card);
        var steps = new List<Step>();
        using var events = t.Facade.SubscribeEnvelopes(e =>
        {
            if (e.Public.Type.Contains("CardRevealed", StringComparison.Ordinal))
                lock (steps) steps.Add(new Step(e, null));
        });
        ZoneType? zoneAtPrompt = null;
        IReadOnlyList<CardSnapshotDto>? aliceSees = null;
        t.Observe = p =>
        {
            if (p.CardNameView is null) return;
            lock (steps) steps.Add(new Step(null, p));
            zoneAtPrompt = permanent.Zone;
            aliceSees = HandOf(t, t.Bob.Id, t.Alice.Id);
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(permanent)));

        t.Problems.Should().BeEmpty();
        t.ChoiceSkips.Should().BeEmpty();
        permanent.Zone.Should().Be(ZoneType.Battlefield);

        steps.Should().HaveCount(3, "two cards looked at, then one name prompt");
        steps.Take(2).Should().OnlyContain(s => s.Look != null, "the look comes before the name choice");
        var prompt = steps[2].Prompt;
        prompt.Should().NotBeNull();
        prompt!.PlayerId.Should().Be(t.Alice.Id);
        zoneAtPrompt.Should().NotBe(ZoneType.Battlefield, "CR 614.12: chosen as it enters, not after");

        var looks = steps.Take(2).Select(s => s.Look!).ToList();
        looks.Select(l => Text(l.PerPlayer![t.Alice.Id], "cardName"))
            .Should().BeEquivalentTo(["Lightning Bolt", "Grizzly Bears"], "the controller is told what is in the hand");
        looks.Should().OnlyContain(l => l.Spectator != null && Hidden(l.Spectator!)
            && Text(l.Spectator!, "cardName") == "(hidden)", "nobody else is told");
        looks.Select(l => l.PerPlayer![t.Alice.Id].Payload.GetProperty("viewerIds").EnumerateArray().Single().GetGuid())
            .Should().OnlyContain(id => id == t.Alice.Id);

        aliceSees!.Select(c => c.Name).Should().BeEquivalentTo(["Lightning Bolt", "Grizzly Bears"],
            "the hand stays in view while the name is chosen");
        HandOf(t, t.Bob.Id, t.Alice.Id).Select(c => c.Name).Should().NotContain(["Lightning Bolt", "Grizzly Bears"],
            "the look ends once the name is chosen");

        // #3983 — what a bot names is the first suggestion: what it looked at,
        // never a card in a zone it cannot see.
        prompt.CardNameView!.Suggested.Should().Equal("Grizzly Bears", "Lightning Bolt");
        t.Facade.GetStateFor(t.Bob.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .Single(c => c.InstanceId == permanent.InstanceId).ChosenCardName.Should().Be("Grizzly Bears");
    }

    /// <summary>The class, read from the card data: every "as ~ enters, look at
    /// an opponent's hand" card is proven above or refused (a partly honoured
    /// card is not playable).</summary>
    [Fact]
    public void EveryCardThatLooksAtAHandAsItEnters_IsProvenHereOrRefused()
    {
        var repo = new EmbeddedCardRepository();
        var asItEnters = new Regex(@"\bAs [^.\n]*? enters, look at an opponent's hand\b", RegexOptions.IgnoreCase);
        var cards = repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => asItEnters.IsMatch(c.OracleText ?? ""))
            .Select(c => c.Name).ToList();

        cards.Should().Contain(["Sorcerous Spyglass", "Anointed Peacekeeper"]);
        var others = cards.Except(["Sorcerous Spyglass", "Anointed Peacekeeper"]).ToList();
        CardPlayability.NotPlayableIn(others, repo).Select(r => r.Name).Should().BeEquivalentTo(others,
            "a card added to the class takes CardNameChoice's look, or a test of its own here");
        // No other rule refuses the two proven here; whether every printed line
        // of each is proved is their done record's (#4886).
        CardPlayability.NotPlayableIn(["Sorcerous Spyglass", "Anointed Peacekeeper"], repo)
            .Where(r => r.Reason != CardImplementation.NotProved(r.Name)?.Reason).Should().BeEmpty();
    }

    [Fact]
    public async Task PithingNeedle_DoesNotLook_SoTheOpponentsHandIsNeitherShownNorSuggested()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Pithing Needle"], Battlefield: ["Wastes"]),
            new Seat(Hand: ["Lightning Bolt"]));
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var looked = 0;
        using var events = t.Facade.SubscribeEnvelopes(e =>
        {
            if (e.Public.Type.Contains("CardRevealed", StringComparison.Ordinal)) Interlocked.Increment(ref looked);
        });
        IReadOnlyList<string>? suggested = null;
        t.Observe = p => suggested ??= p.CardNameView?.Suggested;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(needle)));

        t.Problems.Should().BeEmpty();
        looked.Should().Be(0);
        suggested.Should().NotBeNull().And.NotContain("Lightning Bolt");
    }
}
