using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB02 — a write through a setter that code outside its funnel can reach.
/// BannedApiAnalyzers bans a whole property (reads included), not one accessor,
/// so the writes are matched here and counted in the same baseline.
/// <list type="bullet">
/// <item>In the engine: a player's life total or poison count. The setters are
/// internal, so every card factory can reach them.</item>
/// <item>In the tests: a card's zone (#4665). In a game only the zone service
/// moves a card, so the write is ignored and a test can pass without testing
/// anything.</item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RawSetterAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB02";

    // The message follows RS0030's shape: the quoted part is the baseline key.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Raw write of a life total, poison count or card zone",
        messageFormat: "The symbol '{0}.set' is banned in this project: {1}",
        category: "ApiDesign",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <summary>The watched setters; each is on where its ban list is
    /// (<see cref="GuardLists"/>).</summary>
    public static readonly ImmutableArray<(string Type, string Property, string List, string Advice)> Setters =
        ImmutableArray.Create(
            ("Majik.Core.Players.Player", "LifeTotal", GuardLists.Engine,
                "use Fx.GainLife / Fx.LoseLife (a set life total is a gain or a loss, CR 119.5)"),
            ("Majik.Core.Players.Player", "PoisonCounters", GuardLists.Engine,
                "use PlayerCountersService.Add or Player.AddCounters (CR 122, 614)"),
            ("Majik.Core.Cards.Card", "Zone", GuardLists.Tests,
                "a hand-set zone is ignored in a game: use TestGame.Place (already there), TestGame.Enter (enters now) or TestGame.Services.Zones.MoveCard"));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var active = Setters.Where(s => GuardLists.Has(start.Options, s.List)).ToImmutableArray();
            if (active.IsEmpty) return;
            start.RegisterOperationAction(c => Analyze(c, active), OperationKind.PropertyReference);
        });
    }

    private static void Analyze(
        OperationAnalysisContext context,
        ImmutableArray<(string Type, string Property, string List, string Advice)> setters)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        var property = reference.Property;
        foreach (var setter in setters)
        {
            if (property.Name != setter.Property
                || property.ContainingType?.ToDisplayString() != setter.Type
                || !IsWritten(reference))
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                Rule, reference.Syntax.GetLocation(), $"{property.ContainingType.Name}.{property.Name}", setter.Advice));
        }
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
