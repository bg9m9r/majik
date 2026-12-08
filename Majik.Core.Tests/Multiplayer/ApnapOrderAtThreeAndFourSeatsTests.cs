using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Stack;
using Majik.Core.Tests.Formats.Commander;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4780 — APNAP order (CR 101.4) in real games of three and four players,
/// on the turn of the third seat: at two seats, or on the first seat's turn,
/// "the active player and then everyone else" and "in seat order" both look
/// right. Triggers go on the stack in it (CR 603.3b), the players of an "each
/// player" and an "each opponent" choose in it and then act together (CR
/// 101.4), "an opponent" is a decision that carries its candidates (CR 102.2),
/// and the owners of the cards one event moves are asked about their
/// replacement effects in it (CR 616.1, 903.9b).
/// </summary>
public class ApnapOrderAtThreeAndFourSeatsTests
{
    private static TestGame Table(int seats) => seats switch
    {
        3 => new TestGame(carol: new()),
        4 => new TestGame(carol: new(), dave: new()),
        _ => throw new ArgumentOutOfRangeException(nameof(seats)),
    };

    private static string Names(IEnumerable<Player> players) => string.Join(",", players.Select(static p => p.Name));

    /// <summary>What each decision asked through the game's channel was for,
    /// and <paramref name="state"/> of the game as it was answered.</summary>
    private static List<(string Player, int State)> Decisions(TestGame game, DecisionReason reason, Func<int> state)
    {
        var asked = new List<(string, int)>();
        game.Services.Decisions.Decided += e =>
        {
            // Priority and mana are decisions too: only the effect's own.
            if (e.Decision.Context.Reason == reason) asked.Add((e.Decision.For.Name, state()));
        };
        return asked;
    }

    private static string Refusal(TestGame game, Player player) => string.Join("; ", game.Script(player).ActionsReversed);

    private static int CreaturesOnTheBattlefield(TestGame game) =>
        game.Players.Sum(static p => p.Zones.Battlefield.GetCards().Count(static c => c is Creature));

    private static int CardsInHands(TestGame game) => game.Players.Sum(static p => p.Zones.Hand.Count);

    // ── CR 603.3b: triggers ─────────────────────────────────────────────

    [Theory]
    [InlineData(3, "Carol,Alice,Bob", "Bob,Alice,Carol")]
    [InlineData(4, "Carol,Dave,Alice,Bob", "Bob,Alice,Dave,Carol")]
    public async Task EachPlayersTriggerFromOneEvent_GoesOnTheStackInApnapOrder_AndResolvesLastInFirstOut(
        int seats, string apnap, string resolution)
    {
        using var game = Table(seats);
        var carol = game.Players[2];
        foreach (var player in game.Players) game.Place(player, "Soul Warden");
        game.SetTurn(carol);
        var added = game.Record<StackObjectAddedEvent>();
        var resolved = game.Record<StackObjectResolvedEvent>();

        // One event: a creature enters, and every Soul Warden sees it.
        game.Enter(carol, "Grizzly Bears");
        await game.ResolveAsync();

        // CR 603.3b: the active player's first, then each other player's in
        // turn order; so the last player in that order resolves theirs first.
        Names(added.Select(static e => e.StackObject.Controller)).Should().Be(apnap);
        Names(resolved.Select(static e => e.StackObject.Controller)).Should().Be(resolution);
        game.Players.Select(static p => p.LifeTotal).Should().OnlyContain(static life => life == 21);
    }

    [Fact]
    public async Task APlayerWithTwoTriggers_PutsBothOnTheStackTogether_InTheirPlaceInApnapOrder()
    {
        using var game = Table(4);
        var (alice, bob, carol, dave) = (game.Players[0], game.Players[1], game.Players[2], game.Players[3]);
        game.Place(alice, "Soul Warden");
        game.Place(alice, "Soul Warden");
        game.Place(bob, "Soul Warden");
        game.Place(dave, "Soul Warden");
        game.SetTurn(carol);
        var added = game.Record<StackObjectAddedEvent>();

        game.Enter(carol, "Grizzly Bears");
        await game.ResolveAsync();

        // Carol, the active player, has none; Dave is next in turn order.
        Names(added.Select(static e => e.StackObject.Controller)).Should().Be("Dave,Alice,Alice,Bob");
        alice.LifeTotal.Should().Be(22);
    }

