using Majik.Core.CardText.Families;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Targeting;

namespace Majik.Core.Api.Tests.NodePilot;

// The proofs of the pilot's node families (L11, spec 4.2): each one puts its node into the smallest activated ability that holds it
// (TreeProof.Wrap) and plays it through the real frame (AbilityRun). Mutations change one field of the node.

public sealed class ActivatedFrameProof : TreeProof<ActivatedAbilityDef>
{
    public override string FamilyId => "frame.activated";

    public override ActivatedAbilityDef Wrap(ActivatedAbilityDef node) => node;

    public override IEnumerable<ActivatedAbilityDef> Mutations(ActivatedAbilityDef node)
    {
        // What is not paid is what is left over: a cost that is the same unpaid ({0}) is added to instead.
        yield return new(new Seq<CostDef>([.. node.Costs, new CostDef.Mana("{1}")]), node.Targets, node.Effect, node.Timing, node.FlavorWord);
        // A tap is unseen on a source that is sacrificed with it: the cost dropped is one that shows.
        var dropped = node.Costs.Where(c => c is not CostDef.TapSelf && !Equals(c, new CostDef.Mana("{0}"))).Concat(node.Costs.Where(c => c is CostDef.TapSelf)).Cast<CostDef?>().FirstOrDefault();
        if (dropped is not null) yield return new(new Seq<CostDef>(node.Costs.Where(c => !ReferenceEquals(c, dropped))), node.Targets, node.Effect, node.Timing, node.FlavorWord);
        yield return new(node.Costs, node.Targets.Count > 0 ? default : new Seq<TargetSpec>([TargetSpec.Target("target creature")]), node.Effect, node.Timing, node.FlavorWord);
        foreach (var effect in MutantsOf(node.Effect).Take(1)) yield return new(node.Costs, node.Targets, effect, node.Timing, node.FlavorWord);
        yield return new(node.Costs, node.Targets, node.Effect, TimingDef.Sorcery, node.FlavorWord);
        yield return new(node.Costs, node.Targets, node.Effect, node.Timing, node.FlavorWord is null ? "Ability word" : null);
    }
}

public sealed class ManaCostProof : TreeProof<CostDef.Mana>
{
    public override string FamilyId => "cost.mana";

    public override string PartitionOf(CostDef.Mana node) => "";

    public override ActivatedAbilityDef Wrap(CostDef.Mana node) => Ability([node], [], PumpThis);

    public override IEnumerable<CostDef.Mana> Mutations(CostDef.Mana node)
    {
        yield return new(node.Cost + "{1}");
        var first = node.Cost.IndexOf('}') + 1;
        yield return new(node.Cost == "{0}" ? "{1}" : first >= node.Cost.Length ? "{0}" : node.Cost[first..]);
    }
}

public sealed class TapCostProof : TreeProof<CostDef.TapSelf>
{
    public override string FamilyId => "cost.tap";

    public override ActivatedAbilityDef Wrap(CostDef.TapSelf node) => Ability([node], [], PumpThis);

    public override IEnumerable<CostDef.TapSelf> Mutations(CostDef.TapSelf node) => [];
}

public sealed class SacrificeSelfCostProof : TreeProof<CostDef.SacrificeSelf>
{
    public override string FamilyId => "cost.sacrifice-self";

