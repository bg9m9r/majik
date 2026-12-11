using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Targeting;

/// <summary>
/// Who is choosing or holding a target, and for what: the controller of the
/// spell or ability (CR 115.1, 601.2c, 602.2b, 603.3d), its
/// <paramref name="Source"/> (the spell's card, or the ability or its source,
/// whose qualities protection and "hexproof from" read, CR 702.11e, 702.16b),
/// whether the source is the card of a spell being cast or resolving (a spell
/// can't target itself, CR 115.5) and the X announced for it (CR 601.2b).
/// </summary>
public sealed record TargetChooser(Player Controller, object? Source = null, bool SourceIsSpell = false, int? X = null)
{
    /// <summary>The spell object itself, when it is on the stack (CR 115.5: it
    /// can't target itself). Compared by object, not by card: a copy shares its
    /// card with the spell it copies and may target that spell (CR 707.10).
    /// When unset, <see cref="SourceIsSpell"/> compares the card (a spell being
    /// cast is the only spell with that card).</summary>
    public object? Self { get; init; }

    /// <summary>A triggered ability's "that player" for this firing
    /// (<see cref="SelectorView.ThatPlayer"/>).</summary>
    public Player? ThatPlayer { get; init; }

    /// <summary>The source object when the ability entered the stack (CR 400.7, 707.10b).</summary>
    internal ObjectRef? SourceObject { get; init; }
}

