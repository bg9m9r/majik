using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players.Agents;

namespace Majik.Bot.Heuristic;

/// <summary>What a spell does to the thing it targets, as its controller of
/// that thing sees it.</summary>
internal enum TargetPolarity
{
    /// <summary>Not read from the text, or the text does both.</summary>
    Unknown,
    Beneficial,
    Harmful,
}

/// <summary>
/// The effect of one target slot of an instant or sorcery, or of an Aura spell's
/// target (what it will enchant), read from the card's
/// Oracle text (the request's <see cref="BotIntent"/> can't be used: hand-written
/// requests carry none, and "target creature" kinds carry Removal even for a
/// pump spell). <paramref name="Damage"/> is the printed number of damage dealt
/// to the target (0 when none or variable); <paramref name="Counters"/> is a
/// "counter target …" effect; <paramref name="UnreadDamage"/> is damage whose
/// amount is not printed (X, "equal to …").
/// </summary>
internal readonly record struct TargetEffect(
    TargetPolarity Polarity, int Damage = 0, bool Counters = false, bool UnreadDamage = false)
{
    public static TargetEffect Unknown => default;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static Regex Rx(string pattern) => new(pattern, Options);

    private static readonly Regex Reminder = Rx(@"\s*\([^)]*\)");
    private static readonly Regex SentenceBreak = Rx(@"(?<=\.)\s+");
    private static readonly Regex TargetWord = Rx(@"\btargets?\b(?! for the cop)");
    // A flicker whose return is its own sentence (Long Road Home).
    private static readonly Regex DelayedReturn = Rx(@"\.\s+(?=At the beginning of the next end step, return )");
    private static readonly Regex DealsDamage = Rx(@"\bdeals? [^.]*\bdamage\b");
    private static readonly Regex PrintedDamage = Rx(@"\b(\d+) damage\b");
    private static readonly Regex Counter = Rx(@"\bcounter (?:up to \w+ )?target\b");
    private static readonly Regex PowerToughness = Rx(@"\bgets? ([+\-−])(\d+|X)/([+\-−])(\d+|X)");

    private static readonly Regex[] Harm =
    [
        Counter,
        Rx(@"\bdestroys? [^.]*\btarget\b"),
        // Not an exile that gives the card back (a flicker).
        Rx(@"\bexiles? (?:up to \w+ )?(?:another )?target\b(?![^.]*\breturn (?:it|that card|them|those cards)\b)"),
        Rx(@"\bdeals? [^.]*\bdamage\b[^.]*\btargets?\b"),
        Rx(@"\btarget\b[^.]*\bdeals? damage\b"),
        // A bounce. A card leaving a graveyard for its owner's hand is not one.
        Rx(@"\breturn (?:up to \w+ )?(?:another )?target\b(?![^.]*\bgraveyard\b)[^.]*\bto (?:its|their) owners?['’]?s? hands?\b"),
        Rx(@"(?<!or )\btap (?:up to \w+ )?target\b"),
        Rx(@"-1/-1 counters? on [^.]*\btarget\b"),
        Rx(@"\bgain control of [^.]*\btarget\b"),
        Rx(@"\btarget (?:player|opponent)\b[^.]*\b(?:discards|mills|loses|sacrifices)\b"),
        Rx(@"\bcan['’]t (?:block|attack)\b"),
        Rx(@"\bfights?\b"),
        Rx(@"\btarget (?:player|opponent) reveals their hand\b"),
        // Not from a graveyard: that can be a rescue or a denial.
        Rx(@"\bput (?:up to \w+ )?target\b(?![^.]*\bgraveyard\b)[^.]*\b(?:of|into) (?:its|their) owners?['’]?s? library\b"),
    ];

    private static readonly Regex[] Help =
    [
        Rx(@"\+1/\+1 counters? on [^.]*\btarget\b"),
        Rx(@"\bgains? [^.]*\b(?:hexproof|indestructible|protection from|flying|first strike|double strike|trample|lifelink|vigilance|haste|deathtouch|menace|reach|shroud|ward)\b"),
        Rx(@"\bcan['’]t be blocked\b"),
        Rx(@"\bcan['’]t be the target of spells or abilities your opponents control\b"),
        Rx(@"\bregenerate target\b"),
        Rx(@"(?<!or )\buntap (?:up to \w+ )?target\b"),
        Rx(@"\bprevent\b[^.]*\bdamage\b[^.]*\bwould be dealt to [^.]*\btarget\b"),
        Rx(@"\btarget player\b[^.]*\b(?:draws|gains)\b"),
        Rx(@"\breturn (?:up to \w+ )?target\b[^.]*\bfrom your graveyard\b"),
        Rx(@"\breturn (?:up to \w+ )?target\b[^.]*\bfrom a graveyard to its owner['’]s hand\b"),
    ];

    /// <summary>The text of one card: its bulleted modes, and the sentences
    /// outside them that target something.</summary>
    private sealed record Text(IReadOnlyList<string> Modes, IReadOnlyList<string> Targeting);

    private static readonly ConcurrentDictionary<string, Text> Cache = new();

    /// <summary>
    /// The effect of slot <paramref name="slot"/> of <paramref name="slotCount"/>
    /// target requirements of <paramref name="card"/>. Unknown for a card that is
    /// not an instant, a sorcery or an Aura, or whose text does not say.
    /// </summary>
    public static TargetEffect Of(ICard card, TargetRequest request, int slot, int slotCount)
    {
        if (card.HasType(CardType.Enchantment) && card.HasSubtype(CardSubtype.Aura)) return OfAura(card);
        if (!card.HasType(CardType.Instant) && !card.HasType(CardType.Sorcery)) return Unknown;
        var text = Cache.GetOrAdd(card.Name, static name => Read(name));

        // A mode's request reads its own bullet; two requirements with a
        // sentence each read their own sentence; otherwise the whole text.
        var clauses = text.Modes.Count > 0 ? text.Modes : text.Targeting;
        if (text.Modes.Count > 0 && request.ModeIndex is { } mode && mode >= 0 && mode < clauses.Count)
            clauses = [clauses[mode]];
        else if (slotCount > 1 && clauses.Count == slotCount && slot >= 0 && slot < slotCount)
            clauses = [clauses[slot]];

        var help = false;
        var harm = false;
        var counters = false;
        var deals = false;
        var damage = new List<int>();
        foreach (var clause in clauses)
        {
            help |= Help.Any(r => r.IsMatch(clause));
            harm |= Harm.Any(r => r.IsMatch(clause));
            counters |= Counter.IsMatch(clause);
            deals |= DealsDamage.IsMatch(clause);
            foreach (Match m in PowerToughness.Matches(clause))
            {
                var power = Signed(m.Groups[1].Value, m.Groups[2].Value);
                var toughness = Signed(m.Groups[3].Value, m.Groups[4].Value);
                // +2/-2 is neither a help nor a harm.
                if (power >= 0 && toughness >= 0) help = true;
                else if (power <= 0 && toughness <= 0) harm = true;
                else return Unknown;
            }
            damage.AddRange(PrintedDamage.Matches(clause).Select(m => int.Parse(m.Groups[1].Value)));
        }

        if (help == harm) return Unknown;
        if (help) return new TargetEffect(TargetPolarity.Beneficial);
        // "2 damage to any target and 1 damage to any other target": one number
        // per slot. Otherwise the smallest, so a kill is never over-estimated.
        var dealt = damage.Count == 0 ? 0
            : slotCount > 1 && damage.Count == slotCount && slot >= 0 && slot < slotCount ? damage[slot]
            : damage.Min();
        return new TargetEffect(TargetPolarity.Harmful, dealt, counters, deals && damage.Count == 0);
    }

    private static readonly ConcurrentDictionary<string, TargetPolarity> AuraCache = new();

    private static readonly Regex EnchantedSentence = Rx(@"\benchanted (?:creature|permanent|land|artifact|planeswalker|enchantment|\w+)\b");

    private static readonly Regex[] AuraHarm =
    [
        Rx(@"\bcan['’]t (?:block|attack)\b"),
        Rx(@"\bdoesn['’]t untap\b"),
        Rx(@"\bloses all abilities\b"),
        Rx(@"\bdestroy (?:it|enchanted)\b"),
        Rx(@"\bsacrifices? (?:it|enchanted)\b"),
        Rx(@"\bits controller (?:loses|sacrifices|discards)\b"),
        Rx(@"\bdeals \w+ damage to (?:that|enchanted)\b"),
        Rx(@"\bactivated abilities can['’]t be activated\b"),
    ];

    /// <summary>
    /// CR 303.4a — the target of an Aura spell is what it will enchant. The
    /// Aura's controller keeps the Aura, so it helps the enchanted permanent
    /// unless its text about the enchanted permanent harms it (it can't
    /// attack or block, it gets -N/-N).
    /// </summary>
    private static TargetEffect OfAura(ICard card) =>
        new(AuraCache.GetOrAdd(card.Name, static name =>
        {
            var oracle = Reminder.Replace(Majik.Bot.Search.SharedCardData.Repo.GetByName(name)?.OracleText ?? "", "");
            var harm = false;
            foreach (var sentence in oracle.Split('\n').SelectMany(l => SentenceBreak.Split(l)).Where(s => EnchantedSentence.IsMatch(s)))
            {
                harm |= AuraHarm.Any(r => r.IsMatch(sentence));
                foreach (Match m in PowerToughness.Matches(sentence))
                    harm |= Signed(m.Groups[1].Value, m.Groups[2].Value) <= 0 && Signed(m.Groups[3].Value, m.Groups[4].Value) <= 0;
            }
            return harm ? TargetPolarity.Harmful : TargetPolarity.Beneficial;
        }));

    private static int Signed(string sign, string amount)
    {
        var value = int.TryParse(amount, out var n) ? n : 1;
        return sign == "+" ? value : -value;
    }

    private static Text Read(string name)
    {
        var oracle = Majik.Bot.Search.SharedCardData.Repo.GetByName(name)?.OracleText ?? "";
        var lines = DelayedReturn.Replace(Reminder.Replace(oracle, ""), ", ").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var modes = lines.Where(l => l.StartsWith('•')).ToList();
        var targeting = lines.Where(l => !l.StartsWith('•'))
            .SelectMany(l => SentenceBreak.Split(l))
            .Where(s => TargetWord.IsMatch(s))
            .ToList();
        return new Text(modes, targeting);
    }
}
