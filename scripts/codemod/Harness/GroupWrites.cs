using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Codemod;

/// <summary>Member writes in a group, excluding bodies that the loop merely builds.</summary>
internal static class GroupWrites
{
    public static bool MayWrite(string source) =>
        source.Contains("Deal") || (source.Contains("for") || source.Contains("while")) &&
        new[] { "Register(", "Unregister(", "Tap(", "Untap(", "DamageFunnel.",
            "CountersService.", ".Counters.", "AddCounters(", "SetUntapped(", "ClearMarkedDamage(", "LoseLife(", "GainLife(", "ChangeController(", "RemoveCounter(" }.Any(source.Contains);

    public static IEnumerable<StatementSyntax> OutsideCheckpoint(SyntaxNode root, string file = "")
    {
        // SBA checks and entry counters run in the enclosing zone event; a copied game
        // installs its effects under RestoringSimulationEffects.
        if (file.Contains("Rules/Sba/Checks/") || file.EndsWith("Services/EntryCounters.cs")
            || file.EndsWith("Simulation/GameStateCloner.cs")) yield break;
        var loops = new HashSet<StatementSyntax>();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!IsMemberWrite(call)) continue;
            StatementSyntax? loop = null;
            foreach (var ancestor in call.Ancestors())
            {
                if (ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax) break;
                if (ancestor is UsingStatementSyntax u && Checkpoint(u.Expression)) { loop = null; continue; }
                if (ancestor is BlockSyntax block && block.Statements.OfType<LocalDeclarationStatementSyntax>()
                    .Any(d => d.SpanStart < call.SpanStart && d.UsingKeyword.IsKind(SyntaxKind.UsingKeyword)
                        && Checkpoint(d.Declaration))) { loop = null; continue; }
                if (ancestor is CommonForEachStatementSyntax or ForStatementSyntax or DoStatementSyntax or WhileStatementSyntax) loop = (StatementSyntax)ancestor;
            }
            if (loop == null || !loops.Add(loop)) continue;
            // Grist repeats a sequence of instructions. Suspended cards are offered and cast separately.
            if (file.EndsWith("Factories/GristFactory.cs") && loop is WhileStatementSyntax
                && loop.ToString().Contains("if (!insectMilled) return;")) continue;
            if (file.EndsWith("Game/TurnDriver.cs") && loop.ToString().Contains("ctx.CastWhileResolving!(")) continue;
            yield return loop;
        }
    }

    // Split amounts in one resolution can be consecutive statements, with
    // an independent legality check for each target. A later effect or lambda
    // is a separate instruction (CR 608.2c).
    public static IEnumerable<StatementSyntax> SplitDamageOutsideCheckpoint(SyntaxNode root)
    {
        foreach (var block in root.DescendantNodes().OfType<BlockSyntax>())
        {
            var seen = false;
            foreach (var statement in block.Statements)
            {
                if (statement is LocalDeclarationStatementSyntax declaration
                    && declaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword) && Checkpoint(declaration)) break;
                var member = statement is IfStatementSyntax { Else: null } conditional ? conditional.Statement : statement;
                if (member is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call }) continue;
                var name = call.Expression.GetLastToken().ValueText;
                if (!name.StartsWith("Deal", StringComparison.Ordinal)) continue;
                if (seen)
                {
                    if (block.Parent is not UsingStatementSyntax scope || !Checkpoint(scope.Expression)) yield return statement;
                    break;
                }
                seen = true;
            }
        }
    }

    private static bool Checkpoint(SyntaxNode? node) =>
        node?.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(call =>
            call.Expression.GetLastToken().ValueText is "Simultaneously" or "SimultaneouslyIn" or "ChangeTogether") == true;

    private static bool IsMemberWrite(InvocationExpressionSyntax call)
    {
        var receiver = call.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Expression.ToString(),
            MemberBindingExpressionSyntax when call.Parent is ConditionalAccessExpressionSyntax conditional => conditional.Expression.ToString(),
            _ => "",
        };
        var name = call.Expression.GetLastToken().ValueText;
        if (receiver.EndsWith("CountersService") || receiver.EndsWith(".Counters"))
            return name is "Add" or "Remove" or "RemoveAll";
        if (receiver.EndsWith("Fx") || receiver.EndsWith("DamageFunnel"))
            return name is "Tap" or "Untap" or "Deal" or "RemoveCounter" or "GainLife" or "LoseLife" || name.StartsWith("DealDamage", StringComparison.Ordinal);
        if (name is "ChangeController" or "AddCounters" or "SetUntapped" or "ClearMarkedDamage") return true;
        if (name is not ("Register" or "Unregister")) return false;
        return receiver.Contains("effect", StringComparison.OrdinalIgnoreCase) || receiver is "svc" or "service"
            || call.ArgumentList.ToString().Contains("Effects.", StringComparison.Ordinal);
    }
}
