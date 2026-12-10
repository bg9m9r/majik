// Majik.Core/CardData/SpellTemplates/ISpellTemplate.cs
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// A single pattern → SpellDefinition mapping. Implementations own their
/// regex (or other matching logic) and the spell construction.
/// Higher Priority wins when multiple templates would match.
///
/// Templates may opt into Phase-2 pre-compilation by overriding
/// <see cref="TryExtractParams"/> + <see cref="Rehydrate"/>. The
/// <see cref="TryBind"/> contract is unchanged — its default behavior
/// when the new methods are overridden is exposed via
/// <see cref="SpellTemplateBindHelper.DefaultTryBind"/> so opted-in
/// templates can keep one source of truth for the bind pipeline.
/// </summary>
public interface ISpellTemplate
{
    /// <summary>Higher = checked first. Use 100+ for very specific
    /// templates that must beat a more general one (e.g. CounterUnlessPay
    /// must beat CounterTargetSpell). Default catch-alls use 10.</summary>
    int Priority { get; }

    /// <summary>Stable identifier used in coverage reports and logs.</summary>
    string Name { get; }

    /// <summary>
    /// Strategic intent for the bot. Templates declare what kind of
    /// effect they produce; <c>HeuristicBotAgent</c> reads this to pick
    /// modes / targets / mana-hold decisions without parsing oracle text.
    /// Default <see cref="BotIntent.None"/> for templates not yet annotated
    /// — the bot falls back to legacy label sniffing for those cases.
    /// See <c>docs/superpowers/specs/2026-05-22-bot-intent-classifier-design.md</c>.
    /// </summary>
    BotIntent Intent => BotIntent.None;

    /// <summary>Return null if this template doesn't match.</summary>
    SpellDefinition? TryBind(SpellBindContext ctx);

    /// <summary>
    /// #3538 — printed text this template implements without its pattern
    /// matching it (a library search's "then shuffle", a copy's "you may
    /// choose new targets for the copy"). <see cref="SpellTemplateCoverage"/>
    /// counts it as accounted for. Declare only what the definition really
    /// does; anything else left over keeps the template from binding.
    /// </summary>
    IReadOnlyList<System.Text.RegularExpressions.Regex> ImpliedText => SpellTemplateCoverage.NoImpliedText;

    /// <summary>
    /// Whether the template's <see cref="Rehydrate"/> can produce a valid
    /// <see cref="SpellDefinition"/> with the supplied
    /// <see cref="SpellBindContext"/>. Used by the live <c>TryBind</c>
    /// path AND the compiled fast path to short-circuit before invoking
    /// <see cref="Rehydrate"/> on a context that's missing a dependency.
    ///
    /// Default: <c>true</c>. Templates that require optional services
    /// from <see cref="SpellBindContext"/> (e.g.
    /// <see cref="SpellBindContext.Effects"/> for static-effect templates)
    /// override and check those dependencies here. Returning <c>false</c>
    /// behaves the same as the template not matching at all — the registry
    /// moves on to the next candidate.
    /// </summary>
    bool CanBind(SpellBindContext ctx) => true;

    /// <summary>
    /// #4005 — whether this template recognises its effect in
    /// <paramref name="oracleText"/> but cannot read all of it (a sweep whose
    /// description has a word the selector does not read). The search for a
    /// template then ends with nothing bound, whatever the priorities: any
    /// other template would bind only part of the text (Martial Coup's
    /// tokens without its wrath).
    /// Default: <c>false</c>.
    /// </summary>
    bool Refuses(string oracleText) => false;

    // --------------------------------------------------------------------
    // Phase 2 seam: split parsing (oracle text → params) from construction
    // (params + ctx → SpellDefinition). Pre-compile pipeline runs
    // TryExtractParams offline and persists the params dictionary; runtime
    // skips regex and calls Rehydrate(persisted params, ctx).
    //
    // Default impls let unmigrated templates keep their current TryBind
    // behavior with no compile-time fanout. Templates that opt into the
    // pipeline override both methods.
    // --------------------------------------------------------------------

