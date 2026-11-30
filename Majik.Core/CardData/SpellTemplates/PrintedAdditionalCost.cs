using Majik.Core.CardData;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #4014 — CR 601.2b, 601.2f-h: a spell bound from its text keeps the
/// additional cost printed on it. The normalizer strips the sentence "As an
/// additional cost to cast this spell, …" so templates can match the effect;
/// this puts the cost back on whatever template bound the card, read once by
/// <see cref="AdditionalCostSentence"/>. A template that attaches the cost
/// itself (Kuldotha Rebirth's) keeps its own. A cost the engine does not model
/// yet is not charged, so the card stays castable as before: it is listed in
/// <see cref="UnchargedAdditionalCosts"/> (shrink-only), and the sentence counts
/// as text its template leaves unaccounted for (#3538), so an instant or
/// sorcery binds only from <see cref="PartialTemplateBinds"/>. Whether such
/// spells stay castable is the owner's decision
/// (<see cref="UnchargedAdditionalCosts.DecisionIssue"/>).
/// </summary>
public static class PrintedAdditionalCost
{
    /// <summary><paramref name="definition"/> with the card's printed
    /// additional cost; unchanged when that cost is not modelled.</summary>
    public static SpellDefinition? Attach(SpellDefinition definition, CardEntity entity, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(entity);
        var clause = AdditionalCostSentence.Find(entity.OracleText);
        if (clause is null || AdditionalCostSentence.IsOptional(clause)) return definition;
        if (definition.AdditionalCostsOrEmpty.Count > 0) return definition;
        return AdditionalCostSentence.Parse(clause, eventBus) is { } costs
            ? definition with { AdditionalCosts = costs }
            : definition;
    }

    /// <summary>Whether <paramref name="oracleText"/> has a required
    /// additional-cost sentence the engine models (so it is charged).</summary>
    public static bool IsModelled(string? oracleText) =>
        AdditionalCostSentence.Find(oracleText) is { } clause
        && !AdditionalCostSentence.IsOptional(clause)
        && AdditionalCostSentence.Parse(clause, null) is not null;

    /// <summary>Whether <paramref name="oracleText"/> has a required
    /// additional-cost sentence the engine does not model yet (not charged).</summary>
    public static bool IsUncharged(string? oracleText) =>
        AdditionalCostSentence.Find(oracleText) is { } clause
        && !AdditionalCostSentence.IsOptional(clause)
        && AdditionalCostSentence.Parse(clause, null) is null;

    /// <summary>
    /// CR 601.2f — a permanent spell's definition is only its printed
    /// additional cost (it resolves by entering the battlefield, CR 608.3), or
    /// <see langword="null"/> when it has none, or when the engine does not
    /// model it yet: the card then casts as before, without the cost
    /// (<see cref="UnchargedAdditionalCosts"/>).
    /// </summary>
    public static SpellDefinition? ForPermanentSpell(CardEntity entity, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var clause = AdditionalCostSentence.Find(entity.OracleText);
        if (clause is null || AdditionalCostSentence.IsOptional(clause)) return null;
        if (AdditionalCostSentence.Parse(clause, eventBus) is not { } costs) return null;
        return SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>()) with { AdditionalCosts = costs };
    }
}
