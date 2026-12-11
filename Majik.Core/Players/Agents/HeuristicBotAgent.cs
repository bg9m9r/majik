using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Players.Agents;

/// <summary>
/// Phase 27 heuristic bot. Smarter than <see cref="DeterministicBotAgent"/>:
///
///   - Priority: if a land is in hand and a land drop is legal, plays it;
///     otherwise passes. (Spell-casting decision deferred — needs cost
///     evaluator + target selection, see remaining Phase 15.)
///   - Combat (attack): declares every non-sick untapped creature as an
///     attacker, swinging at the defender.
///   - Combat (block): for each attacker, blocks with the smallest creature
///     whose toughness strictly exceeds the attacker's power (a "safe"
///     block that doesn't lose the blocker). If no safe blocker exists,
///     doesn't block that attacker.
///
/// Everything else delegates to the default no-op behaviour from
/// <see cref="DeterministicBotAgent"/>.
/// </summary>
public sealed class HeuristicBotAgent : IPlayerAgent
{
    // Cards the bot proposed to cast but that didn't actually leave hand
    // (no SpellDef match, target-fill failed, etc.). Cleared each turn —
    // if the bot picks something up next turn it might be castable then.
    private readonly HashSet<Guid> _failedThisTurn = new();
    private int _failedTurnNumber = -1;
    private Guid? _lastProposed;
    // The alternative cost of the cast last proposed, so the X it is asked for
    // next is chosen against that cast's total (CR 601.2f).
    private IAlternativeCost? _lastProposedAlternative;

    // Activated abilities the bot has already fired this turn. Prevents
    // infinite-activation loops in the priority pump.
    private readonly HashSet<Guid> _abilityFiredThisTurn = new();
    private Guid? _lastAbilityProposed;

    /// <summary>#3699 — the permanents the costs of the ability this bot last
    /// proposed will sacrifice. Its targets are chosen before those costs are
    /// paid (CR 602.2b, 601.2c), so they stay out of its picks while another
    /// legal target exists.</summary>
    private IReadOnlyList<Permanent> _sacrificedByActivation = Array.Empty<Permanent>();

    /// <summary>
    /// Optional probe that surfaces alternative-cost candidates per card
    /// (CR 118.9 — flashback, spectacle, evoke, pitch). When null, the bot
    /// only casts spells for their printed cost.
    /// </summary>
    private readonly IAlternativeCostProbe? _altCostProbe;

    /// <summary>
    /// Optional card-data lookup used to read per-card
    /// <see cref="BotIntent"/> for mana-hold + sequencing decisions. When
    /// null, the bot falls back to today's heuristics (every instant
    /// counts as reactive, no intent bias in priority sequencing).
    /// </summary>
    private readonly Majik.Core.CardData.ICardRepository? _cardRepository;

    /// <summary>
    /// Optional vanilla-shell tracker. When non-null, the bot calls
    /// <see cref="Majik.Core.Diagnostics.VanillaShellTracker.Notice"/> on
    /// every castable-spell enumeration touching a vanilla shell — once-
    /// per-game per name, the tracker emits a WARN + an
    /// <see cref="Majik.Core.Events.UnimplementedCardEncounteredEvent"/>.
    /// Cast-bid priority is also pushed below every implemented bid so
    /// the bot only proposes a vanilla shell when nothing else is in
    /// hand to cast.
    /// </summary>
    private readonly Majik.Core.Diagnostics.VanillaShellTracker? _vanillaTracker;

    public HeuristicBotAgent(
        IAlternativeCostProbe? altCostProbe = null,
        Majik.Core.CardData.ICardRepository? cardRepository = null,
        Majik.Core.Diagnostics.VanillaShellTracker? vanillaTracker = null)
    {
        _altCostProbe = altCostProbe;
        _cardRepository = cardRepository;
        _vanillaTracker = vanillaTracker;
    }

    public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
    {
        UpdateFailureMemos(ctx);
        _sacrificedByActivation = Array.Empty<Permanent>();

        // Sorcery window: own main phase, empty stack. Instant window: any
        // other priority opportunity worth reacting to. Outside both → pass.
        var sorceryWindow = ctx.CurrentPhase is { } p && p.IsMain()
            && ReferenceEquals(ctx.Self, ctx.ActivePlayer)
            && ctx.Stack.IsEmpty;
        var instantWindow = !sorceryWindow && IsReactiveWindow(ctx);

        if (!sorceryWindow && !instantWindow) return Task.FromResult(PriorityAction.Pass);

        // 1. Land drop (sorcery-speed only) — CR 305.2 cap is enforced by
        //    PriorityLoop's LandDropTracker; we rely on the failed-proposal
        //    memo to avoid spinning on a rejected land.
        if (sorceryWindow && PickLandDrop(ctx) is { } landDrop)
        {
            return Task.FromResult<PriorityAction>(landDrop);
        }

        // 2. Highest-priority affordable spell across hand+graveyard.
        if (PickHighestPriorityCast(ctx, sorceryWindow) is { } castAction
            && !BotLifePolicy.Refuses(castAction, ctx.Self, ctx.AllPlayers))
        {
            return Task.FromResult<PriorityAction>(castAction);
        }

        // 3. CR 602 activated-ability hook.
        var fired = PickActivatedAbility(ctx);
        if (fired != null
            && !BotLifePolicy.Refuses(new PriorityAction.ActivateAbility(fired, Array.Empty<object>()), ctx.Self))
        {
            _lastAbilityProposed = fired.Id;
            _sacrificedByActivation = TargetPoolDefaults.SacrificedByCosts(fired);
            return Task.FromResult<PriorityAction>(
                new PriorityAction.ActivateAbility(fired, Array.Empty<object>()));
        }

        return Task.FromResult(PriorityAction.Pass);
    }

    /// <summary>Maintain the per-turn failed-proposal + fired-ability memos.
    /// Reset on a fresh turn; treat any prior proposal whose card is still
    /// in hand as "dispatcher rejected" so we don't re-offer it.</summary>
    private void UpdateFailureMemos(GameContext ctx)
    {
        if (ctx.TurnNumber != _failedTurnNumber)
        {
            _failedThisTurn.Clear();
            _abilityFiredThisTurn.Clear();
            _failedTurnNumber = ctx.TurnNumber;
            _lastProposed = null;
            _lastAbilityProposed = null;
        }
        if (_lastAbilityProposed is Guid prevAbil)
        {
            _abilityFiredThisTurn.Add(prevAbil);
        }
        _lastAbilityProposed = null;
        if (_lastProposed is Guid prev
            && ctx.Self.Zones.Hand.GetCards().Any(c => c.InstanceId == prev))
        {
            _failedThisTurn.Add(prev);
        }
        _lastProposed = null;
    }

    /// <summary>Pick the first land in hand that hasn't been failed this
    /// turn, recording it as the last proposal so a dispatcher rejection
    /// can be detected on the next call.</summary>
    private PriorityAction.PlayLand? PickLandDrop(GameContext ctx)
    {
        // CR 305.2 — once the land drop is spent (or otherwise unavailable),
        // don't propose ANY land. Without this the bot cycled through every
        // remaining land in hand each turn, each rejected by the loop — a
        // flood of "rejected PlayLand" lines over a long game. LandPlayAvailable
        // is the engine's live LandDropTracker truth (handles extra-drop caps).
        if (!ctx.LandPlayAvailable) return null;
        var land = ctx.Self.Zones.Hand.GetCards()
            .FirstOrDefault(c => CurrentTypes.HasType(c, CardType.Land)
                && !_failedThisTurn.Contains(c.InstanceId));

        // CR 601.3e / CR 305.6 — Courser of Kruphix / Augur of Autumn / Oracle
        // of Mul Daya grant "you may play lands from the top of your library".
        // When no hand land is available, fall back to the top library card if
        // an active grant makes it a legal land play. Played from the library;
        // still consumes the CR 305.2 land drop via the loop's LandDropTracker.
        if (land == null)
        {
            var topLand = Rules.LibraryTopPlayPermissions.PlayableLandFromTop(ctx.Self);
            if (topLand != null && !_failedThisTurn.Contains(topLand.InstanceId))
            {
                land = topLand;
            }
        }

        // CR 305.2 — Harnfel, Horn of Bounty: "you may play those cards this
        // turn." A LAND in that exile pile carries a runtime exile land-play
        // grant; surface it as a legal land drop (played from Exile, still
        // consuming the CR 305.2 land drop via the loop's LandDropTracker).
        if (land == null)
        {
            var exileLand = Keywords.ExilePlayPermission.PlayableLandsFromExile(ctx.Self)
                .FirstOrDefault(c => !_failedThisTurn.Contains(c.InstanceId));
            if (exileLand != null) land = exileLand;
        }

        if (land == null) return null;
        _lastProposed = land.InstanceId;
        return new PriorityAction.PlayLand(land);
    }

    /// <summary>Score every castable spell across hand + graveyard, pick
    /// the highest-priority bid, and return the corresponding CastSpell
    /// action. Returns null when no spell is affordable.</summary>
    private PriorityAction.CastSpell? PickHighestPriorityCast(GameContext ctx, bool sorceryWindow)
    {
        var hand = ctx.Self.Zones.Hand.GetCards();
        var graveyard = ctx.Self.Zones.Graveyard.GetCards();
        // CR 118.9 — cards in EXILE carrying a runtime exile-cast grant
        // (Madness / Ragavan / foretell / impulse) are castable from exile via
        // an ExileCastAlternativeCost. Pool only the exile cards whose grant
        // nominates the bot, so the probe surfaces the alt-cost bid.
        var exile = ctx.Self.Zones.Exile.GetCards()
            .Where(c => c is Card concrete
                && ReferenceEquals(concrete.RuntimeExileCastAllowedCaster, ctx.Self));
        var pool = hand.Concat(graveyard).Concat(exile)
            .Where(c => !CurrentTypes.HasType(c, CardType.Land))
            .Where(IsCastableSpell)
            .Where(c => sorceryWindow || IsInstantSpeed(c))
            .Where(c => !_failedThisTurn.Contains(c.InstanceId))
            .Where(c => TargetsExist(c, ctx))
            .ToList();

        // CR 601.3e — Mystic Forge / Bolas's Citadel grant "you may cast
        // [artifact / colorless / any] spells from the top of your library".
        // When an active grant makes the top library card a legal cast source,
        // enumerate it as a printed-cost bid using the same machinery as an
        // in-hand spell. Played from the library; SpellCastFlow already moves a
        // card from whatever zone it occupies onto the stack and stamps the
        // "cast from library" sentinel.
        var topCast = Rules.LibraryTopPlayPermissions.CastableSpellFromTop(ctx.Self);
        if (topCast != null
            && IsCastableSpell(topCast)
            && (sorceryWindow || IsInstantSpeed(topCast))
            && !_failedThisTurn.Contains(topCast.InstanceId)
            && TargetsExist(topCast, ctx))
        {
            pool.Add(topCast);
        }

        var bids = new List<(ICard Card, ManaCost Cost, IAlternativeCost? Alt, int Priority)>();
        foreach (var card in pool)
        {
            CollectCastBidsForCard(ctx, sorceryWindow, card, bids);
        }

        var best = bids.OrderByDescending(b => b.Priority).FirstOrDefault();
        if (best.Card == null) return null;
        _lastProposed = best.Card.InstanceId;
        _lastProposedAlternative = best.Alt;
        return new PriorityAction.CastSpell(
            best.Card,
            Array.Empty<object>(),
            AlternativeCost: best.Alt);
    }

