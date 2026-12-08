using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Mana;

/// <summary>
/// Step 7.1 (#4598) — a player's pool is its units (CR 106.1, 106.4): every
/// mana added is one <see cref="ManaUnit"/> carrying its source, and the pool
/// is changed only by adding, spending, taking back (CR 732.1) and emptying
/// (CR 500.4). Replaces the tests of the provenance ledger, which recorded a
/// unit only for some mana.
/// </summary>
public class PlayerManaUnitsTests
{
    private readonly TestGame _game = new();

    private static (Land Land, ManaAbility Ability) Source(Player owner, string mana)
    {
        var land = new Land("Source");
        land.SetOwner(owner);
        land.SetController(owner);
        return (land, new ManaAbility(land, owner, ManaCost.Parse(mana)));
    }

    [Fact]
    public void AddManaToPool_AddsOneUnitPerMana_EachWithItsSource()
    {
        var alice = _game.Alice;
        var (land, _) = Source(alice, "RR");

        var added = alice.AddManaToPool(ManaCost.Parse("RR"), land.Ref, ManaDuration.Step);

        added.Should().HaveCount(2);
        alice.ManaPool.Units.Should().Equal(added);
        alice.ManaPool.Units.Should().OnlyContain(u =>
            u.Color == ManaColor.Red && u.Source == land.Ref && u.Lasts == ManaDuration.Step
            && u.Restriction == null && u.Rider == null);
    }

    [Fact]
    public void AddManaToPool_ManaWrittenAsANumber_IsColorlessUnitsWithTheirSource()
    {
        // The ledger kept no record of mana without a colour. It is mana like
        // any other (CR 106.1b): two colorless units from this source.
        var alice = _game.Alice;
        var (land, _) = Source(alice, "2");

        alice.AddManaToPool(ManaCost.Parse("2"), land.Ref, ManaDuration.Step);

        alice.ManaPool.Units.Should().HaveCount(2);
        alice.ManaPool.Units.Should().OnlyContain(u => u.Color == ManaColor.Colorless && u.Source == land.Ref);
    }

    [Fact]
    public void AManaAbility_AddsUnitsFromItsSourceObject()
    {
        // CR 106.3 — mana is produced by a mana ability; its source is the ability's.
        var alice = _game.Alice;
        var (land, ability) = Source(alice, "RR");
        _game.Place(alice, land, Majik.Core.Zones.ZoneType.Battlefield);

        new ManaAbilityActivator().ActivateManaAbility(ability, alice);

        alice.ManaPool.Units.Should().HaveCount(2);
        alice.ManaPool.Units.Should().OnlyContain(u => u.Color == ManaColor.Red && u.Source == land.Ref);
    }

    [Fact]
    public void EmptyManaPool_RemovesTheUnits()
    {
        var alice = _game.Alice;
        var (land, _) = Source(alice, "R");
        alice.AddManaToPool(ManaCost.Parse("R"), land.Ref, ManaDuration.Step);
        alice.ManaPool.Units.Should().HaveCount(1);

        alice.EmptyManaPool();

        alice.ManaPool.Units.Should().BeEmpty();
    }

    [Fact]
    public void TakeBackMana_RemovesTheUnitsNamed_AndFiresNoRider()
    {
        // CR 732.1 — a reversed mana ability takes its mana back; it was not spent.
        var alice = _game.Alice;
        var (land, _) = Source(alice, "RRR");
        var fired = 0;
        var rider = new ManaRider("counts", _ => fired++);
        var added = alice.AddManaToPool(ManaCost.Parse("RRR"), land.Ref, ManaDuration.Step, rider: rider);

        alice.TakeBackMana(added.Take(2));

        alice.ManaPool.Units.Should().HaveCount(1);
        fired.Should().Be(0);
    }

    [Fact]
    public void TakeBackMana_SkipsUnitsThatAreNoLongerThere_AndLeavesOtherSourcesMana()
    {
        var alice = _game.Alice;
        var (land, _) = Source(alice, "R");
        var (other, _) = Source(alice, "R");
        var added = alice.AddManaToPool(ManaCost.Parse("R"), land.Ref, ManaDuration.Step);
        alice.AddManaToPool(ManaCost.Parse("R"), other.Ref, ManaDuration.Step);

        alice.TakeBackMana(added.Concat(added).Concat(added));

        alice.ManaPool.Units.Should().ContainSingle().Which.Source.Should().Be(other.Ref);
    }

    [Fact]
    public void Paying_RemovesExactlyTheUnitsSpent_AndFiresTheirRiders()
    {
        var alice = _game.Alice;
        var fired = 0;
        var rider = new ManaRider("counts", _ => fired++);
        alice.AddManaToPool(ManaCost.Parse("R"), default, ManaDuration.Step, rider: rider);
        alice.AddManaToPool(ManaCost.Parse("G"), default, ManaDuration.Step);

        alice.PayManaUnderSpendContext(ManaCost.Parse("G"), ManaSpendContext.None).Should().BeTrue();

        fired.Should().Be(0, "the unit with the rider was not spent");
        alice.ManaPool.Units.Should().ContainSingle().Which.Color.Should().Be(ManaColor.Red);

        alice.PayManaUnderSpendContext(ManaCost.Parse("1"), ManaSpendContext.None).Should().BeTrue();

        fired.Should().Be(1, "a rider happens when its unit is spent (CR 106.6)");
        alice.ManaPool.IsEmpty.Should().BeTrue();
    }
}
