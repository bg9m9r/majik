using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;

namespace Majik.Core.CardData;

/// <summary>
/// CR 613.1f / 607.2a — "[this object] has all activated abilities of [a set
/// of cards]": the one construction of those abilities on a bearer (Agatha's
/// Soul Cauldron: "creatures you control with +1/+1 counters on them have all
/// activated abilities of all creature cards exiled with Agatha's Soul
/// Cauldron").
///
/// <para>For each card, in order, the bearer gets every activated ability of
/// that card that works on the battlefield, each a new ability whose source is
/// the bearer: its costs are paid with the bearer and its effect acts as the
/// bearer ("this creature" and the card's own name mean the bearer, CR 201.5).
/// The set is re-read by the caller each time it changes; nothing here is
/// cached. Every non-mana ability carries a <see cref="GrantedAbilityOrigin"/>
/// (its text as the bearer has it, the card it came from, the granting
/// permanent) so a client can label it.</para>
///
/// <para>Compiled abilities marked <see cref="ActivatedAbility.RebindSafe"/> move to the
/// bearer through <see cref="ActivatedAbility.RebindTo"/>. When every such ability
/// corresponds to a printed frame, the text walk reuses each matching frame and asks
/// <see cref="OracleActivatedAbilityBinder.RebuildActivatedAbilities"/> for the other lines.
/// Mana abilities are rebuilt from the oracle text
/// (<see cref="OracleManaBinder.ParseTapManaCosts"/>). An ability that works
/// only from the hand or a graveyard (CR 113.6: "Discard this card", "Exile
/// this card from your graveyard") is not granted: the bearer is on the
/// battlefield and cannot pay it.</para>
/// </summary>
public static class GrantedActivatedAbilities
{
    /// <summary>
    /// The abilities <paramref name="bearer"/> has from <paramref name="cards"/>,
    /// granted by <paramref name="grantedBy"/>.
    /// </summary>
    /// <param name="oracleLookup">The card's printed text by name (for the
    /// abilities' text, and the rebuild of abilities the engine cannot
    /// re-home).</param>
    public static IReadOnlyList<IAbility> For(
        IEnumerable<ICard> cards,
        Permanent bearer,
        Player controller,
        ICard grantedBy,
        Func<string, CardEntity?> oracleLookup)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(bearer);
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(grantedBy);
        ArgumentNullException.ThrowIfNull(oracleLookup);

