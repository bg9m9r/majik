using Majik.Core.Abilities;

namespace Majik.Core.Effects;

/// <summary>A registered replacement whose intent type is known to its implementation.</summary>
public interface IReplacementEffect
{
    /// <summary>The first applicable step of CR 616.1 determines the eligible effects.</summary>
    ReplacementStep Step => ReplacementStep.Other;

    /// <summary>The card whose own entry ability supplies this effect, if any.</summary>
    Cards.ICard? EntryAbilitySource => null;

    internal IReplacementEffect OnPrintedFace(Cards.Card source, int ordinal);
}

/// <summary>The precedence of replacement and prevention effects in CR 616.1a–e.</summary>
public enum ReplacementStep
{
    SelfReplacement,
    IncomingControl,
    EnterAsCopy,
    EnterBackFaceUp,
    Other,
}

/// <summary>
/// CR 614 — replacement effect. Inspects an "intent" (a "would-happen"
/// event) and either lets it through unchanged, transforms it, or cancels
/// it (returns null). One-shot effects unregister after firing.
///
/// Each effect type is parameterised by the intent type it inspects;
/// the bus dispatches on the runtime intent type.
///
/// <para>
/// PLAN 08 — replacement effects that PROMPT a player (shock-land "pay 2
/// life", Mox Diamond "discard a land", Dredge "dredge?") override
/// <see cref="ReplaceAsync"/> so the bus can <c>await</c> the agent off the
/// live <see cref="ResolutionContext"/> instead of blocking a thread-pool
/// thread on a sync-over-async bridge. The synchronous <see cref="Replace"/>
/// is retained for the non-prompting / registry-fallback paths and for the
/// many direct-call unit tests that drive the bus via
/// <see cref="ReplacementBus.Apply{TIntent}"/>; its default
/// <see cref="ReplaceAsync"/> shim simply forwards to it.
/// </para>
/// </summary>
public interface IReplacementEffect<TIntent> : IReplacementEffect
    where TIntent : class
{
    IReplacementEffect IReplacementEffect.OnPrintedFace(Cards.Card source, int ordinal) =>
        new Definitions.FaceReplacement<TIntent>(source, ordinal, this);

    bool Applies(TIntent intent, IReadOnlyList<object> history);
    TIntent? Replace(TIntent intent, IReadOnlyList<object> history);

    /// <summary>
    /// PLAN 08 — async replacement (CR 614). Prompting replacements override
    /// this to <c>await</c> the agent off <paramref name="ctx"/>; the default
    /// shim forwards to the synchronous <see cref="Replace"/> so non-prompting
    /// replacements need no change. Called by
    /// <see cref="ReplacementBus.ApplyAsync{TIntent}"/>.
    /// </summary>
    ValueTask<TIntent?> ReplaceAsync(
        TIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
        => new(Replace(intent, history));

    bool OneShot { get; }
    object? Tag { get; }

    /// <summary>
    /// #3929 — true when applying this replacement involves a player's
    /// choice (CR 614.12, "you may": a shock land's 2 life, a reveal land, "as
    /// it enters, choose", "you may have it enter as a copy"). A move that
    /// cannot ask (a card definition's synchronous direct add, see
    /// <see cref="ReplacementBus.ApplyWithoutChoices{TIntent}"/>) does not
    /// apply it rather than silently choosing for the player.
    /// </summary>
    bool RequiresChoice => false;

    /// <summary>
    /// #4710 — what a move that cannot ask (a synchronous direct add,
    /// <see cref="ReplacementBus.ApplyWithoutChoices{TIntent}"/>) does with a
    /// replacement that <see cref="RequiresChoice"/>. A choice whose text says
    /// what happens when it is not taken ("you may pay 2 life. If you don't,
    /// it enters tapped", CR 614.1c) returns that event: nothing is paid or
    /// revealed. A choice with no such branch (a card name, a creature type,
    /// "you may have it enter as a copy") is not applied: the event unchanged,
    /// which is the default. Either way the skipped choice is reported.
    /// </summary>
    TIntent? IfNotAsked(TIntent intent, IReadOnlyList<object> history) => intent;

    /// <summary>
    /// CR 903.9b — true for a choice that no move may leave unasked: there is
    /// no "if you don't" to fall back on and no answer the game may give for
    /// the player. <see cref="Replace"/> then asks the player itself, through
    /// <see cref="ReplacementBus.AskNow"/>, so a move with no context to ask
    /// through (the synchronous move, a direct add,
    /// <see cref="ReplacementBus.ApplyWithoutChoices{TIntent}"/>) applies it
    /// like any other and <see cref="IfNotAsked"/> is never used. The engine's
    /// thread waits there, as it does for the order of CR 616.1.
    /// </summary>
    bool AsksOnEveryPath => false;

    /// <summary>
    /// CR 614.5 — a replacement effect applies to an event once. True for the
    /// stated exception (CR 903.9b, a commander's return to the command zone):
    /// after another replacement has changed the event, this one is looked at
    /// again. It is not looked at twice in a row: nothing has changed since
    /// the player answered.
    /// </summary>
    bool MayApplyMoreThanOnce => false;

    /// <summary>CR 614.17 — this is a "can't" ("can't gain life", "can't
    /// enter the battlefield"): it holds before anything else applies and is
    /// never part of the affected player's choice.</summary>
    bool IsProhibition => false;

    /// <summary>What <see cref="Replace"/> would return, doing nothing: orders
    /// are tried before one is chosen (CR 616.1). Override it whenever
    /// <see cref="Replace"/> does anything besides rewriting the event.</summary>
    TIntent? Preview(TIntent intent, IReadOnlyList<object> history) => Replace(intent, history);

    /// <summary>What <see cref="Replace"/> does besides rewriting the event,
    /// in words ("with a void counter"), so an order that does it reads
    /// differently from one that does not. Null for a rewrite alone.</summary>
    string? Instead(TIntent intent) => null;
}

/// <summary>Convenience implementation backed by delegates. Without an async
/// body its <c>replace</c> must only rewrite the event: it is tried before an
/// order is chosen (CR 616.1).</summary>
public sealed class LambdaReplacement<TIntent> : IReplacementEffect<TIntent>, IReplacementSource
    where TIntent : class
{
    private readonly Func<TIntent, IReadOnlyList<object>, bool> _applies;
    private readonly Func<TIntent, IReadOnlyList<object>, TIntent?> _replace;
    private readonly Func<TIntent, IReadOnlyList<object>, ResolutionContext, ValueTask<TIntent?>>? _replaceAsync;

    public bool OneShot { get; }
    public object? Tag { get; }
    public ReplacementStep Step { get; }
    public Cards.ICard? EntryAbilitySource { get; }

    /// <summary>A replacement with an async body asks a player.</summary>
    public bool RequiresChoice => _replaceAsync is not null;

    /// <inheritdoc />
    public bool IsProhibition { get; }

    /// <inheritdoc />
    public Majik.Core.Cards.ICard? Source { get; }

    /// <summary>Without a <see cref="Source"/>, a card or name given as the
    /// <see cref="Tag"/>.</summary>
    public string? SourceName => Source?.Name ?? (Tag as Majik.Core.Cards.ICard)?.Name ?? Tag as string;

    public LambdaReplacement(
        Func<TIntent, IReadOnlyList<object>, bool> applies,
        Func<TIntent, IReadOnlyList<object>, TIntent?> replace,
        bool oneShot = false,
        object? tag = null,
        bool prohibition = false,
        Majik.Core.Cards.ICard? source = null,
        ReplacementStep step = ReplacementStep.Other,
        Cards.ICard? entryAbilitySource = null)
    {
        _applies = applies ?? throw new ArgumentNullException(nameof(applies));
        _replace = replace ?? throw new ArgumentNullException(nameof(replace));
        OneShot = oneShot;
        Tag = tag;
        IsProhibition = prohibition;
        Source = source;
        Step = step;
        EntryAbilitySource = entryAbilitySource;
    }

    /// <summary>
    /// PLAN 08 — async-aware ctor. Supply a <paramref name="replaceAsync"/>
    /// body for prompting replacements (Dredge — CR 702.52) so
    /// <see cref="ReplacementBus.ApplyAsync{TIntent}"/> can <c>await</c> the
    /// agent. The synchronous <paramref name="replace"/> is still required as
    /// the fallback used by <see cref="ReplacementBus.Apply{TIntent}"/> (the
    /// registry-derived / no-context path + direct-call unit tests).
    /// </summary>
    public LambdaReplacement(
        Func<TIntent, IReadOnlyList<object>, bool> applies,
        Func<TIntent, IReadOnlyList<object>, TIntent?> replace,
        Func<TIntent, IReadOnlyList<object>, ResolutionContext, ValueTask<TIntent?>> replaceAsync,
        bool oneShot = false,
        object? tag = null,
        ReplacementStep step = ReplacementStep.Other,
        Cards.ICard? entryAbilitySource = null)
    {
        _applies = applies ?? throw new ArgumentNullException(nameof(applies));
        _replace = replace ?? throw new ArgumentNullException(nameof(replace));
        _replaceAsync = replaceAsync ?? throw new ArgumentNullException(nameof(replaceAsync));
        Step = step;
        EntryAbilitySource = entryAbilitySource;
        OneShot = oneShot;
        Tag = tag;
    }

    public bool Applies(TIntent intent, IReadOnlyList<object> history) => _applies(intent, history);
    public TIntent? Replace(TIntent intent, IReadOnlyList<object> history) => _replace(intent, history);

    public ValueTask<TIntent?> ReplaceAsync(
        TIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
        => _replaceAsync != null
            ? _replaceAsync(intent, history, ctx)
            : new ValueTask<TIntent?>(_replace(intent, history));
}
