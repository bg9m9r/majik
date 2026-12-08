using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.IndependentReprove;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5008 — three-seat games through <see cref="GameFacade"/> in which a card the
/// opponents have already seen (a commander, a card from a graveyard) is cast
/// face down: nothing they are sent while it is face down carries its id, and
/// their commands name it by the id they were given (CR 708.2, 708.4, 708.9).
/// <para>
/// No face-down cast is offered yet (#4859), so the test turns the card face
/// down in hand and casts it, which is the object such a cast puts on the stack.
/// </para>
/// </summary>
public class FaceDownIdInAGameTests
{
    private const int Alice = 0, Bob = 1;
    private static readonly int[] Opponents = [1, 2];
    private const string Commander = "Isamaru, Hound of Konda";

    /// <summary>What the opponents are sent while one card is face down.</summary>
    private sealed class Watch
    {
        private readonly WireTable _table;
        private int _firstPrompt, _endPrompt;

        public Watch(WireTable table)
        {
            _table = table;
            table.Facade.SubscribeEnvelopes(OnEvent);
        }

        public Permanent? Card { get; private set; }
        public List<string> Sent { get; } = new();

        /// <summary>CR 708.9 — each opponent's payload for the move that took
        /// the card off the battlefield.</summary>
        public List<JsonElement> Departures { get; } = new();

        public void TurnDown(ICard card)
        {
            Card = (Permanent)card;
            Card.MarkFaceDown();
            _firstPrompt = _table.Prompts.Count;
        }

        public void Look()
        {
            if (Card is null || Departures.Count > 0) return;
            foreach (var seat in Opponents) Sent.Add(WithoutCommanderLists(_table.State(seat)));
        }

        public IEnumerable<string> EverythingSent() => Sent.Concat(_table.Prompts
            .Take(_endPrompt).Skip(_firstPrompt)
            .Where(p => Opponents.Contains(_table.SeatOf(p.PlayerId)))
            .Select(WithoutCommanderLists));

        private void OnEvent(EventEnvelope e)
        {
            if (Card is null || Departures.Count > 0) return;
            var leaving = e.Public.Type == nameof(CardMovedEvent)
                && e.Public.Payload.GetProperty("from").GetString() == nameof(ZoneType.Battlefield);
            foreach (var seat in Opponents)
            {
                var payload = (e.PerPlayer?.GetValueOrDefault(_table.Ids[seat]) ?? e.Public).Payload;
                if (leaving) Departures.Add(payload);
                else Sent.Add(payload.GetRawText());
            }
            if (leaving) _endPrompt = _table.Prompts.Count;
        }

        // CR 903.3 — which cards are commanders, and the damage each has dealt,
        // is public: those lists name a commander wherever it is.
        private static string WithoutCommanderLists<T>(T dto)
        {
            var node = JsonSerializer.SerializeToNode(dto, JsonSerializerOptions.Web)!;
            Strip(node);
            return node.ToJsonString();

            static void Strip(JsonNode? at)
            {
                if (at is JsonObject map)
                {
                    map.Remove("commanders");
                    map.Remove("commanderDamage");
                    foreach (var child in map.Select(p => p.Value).ToList()) Strip(child);
                }
                else if (at is JsonArray list)
                {
                    foreach (var child in list) Strip(child);
                }
            }
        }
    }

    private static CastSpellCommand Cast(Guid card) => new(card, Array.Empty<Guid>(), null, null);

    private static bool AlicesMain(WireTable table, GameStateDto state) =>
        table.Facade.ActivePlayerId == table.Ids[Alice]
        && table.Facade.CurrentPhase == StepStateType.PreCombatMain
        && state.Stack.Count == 0;

