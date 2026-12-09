using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Game;
using Majik.Core.Simulation;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4148, #5136 — process-wide state in the engine, the facade and the bot: a
/// static field that can change while a game runs is shared by every game in
/// the process (and by a game and its simulated copies), so parallel games and
/// tests can reach each other's. A static field is listed here when it can be
/// reassigned, or is <c>readonly</c> and holds something that can be written: a
/// collection declared with a mutable type, or an object of ours with mutable
/// state. The list is exact, and it only shrinks (<see cref="TheListOnlyShrinks"/>).
///
/// <para>State of a game belongs on the game (<see cref="Game.Game"/>,
/// <see cref="GameServices"/>) or on its objects. A lookup table that is never
/// written is declared with a read-only type (<c>IReadOnlyDictionary</c>,
/// <c>IReadOnlySet</c>, <c>FrozenSet</c>), which is not listed. A
/// <c>ConditionalWeakTable</c> of the engine is not listed either:
/// <c>ObjectStateClassificationTests</c> and <c>SideTablesFollowTheCopyTests</c>
/// hold those.</para>
///
/// <list type="bullet">
/// <item><b>Table</b>: filled as its type loads and not written after.</item>
/// <item><b>Cache</b>: derived from code or card data only (reflection plans,
/// parsed-text memos); the same for every game.</item>
/// <item><b>Ambient</b>: an AsyncLocal / ThreadStatic scope, so each game or
/// test flow has its own. The registry stores still have a process-wide
/// fallback outside a game (#4519).</item>
/// <item><b>Host</b>: a process's configuration, throttle or diagnostic sink;
/// no rule of a game reads it.</item>
/// <item><b>Shared</b>: process-wide game state. A defect, each with an item.</item>
/// </list>
/// </summary>
[Trait("Category", "Guard")]
public sealed partial class ProcessWideStateInventoryTests(ITestOutputHelper output)
{
    private const string ThisFile = "Majik.Core.Api.Tests/ProcessWideStateInventoryTests.cs";

    private static readonly Assembly[] Engine =
        [typeof(SimRebinder).Assembly, typeof(GameFacade).Assembly, typeof(Majik.Bot.BotSeat).Assembly];

