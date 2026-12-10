using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.Core.Payments;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// End-to-end tests for Condemn ({W}).
/// Oracle: "Put target attacking creature on the bottom of its owner's
/// library. Its controller gains life equal to its toughness."
///
/// Coverage:
///   * Card identity + dispatch by name (instant, white, MV 1).
///   * Single 1..1 "target attacking creature" request, no variable X.
///   * The targets are ONLY the game's attacking creatures (a bystander
///     is not a legal target — CR 506.2); none outside combat.
///   * Resolve: a 3/4 attacker → bottom of OWNER's library + +4 life to its
///     controller; library bottom ordering verified.
///   * Toughness-0 target → relocated, zero lifegain (no GainLife throw).
///   * Non-creature / off-battlefield target at resolution → no-op (CR 608.2b).
/// </summary>
[Trait("Color", "W")]
public class CondemnFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    // ---------------------------------------------------------------------
    // Identity / dispatch
    // ---------------------------------------------------------------------

    [Fact]
    public void Create_HasInstantShape_White()
    {
        var condemn = CondemnFactory.Create(_alice);

        condemn.Name.Should().Be("Condemn");
        condemn.HasType(CardType.Instant).Should().BeTrue();
        CardColors.GetColors(condemn).Should().Contain(ManaColor.White);
        condemn.ManaCostValue.TotalValue.Should().Be(1);
        condemn.Owner.Should().BeSameAs(_alice);
        condemn.Controller.Should().BeSameAs(_alice);
    }
    [Fact]
    public void BuildDefinition_HasOneRequiredTarget_NoVariableX()
    {
        var def = CondemnFactory.BuildDefinition(o => o);

        def.TargetRequests.Should().HaveCount(1);
        def.TargetRequests[0].Description.Should().Be("target attacking creature");
        def.TargetRequests[0].MinTargets.Should().Be(1);
        def.TargetRequests[0].MaxTargets.Should().Be(1);
        def.HasVariableX.Should().BeFalse();
        def.Modes.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------
    // Candidates — only attacking creatures
    // ---------------------------------------------------------------------

    [Fact]
    public void Candidates_OnlyAttackingCreatures()
    {
        var attacker = _game.Place(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var bystander = _game.Place(_alice, new Creature("Savannah Lions", "{W}", 2, 1));
        LiveAttack.Declare(_bob, _alice, attacker);

        var def = CondemnFactory.BuildDefinition(o => o);
        var candidates = def.TargetRequests[0].CandidatesIn(_game.Context(_alice));

        candidates.Should().Contain(attacker, "attacking creatures are legal targets");
        candidates.Should().NotContain(bystander,
            "a creature that is not attacking is not a legal target for Condemn (CR 506.2)");
    }

    [Fact]
    public void Candidates_OutsideCombat_AreEmpty()
    {
        _game.Place(_bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        var def = CondemnFactory.BuildDefinition(o => o);

        def.TargetRequests[0].CandidatesIn(_game.Context(_alice)).Should().BeEmpty(
            "no creature is attacking (CR 506.2)");
    }

    [Fact]
    public async Task CastFromTheDeck_AtAnAttacker_PutsItOnTheBottom()
    {
        // #4602 — the card as a game builds it: its targets are the game's
        // attackers, with nothing injected into the factory.
        var condemn = _game.Place(_alice, "Condemn", ZoneType.Hand);
        var attacker = _game.Place(_bob, new Creature("Big Threat", "{2}{G}", 3, 4));
        LiveAttack.Declare(_bob, _alice, attacker);
        _game.AddMana(_alice, "W");

        (await _game.CastAsync(_alice, condemn, attacker)).Should().BeTrue();
        await _game.ResolveAsync();

        attacker.Zone.Should().Be(ZoneType.Library);
        _bob.LifeTotal.Should().Be(24);
    }

    // ---------------------------------------------------------------------
    // Resolve semantics
    // ---------------------------------------------------------------------

    [Fact]
    public async Task TargetingAttacker_BottomsOwnersLibraryAndGainsLifeEqualToToughness()
    {
        // Bob controls a 3/4 attacker. Seed his library with a marker so we
        // can prove the creature lands on the BOTTOM (last) of the library.
        _game.Place(_bob, new Card("Plains", "", new[] { CardType.Land }), ZoneType.Library);

        var attacker = new Creature("Big Threat", "{2}{G}", 3, 4);
        _game.Place(_bob, attacker);

        var startingLife = _bob.LifeTotal;

        await CastAtAttackerAsync(attacker);

        attacker.Zone.Should().Be(ZoneType.Library,
            because: "Condemn puts its target on the bottom of its owner's library");
        _bob.Zones.Library.GetCards().Should().Contain(attacker);
        _bob.Zones.Battlefield.GetCards().Should().NotContain(attacker);
        _bob.Zones.Library.GetCards().Last().Should().BeSameAs(attacker,
            because: "the creature goes on the BOTTOM of the library (after the existing marker)");
        _bob.LifeTotal.Should().Be(startingLife + 4,
            because: "lifegain equals the attacker's toughness (4)");
    }

    [Fact]
    public void TargetingToughnessZeroAttacker_BottomsWithNoLifeChange()
    {
        // A 1/0-ish creature can't normally exist on the battlefield (SBA),
        // but a 0-toughness snapshot must not call GainLife (which throws on
        // negative/zero-floored). Use a 2/0 token-shaped creature placed
        // directly to exercise the zero-lifegain branch.
        var attacker = new Creature("Glass Cannon", "{R}", 2, 0);
        _game.Place(_bob, attacker);

        var startingLife = _bob.LifeTotal;

        // Resolved directly: a state-based action would put it into the
        // graveyard before anyone had priority to cast (CR 704.5f).
        var def = CondemnFactory.BuildDefinition(o => o);
        var chosen = new ChosenSpellParams(
            null, null, new[] { new object[] { attacker } }, PaymentPlan.Empty);
        using (_game.Game.EnterScope())
        {
            foreach (var e in def.EffectFactory(chosen)) e.Execute();
        }

        attacker.Zone.Should().Be(ZoneType.Library);
        _bob.LifeTotal.Should().Be(startingLife,
            because: "toughness was 0 — no life is gained");
    }

    [Fact]
    public void Resolve_NonCreatureTarget_NoOp()
    {
        // CR 608.2b — non-Creature resolved object → no-op (defensive guard).
        var land = new Card("Island", "", new[] { CardType.Land });
        _game.Place(_bob, land);

        var def = CondemnFactory.BuildDefinition(o => o);
        var chosen = new ChosenSpellParams(
            null, null, new[] { new object[] { land } }, PaymentPlan.Empty);

        var act = () => { foreach (var e in def.EffectFactory(chosen)) e.Execute(); };
        act.Should().NotThrow("non-Creature target at resolution is a no-op (CR 608.2b)");
        _bob.Zones.Battlefield.GetCards().Should().Contain(land);
    }

    [Fact]
    public void Resolve_TargetLeftBattlefield_NoOp()
    {
        // CR 608.2b — target already left the battlefield.
        var creature = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        _game.Place(_bob, creature, ZoneType.Graveyard);

        var startingLife = _bob.LifeTotal;

        var def = CondemnFactory.BuildDefinition(o => o);
        var chosen = new ChosenSpellParams(
            null, null, new[] { new object[] { creature } }, PaymentPlan.Empty);

        foreach (var e in def.EffectFactory(chosen)) e.Execute();

        creature.Zone.Should().Be(ZoneType.Graveyard,
            "target was not on the battlefield at resolution — Condemn does nothing");
        _bob.LifeTotal.Should().Be(startingLife);
    }

    // ---------------------------------------------------------------------
    // Helper — declare the attack, cast and resolve in the game.
    // ---------------------------------------------------------------------

    private async Task CastAtAttackerAsync(Creature attacker)
    {
        var condemn = _game.Place(_alice, "Condemn", ZoneType.Hand);
        LiveAttack.Declare(_bob, _alice, attacker);
        _game.AddMana(_alice, "W");

        (await _game.CastAsync(_alice, condemn, attacker)).Should().BeTrue();
        await _game.ResolveAsync();
    }
}
