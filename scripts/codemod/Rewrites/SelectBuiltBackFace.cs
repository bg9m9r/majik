using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Codemod.Rewrites;

/// <summary>Select the back face on newly built cards, without a battlefield turn (CR 712.8, 712.14a).</summary>
public sealed class SelectBuiltBackFace : Rewrite
{
    public override string Name => "select-built-back-face";
    public override string Description => "Use entry face selection on a freshly constructed face tracker.";
    public override bool MayApplyTo(string text) => text.Contains(".Transform()");

    public override void Visit(FileContext file)
    {
        foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax access || access.Name.Identifier.Text != "Transform"
                || file.Model.GetSymbolInfo(call).Symbol is not IMethodSymbol method
                || !Roslyn.IsType(method.ContainingType, "Majik.Core.CardData.MDFCs", "MdfcState"))
                continue;

            // In-place instructions run in lambdas. These factories choose a face
            // immediately after allocating the face state in the builder.
            if (call.Ancestors().TakeWhile(node => node is not MethodDeclarationSyntax)
                    .Any(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                || call.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { Body: { } body }
                || !body.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(creation =>
                    creation.Span.End < call.Span.Start
                    && Roslyn.IsType(file.Model.GetTypeInfo(creation).Type, "Majik.Core.CardData.MDFCs", "MdfcState")))
            {
                file.Skipped(call, "not a face selected in the factory that builds it");
                continue;
            }

            file.Rewritten(call, "select the back face at construction", FileContext.Replace(access.Name, "TurnBackFaceUpToEnter"));
        }
    }
}
