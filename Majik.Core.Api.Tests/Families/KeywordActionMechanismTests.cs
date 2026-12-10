using Majik.Core.Abilities;
using FluentAssertions;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4888 — one mechanism proof for each keyword action (CR 701), in real games
/// built by the engine with the printed cards. A done record that cites a
/// family leans on these for the copies, replacement effects, zone changes and
/// seats of its line; the card itself is played by
/// <see cref="KeywordActionLinesInAGameTests"/>.
/// </summary>
public sealed class KeywordActionMechanismTests
{
    // Distinct cards from the top, so a test can say which card went where.
    private static readonly string[] Library =
    [
        "Mountain", "Island", "Swamp", "Forest", "Plains", "Grizzly Bears", "Hill Giant", "Lightning Bolt",
        "Shock", "Mountain", "Island", "Swamp", "Forest", "Plains", "Mountain", "Island", "Swamp", "Forest",
        "Plains", "Mountain", "Island", "Swamp",
    ];

    private static TestSeat Deck(params string[] library) => new(Deck: library.Length == 0 ? Library : library);

    private static IReadOnlyList<string> Names(IEnumerable<ICard> cards) => cards.Select(c => c.Name).ToList();

    private static async Task<Card> Cast(TestGame game, Player player, string name, string mana, params object[] targets)
    {
        var card = game.Place(player, name, ZoneType.Hand);
        game.AddMana(player, mana);
        (await game.CastAsync(player, card, targets)).Should().BeTrue($"{name} is cast");
        return card;
    }

    /// <summary>The spell is cast, then copied by Reverberate with the same targets, and both resolve.</summary>
    private static async Task CastAndCopy(TestGame game, string name, string mana, params object[] targets)
    {
        await Cast(game, game.Alice, name, mana, targets);
        var spell = game.Services.Stack.GetAll().Single();
        var reverberate = game.Place(game.Alice, "Reverberate", ZoneType.Hand);
        game.AddMana(game.Alice, "RR");
        // Reverberate's target, then "you may choose new targets for the copy": the same ones.
        game.Script(game.Alice).QueueTargets([spell]);
        foreach (var target in targets) game.Script(game.Alice).QueueTargets([target]);
        (await game.CastAsync(game.Alice, reverberate)).Should().BeTrue("Reverberate copies the spell");
        await game.ResolveAsync();
    }

    private static void Leave(TestGame game, ICard card, ZoneType to = ZoneType.Graveyard)
    {
        using var scope = game.Game.EnterScope();
        game.Services.Zones.MoveCard(card, ZoneType.Battlefield, to);
    }

    // ── Scry (CR 701.22) ────────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Scry, Scenario.Baseline)]
    public async Task Scry_PutsCardsOnTheBottom_BeforeTheNextInstruction_AndTakesMoreThanThereIs()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var top = game.Alice.Zones.Library.GetCards().Take(2).ToList();
        game.Script(game.Alice).QueueScryDecision(new ScryAction.ScryDecision([top[0]], []));

        await Cast(game, game.Alice, "Opt", "U");
        await game.ResolveAsync();

