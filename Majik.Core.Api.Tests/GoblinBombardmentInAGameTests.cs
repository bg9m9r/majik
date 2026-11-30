using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

using Majik.Core.Api.Tests.DeckCardBehaviour;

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
        var bombardment = OntoBattlefield(facade, alice, "Goblin Bombardment");
        var fodder = OntoBattlefield(facade, alice, "Memnite");
        var bears = (Creature)OntoBattlefield(facade, bob, "Grizzly Bears");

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
        var bombardment = OntoBattlefield(facade, alice, "Goblin Bombardment");
        OntoBattlefield(facade, alice, "Memnite");

        await facade.StartAsync();
        var life = bob.LifeTotal;
        var ability = bombardment.Abilities.OfType<ActivatedAbility>().Single();
        await facade.SubmitAsync(new ActivateAbilityCommand(bombardment.InstanceId, ability.Id) { PlayerId = alice.Id });
        await facade.SubmitAsync(new ChooseTargetsCommand(new[] { bob.Id }) { PlayerId = alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = bob.Id });

        bob.LifeTotal.Should().Be(life - 1, "damage dealt to a player causes that much life loss (CR 120.3a)");
    }

    [Fact]
    public async Task Activated_AtAPlaneswalker_RemovesOneLoyalty()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            new[] { Shell("Goblin Bombardment"), Shell("Memnite") },
            new[] { Shell("Teferi, Time Raveler") },
            cardRepo: Repo);
        var alice = facade.Alice;
        var bob = facade.Bob;
        var bombardment = OntoBattlefield(facade, alice, "Goblin Bombardment");
        OntoBattlefield(facade, alice, "Memnite");
        var teferi = (Planeswalker)OntoBattlefield(facade, bob, "Teferi, Time Raveler");
        teferi.AddLoyalty(4 - teferi.Loyalty);

        await facade.StartAsync();
        var ability = bombardment.Abilities.OfType<ActivatedAbility>().Single();
        await facade.SubmitAsync(new ActivateAbilityCommand(bombardment.InstanceId, ability.Id) { PlayerId = alice.Id });
        await facade.SubmitAsync(new ChooseTargetsCommand(new[] { teferi.InstanceId }) { PlayerId = alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = alice.Id });
        await facade.SubmitAsync(new PassPriorityCommand { PlayerId = bob.Id });

        teferi.Loyalty.Should().Be(3, "damage dealt to a planeswalker removes that much loyalty (CR 120.3c, 306.7)");
    }

    [Fact]
    public async Task TargetThatLeavesInResponse_IsDealtNoDamage()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            new[] { Shell("Goblin Bombardment"), Shell("Memnite"), Shell("Ornithopter") },
            Array.Empty<ICard>(),
            cardRepo: Repo);
        var alice = facade.Alice;
        var bob = facade.Bob;
        var bombardment = OntoBattlefield(facade, alice, "Goblin Bombardment");
        var memnite = OntoBattlefield(facade, alice, "Memnite");
        var ornithopter = (Creature)OntoBattlefield(facade, alice, "Ornithopter");
        var prompts = new List<PromptDto>();
        facade.SubscribePrompts(prompts.Add);
        await facade.StartAsync();
        var ability = bombardment.Abilities.OfType<ActivatedAbility>().Single();
        var life = bob.LifeTotal;

        // First activation: sacrifice Memnite, aim at Ornithopter.
        await Activate(facade, prompts, alice.Id, bombardment, ability, sacrifice: memnite.InstanceId, target: ornithopter.InstanceId);
        memnite.Zone.Should().Be(ZoneType.Graveyard);
        // In response: sacrifice Ornithopter, the first activation's target, aim at Bob.
        await Activate(facade, prompts, alice.Id, bombardment, ability, sacrifice: ornithopter.InstanceId, target: bob.Id);
        ornithopter.Zone.Should().Be(ZoneType.Graveyard, "the target leaves the battlefield while the first activation waits");
        facade.LiveStack.Count.Should().Be(2);

        for (var i = 0; i < 2; i++)
        {
            await facade.SubmitAsync(new PassPriorityCommand { PlayerId = alice.Id });
            await facade.SubmitAsync(new PassPriorityCommand { PlayerId = bob.Id });
        }

        facade.LiveStack.Count.Should().Be(0, "both activations have resolved");
        bob.LifeTotal.Should().Be(life - 1, "the second activation dealt its damage");
        ornithopter.Damage.Should().Be(0, "a target that left the battlefield is illegal and is dealt no damage (CR 608.2b)");
    }

    /// <summary>Activate and answer the target and sacrifice prompts.</summary>
    private static async Task Activate(GameFacade facade, List<PromptDto> prompts, Guid seat, ICard source, ActivatedAbility ability, Guid sacrifice, Guid target)
    {
        await facade.SubmitAsync(new ActivateAbilityCommand(source.InstanceId, ability.Id) { PlayerId = seat });
        for (var i = 0; i < 4; i++)
        {
            var p = prompts.Last();
            if (p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                await facade.SubmitAsync(new ChooseTargetsCommand(new[] { target }) { PlayerId = seat });
            else if (p.ExpectedKinds.Contains(nameof(ChoiceCommand)))
                await facade.SubmitAsync(new ChoiceCommand(p.ChoiceView!.Kind, new[] { sacrifice }) { PlayerId = seat });
            else break;
        }
    }


    /// <summary>Move the deck-built card from wherever setup put it onto its
    /// owner's battlefield, without summoning sickness.</summary>
    private static Permanent OntoBattlefield(GameFacade facade, Majik.Core.Players.Player owner, string name)
    {
        foreach (var zone in new[] { ZoneType.Hand, ZoneType.Library })
        {
            var z = owner.Zones.GetZone(zone);
            if (z.GetCards().FirstOrDefault(c => c.Name == name) is Permanent p)
            {
                z.RemoveCard(p);
                StartingPosition.Put(facade, owner, p, ZoneType.Battlefield);
                return p;
            }
        }
        throw new InvalidOperationException($"{name} is not in {owner.Name}'s hand or library");
    }
}
