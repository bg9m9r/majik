using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

[Trait("Category", "Guard")]
public sealed class OverlappingCopiesGuardTests
{
    // Rule 613.2a, 707.2: a definition supplies an activated frame and a replacement, a factory
    // supplies an anthem, and a printed ability is rebound. Exercise each as both the older and newer copy.
    [Theory]
    [InlineData("Dauntless Bodyguard", "Goblin King")]
    [InlineData("Goblin King", "Shivan Dragon")]
    [InlineData("Shivan Dragon", "Dauntless Bodyguard")]
    public void OnlyTheLatestCopyContributes_AndTheSameEarlierAbilitiesReturn(string first, string second)
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var target = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var goblin = (Creature)game.Place(game.Alice, "Goblin Guide");
        var a = (Permanent)game.Game.CreateCard(game.Alice, first);
        var b = (Permanent)game.Game.CreateCard(game.Alice, second);
        var replacements = game.Services.Replacements.Count;

        void Check(string name)
        {
            effects.SyncAbilityGrants();
            target.GetEffectiveName().Should().Be(name);
            var activated = target.Abilities.OfType<ActivatedAbility>().ToList();
            activated.Count(x => x.Definition is FrameDef).Should().Be(name == "Dauntless Bodyguard" ? 1 : 0);
            activated.Count(x => x.Definition is not FrameDef).Should().Be(name == "Shivan Dragon" ? 1 : 0);
            game.Services.Replacements.Count.Should().Be(replacements + (name == "Dauntless Bodyguard" ? 1 : 0));
            goblin.Power.Should().Be(name == "Goblin King" ? 3 : 2);
        }

