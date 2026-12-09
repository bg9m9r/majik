using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.TestSupport;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #5351 — the layer pass says where each keyword comes from (CR 613.1f):
/// native (printed, or copied, CR 707.2) or added, with the object whose effect
/// added it. Copy exceptions are added (CR 707.9b) but copiable in turn.
/// </summary>
public sealed class AbilityOriginTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;
    private ContinuousEffectsService Effects => _game.Services.Effects;

    private Creature Original()
    {
        var original = new Creature("Air Elemental", "3UU", 4, 4) { Owner = Alice };
        original.AddAbility(new KeywordAbility("Flying", original, Alice));
        return original;
    }

    private Creature Copier(string name) => new(name, "3U", 0, 0) { ActiveEffects = Effects, Owner = Alice };

    [Fact]
    public void ACopiedKeyword_IsNative()
    {
        var clone = Copier("Clone");

        CopyEffects.RegisterCopy(Effects, clone, Original());

        Effects.OriginsOf(clone).OfKeyword("Flying").Should().BeNull();
        Effects.Compute(clone).Keywords.Should().Contain("Flying");
    }

    [Fact]
    public void AnExceptionOfTheCopyEffect_IsAddedByTheCopy_AndAKeywordTheOriginalHasIsNot()
    {
        var clone = Copier("Mockingbird");

        CopyEffects.RegisterCopy(Effects, clone, Original(), except: new CopyExceptions(AddKeywords: ["Flying", "Haste"]));

        var origins = Effects.OriginsOf(clone);
        origins.OfKeyword("Flying").Should().BeNull("the original has flying: it is copied, not added");
        origins.OfKeyword("Haste").Should().NotBeNull().And.BeEquivalentTo(new AbilityOrigin(clone), "no spell or ability was resolving: the copy is the effect's object");
        Effects.Compute(clone).Keywords.Should().BeEquivalentTo("Flying", "Haste");
    }

    [Fact]
    public void ACopyOfACopy_HasTheExceptionAsACopiedValue()
    {
        var first = Copier("First");
        CopyEffects.RegisterCopy(Effects, first, Original(), except: new CopyExceptions(AddKeywords: ["Haste"]));
        var second = Copier("Second");

        CopyEffects.RegisterCopy(Effects, second, first);

        Effects.OriginsOf(first).OfKeyword("Haste").Should().NotBeNull();
        Effects.OriginsOf(second).OfKeyword("Haste").Should().BeNull("copiable values include the first copy's exceptions (CR 707.9b)");
        Effects.Compute(second).Keywords.Should().BeEquivalentTo("Flying", "Haste");
    }

    [Fact]
    public void AGrantOnAKeywordTheObjectPrints_IsNative_AndOneItLacks_IsAddedBySourceOfTheEffect()
    {
        var bearer = Original();
        bearer.ActiveEffects = Effects;
        Effects.Register(AbilityEffects.Grant(bearer, "Flying"));
        Effects.Register(AbilityEffects.Grant(bearer, "Trample"));

        var origins = Effects.OriginsOf(bearer);

        origins.OfKeyword("Flying").Should().BeNull("printed and granted counts as printed");
        origins.OfKeyword("Trample").Should().NotBeNull("no spell or ability resolving here, so no source object is known")
            .And.BeEquivalentTo(new AbilityOrigin(null));
    }

    [Fact]
    public void LosingAllAbilities_DropsTheAddedKeyword_AndALaterGrantIsAddedAgain()
    {
        // CR 613.1f, 613.7 — "loses all abilities" removes what earlier effects added;
        // a later grant adds it anew, with its own origin.
        var bearer = Original();
        bearer.ActiveEffects = Effects;
        Effects.Register(AbilityEffects.Grant(bearer, "Trample"));
        Effects.Register(AbilityEffects.LoseAll(bearer));

        Effects.Compute(bearer).Keywords.Should().BeEmpty();
        Effects.OriginsOf(bearer).OfKeyword("Trample").Should().BeNull();
        Effects.OriginsOf(bearer).OfKeyword("Flying").Should().BeNull();

        Effects.Register(AbilityEffects.Grant(bearer, "Flying"));

        Effects.Compute(bearer).Keywords.Should().BeEquivalentTo("Flying");
        Effects.OriginsOf(bearer).OfKeyword("Flying").Should().NotBeNull(
            "it lost its printed flying; the flying it has now an effect gave it");
    }
}
