using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>
/// CR 702.51 — Convoke. "Your creatures can help cast this spell."
///
/// <para>The <see cref="OracleTextNormalizer"/> already strips the leading
/// "Convoke (...)" reminder before any template sees <see cref="SpellBindContext.Text"/>,
/// so the underlying effect text (e.g. "Destroy target tapped creature.",
/// "Prevent all damage that would be dealt by creatures this turn.")
/// generally binds via the regular effect templates. This bespoke
/// template adds two pieces on top:</para>
///
/// <list type="number">
///   <item>It RECOGNISES the Convoke prefix on <see cref="SpellBindContext.RawText"/>
///         so coverage reports can attribute these cards.</item>
///   <item>It RECURSIVELY rebinds the post-strip effect via the registry,
///         then returns the inner <see cref="SpellDefinition"/> unchanged.
///         This guarantees the inner effect resolves identically whether
///         or not this template ran, while keeping a single entry point
///         that future cost-reduction wiring can hook into.</item>
/// </list>
///
/// <para><b>Convoke cost-reduction is now wired end-to-end.</b> The
/// machinery lives in <see cref="Majik.Core.Costs.ConvokeAdditionalCost"/>
/// (the working primitive routed through <see cref="SpellCastFlow"/>'s
/// CR 601.2f additional-cost rail — taps the chosen creatures and folds
/// the per-tap reduction into the mana cost) and
/// <see cref="Majik.Core.Costs.ConvokeAlternativeCost"/> (the discovery
/// shim used by the bot's alt-cost probe surface). This template still
/// only sets the inline Convoke <see cref="KeywordAbility"/> marker on
/// templated cards — callers who want per-cast reduction pre-select the
/// creatures via the relevant factory's <c>BuildAdditionalCost</c>
/// (mirroring <see cref="Majik.Core.CardData.Factories.ChordOfCallingFactory.BuildAdditionalCost"/>).
/// An agent-prompt for template-bound Convoke cards remains deferred —
/// same posture as the Improvise agent-prompt gap.</para>
///
/// <para>Priority 95: high enough to beat the catch-all
/// <c>ClauseCompositionTemplate</c> (priority 10) and the generic
/// effect templates (50–80) on cards whose post-strip text would
/// otherwise match nothing — without overshooting the modal composer
/// (priority 250) for cards like Artistic Refusal whose body is
/// "Choose one or both —".</para>
/// </summary>
public sealed class ConvokeTemplate : ISpellTemplate, SpellTemplateCoverage.IBindsThroughOtherTemplates
{
    private static readonly Regex ConvokePrefix = new(
        @"^\s*convoke\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private SpellTemplateRegistry? _registry;

    public int Priority => 95;
    public string Name => "Convoke";

    // BotIntent.None: Convoke is a cost modifier, not an effect category.
    // The inner SpellDefinition's intent (stamped by whichever template
    // matched the post-strip text) carries the strategic signal.
    public BotIntent Intent => BotIntent.None;

    public void SetRegistry(SpellTemplateRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    public bool CanBind(SpellBindContext ctx) => _registry is not null;

    public SpellDefinition? TryBind(SpellBindContext ctx)
    {
        if (_registry == null) return null;
        if (!ConvokePrefix.IsMatch(ctx.RawText)) return null;

        // The effect text is ctx.Text (the normalizer drops the convoke
        // line): the template that accounts for all of it binds it, as for a
        // spell without convoke. With no such template the spell is bound
        // only when it is listed as a partial bind (#3538), and with no
        // template at all it has no definition: a spell that resolves and
        // does nothing is not cast (CR 608.2, #4887).
        return SpellTemplateCoverage.InnerBinding(_registry, ctx) is { } hit
            ? hit.Definition.WithIntentStamp(hit.Template.Intent)
            : null;
    }

    /// <summary>#4887 — what the template bound under the convoke line
    /// leaves unaccounted for.</summary>
    public string Unaccounted(SpellBindContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return _registry is null || !ConvokePrefix.IsMatch(ctx.RawText)
            ? ""
            : SpellTemplateCoverage.UnaccountedThrough(_registry, ctx);
    }

    /// <summary>
    /// Context-aware compile-time detection — anchors on
    /// <see cref="SpellBindContext.RawText"/> because the
    /// <see cref="OracleTextNormalizer"/> strips the Convoke reminder from
    /// <see cref="SpellBindContext.Text"/>. The string overload (default
    /// null) keeps the legacy path unchanged.
    /// </summary>
    public IReadOnlyDictionary<string, string>? TryExtractParams(SpellBindContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ConvokePrefix.IsMatch(ctx.RawText) ? EmptyParams.Instance : null;
    }

    /// <summary>
    /// Rehydrate from the compiled-template fast path. Inner binding
    /// requires the live registry + caster, so we delegate to
    /// <see cref="TryBind"/>. Throws when TryBind returns null so a
    /// mis-wired fast path surfaces immediately.
    /// </summary>
    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        TryBind(ctx) ?? throw new InvalidOperationException(
            $"Convoke Rehydrate could not bind '{ctx.Entity.Name}' — TryBind returned null.");
}
