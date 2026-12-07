using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB04 — constructing a class derived from a game service or from Player
/// (#4512). <c>BannedSymbols.GameConstruction.txt</c> bans the constructors by
/// id, which a subclass (a recording bus, say) would walk past: its own
/// constructor has another id and calls the base one implicitly.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ServiceSubclassAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB04";

    /// <summary>The types only GameBuilder and the game's own driver construct:
    /// the same ones whose constructors the ban list names.</summary>
    public static readonly ImmutableArray<string> GameTypes = ImmutableArray.Create(
        "Majik.Core.Abilities.TriggerManager",
        "Majik.Core.Combat.CombatFlow",
        "Majik.Core.Effects.ContinuousEffectsService",
        "Majik.Core.Effects.ReplacementBus",
        "Majik.Core.Events.EventBus",
        "Majik.Core.Game.GameDriver",
        "Majik.Core.Game.GameServices",
        "Majik.Core.Game.PriorityLoop",
        "Majik.Core.Game.PriorityManager",
        "Majik.Core.Game.TurnDriver",
        "Majik.Core.Players.Player",
        "Majik.Core.Rules.StateBasedActions",
        "Majik.Core.Services.StackResolver",
        "Majik.Core.Services.ZoneService",
        "Majik.Core.Stack.Stack");

    // The message follows RS0030's shape: the quoted part is the baseline key.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Construction of a subclass of a game service",
        messageFormat: "The symbol 'new subclass of {0}' is banned in this project: it is a hand-built {0}; use the one GameBuilder made (TestGame.Services in a test)",
        category: "ApiDesign",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Analyze, OperationKind.ObjectCreation);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var created = (context.Operation as IObjectCreationOperation)?.Type;
        for (var type = created?.BaseType; type is not null; type = type.BaseType)
        {
            if (!GameTypes.Contains(type.ToDisplayString())) continue;

            context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), type.Name));
            return;
        }
    }
}
