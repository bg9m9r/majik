using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #5254 — a Class's level-up abilities have one mechanism, <c>ClassLevelUp.Ability</c>
/// (CR 716.3: only as a sorcery; CR 716.4: only while the Class is one level below
/// the level it gives). A Class that builds its own level-up lets a player pay for a
/// level it cannot reach, and fails here.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ClassLevelUpGuardTests
{
    [Fact]
    public void EveryClassFactory_BuildsItsLevelUpsThroughTheSharedGate()
    {
        var factories = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");
        var classes = Directory.GetFiles(factories, "*.cs")
            .Where(f => File.ReadAllText(f).Contains("new ClassState(", StringComparison.Ordinal))
            .ToList();
        classes.Select(Path.GetFileName).Should().Contain(
            ["InnkeepersTalentFactory.cs", "ArtistsTalentFactory.cs", "BanditsTalentFactory.cs",
                "CaretakersTalentFactory.cs", "StormchasersTalentFactory.cs"],
            "the guard reads the Classes it was written for");

        var bypassing = classes
            .Where(f => !File.ReadAllText(f).Contains("ClassLevelUp.Ability(", StringComparison.Ordinal))
            .Select(Path.GetFileName);
        bypassing.Should().BeEmpty("a Class's level-ups are ClassLevelUp.Ability, never a copy of it");
    }

    [Fact]
    public void EveryClassCard_AtLevelOne_OffersOnlyTheSecondLevel_AsASorcery()
    {
        var classes = EmbeddedCardRepository.Shared
            .Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => row.TypeLine.Contains("Class", StringComparison.Ordinal)
                && ImplementedCardNames.FactoryBackedNames.Contains(row.Name))
            .OrderBy(row => row.Name, StringComparer.Ordinal)
            .ToList();
        classes.Should().HaveCountGreaterThanOrEqualTo(5);

        var wrong = new List<string>();
        foreach (var row in classes)
        {
            using var game = new TestGame();
            var card = (Permanent)game.Place(game.Alice, row.Name);
            if (card.ClassState is not { } state) { wrong.Add($"{row.Name}: no ClassState"); continue; }
            var levelUps = card.Abilities.OfType<ActivatedAbility>().Where(a => a.IsSorcerySpeed).ToList();
            if (levelUps.Count != state.MaxLevel - 1) { wrong.Add($"{row.Name}: {levelUps.Count} level-ups"); continue; }
            var open = levelUps.Count(a => a.CanActivateNow());
            if (open != 1) wrong.Add($"{row.Name}: {open} level-ups open at level 1");
        }

        wrong.Should().BeEmpty("only level 2 can be gained from level 1 (CR 716.4)");
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
