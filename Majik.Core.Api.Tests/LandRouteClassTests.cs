using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Zones;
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
public sealed class LandRouteClassTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Shrink-only: lands whose printed lines are not all on the permanent in a game.</summary>
    private static readonly Dictionary<string, string> LinesNotBound = new(StringComparer.Ordinal)
    {
        // Unbound since main's #4058 (a mana ability with a mana cost); owned by #4074.
        ["Cabal Coffers"] = "#4074: \"{2}, {T}: Add {B} for each Swamp you control.\" has no ability in a real game",
    };

    /// <summary>Shrink-only: lands printing an unconditional "enters tapped" that enter untapped.</summary>
    private static readonly Dictionary<string, string> EntersUntappedDespiteText = new(StringComparer.Ordinal)
    {
        ["Gateway Plaza"] = "the enters-tapped binder ignores the land because another sentence says \"unless\" (#4031)",
        ["Rupture Spire"] = "the enters-tapped binder ignores the land because another sentence says \"unless\" (#4031)",
        ["Transguild Promenade"] = "the enters-tapped binder ignores the land because another sentence says \"unless\" (#4031)",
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

    /// <summary>The printed mana, activated and triggered lines missing from <paramref name="card"/>.</summary>
    private static List<string> Missing(ICard card, string oracle)
    {
        var kinds = Lines(oracle).Select(KindOf).ToList();
        var mana = card.Abilities.OfType<IManaAbility>().Count();
        var activated = card.Abilities.OfType<IActivatedAbility>().Count(a => a is not IManaAbility);
        var triggered = card.Abilities.OfType<ITriggeredAbility>().Count();
        var missing = new List<string>();
        if (kinds.Contains(LineKind.Mana) && mana == 0) missing.Add("no mana ability");
        var act = kinds.Count(k => k == LineKind.Activated);
        if (activated < act) missing.Add($"{activated} activated abilities, prints {act}");
        var trig = kinds.Count(k => k == LineKind.Triggered);
        if (triggered < trig) missing.Add($"{triggered} triggered abilities, prints {trig}");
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
        foreach (var name in LandsBuiltByDefinition.Names)
        {
            oracle.Should().ContainKey(name, "a listed land is an implemented land");
            ImplementedCardNames.HasRealFactory(name).Should().BeTrue($"{name} has a definition to build it");
            var owner = new Majik.Core.Players.Player("Alice");
            var shell = DeckCardShellBuilder.Build(Repo.GetByName(name)!);
            var fromText = DeckCardBuilder.BuildFromShell(shell, owner, Repo, new Majik.Core.Effects.ReplacementBus(),
                new Majik.Core.Effects.ContinuousEffectsService(), routeThroughNamedFactories: false);
            if (Missing(fromText, oracle[name]).Count == 0 && !Lines(oracle[name]).Any(l => PainRider.IsMatch(l))) stale.Add(name);
        }
        stale.Should().BeEmpty("a land whose text binds every printed line is built from its text: remove it from LandsBuiltByDefinition");
    }

    /// <summary>Factories whose fuller overload takes something no game service
    /// supplies. Each is a known gap with its issue; the list only shrinks.</summary>
    private static readonly Dictionary<string, string> BuiltWithoutWhatTheirDefinitionTakes = new(StringComparer.Ordinal)
    {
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
        var t = LiveTable.Create(new Seat(Hand: ["Shadowspear"], Battlefield: [land]), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, "Shadowspear");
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
}
