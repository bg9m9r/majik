using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4928 — every card of the pool that prints a line the bolster or discover
/// family reads (<see cref="KeywordActionFamilies.Read"/>) is played in a real
/// game, and the line must run the family's action with the printed number,
/// for the printed cost and nothing less, only when its trigger says. This is
/// what lets the card's done record cite the family for the line; the
/// family's mechanism proofs (<see cref="BolsterAndDiscoverMechanismTests"/>)
/// cover the rest.
/// <para>
/// The cards are found in the card data, not listed, by the rule of
/// <see cref="ArmyTokenAndExertLinesInAGameTests"/>: a card built from its
/// text joins once each of its other lines has its proof.
/// </para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BolsterAndDiscoverLinesInAGameTests
{
    private static readonly string[] Families = [F.Bolster, F.Discover];

    /// <summary>Whether <paramref name="family"/> is one of this proof's.</summary>
    public static bool Covers(KeywordActionFamily family) => Families.Contains(family.Name);

    /// <summary>Cards whose line does not hold yet, sorted by name, each value
    /// starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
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

    /// <summary>Every line of a playable card that one of the two families reads.</summary>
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
            case F.Bolster:
                await Bolsters(row, line.Action);
                break;
            case F.Discover:
                await Discovers(row, line.Action, cast: true);
                await Discovers(row, line.Action, cast: false);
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
        if (action.Cost.Length > 0)
        {
            card = game.Place(game.Alice, row.Name);
            var ability = card.Abilities.OfType<ActivatedAbility>().Single(a => a.Effects.Any(e => e is BolsterEffect));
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
            var targets = Targets.TryGetValue(row.Name, out var choose) ? choose(game) : [];
            (await game.CastAsync(game.Alice, card, targets)).Should().BeTrue(
                $"{row.Name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
            spell.Should().Be(action.Trigger.Length == 0, $"a permanent's instruction is on a trigger or an ability: {row.Name}");
        }
        await game.ResolveAsync();
        return card;
    }

    /// <summary>CR 701.39a — "bolster N": the counters go on her creature with
    /// the least toughness, whatever the card itself is.</summary>
    private static async Task Bolsters(CardEntity row, KeywordActionLine action)
    {
        using var game = new TestGame(new TestSeat(Deck: Library), new TestSeat(Deck: Library));
        var giant = (Creature)game.Place(game.Alice, "Hill Giant");
        var least = (Creature)game.Place(game.Alice, "Memnite");
        // The other player's creature with less toughness still is not hers.
        var theirs = (Creature)game.Place(game.Bob, "Memnite");
        var seen = game.Record<KeywordActionEvent>();

        var card = await Run(game, row, action);

        var done = seen.Where(e => e.Action == F.Bolster).Should().ContainSingle($"{row.Name}'s printed {action.Citation}").Subject;
        done.Player.Should().BeSameAs(game.Alice);
        done.Amount.Should().Be(action.Amount);
        done.Objects.Should().Equal([least], "the 1/1 has the least toughness among her creatures");
        Counters(least).Should().Be(action.Amount);
        least.Toughness.Should().Be(1 + action.Amount);
        Counters(giant).Should().Be(0);
        Counters(theirs).Should().Be(0);
        if (card is Permanent permanent) Counters(permanent).Should().Be(0);
        game.Script(game.Alice).TargetRequestsSeen.Should().BeEmpty("bolster targets nothing (CR 115.10a)");
    }

    /// <summary>A creature card with no text and mana value
    /// <paramref name="manaValue"/>, and not a new card: one of those has no
    /// definition, and a free cast refuses it (#4633).</summary>
    private static string Vanilla(int manaValue) =>
        EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(r => r.Cmc == manaValue && r.Layout == "normal" && string.IsNullOrWhiteSpace(r.OracleText) && r.JoinedPool is null
                && r.TypeLine.StartsWith("Creature", StringComparison.Ordinal))
            .Select(r => r.Name).Order(StringComparer.Ordinal).First();

    /// <summary>What a card's other lines need for it to be played.</summary>
    private static readonly Dictionary<string, Func<TestGame, object[]>> Targets = new(StringComparer.Ordinal)
    {
    };

    /// <summary>CR 701.57a — "discover N": a card of mana value N + 1 is passed
    /// over, the one of mana value N is cast free or put into her hand.</summary>
    private static async Task Discovers(CardEntity row, KeywordActionLine action, bool cast)
    {
        var (over, hit) = (Vanilla(action.Amount + 1), Vanilla(action.Amount));
        using var game = new TestGame(
            new TestSeat(Deck: ["Wastes", over, hit, .. Library]), new TestSeat(Deck: [hit, .. Library]));
        var seen = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueYesNo(cast);

        await Run(game, row, action);

        var done = seen.Where(e => e.Action == F.Discover).Should().ContainSingle($"{row.Name}'s printed {action.Citation}").Subject;
        done.Player.Should().BeSameAs(game.Alice);
        done.Amount.Should().Be(action.Amount);
        var discovered = done.Objects.Should().ContainSingle().Subject;
        discovered.Name.Should().Be(hit, $"the card of mana value {action.Amount}; the one of {action.Amount + 1} is passed over");
        discovered.Zone.Should().Be(cast ? ZoneType.Battlefield : ZoneType.Hand);
        discovered.Controller.Should().BeSameAs(game.Alice);
        game.Alice.Zones.Exile.GetCards().Should().BeEmpty();
        var library = game.Alice.Zones.Library.GetCards().Select(c => c.Name).ToList();
        library.Should().HaveCount(Library.Length + 2);
        library.Skip(Library.Length).Should().BeEquivalentTo(["Wastes", over], "the rest go on the bottom");
        game.Bob.Zones.Library.GetCards().Should().HaveCount(Library.Length + 1, "\"your library\"");
        game.Alice.ManaPool.Total.Should().Be(0);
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
