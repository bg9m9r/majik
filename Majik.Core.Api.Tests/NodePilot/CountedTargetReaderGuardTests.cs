using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Definitions;
using Majik.Core.Targeting;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

[Trait("Category", "Guard")]
public sealed class CountedTargetReaderGuardTests
{
    private static ActivatedAbilityDef? Read(string text, string name = "Sample") =>
        Grammar.Engine.ReadLine<ActivatedAbilityDef>(text, new CardEntity { Name = name, TypeLine = "Creature" }, out _);

    [Fact]
    public void CountOptionalitySourceExclusionAndEachAreIndependentTerms()
    {
        const string optional = "{0}: Up to two other target creatures each get +2/+2 until end of turn.";
        var original = Read(optional)!;
        original.Targets.Single().Should().BeEquivalentTo(new { Min = 0, Max = 2, Rules = new { NotItsSource = true } });
        Read(optional.Replace("two", "three", StringComparison.Ordinal))!.Targets.Single().Max.Should().Be(3);
        Read(optional.Replace("Up to two", "Two", StringComparison.Ordinal))!.Targets.Single().Min.Should().Be(2);
        Read(optional.Replace(" other", "", StringComparison.Ordinal))!.Targets.Single().Rules.NotItsSource.Should().BeFalse();
        Read(optional.Replace(" each", "", StringComparison.Ordinal)).Should().BeNull();

        var joined = Read("{0}: This creature and up to one other target creature each get +2/+2 until end of turn.")!;
        ((EffectDef.ModifyPt)joined.Effect).Who.Should().BeOfType<Affected.Target>()
            .Which.JoinedSource.Should().Be(new Affected.ThisObject("This creature"));
        ((EffectDef.ModifyPt)original.Effect).Who.Should().BeOfType<Affected.Target>()
            .Which.JoinedSource.Should().BeNull();
    }

    [Fact]
    public void TheReadingsDependOnTermsAndAChoiceSetter()
    {
        const string grant = "Sacrifice this creature: The chosen creature gains indestructible until end of turn.";
        Read(grant).Should().BeNull();
        var withChoice = new CardEntity
        {
            Name = "Another sample",
            TypeLine = "Creature",
            OracleText = "As this creature enters, choose another creature you control.\n" + grant,
        };
        var tree = Grammar.Engine.ReadLine<ActivatedAbilityDef>(grant, withChoice, out _);
        ((EffectDef.GrantKeywords)tree!.Effect).Who.Should()
            .Be(new Affected.Linked(new LinkDef.Chosen(ChoiceSlot.Creature)));
        Grammar.Engine.Start(withChoice).Render(NodeKind.Ability, tree).Should().Be(grant);

        var scope = Grammar.Engine.Start();
        scope.Read<TargetSpec>(NodeKind.Filter, new Phrase("up to one other target tapped creature or Vehicle")).Should().BeNull();
        var counted = Read("{0}: Any number of target creatures each get +2/+2 until end of turn.", "Arbitrary source")!;
        counted.Targets.Single().Max.Should().Be(int.MaxValue);
    }

    [Fact]
    public void NamedCardBindingsDoNotAddCopiesOfTheSharedChoiceOrTargetJudges()
    {
        Ratchet.Rises("named-card-target-and-choice-judges", tree =>
        {
            string[] methods = ["SetChosenTargets", "TryReplaceHeldTarget", "TargetEvaluator.Recheck", "ChoicesToWrite.Creature", "TargetsChosenEvent"];
            string[] folders = ["Majik.Core/CardData/Defined", "Majik.Core/CardData/Factories"];
            return methods.ToDictionary(method => method, method => folders.Sum(folder =>
                tree.FilesContaining(folder, ".cs", method).Count));
        }).Should().BeEmpty("target declarations and links use the engine's target and as-enters judges");
    }
}
