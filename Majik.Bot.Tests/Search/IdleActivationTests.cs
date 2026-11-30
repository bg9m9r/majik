using FluentAssertions;
using Majik.Bot.Search;
using Majik.Bot.Tests.Helpers;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// #3981 — the bot does not propose an activation whose resolution would
/// change nothing now (<see cref="ActivatedAbility.WouldChangeSomething"/>):
/// the full-game gate's no-change rule, applied before choosing. Before, it
/// tapped Ugin's Labyrinth to return nothing 607 times in one gate and
/// connived 0 with Spymaster's Vault.
/// </summary>
public class IdleActivationTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static Permanent Put(BotTestScenario s, Player p, string name)
    {
        var zones = new Majik.Core.Services.ZoneService(s.Bus);
        var card = DeckCardBuilder.Build(name, p, Repo, new Majik.Core.Effects.ReplacementBus(),
            new Majik.Core.Effects.ContinuousEffectsService(), triggers: null, zones, s.Bus,
            routeThroughNamedFactories: true);
        p.Zones.Library.AddCard(card);
        zones.MoveCardTo(card, Majik.Core.Zones.ZoneType.Battlefield, p);
        return (Permanent)card;
    }

    private static IEnumerable<IActivatedAbility> Activations(GameContext ctx, Player self, ICard source) =>
        LegalActionEnumerator.ForPriority(ctx, self)
            .OfType<PriorityAction.ActivateAbility>()
            .Where(a => ReferenceEquals(a.Ability.Source, source))
            .Select(a => a.Ability);

    [Fact]
    public void UginsLabyrinth_WithNothingExiled_IsNotProposed_AndWithACardExiled_Is()
    {
        var s = new BotTestScenario();
        var labyrinth = Put(s, s.Self, "Ugin's Labyrinth");

        Activations(s.Context, s.Self, labyrinth).Should().BeEmpty("there is no exiled card to return");

        labyrinth.AddImprinted(new Creature("Kozilek, Butcher of Truth", "{10}", 12, 12));
        Activations(s.Context, s.Self, labyrinth).Should().ContainSingle("the exiled card would return to hand");
    }

    [Fact]
    public void SpymastersVault_ConnivesOnlyWhenACreatureDiedThisTurn()
    {
        var s = new BotTestScenario();
        var vault = Put(s, s.Self, "Spymaster's Vault");
        Put(s, s.Self, "Swamp");
        s.AddCreatureToBattlefield(s.Self, "Grizzly Bears", 2, 2);
        var turn = new TurnState();
        var ctx = new GameContext(s.Self, new[] { s.Self, s.Opponent }, s.Self, 1, StepStateType.PreCombatMain, s.Stack,
            landPlayAvailable: false, turnState: turn);

        Activations(ctx, s.Self, vault).Should().BeEmpty("X = 0: conniving 0 changes nothing");

        turn.RecordCreatureDied(s.Opponent);
        Activations(ctx, s.Self, vault).Should().ContainSingle("X = 1");
    }
}