    /// <summary>Type.Field → category and what it is.</summary>
    private static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Majik.Bot.Decks.BotDeckAvailability.Shared"] = "Cache: which bot decks the engine plays",
        ["Majik.Bot.Decks.BotDeckCatalog._decks"] = "Table: printed or rules data",
        ["Majik.Bot.Frozen.FB1.DirectDamageRecognizer.Cache"] = "Cache: derived from code or card data",
        ["Majik.Bot.Heuristic.PrintedAbilityEffects.Cache"] = "Cache: derived from code or card data",
        ["Majik.Bot.Heuristic.TargetEffect.AuraCache"] = "Cache: derived from code or card data",
        ["Majik.Bot.Heuristic.TargetEffect.Cache"] = "Cache: derived from code or card data",
        ["Majik.Bot.OpponentModel.MetagamePrior.Normalized"] = "Cache: derived from code or card data",
        ["Majik.Bot.Search.DirectDamageRecognizer.Cache"] = "Cache: derived from code or card data",
        ["Majik.Bot.Search.ManaValueLockX.Cache"] = "Cache: derived from code or card data",
        ["Majik.Bot.Search.SearchConcurrencyGate._shared"] = "Host: how many searches run at once",
        ["Majik.Bot.Strategies.DeckStrategyRegistry._cache"] = "Cache: derived from code or card data",
        ["Majik.Core.Abilities.KeywordEnforcement.RowOf"] = "Table: printed or rules data",
        ["Majik.Core.Abilities.KeywordMarkers.ReadFromMarker"] = "Table: printed or rules data",
        ["Majik.Core.Abilities.KeywordMarkers.TriggerBuiltByBinder"] = "Table: printed or rules data",
        ["Majik.Core.Abilities.KeywordNames.ByName"] = "Table: printed or rules data",
        ["Majik.Core.Abilities.ResolutionContext.<Legacy>k__BackingField"] = "Table: the context of no resolution; it names no player or game",
        ["Majik.Core.Abilities.TriggerManagerRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Abilities.TriggeredAbility.<CrossTargetReads>k__BackingField"] = "Host: a diagnostic the full-game gate reads",
        ["Majik.Core.Abilities.TriggeredAbility.Resolving"] = "Ambient: the ability resolving on this flow",
        ["Majik.Core.Api.GameFacade.<OnEngineDiagnostic>k__BackingField"] = "Host: the process's diagnostic sink",
        ["Majik.Core.Api.GameFacade.<OnEventHandlerError>k__BackingField"] = "Host: the process's diagnostic sink",
        ["Majik.Core.CardData.AdditiveLandSubtypeBinder.SubtypeByName"] = "Table: printed or rules data",
        ["Majik.Core.CardData.AuraEnchant.ByName"] = "Cache: derived from code or card data",
        ["Majik.Core.CardData.CardNameAliases._map"] = "Table: printed or rules data",
        ["Majik.Core.CardData.CardRecords.<ProvingGamesByDefault>k__BackingField"] = "Host: the test projects build games that play unproved cards",
        ["Majik.Core.CardData.CardRecords.Verdicts"] = "Cache: whether a card is proved, from the embedded records",
        ["Majik.Core.CardData.ConditionalEntersTappedBinder.SubtypeByPlural"] = "Table: printed or rules data",
        ["Majik.Core.CardData.Definitions.CardDefRuntime._fallbackController"] = "Shared: the controller of a definition effect built with none (#4181)",
        ["Majik.Core.CardData.Factories.KlothysGodOfDestinyFactory.<LandManaColor>k__BackingField"] = "Shared: the colour a test or host gives the land mana (#4181)",
        ["Majik.Core.CardData.Factories.MazemindTomeFactory.ThresholdTriggerDef"] = "Table: printed or rules data",
        ["Majik.Core.CardData.FactoryRouting.<RouteThroughNamedFactories>k__BackingField"] = "Host: how the process builds cards",
        ["Majik.Core.CardData.LandActivatedAbilityBinder.GrantableKeywords"] = "Table: printed or rules data",
        ["Majik.Core.CardData.LandsBuiltByDefinition.BuiltFromText"] = "Table: printed or rules data",
        ["Majik.Core.CardData.ManlandBinder.ColorWords"] = "Table: printed or rules data",
        ["Majik.Core.CardData.NamedSpellDefinitions.Adapted"] = "Table: printed or rules data",
        ["Majik.Core.CardData.NamedSpellDefinitions.Generated"] = "Table: printed or rules data",
        ["Majik.Core.CardData.NewCards.Awaiting"] = "Table: printed or rules data",
        ["Majik.Core.CardData.OracleLandActivatedAbilityBinder.SubtypeByName"] = "Table: printed or rules data",
        ["Majik.Core.CardData.OracleSpellBinder._composer"] = "Cache: clauses bound from card text",
        ["Majik.Core.CardData.OracleSpellBinder._convoke"] = "Table: printed or rules data",
        ["Majik.Core.CardData.OracleSpellBinder._modal"] = "Table: printed or rules data",
        ["Majik.Core.CardData.OracleSpellBinder._strive"] = "Table: printed or rules data",
        ["Majik.Core.CardData.Parsing.KeywordRegistry._initialized"] = "Cache: the keyword catalogue is loaded",
        ["Majik.Core.CardData.Parsing.KeywordRegistry._keywords"] = "Cache: the keyword catalogue",
        ["Majik.Core.CardData.Parsing.PrintedKeywordLines.Qualified"] = "Table: printed or rules data",
        ["Majik.Core.CardData.PrintedCastWays.ByName"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.ClauseCompositionTemplate._expected"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.OracleTextNormalizer.FoldedCache"] = "Cache: derived from code or card data",
        ["Majik.Core.CardData.SpellTemplates.OracleTextNormalizer.ForCardCache"] = "Cache: derived from code or card data",
        ["Majik.Core.CardData.SpellTemplates.PartialTemplateBinds.BuiltInDeck"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.PartialTemplateBinds.Implemented"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.PartialTemplateBinds.KeepTemplate"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.PartialTemplateBinds._unimplemented"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.SpellTemplateBindHelper.ExtractCache"] = "Cache: derived from code or card data",
        ["Majik.Core.CardData.SpellTemplates.SpellTemplateCoverage.Cache"] = "Cache: derived from code or card data",
        ["Majik.Core.CardData.SpellTemplates.SpellTemplateCoverage._probe"] = "Cache: the registry coverage is measured with",
        ["Majik.Core.CardData.SpellTemplates.SpellTemplateRegistry.Log"] = "Host: the template log sink",
        ["Majik.Core.CardData.SpellTemplates.SweepDescription.<Every>k__BackingField"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.Templates.Bespoke.SacrificeCostHelpers._costSentences"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.Templates.Misc.AttackingCreaturesPumpTemplate.Attacking"] = "Table: printed or rules data",
        ["Majik.Core.CardData.SpellTemplates.UnchargedAdditionalCosts.List"] = "Table: printed or rules data",
        ["Majik.Core.CardData.ThreeSeatProofs.Proved"] = "Table: the embedded three-seat table",
        ["Majik.Core.CardData.ThreeSeatProofs.Refusals"] = "Cache: refusals read from the three-seat table",
        ["Majik.Core.Combat.AttackRestrictionRegistryProvider._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Costs.ManaPaymentResolver.BudgetOverride"] = "Ambient: a search budget for the current flow",
        ["Majik.Core.Costs.ManaPaymentResolver.LastSearchStates"] = "Ambient: the last search's size, per thread",
        ["Majik.Core.Decisions.PlayerDecisions.ByHand"] = "Ambient: asks a player who is in no game, through the registry (#4519)",
        ["Majik.Core.Effects.ContinuousEffectsService+KeywordCounters.None"] = "Table: no counters; its cursor never moves",
        ["Majik.Core.Effects.ContinuousEffectsService.t_passes"] = "Ambient: layer passes on this thread",
        ["Majik.Core.Effects.ContinuousEffectsServiceProvider._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Effects.CreatureTypes._creatureSet"] = "Table: printed or rules data",
        ["Majik.Core.Effects.CreatureTypes._printed"] = "Table: printed or rules data",
        ["Majik.Core.Effects.DamageFunnel.Depth"] = "Ambient: damage being dealt on this flow",
        ["Majik.Core.Effects.DamageFunnel.Open"] = "Ambient: damage being dealt on this flow",
        ["Majik.Core.Effects.DamageSourceScope.Resolving"] = "Ambient: the damage source of this flow",
        ["Majik.Core.Effects.UntapStepRestrictions._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Events.EventBusRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Game.AdditionalCombatRegistryProvider._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Game.DeterministicIdScope._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Game.EngineDiagnostics.Collecting"] = "Ambient: the fault collector of this flow",
        ["Majik.Core.Game.EngineDiagnostics.Reported"] = "Host: contained faults, for the host to read",
        ["Majik.Core.Game.EngineFlow.Owner"] = "Ambient: which game this flow runs",
        ["Majik.Core.Game.GamePlayersRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Game.LogicalClockScope._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Game.LogicalClockScope._fallback"] = "Ambient: the clock of code outside any game (#4519)",
        ["Majik.Core.Game.LoopSafetyNet.<StepObserver>k__BackingField"] = "Host: a watcher of loop steps",
        ["Majik.Core.Game.LoopSafetyNet.ActionLimitOverride"] = "Ambient: a limit for the current flow",
        ["Majik.Core.Game.LoopSafetyNet.StackDepthLimitOverride"] = "Ambient: a limit for the current flow",
        ["Majik.Core.Game.SpellSupport.CastableByName"] = "Cache: derived from code or card data",
        ["Majik.Core.Game.TimestampAuthority.<Current>k__BackingField"] = "Ambient: stamps outside any game, from the clock of the flow",
        ["Majik.Core.Keywords.ExertLinkedEffects.Keywords"] = "Table: printed or rules data",
        ["Majik.Core.Keywords.KeywordActionFamilies.ByName"] = "Table: printed or rules data",
        ["Majik.Core.Players.Agents.AgentRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Players.ControlPlayerRegistryProvider._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Random.GameRandomRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Rules.ActivatedAbilityRestrictions._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Rules.CastingRestrictions._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Rules.FlashGrantRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Rules.IndestructibleGrantRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Rules.PlayerStaticAbilities._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Rules.SkipDrawRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Rules.ZonePlayPermissions._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Services.ZoneServiceRegistry._ambient"] = "Ambient: the running game's store",
        ["Majik.Core.Simulation.SimRebinder.FieldCache"] = "Cache: derived from code or card data",
        ["Majik.Core.Simulation.SimRebinder.FixupPlans"] = "Cache: derived from code or card data",
        ["Majik.Core.Simulation.SimRebinder.KindCache"] = "Cache: derived from code or card data",
        ["Majik.Core.Simulation.SimRebinder.PlayersProviderTypes"] = "Cache: derived from code or card data",
        ["Majik.Core.Simulation.SimRebinder._judging"] = "Ambient: the types being judged, per thread",
        ["Majik.Core.Simulation.SimSideTables.ForType"] = "Cache: derived from code or card data",
        ["Majik.Core.Targeting.TargetCandidateService.NeutralWords"] = "Table: printed or rules data",
        ["Majik.Core.Targeting.TargetCandidateService.PermissiveSpec"] = "Table: printed or rules data",
        ["Majik.Core.Tokens.TokenFactory.BasicLandOntoTheBattlefieldTapped"] = "Table: printed or rules data",
        ["Majik.Core.Tokens.TokenFactory.EachOpponentLosesOne"] = "Table: printed or rules data",
        ["Majik.Core.Tokens.TokenFactory.ScryOne"] = "Table: printed or rules data",
        ["Majik.Core.ValueObjects.ManaCost.ParseCache"] = "Cache: derived from code or card data",
    };

    [Fact]
    public void EveryStaticFieldThatCanChange_IsClassified()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var t in Engine.SelectMany(a => a.GetTypes()))
        {
            if (IsCompilerGenerated(t)) continue;
            foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (f.IsLiteral || f.Name.StartsWith("<>", StringComparison.Ordinal)) continue;
                if (f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(ConditionalWeakTable<,>)
                    && t.Assembly == typeof(SimRebinder).Assembly) continue;
                if (f.IsInitOnly && !HoldsState(f.FieldType, Value(f))) continue;
                found.Add($"{t.FullName}.{f.Name}");
            }
        }

        foreach (var name in found.Except(Known.Keys)) output.WriteLine($"UNCLASSIFIED {name}");
        found.Except(Known.Keys).Should().BeEmpty(
            "a static field that can change is shared by every game in the process: keep the state on the game, "
            + "or declare a lookup table with a read-only type");
        Known.Keys.Except(found).Should().BeEmpty("the list is exact: remove a field that is gone");
        Known.Values.Should().OnlyContain(v => Category().IsMatch(v), "each row starts with its category");
        Known.Values.Where(v => v.StartsWith("Shared:", StringComparison.Ordinal))
            .Should().OnlyContain(v => v.Contains('#'), "process-wide game state names the item that removes it");
    }

    [Fact]
    public void TheListOnlyShrinks() =>
        Ratchet.Rises("process-wide-state", tree => Row()
                // main has no list until this change lands: nothing to compare with.
                .Matches(tree.Read(ThisFile) ?? Ratchet.Working.Read(ThisFile)!)
                .ToDictionary(m => m.Groups["field"].Value, _ => 1))
            .Should().BeEmpty("new process-wide state is not added: keep it on the game");

    [GeneratedRegex(@"^\s*\[""(?<field>Majik\.[^""]+)""\]\s*=", RegexOptions.Multiline)]
    private static partial Regex Row();

    [GeneratedRegex("^(Table|Cache|Ambient|Host|Shared): ")]
    private static partial Regex Category();

    private static object? Value(FieldInfo f)
    {
        if (f.DeclaringType!.ContainsGenericParameters) return null;
        try { return f.GetValue(null); }
        catch (Exception) { return null; }
    }

    private static readonly IReadOnlySet<Type> Containers = new HashSet<Type>
    {
        typeof(List<>), typeof(Dictionary<,>), typeof(HashSet<>), typeof(SortedDictionary<,>), typeof(SortedList<,>),
        typeof(SortedSet<>), typeof(Queue<>), typeof(Stack<>), typeof(LinkedList<>), typeof(PriorityQueue<,>),
        typeof(System.Collections.Concurrent.ConcurrentDictionary<,>), typeof(System.Collections.Concurrent.ConcurrentBag<>),
        typeof(System.Collections.Concurrent.ConcurrentQueue<>), typeof(System.Collections.Concurrent.ConcurrentStack<>),
        typeof(ConditionalWeakTable<,>), typeof(AsyncLocal<>), typeof(ThreadLocal<>), typeof(StrongBox<>),
        typeof(System.Collections.ObjectModel.ObservableCollection<>), typeof(AmbientRegistryStore<>),
        typeof(Hashtable), typeof(ArrayList), typeof(StringBuilder),
    };

    /// <summary>Whether a <c>readonly</c> field of this type can be written
    /// into: a collection declared with a mutable type, or an object of ours
    /// that has one (a store or a registry) or a member that can be reassigned
    /// (a counter), unless the copier judges it immutable. A field declared with a read-only
    /// interface is a table; so is an array (written once, as a literal). The
    /// objects of ours an object holds are followed to any depth, by the
    /// declared types of their fields.</summary>
    private static bool HoldsState(Type declared, object? value)
    {
        var t = Nullable.GetUnderlyingType(declared) ?? declared;
        if (IsContainer(t)) return true;
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Lazy<>))
            return IsContainer(t.GetGenericArguments()[0]);
        if (t.IsArray || t.IsPrimitive || t.IsEnum) return false;
        if (t.IsInterface && typeof(IEnumerable).IsAssignableFrom(t)) return false;
        return Reaches(value?.GetType() ?? t, []);
    }

    private static bool Reaches(Type type, HashSet<Type> seen)
    {
        // Card definition data: a factory declares it once and the builder
        // reads it (its members are settable only while it is written).
        if (typeof(Majik.Core.CardData.Definitions.CardDefinition).IsAssignableFrom(type) || !seen.Add(type)) return false;

        for (var c = type; c is not null && Engine.Contains(c.Assembly) && !c.IsEnum; c = c.BaseType)
        {
            foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (IsContainer(f.FieldType) || (!f.IsInitOnly && !SimRebinder.IsLeaf(c)) || Reaches(f.FieldType, seen)) return true;
        }

        return false;
    }

    private static bool IsContainer(Type t) => Containers.Contains(t.IsGenericType ? t.GetGenericTypeDefinition() : t);

    private static bool IsCompilerGenerated(Type t)
    {
        for (var c = t; c != null; c = c.DeclaringType)
            if (c.Name.Contains('<', StringComparison.Ordinal) || c.IsDefined(typeof(CompilerGeneratedAttribute), false)) return true;
        return false;
    }
}
