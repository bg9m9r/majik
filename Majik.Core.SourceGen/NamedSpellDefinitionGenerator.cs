using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Majik.Core.SourceGen;

/// <summary>
/// Emits the name -> spell-definition dispatch for instants and sorceries.
/// A <c>[CardName]</c> factory opts in by declaring
/// <c>public static SpellDefinition Definition(SpellBindContext ctx)</c>; the
/// generator maps each of the factory's registered names to that method in
/// <c>Majik.Core.CardData.NamedSpellDefinitions.Generated</c>, which the cast
/// path (<c>ScryfallCardFactory.LookupSpellDefinition</c>) consults. One
/// signature, one table: a card's real-game definition is the one its
/// factory declares, never a test-only builder.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class NamedSpellDefinitionGenerator : IIncrementalGenerator
{
    private const string AttributeFullName = "Majik.Core.CardData.Factories.CardNameAttribute";

    private static readonly DiagnosticDescriptor DuplicateDescriptor = new(
        id: "MJK004",
        title: "Duplicate spell definition for a card name",
        messageFormat: "Card name '{0}' has a Definition(SpellBindContext) on more than one factory ('{1}' and '{2}')",
        category: "Majik.CardData",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var entries = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AttributeFullName,
                predicate: static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax,
                transform: static (ctx, _) => Transform(ctx))
            .Where(static e => e is not null)
            .Select(static (e, _) => e!)
            .Collect();

        context.RegisterSourceOutput(entries, static (spc, list) => Emit(spc, list));
    }

    private static Entry? Transform(GeneratorAttributeSyntaxContext ctx)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol cls) return null;
        var hasDefinition = cls.GetMembers("Definition").OfType<IMethodSymbol>().Any(m =>
            m.IsStatic
            && m.DeclaredAccessibility == Accessibility.Public
            && m.Parameters.Length == 1
            && m.Parameters[0].Type.Name == "SpellBindContext"
            && m.ReturnType.Name == "SpellDefinition");

        string? adapter = null;
        if (!hasDefinition)
        {
            adapter = Adapter(cls);
            if (adapter is null) return null;
        }

        var names = ctx.Attributes
            .Where(a => a.ConstructorArguments.Length > 0 && a.ConstructorArguments[0].Value is string s && !string.IsNullOrWhiteSpace(s))
            .Select(a => (string)a.ConstructorArguments[0].Value!)
            .ToImmutableArray();
        if (names.Length == 0) return null;

        return new Entry(
            cls.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            names,
            cls.Locations.FirstOrDefault(),
            adapter);
    }

    /// <summary>The builder methods a factory names its whole-card spell
    /// definition with, in order of preference.</summary>
    private static readonly string[] BuilderNames = { "BuildSpellDefinition", "BuildDefinition" };

    /// <summary>
    /// #3847 — a factory written before <c>Definition(SpellBindContext)</c>
    /// declares its whole-card definition as <c>BuildSpellDefinition(...)</c>
    /// or <c>BuildDefinition(...)</c> taking the services it needs. When every
    /// parameter is one the bind context supplies, the generator calls it with
    /// them: the same call a hand-written <c>Definition</c> makes. Of several
    /// overloads, the one taking the most context wins. A factory whose
    /// builder needs anything else is not adapted (it keeps its template, if
    /// any). Returns the lambda body, or null.
    /// </summary>
    private static string? Adapter(INamedTypeSymbol cls)
    {
        var typeName = cls.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        foreach (var builder in BuilderNames)
        {
            string? best = null;
            var bestCount = -1;
            var bestLive = false;
            var bestNeeds = new List<string>();
            foreach (var m in cls.GetMembers(builder).OfType<IMethodSymbol>())
            {
                if (!m.IsStatic || m.DeclaredAccessibility != Accessibility.Public
                    || m.ReturnType.Name != "SpellDefinition" || m.IsGenericMethod) continue;
                var args = new List<string>();
                var needs = new List<string>();
                var live = false;
                var ok = true;
                foreach (var p in m.Parameters)
                {
                    var arg = Argument(p, ref live);
                    if (arg is null) { ok = false; break; }
                    if (arg.Length > 0) args.Add(p.Name + ": " + arg);
                    if (arg.StartsWith("ctx.") && arg.EndsWith("!")) needs.Add(arg.Substring(0, arg.Length - 1) + " is null");
                }
                if (!ok || args.Count <= bestCount) continue;
                bestCount = args.Count;
                bestLive = live;
                bestNeeds = needs;
                best = typeName + "." + builder + "(" + string.Join(", ", args) + ")";
            }
            if (best is null) continue;
            // A context without a service the builder requires (a bind outside
            // a game: legality checks, inventories) gets no definition (null),
            // and the factory goes on to the next binding path, rather than a
            // builder that throws.
            if (bestNeeds.Count > 0)
                best = "(" + string.Join(" || ", bestNeeds) + ") ? null! : " + best;
            return bestLive
                ? "ctx => { var live = new global::Majik.Core.CardData.LiveResolution(); return global::Majik.Core.CardData.LiveResolution.Attach(" + best + ", live); }"
                : "ctx => " + best;
        }
        return null;
    }

    /// <summary>A game service: a builder that does not accept null gets the
    /// live game's service, which a cast in a game always has.</summary>
    private static string Service(IParameterSymbol p, string expr) =>
        p.Type.NullableAnnotation == NullableAnnotation.Annotated ? expr : expr + "!";

    /// <summary>The bind-context expression for one builder parameter; ""
    /// to leave an optional parameter at its default; null when the context
    /// has nothing of that type.</summary>
    private static string? Argument(IParameterSymbol p, ref bool live)
    {
        var t = p.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)
            .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        switch (t)
        {
            case "global::Majik.Core.CardData.SpellTemplates.SpellBindContext": return "ctx";
            case "global::Majik.Core.Players.Player": return "ctx.Caster";
            case "global::System.Func<object, object>": return "ctx.Resolver";
            case "global::Majik.Core.Stack.Stack": return Service(p, "ctx.Stack");
            case "global::Majik.Core.Services.ZoneService": return Service(p, "ctx.Zones");
            case "global::Majik.Core.Effects.ReplacementBus": return Service(p, "ctx.Replacements");
            case "global::Majik.Core.Effects.ContinuousEffectsService": return Service(p, "ctx.Effects");
            case "global::Majik.Core.Abilities.TriggerManager": return Service(p, "ctx.Triggers");
            case "global::Majik.Core.Events.IEventBus": return Service(p, "ctx.EventBus");
            case "global::System.Collections.Generic.IReadOnlyList<global::Majik.Core.Players.Player>":
            case "global::System.Collections.Generic.IEnumerable<global::Majik.Core.Players.Player>":
            case "global::System.Collections.Generic.IReadOnlyCollection<global::Majik.Core.Players.Player>":
                return "ctx.Players ?? new[] { ctx.Caster }";
            case "global::Majik.Core.Cards.ICard":
                return p.Type.NullableAnnotation == NullableAnnotation.Annotated || p.HasExplicitDefaultValue ? "ctx.Card" : "ctx.Card!";
            case "global::System.Func<global::Majik.Core.Game.TurnState>":
            case "global::System.Func<global::Majik.Core.Game.TurnState?>":
                live = true;
                return "() => live.TurnState";
        }
        // A player's choice the bind context cannot supply: an agent, or a
        // picker for a colour or quality. Left unbound, the builder makes the
        // choice itself (the first creature, white), not the player who makes
        // it (CR 701.16a, 608.2d), so it is not adapted.
        if (IsChoice(p, t)) return null;
        if (p.HasExplicitDefaultValue) return "";
        return null;
    }

    /// <summary>Whether <paramref name="p"/> is a player's choice: an agent
    /// (<c>IPlayerAgent</c>) or a picker delegate (<c>ColorPicker</c>,
    /// <c>QualityPicker</c>, a <c>colorPicker</c> function).</summary>
    private static bool IsChoice(IParameterSymbol p, string type) =>
        type == "global::Majik.Core.Players.Agents.IPlayerAgent"
        || p.Type.Name.EndsWith("Picker", System.StringComparison.Ordinal)
        || p.Name.EndsWith("Picker", System.StringComparison.Ordinal)
        || p.Name.EndsWith("Agent", System.StringComparison.Ordinal)
        || p.Name.EndsWith("Chooser", System.StringComparison.Ordinal);

    private static void Emit(SourceProductionContext spc, ImmutableArray<Entry> entries)
    {
        var map = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var e in entries.OrderBy(e => e.TypeName, StringComparer.Ordinal))
        {
            foreach (var name in e.Names)
            {
                if (map.TryGetValue(name, out var prior))
                {
                    // A declared Definition outranks an adapted builder.
                    if (e.Adapter is not null) continue;
                    if (prior.Adapter is not null) { map[name] = e; continue; }
                    spc.ReportDiagnostic(Diagnostic.Create(DuplicateDescriptor, e.Location, name, prior.TypeName, e.TypeName));
                    continue;
                }
                map[name] = e;
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("// Generated by Majik.Core.SourceGen.NamedSpellDefinitionGenerator.");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("namespace Majik.Core.CardData;");
        sb.AppendLine();
        sb.AppendLine("public static partial class NamedSpellDefinitions");
        sb.AppendLine("{");
        AppendTable(sb, "Generated", map.Where(kv => kv.Value.Adapter is null));
        AppendTable(sb, "Adapted", map.Where(kv => kv.Value.Adapter is not null));
        sb.AppendLine("}");
        spc.AddSource("NamedSpellDefinitions.g.cs", sb.ToString());
    }

    private static void AppendTable(StringBuilder sb, string field, IEnumerable<KeyValuePair<string, Entry>> entries)
    {
        sb.Append("    private static readonly global::System.Collections.Generic.Dictionary<string, global::System.Func<global::Majik.Core.CardData.SpellTemplates.SpellBindContext, global::Majik.Core.Game.SpellDefinition>> ")
          .Append(field).AppendLine(" =");
        sb.AppendLine("        new(global::System.StringComparer.Ordinal)");
        sb.AppendLine("        {");
        foreach (var kv in entries)
        {
            sb.Append("            [").Append(Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(kv.Key, quote: true)).Append("] = ")
              .Append(kv.Value.Adapter ?? kv.Value.TypeName + ".Definition").AppendLine(",");
        }
        sb.AppendLine("        };");
    }

    private sealed record Entry(string TypeName, ImmutableArray<string> Names, Location? Location, string? Adapter);
}
