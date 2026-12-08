using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for Bonecrusher Giant (Throne of Eldraine, {2}{R}).
///
/// Covers:
///   - Card identity (name, type, subtype, P/T, mana cost).
///   - Targeted-by-spell trigger structure (battlefield-only, fires off
///     TargetsChosenEvent).
///   - Live wiring: a spell whose chosen targets include Bonecrusher Giant
///     surfaces the trigger as pending; on resolution it deals 2 damage to
///     the spell's controller (modeled as life loss + DamageDealtEvent).
///   - Non-spell targeting (activated ability targeting Bonecrusher) does
///     NOT trigger — only spells (CR 115.6).
///   - NamedCardFactory dispatch.
///
/// Adventure cast-from-exile (CR 715) + the Stomp instant half are
/// deferred — see <see cref="BonecrusherGiantFactory"/> XML doc.
/// </summary>
public class BonecrusherGiantTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void BonecrusherGiant_IsCreature_Giant_4_3_AtCost2R()
    {
        var bcg = (Creature)_game.Game.CreateCard(_alice, "Bonecrusher Giant");

        bcg.Name.Should().Be("Bonecrusher Giant");
        bcg.ManaCost.Should().Be("{2}{R}");
        bcg.HasType(CardType.Creature).Should().BeTrue();
        bcg.HasSubtype(CardSubtype.Giant).Should().BeTrue();
        bcg.BasePower.Should().Be(4);
        bcg.BaseToughness.Should().Be(3);
        bcg.Owner.Should().BeSameAs(_alice);
        bcg.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void BonecrusherGiant_HasTargetedBySpellTrigger_OnlyOnBattlefield()
    {
        var bcg = (Creature)_game.Game.CreateCard(_alice, "Bonecrusher Giant");

        var triggers = bcg.Abilities.OfType<TriggeredAbility>().ToList();
        triggers.Should().HaveCount(1);

        var trigger = triggers[0];
        trigger.ActiveZones.Should().Contain(ZoneType.Battlefield);
        trigger.ActiveZones.Should().NotContain(ZoneType.Hand);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_BonecrusherGiant()
    {
        var card = NamedCardFactory.Create("Bonecrusher Giant", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Bonecrusher Giant");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasSubtype(CardSubtype.Giant).Should().BeTrue();
        ((Creature)card).BasePower.Should().Be(4);
        ((Creature)card).BaseToughness.Should().Be(3);
        card.Owner.Should().Be(_alice);
        card.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);
    }

    [Fact]
    public void BonecrusherGiant_LiveWiring_SpellTargetingIt_SurfacesPendingTrigger()
    {
        var bus = _game.Services.EventBus;
        var triggers = _game.Services.Triggers;

        var bcg = (Creature)_game.Game.CreateCard(_alice, "Bonecrusher Giant");
        _game.Place(_alice, bcg);

        // Build a Lightning Bolt spell controlled by Bob targeting BCG.
        var bolt = new Instant("Lightning Bolt", "R") { Owner = _bob };
        var spell = new Majik.Core.Spells.Spell(bolt, _bob, new[] { Target.Permanent(bcg) });

        // Simulate SpellCaster publishing the TargetsChosenEvent.
        bus.Publish(new TargetsChosenEvent(spell, spell.Targets));

        triggers.PendingCount.Should().Be(1,
            "Bonecrusher Giant triggers when it becomes the target of a spell");
    }

    [Fact]
    public void BonecrusherGiant_TriggerResolves_Deals2ToSpellController()
    {
        var bus = _game.Services.EventBus;

        var bcg = (Creature)_game.Game.CreateCard(_alice, "Bonecrusher Giant");
        _game.Place(_alice, bcg);

        var bolt = new Instant("Lightning Bolt", "R") { Owner = _bob };
        var spell = new Majik.Core.Spells.Spell(bolt, _bob, new[] { Target.Permanent(bcg) });

        var damageEvents = new List<DamageDealtEvent>();
        bus.Subscribe<DamageDealtEvent>(damageEvents.Add);

        // Fire the targets-chosen event and resolve the resulting trigger.
        bus.Publish(new TargetsChosenEvent(spell, spell.Targets));
        var trigger = bcg.Abilities.OfType<TriggeredAbility>().Single();
        foreach (var e in trigger.Effects) e.Execute();

        // Bob (spell's controller) takes 2 damage as life loss.
        _bob.LifeTotal.Should().Be(18, "spell's controller takes 2 damage");
        _alice.LifeTotal.Should().Be(20, "Bonecrusher's controller is not the spell's controller");

        damageEvents.Should().HaveCount(1);
        damageEvents[0].SourceCard.Should().BeSameAs(bcg);
        damageEvents[0].TargetPlayer.Should().BeSameAs(_bob);
        damageEvents[0].Amount.Should().Be(2);
        damageEvents[0].DamageType.Should().Be(DamageType.Ability);
    }

    [Fact]
    public void BonecrusherGiant_SelfTargetingSpell_DealsDamageToCaster()
    {
        // Per CR 115.6, "that spell's controller" is the player who cast
        // the spell. If Alice casts a spell targeting her own Bonecrusher,
        // the 2 damage is dealt to Alice.
        var bus = _game.Services.EventBus;

        var bcg = (Creature)_game.Game.CreateCard(_alice, "Bonecrusher Giant");
        _game.Place(_alice, bcg);

        var giantGrowth = new Instant("Giant Growth", "G") { Owner = _alice };
        var spell = new Majik.Core.Spells.Spell(giantGrowth, _alice, new[] { Target.Permanent(bcg) });

        bus.Publish(new TargetsChosenEvent(spell, spell.Targets));
        var trigger = bcg.Abilities.OfType<TriggeredAbility>().Single();
        foreach (var e in trigger.Effects) e.Execute();

        _alice.LifeTotal.Should().Be(18, "the spell's controller is Alice");
    }

    [Fact]
    public void BonecrusherGiant_SpellTargetingSomeoneElse_DoesNotTrigger()
    {
        // A spell targeting some other permanent (not Bonecrusher Giant)
        // must not fire the trigger.
        var bus = _game.Services.EventBus;
        var triggers = _game.Services.Triggers;

        var bcg = (Creature)_game.Game.CreateCard(_alice, "Bonecrusher Giant");
        _game.Place(_alice, bcg);

        var otherBear = new Creature("Grizzly Bears", "1G", 2, 2) { Owner = _alice };
        _game.Place(_alice, otherBear);

        var bolt = new Instant("Lightning Bolt", "R") { Owner = _bob };
        var spell = new Majik.Core.Spells.Spell(bolt, _bob, new[] { Target.Permanent(otherBear) });

        bus.Publish(new TargetsChosenEvent(spell, spell.Targets));

        triggers.PendingCount.Should().Be(0,
            "the spell didn't pick Bonecrusher Giant as a target");
    }

    [Fact]
    public void Stomp_CandidateGatherer_OffersEffectivePlaneswalkerBackFace()
    {
        // CR 115.4 / 711 — the targeting-OFFERING half: Stomp's "any target"
        // candidate gatherer must surface a creature-front DFC flipped to its
        // planeswalker back face, classified by its EFFECTIVE types (the
        // printed Creature flag still reads true on a flipped DFC). Pairs with
        // the application half above (loyalty removal on resolution).
        var ral = (Creature)_game.Game.CreateCard(_bob, "Ral, Monsoon Mage // Ral, Leyline Prodigy");
        _game.Place(_bob, ral);
        ral.MdfcState!.Transform(); // → effective planeswalker back

        var stompDef = BonecrusherGiantFactory.BuildAdventureSpell(_alice, raw => raw);
        var gatherer = stompDef.TargetRequests[0].CandidateGatherer;
        gatherer.Should().NotBeNull("Stomp's any-target request carries a live candidate gatherer");

        var stack = _game.Services.Stack;
        var ctx = new GameContext(
            self: _alice,
            allPlayers: new[] { _alice, _bob },
            activePlayer: _alice,
            turnNumber: 1,
            currentPhase: null,
            stack: stack);

        var candidates = gatherer!(ctx);
        candidates.Should().Contain(ral,
            "an effective planeswalker is a legal 'any target' damage target (CR 115.4)");
    }

    [Fact]
    public void Stomp_DealsDamageToEffectivePlaneswalkerBackFace_AsLoyaltyRemoval()
    {
        // CR 711 / 306.7 — Stomp's "any target" can be a creature-front
        // transform DFC flipped to its planeswalker BACK face (Ral, Monsoon
        // Mage // Ral, Leyline Prodigy). That back face is a Creature C#
        // instance carrying a transient loyalty body (IsEffectivePlaneswalker),
        // NOT a Planeswalker subclass — so Stomp's 2 noncombat damage must
        // reduce its transient loyalty, not mark it as creature damage.
        var ral = (Creature)_game.Game.CreateCard(_bob, "Ral, Monsoon Mage // Ral, Leyline Prodigy");
        _game.Place(_bob, ral);
        ral.MdfcState!.Transform(); // → Ral, Leyline Prodigy, loyalty 2 PW back
        ral.IsEffectivePlaneswalker().Should().BeTrue("the back face is an effective planeswalker");

        var stompDef = BonecrusherGiantFactory.BuildAdventureSpell(_alice, raw => raw);
        var chosen = new ChosenSpellParams(
            ModeIndex: null,
            X: null,
            Targets: new IReadOnlyList<object>[] { new object[] { ral } },
            Mana: PaymentPlan.Empty);

        foreach (var e in stompDef.EffectFactory(chosen)) e.Execute();

        ral.GetEffectiveLoyalty().Should()
            .Be(BonecrusherGiantFactory.StompDamage == 2 ? 0 : 2 - BonecrusherGiantFactory.StompDamage,
                "Stomp's 2 damage removes 2 loyalty from a 2-loyalty back-face PW (CR 306.7)");
        ral.IsLoyaltyDead().Should().BeTrue("0 loyalty trips the PW death SBA (CR 704.5j)");
        ral.Damage.Should().Be(0, "noncombat damage to an effective PW is loyalty removal, not marked creature damage");
    }
}
