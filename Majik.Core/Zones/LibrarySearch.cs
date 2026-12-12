using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Zones;

/// <summary>
/// CR 701.19a / CR 701.20a — shared entry point for "search your library
/// for X, then shuffle" effects. Encapsulates the canonical sequence so
/// every tutor in the codebase makes the same decisions about empty
/// candidate lists, agent prompting, and post-search shuffles.
///
/// The lesson from the silent-no-op bug (Green Sun's Zenith into a deck
/// containing zero green creatures): a player who is instructed to
/// search their library has STILL performed the search even if no
/// matching cards exist. Per CR 701.19a the player isn't required to
/// find anything, but the action still happened — UX-wise the human
/// agent must see the prompt (with the full library shown but no card
/// highlighted as eligible) and acknowledge it. And per CR 701.20a the
/// library is shuffled afterward regardless of whether a card was
/// actually moved.
///
/// Centralising this here means every tutor / search closure shares the
/// same empty-candidates + agent + shuffle semantics rather than each
/// effect re-deciding when to short-circuit.
/// </summary>
public static class LibrarySearch
{
    /// <summary>
    /// PLAN 01 (Slice D) — async prompt-only. Reads the resolving player's
    /// agent + live game off <paramref name="ctx"/> and genuinely
    /// <c>await</c>s <see cref="IPlayerAgent.ChooseLibraryPickAsync"/> so
    /// every tutor routing through this primitive prompts for real instead
    /// of auto-picking <c>candidates[0]</c>. Falls back to
    /// <see cref="AgentRegistry"/> (and finally the deterministic first
    /// candidate) only when no agent is available on the context / registry.
    /// Does NOT shuffle — the caller owns the post-search shuffle.
    /// </summary>
    public static async ValueTask<ICard?> PromptOnlyAsync(
        ResolutionContext ctx,
        Player searcher,
        IReadOnlyList<ICard> candidates,
        string kindLabel,
        string? revealReason = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(searcher);
        ArgumentNullException.ThrowIfNull(candidates);

        ICard? pick;
        var decisions = ctx.DecisionsOf(searcher);
        if (decisions != null)
        {
            // Prompt the agent even when candidates is empty — remote-agent
            // UIs render the full library with all cards muted and a single
            // Acknowledge button so the player SEES the failed search.
            // CR 701.18a — declining (returning null) is always legal.
            pick = await Majik.Core.Decisions.EffectQuestions.SearchLibraryAsync(decisions, searcher, ctx.Game, candidates, kindLabel, ctx.Ct)
                .ConfigureAwait(false);
        }
        else
        {
            // No agent available (shape / dispatcher test path) — deterministic
            // first-candidate behaviour matches the historical short-circuit.
            pick = candidates.Count > 0 ? candidates[0] : null;
        }

        // CR 701.18 — most tutors print "search …, reveal it, put it into your
        // hand". When the caller supplied a reveal reason AND a card was
        // actually found, make it public: publish one CardRevealedEvent tagged
        // ZoneType.Library so "whenever you reveal a card" payoffs + the
        // portal's reveal-flash UI observe the tutor reveal. The reveal fires
        // while the card is still in the library (before the caller moves it),
        // mirroring the printed sequence. Best-effort: no-op when no reason is
        // given (tutors that don't reveal — Wood Elves), nothing was found, or
        // no bus is registered. Same EventBusRegistry seam LibraryShuffle uses.
        PublishRevealIfRequested(searcher, pick, revealReason);
        return pick;
    }

    /// <summary>
    /// CR 701.18 — publish a single <see cref="CardRevealedEvent"/> for a
    /// tutored-and-revealed card. No-op when <paramref name="revealReason"/> is
    /// null (the tutor doesn't reveal), <paramref name="found"/> is null
    /// (nothing was found — finding nothing is legal under CR 701.18a), or no
    /// <see cref="IEventBus"/> is registered for <paramref name="searcher"/>.
    /// The card is still in the library at this point, so the event is tagged
    /// <see cref="ZoneType.Library"/>.
    ///
    /// <para>Public so hand-rolled tutor closures that don't route their pick
    /// through <see cref="PromptOnlyAsync"/> (Fierce Empath, Civic Wayfinder,
    /// Recruiter of the Guard, Worldly Tutor's top-of-library closure, …) can
    /// surface the printed "reveal it" step with the same shape + the same
    /// <see cref="EventBusRegistry"/> seam.</para>
    /// </summary>
    public static void PublishRevealIfRequested(Player searcher, ICard? found, string? revealReason)
    {
        ArgumentNullException.ThrowIfNull(searcher);
        if (revealReason is null || found is null) return;
        // A tutor's caller makes the move after this method returns. Keep its found
        // object public until that move or the end of the resolving stack entry.
        HiddenZoneReveals.DuringInstruction(found, ZoneType.Library, searcher);
        var bus = EventBusRegistry.Get(searcher);
        bus?.Publish(new CardRevealedEvent(found, searcher, ZoneType.Library, revealReason));
    }

    /// <summary>
    /// PLAN 01 (Slice D) — async <see cref="PromptOnlyAsync"/> followed by
    /// the CR 701.20a shuffle. Use from tutor effect closures built on the
    /// async <see cref="Effect"/> ctor so the search genuinely prompts.
    /// </summary>
    public static async ValueTask<ICard?> PromptAndShuffleAsync(
        ResolutionContext ctx,
        Player searcher,
        IReadOnlyList<ICard> candidates,
        string kindLabel,
        string shuffleReason,
        string? revealReason = null)
    {
        var pick = await PromptOnlyAsync(ctx, searcher, candidates, kindLabel, revealReason)
            .ConfigureAwait(false);
        // CR 701.20a — shuffle whether or not a card was found.
        LibraryShuffle.ShuffleLibrary(searcher, shuffleReason);
        return pick;
    }
}
