using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4927 — every card of the pool that prints a line the amass, adapt,
/// populate or exert family reads (<see cref="KeywordActionFamilies.Read"/>)
/// is played in a real game, and the line must run the family's action with
/// the printed parameters: the printed creature type and number, the printed
/// cost and nothing less, only when its trigger says. This is what lets the
/// card's done record cite the family for the line; the family's mechanism
/// proofs (<see cref="ArmyTokenAndExertMechanismTests"/>) cover the rest.
/// <para>
/// The cards are found in the card data, not listed: the ones that print the
/// action's keyword and that no other rule refuses, with a definition or
/// built from their text (#4937: a card built from its text is proved by its
/// record like any other). A card built from its text joins once each of its
/// other lines has its proof (a family's, or a <c>[Validates]</c> test), so
/// that claiming its line here completes its record; until then nothing shows
/// that the engine builds the rest of it. A new card joins when it has its
/// definition.
/// </para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class ArmyTokenAndExertLinesInAGameTests
{
    private static readonly string[] Families = [F.Amass, F.Adapt, F.Populate, F.Exert];

    /// <summary>Whether <paramref name="family"/> is one of this proof's.</summary>
    public static bool Covers(KeywordActionFamily family) => Families.Contains(family.Name);

    /// <summary>Cards whose line does not hold yet, sorted by name, each value
    /// starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    /// <summary>What a card's other lines need for it to be played: the
    /// targets of a spell whose other sentence has one, the answer to another
    /// line's "you may".</summary>
    private static readonly Dictionary<string, Func<TestGame, object[]>> Targets = new(StringComparer.Ordinal)
    {
        // "Whenever one or more +1/+1 counters are put on this creature, you may create ...": no.
        ["Basking Broodscale"] = game => { game.Script(game.Alice).QueueYesNo(false); return []; },
        // "Return target nonland permanent to its owner's hand."
        ["Callous Dismissal"] = game => [game.Place(game.Bob, "Grizzly Bears")],
        // "Counter target spell unless its controller pays {2}.": the other player's spell, who can't pay.
        ["Crush Dissent"] = game => [game.PushSpell(game.Bob, game.Game.CreateCard(game.Bob, "Grizzly Bears"))],
        // "Target creature gets -3/-0 until end of turn."
        ["Deceive the Messenger"] = game => [game.Place(game.Bob, "Grizzly Bears")],
        // "Counter target spell."
        ["Saruman's Trickery"] = game => [game.PushSpell(game.Bob, game.Game.CreateCard(game.Bob, "Grizzly Bears"))],
    };

    /// <summary>What a card's other lines ask once it has been exerted.</summary>
    private static readonly Dictionary<string, Action<TestGame>> WhenExerted = new(StringComparer.Ordinal)
    {
        // "Whenever you exert a creature, you may discard a card. If you do, draw a card.": no.
        ["Battlefield Scavenger"] = game => game.Script(game.Alice).QueueYesNo(false),
    };

    /// <summary>Whether every other line of a card built from its text has
    /// its proof, so that this proof's lines complete the card's record.</summary>
    private static bool TheRestIsProved(CardEntity row, ISet<(string Card, int Line)> attributed) =>
        Records.Lines(row).Where(l => l.Line > 0).All(l =>
            F.Read(l.Text) is { } action && Covers(action.Family) || attributed.Contains((row.Name, l.Line)));

    private static readonly Lazy<IReadOnlyList<KeywordActionLinesInAGameTests.FamilyLine>> Found = new(() =>
    {
        var attributed = Records.Attributed().Select(a => a.Item1).ToHashSet();
        return EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => F.All.Where(Covers).Any(f => row.ScryfallKeywords.Contains(f.ScryfallKeyword, StringComparer.OrdinalIgnoreCase)))
            .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
            .Where(row => EmbeddedCardRepository.HasFactory(row.Name) || TheRestIsProved(row, attributed))
            .SelectMany(row => Records.Lines(row).Where(l => l.Line > 0)
                .Select(l => F.Read(l.Text) is { } action && Covers(action.Family)
                    ? new KeywordActionLinesInAGameTests.FamilyLine(row.Name, l.Line, action) : null)
                .OfType<KeywordActionLinesInAGameTests.FamilyLine>())
            .OrderBy(f => f.Card, StringComparer.Ordinal).ThenBy(f => f.Line)
            .ToList();
    });

    /// <summary>Every line of a playable card that one of the four families reads.</summary>
    public static IReadOnlyList<KeywordActionLinesInAGameTests.FamilyLine> All => Found.Value;

    /// <summary>The lines this proof claims, as a done record cites them.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims() =>
        All.Where(f => !NotYet.ContainsKey(f.Card)).Select(f => ((f.Card, f.Line), f.Action.Citation));

    public static TheoryData<string, int> Lines()
    {
        var data = new TheoryData<string, int>();
        foreach (var line in All.Where(f => !NotYet.ContainsKey(f.Card))) data.Add(line.Card, line.Line);
        return data;
    }

    private static readonly string[] Library = Enumerable.Repeat("Wastes", 30).ToArray();

    private static string Mana(string? cost) => (cost ?? "").Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    private static int Counters(Permanent permanent) => permanent.Counters.Count(CounterType.PlusOnePlusOne);

    [Theory]
    [MemberData(nameof(Lines))]
    public async Task TheLine_RunsItsActionWithThePrintedParameters(string name, int number)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var line = All.Single(f => f.Card == name && f.Line == number);
        switch (line.Action.Family.Name)
        {
            case F.Amass:
                await Amasses(row, line.Action, anArmyOfAnotherType: false);
                await Amasses(row, line.Action, anArmyOfAnotherType: true);
                break;
            case F.Adapt:
                await Adapts(row, line.Action);
                break;
            case F.Populate:
                await Populates(row, line.Action);
                break;
            case F.Exert:
                await MayBeExertedAsItAttacks(row, exert: true);
                await MayBeExertedAsItAttacks(row, exert: false);
                break;
        }
        if (line.Action.Trigger.Length > 0) await AnotherPermanentDoesNotTriggerIt(row);
    }

    /// <summary>The card is played so that the line happens: a spell is cast,
    /// a permanent with an "enters" line is cast and enters, one with a "dies"
    /// line dies, an ability is activated for its printed cost.</summary>
    private static async Task<ICard> Run(TestGame game, CardEntity row, KeywordActionLine action)
    {
        var spell = row.TypeLine.Contains("Instant", StringComparison.Ordinal) || row.TypeLine.Contains("Sorcery", StringComparison.Ordinal);
        ICard card;
        var targets = Targets.TryGetValue(row.Name, out var choose) ? choose(game) : [];
        if (action.Cost.Length > 0)
        {
            card = game.Place(game.Alice, row.Name);
            var ability = card.Abilities.OfType<ActivatedAbility>()
                .Single(a => a.Effects.Any(e => e is AdaptEffect or PopulateEffect || e.Description.Contains("Adapt", StringComparison.Ordinal)));
            // The printed cost and nothing less (CR 602.2b): one mana short, it is not activated.
            var mana = Mana(action.Cost.Replace(", {T}", "", StringComparison.Ordinal));
            if (mana.Length > 1)
            {
                game.AddMana(game.Alice, mana[1..]);
                (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse($"{row.Name}'s ability costs {action.Cost}");
                game.AddMana(game.Alice, mana[..1]);
            }
            else game.AddMana(game.Alice, mana);
            (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue($"{row.Name}'s ability is activated for {action.Cost}");
            game.Alice.ManaPool.Total.Should().Be(0, $"{row.Name}'s ability costs {action.Cost}");
            if (action.Cost.Contains("{T}", StringComparison.Ordinal)) ((Permanent)card).IsTapped.Should().BeTrue();
        }
        else if (action.Trigger.Contains("dies", StringComparison.Ordinal) && !action.Trigger.Contains("enters", StringComparison.Ordinal))
        {
            card = game.Place(game.Alice, row.Name);
            using (game.Game.EnterScope()) game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);
        }
        else
        {
            card = game.Place(game.Alice, row.Name, ZoneType.Hand);
            game.AddMana(game.Alice, Mana(row.ManaCost));
            (await game.CastAsync(game.Alice, card, targets)).Should().BeTrue(
                $"{row.Name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
            spell.Should().Be(action.Trigger.Length == 0, $"a permanent's instruction is on a trigger or an ability: {row.Name}");
        }
        await game.ResolveAsync();
        return card;
    }

    private static CardSubtype Subtype(KeywordActionLine action) => Enum.Parse<CardSubtype>(action.Subtype[..^1]);

    /// <summary>CR 701.47a — "amass [subtype] N".</summary>
    private static async Task Amasses(CardEntity row, KeywordActionLine action, bool anArmyOfAnotherType)
    {
        using var game = new TestGame(new TestSeat(Deck: Library), new TestSeat(Deck: Library));
        var subtype = Subtype(action);
        Permanent? army = null;
        if (anArmyOfAnotherType)
        {
            using var scope = game.Game.EnterScope();
            army = await AmassAction.AmassAsync(game.Alice, subtype == CardSubtype.Orc ? CardSubtype.Zombie : CardSubtype.Orc, 1);
        }
        // The other player's Army is not hers.
        using (game.Game.EnterScope()) await AmassAction.AmassAsync(game.Bob, subtype, 1);
        var theirs = AmassAction.ArmiesOf(game.Bob).Single();
        var seen = game.Record<KeywordActionEvent>();

        await Run(game, row, action);

        var done = seen.Where(e => e.Action == F.Amass).Should().ContainSingle($"{row.Name}'s printed {action.Citation}").Subject;
        done.Player.Should().BeSameAs(game.Alice);
        done.Amount.Should().Be(action.Amount);
        var amassed = AmassAction.ArmiesOf(game.Alice).Should().ContainSingle().Subject;
        done.Objects.Single().Should().BeSameAs(amassed);
        if (army is not null) amassed.Should().BeSameAs(army, "she had an Army: no token is created");
        amassed.IsToken.Should().BeTrue();
        Counters(amassed).Should().Be(action.Amount + (army is null ? 0 : 1));
        CurrentTypes.HasSubtype(amassed, subtype).Should().BeTrue($"the amassed Army is a {subtype}");
        if (army is null) amassed.Name.Should().Be($"{subtype} Army");
        Counters(theirs).Should().Be(1);
    }

    /// <summary>CR 701.46a — "{cost}: Adapt N."</summary>
    private static async Task Adapts(CardEntity row, KeywordActionLine action)
    {
        using var game = new TestGame(new TestSeat(Deck: Library), new TestSeat(Deck: Library));
        var other = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var seen = game.Record<KeywordActionEvent>();

        var card = (Permanent)await Run(game, row, action);

        seen.Select(e => (e.Action, e.Player, e.Amount, e.Objects.Single())).Should().Equal(
            [(F.Adapt, game.Alice, action.Amount, (ICard)card)], $"{row.Name}'s printed {action.Citation}");
        Counters(card).Should().Be(action.Amount, "\"this permanent\" gets the counters");
        Counters(other).Should().Be(0);
    }

    /// <summary>CR 701.36a — "populate".</summary>
    private static async Task Populates(CardEntity row, KeywordActionLine action)
    {
        using var game = new TestGame(new TestSeat(Deck: Library), new TestSeat(Deck: Library));
        foreach (var player in game.Players)
        {
            var alarm = game.Place(player, "Raise the Alarm", ZoneType.Hand);
            game.AddMana(player, "1W");
            (await game.CastAsync(player, alarm)).Should().BeTrue();
            await game.ResolveAsync();
        }
        var seen = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueFromBattlefield(tokens => tokens[0]);

        await Run(game, row, action);

        var done = seen.Where(e => e.Action == F.Populate).Should().ContainSingle($"{row.Name}'s printed {action.Citation}").Subject;
        done.Player.Should().BeSameAs(game.Alice);
        done.Objects.Should().ContainSingle();
        game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsToken && p.Name == "Soldier").Should().Be(3);
        game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsToken).Should().Be(2);
    }

    /// <summary>CR 701.43d — "You may exert this creature as it attacks."</summary>
    private static async Task MayBeExertedAsItAttacks(CardEntity row, bool exert)
    {
        using var game = new TestGame(new TestSeat(Deck: Library), new TestSeat(Deck: Library));
        var card = (Creature)game.Place(game.Alice, row.Name);
        var other = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var seen = game.Record<KeywordActionEvent>();

        game.Script(game.Alice).QueueAttackers(new CombatPlan(
            [new AttackerDeclaration(card, game.Bob), new AttackerDeclaration(other, game.Bob)]));
        // She is asked once, for this creature and not for the other.
        game.Script(game.Alice).QueueYesNo(exert);
        if (exert && WhenExerted.TryGetValue(row.Name, out var answer)) answer(game);
        await game.RunTurnAsync(game.Alice, turn: 2);

        seen.Where(e => e.Action == F.Exert).Select(e => (e.Player, e.Objects.Single())).Should().Equal(
            exert ? [(game.Alice, (ICard)card)] : [], $"{row.Name}'s printed exert, {(exert ? "taken" : "declined")}");
        card.IsTapped.Should().BeTrue("it attacked");

        await game.RunTurnAsync(game.Bob, turn: 3);
        await game.RunTurnAsync(game.Alice, turn: 4);
        card.IsTapped.Should().Be(exert, "an exerted creature won't untap during its controller's next untap step");
        other.IsTapped.Should().BeFalse();
    }

    /// <summary>The line is "this" permanent's trigger: nothing happens when
    /// another one enters or dies.</summary>
    private static async Task AnotherPermanentDoesNotTriggerIt(CardEntity row)
    {
        using var game = new TestGame(new TestSeat(Deck: Library));
        game.Place(game.Alice, row.Name);
        var seen = game.Record<KeywordActionEvent>();
        var other = await game.EnterAsync(game.Alice, "Grizzly Bears");
        await game.EnterAsync(game.Alice, "Wastes");
        await game.ResolveAsync();
        using (game.Game.EnterScope()) game.Services.Zones.MoveCard(other, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();

        seen.Should().BeEmpty($"{row.Name}'s trigger is its own");
    }
}
