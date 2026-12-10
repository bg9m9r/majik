using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

public sealed class CopiedPermanentAbilitiesInAGameTests
{
    private static TestSeat Deck() => new(Deck: ["Lightning Bolt", "Island", "Forest", "Mountain"]);

    private static async Task<Creature> CastClone(TestGame game, Creature original)
    {
        var clone = (Creature)game.Place(game.Alice, "Clone", ZoneType.Hand);
        game.AddMana(game.Alice, "3U");
        game.Script(game.Alice).QueueFromPile(original);
        (await game.CastAsync(game.Alice, clone)).Should().BeTrue();
        await game.ResolveAsync();
        clone.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Effects.Compute(clone).Name.Should().Be(original.Name);
        return clone;
    }

    [Fact]
    [ProvesKeywordAction(F.Explore, KeywordActionProof.Copy)]
    public async Task CloneExploresOnceForItsOwnController()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Merfolk Branchwalker");
        var events = game.Record<KeywordActionEvent>();

        var clone = await CastClone(game, original);

        clone.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        original.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Explore && e.Player == game.Alice && e.Objects.Single() == clone);
    }

    [Fact]
    [ProvesKeywordAction(F.Connive, KeywordActionProof.Copy)]
    public async Task CloneHasItsControllersTargetConnive()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Mob Lookout");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var events = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueTargets([bears]);
        game.Script(game.Alice).QueueFromHand(hand => hand.Single());

        await CastClone(game, original);

        game.Alice.Zones.Graveyard.GetCards().Should().ContainSingle().Which.Name.Should().Be("Lightning Bolt");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Connive && e.Player == game.Alice && e.Objects.Single() == bears);
    }

    [Fact]
    [ProvesKeywordAction(F.Exert, KeywordActionProof.Copy)]
    public async Task CloneCanExertAsItAttacksAndDealsTheLinkedDamage()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Glorybringer");
        var target = game.Place(game.Bob, "Hill Giant");
        var clone = await CastClone(game, original);
        var events = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(clone, game.Bob)]));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueTargets([target]);

        await game.RunTurnAsync(game.Alice, turn: 2);

        target.Zone.Should().Be(ZoneType.Graveyard);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Exert && e.Player == game.Alice && e.Objects.Single() == clone);
        original.ExertedThisTurn.Should().BeFalse();
    }

    [Theory]
    [InlineData("Elvish Visionary", 1)]
    [InlineData("Mulldrifter", 2)]
    public async Task TheCopiedEntryTriggerDrawsForTheClonesController(string name, int count)
    {
        using var game = new TestGame(Deck(), Deck());
        var donor = (Creature)game.Place(game.Bob, name);
        var expected = game.Alice.Zones.Library.GetCards().Take(count).ToList();

        await CastClone(game, donor);

        game.Alice.Zones.Hand.GetCards().Should().BeEquivalentTo(expected);
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
    }

    [Fact]
    public async Task CloneOfRumblingSentryScriesItsControllersLibrary()
    {
        using var game = new TestGame(Deck(), Deck());
        var donor = (Creature)game.Place(game.Bob, "Rumbling Sentry");
        var card = game.Alice.Zones.Library.GetCards().First();
        var events = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueScryDecision(new ScryAction.ScryDecision([card], []));

        await CastClone(game, donor);

        game.Alice.Zones.Library.GetCards().Last().Should().BeSameAs(card);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e => e.Action == F.Scry && e.Player == game.Alice);
    }

    [Fact]
    [Trait("Category", "Guard")]
    public async Task SuppressingCreatureEntryTriggersSuppressesBothKindsOfCopy()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Merfolk Branchwalker");
        var events = game.Record<KeywordActionEvent>();
        // CR 603.6a — the trigger manager checks both kinds of entrant.
        game.Services.Triggers.CreatureEtbTriggerSuppressionCount = 1;
        var clone = await CastClone(game, original);
        var rite = game.Place(game.Alice, "Rite of Replication", ZoneType.Hand);
        game.AddMana(game.Alice, "2UU");
        (await game.CastAsync(game.Alice, rite, original)).Should().BeTrue();
        await game.ResolveAsync();

        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        clone.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        token.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        events.Should().BeEmpty();
    }

    [Fact]
    public async Task ACopyGetsThePrintedTriggerWithoutAGrantedDiesAbility()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Merfolk Branchwalker");
        var malice = game.Place(game.Bob, "Undying Malice", ZoneType.Hand);
        game.AddMana(game.Bob, "B");
        (await game.CastAsync(game.Bob, malice, original)).Should().BeTrue();
        await game.ResolveAsync();

        var clone = await CastClone(game, original);
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");
        (await game.CastAsync(game.Alice, bolt, clone)).Should().BeTrue();
        await game.ResolveAsync();

        clone.Zone.Should().Be(ZoneType.Graveyard, "CR 707.2 excludes the temporary dies ability");
        original.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task ATokenCopyExploresOnceOnEntry()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Merfolk Branchwalker");
        // CR 707.9b — the first copy's 7/7 exception is copiable, its counter is not.
        game.Script(game.Bob).QueueFromPile(original);
        var giant = (Creature)await game.EnterAsync(game.Bob, "Quicksilver Gargantuan");
        await game.ResolveAsync();
        var entryPowers = new List<int>();
        game.Services.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move is { ToZone: ZoneType.Battlefield, Card: Creature { IsToken: true } token })
                entryPowers.Add(token.Power);
        });
        var events = game.Record<KeywordActionEvent>();
        var rite = game.Place(game.Alice, "Rite of Replication", ZoneType.Hand);
        game.AddMana(game.Alice, "2UU");

        (await game.CastAsync(game.Alice, rite, giant)).Should().BeTrue();
        await game.ResolveAsync();

        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().ContainSingle().Subject;
        token.IsToken.Should().BeTrue();
        entryPowers.Should().Equal(7);
        token.Power.Should().Be(8);
        token.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        original.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Explore && e.Player == game.Alice && e.Objects.Single() == token);
    }
}
