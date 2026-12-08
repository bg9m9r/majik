using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// Single async sink for every player decision. Bots, scripted tests, and
/// remote (web) players all implement this. The engine never deals with
/// "is this a human?" — it just awaits.
///
/// <para>No member has a default implementation (#4610): an agent that does
/// not answer a prompt does not compile, so no prompt is answered for a
/// player without their agent's code saying how. The answers the interface
/// used to give by itself are <see cref="BaselineAnswers"/>, which an agent
/// calls by name where that is its answer. Whether an answer is allowed is
/// judged in one place, the game's decisions channel
/// (<see cref="Majik.Core.Decisions.DecisionChannel"/>), not by the agent and
/// not by the code that asked.</para>
/// </summary>
public interface IPlayerAgent
{
    /// <summary>
    /// Player has priority. Pass, cast, activate, or play a land.
    /// </summary>
    Task<PriorityAction> ChoosePriorityActionAsync(
        GameContext ctx, CancellationToken ct = default);

    /// <summary>
    /// London mulligan (Rule 103.5) — keep or shuffle and redraw.
    /// <paramref name="mulligansTaken"/> counts the mulligans that cost a
    /// card, which is how many cards a kept hand loses: a free mulligan
    /// (CR 103.5c, the first one in a multiplayer game) is not counted.
    /// </summary>
    Task<MulliganDecision> ChooseMulliganAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default);

    /// <summary>
    /// CR 103.4d — after keeping a mulliganed hand, choose which N cards
    /// to place on the bottom of the library (N = mulligans taken, less
    /// the free ones of CR 103.5c).
    /// Implementations must return exactly N cards from the hand.
    /// </summary>
    Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default);

    /// <summary>
    /// CR 115 — whether this agent wants the engine to SYNTHESIZE a complete
    /// legal candidate pool (via <c>TargetCandidateService</c>) for a targets
    /// request that ships no machine-readable pool. Human / remote agents need
    /// it (the portal can only render an explicit candidate list). Bots opt OUT
    /// (false) — their <c>TargetPolicy</c> already does label-driven
    /// synthesis off an EMPTY pool (burn → face, removal → biggest creature),
    /// and pre-filling the pool would silently change those picks (a sampled
    /// in-sim burn would target a creature instead of the face). Keeping bots on
    /// the empty-pool path preserves their behaviour exactly.
    /// </summary>
    bool WantsSynthesizedTargetCandidates { get; }

    /// <summary>
    /// What answers for this seat: a program of the engine's, or a person or
    /// anything else outside it. It decides what an answer its decision does
    /// not allow is (<see cref="Majik.Core.Decisions.DecisionPolicy"/>): a
    /// bot's is a defect, a remote seat's a protocol error.
    /// </summary>
    Majik.Core.Decisions.SeatKind Kind { get; }

    /// <summary>
    /// CR 732.1 — the engine reversed this agent's cast itself (it turned out
    /// illegal after the card moved to the stack: no choosable mode, too few
    /// legal targets, an unpayable cost). <paramref name="reason"/> says why.
    /// An agent with a human behind it shows it; others ignore it.
    /// </summary>
    void NotifyActionReversed(string reason);

    /// <summary>
    /// CR 732.1 — when the engine reverses this agent's cast, ask the same
    /// player again (priority unchanged) instead of forcing a pass. True for a
    /// seat with a person behind it, who reads the reason and chooses again;
    /// false for bots, so one that re-proposes the same illegal
    /// cast cannot spin the priority round.
    /// </summary>
    bool RepromptsAfterReversal { get; }

    /// <summary>
    /// Pick targets satisfying the request (cardinality + legality).
    /// </summary>
    Task<IReadOnlyList<object>> ChooseTargetsAsync(
        GameContext ctx, TargetRequest request, CancellationToken ct = default);

    /// <summary>
    /// PLAN 01 (Slice C) — the single declarative non-targeting choice sink.
    /// Every bespoke <c>ChooseXxxAsync</c> prompt (Yes/No, pick-one-from-hand,
    /// library search, reveal-and-choose, gift recipient, …) is expressible as
    /// a <see cref="ChoiceRequest"/> handed to this method
    /// (<see cref="BaselineAnswers"/> asks the older prompts that way).
    ///
    /// <para>
    /// Returns the chosen candidates (a subset of
    /// <see cref="ChoiceRequest.Candidates"/>). For <see cref="ChoiceKind.YesNo"/>
    /// a single-element non-empty list means "yes" and an empty list means "no".
    /// For <see cref="ChoiceKind.PickOne"/> an empty list means "decline" (only
    /// legal when <see cref="ChoiceRequest.Optional"/>).
    /// </para>
    ///
    /// </summary>
    Task<IReadOnlyList<object>> ChooseAsync(
        GameContext ctx, ChoiceRequest req, CancellationToken ct = default);

    /// <summary>
    /// CR 601.2c / CR 109.1 — choose ONE player from a candidate pool. The
    /// "choose a player" / "choose an opponent" surface for effects that name a
    /// player without targeting them: "Clash with an opponent" (Recross the
    /// Paths, CR 701.32), "target opponent"-style picks, and the wider
    /// choose-a-player family. The calling effect pre-filters
    /// <paramref name="candidates"/> to the legal set (typically the resolving
    /// player's opponents, read off the live
    /// <see cref="Majik.Core.CardData.ContextOpponents"/> enumeration,
    /// CR 102.1 / 800.4a). The agent picks exactly one.
    /// <para>
    /// In the two-player matches the engine ships there is only one opponent, so
    /// every agent — including the deterministic default — returns it. The
    /// surface exists so a future multiplayer match (or a smart bot / remote
    /// agent in a 3+ player game) can pick a SPECIFIC opponent instead of the
    /// historical first-opponent shortcut. Routes through the single declarative
    /// <see cref="ChooseAsync"/> sink as a <see cref="ChoiceKind.PickOne"/>, so
    /// scripted / heuristic / remote agents that override <see cref="ChooseAsync"/>
    /// drive the pick with no per-card wiring.
    /// </para>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> on the v1
    /// sync-over-async closure path (same wart as
    /// <see cref="ChooseScryDecisionAsync"/>); the default
    /// <see cref="ChooseAsync"/> never dereferences it.
    /// </para>
    /// </summary>
    Task<Player?> ChoosePlayerAsync(
        GameContext? ctx,
        IReadOnlyList<Player> candidates,
        string label,
        BotIntent intent = BotIntent.None,
        CancellationToken ct = default);

    /// <summary>
    /// Choose the value of X for a variable cost.
    /// </summary>
    Task<int> ChooseXAsync(
        GameContext ctx, ICard source, CancellationToken ct = default);

    /// <summary>
    /// CR 601.2d / CR 119.4 — divide a fixed amount of damage among the
    /// already-chosen targets of a "~ deals N damage divided as you choose
    /// among …" spell or ability. The division is announced at cast/activation
    /// time (CR 601.2d), recorded alongside the chosen targets, and read by the
    /// deal-damage effect at resolution.
    /// <para>
    /// <paramref name="targets"/> is the ordered list of chosen target tokens
    /// (each non-empty). The result is a per-target amount list, index-aligned
    /// with <paramref name="targets"/>, that MUST:
    /// <list type="bullet">
    /// <item>contain exactly <c>targets.Count</c> entries,</item>
    /// <item>assign each chosen target AT LEAST 1 (CR 119.4 — you must divide
    /// the damage so each target gets at least 1; you can't choose a target and
    /// assign it 0), and</item>
    /// <item>sum to exactly <paramref name="totalDamage"/> (CR 119.4).</item>
    /// </list>
    /// </para>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect /
    /// dispatch closures that don't have a <see cref="GameContext"/> handy
    /// (same sync-over-async wart as <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(
        GameContext? ctx,
        ICard source,
        int totalDamage,
        IReadOnlyList<object> targets,
        CancellationToken ct = default);

    /// <summary>
    /// CR 510.1c-d, 702.19b — how a creature this player controls divides its
    /// combat damage: blocked by two or more creatures, blocking two or more,
    /// or trampling with damage past lethal. Asked only when more than one
    /// division is legal. Returns one amount per
    /// <see cref="Majik.Core.Combat.CombatDamageChoice.Recipients"/> entry, in
    /// order. The bot's policy
    /// (<see cref="Majik.Core.Combat.CombatDamageAssignment.DefaultDivision"/>):
    /// lethal to each blocker in declaration order, the excess to what a
    /// trampler attacks, otherwise to the last blocker.
    /// </summary>
    Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(
        GameContext? ctx,
        Majik.Core.Combat.CombatDamageChoice choice,
        CancellationToken ct = default);

    /// <summary>
    /// CR 614.12 / CR 601.2c — "as this enters / as you cast this, choose a
    /// color" (Sunken Citadel, Temple of the Dragon Queen, Coldsteel Heart,
    /// Utopia Sprawl, …). Picks one of the five mana colours — colourless is
    /// not a colour (CR 105.1 / 105.2c). Mirrors the bespoke
    /// <c>ChooseColorAsync</c> Sungold Sentinel's Coven grant already routes
    /// through <see cref="ChooseAsync"/> as a <see cref="ChoiceKind.PickOne"/>;
    /// promoted onto the interface so the binder-chain ETB choose-color
    /// replacement can prompt without a bespoke per-card closure.
    /// </summary>
    Task<ManaColor> ChooseColorAsync(
        GameContext? ctx,
        string sourceLabel,
        ManaColor fallback = ManaColor.White,
        CancellationToken ct = default);

    /// <summary>
    /// CR 614.10 / CR 701.16 — "as this enters, you may reveal a [match] card
    /// from your hand" decision (Temple of the Dragon Queen — "you may reveal a
    /// Dragon card from your hand", and the wider conditional-tapped reveal
    /// family). The engine has already filtered the chooser's hand down to the
    /// <paramref name="matching"/> cards that satisfy the reveal predicate (the
    /// named subtype / type), so the prompt is only raised when at least one
    /// legal card exists. Returns the revealed card (which the caller may show
    /// publicly per CR 701.16a and feed into the gating condition), or
    /// <see langword="null"/> to decline — revealing is a "may" (CR 614.10).
    /// <para>
    /// <paramref name="matchLabel"/> is human-readable ("a Dragon card") for
    /// remote-agent prompt UIs. Mirrors the up-front choose-a-color ETB prompt
    /// (<see cref="ChooseColorAsync"/>) — both are binder-reachable "as this
    /// enters" agent surfaces.
    /// </para>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect closures
    /// (same sync-over-async wart as <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    Task<ICard?> ChooseRevealCardFromHandAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> matching,
        string matchLabel,
        CancellationToken ct = default);

    /// <summary>
    /// CR 614.12 / CR 201.4 — "as this enters / as you cast this, choose a
    /// card name" (Meddling Mage, Pithing Needle, Sorcerous Spyglass, Sanctum
    /// Prelate, The Stone Brain, Cavern of Souls, Phyrexian Revoker, …). The
    /// chooser names ANY card (CR 201.4 — a player names a card by stating a
    /// name printed on a Magic card; the name needn't correspond to a card any
    /// player owns or that is in any zone), so unlike a target / library pick
    /// there is no engine-enumerable legal pool — the choice is a free-form
    /// string.
    /// <para>
    /// <paramref name="suggested"/> is an OPTIONAL hint pool the engine surveys
    /// at prompt time (typically the names of cards the chooser can currently
    /// see on opponents' sides — battlefield, stack, revealed hands — i.e. the
    /// "known threats" a sensible name would shut off). It is NOT a legality
    /// restriction (the chooser may still name something not in the list); it
    /// exists so the bot default and a remote UI have a ranked starting set.
    /// May be empty.
    /// </para>
    /// <para>
    /// <paramref name="constraintLabel"/> is human-readable ("a nonland card
    /// name", "a card name") for prompt UIs and documents any printed
    /// restriction the calling card imposes (Meddling Mage's "nonland",
    /// Sanctum Prelate's mana-value rider is handled separately). Enforcement
    /// of the restriction is the calling effect's concern — this surface
    /// returns whatever name the agent chose.
    /// </para>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect /
    /// replacement closures that don't have a <see cref="GameContext"/> handy
    /// (same sync-over-async wart as <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    /// <summary>
    /// #3983 — CR 201.3: choose a card name. The engine calls this overload
    /// (<see cref="Majik.Core.CardData.CardNameChoice.AskAsync"/>). A seat that
    /// seats a person overrides it to let them name any card
    /// (<see cref="CardNameRequest.NonlandOnly"/> excludes land names);
    /// <see cref="CardNameRequest.Suggested"/> is the names this player has seen,
    /// what a bot names.
    /// </summary>
    Task<string> ChooseCardNameAsync(
        GameContext? ctx,
        CardNameRequest request,
        CancellationToken ct = default);

    Task<string> ChooseCardNameAsync(
        GameContext? ctx,
        IReadOnlyList<string> suggested,
        string constraintLabel,
        string fallback = "",
        CancellationToken ct = default);

    /// <summary>
    /// #4425 / #4618 — CR 616.1: two or more replacement effects apply to the
    /// same event affecting this player or an object they control (damage,
    /// counters being put, a zone change, life gained, tokens created, ...), and
    /// the order changes what happens.
    /// <paramref name="orders"/> describes each distinct order and its outcome,
    /// best for this player first; the answer is its index. A bot takes the
    /// first order, the result best for it; an agent that asks a person
    /// (<c>RemoteAgent</c>) asks them.
    /// </summary>
    Task<int> ChooseReplacementOrderAsync(
        GameContext ctx,
        IReadOnlyList<string> orders,
        CancellationToken ct = default);

    /// <summary>
    /// Pick a mode index for a modal spell or ability.
    /// <paramref name="modeIntents"/> is parallel to <paramref name="modes"/>
    /// when populated, carrying each mode's
    /// <see cref="Majik.Core.Cards.BotIntent"/> from the bound
    /// <c>SpellDefinition</c>. Empty / mismatched length means the binder
    /// did not classify per-mode intent; intent-aware agents fall back to
    /// legacy label scoring in that case.
    /// </summary>
    Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default);

    /// <summary>
    /// CR 700.2 — the same prompt, with why each mode can't be chosen
    /// (<paramref name="unavailableReasons"/>, parallel to
    /// <paramref name="modes"/>; null entry = choosable). Agents that render the
    /// prompt (RemoteAgent) show and enforce it; every other agent answers it as
    /// <see cref="ChooseModeAsync"/>.
    /// </summary>
    Task<int> ChooseModeAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default);

    /// <summary>The multi-mode twin of <see cref="ChooseModeAmongAsync"/>.</summary>
    Task<IReadOnlyList<int>> ChooseModesAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default);

    /// <summary>
    /// CR 700.2d / CR 702.121 — pick the set of modes for a "choose one or
    /// more" (or "choose two", "choose two or three") modal spell. Returns
    /// the chosen mode indices, in the order the caster wants them announced
    /// (resolution always reorders to printed order per CR 608.2c — the
    /// EffectFactory enforces that — so order here only affects which extra
    /// modes pay escalate). The result must:
    /// <list type="bullet">
    /// <item>contain between <paramref name="minModes"/> and
    /// <paramref name="maxModes"/> entries (CR 700.2e),</item>
    /// <item>contain no duplicate indices (CR 700.2d — each mode at most
    /// once, absent a "you may choose the same mode more than once" rider),</item>
    /// <item>contain only indices in <c>[0, modes.Count)</c>.</item>
    /// </list>
    /// <paramref name="modeIntents"/> is parallel to <paramref name="modes"/>
    /// when populated (same contract as <see cref="ChooseModeAsync"/>).
    /// </summary>
    Task<IReadOnlyList<int>> ChooseModesAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default);

    /// <summary>
    /// Sub-order the player's own triggers when multiple fired at once
    /// (Rule 603.3b — APNAP, then controller chooses within their group).
    /// </summary>
    Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(
        GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default);

    /// <summary>
    /// Pick which mana sources to tap to pay a cost.
    /// </summary>
    Task<ManaPayment> ChooseManaSourcesAsync(
        GameContext ctx, ManaCost cost, CancellationToken ct = default);

    /// <summary>
    /// CR 601.2g-h — the same prompt, naming what the mana pays for (display
    /// only: the answer and its handling are unchanged). Agents that render
    /// the prompt (RemoteAgent) override it; every other agent answers it as
    /// <see cref="ChooseManaSourcesAsync(GameContext, ManaCost, CancellationToken)"/>.
    /// </summary>
    Task<ManaPayment> ChooseManaSourcesForAsync(
        GameContext ctx, ManaCost cost, ManaPaymentSubject subject, CancellationToken ct = default);

    /// <summary>
    /// Declare attackers (Rule 508). Empty plan = attack with nothing. The
    /// eligible list is typed <see cref="Permanent"/> so an animated NON-creature
    /// combatant (a manland — deferral
    /// <c>animated-noncreature-as-combatant</c>, 4B) is offered as an attacker;
    /// a real <see cref="Creature"/> is a <see cref="Permanent"/>, so agents
    /// that pattern-match <c>is Creature</c> are unaffected.
    /// </summary>
    Task<CombatPlan> DeclareAttackersAsync(
        GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default);

    /// <summary>
    /// Declare blockers (Rule 509). Each blocker assigned to one attacker. Both
    /// lists are typed <see cref="Permanent"/> so an animated manland can be
    /// offered as a blocker and an animated land can be among the attackers
    /// (deferral <c>animated-noncreature-as-combatant</c>, 4B).
    /// </summary>
    Task<BlockPlan> DeclareBlockersAsync(
        GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default);

    /// <summary>
    /// CR 701.20 — Scry N: decide which of the peeked cards go to the bottom
    /// of the library (<see cref="ScryAction.ScryDecision.ToBottom"/>) and
    /// which return to the top in player-chosen order
    /// (<see cref="ScryAction.ScryDecision.TopOrder"/>).
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect closures
    /// that don't have a GameContext available (sync-over-async wart; TODO: pass
    /// ctx once effects become async).
    /// </para>
    /// </summary>
    Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> peeked,
        CancellationToken ct = default);

    /// <summary>
    /// CR 701.42 — Surveil N: decide which of the peeked cards go to the
    /// graveyard (<see cref="SurveilAction.SurveilDecision.ToGraveyard"/>) and
    /// which return to the top in player-chosen order
    /// (<see cref="SurveilAction.SurveilDecision.TopOrder"/>).
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect closures
    /// (same sync-over-async constraint as <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> peeked,
        CancellationToken ct = default);

    /// <summary>
    /// CR 701.40c — explore put-back decision. After a non-land card is
    /// revealed off the top of the library and a +1/+1 counter is placed on
    /// the exploring permanent, its controller chooses to leave the revealed
    /// <paramref name="revealedCard"/> on top of their library or put it into
    /// their graveyard. Returns <see langword="true"/> to keep the card on top
    /// of the library, <see langword="false"/> to put it into the graveyard.
    /// <para>
    /// Only invoked when a NON-land card was revealed and the library was
    /// non-empty (CR 701.40b — a revealed land goes straight to hand and the
    /// controller makes no choice; CR 701.40d — an empty library reveals
    /// nothing and there is no card to keep or bin).
    /// </para>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect
    /// closures (same sync-over-async wart as
    /// <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    Task<bool> ChooseExploreKeepOnTopAsync(
        GameContext? ctx,
        ICard exploringCreature,
        ICard revealedCard,
        CancellationToken ct = default);

    /// <summary>
    /// CR 701.32c — clash top-or-bottom decision. During a clash (CR 701.32),
    /// each participating player reveals the top card of their library, then
    /// chooses to leave that card on top of their library or put it on the
    /// bottom. Returns <see langword="true"/> to keep the card on top,
    /// <see langword="false"/> to put it on the bottom.
    /// <para>
    /// Only invoked when the player's library is non-empty (CR 701.32a — an
    /// empty library reveals no card and the player makes no choice). The two
    /// clashing players choose independently and the choices are made before
    /// any card moves (CR 701.32b — "they're made simultaneously"); the engine
    /// resolves both reveals, then prompts each chooser, then applies the
    /// moves.
    /// </para>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect
    /// closures (same sync-over-async wart as
    /// <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    Task<bool> ChooseClashTopOrBottomAsync(
        GameContext? ctx,
        ICard revealedCard,
        CancellationToken ct = default);

    /// <summary>
    /// CR 701.19a — library search. The engine pre-filters
    /// <paramref name="candidates"/> down to the cards that satisfy the
    /// search predicate (kind, color, mana value, etc.); the agent picks
    /// zero or one. Returning <see langword="null"/> models "find nothing"
    /// (legal under CR 701.19a — searches are an action a player may
    /// decline to resolve to a chosen card).
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect
    /// closures (same sync-over-async wart as <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// <paramref name="kindLabel"/> is human-readable ("creature",
    /// "instant or sorcery card", "basic land card") for prompt UIs.
    /// </summary>
    Task<ICard?> ChooseLibraryPickAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> candidates,
        string kindLabel,
        CancellationToken ct = default);

    /// <summary>
    /// Generic Yes/No prompt for optional "may" clauses (CR 117.x / 605.1).
    /// Returns <see langword="true"/> to take the action, <see langword="false"/>
    /// to decline.
    /// <para>
    /// <paramref name="question"/> is a human-readable label surfaced verbatim
    /// by remote-agent UIs ("Promise the gift?", "Pay {2} to keep your
    /// graveyard?"). Deterministic / scripted agents ignore it.
    /// </para>
    /// <para>
    /// <paramref name="intent"/> is the heuristic classification the prompt
    /// represents (CardAdvantage / LoseLife / DiscardCost / CostToDecline /
    /// CheatIntoPlay etc.) — see <see cref="BotIntent"/>. Smart bots key
    /// their default posture off this; remote agents ignore it.
    /// </para>
    /// </summary>
    /// <summary>
    /// Wire-shaped Yes/No prompt for optional "may" clauses (CR 117.x /
    /// 605.1) that need a source-card label on the prompt envelope (so
    /// remote UIs can render "Overgrown Tomb: pay 2 life?"). Default
    /// implementation routes to the legacy
    /// <see cref="ChooseYesNoAsync(string,BotIntent,CancellationToken)"/>
    /// with a conservative <see cref="BotIntent.LoseLife"/> | <see cref="BotIntent.CostToDecline"/>
    /// classifier (matches the shock-land prompt — every current caller is
    /// the production binder-chain shock-land replacement).
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect
    /// closures (same sync-over-async wart as
    /// <see cref="ChooseScryDecisionAsync"/>). <paramref name="sourceCardName"/>
    /// is optional but, when present, lets remote-agent UIs name the prompt
    /// after the triggering permanent / spell.
    /// </para>
    /// </summary>
    Task<bool> ChooseYesNoAsync(
        GameContext? ctx,
        string question,
        string? sourceCardName,
        CancellationToken ct = default);

    Task<bool> ChooseYesNoAsync(
        string question,
        BotIntent intent,
        CancellationToken ct = default);

    /// <summary>
    /// CR 117.x / 605.1 / 603.5 — a player's own optional ("you may") choice,
    /// with everything any seat needs to answer it: a person sees
    /// <paramref name="question"/> named after <paramref name="sourceCardName"/>
    /// and answers it; a bot answers by <paramref name="intent"/>. This is the
    /// method engine code calls for a "you may" (#4134); the intent-only
    /// <see cref="ChooseYesNoAsync(string,BotIntent,CancellationToken)"/> is
    /// only a bot's answer and is never called outside the agents
    /// (<c>OptionalChoiceReachesThePersonGuardTests</c>).
    /// </summary>
    Task<bool> ChooseOptionalAsync(
        string question,
        BotIntent intent,
        string? sourceCardName,
        CancellationToken ct = default);

    /// <summary>
    /// CR 118.3, 605.3a — "will you pay this cost?", asked while a spell or
    /// ability resolves (Mana Leak's target's controller, a Pact's caster at
    /// their upkeep, echo). Asked only when the payer can pay; on "yes" the
    /// engine then asks for mana sources through
    /// <see cref="ChooseManaSourcesForAsync"/> (Cancel there means "not paid").
    /// </summary>
    Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default);

    /// <summary>
    /// Pick exactly one card from a candidate set in
    /// <paramref name="chooser"/>'s hand, or return <see langword="null"/>
    /// to decline (only legal when the calling effect treats the choice as
    /// "may" — see CR 117.x). Used by:
    ///   - Discard prompts (Liliana of the Veil +1, Faithless Looting,
    ///     Yawgmoth) — <see cref="BotIntent.Discard"/>.
    ///   - Cheat-into-play prompts (Sneak Attack, Through the Breach,
    ///     Show and Tell) — <see cref="BotIntent.CheatIntoPlay"/>.
    /// <para>
    /// <paramref name="candidates"/> is pre-filtered by the calling effect
    /// to legal picks only (e.g. creatures in hand for Sneak Attack,
    /// permanents in hand for Show and Tell, any card for Liliana's
    /// discard). The agent picks zero or one.
    /// </para>
    /// </summary>
    Task<ICard?> ChooseFromHandAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        BotIntent intent,
        CancellationToken ct = default);

    /// <summary>
    /// Pick exactly <paramref name="count"/> cards from a candidate set in
    /// <paramref name="chooser"/>'s hand AND choose their order, in a SINGLE
    /// joint decision (CR 701.x library-top reorder — Brainstorm's "put two
    /// cards from your hand on top of your library in any order"). Returns the
    /// chosen cards as an ORDERED list: index 0 is the first element of the
    /// chosen order. For a "put N on top of your library in any order" effect
    /// the caller treats <c>result[0]</c> as the card that ends up ON TOP of
    /// the library (so callers can apply the result left-to-right onto the
    /// library top without re-reasoning about insertion order).
    /// <para>
    /// Distinct from looping <see cref="ChooseFromHandAsync"/> N times: the
    /// agent sees the WHOLE joint pick at once, so a smart bot can evaluate
    /// the combined selection + ordering rather than greedily picking each in
    /// isolation. <paramref name="candidates"/> is pre-filtered to legal
    /// picks; the effect is mandatory (no decline) — the agent returns
    /// up to <c>min(count, candidates.Count)</c> cards.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        int count,
        BotIntent intent,
        CancellationToken ct = default);

    /// <summary>
    /// Pick exactly one permanent from a candidate set on the
    /// <paramref name="chooser"/>'s battlefield (or any pre-filtered
    /// battlefield subset the calling effect produced). Used by:
    ///   - Sacrifice prompts (Annihilator N — CR 702.86, Smallpox,
    ///     Innocent Blood, Plaguecrafter) — <see cref="BotIntent.Removal"/> /
    ///     <see cref="BotIntent.DiscardCost"/>.
    /// <para>
    /// <paramref name="candidates"/> is pre-filtered by the calling effect
    /// to legal picks only (e.g. permanents the chooser controls for an
    /// Annihilator sacrifice). The agent picks zero or one. Returning
    /// <see langword="null"/> is only legal when the calling effect treats
    /// the choice as "may" (CR 117.x). Annihilator-style mandatory
    /// sacrifices treat <see langword="null"/> as "no eligible permanents,
    /// no-op" — the candidate list is empty in that case anyway.
    /// </para>
    /// </summary>
    Task<ICard?> ChooseFromBattlefieldAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        BotIntent intent,
        CancellationToken ct = default);

    /// <summary>
    /// CR 701.16 / CR 119.x — "sacrifice any number of [permanents]" subset
    /// choice (Scapeshift, Pump-and-sac engines, any "sacrifice any number of
    /// X" clause). Distinct from <see cref="ChooseFromBattlefieldAsync"/>,
    /// which picks exactly one permanent: this returns a chosen MULTISET (a
    /// subset, by reference, of <paramref name="candidates"/>) of the
    /// permanents the chooser elects to sacrifice — possibly the empty set
    /// (the lower bound of "any number", CR 119.x — "any number" includes
    /// zero) or the whole set.
    /// <para>
    /// <paramref name="candidates"/> is pre-filtered by the calling effect to
    /// the legal sacrifice pool (e.g. lands the chooser controls for
    /// Scapeshift; permanents matching the named type). The agent returns the
    /// subset to sacrifice. <paramref name="minCount"/> /
    /// <paramref name="maxCount"/> bound the choice: "any number" passes
    /// <c>min=0, max=candidates.Count</c>; a "sacrifice exactly N" clause
    /// passes <c>min=max=N</c>. The engine sanitises the returned subset
    /// (drops non-candidates + duplicates, clamps to the range) so a
    /// misbehaving agent can never sacrifice an illegal set.
    /// </para>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect
    /// closures (same sync-over-async wart as
    /// <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> candidates,
        int minCount,
        int maxCount,
        BotIntent intent = BotIntent.None,
        CancellationToken ct = default);

    /// <summary>
    /// CR 700.6 / pile-split primitive — "separate [objects] into two piles"
    /// (Liliana of the Veil's −6, the Fact-or-Fiction / Fade-Away pile-split
    /// family). This agent is the PARTITIONER (player A). It returns the SUBSET
    /// of <paramref name="objects"/> that forms the FIRST pile; the caller forms
    /// the second pile from every object NOT returned. Either pile may be empty
    /// (CR 700.6 — a pile can contain zero objects); the union of the two piles
    /// is always exactly <paramref name="objects"/>.
    /// <para>
    /// The companion choice — the OTHER player (player B) deciding WHICH pile to
    /// apply the per-pile effect to — flows through
    /// <see cref="ChoosePileAsync"/>.
    /// </para>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect closures
    /// (same sync-over-async wart as <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> objects,
        BotIntent intent = BotIntent.None,
        CancellationToken ct = default);

    /// <summary>
    /// CR 700.6 / pile-split primitive — the companion to
    /// <see cref="SplitIntoPilesAsync"/>. This agent is the CHOOSER (player B):
    /// after player A has separated the objects into two piles, player B picks
    /// WHICH pile the per-pile effect applies to (for Liliana's −6, which pile
    /// the target player sacrifices). Returns <c>0</c> to choose
    /// <paramref name="pileOne"/>, <c>1</c> to choose <paramref name="pileTwo"/>.
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect closures
    /// (same sync-over-async wart as <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// </summary>
    Task<int> ChoosePileAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> pileOne,
        IReadOnlyList<ICard> pileTwo,
        string label,
        BotIntent intent = BotIntent.None,
        CancellationToken ct = default);

    /// <summary>
    /// Pick exactly one card from a generic "pile" of candidates that does
    /// not live in one of the engine-tracked hand / battlefield / library
    /// zones — most notably the wishboard (sideboard treated as the
    /// "outside the game" pool that wish-tutor effects draw from per
    /// CR 408 / CR 100.4). Used by:
    ///   - <see cref="Majik.Core.Effects.WishTutorEffect"/> (Burning Wish /
    ///     Cunning Wish / Glittering Wish / Living Wish / Mastermind's
    ///     Acquisition mode 2 / Karn, the Great Creator's -2).
    /// <para>
    /// <paramref name="candidates"/> is pre-filtered by the calling effect
    /// to legal picks only (e.g. artifact cards in sideboard for Karn's -2,
    /// any owned card in sideboard for Mastermind's Acquisition). The agent
    /// picks zero or one. Returning <see langword="null"/> is treated as
    /// "find nothing" — legal whenever the calling effect treats the choice
    /// as optional (CR 117.x / CR 408 — wish effects let you "reveal a
    /// card you own from outside the game", which is itself a may-style
    /// gesture once you have legal candidates).
    /// </para>
    /// <para>
    /// <paramref name="pileLabel"/> is human-readable ("your sideboard",
    /// "your wishboard", "an artifact card from outside the game") for
    /// prompt UIs.
    /// </para>
    /// </summary>
    Task<ICard?> ChooseFromPileAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        string pileLabel,
        BotIntent intent,
        CancellationToken ct = default);

    /// <summary>
    /// <see cref="ChooseFromPileAsync"/> for a pick the text lets the player skip ("You may reveal an
    /// artifact card you own from outside the game...", CR 608.2d): returning null is a choice, not a
    /// failure to find. A seat that renders the prompt for a person must say that taking nothing is
    /// allowed.
    /// </summary>
    Task<ICard?> ChooseOptionalFromPileAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        string pileLabel,
        BotIntent intent,
        CancellationToken ct = default);

    /// <summary>
    /// CR 701.15 — "reveal top N, you may put one matching card into [zone],
    /// rest go to [zone]" prompt (Malevolent Rumble, Impulse, Sleight of
    /// Hand, See the Unwritten and friends). Distinct from
    /// <see cref="ChooseLibraryPickAsync"/> in two ways:
    /// <list type="bullet">
    /// <item>The agent receives the FULL <paramref name="revealed"/> list so
    /// the UI can render every revealed card (CR 701.15 — revealed cards
    /// are publicly visible). <paramref name="eligible"/> is the subset
    /// the player may pick from (filtered by the calling effect, e.g.
    /// "permanent card", "colorless card", "creature card").</item>
    /// <item><paramref name="optional"/> controls whether the player may
    /// decline. When <see langword="true"/> the agent may return
    /// <see langword="null"/> to leave every revealed card in the rest
    /// pile (matching "you may"). When <see langword="false"/> the agent
    /// must return a card from <paramref name="eligible"/> if any exist
    /// (matching "put one of them" mandatory clauses); a null return
    /// when eligible is non-empty falls back to the first eligible (the
    /// engine treats it as an agent misbehaviour, not a legal decline).
    /// When eligible is empty the agent must return <see langword="null"/>.
    /// </item>
    /// </list>
    /// <para>
    /// <paramref name="ctx"/> may be <see langword="null"/> in v1 effect
    /// closures (same sync-over-async wart as <see cref="ChooseScryDecisionAsync"/>).
    /// </para>
    /// <para>
    /// <paramref name="label"/> is human-readable describing the choice
    /// ("Permanent to put into hand", "Colorless card to reveal and put
    /// into hand"); surfaced verbatim by remote-agent UIs.
    /// </para>
    /// </summary>
    Task<ICard?> ChooseFromRevealedAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible,
        bool optional,
        string label,
        CancellationToken ct = default);
}
