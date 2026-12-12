using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Mana;
using Majik.Core.Players.Agents;
using Majik.Core.Stack;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Simulation;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class StackWitnessAttribute(params Type[] types) : Attribute
{
    public Type[] Types { get; } = types;
}

[Trait("Category", "Guard")]
public sealed class StackProducerTests
{
    public static TheoryData<Type, string, string> PrintedActivations => new()
    {
        { typeof(ActivatedAbility), "Kessig Wolf Run", "2RG" },
        { typeof(EquipActivatedAbility), "Bonesplitter", "1" },
        // Current producer until #3914 replaces it with a special action.
        { typeof(FaceDownActivatedAbility), "Grizzly Bears", "1G" },
        { typeof(BurrentonForgeTenderAbility), "Burrenton Forge-Tender", "" },
        { typeof(CarrionFeederAbility), "Carrion Feeder", "" },
        { typeof(ClawsOfGixAbility), "Claws of Gix", "1" },
        { typeof(GoblinBombardmentAbility), "Goblin Bombardment", "" },
        { typeof(PersistentPetitionersMillTwelveAbility), "Persistent Petitioners", "" },
        { typeof(PrimeSpeakerVannifarAbility), "Prime Speaker Vannifar", "" },
        { typeof(ShacklegeistTapAbility), "Shacklegeist", "" },
        { typeof(SlingGangLieutenantAbility), "Sling-Gang Lieutenant", "" },
        { typeof(StormbreathDragonAbility), "Stormbreath Dragon", "5RR" },
        { typeof(TirelessTrackerActivatedAbility), "Tireless Tracker", "2" },
        { typeof(VisceraSeerAbility), "Viscera Seer", "" },
    };

