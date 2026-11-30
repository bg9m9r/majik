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
            new Step(true, "Phyrexian Tower", () => true) { From = ZoneType.Battlefield, ManaColor = "B" },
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
                ReferenceEquals(t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)?.Controller, t.Alice) && t.Facade.LiveStack.Count == 0)
            { Activate = true, From = ZoneType.Battlefield, Ability = 0 });

        asked.Should().Contain(a => a.StartsWith("A:") && a.Contains("Grizzly Bears") && a.Contains("Memnite"),
            "every creature Alice controls is offered, whoever owns it (CR 701.21a)");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the stolen creature goes to its owner's graveyard (CR 400.3)");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().BeNull("and is in one zone only (CR 400.1)");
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
                ReferenceEquals(t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)?.Controller, t.Alice) && t.Facade.LiveStack.Count == 0)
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
}
