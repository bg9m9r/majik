using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// #5414, CR 707.2 — a copy has every ability of what it copies, so a permanent that becomes or enters as
/// a copy of a card built from code gets what that card's build registers: the replacement effects and
/// continuous effects of its static abilities, its event handlers, and what it holds while it is on the
/// battlefield (restrictions on attacking, casting and activating). For every permanent card of the pool
/// that is no definition (a definition's frames are <see cref="CopiedDefinitionCardsGuardTests"/>'s), a
/// permanent of its own kind that becomes its copy:
/// <list type="bullet">
/// <item>is given every registration the build makes (none is left for lack of a case here), in each
/// service a card registers in,</item>
/// <item>and has none of them left once the copy has ended.</item>
/// </list>
/// A registration is typed on the kind of card its factory builds (a creature's effect holds a
/// <see cref="Creature"/>), so a permanent of another kind cannot be given it: those pairs are listed in
/// <c>copied-registrations-other-kind.tsv</c>, which only shrinks (a factory that types its registration on
/// <see cref="Permanent"/>, or a card that becomes a definition, comes off it).
/// </summary>
[Trait("Category", "Guard")]
public sealed class CopiedRegistrationsGuardTests
{
    private const string OtherKindList = "Majik.Core.Tests/Definitions/copied-registrations-other-kind.tsv";

    private static readonly string[] Dims = ["replacements", "triggers", "effects", "attack restrictions", "handlers", "casting", "activation", "suppressions"];

    // The kind of card a card of each class is stood in for: a card of the same class with no registrations.
    private static readonly Dictionary<string, string> Hosts = new()
    {
        ["Creature"] = "Grizzly Bears",
        ["Artifact"] = "Arcane Signet",
        ["Enchantment"] = "Bridge from Below",
        ["Land"] = "Academy Ruins",
        ["Planeswalker"] = "Ashiok, Dream Render",
    };

    private static int[] Counts(TestGame g) =>
    [
        g.Services.Replacements.Count, g.Services.Triggers.RegisteredCount, g.Services.Effects.EffectCount,
        g.Services.AttackRestrictions.Active.Count, ((EventBus)g.Services.EventBus).HandlerCount,
        CastingRestrictions.RegistrationCount, ActivatedAbilityRestrictions.RestrictionCount,
        g.Services.Triggers.SourceSuppressionCount,
    ];

    /// <summary>The permanent cards of the pool that are built from code, by name.</summary>
    private static IReadOnlyList<string> Cards()
    {
        var cards = new List<string>();
        foreach (var name in ImplementedCardNames.All.Order(StringComparer.Ordinal))
        {
            if (NamedCardFactory.DefinitionOf(name) is not null) continue;
            if (EmbeddedCardRepository.Shared.GetByName(name) is not { } entity) continue;
            var line = entity.TypeLine ?? "";
            if (line.Contains("//", StringComparison.Ordinal)) continue;
            if (Hosts.Keys.Any(k => line.Contains(k, StringComparison.Ordinal))) cards.Add(name);
        }

        return cards;
    }

    /// <summary>Which of <see cref="Hosts"/> a card is, by the class of the object that is built for it.</summary>
    private static (string Kind, Card Card, TestGame Game) Built(string name)
    {
        var game = new TestGame();
        var card = (Card)game.Game.CreateCard(game.Alice, name);
        return (card.GetType().Name, card, game);
    }

    private static CopiedRegistrations.Outcome Give(TestGame game, Permanent host, string origin, bool untilEndOfTurn = false)
    {
        var gifts = new CopyGifts(host, ObjectTracking.ThisObject);
        var result = CopiedRegistrations.Give(host, origin, gifts);
        if (result.Made > 0)
        {
            CopyEffects.RegisterValues(game.Services.Effects, host, CopyEffects.CopiableValuesOf(host),
                untilEndOfTurn, ObjectTracking.ThisObject, gifts);
        }
        return result;
    }

    [Fact]
    public void EveryRegistrationOfEveryPoolCard_IsMadeForAPermanentOfItsKindThatBecomesItsCopy()
    {
        var cards = Cards();
        cards.Should().NotBeEmpty("a guard over no card proves nothing");
        var failures = new List<string>();
        var carried = 0;

        foreach (var name in cards)
        {
            var (kind, card, game) = Built(name);
            using (game)
            {
                if (!Hosts.TryGetValue(kind, out var hostName)) continue;
                var host = (Permanent)game.Place(game.Alice, hostName);
                var outcome = Give(game, host, name);

                if (outcome.NotCarried.Count > 0) failures.Add($"{name}: not made for a {kind}: {string.Join("; ", outcome.NotCarried)}");
                if (outcome.Made != outcome.Found) failures.Add($"{name}: {outcome.Found} registrations in its build, {outcome.Made} made for the copy");
                carried += outcome.Made;
            }
        }

        carried.Should().BeGreaterThan(100, "the pool has that many registrations a copy must make");
        failures.Should().BeEmpty("a copy has every ability of the card it copies (CR 707.2)");
    }