    /// <summary>Enumerate printed- and alt-cost bids for a single card,
    /// appending each to <paramref name="bids"/>. Encapsulates the vanilla-
    /// shell penalty, mana-hold reserve, and graveyard-requires-alt-cost
    /// rules so <see cref="PickHighestPriorityCast"/> remains a flat
    /// "iterate + argmax" loop.</summary>
    private void CollectCastBidsForCard(
        GameContext ctx,
        bool sorceryWindow,
        ICard card,
        List<(ICard Card, ManaCost Cost, IAlternativeCost? Alt, int Priority)> bids)
    {
        // Vanilla-shell graceful degrade: notice + apply a -100 penalty so
        // the bot only picks an unimplemented card when no implemented
        // alternative bid wins.
        if (card.IsVanillaShell)
        {
            _vanillaTracker?.Notice(card, ctx.Self, "castable-spell enumeration");
        }
        var vanillaPenalty = card.IsVanillaShell ? -100 : 0;

        // CR 117.7 / 601.2f — bot affordability mirrors the real cast
        // pipeline (includes SpellCostIncreaseAbility riders from each
        // player's battlefield).
        var printedCost = Majik.Core.Costs.CostReduction.TotalCost(card, ctx.Self, ctx.AllPlayers);
        // CR 601.3e — a card the controller may cast from the top of their
        // library (Mystic Forge / Bolas's Citadel) is paid with its printed
        // cost, same as an in-hand spell — so route it through the in-hand bid
        // path even though it is in the Library zone.
        var castableFromTop = card.Zone == ZoneType.Library
            && ReferenceEquals(
                Rules.LibraryTopPlayPermissions.CastableSpellFromTop(ctx.Self), card);
        var inHand = card.Zone == ZoneType.Hand || castableFromTop;

        // CR 118.9 — a top-cast under a grant that REQUIRES an alternative cost
        // (Bolas's Citadel: pay life equal to mana value rather than mana) must
        // be routed with that alt cost INSTEAD of its printed cost. Emit exactly
        // that single bid (no printed-cost bid — the printed mana cost is not a
        // legal payment for a Bolas top-cast).
        if (castableFromTop)
        {
            var mandatoryAlt =
                Rules.LibraryTopPlayPermissions.MandatoryTopCastAltCostFor(ctx.Self, card);
            if (mandatoryAlt != null)
            {
                // CR 601.2f — the alternative cost's total, taxed and reduced
                // like the mana cost (the dispatcher pays this; issue 3779).
                var mandatoryTotal = Majik.Core.Costs.CostReduction.TotalCost(card, ctx.Self, ctx.AllPlayers, mandatoryAlt);
                if (mandatoryAlt.CanCastFor(card, ctx.Self)
                    && TryPickManaSources(ctx.Self, mandatoryTotal, Majik.Core.Mana.ManaSpendContext.ForProspectiveCast(card, ctx.Self)) != null)
                {
                    bids.Add((card, mandatoryTotal, mandatoryAlt,
                        printedCost.TotalValue + vanillaPenalty));
                }
                return;
            }
        }

        var altBids = EnumerateAlternativeCostBids(ctx, card);

        if (inHand)
        {
            AppendInHandBids(ctx, sorceryWindow, card, printedCost, altBids, vanillaPenalty, bids);
        }
        else
        {
            // Graveyard / off-hand zone — alt cost is the ONLY legal path.
            var cheapestAlt = altBids
                .OrderBy(b => b.Cost.TotalValue)
                .Cast<(ManaCost Cost, IAlternativeCost Alt)?>()
                .FirstOrDefault();
            if (cheapestAlt is { } chosen)
            {
                bids.Add((card, chosen.Cost, chosen.Alt, printedCost.TotalValue + vanillaPenalty));
            }
        }
    }

    /// <summary>Walk the alt-cost probe for a card, filtering to those that
    /// pass CanCastFor and whose mana cost is actually payable by the
    /// current pool.</summary>
    private List<(ManaCost Cost, IAlternativeCost Alt)> EnumerateAlternativeCostBids(
        GameContext ctx, ICard card)
    {
        var altBids = new List<(ManaCost Cost, IAlternativeCost Alt)>();
        if (_altCostProbe == null) return altBids;
        foreach (var alt in _altCostProbe.CandidatesFor(card, ctx.Self, ctx))
        {
            if (!alt.CanCastFor(card, ctx.Self)) continue;
            // CR 601.2f — the total the dispatcher pays (issue 3779).
            var total = Majik.Core.Costs.CostReduction.TotalCost(card, ctx.Self, ctx.AllPlayers, alt);
            if (TryPickManaSources(ctx.Self, total, Majik.Core.Mana.ManaSpendContext.ForProspectiveCast(card, ctx.Self)) == null) continue;
            altBids.Add((total, alt));
        }
        return altBids;
    }

    /// <summary>Append in-hand bids for a single card: printed-cost bid
    /// (affordable + sequencing bonus + mana-hold reserve), and the
    /// cheapest strictly-cheaper alt-cost bid. Bid priority uses the
    /// printed cost so a $1 alt on {2}{R} still ranks as a {2}{R} bid.
    /// </summary>
    private void AppendInHandBids(
        GameContext ctx,
        bool sorceryWindow,
        ICard card,
        ManaCost printedCost,
        List<(ManaCost Cost, IAlternativeCost Alt)> altBids,
        int vanillaPenalty,
        List<(ICard Card, ManaCost Cost, IAlternativeCost? Alt, int Priority)> bids)
    {
        // Mana-hold reserve: during sorcery windows, hold back the cheapest
        // reactive instant's worth of mana when opp has potential threats.
        // Skipped when this bid IS the reactive card (we're casting it).
        var reserve = sorceryWindow && !IsInstantSpeed(card)
            ? ManaHoldReserve(ctx) : 0;
        if (CanAffordWithReserve(ctx.Self, printedCost, reserve, Majik.Core.Mana.ManaSpendContext.ForProspectiveCast(card, ctx.Self)))
        {
            var intent = _cardRepository?.IntentFor(card.Name) ?? BotIntent.None;
            bids.Add((card, printedCost, null, printedCost.TotalValue
                + SequencingBonus(card, ctx, sorceryWindow, intent)
                + vanillaPenalty));
        }
        // Alt-cost bids: cheapest alt strictly cheaper than printed cost
        // (alts usually have a downside — pitch a card, etc.).
        var cheapestAlt = altBids
            .Where(b => b.Cost.TotalValue < printedCost.TotalValue)
            .OrderBy(b => b.Cost.TotalValue)
            .Cast<(ManaCost Cost, IAlternativeCost Alt)?>()
            .FirstOrDefault();
        if (cheapestAlt is { } chosen)
        {
            bids.Add((card, chosen.Cost, chosen.Alt, printedCost.TotalValue + vanillaPenalty));
        }
    }

    /// <summary>Mana to reserve for reactive instants during a sorcery
    /// window. Returns the cheapest instant's CMC when we have one in hand
    /// AND opp has an untapped creature that could attack next turn. Zero
    /// otherwise — when opp has no offense or we have no responsive cards
    /// to hold up, all mana is free for sorcery-speed play.</summary>
    /// <summary>Test-only entry point. Use the public priority loop in
    /// production — direct invocation is only needed to assert intent-aware
    /// hold logic in isolation.</summary>
    internal int ManaHoldReserveForTests(GameContext ctx) => ManaHoldReserve(ctx);

    private int ManaHoldReserve(GameContext ctx)
    {
        // Reactive intent classes — instants worth holding mana for during
        // a sorcery window. Cantrip / Draw / Ramp instants don't need a
        // reservation (we'd rather spend the mana now).
        const BotIntent reactiveMask =
            BotIntent.Burn | BotIntent.Removal | BotIntent.Counter
            | BotIntent.CombatTrick | BotIntent.Protection | BotIntent.Bounce;

        var instants = ctx.Self.Zones.Hand.GetCards()
            .Where(c => CurrentTypes.HasType(c, CardType.Instant))
            .Where(c => !_failedThisTurn.Contains(c.InstanceId))
            .Where(c =>
                _cardRepository == null
                || _cardRepository.IntentFor(c.Name).HasAny(reactiveMask))
            .OrderBy(c => Majik.Core.ValueObjects.ManaCost.Parse(c.ManaCost ?? "").TotalValue)
            .ToList();
        if (instants.Count == 0) return 0;

        var oppHasOffense = OpponentThreat.Others(ctx, ctx.Self)
            .Any(o => o.Zones.Battlefield.GetCards().Creatures().Any(c => !c.IsTapped));
        if (!oppHasOffense) return 0;

        return Majik.Core.ValueObjects.ManaCost.Parse(instants[0].ManaCost ?? "").TotalValue;
    }

    /// <summary>True iff the supplied cost can be paid AND we'd still have
    /// <paramref name="reserve"/> untapped sources left over. Reserve is
    /// generic-only for the simple model (refinements can extend to
    /// color-specific reserves).</summary>
    private static bool CanAffordWithReserve(Player self, Majik.Core.ValueObjects.ManaCost cost, int reserve, Majik.Core.Mana.ManaSpendContext spend)
    {
        if (reserve <= 0) return TryPickManaSources(self, cost, spend) != null;
        var untapped = self.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            .Where(p => !p.IsTapped)
            // CR 305.6 / 305.7 — the land's effective mana abilities, from the
            // game's layer service, exactly as the payment reads them: under
            // Blood Moon a Steam Vents makes only {R}.
            .Where(p => HasActivatableManaAbility(p, spend))
            .Count();
        if (untapped < cost.CheapestTotal + reserve) return false;
        return TryPickManaSources(self, cost, spend) != null;
    }

    /// <summary>Sequencing bonus to break CMC ties:
    /// + Creatures get +3 when our battlefield has &lt; 2 creatures (build
    ///   board before doing other things).
    /// + Instants get -1 during sorcery windows (save for opp's turn —
    ///   the instant-window cast path can fire them reactively).
    /// + Sorceries get +1 during sorcery windows (use-it-or-lose-it; we
    ///   can't cast them later this turn).
    /// Net effect: highest-CMC affordable still wins most ties; the
    /// bonuses kick in for same-CMC pairs.</summary>
    /// <summary>Test-only entry point. Production callers go through the
    /// priority bid loop; this surface exists so intent-bias rules can be
    /// asserted in isolation.</summary>
    internal static int SequencingBonusForTests(ICard card, GameContext ctx, bool sorceryWindow, BotIntent intent)
        => SequencingBonus(card, ctx, sorceryWindow, intent);

