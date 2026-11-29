using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Goblin Bombardment ("Sacrifice a creature: This enchantment deals 1 damage
/// to any target.") built from a deck the way a real game builds it, activated
/// by a remote seat through <see cref="GameFacade"/>. Before the fix the
/// ability had no target step: it resolved dealing no damage (found by the
/// full-game gate's no-change detector, issue 3661).
/// </summary>
public sealed class GoblinBombardmentInAGameTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static ICard Shell(string name) => DeckCardShellBuilder.Build(Repo.GetByName(name)!);

    [Fact]
    public async Task Activated_AsksForAnyTarget_SacrificesTheCreature_AndDealsOneDamageToIt()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            new[] { Shell("Goblin Bombardment"), Shell("Memnite") },
            new[] { Shell("Grizzly Bears") },
            cardRepo: Repo);
        var alice = facade.Alice;
        var bob = facade.Bob;
        var bombardment = OntoBattlefield(alice, "Goblin Bombardment");
        var fodder = OntoBattlefield(alice, "Memnite");
        var bears = (Creature)OntoBattlefield(bob, "Grizzly Bears");

        await facade.StartAsync();
        facade.GetState().Phase.Should().Be(StepStateType.PreCombatMain.ToString());
        var prompts = new List<PromptDto>();
        facade.SubscribePrompts(prompts.Add);

        var ability = bombardment.Abilities.OfType<ActivatedAbility>().Single();
        await facade.SubmitAsync(new ActivateAbilityCommand(bombardment.InstanceId, ability.Id) { PlayerId = alice.Id });

        // CR 602.2b / 601.2c — the target is chosen as the ability is activated.
        var targets = prompts.LastOrDefault(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)));
        targets.Should().NotBeNull("\"any target\" must be chosen when the ability is activated");
        await facade.SubmitAsync(new ChooseTargetsCommand(new[] { bears.InstanceId }) { PlayerId = alice.Id });

        // CR 601.2h / 602.2b — the sacrifice is the cost: Memnite is the only other creature.
        alice.Zones.Graveyard.GetCards().Should().Contain(fodder, "the creature is sacrificed as the cost");

        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = bob.Id });

        bears.Damage.Should().Be(1, "the ability deals 1 damage to the chosen target (CR 120.3e)");
    }

    [Fact]
    public async Task Activated_AtAPlayer_DealsOneDamageToThatPlayer()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            new[] { Shell("Goblin Bombardment"), Shell("Memnite") },
            Array.Empty<ICard>(),
            cardRepo: Repo);
        var alice = facade.Alice;
        var bob = facade.Bob;
        var bombardment = OntoBattlefield(alice, "Goblin Bombardment");
        OntoBattlefield(alice, "Memnite");

        await facade.StartAsync();
        var life = bob.LifeTotal;
        var ability = bombardment.Abilities.OfType<ActivatedAbility>().Single();
        await facade.SubmitAsync(new ActivateAbilityCommand(bombardment.InstanceId, ability.Id) { PlayerId = alice.Id });
        await facade.SubmitAsync(new ChooseTargetsCommand(new[] { bob.Id }) { PlayerId = alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = bob.Id });

        bob.LifeTotal.Should().Be(life - 1, "damage dealt to a player causes that much life loss (CR 120.3a)");
    }

    /// <summary>Move the deck-built card from wherever setup put it onto its
    /// owner's battlefield, without summoning sickness.</summary>
    private static Permanent OntoBattlefield(Majik.Core.Players.Player owner, string name)
    {
        foreach (var zone in new[] { ZoneType.Hand, ZoneType.Library })
        {
            var z = owner.Zones.GetZone(zone);
            if (z.GetCards().FirstOrDefault(c => c.Name == name) is Permanent p)
            {
                z.RemoveCard(p);
                owner.Zones.Battlefield.AddCard(p);
                p.SetZone(ZoneType.Battlefield);
                if (p is Creature c) c.ClearSummoningSickness();
                return p;
            }
        }
        throw new InvalidOperationException($"{name} is not in {owner.Name}'s hand or library");
    }
}
