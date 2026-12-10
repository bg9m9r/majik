using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB11 — a <c>switch</c> statement or expression whose governing type is one of the closed
/// definition hierarchies (<c>EffectDef</c>, <c>CostDef</c>, <c>Affected</c>, <c>QuantityDef</c>,
/// <c>LinkDef</c>, <c>FrameDef</c>). A definition's behaviour is a member of its record (L5, #4623,
/// R1 and R14): a new kind adds a leaf file and nothing else. A switch over the kinds is the
/// per-kind interpreter that the design replaces, and it grows by a case for every new kind.
/// <c>Layers.AbilityDef</c> is the layer engine's own view and is not in the list. No baseline.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DefinitionSwitchAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB11";

    private static readonly ImmutableArray<string> Hierarchies = ImmutableArray.Create(
        "Majik.Core.Definitions.EffectDef",
        "Majik.Core.Definitions.CostDef",
        "Majik.Core.Definitions.Affected",
        "Majik.Core.Definitions.QuantityDef",
        "Majik.Core.Definitions.LinkDef",
        "Majik.Core.Definitions.FrameDef");

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Switch over a definition kind",
        messageFormat: "A switch over '{0}' interprets the kinds in one place: put the behaviour on the record (an internal abstract member of '{0}') so a new kind is one leaf file",
        category: "ApiDesign",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // The engine's list, or the bot's (Majik.Bot imports only the player-pick list).
            if (!GuardLists.Has(start.Options, GuardLists.Engine)
                && !GuardLists.Has(start.Options, GuardLists.PlayerPick)) return;

            var roots = ImmutableHashSet.CreateBuilder<ISymbol>(SymbolEqualityComparer.Default);
            foreach (var name in Hierarchies)
            {
                if (start.Compilation.GetTypeByMetadataName(name) is { } type) roots.Add(type);
            }

            if (roots.Count == 0) return;
            var set = roots.ToImmutable();

            start.RegisterOperationAction(c => Analyze(c, set, ((ISwitchOperation)c.Operation).Value, c.Operation.Syntax),
                OperationKind.Switch);
            start.RegisterOperationAction(c => Analyze(c, set, ((ISwitchExpressionOperation)c.Operation).Value, c.Operation.Syntax),
                OperationKind.SwitchExpression);
        });
    }

    private static void Analyze(
        OperationAnalysisContext context, ImmutableHashSet<ISymbol> roots, IOperation value, SyntaxNode syntax)
    {
        for (var type = value.Type; type is not null; type = type.BaseType)
        {
            if (!roots.Contains(type.OriginalDefinition)) continue;
            context.ReportDiagnostic(Diagnostic.Create(Rule, syntax.GetLocation(), type.Name));
            return;
        }
    }
}
