using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3686 — Tasigur, the Golden Fang ("{2}{G/U}{G/U}: Mill two cards, then
/// return a nonland card of an opponent's choice from your graveyard to your
/// hand.") built from a deck the way a real game builds it, activated by a
/// remote seat through <see cref="GameFacade"/>; the opponent chooses through
/// their own seat.
/// </summary>
public sealed class TasigurInAGameTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static ICard Shell(string name) => DeckCardShellBuilder.Build(Repo.GetByName(name)!);

    [Fact]
    public async Task Activated_MillsTwo_AndTheOpponentPicksTheNonlandCardReturned()
    {
        var aliceDeck = new[] { "Tasigur, the Golden Fang", "Island", "Island", "Island", "Island", "Lightning Bolt", "Memnite", "Forest" }
            .Concat(Enumerable.Repeat("Wastes", 20)).Select(Shell).ToArray();
        var facade = GameFacade.Create("Alice", "Bob", aliceDeck,
            Enumerable.Repeat("Wastes", 20).Select(Shell).ToArray(), cardRepo: Repo);
        var alice = facade.Alice;
        var bob = facade.Bob;
        var tasigur = Move(alice, "Tasigur, the Golden Fang", ZoneType.Battlefield);
        var islands = Enumerable.Range(0, 4).Select(_ => Move(alice, "Island", ZoneType.Battlefield)).ToList();
        var bolt = Move(alice, "Lightning Bolt", ZoneType.Graveyard);
        var memnite = Move(alice, "Memnite", ZoneType.Graveyard);
        var forest = Move(alice, "Forest", ZoneType.Graveyard);
        var prompts = new List<PromptDto>();
        facade.SubscribePrompts(prompts.Add);

        await facade.StartAsync();
        var libraryBefore = alice.Zones.Library.Count;
        var ability = tasigur.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
        await facade.SubmitAsync(new ActivateAbilityCommand(tasigur.InstanceId, ability.Id) { PlayerId = alice.Id });
        // CR 602.2g — pay {2}{G/U}{G/U} (hybrid pips are paid from chosen sources) with the four Islands.
        await facade.SubmitAsync(new ChooseManaCommand(islands.Select(i => i.InstanceId).ToList()) { PlayerId = alice.Id });
        facade.LiveStack.Count.Should().Be(1, "the ability is activated at instant speed with four Islands paying {2}{G/U}{G/U}");

        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = bob.Id });

        var pick = prompts.LastOrDefault(p => p.PlayerId == bob.Id && p.ExpectedKinds.Contains(nameof(ChooseFromRevealedCommand)));
        pick.Should().NotBeNull("the opponent chooses, through their own seat (CR 113.3)");
        var landPick = () => facade.SubmitAsync(new ChooseFromRevealedCommand(forest.InstanceId) { PlayerId = bob.Id });
        await landPick.Should().ThrowAsync<InvalidOperationException>("only a nonland card can be returned: a land pick is refused");
        forest.Zone.Should().Be(ZoneType.Graveyard);
        await facade.SubmitAsync(new ChooseFromRevealedCommand(memnite.InstanceId) { PlayerId = bob.Id });

        alice.Zones.Library.Count.Should().Be(libraryBefore - 2, "two cards were milled (CR 701.13)");
        memnite.Zone.Should().Be(ZoneType.Hand, "Bob chose Memnite");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>Move the deck-built card from wherever setup put it to
    /// <paramref name="to"/>, under its owner's control.</summary>
    private static ICard Move(Majik.Core.Players.Player owner, string name, ZoneType to)
    {
        foreach (var zone in new[] { ZoneType.Hand, ZoneType.Library })
        {
            var z = owner.Zones.GetZone(zone);
            if (z.GetCards().FirstOrDefault(c => c.Name == name) is Card card)
            {
                z.RemoveCard(card);
                owner.Zones.GetZone(to).AddCard(card);
                card.SetZone(to);
                if (card is Permanent p && to == ZoneType.Battlefield)
                {
                    p.ChangeController(owner);
                    if (p is Creature c) c.ClearSummoningSickness();
                }
                return card;
            }
        }
        throw new InvalidOperationException($"{name} is not in {owner.Name}'s hand or library");
    }
}