    /// <summary>
    /// Pure parse — given oracle text, return extracted parameters as a
    /// stable string dictionary (JSON-serializable) or <c>null</c> when
    /// the template does not match. Implementations must NOT consult
    /// engine state — the result is cached in the compiled DB.
    ///
    /// Default: returns <c>null</c>. Override to opt into pre-compilation.
    /// </summary>
    IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) => null;

    /// <summary>
    /// Context-aware overload of <see cref="TryExtractParams(string)"/>.
    /// Default impl delegates to the string overload using
    /// <see cref="SpellBindContext.Text"/> (post-<see cref="OracleTextNormalizer"/>),
    /// preserving the existing contract for every template that only
    /// looks at the normalized effect text.
    ///
    /// Templates whose detection needs the un-normalized
    /// <see cref="SpellBindContext.RawText"/> — e.g. leading-keyword
    /// detectors like Strive / Convoke or additional-cost prefixes —
    /// override this overload so the offline compile pipeline can see
    /// the same signal as the live binder.
    /// </summary>
    IReadOnlyDictionary<string, string>? TryExtractParams(SpellBindContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return TryExtractParams(ctx.Text);
    }

    /// <summary>
    /// Given parameters previously produced by
    /// <see cref="TryExtractParams"/> (possibly round-tripped through
    /// JSON storage) and a live <see cref="SpellBindContext"/>, build the
    /// final <see cref="SpellDefinition"/>.
    ///
    /// Default: throws — only callable on templates that opted in. The
    /// throw is intentional rather than returning null so a mis-wired
    /// pipeline is loud, not silent.
    /// </summary>
    SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        throw new NotSupportedException(
            $"Template '{Name}' does not implement Rehydrate. " +
            "Override TryExtractParams + Rehydrate to opt into pre-compilation, " +
            "or use TryBind directly.");
}

public sealed record SpellBindContext(
    CardEntity Entity,
    Player Caster,
    Func<object, object> Resolver,
    Majik.Core.Effects.ContinuousEffectsService? Effects,
    Majik.Core.Stack.Stack? Stack,
    Majik.Core.Effects.ReplacementBus? Replacements = null,
    Majik.Core.Abilities.TriggerManager? Triggers = null,
    Majik.Core.Events.IEventBus? EventBus = null,
    Majik.Core.Services.ZoneService? Zones = null,
    Majik.Core.Cards.ICard? Card = null,
    IReadOnlyList<Player>? Players = null)
{
    /// <summary>
    /// A cast-time context whose services come from the game's one
    /// <see cref="GameServices"/> bundle, the same bundle the card-build
    /// path (<see cref="CardBuildContext"/>) uses (#3654 stage 1).
    /// </summary>
    public static SpellBindContext For(
        CardEntity entity,
        Player caster,
        Func<object, object> resolver,
        GameServices services,
        Majik.Core.Cards.ICard? card = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new SpellBindContext(entity, caster, resolver, services.Effects, services.Stack,
            services.Replacements, services.Triggers, services.EventBus, services.Zones, card, services.Players());
    }

    public string Text => OracleTextNormalizer.NormalizeForCard(Entity.OracleText ?? string.Empty, Entity.Name);

    /// <summary>
    /// PR-B: extra-folded view of <see cref="Text"/> in which:
    ///   * adjacent mana-pip runs collapse to the literal "{cost}";
    ///   * standalone integer counts in known noun contexts collapse to
    ///     the literal "n".
    /// Templates that match on a family that varies only in numeric value
    /// (e.g. "deals N damage to any target" across Lightning Bolt /
    /// Burst Lightning / Lava Spike) anchor on this view, then capture the
    /// concrete N from <see cref="Text"/> with a scoped regex. See
    /// <see cref="OracleTextNormalizer.NormalizeFolded"/>.
    /// </summary>
    public string TextFolded => OracleTextNormalizer.NormalizeFolded(Entity.OracleText ?? string.Empty, Entity.Name);

    /// <summary>
    /// Raw oracle text BEFORE <see cref="OracleTextNormalizer"/> strips
    /// any leading passive-keyword / additional-cost prefixes. Bespoke
    /// templates that need to detect those stripped prefixes (e.g.
    /// "As an additional cost to cast this spell, sacrifice a creature.")
    /// match against this rather than <see cref="Text"/>.
    /// </summary>
    public string RawText => Entity.OracleText ?? string.Empty;
}

/// <summary>Shared parsing helpers used across templates.</summary>
public static class SpellTemplateHelpers
{
    /// <summary>Translate "a"/"an"/"one".."ten" or a digit string to int.
    /// Returns 0 when neither.</summary>
    public static int WordToInt(string s) =>
        s.ToLowerInvariant() switch
        {
            "a" or "an" or "one" => 1,
            "two" => 2, "three" => 3, "four" => 4, "five" => 5,
            "six" => 6, "seven" => 7, "eight" => 8, "nine" => 9, "ten" => 10,
            _ => int.TryParse(s, out var n) ? n : 0,
        };
}

