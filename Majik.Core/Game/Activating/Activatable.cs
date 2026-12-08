using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game.Proposals;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;

namespace Majik.Core.Game.Activating;

/// <summary>
/// CR 602.1, 606.1 — what a player activates: an activated ability, or a
/// loyalty ability, which is one whose cost is a change in loyalty. The stages
/// of <see cref="ActivationPipeline"/> are the same for both; what differs is
/// here.
/// </summary>
internal abstract class Activatable
{
    public static Activatable Of(IActivatedAbility ability) => new Printed(ability);

    public static Activatable Of(LoyaltyAbility ability) => new Loyalty(ability);

    /// <summary>The object whose ability it is (CR 113.7).</summary>
    public abstract object Source { get; }

    public string SourceName => (Source as ICard)?.Name ?? "that ability";

    /// <summary>The activation cost as printed (CR 602.1a).</summary>
    public abstract IReadOnlyList<ICost> Costs { get; }

    public abstract IReadOnlyList<TargetRequest> TargetRequests { get; }

    public abstract DamageDivisionSpec? DamageDivision { get; }

    /// <summary>CR 602.5 — why <paramref name="activator"/> may not begin to
    /// activate it now; null when they may.</summary>
    public abstract ActivationRefusal? WhyNot(Player activator, GameContext game);

    /// <summary>The announced choices are also kept where the ability's effects
    /// read them; the journal puts back what was there (CR 732.1).</summary>
    public virtual void KeepChoices(ProposalJournal journal) { }

    public virtual void Chose(IReadOnlyList<IReadOnlyList<object>> targets) { }

    public virtual void Announced(int x) { }

    public virtual void Divided(IReadOnlyList<DamageAllocation> division) { }

    /// <summary>CR 602.2a — the object that goes on the stack, with what the
    /// proposal chose.</summary>
    public abstract ActivatedAbility ToStackObject(ActivationProposal proposal);

    /// <summary>CR 602.5b — remember that it was activated this turn, where
    /// it may be activated only once in one.</summary>
    public virtual void CountUse(GameContext game) { }

    /// <summary>CR 601.2i — what is announced once it is on the stack.</summary>
    public virtual void Activated(ActivationProposal proposal, ActivatedAbility onStack, IEventBus events)
    {
        events.Publish(new AbilityActivatedEvent(onStack));
        // CR 115.1b, 702.21a — its targets become targeted.
        var targets = ActivationProposal.Wrapped(proposal.Targets);
        if (targets.Count > 0) events.Publish(new TargetsChosenEvent(onStack, targets));
    }

    private sealed class Printed(IActivatedAbility ability) : Activatable
    {
        private readonly ActivatedAbility? _concrete = ability as ActivatedAbility;

        public override object Source => ability.Source;

        public override IReadOnlyList<ICost> Costs => ability.Costs;

        public override IReadOnlyList<TargetRequest> TargetRequests =>
            _concrete?.TargetRequests ?? Array.Empty<TargetRequest>();

        public override DamageDivisionSpec? DamageDivision => _concrete?.DamageDivision;

        public override ActivationRefusal? WhyNot(Player activator, GameContext game)
        {
            // An effect that says it can't be activated (Pithing Needle, a
            // land under Blood Moon).
            if (ActivatedAbilityRestrictions.IsActivatedAbilityRestricted(ability))
                return new("Its abilities can't be activated",
                    $"Cannot activate {SourceName}: an effect says it can't be activated (CR 602.5c).");
            // CR 113.6 / 602.5d — the zone it works from, "activate only if",
            // "activate only as a sorcery".
            if (ActivationLegality.Check(ability, activator, game) is not { IsValid: false } illegal) return null;
            var brief = !ability.CanActivateNow() || _concrete?.CanActivateNow(game) == false ? "Its condition isn't met"
                : ability.IsSorcerySpeed && !ActivationLegality.SorceryWindow(game, activator) ? "Only as a sorcery"
                : "Can't activate now";
            return new(brief, $"Cannot activate {SourceName}: {illegal.ErrorMessage}.");
        }

        public override void KeepChoices(ProposalJournal journal)
        {
            if (_concrete is not null) journal.Record(_concrete.RestoreChoicesAsNow());
        }

        // A factory's effect may have captured this ability, not the object on
        // the stack, and reads its choices here (Agatha's Soul Cauldron).
        public override void Chose(IReadOnlyList<IReadOnlyList<object>> targets)
        {
            if (targets.Count > 0) _concrete?.SetChosenTargets(targets);
        }

        public override void Announced(int x) => _concrete?.SetChosenX(x);

        public override void Divided(IReadOnlyList<DamageAllocation> division) =>
            _concrete?.SetChosenDamageDivision(division);

        public override void CountUse(GameContext game)
        {
            if (_concrete is { OnceEachTurn: true, Source: Card card })
                card.NoteActivatedOnTurn(_concrete.Label ?? _concrete.Id.ToString(), game.TurnNumber);
        }

