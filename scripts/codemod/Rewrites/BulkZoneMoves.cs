using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Codemod.Rewrites;

/// <summary>Recognize a loop whose only operation is transferring each selected card between
/// two named zones. Selection, reorders, and instructions with other effects need review.</summary>
public sealed class BulkZoneMoves : Rewrite
{
    public override string Name => "bulk-zone-moves";
    public override string Description => "Move the selected cards between zones as one event.";
    public override bool MayApplyTo(string text) => text.Contains(".RemoveCard(") && text.Contains(".AddCard(");

    public override void Visit(FileContext file)
    {
        foreach (var loop in file.Root.DescendantNodes().OfType<ForEachStatementSyntax>())
        {
            if (loop.Statement is not BlockSyntax body || body.Statements.Count < 2) continue;
            var card = loop.Identifier.ValueText;
            if (ZoneCall(body.Statements[0], "RemoveCard", card) is not { } from
                || ZoneCall(body.Statements[1], "AddCard", card) is not { } to) continue;
            var destination = to.Name.Identifier.ValueText;
            if (from.Name.Identifier.ValueText == destination)
            {
                file.Skipped(loop, "a reorder within a zone");
                continue;
            }
            if (from.Name.Identifier.ValueText is not ("Library" or "Hand" or "Graveyard" or "Exile")
                || destination is not ("Library" or "Hand" or "Graveyard" or "Exile")
                || from.Expression.ToString() != to.Expression.ToString())
            {
                file.Skipped(loop, "check the participating zones and players");
                continue;
            }
            if (body.Statements.Count > 3 || body.Statements.Count == 3 && (body.Statements[2] is not ExpressionStatementSyntax
                { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax set } call }
                || set.Name.Identifier.ValueText != "SetZone" || set.Expression.ToString() != card
                || call.ArgumentList.Arguments is not [var zone]
                || zone.Expression is not MemberAccessExpressionSyntax constant || constant.Name.ToString() != destination))
            {
                file.Skipped(loop, "review the other operations on each card");
                continue;
            }

            var change = $"Majik.Core.Services.ZoneService.MoveNonbattlefieldCards({loop.Expression}, Majik.Core.Zones.ZoneType.{destination});";
            file.Rewritten(loop, "one group of cards changes zone", FileContext.Replace(loop, change));
        }
    }

    private static MemberAccessExpressionSyntax? ZoneCall(StatementSyntax statement, string method, string card) =>
        statement is ExpressionStatementSyntax
        {
            Expression: InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax zone } member,
                ArgumentList.Arguments: [var argument],
            },
        } && member.Name.Identifier.ValueText == method && argument.Expression.ToString() == card
            && zone.Expression is MemberAccessExpressionSyntax parent && parent.Name.Identifier.ValueText == "Zones"
            ? zone : null;
}
