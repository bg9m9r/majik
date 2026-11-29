using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Random;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3688 — Ranger-Captain of Eos ("Sacrifice this creature: Your opponents
/// can't cast noncreature spells this turn.") built from a deck the way a real
/// game builds it, in a full game through <see cref="GameFacade"/> with two
/// remote seats. Alice sacrifices it on turn 1; Bob holds Lightning Bolt and
/// an untapped Mountain.
/// </summary>
public sealed class RangerCaptainOfEosInAGameTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    [Fact]
    public async Task Sacrificed_OpponentIsNotOfferedNoncreatureSpells_UntilTheNextTurn()
    {
        List<ICard> Deck(params string[] real) =>
            Enumerable.Range(0, 20).Select(_ => (ICard)new Land("Wastes"))
                .Concat(real.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!))).ToList();
        var facade = GameFacade.Create("Alice", "Bob",
            Deck("Ranger-Captain of Eos"), Deck("Lightning Bolt", "Mountain"), cardRepo: Repo);
        var alice = facade.Alice;
        var bob = facade.Bob;
        var captain = Place(alice, "Ranger-Captain of Eos", ZoneType.Battlefield);
        var bolt = Place(bob, "Lightning Bolt", ZoneType.Hand);
        Place(bob, "Mountain", ZoneType.Battlefield);

        var activated = false;
        var offeredBeforeResolution = false;
        var offeredAfterResolution = new List<bool>();
        var offeredNextTurn = false;
        var problems = new List<string>();
        using var sub = facade.SubscribePrompts(p =>
        {
            try { Answer(p); }
            catch (Exception ex) { lock (problems) problems.Add(ex.Message); }
        });
        void Answer(PromptDto p)
        {
            var kinds = p.ExpectedKinds;
            GameCommand answer;
            if (kinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (kinds.Contains(nameof(PassPriorityCommand)))
            {
                answer = new PassPriorityCommand();
                var offered = p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) == true;
                if (p.PlayerId == alice.Id && !activated && facade.CurrentTurn == 1)
                {
                    activated = true;
                    var sacrifice = captain.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
                    answer = new ActivateAbilityCommand(captain.InstanceId, sacrifice.Id);
                }
                else if (p.PlayerId == bob.Id && facade.CurrentTurn == 1 && activated)
                {
                    if (facade.LiveStack.Count > 0) offeredBeforeResolution |= offered;
                    else offeredAfterResolution.Add(offered);
                }
                else if (p.PlayerId == bob.Id && facade.CurrentTurn == 2) offeredNextTurn |= offered;
            }
            else if (kinds.Contains(nameof(ChoiceCommand)) && p.ChoiceView is { } view && p.ChoiceOptions is { } options)
                answer = new ChoiceCommand(view.Kind, options.Take(Math.Max(view.Min, 1)).Select(o => o.Id).ToList());
            else if (kinds.Contains(nameof(DeclareAttackersCommand))) answer = new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>());
            else if (kinds.Contains(nameof(DeclareBlockersCommand))) answer = new DeclareBlockersCommand(Array.Empty<BlockerDeclarationDto>());
            else { lock (problems) problems.Add("unanswered: " + string.Join("/", kinds)); return; }
            var sent = answer with { PlayerId = p.PlayerId };
            _ = facade.SubmitAsync(sent).ContinueWith(r =>
            {
                lock (problems) problems.Add($"{sent.GetType().Name} rejected: {r.Exception!.InnerException!.Message}");
            }, TaskContinuationOptions.OnlyOnFaulted);
        }

        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 2, rng: new GameRandom(1));
        var game = facade.FullGameTask!;
        var finished = await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(30))) == game;
        problems.Should().BeEmpty();
        finished.Should().BeTrue();
        await game;

        captain.Zone.Should().Be(ZoneType.Graveyard, "it was sacrificed");
        offeredBeforeResolution.Should().BeTrue("until the ability resolves Bob may respond with Lightning Bolt");
        offeredAfterResolution.Should().NotBeEmpty().And.AllSatisfy(o => o.Should().BeFalse(
            "for the rest of the turn Bob can't cast noncreature spells (CR 601.3)"));
        offeredNextTurn.Should().BeTrue("the restriction lasts only for the turn it was applied");
    }

    private static ICard Place(Player owner, string name, ZoneType to)
    {
        var card = (Card)owner.Zones.Library.GetCards().First(c => c.Name == name);
        owner.Zones.Library.RemoveCard(card);
        owner.Zones.GetZone(to).AddCard(card);
        card.SetZone(to);
        if (to == ZoneType.Battlefield)
        {
            card.ChangeController(owner);
            if (card is Creature c) c.ClearSummoningSickness();
        }
        return card;
    }
}
