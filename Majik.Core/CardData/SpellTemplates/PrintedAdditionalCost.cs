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
/// leaves the card unbound — not castable — rather than castable for free.
/// </summary>
public static class PrintedAdditionalCost
{
    /// <summary><paramref name="definition"/> with the card's printed
    /// additional cost, or <see langword="null"/> when that cost is not
    /// modelled.</summary>
    public static SpellDefinition? Attach(SpellDefinition definition, CardEntity entity, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(entity);
        var clause = AdditionalCostSentence.Find(entity.OracleText);
        if (clause is null || AdditionalCostSentence.IsOptional(clause)) return definition;
        if (definition.AdditionalCostsOrEmpty.Count > 0) return definition;
        return AdditionalCostSentence.Parse(clause, eventBus) is { } costs
            ? definition with { AdditionalCosts = costs }
            : null;
    }

    /// <summary>
    /// CR 601.2f — a permanent spell's definition is only its printed
    /// additional cost (it resolves by entering the battlefield, CR 608.3), or
    /// <see langword="null"/> when it has none. An unmodelled cost yields a
    /// definition whose cost can never be paid, so the card is not castable.
    /// </summary>
    public static SpellDefinition? ForPermanentSpell(CardEntity entity, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var clause = AdditionalCostSentence.Find(entity.OracleText);
        if (clause is null || AdditionalCostSentence.IsOptional(clause)) return null;
        var costs = AdditionalCostSentence.Parse(clause, eventBus)
            ?? new IAdditionalCost[] { new UnmodelledAdditionalCost(clause) };
        return SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>()) with { AdditionalCosts = costs };
    }
}