    /// <summary>A permanent of <paramref name="controller"/> with "Whenever a
    /// triggered ability of <paramref name="of"/> triggers, …".</summary>
    private static void Watcher(TestGame game, Player controller, Player of)
    {
        var watcher = new Creature("Watcher", "1", 1, 1);
        watcher.AddAbility(new TriggeredAbility(
            watcher,
            controller,
            new AbilityTriggeredCondition((triggered, _) => ReferenceEquals(triggered.Ability.Controller, of)),
            effects: new IEffect[] { new Effect("watch", static () => { }) },
            activeZones: new[] { ZoneType.Battlefield }));
        game.Place(controller, watcher);
    }

    private static string Describe(IStackObject onStack) =>
        $"{onStack.Controller.Name}'s {(onStack is ITriggeredAbility { Source: ICard source } ? source.Name : onStack.GetType().Name)}";

    [Fact]
    public async Task AnAbilityThatTriggersOnAnotherTriggering_GoesOnTheStackInASecondApnapPass_AndResolvesFirst()
    {
        using var game = Table(4);
        var (alice, carol, dave) = (game.Players[0], game.Players[2], game.Players[3]);
        foreach (var player in game.Players) game.Place(player, "Soul Warden");
        // Carol, the active player, and Alice each watch Dave's abilities trigger.
        Watcher(game, carol, of: dave);
        Watcher(game, alice, of: dave);
        game.SetTurn(carol);
        var added = game.Record<StackObjectAddedEvent>();
        var resolved = game.Record<StackObjectResolvedEvent>();

        game.Enter(carol, "Grizzly Bears");
        await game.ResolveAsync();

        // CR 603.3b: first each player in APNAP order puts on the stack the
        // abilities that triggered on something other than an ability
        // triggering; then each player in APNAP order puts on the rest. The
        // active player's watcher is not with her Soul Warden at the bottom.
        added.Select(static e => Describe(e.StackObject)).Should().Equal(
            "Carol's Soul Warden", "Dave's Soul Warden", "Alice's Soul Warden", "Bob's Soul Warden",
            "Carol's Watcher", "Alice's Watcher");
        resolved.Select(static e => Describe(e.StackObject)).Take(2).Should().Equal("Alice's Watcher", "Carol's Watcher");
    }

    [Fact]
    public async Task AnAbilityThatTriggersOnAnotherTriggering_DoesNotTriggerOnItself()
    {
        using var game = Table(3);
        var carol = game.Players[2];
        game.Place(carol, "Soul Warden");
        Watcher(game, carol, of: carol); // "whenever a triggered ability you control triggers"
        game.SetTurn(carol);
        var added = game.Record<StackObjectAddedEvent>();

        game.Enter(carol, "Grizzly Bears");
        await game.ResolveAsync();

        // Once for the Soul Warden; its own triggering is not another's.
        added.Select(static e => Describe(e.StackObject)).Should().Equal("Carol's Soul Warden", "Carol's Watcher");
    }

    // ── CR 101.4: "each player" chooses in APNAP order, then all act ─────

    [Theory]
    [InlineData(3, "Carol,Alice,Bob")]
    [InlineData(4, "Carol,Dave,Alice,Bob")]
    public async Task EachPlayerSacrificesACreature_TheyChooseInApnapOrder_ThenSacrificeTogether(int seats, string apnap)
    {
        using var game = Table(seats);
        var (bob, carol) = (game.Players[1], game.Players[2]);
        var kept = new List<Card>();
        var chosen = new List<Card>();
        foreach (var player in game.Players)
        {
            kept.Add(game.Place(player, "Grizzly Bears"));
            var second = game.Place(player, "Runeclaw Bear");
            chosen.Add(second);
            game.Script(player).QueueFromBattlefield(second);
        }
        game.SetTurn(carol);
        var asked = Decisions(game, DecisionReason.FromBattlefield, () => CreaturesOnTheBattlefield(game));
        var all = CreaturesOnTheBattlefield(game) + 1;

        // "When Plaguecrafter enters, each player sacrifices a creature or
        // planeswalker of their choice." Bob's, on Carol's turn.
        game.Enter(bob, "Plaguecrafter");
        await game.ResolveAsync();

        // CR 101.4: the active player chooses first, then each other player
        // in turn order, whoever controls the effect.
        string.Join(",", asked.Select(static a => a.Player)).Should().Be(apnap);
        // … and nothing is sacrificed until every player has chosen.
        asked.Select(static a => a.State).Should().OnlyContain(count => count == all);
        chosen.Should().OnlyContain(static c => c.Zone == ZoneType.Graveyard);
        kept.Should().OnlyContain(static c => c.Zone == ZoneType.Battlefield);
    }

