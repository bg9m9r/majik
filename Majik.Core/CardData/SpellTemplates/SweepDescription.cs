using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #4005 — which permanents an "all" / "each" effect names, read from the
/// words of its text: "creatures", "non-Pirate creature", "Dragon
/// creatures", "creature without flying", "creatures that entered this
/// turn", "creatures [with mana value 2 or less]", "creature your opponents
/// control", "attacking creatures", "creature except for creatures you
/// control with flying"; and, for a permanent sweep, "artifacts with mana
/// value 3 or less", "nonland permanents your opponents control",
/// "artifacts, creatures, and lands", "permanents except for artifacts and
/// lands". Together with <see cref="EveryBattlefield"/> it is the one
/// selector the sweep templates use: the battlefield gives every player's
/// permanents, this gives the ones the text names.
/// <para>
/// <see cref="Parse"/> (creatures) and <see cref="ParsePermanents"/> return
/// null for a description with a word they cannot read, and a template then
/// refuses the text (<see cref="ISpellTemplate.Refuses"/>): a sweep that
/// cannot tell which permanents it names must not choose a different set,
/// and no lower template may bind part of it.
/// </para>
/// <para>
/// A damage sweep may name more than creatures: "each creature and each
/// player" (Earthquake), "each creature and each planeswalker" (Brotherhood's
/// End). <see cref="AlsoAt"/> reads that second half and
/// <see cref="WithAlso"/> adds it; <see cref="SelectDamaged"/> then gives
/// the creatures, planeswalkers and players the damage is dealt to.
/// </para>
/// </summary>
public sealed class SweepDescription
{
    private readonly List<Func<Permanent, Player, TurnState?, bool>> _tests;

    private SweepDescription(
        string text, List<Func<Permanent, Player, TurnState?, bool>> tests,
        bool planeswalkers = false, DamagedPlayers players = DamagedPlayers.None)
    {
        Text = text;
        _tests = tests;
        AlsoPlaneswalkers = planeswalkers;
        AlsoPlayers = players;
    }

    /// <summary>The players a damage sweep's "and each player" / "and each
    /// opponent" half names.</summary>
    public enum DamagedPlayers { None, Each, Opponents }

    /// <summary>The description as read ("creature" for every creature).</summary>
    public string Text { get; }

    /// <summary>"... and each planeswalker": every planeswalker too.</summary>
    public bool AlsoPlaneswalkers { get; }

    /// <summary>"... and each player" / "... and each opponent".</summary>
    public DamagedPlayers AlsoPlayers { get; }

    /// <summary>Every creature.</summary>
    public static SweepDescription Every { get; } = new("creature", new());

    /// <summary>Whether <paramref name="permanent"/> is one the description
    /// names, for an effect controlled by <paramref name="controller"/>;
    /// <paramref name="turn"/> answers "entered this turn" (none did when
    /// it is null).</summary>
    public bool Matches(Permanent permanent, Player controller, TurnState? turn) =>
        _tests.All(t => t(permanent, controller, turn));

    /// <summary>The creatures, among every player's battlefield, that the
    /// description names: a snapshot taken before the effect acts.</summary>
    public List<Permanent> Select(Player caster, ChosenSpellParams? chosen, TurnState? turn) =>
        EveryBattlefield.Creatures(caster, chosen).Where(c => Matches(c, caster, turn)).ToList();

    /// <summary>#4318 — whether a creature sweep has anything to act on now.</summary>
    public bool NamesAnyCreature(SpellEmptinessProbe probe) =>
        Select(probe.Caster, probe.AsChosen(), probe.Ctx.TurnState).Count > 0;

    /// <summary>#4318 — whether a permanent sweep has anything to act on now.</summary>
    public bool NamesAnyPermanent(SpellEmptinessProbe probe) =>
        SelectPermanents(probe.Caster, probe.AsChosen(), probe.Ctx.TurnState).Count > 0;

    /// <summary>#4318 — whether a damage sweep has anything to hit now
    /// (creatures, and the planeswalkers and players it also names).</summary>
    public bool NamesAnyDamaged(SpellEmptinessProbe probe) =>
        SelectDamaged(probe.Caster, probe.AsChosen(), probe.Ctx.TurnState).Count > 0;

