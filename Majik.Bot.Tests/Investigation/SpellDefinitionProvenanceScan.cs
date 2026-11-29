using System.Reflection;
using System.Text;
using Majik.Bot.Decks;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.Investigation;

/// <summary>
/// Issue 3617 investigation. For every implemented instant and sorcery:
/// what the live cast path (the resolver a <see cref="GameFacade"/> hands the
/// turn driver) resolves it to, where that definition's code lives, and
/// whether the card's named factory defines its own spell definition.
/// Writes a TSV to MAJIK_SCAN_OUT when set. Asserts nothing.
/// </summary>
public class SpellDefinitionProvenanceScan(ITestOutputHelper output)
{
    [Fact(Skip = "Investigation scan for issue 3617; run explicitly with MAJIK_SCAN_OUT set")]
    public void Scan() => Run();

    [Fact]
    [Trait("Category", "Investigation")]
    public void ScanWhenRequested()
    {
        if (Environment.GetEnvironmentVariable("MAJIK_SCAN_OUT") is null) return;
        Run();
    }

    private void Run()
    {
        var repo = new EmbeddedCardRepository();
        var deck = new List<ICard>(Enumerable.Range(0, 40).Select(_ => (ICard)new Land("Wastes")));
        var facade = GameFacade.Create("Alice", "Bob", deck, deck.Select(_ => (ICard)new Land("Wastes")).ToList(), cardRepo: repo);
        var resolver = (Func<ICard, Player, Majik.Core.Stack.Stack?, SpellDefinition?>)typeof(GameFacade)
            .GetMethod("BuildSpellDefinitionResolver", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(facade, null)!;
        var stack = new Majik.Core.Stack.Stack();
        var caster = facade.Alice;

        var factories = typeof(CardNameAttribute).Assembly.GetTypes()
            .SelectMany(t => t.GetCustomAttributes<CardNameAttribute>().Select(a => (a.Name, Type: t)))
            .GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().Type);

        var inDecks = new Dictionary<string, SortedSet<string>>();
        foreach (var archetype in BotDeckCatalog.Archetypes)
        {
            foreach (var name in BotDeckCatalog.Get(archetype))
                (inDecks.TryGetValue(name, out var s) ? s : inDecks[name] = new SortedSet<string>()).Add(archetype);
            foreach (var name in BotDeckCatalog.GetSideboard(archetype))
                (inDecks.TryGetValue(name, out var s) ? s : inDecks[name] = new SortedSet<string>()).Add(archetype + " (sb)");
        }

        var rows = new StringBuilder();
        rows.AppendLine("name\tkind\tlive\tliveTemplate\tliveSource\tfactory\tfactoryDefMethods\tshape\tdecks");
        foreach (var name in ImplementedCardNames.All.OrderBy(n => n, StringComparer.Ordinal))
        {
            var entity = repo.GetByName(name);
            if (entity?.TypeLine is not { } typeLine) continue;
            if (!typeLine.Contains("Instant") && !typeLine.Contains("Sorcery")) continue;
            if (typeLine.Contains("//")) continue; // split / MDFC / adventure faces: separate paths

            var card = DeckCardShellBuilder.Build(entity);
            SpellDefinition? live = null;
            string liveError = "";
            try { live = resolver(card, caster, stack); }
            catch (Exception ex) { liveError = ex.GetType().Name; }

            var template = live is null ? "" : BindingTemplate(entity, caster, stack);
            var liveSource = live is null ? (liveError == "" ? "none" : "throws:" + liveError) : Source(live.EffectFactory.Method);

            factories.TryGetValue(name, out var factoryType);
            var defMethods = factoryType?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.ReturnType == typeof(SpellDefinition)).Select(m => m.Name).Distinct().ToList() ?? new List<string>();

            string shape = "";
            if (live is not null && factoryType is not null && defMethods.Count > 0)
            {
                var fdef = TryInvoke(factoryType, caster, stack);
                shape = fdef is null ? "factory-def-not-invocable"
                    : SameShape(live, fdef) ? "same-shape" : $"shape-differs(live {Shape(live)} / factory {Shape(fdef)})";
            }

            var kind = Classify(live, liveSource, factoryType, defMethods);
            rows.Append(name).Append('\t').Append(kind).Append('\t').Append(live is null ? "null" : "bound").Append('\t')
                .Append(template).Append('\t').Append(liveSource).Append('\t').Append(factoryType?.Name ?? "").Append('\t')
                .Append(string.Join(",", defMethods)).Append('\t').Append(shape).Append('\t')
                .AppendLine(inDecks.TryGetValue(name, out var d) ? string.Join(", ", d) : "");
        }

        var text = rows.ToString();
        if (Environment.GetEnvironmentVariable("MAJIK_SCAN_OUT") is { } path) File.WriteAllText(path, text);
        output.WriteLine(text);
    }

    private static string Classify(SpellDefinition? live, string liveSource, Type? factoryType, List<string> defMethods)
    {
        var factoryHasDef = defMethods.Count > 0;
        var liveFromFactory = factoryType is not null && liveSource == factoryType.Name;
        if (live is null) return factoryHasDef ? "c:factory-only(live-null)" : "e:nothing(live-null)";
        if (liveFromFactory) return "a:live-uses-factory";
        return factoryHasDef ? "b:template-while-factory-defines" : "d:template-only";
    }

    /// <summary>The outermost type that declares the code of a delegate (a
    /// lambda's closure class is nested in the type that wrote it).</summary>
    private static string Source(MethodInfo m)
    {
        var t = m.DeclaringType;
        while (t?.DeclaringType is not null) t = t.DeclaringType;
        return t?.Name ?? "?";
    }

    private static string BindingTemplate(CardEntity entity, Player caster, Majik.Core.Stack.Stack stack)
    {
        var ctx = new Majik.Core.CardData.SpellTemplates.SpellBindContext(entity, caster, o => o, null, stack);
        foreach (var t in OracleSpellBinder.Registry.OrderedTemplates)
        {
            try { if (t.TryBind(ctx) is not null) return t.Name; }
            catch { /* a template that needs a live manager */ }
        }
        return "(needs live managers)";
    }

    private static SpellDefinition? TryInvoke(Type factoryType, Player caster, Majik.Core.Stack.Stack stack)
    {
        foreach (var m in factoryType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                     .Where(m => m.ReturnType == typeof(SpellDefinition))
                     .OrderBy(m => m.GetParameters().Length))
        {
            var args = m.GetParameters().Select(p =>
                p.ParameterType == typeof(Player) ? caster
                : p.ParameterType == typeof(Func<object, object>) ? (object)(Func<object, object>)(o => o)
                : p.ParameterType == typeof(Majik.Core.Stack.Stack) ? stack
                : p.HasDefaultValue ? p.DefaultValue
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType)
                : null).ToArray();
            try { if (m.Invoke(null, args) is SpellDefinition d) return d; }
            catch { /* try the next overload */ }
        }
        return null;
    }

    private static string Shape(SpellDefinition d) =>
        $"targets[{string.Join("|", d.TargetRequests.Select(r => $"{r.MinTargets}-{r.MaxTargets}"))}] modes={d.Modes.Count} x={d.HasVariableX}";

    private static bool SameShape(SpellDefinition a, SpellDefinition b) => Shape(a) == Shape(b);
}
