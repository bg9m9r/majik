using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>A printed "[cost]: [effect]" line of a card that works from its
/// owner's hand or graveyard (CR 113.6), without its reminder text.</summary>
public sealed record PrintedZoneLine(string Text, string? AbilityWord, string Cost, string Effect, ZoneType Zone);

/// <summary>
/// #5068 — the activated abilities a card prints with an effect of its own and
/// uses from its owner's hand or graveyard (CR 113.6, 602.2): channel,
/// bloodrush, renew, forecast (CR 702.57), "Discard this card: …",
/// "[cost], Exile this card from your graveyard: …" and "…: Return this card
/// from your graveyard to …". <c>KeywordBinder</c> calls <see cref="Bind"/> for
/// every card of a game, beside <see cref="ZoneKeywords"/>, so a card needs no
/// definition for them.
/// <list type="bullet">
/// <item>The zone is the one the cost names ("Discard this card", "Reveal this
/// card from your hand", "Exile this card from your graveyard"), or the one the
/// effect takes the card from.</item>
/// <item>Forecast is activated only during its owner's upkeep and only once
/// each turn (CR 702.57b), which its reminder text says and its line does
/// not.</item>
/// <item>The costs are the engine's own cost objects, paid by <c>Payment</c>
/// with every other activation.</item>
/// <item>"Activate only as a sorcery" and "activate only if …" (CR 602.5b,
/// 602.5d) go on the ability, which the one activation rule reads
/// (<c>ActivationLegality</c>); nothing else offers it.</item>
/// <item>The effect is either the move of the card itself or text a spell
/// template reads in full.</item>
/// </list>
/// A line with any part that is not read builds nothing, and its card stays
/// refused: no done record can prove the line.
/// </summary>
public static class PrintedZoneAbilities
{
    // CR 207.2c — ability words: italic labels with no rules meaning, whose
    // condition, if any, the ability's text states. Flavor words have none
    // either (CR 207.2d). Forecast and max speed carry their own rules.
    private static readonly string[] AbilityWords =
    [
        "Channel", "Delirium", "Metalcraft", "Corrupted", "Threshold", "Domain", "Descend 4", "Descend 8",
        "Bloodrush", "Renew",
        // Flavor words.
        "Dinosaur Formula",
    ];

    private const string Forecast = "Forecast";
    private static readonly string[] RevealThis = ["Reveal this card from your hand", "Reveal this creature from your hand"];