    /// <summary>The permanents, among every player's battlefield, that a
    /// description read by <see cref="ParsePermanents"/> names: a snapshot
    /// taken before the effect acts.</summary>
    public List<Permanent> SelectPermanents(Player caster, ChosenSpellParams? chosen, TurnState? turn) =>
        EveryBattlefield.Permanents(caster, chosen).OfType<Permanent>()
            .Where(p => Matches(p, caster, turn)).ToList();

    /// <summary>What a damage sweep is dealt to, snapshotted before it acts:
    /// the creatures named, then (with "and each planeswalker") every
    /// planeswalker not already among them, then (with "and each player" /
    /// "and each opponent") those players still in the game.</summary>
    public List<object> SelectDamaged(Player caster, ChosenSpellParams? chosen, TurnState? turn)
    {
        var damaged = new List<object>(Select(caster, chosen, turn));
        if (AlsoPlaneswalkers)
        {
            var seen = new HashSet<object>(damaged, ReferenceEqualityComparer.Instance);
            foreach (var p in EveryBattlefield.Permanents(caster, chosen).OfType<Permanent>())
            {
                if ((p is Planeswalker || p.IsEffectivePlaneswalker()) && seen.Add(p)) damaged.Add(p);
            }
        }
        if (AlsoPlayers != DamagedPlayers.None)
        {
            foreach (var player in EveryBattlefield.Players(caster, chosen))
            {
                if (player.HasLost) continue; // CR 800.4a
                if (AlsoPlayers == DamagedPlayers.Opponents && ReferenceEquals(player, caster)) continue;
                damaged.Add(player);
            }
        }
        return damaged;
    }

    /// <summary>This description with the second half of a damage sweep
    /// (<see cref="AlsoAt"/>) added: "player", "opponent", "planeswalker",
    /// or two of them joined by "and each"; null when it is a half this
    /// selector does not read (it is then not bound).</summary>
    public SweepDescription? WithAlso(string? also)
    {
        if (string.IsNullOrWhiteSpace(also)) return this;
        var planeswalkers = AlsoPlaneswalkers;
        var players = AlsoPlayers;
        foreach (var part in Regex.Split(also.Trim(), @"\s+and\s+each\s+|\s*,\s*(?:and\s+)?each\s+", RegexOptions.IgnoreCase))
        {
            switch (part.Trim().ToLowerInvariant())
            {
                case "planeswalker": planeswalkers = true; break;
                case "player": players = DamagedPlayers.Each; break;
                case "opponent" when players == DamagedPlayers.None: players = DamagedPlayers.Opponents; break;
                default: return null;
            }
        }
        return new SweepDescription($"{Text} and each {also.Trim()}", _tests, planeswalkers, players);
    }

    private static readonly Regex Except = new(
        @"^(?<head>.+?)\s+except\s+for\s+(?<tail>.+)$", RegexOptions.IgnoreCase);

    private const string Noun = @"(?:creature|artifact|enchantment|land|planeswalker|permanent)s?";

    // The modifier words, then the kind nouns ("artifacts, creatures, and
    // lands"), then the clauses. A noun list is not followed by another noun:
    // "artifact creatures" is the modifier "artifact" on "creatures".
    private static readonly Regex Shape = new(
        $@"^(?<pre>(?:[\w-]+\s+)*?)(?<nouns>{Noun}(?:(?:\s*,\s*(?:and\s+|or\s+)?|\s+and\s+|\s+or\s+){Noun})*)\b(?!\s+{Noun}\b)(?<rest>.*)$",
        RegexOptions.IgnoreCase);

    private static readonly (Regex Clause, Func<Match, Func<Permanent, Player, TurnState?, bool>> Test)[] Clauses =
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

    // "... and each player" after a description: up to the sentence end.
    private static readonly Regex AndEach = new(
        @"\G\s+and\s+each\s+(?<also>[^.\n]*?)\s*(?=[.\n]|$)", RegexOptions.IgnoreCase);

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

    /// <summary>The second half of a damage sweep after the description at
    /// <paramref name="from"/>: "player" in "each creature and each player",
    /// "planeswalker" in "each creature and each planeswalker"; null when
    /// there is none.</summary>
    public static string? AlsoAt(string oracleText, int from)
    {
        var m = AfterAllOrEach.Match(oracleText, from);
        if (!m.Success) return null;
        var also = AndEach.Match(oracleText, m.Index + m.Length);
        return also.Success ? also.Groups["also"].Value.Trim() : null;
    }

