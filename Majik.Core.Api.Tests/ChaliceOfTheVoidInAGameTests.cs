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
/// CR 701.6a / 400.1 — Chalice of the Void counters a spell in a real game:
/// the card is built the production way (the facade binds a deck shell, so
/// the factory runs without a captured stack). The countered spell leaves the
/// stack for its owner's graveyard and is listed in that zone only; it does
/// not also resolve. Issue 3554: the counter fell back to "put it in the
/// graveyard list", left the spell on the stack (it resolved anyway) and
/// left the card listed in the Stack zone.
/// </summary>
public class ChaliceOfTheVoidInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    [Fact]
    public async Task ChaliceAtZero_CountersAManaValueZeroSpell_WhichEndsOnlyInTheGraveyard()
    {
        var real = new[] { "Chalice of the Void", "Mox Opal" };
        var deck = Enumerable.Range(0, 20).Select(_ => (ICard)new Land("Wastes"))
            .Concat(real.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)))
            .ToList();
        var facade = GameFacade.Create("Alice", "Bob", deck,
            deck.Select(_ => (ICard)new Land("Wastes")).ToList(), cardRepo: Repo);
        foreach (var name in real)
        {
            var built = facade.Alice.Zones.Library.GetCards().First(c => c.Name == name);
            facade.Alice.Zones.Library.RemoveCard(built);
            facade.Alice.Zones.Hand.AddCard(built);
            built.SetZone(ZoneType.Hand);
        }
        var chalice = facade.Alice.Zones.Hand.GetCards().First(c => c.Name == "Chalice of the Void");
        var opal = facade.Alice.Zones.Hand.GetCards().First(c => c.Name == "Mox Opal");

        // Alice casts Chalice for X = 0, then Mox Opal (mana value 0) once
        // Chalice is on the battlefield; every other prompt passes.
        ZoneType? opalZoneAfterResolution = null;
        var stackListedOpal = false;
        var castOpal = false;
        using var sub = facade.SubscribePrompts(p =>
        {
            GameCommand? answer = null;
            if (p.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (p.ExpectedKinds.Contains(nameof(ChooseXCommand))) answer = new ChooseXCommand(0);
            else if (p.PlayerId == facade.Alice.Id && p.ExpectedKinds.Contains(nameof(CastSpellCommand))
                     && chalice.Zone == ZoneType.Hand)
                answer = new CastSpellCommand(chalice.InstanceId, Array.Empty<Guid>(), null, null);
            else if (p.PlayerId == facade.Alice.Id && p.ExpectedKinds.Contains(nameof(CastSpellCommand))
                     && chalice.Zone == ZoneType.Battlefield && !castOpal)
            {
                castOpal = true;
                answer = new CastSpellCommand(opal.InstanceId, Array.Empty<Guid>(), null, null);
            }
            else if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
            {
                if (castOpal && opalZoneAfterResolution == null && opal.Zone != ZoneType.Stack)
                {
                    opalZoneAfterResolution = opal.Zone;
                    stackListedOpal = facade.Alice.Zones.Stack.GetCards().Contains(opal);
                }
                answer = new PassPriorityCommand();
            }
            if (answer != null) _ = facade.SubmitAsync(answer with { PlayerId = p.PlayerId });
        });
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, rng: new GameRandom(1));
        await facade.FullGameTask!.WaitAsync(TimeSpan.FromSeconds(30));

        chalice.Zone.Should().Be(ZoneType.Battlefield, "Chalice resolved for X = 0");
        castOpal.Should().BeTrue("Mox Opal was cast with Chalice on the battlefield");
        opalZoneAfterResolution.Should().Be(ZoneType.Graveyard,
            "CR 701.6a — Chalice at zero counters a mana value 0 spell into its owner's graveyard");
        stackListedOpal.Should().BeFalse("CR 400.1 — the countered card is no longer in the Stack zone");
        facade.Alice.Zones.Battlefield.GetCards().Should().NotContain(opal, "a countered spell does not resolve");
        facade.Alice.Zones.Graveyard.GetCards().Should().Contain(opal);
    }
}
