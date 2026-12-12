using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Simulation;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>CR 101.1, 509.1a, 611.2–3 and 613.11.</summary>
[Trait("Category", "Guard")]
public sealed class BlockingCapacityTests : IDisposable
{
    private static readonly ObjectFilter Creature = ObjectFilter.Is(CardType.Creature);
    private static readonly Selector YourCreatures = Selector.Permanents(Creature & ObjectFilter.YouControl);
    private readonly TestGame _game = new(carol: new());
    private ContinuousEffectsService Effects => _game.Services.Effects;

    public void Dispose() => _game.Dispose();

    [Fact]
    public async Task TwoResolvedActivationsAddAndExpireAtCleanup()
    {
        var guard = Bear(_game.Alice);
        var source = Bear(_game.Alice);
        var ability = new ActivatedAbility(source, _game.Alice,
            effects: [Fx.Inline("block one more this turn", () =>
                Effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, 1)))]);
        source.AddAbility(ability);
        _game.SetTurn(_game.Alice);
        Effects.BlockingCapacity(guard).Should().Be(1L);

        (await _game.ActivateAsync(_game.Alice, ability)).Should().BeTrue();
        (await _game.ActivateAsync(_game.Alice, ability)).Should().BeTrue();
        _game.Leave(source, ZoneType.Graveyard);
        await _game.ResolveAsync();
        Effects.Register(AbilityEffects.LoseAll(guard));
        Effects.BlockingCapacity(guard).Should().Be(3L);

        _game.Place(_game.Alice, "Forest", ZoneType.Library);
        await _game.RunTurnAsync(_game.Alice);
        Effects.BlockingCapacity(guard).Should().Be(1L);
    }

    [Fact]
    public async Task UnlimitedOutranksFiniteAndTheResolvedGrantTracksTheIncarnation()
    {
        var guard = Put(_game.Alice, CardDefinition.Creature("Fixture Guard", "{1}", 2, 2)
            .WithAbility(RuleEffects.AdditionalBlocks(Selector.Source, 99)));
        Effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, 2));
        Effects.BlockingCapacity(guard).Should().Be(102L);
        Effects.Register(RuleEffects.UnlimitedBlocksThisTurn(guard));
        Effects.BlockingCapacity(guard).Should().BeNull();
        Effects.RegisteredEffects.Should().OnlyContain(effect => effect.Layer == Layer.Rules && !effect.ChangesCharacteristics);
        Effects.Register(ControlEffects.Gain(guard, _game.Bob));
        Effects.BlockingCapacity(guard).Should().BeNull();

        _game.Leave(guard, ZoneType.Exile);
        await _game.Services.Zones.MoveCardAsync(guard, ZoneType.Exile, ZoneType.Battlefield,
            ResolutionContext.For(_game.Alice, null, null, chosenTargets: null), _game.Alice);
        Effects.BlockingCapacity(guard).Should().Be(100L);
    }

    [Fact]
    public void StaticSourcesStackAndFollowTheirControllerAndOwnAbility()
    {
        var bob = Bear(_game.Bob);
        var carol = Bear(_game.Carol);
        var frame = RuleEffects.AdditionalBlocks(YourCreatures, 1);
        var first = Put(_game.Bob, CardDefinition.Enchantment("Fixture First", "{1}").WithAbility(frame));
        var second = Put(_game.Bob, CardDefinition.Enchantment("Fixture Second", "{1}").WithAbility(frame));

        Effects.BlockingCapacity(bob).Should().Be(3L);
        Effects.Register(AbilityEffects.LoseAll(bob));
        Effects.Register(ControlEffects.Gain(first, _game.Carol));
        Effects.BlockingCapacity(bob).Should().Be(2L);
        Effects.BlockingCapacity(carol).Should().Be(2L);

        var removal = AbilityEffects.LoseAll(first);
        Effects.Register(removal);
        Effects.BlockingCapacity(carol).Should().Be(1L);
        Effects.Unregister(removal);
        Effects.BlockingCapacity(carol).Should().Be(2L);
        _game.Leave(second, ZoneType.Graveyard);
        Effects.BlockingCapacity(bob).Should().Be(1L);
    }

    [Fact]
    public void SelectorsReadLiveCountersMonstrousStatusAndEffectiveType()
    {
        var guard = Put(_game.Alice, CardDefinition.Artifact("Fixture Statue", "{1}")
            .WithAbility(RuleEffects.AdditionalBlocks(Selector.SourceMatching(Creature & ObjectFilter.Monstrous), 2)));
        var counted = Selector.Permanents(Creature & ObjectFilter.YouControl
            & ObjectFilter.HasCounters(CounterType.PlusOnePlusOne));
        Put(_game.Alice, CardDefinition.Enchantment("Fixture Count", "{1}")
            .WithAbility(RuleEffects.AdditionalBlocks(counted, 1)));
        guard.Counters.Add(CounterType.PlusOnePlusOne);
        Effects.BlockingCapacity(guard).Should().Be(1L);

        Effects.Register(TypeEffects.AddType(guard, CardType.Creature));
        Effects.BlockingCapacity(guard).Should().Be(2L);
        guard.IsMonstrous = true;
        Effects.BlockingCapacity(guard).Should().Be(4L);
        guard.Counters.Remove(CounterType.PlusOnePlusOne);
        Effects.BlockingCapacity(guard).Should().Be(3L);
    }

    [Fact]
    public void AttachmentSelectorAndEquipmentAmountUseTheCurrentHosts()
    {
        var attachedEquipment = Selector.Permanents(ObjectFilter.Is(CardSubtype.Equipment) & ObjectFilter.AttachedToSource);
        var guard = Put(_game.Alice, CardDefinition.Creature("Fixture Guard", "{1}", 2, 2)
            .WithAbility(RuleEffects.AdditionalBlocks(Selector.Source, Quantity.Count(attachedEquipment))));
        var other = Bear(_game.Bob);
        var gear = Put(_game.Alice, CardDefinition.Artifact("Fixture Gear", "{1}").WithSubtype(CardSubtype.Equipment));
        var second = Put(_game.Bob, CardDefinition.Artifact("Fixture Second Gear", "{1}").WithSubtype(CardSubtype.Equipment));
        var aura = Put(_game.Alice, CardDefinition.Enchantment("Fixture Aura", "{1}").WithSubtype(CardSubtype.Aura)
            .WithAbility(RuleEffects.UnlimitedBlocks(Selector.AttachedToMatching(Creature))));
        gear.AttachTo(guard);
        second.AttachTo(guard);
        aura.AttachTo(guard);
        Effects.BlockingCapacity(guard).Should().BeNull();

        aura.AttachTo(other);
        Effects.BlockingCapacity(guard).Should().Be(3L);
        Effects.BlockingCapacity(other).Should().BeNull();
        gear.AttachTo(other);
        Effects.BlockingCapacity(guard).Should().Be(2L);
    }

    [Fact]
    public void PrintedPermissionFollowsTheFaceAndItsExactAbility()
    {
        var front = Face("Fixture Front", "{1}", RuleEffects.AdditionalBlocks(Selector.Source, 1));
        var back = Face("Fixture Back", "", RuleEffects.AdditionalBlocks(Selector.Source, 2));
        var source = Put(_game.Alice, new CardDefinition("Fixture Front // Fixture Back", Layout.Transform, Seq.Of(front, back)));
        Effects.BlockingCapacity(source).Should().Be(2L);

        var fork = GameStateCloner.Clone(_game.Players);
        using (fork.Players[0].Game!.EnterScope())
        {
            var other = (Permanent)fork.CardMap[source.InstanceId];
            Transforming.Transform(ResolutionContext.For(fork.Players[0], null, null, chosenTargets: null), other).Should().BeTrue();
            fork.Effects!.BlockingCapacity(other).Should().Be(3L);
        }
        Effects.BlockingCapacity(source).Should().Be(2L);
        Transforming.Transform(ResolutionContext.For(_game.Alice, null, null, chosenTargets: null), source).Should().BeTrue();
        Effects.BlockingCapacity(source).Should().Be(3L);
        source.RemoveAbility(source.Abilities.Single()).Should().BeTrue();
        Effects.BlockingCapacity(source).Should().Be(1L);
    }

    [Fact]
    public void AGameForkRebindsStaticSourcesAttachmentsSeatsAndTheTemporaryTarget()
    {
        var alice = Bear(_game.Alice);
        var bob = Bear(_game.Bob);
        var source = Put(_game.Alice, CardDefinition.Enchantment("Fixture Source", "{1}")
            .WithAbility(RuleEffects.AdditionalBlocks(YourCreatures, 1)));
        var gear = Put(_game.Alice, CardDefinition.Artifact("Fixture Gear", "{1}").WithSubtype(CardSubtype.Equipment)
            .WithAbility(RuleEffects.AdditionalBlocks(Selector.AttachedTo, 2)));
        gear.AttachTo(alice);
        Effects.Register(RuleEffects.AdditionalBlocksThisTurn(alice, 4));
        var fork = GameStateCloner.Clone(_game.Players);
        var forkAlice = (Permanent)fork.CardMap[alice.InstanceId];
        var forkBob = (Permanent)fork.CardMap[bob.InstanceId];
        var forkSource = (Permanent)fork.CardMap[source.InstanceId];
        var forkGear = (Permanent)fork.CardMap[gear.InstanceId];
        var forkEffects = fork.Effects!;
        using (fork.Players[0].Game!.EnterScope())
        {
            forkEffects.BlockingCapacity(forkAlice).Should().Be(8L);
            forkEffects.Register(ControlEffects.Gain(forkSource, fork.PlayerMap[_game.Bob]));
            forkGear.AttachTo(forkBob);
            forkEffects.BlockingCapacity(forkBob).Should().Be(4L);
            forkSource.RemoveAbility(forkSource.Abilities.Single());
            forkEffects.BlockingCapacity(forkBob).Should().Be(3L);
            forkEffects.BlockingCapacity(forkAlice).Should().Be(5L);
            forkEffects.ExpireEndOfTurn();
            forkEffects.BlockingCapacity(forkAlice).Should().Be(1L);
        }

        Effects.BlockingCapacity(alice).Should().Be(8L);
        Effects.BlockingCapacity(bob).Should().Be(1L);
    }

    [Fact]
    public void FiniteAdditionsDoNotOverflowOrTurnIntoRestrictions()
    {
        var guard = Bear(_game.Bob);
        Effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, -1));
        Effects.BlockingCapacity(guard).Should().Be(1L);
        Effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, int.MaxValue));
        Effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, int.MaxValue));
        Effects.BlockingCapacity(guard).Should().Be(1L + 2L * int.MaxValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryQueriesAllocateNothing(bool unrelatedEffects)
    {
        var guard = Bear(_game.Bob);
        var effects = Effects;
        if (unrelatedEffects)
        {
            effects.Register(RuleEffects.Cant(CombatRestriction.CannotBlock, guard));
            effects.Register(AbilityEffects.LoseAll(guard));
        }
        effects.BlockingCapacity(guard).Should().Be(1L);
        long? sum = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; ++i) sum += effects.BlockingCapacity(guard);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        sum.Should().Be(1000L);
        bytes.Should().Be(0);
    }

    [Fact]
    public void UnlimitedCapacityDoesNotLiftARestriction()
    {
        var guard = Bear(_game.Bob);
        var effects = Effects;
        effects.Register(RuleEffects.Cant(CombatRestriction.CannotBlock, guard));
        effects.Register(RuleEffects.UnlimitedBlocksThisTurn(guard));
        effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, 1));
        effects.BlockingCapacity(guard).Should().BeNull();
        effects.HasRestriction(guard, CombatRestriction.CannotBlock).Should().BeTrue();
        BlockLegality.CanBlock(guard, Bear(_game.Alice), out _).Should().BeFalse();
    }

    [Fact]
    public void UnlimitedCapacityDoesNotCreateOrWaiveARequirement()
    {
        var guard = Bear(_game.Bob);
        var creature = Bear(_game.Alice);
        var request = new BlockRequest(_game.Bob, [creature], [guard], Effects);
        Effects.Register(RuleEffects.UnlimitedBlocksThisTurn(guard));
        request.RequirementsToObey.Should().Be(0);
        creature.AddAbility(new KeywordAbility("MustBeBlockedByAllAble", creature, _game.Alice));
        request.RequirementsToObey.Should().Be(1);
        Effects.Register(RuleEffects.Cant(CombatRestriction.CannotBlock, guard));
        request.RequirementsToObey.Should().Be(0);
    }

    [Fact]
    public void CopyGetsOnlyThePrintedPermissionAndLosesItWhenTheCopyEnds()
    {
        var knight = Put(_game.Alice, CardDefinition.Creature("Fixture Knight", "{1}", 2, 2)
            .WithAbility(RuleEffects.AdditionalBlocks(Selector.Source, 1)));
        var copy = Put(_game.Bob, CardDefinition.Creature("Fixture Spider", "{1}", 1, 3)
            .WithAbility(RuleEffects.AdditionalBlocks(Selector.Source, 7)));
        Effects.BlockingCapacity(copy).Should().Be(8L);
        Effects.Register(RuleEffects.UnlimitedBlocksThisTurn(knight));
        CopyEffects.RegisterCopy(Effects, copy, knight, expiresAtEndOfTurn: true);
        Effects.BlockingCapacity(knight).Should().BeNull();
        Effects.BlockingCapacity(copy).Should().Be(2L, "CR 707.2");
        _game.Leave(knight, ZoneType.Exile);

        var fork = GameStateCloner.Clone(_game.Players);
        using (fork.Players[0].Game!.EnterScope())
        {
            var other = (Permanent)fork.CardMap[copy.InstanceId];
            fork.Effects!.BlockingCapacity(other).Should().Be(2L);
            fork.Effects.ExpireEndOfTurn();
            fork.Effects.BlockingCapacity(other).Should().Be(8L);
        }
        Effects.BlockingCapacity(copy).Should().Be(2L);
        Effects.ExpireEndOfTurn();
        Effects.BlockingCapacity(copy).Should().Be(8L);
    }

    [Fact]
    public async Task ConcessionInCombatRemovesTheDepartingOwnersStaticGrantOnly()
    {
        var guard = Bear(_game.Bob);
        var source = Put(_game.Carol, CardDefinition.Enchantment("Fixture Grant", "{1}")
            .WithAbility(RuleEffects.AdditionalBlocks(YourCreatures, 1)));
        Effects.Register(ControlEffects.Gain(source, _game.Bob));
        Effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, 2));
        LiveAttack.Declare(_game.Alice, _game.Bob, Bear(_game.Alice));
        LiveAttack.Declare(_game.Alice, _game.Carol, Bear(_game.Alice));
        Effects.BlockingCapacity(guard).Should().Be(4L);

        var conceded = _game.Game.ConcedeWhenNextChecked(_game.Carol);
        await _game.ResolveAsync();
        conceded.IsCompletedSuccessfully.Should().BeTrue();
        source.HasLeftTheGame.Should().BeTrue("CR 800.4a");
        Effects.BlockingCapacity(guard).Should().Be(3L);
    }

    [Fact]
    public async Task ReturnedSourceRegistersOnceAndAForkDoesNotReviveTheOldGrant()
    {
        var guard = Put(_game.Alice, CardDefinition.Creature("Fixture Guard", "{1}", 2, 2)
            .WithAbility(RuleEffects.AdditionalBlocks(YourCreatures, 1)));
        var other = Bear(_game.Alice);
        Effects.Register(RuleEffects.AdditionalBlocksThisTurn(guard, 7));
        Effects.BlockingCapacity(guard).Should().Be(9L);
        _game.Leave(guard, ZoneType.Exile);
        Effects.BlockingCapacity(other).Should().Be(1L);
        await _game.Services.Zones.MoveCardAsync(guard, ZoneType.Exile, ZoneType.Battlefield,
            ResolutionContext.For(_game.Alice, null, null, chosenTargets: null), _game.Alice);
        Effects.BlockingCapacity(other).Should().Be(2L);
        Effects.BlockingCapacity(guard).Should().Be(2L);
        var fork = GameStateCloner.Clone(_game.Players);
        var game = fork.Players[0].Game!;
        using (game.EnterScope())
        {
            var source = (Permanent)fork.CardMap[guard.InstanceId];
            var recipient = (Permanent)fork.CardMap[other.InstanceId];
            fork.Effects!.BlockingCapacity(source).Should().Be(2L, "CR 400.7");
            game.Services.Zones.MoveCard(source, ZoneType.Battlefield, ZoneType.Exile);
            fork.Effects.BlockingCapacity(recipient).Should().Be(1L);
            fork.Effects.Prune();
            game.Services.Zones.MoveCard(source, ZoneType.Exile, ZoneType.Battlefield);
            fork.Effects.BlockingCapacity(recipient).Should().Be(2L);
        }
        Effects.BlockingCapacity(other).Should().Be(2L);
    }

    private Creature Bear(Player player) => _game.Place(player, new Creature("Fixture Bear", "{1}", 2, 2));

    private Permanent Put(Player player, CardDefinition definition) =>
        _game.Place(player, (Permanent)DefinitionBuild.Build(definition, player));

    private static FaceDef Face(string name, string cost, AbilityDef ability) =>
        new(new PrintedFace(name, cost, Seq.Of(CardType.Creature),
            Seq<CardSubtype>.Empty, Seq<CardSupertype>.Empty, 2, 2), Seq.Of(ability));
}
