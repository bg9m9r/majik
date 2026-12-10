using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Mana;

/// <summary>
/// CR 500.4 exception + CR 106.6: a unit of mana can last past the step it
/// was made in ("you don't lose this mana as steps and phases end", Karn,
/// Legacy Reforged) and carry a restriction on what it may be spent on. Both
/// are data on the <see cref="ManaUnit"/>, so
/// <see cref="Player.EmptyManaPool(ManaDuration)"/> reads one list whatever
/// each unit's duration, independent of any specific card.
/// </summary>
public class NonEmptyingRestrictedManaTests
{
    private readonly TestGame _game = new();
    private static readonly SpendRestriction ArtifactSpellsOnly =
        new("artifact spell",
            spell => spell.Card.HasType(Majik.Core.Cards.Types.CardType.Artifact));

    [Fact]
    public void AddManaToPool_Colorless_WithRestriction_MakesRestrictedColorlessUnits()
    {
        // CR 106.1b — colorless is a type of mana; its units carry the
        // restriction and the duration like any other.
        var alice = _game.Alice;

        alice.AddManaToPool(
            ManaCost.Parse("CCC"), // {C}{C}{C} — three colorless units
            restriction: ArtifactSpellsOnly,
            lasts: ManaDuration.Turn);

        alice.ManaPool.Colorless.Should().Be(3);
        alice.ManaPool.Units.Should().HaveCount(3);
        alice.ManaPool.Units.Should().OnlyContain(u =>
            u.Color == ManaColor.Colorless
            && u.Lasts == ManaDuration.Turn
            && u.Restriction == ArtifactSpellsOnly);
    }

    [Fact]
    public void EmptyManaPool_StepBoundary_RetainsManaThatLastsTheTurn()
    {
        // CR 500.4 exception — "you don't lose this mana as steps and phases
        // end." A step/phase-boundary empty keeps those units floating.
        var alice = _game.Alice;
        alice.AddManaToPool(
            ManaCost.Parse("CC"),
            restriction: ArtifactSpellsOnly,
            lasts: ManaDuration.Turn);

        alice.EmptyManaPool(ManaDuration.Step);

        alice.ManaPool.Colorless.Should().Be(2, "mana that lasts the turn survives a step boundary");
        alice.ManaPool.Units.Should().OnlyContain(u => u.Restriction == ArtifactSpellsOnly,
            "and it is still the same restricted mana");
    }

    [Fact]
    public void EmptyManaPool_StepBoundary_StillEmptiesPlainMana()
    {
        // A step/phase boundary empties ordinary mana even while longer-lasting
        // mana floats alongside it.
        var alice = _game.Alice;
        alice.AddManaToPool(
            ManaCost.Parse("C"),
            restriction: ArtifactSpellsOnly,
            lasts: ManaDuration.Turn);
        alice.AddManaToPool(ManaCost.Parse("RR")); // plain

        alice.EmptyManaPool(ManaDuration.Step);

        alice.ManaPool.Red.Should().Be(0, "plain red empties at a step boundary");
        alice.ManaPool.Colorless.Should().Be(1, "the mana that lasts the turn survives");
        alice.ManaPool.Units.Should().ContainSingle();
    }

    [Fact]
    public void EmptyManaPool_EndOfTurn_ClearsEverythingIncludingManaThatLastsTheTurn()
    {
        // CR 514.2 — "until end of turn" lapses; the end-of-turn empty
        // (default) clears the longer-lasting mana too. Written as a number,
        // the mana is colorless (CR 106.1b) and keeps its duration.
        var alice = _game.Alice;
        alice.AddManaToPool(
            ManaCost.Parse("2"),
            restriction: ArtifactSpellsOnly,
            lasts: ManaDuration.Turn);
        alice.EmptyManaPool(ManaDuration.Step);
        alice.ManaPool.Colorless.Should().Be(2, "it lasts through steps and phases");

        alice.EmptyManaPool(); // default: the turn ends

        alice.ManaPool.IsEmpty.Should().BeTrue("end of turn clears it");
    }

    [Fact]
    public void EmptyManaPool_NoLongerLastingMana_EmptiesThePool()
    {
        var alice = _game.Alice;
        alice.AddManaToPool(ManaCost.Parse("RRG"));

        alice.EmptyManaPool(ManaDuration.Step);

        alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void GenericCost_SpendsManaThatEmptiesBeforeManaThatIsKept()
    {
        var alice = _game.Alice;
        alice.AddManaToPool(ManaCost.Parse("R"), lasts: ManaDuration.Turn);
        alice.AddManaToPool(ManaCost.Parse("G"));

        alice.PayMana(ManaCost.Parse("{1}")).Should().BeTrue();

        alice.ManaPool.Red.Should().Be(1, "the kept mana stays; the {G} would have emptied");
        alice.ManaPool.Green.Should().Be(0);
    }

    [Fact]
    public void ColouredCost_StillSpendsKeptManaWhenOnlyItCanPay()
    {
        var alice = _game.Alice;
        alice.AddManaToPool(ManaCost.Parse("R"), lasts: ManaDuration.Turn);
        alice.AddManaToPool(ManaCost.Parse("G"));

        alice.PayMana(ManaCost.Parse("R")).Should().BeTrue();

        alice.ManaPool.Red.Should().Be(0);
        alice.ManaPool.Green.Should().Be(1);
        alice.ManaPool.Units.Should().ContainSingle();
    }
}
