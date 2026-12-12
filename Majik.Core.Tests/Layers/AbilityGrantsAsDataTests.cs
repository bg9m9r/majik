using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #5159 — grants of abilities that are not keywords are data (CR 613.1f): the
/// view holds the granted abilities by timestamp, and the ability objects on the
/// bearer, which the game reads until step 9.1, follow the same rules.
/// </summary>
[Trait("Category", "LayerEngine")]
public sealed class AbilityGrantsAsDataTests : IDisposable
{
    private readonly TestGame _game = new();

    public void Dispose() => _game.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Guard")]
    public void UnrelatedCounterMutationsDoNotRebuildGroupGrants(bool readsAbilities)
    {
        using var scope = _game.Game.EnterScope();
        var bears = Enumerable.Range(0, 100).Select(i => Place($"Bear {i}")).ToArray();
        var filter = ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl;
        if (readsAbilities) filter &= !ObjectFilter.HasKeyword("Flying");
        for (var i = 0; i < 4; i++)
        {
            var lord = _game.Place(_game.Alice, new Enchantment($"Lord {i}", "{1}"));
            _game.Services.Effects.Register(AbilityEffects.PermanentsHave(lord, filter, Mana()));
        }

        Measure();
        _game.Services.Effects.Register(PtEffects.PumpUntilEndOfTurn(bears[0], 1, 1));
        Measure();

        void Measure()
        {
            Exercise(readAbilities: true);
            var start = GC.GetAllocatedBytesForCurrentThread();
            Exercise(readAbilities: false);
            var mutations = GC.GetAllocatedBytesForCurrentThread() - start;
            mutations.Should().Be(0, "none of the four selectors depend on these counters");

            start = GC.GetAllocatedBytesForCurrentThread();
            Exercise(readAbilities: true);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            bytes.Should().BeLessThan(4096, "only enumerating the ability lists should allocate");
        }

        void Exercise(bool readAbilities)
        {
            foreach (var bear in bears.AsSpan(0, 12))
            {
                bear.Counters.Add(CounterType.PlusOnePlusOne);
                if (readAbilities && bear.Abilities.OfType<ManaAbility>().Count() != 4)
                    throw new InvalidOperationException("The bearer lost a grant during an unrelated mutation.");
                bear.Counters.Remove(CounterType.PlusOnePlusOne);
            }
        }
    }

