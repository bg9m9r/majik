using FluentAssertions;
using Majik.Core.ValueObjects;
using Xunit;

namespace Majik.Core.Tests.ValueObjects;

/// <summary>
/// Pay-down of the <c>colorless-pip-cost-and-mana</c> deferral: a true {C}
/// colorless-mana pip (CR 107.4c) distinct from a generic {N} pip.
///
/// CR 107.4c — "{C}" in a cost means one colorless mana. CR 106.1b — colorless
/// is a real mana <em>type</em> (not a color), produced by sources like Eye of
/// Ugin / Wastes / Karn's Bastion. A {C} pip can be paid ONLY by colorless mana
/// (CR 601.2g / 118.5) — generic mana, colored mana, or "any color" mana does
/// NOT satisfy it. Conversely colorless mana is perfectly good for paying a
/// generic {N} requirement (CR 106.1c).
/// </summary>
public class ColorlessPipManaTests
{
    // --- Parsing: {C} is its own pip column, separate from generic {N} -------

    [Fact]
    public void Parse_ColorlessPip_TaggedColorlessWithinGeneric()
    {
        var cost = ManaCost.Parse("{1}{C}");

        // Colorless is a tagged subset of Generic: {1}{C} => 2 generic units,
        // one of which is colorless-typed (CR 107.4c / 106.1b).
        cost.Generic.Should().Be(2, "{1}{C} = two generic-value units");
        cost.Colorless.Should().Be(1, "{C} marks one of them colorless (CR 107.4c)");
        cost.TotalValue.Should().Be(2, "colorless is not added on top of generic");
    }

    [Fact]
    public void Parse_MultipleColorlessPips_Accumulate()
    {
        var cost = ManaCost.Parse("{C}{C}");

        cost.Colorless.Should().Be(2);
        cost.Generic.Should().Be(2, "both {C} pips count toward generic value");
        cost.TotalValue.Should().Be(2);
    }

    [Fact]
    public void ToString_RoundTripsColorlessPip()
    {
        ManaCost.Parse("{1}{C}").ToString().Should().Be("1C");
    }

    [Fact]
    public void Equality_DistinguishesColorlessFromGeneric()
    {
        // {1}{C} (one generic + one colorless) is NOT the same cost as {2}
        // (two generic) — they demand different mana.
        ManaCost.Parse("{1}{C}").Should().NotBe(ManaCost.Parse("2"));
        ManaCost.Parse("{C}").Should().Be(ManaCost.Parse("{C}"));
    }

    // --- Mana: colorless is a type; there is no generic mana (CR 106.1b) -----

    [Fact]
    public void ManaWrittenAsANumber_IsColorlessMana()
    {
        // Step 7.1 (#4598): an amount of mana has six counts, one per type. A
        // producer that writes "{1}" makes one colorless mana, as "{C}" does.
        var mana = ManaCounts.None.Add(ManaCost.Parse("{1}{C}"));

        mana.Colorless.Should().Be(2, "mana with no colour is colorless mana (CR 106.1b)");
        mana.Total.Should().Be(2);
    }

    // --- Payment: the {C} pip demands colorless mana (CR 107.4c) -------------

    [Fact]
    public void ManaWrittenAsANumber_PaysAColorlessPip()
    {
        // Step 7.1 (#4598), a named fix: the pool used to keep "generic mana"
        // that could not pay {C}. Mana has no such type (CR 106.1b): two mana
        // of no colour are two colorless mana, and they pay {1}{C} (CR 107.4c).
        var mana = ManaCounts.None.Add(ManaCost.Parse("2"));

        mana.CanPay(ManaCost.Parse("{1}{C}")).Should().BeTrue(
            "mana with no colour is colorless mana, which pays a {C} pip (CR 106.1b, 107.4c)");
    }

    [Fact]
    public void ColoredManaCannotPayColorlessPip()
    {
        var pool = ManaCounts.None.AddColored(red: 1, blue: 1);

        pool.CanPay(ManaCost.Parse("{C}")).Should().BeFalse(
            "colored mana cannot satisfy a {C} colorless pip (CR 107.4c)");
    }

    [Fact]
    public void ColorlessManaPaysColorlessPip()
    {
        var pool = ManaCounts.None.Add(ManaCost.Parse("{1}{C}"));

        pool.CanPay(ManaCost.Parse("{1}{C}")).Should().BeTrue();
        var (after, ok) = pool.Pay(ManaCost.Parse("{1}{C}"));
        ok.Should().BeTrue();
        after.Total.Should().Be(0);
    }

    [Fact]
    public void ColorlessManaCanPayGenericRequirement()
    {
        // CR 106.1c — colorless mana is fine for generic costs.
        var pool = ManaCounts.None.Add(ManaCost.Parse("{C}{C}"));

        pool.CanPay(ManaCost.Parse("2")).Should().BeTrue(
            "colorless mana satisfies a generic {N} pip");
        var (after, ok) = pool.Pay(ManaCost.Parse("2"));
        ok.Should().BeTrue();
        after.Total.Should().Be(0);
    }

    [Fact]
    public void ColorlessPaysItsOwnPipFirst_LeftoverPaysGeneric()
    {
        // {C}{C} floating; cost {1}{C}. One colorless pays the {C} pip; the
        // remaining colorless covers the {1} generic. Nothing left over.
        var pool = ManaCounts.None.Add(ManaCost.Parse("{C}{C}"));

        var (after, ok) = pool.Pay(ManaCost.Parse("{1}{C}"));
        ok.Should().BeTrue();
        after.Total.Should().Be(0);
    }

    [Fact]
    public void ColorlessPipNotPayable_WhenOnlyOneColorlessAndItIsNeededForGeneric()
    {
        // One colorless + one red. Cost {1}{C}: the {C} pip needs the lone
        // colorless, leaving the {1} to the red — payable.
        var pool = ManaCounts.None.AddColored(red: 1).Add(ManaCost.Parse("{C}"));

        pool.CanPay(ManaCost.Parse("{1}{C}")).Should().BeTrue();

        // But {C}{C} (two colorless pips) is NOT payable with only one colorless.
        pool.CanPay(ManaCost.Parse("{C}{C}")).Should().BeFalse(
            "two {C} pips need two colorless mana; red can't substitute");
    }
}
