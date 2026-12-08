using Majik.Core.Abilities;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Game.Offering;
using Majik.Core.Payments;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Api;

/// <summary>
/// Computes the specific legal priority actions for <see cref="GameContext.Self"/>
/// — shipped on the human seat's priority prompt as
/// <see cref="PromptDto.LegalActions"/>, and the only card-naming commands that
/// prompt accepts (<see cref="RemoteAgent"/>, #4940). Where <see cref="PriorityKinds"/> is the
/// coarse, permissive list of command TYPES, this names the exact lands, cards
/// and abilities, built on the same gates the live engine applies when the
/// command is dispatched (<see cref="Majik.Core.Game.TurnDriver"/>):
/// <list type="bullet">
/// <item><b>Lands</b> — CR 305.1 / 305.2: own main phase, empty stack, land drop
/// available (<see cref="GameContext.LandPlayAvailable"/>, computed from the
/// engine's <see cref="LandDropTracker"/>). Hand lands plus the lands an effect
/// permits from the top of the library, a graveyard or exile
/// (<see cref="PlayPermissions.Lands"/>).</item>
/// <item><b>Casts</b> — non-land cards in hand, graveyard keywords, and the
/// casts an effect permits from the top of the library, a graveyard or exile,
/// and a commander from its owner's command zone (CR 903.8)
/// (<see cref="PlayPermissions.Casts"/>). Timing and registered casting
/// restrictions via <see cref="ActionValidator"/> (CR 117.1 / 307.1 / 601.3: a
/// non-instant, non-Flash card needs a sorcery window). A card with no mana cost
/// can't be cast (CR 118.6). The effective cost
/// (<see cref="CostReduction.GetEffectiveCost(ICard, Player, IEnumerable{Player}?)"/>,
/// X = 0) must be payable from the floating pool plus untapped mana sources
/// (CR 601.2g-h) — the same pool-then-sources path DispatchCast uses.</item>
/// <item><b>Activated</b> — non-mana <see cref="IActivatedAbility"/>s of
/// permanents Self controls: Pithing-Needle / activate-only-if / sorcery-speed
/// gates via <see cref="ActionValidator"/> (CR 602.5c / 307.5), the context-aware
/// <see cref="ActivatedAbility.CanActivateNow(GameContext?)"/>, and
/// <see cref="CostPayment.CanPayCosts(Player, IEnumerable{ICost}, ManaSpendContext)"/>
/// for the costs other than mana, and for the mana cost the same pool-then-sources
/// check as a cast (CR 601.2g-h, 602.2b), leaving out the ability's own source when
/// its cost taps or sacrifices it — the dispatchers pay it the same way
/// (<see cref="Majik.Core.Payments.Payment"/>, #3692). {T} costs honour CR 302.6 summoning
/// sickness.</item>
/// <item><b>Activated from the hand or a graveyard</b> — CR 113.6 / 602.1: the
/// same checks for a non-mana activated ability of a card Self owns in its hand
/// or graveyard, when the ability's cost names that zone
/// (<see cref="ActivationZone"/>: "Discard this card" for cycling and channel,
/// "Exile this card from your graveyard"), or the ability says it works there
/// (ninjutsu from the hand, CR 702.49a; commander ninjutsu from the command
/// zone too, CR 702.49d). <see cref="AbilityRefDto.PermanentInstanceId"/>
/// is then the card's instance id in that zone.</item>
/// <item><b>Loyalty</b> — CR 606.3: sorcery window, once per turn, loyalty cost
/// payable (<see cref="LoyaltyAbility.CanActivate"/>).</item>
/// <item><b>Mana</b> — CR 605.3a: one entry per permanent Self controls with at
/// least one <see cref="IManaAbility"/> whose <c>CanActivate()</c> holds
/// (untapped, not summoning-sick for {T} creature sources).
/// <see cref="AbilityRefDto.AbilityId"/> is <see cref="Guid.Empty"/>; the
/// client sends <c>ActivateManaAbilityCommand(permanent, colour)</c>.</item>
/// </list>
/// Pure and side-effect free: nothing is tapped, paid, moved or published; no
/// search is run. Known approximations are documented on the helpers below.
/// <para>Fault-contained: every card / ability check runs card-supplied code
/// (gates, costs, reductions, mana abilities). One that throws is left out of
/// the list and reported via <see cref="GameFacade.OnEngineDiagnostic"/>; the
/// rest of the list is still built.</para>
/// </summary>
public static class PriorityLegalActions
{
    private static readonly ActionValidator Validator = new();

