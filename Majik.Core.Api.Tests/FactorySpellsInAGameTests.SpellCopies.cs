using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4435 — CR 707.10 / 707.10c / 608.2b: a copy of a spell is its own spell.
/// Its effects act on the copy's own targets: a new target chosen for the
/// copy is acted on (and the old one is not), and a target that is illegal
/// as the copy resolves is skipped while the copy still acts on its legal
/// ones. The new-targets prompt offers the pool a cast would
/// (Lightning Bolt's "any target" is read from its description).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static List<string> DamageTo(Table t)
    {
        var hits = new List<string>();
        t.Facade.EventBus.Subscribe<DamageDealtEvent>(e =>
        {
            lock (hits) hits.Add(e.TargetCard?.Name ?? e.TargetPlayer?.Name ?? "?");
        });
        return hits;
    }

    [Fact]
    public async Task Reverberate_CopyWithANewTarget_HitsTheNewTargetOnly()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Hand = ["Reverberate"], Battlefield = ["Centaur Courser"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var bolt = t.Find(t.Alice, "Lightning Bolt", ZoneType.Hand)!;
        var bears = t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!;
        var courser = t.Find(t.Bob, "Centaur Courser", ZoneType.Battlefield)!;
        var hits = DamageTo(t);

        // Alice bolts Bob's Courser; Bob copies the Bolt and points the copy at Alice's Bears.
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Lightning Bolt", () => true) { Targets = ["Centaur Courser"] },
            new Step(false, "Reverberate", () => bolt.Zone == ZoneType.Stack) { Targets = ["Lightning Bolt", "Grizzly Bears"] });

        bears.Zone.Should().Be(ZoneType.Graveyard, "CR 707.10c: the copy acts on its new target");
        courser.Zone.Should().Be(ZoneType.Graveyard, "the original Bolt still hits the Courser");
        hits.Count(h => h == "Centaur Courser").Should().Be(1, "the copy does not act on the original's target");
        hits.Count(h => h == "Grizzly Bears").Should().Be(1);
    }

    [Fact]
    public async Task Reverberate_CopyOfATwoTargetSpell_SkipsTheIllegalTarget_AndActsOnTheOther()
    {
        var alice = new Seat { Hand = ["Arc Trail", "Reverberate"], Lands = Lands(CardSubtype.Mountain, 4) };
        var bob = new Seat { Hand = ["Snakeskin Veil"], Battlefield = ["Grizzly Bears"], Lands = [CardSubtype.Forest] };
        var t = Build(alice, bob);
        var arc = t.Find(t.Alice, "Arc Trail", ZoneType.Hand)!;
        var reverberate = t.Find(t.Alice, "Reverberate", ZoneType.Hand)!;
        var hits = DamageTo(t);

        // Arc Trail: 2 to Bob's Bears, 1 to Bob. Alice copies it, keeping the
        // targets; Bob gives the Bears hexproof before the copy is made.
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Arc Trail", () => true) { Targets = ["Grizzly Bears", "Bob"] },
            new Step(true, "Reverberate", () => arc.Zone == ZoneType.Stack) { Targets = ["Arc Trail", "none", "none"] },
            new Step(false, "Snakeskin Veil", () => reverberate.Zone == ZoneType.Stack) { Targets = ["Grizzly Bears"] });

        hits.Should().NotContain("Grizzly Bears",
            "CR 608.2b: the Bears became an illegal target; neither the copy nor the original acts on them");
        t.Bob.LifeTotal.Should().Be(18, "the copy and the original each still deal 1 damage to Bob");
    }

    [Theory]
    [InlineData("none", 18)]
    [InlineData("Grizzly Bears", 17)]
    public async Task Reverberate_ArcTrailChecksTheFinalTargetSet(string secondChoice, int life)
    {
        var alice = new Seat { Hand = ["Arc Trail", "Reverberate"], Lands = Lands(CardSubtype.Mountain, 4) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var arc = t.Find(t.Alice, "Arc Trail", ZoneType.Hand)!;
        var hits = DamageTo(t);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Arc Trail", () => true) { Targets = ["Grizzly Bears", "Bob"] },
            new Step(true, "Reverberate", () => arc.Zone == ZoneType.Stack)
                { Targets = ["Arc Trail", "Bob", secondChoice] });

        t.Bob.LifeTotal.Should().Be(life);
        hits.Should().Contain("Grizzly Bears");
    }

    // Storm's copies (CR 702.40a) are proved in Majik.Core.Tests
    // SpellCopyEffectsTests: in a real game storm counts no spells yet (#3593).
}
