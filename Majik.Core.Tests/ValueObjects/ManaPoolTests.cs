using FluentAssertions;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;
using Xunit;

namespace Majik.Core.Tests.ValueObjects;

/// <summary>
/// Unit tests for <see cref="ManaPool"/>: a list of units of mana, from which
/// every count is read (CR 106.1, 106.4).
/// </summary>
public class ManaPoolTests
{
    private static readonly ObjectRef Forest = new(Guid.NewGuid(), 1);
    private static readonly ObjectRef Mountain = new(Guid.NewGuid(), 1);

    private static ManaUnit Unit(ManaColor color, ObjectRef source = default, SpendRestriction? restriction = null,
        ManaDuration lasts = ManaDuration.Step) => new(color, source, restriction, null, lasts);

    [Fact]
    public void Empty_HoldsNoUnits()
    {
        var pool = ManaPool.Empty;

        pool.Units.Should().BeEmpty();
        pool.Total.Should().Be(0);
        pool.IsEmpty.Should().BeTrue();
        pool.Counts.Should().Be(ManaCounts.None);
        pool.ToString().Should().Be("Empty");
    }

    [Fact]
    public void Add_KeepsEachUnit_AndCountsAreReadFromThem()
    {
        var pool = ManaPool.Empty.Add(ManaUnit.Of(ManaCost.Parse("3RR"), Mountain, ManaDuration.Step));

        pool.Units.Should().HaveCount(5);
        pool.Units.Should().OnlyContain(u => u.Source == Mountain && u.Lasts == ManaDuration.Step);
        pool.Colorless.Should().Be(3, "a number of mana with no colour is colorless mana (CR 106.1b)");
        pool.Red.Should().Be(2);
        pool.Total.Should().Be(5);
        pool.Counts.Should().Be(new ManaCounts(0, 0, 0, 2, 0, 3));
        pool.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public void AUnit_IsNeverGeneric()
    {
        // CR 106.1b — generic is a kind of cost; mana has one of six types.
        var make = () => Unit(ManaColor.Generic);

        make.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Add_Nothing_IsTheSamePool()
    {
        var pool = ManaPool.Empty.Add([Unit(ManaColor.Green)]);

        pool.Add([]).Should().Be(pool);
    }

    [Fact]
    public void APoolNeverSetUp_IsTheEmptyPool()
    {
        // The pool is a value: one that was never assigned holds no mana.
        ManaPool pool = default;

        pool.IsEmpty.Should().BeTrue();
        pool.Units.Should().BeEmpty();
        pool.Should().Be(ManaPool.Empty);
        pool.Add([Unit(ManaColor.Green)]).Total.Should().Be(1);
    }

    [Fact]
    public void Remove_TakesOneEqualUnitForEachNamed_AndSkipsWhatIsNotThere()
    {
        var pool = ManaPool.Empty.Add([Unit(ManaColor.Green, Forest), Unit(ManaColor.Green, Forest), Unit(ManaColor.Red, Mountain)]);

        var left = pool.Remove([Unit(ManaColor.Green, Forest), Unit(ManaColor.Blue)]);

        left.Units.Should().Equal(Unit(ManaColor.Green, Forest), Unit(ManaColor.Red, Mountain));
    }

    [Fact]
    public void Remove_TellsUnitsApartByEveryField()
    {
        // The same colour from two sources: each is its own unit (CR 106.3).
        var pool = ManaPool.Empty.Add([Unit(ManaColor.Green, Forest), Unit(ManaColor.Green, Mountain)]);

        pool.Remove([Unit(ManaColor.Green, Mountain)]).Units.Should().Equal(Unit(ManaColor.Green, Forest));
    }

    [Fact]
    public void Where_KeepsTheUnitsAccepted()
    {
        // CR 500.4 — emptying keeps the units that last longer.
        var pool = ManaPool.Empty.Add(
            [Unit(ManaColor.Red), Unit(ManaColor.Red, lasts: ManaDuration.Turn), Unit(ManaColor.Green, lasts: ManaDuration.Combat)]);

        var kept = pool.Where(u => u.Lasts > ManaDuration.Step);

        kept.Units.Should().Equal(Unit(ManaColor.Red, lasts: ManaDuration.Turn), Unit(ManaColor.Green, lasts: ManaDuration.Combat));
        pool.Where(_ => false).Should().Be(ManaPool.Empty);
    }

    [Fact]
    public void CountsFor_LeavesOutTheUnitsTheSpendMayNotUse()
    {
        // CR 106.6 — mana restricted to a spell is not counted for a cost that is none.
        var spellOnly = new SpendRestriction("any spell", _ => true);
        var pool = ManaPool.Empty.Add([Unit(ManaColor.Red, restriction: spellOnly), Unit(ManaColor.Red), Unit(ManaColor.Colorless)]);

        pool.Counts.Should().Be(new ManaCounts(0, 0, 0, 2, 0, 1));
        pool.CountsFor(ManaSpendContext.None).Should().Be(new ManaCounts(0, 0, 0, 1, 0, 1));
    }

    [Fact]
    public void CanPay_CountsEveryUnit()
    {
        var pool = ManaPool.Empty.Add(ManaUnit.Of(ManaCost.Parse("3RR"), default, ManaDuration.Step));

        pool.CanPay(ManaCost.Parse("1R")).Should().BeTrue();
        pool.CanPay(ManaCost.Parse("G")).Should().BeFalse();
        pool.CanPay(null).Should().BeFalse();
    }

    [Fact]
    public void Equals_TheSameUnits()
    {
        var pool1 = ManaPool.Empty.Add(ManaUnit.Of(ManaCost.Parse("3RR"), Mountain, ManaDuration.Step));
        var pool2 = ManaPool.Empty.Add(ManaUnit.Of(ManaCost.Parse("3RR"), Mountain, ManaDuration.Step));
        var other = ManaPool.Empty.Add(ManaUnit.Of(ManaCost.Parse("2RR"), Mountain, ManaDuration.Step));
        var otherSource = ManaPool.Empty.Add(ManaUnit.Of(ManaCost.Parse("3RR"), Forest, ManaDuration.Step));

        pool1.Equals(pool2).Should().BeTrue();
        pool1.GetHashCode().Should().Be(pool2.GetHashCode());
        pool1.Equals(other).Should().BeFalse();
        pool1.Equals(otherSource).Should().BeFalse("the units differ in their source");
    }

    [Fact]
    public void ToString_WithMana_ReturnsReadableFormat()
    {
        var pool = ManaPool.Empty.Add(ManaUnit.Of(ManaCost.Parse("3RR"), default, ManaDuration.Step));

        pool.ToString().Should().Be("3C2R");
    }
}
