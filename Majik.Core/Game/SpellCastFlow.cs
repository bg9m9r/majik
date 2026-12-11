using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Spells;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// The way into casting a spell: <see cref="CastAsync"/> runs the CR 601.2
/// steps (<c>Casting.CastPipeline</c>) for whoever casts, a player with
/// priority or an effect (cascade, suspend). Also the companion special action.
/// </summary>
public sealed class SpellCastFlow
{
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly ZoneService _zoneService;
    private readonly IEventBus _eventBus;

    public SpellCastFlow(
        Majik.Core.Stack.Stack stack,
        ZoneService zoneService,
        IEventBus eventBus)
    {
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _zoneService = zoneService ?? throw new ArgumentNullException(nameof(zoneService));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
    }

    /// <summary>
    /// CR 702.139c — Companion "cast from outside the game" entry path.
    ///
    /// Resolves the once-per-game tax portion of the companion rule: as a
    /// special action, the controller pays {3} to move their nominated
    /// companion from the sideboard zone to their hand. From there the
    /// card is cast normally via <see cref="CastAsync"/> on the same turn
    /// (the printed mana cost is paid then; the {3} here is the
    /// sideboard → hand tax, not the spell's cost).
    ///
    /// Preconditions enforced here:
    /// <list type="bullet">
    /// <item><see cref="Player.CompanionUsedThisGame"/> is false (once-per-game).</item>
    /// <item>The card is currently in the player's sideboard zone.</item>
    /// <item>It is the player's own turn, in a main phase, with an empty
    ///       stack (CR 702.139c — "any time you could cast a sorcery").</item>
    /// <item>The controller can pay the {3}, from their mana pool and untapped
    ///       mana sources (CR 605.3a), through <see cref="Payment"/>. With
    ///       <paramref name="agent"/> they choose how; without one, as the
    ///       engine proposes.</item>
    /// </list>
    ///
    /// On success: the {3} is deducted, the card is moved sideboard → hand,
    /// and <see cref="Player.MarkCompanionUsed"/> latches the once-per-game
    /// ledger. The caller is then expected to invoke <see cref="CastAsync"/>
    /// with the printed mana cost to actually cast the companion.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when any precondition fails.
    /// </exception>
    public async Task CastCompanionAsync(
        Player caster,
        ICard card,
        GameContext ctx,
        CancellationToken ct = default,
        IPlayerAgent? agent = null)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (ctx == null) throw new ArgumentNullException(nameof(ctx));

        // CR 702.139c — once-per-game gate.
        if (caster.CompanionUsedThisGame)
        {
            throw new InvalidOperationException(
                $"Cannot move companion {card.Name} from sideboard: "
                + "the once-per-game companion cast has already been used.");
        }

        // Must be in the player's sideboard.
        if (card.Zone != ZoneType.Sideboard)
        {
            throw new InvalidOperationException(
                $"Cannot move companion {card.Name} from sideboard: "
                + $"card is in {card.Zone}, not Sideboard.");
        }
        if (!ReferenceEquals(card.Owner, caster))
        {
            throw new InvalidOperationException(
                $"Cannot move companion {card.Name} from sideboard: "
                + "card is not in the casting player's sideboard.");
        }

        // CR 702.139c — sorcery-speed restriction. Only legal during the
        // controller's own main phase with an empty stack.
        if (!ReferenceEquals(ctx.ActivePlayer, caster)
            || !_stack.IsEmpty
            || ctx.CurrentPhase is not { } companionPhase
            || !companionPhase.IsMain())
        {
            throw new InvalidOperationException(
                $"Cannot move companion {card.Name} from sideboard: "
                + "sorcery-speed restriction (CR 702.139c — only on your "
                + "own main phase with an empty stack).");
        }

