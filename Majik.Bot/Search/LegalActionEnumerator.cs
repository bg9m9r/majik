using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;

namespace Majik.Bot.Search;

/// <summary>
/// Enumerates all legal priority actions for a player at a given decision
/// point. Pure enumeration — no scoring. Single source of truth shared by
/// <see cref="Majik.Bot.Heuristic.PriorityPolicy"/> (which scores these) and
/// the bot search (Task B1 / spec §10.3).
///
/// <para>
/// Sorcery-speed gating follows CR 116.2a (active player, main phase, empty
/// stack). Land drops follow CR 305.2 (one land per turn — the engine enforces
/// the hard rule; this enumerator offers the action whenever a land is in hand
/// and we are in a sorcery window, mirroring <see cref="Majik.Bot.Heuristic.PriorityPolicy"/>).
/// Activated abilities follow CR 602.
/// </para>
/// </summary>
internal static class LegalActionEnumerator
{
    /// <summary>
    /// All legal priority actions for <paramref name="self"/> at this decision,
    /// INCLUDING Pass. Pure enumeration — no scoring. Single source of truth
    /// shared by PriorityPolicy (which scores these) and the bot search.
    /// </summary>
    /// <summary>
    /// CR 601.2c — a spell can be cast only if its required targets exist (for
    /// a modal spell: enough modes have them). Uses the engine's own
    /// definition and feasibility check, the one the live legal-actions list
    /// uses, so the bot stops proposing casts the engine can only rewind.
    /// With no definition resolver (a bare test context) every spell passes.
    /// An instant or sorcery the dispatcher has no definition for is not
    /// proposed (CR 608.2: casting it would do nothing).
    /// </summary>
    private static bool TargetsExist(ICard card, Player self, GameContext ctx)
    {
        if (Majik.Core.Game.SpellSupport.CannotBeCast(card, self, ctx.SpellDefinitions)) return false;
        return ctx.SpellDefinitions?.Invoke(card, self) is not { } definition
            || (Majik.Core.Targeting.TargetFeasibility.HasLegalTargets(definition, ctx, card)
                && Majik.Core.Players.Agents.TargetPoolDefaults.HasOpposingStackTarget(definition, ctx));
    }

    public static IReadOnlyList<PriorityAction> ForPriority(GameContext ctx, Player self)
    {
        // #3673 — the bot chooses among the actions the ENGINE offers: the
        // same list a person's client receives (PriorityLegalActions), with
        // each cast option as the exact cast its CastOptionId dispatches.
        // Timing (CR 116.2a, 307.1), casting restrictions (CR 601.3), the land
        // drop (CR 305.2), targets (CR 601.2c) and affordability (the engine's
        // payment search over every untapped source, colours and spend
        // restrictions included, CR 601.2g / 106.4) are the engine's, never a
        // bot-side approximation: a cast the bot proposes is one the engine
        // can pay. Only the bot's own choices narrow the list below.
        if (!ReferenceEquals(ctx.Self, self))
            throw new ArgumentException("the priority context must be the player's own (ctx.Self)", nameof(self));

        var offered = Majik.Core.Api.OfferedPriorityActions.For(ctx, LayersOf(ctx));
        var result = new List<PriorityAction>(offered.Count);
        var landOffered = false;
        // One alternative cost per card and kind that gives up a card (an
        // evoke or pitch that exiles a card from hand): the cheapest card to
        // give up, which keeps the search from branching on every candidate.
        var cheapestGiveUp = offered.OfType<PriorityAction.CastSpell>()
            .Where(c => GivenUp(c) is not null)
            .GroupBy(c => (c.Card.InstanceId, c.AlternativeCost!.GetType()))
            .Select(g => g.OrderBy(c => ApproxCmc(GivenUp(c)!)).First())
            .ToHashSet(ReferenceEqualityComparer.Instance);

        foreach (var action in offered)
        {
            // #3925 — the bot does not pay its last life (CR 119.4 allows it).
            if (Majik.Core.Players.Agents.BotLifePolicy.Refuses(action, self, ctx.AllPlayers)) continue;
            switch (action)
            {
                case PriorityAction.PlayLand:
                    // One land play: the search does not branch on which land.
                    if (landOffered) continue;
                    landOffered = true;
                    break;
                case PriorityAction.CastSpell cast when GivenUp(cast) is not null:
                    if (!cheapestGiveUp.Contains(cast)) continue;
                    if (!BotAimsIt(cast.Card, self, ctx)) continue;
                    // #4318 — nor a free cast whose effect is empty now.
                    if (IsEmptyCast(ctx, self, cast)) continue;
                    break;
                case PriorityAction.CastSpell cast when cast.MdfcBackFace != true:
                    if (!BotAimsIt(cast.Card, self, ctx)) continue;
                    // #3961 — not for an X that does nothing (a Walking
                    // Ballista at X = 0 dies; a Chalice at 0 locks nothing).
                    if (cast.AlternativeCost is null && XCastRule.WastesTheCard(ctx, self, cast.Card)) continue;
                    // #4318 / #3899 — not a spell whose effect is empty now (a
                    // sweeper with nothing to sweep, X damage at X = 0).
                    if (IsEmptyCast(ctx, self, cast)) continue;
                    break;
                // #3981 — not an activation whose resolution would change
                // nothing now (the gate's no-change rule, applied before
                // choosing): the ability declares what it acts on.
                case PriorityAction.ActivateAbility { Ability: ActivatedAbility idle }
                    when !idle.WouldChangeAnythingNow(ctx):
                    continue;
                // #3898 — nor a loyalty ability whose "you may ... when you do"
                // the bot would decline: only its cost would remain.
                case PriorityAction.ActivateLoyaltyAbility { Ability: LoyaltyAbility optional }
                    when !optional.WouldChangeAnythingNow(ctx):
                    continue;
                // CR 701.34 — an ability that only proliferates is offered only
                // when it is worth its cost (ProliferateActivationPolicy): never
                // a card discarded for a lone +1/+1 counter.
                case PriorityAction.ActivateAbility { Ability: var proliferating }
                    when ProliferateActivationPolicy.OnlyProliferates(proliferating)
                        && !ProliferateActivationPolicy.WorthActivating(proliferating, self, ctx.AllPlayers):
                    continue;
                // #3699 — not when the only target left is a permanent its
                // own cost sacrifices (Ghost Quarter aimed at itself).
                case PriorityAction.ActivateAbility { Ability: ActivatedAbility sacrificing }
                    when !TargetPoolDefaults.HasTargetSurvivingCosts(sacrificing, ctx):
                    continue;
            }
            result.Add(action);
        }
        return result;
    }

