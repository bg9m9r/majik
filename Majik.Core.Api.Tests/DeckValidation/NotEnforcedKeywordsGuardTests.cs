using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Rules;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// #3963 — printed keywords the engine does not enforce. A card snapshot
/// lists them in <see cref="CardSnapshotDto.NotEnforcedKeywords"/>, never in
/// <see cref="CardSnapshotDto.Keywords"/>, so the client can tell a working
/// keyword from printed text. Cards are built the way a game builds its deck
/// cards (<see cref="GameFacade.BuildDeckCard"/>, which also records the
/// printed flashback, suspend and spectacle costs).
/// </summary>
public class NotEnforcedKeywordsGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>On a validated deck: "Card|keyword" → the open item that makes
    /// it work. Shrink-only.</summary>
    private static readonly Dictionary<string, string> KnownOnValidatedDecks = new(StringComparer.Ordinal)
    {
        // Protection from Humans has no ProtectionAbility (CR 702.16).
        ["Yawgmoth, Thran Physician|Protection from Humans"] = "#3892",
    };

    /// <summary>Keywords no implemented card enforces: no reader, or a cost
    /// no cast option offers a player (#3996; escape, overload, foretell and
    /// plot are #3606, rebound #3562). Shrink-only.</summary>
    private static readonly HashSet<string> KnownLabelKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bargain", "Bestow", "Blitz", "Bloodthirst", "Casualty", "Champion", "Cleave", "Crew",
        "Dash", "Entwine", "Escape", "Eternalize", "Foretell", "Jump-start", "Overload", "Plot",
        "Rebound", "Replicate", "Splice", "Surge", "Unearth",
    };

    /// <summary>"Card|keyword" for a keyword that works on other cards but
    /// whose behaviour this card's factory does not build (#3996, #3892).
    /// Shrink-only.</summary>
    private static readonly HashSet<string> KnownLabelCards = new(StringComparer.Ordinal)
    {
        "Cathedral of War|Exalted",
        "Eldrazi Skyspawner|Devoid",
        "Hollow One|Cycling",
        "Ichor Slick|Cycling",
        "Yawgmoth, Thran Physician|Protection",
    };

    internal static ICard BuildLive(string name)
    {
        var owner = new Player("Alice");
        var s = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
        var shell = DeckCardShellBuilder.Build(Repo.GetByName(name)
            ?? throw new InvalidOperationException($"no card named {name}"));
        return GameFacade.BuildDeckCard(shell, owner, Repo, s.Replacements, s.Effects,
            routeThroughNamedFactories: true, s.Triggers, s.Zones, s.EventBus, s);
    }

    private static IReadOnlyList<string> NotEnforcedOf(string name)
    {
        using var scope = CastingRestrictions.PushScope();
        using var activation = ActivatedAbilityRestrictions.PushScope();
        return StateSnapshotter.SplitKeywords(BuildLive(name)).NotEnforced;
    }

    [Fact]
    public void TheValidatedDecks_NotEnforcedKeywords_AreEachTiedToAnOpenItem()
    {
        var found = DeckValidation.Decks
            .SelectMany(deck => DeckValidation.Cards(deck).Distinct(StringComparer.Ordinal)
                .SelectMany(card => NotEnforcedOf(card).Select(k => (deck, card, k))))
            .ToList();
        foreach (var (deck, card, k) in found) output.WriteLine($"NOT ENFORCED {deck}: {card} — {k}");
        var keys = found.Select(x => $"{x.card}|{x.k}").Distinct().ToList();

        keys.Except(KnownOnValidatedDecks.Keys).Should().BeEmpty(
            "a validated deck's printed keyword either works or is tied to an open item that makes it work");
        KnownOnValidatedDecks.Keys.Except(keys).Should().BeEmpty("a keyword that now works leaves the shrink-only list");
    }

    [Fact]
    public void EveryImplementedCard_ListsAsNotEnforced_OnlyKeywordsTheEngineDoesNotBuildForIt()
    {
        var byKeyword = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var cards = 0;
        var labelled = 0;
        foreach (var name in ImplementedCardNames.All.Order(StringComparer.Ordinal))
        {
            if (Repo.GetByName(name) is null) continue;
            cards++;
            var notEnforced = NotEnforcedOf(name);
            if (notEnforced.Count > 0) labelled++;
            foreach (var k in notEnforced)
            {
                var key = k.StartsWith("Protection from ", StringComparison.OrdinalIgnoreCase) ? "Protection"
                    : System.Text.RegularExpressions.Regex.Replace(k, @" \d+$", "");
                if (!byKeyword.TryGetValue(key, out var list)) byKeyword[key] = list = new();
                list.Add(name);
            }
        }

        output.WriteLine($"CLASS implemented cards {cards}; with a printed keyword the engine does not enforce {labelled}");
        foreach (var (k, list) in byKeyword.OrderByDescending(p => p.Value.Count))
            output.WriteLine($"  {k} {list.Count}: {string.Join(", ", list.Take(8))}");

        cards.Should().BeGreaterThan(1000, "the scan must reach the class");
        var cardLevel = byKeyword.Where(p => !KnownLabelKeywords.Contains(p.Key))
            .SelectMany(p => p.Value.Select(c => $"{c}|{p.Key}")).ToList();
        cardLevel.Except(KnownLabelCards).Should().BeEmpty(
            "a keyword the engine builds (equip, cycling, madness, flashback, ...) is not flagged as not enforced; a card whose factory does not build it is tracked");
        KnownLabelCards.Except(cardLevel).Should().BeEmpty("a card whose keyword now works leaves the shrink-only list");
        KnownLabelKeywords.Except(byKeyword.Keys).Should().BeEmpty("a keyword that now works on every card leaves the shrink-only list");
    }

    /// <summary>Escalate is charged by the spell definition, built per cast, so
    /// <see cref="KeywordMarkers.EscalateBySpellDefinition"/> names its cards;
    /// it must be exactly the implemented cards that print escalate.</summary>
    [Fact]
    public void TheEscalateList_IsExactlyTheImplementedCardsThatPrintIt()
    {
        var printing = ImplementedCardNames.All
            .Where(n => Repo.GetByName(n) is { } e
                && KeywordBinder.PrintedKeywords(e).Any(k => k.Name.Equals("Escalate", StringComparison.OrdinalIgnoreCase)))
            .ToHashSet(StringComparer.Ordinal);
        KeywordMarkers.EscalateBySpellDefinition.Should().BeEquivalentTo(printing);
    }
}
