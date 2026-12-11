using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

public sealed class AuraEntryInAGameTests
{
    [Fact]
    public void TokenCopy_EntersAttachedToTheHostChosenByItsController()
    {
        using var game = new TestGame();
        var oldHost = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var newHost = (Permanent)game.Place(game.Bob, "Slippery Bogle");
        var original = (Permanent)game.Place(game.Alice, "Pacifism");
        original.AttachTo(oldHost);
        game.Script(game.Bob).QueueFromPile(newHost);
        Permanent? hostAtEntry = null;
        game.Services.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.ToZone == ZoneType.Battlefield && move.Card is Permanent { IsToken: true } token)
                hostAtEntry = token.AttachedTo;
        });

        var copy = TokenFactory.CreateCopies(original, game.Bob).Should().ContainSingle().Subject;
        hostAtEntry.Should().BeSameAs(newHost);
        copy.AttachedTo.Should().BeSameAs(newHost);
        original.AttachedTo.Should().BeSameAs(oldHost);
    }

    [Theory]
    [InlineData("Replenish", "3W")]
    [InlineData("Brilliant Restoration", "3WWWW")]
    public async Task MassReturn_AttachesPacifismToAnOpponentsHexproofCreature(string name, string mana)
    {
        using var game = new TestGame(alice: new(Deck: ["Plains"]), bob: new(Deck: ["Forest"]));
        var host = (Permanent)game.Place(game.Bob, "Slippery Bogle");
        var aura = (Permanent)game.Place(game.Alice, "Pacifism", ZoneType.Graveyard);
        var spell = game.Place(game.Alice, name, ZoneType.Hand);
        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, mana);
        var cast = await game.CastAsync(game.Alice, spell);
        // #5474 supplies Replenish's production definition. The same game must
        // pass the return assertions as soon as that definition ships.
        if (name == "Replenish" && Majik.Core.CardData.NewCards.AwaitsDefinition(name))
        {
            cast.Should().BeFalse();
            game.Script(game.Alice).ActionsReversed.Should().ContainSingle(reason => reason.Contains("no card definition"));
            spell.Zone.Should().Be(ZoneType.Hand);
            aura.Zone.Should().Be(ZoneType.Graveyard);
            return;
        }
        cast.Should().BeTrue(string.Join(", ", game.Script(game.Alice).ActionsReversed));
        await game.ResolveAsync();

        spell.Zone.Should().Be(ZoneType.Graveyard);
        aura.Zone.Should().Be(ZoneType.Battlefield);
        aura.AttachedTo.Should().BeSameAs(host);
    }

    [Fact]
    public void NoCreature_KeepsTheCardInExileAndDoesNotCreateACopy()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Forest");
        var aura = (Permanent)game.Place(game.Alice, "Pacifism", ZoneType.Exile);
        var moves = game.Record<CardMovedEvent>();
        game.Services.Zones.MoveCardTo(aura, ZoneType.Battlefield, game.Bob);
        TokenFactory.CreateCopies(aura, game.Bob).Should().BeEmpty();

        aura.Zone.Should().Be(ZoneType.Exile);
        game.Alice.Zones.Exile.GetCards().Should().Contain(aura);
        moves.Should().NotContain(m => m.ToZone == ZoneType.Battlefield);
    }

    [Fact]
    public void ProtectionFromWhite_PreventsPacifismEntering()
    {
        using var game = new TestGame();
        var host = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        host.AddAbility(new ProtectionAbility("white"));
        var aura = (Permanent)game.Place(game.Alice, "Pacifism", ZoneType.Graveyard);

        game.Services.Zones.MoveCardTo(aura, ZoneType.Battlefield);
        aura.Zone.Should().Be(ZoneType.Graveyard);
        host.Attachments.Should().BeEmpty();
    }

    [Fact]
    public void ACopyRedirectedByAnEntryReplacementLeavesNoPendingRegistration()
    {
        using var game = new TestGame();
        game.Place(game.Bob, "Grizzly Bears");
        var aura = (Permanent)game.Enter(game.Bob, "Pacifism");
        Permanent? diverted = null;
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.ToZone == ZoneType.Battlefield && move.Card is Permanent { IsToken: true },
            (move, _) =>
            {
                diverted = (Permanent)move.Card;
                return move with { ToZone = ZoneType.Exile };
            }));
        TokenFactory.CreateCopies(aura, game.Alice).Should().BeEmpty();
        diverted.Should().NotBeNull();
        CopyGifts.Latest(game.Services.Effects, diverted!, asEntering: true).Should().BeNull();
    }

    [Fact]
    public void ARoleCreatedAttachedToASpecifiedCreature_EntersOnThatCreature()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Grizzly Bears");
        var host = (Permanent)game.Place(game.Bob, "Slippery Bogle");
        Permanent? hostAtEntry = null;
        game.Services.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.ToZone == ZoneType.Battlefield && move.Card is Permanent { IsToken: true } role)
                hostAtEntry = role.AttachedTo;
        });
        var aura = TokenFactory.CreatePredefined(PredefinedToken.RoyalRole, game.Alice, attachedTo: host)
            .Should().ContainSingle().Subject;
        hostAtEntry.Should().BeSameAs(host);
        aura.AttachedTo.Should().BeSameAs(host);
    }

    [Fact]
    public void TheIncomingControllerChoosesAmongTheirCreaturesAfterControlReplacement()
    {
        using var game = new TestGame(carol: new());
        game.Place(game.Alice, "Grizzly Bears");
        var first = game.Place(game.Bob, "Runeclaw Bear");
        var second = game.Place(game.Bob, "Slippery Bogle");
        var aura = (Permanent)game.Place(game.Carol, "Cartouche of Solidarity", ZoneType.Hand);
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => move.Card == aura, (move, _) => move with { Controller = game.Bob },
            step: ReplacementStep.IncomingControl));
        var asked = 0;
        game.Script(game.Bob).QueueFromPile(options =>
        {
            asked++;
            options.Should().Equal(first, second);
            return second;
        });

        game.Services.Zones.MoveCardTo(aura, ZoneType.Battlefield, game.Alice);
        asked.Should().Be(1);
        aura.Controller.Should().BeSameAs(game.Bob);
        game.Bob.Zones.Battlefield.ContainsCard(aura).Should().BeTrue();
        aura.Enchanted.Should().BeSameAs(second);
    }

    [Theory]
    [InlineData("Trespasser's Curse", false)]
    [InlineData("Psychic Possession", true)]
    public void APlayerHostSurvivesStateBasedActions(string name, bool opponentOnly)
    {
        using var game = new TestGame();
        var aura = (Permanent)game.Place(game.Alice, name, ZoneType.Exile);
        var seat = opponentOnly ? game.Bob : game.Alice;
        game.Services.Zones.MoveCard(aura, ZoneType.Exile, ZoneType.Battlefield, game.Alice,
            auraEntry: opponentOnly ? null : AuraEntry.AttachedTo(seat));
        game.CheckStateBasedActions();
        aura.Zone.Should().Be(ZoneType.Battlefield);
        aura.Enchanted.Should().BeSameAs(seat);
        if (opponentOnly)
        {
            game.Services.Zones.MoveCardTo(aura, ZoneType.Hand);
            game.Services.Zones.MoveCard(aura, ZoneType.Hand, ZoneType.Battlefield, game.Alice,
                auraEntry: AuraEntry.AttachedTo(game.Alice));
            aura.Zone.Should().Be(ZoneType.Hand);
        }
    }

    [Fact]
    public void AGraveyardCardsProtectionBeginsWhenItEntersTheBattlefield()
    {
        using var game = new TestGame();
        var host = (Permanent)game.Place(game.Bob, "White Knight", ZoneType.Graveyard);
        var aura = (Permanent)game.Enter(game.Alice, "Animate Dead");
        aura.Enchanted.Should().BeSameAs(host);
        game.CheckStateBasedActions();
        aura.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Zones.MoveCardTo(host, ZoneType.Battlefield);
        Majik.Core.Rules.Protection.IsProtectedFrom(host, aura).Should().BeTrue();
    }

    [Fact]
    public void GraveyardAuraLosesTheHostWhenThatCardBecomesANewObject()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);
        var host = game.Place(game.Bob, "Lightning Bolt", ZoneType.Graveyard);
        var aura = (Permanent)game.Enter(game.Alice, "Spellweaver Volute");
        game.CheckStateBasedActions();
        aura.Enchanted.Should().BeSameAs(host);
        aura.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Zones.MoveCardTo(host, ZoneType.Exile);
        game.Services.Zones.MoveCardTo(host, ZoneType.Graveyard);
        game.CheckStateBasedActions();
        aura.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void SimultaneousChoicesUseTheOldBattlefieldInApnapOrder()
    {
        using var game = new TestGame();
        game.SetTurn(game.Bob);
        var old = game.Place(game.Alice, "Grizzly Bears");
        var other = game.Place(game.Bob, "Slippery Bogle");
        var creature = game.Place(game.Alice, "Hill Giant", ZoneType.Graveyard);
        var first = (Permanent)game.Place(game.Alice, "Pacifism", ZoneType.Graveyard);
        var second = (Permanent)game.Place(game.Bob, "Madcap Skills", ZoneType.Graveyard);
        var coronet = game.Place(game.Alice, "Daybreak Coronet", ZoneType.Graveyard);
        var enchantmentAura = game.Place(game.Alice, "Power Leak", ZoneType.Graveyard);
        var registered = false;
        first.AddBattlefieldRegistration(() =>
        {
            first.Enchanted.Should().BeSameAs(old);
            second.Enchanted.Should().BeSameAs(old);
            registered = true;
            return () => { };
        });
        var asked = new List<string>();
        foreach (var player in game.Players)
            game.Script(player).QueueFromPile(options =>
            {
                asked.Add(player.Name);
                options.Should().BeEquivalentTo([old, other]);
                return old;
            });
        var observed = 0;
        game.Services.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move.ToZone != ZoneType.Battlefield) return;
            observed++;
            first.Enchanted.Should().BeSameAs(old);
            second.Enchanted.Should().BeSameAs(old);
            creature.Zone.Should().Be(ZoneType.Battlefield);
        });
        game.Services.Zones.MoveCardsTo([
            new(creature, ZoneType.Battlefield), new(first, ZoneType.Battlefield), new(second, ZoneType.Battlefield),
            new(coronet, ZoneType.Battlefield), new(enchantmentAura, ZoneType.Battlefield)]);
        asked.Should().Equal(game.Bob.Name, game.Alice.Name);
        registered.Should().BeTrue();
        observed.Should().Be(3);
        coronet.Zone.Should().Be(ZoneType.Graveyard);
        enchantmentAura.Zone.Should().Be(ZoneType.Graveyard);

        // An earlier instruction has finished (as on Warp World). Its entrants are now available.
        game.Services.Zones.MoveCardTo(coronet, ZoneType.Battlefield);
        ((Permanent)coronet).Enchanted.Should().BeSameAs(old);
    }

    [Fact]
    public void AuraSwapIsAllOrNothingAndRetetherRestrictsTheChoice()
    {
        using var game = new TestGame();
        var host = (Permanent)game.Place(game.Alice, "Forest");
        var outgoing = (Permanent)game.Place(game.Alice, "Wild Growth");
        outgoing.AttachTo(host);
        var incoming = (Permanent)game.Place(game.Alice, "Pacifism", ZoneType.Hand);
        var other = game.Place(game.Alice, "Grizzly Bears");
        game.Services.Zones.SwapAura(outgoing, incoming, game.Alice);
        incoming.Zone.Should().Be(ZoneType.Hand);
        outgoing.Enchanted.Should().BeSameAs(host);
        var landAura = (Permanent)game.Place(game.Alice, "Fertile Ground", ZoneType.Hand);
        game.Services.Zones.SwapAura(outgoing, landAura, game.Alice);
        landAura.Enchanted.Should().BeSameAs(host);
        outgoing.Zone.Should().Be(ZoneType.Hand);
        var flexible = (Permanent)game.Place(game.Alice, "Song of the Dryads", ZoneType.Graveyard);
        game.Services.Zones.MoveCard(flexible, ZoneType.Graveyard, ZoneType.Battlefield, game.Alice,
            auraEntry: new AuraEntry.Restricted(TargetSpec.Creature()));
        flexible.Enchanted.Should().BeSameAs(other);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AuraSwapCanReturnAnOwnedTokenToHandIfTheIncomingCardCanEnchantItsHost(bool legal)
    {
        using var game = new TestGame();
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        var original = (Permanent)game.Enter(game.Alice, "Wild Growth");
        var token = TokenFactory.CreateCopies(original, game.Alice).Single();
        var incoming = (Permanent)game.Place(game.Alice, legal ? "Fertile Ground" : "Pacifism", ZoneType.Hand);
        var moves = game.Record<CardMovedEvent>();

        game.Services.Zones.SwapAura(token, incoming, game.Alice);

        if (legal)
        {
            // Rules 702.65a and 111.7. The outgoing permanent can be a token.
            moves.Should().Contain(e => e.Card == token && e.FromZone == ZoneType.Battlefield && e.ToZone == ZoneType.Hand);
            incoming.Enchanted.Should().BeSameAs(forest);
            game.CheckStateBasedActions();
            game.Alice.Zones.Hand.ContainsCard(token).Should().BeFalse();
        }
        else
        {
            moves.Should().BeEmpty();
            token.Enchanted.Should().BeSameAs(forest);
            incoming.Zone.Should().Be(ZoneType.Hand);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEffectPuttingAnAuraFromTheStackOntoTheBattlefieldUsesItsInstruction(bool specified)
    {
        using var game = new TestGame();
        var first = game.Place(game.Alice, "Grizzly Bears");
        var second = game.Place(game.Bob, "Slippery Bogle");
        var aura = (Permanent)game.Place(game.Alice, "Pacifism", ZoneType.Stack);
        if (!specified) game.Script(game.Bob).QueueFromPile(second);
        game.Services.Zones.MoveCard(aura, ZoneType.Stack, ZoneType.Battlefield, game.Bob,
            auraEntry: specified ? AuraEntry.AttachedTo(first) : null);
        aura.Enchanted.Should().BeSameAs(specified ? first : second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyEnchantmentUsesTheChosenFaceAsItResolves(bool refuse)
    {
        using var game = new TestGame(alice: new(Deck: ["Island"]), bob: new(Deck: ["Forest"]));
        var originalHost = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var donor = (Permanent)game.Place(game.Bob, "Cartouche of Solidarity");
        donor.AttachTo(originalHost);
        var other = (Permanent)game.Place(game.Alice, "Slippery Bogle");
        if (refuse) other.AddAbility(new ProtectionAbility("white"));
        var copier = (Permanent)game.Place(game.Alice, "Copy Enchantment", ZoneType.Hand);
        game.Script(game.Alice).QueueFromPile(donor);
        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, "2U");
        (await game.CastAsync(game.Alice, copier)).Should().BeTrue();
        var entry = game.Record<CardMovedEvent>();
        await game.ResolveAsync();
        if (refuse)
        {
            copier.Zone.Should().Be(ZoneType.Graveyard);
            entry.Should().NotContain(m => m.Card == copier && m.ToZone == ZoneType.Battlefield);
            CopyGifts.Latest(game.Services.Effects, copier, asEntering: true).Should().BeNull();
        }
        else
        {
            copier.Zone.Should().Be(ZoneType.Battlefield);
            copier.Enchanted.Should().BeSameAs(other);
        }
        donor.Enchanted.Should().BeSameAs(originalHost);
    }

    [Fact]
    public async Task CopyingATargetTokenYouControlCanChooseARoleAndGiveItsCopyAnotherHost()
    {
        using var game = new TestGame();
        var original = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var other = (Permanent)game.Place(game.Bob, "Slippery Bogle");
        var role = TokenFactory.CreatePredefined(PredefinedToken.RoyalRole, game.Alice, attachedTo: original).Single();
        game.Script(game.Alice).QueueFromPile(other);

        var copy = await Majik.Core.CardData.Factories.EsikasChariotFactory.CreateCopyOfTargetToken(
            game.Alice, trigger: null, picker: _ => role, zones: game.Services.Zones,
            ctx: Majik.Core.Abilities.ResolutionContext.For(game.Alice, null, game.Context(), null));

        copy.Should().NotBeNull();
        copy!.Enchanted.Should().BeSameAs(other);
        role.Enchanted.Should().BeSameAs(original);
    }

    [Fact]
    public void CopiesOfDifferentPermanentsChooseAgainstTheSameBattlefield()
    {
        using var game = new TestGame();
        var bear = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var aura = (Permanent)game.Enter(game.Bob, "Cartouche of Solidarity");
        aura.Enchanted.Should().BeSameAs(bear);

        // The two new creatures enter alongside the two proposed Auras. Alice
        // controlled no creature when the Cartouches had to choose their hosts.
        var created = Majik.Core.CardData.Factories.DoppelgangFactory.Resolve(
            game.Alice, [bear, aura], game.Services.Zones);

        created.Should().HaveCount(2).And.OnlyContain(p => p.Name == "Grizzly Bears");
        game.Alice.Zones.Battlefield.CardsView.Should().BeEquivalentTo(created);
    }

    [Fact]
    public void AnEarlierInstructionCanSupplyTheHostThatASimultaneousMoveCouldNot()
    {
        using var game = new TestGame();
        var creature = game.Place(game.Bob, "Nimble Mongoose", ZoneType.Library); // shroud permits the entry choice
        var aura = (Permanent)game.Place(game.Alice, "Pacifism", ZoneType.Library);
        game.Services.Zones.MoveCardsTo([new(creature, ZoneType.Battlefield), new(aura, ZoneType.Battlefield)]);
        aura.Zone.Should().Be(ZoneType.Library);
        game.Services.Zones.MoveCardTo(aura, ZoneType.Battlefield);
        aura.Enchanted.Should().BeSameAs(creature);
    }

    [Fact]
    public void CopyExceptionsUseTheDonorsEnchantAbilityAndTheEffectiveTypes()
    {
        using var game = new TestGame();
        var creature = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var land = game.Place(game.Alice, "Forest");
        var donor = new Enchantment("Unprinted enchantment", "G", subtypes: [CardSubtype.Aura]);
        donor.AddAbility(new KeywordAbility("Enchant land", donor, game.Bob));
        game.Place(game.Bob, donor);
        donor.AttachTo((Permanent)land);
        var copy = TokenFactory.CreateCopies(donor, game.Alice, except: new CopyExceptions(Name: "Renamed copy"))
            .Should().ContainSingle().Subject;
        copy.Enchanted.Should().BeSameAs(land);
        creature.Attachments.Should().BeEmpty();
        // Rule 303.4d prohibits a creature from enchanting anything.
        TokenFactory.CreateCopies(donor, game.Alice, except: new CopyExceptions(AddTypes: [CardType.Creature]))
            .Should().BeEmpty();
    }

    [Fact]
    public void DoublingAndChangingTheControllerOfAnAuraTokenPrecedeItsChoices()
    {
        using var game = new TestGame();
        var old = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var first = game.Place(game.Bob, "Runeclaw Bear");
        var second = game.Place(game.Bob, "Slippery Bogle");
        var aura = (Permanent)game.Place(game.Alice, "Cartouche of Solidarity");
        aura.AttachTo(old);
        game.Services.Replacements.Register(new LambdaReplacement<TokenCreationIntent>(
            (_, _) => true, (intent, _) => intent with { Controller = game.Bob, Count = 2 }));
        game.Script(game.Bob).QueueFromPile(second);
        game.Script(game.Bob).QueueFromPile(first);
        var moves = game.Record<CardMovedEvent>();
        var tokens = TokenFactory.CreateCopies(aura, game.Alice);
        tokens.Select(t => t.Enchanted).Should().Equal(second, first);
        tokens.Should().OnlyContain(t => t.Controller == game.Bob);
        moves.Should().HaveCount(2);
        moves[0].Simultaneous.Should().NotBeNull().And.BeSameAs(moves[1].Simultaneous);
    }

    [Fact]
    public void ReplacingARoleWithAnIllusionNeedsNoHost()
    {
        using var game = new TestGame();
        game.Services.Replacements.Register(new LambdaReplacement<TokenCreationIntent>(
            (_, _) => true, (intent, _) => intent with { Spec = new("Illusion", 3, 3, [CardSubtype.Illusion], ExtraTypes: [CardType.Artifact]) }));
        var token = TokenFactory.CreatePredefined(PredefinedToken.RoyalRole, game.Alice, attachedTo: null).Should().ContainSingle().Subject;
        token.Name.Should().Be("Illusion");
        token.Enchanted.Should().BeNull();
        token.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void AnEnteringCopyUsesTheWinningEnchantAbilityForEntryAndStateBasedActions()
    {
        using var game = new TestGame();
        var bear = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var forest = (Permanent)game.Place(game.Bob, "Forest");
        var pacifism = (Permanent)game.Enter(game.Bob, "Pacifism");
        var growth = (Permanent)game.Enter(game.Bob, "Wild Growth");
        var entering = (Permanent)game.Place(game.Alice, "Mind Stone", ZoneType.Hand);

        CopyEffects.RegisterCopy(game.Services.Effects, entering, pacifism, tracking: ObjectTracking.NextBattlefieldObject);
        CopyEffects.RegisterCopy(game.Services.Effects, entering, growth, tracking: ObjectTracking.NextBattlefieldObject);
        game.Services.Zones.MoveCardTo(entering, ZoneType.Battlefield);
        game.CheckStateBasedActions();

        entering.Zone.Should().Be(ZoneType.Battlefield);
        entering.Enchanted.Should().BeSameAs(forest);
        bear.Attachments.Should().Equal(pacifism);
    }

    [Fact]
    public void AProhibitionCanKeepExistingAurasAndPreventNewOnes()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Guardian Beast");
        var host = (Permanent)game.Place(game.Alice, "Mind Stone");
        var old = (Permanent)game.Place(game.Alice, "Ensoul Artifact");
        old.AttachTo(host);
        var rule = RuleEffects.CantBeEnchanted(source, p => p == host && !source.IsTapped, keepsExisting: true);
        game.Services.Effects.Register(rule);
        var failed = (Permanent)game.Place(game.Alice, "Relic Putrescence", ZoneType.Exile);
        game.Services.Zones.MoveCardTo(failed, ZoneType.Battlefield);
        failed.Zone.Should().Be(ZoneType.Exile);
        game.CheckStateBasedActions();
        old.Enchanted.Should().BeSameAs(host);
    }
}