    // ── CR 101.4: "each opponent" chooses in APNAP order ────────────────

    [Theory]
    [InlineData(3, "Carol,Alice")]
    [InlineData(4, "Carol,Dave,Alice")]
    public async Task EachOpponentSacrificesACreature_TheOpponentsChooseInApnapOrder(int seats, string apnap)
    {
        using var game = Table(seats);
        var (bob, carol) = (game.Players[1], game.Players[2]);
        var chosen = new List<Card>();
        foreach (var player in game.Players)
        {
            game.Place(player, "Grizzly Bears");
            var second = game.Place(player, "Runeclaw Bear");
            if (!ReferenceEquals(player, bob)) chosen.Add(second);
            game.Script(player).QueueChoice(options => options.Where(o => ReferenceEquals(o, second)).ToList());
        }
        game.SetTurn(carol);
        var edict = game.Place(bob, "Sheoldred's Edict", ZoneType.Hand);
        game.AddMana(bob, "1B");
        game.Script(bob).QueueMode(0);
        var all = CreaturesOnTheBattlefield(game);
        var asked = Decisions(game, DecisionReason.Sacrifice, () => CreaturesOnTheBattlefield(game));

        // Bob's instant, on Carol's turn: "Each opponent sacrifices a
        // nontoken creature of their choice."
        (await game.CastAsync(bob, edict)).Should().BeTrue(Refusal(game, bob));
        await game.ResolveAsync();

        string.Join(",", asked.Select(static a => a.Player)).Should().Be(apnap);
        asked.Select(static a => a.State).Should().OnlyContain(count => count == all);
        chosen.Should().OnlyContain(static c => c.Zone == ZoneType.Graveyard);
        bob.Zones.Battlefield.GetCards().Should().HaveCount(2, "Bob is not his own opponent");
    }

    [Theory]
    [InlineData(3, "Carol,Alice")]
    [InlineData(4, "Carol,Dave,Alice")]
    public async Task EachOpponentDiscardsACard_TheOpponentsChooseInApnapOrder_ThenDiscardTogether(int seats, string apnap)
    {
        using var game = Table(seats);
        var (bob, carol) = (game.Players[1], game.Players[2]);
        var chosen = new List<Card>();
        foreach (var player in game.Players)
        {
            game.Place(player, "Island", ZoneType.Hand);
            var second = game.Place(player, "Mountain", ZoneType.Hand);
            if (!ReferenceEquals(player, bob)) chosen.Add(second);
            game.Script(player).QueueFromHand(second);
        }
        game.SetTurn(carol);
        var all = CardsInHands(game);
        var asked = Decisions(game, DecisionReason.FromHand, () => CardsInHands(game));

        // "When Burglar Rat enters, each opponent discards a card."
        game.Enter(bob, "Burglar Rat");
        await game.ResolveAsync();

        string.Join(",", asked.Select(static a => a.Player)).Should().Be(apnap);
        // CR 101.4a: a card chosen from a hidden zone stays there until every
        // player has chosen.
        asked.Select(static a => a.State).Should().OnlyContain(count => count == all);
        chosen.Should().OnlyContain(static c => c.Zone == ZoneType.Graveyard);
        bob.Zones.Hand.Count.Should().Be(2);
    }

    [Fact]
    public async Task EachPlayerDrawsThenDiscards_EachChoosesTheirOwnCard_InApnapOrder()
    {
        using var game = Table(4);
        var (bob, carol) = (game.Players[1], game.Players[2]);
        var chosen = new List<Card>();
        foreach (var player in game.Players)
        {
            game.Place(player, "Island", ZoneType.Library);
            game.Place(player, "Island", ZoneType.Hand);
            var second = game.Place(player, "Mountain", ZoneType.Hand);
            chosen.Add(second);
            game.Script(player).QueueFromHand(second);
        }
        var sanitarium = game.Place(bob, "Geier Reach Sanitarium");
        game.AddMana(bob, "2");
        game.SetTurn(carol);
        var asked = Decisions(game, DecisionReason.FromHand, () => CardsInHands(game));

        // "{2}, {T}: Each player draws a card, then discards a card."
        var loot = sanitarium.Abilities.OfType<IActivatedAbility>().Single(static a => a is not ManaAbility);
        (await game.ActivateAsync(bob, loot)).Should().BeTrue(Refusal(game, bob));
        await game.ResolveAsync();

        string.Join(",", asked.Select(static a => a.Player)).Should().Be("Carol,Dave,Alice,Bob");
        // Four cards each have been drawn into two-card hands; none leaves
        // before the last player has chosen.
        asked.Select(static a => a.State).Should().OnlyContain(static count => count == 12);
        chosen.Should().OnlyContain(static c => c.Zone == ZoneType.Graveyard);
    }

