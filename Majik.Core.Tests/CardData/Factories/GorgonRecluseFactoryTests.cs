using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="GorgonRecluseFactory"/> — Creature — Gorgon
/// {3}{B}{B} 2/4 whose printed ability is:
///   "Whenever this creature blocks or becomes blocked by a nonblack creature,
///    destroy that creature at end of combat."
/// (Madness {B}{B} is intrinsic via MadnessCatalog + the Fx.DiscardCard funnel;
/// not exercised here.)
///
/// Covers:
///   - Card identity (name, cost, type, subtype, P/T, owner / controller).
///   - The combat trigger fires when Gorgon Recluse blocks a nonblack creature
///     and schedules the end-of-combat destroy of that creature.
///   - The combat trigger fires when Gorgon Recluse becomes blocked by a
///     nonblack creature (Gorgon is the attacker) and schedules the destroy.
///   - A BLACK creature in the pairing does NOT trigger the ability.
///   - The destroy is deferred: nothing happens until the controller's
///     EndOfCombat step begins, then "that creature" is destroyed.
///   - Resolution-time legality re-check (CR 608.2b): a target that already
///     left the battlefield is a clean no-op.
/// </summary>
[Trait("Color", "B")]
public class GorgonRecluseFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly EventBus _bus = new();

    private static TriggeredAbility GetCombatTrigger(Creature c) =>
        c.Abilities.OfType<TriggeredAbility>().Single();

    private static Creature CreatureOn(Player p, string name, string cost, int pow = 2, int tough = 2)
    {
        var c = new Creature(name, cost, pow, tough);
        c.SetOwner(p);
        c.SetController(p);
        p.Zones.Battlefield.AddCard(c);
        c.SetZone(ZoneType.Battlefield);
        return c;
    }

    // ── Shape ───────────────────────────────────────────────────────────────

    [Fact]
    public void GorgonRecluse_IsGorgon_At3BB_TwoFour()
    {
        var c = GorgonRecluseFactory.Create(_alice);

        c.Name.Should().Be("Gorgon Recluse");
        c.ManaCost.Should().Be("{3}{B}{B}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Gorgon).Should().BeTrue();
        c.BasePower.Should().Be(2);
        c.BaseToughness.Should().Be(4);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);

        // Exactly one triggered ability: the blocks/blocked-by combat trigger.
        c.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);
    }

    // ── The delayed destruction (CR 603.7, 511.2) ───────────────────────────

    // Alice's Gorgon Recluse blocks or is blocked by each of Bob's creatures, and its triggers resolve.
    private static async Task<Permanent[]> InCombat(TestGame game, bool blocks, params string[] names)
    {
        var gorgon = (Creature)game.Enter(game.Alice, "Gorgon Recluse");
        var others = names.Select(name => (Creature)game.Place(game.Bob, name)).ToArray();
        foreach (var other in others)
            game.Services.EventBus.Publish(blocks
                ? new CreatureBlocksEvent(gorgon, other) : new CreatureBlocksEvent(other, gorgon));
        await game.ResolveAsync();
        others.Should().OnlyContain(c => c.Zone == ZoneType.Battlefield, "they are destroyed only at end of combat");
        return others;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCreature_IsDestroyedAtEndOfThisCombat_AlsoOnTheOpponentsTurn(bool blocks)
    {
        using var game = new TestGame();
        game.SetTurn(blocks ? game.Bob : game.Alice, StepStateType.DeclareBlockers);
        var others = await InCombat(game, blocks, "Grizzly Bears");

        await game.BeginStepAsync(StepStateType.EndOfCombat);
        await game.ResolveAsync();

        others[0].Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task EachOfTwoBlockers_IsDestroyed()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice, StepStateType.DeclareBlockers);
        var others = await InCombat(game, blocks: false, "Grizzly Bears", "Bear Cub");

        await game.BeginStepAsync(StepStateType.EndOfCombat);
        await game.ResolveAsync();

        others.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard);
    }

    // ── Black creature does NOT trigger ─────────────────────────────────────

    [Fact]
    public void Blocks_BlackCreature_DoesNotTrigger()
    {
        var blackAttacker = CreatureOn(_bob, "Walking Corpse", "{2}{B}");

        var gorgon = GorgonRecluseFactory.Create(_alice, _bus, triggers: null);
        _alice.Zones.Battlefield.AddCard(gorgon);
        gorgon.SetZone(ZoneType.Battlefield);

        var trigger = GetCombatTrigger(gorgon);

        // "a nonblack creature" — a black creature in the pairing never triggers.
        trigger.Condition.Matches(
            new CreatureBlocksEvent(gorgon, blackAttacker), trigger).Should().BeFalse();
    }

    // ── CR 603.7c: the creature that left is another object ──────────────────

    [Fact]
    public async Task ACreatureThatLeftBeforeEndOfCombat_IsLeftAlone()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice, StepStateType.DeclareBlockers);
        var others = await InCombat(game, blocks: false, "Grizzly Bears");
        game.Leave(others[0], ZoneType.Hand);

        await game.BeginStepAsync(StepStateType.EndOfCombat);
        await game.ResolveAsync();

        others[0].Zone.Should().Be(ZoneType.Hand);
    }
}
