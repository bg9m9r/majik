using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// The edict class, "Each opponent / Target player / Target opponent
/// sacrifices a &lt;kind&gt; of their choice" (CR 701.16), alone and as the
/// modes of a modal spell (CR 700.2), in real games through
/// <see cref="GameFacade"/> with deck-built cards and two remote seats. The
/// sacrificing player chooses (CR 701.16a): Bob's seat picks by name.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static List<string> BobsBattlefield(Table t) =>
        t.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).ToList();

    /// <summary>The choices Bob's seat was offered, by name, for each choose prompt.</summary>
    private static List<List<string>> BobsChoices(Table t)
    {
        var offered = new List<List<string>>();
        t.Observe = p =>
        {
            if (p.PlayerId == t.Bob.Id && p.ExpectedKinds.Contains(nameof(Majik.Core.Api.Commands.ChoiceCommand)) && p.Candidates is { Count: > 0 } c)
                lock (offered) offered.Add(c.Select(x => x.Name).ToList());
        };
        return offered;
    }

    [Fact]
    [Validates("Sheoldred's Edict", 1)]
    [Validates("Sheoldred's Edict", 2)]
    public async Task SheoldredsEdict_NontokenCreatureMode_BobChoosesAmongHisNontokenCreaturesOnly()
    {
        var alice = new Seat { Hand = ["Sheoldred's Edict"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat
        {
            Hand = ["Raise the Alarm"], Lands = Lands(CardSubtype.Plains, 2),
            Battlefield = ["Craw Wurm", "Grizzly Bears", "Liliana of the Veil"], Picks = ["Grizzly Bears"],
        };
        var t = Build(alice, bob);
        var offered = BobsChoices(t);
        int Soldiers() => t.Bob.Zones.Battlefield.GetCards().Count(c => c.Name.Contains("Soldier"));

        await Play(t, alice, bob, 2, 1,
            new Step(false, "Raise the Alarm", () => true),
            new Step(true, "Sheoldred's Edict", () => Soldiers() == 2) { Mode = 0 });

        offered.Should().ContainSingle("Bob chooses once (CR 701.16a)")
            .Which.Should().BeEquivalentTo(new[] { "Craw Wurm", "Grizzly Bears" },
                "only his nontoken creatures: not the Soldier tokens, not Liliana");
        BobsBattlefield(t).Should().NotContain("Grizzly Bears", "Bob chose the Bears, the second of the two")
            .And.Contain(new[] { "Craw Wurm", "Liliana of the Veil" });
        Soldiers().Should().Be(2, "a creature token is not a nontoken creature");
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
    }

    [Fact]
    [Validates("Sheoldred's Edict", 1)]
    [Validates("Sheoldred's Edict", 3)]
    public async Task SheoldredsEdict_CreatureTokenMode_SacrificesATokenAndSparesTheCard()
    {
        var alice = new Seat { Hand = ["Sheoldred's Edict"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat { Hand = ["Raise the Alarm"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Plains, 2) };
        var t = Build(alice, bob);
        int Soldiers() => t.Bob.Zones.Battlefield.GetCards().Count(c => c.Name.Contains("Soldier"));

        await Play(t, alice, bob, 2, 1,
            new Step(false, "Raise the Alarm", () => true),
            new Step(true, "Sheoldred's Edict", () => Soldiers() == 2) { Mode = 1 });

        Soldiers().Should().Be(1, "one creature token is sacrificed");
        BobsBattlefield(t).Should().Contain("Grizzly Bears", "a nontoken creature is not a creature token");
    }

    [Fact]
    [Validates("Sheoldred's Edict", 1)]
    [Validates("Sheoldred's Edict", 4)]
    public async Task SheoldredsEdict_PlaneswalkerMode_BobSacrificesThePlaneswalkerHeChooses()
    {
        var alice = new Seat { Hand = ["Sheoldred's Edict"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Liliana of the Veil", "Jace, the Mind Sculptor"], Picks = ["Jace, the Mind Sculptor"] };
        var t = Build(alice, bob);
        var offered = BobsChoices(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sheoldred's Edict", () => true) { Mode = 2 });

        offered.Should().ContainSingle().Which.Should().BeEquivalentTo(new[] { "Liliana of the Veil", "Jace, the Mind Sculptor" });
        BobsBattlefield(t).Should().NotContain("Jace, the Mind Sculptor", "Bob chose Jace, the second planeswalker")
            .And.Contain(new[] { "Liliana of the Veil", "Grizzly Bears" });
    }

    [Fact]
    [Validates("Pick Your Poison", 1)]
    [Validates("Pick Your Poison", 2)]
    public async Task PickYourPoison_ArtifactMode_BobSacrificesTheArtifactHeChooses()
    {
        var alice = new Seat { Hand = ["Pick Your Poison"], Lands = Lands(CardSubtype.Forest, 1) };
        var bob = new Seat { Battlefield = ["Mind Stone", "Ornithopter", "Ghostly Prison", "Grizzly Bears"], Picks = ["Ornithopter"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Pick Your Poison", () => true) { Mode = 0 });

        BobsBattlefield(t).Should().NotContain("Ornithopter", "Bob chose the Ornithopter")
            .And.Contain(new[] { "Mind Stone", "Ghostly Prison", "Grizzly Bears" });
    }

    [Fact]
    [Validates("Pick Your Poison", 1)]
    [Validates("Pick Your Poison", 3)]
    public async Task PickYourPoison_EnchantmentMode_BobSacrificesTheEnchantmentHeChooses()
    {
        var alice = new Seat { Hand = ["Pick Your Poison"], Lands = Lands(CardSubtype.Forest, 1) };
        var bob = new Seat { Battlefield = ["Mind Stone", "Ghostly Prison", "Blood Moon", "Grizzly Bears"], Picks = ["Blood Moon"] };
        var t = Build(alice, bob);
        var offered = BobsChoices(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Pick Your Poison", () => true) { Mode = 1 });

        offered.Should().ContainSingle().Which.Should().BeEquivalentTo(new[] { "Ghostly Prison", "Blood Moon" });
        BobsBattlefield(t).Should().NotContain("Blood Moon", "Bob chose Blood Moon, the second enchantment")
            .And.Contain(new[] { "Ghostly Prison", "Mind Stone", "Grizzly Bears" });
    }

    [Fact]
    [Validates("Pick Your Poison", 1)]
    [Validates("Pick Your Poison", 4)]
    public async Task PickYourPoison_FlyingMode_BobSacrificesTheFlyerHeChooses()
    {
        var alice = new Seat { Hand = ["Pick Your Poison"], Lands = Lands(CardSubtype.Forest, 1) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Birds of Paradise", "Ornithopter"], Picks = ["Ornithopter"] };
        var t = Build(alice, bob);
        var offered = BobsChoices(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Pick Your Poison", () => true) { Mode = 2 });

        offered.Should().ContainSingle().Which.Should().BeEquivalentTo(new[] { "Birds of Paradise", "Ornithopter" },
            "only his creatures with flying");
        BobsBattlefield(t).Should().NotContain("Ornithopter", "Bob chose the Ornithopter, the second flyer")
            .And.Contain(new[] { "Birds of Paradise", "Grizzly Bears" });
    }

    [Fact]
    [Validates("Sheoldred's Edict", 0)]
    public Task SheoldredsEdict_Characteristics_TwoManaOneBlack_AnInstant() =>
        ProveSpellCharacteristics("Sheoldred's Edict", CardSubtype.Swamp, CardSubtype.Forest, 2, instant: true, ["Grizzly Bears"]);

    [Fact]
    [Validates("Pick Your Poison", 0)]
    public Task PickYourPoison_Characteristics_OneGreen_ASorcery() =>
        ProveSpellCharacteristics("Pick Your Poison", CardSubtype.Forest, CardSubtype.Swamp, 1, instant: false, ["Mind Stone"]);

    [Fact]
    public async Task CruelEdict_TargetOpponentSacrificesTheCreatureTheyChoose()
    {
        var alice = new Seat { Hand = ["Cruel Edict"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Craw Wurm"], Picks = ["Craw Wurm"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Cruel Edict", () => true) { Targets = ["Bob"] });

        BobsBattlefield(t).Should().NotContain("Craw Wurm", "Bob chose the Wurm (CR 701.16a)").And.Contain("Grizzly Bears");
    }
}
