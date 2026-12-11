using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 614.1c — "enters tapped unless [condition]" replacement, evaluated
/// against the controller's board state at the moment of ETB. The condition
/// is a delegate so each oracle variant (subtype check, count check, etc)
/// can plug in its own predicate without growing this class.
///
/// Returns the intent with <see cref="ZoneMoveIntent.EntersTapped"/> = true
/// when the condition is unmet; otherwise leaves the intent untouched
/// (permanent enters untapped). The card itself is excluded from any
/// "other permanents" tallies via the <c>self</c> parameter.
///
/// <para>
/// #4710 — "As this land enters, you may pay N life / reveal a card. If you
/// don't, it enters tapped" (CR 614.1c, 614.12) is a player's choice: built
/// with an async condition, the replacement asks on the awaited move path
/// (<see cref="ReplacementBus.ApplyAsync{TIntent}"/>) through the normal prompt,
/// and never blocks a thread. A move that cannot ask (the synchronous
/// <see cref="Majik.Core.Services.ZoneService.MoveCard"/>) takes the "if you
/// don't" branch — it enters tapped, nothing is paid or revealed — and reports
/// the skipped choice (#4142), as <see cref="ShockLandReplacement"/> and the
/// "as it enters, choose" replacements do.
/// </para>
/// </summary>
public sealed class ConditionalEntersTappedReplacement : IReplacementEffect<ZoneMoveIntent>, IReplacementSource
{
    Majik.Core.Cards.ICard? IReplacementSource.Source => _card;

    private readonly ICard _card;
    private readonly Func<Player, ICard, bool>? _entersUntappedIf;
    private readonly Func<Player, ICard, ResolutionContext, ValueTask<bool>>? _entersUntappedIfAsync;

    /// <param name="card">The land/permanent this replacement is bound to.</param>
    /// <param name="entersUntappedIf">
    /// Predicate evaluated at ETB. Receives the controller and the entering
    /// card (so the predicate can exclude `self` from board-state counts).
    /// Return <c>true</c> to enter untapped; <c>false</c> to enter tapped.
    /// It asks nobody: a condition that is a player's choice uses the
    /// async constructor.
    /// </param>
    public ConditionalEntersTappedReplacement(ICard card, Func<Player, ICard, bool> entersUntappedIf)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _entersUntappedIf = entersUntappedIf ?? throw new ArgumentNullException(nameof(entersUntappedIf));
    }

    /// <param name="card">The land/permanent this replacement is bound to.</param>
    /// <param name="entersUntappedIfAsync">
    /// #4710 — the controller's choice (CR 614.1c, 614.12), awaited on the
    /// move's <see cref="ResolutionContext"/>: true when they paid or revealed
    /// and the permanent enters untapped. It makes any payment itself.
    /// </param>
    public ConditionalEntersTappedReplacement(
        ICard card, Func<Player, ICard, ResolutionContext, ValueTask<bool>> entersUntappedIfAsync)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _entersUntappedIfAsync = entersUntappedIfAsync ?? throw new ArgumentNullException(nameof(entersUntappedIfAsync));
    }

    public ICard EntryAbilitySource => _card;
    public bool OneShot => false;
    public object? Tag => this;

    /// <summary>#4710 — an async condition is a player's choice (CR 614.12).</summary>
    public bool RequiresChoice => _entersUntappedIfAsync is not null;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        var controller = intent.Controller ?? _card.Owner;
        if (controller is null) return intent with { EntersTapped = true };

        if (_entersUntappedIf is null)
        {
            // #4710 — no context to ask on: "if you don't, it enters tapped"
            // (CR 614.1c), and the skipped choice is reported (#4142).
            Majik.Core.Services.ZoneServiceRegistry.Get(controller)?.ReportChoiceSkipped(_card, this);
            return intent with { EntersTapped = true };
        }

        return _entersUntappedIf(controller, _card)
            ? intent
            : intent with { EntersTapped = true };
    }

    /// <summary>What <see cref="Replace"/> would do, without asking or
    /// reporting: a choice not yet made leaves the permanent tapped.</summary>
    public ZoneMoveIntent? Preview(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        _entersUntappedIf is null ? intent with { EntersTapped = true } : Replace(intent, history);

    /// <summary>#4710 — not asked: "if you don't, it enters tapped" (CR
    /// 614.1c). Only an async condition is a choice.</summary>
    public ZoneMoveIntent? IfNotAsked(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { EntersTapped = true };

    /// <summary>#4710 — the awaited path: the controller is asked through the
    /// move's context.</summary>
    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(
        ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
    {
        if (_entersUntappedIfAsync is null) return Replace(intent, history);
        ArgumentNullException.ThrowIfNull(ctx);
        var controller = intent.Controller ?? _card.Owner;
        if (controller is null) return intent with { EntersTapped = true };

        return await _entersUntappedIfAsync(controller, _card, ctx).ConfigureAwait(false)
            ? intent
            : intent with { EntersTapped = true };
    }
}
