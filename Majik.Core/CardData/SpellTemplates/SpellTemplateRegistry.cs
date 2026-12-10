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
        _byName = OrderedTemplates.ToLookup(t => t.Name, StringComparer.Ordinal);
    }

    private readonly ILookup<string, ISpellTemplate> _byName;

    /// <summary>The templates called <paramref name="name"/>, in order: a
    /// lookup by name, not a search over the templates.</summary>
    public IEnumerable<ISpellTemplate> Named(string name) => _byName[name];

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
        // #3538 — a template binds only when its match accounts for the whole
        // text; one that would drop a rider (Lightning Helix's life gain) does
        // not bind, and a later template may.
        if (FirstBinding(ctx, accept: allowPartial ? null : t => SpellTemplateCoverage.Unaccounted(t, ctx).Length == 0,
                printedTargets: !allowPartial)
            is not var (t, def)) return null;
        // A lower-priority template would bind only part of the text.
        if (DefinesXInText(ctx.Entity) && def.HasVariableX) return null;
        // #4014 — the printed additional cost goes with the definition the
        // template bound (unchanged when the cost is not modelled, #4147).
        return PrintedAdditionalCost.Attach(def, ctx.Entity, ctx.EventBus)?.WithIntentStamp(t.Intent);
    }

    /// <summary>The first template, in order and not skipped, that binds
    /// <paramref name="ctx"/> and that <paramref name="accept"/> accepts (#3538:
    /// one whose match accounts for the whole text), with its definition (not
    /// yet intent-stamped). With <paramref name="partialFallback"/>, the first
    /// that binds at all when none is accepted. Null when none does, or when a
    /// template refuses the text (checked first, before any binds, #4005).</summary>
    public (ISpellTemplate Template, SpellDefinition Definition)? FirstBinding(
        SpellBindContext ctx, Func<ISpellTemplate, bool>? skip = null,
        Func<ISpellTemplate, bool>? accept = null, bool partialFallback = false, bool printedTargets = false)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (Refuser(ctx.Text, skip) is { } refuser)
        {
            Refused(ctx.Entity.Name, refuser, ctx.Text, () =>
                OrderedTemplates.FirstOrDefault(o => skip?.Invoke(o) != true && o.TryBind(ctx) is not null));
            return null;
        }
        (ISpellTemplate, SpellDefinition)? fallback = null;
        foreach (var t in OrderedTemplates)
        {
            if (skip?.Invoke(t) == true) continue;
            if (t.TryBind(ctx) is not { } def) continue;
            // #4908 — CR 115.1: a card's full binding targets what the card prints.
            // A template whose target phrase is not the card's does not bind
            // it; a partial binding is a listed, refused spell already, and a
            // mode's text is judged with its card.
            if (printedTargets && PrintedTargets.Unprinted(ctx.Entity, def) is not null) continue;
            if (accept is null || accept(t)) return (t, def);
            if (partialFallback) fallback ??= (t, def);
        }
        return fallback;
    }

    // A template that refuses the text, whatever its priority: a template
    // above it would bind the text without the part it refused (Flames of
    // the Raze-Boar's target damage without its "each other creature").
    private ISpellTemplate? Refuser(string text, Func<ISpellTemplate, bool>? skip) =>
        OrderedTemplates.FirstOrDefault(t => skip?.Invoke(t) != true && t.Refuses(text));

    /// <summary>The first template, in order and not skipped, whose
    /// <see cref="ISpellTemplate.TryExtractParams(string)"/> reads
    /// <paramref name="text"/> and that <paramref name="accept"/> accepts
    /// (#3538), with the params; with <paramref name="partialFallback"/>, the
    /// first that reads it at all when none is accepted. Null when none does,
    /// or when a template refuses the text (checked first, #4005).</summary>
    public (ISpellTemplate Template, IReadOnlyDictionary<string, string> Params)? FirstExtraction(
        string text, string cardName, Func<ISpellTemplate, bool>? skip = null,
        Func<ISpellTemplate, bool>? accept = null, bool partialFallback = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Refuser(text, skip) is { } refuser)
        {
            Refused(cardName, refuser, text, () =>
                OrderedTemplates.FirstOrDefault(o => skip?.Invoke(o) != true
                    && SpellTemplateBindHelper.CachedTryExtractParams(o, text) is not null));
            return null;
        }
        (ISpellTemplate, IReadOnlyDictionary<string, string>)? fallback = null;
        foreach (var t in OrderedTemplates)
        {
            if (skip?.Invoke(t) == true) continue;
            if (SpellTemplateBindHelper.CachedTryExtractParams(t, text) is not { } p) continue;
            if (accept is null || accept(t)) return (t, p);
            if (partialFallback) fallback ??= (t, p);
        }
        return fallback;
    }

    /// <summary>One search ended by a refusal: the card, the template that
    /// refused, the text, and the template that would otherwise have bound
    /// it (null when none would).</summary>
    public sealed record Refusal(string Card, string Template, string Text, string? WouldHaveBound);

    // What the scopes open on this flow record; nothing when none is open.
    private static readonly AsyncLocal<(List<Refusal>? Refusals, ReadCount? Reads)> Log = new();

    /// <summary>Records every refusal made on this flow while the returned
    /// scope is open: the guard that lists the cards a refusal keeps from a
    /// partial binding reads it.</summary>
    public static IDisposable RecordRefusals(List<Refusal> into)
    {
        var previous = Log.Value;
        Log.Value = previous with { Refusals = into };
        return new Restore(() => Log.Value = previous);
    }

    /// <summary>Counts how many times a template's pattern is run over a text
    /// on this flow until it is disposed: the work of a bind, which the
    /// machine's load does not change (#5203).</summary>
    internal sealed class ReadCount : IDisposable
    {
        private readonly (List<Refusal>? Refusals, ReadCount? Reads) _previous;

        public ReadCount()
        {
            _previous = Log.Value;
            Log.Value = _previous with { Reads = this };
        }

        public long Reads { get; private set; }

        public void Add() => Reads++;

        public void Dispose() => Log.Value = _previous;
    }

    /// <summary><see cref="ISpellTemplate.TryExtractParams(string)"/>, counted
    /// by an open <see cref="ReadCount"/>.</summary>
    internal static IReadOnlyDictionary<string, string>? CountedRead(ISpellTemplate template, string text)
    {
        Log.Value.Reads?.Add();
        return template.TryExtractParams(text);
    }

    private static void Refused(string card, ISpellTemplate t, string text, Func<ISpellTemplate?> wouldHaveBound)
    {
        if (Log.Value.Refusals is not { } log) return;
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
