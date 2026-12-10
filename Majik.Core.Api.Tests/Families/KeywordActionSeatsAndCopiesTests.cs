using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Players.Agents;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// The three-seat cells of the keyword action families whose lines name no other player (line-shape proof design 4.6, step
/// L10): with three seats, the action works for a controller that is neither the first seat nor the active player, the other
/// two seats' life, hand, library, graveyard and permanents change only as printed, and the action is reported for the
/// controller alone. (A sorcery is cast by the active player, so for populate the active player is the third seat.)
/// </summary>
public sealed class KeywordActionSeatsAndCopiesTests
{
    private static readonly string[] Library =
    [
        "Mountain", "Lightning Bolt", "Swamp", "Forest", "Plains", "Grizzly Bears", "Hill Giant", "Shock",
        "Mountain", "Island", "Swamp", "Forest", "Plains", "Mountain", "Island", "Swamp",
    ];

    private static TestSeat Deck() => new(Deck: Library);

    private static string Mana(string name) =>
        (Majik.Core.CardData.EmbeddedCardRepository.Shared.GetByName(name)!.ManaCost ?? "")
            .Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    /// <summary>What a seat holds: nothing of it may change when another seat acts.</summary>
    private static string Holds(Player player) =>
        string.Join("|", new[] { ZoneType.Library, ZoneType.Hand, ZoneType.Graveyard, ZoneType.Battlefield, ZoneType.Exile }
            .Select(z => string.Join(",", ZoneOf(player, z).Select(c => c.InstanceId)))) + $"|{player.LifeTotal}";

    private static IEnumerable<ICard> ZoneOf(Player player, ZoneType zone) => zone switch
    {
        ZoneType.Library => player.Zones.Library.GetCards(),
        ZoneType.Hand => player.Zones.Hand.GetCards(),
        ZoneType.Graveyard => player.Zones.Graveyard.GetCards(),
        ZoneType.Battlefield => player.Zones.Battlefield.GetCards(),
        _ => player.Zones.Exile.GetCards(),
    };

    private static async Task<Card> Cast(TestGame game, Player player, string name)
    {
        var card = game.Place(player, name, ZoneType.Hand);
        game.AddMana(player, Mana(name));
        (await game.CastAsync(player, card)).Should().BeTrue($"{name} is cast");
        return card;
    }

    private static void OnlyTheControllerActed(TestGame game, Player controller, string action, List<KeywordActionEvent> seen, params (Player Seat, string Before)[] others)
    {
        seen.Should().NotBeEmpty().And.OnlyContain(e => e.Action == action && e.Player == controller, "the action is the controller's alone");
        foreach (var (seat, before) in others) Holds(seat).Should().Be(before, $"{seat.Name} is not reached");
        game.Players.Should().HaveCount(3);
    }

    [Fact]
    [ProvesFamily("line." + F.Scry, Scenario.ThreeSeats)]
    public async Task Scry_ByTheThirdSeat_LooksAtItsOwnLibraryOnly()
    {
        using var game = new TestGame(Deck(), bob: Deck(), carol: Deck());
        var seen = game.Record<KeywordActionEvent>();
        var top = game.Carol.Zones.Library.GetCards().Take(2).ToList();
        var (alice, bob) = (Holds(game.Alice), Holds(game.Bob));
        game.Script(game.Carol).QueueScryDecision(new ScryAction.ScryDecision([top[0]], []));

        await Cast(game, game.Carol, "Opt");
        await game.ResolveAsync();

        game.Carol.Zones.Library.GetCards().Last().Should().BeSameAs(top[0], "the card scried away is on the bottom of her library");
        game.Carol.Zones.Hand.GetCards().Should().ContainSingle().Which.Should().BeSameAs(top[1]);
        OnlyTheControllerActed(game, game.Carol, F.Scry, seen, (game.Alice, alice), (game.Bob, bob));
    }

    [Fact]
    [ProvesFamily("line." + F.Surveil, Scenario.ThreeSeats)]
    public async Task Surveil_ByTheThirdSeat_LooksAtItsOwnLibraryOnly()
    {
        using var game = new TestGame(Deck(), bob: Deck(), carol: Deck());
        var seen = game.Record<KeywordActionEvent>();
        var top = game.Carol.Zones.Library.GetCards().First();
        var (alice, bob) = (Holds(game.Alice), Holds(game.Bob));
        game.Script(game.Carol).QueueSurveilDecision(new SurveilAction.SurveilDecision([top], []));

        await game.EnterAsync(game.Carol, "Shore Lurker");
        await game.ResolveAsync();

        game.Carol.Zones.Graveyard.GetCards().Should().ContainSingle().Which.Should().BeSameAs(top);
        OnlyTheControllerActed(game, game.Carol, F.Surveil, seen, (game.Alice, alice), (game.Bob, bob));
    }

