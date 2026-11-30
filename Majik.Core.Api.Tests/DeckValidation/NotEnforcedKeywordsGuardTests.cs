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

    /// <summary>
    /// Every mechanism the classifier may claim (<see cref="KeywordEnforcement.Mechanisms"/>)
    /// has a real-game test that plays a card's keyword through it and checks
    /// the effect (<see cref="ProvesKeywordMechanismAttribute"/>), and the
    /// classifier gives that card's keyword that mechanism. A mechanism added
    /// without such a test fails here.
    /// </summary>
    [Fact]
    public void EveryKeywordMechanism_HasARealGameTest_OnACardItEnforces()
    {
        var proofs = typeof(NotEnforcedKeywordsGuardTests).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            .Where(m => m.GetCustomAttributes(typeof(FactAttribute), inherit: false).Length > 0)
            .SelectMany(m => m.GetCustomAttributes(typeof(ProvesKeywordMechanismAttribute), inherit: false)
                .Cast<ProvesKeywordMechanismAttribute>().Select(a => (Test: $"{m.DeclaringType!.Name}.{m.Name}", Proof: a)))
            .ToList();
        foreach (var (test, proof) in proofs) output.WriteLine($"PROOF {proof.Mechanism}: {proof.Card} {proof.Keyword} — {test}");

        KeywordEnforcement.Mechanisms.Keys.Except(proofs.Select(p => p.Proof.Mechanism)).Should().BeEmpty(
            "every keyword mechanism is proven by a real-game test");
        proofs.Select(p => p.Proof.Mechanism).Except(KeywordEnforcement.Mechanisms.Keys).Should().BeEmpty(
            "a proof names a listed mechanism");
        using var scope = CastingRestrictions.PushScope();
        using var activation = ActivatedAbilityRestrictions.PushScope();
        foreach (var (test, proof) in proofs)
        {
            KeywordEnforcement.EnforcedBy(BuildLive(proof.Card), proof.Keyword).Should().Be(proof.Mechanism,
                $"{test} proves {proof.Card}'s {proof.Keyword} through that mechanism");
        }
    }

    /// <summary>
    /// Keywords the reviewer found listed as enforced although a real game
    /// does not act on them (#4020 review): each is listed as not enforced.
    /// Engineered Explosives' Sunburst adds no counters, Stormscale Scion's
    /// Storm makes no copy, Utopia Sprawl attaches to nothing, Batterskull
    /// makes no Germ, Ephemerate is never cast again from exile, and Amalia's
    /// ward does not trigger (#3967).
    /// </summary>
    [Theory]
    [InlineData("Engineered Explosives", "Sunburst")]
    [InlineData("Stormscale Scion", "Storm")]
    [InlineData("Utopia Sprawl", "Enchant")]
    [InlineData("Batterskull", "Living weapon")]
    [InlineData("Ephemerate", "Rebound")]
    [InlineData("Amalia Benavides Aguirre", "Ward")]
    public void AKeywordNoProvenMechanismEnforces_IsListedAsNotEnforced(string card, string keyword)
    {
        var (enforced, notEnforced) = Split(card);
        enforced.Should().NotContain(k => k.StartsWith(keyword, StringComparison.OrdinalIgnoreCase));
        notEnforced.Should().Contain(k => k.StartsWith(keyword, StringComparison.OrdinalIgnoreCase));
    }

    private static (IReadOnlyList<string> Enforced, IReadOnlyList<string> NotEnforced) Split(string name)
    {
        using var scope = CastingRestrictions.PushScope();
        using var activation = ActivatedAbilityRestrictions.PushScope();
        return StateSnapshotter.SplitKeywords(BuildLive(name));
    }

    /// <summary>The class inventory: implemented cards with a printed keyword
    /// no proven mechanism enforces (#3996). Output only.</summary>
    [Fact]
    public void Inventory_ImplementedCardsWithAKeywordNotShownToWork()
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
                var key = System.Text.RegularExpressions.Regex.Replace(k, @" \d+$", "");
                if (!byKeyword.TryGetValue(key, out var list)) byKeyword[key] = list = new();
                list.Add(name);
            }
        }
        output.WriteLine($"CLASS implemented cards {cards}; with a printed keyword no proven mechanism enforces {labelled}");
        foreach (var (k, list) in byKeyword.OrderByDescending(p => p.Value.Count))
            output.WriteLine($"  {k} {list.Count}: {string.Join(", ", list.Take(8))}");
        cards.Should().BeGreaterThan(1000, "the scan must reach the class");
    }
}