    [Fact]
    public void RelockingARoom_RevokesStaticGrantsOnTheFirstRead_CR611_3a()
    {
        using var scope = _game.Game.EnterScope();
        var room = (Permanent)_game.Place(_game.Alice, "Bottomless Pool // Locker Room");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));
        room.SetDoor(0, true);
        room.SetDoor(1, true);
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.PermanentsHave(
            lord, ObjectFilter.Named("Locker Room"), GrantedAbility.Keyword("Haste")));
        room.HasEffectiveKeyword("Haste").Should().BeTrue();

        room.SetDoor(1, false);

        room.HasEffectiveKeyword("Haste").Should().BeFalse();
        room.HasEffectiveKeyword("Haste").Should().BeFalse();
    }

    [Theory]
    [InlineData("door")]
    [InlineData("control")]
    [InlineData("copy")]
    public void TheFirstAbilityListAfterACharacteristicChangeHasTheCurrentGrant(string change)
    {
        using var scope = _game.Game.EnterScope();
        var room = (Permanent)_game.Place(_game.Alice, "Bottomless Pool // Locker Room");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));
        room.SetDoor(1, true);
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.PermanentsHave(lord,
            ObjectFilter.Named("Locker Room") & ObjectFilter.YouControl, Mana()));
        effects.SyncAbilityGrants();
        room.Abilities.OfType<ManaAbility>().Should().ContainSingle();

        if (change == "door") room.SetDoor(1, false);
        else if (change == "control") room.ChangeController(_game.Bob);
        else CopyEffects.RegisterCopy(effects, room, lord);

        room.Abilities.OfType<ManaAbility>().Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFirstEventAfterADoorChangesUsesItsCurrentGrantedTrigger(bool unlocking)
    {
        using var scope = _game.Game.EnterScope();
        var room = (Permanent)_game.Place(_game.Alice, "Bottomless Pool // Locker Room");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));
        room.SetDoor(1, !unlocking);
        _game.Services.Effects.Register(AbilityEffects.PermanentsHave(lord, ObjectFilter.Named("Locker Room"), Upkeep(() => { })));
        _game.Services.Effects.SyncAbilityGrants();
        var before = _game.Services.Triggers.PendingCount;

        room.SetDoor(1, unlocking);
        _game.Services.EventBus.Publish(new Majik.Core.Events.StepStartedEvent(StepStateType.Upkeep, _game.Alice));

        _game.Services.Triggers.PendingCount.Should().Be(before + (unlocking ? 1 : 0));
    }

    [Fact]
    [Trait("Category", "Guard")]
    public async Task ChangingEligibilityKeepsTheQueuedFiringAndUpdatesTheNextRegistration()
    {
        using var scope = _game.Game.EnterScope();
        var bear = Place("Bear");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));
        var fired = 0;
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.PermanentsHave(lord,
            ObjectFilter.Is(CardSubtype.Elf) & ObjectFilter.HasCounters(), Upkeep(() => fired++)));
        bear.Counters.Add(CounterType.PlusOnePlusOne, 1);
        bear.Abilities.OfType<TriggeredAbility>().Should().BeEmpty();
        bear.AddSubtype(CardSubtype.Elf);
        var trigger = bear.Abilities.OfType<TriggeredAbility>().Should().ContainSingle().Subject;
        _game.Services.Triggers.IsRegistered(trigger).Should().BeTrue();
        _game.Services.EventBus.Publish(new Majik.Core.Events.StepStartedEvent(StepStateType.Upkeep, _game.Alice));
        bear.Counters.Remove(CounterType.PlusOnePlusOne);
        _game.Services.Triggers.IsRegistered(trigger).Should().BeFalse();
        await _game.ResolveAsync();
        fired.Should().Be(1, "an ability that triggered is independent of the grant (CR 113.7a)");
    }

    [Fact]
    [Trait("Category", "Guard")]
    public void AGrantWhoseKeywordChangesItsOwnSelectorKeepsItsBearer()
    {
        using var scope = _game.Game.EnterScope();
        var bear = Place("Bear");
        _game.Services.Effects.Register(AbilityEffects.HasWhile(
            bear, !ObjectFilter.HasKeyword("Flying"), GrantedAbility.Keyword("Flying")));
        bear.Abilities.OfType<KeywordAbility>().Should().ContainSingle(a => a.Keyword == "Flying");
        bear.Counters.Add(CounterType.PlusOnePlusOne, 1);
        bear.Abilities.OfType<KeywordAbility>().Should().ContainSingle(a => a.Keyword == "Flying");
    }

    [Fact]
    [Trait("Category", "Guard")]
    public void CombatMembershipChangesTheGrantBeforeAnEventIsPublished()
    {
        var bear = Place("Bear");
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.HasWhile(bear, ObjectFilter.Attacking, Mana()));
        var combat = _game.Game.BeginCombat(_game.Alice);
        combat.PutAttacking(bear, Majik.Core.Combat.AttackTarget.Player(_game.Bob));
        bear.Abilities.OfType<ManaAbility>().Should().ContainSingle();
        _game.Game.EndCombat();
        bear.Abilities.OfType<ManaAbility>().Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGrantedDeathWatcherSeesEverySimultaneousDeparture(bool bearerAlsoLeaves)
    {
        using var scope = _game.Game.EnterScope();
        var bearer = Place("Bearer");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));
        var other = Place("Other");
        var fired = 0;
        var grant = GrantedAbility.Triggered("leaves", source => new TriggeredAbility(source, source.Controller!,
            Triggers.OnLeavesBattlefield((move, _) => ReferenceEquals(move.Card, other)),
            effects: [new Effect("leaves", () => fired++)]));
        _game.Services.Effects.Register(AbilityEffects.PermanentsHave(lord, ObjectFilter.Named("Bearer"), grant));
        using (_game.Services.Zones.Simultaneously())
        {
            foreach (var card in bearerAlsoLeaves ? new Permanent[] { lord, bearer, other } : [lord, other])
                _game.Services.Zones.MoveCard(card, card.Zone, Majik.Core.Zones.ZoneType.Graveyard);
        }
        await _game.ResolveAsync();
        fired.Should().Be(1, "the grant was active before the entire move (CR 603.10a)");
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task AGrantEndingWithTheMoveLooksBackOnlyForALeavesTrigger(bool watchesDeparture, int expected)
    {
        using var scope = _game.Game.EnterScope();
        var bearer = Place("Bearer");
        var grantor = _game.Place(_game.Alice, new Enchantment("Grantor", "{2}"));
        var other = Place("Other");
        var fired = 0;
        var grant = GrantedAbility.Triggered(watchesDeparture ? "dies" : "put into a graveyard from anywhere",
            source => new TriggeredAbility(source, source.Controller!,
                watchesDeparture
                    ? Triggers.OnLeavesBattlefield((move, _) => ReferenceEquals(move.Card, other)
                        && move.ToZone == Majik.Core.Zones.ZoneType.Graveyard)
                    : Triggers.OnPutIntoGraveyardFromAnywhere((move, _) => ReferenceEquals(move.Card, other)),
                effects: [new Effect("watch", () => fired++)]));
        new GrantAbilityToGroupLifecycle(grantor, _game.Services.Effects, _game.Services.EventBus,
            ObjectFilter.Any, grant, membershipProvider: () => [bearer]).Attach();
        bearer.Abilities.OfType<TriggeredAbility>().Should().ContainSingle();

        using (_game.Services.Zones.Simultaneously())
        {
            foreach (var permanent in new Permanent[] { grantor, other })
                _game.Services.Zones.MoveCard(permanent, permanent.Zone, Majik.Core.Zones.ZoneType.Graveyard);
        }
        await _game.ResolveAsync();
        fired.Should().Be(expected);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [Trait("Category", "Guard")]
    public async Task AGrantReturningWithAnotherPlayersDeathUsesTheSameTiming(bool watchesDeparture, int expected)
    {
        using var game = new TestGame(carol: new TestSeat());
        using var scope = game.Game.EnterScope();
        var grantor = game.Place(game.Alice, new Enchantment("Grantor", "{2}"));
        var bearer = game.Place(game.Bob, new Creature("Bearer", "{1}", 2, 2));
        var other = game.Place(game.Carol, new Creature("Other", "{1}", 2, 2));
        var controllers = new List<Majik.Core.Players.Player>();
        var grant = GrantedAbility.Triggered("watch", source => new TriggeredAbility(source, source.Controller!,
            watchesDeparture
                ? Triggers.OnLeavesBattlefield((move, _) => ReferenceEquals(move.Card, other))
                : Triggers.OnPutIntoGraveyardFromAnywhere((move, _) => ReferenceEquals(move.Card, other)),
            effects: [Effect.WithContext("watch", rc => controllers.Add(rc.You(source)))]));
        new GrantAbilityToGroupLifecycle(grantor, game.Services.Effects, game.Services.EventBus,
            ObjectFilter.Named("Bearer"), grant).Attach();
        var original = bearer.Abilities.OfType<TriggeredAbility>().Single();
        var zones = game.Services.Zones;
        zones.MoveCard(grantor, grantor.Zone, Majik.Core.Zones.ZoneType.Exile);
        game.Services.Triggers.IsRegistered(original).Should().BeFalse();
        using (zones.Simultaneously())
        {
            zones.MoveCard(other, other.Zone, Majik.Core.Zones.ZoneType.Graveyard);
            zones.MoveCard(grantor, grantor.Zone, Majik.Core.Zones.ZoneType.Battlefield);
        }
        await game.ResolveAsync();
        controllers.Should().Equal(Enumerable.Repeat(game.Bob, expected));
        bearer.Abilities.OfType<TriggeredAbility>().Single().Should().NotBeSameAs(original);
    }

    [Fact]
    [Trait("Category", "Guard")]
    public void EverySelectiveInvalidationUpdatesTheFirstAbilityListInBothDirections()
    {
        var bearer = Place("Bearer");
        var effects = _game.Services.Effects;
        // Use a group, so asking for the bearer's abilities cannot refresh
        // a self grant and hide a missing invalidation at the mutator.
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{1}"));
        foreach (var input in Enum.GetValues<GrantMutation>())
        {
            if (input is GrantMutation.None or GrantMutation.All) continue;
            (ObjectFilter Filter, Action Enter, Action Leave) mutation = input switch
            {
                GrantMutation.Counters => (ObjectFilter.HasCounters(),
                    () => bearer.Counters.Add(CounterType.Charge), () => bearer.Counters.Remove(CounterType.Charge)),
                GrantMutation.Keywords => (ObjectFilter.HasKeyword("Flying"),
                    () => bearer.Counters.Add(new CounterType("Flying")), () => bearer.Counters.Clear()),
                GrantMutation.Tapped => (ObjectFilter.Tapped, bearer.HoldTapped, bearer.ReverseTap),
                GrantMutation.SpellsCast => (!ObjectFilter.YouHaveCastNoSpellThisTurn,
                    _game.Alice.RecordSpellCast, _game.Alice.ResetTurnTrackers),
                _ => throw new InvalidOperationException($"Exercise the new grant input {input} at its mutator."),
            };
            var grant = AbilityEffects.PermanentsHave(lord, ObjectFilter.Named("Bearer") & mutation.Filter, Mana());
            effects.Register(grant);
            bearer.Abilities.OfType<ManaAbility>().Should().BeEmpty();
            mutation.Enter();
            bearer.Abilities.OfType<ManaAbility>().Should().ContainSingle(input.ToString());
            mutation.Leave();
            bearer.Abilities.OfType<ManaAbility>().Should().BeEmpty(input.ToString());
            effects.Unregister(grant);
        }
    }

    [Fact]
    [Trait("Category", "Guard")]
    public void ASpellChangesGroupMembershipThroughAnotherEffectsKeyword()
    {
        var bearer = Place("Bearer");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{1}"));
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.PermanentsHave(lord, ObjectFilter.HasKeyword("Flying"), Mana()));
        effects.Register(AbilityEffects.HasWhileYouHaveCastNoSpell(bearer, "Flying"));
        bearer.Abilities.OfType<ManaAbility>().Should().ContainSingle();
        _game.Alice.RecordSpellCast();
        bearer.Abilities.OfType<ManaAbility>().Should().BeEmpty();
        _game.Alice.ResetTurnTrackers();
        bearer.Abilities.OfType<ManaAbility>().Should().ContainSingle();
    }

    [Fact]
    [Trait("Category", "Guard")]
    public void KeywordCounterChangesReachDependentGrantsBeforeCounterObservers()
    {
        var bearer = Place("Bearer");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{1}"));
        _game.Services.Effects.Register(AbilityEffects.PermanentsHave(
            lord, ObjectFilter.HasKeyword("Flying"), Mana()));
        var observed = new List<bool>();
        bearer.Counters.OnMutated = () => observed.Add(bearer.Abilities.OfType<ManaAbility>().Any());
        bearer.Counters.Add(new CounterType("Flying"));
        bearer.Counters.Clear();
        observed.Should().Equal(true, false);
    }

    [Fact]
    [Trait("Category", "Guard")]
    public void FirstSpellAndTurnResetChangeAnUncastSpellGrantImmediately()
    {
        var bear = Place("Bear");
        _game.Services.Effects.Register(AbilityEffects.HasWhile(
            bear, ObjectFilter.YouHaveCastNoSpellThisTurn, Mana()));
        bear.Abilities.OfType<ManaAbility>().Should().ContainSingle();

        _game.Alice.RecordSpellCast();
        bear.Abilities.OfType<ManaAbility>().Should().BeEmpty();

        _game.Alice.ResetTurnTrackers();
        bear.Abilities.OfType<ManaAbility>().Should().ContainSingle();
    }

    [Fact]
    public void AnAnimatedLandGainsAndLosesTheArchangelsExaltedTrigger()
    {
        var land = (Permanent)_game.Place(_game.Alice, "Forest");
        _game.Place(_game.Alice, Majik.Core.CardData.Factories.SublimeArchangelFactory.Create(
            _game.Alice, _game.Services.Effects, _game.Services.Triggers, null));
        TypeEffects.RegisterLandAnimation(_game.Services.Effects, land, null, 2, 2, false, expiresAtEndOfTurn: true);
        var exalted = land.Abilities.OfType<TriggeredAbility>().Should().ContainSingle(t => t.KeywordName == "Exalted").Subject;
        _game.Services.Triggers.IsRegistered(exalted).Should().BeTrue();

        _game.Services.Effects.ExpireEndOfTurn();
        _game.Services.Triggers.IsRegistered(exalted).Should().BeFalse();
        land.Abilities.Should().NotContain(exalted);
    }

    [Fact]
    public void TransformingChangesWhatAStaticGrantAffectsOnTheFirstRead_CR611_3a()
    {
        using var scope = _game.Game.EnterScope();
        var delver = (Permanent)_game.Place(_game.Alice, "Delver of Secrets // Insectile Aberration");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.PermanentsHave(
            lord, ObjectFilter.Is(CardSubtype.Wizard), GrantedAbility.Keyword("Haste")));
        delver.HasEffectiveKeyword("Haste").Should().BeTrue();

        delver.MdfcState!.Transform();
        delver.HasEffectiveKeyword("Haste").Should().BeFalse();
        delver.MdfcState.Transform();
        delver.HasEffectiveKeyword("Haste").Should().BeTrue();
    }

    [Fact]
    public void EveryGrant_GivesTheSameKeywordsInTheViewAsInTheGame_AndTheViewHoldsTheOtherAbilities()
    {
        var bear = Place("Bear");
        var elf = Place("Elf", CardSubtype.Elf);
        var sword = _game.Place(_game.Alice, new Artifact("Sword", "{3}"));
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));
        var tutor = Place("Tutor");
        sword.AttachTo(bear);
        elf.Counters.Add(CounterType.PlusOnePlusOne, 1);
        tutor.Counters.Add(CounterType.Level, 2);

        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.AttachedHas(sword, GrantedAbility.Keyword("Haste")));
        effects.Register(AbilityEffects.AttachedHas(sword, GrantedAbility.Protection("red")));
        effects.Register(AbilityEffects.PermanentsHave(
            lord, ObjectFilter.Is(CardSubtype.Elf) & ObjectFilter.HasCounters(CounterType.PlusOnePlusOne),
            GrantedAbility.Keyword("Ward", 1)));
        effects.Register(AbilityEffects.PermanentsHave(
            lord, ObjectFilter.HasCounters(), Mana()));
        effects.Register(AbilityEffects.HasWhile(
            tutor, ObjectFilter.SourceHasCounters(CounterType.Level, 1, 4), Upkeep(static () => { })));
        effects.Register(AbilityEffects.Gains(bear, GrantedAbility.Keyword("Trample")));
        effects.SyncAbilityGrants();

        Compare(bear, ["Haste", "Trample"], new AbilityDef.Other("protection from red"));
        Compare(elf, ["Ward"], new AbilityDef.Activated("mana"));
        Compare(tutor, [], new AbilityDef.Triggered("upkeep"), new AbilityDef.Activated("mana"));
        elf.Abilities.OfType<ManaAbility>().Should().ContainSingle()
            .Which.Source.Should().BeSameAs(elf, "the granted ability is the bearer's (CR 113.7)");
        tutor.Abilities.OfType<TriggeredAbility>().Should().ContainSingle();
        effects.EffectiveKeywords(elf).Should().Contain("Ward");
    }

    [Fact]
    public void Rule613_7_ARemovalTakesAnEarlierGrant_AndALaterOneStays()
    {
        var bear = Place("Bear");

        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.Gains(bear, Mana()));
        effects.Register(AbilityEffects.LoseAllUntilEndOfTurn(bear));
        effects.SyncAbilityGrants();
        Compare(bear, []);
        bear.Abilities.OfType<ManaAbility>().Should().BeEmpty();

        effects.Register(AbilityEffects.Gains(bear, Upkeep(static () => { })));
        effects.SyncAbilityGrants();

        Compare(bear, [], new AbilityDef.Triggered("upkeep"));
        bear.Abilities.OfType<TriggeredAbility>().Should().ContainSingle();
        bear.Abilities.OfType<ManaAbility>().Should().BeEmpty();
    }

    /// <summary>CR 603.2 — a granted triggered ability triggers, and its controller is the
    /// bearer's, not the controller of what grants it.</summary>
    [Fact]
    public async Task AGrantedTrigger_Fires_ForTheBearersController()
    {
        var theirs = _game.Place(_game.Bob, new Creature("Their Bear", "{1}{G}", 2, 2));
        var aura = _game.Place(_game.Alice, new Enchantment("Aura", "{1}"));
        aura.AttachTo(theirs);
        var fired = 0;
        _game.SetTurn(_game.Bob);

        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.AttachedHas(aura, Upkeep(() => fired++)));
        effects.SyncAbilityGrants();

        theirs.Abilities.OfType<TriggeredAbility>().Single().Controller.Should().BeSameAs(_game.Bob);
        await _game.BeginStepAsync(StepStateType.Upkeep);
        await _game.ResolveAsync();

        fired.Should().Be(1);
    }

    [Fact]
    public void ASimulatedCopy_HasTheGrant_BoundToItsOwnBearers()
    {
        var bear = Place("Bear");
        var lord = _game.Place(_game.Alice, new Enchantment("Lord", "{2}"));

        using var scope = _game.Game.EnterScope();
        var effects = _game.Services.Effects;
        effects.Register(AbilityEffects.PermanentsHave(lord, ObjectFilter.Is(CardType.Creature), Mana()));
        effects.Register(AbilityEffects.Gains(bear, Upkeep(static () => { })));
        effects.SyncAbilityGrants();

        var copy = GameStateCloner.Clone([_game.Alice, _game.Bob]);

        var copied = (Creature)copy.CardMap[bear.InstanceId];
        var copiedEffects = copied.ActiveEffects!;
        copiedEffects.SyncAbilityGrants();
        copied.Abilities.OfType<ManaAbility>().Should().ContainSingle("the grant is not made twice")
            .Which.Source.Should().BeSameAs(copied);
        copied.Abilities.OfType<TriggeredAbility>().Should().ContainSingle()
            .Which.Source.Should().BeSameAs(copied);

        copiedEffects.Register(AbilityEffects.LoseAll(copied));
        copiedEffects.SyncAbilityGrants();

        copied.Abilities.Where(a => a is ManaAbility or TriggeredAbility).Should().BeEmpty("the copy's grants end in the copy");
        bear.Abilities.OfType<ManaAbility>().Should().ContainSingle("the live game is untouched");
    }

    private static GrantedAbility Mana() => GrantedAbility.Activated("mana", static bearer =>
        new ManaAbility(bearer, bearer.Controller!, Majik.Core.ValueObjects.ManaCost.Parse("{G}")));

    private static GrantedAbility Upkeep(Action resolve) => GrantedAbility.Triggered("upkeep", bearer =>
        new TriggeredAbility(
            source: bearer,
            controller: bearer.Controller!,
            condition: Majik.Core.Abilities.Triggers.OnStepBegin(bearer.Controller!, StepStateType.Upkeep),
            effects: [new Effect("upkeep", resolve)]));

    private void Compare(Permanent permanent, string[] keywords, params AbilityDef[] others)
    {
        var view = LegacyBoard.Capture(_game.Game).Compute();
        view[permanent.Ref].Keywords.Should().BeEquivalentTo(keywords, $"the view's keywords of {permanent.Name}");
        view[permanent.Ref].Abilities.Select(a => a.Def).Where(d => d is not (AbilityDef.Keyword or AbilityDef.Static))
            .ToHashSet().SetEquals(others).Should().BeTrue($"the view holds the granted abilities of {permanent.Name}");
        _game.Services.Effects.EffectiveKeywords(permanent)
            .Should().BeEquivalentTo(keywords, $"the game's keywords of {permanent.Name}");
    }

    private Creature Place(string name, params CardSubtype[] subtypes) =>
        _game.Place(_game.Alice, new Creature(name, "{1}{G}", 2, 2, subtypes: subtypes));
}
