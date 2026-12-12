using System.Reflection;
using Majik.Core.CardText;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.Core.Api.Tests.Families;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>The readings the grammar makes of the pilot slice, by the node they hold (L7, L11). The distinct trees are read once.</summary>
public static class PilotReadings
{
    /// <summary>Every distinct tree the grammar reads whole from a line of the slice.</summary>
    public static IReadOnlyList<ActivatedAbilityDef> Trees { get; } = [.. PilotSlice.Lines
        .Select(l => Grammar.Engine.ReadLine<ActivatedAbilityDef>(l.Printed, l.Card, out _))
        .OfType<ActivatedAbilityDef>().Distinct()];

    /// <summary>The nodes of a tree, each one a reading of the family that reads its kind: costs, targets, effects with what they affect and
    /// how much, for how long, which keywords, and the filters of the groups and costs.</summary>
    public static IEnumerable<object> Nodes(ActivatedAbilityDef tree)
    {
        yield return tree;
        foreach (var cost in tree.Costs)
        {
            yield return cost;
            if (cost is CostDef.Sacrifice sacrifice) yield return sacrifice.Filter;
        }

        foreach (var target in tree.Targets) yield return target;
        foreach (var node in EffectNodes(tree.Effect)) yield return node;
    }

    internal static IEnumerable<object> EffectNodes(EffectDef effect)
    {
        yield return effect;
        switch (effect)
        {
            case EffectDef.Sequence sequence:
                foreach (var step in sequence.Steps)
                foreach (var node in EffectNodes(step))
                    yield return node;
                break;
            case EffectDef.ModifyPt pump:
                yield return pump.Who;
                if (pump.Who is Affected.Each each) yield return ((ZoneSelector)each.Filter).Filter;
                yield return pump.Power;
                yield return pump.Toughness;
                yield return pump.Duration;
                break;
            case EffectDef.GrantKeywords grant:
                yield return grant.Who;
                if (grant.Who is Affected.Each granted) yield return ((ZoneSelector)granted.Filter).Filter;
                foreach (var keyword in grant.Keywords) yield return keyword;
                yield return grant.Duration;
                break;
        }
    }

    public static IEnumerable<T> Of<T>() => Trees.SelectMany(Nodes).OfType<T>().Distinct();
}

/// <summary>A copy of a record with one property set, by the property's name: the mutation of a node whose constructor allows only the
/// value it was read with.</summary>
public static class Mutant
{
    public static T With<T>(T node, string property, object? value)
        where T : class
    {
        var clone = (T)typeof(object).GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(node, null)!;
        var type = node.GetType();
        while (type is not null)
        {
            var field = type.GetField($"<{property}>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
            if (field is not null)
            {
                field.SetValue(clone, value);
                return clone;
            }

            type = type.BaseType;
        }

        throw new InvalidOperationException($"{node.GetType().Name} has no property {property}.");
    }
}

/// <summary>
/// The proof of a node family that has no frame of its own: the node is put into the smallest activated ability that holds it
/// (<see cref="Wrap"/>) and played through <see cref="AbilityRun"/>, the real frame, in a real game. What the game must show is
/// computed from the tree, so a mutant of the node, played in the scene of the original, fails.
/// </summary>
public abstract class TreeProof<TNode> : INodeProof<TNode>
    where TNode : notnull, IEquatable<TNode>
{
    public abstract string FamilyId { get; }

    public virtual IEnumerable<TNode> PoolReadings => PilotReadings.Of<TNode>();

    public IEnumerable<TNode> Cases => PoolReadings;

    public virtual string PartitionOf(TNode node) => "";

    /// <summary>The smallest ability that holds the node.</summary>
    public abstract ActivatedAbilityDef Wrap(TNode node);

    public abstract IEnumerable<TNode> Mutations(TNode node);

    private const string Reading = "tree-proof-reading";

    public void Arrange(TNode node, Scene scene)
    {
        scene.Facts[Reading] = node;
        ArrangeMain(node, scene);
    }

    /// <summary>The scene of the reading's own game.</summary>
    protected virtual void ArrangeMain(TNode node, Scene scene) => AbilityRun.Arrange(scene, Wrap(node));

    /// <summary>What one game cannot show of <paramref name="reading"/>: each is arranged in a scene of its own and played beside the
    /// reading's own game (the other half of a hybrid symbol, the other player's attack).</summary>
    protected virtual IEnumerable<Func<Scene, AbilityRun>> FurtherGames(TNode reading) => [];

    public async Task Play(TNode node, Scene scene)
    {
        foreach (var arrange in FurtherGames((TNode)scene.Facts[Reading]!))
        {
            using var other = new Scene();
            var run = arrange(other);
            await run.Play(Wrap(node));
            run.Check();
        }

        await AbilityRun.Of(scene).Play(Wrap(node));
    }

    /// <summary>One player's creatures attack in a combat (CR 506.2), so a group of attacking creatures is played twice: yours
    /// attack in the reading's own game, and another player's in this one.</summary>
    protected IEnumerable<Func<Scene, AbilityRun>> TheirAttack(TNode reading, ObjectFilter filter) =>
        HasTerm(filter, f => f is ObjectFilter.IsAttackingNow or ObjectFilter.IsBlockedNow or ObjectFilter.IsAttackingAlone)
            ? [other => AbilityRun.Arrange(other, Wrap(reading), theyAttack: true)] : [];

    protected static bool HasTerm(ObjectFilter filter, Func<ObjectFilter, bool> holds) => holds(filter) || filter switch
    {
        ObjectFilter.And(var a, var b) => HasTerm(a, holds) || HasTerm(b, holds),
        ObjectFilter.Or(var a, var b) => HasTerm(a, holds) || HasTerm(b, holds),
        ObjectFilter.Not(var a) => HasTerm(a, holds),
        _ => false,
    };

    public void Check(TNode node, Scene scene, Snapshot before, Snapshot after) => AbilityRun.Of(scene).Check();

    // ── Builders the proofs share ────────────────────────────────────────

    protected static readonly CostDef Pay = new CostDef.Mana("{1}");

    protected static EffectDef.ModifyPt PumpOf(Affected who, QuantityDef power, QuantityDef toughness) =>
        new(who, power, toughness, DurationDef.UntilEndOfTurn);

    protected static EffectDef.ModifyPt PumpThis => PumpOf(new Affected.ThisObject(), new QuantityDef.Fixed(1), new QuantityDef.Fixed(1));

    /// <summary>+1/+1 and a keyword no filter of the pilot asks for.</summary>
    protected static EffectDef.Sequence PumpAndMark(Affected who) => new(Seq.Of<EffectDef>(
        PumpOf(who, new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)),
        new EffectDef.GrantKeywords(who, Seq.Of(new AbilityDef.Keyword("Wither")), DurationDef.UntilEndOfTurn)));

