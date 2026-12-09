using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4001 — the dispatcher builds a card whose factory has no
/// <c>Create(CardBuildContext)</c> through <c>Create(Player)</c>, which hands
/// every game service to the card's effects as null. An effect that used
/// the service captured at build did nothing in a real game (or skipped the
/// part of the ability that needed it). Effects now read the services of the
/// game they resolve in (<see cref="ResolvingGame"/>). Cards from the
/// built-in decks, each in a real game, built by the dispatcher.
/// </summary>
public sealed class DeckCardsBuiltWithoutServicesInAGameTests
{
    private static string[] Lands(string name, int n) => Enumerable.Repeat(name, n).ToArray();

    private static int Count(Player p, ZoneType zone, string name) =>
        p.Zones.GetZone(zone).GetCards().Count(c => c.Name == name);

    // Goblin Guide (Burn): "Whenever Goblin Guide attacks, defending player
    // reveals the top card of their library. If it's a land card, that player
    // puts it into their hand." Bob's library is all Wastes.
    [Fact]
    public async Task GoblinGuide_Attacks_AndTheRevealedLandGoesToTheDefendersHand()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Goblin Guide"]), new Seat());
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Goblin Guide").InstanceId);
        var handBefore = t.Bob.Zones.Hand.Count;
        await t.RunAsync(_ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(18, "Goblin Guide hits for 2");
        t.Bob.Zones.Hand.Count.Should().Be(handBefore + 1, "the revealed Wastes goes to Bob's hand");
    }

