using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Layers;
using Majik.Core.Services;
using Majik.Core.Targeting;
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
    public void ACopyOfTheGame_KeepsSteelsBlueBearerUnblockable()
    {
        using var game = new TestGame(carol: new());
        var bearer = game.Place(game.Bob, new Creature("Blue Bear", "{U}", 2, 2));
        var blocker = game.Place(game.Carol, new Creature("Giant", "{R}", 3, 3));
        var steel = (Permanent)game.Place(game.Alice, "Steel of the Godhead");
        steel.AttachTo(bearer);
        BlockLegality.CanBlock(blocker, bearer, out _, game.Services.Effects).Should().BeFalse();

        var fork = GameStateCloner.Clone(game.Players);
        var forkBearer = (Creature)fork.CardMap[bearer.InstanceId];
        var forkBlocker = (Permanent)fork.CardMap[blocker.InstanceId];
        using var scope = fork.Players[0].Game!.EnterScope();
        forkBearer.Power.Should().Be(3);
        BlockLegality.CanBlock(forkBlocker, forkBearer, out _, fork.Effects).Should().BeFalse("CR 509.1b, 611.3");
    }

    [Fact]
    public void AScopedAuraFollowsItsCurrentBearerAndEndsWhenItLeaves()
    {
        using var game = new TestGame(carol: new());
        var bear = game.Place(game.Bob, new Creature("Bear", "{G}", 2, 2));
        var animated = (Permanent)game.Place(game.Bob, "Forest");
        var giant = game.Place(game.Carol, new Creature("Giant", "{R}", 3, 3));
        var effects = game.Services.Effects;
        TypeEffects.RegisterLandAnimation(effects, animated, null, 2, 2, grantsHaste: false);
        var baseline = effects.EffectCount;
        var aura = PacifismWithScopedRules(game, ZoneType.Hand);

        EnterAttached(game, aura, bear);
        Check(bear, true);
        Check(animated, false);
        aura.ChangeController(game.Carol);
        Check(bear, true);
        Check(animated, false);
        aura.AttachTo(animated);
        Check(bear, false);
        Check(animated, true);
        effects.EffectCount.Should().Be(baseline + 2);
        game.Leave(aura, ZoneType.Exile);
        Check(bear, false);
        Check(animated, false);
        effects.EffectCount.Should().Be(baseline);

        void Check(Permanent candidate, bool restricted)
        {
            effects.HasRestriction(candidate, CombatRestriction.CannotAttack).Should().Be(restricted);
            effects.HasRestriction(candidate, CombatRestriction.CannotBlock).Should().Be(restricted);
            BlockLegality.CanAttack(candidate, out _, effects).Should().Be(!restricted);
            BlockLegality.CanBlock(candidate, giant, out _, effects).Should().Be(!restricted);
        }
    }

    [Fact]
    public void StaticSelectorsReadTheCurrentControllerAndSourceCondition()
    {
        using var game = new TestGame(carol: new());
        var source = game.Place(game.Alice, new Creature("Source", "{G}", 2, 2));
        var bear = game.Place(game.Alice, new Creature("Bear", "{G}", 2, 2));
        var wolf = game.Place(game.Bob, new Creature("Wolf", "{G}", 2, 2));
        var giant = game.Place(game.Carol, new Creature("Giant", "{R}", 3, 3));
        var effects = game.Services.Effects;
        effects.Register(RuleEffects.StaticCant(source, CombatRestriction.CannotBlock,
            Selector.Permanents(ObjectFilter.YouControl & ObjectFilter.Other)));
        var conditional = RuleEffects.StaticCant(source, CombatRestriction.CannotAttack,
            Selector.SourceMatching(ObjectFilter.SourceHasCounters(CounterType.PlusOnePlusOne, 1)));
        effects.Register(conditional);

        effects.Register(RuleEffects.StaticCant(source, CombatRestriction.CannotBeBlocked,
            Selector.SourceMatching(ObjectFilter.Monstrous)));
        effects.HasRestriction(source, CombatRestriction.CannotBeBlocked).Should().BeFalse();
        source.IsMonstrous = true;
        effects.HasRestriction(source, CombatRestriction.CannotBeBlocked).Should().BeTrue();

        CheckGroup(bear);
        source.ChangeController(game.Bob);
        CheckGroup(wolf);
        wolf.ChangeController(game.Carol);
        CheckGroup(null);
        giant.ChangeController(game.Bob);
        CheckGroup(giant);
        var count = effects.EffectCount;
        for (var i = 0; i < 2; i++)
        {
            effects.Prune();
            effects.HasRestriction(source, CombatRestriction.CannotAttack).Should().BeFalse();
            source.Counters.Add(CounterType.PlusOnePlusOne);
            effects.HasRestriction(source, CombatRestriction.CannotAttack).Should().BeTrue();
            source.Counters.Remove(CounterType.PlusOnePlusOne);
            effects.RegisteredEffects.Should().Contain(conditional);
            effects.EffectCount.Should().Be(count);
        }
        Majik.Core.Layers.Legacy.LegacyBoard.Capture(game.Game).Effects.Should().BeEmpty();

        void CheckGroup(Creature? matches)
        {
            foreach (var candidate in new[] { source, bear, wolf, giant })
                effects.HasRestriction(candidate, CombatRestriction.CannotBlock)
                    .Should().Be(ReferenceEquals(candidate, matches));
        }
    }

    [Fact]
    public void StaticSelectorsRejectUnsupportedDataAtBothEntryPoints()
    {
        var source = (Permanent)_game.Place(_game.Alice, "Forest", ZoneType.Hand);
        var context = new CardBuildContext(_game.Alice, null, _game.Services);
        Selector[] invalid =
        [
            Selector.Custom(static _ => []),
            Selector.CustomInView(static _ => []),
            Selector.Described("target creature"),
            Selector.CardsIn(ZoneType.Graveyard),
            Selector.SourceMatching(ObjectFilter.Suspected),
            Selector.AttachedToMatching(!ObjectFilter.HasAttached(ObjectFilter.Any & ObjectFilter.Suspected)),
            Selector.Permanents(ObjectFilter.YouControlA(ObjectFilter.Any | ObjectFilter.Suspected)),
        ];
        foreach (var selector in invalid)
        {
            Assert.Throws<ArgumentException>(() => RuleEffects.StaticCant(source, CombatRestriction.CannotBlock, selector));
            Assert.Throws<ArgumentException>(() =>
                context.ContinuousEffectWhileOnBattlefield(source, CombatRestriction.CannotBlock, selector));
        }
        Assert.Throws<ArgumentNullException>(() => RuleEffects.StaticCant(source, CombatRestriction.CannotBlock, (Selector)null!));
        Assert.Throws<ArgumentNullException>(() => context.ContinuousEffectWhileOnBattlefield(source, CombatRestriction.CannotBlock, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => RuleEffects.StaticCant(source, (CombatRestriction)(-1), Selector.Source));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.ContinuousEffectWhileOnBattlefield(source, (CombatRestriction)(-1), Selector.Source));
        source.BattlefieldRegistrationCount.Should().Be(0);
    }

    [Theory]
    [InlineData(ZoneType.Library)]
    [InlineData(ZoneType.Hand)]
    [InlineData(ZoneType.Battlefield)]
    public void ForksCarryScopedRulesAndTheirExactUndo(ZoneType start)
    {
        using var game = new TestGame(carol: new());
        var aura = PacifismWithScopedRules(game, start == ZoneType.Battlefield ? ZoneType.Hand : start);
        var bear = game.Place(game.Bob, new Creature("Bear", "{G}", 2, 2));
        if (start == ZoneType.Battlefield) EnterAttached(game, aura, bear);
        var first = GameStateCloner.Clone(game.Players);
        Check(GameStateCloner.Clone(first.Players));
        Check(first);
        aura.Zone.Should().Be(start);
        game.Services.Effects.EffectCount.Should().Be(start == ZoneType.Battlefield ? 2 : 0);

        void Check(ClonedGame fork)
        {
            var copy = (Permanent)fork.CardMap[aura.InstanceId];
            var host = (Permanent)fork.CardMap[bear.InstanceId];
            var forkGame = fork.Players[0].Game!;
            using var scope = forkGame.EnterScope();
            var effects = forkGame.Services.Effects;
            var zones = forkGame.Services.Zones;
            var alreadyInPlay = start == ZoneType.Battlefield;
            copy.ActiveBattlefieldRegistrations.Should().Be(alreadyInPlay ? 2 : 0);
            effects.EffectCount.Should().Be(alreadyInPlay ? 2 : 0);
            if (!alreadyInPlay)
                zones.MoveCard(copy, start, ZoneType.Battlefield, copy.Owner, auraEntry: AuraEntry.AttachedTo(host));
            var registered = effects.RegisteredEffects.ToArray();
            registered.Should().HaveCount(2);
            registered.Cast<DefinedStaticEffect>().Should().OnlyContain(e => ReferenceEquals(e.Anchor, copy));
            effects.HasRestriction(host, CombatRestriction.CannotBlock).Should().BeTrue();
            copy.ChangeController(fork.Players[2]);
            effects.RegisteredEffects.Should().HaveCount(2).And.NotIntersectWith(registered);
            zones.MoveCard(copy, ZoneType.Battlefield, ZoneType.Exile);
            copy.ActiveBattlefieldRegistrations.Should().Be(0);
            effects.EffectCount.Should().Be(0);
            effects.HasRestriction(host, CombatRestriction.CannotBlock).Should().BeFalse();
            zones.MoveCard(copy, ZoneType.Exile, ZoneType.Battlefield, copy.Owner, auraEntry: AuraEntry.AttachedTo(host));
            effects.RegisteredEffects.Should().HaveCount(2).And.NotIntersectWith(registered);
            effects.HasRestriction(host, CombatRestriction.CannotBlock).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SimultaneousDeparturesAndBlinkLeaveNoStaleAuraRules(bool sourceFirst)
    {
        using var game = new TestGame(carol: new());
        var oldHost = game.Place(game.Bob, new Creature("Bear", "{G}", 2, 2));
        var newHost = game.Place(game.Bob, new Creature("Wolf", "{G}", 2, 2));
        var aura = PacifismWithScopedRules(game, ZoneType.Hand);
        var effects = game.Services.Effects;
        var zones = game.Services.Zones;
        var triggers = game.Record<TriggeredAbilityTriggeredEvent>();
        EnterAttached(game, aura, oldHost);
        game.Leave(oldHost, ZoneType.Exile);
        zones.MoveCard(oldHost, ZoneType.Exile, ZoneType.Battlefield);
        aura.AttachedTo.Should().BeNull();
        effects.HasRestriction(oldHost, CombatRestriction.CannotBlock).Should().BeFalse();
        game.CheckStateBasedActions();
        aura.Zone.Should().Be(ZoneType.Graveyard);
        effects.EffectCount.Should().Be(0);

        for (var iteration = 0; iteration < 100; iteration++)
        {
            EnterAttached(game, aura, newHost);
            aura.ActiveBattlefieldRegistrations.Should().Be(2);
            effects.HasRestriction(newHost, CombatRestriction.CannotBlock).Should().BeTrue();
            using (zones.Simultaneously())
            {
                zones.MoveCardTo(sourceFirst ? aura : newHost, ZoneType.Exile);
                zones.MoveCardTo(sourceFirst ? newHost : aura, ZoneType.Exile);
            }
            aura.ActiveBattlefieldRegistrations.Should().Be(0);
            effects.EffectCount.Should().Be(0);
            zones.MoveCard(newHost, ZoneType.Exile, ZoneType.Battlefield);
            effects.HasRestriction(newHost, CombatRestriction.CannotBlock).Should().BeFalse();
        }
        triggers.Should().BeEmpty();
    }

    [Fact]
    public void ARedirectedEntryDoesNotInstallTheScopedRules()
    {
        var aura = PacifismWithScopedRules(_game, ZoneType.Hand);
        var host = (Permanent)_game.Place(_game.Bob, "Grizzly Bears");
        var replacement = new ExileFirstEntry(aura);
        _game.Services.Replacements.Register(replacement);
        EnterAttached(_game, aura, host);
        aura.Zone.Should().Be(ZoneType.Exile);
        aura.ActiveBattlefieldRegistrations.Should().Be(0);
        _game.Services.Effects.EffectCount.Should().Be(0);
        EnterAttached(_game, aura, host);
        aura.Zone.Should().Be(ZoneType.Battlefield);
        _game.Services.Effects.EffectCount.Should().Be(2);
        _game.Leave(aura, ZoneType.Exile);
        _game.Services.Effects.EffectCount.Should().Be(0);
    }

    private sealed class ExileFirstEntry(Card card) : IReplacementEffect<ZoneMoveIntent>
    {
        public object Tag => this;
        public bool OneShot => true;
        public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            ReferenceEquals(intent.Card, card) && intent.ToZone == ZoneType.Battlefield;
        public ZoneMoveIntent Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
            intent with { ToZone = ZoneType.Exile };
    }

    private static Enchantment PacifismWithScopedRules(TestGame game, ZoneType zone) =>
        game.Place(game.Alice, (Enchantment)new ScopedAuraBuild().Build(game.Alice, game.Services), zone);

    private sealed class ScopedAuraBuild : IPrintedCardBuild
    {
        public ICard Build(Majik.Core.Players.Player owner, Majik.Core.Game.GameServices services)
        {
            var aura = PacifismFactory.Create(owner);
            aura.PrintedBuild = this;
            var context = new CardBuildContext(owner, null, services);
            context.ContinuousEffectWhileOnBattlefield(aura, CombatRestriction.CannotAttack, Selector.AttachedTo);
            context.ContinuousEffectWhileOnBattlefield(aura, CombatRestriction.CannotBlock, Selector.AttachedTo);
            return aura;
        }
    }

    [Fact]
    public void CopyOwnsItsScopedRulesExactlyOnceInTheFork()
    {
        var aura = PacifismWithScopedRules(_game, ZoneType.Hand);
        var bear = (Permanent)_game.Place(_game.Bob, "Grizzly Bears");
        var other = (Permanent)_game.Place(_game.Bob, "Runeclaw Bear");
        EnterAttached(_game, aura, bear);
        var copy = _game.Place(_game.Alice, new Enchantment("Copy", "{2}"));
        var live = _game.Services.Effects;
        CopyEffects.RegisterCopy(live, copy, aura, expiresAtEndOfTurn: true);
        copy.AttachTo(other);
        var fork = GameStateCloner.Clone(_game.Players);
        using (fork.Players[0].Game!.EnterScope())
        {
            var copied = (Permanent)fork.CardMap[copy.InstanceId];
            var host = (Permanent)fork.CardMap[other.InstanceId];
            copied.ActiveBattlefieldRegistrations.Should().Be(2);
            var effects = fork.Effects!;
            effects.HasRestriction(host, CombatRestriction.CannotBlock).Should().BeTrue();
            effects.ExpireEndOfTurn();
            copied.BattlefieldRegistrationCount.Should().Be(0);
            effects.HasRestriction(host, CombatRestriction.CannotBlock).Should().BeFalse();
            effects.HasRestriction((Permanent)fork.CardMap[bear.InstanceId], CombatRestriction.CannotBlock).Should().BeTrue();
            effects.EffectCount.Should().Be(2);
        }
        copy.ActiveBattlefieldRegistrations.Should().Be(2);
        live.HasRestriction(other, CombatRestriction.CannotBlock).Should().BeTrue();
    }

    [Fact]
    public void RepeatedAttachmentHitsAndMissesAllocateNothing()
    {
        var aura = PacifismWithScopedRules(_game, ZoneType.Hand);
        var bear = (Permanent)_game.Place(_game.Bob, "Grizzly Bears");
        var other = (Permanent)_game.Place(_game.Bob, "Runeclaw Bear");
        EnterAttached(_game, aura, bear);
        var effects = _game.Services.Effects;
        effects.HasRestriction(bear, CombatRestriction.CannotBlock).Should().BeTrue();
        effects.HasRestriction(other, CombatRestriction.CannotBlock).Should().BeFalse();
        var hits = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            if (effects.HasRestriction(bear, CombatRestriction.CannotBlock)) hits++;
            if (effects.HasRestriction(other, CombatRestriction.CannotBlock)) hits++;
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        hits.Should().Be(1000);
        bytes.Should().Be(0);
    }

    private static void EnterAttached(TestGame game, Permanent aura, Permanent host) =>
        game.Services.Zones.MoveCard(aura, aura.Zone, ZoneType.Battlefield, aura.Owner, auraEntry: AuraEntry.AttachedTo(host));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopiedSteelAndItsForksKeepIndependentAttachments(bool removeOriginalFirst)
    {
        using var game = new TestGame(carol: new());
        var steel = (Permanent)game.Place(game.Alice, "Steel of the Godhead");
        var duplicate = game.Place(game.Carol, new Enchantment("Copy", "{2}"));
        var host = game.Place(game.Alice, new Creature("Looter", "{U}", 2, 2));
        var other = game.Place(game.Bob, new Creature("Merfolk", "{U}", 2, 2));
        var green = game.Place(game.Carol, new Creature("Bear", "{G}", 2, 2));
        steel.AttachTo(host);
        CopyEffects.RegisterCopy(game.Services.Effects, duplicate, steel);
        duplicate.AttachedTo.Should().BeNull();
        duplicate.AttachTo(other);

        var fork = GameStateCloner.Clone(game.Players);
        CheckFork(GameStateCloner.Clone(fork.Players));
        CheckFork(fork);
        CheckBoard(steel, duplicate, host, other, green, game.Services);

        void CheckFork(ClonedGame cloned)
        {
            Permanent CardInFork(Permanent original) => (Permanent)cloned.CardMap[original.InstanceId];
            var forkGame = cloned.Players[0].Game!;
            using var scope = forkGame.EnterScope();
            var copy = CardInFork(duplicate);
            copy.ChangeController(cloned.Players[1]);
            CheckBoard(CardInFork(steel), copy, CardInFork(host), CardInFork(other), CardInFork(green), forkGame.Services);
        }

        void CheckBoard(Permanent original, Permanent copy, Permanent blue, Permanent otherBlue, Permanent nonblue,
            Majik.Core.Game.GameServices services)
        {
            var effects = services.Effects;
            var rules = effects.RegisteredEffects.OfType<DefinedStaticEffect>().Where(e => e.Layer == Layer.Rules).ToArray();
            rules.Select(e => e.Anchor).Should().BeEquivalentTo(new[] { original, copy });
            original.ActiveBattlefieldRegistrations.Should().Be(0);
            copy.ActiveBattlefieldRegistrations.Should().Be(0);
            Restricted(blue).Should().BeTrue();
            Restricted(otherBlue).Should().BeTrue();
            original.AttachTo(nonblue);
            Restricted(nonblue).Should().BeFalse();
            Restricted(blue).Should().BeFalse();
            original.AttachTo(blue);
            var first = removeOriginalFirst ? original : copy;
            services.Zones.MoveCard(first, ZoneType.Battlefield, ZoneType.Exile);
            Restricted(blue).Should().Be(!removeOriginalFirst);
            Restricted(otherBlue).Should().Be(removeOriginalFirst);
            effects.RegisteredEffects.Should().Contain(rules.Single(e => !ReferenceEquals(e.Anchor, first)));
            services.Zones.MoveCard(removeOriginalFirst ? copy : original, ZoneType.Battlefield, ZoneType.Exile);
            Restricted(blue).Should().BeFalse();
            Restricted(otherBlue).Should().BeFalse();

            bool Restricted(Permanent candidate) => effects.HasRestriction(candidate, CombatRestriction.CannotBeBlocked);
        }
    }

    [Fact]
    public void ADeckBuiltUnattachedCloakCanEquipInTheFork()
    {
        using var game = new TestGame(carol: new());
        var cloak = (Permanent)game.Place(game.Alice, "Whispersilk Cloak");
        var host = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var copy = GameStateCloner.Clone(game.Players);
        var forkCloak = (Permanent)copy.CardMap[cloak.InstanceId];
        var forkHost = (Permanent)copy.CardMap[host.InstanceId];
        using var scope = copy.Players[0].Game!.EnterScope();
        forkCloak.AttachTo(forkHost);
        copy.Effects!.HasRestriction(forkHost, CombatRestriction.CannotBeBlocked).Should().BeTrue();
        var zones = copy.Players[0].Game!.Services.Zones;
        zones.MoveCard(forkCloak, ZoneType.Battlefield, ZoneType.Exile);
        copy.Effects.Prune();
        copy.Effects.HasRestriction(forkHost, CombatRestriction.CannotBeBlocked).Should().BeFalse();
        zones.MoveCard(forkCloak, ZoneType.Exile, ZoneType.Battlefield, forkCloak.Owner);
        forkCloak.AttachTo(forkHost);
        copy.Effects.HasRestriction(forkHost, CombatRestriction.CannotBeBlocked).Should().BeTrue();
        cloak.AttachedTo.Should().BeNull();
        game.Services.Effects.HasRestriction(host, CombatRestriction.CannotBeBlocked).Should().BeFalse();
    }

    [Fact]
    public async Task AnAuraWhoseOnlyTargetLeavesNeverInstallsTheScopedRules()
    {
        var target = (Permanent)_game.Place(_game.Bob, "Grizzly Bears");
        var aura = (Permanent)_game.Place(_game.Alice, "Madcap Skills", ZoneType.Hand);
        var context = new CardBuildContext(_game.Alice, null, _game.Services);
        context.ContinuousEffectWhileOnBattlefield(aura, CombatRestriction.CannotAttack, Selector.AttachedTo);
        context.ContinuousEffectWhileOnBattlefield(aura, CombatRestriction.CannotBlock, Selector.AttachedTo);
        var baseline = _game.Services.Effects.EffectCount;
        _game.SetTurn(_game.Alice);
        _game.AddMana(_game.Alice, "1R");
        (await _game.CastAsync(_game.Alice, aura, target)).Should().BeTrue();
        _game.Leave(target, ZoneType.Exile);
        await _game.ResolveAsync();
        aura.Zone.Should().Be(ZoneType.Graveyard);
        aura.ActiveBattlefieldRegistrations.Should().Be(0);
        _game.Services.Effects.EffectCount.Should().Be(baseline);
    }

    [Fact]
    public async Task EquipDoesNotInstallARuleWhenItsEquipmentHasLeft()
    {
        var cloak = (Permanent)_game.Place(_game.Alice, "Whispersilk Cloak");
        var host = (Permanent)_game.Place(_game.Alice, "Grizzly Bears");
        _game.SetTurn(_game.Alice);
        _game.AddMana(_game.Alice, "2");
        var equip = cloak.Abilities.OfType<EquipActivatedAbility>().Single();
        (await _game.ActivateAsync(_game.Alice, equip, host)).Should().BeTrue();
        _game.Leave(cloak, ZoneType.Exile);
        await _game.ResolveAsync();
        cloak.AttachedTo.Should().BeNull();
        _game.Services.Effects.HasRestriction(host, CombatRestriction.CannotBeBlocked).Should().BeFalse();
    }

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
    public void LegacyDirectMassAndStaticPredicatesKeepTheirAffectedSets()
    {
        var source = (Permanent)_game.Place(_game.Alice, "Hill Giant");
        var bear = (Permanent)_game.Place(_game.Bob, "Grizzly Bears");
        var free = (Permanent)_game.Place(_game.Bob, "Runeclaw Bear");
        var effects = _game.Services.Effects;
        effects.Register(RuleEffects.Cant(CombatRestriction.CannotAttack, bear));
        effects.Register(RuleEffects.Cant(CombatRestriction.CannotBlock, (Permanent?)null));
        effects.Register(RuleEffects.StaticCant(source, CombatRestriction.CannotBeBlocked,
            static candidate => candidate.Name == "Grizzly Bears"));
        effects.HasRestriction(bear, CombatRestriction.CannotAttack).Should().BeTrue();
        effects.HasRestriction(free, CombatRestriction.CannotAttack).Should().BeFalse();
        effects.HasRestriction(bear, CombatRestriction.CannotBlock).Should().BeTrue();
        effects.HasRestriction(free, CombatRestriction.CannotBlock).Should().BeTrue();
        effects.HasRestriction(bear, CombatRestriction.CannotBeBlocked).Should().BeTrue();
        effects.HasRestriction(free, CombatRestriction.CannotBeBlocked).Should().BeFalse();
        _game.Leave(source, ZoneType.Exile);
        effects.HasRestriction(bear, CombatRestriction.CannotBeBlocked).Should().BeFalse();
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
