using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 408 — primitive for wish-tutor effects ("Choose a card you own from
/// outside the game, reveal it, and put it into your hand"). The
/// "outside the game" pool is the caster's wishboard surface
/// (<see cref="Player.Wishboard"/> — same pile as
/// <see cref="Player.Sideboard"/>; the deck-builder is responsible for
/// marking which cards are in the sideboard, and every sideboard card
/// is automatically a wishboard candidate).
///
/// On resolution:
/// <list type="number">
///   <item>Enumerate <c>caster.Wishboard</c>.</item>
///   <item>Filter by the predicate supplied at construction time
///         (e.g. "artifact card" for Karn the Great Creator,
///         "sorcery card" for Burning Wish, "any card" for Mastermind's
///         Acquisition mode 2).</item>
///   <item>Prompt the caster's <see cref="IPlayerAgent.ChooseOptionalFromPileAsync"/>
///         (or <see cref="IPlayerAgent.ChooseFromPileAsync"/> when the text has no
///         "you may") with the filtered list and the human-readable
///         <see cref="PileLabel"/>.</item>
///   <item>If the agent picks a card from outside the game, reveal it when
///         <see cref="Reveals"/> says so, then move it from the wishboard zone
///         to the caster's hand and stamp its zone.</item>
/// </list>
/// CR 408 owned-and-eligible — the predicate is responsible for ANY
/// ownership / type checks. The default helper predicates supplied here
/// (<see cref="Predicates.ArtifactCard"/> / <see cref="Predicates.AnyCard"/>
/// etc.) gate on type only; the caster's wishboard already contains only
/// cards the caster owns, so an explicit owner check is redundant in v1.
///
/// Empty filtered candidate list, or an agent that returns
/// <see langword="null"/>, resolves as a no-op (legal under CR 408 / CR
/// 117.x — wish effects that find no legal card simply do nothing). The
/// loyalty / spell-resolve frame still completes.
///
/// Construction is decoupled from <see cref="IEffect"/> so the same
/// primitive can be used:
/// <list type="bullet">
///   <item>From a <see cref="LoyaltyAbility"/> body
///         (Karn, the Great Creator's -2) by calling
///         <see cref="Resolve"/> directly.</item>
///   <item>From a <see cref="SpellDefinition"/>'s
///         <see cref="SpellDefinition.EffectFactory"/> closure
///         (Mastermind's Acquisition mode 2 / Burning Wish /
///         Cunning Wish / Glittering Wish / Living Wish) by
///         wrapping it with <see cref="AsEffect"/>.</item>
/// </list>
/// </summary>
public sealed class WishTutorEffect
{
    /// <summary>Common predicates for filtering wishboard candidates by
    /// card type. Factories may also supply their own bespoke predicates
    /// (e.g. "noncreature card" for Cunning Wish).</summary>
    public static class Predicates
    {
        /// <summary>Any card the caster owns from outside the game — the
        /// Mastermind's Acquisition mode 2 / Burning Wish (when the
        /// reprint sideboard isn't artifact-only) shape.</summary>
        public static bool AnyCard(ICard _) => true;

        /// <summary>Artifact card — Karn, the Great Creator's -2.</summary>
        public static bool ArtifactCard(ICard c) =>
            c.HasType(Majik.Core.Cards.Types.CardType.Artifact);

        /// <summary>Sorcery card — Burning Wish.</summary>
        public static bool SorceryCard(ICard c) =>
            c.HasType(Majik.Core.Cards.Types.CardType.Sorcery);

        /// <summary>Instant card — Cunning Wish (the "instant card from
        /// outside the game" wish variant).</summary>
        public static bool InstantCard(ICard c) =>
            c.HasType(Majik.Core.Cards.Types.CardType.Instant);

        /// <summary>Creature or land card — Living Wish.</summary>
        public static bool CreatureOrLandCard(ICard c) =>
            c.HasType(Majik.Core.Cards.Types.CardType.Creature)
            || c.HasType(Majik.Core.Cards.Types.CardType.Land);

        /// <summary>Multicolored card — Glittering Wish (CR 105.1c —
        /// multicolored = ≥2 distinct colours).</summary>
        public static bool MulticoloredCard(ICard c) =>
            Majik.Core.Cards.CardColors.GetColors(c).Count >= 2;
    }

    /// <summary>Predicate the wishboard is filtered by.</summary>
    public Func<ICard, bool> Predicate { get; }

    /// <summary>Human-readable pile label surfaced to the agent prompt
    /// (e.g. "an artifact card from outside the game"). Defaults to
    /// "a card from outside the game" when not specified.</summary>
    public string PileLabel { get; }

    /// <summary>Bot-intent classification surfaced to the agent prompt.
    /// Defaults to <see cref="BotIntent.Tutor"/> — wishboard fetches
    /// score as tutors for heuristic agents.</summary>
    public BotIntent Intent { get; }

    /// <summary>
    /// CR 406.3, 400.11b — also choose among the face-up cards the caster owns in exile ("...or choose a
    /// face-up artifact card you own in exile", Karn, the Great Creator; Coax from the Blind Eternities).
    /// The eligible cards are one list, outside the game and exile together, filtered by
    /// <see cref="Predicate"/>.
    /// </summary>
    public bool IncludeFaceUpExile { get; }

    /// <summary>CR 701.20, 400.11b — the printed text says to reveal the card taken from outside the
    /// game ("You may reveal a sorcery card you own from outside the game..."), so every player is
    /// shown it. A card chosen from exile is already face up and is not revealed.</summary>
    public bool Reveals { get; }

    /// <summary>The printed text says "you may": the player can take nothing even when there is an
    /// eligible card (CR 608.2d). False for Mastermind's Acquisition ("Put a card you own from
    /// outside the game into your hand").</summary>
    public bool Optional { get; }

    public WishTutorEffect(
        Func<ICard, bool> predicate,
        string? pileLabel = null,
        BotIntent intent = BotIntent.Tutor,
        bool includeFaceUpExile = false,
        bool reveals = false,
        bool optional = true)
    {
        Predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        PileLabel = pileLabel ?? "a card from outside the game";
        Intent = intent;
        IncludeFaceUpExile = includeFaceUpExile;
        Reveals = reveals;
        Optional = optional;
    }

    /// <summary>The eligible cards: the sideboard ("outside the game", CR 400.11b) and, when asked, the
    /// face-up cards <paramref name="caster"/> owns in exile (CR 406.3: in every player's exile zone,
    /// not only their own), each matching <see cref="Predicate"/>.</summary>
    public IReadOnlyList<ICard> Candidates(Player caster)
    {
        var list = caster.Wishboard.GetCards().Where(Predicate).ToList();
        if (!IncludeFaceUpExile) return list;
        var seen = new HashSet<ICard>(list);
        var players = GamePlayersRegistry.AllPlayers.Contains(caster)
            ? GamePlayersRegistry.AllPlayers : new[] { caster }.Concat(GamePlayersRegistry.AllPlayers).ToList();
        foreach (var holder in players)
        {
            foreach (var card in holder.Zones.Exile.GetCards())
            {
                if (card is Card { IsExiledFaceDown: true }) continue;
                if (!ReferenceEquals(card.Owner, caster) || !Predicate(card) || !seen.Add(card)) continue;
                list.Add(card);
            }
        }
        return list;
    }

    /// <summary>
    /// Resolve the wish-tutor against <paramref name="caster"/>'s
    /// wishboard. Returns the picked card (now in <paramref name="caster"/>'s
    /// hand) or <see langword="null"/> when no eligible card existed or
    /// the agent declined.
    /// </summary>
    public ICard? Resolve(Player caster)
    {
        // Legacy sync entry point for direct callers (unit tests). Routes
        // through the async path with the registry-looked-up
        // agent and no live GameContext.
        return ResolveAsync(caster, AgentRegistry.Get(caster), game: null)
            .GetAwaiter().GetResult();
    }

    /// <summary>
    /// PLAN 01 (Slice D) — async resolution. Genuinely PROMPTS the supplied
    /// <paramref name="agent"/> via <see cref="IPlayerAgent.ChooseOptionalFromPileAsync"/>
    /// (bot returns its policy pick; remote agent surfaces a real prompt)
    /// rather than auto-picking <c>candidates[0]</c>. When
    /// <paramref name="agent"/> is <see langword="null"/> (no live resolution
    /// frame) it falls back to the deterministic first candidate.
    /// </summary>
    public async ValueTask<ICard?> ResolveAsync(
        Player caster,
        IPlayerAgent? agent,
        GameContext? game,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caster);

        var candidates = Candidates(caster).ToList();
        if (candidates.Count == 0) return null;

        ICard? pick = candidates[0];
        if (agent != null)
        {
            pick = await (Optional
                    ? agent.ChooseOptionalFromPileAsync(caster, candidates, PileLabel, Intent, ct)
                    : agent.ChooseFromPileAsync(caster, candidates, PileLabel, Intent, ct))
                .ConfigureAwait(false);
        }
        if (pick == null) return null;

        // Defensive — the agent could return a card not in candidates
        // (illegal pick); reject and fall back to the deterministic
        // first-candidate so the effect still resolves cleanly. Same
        // posture Annihilator / Liliana use.
        if (!ReferenceEquals(pick, candidates[0])
            && candidates.All(c => !ReferenceEquals(c, pick)))
        {
            pick = candidates[0];
        }

        // A card chosen from exile is a zone change like any other (CR 400.7, 406.3): through the zone
        // service, so it is replaced and announced.
        if (pick.Zone == ZoneType.Exile)
        {
            // The zone service when a game is live; the owner's zones (the same funnel) otherwise.
            if (ZoneServiceRegistry.Get(caster) is { } zones) zones.MoveCard(pick, ZoneType.Exile, ZoneType.Hand);
            else (pick.Owner ?? caster).Zones.MoveCard(pick, ZoneType.Exile, ZoneType.Hand);
            return pick;
        }

        // CR 701.20 — shown to every player before it moves.
        if (Reveals) caster.Game?.Services.EventBus.Publish(new CardRevealedEvent(pick, caster, ZoneType.Sideboard, "wish"));

        // Move sideboard → hand. Wishboard cards have no engine event
        // bus subscriber chain to honour (CR 408 — outside the game is
        // not a tracked zone for triggers / replacements), so a raw
        // zone move suffices.
        caster.Wishboard.RemoveCard(pick);
        caster.Zones.Hand.AddCard(pick);
        if (pick is Card concrete)
        {
            concrete.SetZone(ZoneType.Hand);
        }
        return pick;
    }

    /// <summary>The final instruction of the Wishes, "Exile [this spell]" (CR 608.2m): the spell card
    /// goes to exile instead of the graveyard as it finishes resolving.</summary>
    public static IEffect ExileThisSpell(ICard? spell) =>
        Effect.WithContext("exile this spell", _ => { if (spell is Card card) card.MarkExileOnResolution(); });

    /// <summary>Wrap this wish-tutor as an <see cref="IEffect"/> bound
    /// to <paramref name="caster"/>. Suitable for placing inside a
    /// <see cref="SpellDefinition.EffectFactory"/> closure. PLAN 01 (Slice D):
    /// built on the async <see cref="Effect"/> ctor so it reads the live
    /// agent / game off the <see cref="ResolutionContext"/> and genuinely
    /// prompts (falling back to the registry only when no live frame).</summary>
    public IEffect AsEffect(Player caster) =>
        new Effect(
            $"wish-tutor: {PileLabel}",
            async ctx =>
            {
                var agent = ctx.AgentFor(caster);
                await ResolveAsync(caster, agent, ctx.Game, ctx.Ct).ConfigureAwait(false);
            });
}