        var granted = new List<IAbility>();
        foreach (var card in cards)
        {
            var oracleText = oracleLookup(card.Name)?.OracleText;
            if (oracleText is not null) oracleText = OracleManaBinder.StripLevelBands(oracleText);
            // CR 702.178a — the printed paragraph is a static grant, not an activation
            // that the text fallback may rebuild. Only the live ability list holds its child.
            if (oracleText?.Contains(Keywords.SpeedRules.MaxSpeedPrefix, StringComparison.Ordinal) == true)
                oracleText = string.Join('\n', oracleText.Split('\n').Where(line =>
                    !line.TrimStart().StartsWith(Keywords.SpeedRules.MaxSpeedPrefix, StringComparison.Ordinal)));

            foreach (var manaCost in OracleManaBinder.ParseTapManaCosts(oracleText))
            {
                granted.Add(new ManaAbility(bearer, controller, manaCost));
            }

            var lines = PrintedActivatedLines(oracleText);

            // The card's activated abilities that work on the battlefield, in
            // the order they were built (printed order).
            var own = card.Abilities
                .OfType<ActivatedAbility>()
                .Where(a => a is not IManaAbility && !WorksOffTheBattlefield(a, card))
                .ToList();
            var rebindable = own.Where(a => a.RebindSafe).ToList();

            // A frame read from one printed line may have siblings that still require
            // the text rebuild (CR 113.2c, 602.1).
            if (rebindable.Any(a => a.Definition is null || a.Label is null || !lines.Contains(a.Label)))
            {
                foreach (var ability in rebindable)
                {
                    var rebound = ability.RebindTo(bearer, controller);
                    var text = ability.Definition is not null && ability.Label is { } label ? label : lines.Count == own.Count
                        ? lines[own.IndexOf(ability)]
                        : ComposedText(ability, card.Name);
                    rebound.MarkGrantedFrom(Origin(text, card, bearer, grantedBy, ability.Id.ToString()));
                    granted.Add(rebound);
                }
                continue;
            }

            // Fallback: rebuild from the printed text, line by line, so each
            // rebuilt ability carries the line it came from.
            var paragraphs = (oracleText ?? string.Empty).Split('\n');
            for (var paragraph = 0; paragraph < paragraphs.Length; paragraph++)
            {
                var raw = paragraphs[paragraph];
                var text = CardText.LineSplitter.WithoutReminderText(raw);
                if (rebindable.FirstOrDefault(a => a.Label == text) is { } printed)
                {
                    var rebound = printed.RebindTo(bearer, controller);
                    rebound.MarkGrantedFrom(Origin(text, card, bearer, grantedBy, $"{paragraph}:0"));
                    granted.Add(rebound);
                    continue;
                }
                var slot = 0;
                foreach (var rebuilt in OracleActivatedAbilityBinder.RebuildActivatedAbilities(raw, bearer, controller, card.Name))
                {
                    rebuilt.MarkGrantedFrom(Origin(text, card, bearer, grantedBy, $"{paragraph}:{slot++}"));
                    granted.Add(rebuilt);
                }
            }
        }
        return granted;
    }

    /// <summary>
    /// CR 113.6 / 602.1 — true when <paramref name="ability"/> of
    /// <paramref name="card"/> works only from the hand or a graveyard: a
    /// "Discard this card" cost (CR 702.74a; Waker of Waves) or an
    /// "Exile this card from your graveyard" cost. A creature on the
    /// battlefield can never pay it, so it is not granted.
    /// </summary>
    public static bool WorksOffTheBattlefield(ActivatedAbility ability, ICard card) =>
        ability.Costs.OfType<DiscardSelfCost>().Any(c => ReferenceEquals(c.Self, card))
        || ActivationZone.IsOffBattlefield(ability);

    /// <summary>
    /// The printed activated-ability lines of a card that work on the
    /// battlefield, in printed order, reminder text removed: "cost: effect"
    /// lines, leaving out mana abilities ("Add …", CR 605), loyalty abilities
    /// (CR 606), quoted abilities a card grants to others, and lines that work
    /// from the hand or a graveyard.
    /// </summary>
    public static IReadOnlyList<string> PrintedActivatedLines(string? oracleText)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(oracleText)) return lines;
        foreach (var raw in oracleText.Split('\n'))
        {
            var line = CardText.LineSplitter.WithoutReminderText(raw);
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) continue;
            var cost = line[..colon];
            if (cost.Contains('"', StringComparison.Ordinal)) continue;
            if (cost[0] is '+' or '−' or '-' || char.IsDigit(cost[0])) continue;
            if (!cost.Contains('{', StringComparison.Ordinal)
                && !Regex.IsMatch(cost, @"\b(Sacrifice|Discard|Exile|Tap|Untap|Pay|Remove|Return|Put)\b")) continue;
            var effect = line[(colon + 1)..].Trim();
            if (effect.StartsWith("Add ", StringComparison.Ordinal)) continue;
            if (Regex.IsMatch(cost, @"Discard this card|from your graveyard", RegexOptions.IgnoreCase)) continue;
            lines.Add(line);
        }
        return lines;
    }

    private static GrantedAbilityOrigin Origin(string text, ICard from, Permanent bearer, ICard grantedBy, string slot) =>
        new(AsTheBearer(text, from.Name, bearer.Name), from.Name, from.InstanceId, grantedBy.Name, grantedBy.InstanceId)
        {
            UseKey = $"{grantedBy.InstanceId}:{(grantedBy as Card)?.Ref.Incarnation}:{from.InstanceId}:{(from as Card)?.Ref.Incarnation}:{slot}",
        };

    /// <summary>CR 201.5 — in a granted ability, the name of the card it came
    /// from means the object that has it.</summary>
    private static string AsTheBearer(string text, string fromName, string bearerName)
    {
        var result = Regex.Replace(text, $@"\b{Regex.Escape(fromName)}\b", bearerName);
        // A legendary card's printed shortened name ("Yawgmoth") names it too.
        var comma = fromName.IndexOf(',', StringComparison.Ordinal);
        if (comma > 0)
        {
            result = Regex.Replace(result, $@"\b{Regex.Escape(fromName[..comma])}\b", bearerName);
        }
        return result;
    }

    /// <summary>Text from the ability itself, when the printed line cannot be
    /// matched to it: its costs and its effects.</summary>
    private static string ComposedText(ActivatedAbility ability, string cardName)
    {
        var costs = string.Join(", ", ability.Costs
            .Select(c => c is ManaCostCost m ? m.Cost.ToString() : c.Description)
            .Where(d => !string.IsNullOrWhiteSpace(d)));
        var prefix = cardName + ": ";
        var effects = string.Join(" ", ability.Effects
            .Select(e => e.Description.StartsWith(prefix, StringComparison.Ordinal) ? e.Description[prefix.Length..] : e.Description)
            .Where(d => !string.IsNullOrWhiteSpace(d)));
        return costs.Length > 0 ? $"{costs}: {effects}" : effects;
    }
}
