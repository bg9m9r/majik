using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Stack;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Targeting;

internal enum TargetChangeKind
{
    ChooseNew,  // CR 115.7c–d, 707.10c: any number.
    One,        // CR 115.7b: a single position.
    All,        // CR 115.7a: all positions or none.
}

/// <summary>
/// CR 115.7, 400.7 and 707.10c. Each entry in a proposal names a replacement
/// for one announced position, or null to keep that position's held object.
/// The original count and division are choices that travel with the positions.
/// </summary>
internal sealed partial class TargetChange
{
    private readonly IStackObject _item;
    private readonly HeldTargets _original;
    private readonly IReadOnlyList<TargetRequest?> _requests;
    private readonly TargetChooser _chooser;
    private readonly GameContext? _game;
    private readonly (int Slot, HeldTarget Target)[] _positions;

    internal TargetChange(IStackObject item, GameContext? game)
    {
        _item = item;
        (_original, _requests, _chooser) = item switch
        {
            Spell spell => (spell.HeldTargetsForChange(), spell.RetargetRequests ?? [],
                new TargetChooser(spell.Controller, spell.Card, SourceIsSpell: true, X: spell.ChosenX ?? 0)
                    { Self = spell, SourceObject = spell.SourceObject }),
            ActivatedAbility ability => (ability.HeldTargetsForChange, ability.TargetRequests,
                new TargetChooser(ability.Controller, ability.Source, X: (ability as StackActivation)?.ChosenX ?? 0)
                    { Self = ability, SourceObject = ability.SourceObject }),
            TriggeredAbility trigger => (trigger.HeldTargetsForChange, trigger.TargetRequests,
                new TargetChooser(trigger.Controller, trigger.Source as ICard, X: trigger.Firing.CastX ?? 0)
                    { Self = trigger, SourceObject = trigger.SourceObject, ThatPlayer = trigger.TriggeringPlayer }),
            _ => throw new ArgumentException("The stack object must hold changeable targets.", nameof(item)),
        };
        _game = game?.AsSeenBy(_chooser.Controller);
        _positions = _original.Slots.SelectMany((slot, index) => slot.Select(t => (index, t))).ToArray();
    }

    private TargetRequest? Request(int slot) => (uint)slot < (uint)_requests.Count ? _requests[slot] : null;

    private object?[]? Replacement(int position, object target)
    {
        if ((uint)position >= (uint)_positions.Length) return null;
        var proposal = new object?[_positions.Length];
        proposal[position] = target;
        return proposal;
    }

    internal int Position(int slot, int index) =>
        (uint)slot < (uint)_original.Slots.Count && (uint)index < (uint)_original.Slots[slot].Count
            ? _original.Slots.Take(slot).Sum(picks => picks.Count) + index
            : -1;

    internal bool TryReplace(int position, object target, IEventBus? events, Guid? entryId = null) =>
        Replacement(position, target) is { } proposal && TryApply(proposal, TargetChangeKind.One, events, entryId);

    /// <summary>CR 115.7b. The effect supplies the replacement; its controller chooses
    /// which eligible position of the targeted spell or ability to change.</summary>
    internal static async ValueTask RedirectOneToAsync(IStackObject chosen, object replacement, ResolutionContext rc)
    {
        var game = rc.Game;
        var stack = game?.Stack ?? rc.Controller.Game?.Services.Stack;
        if (stack is not null && !stack.Contains(chosen)) return;
        var item = StackEntry.Unwrap(chosen);
        if (item is not (Spell or ActivatedAbility or TriggeredAbility)) return;
        var change = new TargetChange((IStackObject)item, game);
        var positions = Enumerable.Range(0, change._positions.Length).Where(index =>
            change.Validate(change.Replacement(index, replacement)!, TargetChangeKind.One, change._positions.Length)).ToArray();
        if (positions.Length == 0) return;
        var position = positions[0];
        if (positions.Length > 1)
        {
            var labels = positions.Select(index => $"Target {index + 1}: {Describe(change._positions[index].Target.Chosen)}")
                .ToArray();
            var picked = await rc.Decisions.Ask(new ChooseOption(rc.Controller,
                new DecisionContext(DecisionReason.TargetPosition, "Choose a target to change") { View = game }, labels),
                rc.Ct).ConfigureAwait(false);
            position = positions[picked.Single()];
        }
        change.TryReplace(position, replacement, rc.Controller.Game?.Services.EventBus, chosen.Id);
    }

    private object[] Candidates(int slot)
    {
        if (_game is not { } game) return [];
        if (Request(slot) is not { } request)
            return game.AllPlayers.Cast<object>()
                .Concat(game.AllPlayers.SelectMany(player => player.Zones.Battlefield.GetCards()))
                .Where(candidate => Admits(slot, candidate)).ToArray();
        var candidates = TargetEvaluator.Candidates(request.Spec, game, _chooser);
        // The same fallback as target collection for an implicit "any other target".
        if (candidates.Count == 0 && request.DistinctFromRequest is int other && Request(other) is { } earlier)
            candidates = TargetEvaluator.Candidates(request.Spec with { Filter = earlier.Spec.Filter }, game, _chooser);
        return candidates.Where(candidate => !ReferenceEquals(StackEntry.Unwrap(candidate), _item)).ToArray();
    }

