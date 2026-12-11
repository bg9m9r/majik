using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Payments;

/// <summary>Resources that remain during CR 601.2g-h. Advancing a payment changes
/// this snapshot and returns the exact choice to apply during the live activation.</summary>
internal sealed record ManaPaymentState(Player Payer, ManaPool Pool, int Life, int Energy)
{
    public ImmutableHashSet<ICard> Tapped { get; private init; } = ImmutableHashSet<ICard>.Empty;
    public ImmutableHashSet<ICard> Unavailable { get; private init; } = ImmutableHashSet<ICard>.Empty;
    // An opaque cost reserves its source for the whole sequence. Reserve and
    // removal differ: exerting a land leaves it on the battlefield (CR 701.43).
    public ImmutableHashSet<ICard> ReservedByOpaqueCost { get; private init; } = ImmutableHashSet<ICard>.Empty;
    internal bool IsUnavailable(ICard source) => Unavailable.Contains(source) || ReservedByOpaqueCost.Contains(source);
    public ImmutableDictionary<(ICard, CounterType), int> CounterChanges { get; private init; } =
        ImmutableDictionary<(ICard, CounterType), int>.Empty;
    public ImmutableHashSet<(ICard, string)> UsedThisTurn { get; private init; } =
        ImmutableHashSet<(ICard, string)>.Empty;
    public int Damage { get; private init; }
    public bool HasPaidResource { get; private init; }

    public static ManaPaymentState Start(Player payer, ManaPool? pool = null) =>
        new(payer, pool ?? payer.ManaPool, payer.LifeTotal, payer.EnergyCounters);

    public static IManaAbility BaseAbility(IManaAbility ability) =>
        ability switch
        {
            ProjectedManaAbility projected => BaseAbility(projected.Ability),
            DampingSphereCappedManaAbility capped => BaseAbility(capped.Inner),
            _ => ability,
        };

    internal static ISacrificeChoiceCost? SacrificeOf(IManaAbility ability) =>
        (BaseAbility(ability) as ManaAbility)?.SacrificeChoiceCost ?? ability.ExtraCost?.Component as ISacrificeChoiceCost;

    internal static ObjectPayment.Part? CardChoiceOf(IManaAbility ability, Player payer)
    {
        var component = SacrificeOf(ability) ?? (object?)ability.ExtraCost?.Component;
        if (component is IObjectSelectionCost selected) selected.Selection.Bind(payer, ability.Source as ICard);
        return ObjectPayment.Describe(component, payer);
    }

    internal static void ApplyChoice(IManaAbility ability, IReadOnlyList<ICard>? objects)
    {
        if (ability.ExtraCost?.Component is ITapChoiceCost tap)
        {
            tap.ChooseTapped(objects?.Cast<Permanent>().ToList());
            return;
        }
        CardChoiceOf(ability, ability.Controller)?.Choose(objects);
    }

    internal static bool IsOpaque(IManaAbility ability) =>
        ability.HasAdditionalCost && (ability.ExtraCost is null or { Opaque: true })
        && !ability.CostSacrificesOnlyItsSource && BaseAbility(ability) is not ManaAbility { SacrificeChoiceCost: not null };

    public static bool MayRepeat(IManaAbility ability) =>
        !ability.TapsAsCost && !ability.CostSacrificesOnlyItsSource
        && !IsOpaque(ability)
        && BaseAbility(ability) is not ManaAbility { OnceEachTurnLine: not null };

    // One permanent may have several independent costs, even when each ability
    // can only be used once (e.g. tap for mana, then sacrifice the source).
    public static bool CanUseMoreThanOnce(IReadOnlyList<IManaAbility> abilities)
    {
        if (!abilities.Any(a => !a.TapsAsCost)) return false;
        if (abilities.Any(MayRepeat)) return true;
        var tapless = abilities.Where(a => !a.TapsAsCost).ToArray();
        if (abilities.Any(a => a.TapsAsCost && !a.CostSacrificesOnlyItsSource && !IsOpaque(a))) return true;
        var turnLimits = tapless.Where(a => !IsOpaque(a) && !a.CostSacrificesOnlyItsSource)
            .Select(a => (BaseAbility(a) as ManaAbility)?.OnceEachTurnLine).Distinct().Count();
        return turnLimits + (tapless.Any(a => a.CostSacrificesOnlyItsSource || IsOpaque(a)) ? 1 : 0) > 1;
    }

    internal static bool HasVariableOutput(IManaAbility ability) =>
        BaseAbility(ability) is ManaAbility { OutputRead.From: not ManaReadFrom.FixedChoice };

