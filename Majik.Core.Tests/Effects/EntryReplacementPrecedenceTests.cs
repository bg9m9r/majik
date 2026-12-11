using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Targeting;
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

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task SpelunkingLetsTheControllerChooseWhetherBojukaBogEntersTapped(int order, bool tapped)
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Spelunking");
        var player = game.Script(game.Alice);
        player.QueueReplacementOrder(order);
        var bog = (Permanent)await game.EnterAsync(game.Alice, "Bojuka Bog");
        player.ReplacementOrdersAsked.Should().ContainSingle();
        bog.IsTapped.Should().Be(tapped);
    }

    [Fact]
    public void AnEntryWithoutAnOrderingChannelStopsBeforeChoosingForThePlayer()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Spelunking");
        var bog = game.Place(game.Alice, "Bojuka Bog", ZoneType.Hand);
        var move = new ZoneMoveIntent(bog, ZoneType.Hand, ZoneType.Battlefield, game.Alice);
        var apply = () => game.Services.Replacements.ApplyWithoutChoices(move);
        apply.Should().Throw<NotSupportedException>().WithMessage("*awaited battlefield entry*");
        bog.Zone.Should().Be(ZoneType.Hand);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARevealLandHasOneReplacementForTheChoiceAndItsConsequence(bool reveal)
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Plains", ZoneType.Hand);
        var player = game.Script(game.Alice);
        player.QueueYesNo(reveal);
        var land = (Permanent)await game.EnterAsync(game.Alice, "Port Town");
        player.ReplacementOrdersAsked.Should().BeEmpty();
        land.IsTapped.Should().Be(!reveal);
        game.Services.Replacements.Registered<ZoneMoveIntent>()
            .Should().ContainSingle(effect => ReferenceEquals(effect.EntryAbilitySource, land));
    }

    [Fact]
    public void TheProspectiveRowIncludesColorAndPowerAfterEntryCounters()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var entrant = (Permanent)game.Place(game.Alice, "Rusted Sentinel", ZoneType.Hand);
        var creatures = Selector.Permanents(ObjectFilter.Is(CardType.Creature));
        var red = Majik.Core.ValueObjects.ManaColor.Red;
        game.Services.Effects.Register(new DefinedStaticEffect(
            ContinuousEffectDef.Of(creatures, new LayerPart.Color(ColorChange.Set(red))), Layer.Color, source));
        game.Services.Effects.Register(new DefinedStaticEffect(
            ContinuousEffectDef.Of(creatures, new LayerPart.PtSet(PtFormula.Of(2, 3))), Layer.PT_SetBase, source));
        var move = new ZoneMoveIntent(entrant, ZoneType.Hand, ZoneType.Battlefield, game.Alice, PlusOneCountersOnEnter: 2);
        var row = Majik.Core.Layers.Legacy.LegacyBoard.EntryCharacteristics(move, CharacteristicSet.All)!;
        row.Colors.Should().BeEquivalentTo([red]);
        (row.Power, row.Toughness).Should().Be((4, 5));
        entrant.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task BloodMoonRemovesTheIncomingLandsPrintedTappedAbility()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Blood Moon");
        var bog = (Permanent)await game.EnterAsync(game.Alice, "Bojuka Bog");
        bog.IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task RemovingCreatureAbilitiesInLayerSixRemovesTheIncomingTappedAbility()
    {
        using var game = new TestGame();
        var source = (Permanent)game.Place(game.Alice, "Dress Down");
        var allCreatures = Selector.Permanents(
            ObjectFilter.Is(CardType.Creature));
        game.Services.Effects.Register(new DefinedStaticEffect(
            ContinuousEffectDef.Of(allCreatures,
                new LayerPart.Abilities(AbilityChange.RemoveAll)),
            Layer.Abilities, source));
        var sentinel = (Permanent)await game.EnterAsync(game.Alice, "Rusted Sentinel");
        sentinel.IsTapped.Should().BeFalse();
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
    [Theory]
    [InlineData(ReplacementStep.IncomingControl)]
    [InlineData(ReplacementStep.EnterAsCopy)]
    [InlineData(ReplacementStep.EnterBackFaceUp)]
    public void AnEntryMutationCannotHideInTheOtherStep(ReplacementStep change)
    {
        using var game = new TestGame();
        var entrant = (Permanent)game.Game.CreateCard(game.Alice, "Grizzly Bears");
        var source = (Permanent)game.Place(game.Alice, "Springleaf Drum");
        var bus = game.Services.Replacements;
        bus.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => ReferenceEquals(move.Card, entrant),
            (move, _) =>
            {
                if (change == ReplacementStep.IncomingControl) return move with { Controller = game.Bob };
                if (change == ReplacementStep.EnterBackFaceUp) return move with { EntersTransformed = true };
                entrant.ActiveEffects = game.Services.Effects;
                CopyEffects.RegisterCopy(entrant.ActiveEffects, entrant, source,
                    tracking: ObjectTracking.NextBattlefieldObject);
                return move;
            }));

        var apply = () => bus.Apply(new ZoneMoveIntent(entrant, ZoneType.Hand, ZoneType.Battlefield, game.Alice));
        apply.Should().Throw<InvalidOperationException>().WithMessage($"*{change}*");
    }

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