    private bool Admits(int slot, object candidate)
    {
        if (ReferenceEquals(StackEntry.Unwrap(candidate), _item) || candidate is Spells.IllegalTarget) return false;
        if (Request(slot) is not { } request)
            return TargetCandidateService.IsTargetableBy(candidate, _chooser.Controller, _chooser.Source);
        return TargetEvaluator.StillLegal(request.Spec, candidate, _game, _chooser)
            || _game is not null && request.DistinctFromRequest.HasValue
                && Candidates(slot).Any(offered => StackEntry.SameTarget(offered, candidate));
    }

    private bool Validate(IReadOnlyList<object?> proposal, TargetChangeKind kind, int prefix, bool offered = false)
    {
        if (proposal.Count != _positions.Length) return false;
        var complete = prefix == _positions.Length;
        var changes = 0;
        var final = new object?[prefix];
        for (var i = 0; i < prefix; i++)
        {
            var (slot, held) = _positions[i];
            var replacement = proposal[i];
            final[i] = replacement ?? held.Current;
            if (replacement is not null)
            {
                changes++;
                if (held.Names(replacement) || !offered && !Admits(slot, replacement)) return false;
            }
            else if (kind == TargetChangeKind.All)
                return false;

            if (final[i] is not { } candidate) continue;
            for (var j = 0; j < i; j++)
            {
                if (proposal[i] is null && proposal[j] is null || final[j] is not { } earlier) continue;
                var other = _positions[j].Slot;
                var request = Request(slot);
                if (MustDiffer(slot, other))
                {
                    if (StackEntry.SameTarget(candidate, earlier) || StackEntry.SameTarget(earlier, candidate))
                        return false;
                }
                if (slot == other && request is not null)
                {
                    var pair = new[] { earlier, candidate };
                    if (!ReferenceEquals(ChooseTargets.TogetherLegal(pair, request.Description), pair))
                        return false;
                }
            }
        }

        if (kind == TargetChangeKind.One && (changes > 1 || complete && changes == 0)) return false;
        if (!complete || changes == 0) return true;

        if (!CountsFit()) return false;

        var controllers = new Dictionary<int, HashSet<Player>>();
        for (var i = 0; i < prefix; i++)
        {
            if (Request(_positions[i].Slot)?.ControlledByRequest is not int by || final[i] is not { } candidate)
                continue;
            if (!controllers.TryGetValue(by, out var named))
            {
                named = final.Where((_, j) => _positions[j].Slot == by).OfType<object>()
                    .Select(TargetCollection.ControllerNamedBy).OfType<Player>().ToHashSet();
                controllers.Add(by, named);
            }
            if (candidate is Permanent permanent && named.Contains(permanent.Controller ?? permanent.Owner!))
                continue;
            if (proposal[i] is not null) return false;

            // A kept target can already be illegal. Only a newly broken
            // relation prevents choosing the proposed replacements (CR 115.7d).
            if (candidate is Permanent kept && by >= 0 && by < _original.Slots.Count
                && _original.Slots[by].Any(target => target.Current is { } prior
                    && ReferenceEquals(TargetCollection.ControllerNamedBy(prior), kept.Controller ?? kept.Owner))
                && Admits(_positions[i].Slot, kept))
                return false;
        }
        return true;
    }

    internal bool TryApply(IReadOnlyList<object?> proposal, TargetChangeKind kind = TargetChangeKind.ChooseNew,
        IEventBus? events = null, Guid? entryId = null)
    {
        if (!Validate(proposal, kind, _positions.Length)) return false;
        if (proposal.All(choice => choice is null)) return true;
        var nextIndex = 0;
        var final = new HeldTargets(_original.Slots.Select(slot =>
            (IReadOnlyList<HeldTarget>)slot.Select(held => proposal[nextIndex++] is { } replacement
                ? HeldTarget.Take(replacement) : held).ToArray()).ToArray());
        var before = _positions.Select(position => position.Target).ToArray();
        switch (_item)
        {
            case Spell spell:
                spell.CommitTargetChange(final, RemapDivision(spell.DamageDivisionSlot, spell.ChosenDamageDivision, final));
                break;
            case ActivatedAbility ability:
                ability.CommitTargetChange(final, RemapDivision(ability.DamageDivision?.TargetSlotIndex,
                    ability.ChosenDamageDivision, final));
                break;
            case TriggeredAbility trigger:
                trigger.CommitTargetChange(final, RemapDivision(trigger.DamageDivision?.TargetSlotIndex,
                    trigger.ChosenDamageDivision, final));
                break;
        }

        if (events is not null)
        {
            // CR 603.2e — an object already targeted by this item does not
            // become its target again on a swap or a repeated target word.
            var added = new List<object>();
            foreach (var candidate in proposal.OfType<object>())
            {
                if (!before.Any(target => target.Names(candidate))
                    && !added.Any(target => StackEntry.SameTarget(target, candidate)))
                    added.Add(candidate);
            }
            OntoTheStack.TargetsChanged(events, _item, added, entryId);
        }
        return true;
    }

