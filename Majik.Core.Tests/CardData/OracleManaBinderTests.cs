using Majik.TestSupport;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Xunit;

namespace Majik.Core.Tests.CardData;

public class OracleManaBinderTests
{
    private readonly Player _alice = new("Alice", 20);

    [Theory]
    [InlineData("Mountain", "Mountain", "R")]
    [InlineData("Island", "Island", "U")]
    [InlineData("Forest", "Forest", "G")]
    [InlineData("Plains", "Plains", "W")]
    [InlineData("Swamp", "Swamp", "B")]
    public void BasicLand_BySubtype_TapsForCorrectColor(string name, string subtype, string color)
    {
        var card = new Land(name, new[] { CardSupertype.Basic },
            new[] { Enum.Parse<CardSubtype>(subtype) });
        var entity = new CardEntity
        {
            Name = name, TypeLine = $"Basic Land — {subtype}",
            OracleText = $"({{T}}: Add {{{color}}}.)",
        };

        OracleManaBinder.Bind(card, entity, _alice);

        var mana = card.Abilities.OfType<IManaAbility>().Single();
        mana.Activate().Should().Be(ManaCost.Parse(color));
    }

    [Fact]
    public void SimpleTapForMana_FromOracleText()
    {
        var card = new Land("Custom Land");
        var entity = new CardEntity
        {
            Name = "Custom Land", TypeLine = "Land",
            OracleText = "{T}: Add {R}.",
        };

        OracleManaBinder.Bind(card, entity, _alice);

        card.Abilities.OfType<IManaAbility>().Single()
            .Activate().Should().Be(ManaCost.Parse("R"));
    }

    /// <summary>CR 711.2, 711.2a — a level band's lines are the creature's only
    /// while it has the levels. The binder cannot see counters, so a mana ability
    /// printed under a LEVEL band is bound by the card's factory, never from the
    /// text: reading it whole gave Joraga Treespeaker a {G}{G} ability at level 0.</summary>
    [Fact]
    public void ALevelBand_IsNotRead_AsTheCardsOwnManaAbility()
    {
        var card = new Creature("Leveler", "G", 1, 1);
        var entity = new CardEntity
        {
            Name = "Leveler", TypeLine = "Creature — Elf Druid",
            OracleText = "Level up {1}{G}\nLEVEL 1-4\n1/2\n{T}: Add {G}{G}.\nLEVEL 5+\n1/4\nElves you control have \"{T}: Add {G}{G}.\"",
        };

        OracleManaBinder.Bind(card, entity, _alice);

        card.Abilities.OfType<IManaAbility>().Should().BeEmpty();
    }

    [Fact]
    public void NoManaText_NoAbility()
    {
        var card = new Creature("Bear", "1G", 2, 2);
        var entity = new CardEntity { Name = "Bear", OracleText = "" };

        OracleManaBinder.Bind(card, entity, _alice);

        card.Abilities.OfType<IManaAbility>().Should().BeEmpty();
    }

    // -------------------------------------------------------------------
    // Horizon Canopy cycle — "{T}, Pay 1 life: Add {A} or {B}." pain mana.
    // The cost prefix isn't a bare {T}, so the binder must recognise the
    // "Pay 1 life: Add" shape and split the dual into two pay-life mana
    // abilities (one per colour) via HorizonLandBinder.
    // -------------------------------------------------------------------

    [Theory]
    [InlineData("Fiery Islet", "U", "R")]
    [InlineData("Sunbaked Canyon", "R", "W")]
    public void HorizonLand_PayLifeDual_BindsBothColours(string name, string a, string b)
    {
        var land = new Land(name) { Owner = _alice, Controller = _alice };
        var entity = new CardEntity
        {
            Name = name,
            TypeLine = "Land",
            OracleText = $"{{T}}, Pay 1 life: Add {{{a}}} or {{{b}}}.\n"
                       + "{1}, {T}, Sacrifice this land: Draw a card.",
        };

        OracleManaBinder.Bind(land, entity, _alice);

        // Each colour is a separate ManaAbility; activating one taps the land,
        // so assert the produced colour via ManaGenerated (set at construction
        // for the pay-life shape) rather than activating both on one land.
        var produced = land.Abilities.OfType<IManaAbility>()
            .Select(m => m.ManaGenerated.ToString())
            .ToList();
        produced.Should().BeEquivalentTo(
            new[] { ManaCost.Parse(a).ToString(), ManaCost.Parse(b).ToString() },
            because: "the dual pain-mana is split into one ManaAbility per colour");
    }

