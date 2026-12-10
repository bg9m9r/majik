using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3873 / #3926 — CR 701.21a, in real games with the cards cast: "sacrifice a
/// [kind]", as a cost or an effect, asks the player which permanent, offers
/// every permanent of the kind they control whoever owns it, and sacrifices the
/// one chosen (to its owner's graveyard, CR 400.3). Costs ask with Cancel
/// (CR 601.2h, 602.2b, 605.3a, 732.1).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>Each sacrifice prompt Alice or Bob is shown: "A:" or "B:", then
    /// the candidates' names.</summary>
    private static List<string> SacrificePrompts(Table t)
    {
        var seen = new List<string>();
        t.Observe = p =>
        {
            if (p.ChoiceView is null || p.Candidates is not { Count: > 0 } cards) return;
            var who = p.PlayerId == t.Alice.Id ? "A" : "B";
            var names = cards.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal);
            lock (seen) seen.Add($"{who}:{string.Join(",", names)} ({p.Label})");
        };
        return seen;
    }

    // ---- Costs ----

    // Phyrexian Tower: "{T}, Sacrifice a creature: Add {B}{B}." Its mana pays
    // for Duress.
    [Fact]
    public async Task PhyrexianTower_AsksWhichCreature_AndSacrificesTheChosenOne_ToPayForASpell()
    {
        var alice = new Seat
        {
            Hand = ["Duress"], Battlefield = ["Phyrexian Tower", "Memnite", "Grizzly Bears"], Picks = ["Grizzly Bears", "Lightning Bolt"],
        };
        var bob = new Seat { Hand = ["Lightning Bolt"] };
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Phyrexian Tower", () => InMain(t)) { From = ZoneType.Battlefield, ManaColor = "B" },
            new Step(true, "Duress", () => t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard) is not null) { Targets = ["Bob"] });

        asked.Should().Contain(a => a.StartsWith("A:Grizzly Bears,Memnite ("), "Alice is asked which creature, both offered: " + string.Join(" | ", asked));
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the chosen creature is sacrificed");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull("the other stays");
        t.Find(t.Alice, "Duress", ZoneType.Graveyard).Should().NotBeNull("the Tower's {B}{B} paid for Duress");
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull();
    }

    [Fact]
    public async Task PhyrexianTower_CancelAtTheSacrificePrompt_NothingIsPaid()
    {
        var alice = new Seat { Battlefield = ["Phyrexian Tower", "Memnite", "Grizzly Bears"], DeclineChoices = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Phyrexian Tower", () => true) { From = ZoneType.Battlefield, ManaColor = "B" });

        asked.Should().Contain(a => a.StartsWith("A:Grizzly Bears,Memnite ("), string.Join(" | ", asked));
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("Cancel sacrifices nothing (CR 732.1)");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
        ((Permanent)t.Find(t.Alice, "Phyrexian Tower", ZoneType.Battlefield)!).IsTapped.Should().BeFalse("and taps nothing");
    }

    // Viscera Seer: "Sacrifice a creature: Scry 1." Alice controls Bob's Grizzly
    // Bears through Sower of Temptation; it is offered, and goes to Bob's
    // graveyard (#3926).
    [Fact]
    public async Task VisceraSeer_OffersACreatureAliceControlsButDoesNotOwn_AndItGoesToItsOwnersGraveyard()
    {
        var alice = new Seat
        {
            Hand = ["Sower of Temptation"], Battlefield = ["Viscera Seer", "Memnite"],
            Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island, CardSubtype.Island], Picks = ["Grizzly Bears"],
        };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sower of Temptation", () => true) { Targets = ["Grizzly Bears"] },
            new Step(true, "Viscera Seer", () =>
                t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield) != null && t.Facade.LiveStack.Count == 0)
            { Activate = true, From = ZoneType.Battlefield, Ability = 0 });

        asked.Should().Contain(a => a.StartsWith("A:") && a.Contains("Grizzly Bears") && a.Contains("Memnite"),
            "every creature Alice controls is offered, whoever owns it (CR 701.21a)");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the stolen creature goes to its owner's graveyard (CR 400.3)");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().BeNull("and is in one zone only (CR 400.1)");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().BeNull();
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
    }

    // Yawgmoth, Thran Physician: "Pay 1 life, Sacrifice another creature: Put
    // a -1/-1 counter on up to one target creature and draw a card." Yawgmoth
    // itself is never offered.
    [Fact]
    public async Task Yawgmoth_SacrificeAnotherCreature_NeverOffersItself_AndSacrificesTheChosenOne()
    {
        var alice = new Seat
        {
            Battlefield = ["Yawgmoth, Thran Physician", "Memnite", "Grizzly Bears"], Picks = ["Grizzly Bears"],
        };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Yawgmoth, Thran Physician", () => true)
            { Activate = true, From = ZoneType.Battlefield, Ability = 0, Targets = ["Llanowar Elves"] });

        asked.Should().Contain(a => a.StartsWith("A:Grizzly Bears,Memnite ("),
            "the other creatures are offered and Yawgmoth is not ('another'): " + string.Join(" | ", asked));
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the chosen creature paid the cost");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Alice, "Yawgmoth, Thran Physician", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("the -1/-1 counter killed it");
        t.Alice.LifeTotal.Should().Be(19);
    }

    // Kuldotha Rebirth: "As an additional cost to cast this spell, sacrifice an
    // artifact. Create three 1/1 red Goblin creature tokens." A spell's
    // additional sacrifice cost asks which permanent (CR 601.2b, 601.2h).
    [Fact]
    public async Task KuldothaRebirth_AdditionalCost_AsksWhichArtifact_AndSacrificesTheChosenOne()
    {
        var alice = new Seat
        {
            Hand = ["Kuldotha Rebirth"], Battlefield = ["Memnite", "Ornithopter"],
            Lands = [CardSubtype.Mountain], Picks = ["Ornithopter"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Kuldotha Rebirth", () => true));

        asked.Should().Contain(a => a.StartsWith("A:Memnite,Ornithopter ("), "both artifacts are offered: " + string.Join(" | ", asked));
        t.Find(t.Alice, "Ornithopter", ZoneType.Graveyard).Should().NotBeNull("the chosen artifact paid the cost");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull("the other stays");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Goblin").Should().Be(3);
    }

    // Knight of the Reliquary: "{T}, Sacrifice a Forest or Plains: Search your
    // library for a land card, put it onto the battlefield, then shuffle." The
    // sacrifice was paid on resolution with the first Forest; it is a cost now,
    // asked as the ability is activated (CR 602.2b).
    [Fact]
    public async Task KnightOfTheReliquary_AsksForAForestOrPlains_AsTheAbilityIsActivated()
    {
        var alice = new Seat
        {
            Battlefield = ["Knight of the Reliquary"],
            Lands = [CardSubtype.Forest, CardSubtype.Plains, CardSubtype.Island], Picks = ["Plains"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Knight of the Reliquary", () => t.Facade.LiveStack.Count == 0)
            { Activate = true, From = ZoneType.Battlefield, Ability = 0 });

        asked.Should().Contain(a => a.StartsWith("A:Forest,Plains ("), "Forest and Plains are offered, the Island is not: " + string.Join(" | ", asked));
        t.Find(t.Alice, "Plains", ZoneType.Graveyard).Should().NotBeNull("the chosen land paid the cost");
        t.Find(t.Alice, "Forest", ZoneType.Battlefield).Should().NotBeNull();
    }

    // ---- Effects ----

    // Liliana of the Veil's −2: "Target player sacrifices a creature." Bob
    // chooses.
    [Fact]
    public async Task LilianaOfTheVeil_MinusTwo_TheTargetPlayerChooses_AndSacrificesTheChosenOne()
    {
        var alice = new Seat { Hand = ["Liliana of the Veil"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Memnite", "Grizzly Bears"], Picks = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Liliana of the Veil", () => true),
            new Step(true, "Liliana of the Veil", () => true)
            { Activate = true, Loyalty = true, Ability = 1, From = ZoneType.Battlefield, Targets = ["Bob"] });

        asked.Should().Contain(a => a.StartsWith("B:Grizzly Bears,Memnite ("), "Bob, the sacrificing player, is asked: " + string.Join(" | ", asked));
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the creature Bob chose");
        t.Find(t.Bob, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
    }

    // Diabolic Edict: "Target player sacrifices a creature." Alice controls
    // Bob's Grizzly Bears; it is offered to her and goes to Bob's graveyard.
    [Fact]
    public async Task DiabolicEdict_OffersACreatureTheVictimControlsButDoesNotOwn()
    {
        var alice = new Seat
        {
            Hand = ["Sower of Temptation"], Battlefield = ["Memnite"],
            Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island, CardSubtype.Island], Picks = ["Grizzly Bears"],
        };
        var bob = new Seat { Hand = ["Diabolic Edict"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sower of Temptation", () => true) { Targets = ["Grizzly Bears"] },
            new Step(false, "Diabolic Edict", () =>
                t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield) != null && t.Facade.LiveStack.Count == 0)
            { Targets = ["Alice"] });

        asked.Should().Contain(a => a.StartsWith("A:") && a.Contains("Grizzly Bears") && a.Contains("Memnite"),
            "every creature Alice controls is offered, whoever owns it (CR 701.21a)");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("to its owner's graveyard (CR 400.3)");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
    }

    // Plaguecrafter: "When Plaguecrafter enters, each player sacrifices a
    // creature or planeswalker. Each player who can't discards a card."
    [Fact]
    public async Task Plaguecrafter_EachPlayerChoosesTheirOwnSacrifice()
    {
        var alice = new Seat
        {
            Hand = ["Plaguecrafter"], Battlefield = ["Memnite"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp],
            Picks = ["Memnite"],
        };
        var bob = new Seat { Battlefield = ["Memnite", "Grizzly Bears"], Picks = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Plaguecrafter", () => true));

        asked.Should().Contain(a => a.StartsWith("B:Grizzly Bears,Memnite ("), "Bob chooses his own: " + string.Join(" | ", asked));
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull("Alice chose Memnite over Plaguecrafter");
        t.Find(t.Alice, "Plaguecrafter", ZoneType.Battlefield).Should().NotBeNull();
    }

    // ---- #4041 review follow-ups ----

    // A cost's sacrifice prompt is mandatory and offers Cancel on the wire
    // (CancelCastCommand, CR 732.1), and names the kind it asks for.
    [Fact]
    public async Task ACostsSacrificePrompt_OffersCancel_AndNamesTheKind()
    {
        var alice = new Seat { Battlefield = ["Viscera Seer", "Memnite", "Grizzly Bears"], Picks = ["Memnite"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var prompts = new List<PromptDto>();
        t.Observe = p => { if (p.PlayerId == t.Alice.Id && p.ChoiceView is not null && p.Candidates is { Count: > 0 }) lock (prompts) prompts.Add(p); };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Viscera Seer", () => true) { Activate = true, From = ZoneType.Battlefield, Ability = 0 });

        var asked = prompts.Should().ContainSingle(p => p.Candidates!.Any(c => c.Name == "Memnite")).Subject;
        asked.ExpectedKinds.Should().Contain(nameof(Majik.Core.Api.Commands.CancelCastCommand), "Cancel is advertised");
        asked.ChoiceView!.Min.Should().Be(1, "the choice itself is mandatory: Cancel backs out instead");
        asked.Label.Should().StartWith("Choose a creature", "the prompt names the kind, not \"a permanent\"");
        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull();
    }

    // Witherbloom Charm, mode 0: "You may sacrifice a permanent. If you do,
    // draw two cards." The caster chooses which; the draw follows (CR 608.2c).
    [Fact]
    public async Task WitherbloomCharm_SacrificeMode_AsksWhichPermanent_ThenDrawsTwo()
    {
        var alice = new Seat
        {
            Hand = ["Witherbloom Charm"], Battlefield = ["Memnite", "Grizzly Bears"],
            Lands = [CardSubtype.Swamp, CardSubtype.Forest], Picks = ["Grizzly Bears"], LibraryTop = ["Lightning Bolt", "Ornithopter"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var asked = SacrificePrompts(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Witherbloom Charm", () => true) { Mode = 0 });

        asked.Should().Contain(a => a.StartsWith("A:") && a.Contains("Grizzly Bears") && a.Contains("Memnite") && a.Contains("Choose a permanent to sacrifice"),
            string.Join(" | ", asked));
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the chosen permanent is sacrificed");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull("and two cards are drawn");
        t.Find(t.Alice, "Ornithopter", ZoneType.Hand).Should().NotBeNull();
    }

    [Fact]
    public async Task WitherbloomCharm_SacrificeMode_Declined_DrawsNothing()
    {
        var alice = new Seat
        {
            Hand = ["Witherbloom Charm"], Battlefield = ["Memnite"], Lands = [CardSubtype.Swamp, CardSubtype.Forest],
            DeclineChoices = true, LibraryTop = ["Lightning Bolt"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Witherbloom Charm", () => true) { Mode = 0 });

        t.Find(t.Alice, "Witherbloom Charm", ZoneType.Graveyard).Should().NotBeNull("the charm resolved");
        t.Find(t.Alice, "Memnite", ZoneType.Battlefield).Should().NotBeNull("nothing was sacrificed");
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Hand).Should().BeNull("so nothing is drawn (CR 608.2c)");
    }

    // Mode 2: "Destroy target nonland permanent with mana value 2 or less."
    // The cast offers the opponent's permanents (CR 115.1).
    [Fact]
    public async Task WitherbloomCharm_DestroyMode_OffersAndDestroysTheOpponentsPermanent()
    {
        var alice = new Seat { Hand = ["Witherbloom Charm"], Lands = [CardSubtype.Swamp, CardSubtype.Forest] };
        var bob = new Seat { Battlefield = ["Memnite"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Witherbloom Charm", () => true) { Mode = 2, Targets = ["Memnite"] });

        t.Find(t.Bob, "Memnite", ZoneType.Graveyard).Should().NotBeNull("the destroy mode destroyed the opponent's Memnite");
    }

    // Claws of Gix: "{1}, Sacrifice a permanent: You gain 1 life." Mayhem Devil:
    // "Whenever a player sacrifices a permanent, this deals 1 damage to any
    // target." A sacrifice paid as a cost is a sacrifice (CR 701.21a).
    [Fact]
    public async Task ClawsOfGix_ASacrificePaidAsACost_TriggersMayhemDevil()
    {
        var alice = new Seat
        {
            Battlefield = ["Claws of Gix", "Memnite", "Mayhem Devil"], Lands = [CardSubtype.Plains], Picks = ["Memnite"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var sacrificed = new List<string>();
        t.Facade.EventBus.Subscribe<Majik.Core.Events.PermanentSacrificedEvent>(e => { lock (sacrificed) sacrificed.Add(e.SacrificedCard.Name); });

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Claws of Gix", () => true) { Activate = true, From = ZoneType.Battlefield, Ability = 0 });

        t.Find(t.Alice, "Memnite", ZoneType.Graveyard).Should().NotBeNull();
        sacrificed.Should().Equal(new[] { "Memnite" }, "the cost's sacrifice is published once");
        t.Bob.LifeTotal.Should().Be(19, "Mayhem Devil dealt 1 damage to Bob");
        t.Alice.LifeTotal.Should().Be(21, "Claws of Gix gained 1 life");
    }
}
