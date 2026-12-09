using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3887 — a player's life gain and counters consult the game's replacement
/// bus (CR 614.1). Two guards:
/// <list type="number">
///   <item>every player of a game has the game's bus attached, so an effect
///         registered on it is seen by <c>Player.GainLife</c> and the player
///         counter service;</item>
///   <item>every card factory that registers a replacement of a player's life
///         gain or counters does so on a path the live game calls: the build
///         context (<c>Create(CardBuildContext)</c>), the cast's
///         <c>Definition(SpellBindContext)</c>, or a player's own bus at
///         resolution. A factory whose registration only an overload the
///         dispatcher never calls reaches is listed with its item, and the
///         list may only shrink.</item>
/// </list>
/// </summary>
[Trait("Category", "Guard")]
public sealed class PlayerReplacementWiringGuardTests
{
    [Fact]
    public void EveryPlayerOfAGame_HasTheGamesReplacementBus()
    {
        var facade = GameFacade.Create("Alice", "Bob", Array.Empty<Majik.Core.Cards.ICard>(), Array.Empty<Majik.Core.Cards.ICard>());

        facade.Alice.Replacements.Should().BeSameAs(facade.Replacements);
        facade.Bob.Replacements.Should().BeSameAs(facade.Replacements);
    }

    /// <summary>Factories whose player replacement the live game never registers, with the item that tracks each.</summary>
    private static readonly Dictionary<string, string> NotWired = new(StringComparer.Ordinal)
    {
        ["InnkeepersTalentFactory.cs"] = "#3977: level 3's doublers are registered only by an overload the dispatcher never calls",
        ["SulfuricVortexFactory.cs"] = "not in the card data (not legal in Modern): no game builds it",
        ["SuncleanserFactory.cs"] = "#3977: the enters trigger's lock reaches the bus only through an overload the dispatcher never calls",
    };

    private static readonly Regex PlayerReplacement = new(
        @"Register<(LifeGainIntent|PlayerCounterAddIntent)>|LambdaReplacement<(LifeGainIntent|PlayerCounterAddIntent)>|new\s+CantGainLife\(|CantGainLife\.WhileOnBattlefield|new\s+LifeGainLock\(|new\s+(\w+\.)?SkullcrackLifeGainBlocker\(|new\s+\w+PlayerCounterAddReplacement\(|new\s+\w+PlayerLockReplacement\(");

    private static readonly Regex LivePath = new(
        @"static\s+\w+\s+Create\(CardBuildContext\s|static\s+SpellDefinition\s+Definition\([\w.]*SpellBindContext\s|\.Replacements\s+is\s+\{\s*\}\s+\w+|\.Replacements\?\.Register");

    [Fact]
    public void EveryFactoryRegisteringAPlayerReplacement_IsOnALivePath()
    {
        var dir = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");
        var offPath = new List<string>();
        var registering = 0;
        foreach (var path in Directory.EnumerateFiles(dir, "*.cs"))
        {
            var code = string.Join('\n', File.ReadLines(path).Where(l => !l.TrimStart().StartsWith("//")));
            if (!PlayerReplacement.IsMatch(code)) continue;
            registering++;
            if (!LivePath.IsMatch(code)) offPath.Add(Path.GetFileName(path));
        }

        registering.Should().BeGreaterThan(5, "the scan must find the player replacements");
        offPath.Order(StringComparer.Ordinal).Should().Equal(NotWired.Keys.Order(StringComparer.Ordinal),
            "a factory's player replacement must be registered on a path the live game calls (a fixed one leaves the list)");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
