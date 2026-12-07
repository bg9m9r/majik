using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB07 — <c>CardMovedEvent.Card</c> read by code that asks which zone the
/// card went to. <c>Card</c> is the object that left; for a face-down permanent
/// or a back-face object that is not what is in the new zone (CR 708.9, 712.8a,
/// #4458). Such code names the one it means: <c>ArrivedCard</c> or
/// <c>DepartedCard</c>.
/// <para>"Asks which zone" is a test of <c>ToZone</c> against anything but the
/// battlefield, in the function that reads <c>Card</c> or in one around it. No
/// baseline: there are no counted uses.</para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DestinationCardAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB07";
    public const string Event = "Majik.Core.Events.CardMovedEvent";
    public const string Zones = "Majik.Core.Zones.ZoneType";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Move event's Card read where the destination zone is asked about",
        messageFormat: "'CardMovedEvent.Card' is the object that left: use ArrivedCard for the card now in ToZone, "
            + "or DepartedCard for what left (CR 603.10a, 708.9, 712.8a)",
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
            if (!GuardLists.Has(start.Options, GuardLists.Engine)) return;
            var moved = start.Compilation.GetTypeByMetadataName(Event);
            var battlefield = start.Compilation.GetTypeByMetadataName(Zones)?
                .GetMembers("Battlefield").OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue;
            if (moved is null || battlefield is null) return;
            start.RegisterOperationBlockAction(c => Analyze(c, moved, battlefield));
        });
    }

    private static void Analyze(OperationBlockAnalysisContext context, INamedTypeSymbol moved, object battlefield)
    {
        foreach (var block in context.OperationBlocks)
        {
            var asking = new HashSet<IOperation>();
            var reads = new List<IPropertyReferenceOperation>();
            foreach (var reference in block.DescendantsAndSelf().OfType<IPropertyReferenceOperation>())
            {
                if (!SymbolEqualityComparer.Default.Equals(reference.Property.ContainingType, moved)) continue;
                if (reference.Property.Name == "Card") reads.Add(reference);
                else if (reference.Property.Name == "ToZone" && AsksAboutTheDestination(reference, battlefield))
                    asking.Add(FunctionsAround(reference).First());
            }

            if (asking.Count == 0) continue;
            foreach (var read in reads.Where(r => FunctionsAround(r).Any(asking.Contains)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Rule, read.Syntax.GetLocation()));
            }
        }
    }

    // The lambdas and local functions an operation is in, innermost first, and
    // then the member itself.
    private static IEnumerable<IOperation> FunctionsAround(IOperation operation)
    {
        var current = operation;
        for (; current.Parent is not null; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation) yield return current;
        }

        yield return current;
    }

    private static bool AsksAboutTheDestination(IOperation toZone, object battlefield)
    {
        var value = toZone;
        while (value.Parent is IConversionOperation conversion) value = conversion;
        return value.Parent switch
        {
            IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } test =>
                !IsBattlefield(ReferenceEquals(test.LeftOperand, value) ? test.RightOperand : test.LeftOperand, battlefield),
            IIsPatternOperation test => NamesAnotherZone(test.Pattern, battlefield),
            IPropertySubpatternOperation sub => NamesAnotherZone(sub.Pattern, battlefield),
            ISwitchExpressionOperation => true,
            ISwitchOperation => true,
            IArgumentOperation { Parent: IInvocationOperation { TargetMethod.Name: "Contains" } } => true,
            _ => false,
        };
    }

    private static bool NamesAnotherZone(IPatternOperation pattern, object battlefield) =>
        pattern.DescendantsAndSelf().OfType<IConstantPatternOperation>()
            .Any(p => !IsBattlefield(p.Value, battlefield));

    private static bool IsBattlefield(IOperation operand, object battlefield)
    {
        while (operand is IConversionOperation conversion) operand = conversion.Operand;
        return operand.ConstantValue is { HasValue: true, Value: { } value } && value.Equals(battlefield);
    }
}