    private static int SequencingBonus(ICard card, GameContext ctx, bool sorceryWindow, BotIntent intent)
    {
        var bonus = 0;
        var ourCreatures = ctx.Self.Zones.Battlefield.GetCards()
            .Creatures().Count();
        var ourLands = ctx.Self.Zones.Battlefield.GetCards()
            .Count(c => CurrentTypes.HasType(c, CardType.Land));
        var oppHasFinisher = OpponentThreat.Others(ctx, ctx.Self)
            .Any(o => o.Zones.Battlefield.GetCards().Creatures().Any(c => c.GetEffectivePower() >= 5));

        if (CurrentTypes.HasType(card, CardType.Creature) && ourCreatures < 2) bonus += 3;
        if (sorceryWindow)
        {
            if (CurrentTypes.HasType(card, CardType.Sorcery)) bonus += 1;
            if (CurrentTypes.HasType(card, CardType.Instant)) bonus -= 1;
        }

        // Intent bias. No-ops when intent is None — legacy bonus shape preserved
        // for unannotated / pre-classifier cards.
        if (intent.HasAny(BotIntent.Ramp) && ourLands < 4) bonus += 4;
        if (intent.HasAny(BotIntent.Removal) && oppHasFinisher) bonus += 5;
        if (intent.HasAny(BotIntent.Heal) && ctx.Self.LifeTotal <= 8) bonus += 4;
        if (intent.HasAny(BotIntent.Wrath) && ourCreatures == 0) bonus -= 10;

        return bonus;
    }

    private IActivatedAbility? PickActivatedAbility(GameContext ctx)
    {
        var self = ctx.Self;
        var candidates = self.Zones.Battlefield.GetCards()
            .SelectMany(c => c.Abilities.OfType<IActivatedAbility>())
            // Mana abilities are excluded — they don't fire as priority
            // actions; the mana-payment path consumes them.
            .Where(a => a is not IManaAbility)
            .Where(a => !_abilityFiredThisTurn.Contains(a.Id))
            .Where(a => a.Costs.All(cost => cost.CanPay(self)))
            // CR 602.2b — an ability whose required targets don't exist
            // can't be activated.
            .Where(a => a is not Majik.Core.Abilities.ActivatedAbility withTargets
                || Targeting.TargetFeasibility.HasLegalTargets(withTargets.TargetRequests, ctx, withTargets.Source))
            // #3699 — not when the only target left is a permanent its own
            // cost sacrifices (Ghost Quarter aimed at itself, CR 608.2b).
            .Where(a => a is not Majik.Core.Abilities.ActivatedAbility sacrificing
                || TargetPoolDefaults.HasTargetSurvivingCosts(sacrificing, ctx))
            // Not an activation that would change nothing now (crewing a
            // Vehicle that is already a creature).
            .Where(a => a is not Majik.Core.Abilities.ActivatedAbility idle || idle.WouldChangeAnythingNow(ctx))
            // CR 701.21a — not a sacrifice for a trivial gain (Claws of Gix).
            .Where(a => SacrificeTradePolicy.WorthActivating(a, self))
            .ToList();
        // Prefer abilities whose TargetRequests resolve cleanly (we have
        // an opponent / creature / etc. to point at). Simple "first
        // affordable" works at v1; better scoring (Walking Ballista
        // damage first, draw second, etc.) is future work.
        return candidates.FirstOrDefault();
    }

    /// <summary>
    /// CR 601.2c — a spell can be cast only if its required targets exist (a
    /// modal spell: enough modes have them). Uses the engine's own spell
    /// definition and feasibility check — the one the client's legal-action
    /// list uses — so the bot stops starting casts the engine can only
    /// rewind. With no definition resolver on the context every spell passes.
    /// An instant or sorcery the dispatcher has no definition for is not
    /// proposed (CR 608.2: casting it would do nothing).
    /// </summary>
    private static bool TargetsExist(ICard card, GameContext ctx)
    {
        if (SpellSupport.CannotBeCast(card, ctx.Self, ctx.SpellDefinitions)) return false;
        // #4156 — the game refuses a card the engine does not implement.
        if (ctx.RefusesUnimplementedCards
            && !Majik.Core.CardData.CardImplementation.IsFacePlayable(card, backFace: false, out _)) return false;
        return ctx.SpellDefinitions?.Invoke(card, ctx.Self) is not { } definition
            || (Targeting.TargetFeasibility.HasLegalTargets(definition, ctx, card)
                && TargetPoolDefaults.HasOpposingStackTarget(definition, ctx));
    }

    private static bool IsCastableSpell(ICard c) =>
        CurrentTypes.HasType(c, CardType.Creature)
        || CurrentTypes.HasType(c, CardType.Artifact)
        || CurrentTypes.HasType(c, CardType.Enchantment)
        || CurrentTypes.HasType(c, CardType.Planeswalker)
        || CurrentTypes.HasType(c, CardType.Battle)
        || CurrentTypes.HasType(c, CardType.Instant)
        || CurrentTypes.HasType(c, CardType.Sorcery);

