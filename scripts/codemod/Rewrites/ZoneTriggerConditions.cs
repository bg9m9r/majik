using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Codemod.Rewrites;

/// <summary>Convert existing direct departure and sacrifice predicates to the shared builders.</summary>
public sealed class ZoneTriggerConditions : Rewrite
{
    public override string Name => "zone-trigger-conditions";
    public override string Description => "Use shared trigger builders for direct departure and sacrifice predicates";

    public override bool MayApplyTo(string text) =>
        text.Contains("EventTriggerCondition<") || text.Contains("BatchedTriggerCondition.On<");

    public override void Visit(FileContext file)
    {
        foreach (var node in file.Root.DescendantNodes())
        {
            var (name, arguments, batched) = node switch
            {
                ObjectCreationExpressionSyntax { Type: GenericNameSyntax type, ArgumentList: { } args }
                    when type.Identifier.ValueText == "EventTriggerCondition" => (type, args, false),
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax method } access }
                    when access.Expression.ToString() == "BatchedTriggerCondition" && method.Identifier.ValueText == "On"
                    => (method, ((InvocationExpressionSyntax)node).ArgumentList, true),
                _ => (null, null, false),
            };
            if (name?.TypeArgumentList.Arguments.SingleOrDefault() is not { } eventType
                || arguments?.Arguments.Count != 1 || arguments.Arguments[0].Expression is not LambdaExpressionSyntax predicate)
                continue;

            var typeName = eventType.ToString().Split('.')[^1];
            var builder = typeName switch
            {
                "PermanentSacrificedEvent" => "OnSacrifice",
                "CardMovedEvent" => DepartureBuilder(predicate) ?? AfterMove(predicate),
                _ => null,
            };
            if (builder is null)
            {
                if (typeName == "CardMovedEvent")
                    file.Skipped(node, "choose timing from the printed trigger condition");
                continue;
            }

            var nameSpan = TextSpan.FromBounds(node.SpanStart, arguments.SpanStart);
            var replacement = batched ? $"new BatchedTriggerCondition(Triggers.{builder}" : $"Triggers.{builder}";
            var edit = FileContext.Replace(nameSpan, replacement);
            if (batched)
                file.Rewritten(node, builder, edit,
                    FileContext.Replace(new TextSpan(arguments.Span.End, 0), ")"));
            else
                file.Rewritten(node, builder, edit);
        }
    }

    private static string? AfterMove(LambdaExpressionSyntax predicate) =>
        predicate.DescendantNodes().OfType<BinaryExpressionSyntax>().Any(test =>
            test.IsKind(SyntaxKind.EqualsExpression) && test.Left.ToString() == "e.ToZone"
            && test.Right.ToString() == "ZoneType.Battlefield") ? "AfterZoneChange" : null;

    private static string? DepartureBuilder(LambdaExpressionSyntax predicate)
    {
        var tests = predicate.DescendantNodes().OfType<BinaryExpressionSyntax>().ToArray();
        var battlefield = Leaves(tests, "Battlefield");
        var graveyard = Leaves(tests, "Graveyard");
        if (battlefield && tests.Any(test => test.IsKind(SyntaxKind.EqualsExpression)
            && test.Left.ToString() == "e.ToZone" && test.Right.ToString() == "ZoneType.Battlefield"))
            return "OnEntersOrLeavesBattlefield";
        if (!battlefield && tests.Any(test => test.Left.ToString() == "e.ToZone"
            && test.Right.ToString() == "ZoneType.Battlefield")) return null;
        if (battlefield && graveyard) return "OnLeavesBattlefieldOrGraveyard";
        if (battlefield) return "OnLeavesBattlefield";
        return graveyard ? "OnLeavesGraveyard" : null;
    }

    private static bool Leaves(IEnumerable<BinaryExpressionSyntax> tests, string zone) =>
        tests.Any(test => test.Left.ToString() == "e.FromZone" && test.Right.ToString() == $"ZoneType.{zone}"
            && (test.IsKind(SyntaxKind.EqualsExpression)
                || test.IsKind(SyntaxKind.NotEqualsExpression)
                && test.Ancestors().OfType<IfStatementSyntax>().Any(statement =>
                    statement.Statement is ReturnStatementSyntax { Expression.RawKind: (int)SyntaxKind.FalseLiteralExpression })));
}
