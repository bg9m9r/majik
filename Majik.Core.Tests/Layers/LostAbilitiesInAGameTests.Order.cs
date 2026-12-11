using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Targeting;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>#5543: the order of effects that take abilities (CR 613.6-613.8), and which object they follow (CR 400.7).</summary>
public sealed partial class LostAbilitiesInAGameTests
{
    private static readonly ObjectFilter Creatures = ObjectFilter.Is(CardType.Creature);
    private static readonly ObjectFilter OtherCreatures = Creatures & ObjectFilter.Other;

    private static ContinuousEffect Strips(TestGame game, Permanent source, ObjectFilter which)
    {
        var effect = AbilityEffects.PermanentsLoseAll(source, which);
        using (game.Game.EnterScope()) game.Services.Effects.Register(effect);
        return effect;
    }

    /// <summary>CR 613.8a: whether the effect of a static ability exists depends on the effect that takes the ability.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStaticRemovalStops_WhenItsSourceLosesItsAbilities(bool removedFirst)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var source = await Enter(game, "Grizzly Bears", copy: false);
        var warden = await Enter(game, "Soul Warden", copy: false);
        var effect = removedFirst ? Lose(game, source) : null;
        Strips(game, source, OtherCreatures);
        if (!removedFirst)
        {
            warden.Abilities.Should().BeEmpty();
            effect = Lose(game, source);
        }

