using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Effects;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// CR 603.10a / 608.2h / 113.7a — last known information belongs to one object
/// (<see cref="ObjectRef"/>), not to the card: whatever asks about an object
/// that is gone reads that object, however often the card has moved since.
/// </summary>
public class LastKnownByObjectTests
{
    private sealed class Rename(Creature target) : ContinuousEffect
    {
        public override Layer Layer => Layer.Text;
        public override bool AppliesTo(Creature creature) => creature == target;
        public override void Apply(CreatureCharacteristics chars) => chars.Name = "Legitimate Businessperson";
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALayerThreeNameIsCurrentAndLastKnownButIsNotCopied(bool afterDeparture)
    {
        using var game = new TestGame();
        using var scope = game.Game.EnterScope();
        var bear = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var original = bear.Ref;
        game.Services.Effects.Register(new Rename(bear));
        game.Services.Effects.Compute(bear).Name.Should().Be("Legitimate Businessperson");

        if (afterDeparture)
        {
            Move(game, bear, ZoneType.Graveyard);
            var last = game.Game.LastKnown(original)!;
            last.Copiable!.Spec.Values.Names.ToList().Should().Equal("Grizzly Bears");
            last.Names.ToList().Should().Equal("Legitimate Businessperson");
        }
        else
        {
            CopyEffects.CopiableValuesOf(bear).Spec.Values.Names.ToList().Should().Equal("Grizzly Bears");
            CardNames.Of(bear).Should().Equal("Legitimate Businessperson");
        }
    }

    [Fact]
    public void ANameChangingEffectMovesTheBearerOfANamedGrantBeforeAnyLayerRead()
    {
        using var game = new TestGame();
        using var scope = game.Game.EnterScope();
        var bear = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var lord = game.Place(game.Alice, new Enchantment("Lord", "{2}"));
        var effects = game.Services.Effects;
        effects.Register(AbilityEffects.PermanentsHave(lord,
            Majik.Core.Targeting.ObjectFilter.Named("Legitimate Businessperson"),
            GrantedAbility.Keyword("Flying")));
        var rename = new Rename(bear);
        effects.Register(rename);
        bear.Abilities.OfType<KeywordAbility>().Should().ContainSingle(a => a.Keyword == "Flying");
        effects.Unregister(rename);
        bear.Abilities.OfType<KeywordAbility>().Should().NotContain(a => a.Keyword == "Flying");
    }

    [Fact]
    public void TheGraveyardObjectRetainsItsNamesWhenExiled()
    {
        using var game = new TestGame();
        var room = (Permanent)game.Place(game.Alice, "Bottomless Pool // Locker Room", ZoneType.Graveyard);
        var reference = room.Ref;
        Move(game, room, ZoneType.Exile);
        game.Game.LastKnown(reference)!.Names.ToList().Should().Equal("Bottomless Pool", "Locker Room");
    }

    [Fact]
    public void ProtectionChecksTheNameOfTheObjectThatProducedTheDeathTrigger()
    {
        using var game = new TestGame();
        var hero = (Creature)game.Place(game.Alice, "Heartfire Hero");
        var rename = new Rename(hero);
        game.Services.Effects.Register(rename);
        Move(game, hero, ZoneType.Graveyard);
        PutTriggersOnStack(game);
        var trigger = game.Services.Stack.GetAll().OfType<TriggeredAbility>().Single();
        game.Services.Effects.Unregister(rename);
        Move(game, hero, ZoneType.Battlefield);

        new Majik.Core.Rules.ProtectionQuality.Named("Legitimate Businessperson").Matches(trigger).Should().BeTrue();
        new Majik.Core.Rules.ProtectionQuality.Named("Heartfire Hero").Matches(trigger).Should().BeFalse();
    }

    private static void Move(TestGame game, ICard card, ZoneType to) =>
        game.Services.Zones.MoveCard(card, card.Zone, to);

    private static Permanent Permanent(TestGame game, Majik.Core.Players.Player player, string name) =>
        (Permanent)game.Place(player, name);

    private static void PutTriggersOnStack(TestGame game) =>
        game.Services.Triggers.PutPendingTriggersOnStack(game.Alice);

