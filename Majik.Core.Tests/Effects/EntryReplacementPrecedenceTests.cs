using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

public sealed class EntryReplacementPrecedenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheIncomingControllerChoosesTheCopy(bool controlRegisteredFirst)
    {
        using var game = new TestGame();
        var bears = game.Place(game.Alice, "Grizzly Bears");
        var drum = game.Place(game.Bob, "Springleaf Drum");
        Permanent? entrant = null;
        var control = new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => ReferenceEquals(move.Card, entrant) && move.ToZone == ZoneType.Battlefield,
            (move, _) => move with { Controller = game.Bob },
            step: ReplacementStep.IncomingControl);

        if (controlRegisteredFirst) game.Services.Replacements.Register(control);
        entrant = (Permanent)game.Game.CreateCard(game.Alice, "Phyrexian Metamorph");
        if (!controlRegisteredFirst) game.Services.Replacements.Register(control);
        game.Script(game.Alice).QueueFromPile(bears);
        game.Script(game.Bob).QueueFromPile(drum);

        await game.EnterAsync(game.Alice, entrant);

        entrant.Controller.Should().BeSameAs(game.Bob);
        entrant.GetEffectiveName().Should().Be("Springleaf Drum");
    }

    [Fact]
    public async Task EssenceOfTheWild_CopyRemovesThePrintedTappedEntry()
    {
        using var game = new TestGame();
        var essence = (Permanent)game.Place(game.Alice, "Essence of the Wild");
        var sentinel = (Permanent)game.Game.CreateCard(game.Alice, "Rusted Sentinel");
        // The printed Essence ability is still unbound on main. Supply its
        // entry replacement on the real bus, after the Sentinel's own replacement.
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => ReferenceEquals(move.Card, sentinel) && move.ToZone == ZoneType.Battlefield,
            (move, _) =>
            {
                CopyEffects.RegisterCopy(game.Services.Effects, sentinel, essence,
                    tracking: ObjectTracking.NextBattlefieldObject);
                return move;
            },
            step: ReplacementStep.EnterAsCopy));
        game.Services.Replacements.Registered<ZoneMoveIntent>()
            .Should().ContainSingle(effect => ReferenceEquals(effect.EntryAbilitySource, sentinel));

        await game.EnterAsync(game.Alice, sentinel);

        sentinel.GetEffectiveName().Should().Be("Essence of the Wild");
        sentinel.IsTapped.Should().BeFalse();
    }

}

[Trait("Category", "Guard")]
public sealed class EntryReplacementPrecedenceGuardTests
{
    [Fact]
    public void ReplacementsThatInstallCopyValuesDeclareTheCopyStep()
    {
        var registerCopy = typeof(CopyEffects).GetMethod(nameof(CopyEffects.RegisterCopy))!;
        var replacements = typeof(ReplacementBus).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(IReplacementEffect<ZoneMoveIntent>).IsAssignableFrom(type))
            .Where(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Any(method => CompiledCode.Instructions(method).Any(instruction =>
                    instruction.Op == System.Reflection.Emit.OpCodes.Call
                    && instruction.Token == registerCopy.MetadataToken)))
            .ToList();

        replacements.Should().Contain(typeof(EntersAsCopyReplacement));
        foreach (var type in replacements)
        {
            var effect = (IReplacementEffect<ZoneMoveIntent>)RuntimeHelpers.GetUninitializedObject(type);
            effect.Step.Should().Be(ReplacementStep.EnterAsCopy, type.Name);
        }
    }
}
