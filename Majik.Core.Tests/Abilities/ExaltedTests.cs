using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #4218 / #4245 review — CR 702.83a, 506.5: exalted's "attacks alone" is
/// decided from the declaration. The shared helper every exalted source uses.
/// </summary>
public sealed class ExaltedTests
{
    private static readonly Player Alice = new("Alice");
    private static readonly Player Bob = new("Bob");

    private static Creature Bear(Player controller)
    {
        var c = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        c.SetOwner(controller);
        c.SetController(controller);
        return c;
    }

    [Fact]
    public void TheOnlyCreatureOfItsControllerDeclared_AttacksAlone()
    {
        var bear = Bear(Alice);
        Exalted.AttacksAlone(bear, Alice, new[] { bear }).Should().BeSameAs(bear);
    }

    [Fact]
    public void TwoCreaturesOfItsControllerDeclared_NeitherAttacksAlone()
    {
        var a = Bear(Alice);
        var b = Bear(Alice);
        Exalted.AttacksAlone(a, Alice, new[] { a, b }).Should().BeNull();
        Exalted.AttacksAlone(b, Alice, new[] { a, b }).Should().BeNull();
    }

    [Fact]
    public void AnotherPlayersCreature_DoesNotTriggerYourExalted()
    {
        var bobs = Bear(Bob);
        Exalted.AttacksAlone(bobs, Alice, new[] { bobs }).Should().BeNull();
    }

    [Fact]
    public void NothingDeclared_IsNotAlone()
    {
        var bear = Bear(Alice);
        Exalted.AttacksAlone(bear, Alice, Array.Empty<Creature>()).Should().BeNull();
    }

    [Fact]
    public void Build_IsAKeywordTriggerOnTheBattlefield()
    {
        var bear = Bear(Alice);
        var trigger = Exalted.Build(bear, Alice, () => new[] { bear });
        trigger.KeywordName.Should().Be("Exalted");
        trigger.Source.Should().BeSameAs(bear);
    }
}
