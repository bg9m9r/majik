using System.Text.Json;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Players;

namespace Majik.Core.CardData;

/// <summary>
/// #3839 — gives every card the keyword abilities it prints (CR 702), read
/// from the card data. The embedded seed carries no keyword list, so the
/// keywords come from the oracle text's keyword lines
/// (<see cref="PrintedKeywordLines"/>); an entity that does carry a
/// <see cref="CardEntity.Keywords"/> list (a hand-built test entity) uses that
/// list instead. Each keyword becomes a <see cref="KeywordAbility"/> marker
/// with its printed parameter (Ward {2}, Modular 1, Protection from Demons),
/// unless the card's factory already attached that keyword. Prowess, Undying
/// and Evoke also get their triggered ability (CR 702.108, 702.93, 702.74b)
/// unless the factory already wired it.
/// </summary>
public static class KeywordBinder
{
    /// <summary>The keywords <paramref name="entity"/> prints.</summary>
    public static IReadOnlyList<PrintedKeyword> PrintedKeywords(CardEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var listed = ParseKeywordsArray(entity.Keywords);
        if (listed.Count == 0) return PrintedKeywordLines.Parse(entity.OracleText);
        var result = new List<PrintedKeyword>();
        foreach (var name in listed)
        {
            if (KeywordNames.TryCanonical(name, out var printed))
                result.Add(new PrintedKeyword(printed, null, null));
        }
        return result;
    }

    public static void Bind(ICard card, CardEntity entity, Player controller,
        ContinuousEffectsService? effects = null)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (entity == null) throw new ArgumentNullException(nameof(entity));
        if (controller == null) throw new ArgumentNullException(nameof(controller));

        foreach (var kw in PrintedKeywords(entity))
        {
            var existing = card.Abilities.OfType<KeywordAbility>()
                .Where(k => string.Equals(k.Keyword, kw.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (existing.Count == 0 || (kw.Arg is not null && existing.All(k => k.Arg != kw.Arg)))
            {
                // The data's parameter wins over a hand-typed marker without it
                // (a factory's bare "Ward" on a Ward {2} card).
                if (card is Card concrete)
                {
                    foreach (var stale in existing) concrete.RemoveAbility(stale);
                }
                card.AddAbility(new KeywordAbility(kw.Name, card, controller, kw.Arg) { Parameter = kw.Parameter });
            }

            if (card is not Creature creature || HasKeywordTrigger(card, kw.Name)) continue;

            // Keywords that are triggered abilities beyond the marker.
            if (kw.Name.Equals("Undying", StringComparison.OrdinalIgnoreCase))
            {
                if (creature.Controller == null) creature.SetController(controller);
                card.AddAbility(UndyingFactory.Build(creature));
            }
            else if (kw.Name.Equals("Prowess", StringComparison.OrdinalIgnoreCase) && effects != null)
            {
                if (creature.Controller == null) creature.SetController(controller);
                card.AddAbility(ProwessFactory.Build(creature, effects));
            }
            else if (kw.Name.Equals("Evoke", StringComparison.OrdinalIgnoreCase))
            {
                // CR 702.74b — "When this creature enters, if its evoke cost
                // was paid, sacrifice it." The intervening-if reads
                // Creature.EvokeWasPaid, set only when the evoke cost was
                // paid; the evoke cost itself is wired per card.
                if (creature.Controller == null) creature.SetController(controller);
                card.AddAbility(EvokeFactory.Build(creature));
            }
        }
    }

    private static bool HasKeywordTrigger(ICard card, string keyword) =>
        card.Abilities.OfType<TriggeredAbility>().Any(t =>
            string.Equals(t.KeywordName, keyword, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> ParseKeywordsArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "[]")
        {
            return Array.Empty<string>();
        }

        try
        {
            var result = JsonSerializer.Deserialize<List<string>>(json);
            return (IReadOnlyList<string>?)result ?? Array.Empty<string>();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }
}