    // Mishra's Bauble (Affinity, Prowess): "{T}, Sacrifice Mishra's Bauble:
    // Look at the top card of target player's library. Draw a card at the
    // beginning of the next turn's upkeep."
    [Fact]
    public async Task MishrasBauble_DrawsACard_AtTheNextUpkeep()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mishra's Bauble"]), new Seat());
        var bauble = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mishra's Bauble");
        int handAfterActivation = -1;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return new ActivateAbilityCommand(bauble.InstanceId, bauble.Abilities.OfType<ActivatedAbility>().First().Id);
                case 1: step++; handAfterActivation = t.Alice.Zones.Hand.Count; return null;
                default: return null;
            }
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        bauble.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Hand.Count.Should().Be(handAfterActivation + 1, "Alice draws at the beginning of Bob's upkeep");
    }

    // Teferi, Hero of Dominaria (Azorius Control): "+1: Draw a card. At the
    // beginning of the next end step, untap up to two lands."
    [Fact]
    public async Task TeferiHeroOfDominaria_PlusOne_UntapsLandsAtTheEndStep()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Teferi, Hero of Dominaria"], Battlefield: ["Plains", "Island", .. Lands("Wastes", 3)]), new Seat());
        var teferi = (Permanent)t.In(t.Alice, ZoneType.Hand, "Teferi, Hero of Dominaria");
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return LiveTable.Cast(teferi);
                case 1:
                    step++;
                    var plus = teferi.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1);
                    return new ActivateLoyaltyAbilityCommand(teferi.InstanceId, plus.Id);
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        teferi.GetEffectiveLoyalty().Should().Be(5);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => !l.IsTapped)
            .Should().BeGreaterThan(0, "the end-step trigger untaps lands Teferi's cast tapped");
    }

    // Flickerwisp (Azorius Blink, Esper Blink): "When Flickerwisp enters,
    // exile another target permanent. Return that card to the battlefield
    // under its owner's control at the beginning of the next end step."
    [Fact]
    public async Task Flickerwisp_ExilesAPermanent_AndReturnsItAtTheEndStep()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Flickerwisp"], Battlefield: ["Plains", "Plains", "Wastes"]), new Seat(Battlefield: ["Grizzly Bears"]));
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var wisp = t.In(t.Alice, ZoneType.Hand, "Flickerwisp");
        int? exiledAfterEtb = null;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return LiveTable.Cast(wisp);
                case 1: step++; exiledAfterEtb = Count(t.Bob, ZoneType.Exile, "Grizzly Bears"); return null;
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        exiledAfterEtb.Should().Be(1, "the enters trigger exiles the Bears");
        Count(t.Bob, ZoneType.Exile, "Grizzly Bears").Should().Be(0, "it returns at the end step");
        Count(t.Bob, ZoneType.Battlefield, "Grizzly Bears").Should().Be(1);
    }

    // Phelia, Exuberant Shepherd (Esper Blink): "Whenever Phelia attacks,
    // exile up to one other target nonland permanent. At the beginning of the
    // next end step, return that card to the battlefield under its owner's
    // control."
    [Fact]
    public async Task Phelia_ExilesOnAttack_AndReturnsItAtTheEndStep()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Phelia, Exuberant Shepherd"]), new Seat(Battlefield: ["Grizzly Bears"]));
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Phelia, Exuberant Shepherd").InstanceId);
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        int? exiledAfterCombat = null;
        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.Facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.PostCombatMain && exiledAfterCombat is null)
                exiledAfterCombat = Count(t.Bob, ZoneType.Exile, "Grizzly Bears");
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        exiledAfterCombat.Should().Be(1, "the attack trigger exiles the Bears");
        Count(t.Bob, ZoneType.Exile, "Grizzly Bears").Should().Be(0, "it returns at the end step");
        Count(t.Bob, ZoneType.Battlefield, "Grizzly Bears").Should().Be(1);
    }

    // Ragavan, Nimble Pilferer (Boros Energy, Domain Zoo): "Whenever Ragavan
    // deals combat damage to a player, create a Treasure token and exile the
    // top card of that player's library. Until end of turn, you may cast
    // that card."
    [Fact]
    public async Task Ragavan_CombatDamage_MakesATreasure_AndExilesTheTopCard()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Ragavan, Nimble Pilferer"]), new Seat());
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Ragavan, Nimble Pilferer").InstanceId);
        await t.RunAsync(_ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(18);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(c => c.IsToken && c.Name == "Treasure").Should().Be(1);
        t.Bob.Zones.Exile.Count.Should().Be(1, "the top card of Bob's library is exiled");
    }

    // Thought-Knot Seer (Eldrazi Tron, Azorius Blink): "When Thought-Knot Seer
    // enters, target opponent reveals their hand. You choose a nonland card
    // from it and exile that card."
    [Fact]
    public async Task ThoughtKnotSeer_ExilesANonlandCardFromTheOpponentsHand()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Thought-Knot Seer"], Battlefield: Lands("Wastes", 4)), new Seat(Hand: ["Lightning Bolt"]));
        var seer = t.In(t.Alice, ZoneType.Hand, "Thought-Knot Seer");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(seer)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        Count(t.Bob, ZoneType.Exile, "Lightning Bolt").Should().Be(1);
        Count(t.Bob, ZoneType.Hand, "Lightning Bolt").Should().Be(0);
    }

    // Matter Reshaper (Eldrazi Tron): "When Matter Reshaper dies, reveal the
    // top card of your library. You may put that card onto the battlefield if
    // it's a permanent card with mana value 3 or less. Otherwise, put that
    // card into your hand." Alice's library is all Wastes.
    [Fact]
    public async Task MatterReshaper_Dies_AndPutsTheRevealedPermanentOntoTheBattlefield()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Matter Reshaper", "Mountain"]), new Seat());
        var reshaper = t.In(t.Alice, ZoneType.Battlefield, "Matter Reshaper");
        t.PreferTargets.Add(reshaper.InstanceId);
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var wastesBefore = Count(t.Alice, ZoneType.Battlefield, "Wastes");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        reshaper.Zone.Should().Be(ZoneType.Graveyard);
        Count(t.Alice, ZoneType.Battlefield, "Wastes").Should().Be(wastesBefore + 1, "the revealed Wastes is put onto the battlefield");
    }

    // Reflector Mage (Azorius Blink): "When Reflector Mage enters, return
    // target creature an opponent controls to its owner's hand. That
    // creature's owner can't cast spells with the same name as that creature
    // until your next turn."
    [Fact]
    public async Task ReflectorMage_ReturnsTheCreature_AndItsOwnerCannotRecastIt()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Reflector Mage"], Battlefield: ["Plains", "Island", "Wastes"]),
            new Seat(Battlefield: ["Grizzly Bears", "Forest", "Forest"]));
        var mage = t.In(t.Alice, ZoneType.Hand, "Reflector Mage");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(mage)), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        var inHand = t.Bob.Zones.Hand.GetCards().Where(c => c.Name == "Grizzly Bears").ToList();
        inHand.Should().ContainSingle("the Bears were returned to Bob's hand");
        t.BobHadATurn.Should().BeTrue();
        Count(t.Bob, ZoneType.Battlefield, "Grizzly Bears").Should().Be(0);
    }

    // Kappa Cannoneer (Affinity): "Whenever an artifact you control enters,
    // put a +1/+1 counter on Kappa Cannoneer and it can't be blocked this
    // turn."
    [Fact]
    public async Task KappaCannoneer_AnArtifactEnters_CounterAndCannotBeBlocked()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Ornithopter"], Battlefield: ["Kappa Cannoneer"]), new Seat(Battlefield: ["Grizzly Bears"]));
        var kappa = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Kappa Cannoneer");
        var thopter = t.In(t.Alice, ZoneType.Hand, "Ornithopter");
        t.Attack.Add(kappa.InstanceId);
        bool? unblockable = null;
        var cast = false;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(thopter); }
            if (t.Facade.CurrentPhase == Majik.Core.StateMachine.StepStateType.PostCombatMain && unblockable is null)
                unblockable = t.Facade.ContinuousEffects.RegisteredEffects.Any(e => 
                    Majik.Core.Effects.DefinedEffects.RuleOf(e) is Majik.Core.Layers.RuleChange.CantBeBlocked && e.AppliesTo(kappa));
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        kappa.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(1);
        unblockable.Should().BeTrue("it can't be blocked this turn");
        t.Bob.LifeTotal.Should().Be(15, "the 4/4 Kappa with its counter hits for 5");
    }

    // Rest in Peace (Burn sideboard): "When Rest in Peace enters, exile all
    // graveyards."
    [Fact]
    public async Task RestInPeace_Enters_AndExilesEveryGraveyard()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Rest in Peace"], Battlefield: ["Plains", "Wastes"]), new Seat(Graveyard: ["Grizzly Bears"]));
        var rip = t.In(t.Alice, ZoneType.Hand, "Rest in Peace");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(rip)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        Count(t.Bob, ZoneType.Graveyard, "Grizzly Bears").Should().Be(0);
        Count(t.Bob, ZoneType.Exile, "Grizzly Bears").Should().Be(1);
    }

    // Grist, the Hunger Tide (Yawgmoth): "+1: Create a 1/1 green Insect
    // creature token, then mill a card. If an Insect card was milled this
    // way, put a loyalty counter on Grist and repeat this process."
    [Fact]
    public async Task Grist_PlusOne_MakesAnInsect_AndMills()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Grist, the Hunger Tide"], Battlefield: ["Forest", "Swamp", "Wastes"]), new Seat());
        var grist = (Permanent)t.In(t.Alice, ZoneType.Hand, "Grist, the Hunger Tide");
        var libraryBefore = -1;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step++; return LiveTable.Cast(grist);
                case 1:
                    step++;
                    libraryBefore = t.Alice.Zones.Library.Count;
                    return new ActivateLoyaltyAbilityCommand(grist.InstanceId, grist.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1).Id);
                default: return null;
            }
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(c => c.IsToken && c.Name == "Insect").Should().Be(1);
        t.Alice.Zones.Library.Count.Should().Be(libraryBefore - 1, "then mill a card");
    }

    // Boromir, Warden of the Tower (Boros Energy): "Sacrifice Boromir:
    // Creatures you control gain indestructible until end of turn. The Ring
    // tempts you." Alice then bolts her own Grizzly Bears: it survives.
    [Fact]
    public async Task Boromir_Sacrificed_GivesYourCreaturesIndestructible()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Boromir, Warden of the Tower", "Grizzly Bears", "Mountain"]), new Seat());
        var boromir = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Boromir, Warden of the Tower");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(bears.InstanceId);
        var sacrifice = boromir.Abilities.OfType<ActivatedAbility>().Single(a => a.Costs.OfType<Majik.Core.Costs.SacrificeSelfCost>().Any());
        await t.RunAsync(t.InMain(
            () => new ActivateAbilityCommand(boromir.InstanceId, sacrifice.Id),
            () => LiveTable.Cast(bolt)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        boromir.Zone.Should().Be(ZoneType.Graveyard);
        bolt.Zone.Should().Be(ZoneType.Graveyard, "the Bolt resolved");
        bears.Zone.Should().Be(ZoneType.Battlefield, "indestructible: 3 damage does not destroy it (CR 702.12b)");
    }
}
