using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Core.Tests.Helpers;

/// <summary>What a name in a source file stands for, by C# scope, for the
/// guards that read card code syntactically.</summary>
internal static class SyntaxScope
{
    /// <summary>The declaration <paramref name="id"/> names, by C# scope: the
    /// nearest enclosing lambda, local function or method parameter, local
    /// (declared in an enclosing block, a foreach, a pattern or an out var),
    /// local function, or field of the enclosing type. Null for anything else
    /// (a method, a type, a member of another type).</summary>
    internal static SyntaxNode? Bind(IdentifierNameSyntax id)
    {
        var name = id.Identifier.Text;
        foreach (var scope in id.Ancestors())
        {
            switch (scope)
            {
                case SimpleLambdaExpressionSyntax l when l.Parameter.Identifier.Text == name:
                    return l.Parameter;
                case ParenthesizedLambdaExpressionSyntax l when l.ParameterList.Parameters.FirstOrDefault(p => p.Identifier.Text == name) is { } p:
                    return p;
                case AnonymousMethodExpressionSyntax a when a.ParameterList?.Parameters.FirstOrDefault(p => p.Identifier.Text == name) is { } p:
                    return p;
                case LocalFunctionStatementSyntax f when f.ParameterList.Parameters.FirstOrDefault(p => p.Identifier.Text == name) is { } p:
                    return p;
                case BaseMethodDeclarationSyntax m when m.ParameterList.Parameters.FirstOrDefault(p => p.Identifier.Text == name) is { } p:
                    return p;
                case ForEachStatementSyntax f when f.Identifier.Text == name:
                    return f;
                case BlockSyntax or SwitchSectionSyntax or ArrowExpressionClauseSyntax or LambdaExpressionSyntax
                    when LocalIn(scope, name) is { } local:
                    return local;
                case TypeDeclarationSyntax t
                    when t.Members.OfType<FieldDeclarationSyntax>().SelectMany(f => f.Declaration.Variables)
                        .FirstOrDefault(v => v.Identifier.Text == name) is { } field:
                    return field;
            }
        }
        return null;
    }

    /// <summary>A local, local function or pattern / out variable named
    /// <paramref name="name"/> declared directly in <paramref name="scope"/>
    /// (not inside a nested block, lambda or local function).</summary>
    private static SyntaxNode? LocalIn(SyntaxNode scope, string name)
    {
        foreach (var n in scope.DescendantNodes(d => d == scope || !OpensScope(d)))
        {
            switch (n)
            {
                case VariableDeclaratorSyntax v when v.Identifier.Text == name && v.Parent?.Parent is LocalDeclarationStatementSyntax or UsingStatementSyntax or ForStatementSyntax:
                    return v;
                case LocalFunctionStatementSyntax f when f.Identifier.Text == name:
                    return f;
                case SingleVariableDesignationSyntax d when d.Identifier.Text == name:
                    return d;
            }
        }
        return null;
    }

    private static bool OpensScope(SyntaxNode n) =>
        n is BlockSyntax or LambdaExpressionSyntax or AnonymousMethodExpressionSyntax or LocalFunctionStatementSyntax;

    /// <summary>P3 — <c>x.Owner</c> (or <c>x.Owner!</c>) acted on as a player
    /// (<c>.LoseLife</c>, <c>.DrawCards</c>, <c>.ManaPool</c>, …). Where a card
    /// goes, <c>x.Owner.Zones</c>, is the owner's by rule (CR 400.3).</summary>
    internal static bool OwnerAsYou(SyntaxNode node) =>
        node.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(ma =>
            ma.Name.Identifier.Text == "Owner"
            && Unwrapped(ma).Parent switch
            {
                MemberAccessExpressionSyntax next when next.Expression == Unwrapped(ma) => next.Name.Identifier.Text != "Zones",
                ConditionalAccessExpressionSyntax c when c.Expression == Unwrapped(ma) =>
                    !c.WhenNotNull.ToString().StartsWith(".Zones", StringComparison.Ordinal),
                _ => false,
            });

    /// <summary><paramref name="node"/>, or the <c>!</c> around it.</summary>
    internal static SyntaxNode Unwrapped(SyntaxNode node) =>
        node.Parent is PostfixUnaryExpressionSyntax bang && bang.IsKind(SyntaxKind.SuppressNullableWarningExpression) ? bang : node;
}
