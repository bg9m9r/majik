using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJK0002 — a write to a player's life total or poison count. The setters are
/// internal, so every card factory can reach them. BannedApiAnalyzers bans a
/// whole property (reads included), not one accessor, so the writes are matched
/// here and counted in the same baseline.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RawSetterAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJK0002";

    private const string PlayerType = "Majik.Core.Players.Player";

    // The message follows RS0030's shape: the quoted part is the baseline key.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Raw write of a player's life total or poison count",
        messageFormat: "The symbol 'Player.{0}.set' is banned in this project: {1}",
        category: "ApiDesign",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly ImmutableDictionary<string, string> Setters =
        ImmutableDictionary<string, string>.Empty
            .Add("LifeTotal", "use Fx.GainLife / Fx.LoseLife (a set life total is a gain or a loss, CR 119.5)")
            .Add("PoisonCounters", "use PlayerCountersService.Add or Player.AddCounters (CR 122, 614)");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Analyze, OperationKind.PropertyReference);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        var property = reference.Property;
        if (!Setters.TryGetValue(property.Name, out var advice)
            || property.ContainingType?.ToDisplayString() != PlayerType
            || !IsWritten(reference))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, reference.Syntax.GetLocation(), property.Name, advice));
    }

    private static bool IsWritten(IOperation reference) => reference.Parent switch
    {
        IAssignmentOperation assignment => assignment.Target == reference,
        IIncrementOrDecrementOperation => true,
        // (a.LifeTotal, b.LifeTotal) = (x, y)
        ITupleOperation tuple => IsWritten(tuple),
        _ => false,
    };
}