    /// <summary>Kind tag for <see cref="AbilityRefDto.Kind"/>: CR 605 mana ability.</summary>
    public const string ManaKind = "Mana";
    /// <summary>Kind tag for <see cref="AbilityRefDto.Kind"/>: CR 602 activated ability.</summary>
    public const string ActivatedKind = "Activated";
    /// <summary>Kind tag for <see cref="AbilityRefDto.Kind"/>: CR 606 loyalty ability.</summary>
    public const string LoyaltyKind = "Loyalty";

    /// <summary>
    /// Build the legal actions for <c>ctx.Self</c> at this priority window.
    /// <paramref name="layers"/> lets mana-source discovery see layer-granted /
    /// retyped mana abilities (CR 305.6 Blood Moon) exactly as auto-pay does.
    /// </summary>
    public static LegalActionsDto Build(GameContext ctx, ContinuousEffectsService? layers = null) =>
        BuildWithOptions(ctx, layers).Dto;

    /// <summary>
    /// <see cref="Build"/> plus the engine objects behind each listed cast
    /// option, so a submitted <c>CastSpellCommand.CastOptionId</c> can be
    /// turned into the exact cast that was offered.
    /// </summary>
    internal static (LegalActionsDto Dto, IReadOnlyList<CastOption> CastOptions) BuildWithOptions(
        GameContext ctx, ContinuousEffectsService? layers = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var self = ctx.Self;
        if (self.HasLost)
        {
            return (new LegalActionsDto(Array.Empty<Guid>(), Array.Empty<Guid>(), Array.Empty<AbilityRefDto>(),
                Array.Empty<CastOptionDto>()), Array.Empty<CastOption>());
        }

        // CR 117.1 — the offer is the dry run of the stages: one for this
        // window, which reads the board's mana once.
        var dry = new OfferDryRun(ctx, layers);
        var sorceryWindow = dry.SorceryWindow;

        var lands = new List<Guid>();
        var casts = new List<Guid>();
        var abilities = new List<AbilityRefDto>();
        var unavailable = new List<UnavailableAbilityDto>();

        // CR 305.1 / 305.2 — land plays.
        if (sorceryWindow && ctx.LandPlayAvailable)
        {
            // The hand, and wherever else an effect permits: the top of the
            // library, a graveyard, exile.
            var permitted = Guard<IReadOnlyList<ICard>>(self, "lands playable from outside the hand",
                () => PlayPermissions.Lands(self, ctx.AllPlayers, ctx.ActivePlayer).ToList(),
                fallback: Array.Empty<ICard>());
            foreach (var card in self.Zones.Hand.GetCards().Where(c => c.HasType(CardType.Land)).Concat(permitted))
            {
                if (!lands.Contains(card.InstanceId)
                    && Guard(card, "land play", () => dry.WhyNotPlayLand(card) is null))
                {
                    lands.Add(card.InstanceId);
                }
            }
        }

        // CR 601.2 / 601.2b — every way to cast each card: from hand for its
        // printed cost, and the alternative ways (flashback, pitch, a cast
        // from exile). Each is listed when the dry run of the casting steps
        // completes it.
        var castOptions = new List<CastOption>();
        var candidates = Guard<IReadOnlyList<CastOption>>(self, "cast options",
            () => CastOptions.Candidates(self, ctx).ToList(), fallback: Array.Empty<CastOption>());
        foreach (var option in candidates)
        {
            if (!Guard(option.Card, "cast " + option.Label, () => dry.WhyNotCast(
                    option.Card, option.Alternative, option.Additional, backFace: option.BackFace == true) is null))
            {
                continue;
            }
            castOptions.Add(option);
            if (!casts.Contains(option.Card.InstanceId)) casts.Add(option.Card.InstanceId);
        }

        // CR 602 / 605 / 606 — abilities of permanents Self controls (CR 602.2:
        // only an object's controller can activate its abilities).
        foreach (var player in ctx.AllPlayers)
        {
            foreach (var card in player.Zones.Battlefield.GetCards())
            {
                if (card is not Permanent permanent) continue;
                var controller = permanent.Controller ?? permanent.Owner;
                if (!ReferenceEquals(controller, self)) continue;
                var list = Guard<IReadOnlyList<IAbility>>(permanent, "abilities", () => permanent.Abilities.ToList(), fallback: Array.Empty<IAbility>());
                CollectAbilities(permanent, list, self, ctx, sorceryWindow, dry, abilities, unavailable);
            }
        }

        // CR 113.6 / 602.1 — activated abilities that work from the hand or
        // the graveyard (cycling, typecycling, channel, "Discard this card:",
        // "Exile this card from your graveyard:", ninjutsu), of cards Self
        // owns there; the command zone for commander ninjutsu (CR 702.49d).
        foreach (var card in self.Zones.Hand.GetCards().Concat(self.Zones.Graveyard.GetCards())
                     .Concat(self.Zones.Command.GetCards()))
        {
            var list = Guard<IReadOnlyList<IAbility>>(card, "abilities", () => card.Abilities.ToList(), fallback: Array.Empty<IAbility>());
            foreach (var activated in list.OfType<IActivatedAbility>())
            {
                if (activated is IManaAbility) continue;
                if (Guard(card, "ability", () => ActivationZone.WorksFrom(activated, card.Zone)
                        && IsActivatable(activated, card, self, ctx, sorceryWindow, dry)))
                {
                    abilities.Add(new AbilityRefDto(card.InstanceId, activated.Id, ActivatedKind));
                }
            }
        }

        return (new LegalActionsDto(lands, casts, abilities, castOptions.Select(o => o.ToDto()).ToList(), unavailable), castOptions);
    }

