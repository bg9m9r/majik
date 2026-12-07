using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB01 — a card type read off the C# class: <c>is Creature</c>,
/// <c>as Creature</c>, a type pattern or <c>OfType&lt;Creature&gt;()</c>. The
/// class is what the card was built as, not what it is now (CR 205.1b, 613.1d):
/// it misses an animated land and keeps a creature that stopped being one.
/// BannedApiAnalyzers cannot express a type test, so this is the companion of
/// <c>BannedSymbols.txt</c>; both report into the same counted baseline.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ClassTypeTestAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB01";

    private static readonly ImmutableArray<string> CardClasses =
        ImmutableArray.Create("Creature", "Land", "Artifact", "Enchantment", "Planeswalker");

    // The message follows RS0030's shape: the quoted part is the baseline key.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Card type read from the C# class",
        messageFormat: "The symbol 'class test: {0}' is banned in this project: the class is the printed type, not the current one (CR 613.1d). Use CurrentTypes.IsCreature / Permanent.IsEffectivelyCreature() / IsEffectivePlaneswalker() / CurrentTypes.HasType(card, CardType.{0}).",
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

            var classes = ImmutableHashSet.CreateBuilder<ISymbol>(SymbolEqualityComparer.Default);
            foreach (var name in CardClasses)
            {
                if (start.Compilation.GetTypeByMetadataName("Majik.Core.Cards." + name) is { } type)
                    classes.Add(type);
            }

            if (classes.Count == 0) return;
            var cardClasses = classes.ToImmutable();

            start.RegisterOperationAction(
                c => Analyze(c, cardClasses),
                OperationKind.IsType,
                OperationKind.TypePattern,
                OperationKind.DeclarationPattern,
                OperationKind.RecursivePattern,
                OperationKind.Conversion,
                OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, ImmutableHashSet<ISymbol> cardClasses)
    {
        var (tested, from) = context.Operation switch
        {
            IIsTypeOperation o => (o.TypeOperand, o.ValueOperand.Type),
            ITypePatternOperation o => (o.MatchedType, o.InputType),
            IDeclarationPatternOperation o => (o.MatchedType, o.InputType),
            IRecursivePatternOperation o => (o.MatchedType, o.InputType),
            // `as` only: a hard cast asserts a type rather than asking for it.
            IConversionOperation { IsTryCast: true } o => (o.Type, o.Operand.Type),
            IInvocationOperation o when IsOfType(o.TargetMethod) => (o.TargetMethod.TypeArguments[0], null),
            _ => (null, null),
        };

        if (tested is null || !cardClasses.Contains(tested.OriginalDefinition)) return;
        // A pattern on a value already of that class (`creature is { } c`) asks
        // nothing about the type.
        if (from is not null && IsOrDerivesFrom(from, tested)) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), tested.Name));
    }

    private static bool IsOfType(IMethodSymbol method) =>
        method is { Name: "OfType", TypeArguments.Length: 1 }
        && method.ContainingType?.ToDisplayString() is "System.Linq.Enumerable" or "System.Linq.Queryable";

    private static bool IsOrDerivesFrom(ITypeSymbol type, ITypeSymbol baseType)
    {
        for (ITypeSymbol? t = type; t is not null; t = t.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(t, baseType)) return true;
        }

        return false;
    }
}
