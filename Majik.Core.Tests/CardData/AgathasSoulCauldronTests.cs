using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="AgathasSoulCauldronFactory"/>.
///
/// Covers:
/// - Card identity (name, Legendary Artifact type)
/// - Owner and controller assignment
/// - Activated ability shape: single Tap cost
/// - Exile effect: exiles the CHOSEN target from whichever graveyard holds it
///   (any player's graveyard)
/// - Counter effect: when exiled card is a creature, +1/+1 counter on the
///   CHOSEN "creature you control"
/// - Counter effect: no counter when exiled card is not a creature
/// - Imprint storage (CR 702.49)
/// - Mana-colour substitution static (CR 609.4b)
/// <para>Factory calls that stay: the Cauldron is built with
/// <c>AgathasSoulCauldronFactory.Create(..., oracleLookup)</c> so a test can give
/// oracle text to made-up creatures; Mother of Runes and Goblin Welder are not
/// in the card data, and Reflection of Kiki-Jiki is the back face of Fable of
/// the Mirror-Breaker, so none of the three can be built by name.</para>
/// </summary>
public class AgathasSoulCauldronTests
{
    private readonly TestGame _game = new(carol: new());
    private Player _alice => _game.Alice;

    /// <summary>Resolve the Cauldron's {T} ability with explicit chosen
    /// targets, mirroring what the activation flow does before the effect
    /// runs: request 0 = the card to exile, request 1 = the optional counter
    /// recipient.</summary>
    private static void Resolve(ActivatedAbility ability, ICard exileTarget, Creature? recipient = null)
    {
        ability.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { exileTarget },
            recipient != null ? new object[] { recipient } : System.Array.Empty<object>(),
        });
        foreach (var effect in ability.Effects) effect.Execute();
    }

    private static ActivatedAbility TapAbility(Artifact cauldron)
        => cauldron.Abilities.OfType<ActivatedAbility>().Single();

    // -----------------------------------------------------------------------
    // Card identity
    // -----------------------------------------------------------------------

    [Fact]
    public void AgathasSoulCauldron_NameIsCorrect()
    {
        var c = (Artifact)_game.Game.CreateCard(_alice, "Agatha's Soul Cauldron");

        c.Name.Should().Be("Agatha's Soul Cauldron");
    }

    [Fact]
    public void AgathasSoulCauldron_IsArtifact()
    {
        var c = (Artifact)_game.Game.CreateCard(_alice, "Agatha's Soul Cauldron");

        c.HasType(CardType.Artifact).Should().BeTrue();
    }

    [Fact]
    public void AgathasSoulCauldron_IsLegendary()
    {
        var c = (Artifact)_game.Game.CreateCard(_alice, "Agatha's Soul Cauldron");

        c.Supertypes.Should().Contain(CardSupertype.Legendary,
            "Agatha's Soul Cauldron is a Legendary Artifact (legend rule, CR 704.5j)");
    }

    [Fact]
    public void AgathasSoulCauldron_OwnerAndControllerAreSet()
    {
        var c = (Artifact)_game.Game.CreateCard(_alice, "Agatha's Soul Cauldron");

        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    // -----------------------------------------------------------------------
    // Activated ability shape
    // -----------------------------------------------------------------------

    [Fact]
    public void AgathasSoulCauldron_HasExactlyOneActivatedAbility()
    {
        var c = (Artifact)_game.Game.CreateCard(_alice, "Agatha's Soul Cauldron");

        c.Abilities.OfType<ActivatedAbility>().Should().HaveCount(1,
            "only the {T}: exile ability is an activated ability");
    }

    [Fact]
    public void AgathasSoulCauldron_TapAbility_HasSingleTapCost()
    {
        var c = (Artifact)_game.Game.CreateCard(_alice, "Agatha's Soul Cauldron");
        var ability = TapAbility(c);

        ability.Costs.Should().HaveCount(1, "only a tap cost");
        ability.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(cost => cost.CostType == AdditionalCostType.Tap,
                "the {T} cost");
    }

    [Fact]
    public void AgathasSoulCauldron_TapAbility_TargetsOnlyTheGraveyardCard()
    {
        var c = (Artifact)_game.Game.CreateCard(_alice, "Agatha's Soul Cauldron");
        var ability = TapAbility(c);

        // CR 603.12 — the counter's "target creature you control" belongs to
        // the reflexive trigger, chosen only once a creature card was exiled.
        ability.TargetRequests.Should().ContainSingle();
        ability.TargetRequests[0].Description.Should().Contain("graveyard");
        ability.TargetRequests[0].MinTargets.Should().Be(1, "must exile a card");
    }

    // -----------------------------------------------------------------------
    // Exile effect — card movement
    // -----------------------------------------------------------------------

    [Fact]
    public void AgathasSoulCauldron_ExileEffect_MovesChosenGraveyardCardToExile()
    {
        var alice = _game.Alice;
        var card = new Card("Dead Card", "");
        _game.Place(alice, card, ZoneType.Graveyard);

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        Resolve(TapAbility(cauldron), card);

        alice.Zones.Exile.GetCards().Should().Contain(card,
            "the exile effect moves the chosen graveyard card to exile");
        alice.Zones.Graveyard.GetCards().Should().NotContain(card,
            "the card is removed from the graveyard");
        card.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public void AgathasSoulCauldron_ExileEffect_NoTargetChosen_IsNoOp()
    {
        var alice = _game.Alice;

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        var ability = TapAbility(cauldron);

        // No targets set (e.g. empty graveyard — nothing legal to choose).
        var act = () => { foreach (var effect in ability.Effects) effect.Execute(); };

        act.Should().NotThrow("no chosen target is a no-op");
        alice.Zones.Exile.GetCards().Should().BeEmpty();
    }

    [Fact]
    public void AgathasSoulCauldron_ExileEffect_CanExileFromAnyGraveyard()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;

        // The card to exile sits in BOB's graveyard — "a graveyard", not just
        // the controller's own.
        var bobsCard = new Creature("Bob's Bear", "1G", 2, 2);
        _game.Place(bob, bobsCard, ZoneType.Graveyard);

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        Resolve(TapAbility(cauldron), bobsCard);

        bob.Zones.Exile.GetCards().Should().Contain(bobsCard,
            "the card is exiled from its owner's graveyard, even an opponent's");
        bob.Zones.Graveyard.GetCards().Should().NotContain(bobsCard);
        cauldron.ImprintedCards.Should().Contain(bobsCard,
            "an exiled creature card is imprinted regardless of whose graveyard it came from");
    }

    // -----------------------------------------------------------------------
    // +1/+1 counter placement
    // -----------------------------------------------------------------------

    [Fact]
    public void AgathasSoulCauldron_ExileEffect_CreatureCard_AddsCounterToChosenCreature()
    {
        var alice = _game.Alice;

        var deadCreature = new Creature("Dead Bear", "1G", 2, 2);
        _game.Place(alice, deadCreature, ZoneType.Graveyard);

        // Two creatures on the battlefield; the counter must go to the CHOSEN
        // one, not just "the first".
        var bystander = new Creature("Bystander", "1G", 2, 2);
        _game.Place(alice, bystander);

        var chosen = new Creature("Chosen Bear", "1G", 2, 2);
        _game.Place(alice, chosen);

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        Resolve(TapAbility(cauldron), deadCreature, recipient: chosen);

        chosen.Counters.Count(CounterType.PlusOnePlusOne)
            .Should().Be(1, "the chosen creature-you-control gains the +1/+1 counter");
        bystander.Counters.Count(CounterType.PlusOnePlusOne)
            .Should().Be(0, "the unchosen creature is untouched");
    }

    [Fact]
    public void AgathasSoulCauldron_ExileEffect_NonCreatureCard_DoesNotAddCounter()
    {
        var alice = _game.Alice;

        var instant = new Instant("Shock", "R");
        _game.Place(alice, instant, ZoneType.Graveyard);

        var liveCreature = new Creature("Live Bear", "1G", 2, 2);
        _game.Place(alice, liveCreature);

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        // Even if a recipient is offered, a non-creature exile places no counter.
        Resolve(TapAbility(cauldron), instant, recipient: liveCreature);

        liveCreature.Counters.Count(CounterType.PlusOnePlusOne)
            .Should().Be(0, "a non-creature card was exiled — no counter placed");
    }

    [Fact]
    public void AgathasSoulCauldron_ExileEffect_CreatureCard_NoRecipientChosen_DoesNotThrow()
    {
        var alice = _game.Alice;

        var deadCreature = new Creature("Dead Bear", "1G", 2, 2);
        _game.Place(alice, deadCreature, ZoneType.Graveyard);

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");

        var act = () => Resolve(TapAbility(cauldron), deadCreature);

        act.Should().NotThrow("no recipient to buff is silently handled");
        cauldron.ImprintedCards.Should().Contain(deadCreature,
            "the creature is still exiled + imprinted even without a counter recipient");
    }

    // -----------------------------------------------------------------------
    // CR 702.49 — Imprint storage
    // -----------------------------------------------------------------------

    [Fact]
    public void AgathasSoulCauldron_ExilingCreatureCard_ImprintsItOnCauldron()
    {
        var alice = _game.Alice;
        var bear = new Creature("Dead Bear", "1G", 2, 2);
        _game.Place(alice, bear, ZoneType.Graveyard);

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        Resolve(TapAbility(cauldron), bear);

        cauldron.ImprintedCards.Should().Contain(bear,
            "exiling a creature card via the Cauldron imprints it (CR 702.49)");
    }

    [Fact]
    public void AgathasSoulCauldron_ExilingNonCreatureCard_DoesNotImprintIt()
    {
        var alice = _game.Alice;
        var land = new Land("Forest");
        _game.Place(alice, land, ZoneType.Graveyard);

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        Resolve(TapAbility(cauldron), land);

        cauldron.ImprintedCards.Should().NotContain(land,
            "only creature cards are imprinted; non-creature cards are not");
    }

    [Fact]
    public void AgathasSoulCauldron_ExilingMultipleCreatures_ImprintsAll()
    {
        var alice = _game.Alice;

        var bear1 = new Creature("Bear 1", "1G", 2, 2);
        _game.Place(alice, bear1, ZoneType.Graveyard);

        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        var ability = TapAbility(cauldron);

        Resolve(ability, bear1);

        var bear2 = new Creature("Bear 2", "1G", 2, 2);
        _game.Place(alice, bear2, ZoneType.Graveyard);

        Resolve(ability, bear2);

        cauldron.ImprintedCards.Should().HaveCount(2)
            .And.Contain(bear1)
            .And.Contain(bear2,
                "each creature card exiled via the Cauldron is independently imprinted");
    }

    // -----------------------------------------------------------------------
    // CR 609.4b — mana-colour-substitution permission
    // -----------------------------------------------------------------------

    [Fact]
    public void AgathasSoulCauldron_ContributesAnyColorForCreatureAbilities()
    {
        var alice = _game.Alice;
        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        _game.Place(alice, cauldron);

        cauldron.Abilities.OfType<ManaColorSubstitutionPermission>()
            .Should().ContainSingle(p => p.Purpose == ManaSpendPurpose.ActivateCreatureAbilities,
                "Agatha's Soul Cauldron lets you spend mana as though any color to activate creature abilities");

        ManaColorSubstitutionPermission
            .PlayerMaySpendAnyColorFor(alice, ManaSpendPurpose.ActivateCreatureAbilities)
            .Should().BeTrue("the Cauldron is on Alice's battlefield");
    }

    [Fact]
    public void AgathasSoulCauldron_LetsCreatureAbilityBePaidWithOffColorMana()
    {
        var alice = _game.Alice;
        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");
        _game.Place(alice, cauldron);

        // A creature ability that costs {G}. Alice floats only red mana.
        alice.AddManaToPool(Majik.Core.ValueObjects.ManaCost.Parse("R"));
        var creatureAbilityCost = new ManaColorSubstitutableManaCost(
            Majik.Core.ValueObjects.ManaCost.Parse("G"),
            alice,
            ManaSpendPurpose.ActivateCreatureAbilities);

        creatureAbilityCost.CanPay(alice).Should().BeTrue(
            "the Cauldron lets red mana pay a green pip on a creature ability (CR 609.4b)");

        creatureAbilityCost.Pay(alice);
        alice.ManaPool.Total.Should().Be(0, "the red mana was spent on the {G} pip");
    }

    [Fact]
    public void AgathasSoulCauldron_PermissionGoneWhenCauldronLeavesBattlefield()
    {
        var alice = _game.Alice;
        var cauldron = (Artifact)_game.Game.CreateCard(alice, "Agatha's Soul Cauldron");

        // Cauldron in hand, not on the battlefield.
        _game.Place(alice, cauldron, ZoneType.Hand);

        ManaColorSubstitutionPermission
            .PlayerMaySpendAnyColorFor(alice, ManaSpendPurpose.ActivateCreatureAbilities)
            .Should().BeFalse("a static ability only applies from the battlefield (CR 604.1)");
    }

    // -----------------------------------------------------------------------
    // CR 613.1f / 702.49 — ability-grant static (MANA-ability slice)
    //
    // "Creatures you control with +1/+1 counters on them have all activated
    //  abilities of all creature cards exiled with Agatha's Soul Cauldron."
    //
    // The sound, implemented portion: an imprinted creature's "{T}: Add …"
    // mana ability is RE-HOMED to each qualifying bearer — built fresh against
    // the bearer as source, so it taps the bearer (never the exiled card) and
    // adds to the bearer-controller's pool. Re-homing is done by parsing the
    // imprinted card's oracle text; tests inject the oracle lookup so a
    // synthetic creature can carry "{T}: Add {G}" without the full seed.
    // -----------------------------------------------------------------------

    /// <summary>
    /// A stub oracle lookup mapping a card name → a CardEntity with the given
    /// oracle text. Lets the grant re-home a synthetic imprinted creature's
    /// mana ability without loading the embedded seed.
    /// </summary>
    private static System.Func<string, Majik.Core.CardData.CardEntity?> OracleStub(
        params (string name, string oracle)[] entries)
    {
        var map = entries.ToDictionary(
            e => e.name,
            e => new Majik.Core.CardData.CardEntity { Name = e.name, OracleText = e.oracle },
            System.StringComparer.OrdinalIgnoreCase);
        return name => map.TryGetValue(name, out var e) ? e : null;
    }

    private static bool ProducesGreen(IManaAbility a) => a.ManaGenerated.Green == 1;

    /// <summary>Build a fully-wired Cauldron with an injected oracle lookup.</summary>
    private static Artifact GrantingCauldron(
        Player owner,
        Majik.Core.Effects.ContinuousEffectsService effects,
        Majik.Core.Events.IEventBus bus,
        System.Func<string, Majik.Core.CardData.CardEntity?> oracleLookup,
        System.Func<System.Collections.Generic.IEnumerable<Player>?>? roster = null)
        => AgathasSoulCauldronFactory.Create(owner, effects, bus, roster, oracleLookup);

    [Fact]
    public void Grant_BearerWithCounter_GainsImprintedCreaturesManaAbility_HomedToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature card: "{T}: Add {G}." (in Alice's graveyard).
        var manaDork = new Creature("Llanowar Stub", "G", 1, 1);
        _game.Place(alice, manaDork, ZoneType.Graveyard);

        // A creature with a +1/+1 counter already on the battlefield.
        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);
        bearer.ClearSummoningSickness();
        _game.Place(alice, bearer, ZoneType.Library);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Llanowar Stub", "{T}: Add {G}.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        // Imprint the mana dork.
        Resolve(TapAbility(cauldron), manaDork);

        // The bearer now has a re-homed mana ability.
        var granted = bearer.Abilities.OfType<IManaAbility>().Where(ProducesGreen).ToList();
        granted.Should().NotBeEmpty(
            "a bearer with a +1/+1 counter gains the imprinted creature's {T}: Add {G} ability");

        var ability = granted[0];
        ability.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card (closure source)");

        // Activating it taps the BEARER and adds {G} to Alice's pool; the exiled
        // card is untouched.
        ability.CanActivate().Should().BeTrue("the bearer is untapped + not summoning sick");
        var produced = ability.Activate();
        produced.Green.Should().Be(1, "activating the re-homed ability adds {G}");
        bearer.IsTapped.Should().BeTrue("the re-homed {T} ability taps the BEARER");
        manaDork.IsTapped.Should().BeFalse(
            "the exiled imprinted card is never tapped — re-home is sound");
    }

    [Fact]
    public void Grant_CreatureWithoutCounter_DoesNotGainAbilities()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var manaDork = new Creature("Llanowar Stub", "G", 1, 1);
        _game.Place(alice, manaDork, ZoneType.Graveyard);

        // No +1/+1 counter on this creature.
        var plain = new Creature("Plain Bear", "1G", 2, 2);
        plain.ChangeController(alice);
        _game.Place(alice, plain, ZoneType.Library);
        zones.MoveCard(plain, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Llanowar Stub", "{T}: Add {G}.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), manaDork);

        plain.Abilities.OfType<IManaAbility>().Where(ProducesGreen)
            .Should().BeEmpty(
                "the grant only applies to creatures you control WITH +1/+1 counters");
    }

    [Fact]
    public void Grant_CreatureGainsCounterAfterImprint_PicksUpAbility()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var manaDork = new Creature("Llanowar Stub", "G", 1, 1);
        _game.Place(alice, manaDork, ZoneType.Graveyard);

        // A creature that will RECEIVE the +1/+1 counter from the Cauldron's
        // own {T} ability — it starts with no counter.
        var recipient = new Creature("Future Bearer", "1G", 2, 2);
        recipient.SetOwner(alice);
        recipient.ChangeController(alice);
        recipient.ClearSummoningSickness();
        _game.Place(alice, recipient, ZoneType.Library);
        zones.MoveCard(recipient, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Llanowar Stub", "{T}: Add {G}.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        // Imprint the dork AND drop the +1/+1 counter on the recipient in one
        // resolution — exactly the card's own play pattern.
        Resolve(TapAbility(cauldron), manaDork, recipient: recipient);

        recipient.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        recipient.Abilities.OfType<IManaAbility>().Where(ProducesGreen)
            .Should().NotBeEmpty(
                "after gaining a +1/+1 counter the creature joins the group and gains the ability (CR 611.2c)");
    }

    [Fact]
    public void Grant_CauldronLeavesBattlefield_RevokesGrant()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var manaDork = new Creature("Llanowar Stub", "G", 1, 1);
        _game.Place(alice, manaDork, ZoneType.Graveyard);

        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);
        _game.Place(alice, bearer, ZoneType.Library);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Llanowar Stub", "{T}: Add {G}.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);
        Resolve(TapAbility(cauldron), manaDork);

        // Sanity: granted while on the battlefield.
        bearer.Abilities.OfType<IManaAbility>().Where(ProducesGreen)
            .Should().NotBeEmpty();

        // Cauldron leaves play — the grant is revoked (CR 613.6e).
        zones.MoveCard(cauldron, ZoneType.Battlefield, ZoneType.Graveyard, alice);
        effects.Prune();

        bearer.Abilities.OfType<IManaAbility>().Where(ProducesGreen)
            .Should().BeEmpty("with the Cauldron gone the granted ability is lost (CR 613.6e)");
    }

    [Fact]
    public void Grant_NonCreatureImprintContributesNothing()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // An instant in the graveyard (not a creature) with mana-ability-shaped
        // text — it must NOT be imprinted, so nothing is granted.
        var notACreature = new Instant("Manamorphose Stub", "1G");
        _game.Place(alice, notACreature, ZoneType.Graveyard);

        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);
        _game.Place(alice, bearer, ZoneType.Library);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Manamorphose Stub", "{T}: Add {G}.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), notACreature);

        cauldron.ImprintedCards.Should().NotContain(notACreature,
            "only creature cards are imprinted");
        bearer.Abilities.OfType<IManaAbility>().Where(ProducesGreen)
            .Should().BeEmpty("a non-creature imprint grants nothing");
    }

    [Fact]
    public void Grant_ImprintedJoragaTreespeaker_ReHomesOnlyOwnManaAbility_NotQuotedAnthem()
    {
        // Joraga Treespeaker's LEVEL 5+ line is an anthem that GRANTS a quoted
        // "{T}: Add {G}{G}." to OTHER Elves — that quoted ability is not Joraga's
        // OWN activated ability, so Agatha must re-home Joraga's LEVEL 1-4
        // "{T}: Add {G}{G}." mana ability EXACTLY ONCE, never twice (CR 613.1f /
        // 702.49). This is the mana-ability re-source-able shape the Joraga
        // deferral closes.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var joraga = new Creature(
            "Joraga Treespeaker", "G", 1, 1,
            subtypes: new[] { CardSubtype.Elf, CardSubtype.Druid });
        _game.Place(alice, joraga, ZoneType.Graveyard);

        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);
        bearer.ClearSummoningSickness();
        _game.Place(alice, bearer, ZoneType.Library);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, alice);

        const string joragaOracle =
            "Level up {1}{G} ({1}{G}: Put a level counter on this. "
            + "Level up only as a sorcery.)\n"
            + "LEVEL 1-4\n1/2\n{T}: Add {G}{G}.\n"
            + "LEVEL 5+\n1/4\n"
            + "Elves you control have \"{T}: Add {G}{G}.\"";

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Joraga Treespeaker", joragaOracle)));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), joraga);

        var granted = bearer.Abilities.OfType<IManaAbility>()
            .Where(a => a.ManaGenerated.Green == 2)
            .ToList();
        granted.Should().ContainSingle(
            "Joraga's OWN {T}: Add {G}{G} is re-homed exactly once — the LEVEL 5+ "
            + "quoted anthem ability is granted to OTHER Elves, not Joraga, so it "
            + "is NOT re-homed to the Agatha bearer (CR 613.1f / 702.49)");
        granted[0].Source.Should().BeSameAs(bearer,
            "the granted mana ability is re-homed to the BEARER, not the exiled card");
    }

    [Fact]
    public void Grant_ImprintedWakerOfWaves_DoesNotGrantHandZoneDiscardSelfAbility()
    {
        // CR 702.49 / CR 112.6 soundness boundary. Waker of Waves's only
        // activated ability is "{1}{U}, Discard this card: Look at the top two
        // cards of your library …" — a HAND-ZONE-ONLY ability (cost = discard
        // the card from hand, CR 702.74a). It can NEVER function from a
        // battlefield bearer: the imprinted card is in EXILE, not the
        // bearer-controller's hand, so the DiscardSelfCost is unpayable and a
        // re-homed copy pointed at the bearer is nonsensical. Agatha's grant must
        // therefore emit NOTHING for it — explicitly, not by the accident that
        // the Waker factory leaves the ability RebindSafe=false.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL Waker of Waves in Alice's graveyard (so the Cauldron can exile +
        // imprint it). Built via its named factory so it carries the actual
        // "{1}{U}, Discard this card:" ActivatedAbility with a DiscardSelfCost.
        var waker = (Creature)_game.Game.CreateCard(alice, "Waker of Waves");
        _game.Place(alice, waker, ZoneType.Graveyard);

        // A creature you control WITH a +1/+1 counter — a grant bearer.
        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);
        bearer.ClearSummoningSickness();
        _game.Place(alice, bearer, ZoneType.Library);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Waker of Waves",
                "Creatures your opponents control get -1/-0.\n"
                + "{1}{U}, Discard this card: Look at the top two cards of your "
                + "library. Put one of them into your hand and the other into "
                + "your graveyard.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        // Exile + imprint the Waker.
        Resolve(TapAbility(cauldron), waker);
        cauldron.ImprintedCards.Should().Contain(waker,
            "Waker is a creature card, so it is imprinted (CR 702.49)");

        // The bearer gains NOTHING that carries a DiscardSelfCost — the
        // hand-zone-only ability is not (and cannot be) re-homed.
        bearer.Abilities.OfType<ActivatedAbility>()
            .SelectMany(a => a.Costs.OfType<DiscardSelfCost>())
            .Should().BeEmpty(
                "a hand-zone-only 'Discard this card' ability is never granted to a "
                + "battlefield bearer (CR 702.49 / CR 112.6)");

        // And specifically nothing re-homed pointing at either the bearer or the
        // exiled Waker.
        bearer.Abilities.OfType<ActivatedAbility>()
            .Should().NotContain(a => a.Costs.OfType<DiscardSelfCost>().Any(),
                "Agatha emits nothing for the imprinted creature's hand-zone activation");
    }

    [Fact]
    public void Grant_AppliesToCreatureYouControlButOpponentOwns()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var manaDork = new Creature("Llanowar Stub", "G", 1, 1);
        _game.Place(alice, manaDork, ZoneType.Graveyard);

        // Bob owns the creature; it enters under Bob, then Alice steals control.
        // It physically lives in Bob's battlefield zone but Alice controls it.
        var stolen = new Creature("Stolen Bear", "1G", 2, 2);
        stolen.SetOwner(bob);
        stolen.ChangeController(bob);
        stolen.Counters.Add(CounterType.PlusOnePlusOne, 1);
        _game.Place(bob, stolen, ZoneType.Library);
        zones.MoveCard(stolen, ZoneType.Library, ZoneType.Battlefield, bob);
        stolen.ChangeController(alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Llanowar Stub", "{T}: Add {G}.")),
            roster: () => new[] { alice, bob });
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), manaDork);

        stolen.Abilities.OfType<IManaAbility>().Where(ProducesGreen)
            .Should().NotBeEmpty(
                "a creature Alice controls but Bob owns is one of 'creatures you control' " +
                "and gains the ability, even living in Bob's battlefield zone (CR 110.2 / 700.6)");
    }

    // -----------------------------------------------------------------------
    // CR 613.1f / 702.49 — ability-grant static (NON-mana activated-ability
    // slice). An imprinted creature's firebreathing / pinger / sac-pinger is
    // RE-HOMED to each qualifying bearer via OracleActivatedAbilityBinder —
    // built fresh against the bearer as source, so the cost taps/sacrifices the
    // BEARER and the effect references the BEARER ("this creature" = bearer).
    // -----------------------------------------------------------------------

    /// <summary>Granted non-mana activated abilities on a bearer (i.e. the
    /// re-homed firebreathing / pinger abilities, excluding mana abilities).</summary>
    private static System.Collections.Generic.List<ActivatedAbility> GrantedActivated(Creature bearer)
        => bearer.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();

    /// <summary>Wire a bearer creature onto the battlefield with a +1/+1 counter
    /// and an effects service so granted self-pump can be observed via P/T.</summary>
    private Creature SeatedBearer(
        Player owner,
        Majik.Core.Effects.ContinuousEffectsService effects,
        Majik.Core.Services.ZoneService zones,
        int power = 2, int toughness = 2)
    {
        var bearer = new Creature("Counter Bear", "1G", power, toughness);
        bearer.SetOwner(owner);
        bearer.ChangeController(owner);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);
        bearer.ClearSummoningSickness();
        _game.Place(owner, bearer, ZoneType.Library);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, owner);
        bearer.ActiveEffects = effects;
        return bearer;
    }

    [Fact]
    public void Grant_NonMana_Firebreathing_RehomesSelfPumpToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: "{R}: This creature gets +1/+0 until end of turn."
        var hellhound = new Creature("Fiery Stub", "1RR", 2, 2);
        _game.Place(alice, hellhound, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Fiery Stub", "{R}: This creature gets +1/+0 until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), hellhound);

        // The bearer gained a non-mana pump ability sourced on itself.
        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's firebreathing");
        var pump = granted[0];
        pump.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        pump.Costs.OfType<ManaCostCost>().Should().ContainSingle(c => c.Description.Contains("R"));

        // Activating it pumps the BEARER (CR 613.1f Layer 7c), not the dork.
        // (Base 2/2 + the +1/+1 counter = 3/3 before the pump.)
        var powerBefore = bearer.GetPower();
        var toughnessBefore = bearer.GetToughness();
        foreach (var effect in pump.Effects) effect.Execute();
        bearer.GetPower().Should().Be(powerBefore + 1,
            "the re-homed firebreathing pumps the BEARER's power");
        bearer.GetToughness().Should().Be(toughnessBefore,
            "+1/+0 leaves the BEARER's toughness unchanged");
    }

    [Fact]
    public void Grant_NonMana_SteelHellkitePumpHalf_RehomesViaBinderFallback_SweepSkipped()
    {
        // agatha-steel-hellkite-pump-half-source-migration — Steel Hellkite's
        // {2}:+1/+0 pump half is soundly re-homable, while its {X} destroy-sweep
        // is NOT generally reconstructable from oracle text (it carries an
        // "Activate only once each turn" rider AND an {X} cost, both outside the
        // OracleActivatedAbilityBinder soundness boundary). This locks in the
        // BINDER-FALLBACK path the deferral sketch named: feeding Steel
        // Hellkite's EXACT printed oracle text to RebuildActivatedAbilities
        // re-homes ONLY the +1/+0 pump onto the bearer and correctly skips the
        // destroy-sweep line (the bespoke RebindTo primary path, exercised in
        // Grant_RebindsBespokeFactoryCreature_SteelHellkite_BothAbilitiesToBearer,
        // is what re-homes the sweep — the binder is the fallback for the pump).
        var alice = _game.Alice;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var bearer = SeatedBearer(alice, effects, zones);

        // Steel Hellkite's EXACT printed oracle text (verified vs Scryfall):
        //   Flying
        //   {2}: This creature gets +1/+0 until end of turn.
        //   {X}: Destroy each nonland permanent … Activate only once each turn.
        const string steelHellkiteOracle =
            "Flying\n"
            + "{2}: This creature gets +1/+0 until end of turn.\n"
            + "{X}: Destroy each nonland permanent with mana value X whose "
            + "controller was dealt combat damage by this creature this turn. "
            + "Activate only once each turn.";

        var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
            .RebuildActivatedAbilities(steelHellkiteOracle, bearer, alice);

        // Only the pump half is reconstructed; Flying (keyword line) and the
        // {X} destroy-sweep ("Activate only once each turn" rider + {X} cost)
        // are correctly skipped by the binder's soundness boundary.
        rebuilt.Should().ContainSingle(
            "the binder reconstructs ONLY Steel Hellkite's soundly re-homable "
            + "+1/+0 pump half; the {X} destroy-sweep is skipped as unsound.");

        var pump = rebuilt[0];
        pump.Source.Should().BeSameAs(bearer,
            "the re-homed pump is sourced on the BEARER, not the exiled card (CR 707.2).");
        pump.Costs.OfType<ManaCostCost>().Should()
            .ContainSingle(c => c.Description.Contains("2"),
                "the pump costs {2}.");

        // Activating the re-homed pump bumps the BEARER's power (CR 613.1f
        // Layer 7c). Base 2/2 + the SeatedBearer +1/+1 counter = 3/3 before.
        var powerBefore = bearer.GetPower();
        var toughnessBefore = bearer.GetToughness();
        foreach (var effect in pump.Effects) effect.Execute();
        bearer.GetPower().Should().Be(powerBefore + 1,
            "the re-homed +1/+0 pump bumps the BEARER's power, not the exiled Steel Hellkite's.");
        bearer.GetToughness().Should().Be(toughnessBefore,
            "+1/+0 leaves toughness unchanged.");
    }

    [Fact]
    public void Grant_NonMana_PumpOther_RehomesTargetedPumpToChosenCreature()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability pumps ANOTHER creature:
        // "{G}: Target creature gets +1/+1 until end of turn." (a self-source
        // "lord-on-demand" / combat-trick payoff — a common targeted-pump shape,
        // e.g. an Overrun-style activated buff). Re-homing is sound: the SOURCE /
        // cost-payer is the BEARER, and the pump applies to the CHOSEN target
        // creature (PumpUntilEndOfTurnEffect against the target's own
        // ActiveEffects), never the exiled imprinted card (CR 613.1f Layer 7c).
        var lord = new Creature("Lord Stub", "1G", 2, 2);
        _game.Place(alice, lord, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A separate creature on the battlefield to receive the targeted pump.
        var ally = new Creature("Ally Bear", "1G", 2, 2);
        ally.ChangeController(alice);
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);
        ally.ActiveEffects = effects;

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Lord Stub", "{G}: Target creature gets +1/+1 until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), lord);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's targeted pump");
        var pump = granted[0];
        pump.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        pump.Costs.OfType<ManaCostCost>().Should().ContainSingle(c => c.Description.Contains("G"));
        pump.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target creature"),
            "a targeted pump requires a 1..1 target-creature request");

        // Resolving with the ALLY chosen pumps the ALLY (+1/+1), not the bearer
        // and not the exiled card.
        pump.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });
        var allyPowerBefore = ally.GetPower();
        var allyToughnessBefore = ally.GetToughness();
        var bearerPowerBefore = bearer.GetPower();
        foreach (var effect in pump.Effects) effect.Execute();
        ally.GetPower().Should().Be(allyPowerBefore + 1,
            "the re-homed targeted pump raises the CHOSEN creature's power");
        ally.GetToughness().Should().Be(allyToughnessBefore + 1,
            "the re-homed targeted pump raises the CHOSEN creature's toughness");
        bearer.GetPower().Should().Be(bearerPowerBefore,
            "the bearer (mere source) is not pumped — only the chosen target");
        lord.GetPower().Should().Be(2,
            "the exiled imprinted card is untouched");

        // CR 514.2 — the targeted pump expires at cleanup.
        effects.ExpireEndOfTurn();
        ally.GetPower().Should().Be(allyPowerBefore,
            "the granted targeted pump expires at end of turn");
    }

    [Fact]
    public void Grant_NonMana_MassPumpOther_RehomesAnthemToBearersControllerBoard()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability is a controller-scoped mass-pump
        // (War Screecher's "{5}{W}, {T}: Other creatures you control get +1/+1
        // until end of turn."). Re-homing is sound: the SOURCE / cost-payer is
        // the BEARER, and the pump applies to every OTHER creature the BEARER's
        // controller controls — read off the bearer's controller at resolution,
        // never the exiled imprinted card's controller (CR 613.1f Layer 7c).
        var screecher = new Creature("Screecher Stub", "1W", 1, 3);
        _game.Place(alice, screecher, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // Two more creatures Alice controls — both should be pumped.
        var ally1 = new Creature("Ally One", "1G", 2, 2);
        ally1.ChangeController(alice);
        _game.Place(alice, ally1, ZoneType.Library);
        zones.MoveCard(ally1, ZoneType.Library, ZoneType.Battlefield, alice);
        ally1.ActiveEffects = effects;

        var ally2 = new Creature("Ally Two", "1G", 3, 3);
        ally2.ChangeController(alice);
        _game.Place(alice, ally2, ZoneType.Library);
        zones.MoveCard(ally2, ZoneType.Library, ZoneType.Battlefield, alice);
        ally2.ActiveEffects = effects;

        // An opponent creature — must NOT be pumped ("you control").
        var enemy = new Creature("Enemy Bear", "1B", 2, 2);
        enemy.ChangeController(bob);
        _game.Place(bob, enemy, ZoneType.Library);
        zones.MoveCard(enemy, ZoneType.Library, ZoneType.Battlefield, bob);
        enemy.ActiveEffects = effects;

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Screecher Stub",
                "{5}{W}, {T}: Other creatures you control get +1/+1 until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), screecher);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's mass-pump");
        var pump = granted[0];
        pump.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        pump.Costs.OfType<ManaCostCost>().Should().ContainSingle(c => c.Description.Contains("W"));
        pump.TargetRequests.Should().BeEmpty(
            "a controller-scoped mass-pump is non-targeted");

        var ally1PowerBefore = ally1.GetPower();
        var ally2PowerBefore = ally2.GetPower();
        var bearerPowerBefore = bearer.GetPower();
        var enemyPowerBefore = enemy.GetPower();

        foreach (var effect in pump.Effects) effect.Execute();

        ally1.GetPower().Should().Be(ally1PowerBefore + 1,
            "every OTHER creature the bearer's controller controls is pumped");
        ally1.GetToughness().Should().Be(3, "+1/+1 raises a base-2/2 ally's toughness to 3");
        ally2.GetPower().Should().Be(ally2PowerBefore + 1,
            "the second ally is pumped too");
        bearer.GetPower().Should().Be(bearerPowerBefore,
            "\"OTHER creatures you control\" (CR 601.2c) excludes the ability's source — " +
            "and the source re-homes to the BEARER, so the bearer itself is NOT pumped");
        enemy.GetPower().Should().Be(enemyPowerBefore,
            "an opponent's creature is NOT 'a creature you control' and is untouched");
        screecher.GetPower().Should().Be(1,
            "the exiled imprinted card is untouched");

        // CR 514.2 — the mass pump expires at cleanup.
        effects.ExpireEndOfTurn();
        ally1.GetPower().Should().Be(ally1PowerBefore,
            "the granted mass pump expires at end of turn");
        ally2.GetPower().Should().Be(ally2PowerBefore,
            "the granted mass pump expires at end of turn");
    }

    [Fact]
    public void Grant_NonMana_SignedPump_RehomesNegativeDeltaSelfPumpToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature with a SIGNED-delta self-pump — a real Modern shape
        // (Aetherling "{1}: ~ gets +1/-1", Canyon Crab "{1}{U}: ~ gets +2/-2",
        // the Flowstone cycle "{R}: ~ gets +1/-1"). The negative toughness delta
        // is fully sound to re-home: PumpUntilEndOfTurnEffect takes raw ints, so
        // it adds the signed deltas to the BEARER's characteristics.
        var crab = new Creature("Canyon Stub", "2U", 0, 4);
        _game.Place(alice, crab, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones, power: 2, toughness: 5);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Canyon Stub", "{1}{U}: This creature gets +2/-2 until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), crab);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's signed self-pump");
        var pump = granted[0];
        pump.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");

        // Activating it applies +2/-2 to the BEARER (CR 613.1f Layer 7c).
        // Base 2/5 + the +1/+1 counter = 3/6 before the pump → 5/4 after.
        var powerBefore = bearer.GetPower();
        var toughnessBefore = bearer.GetToughness();
        foreach (var effect in pump.Effects) effect.Execute();
        bearer.GetPower().Should().Be(powerBefore + 2,
            "the re-homed signed self-pump raises the BEARER's power by +2");
        bearer.GetToughness().Should().Be(toughnessBefore - 2,
            "the negative toughness delta lowers the BEARER's toughness by 2");
    }

    [Fact]
    public void Grant_NonMana_SelfKeywordGrant_RehomesKeywordToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: "{R}: This creature gains first strike until end of
        // turn." (Firebreathing's keyword sibling — a self-keyword grant.)
        var fervent = new Creature("Fervent Stub", "1R", 2, 2);
        _game.Place(alice, fervent, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Fervent Stub", "{R}: This creature gains first strike until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), fervent);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's self-keyword grant");
        var grant = granted[0];
        grant.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        grant.Costs.OfType<ManaCostCost>().Should().ContainSingle(c => c.Description.Contains("R"));

        // The BEARER should not yet have first strike.
        effects.Compute(bearer).Keywords.Should().NotContain("First Strike");

        // Activating it grants the BEARER first strike until end of turn (CR 613.1f
        // Layer 6), not the exiled card.
        foreach (var effect in grant.Effects) effect.Execute();
        effects.Compute(bearer).Keywords.Should().Contain("First Strike",
            "the re-homed self-keyword grant gives the BEARER the keyword");

        // CR 514.2 — the grant expires at cleanup.
        effects.ExpireEndOfTurn();
        effects.Compute(bearer).Keywords.Should().NotContain("First Strike",
            "the granted keyword expires at end of turn");
    }

    [Fact]
    public void Grant_NonMana_ProtectionGrant_RehomesChosenColorProtectionToChosenCreature()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: Mother of Runes' protection grant —
        // "{T}: Target creature you control gains protection from the color of
        // your choice until end of turn." Re-homing is sound: the SOURCE /
        // cost-payer is the BEARER (its own {T} cost taps it), and the
        // ProtectionAbility lands on the CHOSEN target creature via a self-sourced
        // GrantAbilityEffect against the target's own ActiveEffects, never the
        // exiled imprinted card (CR 613.1f Layer 6; CR 702.16). The chosen colour
        // defaults to white (first WUBRG) on the deterministic binder path — same
        // posture as MotherOfRunesFactory's WhitePicker default (the agent colour
        // prompt is a documented v1 gap).
        var mom = new Creature("Runes Stub", "W", 1, 1);
        _game.Place(alice, mom, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A separate creature on the battlefield to receive the protection grant.
        var ally = new Creature("Ally Bear", "1G", 2, 2);
        ally.ChangeController(alice);
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);
        ally.ActiveEffects = effects;

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Runes Stub",
                "{T}: Target creature you control gains protection from the color of your choice until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), mom);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's protection grant");
        var grant = granted[0];
        grant.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        grant.Costs.OfType<Majik.Core.Costs.AdditionalCost>().Should()
            .ContainSingle("the {T} cost taps the BEARER");
        grant.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target creature"),
            "a protection grant requires a 1..1 target-creature request");

        // The ally has no protection yet.
        Majik.Core.Rules.Protection.HasProtectionFromColor(ally, Majik.Core.ValueObjects.ManaColor.White)
            .Should().BeFalse("no grant has resolved yet");

        // Resolving with the ALLY chosen grants the ALLY protection from white
        // (the deterministic default colour), not the bearer and not the exiled card.
        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });
        foreach (var effect in grant.Effects) effect.Execute();

        Majik.Core.Rules.Protection.HasProtectionFromColor(ally, Majik.Core.ValueObjects.ManaColor.White)
            .Should().BeTrue("the re-homed protection grant gives the CHOSEN creature protection from the chosen colour");
        Majik.Core.Rules.Protection.HasProtectionFromColor(bearer, Majik.Core.ValueObjects.ManaColor.White)
            .Should().BeFalse("the bearer (mere source) is not protected — only the chosen target");

        // CR 514.2 — the protection grant expires at cleanup.
        effects.ExpireEndOfTurn();
        Majik.Core.Rules.Protection.HasProtectionFromColor(ally, Majik.Core.ValueObjects.ManaColor.White)
            .Should().BeFalse("the granted protection expires at end of turn");
    }

    [Fact]
    public void Grant_NonMana_KeywordGrantOther_RehomesKeywordToChosenCreature()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability grants a keyword to ANOTHER
        // creature: "{1}{W}: Another target creature gains lifelink until end of
        // turn." (Heliod, Sun-Crowned's activated half — the keyword sibling of
        // the targeted-pump shape.) Re-homing is sound: the SOURCE / cost-payer
        // is the BEARER, and the GrantKeywordUntilEndOfTurnEffect lands on the
        // CHOSEN target creature's own ActiveEffects, never the exiled imprinted
        // card (CR 613.1f Layer 6).
        var heliodStub = new Creature("Heliod Stub", "2W", 5, 5);
        _game.Place(alice, heliodStub, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A separate creature on the battlefield to receive the keyword grant.
        var ally = new Creature("Ally Bear", "1G", 2, 2);
        ally.ChangeController(alice);
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);
        ally.ActiveEffects = effects;

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Heliod Stub",
                "{1}{W}: Another target creature gains lifelink until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), heliodStub);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's targeted keyword grant");
        var grant = granted[0];
        grant.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        grant.Costs.OfType<ManaCostCost>().Should().ContainSingle(c => c.Description.Contains("W"));
        grant.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target creature"),
            "a targeted keyword grant requires a 1..1 target-creature request");

        // The ally has no lifelink yet.
        effects.Compute(ally).Keywords.Should().NotContain("Lifelink");

        // Resolving with the ALLY chosen grants the ALLY lifelink (CR 613.1f
        // Layer 6), not the bearer and not the exiled card.
        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });
        foreach (var effect in grant.Effects) effect.Execute();
        effects.Compute(ally).Keywords.Should().Contain("Lifelink",
            "the re-homed targeted keyword grant gives the CHOSEN creature the keyword");
        effects.Compute(bearer).Keywords.Should().NotContain("Lifelink",
            "the bearer (mere source) does not gain the keyword — only the chosen target");

        // CR 514.2 — the granted keyword expires at cleanup.
        effects.ExpireEndOfTurn();
        effects.Compute(ally).Keywords.Should().NotContain("Lifelink",
            "the granted keyword expires at end of turn");
    }

    [Fact]
    public void Grant_NonMana_KeywordGrantOther_GenericKeyword_BareTargetForm_RehomesToChosenCreature()
    {
        // The deferral asks for the GENERIC any-keyword to-TARGET shape via the
        // existing grant_keyword_until_eot_target verb, distinct from the
        // Heliod-specific lifelink rebind (which is the case the lifelink test
        // above pins). This case proves the same OracleActivatedAbilityBinder
        // shape (KeywordGrantOtherRegex / TryBuildKeywordGrantOther) is keyword-
        // GENERIC — it re-homes a NON-lifelink keyword (TRAMPLE) — AND covers the
        // bare "Target creature gains <keyword> …" form (no "Another" prefix), so
        // the chosen target may even be the bearer itself. Re-homing is sound: the
        // SOURCE / cost-payer is the BEARER, the GrantKeywordUntilEndOfTurnEffect
        // (CR 613.1f Layer 6) lands on the CHOSEN target creature's own
        // ActiveEffects, never the exiled imprinted card.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: "{1}{G}: Target creature gains trample until end of
        // turn." (bare form, no "Another" — a generic on-demand-lord shape).
        var lordStub = new Creature("Lord Stub", "2G", 4, 4);
        _game.Place(alice, lordStub, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A separate creature on the battlefield to receive the keyword grant.
        var ally = new Creature("Ally Bear", "1G", 2, 2);
        ally.ChangeController(alice);
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);
        ally.ActiveEffects = effects;

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Lord Stub",
                "{1}{G}: Target creature gains trample until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), lordStub);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's GENERIC targeted keyword grant");
        var grant = granted[0];
        grant.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        grant.Costs.OfType<ManaCostCost>().Should().ContainSingle(c => c.Description.Contains("G"));
        grant.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target creature"),
            "a targeted keyword grant requires a 1..1 target-creature request");
        // The bare form (no "Another") does NOT exclude the bearer.
        grant.TargetRequests[0].Description.Should().NotContain("another",
            "the bare \"Target creature\" form has no \"Another\" restriction");

        // The ally has no trample yet.
        effects.Compute(ally).Keywords.Should().NotContain("Trample");

        // Resolving with the ALLY chosen grants the ALLY trample (CR 613.1f
        // Layer 6) — the GENERIC (non-lifelink) keyword lands on the chosen
        // creature via the existing grant_keyword_until_eot_target verb.
        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });
        foreach (var effect in grant.Effects) effect.Execute();
        effects.Compute(ally).Keywords.Should().Contain("Trample",
            "the re-homed GENERIC keyword grant gives the CHOSEN creature the keyword");
        effects.Compute(bearer).Keywords.Should().NotContain("Trample",
            "the bearer (mere source) does not gain the keyword — only the chosen target");

        // CR 514.2 — the granted keyword expires at cleanup.
        effects.ExpireEndOfTurn();
        effects.Compute(ally).Keywords.Should().NotContain("Trample",
            "the granted keyword expires at end of turn");
    }

    [Fact]
    public void Grant_NonMana_Pinger_RehomesTapAndDamageToBearer()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: "{T}: This creature deals 1 damage to any target."
        var pinger = new Creature("Pinger Stub", "2R", 1, 1);
        _game.Place(alice, pinger, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Pinger Stub", "{T}: This creature deals 1 damage to any target.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), pinger);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's pinger");
        var ping = granted[0];
        ping.Source.Should().BeSameAs(bearer, "re-homed to the BEARER");
        ping.TargetRequests.Should().ContainSingle(t => t.Description.Contains("any target"));

        // The cost is a {T} that taps the BEARER.
        var tapCost = ping.Costs.OfType<AdditionalCost>()
            .Single(c => c.CostType == AdditionalCostType.Tap);
        bearer.IsTapped.Should().BeFalse();
        tapCost.Pay(alice);
        bearer.IsTapped.Should().BeTrue("the re-homed {T} cost taps the BEARER, not the exiled card");
        pinger.IsTapped.Should().BeFalse("the exiled imprinted card is never tapped");

        // Resolving deals 1 to the chosen target.
        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bob } });
        var lifeBefore = bob.LifeTotal;
        foreach (var effect in ping.Effects) effect.Execute();
        bob.LifeTotal.Should().Be(lifeBefore - 1,
            "the re-homed pinger deals its damage to the chosen target");
    }

    [Fact]
    public void Grant_NonMana_DestroyTarget_RehomesDestroyToChosenCreature()
    {
        // agatha-oracle-shape-destroy-or-exile-target: the
        // OracleActivatedAbilityBinder now reconstructs the "{cost}: Destroy
        // target <X>." oracle shape (Avatar of Woe's "{T}: Destroy target
        // creature." body). Re-homing is sound: the BEARER is ONLY the source /
        // cost-payer (its own {T} cost taps it); the destroy lands on the CHOSEN
        // target permanent via Fx.MoveToGraveyard (CR 701.7), never the exiled
        // imprinted card and never the bearer itself.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability destroys a target creature.
        var avatar = new Creature("Avatar Stub", "6BB", 6, 5);
        _game.Place(alice, avatar, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A victim creature on the battlefield to be destroyed.
        var victim = new Creature("Victim Bear", "1G", 2, 2);
        victim.ChangeController(alice);
        _game.Place(alice, victim, ZoneType.Library);
        zones.MoveCard(victim, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Avatar Stub", "{T}: Destroy target creature.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), avatar);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's destroy ability");
        var destroy = granted[0];
        destroy.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        destroy.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the {T} cost taps the BEARER");
        destroy.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target creature"),
            "a destroy-target ability requires a 1..1 target-creature request");

        // Resolving with the VICTIM chosen destroys the VICTIM (CR 701.7), not
        // the bearer and not the exiled card.
        destroy.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { victim } });
        foreach (var effect in destroy.Effects) effect.Execute();

        alice.Zones.Graveyard.GetCards().Should().Contain(victim,
            "the re-homed destroy moves the CHOSEN creature to its owner's graveyard");
        alice.Zones.Battlefield.GetCards().Should().NotContain(victim);
        alice.Zones.Battlefield.GetCards().Should().Contain(bearer,
            "the bearer (mere source) is untouched — only the chosen target is destroyed");
    }

    [Fact]
    public void Grant_NonMana_ExileTarget_RehomesExileToChosenPermanent()
    {
        // agatha-oracle-shape-destroy-or-exile-target: the exile leg of the
        // destroy/exile-target shape — "{cost}: Exile target <X>." Re-homed so
        // the BEARER is ONLY the source / cost-payer; the exile lands on the
        // CHOSEN target permanent via Fx.MoveToExile (CR 701.20), never the
        // exiled imprinted card and never the bearer.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var sage = new Creature("Sage Stub", "3W", 3, 3);
        _game.Place(alice, sage, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A target artifact on the battlefield to be exiled.
        var artifact = new Artifact("Some Relic", "2");
        artifact.ChangeController(alice);
        _game.Place(alice, artifact, ZoneType.Library);
        zones.MoveCard(artifact, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Sage Stub", "{2}, {T}: Exile target artifact.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), sage);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's exile ability");
        var exile = granted[0];
        exile.Source.Should().BeSameAs(bearer, "re-homed to the BEARER");
        exile.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target artifact"),
            "an exile-target ability requires a 1..1 target-artifact request");

        exile.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { artifact } });
        foreach (var effect in exile.Effects) effect.Execute();

        alice.Zones.Exile.GetCards().Should().Contain(artifact,
            "the re-homed exile moves the CHOSEN permanent to its owner's exile zone");
        alice.Zones.Battlefield.GetCards().Should().NotContain(artifact);
    }

    [Fact]
    public void Grant_NonMana_PowerPinger_RehomesDamageEqualToBearerPower()
    {
        // agatha-oracle-shape-spikeshot-goblin-ping-equal-power: the
        // OracleActivatedAbilityBinder now reconstructs the POWER-pinger oracle
        // shape "{cost}: This creature deals damage equal to its power to <target>."
        // (Spikeshot Goblin's shape). Re-homing is the exact case that motivated
        // the re-sourceable representation: the damage amount MUST read the
        // BEARER's power at resolution (CR 608.2h), never the exiled card's.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: a 1/2 with Spikeshot's printed power-pinger line.
        var spike = new Creature("Spike Stub", "2R", 1, 2);
        _game.Place(alice, spike, ZoneType.Graveyard);

        // Bearer base 4/4 + the SeatedBearer +1/+1 counter = 5 live power.
        var bearer = SeatedBearer(alice, effects, zones, power: 4, toughness: 4);
        bearer.GetEffectivePower().Should().Be(5,
            "Counter Bear base 4/4 + the +1/+1 counter SeatedBearer adds");

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Spike Stub",
                "{R}, {T}: This creature deals damage equal to its power to any target.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), spike);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("the bearer gains the imprinted creature's power-pinger");
        var ping = granted[0];
        ping.Source.Should().BeSameAs(bearer, "re-homed to the BEARER");
        ping.TargetRequests.Should().ContainSingle(t => t.Description.Contains("any target"));
        ping.Costs.OfType<ManaCostCost>().Should().ContainSingle(c => c.Description.Contains("R"),
            "the {R} mana cost is reconstructed");
        ping.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the {T} cost taps the BEARER");

        // Resolving deals damage equal to the BEARER's power (5), not the exiled
        // card's printed power (1).
        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bob } });
        var lifeBefore = bob.LifeTotal;
        foreach (var effect in ping.Effects) effect.Execute();
        bob.LifeTotal.Should().Be(lifeBefore - 5,
            "the re-homed power-pinger deals damage equal to the BEARER's power (5), " +
            "not the exiled imprinted card's printed power (1)");
    }

    [Fact]
    public void Grant_NonMana_SacrificePinger_RehomesSacOfBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted: "Sacrifice this creature: It deals 1 damage to any target."
        var mogg = new Creature("Mogg Stub", "R", 1, 1);
        _game.Place(alice, mogg, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Mogg Stub", "Sacrifice this creature: It deals 1 damage to any target.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), mogg);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle();
        var ping = granted[0];
        ping.Source.Should().BeSameAs(bearer);
        ping.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Sacrifice,
                "the re-homed sacrifice cost sacrifices the BEARER");

        // Paying the cost sacrifices the BEARER (moves it to its graveyard).
        var sacCost = ping.Costs.OfType<AdditionalCost>()
            .Single(c => c.CostType == AdditionalCostType.Sacrifice);
        sacCost.Pay(alice);
        bearer.Zone.Should().Be(ZoneType.Graveyard, "the BEARER is sacrificed, not the exiled card");
        mogg.Zone.Should().Be(ZoneType.Exile, "the exiled imprinted card stays exiled");
    }

    [Fact]
    public void Grant_NonMana_ParameterisedKeywordGrant_IsSkippedAsUnsound()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A self-keyword grant for a PARAMETERISED keyword ("protection from
        // red") — outside the binder's closed simple-keyword set. It must be
        // skipped, not emitted broken (CR 613.1f — only exactly-modellable
        // grants are reconstructed).
        var warded = new Creature("Warded Stub", "1W", 2, 2);
        _game.Place(alice, warded, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Warded Stub", "{W}: This creature gains protection from red until end of turn.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), warded);

        GrantedActivated(bearer).Should().BeEmpty(
            "a parameterised keyword grant is outside the reconstructable simple-keyword set and is skipped");
    }

    [Fact]
    public void Grant_NonMana_CounterOther_RehomesCounterPlacementToChosenCreature()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability puts a +1/+1 counter on ANOTHER
        // creature: "{2}: Put a +1/+1 counter on target creature." (the
        // to-TARGET counterpart of the self-counter shape — Hangarback Walker /
        // Walking Ballista / Ivy Lane Denizen-class counter sources). Re-homing
        // is sound: the SOURCE / cost-payer is the BEARER, and the +1/+1 counter
        // lands on the CHOSEN target creature's own CounterCollection
        // (CR 122.1 / 613.1f), never the exiled imprinted card.
        var denizen = new Creature("Denizen Stub", "1G", 2, 2);
        _game.Place(alice, denizen, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A separate creature on the battlefield to receive the targeted counter.
        var ally = new Creature("Ally Bear", "1G", 2, 2);
        ally.ChangeController(alice);
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);
        ally.ActiveEffects = effects;

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Denizen Stub", "{2}: Put a +1/+1 counter on target creature.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), denizen);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's targeted counter ability");
        var counterAbility = granted[0];
        counterAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        counterAbility.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("2"));
        counterAbility.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target creature"),
            "a targeted counter requires a 1..1 target-creature request");

        // Resolving with the ALLY chosen puts the +1/+1 counter on the ALLY,
        // not the bearer and not the exiled card.
        counterAbility.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });
        var allyCountersBefore = ally.Counters.Count(CounterType.PlusOnePlusOne);
        var bearerCountersBefore = bearer.Counters.Count(CounterType.PlusOnePlusOne);
        var denizenCountersBefore = denizen.Counters.Count(CounterType.PlusOnePlusOne);
        foreach (var effect in counterAbility.Effects) effect.Execute();
        ally.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(allyCountersBefore + 1,
            "the re-homed targeted counter ability puts the counter on the CHOSEN creature");
        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(bearerCountersBefore,
            "the bearer (mere source) does not receive the counter — only the chosen target");
        denizen.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(denizenCountersBefore,
            "the exiled imprinted card never receives the counter");
    }

    [Fact]
    public void Grant_NonMana_SelfCounter_RehomesCounterPlacementToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability puts a +1/+1 counter on itself:
        // "{2}: Put a +1/+1 counter on this creature." (e.g. a card with a
        // self-growth ability — a common self-source bespoke shape).
        var grower = new Creature("Grower Stub", "1G", 1, 1);
        _game.Place(alice, grower, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Grower Stub", "{2}: Put a +1/+1 counter on this creature.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), grower);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's self-counter ability");
        var counterAbility = granted[0];
        counterAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        counterAbility.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("2"));
        counterAbility.TargetRequests.Should().BeEmpty(
            "\"put a +1/+1 counter on this creature\" targets nothing — the bearer is fixed");

        // Activating it puts a +1/+1 counter on the BEARER (not the exiled card).
        var bearerCountersBefore = bearer.Counters.Count(CounterType.PlusOnePlusOne);
        var growerCountersBefore = grower.Counters.Count(CounterType.PlusOnePlusOne);
        foreach (var effect in counterAbility.Effects) effect.Execute();
        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(bearerCountersBefore + 1,
            "the re-homed self-counter ability puts the counter on the BEARER");
        grower.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(growerCountersBefore,
            "the exiled imprinted card never receives the counter");
    }

    [Fact]
    public void Grant_NonMana_RegenerateSelf_RehomesRegenerationShieldToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability regenerates itself:
        // "{B}: Regenerate this creature." (River Boa, Drudge Skeletons, Wall of
        // Bone, Twisted Abomination, Lotleth Troll — a very common real shape).
        // Sound to re-home: a regeneration shield (CR 701.18) is a self-source
        // replacement that protects the BEARER, never the exiled card.
        var boa = new Creature("Boa Stub", "1G", 1, 1);
        _game.Place(alice, boa, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Boa Stub", "{B}: Regenerate this creature.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), boa);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's regenerate-self ability");
        var regenAbility = granted[0];
        regenAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        regenAbility.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("B"));
        regenAbility.TargetRequests.Should().BeEmpty(
            "\"regenerate this creature\" targets nothing — the bearer is fixed");

        // Activating it creates a regeneration shield on the BEARER, not the
        // exiled card (CR 701.18 / 701.15a).
        var bearerShieldsBefore = bearer.RegenerationShieldCount;
        var boaShieldsBefore = boa.RegenerationShieldCount;
        foreach (var effect in regenAbility.Effects) effect.Execute();
        bearer.RegenerationShieldCount.Should().Be(bearerShieldsBefore + 1,
            "the re-homed regenerate-self ability shields the BEARER");
        boa.RegenerationShieldCount.Should().Be(boaShieldsBefore,
            "the exiled imprinted card never receives the shield");
    }

    [Fact]
    public void Grant_NonMana_DrawACard_RehomesDrawToBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability draws a card:
        // "{2}, {T}: Draw a card." (Arcanis-style card-advantage engine — a
        // common self-source draw shape). Re-homing is sound: a draw references
        // the BEARER-CONTROLLER's own library/hand (Fx.DrawCards), never the
        // exiled card (CR 121 / 613.1f).
        var looter = new Creature("Looter Stub", "2U", 1, 1);
        _game.Place(alice, looter, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // Put a card on top of Alice's library so the granted draw has something
        // to draw.
        var topCard = new Card("Top Card", "");
        _game.Place(alice, topCard, ZoneType.Library);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Looter Stub", "{2}, {T}: Draw a card.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), looter);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's draw-a-card ability");
        var drawAbility = granted[0];
        drawAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        drawAbility.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("2"));
        drawAbility.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        drawAbility.TargetRequests.Should().BeEmpty(
            "\"draw a card\" targets nothing — the controller's library is fixed");

        // Activating it draws into the BEARER-CONTROLLER's hand.
        var handBefore = alice.Zones.Hand.GetCards().Count();
        foreach (var effect in drawAbility.Effects) effect.Execute();
        alice.Zones.Hand.GetCards().Count().Should().Be(handBefore + 1,
            "the re-homed draw-a-card ability draws for the bearer's controller");
        alice.Zones.Hand.GetCards().Should().Contain(topCard,
            "the top card of the controller's library is drawn");
    }

    [Fact]
    public void Grant_NonMana_DrawNCards_RehomesMultiDrawToBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var engine = new Creature("Engine Stub", "3U", 1, 1);
        _game.Place(alice, engine, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        for (var i = 0; i < 3; i++)
        {
            var c = new Card($"Lib {i}", "");
            _game.Place(alice, c, ZoneType.Library);
        }

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Engine Stub", "{4}: Draw two cards.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), engine);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's draw-two-cards ability");
        var drawAbility = granted[0];

        var handBefore = alice.Zones.Hand.GetCards().Count();
        foreach (var effect in drawAbility.Effects) effect.Execute();
        alice.Zones.Hand.GetCards().Count().Should().Be(handBefore + 2,
            "the re-homed \"draw two cards\" ability draws two for the bearer's controller");
    }

    [Fact]
    public void Grant_NonMana_TargetPlayerDraw_RehomesDrawToChosenPlayer()
    {
        // oracle-activated-shape-target-player-draws-card: the
        // OracleActivatedAbilityBinder now reconstructs the TARGETED-player draw
        // shape "{cost}: Target player draws a card." (Endbringer's
        // "{C}, {T}: Target player draws a card."). Unlike self-draw the CHOSEN
        // player draws — re-homing is sound because a draw references the chosen
        // player's OWN library (Fx.DrawCards on ChosenTargets), never the exiled
        // card (CR 121 / 613.1f). The BEARER is only the source / cost-payer.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: "{T}: Target player draws a card."
        var sage = new Creature("Sage Stub", "2U", 1, 1);
        _game.Place(alice, sage, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // Put a card on top of BOB's library — the chosen player draws from
        // their OWN library, not the controller's.
        var bobsTop = new Card("Bob's Top", "");
        _game.Place(bob, bobsTop, ZoneType.Library);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Sage Stub", "{T}: Target player draws a card.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), sage);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's target-player-draw ability");
        var drawAbility = granted[0];
        drawAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        drawAbility.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        drawAbility.TargetRequests.Should().ContainSingle(
            t => t.Description.Contains("target player"),
            "\"target player draws a card\" requests a single target player");

        // Choosing BOB and resolving draws into BOB's hand, not Alice's.
        drawAbility.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bob } });
        var bobHandBefore = bob.Zones.Hand.GetCards().Count();
        var aliceHandBefore = alice.Zones.Hand.GetCards().Count();
        foreach (var effect in drawAbility.Effects) effect.Execute();
        bob.Zones.Hand.GetCards().Count().Should().Be(bobHandBefore + 1,
            "the re-homed target-player draw draws for the CHOSEN player");
        bob.Zones.Hand.GetCards().Should().Contain(bobsTop,
            "the chosen player draws from their OWN library");
        alice.Zones.Hand.GetCards().Count().Should().Be(aliceHandBefore,
            "the controller does not draw — only the chosen target player does");
    }

    [Fact]
    public void Grant_NonMana_TargetPlayerDrawN_RehomesMultiDrawToChosenPlayer()
    {
        // The N-card variant: "{cost}: Target player draws N cards."
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var sage = new Creature("Sage Stub", "3U", 1, 1);
        _game.Place(alice, sage, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        for (var i = 0; i < 3; i++)
        {
            var c = new Card($"Bob Lib {i}", "");
            _game.Place(bob, c, ZoneType.Library);
        }

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Sage Stub", "{2}, {T}: Target player draws two cards.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), sage);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's target-player-draw-two ability");
        var drawAbility = granted[0];
        drawAbility.Costs.OfType<ManaCostCost>().Should().ContainSingle(c => c.Description.Contains("2"));

        drawAbility.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bob } });
        var bobHandBefore = bob.Zones.Hand.GetCards().Count();
        foreach (var effect in drawAbility.Effects) effect.Execute();
        bob.Zones.Hand.GetCards().Count().Should().Be(bobHandBefore + 2,
            "the re-homed \"target player draws two cards\" ability draws two for the chosen player");
    }

    [Fact]
    public void Grant_NonMana_GainLife_RehomesLifeGainToBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability gains life:
        // "{T}: You gain 1 life." (a common self-source lifegain shape — e.g.
        // a cleric/soul-warden style {T}: gain payoff). Re-homing is sound: a
        // lifegain references the BEARER-CONTROLLER's own life total
        // (Fx.GainLife), never the exiled card — there is no "this creature" /
        // source reference at all, so it is as sound a re-home as draw
        // (CR 119.3 / 613.1f).
        var cleric = new Creature("Cleric Stub", "1W", 1, 1);
        _game.Place(alice, cleric, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Cleric Stub", "{T}: You gain 1 life.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), cleric);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's gain-life ability");
        var gainAbility = granted[0];
        gainAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        gainAbility.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        gainAbility.TargetRequests.Should().BeEmpty(
            "\"you gain N life\" targets nothing — the controller's life is fixed");

        // Activating it gains life for the BEARER-CONTROLLER.
        var lifeBefore = alice.LifeTotal;
        foreach (var effect in gainAbility.Effects) effect.Execute();
        alice.LifeTotal.Should().Be(lifeBefore + 1,
            "the re-homed gain-life ability gains life for the bearer's controller");
    }

    [Fact]
    public void Grant_NonMana_GainNLife_RehomesMultiLifeGainToBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var altar = new Creature("Altar Stub", "2W", 0, 4);
        _game.Place(alice, altar, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Altar Stub", "{2}, {T}: You gain 3 life.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), altar);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's gain-3-life ability");
        var gainAbility = granted[0];
        gainAbility.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("2"));

        var lifeBefore = alice.LifeTotal;
        foreach (var effect in gainAbility.Effects) effect.Execute();
        alice.LifeTotal.Should().Be(lifeBefore + 3,
            "the re-homed \"you gain 3 life\" ability gains 3 for the bearer's controller");
    }

    /// <summary>Resolve a granted ability's effects through a live
    /// <see cref="ResolutionContext"/> carrying a <see cref="Majik.Core.Game.GameContext"/>
    /// so a controller-scoped each-opponent group effect can enumerate the live
    /// opponent set off <c>ctx.Game.AllPlayers</c> (CR 109.5 / 608.2).</summary>
    private void ResolveGrantedWithGame(
        ActivatedAbility ability, Player controller, params Player[] allPlayers)
    {
        var ctx = new ResolutionContext(
            Controller: controller,
            Agent: null,
            Game: new Majik.Core.Game.GameContext(
                controller, allPlayers, controller, 1,
                Majik.Core.StateMachine.StepStateType.PreCombatMain,
                _game.Services.Stack),
            ChosenTargets: System.Array.Empty<IReadOnlyList<object>>());
        foreach (var effect in ability.Effects)
            effect.ExecuteAsync(ctx).AsTask().GetAwaiter().GetResult();
    }

    [Fact]
    public void Grant_NonMana_LoseLifeEachOpponent_RehomesDrainToBearersControllerOpponents()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability drains each opponent (Archers'
        // Parapet's "{1}{B}, {T}: Each opponent loses 1 life."). Re-homing is
        // sound: the drain references the BEARER's CONTROLLER's OPPONENTS, read
        // off the live game at resolution (CR 109.5 / 608.2), never the exiled
        // imprinted card — there is no "this creature" / source reference at all,
        // so it is as sound a re-home as gain-life (CR 119.3 / 613.1f).
        var wall = new Creature("Parapet Stub", "1G", 0, 5);
        _game.Place(alice, wall, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Parapet Stub", "{1}{B}, {T}: Each opponent loses 1 life.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), wall);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's each-opponent drain ability");
        var drain = granted[0];
        drain.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        drain.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        drain.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("B"),
                "the {1}{B} mana cost is folded into a single ManaCostCost");
        drain.TargetRequests.Should().BeEmpty(
            "an each-opponent group effect (CR 608.2) announces no target");

        var aliceBefore = alice.LifeTotal;
        var bobBefore = bob.LifeTotal;
        ResolveGrantedWithGame(drain, alice, alice, bob);

        bob.LifeTotal.Should().Be(bobBefore - 1,
            "the bearer's controller's opponent loses 1 life (CR 109.5)");
        alice.LifeTotal.Should().Be(aliceBefore,
            "the controller is not an opponent and is untouched");
    }

    [Fact]
    public void Grant_NonMana_LoseLifeEachOpponent_DrainsEveryOpponent_NotJustOne()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var carol = _game.Carol;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Engine Rat's "{5}{B}: Each opponent loses 2 life." — a pure mana-cost
        // (no {T}) each-opponent drain. Multi-opponent table: EVERY opponent of
        // the bearer's controller loses 2 (CR 109.5), and the controller does
        // not (it is not its own opponent).
        var rat = new Creature("Rat Stub", "B", 1, 1);
        _game.Place(alice, rat, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Rat Stub", "{5}{B}: Each opponent loses 2 life.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), rat);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's each-opponent drain ability");
        var drain = granted[0];
        drain.Costs.OfType<AdditionalCost>()
            .Should().NotContain(c => c.CostType == AdditionalCostType.Tap,
                "Engine Rat's drain has no {T} in its cost");

        ResolveGrantedWithGame(drain, alice, alice, bob, carol);

        bob.LifeTotal.Should().Be(18, "each opponent loses 2 life");
        carol.LifeTotal.Should().Be(18, "EVERY opponent is drained, not just one");
        alice.LifeTotal.Should().Be(20, "the controller is not an opponent");
    }

    [Fact]
    public void Grant_NonMana_ScrySelf_RehomesScryToBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability is a tap-cost scry:
        // "{T}: Scry 2." (a common self-source library-smoothing shape — a
        // {T}: Scry payoff). Re-homing is sound: scry references the
        // BEARER-CONTROLLER's own library (Fx.Scry), never the exiled card —
        // there is no "this creature" / source reference at all, so it is as
        // sound a re-home as draw / gain-life (CR 701.20 / 613.1f). The agent
        // decision is read off the live ResolutionContext (PR #2696's
        // declarative scry_self verb), so no source-card identity is captured.
        var seer = new Creature("Seer Stub", "1U", 1, 1);
        _game.Place(alice, seer, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Seer Stub", "{T}: Scry 2.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), seer);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's scry ability");
        var scryAbility = granted[0];
        scryAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        scryAbility.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        scryAbility.TargetRequests.Should().BeEmpty(
            "\"scry N\" targets nothing — the controller looks at their own library");

        // Set up Alice's library top: A (top), B, C (bottom). The scry-2 with
        // the no-agent default (ResolutionContext.Legacy → all-to-bottom)
        // sends the top 2 (A, B) to the bottom; remaining order is C, A, B.
        var cardA = new Land("Scry A") { Owner = alice };
        var cardB = new Land("Scry B") { Owner = alice };
        var cardC = new Land("Scry C") { Owner = alice };
        _game.Place(alice, cardA, ZoneType.Library);
        _game.Place(alice, cardB, ZoneType.Library);
        _game.Place(alice, cardC, ZoneType.Library);

        foreach (var effect in scryAbility.Effects) effect.Execute();

        var library = alice.Zones.Library.GetCards().ToList();
        library[0].Should().BeSameAs(cardC,
            "the re-homed scry sent the top two cards to the bottom for the bearer's controller");
        library[1].Should().BeSameAs(cardA);
        library[2].Should().BeSameAs(cardB);
    }

    [Fact]
    public void Grant_NonMana_SurveilSelf_RehomesSurveilToBearerController()
    {
        // agatha-oracle-shape-mill-or-surveil-tap-cost: the
        // OracleActivatedAbilityBinder now reconstructs the self-surveil shape
        // "{cost}: Surveil N." (Sinister Starfish "{T}: Surveil 1."). Re-homing is
        // sound: surveil references the BEARER-CONTROLLER's own library (CR 701.42
        // / 613.1f), never the exiled card. With no agent registered the default
        // is all-peeked-to-graveyard (matches CardDefRuntime.BuildSurveilSelfEffect).
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: "{T}: Surveil 1."
        var starfish = new Creature("Starfish Stub", "1B", 0, 3);
        _game.Place(alice, starfish, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A card on top of Alice's library for the granted surveil to look at.
        var topCard = new Card("Top Card", "");
        _game.Place(alice, topCard, ZoneType.Library);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Starfish Stub", "{T}: Surveil 1.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), starfish);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's surveil ability");
        var surveilAbility = granted[0];
        surveilAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        surveilAbility.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        surveilAbility.TargetRequests.Should().BeEmpty(
            "\"surveil N\" targets nothing — the controller's own library");

        // Activating it surveils the BEARER-CONTROLLER's library. With no agent
        // the default sends the peeked card to the graveyard.
        var gyBefore = alice.Zones.Graveyard.GetCards().Count();
        foreach (var effect in surveilAbility.Effects) effect.Execute();
        alice.Zones.Graveyard.GetCards().Should().Contain(topCard,
            "the no-agent surveil default puts the peeked card into the controller's graveyard");
        alice.Zones.Graveyard.GetCards().Count().Should().Be(gyBefore + 1,
            "exactly one card was surveiled to the graveyard");
    }

    [Fact]
    public void Grant_NonMana_MillSelf_RehomesMillToBearerController()
    {
        // agatha-oracle-shape-mill-or-surveil-tap-cost: the
        // OracleActivatedAbilityBinder now reconstructs the self-mill shape
        // "{cost}: Mill N." (Excavated Wall "{1}, {T}: Mill a card."). Re-homing is
        // sound: mill references the BEARER-CONTROLLER's own library (CR 701.13 /
        // 613.1f), never the exiled card — no agent decision needed.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: "{1}, {T}: Mill a card."
        var wall = new Creature("Wall Stub", "1", 0, 4);
        _game.Place(alice, wall, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var topCard = new Card("Top Card", "");
        _game.Place(alice, topCard, ZoneType.Library);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Wall Stub", "{1}, {T}: Mill a card.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), wall);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's mill ability");
        var millAbility = granted[0];
        millAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        millAbility.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("1"));
        millAbility.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        millAbility.TargetRequests.Should().BeEmpty(
            "\"mill N\" targets nothing — the controller's own library");

        // Activating it mills the BEARER-CONTROLLER's library.
        foreach (var effect in millAbility.Effects) effect.Execute();
        alice.Zones.Graveyard.GetCards().Should().Contain(topCard,
            "the re-homed mill puts the top of the controller's library into their graveyard");
    }

    [Fact]
    public void Grant_NonMana_TargetPlayerMill_RehomesMillToChosenPlayer()
    {
        // agatha-oracle-shape-mill-or-surveil-tap-cost: the
        // OracleActivatedAbilityBinder now reconstructs the TARGETED-player mill
        // shape "{cost}: Target player mills N." The CHOSEN player mills — re-homing
        // is sound because mill references the chosen player's OWN library (Fx.Mill
        // on ChosenTargets, CR 701.13 / 613.1f), never the exiled card. The BEARER
        // is only the source / cost-payer.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var grinder = new Creature("Grinder Stub", "1U", 1, 1);
        _game.Place(alice, grinder, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // Two cards on top of BOB's library — the chosen player mills from their
        // OWN library, not the controller's.
        var bobsTop = new Card("Bob's Top", "");
        _game.Place(bob, bobsTop, ZoneType.Library);
        var bobsSecond = new Card("Bob's Second", "");
        _game.Place(bob, bobsSecond, ZoneType.Library);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Grinder Stub", "{T}: Target player mills two cards.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), grinder);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's target-player-mill ability");
        var millAbility = granted[0];
        millAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        millAbility.TargetRequests.Should().ContainSingle(
            t => t.Description.Contains("target player"),
            "\"target player mills N\" requests a single target player");

        // Choosing BOB and resolving mills BOB's library, not Alice's.
        millAbility.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bob } });
        var aliceGyBefore = alice.Zones.Graveyard.GetCards().Count();
        foreach (var effect in millAbility.Effects) effect.Execute();
        bob.Zones.Graveyard.GetCards().Should().Contain(new[] { bobsTop, bobsSecond },
            "the re-homed target-player mill mills the CHOSEN player's own library");
        alice.Zones.Graveyard.GetCards().Count().Should().Be(aliceGyBefore,
            "the controller's library is untouched — only the chosen target player mills");
    }

    [Fact]
    public void Grant_NonMana_TutorToHand_RehomesSearchToBearerController()
    {
        // agatha-oracle-shape-tutor-to-hand: the OracleActivatedAbilityBinder now
        // reconstructs the library-tutor-to-hand shape "{cost}: Search your
        // library for a <type> card, reveal it, put it into your hand, then
        // shuffle." (a common self-source tutor leg — Fauna Shaman's creature
        // tutor, the search-land/equipment family). Re-homing is sound: the search
        // operates on the BEARER-CONTROLLER's OWN library (CR 701.19a / 701.20a /
        // 613.1f), never the exiled card — there is no "this creature" / source
        // reference at all. With no agent the deterministic first-match is taken.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability tutors a creature card to hand:
        // "{1}{G}, {T}: Search your library for a creature card, reveal it, put it
        // into your hand, then shuffle."
        var sage = new Creature("Sage Stub", "1G", 2, 2);
        _game.Place(alice, sage, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // Library: one creature card (the legal tutor target) + one non-creature
        // card (must be ignored by the type filter).
        var beast = new Creature("Tutored Beast", "3G", 3, 3);
        _game.Place(alice, beast, ZoneType.Library);
        var bolt = new Card("Some Spell", "");
        _game.Place(alice, bolt, ZoneType.Library);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Sage Stub",
                "{1}{G}, {T}: Search your library for a creature card, reveal it, "
                + "put it into your hand, then shuffle.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), sage);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's tutor-to-hand ability");
        var tutorAbility = granted[0];
        tutorAbility.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        tutorAbility.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("1") && c.Description.Contains("G"));
        tutorAbility.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        tutorAbility.TargetRequests.Should().BeEmpty(
            "a library search is a hidden choice (CR 115.1a), not a chosen target");

        // Activating it searches the BEARER-CONTROLLER's library, moves the only
        // matching (creature) card to their hand, and shuffles. With no agent the
        // deterministic first-match (the creature card) is taken.
        foreach (var effect in tutorAbility.Effects) effect.Execute();
        alice.Zones.Hand.GetCards().Should().Contain(beast,
            "the re-homed tutor puts the matching creature card into the controller's hand");
        alice.Zones.Hand.GetCards().Should().NotContain(bolt,
            "the type filter excludes the non-creature card");
        alice.Zones.Library.GetCards().Should().NotContain(beast,
            "the tutored card left the library");
        alice.Zones.Library.GetCards().Should().Contain(bolt,
            "the non-matching card stays in the library");
    }

    [Fact]
    public void Grant_NonMana_TutorToHand_AnyCard_RehomesSearchToBearerController()
    {
        // The bare "card" (no type filter) form: "{2}, {T}: Search your library
        // for a card, put it into your hand, then shuffle." Any card qualifies.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var sage = new Creature("Sage Stub", "2", 1, 1);
        _game.Place(alice, sage, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var anyCard = new Card("Any Card", "");
        _game.Place(alice, anyCard, ZoneType.Library);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Sage Stub",
                "{2}, {T}: Search your library for a card, put it into your hand, "
                + "then shuffle.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), sage);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's bare-card tutor-to-hand ability");
        var tutorAbility = granted[0];
        tutorAbility.TargetRequests.Should().BeEmpty();

        foreach (var effect in tutorAbility.Effects) effect.Execute();
        alice.Zones.Hand.GetCards().Should().Contain(anyCard,
            "the bare-card tutor puts any card into the controller's hand");
    }

    [Fact]
    public void Grant_NonMana_Fight_RehomesFightToBearerAndChosenTarget()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability fights another creature:
        // "{2}{G}, {T}: This creature fights target creature." (a self-source
        // fight payoff — a common bespoke shape on green creatures). Re-homing is
        // sound: the SOURCE of the fight is the BEARER (it deals + takes the fight
        // damage), never the exiled card; only an open "target creature" filter is
        // reconstructed (CR 701.12 / 613.1f).
        var fighter = new Creature("Fighter Stub", "2G", 3, 3);
        _game.Place(alice, fighter, ZoneType.Graveyard);

        // SeatedBearer is a base-2/2 Counter Bear with a +1/+1 counter ⇒ 3/3.
        var bearer = SeatedBearer(alice, effects, zones);

        // An opposing creature for the bearer to fight.
        var enemy = new Creature("Enemy Bear", "1G", 2, 2);
        enemy.ChangeController(bob);
        _game.Place(bob, enemy, ZoneType.Library);
        zones.MoveCard(enemy, ZoneType.Library, ZoneType.Battlefield, bob);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Fighter Stub", "{2}{G}, {T}: This creature fights target creature.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), fighter);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's fight ability");
        var fight = granted[0];
        fight.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        fight.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("G"));
        fight.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        fight.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target creature"));

        // Resolving the fight: the BEARER (3/3) and the chosen enemy (2/2) each
        // deal their power to the other (CR 701.12a). The exiled imprinted card is
        // untouched.
        fight.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { enemy } });
        foreach (var effect in fight.Effects) effect.Execute();

        enemy.Damage.Should().Be(3,
            "the BEARER deals its power (3) to the chosen creature in the fight");
        bearer.Damage.Should().Be(2,
            "the chosen creature deals its power (2) back to the BEARER (CR 701.12a)");
        fighter.Damage.Should().Be(0,
            "the exiled imprinted card never participates in the fight");
    }

    [Fact]
    public void Grant_NonMana_TapTarget_RehomesTapToBearerAndChosenCreature()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability taps another creature:
        // "{W}, {T}: Tap target creature." (Master Decoy / Goldmeadow Harrier).
        // Re-homing is sound: the BEARER is only the source / cost-payer (its own
        // {T} cost taps it); the effect taps the CHOSEN target creature via
        // Fx.Tap (CR 701.21a), never the exiled imprinted card — the verb has no
        // "this creature" / source reference at all, so re-homing is a clean
        // controller-scoped tap of a chosen permanent.
        var tapper = new Creature("Decoy Stub", "1W", 1, 2);
        _game.Place(alice, tapper, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // An opposing UNTAPPED creature for the bearer to tap.
        var enemy = new Creature("Enemy Bear", "1G", 2, 2);
        enemy.ChangeController(bob);
        _game.Place(bob, enemy, ZoneType.Library);
        zones.MoveCard(enemy, ZoneType.Library, ZoneType.Battlefield, bob);
        enemy.IsTapped.Should().BeFalse("the chosen creature starts untapped");

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Decoy Stub", "{W}, {T}: Tap target creature.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), tapper);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's tap-target ability");
        var tap = granted[0];
        tap.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        tap.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("W"));
        tap.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        tap.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target creature"));

        // Resolving with the enemy chosen taps the ENEMY, not the bearer and not
        // the exiled card.
        tap.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { enemy } });
        foreach (var effect in tap.Effects) effect.Execute();

        enemy.IsTapped.Should().BeTrue(
            "the re-homed tap-target ability taps the CHOSEN creature (CR 701.21a)");
        bearer.IsTapped.Should().BeFalse(
            "the bearer (mere source) is not tapped by the effect — only its {T} cost taps it");
        tapper.IsTapped.Should().BeFalse(
            "the exiled imprinted card is never touched by the granted ability");
    }

    [Fact]
    public void Grant_NonMana_ReturnToHandTarget_RehomesBounceToBearerAndChosensOwner()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability bounces a chosen permanent:
        // "{U}{U}{U}, {T}: Return target permanent to its owner's hand." (Temporal
        // Adept). Re-homing is sound: the BEARER is only the source / cost-payer
        // (its own {T} cost taps it); the effect returns the CHOSEN target to ITS
        // OWNER's hand via Fx.BounceToHand (CR 701.20) — never the exiled imprinted
        // card and never the bearer (the verb has no "this creature" / source
        // reference, and bounces to the TARGET's owner, not the bearer's
        // controller).
        var adept = new Creature("Adept Stub", "1UU", 1, 1);
        _game.Place(alice, adept, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // An opposing creature for the bearer to bounce — owned by Bob, so it must
        // return to BOB's hand, not Alice's (the bearer's controller).
        var enemy = new Creature("Enemy Bear", "1G", 2, 2);
        enemy.ChangeController(bob);
        _game.Place(bob, enemy, ZoneType.Library);
        zones.MoveCard(enemy, ZoneType.Library, ZoneType.Battlefield, bob);
        enemy.Zone.Should().Be(ZoneType.Battlefield, "the chosen target starts on the battlefield");

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Adept Stub",
                "{U}{U}{U}, {T}: Return target permanent to its owner's hand.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), adept);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's return-to-hand ability");
        var bounce = granted[0];
        bounce.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        bounce.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("U"));
        bounce.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");
        bounce.TargetRequests.Should().ContainSingle(t => t.Description.Contains("target permanent"));

        // Resolving with the enemy chosen returns the ENEMY to BOB's hand, not the
        // bearer, not the exiled card, and not Alice's hand.
        bounce.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { enemy } });
        foreach (var effect in bounce.Effects) effect.Execute();

        enemy.Zone.Should().Be(ZoneType.Hand,
            "the re-homed return-to-hand ability bounces the CHOSEN permanent (CR 701.20)");
        bob.Zones.Hand.GetCards().Should().Contain(enemy,
            "the bounce lands in the TARGET's OWNER's hand (Bob), not the bearer's controller's");
        alice.Zones.Hand.GetCards().Should().NotContain(enemy,
            "the bounce does not go to the bearer's controller's hand");
        bearer.Zone.Should().Be(ZoneType.Battlefield,
            "the bearer (mere source) is not bounced — only its {T} cost taps it");
        adept.Zone.Should().Be(ZoneType.Exile,
            "the exiled imprinted card is never touched by the granted ability");
    }

    [Fact]
    public void Grant_NonMana_ReturnFromGraveyardToHand_RehomesGyScopeToBearersController()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature whose only ability returns a card from the
        // controller's OWN graveyard to hand:
        // "{2}{G}, {T}: Return target enchantment card from your graveyard to
        // your hand." (Dowsing Shaman). Re-homing is sound: the BEARER is only
        // the source / cost-payer (its own {T} cost taps it); the "your
        // graveyard" scope reads the BEARER's CONTROLLER's graveyard (CR 109.5 /
        // 400.7 — "your" = the ability's controller), never the exiled imprinted
        // card's graveyard, and the chosen card returns to that controller's hand
        // via Fx.ReturnFromGraveyardToHand (CR 701.20).
        var shaman = new Creature("Dowser Stub", "4G", 3, 4);
        _game.Place(alice, shaman, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A matching enchantment card in ALICE's (the bearer's controller's)
        // graveyard — the only sound recursion target.
        var aura = new Enchantment("Spirit Loop", "1W");
        _game.Place(alice, aura, ZoneType.Graveyard);

        // A matching enchantment in BOB's graveyard — must NOT be a candidate,
        // because "your graveyard" scopes to the ability's controller (Alice).
        var enemyAura = new Enchantment("Enemy Loop", "1B");
        _game.Place(bob, enemyAura, ZoneType.Graveyard);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Dowser Stub",
                "{2}{G}, {T}: Return target enchantment card from your graveyard to your hand.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), shaman);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's graveyard-recursion ability");
        var recur = granted[0];
        recur.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card");
        recur.Costs.OfType<ManaCostCost>()
            .Should().ContainSingle(c => c.Description.Contains("G"));
        recur.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER");

        var req = recur.TargetRequests.Should().ContainSingle().Subject;
        req.Description.Should().Contain("graveyard");

        // The candidate gatherer scopes to the BEARER's controller's graveyard,
        // filtered to enchantment cards — Alice's aura is a candidate, Bob's is
        // NOT (CR 109.5 "your graveyard"), and a non-enchantment is excluded.
        var ctx = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice, bob },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: _game.Services.Stack);
        var candidates = req.CandidateGatherer!(ctx);
        candidates.Should().Contain(aura,
            "the matching enchantment in the BEARER's controller's graveyard is a candidate");
        candidates.Should().NotContain(enemyAura,
            "'your graveyard' scopes to the ability's controller, not the opponent");
        candidates.Should().NotContain((object)shaman,
            "a non-enchantment card in the graveyard is excluded by the printed filter");

        // Resolving with Alice's aura chosen returns it to ALICE's hand.
        recur.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { aura } });
        foreach (var effect in recur.Effects) effect.Execute();

        aura.Zone.Should().Be(ZoneType.Hand,
            "the re-homed ability returns the CHOSEN graveyard card to hand (CR 701.20)");
        alice.Zones.Hand.GetCards().Should().Contain(aura,
            "the card returns to the BEARER's controller's hand");
        alice.Zones.Graveyard.GetCards().Should().NotContain(aura,
            "the card left the graveyard");
        shaman.Zone.Should().Be(ZoneType.Exile,
            "the exiled imprinted card is never touched by the granted ability");
    }

    [Fact]
    public void Grant_NonMana_UnparseableBespokeAbility_GrantsNothing()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A creature whose only ability is a bespoke, NON-reconstructable one:
        // a tutor whose TYPED sub-filter ("Goblin card") is not a plain
        // card-type test — outside the open Equipment/land/basic-land
        // library-tutor shapes the binder reconstructs (a kindred sub-filter is
        // rejected by the search-to-battlefield candidate filter). Plus an
        // "Activate only" rider on a pump (must be skipped too — sound, not
        // broken) and an unmodellable-cost ({E}{E}) pinger.
        var bespoke = new Creature("Bespoke Stub", "2GG", 3, 3);
        _game.Place(alice, bespoke, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Bespoke Stub",
                "{2}, {T}: Search your library for a Goblin card, put it onto "
                + "the battlefield, then shuffle.\n"
                + "{G}: This creature gets +2/+2 until end of turn. Activate only as a sorcery.\n"
                + "{E}{E}: This creature deals 2 damage to any target.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), bespoke);

        GrantedActivated(bearer).Should().BeEmpty(
            "no broken ability is emitted for bespoke / ridered / unmodellable-cost shapes; "
            + "the binder skips what it cannot soundly rebuild");
    }

    // -----------------------------------------------------------------------
    // CR 702.49 — imprint LINKAGE (ExiledWith back-link) + leave-the-battlefield
    // DETACH. An imprinted card is linked to the Cauldron instance it was exiled
    // with so a client can render it UNDER the Cauldron; when the Cauldron leaves
    // the battlefield the card STAYS in exile (does NOT return) but loses the
    // link (plain exile). A fresh Cauldron never grants the first's exiles.
    // -----------------------------------------------------------------------

    [Fact]
    public void Imprint_LinksExiledCreatureToThatCauldronInstance()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var manaDork = new Creature("Llanowar Stub", "G", 1, 1);
        _game.Place(alice, manaDork, ZoneType.Graveyard);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Llanowar Stub", "{T}: Add {G}.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        cauldron.CardsExiledWithThis.Should().BeEmpty("nothing is exiled with it yet");

        Resolve(TapAbility(cauldron), manaDork);

        cauldron.CardsExiledWithThis.Should().Contain(manaDork,
            "the imprinted creature is exiled with THIS Cauldron (CR 607.2a)");
        cauldron.ImprintedCards.Should().Contain(manaDork);
    }

    [Fact]
    public void CauldronLeavesBattlefield_ImprintsDetach_StayInExileWithNullLink()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var manaDork = new Creature("Llanowar Stub", "G", 1, 1);
        _game.Place(alice, manaDork, ZoneType.Graveyard);

        // A bearer with a +1/+1 counter so the grant is observably active.
        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);
        _game.Place(alice, bearer, ZoneType.Library);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, alice);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Llanowar Stub", "{T}: Add {G}.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);
        Resolve(TapAbility(cauldron), manaDork);

        // Sanity: linked + granted while the Cauldron is on the battlefield.
        cauldron.CardsExiledWithThis.Should().Contain(manaDork);
        manaDork.Zone.Should().Be(ZoneType.Exile);
        bearer.Abilities.OfType<IManaAbility>().Where(ProducesGreen).Should().NotBeEmpty();

        // Cauldron leaves play.
        zones.MoveCard(cauldron, ZoneType.Battlefield, ZoneType.Graveyard, alice);
        effects.Prune();

        // The imprinted card STAYS in exile — it does NOT return.
        manaDork.Zone.Should().Be(ZoneType.Exile,
            "the imprinted card stays in exile when the Cauldron leaves — it does not return");
        alice.Zones.Exile.GetCards().Should().Contain(manaDork);
        // …but it is now PLAIN exile — the Cauldron that left is a new object.
        cauldron.CardsExiledWithThis.Should().BeEmpty(
            "the link was the departed object's (CR 400.7, 607.2a)");
        // …and the Cauldron's own imprint list is cleared.
        cauldron.ImprintedCards.Should().BeEmpty("the Cauldron's imprint state is reset on leave");
        // …and the grant is gone.
        bearer.Abilities.OfType<IManaAbility>().Where(ProducesGreen).Should().BeEmpty(
            "with the Cauldron gone the granted ability is lost (CR 613.6e)");
    }

    [Fact]
    public void SecondCauldron_DoesNotGrantAbilitiesFromAPriorCauldronsExiles()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;
        var oracle = OracleStub(("Llanowar Stub", "{T}: Add {G}."));

        var manaDork = new Creature("Llanowar Stub", "G", 1, 1);
        _game.Place(alice, manaDork, ZoneType.Graveyard);

        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);
        _game.Place(alice, bearer, ZoneType.Library);
        zones.MoveCard(bearer, ZoneType.Library, ZoneType.Battlefield, alice);

        // First Cauldron: imprint the dork, then leave the battlefield.
        var first = GrantingCauldron(alice, effects, bus, oracle);
        _game.Place(alice, first, ZoneType.Library);
        zones.MoveCard(first, ZoneType.Library, ZoneType.Battlefield, alice);
        Resolve(TapAbility(first), manaDork);
        bearer.Abilities.OfType<IManaAbility>().Where(ProducesGreen).Should().NotBeEmpty(
            "first Cauldron grants its own exile's ability");

        zones.MoveCard(first, ZoneType.Battlefield, ZoneType.Graveyard, alice);
        effects.Prune();
        first.CardsExiledWithThis.Should().BeEmpty("the first Cauldron left (CR 400.7)");

        // A NEW Cauldron enters — a different instance with its own empty imprint
        // list. It must NOT grant the dork's ability (the dork was exiled with
        // the FIRST Cauldron, not this one).
        var second = GrantingCauldron(alice, effects, bus, oracle);
        _game.Place(alice, second, ZoneType.Library);
        zones.MoveCard(second, ZoneType.Library, ZoneType.Battlefield, alice);

        second.ImprintedCards.Should().BeEmpty(
            "a fresh Cauldron has its own empty imprint list");
        second.CardsExiledWithThis.Should().NotContain(manaDork,
            "the dork is not linked to the new Cauldron");
        bearer.Abilities.OfType<IManaAbility>().Where(ProducesGreen).Should().BeEmpty(
            "a new Cauldron does NOT grant abilities from a previous Cauldron's exiles");
    }

    // -----------------------------------------------------------------------
    // STAGE 2/3 — PRIMARY grant mechanism: RebindTo the imprinted creature's
    // REAL activated abilities. Where the existing OracleStub tests imprint a
    // synthetic creature with no engine-built abilities (so the oracle-rebuild
    // FALLBACK runs), these tests imprint a creature built through the real
    // data-driven CardDef path, so it carries actual RebindSafe ActivatedAbility
    // objects. The grant re-homes THOSE via RebindTo — covering whatever the
    // card actually has, not just oracle-parseable shapes — and never re-parses.
    // -----------------------------------------------------------------------

    /// <summary>Build a real Creature carrying a data-driven self-pump activated
    /// ability ("{R}: This creature gets +2/+0 until end of turn"). The ability
    /// is RebindSafe because pump_self reads ResolutionContext.Source.</summary>
    private static Creature DataDrivenFirebreather(Player owner)
    {
        var abilityDef = new Majik.Core.CardData.Definitions.ActivatedAbilityDefinition
        {
            Costs = { new Majik.Core.CardData.Definitions.ManaCostDef { Amount = "{R}" } },
            Effects = { new Majik.Core.CardData.Definitions.PumpSelfEffectDef { Power = 2, Toughness = 0 } },
        };
        var def = Majik.Core.CardData.Definitions.CardDef
            .Creature("Real Firebreather", "1R", 2, 2)
            .WithAbility(abilityDef.ToCardDefAbility())
            .Build();
        return (Creature)Majik.Core.CardData.Definitions.CardDefRuntime.Build(def, owner);
    }

    [Fact]
    public async Task Grant_RebindsRealActivatedAbility_OfDataDrivenImprint_ToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL data-driven creature (carries an actual RebindSafe ability).
        var firebreather = DataDrivenFirebreather(alice);
        _game.Place(alice, firebreather, ZoneType.Graveyard);
        // It has a real activated ability sourced on ITSELF before the grant.
        firebreather.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility).RebindSafe.Should().BeTrue();

        var bearer = SeatedBearer(alice, effects, zones);

        // No oracle lookup needed — the grant uses the REAL ability, not text.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), firebreather);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains the imprinted creature's REAL activated ability via RebindTo");
        var pump = granted[0];
        pump.Source.Should().BeSameAs(bearer, "re-homed to the BEARER (CR 707.2)");
        pump.RebindSafe.Should().BeTrue("RebindTo preserves the re-source-safe provenance");

        // Activating it pumps the BEARER (+2/+0), not the exiled card. Resolve
        // through the ability path so ResolutionContext.Source = the rebound
        // ability's own source (the bearer) — the re-source seam that makes the
        // migrated pump_self effect act on the bearer.
        var powerBefore = bearer.GetPower();
        await pump.ResolveAsync(agent: null, game: null);
        bearer.GetPower().Should().Be(powerBefore + 2,
            "the re-homed real ability pumps the BEARER (ResolutionContext.Source = bearer)");
        firebreather.GetPower().Should().Be(2,
            "the exiled imprinted card is untouched");
    }

    // -----------------------------------------------------------------------
    // agatha-mother-of-runes-style-candidate-gatherer-controller-rebind —
    // Mother of Runes' "{T}: Target creature YOU control gains protection …"
    // is re-homed via RebindTo onto an Agatha's-Soul-Cauldron bearer. When the
    // imprinted Mother is OWNED BY THE OPPONENT (Bob) but the bearer is
    // controlled by Alice, the re-homed candidate gatherer must enumerate
    // ALICE's board (the bearer's controller, CR 109.5 / 707.2), NOT Bob's
    // (the exiled card owner's). Before the IRebindableGatherer seam the
    // gatherer captured the exiled card's owner and gathered the wrong board.
    // -----------------------------------------------------------------------

    [Fact]
    public void Grant_RebindsMotherOfRunes_GathererReadsBearerControllersBoard()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Mother of Runes is OWNED BY BOB (the opponent) and sits in his
        // graveyard for the Cauldron to imprint. Its "you control"-scoped
        // ability is RebindSafe, so it flows through the PRIMARY RebindTo path.
        var mother = MotherOfRunesFactory.Create(bob);
        _game.Place(bob, mother, ZoneType.Graveyard);
        mother.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility).RebindSafe.Should().BeTrue();

        // The bearer is ALICE's creature. Each player controls one creature so
        // we can tell whose board the re-homed gatherer reads.
        var bearer = SeatedBearer(alice, effects, zones);

        var aliceAlly = new Creature("Alice Ally", "1G", 2, 2);
        _game.Place(alice, aliceAlly);

        var bobAlly = new Creature("Bob Ally", "1G", 2, 2);
        _game.Place(bob, bobAlly);

        // Alice owns + controls the Cauldron; it imprints Bob's Mother of Runes.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), mother);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains Mother of Runes' protection-grant via RebindTo");
        var grant = granted[0];
        grant.Source.Should().BeSameAs(bearer, "re-homed onto the BEARER (CR 707.2)");

        // The crux: the re-homed "target creature you control" gatherer reads
        // ALICE's board (the bearer's controller), not Bob's (the exiled owner).
        var candidates = grant.TargetRequests.Single().CandidateGatherer!(null!);
        candidates.Should().Contain(bearer,
            "the bearer is a creature its controller (Alice) controls");
        candidates.Should().Contain(aliceAlly,
            "the re-homed gatherer reads the BEARER controller's (Alice's) board");
        candidates.Should().NotContain(bobAlly,
            "the gatherer must NOT read the exiled card owner's (Bob's) board");
        candidates.Should().NotContain(mother,
            "the exiled Mother of Runes (Bob's) is not on the bearer controller's board");
    }

    // -----------------------------------------------------------------------
    // agatha-mother-of-runes-style-candidate-gatherer-controller-rebind —
    // Giver of Runes is Mother of Runes' near-twin: "{T}: ANOTHER target
    // creature YOU control gains protection from colorless or from the color
    // of your choice …". Its "another creature you control" candidate gatherer
    // is CONTROLLER-SCOPED. After the same migration Mother of Runes received,
    // it is built via TargetRequest.ControllerScoped (a re-homeable gatherer,
    // NOT an `owner`-capturing closure), its grant reads ctx.ChosenTargets /
    // ctx.Controller, and the ability is RebindSafe. When the imprinted Giver
    // is OWNED BY THE OPPONENT (Bob) but the bearer is controlled by Alice, the
    // re-homed gatherer must enumerate ALICE's board (the bearer's controller,
    // CR 109.5 / 707.2), excluding the BEARER itself ("another"), NOT Bob's
    // (the exiled card owner's). Before the IRebindableGatherer migration the
    // gatherer captured Bob and Giver fell to the oracle-rebuild fallback,
    // which CANNOT reconstruct a chosen-colour protection grant — so Agatha
    // produced nothing.
    // -----------------------------------------------------------------------

    [Fact]
    public void Grant_RebindsGiverOfRunes_GathererReadsBearerControllersBoard()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Giver of Runes is OWNED BY BOB (the opponent) and sits in his
        // graveyard for the Cauldron to imprint. Its "another creature you
        // control"-scoped ability is RebindSafe, so it flows through the
        // PRIMARY RebindTo path.
        var giver = (Creature)_game.Game.CreateCard(bob, "Giver of Runes");
        _game.Place(bob, giver, ZoneType.Graveyard);
        giver.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility).RebindSafe.Should().BeTrue(
                "the migrated Giver of Runes grant reads ResolutionContext.ChosenTargets/Controller and is RebindSafe");

        // The bearer is ALICE's creature. Each player controls one creature so
        // we can tell whose board the re-homed gatherer reads.
        var bearer = SeatedBearer(alice, effects, zones);

        var aliceAlly = new Creature("Alice Ally", "1G", 2, 2);
        _game.Place(alice, aliceAlly);

        var bobAlly = new Creature("Bob Ally", "1G", 2, 2);
        _game.Place(bob, bobAlly);

        // Alice owns + controls the Cauldron; it imprints Bob's Giver of Runes.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), giver);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains Giver of Runes' protection-grant via RebindTo");
        var grant = granted[0];
        grant.Source.Should().BeSameAs(bearer, "re-homed onto the BEARER (CR 707.2)");

        // The crux: the re-homed "another creature you control" gatherer reads
        // ALICE's board (the bearer's controller), not Bob's (the exiled owner).
        // (The "another" exclusion of the source itself is enforced at
        // resolution via the ctx.Source gate — mirroring Mother of Runes, whose
        // controller-parametric gatherer likewise lists every controller
        // creature; see the resolution test below.)
        var candidates = grant.TargetRequests.Single().CandidateGatherer!(null!);
        candidates.Should().Contain(aliceAlly,
            "the re-homed gatherer reads the BEARER controller's (Alice's) board");
        candidates.Should().NotContain(bobAlly,
            "the gatherer must NOT read the exiled card owner's (Bob's) board");
        candidates.Should().NotContain(giver,
            "the exiled Giver of Runes (Bob's) is not on the bearer controller's board");
    }

    // -----------------------------------------------------------------------
    // agatha-mother-of-runes-style-candidate-gatherer-controller-rebind —
    // Giver of Runes' re-homed grant, RESOLVED, gives the CHOSEN target (a
    // creature the BEARER's controller controls) protection — self-sourced on
    // the target, so the re-home does not re-read the exiled Giver.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsGiverOfRunes_ProtectionGrantToChosenAllyOfBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var giver = (Creature)_game.Game.CreateCard(alice, "Giver of Runes");
        giver.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility).RebindSafe.Should().BeTrue();
        _game.Place(alice, giver, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A second Alice creature is the chosen target ("another" — not the
        // bearer/source). Wire its ActiveEffects so the grant registers.
        var ally = new Creature("Alice Ally", "1G", 2, 2);
        ally.ChangeController(alice);
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);
        ally.ActiveEffects = effects;

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), giver);

        var grant = GrantedActivated(bearer).Single();
        grant.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });

        Majik.Core.Rules.Protection.HasProtectionFromColor(ally, Majik.Core.ValueObjects.ManaColor.White)
            .Should().BeFalse("the ally has no protection before the grant resolves");

        await grant.ResolveAsync(agent: null, game: null);

        // Default colour is "colorless" (Giver's printed-text first half);
        // assert the chosen ally received SOME protection marker via the
        // self-sourced grant. Colorless protection is stored but the WUBRG
        // helper only maps colours, so check the ability presence directly.
        ally.Abilities.OfType<Majik.Core.Abilities.ProtectionAbility>().Should().NotBeEmpty(
            "the re-homed grant gives the chosen ally (a creature the bearer controller controls) protection, self-sourced on the target");

        // CR 602.1 — "another" gate reads the live ctx.Source (the re-homed
        // bearer), so the bearer itself cannot receive the grant even if chosen.
        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bearer } });
        await grant.ResolveAsync(agent: null, game: null);
        bearer.Abilities.OfType<Majik.Core.Abilities.ProtectionAbility>().Should().BeEmpty(
            "the \"another\" gate (read off ctx.Source = the bearer) rejects the source itself (CR 602.1)");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-resourcecontext-source-migration — a real BESPOKE
    // [CardName]-factory creature (Lotleth Troll) whose activated abilities
    // were migrated to read ResolutionContext.Source + marked RebindSafe now
    // flows through the PRIMARY RebindTo path. This adds coverage the
    // oracle-rebuild fallback CANNOT: Lotleth Troll's "Discard a creature
    // card: Put a +1/+1 counter on this creature" carries a bespoke
    // DiscardACreatureCardCost the binder cannot reconstruct from text, so the
    // RebindTo of the REAL ability (reusing the real cost) is the only sound
    // way to re-home it.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_LotlethTroll_ToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its two
        // activated abilities (discard-pump + {B} regenerate) are now RebindSafe.
        var troll = (Creature)_game.Game.CreateCard(alice, "Lotleth Troll");
        troll.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .Should().OnlyContain(a => a.RebindSafe,
                "the migrated Lotleth Troll abilities read ResolutionContext.Source and are RebindSafe");
        _game.Place(alice, troll, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // No oracle lookup needed — the grant uses the REAL abilities, not text.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), troll);

        var granted = GrantedActivated(bearer);
        granted.Should().HaveCount(2,
            "BOTH of Lotleth Troll's real activated abilities are re-homed via RebindTo");
        granted.Should().OnlyContain(a => ReferenceEquals(a.Source, bearer),
            "every re-homed ability is sourced on the BEARER (CR 707.2)");

        // The discard-pump ability — its bespoke DiscardACreatureCardCost is
        // reused verbatim by RebindTo (the oracle binder cannot rebuild it).
        var pump = granted.Single(a =>
            a.Costs.OfType<Majik.Core.Costs.DiscardACreatureCardCost>().Any());
        pump.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // Resolving the re-homed discard-pump through the ability path puts the
        // +1/+1 counter on the BEARER (ResolutionContext.Source = bearer), never
        // the exiled Troll.
        var bearerCountersBefore = bearer.Counters.Count(CounterType.PlusOnePlusOne);
        var trollCountersBefore = troll.Counters.Count(CounterType.PlusOnePlusOne);
        await pump.ResolveAsync(agent: null, game: null);
        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(bearerCountersBefore + 1,
            "the re-homed discard-pump puts the counter on the BEARER");
        troll.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(trollCountersBefore,
            "the exiled imprinted Troll never receives the counter");

        // The regenerate ability — re-homed shield protects the BEARER.
        var regen = granted.Single(a =>
            a.Costs.OfType<Majik.Core.Costs.ManaCostCost>().Any());
        var bearerShieldsBefore = bearer.RegenerationShieldCount;
        await regen.ResolveAsync(agent: null, game: null);
        bearer.RegenerationShieldCount.Should().Be(bearerShieldsBefore + 1,
            "the re-homed regenerate shields the BEARER (CR 701.18)");
        troll.RegenerationShieldCount.Should().Be(0,
            "the exiled imprinted Troll never receives the shield");
    }

    // -----------------------------------------------------------------------
    // priest-of-fell-rites-exile-from-gy-reanimate-rebind — the bespoke
    // [CardName]-factory creature whose reanimation activated ability ("{T},
    // Pay 3 life, Sacrifice this creature: Return target creature card from your
    // graveyard to the battlefield") was migrated to read
    // ResolutionContext.Source + marked RebindSafe. Its Tap + Sacrifice costs
    // re-home via AdditionalCost.RebindSource (Stage 1), so the grant re-homes
    // the REAL ability to a BEARER: the bearer taps + sacrifices ITSELF and
    // reanimates from the BEARER's controller's graveyard.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_PriestOfFellRites_ToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // reanimation activated ability is now RebindSafe.
        var priest = (Creature)_game.Game.CreateCard(alice, "Priest of Fell Rites");
        priest.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
                .Any(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Sacrifice))
            .RebindSafe.Should().BeTrue(
                "the migrated Priest reanimation reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, priest, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), priest);

        // The bearer gains the Priest's REAL reanimation ability, re-homed.
        var reanimate = GrantedActivated(bearer).Single(a =>
            a.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
                .Any(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Sacrifice));
        reanimate.Source.Should().BeSameAs(bearer, "re-homed to the BEARER (CR 707.2)");
        reanimate.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // STAGE 1 — the Tap + Sacrifice costs now capture the BEARER, not the
        // exiled Priest.
        reanimate.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Single(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Sacrifice)
            .Description.Should().Contain(bearer.Name,
                "the sacrifice cost re-homes to the bearer (AdditionalCost.RebindSource)");

        // A creature card in the BEARER's controller's graveyard reanimates when
        // the re-homed ability resolves (ResolutionContext.Source = bearer →
        // controller = bearer's controller).
        var zombie = new Creature("Walking Corpse", "1B", 2, 2);
        _game.Place(alice, zombie, ZoneType.Graveyard);

        reanimate.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { zombie } });
        await reanimate.ResolveAsync(agent: null, game: null);

        zombie.Zone.Should().Be(ZoneType.Battlefield,
            "the re-homed reanimation returns the chosen creature card to the bearer's controller's battlefield");
        alice.Zones.Battlefield.GetCards().Should().Contain(zombie);
    }

    // -----------------------------------------------------------------------
    // agatha-rebind-steel-hellkite-variable-x-sweep — the HARD bespoke case:
    // Steel Hellkite's "{X}: Destroy each nonland permanent with mv X whose
    // controller was dealt combat damage by THIS CREATURE this turn." The
    // "damaged by this creature this turn" linkage was migrated to key the
    // combat-victim tracker BY THE DAMAGE-SOURCE permanent + read the sweep's
    // live source off ResolutionContext.Source, so re-homing the REAL ability
    // to a BEARER destroys permanents whose controller the BEARER damaged — not
    // the exiled Steel Hellkite's stale linkage. The X already threads via
    // ChosenX (GAP 2); this closes the residual combat-damage re-source.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsSteelHellkiteSweep_ToBearer_UsesBearersCombatDamageLinkage()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL Steel Hellkite in the graveyard, built with the LIVE bus so its
        // per-source combat-victim tracker sees the bearer's combat damage too.
        var hellkite = (Creature)_game.Game.CreateCard(alice, "Steel Hellkite");
        _game.Place(alice, hellkite, ZoneType.Graveyard);

        // Its {X} sweep is RebindSafe (reads source + X + victims off the ctx).
        hellkite.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<Majik.Core.Costs.ManaCostCost>()
                .Any(m => m.Description == "X"))
            .RebindSafe.Should().BeTrue();

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        // Imprint Steel Hellkite — the bearer gains its real {X} sweep, re-homed.
        Resolve(TapAbility(cauldron), hellkite);

        var sweep = GrantedActivated(bearer)
            .Single(a => a.Costs.OfType<Majik.Core.Costs.ManaCostCost>()
                .Any(m => m.Description == "X"));
        sweep.Source.Should().BeSameAs(bearer, "the sweep is re-homed to the BEARER (CR 707.2)");

        // Bob controls an mv-2 nonland permanent. The BEARER (not the exiled
        // Steel Hellkite) deals combat damage to Bob this turn.
        var bobBear = new Creature("Grizzly Bears", "1G", 2, 2);
        _game.Place(bob, bobBear);

        bus.Publish(new Majik.Core.Domain.DomainEvents.CombatDamageDealtEvent(
            bearer, bob, amount: 3));

        // Resolve the re-homed sweep for X = 2 through the ability path so
        // ResolutionContext.Source = the bearer and the victim set is the
        // BEARER's. A live game over [alice, bob] supplies the sweep scope.
        sweep.SetChosenX(2);
        var game = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice, bob },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: _game.Services.Stack);
        await sweep.ResolveAsync(agent: null, game: game);

        bob.Zones.Graveyard.GetCards().Should().Contain(bobBear,
            "the re-homed sweep destroys the mv-2 permanent whose controller the BEARER damaged this turn");
    }

    [Fact]
    public async Task Grant_SteelHellkiteSweep_DoesNotUseExiledCardsCombatLinkage()
    {
        // Negative half: combat damage dealt by the EXILED Steel Hellkite (e.g.
        // a stale linkage from before imprint) must NOT drive the BEARER's
        // re-homed sweep. The bearer dealt no combat damage, so nothing dies.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var hellkite = (Creature)_game.Game.CreateCard(alice, "Steel Hellkite");
        _game.Place(alice, hellkite, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);
        Resolve(TapAbility(cauldron), hellkite);

        var sweep = GrantedActivated(bearer)
            .Single(a => a.Costs.OfType<Majik.Core.Costs.ManaCostCost>()
                .Any(m => m.Description == "X"));

        var bobBear = new Creature("Grizzly Bears", "1G", 2, 2);
        _game.Place(bob, bobBear);

        // The EXILED Steel Hellkite "deals" combat damage (stale linkage) — must
        // populate Steel Hellkite's source slot, NOT the bearer's.
        bus.Publish(new Majik.Core.Domain.DomainEvents.CombatDamageDealtEvent(
            hellkite, bob, amount: 3));

        sweep.SetChosenX(2);
        var game = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice, bob },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: _game.Services.Stack);
        await sweep.ResolveAsync(agent: null, game: game);

        bob.Zones.Battlefield.GetCards().Should().Contain(bobBear,
            "the BEARER dealt no combat damage; the exiled Steel Hellkite's linkage does not drive the re-homed sweep");
    }

    [Fact]
    public async Task Grant_NonMana_SameNameSpillover_RehomesPingAndSweepToBearer()
    {
        // izzet-staticaster-pinger-spillover-oracle-shape: the
        // OracleActivatedAbilityBinder now reconstructs Izzet Staticaster's
        // spillover oracle shape "{cost}: This creature deals N damage to target
        // creature and each other creature with the same name as that creature."
        // (CR 109.2 / 707.2). Re-homing is sound: the BEARER is only the source /
        // cost-payer; the damage lands on the chosen creature + each OTHER
        // battlefield creature whose EFFECTIVE name matches, read off rc.Game —
        // never the exiled imprinted card.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: a 0/3 with Izzet Staticaster's printed line.
        var staticaster = new Creature("Staticaster Stub", "1UR", 0, 3);
        _game.Place(alice, staticaster, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Staticaster Stub",
                "{T}: This creature deals 1 damage to target creature and each "
                + "other creature with the same name as that creature.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), staticaster);

        var ping = GrantedActivated(bearer).Single(a =>
            a.TargetRequests.Any(t => t.Description.Contains("target creature")));
        ping.Source.Should().BeSameAs(bearer, "the spillover ping is re-homed to the BEARER");

        // Battlefield: the chosen target + a name-twin (both hit) + an unrelated
        // creature (not hit). Twins split across both players' battlefields.
        Creature OnBf(string name, Player p)
        {
            var c = new Creature(name, "1G", 2, 2);
            _game.Place(p, c);
            return c;
        }
        var targetBear = OnBf("Grizzly Bears", bob);
        var twinBear = OnBf("Grizzly Bears", alice);
        var giant = OnBf("Hill Giant", bob);

        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { targetBear } });
        var game = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice, bob },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: _game.Services.Stack);
        await ping.ResolveAsync(agent: null, game: game);

        targetBear.Damage.Should().Be(1, "the chosen target takes the ping");
        twinBear.Damage.Should().Be(1, "each OTHER creature with the same name takes the ping");
        giant.Damage.Should().Be(0, "an unrelated creature is untouched");
        staticaster.Damage.Should().Be(0, "the exiled imprinted card is never affected");
    }

    [Fact]
    public async Task Grant_NonMana_TokenCopyOfTarget_RehomesToBearer_MintsHasteCopyUnderBearersController()
    {
        // agatha-oracle-shape-copy-another-target-creature: the
        // OracleActivatedAbilityBinder now reconstructs Kiki-Jiki's token-copy
        // oracle shape "{cost}: Create a token that's a copy of (another) target
        // nonlegendary creature you control, except it has haste. Sacrifice it at
        // the beginning of the next end step." (CR 707.2 / 702.10 / 603.7). The
        // imprinted creature carries the line ONLY as oracle text (no RebindSafe
        // engine ability), so it flows through the oracle-rebuild FALLBACK rather
        // than the bespoke Kiki RebindTo path. Re-homing is sound: the BEARER is
        // only the source / cost-payer; the token copies the CHOSEN target (a
        // nonlegendary creature the BEARER's controller controls), gains haste,
        // and enters under the BEARER's controller — never the exiled imprinted
        // card.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature: an oracle-only stub with Kiki-Jiki's printed line.
        var kikiStub = new Creature("Kiki Stub", "2RRR", 2, 2);
        _game.Place(alice, kikiStub, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Kiki Stub",
                "{T}: Create a token that's a copy of target nonlegendary creature "
                + "you control, except it has haste. Sacrifice it at the beginning "
                + "of the next end step.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), kikiStub);

        var copyAbility = GrantedActivated(bearer).Single(a =>
            a.TargetRequests.Any(t => t.Description.Contains("nonlegendary creature you control")));
        copyAbility.Source.Should().BeSameAs(bearer, "the token-copy ability is re-homed to the BEARER");

        // Another creature the bearer's controller controls — the copy target.
        var original = new Creature("Grizzly Bears", "1G", 2, 2);
        _game.Place(alice, original);

        var bfBefore = alice.Zones.Battlefield.GetCards().Count();

        copyAbility.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { original } });
        var game = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: _game.Services.Stack);
        await copyAbility.ResolveAsync(agent: null, game: game);

        var minted = alice.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Where(c => c.IsToken && c.Name == "Grizzly Bears")
            .ToList();
        minted.Should().HaveCount(1, "a single token copy of the chosen creature is minted under the bearer's controller");
        var token = minted[0];
        token.Controller.Should().BeSameAs(alice, "the token enters under the BEARER's controller, not the exiled card's");
        token.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword)
            .Should().Contain("Haste", "the copy has haste (CR 702.10) even when the original lacks it");
        token.HasSummoningSickness.Should().BeFalse("haste clears summoning sickness on the token (CR 702.10b)");
        alice.Zones.Battlefield.GetCards().Count().Should().Be(bfBefore + 1,
            "exactly one token entered");

        kikiStub.Zone.Should().Be(ZoneType.Exile,
            "the imprinted card stays in exile (under the Cauldron); the re-homed copy never touches it");
        kikiStub.IsToken.Should().BeFalse("the imprinted source card is not the minted token");
    }

    [Fact]
    public async Task Grant_NonMana_TokenCopyOfTarget_DelayedEndStepSacrifice_FiresViaAmbientManager()
    {
        // agatha-oracle-shape-copy-another-target-creature (delayed sacrifice leg):
        // when a live TriggerManager is installed in the ambient registry (as
        // GameDriver does at game start), the re-homed token-copy schedules a
        // one-shot end-step sacrifice (CR 603.7 / 701.16) of the spawned token.
        // The next End step fires the delayed trigger and the token is sacrificed
        // to its controller's graveyard.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;


        var kikiStub = new Creature("Kiki Stub", "2RRR", 2, 2);
        _game.Place(alice, kikiStub, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Kiki Stub",
                "{T}: Create a token that's a copy of target nonlegendary creature "
                + "you control, except it has haste. Sacrifice it at the beginning "
                + "of the next end step.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), kikiStub);

        var copyAbility = GrantedActivated(bearer).Single(a =>
            a.TargetRequests.Any(t => t.Description.Contains("nonlegendary creature you control")));

        var original = new Creature("Grizzly Bears", "1G", 2, 2);
        _game.Place(alice, original);

        copyAbility.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { original } });
        var game = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: stack);
        await copyAbility.ResolveAsync(agent: null, game: game);

        var token = alice.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Single(c => c.IsToken && c.Name == "Grizzly Bears");
        token.Zone.Should().Be(ZoneType.Battlefield, "the token entered the battlefield");

        // CR 603.7 — the next End step fires the delayed sacrifice.
        bus.Publish(new Majik.Core.Events.StepStartedEvent(
            Majik.Core.StateMachine.StepStateType.End, alice));
        triggers.PutPendingTriggersOnStack(alice);
        var resolver = _game.Services.Resolver;
        while (!stack.IsEmpty) resolver.ResolveTop(stack);

        token.Zone.Should().Be(ZoneType.Graveyard,
            "CR 701.16 — the delayed end-step sacrifice moves the token to its controller's graveyard");
        alice.Zones.Battlefield.GetCards().Should().NotContain(token);
        original.Zone.Should().Be(ZoneType.Battlefield, "the copied original is untouched by the sacrifice");
    }

    [Fact]
    public void Grant_NonMana_TokenCopyOfAnotherTarget_ReflectionShape_RebuildsWithAnotherTargetRequest()
    {
        // agatha-oracle-shape-copy-another-target-creature ("another" variant):
        // Reflection of Kiki-Jiki's "{1}, {T}: Create a token that's a copy of
        // ANOTHER target nonlegendary creature you control, except it has haste.
        // Sacrifice it…" — the {mana},{T} cost folds and the printed "another"
        // (CR 601.2c) is reconstructed into the target request description so the
        // bearer is excluded at resolve.
        var bearer = new Creature("Bearer", "1G", 2, 2);
        var alice = _game.Alice;
        bearer.SetOwner(alice);
        bearer.SetController(alice);

        var abilities = Majik.Core.CardData.OracleActivatedAbilityBinder.RebuildActivatedAbilities(
            "{1}, {T}: Create a token that's a copy of another target nonlegendary "
            + "creature you control, except it has haste. Sacrifice it at the "
            + "beginning of the next end step.",
            bearer, alice);

        var copy = abilities.Single();
        copy.Source.Should().BeSameAs(bearer);
        copy.TargetRequests.Single().Description.Should().Be(
            "another target nonlegendary creature you control");
        copy.Costs.Should().HaveCount(2, "the {1} mana cost and the {T} tap cost both fold in");
    }

    [Fact]
    public async Task Grant_RebindsRealAbility_ResolvesThroughAbilityPath_AffectingBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var firebreather = DataDrivenFirebreather(alice);
        _game.Place(alice, firebreather, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), firebreather);

        var pump = GrantedActivated(bearer).Single();
        var powerBefore = bearer.GetPower();

        // Resolve through the real ability path: ResolutionContext.Source is the
        // rebound ability's own Source = the bearer, so the migrated pump_self
        // effect pumps the bearer.
        await pump.ResolveAsync(agent: null, game: null);

        bearer.GetPower().Should().Be(powerBefore + 2,
            "resolving the re-homed ability through ResolveAsync pumps the BEARER");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-factory-resolutioncontext-source-migration — a second
    // batch of bespoke [CardName]-factory creatures whose {cost}: Regenerate
    // <self> activated abilities were migrated to read ResolutionContext.Source
    // + marked RebindSafe. Skithiryx is the case the oracle-rebuild fallback
    // CANNOT cover: its printed regenerate names the creature ("Regenerate
    // Skithiryx"), not "this creature", so OracleActivatedAbilityBinder's
    // RegenerateSelfRegex never matches — only the PRIMARY RebindTo path of the
    // REAL ability re-homes it. Mortivore / River Boa say "Regenerate this
    // creature" (the fallback could rebuild those), but migrating them lets the
    // RebindTo path re-home the REAL ability instead of a text reconstruction.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Skithiryx_RegenerateToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // {cost}: Regenerate <self> activated ability is now RebindSafe (reads
        // ResolutionContext.Source). The oracle text says "Regenerate
        // Skithiryx" (BY NAME) so the oracle-rebuild fallback cannot reconstruct
        // it — the RebindTo of the real ability is the only sound re-home.
        var skithiryx = (Creature)_game.Game.CreateCard(alice, "Skithiryx, the Blight Dragon");
        var realAbilities = skithiryx.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().HaveCount(2,
            "current printing: {B}: gains haste until EOT + {B}{B}: regenerate self");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "both migrated Skithiryx abilities read ResolutionContext.Source and are RebindSafe");
        realAbilities.Should().Contain(a => a.Effects.Any(e =>
            e.Description.Contains("regenerate", StringComparison.OrdinalIgnoreCase)),
            "the by-name regenerate ability is the case the oracle-rebuild fallback cannot cover");
        _game.Place(alice, skithiryx, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Skithiryx so the only way a
        // regenerate is granted is via RebindTo of the real ability — if the
        // grant still depended on the oracle fallback, nothing would be emitted
        // for a by-name regenerate and this test would fail.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), skithiryx);

        var granted = GrantedActivated(bearer);
        granted.Should().HaveCount(2,
            "both of Skithiryx's real abilities (gain-haste + regenerate) are re-homed via RebindTo");
        var regen = granted.Single(a => a.Effects.Any(e =>
            e.Description.Contains("regenerate", StringComparison.OrdinalIgnoreCase)));
        regen.Source.Should().BeSameAs(bearer,
            "the re-homed regenerate is sourced on the BEARER (CR 707.2)");
        regen.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // Resolving the re-homed regenerate shields the BEARER (CR 701.18),
        // never the exiled Skithiryx.
        var bearerShieldsBefore = bearer.RegenerationShieldCount;
        await regen.ResolveAsync(agent: null, game: null);
        bearer.RegenerationShieldCount.Should().Be(bearerShieldsBefore + 1,
            "the re-homed regenerate shields the BEARER (ResolutionContext.Source = bearer)");
        skithiryx.RegenerationShieldCount.Should().Be(0,
            "the exiled imprinted Skithiryx never receives the shield");
    }

    [Fact]
    public async Task BespokeRegenerate_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still shields its OWN source on the normal
        // (un-rebound) resolution path — ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var skithiryx = (Creature)_game.Game.CreateCard(alice, "Skithiryx, the Blight Dragon");
        var regen = skithiryx.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility && a.Effects.Any(e =>
                e.Description.Contains("regenerate", StringComparison.OrdinalIgnoreCase)));

        skithiryx.RegenerationShieldCount.Should().Be(0);
        await regen.ResolveAsync(agent: null, game: null);
        skithiryx.RegenerationShieldCount.Should().Be(1,
            "resolving the un-rebound regenerate shields its own source");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-activated-ability-non-reconstructable-source-migration —
    // Krenko, Mob Boss is a bespoke [CardName]-factory creature whose sole
    // activated ability ("{T}: Create X 1/1 red Goblin creature tokens, where
    // X is the number of Goblins you control") is OUTSIDE the
    // OracleActivatedAbilityBinder reconstructable set (self-pump / pinger /
    // keyword-grant / counter / draw / gain-life / regenerate) — token
    // creation with a "Goblins you control" count is not a parseable shape.
    // The migration retargets the effect to read "you" off
    // ResolutionContext.Source's controller and marks the ability RebindSafe,
    // so Agatha's group-grant re-homes the REAL token-maker (and its {T} cost,
    // auto-re-homed by RebindTo Stage 1) onto a counter-bearing bearer via
    // ActivatedAbility.RebindTo (CR 707.2 / 613.1f) — counting the BEARER's
    // controller's Goblins and minting under them, never re-reading the exiled
    // Krenko.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Krenko_TokenMakerToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the {T} token-maker) is now RebindSafe
        // (reads ResolutionContext.Source's controller). Token creation is NOT
        // reconstructable from oracle text, so the RebindTo of the real ability
        // is the only sound re-home.
        var krenko = (Creature)_game.Game.CreateCard(alice, "Krenko, Mob Boss");
        var realAbilities = krenko.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Krenko has exactly one non-mana activated ability — the {T} token-maker");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Krenko ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, krenko, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Krenko so the only way the
        // ability is granted is via RebindTo of the real ability — the
        // oracle-rebuild fallback cannot reconstruct token creation, so if the
        // grant still depended on it nothing would be emitted and this test
        // would fail.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), krenko);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Krenko's real {T} token-maker is re-homed via RebindTo");
        var tokenMaker = granted[0];
        tokenMaker.Source.Should().BeSameAs(bearer,
            "the re-homed token-maker is sourced on the BEARER (CR 707.2)");
        tokenMaker.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        tokenMaker.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle()
            .Which.Description.Should().Contain("Tap",
                "the {T} cost is auto-re-homed to the bearer by RebindTo (Stage 1)");

        // Put a couple of Goblins onto the bearer's controller (Alice) so the
        // "X = Goblins you control" count is observable. The bearer itself
        // ("Counter Bear") is not a Goblin and Krenko is in exile, so neither is
        // counted — only the two real Goblins on Alice's battlefield.
        var goblinA = new Creature("Goblin A", "R", 1, 1, subtypes: new[] { CardSubtype.Goblin });
        var goblinB = new Creature("Goblin B", "R", 1, 1, subtypes: new[] { CardSubtype.Goblin });
        foreach (var g in new[] { goblinA, goblinB })
        {
            g.ChangeController(alice);
            _game.Place(alice, g, ZoneType.Library);
            zones.MoveCard(g, ZoneType.Library, ZoneType.Battlefield, alice);
        }

        var goblinsBefore = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Goblin));
        goblinsBefore.Should().Be(2, "two real Goblins control by Alice before resolution");

        // Resolving the re-homed token-maker counts Goblins the BEARER'S
        // controller (Alice) controls and mints that many tokens under Alice —
        // ResolutionContext.Source = bearer => its controller = Alice.
        await tokenMaker.ResolveAsync(agent: null, game: null);

        var goblinsAfter = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Goblin));
        goblinsAfter.Should().Be(goblinsBefore + 2,
            "the re-homed token-maker minted X=2 (the bearer's controller's Goblin count) under Alice");
    }

    [Fact]
    public async Task BespokeTokenMaker_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still reads "Goblins you control" off its
        // OWN source on the normal (un-rebound) resolution path —
        // ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var krenko = (Creature)_game.Game.CreateCard(alice, "Krenko, Mob Boss");
        _game.Place(alice, krenko, ZoneType.Library);
        zones.MoveCard(krenko, ZoneType.Library, ZoneType.Battlefield, alice);
        krenko.ClearSummoningSickness();

        var tokenMaker = krenko.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        // Krenko himself is the only Goblin Alice controls — X = 1.
        var before = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Goblin));
        before.Should().Be(1, "Krenko alone is on the battlefield (counts himself)");

        await tokenMaker.ResolveAsync(agent: null, game: null);

        var after = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Goblin));
        after.Should().Be(before + 1,
            "resolving the un-rebound token-maker mints X=1 (Krenko counts himself)");
    }

    // -----------------------------------------------------------------------
    // agatha-sai-whirler-sac-artifact-token-maker-rebind — Sai, Master
    // Thopterist's "{2}, Sacrifice two artifacts: Draw a card" is a bespoke
    // [CardName]-factory activated ability whose draw effect reads
    // ResolutionContext.Source's controller and whose "Sacrifice two artifacts"
    // cost is OUTSIDE the OracleActivatedAbilityBinder reconstructable grammar
    // (its cost grammar is mana pips + {T} + "Sacrifice this creature" only).
    // The migration marked the ability RebindSafe; the residual gap was the
    // SacrificeTwoArtifactsCost — a bare ICost capturing the original Sai as its
    // excludeSource — which did NOT implement IRebindableCost and so carried the
    // EXILED Sai's reference across RebindTo unchanged. Closing that seam lets
    // RebindTo (Stage 1) re-home the cost onto the bearer, and the draw verb
    // reads the bearer's controller, so Agatha's group-grant re-homes the REAL
    // ability onto a counter-bearing bearer (CR 707.2 / 613.1f) — the bearer's
    // controller pays {2} + sacrifices two artifacts and draws, never the
    // exiled Sai.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Sai_DrawCardToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability ("{2}, Sacrifice two artifacts: Draw a
        // card") is RebindSafe (draws for ResolutionContext.Source's
        // controller). Its "Sacrifice two artifacts" cost is NOT reconstructable
        // from oracle text, so the RebindTo of the real ability is the only
        // sound re-home.
        var sai = (Creature)_game.Game.CreateCard(alice, "Sai, Master Thopterist");
        var realAbilities = sai.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Sai has exactly one non-mana activated ability — the draw-a-card");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Sai ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, sai, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Sai so the only way the
        // ability is granted is via RebindTo of the real ability — the
        // oracle-rebuild fallback cannot reconstruct the "Sacrifice two
        // artifacts" cost.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), sai);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Sai's real {2},Sac-two-artifacts draw is re-homed via RebindTo");
        var draw = granted[0];
        draw.Source.Should().BeSameAs(bearer,
            "the re-homed draw is sourced on the BEARER (CR 707.2)");
        draw.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // The SacrificeTwoArtifactsCost re-homed its excludeSource onto the
        // BEARER via IRebindableCost (Stage 1) — its Description now names the
        // bearer, not the exiled Sai.
        var sacCost = draw.Costs.OfType<SacrificeTwoArtifactsCost>().Should().ContainSingle(
            "the sacrifice-two-artifacts cost is preserved and re-homed by RebindTo (Stage 1)").Subject;
        sacCost.Description.Should().Contain(bearer.Name,
            "the re-homed cost's excludeSource names the BEARER, not the exiled Sai");
        sacCost.Description.Should().NotContain(SaiMasterThopteristFactory.CardName,
            "the original Sai is no longer the cost's captured exclude-source");

        // Stock the bearer-controller's (Alice's) library so the draw is
        // observable.
        for (int i = 0; i < 3; i++)
        {
            var libCard = new Creature($"Lib {i}", "G", 1, 1);
            _game.Place(alice, libCard, ZoneType.Library);
        }

        var handBefore = alice.Zones.Hand.GetCards().Count();

        // Resolving the re-homed draw draws ONE for the BEARER'S controller
        // (Alice) — ResolutionContext.Source = bearer => its controller = Alice.
        await draw.ResolveAsync(agent: null, game: null);

        var handAfter = alice.Zones.Hand.GetCards().Count();
        handAfter.Should().Be(handBefore + 1,
            "the re-homed draw drew one card for the bearer's controller (Alice)");
    }

    [Fact]
    public void Grant_RebindsBespokeFactoryCreature_Sai_SacCostExcludesBearerNotExiledSai()
    {
        // Direct unit-level check of the cost re-home seam (IRebindableCost):
        // RebindTo of Sai's "Sacrifice two artifacts" cost re-homes its
        // captured excludeSource from the original Sai onto the new bearer.
        var alice = _game.Alice;

        var sai = (Creature)_game.Game.CreateCard(alice, "Sai, Master Thopterist");
        var ability = sai.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var originalCost = ability.Costs.OfType<SacrificeTwoArtifactsCost>().Single();
        originalCost.Description.Should().Contain(SaiMasterThopteristFactory.CardName,
            "the un-rebound cost excludes the original Sai");

        var bearer = new Creature("Counter Bear", "1G", 2, 2);
        bearer.SetOwner(alice);
        bearer.ChangeController(alice);

        var rehomed = ability.RebindTo(bearer, alice);

        var rehomedCost = rehomed.Costs.OfType<SacrificeTwoArtifactsCost>().Single();
        rehomedCost.Should().NotBeSameAs(originalCost,
            "RebindTo returns a fresh cost copy so per-activation state never leaks");
        rehomedCost.Description.Should().Contain(bearer.Name,
            "the re-homed cost excludes the BEARER (its captured source is the new bearer)");
        rehomedCost.Description.Should().NotContain(SaiMasterThopteristFactory.CardName,
            "the original Sai is no longer the cost's captured exclude-source");

        // The original ability's cost is untouched (RebindTo is pure).
        originalCost.Description.Should().Contain(SaiMasterThopteristFactory.CardName,
            "RebindTo did not mutate the source ability's cost");
    }

    // -----------------------------------------------------------------------
    // agatha-sai-whirler-sac-artifact-token-maker-rebind — Whirler Virtuoso's
    // "Pay {E}{E}: Create a 1/1 colorless Thopter artifact creature token with
    // flying" is a bespoke [CardName]-factory activated ability. Token creation
    // is OUTSIDE the OracleActivatedAbilityBinder reconstructable set (mirrors
    // the Krenko token-maker migration). The migration retargets the effect to
    // mint under ResolutionContext.Source's controller and marks the ability
    // RebindSafe; its PayEnergyCost is a player-resource cost (no captured
    // source), passed through unchanged by RebindTo (Stage 1). So Agatha's
    // group-grant re-homes the REAL token-maker onto a counter-bearing bearer
    // (CR 707.2 / 613.1f) — the bearer's controller pays {E}{E} and the Thopter
    // enters under the bearer's controller, never the exiled Whirler Virtuoso.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_WhirlerVirtuoso_ThopterMakerToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the {E}{E} Thopter-maker) is RebindSafe
        // (mints under ResolutionContext.Source's controller). Token creation is
        // NOT reconstructable from oracle text, so the RebindTo of the real
        // ability is the only sound re-home.
        var whirler = (Creature)_game.Game.CreateCard(alice, "Whirler Virtuoso");
        var realAbilities = whirler.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Whirler Virtuoso has exactly one non-mana activated ability — the {E}{E} token-maker");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Whirler Virtuoso ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, whirler, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub returns NOTHING for Whirler Virtuoso so the only way the
        // ability is granted is via RebindTo of the real ability — the
        // oracle-rebuild fallback cannot reconstruct token creation.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), whirler);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Whirler Virtuoso's real {E}{E} token-maker is re-homed via RebindTo");
        var tokenMaker = granted[0];
        tokenMaker.Source.Should().BeSameAs(bearer,
            "the re-homed token-maker is sourced on the BEARER (CR 707.2)");
        tokenMaker.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        tokenMaker.Costs.OfType<PayEnergyCost>().Should().ContainSingle(
            "the PayEnergyCost (player-resource cost, no captured source) is passed through unchanged by RebindTo (Stage 1)");

        var thoptersBefore = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Thopter));

        // Resolving the re-homed token-maker mints a Thopter under the BEARER'S
        // controller (Alice) — ResolutionContext.Source = bearer => its
        // controller = Alice. The bearer is on the battlefield, so the
        // CR 603.6c-style live-source guard passes.
        await tokenMaker.ResolveAsync(agent: null, game: null);

        var thoptersAfter = alice.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Where(c => c.HasSubtype(CardSubtype.Thopter))
            .ToList();
        thoptersAfter.Count.Should().Be(thoptersBefore + 1,
            "the re-homed token-maker minted one Thopter under the bearer's controller (Alice)");
        var thopter = thoptersAfter.Single();
        thopter.Controller.Should().BeSameAs(alice,
            "the Thopter enters under the bearer's controller, not the exiled Whirler Virtuoso");
        thopter.HasType(CardType.Artifact).Should().BeTrue(
            "the minted Thopter is an Artifact Creature (CR 111.1)");
        thopter.Abilities.OfType<KeywordAbility>()
            .Should().Contain(k => k.Keyword == "Flying", "the Thopter has flying (CR 702.9)");
    }

    // -----------------------------------------------------------------------
    // agatha-grant-imprinted-arbitrary-bespoke-closure-rehome — Griselbrand is
    // a bespoke [CardName]-factory creature whose sole activated ability ("Pay 7
    // life: Draw seven cards") is OUTSIDE the OracleActivatedAbilityBinder
    // reconstructable set: the "Pay 7 life" cost is explicitly REJECTED by the
    // binder's cost grammar (mana pips + {T} + "Sacrifice this creature" only),
    // so the oracle-rebuild fallback cannot reconstruct this clause at all. The
    // migration retargets the effect to draw for ResolutionContext.Source's
    // controller (rather than capturing `card`) and marks the ability
    // RebindSafe, so Agatha's group-grant re-homes the REAL ability (and its
    // PayLife cost, passed through unchanged by RebindTo Stage 1) onto a
    // counter-bearing bearer via ActivatedAbility.RebindTo (CR 707.2 / 613.1f) —
    // the BEARER's controller pays 7 life and draws 7, never the exiled
    // Griselbrand. This is the Skithiryx case (a real ability whose printed cost
    // is not reconstructable from oracle text).
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Griselbrand_DrawSevenToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the "Pay 7 life: Draw seven cards") is now
        // RebindSafe (draws for ResolutionContext.Source's controller). The
        // "Pay 7 life" cost is NOT reconstructable from oracle text, so the
        // RebindTo of the real ability is the only sound re-home.
        var griselbrand = (Creature)_game.Game.CreateCard(alice, "Griselbrand");
        var realAbilities = griselbrand.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Griselbrand has exactly one non-mana activated ability — the draw-7");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Griselbrand ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, griselbrand, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Griselbrand so the only way
        // the ability is granted is via RebindTo of the real ability — the
        // oracle-rebuild fallback cannot reconstruct the "Pay 7 life" cost, so if
        // the grant still depended on it nothing would be emitted and this test
        // would fail.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), griselbrand);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Griselbrand's real Pay-7-life draw-7 is re-homed via RebindTo");
        var draw7 = granted[0];
        draw7.Source.Should().BeSameAs(bearer,
            "the re-homed draw-7 is sourced on the BEARER (CR 707.2)");
        draw7.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        draw7.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle(
                "the PayLife cost is passed through unchanged by RebindTo (Stage 1)");

        // Stock the bearer-controller's (Alice's) library so the seven draws are
        // observable.
        for (int i = 0; i < 10; i++)
        {
            var libCard = new Creature($"Lib {i}", "G", 1, 1);
            _game.Place(alice, libCard, ZoneType.Library);
        }

        var handBefore = alice.Zones.Hand.GetCards().Count();

        // Resolving the re-homed draw-7 draws SEVEN for the BEARER'S controller
        // (Alice) — ResolutionContext.Source = bearer => its controller = Alice.
        await draw7.ResolveAsync(agent: null, game: null);

        var handAfter = alice.Zones.Hand.GetCards().Count();
        handAfter.Should().Be(handBefore + 7,
            "the re-homed draw-7 drew seven cards for the bearer's controller (Alice)");
    }

    [Fact]
    public async Task BespokeDrawSeven_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still draws for its OWN source's controller
        // on the normal (un-rebound) resolution path — ResolutionContext.Source =
        // the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var griselbrand = (Creature)_game.Game.CreateCard(alice, "Griselbrand");
        _game.Place(alice, griselbrand, ZoneType.Library);
        zones.MoveCard(griselbrand, ZoneType.Library, ZoneType.Battlefield, alice);

        var draw7 = griselbrand.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        for (int i = 0; i < 10; i++)
        {
            var libCard = new Creature($"Lib {i}", "G", 1, 1);
            _game.Place(alice, libCard, ZoneType.Library);
        }

        var before = alice.Zones.Hand.GetCards().Count();
        await draw7.ResolveAsync(agent: null, game: null);
        var after = alice.Zones.Hand.GetCards().Count();
        after.Should().Be(before + 7,
            "resolving the un-rebound draw-7 draws seven for its own source's controller");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-closure-resolutioncontext-source-rebind-next-shape —
    // Fauna Shaman is a bespoke [CardName]-factory creature whose sole
    // activated ability ("{G}, {T}, Discard a creature card: Search your
    // library for a creature card, reveal it, put it into your hand, then
    // shuffle") is OUTSIDE the OracleActivatedAbilityBinder reconstructable set
    // (self-pump / pinger / keyword-grant / counter / draw / gain-life /
    // regenerate) — a "search your library → hand → shuffle" tutor is not a
    // parseable shape. The migration retargets the effect to read the searching
    // player off ResolutionContext.Source's controller (rather than capturing
    // `card`) and marks the ability RebindSafe, so Agatha's group-grant re-homes
    // the REAL tutor (and its {T} cost, auto-re-homed by RebindTo Stage 1; the
    // {G} mana cost + "Discard a creature card" cost pass through, paid by the
    // bearer's controller) onto a counter-bearing bearer via
    // ActivatedAbility.RebindTo (CR 707.2 / 613.1f) — the BEARER'S controller
    // searches THEIR library, never re-reading the exiled Fauna Shaman.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_FaunaShaman_TutorToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the {G},{T},Discard tutor) is now
        // RebindSafe (searches ResolutionContext.Source's controller's library).
        // A library tutor is NOT reconstructable from oracle text, so the
        // RebindTo of the real ability is the only sound re-home.
        var faunaShaman = (Creature)_game.Game.CreateCard(alice, "Fauna Shaman");
        var realAbilities = faunaShaman.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Fauna Shaman has exactly one non-mana activated ability — the tutor");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Fauna Shaman ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, faunaShaman, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Fauna Shaman so the only
        // way the ability is granted is via RebindTo of the real ability — the
        // oracle-rebuild fallback cannot reconstruct a library tutor, so if the
        // grant still depended on it nothing would be emitted and this test
        // would fail.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), faunaShaman);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Fauna Shaman's real tutor is re-homed via RebindTo");
        var tutor = granted[0];
        tutor.Source.Should().BeSameAs(bearer,
            "the re-homed tutor is sourced on the BEARER (CR 707.2)");
        tutor.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        tutor.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Tap)
            .Which.Description.Should().Contain("Tap",
                "the {T} cost is auto-re-homed to the bearer by RebindTo (Stage 1)");

        // Stock the bearer-controller's (Alice's) library with a creature so the
        // tutor has a legal target.
        var libCreature = new Creature("Library Bear", "1G", 2, 2);
        _game.Place(alice, libCreature, ZoneType.Library);

        var handBefore = alice.Zones.Hand.GetCards().Count();

        // Resolving the re-homed tutor searches the BEARER'S controller (Alice)'s
        // library and moves the creature to Alice's hand —
        // ResolutionContext.Source = bearer => its controller = Alice.
        await tutor.ResolveAsync(agent: null, game: null);

        alice.Zones.Hand.GetCards().Should().Contain(libCreature,
            "the re-homed tutor put the bearer-controller's library creature into their hand");
        alice.Zones.Hand.GetCards().Count().Should().Be(handBefore + 1);
        alice.Zones.Library.GetCards().Should().NotContain(libCreature,
            "the tutored card left the library");
    }

    [Fact]
    public async Task BespokeTutor_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still searches its OWN source's
        // controller's library on the normal (un-rebound) resolution path —
        // ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var faunaShaman = (Creature)_game.Game.CreateCard(alice, "Fauna Shaman");
        _game.Place(alice, faunaShaman, ZoneType.Library);
        zones.MoveCard(faunaShaman, ZoneType.Library, ZoneType.Battlefield, alice);

        var tutor = faunaShaman.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var libCreature = new Creature("Library Bear", "1G", 2, 2);
        _game.Place(alice, libCreature, ZoneType.Library);

        await tutor.ResolveAsync(agent: null, game: null);

        alice.Zones.Hand.GetCards().Should().Contain(libCreature,
            "resolving the un-rebound tutor searches its own source's controller's library");
    }

    // -----------------------------------------------------------------------
    // agatha-stoneforge-mystic-source-migration — Stoneforge Mystic is a
    // bespoke [CardName]-factory creature whose non-mana activated ability
    // ("{1}{W}, {T}: You may put an Equipment card from your hand onto the
    // battlefield. Then attach it to a creature you control.") is OUTSIDE the
    // OracleActivatedAbilityBinder reconstructable set — "put an Equipment card
    // from your hand onto the battlefield" is not a shape the cost/effect
    // grammar reconstructs, so the oracle-rebuild fallback emits NOTHING for it.
    // The migration retargets the effect to read the acting player from
    // ResolutionContext.Source's controller (rather than capturing `owner`) and
    // marks the ability RebindSafe, so Agatha's group-grant re-homes the REAL
    // ability ({T} cost auto-re-homes to the bearer; the {1}{W} mana cost passes
    // through, paid by the bearer's controller) onto a counter-bearing bearer
    // via ActivatedAbility.RebindTo (CR 707.2 / 613.1f) — the BEARER'S
    // controller plays an Equipment from THEIR hand onto the battlefield and
    // attaches it to a creature THEY control, never re-reading the exiled
    // Stoneforge Mystic.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_StoneforgeMystic()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the {1}{W},{T} put-Equipment-from-hand) is
        // now RebindSafe (reads ResolutionContext.Source's controller). A
        // "put an Equipment from your hand onto the battlefield" effect is NOT
        // reconstructable from oracle text, so the RebindTo of the real ability
        // is the only sound re-home.
        var mystic = (Creature)_game.Game.CreateCard(alice, "Stoneforge Mystic");
        var realAbilities = mystic.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Stoneforge Mystic has exactly one non-mana activated ability — the put-Equipment");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Stoneforge Mystic ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, mystic, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Stoneforge Mystic so the
        // only way the ability is granted is via RebindTo of the real ability —
        // the oracle-rebuild fallback cannot reconstruct a "put an Equipment
        // from your hand onto the battlefield" effect, so if the grant still
        // depended on it nothing would be emitted and this test would fail.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), mystic);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Stoneforge Mystic's real put-Equipment ability is re-homed via RebindTo");
        var putEquip = granted[0];
        putEquip.Source.Should().BeSameAs(bearer,
            "the re-homed put-Equipment ability is sourced on the BEARER (CR 707.2)");
        putEquip.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        putEquip.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Tap)
            .Which.Description.Should().Contain("Tap",
                "the {T} cost is auto-re-homed to the bearer by RebindTo (Stage 1)");

        // Stock the bearer-controller's (Alice's) HAND with an Equipment so the
        // re-homed ability has something to put onto the battlefield.
        var equipment = new Artifact("Library Sword", "{2}",
            subtypes: new[] { CardSubtype.Equipment });
        _game.Place(alice, equipment, ZoneType.Hand);

        // Resolving the re-homed ability reads ResolutionContext.Source = bearer,
        // so the BEARER'S controller (Alice) puts the Equipment from THEIR hand
        // onto the battlefield and attaches it to a creature THEY control (the
        // bearer itself is a creature Alice controls).
        await putEquip.ResolveAsync(agent: null, game: null);

        alice.Zones.Battlefield.GetCards().Should().Contain(equipment,
            "the re-homed ability put the bearer-controller's hand Equipment onto the battlefield");
        alice.Zones.Hand.GetCards().Should().NotContain(equipment,
            "the Equipment left the hand");
        equipment.AttachedTo.Should().BeSameAs(bearer,
            "the Equipment is attached to a creature the bearer-controller controls (CR 701.3a)");
    }

    [Fact]
    public async Task BespokePutEquipment_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still acts on its OWN source's controller
        // on the normal (un-rebound) resolution path —
        // ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var mystic = (Creature)_game.Game.CreateCard(alice, "Stoneforge Mystic");
        _game.Place(alice, mystic, ZoneType.Library);
        zones.MoveCard(mystic, ZoneType.Library, ZoneType.Battlefield, alice);

        var putEquip = mystic.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        // An Equipment in Alice's hand + a creature she controls on the
        // battlefield (the Stoneforge Mystic itself is a creature).
        var equipment = new Artifact("Library Sword", "{2}",
            subtypes: new[] { CardSubtype.Equipment });
        _game.Place(alice, equipment, ZoneType.Hand);

        await putEquip.ResolveAsync(agent: null, game: null);

        alice.Zones.Battlefield.GetCards().Should().Contain(equipment,
            "resolving the un-rebound ability puts its own source's controller's hand Equipment onto the battlefield");
        equipment.AttachedTo.Should().NotBeNull(
            "the Equipment is attached to a creature the source's controller controls");
    }

    // -----------------------------------------------------------------------
    // agatha-grant-next-bespoke-closure-resourcecontext-migration — Arcbound
    // Ravager is a bespoke [CardName]-factory creature whose sole non-mana
    // activated ability ("Sacrifice an artifact: Put a +1/+1 counter on this
    // creature.") is OUTSIDE the OracleActivatedAbilityBinder reconstructable
    // set. The binder's "self-counter" shape ("{cost}: Put a +1/+1 counter on
    // this creature.") only recognises a MANA / {T} / "Sacrifice this creature"
    // cost (CR 602.1); Arcbound Ravager's cost is "Sacrifice AN ARTIFACT" — a
    // different, non-self sacrifice the cost grammar does not match — so the
    // oracle-rebuild fallback SKIPS the clause entirely (the Skithiryx-class
    // case). The migration retargets the effect to put the +1/+1 counter on
    // ResolutionContext.Source (rather than capturing `card`) and marks the
    // ability RebindSafe, so Agatha's group-grant re-homes the REAL ability
    // onto a counter-bearing bearer via ActivatedAbility.RebindTo (CR 707.2 /
    // 613.1f) — the BEARER receives the +1/+1 counter, never the exiled
    // Arcbound Ravager. The "Sacrifice an artifact" cost passes through
    // unchanged (it does not capture the source — it sacrifices any artifact
    // the activating player controls), paid by the bearer's controller.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_ArcboundRavager_SelfCounterToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the "Sacrifice an artifact: +1/+1
        // counter on self") is now RebindSafe (counters ResolutionContext.Source).
        // The "Sacrifice an artifact" cost is outside the oracle binder's cost
        // grammar, so the RebindTo of the real ability is the only sound re-home.
        var ravager = (Creature)_game.Game.CreateCard(alice, "Arcbound Ravager");
        var realAbilities = ravager.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Arcbound Ravager has exactly one non-mana activated ability — the self-counter");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Arcbound Ravager ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, ravager, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Arcbound Ravager so the
        // only way the ability is granted is via RebindTo of the real ability —
        // the oracle-rebuild fallback cannot reconstruct a "Sacrifice an
        // artifact" cost, so if the grant still depended on it nothing would be
        // emitted and this test would fail.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), ravager);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Arcbound Ravager's real self-counter ability is re-homed via RebindTo");
        var selfCounter = granted[0];
        selfCounter.Source.Should().BeSameAs(bearer,
            "the re-homed self-counter ability is sourced on the BEARER (CR 707.2)");
        selfCounter.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // Resolving the re-homed ability puts a +1/+1 counter on the BEARER,
        // never the exiled Arcbound Ravager —
        // ResolutionContext.Source = bearer.
        var bearerCountersBefore = bearer.Counters.Count(CounterType.PlusOnePlusOne);
        var ravagerCountersBefore = ravager.Counters.Count(CounterType.PlusOnePlusOne);

        await selfCounter.ResolveAsync(agent: null, game: null);

        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(bearerCountersBefore + 1,
            "the re-homed self-counter ability adds a +1/+1 counter to the BEARER");
        ravager.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(ravagerCountersBefore,
            "the exiled imprinted Arcbound Ravager never receives the counter");
    }

    [Fact]
    public async Task BespokeSelfCounter_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still puts the +1/+1 counter on its OWN
        // source on the normal (un-rebound) resolution path —
        // ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var ravager = (Creature)_game.Game.CreateCard(alice, "Arcbound Ravager");
        _game.Place(alice, ravager, ZoneType.Library);
        zones.MoveCard(ravager, ZoneType.Library, ZoneType.Battlefield, alice);

        var selfCounter = ravager.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var before = ravager.Counters.Count(CounterType.PlusOnePlusOne);

        await selfCounter.ResolveAsync(agent: null, game: null);

        ravager.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(before + 1,
            "resolving the un-rebound self-counter ability adds the counter to its own source");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-resolutioncontext-source-migration-batch — Scavenging
    // Ooze is a bespoke [CardName]-factory creature whose sole activated
    // ability ("{G}: Exile target creature card from a graveyard. If you do,
    // put a +1/+1 counter on Scavenging Ooze. You gain 1 life.") is OUTSIDE
    // the OracleActivatedAbilityBinder reconstructable set — a graveyard-
    // exile-then-pump-and-lifegain rider is not a parseable shape. The
    // migration retargets the +1/+1 counter onto ResolutionContext.Source and
    // "you" (life gain + own-graveyard seed) onto its controller (rather than
    // capturing `card` / `owner`) and marks the ability RebindSafe, so Agatha's
    // group-grant re-homes the REAL ability onto a counter-bearing bearer via
    // ActivatedAbility.RebindTo (CR 707.2 / 613.1f) — the BEARER receives the
    // +1/+1 counter and the BEARER's controller gains the life, never re-reading
    // the exiled Scavenging Ooze.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_ScavengingOoze_ExilePumpLifegainToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var ooze = (Creature)_game.Game.CreateCard(alice, "Scavenging Ooze");
        var realAbilities = ooze.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Scavenging Ooze has exactly one non-mana activated ability — the {G} exile");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Scavenging Ooze ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, ooze, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), ooze);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Scavenging Ooze's real exile ability is re-homed via RebindTo");
        var exileAbility = granted[0];
        exileAbility.Source.Should().BeSameAs(bearer,
            "the re-homed exile ability is sourced on the BEARER (CR 707.2)");
        exileAbility.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // A creature card in the bearer-controller's (Alice's) graveyard so the
        // exile has a legal pick. (The exiled Ooze itself is also a creature
        // card in Alice's graveyard — either is a legal exile pick.)
        var foodCreature = new Creature("Graveyard Bear", "1G", 2, 2);
        _game.Place(alice, foodCreature, ZoneType.Graveyard);

        var bearerCountersBefore = bearer.Counters.Count(CounterType.PlusOnePlusOne);
        var lifeBefore = alice.LifeTotal;

        exileAbility.SetChosenTargets([[foodCreature]]);
        await exileAbility.ResolveAsync(agent: null, game: null);

        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(bearerCountersBefore + 1,
            "the re-homed ability puts the +1/+1 counter on the BEARER (ctx.Source)");
        alice.LifeTotal.Should().Be(lifeBefore + 1,
            "the re-homed ability's controller (Alice) gains 1 life");
    }

    [Fact]
    public async Task BespokeExilePump_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still puts the +1/+1 counter on its OWN
        // source and gains life for its own controller on the normal
        // (un-rebound) resolution path — ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var ooze = (Creature)_game.Game.CreateCard(alice, "Scavenging Ooze");
        _game.Place(alice, ooze, ZoneType.Library);
        zones.MoveCard(ooze, ZoneType.Library, ZoneType.Battlefield, alice);

        var dead = new Creature("Dead Bear", "1G", 2, 2);
        _game.Place(alice, dead, ZoneType.Graveyard);

        var exile = ooze.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var countersBefore = ooze.Counters.Count(CounterType.PlusOnePlusOne);
        var lifeBefore = alice.LifeTotal;

        exile.SetChosenTargets([[dead]]);
        await exile.ResolveAsync(agent: null, game: null);

        ooze.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(countersBefore + 1,
            "the un-rebound exile ability counters its own source");
        alice.LifeTotal.Should().Be(lifeBefore + 1, "the un-rebound exile ability gains its controller 1 life");
        alice.Zones.Exile.GetCards().Should().Contain(dead, "the targeted creature card was exiled");
    }

    // -----------------------------------------------------------------------
    // seasoned-pyromancer-resolutioncontext-source-migration — Joraga
    // Treespeaker is a bespoke [CardName]-factory creature whose sole non-mana
    // activated ability is its Level up (CR 702.87a — "Level up {1}{G}:
    // {1}{G}: Put a level counter on this. Level up only as a sorcery."). Level
    // up IS an activated ability, so Agatha's Soul Cauldron grants it to a
    // counter-bearing bearer. "Put a level counter on THIS" must place the
    // counter on the BEARER, not the exiled Joraga. The migration retargets the
    // level-counter placement onto ResolutionContext.Source (falling back to the
    // card on the legacy sync path) and marks the ability RebindSafe, so the
    // group-grant re-homes the REAL Level up ability via ActivatedAbility.
    // RebindTo (CR 707.2 / 613.1f). "Put a level counter on this" is outside the
    // OracleActivatedAbilityBinder reconstructable set (its self-counter shape
    // is +1/+1 only), so the RebindTo of the real ability is the sole sound
    // re-home (the Skithiryx-class case).
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_JoragaTreespeaker_LevelCounterToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var joraga = (Creature)_game.Game.CreateCard(alice, "Joraga Treespeaker");
        var realAbilities = joraga.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Joraga Treespeaker has exactly one non-mana activated ability — its Level up");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Joraga Level up ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, joraga, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Joraga so the only way the
        // ability is granted is via RebindTo of the real ability — the oracle-
        // rebuild fallback cannot reconstruct "Put a level counter on this", so
        // if the grant still depended on it nothing would be emitted and this
        // test would fail.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), joraga);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Joraga Treespeaker's real Level up ability is re-homed via RebindTo");
        var levelUp = granted[0];
        levelUp.Source.Should().BeSameAs(bearer,
            "the re-homed Level up ability is sourced on the BEARER (CR 707.2)");
        levelUp.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // Resolving the re-homed ability puts a level counter on the BEARER,
        // never the exiled Joraga Treespeaker — ResolutionContext.Source =
        // bearer.
        var bearerLevelsBefore = bearer.Counters.Count(CounterType.Level);
        var joragaLevelsBefore = joraga.Counters.Count(CounterType.Level);

        await levelUp.ResolveAsync(agent: null, game: null);

        bearer.Counters.Count(CounterType.Level).Should().Be(bearerLevelsBefore + 1,
            "the re-homed Level up ability adds a level counter to the BEARER");
        joraga.Counters.Count(CounterType.Level).Should().Be(joragaLevelsBefore,
            "the exiled imprinted Joraga Treespeaker never receives the level counter");
    }

    [Fact]
    public async Task BespokeLevelUp_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still puts the level counter on its OWN
        // source on the normal (un-rebound) resolution path —
        // ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var joraga = (Creature)_game.Game.CreateCard(alice, "Joraga Treespeaker");
        _game.Place(alice, joraga, ZoneType.Library);
        zones.MoveCard(joraga, ZoneType.Library, ZoneType.Battlefield, alice);

        var levelUp = joraga.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var before = joraga.Counters.Count(CounterType.Level);

        await levelUp.ResolveAsync(agent: null, game: null);

        joraga.Counters.Count(CounterType.Level).Should().Be(before + 1,
            "resolving the un-rebound Level up ability adds the counter to its own source");
    }

    // -----------------------------------------------------------------------
    // agatha-oracle-shape-scavenging-ooze-exile-gy-pump-gain — Mother of Runes
    // is a bespoke [CardName]-factory creature whose sole activated ability
    // ("{T}: Target creature you control gains protection from the color of
    // your choice until end of turn.") is OUTSIDE the
    // OracleActivatedAbilityBinder reconstructable set — a chosen-colour
    // protection grant is not a parseable shape. The migration reads the chosen
    // target off ResolutionContext.ChosenTargets and "you" (the grant-quality
    // controller) off ctx.Controller — rather than capturing a captured ability
    // handle / `owner` — and marks the ability RebindSafe, so Agatha's group-
    // grant re-homes the REAL ability onto a counter-bearing bearer via
    // ActivatedAbility.RebindTo (CR 707.2 / 613.1f) — the {T} cost taps the
    // BEARER and "you" is the BEARER's controller, never the exiled Mother of
    // Runes. The protection grant is self-sourced on the chosen TARGET, so the
    // re-home does not re-read Mother of Runes.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_MotherOfRunes_ProtectionGrantToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var mother = MotherOfRunesFactory.Create(alice);
        var realAbilities = mother.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Mother of Runes has exactly one non-mana activated ability — the {T} protection grant");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Mother of Runes ability reads ResolutionContext.ChosenTargets/Controller and is RebindSafe");
        _game.Place(alice, mother, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), mother);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Mother of Runes' real protection-grant ability is re-homed via RebindTo");
        var grantAbility = granted[0];
        grantAbility.Source.Should().BeSameAs(bearer,
            "the re-homed grant ability is sourced on the BEARER (CR 707.2)");
        grantAbility.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // The bearer (a creature Alice controls, with ActiveEffects wired)
        // is the chosen target — "target creature you control" off the
        // re-homed controller.
        grantAbility.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bearer } });

        Majik.Core.Rules.Protection.HasProtectionFromColor(bearer, Majik.Core.ValueObjects.ManaColor.White)
            .Should().BeFalse("the bearer has no protection before the grant resolves");

        await grantAbility.ResolveAsync(agent: null, game: null);

        Majik.Core.Rules.Protection.HasProtectionFromColor(bearer, Majik.Core.ValueObjects.ManaColor.White)
            .Should().BeTrue(
                "the re-homed grant gives the chosen BEARER protection from white (self-sourced on the target)");
    }

    [Fact]
    public async Task BespokeProtectionGrant_ResolvesOnChosenTargetWhenNotRebound()
    {
        // Sanity: the migrated effect still grants protection to the CHOSEN
        // target on the normal (un-rebound) resolution path — it reads
        // ResolutionContext.ChosenTargets, not a captured ability handle.
        var alice = _game.Alice;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var mother = MotherOfRunesFactory.Create(alice);
        _game.Place(alice, mother, ZoneType.Library);
        zones.MoveCard(mother, ZoneType.Library, ZoneType.Battlefield, alice);
        mother.ActiveEffects = effects;

        var grant = mother.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);
        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { mother } });

        await grant.ResolveAsync(agent: null, game: null);

        Majik.Core.Rules.Protection.HasProtectionFromColor(mother, Majik.Core.ValueObjects.ManaColor.White)
            .Should().BeTrue(
                "the un-rebound grant gives the chosen target (Mother of Runes itself) protection from white");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-resolutioncontext-source-migration-batch — Spikeshot
    // Goblin is a bespoke [CardName]-factory creature whose sole activated
    // ability ("{R}, {T}: This creature deals damage equal to its power to any
    // target.") is OUTSIDE the OracleActivatedAbilityBinder reconstructable set
    // — a "damage equal to its power" pinger is not a parseable fixed-amount
    // shape. The migration reads the source's power off
    // ResolutionContext.Source and the chosen target off ctx.ChosenTargets
    // (rather than capturing `card` / a captured ability handle) and marks the
    // ability RebindSafe, so Agatha's group-grant re-homes the REAL ping onto a
    // counter-bearing bearer via ActivatedAbility.RebindTo (CR 707.2 / 613.1f)
    // — the damage scales with the BEARER's power and the {T} taps the BEARER,
    // never the exiled Spikeshot Goblin.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_SpikeshotGoblin_PingToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var spikeshot = (Creature)_game.Game.CreateCard(alice, "Spikeshot Goblin");
        var realAbilities = spikeshot.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Spikeshot Goblin has exactly one non-mana activated ability — the ping");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Spikeshot Goblin ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, spikeshot, ZoneType.Graveyard);

        // Bearer with base power 4 (+ the SeatedBearer +1/+1 counter = 5 live
        // power) so the ping deals the BEARER's power (5), not Spikeshot's
        // printed 1 — proving the migrated effect reads ctx.Source's power.
        var bearer = SeatedBearer(alice, effects, zones, power: 4, toughness: 4);
        bearer.Power.Should().Be(5, "Counter Bear base 4/4 + the +1/+1 counter SeatedBearer adds");

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), spikeshot);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Spikeshot Goblin's real ping is re-homed via RebindTo");
        var ping = granted[0];
        ping.Source.Should().BeSameAs(bearer,
            "the re-homed ping is sourced on the BEARER (CR 707.2)");
        ping.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        ping.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Tap)
            .Which.Description.Should().Contain("Tap",
                "the {T} cost is auto-re-homed to the bearer by RebindTo (Stage 1)");

        // A creature to absorb the ping; the damage should equal the BEARER's
        // power (5), not the exiled Spikeshot's printed power (1).
        var victim = new Creature("Victim", "1G", 6, 6);
        _game.Place(alice, victim, ZoneType.Library);
        zones.MoveCard(victim, ZoneType.Library, ZoneType.Battlefield, alice);

        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { victim } });

        await ping.ResolveAsync(agent: null, game: null);

        victim.Damage.Should().Be(5,
            "the re-homed ping dealt damage equal to the BEARER's power (5), not Spikeshot's printed 1");
    }

    [Fact]
    public async Task BespokePowerPinger_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still reads its OWN source's power on the
        // normal (un-rebound) resolution path — ResolutionContext.Source = card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var spikeshot = (Creature)_game.Game.CreateCard(alice, "Spikeshot Goblin");
        _game.Place(alice, spikeshot, ZoneType.Library);
        zones.MoveCard(spikeshot, ZoneType.Library, ZoneType.Battlefield, alice);

        var ping = spikeshot.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var victim = new Creature("Victim", "1G", 5, 5);
        _game.Place(alice, victim, ZoneType.Library);
        zones.MoveCard(victim, ZoneType.Library, ZoneType.Battlefield, alice);

        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { victim } });

        await ping.ResolveAsync(agent: null, game: null);

        victim.Damage.Should().Be(1,
            "the un-rebound ping deals damage equal to its own source's power (Spikeshot's 1)");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-resolutioncontext-source-migration-batch — Goblin Welder
    // is a bespoke [CardName]-factory creature whose sole activated ability
    // ("{T}: ... that player sacrifices the artifact they control and returns
    // the artifact card from their graveyard to the battlefield") is OUTSIDE
    // the OracleActivatedAbilityBinder reconstructable set. The effect body
    // already captured no authoring permanent / player (it scans the live
    // game's graveyards via ctx.Game.AllPlayers) and the sole cost is an
    // AdditionalCost.Tap that RebindTo re-homes automatically (Stage 1), so the
    // migration is a pure RebindSafe annotation — Agatha's group-grant re-homes
    // the REAL weld onto a counter-bearing bearer via ActivatedAbility.RebindTo
    // (CR 707.2 / 613.1f); the {T} taps the BEARER, never the exiled Welder.
    // -----------------------------------------------------------------------

    [Fact]
    public void Grant_RebindsBespokeFactoryCreature_GoblinWelder_WeldToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var welder = GoblinWelderFactory.Create(alice);
        var realAbilities = welder.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Goblin Welder has exactly one non-mana activated ability — the weld");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Goblin Welder ability captures no source and is RebindSafe");
        _game.Place(alice, welder, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), welder);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Goblin Welder's real weld ability is re-homed via RebindTo");
        var weld = granted[0];
        weld.Source.Should().BeSameAs(bearer,
            "the re-homed weld ability is sourced on the BEARER (CR 707.2)");
        weld.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        weld.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Tap)
            .Which.Description.Should().Contain("Tap",
                "the {T} cost is auto-re-homed to the bearer by RebindTo (Stage 1)");
    }

    // -----------------------------------------------------------------------
    // agatha-adapt-rebind — Pteramander's "{7}{U}: Adapt 4" (CR 702.116) is a
    // bespoke [CardName]-factory activated ability whose effect previously
    // captured the source card in its closure for BOTH the "no +1/+1 counters"
    // gate (CR 702.116b) and the counter placement (CR 702.116a). Migrated to
    // read ResolutionContext.Source for both, marked RebindSafe, so Agatha's
    // group-grant re-homes the REAL Adapt ability to a counter-bearing bearer
    // via ActivatedAbility.RebindTo (CR 707.2 / 613.1f). Adapt is OUTSIDE the
    // OracleActivatedAbilityBinder reconstructable set, so the RebindTo of the
    // real ability is the only sound re-home.
    // -----------------------------------------------------------------------

    [Fact]
    public void Grant_RebindsBespokeFactoryCreature_Pteramander_AdaptToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the {7}{U} Adapt 4) is now RebindSafe
        // (reads ResolutionContext.Source). Adapt is not reconstructable from
        // oracle text, so the RebindTo of the real ability is the only sound
        // re-home.
        var pteramander = (Creature)_game.Game.CreateCard(alice, "Pteramander");
        pteramander.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .Should().OnlyContain(a => a.RebindSafe,
                "the migrated Pteramander Adapt ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, pteramander, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), pteramander);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Pteramander's real Adapt ability is re-homed via RebindTo");
        var adapt = granted[0];
        adapt.Source.Should().BeSameAs(bearer,
            "the re-homed Adapt ability is sourced on the BEARER (CR 707.2)");
        adapt.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
    }

    [Fact]
    public async Task AdaptRebind_PlacesCountersOnBearer_NotExiledCard()
    {
        // The gate + placement read ResolutionContext.Source. Re-home the real
        // Adapt ability onto a COUNTER-LESS permanent and resolve it: the four
        // +1/+1 counters land on the BEARER, never the exiled Pteramander.
        var alice = _game.Alice;
        var pteramander = (Creature)_game.Game.CreateCard(alice, "Pteramander");
        var adapt = pteramander.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var bearer = new Creature("Adapt Bearer", "1G", 2, 2);
        _game.Place(alice, bearer);

        var rebound = adapt.RebindTo(bearer, alice);
        await rebound.ResolveAsync(agent: null, game: null);

        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(PteramanderFactory.AdaptAmount,
            "Adapt 4 (CR 702.116a) places four +1/+1 counters on the BEARER (ResolutionContext.Source)");
        pteramander.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0,
            "the exiled imprinted Pteramander never receives the counters");
    }

    [Fact]
    public async Task AdaptRebind_FizzlesReadingBearerCounters_NotExiledCard()
    {
        // CR 702.116b — the "no +1/+1 counters" gate reads the BEARER (the
        // rebound source), not the exiled card. A bearer that already carries a
        // +1/+1 counter fizzles, even though the exiled Pteramander has none.
        var alice = _game.Alice;
        var pteramander = (Creature)_game.Game.CreateCard(alice, "Pteramander");
        var adapt = pteramander.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var bearer = new Creature("Counterful Bearer", "1G", 2, 2);
        _game.Place(alice, bearer);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 1);

        var rebound = adapt.RebindTo(bearer, alice);
        await rebound.ResolveAsync(agent: null, game: null);

        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "the gate read the BEARER's existing counter and fizzled (CR 702.116b)");
    }

    [Fact]
    public async Task Adapt_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still places counters on its OWN source on
        // the normal (un-rebound) resolution path — ResolutionContext.Source =
        // the card.
        var alice = _game.Alice;
        var pteramander = (Creature)_game.Game.CreateCard(alice, "Pteramander");
        _game.Place(alice, pteramander);
        var adapt = pteramander.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        await adapt.ResolveAsync(agent: null, game: null);

        pteramander.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(PteramanderFactory.AdaptAmount,
            "resolving the un-rebound Adapt places counters on its own source");
    }

    // -----------------------------------------------------------------------
    // agatha-rebind-steel-hellkite-variable-x-sweep — Steel Hellkite is a
    // bespoke [CardName]-factory artifact creature with TWO non-mana activated
    // abilities, BOTH now RebindSafe:
    //   * "{2}: This creature gets +1/+0 until end of turn." — reads
    //     ResolutionContext.Source for the pump subject (migrated earlier).
    //   * "{X}: Destroy each nonland permanent with mv X whose controller was
    //     dealt combat damage by THIS CREATURE this turn." — the combat-victim
    //     tracker is now keyed by the damage-SOURCE permanent and the sweep
    //     reads its victim set + X off the live ResolutionContext, so re-homing
    //     it to a BEARER uses the BEARER's combat-damage linkage.
    // Agatha's group-grant re-homes BOTH real abilities onto a counter-bearing
    // bearer via ActivatedAbility.RebindTo (CR 707.2 / 613.1f).
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_SteelHellkite_BothAbilitiesToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var hellkite = (Creature)_game.Game.CreateCard(alice, "Steel Hellkite");
        // BOTH the pump and the {X} destroy-sweep are now RebindSafe.
        hellkite.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .Should().OnlyContain(a => a.RebindSafe,
                "both Steel Hellkite non-mana abilities read the live ResolutionContext and are RebindSafe");
        _game.Place(alice, hellkite, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones, power: 4, toughness: 4);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), hellkite);

        var granted = GrantedActivated(bearer);
        granted.Should().HaveCount(2,
            "BOTH of Steel Hellkite's real activated abilities are re-homed via RebindTo");
        granted.Should().OnlyContain(a => ReferenceEquals(a.Source, bearer),
            "every re-homed ability is sourced on the BEARER (CR 707.2)");

        // The pump re-homed to the bearer: base 4/4 + the SeatedBearer +1/+1
        // counter = 5/5 before the pump. Resolve via the ability path
        // (ResolutionContext.Source = the bearer) so the reused effect
        // re-sources itself.
        var pump = granted.Single(a =>
            a.Costs.OfType<Majik.Core.Costs.ManaCostCost>().Any(m => m.Description == "2"));
        var powerBefore = bearer.GetPower();
        await pump.ResolveAsync(agent: null, game: null);
        bearer.GetPower().Should().Be(powerBefore + 1,
            "the re-homed +1/+0 pumped the BEARER, not the exiled Steel Hellkite");
    }

    [Fact]
    public void BespokeSteelHellkitePump_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated pump still pumps its OWN source on the normal
        // (un-rebound) resolution path — ResolutionContext.Source = card.
        var alice = _game.Alice;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var hellkite = (Creature)_game.Game.CreateCard(alice, "Steel Hellkite");
        _game.Place(alice, hellkite, ZoneType.Library);
        zones.MoveCard(hellkite, ZoneType.Library, ZoneType.Battlefield, alice);
        hellkite.ActiveEffects = effects;

        // Select the PUMP specifically (the {2} ability) — both non-mana
        // abilities are now RebindSafe.
        var pump = hellkite.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<Majik.Core.Costs.ManaCostCost>()
                .Any(m => m.Description == "2"));

        var powerBefore = hellkite.GetPower();
        foreach (var effect in pump.Effects) effect.Execute();
        hellkite.GetPower().Should().Be(powerBefore + 1,
            "the un-rebound pump pumps its own source (Steel Hellkite)");
    }

    // -----------------------------------------------------------------------
    // agatha-stale-body-rewrite-then-migrate — Etched Oracle is a bespoke
    // [CardName]-factory artifact creature. Its "{1}, Remove four +1/+1
    // counters from this creature: Target player draws three cards." ability
    // now declares the counter-removal as an AdditionalCost.RemoveCounters
    // cost (additional-cost-remove-counters-primitive). That cost is
    // re-source-safe (rebinds via AdditionalCost.RebindSource), and the draw
    // reads its target/controller off the ResolutionContext, so the whole
    // ability is RebindSafe — Agatha's group-grant re-homes the REAL ability
    // onto a counter-bearing bearer via ActivatedAbility.RebindTo
    // (CR 707.2 / 613.1f); the cost's counters come off the BEARER.
    // -----------------------------------------------------------------------

    [Fact]
    public void Grant_RebindsBespokeFactoryCreature_EtchedOracle_DrawToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var oracle = (Creature)_game.Game.CreateCard(alice, "Etched Oracle");
        var realAbilities = oracle.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Etched Oracle has exactly one non-mana activated ability — the each-player-draw");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Etched Oracle ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, oracle, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), oracle);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Etched Oracle's real each-player-draw ability is re-homed via RebindTo");
        var draw = granted[0];
        draw.Source.Should().BeSameAs(bearer,
            "the re-homed ability is sourced on the BEARER (CR 707.2)");
        draw.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
    }

    [Fact]
    public async Task BespokeEtchedOracle_RemovesCountersFromOwnSourceWhenNotRebound()
    {
        // Sanity: on the normal (un-rebound) path the DECLARED counter-removal
        // cost (AdditionalCost.RemoveCounters) comes off the ability's OWN
        // source, and the resolve effect draws three for the controller (the
        // no-target fallback). Stack four +1/+1 counters, pay the declared cost,
        // resolve, expect them removed and the controller to draw three.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var oracle = (Creature)_game.Game.CreateCard(alice, "Etched Oracle");
        oracle.Counters.Add(CounterType.PlusOnePlusOne, 4);
        _game.Place(alice, oracle, ZoneType.Library);
        zones.MoveCard(oracle, ZoneType.Library, ZoneType.Battlefield, alice);

        // Three cards to draw.
        for (var i = 0; i < 3; i++)
        {
            var c = new Creature($"Card{i}", "G", 1, 1);
            _game.Place(alice, c, ZoneType.Library);
        }

        var ability = oracle.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        // Pay the DECLARED counter-removal cost (CR 118.3), then resolve.
        var counterCost = ability.Costs
            .OfType<Majik.Core.Costs.AdditionalCost>()
            .Single(c => c.CostType == Majik.Core.Costs.AdditionalCostType.RemoveCounters);
        new Majik.Core.Costs.CostPayment().PayCosts(alice, new[] { (Majik.Core.Costs.ICost)counterCost });

        await ability.ResolveAsync(agent: null, game: null);

        oracle.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0,
            "the declared counter-removal cost removed four +1/+1 counters from its own source");
        alice.Zones.Hand.GetCards().Count().Should().Be(3,
            "the controller drew three cards (no-target fallback)");
    }

    // -----------------------------------------------------------------------
    // agatha-oracle-shape-remove-counters-each-player-draws — the
    // OracleActivatedAbilityBinder now reconstructs a counter-removal cost token
    // ("Remove N +1/+1 counters from this creature") inside its cost grammar, so
    // the FALLBACK oracle-rebuild path (an arbitrary imprinted creature with the
    // Etched-Oracle-style shape but NO bespoke [CardName] factory) re-homes the
    // ability soundly: the declared AdditionalCost.RemoveCounters comes off the
    // BEARER (CR 118.3 / 707.2), and the existing draw verbs ride on top. This is
    // the soundly-reconstructable oracle shape the deferral asked for — the
    // counter-removal cost is re-source-safe (rebinds onto the new bearer via
    // AdditionalCost.RebindSource), exactly like the bespoke Etched Oracle.
    // -----------------------------------------------------------------------

    [Fact]
    public void Grant_NonMana_RemoveCountersTargetPlayerDraw_RehomesCostAndDrawToBearer()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Imprinted creature with the Etched-Oracle-style shape but WITHOUT a
        // bespoke factory (a generic stub), so the only way Agatha re-homes its
        // ability is the OracleActivatedAbilityBinder reconstruction path.
        var stub = new Creature("Counter Sage Stub", "4", 0, 0);
        _game.Place(alice, stub, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);
        // Give the bearer enough +1/+1 counters to pay the reconstructed cost.
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 4);

        // Cards on BOB's library — the chosen target player draws their own.
        for (var i = 0; i < 3; i++)
        {
            var c = new Card($"Bob Lib {i}", "");
            _game.Place(bob, c, ZoneType.Library);
        }

        var cauldron = GrantingCauldron(alice, effects, bus,
            OracleStub(("Counter Sage Stub",
                "{1}, Remove four +1/+1 counters from this creature: Target player draws three cards.")));
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), stub);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the binder reconstructs the remove-counters target-player-draw shape and re-homes it");
        var draw = granted[0];
        draw.Source.Should().BeSameAs(bearer,
            "the granted ability is re-homed to the BEARER, not the exiled card (CR 707.2)");

        // The mana leg is the {1}; the counter-removal leg is a declared
        // AdditionalCost.RemoveCounters re-homed onto the BEARER.
        draw.Costs.OfType<ManaCostCost>().Should().ContainSingle(
            "the {1} mana leg is reconstructed");
        var counterCost = draw.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.RemoveCounters)
            .Subject;
        counterCost.CounterType.Should().Be(CounterType.PlusOnePlusOne,
            "the reconstructed cost removes +1/+1 counters");
        counterCost.CounterAmount.Should().Be(4,
            "the reconstructed cost removes the stated four counters");
        counterCost.Permanent.Should().BeSameAs(bearer,
            "the counter-removal cost is re-homed onto the BEARER (CR 707.2), not the exiled card");

        // Pay the declared cost off the BEARER, then choose BOB and resolve:
        // the chosen player draws from THEIR OWN library.
        new Majik.Core.Costs.CostPayment().PayCosts(
            alice, new[] { (Majik.Core.Costs.ICost)counterCost });
        bearer.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "paying the reconstructed cost removed four +1/+1 counters from the BEARER (5 → 1)");

        draw.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bob } });
        var bobHandBefore = bob.Zones.Hand.GetCards().Count();
        var aliceHandBefore = alice.Zones.Hand.GetCards().Count();
        foreach (var effect in draw.Effects) effect.Execute();
        bob.Zones.Hand.GetCards().Count().Should().Be(bobHandBefore + 3,
            "the re-homed \"target player draws three cards\" draws three for the CHOSEN player");
        alice.Zones.Hand.GetCards().Count().Should().Be(aliceHandBefore,
            "only the chosen target player draws — the controller does not");
    }

    // -----------------------------------------------------------------------
    // etched-oracle-variable-x-counter-removal-rebind (Pteramander leg) —
    // Pteramander is a bespoke [CardName]-factory creature whose Adapt 4
    // activated ability carries a GraveyardReducedManaCost ("{7}{U}; this
    // ability costs {1} less for each instant/sorcery in your graveyard").
    // The cost captures the source card to count "your graveyard" (CR 118.5).
    // Before this seam, an Agatha-granted Adapt re-homed its EFFECT + counter
    // gate to the bearer (RebindSafe) but the GraveyardReducedManaCost was a
    // plain ManaCostCost that passed THROUGH RebindTo untouched — still bound to
    // the exiled Pteramander, so the reduction read the WRONG graveyard. The
    // cost now implements IRebindableCost, so RebindTo (CR 707.2 / 613.1f)
    // swaps its captured source onto the BEARER.
    // -----------------------------------------------------------------------

    [Fact]
    public void Grant_RebindsBespokeFactoryCreature_Pteramander_ReducedCostHomedToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its Adapt
        // ability reads ResolutionContext.Source (RebindSafe) and carries the
        // GraveyardReducedManaCost the oracle-rebuild fallback cannot reconstruct.
        var pteramander = (Creature)_game.Game.CreateCard(alice, "Pteramander");
        var realAbility = pteramander.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);
        realAbility.RebindSafe.Should().BeTrue(
            "the Pteramander Adapt ability reads ResolutionContext.Source and is RebindSafe");
        realAbility.Costs.OfType<PteramanderFactory.GraveyardReducedManaCost>()
            .Single().Source.Should().BeSameAs(pteramander,
                "before re-home the reduction is bound to Pteramander's own source");
        _game.Place(alice, pteramander, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), pteramander);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Pteramander's real Adapt ability is re-homed via RebindTo");
        var adapt = granted[0];
        adapt.Source.Should().BeSameAs(bearer,
            "the re-homed ability is sourced on the BEARER (CR 707.2)");

        var reducedCost = adapt.Costs
            .OfType<PteramanderFactory.GraveyardReducedManaCost>()
            .Should().ContainSingle(
                "the graveyard-reducing mana cost is re-homed, not dropped")
            .Subject;
        reducedCost.Source.Should().BeSameAs(bearer,
            "the GraveyardReducedManaCost is re-homed onto the BEARER (CR 707.2 / 613.1f) " +
            "so the {1}-less-per-instant/sorcery reduction reads the bearer's controller's graveyard");
    }

    [Fact]
    public void Pteramander_ReducedCost_ReadsOwnSourceWhenNotRebound()
    {
        // Sanity: on the normal (un-rebound) path the GraveyardReducedManaCost
        // is bound to Pteramander itself, and RebindTo against a non-matching
        // source is a no-op (returns the same instance — purity).
        var alice = _game.Alice;
        var pteramander = (Creature)_game.Game.CreateCard(alice, "Pteramander");

        var cost = pteramander.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility)
            .Costs.OfType<PteramanderFactory.GraveyardReducedManaCost>()
            .Single();

        cost.Source.Should().BeSameAs(pteramander);

        var someoneElse = new Creature("Bystander", "1G", 2, 2);
        cost.RebindTo(someoneElse, pteramander).Should().BeSameAs(cost,
            "RebindTo against a non-matching old source returns the same instance (pure no-op)");
    }

    // -----------------------------------------------------------------------
    // agatha-oracle-shape-yawgmoth-pay-life-counter-pump-loop — Yawgmoth, Thran
    // Physician is a bespoke [CardName]-factory creature whose activated ability
    // ("Pay 1 life, Sacrifice another creature: Put a -1/-1 counter on up to one
    // target creature and draw a card") has a TWO-leg non-tap cost (pay 1 life +
    // sacrifice another creature) and a "draw a card" rider that previously
    // captured the original owner. Migrated to read ResolutionContext.Controller
    // for the draw + marked RebindSafe; the SacrificeAnotherCreatureCost now
    // implements IRebindableCost so RebindTo re-homes its captured source. The
    // oracle-rebuild fallback CANNOT reconstruct this multi-leg cost shape, so
    // the PRIMARY RebindTo path of the REAL ability is the only sound re-home.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Yawgmoth_DrawToBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // activated ability is now RebindSafe (reads ResolutionContext.Source /
        // Controller) and carries the multi-leg pay-life + sacrifice-another cost
        // the oracle-rebuild fallback cannot reconstruct.
        var yawg = (Creature)_game.Game.CreateCard(alice, "Yawgmoth, Thran Physician");
        var realAbility = yawg.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.Any(c => c is Majik.Core.Costs.SacrificeAnotherCreatureCost));
        realAbility.RebindSafe.Should().BeTrue(
            "the migrated Yawgmoth ability reads ResolutionContext.Source / Controller and is RebindSafe");
        _game.Place(alice, yawg, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING for Yawgmoth so the only way the
        // ability is granted is via RebindTo of the real ability — if the grant
        // depended on the oracle fallback, nothing would be emitted for this
        // multi-leg-cost ability and this test would fail.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), yawg);

        var granted = GrantedActivated(bearer);
        granted.Should().HaveCount(2,
            "both of Yawgmoth's real activated abilities are re-homed via RebindTo "
            + "(the sacrifice ability and {B}{B}, Discard a card: Proliferate)");
        granted.Should().OnlyContain(a => ReferenceEquals(a.Source, bearer));
        var rehomed = granted.Single(a => a.Costs.Any(c => c is Majik.Core.Costs.SacrificeAnotherCreatureCost));
        rehomed.Source.Should().BeSameAs(bearer,
            "the re-homed ability is sourced on the BEARER (CR 707.2)");
        rehomed.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // The sacrifice-another cost was re-homed: it now excludes the BEARER
        // (the new source), not the exiled Yawgmoth.
        var sac = rehomed.Costs.OfType<Majik.Core.Costs.SacrificeAnotherCreatureCost>().Single();
        sac.EligiblePermanents(alice).Should().NotContain(bearer,
            "the re-homed sacrifice-another cost excludes the BEARER (its new source)");

        // The pay-life leg survives.
        rehomed.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().Contain(c => c.Description.Contains("1 life"),
                "the pay-1-life leg survives the rebind");

        // Resolving the re-homed ability draws a card for the BEARER's controller
        // (ResolutionContext.Controller = bearer's controller), never the exiled
        // Yawgmoth's owner via a captured closure.
        var top = new Card("Swamp", "");
        _game.Place(alice, top, ZoneType.Library);
        await rehomed.ResolveAsync(agent: null, game: null);
        alice.Zones.Hand.GetCards().Should().Contain(top,
            "the re-homed draw reads ResolutionContext.Controller (the bearer's controller)");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-factory-resolutioncontext-source-migration-endbringer-
    // reckoner — Endbringer is a bespoke [CardName]-factory creature whose
    // three activated abilities ({T}: 1 damage to any target / {C},{T}: target
    // creature can't attack or block this turn / {C}{C},{T}: draw a card) are
    // OUTSIDE the OracleActivatedAbilityBinder reconstructable set. The
    // migration retargets each effect to read its chosen target off
    // ResolutionContext.ChosenTargets (and the damage source / draw player off
    // ctx.Source / ctx.Controller) and marks all three RebindSafe, so Agatha's
    // group-grant re-homes the REAL abilities (and their {T} costs, auto-re-
    // homed by RebindTo Stage 1) onto a counter-bearing bearer via
    // ActivatedAbility.RebindTo (CR 707.2 / 613.1f) — the {T} taps the BEARER,
    // never the exiled Endbringer.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Endbringer_AllThreeAbilitiesToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var endbringer = (Creature)_game.Game.CreateCard(alice, "Endbringer");
        var realAbilities = endbringer.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().HaveCount(3,
            "Endbringer has three activated abilities: ping, target-player-draw, tap-target");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "all migrated Endbringer abilities read ResolutionContext.Source/ChosenTargets and are RebindSafe");
        _game.Place(alice, endbringer, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub returns NOTHING for Endbringer so the only re-home path is
        // RebindTo of the real abilities — the binder fallback cannot
        // reconstruct a "1 damage to any target" pinger / tap-target form.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), endbringer);

        var granted = GrantedActivated(bearer);
        granted.Should().HaveCount(3,
            "all three of Endbringer's real abilities are re-homed via RebindTo");
        granted.Should().OnlyContain(a => ReferenceEquals(a.Source, bearer),
            "every re-homed ability is sourced on the BEARER (CR 707.2)");
        granted.Should().OnlyContain(a => a.RebindSafe,
            "RebindTo preserves the re-source provenance");

        // Resolve the re-homed PING against a victim — the damage is sourced
        // from the BEARER (ctx.Source), never the exiled Endbringer.
        var ping = granted.Single(a => a.Effects.Any(e =>
            e.Description.Contains("damage", StringComparison.OrdinalIgnoreCase)));
        var victim = new Creature("Victim", "1G", 5, 5);
        _game.Place(alice, victim, ZoneType.Library);
        zones.MoveCard(victim, ZoneType.Library, ZoneType.Battlefield, alice);
        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { victim } });
        await ping.ResolveAsync(agent: null, game: null);
        victim.Damage.Should().Be(1, "the re-homed ping deals 1 damage to its chosen target");

        // Resolve the re-homed CAN'T-ATTACK-OR-BLOCK against a creature — the
        // restriction registers on the target's own ContinuousEffectsService.
        var restrictAbility = granted.Single(a => a.Effects.Any(e =>
            e.Description.Contains("can't attack or block", StringComparison.OrdinalIgnoreCase)));
        var restrictVictim = new Creature("Restricted", "1G", 2, 2);
        restrictVictim.SetOwner(alice);
        var victimEffects = _game.Services.Effects;
        restrictVictim.ActiveEffects = victimEffects;
        _game.Place(alice, restrictVictim, ZoneType.Library);
        zones.MoveCard(restrictVictim, ZoneType.Library, ZoneType.Battlefield, alice);
        restrictAbility.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { restrictVictim } });
        await restrictAbility.ResolveAsync(agent: null, game: null);
        victimEffects.HasRestriction(restrictVictim, Majik.Core.Effects.CombatRestriction.CannotAttack)
            .Should().BeTrue("the re-homed restriction makes the chosen creature unable to attack");
        victimEffects.HasRestriction(restrictVictim, Majik.Core.Effects.CombatRestriction.CannotBlock)
            .Should().BeTrue("the re-homed restriction makes the chosen creature unable to block");

        // Resolve the re-homed DRAW — draws for the BEARER's controller
        // (ResolutionContext.Controller), never the exiled Endbringer's owner
        // via a captured closure. (Here owner == controller == alice.)
        var draw = granted.Single(a => a.Effects.Any(e =>
            e.Description.Contains("draw", StringComparison.OrdinalIgnoreCase)));
        var top = new Card("Mountain", "");
        _game.Place(alice, top, ZoneType.Library);
        await draw.ResolveAsync(agent: null, game: null);
        alice.Zones.Hand.GetCards().Should().Contain(top,
            "the re-homed draw falls back to ResolutionContext.Controller (the bearer's controller)");
    }

    [Fact]
    public async Task BespokeEndbringerPing_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated ping still deals damage to its chosen target on
        // the normal (un-rebound) resolution path.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var endbringer = (Creature)_game.Game.CreateCard(alice, "Endbringer");
        _game.Place(alice, endbringer, ZoneType.Library);
        zones.MoveCard(endbringer, ZoneType.Library, ZoneType.Battlefield, alice);

        var ping = endbringer.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Effects.Any(e =>
                e.Description.Contains("damage", StringComparison.OrdinalIgnoreCase)));

        var lifeBefore = alice.LifeTotal;
        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { alice } });
        await ping.ResolveAsync(agent: null, game: null);
        alice.LifeTotal.Should().Be(lifeBefore - 1,
            "the un-rebound ping deals 1 damage to the chosen target (a player)");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-factory-resolutioncontext-source-migration-endbringer-
    // reckoner — Reckoner Bankbuster is a bespoke [CardName]-factory
    // Artifact-Vehicle (Creature shell) whose activated ability ({T}, remove a
    // charge counter: draw a card; then if no charge counters remain, create a
    // Powerstone) is OUTSIDE the OracleActivatedAbilityBinder reconstructable
    // set. The migration reads the source whose charge-counter tail-clause it
    // inspects off ResolutionContext.Source and the drawing player off that
    // source's controller (then ctx.Controller), and marks the ability
    // RebindSafe — so Agatha's group-grant re-homes the REAL "draw a card" onto
    // a counter-bearing bearer via ActivatedAbility.RebindTo (CR 707.2 /
    // 613.1f); the {T} taps the BEARER and the RemoveChargeCounterCost is
    // re-homed via IRebindableCost (Stage 1), so the tail-clause counter check
    // reads the BEARER, never the exiled Bankbuster.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Rule301_7_CauldronTakesNothingFromAVehicleCard_AndItsDrawStillRebinds()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // The factory build: the subject is its draw ability alone, and a game-built
        // Bankbuster also has its crew ability (CR 702.122a).
        var bankbuster = ReckonerBankbusterFactory.Create(alice);
        var realAbilities = bankbuster.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Reckoner Bankbuster has exactly one non-mana activated ability — the {T}, remove-counter draw");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Bankbuster ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, bankbuster, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);
        // Give the bearer a charge counter so the re-homed cost can remove one
        // and the tail-clause "no charge counters remain" branch is exercised.
        bearer.Counters.Add(CounterType.Charge, 1);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), bankbuster);

        GrantedActivated(bearer).Should().BeEmpty(
            "an uncrewed Vehicle card is not a creature card (CR 301.7), so the Cauldron grants nothing");

        // The ability itself still re-homes (what Mairsil-style borrowing uses).
        var draw = realAbilities[0].RebindTo(bearer, alice);
        draw.Source.Should().BeSameAs(bearer,
            "the re-homed draw is sourced on the BEARER (CR 707.2)");
        draw.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        draw.Costs.OfType<RemoveChargeCounterCost>().Should().ContainSingle(
            "the remove-charge-counter cost is re-homed to the bearer via IRebindableCost (Stage 1)");

        // Resolving the re-homed draw draws for the BEARER's controller, never
        // the exiled Bankbuster's owner via a captured closure.
        var top = new Card("Island", "");
        _game.Place(alice, top, ZoneType.Library);
        await draw.ResolveAsync(agent: null, game: null);
        alice.Zones.Hand.GetCards().Should().Contain(top,
            "the re-homed draw reads the source's controller (the bearer's controller)");
    }

    [Fact]
    public async Task BespokeBankbusterDraw_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated draw still draws for its own source's controller
        // on the normal (un-rebound) resolution path.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        // The factory build: the subject is its draw ability alone, and a game-built
        // Bankbuster also has its crew ability (CR 702.122a).
        var bankbuster = ReckonerBankbusterFactory.Create(alice);
        _game.Place(alice, bankbuster, ZoneType.Library);
        zones.MoveCard(bankbuster, ZoneType.Library, ZoneType.Battlefield, alice);

        var draw = bankbuster.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var top = new Card("Plains", "");
        _game.Place(alice, top, ZoneType.Library);
        await draw.ResolveAsync(agent: null, game: null);
        alice.Zones.Hand.GetCards().Should().Contain(top,
            "the un-rebound draw draws for its own source's controller");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-factory-resolutioncontext-source-migration-utility-batch
    // — three more bespoke [CardName]-factory activated abilities migrated to
    // read ResolutionContext.Source / .Controller / .ChosenTargets + marked
    // RebindSafe so Agatha's group-grant re-homes the REAL ability (incl. its
    // bespoke cost the oracle-rebuild fallback cannot reconstruct) onto a
    // counter-bearing bearer via ActivatedAbility.RebindTo (CR 707.2).
    //   - Vexing Shusher: "{R/G}: Target spell can't be countered."
    //   - Insolent Neonate: "Discard a card, Sacrifice this creature: Draw."
    //   - Mausoleum Wanderer: "Sacrifice ~: Counter target instant/sorcery
    //     unless its controller pays {X}, where X is THIS CREATURE's power."
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_VexingShusher_ToBearer()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // "{R/G}: target spell can't be countered" ability is now RebindSafe.
        var shusher = (Creature)_game.Game.CreateCard(alice, "Vexing Shusher");
        shusher.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility)
            .RebindSafe.Should().BeTrue(
                "the migrated Vexing Shusher grant reads ResolutionContext targets and is RebindSafe");
        _game.Place(alice, shusher, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), shusher);

        var grant = GrantedActivated(bearer).Single(a =>
            a.TargetRequests.Any(t => t.Description.Contains("target spell")));
        grant.Source.Should().BeSameAs(bearer, "the grant is re-homed to the BEARER (CR 707.2)");
        grant.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // Bob casts a counterable instant. The re-homed grant stamps it
        // uncounterable (the grant targets a spell, not the source — re-home
        // affects the chosen spell regardless of which permanent is the source).
        var bolt = new Majik.Core.Cards.Instant("Lightning Bolt", "{R}");
        bolt.SetOwner(bob);
        bolt.SetController(bob);
        _game.Place(bob, bolt, ZoneType.Stack);
        var stack = _game.Services.Stack;
        var boltSpell = new Majik.Core.Spells.Spell(bolt, bob);
        stack.Push(boltSpell);
        boltSpell.CannotBeCountered.Should().BeFalse("counterable before the grant resolves");

        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { boltSpell } });
        var game = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice, bob },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: stack);
        await grant.ResolveAsync(agent: null, game: game);

        boltSpell.CannotBeCountered.Should().BeTrue(
            "the re-homed grant stamps the chosen spell uncounterable (CR 701.5b)");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_InsolentNeonate_ToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // "Discard a card, Sacrifice this creature: Draw a card" ability is now
        // RebindSafe (its bespoke DiscardACardCost is reused verbatim by
        // RebindTo; the sacrifice cost re-homes via AdditionalCost.RebindSource).
        var neonate = (Creature)_game.Game.CreateCard(alice, "Insolent Neonate");
        neonate.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility)
            .RebindSafe.Should().BeTrue(
                "the migrated Insolent Neonate ability reads ResolutionContext.Source/.Controller and is RebindSafe");
        _game.Place(alice, neonate, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), neonate);

        var draw = GrantedActivated(bearer).Single(a =>
            a.Costs.OfType<Majik.Core.Costs.DiscardACardCost>().Any());
        draw.Source.Should().BeSameAs(bearer, "the ability is re-homed to the BEARER (CR 707.2)");
        draw.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // STAGE 1 — the Sacrifice cost re-homes to the BEARER.
        draw.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Single(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Sacrifice)
            .Description.Should().Contain(bearer.Name,
                "the sacrifice cost re-homes to the bearer (AdditionalCost.RebindSource)");

        // Resolving the re-homed ability sacrifices the BEARER and draws for the
        // bearer's controller — never the exiled Insolent Neonate.
        var top = new Card("Plains", "");
        _game.Place(alice, top, ZoneType.Library);

        bearer.Zone.Should().Be(ZoneType.Battlefield, "the bearer is alive before resolution");
        await draw.ResolveAsync(agent: null, game: null);

        bearer.Zone.Should().Be(ZoneType.Graveyard,
            "the re-homed ability sacrifices the BEARER (ResolutionContext.Source), not the exiled Neonate");
        neonate.Zone.Should().Be(ZoneType.Exile,
            "the imprinted Neonate stays in exile under the Cauldron, untouched by the re-homed sac");
        alice.Zones.Hand.GetCards().Should().Contain(top,
            "the re-homed draw draws for the BEARER's controller (ResolutionContext.Controller)");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_MausoleumWanderer_ToBearer_XReadsBearerPower()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // "Sacrifice ~: counter unless pay X" ability is now RebindSafe (the
        // sacrifice cost re-homes via RebindSource; X reads the source's power).
        var wanderer = (Creature)_game.Game.CreateCard(alice, "Mausoleum Wanderer");
        wanderer.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility)
            .RebindSafe.Should().BeTrue(
                "the migrated Mausoleum Wanderer ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, wanderer, ZoneType.Graveyard);

        // Bearer is a 4/4 base (+1/+1 counter = 5/5) — so X reads the BEARER's
        // power (5), NOT the exiled Wanderer's printed power (1).
        var bearer = SeatedBearer(alice, effects, zones, power: 4, toughness: 4);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), wanderer);

        var counter = GrantedActivated(bearer).Single(a =>
            a.TargetRequests.Any(t => t.Description.Contains("instant or sorcery")));
        counter.Source.Should().BeSameAs(bearer, "the ability is re-homed to the BEARER (CR 707.2)");

        // Bob casts a sorcery; he has only {2} — LESS than the BEARER's power
        // (5), so he cannot pay X and the spell is countered. (If X read the
        // exiled Wanderer's printed power 1, Bob's {2} would cover it and the
        // spell would survive — this asserts X = the BEARER's power.)
        bob.AddManaToPool(Majik.Core.ValueObjects.ManaCost.Zero.AddGenericCost(2));
        var sorcery = new Majik.Core.Cards.Sorcery("Big Spell", "{4}{B}");
        sorcery.SetOwner(bob);
        sorcery.SetController(bob);
        _game.Place(bob, sorcery, ZoneType.Stack);
        var stack = _game.Services.Stack;
        var stackSpell = new Majik.Core.Spells.Spell(sorcery, bob);
        stack.Push(stackSpell);

        counter.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { stackSpell } });
        var game = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice, bob },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: stack);
        await counter.ResolveAsync(agent: null, game: game);

        // The BEARER is sacrificed (ResolutionContext.Source), not the Wanderer.
        bearer.Zone.Should().Be(ZoneType.Graveyard,
            "the re-homed ability sacrifices the BEARER (CR 701.16)");

        // X = the BEARER's power (5) > Bob's {2}, so the spell is countered.
        stack.GetAll().Should().NotContain(stackSpell,
            "X reads the BEARER's power (5), which Bob's {2} cannot pay → countered (CR 701.5)");
        sorcery.Zone.Should().Be(ZoneType.Graveyard,
            "the countered spell goes to its owner's graveyard");
    }

    // -----------------------------------------------------------------------
    // Bespoke-factory migration batch (agatha-bespoke-migration-discard-self-
    // impulse-and-free-counter-batch / item #5). Boromir's "Sacrifice Boromir:
    // Creatures you control gain indestructible until end of turn." sac-self
    // activated ability now reads ResolutionContext.Source / .Controller and
    // marks the ability RebindSafe, so Agatha's group-grant re-homes the REAL
    // ability — including its self-sacrifice cost (SacrificeSelfCost, now an
    // IRebindableCost) — onto a counter-bearing bearer via RebindTo
    // (CR 707.2 / 613.1f). The re-homed ability sacrifices the BEARER and grants
    // the BEARER's controller's creatures indestructible — never the exiled
    // Boromir.
    // -----------------------------------------------------------------------
    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Boromir_SacGrantToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // "Sacrifice Boromir: Creatures you control gain indestructible until
        // end of turn. The Ring tempts you." ability is now RebindSafe (the
        // self-sacrifice cost re-homes via IRebindableCost; the grant reads
        // ResolutionContext.Source / .Controller).
        var boromir = (Creature)_game.Game.CreateCard(alice, "Boromir, Warden of the Tower");
        boromir.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility
                && a.Costs.OfType<Majik.Core.Costs.SacrificeSelfCost>().Any())
            .RebindSafe.Should().BeTrue(
                "the migrated Boromir sac ability reads ResolutionContext.Source/.Controller and is RebindSafe");
        _game.Place(alice, boromir, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), boromir);

        var sac = GrantedActivated(bearer).Single(a =>
            a.Costs.OfType<Majik.Core.Costs.SacrificeSelfCost>().Any());
        sac.Source.Should().BeSameAs(bearer, "the ability is re-homed to the BEARER (CR 707.2)");
        sac.RebindSafe.Should().BeTrue("RebindTo preserves the re-source-safe provenance");

        // STAGE 1 — the SacrificeSelfCost re-homes to the BEARER (IRebindableCost).
        sac.Costs.OfType<Majik.Core.Costs.SacrificeSelfCost>()
            .Single().Self.Should().BeSameAs(bearer,
                "the self-sacrifice cost re-homes to the bearer (IRebindableCost.RebindTo)");

        // A second creature the BEARER's controller controls — should receive
        // the indestructible grant when the re-homed ability resolves.
        var other = new Creature("Other Soldier", "{W}", 1, 1);
        _game.Place(alice, other);

        // Resolve the re-homed ability through a live GameContext (Source = bearer).
        var game = new Majik.Core.Game.GameContext(
            self: alice,
            allPlayers: new[] { alice },
            activePlayer: alice,
            turnNumber: 1,
            currentPhase: null,
            stack: _game.Services.Stack);
        await sac.ResolveAsync(agent: null, game: game);

        // The grant affects the BEARER's controller's creatures (CR 613.1f).
        Majik.Core.Combat.CombatAbilities.HasIndestructible(other).Should().BeTrue(
            "the re-homed ability grants the BEARER's controller's creatures indestructible");
        boromir.Zone.Should().Be(ZoneType.Exile,
            "the imprinted Boromir stays untouched in exile under the Cauldron");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-migration-worldbreaker-audit-grep-tail — Heliod,
    // Sun-Crowned, a bespoke [CardName]-factory creature from the audit-grep
    // tail, migrated to read ResolutionContext.Source + marked RebindSafe:
    //   - Heliod, Sun-Crowned — "{1}{W}: Another target creature gains lifelink
    //     until end of turn." Non-reconstructable from oracle text; "Another"
    //     now measures against ResolutionContext.Source (the BEARER), not the
    //     exiled Heliod, so Agatha re-homes the REAL ability via RebindTo.
    // (Joraga Treespeaker — the other audit-grep-tail card — was migrated in a
    //  sibling PR; its re-home test lives above.)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Heliod_LifelinkGrantToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the {1}{W} lifelink grant) is now
        // RebindSafe (the "Another" check reads ResolutionContext.Source).
        var heliod = (Creature)_game.Game.CreateCard(alice, "Heliod, Sun-Crowned");
        var realAbilities = heliod.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Heliod has exactly one non-mana activated ability — the {1}{W} lifelink grant");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Heliod ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, heliod, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), heliod);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Heliod's real lifelink grant is re-homed via RebindTo");
        var lifelinkGrant = granted[0];
        lifelinkGrant.Source.Should().BeSameAs(bearer,
            "the re-homed lifelink grant is sourced on the BEARER (CR 707.2)");
        lifelinkGrant.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // Another creature the BEARER's controller controls — the legal
        // "Another target creature" for the re-homed grant.
        var ally = new Creature("Ally Soldier", "{W}", 1, 1);
        ally.ChangeController(alice);
        ally.ActiveEffects = _game.Services.Effects;
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);

        lifelinkGrant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });
        await lifelinkGrant.ResolveAsync(agent: null, game: null);

        ally.ActiveEffects.Compute(ally).Keywords
            .Any(k => string.Equals(k, "Lifelink", System.StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue(
                "the re-homed grant gives the chosen 'Another' creature Lifelink");

        // "Another" now excludes the BEARER (ResolutionContext.Source), not the
        // exiled Heliod — targeting the bearer itself grants nothing.
        bearer.ActiveEffects = _game.Services.Effects;
        lifelinkGrant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bearer } });
        await lifelinkGrant.ResolveAsync(agent: null, game: null);
        bearer.ActiveEffects.Compute(bearer).Keywords
            .Any(k => string.Equals(k, "Lifelink", System.StringComparison.OrdinalIgnoreCase))
            .Should().BeFalse(
                "'Another' is measured against the BEARER (CR 707.2 / 608.2b)");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-migration-utility-creature-tail-batch — re-home tests for
    // the already-migrated (RebindSafe + ResolutionContext.Source) audit-grep
    // tail factories that lacked a dedicated Agatha re-home case. Each closes the
    // deferral's "one AgathasSoulCauldronTests re-home case per card + a
    // resolves-on-own-source-when-not-rebound fallback":
    //   - Pashalik Mons      — {3}{R}, Sacrifice a Goblin: create two Goblin tokens
    //   - Fanatical Firebrand — {T}, Sacrifice this creature: 1 damage to any target
    //   - Guide of Souls     — {E}{E}: target creature gains flying + +1/+1
    // All three carry a NON-reconstructable cost (sac-a-Goblin / sac-self / pay
    // energy) outside the OracleActivatedAbilityBinder set, so RebindTo of the
    // REAL ability is the only sound re-home. OracleStub() returns nothing so the
    // grant cannot come from the oracle-rebuild fallback.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_PashalikMons_TokenMakerToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // {3}{R}, Sacrifice a Goblin: create two 1/1 red Goblin tokens ability is
        // RebindSafe (the effect reads ResolutionContext.Source's controller; the
        // SacrificeAGoblinCost re-homes via IRebindableCost).
        var mons = (Creature)_game.Game.CreateCard(alice, "Pashalik Mons");
        mons.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility
                && a.Costs.OfType<SacrificeAGoblinCost>().Any())
            .RebindSafe.Should().BeTrue(
                "the migrated Pashalik Mons token-maker reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, mons, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), mons);

        var tokenMaker = GrantedActivated(bearer).Single(a =>
            a.Costs.OfType<SacrificeAGoblinCost>().Any());
        tokenMaker.Source.Should().BeSameAs(bearer, "the ability is re-homed to the BEARER (CR 707.2)");
        tokenMaker.RebindSafe.Should().BeTrue("RebindTo preserves the re-source-safe provenance");

        // STAGE 1 — the SacrificeAGoblinCost re-homes to the BEARER (IRebindableCost).
        tokenMaker.Costs.OfType<SacrificeAGoblinCost>()
            .Single().Self.Should().BeSameAs(bearer,
                "the sacrifice-a-Goblin cost re-homes to the bearer (IRebindableCost.RebindTo)");

        // Resolving the re-homed token-maker mints two 1/1 red Goblin tokens under
        // the BEARER's controller (Alice) — ResolutionContext.Source = bearer.
        var goblinsBefore = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Goblin));
        await tokenMaker.ResolveAsync(agent: null, game: null);
        var goblinsAfter = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Goblin));
        goblinsAfter.Should().Be(goblinsBefore + 2,
            "the re-homed ability minted two 1/1 red Goblin tokens under the bearer's controller");
        mons.Zone.Should().Be(ZoneType.Exile,
            "the imprinted Pashalik Mons stays untouched in exile under the Cauldron");
    }

    [Fact]
    public async Task BespokePashalikTokenMaker_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect mints tokens under its OWN source's
        // controller on the normal (un-rebound) resolution path —
        // ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var mons = (Creature)_game.Game.CreateCard(alice, "Pashalik Mons");
        _game.Place(alice, mons, ZoneType.Library);
        zones.MoveCard(mons, ZoneType.Library, ZoneType.Battlefield, alice);

        var tokenMaker = mons.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility && a.Costs.OfType<SacrificeAGoblinCost>().Any());

        var goblinsBefore = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Goblin));
        goblinsBefore.Should().Be(1, "Pashalik Mons himself is the only Goblin before resolution");

        await tokenMaker.ResolveAsync(agent: null, game: null);

        var goblinsAfter = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Goblin));
        goblinsAfter.Should().Be(goblinsBefore + 2,
            "resolving the un-rebound token-maker mints two tokens under Mons' own controller");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_FanaticalFirebrand_SacPingToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // {T}, Sacrifice this creature: 1 damage to any target ability is
        // RebindSafe (the closure sacrifices ResolutionContext.Source and sources
        // the damage from it).
        var firebrand = (Creature)_game.Game.CreateCard(alice, "Fanatical Firebrand");
        var realAbilities = firebrand.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Fanatical Firebrand has exactly one non-mana activated ability — the sac-ping");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Fanatical Firebrand ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, firebrand, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), firebrand);

        var ping = GrantedActivated(bearer).Single();
        ping.Source.Should().BeSameAs(bearer, "the re-homed ping is sourced on the BEARER (CR 707.2)");
        ping.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // STAGE 1 — both the {T} and the self-sacrifice AdditionalCosts re-home to
        // the BEARER (the sacrifice now targets the bearer, never the exiled card).
        ping.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().Contain(c => c.CostType == Majik.Core.Costs.AdditionalCostType.Sacrifice
                && c.Description.Contains(bearer.Name),
                "the self-sacrifice cost re-homes to the bearer (RebindTo Stage 1)");

        // A creature to absorb the ping; resolving sacrifices the BEARER and deals
        // 1 damage to the chosen target — the exiled Firebrand is untouched.
        var victim = new Creature("Victim", "1G", 4, 4);
        _game.Place(alice, victim, ZoneType.Library);
        zones.MoveCard(victim, ZoneType.Library, ZoneType.Battlefield, alice);

        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { victim } });
        await ping.ResolveAsync(agent: null, game: null);

        victim.Damage.Should().Be(1, "the re-homed sac-ping deals 1 damage to the chosen target");
        bearer.Zone.Should().Be(ZoneType.Graveyard,
            "the re-homed ability sacrifices the BEARER (RebindTo Stage 1), not the exiled Firebrand");
        firebrand.Zone.Should().Be(ZoneType.Exile,
            "the imprinted Fanatical Firebrand stays untouched in exile under the Cauldron");
    }

    [Fact]
    public async Task BespokeSacPing_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect sacrifices its OWN source on the normal
        // (un-rebound) resolution path — ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var firebrand = (Creature)_game.Game.CreateCard(alice, "Fanatical Firebrand");
        _game.Place(alice, firebrand, ZoneType.Library);
        zones.MoveCard(firebrand, ZoneType.Library, ZoneType.Battlefield, alice);

        var ping = firebrand.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var victim = new Creature("Victim", "1G", 4, 4);
        _game.Place(alice, victim, ZoneType.Library);
        zones.MoveCard(victim, ZoneType.Library, ZoneType.Battlefield, alice);

        ping.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { victim } });
        await ping.ResolveAsync(agent: null, game: null);

        victim.Damage.Should().Be(1,
            "the un-rebound sac-ping deals 1 damage to the chosen target");
        firebrand.Zone.Should().Be(ZoneType.Graveyard,
            "resolving the un-rebound ability sacrifices its own source");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_GuideOfSouls_FlyingPumpGrantToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // {E}{E}: target creature gains flying and +1/+1 ability is RebindSafe
        // (it captures no source — the grant lands on ctx.ChosenTargets). The
        // bespoke PayEnergyCost is OUTSIDE the OracleActivatedAbilityBinder
        // reconstructable set, so RebindTo of the real ability is the only sound
        // re-home.
        var guide = (Creature)_game.Game.CreateCard(alice, "Guide of Souls");
        var realAbilities = guide.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Guide of Souls has exactly one non-mana activated ability — the {E}{E} flying+pump grant");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Guide of Souls ability is RebindSafe");
        _game.Place(alice, guide, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), guide);

        var grant = GrantedActivated(bearer).Single();
        grant.Source.Should().BeSameAs(bearer, "the re-homed grant is sourced on the BEARER (CR 707.2)");
        grant.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        grant.Costs.OfType<PayEnergyCost>().Should().ContainSingle(
            "the bespoke PayEnergyCost passes through RebindTo (no captured source)");

        // A creature on the battlefield to receive the targeted grant.
        var ally = new Creature("Ally Bear", "1G", 2, 2);
        ally.ChangeController(alice);
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);
        ally.ActiveEffects = effects;

        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });
        var allyPowerBefore = ally.GetPower();
        await grant.ResolveAsync(agent: null, game: null);

        ally.GetPower().Should().Be(allyPowerBefore + 1,
            "the re-homed grant raises the CHOSEN creature's power by +1");
        effects.Compute(ally).Keywords
            .Any(k => string.Equals(k, "Flying", System.StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue("the re-homed grant gives the chosen creature Flying");
        guide.Zone.Should().Be(ZoneType.Exile,
            "the imprinted Guide of Souls stays untouched in exile under the Cauldron");

        // CR 514.2 — the granted flying + pump expire at cleanup.
        effects.ExpireEndOfTurn();
        ally.GetPower().Should().Be(allyPowerBefore,
            "the re-homed grant expires at end of turn");
    }

    [Fact]
    public async Task BespokeFlyingPumpGrant_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect grants flying + pump to the chosen target on
        // the normal (un-rebound) resolution path — independent of the source.
        var alice = _game.Alice;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var guide = (Creature)_game.Game.CreateCard(alice, "Guide of Souls");
        _game.Place(alice, guide, ZoneType.Library);
        zones.MoveCard(guide, ZoneType.Library, ZoneType.Battlefield, alice);

        var grant = guide.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var ally = new Creature("Ally Bear", "1G", 2, 2);
        ally.ChangeController(alice);
        _game.Place(alice, ally, ZoneType.Library);
        zones.MoveCard(ally, ZoneType.Library, ZoneType.Battlefield, alice);
        ally.ActiveEffects = effects;

        grant.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { ally } });
        var allyPowerBefore = ally.GetPower();
        await grant.ResolveAsync(agent: null, game: null);

        ally.GetPower().Should().Be(allyPowerBefore + 1,
            "the un-rebound grant raises the chosen creature's power by +1");
        effects.Compute(ally).Keywords
            .Any(k => string.Equals(k, "Flying", System.StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue("the un-rebound grant gives the chosen creature Flying");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-source-migration-creature-tail-batch — six more bespoke
    // [CardName]-factory creatures whose sole non-mana activated ability is
    // OUTSIDE the OracleActivatedAbilityBinder reconstructable set, now migrated
    // to read ResolutionContext.Source (+ marked RebindSafe) so Agatha's group-
    // grant re-homes the REAL ability to a counter-bearing bearer via
    // ActivatedAbility.RebindTo (CR 707.2 / 613.1f). Each pairs a rebind test
    // (OracleStub empty → RebindTo is the only path) with an un-rebound sanity
    // test (the migrated effect still acts on its own source).
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Sai_DrawToBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var sai = (Creature)_game.Game.CreateCard(alice, "Sai, Master Thopterist");
        var realAbilities = sai.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Sai has exactly one non-mana activated ability — {1}{U}, Sac two artifacts: Draw");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Sai draw reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, sai, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), sai);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Sai's real draw is re-homed via RebindTo");
        var draw = granted[0];
        draw.Source.Should().BeSameAs(bearer,
            "the re-homed draw is sourced on the BEARER (CR 707.2)");
        draw.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        for (int i = 0; i < 3; i++)
        {
            var libCard = new Creature($"Lib {i}", "U", 1, 1);
            _game.Place(alice, libCard, ZoneType.Library);
        }
        var handBefore = alice.Zones.Hand.GetCards().Count();
        await draw.ResolveAsync(agent: null, game: null);
        alice.Zones.Hand.GetCards().Count().Should().Be(handBefore + 1,
            "the re-homed draw drew one card for the bearer's controller (Alice)");
    }

    [Fact]
    public async Task BespokeSaiDraw_ResolvesOnOwnSourceWhenNotRebound()
    {
        var alice = _game.Alice;
        var sai = (Creature)_game.Game.CreateCard(alice, "Sai, Master Thopterist");
        var draw = sai.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var libCard = new Creature("Lib", "U", 1, 1);
        _game.Place(alice, libCard, ZoneType.Library);

        var before = alice.Zones.Hand.GetCards().Count();
        await draw.ResolveAsync(agent: null, game: null);
        alice.Zones.Hand.GetCards().Count().Should().Be(before + 1,
            "the un-rebound draw draws for its own source's controller");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_WhirlerVirtuoso_ThopterToBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var whirler = (Creature)_game.Game.CreateCard(alice, "Whirler Virtuoso");
        var realAbilities = whirler.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Whirler Virtuoso has exactly one non-mana activated ability — the energy token-maker");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Whirler token-maker reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, whirler, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), whirler);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Whirler's real token-maker is re-homed via RebindTo");
        var tokenMaker = granted[0];
        tokenMaker.Source.Should().BeSameAs(bearer,
            "the re-homed token-maker is sourced on the BEARER (CR 707.2)");
        tokenMaker.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        var thoptersBefore = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Thopter));
        await tokenMaker.ResolveAsync(agent: null, game: null);
        alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Thopter))
            .Should().Be(thoptersBefore + 1,
                "the re-homed token-maker minted a Thopter under the bearer's controller (Alice)");
    }

    [Fact]
    public async Task BespokeWhirlerThopter_ResolvesOnOwnSourceWhenNotRebound()
    {
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var whirler = (Creature)_game.Game.CreateCard(alice, "Whirler Virtuoso");
        _game.Place(alice, whirler, ZoneType.Library);
        zones.MoveCard(whirler, ZoneType.Library, ZoneType.Battlefield, alice);

        var tokenMaker = whirler.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var before = alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Thopter));
        await tokenMaker.ResolveAsync(agent: null, game: null);
        alice.Zones.Battlefield.GetCards()
            .Count(c => c.HasSubtype(CardSubtype.Thopter))
            .Should().Be(before + 1,
                "the un-rebound token-maker mints a Thopter under its own source's controller");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_PsychicFrog_CounterToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var frog = (Creature)_game.Game.CreateCard(alice, "Psychic Frog");
        var realAbilities = frog.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().HaveCount(2,
            "Psychic Frog has two wired non-mana activated abilities — discard→+1/+1 and exile-3→flying");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "both migrated Psychic Frog abilities read ResolutionContext.Source and are RebindSafe");
        _game.Place(alice, frog, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), frog);

        var granted = GrantedActivated(bearer);
        granted.Should().HaveCount(2,
            "both of Psychic Frog's real abilities are re-homed via RebindTo");
        granted.Should().OnlyContain(a => ReferenceEquals(a.Source, bearer),
            "the re-homed abilities are sourced on the BEARER (CR 707.2)");
        granted.Should().OnlyContain(a => a.RebindSafe,
            "RebindTo preserves the re-source provenance");

        // The discard→+1/+1 counter half is the ability under test.
        var pump = granted.Single(a => a.Costs.OfType<Majik.Core.Costs.DiscardACardCost>().Any());

        var bearerCountersBefore = bearer.Counters.Count(CounterType.PlusOnePlusOne);
        await pump.ResolveAsync(agent: null, game: null);
        bearer.Counters.Count(CounterType.PlusOnePlusOne)
            .Should().Be(bearerCountersBefore + 1,
                "the re-homed pump put a +1/+1 counter on the BEARER, not the exiled Frog");
    }

    [Fact]
    public async Task BespokePsychicFrogPump_ResolvesOnOwnSourceWhenNotRebound()
    {
        var alice = _game.Alice;
        var frog = (Creature)_game.Game.CreateCard(alice, "Psychic Frog");
        var pump = frog.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility
                && a.Costs.OfType<Majik.Core.Costs.DiscardACardCost>().Any());

        var before = frog.Counters.Count(CounterType.PlusOnePlusOne);
        await pump.ResolveAsync(agent: null, game: null);
        frog.Counters.Count(CounterType.PlusOnePlusOne)
            .Should().Be(before + 1,
                "the un-rebound pump puts a +1/+1 counter on its own source");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Slogurk_BounceToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var slogurk = (Creature)_game.Game.CreateCard(alice, "Slogurk, the Overslime");
        var realAbilities = slogurk.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Slogurk has exactly one non-mana activated ability — remove-3-counters bounce");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Slogurk bounce reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, slogurk, ZoneType.Graveyard);

        // Bearer needs at least three +1/+1 counters so the re-homed
        // remove-three-counters cost is payable (it lands on the bearer).
        var bearer = SeatedBearer(alice, effects, zones);
        bearer.Counters.Add(CounterType.PlusOnePlusOne, 3);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), slogurk);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Slogurk's real bounce is re-homed via RebindTo");
        var bounce = granted[0];
        bounce.Source.Should().BeSameAs(bearer,
            "the re-homed bounce is sourced on the BEARER (CR 707.2)");
        bounce.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        var bearerCountersBefore = bearer.Counters.Count(CounterType.PlusOnePlusOne);
        await bounce.ResolveAsync(agent: null, game: null);

        bearer.AsItLeft()!.Counters.Count(CounterType.PlusOnePlusOne)
            .Should().Be(bearerCountersBefore - 3,
                "the re-homed bounce removed three +1/+1 counters from the BEARER");
        bearer.Zone.Should().Be(ZoneType.Hand,
            "the re-homed bounce returned the BEARER to its owner's hand, never the exiled Slogurk");
    }

    [Fact]
    public async Task BespokeSlogurkBounce_ResolvesOnOwnSourceWhenNotRebound()
    {
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var slogurk = (Creature)_game.Game.CreateCard(alice, "Slogurk, the Overslime");
        _game.Place(alice, slogurk, ZoneType.Library);
        zones.MoveCard(slogurk, ZoneType.Library, ZoneType.Battlefield, alice);
        slogurk.Counters.Add(CounterType.PlusOnePlusOne, 3);

        var bounce = slogurk.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        await bounce.ResolveAsync(agent: null, game: null);

        slogurk.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0,
            "the un-rebound bounce removed three counters from its own source");
        slogurk.Zone.Should().Be(ZoneType.Hand,
            "the un-rebound bounce returned its own source to hand");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_FloodpitsDrowner_ShufflesBearerNotExiledCard()
    {
        // agatha-bespoke-factory-tail-source-migration-batch — Floodpits Drowner's
        // "{1}{U}, {T}: Shuffle THIS CREATURE and target creature with a stun
        // counter into their owners' libraries." The "this creature" half now
        // reads ResolutionContext.Source (the re-homed bearer under Agatha), so
        // the granted ability shuffles the BEARER away, never the exiled Floodpits.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var floodpits = (Creature)_game.Game.CreateCard(alice, "Floodpits Drowner");
        var realAbilities = floodpits.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Floodpits has exactly one non-mana activated ability — the {1}{U}, {T} shuffle");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated shuffle reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, floodpits, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A stunned enemy creature for the granted ability to target — owned by
        // Bob, so it must return to BOB's library.
        var enemy = new Creature("Stunned Enemy", "1G", 2, 2);
        enemy.ChangeController(bob);
        _game.Place(bob, enemy, ZoneType.Library);
        zones.MoveCard(enemy, ZoneType.Library, ZoneType.Battlefield, bob);
        enemy.Counters.Add(CounterType.Stun, 1);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), floodpits);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Floodpits' real shuffle is re-homed via RebindTo");
        var shuffle = granted[0];
        shuffle.Source.Should().BeSameAs(bearer,
            "the re-homed shuffle is sourced on the BEARER (CR 707.2)");
        shuffle.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        shuffle.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the re-homed {T} cost taps the BEARER (AdditionalCost.RebindSource)");

        shuffle.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { enemy } });
        await shuffle.ResolveAsync(agent: null, game: null);

        bearer.Zone.Should().Be(ZoneType.Library,
            "the re-homed shuffle put the BEARER into its owner's library, never the exiled Floodpits");
        alice.Zones.Library.GetCards().Should().Contain(bearer,
            "the bearer lands in its OWNER's library (CR 701.19)");
        enemy.Zone.Should().Be(ZoneType.Library,
            "the stunned target is shuffled into its owner's library");
        bob.Zones.Library.GetCards().Should().Contain(enemy,
            "the target lands in ITS owner's library (Bob), not the bearer's controller's");
        floodpits.Zone.Should().Be(ZoneType.Exile,
            "the exiled imprinted Floodpits is never touched by the granted ability");
    }

    [Fact]
    public async Task BespokeFloodpitsShuffle_ShufflesOwnSourceWhenNotRebound()
    {
        // Un-rebound posture: the legacy ResolutionContext (Source = null) falls
        // back to `card`, so the ability still shuffles Floodpits itself.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var zones = _game.Services.Zones;

        var floodpits = (Creature)_game.Game.CreateCard(alice, "Floodpits Drowner");
        _game.Place(alice, floodpits, ZoneType.Library);
        zones.MoveCard(floodpits, ZoneType.Library, ZoneType.Battlefield, alice);

        var enemy = new Creature("Stunned Enemy", "1G", 2, 2);
        enemy.ChangeController(bob);
        _game.Place(bob, enemy, ZoneType.Library);
        zones.MoveCard(enemy, ZoneType.Library, ZoneType.Battlefield, bob);
        enemy.Counters.Add(CounterType.Stun, 1);

        var shuffle = floodpits.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);
        shuffle.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { enemy } });

        // ResolveAsync with game: null threads ResolutionContext.Source = the
        // ability's own (un-rebound) source AND its chosen targets, but with no
        // Agatha re-home Source = floodpits, so it shuffles itself.
        await shuffle.ResolveAsync(agent: null, game: null);

        floodpits.Zone.Should().Be(ZoneType.Library,
            "the un-rebound shuffle put its own source into its owner's library");
        enemy.Zone.Should().Be(ZoneType.Library,
            "the un-rebound shuffle also shuffled the stunned target away");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_CausticCaterpillar_SacrificesBearerDestroysTarget()
    {
        // agatha-bespoke-source-migration-tail — Caustic Caterpillar's
        // "Sacrifice this creature: Destroy target artifact or enchantment."
        // The "this creature" half now reads ResolutionContext.Source (the
        // re-homed bearer under Agatha), and the AdditionalCost.Sacrifice cost
        // re-homes via AdditionalCost.RebindSource. So Agatha's group-grant
        // re-homes the REAL ability to the BEARER: the BEARER is sacrificed and
        // the chosen artifact is destroyed, never the exiled Caterpillar.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var caterpillar = (Creature)_game.Game.CreateCard(alice, "Caustic Caterpillar");
        var realAbilities = caterpillar.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Caustic Caterpillar has exactly one non-mana activated ability — the sac-then-destroy");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Caterpillar ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, caterpillar, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // A target artifact on the battlefield to be destroyed (owned by Bob,
        // so it lands in BOB's graveyard).
        var trinket = new Artifact("Bob's Trinket", "{2}");
        trinket.ChangeController(bob);
        _game.Place(bob, trinket, ZoneType.Library);
        zones.MoveCard(trinket, ZoneType.Library, ZoneType.Battlefield, bob);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), caterpillar);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Caterpillar's real sac-then-destroy is re-homed via RebindTo");
        var sac = granted[0];
        sac.Source.Should().BeSameAs(bearer,
            "the re-homed ability is sourced on the BEARER (CR 707.2)");
        sac.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        sac.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Sacrifice,
                "the re-homed Sacrifice cost targets the BEARER (AdditionalCost.RebindSource)");
        sac.TargetRequests.Should().ContainSingle(t =>
            t.Description.Contains("artifact") && t.Description.Contains("enchantment"));

        sac.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { trinket } });
        await sac.ResolveAsync(agent: null, game: null);

        bearer.Zone.Should().Be(ZoneType.Graveyard,
            "the re-homed sacrifice put the BEARER into its owner's graveyard, never the exiled Caterpillar");
        alice.Zones.Graveyard.GetCards().Should().Contain(bearer,
            "the bearer is sacrificed to its OWNER's graveyard (CR 701.16)");
        trinket.Zone.Should().Be(ZoneType.Graveyard,
            "the chosen artifact is destroyed (CR 701.7)");
        bob.Zones.Graveyard.GetCards().Should().Contain(trinket,
            "the destroyed artifact lands in ITS owner's graveyard (Bob)");
        caterpillar.Zone.Should().Be(ZoneType.Exile,
            "the exiled imprinted Caterpillar is never touched by the granted ability");
    }

    [Fact]
    public void BespokeCausticCaterpillar_SacrificesOwnSourceWhenNotRebound()
    {
        // Un-rebound posture: the legacy ResolutionContext (Source = the
        // ability's own un-rebound source) sacrifices Caustic Caterpillar
        // itself and destroys the chosen target — the legacy sync path
        // (ab.Resolve()) is unchanged by the migration.
        var alice = _game.Alice;
        var bob = _game.Bob;

        var trinket = new Artifact("Bob's Trinket", "{2}");
        _game.Place(bob, trinket);

        var caterpillar = (Creature)_game.Game.CreateCard(alice, "Caustic Caterpillar");
        _game.Place(alice, caterpillar);

        var sac = caterpillar.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);
        sac.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { trinket } });
        sac.Resolve();

        caterpillar.Zone.Should().Be(ZoneType.Graveyard,
            "the un-rebound ability sacrifices its own source");
        alice.Zones.Graveyard.GetCards().Should().Contain(caterpillar);
        trinket.Zone.Should().Be(ZoneType.Graveyard,
            "the un-rebound ability still destroys the chosen artifact");
        bob.Zones.Graveyard.GetCards().Should().Contain(trinket);
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_SakuraTribeElder_SacrificesBearerTutorsForController()
    {
        // agatha-bespoke-source-migration-tail — Sakura-Tribe Elder's
        // "Sacrifice this creature: Search your library for a basic land card,
        // put that card onto the battlefield tapped, then shuffle." The "this
        // creature" half now reads ResolutionContext.Source (the re-homed bearer
        // under Agatha), and the AdditionalCost.Sacrifice cost re-homes via
        // AdditionalCost.RebindSource. So Agatha's group-grant re-homes the REAL
        // ability to the BEARER: the BEARER is sacrificed and ITS controller
        // tutors the basic land, never the exiled Elder.
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var elder = (Creature)_game.Game.CreateCard(alice, "Sakura-Tribe Elder");
        var realAbilities = elder.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Sakura-Tribe Elder has exactly one non-mana activated ability — the sac-then-tutor");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Elder ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, elder, ZoneType.Graveyard);

        // A basic land in Alice's library to be tutored to the battlefield.
        var forest = new Land("Forest", supertypes: new[] { CardSupertype.Basic });
        forest.SetController(alice);
        _game.Place(alice, forest, ZoneType.Library);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), elder);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Elder's real sac-then-tutor is re-homed via RebindTo");
        var sac = granted[0];
        sac.Source.Should().BeSameAs(bearer,
            "the re-homed ability is sourced on the BEARER (CR 707.2)");
        sac.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        sac.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Sacrifice,
                "the re-homed Sacrifice cost targets the BEARER (AdditionalCost.RebindSource)");

        await sac.ResolveAsync(agent: null, game: null);

        bearer.Zone.Should().Be(ZoneType.Graveyard,
            "the re-homed sacrifice put the BEARER into its owner's graveyard, never the exiled Elder");
        alice.Zones.Graveyard.GetCards().Should().Contain(bearer,
            "the bearer is sacrificed to its OWNER's graveyard (CR 701.16)");
        forest.Zone.Should().Be(ZoneType.Battlefield,
            "the bearer's controller (Alice) tutored the basic land onto the battlefield (CR 701.19a)");
        forest.IsTapped.Should().BeTrue("the tutored basic enters tapped (printed rider)");
        elder.Zone.Should().Be(ZoneType.Exile,
            "the exiled imprinted Elder is never touched by the granted ability");
    }

    [Fact]
    public async Task BespokeSakuraTribeElder_SacrificesOwnSourceWhenNotRebound()
    {
        // Un-rebound posture: the legacy ResolutionContext (Source = the
        // ability's own un-rebound source) sacrifices Sakura-Tribe Elder itself
        // and tutors for its own controller — the resolve path is unchanged by
        // the migration.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var elder = (Creature)_game.Game.CreateCard(alice, "Sakura-Tribe Elder");
        _game.Place(alice, elder, ZoneType.Library);
        zones.MoveCard(elder, ZoneType.Library, ZoneType.Battlefield, alice);

        var forest = new Land("Forest", supertypes: new[] { CardSupertype.Basic });
        forest.SetController(alice);
        _game.Place(alice, forest, ZoneType.Library);

        var sac = elder.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        // ResolveAsync with game: null threads ResolutionContext.Source = the
        // ability's own (un-rebound) source, so it sacrifices Sakura-Tribe Elder.
        await sac.ResolveAsync(agent: null, game: null);

        elder.Zone.Should().Be(ZoneType.Graveyard,
            "the un-rebound ability sacrifices its own source");
        alice.Zones.Graveyard.GetCards().Should().Contain(elder);
        forest.Zone.Should().Be(ZoneType.Battlefield,
            "the un-rebound ability still tutors the basic land for its own controller");
        forest.IsTapped.Should().BeTrue("the tutored basic enters tapped");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_Tasigur_ReturnReadsBearerController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Tasigur built with an all-players resolver so "target opponent" is
        // reachable; the migration excludes the bearer's controller (you), not
        // the captured owner.
        var tasigur = (Creature)_game.Game.CreateCard(alice, "Tasigur, the Golden Fang");
        var realAbilities = tasigur.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Tasigur has exactly one non-mana activated ability — the graveyard return");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Tasigur return reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, tasigur, ZoneType.Graveyard);

        // A nonland card already in Alice's graveyard that the return will pull
        // back to Alice's (the bearer's controller's) hand.
        var loot = new Creature("Salvage", "B", 2, 2);
        _game.Place(alice, loot, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), tasigur);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Tasigur's real return is re-homed via RebindTo");
        var ret = granted[0];
        ret.Source.Should().BeSameAs(bearer,
            "the re-homed return is sourced on the BEARER (CR 707.2)");
        ret.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        var handBefore = alice.Zones.Hand.GetCards().Count();
        await ret.ResolveAsync(agent: null, game: _game.Context(alice));

        alice.Zones.Hand.GetCards().Should().Contain(loot,
            "the re-homed return pulled a card from the bearer's controller's graveyard to their hand");
        alice.Zones.Hand.GetCards().Count().Should().Be(handBefore + 1);
    }

    [Fact]
    public async Task BespokeTasigurReturn_ResolvesOnOwnSourceWhenNotRebound()
    {
        var alice = _game.Alice;

        var tasigur = (Creature)_game.Game.CreateCard(alice, "Tasigur, the Golden Fang");
        _game.Place(alice, tasigur, ZoneType.Library);
        tasigur.SetController(alice);

        var loot = new Creature("Salvage", "B", 2, 2);
        _game.Place(alice, loot, ZoneType.Graveyard);

        var ret = tasigur.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        await ret.ResolveAsync(agent: null, game: _game.Context(alice));
        alice.Zones.Hand.GetCards().Should().Contain(loot,
            "the un-rebound return pulls from its own source's controller's graveyard");
    }

    [Fact]
    public void Grant_RebindsBespokeFactoryCreature_MagmaticChanneler_DigToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var channeler = (Creature)_game.Game.CreateCard(alice, "Magmatic Channeler");
        var realAbilities = channeler.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Magmatic Channeler has exactly one non-mana activated ability — the {T} library dig");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Magmatic Channeler dig reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, channeler, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), channeler);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Magmatic Channeler's real dig is re-homed via RebindTo");
        var dig = granted[0];
        dig.Source.Should().BeSameAs(bearer,
            "the re-homed dig is sourced on the BEARER (CR 707.2)");
        dig.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        dig.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle()
            .Which.Description.Should().Contain("Tap",
                "the {T} cost is auto-re-homed to the bearer by RebindTo (Stage 1)");
    }

    // -----------------------------------------------------------------------
    // kiki-jiki-copy-token-of-target-creature-rebind — Kiki-Jiki, Mirror
    // Breaker and Reflection of Kiki-Jiki are bespoke [CardName]-factory
    // creatures whose sole non-mana activated ability ("{T}: Create a token
    // that's a copy of another target nonlegendary creature you control,
    // except it has haste. Exile/Sacrifice it at the beginning of the next
    // end step.") is OUTSIDE the OracleActivatedAbilityBinder reconstructable
    // set: token-COPY-of-target-creature creation (CR 706.2 snapshot + Haste
    // grant + CR 603.7 delayed end-step removal) has no oracle-rebuild shape
    // (the binder's RebuildActivatedAbilities takes only bearer + controller —
    // it cannot wire a ZoneService for token ETB nor a TriggerManager for the
    // delayed removal). So the RebindTo of the real ability is the ONLY sound
    // re-home.
    //
    // The factories were migrated to read the live ResolutionContext (Source /
    // Controller / ChosenTargets) and marked RebindSafe, so Agatha's
    // group-grant re-homes the REAL copy ability onto a counter-bearing bearer
    // via ActivatedAbility.RebindTo (CR 707.2 / 613.1f): the BEARER's
    // controller minted the haste copy of THEIR chosen creature, the "another /
    // you control" legality is measured against the BEARER, and the copy lands
    // under the bearer's controller — never sourced on the exiled Kiki/
    // Reflection. These tests prove the re-home end-to-end (resolve with a
    // chosen target → a haste token copy enters under the bearer's controller).
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_KikiJiki_CopyTokenToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its sole
        // non-mana activated ability (the {T} copy-token-of-target-creature) is
        // RebindSafe (mints under ResolutionContext.Source's controller, reads
        // the live ChosenTargets, measures "another / you control" against the
        // live source). Token-copy creation is NOT reconstructable from oracle
        // text, so the RebindTo of the real ability is the only sound re-home.
        var kiki = (Creature)_game.Game.CreateCard(alice, "Kiki-Jiki, Mirror Breaker");
        var realAbilities = kiki.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Kiki-Jiki has exactly one non-mana activated ability — the {T} copy-token-maker");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Kiki-Jiki copy ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, kiki, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub returns NOTHING for Kiki-Jiki so the only way the ability is
        // granted is via RebindTo of the real ability — the oracle-rebuild
        // fallback cannot reconstruct token-copy creation.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), kiki);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Kiki-Jiki's real {T} copy-token-maker is re-homed via RebindTo");
        var copyMaker = granted[0];
        copyMaker.Source.Should().BeSameAs(bearer,
            "the re-homed copy-maker is sourced on the BEARER (CR 707.2)");
        copyMaker.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        copyMaker.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle()
            .Which.Description.Should().Contain("Tap",
                "the {T} cost is auto-re-homed to the bearer by RebindTo (Stage 1)");

        // A nonlegendary creature the BEARER'S controller (Alice) controls, to
        // be the copy target. (The bearer itself — "Counter Bear" — would fail
        // the "another" check; this Bear is a distinct legal target.)
        var bear = new Creature("Grizzly Bear", "1G", 3, 1,
            subtypes: new[] { CardSubtype.Bear });
        bear.ChangeController(alice);
        _game.Place(alice, bear, ZoneType.Library);
        zones.MoveCard(bear, ZoneType.Library, ZoneType.Battlefield, alice);

        // Choose the Bear as the copy target on the RE-HOMED ability — its
        // ChosenTargets flow into ResolutionContext.ChosenTargets at resolve.
        copyMaker.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { bear },
        });

        var copiesBefore = alice.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Count(c => c.IsToken && c.Name == "Grizzly Bear");
        copiesBefore.Should().Be(0, "no token copies exist before resolution");

        // Resolving the re-homed copy-maker mints a haste token copy of the
        // chosen Bear under the BEARER'S controller (Alice) — ctx.Source =
        // bearer => its controller = Alice; the "another / nonlegendary / you
        // control" legality is measured against the bearer, and the Bear (≠
        // bearer, nonlegendary, Alice-controlled) passes.
        await copyMaker.ResolveAsync(agent: null, game: null);

        var copies = alice.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Where(c => c.IsToken && c.Name == "Grizzly Bear")
            .ToList();
        copies.Should().ContainSingle(
            "the re-homed copy-maker minted one token copy of the chosen Bear under the bearer's controller");
        var copy = copies.Single();
        copy.Controller.Should().BeSameAs(alice,
            "the copy enters under the bearer's controller (Alice), not the exiled Kiki-Jiki");
        copy.BasePower.Should().Be(3, "CR 706.2 — the token copies the Bear's printed power");
        copy.BaseToughness.Should().Be(1, "CR 706.2 — the token copies the Bear's printed toughness");
        copy.Abilities.OfType<KeywordAbility>()
            .Should().Contain(k => k.Keyword == "Haste",
                "CR 702.10 — the copy gains haste ('except it has haste')");
        copy.HasSummoningSickness.Should().BeFalse(
            "CR 702.10b — haste clears summoning sickness so the copy can attack immediately");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_ReflectionOfKikiJiki_CopyTokenToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // Reflection of Kiki-Jiki — the {1},{T} copy-token re-skin (sacrifice
        // instead of exile at end step). Same RebindSafe copy body as Kiki-Jiki;
        // the RebindTo of the real ability is the only sound re-home.
        var reflection = ReflectionOfKikiJikiFactory.Create(alice);
        var realAbilities = reflection.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Reflection of Kiki-Jiki has exactly one non-mana activated ability — the {1},{T} copy-token-maker");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Reflection copy ability reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, reflection, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), reflection);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "Reflection's real {1},{T} copy-token-maker is re-homed via RebindTo");
        var copyMaker = granted[0];
        copyMaker.Source.Should().BeSameAs(bearer,
            "the re-homed copy-maker is sourced on the BEARER (CR 707.2)");
        copyMaker.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
        copyMaker.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle()
            .Which.Description.Should().Contain("Tap",
                "the {T} leg of the cost is auto-re-homed to the bearer by RebindTo (Stage 1)");
        copyMaker.Costs.OfType<ManaCostCost>().Should().ContainSingle(
            "the {1} generic mana leg (a player-resource cost, no captured source) passes through unchanged by RebindTo");

        var bear = new Creature("Grizzly Bear", "1G", 3, 1,
            subtypes: new[] { CardSubtype.Bear });
        bear.ChangeController(alice);
        _game.Place(alice, bear, ZoneType.Library);
        zones.MoveCard(bear, ZoneType.Library, ZoneType.Battlefield, alice);

        copyMaker.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { bear },
        });

        await copyMaker.ResolveAsync(agent: null, game: null);

        var copies = alice.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Where(c => c.IsToken && c.Name == "Grizzly Bear")
            .ToList();
        copies.Should().ContainSingle(
            "the re-homed copy-maker minted one haste token copy under the bearer's controller");
        var copy = copies.Single();
        copy.Controller.Should().BeSameAs(alice,
            "the copy enters under the bearer's controller (Alice), not the exiled Reflection");
        copy.Abilities.OfType<KeywordAbility>()
            .Should().Contain(k => k.Keyword == "Haste",
                "CR 702.10 — the copy gains haste ('That token has haste')");
    }

    [Fact]
    public async Task BespokeKikiCopyToken_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated copy effect still mints under its OWN source's
        // controller on the normal (un-rebound) resolution path —
        // ResolutionContext.Source = the card.
        var alice = _game.Alice;
        var zones = _game.Services.Zones;

        var kiki = (Creature)_game.Game.CreateCard(alice, "Kiki-Jiki, Mirror Breaker");
        _game.Place(alice, kiki, ZoneType.Library);
        zones.MoveCard(kiki, ZoneType.Library, ZoneType.Battlefield, alice);
        kiki.ClearSummoningSickness();

        var bear = new Creature("Grizzly Bear", "1G", 3, 1,
            subtypes: new[] { CardSubtype.Bear });
        bear.ChangeController(alice);
        _game.Place(alice, bear, ZoneType.Library);
        zones.MoveCard(bear, ZoneType.Library, ZoneType.Battlefield, alice);

        var copyMaker = kiki.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);
        copyMaker.SetChosenTargets(new IReadOnlyList<object>[] { new object[] { bear } });

        await copyMaker.ResolveAsync(agent: null, game: null);

        var copies = alice.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Where(c => c.IsToken && c.Name == "Grizzly Bear")
            .ToList();
        copies.Should().ContainSingle(
            "resolving the un-rebound copy-maker mints a haste copy under Kiki's own controller (Alice)");
        copies.Single().Abilities.OfType<KeywordAbility>()
            .Should().Contain(k => k.Keyword == "Haste", "the copy gains haste");
    }

    // -----------------------------------------------------------------------
    // knight-of-the-reliquary-sac-land-fetch-rebind — the bespoke
    // [CardName]-factory creature whose "{T}, Sacrifice a Forest or Plains:
    // Search your library for a land card, put it onto the battlefield, then
    // shuffle" activated ability was migrated to read ResolutionContext.Source
    // + marked RebindSafe. The {T} cost re-homes via AdditionalCost.RebindSource
    // (Stage 1); the "your library" / sacrifice-a-Forest-or-Plains "you control"
    // both read the live source's controller, so Agatha re-homes the REAL
    // ability to a BEARER: the bearer taps + sacrifices a Forest/Plains the
    // BEARER's controller controls + tutors into the BEARER's controller's
    // battlefield from the BEARER's controller's library (CR 707.2 / 613.1f).
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsKnightOfTheReliquaryTutor_ToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // tutor activated ability is now RebindSafe.
        var knight = (Creature)_game.Game.CreateCard(alice, "Knight of the Reliquary");
        knight.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility)
            .RebindSafe.Should().BeTrue(
                "the migrated Knight tutor reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, knight, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        // Imprint Knight — the bearer gains its REAL tutor ability, re-homed.
        Resolve(TapAbility(cauldron), knight);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle("Knight's real tutor is re-homed via RebindTo");
        var tutor = granted[0];
        tutor.Source.Should().BeSameAs(bearer, "re-homed to the BEARER (CR 707.2)");
        tutor.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // STAGE 1 — the {T} cost now caps the BEARER, not the exiled Knight.
        tutor.Costs.OfType<Majik.Core.Costs.AdditionalCost>()
            .Should().ContainSingle()
            .Which.Description.Should().Contain("Tap",
                "the {T} cost is auto-re-homed to the bearer by RebindTo (Stage 1)");

        // A Forest the BEARER's controller controls (the sacrifice fodder) and a
        // land in the BEARER's controller's library (the tutor target).
        var forest = new Land("Forest");
        forest.AddSubtype(CardSubtype.Forest);
        _game.Place(alice, forest);

        var fetchTarget = new Land("Stomping Ground");
        _game.Place(alice, fetchTarget, ZoneType.Library);

        // Resolve the re-homed tutor through the ability path so
        // ResolutionContext.Source = the bearer → controller = bearer's
        // controller drives both "your library" and the Forest/Plains sacrifice.
        // CR 602.2b — the sacrifice is a cost, paid as the ability is activated.
        foreach (var cost in tutor.Costs.OfType<Majik.Core.Costs.SacrificeFilteredCost>()) cost.Pay(alice);
        await tutor.ResolveAsync(agent: null, game: null);

        forest.Zone.Should().Be(ZoneType.Graveyard,
            "the re-homed tutor sacrifices a Forest the BEARER's controller controls");
        alice.Zones.Graveyard.GetCards().Should().Contain(forest);
        fetchTarget.Zone.Should().Be(ZoneType.Battlefield,
            "the re-homed tutor puts a land from the BEARER's controller's library onto the battlefield");
        alice.Zones.Battlefield.GetCards().Should().Contain(fetchTarget);
        knight.Zone.Should().Be(ZoneType.Exile,
            "the imprinted Knight stays exiled (CR 702.49) — the re-home is sound, never reaching back to the exiled card");
    }

    // -----------------------------------------------------------------------
    // oracle-activated-shape-from-graveyard-return-abilities
    //
    // World Breaker's "{G}: exile this card from your graveyard, return this
    // card to its owner's hand" and Colossal Skyturtle's two Channel-from-
    // graveyard abilities now read ResolutionContext.Source / Controller and
    // are marked RebindSafe, so Agatha's Soul Cauldron re-homes the REAL
    // abilities onto a counter-bearing bearer via ActivatedAbility.RebindTo
    // (CR 707.2 / 613.1f). DiscardSelfCost now implements IRebindableCost so
    // the Channel cost re-homes too. The OracleActivatedAbilityBinder also
    // reconstructs the "{cost}: Return this card from your graveyard to your
    // hand" shape for oracle-text-only cards.
    // -----------------------------------------------------------------------

    [Fact]
    public void WorldBreaker_GraveyardReturnAbility_IsRebindSafe()
    {
        var alice = _game.Alice;
        var wb = (Creature)_game.Game.CreateCard(alice, "World Breaker");

        var activated = wb.Abilities.OfType<ActivatedAbility>().Single();
        activated.RebindSafe.Should().BeTrue(
            "the migrated graveyard return-to-hand ability reads ResolutionContext.Source and is RebindSafe");
    }

    [Fact]
    public void ColossalSkyturtle_ChannelAbilities_AreRebindSafe()
    {
        var alice = _game.Alice;
        var sky = (Creature)_game.Game.CreateCard(alice, "Colossal Skyturtle");

        sky.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .Should().OnlyContain(a => a.RebindSafe,
                "both migrated Channel abilities read the live ResolutionContext and are RebindSafe");
    }

    [Fact]
    public void DiscardSelfCost_RebindsCapturedSelfToNewSource()
    {
        var alice = _game.Alice;
        var original = new Creature("Original", "{1}{U}", 2, 2);
        var bearer = new Creature("Bearer", "{1}{G}", 2, 2);

        var cost = new Majik.Core.Costs.DiscardSelfCost(original);
        var rebound = cost.RebindTo(original, bearer);

        rebound.Should().BeOfType<Majik.Core.Costs.DiscardSelfCost>();
        ((Majik.Core.Costs.DiscardSelfCost)rebound).Self.Should().BeSameAs(bearer,
            "RebindTo re-homes the captured self-card to the new source");

        // A non-matching old source leaves the cost untouched.
        cost.RebindTo(bearer, alice).Should().BeSameAs(cost,
            "RebindTo is a no-op when the captured card is not the old source");
    }

    [Fact]
    public void Grant_RebindsBespokeFactoryCreature_WorldBreaker_GraveyardReturnToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var wb = (Creature)_game.Game.CreateCard(alice, "World Breaker");
        wb.Abilities.OfType<ActivatedAbility>().Single().RebindSafe.Should().BeTrue();
        _game.Place(alice, wb, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub returns nothing for World Breaker, so the only way the
        // ability is granted is via RebindTo of the real ability.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), wb);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "World Breaker's real graveyard return ability is re-homed via RebindTo");
        var rehomed = granted[0];
        rehomed.Source.Should().BeSameAs(bearer,
            "the re-homed ability is sourced on the BEARER (CR 707.2)");
        rehomed.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");
    }

    [Fact]
    public async Task WorldBreakerRebind_NoOpsOnBattlefieldBearer_NeverTouchesExiledCard()
    {
        // The re-homed graveyard-return ability reads ResolutionContext.Source.
        // A battlefield bearer is NOT in a graveyard, so resolving the re-homed
        // ability is a clean no-op — and the exiled World Breaker is untouched.
        var alice = _game.Alice;
        var wb = (Creature)_game.Game.CreateCard(alice, "World Breaker");
        var ability = wb.Abilities.OfType<ActivatedAbility>().Single();
        _game.Place(alice, wb, ZoneType.Exile);

        var bearer = new Creature("GY Return Bearer", "{1}{G}", 2, 2);
        _game.Place(alice, bearer);

        var rebound = ability.RebindTo(bearer, alice);
        await rebound.ResolveAsync(agent: null, game: null);

        bearer.Zone.Should().Be(ZoneType.Battlefield,
            "a battlefield bearer is not in a graveyard — the re-homed ability no-ops");
        wb.Zone.Should().Be(ZoneType.Exile,
            "the exiled imprinted World Breaker is never touched by the re-homed ability");
    }

    [Fact]
    public async Task WorldBreakerRebind_ReturnsBearerFromGraveyard_NotExiledCard()
    {
        // When the bearer (rc.Source) IS in its owner's graveyard, the re-homed
        // ability returns the BEARER to hand — never the exiled World Breaker.
        var alice = _game.Alice;
        var wb = (Creature)_game.Game.CreateCard(alice, "World Breaker");
        var ability = wb.Abilities.OfType<ActivatedAbility>().Single();
        _game.Place(alice, wb, ZoneType.Exile);

        var bearer = new Creature("Graveyard Bearer", "{1}{G}", 2, 2);
        bearer.SetController(alice);
        _game.Place(alice, bearer, ZoneType.Graveyard);

        var rebound = ability.RebindTo(bearer, alice);
        await rebound.ResolveAsync(agent: null, game: null);

        bearer.Zone.Should().Be(ZoneType.Hand,
            "the re-homed ability returns the BEARER (rc.Source) from graveyard to hand");
        alice.Zones.Hand.GetCards().Should().Contain(bearer);
        wb.Zone.Should().Be(ZoneType.Exile,
            "the exiled imprinted World Breaker is never returned by the re-homed ability");
    }

    [Fact]
    public void OracleBinder_ReconstructsGraveyardReturnSelf_FromOracleText()
    {
        var alice = _game.Alice;

        // A bearer IN a graveyard so the reconstructed return can fire.
        var bearer = new Creature("Oracle GY Returner", "{1}{G}", 2, 2);
        bearer.SetController(alice);
        _game.Place(alice, bearer, ZoneType.Graveyard);

        var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
            .RebuildActivatedAbilities(
                "{G}: Return this card from your graveyard to your hand.",
                bearer, alice);

        rebuilt.Should().ContainSingle(
            "the binder reconstructs the graveyard-return-self shape from oracle text");
        rebuilt[0].Source.Should().BeSameAs(bearer);

        rebuilt[0].Resolve();

        bearer.Zone.Should().Be(ZoneType.Hand,
            "the reconstructed ability returns the bearer from its graveyard to hand");
        alice.Zones.Hand.GetCards().Should().Contain(bearer);
    }

    [Fact]
    public void OracleBinder_GraveyardReturnSelf_NoOpsWhenBearerNotInGraveyard()
    {
        var alice = _game.Alice;

        var bearer = new Creature("Battlefield Returner", "{1}{G}", 2, 2);
        _game.Place(alice, bearer);

        var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
            .RebuildActivatedAbilities(
                "{G}: Return this card from your graveyard to your hand.",
                bearer, alice);

        rebuilt.Should().ContainSingle();
        rebuilt[0].Resolve();

        bearer.Zone.Should().Be(ZoneType.Battlefield,
            "CR 113.6 — a battlefield bearer is not in a graveyard; the ability no-ops");
    }

    [Fact]
    public void Grant_NonMana_SearchLandToBattlefield_RehomesTutorToBearersController()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;
        Majik.Core.Services.ZoneServiceRegistry.Set(alice, zones);
        try
        {
            // Imprinted creature whose only ability is a land tutor onto the
            // battlefield (Knight of the Reliquary's EFFECT shape, with a
            // reconstructable {1}{G}, {T} cost in place of the typed-sacrifice
            // cost the binder doesn't model): "{1}{G}, {T}: Search your library
            // for a land card, put it onto the battlefield, then shuffle."
            // Re-homing is sound: the BEARER is only the source / cost-payer (its
            // own {T} cost taps it); the search reads the BEARER's CONTROLLER's
            // OWN library (CR 109.5 / 400.7 — "your" = the ability's controller),
            // the chosen land enters that controller's battlefield, and that
            // controller's library is shuffled — never the exiled imprinted card.
            var reliquary = new Creature("Reliquary Stub", "1GW", 2, 2);
            _game.Place(alice, reliquary, ZoneType.Graveyard);

            var bearer = SeatedBearer(alice, effects, zones);

            // A land in ALICE's (the bearer's controller's) library — the only
            // sound tutor target.
            var aliceLand = new Land("Sacred Foundry Stub");
            _game.Place(alice, aliceLand, ZoneType.Library);

            // A land in BOB's library — must NEVER be tutored, because "your
            // library" scopes to the ability's controller (Alice).
            var bobLand = new Land("Enemy Land Stub");
            _game.Place(bob, bobLand, ZoneType.Library);

            var cauldron = GrantingCauldron(alice, effects, bus,
                OracleStub(("Reliquary Stub",
                    "{1}{G}, {T}: Search your library for a land card, put it onto the battlefield, then shuffle.")));
            _game.Place(alice, cauldron, ZoneType.Library);
            zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

            Resolve(TapAbility(cauldron), reliquary);

            var granted = GrantedActivated(bearer);
            granted.Should().ContainSingle(
                "the bearer gains the imprinted creature's land-tutor ability");
            var tutor = granted[0];
            tutor.Source.Should().BeSameAs(bearer,
                "the granted ability is re-homed to the BEARER, not the exiled card");
            tutor.Costs.OfType<ManaCostCost>()
                .Should().ContainSingle(c => c.Description.Contains("G"));
            tutor.Costs.OfType<AdditionalCost>()
                .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                    "the re-homed {T} cost taps the BEARER");
            tutor.TargetRequests.Should().BeEmpty(
                "the search/pick happens at resolution — the ability targets nothing");

            // Resolving (no agent registered → deterministic first-eligible land)
            // tutors ALICE's land onto ALICE's battlefield, never Bob's.
            foreach (var effect in tutor.Effects) effect.Execute();

            aliceLand.Zone.Should().Be(ZoneType.Battlefield,
                "the re-homed tutor puts the controller's land onto the battlefield (CR 701.19a)");
            alice.Zones.Battlefield.GetCards().Should().Contain(aliceLand,
                "the land enters the BEARER's controller's battlefield");
            alice.Zones.Library.GetCards().Should().NotContain(aliceLand,
                "the land left the controller's library");
            bobLand.Zone.Should().Be(ZoneType.Library,
                "'your library' scopes to the ability's controller — the opponent's land is untouched");
            reliquary.Zone.Should().Be(ZoneType.Exile,
                "the exiled imprinted card is never touched by the granted ability");
        }
        finally
        {
            Majik.Core.Services.ZoneServiceRegistry.Remove(alice);
        }
    }

    [Fact]
    public void Grant_NonMana_SearchEquipmentToBattlefield_RehomesTutorToBearersController()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;
        Majik.Core.Services.ZoneServiceRegistry.Set(alice, zones);
        try
        {
            // Imprinted creature whose only ability tutors an Equipment onto the
            // battlefield: "{1}{W}, {T}: Search your library for an Equipment
            // card, put it onto the battlefield, then shuffle." (the
            // search-to-battlefield Equipment sibling of the land tutor). Sound to
            // re-home: the BEARER's controller searches THEIR library for the
            // Equipment (Artifact — Equipment subtype, CR 301.5d), it enters that
            // controller's battlefield, and the library is shuffled.
            var mystic = new Creature("Mystic Stub", "1W", 1, 2);
            _game.Place(alice, mystic, ZoneType.Graveyard);

            var bearer = SeatedBearer(alice, effects, zones);

            // An Equipment in ALICE's library (Artifact with the Equipment
            // subtype) — the sound tutor target.
            var sword = new Artifact("Sword Stub", "2",
                subtypes: new[] { CardSubtype.Equipment });
            _game.Place(alice, sword, ZoneType.Library);

            // A non-Equipment artifact in the library — must NOT be tutored
            // (the candidate filter is Equipment-only).
            var rock = new Artifact("Mana Rock Stub", "2");
            _game.Place(alice, rock, ZoneType.Library);

            var cauldron = GrantingCauldron(alice, effects, bus,
                OracleStub(("Mystic Stub",
                    "{1}{W}, {T}: Search your library for an Equipment card, put it onto the battlefield, then shuffle.")));
            _game.Place(alice, cauldron, ZoneType.Library);
            zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

            Resolve(TapAbility(cauldron), mystic);

            var granted = GrantedActivated(bearer);
            granted.Should().ContainSingle(
                "the bearer gains the imprinted creature's Equipment-tutor ability");
            var tutor = granted[0];
            tutor.Source.Should().BeSameAs(bearer,
                "the granted ability is re-homed to the BEARER, not the exiled card");

            foreach (var effect in tutor.Effects) effect.Execute();

            sword.Zone.Should().Be(ZoneType.Battlefield,
                "the re-homed tutor puts the controller's Equipment onto the battlefield");
            alice.Zones.Battlefield.GetCards().Should().Contain(sword,
                "the Equipment enters the BEARER's controller's battlefield");
            rock.Zone.Should().Be(ZoneType.Library,
                "a non-Equipment artifact is excluded by the printed candidate filter");
        }
        finally
        {
            Majik.Core.Services.ZoneServiceRegistry.Remove(alice);
        }
    }

    // -----------------------------------------------------------------------
    // knight-of-the-reliquary-typed-sac-tutor-grammar
    //
    // Two closes of the search-to-battlefield soundness boundary explicitly
    // deferred at the search-to-battlefield close (#2981):
    //
    //  (A) COST GRAMMAR — a typed-sacrifice cost token, "Sacrifice a
    //      <subtype> [or <subtype>]" (CR 701.16), reusing the typed-non-self
    //      SacrificeFilteredCost primitive shipped for Phyrexia's Core /
    //      Ramunap Ruins (#2831). This closes Knight of the Reliquary's EXACT
    //      printed line — "{T}, Sacrifice a Forest or Plains: Search your
    //      library for a land card, put it onto the battlefield, then shuffle."
    //      — which the binder previously skipped because the cost was unmodelled.
    //
    //  (B) EFFECT SHAPE — the search-to-battlefield candidate filter is
    //      broadened with the "basic land card" typed sub-filter (CR 305 land +
    //      CR 205.4 Basic supertype), so a "Search your library for a basic land
    //      card, put it onto the battlefield, then shuffle" tutor is now
    //      reconstructed too (only basic lands are eligible targets).
    // -----------------------------------------------------------------------

    [Fact]
    public void OracleBinder_ReconstructsTypedSacrificeCost_KnightExactLine()
    {
        var alice = _game.Alice;

        // The bearer the re-homed ability sources on — on the battlefield (the
        // Cauldron's only grantee). Knight's EXACT printed activated line, now
        // fully reconstructable: the typed-sacrifice cost ("Sacrifice a Forest
        // or Plains") + the {T} tap + the land-tutor-to-battlefield effect.
        var bearer = new Creature("Reliquary Stub", "1GW", 2, 2);
        _game.Place(alice, bearer);

        var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
            .RebuildActivatedAbilities(
                "{T}, Sacrifice a Forest or Plains: Search your library for a land "
                + "card, put it onto the battlefield, then shuffle.",
                bearer, alice);

        rebuilt.Should().ContainSingle(
            "the typed-sacrifice cost grammar + the land-tutor effect shape now "
            + "reconstruct Knight of the Reliquary's exact printed line");
        var tutor = rebuilt[0];

        tutor.Costs.OfType<AdditionalCost>()
            .Should().ContainSingle(c => c.CostType == AdditionalCostType.Tap,
                "the {T} cost taps the bearer");
        tutor.Costs.OfType<SacrificeFilteredCost>()
            .Should().ContainSingle(
                "the 'Sacrifice a Forest or Plains' cost is a typed-non-self "
                + "SacrificeFilteredCost over the controller's battlefield");

        // A Plains the controller controls (the sacrifice fodder — proves the
        // OR-branch of the typed filter matches Plains, not just Forest) and a
        // land in the controller's library (the tutor target).
        var plains = new Land("Plains");
        plains.AddSubtype(CardSubtype.Plains);
        _game.Place(alice, plains);

        var fetchTarget = new Land("Stomping Ground Stub");
        _game.Place(alice, fetchTarget, ZoneType.Library);

        // Pay the sacrifice cost, then resolve the tutor effect.
        var sacCost = tutor.Costs.OfType<SacrificeFilteredCost>().Single();
        sacCost.CanPay(alice).Should().BeTrue("a Plains the controller controls is eligible");
        sacCost.Pay(alice);

        foreach (var effect in tutor.Effects) effect.Execute();

        plains.Zone.Should().Be(ZoneType.Graveyard,
            "the typed-sacrifice cost sacrifices a Plains the controller controls (CR 701.16)");
        fetchTarget.Zone.Should().Be(ZoneType.Battlefield,
            "the land tutor puts a land from the controller's library onto the battlefield");
    }

    [Fact]
    public void OracleBinder_TypedSacrificeCost_RejectsNonControlledSubtype()
    {
        var alice = _game.Alice;

        var bearer = new Creature("Reliquary Stub", "1GW", 2, 2);
        _game.Place(alice, bearer);

        var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
            .RebuildActivatedAbilities(
                "{T}, Sacrifice a Forest or Plains: Search your library for a land "
                + "card, put it onto the battlefield, then shuffle.",
                bearer, alice);

        rebuilt.Should().ContainSingle();
        var sacCost = rebuilt[0].Costs.OfType<SacrificeFilteredCost>().Single();

        // The controller controls a Mountain — NOT a Forest or Plains, so the
        // typed-sacrifice cost is unpayable (CR 701.16 — no eligible permanent).
        var mountain = new Land("Mountain");
        mountain.AddSubtype(CardSubtype.Mountain);
        _game.Place(alice, mountain);

        sacCost.CanPay(alice).Should().BeFalse(
            "a Mountain is neither a Forest nor a Plains — the typed cost can't be paid");
    }

    [Fact]
    public void OracleBinder_ReconstructsBasicLandSearchToBattlefield()
    {
        var alice = _game.Alice;
        var zones = _game.Services.Zones;
        Majik.Core.Services.ZoneServiceRegistry.Set(alice, zones);
        try
        {
            var bearer = new Creature("Basic Ramp Stub", "1G", 2, 2);
            _game.Place(alice, bearer);

            // A BASIC land (Land + Basic supertype) — the only sound target for
            // the "basic land card" typed sub-filter.
            var basic = new Land("Forest");
            basic.AddSupertype(CardSupertype.Basic);
            basic.AddSubtype(CardSubtype.Forest);
            _game.Place(alice, basic, ZoneType.Library);

            // A NONBASIC land (Land, no Basic supertype) — must NOT be tutored.
            var nonbasic = new Land("Stomping Ground Stub");
            _game.Place(alice, nonbasic, ZoneType.Library);

            var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
                .RebuildActivatedAbilities(
                    "{1}{G}, {T}: Search your library for a basic land card, put it "
                    + "onto the battlefield, then shuffle.",
                    bearer, alice);

            rebuilt.Should().ContainSingle(
                "the search-to-battlefield shape now reconstructs the 'basic land "
                + "card' typed sub-filter");

            foreach (var effect in rebuilt[0].Effects) effect.Execute();

            basic.Zone.Should().Be(ZoneType.Battlefield,
                "the basic land is a legal target for the 'basic land card' filter");
            nonbasic.Zone.Should().Be(ZoneType.Library,
                "a nonbasic land is excluded by the 'basic land card' candidate filter");
        }
        finally
        {
            Majik.Core.Services.ZoneServiceRegistry.Remove(alice);
        }
    }

    // -----------------------------------------------------------------------
    // general-typed-subfilter-library-tutor-binder-grammar: the EFFECT-side
    // search/tutor grammar now reconstructs a general TYPED SUB-FILTER ("basic
    // land card", "Equipment card", a kindred subtype like "Squirrel card") in
    // the search-to-HAND shape, not only the open plain card-type forms. The
    // tutor-to-hand destination accepts a card of ANY type, so a sub-filter
    // predicate (CR 305 + CR 205.4 for basic land; CR 301.5d subtype membership
    // for Equipment / kindred) is sound to reconstruct here — it rides the same
    // controller-scoped LibrarySearch path, never the exiled imprinted card.
    // Headline unblock: Journeyer's Kite ("{3}, {T}: Search your library for a
    // basic land card, reveal it, put it into your hand, then shuffle.").
    // -----------------------------------------------------------------------

    [Fact]
    public void OracleBinder_ReconstructsBasicLandTutorToHand_JourneyersKiteLine()
    {
        var alice = _game.Alice;
        var zones = _game.Services.Zones;
        Majik.Core.Services.ZoneServiceRegistry.Set(alice, zones);
        try
        {
            var bearer = new Creature("Kite Stub", "2", 1, 1);
            _game.Place(alice, bearer);

            // A BASIC land (Land + Basic supertype) — the only legal target for
            // the "basic land card" typed sub-filter.
            var basic = new Land("Plains");
            basic.AddSupertype(CardSupertype.Basic);
            basic.AddSubtype(CardSubtype.Plains);
            _game.Place(alice, basic, ZoneType.Library);

            // A NONBASIC land (Land, no Basic supertype) — must NOT be tutored.
            var nonbasic = new Land("Stomping Ground Stub");
            _game.Place(alice, nonbasic, ZoneType.Library);

            var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
                .RebuildActivatedAbilities(
                    "{3}, {T}: Search your library for a basic land card, reveal it, "
                    + "put it into your hand, then shuffle.",
                    bearer, alice);

            rebuilt.Should().ContainSingle(
                "the tutor-to-hand shape now reconstructs the 'basic land card' "
                + "typed sub-filter (Journeyer's Kite's printed line)");
            var tutor = rebuilt[0];
            tutor.TargetRequests.Should().BeEmpty(
                "a library search is a hidden choice (CR 115.1a), not a chosen target");

            foreach (var effect in tutor.Effects) effect.Execute();

            alice.Zones.Hand.GetCards().Should().Contain(basic,
                "the basic land is a legal target for the 'basic land card' filter");
            alice.Zones.Hand.GetCards().Should().NotContain(nonbasic,
                "a nonbasic land is excluded by the 'basic land card' candidate filter");
            alice.Zones.Library.GetCards().Should().Contain(nonbasic,
                "the non-matching nonbasic land stays in the library");
        }
        finally
        {
            Majik.Core.Services.ZoneServiceRegistry.Remove(alice);
        }
    }

    [Fact]
    public void OracleBinder_ReconstructsKindredSubtypeTutorToHand()
    {
        var alice = _game.Alice;
        var zones = _game.Services.Zones;
        Majik.Core.Services.ZoneServiceRegistry.Set(alice, zones);
        try
        {
            var bearer = new Creature("Dragon Caller Stub", "1R", 2, 2);
            _game.Place(alice, bearer);

            // A Dragon creature (the legal kindred target) + a non-Dragon creature
            // (excluded by the subtype filter).
            var dragon = new Creature("Wyrm Stub", "4RR", 5, 5);
            dragon.AddSubtype(CardSubtype.Dragon);
            _game.Place(alice, dragon, ZoneType.Library);

            var other = new Creature("Bear Stub", "1G", 2, 2);
            _game.Place(alice, other, ZoneType.Library);

            var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
                .RebuildActivatedAbilities(
                    "{3}{R}, {T}: Search your library for a Dragon card, reveal it, "
                    + "put it into your hand, then shuffle.",
                    bearer, alice);

            rebuilt.Should().ContainSingle(
                "the tutor-to-hand shape now reconstructs a kindred subtype "
                + "sub-filter ('Dragon card')");

            foreach (var effect in rebuilt[0].Effects) effect.Execute();

            alice.Zones.Hand.GetCards().Should().Contain(dragon,
                "the Dragon is a legal target for the 'Dragon card' filter");
            alice.Zones.Hand.GetCards().Should().NotContain(other,
                "a non-Dragon is excluded by the kindred sub-filter");
        }
        finally
        {
            Majik.Core.Services.ZoneServiceRegistry.Remove(alice);
        }
    }

    // agatha-mother-of-runes-style-controller-scoped-candidate-gatherer-rebind —
    // the GENERALIZED seam: the DATA-DRIVEN reconstructable protection-grant
    // ("Target creature YOU control gains protection …", the Mother of Runes /
    // Giver of Runes shape) built by OracleActivatedAbilityBinder must carry a
    // re-homeable controller-scoped candidate gatherer — NOT a closure that
    // captures the authoring controller — so re-sourcing it onto a bearer
    // controlled by a DIFFERENT player (Agatha's grant, CR 707.2 / 613.1f)
    // re-scopes "you control" to the NEW controller's board. This is the
    // reusable primitive the specific MotherOfRunesFactory slice (#2987) only
    // proved for the bespoke factory; here it must hold on the reconstructable
    // path Agatha actually uses for arbitrary imprinted cards.
    [Fact]
    public void OracleBinder_ProtectionGrant_RehomesYouControlGathererToBearersController()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;

        // The imprinted (would-be exiled) card, authored under Alice.
        var imprinted = new Creature("Runes Stub", "{W}", 2, 2);
        imprinted.SetController(alice);
        _game.Place(alice, imprinted, ZoneType.Graveyard);

        // Reconstruct the "you control"-scoped protection-grant from oracle text
        // (authoring controller = Alice).
        var rebuilt = Majik.Core.CardData.OracleActivatedAbilityBinder
            .RebuildActivatedAbilities(
                "{T}: Target creature you control gains protection from the "
                + "color of your choice until end of turn.",
                imprinted, alice);

        rebuilt.Should().ContainSingle(
            "the protection-grant 'you control' shape reconstructs from oracle text");
        var authored = rebuilt[0];

        // Bob is the bearer's controller; Bob controls a creature, Alice another.
        var bearer = new Creature("Cauldron Bearer", "{2}", 2, 2);
        _game.Place(bob, bearer);

        var aliceCreature = new Creature("Alice Bear", "1G", 2, 2);
        _game.Place(alice, aliceCreature);

        var bobCreature = new Creature("Bob Bear", "1G", 2, 2);
        _game.Place(bob, bobCreature);

        // Agatha re-homes the reconstructed ability onto the Bob-controlled bearer.
        var rebound = authored.RebindTo(bearer, bob);

        var candidates = rebound.TargetRequests.Single().CandidateGatherer!(null!);

        candidates.Should().Contain(bobCreature,
            "the re-homed 'target creature you control' gathers the NEW "
            + "controller's (Bob's) board");
        candidates.Should().Contain(bearer,
            "the bearer is a creature Bob controls and a legal 'you control' target");
        candidates.Should().NotContain(aliceCreature,
            "the gatherer must NOT read the exiled card owner's (Alice's) board "
            + "after re-home — that is the controller-scoped-gatherer-rebind bug");
    }

    // -----------------------------------------------------------------------
    // agatha-bespoke-creature-activated-ability-incremental-audit-tail —
    // Fiery Hellhound + Wall of Fire are bespoke [CardName]-factory creatures
    // whose sole non-mana activated ability is a firebreathing self-pump
    // ("{R}: This creature gets +1/+0 until end of turn", CR 613.1f Layer 7c).
    // The factory closure previously captured `card` and built the
    // PumpUntilEndOfTurnEffect against it at AUTHOR time + was NOT RebindSafe,
    // so Agatha's Soul Cauldron's group-grant emitted nothing for it (the
    // OracleActivatedAbilityBinder oracle-rebuild fallback could reconstruct
    // the shape, but the REAL factory ability stayed un-re-homeable). The
    // migration retargets the pump to `(ctx.Source as Creature) ?? card` —
    // built + registered at RESOLUTION time off the live ResolutionContext.Source
    // (the new bearer after a RebindTo) — and marks the ability RebindSafe, so
    // Agatha re-homes the REAL ability via ActivatedAbility.RebindTo (CR 707.2 /
    // 613.1f): the BEARER gets pumped, never the exiled firebreather.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_FieryHellhound_SelfPumpToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        // A REAL bespoke [CardName]-factory creature in the graveyard. Its
        // {R}: +1/+0 self-pump is now RebindSafe (reads ResolutionContext.Source).
        var hellhound = (Creature)_game.Game.CreateCard(alice, "Fiery Hellhound");
        var realAbilities = hellhound.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Fiery Hellhound has exactly one non-mana activated ability — the firebreathing pump");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Fiery Hellhound pump reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, hellhound, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        // OracleStub deliberately returns NOTHING so the only way the pump is
        // granted is via RebindTo of the REAL factory ability.
        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), hellhound);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains Fiery Hellhound's REAL firebreathing via RebindTo");
        var pump = granted[0];
        pump.Source.Should().BeSameAs(bearer, "re-homed to the BEARER (CR 707.2)");
        pump.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        // Resolving the re-homed pump pumps the BEARER (+1/+0), never the exiled
        // firebreather. Resolve through the ability path so
        // ResolutionContext.Source = the rebound ability's source (the bearer).
        var powerBefore = bearer.GetPower();
        await pump.ResolveAsync(agent: null, game: null);
        bearer.GetPower().Should().Be(powerBefore + 1,
            "the re-homed pump boosts the BEARER (ResolutionContext.Source = bearer)");
    }

    [Fact]
    public async Task Grant_RebindsBespokeFactoryCreature_WallOfFire_SelfPumpToBearer()
    {
        var alice = _game.Alice;
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;
        var zones = _game.Services.Zones;

        var wall = (Creature)_game.Game.CreateCard(alice, "Wall of Fire");
        var realAbilities = wall.Abilities.OfType<ActivatedAbility>()
            .Where(a => a is not IManaAbility)
            .ToList();
        realAbilities.Should().ContainSingle(
            "Wall of Fire has exactly one non-mana activated ability — the firebreathing pump");
        realAbilities.Should().OnlyContain(a => a.RebindSafe,
            "the migrated Wall of Fire pump reads ResolutionContext.Source and is RebindSafe");
        _game.Place(alice, wall, ZoneType.Graveyard);

        var bearer = SeatedBearer(alice, effects, zones);

        var cauldron = GrantingCauldron(alice, effects, bus, OracleStub());
        _game.Place(alice, cauldron, ZoneType.Library);
        zones.MoveCard(cauldron, ZoneType.Library, ZoneType.Battlefield, alice);

        Resolve(TapAbility(cauldron), wall);

        var granted = GrantedActivated(bearer);
        granted.Should().ContainSingle(
            "the bearer gains Wall of Fire's REAL firebreathing via RebindTo");
        var pump = granted[0];
        pump.Source.Should().BeSameAs(bearer, "re-homed to the BEARER (CR 707.2)");
        pump.RebindSafe.Should().BeTrue("RebindTo preserves the re-source provenance");

        var powerBefore = bearer.GetPower();
        await pump.ResolveAsync(agent: null, game: null);
        bearer.GetPower().Should().Be(powerBefore + 1,
            "the re-homed pump boosts the BEARER (ResolutionContext.Source = bearer)");
    }

    [Fact]
    public async Task BespokeFirebreather_SelfPump_ResolvesOnOwnSourceWhenNotRebound()
    {
        // Sanity: the migrated effect still pumps its OWN source on the normal
        // (un-rebound) ability resolution path — ResolutionContext.Source = the
        // card itself.
        var alice = _game.Alice;
        var effects = _game.Services.Effects;

        var hellhound = (Creature)_game.Game.CreateCard(alice, "Fiery Hellhound");
        hellhound.ActiveEffects = effects;
        var pump = hellhound.Abilities.OfType<ActivatedAbility>()
            .Single(a => a is not IManaAbility);

        var powerBefore = hellhound.GetPower();
        await pump.ResolveAsync(agent: null, game: null);
        hellhound.GetPower().Should().Be(powerBefore + 1,
            "resolving the un-rebound firebreathing pumps its own source");
    }
}
