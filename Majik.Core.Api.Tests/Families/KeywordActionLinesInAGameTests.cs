using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4888 — every card with a definition that prints a line a keyword action
/// family reads (<see cref="KeywordActionFamilies.Read"/>) is played in a real
/// game, and the line must run the family's action with the printed parameters:
/// the right player, the printed number (also with an empty library), only when
/// its trigger says, and nothing the card does not print. This is what lets the
/// card's done record cite the family for the line; the family's mechanism
/// proofs (<see cref="KeywordActionMechanismTests"/>) cover the rest. A new
/// card of such a line is picked up from the card data.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class KeywordActionLinesInAGameTests
{
    /// <summary>Cards whose line does not hold yet, sorted by name, each value
    /// starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Archive Trap"] = "#4877 the engine refuses it: its alternative cost is never offered",
        ["Brazen Buccaneers"] = "#5391 a game builds it with no \"When this creature enters, it explores.\" trigger",
        ["Core Prowler"] = "#5391 a game builds it with no \"When this creature dies, proliferate.\" trigger",
        ["Crow of Dark Tidings"] = "#5391 a game builds it with no \"When this creature enters or dies, mill N cards.\" trigger",
        ["Dire Fleet Interloper"] = "#5391 a game builds it with no \"When this creature enters, it explores.\" trigger",
        ["Emissary of Sunrise"] = "#5391 a game builds it with no \"When this creature enters, it explores.\" trigger",
        ["Excavation Mole"] = "#5391 a game builds it with no \"When this creature enters, mill N cards.\" trigger",
        ["Huatli's Raptor"] = "#5391 a game builds it with no \"When this creature enters, proliferate.\" trigger",
        ["Kinjalli's Dawnrunner"] = "#5391 a game builds it with no \"When this creature enters, it explores.\" trigger",
        ["Queen's Agent"] = "#5391 a game builds it with no \"When this creature enters, it explores.\" trigger",
        ["River Herald Guide"] = "#5391 a game builds it with no \"When this creature enters, it explores.\" trigger",
        ["Scarblade Scout"] = "#5391 a game builds it with no \"When this creature enters, mill N cards.\" trigger",
        ["Siren Lookout"] = "#5391 a game builds it with no \"When this creature enters, it explores.\" trigger",
        ["Sunrise Seeker"] = "#5391 a game builds it with no \"When this creature enters, it explores.\" trigger",
        ["Venomized Cat"] = "#5391 a game builds it with no \"When this creature enters, mill N cards.\" trigger",
        ["Venomous Hierophant"] = "#5391 a game builds it with no \"When this creature enters, mill N cards.\" trigger",
    };

    /// <summary>A line a family reads.</summary>
    public sealed record FamilyLine(string Card, int Line, KeywordActionLine Action);

    private static readonly Lazy<IReadOnlyList<FamilyLine>> Found = new(() => FamilyCards.Rows()
        .Where(row => CardImplementation.IsImplementedInFull(row.Name, out _))
        .SelectMany(row => Records.Lines(row).Where(l => l.Line > 0)
            // Amass, adapt, populate and exert are played by ArmyTokenAndExertLinesInAGameTests (#4927).
            .Select(l => KeywordActionFamilies.Read(l.Text) is { } action && !ArmyTokenAndExertLinesInAGameTests.Covers(action.Family)
                ? new FamilyLine(row.Name, l.Line, action) : null)
            .OfType<FamilyLine>())
        .OrderBy(f => f.Card, StringComparer.Ordinal).ThenBy(f => f.Line)
        .ToList());

    /// <summary>Every line of a card with a definition that a family reads, of
    /// the cards no other rule refuses (a refused card cannot be played here;
    /// it joins when it is implemented).</summary>
    public static IReadOnlyList<FamilyLine> All => Found.Value;

    /// <summary>The lines this proof claims, as a done record cites them.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims() =>
        All.Where(f => !NotYet.ContainsKey(f.Card)).Select(f => ((f.Card, f.Line), f.Action.Citation));

    public static TheoryData<string> Cards()
    {
        var data = new TheoryData<string>();
        foreach (var card in All.Select(f => f.Card).Distinct().Where(c => !NotYet.ContainsKey(c))) data.Add(card);
        return data;
    }

    private static readonly string[] Library = Enumerable.Repeat("Wastes", 30).ToArray();

    private enum Way { Cast, Enters, Dies }

    [Theory]
    [MemberData(nameof(Cards))]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task EveryFamilyLine_RunsItsActionWithThePrintedParameters(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var lines = All.Where(f => f.Card == name).ToList();
        var spell = row.TypeLine.Contains("Instant", StringComparison.Ordinal) || row.TypeLine.Contains("Sorcery", StringComparison.Ordinal);
        var onlyFamilyLines = lines.Count == Records.Lines(row).Count - 1;

        if (spell)
        {
            lines.Should().OnlyContain(l => l.Action.Trigger == "", $"{name} is a spell");
            await Play(row, Way.Cast, lines, onlyFamilyLines, emptyLibraries: false);
            if (lines.Any(l => l.Action.Family.Name is KeywordActionFamilies.Scry or KeywordActionFamilies.Surveil))
                await Play(row, Way.Cast, lines, onlyFamilyLines: false, emptyLibraries: true);
            return;
        }

        lines.Should().OnlyContain(l => l.Action.Trigger != "", $"a permanent's instruction is on a trigger or an ability: {name}");
        foreach (var way in new[] { Way.Enters, Way.Dies })
        {
            var fire = lines.Where(l => l.Action.Trigger.Contains(way == Way.Enters ? "enters" : "dies", StringComparison.Ordinal)).ToList();
            if (fire.Count == 0) continue;
            await Play(row, way, fire, onlyFamilyLines && fire.Count == lines.Count, emptyLibraries: false);
            if (fire.Any(l => l.Action.Family.Name is KeywordActionFamilies.Scry or KeywordActionFamilies.Surveil))
                await Play(row, way, fire, onlyFamilyLines: false, emptyLibraries: true);
        }
        await AnotherPermanentDoesNotTriggerIt(row);
    }

    private static string Mana(string? cost) => (cost ?? "").Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    private static async Task Play(CardEntity row, Way way, IReadOnlyList<FamilyLine> lines, bool onlyFamilyLines, bool emptyLibraries)
    {
        var library = emptyLibraries ? [] : Library;
        using var game = new TestGame(new TestSeat(Deck: library), new TestSeat(Deck: library), new TestSeat(Deck: library));
        Creature? mine = null, theirs = null;
        var targets = new List<object>();
        foreach (var line in lines)
        {
            if (line.Action.Family.Name == KeywordActionFamilies.Fight)
            {
                mine = (Creature)game.Place(game.Alice, "Craw Wurm");
                theirs = (Creature)game.Place(game.Bob, "Grizzly Bears");
                targets.Add(mine);
                targets.Add(theirs);
            }
            else if (line.Action.Who.StartsWith("target", StringComparison.Ordinal)) targets.Add(game.Bob);
        }

        // Another line's target (Jace's Scrutiny); what that line does is its own family's proof.
        if ((row.OracleText ?? "").Contains("Target creature gets", StringComparison.Ordinal))
            targets.Add(game.Place(game.Bob, "Grizzly Bears"));

        var land = row.TypeLine.Contains("Land", StringComparison.Ordinal);
        var card =game.Place(game.Alice, row.Name, way == Way.Dies ? ZoneType.Battlefield : ZoneType.Hand);
        var seen = game.Record<KeywordActionEvent>();
        var life = game.Players.Select(p => p.LifeTotal).ToList();

        // The choice of a scry or surveil is the player's (CR 701.22a, 701.25a):
        // Alice keeps every card she looks at, in the other order. A line that
        // does not ask her puts them all away, which is what happens unasked.
        IReadOnlyList<ICard> kept = [];
        if (!emptyLibraries && lines[0].Action.Family.Name is KeywordActionFamilies.Scry or KeywordActionFamilies.Surveil
            && lines.Count(l => l.Action.Family.Name is KeywordActionFamilies.Scry or KeywordActionFamilies.Surveil) == 1)
        {
            kept = game.Alice.Zones.Library.GetCards().Take(lines[0].Action.Amount).Reverse().ToList();
            if (lines[0].Action.Family.Name == KeywordActionFamilies.Scry)
                game.Script(game.Alice).QueueScryDecision(new ScryAction.ScryDecision([], kept));
            else
                game.Script(game.Alice).QueueSurveilDecision(new SurveilAction.SurveilDecision([], kept));
        }

        switch (way)
        {
            case Way.Dies:
                using (game.Game.EnterScope()) game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Graveyard);
                break;
            case Way.Enters when land:
                (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(card))).Should().BeTrue($"{row.Name} is played");
                break;
            default:
                game.AddMana(game.Alice, Mana(row.ManaCost));
                // The printed targets are the only ones (CR 115.1): not its
                // caster for "target opponent", not the two creatures swapped.
                if (lines.Any(l => l.Action.Who == "target opponent"))
                    (await game.CastAsync(game.Alice, card, game.Alice)).Should().BeFalse($"{row.Name} targets an opponent");
                if (mine is not null) await TheCreaturesCannotBeSwapped(row);
                (await game.CastAsync(game.Alice, card, targets.ToArray())).Should().BeTrue(
                    $"{row.Name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
                break;
        }
        await game.ResolveAsync();

        var expected = lines.SelectMany(line => Performers(game, line.Action).Select(p => (line.Action.Family.Name, p, line.Action.Family.Name == KeywordActionFamilies.Fight ? 1 : line.Action.Amount))).ToList();
        seen.Select(e => (e.Action, e.Player, e.Amount)).Should().Equal(expected,
            $"{row.Name}'s printed {string.Join(" / ", lines.Select(l => l.Action.Citation))}{(emptyLibraries ? " with empty libraries" : "")}");
        if (emptyLibraries) return;

        foreach (var (line, done) in lines.SelectMany(l => Performers(game, l.Action).Select(_ => l)).Zip(seen))
        {
            switch (line.Action.Family.Name)
            {
                case KeywordActionFamilies.Scry or KeywordActionFamilies.Surveil:
                    done.Objects.Should().HaveCount(line.Action.Amount, "it looks at the printed number of cards");
                    break;
                case KeywordActionFamilies.Mill:
                    done.Objects.Should().HaveCount(line.Action.Amount).And.OnlyContain(c => c.Zone == ZoneType.Graveyard);
                    break;
                case KeywordActionFamilies.Fight:
                    done.Objects.Should().Equal(mine!, theirs!);
                    theirs!.Zone.Should().Be(ZoneType.Graveyard);
                    break;
                case KeywordActionFamilies.Investigate:
                    done.Objects.Single().Zone.Should().Be(ZoneType.Battlefield);
                    break;
                case KeywordActionFamilies.Explore:
                    done.Objects.Single().Should().BeSameAs(card, "\"it\" is this permanent");
                    break;
            }
        }

        if (kept.Count > 0)
        {
            // A later line of the card may draw from the top; what is left of
            // the kept cards is on top of the library, in her order.
            var left = kept.Where(c => c.Zone == ZoneType.Library).ToList();
            kept.Should().OnlyContain(c => c.Zone == ZoneType.Library || c.Zone == ZoneType.Hand, $"{row.Name} lets its controller keep the cards");
            game.Alice.Zones.Library.GetCards().Take(left.Count).Should().Equal(left, $"{row.Name} puts the kept cards back in the chosen order");
        }

        if (!onlyFamilyLines) return;
        // Nothing the card does not print.
        game.Players.Select(p => p.LifeTotal).Should().Equal(life);
        var explored = seen.Any(e => e.Action == KeywordActionFamilies.Explore);
        game.Alice.Zones.Hand.GetCards().Should().HaveCount(explored ? 1 : 0);
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
        var clues = seen.Count(e => e.Action == KeywordActionFamilies.Investigate);
        var milled = seen.Where(e => e.Action == KeywordActionFamilies.Mill).Sum(e => e.Objects.Count);
        var surveilled = seen.Where(e => e.Action == KeywordActionFamilies.Surveil).SelectMany(e => e.Objects).Count(c => c.Zone == ZoneType.Graveyard);
        game.Players.Sum(p => p.Zones.Library.GetCards().Count()).Should().Be(3 * library.Length - milled - surveilled - (explored ? 1 : 0));
        game.Alice.Zones.Battlefield.GetCards().Count(c => c != card && c != mine).Should().Be(clues);
    }

    /// <summary>"Target creature you control fights target creature you don't
    /// control": neither target can be the other player's (CR 115.1).</summary>
    private static async Task TheCreaturesCannotBeSwapped(CardEntity row)
    {
        using var game = new TestGame();
        var mine = game.Place(game.Alice, "Craw Wurm");
        var theirs = game.Place(game.Bob, "Grizzly Bears");
        var card = game.Place(game.Alice, row.Name, ZoneType.Hand);
        game.AddMana(game.Alice, Mana(row.ManaCost));

        (await game.CastAsync(game.Alice, card, theirs, mine)).Should().BeFalse($"{row.Name} names whose creature each is");
    }

    /// <summary>Who performs the action, in the order the engine does it.</summary>
    private static IEnumerable<Player> Performers(TestGame game, KeywordActionLine action) => action.Who switch
    {
        "target player" or "target opponent" => [game.Bob],
        "each opponent" => [game.Bob, game.Players[2]],
        "each player" => game.Players,
        _ => [game.Alice],
    };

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
