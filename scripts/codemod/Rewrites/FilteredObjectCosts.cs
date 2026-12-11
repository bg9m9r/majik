using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Codemod.Rewrites;

/// <summary>Move mechanical discard and sacrifice pickers onto the shared costs.</summary>
public sealed class FilteredObjectCosts : Rewrite
{
    private const string Sacrifice = "SacrificeFilteredCost";
    private const string Discard = "DiscardFilteredCost";

    private static readonly Dictionary<string, (string Cost, string Factory)> Replacements = new(StringComparer.Ordinal)
    {
        ["DiscardACreatureCardCost"] = (Discard, "CreatureCard"),
        ["DiscardALandCardCost"] = (Discard, "LandCard"),
        ["SacrificeAnArtifactCost"] = (Sacrifice, "Artifact"),
        ["SacrificeAnotherCreatureCost"] = (Sacrifice, "AnotherCreature"),
        ["SacrificeAnotherCreatureOrBloodTokenCost"] = (Sacrifice, "AnotherCreatureOrBlood"),
        ["SacrificeTwoArtifactsCost"] = (Sacrifice, "TwoArtifacts"),
        ["SacrificeTwoFoodsCost"] = (Sacrifice, "TwoFoods"),
        ["SacrificeNNonlandPermanentsCost"] = (Sacrifice, "Nonland"),
    };

    public override string Name => "filtered-object-costs";
    public override string Description => "Replace the mechanical sacrifice and discard pickers with shared costs.";
    public override bool MayApplyTo(string text) => Replacements.Keys.Any(name => text.Contains(name, StringComparison.Ordinal));

    public override void Visit(FileContext file)
    {
        foreach (var creation in file.Root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            if (creation.Type.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().LastOrDefault() is not { } type
                || !Replacements.TryGetValue(type.Identifier.ValueText, out var mapped)) continue;
            if (creation.Initializer is not null)
            {
                file.Skipped(creation, "move the initializer to an explicit nomination");
                continue;
            }
            var receiver = creation.Type.ToString()[..^(type.Identifier.ValueText.Length)] + mapped.Cost;
            file.Rewritten(creation, "shared cost",
                FileContext.Replace(creation, $"{receiver}.{mapped.Factory}{creation.ArgumentList}"));
        }

        foreach (var use in file.Root.DescendantNodes(descendIntoTrivia: true).OfType<IdentifierNameSyntax>())
        {
            if (!Replacements.TryGetValue(use.Identifier.ValueText, out var mapped)) continue;
            if (use.Ancestors().OfType<ObjectCreationExpressionSyntax>().Any(c => c.Type.Span.Contains(use.Span))) continue;
            if (use.Ancestors().OfType<TypeOfExpressionSyntax>().Any() && use.Ancestors().OfType<AttributeSyntax>().Any()) continue;
            file.Rewritten(use, "shared cost type", FileContext.Replace(use, mapped.Cost));
        }
    }
}
