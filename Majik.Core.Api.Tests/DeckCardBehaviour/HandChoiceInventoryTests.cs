using Majik.TestSupport;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3795 — CR 701.20, 608.2d: "target player reveals their hand [or: look at
/// target player's hand]. You [may] choose a ... card from it." Every
/// implemented card with such a line is deck-built and cast in a real game
/// against an opponent holding a land, an instant, a sorcery, a creature, an
/// artifact and an enchantment. The caster must be shown the hand with the
/// cards they may choose (a reveal prompt, the shared
/// <c>RevealAndChoose.ChooseFromHandAsync</c>), and the card they choose (the
/// last eligible one, not the first) must be the one acted on.
/// <para>
/// The measured inventory is checked in as <c>hand-choice-inventory.tsv</c>
/// (regenerate with <c>MAJIK_UPDATE_HAND_CHOICE_INVENTORY=1</c>). Verdicts:
/// "chooses"; "not-asked" (no reveal prompt reached the caster) and
/// "pick-ignored" (the chosen card stayed in the hand) fail unless listed in
/// <see cref="Known"/> (shrink-only, each with its item); "unmeasured" (the
/// card was not cast here).
/// </para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class HandChoiceInventoryTests
{
    private readonly ITestOutputHelper _out;
    public HandChoiceInventoryTests(ITestOutputHelper output) => _out = output;

    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
    };

    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Swamp", "Swamp", "Swamp", "Swamp", "Island", "Island", "Island",
        "Mountain", "Mountain", "Mountain", "Forest", "Forest", "Wastes", "Wastes", "Wastes", "Wastes",
    ];

    /// <summary>Bob's hand: a land and one card of each other common type.</summary>
    private static readonly string[] BobHand =
        ["Island", "Lightning Bolt", "Lava Spike", "Grizzly Bears", "Mind Stone", "Ghostly Prison", "Counterspell", "Hill Giant"];

    private static readonly Regex HandLine = new(
        @"(reveals? (?:their|his or her) hand|look at [^.]*'s hand)[^\n]*\b(?:choose|exile|discard)s? (?:a|an|up to \w+|any number of|two)\b[^.\n]*\bcards?\b[^.\n]*\bfrom (?:it|among)|reveals? their hand[^\n]*you choose a card revealed this way",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IEnumerable<string> Candidates()
    {
        var repo = new EmbeddedCardRepository();
        return repo.Search(null, implementedOnly: true, limit: 100_000)
            .Where(e => !e.Name.Contains("//", StringComparison.Ordinal) && e.OracleText is { } text && HandLine.IsMatch(text))
            .Select(e => e.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal);
    }

    private sealed record Measure(bool Cast, bool Asked, bool Honoured, string Problems, string Note);

    private static async Task<Measure> Play(string name)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [name], Battlefield: Lands, Graveyard: ["Grizzly Bears", "Lightning Bolt"]),
            new Seat(Hand: BobHand, Battlefield: ["Plains"], Graveyard: ["Lightning Bolt", "Grizzly Bears"]));
        var card = t.In(t.Alice, ZoneType.Hand, name);
        // Bob's hand (and library: Psychotic Episode also reveals its top card).
        var bobHand = t.Bob.Zones.Hand.GetCards().Concat(t.Bob.Zones.Library.GetCards()).Select(c => c.InstanceId).ToHashSet();
        Guid? picked = null;
        var asked = false;
        var note = "";
        t.RevealAnswer = p =>
        {
            if (p.PlayerId != t.Alice.Id || p.RevealView is not { } view) return null;
            var eligible = view.Revealed.Select(c => c.InstanceId).Where(view.EligibleInstanceIds.Contains).ToList();
            if (eligible.Count == 0 || !eligible.All(bobHand.Contains)) return null;
            asked = true;
            if (!view.Revealed.Any(c => c.Name == "Island")) note = "the hand was not shown whole";
            picked = eligible[^1];
            return new ChooseFromRevealedCommand(picked);
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)));
        var cast = card.Zone != ZoneType.Hand;
        var honoured = picked is { } id && !t.Bob.Zones.Hand.GetCards().Any(c => c.InstanceId == id);
        return new Measure(cast, asked, honoured, string.Join(" / ", t.Problems).Replace('\t', ' ').Replace('\n', ' '), note);
    }

    [Fact]
    public async Task EveryYouChooseACardFromARevealedHand_AsksTheCaster_AndUsesTheirPick()
    {
        var rows = new List<string>();
        var failing = new List<string>();
        foreach (var name in Candidates())
        {
            var m = await Play(name);
            var verdict = m.Asked ? (m.Honoured ? "chooses" : "pick-ignored") : m.Cast ? "not-asked" : "unmeasured";
            if (verdict == "chooses" && m.Note.Length > 0) verdict = "partial-reveal";
            rows.Add($"{name}\t{verdict}");
            if (verdict is "not-asked" or "pick-ignored" or "partial-reveal")
            {
                failing.Add(name);
                _out.WriteLine($"{name}: {verdict}{(m.Problems.Length > 0 ? " problems: " + m.Problems : "")}");
            }
        }

        var path = Path.Combine(TestsRoot(), "DeckCardBehaviour", "hand-choice-inventory.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_HAND_CHOICE_INVENTORY") == "1")
            File.WriteAllLines(path, new[] { "# card\tverdict (#3795; MAJIK_UPDATE_HAND_CHOICE_INVENTORY=1)" }.Concat(rows));

        _out.WriteLine(string.Join("\n", rows.GroupBy(r => r.Split('\t')[1]).Select(g => $"{g.Key}: {g.Count()}")));
        rows.Should().NotBeEmpty();
        failing.Except(Known.Keys).Should().BeEmpty(
            "the caster is shown the revealed hand and chooses (CR 701.20, 608.2d); list a card in Known with its item only if it cannot yet");
        Known.Keys.Except(failing).Should().BeEmpty("a listed card now asks: remove its entry (shrink-only)");
        File.ReadAllLines(path).Where(l => l.Length > 0 && !l.StartsWith('#')).Should().Equal(rows,
            $"the checked-in inventory is what the cards do; {GeneratedTables.HowToRegenerate("handchoice")}");
    }

    private static string TestsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Api.Tests.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.Core.Api.Tests project root not found");
    }
}