        var permanent = CopyEffects.RegisterCopy(effects, target, a);
        Check(first);
        var original = target.Abilities.ToArray();
        CopyEffects.RegisterCopy(effects, target, b, expiresAtEndOfTurn: true);
        Check(second);
        effects.ExpireEndOfTurn();
        Check(first);
        target.Abilities.Should().Equal(original);
        effects.Unregister(permanent);
        Check("Grizzly Bears");
    }

    [Fact]
    public void TheRestoredTriggerIsRegisteredBeforeAnyReadOfCharacteristics()
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var target = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var replicator = (Permanent)game.Game.CreateCard(game.Alice, "Mishra's Self-Replicator");
        var bears = (Permanent)game.Game.CreateCard(game.Alice, "Runeclaw Bear");

        CopyEffects.RegisterCopy(effects, target, replicator);
        var trigger = target.Abilities.OfType<ITriggeredAbility>().Single();
        game.Services.Triggers.IsRegistered(trigger).Should().BeTrue();
        CopyEffects.RegisterCopy(effects, target, bears, expiresAtEndOfTurn: true);
        game.Services.Triggers.IsRegistered(trigger).Should().BeFalse();
        effects.ExpireEndOfTurn();
        game.Services.Triggers.IsRegistered(trigger).Should().BeTrue();
        target.Abilities.OfType<ITriggeredAbility>().Should().ContainSingle().Which.Should().BeSameAs(trigger);
    }

    [Fact]
    public void ACopyOfTheOverlaidPermanentKeepsOnlyTheSnapshotItTook()
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var first = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var second = (Permanent)game.Place(game.Bob, "Runeclaw Bear");
        var dragon = (Permanent)game.Game.CreateCard(game.Alice, "Shivan Dragon");
        var bodyguard = (Permanent)game.Game.CreateCard(game.Alice, "Dauntless Bodyguard");
        var replacements = game.Services.Replacements.Count;
        CopyEffects.RegisterCopy(effects, first, bodyguard);
        CopyEffects.RegisterCopy(effects, first, dragon, expiresAtEndOfTurn: true);
        // Snapshot before an ability read or priority pass has reconciled the first copy's grants.
        CopyEffects.RegisterCopy(effects, second, first);
        effects.ExpireEndOfTurn();
        effects.SyncAbilityGrants();

        first.Abilities.OfType<ActivatedAbility>().Should().ContainSingle().Which.Definition.Should().BeAssignableTo<FrameDef>();
        second.GetEffectiveName().Should().Be("Shivan Dragon");
        second.Abilities.OfType<ActivatedAbility>().Should().ContainSingle().Which.Source.Should().BeSameAs(second);
        game.Services.Replacements.Count.Should().Be(replacements + 1);
    }

    [Fact]
    public void CleanupInASimulatedGameRestoresItsOwnRegistrations()
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var target = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var goblin = (Creature)game.Place(game.Alice, "Goblin Guide");
        var king = (Permanent)game.Game.CreateCard(game.Alice, "Goblin King");
        var bodyguard = (Permanent)game.Game.CreateCard(game.Alice, "Dauntless Bodyguard");
        CopyEffects.RegisterCopy(effects, target, king);
        CopyEffects.RegisterCopy(effects, target, bodyguard, expiresAtEndOfTurn: true);
        effects.SyncAbilityGrants();
        var liveReplacements = game.Services.Replacements.Count;

        var copy = GameStateCloner.Clone(game.Players);
        var copiedTarget = (Creature)copy.CardMap[target.InstanceId];
        var copiedGoblin = (Creature)copy.CardMap[goblin.InstanceId];
        var simulated = copiedTarget.Controller!.Game!;
        using (simulated.EnterScope())
        {
            var withFrame = simulated.Services.Replacements.Count;
            copiedTarget.Abilities.OfType<ActivatedAbility>().Should().ContainSingle();
            copiedGoblin.Power.Should().Be(2);
            simulated.Services.Effects.ExpireEndOfTurn();
            copiedTarget.Abilities.OfType<ActivatedAbility>().Should().BeEmpty();
            simulated.Services.Replacements.Count.Should().Be(withFrame - 1);
            copiedGoblin.Power.Should().Be(3);
        }

        goblin.Power.Should().Be(2);
        target.Abilities.OfType<ActivatedAbility>().Should().ContainSingle();
        game.Services.Replacements.Count.Should().Be(liveReplacements);
    }

    [Fact]
    public void AFactoryEffectInstalledOnTheBattlefieldIsCopiedOnceAndExpiresWithItsOwner()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Forest");
        var target = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var ape = (Permanent)game.Game.CreateCard(game.Alice, "Kird Ape");
        CopyEffects.RegisterCopy(game.Services.Effects, target, ape, expiresAtEndOfTurn: true);
        var copy = GameStateCloner.Clone(game.Players);
        var copied = (Creature)copy.CardMap[target.InstanceId];
        var simulated = copied.Controller!.Game!;
        using (simulated.EnterScope())
        {
            (copied.Power, copied.Toughness).Should().Be((2, 3));
            simulated.Services.Effects.ExpireEndOfTurn();
            (copied.Power, copied.Toughness).Should().Be((2, 2));
        }
        (target.Power, target.Toughness).Should().Be((2, 3));
    }

    [Fact]
    public void TheSimulatedCopyRemovesTheSameLifeReplacementItsBattlefieldRegistrationMade()
    {
        using var game = new TestGame();
        var target = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var source = (Permanent)game.Game.CreateCard(game.Alice, "Rampaging Ferocidon");
        CopyEffects.RegisterCopy(game.Services.Effects, target, source, expiresAtEndOfTurn: true);
        var copy = GameStateCloner.Clone(game.Players);
        var alice = copy.PlayerMap[game.Alice];
        var simulated = alice.Game!;
        using (simulated.EnterScope())
        {
            var before = alice.LifeTotal;
            alice.GainLife(1);
            alice.LifeTotal.Should().Be(before);
            simulated.Services.Effects.ExpireEndOfTurn();
            alice.GainLife(1);
            alice.LifeTotal.Should().Be(before + 1);
        }
        var liveLife = game.Alice.LifeTotal;
        game.Alice.GainLife(1);
        game.Alice.LifeTotal.Should().Be(liveLife);
    }

    [Fact]
    public void CopiesEndingTogetherDoNotReinstateAnExpiredRegistration()
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var target = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var dragon = (Permanent)game.Game.CreateCard(game.Alice, "Shivan Dragon");
        var bodyguard = (Permanent)game.Game.CreateCard(game.Alice, "Dauntless Bodyguard");
        var replacements = game.Services.Replacements.Count;
        CopyEffects.RegisterCopy(effects, target, dragon);
        var pump = target.Abilities.OfType<ActivatedAbility>().Single();
        CopyEffects.RegisterCopy(effects, target, bodyguard, expiresAtEndOfTurn: true);
        CopyEffects.RegisterCopy(effects, target, bodyguard, expiresAtEndOfTurn: true);

        game.Services.Replacements.Count.Should().Be(replacements + 1);
        effects.ExpireEndOfTurn();
        target.Abilities.OfType<ActivatedAbility>().Should().ContainSingle().Which.Should().BeSameAs(pump);
        game.Services.Replacements.Count.Should().Be(replacements);
    }

    [Fact]
    public void RemovingACoveredCopyOrLeavingTheBattlefieldCannotRestoreIt()
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var target = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var goblin = (Creature)game.Place(game.Alice, "Goblin Guide");
        var king = (Permanent)game.Game.CreateCard(game.Alice, "Goblin King");
        var bears = (Permanent)game.Game.CreateCard(game.Alice, "Runeclaw Bear");

        var older = CopyEffects.RegisterCopy(effects, target, king);
        CopyEffects.RegisterCopy(effects, target, bears, expiresAtEndOfTurn: true);
        effects.Unregister(older);
        effects.ExpireEndOfTurn();
        goblin.Power.Should().Be(2);
        target.GetEffectiveName().Should().Be("Grizzly Bears");

        CopyEffects.RegisterCopy(effects, target, king);
        CopyEffects.RegisterCopy(effects, target, bears, expiresAtEndOfTurn: true);
        game.Services.Zones.MoveCard(target, ZoneType.Battlefield, ZoneType.Exile);
        game.Services.Zones.MoveCard(target, ZoneType.Exile, ZoneType.Battlefield);
        effects.ExpireEndOfTurn();
        goblin.Power.Should().Be(2);
        target.GetEffectiveName().Should().Be("Grizzly Bears");
    }
}
