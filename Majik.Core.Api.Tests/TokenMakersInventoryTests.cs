using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3973 / #4037 — inventory of every way the engine makes a token, and what a
/// real game gives the token it makes. Every path ends in a battlefield
/// <c>Zone</c> add, which in a live game goes through the zone service and
/// <c>Zone.Place</c>. There the token joins the game's layers service
/// (<c>Zone.JoinTheGamesLayers</c>), and the trigger manager binds its
/// triggered abilities on the <c>CardMovedEvent</c>. A token gets these
/// services by entering the battlefield, so no maker wires them itself.
/// <para>A new way to make a token fails <see cref="EveryWayToMakeAToken_IsListed"/>
/// until it is listed here with the real-game test that proves a token made
/// that way is affected like a card permanent (or "same funnel" when it only
/// builds the token and adds it to a battlefield like the others).</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class TokenMakersInventoryTests(ITestOutputHelper output)
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["TokenFactory.CreateCopiesAsync"] = "awaited copy entry through ZoneService; AuraEntryInAGameTests.CopyingATargetTokenYouControlCanChooseARoleAndGiveItsCopyAnotherHost",
        ["TokenFactory.CreateCopiesOfEachAsync"] = "SagaMechanismInAGameTests.DoppelgangsFableCopyEntersWithItsChosenChapter",
        ["TokenFactory.CreateOnBattlefield"] = "same funnel; Grist's Insect (GameMadeTokensInAGameTests.Grist_TheInsectToken_IsPumpedByGiantGrowth)",
        ["TokenFactory.CreateOnBattlefieldAsync"] = "ZoneServiceLookBackTests.InsidiousRootsSeesACardLeaveTheGraveyardInTheSameEventAndAnEntersWatcherDoesNot",
        ["TokenFactory.CreateEldraziSpawn"] = "GameMadeTokensInAGameTests: Mutagenic Growth, Dismember, Earthshaker Khenra, Bonesplitter, Intangible Virtue, Blood Artist on a Spawn",
        ["TokenFactory.CreateArmy"] = "GameMadeTokensInAGameTests.OrcishBowmasters_TheOrcArmy_IsPumpedByGiantGrowth",
        ["TokenFactory.CreateTreasure"] = "same funnel (noncreature artifact token)",
        ["TokenFactory.CreateFood"] = "same funnel (noncreature artifact token)",
        ["TokenFactory.CreateClue"] = "same funnel (noncreature artifact token)",
        ["TokenFactory.CreateMap"] = "same funnel (noncreature artifact token)",
        ["TokenFactory.CreateBlood"] = "same funnel (noncreature artifact token)",
        ["TokenFactory.CreatePredefined"] = "same funnel (a predefined noncreature token); PredefinedTokenFamilyInAGameTests",
        ["TokenFactory.CreateConstruct"] = "same funnel (builds the token through CreateOnBattlefield); CardsBehindSharedMechanismsTests: Urza's Saga",
        ["TokenFactory.CreatePlant"] = "same funnel (builds the token through CreateOnBattlefield); CardsBehindSharedMechanismsTests: Khalni Garden",
        ["TokenFactory.CreateCopiesOfEach"] = "AuraEntryInAGameTests.CopiesOfDifferentPermanentsChooseAgainstTheSameBattlefield",
        ["TokenFactory.CreateCopies"] = "CopiedCardsInAGameTests (a token copy has its card's abilities, #3703)",
        ["CreateCopyTokenTemplate"] = "GameMadeTokensInAGameTests.CacklingCounterpart_TheTokenCopy_IsPumpedByGiantGrowth",
        ["CreateTokenCopyOfTarget"] = "same funnel (a copy built by a factory)",
        ["IsToken = true"] = "same funnel (a token built by its factory: a copy or a bespoke token)",
        ["MarkAsToken()"] = "same funnel (a card object turned into a token copy)",
    };

    private static readonly Regex Maker = new(
        @"TokenFactory\.Create[A-Za-z]*|IsToken = true|MarkAsToken\(\)|CreateCopyTokenTemplate|CreateTokenCopyOfTarget",
        RegexOptions.Compiled);

    [Fact]
    public void EveryWayToMakeAToken_IsListed()
    {
        var root = RepoRoot();
        var byPath = new Dictionary<string, SortedSet<string>>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Majik.Core"), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.EndsWith("Tokens/TokenFactory.cs", StringComparison.Ordinal)
                || rel.EndsWith("Cards/Permanent.cs", StringComparison.Ordinal)) continue;
            foreach (Match m in Maker.Matches(File.ReadAllText(file)))
            {
                if (!byPath.TryGetValue(m.Value, out var set)) byPath[m.Value] = set = new SortedSet<string>();
                set.Add(Path.GetFileNameWithoutExtension(file));
            }
        }

        foreach (var (path, files) in byPath.OrderByDescending(p => p.Value.Count))
            output.WriteLine($"{path}: {files.Count} file(s); {(Paths.TryGetValue(path, out var why) ? why : "NOT LISTED")}");
        output.WriteLine($"token makers in all: {byPath.Values.SelectMany(f => f).Distinct().Count()} file(s)");

        byPath.Keys.Should().BeSubsetOf(Paths.Keys,
            "a new way to make a token must be listed with how a game gives its token the same services as a card permanent");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }
}