    /// <summary>
    /// #4318 — a cast whose effect is empty now (<see cref="EmptySpellRule"/>).
    /// A suspend is not judged: the spell is cast turns later, from exile.
    /// </summary>
    private static bool IsEmptyCast(GameContext ctx, Player self, PriorityAction.CastSpell cast) =>
        cast.AlternativeCost is not Majik.Core.Costs.SuspendAlternativeCost
        && EmptySpellRule.DoesNothing(ctx, self, cast.Card, free: cast.AlternativeCost is not null,
            // CR 107.3b � an alternative cost whose exiled card defines X (a Shoal).
            freeX: cast.AlternativeCost is Majik.Core.Costs.PrintedAlternativeCost printed
                ? Majik.Core.Players.Agents.AlternativeCostXPolicy.XFor(
                    printed, cast.Card, ctx.SpellDefinitions?.Invoke(cast.Card, self), ctx, self)
                : null);

    /// <summary>The card an evoke or pitch cost exiles from hand, if any.</summary>
    private static ICard? GivenUp(PriorityAction.CastSpell cast) => cast.AlternativeCost switch
    {
        Majik.Core.Costs.EvokeAlternativeCost { ExiledCard: { } exiled } => exiled,
        Majik.Core.Costs.PitchAlternativeCost { ExiledCard: { } pitched } => pitched,
        _ => null,
    };

    /// <summary>
    /// The bot's own narrowing of a legal cast: a spell whose only targets on
    /// the stack are its own side's is not proposed (a counterspell with no
    /// opposing spell to aim at).
    /// </summary>
    private static bool BotAimsIt(ICard card, Player self, GameContext ctx) =>
        ctx.SpellDefinitions?.Invoke(card, self) is not { } definition
        || TargetPoolDefaults.HasOpposingStackTarget(definition, ctx);

    /// <summary>
    /// The layer service (CR 613), so the offer sees layer-granted and
    /// retyped mana abilities (CR 305.6 Blood Moon) as payment does. Read from
    /// any permanent's ActiveEffects; null on an empty battlefield (printed
    /// abilities then).
    /// </summary>
    private static Majik.Core.Effects.ContinuousEffectsService? LayersOf(GameContext ctx) =>
        ctx.AllPlayers.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
            .Select(p => p.ActiveEffects).FirstOrDefault(e => e != null);

    // ── Helpers (same semantics as PriorityPolicy's private equivalents) ────────

