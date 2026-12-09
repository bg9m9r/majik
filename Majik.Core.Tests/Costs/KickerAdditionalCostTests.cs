using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// Tests for <see cref="KickerAdditionalCost"/> — CR 702.33 additive
/// optional cast cost. Covers its mana in the total cost and what paying
/// that total does, the cast-pipeline
/// integration through <see cref="SpellCastFlow"/> (Burst Lightning
/// is the canonical kicker-bearing factory), the bot-side
/// <see cref="KickerAltCostProbe"/> discovery surface, and the
/// <see cref="Card.WasKicked"/> going with the spell as it leaves the
/// stack, so it doesn't leak to copies / blinks (CR 400.7).
/// </summary>
public class KickerAdditionalCostTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly SpellCastFlow _flow;
    private ZoneService _zones => _game.Services.Zones;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public KickerAdditionalCostTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    // ── Construction ─────────────────────────────────────────────────────────

    [Fact]
    public void Constructor_NullCard_Throws()
    {
        Action act = () => new KickerAdditionalCost(null!, ManaCost.Parse("{4}"));
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_NullCost_Throws()
    {
        var bl = BurstLightningFactory.Create(_alice);
        Action act = () => new KickerAdditionalCost(bl, null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Description_IsKickerLabelWithCost()
    {
        var bl = BurstLightningFactory.Create(_alice);
        var cost = new KickerAdditionalCost(bl, ManaCost.Parse("{4}"));
        cost.Description.Should().StartWith("Kicker");
        cost.Description.Should().Contain("4");
    }

    // ── The kicked total cost (CR 601.2f-h) ──────────────────────────────────

    [Fact]
    public void TheKickedTotal_IsPayable_WithTheManaForIt()
    {
        var bl = BurstLightningFactory.Create(_alice);
        _alice.AddManaToPool(ManaCost.Parse("{4}{R}"));

        var cost = new KickerAdditionalCost(bl, ManaCost.Parse("{4}"));
        TestPayments.CanPayCast(_alice, bl, cost).Should().BeTrue();
    }

    [Fact]
    public void TheKickedTotal_IsNotPayable_ShortOfTheKickerMana()
    {
        var bl = BurstLightningFactory.Create(_alice);
        _alice.AddManaToPool(ManaCost.Parse("{R}"));

        var cost = new KickerAdditionalCost(bl, ManaCost.Parse("{4}"));
        TestPayments.CanPayCast(_alice, bl).Should().BeTrue();
        TestPayments.CanPayCast(_alice, bl, cost).Should().BeFalse();
    }

    [Fact]
    public void PayingTheKickedTotal_SpendsTheKickerMana_AndStampsCardWasKicked()
    {
        var bl = BurstLightningFactory.Create(_alice);
        _alice.AddManaToPool(ManaCost.Parse("{4}{R}"));
        bl.WasKicked.Should().BeFalse();

        var cost = new KickerAdditionalCost(bl, ManaCost.Parse("{4}"));
        TestPayments.PayCast(_alice, bl, cost).Paid.Should().BeTrue();

        bl.WasKicked.Should().BeTrue();
        // Mana pool drained.
        _alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void PayingTheKickedTotal_ShortOfMana_PaysNothing_AndDoesNotStamp()
    {
        var bl = BurstLightningFactory.Create(_alice);
        _alice.AddManaToPool(ManaCost.Parse("{R}"));

        var cost = new KickerAdditionalCost(bl, ManaCost.Parse("{4}"));
        TestPayments.PayCast(_alice, bl, cost).Paid.Should().BeFalse();

        // CR 601.2h — no partial payment, and no stamp.
        bl.WasKicked.Should().BeFalse();
        _alice.ManaPool.Total.Should().Be(1);
    }

    // ── Burst Lightning cast-pipeline integration ────────────────────────────

    [Fact]
    public async Task Cast_WithoutKicker_Deals2DamageToTarget()
    {
        var bobStarting = _bob.LifeTotal;
        var bl = BurstLightningFactory.Create(_alice);
        _game.Place(_alice, bl, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { _bob });
        agent.QueueMana(PaymentAnswer.Proposed);

        var ctx = new GameContext(_alice, new[] { _alice, _bob },
            _alice, 1, StepStateType.PreCombatMain, _stack);

        var spell = await _flow.CastAsync(
            _alice, bl,
            BurstLightningFactory.BuildSpellDefinition(bl, t => t),
            agent, ctx);

        spell.Resolve();

        _bob.LifeTotal.Should().Be(bobStarting - BurstLightningFactory.BaseDamage);
        spell.WasKicked.Should().BeFalse();
        bl.WasKicked.Should().BeFalse();
    }

    [Fact]
    public async Task Cast_WithKicker_Deals4DamageAndPaysKickerMana()
    {
        var bobStarting = _bob.LifeTotal;
        var bl = BurstLightningFactory.Create(_alice);
        _game.Place(_alice, bl, ZoneType.Hand);
        // What a deck build records from the card's text (CR 702.33a).
        bl.SetPrintedCastCosts(ManaCost.Parse("{4}"), evoke: null);

        // {R} and the kicker {4} float, ready to pay the total.
        _alice.AddManaToPool(ManaCost.Parse("{4}{R}"));

        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { _bob });
        agent.QueueMana(PaymentAnswer.Proposed);

        var ctx = new GameContext(_alice, new[] { _alice, _bob },
            _alice, 1, StepStateType.PreCombatMain, _stack);

        var additional = new[] { BurstLightningFactory.BuildAdditionalCost(bl) };

        var spell = await _flow.CastAsync(
            _alice, bl,
            BurstLightningFactory.BuildSpellDefinition(bl, t => t),
            agent, ctx,
            additionalCosts: additional,
            payment: CastPayment.InFlow(PaymentContext.For(_alice)));

        // CR 702.33b — kicker stamps the resolving spell + the cast
        // card prior to resolution so the resolve body branches.
        spell.WasKicked.Should().BeTrue();
        // The total, {4}{R}, was paid.
        _alice.ManaPool.IsEmpty.Should().BeTrue();

        spell.Resolve();

        _bob.LifeTotal.Should().Be(bobStarting - BurstLightningFactory.KickedDamage);
    }

    [Fact]
    public async Task Cast_WithKicker_ClearsCardWasKickedAfterResolve()
    {
        // CR 400.7 — the kicker sentinel on the card must not leak
        // past resolution. A re-cast / blink / token copy of the
        // same card object should see WasKicked == false after the
        // kicked spell finishes resolving.
        var bl = BurstLightningFactory.Create(_alice);
        _game.Place(_alice, bl, ZoneType.Hand);
        bl.SetPrintedCastCosts(ManaCost.Parse("{4}"), evoke: null);
        _alice.AddManaToPool(ManaCost.Parse("{4}{R}"));

        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { _bob });
        agent.QueueMana(PaymentAnswer.Proposed);

        var ctx = new GameContext(_alice, new[] { _alice, _bob },
            _alice, 1, StepStateType.PreCombatMain, _stack);

        var spell = await _flow.CastAsync(
            _alice, bl,
            BurstLightningFactory.BuildSpellDefinition(bl, t => t),
            agent, ctx,
            additionalCosts: new[] { BurstLightningFactory.BuildAdditionalCost(bl) },
            payment: CastPayment.InFlow(PaymentContext.For(_alice)));

        bl.WasKicked.Should().BeTrue("the cost primitive stamps the card during cast announcement");

        await _game.Services.Resolver.ResolveTopAsync(_stack, agentLookup: _ => agent, game: ctx);

        bl.Zone.Should().Be(ZoneType.Graveyard);
        bl.WasKicked.Should().BeFalse("the card in the graveyard is a new object (CR 400.7)");
    }

    // ── Bot probe discovery ──────────────────────────────────────────────────

    [Fact]
    public void Probe_SurfacesBurstLightningKickerCost()
    {
        var bl = BurstLightningFactory.Create(_alice);
        _game.Place(_alice, bl, ZoneType.Hand);

        var probe = new KickerAltCostProbe();
        var cost = probe.KickerCostFor(bl, _alice);

        cost.Should().NotBeNull();
        cost!.Should().Be(ManaCost.Parse("{4}"));
    }

    [Fact]
    public void Probe_ReturnsNullForNonKickerCard()
    {
        var random = new Instant("Lightning Bolt", "{R}");
        random.SetOwner(_alice);
        _game.Place(_alice, random, ZoneType.Hand);

        var probe = new KickerAltCostProbe();
        probe.KickerCostFor(random, _alice).Should().BeNull();
    }

    [Fact]
    public void Probe_DoesNotSurfaceFromGraveyard()
    {
        var bl = BurstLightningFactory.Create(_alice);
        _game.Place(_alice, bl, ZoneType.Graveyard);

        var probe = new KickerAltCostProbe();
        probe.KickerCostFor(bl, _alice).Should().BeNull();
    }

    [Fact]
    public void Probe_DoesNotSurfaceForNonOwner()
    {
        var bl = BurstLightningFactory.Create(_alice);
        _game.Place(_alice, bl, ZoneType.Hand);

        var probe = new KickerAltCostProbe();
        probe.KickerCostFor(bl, _bob).Should().BeNull();
    }

    [Fact]
    public void Probe_BuildsAdditionalCost_ForKickerCard()
    {
        var bl = BurstLightningFactory.Create(_alice);

        var probe = new KickerAltCostProbe();
        var built = probe.BuildAdditionalCost(bl);

        built.Should().NotBeNull();
        built!.Description.Should().Contain("Kicker");
    }

    [Fact]
    public void Probe_AlwaysYieldsZeroAlternativeCostCandidates()
    {
        // Kicker is an additional cost, not an alternative cost —
        // mirrors CascadeAltCostProbe's discovery-only posture.
        var bl = BurstLightningFactory.Create(_alice);
        _game.Place(_alice, bl, ZoneType.Hand);

        var ctx = new GameContext(_alice, new[] { _alice, _bob },
            _alice, 1, StepStateType.PreCombatMain, _stack);

        var probe = new KickerAltCostProbe();
        probe.CandidatesFor(bl, _alice, ctx).Should().BeEmpty();
    }

    [Fact]
    public void DefaultRegistry_RegistersKickerProbe()
    {
        var registry = AlternativeCostProbeRegistry.CreateDefault();
        registry.Probes.OfType<KickerAltCostProbe>().Should().HaveCount(1);
    }
}
