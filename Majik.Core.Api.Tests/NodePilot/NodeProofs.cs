using Majik.Core.CardText.Families;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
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
        yield return new(new Seq<CostDef>([.. node.Costs, new CostDef.Mana("{1}")]), node.Targets, node.Effect, node.Timing, node.FlavorWord) { Boast = node.Boast, MaxSpeed = node.MaxSpeed };
        // A tap is unseen on a source that is sacrificed with it: the cost dropped is one that shows.
        var dropped = node.Costs.Where(c => c is not CostDef.TapSelf && !Equals(c, new CostDef.Mana("{0}"))).Concat(node.Costs.Where(c => c is CostDef.TapSelf)).Cast<CostDef?>().FirstOrDefault();
        if (dropped is not null) yield return new(new Seq<CostDef>(node.Costs.Where(c => !ReferenceEquals(c, dropped))), node.Targets, node.Effect, node.Timing, node.FlavorWord) { Boast = node.Boast, MaxSpeed = node.MaxSpeed };
        yield return new(node.Costs, node.Targets.Count > 0 ? default : new Seq<TargetSpec>([TargetSpec.Target("target creature")]), node.Effect, node.Timing, node.FlavorWord) { Boast = node.Boast, MaxSpeed = node.MaxSpeed };
        foreach (var effect in MutantsOf(node.Effect).Take(1)) yield return new(node.Costs, node.Targets, effect, node.Timing, node.FlavorWord) { Boast = node.Boast, MaxSpeed = node.MaxSpeed };
        yield return new(node.Costs, node.Targets, node.Effect, TimingDef.Sorcery, node.FlavorWord) { Boast = node.Boast, MaxSpeed = node.MaxSpeed };
        if (!node.Boast && !node.MaxSpeed)
            yield return new(node.Costs, node.Targets, node.Effect, node.Timing, node.FlavorWord is null ? "Ability word" : null);
        if (node.Boast) yield return node with { Boast = false };
        if (node.MaxSpeed)
        {
            yield return node with { MaxSpeed = false };
            yield return node with { ActivatedFrom = Majik.Core.Zones.ZoneType.Graveyard };
        }
    }
}

public sealed class ManaCostProof : TreeProof<CostDef.Mana>
{
    public override string FamilyId => "cost.mana";

    public override string PartitionOf(CostDef.Mana node) => "";

    public override ActivatedAbilityDef Wrap(CostDef.Mana node) => Ability([node], [], PumpThis);

    /// <summary>Each other way to pay the cost: the second half of a hybrid symbol, the life of a Phyrexian one (CR 107.4e-f). One
    /// game cannot tell {W/U} from {W}.</summary>
    protected override IEnumerable<Func<Majik.Core.Api.Tests.Families.Scene, AbilityRun>> FurtherGames(CostDef.Mana reading) =>
        Enumerable.Range(1, ManaPayment.Choices(reading.Cost) - 1)
            .Select(choice => (Func<Majik.Core.Api.Tests.Families.Scene, AbilityRun>)(other => AbilityRun.Arrange(other, Wrap(reading), manaChoice: choice)));

    public override IEnumerable<CostDef.Mana> Mutations(CostDef.Mana node)
    {
        // Each symbol that asks for a kind of mana, asking for any; and each symbol with more than one way, with one of them.
        foreach (var symbol in ManaPayment.Symbols(node.Cost).Distinct().Where(s => s != "X" && !int.TryParse(s, out _)))
        {
            yield return new(node.Cost.Replace($"{{{symbol}}}", "{1}", StringComparison.Ordinal));
            if (symbol.Contains('/'))
                foreach (var part in symbol.Split('/').Where(part => part != "P"))
                    yield return new(node.Cost.Replace($"{{{symbol}}}", $"{{{part}}}", StringComparison.Ordinal));
        }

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
        foreach (var filter in WithoutAWord(node.Filter)) yield return new(filter, node.Count, node.Noun);
        yield return new(node.Filter, node.Count + 1, node.Noun);
        yield return new(node.Filter, node.Count, "a thing");
        yield return new(node.Filter, node.Count, node.Noun, new ObjectCostGroup(MinimumTotalPower: int.MaxValue));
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
        yield return new(node.Count, node.Filter, new ObjectCostGroup(MinimumTotalPower: int.MaxValue));
    }
}