    public static bool NeedsTracking(IManaAbility ability) =>
        BaseAbility(ability) is ManaAbility { ReadsPaymentState: true } || MayRepeat(ability) || IsOpaque(ability)
        || (ability.CostSacrificesOrDiscards && !ability.CostSacrificesOnlyItsSource)
        || ability.ExtraCost is { Life: > 0 } or { Energy: > 0 } or { Component: not null } or { SacrificesWhenEmpty: true };

    public bool CanPayLife(int amount, bool keepLastLife) =>
        (amount == 0 || Life - Damage >= amount && Rules.LifePayment.CanPay(Payer, amount))
        && (!keepLastLife || Life - Damage - amount > 0);

    public bool CanFinish(ManaSpendContext? spend, int reservedLife = 0, bool keepLastLife = false)
    {
        if (spend?.ReusesFixedObject == true) return false;
        var life = reservedLife + (spend?.ReservedLife ?? 0);
        if (!CanPayLife(life, keepLastLife && life > 0)) return false;
        return spend?.ObjectCosts is not { Count: > 0 } costs || ObjectPayment.CanFinish(Payer, costs,
            card => IsUnavailable(card) || Reserved(spend?.Taken, card), spend.Value.ObjectNominations);
    }

    public IEnumerable<(IManaAbility Step, ManaPaymentState After)> Advance(IManaAbility ability,
        ManaSpendContext? spend, IReadOnlyList<ManaUnit>? mana = null, IReadOnlyList<ICard>? objects = null,
        bool keepLastLife = false, int reservedLife = 0, Func<ICard, object>? equivalent = null, int demand = 1,
        IReadOnlyList<ICard>? objectPrefix = null)
    {
        if (ability.Source is not ICard source || IsUnavailable(source)) yield break;
        var price = ability.ExtraCost;
        var original = BaseAbility(ability) as ManaAbility;
        if (HasPaidResource && original is { HasOpaqueCondition: true } or { HasOpaqueOutput: true })
            yield break;
        if (original is { HasOpaqueCondition: true } && !original.OpaqueConditionHolds()) yield break;
        if (original?.ConditionRead is { } condition && !condition.In(this)) yield break;
        var turnLine = original?.OnceEachTurnLine;
        if (turnLine != null && UsedThisTurn.Contains((source, turnLine))) yield break;
        if (ability.TapsAsCost && Tapped.Contains(source)) yield break;

        var life = price is { DamageToController: 0 } ? price.Life : 0;
        var energy = price?.Energy ?? 0;
        reservedLife += spend?.ReservedLife ?? 0;
        var damage = price?.DamageToController ?? 0;
        if (energy > Energy || !CanPayLife(life + reservedLife, keepLastLife && life + damage + reservedLife > 0))
            yield break;
        if (keepLastLife && damage > 0 && Life - Damage - damage - life - reservedLife <= 0) yield break;

        var next = this with
        {
            Life = Life - life,
            Energy = Energy - energy,
            Damage = Damage + damage,
            HasPaidResource = HasPaidResource || life + energy + damage > 0
                || price is { PlacedCounter: not null } or { RemovedCounter: not null }
                || ability.CostSacrificesOnlyItsSource || IsOpaque(ability),
            Tapped = ability.TapsAsCost ? Tapped.Add(source) : Tapped,
            UsedThisTurn = turnLine == null ? UsedThisTurn : UsedThisTurn.Add((source, turnLine)),
        };
        if (price?.RemovedCounter is { } kind && source is Permanent permanent)
        {
            var remaining = permanent.Counters.Count(kind) + CounterChanges.GetValueOrDefault((source, kind));
            if (remaining < 1) yield break;
            next = next.ChangeCounter(source, kind, -1);
            if (price.SacrificesWhenEmpty && remaining == 1)
            {
                if (!CanTake(source, spend)) yield break;
                next = next with { Unavailable = next.Unavailable.Add(source) };
            }
        }
        if (price?.PlacedCounter is { } placed) next = next.ChangeCounter(source, placed, 1);
        if (ability.CostSacrificesOnlyItsSource || IsOpaque(ability))
        {
            if (!CanTake(source, spend)) yield break;
            next = ability.CostSacrificesOnlyItsSource
                ? next with { Unavailable = next.Unavailable.Add(source) }
                : next with { ReservedByOpaqueCost = next.ReservedByOpaqueCost.Add(source) };
        }

        var production = HasPaidResource && original?.OutputRead is { } output
            ? ProjectedManaAbility.WithProduction(ability, output.In(this), spend, demand)
                .SelectMany(projected => Payment.ActivateFrom(Pool, projected, mana))
            : Payment.ActivateFrom(Pool, ability, mana);
        foreach (var (selected, tap) in next.Choices(ability, spend, objects, equivalent, objectPrefix))
        {
            foreach (var (step, pool) in production)
            {
                var after = tap
                    ? next with { Pool = pool, Tapped = next.Tapped.Union(selected) }
                    : next with { Pool = pool, Unavailable = next.Unavailable.Union(selected), HasPaidResource = next.HasPaidResource || selected.Count > 0 };
                yield return (selected.Count == 0 ? step : ProjectedManaAbility.WithCostObjects(step, selected), after);
            }
        }
    }

