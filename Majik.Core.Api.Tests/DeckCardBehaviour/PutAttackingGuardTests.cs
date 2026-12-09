using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4431 guard over the class "put onto the battlefield attacking" (CR 508.4).
/// The only way into the game's combat is
/// <see cref="Majik.Core.Combat.EntersAttacking"/>: a card that says it and is
/// playable must be proven in a real game (<see cref="PutAttackingInAGameTests"/>;
/// a ninjutsu card, CR 702.49, in <see cref="NinjutsuCardsInAGameTests"/>).
/// A card that does it only by a way to cast the engine never offers
/// (sneak) is refused (<see cref="UnimplementedCards.CastWayKeywords"/>, #4825).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class PutAttackingGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex SaysIt = new(
        @"tapped and (?:is |are )?attacking" +
        @"|(?:onto the battlefield|token[^.\n]{0,40}?that(?:'s| is| are))[^.\n]*\battacking\b" +
        @"|\benters? (?:the battlefield )?(?:tapped and )?attacking" +
        @"|\bmobilize\b|\bninjutsu\b|\bmyriad\b" +
        @"|put (?:it|that card|them|those cards)[^.\n]*\battacking\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Ways to cast (or activate from hand) whose only job here is the
    /// attacking entry: without them the card never says it, so its factory is
    /// not held to the mechanism. Ninjutsu's entry is the keyword's own
    /// (<see cref="Majik.Core.Keywords.Ninjutsu"/>, through EntersAttacking);
    /// the engine never offers sneak, so those cards are refused (#4825).</summary>
    private static readonly Regex OnlyByAWayToCast = new(
        @"^(?:commander )?(?<way>ninjutsu|sneak)\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    /// <summary>Playable cards of the class, each proven by a real-game test.</summary>
    private static readonly string[] ProvenInAGame =
    [
        "Adeline, Resplendent Cathar",
        "Anim Pakal, Thousandth Moon",
        "Blade-Blizzard Kitsune",
        "Brimaz, King of Oreskos",
        "Dalkovan Encampment",
        "Dalkovan Packbeasts",
        "Den of the Bugbear",
        "Dokuchi Shadow-Walker",
        "Dragonback Lancer",
        "Geist of Saint Traft",
        "Hanweir Garrison",
        "Hero of Bladehold",
        "Kaito, Bane of Nightmares",
        "Kari Zev, Skyship Raider",
        "Mukotai Ambusher",
        "Nightblade Brigade",
        "Ninja of the Deep Hours",
        "Ninja of the New Moon",
        "Shock Brigade",
        "Squee, Dubious Monarch",
        "Voice of Victory",
    ];

    private static IReadOnlyDictionary<string, string> Inventory() =>
        Repo.Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.OracleText is { } text && SaysIt.IsMatch(text))
            .ToDictionary(c => c.Name, c => c.OracleText!, StringComparer.Ordinal);

    /// <summary>The playability a player meets: the card as a game builds it.</summary>
    private static bool IsPlayable(string name)
    {
        var t = LiveTable.Create(new Seat(Hand: [name]), new Seat());
        return CardImplementation.IsPlayable(t.In(t.Alice, ZoneType.Hand, name), out _);
    }

    [Fact]
    public void EveryPlayableCardOfTheClass_IsProvenInAGame()
    {
        var inventory = Inventory();
        var unaccounted = inventory
            .Where(c => IsPlayable(c.Key)
                && !ProvenInAGame.Contains(c.Key))
            .Select(c => c.Key)
            .Order(StringComparer.Ordinal)
            .ToList();

        string.Join("; ", unaccounted).Should().BeEmpty(
            "a card that puts a creature onto the battlefield attacking does it through EntersAttacking with a real-game test, or is refused (UnimplementedCards.Lines or CastWayKeywords)");
        ProvenInAGame.Where(n => !inventory.ContainsKey(n) || !IsPlayable(n))
            .Should().BeEmpty("the list holds playable cards of the class only");
        var tests = Source("Majik.Core.Api.Tests", "DeckCardBehaviour", "PutAttackingInAGameTests.cs")
            + Source("Majik.Core.Api.Tests", "NinjutsuCardsInAGameTests.cs");
        ProvenInAGame.Where(n => !tests.Contains($"\"{n}\"", StringComparison.Ordinal))
            .Should().BeEmpty("each is played in PutAttackingInAGameTests or NinjutsuCardsInAGameTests");
    }

    /// <summary>The source side: a factory or binder for a card of the class
    /// calls the shared mechanism, and no card code splices into a combat any
    /// other way.</summary>
    [Fact]
    public void EveryFactoryOfTheClass_UsesTheOneMechanism()
    {
        var inventory = Inventory();
        var factories = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories"), "*.cs")
            .Select(f => (Name: Path.GetFileName(f), Code: Code(f)))
            .ToList();

        var offenders = new List<string>();
        foreach (var (card, text) in inventory)
        {
            if (OnlyByAWayToCast.IsMatch(text)) continue;
            offenders.AddRange(factories
                .Where(f => f.Code.Contains($"[CardName(\"{card}\")]", StringComparison.Ordinal))
                .Where(f => !Regex.IsMatch(f.Code, @"\bEntersAttacking\.|\bMobilizeHelper\.AttachTo\("))
                .Select(f => $"{card}: {f.Name}"));
        }
        offenders.Should().BeEmpty("\"put onto the battlefield attacking\" goes through EntersAttacking (CR 508.4)");

        var splices = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core", "CardData"), "*.cs", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(Code(f), @"\b(?:AddTappedAndAttackingToken|AddBlockingToken)\b"))
            .Select(Path.GetFileName)
            .ToList();
        splices.Should().BeEmpty("the game owns its combat (#4192): a splice into a combat of the caller's own reaches none");
    }

    /// <summary>A file without its comment lines.</summary>
    private static string Code(string path) =>
        string.Join("\n", File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string Source(params string[] parts) =>
        File.ReadAllText(Path.Combine([RepoRoot(), .. parts]));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries");
    }
}
