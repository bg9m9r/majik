using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Xunit;
using Xunit.Abstractions;
using Majik.TestSupport;

namespace Majik.Core.Tests.Primitives;

/// <summary>
/// CR 701.34a — proliferate: "choose any number of permanents and/or players
/// that have a counter, then give each one additional counter of each kind
/// that permanent or player already has." The primitive
/// (<see cref="Proliferate"/>), the bots' choice (<see cref="ProliferatePolicy"/>)
/// and the inventory of cards that print it.
/// </summary>
[Trait("Category", "Guard")]
public sealed class ProliferateTests(ITestOutputHelper output)
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Creature OnBattlefield(Player controller, string name, params (CounterType Kind, int Count)[] counters)
    {
        var creature = new Creature(name, "1G", 3, 3);
        creature.SetOwner(controller);
        creature.SetController(controller);
        _game.Place(controller, creature);
        foreach (var (kind, count) in counters) creature.Counters.Add(kind, count);
        return creature;
    }

    [Fact]
    public void Candidates_AreEveryPermanentAndPlayerWithACounter_OnBothSides()
    {
        var grown = OnBattlefield(_alice, "Grown", (CounterType.PlusOnePlusOne, 1));
        OnBattlefield(_alice, "Plain");
        var withered = OnBattlefield(_bob, "Withered", (CounterType.MinusOneMinusOne, 1));
        _bob.AddPoisonCounters(1);

        var candidates = Proliferate.Candidates(new[] { _alice, _bob });

        candidates.Should().HaveCount(3, "a permanent or player without counters cannot be chosen (CR 701.34a)");
        candidates[0].Should().BeSameAs(grown);
        candidates[1].Should().BeSameAs(withered);
        candidates[2].Should().BeSameAs(_bob);
    }

    [Fact]
    public void Apply_GivesOneMoreCounterOfEachKind_ToPermanentsAndPlayers()
    {
        var both = OnBattlefield(_alice, "Both", (CounterType.PlusOnePlusOne, 2), (CounterType.Stun, 1));
        _alice.GainEnergy(2);
        _alice.AddPoisonCounters(1);

        Proliferate.Apply(new object[] { both, _alice }, replacements: null);

        both.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(3);
        both.Counters.Count(CounterType.Stun).Should().Be(2);
        _alice.EnergyCounters.Should().Be(3);
        _alice.PoisonCounters.Should().Be(2);
    }

    [Fact]
    public void Policy_AddsHelpfulCountersToItsOwn_AndHarmfulOnesToTheOpponents()
    {
        var ownGrown = OnBattlefield(_alice, "OwnGrown", (CounterType.PlusOnePlusOne, 1));
        var ownWithered = OnBattlefield(_alice, "OwnWithered", (CounterType.MinusOneMinusOne, 1));
        var theirWithered = OnBattlefield(_bob, "TheirWithered", (CounterType.MinusOneMinusOne, 1));
        var theirWalker = OnBattlefield(_bob, "TheirLoyalty", (CounterType.Loyalty, 3));
        _alice.GainEnergy(1);
        _bob.AddPoisonCounters(2);
        var candidates = Proliferate.Candidates(new[] { _alice, _bob });

        var chosen = ProliferatePolicy.Choose(_alice, candidates);

        chosen.Should().Contain(new object[] { ownGrown, theirWithered, _alice, _bob });
        chosen.Should().NotContain(new object[] { ownWithered, theirWalker });
    }

    [Fact]
    public async Task RunAsync_AsksTheControllersAgent_OneOptionalMultiPick_AndTheBotAnswersWithThePolicy()
    {
        var ownGrown = OnBattlefield(_alice, "OwnGrown", (CounterType.PlusOnePlusOne, 1));
        var theirGrown = OnBattlefield(_bob, "TheirGrown", (CounterType.PlusOnePlusOne, 1));
        var theirWithered = OnBattlefield(_bob, "TheirWithered", (CounterType.MinusOneMinusOne, 1));
        var agent = new RecordingBot();
        var game = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, null, _game.Services.Stack);
        var ctx = new ResolutionContext(_alice, agent, game, Array.Empty<IReadOnlyList<object>>());

        var chosen = await Proliferate.RunAsync(ctx);

        var request = agent.Requests.Should().ContainSingle().Subject;
        request.Kind.Should().Be(ChoiceKind.PickN);
        request.Min.Should().Be(0, "choosing none is allowed");
        request.Max.Should().Be(3);
        request.Optional.Should().BeTrue();
        request.Intent.Should().Be(BotIntent.Proliferate);
        request.Chooser.Should().BeSameAs(_alice);
        chosen.Should().HaveCount(2);
        chosen.Should().Contain(ownGrown).And.Contain(theirWithered);
        ownGrown.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        theirWithered.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(2);
        theirGrown.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "the bot does not grow its opponent's creature");
    }

    [Fact]
    public async Task RunAsync_GivesCountersToWhatThePlayerChose_AndNothingElse()
    {
        var ownGrown = OnBattlefield(_alice, "OwnGrown", (CounterType.PlusOnePlusOne, 1));
        var theirGrown = OnBattlefield(_bob, "TheirGrown", (CounterType.PlusOnePlusOne, 1));
        var plain = OnBattlefield(_bob, "Plain");
        _bob.AddPoisonCounters(1);
        var game = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, null, _game.Services.Stack);

        // The player picks Bob's creature (any number, even an opponent's own
        // good counters).
        var chosen = await Proliferate.RunAsync(new ResolutionContext(
            _alice, new Answering(theirGrown), game, Array.Empty<IReadOnlyList<object>>()));

        chosen.Should().ContainSingle().Which.Should().BeSameAs(theirGrown);
        theirGrown.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        ownGrown.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        plain.Counters.HasAny.Should().BeFalse();
        _bob.PoisonCounters.Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_NamingAPermanentWithNoCounter_IsRefused_AndNothingChanges()
    {
        // CR 701.34a — only what has a counter may be chosen; the answer is
        // refused where every answer is judged.
        var theirGrown = OnBattlefield(_bob, "TheirGrown", (CounterType.PlusOnePlusOne, 1));
        var plain = OnBattlefield(_bob, "Plain");
        var game = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, null, _game.Services.Stack);
        var refused = new List<Majik.Core.Decisions.RefusedAnswer>();
        _game.Services.Decisions.Refused += refused.Add;

        var chosen = await Proliferate.RunAsync(new ResolutionContext(
            _alice, new Answering(theirGrown, plain), game, Array.Empty<IReadOnlyList<object>>()));

        refused.Should().ContainSingle(r => r.Decision is Majik.Core.Decisions.DeclarativeChoice);
        chosen.Should().BeEmpty();
        theirGrown.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        plain.Counters.HasAny.Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_ChoosingNone_ChangesNothing()
    {
        var ownGrown = OnBattlefield(_alice, "OwnGrown", (CounterType.PlusOnePlusOne, 1));
        var game = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, null, _game.Services.Stack);

        var chosen = await Proliferate.RunAsync(new ResolutionContext(
            _alice, new Answering(), game, Array.Empty<IReadOnlyList<object>>()));

        chosen.Should().BeEmpty();
        ownGrown.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    [Fact]
    public async Task RunAsync_WithNothingToChoose_AsksNothing()
    {
        OnBattlefield(_alice, "Plain");
        var agent = new RecordingBot();
        var game = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, null, _game.Services.Stack);

        var chosen = await Proliferate.RunAsync(new ResolutionContext(_alice, agent, game, Array.Empty<IReadOnlyList<object>>()));

        chosen.Should().BeEmpty();
        agent.Requests.Should().BeEmpty();
    }

    // ── Inventory: every implemented card that prints proliferate ────────────

    /// <summary>The implemented cards whose oracle text prints proliferate.
    /// Two-way: a newly implemented one must be added here and use the
    /// primitive; one that stops being implemented must be removed.</summary>
    private static readonly string[] ImplementedProliferateCards =
    {
        "Evolution Sage",
        "Karn's Bastion",
        "Sword of Truth and Justice",
        "Tezzeret's Gambit",
        "Yawgmoth, Thran Physician",
    };

    [Fact]
    public void EveryImplementedCardThatPrintsProliferate_UsesThePrimitive()
    {
        var printing = new EmbeddedCardRepository().Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => Regex.IsMatch(c.OracleText ?? "", @"\bproliferate\b", RegexOptions.IgnoreCase))
            .Select(c => c.Name)
            .Distinct()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        var implemented = printing.Where(ImplementedCardNames.Contains).ToList();
        var missing = printing.Except(implemented).ToList();
        output.WriteLine($"PROLIFERATE cards in the data: {printing.Count}; implemented {implemented.Count}; not implemented {missing.Count}");
        foreach (var name in missing) output.WriteLine($"  not implemented: {name}");

        implemented.Should().Equal(ImplementedProliferateCards,
            "the list of implemented proliferate cards is current (add a newly implemented one, which must use the primitive)");

        var factories = Directory.GetFiles(Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories"), "*.cs");
        foreach (var name in implemented)
        {
            var file = factories.FirstOrDefault(f => File.ReadAllText(f).Contains($"[CardName(\"{name}\")]"));
            file.Should().NotBeNull($"{name} is built by a named factory (a JSON-defined card needs a proliferate verb first)");
            File.ReadAllText(file!).Should().Match(
                text => text.Contains("Primitives.Proliferate.RunAsync") || text.Contains("Primitives.ProliferateEffect("),
                $"{name} proliferates through the one primitive (CR 701.34)");
        }
    }

    [Fact]
    public void NoOtherCode_ImplementsProliferate()
    {
        var root = Path.Combine(RepoRoot(), "Majik.Core");
        var definition = new Regex(@"\b(void|Task|ValueTask)\b[^=;(]*\bProliferate\w*\s*\(");
        var offenders = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.EndsWith(Path.Combine("Primitives", "Proliferate.cs")))
            .SelectMany(f => File.ReadLines(f).Select((l, i) => (f, i, l)))
            .Where(x => definition.IsMatch(x.l))
            .Select(x => $"{Path.GetRelativePath(root, x.f)}:{x.i + 1}: {x.l.Trim()}")
            .ToList();
        offenders.Should().BeEmpty("proliferate has one implementation, Majik.Core.Primitives.Proliferate");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }

    /// <summary>The engine's bot, recording the requests it answers.</summary>
    private sealed class RecordingBot : Majik.Core.Tests.Helpers.DelegatingAgent
    {
        private readonly HeuristicBotAgent _bot = new();
        public List<ChoiceRequest> Requests { get; } = new();
        public override Task<IReadOnlyList<object>> ChooseAsync(GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
        {
            Requests.Add(req);
            return _bot.ChooseAsync(ctx, req, ct);
        }
    }

    /// <summary>A player who answers with the given objects.</summary>
    private sealed class Answering(params object[] answer) : Majik.Core.Tests.Helpers.DelegatingAgent
    {
        public override Task<IReadOnlyList<object>> ChooseAsync(GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<object>>(answer);
    }
}