/// <summary>
/// #4601 (structural step 7.4) — the one evaluation of a
/// <see cref="TargetSpec"/>. Every place the engine asks about a target reads
/// it from here:
/// <list type="bullet">
///   <item>the candidates a spell or ability offers as it is cast, activated or
///   put on the stack (CR 601.2c, 602.2b, 603.3d), which are also exactly what
///   the prompt carries and so what a client highlights
///   (<see cref="TargetCollection.CollectAsync"/>);</item>
///   <item>whether it can be cast or activated at all, as far as its targets go
///   (the dry run, <see cref="TargetFeasibility"/>);</item>
///   <item>whether a chosen target is still legal as the spell or ability
///   resolves (CR 608.2b): <see cref="StillLegal(TargetSpec, HeldTarget, GameContext?, TargetChooser)"/>, used by every spell and
///   every activated, loyalty and triggered ability on the stack.</item>
/// </list>
/// <para>A candidate is an object the spec's <see cref="TargetSpec.Filter"/>
/// picks out that the chooser can target (CR 115.4: hexproof, shroud,
/// protection, <see cref="TargetCandidateService.IsTargetableBy"/>), that is
/// of the kind the phrase names (<see cref="TargetCandidateService.IsLegalChoice"/>),
/// that is not the spell itself (CR 115.5) and, for "another", not the source.
/// The rules relating one requirement's targets to another's ("any other
/// target", "that player controls") are applied by the collection on top of
/// this pool (CR 601.2c).</para>
/// <para><c>TargetSpecGuardTests</c> fails when target legality is evaluated
/// anywhere else.</para>
/// </summary>
public static class TargetEvaluator
{
    /// <summary>The candidates for <paramref name="spec"/> as
    /// <paramref name="chooser"/> sees <paramref name="game"/> now.</summary>
    public static IReadOnlyList<object> Candidates(TargetSpec spec, GameContext game, TargetChooser chooser)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(chooser);
        var pool = Pool(spec, game, chooser);
        List<object>? kept = null;
        for (var i = 0; i < pool.Count; i++)
        {
            var admitted = Admits(spec, pool[i], chooser);
            if (admitted && kept is null) continue;
            if (kept is null)
            {
                kept = new List<object>(pool.Count);
                for (var j = 0; j < i; j++) kept.Add(pool[j]);
            }
            if (admitted) kept.Add(pool[i]);
        }
        return kept ?? pool;
    }

    /// <summary>The objects the spec's filter picks out, before the per-object
    /// checks (<see cref="Admits"/>). The collection unions this with the
    /// earlier requirement's pool for "any other target".</summary>
    public static IReadOnlyList<object> Pool(TargetSpec spec, GameContext game, TargetChooser chooser)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var view = new SelectorView(game, chooser.Controller, chooser.X) { Source = chooser.Source, ThatPlayer = chooser.ThatPlayer };
        if (spec.Filter is not ZoneSelector { Zone: Zones.ZoneType.Battlefield } battlefield) return spec.Filter.Select(view);
        var scope = new Effects.LiveScope(view.SourceCard as Cards.Permanent, chooser.Controller, chooser.Controller.Game?.Services.Effects)
            { TargetSource = chooser.SourceObject };
        return [.. game.AllPlayers.SelectMany(player => player.Zones.Battlefield.GetCards().OfType<Cards.Permanent>())
            .Where(permanent => Effects.LiveDefinition.Matches(battlefield.Filter, scope, permanent))];
    }

    /// <summary>The per-object half of the evaluation: the chooser can target
    /// <paramref name="o"/> (CR 115.4, 702.11, 702.16, 702.18), it is of the kind
    /// the phrase names when the phrase is the filter (CR 115.1), it is not the spell itself (CR 115.5) and,
    /// for "another", not the source.</summary>
    public static bool Admits(TargetSpec spec, object o, TargetChooser chooser)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(o);
        if (chooser.Self is not null ? ReferenceEquals(o, chooser.Self)
            : chooser.SourceIsSpell && chooser.Source is not null
              && o is Majik.Core.Spells.ISpell self && ReferenceEquals(self.Card, chooser.Source)) return false;
        if (spec.Rules.NotItsSource && (chooser.SourceObject is { } origin && o is Card card
            ? card.Ref == origin : ReferenceEquals(o, chooser.Source))) return false;
        if (!TargetCandidateService.IsTargetableBy(o, chooser.Controller, chooser.Source)) return false;
        // CR 115.1 — the kind the phrase names. A gathered or fixed pool is the
        // filter itself (a card's own pool may hold what the phrase reader does
        // not model), so the phrase is read only when it is the filter.
        return spec.Filter is ZoneSelector { Zone: Zones.ZoneType.Battlefield } or CustomSelector or ObjectsSelector or DefendingPlayerSelector
            || TargetCandidateService.IsLegalChoice(o, spec.Description, chooser.Controller);
    }

    /// <summary>Whether <paramref name="target"/> is a candidate for
    /// <paramref name="spec"/> now (the same evaluation as
    /// <see cref="Candidates"/>).</summary>
    public static bool IsCandidate(TargetSpec spec, object target, GameContext game, TargetChooser chooser)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!Admits(spec, target, chooser)) return false;
        return Pool(spec, game, chooser).Any(c => Majik.Core.Stack.StackEntry.SameTarget(c, target));
    }

    /// <summary>
    /// CR 608.2b — whether <paramref name="target"/>, chosen for
    /// <paramref name="spec"/>, is still legal as its spell or ability
    /// resolves: it is still the object that was chosen (CR 400.7,
    /// <see cref="HeldTarget.Current"/>) and that object is still a candidate
    /// (<see cref="IsCandidate"/>), judged now for the spell's or ability's
    /// controller.
    /// </summary>
    public static bool StillLegal(TargetSpec spec, HeldTarget target, GameContext? game, TargetChooser chooser)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Current is { } now && StillLegal(spec, now, game, chooser);
    }

    /// <summary>
    /// The second half of <see cref="StillLegal(TargetSpec, HeldTarget, GameContext?, TargetChooser)"/>,
    /// for an object a spell or ability has already resolved its target to (what
    /// its effects are handed) and for a prospective new target (CR 115.7):
    /// still a candidate. With no game to judge in (a direct resolution outside
    /// a game) only the per-object half applies.
    /// </summary>
    public static bool StillLegal(TargetSpec spec, object target, GameContext? game, TargetChooser chooser)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(target);
        if (target is Majik.Core.Spells.IllegalTarget) return false;
        return game is null ? Admits(spec, target, chooser) : IsCandidate(spec, target, game, chooser);
    }

    /// <summary>CR 115.3, 115.7 — one replacement in a target group must satisfy its
    /// requirement and leave the group's other choices distinct. Unchanged picks can be illegal.</summary>
    internal static bool CanReplace(TargetSpec spec, IReadOnlyList<object> picks, int index,
        object replacement, GameContext? game, TargetChooser chooser)
    {
        if ((uint)index >= (uint)picks.Count || picks.Any(pick => Stack.StackEntry.SameTarget(pick, replacement)))
            return false;
        if (!StillLegal(spec, replacement, game, chooser)) return false;
        var proposed = picks.Select((pick, i) => i == index ? replacement : pick).ToArray();
        return ReferenceEquals(Decisions.ChooseTargets.TogetherLegal(proposed, spec.Description), proposed);
    }

    /// <summary>
    /// The dry run for one requirement (CR 601.2c, 602.2b): at least
    /// <see cref="TargetSpec.Min"/> candidates exist. "Up to" needs none.
    /// </summary>
    public static bool HasEnough(TargetSpec spec, GameContext game, TargetChooser chooser) =>
        spec.Min <= 0 || Candidates(spec, game, chooser).Count >= spec.Min;

    /// <summary>
    /// CR 608.2b for an ability's targets as it resolves, by requirement: each
    /// slot's targets that are still legal, as the objects they are now, and
    /// whether the ability resolves at all. It does not when it has targets and
    /// every one of them is illegal; "up to" with none chosen still resolves.
    /// A target is illegal once it is no longer the object that was chosen
    /// (CR 400.7), whether or not a requirement was recorded for its slot.
    /// </summary>
    /// <param name="requests">The ability's requirements, one per slot.</param>
    /// <param name="chosen">The targets it holds.</param>
    public static (IReadOnlyList<IReadOnlyList<object>> Legal, bool Resolves) Recheck(
        IReadOnlyList<TargetRequest> requests,
        HeldTargets chosen,
        GameContext? game,
        TargetChooser chooser)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(chosen);
        var slots = chosen.Slots;
        var legal = new IReadOnlyList<object>[slots.Count];
        var anyChosen = false;
        var anyLegal = false;
        var changed = false;
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot.Count > 0) anyChosen = true;
            var kept = new List<object>(slot.Count);
            foreach (var target in slot)
            {
                // The object it is now (CR 708.8: a card other than the one
                // chosen, for a permanent turned face up), if still legal.
                if (target.Current is not { } now) continue;
                // A slot with no requirement recorded has nothing else to be judged by.
                if (i < requests.Count && !StillLegal(requests[i].Spec, now, game, chooser)) continue;
                kept.Add(now);
            }
            anyLegal |= kept.Count > 0;
            var asChosen = chosen.Chosen[i];
            if (kept.Count == slot.Count && kept.Count == asChosen.Count
                && kept.Zip(asChosen).All(p => ReferenceEquals(p.First, p.Second)))
            {
                legal[i] = asChosen;
                continue;
            }
            changed = true;
            legal[i] = kept;
        }
        return (changed ? legal : chosen.Chosen, !anyChosen || anyLegal);
    }

    /// <summary>
    /// As <see cref="Recheck(IReadOnlyList{TargetRequest}, HeldTargets, GameContext?, TargetChooser)"/>,
    /// for targets a resolving ability has already resolved to objects (the
    /// ones its effects were handed): each is judged by its requirement alone.
    /// </summary>
    public static (IReadOnlyList<IReadOnlyList<object>> Legal, bool Resolves) Recheck(
        IReadOnlyList<TargetRequest> requests,
        IReadOnlyList<IReadOnlyList<object>> chosen,
        GameContext? game,
        TargetChooser chooser)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(chosen);
        var legal = new IReadOnlyList<object>[chosen.Count];
        var anyChosen = false;
        var anyLegal = false;
        var changed = false;
        for (var i = 0; i < chosen.Count; i++)
        {
            var slot = chosen[i] ?? Array.Empty<object>();
            if (slot.Count > 0) anyChosen = true;
            if (i >= requests.Count)
            {
                // A slot with no requirement recorded: nothing to judge it by.
                legal[i] = slot;
                anyLegal |= slot.Count > 0;
                continue;
            }
            var spec = requests[i].Spec;
            var kept = slot.Where(t => t is not null && StillLegal(spec, t, game, chooser)).ToList();
            if (kept.Count != slot.Count) changed = true;
            anyLegal |= kept.Count > 0;
            legal[i] = kept.Count == slot.Count ? slot : kept;
        }
        return (changed ? legal : chosen, !anyChosen || anyLegal);
    }
}