    private const string DiscardThis = "Discard this card";
    private const string ExileThis = "Exile this card from your graveyard";

    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.Compiled);
    private static readonly Regex Ability = new(
        "^(?:(?<word>[A-Z][A-Za-z0-9' !-]*?) — )?(?<cost>[^:\"•—]+): (?<effect>.+)$", RegexOptions.Compiled);
    private static readonly Regex MovesItself = new(
        @"\b(?:Return|Put) this card from your graveyard\b", RegexOptions.Compiled);

    /// <summary>Every line of <paramref name="oracleText"/> that is an activated
    /// ability of a card in its owner's hand or graveyard, whether or not it is
    /// built.</summary>
    public static IReadOnlyList<PrintedZoneLine> LinesOf(string? oracleText)
    {
        if (string.IsNullOrEmpty(oracleText)
            || (!oracleText.Contains("this card", StringComparison.Ordinal) && !oracleText.Contains("from your hand", StringComparison.Ordinal)))
            return [];
        var lines = new List<PrintedZoneLine>();
        foreach (var raw in oracleText.Split('\n'))
        {
            var text = Reminder.Replace(raw, "").Trim();
            if (Ability.Match(text) is not { Success: true } m) continue;
            var cost = m.Groups["cost"].Value;
            var effect = m.Groups["effect"].Value;
            var parts = cost.Split(", ", StringSplitOptions.TrimEntries);
            ZoneType zone;
            if (parts.Contains(DiscardThis) || parts.Intersect(RevealThis).Any()) zone = ZoneType.Hand;
            else if (parts.Contains(ExileThis) || MovesItself.IsMatch(effect)) zone = ZoneType.Graveyard;
            else continue;
            lines.Add(new PrintedZoneLine(text, m.Groups["word"].Success ? m.Groups["word"].Value : null, cost, effect, zone));
        }
        return lines;
    }

    /// <summary>Give <paramref name="card"/> the ability of every such line of
    /// its text that is read, unless a definition already built an ability of
    /// its own for that zone.</summary>
    public static void Bind(ICard card, CardEntity entity, Player controller)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(controller);
        // A face of a double-faced or split card is its factory's.
        if (entity.Faces.Count > 0) return;
        var lines = LinesOf(entity.OracleText);
        if (lines.Count == 0) return;
        var owner = card.Owner ?? controller;
        if (owner.Game?.Services is not { } services) return;

        var built = card.Abilities.Select(a => a is Effects.ConditionalSelfGrant grant ? grant.Ability : a).OfType<ActivatedAbility>()
            .Where(a => a.KeywordName is null && ActivationZone.IsOffBattlefield(a))
            .Select(ActivationZone.Of)
            .ToHashSet();
        foreach (var line in lines)
        {
            if (built.Contains(line.Zone)) continue;
            if (Build(card, entity, owner, services, line) is not { } ability) continue;
            card.AddAbility(line.AbilityWord == SpeedRules.MaxSpeed ? SpeedRules.Grant(ability, line.Text) : ability);
        }
    }

    private static ActivatedAbility? Build(ICard card, CardEntity entity, Player owner, GameServices services, PrintedZoneLine line)
    {
        var forecast = line.AbilityWord == Forecast;
        if (line.AbilityWord is { } word && !forecast && word != SpeedRules.MaxSpeed && !AbilityWords.Contains(word)) return null;
        if (Costs(card, line.Cost) is not { } costs) return null;

        var effect = line.Effect;
        var sorcerySpeed = false;
        var onceEachTurn = false;
        PrintedActivationCondition? condition = null;
        // CR 702.57b — forecast's own restriction.
        if (forecast)
        {
            if (Rider.IsMatch(effect)) return null;
            PrintedActivationCondition.TryRead(
                card, "during your upkeep and only once each turn", out sorcerySpeed, out onceEachTurn, out condition);
        }
        else if (Rider.Match(effect) is { Success: true } rider)
        {
            if (!PrintedActivationCondition.TryRead(
                    card, rider.Groups["rider"].Value, out sorcerySpeed, out onceEachTurn, out condition))
                return null;
            effect = effect[..rider.Index].Trim();
        }
        // A rider or a cost change that is not read changes the ability.
        if (effect.Contains("Activate ", StringComparison.Ordinal) || effect.Contains("This ability costs", StringComparison.Ordinal))
            return null;

        if (Effects(card, entity, owner, services, effect) is not var (effects, targets, variableX)) return null;
        // CR 107.3 — an X in the effect is the X of the cost.
        if (variableX && !costs.OfType<ManaCostCost>().Any(c => c.Cost.HasX)) return null;

        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: costs,
            effects: effects,
            targetRequests: targets,
            sorcerySpeed: sorcerySpeed,
            canActivateCheckCtx: condition is null ? null : condition.IsMet)
        {
            Label = line.AbilityWord == SpeedRules.MaxSpeed ? $"{line.Cost}: {line.Effect}" : line.Text,
            ActivatedFrom = line.Zone,
            OnceEachTurn = onceEachTurn,
        };
    }

    private static readonly Regex Rider = new(@"\s*Activate only (?<rider>[^.]+)\.$", RegexOptions.Compiled);

    // ── the costs ───────────────────────────────────────────────────────────

    private static readonly Regex Mana = new(@"^(?:\{(?!E\}|T\}|Q\}|S\})[^}]+\})+$", RegexOptions.Compiled);
    private static readonly Regex Life = new(@"^Pay (?<n>\d+) life$", RegexOptions.Compiled);
    private static readonly Regex Discard = new(@"^Discard (?<n>two|three|four) cards$", RegexOptions.Compiled);
    private static readonly Regex Sacrifice = new(
        @"^Sacrifice (?<n>a|an|another|two|three|four|five|six|seven|eight) (?<noun>.+)$", RegexOptions.Compiled);
    private static readonly Regex ExileOthers = new(
        @"^Exile (?<n>a|an|two|three|four|five|six|seven|eight) (?:other )?(?:(?<noun>.+?) )?cards? from your graveyard$",
        RegexOptions.Compiled);
    private static readonly Regex Tap = new(
        @"^Tap (?<n>an|two|three|four) untapped (?<noun>.+) you control$", RegexOptions.Compiled);

    private static IReadOnlyList<ICost>? Costs(ICard card, string printed)
    {
        var costs = new List<ICost>();
        foreach (var part in printed.Split(", ", StringSplitOptions.TrimEntries))
        {
            if (Cost(card, part) is not { } cost) return null;
            costs.Add(cost);
        }
        return costs.Count == 0 ? null : costs;
    }

    private static ICost? Cost(ICard card, string part)
    {
        if (Mana.IsMatch(part)) return new ManaCostCost(ManaCost.Parse(part));
        switch (part)
        {
            case DiscardThis: return new DiscardSelfCost(card);
            case ExileThis: return new ExileSelfFromGraveyardCost(card);
            case var reveal when RevealThis.Contains(reveal): return new RevealSelfFromHandCost(card);
            case "Discard a card": return new DiscardACardCost();
            case "Discard a creature card": return DiscardFilteredCost.CreatureCard();
        }
        if (Life.Match(part) is { Success: true } life)
            return new PayLifeCost(int.Parse(life.Groups["n"].Value, CultureInfo.InvariantCulture));
        if (Discard.Match(part) is { Success: true } discard) return new DiscardCardsCost(Count(discard.Groups["n"].Value));
        if (Sacrifice.Match(part) is { Success: true } sacrifice)
        {
            // "a Swamp and a Forest" is two different permanents: not read.
            if (PermanentNoun.Parse(sacrifice.Groups["noun"].Value) is not { } noun) return null;
            var count = Count(sacrifice.Groups["n"].Value);
            if (count > 1) return new SacrificeFilteredCost(noun.ToFilter(), count, $"sacrifice {count} {noun.Text}", card);
            var another = sacrifice.Groups["n"].Value == "another";
            return new SacrificeFilteredCost(noun.Matches, $"sacrifice {sacrifice.Groups["n"].Value} {noun.Text}",
                excludeSelf: another ? card as Permanent : null);
        }
        if (ExileOthers.Match(part) is { Success: true } exile)
        {
            PermanentNoun? noun = null;
            if (exile.Groups["noun"].Success && (noun = PermanentNoun.Parse(exile.Groups["noun"].Value)) is null) return null;
            // The card itself stays: the ability moves it as it resolves.
            return new ExileGraveyardCardsCost(
                Count(exile.Groups["n"].Value), part["Exile ".Length..^" from your graveyard".Length],
                noun is null ? null : noun.Matches, another: card);
        }
        if (Tap.Match(part) is { Success: true } tap && PermanentNoun.Parse(tap.Groups["noun"].Value) is { } tapped)
            return new TapUntappedPermanentsCost(Count(tap.Groups["n"].Value), tapped);
        return null;
    }

    private static int Count(string word) => word switch
    {
        "two" => 2,
        "three" => 3,
        "four" => 4,
        "five" => 5,
        "six" => 6,
        "seven" => 7,
        "eight" => 8,
        _ => 1,
    };

    // ── the effect ──────────────────────────────────────────────────────────

    private static readonly Regex ReturnItself = new(
        @"^Return this card from your graveyard to (?:(?<hand>your hand)|the battlefield(?<tapped> tapped)?(?: with (?<n>a|two|three) (?<kind>finality|\+1/\+1) counters? on it)?)\.(?: (?<rest>.+))?$",
        RegexOptions.Compiled);
    private static readonly Regex PutInLibrary = new(
        @"^Put this card from your graveyard (?:(?<top>on top of your library)|into your library (?<nth>second|third) from the top)\.$",
        RegexOptions.Compiled);

    // "It deals 4 damage …" is the card itself (CR 201.5).
    private static readonly Regex ItDeals = new(@"(?<=^|\. )(?:It|This creature) deals ", RegexOptions.Compiled);

    private static (IReadOnlyList<IEffect> Effects, IReadOnlyList<TargetRequest> Targets, bool VariableX)? Effects(
        ICard card, CardEntity entity, Player owner, GameServices services, string effect)
    {
        var effects = new List<IEffect>();
        var rest = effect;
        if (ReturnItself.Match(effect) is { Success: true } back)
        {
            if (back.Groups["hand"].Success)
                effects.Add(new MoveThisCardFromGraveyardEffect(effect, SelfDestination.Hand));
            else
            {
                if (card is not Permanent) return null;
                (CounterType, int)? counters = back.Groups["kind"].Success
                    ? (back.Groups["kind"].Value == "finality" ? CounterType.Finality : CounterType.PlusOnePlusOne,
                        Count(back.Groups["n"].Value))
                    : null;
                effects.Add(new MoveThisCardFromGraveyardEffect(
                    effect, SelfDestination.Battlefield, back.Groups["tapped"].Success, counters));
            }
            rest = back.Groups["rest"].Value;
        }
        else if (PutInLibrary.Match(effect) is { Success: true } put)
        {
            var index = put.Groups["top"].Success ? 0 : put.Groups["nth"].Value == "second" ? 1 : 2;
            effects.Add(new MoveThisCardFromGraveyardEffect(effect, SelfDestination.Library, libraryIndex: index));
            rest = "";
        }
        if (rest.Length == 0) return (effects, [], false);
        // "this card" in what is left names the card in a way no template reads.
        if (rest.Contains("this card", StringComparison.OrdinalIgnoreCase)) return null;
        var text = ItDeals.Replace(rest, $"{entity.Name} deals ");
        if (PrintedEffectTextEffect.Read(entity, card, owner, services, text) is not var (read, definition)) return null;
        effects.Add(read);
        return (effects, definition.TargetRequests, definition.HasVariableX);
    }
}