    protected static ActivatedAbilityDef Ability(IEnumerable<CostDef> costs, IEnumerable<TargetSpec> targets, EffectDef effect) =>
        new(new Seq<CostDef>(costs), new Seq<TargetSpec>(targets), effect, TimingDef.AnyTime);

    protected static IEnumerable<TargetSpec> TargetsFor(EffectDef effect)
    {
        if (!Mentions(effect, a => a is Affected.Target)) return [];
        // Keep the two branches observable in a joined-subject proof. If the
        // source were also the only pick, a mutant could drop the target slot.
        return [Mentions(effect, a => a is Affected.Target { JoinedSource: not null })
            ? TargetSpec.Target("another target creature")
            : TargetSpec.Target("target creature")];
    }

    protected static IEnumerable<CostDef> CostsFor(EffectDef effect) => UsesX(effect) ? [new CostDef.Mana("{X}")] : [Pay];

    /// <summary>The effect around a node that plays it for the node's sake: what it affects and for how much.</summary>
    protected static ActivatedAbilityDef Around(EffectDef effect)
    {
        var costs = CostsFor(effect);
        if (PilotReadings.EffectNodes(effect).OfType<DurationDef.Conditional>().Any(duration =>
            duration.Conditions.Any(c => c is { Object: DurationObject.Source, State: DurationState.Tapped })))
            costs = costs.Append(new CostDef.TapSelf());
        return Ability(costs, TargetsFor(effect), effect);
    }

    private static bool Mentions(EffectDef effect, Func<Affected, bool> who) => effect switch
    {
        EffectDef.ModifyPt p => who(p.Who),
        EffectDef.GrantKeywords g => who(g.Who),
        EffectDef.Sequence s => s.Steps.Any(step => Mentions(step, who)),
        _ => false,
    };

    private static bool UsesX(EffectDef effect) => effect switch
    {
        EffectDef.ModifyPt p => IsX(p.Power) || IsX(p.Toughness),
        EffectDef.Sequence s => s.Steps.Any(UsesX),
        _ => false,
    };

    private static bool IsX(QuantityDef q) => q switch
    {
        QuantityDef.X => true,
        QuantityDef.Negated n => IsX(n.Inner),
        _ => false,
    };