    private ManaPaymentState ChangeCounter(ICard source, CounterType type, int delta)
    {
        var key = (source, type);
        var change = CounterChanges.GetValueOrDefault(key) + delta;
        return this with { CounterChanges = change == 0 ? CounterChanges.Remove(key) : CounterChanges.SetItem(key, change) };
    }

    private IEnumerable<(IReadOnlyList<ICard> Selected, bool Tap)> Choices(IManaAbility ability,
        ManaSpendContext? spend, IReadOnlyList<ICard>? named, Func<ICard, object>? equivalent, IReadOnlyList<ICard>? prefix)
    {
        var component = ability.ExtraCost?.Component;
        if (CardChoiceOf(ability, Payer) is { } choice)
        {
            var eligible = choice.Eligible.Where(c => CanTake(c, spend)).ToArray();
            prefix ??= [];
            if (prefix.Distinct().Count() != prefix.Count || !prefix.All(eligible.Contains)) yield break;
            var groups = named is not null
                ? choice.Allows(Payer, named) && named.Distinct().Count() == named.Count && named.All(eligible.Contains)
                    ? [named] : Array.Empty<IReadOnlyList<ICard>>()
                : choice.Selection is { HasGroupConditions: true } selection
                    ? selection.Groups(Payer, eligible.Cast<Card>().ToArray(), prefix.Cast<Card>().ToArray())
                    : Select(eligible.Where(card => !prefix.Contains(card)), choice.Count - prefix.Count, null, equivalent)
                        .Select(rest => (IReadOnlyList<ICard>)[.. prefix, .. rest]);
            foreach (var group in groups)
                yield return (group, false);
        }
        else if (component is ITapChoiceCost tap)
        {
            var eligible = tap.EligibleToTap(Payer)
                .Where(p => !IsUnavailable(p) && !Tapped.Contains(p) && !Reserved(spend?.Tapped, p) && !Reserved(spend?.Attacking, p))
                .ToList();
            if (tap.Requirement.TotalPower != null)
            {
                var chosen = named == null ? tap.Requirement.Fewest(eligible) : named.OfType<Permanent>().ToList();
                if (chosen != null && (named == null || chosen.Count == named.Count)
                    && chosen.All(eligible.Contains) && tap.Requirement.Refusal(chosen) is null)
                    yield return (chosen, true);
            }
            else
            {
                foreach (var group in Select(eligible, tap.Requirement.Count, named, equivalent))
                    yield return (group, true);
            }
        }
        else if (named is null or { Count: 0 }) yield return ([], false);
    }

    private bool CanTake(ICard card, ManaSpendContext? spend) =>
        !IsUnavailable(card) && !Reserved(spend?.Tapped, card) && !Reserved(spend?.Taken, card);

    private static bool Reserved(IReadOnlyCollection<ICard>? cards, ICard card) =>
        cards?.Contains(card, ReferenceEqualityComparer.Instance) == true;

    internal static IEnumerable<IReadOnlyList<ICard>> Select(IEnumerable<ICard> cards, int count,
        IReadOnlyList<ICard>? named, Func<ICard, object>? equivalent)
    {
        var eligible = cards.ToArray();
        if (count < 0 || count > eligible.Length) yield break;
        if (named != null)
        {
            if (named.Count == count && named.Distinct(ReferenceEqualityComparer.Instance).Count() == count
                && named.All(eligible.Contains))
                yield return named;
            yield break;
        }
        var chosen = new ICard[count];
        foreach (var group in Pick(0, 0)) yield return group;

        IEnumerable<IReadOnlyList<ICard>> Pick(int depth, int start)
        {
            if (depth == count)
            {
                yield return (ICard[])chosen.Clone();
                yield break;
            }
            var seen = equivalent == null ? null : new HashSet<object>();
            for (var i = start; i <= eligible.Length - (count - depth); i++)
            {
                if (seen != null && !seen.Add(equivalent!(eligible[i]))) continue;
                chosen[depth] = eligible[i];
                foreach (var group in Pick(depth + 1, i + 1)) yield return group;
            }
        }
    }
}
