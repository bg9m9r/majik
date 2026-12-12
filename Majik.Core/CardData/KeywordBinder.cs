using System.Text.Json;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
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
    /// <summary>#3892 — adds the printed protection unless the card already
    /// has a protection from each of its qualities.</summary>
    internal static void BindPrintedProtection(ICard card, string from)
    {
        var have = card.Abilities.OfType<ProtectionAbility>().SelectMany(p => p.Qualities).ToHashSet();
        // One ProtectionAbility per quality (CR 702.16g: "protection from X
        // and from Y" is two protection abilities).
        foreach (var token in Majik.Core.Rules.ProtectionQuality.Tokens(from))
        {
            if (have.Contains(Majik.Core.Rules.ProtectionQuality.ParseOne(token))) continue;
            card.AddAbility(new ProtectionAbility(token) { FromCardData = true });
        }
    }

    private static void BindCrewOrSaddle(
        Permanent card, CardEntity entity, Player controller, string keyword, int needed)
    {
        var crew = keyword.Equals("Crew", StringComparison.OrdinalIgnoreCase);
        if (!crew && !keyword.Equals("Saddle", StringComparison.OrdinalIgnoreCase)) return;
        var label = $"{(crew ? "Crew" : "Saddle")} {needed}";
        if (card.Abilities.OfType<ActivatedAbility>().Any(a => a.Label == label)) return;

        // CR 301.7a — a crewed Vehicle has its printed power and toughness. A
        // "*" no ability of the card defines would make it a 0/0, so such a
        // Vehicle is not given a crew ability.
        if (crew
            && ((!int.TryParse(entity.Power, out _) && card.CharacteristicPowerToughness?.Power is null)
                || (!int.TryParse(entity.Toughness, out _) && card.CharacteristicPowerToughness?.Toughness is null)))
            return;

        if (card.Controller == null) card.SetController(controller);
        card.AddAbility(crew
            ? CrewAndSaddle.Crew(card, controller, needed)
            : CrewAndSaddle.Saddle(card, controller, needed));
    }

    private static void BindNinjutsu(Permanent card, Player controller, PrintedKeyword kw)
    {
        var commander = kw.Name.Equals(Ninjutsu.CommanderKeyword, StringComparison.OrdinalIgnoreCase);
        if (!commander && !kw.Name.Equals(Ninjutsu.Keyword, StringComparison.OrdinalIgnoreCase)) return;
        // A ninjutsu cost that is not mana alone is not bound.
        if (kw.Parameter is not { } printed || !printed.StartsWith('{') || Ninjutsu.Of(card) is not null) return;
        card.AddAbility(Ninjutsu.Build(card, card.Owner ?? controller, Majik.Core.ValueObjects.ManaCost.Parse(printed), commander));
    }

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
        Majik.Core.Definitions.DefinitionRoute.Refuse(card, "the keyword binder");

        var printedKeywords = PrintedKeywords(entity);
        foreach (var kw in printedKeywords)
        {
            // CR 702.178a — the printed paragraph is the static grant that builds
            // its child. Its keyword identity comes from that same ability.
            if (kw.Name == SpeedRules.MaxSpeed) continue;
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
                card.AddAbility(new KeywordAbility(kw.Name, card, controller, kw.Arg)
                {
                    Parameter = kw.Parameter,
                    // A marker that replaces a factory's own keeps the factory's claim.
                    FromCardData = existing.Count == 0,
                });
            }

            // #3892 — CR 702.16: the printed "Protection from X" is bound from
            // the card data, one mechanism for every card; a factory does not
            // hand-wire it.
            if (kw.Printed.StartsWith("Protection from ", StringComparison.OrdinalIgnoreCase))
                BindPrintedProtection(card, kw.Printed["Protection ".Length..]);

            // #4218 — CR 702.83a: exalted is on any permanent (Cathedral of
            // War is a land); its trigger reads the game's combat.
            if (kw.Name.Equals("Exalted", StringComparison.OrdinalIgnoreCase)
                && card is Permanent exaltedSource && !HasKeywordTrigger(card, kw.Name))
            {
                if (exaltedSource.Controller == null) exaltedSource.SetController(controller);
                card.AddAbility(Exalted.Build(exaltedSource, controller));
            }

            // #4485 — CR 702.122a / 702.171a: crew and saddle are activated
            // abilities, bound for every card that prints them.
            if (card is Permanent crewed && kw.Arg is { } needed)
                BindCrewOrSaddle(crewed, entity, controller, kw.Name, needed);

            // #4166 — CR 702.49a: ninjutsu is an activated ability that works
            // from the hand, bound for every card that prints it (Kaito, Bane
            // of Nightmares is a planeswalker).
            if (card is Permanent ninja) BindNinjutsu(ninja, controller, kw);

            if (BuiltCard.AsCreature(card) is not { } creature) continue;
            RemoveDeadKeywordTriggers(card, kw.Name, effects);
            if (HasKeywordTrigger(card, kw.Name)) continue;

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
            else if (kw.Name.Equals("Battle cry", StringComparison.OrdinalIgnoreCase))
            {
                // #4218 — CR 702.91a: each other attacking creature +1/+0.
                if (creature.Controller == null) creature.SetController(controller);
                card.AddAbility(BattleCry.Build(creature, controller));
            }
            else if (kw.Name.Equals("Mobilize", StringComparison.OrdinalIgnoreCase) && kw.Arg is { } mobilized)
            {
                // #4431 — CR 702.181a, one mechanism for every Mobilize N. A
                // "Mobilize X" has no number and is not bound.
                if (creature.Controller == null) creature.SetController(controller);
                Majik.Core.Keywords.MobilizeHelper.AttachTo(creature, mobilized);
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

        // #4863 — CR 113.6, 602.2: the keywords that are activated abilities
        // of a card in its owner's hand or graveyard (cycling, transmute,
        // reinforce; unearth, embalm, eternalize, scavenge) are bound for
        // every card that prints them, a spell as well as a permanent.
        ZoneKeywords.Bind(card, controller, printedKeywords);
        // #5068 — and the abilities a card prints with an effect of its own
        // for those zones (channel, "exile this card from your graveyard").
        PrintedZoneAbilities.Bind(card, entity, controller);
    }

    /// <summary>
    /// #3871 — a keyword trigger that cannot act in this game does not count
    /// as the keyword's trigger: a prowess trigger whose pump lands on a
    /// service other than the game's (a factory built it on a throwaway one
    /// when it had no live service) is removed, so the live one is built.
    /// </summary>
    private static void RemoveDeadKeywordTriggers(ICard card, string keyword, ContinuousEffectsService? effects)
    {
        if (effects is null || card is not Card concrete
            || !keyword.Equals("Prowess", StringComparison.OrdinalIgnoreCase)) return;
        foreach (var dead in card.Abilities.OfType<TriggeredAbility>()
                     .Where(t => string.Equals(t.KeywordName, keyword, StringComparison.OrdinalIgnoreCase)
                                 && !ProwessFactory.PumpsOn(t, effects))
                     .ToList())
            concrete.RemoveAbility(dead);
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
