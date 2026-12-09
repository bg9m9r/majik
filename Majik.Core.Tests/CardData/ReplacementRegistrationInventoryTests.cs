using System.Reflection;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4006 / #3979 — the class: a card factory registers a replacement effect
/// only when it is handed a replacement bus, and the build a real game uses
/// never handed it one, so the card did nothing in a game (Doubling Season,
/// Containment Priest, Worship, the reveal lands, Magma Spray's exile).
///
/// <para>The inventory is every <c>[CardName]</c> factory with a
/// <c>Create</c> overload that takes a <see cref="ReplacementBus"/>: what
/// that overload registers once the card is on the battlefield, against what
/// the deck build (the path <c>GameFacade</c> uses) registers once the card
/// is on the battlefield. Every replacement the factory has must be on the
/// game's bus, by intent type. The cards still short are a shrink-only list,
/// each with its reason and item. Set <c>MAJIK_REPL_INVENTORY</c> to a path
/// to write the whole table.</para>
///
/// <para>The spell half: an instant or sorcery whose definition builder takes
/// a bus declares <c>Definition(SpellBindContext)</c>, the cast path's entry,
/// so its rider is bound with the casting game's bus.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class ReplacementRegistrationInventoryTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Cards whose factory registers a replacement the deck build
    /// does not. Shrink-only: remove a card when it is fixed.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        // Madness is applied by the discard funnel from MadnessCatalog
        // (CR 702.35), not by the factory's replacement.
        ["Alms of the Vein"] = "madness: MadnessCatalog",
        ["Asylum Visitor"] = "madness: MadnessCatalog",
        ["Call to the Netherworld"] = "madness: MadnessCatalog",
        ["Fiery Temper"] = "madness: MadnessCatalog",
        ["Muck Drubb"] = "madness: MadnessCatalog",
        // Not yet on the context build.
        ["Innkeeper's Talent"] = "#4112: level 3 doubling: its own counter effect still reads the factory's bus",
        ["Glasspool Mimic"] = "#4114: a modal double-faced creature: 'enter as a copy' is not on the game's build",
        // Wired only in an overload no game calls; each is refused as not playable.
        ["Golgari Grave-Troll"] = "#4796: dredge",
        ["Mox Diamond"] = "#4796: the land discard as it enters",
        ["Sulfuric Vortex"] = "#4796: life gain prevention",
        ["Necropotence"] = "#4798: the discard-to-exile replacement",
    };

    public static TheoryData<string> InventoryNames()
    {
        var data = new TheoryData<string>();
        foreach (var (name, _, _) in BusOverloads())
            if (DeckName(name) is not null) data.Add(name);
        return data;
    }

    /// <summary>The card a deck holds for <paramref name="name"/>: the name
    /// itself, or the full name of the double-faced card one of whose faces
    /// it is (a modal double-faced card's land face, Shatterskull, the Hammer
    /// Pass, is built by its own factory when it is played, CR 712.3).</summary>
    internal static string? DeckName(string name)
    {
        if (Repo.GetByName(name) is { } e && e.Name == name) return name;
        return Faces.Value.TryGetValue(name, out var full) ? full : null;
    }

    private static readonly Lazy<Dictionary<string, string>> Faces = new(() =>
    {
        var faces = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in Repo.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            if (!row.Name.Contains(" // ", StringComparison.Ordinal)) continue;
            foreach (var face in row.Name.Split(" // ")) faces.TryAdd(face, row.Name);
        }
        return faces;
    });

    [Theory]
    [MemberData(nameof(InventoryNames))]
    public void TheGameBuild_RegistersEveryReplacementTheFactoryHas(string name)
    {
        var (_, method, args) = BusOverloads().First(o => o.Name == name);
        var missing = Missing(name, method, args);
        if (Known.TryGetValue(name, out var reason))
        {
            missing.Should().NotBeEmpty($"{name} is on the known list ({reason}); once fixed, remove it (shrink-only)");
            return;
        }
        missing.Should().BeEmpty(
            $"every replacement {name}'s factory has must be on the game's bus once the card is on the battlefield");
    }

    [Fact]
    public void TheKnownList_NamesOnlyCardsInTheInventory()
        => Known.Keys.Except(BusOverloads().Select(o => o.Name)).Should().BeEmpty();

    [Fact]
    public void ASpellWhoseBuilderTakesABus_DeclaresTheCastPathsDefinition()
    {
        // Deflecting Palm is bound by DeflectingPalmFamilyTemplate, which
        // takes the casting game's bus.
        var exempt = new HashSet<string>(StringComparer.Ordinal) { "DeflectingPalmFactory" };
        var offenders = typeof(CardNameAttribute).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes<CardNameAttribute>().Any())
            .Where(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public)
                .Any(m => m.Name == "BuildSpellDefinition" && m.GetParameters().Any(p => p.ParameterType == typeof(ReplacementBus))))
            .Where(t => t.GetMethod("Definition", BindingFlags.Static | BindingFlags.Public) is null)
            // #3538: the generator calls an adapted builder with the bind
            // context's services, the bus among them (ctx.Replacements).
            .Where(t => !t.GetCustomAttributes<CardNameAttribute>()
                .All(a => NamedSpellDefinitions.TryGetAdapted(a.Name, out _)))
            .Select(t => t.Name)
            .Where(n => !exempt.Contains(n))
            .ToList();
        offenders.Should().BeEmpty("the cast path calls Definition(SpellBindContext) or an adapted builder (#3538); a builder it never calls leaves the rider out of the game");
    }

    [Fact]
    public void Inventory()
    {
        var lines = new List<string> { "card\tfactory\tfactory registers\tgame registers\tstate" };
        foreach (var (name, method, args) in BusOverloads())
        {
            string direct, game;
            try { direct = Describe(DirectRegistrations(name, method, args)); }
            catch (Exception e) { direct = "ERR " + Inner(e); }
            try { game = Describe(GameRegistrations(name)); }
            catch (Exception e) { game = "ERR " + Inner(e); }
            var state = DeckName(name) is null ? "not a deck name"
                : Known.TryGetValue(name, out var reason) ? "known: " + reason
                : "registered";
            lines.Add($"{name}\t{method.DeclaringType!.Name}\t{direct}\t{game}\t{state}");
        }
        output.WriteLine($"{lines.Count - 1} factories take a replacement bus");
        lines.Count.Should().BeGreaterThan(100);
        if (Environment.GetEnvironmentVariable("MAJIK_REPL_INVENTORY") is { Length: > 0 } path)
            File.WriteAllLines(path, lines);
    }

    private static List<string> Missing(string name, MethodInfo method, string[] args)
    {
        var direct = DirectRegistrations(name, method, args).Select(Intent).ToList();
        var game = GameRegistrations(name).Select(Intent).ToList();
        foreach (var g in game) direct.Remove(g);
        return direct;
    }

    private static string Inner(Exception e)
        => (e is TargetInvocationException t ? t.InnerException ?? e : e) is var x ? $"{x.GetType().Name}: {x.Message}" : "";

    internal static IEnumerable<(string Name, MethodInfo Method, string[] Args)> BusOverloads()
    {
        foreach (var type in typeof(CardNameAttribute).Assembly.GetTypes())
        {
            var names = type.GetCustomAttributes<CardNameAttribute>().ToList();
            if (names.Count == 0) continue;
            var m = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(x => x.Name == "Create"
                    && x.GetParameters().Length > 0
                    && x.GetParameters()[0].ParameterType == typeof(Player)
                    && x.GetParameters().Any(p => p.ParameterType == typeof(ReplacementBus)))
                .OrderByDescending(x => x.GetParameters().Length)
                .FirstOrDefault();
            if (m is null) continue;
            foreach (var n in names) yield return (n.Name, m, n.Args);
        }
    }

    /// <summary>What the factory's bus overload registers, the card then
    /// moved onto the battlefield (a lifecycle that registers as it enters
    /// counts).</summary>
    internal static IReadOnlyList<object> DirectRegistrations(string name, MethodInfo m, string[] cardArgs)
    {
        using var game = new TestGame();
        var owner = game.Alice;
        var opp = game.Bob;
        var s = game.Services;
        var before = s.Replacements.All;
        var args = m.GetParameters().Select((p, i) => Arg(p, i, name, cardArgs, owner, opp, s)).ToArray();
        var card = CardOf(m.Invoke(null, args));
        if (card is Permanent) Enter(card, owner, s);
        return s.Replacements.All.Except(before).ToList();
    }

    /// <summary>What the deck build registers, the card then moved onto the
    /// battlefield.</summary>
    internal static IReadOnlyList<object> GameRegistrations(string name)
    {
        using var game = new TestGame();
        var owner = game.Alice;
        var opp = game.Bob;
        var s = game.Services;
        var before = s.Replacements.All;
        var full = DeckName(name) ?? name;
        var card = game.Game.CreateCard(owner, full);
        // A face that is not the front: the game builds it as it is played
        // (MdfcCastFlow, the back land face with the game's bus).
        if (full != name && !full.StartsWith(name + " // ", StringComparison.Ordinal))
        {
            card = card is Card { MdfcState.CastableBackFace: { } back } && back.Name == name
                ? back.BuildCard(owner, s.Replacements)
                : throw new InvalidOperationException($"{name}: the game builds no face of {full} by that name");
        }
        if (card is Permanent) Enter(card, owner, s);
        return s.Replacements.All.Except(before).ToList();
    }

    private static void Enter(ICard card, Player owner, GameServices s)
    {
        owner.Game!.Place(owner, card, ZoneType.Library);
        s.Zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, owner);
    }

    private static ICard? CardOf(object? built) => built switch
    {
        ICard c => c,
        null => null,
        _ => built.GetType().GetFields().Select(f => f.GetValue(built)).OfType<ICard>().FirstOrDefault()
            ?? built.GetType().GetProperties().Select(p => p.GetValue(built)).OfType<ICard>().FirstOrDefault(),
    };

    private static object? Arg(ParameterInfo p, int index, string name, string[] cardArgs, Player owner, Player opp, GameServices s)
    {
        var t = p.ParameterType;
        if (t == typeof(string[])) return new[] { name }.Concat(cardArgs).ToArray();
        if (t == typeof(string) && index == 1) return name;
        if (t == typeof(Player)) return owner;
        if (t == typeof(ReplacementBus)) return s.Replacements;
        if (t == typeof(ContinuousEffectsService)) return s.Effects;
        if (t == typeof(Majik.Core.Abilities.TriggerManager)) return s.Triggers;
        if (t == typeof(Majik.Core.Events.IEventBus)) return s.EventBus;
        if (t == typeof(Majik.Core.Services.ZoneService)) return s.Zones;
        if (t == typeof(Majik.Core.Stack.Stack)) return s.Stack;
        if (t == typeof(Func<IReadOnlyList<Player>>)) return s.Players;
        if (t == typeof(IReadOnlyList<Player>)) return new[] { opp };
        if (p.HasDefaultValue) return p.DefaultValue;
        return t.IsValueType ? Activator.CreateInstance(t) : null;
    }

    private static string Intent(object effect) =>
        effect.GetType().GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReplacementEffect<>))
            .Select(i => i.GetGenericArguments()[0].Name).FirstOrDefault() ?? "?";

    private static string Describe(IReadOnlyList<object> effects) =>
        effects.Count == 0 ? "-" : string.Join(",", effects.Select(e => $"{Intent(e)}:{e.GetType().Name}"));
}
