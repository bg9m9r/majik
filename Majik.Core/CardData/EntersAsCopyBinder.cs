using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;

namespace Majik.Core.CardData;

/// <summary>
/// CR 706.10 — detects "you may have this creature enter as a copy of …"
/// oracle text and registers an <see cref="EntersAsCopyReplacement"/> on
/// the supplied <see cref="ReplacementBus"/>.
///
/// Pool detection (in priority order):
///   - "of a creature you control" / "of an artifact or creature you control"
///     → <c>BattlefieldYouControl</c> (Mirror Image, Waxen Shapethief).
///   - "in a graveyard" / "in your graveyard" → <c>GraveyardAny</c> (Body
///     Double).
///   - Default fallthrough → <c>AnyBattlefield</c> (Clone, Stunt Double,
///     Clever Impersonator, Altered Ego, Evil Twin, Quicksilver
///     Gargantuan, Gigantoplasm, etc).
///
/// Of the "except …" riders (CR 707.9), those that change a copied value are
/// read: the name, "it's N/N", types "in addition to its other types" and "isn't
/// legendary". Abilities and counters a card excepts are not read (#4483).
/// </summary>
public static class EntersAsCopyBinder
{
    private static readonly Regex EntersAsCopyAnyone = new(
        @"\benters?\s+(?:the\s+battlefield\s+)?as\s+a\s+copy\s+of\s+(?<pool>[^.]*?\bbattlefield\b|[^.]*?\bgraveyard\b|[^.]*?\byou\s+control\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Vesuva (Time Spiral) — "You may have this land enter tapped as a copy of
    // any land on the battlefield." The generalized land-copy shape: the copy
    // source is restricted to LANDS, the copy enters TAPPED, and Legendary is
    // stripped (CR 706.2 — a copy is never legendary if the original is). Lands
    // are never routed through their [CardName] factory, so this binder is the
    // only prod binding path. Ports VesuvaFactory's generalized
    // EntersAsCopyReplacement(Options(Land, StripLegendary, EntersTapped)).
    private static readonly Regex LandEntersTappedAsCopyOfLand = new(
        @"\benter\s+tapped\s+as\s+a\s+copy\s+of\s+any\s+land\s+on\s+the\s+battlefield",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool Bind(
        ICard card,
        CardEntity entity,
        ReplacementBus replacements,
        ContinuousEffectsService effects)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (entity == null) throw new ArgumentNullException(nameof(entity));
        if (replacements == null) throw new ArgumentNullException(nameof(replacements));
        if (effects == null) throw new ArgumentNullException(nameof(effects));

        var text = entity.OracleText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;

        // Vesuva-style land-copy: restrict the source to lands, enter tapped,
        // strip Legendary. Checked before the generic clause because the generic
        // regex would otherwise classify the pool as AnyBattlefield (copying any
        // permanent) with no land filter / tapped / strip-legendary riders.
        if (BuiltCard.AsLand(card) is not null && LandEntersTappedAsCopyOfLand.IsMatch(text))
        {
            replacements.Register(new EntersAsCopyReplacement(
                card,
                EntersAsCopyReplacement.CopyPool.AnyBattlefield,
                effects,
                new EntersAsCopyReplacement.Options(
                    Filter: EntersAsCopyReplacement.SourceFilter.Land,
                    StripLegendary: true,
                    EntersTapped: true)));
            if (card is Permanent vesuva) vesuva.ActiveEffects = effects;
            return true;
        }

        var m = EntersAsCopyAnyone.Match(text);
        if (!m.Success) return false;

        var pool = ClassifyPool(m.Groups["pool"].Value);
        replacements.Register(new EntersAsCopyReplacement(card, pool, effects, ReadExceptions(text[m.Index..], card.Name)));
        return true;
    }

    private static readonly Regex AddedTypes = new(
        @"\b(?:it's|he's|she's|is)\s+(?:an?\s+)?(?:\d+/\d+\s+)?(?<types>[A-Za-z ]+?)\s+in\s+addition\s+to\s+(?:its|his|her)\s+other\s+(?:creature\s+)?types",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SetNumbers = new(
        @"\b(?:it's|he's|she's)\s+(?:an?\s+)?(?<power>\d+)/(?<toughness>\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static CopyExceptions? ReadExceptions(string text, string name)
    {
        var start = text.IndexOf("except", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        // Up to the sentence's end, or the quoted ability it grants.
        var clause = text[start..].Split('.', '"')[0];

        List<CardType> types = [];
        List<CardSubtype> subtypes = [];
        if (AddedTypes.Match(clause) is { Success: true } added)
        {
            foreach (var word in added.Groups["types"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (Enum.TryParse<CardType>(word, ignoreCase: true, out var type)) types.Add(type);
                else if (Enum.TryParse<CardSubtype>(word, ignoreCase: true, out var subtype)) subtypes.Add(subtype);
            }
        }

        var numbers = SetNumbers.Match(clause);
        return new CopyExceptions(
            Name: clause.Contains($"name is {name}", StringComparison.OrdinalIgnoreCase) ? name : null,
            PowerToughness: numbers.Success
                ? (int.Parse(numbers.Groups["power"].Value), int.Parse(numbers.Groups["toughness"].Value))
                : null,
            AddTypes: [.. types],
            AddSubtypes: [.. subtypes],
            RemoveSupertypes: clause.Contains("isn't legendary", StringComparison.OrdinalIgnoreCase)
                ? [CardSupertype.Legendary]
                : null);
    }

    private static EntersAsCopyReplacement.CopyPool ClassifyPool(string poolPhrase)
    {
        var lower = poolPhrase.ToLowerInvariant();
        if (lower.Contains("graveyard")) return EntersAsCopyReplacement.CopyPool.GraveyardAny;
        if (lower.Contains("you control")) return EntersAsCopyReplacement.CopyPool.BattlefieldYouControl;
        return EntersAsCopyReplacement.CopyPool.AnyBattlefield;
    }
}