    /// <summary>Run one card-supplied check; a throw counts as "not legal" for
    /// that item only, and is reported (not swallowed, not fail-fast).</summary>
    private static T Guard<T>(object subject, string check, Func<T> evaluate, T fallback = default!)
    {
        try
        {
            return evaluate();
        }
        catch (Exception ex)
        {
            GameFacade.ReportContainedFaultOnce(subject, "PriorityLegalActions:" + check, ex,
                $"PriorityLegalActions: {check} check for '{Describe(subject)}' threw; left out of the legal-action hint");
            return fallback;
        }
    }

    private static string Describe(object subject) => subject switch
    {
        ICard card => card.Name,
        Player player => player.Name,
        _ => subject.GetType().Name,
    };

    private static void CollectAbilities(
        Permanent permanent, IEnumerable<IAbility> abilities, Player self, GameContext ctx, bool sorceryWindow,
        OfferDryRun dry, List<AbilityRefDto> into, List<UnavailableAbilityDto> unavailable)
    {
        var manaListed = false;
        foreach (var ability in abilities)
        {
            // An ability is added only after all of its checks passed, so a
            // throw mid-check leaves nothing half-listed.
            Guard(permanent, "ability", () => { CollectAbility(ability); return true; }, fallback: false);
        }

        void CollectAbility(IAbility ability)
        {
            switch (ability)
            {
                case IManaAbility mana:
                    // CR 605.3a — mana abilities can be activated whenever the
                    // player has priority; ManaAbilityActivator requires the
                    // controller and CanActivate (untapped / CR 302.6).
                    if (!manaListed && ReferenceEquals(mana.Controller, self) && SafeCanActivate(mana))
                    {
                        into.Add(new AbilityRefDto(permanent.InstanceId, Guid.Empty, ManaKind));
                        manaListed = true;
                    }
                    break;
                case LoyaltyAbility loyalty:
                    // CR 606.3 — sorcery speed, once per turn, payable loyalty.
                    if (sorceryWindow && loyalty.CanActivate()
                        && Targeting.TargetFeasibility.HasLegalTargets(loyalty.TargetRequests, ctx, loyalty.Source))
                    {
                        into.Add(new AbilityRefDto(permanent.InstanceId, loyalty.Id, LoyaltyKind));
                    }
                    else
                    {
                        unavailable.Add(new UnavailableAbilityDto(permanent.InstanceId, loyalty.Id, LoyaltyKind,
                            WhyNotLoyalty(loyalty, ctx, sorceryWindow)));
                    }
                    break;
                case IActivatedAbility activated:
                    // CR 113.6 — an ability that works from the hand or a
                    // graveyard is not activated from the battlefield.
                    if (ActivationZone.IsOffBattlefield(activated)) break;
                    if (IsActivatable(activated, permanent, self, ctx, sorceryWindow, dry))
                    {
                        into.Add(new AbilityRefDto(permanent.InstanceId, activated.Id, ActivatedKind));
                    }
                    else
                    {
                        unavailable.Add(new UnavailableAbilityDto(permanent.InstanceId, activated.Id, ActivatedKind,
                            WhyNotActivatable(activated, permanent, self, ctx, sorceryWindow, dry)));
                    }
                    break;
            }
        }
    }

    /// <summary>Majik-Gaming-LLC/majik.client#114 — why a loyalty ability is not offered,
    /// in the order <see cref="CollectAbilities"/> checks it (display only).</summary>
    private static string WhyNotLoyalty(LoyaltyAbility loyalty, GameContext ctx, bool sorceryWindow)
    {
        // CR 606.3 — once per turn, at sorcery speed. On another player's turn the
        // timing is the reason (the once-per-turn mark is cleared at its controller's turn).
        if (!sorceryWindow && !ReferenceEquals(ctx.ActivePlayer, ctx.Self)) return "Only as a sorcery";
        // CR 602.5, 606.3 — a static stops its planeswalker's activated abilities.
        if (ActivatedAbilityRestrictions.IsLoyaltyAbilityRestricted(loyalty)) return "Its abilities can't be activated";
        if (loyalty.Source.LoyaltyAbilityActivatedThisTurn) return "Loyalty ability already used this turn";
        if (!sorceryWindow) return "Only as a sorcery";
        // CR 606.5 — a negative cost can't be paid with too little loyalty.
        if (!loyalty.CanActivate()) return "Not enough loyalty";
        if (!Targeting.TargetFeasibility.HasLegalTargets(loyalty.TargetRequests, ctx, loyalty.Source)) return "No legal targets";
        return CantNow;
    }