    /// <summary>Castable at instant speed: Instants, or permanents with the
    /// Flash keyword (CR 702.8). Sorcery-speed cards (sorceries, vanilla
    /// creatures, etc.) are filtered out during instant windows.</summary>
    private static bool IsInstantSpeed(ICard c)
    {
        if (CurrentTypes.HasType(c, CardType.Instant)) return true;
        return c.Abilities.OfType<KeywordAbility>().Any(k =>
            string.Equals(k.Keyword, "Flash", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when we have something to react to — opponent's combat
    /// phases (attackers/blockers windows), a non-empty stack (a spell or
    /// ability we might want to counter / piggy-back on), or opponent's
    /// end step (Brainstorm window). Conservative: outside these phases
    /// the bot still passes to avoid wasting mana on speculative casts.</summary>
    private static bool IsReactiveWindow(GameContext ctx)
    {
        if (!ctx.Stack.IsEmpty) return true;
        // Opponent's turn — react during combat or end step.
        if (!ReferenceEquals(ctx.Self, ctx.ActivePlayer))
        {
            var p = ctx.CurrentPhase;
            return p == Majik.Core.StateMachine.StepStateType.DeclareAttackers
                || p == Majik.Core.StateMachine.StepStateType.DeclareBlockers
                || p == Majik.Core.StateMachine.StepStateType.CombatDamage
                || p == Majik.Core.StateMachine.StepStateType.End;
        }
        return false;
    }

    /// <summary>Greedy pick of untapped mana sources to cover <paramref name="cost"/>.
    /// Returns null when the cost can't be paid from current untapped lands.
    /// Pure (doesn't tap anything) — engine's ManaPaymentResolver does the
    /// actual tapping once the payment commits.</summary>
    /// <summary>
    /// CR 605.3a / 302.6 — the mana abilities of <paramref name="p"/> that can
    /// be activated now, read through the layers (CR 305.7). A summoning-sick
    /// creature (Dryad Arbor, Delighted Halfling), Springleaf Drum with no
    /// untapped creature, or Mox Opal without metalcraft makes no mana, so the
    /// pick and the affordability check must not count it; the engine's
    /// payment rejects it (#3673).
    /// </summary>
    private static IEnumerable<IManaAbility> ActivatableManaAbilities(Permanent p, Majik.Core.Mana.ManaSpendContext spend)
        => Majik.Core.Effects.EffectiveManaAbilities.For(p, Majik.Core.Effects.ContinuousEffectsServiceProvider.Get(p.Controller)).Where(a => spend.Permits((a as Majik.Core.Abilities.ManaAbility)?.SpendRestriction)).Where(a =>
        {
            try { return a.CanActivate(); }
            catch (InvalidOperationException) { return false; }
        });

    private static bool HasActivatableManaAbility(Permanent p, Majik.Core.Mana.ManaSpendContext spend) => ActivatableManaAbilities(p, spend).Any();
    private static List<ICard>? TryPickManaSources(Player self, ManaCost cost, Majik.Core.Mana.ManaSpendContext spend)
    {
        // CR 107.4e (#3718) — a hybrid pip is paid by one of its halves: the
        // cost is affordable when one of its plain resolutions is.
        foreach (var plain in cost.HybridResolutions())
        {
            if (TryPickPlainManaSources(self, plain, spend) is { } picked) return picked;
        }
        return null;
    }

    private static List<ICard>? TryPickPlainManaSources(Player self, ManaCost cost, Majik.Core.Mana.ManaSpendContext spend)
    {
        // CR 305.6 — same null-layers fallback as CanAffordWithReserve.
        // When the bot is wired with a ContinuousEffectsService accessor
        // in the future, switch from null to the real service here so
        // Blood-Moon-retyped lands are picked by their NEW mana profile.
        var pool = self.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            .Where(p => !p.IsTapped)
            .Where(p => HasActivatableManaAbility(p, spend))
            .ToList();

        var picked = new List<ICard>();
        var used = new HashSet<Permanent>();

        // Any of the source's activatable abilities may pay the pip: a dual
        // land's second colour is its second ability, not its first.
        bool Produces(Permanent p, Func<ManaCost, int> selector)
            => ActivatableManaAbilities(p, spend).Any(a => selector(a.ManaGenerated) > 0);

        // CR 107.4h — with {S} to pay, snow sources are kept for it.
        var forPips = cost.Snow == 0 ? pool : pool.OrderBy(p => Majik.Core.Mana.ManaUnit.IsSnowSource(p)).ToList();

        var quotas = new (Func<ManaCost, int> selector, int needed)[]
        {
            (m => m.White, cost.White),
            (m => m.Blue,  cost.Blue),
            (m => m.Black, cost.Black),
            (m => m.Red,   cost.Red),
            (m => m.Green, cost.Green),
            // CR 106.1b / 601.2g — a {C} pip takes colorless mana only.
            // {C} pips are a tagged subset of Generic, so the generic loop
            // below covers only the rest.
            (m => m.Colorless, cost.Colorless),
        };

        foreach (var (selector, needed) in quotas)
        {
            for (var i = 0; i < needed; i++)
            {
                var src = forPips.FirstOrDefault(p => !used.Contains(p) && Produces(p, selector));
                if (src == null) return null;
                used.Add(src);
                picked.Add(src);
            }
        }
        for (var i = 0; i < cost.Snow; i++)
        {
            var src = pool.FirstOrDefault(p => !used.Contains(p) && Majik.Core.Mana.ManaUnit.IsSnowSource(p));
            if (src == null) return null;
            used.Add(src);
            picked.Add(src);
        }
        for (var i = 0; i < cost.PlainGeneric; i++)
        {
            var src = forPips.FirstOrDefault(p => !used.Contains(p));
            if (src == null) return null;
            used.Add(src);
            picked.Add(src);
        }
        return picked;
    }

    public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
    {
        // Keep hands with 2–5 lands (CR 103.4 mulligan policy — most
        // 60-card decks want 2–4 lands in their opening seven). Below
        // 2 = mana-screwed; above 5 = mana-flooded. Always keep after
        // 3 mulligans to avoid digging into a one-card hand.
        var landCount = hand.Count(c => CurrentTypes.HasType(c, CardType.Land));
        var keep = mulligansTaken >= 3 || (landCount >= 2 && landCount <= 5);
        return Task.FromResult(keep ? MulliganDecision.Keep : MulliganDecision.Mulligan);
    }

    public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
    {
        request = TargetPoolDefaults.WithoutSacrificed(request, _sacrificedByActivation);
        var label = (request.Description ?? "").ToLowerInvariant();
        var opponent = OpponentThreat.Top(ctx, ctx.Self);
        // Prefer self-side targets when the request's BotIntent flags a
        // self-favoring effect (Buff/Heal/Protection/Draw/Cantrip). Fall back
        // to the legacy label-sniff when no intent was stamped (e.g. older
        // templates or compiled rows from pre-classifier DBs).
        var preferSelf = request.Intent.HasAny(
                             BotIntent.Buff | BotIntent.Heal
                             | BotIntent.Protection | BotIntent.Draw
                             | BotIntent.Cantrip)
                         || (request.Intent == BotIntent.None && LabelIsBuff(label));

        // Engine-supplied candidate list takes precedence. Rank them so the
        // "first N" pick is actually the most-impactful N, not the first N
        // by insertion order. Buff-style effects (label hints like "you
        // control", "you may", or no-opponent-context) flip the ranking to
        // prefer caster-side targets.
        if (request.LegalCandidates.Count > 0 && !request.CandidatesSynthesized)
        {
            // Vanilla-shell graceful degrade: notice any unimplemented card
            // in the candidate pool so the operator hears about it. We still
            // rank + pick normally — for permanents the body / mana value
            // is enough signal even when the printed rules text is opaque.
            if (_vanillaTracker is not null)
            {
                foreach (var candidate in request.LegalCandidates)
                {
                    if (candidate is ICard c && c.IsVanillaShell)
                    {
                        _vanillaTracker.Notice(c, ctx.Self, "target candidate");
                    }
                }
            }
            var ordered = RankCandidates(request.LegalCandidates, ctx, opponent, preferSelf, label, request.Intent);
            return Task.FromResult<IReadOnlyList<object>>(
                ordered.Take(request.MinTargets).ToList());
        }

        // Empty candidate list — fall back to engine-side picks. Card
        // binders that lack a candidate-gathering pass (e.g. damage-any
        // templates) get sensible defaults so the cast doesn't crash.
        var picked = new List<object>();
        for (var i = 0; i < request.MinTargets; i++)
        {
            object? choice = label switch
            {
                _ when label.Contains("player") || label.Contains("any target")
                    => PickPlayerTarget(ctx, opponent, preferSelf),
                _ when label.Contains("creature")
                    => PickCreatureTarget(ctx, preferSelf),
                _ when label.Contains("permanent")
                    => PickPermanentTarget(ctx, preferSelf),
                _ when label.Contains("spell")
                    => ctx.Stack.Top,
                _ => opponent,
            };
            // #3667 — only a legal target: the top of the stack is not a
            // spell when it is an ability, and a "mana value 2" rider is not
            // in the label sniff.
            choice = TargetPoolDefaults.WithinPool(choice, request, picked, ctx.Self);
            if (choice != null) picked.Add(choice);
        }
        return Task.FromResult<IReadOnlyList<object>>(picked);
    }

    // ----- target-selection helpers -----

    /// <summary>Heuristic: rank candidates so high-impact picks come first.
    /// Removal/burn defaults to opponent's biggest threat. Buff defaults to
    /// caster's best attacker. Players: lethal-face when opponent low, else
    /// damage opponent.</summary>
    private static IEnumerable<object> RankCandidates(
        IReadOnlyList<object> candidates, GameContext ctx, Player? opponent,
        bool preferSelf, string label, BotIntent intent = BotIntent.None)
    {
        var self = ctx.Self;
        return candidates.OrderByDescending(c => Score(c, self, opponent, preferSelf, label, intent));
    }

    private static int Score(object candidate, Player self, Player? opponent, bool preferSelf, string label, BotIntent intent = BotIntent.None)
    {
        switch (candidate)
        {
            case Player p:
                if (preferSelf)
                {
                    // Self-favoring effect (Heal, Draw-to-target-player, etc.) —
                    // self beats opponent regardless of life total.
                    return ReferenceEquals(p, self) ? 1000 : 0;
                }
                // Adversarial effect (Burn/Removal-on-player) — pick the
                // closest-to-lethal opponent. Lower life = higher score.
                // At a table the biggest threat that is offered: it first, then
                // the others still in the game ahead of the bot itself.
                if (ReferenceEquals(p, opponent)) return 1000 - p.LifeTotal;
                if (ReferenceEquals(p, self) || p.HasLost) return 0;
                return (int)Math.Min(500, OpponentThreat.Score(self, p) / 4);

            case Permanent c when c.IsEffectivelyCreature():
                var bigThreat = c.GetEffectivePower() * 10 + c.GetEffectiveToughness();
                if (Majik.Core.Combat.CombatAbilities.HasFlying(c)) bigThreat += 5;
                if (Majik.Core.Combat.CombatAbilities.HasTrample(c)) bigThreat += 5;
                if (Majik.Core.Combat.CombatAbilities.HasLifelink(c)) bigThreat += 8;
                if (Majik.Core.Combat.CombatAbilities.HasDeathtouch(c)) bigThreat += 3;
                // Intent-aware bumps. Removal+Burn double down on raw power so
                // the biggest opposing threat ranks highest. Pump+CombatTrick
                // prefer our attackers (power) over flat board stats.
                if (intent.HasAny(BotIntent.Removal | BotIntent.Burn))
                {
                    bigThreat += c.GetEffectivePower() * 5;                         // emphasise power
                }
                if (intent.HasAny(BotIntent.Buff | BotIntent.CombatTrick))
                {
                    bigThreat += c.GetEffectivePower() * 3;                         // bias toward existing attackers
                }
                // For removal: opponent's biggest is BEST; ours is WORST.
                // For buff: ours is BEST; opponent's is WORST.
                var ownership = ReferenceEquals(c.Controller, self) ? 1 : -1;
                return preferSelf ? bigThreat * ownership : bigThreat * -ownership;

            // Stack-resident spell. Counter intent ranks by mana value: the
            // expensive bomb is the one worth answering. (ISpell.SourceCard
            // gives us the mana cost; ManaCost.Parse handles nulls.)
            case Majik.Core.Spells.ISpell spell when intent.HasAny(BotIntent.Counter):
                var src = spell.Card;
                var spellCmc = src != null
                    ? ValueObjects.ManaCost.Parse(src.ManaCost ?? "").TotalValue
                    : 0;
                // #4299 / CR 701.5b: countering one that can't be countered does nothing.
                if (!TargetPoolDefaults.IsCounterable(spell)) return -100;
                // Always positive — we WANT to counter the biggest spell.
                return 100 + spellCmc * 10;

            case Cards.ICard card:
                // Generic non-creature permanent / card target. Score by
                // mana value as a "spend" proxy — bigger mana value = more
                // valuable target. Ownership flip same as creature.
                var cmc = ValueObjects.ManaCost.Parse(card.ManaCost ?? "").TotalValue;
                // Bounce / Discard / Mill: opponent's most-expensive card is best.
                if (intent.HasAny(BotIntent.Bounce | BotIntent.Discard | BotIntent.Mill))
                {
                    var oppOwned = ReferenceEquals(card.Controller, self) ? -1 : 1;
                    return cmc * oppOwned * 5;
                }
                var own = ReferenceEquals(card.Controller, self) ? 1 : -1;
                return preferSelf ? cmc * own : cmc * -own;

            default:
                return 0;
        }
    }

    private static bool LabelIsBuff(string label) =>
        label.Contains("you control")
        || label.Contains(" yours")
        || label.Contains("gains")
        || label.Contains("gain life")
        || label.Contains("draws")
        || label.Contains("you own");

    private static object? PickPlayerTarget(GameContext ctx, Player? opponent, bool preferSelf)
        => preferSelf ? (object?)ctx.Self : opponent;

    // The biggest threat's permanent first; the next opponent's when it has none.
    private static IEnumerable<Player> TargetSide(GameContext ctx, bool preferSelf) =>
        preferSelf ? [ctx.Self] : OpponentThreat.Rank(ctx, ctx.Self).Select(r => r.Opponent);

    private static object? PickCreatureTarget(GameContext ctx, bool preferSelf) =>
        TargetSide(ctx, preferSelf)
            .SelectMany(p => p.Zones.Battlefield.GetCards().Creatures()
                .OrderByDescending(c => c.GetEffectivePower() * 10 + c.GetEffectiveToughness()))
            .FirstOrDefault();

    private static object? PickPermanentTarget(GameContext ctx, bool preferSelf) =>
        TargetSide(ctx, preferSelf)
            .SelectMany(p => p.Zones.Battlefield.GetCards()
                .OrderByDescending(c => ValueObjects.ManaCost.Parse(c.ManaCost ?? "").TotalValue))
            .FirstOrDefault();

    /// <summary>Pick X = the largest value affordable from untapped mana
    /// after subtracting the printed non-X cost. Caps at 10 to avoid
    /// pathological "20-mana Hydroid Krasis on turn 6" type slow-thinking;
    /// the engine still validates legality.
    ///
    /// When the bot can lethal-face by spending more (e.g. Devil's Play
    /// {X}{R}: deals X damage to any target), pick the opponent's life
    /// total when that's >= 1 and we can pay it.</summary>
    public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
    {
        if (ctx.SuggestedActivationX is { } x) return Task.FromResult(x);
        var untapped = ctx.Self.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            .Where(p => !p.IsTapped)
            // CR 305.6 — null layers ⇒ printed-abilities fallback; same
            // rationale as CanAffordWithReserve.
            .Where(p => HasActivatableManaAbility(p, Majik.Core.Mana.ManaSpendContext.ForProspectiveCast(source, ctx.Self)))
            .Count();
        // Subtract the EFFECTIVE non-X portion of the cost — the engine has
        // already required the (reduced) non-X cost paid; X mana sits on top.
        // CR 117.7 / 601.2f — a cost-reduction static (Goblin Electromancer,
        // affinity, Domain, …) lowers the generic portion of the spell's
        // non-X cost, leaving MORE mana for {X}. Mirror the cast pipeline's
        // CostReduction.GetEffectiveCost (the same layer SpellCastFlow pays
        // with) so the affordable-X math accounts for those reducers; using
        // the raw printed cost here makes the bot under-spend on X whenever a
        // reducer is in play. The {X} pip itself contributes 0 to TotalValue,
        // so the reduced TotalValue is exactly the non-X mana the bot must
        // hold back before sinking the rest into X.
        // CR 601.2f — the same single calculation the cast pays, for the way
        // of casting the bot proposed (an alternative cost when it chose one).
        // A spell whose definition reads no X (#4000) gains nothing from X.
        if (ctx.SpellDefinitions?.Invoke(source, ctx.Self) is { HasVariableX: false }
            && (CurrentTypes.HasType(source, Majik.Core.Cards.Types.CardType.Instant) || CurrentTypes.HasType(source, Majik.Core.Cards.Types.CardType.Sorcery)))
            return Task.FromResult(0);
        var alternative = _lastProposed == source.InstanceId ? _lastProposedAlternative : null;
        // The largest X whose TOTAL (X added, then every tax, reduction and
        // minimum such as Trinisphere) the untapped sources cover: the same
        // function the client's bot uses.
        var available = Majik.Core.Costs.CostReduction.LargestAffordableX(
            source, ctx.Self, ctx.AllPlayers, total => total.CheapestTotal <= untapped, upTo: untapped, alternative) ?? 0;

        // Lethal-face heuristic: if there's an opponent at low life and the
        // card likely deals X damage, aim for exact-lethal.
        foreach (var (opp, _) in OpponentThreat.Rank(ctx, ctx.Self))
        {
            if (opp.LifeTotal > 0 && opp.LifeTotal <= available
                && Majik.Core.Costs.CostReduction.IsXAllowed(source, ctx.Self, opp.LifeTotal, alternative))
            {
                return Task.FromResult(opp.LifeTotal);
            }
        }

        // Otherwise just spend everything we have on X (within sanity cap).
        return Task.FromResult(Majik.Core.Costs.CostReduction.LargestAffordableX(
            source, ctx.Self, ctx.AllPlayers, total => total.CheapestTotal <= untapped,
            upTo: Math.Min(untapped, 10), alternative) ?? 0);
    }

    /// <summary>Modal-spell mode pick. Without per-card semantics, score
    /// each mode label by simple keyword sniffing:
    ///   + damage / destroy / counter — high value when opponent has board
    ///   + draw / scry / search       — always useful (utility)
    ///   + gain life / prevent        — value when our life is low
    ///   + create / put — board-build, valuable when our board is light
    /// Highest-scored index wins. Tie-break: first.</summary>
    /// <summary>CR 700.2 — multi-mode pick: see <see cref="BotModeChoice"/>.</summary>
    public async Task<IReadOnlyList<int>> ChooseModesAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => BotModeChoice.FromBestMode(
            await ChooseModeAsync(ctx, modes, modeIntents, ct).ConfigureAwait(false), modes.Count, minModes);

    /// <summary>CR 601.2c / 700.2 (#3900) - only the modes the engine offers.</summary>
    public async Task<int> ChooseModeAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
    {
        var offered = BotModeChoice.Choosable(modes.Count, unavailableReasons);
        if (offered.Count == 0 || offered.Count == modes.Count)
            return await ChooseModeAsync(ctx, modes, modeIntents, ct).ConfigureAwait(false);
        var best = await ChooseModeAsync(
            ctx, offered.Select(i => modes[i]).ToList(), SubIntents(modeIntents, offered), ct).ConfigureAwait(false);
        return offered[Math.Clamp(best, 0, offered.Count - 1)];
    }

    public async Task<IReadOnlyList<int>> ChooseModesAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
    {
        var offered = BotModeChoice.Choosable(modes.Count, unavailableReasons);
        if (offered.Count == 0 || offered.Count == modes.Count)
            return await ChooseModesAsync(ctx, modes, minModes, maxModes, modeIntents, ct).ConfigureAwait(false);
        var best = await ChooseModeAsync(
            ctx, offered.Select(i => modes[i]).ToList(), SubIntents(modeIntents, offered), ct).ConfigureAwait(false);
        return BotModeChoice.FromOffered(best, offered, modes.Count, minModes);
    }

    private static IReadOnlyList<BotIntent>? SubIntents(IReadOnlyList<BotIntent>? intents, IReadOnlyList<int> offered)
        => intents is null || intents.Count == 0
            ? intents
            : offered.Select(i => i < intents.Count ? intents[i] : BotIntent.None).ToList();

    public Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
    {
        if (modes.Count == 0) return Task.FromResult(0);

        // Intent-aware path: when the bound SpellDefinition carried a
        // ModeIntents list parallel to modes, score by intent flags
        // against the live board / life state. The list may be shorter
        // than modes when a clause didn't bind to any known template —
        // we fall back to legacy label sniffing for those entries.
        var intents = modeIntents;
        var allIntentsNone = intents == null
            || intents.Count == 0
            || intents.All(i => i == BotIntent.None);
        if (allIntentsNone)
        {
            return Task.FromResult(LegacyChooseMode(ctx, modes));
        }

        var oppHasCreature = OpponentThreat.Others(ctx, ctx.Self)
            .Any(o => o.Zones.Battlefield.GetCards().Creatures().Any());
        var ourCreatureCount = ctx.Self.Zones.Battlefield.GetCards()
            .Creatures().Count();
        var ourLifeLow = ctx.Self.LifeTotal <= 8;
        // A counter mode needs an opposing spell to aim at (CR 601.2c): with
        // only abilities or its own spells on the stack it has no target.
        var opposingSpell = ctx.Stack?.GetAll().OfType<Majik.Core.Spells.ISpell>()
            .Any(s => !ReferenceEquals(s.Controller, ctx.Self) && TargetPoolDefaults.IsCounterable(s)) == true;

        var bestIdx = 0;
        var bestScore = int.MinValue;
        for (var i = 0; i < modes.Count; i++)
        {
            var intent = i < intents!.Count ? intents[i] : BotIntent.None;
            int score;
            if (intent == BotIntent.None)
            {
                // Per-mode fallback: this clause didn't classify; reuse
                // the legacy label-sniff score so the bot still has
                // signal even when neighboring modes are intent-tagged.
                score = LegacyScoreLabel(modes[i], oppHasCreature, ourCreatureCount, ourLifeLow);
            }
            else
            {
                score = ScoreIntentForState(intent, oppHasCreature, ourCreatureCount, ourLifeLow);
                if (intent == BotIntent.Counter && !opposingSpell) score -= 1000;
            }
            // Tiny bias toward earlier modes to break ties (printed order
            // often represents "default" choice).
            score += (modes.Count - i);
            if (score > bestScore) { bestScore = score; bestIdx = i; }
        }
        return Task.FromResult(bestIdx);
    }

    private int LegacyChooseMode(GameContext ctx, IReadOnlyList<string> modes)
    {
        var oppHasCreature = OpponentThreat.Others(ctx, ctx.Self)
            .Any(o => o.Zones.Battlefield.GetCards().Creatures().Any());
        var ourCreatureCount = ctx.Self.Zones.Battlefield.GetCards()
            .Creatures().Count();
        var ourLifeLow = ctx.Self.LifeTotal <= 8;

        var bestIdx = 0;
        var bestScore = int.MinValue;
        for (var i = 0; i < modes.Count; i++)
        {
            var score = LegacyScoreLabel(modes[i], oppHasCreature, ourCreatureCount, ourLifeLow);
            score += (modes.Count - i);
            if (score > bestScore) { bestScore = score; bestIdx = i; }
        }
        return bestIdx;
    }

    private static int LegacyScoreLabel(
        string mode, bool oppHasCreature, int ourCreatureCount, bool ourLifeLow)
    {
        var label = mode.ToLowerInvariant();
        var score = 0;
        if (oppHasCreature && (label.Contains("destroy")
            || label.Contains("damage") || label.Contains("exile target creature")
            || label.Contains("return target creature"))) score += 30;
        if (label.Contains("counter")) score += oppHasCreature ? 20 : 10;
        if (label.Contains("draw") || label.Contains("scry")) score += 15;
        if (label.Contains("search")) score += 12;
        if (ourLifeLow && (label.Contains("gain") && label.Contains("life")
            || label.Contains("prevent"))) score += 25;
        if (ourCreatureCount < 2 && (label.Contains("create")
            || label.Contains("put") && label.Contains("counter"))) score += 18;
        return score;
    }

    private static int ScoreIntentForState(
        BotIntent intent, bool oppHasCreature, int ourCreatureCount, bool ourLifeLow)
    {
        var score = 0;
        if (intent.HasAny(BotIntent.Removal | BotIntent.Burn | BotIntent.Bounce) && oppHasCreature) score += 30;
        if (intent.HasAny(BotIntent.Counter)) score += oppHasCreature ? 20 : 10;
        if (intent.HasAny(BotIntent.Wrath)) score += oppHasCreature ? 35 : -10;
        if (intent.HasAny(BotIntent.Draw | BotIntent.Cantrip)) score += 15;
        if (intent.HasAny(BotIntent.Tutor)) score += 12;
        if (intent.HasAny(BotIntent.Heal) && ourLifeLow) score += 25;
        if (intent.HasAny(BotIntent.Token) && ourCreatureCount < 2) score += 18;
        if (intent.HasAny(BotIntent.Ramp)) score += 10;
        if (intent.HasAny(BotIntent.Reanimate)) score += 12;
        return score;
    }

    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ITriggeredAbility>>(mine.ToList());

    /// <summary>
    /// CR 106.4 / 601.2g — pick sources under the spend the payment uses: the
    /// spell being cast, or the ability whose cost this is. Delighted
    /// Halfling's coloured mana pays only a legendary spell, so it is not
    /// picked for any other (#3673). No pick: the engine's proposal; an answer
    /// that cannot pay is withdrawn (<see cref="Majik.Core.Payments.PaymentRequest.OrBackOut"/>).
    /// </summary>
    public Task<Majik.Core.Payments.PaymentAnswer> ChoosePaymentAsync(
        GameContext ctx, Majik.Core.Payments.PaymentRequest request, CancellationToken ct = default)
    {
        var sources = TryPickManaSources(ctx.Self, request.Mana, request.Cost.Spend);
        return Task.FromResult(request.OrBackOut(sources is { Count: > 0 }
            ? request.AnswerFrom(sources)
            : Majik.Core.Payments.PaymentAnswer.Proposed));
    }

    public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackersAll, CancellationToken ct = default)
    {
        // Combat reads current types: a crewed Vehicle or an animated artifact
        // is weighed like any creature (CR 301.7, 613.1d). An animated land is
        // kept apart (it has no mana value the trade math keys off) and goes
        // through the simple tail at the end.
        var eligibleAttackers = eligibleAttackersAll
            .Where(p => !CurrentTypes.HasType(p, CardType.Land) && p.IsEffectivelyCreature())
            .ToList();
        var animatedLandAttackers = eligibleAttackersAll
            .Where(p => CurrentTypes.HasType(p, CardType.Land) && p.IsEffectivelyCreature())
            .ToList();
        // CR 508.1b, 802.3 — each attacker is declared against one of its own
        // legal defenders. The one the board is weighed against is the biggest
        // threat that can be attacked; the product's bot (Majik.Bot) spreads
        // its attackers over the table.
        var request = ctx.AttackDeclaration ?? new Majik.Core.Combat.AttackRequest(
            ctx.Self, eligibleAttackersAll, ctx.AllPlayers, null, Majik.Core.Combat.AttackRestrictionRegistryProvider.Current);
        var attackable = request.Defenders;
        var targets = OpponentThreat.Rank(ctx, ctx.Self)
            .Where(r => attackable.Contains(r.Opponent))
            .ToList();
        if (targets.Count == 0)
            return Task.FromResult(CombatPlan.None);
        var defender = targets[0].Opponent;
        object AimOf(Permanent attacker)
        {
            var legal = request.DefendersFor(attacker);
            return legal.Count == 0 || legal.Contains(defender) ? defender : legal[0];
        }
        var defenderCreatures = defender.Zones.Battlefield.GetCards()
            .Creatures().Where(c => !c.IsTapped).ToList();
        var ourBattlefield = ctx.Self.Zones.Battlefield.GetCards()
            .Creatures().ToList();

        // 1) Lethal this turn? Total attack power vs defender life. If we
        //    can kill them now (assuming worst-case blocks absorb just
        //    enough to keep them alive), swing with everything — race won.
        var totalAttackPower = eligibleAttackers.Sum(c => EffectivePower(c))
            + animatedLandAttackers.Sum(p => p.CombatDamagePower());
        var reach = totalAttackPower >= defender.LifeTotal;

        // 2) Are we under threat of lethal next turn? Sum opp's untapped
        //    power against our life (worst case: they untap + attack with
        //    everything next turn). When true, we want defenders home.
        var oppThreat = defender.Zones.Battlefield.GetCards()
            .Creatures().Sum(c => c.CombatDamagePower());
        var threatenedNextTurn = oppThreat >= ctx.Self.LifeTotal;

        // 2a) Two-ply race lookahead. We can deal `totalAttackPower` this
        //     turn + same again on our next turn (back-of-envelope; ignores
        //     blocked attackers that die this turn). When 2× our reach >=
        //     opp's life AND opp's race-back (their 2× threat) < our life,
        //     we WIN the race even though it looks tight. Override the
        //     hold-back gate and swing with everything — race math beats
        //     defensive caution.
        var ourTwoTurnDamage = totalAttackPower * 2;
        var oppTwoTurnDamage = oppThreat * 2;
        var raceWonLookahead = ourTwoTurnDamage >= defender.LifeTotal
            && oppTwoTurnDamage < ctx.Self.LifeTotal;

        // 3) Compute the set of attackers to hold back as blockers when
        //    threatened. Greedy: pick the smallest set whose collective
        //    toughness can survive opp's biggest attackers. If not
        //    threatened, hold back nothing.
        var holdBack = new HashSet<Permanent>();
        if (threatenedNextTurn && !reach && !raceWonLookahead)
        {
            // Need at least one blocker per opp attacker that we can't
            // afford to let through. Greedy: pair our biggest survivors
            // with their biggest attackers.
            var theirAttackersBySize = defenderCreatures
                .OrderByDescending(c => c.GetEffectivePower()).ToList();
            var ourSurvivorsBySize = eligibleAttackers
                .Concat(ourBattlefield.Where(c => c.IsTapped))
                .Distinct()
                .OrderByDescending(c => c.GetEffectiveToughness())
                .ToList();
            foreach (var oppAtk in theirAttackersBySize)
            {
                var blocker = ourSurvivorsBySize
                    .Where(c => !holdBack.Contains(c))
                    .Where(c => !c.IsTapped) // tapped already can't block
                    .FirstOrDefault(c => c.GetEffectiveToughness() > oppAtk.GetEffectivePower());
                if (blocker != null) holdBack.Add(blocker);
            }
        }

        var attacks = new List<AttackerDeclaration>();
        foreach (var atk in eligibleAttackers)
        {
            if (holdBack.Contains(atk)) continue;

            // Suicidal-attack guard: if every defender creature can
            // profitably kill the attacker (and attacker doesn't trade or
            // race), skip. Reach (lethal this turn) overrides. Two-ply
            // race-won also overrides — committing to the race is more
            // valuable than the trade we'd avoid.
            if (!reach && !raceWonLookahead && IsSuicidalAttack(atk, defenderCreatures)) continue;

            attacks.Add(new AttackerDeclaration(atk, AimOf(atk)));
        }

        // Swing animated manlands. They cost no card to lose (a tapped land), so attack with
        // them when we have lethal reach OR we're not defensively holding back
        // (not threatened next turn). A conservative posture that avoids
        // throwing a manland into a strictly-losing block when we need to keep
        // mana up — but it still pressures the opponent on open boards.
        if (reach || !threatenedNextTurn || raceWonLookahead)
        {
            foreach (var land in animatedLandAttackers)
            {
                attacks.Add(new AttackerDeclaration(land, AimOf(land)));
            }
        }

        // CR 508.1 — settle the rules on the whole declaration ("can't attack
        // alone", "attacks each combat if able") the engine's way.
        var plan = new CombatPlan(attacks);
        return Task.FromResult(request.Check(plan) is null ? plan : request.Repair(plan));
    }

    private static int EffectivePower(Permanent c)
    {
        var p = c.CombatDamagePower();
        if (Majik.Core.Combat.CombatAbilities.HasDoubleStrike(c)) p *= 2;
        return p;
    }

    /// <summary>True when EVERY untapped opposing creature can profitably
    /// block this attacker (kill it without dying). Reach honored (defender
    /// flier counts as a potential blocker for our flier).</summary>
    private static bool IsSuicidalAttack(Permanent atk, IReadOnlyList<Permanent> defenders)
    {
        if (defenders.Count == 0) return false;
        // Unblockable shortcut: flying with no flying/reach defenders.
        var hasFlying = Majik.Core.Combat.CombatAbilities.HasFlying(atk);
        if (hasFlying)
        {
            var blockers = defenders.Where(d =>
                Majik.Core.Combat.CombatAbilities.HasFlying(d)
                || Majik.Core.Combat.CombatAbilities.HasReach(d)).ToList();
            if (blockers.Count == 0) return false;
            return blockers.All(b => DefenderWinsTrade(atk, b));
        }
        return defenders.All(b => DefenderWinsTrade(atk, b));
    }

    private static bool DefenderWinsTrade(Permanent atk, Permanent blocker)
    {
        // Defender "wins": blocker survives AND kills attacker.
        var atkDt = Majik.Core.Combat.CombatAbilities.HasDeathtouch(atk);
        var bDt = Majik.Core.Combat.CombatAbilities.HasDeathtouch(blocker);
        var atkKillsBlocker = atkDt || atk.GetEffectivePower() >= blocker.GetEffectiveToughness();
        var blockerKillsAtk = bDt ? blocker.GetEffectivePower() > 0 : blocker.GetEffectivePower() >= atk.GetEffectiveToughness();
        return blockerKillsAtk && !atkKillsBlocker;
    }

    public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackersAll, IReadOnlyList<Permanent> eligibleBlockersAll, CancellationToken ct = default)
    {
        // Every attacking creature is blocked on its merits, whatever it was
        // before it became one. An animated land is not chosen as a blocker.
        var attackers = attackersAll.Where(p => p.IsEffectivelyCreature()).ToList();
        var assignments = new List<BlockerDeclaration>();
        var available = eligibleBlockersAll.Where(p => !CurrentTypes.HasType(p, CardType.Land) && p.IsEffectivelyCreature()).ToList();

        // Sort attackers biggest-threat-first so best blockers get used on
        // the most dangerous creatures. Trample + lifelink + raw power
        // weighted into the threat score; ties broken by mana value
        // (proxy for "what the spend is").
        var sorted = attackers
            .OrderByDescending(a => ThreatScore(a))
            .ThenByDescending(a => Cmc(a))
            .ToList();

        var incomingDamage = attackers.Sum(a => a.CombatDamagePower());
        var lethalIncoming = incomingDamage >= ctx.Self.LifeTotal;

        foreach (var atk in sorted)
        {
            var atkFirstStrike = Majik.Core.Combat.CombatAbilities.HasFirstStrike(atk)
                                  || Majik.Core.Combat.CombatAbilities.HasDoubleStrike(atk);
            var atkTrample = Majik.Core.Combat.CombatAbilities.HasTrample(atk);
            var atkDeathtouch = Majik.Core.Combat.CombatAbilities.HasDeathtouch(atk);
            var atkMenace = Majik.Core.Combat.CombatAbilities.HasMenace(atk)
                || Majik.Core.Combat.CombatDeclarationRules.MinBlockers(atk) > 1;

            // CR 509.1b — only creatures that may legally block this attacker
            // (flying and reach, protection, "can't be blocked" effects, …).
            var able = available.Where(b => Majik.Core.Combat.BlockLegality.CanBlock(b, atk, out _)).ToList();

            // 1. Deathtouch blocker (any toughness ≥ 1) profitably kills any
            //    attacker, except when first-strike would kill the blocker
            //    before its damage applies.
            var dtBlocker = able
                .Where(b => Majik.Core.Combat.CombatAbilities.HasDeathtouch(b))
                .Where(b => !atkFirstStrike
                    || Majik.Core.Combat.CombatAbilities.HasFirstStrike(b)
                    || b.GetEffectiveToughness() > atk.GetEffectivePower())
                .OrderBy(b => Cmc(b))            // sacrifice cheapest deathtoucher
                .FirstOrDefault();

            // 2. Safe block that ALSO kills attacker — survives + kills.
            //    First-strike asymmetry: attacker FS without our FS kills
            //    blocker before its damage applies (blocker doesn't kill).
            var safeKill = able
                .Where(b => CanSurvive(b, atk, atkFirstStrike) && CanKill(b, atk, atkDeathtouch))
                .OrderBy(b => b.GetEffectivePower())            // preserve bigger blockers
                .FirstOrDefault();

            // Prefer deathtouch when both options exist and trade-cost is
            // similar (deathtoucher is usually the cheaper sacrifice).
            var preferDt = dtBlocker != null && (safeKill == null || Cmc(dtBlocker) < Cmc(safeKill));
            if (atkMenace) preferDt = false;      // menace requires 2 blockers

            if (preferDt)
            {
                assignments.Add(new BlockerDeclaration(dtBlocker!, atk));
                available.Remove(dtBlocker!);
                continue;
            }
            if (safeKill != null && !atkMenace)
            {
                assignments.Add(new BlockerDeclaration(safeKill, atk));
                available.Remove(safeKill);
                continue;
            }

            // 3. Profitable trade — both die, attacker's CMC ≥ blocker's.
            var trade = able
                .Where(b => CanKill(b, atk, atkDeathtouch) && !CanSurvive(b, atk, atkFirstStrike))
                .Where(b => Cmc(atk) >= Cmc(b))
                .OrderBy(b => Cmc(b))
                .FirstOrDefault();
            if (trade != null && !atkMenace)
            {
                assignments.Add(new BlockerDeclaration(trade, atk));
                available.Remove(trade);
                continue;
            }

            // 4. Multi-blocker gang kill — pile two or more blockers if
            //    combined power kills attacker AND it's a profitable trade
            //    (we trade ≤ attacker's CMC worth of creatures). Mandatory
            //    when attacker has menace (CR 702.110a — needs ≥ 2).
            var gangSize = Math.Max(2, Majik.Core.Combat.CombatDeclarationRules.MinBlockers(atk));
            var gang = PickGangBlock(able, atk, atkFirstStrike, atkDeathtouch, gangSize, ctx.Self.LifeTotal, incomingDamage);
            if (gang != null && (atkMenace || ShouldGang(atk, gang, atkTrample, lethalIncoming)))
            {
                foreach (var b in gang)
                {
                    assignments.Add(new BlockerDeclaration(b, atk));
                    available.Remove(b);
                }
                if (atkTrample)
                {
                    // Trample still deals leftover, but reduce by gang toughness.
                    incomingDamage -= Math.Min(atk.CombatDamagePower(), gang.Sum(b => b.GetEffectiveToughness()));
                }
                else
                {
                    incomingDamage -= atk.CombatDamagePower();
                }
                lethalIncoming = incomingDamage >= ctx.Self.LifeTotal;
                continue;
            }

            // 5. Safe-but-doesn't-kill — smallest tough that survives.
            var safe = able
                .Where(b => CanSurvive(b, atk, atkFirstStrike))
                .OrderBy(b => b.GetEffectiveToughness())
                .FirstOrDefault();
            if (safe != null && !atkMenace)
            {
                assignments.Add(new BlockerDeclaration(safe, atk));
                available.Remove(safe);
                continue;
            }

            // 6. Chump — blocker dies, attacker lives. Only when otherwise
            //    lethal this combat step.
            if (lethalIncoming && !atkMenace)
            {
                var chump = able
                    .OrderBy(b => Cmc(b))
                    .FirstOrDefault();
                if (chump != null)
                {
                    assignments.Add(new BlockerDeclaration(chump, atk));
                    available.Remove(chump);
                    incomingDamage -= atkTrample ? Math.Max(0, atk.CombatDamagePower() - chump.GetEffectiveToughness()) : atk.CombatDamagePower();
                    lethalIncoming = incomingDamage >= ctx.Self.LifeTotal;
                    continue;
                }
            }
        }

        // CR 509.1b / 509.1c — the per-attacker picks above don't weigh the
        // rules on the whole declaration ("must be blocked by all able",
        // "can't block alone"); settle them the engine's way.
        var plan = new BlockPlan(assignments);
        var request = ctx.BlockDeclaration
            ?? new Majik.Core.Combat.BlockRequest(ctx.Self, attackersAll, eligibleBlockersAll);
        return Task.FromResult(request.Check(plan) is null ? plan : request.Repair(plan));
    }

    // ----- combat-block helpers -----

    /// <summary>Effective threat used to prioritise blocking order. Power is
    /// the dominant axis; trample + lifelink scale up to reflect the urgency
    /// of stopping them.</summary>
    private static int ThreatScore(Permanent c)
    {
        var p = c.GetEffectivePower();
        var score = p;
        if (Majik.Core.Combat.CombatAbilities.HasTrample(c)) score += 2;
        if (Majik.Core.Combat.CombatAbilities.HasLifelink(c)) score += 2;
        if (Majik.Core.Combat.CombatAbilities.HasDoubleStrike(c)) score += p;
        if (Majik.Core.Combat.CombatAbilities.HasDeathtouch(c)) score += 1;
        return score;
    }

    private static int Cmc(Permanent c) => ManaCost.Parse(c.ManaCost ?? "").TotalValue;

    /// <summary>True when blocker survives combat damage. Honors first-strike
    /// asymmetry: if attacker first-strikes and blocker doesn't, attacker
    /// damage applies before blocker can return fire — blocker dies unless
    /// its toughness exceeds attacker's power, since it dies before its own
    /// damage step. (Indestructible short-circuits this.)</summary>
    private static bool CanSurvive(Permanent blocker, Permanent attacker, bool attackerFirstStrike)
    {
        if (Majik.Core.Combat.CombatAbilities.HasIndestructible(blocker)) return true;
        var atkLethal = Majik.Core.Combat.CombatAbilities.HasDeathtouch(attacker)
                        || attacker.GetEffectivePower() >= blocker.GetEffectiveToughness();
        if (attackerFirstStrike
            && !Majik.Core.Combat.CombatAbilities.HasFirstStrike(blocker)
            && !Majik.Core.Combat.CombatAbilities.HasDoubleStrike(blocker)
            && atkLethal)
        {
            return false;
        }
        return blocker.GetEffectiveToughness() > attacker.GetEffectivePower()
            && !Majik.Core.Combat.CombatAbilities.HasDeathtouch(attacker);
    }

    /// <summary>True when blocker's damage step kills attacker. Deathtouch
    /// shortcuts to any non-zero damage. First-strike asymmetry: if attacker
    /// first-strikes and blocker doesn't, attacker's FS damage step happens
    /// first; if it would kill the blocker, the blocker never reaches the
    /// regular damage step and can't deal damage at all.</summary>
    private static bool CanKill(Permanent blocker, Permanent attacker, bool attackerDeathtouch)
    {
        if (Majik.Core.Combat.CombatAbilities.HasIndestructible(attacker)) return false;

        var atkFirstStrike = Majik.Core.Combat.CombatAbilities.HasFirstStrike(attacker)
                              || Majik.Core.Combat.CombatAbilities.HasDoubleStrike(attacker);
        var blockerFirstStrike = Majik.Core.Combat.CombatAbilities.HasFirstStrike(blocker)
                                  || Majik.Core.Combat.CombatAbilities.HasDoubleStrike(blocker);
        if (atkFirstStrike && !blockerFirstStrike)
        {
            // Attacker damages blocker first; if lethal, blocker never deals damage.
            var atkDealsLethal = attackerDeathtouch || attacker.GetEffectivePower() >= blocker.GetEffectiveToughness();
            if (atkDealsLethal && !Majik.Core.Combat.CombatAbilities.HasIndestructible(blocker)) return false;
        }

        if (Majik.Core.Combat.CombatAbilities.HasDeathtouch(blocker) && blocker.GetEffectivePower() > 0) return true;
        return blocker.GetEffectivePower() >= attacker.GetEffectiveToughness();
    }

    /// <summary>Picks the smallest set of blockers whose combined power kills
    /// the attacker. Returns null when no legal gang exists.</summary>
    private static List<Permanent>? PickGangBlock(
        List<Permanent> available, Permanent atk,
        bool atkFirstStrike, bool atkDeathtouch,
        int minSize, int defenderLife, int incomingDamage)
    {
        var pool = available
            .OrderBy(b => Cmc(b))       // cheapest first — minimise loss
            .ThenBy(b => b.GetEffectivePower())
            .ToList();
        if (pool.Count < minSize) return null;

        // Deathtouch on attacker means ANY damage from attacker kills its
        // blocker. So all gang blockers die regardless of their toughness.
        // Greedy: take smallest blockers whose combined power ≥ attacker
        // toughness.
        var picked = new List<Permanent>();
        var combinedPower = 0;
        foreach (var b in pool)
        {
            picked.Add(b);
            combinedPower += b.CombatDamagePower();
            if (combinedPower >= atk.GetEffectiveToughness() && picked.Count >= minSize) break;
        }
        return combinedPower >= atk.GetEffectiveToughness() && picked.Count >= minSize ? picked : null;
    }

    /// <summary>Gang-block is worth it if the lost blockers' combined CMC is
    /// less than the attacker's CMC, OR if we'd otherwise die.</summary>
    private static bool ShouldGang(Permanent atk, List<Permanent> gang, bool atkTrample, bool lethalIncoming)
    {
        if (lethalIncoming) return true;
        if (atkTrample) return false;     // trample punishes gang-blocks
        var gangCmc = gang.Sum(b => Cmc(b));
        return gangCmc <= Cmc(atk);
    }

    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
    {
        // Heuristic: bottom the most expensive cards first.
        var sorted = hand.OrderByDescending(c =>
                Majik.Core.ValueObjects.ManaCost.Parse(c.ManaCost ?? "").TotalValue)
            .Take(countToBottom).ToList();
        return Task.FromResult<IReadOnlyList<ICard>>(sorted);
    }

    /// <summary>
    /// Default all-to-bottom. Future improvement: keep cards that combo with
    /// current hand / board state (e.g. curve-fillers, payoffs already in hand).
    /// For v1 this matches the pre-agent default in <c>OracleSpellBinder.ScryNSpell</c>.
    /// </summary>
    public Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => Task.FromResult(new ScryAction.ScryDecision(
            ToBottom: peeked.ToList(),
            TopOrder: Array.Empty<ICard>()));

    /// <summary>
    /// Default all-to-graveyard. Future improvement: keep cards needed on top
    /// (e.g. lands when mana-screwed). For v1 this matches the pre-agent default
    /// in <c>OracleSpellBinder.SurveilSelfSpell</c> and <c>UndergroundMortuaryFactory</c>.
    /// </summary>
    public Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => Task.FromResult(new SurveilAction.SurveilDecision(
            ToGraveyard: peeked.ToList(),
            TopOrder: Array.Empty<ICard>()));

    public Task<ICard?> ChooseLibraryPickAsync(
        GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, bool optional, CancellationToken ct = default)
        => Task.FromResult<ICard?>(candidates.Count > 0 ? candidates[0] : null);

    /// <summary>
    /// CR 701.15 — reveal-and-choose heuristic. Picks the highest-mana-
    /// value eligible card (biggest tempo / card-quality from the
    /// shipped reveal pile). Returns <see langword="null"/> when the
    /// eligible set is empty — works for both mandatory (no legal pick)
    /// and optional ("you may" decline) clauses. Aggressive accept is
    /// the right posture: every reveal-and-choose card in the audit
    /// (Malevolent Rumble, Impulse, See the Unwritten, Ancient
    /// Stirrings) is a card-advantage upgrade — declining squanders the
    /// effect.
    /// </summary>
    public Task<ICard?> ChooseFromRevealedAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible,
        bool optional,
        string label,
        CancellationToken ct = default)
    {
        if (eligible == null || eligible.Count == 0)
            return Task.FromResult<ICard?>(null);
        var pick = eligible
            .OrderByDescending(c => Majik.Core.ValueObjects.ManaCost.Parse(c.ManaCost ?? "").TotalValue)
            .First();
        return Task.FromResult<ICard?>(pick);
    }

