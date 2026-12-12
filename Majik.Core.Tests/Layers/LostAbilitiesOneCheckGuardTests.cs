using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #5543, CR 613.1f: whether a permanent has lost an ability is answered in one place, its ability list
/// (<c>Card.Abilities</c> / <c>Card.IsOnUpFace</c>). Code that needs to know asks the list for the ability
/// object. A second check of its own is how triggered, activated and mana abilities came to be missed.
/// A static ability with no object to ask for gets one (see <c>DampingSphereLandAbility</c>).
/// </summary>
[Trait("Category", "Guard")]
public sealed class LostAbilitiesOneCheckGuardTests
{
    // Each member that answers the question, and the files that may name it.
    private static readonly (string Member, string[] Files)[] Askers =
    [
        ("CurrentAbilityLoss", ["Permanent.cs", "Card.cs", "Card.TransformedFace.cs"]),
        ("LossOf", ["Permanent.cs", "ContinuousEffectsService.LostAbilities.cs", "EffectiveManaAbilities.cs"]),
        ("LosesRulesTextAbilities", ["ContinuousEffectsService.cs", "ContinuousEffectsService.LostAbilities.cs",
            "EffectiveManaAbilities.cs", "LiveDefinition.cs", "LandTypeSetting.cs"]),
        ("RemovesAllAbilities", ["ContinuousEffectsService.LostAbilities.cs", "DefinedEffects.cs"]),
        ("HasLostPrintedAbilities", []),
        ("HasLostItsOwnAbilities", ["Permanent.cs", "ReplacementBus.cs"]),
        // A Siege's intrinsic ability (CR 310.11b) comes from its subtype and is no object on the card.
        ("HasLostTheAbilitiesItsTypesGive", ["Permanent.cs", "SiegeDefeat.cs"]),
        // The lists that leave nothing out: for copying, building and registering, never for the rules.
        ("AbilitiesOnUpFace", ["Card.cs", "Card.TransformedFace.cs", "ContinuousEffectsService.cs", "CopyEffects.cs"]),
        ("CopiableAbilitiesOnUpFace", ["Card.TransformedFace.cs", "CopyEffects.cs", "PrintedCastOptions.cs"]),
        ("AbilitiesOfEveryFace", ["TriggerManager.cs", "CardImplementation.cs", "LegacyPermanentFaces.cs", "SagaBinder.cs",
            "Card.TransformedFace.cs", "Permanent.cs", "CopyGifts.cs", "DampingSphereCappedManaAbility.cs"]),
    ];

    [Fact]
    public void NothingElseAsksWhetherAPermanentHasLostItsAbilities()
    {
        var root = Ratchet.RepoRoot();
        var found = new List<string>();
        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;
            var code = string.Join('\n', File.ReadLines(file).Where(line => !line.TrimStart().StartsWith("//")));
            foreach (var (member, files) in Askers)
                if (!files.Contains(Path.GetFileName(file)) && Regex.IsMatch(code, $@"\b{member}\b"))
                    found.Add($"{relative}: {member}");
        }

        found.Should().BeEmpty("ask the permanent's ability list for the ability instead (CR 613.1f)");
    }
}
