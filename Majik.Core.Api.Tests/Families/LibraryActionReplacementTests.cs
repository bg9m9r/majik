using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Tokens;
using Majik.Core.Keywords;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

public sealed class LibraryActionReplacementTests
{
    [ProvesFamily("line." + KeywordActionFamilies.Scry, Scenario.Replacement)]
    [Theory]
    [InlineData("Kenessos, Priest of Thassa", 2, 1)]
    [InlineData("Eligeth, Crossroads Augur", 0, 2)]
    public async Task OptObeysScryReplacement(string permanent, int scry, int draws)
    {
        var deck = new TestSeat(Deck: ["Mountain", "Island", "Swamp", "Forest"]);
        using var game = new TestGame(deck, bob: deck);
        game.Place(game.Alice, permanent);
        var scries = game.Record<KeywordActionEvent>();
        var cards = game.Record<CardDrawnEvent>();
        var opt = game.Place(game.Alice, "Opt", ZoneType.Hand);
        game.AddMana(game.Alice, "U");

        (await game.CastAsync(game.Alice, opt)).Should().BeTrue();
        await game.ResolveAsync();

        cards.Should().HaveCount(draws);
        if (scry == 0) scries.Should().BeEmpty();
        else scries.Should().ContainSingle(e => e.Action == KeywordActionFamilies.Scry && e.Amount == scry);
    }

    private const string Kenessos = "Kenessos, Priest of Thassa";
    private const string Eligeth = "Eligeth, Crossroads Augur";
    private const string Enhanced = "Enhanced Surveillance";
    private static TestSeat Deck() => new(Deck: ["Forest", "Island", "Plains", "Mountain", "Swamp", "Wastes"]);

    private static async Task Cast(TestGame game, Player player, string name, string mana, params object[] targets)
    {
        var spell = game.Place(player, name, ZoneType.Hand);
        game.AddMana(player, mana);
        (await game.CastAsync(player, spell, targets)).Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    public async Task Opt_AffectedPlayerOrdersReplacements_ThenDrawsForItsPrintedInstruction(int choice, int converted)
    {
        using var game = new TestGame(Deck(), Deck());
        var actor = game.Bob;
        game.Place(actor, Kenessos);
        var source = game.Place(actor, Eligeth);
        var groups = new List<int>();
        game.Services.Replacements.Register(new LambdaReplacement<DrawCountIntent>((i, _) => i.Player == actor,
            (i, _) => { groups.Add(i.Count); return i with { Count = i.Count + 1 }; }));
        var scries = game.Record<KeywordActionEvent>();
        var looks = game.Record<CardRevealedEvent>();
        var draws = game.Record<CardDrawnEvent>();
        var log = new DecisionLog();
        log.Attach(game.Game);
        var triggers = 0;
        game.Services.Triggers.RegisterTriggeredAbility(new TriggeredAbility(source, actor,
            new EventTriggerCondition<KeywordActionEvent>((e, _) => e.Action == KeywordActionFamilies.Scry && e.Player == actor),
            effects: [new Effect("whenever you scry", () => triggers++)]));
        game.Script(actor).QueueReplacementOrder(choice);
        await Cast(game, actor, "Opt", "U");
        await game.ResolveAsync();

        var order = log.Entries.Select(e => e.Decision).OfType<ChooseOption>()
            .Should().ContainSingle(d => d.Context.Reason == DecisionReason.ReplacementOrder).Which;
        order.For.Should().BeSameAs(actor);
        order.Options.Should().HaveCount(2);
        order.Options[choice].Should().StartWith(choice == 0 ? Kenessos : Eligeth);
        groups.Should().Equal(converted, 1);
        draws.Should().HaveCount(converted + 3);
        looks.Where(e => e.Reason == "Scry").Should().BeEmpty();
        log.Entries.Should().NotContain(e => e.Decision.Context.Reason == DecisionReason.Scry);
        scries.Should().BeEmpty();
        triggers.Should().Be(0);
    }

    [Fact]
    public async Task CrypticAnnelid_ReplacesEachInstructionAndLooksAtTheLibraryItInherits()
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, Kenessos);
        var cards = game.Alice.Zones.Library.GetCards().ToList();
        game.Script(game.Alice).QueueScryDecision(new([cards[0]], [cards[1]]));
        game.Script(game.Alice).QueueScryDecision(new([cards[1]], [cards[3], cards[2]]));
        var seen = game.Record<KeywordActionEvent>();
        await game.EnterAsync(game.Alice, "Cryptic Annelid");
        await game.ResolveAsync();

