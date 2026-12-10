using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Codemod;

/// <summary>Small helpers rewrites share: named arguments, type tests by namespace and name.</summary>
public static class Roslyn
{
    /// <summary>The argument written as <c>name: value</c>, or null.</summary>
    public static ArgumentSyntax? NamedArgument(ArgumentListSyntax args, string name) =>
        args.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == name);

    /// <summary>Whether <paramref name="type"/> is the type <c>ns.name</c> (a null or error type is not).</summary>
    public static bool IsType(ITypeSymbol? type, string ns, string name) =>
        type is { TypeKind: not TypeKind.Error }
        && type.OriginalDefinition.Name == name
        && type.ContainingNamespace?.ToDisplayString() == ns;

    /// <summary>Whether <paramref name="type"/> is, or implements, the interface <c>ns.name</c>.</summary>
    public static bool IsOrImplements(ITypeSymbol? type, string ns, string name) =>
        type is not null && (IsType(type, ns, name) || type.AllInterfaces.Any(i => IsType(i, ns, name)));

    /// <summary>Whether <paramref name="type"/> is a card of the engine (implements <c>Majik.Core.Cards.ICard</c>).</summary>
    public static bool IsCardType(ITypeSymbol? type) => IsOrImplements(type, "Majik.Core.Cards", "ICard");

    /// <summary>The parameter names of a lambda, anonymous method or local function.</summary>
    public static IReadOnlyList<string> ParameterNames(SyntaxNode function) => function switch
    {
        SimpleLambdaExpressionSyntax s => [s.Parameter.Identifier.Text],
        ParenthesizedLambdaExpressionSyntax p => p.ParameterList.Parameters.Select(x => x.Identifier.Text).ToList(),
        AnonymousMethodExpressionSyntax { ParameterList: { } l } => l.Parameters.Select(x => x.Identifier.Text).ToList(),
        LocalFunctionStatementSyntax f => f.ParameterList.Parameters.Select(x => x.Identifier.Text).ToList(),
        _ => [],
    };

    /// <summary>Whether a lambda, anonymous method or local function is declared <c>static</c> (it captures nothing).</summary>
    public static bool IsStatic(SyntaxNode function) => function switch
    {
        LambdaExpressionSyntax l => l.Modifiers.Any(m => m.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StaticKeyword)),
        AnonymousMethodExpressionSyntax a => a.Modifiers.Any(m => m.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StaticKeyword)),
        LocalFunctionStatementSyntax f => f.Modifiers.Any(m => m.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StaticKeyword)),
        _ => false,
    };
}