    [Fact]
    public void EveryConcreteStackObjectHasAnExactFixture()
    {
        var witnesses = new[] { typeof(StackProducerTests), typeof(DividedSpellForkTests), typeof(StackForkKnownGapsTests) }
            .SelectMany(t => t.GetMethods())
            .Where(m => m.GetCustomAttribute<FactAttribute>() is { Skip: null })
            .SelectMany(m => m.GetCustomAttribute<StackWitnessAttribute>()?.Types ?? []);
        var covered = witnesses.Concat(PrintedActivations.Select(row => (Type)row[0]));
        typeof(IStackObject).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IStackObject).IsAssignableFrom(t))
            .Should().BeEquivalentTo(covered);
    }

    [Theory]
    [StackWitness(typeof(StackActivation))]
    [MemberData(nameof(PrintedActivations))]
    public async Task PrintedActivationMakesAnOccurrence(Type type, string name, string mana)
    {
        using var game = new TestGame(alice: new(Deck: ["Grizzly Bears"]));
        var alice = game.Alice;
        var bear = (Permanent)game.Place(alice, "Grizzly Bears");
        var opposingBear = game.Place(game.Bob, "Grizzly Bears");
        Permanent source;
        if (type == typeof(FaceDownActivatedAbility))
        {
            await game.EnterAsync(alice, "Cryptic Coat");
            await game.ResolveAsync();
            source = alice.Zones.Battlefield.GetCards().OfType<ManifestedCreature>().Single();
        }
        else source = (Permanent)game.Place(alice, name);
        source.ClearSummoningSickness();
        var ability = source.Abilities.OfType<IActivatedAbility>().Single(a => a.GetType() == type);
        if (mana.Length > 0) game.AddMana(alice, mana);

        if (type == typeof(PersistentPetitionersMillTwelveAbility))
        {
            for (int i = 0; i < 3; i++) game.Place(alice, "Persistent Petitioners");
        }
        if (type == typeof(ShacklegeistTapAbility)) game.Place(alice, "Shacklegeist");
        if (type == typeof(SlingGangLieutenantAbility)) game.Place(alice, "Goblin Guide");
        if (type == typeof(TirelessTrackerActivatedAbility))
            game.Place(alice, new Artifact("Clue", "")).AddSubtype(CardSubtype.Clue);
        game.Script(alice).QueueChoice(candidates =>
            candidates.Contains(bear) ? [bear] : candidates.ToArray());
        if (type == typeof(ActivatedAbility)) game.Script(alice).QueueX(2);

        object[] targets = name switch
        {
            "Kessig Wolf Run" or "Bonesplitter" => [bear],
            "Goblin Bombardment" or "Sling-Gang Lieutenant" or "Persistent Petitioners" => [game.Bob],
            "Shacklegeist" => [opposingBear],
            _ => [],
        };
        (await game.ActivateAsync(alice, ability, targets)).Should().BeTrue(name);
        var entry = game.Services.Stack.GetAll().Should().ContainSingle().Which.Should().BeOfType<StackActivation>().Which;
        entry.Source.Should().BeSameAs(source);
        entry.Controller.Should().BeSameAs(alice);
        // #5533 drops the committed activation before priority.
        StackForkKnownGapsTests.Fork(game.Game).Game.Services.Stack.Count.Should().Be(0);
        await game.ResolveAsync();
        game.Services.Stack.Count.Should().Be(0);
    }

    [Fact(Skip = "Blocked by Majik-Gaming/majik#3914")]
    public async Task TurningFaceUpDoesNotUseTheStack()
    {
        using var game = new TestGame(alice: new(Deck: ["Grizzly Bears"]));
        await game.EnterAsync(game.Alice, "Cryptic Coat");
        await game.ResolveAsync();
        var cloaked = game.Alice.Zones.Battlefield.GetCards().OfType<ManifestedCreature>().Single();
        game.AddMana(game.Alice, "1G");
        var turnUp = cloaked.Abilities.OfType<FaceDownActivatedAbility>().Single();
        (await game.ActivateAsync(game.Alice, turnUp)).Should().BeTrue();
        game.Services.Stack.Count.Should().Be(0);
        game.Alice.Zones.Battlefield.GetCards().Should().Contain(cloaked.UnderlyingCard);
    }

    [Theory]
    [StackWitness(typeof(TappedForManaAbility), typeof(ManaAddedAbility))]
    [InlineData(null, 1)]
    [InlineData("Overgrowth", 3)]
    [InlineData("Caged Sun", 2)]
    public async Task ManaProductionHasNoStackOccurrence(string? support, int amount)
    {
        using var game = new TestGame();
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        if (support is not null)
        {
            var card = (Permanent)game.Place(game.Alice, support);
            if (support == "Overgrowth")
            {
                card.Abilities.Should().ContainSingle(a => a.GetType() == typeof(TappedForManaAbility));
                card.AttachTo(forest);
            }
            else
            {
                card.Abilities.Should().ContainSingle(a => a.GetType() == typeof(ManaAddedAbility));
                ColorChoice.Of(card)!.Choose(ManaColor.Green);
            }
        }

        var mana = forest.Abilities.OfType<IManaAbility>().Single();
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(forest, mana))).Should().BeTrue();
        game.Alice.ManaPool.Total.Should().Be(amount);
        game.Services.Stack.Count.Should().Be(0);
        game.Services.Triggers.PendingCount.Should().Be(0);
    }

    [Fact]
    [StackWitness(typeof(ProspectiveSpell))]
    public async Task ProspectiveSpellIsOnlyUsedToTestPayment()
    {
        using var game = new TestGame();
        var card = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var probe = new ProspectiveSpell(card, game.Alice);
        var context = ManaSpendContext.ForSpell(probe);
        // CR 106.4: the restriction can inspect the spell before it has a stack id.
        context.Permits(new SpendRestriction("only to cast a creature spell", spell => spell.Card == card))
            .Should().BeTrue();
        probe.Id.Should().BeEmpty();
        game.Services.Stack.Count.Should().Be(0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => probe.ResolveAsync(null, null).AsTask());
    }
}
