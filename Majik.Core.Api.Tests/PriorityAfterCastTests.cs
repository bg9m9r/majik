using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 117.3c — the player who casts a spell receives priority afterward, so
/// the non-active player can respond to their own spell before the active
/// player is asked. CR 117.4 / 117.3b — after that the usual order follows:
/// a pass moves priority to the next player, and once the top object
/// resolves the active player receives priority.
/// </summary>
public class PriorityAfterCastTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    [Fact]
    public async Task TheNonActivePlayer_WhoCastsAnInstant_IsAskedNext_AndCanRespondToTheirOwnSpell()
    {
        var deck = Enumerable.Range(0, 20).Select(_ => (ICard)new Land("Wastes")).ToList();
        var facade = GameFacade.Create("Alice", "Bob", deck,
            deck.Select(_ => (ICard)new Land("Wastes")).ToList(), cardRepo: Repo);
        var mountains = new List<Land>();
        var bolts = new List<Instant>();
        for (var i = 0; i < 2; i++)
        {
            var mountain = new Land("Mountain", supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { CardSubtype.Mountain });
            mountain.SetOwner(facade.Bob); mountain.ChangeController(facade.Bob);
            mountain.SetZone(ZoneType.Battlefield);
            OracleManaBinder.BindBasicLandMana(mountain, facade.Bob);
            facade.Bob.Zones.Battlefield.AddCard(mountain);
            mountains.Add(mountain);
            var bolt = new Instant("Lightning Bolt", "{R}");
            bolt.SetOwner(facade.Bob); bolt.SetController(facade.Bob);
            facade.Bob.Zones.Hand.AddCard(bolt); bolt.SetZone(ZoneType.Hand);
            bolts.Add(bolt);
        }

        // Every priority prompt in order once Bob has cast: (Bob?, Bolts on the stack).
        var priority = new List<(bool Bob, int Stack)>();
        var casts = 0;
        using var sub = facade.SubscribePrompts(p =>
        {
            GameCommand? answer = null;
            var isBob = p.PlayerId == facade.Bob.Id;
            var isPriority = p.ExpectedKinds.Contains(nameof(PassPriorityCommand));
            if (isPriority && casts > 0)
                lock (priority) priority.Add((isBob, bolts.Count(b => b.Zone == ZoneType.Stack)));
            if (p.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (isBob && casts < 2 && p.LegalActions?.CastableCardIds.Contains(bolts[casts].InstanceId) == true)
            {
                answer = new CastSpellCommand(bolts[casts].InstanceId, Array.Empty<Guid>(), null, null);
                casts++;
            }
            else if (isBob && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                answer = new ChooseTargetsCommand(new[] { facade.Alice.Id });
            else if (p.ExpectedKinds.Contains(nameof(ChooseManaCommand)))
                answer = new ChooseManaCommand(new List<Guid> { mountains.First(m => !m.IsTapped).InstanceId });
            else if (isPriority) answer = new PassPriorityCommand();
            if (answer != null) _ = facade.SubmitAsync(answer with { PlayerId = p.PlayerId });
        });
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(1));
        await facade.FullGameTask!.WaitAsync(TimeSpan.FromSeconds(30));

        casts.Should().Be(2, "Bob casts both Bolts in Alice's turn");
        facade.Alice.LifeTotal.Should().Be(14, "both Bolts resolved");
        List<(bool Bob, int Stack)> seen;
        lock (priority) seen = priority.ToList();
        seen.Take(5).Should().Equal(new[]
        {
            (true, 1),   // CR 117.3c: Bob cast the first Bolt and is asked next; he casts the second
            (true, 2),   // CR 117.3c: Bob again, after the second Bolt; he passes
            (false, 2),  // CR 117.3d: the pass moves priority to Alice; she passes, the top Bolt resolves
            (false, 1),  // CR 117.3b: after a resolution the active player (Alice) is asked first
            (true, 1),   // her pass moves priority to Bob; both passed, the first Bolt resolves
        });
    }
}
