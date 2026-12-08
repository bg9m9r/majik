using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="BigGameHunterFactory"/> — Creature — Human Rebel
/// Assassin {1}{B}{B} 1/1 with an ETB "destroy target creature with power 4 or
/// greater. It can't be regenerated." trigger.
///
/// Madness {B} (CR 702.35) is intrinsic (MadnessCatalog + Fx.DiscardCard) and
/// is NOT exercised here — the funnel + catalog cover the mechanic.
///
/// Covers:
///   - Card identity (name, cost, type, subtypes, P/T, owner / controller).
///   - ETB destroy-trigger shape (1..1 "power 4 or greater").
///   - Candidate gatherer includes power-4+, excludes power-3-or-less.
///   - Resolve: power-4+ creature → destroyed.
///   - Resolve: power-3 creature picked (illegal) → clean no-op.
///   - Resolve: target left battlefield → clean no-op.
///   - Resolve: no chosen target → clean no-op.
///   - Full cast path: ETB destroy fires on enter and resolves.
/// </summary>
[Trait("Color", "B")]
public class BigGameHunterFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;
    private IEventBus _bus => _game.Services.EventBus;

    private static TriggeredAbility GetEtb(Creature c) =>
        c.Abilities.OfType<TriggeredAbility>().Single(t => t.TargetRequests.Count > 0);

    private Creature CreatureOn(Player p, string name, int power, int toughness, string cost = "{4}{G}")
    {
        var c = new Creature(name, cost, power, toughness);
        c.SetOwner(p);
        c.SetController(p);
        _game.Place(p, c);
        return c;
    }

    // ── Shape ───────────────────────────────────────────────────────────────

    [Fact]
    public void BigGameHunter_IsHumanRebelAssassin_At1BB_OneOne()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Big Game Hunter");

        c.Name.Should().Be("Big Game Hunter");
        c.ManaCost.Should().Be("{1}{B}{B}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Human).Should().BeTrue();
        c.HasSubtype(CardSubtype.Rebel).Should().BeTrue();
        c.HasSubtype(CardSubtype.Assassin).Should().BeTrue();
        c.BasePower.Should().Be(1);
        c.BaseToughness.Should().Be(1);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);

        // Exactly one triggered ability: the ETB destroy.
        c.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);
    }

    [Fact]
    public void BigGameHunter_Etb_HasPower4OrGreaterTargetRequest()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Big Game Hunter");
        var etb = GetEtb(c);

        etb.TargetRequests.Should().ContainSingle();
        var req = etb.TargetRequests[0];
        req.MinTargets.Should().Be(1);
        req.MaxTargets.Should().Be(1);
        req.Description.Should().Contain("power 4 or greater");
        etb.ActiveZones.Should().Contain(ZoneType.Battlefield);
    }

    // ── Candidate gatherer ──────────────────────────────────────────────────

    [Fact]
    public void BigGameHunter_Etb_CandidateGatherer_IncludesPower4Plus_ExcludesSmaller()
    {
        var bigBeast = CreatureOn(_bob, "Craw Wurm", 6, 4);
        var exactly4 = CreatureOn(_bob, "Hill Giant", 4, 3);
        var smallBear = CreatureOn(_bob, "Grizzly Bears", 2, 2, "{1}{G}");
        var three = CreatureOn(_bob, "Trained Armodon", 3, 3, "{1}{G}{G}");

        var bgh = (Creature)_game.Game.CreateCard(_alice, "Big Game Hunter");
        _game.Place(_alice, bgh);

        var etb = GetEtb(bgh);
        var ctx = new GameContext(
            _alice, new[] { _alice, _bob }, _alice, 1,
            StepStateType.PreCombatMain, _game.Services.Stack);
        var candidates = etb.TargetRequests[0].CandidateGatherer!(ctx);

        candidates.Should().Contain(bigBeast);
        candidates.Should().Contain(exactly4);
        candidates.Should().NotContain(smallBear);
        candidates.Should().NotContain(three);
    }

    // ── Resolve paths ───────────────────────────────────────────────────────

    [Fact]
    public void BigGameHunter_Etb_DestroysPower4PlusCreature()
    {
        var beast = CreatureOn(_bob, "Craw Wurm", 6, 4);

        var bgh = (Creature)_game.Game.CreateCard(_alice, "Big Game Hunter");
        _game.Place(_alice, bgh);

        var etb = GetEtb(bgh);
        etb.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { beast } });
        foreach (var e in etb.Effects) e.Execute();

        beast.Zone.Should().Be(ZoneType.Graveyard);
        _bob.Zones.Graveyard.GetCards().Should().Contain(beast);
    }

    [Fact]
    public void BigGameHunter_Etb_Power3Target_NoOp()
    {
        // power < 4 picked (illegal) — verify the resolution guard (CR 608.2b).
        var armodon = CreatureOn(_bob, "Trained Armodon", 3, 3, "{1}{G}{G}");

        var bgh = (Creature)_game.Game.CreateCard(_alice, "Big Game Hunter");
        _game.Place(_alice, bgh);

        var etb = GetEtb(bgh);
        etb.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { armodon } });
        foreach (var e in etb.Effects) e.Execute();

        armodon.Zone.Should().Be(ZoneType.Battlefield);
        _bob.Zones.Graveyard.GetCards().Should().NotContain(armodon);
    }

    [Fact]
    public void BigGameHunter_Etb_TargetLeftBattlefield_NoOp()
    {
        var beast = CreatureOn(_bob, "Craw Wurm", 6, 4);

        var bgh = (Creature)_game.Game.CreateCard(_alice, "Big Game Hunter");
        _game.Place(_alice, bgh);

        var etb = GetEtb(bgh);
        etb.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { beast } });

        // Beast bounces before resolution (CR 608.2b).
        _game.Place(_bob, beast, ZoneType.Hand);

        foreach (var e in etb.Effects) e.Execute();

        beast.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Graveyard.GetCards().Should().NotContain(beast);
    }

    [Fact]
    public void BigGameHunter_Etb_NoChosenTarget_NoOp()
    {
        var bgh = (Creature)_game.Game.CreateCard(_alice, "Big Game Hunter");
        _game.Place(_alice, bgh);

        var etb = GetEtb(bgh);

        Action act = () => { foreach (var e in etb.Effects) e.Execute(); };
        act.Should().NotThrow();
    }

    // ── Full cast path: ETB destroy fires on enter ──────────────────────────

    [Fact]
    public async Task Cast_EtbDestroyTriggerFires_AndResolves()
    {
        var stack = _game.Services.Stack;
        var zones = _game.Services.Zones;
        var flow = new SpellCastFlow(stack, zones, _bus);
        var triggers = _game.Services.Triggers;
        var resolver = _game.Services.Resolver;

        var bgh = (Creature)_game.Game.CreateCard(_alice, "Big Game Hunter");
        _game.Place(_alice, bgh, ZoneType.Hand);

        var beast = CreatureOn(_bob, "Craw Wurm", 6, 4);

        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, stack);

        await flow.CastAsync(
            _alice, bgh,
            SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()),
            agent, ctx,
            alternativeCost: null);

        resolver.ResolveTop(stack);

        bgh.Zone.Should().Be(ZoneType.Battlefield);

        // The ETB destroy trigger fired on the CardMovedEvent into play.
        triggers.PendingCount.Should().Be(1);

        var etb = GetEtb(bgh);
        etb.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { beast } });

        triggers.PutPendingTriggersOnStack(_alice);
        while (!stack.IsEmpty) resolver.ResolveTop(stack);

        beast.Zone.Should().Be(ZoneType.Graveyard);
    }
}