    [Fact]
    public async Task AnyOpponentMay_TheOpponentsAreAskedInApnapOrder_AndNobodyAfterTheOneWhoDoes()
    {
        using var game = Table(4);
        var (alice, bob, carol, dave) = (game.Players[0], game.Players[1], game.Players[2], game.Players[3]);
        game.SetTurn(carol);
        game.Script(carol).QueueYesNo(false);
        game.Script(dave).QueueYesNo(true);
        var asked = Decisions(game, DecisionReason.May, static () => 0);

        // "When Vexing Devil enters, any opponent may have it deal 4 damage to
        // them. If a player does, sacrifice Vexing Devil." Bob's, on Carol's turn.
        var devil = game.Enter(bob, "Vexing Devil");
        await game.ResolveAsync();

        // CR 101.4: Carol, then Dave; Alice, after Dave in turn order, has
        // nothing left to choose.
        asked.Select(static a => a.Player).Should().Equal("Carol", "Dave");
        dave.LifeTotal.Should().Be(16);
        carol.LifeTotal.Should().Be(20);
        alice.LifeTotal.Should().Be(20);
        devil.Zone.Should().Be(ZoneType.Graveyard);
    }

    // ── CR 102.2: "an opponent" is a decision that carries its candidates ─

    [Fact]
    public async Task AnOpponent_IsADecisionForTheController_WithEveryOpponentInApnapOrder()
    {
        using var game = Table(4);
        var (alice, bob, carol, dave) = (game.Players[0], game.Players[1], game.Players[2], game.Players[3]);
        var tasigur = game.Place(alice, "Tasigur, the Golden Fang");
        game.Place(alice, "Island", ZoneType.Library);
        game.Place(alice, "Island", ZoneType.Library);
        game.Place(alice, "Grizzly Bears", ZoneType.Graveyard);
        var bolt = game.Place(alice, "Lightning Bolt", ZoneType.Graveyard);
        game.AddMana(alice, "GGGG");
        game.SetTurn(carol);
        game.Script(alice).QueueChoice(players => players.Where(p => ReferenceEquals(p, dave)).ToList());
        game.Script(dave).QueueChoice(cards => cards.Where(c => ReferenceEquals(c, bolt)).ToList());
        var asked = new List<Decision>();
        game.Services.Decisions.Decided += e => asked.Add(e.Decision);

        // "… return a nonland card of an opponent's choice from your graveyard
        // to your hand." Alice's ability, on Carol's turn.
        await game.ActivateAsync(alice, tasigur.Abilities.OfType<IActivatedAbility>().Single());
        await game.ResolveAsync();

        var whichOpponent = asked.OfType<ChooseOne<Player>>().Should().ContainSingle().Subject;
        whichOpponent.For.Should().BeSameAs(alice, "the controller chooses the opponent");
        whichOpponent.Context.Reason.Should().Be(DecisionReason.Player);
        whichOpponent.Options.Should().Equal(carol, dave, bob);
        bolt.Zone.Should().Be(ZoneType.Hand, "Dave was chosen, and chose it");
    }

    [Fact]
    public async Task AClash_IsChosenAboutInApnapOrder_WhoeverStartedIt()
    {
        using var game = Table(3);
        var (alice, carol) = (game.Players[0], game.Players[2]);
        game.Place(alice, "Island", ZoneType.Library);
        game.Place(carol, "Island", ZoneType.Library);
        game.SetTurn(carol);
        var asked = new List<string>();
        game.Services.Decisions.Decided += e =>
        {
            if (e.Decision.Context.Reason == DecisionReason.Clash) asked.Add(e.Decision.For.Name);
        };

        // Alice clashes with Carol on Carol's turn (CR 701.32, 101.4).
        using (game.Game.EnterScope())
        {
            await ClashAction.ClashAsync(
                alice, carol,
                game.Services.Decisions.Through(alice, game.Script(alice)),
                game.Services.Decisions.Through(carol, game.Script(carol)),
                game.Context(alice));
        }

        asked.Should().Equal("Carol", "Alice");
    }

