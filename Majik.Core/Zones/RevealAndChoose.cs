using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;

namespace Majik.Core.Zones;

/// <summary>
/// CR 701.15 — shared entry point for "reveal (or look at) the top N cards of
/// your library, you may put one matching card into [zone], rest into [zone]"
/// effects (Malevolent Rumble, Impulse, Sleight of Hand, See the
/// Unwritten and the rest of the reveal-and-choose family).
///
/// Centralises three things every reveal-and-choose effect previously
/// duplicated (and frequently got wrong):
/// <list type="bullet">
///   <item>Library underflow — "top N" when the library has fewer than
///   N cards reveals what's there (CR 121.2 / CR 701.15a).</item>
///   <item>Agent prompting — prompts the registered agent EVEN when the
///   eligible subset is empty so the player sees the reveal pile and
///   can't be silently no-opped (same UX principle as the empty-tutor
///   modal shipped for <see cref="LibrarySearch"/>).</item>
///   <item>Zone routing — moves the picked + leftover cards through
///   <see cref="ZoneServiceRegistry"/> when registered, so ETB triggers
///   fire on the picked card and graveyard-leaves observers see the
///   discarded cards.</item>
/// </list>
///
/// Replaces the historical
/// <c>top4.FirstOrDefault(c => c.HasType(...))</c> auto-pick scattered
/// across every "may put one of them into …" factory / template.
/// </summary>
public static class RevealAndChoose
{
    /// <summary>
    /// PLAN 01 (Slice D) — async reveal-and-choose. Reads the resolving
    /// player's agent + live game off <paramref name="ctx"/> and genuinely
    /// <c>await</c>s <see cref="IPlayerAgent.ChooseFromRevealedAsync"/> so
    /// every reveal-and-choose effect routing through this primitive prompts
    /// for real instead of auto-picking the first eligible card. Falls back
    /// to <see cref="AgentRegistry"/> (then the deterministic first eligible)
    /// only when no agent is available.
    /// </summary>
    /// <param name="reveals">The card says "reveal": every player is shown the
    /// cards, before the choice (CR 701.20a). False for "look at" and mill
    /// wordings. Every caller states which its text says.</param>
    public static async ValueTask<ICard?> RevealTopAndChooseAsync(
        ResolutionContext ctx,
        Player caster,
        int count,
        Func<ICard, bool> eligiblePredicate,
        bool optional,
        string label,
        ZoneType pickedDestination,
        ZoneType restDestination,
        string sourceTag,
        bool reveals,
        IReadOnlyCollection<Player>? pickedFaceDownLookers = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(eligiblePredicate);
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(sourceTag);
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));

        // Snapshot the reveal pile (library may be shorter than `count`).
        var revealed = caster.Zones.Library.GetCards().Take(count).ToList();
        if (revealed.Count == 0)
        {
            // Nothing to reveal — empty library yields no prompt and no
            // card moves. Caller (the spell effect) is responsible for
            // any unconditional side-effects (e.g. Malevolent Rumble's
            // token creation) that don't gate on library size.
            return null;
        }

        if (reveals && caster.Game?.Services.EventBus is { } bus)
        {
            foreach (var card in revealed)
                bus.Publish(new CardRevealedEvent(card, caster, ZoneType.Library, sourceTag));
        }

        var eligible = revealed.Where(eligiblePredicate).ToList();

        // Prompt the agent (when one is registered) — EVEN with empty
        // eligible so the player sees the reveal pile and acknowledges
        // the failed pick. Falls back to the deterministic first-
        // eligible when no agent is registered (matches the historical
        // FirstOrDefault auto-pick the helper replaces).
        ICard? picked;
        var agent = ctx.AgentFor(caster);
        if (agent != null)
        {
            // PLAN 01 (Slice D) — genuinely prompt off the live context.
            picked = await agent.ChooseFromRevealedAsync(
                ctx: ctx.Game,
                revealed: revealed,
                eligible: eligible,
                optional: optional,
                label: label,
                ct: ctx.Ct).ConfigureAwait(false);

            // Defensive: if the agent returns a card that isn't in the
            // eligible set, fall back to declining. (RemoteAgent already
            // coerces out-of-set picks to null + warns; this guard
            // protects against custom IPlayerAgent implementations.)
            if (picked != null && !eligible.Contains(picked))
            {
                picked = null;
            }
        }
        else
        {
            // No agent registered (shape / dispatcher test path) — auto-
            // pick the first eligible when present, decline otherwise.
            picked = eligible.Count > 0 ? eligible[0] : null;
        }

        // Move the picked card to its destination + every other revealed
        // card to the rest destination. Use ZoneServiceRegistry when
        // available so ETB triggers / CardMovedEvent fire; fall back to
        // raw zone mutation for shape tests.
        var zones = ZoneServiceRegistry.Get(caster);
        foreach (var card in revealed)
        {
            var dest = ReferenceEquals(card, picked) ? pickedDestination : restDestination;
            // CR 406.3 — the picked card exiled face down ("Exile one face down").
            var faceDown = pickedFaceDownLookers != null && dest == ZoneType.Exile && ReferenceEquals(card, picked);
            if (zones != null && faceDown)
            {
                zones.ExileFaceDown(card, ZoneType.Library, pickedFaceDownLookers!, caster);
            }
            else if (zones != null)
            {
                // #4710 — the awaited move: a choice made as it enters (CR 614.1c "you
                // may pay life / reveal a card, or it enters tapped", CR 614.12 "as this
                // enters, choose") is asked.
                await zones.MoveCardAsync(card, ZoneType.Library, dest, ctx, caster).ConfigureAwait(false);
            }
            else
            {
                caster.Zones.Library.RemoveCard(card);
                var destZone = dest switch
                {
                    ZoneType.Hand => caster.Zones.Hand,
                    ZoneType.Battlefield => caster.Zones.Battlefield,
                    ZoneType.Graveyard => caster.Zones.Graveyard,
                    ZoneType.Library => caster.Zones.Library,
                    ZoneType.Exile => caster.Zones.Exile,
                    _ => throw new InvalidOperationException(
                        $"RevealTopAndChoose: unsupported destination zone {dest}."),
                };
                destZone.AddCard(card);
                card.SetZone(dest);
                if (faceDown) (card as Card)?.MarkExiledFaceDown(pickedFaceDownLookers!);
            }
        }

        return picked;
    }

    /// <summary>
    /// #3795 — CR 701.20, 608.2d: "<i>player</i> reveals their hand [or: look
    /// at <i>player</i>'s hand]. You [may] choose a <i>[filter]</i> card from
    /// it." The one asking site for every "choose a card from a revealed (or
    /// looked-at) hand" effect: the chooser's seat (<see cref="ResolutionContext.AgentFor"/>,
    /// never an agent captured when the card was built) is shown the whole
    /// hand with the cards it may choose (<see cref="IPlayerAgent.ChooseFromRevealedAsync"/>,
    /// a reveal prompt), and picks one; when <paramref name="optional"/> it may
    /// choose none. A pick outside the eligible cards is refused: it is
    /// treated as a decline when optional, else the first eligible card is
    /// taken. No eligible card: nothing is asked and null is returned. No seat
    /// (a shape-only build): the first eligible card.
    /// The caller reveals the hand (<c>RevealHelper.RevealHand</c>) for as long
    /// as the choice is made, and does what the card says with the pick.
    /// </summary>
    public static async ValueTask<ICard?> ChooseFromHandAsync(
        ResolutionContext ctx,
        Player chooser,
        Player handOwner,
        Func<ICard, bool> eligiblePredicate,
        bool optional,
        string label)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(chooser);
        ArgumentNullException.ThrowIfNull(handOwner);
        ArgumentNullException.ThrowIfNull(eligiblePredicate);
        var hand = handOwner.Zones.Hand.GetCards().ToList();
        return await ChooseAmongRevealedAsync(ctx, chooser, hand, hand.Where(eligiblePredicate).ToList(), optional, label)
            .ConfigureAwait(false);
    }

    /// <summary>As <see cref="ChooseFromHandAsync"/>, for an effect that names
    /// the eligible cards itself (<paramref name="eligible"/> among
    /// <paramref name="revealed"/>).</summary>
    public static async ValueTask<ICard?> ChooseAmongRevealedAsync(
        ResolutionContext ctx,
        Player? chooser,
        IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible,
        bool optional,
        string label)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (eligible.Count == 0) return null;
        // A context with no controller (a legacy direct call) asks its own agent.
        if ((chooser is null ? ctx.Agent : ctx.AgentFor(chooser)) is not { } agent) return eligible[0];
        var pick = await agent.ChooseFromRevealedAsync(ctx.Game, revealed, eligible, optional, label, ctx.Ct)
            .ConfigureAwait(false);
        if (pick != null && eligible.Contains(pick)) return pick;
        return optional ? null : eligible[0];
    }
}