    [Fact]
    [ProvesFamily("line." + F.Explore, Scenario.ThreeSeats)]
    public async Task Explore_ByThePermanentOfTheThirdSeat_RevealsFromItsControllersLibraryOnly()
    {
        using var game = new TestGame(Deck(), bob: Deck(), carol: Deck());
        var seen = game.Record<KeywordActionEvent>();
        var (alice, bob) = (Holds(game.Alice), Holds(game.Bob));

        // The top card is a land: it goes to her hand, and the creature gets no counter.
        var walker = (Creature)await game.EnterAsync(game.Carol, "Merfolk Branchwalker");
        await game.ResolveAsync();

        game.Carol.Zones.Hand.GetCards().Should().ContainSingle().Which.Name.Should().Be("Mountain");
        walker.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        OnlyTheControllerActed(game, game.Carol, F.Explore, seen, (game.Alice, alice), (game.Bob, bob));
    }

    [Fact]
    [ProvesFamily("line." + F.Connive, Scenario.ThreeSeats)]
    public async Task Connive_ByThePermanentOfTheThirdSeat_DrawsAndDiscardsForItsControllerOnly()
    {
        using var game = new TestGame(Deck(), bob: Deck(), carol: Deck());
        var seen = game.Record<KeywordActionEvent>();
        var bears = (Creature)game.Place(game.Carol, "Grizzly Bears");
        var (alice, bob) = (Holds(game.Alice), Holds(game.Bob));
        game.Script(game.Carol).QueueTargets([bears]);
        game.Script(game.Carol).QueueFromHand(hand => hand.Single());

        await game.EnterAsync(game.Carol, "Mob Lookout");
        await game.ResolveAsync();

        // The top card, Mountain, was drawn and discarded: a land gives no counter.
        game.Carol.Zones.Graveyard.GetCards().Should().ContainSingle().Which.Name.Should().Be("Mountain");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        OnlyTheControllerActed(game, game.Carol, F.Connive, seen, (game.Alice, alice), (game.Bob, bob));
    }

