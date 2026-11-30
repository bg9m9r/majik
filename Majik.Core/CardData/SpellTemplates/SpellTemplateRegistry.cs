using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// Picks the first ISpellTemplate (highest Priority first) that produces
/// a non-null SpellDefinition for the given context. Returns null when
/// no template matches.
/// </summary>
public sealed class SpellTemplateRegistry
{
    public IReadOnlyList<ISpellTemplate> OrderedTemplates { get; }

    public SpellTemplateRegistry(IEnumerable<ISpellTemplate> templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        OrderedTemplates = templates
            .OrderByDescending(t => t.Priority)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The first template that matches, whether or not it accounts
    /// for the whole text: the template-level entry point. The card build
    /// asks for full binds only (<see cref="TryBind(SpellBindContext, bool)"/>
    /// with allowPartial false, #3538).</summary>
    public SpellDefinition? TryBind(SpellBindContext ctx) => TryBind(ctx, allowPartial: true);

    /// <summary>With <paramref name="allowPartial"/> false, the first
    /// template that accounts for the whole text (#3538); with it true, the
    /// first template that matches at all. The card build falls back to a
    /// partial bind only for the spells on <see cref="PartialTemplateBinds"/>.</summary>
    public SpellDefinition? TryBind(SpellBindContext ctx, bool allowPartial)
    {
        var computedX = DefinesXInText(ctx.Entity);
        foreach (var t in OrderedTemplates)
        {
            if (t.TryBind(ctx) is not { } def) continue;
            // #3538 — a template binds only when its match accounts for the
            // whole text; one that would drop a rider (Lightning Helix's life
            // gain) does not bind, and a later template may.
            if (!allowPartial && SpellTemplateCoverage.Unaccounted(t, ctx).Length > 0) continue;
            // A lower-priority template would bind only part of the text.
            if (computedX && def.HasVariableX) return null;
            // #4014 — the printed additional cost goes with the definition, or
            // the card is not bound (a lower template would drop it too).
            return PrintedAdditionalCost.Attach(def, ctx.Entity, ctx.EventBus)?.WithIntentStamp(t.Intent);
        }
        return null;
    }

    /// <summary>
    /// CR 107.3 — a spell's X is chosen as it is cast only when {X} is in its
    /// mana cost. "..., where X is the number of ..." with no {X} in the cost
    /// defines X by the text (Tribal Flames' domain count), so a template that
    /// reads it as a cast-time X (and gets 0) misbinds the card: no template
    /// binds it, and the card's factory definition (if any) is used (#3698).
    /// </summary>
    internal static bool DefinesXInText(CardEntity entity) =>
        entity.OracleText?.Contains("where X is", StringComparison.OrdinalIgnoreCase) == true
        && entity.ManaCost?.Contains("{X}", StringComparison.Ordinal) != true;
}
