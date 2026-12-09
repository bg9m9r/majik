using Majik.TestSupport;
using Majik.Core.Api.Dtos;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3998 — an enters ability triggers at the event and resolves even if its
/// source has left the battlefield by then (CR 603.6a, 603.10; the ability
/// exists independently of its source, CR 113.7a). Every implemented
/// permanent with a "When this ... enters" ability is cast in a real game
/// twice: once as is, and once with the permanent returned to its owner's
/// hand by Alice's Boomerang, cast while its enters ability waits on the
/// stack (#4089: a real game action, not a test-only zone move). Both players
/// hold cards, have real cards in their libraries and in their graveyards, and
/// have a creature, an artifact and an enchantment, so an ability that
/// discards, mills, reveals, returns or exiles has something to act on. What
/// the ability does beyond the permanent itself must be the same both times.
/// <para>
/// The measured inventory is checked in as <c>enters-trigger-inventory.tsv</c>
/// (regenerate with <c>MAJIK_UPDATE_ENTERS_INVENTORY=1</c>). Verdicts: "kept"
/// (the same both times), "no-effect" (the ability changed nothing beyond the
/// permanent here), "duration" (an "until ... leaves the battlefield" effect,
/// which does nothing once its source is gone, CR 610.3c: measured, the board
/// is unchanged; "duration-exiled" fails, #4120), "unmeasured" (the
/// card was not cast, or Boomerang could not return it), "differs" and "lost". "lost" fails unless listed (shrink-only).
/// </para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class EntersTriggerLookBackInventoryTests
{
    private readonly ITestOutputHelper _out;
    public EntersTriggerLookBackInventoryTests(ITestOutputHelper output) => _out = output;

    /// <summary>Cards whose enters ability may still be lost when the
    /// permanent leaves at once. Shrink-only; each names its item.</summary>
    private static readonly Dictionary<string, string> LostAllowed = new(StringComparer.Ordinal)
    {
        ["Cursed Courtier"] = "correct: a Role token attached to a creature that has left is not created (CR 303.4i)",
        ["Gray Merchant of Asphodel"] = "correct: devotion is counted as it resolves, without the Merchant (CR 608.2h); the table has no other black permanent",
        ["Kessig Malcontents"] = "correct: the Humans you control are counted as it resolves (CR 608.2h)",
        ["Shaman of the Pack"] = "correct: the Elves you control are counted as it resolves (CR 608.2h)",
        ["Wicked Wolf"] = "correct: a fight with a creature that has left deals no damage (CR 701.12b)",
    };

    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Plains", "Island", "Island", "Island", "Island",
        "Swamp", "Swamp", "Swamp", "Swamp", "Mountain", "Mountain", "Mountain", "Mountain",
        "Forest", "Forest", "Forest", "Forest", "Wastes", "Wastes", "Wastes", "Wastes",
        // Room for an eight-mana card and Boomerang.
        "Island", "Island", "Wastes", "Wastes", "Wastes", "Wastes",
    ];

    /// <summary>Something on each side for an enters ability to act on.</summary>
    private static readonly string[] Board = ["Grizzly Bears", "Mind Stone", "Ghostly Prison"];

    /// <summary>Cards in hand (beyond Alice's card and her Boomerang), in each
    /// graveyard and on top of each library.</summary>
    private static readonly string[] Hand = ["Grizzly Bears", "Lightning Bolt", "Island"];
    private static readonly string[] Graveyard = ["Grizzly Bears", "Lightning Bolt", "Mind Stone", "Island"];
    private static readonly string[] Library =
        ["Grizzly Bears", "Lightning Bolt", "Mind Stone", "Island", "Ghostly Prison", "Grizzly Bears", "Swamp", "Counterspell"];

    private const string Bounce = "Boomerang";

    private static readonly Regex EntersSelf = new(
        @"^When(?:ever)?\s+(?:~|this\s+[a-z]+(?:\s+[a-z]+)?)\s+enters\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    public static IEnumerable<string> Candidates()
    {
        var repo = new EmbeddedCardRepository();
        return repo.Search(null, implementedOnly: true, limit: 100_000)
            .Where(e => !e.TypeLine.Contains("Instant", StringComparison.Ordinal)
                && !e.TypeLine.Contains("Sorcery", StringComparison.Ordinal)
                && !e.TypeLine.Contains("Land", StringComparison.Ordinal)
                && !e.Name.Contains("//", StringComparison.Ordinal)
                && e.OracleText is { } text
                && EntersSelf.IsMatch(SelfAsTilde(e.Name, text)))
            .Select(e => e.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal);
    }

    private static string SelfAsTilde(string name, string text)
    {
        var shortName = name.Split(',')[0];
        return text.Replace(name, "~").Replace(shortName, "~");
    }

    private static bool IsDuration(string name)
    {
        var text = new EmbeddedCardRepository().GetByName(name)?.OracleText ?? "";
        return Regex.IsMatch(SelfAsTilde(name, text), @"until\s+(?:~|this\s+[a-z]+)\s+leaves\s+the\s+battlefield", RegexOptions.IgnoreCase);
    }

    /// <summary>Everything a resolving ability can change, except the
    /// permanent itself.</summary>
    private static string Snapshot(LiveTable t, ICard self)
    {
        string Side(Player p)
        {
            string Names(ZoneType z) => string.Join(",", p.Zones.GetZone(z).GetCards()
                .Where(c => !ReferenceEquals(c, self) && c.Name != Bounce)
                .Select(c => c is Permanent perm && z == ZoneType.Battlefield
                    ? $"{c.Name}{string.Concat(perm.Counters.All.Where(kv => kv.Value > 0).Select(kv => $"[{kv.Key}{kv.Value}]"))}"
                    : c.Name)
                .OrderBy(n => n, StringComparer.Ordinal));
            var hand = p.Zones.Hand.GetCards().Count(c => !ReferenceEquals(c, self) && c.Name != Bounce);
            var library = p.Zones.Library.GetCards().Count();
            return $"life {p.LifeTotal}; hand {hand} {Names(ZoneType.Hand)}; library {library}; battlefield {Names(ZoneType.Battlefield)}; graveyard {Names(ZoneType.Graveyard)}; exile {Names(ZoneType.Exile)}";
        }
        return $"{Side(t.Alice)} | {Side(t.Bob)}";
    }

    private static async Task<(bool Cast, string Before, string After, string Problems)> Play(string name, bool leaveAtOnce)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [name, Bounce, .. Hand], Battlefield: [.. Lands, .. Board], Graveyard: Graveyard, Library: Library),
            new Seat(Hand: Hand, Battlefield: [.. Lands, .. Board], Graveyard: Graveyard, Library: Library));
        var card = t.In(t.Alice, ZoneType.Hand, name);
        var bounce = t.In(t.Alice, ZoneType.Hand, Bounce);
        string? before = null, after = null;
        var moved = false;

        var steps = t.InMain(
            () => { before = Snapshot(t, card); return LiveTable.Cast(card); },
            () => { after = Snapshot(t, card); return null; });
        GameCommand? Alice(PromptDto p)
        {
            if (leaveAtOnce && !moved && t.StackCount > 0
                && t.Facade.LiveStack.Top is ITriggeredAbility { Source: var source } && ReferenceEquals(source, card)
                && card.Zone == ZoneType.Battlefield)
            {
                // The permanent leaves while its enters ability waits on the
                // stack: Alice returns it to her hand with Boomerang.
                t.PreferTargets.Insert(0, card.InstanceId);
                moved = true;
                return LiveTable.Cast(bounce);
            }
            return steps(p);
        }

        await t.RunAsync(Alice);
        var left = !leaveAtOnce || (moved && bounce.Zone is not (ZoneType.Hand or ZoneType.Stack) && card.Zone != ZoneType.Battlefield);
        var cast = (leaveAtOnce || card.Zone != ZoneType.Hand) && after != null && left;
        return (cast, before ?? "", after ?? "", string.Join(" / ", t.Problems).Replace('\t', ' ').Replace('\n', ' '));
    }

    [Fact]
    public async Task EveryEntersAbility_ResolvesTheSame_WhenItsPermanentHasLeft()
    {
        var rows = new List<string>();
        var lost = new List<string>();
        var exiledForGood = new List<string>();
        var played = await GuardSweep.SelectAsync(Candidates(), async name =>
            (name, stays: await Play(name, leaveAtOnce: false), leaves: await Play(name, leaveAtOnce: true)));
        foreach (var (name, stays, leaves) in played)
        {
            var verdict =
                !stays.Cast || !leaves.Cast ? "unmeasured"
                : stays.After == stays.Before ? "no-effect"
                : leaves.After == stays.After ? "kept"
                // CR 610.3c — an "until this leaves" exile whose source has
                // left exiles nothing: the board is as it was (#4120).
                : IsDuration(name) ? (leaves.After == leaves.Before ? "duration" : "duration-exiled")
                : leaves.After == leaves.Before ? "lost"
                : "differs";
            rows.Add($"{name}\t{verdict}");
            if (verdict == "lost") lost.Add(name);
            if (verdict == "duration-exiled") exiledForGood.Add(name);
            if (verdict is "lost" or "differs" or "duration-exiled")
                _out.WriteLine($"{name}: {verdict}\n  stays:  {stays.After}\n  leaves: {leaves.After}\n  before: {stays.Before}{(leaves.Problems.Length > 0 ? "\n  problems: " + leaves.Problems : "")}");
        }

        var path = Path.Combine(TestsRoot(), "DeckCardBehaviour", "enters-trigger-inventory.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_ENTERS_INVENTORY") == "1")
            File.WriteAllLines(path, new[] { "# card\tverdict (#3998; MAJIK_UPDATE_ENTERS_INVENTORY=1)" }.Concat(rows));

        _out.WriteLine(string.Join("\n", rows.GroupBy(r => r.Split('\t')[1]).Select(g => $"{g.Key}: {g.Count()}")));
        rows.Should().NotBeEmpty();
        lost.Except(LostAllowed.Keys).Should().BeEmpty(
            "an enters ability resolves even if its source has left the battlefield (CR 603.6a, 603.10)");
        LostAllowed.Keys.Except(lost).Should().BeEmpty("a listed card is fixed: remove its entry");
        exiledForGood.Should().BeEmpty(
            "an \"until this leaves the battlefield\" exile whose source has left exiles nothing (CR 610.3c, #4120)");
        File.ReadAllLines(path).Where(l => l.Length > 0 && !l.StartsWith('#')).Should().Equal(rows,
            $"the checked-in inventory is what the cards do; {GeneratedTables.HowToRegenerate("enters")}");
    }

    private static string TestsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Api.Tests.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.Core.Api.Tests project root not found");
    }
}