    [Fact]
    [ProvesFamily("line." + F.Amass, Scenario.ThreeSeats)]
    public async Task Amass_ByTheThirdSeat_GrowsItsOwnArmyOnly()
    {
        using var game = new TestGame(Deck(), bob: Deck(), carol: Deck());
        var seen = game.Record<KeywordActionEvent>();
        var theirs = AmassAction.AmassAsync(game.Bob, CardSubtype.Orc, 2);
        (await theirs).Should().NotBeNull();
        var bobsArmy = AmassAction.ArmiesOf(game.Bob).Single();
        seen.Clear();
        var (alice, bob) = (Holds(game.Alice), Holds(game.Bob));

        await game.EnterAsync(game.Carol, "Aven Eternal");
        await game.ResolveAsync();

        var army = AmassAction.ArmiesOf(game.Carol).Should().ContainSingle().Subject;
        army.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        bobsArmy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2, "another seat's Army is not \"an Army you control\"");
        OnlyTheControllerActed(game, game.Carol, F.Amass, seen, (game.Alice, alice), (game.Bob, bob));
    }

    [Fact]
    [ProvesFamily("line." + F.Adapt, Scenario.ThreeSeats)]
    public async Task Adapt_ByThePermanentOfTheThirdSeat_PutsCountersOnItAlone()
    {
        using var game = new TestGame(Deck(), bob: Deck(), carol: Deck());
        var seen = game.Record<KeywordActionEvent>();
        var eel = (Creature)game.Place(game.Carol, "Skitter Eel");
        var others = (Holds(game.Alice), Holds(game.Bob));
        game.AddMana(game.Carol, "2U");

        (await game.ActivateAsync(game.Carol, eel.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await game.ResolveAsync();

        eel.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        OnlyTheControllerActed(game, game.Carol, F.Adapt, seen, (game.Alice, others.Item1), (game.Bob, others.Item2));
    }

    [Fact]
    [ProvesFamily("line." + F.Populate, Scenario.ThreeSeats)]
    public async Task Populate_ByTheThirdSeat_CopiesItsOwnTokenOnly()
    {
        using var game = new TestGame(Deck(), bob: Deck(), carol: Deck());
        game.SetTurn(game.Carol);
        var seen = game.Record<KeywordActionEvent>();
        await Cast(game, game.Carol, "Raise the Alarm");
        await game.ResolveAsync();
        await Cast(game, game.Bob, "Raise the Alarm");
        await game.ResolveAsync();
        seen.Clear();
        var (alice, bob) = (Holds(game.Alice), Holds(game.Bob));
        game.Script(game.Carol).QueueFromBattlefield(tokens => tokens[0]);

        await Cast(game, game.Carol, "Wake the Reflections");
        await game.ResolveAsync();

        Soldiers(game.Carol).Should().HaveCount(3, "her two Soldiers and a copy of one of them");
        Soldiers(game.Bob).Should().HaveCount(2, "another seat's tokens are not hers to copy");
        OnlyTheControllerActed(game, game.Carol, F.Populate, seen, (game.Alice, alice), (game.Bob, bob));
    }

    // ── Copy (CR 707): a copy of the permanent has its abilities, so it takes the action too ──

    /// <summary>Clone enters as a copy of the named creature (CR 707.9, 614.12).</summary>
    private static async Task<Creature> CopyOf(TestGame game, Player player, string name)
    {
        var clone = game.Place(player, "Clone", ZoneType.Hand);
        game.AddMana(player, "3U");
        game.Script(player).QueueChoice(options => [.. options.OfType<ICard>().Where(c => c.Name == name).Take(1).Cast<object>()]);
        (await game.CastAsync(player, clone)).Should().BeTrue("Clone is cast");
        await game.ResolveAsync();
        clone.Zone.Should().Be(ZoneType.Battlefield);
        return (Creature)clone;
    }

    [Fact]
    [ProvesFamily("line." + F.Explore, Scenario.Copy)]
    public async Task Explore_ACopyOfThePermanent_ExploresToo()
    {
        using var game = new TestGame(new(Deck: ["Lightning Bolt", "Shock", "Mountain"]));
        var seen = game.Record<KeywordActionEvent>();
        game.Place(game.Alice, "Merfolk Branchwalker");

        var copy = await CopyOf(game, game.Alice, "Merfolk Branchwalker");

        game.Services.Effects.Compute(copy).Name.Should().Be("Merfolk Branchwalker");
        seen.Should().ContainSingle(e => e.Action == F.Explore, "the copy's own \"when this creature enters\" ability");
        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "a nonland card was revealed");
    }

    [Fact]
    [ProvesFamily("line." + F.Connive, Scenario.Copy)]
    public async Task Connive_ACopyOfThePermanent_ConnivesToo()
    {
        using var game = new TestGame(new(Deck: ["Lightning Bolt", "Mountain"]));
        var seen = game.Record<KeywordActionEvent>();
        game.Place(game.Alice, "Mob Lookout");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueTargets([bears]);
        game.Script(game.Alice).QueueFromHand(hand => hand.Single());

        await CopyOf(game, game.Alice, "Mob Lookout");

        seen.Should().ContainSingle(e => e.Action == F.Connive, "the copy's own enters ability");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "Lightning Bolt, a nonland card, was discarded");
    }

    [Fact]
    [ProvesFamily("line." + F.Adapt, Scenario.Copy)]
    public async Task Adapt_ACopyOfThePermanent_AdaptsToo()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        game.Place(game.Alice, "Skitter Eel");

        var copy = await CopyOf(game, game.Alice, "Skitter Eel");
        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, copy.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue("the copy has the ability");
        await game.ResolveAsync();

        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        seen.Should().ContainSingle(e => e.Action == F.Adapt && e.Objects.Single() == copy);
    }

    [Fact]
    [ProvesFamily("line." + F.Exert, Scenario.Copy)]
    public async Task Exert_ACopyOfThePermanent_CanBeExertedToo()
    {
        using var game = new TestGame(Deck(), Deck());
        var seen = game.Record<KeywordActionEvent>();
        game.Place(game.Alice, "Glorybringer");
        var bears = (Creature)game.Place(game.Bob, "Grizzly Bears");
        var copy = await CopyOf(game, game.Alice, "Glorybringer");

        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(copy, game.Bob)]));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueTargets([bears]);
        await game.RunTurnAsync(game.Alice, turn: 3);

        seen.Should().ContainSingle(e => e.Action == F.Exert && e.Objects.Single() == copy);
        copy.IsTapped.Should().BeTrue();
    }

    private static List<Permanent> Soldiers(Player player) =>
        player.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken && p.Name == "Soldier").ToList();
}