        public override ActivatedAbility ToStackObject(ActivationProposal proposal)
        {
            var costs = proposal.Costs.ToList();
            // CR 602.2a — the object on the stack has the same effects, targets
            // and riders as the ability activated. A new field of
            // ActivatedAbility is mirrored here, or the stack object is a stub.
            var onStack = new ActivatedAbility(
                source: ability.Source,
                controller: proposal.Activator,
                targets: ActivationProposal.Wrapped(proposal.Targets),
                costs: costs,
                effects: _concrete?.Effects,
                targetRequests: _concrete?.TargetRequests,
                sorcerySpeed: ability.IsSorcerySpeed,
                canActivateCheck: _concrete?.CanActivateCheck,
                canActivateCheckCtx: _concrete?.CanActivateCheckCtx,
                damageDivision: _concrete?.DamageDivision)
            {
                Label = _concrete?.Label,
                KeywordName = _concrete?.KeywordName,
            };
            // CR 701.27f — how often its source had transformed as it went on the stack.
            onStack.SourceTransformsWhenActivated = (ability.Source as Card)?.MdfcState?.TransformCount;
            onStack.SourceObject = proposal.SourceObject;
            onStack.CostSacrifice = costs.OfType<IRecordsSacrifice>().Select(c => c.Record).FirstOrDefault(r => r is not null);
            onStack.CostReturn = costs.OfType<IRecordsReturnedAttacker>().Select(c => c.Record).FirstOrDefault(r => r is not null);
            // CR 602.2b / 400.7 — the targets as the objects they were when
            // chosen, which was before the costs were paid.
            if (_concrete is { ChosenTargets.Count: > 0 }) onStack.KeepTargetsOf(_concrete);
            if (_concrete?.ChosenX is { } x) onStack.SetChosenX(x);
            if (_concrete?.ChosenDamageDivision is { } division) onStack.SetChosenDamageDivision(division);
            onStack.SetActivatedFrom(ability.Id);
            if (_concrete?.GrantedFrom is { } grantedFrom) onStack.MarkGrantedFrom(grantedFrom);
            return onStack;
        }

        public override void Activated(ActivationProposal proposal, ActivatedAbility onStack, IEventBus events)
        {
            base.Activated(proposal, onStack, events);
            if (proposal.Costs.Count > 0) events.Publish(new CostsPaidEvent(onStack, proposal.Costs.ToList()));
        }
    }

    private sealed class Loyalty(LoyaltyAbility ability) : Activatable
    {
        public override object Source => ability.Source;

        public override IReadOnlyList<ICost> Costs => [new LoyaltyCost(ability)];

        public override IReadOnlyList<TargetRequest> TargetRequests => ability.TargetRequests;

        public override DamageDivisionSpec? DamageDivision => ability.DamageDivision;

        public override ActivationRefusal? WhyNot(Player activator, GameContext game)
        {
            var window = ActivationLegality.SorceryWindow(game, activator);
            var may = ability.CanActivate();
            if (may && window && ability.Source.Zone == Zones.ZoneType.Battlefield
                && ReferenceEquals(ability.Source.Controller, activator)) return null;

            var message = may
                ? $"Cannot activate {SourceName}'s loyalty ability: only your own permanent's, in your main phase with the stack empty (CR 606.3)."
                : $"Cannot activate {SourceName}'s loyalty ability: one a turn, with loyalty enough to pay it, and no effect that forbids it (CR 606.3, 606.6).";
            // On another player's turn the timing is the reason: the
            // once-a-turn mark is cleared at its controller's turn (CR 606.3).
            var brief = !window && !ReferenceEquals(game.ActivePlayer, activator) ? "Only as a sorcery"
                : ActivatedAbilityRestrictions.IsLoyaltyAbilityRestricted(ability) ? "Its abilities can't be activated"
                : ability.Source.LoyaltyAbilityActivatedThisTurn ? "Loyalty ability already used this turn"
                : !window ? "Only as a sorcery"
                // CR 606.6 — a negative cost can't be paid with too little loyalty.
                : !may ? "Not enough loyalty"
                : "Can't activate now";
            return new(brief, message);
        }

        public override ActivatedAbility ToStackObject(ActivationProposal proposal)
        {
            var onStack = new ActivatedAbility(
                source: ability.Source,
                controller: proposal.Activator,
                targets: ActivationProposal.Wrapped(proposal.Targets),
                costs: null,
                effects: ability.Effects,
                targetRequests: ability.TargetRequests.Count > 0 ? ability.TargetRequests : null,
                sorcerySpeed: true,
                damageDivision: ability.DamageDivision)
            {
                RaisedLoyaltyAsCost = ability.LoyaltyChange > 0,
            };
            if (proposal.Targets.Count > 0) onStack.SetChosenTargets(proposal.Targets);
            if (proposal.Division is { } division) onStack.SetChosenDamageDivision(division);
            return onStack;
        }
    }
}