        game.Alice.Zones.Library.GetCards().Last().Should().BeSameAs(top[0], "the card scried away is on the bottom");
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Should().BeSameAs(top[1], "Opt draws after it scries (CR 608.2c)");
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e => e.Action == F.Scry && e.Amount == 1 && e.Player == game.Alice);

        // CR 701.22b, 701.22d — scry 0 is nothing; more than the library holds
        // looks at what is there; an empty library is still a scry.
        using var scope = game.Game.EnterScope();
        seen.Clear();
        var ctx = ResolutionContext.For(game.Alice, game.Script(game.Alice), game.Context(), null);
        await ScryAction.RunAsync(game.Alice, 0, ctx);
        seen.Should().BeEmpty();
        var all = game.Alice.Zones.Library.GetCards().ToList();
        var looked = ScryAction.Peek(game.Alice, 100);
        looked.Should().HaveCount(all.Count);
        game.Script(game.Alice).QueueScryDecision(new ScryAction.ScryDecision([], looked.Reverse().ToList()));
        await ScryAction.RunAsync(game.Alice, 100, ctx);
        game.Alice.Zones.Library.GetCards().Should().Equal(all.AsEnumerable().Reverse(), "the cards kept on top are in the chosen order");
        foreach (var card in all) game.Alice.Zones.Library.RemoveCard(card);
        await ScryAction.RunAsync(game.Alice, 2, ctx);
        seen.Select(e => (e.Amount, e.Objects.Count)).Should().Equal((100, all.Count), (2, 0));
    }

    [Fact]
    [ProvesFamily("line." + F.Scry, Scenario.Copy)]
    public async Task Scry_ACopiedSpellScriesToo()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();

        await CastAndCopy(game, "Opt", "U");

        seen.Select(e => (e.Action, e.Amount)).Should().Equal((F.Scry, 1), (F.Scry, 1));
        game.Alice.Zones.Hand.GetCards().Should().HaveCount(2, "each of the two drew");
    }

    [Fact]
    [ProvesFamily("line." + F.Scry, Scenario.LastKnownInformation)]
    public async Task Scry_AnAbilityWhoseSourceLeftStillScries()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var sentry = await game.EnterAsync(game.Alice, "Rumbling Sentry");

        Leave(game, sentry); // before the trigger resolves
        await game.ResolveAsync();

        seen.Should().ContainSingle().Which.Action.Should().Be(F.Scry);
    }

    // ── Surveil (CR 701.25) ─────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Surveil, Scenario.Baseline)]
    public async Task Surveil_PutsAnyNumberInTheGraveyard_AndTakesMoreThanThereIs()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var surveils = game.Record<SurveilEvent>();
        var top = game.Alice.Zones.Library.GetCards().Take(5).ToList();
        game.Script(game.Alice).QueueSurveilDecision(new SurveilAction.SurveilDecision([top[0], top[2]], [top[4], top[1], top[3]]));

        await Cast(game, game.Alice, "Contingency Plan", "4U");
        await game.ResolveAsync();

        game.Alice.Zones.Graveyard.GetCards().Should().Contain([top[0], top[2]]).And.NotContain([top[1], top[3], top[4]]);
        game.Alice.Zones.Library.GetCards().Take(3).Should().Equal(top[4], top[1], top[3]);
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e => e.Action == F.Surveil && e.Amount == 5);
        surveils.Should().ContainSingle("\"whenever you surveil\" reads this");

        // CR 701.25c, 701.25d.
        using var scope = game.Game.EnterScope();
        seen.Clear();
        surveils.Clear();
        var ctx = ResolutionContext.For(game.Alice, game.Script(game.Alice), game.Context(), null);
        await SurveilAction.RunAsync(game.Alice, 0, ctx);
        seen.Should().BeEmpty();
        surveils.Should().BeEmpty();
        var all = game.Alice.Zones.Library.GetCards().ToList();
        game.Script(game.Alice).QueueSurveilDecision(new SurveilAction.SurveilDecision(all, []));
        await SurveilAction.RunAsync(game.Alice, 100, ctx);
        game.Alice.Zones.Library.GetCards().Should().BeEmpty();
        await SurveilAction.RunAsync(game.Alice, 2, ctx);
        surveils.Select(e => (e.N, e.Cards.Count)).Should().Equal((100, all.Count), (2, 0));
        seen.Select(e => (e.Amount, e.Objects.Count)).Should().Equal((100, all.Count), (2, 0));
    }

    [Fact]
    [ProvesFamily("line." + F.Surveil, Scenario.Replacement)]
    public async Task Surveil_RestInPeaceExilesWhatWouldGoToTheGraveyard()
    {
        using var game = new TestGame(Deck());
        await game.EnterAsync(game.Bob, "Rest in Peace");
        await game.ResolveAsync();
        var top = game.Alice.Zones.Library.GetCards().Take(5).ToList();
        game.Script(game.Alice).QueueSurveilDecision(new SurveilAction.SurveilDecision(top, []));

        await Cast(game, game.Alice, "Contingency Plan", "4U");
        await game.ResolveAsync();

        game.Alice.Zones.Exile.GetCards().Should().Contain(top);
        game.Alice.Zones.Graveyard.GetCards().Should().BeEmpty();
    }

    [Fact]
    [ProvesFamily("line." + F.Surveil, Scenario.Copy)]
    public async Task Surveil_ACopiedSpellSurveilsToo()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();

        await CastAndCopy(game, "Contingency Plan", "4U");

        seen.Select(e => (e.Action, e.Amount)).Should().Equal((F.Surveil, 5), (F.Surveil, 5));
    }

    [Fact]
    [ProvesFamily("line." + F.Surveil, Scenario.LastKnownInformation)]
    public async Task Surveil_AnAbilityWhoseSourceLeftStillSurveils()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var land = await game.EnterAsync(game.Alice, "Hedge Maze");

        Leave(game, land);
        await game.ResolveAsync();

        seen.Should().ContainSingle().Which.Action.Should().Be(F.Surveil);
    }

    // ── Mill (CR 701.17) ────────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Mill, Scenario.Baseline)]
    public async Task Mill_MovesTheTopCards_AndNeverMoreThanThereAre()
    {
        using var game = new TestGame(Deck(), bob: Deck("Mountain", "Island", "Swamp"));
        var seen = game.Record<KeywordActionEvent>();
        var library = game.Bob.Zones.Library.GetCards().ToList();

        await Cast(game, game.Alice, "Tome Scour", "U", game.Bob);
        await game.ResolveAsync();

        game.Bob.Zones.Graveyard.GetCards().Should().Equal(library, "the three there are, top first (CR 701.17b)");
        game.Bob.HasLost.Should().BeFalse("milling an empty library loses nothing");
        game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length);
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e => e.Action == F.Mill && e.Amount == 5 && e.Player == game.Bob);
    }

    [Fact]
    [ProvesFamily("line." + F.Mill, Scenario.Replacement)]
    public async Task Mill_RestInPeaceExilesTheMilledCards()
    {
        using var game = new TestGame(bob: Deck());
        await game.EnterAsync(game.Alice, "Rest in Peace");
        await game.ResolveAsync();

        await Cast(game, game.Alice, "Tome Scour", "U", game.Bob);
        await game.ResolveAsync();

        game.Bob.Zones.Exile.GetCards().Should().HaveCount(5);
        game.Bob.Zones.Graveyard.GetCards().Should().BeEmpty();
    }

    [Fact]
    [ProvesFamily("line." + F.Mill, Scenario.Copy)]
    public async Task Mill_ACopiedSpellMillsToo()
    {
        using var game = new TestGame(bob: Deck());

        await CastAndCopy(game, "Tome Scour", "U", game.Bob);

        game.Bob.Zones.Graveyard.GetCards().Should().HaveCount(10);
    }

    [Fact]
    [ProvesFamily("line." + F.Mill, Scenario.LastKnownInformation)]
    public async Task Mill_AnAbilityWhoseSourceLeftStillMills_AndItsDeathMillsAgain()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var supplier = await game.EnterAsync(game.Alice, "Stitcher's Supplier");

        Leave(game, supplier); // before the enters ability resolves; it also dies
        await game.ResolveAsync();

        seen.Select(e => (e.Action, e.Amount)).Should().Equal((F.Mill, 3), (F.Mill, 3));
        game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length - 6);
    }

    [Fact]
    [ProvesFamily("line." + F.Mill, Scenario.ThreeSeats)]
    public async Task Mill_OnlyTheNamedPlayerOfThreeMills()
    {
        using var game = new TestGame(Deck(), bob: Deck(), carol: Deck());
        var seen = game.Record<KeywordActionEvent>();

        await Cast(game, game.Alice, "Mind Sculpt", "1U", game.Carol);
        await game.ResolveAsync();

        game.Carol.Zones.Graveyard.GetCards().Should().HaveCount(7);
        game.Bob.Zones.Graveyard.GetCards().Should().BeEmpty();
        seen.Should().ContainSingle().Which.Player.Should().BeSameAs(game.Carol);
    }

    // ── Fight (CR 701.14) ───────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Fight, Scenario.Baseline)]
    public async Task Fight_EachDealsDamageEqualToItsPower()
    {
        using var game = new TestGame();
        var seen = game.Record<KeywordActionEvent>();
        var giant = (Creature)game.Place(game.Alice, "Hill Giant");
        var wall = (Creature)game.Place(game.Bob, "Craw Wurm");

        await Cast(game, game.Alice, "Prey Upon", "G", giant, wall);
        await game.ResolveAsync();

        wall.Damage.Should().Be(3);
        giant.Zone.Should().Be(ZoneType.Graveyard, "6 damage on a 3/3");
        seen.Should().ContainSingle().Which.Objects.Should().Equal(giant, wall);
    }

    [Fact]
    [ProvesFamily("line." + F.Fight, Scenario.Replacement)]
    public async Task Fight_FurnaceOfRathDoublesBothDamages()
    {
        using var game = new TestGame();
        await game.EnterAsync(game.Alice, "Furnace of Rath");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var wurm = (Creature)game.Place(game.Bob, "Craw Wurm");

        await Cast(game, game.Alice, "Prey Upon", "G", bears, wurm);
        await game.ResolveAsync();

        wurm.Zone.Should().Be(ZoneType.Graveyard, "the Bears' 2 damage is 4, lethal for toughness 4");
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [ProvesFamily("line." + F.Fight, Scenario.Copy)]
    public async Task Fight_ACopiedSpellFightsToo()
    {
        using var game = new TestGame();
        var seen = game.Record<KeywordActionEvent>();
        var wurm = (Creature)game.Place(game.Alice, "Craw Wurm");
        var theirs = (Creature)game.Place(game.Bob, "Craw Wurm");
        var bears = (Creature)game.Place(game.Bob, "Grizzly Bears");

        await CastAndCopy(game, "Prey Upon", "G", wurm, bears);

        // The copy resolves first and kills the Bears; the original then has
        // an illegal second target and no fight happens (CR 701.14b).
        bears.Zone.Should().Be(ZoneType.Graveyard);
        wurm.Damage.Should().Be(2);
        theirs.Damage.Should().Be(0);
        seen.Should().ContainSingle();
    }

    [Fact]
    [ProvesFamily("line." + F.Fight, Scenario.LastKnownInformation)]
    public async Task Fight_ACreatureThatLeftMeansNeitherDealsDamage()
    {
        using var game = new TestGame();
        var seen = game.Record<KeywordActionEvent>();
        var giant = (Creature)game.Place(game.Alice, "Hill Giant");
        var wurm = (Creature)game.Place(game.Bob, "Craw Wurm");
        await Cast(game, game.Alice, "Prey Upon", "G", giant, wurm);

        Leave(game, wurm, ZoneType.Hand);
        await game.ResolveAsync();

        giant.Damage.Should().Be(0, "CR 701.14b: no fight without both");
        giant.Zone.Should().Be(ZoneType.Battlefield);
        seen.Should().BeEmpty();
    }

    [Fact]
    [ProvesFamily("line." + F.Fight, Scenario.ThreeSeats)]
    public async Task Fight_ACreatureOfEitherOpponentCanBeFought()
    {
        using var game = new TestGame(carol: new());
        var giant = (Creature)game.Place(game.Alice, "Hill Giant");
        var bobs = (Creature)game.Place(game.Bob, "Craw Wurm");
        var carols = (Creature)game.Place(game.Carol, "Grizzly Bears");

        await Cast(game, game.Alice, "Prey Upon", "G", giant, carols);
        await game.ResolveAsync();

        carols.Zone.Should().Be(ZoneType.Graveyard);
        giant.Damage.Should().Be(2);
        bobs.Damage.Should().Be(0);
    }

    // ── Investigate (CR 701.16) ─────────────────────────────────────────

    private static List<Artifact> Clues(Player player) =>
        player.Zones.Battlefield.GetCards().OfType<Artifact>().Where(a => a.Name == "Clue").ToList();

    [Fact]
    [ProvesFamily("line." + F.Investigate, Scenario.Baseline)]
    public async Task Investigate_CreatesOneClueThatDrawsACard()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        await Cast(game, game.Alice, "Thraben Inspector", "W");
        await game.ResolveAsync();

        var clue = Clues(game.Alice).Should().ContainSingle().Which;
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e => e.Action == F.Investigate && e.Objects.Single() == clue);

        game.AddMana(game.Alice, "2");
        (await game.ActivateAsync(game.Alice, clue.Abilities.OfType<Majik.Core.Abilities.IActivatedAbility>().Single())).Should().BeTrue();
        await game.ResolveAsync();
        clue.Zone.Should().NotBe(ZoneType.Battlefield);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle();
    }

    [Fact]
    [ProvesFamily("line." + F.Investigate, Scenario.Replacement)]
    public async Task Investigate_ParallelLivesDoublesTheClue()
    {
        using var game = new TestGame();
        await game.EnterAsync(game.Alice, "Parallel Lives");

        await game.EnterAsync(game.Alice, "Thraben Inspector");
        await game.ResolveAsync();

        Clues(game.Alice).Should().HaveCount(2);
    }

    [Fact]
    [ProvesFamily("line." + F.Investigate, Scenario.Copy)]
    public async Task Investigate_ACopiedSpellInvestigatesToo()
    {
        using var game = new TestGame(Deck());

        await CastAndCopy(game, "Deduce", "1U");

        Clues(game.Alice).Should().HaveCount(2);
    }

    [Fact]
    [ProvesFamily("line." + F.Investigate, Scenario.LastKnownInformation)]
    public async Task Investigate_AnAbilityWhoseSourceLeftStillInvestigates()
    {
        using var game = new TestGame();
        var inspector = await game.EnterAsync(game.Alice, "Thraben Inspector");

        Leave(game, inspector);
        await game.ResolveAsync();

        Clues(game.Alice).Should().ContainSingle();
    }

    [Fact]
    [ProvesFamily("line." + F.Investigate, Scenario.ThreeSeats)]
    public async Task Investigate_TheNamedPlayerOfThreeInvestigates()
    {
        using var game = new TestGame(carol: Deck());
        var bears = game.Place(game.Carol, "Grizzly Bears");

        await Cast(game, game.Alice, "Fateful Absence", "1W", bears);
        await game.ResolveAsync();

        Clues(game.Carol).Should().ContainSingle("\"Its controller investigates\"");
        Clues(game.Alice).Should().BeEmpty();
        Clues(game.Bob).Should().BeEmpty();
    }

    // ── Proliferate (CR 701.34) ─────────────────────────────────────────

    private static Creature WithCounter(TestGame game, Player player, string name, CounterType type)
    {
        var creature = (Creature)game.Place(player, name);
        using var scope = game.Game.EnterScope();
        Majik.Core.Services.CountersService.Add(creature, type, 1);
        return creature;
    }

    private static void ChooseAll(TestGame game, Player player) => game.Script(player).QueueChoice(all => all);

    [Fact]
    [ProvesFamily("line." + F.Proliferate, Scenario.Baseline)]
    [ProvesFamily("line." + F.Proliferate, Scenario.ThreeSeats)]
    public async Task Proliferate_AddsOneOfEachKindToWhatIsChosen_AcrossThreeSeats()
    {
        using var game = new TestGame(Deck(), carol: new());
        var seen = game.Record<KeywordActionEvent>();
        var mine = WithCounter(game, game.Alice, "Grizzly Bears", CounterType.PlusOnePlusOne);
        var theirs = WithCounter(game, game.Carol, "Craw Wurm", CounterType.MinusOneMinusOne);
        var left = WithCounter(game, game.Bob, "Hill Giant", CounterType.PlusOnePlusOne);
        game.Bob.AddCounters(CounterType.Poison, 1);
        // Any number: not Bob's creature.
        game.Script(game.Alice).QueueChoice(offered => offered.Where(o => !ReferenceEquals(o, left)).ToList());

        await Cast(game, game.Alice, "Tezzeret's Gambit", "3U");
        await game.ResolveAsync();

        mine.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        theirs.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(2);
        left.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        game.Bob.AllCounters[CounterType.Poison].Should().Be(2);
        seen.Should().ContainSingle().Which.Action.Should().Be(F.Proliferate);
    }

    [Fact]
    [ProvesFamily("line." + F.Proliferate, Scenario.Replacement)]
    public async Task Proliferate_HardenedScalesAddsOneMore()
    {
        using var game = new TestGame(Deck());
        await game.EnterAsync(game.Alice, "Hardened Scales");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        bears.Counters.Add(CounterType.PlusOnePlusOne, 1);
        ChooseAll(game, game.Alice);

        await Cast(game, game.Alice, "Tezzeret's Gambit", "3U");
        await game.ResolveAsync();

        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(3);
    }

    [Fact]
    [ProvesFamily("line." + F.Proliferate, Scenario.Copy)]
    public async Task Proliferate_ACopiedSpellProliferatesToo()
    {
        using var game = new TestGame(Deck());
        var bears = WithCounter(game, game.Alice, "Grizzly Bears", CounterType.PlusOnePlusOne);
        ChooseAll(game, game.Alice);
        ChooseAll(game, game.Alice);

        await CastAndCopy(game, "Tezzeret's Gambit", "3U");

        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(3);
    }

    [Fact]
    [ProvesFamily("line." + F.Proliferate, Scenario.LastKnownInformation)]
    public async Task Proliferate_APermanentThatLeftIsNoLongerAChoice()
    {
        using var game = new TestGame(Deck());
        var stays = WithCounter(game, game.Alice, "Grizzly Bears", CounterType.PlusOnePlusOne);
        var goes = WithCounter(game, game.Alice, "Hill Giant", CounterType.PlusOnePlusOne);
        IReadOnlyList<object> offered = [];
        game.Script(game.Alice).QueueChoice(all => offered = all);
        await Cast(game, game.Alice, "Tezzeret's Gambit", "3U");

        Leave(game, goes);
        await game.ResolveAsync();

        offered.Should().Equal(stays);
        goes.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "the card in the graveyard is a new object (CR 400.7)");
    }

    // ── Explore (CR 701.44) ─────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Explore, Scenario.Baseline)]
    public async Task Explore_ALandGoesToHand_AnythingElseGivesACounterAndAChoice()
    {
        using var game = new TestGame(Deck("Mountain", "Lightning Bolt"));
        var seen = game.Record<KeywordActionEvent>();
        await game.EnterAsync(game.Alice, "Merfolk Branchwalker");
        await game.ResolveAsync();
        Names(game.Alice.Zones.Hand.GetCards()).Should().Equal("Mountain");

        game.Script(game.Alice).QueueExploreKeepOnTop(false);
        var second = (Creature)await game.EnterAsync(game.Alice, "Merfolk Branchwalker");
        await game.ResolveAsync();

        second.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        Names(game.Alice.Zones.Graveyard.GetCards()).Should().Equal("Lightning Bolt");
        seen.Should().HaveCount(2).And.OnlyContain(e => e.Action == F.Explore);

        // CR 701.44b — an empty library: the counter, and it has explored.
        var third = (Creature)await game.EnterAsync(game.Alice, "Merfolk Branchwalker");
        await game.ResolveAsync();
        third.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        seen.Should().HaveCount(3);
    }

    [Fact]
    [ProvesFamily("line." + F.Explore, Scenario.Replacement)]
    public async Task Explore_HardenedScalesAddsOneMore()
    {
        using var game = new TestGame(Deck("Lightning Bolt"));
        await game.EnterAsync(game.Alice, "Hardened Scales");

        var walker = (Creature)await game.EnterAsync(game.Alice, "Merfolk Branchwalker");
        await game.ResolveAsync();

        walker.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
    }

    [Fact]
    [ProvesFamily("line." + F.Explore, Scenario.LastKnownInformation)]
    public async Task Explore_APermanentThatLeftStillReveals_AndGetsNoCounter()
    {
        using var game = new TestGame(Deck("Mountain", "Lightning Bolt", "Shock"));
        var seen = game.Record<KeywordActionEvent>();
        var gone = (Creature)await game.EnterAsync(game.Alice, "Merfolk Branchwalker");
        Leave(game, gone);
        await game.ResolveAsync();
        Names(game.Alice.Zones.Hand.GetCards()).Should().Equal("Mountain");

        // Blinked: the card back on the battlefield is a new object (CR 400.7).
        // Its old ability gives it nothing; its new one explores for it.
        var blinked = (Creature)await game.EnterAsync(game.Alice, "Merfolk Branchwalker");
        Leave(game, blinked, ZoneType.Exile);
        using (game.Game.EnterScope()) game.Services.Zones.MoveCard(blinked, ZoneType.Exile, ZoneType.Battlefield);
        await game.ResolveAsync();

        gone.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        blinked.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "only the new object's own explore");
        seen.Should().HaveCount(3);
    }

    [Fact]
    [ProvesFamily("line." + F.Explore, Scenario.LastKnownInformation)]
    public async Task Explore_ABlinkedPermanentsEarlierTriggerGivesTheNewObjectNothing()
    {
        using var game = new TestGame(Deck("Lightning Bolt"));
        var seen = game.Record<KeywordActionEvent>();
        var amalia = (Creature)await game.EnterAsync(game.Alice, "Amalia Benavides Aguirre");
        using (game.Game.EnterScope()) Majik.Core.Primitives.Fx.GainLife(game.Alice, 1);

        // Blinked with the "whenever you gain life" trigger still to resolve.
        Leave(game, amalia, ZoneType.Exile);
        using (game.Game.EnterScope()) game.Services.Zones.MoveCard(amalia, ZoneType.Exile, ZoneType.Battlefield);
        await game.ResolveAsync();

        seen.Should().ContainSingle(e => e.Action == F.Explore);
        amalia.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
    }

    // ── Connive (CR 701.50) ─────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Connive, Scenario.Baseline)]
    public async Task Connive_DrawsThenDiscards_AndANonlandDiscardGivesACounter()
    {
        using var game = new TestGame(Deck("Lightning Bolt", "Mountain"));
        var seen = game.Record<KeywordActionEvent>();
        var discards = game.Record<DiscardedEvent>();
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueTargets([bears]);
        game.Script(game.Alice).QueueFromHand(hand => hand.Single());

        await game.EnterAsync(game.Alice, "Mob Lookout");
        await game.ResolveAsync();

        Names(game.Alice.Zones.Graveyard.GetCards()).Should().Equal("Lightning Bolt");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        discards.Should().ContainSingle("a connive's discard is a discard (CR 701.9a)");
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e => e.Action == F.Connive && e.Objects.Single() == bears);

        // A land discarded: no counter.
        game.Script(game.Alice).QueueTargets([bears]);
        game.Script(game.Alice).QueueFromHand(hand => hand.Single());
        await game.EnterAsync(game.Alice, "Mob Lookout");
        await game.ResolveAsync();
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    [Fact]
    [ProvesFamily("line." + F.Connive, Scenario.Replacement)]
    public async Task Connive_RestInPeaceExilesTheDiscard_AndHardenedScalesAddsACounter()
    {
        using var game = new TestGame(Deck("Lightning Bolt"));
        await game.EnterAsync(game.Alice, "Rest in Peace");
        await game.EnterAsync(game.Alice, "Hardened Scales");
        await game.ResolveAsync();
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueTargets([bears]);
        game.Script(game.Alice).QueueFromHand(hand => hand.Single());

        await game.EnterAsync(game.Alice, "Mob Lookout");
        await game.ResolveAsync();

        Names(game.Alice.Zones.Exile.GetCards()).Should().Equal("Lightning Bolt");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
    }

    [Fact]
    [ProvesFamily("line." + F.Connive, Scenario.LastKnownInformation)]
    public async Task Connive_ATargetThatLeftDoesNotConnive()
    {
        using var game = new TestGame(Deck("Lightning Bolt"));
        var seen = game.Record<KeywordActionEvent>();
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueTargets([bears]);
        // Bob answers the trigger, once it is on the stack, with Unsummon.
        var unsummon = game.Place(game.Bob, "Unsummon", ZoneType.Hand);
        game.AddMana(game.Bob, "U");
        game.Script(game.Bob).QueueTargets([bears]);
        game.Script(game.Bob).QueuePriority(new Majik.Core.Players.Agents.PriorityAction.CastSpell(unsummon, []));

        await game.EnterAsync(game.Alice, "Mob Lookout");
        await game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Hand);

        seen.Should().BeEmpty("the ability's only target is illegal (CR 608.2b)");
        game.Alice.Zones.Library.GetCards().Should().ContainSingle();
    }
}
