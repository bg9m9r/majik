using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for <see cref="CatharCommandoFactory"/> — Creature — Human Soldier
/// {1}{W} 3/1 (Innistrad: Midnight Hunt) with Flash and a single activated
/// ability:
///   "Flash
///    {1}, Sacrifice this creature: Destroy target artifact or enchantment."
///
/// Covers:
///   - Card identity (Creature, {1}{W}, 3/1, Human + Soldier subtypes,
///     owner / controller).
///   - <see cref="NamedCardFactory"/> dispatch.
///   - Flash keyword marker.
///   - Ability shape: single <see cref="ActivatedAbility"/> with a {1} mana
///     cost + sacrifice additional cost and one 1..1 target request.
///   - Resolve: target artifact → destroyed; commando sacrificed.
///   - Resolve: target enchantment → destroyed; commando sacrificed.
///   - Resolve: target creature (illegal pick) → no destroy, but commando
///     still sacrificed (cost was paid; CR 608.2b).
///   - Resolve: target left the battlefield → no destroy, commando still
///     sacrificed (CR 608.2b).
/// </summary>
public class CatharCommandoTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void SacSelf_OnProdPath_PublishesPermanentSacrificedEvent()
    {
        // class-(b) sac-bus pay-down: the effects-aware
        // Create(Player, ContinuousEffectsService) overload the source-gen
        // routes on the prod GameFacade build threads effects.EventBus so the
        // {1},Sac ability publishes PermanentSacrificedEvent (CR 701.16a) —
        // the sacrifice fires regardless of target legality.
        var bus = _game.Services.EventBus;

        var captured = new List<global::Majik.Core.Events.PermanentSacrificedEvent>();
        bus.Subscribe<global::Majik.Core.Events.PermanentSacrificedEvent>(captured.Add);

        var built = _game.Game.CreateCard(_alice, "Cathar Commando");
        built.Should().BeOfType<Creature>();
        var cc = (Creature)built;
        _game.Place(_alice, cc);

        var sac = cc.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<AdditionalCost>()
                .Any(c => c.CostType == AdditionalCostType.Sacrifice));
        sac.Resolve();

        captured.Should().ContainSingle()
            .Which.SacrificingPlayer.Should().BeSameAs(_alice);
        _alice.Zones.Graveyard.GetCards().Should().Contain(cc);
    }

    // -----------------------------------------------------------------------
    // Card identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void CatharCommando_IsHumanSoldier_AtOneW_ThreeOne()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Cathar Commando");

        c.Name.Should().Be("Cathar Commando");
        c.ManaCost.Should().Be("{1}{W}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Human).Should().BeTrue();
        c.HasSubtype(CardSubtype.Soldier).Should().BeTrue();
        c.Power.Should().Be(3);
        c.Toughness.Should().Be(1);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_CatharCommando()
    {
        var card = NamedCardFactory.Create("Cathar Commando", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Cathar Commando");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.ManaCost.Should().Be("{1}{W}");
    }

    // -----------------------------------------------------------------------
    // Flash keyword marker (CR 702.8)
    // -----------------------------------------------------------------------

    [Fact]
    public void CatharCommando_HasFlashKeyword()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Cathar Commando");

        c.Abilities.OfType<KeywordAbility>()
            .Should().ContainSingle(k => k.Keyword == "Flash",
                "the printed text leads with Flash (CR 702.8)");
    }

    // -----------------------------------------------------------------------
    // Ability shape
    // -----------------------------------------------------------------------

    [Fact]
    public void CatharCommando_HasSingleSacrificeAbility_WithManaAndOneTarget()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Cathar Commando");

        var abilities = c.Abilities.OfType<ActivatedAbility>().ToList();
        abilities.Should().HaveCount(1);

        var ab = abilities[0];
        ab.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(x => x.CostType == AdditionalCostType.Sacrifice,
                "the printed cost includes 'Sacrifice this creature'");
        // ManaCost.ToString() renders the generic {1} as the bare string "1".
        ab.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(x => x.Cost.Generic == 1
                    && x.Cost.ToString() == "1",
                "the printed cost includes a {1} mana component");

        ab.TargetRequests.Should().ContainSingle();
        ab.TargetRequests[0].MinTargets.Should().Be(1);
        ab.TargetRequests[0].MaxTargets.Should().Be(1);
        ab.TargetRequests[0].Description.Should()
            .Contain("artifact").And.Contain("enchantment");
    }

    // -----------------------------------------------------------------------
    // Resolution
    // -----------------------------------------------------------------------

    [Fact]
    public void Activate_DestroysTargetArtifact_AndSacrificesSelf()
    {
        var trinket = new Artifact("Bob's Trinket", "{2}");
        _game.Place(_bob, trinket);

        var commando = (Creature)_game.Game.CreateCard(_alice, "Cathar Commando");
        _game.Place(_alice, commando);

        var ab = commando.Abilities.OfType<ActivatedAbility>().Single();
        ab.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { trinket } });
        ab.Resolve();

        trinket.Zone.Should().Be(ZoneType.Graveyard);
        _bob.Zones.Graveyard.GetCards().Should().Contain(trinket);
        _bob.Zones.Battlefield.GetCards().Should().NotContain(trinket);

        commando.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(commando);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(commando);
    }

    [Fact]
    public void Activate_DestroysTargetEnchantment_AndSacrificesSelf()
    {
        var aura = new Enchantment("Sticky Web", "{1}{G}");
        _game.Place(_bob, aura);

        var commando = (Creature)_game.Game.CreateCard(_alice, "Cathar Commando");
        _game.Place(_alice, commando);

        var ab = commando.Abilities.OfType<ActivatedAbility>().Single();
        ab.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { aura } });
        ab.Resolve();

        aura.Zone.Should().Be(ZoneType.Graveyard);
        _bob.Zones.Graveyard.GetCards().Should().Contain(aura);
        commando.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(commando);
    }

    [Fact]
    public void Activate_NonArtifactNonEnchantmentTarget_DestroyNoOp_StillSacrifices()
    {
        // Pure creature target — not artifact or enchantment. Resolution-time
        // predicate fails, so the destroy is a no-op (CR 608.2b), but the
        // sacrifice already happened (cost was paid).
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        _game.Place(_bob, bear);

        var commando = (Creature)_game.Game.CreateCard(_alice, "Cathar Commando");
        _game.Place(_alice, commando);

        var ab = commando.Abilities.OfType<ActivatedAbility>().Single();
        ab.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bear } });
        ab.Resolve();

        bear.Zone.Should().Be(ZoneType.Battlefield);
        _bob.Zones.Battlefield.GetCards().Should().Contain(bear);
        _bob.Zones.Graveyard.GetCards().Should().NotContain(bear);

        commando.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(commando);
    }

    [Fact]
    public void Activate_TargetLeftBattlefield_DestroyNoOp_StillSacrifices()
    {
        // Target artifact removed before resolution (CR 608.2b — illegal
        // target → no-op on destroy; sacrifice still happens).
        var trinket = new Artifact("Trinket", "{1}");
        _game.Place(_bob, trinket);

        var commando = (Creature)_game.Game.CreateCard(_alice, "Cathar Commando");
        _game.Place(_alice, commando);

        var ab = commando.Abilities.OfType<ActivatedAbility>().Single();
        ab.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { trinket } });

        // Simulate the artifact leaving the battlefield between activation and
        // resolution (e.g. bounced or sacrificed).
        _game.Services.Zones.MoveCard(trinket, ZoneType.Battlefield, ZoneType.Hand);

        // #4601 — the sacrifice is the activation cost (CR 602.2b), paid on
        // activation; the ability whose only target left does not resolve (CR 608.2b).
        foreach (var c in ab.Costs.OfType<Majik.Core.Costs.AdditionalCost>()) c.Pay(_alice);
        ab.Resolve();

        trinket.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Graveyard.GetCards().Should().NotContain(trinket);

        commando.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(commando);
    }
}