    [Fact]
    public void HorizonLand_PayLifeMana_RequiresAtLeastOneLife()
    {
        var dying = new Player("Dying", 0);
        var land = new Land("Fiery Islet") { Owner = dying, Controller = dying };
        var entity = new CardEntity
        {
            Name = "Fiery Islet",
            TypeLine = "Land",
            OracleText = "{T}, Pay 1 life: Add {U} or {R}.",
        };

        OracleManaBinder.Bind(land, entity, dying);

        // CR 119.4 — can't pay 1 life with 0 life (#3925: 1 life is enough).
        land.Abilities.OfType<IManaAbility>()
            .Should().OnlyContain(m => m.CanActivate() == false);
    }

    [Fact]
    public void HorizonLand_PayLifeMana_PaysLifeOnActivation()
    {
        var land = new Land("Fiery Islet") { Owner = _alice, Controller = _alice };
        var entity = new CardEntity
        {
            Name = "Fiery Islet",
            TypeLine = "Land",
            OracleText = "{T}, Pay 1 life: Add {U} or {R}.",
        };

        OracleManaBinder.Bind(land, entity, _alice);

        var ability = land.Abilities.OfType<IManaAbility>().First();
        ability.Activate();
        _alice.LifeTotal.Should().Be(19, because: "activating the pain mana costs 1 life");
    }

    [Fact]
    public void LlanowarElves_TextPattern_TapsForGreen()
    {
        var card = new Creature("Llanowar Elves", "G", 1, 1);
        var entity = new CardEntity
        {
            Name = "Llanowar Elves",
            TypeLine = "Creature — Elf Druid",
            OracleText = "{T}: Add {G}.",
        };

        OracleManaBinder.Bind(card, entity, _alice);

        // CR 302.6 — clear summoning sickness so the {T} mana ability is
        // legal to activate; this test asserts the bound mana output, not
        // the sickness gate.
        card.ClearSummoningSickness();

        card.Abilities.OfType<IManaAbility>().Single()
            .Activate().Should().Be(ManaCost.Parse("G"));
    }

    // -------------------------------------------------------------------
    // Mana Confluence — "{T}, Pay 1 life: Add one mana of any color."
    // Pay-life ANY-colour variant of the Horizon Canopy pay-life pattern.
    // Binds five pay-life ManaAbility instances (one per WUBRG); each
    // activation costs 1 life (CR 120.6 "Pay N life"). Life-floor gate
    // CR 119.4 — payable at exactly 1 life (drops to 0).
    // -------------------------------------------------------------------

    [Fact]
    public void ManaConfluence_PayLifeAnyColor_BindsFiveColours()
    {
        var land = new Land("Mana Confluence") { Owner = _alice, Controller = _alice };
        var entity = new CardEntity
        {
            Name = "Mana Confluence",
            TypeLine = "Land",
            OracleText = "{T}, Pay 1 life: Add one mana of any color.",
        };

        OracleManaBinder.Bind(land, entity, _alice);

        land.Abilities.OfType<IManaAbility>()
            .Select(m => m.ManaGenerated.ToString())
            .Should().BeEquivalentTo(
                new[] { "W", "U", "B", "R", "G" }.Select(c => ManaCost.Parse(c).ToString()),
                because: "any-colour pay-life mana fans out into one ability per WUBRG");
    }

    [Fact]
    public void ManaConfluence_PayLifeAnyColor_PaysLifeAndTaps()
    {
        var land = new Land("Mana Confluence") { Owner = _alice, Controller = _alice };
        var entity = new CardEntity
        {
            Name = "Mana Confluence",
            TypeLine = "Land",
            OracleText = "{T}, Pay 1 life: Add one mana of any color.",
        };

        OracleManaBinder.Bind(land, entity, _alice);

        var ability = land.Abilities.OfType<IManaAbility>().First();
        ability.Activate();
        _alice.LifeTotal.Should().Be(19, because: "the pay-life cost loses 1 life");
        land.IsTapped.Should().BeTrue(because: "the {T} cost taps the land");
    }

    [Fact]
    public void ManaConfluence_PayLifeAnyColor_LegalAtExactlyOneLife()
    {
        var dying = new Player("Dying", 1);
        var land = new Land("Mana Confluence") { Owner = dying, Controller = dying };
        var entity = new CardEntity
        {
            Name = "Mana Confluence",
            TypeLine = "Land",
            OracleText = "{T}, Pay 1 life: Add one mana of any color.",
        };

        OracleManaBinder.Bind(land, entity, dying);

        // CR 119.4 — "Pay 1 life" is payable at 1 life (drops to 0). Unlike the
        // stricter HorizonLandBinder gate, Mana Confluence reads the precise CR.
        land.Abilities.OfType<IManaAbility>()
            .Should().OnlyContain(m => m.CanActivate() == true);
    }