    [Fact]
    public void ACopyOfAnyPoolCard_HasAsManyRegistrationsInEveryServiceAsTheCardItself()
    {
        var failures = new List<string>();
        foreach (var name in Cards())
        {
            int[] own;
            using (var alone = new TestGame())
            {
                var before = Counts(alone);
                var card = (Card)alone.Game.CreateCard(alone.Alice, name);
                if (!Hosts.ContainsKey(card.GetType().Name)) continue;
                alone.Place(alone.Alice, card);
                own = Counts(alone).Zip(before, (a, b) => a - b).ToArray();
            }

            using var game = new TestGame();
            var kind = ((Card)game.Game.CreateCard(game.Alice, name)).GetType().Name;
            var host = (Permanent)game.Place(game.Alice, Hosts[kind]);
            var beforeCopy = Counts(game);
            var origin = (Permanent)game.Game.CreateCard(game.Alice, name);
            CopyEffects.RegisterCopy(game.Services.Effects, host, origin);
            game.Services.Effects.SyncAbilityGrants();
            var made = Counts(game).Zip(beforeCopy, (a, b) => a - b).ToArray();
            for (var i = 0; i < Dims.Length; i++)
            {
                // What the copy gets in triggers it gets as granted abilities, which are effects.
                if (Dims[i] == "triggers") continue;
                if (made[i] < own[i]) failures.Add($"{name}: {Dims[i]}: the card makes {own[i]}, its copy {made[i]}");
            }
        }

        failures.Should().BeEmpty("a copy registers what the card does, in every service (CR 707.2)");
    }

    [Fact]
    public void WhenACopyEnds_NothingItWasGivenIsLeft()
    {
        var failures = new List<string>();
        var checkedCards = 0;
        foreach (var name in Cards())
        {
            var (kind, card, game) = Built(name);
            using (game)
            {
                if (!Hosts.TryGetValue(kind, out var hostName)) continue;
                var host = (Permanent)game.Place(game.Alice, hostName);
                var outcome = Give(game, host, name, untilEndOfTurn: true);
                if (outcome.Made == 0) continue;
                checkedCards++;
                // The turn ends: "until end of turn" copies end (CR 514.2) and the permanent stays.
                game.Services.Effects.ExpireEndOfTurn();
                var after = Counts(game);

                // The same permanent with no copy: what is left is what the card's own build left.
                using var control = new TestGame();
                _ = control.Game.CreateCard(control.Alice, name);
                _ = control.Place(control.Alice, hostName);
                var left = Counts(control);
                for (var i = 0; i < Dims.Length; i++)
                {
                    if (after[i] != left[i]) failures.Add($"{name}: {Dims[i]}: {left[i]} with no copy, {after[i]} when the copy ended");
                }
            }
        }

        checkedCards.Should().BeGreaterThan(100);
        failures.Should().BeEmpty("what a copy was given goes with the copy");
    }

    /// <summary>
    /// A registration that cannot be made for the copy leaves the copy with none of the card's: the
    /// rebinder shares one copy of a factory's captured locals between registrations, and one that failed
    /// part way would hand a later registration the template's card. Every listed pair, every service.
    /// </summary>
    [Fact]
    public void ACopyThatCannotBeGivenEveryRegistration_IsGivenNone()
    {
        var failures = new List<string>();
        foreach (var row in Ratchet.Rows(Ratchet.Working.Read(OtherKindList)))
        {
            using var game = new TestGame();
            var host = (Permanent)game.Place(game.Alice, Hosts[row[2]]);
            var before = Counts(game);
            var outcome = Give(game, host, row[0]);
            var after = Counts(game);
            if (outcome.Made != 0 || !after.SequenceEqual(before))
                failures.Add($"{row[0]} as a {row[2]}: {outcome.Made} made, counts {string.Join(",", before)} -> {string.Join(",", after)}");
        }

        failures.Should().BeEmpty("a copy is given all of a card's registrations or none of them");
    }

    /// <summary>The pairs of a card and a kind of permanent it cannot be given to (what <c>copied-registrations-other-kind.tsv</c> lists).</summary>
    internal static SortedSet<string> OtherKindPairs()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in Cards())
        {
            foreach (var (hostKind, hostName) in Hosts)
            {
                using var game = new TestGame();
                var card = (Card)game.Game.CreateCard(game.Alice, name);
                if (card.GetType().Name == hostKind || !Hosts.ContainsKey(card.GetType().Name)) continue;
                game.Place(game.Alice, card);
                var host = (Permanent)game.Place(game.Alice, hostName);
                var outcome = Give(game, host, name);
                if (outcome.NotCarried.Count > 0)
                    found.Add($"{name}\t{card.GetType().Name}\t{hostKind}");
            }
        }

        return found;
    }

    [Fact]
    public void ARegistrationTypedOnAnotherKindOfCard_CannotBeMadeForAPermanentOfADifferentKind_AndOnlyTheListedOnes()
    {
        var found = OtherKindPairs();
        var path = Path.Combine(RepoRoot(), OtherKindList);
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_COPIED_REGISTRATIONS_OTHER_KIND") == "1")
        {
            File.WriteAllLines(path, new[]
            {
                "# Pairs of a card and a kind of permanent that cannot be given the card's registrations (CopiedRegistrationsGuardTests): " +
                "card, the kind of object the card is, the kind of the permanent that becomes its copy. Only shrinks (#5432; MAJIK_UPDATE_COPIED_REGISTRATIONS_OTHER_KIND=1).",
            }.Concat(found));
        }

        var listed = Ratchet.Rows(Ratchet.Working.Read(OtherKindList)).Select(r => string.Join('\t', r)).ToHashSet(StringComparer.Ordinal);
        found.Where(p => !listed.Contains(p)).Should().BeEmpty(
            "a copy has every ability of what it copies (CR 707.2): type a new card's registration on Permanent, not on its card class (#5432)");
        listed.Where(p => !found.Contains(p)).Should().BeEmpty(
            $"a listed pair is carried now: the list only shrinks; {GeneratedTables.HowToRegenerate("copies")}");
        // A main with no list yet (the change that adds it) is compared with the list as it is.
        Ratchet.Rises("copies", tree => Ratchet.Rows(tree.Read(OtherKindList) ?? Ratchet.Working.Read(OtherKindList))
                .ToDictionary(r => string.Join(' ', r), _ => 1))
            .Should().BeEmpty("the list only shrinks (#5432): a pair main does not list is a new card typed on its card class");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries");
    }
}