    // PLAN 01 (Slice G) — the bespoke ChooseGiftRecipientAsync override is
    // gone. The gift recipient now flows through this agent's ChooseAsync as
    // an optional PickOne over the opponent pool; ChooseAsync already returns
    // the first candidate for a non-empty optional pick, preserving the bot's
    // most-aggressive "promise the gift to the first opponent" posture (every
    // printed Gift spell's upgrade clause dominates the small-token cost in
    // static evaluation — same posture as the Ascend / Spectacle prompts).

    /// <summary>
    /// Smarter Yes/No heuristics, intent-keyed. Upside intents always
    /// accept; downside intents always decline; CostToDecline accepts only
    /// when the cost looks affordable (heuristic: accept). CheatIntoPlay
    /// accepts (the spec is "you may put a big creature for free" which is
    /// almost never a mistake — same rationale as the bot's Sneak Attack
    /// posture). Falls back to the legacy auto-accept default for unknown
    /// intent.
    /// </summary>
    /// <summary>
    /// PLAN 01 (Slice C) — declarative choice sink. Routes Yes/No through
    /// this agent's intent-aware <see cref="ChooseYesNoAsync(string,BotIntent,CancellationToken)"/>
    /// policy; PickOne/PickN return the first candidate(s) (or decline when
    /// optional), matching the agent's first-pick posture on the bespoke
    /// methods that don't carry a richer heuristic.
    /// </summary>
    public Task<IReadOnlyList<object>> ChooseAsync(
        GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
    {
        var candidates = req.Candidates ?? Array.Empty<object>();
        // CR 603.12 / 701.21 — the policy shared with the client's bot.
        if (SacrificeTradePolicy.TryChoose(ctx, req, out var policyAnswer))
            return Task.FromResult(policyAnswer);
        // CR 701.34 — proliferate: the policy shared with the client's bot.
        if (ProliferatePolicy.TryChoose(req, out var proliferateAnswer))
            return Task.FromResult(proliferateAnswer);
        // What a tap cost taps: the policy shared by both bots.
        if (req.Legends is { } legends)
            return Task.FromResult(legends.RankedAnswer());
        if (TapCostPolicy.TryChoose(req, out var tapAnswer))
            return Task.FromResult(tapAnswer);
        // A card discarded as a cost: the policy shared by both bots.
        if (DiscardCostPolicy.TryChoose(req, out var discardAnswer))
            return Task.FromResult(discardAnswer);
        // Graveyard cards exiled as a cost: the policy shared by both bots.
        if (GraveyardExileCostPolicy.TryChoose(req, out var exileAnswer))
            return Task.FromResult(exileAnswer);
        // What pays part of a total cost (delve, improvise, convoke): the
        // policy shared by both bots.
        if (TotalCostPaymentPolicy.TryChoose(req, out var partAnswer))
            return Task.FromResult(partAnswer);
        // Which option of an "or" cost to pay: the policy shared by both bots.
        if (CostOptionPolicy.TryChoose(req, out var optionAnswer))
            return Task.FromResult(optionAnswer);
        // #3880 — a pick made for another player goes against them.
        if (PickForAnotherPlayer.TryChoose(req, out var againstThem))
            return Task.FromResult(againstThem);
        // #4784 — a choice of player at a table: the policy shared by both bots.
        if (OpponentThreat.TryChoosePlayers(ctx, req, out var playerAnswer))
            return Task.FromResult(playerAnswer);
        if (req.Kind == ChoiceKind.YesNo)
        {
            return YesNoAsync();

            async Task<IReadOnlyList<object>> YesNoAsync() =>
                await ChooseYesNoAsync(req.Description, req.Intent, ct).ConfigureAwait(false)
                    ? (candidates.Count > 0 ? new[] { candidates[0] } : new object[] { true })
                    : Array.Empty<object>();
        }
        // CR 514.1 — a discard of exactly N cards (the cleanup discard): the
        // same highest-mana-value posture as ChooseFromHandAsync's discard.
        if (req.Kind == ChoiceKind.PickN && req.Intent.HasAny(BotIntent.Discard)
            && candidates.Count > 0 && candidates.All(c => c is ICard))
        {
            IReadOnlyList<object> pitched = candidates.Cast<ICard>()
                .OrderByDescending(c => Majik.Core.ValueObjects.ManaCost.Parse(c.ManaCost ?? "").TotalValue)
                .Take(Math.Min(req.Min, candidates.Count))
                .Cast<object>().ToList();
            return Task.FromResult(pitched);
        }
        if (req.Optional && candidates.Count == 0)
            return Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
        var take = Math.Max(req.Min, candidates.Count > 0 ? 1 : 0);
        IReadOnlyList<object> picked = candidates.Take(Math.Min(take, candidates.Count)).ToList();
        return Task.FromResult(picked);
    }

    /// <summary>CR 118.3, 605.3a — a cost asked while a spell or ability
    /// resolves, answered on its merits (<see cref="PaymentOfferPolicy"/>).</summary>
    public Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
        => Task.FromResult(PaymentOfferPolicy.ShouldPay(offer));

    public Task<bool> ChooseYesNoAsync(
        string question,
        BotIntent intent,
        CancellationToken ct = default)
    {
        // Aggressive accept on net-upside intents (subsumes the default).
        if (intent.HasAny(BotIntent.CardAdvantage
                          | BotIntent.Buff
                          | BotIntent.Heal
                          | BotIntent.Tutor
                          | BotIntent.Draw
                          | BotIntent.Reanimate
                          | BotIntent.CheatIntoPlay
                          | BotIntent.Token
                          | BotIntent.Ramp))
        {
            return Task.FromResult(true);
        }
        // Hard decline on pure-downside intents.
        if (intent.HasAny(BotIntent.LoseLife | BotIntent.DiscardCost))
        {
            return Task.FromResult(false);
        }
        // CostToDecline ("unless you pay X") — pay only when the tax is
        // small (≤ 2 mana). The factory passes the relevant question
        // string through; richer cost-aware logic ships when the cost is
        // threaded into the prompt signature. v1 declines (i.e. doesn't
        // pay) → the active player takes the trigger's stated penalty.
        if (intent.HasAny(BotIntent.CostToDecline))
        {
            return Task.FromResult(false);
        }
        // Neutral / unclassified — accept (legacy auto-accept posture).
        return Task.FromResult(true);
    }

    /// <summary>
    /// Smarter hand-pick: for <see cref="BotIntent.Discard"/> the bot
    /// pitches the highest-CMC card (excess mana value, less playable
    /// late-game); for <see cref="BotIntent.CheatIntoPlay"/> the bot picks
    /// the highest-CMC creature in the candidate list (biggest cheat).
    /// For everything else falls back to the deterministic first-card
    /// pick of <see cref="BaselineAnswers"/>.
    /// </summary>
    public Task<ICard?> ChooseFromHandAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        bool optional,
        BotIntent intent,
        CancellationToken ct = default)
    {
        if (candidates == null || candidates.Count == 0)
            return Task.FromResult<ICard?>(null);

        if (intent.HasAny(BotIntent.Discard | BotIntent.DiscardCost))
        {
            // Pitch the highest-mana-value card — biggest excess MV that
            // we're least likely to cast organically next few turns.
            var pick = candidates
                .OrderByDescending(c => Majik.Core.ValueObjects.ManaCost.Parse(c.ManaCost ?? "").TotalValue)
                .First();
            return Task.FromResult<ICard?>(pick);
        }

        if (intent.HasAny(BotIntent.CheatIntoPlay))
        {
            // Cheat the biggest creature / permanent: bigger MV ≈ bigger
            // tempo swing when bypassing the mana cost.
            var pick = candidates
                .OrderByDescending(c => Majik.Core.ValueObjects.ManaCost.Parse(c.ManaCost ?? "").TotalValue)
                .First();
            return Task.FromResult<ICard?>(pick);
        }

        // Fallback to deterministic first pick.
        return Task.FromResult<ICard?>(candidates[0]);
    }

