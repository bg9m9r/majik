using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #4191 — the Aura rules in a real game, read from the printed Enchant line
/// (<see cref="AuraEnchant"/>): the target as the spell is cast (CR 303.4a,
/// 601.2c), the attachment as it resolves (CR 608.3), the recheck (CR
/// 608.2b) and the state-based action for an attachment the enchant ability
/// no longer allows (CR 303.4c, 704.5m).
/// </summary>
public class AuraEnchantInAGameTests
{
    private static Permanent Perm(Card c) => (Permanent)c;

    [Fact]
    public async Task AnAuraSpell_TargetsWhatItEnchants_AndEntersAttached()
    {
        var game = new TestGame();
        var bears = Perm(game.Place(game.Bob, "Grizzly Bears"));
        var aura = Perm(game.Place(game.Alice, "Madcap Skills", ZoneType.Hand));
        game.AddMana(game.Alice, "1R");
        Permanent? attachedAsItEntered = null;
        game.Services.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, aura) && e.ToZone == ZoneType.Battlefield) attachedAsItEntered = aura.AttachedTo;
        });

        (await game.CastAsync(game.Alice, aura, bears)).Should().BeTrue();
        await game.ResolveAsync();

        aura.Zone.Should().Be(ZoneType.Battlefield);
        attachedAsItEntered.Should().BeSameAs(bears, "it enters attached (CR 608.3), not attached afterwards");
        aura.AttachedTo.Should().BeSameAs(bears);
        aura.Controller.Should().BeSameAs(game.Alice, "the Aura's controller is its caster, whoever controls the creature (CR 303.4e)");
        bears.Controller.Should().BeSameAs(game.Bob);
        game.CheckStateBasedActions();
        aura.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task AnAuraSpell_CannotTargetWhatItsEnchantLineDoesNotAllow()
    {
        var game = new TestGame();
        var mountain = Perm(game.Place(game.Alice, "Mountain"));
        var aura = Perm(game.Place(game.Alice, "Madcap Skills", ZoneType.Hand));
        game.AddMana(game.Alice, "1R");

        (await game.CastAsync(game.Alice, aura, mountain)).Should().BeFalse("Enchant creature: a land is not a legal target (CR 303.4a, 601.2c)");

        aura.Zone.Should().Be(ZoneType.Hand);
        aura.AttachedTo.Should().BeNull();
    }

    [Fact]
    public async Task AnAuraSpell_WhoseTargetLeft_IsCountered_AndGoesToTheGraveyard()
    {
        var game = new TestGame();
        var bears = Perm(game.Place(game.Bob, "Grizzly Bears"));
        var aura = Perm(game.Place(game.Alice, "Madcap Skills", ZoneType.Hand));
        game.AddMana(game.Alice, "1R");
        (await game.CastAsync(game.Alice, aura, bears)).Should().BeTrue();

        game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();

        aura.Zone.Should().Be(ZoneType.Graveyard, "its only target is illegal (CR 608.2b)");
        aura.AttachedTo.Should().BeNull();
    }

    [Fact]
    public async Task AnAuraSpell_WhoseTargetWasBlinked_IsCountered()
    {
        var game = new TestGame();
        var bears = Perm(game.Place(game.Bob, "Grizzly Bears"));
        var aura = Perm(game.Place(game.Alice, "Madcap Skills", ZoneType.Hand));
        game.AddMana(game.Alice, "1R");
        (await game.CastAsync(game.Alice, aura, bears)).Should().BeTrue();

        // CR 400.7 — the Bears that return are a new object.
        game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Exile);
        game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Battlefield);
        await game.ResolveAsync();

        aura.Zone.Should().Be(ZoneType.Graveyard);
        bears.Attachments.Should().BeEmpty();
    }

    [Fact]
    public void AnAura_WhoseCreatureWasBlinked_GoesToTheGraveyard()
    {
        var game = new TestGame();
        var bears = Perm(game.Place(game.Alice, "Grizzly Bears"));
        var aura = Perm(game.Place(game.Alice, "Madcap Skills"));
        aura.AttachTo(bears);
        game.CheckStateBasedActions();
        aura.Zone.Should().Be(ZoneType.Battlefield);

        game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Exile);
        game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Battlefield);
        game.CheckStateBasedActions();

        aura.Zone.Should().Be(ZoneType.Graveyard, "the returned creature is a new object (CR 400.7, 704.5m)");
        bears.Attachments.Should().BeEmpty();
    }

    /// <summary>CR 303.4c, 303.4e, 704.5m — "Enchant creature you control":
    /// when another player gains control of the creature, the Aura's
    /// controller no longer controls it, so the Aura is put into its owner's
    /// graveyard.</summary>
    [Fact]
    public void EnchantCreatureYouControl_GoesToTheGraveyard_WhenTheCreatureChangesController()
    {
        var game = new TestGame();
        var bears = Perm(game.Place(game.Alice, "Grizzly Bears"));
        var aura = Perm(game.Place(game.Alice, "Cartouche of Solidarity"));
        aura.AttachTo(bears);
        game.CheckStateBasedActions();
        aura.Zone.Should().Be(ZoneType.Battlefield, "Alice controls both");

        bears.ChangeController(game.Bob);
        game.CheckStateBasedActions();

        aura.Zone.Should().Be(ZoneType.Graveyard);
        game.Alice.Zones.Graveyard.GetCards().Should().Contain(aura);
    }

    /// <summary>CR 303.4c, 303.4e, 704.5m — "you" in "Enchant creature you
    /// control" is the Aura's controller: when another player gains control
    /// of the Aura, the creature is no longer one its controller controls,
    /// and the Aura is put into its owner's graveyard.</summary>
    [Fact]
    public void EnchantCreatureYouControl_GoesToItsOwnersGraveyard_WhenTheAuraChangesController()
    {
        var game = new TestGame();
        var bears = Perm(game.Place(game.Alice, "Grizzly Bears"));
        var aura = Perm(game.Place(game.Alice, "Cartouche of Solidarity"));
        aura.AttachTo(bears);

        aura.ChangeController(game.Bob);
        game.CheckStateBasedActions();

        aura.Zone.Should().Be(ZoneType.Graveyard);
        game.Alice.Zones.Graveyard.GetCards().Should().Contain(aura, "its owner's graveyard, not its controller's");
        bears.Attachments.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>CR 303.4e — "Enchant creature" says nothing of who controls
    /// it: the Aura stays when the creature changes controller, and keeps
    /// its own controller.</summary>
    [Fact]
    public void EnchantCreature_Stays_WhenTheCreatureChangesController()
    {
        var game = new TestGame();
        var bears = Perm(game.Place(game.Alice, "Grizzly Bears"));
        var aura = Perm(game.Place(game.Alice, "Madcap Skills"));
        aura.AttachTo(bears);

        bears.ChangeController(game.Bob);
        game.CheckStateBasedActions();

        aura.Zone.Should().Be(ZoneType.Battlefield);
        aura.AttachedTo.Should().BeSameAs(bears);
        aura.Controller.Should().BeSameAs(game.Alice);
    }

    /// <summary>CR 303.4c, 704.5m — "Enchant creature" on an animated land:
    /// when the land stops being a creature at end of turn, the Aura is put
    /// into the graveyard.</summary>
    [Fact]
    public async Task EnchantCreature_GoesToTheGraveyard_WhenTheAnimatedLandStopsBeingACreature()
    {
        var game = new TestGame(alice: new(Deck: new[] { "Mountain" }));
        var factory = Perm(game.Place(game.Alice, "Mutavault"));
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, factory.Abilities.OfType<Majik.Core.Abilities.IActivatedAbility>()
            .Single(a => a is not Majik.Core.Abilities.IManaAbility))).Should().BeTrue();
        await game.ResolveAsync();
        factory.IsEffectivelyCreature().Should().BeTrue();
        var aura = Perm(game.Place(game.Alice, "Madcap Skills", ZoneType.Hand));
        game.AddMana(game.Alice, "1R");
        (await game.CastAsync(game.Alice, aura, factory)).Should().BeTrue("an animated land is a creature (CR 205.1b)");
        await game.ResolveAsync();
        aura.AttachedTo.Should().BeSameAs(factory);

        // A whole turn of Alice's: its cleanup step ends "until end of turn"
        // (CR 514.2), and state-based actions are checked there (CR 514.3a).
        await game.RunTurnAsync(game.Alice);
        game.CheckStateBasedActions();

        factory.IsEffectivelyCreature().Should().BeFalse();
        aura.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>CR 702.11b — hexproof stops the targeting, not the
    /// attachment: an opponent's Aura cannot target the creature, and an
    /// Aura already on it stays.</summary>
    [Fact]
    public async Task Hexproof_StopsAnOpponentsAuraSpell_ButNotAnAuraAlreadyAttached()
    {
        var game = new TestGame();
        var bogle = Perm(game.Place(game.Bob, "Slippery Bogle"));
        var cast = Perm(game.Place(game.Alice, "Madcap Skills", ZoneType.Hand));
        game.AddMana(game.Alice, "1R");
        (await game.CastAsync(game.Alice, cast, bogle)).Should().BeFalse("hexproof (CR 702.11b)");

        var attached = Perm(game.Place(game.Alice, "Madcap Skills"));
        attached.AttachTo(bogle);
        game.CheckStateBasedActions();

        attached.Zone.Should().Be(ZoneType.Battlefield, "attachment is not targeting (CR 303.4c)");
        attached.AttachedTo.Should().BeSameAs(bogle);
    }

    /// <summary>Three seats (CR 102.2): the third player's Aura targets
    /// either other player's creature, and "you control" in an enchant line
    /// means the caster alone.</summary>
    [Fact]
    public async Task ThreeSeats_TheThirdPlayersAura_EnchantsAnyPlayersCreature_AndYouControlMeansItsCaster()
    {
        var game = new TestGame(carol: new());
        var carol = game.Players[2];
        var alices = Perm(game.Place(game.Alice, "Grizzly Bears"));
        var bobs = Perm(game.Place(game.Bob, "Grizzly Bears"));
        var carols = Perm(game.Place(carol, "Grizzly Bears"));
        game.SetTurn(carol);

        var any = TargetEvaluator.Candidates(AuraEnchant.SpecOf("Madcap Skills")!, game.Context(carol), new TargetChooser(carol));
        any.Should().BeEquivalentTo(new[] { alices, bobs, carols });
        var own = TargetEvaluator.Candidates(AuraEnchant.SpecOf("Cartouche of Solidarity")!, game.Context(carol), new TargetChooser(carol));
        own.Should().Equal(carols);

        var aura = Perm(game.Place(carol, "Dead Weight", ZoneType.Hand));
        game.AddMana(carol, "B");
        (await game.CastAsync(carol, aura, bobs)).Should().BeTrue();
        await game.ResolveAsync();

        bobs.Zone.Should().Be(ZoneType.Graveyard, "-2/-2 from Carol's Dead Weight (CR 704.5f)");
        aura.Zone.Should().Be(ZoneType.Graveyard, "its creature is gone (CR 704.5m)");
        carol.Zones.Graveyard.GetCards().Should().Contain(aura, "an Aura goes to its owner's graveyard");
        alices.Zone.Should().Be(ZoneType.Battlefield);
    }
}