    private IReadOnlyList<DamageAllocation>? RemapDivision(int? dividedSlot, IReadOnlyList<DamageAllocation>? division,
        HeldTargets final)
    {
        if (dividedSlot is not int slot || division is null) return division;
        var original = _original.Slots[slot];
        return division.Select(share =>
        {
            var position = share.TargetSlotPosition;
            return (uint)position < (uint)original.Count && !ReferenceEquals(original[position], final.Slots[slot][position])
                ? share with { Target = final.Slots[slot][position].Chosen }
                : share;
        }).ToArray();
    }

    /// <summary>CR 115.7e. Distinct-target offers have a legal completion.
    /// Keeping is available at each position where a completion still exists;
    /// otherwise an empty answer discards the whole proposal.</summary>
    internal async ValueTask ChooseAsync(Player player, IDecisions decisions, bool isCopy, CancellationToken ct,
        TargetChangeKind kind = TargetChangeKind.ChooseNew, IEventBus? events = null, Guid? entryId = null)
    {
        if (_game is null || _positions.Length == 0 || !CountsFit()) return;
        var proposal = new object?[_positions.Length];
        var pools = _original.Slots.Select((slot, i) => slot.Count == 0 || isCopy && Request(i) is null
            ? [] : Candidates(i)).ToArray();

        var offers = MatchOffers(pools, kind, out bool impossible);
        if (impossible) return;
        var card = _chooser.Source as ICard;
        var view = _game.AsSeenBy(player);
        for (var i = 0; i < proposal.Length; i++)
        {
            var (slot, held) = _positions[i];
            offers?.Matching.FindOffers(i);
            bool canKeep = offers is null ? AllowsProposal(proposal, kind, i + 1, pools)
                : kind != TargetChangeKind.All && offers.Matching.Available(offers.Keep[i]);
            var offered = new List<object>();
            for (int j = 0; j < pools[slot].Length; j++)
            {
                var candidate = pools[slot][j];
                if (held.Names(candidate))
                {
                    if (isCopy && canKeep) offered.Add(candidate);
                    continue;
                }
                proposal[i] = candidate;
                bool possible = offers is null ? AllowsProposal(proposal, kind, i + 1, pools)
                    : offers.Matching.Available(offers.Candidates[i][j]);
                if (possible) offered.Add(candidate);
            }
            proposal[i] = null;
            if (offered.Count == 0)
            {
                if (!canKeep) return;
                offers?.Matching.Take(i, offers.Keep[i]);
                continue;
            }
            var request = Request(slot) ?? TargetRequest.For(TargetSpec.Among("target", pools[slot]));
            var name = (card?.Name ?? "Ability") + (isCopy ? " (copy)" : "");
            var description = $"{name}: new target for \"{request.Description}\" ({i + 1}/{proposal.Length})";
            if (isCopy)
                description += canKeep ? $" — choose none to keep {Describe(held.Chosen)}" : " — choose none to keep all original targets";
            if (offers is null && proposal.Length > 2)
                description += " - if the final choices are illegal, keep all original targets";
            var bot = isCopy && card is not null
                ? new SpellCopyRetarget(card, held.Current is { } current && Admits(slot, current) ? [current] : [],
                    slot, _requests.Count) { SinglePosition = true }
                : null;
            var required = !isCopy && kind == TargetChangeKind.All;
            var prompt = request.WithCandidates(offered) with
            {
                MinTargets = required ? 1 : 0,
                MaxTargets = 1,
                Description = description,
                CopyRetarget = bot,
            };
            var answer = await decisions.Ask(new ChooseTargets(player,
                new DecisionContext(DecisionReason.Targets, description) { View = view, Intent = prompt.Intent }, prompt),
                ct).ConfigureAwait(false);

            var selected = answer.SingleOrDefault();
            proposal[i] = selected is not null && !held.Names(selected) ? selected : null;
            if (proposal[i] is null && !canKeep) return;
            if (offers is not null)
            {
                int choice = proposal[i] is null ? offers.Keep[i] :
                    offers.Candidates[i][Array.IndexOf(pools[slot], selected!)];
                offers.Matching.Take(i, choice);
            }
        }

        if (proposal.Any(choice => choice is not null)) TryApply(proposal, kind, events, entryId);
    }

    private static string Describe(object target) => target switch
    {
        Player player => player.Name,
        ICard card => card.Name,
        Spells.ISpell spell => spell.Card.Name,
        _ => target.ToString() ?? "",
    };
}
