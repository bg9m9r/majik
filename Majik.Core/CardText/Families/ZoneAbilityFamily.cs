using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Zones;

namespace Majik.Core.CardText;

/// <summary>What a printed zone ability does (<see cref="ZoneAbilityFamily"/>): the effects the family reads, each as the
/// anchored pattern of its printed words.</summary>
public static class ZoneAbilityEffects
{
    public const string Returns = @"^Return this card from your graveyard to (?:(?<hand>your hand)|the battlefield(?<tapped> tapped)?(?: with (?<n>a|two) (?<kind>finality|\+1/\+1) counters? on it)?)\.(?<lose> You lose 1 life\.)?$";
    public const string Library = @"^Put this card from your graveyard (?:(?<top>on top of your library)|into your library (?<nth>second|third) from the top)\.$";
    public const string TokenShape = @"^Create (?<n>a|two) (?<p>\d+)/(?<t>\d+) (?<colors>[a-z]+(?: and [a-z]+)?) (?<types>(?:[A-Z][a-z]+ )+)(?<artifact>artifact )?creature tokens?(?<flying> with flying)?\.$";
    public const string Treasure = @"^Create a Treasure token\.$";
    public const string Draw = @"^Draw a card\.$";
    public const string DrawDiscard = @"^Draw two cards, then discard a card\.$";
    public const string Gain = @"^You gain (?<n>\d+) life\.$";
    public const string GainSurveil = @"^You gain 2 life\. Surveil 1\.$";
    public const string Scry = @"^Scry 2\.$";
    public const string CountersOnTarget = @"^Put (?<n>a|two) \+1/\+1 counters? on target creature\.(?: It gains (?<kw>flying|deathtouch) until end of turn\.)?$";
    public const string CountersOnEach = @"^Put a \+1/\+1 counter on each creature you control\. Draw a card\.$";
    public const string Pump = @"^Target (?<attacking>attacking )?creature(?: gets \+(?<p>\d+)/\+(?<t>\d+))?(?:(?: and)? gains (?<kw>flying|haste|first strike|double strike|deathtouch|trample|reach|shadow))? until end of turn\.$";
    public const string CounterItem = @"(?:a|two) (?:\+1/\+1|flying|deathtouch|lifelink|trample|reach) counters?";
    public const string KeywordCounters = @"^Put (?<list>" + CounterItem + "(?:(?:, and |, | and )" + CounterItem + @")*) on target creature\.$";
    public const string BecomesType = @"^Until end of turn, target creature you control gets \+(?<p>\d+)/\+(?<t>\d+) and becomes a (?<type>[A-Z][a-z]+) in addition to its other types\.$";
    public const string DestroyFlyer = @"^Destroy target creature with flying\.$";
    public const string BasicLand = @"^Search your library for a basic land card, put it onto the battlefield tapped, then shuffle\.$";

    /// <summary>Every effect the family reads.</summary>
    public static readonly IReadOnlyList<string> Shapes =
    [
        Returns, Library, TokenShape, Treasure, Draw, DrawDiscard, Gain, GainSurveil, Scry,
        CountersOnTarget, CountersOnEach, Pump, DestroyFlyer, BasicLand, KeywordCounters, BecomesType,
    ];

    /// <summary>Whether <paramref name="effect"/> is one the family reads.</summary>
    public static bool Reads(string effect) => Shapes.Any(s => Regex.IsMatch(effect, s));
}

/// <summary>One printed zone ability the family reads.</summary>
/// <param name="Zone">Where the card is when it is activated: its owner's hand or graveyard (CR 113.6).</param>
/// <param name="Cost">The cost as printed, its parts separated by ", ".</param>
/// <param name="Effect">The effect as printed.</param>
/// <param name="Riders">What it is activated "only" under ("as a sorcery", "once each turn"); for forecast, the keyword's own
/// (CR 702.57b), which its line does not print.</param>
/// <param name="Label">The label before the dash ("Channel", "Forecast", "Descend 8"); "" for none.</param>
public sealed record ZoneAbilityLine(ZoneType Zone, string Cost, string Effect, IReadOnlyList<string> Riders, string Label = "")
{
    /// <summary>CR 702.57 — the one family line that reveals the card.</summary>
    public bool Forecast => Cost.Split(", ").Any(ZoneAbilityFamily.IsReveal);
}

