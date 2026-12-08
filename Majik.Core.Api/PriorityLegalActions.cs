using Majik.Core.Abilities;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Game;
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
/// casts an effect permits from the top of the library, a graveyard or exile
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
/// (<see cref="ActivationMana"/>, #3692). {T} costs honour CR 302.6 summoning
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

        // CR 307.1 / 117.1a — sorcery-speed window: own main phase, empty stack.
        var sorceryWindow = ctx.CurrentPhase is { } phase
            && phase.IsMain()
            && ReferenceEquals(ctx.ActivePlayer, self)
            && ctx.Stack.Count == 0;

        var lands = new List<Guid>();
        var casts = new List<Guid>();
        var abilities = new List<AbilityRefDto>();
        var unavailable = new List<UnavailableAbilityDto>();

        // CR 305.1 / 305.2 — land plays.
        if (sorceryWindow && ctx.LandPlayAvailable)
        {
            foreach (var card in self.Zones.Hand.GetCards())
            {
                if (Guard(card, "land play", () => card.HasType(CardType.Land) && LandIsPlayable(card))) lands.Add(card.InstanceId);
            }
            // From anywhere else an effect permits: the top of the library, a
            // graveyard, exile.
            var permitted = Guard<IReadOnlyList<ICard>>(self, "lands playable from outside the hand",
                () => PlayPermissions.Lands(self, ctx.AllPlayers, ctx.ActivePlayer).ToList(),
                fallback: Array.Empty<ICard>());
            foreach (var card in permitted)
            {
                if (!lands.Contains(card.InstanceId) && LandIsPlayable(card)) lands.Add(card.InstanceId);
            }
        }

        // CR 601.2 / 601.2b — every way to cast each card: from hand for its
        // printed cost, and the alternative ways (flashback, pitch, a cast
        // from exile). Each is listed only when that cast is legal now.
        var sources = ManaSources(self, layers);
        var castOptions = new List<CastOption>();
        var candidates = Guard<IReadOnlyList<CastOption>>(self, "cast options",
            () => CastOptions.Candidates(self, ctx).ToList(), fallback: Array.Empty<CastOption>());
        foreach (var option in candidates)
        {
            // #4156 — a card the engine does not implement is not offered, by
            // any way to cast it. A modal double-faced card's back face is
            // judged as its own face (CR 712.3): the land or spell on the back.
            if (!Guard(option.Card, "implemented", () => Majik.Core.CardData.CardImplementation.IsFacePlayable(
                    option.Card, backFace: option.Kind == CastOptions.BackFaceKind, out _)))
            {
                continue;
            }
            var legal = option.Kind switch
            {
                CastOptions.NormalKind when option.BackFace == false =>
                    Guard(option.Card, "cast front face", () =>
                        !SpellSupport.FrontFaceIsUnsupported(option.Card, self, ctx.SpellDefinitions)
                        && IsCastable(option, self, ctx, sorceryWindow, sources)),
                CastOptions.NormalKind => Guard(option.Card, "cast", () => IsCastable(option, self, ctx, sorceryWindow, sources)),
                CastOptions.BackFaceKind => Guard(option.Card, "back face", () => IsBackFaceLegal(option, self, ctx, sorceryWindow, sources)),
                CastOptions.SuspendKind => Guard(option.Card, "suspend", () => IsSuspendable(option, self, ctx, sorceryWindow, sources)),
                _ when option.Alternative is IFaceCastCost face =>
                    Guard(option.Card, "cast " + face.FaceName, () => IsFaceCastLegal(option, face, self, ctx, sorceryWindow, sources)),
                CastOptions.SplitHalfKind => Guard(option.Card, "cast " + option.Label, () => IsCastable(option, self, ctx, sorceryWindow, sources)),
                _ => Guard(option.Card, "cast " + option.Kind, () => IsCastableAs(option, self, ctx, sorceryWindow, sources)),
            };
            if (!legal) continue;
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
                CollectAbilities(permanent, list, self, ctx, sorceryWindow, sources, abilities, unavailable);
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
                        && IsActivatable(activated, card, self, ctx, sorceryWindow, sources)))
                {
                    abilities.Add(new AbilityRefDto(card.InstanceId, activated.Id, ActivatedKind));
                }
            }
        }

        return (new LegalActionsDto(lands, casts, abilities, castOptions.Select(o => o.ToDto()).ToList(), unavailable), castOptions);
    }

    /// <summary>#4156 — CR 305.1: a land the engine does not implement is not
    /// played. A modal double-faced card plays its land face; its spell face
    /// is judged by the cast offer.</summary>
    private static bool LandIsPlayable(ICard card) =>
        Majik.Core.CardData.CardImplementation.IsLandPlayable(card, out _);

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
        IReadOnlyList<ManaSource> sources, List<AbilityRefDto> into, List<UnavailableAbilityDto> unavailable)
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
                        && Targeting.TargetFeasibility.HasLegalTargets(loyalty.TargetRequests, ctx))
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
                    if (IsActivatable(activated, permanent, self, ctx, sorceryWindow, sources))
                    {
                        into.Add(new AbilityRefDto(permanent.InstanceId, activated.Id, ActivatedKind));
                    }
                    else
                    {
                        unavailable.Add(new UnavailableAbilityDto(permanent.InstanceId, activated.Id, ActivatedKind,
                            WhyNotActivatable(activated, permanent, self, ctx, sorceryWindow, sources)));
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
        if (!Targeting.TargetFeasibility.HasLegalTargets(loyalty.TargetRequests, ctx)) return "No legal targets";
        return CantNow;
    }

    private const string CantNow = "Can't activate now";

    /// <summary>Majik-Gaming-LLC/majik.client#114 — why an activated ability of a permanent
    /// is not offered, from the same gates <see cref="IsActivatable"/> applies
    /// (display only; the first gate that fails names the reason).</summary>
    private static string WhyNotActivatable(
        IActivatedAbility ability, Permanent source, Player self, GameContext ctx, bool sorceryWindow,
        IReadOnlyList<ManaSource> sources)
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
        if (!CanPayActivationCosts(ability, source, self, sources))
        {
            var spend = ManaSpendContext.ForAbilityCost(source);
            var nonMana = ActivationMana.ManaPart(ability.Costs, self, source) is null
                ? ability.Costs
                : ActivationMana.NonMana(ability.Costs);
            return new CostPayment().CanPayCosts(self, nonMana, spend) ? "Not enough mana" : "Can't pay the cost";
        }
        // CR 602.2b — the ability needs targets and none are legal.
        if (ability is ActivatedAbility withTargets && !Targeting.TargetFeasibility.HasLegalTargets(withTargets.TargetRequests, ctx))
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
        IReadOnlyList<ManaSource> sources)
    {
        // CR 602.5c / 307.5 — suppression, activate-only-if, sorcery-speed rider.
        if (!Validator.ValidateAction(new ActivateAbilityAction(ability, self, sorceryWindow)).IsValid)
        {
            return false;
        }
        // CR 602.5c — the context-aware condition the live activator consults.
        if (ability is ActivatedAbility concrete && !concrete.CanActivateNow(ctx))
        {
            return false;
        }
        // CR 602.2b / 601.2g-h — the costs are payable: everything but mana as
        // DispatchActivate pays it ({T} via AdditionalCost → CR 302.6 summoning
        // sickness), and the mana from the pool plus untapped sources, as for a
        // cast (#3692). A source the cost taps or sacrifices makes no mana for it.
        if (!CanPayActivationCosts(ability, source, self, sources)) return false;
        // CR 602.2b — an ability that requires targets is activated only if
        // enough legal targets exist (same pools the activation prompts with).
        return ability is not ActivatedAbility withTargets
            || Targeting.TargetFeasibility.HasLegalTargets(withTargets.TargetRequests, ctx);
    }

    /// <summary>
    /// CR 601.2h — a spell whose additional cost sacrifices a permanent
    /// (Eldritch Evolution) is paid by giving that permanent up, so the mana
    /// it could have made is not there to pay the mana cost (an Eldrazi Spawn
    /// sacrificed as the cost cannot also be sacrificed for {C}). The cast is
    /// offered only when some choice of what to sacrifice leaves the mana cost
    /// payable: the permanents that are not mana sources are given up first,
    /// as the bots do (SacrificeTradePolicy).
    /// </summary>
    private static bool SacrificeLeavesCostPayable(
        ICard card, Player self, ManaCost cost, IReadOnlyList<ManaSource> sources,
        IEnumerable<IAdditionalCost>? additional)
    {
        var sacrifices = additional?.OfType<ISacrificeChoiceCost>().ToList();
        if (sacrifices is null || sacrifices.Count == 0) return true;
        return SacrificePayable(card, self, cost, sources, sacrifices, 0, new HashSet<Permanent>(ReferenceEqualityComparer.Instance), new int[] { 0 });
    }

    // Tries every way to satisfy the sacrifice costs from index i on; permanents
    // that are not mana sources are given up first (they cost nothing), so only
    // the mana sources forced into the sacrifice are enumerated. Any choice that
    // leaves the cost payable offers the cast; a budget overrun offers it too
    // (the offer never hides a castable spell).
    private static bool SacrificePayable(
        ICard card, Player self, ManaCost cost, IReadOnlyList<ManaSource> sources,
        List<ISacrificeChoiceCost> sacrifices, int i, HashSet<Permanent> given, int[] budget)
    {
        if (i == sacrifices.Count)
            return CanAfford(card, self, cost, sources.Where(s => !given.Contains(s.Permanent)).ToList());
        var sacrifice = sacrifices[i];
        var eligible = sacrifice.EligiblePermanents(self).Where(p => !given.Contains(p)).ToList();
        // Too few to choose from: the cost itself is unpayable, which its CanPay reports.
        if (eligible.Count < sacrifice.SacrificeCount) return true;
        var free = eligible.Where(p => !sources.Any(s => ReferenceEquals(s.Permanent, p))).ToList();
        var mana = eligible.Except(free).ToList();
        var fromFree = free.Take(sacrifice.SacrificeCount).ToList();
        var need = sacrifice.SacrificeCount - fromFree.Count;
        foreach (var p in fromFree) given.Add(p);
        try
        {
            if (need == 0) return SacrificePayable(card, self, cost, sources, sacrifices, i + 1, given, budget);
            foreach (var combo in Combinations(mana, need))
            {
                if (++budget[0] > 2000) return true;
                foreach (var p in combo) given.Add(p);
                var ok = SacrificePayable(card, self, cost, sources, sacrifices, i + 1, given, budget);
                foreach (var p in combo) given.Remove(p);
                if (ok) return true;
            }
            return false;
        }
        finally { foreach (var p in fromFree) given.Remove(p); }
    }

    private static IEnumerable<List<Permanent>> Combinations(List<Permanent> items, int k, int start = 0)
    {
        if (k == 0) { yield return new List<Permanent>(); yield break; }
        for (var i = start; i <= items.Count - k; i++)
            foreach (var rest in Combinations(items, k - 1, i + 1))
            {
                rest.Insert(0, items[i]);
                yield return rest;
            }
    }

    private static bool CanPayActivationCosts(
        IActivatedAbility ability, ICard source, Player self, IReadOnlyList<ManaSource> sources)
    {
        var spend = ManaSpendContext.ForAbilityCost(source);
        var payment = new CostPayment();
        if (payment.CanPayCosts(self, ability.Costs, spend)) return true;
        if (ActivationMana.ManaPart(ability.Costs, self, source) is not { } mana) return false;
        if (!payment.CanPayCosts(self, ActivationMana.NonMana(ability.Costs), spend)) return false;
        // CR 106.4 — only mana this ability's cost may spend: a source's
        // restricted ability (Ancient Ziggurat: creature spells only) and
        // restricted floating mana do not count. Payment uses the same context.
        var spent = ActivationMana.SourceSpentByCost(ability.Costs, source);
        var usable = sources
            .Where(s => !ReferenceEquals(s.Permanent, spent))
            .Select(s => s.For(spend))
            .OfType<ManaSource>()
            .ToList();
        return CanAfford(source, self.SpendablePool(spend), self, mana, usable);
    }

    private static bool IsCastable(
        CastOption option, Player self, GameContext ctx, bool sorceryWindow, IReadOnlyList<ManaSource> sources)
    {
        var card = option.Card;
        // CR 118.6 — an object with no mana cost can't be cast via its mana
        // cost (alternative costs are not offered here).
        if (card is Card concrete && string.IsNullOrWhiteSpace(concrete.ManaCost)) return false;

        // CR 117.1 / 307.1 / 601.3 — timing + registered casting restrictions.
        var action = new CastSpellAction(
            card, self, sorceryWindow, option.Zone, targets: null, targetSpec: null, currentStep: ctx.CurrentPhase);
        var legality = Validator.ValidateAction(action);
        if (!legality.IsValid) return false;

        // CR 601.2f — effective cost after reductions / increases, with the
        // smallest X the spell can be announced with (0 unless a "can't cast"
        // effect rules it out, CR 601.3a).
        // A printed "or pay {N}" cost paid with mana is in the total (#4014).
        ManaCost cost;
        try
        {
            cost = CostReduction.TotalCost(card, self, ctx.AllPlayers, alternative: null,
                PrintedCostMana.With(null, ctx.SpellDefinitions?.Invoke(card, self)?.AdditionalCosts),
                xValue: AtLeastX(legality));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        if (AffordableWith(card, self, cost, sources, alternative: null) is not var (rest, untapped)) return false;
        if (!SacrificeLeavesCostPayable(card, self, rest, untapped,
                ctx.SpellDefinitions?.Invoke(card, self)?.AdditionalCosts)) return false;

        // CR 601.2c — a spell that requires targets can be cast only if enough
        // legal targets exist; for a modal spell, enough modes must have them.
        // The definition is the one the cast dispatcher resolves (memoized by
        // the priority loop); without a resolver the check is skipped.
        // CR 608.2 — an instant or sorcery the dispatcher has no definition
        // for would do nothing; it is not offered. Nor is one whose printed
        // additional cost cannot be paid (CR 601.2g, #4014).
        if (SpellSupport.CannotBeCast(card, self, ctx.SpellDefinitions)) return false;
        var definition = ctx.SpellDefinitions?.Invoke(card, self);
        return definition is null || Targeting.TargetFeasibility.HasLegalTargets(definition, ctx);
    }

    /// <summary>
    /// CR 601.2b / 118.9 — an alternative way to cast is offered only when the
    /// cast would be legal: the alternative cost allows this card and caster
    /// (and, for a pitch cost, the turn); timing and casting restrictions
    /// apply from the real source zone (an alternative cost does not change
    /// when a spell may be cast, CR 601.3); its mana and any additional costs
    /// are payable; and the spell has legal targets (CR 601.2c).
    /// </summary>
    private static bool IsCastableAs(
        CastOption option, Player self, GameContext ctx, bool sorceryWindow, IReadOnlyList<ManaSource> sources)
    {
        var card = option.Card;
        if (option.Alternative is { } alternative)
        {
            if (!alternative.CanCastFor(card, self)) return false;
            if (alternative is PitchAlternativeCost pitch && !pitch.IsLegalInContext(ctx.ActivePlayer)) return false;
            if (alternative is PrintedAlternativeCost printed && !printed.IsLegalOnTurnOf(ctx.ActivePlayer, self)) return false;
        }

        var action = new CastSpellAction(
            card, self, sorceryWindow, option.Zone, targets: null, targetSpec: null, currentStep: ctx.CurrentPhase)
        {
            Face = CastFaces.For(card, option.Alternative),
            AlternativeCost = option.Alternative,
        };
        var legality = Validator.ValidateAction(action);
        if (!legality.IsValid) return false;

        // A cast from exile may let mana be spent as though it were any colour.
        var total = AtLeastX(legality) is { } x ? CastOptions.TotalCostOf(option, self, ctx, x) : option.ManaCost;
        var cost = card is Card { RuntimeExileCastSpendAsAnyColor: true } && option.Zone == ZoneType.Exile
            ? total.WithColoredFoldedToGeneric()
            : total;
        if (AffordableWith(card, self, cost, sources, option.Alternative) is not var (rest, untapped)) return false;
        if (option.Additional is { } additional && !additional.All(c => c.CanPay(self))) return false;
        if (!SacrificeLeavesCostPayable(card, self, rest, untapped, option.Additional)) return false;

        if (SpellSupport.CannotBeCast(card, self, ctx.SpellDefinitions)) return false;
        var definition = ctx.SpellDefinitions?.Invoke(card, self);
        return definition is null || Targeting.TargetFeasibility.HasLegalTargets(definition, ctx);
    }

    /// <summary>
    /// CR 702.62a — a card in hand may be suspended "any time you could cast
    /// that card": the timing and casting restrictions of a cast from hand
    /// apply, and the suspend cost must be payable. Targets are not chosen now
    /// (they are chosen when the card is cast as the last time counter is
    /// removed, CR 702.62a), so they are not checked. An instant or sorcery the
    /// engine has no definition for would do nothing when cast; it is not offered.
    /// </summary>
    private static bool IsSuspendable(
        CastOption option, Player self, GameContext ctx, bool sorceryWindow, IReadOnlyList<ManaSource> sources)
    {
        var card = option.Card;
        if (option.Alternative is not { } suspend || !suspend.CanCastFor(card, self)) return false;
        // Suspending is not casting (CR 116.2f), so a "can't be cast from your
        // hand" gate (a card with no mana cost, CR 118.6) does not apply; only
        // the timing does. No source zone is named, so the zone gates are skipped.
        var action = new CastSpellAction(
            card, self, sorceryWindow, fromZone: null, targets: null, targetSpec: null, currentStep: ctx.CurrentPhase)
        {
            AlternativeCost = suspend,
        };
        if (!Validator.ValidateAction(action).IsValid) return false;
        // CR 116.2f / 106.4 — the suspend cost is paid as a special action,
        // not for a spell: mana restricted to spells (Cavern of Souls) does
        // not pay it. The same spend context as the payment (TurnDriver).
        var spend = ManaSpendContext.None;
        var usable = sources.Select(s => s.For(spend)).OfType<ManaSource>().ToList();
        if (!CanAfford(card, self.SpendablePool(spend), self, option.ManaCost, usable)) return false;
        return !SpellSupport.IsUnsupported(card, self, ctx.SpellDefinitions);
    }

    /// <summary>
    /// CR 709.3 / 702.102 / 715.3 — a split card's right half, a fused split
    /// card, or an adventure: the cost allows this card and caster; the
    /// spell's own timing (an adventurer creature without flash may still
    /// cast an instant adventure at instant speed); its mana is payable; the
    /// engine has a definition for the spell (else it is not offered,
    /// issue 3617); and the spell has legal targets (CR 601.2c).
    /// </summary>
    private static bool IsFaceCastLegal(
        CastOption option, IFaceCastCost face, Player self, GameContext ctx, bool sorceryWindow, IReadOnlyList<ManaSource> sources)
    {
        var card = option.Card;
        if (!face.CanCastFor(card, self)) return false;
        if (!face.IsLegalInContext(ctx.ActivePlayer, ctx.CurrentPhase, ctx.Stack.Count == 0, self)) return false;
        // Casting restrictions (CR 601.3), "only at sorcery speed" among them,
        // judged on the spell cast (CR 601.3e).
        var action = new CastSpellAction(
            card, self, sorceryWindow, option.Zone, targets: null, targetSpec: null, currentStep: ctx.CurrentPhase)
        {
            Face = CastFaces.For(card, face),
            AlternativeCost = face,
        };
        var legality = Validator.ValidateAction(action);
        if (!legality.IsValid) return false;
        // CR 601.2f — cost increases and reductions apply to the spell cast.
        ManaCost cost;
        try
        {
            cost = CostReduction.TotalCost(card, self, ctx.AllPlayers, face,
                PrintedCostMana.With(option.Additional, face.Definition(card, self, ctx)?.AdditionalCosts),
                xValue: AtLeastX(legality));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        if (AffordableWith(card, self, cost, sources, face) is null) return false;
        if (face.Definition(card, self, ctx) is not { } definition) return false;
        return Targeting.TargetFeasibility.HasLegalTargets(definition, ctx);
    }

    /// <summary>
    /// The back face of a modal double-faced card. A land face is played only
    /// when a land play is available (CR 305.2); a spell face is cast at
    /// sorcery speed for its own cost.
    /// </summary>
    private static bool IsBackFaceLegal(
        CastOption option, Player self, GameContext ctx, bool sorceryWindow, IReadOnlyList<ManaSource> sources)
    {
        if (option.Card is not Card { MdfcState.CastableBackFace: { } back }) return false;
        if (back.IsLand) return ctx.LandPlayAvailable;
        // CR 601.3e — casting restrictions read the back face.
        var action = new CastSpellAction(
            option.Card, self, sorceryWindow, option.Zone, targets: null, targetSpec: null, currentStep: ctx.CurrentPhase)
        {
            Face = back.SpellFace(self),
        };
        if (!sorceryWindow) return false;
        var legality = Validator.ValidateAction(action);
        return legality.IsValid
            && CanAfford(option.Card, self,
                AtLeastX(legality) is { } x ? CastOptions.TotalCostOf(option, self, ctx, x) : option.ManaCost, sources);
    }

    /// <summary>
    /// CR 601.2f-h — whether the player can pay <paramref name="cost"/>, the
    /// total cost of casting <paramref name="card"/>: with mana alone, or with
    /// delve, improvise or convoke paying part of it
    /// (<see cref="TotalCostPayments.Plans"/>, the same payments the cast then
    /// asks for) and mana the rest. A permanent tapped for such a payment
    /// makes no mana for the spell. Returns what mana must pay and the sources
    /// left to pay it, or null when the cost cannot be paid.
    /// </summary>
    private static (ManaCost Mana, IReadOnlyList<ManaSource> Sources)? AffordableWith(
        ICard card, Player self, ManaCost cost, IReadOnlyList<ManaSource> sources, IAlternativeCost? alternative)
    {
        // One spend for the cast (CastSpend): what its other costs use makes
        // no mana that would use it too.
        var spend = Majik.Core.Game.CastSpend.For(card, self, alternative);
        if (Usable(spend) is { } all) return (cost, all);
        foreach (var plan in TotalCostPayments.Plans(card, self, cost, alternative))
        {
            if (Usable(spend.Withholding(plan.Tapped), plan.Rest) is { } left) return (plan.Rest, left);
        }
        return null;

        IReadOnlyList<ManaSource>? Usable(ManaSpendContext under, ManaCost? rest = null)
        {
            var usable = sources.Select(s => s.For(under)).OfType<ManaSource>().ToList();
            return CanAfford(card, self.SpendablePool(under), self, rest ?? cost, usable) ? usable : null;
        }
    }

    /// <summary>The X to price a cast with: the smallest it can be announced
    /// with when that is above 0, else none.</summary>
    private static int? AtLeastX(ValidationResult legality) => legality.MinimumX > 0 ? legality.MinimumX : null;

    /// <summary>One untapped permanent's mana capability (each source taps once).</summary>
    private sealed record ManaSource(Permanent Permanent, IReadOnlyList<IManaAbility> Abilities)
    {
        // #3949 — net of what an ability costs in mana (a Signet adds one).
        public int MaxTotal => Abilities.Count == 0 ? 0
            : Abilities.Max(a => a.ManaGenerated.TotalValue - (a.ExtraCost?.Mana?.CheapestTotal ?? 0));

        /// <summary>CR 106.4 — this source with only the abilities whose mana
        /// <paramref name="spend"/> may spend; null when none is left.</summary>
        public ManaSource? For(ManaSpendContext spend)
        {
            var permitted = Abilities.Where(a => spend.Permits((a as ManaAbility)?.SpendRestriction) && !spend.Withholds(a)).ToList();
            return permitted.Count == Abilities.Count ? this : permitted.Count == 0 ? null : new ManaSource(Permanent, permitted);
        }
    }

    private static IReadOnlyList<ManaSource> ManaSources(Player self, ContinuousEffectsService? layers)
    {
        // Same candidate set ManaPaymentResolver.TryAutoSelectSources uses:
        // untapped permanents with an activatable (layer-aware) mana ability.
        var list = new List<ManaSource>();
        foreach (var card in self.Zones.Battlefield.GetCards())
        {
            if (card is not Permanent perm || perm.IsTapped) continue;
            var abilities = Guard<IReadOnlyList<IManaAbility>>(perm, "mana source", () => EffectiveManaAbilities.For(perm, layers)
                .Where(ManaPaymentResolver.CouldActivate)
                // #4115 — a bot does not count a source that costs its last life.
                .Where(a => !self.DeclinesLastLifeFor(a))
                .ToList(), fallback: Array.Empty<IManaAbility>());
            if (abilities.Count > 0) list.Add(new ManaSource(perm, abilities));
        }
        return list;
    }

    /// <summary>
    /// Total mana <paramref name="player"/> could produce right now, colour-blind:
    /// floating pool plus one activation (largest output) of every untapped mana
    /// source — the same candidate set auto-pay uses. Used for the X hint.
    /// </summary>
    public static int PotentialMana(Player player, ContinuousEffectsService? layers) =>
        player.ManaPool.Total + ManaSources(player, layers).Sum(s => s.MaxTotal);


    /// <summary>
    /// CR 601.2g-h — can <paramref name="cost"/> be paid from the floating pool
    /// plus the untapped <paramref name="sources"/> (each activated at most once)?
    /// Coloured and {C} pips are matched exactly by the bounded search auto-pay
    /// uses (<see cref="ManaPaymentResolver.CanPayFrom"/>), so a dual land is
    /// not "spent" on the wrong colour; generic takes any leftover output
    /// (CR 106.1c / 107.4b). A Phyrexian pip is paid
    /// with its colour or 2 life (CR 107.4f): each split is checked.
    /// Approximations: spend restrictions on
    /// floating mana and the "spend as any
    /// colour" permission are ignored. An ability that costs mana (a filter
    /// land, a Signet) is charged its cost (#3949); one that costs life counts
    /// as its output.
    /// </summary>
    // CR 106.4 — casting reads the sources and the floating pool under the
    // spell's spend, as the payment does: Ancient Ziggurat's coloured mana
    // pays only a creature spell, Cavern of Souls' only through its {C}
    // otherwise (#3726).
    private static bool CanAfford(ICard card, Player self, ManaCost cost, IReadOnlyList<ManaSource> sources)
    {
        var spend = ManaSpendContext.ForProspectiveCast(card, self);
        var usable = sources.Select(s => s.For(spend)).OfType<ManaSource>().ToList();
        return CanAfford(card, self.SpendablePool(spend), self, cost, usable);
    }

    private static bool CanAfford(ICard card, ManaCounts pool, Player self, ManaCost cost, IReadOnlyList<ManaSource> sources)
    {
        if (pool.CanPay(cost)) return true;
        // The least mana that can pay it (a {2/W} pip as one {W}); a Phyrexian pip may be life.
        if (pool.Total + sources.Sum(s => s.MaxTotal) < cost.CheapestTotal - cost.PhyrexianPips.Count) return false;

        // CR 107.4f / 119.4 — each Phyrexian pip is paid with mana of its
        // colour or 2 life (#3885): the cost is payable when some split of its
        // pips has life the player can pay (losing the game is legal) and the
        // rest is payable as a plain cost by the same search. A hybrid pip
        // (CR 107.4e) goes through the payment search, which pays each with
        // one of its halves.
        if (cost.PhyrexianPips.Count > 0)
        {
            return cost.PhyrexianSplits().Any(split =>
                Majik.Core.Rules.LifePayment.CanPay(self, 2 * split.Count)
                && CanAfford(card, pool, self, cost.PayPhyrexian(split), sources));
        }

        // The same bounded search auto-pay uses (issue 3608): its work is
        // fixed by the cost, not by the number of sources, so a hand of
        // unaffordable cards on a large board stays cheap.
        // A search over its budget has not shown the cost is unpayable
        // (issue 3611): the card stays offered, and the miss is reported.
        var check = ManaPaymentResolver.CheckPayFromAbilities(pool, sources.Select(s => s.Abilities).ToList(), cost,
            self.SpendablePool(Majik.Core.Mana.ManaSpendContext.None));
        if (check != PaymentSearchAnswer.Unknown) return check == PaymentSearchAnswer.Pays;
        GameFacade.ReportContainedFaultOnce(card, "PriorityLegalActions:payment-budget",
            new PaymentSearchBudgetExceededException(
                $"the payment search for {card.Name} ({cost}) exceeded its budget of {ManaPaymentResolver.EffectiveSearchBudget} states"),
            $"affordability of {card.Name} unknown; the card is offered and its payment is chosen at the mana prompt");
        return true;
    }
}
