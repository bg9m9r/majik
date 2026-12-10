using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4970 — CR 701.9a, 101.4: at a table of three, each opponent chooses their own
/// discard, in APNAP order, through their own seat. A real game through
/// <see cref="GameFacade"/> with three remote seats. Bob, the second seat, is the
/// active player: APNAP order (Carol, then Alice) is not seat order.
/// </summary>
public sealed class ThreeSeatDiscardInAGameTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    [Fact]
    public async Task Rule101_4_BanditsTalent_EachOpponentChoosesTheirOwnDiscard_InApnapOrder()
    {
        var facade = GameFacade.Create(new GameSetup(
            [
                Seat("Alice", ["Mountain", "Grizzly Bears", "Forest"]),
                Seat("Bob", ["Bandit's Talent", "Swamp", "Swamp"]),
                Seat("Carol", ["Island", "Island", "Lightning Bolt"]),
            ],
            Repo,
            new GameOptions()));
        var (alice, bob, carol) = (facade.Seats[0], facade.Seats[1], facade.Seats[2]);
        var hands = new Dictionary<Guid, HashSet<Guid>>();
        Place(facade, alice, ["Mountain", "Grizzly Bears", "Forest"], hands);
        Place(facade, bob, ["Bandit's Talent"], hands, ZoneType.Hand);
        Place(facade, bob, ["Swamp", "Swamp"], hands, ZoneType.Battlefield);
        Place(facade, carol, ["Island", "Island", "Lightning Bolt"], hands);

        var asked = new List<string>();
        var answers = new Dictionary<Guid, Queue<string[]>>
        {
            // Alice declines the nonland card, then chooses two cards.
            [alice.Id] = new Queue<string[]>([[], ["Mountain"], ["Forest"]]),
            // Carol discards the nonland card instead of two.
            [carol.Id] = new Queue<string[]>([["Lightning Bolt"]]),
        };
        var tidied = false;
        var cast = false;
        var talent = bob.Zones.Hand.GetCards().Single(c => c.Name == "Bandit's Talent");

        using var sub = facade.SubscribePrompts(p =>
        {
            GameCommand answer;
            if (p.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
            {
                if (!tidied)
                {
                    tidied = true;
                    foreach (var seat in facade.Seats) Tidy(facade, seat, hands[seat.Id]);
                }
                answer = !cast && p.PlayerId == bob.Id && facade.CurrentPhase == StepStateType.PreCombatMain
                    && facade.LiveStack.Count == 0
                    ? Cast()
                    : new PassPriorityCommand();
                GameCommand Cast() { cast = true; return new CastSpellCommand(talent.InstanceId, Array.Empty<Guid>(), null, null); }
            }
            else if (p.ExpectedKinds.Contains(nameof(ChoiceCommand)) && p.Label == "choose from hand")
            {
                var who = facade.Seats.Single(s => s.Id == p.PlayerId).Name;
                lock (asked) asked.Add(who);
                var names = answers[p.PlayerId].Dequeue();
                answer = new ChoiceCommand(p.ChoiceView!.Kind,
                    names.Select(n => p.Candidates!.First(c => c.Name == n).InstanceId).ToList());
            }
            else if (p.ExpectedKinds.Contains(nameof(ChooseManaCommand))) answer = new ChooseManaCommand(Array.Empty<Guid>());
            else if (CleanupDiscardAnswer.For(p) is { } discard) answer = discard;
            else if (p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand))) answer = new ChooseYesNoCommand(true);
            else answer = new PassPriorityCommand();
            _ = facade.SubmitAsync(answer with { PlayerId = p.PlayerId });
        });

        await facade.StartFullGameAsync(firstPlayerSlot: 1, maxTurns: 1, rng: new GameRandom(7)).WaitAsync(HangGuard.Bound);
        await facade.FullGameTask!.WaitAsync(HangGuard.Bound);

        cast.Should().BeTrue();
        bob.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Contain("Bandit's Talent");
        // CR 101.4: Carol (next after the active Bob) chooses first; Alice after her.
        asked.Should().Equal(["Carol", "Alice", "Alice", "Alice"], "Carol answers once, Alice declines and then chooses two cards");
        carol.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Equal(new[] { "Lightning Bolt" });
        carol.Zones.Hand.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Island", "Island"]);
        alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Mountain", "Forest"]);
        alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal(new[] { "Grizzly Bears" });
        bob.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEmpty("the controller discards nothing");
    }

    private static SeatSetup Seat(string name, string[] cards) =>
        new(name,
            Enumerable.Range(0, 20).Select(_ => (ICard)DeckCardShellBuilder.Build(Repo.GetByName("Wastes")!))
                .Concat(cards.Select(c => DeckCardShellBuilder.Build(Repo.GetByName(c)!)))
                .ToList());

    /// <summary>Starts the named cards in <paramref name="zone"/>, taken from the seat's deck.</summary>
    private static void Place(
        GameFacade facade, Player player, string[] names, Dictionary<Guid, HashSet<Guid>> hands, ZoneType zone = ZoneType.Hand)
    {
        foreach (var name in names)
        {
            var card = player.Zones.Library.GetCards().Last(c => c.Name == name);
            player.Zones.Library.RemoveCard(card);
            StartingPosition.Put(facade, player, card, zone);
            if (zone != ZoneType.Hand) continue;
            if (!hands.TryGetValue(player.Id, out var set)) hands[player.Id] = set = [];
            set.Add(card.InstanceId);
        }
    }

    /// <summary>The opening hand is drawn on top of the placed one: the drawn cards go back, so each hand is what the test placed.</summary>
    private static void Tidy(GameFacade facade, Player player, HashSet<Guid> placed)
    {
        foreach (var card in player.Zones.Hand.GetCards().Where(c => !placed.Contains(c.InstanceId)).ToList())
        {
            player.Zones.Hand.RemoveCard(card);
            StartingPosition.Put(facade, player, card, ZoneType.Library);
        }
    }
}
