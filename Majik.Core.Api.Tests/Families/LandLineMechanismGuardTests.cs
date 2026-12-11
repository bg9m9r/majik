using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4999 — the guards of the mechanism defects the land families found, each
/// fixed for its class and held here over the class's inventory, which is
/// read from the card data and the source, not listed by hand.
/// </summary>
[Trait("Category", "Guard")]
public sealed class LandLineMechanismGuardTests(ITestOutputHelper output)
{
    // ── A bounce is the zone service's move ─────────────────────────────

    /// <summary>
    /// The bounce lands returned their land with <c>Fx.BounceToHand(card)</c>
    /// and no zone service, which moved the card by hand: no move event, so
    /// nothing saw it leave the battlefield (CR 603.10a) and no replacement
    /// effect was consulted (CR 614). The funnel now takes the service of
    /// the game the card's owner is seated in, for every caller.
    /// </summary>
    [Fact]
    public void ABounce_WithNoZoneServiceHandedIn_IsStillTheGamesMove()
    {
        using var game = new TestGame();
        var mine = game.Place(game.Alice, "Grizzly Bears");
        // A land of Bob's that Alice controls: it entered under her control.
        var stolen = (Permanent)game.Place(game.Bob, "Forest", ZoneType.Graveyard);
        using (game.Game.EnterScope()) game.Services.Zones.MoveCard(stolen, ZoneType.Graveyard, ZoneType.Battlefield, game.Alice);
        (stolen.Owner, stolen.Controller).Should().Be((game.Bob, game.Alice));
        var moved = game.Record<CardMovedEvent>();

        using (game.Game.EnterScope())
        {
            Fx.BounceToHand(mine);
            Fx.BounceToHand(stolen);
        }

        moved.Select(e => (e.Card, e.FromZone, e.ToZone)).Should().Equal(
            [(mine, ZoneType.Battlefield, ZoneType.Hand), (stolen, ZoneType.Battlefield, ZoneType.Hand)],
            "each bounce is announced once, as a move from the battlefield to a hand");
        game.Alice.Zones.Hand.GetCards().Should().Equal([mine]);
        game.Bob.Zones.Hand.GetCards().Should().Equal([stolen], "a permanent returns to its owner's hand (CR 108.3)");
        game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).Should().BeEmpty();
    }

    /// <summary>The class inventory: the callers that hand the funnel no zone
    /// service. They are safe since the funnel finds it; the count is printed
    /// so a review sees the class.</summary>
    [Fact]
    public void Inventory_BouncesThatHandInNoZoneService()
    {
        var call = new Regex(@"\bBounceToHand(Async)?\(\s*[A-Za-z_][A-Za-z0-9_.]*\s*(,\s*(ctx|rc|c))?\)", RegexOptions.CultureInvariant);
        var root = Path.Combine(RepositoryRoot(), "Majik.Core");
        var callers = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((text, i) => (File: Path.GetRelativePath(root, f), Line: i + 1, Text: text)))
            .Where(l => call.IsMatch(l.Text) && !l.Text.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .ToList();
        foreach (var c in callers) output.WriteLine($"{c.File}:{c.Line}");
        output.WriteLine($"{callers.Count} callers hand BounceToHand no zone service");
        callers.Should().Contain(c => c.File.EndsWith("OracleTriggeredAbilityBinder.cs", StringComparison.Ordinal),
            "the bounce lands' line is bound there");
    }

    // ── "You" in an enters trigger is its controller (#5020) ────────────

    /// <summary>Every land of the pool with a definition whose "When this land
    /// enters, …" line is a keyword action its controller takes. The text
    /// binder built these for the owner; the life-gain and bounce lands are
    /// their families' cases.</summary>
    public static TheoryData<string> LandsThatScryOrSurveilAsTheyEnter()
    {
        var data = new TheoryData<string>();
        var line = new Regex(@"^When this land enters, (scry|surveil) [0-9]+\.", RegexOptions.CultureInvariant | RegexOptions.Multiline);
        foreach (var row in CardRecords.CardsWithADefinition().OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            if (!row.TypeLine.Split('—')[0].Contains("Land", StringComparison.Ordinal)) continue;
            if (line.IsMatch(row.OracleText ?? "")) data.Add(row.Name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(LandsThatScryOrSurveilAsTheyEnter))]
    public async Task ALandsEntersKeywordAction_IsItsControllers_NotItsOwners(string name)
    {
        using var game = new TestGame(alice: new(Deck: ["Forest", "Island"]), bob: new(Deck: ["Swamp", "Plains"]));
        var done = game.Record<KeywordActionEvent>();

        ControlledNotOwned.Put(game, owner: game.Alice, controller: game.Bob, name);
        await game.ResolveAsync();

        done.Should().NotBeEmpty($"{name} has an enters keyword action")
            .And.OnlyContain(e => e.Player == game.Bob, "\"you\" is the ability's controller (CR 109.5, 603.3a)");
    }

    /// <summary>The class inventory of the enters-tapped conditions: no file
    /// that registers one counts "you control" from one player's own
    /// battlefield list. The two reads left are not such a condition and are
    /// in factories no game builds these lines from.</summary>
    [Fact]
    public void NoEntersTappedCondition_ReadsOnePlayersOwnBattlefieldList()
    {
        string[] notACondition =
        [
            "BounceLandCycleFactory.cs: var candidates = controller.Zones.Battlefield.GetCards()",
            "CastleEmberethFactory.cs: var creatures = controller.Zones.Battlefield.GetCards()",
        ];
        var root = Path.Combine(RepositoryRoot(), "Majik.Core", "CardData");
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (File: Path.GetFileName(f), Lines: File.ReadAllLines(f)))
            .Where(f => f.Lines.Any(l => l.Contains("ConditionalEntersTappedReplacement(", StringComparison.Ordinal)))
            .ToList();
        output.WriteLine($"{files.Count} files register a conditional enters-tapped replacement");

        files.Select(f => f.File).Should().Contain(["ConditionalEntersTappedBinder.cs", "SubtypeEntersTappedBinder.cs", "CanopyVistaFactory.cs"]);
        files.SelectMany(f => f.Lines.Where(l => l.Contains(".Zones.Battlefield", StringComparison.Ordinal))
                .Select(l => $"{f.File}: {l.Trim()}"))
            .Except(notACondition).Should().BeEmpty(
                "\"you control\" is read with BattlefieldGroupGatherer.ControlledBy (CR 109.5, 110.2)");
    }

    // ── The whole printed cost of a land's basic-land search ────────────

    private static readonly Regex PaidSearch = new(
        @"^((?:\{[0-9WUBRGC]+\})+), \{T\}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle\.",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>Every land of the pool, with a definition or built from its
    /// text alone, that prints a mana cost before "{T}, Sacrifice this land:
    /// Search your library for a basic land card, …": the binder read the
    /// line from {T} on and built the ability with no mana to pay.</summary>
    public static TheoryData<string, string> LandsThatPayManaToSearch()
    {
        var data = new TheoryData<string, string>();
        foreach (var row in EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue).OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            if (!row.TypeLine.Split('—')[0].Contains("Land", StringComparison.Ordinal)) continue;
            if (PaidSearch.Match(row.OracleText ?? "") is { Success: true } m) data.Add(row.Name, m.Groups[1].Value);
        }
        return data;
    }

    [Fact]
    public void TheInventoryOfLandsThatPayManaToSearch_HasTheKnownLands() =>
        LandsThatPayManaToSearch().Select(row => (string)row[0]).Should()
            .Contain(["Promising Vein", "Shire Terrace", "Unexplored Territory", "Warped Landscape"]);

    [Theory]
    [MemberData(nameof(LandsThatPayManaToSearch))]
    public async Task ALandsBasicLandSearch_CostsThePrintedMana(string name, string mana)
    {
        var cost = ManaCost.Parse(mana);

        // CR 602.2b, 118.3 — without the mana the ability cannot be activated, and nothing is paid.
        using (var game = new TestGame(alice: new(Deck: ["Forest"])))
        {
            var land = (Permanent)game.Place(game.Alice, name);
            if (cost.TotalValue > 1) game.AddMana(game.Alice, string.Concat(Enumerable.Repeat("C", cost.TotalValue - 1)));
            var pool = game.Alice.ManaPool;

            (await game.ActivateAsync(game.Alice, Search(land))).Should().BeFalse($"{name} costs {mana}");

            land.Zone.Should().Be(ZoneType.Battlefield, "an activation that is not paid for is reversed (CR 732.1)");
            land.IsTapped.Should().BeFalse();
            game.Alice.ManaPool.Should().Be(pool);
            game.Services.Stack.GetAll().Should().BeEmpty();
        }

        // With it, the mana is spent as the ability is activated, with {T} and the sacrifice.
        using (var game = new TestGame(alice: new(Deck: ["Forest"])))
        {
            var land = (Permanent)game.Place(game.Alice, name);
            game.AddMana(game.Alice, string.Concat(Enumerable.Repeat("C", cost.TotalValue + 1)));

            (await game.ActivateAsync(game.Alice, Search(land))).Should().BeTrue($"{name}'s controller has {mana}");

            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("C")), $"{name} costs exactly {mana}");
            land.Zone.Should().Be(ZoneType.Graveyard, "it is sacrificed as a cost");
            await game.ResolveAsync();
            game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle()
                .Which.Should().Match<Permanent>(p => p.Name == "Forest" && p.IsTapped);
        }
    }

    private static IActivatedAbility Search(ICard land) =>
        land.Abilities.OfType<ActivatedAbility>().Where(a => a is not IManaAbility && a.TargetRequests.Count == 0)
            .Should().ContainSingle($"{land.Name} has the one ability that searches for a basic land").Subject;

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln was not found above the test binaries.");
    }
}
