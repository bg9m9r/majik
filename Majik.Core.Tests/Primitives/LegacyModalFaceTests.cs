using FluentAssertions;
using FluentAssertions.Execution;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Primitives;

[Trait("Category", "Guard")]
public sealed class LegacyModalFaceTests
{
    private static IEnumerable<CardEntity> CreatureLandPrints() =>
        EmbeddedCardRepository.Shared.Search(null, false, int.MaxValue)
            .Where(row => row.Layout == "modal_dfc" && row.Print.Faces[0].Printed.Types.Contains(CardType.Creature)
                && row.Print.Faces[1].Printed.Types.Contains(CardType.Land));

    public static IEnumerable<object[]> ExecutableCreatureLandPairs() => CreatureLandPrints()
        .Where(row => row.Faces.All(face => ImplementedCardNames.HasRealFactory(face.Name)))
        .Select(row => new object[] { row.Name });

    [Fact]
    public void CreatureLandPrintsKeepTheirPlayerGameRefusals()
    {
        using var game = new TestGame(playersGame: true);
        foreach (var print in CreatureLandPrints())
        {
            var card = game.Place(game.Alice, print.Name, ZoneType.Hand);
            CardImplementation.RefusalOf(card).Should().NotBeNull(print.Name);
        }
    }

    [Theory]
    [MemberData(nameof(ExecutableCreatureLandPairs))]
    public async Task CreatureAndLandKeepTheirPrintedAbilities(string name)
    {
        using var game = new TestGame();
        var card = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);
        card.MdfcState!.CastableBackFace!.IsLand.Should().BeTrue();
        var front = card.EffectiveAbilities.ToArray();
        var back = card.PrintedDefinition!.Faces[1].Printed;
        var mana = OracleManaBinder.ParseTapManaCosts(back.OracleText).Single();
        var payLife = back.OracleText!.Contains("pay 3 life", StringComparison.Ordinal);
        if (payLife) game.Script(game.Alice).QueueYesNo(true);
        int life = game.Alice.LifeTotal;
        game.SetTurn(game.Alice);
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(card, [], MdfcBackFace: true))).Should().BeTrue();
        var permanent = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single();
        permanent.Should().BeOfType<Land>();
        permanent.IsTapped.Should().Be(!payLife);
        game.Alice.LifeTotal.Should().Be(life - (payLife ? 3 : 0));
        CheckLand(permanent);
        Turn(permanent);
        permanent.EffectiveAbilities.Select(a => a.GetType()).Should().BeEquivalentTo(front.Select(a => a.GetType()));
        Assert.All(permanent.EffectiveAbilities.OfType<TriggeredAbility>(), a => Assert.Same(permanent, a.Source));
        Assert.All(permanent.EffectiveAbilities.OfType<KeywordAbility>(), a => Assert.Same(permanent, a.Source));
        Turn(permanent);
        CheckLand(permanent);
        game.Services.Zones.MoveCardTo(permanent, ZoneType.Exile);
        var returning = game.Alice.Zones.Exile.GetCards().OfType<Permanent>().Single();
        game.Services.Zones.MoveCardTo(returning, ZoneType.Battlefield);
        returning.MdfcState!.IsBackFace.Should().BeFalse();
        returning.EffectiveAbilities.Should().Equal(front);
        Turn(returning);
        CheckLand(returning);

        void CheckLand(Permanent source)
        {
            source.GetEffectiveName().Should().Be(back.Name);
            var ability = source.EffectiveAbilities.Should().ContainSingle().Which.Should().BeOfType<ManaAbility>().Which;
            ability.Source.Should().BeSameAs(source);
            ability.ManaGenerated.Should().Be(mana);
        }

        void Turn(Permanent source) =>
            Transforming.Transform(ResolutionContext.For(game.Alice, null, null, null), source).Should().BeTrue();
    }

    public static IEnumerable<object[]> NamedTransformPairs() =>
        EmbeddedCardRepository.Shared.Search(null, false, int.MaxValue)
            .Where(row => row.Layout == "transform" && row.Faces.Count == 2
                && row.Faces.All(face => ImplementedCardNames.HasRealFactory(face.Name)))
            .Select(row => new object[] { row.Name });

    [Theory]
    [MemberData(nameof(NamedTransformPairs))]
    public async Task BothNamedTransformFacesBindOnThePermanent(string name)
    {
        using var game = new TestGame();
        var card = (Permanent)game.Place(game.Alice, name);
        var front = card.EffectiveAbilities.ToArray();
        var backName = card.PrintedDefinition!.Faces[1].Printed.Name;
        var back = NamedCardFactory.Create(backName, game.Bob);
        var rc = ResolutionContext.For(game.Alice, null, null, null);
        Transforming.Transform(rc, card).Should().BeTrue();
        card.GetEffectiveName().Should().Be(backName);
        card.SagaState.Should().BeNull();
        card.EffectiveAbilities.Select(a => a.GetType()).Should().BeEquivalentTo(back.Abilities.Select(a => a.GetType()));
        Assert.All(card.EffectiveAbilities.OfType<ActivatedAbility>(), a => Assert.Same(card, a.Source));
        Assert.All(card.EffectiveAbilities.OfType<TriggeredAbility>(), a => Assert.Same(card, a.Source));
        Transforming.Transform(rc, card).Should().BeTrue();
        card.EffectiveAbilities.Should().BeEquivalentTo(front);
        card.SagaState.Should().NotBeNull();
        var saga = card.SagaState!;
        for (int chapter = 0; chapter < saga.FinalChapter; chapter++)
        {
            await saga.AdvanceAndChapterAsync();
            await game.ResolveAsync();
        }
        card.Zone.Should().Be(ZoneType.Battlefield);
        card.GetEffectiveName().Should().Be(backName);
        card.SagaState.Should().BeNull();
        var old = card.Ref;
        game.Services.Zones.MoveCardTo(card, ZoneType.Exile);
        game.Services.Zones.MoveCardTo(card, ZoneType.Battlefield);
        card.Ref.Should().NotBe(old);
        card.MdfcState!.IsBackFace.Should().BeFalse();
        card.SagaState.Should().NotBeNull();
    }

    [Fact]
    public async Task BlinkOfGlasspoolShoreUsesTheMimicsEntryChoice()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        game.Place(game.Alice, "Grizzly Bears");
        var mimic = (Permanent)game.Place(game.Alice, "Glasspool Mimic", ZoneType.Hand);
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(mimic, [], MdfcBackFace: true))).Should().BeTrue();
        var shore = game.Alice.Zones.Battlefield.GetCards().OfType<Land>().Single();
        shore.GetEffectiveName().Should().Be("Glasspool Shore");
        game.Services.Zones.MoveCardTo(shore, ZoneType.Exile);
        game.Services.Zones.MoveCardTo(mimic, ZoneType.Battlefield);
        mimic.GetEffectiveName().Should().Be("Grizzly Bears");
        mimic.IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task BackPlayedRogueGainsAndLosesItsStaticPumpOnTheBattlefieldObject()
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        for (var i = 0; i < 8; i++) game.Place(game.Bob, "Mountain", ZoneType.Graveyard);
        var card = game.Place(game.Alice, "Blackbloom Rogue", ZoneType.Hand);
        var effects = game.Services.Effects.EffectCount;
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(card, [], MdfcBackFace: true))).Should().BeTrue();
        var permanent = game.Alice.Zones.Battlefield.GetCards().OfType<Land>().Single();
        game.Services.Effects.EffectCount.Should().Be(effects);
        var rc = ResolutionContext.For(game.Alice, null, null, null);
        Transforming.Transform(rc, permanent).Should().BeTrue();
        permanent.GetEffectivePower().Should().Be(5);
        Transforming.Transform(rc, permanent).Should().BeTrue();
        game.Services.Effects.EffectCount.Should().Be(effects);
    }

    [Fact]
    public async Task MoonmistInstructionReachesBlackbloomRogue()
    {
        using var game = new TestGame();
        var rogue = (Permanent)game.Enter(game.Alice, "Blackbloom Rogue");
        var bear = (Permanent)game.Enter(game.Alice, "Grizzly Bears");
        var moonmist = game.Game.CreateCard(game.Alice, "Moonmist");
        game.SetTurn(game.Alice);
        game.PushSpell(game.Alice, moonmist, new Effect("Transform all Humans.", rc =>
        {
            foreach (var human in game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
                .Where(p => CurrentTypes.HasSubtype(p, CardSubtype.Human)).ToArray())
                Transforming.Transform(rc, human);
            return ValueTask.CompletedTask;
        }));
        await game.ResolveAsync();
        bear.GetEffectiveName().Should().Be("Grizzly Bears");
        rogue.MdfcState!.IsBackFace.Should().BeTrue();
        CheckBog(rogue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaheeliCopiesThingAndTurnsPhysicalBlackbloom(bool playBog)
    {
        using var game = new TestGame();
        game.SetTurn(game.Alice);
        var physical = (Permanent)game.Place(game.Alice, "Blackbloom Rogue // Blackbloom Bog", ZoneType.Hand);
        game.AddMana(game.Alice, "{2}{B}");
        if (playBog)
            (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(physical, [], MdfcBackFace: true))).Should().BeTrue();
        else
        {
            (await game.CastAsync(game.Alice, physical)).Should().BeTrue();
            await game.ResolveAsync();
        }
        physical = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single();
        var coating = (Permanent)game.Enter(game.Alice, "Liquimetal Coating");
        var saheeli = (Permanent)game.Enter(game.Alice, "Saheeli, Sublime Artificer");
        var thing = (Permanent)game.Enter(game.Alice, "Thing in the Ice");
        (await game.ActivateAsync(game.Alice, coating.EffectiveAbilities.OfType<ActivatedAbility>().Single(), physical)).Should().BeTrue();
        await game.ResolveAsync();
        CurrentTypes.HasType(physical, CardType.Artifact).Should().BeTrue();
        game.Script(game.Alice).QueueTargets([physical]);
        game.Script(game.Alice).QueueTargets([thing]);
        var minus = saheeli.EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -2);
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateLoyaltyAbility(minus, []))).Should().BeTrue();
        await game.ResolveAsync();
        physical.GetEffectiveName().Should().Be("Thing in the Ice");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "{R}");
        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();
        await game.ResolveAsync();
        physical.MdfcState!.IsBackFace.Should().Be(!playBog, "the copy had no ice counters");
        game.Services.Effects.ExpireEndOfTurn();
        if (!playBog) CheckBog(physical);
        else
        {
            physical.GetEffectiveName().Should().Be("Blackbloom Rogue");
            physical.EffectiveAbilities.OfType<ManaAbility>().Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayerGateOnActualBlackbloomPlay(bool playBack)
    {
        using var game = new TestGame(playersGame: true);
        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, "{2}{B}");
        var card = game.Place(game.Alice, "Blackbloom Rogue // Blackbloom Bog", ZoneType.Hand);
        if (playBack)
        {
            Func<Task> tryBack = () => game.ActAsync(game.Alice, new PriorityAction.CastSpell(card, [], MdfcBackFace: true));
            (await tryBack.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("not proved");
        }
        else (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(card, [], MdfcBackFace: false))).Should().BeFalse();
        await game.ResolveAsync();
        card.Zone.Should().Be(ZoneType.Hand);
        game.Alice.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    private static void CheckBog(Permanent rogue)
    {
        using var assertions = new AssertionScope();
        CurrentTypes.HasType(rogue, CardType.Land).Should().BeTrue("the visible face is a land");
        rogue.GetEffectiveName().Should().Be("Blackbloom Bog");
        rogue.EffectiveAbilities.OfType<ManaAbility>().Select(m => m.ManaGenerated.Black).Should().Equal(1);
        rogue.EffectiveAbilities.OfType<KeywordAbility>().Select(k => k.Keyword).Should().NotContain("Menace");
    }

}