    // ── CR 121.2c, 704.3: one instruction, every player ─────────────────

    [Theory]
    [InlineData(3, "Carol,Alice,Bob")]
    [InlineData(4, "Carol,Dave,Alice,Bob")]
    public async Task EachPlayerDraws_TheActivePlayerFirst_ThenEachOtherInTurnOrder(int seats, string apnap)
    {
        using var game = Table(seats);
        var (bob, carol) = (game.Players[1], game.Players[2]);
        foreach (var player in game.Players) game.Place(player, "Island", ZoneType.Library);
        var mikokoro = game.Place(bob, "Mikokoro, Center of the Sea");
        game.AddMana(bob, "2");
        game.SetTurn(carol);
        var drawn = game.Record<CardDrawnEvent>();

        // "{2}, {T}: Each player draws a card." Bob's, on Carol's turn.
        var draw = mikokoro.Abilities.OfType<IActivatedAbility>().Single(static a => a is not ManaAbility);
        (await game.ActivateAsync(bob, draw)).Should().BeTrue(Refusal(game, bob));
        await game.ResolveAsync();

        // CR 121.2c: the active player performs their draws first, then each
        // other player in turn order, whoever controls the effect.
        Names(drawn.Select(static e => e.Player)).Should().Be(apnap);
    }

    [Fact]
    public async Task PlayersWhoChooseAtOneCheckOfStateBasedActions_ChooseInApnapOrder()
    {
        using var game = Table(4);
        var carol = game.Players[2];
        var asked = new List<string>();
        foreach (var player in game.Players)
        {
            game.Place(player, "Isamaru, Hound of Konda");
            game.Place(player, "Isamaru, Hound of Konda");
            game.Script(player).QueueChoice(legends =>
            {
                asked.Add(player.Name);
                return legends.Take(1).ToList();
            });
        }
        game.SetTurn(carol);

        // CR 704.5j, 704.3: the legend rule applies to all four players at one
        // check, and each chooses which to keep.
        await game.ResolveAsync();

        asked.Should().Equal("Carol", "Dave", "Alice", "Bob");
        game.Players.Should().OnlyContain(static p => p.Zones.Battlefield.GetCards().Count() == 1);
    }

    // ── CR 616.1, 903.9b: one event, several players' replacement effects ─

    [Fact]
    public async Task OneEventThatMovesEveryPlayersCommander_AsksEachOwnerInApnapOrder()
    {
        using var game = new TestGame(format: GameFormat.Commander,
            alice: new TestSeat(Commanders: ["Azusa, Lost but Seeking"]),
            bob: new TestSeat(Commanders: ["Yisan, the Wanderer Bard"]),
            carol: new TestSeat(Commanders: ["Ezuri, Renegade Leader"]),
            dave: new TestSeat(Commanders: ["Omnath, Locus of Mana"]));
        var (alice, bob, carol, dave) = (game.Players[0], game.Players[1], game.Players[2], game.Players[3]);
        var commanders = game.Players.ToDictionary(p => p, p => game.Enter(p, game.CommandersOf(p)[0]));
        game.SetTurn(carol);
        var asked = new List<string>();
        foreach (var player in game.Players)
        {
            game.SetAgent(player, CommanderReturnToCommandZoneTests.AskedProxy.Around(game.Script(player), player.Name, asked));
        }
        game.Script(carol).QueueYesNo(true);
        game.Script(dave).QueueYesNo(false);
        game.Script(alice).QueueYesNo(true);
        game.Script(bob).QueueYesNo(true);
        var hibernation = game.Place(carol, "Hibernation", ZoneType.Hand);
        game.AddMana(carol, "2U");

        // "Return all green permanents to their owners' hands": one event, and
        // each owner's green commander may go to the command zone instead (CR
        // 903.9b).
        (await game.CastAsync(carol, hibernation)).Should().BeTrue(Refusal(game, carol));
        await game.ResolveAsync();

        // CR 616.1, 101.4: the active player chooses about theirs first, then
        // each other player in turn order.
        asked.Should().Equal("Carol", "Dave", "Alice", "Bob");
        commanders[carol].Zone.Should().Be(ZoneType.Command);
        commanders[dave].Zone.Should().Be(ZoneType.Hand);
        commanders[alice].Zone.Should().Be(ZoneType.Command);
        commanders[bob].Zone.Should().Be(ZoneType.Command);
    }
}