public sealed class TargetPhraseProof : TreeProof<TargetSpec>
{
    public override string FamilyId => "filter.target";

    // These target phrases also occur in effects and frames outside the
    // activated-ability pilot. Play the target's own shape in the pilot frame.
    public override IEnumerable<TargetSpec> PoolReadings => base.PoolReadings.Concat(
        AdditionalPhrases.Select(phrase => Majik.Core.CardText.Grammar.Engine.Start()
            .Read<TargetSpec>(Majik.Core.CardText.NodeKind.Filter, new(phrase))
            ?? throw new InvalidOperationException($"Target reader refused {phrase}"))).Distinct();

    private static readonly string[] AdditionalPhrases =
    [
        "target attacking Cleric, Rogue, Warrior, or Wizard",
        "target attacking creature with power 3 or less",
        "target tapped Merfolk",
        "target tapped Merfolk or Kithkin",
        "target tapped Merfolk or Kithkin creature",
        "target enchanted creature",
        "target enchanted creature or enchantment creature",
        "target enchanted creature or enchantment creature you control",
        "target enchanted permanent",
        "target attacking, blocking, or tapped creature",
        "target tapped or blocking creature",
        "target tapped creature",
        "target tapped creature you control",
        "another target tapped creature",
        "another target tapped creature you control",
        "target untapped creature",
        "target untapped creature you control",
        "target nonattacking creature",
        "another target nonattacking creature",
        "another target nonattacking creature you control",
        "target creature you control that's attacking alone",
        "another target creature you control with toxic",
        "target creature you control with flying",
        "target creature you control without flying",
        "target creature blocking this creature",
        "target commander creature",
        "target commander creature you control",
    ];

