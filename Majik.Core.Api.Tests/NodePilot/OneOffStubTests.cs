using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Api.Tests.Families;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "Plays the hand-filled L11 one-off")]
public sealed class OneOffStubTests
{
    private static readonly PilotSlice.SliceLine Line = PilotSlice.Lines.Single(l =>
        l.Card.Name == DranaKalastriaBloodchiefDefinition.Name && l.Number == 2);

    private static readonly ActivatedAbilityDef Stub = DranaKalastriaBloodchiefDefinition.Definition
        .Faces[0].Abilities.OfType<ActivatedAbilityDef>().Single();

    [Theory]
    [InlineData(Variant.Plain)]
    [InlineData(Variant.ControlChange)]
    [InlineData(Variant.ThreeSeats)]
    [InlineData(Variant.Copy)]
    [InlineData(Variant.SourceLeaves)]
    [InlineData(Variant.TargetLeaves)]
    [InlineData(Variant.Replaced)]
    [Validates(DranaKalastriaBloodchiefDefinition.Name, 2)]
    public async Task HandFilledStubPlaysOnThePrintedCard(Variant variant)
    {
        var game = new PerCardGames.Game(Line, Stub);
        (await PerCardGames.Run(game, variant, byName: false)).Should().BeNull();
        (await PerCardGames.Run(game, variant, byName: true)).Should().BeNull();
    }

    [Fact]
    [Validates(DranaKalastriaBloodchiefDefinition.Name, 0)]
    public async Task CastAndPassPreservesThePrintedFlyingCreature()
    {
        using var game = new TestGame(playersGame: true);
        var card = (Permanent)game.Place(game.Alice, DranaKalastriaBloodchiefDefinition.Name, ZoneType.Hand);
        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, "{3}{B}{B}");
        (await game.CastAsync(game.Alice, card)).Should().BeTrue();
        await game.ResolveAsync();
        card.Zone.Should().Be(ZoneType.Battlefield);
        card.GetEffectivePower().Should().Be(4);
        card.GetEffectiveToughness().Should().Be(4);
        card.HasEffectiveKeyword("Flying").Should().BeTrue();
    }

    [Fact]
    [Validates(DranaKalastriaBloodchiefDefinition.Name, 1)]
    [ExpectsContainedFault]
    public Task FlyingChangesLegalBlocks() =>
        CombatKeywordLinesInAGameTests.Plays(DranaKalastriaBloodchiefDefinition.Name, "flying");

    [Fact]
    public async Task RemovingEitherInstructionBreaksTheGame()
    {
        var sequence = (EffectDef.Sequence)Stub.Effect;
        foreach (var remaining in sequence.Steps)
        {
            using var scene = new Scene();
            var run = AbilityRun.ArrangeOccurrence(scene, new(Line, Stub), Variant.Plain, byName: false, 0);
            await run.Play(new ActivatedAbilityDef(Stub.Costs, Stub.Targets, remaining, Stub.Timing));
            Assert.Throws<Xunit.Sdk.XunitException>(run.Check);
        }
    }
}
