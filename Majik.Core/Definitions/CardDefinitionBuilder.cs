using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

namespace Majik.Core.Definitions;

public sealed partial record CardDefinition
{
    /// <summary>A creature card (see <see cref="CardDefinitionBuilder"/>).</summary>
    public static CardDefinitionBuilder Creature(string name, string manaCost, int power, int toughness) =>
        new(name, manaCost, CardType.Creature, power, toughness, null);

    public static CardDefinitionBuilder Instant(string name, string manaCost) =>
        new(name, manaCost, CardType.Instant, null, null, null);

    public static CardDefinitionBuilder Sorcery(string name, string manaCost) =>
        new(name, manaCost, CardType.Sorcery, null, null, null);

    public static CardDefinitionBuilder Enchantment(string name, string manaCost) =>
        new(name, manaCost, CardType.Enchantment, null, null, null);

    public static CardDefinitionBuilder Artifact(string name, string manaCost) =>
        new(name, manaCost, CardType.Artifact, null, null, null);

    public static CardDefinitionBuilder Land(string name) =>
        new(name, string.Empty, CardType.Land, null, null, null);

    public static CardDefinitionBuilder Planeswalker(string name, string manaCost, int loyalty) =>
        new(name, manaCost, CardType.Planeswalker, null, null, loyalty);
}

/// <summary>
/// Writes a one-face, normal-layout <see cref="CardDefinition"/> by hand, with the entry
/// points and method names of <see cref="CardData.Definitions.CardDef"/> (its predecessor, which
/// holds closures and so cannot be shared data). It converts implicitly to the definition. The
/// lambdas that configure it are <c>static</c> and never become part of the record.
/// </summary>
public sealed class CardDefinitionBuilder
{
    private readonly string _name;
    private readonly string _manaCost;
    private readonly List<CardType> _types;
    private readonly int? _power;
    private readonly int? _toughness;
    private readonly int? _loyalty;
    private readonly List<CardSubtype> _subtypes = [];
    private readonly List<CardSupertype> _supertypes = [];
    private readonly List<ManaColor> _indicator = [];
    private readonly List<AbilityDef> _abilities = [];
    private SpellDef? _spell;

    internal CardDefinitionBuilder(string name, string manaCost, CardType type, int? power, int? toughness, int? loyalty)
    {
        _name = name;
        _manaCost = manaCost;
        _types = [type];
        _power = power;
        _toughness = toughness;
        _loyalty = loyalty;
    }

    public CardDefinitionBuilder WithSubtype(CardSubtype subtype) { _subtypes.Add(subtype); return this; }

    public CardDefinitionBuilder WithSubtypes(params CardSubtype[] subtypes) { _subtypes.AddRange(subtypes); return this; }

    public CardDefinitionBuilder WithSupertype(CardSupertype supertype) { _supertypes.Add(supertype); return this; }

    public CardDefinitionBuilder WithType(CardType type) { _types.Add(type); return this; }

    public CardDefinitionBuilder WithColorIndicator(ManaColor color) { _indicator.Add(color); return this; }

    /// <summary>A keyword line ("Flying"): the next ability in printed order.</summary>
    public CardDefinitionBuilder WithKeyword(string keyword) => WithAbility(new AbilityDef.Keyword(keyword));

    /// <summary>The next ability in printed order.</summary>
    public CardDefinitionBuilder WithAbility(AbilityDef ability)
    {
        ArgumentNullException.ThrowIfNull(ability);
        _abilities.Add(ability);
        return this;
    }

    /// <summary>"[costs]: [effect]", as an activated ability at any time.</summary>
    public CardDefinitionBuilder Activated(
        Action<CostListBuilder> costs, Action<TargetListBuilder> targets, EffectDef effect) =>
        Activated(costs, targets, effect, TimingDef.AnyTime);

    public CardDefinitionBuilder Activated(
        Action<CostListBuilder> costs, Action<TargetListBuilder> targets, EffectDef effect, TimingDef timing)
    {
        var costList = new CostListBuilder();
        costs(costList);
        var targetList = new TargetListBuilder();
        targets(targetList);
        return WithAbility(new ActivatedAbilityDef(
            new Seq<CostDef>(costList.Parts), new Seq<TargetSpec>(targetList.Specs), effect, timing));
    }

    /// <summary>The spell ability of an instant or a sorcery.</summary>
    public CardDefinitionBuilder Spell(Action<TargetListBuilder> targets, EffectDef effect)
    {
        var targetList = new TargetListBuilder();
        targets(targetList);
        _spell = new SpellDef(new Seq<TargetSpec>(targetList.Specs), effect);
        return this;
    }

    public CardDefinition Build() => new(
        _name,
        Layout.Normal,
        Seq.Of(new FaceDef(
            new PrintedFace(
                _name, _manaCost, new Seq<CardType>(_types), new Seq<CardSubtype>(_subtypes),
                new Seq<CardSupertype>(_supertypes), _power, _toughness, _loyalty, new Seq<ManaColor>(_indicator)),
            new Seq<AbilityDef>(_abilities),
            _spell)));

    public static implicit operator CardDefinition(CardDefinitionBuilder builder) => builder.Build();
}

/// <summary>The cost parts of an activated ability, in the order printed.</summary>
public sealed class CostListBuilder
{
    internal List<CostDef> Parts { get; } = [];

    public CostListBuilder Mana(string cost) => Add(new CostDef.Mana(cost));

    public CostListBuilder Tap() => Add(new CostDef.TapSelf());

    public CostListBuilder SacrificeSelf() => Add(new CostDef.SacrificeSelf());

    public CostListBuilder Sacrifice(ObjectFilter filter, string noun) => Add(new CostDef.Sacrifice(filter, 1, noun));

    public CostListBuilder Discard(int count = 1) => Add(new CostDef.Discard(count));

    private CostListBuilder Add(CostDef part) { Parts.Add(part); return this; }
}

/// <summary>The targets of an ability, as printed.</summary>
public sealed class TargetListBuilder
{
    internal List<TargetSpec> Specs { get; } = [];

    public TargetListBuilder Target(string phrase) { Specs.Add(TargetSpec.Target(phrase)); return this; }
}
