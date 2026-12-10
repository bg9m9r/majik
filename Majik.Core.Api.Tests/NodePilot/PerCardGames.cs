using FluentAssertions;
using Majik.Core.CardText;
using Majik.Core.Definitions;
using Majik.Core.Api.Tests.Families;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// The generated per-card games of the pilot slice (L11, spec 4.9, 10.4): every pool card with a line of the slice is played in a real
/// game on the old route (the card built by its name) and, from the grammar's reading of its line, on the definition route (a card
/// built from the tree), under the plain scenario and under a control change, three seats and a copy. A card whose two routes disagree is
/// reported and is not claimed.
/// </summary>
[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class PerCardGames(ITestOutputHelper output)
{
    public sealed record Game(PilotSlice.SliceLine Occurrence, ActivatedAbilityDef Tree)
    {
        public string Card => Occurrence.Card.Name;
        public int Number => Occurrence.Number;
        public string Line => Occurrence.Printed;
        public bool HistoricalOnly => Occurrence.HistoricalOnly;
    }

    /// <summary>One game for each distinct (card, line) the grammar reads whole: its tree, and where the card's own ability stands among those with the same costs and targets.</summary>
    public static IReadOnlyList<Game> Games { get; } = Cut();

    private static IReadOnlyList<Game> Cut()
    {
        var games = new List<Game>();
        foreach (var group in PilotSlice.Lines.GroupBy(l => l.Card.Name))
        {
            foreach (var line in group.OrderBy(l => l.Number))
            {
                var tree = Grammar.Engine.ReadLine<ActivatedAbilityDef>(line.Printed, line.Card, out _);
                if (tree is null) continue;
                games.Add(new Game(line, tree));
            }
        }

        return games;
    }

    /// <summary>The games whose card has, on the old route, an ability that does what its line says (plain), with the place of that ability.</summary>
    public static IReadOnlyList<(Game Game, int Index)> OnTheOldRoute => _onTheOldRoute.Value;

    private sealed record Attempt(string? Failure, int Candidates);
    private sealed record OldResult(int? Index, string? Failure);
    private static readonly Lazy<IReadOnlyDictionary<Game, OldResult>> OldResults = new(() =>
        Games.Where(g => !g.HistoricalOnly).ToDictionary(g => g, g => TryOld(g).GetAwaiter().GetResult()));
    private static readonly Lazy<IReadOnlyList<(Game, int)>> _onTheOldRoute = new(() =>
        [.. OldResults.Value.Where(pair => pair.Value.Index.HasValue).Select(pair => (pair.Key, pair.Value.Index!.Value))]);

    private static async Task<OldResult> TryOld(Game game)
    {
        var first = await Play(game, Variant.Plain, true, 0);
        if (first.Failure is null) return new(0, null);
        for (var index = 1; index < first.Candidates; index++)
            if ((await Play(game, Variant.Plain, true, index)).Failure is null) return new(index, null);
        return new(null, first.Failure);
    }

    internal static async Task<string?> Run(Game game, Variant variant, bool byName, int index = 0) =>
        (await Play(game, variant, byName, index)).Failure;

    private static async Task<Attempt> Play(Game game, Variant variant, bool byName, int index)
    {
        using var scene = new Scene(variant == Variant.ThreeSeats ? 3 : 2);
        AbilityRun? run = null;
        try
        {
            run = AbilityRun.ArrangeOccurrence(scene, game, variant, byName, index);
            await run.Play(game.Tree);
            run.Check();
            return new(null, run.CandidateCount);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new($"{e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}", run?.CandidateCount ?? 0);
        }
    }

    [Fact]
    public async Task EveryCard_PlainOnBothRoutes_Agreement()
    {
        var agree = 0;
        var noOldRoute = new List<string>();
        var disagree = new List<string>();
        foreach (var game in Games)
        {
            if (game.HistoricalOnly)
            {
                (await Run(game, Variant.Plain, byName: false)).Should().BeNull(game.Line);
                noOldRoute.Add($"{game.Card} line {game.Number} (archived printing)");
                continue;
            }
            var old = OldResults.Value[game].Failure;
            var def = await Run(game, Variant.Plain, byName: false);
            if (def is not null) disagree.Add($"{game.Card} line {game.Number}: definition: {Cut(def)}");
            else if (old is null) agree++;
            else if (old is not null && old.Contains("; it has []", StringComparison.Ordinal) && !old.Contains("req=", StringComparison.Ordinal)) noOldRoute.Add($"{game.Card} line {game.Number}" + (def is null ? "" : $" [definition: {Cut(def)}]"));
            else disagree.Add($"{game.Card} line {game.Number} [{(old is null ? "old ok" : "old: " + Cut(old))} | {(def is null ? "definition ok" : "definition: " + Cut(def))}] {game.Line}");
        }

        output.WriteLine($"{Games.Count} games, {agree} agree, {noOldRoute.Count} have no ability on the old route, {disagree.Count} disagree");
        foreach (var line in disagree) output.WriteLine(line);

        disagree.Should().BeEmpty("every disagreement needs a resolution on the printed card before both routes are certified");
    }

    private static string Cut(string s) => s.Length > 260 ? s[..260] : s;

    public static IEnumerable<object[]> LevelBands() =>
        Games.Where(game => game.Occurrence.Section.Kind == SectionKind.LevelBand)
            .Select(game => new object[] { game.Card, game.Number });

    [Theory]
    [MemberData(nameof(LevelBands))]
    public async Task PrintedLevelBand_GrantsOnlyInsideTheRange(string card, int number)
    {
        var game = Games.Single(g => g.Card == card && g.Number == number);
        (await Run(game, Variant.Plain, byName: false)).Should().BeNull();
        foreach (var mutate in new Func<LevelBandActivation, LevelBandActivation>[]
        {
            b => b with { Band = b.Band with { MinLevel = b.Band.MinLevel - 1 } },
            b => b with { Band = b.Band with { MaxLevel = b.Band.MaxLevel == int.MaxValue ? b.Band.MinLevel : b.Band.MaxLevel + 1 } },
            b => b with { Band = b.Band with { Power = b.Band.Power + 1 } },
            b => b with { Band = b.Band with { Toughness = b.Band.Toughness + 1 } },
            b => b with { Activations = default },
        })
        {
            using var scene = new Scene();
            var run = AbilityRun.ArrangeOccurrence(scene, game, Variant.Plain, byName: false, 0);
            run.ChangeBand = mutate;
            var failure = await Record.ExceptionAsync(() => run.Play(game.Tree));
            failure.Should().BeOfType<Xunit.Sdk.XunitException>("each independent field change must break an observed band boundary or grant");
        }
    }

    public static TheoryData<string> Scenarios() => new() { "ControlChange", "ThreeSeats", "SourceLeaves", "TargetLeaves", "Replaced" };

    /// <summary>Every card on the definition route (built from the tree its line reads to), under each scenario.</summary>
    [Theory]
    [InlineData("Copy")]
    [MemberData(nameof(Scenarios))]
    public async Task EveryCard_OnTheDefinitionRoute_UnderTheScenario(string scenario)
    {
        var variant = Enum.Parse<Variant>(scenario);
        var failed = new List<string>();
        var cases = Games.Where(g => variant != Variant.TargetLeaves || g.Tree.Targets.Count > 0).ToArray();
        foreach (var game in cases)
            if (await Run(game, variant, byName: false) is { } failure) failed.Add($"{game.Card} line {game.Number}: {Cut(failure)}");
        output.WriteLine($"{scenario}: {cases.Length} games on the definition route, {failed.Count} failed");
        foreach (var failure in failed) output.WriteLine(failure);
        failed.Should().BeEmpty();
    }

    /// <summary>Every card of the old route whose ability does what its line says, under each scenario and as a copy.</summary>
    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task EveryCard_OnTheOldRoute_UnderTheScenario(string scenario)
    {
        var variant = Enum.Parse<Variant>(scenario);
        var failed = new List<string>();
        var cases = OnTheOldRoute.Where(o => variant != Variant.TargetLeaves || o.Game.Tree.Targets.Count > 0).ToArray();
        foreach (var (game, index) in cases)
            if (await Run(game, variant, byName: true, index) is { } failure) failed.Add($"{game.Card} line {game.Number}: {Cut(failure)}");
        output.WriteLine($"{scenario}: {cases.Length} games on the old route, {failed.Count} failed");
        failed.Should().BeEmpty();
    }

    [Fact]
    public async Task EveryCard_OnTheOldRoute_AsACopy()
    {
        var failed = new List<string>();
        foreach (var (game, index) in OnTheOldRoute)
            if (await Run(game, Variant.Copy, byName: true, index) is { } failure) failed.Add($"{game.Card} line {game.Number}: {Cut(failure)}");
        output.WriteLine($"Copy: {OnTheOldRoute.Count} games on the old route, {failed.Count} failed");
        foreach (var failure in failed) output.WriteLine(failure);
        failed.Should().BeEmpty();
    }
}
