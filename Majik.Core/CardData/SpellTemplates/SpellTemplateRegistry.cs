using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// Picks the first ISpellTemplate (highest Priority first) that produces
/// a non-null SpellDefinition for the given context. Returns null when
/// no template matches, or when a template refuses the text first
/// (<see cref="ISpellTemplate.Refuses"/>). Every search over the templates
/// (the whole card, a mode, a clause, a convoke or strive body) goes
/// through <see cref="FirstBinding"/> or <see cref="FirstExtraction"/>, so a
/// refusal ends each of them the same way.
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

    public SpellDefinition? TryBind(SpellBindContext ctx)
    {
        if (FirstBinding(ctx) is not var (t, def)) return null;
        // A lower-priority template would bind only part of the text.
        if (DefinesXInText(ctx.Entity) && def.HasVariableX) return null;
        return def.WithIntentStamp(t.Intent);
    }

    /// <summary>The first template, in order and not skipped, that binds
    /// <paramref name="ctx"/>, with its definition (not yet intent-stamped);
    /// null when none does or one refuses the text before any binds.</summary>
    public (ISpellTemplate Template, SpellDefinition Definition)? FirstBinding(
        SpellBindContext ctx, Func<ISpellTemplate, bool>? skip = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (Refuser(ctx.Text, skip) is { } refuser)
        {
            Refused(ctx.Entity.Name, refuser, ctx.Text, () =>
                OrderedTemplates.FirstOrDefault(o => skip?.Invoke(o) != true && o.TryBind(ctx) is not null));
            return null;
        }
        foreach (var t in OrderedTemplates)
        {
            if (skip?.Invoke(t) == true) continue;
            if (t.TryBind(ctx) is { } def) return (t, def);
        }
        return null;
    }

    // A template that refuses the text, whatever its priority: a template
    // above it would bind the text without the part it refused (Flames of
    // the Raze-Boar's target damage without its "each other creature").
    private ISpellTemplate? Refuser(string text, Func<ISpellTemplate, bool>? skip) =>
        OrderedTemplates.FirstOrDefault(t => skip?.Invoke(t) != true && t.Refuses(text));

    /// <summary>The first template, in order and not skipped, whose
    /// <see cref="ISpellTemplate.TryExtractParams(string)"/> reads
    /// <paramref name="text"/>, with the params; null when none does or one
    /// refuses the text before any reads it.</summary>
    public (ISpellTemplate Template, IReadOnlyDictionary<string, string> Params)? FirstExtraction(
        string text, string cardName, Func<ISpellTemplate, bool>? skip = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Refuser(text, skip) is { } refuser)
        {
            Refused(cardName, refuser, text, () =>
                OrderedTemplates.FirstOrDefault(o => skip?.Invoke(o) != true
                    && SpellTemplateBindHelper.CachedTryExtractParams(o, text) is not null));
            return null;
        }
        foreach (var t in OrderedTemplates)
        {
            if (skip?.Invoke(t) == true) continue;
            if (SpellTemplateBindHelper.CachedTryExtractParams(t, text) is { } p) return (t, p);
        }
        return null;
    }

    /// <summary>One search ended by a refusal: the card, the template that
    /// refused, the text, and the template that would otherwise have bound
    /// it (null when none would).</summary>
    public sealed record Refusal(string Card, string Template, string Text, string? WouldHaveBound);

    private static readonly AsyncLocal<List<Refusal>?> Log = new();

    /// <summary>Records every refusal made on this flow while the returned
    /// scope is open: the guard that lists the cards a refusal keeps from a
    /// partial binding reads it.</summary>
    public static IDisposable RecordRefusals(List<Refusal> into)
    {
        var previous = Log.Value;
        Log.Value = into;
        return new Restore(() => Log.Value = previous);
    }

    private static void Refused(string card, ISpellTemplate t, string text, Func<ISpellTemplate?> wouldHaveBound)
    {
        if (Log.Value is not { } log) return;
        log.Add(new Refusal(card, t.Name, text, wouldHaveBound()?.Name));
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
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