    /// <summary>The creatures named in <paramref name="text"/> (the words
    /// after "all" / "each", up to the end of the clause), or null when a
    /// word of it is not one this selector reads or it names more than
    /// creatures.</summary>
    public static SweepDescription? Parse(string text)
    {
        var tests = Read(text.Trim(), creaturesOnly: true);
        return tests is null ? null : new SweepDescription(text.Trim(), tests);
    }

    /// <summary>The permanents named in <paramref name="text"/>: kinds
    /// ("artifacts", "nonland permanents", "artifacts and enchantments"),
    /// with the same modifier words and clauses as <see cref="Parse"/>;
    /// null when a word of it is not one this selector reads.</summary>
    public static SweepDescription? ParsePermanents(string text)
    {
        var tests = Read(text.Trim(), creaturesOnly: false);
        return tests is null ? null : new SweepDescription(text.Trim(), tests);
    }

    /// <summary>The kinds a permanent description names ("artifact",
    /// "creature", ...), singular and lower case; null when it is not one
    /// <see cref="ParsePermanents"/> reads.</summary>
    public static IReadOnlyList<string>? KindsOf(string text)
    {
        var head = Except.Match(text.Trim()) is { Success: true } e ? e.Groups["head"].Value : text.Trim();
        var shape = Shape.Match(head);
        return shape.Success ? Nouns(shape.Groups["nouns"].Value) : null;
    }

    private static List<string> Nouns(string nouns) =>
        Regex.Matches(nouns, Noun, RegexOptions.IgnoreCase)
            .Select(m => m.Value.ToLowerInvariant().TrimEnd('s'))
            .ToList();

    private static List<Func<Permanent, Player, TurnState?, bool>>? Read(string text, bool creaturesOnly)
    {
        var except = Except.Match(text);
        if (except.Success)
        {
            var head = Read(except.Groups["head"].Value, creaturesOnly);
            var tail = Read(except.Groups["tail"].Value, creaturesOnly);
            if (head is null || tail is null) return null;
            head.Add((c, you, turn) => !tail.All(t => t(c, you, turn)));
            return head;
        }

        var shape = Shape.Match(text);
        if (!shape.Success) return null;
        var tests = new List<Func<Permanent, Player, TurnState?, bool>>();

        var nouns = Nouns(shape.Groups["nouns"].Value);
        if (creaturesOnly)
        {
            // The creature sweeps select among creatures already.
            if (nouns.Any(n => n != "creature")) return null;
        }
        else if (!nouns.Contains("permanent"))
        {
            var kinds = new List<CardType>();
            foreach (var noun in nouns)
            {
                kinds.Add(noun switch
                {
                    "creature" => CardType.Creature,
                    "artifact" => CardType.Artifact,
                    "enchantment" => CardType.Enchantment,
                    "land" => CardType.Land,
                    _ => CardType.Planeswalker,
                });
            }
            tests.Add((c, _, _) => kinds.Any(c.HasType));
        }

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

    /// <summary>One modifier word before the kind: a colour, a card type,
    /// "token", or a creature type, each with or without "non"; "attacking",
    /// "tapped", "untapped".</summary>
    private static Func<Permanent, Player, TurnState?, bool>? Word(string word)
    {
        var lower = word.ToLowerInvariant();
        var negate = lower.StartsWith("non", StringComparison.Ordinal) && lower.Length > 3;
        var stem = negate ? lower[3..].TrimStart('-') : lower;
        Func<Permanent, bool>? test = stem switch
        {
            "white" => c => CardColors.GetColors(c).Contains(ManaColor.White),
            "blue" => c => CardColors.GetColors(c).Contains(ManaColor.Blue),
            "black" => c => CardColors.GetColors(c).Contains(ManaColor.Black),
            "red" => c => CardColors.GetColors(c).Contains(ManaColor.Red),
            "green" => c => CardColors.GetColors(c).Contains(ManaColor.Green),
            "artifact" => c => c.HasType(CardType.Artifact),
            "enchantment" => c => c.HasType(CardType.Enchantment),
            "land" => c => c.HasType(CardType.Land),
            "creature" => c => c.HasType(CardType.Creature),
            "token" => c => c.IsToken,
            "tapped" when !negate => c => c.IsTapped,
            "untapped" when !negate => c => !c.IsTapped,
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