    // #4610: IPlayerAgent has no default implementations. HeuristicBotAgent answers these
    // prompts as the interface used to answer for it (BaselineAnswers).

    public bool WantsSynthesizedTargetCandidates => false;

    public Majik.Core.Decisions.SeatKind Kind => Majik.Core.Decisions.SeatKind.Bot;

    public void NotifyActionReversed(string reason) { }

    public bool RepromptsAfterReversal => false;

    public Task<Player?> ChoosePlayerAsync(GameContext? ctx, IReadOnlyList<Player> candidates, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePlayerAsync(this, ctx, candidates, label, intent, ct);

    public Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(GameContext? ctx, ICard source, int totalDamage, IReadOnlyList<object> targets, CancellationToken ct = default) =>
        BaselineAnswers.ChooseDamageDivisionAsync(this, ctx, source, totalDamage, targets, ct);

    public Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(GameContext? ctx, Majik.Core.Combat.CombatDamageChoice choice, CancellationToken ct = default) =>
        BaselineAnswers.ChooseCombatDamageAssignmentAsync(this, ctx, choice, ct);

    public Task<ManaColor> ChooseColorAsync(GameContext? ctx, string sourceLabel, ManaColor fallback = ManaColor.White, CancellationToken ct = default) =>
        BaselineAnswers.ChooseColorAsync(this, ctx, sourceLabel, fallback, ct);

    public Task<ICard?> ChooseRevealCardFromHandAsync(GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct = default) =>
        BaselineAnswers.ChooseRevealCardFromHandAsync(this, ctx, matching, matchLabel, ct);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, CardNameRequest request, CancellationToken ct = default) =>
        BaselineAnswers.ChooseCardNameAsync(this, ctx, request, ct);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, IReadOnlyList<string> suggested, string constraintLabel, string fallback = "", CancellationToken ct = default) =>
        BaselineAnswers.ChooseCardNameAsync(this, ctx, suggested, constraintLabel, fallback, ct);

    public Task<int> ChooseReplacementOrderAsync(GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct = default) =>
        BaselineAnswers.ChooseReplacementOrderAsync(this, ctx, orders, ct);

    public Task<bool> ChooseExploreKeepOnTopAsync(GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseExploreKeepOnTopAsync(this, ctx, exploringCreature, revealedCard, ct);

    public Task<bool> ChooseClashTopOrBottomAsync(GameContext? ctx, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseClashTopOrBottomAsync(this, ctx, revealedCard, ct);

    public Task<bool> ChooseYesNoAsync(GameContext? ctx, string question, string? sourceCardName, CancellationToken ct = default) =>
        BaselineAnswers.ChooseYesNoAsync(this, ctx, question, sourceCardName, ct);

    public Task<bool> ChooseOptionalAsync(string question, BotIntent intent, string? sourceCardName, CancellationToken ct = default) =>
        BaselineAnswers.ChooseOptionalAsync(this, question, intent, sourceCardName, ct);

    public Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, int count, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseAndOrderFromHandAsync(this, chooser, candidates, count, intent, ct);

    public Task<ICard?> ChooseFromBattlefieldAsync(Player chooser, IReadOnlyList<ICard> candidates, bool optional, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromBattlefieldAsync(this, chooser, candidates, optional, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, int minCount, int maxCount, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChooseSubsetToSacrificeAsync(this, ctx, candidates, minCount, maxCount, intent, ct);

    public Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.SplitIntoPilesAsync(this, ctx, objects, intent, ct);

    public Task<int> ChoosePileAsync(GameContext? ctx, IReadOnlyList<ICard> pileOne, IReadOnlyList<ICard> pileTwo, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePileAsync(this, ctx, pileOne, pileTwo, label, intent, ct);

    public Task<ICard?> ChooseFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, bool optional, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromPileAsync(this, chooser, candidates, pileLabel, optional, intent, ct);
}