    private const string CantNow = "Can't activate now";

    /// <summary>Majik-Gaming-LLC/majik.client#114 — why an activated ability of a permanent
    /// is not offered, from the same gates <see cref="IsActivatable"/> applies
    /// (display only; the first gate that fails names the reason).</summary>
    private static string WhyNotActivatable(
        IActivatedAbility ability, Permanent source, Player self, GameContext ctx, bool sorceryWindow,
        OfferDryRun dry)
    {
        // CR 602.5c — a named suppressor (Pithing Needle).
        if (ActivatedAbilityRestrictions.IsActivatedAbilityRestricted(ability)) return "Its abilities can't be activated";
        // CR 602.5b — "Activate only if ...".
        if (!ability.CanActivateNow() || (ability is ActivatedAbility concrete && !concrete.CanActivateNow(ctx)))
            return "Its condition isn't met";
        // CR 307.5 — "Activate only as a sorcery".
        if (ability.IsSorcerySpeed && !sorceryWindow) return "Only as a sorcery";
        if (!Validator.ValidateAction(new ActivateAbilityAction(ability, self, sorceryWindow)).IsValid) return CantNow;
        // CR 302.6 — a {T} cost: the source is tapped, or a creature with summoning sickness.
        if (ability.Costs.Any(c => c is AdditionalCost { CostType: AdditionalCostType.Tap } tap && !tap.CanPay(self)))
            return source.IsTapped ? "Tapped" : "Summoning sick";
        if (!CanPayActivationCosts(ability, source, self, dry))
        {
            var total = Payments.TotalCost.Of(ability.Costs, self, ManaSpendContext.ForAbilityCost(source));
            return total.Parts.All(part => part.CanPay(self)) ? "Not enough mana" : "Can't pay the cost";
        }
        // CR 602.2b — the ability needs targets and none are legal.
        if (ability is ActivatedAbility withTargets && !Targeting.TargetFeasibility.HasLegalTargets(withTargets.TargetRequests, ctx, withTargets.Source))
            return "No legal targets";
        return CantNow;
    }

    private static bool SafeCanActivate(IManaAbility mana)
    {
        try { return mana.CanActivate(); }
        catch (InvalidOperationException) { return false; }
    }

    private static bool IsActivatable(
        IActivatedAbility ability, ICard source, Player self, GameContext ctx, bool sorceryWindow,
        OfferDryRun dry)
    {
        // CR 113.6 / 602.5 — zone, suppression, activate-only-if, sorcery-speed
        // rider: the same answer the dispatch of an activation gets.
        if (!ActivationLegality.Check(ability, self, ctx).IsValid)
        {
            return false;
        }
        // CR 602.2b / 601.2g-h — the costs are payable: everything but mana as
        // DispatchActivate pays it ({T} via AdditionalCost → CR 302.6 summoning
        // sickness), and the mana from the pool plus untapped sources, as for a
        // cast (#3692). A source the cost taps or sacrifices makes no mana for it.
        if (!CanPayActivationCosts(ability, source, self, dry)) return false;
        // CR 602.2b — an ability that requires targets is activated only if
        // enough legal targets exist (same pools the activation prompts with).
        return ability is not ActivatedAbility withTargets
            || Targeting.TargetFeasibility.HasLegalTargets(withTargets.TargetRequests, ctx, withTargets.Source);
    }

    private static bool CanPayActivationCosts(
        IActivatedAbility ability, ICard source, Player self, OfferDryRun dry)
    {
        var spend = ManaSpendContext.ForAbilityCost(source);
        var total = Payments.TotalCost.Of(ability.Costs, self, spend);
        if (!total.Parts.All(part => part.CanPay(self))) return false;
        var spent = Payments.TotalCost.SourceSpentBy(ability.Costs, source) as Permanent;
        return dry.Mana.CanPayWithAnySource(total.ManaToPay, spend, source,
            spent is null ? null : new HashSet<Permanent> { spent });
    }

    /// <summary>
    /// Total mana <paramref name="player"/> could produce right now, colour-blind:
    /// floating pool plus one activation (largest output) of every untapped mana
    /// source — the same candidate set auto-pay uses. Used for the X hint.
    /// </summary>
    public static int PotentialMana(Player player, ContinuousEffectsService? layers) =>
        new ManaAvailability(new PaymentContext(player, layers)).Potential;
}
