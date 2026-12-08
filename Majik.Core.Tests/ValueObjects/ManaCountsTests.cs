using FluentAssertions;
using Majik.Core.ValueObjects;
using Xunit;

namespace Majik.Core.Tests.ValueObjects;

/// <summary>
/// Unit tests for <see cref="ManaCounts"/>: amounts of mana by type, their
/// addition and what they pay. A number of mana with no colour is colorless
/// mana (CR 106.1b); there is no generic count.
/// </summary>
public class ManaCountsTests
{
    [Fact]
    public void None_IsNoMana()
    {
        // Act
        var pool = ManaCounts.None;

        // Assert
        pool.Colorless.Should().Be(0);
        pool.White.Should().Be(0);
        pool.Blue.Should().Be(0);
        pool.Black.Should().Be(0);
        pool.Red.Should().Be(0);
        pool.Green.Should().Be(0);
        pool.Total.Should().Be(0);
        pool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Add_ValidManaCost_AddsToPool()
    {
        // Arrange
        var pool = ManaCounts.None;
        var manaCost = ManaCost.Parse("3RR");

        // Act
        var result = pool.Add(manaCost);

        // Assert
        result.Colorless.Should().Be(3);
        result.Red.Should().Be(2);
        result.Total.Should().Be(5);
        result.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public void Add_NullManaCost_ThrowsException()
    {
        // Arrange
        var pool = ManaCounts.None;

        // Act & Assert
        pool.Invoking(p => p.Add((ManaCost)null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void AddColored_ValidAmounts_AddsColoredMana()
    {
        // Arrange
        var pool = ManaCounts.None;

        // Act
        var result = pool.AddColored(white: 1, blue: 2, red: 3);

        // Assert
        result.White.Should().Be(1);
        result.Blue.Should().Be(2);
        result.Red.Should().Be(3);
        result.Total.Should().Be(6);
    }

    [Fact]
    public void AddColored_NegativeAmount_ThrowsException()
    {
        // Arrange
        var pool = ManaCounts.None;

        // Act & Assert
        pool.Invoking(p => p.AddColored(white: -1))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CanPay_SufficientMana_ReturnsTrue()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("3RR"));
        var cost = ManaCost.Parse("1R");

        // Act
        var result = pool.CanPay(cost);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void CanPay_InsufficientColoredMana_ReturnsFalse()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("3"));
        var cost = ManaCost.Parse("R");

        // Act
        var result = pool.CanPay(cost);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void CanPay_InsufficientTotalMana_ReturnsFalse()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("R"));
        var cost = ManaCost.Parse("3");

        // Act
        var result = pool.CanPay(cost);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void CanPay_NullCost_ReturnsFalse()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("R"));

        // Act
        var result = pool.CanPay(null!);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void Pay_SufficientMana_ReturnsSuccessAndNewPool()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("3RR"));
        var cost = ManaCost.Parse("1R");

        // Act
        var (newPool, success) = pool.Pay(cost);

        // Assert
        success.Should().BeTrue();
        newPool.Red.Should().Be(1); // 2 - 1 = 1
        // Colorless mana pays the generic part first, so 2 of the 3 remain
        newPool.Colorless.Should().Be(2);
        newPool.Total.Should().Be(3);
    }

    [Fact]
    public void Pay_InsufficientMana_ReturnsFailureAndOriginalPool()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("R"));
        var cost = ManaCost.Parse("3");

        // Act
        var (newPool, success) = pool.Pay(cost);

        // Assert
        success.Should().BeFalse();
        newPool.Should().Be(pool);
    }

    [Fact]
    public void Pay_NullCost_ThrowsException()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("R"));

        // Act & Assert
        pool.Invoking(p => p.Pay(null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Pay_GenericCost_UsesColoredManaForGeneric()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("RR"));
        var cost = ManaCost.Parse("2"); // Only 2 generic needed, we have 2 red

        // Act
        var (newPool, success) = pool.Pay(cost);

        // Assert
        success.Should().BeTrue();
        newPool.Total.Should().Be(0); // All mana used
    }

    [Fact]
    public void Equals_SameValues_ReturnsTrue()
    {
        // Arrange
        var pool1 = ManaCounts.None.Add(ManaCost.Parse("3RR"));
        var pool2 = ManaCounts.None.Add(ManaCost.Parse("3RR"));

        // Act & Assert
        pool1.Equals(pool2).Should().BeTrue();
    }

    [Fact]
    public void Equals_DifferentValues_ReturnsFalse()
    {
        // Arrange
        var pool1 = ManaCounts.None.Add(ManaCost.Parse("3RR"));
        var pool2 = ManaCounts.None.Add(ManaCost.Parse("2RR"));

        // Act & Assert
        pool1.Equals(pool2).Should().BeFalse();
    }

    [Fact]
    public void GetHashCode_SameValues_ReturnsSameHashCode()
    {
        // Arrange
        var pool1 = ManaCounts.None.Add(ManaCost.Parse("3RR"));
        var pool2 = ManaCounts.None.Add(ManaCost.Parse("3RR"));

        // Act & Assert
        pool1.GetHashCode().Should().Be(pool2.GetHashCode());
    }

    [Fact]
    public void ToString_WithMana_ReturnsReadableFormat()
    {
        // Arrange
        var pool = ManaCounts.None.Add(ManaCost.Parse("3RR"));

        // Act
        var result = pool.ToString();

        // Assert
        result.Should().Contain("3");
        result.Should().Contain("R");
    }

    [Fact]
    public void ToString_NoMana_ReturnsEmpty()
    {
        // Arrange
        var pool = ManaCounts.None;

        // Act
        var result = pool.ToString();

        // Assert
        result.Should().Be("Empty");
    }
}