        seen.Select(e => e.Amount).Should().Equal(2, 3, 4);
        seen[0].Objects.Should().Equal(cards.Take(2));
        seen[1].Objects.Should().Equal(cards.Skip(1).Take(3));
        seen[2].Objects.Should().Equal(cards[3], cards[2], cards[4], cards[5]);
    }

    [Theory]
    [InlineData(0, 1, true, 0, 0, 1)]
    [InlineData(3, 2, false, 4, 2, 1)]
    [InlineData(3, 0, false, 4, 0, 0)]
    [InlineData(3, 2, true, 0, 0, 2)]
    public async Task KozileksCommand_TargetScriesXThenDraws(int x, int available, bool convert,
        int instructed, int looked, int drawn)
    {
        using var game = new TestGame(Deck(), new TestSeat(Deck: Deck().Deck!.Take(available).ToArray()));
        game.Place(game.Bob, Kenessos);
        if (convert) game.Place(game.Bob, Eligeth);
        var seen = game.Record<KeywordActionEvent>();
        var cards = game.Record<CardDrawnEvent>();
        var groups = new List<int>();
        game.Services.Replacements.Register(new LambdaReplacement<DrawCountIntent>((i, _) => i.Player == game.Bob,
            (i, _) => { groups.Add(i.Count); return i; }));
        var log = new DecisionLog();
        log.Attach(game.Game);
        game.Script(game.Alice).QueueModes(0, 1);
        game.Script(game.Alice).QueueX(x);
        await Cast(game, game.Alice, "Kozilek's Command", new string('C', x + 2), game.Alice, game.Bob);
        await game.ResolveAsync();

        cards.Should().HaveCount(drawn);
        if (instructed == 0) seen.Where(e => e.Action == "scry").Should().BeEmpty();
        else
        {
            var scry = seen.Should().ContainSingle(e => e.Action == "scry").Which;
            scry.Player.Should().BeSameAs(game.Bob);
            scry.Amount.Should().Be(instructed);
            scry.Objects.Should().HaveCount(looked);
        }
        groups.Should().Equal(convert && x > 0 ? new[] { x + 1, 1 } : new[] { 1 });
        var choices = log.Entries.Where(e => e.Decision.Context.Reason == DecisionReason.ReplacementOrder).ToList();
        if (convert && x > 0) choices.Should().ContainSingle().Which.Decision.For.Should().BeSameAs(game.Bob);
        else choices.Should().BeEmpty();
    }

    [Fact]
    public async Task RumorGatherer_SecondResolutionDraws_ThirdScriesAgain()
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, Kenessos);
        game.Place(game.Alice, "Rumor Gatherer");
        var seen = game.Record<KeywordActionEvent>();
        var draws = game.Record<CardDrawnEvent>();
        for (int i = 1; i <= 3; i++)
        {
            await game.EnterAsync(game.Alice, "Grizzly Bears");
            await game.ResolveAsync();
            draws.Should().HaveCount(i >= 2 ? 1 : 0);
            seen.Should().HaveCount(i == 3 ? 2 : 1);
        }
        seen.Select(e => e.Amount).Should().Equal(2, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JettReno_UsesResolvingPowerBeforeOfferingSurveil(bool pump)
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, Enhanced);
        var jett = (Permanent)game.Place(game.Alice, "Jett Reno, Problem Solver");
        var seen = game.Record<SurveilEvent>();
        var draws = game.Record<CardDrawnEvent>();
        var log = new DecisionLog();
        log.Attach(game.Game);
        game.Script(game.Alice).QueueYesNo(false);
        Fx.Tap(jett, game.Alice);
        if (pump) await Cast(game, game.Alice, "Giant Growth", "G", jett);
        await game.ResolveAsync();
        seen.Should().HaveCount(pump ? 0 : 1);
        draws.Should().HaveCount(pump ? 1 : 0);
        log.Entries.Count(e => e.Decision.Context.Reason == DecisionReason.May).Should().Be(pump ? 0 : 1);
    }

    [Fact]
    [ProvesFamily("line." + KeywordActionFamilies.Scry, Scenario.ThreeSeats)]
    public async Task EagerConstruct_AllPlayersChooseBeforeAnyLook_AllPartitionsPrecedeAllMoves()
    {
        using var game = new TestGame(Deck(), Deck(), Deck());
        var trace = new List<string>();
        var first = game.Players.ToDictionary(p => p, p => p.Zones.Library.GetCards().First());
        game.Place(game.Carol, Kenessos);
        foreach (var player in game.Players) game.Script(player).QueueYesNo(player != game.Bob);
        game.Script(game.Alice).QueueScryDecision(new([first[game.Alice]], []));
        game.Script(game.Carol).QueueScryDecision(new([first[game.Carol]], [game.Carol.Zones.Library.GetCards().ElementAt(1)]));
        game.Services.Decisions.Decided += e =>
        {
            var decision = e.Decision;
            if (decision.Context.Reason is not (DecisionReason.May or DecisionReason.Scry)) return;
            trace.Add($"{decision.Context.Reason} {decision.For.Name}");
            foreach (var player in game.Players)
                player.Zones.Library.GetCards().First().Should().BeSameAs(first[player]);
        };
        game.Services.EventBus.Subscribe<CardRevealedEvent>(e => trace.Add($"look {e.Player.Name}"));
        game.Services.EventBus.Subscribe<KeywordActionEvent>(e =>
        {
            trace.Add($"scry {e.Player.Name} {e.Amount}");
            game.Alice.Zones.Library.GetCards().Last().Should().BeSameAs(first[game.Alice]);
            game.Carol.Zones.Library.GetCards().Last().Should().BeSameAs(first[game.Carol]);
        });
        await game.EnterAsync(game.Bob, "Eager Construct");
        await game.ResolveAsync();
        trace.Should().Equal("May Alice", "May Bob", "May Carol", "look Alice", "look Carol", "look Carol",
            "Scry Alice", "Scry Carol", "scry Alice 1", "scry Carol 2");
    }

    [Fact]
    public async Task ScryReadsTheModifierOnResolution_HalimarDepthsIsAnOrdinaryLook()
    {
        using var game = new TestGame(Deck());
        var modifier = game.Place(game.Alice, Kenessos);
        var seen = game.Record<KeywordActionEvent>();
        var log = new DecisionLog();
        log.Attach(game.Game);
        await game.EnterAsync(game.Alice, "Halimar Depths");
        await game.ResolveAsync();
        seen.Should().BeEmpty();
        log.Entries.Should().ContainSingle(e => e.Decision.Context.Reason == DecisionReason.ReorderLibrary);
        await Cast(game, game.Alice, "Opt", "U");
        game.Services.Zones.MoveCard(modifier, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();
        seen.Should().ContainSingle().Which.Amount.Should().Be(1);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 1)]
    public async Task EnhancedSurveillance_OptionalExtraLookKeepsTheInstructionAtOne(bool accept, int looked)
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, Enhanced);
        game.Place(game.Alice, Kenessos);
        game.Place(game.Alice, Eligeth);
        var trace = new List<string>();
        game.Services.Decisions.Decided += e =>
        {
            if (e.Decision.Context.Reason is DecisionReason.May or DecisionReason.Surveil)
                trace.Add(e.Decision.Context.Reason.ToString());
        };
        game.Services.EventBus.Subscribe<CardRevealedEvent>(e => trace.Add(e.Reason + " look"));
        var events = game.Record<SurveilEvent>();
        var family = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueYesNo(accept);
        await game.EnterAsync(game.Alice, "Underground Mortuary");
        await game.ResolveAsync();
        trace.Should().Equal(new[] { "May" }.Concat(Enumerable.Repeat("Surveil look", looked)).Append("Surveil"));
        var completion = events.Should().ContainSingle().Which;
        completion.N.Should().Be(1);
        completion.Cards.Should().HaveCount(looked);
        family.Should().ContainSingle().Which.Objects.Should().Equal(completion.Cards);
    }

    [Fact]
    public async Task ShardConvertsItsScryBeforeItsOwnDraw()
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, Eligeth);
        var shard = TokenFactory.CreateShard(game.Alice, game.Services.Zones);
        var seen = game.Record<KeywordActionEvent>();
        var draws = game.Record<CardDrawnEvent>();
        game.AddMana(game.Alice, "CC");
        (await game.ActivateAsync(game.Alice, shard.Abilities.OfType<IActivatedAbility>().Single())).Should().BeTrue();
        await game.ResolveAsync();
        seen.Should().BeEmpty();
        draws.Should().HaveCount(2);
    }

    [Fact]
    public async Task IndependentSurveilAbilitiesEachOfferTheirOwnExtraTwo()
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, Enhanced);
        game.Place(game.Alice, Enhanced);
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueYesNo(true);
        var seen = game.Record<SurveilEvent>();
        await game.EnterAsync(game.Alice, "Underground Mortuary");
        await game.ResolveAsync();
        var completion = seen.Should().ContainSingle().Which;
        completion.N.Should().Be(1);
        completion.Cards.Should().HaveCount(5);
    }

    [Fact]
    public async Task ScryOnEmptyLibraryStillTriggersOnce()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, Kenessos);
        var triggers = 0;
        game.Services.Triggers.RegisterTriggeredAbility(new TriggeredAbility(source, game.Alice,
            new EventTriggerCondition<KeywordActionEvent>((e, _) => e.Action == "scry" && e.Player == game.Alice),
            effects: [new Effect("whenever you scry", () => triggers++)]));
        var seen = game.Record<KeywordActionEvent>();
        var log = new DecisionLog();
        log.Attach(game.Game);
        await game.EnterAsync(game.Alice, "Temple of Mystery");
        await game.ResolveAsync();
        var scry = seen.Should().ContainSingle().Which;
        scry.Amount.Should().Be(2);
        scry.Objects.Should().BeEmpty();
        log.Entries.Should().NotContain(e => e.Decision.Context.Reason == DecisionReason.Scry);
        triggers.Should().Be(1);
    }
}