    public override ActivatedAbilityDef Wrap(CostDef.SacrificeSelf node) => Ability([node], [], PumpOf(new Affected.Each(Selector.Permanents(ObjectFilter.Any)), new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    public override IEnumerable<CostDef.SacrificeSelf> Mutations(CostDef.SacrificeSelf node) => [node with { PrintedReference = "a different referent" }];
}

public sealed class SacrificeCostProof : TreeProof<CostDef.Sacrifice>
{
    public override string FamilyId => "cost.sacrifice";

    public override ActivatedAbilityDef Wrap(CostDef.Sacrifice node) => Ability([node], [], PumpThis);

    public override IEnumerable<CostDef.Sacrifice> Mutations(CostDef.Sacrifice node)
    {
        if (!Equals(node.Filter, ObjectFilter.Any)) yield return new(ObjectFilter.Any, node.Count, node.Noun);
        yield return new(node.Filter, node.Count + 1, node.Noun);
        yield return new(node.Filter, node.Count, "a thing");
    }
}

public sealed class DiscardCostProof : TreeProof<CostDef.Discard>
{
    public override string FamilyId => "cost.discard";

    public override ActivatedAbilityDef Wrap(CostDef.Discard node) => Ability([node], [], PumpThis);

    public override IEnumerable<CostDef.Discard> Mutations(CostDef.Discard node)
    {
        yield return new(node.Count + 1, node.Filter);
        yield return new(node.Count, ObjectFilter.Is(CardType.Land));
    }
}

public sealed class TargetPhraseProof : TreeProof<TargetSpec>
{
    public override string FamilyId => "filter.target";

    public override ActivatedAbilityDef Wrap(TargetSpec node) =>
        Ability([Pay], [node], PumpOf(new Affected.Target(0), new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    public override void Arrange(TargetSpec node, Majik.Core.Api.Tests.Families.Scene scene)
    {
        var run = AbilityRun.Arrange(scene, Wrap(node));
        run.UseMatchingTargetAsBearer();
    }

    public override IEnumerable<TargetSpec> Mutations(TargetSpec node)
    {
        var player = TargetSpec.Target("target player");
        yield return node with { Min = 0 };
        yield return node with { Max = 2 };
        yield return node with { Filter = Selector.Permanents(ObjectFilter.Is(CardType.Land)) };
        // A rules-only mutation must change what the game accepts on its own.
        yield return node with { Rules = node.Rules with { NotItsSource = !node.Rules.NotItsSource } };
        yield return node with { Description = player.Description };
    }
}

public sealed class AffectedThisProof : TreeProof<Affected.ThisObject>
{
    public override string FamilyId => "affected.this";

    public override ActivatedAbilityDef Wrap(Affected.ThisObject node) => Around(PumpOf(node, new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    public override IEnumerable<Affected.ThisObject> Mutations(Affected.ThisObject node) => [node with { PrintedReference = "a different referent" }];
}

public sealed class AffectedAttachedProof : TreeProof<Affected.AttachedHost>
{
    public override string FamilyId => "affected.attached";

    public override ActivatedAbilityDef Wrap(Affected.AttachedHost node) => Around(PumpOf(node, new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    // The two words are distinct in print, with the same host in play (CR 301.5f, 303.4m).
    public override IEnumerable<Affected.AttachedHost> Mutations(Affected.AttachedHost node) =>
        [new(node.Attachment == Attachment.Enchanted ? Attachment.Equipped : Attachment.Enchanted)];
}

public sealed class AffectedTargetProof : TreeProof<Affected.Target>
{
    public override string FamilyId => "affected.target";

    public override ActivatedAbilityDef Wrap(Affected.Target node) => Around(PumpOf(node, new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    public override IEnumerable<Affected.Target> Mutations(Affected.Target node) => [new(node.Slot + 1)];
}

public sealed class AffectedGroupProof : TreeProof<Affected.Each>
{
    public override string FamilyId => "affected.group";

    public override ActivatedAbilityDef Wrap(Affected.Each node) => Around(PumpOf(node, new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    public override IEnumerable<Affected.Each> Mutations(Affected.Each node)
    {
        yield return new(Selector.Permanents(ObjectFilter.Is(CardType.Land)));
        yield return new(Selector.Permanents(!((ZoneSelector)node.Filter).Filter));
    }
}

public sealed class PermanentNounProof : TreeProof<ObjectFilter>
{
    public override string FamilyId => "filter.permanent-noun";

    public override ActivatedAbilityDef Wrap(ObjectFilter node) =>
        Ability([Pay], [], PumpOf(new Affected.Each(Selector.Permanents(node)), new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    public override IEnumerable<ObjectFilter> Mutations(ObjectFilter node)
    {
        if (!Equals(node, ObjectFilter.Is(CardType.Land))) yield return ObjectFilter.Is(CardType.Land);
        yield return !node;
    }
}

public sealed class PumpEffectProof : TreeProof<EffectDef.ModifyPt>
{
    public override string FamilyId => "effect.pump";

    public override ActivatedAbilityDef Wrap(EffectDef.ModifyPt node) => Around(node);

    public override IEnumerable<EffectDef.ModifyPt> Mutations(EffectDef.ModifyPt node) => MutantsOf(node).OfType<EffectDef.ModifyPt>();
}

public sealed class GrantEffectProof : TreeProof<EffectDef.GrantKeywords>
{
    public override string FamilyId => "effect.grant";

    public override ActivatedAbilityDef Wrap(EffectDef.GrantKeywords node) => Around(node);

    public override IEnumerable<EffectDef.GrantKeywords> Mutations(EffectDef.GrantKeywords node)
    {
        foreach (var mutant in MutantsOf(node).OfType<EffectDef.GrantKeywords>()) yield return mutant;
        yield return new(node.Who, new Seq<AbilityDef.Keyword>([.. node.Keywords, new AbilityDef.Keyword(node.Keywords.Any(k => k.Name == "Vigilance") ? "Defender" : "Vigilance")]), node.Duration);
    }
}

public sealed class PumpAndGrantEffectProof : TreeProof<EffectDef.Sequence>
{
    public override string FamilyId => "effect.pump-and-grant";

    public override ActivatedAbilityDef Wrap(EffectDef.Sequence node) => Around(node);

    public override IEnumerable<EffectDef.Sequence> Mutations(EffectDef.Sequence node) => MutantsOf(node).OfType<EffectDef.Sequence>();
}

public sealed class SignedQuantityProof : TreeProof<QuantityDef>
{
    public override string FamilyId => "quantity.signed";

    public override ActivatedAbilityDef Wrap(QuantityDef node) => Around(PumpOf(new Affected.ThisObject(), node, new QuantityDef.Fixed(0)));

    public override IEnumerable<QuantityDef> Mutations(QuantityDef node) => [Bumped(node)];
}

public sealed class UntilEndOfTurnProof : TreeProof<DurationDef>
{
    public override string FamilyId => "duration.until-end-of-turn";

    public override ActivatedAbilityDef Wrap(DurationDef node) => Around(new EffectDef.ModifyPt(new Affected.ThisObject(), new QuantityDef.Fixed(1), new QuantityDef.Fixed(1), node));

    public override IEnumerable<DurationDef> Mutations(DurationDef node) => [];
}

public sealed class GrantedKeywordProof : TreeProof<AbilityDef.Keyword>
{
    public override string FamilyId => "keyword.granted";

    public override ActivatedAbilityDef Wrap(AbilityDef.Keyword node) =>
        Around(new EffectDef.GrantKeywords(new Affected.ThisObject(), new Seq<AbilityDef.Keyword>([node]), DurationDef.UntilEndOfTurn));

    public override IEnumerable<AbilityDef.Keyword> Mutations(AbilityDef.Keyword node)
    {
        yield return Swapped(node);
        yield return node with { Value = 1 };
    }
}