/// <summary>
/// Bridges the Phase-1 <c>TryBind</c> contract with the Phase-2
/// <c>TryExtractParams + Rehydrate</c> split. Templates that override both
/// new methods can route their <c>TryBind</c> through
/// <see cref="DefaultTryBind"/> instead of duplicating the
/// "extract then build" flow.
/// </summary>
public static class SpellTemplateBindHelper
{
    public static SpellDefinition? DefaultTryBind(ISpellTemplate template, SpellBindContext ctx)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(ctx);

        if (!template.CanBind(ctx)) return null;
        // CR 700.2 — a modal spell's modes are bound by the modal composer,
        // mode by mode. A single-effect template matching one mode's words
        // in the whole text would bind that mode alone and drop the others
        // (Molten Collapse's creature mode, #3722 review).
        if (template is not ModalChooseOneTemplate && ctx.Text.Contains('•')) return null;
        var @params = CachedTryExtractParams(template, ctx.Text);
        return @params is null ? null : template.Rehydrate(@params, ctx);
    }

    // ── TryExtractParams memo (bot-search measured hot path) ────────────────
    // TryExtractParams is contractually PURE ("must NOT consult engine
    // state — the result is cached in the compiled DB"), so its result for a
    // given (template, text) pair never changes within a process. Every cast
    // walks the whole registry (the offline compiled-template cache was
    // deleted with the SQLite store), and the MCTS sandbox casts constantly —
    // the registry's regex scan measured ~30% of all per-iteration
    // allocations. Templates are process-wide singletons, so reference
    // identity is a valid key half. The returned dictionary is shared across
    // binds; Rehydrate implementations only read it (verified).
    //
    // Soft cap: insertion stops on a full cache (correctness unaffected) —
    // the distinct key set is bounded by templates × distinct oracle texts.
    private const int ExtractCacheCapacity = 65536;

    private static readonly ExtractMemo ExtractCache = new();

    private readonly record struct TemplateTextKey(ISpellTemplate Template, string Text);

    /// <summary>The memo, with its own count: <c>ConcurrentDictionary.Count</c>
    /// takes every lock of the table, which threads that all miss (a full
    /// cache) then queue on, so a run of guards over the whole pool took
    /// several times as long as one alone (#5245).</summary>
    private sealed class ExtractMemo
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<
            TemplateTextKey, IReadOnlyDictionary<string, string>?> _entries = new();
        private int _count;

        public IEnumerable<TemplateTextKey> Keys => _entries.Keys;

        public bool TryGetValue(TemplateTextKey key, out IReadOnlyDictionary<string, string>? value) =>
            _entries.TryGetValue(key, out value);

        public void TryAdd(TemplateTextKey key, IReadOnlyDictionary<string, string>? value)
        {
            if (Volatile.Read(ref _count) < ExtractCacheCapacity && _entries.TryAdd(key, value))
                Interlocked.Increment(ref _count);
        }

        public void Clear()
        {
            _entries.Clear();
            Volatile.Write(ref _count, 0);
        }
    }

    /// <summary>The texts with a kept result (#4857 guard).</summary>
    internal static IEnumerable<string> KeptTexts => ExtractCache.Keys.Select(k => k.Text);

    internal static void ForgetForTests() => ExtractCache.Clear();

    /// <summary>
    /// Memoized <see cref="ISpellTemplate.TryExtractParams(string)"/> — same
    /// contract, same result, computed once per (template, text) pair. Used
    /// by <see cref="DefaultTryBind"/> and the clause composer's per-clause
    /// template scan.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? CachedTryExtractParams(
        ISpellTemplate template, string text)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(text);

        var key = new TemplateTextKey(template, text);
        if (ExtractCache.TryGetValue(key, out var hit)) return hit;

        // #4857 — a removal candidate of the whole-text check is no card's
        // text: what is read for it is kept for that check only.
        if (SpellTemplateCoverage.Probing is { } probe)
        {
            if (!probe.Extracted.TryGetValue((template, text), out var tried))
                probe.Extracted[(template, text)] = tried = SpellTemplateRegistry.CountedRead(template, text);
            return tried;
        }

        var @params = SpellTemplateRegistry.CountedRead(template, text);
        ExtractCache.TryAdd(key, @params);
        return @params;
    }
}