    public override ActivatedAbilityDef Wrap(TargetSpec node) =>
        Ability([Pay], [node], PumpOf(new Affected.Target(0, node.Max > 1), new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    protected override void ArrangeMain(TargetSpec node, Majik.Core.Api.Tests.Families.Scene scene)
    {
        var run = AbilityRun.Arrange(scene, Wrap(node));
        run.UseMatchingTargetAsBearer();
    }

    // "Target attacking Elf" has its match whoever attacks; with "you control" another player's attackers are its near miss.
    protected override IEnumerable<Func<Majik.Core.Api.Tests.Families.Scene, AbilityRun>> FurtherGames(TargetSpec reading) =>
        TheirAttack(reading, ((ZoneSelector)reading.Filter).Filter);

    public override IEnumerable<TargetSpec> Mutations(TargetSpec node)
    {
        var player = TargetSpec.Target("target player");
        var filter = ((ZoneSelector)node.Filter).Filter;
        yield return node with { Min = node.Min == 0 ? node.Max : 0 };
        // CR 506.5 allows only one creature to be attacking alone. The
        // printed maximum is checked by the round trip for this shape.
        if (!HasTerm(filter, f => f is ObjectFilter.IsAttackingAlone))
            yield return node with { Max = node.Max == 1 ? 2 : node.Max - 1, Min = Math.Min(node.Min, node.Max == 1 ? 2 : node.Max - 1) };
        yield return node with { Filter = Selector.Permanents(ObjectFilter.Is(CardType.Land)) };
        foreach (var mutant in WithoutAWord(filter)) yield return node with { Filter = Selector.Permanents(mutant) };
        // CR 509.1g: a creature cannot block its own attack. In this shape,
        // the round trip catches an added "another".
        if (!HasTerm(filter, f => f is ObjectFilter.BlocksSource))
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

    public override ActivatedAbilityDef Wrap(Affected.Target node) =>
        Ability([Pay], [TargetSpec.Target("another target creature").Exactly(node.Distributive ? 2 : 1)],
            PumpOf(node, new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    public override IEnumerable<Affected.Target> Mutations(Affected.Target node)
    {
        yield return node with { Slot = node.Slot + 1 };
        if (node.Distributive) yield return node with { Distributive = false };
        if (node.JoinedSource is not null) yield return node with { JoinedSource = null };
    }
}

public sealed class AffectedLinkedProof : TreeProof<Affected.Linked>
{
    public override string FamilyId => "affected.linked";

    public override ActivatedAbilityDef Wrap(Affected.Linked node) =>
        Ability([new CostDef.SacrificeSelf()], [], PumpOf(node, new QuantityDef.Fixed(1), new QuantityDef.Fixed(1)));

    public override IEnumerable<Affected.Linked> Mutations(Affected.Linked node) =>
        [new(new LinkDef.Chosen(ChoiceSlot.Player))];
}

public sealed class AffectedGroupProof : TreeProof<Affected.Each>
{
    public override string FamilyId => "affected.group";

    // Power and toughness show nothing on a permanent that is no creature (CR 208.3), a keyword does: the two together show
    // every permanent the group holds.
    public override ActivatedAbilityDef Wrap(Affected.Each node) => Around(PumpAndMark(node));

    protected override IEnumerable<Func<Majik.Core.Api.Tests.Families.Scene, AbilityRun>> FurtherGames(Affected.Each reading) =>
        TheirAttack(reading, ((ZoneSelector)reading.Filter).Filter);

    public override IEnumerable<Affected.Each> Mutations(Affected.Each node)
    {
        yield return new(Selector.Permanents(ObjectFilter.Is(CardType.Land)));
        yield return new(Selector.Permanents(!((ZoneSelector)node.Filter).Filter));
        foreach (var filter in WithoutAWord(((ZoneSelector)node.Filter).Filter)) yield return new(Selector.Permanents(filter));
    }
}

public sealed class PermanentNounProof : TreeProof<ObjectFilter>
{
    public override string FamilyId => "filter.permanent-noun";

    public override ActivatedAbilityDef Wrap(ObjectFilter node) =>
        Ability([Pay], [], PumpAndMark(new Affected.Each(Selector.Permanents(node))));

    protected override IEnumerable<Func<Majik.Core.Api.Tests.Families.Scene, AbilityRun>> FurtherGames(ObjectFilter reading) => TheirAttack(reading, reading);

    public override IEnumerable<ObjectFilter> Mutations(ObjectFilter node)
    {
        if (!Equals(node, ObjectFilter.Is(CardType.Land))) yield return ObjectFilter.Is(CardType.Land);
        yield return !node;
        foreach (var filter in WithoutAWord(node)) yield return filter;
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

public sealed class ConditionalDurationProof : TreeProof<DurationDef.Conditional>
{
    public override string FamilyId => "duration.conditional";

    public override ActivatedAbilityDef Wrap(DurationDef.Conditional node) => Ability([new CostDef.TapSelf()],
        [TargetSpec.Target("target creature")],
        new EffectDef.ModifyPt(new Affected.Target(0), new QuantityDef.Fixed(1), new QuantityDef.Fixed(1), node));

    public override IEnumerable<DurationDef.Conditional> Mutations(DurationDef.Conditional node)
    {
        yield return new DurationDef.Conditional(
            Seq.Of(new DurationCondition(DurationObject.Source, DurationState.OnBattlefield)), node.SourceWords);
        yield return new DurationDef.Conditional(node.Conditions, "this enchantment");
    }
}

public sealed class UntilEndOfTurnProof : TreeProof<DurationDef>
{
    public override string FamilyId => "duration.until-end-of-turn";

    public override IEnumerable<DurationDef> PoolReadings => base.PoolReadings.Where(d => d == DurationDef.UntilEndOfTurn);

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