    private static void NothingNamedTheCard(Watch watch, Guid knownAs)
    {
        var card = watch.Card!.InstanceId;
        knownAs.Should().NotBe(card);
        var sent = watch.EverythingSent().ToList();
        sent.Should().Contain(s => s.Contains(knownAs.ToString()));
        sent.Where(s => s.Contains(card.ToString())).Should().BeEmpty("the card is face down");

        // CR 708.9 — leaving, it is revealed: the same id, and which card it was.
        watch.Departures.Should().HaveCount(Opponents.Length);
        foreach (var departure in watch.Departures)
        {
            departure.GetProperty("cardId").GetGuid().Should().Be(knownAs);
            departure.GetProperty("revealedCardId").GetGuid().Should().Be(card);
        }
    }

    [Fact]
    public async Task ACommanderCastFaceDownFromHand_IsTargetedByTheIdAnOpponentWasGiven()
    {
        using var table = WireTable.Commander(
            new WireSeat(Commander, ZoneType.Hand, Battlefield: ["Plains"]),
            new WireSeat(Commander, Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]),
            new WireSeat(Commander));
        var watch = new Watch(table);
        var commander = table.Facade.Seats[Alice].Zones.Hand.GetCards().Single();
        Guid? knownAs = null;
        table.YesNo = (_, _) => false; // CR 903.9a — it stays in the graveyard
        table.Act = (seat, _) =>
        {
            watch.Look();
            var state = table.State(seat);
            if (seat == Alice && watch.Card is null && AlicesMain(table, state))
            {
                watch.TurnDown(commander);
                return Cast(commander.InstanceId);
            }
            if (seat == Bob && knownAs is null
                && state.Players[Alice].Battlefield.Cards.SingleOrDefault(c => c.IsFaceDown) is { } faceDown)
            {
                knownAs = faceDown.InstanceId;
                table.PreferTargets.Add(faceDown.InstanceId);
                return Cast(state.Players[Bob].Hand.Cards.Single(c => c.Name == "Lightning Bolt").InstanceId);
            }
            return null;
        };

        await table.RunAsync(maxTurns: 1);

        table.Problems.Should().BeEmpty();
        commander.Zone.Should().Be(ZoneType.Graveyard, "the bolt found it by that id");
        NothingNamedTheCard(watch, knownAs!.Value);
    }

    [Fact]
    public async Task ACardReturnedFromAGraveyardAndCastFaceDown_IsBlockedByTheIdAnOpponentWasGiven()
    {
        using var table = WireTable.Commander(
            new WireSeat(Commander, Hand: ["Raise Dead"], Battlefield: ["Swamp", "Forest", "Forest"],
                Graveyard: ["Grizzly Bears"]),
            new WireSeat(Commander, Battlefield: ["Hill Giant"]),
            new WireSeat(Commander));
        var watch = new Watch(table);
        var bears = table.Facade.Seats[Alice].Zones.Graveyard.GetCards().Single();
        table.PreferTargets.Add(bears.InstanceId);
        Guid? knownAs = null;
        table.Act = (seat, _) =>
        {
            watch.Look();
            var state = table.State(seat);
            if (seat != Alice || !AlicesMain(table, state) || watch.Card is not null) return null;
            if (bears.Zone == ZoneType.Graveyard)
                return Cast(state.Players[Alice].Hand.Cards.Single(c => c.Name == "Raise Dead").InstanceId);
            watch.TurnDown(bears);
            return Cast(bears.InstanceId);
        };
        table.Attack = (seat, prompt) => seat == Alice && prompt.EligibleAttackerIds!.Contains(bears.InstanceId)
            ? [new AttackerDeclarationDto(bears.InstanceId, table.Ids[Bob])]
            : null;
        table.Block = (seat, prompt) =>
        {
            if (seat != Bob || prompt.AttackerIds is not { Count: 1 } attackers) return null;
            knownAs = attackers[0];
            return [new BlockerDeclarationDto(prompt.EligibleBlockerIds!.Single(), attackers[0])];
        };

        await table.RunAsync(maxTurns: 4);

        table.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard, "the blocker killed it");
        table.State(Bob).Players[Bob].Life.Should().Be(40, "the block was declared against it");
        NothingNamedTheCard(watch, knownAs!.Value);
    }
}