    /// <summary>
    /// Affordability check for an activated ability — symmetric with spell
    /// casting (CR 602.2 / 116.2a).
    ///
    /// <para>
    /// The mana portion of the cost is checked against
    /// <paramref name="manaAvailable"/> (= <see cref="UntappedManaSources"/>),
    /// which includes both floating mana and untapped tappable sources.  This
    /// matches the approximation used for spell casting and mirrors how
    /// <see cref="Majik.Core.Costs.ManaPaymentResolver"/> auto-taps sources to
    /// pay mana costs at resolution.
    /// </para>
    ///
    /// <para>
    /// Non-mana costs (e.g. <c>{T}</c>, sacrifice, pay-life) keep their
    /// existing <see cref="ICost.CanPay"/> check, which evaluates the actual
    /// game-state condition (untapped + not summoning-sick for tap costs,
    /// controller match for sacrifice, sufficient life for pay-life).
    /// </para>
    ///
    /// <para>
    /// Like <see cref="ApproxCmc"/>, this is colour-blind — it does not
    /// verify that the available mana can satisfy the colour requirement.
    /// The anti-spin memos and the engine's action-validator handle the rare
    /// case where a colour mismatch prevents the cost from actually being paid
    /// at resolution.
    /// </para>
    /// </summary>
    internal static bool CanAffordAbility(IActivatedAbility ability, Player self, int manaAvailable)
    {
        foreach (var cost in ability.Costs)
        {
            if (cost is Majik.Core.Costs.ManaCostCost manaCostCost)
            {
                // Mana portion: affordable by tapping — same model as casting.
                if (manaCostCost.Cost.CheapestTotal > manaAvailable)
                    return false;
            }
            else if (!cost.CanPay(self))
            {
                // Non-mana cost: tap, sacrifice, pay-life, etc.
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Converted mana cost via the engine's parser. Matches the convention
    /// used by <see cref="Majik.Bot.Heuristic.PriorityPolicy"/>.
    /// </summary>
    internal static int ApproxCmc(ICard card)
        => ManaCost.Parse(card.ManaCost ?? string.Empty).TotalValue;

    /// <summary>
    /// Total mana available to <paramref name="self"/> RIGHT NOW — the
    /// correct affordability gate for enumeration-time cast decisions.
    ///
    /// <para>Three components (all colour-blind approximations, consistent
    /// with the existing <see cref="ApproxCmc"/> colour-blind check):</para>
    /// <list type="number">
    ///   <item>
    ///     <description><b>Floating pool</b> — <c>ManaPool.Total</c>:
    ///     mana already produced by rituals, dorks activated earlier,
    ///     etc. Available immediately with no further action.</description>
    ///   </item>
    ///   <item>
    ///     <description><b>Untapped mana-source permanents</b> — every
    ///     untapped permanent whose <see cref="IManaAbility"/> is currently
    ///     activatable (i.e. <c>CanActivate()</c> returns true, which already
    ///     gates summoning-sickness for creatures via
    ///     <c>SummoningSicknessTapGate</c>). This subsumes the old
    ///     lands-only count and correctly adds mana dorks, mana rocks, and
    ///     Treasure tokens. The mana counted per source is
    ///     <c>ability.ManaGenerated.Total</c> clamped to ≥ 1; dynamic
    ///     generators report <see cref="ManaCost.Zero"/> until activated, so
    ///     the clamp ensures we never under-count them.</description>
    ///   </item>
    /// </list>
    ///
    /// <para>Matches the discovery logic in
    /// <see cref="Majik.Core.Costs.ManaPaymentResolver"/> (lines 109–122),
    /// which also iterates untapped permanents and calls
    /// <see cref="IManaAbility.CanActivate"/>. This method is called without
    /// a <c>ContinuousEffectsService</c>, so Blood-Moon / Spreading-Seas
    /// subtype rewrites are ignored here; that is an acceptable approximation
    /// for enumeration speed.</para>
    /// </summary>
    internal static int UntappedManaSources(Player self)
    {
        // 1. Floating mana — already available.
        int total = self.ManaPool.Total;

        // 2. Untapped permanents with an activatable mana ability.
        //    Mirrors ManaPaymentResolver's candidate scan (lines 109–122):
        //    iterate battlefield, skip tapped, check IManaAbility.CanActivate().
        //    CanActivate() internally calls SummoningSicknessTapGate so
        //    summoning-sick creatures correctly return false here.
        foreach (var card in self.Zones.Battlefield.GetCards())
        {
            if (card is not Permanent perm) continue;
            if (perm.IsTapped) continue;

            // Use printed abilities directly (no layer service at enum-time —
            // acceptable approximation; mirrors EffectiveManaAbilities.For
            // with layers=null which falls back to the same list).
            var manaAbilities = perm.Abilities.OfType<IManaAbility>().ToList();

            if (manaAbilities.Count == 0)
            {
                // Fallback for bare Land instances (e.g. in unit tests) that
                // have no explicit mana ability attached: any Land can in
                // principle produce 1 mana. Non-land permanents without a mana
                // ability produce nothing and are skipped.
                if (perm is Land)
                    total += 1;
                continue;
            }

            foreach (var ability in manaAbilities)
            {
                if (!ability.CanActivate()) continue;

                // ManaGenerated.TotalValue is 0 for dynamic generators (Cabal
                // Coffers, etc.) until actually activated. Clamp to 1 so
                // every activatable source contributes at least 1 mana.
                total += Math.Max(1, ability.ManaGenerated.TotalValue);
            }
        }

        return total;
    }

    /// <summary>
    /// Instant-speed cast eligibility — Instants, and Flash permanents
    /// (CR 702.8). Mirrors <see cref="Majik.Bot.Heuristic.PriorityPolicy"/>.
    /// </summary>
    internal static bool IsInstantSpeed(ICard c)
    {
        if (c.HasType(CardType.Instant)) return true;
        return c.Abilities.OfType<KeywordAbility>().Any(k =>
            string.Equals(k.Keyword, "Flash", StringComparison.OrdinalIgnoreCase));
    }
}
