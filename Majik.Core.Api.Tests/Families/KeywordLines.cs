using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// What the families of a keyword's or a one-sentence line share (#5000):
/// how a printed line is read without its reminder text, how a printed cost
/// becomes mana or lands for a game, and one combat of a game's turn.
/// </summary>
internal static class KeywordLines
{
    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.CultureInvariant);

    private static readonly Regex Symbol = new(@"\{([^{}]+)\}", RegexOptions.CultureInvariant);

    /// <summary>The line without its reminder text, which is not rules text (CR 207.2).</summary>
    public static string Bare(string text) => Reminder.Replace(text, "").Trim();

    /// <summary>Whether the card has one face (no split, adventure, transforming or modal card).</summary>
    public static bool HasOneFace(CardEntity row) => !row.TypeLine.Contains("//", StringComparison.Ordinal);

    /// <summary>Whether the card's type line, before the dash, names the card type.</summary>
    public static bool IsA(CardEntity row, string cardType) =>
        row.TypeLine.Split('—')[0].Contains(cardType, StringComparison.Ordinal);

    /// <summary>The symbols of a printed cost: "{1}{U/B}" is ["1", "U/B"].</summary>
    public static IReadOnlyList<string> Symbols(string? cost) =>
        Symbol.Matches(cost ?? "").Select(m => m.Groups[1].Value).ToList();

    /// <summary>
    /// The ways to pay a printed mana cost with mana alone, each as mana for a
    /// pool ("1U"): one for each colour of a hybrid symbol (CR 107.4e), and the
    /// colour of a Phyrexian symbol (CR 107.4f). A cost with no hybrid symbol
    /// has one way.
    /// </summary>
    public static IReadOnlyList<string> WaysToPay(string? cost)
    {
        var ways = new List<string> { "" };
        foreach (var symbol in Symbols(cost))
        {
            var halves = symbol.EndsWith("/P", StringComparison.Ordinal) ? [symbol[..^2]] : symbol.Split('/');
            ways = ways.SelectMany(w => halves.Select(h => w + h)).ToList();
        }
        return ways;
    }

    /// <summary>The first way to pay a printed mana cost, as mana for a pool.</summary>
    public static string Mana(string? cost) => WaysToPay(cost)[0];

    /// <summary>One mana less than <paramref name="mana"/>: a generic mana
    /// when it has one, else its last coloured mana ("" is no mana at all).
    /// Null when <paramref name="mana"/> is already no mana.</summary>
    public static string? OneShort(string mana)
    {
        var generic = Regex.Match(mana, @"^\d+", RegexOptions.CultureInvariant);
        var rest = mana[generic.Length..];
        var n = generic.Success ? int.Parse(generic.Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        if (n > 0) return (n == 1 ? "" : (n - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)) + rest;
        return rest.Length == 0 ? null : rest[..^1];
    }

    /// <summary>What the game offers <paramref name="player"/> to do now (CR
    /// 117.1): the actions a client shows and the bot chooses among.</summary>
    public static Majik.Core.Api.Dtos.LegalActionsDto Offer(TestGame game, Player player) =>
        PriorityLegalActions.Build(game.Context(player));

    /// <summary>
    /// The targets the game offered while <paramref name="act"/> cast or
    /// activated something with one target (CR 115.1, 601.2c). What may be
    /// targeted is read from the question the seat was asked, so a game proves
    /// what is no target without answering with it: the decisions channel
    /// reports such an answer as a fault of the seat (#4610).
    /// </summary>
    public static async Task<IReadOnlyList<object>> TargetsOffered(TestGame game, Func<Task<bool>> act)
    {
        var asked = new List<ChooseTargets>();
        void Note(DecisionLogEntry entry)
        {
            if (entry.Decision is ChooseTargets targets) asked.Add(targets);
        }

        game.Services.Decisions.Decided += Note;
        var done = await act();
        game.Services.Decisions.Decided -= Note;
        done.Should().BeTrue("it is announced with a legal target");
        return asked.Should().ContainSingle("its one target is asked for once").Subject.Candidates();
    }

    /// <summary>Mana in a player's pool; "" adds none.</summary>
    public static void Give(TestGame game, Player player, string mana)
    {
        if (mana.Length > 0) game.AddMana(player, mana);
    }

    private static readonly Dictionary<char, string> BasicFor = new()
    {
        ['W'] = "Plains", ['U'] = "Island", ['B'] = "Swamp", ['R'] = "Mountain", ['G'] = "Forest", ['C'] = "Wastes",
    };

    /// <summary>Basic lands that pay a printed mana cost: one for each
    /// coloured symbol (the first colour of a hybrid one), a Wastes for each
    /// generic mana.</summary>
    public static IEnumerable<string> LandsFor(string? cost)
    {
        foreach (var s in Symbols(cost))
        {
            if (int.TryParse(s, out var generic))
                for (var i = 0; i < generic; i++) yield return "Wastes";
            else if (s != "X")
                yield return BasicFor[s.First(BasicFor.ContainsKey)];
        }
    }

    /// <summary>A library to draw from: a game's turn draws, and a player who
    /// cannot loses (CR 704.5b).</summary>
    public static readonly string[] Library = ["Forest", "Island", "Swamp", "Mountain", "Plains", "Wastes"];

    /// <summary>What one combat did.</summary>
    public sealed record Fought(
        List<CreatureAttacksEvent> Attacks, List<CreatureBlocksEvent> Blocks, List<CombatDamageDealtEvent> Damage)
    {
        public bool Attacked(Permanent creature) => Attacks.Any(a => ReferenceEquals(a.Attacker, creature));

        public bool Blocked(Permanent blocker, Permanent attacker) =>
            Blocks.Any(b => ReferenceEquals(b.Blocker, blocker) && ReferenceEquals(b.BlockedAttacker, attacker));

        public int DealtBy(Permanent source, object target) => Damage
            .Where(d => ReferenceEquals(d.Source, source) && (ReferenceEquals(d.TargetCard, target) || ReferenceEquals(d.TargetPlayer, target)))
            .Sum(d => d.Amount);
    }

    /// <summary>One turn of <paramref name="attacker"/>'s: the creatures are
    /// declared as attackers and the blocks as blocks (CR 508.1, 509.1).</summary>
    public static async Task<Fought> Fight(
        TestGame g, Player attacker, IReadOnlyList<Permanent> attackers, params (Permanent Blocker, Permanent Attacker)[] blocks)
    {
        var defender = attacker == g.Alice ? g.Bob : g.Alice;
        var attacks = g.Record<CreatureAttacksEvent>();
        var blocked = g.Record<CreatureBlocksEvent>();
        var damage = g.Record<CombatDamageDealtEvent>();
        g.Script(attacker).QueueAttackers(new CombatPlan(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList()));
        g.Script(defender).QueueBlockers(new BlockPlan(blocks.Select(b => new BlockerDeclaration(b.Blocker, b.Attacker)).ToList()));
        await g.RunTurnAsync(attacker);
        return new Fought(attacks, blocked, damage);
    }
}