/// <summary>
/// A printed line that is an activated ability a card has in its owner's hand or graveyard, with an effect of its own
/// (channel, bloodrush, renew, forecast (CR 702.57), "Discard this card: …", "Exile this card from your graveyard: …",
/// "…: Return this card from your graveyard …"): its cost, its "activate only" clauses and its effect are all ones
/// a real game plays (<see cref="ZoneAbilityEffects.Shapes"/>, <see cref="CostParts"/>, the clauses below). The citation
/// carries the zone and the cost (<c>family:zone-ability(hand;{X};Discard this card)</c>); the label, the effect and the
/// clauses are in <see cref="LineReading.Rest"/>, and the per-card game plays them.
/// </summary>
public sealed class ZoneAbilityFamily() : WholeLineFamily("zone-ability", "CR 113.6", "CR 602.2", "CR 702.57")
{
    private static readonly Regex Shape = new(
        "^(?:(?<label>Channel|Delirium|Metalcraft|Corrupted|Descend 8|Bloodrush|Renew|Dinosaur Formula|Forecast) — )?(?<cost>[^:\"•—]+): (?<effect>.+?)(?: Activate only (?<riders>[^.]+)\\.)?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Clause = new(
        "^(?:as a sorcery|once each turn|during your turn|during your upkeep|if an opponent (?:lost life|was dealt damage) this turn"
        + "|if an opponent has three or more poison counters|if you have one or fewer cards in hand"
        + "|if you control (?:an enchantment|a legendary creature|three or more artifacts|a Vivien planeswalker)"
        + "|if there are (?:four or more card types among cards|eight or more permanent cards) in your graveyard)$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ManaSymbols = new(@"^(?:\{(?:\d+|X|[WUBRGC]|[WUBRG]/[WUBRG])\})+$", RegexOptions.CultureInvariant);

    /// <summary>The parts of a cost other than mana, the reveal and the card itself that the family reads.</summary>
    public static readonly IReadOnlyList<string> CostParts =
    [
        "Pay 3 life", "Discard a card", "Discard two cards", "Discard three cards", "Discard a creature card",
        "Sacrifice a creature", "Sacrifice a Food", "Sacrifice three Foods", "Sacrifice two Treasures",
        "Sacrifice two Blood tokens", "Sacrifice two artifacts", "Sacrifice two enchantments",
        "Tap three untapped Vampires you control", "Exile seven other cards from your graveyard",
        "Exile two other creature cards from your graveyard", "Exile three artifact cards from your graveyard",
        "Exile an instant or sorcery card from your graveyard",
    ];

    public static bool IsReveal(string part) => part is "Reveal this card from your hand" or "Reveal this creature from your hand";

    /// <summary>Whether a part of a cost is mana the family reads.</summary>
    public static bool IsMana(string part) => ManaSymbols.IsMatch(part);

    /// <summary>The ability this printed line is (reminder text left out), or null when a part of it is one the family does not read.</summary>
    public static ZoneAbilityLine? ReadAbility(string bare)
    {
        if (Shape.Match(bare) is not { Success: true } m) return null;
        var cost = m.Groups["cost"].Value;
        var effect = m.Groups["effect"].Value;
        var parts = cost.Split(", ");
        ZoneType zone;
        if (parts.Contains("Discard this card") || parts.Any(IsReveal)) zone = ZoneType.Hand;
        else if (parts.Contains("Exile this card from your graveyard")
            || effect.Contains("this card from your graveyard", StringComparison.Ordinal)) zone = ZoneType.Graveyard;
        else return null;
        if (parts.Any(p => !ManaSymbols.IsMatch(p) && !IsReveal(p) && p is not ("Discard this card" or "Exile this card from your graveyard") && !CostParts.Contains(p)))
            return null;
        var riders = m.Groups["riders"].Success ? m.Groups["riders"].Value.Split(" and only ") : [];
        // CR 702.57b — forecast's restriction is the keyword's, not printed on its line.
        if (parts.Any(IsReveal))
        {
            if (!bare.StartsWith("Forecast — ", StringComparison.Ordinal) || riders.Length > 0) return null;
            riders = ["during your upkeep", "once each turn"];
        }
        if (riders.Any(r => !Clause.IsMatch(r)) || !ZoneAbilityEffects.Reads(effect)) return null;
        return new ZoneAbilityLine(zone, cost, effect, riders, m.Groups["label"].Value);
    }

    private const char Separator = '\t';

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        ReadAbility(LineText.Bare(text)) is { } ability ? Reading(ability) : null;

    private LineReading Reading(ZoneAbilityLine ability) => new(Name,
        $"{ability.Zone.ToString().ToLowerInvariant()};{ability.Cost.Replace(", ", ";", StringComparison.Ordinal)}",
        Rest: string.Join(Separator, ability.Label, ability.Effect, ability.Forecast ? "" : string.Join(" and only ", ability.Riders)));

    protected override string? PrintLine(LineReading reading)
    {
        var rest = reading.Rest?.Split(Separator);
        var parameters = reading.Parameters.Split(';', 2);
        if (rest is not { Length: 3 } || parameters.Length != 2 || parameters[0] is not ("hand" or "graveyard")) return null;
        var cost = parameters[1].Replace(";", ", ", StringComparison.Ordinal);
        var label = rest[0].Length > 0 ? rest[0] + " — " : "";
        var riders = rest[2].Length > 0 ? $" Activate only {rest[2]}." : "";
        var line = $"{label}{cost}: {rest[1]}{riders}";
        // Only a line the reader takes, for the zone and the cost the citation names.
        return ReadAbility(line) is { } read && Reading(read).Parameters == reading.Parameters ? line : null;
    }

    /// <summary>A citation stands for the line of the card that has the zone and the cost it names; the label, effect and
    /// clauses are the line's own, which the citation does not carry.</summary>
    public override LineReading? Uncite(string citation, CardEntity? card = null)
    {
        var head = $"{CardRecords.FamilyProofPrefix}{Name}(";
        if (card is null || !citation.StartsWith(head, StringComparison.Ordinal) || !citation.EndsWith(')')) return null;
        var parameters = citation[head.Length..^1];
        return PrintedLines.Of(card).Where(l => l.Number > 0).Select(l => ReadLine(l.RecordText, card))
            .FirstOrDefault(r => r is not null && r.Parameters == parameters);
    }
}
