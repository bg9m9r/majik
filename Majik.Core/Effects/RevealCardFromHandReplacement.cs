using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 614.10 — "as this enters, you may reveal a [subtype] card from your hand"
/// replacement (Temple of the Dragon Queen — "you may reveal a Dragon card from
/// your hand"). Watches the permanent's own ETB <see cref="ZoneMoveIntent"/> and,
/// on the async production path, prompts the controller's
/// <see cref="IPlayerAgent"/> via
/// <see cref="IPlayerAgent.ChooseRevealCardFromHandAsync"/> when the controller
/// holds a matching card, stamping the result onto the shared
/// <see cref="RevealedFromHandFlag"/> that the paired
/// <see cref="ConditionalEntersTappedReplacement"/> reads.
///
/// <para>
/// This replacement never transforms the intent (it doesn't tap, doesn't cancel)
/// — it purely records "a [subtype] card was revealed this way" as a side effect
/// and passes the intent through unchanged, so it composes cleanly with the
/// enters-tapped chain. It must be registered <em>before</em> the conditional
/// tapped replacement so the flag is stamped first (CR 614.10 — the reveal is
/// part of the same "as this enters" event the tapped clause checks). Mirrors
/// <see cref="ChooseColorReplacement"/>'s side-effect-only, prompt-on-async-only
/// shape.
/// </para>
///
/// <para>
/// The synchronous <see cref="Replace"/> path (shape-only / no
/// <see cref="ResolutionContext"/> to prompt on) leaves the flag at its default
/// <see langword="false"/> — no card was revealed "this way", so the gating
/// condition falls back to its other half ("or you control a [subtype]").
/// </para>
/// </summary>
public sealed class RevealCardFromHandReplacement : IReplacementEffect<ZoneMoveIntent>
{
    private readonly ICard _card;
    private readonly IReadOnlyList<CardSubtype> _subtypes;
    private readonly string _matchLabel;
    private readonly RevealedFromHandFlag _flag;

    /// <param name="card">The land/permanent this replacement is bound to.</param>
    /// <param name="subtype">The subtype a revealed hand card must carry
    /// (Temple of the Dragon Queen → <see cref="CardSubtype.Dragon"/>).</param>
    /// <param name="matchLabel">Human-readable label for the prompt ("a Dragon
    /// card").</param>
    /// <param name="flag">Shared holder stamped when a matching card is revealed,
    /// read by the paired <see cref="ConditionalEntersTappedReplacement"/>.</param>
    public RevealCardFromHandReplacement(
        ICard card, CardSubtype subtype, string matchLabel, RevealedFromHandFlag flag)
        : this(card, new[] { subtype }, matchLabel, flag)
    {
    }

    /// <param name="subtypes">A revealed hand card must carry one of these
    /// (Port Town → Plains or Island; CR 205.3i, 305.6).</param>
    public RevealCardFromHandReplacement(
        ICard card, IReadOnlyList<CardSubtype> subtypes, string matchLabel, RevealedFromHandFlag flag)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _subtypes = subtypes is { Count: > 0 } ? subtypes : throw new ArgumentException("At least one subtype.", nameof(subtypes));
        _matchLabel = matchLabel ?? throw new ArgumentNullException(nameof(matchLabel));
        _flag = flag ?? throw new ArgumentNullException(nameof(flag));
    }

    public ICard EntryAbilitySource => _card;
    public bool OneShot => false;
    public object? Tag => this;

    /// <summary>#3929 — "you may reveal a card": a player's choice.</summary>
    public bool RequiresChoice => true;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    /// <summary>
    /// Synchronous path — no <see cref="ResolutionContext"/> to prompt on. A
    /// player choice must be <c>await</c>ed, never bridged sync-over-async, so
    /// the prompt lives exclusively on <see cref="ReplaceAsync"/>. Here the flag
    /// keeps its default <see langword="false"/>; the intent passes through.
    /// </summary>
    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        _flag.Reset();
        return intent;
    }

    /// <summary>#4710 — not asked: no card was revealed for this entry.</summary>
    public ZoneMoveIntent? IfNotAsked(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        Replace(intent, history);

    /// <summary>
    /// Async path — genuinely <c>await</c>s the controller's agent so a human's
    /// reveal choice never blocks a thread-pool thread. Only prompts when the
    /// controller actually holds a matching card (CR 614.10 — "you may reveal a
    /// [subtype] card from your hand"; no prompt when there's nothing to reveal).
    /// Stamps the flag on a "yes" and passes the intent through unchanged.
    /// </summary>
    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(
        ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
    {
        // A reveal counts only for this entry (CR 400.7).
        _flag.Reset();
        var controller = intent.Controller ?? _card.Owner;
        if (controller is null) return intent;

        var decisions = ctx.DecisionsOf(controller);
        if (decisions is null) return intent;

        // Engine pre-filters the hand to the matching cards (CR 614.10 — the
        // reveal is from the controller's hand; exclude this card, which is
        // mid-ETB and not in hand, defensively by reference equality).
        var matching = controller.Zones.Hand.GetCards()
            .Where(c => !ReferenceEquals(c, _card) && _subtypes.Any(x => CurrentTypes.HasSubtype(c, x)))
            .ToList();
        if (matching.Count == 0) return intent;

        try
        {
            var revealed = await decisions.Ask(
                new Majik.Core.Decisions.ChooseOne<Majik.Core.Cards.ICard>(
                    controller,
                    new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.RevealFromHand, _matchLabel) { View = ctx.Game },
                    matching,
                    Optional: true),
                ctx.Ct).ConfigureAwait(false);
            if (revealed is not null)
            {
                _flag.MarkRevealed();
                // CR 701.20 — the card is shown to every player, briefly:
                // the reveal is over once the land has entered, so the
                // card is not left visible in the hand afterwards.
                Majik.Core.Events.EventBusRegistry.Get(controller)?.Publish(
                    new Majik.Core.Events.CardRevealedEvent(revealed, controller, ZoneType.Hand, _matchLabel));
            }
        }
        catch
        {
            // Defensive: any agent fault → treat as "not revealed".
        }

        return intent;
    }
}

/// <summary>
/// "As this land enters, you may reveal a [subtype] card from your hand. If
/// you don't, this land enters tapped." (CR 614.1c, 614.10): the reveal lands
/// (Gilt-Leaf Palace, Port Town, Ancient Amphitheater and the rest). The
/// reveal is the controller's choice, asked of their seat; it is registered
/// before the tapped half, which reads only whether a card was revealed for
/// this entry.
/// </summary>
public static class RevealOrEntersTapped
{
    public static void Register(ReplacementBus bus, ICard land, string matchLabel, params CardSubtype[] subtypes)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(land);
        var flag = new RevealedFromHandFlag();
        bus.Register(new RevealCardFromHandReplacement(land, subtypes, matchLabel, flag));
        bus.Register(new ConditionalEntersTappedReplacement(land, entersUntappedIf: (_, _) => flag.Revealed));
    }
}