    protected static IEnumerable<EffectDef> MutantsOf(EffectDef effect)
    {
        switch (effect)
        {
            case EffectDef.ModifyPt p:
                yield return PumpOf(p.Who, Bumped(p.Power), p.Toughness);
                yield return PumpOf(p.Who, p.Power, Bumped(p.Toughness));
                yield return PumpOf(Other(p.Who), p.Power, p.Toughness);
                yield return Mutant.With(p, nameof(EffectDef.ModifyPt.Duration), DurationDef.UntilYourNextTurn);
                break;
            case EffectDef.GrantKeywords g:
                yield return new EffectDef.GrantKeywords(g.Who, new Seq<AbilityDef.Keyword>(g.Keywords.Select(Swapped)), g.Duration);
                yield return new EffectDef.GrantKeywords(Other(g.Who), g.Keywords, g.Duration);
                yield return Mutant.With(g, nameof(EffectDef.GrantKeywords.Duration), DurationDef.UntilYourNextTurn);
                break;
            case EffectDef.Sequence s:
                for (var i = 0; i < s.Steps.Count; i++)
                foreach (var mutant in MutantsOf(s.Steps[i]))
                    yield return new EffectDef.Sequence(new Seq<EffectDef>(s.Steps.Select((step, j) => j == i ? mutant : step)));
                break;
        }
    }

    /// <summary>The filter with one of its words left out, for each word: "creatures you control" without "you control", one
    /// alternative of an "or". A filter whose proof passes without a word does not prove that word (4.10). A word that the rest
    /// of the filter already says is no mutant: "permanent", and "creature" beside attacking, blocking, blocked, equipped, a size
    /// or a power (only a creature attacks, blocks, is equipped or has power; CR 208.3, 301.5, 508.1a, 509.1a, 509.1h).</summary>
    protected static IEnumerable<ObjectFilter> WithoutAWord(ObjectFilter filter)
    {
        var terms = Conjuncts(filter).ToList();
        bool Implied(ObjectFilter term) => term is ObjectFilter.AnyObject
            || term.Equals(ObjectFilter.Is(Majik.Core.Cards.Types.CardType.Creature))
                && terms.Any(t => t is ObjectFilter.IsAttackingNow or ObjectFilter.Blocking or ObjectFilter.IsBlockedNow
                        or ObjectFilter.IsAttackingAlone or ObjectFilter.BlocksSource
                        or ObjectFilter.PowerCompared or ObjectFilter.ExactPt
                    || t.Equals(ObjectFilter.Attacking | new ObjectFilter.Blocking())
                    || t.Equals(ObjectFilter.HasAttached(ObjectFilter.Is(Majik.Core.Cards.Types.CardSubtype.Equipment))));
        for (var i = 0; i < terms.Count; i++)
        {
            var others = terms.Where((_, j) => j != i).ToList();
            if (terms.Count > 1 && !Implied(terms[i])) yield return others.Aggregate((a, b) => a & b);
            IEnumerable<ObjectFilter> weaker = terms[i] switch
            {
                // "Enchanted creature and other creatures that share a type with it": a host with a type shares one with itself, so the
                // host's own place in the group shows only on one with none (NodeRuleTests).
                ObjectFilter.Or(ObjectFilter.IsTheAttachedHost a, var b) => [a, .. WithoutAWord(b).Select(m => a | m)],
                // "This creature and each other creature with the same name as it": the source has its own name, so "other" beside
                // the source's own place in the group says nothing more.
                ObjectFilter.Or(ObjectFilter.Not(ObjectFilter.NotTheSource) a, var b) =>
                    [a, b, .. WithoutAWord(a).Select(m => m | b), .. WithoutAWord(b).Where(m => Conjuncts(m).Contains(ObjectFilter.Other)).Select(m => a | m)],
                ObjectFilter.Or(var a, var b) => [a, b, .. WithoutAWord(a).Select(m => m | b), .. WithoutAWord(b).Select(m => a | m)],
                ObjectFilter.Not(var inner) => [inner],
                _ => [],
            };
            foreach (var term in weaker) yield return others.Aggregate(term, (a, b) => a & b);
        }
    }

    private static IEnumerable<ObjectFilter> Conjuncts(ObjectFilter filter) =>
        filter is ObjectFilter.And(var a, var b) ? Conjuncts(a).Concat(Conjuncts(b)) : [filter];

    protected static QuantityDef Bumped(QuantityDef q) => q switch
    {
        QuantityDef.Fixed f => new QuantityDef.Fixed(f.Value + 1),
        QuantityDef.Negated n => new QuantityDef.Negated(Bumped(n.Inner)),
        _ => new QuantityDef.Fixed(1),
    };

    protected static AbilityDef.Keyword Swapped(AbilityDef.Keyword k) =>
        new(k.Name.Equals("reach", StringComparison.OrdinalIgnoreCase) ? "flying" : "reach");

    /// <summary>Another thing to affect: the source where the original names more, and the other way round.</summary>
    protected static Affected Other(Affected who) => who switch
    {
        Affected.ThisObject => new Affected.Each(Selector.Permanents(Majik.Core.Targeting.ObjectFilter.Any)),
        Affected.Target t => t with { Slot = t.Slot + 1 },
        Affected.Linked => new Affected.ThisObject(),
        _ => new Affected.ThisObject(),
    };
}
