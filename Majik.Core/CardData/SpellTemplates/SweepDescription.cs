using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #4005 — which creatures an "all" / "each" effect names, read from the
/// words of its text: "creatures", "non-Pirate creature", "Dragon
/// creatures", "creature without flying", "creatures that entered this
/// turn", "creatures [with mana value 2 or less]", "creature your opponents
/// control", "attacking creatures", "creature except for creatures you
/// control with flying". Together with <see cref="EveryBattlefield"/> it is
/// the one selector the sweep templates use: the battlefield gives every
/// player's permanents, this gives the ones the text names.
/// <para>
/// <see cref="Parse"/> returns null for a description it cannot read, and a
/// template then does not bind: a sweep that cannot tell which creatures it
/// names must not choose a different set (it used to destroy, damage or
/// shrink every creature its caster controlled, whatever the text said).
/// </para>
/// </summary>
public sealed class SweepDescription
{
    private readonly List<Func<Creature, Player, TurnState?, bool>> _tests;

    private SweepDescription(string text, List<Func<Creature, Player, TurnState?, bool>> tests)
    {
        Text = text;
        _tests = tests;
    }

    /// <summary>The description as read ("creature" for every creature).</summary>
    public string Text { get; }

    /// <summary>Every creature.</summary>
    public static SweepDescription Every { get; } = new("creature", new());

    /// <summary>Whether <paramref name="creature"/> is one the description
    /// names, for an effect controlled by <paramref name="controller"/>;
    /// <paramref name="turn"/> answers "entered this turn" (none did when
    /// it is null).</summary>
    public bool Matches(Creature creature, Player controller, TurnState? turn) =>
        _tests.All(t => t(creature, controller, turn));

    /// <summary>The creatures, among every player's battlefield, that the
    /// description names: a snapshot taken before the effect acts.</summary>
    public List<Creature> Select(Player caster, ChosenSpellParams? chosen, TurnState? turn) =>
        EveryBattlefield.Creatures(caster, chosen).Where(c => Matches(c, caster, turn)).ToList();

    private static readonly Regex Except = new(
        @"^(?<head>.+?)\s+except\s+for\s+(?<tail>.+)$", RegexOptions.IgnoreCase);

    private static readonly Regex Shape = new(
        @"^(?<pre>(?:[\w-]+\s+)*?)creatures?\b(?<rest>.*)$", RegexOptions.IgnoreCase);

    private static readonly (Regex Clause, Func<Match, Func<Creature, Player, TurnState?, bool>> Test)[] Clauses =
    [
        (new(@"^you\s+control\b", RegexOptions.IgnoreCase),
            _ => (c, you, _) => ReferenceEquals(c.Controller, you)),
        (new(@"^(?:your\s+opponents\s+control|an\s+opponent\s+controls|you\s+don't\s+control)\b", RegexOptions.IgnoreCase),
            _ => (c, you, _) => !ReferenceEquals(c.Controller, you)),
        (new(@"^without\s+flying\b", RegexOptions.IgnoreCase),
            _ => (c, _, _) => !CombatAbilities.HasFlying(c)),
        (new(@"^with\s+flying\b", RegexOptions.IgnoreCase),
            _ => (c, _, _) => CombatAbilities.HasFlying(c)),
        (new(@"^that\s+entered(?:\s+the\s+battlefield)?\s+this\s+turn\b", RegexOptions.IgnoreCase),
            _ => (c, _, turn) => turn?.PermanentsEnteredThisTurn.Contains(c) == true),
        (new(@"^\[?with\s+mana\s+value\s+(?<n>\d+)\s+or\s+less\]?", RegexOptions.IgnoreCase),
            m => { var n = int.Parse(m.Groups["n"].Value); return (c, _, _) => c.ManaCostValue.TotalValue <= n; }),
    ];

    private static readonly Regex AfterAllOrEach = new(
        @"\b(?:each|all)\s+(?<desc>[^.\n]*?)(?=\s+and\s+each\b|\s+gets?\s+[+-]\d|\s*,\s*where\b|\s*[.\n]|$)",
        RegexOptions.IgnoreCase);

    /// <summary>The words after the first "all" / "each" at or after
    /// <paramref name="from"/> in <paramref name="oracleText"/>, up to the
    /// end of the clause ("and each player", "get -N/-N", a
    /// definition of X (", where X is ...") and the sentence end close it);
    /// null when there is none.</summary>
    public static string? DescriptionAt(string oracleText, int from)
    {
        var m = AfterAllOrEach.Match(oracleText, from);
        return m.Success ? m.Groups["desc"].Value.Trim() : null;
    }

    /// <summary>The description in <paramref name="text"/> (the words after
    /// "all" / "each", up to the end of the clause), or null when a word of
    /// it is not one this selector reads.</summary>
    public static SweepDescription? Parse(string text)
    {
        var tests = Read(text.Trim());
        return tests is null ? null : new SweepDescription(text.Trim(), tests);
    }

    private static List<Func<Creature, Player, TurnState?, bool>>? Read(string text)
    {
        var except = Except.Match(text);
        if (except.Success)
        {
            var head = Read(except.Groups["head"].Value);
            var tail = Read(except.Groups["tail"].Value);
            if (head is null || tail is null) return null;
            head.Add((c, you, turn) => !tail.All(t => t(c, you, turn)));
            return head;
        }

        var shape = Shape.Match(text);
        if (!shape.Success) return null;
        var tests = new List<Func<Creature, Player, TurnState?, bool>>();
        foreach (var word in shape.Groups["pre"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var test = Word(word);
            if (test is null) return null;
            tests.Add(test);
        }

        var rest = shape.Groups["rest"].Value.Trim();
        while (rest.Length > 0)
        {
            var read = false;
            foreach (var (clause, make) in Clauses)
            {
                var m = clause.Match(rest);
                if (!m.Success) continue;
                tests.Add(make(m));
                rest = rest[m.Length..].Trim();
                read = true;
                break;
            }
            if (!read) return null;
        }
        return tests;
    }

    /// <summary>One modifier word before "creature": a colour, a card type,
    /// "token", "attacking", or a creature type, each with or without "non".</summary>
    private static Func<Creature, Player, TurnState?, bool>? Word(string word)
    {
        var lower = word.ToLowerInvariant();
        var negate = lower.StartsWith("non", StringComparison.Ordinal) && lower.Length > 3;
        var stem = negate ? lower[3..].TrimStart('-') : lower;
        Func<Creature, bool>? test = stem switch
        {
            "white" => c => CardColors.GetColors(c).Contains(ManaColor.White),
            "blue" => c => CardColors.GetColors(c).Contains(ManaColor.Blue),
            "black" => c => CardColors.GetColors(c).Contains(ManaColor.Black),
            "red" => c => CardColors.GetColors(c).Contains(ManaColor.Red),
            "green" => c => CardColors.GetColors(c).Contains(ManaColor.Green),
            "artifact" => c => c.HasType(CardType.Artifact),
            "enchantment" => c => c.HasType(CardType.Enchantment),
            "land" => c => c.HasType(CardType.Land),
            "token" => c => c.IsToken,
            "attacking" when !negate => c => CombatMembershipRegistryProvider.Current.IsAttacking(c),
            _ => Enum.TryParse<CardSubtype>(stem.Replace("-", ""), ignoreCase: true, out var subtype)
                    && char.IsUpper(word[negate ? word.Length - stem.Length : 0])
                ? c => c.HasSubtype(subtype)
                : null,
        };
        if (test is null) return null;
        return negate ? (c, _, _) => !test(c) : (c, _, _) => test(c);
    }
}
