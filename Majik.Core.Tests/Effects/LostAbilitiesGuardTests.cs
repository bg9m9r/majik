using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #5166 guard — "loses all abilities" stops only the effects of the object's
/// own static abilities, and of those only the ones that start in layer 6 or
/// later (CR 613.6, 611.2, 611.3). Asked of every layer, for an effect of each
/// kind that names the object as its <see cref="ContinuousEffect.Source"/>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class LostAbilitiesGuardTests
{
    private const CardSubtype Marker = CardSubtype.Wall;
    private const string Keyword = "Haste";

    private readonly TestGame _game = new();

    public static TheoryData<Layer> Layers() =>
        new(Enum.GetValues<Layer>().Where(l => l != Layer.Rules));

    [Theory]
    [MemberData(nameof(Layers))]
    public void AnEffectAnAbilityCreated_GoesOnApplying_WhateverItsSource(Layer layer)
    {
        var (effects, bears) = Stripped();
        effects.Register(new Created(bears, layer));

        effects.Compute(bears).Subtypes.Should().Contain(Marker);
        if (layer < Layer.Abilities) return;
        // Applied after the removal in layer 6 or later, so its keyword stays (CR 613.7).
        effects.Compute(bears).Keywords.Should().Contain(Keyword);
        if (layer == Layer.Abilities) effects.EffectiveKeywords(bears).Should().Contain(Keyword);
    }

    [Theory]
    [MemberData(nameof(Layers))]
    public void TheObjectsOwnStaticAbility_StopsFromLayer6On(Layer layer)
    {
        var (effects, bears) = Stripped();
        effects.Register(new Own(bears, layer));

        effects.Compute(bears).Subtypes.Contains(Marker).Should().Be(
            layer < Layer.Abilities, "an effect that applied before layer 6 goes on applying (CR 613.6)");
    }

    private (ContinuousEffectsService Effects, Creature Bears) Stripped()
    {
        var bears = (Creature)_game.Place(_game.Alice, "Grizzly Bears", ZoneType.Battlefield);
        var effects = bears.ActiveEffects!;
        effects.Register(AbilityEffects.LoseAll(bears));
        return (effects, bears);
    }

    private static void Mark(CreatureCharacteristics chars)
    {
        chars.Subtypes.Add(Marker);
        chars.Keywords.Add(Keyword);
    }

    private sealed class Created(Permanent named, Layer layer) : ContinuousEffect
    {
        public override Layer Layer => layer;
        public override Permanent? Source => named;
        public override bool AppliesTo(Creature creature) => ReferenceEquals(creature, named);
        public override void Apply(CreatureCharacteristics chars) => Mark(chars);
    }

    private sealed class Own(Permanent bearer, Layer layer) : StaticAbilityEffect
    {
        public override Layer Layer => layer;
        public override Permanent? Source => bearer;
        public override bool AppliesTo(Creature creature) => ReferenceEquals(creature, bearer);
        public override void Apply(CreatureCharacteristics chars) => Mark(chars);
    }
}
