using Majik.TestSupport;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4005 — every implemented instant or sorcery in the pool whose text is an
/// unqualified "all" / "each" effect on permanents (destroy all, exile all,
/// return all ... to their owners' hands, damage to each creature, all / each
/// creature gets -N/-N), cast in a real game with the same permanents on
/// both sides. Such an effect selects from the whole battlefield, whoever
/// controls each permanent (CR 109.2, 110.1), so what it does to the
/// caster's permanents it does to the opponent's.
/// <para>
/// The measured inventory is checked in as <c>sweeper-inventory.tsv</c>
/// (regenerate with <c>MAJIK_UPDATE_SWEEPER_INVENTORY=1</c>): one row per
/// card with what it changed on each side. A card that changes the caster's
/// side and not the opponent's fails unless it is on the shrink-only
/// <see cref="CasterOnlyAllowed"/> list (each entry a filed item).
/// </para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class SweeperInventoryInAGameTests
{
    private readonly ITestOutputHelper _out;
    public SweeperInventoryInAGameTests(ITestOutputHelper output) => _out = output;

    /// <summary>Sweepers still allowed to hit only their caster's side.
    /// Shrink-only; each entry names its item.</summary>
    private static readonly Dictionary<string, string> CasterOnlyAllowed = new(StringComparer.Ordinal);

    private static readonly Regex Sweep = new(
        @"\b(?:destroy|exile)\s+all\b"
        + @"|\breturn\s+all\b[^.]*\bto\s+(?:their|its)\s+owners?'?\s+hands?"
        + @"|\bdamage\s+to\s+each\s+(?:other\s+)?(?:[\w-]+\s+)?creature"
        + @"|\ball\s+(?:other\s+)?(?:[\w-]+\s+)?creatures\s+get\s+-"
        + @"|\beach\s+(?:other\s+)?(?:[\w-]+\s+)?creature\s+gets\s+-"
        + @"|\bcounters?\s+on\s+each\s+(?:other\s+)?creature\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Text that limits an "all"/"each" to one player's permanents,
    /// or aims it away from the battlefield: not this class.</summary>
    private static readonly Regex Qualified = new(
        @"you\s+control|you\s+don't\s+control|opponents?\s+controls?|player\s+controls|that\s+player|defending\s+player"
        + @"|graveyard|librar|hand\b(?![^.]*owners?'?\s+hands?)|target\s+(?:player|opponent)|blocking|attacking|tapped\s+creatures|you\s+own",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The same permanents on both sides: two creatures of
    /// different sizes, an artifact creature, an artifact and an enchantment,
    /// on top of the lands each side has (the caster pays from its own).</summary>
    private static readonly string[] Board =
        ["Grizzly Bears", "Hill Giant", "Ornithopter", "Hazoret the Fervent", "Mind Stone", "Ghostly Prison"];

    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Island", "Island", "Island", "Swamp", "Swamp", "Swamp",
        "Mountain", "Mountain", "Mountain", "Forest", "Forest", "Forest", "Wastes", "Wastes",
    ];

    public static IEnumerable<string> Sweepers() => SweepersMatching(qualifiedToo: false);

    /// <summary>Every implemented instant or sorcery sweeper, including the
    /// ones scoped to a player's creatures (the transformed-planeswalker guard
    /// places one on each side, so either scope finds one).</summary>
    public static IEnumerable<string> AnySweepers() => SweepersMatching(qualifiedToo: true);

    private static IEnumerable<string> SweepersMatching(bool qualifiedToo)
    {
        var repo = new EmbeddedCardRepository();
        return repo.Search(null, implementedOnly: true, limit: 100_000)
            .Where(e => (e.TypeLine.Contains("Instant", StringComparison.Ordinal) || e.TypeLine.Contains("Sorcery", StringComparison.Ordinal))
                && !e.TypeLine.Contains("//", StringComparison.Ordinal)
                && e.OracleText is { } text
                && Sentences(text).Any(s => Sweep.IsMatch(s) && (qualifiedToo || !Qualified.IsMatch(s))))
            .Select(e => e.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal);
    }

    private static IEnumerable<string> Sentences(string text) =>
        text.Split(['.', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private sealed record Side(string Changes, int Count);

    private static string State(ICard c) => c is Permanent p
        ? $"{c.Zone}|{(p as Creature)?.Damage}|{(p as Creature)?.Power}/{(p as Creature)?.Toughness}|{string.Join(",", p.Counters.All.Where(kv => kv.Value > 0).Select(kv => $"{kv.Key}{kv.Value}"))}"
        : c.Zone.ToString();

    private static async Task<(bool Cast, Side Alice, Side Bob, string Problems)> Play(string name)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [name], Battlefield: [.. Lands, .. Board]),
            new Seat(Battlefield: [.. Lands, .. Board]));
        var spell = t.In(t.Alice, ZoneType.Hand, name);
        t.XAnswer = 2;
        var watched = new[] { t.Alice, t.Bob }.ToDictionary(p => p,
            p => p.Zones.Battlefield.GetCards().Where(c => Board.Contains(c.Name) || c is Land).ToList());
        var before = watched.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(c => c, State));
        Dictionary<Majik.Core.Players.Player, Dictionary<ICard, string>>? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(spell, x: 2),
            () => { after = watched.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(c => c, State)); return null; }));
        after ??= watched.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(c => c, State));

        Side Of(Majik.Core.Players.Player p)
        {
            var changed = before[p].Where(kv => after[p][kv.Key] != kv.Value).Select(kv => kv.Key.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
            return new Side(string.Join("+", changed), changed.Count);
        }
        var cast = spell.Zone != ZoneType.Hand;
        return (cast, Of(t.Alice), Of(t.Bob), string.Join(" / ", t.Problems).Replace('\t', ' ').Replace('\n', ' '));
    }

    private static string Verdict(bool cast, Side a, Side b) =>
        !cast ? "not-cast"
        : a.Count == 0 && b.Count == 0 ? "none"
        : b.Count == 0 ? "caster-only"
        : a.Count == 0 ? "opponent-only"
        : a.Changes == b.Changes ? "both" : "both-differently";

    [Fact]
    public async Task EveryUnqualifiedSweeper_HitsBothSidesOfTheBattlefield()
    {
        var rows = new List<string>();
        var casterOnly = new List<string>();
        foreach (var name in Sweepers())
        {
            var (cast, a, b, problems) = await Play(name);
            var verdict = Verdict(cast, a, b);
            rows.Add($"{name}\t{verdict}\t{a.Changes}\t{b.Changes}");
            if (verdict == "caster-only") casterOnly.Add(name);
            _out.WriteLine($"{name}: {verdict} | caster: {a.Changes} | opponent: {b.Changes}{(problems.Length > 0 ? " | " + problems : "")}");
        }

        var path = Path.Combine(TestsRoot(), "DeckCardBehaviour", "sweeper-inventory.tsv");
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_SWEEPER_INVENTORY") == "1")
        {
            File.WriteAllLines(path, new[] { "# card\tverdict\tcaster's side changed\topponent's side changed (#4005; MAJIK_UPDATE_SWEEPER_INVENTORY=1)" }.Concat(rows));
        }

        rows.Should().NotBeEmpty();
        casterOnly.Except(CasterOnlyAllowed.Keys).Should().BeEmpty(
            "an unqualified all/each effect selects from every player's battlefield (#4005)");
        CasterOnlyAllowed.Keys.Except(casterOnly).Should().BeEmpty("a listed sweeper is fixed: remove its entry");
        File.ReadAllLines(path).Where(l => l.Length > 0 && !l.StartsWith('#')).Should().Equal(rows,
            $"the checked-in inventory is what the cards do; {GeneratedTables.HowToRegenerate("sweepers")}");
    }

    /// <summary>
    /// #3685 — a creature card with its planeswalker back face up is not a
    /// creature (CR 712.8e), though its object is the front face's class. No
    /// sweeper may touch it unless its text names planeswalkers or every
    /// (nonland) permanent.
    /// </summary>
    [Fact]
    public async Task EverySweeper_LeavesATransformedPlaneswalker_UnlessItNamesOne()
    {
        var repo = new EmbeddedCardRepository();
        var touched = new List<string>();
        foreach (var name in AnySweepers())
        {
            var text = repo.GetByName(name)!.OracleText!;
            if (Regex.IsMatch(text, @"planeswalker|(?:destroy|exile)\s+all\s+(?:nonland\s+)?permanents", RegexOptions.IgnoreCase))
                continue;
            var t = LiveTable.Create(
                new Seat(Hand: [name], Battlefield: Lands, Library: ["Ajani, Nacatl Pariah"]),
                new Seat(Battlefield: Lands, Library: ["Ajani, Nacatl Pariah"]));
            var walkers = new[] { t.Alice, t.Bob }.Select(p =>
            {
                var card = (Card)t.In(p, ZoneType.Library, "Ajani, Nacatl Pariah");
                p.Zones.Library.RemoveCard(card);
                card.MdfcState!.TurnBackFaceUpToEnter();
                StartingPosition.Put(t.Facade, p, card, ZoneType.Battlefield);
                return (Permanent)card;
            }).ToList();
            var spell = t.In(t.Alice, ZoneType.Hand, name);
            t.XAnswer = 2;
            var after = "";

            string Now() => string.Join(" ", walkers.Select(w => $"{w.Zone}:{w.GetEffectiveLoyalty()}"));
            await t.RunAsync(t.InMain(
                () => LiveTable.Cast(spell, x: 2),
                () => { after = Now(); return null; }));
            if (after.Length == 0) after = Now();

            if (after != "Battlefield:3 Battlefield:3") touched.Add($"{name}: {after}");
        }

        touched.Should().BeEmpty("a planeswalker that is not a creature is not one of \"each creature\"");
    }

    private static string TestsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Api.Tests.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.Core.Api.Tests project root not found");
    }
}