        warden.Abilities.Should().NotBeEmpty();
        End(game, effect!);
        warden.Abilities.Should().BeEmpty();
    }

    /// <summary>CR 613.6: an effect that takes its own source's abilities goes on (Humility made a creature).</summary>
    [Fact]
    public async Task AStaticRemovalThatTakesItsOwnAbilityGoesOn()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var source = await Enter(game, "Llanowar Elves", copy: false);
        var warden = await Enter(game, "Soul Warden", copy: false);
        Strips(game, source, Creatures);

        source.Abilities.Should().BeEmpty();
        warden.Abilities.Should().BeEmpty();
    }

    /// <summary>CR 613.8b: two that would each take the other's ability are a loop, so the earlier one applies.</summary>
    [Fact]
    public async Task OfTwoThatTakeEachOthersAbility_TheEarlierApplies()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var first = await Enter(game, "Llanowar Elves", copy: false);
        var second = await Enter(game, "Llanowar Elves", copy: false);
        Strips(game, second, OtherCreatures);
        Strips(game, first, OtherCreatures);

        first.Abilities.Should().NotBeEmpty();
        second.Abilities.Should().BeEmpty();
    }

    [Fact]
    public async Task ARemovalTakenByARemovalThatIsItselfTakenStillApplies()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var a = await Enter(game, "Llanowar Elves", copy: false);
        var b = await Enter(game, "Elvish Mystic", copy: false);
        var c = await Enter(game, "Soul Warden", copy: false);
        using (game.Game.EnterScope())
        {
            Majik.Core.Services.CountersService.Add(b, CounterType.Charge, 1);
            Majik.Core.Services.CountersService.Add(c, CounterType.PlusOnePlusOne, 1);
        }
        Strips(game, b, ObjectFilter.HasCounters(CounterType.PlusOnePlusOne));
        c.Abilities.Should().BeEmpty();
        Strips(game, a, ObjectFilter.HasCounters(CounterType.Charge));
        c.Abilities.Should().NotBeEmpty("b has lost the ability that took c's");
        Lose(game, a);

        b.Abilities.Should().NotBeEmpty();
        c.Abilities.Should().BeEmpty("nothing takes b's ability now");
    }

    /// <summary>CR 613.1d: a card printed as a creature that is none now keeps its abilities.</summary>
    [Fact]
    public async Task AGroupOfCreatures_LeavesOutACardThatIsNoCreatureNow()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var source = await Enter(game, "Glorious Anthem", copy: false);
        var warden = await Enter(game, "Soul Warden", copy: false);
        var vehicle = await Enter(game, "Smuggler's Copter", copy: false);
        Strips(game, source, Creatures);
        warden.Abilities.Should().BeEmpty();
        vehicle.Abilities.Should().NotBeEmpty();

        using (game.Game.EnterScope())
            game.Services.Effects.Register(TypeEffects.NotACreature(warden));
        warden.IsEffectivelyCreature().Should().BeFalse();
        warden.Abilities.Should().NotBeEmpty();
    }

    /// <summary>CR 122.1b, 613.7: a keyword counter gives its keyword in the same layer, as of when it was put there.</summary>
    [Fact]
    public async Task AKeywordCounterPutThereEarlierIsLost_AndOneLaterStays()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var early = await Enter(game, "Grizzly Bears", copy: false);
        var late = await Enter(game, "Grizzly Bears", copy: false);
        using (game.Game.EnterScope()) Majik.Core.Services.CountersService.Add(early, new CounterType("Flying"), 1);
        Lose(game, early);
        Lose(game, late);
        using (game.Game.EnterScope()) Majik.Core.Services.CountersService.Add(late, new CounterType("Flying"), 1);

        early.HasEffectiveKeyword("Flying").Should().BeFalse();
        late.HasEffectiveKeyword("Flying").Should().BeTrue();
    }

    /// <summary>CR 613.4a: with its ability gone the * is 0.</summary>
    [Fact]
    public async Task ACharacteristicDefiningAbilityIsLost()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        game.Place(game.Alice, "Lightning Bolt", ZoneType.Graveyard);
        game.Place(game.Alice, "Forest", ZoneType.Graveyard);
        var goyf = (Creature)await Enter(game, "Tarmogoyf", copy: false);
        (goyf.GetPower(), goyf.GetToughness()).Should().Be((2, 3));
        var loses = Lose(game, goyf);
        (goyf.GetPower(), goyf.GetToughness()).Should().Be((0, 1));
        End(game, loses);
        (goyf.GetPower(), goyf.GetToughness()).Should().Be((2, 3));
    }

    /// <summary>CR 613.6, 702.73a, 702.114a: types and colors are set in layers 4 and 5, before abilities go.</summary>
    [Fact]
    public async Task ChangelingAndDevoidKeepWhatTheySetBefore()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var changeling = await Enter(game, "Unsettled Mariner", copy: false);
        var devoid = await Enter(game, "Eldrazi Obligator", copy: false);
        Lose(game, changeling);
        Lose(game, devoid);

        changeling.Abilities.Should().BeEmpty();
        CurrentTypes.HasSubtype(changeling, CardSubtype.Merfolk).Should().BeTrue();
        CurrentTypes.HasSubtype(changeling, CardSubtype.Goblin).Should().BeTrue();
        game.Services.Effects.EffectiveColors(devoid).Should().BeEmpty();
        devoid.HasEffectiveKeyword("Haste").Should().BeFalse();
    }

    /// <summary>CR 613.6: an effect that began in layer 4 goes on after its source's ability went (Magus of the Moon).</summary>
    [Fact]
    public async Task AnEffectThatBeganInAnEarlierLayerGoesOn()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var source = await Enter(game, "Grizzly Bears", copy: false);
        var shores = await Enter(game, "Darkslick Shores", copy: false);
        using (game.Game.EnterScope())
            LandTypeSetting.Apply(source, game.Services.Effects, ObjectFilter.Is(CardType.Land), new HashSet<CardSubtype> { CardSubtype.Mountain });
        Lose(game, source);

        CurrentTypes.HasSubtype(shores, CardSubtype.Mountain).Should().BeTrue();
        Mana(game, shores).Should().ContainSingle();
    }

    [Fact]
    public async Task APermanentThatTransformsWhileItHasNoAbilitiesHasNoneOnItsOtherFace()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var adept = await Enter(game, DefinedCreature, copy: false);
        var loses = Lose(game, adept);
        using (game.Game.EnterScope()) adept.MdfcState!.Transform();
        adept.Name.Should().StartWith("Master");
        adept.Abilities.Should().BeEmpty();
        Mana(game, adept).Should().BeEmpty();
        End(game, loses);
        adept.Abilities.Should().HaveCount(2);
    }

    /// <summary>CR 400.7: the permanent that returns is a new object.</summary>
    [Fact]
    public async Task APermanentThatLeavesAndReturnsHasItsAbilities()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var warden = await Enter(game, "Soul Warden", copy: false);
        Lose(game, warden);
        game.Leave(warden, ZoneType.Exile);
        await game.EnterAsync(game.Alice, warden);
        warden.Abilities.Should().NotBeEmpty();
    }

    /// <summary>CR 603.10a: both as they last were together, the Tidebinder's effect still on.</summary>
    [Fact]
    public async Task ARemovalThatEndsAsThePermanentDies_StillCounts()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var traveler = await Enter(game, "Doomed Traveler", copy: false);
        var keeper = await Enter(game, "Grizzly Bears", copy: false);
        using (game.Game.EnterScope())
            game.Services.Effects.Register(AbilityEffects.LoseAllWhileRemains(traveler, keeper));
        var triggered = game.Record<Majik.Core.Domain.DomainEvents.TriggeredAbilityTriggeredEvent>();
        using (game.Game.EnterScope())
        {
            traveler.MarkDamage(5);
            keeper.MarkDamage(5);
        }
        game.CheckStateBasedActions();
        await game.ResolveAsync();
        traveler.Zone.Should().Be(ZoneType.Graveyard);
        keeper.Zone.Should().Be(ZoneType.Graveyard);
        triggered.Should().BeEmpty();
    }

    // ---- Tishana's Tidebinder: which object, and for how long

    private static async Task<Permanent> TidebinderOn(TestGame game, object onStack)
    {
        var tidebinder = (Permanent)game.Place(game.Alice, "Tishana's Tidebinder", ZoneType.Hand);
        game.AddMana(game.Alice, "2U");
        (await game.CastAsync(game.Alice, tidebinder, onStack)).Should().BeTrue();
        await game.ResolveAsync();
        return tidebinder;
    }

    /// <summary>CR 400.7: "that permanent" is the one whose ability it was, not the card back as a new object.</summary>
    [Fact]
    public async Task TheTidebinderLeavesAPermanentAloneThatLeftAndReturned()
    {
        using var game = new TestGame();
        game.SetTurn(game.Bob);
        var top = await Enter(game, "Sensei's Divining Top", copy: false, game.Bob);
        game.AddMana(game.Bob, "1");
        (await game.ActivateAsync(game.Bob, top.Abilities.OfType<ActivatedAbility>().First())).Should().BeTrue();
        var onStack = game.Services.Stack.Top!;
        game.Leave(top, ZoneType.Exile);
        game.Enter(game.Bob, top);
        await TidebinderOn(game, onStack);

        game.Services.Stack.IsEmpty.Should().BeTrue();
        top.Abilities.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheTidebinderStopsATrigger_AndTakesTheAbilitiesOfItsSource(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Bob);
        var warden = await Enter(game, "Soul Warden", copy, game.Bob);
        var life = game.Bob.LifeTotal;
        await game.EnterAsync(game.Bob, "Ornithopter");
        using (game.Game.EnterScope()) game.Services.Triggers.PutPendingTriggersOnStack(game.Bob);
        var onStack = game.Services.Stack.Top!;
        var tidebinder = await TidebinderOn(game, onStack);

        game.Bob.LifeTotal.Should().Be(life + 1, "its first trigger was countered, and the one for the Tidebinder was on the stack by then");
        warden.Abilities.Should().BeEmpty();
        game.Leave(tidebinder, ZoneType.Exile);
        warden.Abilities.Should().NotBeEmpty();
        game.Enter(game.Alice, tidebinder);
        warden.Abilities.Should().NotBeEmpty("the Tidebinder that is back is another object");
    }

    [Fact]
    public async Task TheTidebinderStopsALoyaltyAbility_AndThePlaneswalkerHasNone()
    {
        using var game = new TestGame();
        game.SetTurn(game.Bob);
        var teferi = await Enter(game, "Teferi, Hero of Dominaria", copy: false, game.Bob);
        var plus = teferi.Abilities.OfType<LoyaltyAbility>().First();
        (await game.ActAsync(game.Bob, new Majik.Core.Players.Agents.PriorityAction.ActivateLoyaltyAbility(plus, []))).Should().BeTrue();
        var hand = game.Bob.Zones.Hand.Count;
        await TidebinderOn(game, game.Services.Stack.Top!);

        game.Bob.Zones.Hand.Count.Should().Be(hand, "the ability was countered");
        teferi.Abilities.Should().BeEmpty();
        teferi.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>The bot's copy of the game ends the effect with the copy's Tidebinder, and not with the real one.</summary>
    [Fact]
    public async Task InACopiedGame_TheEffectLastsAsLongAsTheCopysTidebinder()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var warden = await Enter(game, "Soul Warden", copy: false);
        var keeper = await Enter(game, "Grizzly Bears", copy: false);
        using (game.Game.EnterScope())
            game.Services.Effects.Register(AbilityEffects.LoseAllWhileRemains(warden, keeper));

        var copy = Majik.Core.Simulation.GameStateCloner.Clone([game.Alice, game.Bob]);
        var copied = (Permanent)copy.CardMap[warden.InstanceId];
        var copiedKeeper = (Permanent)copy.CardMap[keeper.InstanceId];
        copied.Abilities.Should().BeEmpty();

        game.Leave(keeper, ZoneType.Graveyard);
        warden.Abilities.Should().NotBeEmpty();
        copied.Abilities.Should().BeEmpty();

        copy.PlayerMap[game.Alice].Zones.Battlefield.RemoveCard(copiedKeeper);
        copy.PlayerMap[game.Alice].Zones.Graveyard.AddCard(copiedKeeper);
        copied.Abilities.Should().NotBeEmpty();
    }

    /// <summary>CR 603.10a, 613.7: a "dies" ability an effect gave is looked for on the permanent as it left too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGivenDiesAbility_IsLostOnlyWhenItWasGivenEarlier(bool givenLater)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var bears = await Enter(game, "Grizzly Bears", copy: false);
        if (givenLater) Lose(game, bears);
        var gives = AbilityEffects.Gains(bears, GrantedAbility.Triggered("dies", bearer => new TriggeredAbility(
            bearer, bearer.Controller!, Triggers.OnDies(bearer), effects: [new Effect("dies", _ => default(ValueTask))])));
        using (game.Game.EnterScope())
        {
            game.Services.Effects.Register(gives);
            gives.Sync();
        }
        if (!givenLater) Lose(game, bears);
        var triggered = game.Record<Majik.Core.Domain.DomainEvents.TriggeredAbilityTriggeredEvent>();

        using (game.Game.EnterScope())
            game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Graveyard, game.Alice);
        await game.ResolveAsync();

        triggered.Should().HaveCount(givenLater ? 1 : 0);
    }

    // ---- #5162: static abilities that are read off the battlefield (Dress Down's shape: creatures lose all abilities)

    [Fact]
    public async Task ACostIncreaseIsLost_AndComesBack()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var down = await Enter(game, "Glorious Anthem", copy: false);
        await Enter(game, "Thalia, Guardian of Thraben", copy: false, game.Bob);
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        int Cost()
        {
            using (game.Game.EnterScope()) return Majik.Core.Costs.CostReduction.GetEffectiveCost(bolt, game.Alice, game.Game.Players).Generic;
        }

        Cost().Should().Be(1);
        var effect = Strips(game, down, Creatures);
        Cost().Should().Be(0);
        End(game, effect);
        Cost().Should().Be(1);
    }

    [Fact]
    public async Task PuresteelPaladinsEquipCostIsLost_AndComesBack()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var down = await Enter(game, "Glorious Anthem", copy: false);
        await Enter(game, "Puresteel Paladin", copy: false);
        for (var i = 0; i < 3; i++) await Enter(game, "Ornithopter", copy: false);
        var hammer = (Permanent)game.Place(game.Alice, "Colossus Hammer");
        var mana = hammer.Abilities.OfType<Majik.Core.Abilities.EquipActivatedAbility>().Single().Costs.OfType<Majik.Core.Costs.ManaCostCost>().Single();
        bool Free()
        {
            using (game.Game.EnterScope()) return mana.CanPay(game.Alice);
        }

        Free().Should().BeTrue();
        var effect = Strips(game, down, Creatures);
        Free().Should().BeFalse();
        End(game, effect);
        Free().Should().BeTrue();
    }

    /// <summary>CR 611.3, 614: the replacement effect of a static ability goes with the ability.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReplacementEffectOfItsOwnIsLost_AndComesBack(bool copy)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var voidwalker = await Enter(game, "Dauthi Voidwalker", copy);
        var first = await Enter(game, "Grizzly Bears", copy: false, game.Bob);
        var second = await Enter(game, "Grizzly Bears", copy: false, game.Bob);
        var loses = Lose(game, voidwalker);

        game.Leave(first, ZoneType.Graveyard);
        first.Zone.Should().Be(ZoneType.Graveyard);

        End(game, loses);
        game.Leave(second, ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Exile);
    }

    /// <summary>CR 707.2: an artifact that copies the creature has the replacement effect, and loses it itself.</summary>
    [Fact]
    public async Task ACopiedReplacementEffectGoesWithTheCopiersAbilities()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var constrictor = await Enter(game, "Winding Constrictor", copy: false);
        var ingot = await Enter(game, "Darksteel Ingot", copy: false);
        var bears = await Enter(game, "Grizzly Bears", copy: false);
        int Added()
        {
            var before = bears.Counters.Count(CounterType.PlusOnePlusOne);
            using (game.Game.EnterScope()) Majik.Core.Services.CountersService.Add(bears, CounterType.PlusOnePlusOne, 1);
            return bears.Counters.Count(CounterType.PlusOnePlusOne) - before;
        }

        Added().Should().Be(2);
        using (game.Game.EnterScope()) CopyEffects.RegisterCopy(game.Services.Effects, ingot, constrictor);
        Added().Should().Be(3);
        var loses = Lose(game, ingot);
        Added().Should().Be(2, "only the real one still adds");
        End(game, loses);
        Lose(game, constrictor);
        Added().Should().Be(2, "only the copy still adds");
    }
}
