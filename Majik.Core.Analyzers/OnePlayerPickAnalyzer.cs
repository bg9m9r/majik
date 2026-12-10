using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Majik.Core.Analyzers;

/// <summary>
/// MJKB08 — one player taken from several without saying which one (#4782):
/// <c>players.First(p =&gt; p != controller)</c>, <c>opponents.FirstOrDefault()</c>,
/// <c>opponents[0]</c>, or a loop that leaves with the first player it meets.
/// With two players that is "the opponent"; at a table of three or more it is
/// whoever sits first (CR 102.2, 102.3), a choice no rule makes. "Each opponent"
/// is every one of them, "target opponent" is the chosen target, and "an
/// opponent" is a player the controller chooses.
/// <para>
/// A pick that says which player it means (<c>p.Id == id</c>, the player whose
/// zone holds a card) is not reported.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OnePlayerPickAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB08";

    /// <summary>The baseline key.</summary>
    public const string Symbol = "one player of several";

    /// <summary>The type the rule is about; a test fails when it is renamed.</summary>
    public const string PlayerType = "Majik.Core.Players.Player";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "One player picked from several",
        messageFormat: "The symbol '" + Symbol + "' is banned in this project: at a table of three or more the first one found is nobody's choice (CR 102.2, 102.3). \"Each opponent\": loop over ContextOpponents.Of(ctx, controller). \"Target opponent\": read the chosen target. \"An opponent\": await ContextOpponents.ChooseAsync(ctx, controller, ...). A particular player: compare its identity.",
        category: "ApiDesign",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly ImmutableHashSet<string> Pickers = ImmutableHashSet.Create(
        "First", "FirstOrDefault", "Single", "SingleOrDefault", "Last", "LastOrDefault",
        "ElementAt", "ElementAtOrDefault", "MinBy", "MaxBy", "Find", "FindLast");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GuardLists.Has(start.Options, GuardLists.Engine)
                && !GuardLists.Has(start.Options, GuardLists.PlayerPick)) return;
            if (start.Compilation.GetTypeByMetadataName(PlayerType) is not { } player) return;

            start.RegisterOperationAction(c => Invocation(c, player), OperationKind.Invocation);
            start.RegisterOperationAction(
                c => Index(c, player), OperationKind.PropertyReference, OperationKind.ArrayElementReference);
            start.RegisterOperationAction(c => LoopExit(c, player), OperationKind.Loop);
        });
    }

    // ----- players.First(...), players.Find(...) ------------------------------

    private static void Invocation(OperationAnalysisContext context, INamedTypeSymbol player)
    {
        var call = (IInvocationOperation)context.Operation;
        var method = call.TargetMethod;
        if (!Pickers.Contains(method.Name)) return;
        if (method.ContainingType?.ToDisplayString() is not ("System.Linq.Enumerable" or "System.Linq.Queryable"
            or "System.Array")
            && method.ContainingType?.OriginalDefinition.ToDisplayString() is not "System.Collections.Generic.List<T>")
        {
            return;
        }

        var source = call.Instance ?? call.Arguments.FirstOrDefault()?.Value;
        if (source is null || !IsPlayers(Unconverted(source).Type, player)) return;

        // MinBy / MaxBy take a key, not a predicate: they always choose.
        if (method.Name is not ("MinBy" or "MaxBy"))
        {
            foreach (var argument in call.Arguments)
            {
                if (Lambda(argument.Value) is { } predicate && SelectsByIdentity(predicate)) return;
            }
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, call.Syntax.GetLocation()));
    }

    // ----- opponents[0] -------------------------------------------------------

    private static void Index(OperationAnalysisContext context, INamedTypeSymbol player)
    {
        var (source, index) = context.Operation switch
        {
            IPropertyReferenceOperation { Property.IsIndexer: true, Arguments.Length: 1 } p
                => (p.Instance, p.Arguments[0].Value),
            IArrayElementReferenceOperation { Indices.Length: 1 } a => (a.ArrayReference, a.Indices[0]),
            _ => (null, null),
        };

        // A computed index (turn order, a seat number) says which player.
        if (source is null || index is null || !index.ConstantValue.HasValue) return;
        if (!IsPlayers(Unconverted(source).Type, player)) return;
        // A write seats a player; it takes none.
        if (context.Operation.Parent is ISimpleAssignmentOperation set && set.Target == context.Operation) return;
        if (IsOneSlotHolder(Unconverted(source), context.CancellationToken)) return;
        if (index.ConstantValue.Value is 0 && IsTheOnlyOne(context.Operation, Unconverted(source))) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation()));
    }

    /// <summary>An array made with one empty slot (<c>new Player?[] { null }</c>,
    /// a value shared between two closures) holds what was put in it.</summary>
    private static bool IsOneSlotHolder(IOperation source, CancellationToken cancellationToken)
    {
        var symbol = Referenced(source);
        return symbol is ILocalSymbol or IFieldSymbol
            && symbol.DeclaringSyntaxReferences.Any(r =>
                r.GetSyntax(cancellationToken) is VariableDeclaratorSyntax
                {
                    Initializer.Value: ArrayCreationExpressionSyntax creation,
                }
                && (creation.Initializer is { Expressions.Count: 1 } list
                    ? list.Expressions[0].IsKind(SyntaxKind.NullLiteralExpression)
                    : creation.Initializer is null
                      && creation.Type.RankSpecifiers[0].Sizes[0] is LiteralExpressionSyntax { Token.ValueText: "1" }));
    }

    /// <summary><c>x[0]</c> where <c>x.Count == 1</c> holds: there is no other.</summary>
    private static bool IsTheOnlyOne(IOperation element, IOperation source)
    {
        if (Referenced(source) is not { } symbol) return false;

        for (var child = element; child.Parent is { } parent; child = parent)
        {
            if (parent is IConditionalOperation condition && condition.WhenTrue == child
                && condition.Condition.DescendantsAndSelf().Any(o => o is IBinaryOperation
                {
                    OperatorKind: BinaryOperatorKind.Equals,
                    LeftOperand: IPropertyReferenceOperation { Property.Name: "Count" or "Length" } count,
                    RightOperand.ConstantValue: { HasValue: true, Value: 1 },
                }
                && count.Instance is { } counted
                && SymbolEqualityComparer.Default.Equals(Referenced(Unconverted(counted)), symbol)))
            {
                return true;
            }
        }

        return false;
    }

    private static ISymbol? Referenced(IOperation operation) => operation switch
    {
        ILocalReferenceOperation l => l.Local,
        IParameterReferenceOperation p => p.Parameter,
        IFieldReferenceOperation f => f.Field,
        IPropertyReferenceOperation p => p.Property,
        _ => null,
    };

    // ----- foreach (var p in players) { ...; return p; } ----------------------

    private static void LoopExit(OperationAnalysisContext context, INamedTypeSymbol player)
    {
        if (context.Operation is not IForEachLoopOperation loop) return;
        if (!IsPlayers(Unconverted(loop.Collection).Type, player)) return;
        var variables = loop.Locals;
        if (variables.Length != 1) return;
        var variable = variables[0];

        foreach (var operation in loop.Body.DescendantsAndSelf())
        {
            var taken = operation switch
            {
                IReturnOperation { ReturnedValue: { } value } r when r.Kind == OperationKind.Return
                    => IsVariable(value, variable),
                // `found = p; break;` : the assignment that is followed by a break.
                ISimpleAssignmentOperation a => IsVariable(a.Value, variable) && FollowedByBreak(a),
                _ => false,
            };

            if (!taken || GuardedByIdentity(operation, loop, variable)) continue;
            context.ReportDiagnostic(Diagnostic.Create(Rule, operation.Syntax.GetLocation()));
        }
    }

    private static bool FollowedByBreak(IOperation assignment)
    {
        if (assignment.Parent is not IExpressionStatementOperation statement) return false;
        if (statement.Parent is not IBlockOperation block) return false;
        var at = block.Operations.IndexOf(statement);
        return at >= 0 && block.Operations.Skip(at + 1)
            .Any(o => o is IBranchOperation { BranchKind: BranchKind.Break });
    }

    private static bool GuardedByIdentity(IOperation operation, IOperation loop, ILocalSymbol variable)
    {
        for (var child = operation; child.Parent is { } parent && child != loop; child = parent)
        {
            if (parent is IConditionalOperation condition && condition.WhenTrue == child
                && Identifies(condition.Condition, variable))
            {
                return true;
            }
        }

        return false;
    }

    // ----- "which one" ---------------------------------------------------------

    private static bool SelectsByIdentity(IAnonymousFunctionOperation predicate)
    {
        if (predicate.Symbol.Parameters.Length != 1) return false;
        var body = predicate.Body.Operations;
        return body.Length > 0 && body[0] is IReturnOperation { ReturnedValue: { } value }
            && Identifies(value, predicate.Symbol.Parameters[0]);
    }

    /// <summary>Whether <paramref name="test"/> can only hold for a player named
    /// by something else: an equality with it, or its zone holding a given card.
    /// An inequality ("not me") and a state test ("has not lost") name
    /// nobody.</summary>
    private static bool Identifies(IOperation test, ISymbol element)
    {
        switch (Unconverted(test))
        {
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.And } and:
                return Identifies(and.LeftOperand, element) || Identifies(and.RightOperand, element);
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalOr or BinaryOperatorKind.Or } or:
                return Identifies(or.LeftOperand, element) && Identifies(or.RightOperand, element);
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals } equals:
                return Names(equals.LeftOperand, equals.RightOperand, element)
                    || Names(equals.RightOperand, equals.LeftOperand, element);
            case IIsPatternOperation pattern:
                return Mentions(pattern.Value, element) && pattern.Pattern is IConstantPatternOperation
                {
                    Value.ConstantValue.HasValue: false,
                };
            case IInvocationOperation call:
                var arguments = call.Arguments.Select(a => a.Value).ToList();
                if (call.Instance is { } instance) arguments.Insert(0, instance);
                if (call.TargetMethod.Name is "Equals" or "ReferenceEquals" && arguments.Count >= 2)
                {
                    return Names(arguments[0], arguments[1], element) || Names(arguments[1], arguments[0], element);
                }

                // The player whose zone holds a card.
                if (call.TargetMethod.Name == "Contains" && arguments.Count >= 2)
                {
                    return Mentions(arguments[0], element) && !Mentions(arguments[1], element);
                }

                if (call.TargetMethod.Name == "Any" && arguments.Count == 2 && Mentions(arguments[0], element)
                    && Lambda(arguments[1]) is { Symbol.Parameters.Length: 1 } inner)
                {
                    return SelectsByIdentity(inner);
                }

                return false;
            default:
                return false;
        }
    }

    private static bool Names(IOperation side, IOperation other, ISymbol element) =>
        Mentions(side, element) && !Mentions(other, element) && !Unconverted(other).ConstantValue.HasValue;

    private static bool Mentions(IOperation operation, ISymbol element) =>
        operation.DescendantsAndSelf().Any(o => o switch
        {
            IParameterReferenceOperation p => SymbolEqualityComparer.Default.Equals(p.Parameter, element),
            ILocalReferenceOperation l => SymbolEqualityComparer.Default.Equals(l.Local, element),
            _ => false,
        });

    private static bool IsVariable(IOperation value, ILocalSymbol variable) =>
        Unconverted(value) is ILocalReferenceOperation local
        && SymbolEqualityComparer.Default.Equals(local.Local, variable);

    private static IAnonymousFunctionOperation? Lambda(IOperation value) => Unconverted(value) switch
    {
        IDelegateCreationOperation { Target: IAnonymousFunctionOperation f } => f,
        IAnonymousFunctionOperation f => f,
        _ => null,
    };

    private static IOperation Unconverted(IOperation operation)
    {
        while (operation is IConversionOperation conversion) operation = conversion.Operand;
        return operation;
    }

    private static bool IsPlayers(ITypeSymbol? type, INamedTypeSymbol player)
    {
        if (type is IArrayTypeSymbol array) return IsPlayer(array.ElementType, player);
        if (type is not INamedTypeSymbol named) return false;

        return new[] { named }.Concat(named.AllInterfaces).Any(i =>
            i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
            && IsPlayer(i.TypeArguments[0], player));
    }

    private static bool IsPlayer(ITypeSymbol type, INamedTypeSymbol player)
    {
        for (ITypeSymbol? t = type; t is not null; t = t.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(t, player)) return true;
        }

        return false;
    }
}