        // CR 702.139c — pay the {3} tax. Atomic — if the pool can't cover
        // it, refuse the move entirely.
        // A special action's cost is no spell's and no ability's (CR 116.2g),
        // so mana with a spend restriction does not pay it (CR 106.6).
        var tax = TotalCost.OfMana(ValueObjects.ManaCost.Parse("{3}"), Mana.ManaSpendContext.None, what: card.Name);
        var taxContext = PaymentContextFor(caster, _eventBus);
        var receipt = agent is null
            ? Payment.Propose(tax, taxContext) is { } proposed ? await Payment.ExecuteAsync(tax, proposed, taxContext, ctx, ct).ConfigureAwait(false) : null
            : await Payment.PayAsync(tax, taxContext, card, Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, ct).ConfigureAwait(false);
        if (receipt is not { Paid: true })
        {
            throw new InvalidOperationException(
                $"Cannot move companion {card.Name} from sideboard: "
                + "controller cannot pay the {3} companion tax.");
        }

        // Move sideboard → hand, then latch the once-per-game ledger.
        _zoneService.MoveCard(card, ZoneType.Sideboard, ZoneType.Hand, controller: caster);
        caster.MarkCompanionUsed();
    }

    public async Task<Spells.Spell> CastAsync(
        Player caster,
        ICard card,
        SpellDefinition definition,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct = default,
        IReadOnlyList<IAdditionalCost>? additionalCosts = null,
        IAlternativeCost? alternativeCost = null,
        CastPayment? payment = null,
        int? preChosenX = null,
        EffectCast? byEffect = null)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (definition == null) throw new ArgumentNullException(nameof(definition));
        if (agent == null) throw new ArgumentNullException(nameof(agent));

        // #4156 — a card the engine does not implement is not cast in a real
        // game, whoever casts it: a player, or an effect that lets one cast it
        // (cascade, "cast without paying its mana cost"). CR 601.2 — refused
        // before anything moves. A modal double-faced card's back face is
        // cast as a card built for that face (CR 712.3), judged here too.
        if (ctx is { RefusesUnimplementedCards: true }
            && !Majik.Core.CardData.CardImplementation.IsPlayable(card, out var notPlayable))
        {
            throw new InvalidOperationException(notPlayable);
        }

        // CR 709.3 / 702.102 / 715.3 — a cast of a split card's right half, a
        // fused split card or an adventure casts that spell, not the card's
        // printed one: its definition replaces the one passed in.
        if (alternativeCost is IFaceCastCost face)
        {
            definition = face.Definition(card, caster, ctx)
                ?? throw new InvalidOperationException(
                    $"{face.FaceName} is not supported yet: the engine has no rules for this spell, so it can't be cast.");
        }

        // CR 709.3a / 709.4d / 715.3b — from here the spell has only the
        // characteristics of the face cast (a split card's half, both halves
        // fused, an adventure): its name, mana cost, colours and types are
        // that face's while it is on the stack. Cleared when it leaves the
        // stack, and below when the cast is abandoned before it got there.
        var concreteCard = card as Card;
        concreteCard?.SetCastFace(CastFaces.For(card, alternativeCost));
        try
        {
            return await Casting.CastPipeline.RunAsync(
                new Casting.CastProposal
                {
                    Caster = caster,
                    Card = card,
                    Definition = definition,
                    Alternative = alternativeCost,
                    Offered = additionalCosts ?? Array.Empty<IAdditionalCost>(),
                    Payment = payment,
                    // CR 117.1a / 608.2g — said by the dispatcher, never inferred:
                    // only an effect resolving casts without priority (#5142).
                    WithPriority = payment is not null && byEffect is null,
                    WhileResolving = byEffect is not null,
                    WithoutPayingManaCost = byEffect is { WithoutPayingManaCost: true },
                    FixedX = preChosenX,
                },
                new Casting.CastStageContext(_stack, _zoneService, _eventBus, ctx, agent,
                    new Proposals.ProposalJournal(), () => NextCastId(card)),
                ct);
        }
        finally
        {
            if (concreteCard is not null && concreteCard.Zone != ZoneType.Stack) concreteCard.SetCastFace(null);
        }
    }

    // CR 601.2a — the id a spell being cast is shown under, and keeps once
    // pushed. Derived from the card and a per-flow cast counter rather than
    // drawn from DeterministicIdScope, so it consumes no id from the
    // deterministic sequence (every other id in a seeded game is unchanged).
    private int _castSeq;

    /// <summary>The id the next cast of <paramref name="card"/> through this
    /// flow is shown under and keeps once pushed (CR 601.2a). Lets a dispatcher
    /// that asks for mana before calling <see cref="CastAsync"/> name the stack
    /// entry the payment is for. Consumes nothing.</summary>
    /// <summary>How <paramref name="caster"/> pays a cost that is not a
    /// cast's (the companion's {3}, CR 116.2g).</summary>
    private static PaymentContext PaymentContextFor(Player caster, IEventBus? bus) =>
        new(caster, caster.Zones.Battlefield.GetCards().OfType<Permanent>()
                .Select(p => p.ActiveEffects).FirstOrDefault(e => e != null),
            bus);

    public Guid PeekNextCastId(ICard card) => CastId(card, _castSeq + 1);

    private Guid NextCastId(ICard card) => CastId(card, ++_castSeq);

    private static Guid CastId(ICard card, int seq)
    {
        var bytes = card.InstanceId.ToByteArray();
        var mix = BitConverter.GetBytes(seq * 0x2545F491 ^ 0x5CA57ED);
        for (var b = 0; b < 4; b++) bytes[4 + b] ^= mix[b];
        return new Guid(bytes);
    }

    /// <summary>
    /// CR 700.2 / 601.2c — per printed mode, why it can't be chosen (null when
    /// it can): a chosen targeted mode needs its printed minimum of legal
    /// targets, so a mode whose live pool is smaller makes the cast illegal.
    /// Uses exactly the pool and minimum <see cref="CollectTargetsAsync"/>
    /// prompts with (the same mode-to-request mapping, <c>AsChosenMode()</c>,
    /// <see cref="Targeting.TargetEvaluator.Candidates"/>). Which modes can be
    /// chosen is the rules' question, the same whoever is asked.
    /// </summary>
    internal static IReadOnlyList<string?> ModeUnavailableReasons(
        SpellDefinition definition, GameContext ctx, object? source = null)
        => ModeUnavailableReasons(definition.Modes.Count, definition.TargetRequests, ctx, source, sourceIsSpell: true);

    /// <summary>The same per-mode reasons for any modal object (a modal
    /// triggered ability too, CR 603.3c): requests map to modes by
    /// <see cref="TargetRequest.ModeIndex"/> when all carry one, else by
    /// position when there is one request per mode; otherwise no mode is
    /// marked.</summary>
    internal static IReadOnlyList<string?> ModeUnavailableReasons(
        int modeCount, IReadOnlyList<TargetRequest> requests, GameContext ctx,
        object? source = null, bool sourceIsSpell = false)
    {
        var reasons = new string?[modeCount];
        if (modeCount == 0 || requests.Count == 0 || ctx is null) return reasons;

        IEnumerable<(int Mode, TargetRequest Request)> pairs =
            requests.All(r => r.ModeIndex.HasValue)
                ? requests.Select(r => (r.ModeIndex!.Value, r))
                : requests.Count == modeCount
                    ? requests.Select((r, i) => (i, r))
                    : Enumerable.Empty<(int, TargetRequest)>();
        foreach (var (mode, request) in pairs)
        {
            if (mode < 0 || mode >= modeCount || reasons[mode] != null) continue;
            var chosen = request.AsChosenMode();
            // #4601 — the dry run reads the evaluation the collection prompts
            // with (TargetEvaluator).
            var pool = Targeting.TargetEvaluator.Candidates(chosen.Spec, ctx,
                new Targeting.TargetChooser(ctx.Self, source, sourceIsSpell));
            if (pool.Count < chosen.MinTargets)
            {
                reasons[mode] = chosen.MinTargets == 1
                    ? $"No legal target: {request.Description}."
                    : $"Needs {chosen.MinTargets} legal targets ({request.Description}); there are {pool.Count}.";
            }
        }
        return reasons;
    }
}
