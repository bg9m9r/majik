using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Codemod.Rewrites;

public sealed class AwaitedDeparture : Rewrite
{
    public override string Name => "awaited-departure";
    public override string Description => "survey";
    public override void Visit(FileContext file)
    {
        foreach (var name in file.Root.DescendantNodes().OfType<SimpleNameSyntax>())
        {
            if (!Names.Contains(name.Identifier.Text)) continue;
            if (file.Model.GetSymbolInfo(name).Symbol is not IMethodSymbol m) continue;
            var t = m.ContainingType.ToDisplayString();
            if (!(t is "Majik.Core.Services.ZoneService" or "Majik.Core.Primitives.Fx" or "Majik.Core.CardData.OracleSpellBinder" or "Majik.Core.Costs.SacrificeCostHelper" or "Majik.Core.Primitives.EachPlayer")) continue;
            var call = name.Ancestors().OfType<InvocationExpressionSyntax>().FirstOrDefault(i => i.Expression.Span.Contains(name.Span) && !i.ArgumentList.Span.Contains(name.Span));
            if (m.Name is "MoveCard" or "MoveCardTo" && call is not null)
            {
                var to = Arg(m, call, "toZone")?.ToString(); var from = Arg(m, call, "fromZone")?.ToString();
                if (to == "ZoneType.Battlefield") continue;
                if (from is not null && from.Contains("ZoneType.") && !from.EndsWith("Battlefield")) continue;
            }
            SyntaxNode at = call ?? (SyntaxNode)name;
            var chain = at.Ancestors().TakeWhile(a => a is not TypeDeclarationSyntax).Where(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or AccessorDeclarationSyntax).ToList();
            var kinds = string.Join("<", chain.Select(c => Kind(file, c)));
            var later = Later(at) ? "LATER" : "LAST";
            var scope = at.Ancestors().OfType<UsingStatementSyntax>().Any(u => u.ToString().Contains("Simultaneously")) ? "SCOPE" : "";
            file.Skipped(at, $"{t.Split('.')[^1]}.{m.Name}|{kinds}|{later}|{scope}");
        }
    }
    static readonly HashSet<string> Names = ["MoveCard", "MoveCardTo", "MoveCardsTo", "Sacrifice", "ExileFaceDown", "MoveToGraveyard", "MoveToExile", "BounceToHand", "SacrificeIfYouControl"];
    static ExpressionSyntax? Arg(IMethodSymbol m, InvocationExpressionSyntax c, string n)
    {
        if (Roslyn.NamedArgument(c.ArgumentList, n) is { } a) return a.Expression;
        var i = m.Parameters.ToList().FindIndex(p => p.Name == n);
        return i >= 0 && i < c.ArgumentList.Arguments.Count ? c.ArgumentList.Arguments[i].Expression : null;
    }
    static bool Later(SyntaxNode at)
    {
        foreach (var a in at.AncestorsAndSelf())
        {
            if (a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax) return false;
            if (a is ForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax) return true;
            if (a is StatementSyntax s && s.Parent is BlockSyntax b)
                foreach (var next in b.Statements.SkipWhile(x => x != s).Skip(1))
                {
                    if (next is LocalFunctionStatementSyntax) continue;
                    if (next.DescendantNodes().Any(d => d is InvocationExpressionSyntax)) return true;
                    if (next is ReturnStatementSyntax) return false;
                }
        }
        return false;
    }
    static string Kind(FileContext f, SyntaxNode c)
    {
        var ps = c switch { SimpleLambdaExpressionSyntax s => [s.Parameter], ParenthesizedLambdaExpressionSyntax p => p.ParameterList.Parameters.ToList(), LocalFunctionStatementSyntax l => l.ParameterList.Parameters.ToList(), BaseMethodDeclarationSyntax m => m.ParameterList.Parameters.ToList(), _ => new List<ParameterSyntax>() };
        var rc = ps.Any(p => f.Model.GetDeclaredSymbol(p) is IParameterSymbol { Type.Name: "ResolutionContext" }) ? "+rc" : "";
        var async = c switch { AnonymousFunctionExpressionSyntax a => a.AsyncKeyword != default, LocalFunctionStatementSyntax l => l.Modifiers.Any(SyntaxKind.AsyncKeyword), BaseMethodDeclarationSyntax m => m.Modifiers.Any(SyntaxKind.AsyncKeyword), _ => false } ? "async " : "";
        var what = c switch
        {
            AnonymousFunctionExpressionSyntax a => "L:" + Parent(f, a),
            LocalFunctionStatementSyntax => "LF",
            BaseMethodDeclarationSyntax m => "M" + (m is MethodDeclarationSyntax d ? ":" + d.Identifier.Text : ""),
            _ => "acc",
        };
        return async + what + rc;
    }
    static string Parent(FileContext f, AnonymousFunctionExpressionSyntax a)
    {
        if (a.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: { } p } l } arg)
        {
            var s = f.Model.GetSymbolInfo(p).Symbol as IMethodSymbol;
            return (p is BaseObjectCreationExpressionSyntax ? "new " : "") + s?.ContainingType.Name + "." + s?.Name;
        }
        return a.Parent?.Kind().ToString() ?? "";
    }
}
