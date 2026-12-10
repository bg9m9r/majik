using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4050 guard: "[this permanent] enters with N [kind] counters on it" is a
/// replacement effect (CR 122.6, 614.1c): the permanent is already carrying the
/// counters as it lands, and no player gets priority while it has none. An
/// enters trigger is not the same thing: it leaves a window in which Chalice of
/// the Void has no counter, and a 0/0 would die to state-based actions
/// (CR 704.5f) before the trigger resolved.
/// <para>Every implemented card whose oracle text says it "enters [tapped] with
/// ... counter(s)" is built the way a real game builds it (deck shell, the
/// game's card builder), its cast is stamped (X = 2, cast from hand, two
/// colours of mana spent) and it is moved from the stack onto the battlefield through the
/// game's zone service. With no trigger resolved, it must already carry the
/// printed counters. Cards whose count depends on something else are listed in
/// <see cref="Conditional"/> (and must enter with none here), and cards whose
/// clause is about another permanent in <see cref="OtherPermanents"/>, each
/// with the reason; both lists are exact.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class EntersWithCountersGuardTests
{
    private readonly ITestOutputHelper _out;
    public EntersWithCountersGuardTests(ITestOutputHelper output) => _out = output;

    private static readonly EmbeddedCardRepository Repo = new();

    // "<this> enters [tapped] [and] with <n> <kind> counter(s) [on it]" — the
    // clause a card prints about itself (reminder text included: Sunburst,
    // Vanishing, Impending).
    private static readonly Regex Clause = new(
        @"\benters\s+(?:the\s+battlefield\s+)?(?:tapped\s+)?(?:and\s+)?with\s+(?<n>an?|one|two|three|four|five|six|seven|eight|nine|ten|X|\d+)\s+(?<additional>additional\s+)?(?<kind>[+-]1/[+-]1|\w+)\s+counters?\b(?<rest>[^.]*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Cards that print the clause with a count that depends on
    /// something else. In this test's position (no other permanents, nothing
    /// died, no damage dealt, nothing exiled, no kicker or impending cost paid)
    /// the condition is unmet, so each enters with none: no binder may give
    /// them the counters unconditionally. Each condition is proved by the
    /// card's own tests. Exact: a card that leaves the inventory must leave the
    /// list.</summary>
    private static readonly IReadOnlyDictionary<string, string> Conditional = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Avatar of the Resolute"] = "for each other creature you control with a +1/+1 counter",
        ["Banner of Kinship"] = "for each creature you control of the chosen type (CR 614.12)",
        ["Murktide Regent"] = "for each instant and sorcery card exiled with it (delve); still a trigger, refused (#4424)",
        ["Bloodrage Vampire"] = "Bloodthirst: only if an opponent was dealt damage this turn (CR 702.54a)",
        ["Gorehorn Minotaurs"] = "Bloodthirst: only if an opponent was dealt damage this turn (CR 702.54a)",
        ["Cackling Slasher"] = "only if a creature died this turn",
        ["Narnam Renegade"] = "Revolt: only if a permanent you controlled left the battlefield this turn",
        ["Everflowing Chalice"] = "for each time it was kicked (CR 702.33d)",
        ["Golgari Grave-Troll"] = "for each creature card in your graveyard; wired only in an overload no game calls, refused (#4796)",
        ["Mimeoplasm, Revered One"] = "three for each creature card exiled as it enters",
        ["Overlord of the Balemurk"] = "Impending: only if cast for its impending cost (CR 702.176a)",
        ["Overlord of the Boilerbilges"] = "Impending: only if cast for its impending cost (CR 702.176a)",
        ["Overlord of the Floodpits"] = "Impending: only if cast for its impending cost (CR 702.176a)",
        ["Overlord of the Hauntwoods"] = "Impending: only if cast for its impending cost (CR 702.176a)",
        ["Overlord of the Mistmoors"] = "Impending: only if cast for its impending cost (CR 702.176a)",
    };

    /// <summary>Cards whose clause is about another permanent entering ("an
    /// additional counter" on a creature or a returned card): not this card's
    /// own entry. Exact.</summary>
    private static readonly IReadOnlyDictionary<string, string> OtherPermanents = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Grumgully, the Generous"] = "each other non-Human creature you control enters with an additional counter",
        ["Metallic Mimic"] = "each other creature of the chosen type enters with an additional counter",
        ["Semester's End"] = "a returned card enters with an additional counter",
        ["Recommission"] = "the returned card enters with an additional counter",
        ["Spark Double"] = "the copy enters with an additional counter (CR 707.9)",
    };

    private static readonly string[] Words = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

    private const int CastX = 2;
    private static readonly ManaColor[] SpentColors = [ManaColor.White, ManaColor.Blue];

    private sealed record Expected(string Name, CounterType Kind, int Count, bool Tapped);

    private static CounterType KindOf(string word) => word switch
    {
        "+1/+1" => CounterType.PlusOnePlusOne,
        "-1/-1" => CounterType.MinusOneMinusOne,
        _ => new CounterType(char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()),
    };

    private static int CountOf(string n, bool sunburst)
    {
        if (sunburst) return SpentColors.Length;
        if (n.Equals("X", StringComparison.OrdinalIgnoreCase)) return CastX;
        if (n.Equals("a", StringComparison.OrdinalIgnoreCase) || n.Equals("an", StringComparison.OrdinalIgnoreCase)) return 1;
        var i = Array.FindIndex(Words, w => w.Equals(n, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? i : int.Parse(n);
    }

    /// <summary>Implemented cards printing the clause (name -> the clause).</summary>
    private static SortedDictionary<string, Match> Inventory()
    {
        var found = new SortedDictionary<string, Match>(StringComparer.Ordinal);
        foreach (var name in ImplementedCardNames.All)
        {
            var text = Repo.GetByName(name)?.OracleText;
            if (string.IsNullOrEmpty(text)) continue;
            var m = Clause.Match(text);
            if (m.Success) found[name] = m;
        }
        return found;
    }

    private static Expected ExpectedFor(string name, Match m)
    {
        var text = Repo.GetByName(name)!.OracleText!;
        var sunburst = Regex.IsMatch(text, @"^Sunburst\b", RegexOptions.Multiline);
        // CR 702.44a — sunburst: +1/+1 counters on a creature, charge counters otherwise.
        var kind = sunburst
            ? (Repo.GetByName(name)!.TypeLine!.Contains("Creature", StringComparison.Ordinal) ? CounterType.PlusOnePlusOne : CounterType.Charge)
            : KindOf(m.Groups["kind"].Value);
        return new Expected(name, kind, CountOf(m.Groups["n"].Value, sunburst), m.Value.Contains(" tapped ", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Builds the card as a real game does, stamps its cast and moves it
    /// from the stack onto the battlefield through the game's zone service; returns
    /// its counters of the kind at once (no trigger resolved, no priority).</summary>
    private static (int Counters, bool Tapped) CountersAsItEnters(Expected e, string[]? battlefield = null,
        List<(CounterType Type, int Amount)>? announced = null)
    {
        var t = LiveTable.Create(new Seat(Hand: [e.Name], Battlefield: battlefield), new Seat());
        var card = (Card)t.In(t.Alice, ZoneType.Hand, e.Name);
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CounterAddedEvent>(x =>
        {
            if (ReferenceEquals(x.Target, card)) announced?.Add((x.CounterType, x.Amount));
        });
        card.SetPendingCastX(CastX);
        card.SetWasCast(true);
        card.SetWasCastFromHand(true);
        card.SetPendingCastColors(SpentColors);
        // The spell resolving: it enters from the stack (CR 608.3).
        StartingPosition.Put(t.Facade, t.Alice, card, ZoneType.Stack);
        // What the entry registers is this game's (#4509), not the next game's:
        // a lock left on the battlefield (Karn, the Great Creator's) stays here.
        using var scope = t.Facade.Game.EnterScope();
        t.Facade.Zones.MoveCard(card, ZoneType.Stack, ZoneType.Battlefield, t.Alice);
        card.Zone.Should().Be(ZoneType.Battlefield, $"{e.Name} was moved onto the battlefield");
        var permanent = (Permanent)card;
        return (permanent.Counters.Count(e.Kind), permanent.IsTapped);
    }

    [Fact]
    public void EveryCard_ThatEntersWithCounters_HasThemAsItEnters_NotFromATrigger()
    {
        var inventory = Inventory();
        inventory.Should().NotBeEmpty();

        var failures = new List<string>();
        var otherShapesThatPass = new List<string>();
        foreach (var (name, m) in inventory)
        {
            if (OtherPermanents.ContainsKey(name)) continue;
            var e = ExpectedFor(name, m);
            if (Conditional.ContainsKey(name)) e = e with { Count = 0 };
            int got;
            bool tapped;
            try { (got, tapped) = CountersAsItEnters(e); }
            catch (Exception ex) { (got, tapped) = (-1, false); _out.WriteLine($"{name}: threw {ex.GetType().Name}: {ex.Message}"); }
            _out.WriteLine($"{name}: expected {e.Count} {e.Kind.Name}{(e.Tapped ? ", tapped" : "")}, got {got}{(tapped ? ", tapped" : "")}");
            if (got != e.Count) failures.Add($"{name}: expected {e.Count} {e.Kind.Name} counter(s) as it enters, had {got}");
            if (e.Tapped && !tapped) failures.Add($"{name}: enters tapped with its counters (CR 614.1c), entered untapped");
        }

        failures.Should().BeEmpty(
            "\"enters with N counters\" is a replacement: the permanent enters with them and no player gets priority while it has none (CR 122.6, 614.1c)");
        Conditional.Keys.Concat(OtherPermanents.Keys).Except(inventory.Keys).Should().BeEmpty(
            "a listed card no longer prints the clause or is not implemented: remove it (the lists are exact)");
    }

    /// <summary>
    /// #4425 guard: the counters a permanent enters with are "put" on it
    /// (CR 122.6), so every counter-placement replacement sees them
    /// (CR 614.12). With Doubling Season on its controller's battlefield, every
    /// card in the inventory enters with twice its printed count, of every
    /// kind. A card whose entry counters were placed outside
    /// <see cref="Majik.Core.Services.EntryCounters"/> would enter with the
    /// printed count.
    /// </summary>
    [Fact]
    public void EveryCard_ThatEntersWithCounters_HasThemDoubled_ByDoublingSeason()
    {
        var failures = new List<string>();
        foreach (var (name, m) in Inventory())
        {
            if (OtherPermanents.ContainsKey(name) || Conditional.ContainsKey(name)) continue;
            var e = ExpectedFor(name, m);
            int got;
            try { (got, _) = CountersAsItEnters(e, ["Doubling Season"]); }
            catch (Exception ex) { got = -1; _out.WriteLine($"{name}: threw {ex.GetType().Name}: {ex.Message}"); }
            _out.WriteLine($"{name}: expected {2 * e.Count} {e.Kind.Name}, got {got}");
            if (got != 2 * e.Count) failures.Add($"{name}: expected {2 * e.Count} {e.Kind.Name} counter(s) with Doubling Season, had {got}");
        }
        failures.Should().BeEmpty(
            "entry counters go through the counter-placement replacements (CR 122.6, 614.12)");
    }

    /// <summary>
    /// #4429 guard: entry counters are "put" on the permanent (CR 122.6), so
    /// each card in the inventory announces them with one
    /// <see cref="Majik.Core.Events.CounterAddedEvent"/> per kind, carrying the
    /// number it entered with, for "counters are put on" abilities.
    /// </summary>
    [Fact]
    public void EveryCard_ThatEntersWithCounters_AnnouncesThemAsPutOnIt()
    {
        var failures = new List<string>();
        foreach (var (name, m) in Inventory())
        {
            if (OtherPermanents.ContainsKey(name) || Conditional.ContainsKey(name)) continue;
            var e = ExpectedFor(name, m);
            var announced = new List<(CounterType Type, int Amount)>();
            try { CountersAsItEnters(e, announced: announced); }
            catch (Exception ex) { _out.WriteLine($"{name}: threw {ex.GetType().Name}: {ex.Message}"); }
            var got = string.Join(", ", announced.Select(a => $"{a.Amount} {a.Type.Name}"));
            var want = e.Count > 0 ? $"{e.Count} {e.Kind.Name}" : "";
            if (got != want) failures.Add($"{name}: expected [{want}] announced, got [{got}]");
        }
        failures.Should().BeEmpty("\"counters are put on\" abilities see entry counters (CR 122.6, 603.2)");
    }

    /// <summary>
    /// #4427 guard: "enters with loyalty counters equal to its printed
    /// loyalty" is every planeswalker's intrinsic ability (CR 306.5b). Every
    /// implemented planeswalker moved onto the battlefield carries its printed
    /// loyalty as counters, and twice that with Doubling Season (CR 614.12),
    /// announced once as put on it (CR 122.6).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPlaneswalker_EntersWithItsPrintedLoyaltyCounters_ThroughTheReplacements(bool doubled)
    {
        var inventory = ImplementedCardNames.All
            .Select(name => (Name: name, Entity: Repo.GetByName(name)))
            .Where(c => c.Entity?.Loyalty is > 0
                && c.Entity.TypeLine!.Split("//")[0].Contains("Planeswalker", StringComparison.Ordinal))
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        inventory.Should().NotBeEmpty();

        var failures = new List<string>();
        foreach (var (name, entity) in inventory)
        {
            var printed = entity!.Loyalty!.Value * (doubled ? 2 : 1);
            var e = new Expected(name, CounterType.Loyalty, printed, Tapped: false);
            int got;
            var announced = new List<(CounterType Type, int Amount)>();
            try { (got, _) = CountersAsItEnters(e, doubled ? ["Doubling Season"] : null, announced); }
            catch (Exception ex) { got = -1; _out.WriteLine($"{name}: threw {ex.GetType().Name}: {ex.Message}"); }
            if (got != printed) failures.Add($"{name}: expected {printed} loyalty counter(s) as it enters, had {got}");
            if (!announced.SequenceEqual([(CounterType.Loyalty, printed)]))
                failures.Add($"{name}: expected one announcement of {printed}, got [{string.Join(", ", announced.Select(a => $"{a.Amount} {a.Type.Name}"))}]");
        }
        _out.WriteLine($"{inventory.Count} planeswalkers");
        failures.Should().BeEmpty("a planeswalker's starting loyalty is put on through EntryCounters (CR 306.5b, 122.6)");
    }

    /// <summary>
    /// #4427 — the files that add loyalty or defense counters themselves, none
    /// of them as a permanent enters. Exact: a new one belongs in
    /// <c>EntryCounters</c> (an entry) or <c>CountersService</c> (an effect).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> LoyaltyOrDefenseAddedElsewhere =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LoyaltyAbility.cs"] = "pays a +N loyalty cost",
            ["SagaState.cs"] = "lore counters, kept under the loyalty name: the turn-based action (CR 714.3b)",
            ["BattleState.cs"] = "defense counters of a state no game attaches (#3976)",
            ["CardDefRuntime.cs"] = "an effect puts a loyalty counter on a permanent",
            ["Permanent.cs"] = "AddTransientLoyalty: pays a +N cost of a flipped planeswalker face",
        };

    [Fact]
    public void LoyaltyAndDefenseCounters_AreAddedOnEntry_OnlyByEntryCounters()
    {
        // The bag itself or the counter funnel (#4618).
        var direct = new Regex(@"(?:Counters\.Add\(|CountersService\.Add\([^,]+,)\s*(?:[\w.]*CounterType\.(?:Loyalty|Defense)\b|DefenseCounter\b)|\.Add(?:Transient)?Loyalty\(");
        var found = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && Path.GetFileName(f) != "EntryCounters.cs")
            .Where(f => File.ReadAllLines(f).Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && direct.IsMatch(l)))
            .Select(f => Path.GetFileName(f))
            .ToList();
        found.Should().BeEquivalentTo(LoyaltyOrDefenseAddedElsewhere.Keys,
            "a permanent's entry counters are put on only by EntryCounters (CR 306.5b, 310.4b, 614.12)");
    }

    /// <summary>
    /// #4425 guard, source side: the amounts an entering permanent carries on
    /// its <see cref="Majik.Core.Effects.ZoneMoveIntent"/> are put on it only by
    /// <c>EntryCounters</c> (through the counter-placement replacements), and
    /// the zone service's commit adds no counters itself.
    /// </summary>
    [Fact]
    public void EntryCounters_ArePlacedOnlyThroughTheReplacementPipeline()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        static string Code(string file) => string.Join("\n",
            File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            if (Path.GetFileName(file) == "EntryCounters.cs") continue;
            var code = Code(file);
            // Reading the entry amounts into a placement anywhere else.
            if (Regex.IsMatch(code, @"Counters\.Add\([^;]*(?:PlusOneCountersOnEnter|CountersOnEnter)"))
                offenders.Add($"{Path.GetFileName(file)}: places an entry amount directly");
            if (Path.GetFileName(file) == "ZoneService.cs" && Regex.IsMatch(code, @"\.Counters\.Add\("))
                offenders.Add("ZoneService.cs: adds counters in a move instead of EntryCounters.Place");
        }
        offenders.Should().BeEmpty("entry counters are put on through the counter-placement replacements (CR 122.6, 614.12, 616.1)");
        Code(Path.Combine(core, "Services", "ZoneService.cs")).Should().Contain("EntryCounters.Place(",
            "the commit puts entry counters on through the pipeline");
    }

    /// <summary>
    /// #4429 guard, source side: "counters were put on" has two publishers,
    /// <c>CountersService.Add</c> (counters put on a permanent) and the zone
    /// service's commit (counters it enters with, which only
    /// <c>EntryCounters.Place</c> puts there). Any other publisher or caller
    /// would announce a placement twice or leave one unannounced.
    /// </summary>
    [Fact]
    public void CounterAddedEvent_IsPublishedOnlyByTheTwoPlacementPaths()
    {
        var root = RepoRoot();
        var sources = new[] { "Majik.Core", "Majik.Core.Api" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj"))
            .Select(f => (Name: Path.GetFileName(f), Code: string.Join("\n",
                File.ReadAllLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))))
            .ToList();
        IEnumerable<string> Using(string pattern) =>
            sources.Where(s => Regex.IsMatch(s.Code, pattern)).Select(s => s.Name);

        Using(@"new\s+(?:[\w.]+\.)?CounterAddedEvent\b").Should().BeEquivalentTo("CountersService.cs", "ZoneService.cs");
        Using(@"\bEntryCounters\.Place\(").Should().BeEquivalentTo("ZoneService.cs");
    }

    /// <summary>Cards still adding their counters in an enters trigger, each
    /// refused (<see cref="UnimplementedCards.Lines"/>) with the item that fixes
    /// it. Shrink-only: a listed card that no longer does so must leave.</summary>
    private static readonly IReadOnlyDictionary<string, int> StillATrigger = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Golgari Grave-Troll"] = 4796,
        ["Mimeoplasm, Revered One"] = 4411,
        ["Murktide Regent"] = 4424,
    };

    // A trigger condition on the card's own entry, in code (not a comment).
    private static readonly Regex EntersTrigger = new(@"OnEnterBattlefieldSelf\(|EventTriggerCondition<CardMovedEvent>", RegexOptions.Compiled);

    /// <summary>The same class from the source side: the factory of no card in
    /// the inventory keeps an enters trigger that adds the clause's kind of
    /// counter (it would add them a second time after the replacement, and is
    /// the shape that left the window, CR 603.3 vs 614.1c).</summary>
    [Fact]
    public void NoFactory_OfACardThatEntersWithCounters_AddsThemInAnEntersTrigger()
    {
        var factories = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories"), "*.cs")
            .Append(Path.Combine(RepoRoot(), "Majik.Core", "Keywords", "SunburstFactory.cs"))
            .Select(f => (File: f, Code: string.Join("\n", File.ReadAllLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))))
            .ToList();
        var offenders = new List<string>();
        foreach (var (name, m) in Inventory())
        {
            if (OtherPermanents.ContainsKey(name)) continue;
            var e = ExpectedFor(name, m);
            var kind = e.Kind == CounterType.PlusOnePlusOne ? "PlusOnePlusOne"
                : e.Kind == CounterType.MinusOneMinusOne ? "MinusOneMinusOne" : e.Kind.Name;
            var adds = new Regex(@"(?:\.Counters\.Add\(|CountersService\.Add\(\s*\w+\s*,)\s*(?:[\w.]+\.)?CounterType\." + kind + @"\b");
            foreach (var (file, code) in factories.Where(f => f.Code.Contains($"[CardName(\"{name}\")]", StringComparison.Ordinal)
                                                          || f.File.EndsWith("SunburstFactory.cs", StringComparison.Ordinal) && Regex.IsMatch(Repo.GetByName(name)!.OracleText!, @"^Sunburst\b", RegexOptions.Multiline)))
            {
                if (EntersTrigger.IsMatch(code) && adds.IsMatch(code)) offenders.Add($"{name}: {Path.GetFileName(file)}");
            }
        }
        var listed = StillATrigger.Keys.Select(n => offenders.FirstOrDefault(o => o.StartsWith(n + ":", StringComparison.Ordinal)) ?? n).ToList();
        offenders.Except(listed).Should().BeEmpty("\"enters with N counters\" comes from the replacement EntersWithCountersBinder registers (CR 122.6, 614.1c), never an enters trigger");
        StillATrigger.Keys.Where(n => !offenders.Any(o => o.StartsWith(n + ":", StringComparison.Ordinal))).Should().BeEmpty(
            "a listed card no longer adds its counters in a trigger: remove it from the list (shrink-only) and from the refusals");
        StillATrigger.Should().OnlyContain(kv => UnimplementedCards.Lines.ContainsKey(kv.Key) && UnimplementedCards.Lines[kv.Key].Issue == kv.Value,
            "a card that still adds its counters in a trigger is refused until its item is fixed");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries");
    }
}
