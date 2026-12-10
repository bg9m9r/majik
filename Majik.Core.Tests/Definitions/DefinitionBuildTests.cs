using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.CardData;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Simulation;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// L5 (#4623) — <see cref="DefinitionBuild.Build(CardDefinition, Player)"/>: the one path from a
/// definition to a card, what it makes, what it refuses and what it shares.
/// </summary>
public class DefinitionBuildTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;

    private static readonly CardDefinition Firebreather = CardDefinition.Creature("Fixture Firebreather", "{2}{R}", 2, 2)
        .WithKeyword("Defender")
        .Activated(static c => c.Mana("{R}"), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(0)));

    // ---- what a built card is ----

    [Fact]
    public void ACardIsWhollyItsDefinition_PrintedLineZero_AKeywordMarker_AndOneAbilityPerFrame()
    {
        var card = (Creature)DefinitionBuild.Build(Firebreather, Alice);

        card.Name.Should().Be("Fixture Firebreather");
        card.ManaCost.Should().Be("{2}{R}");
        card.BasePower.Should().Be(2);
        card.Owner.Should().BeSameAs(Alice);
        card.Controller.Should().BeSameAs(Alice);
        card.Definition.Should().BeSameAs(Firebreather);
        card.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword).Should().Equal("Defender");

        // The runtime abilities carry the records they were made from, and there is no other.
        var frames = card.Abilities.OfType<ActivatedAbility>().Select(a => a.Definition).ToList();
        frames.Should().Equal(Firebreather.Faces[0].Abilities.OfType<FrameDef>());
        card.Abilities.Should().HaveCount(2, "the keyword and the activated ability");
    }

    // ---- fails closed ----

    [Theory]
    [InlineData(Layout.Split)]
    [InlineData(Layout.Adventure)]
    [InlineData(Layout.Transform)]
    [InlineData(Layout.ModalDfc)]
    [InlineData(Layout.Class)]
    public void ALayoutOtherThanNormal_IsRefusedWithTheReason(Layout layout)
    {
        var face = Firebreather.Faces[0];
        var definition = new CardDefinition("Fixture Two Faced", layout, Seq.Of(face));

        var build = () => DefinitionBuild.Build(definition, Alice);

        build.Should().Throw<NotSupportedException>().WithMessage($"*{layout}*no handler*");
    }

    [Fact]
    public void ANormalCardWithTwoFaces_IsRefused()
    {
        var face = Firebreather.Faces[0];
        var definition = new CardDefinition("Fixture Two Faced", Layout.Normal, Seq.Of(face, face));

        ((Action)(() => DefinitionBuild.Build(definition, Alice))).Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void AKeywordThatIsMoreThanAMarker_AStaticAbility_AndAnAbilityWithNoFrame_AreRefused()
    {
        CardDefinition With(AbilityDef ability) => CardDefinition.Creature("Fixture Refused", "{1}", 1, 1).WithAbility(ability);

        ((Action)(() => DefinitionBuild.Build(With(new AbilityDef.Keyword("Ward") { Value = 2 }), Alice)))
            .Should().Throw<NotSupportedException>().WithMessage("*Ward*");
        ((Action)(() => DefinitionBuild.Build(With(new AbilityDef.Keyword("Flashback")), Alice)))
            .Should().Throw<NotSupportedException>().WithMessage("*Flashback*");
        ((Action)(() => DefinitionBuild.Build(
            With(new AbilityDef.Static(ContinuousEffectDef.Of(Selector.Source, new LayerPart.Abilities(AbilityChange.AddKeywords("Flying"))))), Alice)))
            .Should().Throw<NotSupportedException>().WithMessage("*static*");
        ((Action)(() => DefinitionBuild.Build(With(new AbilityDef.Other("Anything")), Alice)))
            .Should().Throw<NotSupportedException>().WithMessage("*no frame*");
    }

    [Fact]
    public void ARuntimeBoundSelectorOrTarget_IsRefused_ADefinitionIsDataSharedByEveryGame()
    {
        ((Action)(() => new Affected.Each(Selector.Objects([new object()])))).Should().Throw<ArgumentException>();
        ((Action)(() => new Affected.Each(Selector.Custom(static view => []))))
            .Should().Throw<ArgumentException>();
        ((Action)(() => new ActivatedAbilityDef(
            default, Seq.Of(TargetSpec.Among("target thing", [new object()])),
            new EffectDef.Sequence(Seq.Of<EffectDef>(
                EffectDef.Grant(new Affected.ThisObject(), "Flying"), EffectDef.Grant(new Affected.ThisObject(), "Reach"))),
            TimingDef.AnyTime))).Should().Throw<ArgumentException>();
        ((Action)(() => new SpellDef(
            Seq.Of(TargetSpec.Matching("target thing", static view => [])), EffectDef.Grant(new Affected.Target(0), "Flying"))))
            .Should().Throw<ArgumentException>();
    }

    // ---- the old routes refuse a definition card ----

    [Fact]
    public void EveryOldRoute_Refuses_ADefinitionCard()
    {
        var card = (Creature)DefinitionBuild.Build(Firebreather, Alice);
        var entity = new CardEntity { Name = card.Name, OracleText = "Defender" };

        ((Action)(() => KeywordBinder.Bind(card, entity, Alice))).Should().Throw<InvalidOperationException>().WithMessage("*definition card*");
        ((Action)(() => PrintedCastOptions.Record(card, card.Name, _game.Services.Cards))).Should().Throw<InvalidOperationException>();
        ((Action)(() => DefinitionRoute.Refuse(card, "any route"))).Should().Throw<InvalidOperationException>();
        var resolver = SpellDefinitionResolverFactory.Create(_game.Services.Cards)!;
        resolver(card, Alice, null).Should().BeNull("a creature has no spell ability; the old lookup by name is never asked");
    }

    [Fact]
    public void EveryDefinitionCardTheGameKnows_IsBuiltByNameThroughTheOneRoute()
    {
        foreach (var name in NamedCardFactory.GeneratedDefinitionNames)
        {
            var definition = NamedCardFactory.DefinitionOf(name)!;
            var built = (Card)_game.Game.CreateCard(Alice, name);

            built.Definition.Should().BeSameAs(definition, name);
            var frames = built.Abilities.OfType<ActivatedAbility>().Select(a => (AbilityDef?)a.Definition).ToList();
            frames.Should().Equal(definition.Faces[0].Abilities.OfType<FrameDef>().Cast<AbilityDef?>(), name);
            built.Abilities.Should().OnlyContain(a => a is KeywordAbility || a is ActivatedAbility, name);
        }
    }

    // ---- shared and immutable ----

    [Fact]
    public async Task TheDefinitionIsSharedByTwoGamesAndByAGameAndItsClone_AndTheCloneActsOnItsOwnCard()
    {
        var card = (Creature)DefinitionBuild.Build(Firebreather, Alice);
        _game.Place(Alice, card);
        var other = new TestGame();
        var elsewhere = (Creature)DefinitionBuild.Build(Firebreather, other.Alice);
        elsewhere.Definition.Should().BeSameAs(card.Definition, "one instance for every game");

        var copy = GameBuilder.BuildCopy(_game.Game.Players);
        var cloned = (Creature)copy.Game.TryGet(card.Ref)!;
        cloned.Should().NotBeSameAs(card);
        cloned.Definition.Should().BeSameAs(Firebreather, "the copy shares the definition");
        var clonedAbility = cloned.Abilities.OfType<ActivatedAbility>().Single();
        clonedAbility.Definition.Should().BeSameAs(card.Abilities.OfType<ActivatedAbility>().Single().Definition,
            "each AbilityDef is the same instance");
        clonedAbility.Source.Should().BeSameAs(cloned);

        // The clone's ability acts on the clone's card and leaves the live game's alone.
        using (copy.Game.EnterScope())
            await clonedAbility.ResolveAsync(null, null);
        cloned.GetEffectivePower().Should().Be(3);
        card.GetEffectivePower().Should().Be(2, "the live game's card did not change");
    }
}
