using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Codemod.Rewrites;

/// <summary>Match only the inventoried peek, question, fallback and commit statements.
/// Comparing token text ignores comments and layout while preserving other instructions.</summary>
public sealed class LibraryAction : Rewrite
{
    public override string Name => "library-action";
    public override string Description => "Replace pre-partitioned scry and surveil with their resolving action.";
    public override bool MayApplyTo(string text) => text.Contains("Action.NothingToSee");

    private static string Tokens(SyntaxNode node) =>
        string.Concat(node.DescendantTokens().Select(t => t.Text))
            .Replace("Majik.Core.", "").Replace("Keywords.", "").Replace("System.", "").Replace("Cards.ICard", "ICard");

    public override void Visit(FileContext file)
    {
        foreach (var block in file.Root.DescendantNodes().OfType<BlockSyntax>())
        {
            var statements = block.Statements;
            for (int i = 0; i + 1 < statements.Count; i++)
            {
                var peek = Regex.Match(Tokens(statements[i]),
                    @"^varpeeked=(Scry|Surveil)Action\.Peek\((\w+),(\w+)\);$");
                if (!peek.Success || statements[i + 1] is not IfStatementSyntax guard ||
                    !guard.Condition.ToString().Contains("NothingToSee")) continue;

                string kind = peek.Groups[1].Value, player = peek.Groups[2].Value, n = peek.Groups[3].Value;
                bool wrapped = Tokens(guard.Condition).StartsWith('!');
                var body = wrapped && guard.Statement is BlockSyntax inner
                    ? inner.Statements.ToList()
                    : statements.Skip(i + 2).TakeWhile(s => !IsCommit(s)).ToList();
                if (!wrapped && i + 2 + body.Count < statements.Count)
                    body.Add(statements[i + 2 + body.Count]);
                bool IsCommit(StatementSyntax s) => Tokens(s) == $"{kind}Action.Apply({player},{n},decision);"
                    || Tokens(s) == $"Fx.{kind}({player},{n},decision);";

                var empty = $"{kind}Action.NothingToSee({player},{n},peeked)";
                if (wrapped && guard.Statement is not BlockSyntax || body.Count == 0 || !IsCommit(body[^1]) || guard.Else != null ||
                    (wrapped ? Tokens(guard.Condition) != "!" + empty :
                        Tokens(guard.Condition) != empty || Tokens(guard.Statement) is not ("return;" or "{return;}") ||
                        body[^1] != statements.Last()))
                {
                    file.Skipped(guard, "different empty-library or commit path");
                    continue;
                }

                var tokens = string.Concat(body.SkipLast(1).Select(Tokens));
                var context = Regex.Match(tokens, @"(?:if\(|vardecisions=)(\w+)\.Decisions").Groups[1].Value;
                var local = tokens.StartsWith("vardecisions=");
                var args = local ? $"decisions,{player},{context}.Game,peeked,{context}.Ct" : $"{player},{context}.Game,peeked";
                var decisions = local ? $"vardecisions={context}.DecisionsOf({player});" : "";
                var condition = local ? "decisions!=null" : $"{context}.Decisions.IsSeated({player})";
                var question = local ? "Decisions.EffectQuestions" : $"{context}.Decisions";
                var pile = kind == "Scry" ? "ToBottom" : "ToGraveyard";
                var template = decisions + $"{kind}Action.{kind}Decisiondecision;if({condition})" +
                    $"{{decision=await{question}.{kind}Async({args}).ConfigureAwait(false);}}" +
                    $"else{{decision=new{kind}Action.{kind}Decision({pile}:peeked.ToList(),TopOrder:Array.Empty<ICard>());}}";
                if (context.Length == 0 || tokens != template &&
                    (local || tokens != template.Replace("peeked).ConfigureAwait", $"peeked,{context}.Ct).ConfigureAwait")))
                {
                    file.Skipped(guard, "different agent, partition or fallback");
                    continue;
                }

                var last = wrapped ? (StatementSyntax)guard : body[^1];
                var span = TextSpan.FromBounds(statements[i].SpanStart, last.Span.End);
                var call = $"await Majik.Core.Keywords.{kind}Action.RunAsync({player}, {n}, {context}).ConfigureAwait(false);";
                file.Rewritten(guard, "resolve before looking", FileContext.Replace(span, call));
            }
        }
    }
}
