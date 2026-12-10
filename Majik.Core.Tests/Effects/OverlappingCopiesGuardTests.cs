using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Layers.Legacy;
using Majik.Core.Simulation;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

[Trait("Category", "Guard")]
public sealed class OverlappingCopiesGuardTests
{
    [Fact]
    public void CoveringATokenLeavesItsIndependentBattlefieldRegistrationAlone()
    {
        using var game = new TestGame();
        var phoenix = (Permanent)game.Game.CreateCard(game.Alice, "Arclight Phoenix");
        var bear = (Permanent)game.Game.CreateCard(game.Alice, "Runeclaw Bear");
        var token = TokenFactory.CreateCopies(phoenix, game.Alice).Single();
        var bus = (EventBus)game.Services.EventBus;
        Action<CardMovedEvent> handler = _ => { };
        var installs = 0;
        var removals = 0;
        token.AddBattlefieldRegistration(() =>
        {
            installs++;
            bus.Subscribe(handler);
            return () => { removals++; bus.Unsubscribe(handler); };
        });

        for (int i = 0; i < 2; i++)
        {
            CopyEffects.RegisterCopy(game.Services.Effects, token, bear, expiresAtEndOfTurn: true);
            bus.TypedHandlers().Count(h => ReferenceEquals(h.Handler, handler)).Should().Be(1);
            game.Services.Effects.ExpireEndOfTurn();
            (installs, removals).Should().Be((1, 0));
        }
        game.Services.Zones.MoveCard(token, ZoneType.Battlefield, ZoneType.Exile);
        (installs, removals).Should().Be((1, 1));
        bus.TypedHandlers().Should().NotContain(h => ReferenceEquals(h.Handler, handler));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreatingATokenFromAnOverlaidTokenKeepsTheWinningSnapshot(bool faceDown)
    {
        using var game = new TestGame();
        var king = (Permanent)game.Game.CreateCard(game.Alice, "Goblin King");
        var token = TokenFactory.CreateCopies(king, game.Alice).Single();
        var bird = TokenFactory.CreateOnBattlefield(new TokenFactory.TokenSpec("Bird", 1, 1, [CardSubtype.Bird], ["Flying"],
            Abilities: (bearer, owner) => [new KeywordAbility("Ward", bearer, owner, arg: 2),
                new ManaAbility(bearer, owner, Majik.Core.ValueObjects.ManaCost.Parse("C"))]),
            game.Alice, game.Services.Zones);
        if (faceDown) bird.MarkFaceDown();
        CopyEffects.RegisterCopy(game.Services.Effects, token, bird, expiresAtEndOfTurn: true);
        token.Abilities.OfType<ManaAbility>().Select(a => a.Source)
            .Should().Equal(faceDown ? Array.Empty<object>() : [token]);

        var offspring = TokenFactory.CreateCopies(token, game.Alice).Single();
        game.Services.Effects.ExpireEndOfTurn();
        token.GetEffectiveName().Should().Be("Goblin King");
        offspring.GetEffectiveName().Should().Be(faceDown ? "" : "Bird");
        game.Services.Effects.EffectiveKeywords(offspring).Contains("Flying").Should().Be(!faceDown);
        offspring.Abilities.OfType<KeywordAbility>().Where(k => k.Keyword == "Ward").Select(k => k.Arg)
            .Should().Equal(faceDown ? Array.Empty<int?>() : [2]);
        offspring.Abilities.OfType<ManaAbility>().Select(a => a.Source)
            .Should().Equal(faceDown ? Array.Empty<object>() : [offspring]);
        var values = game.Services.Effects.Compute((Creature)offspring);
        (values.Power, values.Toughness).Should().Be(faceDown ? (2, 2) : (1, 1));
    }

    [Fact]
    public void ATokenCopyOfAnOverlaidTreasureKeepsItsManaAbilitiesAfterCleanup()
    {
        using var game = new TestGame();
        var king = (Permanent)game.Game.CreateCard(game.Alice, "Goblin King");
        var token = TokenFactory.CreateCopies(king, game.Alice).Single();
        var treasure = TokenFactory.CreateTreasure(game.Alice, game.Services.Zones);
        CopyEffects.RegisterCopy(game.Services.Effects, token, treasure, expiresAtEndOfTurn: true);
        var offspring = TokenFactory.CreateCopies(token, game.Alice).Single();
        game.Services.Effects.ExpireEndOfTurn();
        offspring.GetEffectiveName().Should().Be("Treasure");
        var mana = offspring.Abilities.OfType<ManaAbility>().ToList();
        mana.Should().HaveCount(5).And.OnlyContain(a => ReferenceEquals(a.Source, offspring));
        token.Abilities.OfType<ManaAbility>().Should().BeEmpty();
    }

    [Fact]
    public void AReplacedTokenCreationOwnsTheAbilitiesOfTheTokenActuallyCreated()
    {
        using var game = new TestGame();
        var king = (Permanent)game.Game.CreateCard(game.Alice, "Goblin King");
        var guide = (Creature)game.Place(game.Alice, "Goblin Guide");
        var bird = new TokenFactory.TokenSpec("Bird", 1, 1, [CardSubtype.Bird], ["Flying"]);
        game.Services.Replacements.Register(new LambdaReplacement<TokenCreationIntent>(
            (intent, _) => intent.Spec.Name == "Goblin King", (intent, _) => intent with { Spec = bird }));

        var token = TokenFactory.CreateCopies(king, game.Alice).Single();
        token.GetEffectiveName().Should().Be("Bird");
        guide.Power.Should().Be(2);
        CopyEffects.RegisterCopy(game.Services.Effects, token, king, expiresAtEndOfTurn: true);
        guide.Power.Should().Be(3);
        game.Services.Effects.ExpireEndOfTurn();
        guide.Power.Should().Be(2);
        token.Abilities.OfType<KeywordAbility>().Should().ContainSingle(a => a.Keyword == "Flying");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATokenCopiesGoblinKingUntilCoveredAndPumpsAgainAtCleanup(bool oneOne)
    {
        using var game = new TestGame();
        var guide = (Creature)game.Place(game.Alice, "Goblin Guide");
        var king = (Permanent)game.Game.CreateCard(game.Alice, "Goblin King");
        var bears = (Permanent)game.Game.CreateCard(game.Alice, "Grizzly Bears");
        var token = TokenFactory.CreateCopies(king, game.Alice,
            except: oneOne ? new CopyExceptions(PowerToughness: (1, 1)) : null).Single();

        (guide.Power, guide.Toughness).Should().Be((3, 3));
        CopyEffects.RegisterCopy(game.Services.Effects, token, bears, expiresAtEndOfTurn: true);
        token.GetEffectiveName().Should().Be("Grizzly Bears");
        (guide.Power, guide.Toughness).Should().Be((2, 2));
        game.Services.Effects.ExpireEndOfTurn();
        token.GetEffectiveName().Should().Be("Goblin King");
        (guide.Power, guide.Toughness).Should().Be((3, 3));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void AResumedHarbingerKeepsItsPlaceInTimestampOrder(bool moonFirst, bool tokenCopy)
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Mutavault");
        var older = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var harbinger = (Permanent)game.Game.CreateCard(game.Alice, "Harbinger of the Seas");
        var bear = (Permanent)game.Game.CreateCard(game.Alice, "Runeclaw Bear");
        var effects = game.Services.Effects;
        void CheckLand(Permanent permanent, CardSubtype expected)
        {
            var current = permanent.Owner!.Game!;
            current.Services.Effects.EffectiveSubtypes(permanent).Should().Equal(expected);
            LegacyBoard.Capture(current).Compute()[permanent.Ref].Subtypes.Should().Equal(expected);
        }
        if (moonFirst)
        {
            game.Place(game.Bob, "Blood Moon");
            CheckLand(land, CardSubtype.Mountain);
        }
        var host = tokenCopy ? TokenFactory.CreateCopies(harbinger, game.Alice).Single() : older;
        if (!tokenCopy) CopyEffects.RegisterCopy(effects, host, harbinger);
        CheckLand(land, CardSubtype.Island);
        if (!moonFirst) game.Place(game.Bob, "Blood Moon");
        CheckLand(land, moonFirst ? CardSubtype.Island : CardSubtype.Mountain);
        var activeSimulation = GameStateCloner.Clone(game.Players);
        var activeLand = (Permanent)activeSimulation.CardMap[land.InstanceId];
        using (activeLand.Owner!.Game!.EnterScope())
            CheckLand(activeLand, moonFirst ? CardSubtype.Island : CardSubtype.Mountain);
        CopyEffects.RegisterCopy(effects, host, bear, expiresAtEndOfTurn: true);
        CheckLand(land, CardSubtype.Mountain);

        var simulated = GameStateCloner.Clone(game.Players);
        var simLand = (Permanent)simulated.CardMap[land.InstanceId];
        using (simLand.Owner!.Game!.EnterScope())
        {
            simulated.Effects!.ExpireEndOfTurn();
            CheckLand(simLand, moonFirst ? CardSubtype.Island : CardSubtype.Mountain);
        }
        CheckLand(land, CardSubtype.Mountain);
        effects.ExpireEndOfTurn();
        CheckLand(land, moonFirst ? CardSubtype.Island : CardSubtype.Mountain);
    }

    [Theory]
    [InlineData("Dauntless Bodyguard")]
    [InlineData("Shivan Dragon")]
    [InlineData("Mishra's Self-Replicator")]
    [InlineData("Bird")]
    public void CoveringATokenWithdrawsItsBuiltAbilitiesAndRestoresTheirIdentities(string name)
    {
        using var game = new TestGame();
        var donor = name == "Bird"
            ? TokenFactory.CreateOnBattlefield(new TokenFactory.TokenSpec("Bird", 1, 1, [CardSubtype.Bird], ["Flying"]),
                game.Alice, game.Services.Zones)
            : (Permanent)game.Game.CreateCard(game.Alice, name);
        var bear = (Permanent)game.Game.CreateCard(game.Alice, "Runeclaw Bear");
        var before = game.Services.Replacements.Count;
        var token = TokenFactory.CreateCopies(donor, game.Alice).Single();
        var abilities = token.Abilities.ToArray();
        abilities.Should().NotBeEmpty();
        var trigger = abilities.OfType<ITriggeredAbility>().SingleOrDefault();
        var withToken = game.Services.Replacements.Count;
        if (name == "Dauntless Bodyguard") withToken.Should().Be(before + 1);

        CopyEffects.RegisterCopy(game.Services.Effects, token, bear, expiresAtEndOfTurn: true);
        token.Abilities.Should().BeEmpty();
        if (trigger is not null) game.Services.Triggers.IsRegistered(trigger).Should().BeFalse();
        game.Services.Replacements.Count.Should().Be(before);
        game.Services.Effects.ExpireEndOfTurn();
        token.Abilities.Should().Equal(abilities);
        if (trigger is not null) game.Services.Triggers.IsRegistered(trigger).Should().BeTrue();
        game.Services.Replacements.Count.Should().Be(withToken);
    }

    [Fact]
    public void AnExpiredMiddleCopyCannotUncoverATokensSubscriptionsWhileTheTopCopyIsLive()
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var bus = (EventBus)game.Services.EventBus;
        var phoenix = (Permanent)game.Game.CreateCard(game.Alice, "Arclight Phoenix");
        var dragon = (Permanent)game.Game.CreateCard(game.Alice, "Shivan Dragon");
        var bears = (Permanent)game.Game.CreateCard(game.Alice, "Runeclaw Bear");
        var before = bus.TypedHandlers().Select(h => h.Handler).ToArray();
        var token = TokenFactory.CreateCopies(phoenix, game.Alice).Single();
        var subscribed = bus.TypedHandlers().Select(h => h.Handler).Except(before).ToArray();
        subscribed.Should().HaveCount(2);

        for (var i = 0; i < 2; i++)
        {
            CopyEffects.RegisterCopy(effects, token, dragon, expiresAtEndOfTurn: true);
            var top = CopyEffects.RegisterCopy(effects, token, bears);
            effects.ExpireEndOfTurn();
            token.GetEffectiveName().Should().Be("Runeclaw Bear");
            bus.TypedHandlers().Select(h => h.Handler).Should().BeEquivalentTo(before);
            effects.Unregister(top);
            token.GetEffectiveName().Should().Be("Arclight Phoenix");
            token.Abilities.OfType<ActivatedAbility>().Should().BeEmpty();
            bus.TypedHandlers().Select(h => h.Handler).Should().BeEquivalentTo(before.Concat(subscribed));
        }
        game.Services.Zones.MoveCard(token, ZoneType.Battlefield, ZoneType.Exile);
        bus.TypedHandlers().Select(h => h.Handler).Should().BeEquivalentTo(before);
    }

    [Fact]
    public void TheCopiedAnthemUsesTheGrantingCopyTimestampBeforeAndAfterAnOverlay()
    {
        using var game = new TestGame();
        var effects = game.Services.Effects;
        var host = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var king = (Permanent)game.Game.CreateCard(game.Alice, "Goblin King");
        var bear = (Permanent)game.Game.CreateCard(game.Alice, "Runeclaw Bear");
        var copy = CopyEffects.RegisterCopy(effects, host, king);
        var anthem = effects.RegisteredEffects.Single(e => ReferenceEquals(e.StaticAbilityOf, host));
        anthem.Timestamp.Should().Be(copy.Timestamp);
        CopyEffects.RegisterCopy(effects, host, bear, expiresAtEndOfTurn: true);
        effects.ExpireEndOfTurn();
        effects.RegisteredEffects.Should().Contain(anthem);
        anthem.Timestamp.Should().Be(copy.Timestamp);
    }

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