    [Fact]
    public void Game_KeepsEachObjectTheCardHasBeen_AsTheMoveThatEndedItRecordedIt()
    {
        using var game = new TestGame();
        var bear = Permanent(game, game.Alice, "Grizzly Bears");
        var moves = game.Record<CardMovedEvent>();
        bear.Counters.Add(CounterType.PlusOnePlusOne, 1);
        var first = bear.Ref;

        Move(game, bear, ZoneType.Graveyard);
        Move(game, bear, ZoneType.Battlefield);
        var second = bear.Ref;
        bear.Counters.Add(CounterType.PlusOnePlusOne, 3);
        Move(game, bear, ZoneType.Exile);

        game.Game.LastKnown(first).Should().BeSameAs(moves[0].Departed);
        game.Game.LastKnown(first)!.Power.Should().Be(3);
        game.Game.LastKnown(first)!.Status.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        game.Game.LastKnown(second).Should().BeSameAs(moves[2].Departed);
        game.Game.LastKnown(second)!.Power.Should().Be(5);
        game.Game.CurrentOrLastKnown(first).Should().BeSameAs(game.Game.LastKnown(first));
        game.Game.CurrentOrLastKnown(bear.Ref)!.Power.Should().Be(2, "the card in exile is the object that exists");
        game.Game.LastKnown(bear.Ref).Should().BeNull("it has left neither the battlefield nor the stack");
    }

    [Fact]
    public void Game_KeepsATokenThatHasCeasedToExist()
    {
        using var game = new TestGame();
        using var scope = game.Game.EnterScope();
        var food = TokenFactory.CreateFood(game.Alice, game.Services.Zones);
        food.Counters.Add(CounterType.Charge, 2);
        var was = food.Ref;

        Move(game, food, ZoneType.Graveyard);
        game.CheckStateBasedActions();

        game.Game.TryGet(food.Ref).Should().BeNull("CR 111.7");
        game.Game.CurrentOrLastKnown(was)!.Status.Counters.Count(CounterType.Charge).Should().Be(2);
    }

    [Fact]
    public async Task DiesReturnsAndDiesAgain_BothTriggersOnTheStack_EachDealsItsOwnPower()
    {
        using var game = new TestGame();
        var hero = Permanent(game, game.Alice, "Heartfire Hero");
        hero.Counters.Add(CounterType.PlusOnePlusOne, 2); // a 3/3
        var dealt = game.Record<DamageDealtEvent>();

        Move(game, hero, ZoneType.Graveyard);
        PutTriggersOnStack(game);
        Move(game, hero, ZoneType.Battlefield);
        hero.Counters.Add(CounterType.PlusOnePlusOne, 4); // a 5/5
        Move(game, hero, ZoneType.Graveyard);
        PutTriggersOnStack(game);
        game.Services.Stack.GetAll().Should().HaveCount(2);

        await game.ResolveAsync();

        // Last in, first out (CR 405.5): the second death resolves first.
        dealt.Select(e => e.Amount).Should().Equal(5, 3);
    }

