using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.CardData;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Random;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4145: the bot activates an ability whose cost sacrifices a creature it
/// chooses (CR 701.21a) when the trade is good, judged by
/// <see cref="Majik.Core.Players.Agents.CreatureSacrificeActivationPolicy"/>.
/// A trade is good when the fodder is free (an undying creature without a
/// +1/+1 counter, CR 702.93a) or the effect kills an opposing creature
/// (CR 704.5f). The bot keeps a mana creature when nothing is gained, and
/// pays no life below the floor. Real games through GameFacade, both seats
/// the client's bot. Cards: Yawgmoth, Thran Physician (the Yawgmoth deck's
/// engine), Goblin Bombardment, Vampiric Rites, Viscera Seer.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class YawgmothBotActivationTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private sealed record Run(GameFacade Facade, List<string> Sacrificed, int AliceDrawsOutsideDrawStep);

    /// <summary>Alice (the Yawgmoth deck's bot) starts with
    /// <paramref name="aliceBattlefield"/>, Bob with
    /// <paramref name="bobBattlefield"/>; Alice's turn 1 is played. Records
    /// what each activation of <paramref name="source"/>'s
    /// sacrifice-a-creature ability sacrificed.</summary>
    private static async Task<Run> Play(string source, string[] aliceBattlefield, string[] bobBattlefield, int aliceLife = 20)
    {
        List<ICard> Deck(IEnumerable<string> names) =>
            names.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();
        var facade = GameFacade.Create("Alice", "Bob",
            Deck(aliceBattlefield.Concat(Enumerable.Repeat("Swamp", 30))),
            Deck(bobBattlefield.Concat(Enumerable.Repeat("Wastes", 30))), cardRepo: Repo);
        facade.ReplaceAliceAgent(Majik.Bot.BotSeat.Create(facade.Alice, "Yawg", 1));
        facade.ReplaceBobAgent(Majik.Bot.BotSeat.Create(facade.Bob, "Default", 2));
        void Put(Majik.Core.Players.Player p, string name)
        {
            var card = p.Zones.Library.GetCards().First(c => c.Name == name);
            p.Zones.Library.RemoveCard(card);
            StartingPosition.Put(facade, p, card, ZoneType.Battlefield);
        }
        foreach (var n in aliceBattlefield) Put(facade.Alice, n);
        foreach (var n in bobBattlefield) Put(facade.Bob, n);
        if (aliceLife != 20) facade.Alice.LoseLife(20 - aliceLife);

        // The cost is paid before the activation is announced, so the last
        // of Alice's creatures to die is what it sacrificed.
        var sacrificed = new List<string>();
        var died = new List<string>();
        var draws = 0;
        facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (e.FromZone == ZoneType.Battlefield && e.ToZone == ZoneType.Graveyard && ReferenceEquals(e.Card.Owner, facade.Alice))
                lock (died) died.Add(e.Card.Name);
        });
        facade.EventBus.Subscribe<AbilityActivatedEvent>(e =>
        {
            if (e.Ability.Source is ICard c && c.Name == source
                && e.Ability.Costs.OfType<Majik.Core.Costs.ISacrificeChoiceCost>().Any())
                lock (sacrificed) sacrificed.Add(died.LastOrDefault() ?? "?");
        });
        facade.EventBus.Subscribe<Majik.Core.Events.CardDrawnEvent>(e =>
        {
            if (ReferenceEquals(e.Player, facade.Alice) && facade.CurrentPhase != StepStateType.Draw)
                Interlocked.Increment(ref draws);
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 1, ct: cts.Token, rng: new GameRandom(3));
        await facade.FullGameTask!;
        return new Run(facade, sacrificed, draws);
    }

    private static Creature? Wolf(GameFacade f) =>
        f.Alice.Zones.Battlefield.GetCards().OfType<Creature>().SingleOrDefault(c => c.Name == "Young Wolf");

    /// <summary>Yawgmoth, Young Wolf (undying, no counter) and two Swamps
    /// against Bob's Llanowar Elves: the bot sacrifices the Wolf, the -1/-1
    /// counter kills the Elves, Alice draws, and the Wolf returns with a
    /// +1/+1 counter. With the Wolf's counter and the Elves gone, it stops.</summary>
    [Fact]
    public async Task Yawgmoth_WithUndyingFodder_AndAnXOneToKill_Activates()
    {
        var run = await Play("Yawgmoth, Thran Physician",
            ["Yawgmoth, Thran Physician", "Young Wolf", "Swamp", "Swamp"], ["Llanowar Elves"]);
        var f = run.Facade;

        run.Sacrificed.Should().Equal(["Young Wolf"], "free fodder and a kill make one activation worth it");
        f.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Llanowar Elves");
        Wolf(f).Should().NotBeNull("undying returned the Wolf");
        // Undying's counter; the bot may proliferate it afterwards (Yawgmoth's
        // third ability).
        Wolf(f)!.Counters.Count(CounterType.PlusOnePlusOne).Should().BeGreaterThanOrEqualTo(1);
        run.AliceDrawsOutsideDrawStep.Should().BeGreaterThanOrEqualTo(1, "the ability draws a card");
        f.Alice.LifeTotal.Should().Be(19, "it paid 1 life once");
    }

    /// <summary>Yawgmoth and Young Wolf against an empty board: the free
    /// fodder is worth the card, and the "up to one target creature" is left
    /// unchosen. The targets are chosen before the cost is paid (CR 601.2c,
    /// 601.2h): aimed at the Wolf it then sacrifices, the ability would have no
    /// legal target and would not resolve, so no card (CR 608.2b); aimed at
    /// Yawgmoth, it would shrink its own creature.</summary>
    [Fact]
    public async Task Yawgmoth_WithUndyingFodder_AndNothingToKill_TakesNoTarget_AndDraws()
    {
        var run = await Play("Yawgmoth, Thran Physician",
            ["Yawgmoth, Thran Physician", "Young Wolf", "Swamp", "Swamp"], []);
        var f = run.Facade;

        run.Sacrificed.Should().Equal(["Young Wolf"]);
        run.AliceDrawsOutsideDrawStep.Should().BeGreaterThanOrEqualTo(1, "the ability resolved and drew");
        f.Alice.Zones.Battlefield.GetCards().OfType<Creature>()
            .Should().OnlyContain(c => c.Counters.Count(CounterType.MinusOneMinusOne) == 0, "no counter on its own creatures");
        Wolf(f).Should().NotBeNull("undying returned the Wolf");
        f.Alice.LifeTotal.Should().Be(19, "it paid 1 life once");
    }

    /// <summary>Yawgmoth and Alice's own Llanowar Elves, the only other
    /// creature, against an empty board: nothing to kill, and the Elves are a
    /// mana source worth more than a card, so the bot keeps them.</summary>
    [Fact]
    public async Task Yawgmoth_WithOnlyANeededManaCreature_AndNothingToKill_DoesNotActivate()
    {
        var run = await Play("Yawgmoth, Thran Physician",
            ["Yawgmoth, Thran Physician", "Llanowar Elves", "Swamp", "Swamp"], []);

        run.Sacrificed.Should().BeEmpty();
        run.Facade.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Llanowar Elves");
    }

    /// <summary>The same good trade with Alice at 5 life: paying 1 life
    /// would take her below the floor, so the bot does not.</summary>
    [Fact]
    public async Task Yawgmoth_AtTheLifeFloor_DoesNotPayLife()
    {
        var run = await Play("Yawgmoth, Thran Physician",
            ["Yawgmoth, Thran Physician", "Young Wolf", "Swamp", "Swamp"], ["Llanowar Elves"], aliceLife: 5);

        run.Sacrificed.Should().BeEmpty();
        run.Facade.Alice.LifeTotal.Should().Be(5);
    }

    /// <summary>Goblin Bombardment ("Sacrifice a creature: 1 damage to any
    /// target") with Young Wolf against Bob's Llanowar Elves: the bot
    /// sacrifices the Wolf and the Elves die.</summary>
    [Fact]
    public async Task GoblinBombardment_WithUndyingFodder_KillsAnXOne()
    {
        var run = await Play("Goblin Bombardment", ["Goblin Bombardment", "Young Wolf"], ["Llanowar Elves"]);

        run.Sacrificed.Should().StartWith("Young Wolf");
        run.Facade.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Llanowar Elves");
    }

    /// <summary>Goblin Bombardment with only Alice's Llanowar Elves and
    /// nothing to kill: 1 damage to Bob is not worth a mana creature.</summary>
    [Fact]
    public async Task GoblinBombardment_WithOnlyANeededManaCreature_DoesNotActivate()
    {
        var run = await Play("Goblin Bombardment", ["Goblin Bombardment", "Llanowar Elves"], []);

        run.Sacrificed.Should().BeEmpty();
        run.Facade.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Llanowar Elves");
    }

    /// <summary>Vampiric Rites ("{1}{B}, Sacrifice a creature: You gain 1
    /// life and draw a card") with Young Wolf and two Swamps: the Wolf is
    /// free, so the bot draws.</summary>
    [Fact]
    public async Task VampiricRites_WithUndyingFodder_Draws()
    {
        var run = await Play("Vampiric Rites", ["Vampiric Rites", "Young Wolf", "Swamp", "Swamp"], []);

        run.Sacrificed.Should().StartWith("Young Wolf");
        run.AliceDrawsOutsideDrawStep.Should().BeGreaterThanOrEqualTo(1);
        Wolf(run.Facade).Should().NotBeNull();
    }

    /// <summary>Viscera Seer ("Sacrifice a creature: Scry 1") with Young Wolf
    /// and Memnite: the undying Wolf costs nothing to give up, so it is
    /// sacrificed and Memnite (a cheaper card, but one that would be lost) is
    /// kept. Once the Wolf has its counter, scry 1 is worth neither.</summary>
    [Fact]
    public async Task VisceraSeer_SacrificesTheCreatureThatReturns_AndThenStops()
    {
        var run = await Play("Viscera Seer", ["Viscera Seer", "Young Wolf", "Memnite"], []);

        run.Sacrificed.Should().Equal(["Young Wolf"]);
        run.Facade.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Memnite");
        Wolf(run.Facade).Should().NotBeNull();
    }
}