    // -------------------------------------------------------------------
    // Gemstone Mine — "{T}, Remove a mining counter from this land: Add one
    // mana of any color. If there are no mining counters on this land,
    // sacrifice it." Counter-cost any-colour mana + ETB three mining
    // counters + sac-when-empty.
    // -------------------------------------------------------------------

    [Fact]
    public void GemstoneMine_BindsFiveCounterManaAbilities_NotFreeAnyColor()
    {
        var land = new Land("Gemstone Mine") { Owner = _alice, Controller = _alice };
        land.SetZone(Majik.Core.Zones.ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(land);
        land.Counters.Add(Majik.Core.Counters.CounterType.Mining, 3);
        var entity = GemstoneEntity();

        OracleManaBinder.Bind(land, entity, _alice);

        var mana = land.Abilities.OfType<IManaAbility>().ToList();
        mana.Select(m => m.ManaGenerated.ToString())
            .Should().BeEquivalentTo(
                new[] { "W", "U", "B", "R", "G" }.Select(c => ManaCost.Parse(c).ToString()),
                because: "exactly five counter-cost any-colour abilities — NOT an extra "
                       + "free bare-{T} any-colour ability from the second sentence");
    }

    [Fact]
    public void GemstoneMine_ManaAbility_RemovesOneCounterPerActivation()
    {
        var land = new Land("Gemstone Mine") { Owner = _alice, Controller = _alice };
        land.SetZone(Majik.Core.Zones.ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(land);
        land.Counters.Add(Majik.Core.Counters.CounterType.Mining, 3);
        OracleManaBinder.Bind(land, GemstoneEntity(), _alice);

        var ability = land.Abilities.OfType<IManaAbility>().First();
        ability.Activate();

        land.Counters.Count(Majik.Core.Counters.CounterType.Mining)
            .Should().Be(2, because: "each activation removes one mining counter");
    }

    [Fact]
    public void GemstoneMine_RequiresAMiningCounter_ToActivate()
    {
        var land = new Land("Gemstone Mine") { Owner = _alice, Controller = _alice };
        land.SetZone(Majik.Core.Zones.ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(land);
        // No mining counters.
        OracleManaBinder.Bind(land, GemstoneEntity(), _alice);

        land.Abilities.OfType<IManaAbility>()
            .Should().OnlyContain(m => m.CanActivate() == false,
                because: "removing a mining counter is part of the cost (CR 119.4)");
    }

    [Fact]
    public void GemstoneMine_SacrificesItself_WhenLastCounterRemoved()
    {
        var land = new Land("Gemstone Mine") { Owner = _alice, Controller = _alice };
        land.SetZone(Majik.Core.Zones.ZoneType.Battlefield);
        _alice.Zones.Battlefield.AddCard(land);
        land.Counters.Add(Majik.Core.Counters.CounterType.Mining, 1);
        OracleManaBinder.Bind(land, GemstoneEntity(), _alice);

        var ability = land.Abilities.OfType<IManaAbility>().First();
        ability.Activate();

        // "If there are no mining counters on this land, sacrifice it." (CR 701.16)
        land.Zone.Should().Be(Majik.Core.Zones.ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(land);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(land);
    }

    [Fact]
    public void GemstoneMine_EntersWithThreeMiningCounters_ViaEtbTrigger()
    {
        var bus = new Majik.Core.Events.EventBus();
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new Majik.Core.Abilities.TriggerManager(stack, bus);
        var zones = new Majik.Core.Services.ZoneService(bus);

        var land = new Land("Gemstone Mine") { Owner = _alice, Controller = _alice };
        land.SetZone(Majik.Core.Zones.ZoneType.Hand);
        _alice.Zones.Hand.AddCard(land);

        OracleManaBinder.Bind(land, GemstoneEntity(), _alice);
        triggers.BindCard(land);

        zones.MoveCardTo(land, Majik.Core.Zones.ZoneType.Battlefield, controller: _alice);
        triggers.PutPendingTriggersOnStack(_alice);
        stack.Pop()!.Resolve();

        land.Counters.Count(Majik.Core.Counters.CounterType.Mining)
            .Should().Be(3, because: "Gemstone Mine enters with three mining counters");
    }

    // -----------------------------------------------------------------------
    // Sunken Citadel — PROD PATH spend-restriction gate (CR 106.4 / 605.1a).
    //
    // Lands never route through their [CardName] factory in prod
    // (GameFacade.BuildDeckCard gates the instance-swap on !HasType(Land)) —
    // only the binder chain runs. These tests exercise the REAL prod path:
    // OracleManaBinder.BindChosenColorLand parses Sunken Citadel's
    //   "{T}: Add two mana of the chosen color. Spend this mana only to
    //    activate abilities of land sources."
    // clause, attaches a dynamic-output ManaAbility carrying the
    // land-ability-only SpendRestriction, and the ManaPaymentResolver withholds
    // that restricted mana from any spell spend. (The factory-path equivalents
    // live in SpendRestrictionProvenanceGateTests; this pins the binder path the
    // factory-dead land actually uses in real games.)
    // -----------------------------------------------------------------------

    private const string SunkenCitadelOracle =
        "This land enters tapped. As it enters, choose a color.\n"
        + "{T}: Add one mana of the chosen color.\n"
        + "{T}: Add two mana of the chosen color. Spend this mana only to "
        + "activate abilities of land sources.";

    private Land BindSunkenCitadel(ManaColor chosen)
    {
        var land = new Land("Sunken Citadel") { Owner = _alice, Controller = _alice };
        var entity = new CardEntity
        {
            Name = "Sunken Citadel",
            TypeLine = "Land — Cave",
            OracleText = SunkenCitadelOracle,
        };

        OracleManaBinder.Bind(land, entity, _alice);

        // CR 614.12 — stamp the "as it enters" colour choice onto the shared
        // holder the dynamic abilities read (the ETB ChooseColorReplacement does
        // this in prod; here we set it directly).
        ColorChoice.Of(land)!.Choose(chosen);
        land.SetZone(Majik.Core.Zones.ZoneType.Battlefield);
        return land;
    }

    [Fact]
    public void SunkenCitadel_ProdBinder_AttachesRestrictedDoubleManaAbility()
    {
        var land = BindSunkenCitadel(ManaColor.Green);

        var abilities = land.Abilities.OfType<ManaAbility>().ToList();
        abilities.Should().HaveCount(2,
            "one {T}: Add one + one {T}: Add two of the chosen color");

        var restricted = abilities.Single(a => a.SpendRestriction != null);
        restricted.ManaGenerated.Should().Be(ManaCost.Parse("GG"),
            "the double-mana ability produces two pips of the chosen color (green)");
        restricted.SpendRestriction!.Description.Should().Be("abilities of land sources", "#4259: the printed sentence is read");

        var unrestricted = abilities.Single(a => a.SpendRestriction == null);
        unrestricted.ManaGenerated.Should().Be(ManaCost.Parse("G"),
            "the single-mana ability is unrestricted (matches printed oracle)");
    }

    [Fact]
    public void SunkenCitadel_ProdBinder_DoubleMana_OnAnySpell_IsRejected_NotTapped()
    {
        var land = BindSunkenCitadel(ManaColor.Green);
        // Use ONLY the restricted double-mana ability as the payment source by
        // tapping is gated atomically by the resolver; the resolver's greedy
        // per-source pick selects the double-mana ability for a {G}{G} cost.
        // Remove the unrestricted ability so the resolver can't fall back to it.
        var restricted = land.Abilities.OfType<ManaAbility>().Single(a => a.SpendRestriction != null);
        var onlyRestricted = new Land("Sunken Citadel (restricted only)")
        { Owner = _alice, Controller = _alice };
        onlyRestricted.AddAbility(restricted);
        onlyRestricted.SetZone(Majik.Core.Zones.ZoneType.Battlefield);

        var spell = new Creature("Llanowar Elves", manaCost: "GG", power: 1, toughness: 1);
        var resolver = new Majik.Core.Costs.ManaPaymentResolver();

        var success = resolver.Pay(
            _alice, ManaCost.Parse("GG"),
            new ICard[] { onlyRestricted },
            spentOn: spell, out _, out _);

        success.Should().BeFalse(
            "Sunken Citadel's double-mana pays no spell — land abilities only (CR 106.4)");
        onlyRestricted.IsTapped.Should().BeFalse("atomic — nothing tapped on rejection");
        _alice.ManaPool.Total.Should().Be(0, "no mana left floating after rejection");
    }

    // -------------------------------------------------------------------
    // ParseTapManaCosts — the source-agnostic core that re-homes "{T}: Add …"
    // mana abilities to an arbitrary bearer (Agatha's Soul Cauldron). It must
    // return ONLY the imprinted creature card's OWN tap-for-mana abilities —
    // never a "{T}: Add …" clause that appears inside a QUOTED ability the card
    // GRANTS to OTHER permanents (CR 613.1f / 702.49: the Cauldron grants the
    // exiled creature's own activated abilities, not abilities it confers on
    // others). The motivating card is Joraga Treespeaker, whose LEVEL 5+ line
    // is an anthem — "Elves you control have '{T}: Add {G}{G}.'" — whose quoted
    // mana ability must NOT be re-homed to an Agatha bearer.
    // -------------------------------------------------------------------

    [Fact]
    public void ParseTapManaCosts_SimpleTapForMana_ReturnsOneCost()
    {
        var costs = OracleManaBinder.ParseTapManaCosts("{T}: Add {G}{G}.");

        costs.Should().ContainSingle("a bare {T}: Add {G}{G} is one mana ability")
            .Which.ToString().Should().Be(ManaCost.Parse("GG").ToString());
    }

    [Fact]
    public void ParseTapManaCosts_IgnoresQuotedGrantedAbility_JoragaTreespeaker()
    {
        // Joraga Treespeaker's full oracle text. The card's OWN mana ability is
        // the LEVEL 1-4 "{T}: Add {G}{G}." line; the LEVEL 5+ line is an anthem
        // that GRANTS a quoted "{T}: Add {G}{G}." to other Elves — that quoted
        // clause is NOT Joraga's own ability and must not be re-homed by Agatha.
        const string joraga =
            "Level up {1}{G} ({1}{G}: Put a level counter on this. "
            + "Level up only as a sorcery.)\n"
            + "LEVEL 1-4\n1/2\n{T}: Add {G}{G}.\n"
            + "LEVEL 5+\n1/4\n"
            + "Elves you control have \"{T}: Add {G}{G}.\"";

        var costs = OracleManaBinder.ParseTapManaCosts(joraga);

        costs.Should().ContainSingle(
            "only Joraga's OWN LEVEL 1-4 mana ability is re-homable — the LEVEL 5+ "
            + "quoted anthem ability is granted to OTHER Elves, not Joraga itself "
            + "(CR 613.1f / 702.49)")
            .Which.ToString().Should().Be(ManaCost.Parse("GG").ToString());
    }

    [Fact]
    public void ParseTapManaCosts_KeepsOwnQuotedReminderTextAbility_DryadArbor()
    {
        // Dryad Arbor's OWN mana ability is written in quoted REMINDER text with
        // the singular "has" ("(This land … has \"{T}: Add {G}.\")") — that is
        // the card's own intrinsic ability, NOT an anthem grant to others, so it
        // MUST still be re-homable. Only the plural " have \"…\"" anthem grammar
        // is stripped; a quoted-reminder own ability is kept.
        const string dryadArbor =
            "(This land isn't a spell, it's affected by summoning sickness, "
            + "and it has \"{T}: Add {G}.\")";

        var costs = OracleManaBinder.ParseTapManaCosts(dryadArbor);

        costs.Should().ContainSingle(
            "Dryad Arbor's quoted-reminder \"{T}: Add {G}\" is its OWN ability "
            + "(singular \"has\"), not an anthem grant, so it is kept")
            .Which.ToString().Should().Be(ManaCost.Parse("G").ToString());
    }

    [Fact]
    public void ParseTapManaCosts_IgnoresQuotedGrant_KeepsSeparateOwnAbility()
    {
        // A card whose own ability is "{T}: Add {C}." but which also grants a
        // quoted "{T}: Add {U}." to others. Only the {C} (own) ability is
        // returned; the quoted {U} grant is excluded.
        const string oracle =
            "{T}: Add {C}.\n"
            + "Other artifacts you control have \"{T}: Add {U}.\"";

        var costs = OracleManaBinder.ParseTapManaCosts(oracle);

        costs.Should().ContainSingle("only the card's OWN {T}: Add {C} is re-homable")
            .Which.ToString().Should().Be(ManaCost.Parse("C").ToString());
    }

    private static CardEntity GemstoneEntity() => new()
    {
        Name = "Gemstone Mine",
        TypeLine = "Land",
        OracleText = "This land enters with three mining counters on it.\n"
                   + "{T}, Remove a mining counter from this land: Add one mana of any color. "
                   + "If there are no mining counters on this land, sacrifice it.",
    };
}
