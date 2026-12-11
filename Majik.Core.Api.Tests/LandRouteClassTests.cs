using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3981 — every implemented land does what it prints in a real game, built one
/// way: its text bound by the oracle binders, or its definition (factory) when
/// its text alone would leave a printed line dead
/// (<see cref="LandsBuiltByDefinition"/>). No third outcome.
/// <para>
/// The inventory is read from the card data: every implemented single-faced
/// card with Land in its type line. Each printed line (reminder text aside) is
/// read as a mana ability, an activated ability, a triggered ability, an "as it
/// enters" line, a keyword or a static line, and the permanent the game builds
/// must carry an ability for each mana, activated and triggered line. A land
/// that prints "This land enters tapped." must enter tapped when played.
/// Exceptions are listed with their reason and only shrink.
/// </para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class LandRouteClassTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Shrink-only: lands whose printed lines are not all on the permanent in a game.</summary>
    private static readonly Dictionary<string, string> LinesNotBound = new(StringComparer.Ordinal)
    {
    };

    /// <summary>Shrink-only: lands printing an unconditional "enters tapped" that enter untapped.</summary>
    private static readonly Dictionary<string, string> EntersUntappedDespiteText = new(StringComparer.Ordinal)
    {
    };

    /// <summary>Lands whose implementation carries a triggered ability for a
    /// printed rule that is not a triggered ability, with the rule. Not a
    /// duplicate of a printed trigger.</summary>
    private static readonly Dictionary<string, string> TriggersForPrintedRules = new(StringComparer.Ordinal)
    {
        ["Blast Zone"] = "\"This land enters with a charge counter on it.\"",
        ["Gemstone Mine"] = "\"If there are no mining counters on this land, sacrifice it.\" (the mana ability's rider)",
    };

    /// <summary>Restricted targets the central target service reads from the
    /// request's description (its characteristic, subtype and supertype
    /// riders), each proven by
    /// <see cref="ARestrictionReadFromTheDescription_OffersOnlyWhatItNames"/>.
    /// A restriction not listed here needs the ability's own gatherer.</summary>
    public static readonly HashSet<string> RestrictionsReadFromTheDescription = new(StringComparer.Ordinal)
    {
        "target creature with power 2 or less",
        "target Assembly-Worker creature",
        "target 1/1 creature",
        "target legendary creature",
        "target attacking creature",
    };

    public enum LineKind { Mana, Activated, Triggered, AsItEnters, Keyword, Static }

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);
    private static readonly Regex AbilityWord = new(@"^[A-Z][\w' ]+ — ", RegexOptions.CultureInvariant);
    private static readonly Regex Keyword = new(
        @"^(?:cycling|basic landcycling|\w+cycling|indestructible|flash|exalted|devoid)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CostColon = new(@"^([^:""]+):\s*(.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex CostWords = new(@"\{|Sacrifice|Pay|Discard|Remove|Exile|Tap", RegexOptions.CultureInvariant);
    private static readonly Regex AddsMana = new(@"^(?:Choose a color\. )?Add\b", RegexOptions.CultureInvariant);
    private static readonly Regex AsItEnters = new(
        @"enters (?:the battlefield )?tapped|As (?:this land|it|[\w,' ]+) enters|enters with",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex UnconditionalEntersTapped = new(
        @"^(?!If\b)(?:This land|[\w,' -]+) enters (?:the battlefield )?tapped\.$", RegexOptions.CultureInvariant);

    /// <summary>The printed lines of <paramref name="oracle"/>, reminder text removed.</summary>
    public static IReadOnlyList<string> Lines(string? oracle) =>
        (oracle ?? "").Split('\n').Select(l => Reminder.Replace(l, "").Trim()).Where(l => l.Length > 0).ToList();

    /// <summary>What kind of ability a printed line of a land is.</summary>
    public static LineKind KindOf(string line)
    {
        if (Majik.Core.CardText.LineSplitter.IsChapter(line)) return LineKind.Triggered;
        var body = AbilityWord.Replace(line, "");
        if (Keyword.IsMatch(body)) return LineKind.Keyword;
        if (Regex.IsMatch(body, @"^(?:When|Whenever|At)\b")) return LineKind.Triggered;
        if (CostColon.Match(body) is { Success: true } m && CostWords.IsMatch(m.Groups[1].Value))
            return AddsMana.IsMatch(m.Groups[2].Value) ? LineKind.Mana : LineKind.Activated;
        if (AsItEnters.IsMatch(body)) return LineKind.AsItEnters;
        return LineKind.Static;
    }

    /// <summary>Every implemented single-faced land in the card data.</summary>
    public static IReadOnlyList<(string Name, string Oracle)> Inventory() =>
        ImplementedCardNames.All
            .Select(n => (Name: n, E: Repo.GetByName(n)))
            .Where(x => x.E?.TypeLine is { } tl && !tl.Contains(" // ") && tl.Contains("Land"))
            .Select(x => (x.Name, x.E!.OracleText ?? ""))
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>A target with nothing but its card type: the central target
    /// service gathers it from the description. Any other words ("target
    /// attacking creature without flying", "target Blinkmoth creature") are a
    /// restriction the ability's own request must gather (CR 115.1).</summary>
    private static readonly Regex PlainTarget = new(
        @"^target (?:(?:non)?(?:creature|land|artifact|enchantment|planeswalker|instant|sorcery|permanent)(?: or | |, )?)*(?:creature|player|opponent|land|permanent|artifact|enchantment|planeswalker|spell|player or planeswalker)(?: (?:you|an opponent) controls?)?$",
        RegexOptions.CultureInvariant);
    private static readonly Regex Quoted = new(@"""[^""]*""", RegexOptions.CultureInvariant);
    private static readonly Regex TargetPhrase = new(
        @"\b(?:any target|[Tt]arget [^.,:]*?(?:creature|player|opponent|land|permanent|artifact|enchantment|planeswalker|spell|card)s?(?: (?:you|an opponent) controls?| without flying| with (?:power|toughness|mana value) \d+ or (?:less|greater))?)(?=[ .,]|$)",
        RegexOptions.CultureInvariant);
    private static readonly Regex TapsAnother = new(@"[Tt]ap (?:an?|another|two|three) untapped[^:]*:", RegexOptions.CultureInvariant);
    private static readonly Regex Cycling = new(@"^(?:\w+ )?\w*cycling\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The restricted targets an activated line prints.</summary>
    public static IReadOnlyList<string> RestrictedTargets(string line) =>
        TargetPhrase.Matches(Quoted.Replace(line, "")).Select(m => m.Value.StartsWith('T') ? "t" + m.Value[1..] : m.Value).Where(v => v != "any target" && !PlainTarget.IsMatch(v)).ToList();

    /// <summary>The printed mana, activated and triggered lines missing from
    /// <paramref name="card"/>, abilities it has more of than it prints, and
    /// restricted targets no request of its gathers itself.</summary>
    public static List<string> Missing(ICard card, string oracle)
    {
        var lines = Lines(oracle);
        var kinds = lines.Select(KindOf).ToList();
        var mana = card.Abilities.OfType<IManaAbility>().Count();
        var activated = card.Abilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ToList();
        var triggered = card.Abilities.OfType<ITriggeredAbility>().Count();
        var missing = new List<string>();
        if (kinds.Contains(LineKind.Mana) && mana == 0) missing.Add("no mana ability");
        // #4485 — "{T}, Tap an untapped creature you control: Add ..." is its own
        // mana ability: another mana line on the same land does not stand for it.
        if (lines.Any(l => KindOf(l) == LineKind.Mana && TapsAnother.IsMatch(l))
            && !card.Abilities.OfType<ManaAbility>().Any(a => a.ExtraCost?.Other?.StartsWith("Taps", StringComparison.Ordinal) == true))
            missing.Add("no mana ability with the tap-another-permanent cost");
        var act = kinds.Count(k => k == LineKind.Activated);
        // A cycling keyword is an activated ability from the hand (CR 702.29a).
        var fromKeywords = lines.Count(l => KindOf(l) == LineKind.Keyword && Cycling.IsMatch(AbilityWord.Replace(l, "")));
        if (activated.Count < act) missing.Add($"{activated.Count} activated abilities, prints {act}");
        if (activated.Count > act + fromKeywords) missing.Add($"{activated.Count} activated abilities, prints {act + fromKeywords} (a duplicate)");
        // A triggered keyword is a triggered ability (CR 702.83a exalted, #4218).
        var trig = kinds.Count(k => k == LineKind.Triggered)
            + lines.Count(l => KindOf(l) == LineKind.Keyword && AbilityWord.Replace(l, "").StartsWith("Exalted", StringComparison.OrdinalIgnoreCase));
        if (triggered < trig) missing.Add($"{triggered} triggered abilities, prints {trig}");
        if (triggered > trig && !TriggersForPrintedRules.ContainsKey(card.Name))
            missing.Add($"{triggered} triggered abilities, prints {trig} (a duplicate)");
        var gathering = activated.OfType<ActivatedAbility>()
            .SelectMany(a => a.TargetRequests)
            .Count(r => r.Filter is Majik.Core.Targeting.CustomSelector);
        var restricted = lines.Where(l => KindOf(l) == LineKind.Activated).SelectMany(RestrictedTargets)
            .Where(r => !RestrictionsReadFromTheDescription.Contains(r)).ToList();
        if (restricted.Count > gathering)
            missing.Add($"prints {string.Join(", ", restricted.Select(r => $"\"{r}\""))}; {gathering} target request(s) gather their own candidates");
        return missing;
    }

    [Fact]
    public void EveryImplementedLand_CarriesEveryPrintedLine_InARealGame()
    {
        var lands = Inventory();
        var byKind = new Dictionary<string, int>(StringComparer.Ordinal);
        var failures = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, oracle) in lands)
        {
            var kinds = Lines(oracle).Select(KindOf).ToList();
            var group = kinds.All(k => k == LineKind.Mana) ? "mana only"
                : LandsBuiltByDefinition.Contains(name) ? "built by definition" : "built from text";
            byKind[group] = byKind.GetValueOrDefault(group) + 1;

            var t = LiveTable.Create(new Seat(Battlefield: [name]), new Seat());
            var missing = Missing(t.In(t.Alice, ZoneType.Battlefield, name), oracle);
            if (missing.Count > 0) failures[name] = string.Join("; ", missing);
        }
        output.WriteLine($"LANDS {lands.Count}: " + string.Join(", ", byKind.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}")));
        foreach (var (n, why) in failures) output.WriteLine($"NOT BOUND: {n}: {why}");

        lands.Should().HaveCountGreaterThan(400);
        failures.Keys.Except(LinesNotBound.Keys).Should().BeEmpty(
            "every printed line of an implemented land is on the permanent a real game builds (bind it, or build the land by its definition)");
        LinesNotBound.Keys.Except(failures.Keys).Should().BeEmpty("the list only shrinks");
    }

    /// <summary>Each listed land is listed because its text alone leaves a
    /// line unbound, or prints a mana rider the mana binder drops ("This land
    /// deals 1 damage to you."), and it has a definition to build it.</summary>
    [Fact]
    public void ALandBuiltByItsDefinition_IsOneWhoseTextAloneLeavesALineUnbound()
    {
        var oracle = Inventory().ToDictionary(x => x.Name, x => x.Oracle, StringComparer.Ordinal);
        var stale = new List<string>();
        var provenByCount = new List<string>();
        foreach (var name in LandsBuiltByDefinition.Names)
        {
            oracle.Should().ContainKey(name, "a listed land is an implemented land");
            ImplementedCardNames.HasRealFactory(name).Should().BeTrue($"{name} has a definition to build it");
            // #4131 review — in a real game, built from its text.
            using var _ = LandsBuiltByDefinition.BuildFromTextFor(name);
            var t = LiveTable.Create(new Seat(Battlefield: [name]), new Seat());
            var fromText = t.In(t.Alice, ZoneType.Battlefield, name);
            var textLeavesALine = Missing(fromText, oracle[name]).Count > 0 || Lines(oracle[name]).Any(l => PainRider.IsMatch(l))
                || DynamicManaMissing(fromText, oracle[name]) is not null;
            if (textLeavesALine && NeedsItsDefinitionBeyondTheLineCount.ContainsKey(name)) provenByCount.Add(name);
            if (!textLeavesALine && !NeedsItsDefinitionBeyondTheLineCount.ContainsKey(name)) stale.Add(name);
        }
        provenByCount.Should().BeEmpty("a land whose text leaves a line unbound is proven by the count: remove it from NeedsItsDefinitionBeyondTheLineCount");
        stale.Should().BeEmpty("a land whose text binds every printed line in a real game is built from its text: remove it from LandsBuiltByDefinition");
        NeedsItsDefinitionBeyondTheLineCount.Keys.Should().BeSubsetOf(LandsBuiltByDefinition.Names, "the list only shrinks");
    }

    /// <summary>Listed lands whose text, in a real game, binds an ability for
    /// every printed line, so the line count cannot show why they are listed;
    /// each needs a real-game test of the line that fails when the land is
    /// built from its text. Shrink-only, empty: #4205's 18 were built through
    /// their <c>Create(CardBuildContext)</c> even "from text", and with that
    /// route bypassed too the count proves each (#4126).</summary>
    private static readonly Dictionary<string, string> NeedsItsDefinitionBeyondTheLineCount = new(StringComparer.Ordinal);

    /// <summary>Factories whose fuller overload takes something no game service
    /// supplies. Each is a known gap with its issue; the list only shrinks.</summary>
    private static readonly Dictionary<string, string> BuiltWithoutWhatTheirDefinitionTakes = new(StringComparer.Ordinal)
    {
        ["Mystic Sanctuary"] = "#4797: its target comes from a caller-injected lookup; refused as not playable",
        ["Kessig Wolf Run"] = "#4100: X is supplied by a caller-injected callback, so it is 0 in a real game",
        ["The Mycosynth Gardens"] = "#4100: X is supplied by a caller-injected callback, so it is 0 in a real game",
        ["Quicksand"] = "#4100: the attacking creatures come from a caller-injected lookup, so it finds none in a real game",
        ["Spymaster's Vault"] = "its TurnState overload is for factory-direct tests; in a game it reads the game's turn state at resolution (proven in DeckLandLinesInAGameTests)",
    };

    private static readonly HashSet<Type> GameServiceTypes =
    [
        typeof(Majik.Core.Effects.ContinuousEffectsService), typeof(Majik.Core.Effects.ReplacementBus),
        typeof(Majik.Core.Abilities.TriggerManager), typeof(Majik.Core.Events.IEventBus), typeof(Majik.Core.Services.ZoneService),
    ];

    /// <summary>#3981 — a land built by its definition is built the way a game
    /// builds it: when its factory has an overload that takes the game's
    /// services (triggers, replacements, effects, events, zones), the game must
    /// reach it, through <c>Create(CardBuildContext)</c>. A routed land
    /// otherwise gets the shape-only <c>Create(Player)</c>: its ability exists
    /// but its trigger never fires or its effect does nothing (Ugin's Labyrinth
    /// never imprinted; Shifting Woodland never became a copy). Only the
    /// two-argument <c>Create(Player, ContinuousEffectsService)</c> is reached
    /// without one.</summary>
    [Fact]
    public void ALandBuiltByItsDefinition_IsBuiltWithTheGameServicesItsDefinitionTakes()
    {
        var factories = typeof(CardNameAttribute).Assembly.GetTypes()
            .SelectMany(t => t.GetCustomAttributes(typeof(CardNameAttribute), false).Cast<CardNameAttribute>().Select(a => (a.Name, Type: t)))
            .ToLookup(x => x.Name, x => x.Type, StringComparer.Ordinal);
        var unreached = new List<string>();
        var stale = BuiltWithoutWhatTheirDefinitionTakes.Keys.Where(k => !LandsBuiltByDefinition.Contains(k)).ToList();
        foreach (var name in LandsBuiltByDefinition.Names.OrderBy(n => n, StringComparer.Ordinal))
        {
            // A card defined in JSON alone (no factory class) is built by its
            // definition, which takes no services.
            if (!factories[name].Any()) continue;
            var type = factories[name].Should().ContainSingle($"{name} has one factory").Subject;
            var creates = type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Where(m => m.Name == "Create").Select(m => m.GetParameters().Select(p => p.ParameterType).ToArray()).ToList();
            if (creates.Any(ps => ps.Length == 1 && ps[0] == typeof(CardBuildContext))) continue;
            bool Reached(Type[] ps) => ps.Length == 1
                || (ps.Length == 2 && ps[1] == typeof(Majik.Core.Effects.ContinuousEffectsService))
                || (ps.Length == 2 && ps[1] == typeof(string[]));
            var richer = creates.Where(ps => !Reached(ps)).ToList();
            if (richer.Count == 0) continue;
            var takesOnlyServices = richer.All(ps => ps.Skip(1).All(GameServiceTypes.Contains));
            if (BuiltWithoutWhatTheirDefinitionTakes.ContainsKey(name))
            {
                if (takesOnlyServices) stale.Add(name);
                continue;
            }
            unreached.Add($"{name}: Create({string.Join(", ", richer.OrderByDescending(r => r.Length).First().Select(t => t.Name))}) is never called by a game");
        }
        unreached.Should().BeEmpty("a game builds a listed land with Create(CardBuildContext) when its factory has one, so every overload that takes game services needs one");
        stale.Should().BeEmpty("an exception whose land is no longer listed, or now takes only game services, is removed");
    }

    [Fact]
    public async Task EveryLandThatPrintsEntersTapped_EntersTapped_WhenPlayed()
    {
        var lands = Inventory().Where(x => Lines(x.Oracle).Any(l => UnconditionalEntersTapped.IsMatch(l))).ToList();
        var untapped = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (name, _) in lands)
        {
            var t = LiveTable.Create(new Seat(Hand: [name]), new Seat());
            bool? tapped = null;
            t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
            {
                if (e.Card.Name == name && e.ToZone == ZoneType.Battlefield && tapped is null)
                    tapped = (e.Card as Permanent)?.IsTapped;
            });
            var played = false;
            await t.RunAsync(_ =>
            {
                if (played || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                played = true;
                return new PlayLandCommand(t.Alice.Zones.Hand.GetCards().First(c => c.Name == name).InstanceId);
            });
            tapped.Should().NotBeNull($"{name} was played");
            if (tapped != true) untapped.Add(name);
        }
        output.WriteLine($"ENTERS TAPPED: {lands.Count} lands print it; {untapped.Count} enter untapped");

        lands.Should().HaveCountGreaterThan(100);
        untapped.Except(EntersUntappedDespiteText.Keys).Should().BeEmpty("a land that prints \"This land enters tapped.\" enters tapped (CR 614.1c)");
        EntersUntappedDespiteText.Keys.Except(untapped).Should().BeEmpty("the list only shrinks");
    }

    // #4126 — a mana line whose amount is computed when it is activated
    // (CR 605.1a): "Add {B} for each Swamp you control", "If you control an
    // Urza's Mine and an Urza's Power-Plant, add {C}{C}{C} instead", "Add an
    // amount of mana ... equal to".
    private static readonly Regex DynamicManaLine = new(
        @"\bAdd\b.*(?:\bfor each\b|\binstead\b|\bequal to\b)", RegexOptions.CultureInvariant);

    /// <summary>The dynamic mana line the permanent has no dynamic mana
    /// ability for (its amount was bound as a fixed one, or not at all), or
    /// null.</summary>
    public static string? DynamicManaMissing(ICard card, string oracle) =>
        Lines(oracle).FirstOrDefault(l => DynamicManaLine.IsMatch(l)) is { } line
            && !card.Abilities.OfType<Majik.Core.Abilities.ManaAbility>().Any(a => a.IsDynamic)
            ? line : null;

    /// <summary>Shrink-only: lands whose dynamic mana line has no dynamic
    /// mana ability in a real game.</summary>
    private static readonly Dictionary<string, string> DynamicManaNotBound = new(StringComparer.Ordinal)
    {
        ["Gemstone Caverns"] = "#4228: chooses a colour as it is activated",
        ["Nykthos, Shrine to Nyx"] = "#4228: chooses a colour as it is activated",
    };

    /// <summary>#4126 — every implemented land that prints a dynamic mana line
    /// has a mana ability that computes it, in a real game; before, the Tron
    /// lands tapped for {C} with Tron assembled and Cabal Coffers had no
    /// ability.</summary>
    [Fact]
    public void EveryDynamicManaLine_IsADynamicManaAbility_InARealGame()
    {
        var missing = new List<string>();
        var count = 0;
        foreach (var (name, oracle) in Inventory())
        {
            if (!Lines(oracle).Any(l => DynamicManaLine.IsMatch(l))) continue;
            count++;
            var t = LiveTable.Create(new Seat(Battlefield: [name]), new Seat());
            if (DynamicManaMissing(t.In(t.Alice, ZoneType.Battlefield, name), oracle) is { } line)
                missing.Add($"{name}: {line}");
        }
        output.WriteLine($"DYNAMIC MANA: {count} lands; missing: " + string.Join(" | ", missing));
        count.Should().BeGreaterThan(5);
        missing.Select(m => m[..m.IndexOf(':')]).Except(DynamicManaNotBound.Keys)
            .Should().BeEmpty("a dynamic mana line is bound as a mana ability that computes its amount (CR 605.1a)");
        DynamicManaNotBound.Keys.Except(missing.Select(m => m[..m.IndexOf(':')])).Should().BeEmpty("the list only shrinks");
    }

    // A mana line with a damage rider: "{T}: Add {R} or {W}. This land deals 1 damage to you."
    private static readonly Regex PainRider = new(
        @"^\{T\}: Add [^.]*\. This land deals (\d+) damage to you\.$", RegexOptions.CultureInvariant);

    private static readonly Dictionary<char, string> OnePipSpell = new()
    {
        ['W'] = "Savannah Lions", ['U'] = "Delver of Secrets", ['B'] = "Duress", ['R'] = "Lightning Bolt", ['G'] = "Llanowar Elves",
    };

    /// <summary>The lands that print a mana line with a damage rider, with one colour that line makes.</summary>
    public static TheoryData<string, char> PainLands()
    {
        var d = new TheoryData<string, char>();
        foreach (var (name, oracle) in Inventory())
        {
            var line = Lines(oracle).FirstOrDefault(l => PainRider.IsMatch(l));
            if (line is null) continue;
            // Every colour the line adds: "{T}: Add {R} or {W}. This land deals 1 damage to you."
            var before = line[..line.IndexOf(" This land deals", StringComparison.Ordinal)];
            foreach (Match m in Regex.Matches(before, @"\{([WUBRG])\}")) d.Add(name, m.Groups[1].Value[0]);
        }
        return d;
    }

    /// <summary>
    /// Every implemented land whose mana line says "This land deals 1 damage
    /// to you" deals it when tapped for that mana in a real game: Alice casts a
    /// one-pip spell of that colour with only the land, and loses 1 life (the
    /// pain lands, Barbarian Ring, Cephalid Coliseum, Murmuring Bosk).
    /// </summary>
    [Theory]
    [MemberData(nameof(PainLands))]
    public async Task ALandWhoseManaDealsDamage_DealsIt_WhenTappedForThatMana(string land, char colour)
    {
        var spell = OnePipSpell[colour];
        var t = LiveTable.Create(new Seat(Hand: [spell], Battlefield: [land]), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var cast = false;
        await t.RunAsync(p =>
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId) != true) return null;
            cast = true;
            return LiveTable.Cast(card);
        });

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue($"{land} makes the {{{colour}}} for {spell}");
        t.Alice.LifeTotal.Should().Be(19, $"{land} deals 1 damage to its controller when tapped for {{{colour}}}");
    }

    /// <summary>Every implemented land with a damage-dealing mana line that
    /// also prints a plain "{T}: Add {C}." line (the pain lands).</summary>
    public static TheoryData<string> PainLandsWithColourless()
    {
        var d = new TheoryData<string>();
        foreach (var (name, oracle) in Inventory())
            if (Lines(oracle).Any(l => PainRider.IsMatch(l)) && Lines(oracle).Any(l => l == "{T}: Add {C}."))
                d.Add(name);
        return d;
    }

    /// <summary>
    /// The same lands' "{T}: Add {C}." line is there in a real game and costs
    /// no life: Alice casts a {1} spell with only the land, and stays at 20
    /// (#4073: on main the {C} line of a deck-built pain land was not bound).
    /// </summary>
    [Theory]
    [MemberData(nameof(PainLandsWithColourless))]
    public async Task APainLand_MakesColourless_ForNoDamage(string land)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Bonesplitter"], Battlefield: [land]), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, "Bonesplitter");
        var cast = false;
        await t.RunAsync(p =>
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId) != true) return null;
            cast = true;
            return LiveTable.Cast(card);
        });

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue($"{land} pays {{1}}");
        card.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.LifeTotal.Should().Be(20, $"{land}'s {{C}} costs no life");
    }

    // "{T}: Add {B}. Activate only if you control a Swamp or a Forest."
    private static readonly Regex ControlledTypeCondition = new(
        @"^\{T\}: Add \{([WUBRG])\}\. Activate only if you control an? (\w+)(?: or an? (\w+))?\.$", RegexOptions.CultureInvariant);

    /// <summary>Each land line that adds one colour only while its controller
    /// controls a named land type: (land, colour, the first type named).</summary>
    public static TheoryData<string, char, string> ConditionalManaLines()
    {
        var d = new TheoryData<string, char, string>();
        foreach (var (name, oracle) in Inventory())
            foreach (var line in Lines(oracle))
                if (ControlledTypeCondition.Match(line) is { Success: true } m)
                    d.Add(name, m.Groups[1].Value[0], m.Groups[2].Value);
        return d;
    }

    private static readonly Dictionary<string, string> BasicOfType = new(StringComparer.Ordinal)
    {
        ["Plains"] = "Plains", ["Island"] = "Island", ["Swamp"] = "Swamp", ["Mountain"] = "Mountain", ["Forest"] = "Forest",
    };

    /// <summary>
    /// CR 602.5b — every implemented land whose mana line says "Activate only
    /// if you control a X (or a Y)" makes that mana in a real game only when
    /// its controller does: named as the only source of a one-pip spell of
    /// that colour, it pays with a basic X beside it, and not alone.
    /// </summary>
    [Theory]
    [MemberData(nameof(ConditionalManaLines))]
    public async Task AConditionalManaLine_MakesItsMana_OnlyWhenItsConditionHolds(string land, char colour, string type)
    {
        (await CastNamingTheSource(land, OnePipSpell[colour], [])).Should().BeFalse(
            $"{land} adds {{{colour}}} only if Alice controls a {type}");
        (await CastNamingTheSource(land, OnePipSpell[colour], [BasicOfType[type]])).Should().BeTrue(
            $"with a {type}, {land} adds {{{colour}}}");
    }

    [Fact]
    public void TheConditionalManaCheck_CoversTheClass() => ConditionalManaLines().Count.Should().BeGreaterThanOrEqualTo(12);

    /// <summary>Alice casts <paramref name="spell"/> naming <paramref name="source"/>
    /// as its only mana source; true when the spell left her hand.</summary>
    private static async Task<bool> CastNamingTheSource(string source, string spell, string[] others)
    {
        var t = LiveTable.Create(new Seat(Hand: [spell], Battlefield: [source, .. others]), new Seat());
        var src = t.In(t.Alice, ZoneType.Battlefield, source);
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        t.ManaAnswer = _ => new Majik.Core.Api.Commands.ChooseManaCommand(new[] { src.InstanceId });
        var sent = false;
        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId) != true) return null;
            sent = true;
            return LiveTable.Cast(card);
        });
        return card.Zone != ZoneType.Hand;
    }

    [Fact]
    public void ThePainLandCheck_CoversTheClass() => PainLands().Count.Should().BeGreaterThanOrEqualTo(23);

    [Theory]
    [InlineData("{T}: Add {C}.", LineKind.Mana)]
    [InlineData("{T}, Pay 1 life: Add {R} or {W}.", LineKind.Mana)]
    [InlineData("{2}, {T}: Choose a color. Add an amount of mana of that color equal to your devotion to that color.", LineKind.Mana)]
    [InlineData("{T}, Pay 1 life, Sacrifice this land: Search your library for a Forest or Island card, put it onto the battlefield, then shuffle.", LineKind.Activated)]
    [InlineData("Channel — {1}{G}, Discard this card: Destroy target artifact, enchantment, or nonbasic land an opponent controls.", LineKind.Activated)]
    [InlineData("When this land enters, surveil 1.", LineKind.Triggered)]
    [InlineData("This land enters tapped unless you control a Swamp.", LineKind.AsItEnters)]
    [InlineData("As this land enters, you may pay 2 life. If you don't, it enters tapped.", LineKind.AsItEnters)]
    [InlineData("Cycling {2}", LineKind.Keyword)]
    [InlineData("Each land is a Swamp in addition to its other land types.", LineKind.Static)]
    public void ALandLine_IsReadAsItsKind(string line, LineKind kind) => KindOf(line).Should().Be(kind);

    [Theory]
    [InlineData("This land enters tapped.", true)]
    [InlineData("Transguild Promenade enters the battlefield tapped.", true)]
    [InlineData("If you control two or more other lands, this land enters tapped.", false)]
    [InlineData("This land enters tapped unless you control a Swamp.", false)]
    public void AnUnconditionalEntersTappedLine_IsRecognised(string line, bool unconditional) =>
        UnconditionalEntersTapped.IsMatch(line).Should().Be(unconditional);

    // ---- The guard proves itself on mutants (#4131 review 7) ----

    private static Land Mutant(params IAbility[] abilities)
    {
        var game = new TestGame();
        var owner = game.Alice;
        var land = new Land("Mutant");
        land.SetOwner(owner);
        land.SetController(owner);
        foreach (var a in abilities) land.AddAbility(a);
        return land;
    }

    private static ActivatedAbility SacDraw(Land land, TargetRequest? target = null) =>
        new(land, land.Owner!,
            costs: new Majik.Core.Costs.ICost[] { new Majik.Core.Costs.ManaCostCost("1"), Majik.Core.Costs.AdditionalCost.Tap(land) },
            effects: new IEffect[] { new Effect("x", () => { }) },
            targetRequests: target is null ? null : new[] { target });

    private const string HorizonText = "{T}, Pay 1 life: Add {R} or {W}.\n{1}, {T}, Sacrifice this land: Draw a card.";

    [Fact]
    public void TheGuard_CatchesASecondAbilityForOneLine()
    {
        var land = Mutant();
        land.AddAbility(new ManaAbility(land, land.Owner!, Majik.Core.ValueObjects.ManaCost.Parse("R")));
        land.AddAbility(SacDraw(land));
        Missing(land, HorizonText).Should().BeEmpty("one printed line, one ability");
        land.AddAbility(SacDraw(land));
        Missing(land, HorizonText).Should().ContainSingle().Which.Should().Contain("a duplicate");
    }

    [Fact]
    public void TheGuard_CatchesARestrictedTargetGatheredByDescriptionOnly()
    {
        const string text = "{T}: Add {C}.\n{T}, Sacrifice this land: Target attacking creature without flying gets -1/-2 until end of turn.";
        var land = Mutant();
        land.AddAbility(new ManaAbility(land, land.Owner!, Majik.Core.ValueObjects.ManaCost.Parse("C")));
        land.AddAbility(SacDraw(land, new TargetRequest("target attacking creature without flying", 1, 1, Array.Empty<object>())));
        Missing(land, text).Should().ContainSingle().Which.Should().Contain("target attacking creature without flying");

        var gathered = Mutant();
        gathered.AddAbility(new ManaAbility(gathered, gathered.Owner!, Majik.Core.ValueObjects.ManaCost.Parse("C")));
        gathered.AddAbility(SacDraw(gathered, TargetRequest.For(Majik.Core.Targeting.TargetSpec.Matching(
            "target attacking creature without flying", static _ => Array.Empty<object>()))));
        Missing(gathered, text).Should().BeEmpty();
    }

    [Theory]
    [InlineData("{T}, Sacrifice this land: Target attacking creature without flying gets -1/-2 until end of turn.", "target attacking creature without flying")]
    [InlineData("{1}: Target Blinkmoth creature gets +1/+1 until end of turn.", "target Blinkmoth creature")]
    [InlineData("{2}{B}{B}, {T}, Sacrifice a Desert: Put two -1/-1 counters on target creature an opponent controls.", null)]
    [InlineData("{2}{C}, {T}, Sacrifice this land: Copy target instant or sorcery spell you control.", null)]
    [InlineData("{T}: This land deals 1 damage to any target.", null)]
    [InlineData("{3}{B}: Until end of turn, this land becomes a 3/3 creature with \"Whenever this creature attacks, exile target card from defending player's graveyard.\"", null)]
    public void ARestrictedTarget_IsRead(string line, string? restricted) =>
        RestrictedTargets(line).Should().Equal(restricted is null ? [] : [restricted]);

    /// <summary>Each restriction in <see cref="RestrictionsReadFromTheDescription"/>
    /// is read by the live pool of the deck-built land's own request: the
    /// creature that meets it is offered, the one that does not is not.</summary>
    [Theory]
    [InlineData("Escape Tunnel", "target creature with power 2 or less", "Savannah Lions", "Craw Wurm")]
    [InlineData("Pendelhaven", "target 1/1 creature", "Memnite", "Savannah Lions")]
    [InlineData("Plaza of Heroes", "target legendary creature", "Isamaru, Hound of Konda", "Savannah Lions")]
    [InlineData("Shizo, Death's Storehouse", "target legendary creature", "Isamaru, Hound of Konda", "Savannah Lions")]
    [InlineData("Mishra's Factory", "target Assembly-Worker creature", null, "Savannah Lions")]
    public void ARestrictionReadFromTheDescription_OffersOnlyWhatItNames(string land, string restriction, string? meets, string fails)
    {
        RestrictionsReadFromTheDescription.Should().Contain(restriction);
        var t = LiveTable.Create(new Seat(Battlefield: [land]), new Seat(Battlefield: meets is null ? [fails] : [meets, fails]));
        var card = t.In(t.Alice, ZoneType.Battlefield, land);
        Creature yes;
        if (meets is null)
        {
            yes = new Creature("Worker", "", 2, 2, null, new[] { Majik.Core.Cards.Types.CardSubtype.AssemblyWorker });
            yes.SetOwner(t.Bob);
            yes.SetController(t.Bob);
            t.Facade.Place(t.Bob, yes, ZoneType.Battlefield);
        }
        else yes = (Creature)t.In(t.Bob, ZoneType.Battlefield, meets);
        var no = t.In(t.Bob, ZoneType.Battlefield, fails);
        var request = card.Abilities.OfType<ActivatedAbility>().SelectMany(a => a.TargetRequests)
            .Single(r => r.Description.Contains(restriction[7..], StringComparison.OrdinalIgnoreCase));
        var ctx = new Majik.Core.Game.GameContext(t.Alice, [t.Alice, t.Bob], t.Alice, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, t.Facade.LiveStack);
        var pool = Majik.Core.Targeting.TargetCollection.ResolveLivePool(request, ctx, synthesizeWhenEmpty: true);
        pool.Should().Contain(yes, $"{yes.Name} meets \"{restriction}\"");
        pool.Should().NotContain(no, $"{no.Name} does not meet \"{restriction}\"");
    }
}
