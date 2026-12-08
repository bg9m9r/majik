using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// #4148 — state a simulated copy cannot own. A copy owns everything its
/// cards' behaviour reaches through objects (<see cref="SimRebinder"/>), but
/// code can also read or write a static field: process-wide state, shared by
/// the live game and every copy. This inventory lists every static field of
/// the engine that can change while a game runs (not a constant, not an
/// immutable value, not a compiler cache of a capture-free lambda), with what
/// it is. It is exact: a new static field fails this test until it is
/// classified here.
///
/// <list type="bullet">
/// <item><b>Cache</b>: derived from code or card data only (reflection
/// plans, parsed-text caches, interned values); the same for every game.</item>
/// <item><b>Ambient</b>: an AsyncLocal / ThreadStatic scope pushed per game
/// (logical clock, id source, registries): a copy runs on its own async
/// flow, and the sandbox pushes or inherits its own scope.</item>
/// <item><b>Shared</b>: process-wide game state that a copy and the live
/// game can both reach. Shrink-only, each with an item.</item>
/// </list>
/// </summary>
public sealed class ProcessWideStateInventoryTests(ITestOutputHelper output)
{
    /// <summary>Field (Type.Field) → category. Regenerate the list from the test output.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        ["Majik.Core.CardData.Definitions.CardDefRuntime._fallbackController"] = "Shared: a placeholder Player for a card built with no controller; one per process (Majik-Gaming-LLC/majik#4181)",
        ["Majik.Core.CardData.Factories.KlothysGodOfDestinyFactory.<LandManaColor>k__BackingField"] = "Shared: Klothys's land mana colour, one per process instead of a choice per resolution (Majik-Gaming-LLC/majik#4181)",
        ["Majik.Core.CardData.CardRecords.<ProvingGamesByDefault>k__BackingField"] = "Cache: default of GameOptions.UnprovedCardsArePlayable, set once by a test project as it loads (#4884)",
        ["Majik.Core.CardData.FactoryRouting.<RouteThroughNamedFactories>k__BackingField"] = "Cache: build-routing switch set at start-up",
        ["Majik.Core.CardData.Parsing.KeywordRegistry._initialized"] = "Cache: keyword catalogue loaded once",
        ["Majik.Core.CardData.SpellTemplates.ClauseCompositionTemplate._expected"] = "Cache: the decoded clauses of the text whose removal candidates are being tried; derived from card text (Majik-Gaming-LLC/majik#4857)",
        ["Majik.Core.CardData.SpellTemplates.PartialTemplateBinds._unimplemented"] = "Cache: derived from card data",
        ["Majik.Core.CardData.SpellTemplates.SpellTemplateCoverage._probe"] = "Cache: what one whole-text check reads for its removal candidates, set and restored inside the check on its thread; derived from card text (Majik-Gaming-LLC/majik#4857)",
        ["Majik.Core.CardData.SpellTemplates.Templates.Bespoke.SacrificeCostHelpers._costSentences"] = "Cache: derived from card data",
        ["Majik.Core.Costs.ManaPaymentResolver.LastSearchStates"] = "Ambient: diagnostics of the last payment search on this thread",
        ["Majik.Core.Effects.ContinuousEffectsService.t_passes"] = "Ambient: per-thread re-entry guard",
        ["Majik.Core.Game.EngineDiagnostics.Reported"] = "Ambient: diagnostics sink",
        ["Majik.Core.Game.LoopSafetyNet.<StepObserver>k__BackingField"] = "Ambient: test observer seam",
        ["Majik.Core.Simulation.SimRebinder._judging"] = "Ambient: per-thread guard of the immutability judgement",
    };

    [Fact]
    public void EveryMutableStaticField_IsClassified()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var tables = 0;
        foreach (var t in typeof(SimRebinder).Assembly.GetTypes())
        {
            if (IsCompilerGenerated(t)) continue;
            if (t.ContainsGenericParameters) continue;
            foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (f.IsLiteral) continue;
                if (f.Name.StartsWith("<>", StringComparison.Ordinal)) continue;
                // A readonly field is a table built once with its type (a
                // lookup, a parse cache, an ambient store); it is counted, not
                // listed. A field that can be reassigned is listed.
                if (f.IsInitOnly)
                {
                    if (!Immutable(f)) tables++;
                    continue;
                }
                found.Add($"{t.FullName}.{f.Name}");
            }
        }
        output.WriteLine($"TABLES {tables} readonly static fields holding a mutable-typed value");
        foreach (var name in found) output.WriteLine($"STATIC {name} {(Known.TryGetValue(name, out var k) ? k : "UNCLASSIFIED")}");
        found.Except(Known.Keys).Should().BeEmpty("every static field that can change while a game runs is classified (#4148)");
        Known.Keys.Except(found).Should().BeEmpty("the list is exact: remove a field that is gone");
    }

    private static bool IsCompilerGenerated(Type t)
    {
        for (var c = t; c != null; c = c.DeclaringType)
            if (c.Name.Contains('<', StringComparison.Ordinal) || c.IsDefined(typeof(CompilerGeneratedAttribute), false)) return true;
        return false;
    }

    private static bool Immutable(FieldInfo f)
    {
        object? v;
        try { v = f.GetValue(null); }
        catch (Exception) { return false; }
        if (v is null) return SimRebinder.IsLeaf(f.FieldType);
        if (v is Delegate d) return d.Target is null || SimRebinder.IsLeaf(d.Target.GetType());
        if (v is Array { Length: 0 }) return true;
        return SimRebinder.IsLeaf(v.GetType());
    }
}
