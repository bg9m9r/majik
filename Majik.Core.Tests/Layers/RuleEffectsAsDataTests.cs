using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Layers;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #5160 — an effect on the rules of the game is data in the service that holds
/// it, and in no layer (CR 613.11; <see cref="RuleEffects"/>).
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class RuleEffectsAsDataTests : IDisposable
{
    private readonly TestGame _game = new();

    public void Dispose() => _game.Dispose();

    [Fact]
    public void ARulesEffect_IsInNoLayer_AndIsNotGivenToTheLayerEngine()
    {
        var bear = _game.Place(_game.Alice, new Creature("Bear", "{1}{G}", 2, 2));
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(RuleEffects.Cant(CombatRestriction.CannotBlock, bear));
        effects.Register(RuleEffects.CantActivate(bear));
        effects.Register(RuleEffects.Saddle(bear));
        effects.Register(RuleEffects.BlockableOnlyBy(bear, static _ => false));

        effects.RegisteredEffects.Should().OnlyContain(e => e.Layer == Layer.Rules && !e.ChangesCharacteristics);
        Majik.Core.Layers.Legacy.LegacyBoard.Capture(_game.Game).Effects.Should().BeEmpty();
        effects.HasRestriction(bear, CombatRestriction.CannotBlock).Should().BeTrue();
        effects.HasRestriction(bear, CombatRestriction.CannotAttack).Should().BeFalse();
        effects.HasActivationRestriction(bear).Should().BeTrue();
        effects.HasActivationRestriction(bear, isManaAbility: true).Should().BeFalse();

        effects.ExpireEndOfTurn();

        effects.HasRestriction(bear, CombatRestriction.CannotBlock).Should().BeFalse("this turn ended (CR 514.2)");
        CrewAndSaddle.IsSaddled(bear).Should().BeFalse();
        effects.HasActivationRestriction(bear).Should().BeTrue("it has no duration");
    }

    [Fact]
    public void ASimulatedCopy_KeepsSaddled()
    {
        var mount = _game.Place(_game.Alice, new Creature("Mount", "{1}{G}", 2, 2));
        using var scope = _game.Game.EnterScope();
        _game.Services.Effects.Register(RuleEffects.Saddle(mount));

        var copy = GameStateCloner.Clone([_game.Alice, _game.Bob]);

        CrewAndSaddle.IsSaddled((Creature)copy.CardMap[mount.InstanceId]).Should().BeTrue();
    }

    /// <summary>CR 400.7, 611.2 — "this turn" is about the object it was given to.</summary>
    [Fact]
    public void AThisTurnBlockRestriction_DoesNotFollowItsCreatureThroughAZoneChange()
    {
        var attacker = _game.Place(_game.Alice, new Creature("Attacker", "{1}", 1, 1));
        var blocker = _game.Place(_game.Bob, new Creature("Blocker", "{1}", 1, 1));
        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(RuleEffects.BlockableOnlyBy(attacker, static _ => false, untilEndOfTurn: true));
        effects.CanBlockUnderExceptByRestrictions(attacker, blocker).Should().BeFalse();

        _game.Services.Zones.MoveCard(attacker, ZoneType.Battlefield, ZoneType.Exile);
        _game.Services.Zones.MoveCard(attacker, ZoneType.Exile, ZoneType.Battlefield);

        effects.CanBlockUnderExceptByRestrictions(attacker, blocker).Should().BeTrue("it is a new object");
    }
}
