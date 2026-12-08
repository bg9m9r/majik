using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;
using Majik.TestSupport;

public class TokenFactoryTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private ZoneService _zones => _game.Services.Zones;
    private StateBasedActions _sba => _game.Services.StateBasedActions;
    private Player _alice => _game.Alice;

    /// <summary>Pays {T} and the sacrifice; the mana and any discard are
    /// left out.</summary>
    private static void PayTapAndSacrifice(ActivatedAbility ability, Player you)
    {
        foreach (var cost in ability.Costs.OfType<Majik.Core.Costs.AdditionalCost>()) cost.Pay(you);
    }

    [Fact]
    public void Create_PutsTokenOnBattlefield_FlaggedAsToken()
    {
        var token = TokenFactory.CreateOnBattlefield(
            new TokenFactory.TokenSpec("Spirit", 1, 1, Keywords: new[] { "Flying" }),
            _alice, _zones);

        token.Zone.Should().Be(ZoneType.Battlefield);
        token.IsToken.Should().BeTrue();
        token.Power.Should().Be(1);
        Majik.Core.Combat.CombatAbilities.HasFlying(token).Should().BeTrue();
    }

    [Fact]
    public void Token_MovedToGraveyard_CeasesToExistViaSBA()
    {
        var token = TokenFactory.CreateOnBattlefield(
            new TokenFactory.TokenSpec("Soldier", 1, 1), _alice, _zones);

        // Move to graveyard (simulating death).
        _zones.MoveCardTo(token, ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(token);

        // SBA removes it.
        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { token });

        _alice.Zones.Graveyard.GetCards().Should().NotContain(token);
        _alice.Zones.Exile.GetCards().Should().NotContain(token);
    }

    [Fact]
    public void NonToken_NotAffectedBySBAToken()
    {
        var bear = new Creature("Bear", "1G", 2, 2) { Owner = _alice, Controller = _alice };
        _game.Place(_alice, bear, ZoneType.Graveyard);

        _sba.CheckStateBasedActions(new[] { _alice }, new ICard[] { bear });

        _alice.Zones.Graveyard.GetCards().Should().Contain(bear);
    }

    [Fact]
    public void CreateFood_PutsArtifactTokenOnBattlefield_WithFoodSubtype()
    {
        var food = TokenFactory.CreateFood(_alice, _zones);

        food.Should().NotBeNull();
        food.IsToken.Should().BeTrue();
        food.Subtypes.Should().Contain(CardSubtype.Food);
        food.Zone.Should().Be(ZoneType.Battlefield);
        _alice.Zones.Battlefield.GetCards().Should().Contain(food);
    }

    // ── Clue activated ability ────────────────────────────────────────────────

    [Fact]
    public void CreateClue_HasSacForDrawAbility()
    {
        var alice = _game.Bob;
        var clue = TokenFactory.CreateClue(alice);

        clue.Abilities.OfType<ActivatedAbility>().Should().HaveCount(1);
        var ability = clue.Abilities.OfType<ActivatedAbility>().Single();
        ability.Costs.Should().HaveCount(2);   // {2} mana + sacrifice
        ability.Effects.Should().HaveCount(1);
    }

    [Fact]
    public void CreateClue_DrawAbility_ResolvesDrawsACard()
    {
        var alice = _game.Bob;
        var topCard = new Card("Top Card", "");
        _game.Place(alice, topCard, ZoneType.Library);

        var clue = TokenFactory.CreateClue(alice);
        var ability = clue.Abilities.OfType<ActivatedAbility>().Single();

        // Resolve only — skip cost payment to keep the test pure.
        ability.Resolve();

        alice.Zones.Hand.GetCards().Should().Contain(topCard);
        alice.Zones.Library.GetCards().Should().NotContain(topCard);
    }

    // ── Food activated ability ────────────────────────────────────────────────

    [Fact]
    public void CreateFood_HasTapManaSacForLifeAbility()
    {
        var alice = _game.Bob;
        var food = TokenFactory.CreateFood(alice);

        food.Abilities.OfType<ActivatedAbility>().Should().HaveCount(1);
        var ability = food.Abilities.OfType<ActivatedAbility>().Single();
        ability.Costs.Should().HaveCount(3);   // {2} mana + tap + sacrifice
        ability.Effects.Should().HaveCount(1);
    }

    [Fact]
    public void CreateFood_GainLifeAbility_GainsThreeLifeOnResolution()
    {
        var alice = _game.Bob;
        var food = TokenFactory.CreateFood(alice);

        var ability = food.Abilities.OfType<ActivatedAbility>().Single();
        ability.Resolve();

        alice.LifeTotal.Should().Be(23);
    }

    // ── Blood token (CR 111.10 — Innistrad: Crimson Vow) ─────────────────────

    [Fact]
    public void CreateBlood_PutsColorlessArtifactTokenOnBattlefield_WithBloodSubtype()
    {
        var blood = TokenFactory.CreateBlood(_alice, _zones);

        blood.Should().NotBeNull();
        blood.IsToken.Should().BeTrue();
        blood.Subtypes.Should().Contain(CardSubtype.Blood);
        blood.Zone.Should().Be(ZoneType.Battlefield);
        _alice.Zones.Battlefield.GetCards().Should().Contain(blood);
        // CR 111.10g — a Blood token is colorless.
        Majik.Core.Cards.CardColors.GetColors(blood).Should().BeEmpty();
    }

    [Fact]
    public void CreateBlood_HasManaTapDiscardSacForDrawAbility()
    {
        var alice = _game.Bob;
        var blood = TokenFactory.CreateBlood(alice);

        var abilities = blood.Abilities.OfType<ActivatedAbility>().ToList();
        abilities.Should().HaveCount(1);
        var ability = abilities[0];
        // {1} mana + tap + discard a card + sacrifice this artifact = 4 costs.
        ability.Costs.Should().HaveCount(4);
        ability.Effects.Should().HaveCount(1);
    }

    [Fact]
    public void CreateBlood_DrawAbility_ResolvesDrawsACard_AndSacrificesSelf()
    {
        var alice = _game.Bob;
        var blood = TokenFactory.CreateBlood(alice);

        // Library top.
        var top = new Card("Top", "");
        _game.Place(alice, top, ZoneType.Library);

        var ability = blood.Abilities.OfType<ActivatedAbility>().Single();
        PayTapAndSacrifice(ability, alice);
        ability.Resolve();

        // Draw happened.
        alice.Zones.Hand.GetCards().Should().Contain(top);
        // Self-sacrifice happened (battlefield → graveyard).
        blood.Zone.Should().Be(ZoneType.Graveyard);
        alice.Zones.Battlefield.GetCards().Should().NotContain(blood);
        alice.Zones.Graveyard.GetCards().Should().Contain(blood);
    }

    // ── Map token (CR 111.10 / CR 701.40 — The Lost Caverns of Ixalan) ───────

    [Fact]
    public void CreateMap_PutsColorlessArtifactTokenOnBattlefield_WithMapSubtype()
    {
        var map = TokenFactory.CreateMap(_alice, _zones);

        map.Should().NotBeNull();
        map.IsToken.Should().BeTrue();
        map.HasType(CardType.Artifact).Should().BeTrue();
        map.Subtypes.Should().Contain(CardSubtype.Map);
        map.Zone.Should().Be(ZoneType.Battlefield);
        Majik.Core.Cards.CardColors.GetColors(map).Should().BeEmpty(
            "CR 111.10 — Map tokens are colourless artifacts");
    }

    [Fact]
    public void CreateMap_HasSorcerySpeedExploreAbility_ManaTapSac_OneTarget()
    {
        var map = TokenFactory.CreateMap(_alice);

        var ability = map.Abilities.OfType<ActivatedAbility>().Single();
        ability.Costs.Should().HaveCount(3, "{1} mana + tap + sacrifice");
        ability.IsSorcerySpeed.Should().BeTrue(
            "'Activate only as a sorcery' (CR 117.1a / 307.5)");
        ability.TargetRequests.Should().ContainSingle();
        ability.TargetRequests[0].MinTargets.Should().Be(1);
        ability.TargetRequests[0].MaxTargets.Should().Be(1);
        ability.TargetRequests[0].Description.Should().Contain("creature you control");
    }

    [Fact]
    public void CreateMap_ExploreAbility_TargetExplores_AndMapIsSacrificed()
    {
        var agent = new Majik.Core.Players.Agents.ScriptedAgent();
        agent.QueueExploreKeepOnTop(true);
        Majik.Core.Players.Agents.AgentRegistry.Set(_alice, agent);
        Majik.Core.Services.ZoneServiceRegistry.Set(_alice, _zones);
        Majik.Core.Events.EventBusRegistry.Set(_alice, _bus);
        try
        {
            // Non-land on top → +1/+1 counter on the explorer (CR 701.40c).
            var spell = new Creature("Big", "{G}", 3, 3);
            _game.Place(_alice, spell, ZoneType.Library);

            var target = new Creature("Scout", "{G}", 1, 1) { Owner = _alice, Controller = _alice };
            _zones.MoveCardTo(target, ZoneType.Battlefield, _alice);

            var map = TokenFactory.CreateMap(_alice, _zones);
            var ability = map.Abilities.OfType<ActivatedAbility>().Single();
            ability.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { target } });

            PayTapAndSacrifice(ability, _alice);
            ability.Resolve();

            target.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should()
                .Be(1, "CR 701.40c — the +1/+1 counter lands on the exploring target");
            map.Zone.Should().Be(ZoneType.Graveyard, "Sacrifice this token");
            _alice.Zones.Battlefield.GetCards().Should().NotContain(map);
        }
        finally
        {
            Majik.Core.Players.Agents.AgentRegistry.Clear();
            Majik.Core.Services.ZoneServiceRegistry.Clear();
            Majik.Core.Events.EventBusRegistry.Clear();
        }
    }

    [Fact]
    public void CreateMap_ExploreAbility_LandOnTop_GoesToHand_AndMapSacrificed()
    {
        Majik.Core.Services.ZoneServiceRegistry.Set(_alice, _zones);
        try
        {
            var land = new Land("Forest") { Owner = _alice };
            _game.Place(_alice, land, ZoneType.Library);

            var target = new Creature("Scout", "{G}", 1, 1) { Owner = _alice, Controller = _alice };
            _zones.MoveCardTo(target, ZoneType.Battlefield, _alice);

            var map = TokenFactory.CreateMap(_alice, _zones);
            var ability = map.Abilities.OfType<ActivatedAbility>().Single();
            ability.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { target } });

            PayTapAndSacrifice(ability, _alice);
            ability.Resolve();

            _alice.Zones.Hand.GetCards().Should().Contain(land,
                "CR 701.40b — a revealed land goes to the controller's hand");
            target.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(0);
            map.Zone.Should().Be(ZoneType.Graveyard);
        }
        finally
        {
            Majik.Core.Services.ZoneServiceRegistry.Clear();
        }
    }

    // ── Eldrazi Spawn token (CR 111.10) ──────────────────────────────────────
    // "Sacrifice this token: Add {C}." — the cost is a SACRIFICE, not a tap.

    [Fact]
    public void CreateEldraziSpawn_HasColorlessManaAbility_WithSacrificeCost()
    {
        var spawn = TokenFactory.CreateEldraziSpawn(_alice, _zones);

        spawn.Name.Should().Be("Eldrazi Spawn");
        spawn.Power.Should().Be(0);
        spawn.Toughness.Should().Be(1);
        spawn.Zone.Should().Be(ZoneType.Battlefield);

        var mana = spawn.Abilities.OfType<ManaAbility>().Single();
        mana.ManaGenerated.Generic.Should().Be(1, "the ability adds {C}");
    }

    [Fact]
    public void CreateEldraziSpawn_ManaAbility_SacrificesForC_WithoutTapping()
    {
        var spawn = TokenFactory.CreateEldraziSpawn(_alice, _zones);
        var mana = spawn.Abilities.OfType<ManaAbility>().Single();

        var produced = mana.Activate();

        produced.Generic.Should().Be(1, "the ability adds {C}");
        spawn.Zone.Should().Be(ZoneType.Graveyard,
            "the sacrifice cost moves the token to the graveyard (CR 701.16)");
        spawn.IsTapped.Should().BeFalse(
            "no {T} in the cost — the token sacrifices itself, it does not tap");
        _alice.Zones.Graveyard.GetCards().Should().Contain(spawn);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(spawn);
    }

    [Fact]
    public void CreateEldraziSpawn_ManaAbility_ActivatableWhileTappedAndSummoningSick()
    {
        var spawn = TokenFactory.CreateEldraziSpawn(_alice, _zones);
        spawn.Tap();
        spawn.HasSummoningSickness = true;

        var mana = spawn.Abilities.OfType<ManaAbility>().Single();
        mana.CanActivate().Should().BeTrue(
            "a sacrifice-cost mana ability has no {T} — summoning sickness / tapped state do not gate it");
        mana.Activate().Generic.Should().Be(1);
        spawn.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void CreateEldraziSpawn_ManaAbility_CannotActivateTwice()
    {
        var spawn = TokenFactory.CreateEldraziSpawn(_alice, _zones);
        var mana = spawn.Abilities.OfType<ManaAbility>().Single();

        mana.Activate();
        // Already sacrificed — no longer on the battlefield, so a second
        // activation is illegal (the token is gone).
        mana.CanActivate().Should().BeFalse(
            "the token left the battlefield via its sacrifice — it cannot be sacrificed again");
    }

    // ── Treasure token (CR 111.10) ───────────────────────────────────────────
    // "{T}, Sacrifice this artifact: Add one mana of any color." — taps AND
    // sacrifices; must not be a repeatable free mana rock.

    [Fact]
    public void CreateTreasure_ManaAbility_TapsAndSacrifices()
    {
        var treasure = TokenFactory.CreateTreasure(_alice, _zones);
        var redOption = treasure.Abilities.OfType<ManaAbility>()
            .Single(m => m.ManaGenerated.Red == 1);

        var produced = redOption.Activate();

        produced.Red.Should().Be(1, "the chosen option adds one red");
        // CR 701.16 — Treasure's cost includes 'Sacrifice this artifact', so
        // it is consumed and moves to the graveyard. (Its {T} cost taps it
        // first, but CR 400.7 clears tapped status the instant it leaves the
        // battlefield, so a sacrificed Treasure reports untapped in the
        // graveyard — the load-bearing observable is the zone change.)
        treasure.Zone.Should().Be(ZoneType.Graveyard,
            "Treasure's cost includes 'Sacrifice this artifact' — it is consumed (CR 701.16)");
        _alice.Zones.Graveyard.GetCards().Should().Contain(treasure);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(treasure);
    }

    [Fact]
    public void CreateTreasure_ManaAbility_CannotBeReusedAfterSacrifice()
    {
        var treasure = TokenFactory.CreateTreasure(_alice, _zones);
        var options = treasure.Abilities.OfType<ManaAbility>().ToList();

        options[0].Activate();

        // After the first activation the Treasure is sacrificed — no sibling
        // colour option may be activated again (no infinite mana rock).
        foreach (var opt in options)
        {
            opt.CanActivate().Should().BeFalse(
                "Treasure was sacrificed on its first use — no further activations");
        }
    }

    // ── Sacrifice-cost bus thread (CR 701.16a) ───────────────────────────────
    // Tokens sacrificed to their OWN activated cost must publish a
    // PermanentSacrificedEvent crediting the cost-payer (the token's
    // controller), so aristocrat "whenever you sacrifice …" payoffs (Mayhem
    // Devil etc.) fire on the token-sac-cost activation path. The token-builder
    // seam carries no IEventBus ctor arg, so the builders read the ambient bus
    // the controller already carries (EventBusRegistry.Get) and thread it into
    // the bus-aware AdditionalCost.Sacrifice / Fx-style publish.

    private List<PermanentSacrificedEvent> SubscribeSacEvents()
    {
        var seen = new List<PermanentSacrificedEvent>();
        _bus.Subscribe<PermanentSacrificedEvent>(seen.Add);
        Majik.Core.Events.EventBusRegistry.Set(_alice, _bus);
        return seen;
    }

    [Fact]
    public void CreateTreasure_SacrificeCost_PublishesPermanentSacrificedEvent()
    {
        var seen = SubscribeSacEvents();
        try
        {
            var treasure = TokenFactory.CreateTreasure(_alice, _zones);
            var redOption = treasure.Abilities.OfType<ManaAbility>()
                .Single(m => m.ManaGenerated.Red == 1);

            redOption.Activate();

            seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
                ev => ev.SacrificedCard == treasure
                    && ev.SacrificingPlayer == _alice
                    && ev.WasToken);
        }
        finally { Majik.Core.Events.EventBusRegistry.Clear(); }
    }

    [Fact]
    public void CreateEldraziSpawn_SacrificeCost_PublishesPermanentSacrificedEvent()
    {
        var seen = SubscribeSacEvents();
        try
        {
            var spawn = TokenFactory.CreateEldraziSpawn(_alice, _zones);
            var mana = spawn.Abilities.OfType<ManaAbility>().Single();

            mana.Activate();

            seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
                ev => ev.SacrificedCard == spawn
                    && ev.SacrificingPlayer == _alice
                    && ev.WasToken);
        }
        finally { Majik.Core.Events.EventBusRegistry.Clear(); }
    }

    [Fact]
    public void CreateClue_SacrificeCost_PublishesPermanentSacrificedEvent()
    {
        var seen = SubscribeSacEvents();
        try
        {
            var clue = TokenFactory.CreateClue(_alice, _zones);
            var sac = clue.Abilities.OfType<ActivatedAbility>().Single()
                .Costs.OfType<AdditionalCost>()
                .Single(c => c.CostType == AdditionalCostType.Sacrifice);

            sac.Pay(_alice);

            clue.Zone.Should().Be(ZoneType.Graveyard);
            seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
                ev => ev.SacrificedCard == clue
                    && ev.SacrificingPlayer == _alice
                    && ev.WasToken);
        }
        finally { Majik.Core.Events.EventBusRegistry.Clear(); }
    }

    [Fact]
    public void CreateFood_SacrificeCost_PublishesPermanentSacrificedEvent()
    {
        var seen = SubscribeSacEvents();
        try
        {
            var food = TokenFactory.CreateFood(_alice, _zones);
            var sac = food.Abilities.OfType<ActivatedAbility>().Single()
                .Costs.OfType<AdditionalCost>()
                .Single(c => c.CostType == AdditionalCostType.Sacrifice);

            sac.Pay(_alice);

            food.Zone.Should().Be(ZoneType.Graveyard);
            seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
                ev => ev.SacrificedCard == food
                    && ev.SacrificingPlayer == _alice
                    && ev.WasToken);
        }
        finally { Majik.Core.Events.EventBusRegistry.Clear(); }
    }

    [Fact]
    public void CreateBlood_SacrificeEffect_PublishesPermanentSacrificedEvent()
    {
        var seen = SubscribeSacEvents();
        try
        {
            // Stock the library so the draw tail does not flag empty-library SBA.
            var top = new Creature("Topdeck", "{G}", 1, 1) { Owner = _alice };
            _game.Place(_alice, top, ZoneType.Library);

            var blood = TokenFactory.CreateBlood(_alice, _zones);
            var ability = blood.Abilities.OfType<ActivatedAbility>().Single();

            PayTapAndSacrifice(ability, _alice);
            ability.Resolve();

            blood.Zone.Should().Be(ZoneType.Graveyard);
            seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
                ev => ev.SacrificedCard == blood
                    && ev.SacrificingPlayer == _alice
                    && ev.WasToken);
        }
        finally { Majik.Core.Events.EventBusRegistry.Clear(); }
    }

    [Fact]
    public void CreateMap_SacrificeEffect_PublishesPermanentSacrificedEvent()
    {
        var agent = new Majik.Core.Players.Agents.ScriptedAgent();
        agent.QueueExploreKeepOnTop(true);
        Majik.Core.Players.Agents.AgentRegistry.Set(_alice, agent);
        Majik.Core.Services.ZoneServiceRegistry.Set(_alice, _zones);
        var seen = SubscribeSacEvents();
        try
        {
            var spell = new Creature("Big", "{G}", 3, 3);
            _game.Place(_alice, spell, ZoneType.Library);

            var target = new Creature("Scout", "{G}", 1, 1) { Owner = _alice, Controller = _alice };
            _zones.MoveCardTo(target, ZoneType.Battlefield, _alice);

            var map = TokenFactory.CreateMap(_alice, _zones);
            var ability = map.Abilities.OfType<ActivatedAbility>().Single();
            ability.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { target } });

            PayTapAndSacrifice(ability, _alice);
            ability.Resolve();

            map.Zone.Should().Be(ZoneType.Graveyard);
            seen.Should().ContainSingle().Which.Should().Match<PermanentSacrificedEvent>(
                ev => ev.SacrificedCard == map
                    && ev.SacrificingPlayer == _alice
                    && ev.WasToken);
        }
        finally
        {
            Majik.Core.Players.Agents.AgentRegistry.Clear();
            Majik.Core.Services.ZoneServiceRegistry.Clear();
            Majik.Core.Events.EventBusRegistry.Clear();
        }
    }
}