    [Theory]
    [InlineData(ZoneType.Battlefield)]
    [InlineData(ZoneType.Exile)]
    public async Task TheCardMovesAgainWithItsDiesTriggerOnTheStack_TheTriggerReadsWhatDied(ZoneType to)
    {
        using var game = new TestGame();
        var hero = Permanent(game, game.Alice, "Heartfire Hero");
        hero.Counters.Add(CounterType.PlusOnePlusOne, 2);

        Move(game, hero, ZoneType.Graveyard);
        PutTriggersOnStack(game);
        Move(game, hero, to);
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task ModularTwice_EachTriggerMovesTheCountersOfItsOwnObject()
    {
        using var game = new TestGame();
        var worker = Permanent(game, game.Alice, "Arcbound Worker");
        var thopter = Permanent(game, game.Alice, "Ornithopter");
        worker.Counters.Add(CounterType.PlusOnePlusOne, 3);
        foreach (var _ in new[] { 1, 2 })
        {
            game.Script(game.Alice).QueueTargets([thopter]);
            game.Script(game.Alice).QueueYesNo(true); // "you may"
        }

        Move(game, worker, ZoneType.Graveyard);
        Move(game, worker, ZoneType.Battlefield); // enters with one counter
        Move(game, worker, ZoneType.Graveyard);
        await game.ResolveAsync();

        thopter.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(4, "three from the first, one from the second");
    }

    [Fact]
    public async Task KickedEnterTrigger_AfterTheCreatureDiedAndCameBack_IsStillKicked()
    {
        using var game = new TestGame();
        var memnite = (Creature)game.Place(game.Alice, "Memnite");
        var bushwhacker = (Card)game.Place(game.Alice, "Goblin Bushwhacker", ZoneType.Hand);
        Move(game, bushwhacker, ZoneType.Stack);
        bushwhacker.SetWasKicked(true);
        Move(game, bushwhacker, ZoneType.Battlefield);
        PutTriggersOnStack(game);

        Move(game, bushwhacker, ZoneType.Graveyard);
        Move(game, bushwhacker, ZoneType.Battlefield); // not cast: not kicked
        await game.ResolveAsync();

        memnite.Power.Should().Be(2, "CR 400.7d / 608.2h — the object that entered was kicked");
    }

    [Fact]
    public async Task SacrificedCreatureReturnsBeforeTheAbilityResolves_ItsToughnessAsSacrificedCounts()
    {
        using var game = new TestGame();
        var oven = (Card)game.Place(game.Alice, "Witch's Oven");
        var bear = Permanent(game, game.Alice, "Grizzly Bears");
        bear.Counters.Add(CounterType.PlusOnePlusOne, 2); // a 4/4

        (await game.ActivateAsync(game.Alice, oven.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        bear.Zone.Should().Be(ZoneType.Graveyard);
        Move(game, bear, ZoneType.Battlefield); // a 2/2 again
        await game.ResolveAsync();

        game.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Food").Should().Be(2);
    }

    [Fact]
    public async Task SacrificedSourceReturnsBeforeItsAbilityResolves_TheOldCountersCountAndTheNewOneStays()
    {
        using var game = new TestGame();
        var bomb = Permanent(game, game.Alice, "Ratchet Bomb");
        bomb.Counters.Add(CounterType.Charge, 1); // not 2, the Bomb's own mana value
        var elves = (Card)game.Place(game.Bob, "Llanowar Elves");

        (await game.ActivateAsync(game.Alice, bomb.Abilities.OfType<ActivatedAbility>().Last())).Should().BeTrue();
        bomb.Zone.Should().Be(ZoneType.Graveyard);
        Move(game, bomb, ZoneType.Battlefield);
        await game.ResolveAsync();

        elves.Zone.Should().Be(ZoneType.Graveyard, "mana value 1, the charge counters the sacrificed Bomb had");
        bomb.Zone.Should().Be(ZoneType.Battlefield, "CR 400.7 — the returned Bomb is not the one sacrificed");
    }

    [Fact]
    public async Task TwoCreaturesLeaveAtOnce_TheOzolithTakesTheCountersOfEach()
    {
        using var game = new TestGame();
        var ozolith = Permanent(game, game.Alice, "The Ozolith");
        var first = Permanent(game, game.Alice, "Memnite");
        var second = Permanent(game, game.Alice, "Ornithopter");
        first.Counters.Add(CounterType.PlusOnePlusOne, 2);
        second.Counters.Add(CounterType.PlusOnePlusOne, 3);

        Move(game, first, ZoneType.Graveyard);
        Move(game, second, ZoneType.Graveyard);
        await game.ResolveAsync();

        ozolith.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(5);
    }

    [Fact]
    public async Task LastKnownInformation_IsKeptWhileSomethingRefersToIt()
    {
        using var game = new TestGame();
        var hero = Permanent(game, game.Alice, "Heartfire Hero");
        var was = hero.Ref;
        Move(game, hero, ZoneType.Graveyard);

        game.Game.ForgetUnreferencedObjects();
        game.Game.LastKnown(was).Should().NotBeNull("its dies trigger is waiting for the stack");
        PutTriggersOnStack(game);
        game.Game.ForgetUnreferencedObjects();
        game.Game.LastKnown(was).Should().NotBeNull("its dies trigger is on the stack");

        await game.ResolveAsync();
        game.Game.ForgetUnreferencedObjects();
        game.Game.LastKnown(was).Should().BeNull();
    }

    [Fact]
    public async Task TwoHundredTurns_KeepOnlyTheLatestTurnsObjects()
    {
        var deck = Enumerable.Repeat("Mountain", 120).ToArray();
        using var game = new TestGame(alice: new(Deck: deck), bob: new(Deck: deck));
        var memnite = (Card)game.Place(game.Alice, "Memnite");
        const int exitsPerTurn = 3;

        var retained = new List<int>();
        for (var turn = 2; turn < 202; turn++)
        {
            await game.RunTurnAsync(turn % 2 == 0 ? game.Alice : game.Bob, turn);
            for (var i = 0; i < exitsPerTurn; i++)
            {
                Move(game, memnite, ZoneType.Exile);
                Move(game, memnite, ZoneType.Battlefield);
            }

            retained.Add(game.Game.RememberedObjectCount);
        }

        retained.Should().HaveCount(200);
        retained.Should().OnlyContain(count => count == exitsPerTurn);
    }
}
