using System;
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
/// MJKB09 — in card code (the <c>Majik.Core.CardData</c> namespaces), a
/// non-<c>static</c> lambda that an ability, effect or definition keeps (#4624,
/// structural step 9.3). Such a lambda can capture the card, a player or a
/// service of the game it was built in, so a copied game must rebuild it and a
/// granted ability takes the captures with it. A <c>static</c> lambda cannot:
/// the compiler enforces it.
/// <para>
/// "Kept" is: an argument of an engine constructor; an argument of an engine
/// method that returns nothing, a delegate or an engine object (a builder, a
/// factory, a registration); a value stored in a field, property, event or
/// collection, or returned; and a local or parameter that goes on to any of
/// these, also inside a collection, a pair or a copy of one. A lambda that is
/// only run and forgotten (LINQ, a query that returns a value, a choice that is
/// awaited) is not reported (<see cref="ValueReturningKeepers"/> excepted), so it may read the locals
/// of the static lambda around it. A method group on an instance, or on a local
/// function that is not <c>static</c>, is a capture by another name and counts
/// the same.
/// </para>
/// <para>
/// Card code starts with thousands of these, so, as <see cref="CountedBanAnalyzer"/>
/// does (#4671), the analyzer counts a file's against <see cref="Baseline"/>
/// itself and reports only a file over its count.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CardLambdaAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "MJKB09";

    /// <summary>The baseline key: the quoted part of the message.</summary>
    public const string Symbol = "non-static card lambda";

    public const string CardNamespace = "Majik.Core.CardData";

    /// <summary>Engine methods (<c>Type.Method</c>) that return a value or a
    /// task and still keep a lambda after they return: a reflexive trigger goes
    /// on the stack, a Saga's chapter ability holds its choices.</summary>
    public static readonly ImmutableArray<string> ValueReturningKeepers = ImmutableArray.Create(
        "Majik.Core.Abilities.ReflexiveTrigger.WhenYouDoAsync",
        "Majik.Core.CardData.SagaBinder.Bind");

    /// <summary>What an ability or an effect is, for a method that returns a
    /// list of them.</summary>
    public static readonly ImmutableArray<string> BehaviourInterfaces =
        ImmutableArray.Create("Majik.Core.Abilities.IAbility", "Majik.Core.Abilities.IEffect");

    private const string Advice =
        "make it static and read the card, players and targets from its argument; a static lambda cannot capture a game.";

    // The message follows RS0030's shape: the quoted part is the baseline key.
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Card behaviour captured in a non-static lambda",
        messageFormat: "The symbol '{0}' is banned in this project: {1}",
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

            var report = Baseline.IsReportBuild(start.Options);
            var baseline = report ? null : Baseline.Read(start.Options, start.CancellationToken);

            start.RegisterSemanticModelAction(c => Analyze(c, baseline));
        });
    }

    private static void Analyze(SemanticModelAnalysisContext context, Baseline? baseline)
    {
        var model = context.SemanticModel;
        var token = context.CancellationToken;
        var root = model.SyntaxTree.GetRoot(token);
        if (!root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
                .OfType<BaseNamespaceDeclarationSyntax>()
                .Any(n => IsCardNamespace(n.Name.ToString())))
        {
            return;
        }

        var found = new List<Location>();
        foreach (var node in root.DescendantNodes())
        {
            var operation = node switch
            {
                AnonymousFunctionExpressionSyntax function when !function.Modifiers.Any(SyntaxKind.StaticKeyword)
                    => model.GetOperation(function, token),
                SimpleNameSyntax or MemberAccessExpressionSyntax when IsBoundMethodGroup(model, (ExpressionSyntax)node, token)
                    => model.GetOperation(node, token) as IMethodReferenceOperation,
                _ => null,
            };

            if (operation is not null && IsKept(operation, new HashSet<ISymbol>(SymbolEqualityComparer.Default)))
                found.Add(node is LambdaExpressionSyntax lambda ? lambda.ArrowToken.GetLocation() : node.GetLocation());
        }

        if (found.Count == 0) return;
        if (baseline is not null
            && baseline.Allows(Symbol, baseline.RelativeTo(model.SyntaxTree.FilePath), found.Count))
        {
            return;
        }

        foreach (var location in found)
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, Symbol, Advice));
    }

    private static bool IsCardNamespace(string name) =>
        name == CardNamespace || name.StartsWith(CardNamespace + ".", StringComparison.Ordinal);

    /// <summary>A name that is a value (not called) and means a method with a
    /// receiver or an enclosing frame to capture.</summary>
    private static bool IsBoundMethodGroup(SemanticModel model, ExpressionSyntax name, CancellationToken token)
    {
        var parent = name.Parent;
        var isValue = parent switch
        {
            ArgumentSyntax or EqualsValueClauseSyntax or ReturnStatementSyntax or ArrowExpressionClauseSyntax
                or InitializerExpressionSyntax or CastExpressionSyntax or ParenthesizedExpressionSyntax
                or ConditionalExpressionSyntax or SwitchExpressionArmSyntax or ExpressionElementSyntax
                or PostfixUnaryExpressionSyntax or YieldStatementSyntax => true,
            AssignmentExpressionSyntax assignment => assignment.Right == name,
            BinaryExpressionSyntax binary => binary.IsKind(SyntaxKind.CoalesceExpression)
                                             || binary.IsKind(SyntaxKind.AddExpression),
            AnonymousFunctionExpressionSyntax function => function.Body == name,
            _ => false,
        };

        return isValue && model.GetSymbolInfo(name, token).Symbol is IMethodSymbol { IsStatic: false };
    }

    /// <summary>Follows a delegate from where it is written to what takes
    /// it.</summary>
    private static bool IsKept(IOperation value, HashSet<ISymbol> followed)
    {
        var child = value;
        for (var parent = value.Parent; parent is not null; child = parent, parent = parent.Parent)
        {
            switch (parent)
            {
                case IDelegateCreationOperation:
                case IConversionOperation:
                case IParenthesizedOperation:
                case ICoalesceOperation:
                case ISwitchExpressionArmOperation:
                case ISwitchExpressionOperation:
                case IArrayInitializerOperation:
                case IArrayCreationOperation:
                case ICollectionExpressionOperation:
                case ISpreadOperation:
                case ITupleOperation:
                    continue;
                case IConditionalOperation conditional when conditional.Condition != child:
                    continue;
                // Combined with another delegate.
                case IBinaryOperation { Type.TypeKind: TypeKind.Delegate }:
                    continue;
                // A copy of a held collection of delegates holds them too.
                case IInvocationOperation call when call.Instance == child
                    && call.TargetMethod.MethodKind != MethodKind.DelegateInvoke
                    && Carries(call.Instance.Type, call.TargetMethod.ReturnType):
                    continue;
                case IArgumentOperation argument:
                    return Takes(argument, followed);
                case IAssignmentOperation assignment when assignment.Value == child:
                    return Stores(assignment.Target, followed);
                case IEventAssignmentOperation assignment:
                    return assignment.Adds && assignment.HandlerValue == child;
                case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator }:
                    return IsKeptLater(declarator.Symbol, parent, followed);
                case IFieldInitializerOperation:
                case IPropertyInitializerOperation:
                case IReturnOperation:
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    private static bool Stores(IOperation target, HashSet<ISymbol> followed) => target switch
    {
        ILocalReferenceOperation local => IsKeptLater(local.Local, target, followed),
        IParameterReferenceOperation parameter => IsKeptLater(parameter.Parameter, target, followed),
        IDiscardOperation => false,
        _ => true,
    };

    /// <summary>A local or parameter holds the delegate: is any later use of it
    /// one that keeps it?</summary>
    private static bool IsKeptLater(ISymbol holder, IOperation from, HashSet<ISymbol> followed)
    {
        if (!followed.Add(holder)) return false;

        var body = from;
        while (body.Parent is not null) body = body.Parent;

        return body.Descendants().Any(use =>
            (use is ILocalReferenceOperation local && SymbolEqualityComparer.Default.Equals(local.Local, holder)
             || use is IParameterReferenceOperation parameter && SymbolEqualityComparer.Default.Equals(parameter.Parameter, holder))
            && IsKept(use, followed));
    }

    /// <summary>Whether the member given the delegate as an argument holds on to
    /// it.</summary>
    private static bool Takes(IArgumentOperation argument, HashSet<ISymbol> followed)
    {
        var call = argument.Parent;
        var method = call switch
        {
            IObjectCreationOperation creation => creation.Constructor,
            IInvocationOperation invocation => invocation.TargetMethod,
            _ => null,
        };
        if (method?.ContainingType is not { } type) return false;

        // A delegate handed to a delegate: the same test as a method's, by what
        // comes back.
        if (method.MethodKind == MethodKind.DelegateInvoke)
            return method.ReturnsVoid || IsBehaviour(method.ReturnType);

        if (!IsEngine(type))
        {
            // A collection keeps what is added to it. A wrapper (ToArray, a
            // pair, a copy of a list) carries it on in its result. The rest of
            // the framework (LINQ, List.Find) runs it and lets it go: what
            // Select returns holds what the lambda made, not the lambda.
            if (method.Name is "Add" or "AddRange" or "Insert" or "InsertRange" or "TryAdd" or "Enqueue" or "Push"
                && type.ContainingNamespace?.ToDisplayString().StartsWith("System.Collections", StringComparison.Ordinal) == true)
            {
                return true;
            }

            var carried = method.MethodKind == MethodKind.Constructor ? type : method.ReturnType;
            return Carries(argument.Value.Type, carried) && IsKept(call!, followed);
        }

        if (method.MethodKind == MethodKind.Constructor || method.ReturnsVoid) return true;
        if (ValueReturningKeepers.Contains(type.ToDisplayString() + "." + method.Name)) return true;

        var result = method.ReturnType;
        if (result is INamedTypeSymbol { Name: "Task" or "ValueTask" } task
            && task.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks")
        {
            return false;
        }

        return IsBehaviour(result);
    }

    /// <summary>Whether a delegate held by <paramref name="given"/> is of a
    /// type that <paramref name="result"/> holds too.</summary>
    private static bool Carries(ITypeSymbol? given, ITypeSymbol result) =>
        given is not null && DelegatesIn(given).Intersect(DelegatesIn(result), SymbolEqualityComparer.Default).Any();

    /// <summary>A delegate type, or those a collection, pair or tuple type is
    /// built over.</summary>
    private static IEnumerable<ISymbol> DelegatesIn(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Delegate) return new ISymbol[] { type };
        if (type is IArrayTypeSymbol array) return DelegatesIn(array.ElementType);
        return type is INamedTypeSymbol named
            ? named.TypeArguments.SelectMany(DelegatesIn)
            : Enumerable.Empty<ISymbol>();
    }

    /// <summary>A delegate, an engine object, a tuple holding one, or a list of
    /// abilities or effects: the result of a builder or factory, which carries
    /// the lambda with it. A bool, a number or a list of cards is an
    /// answer.</summary>
    private static bool IsBehaviour(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Delegate) return true;
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
            return tuple.TupleElements.Any(e => IsBehaviour(e.Type));
        if (IsEngine(type)) return true;

        var element = type switch
        {
            IArrayTypeSymbol array => array.ElementType,
            INamedTypeSymbol { TypeArguments.Length: 1 } list => list.TypeArguments[0],
            _ => null,
        };

        return element is not null
               && (BehaviourInterfaces.Contains(element.ToDisplayString())
                   || element.AllInterfaces.Any(i => BehaviourInterfaces.Contains(i.ToDisplayString())));
    }

    private static bool IsEngine(ITypeSymbol type) =>
        type.ContainingNamespace?.ToDisplayString().StartsWith("Majik.", StringComparison.Ordinal) == true;
}
