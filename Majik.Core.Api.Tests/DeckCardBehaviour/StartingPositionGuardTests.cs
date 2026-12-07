using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3887 / #3909 — a test that plays a game through the facade puts its
/// starting permanents onto the battlefield with <see cref="GameFacade.Place"/>
/// (<see cref="StartingPosition.Put"/>),
/// so a placed permanent is the same as one that entered (its triggers bound,
/// its timestamp older than anything that enters in the game). A direct
/// <c>Zones.Battlefield.AddCard(</c> in such a file fails here. The files
/// below predate the guard: the list only shrinks.
/// </summary>
public sealed class StartingPositionGuardTests
{
    private static readonly Dictionary<string, int> Remaining = new()
    {
        ["Majik.Core.Api.Tests/ActivateLoyaltyAbilityFacadeTests.cs"] = 1,
        ["Majik.Core.Api.Tests/ActivateManaAbilityFacadeTests.cs"] = 5,
        ["Majik.Core.Api.Tests/CardMovedToStackEntryIdTests.cs"] = 2,
        ["Majik.Core.Api.Tests/CastAutoTapSourcesTests.cs"] = 6,
        ["Majik.Core.Api.Tests/CastOptionsInAGameTests.cs"] = 1,
        ["Majik.Core.Api.Tests/CastPoolFirstAndCancelTests.cs"] = 2,
        ["Majik.Core.Api.Tests/CastPromptDeadEndTests.cs"] = 2,
        ["Majik.Core.Api.Tests/CounterFactoriesInAGameTests.cs"] = 1,
        ["Majik.Core.Api.Tests/DeterminismReplayTests.cs"] = 2,
        ["Majik.Core.Api.Tests/GameFacadeTests.cs"] = 4,
        ["Majik.Core.Api.Tests/GameStateSnapshotThreadSafetyTests.cs"] = 1,
        ["Majik.Core.Api.Tests/LegalActionsTargetFeasibilityFacadeTests.cs"] = 1,
        ["Majik.Core.Api.Tests/PriorityAfterCastTests.cs"] = 1,
        ["Majik.Core.Api.Tests/PriorityLegalActionsTests.cs"] = 1,
        ["Majik.Core.Api.Tests/PriorityPlayerIdTests.cs"] = 1,
        ["Majik.Core.Api.Tests/RehydrateTests.cs"] = 2,
        ["Majik.Core.Api.Tests/RejectedAnswerKeepsPromptTests.cs"] = 1,
        ["Majik.Core.Api.Tests/SnapshotReplayTests.cs"] = 2,
        ["Majik.Core.Api.Tests/SpellBeingCastSnapshotTests.cs"] = 1,
        ["Majik.Core.Api.Tests/UnsupportedSpellsTests.cs"] = 1,
    };

    [Fact]
    public void LiveGameTests_PlaceStartingPermanents_ThroughStartingPosition()
    {
        var root = RepoRoot();
        var found = new Dictionary<string, int>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Majik.Core.Api.Tests"), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
            var lines = File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("//")).ToList();
            if (!lines.Any(l => l.Contains("StartFullGameAsync") || l.Contains(".StartAsync("))) continue;
            var n = lines.Sum(l => Regex.Matches(l, @"Zones\.Battlefield\.AddCard\(").Count);
            if (n > 0) found[rel] = n;
        }

        foreach (var (file, n) in found)
            n.Should().BeLessThanOrEqualTo(Remaining.GetValueOrDefault(file),
                $"{file} plays a game through the facade: put starting permanents with GameFacade.Place (StartingPosition.Put), not Zones.Battlefield.AddCard");
        found.Should().BeEquivalentTo(Remaining,
            "the list only shrinks: when a file stops adding directly, lower or remove its entry");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}

/// <summary>
/// #4510 / #4387 — what a placed permanent registers is the game's: it holds
/// in the game and nowhere else.
/// </summary>
[Collection(RegistryFallbackCollection.Name)]
public sealed class PlacedRestrictionsTests
{
    private static bool Listed(PromptDto p, ICard card, string kind) =>
        p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.Kind == kind) == true;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlacedCursedTotemAndKarn_StopAbilitiesInThatGame_AndLeaveNothingBehind(bool restricted)
    {
        var before = RegistryStores.Snapshot(RegistryStores.Fallback);
        var t = LiveTable.Create(
            new Seat(Battlefield: restricted ? ["Cursed Totem", "Mogg Fanatic", "Mind Stone"] : ["Mogg Fanatic", "Mind Stone"]),
            new Seat(Battlefield: restricted ? ["Karn, the Great Creator"] : []));
        var fanatic = t.In(t.Alice, ZoneType.Battlefield, "Mogg Fanatic");
        var stone = t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        bool? creatureAbility = null, artifactMana = null;

        await t.RunAsync(t.InMain(() => null), maxTurns: 1);
        t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.LegalActions is not null).ToList().ForEach(p =>
        {
            creatureAbility = (creatureAbility ?? false) || Listed(p, fanatic, PriorityLegalActions.ActivatedKind);
            artifactMana = (artifactMana ?? false) || Listed(p, stone, PriorityLegalActions.ManaKind);
        });
        t.Facade.Dispose();

        t.Problems.Should().BeEmpty();
        creatureAbility.Should().Be(!restricted, "Cursed Totem: activated abilities of creatures can't be activated");
        artifactMana.Should().Be(!restricted, "Karn: activated abilities of artifacts your opponents control can't be activated");
        var after = RegistryStores.Snapshot(RegistryStores.Fallback);
        foreach (var (registry, contents) in after)
            contents.Should().Equal(before[registry], $"{registry}'s process-wide store");
    }
}
