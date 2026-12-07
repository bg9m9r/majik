using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Game;
using Majik.Core.Players;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4218 — attack triggers (exalted CR 702.83, battle cry 702.91, melee
/// 702.121, mentor 702.134, annihilator 702.86, myriad 702.116, training
/// 702.149, dethrone 702.105, afflict 702.130) work in a game.
/// <list type="bullet">
/// <item>A factory that reads the attacking creatures takes them from the
/// game's combat (<see cref="Majik.Core.Combat.LiveCombat"/>) when built with
/// no source: the dispatcher builds every card with none.</item>
/// <item>Every implemented card with one of these keywords, built as a game
/// builds it, has that keyword's trigger (<see cref="TriggeredAbility.KeywordName"/>):
/// a keyword marker alone gives no bonus.</item>
/// </list>
/// </summary>
public sealed class AttackTriggerGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly string[] AttackKeywords =
        ["Exalted", "Battle cry", "Melee", "Mentor", "Annihilator", "Myriad", "Training", "Dethrone", "Afflict"];

    /// <summary>Cards that cannot give their bonus yet, with their item.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal);

    [Fact]
    public void EveryFactoryReadingTheAttackers_DefaultsToTheGamesCombat()
    {
        var factories = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");
        var missing = Directory.GetFiles(factories, "*.cs")
            .Where(f => File.ReadAllText(f).Contains("Func<IReadOnlyList<Creature>>? attackingCreaturesSource", StringComparison.Ordinal))
            .Where(f => !File.ReadAllText(f).Contains("attackingCreaturesSource ??= Majik.Core.Combat.LiveCombat.AttackingCreatures", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();
        missing.Should().BeEmpty("an attack trigger built with no source reads the game's attackers (CR 508.1), or it gives nothing");
    }

    [Fact]
    public void EveryAttackKeywordCard_HasItsTrigger()
    {
        var cards = Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Select(e => (e.Name, Keywords: AttackKeywords
                .Where(k => (e.OracleText ?? "").Split('\n').Any(l => Regex.IsMatch(l.Trim(), "^" + k + @"\b")))
                .ToList()))
            .Where(c => c.Keywords.Count > 0)
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        var noTrigger = cards
            .Where(c => c.Keywords.Any(k => !KeywordTriggers(c.Name).Contains(k, StringComparer.OrdinalIgnoreCase)))
            .Select(c => c.Name).ToList();
        output.WriteLine($"{cards.Count} cards: " + string.Join("; ", cards.Select(c => $"{c.Name} ({string.Join(", ", c.Keywords)})")));

        noTrigger.Except(Known.Keys).Should().BeEmpty("a keyword marker alone gives no bonus; build the keyword's trigger");
        Known.Keys.Except(noTrigger).Should().BeEmpty("a Known card that now has its trigger leaves the list (shrink-only)");
    }

    /// <summary>The keyword names of the card's triggers, built as a game builds it.</summary>
    private static IReadOnlyList<string> KeywordTriggers(string name)
    {
        var owner = new Player("Alice");
        var services = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
        return DeckCardBuilder.Build(name, owner, Repo, services.Replacements, services.Effects,
                services.Triggers, services.Zones, services.EventBus,
                routeThroughNamedFactories: true, services: services)
            .Abilities.OfType<TriggeredAbility>().Select(t => t.KeywordName).OfType<string>().ToList();
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
