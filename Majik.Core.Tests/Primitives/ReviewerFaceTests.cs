using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.CardData.Factories;
using Majik.Core.CardData;
using Majik.Core.Primitives;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Primitives;

public sealed class ReviewerFaceTests
{
    [Fact]
    public async Task TurningRiverglideShowsLavaglide()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Riverglide Pathway");
        var oldMana = land.EffectiveAbilities.OfType<ManaAbility>().Single();
        var changed = new List<PermanentFaceChanged>();
        game.Game.ObserveCard = (card, _) => ReferenceEquals(card, land)
            ? new FaceObservation(land.GetEffectiveName(), land.EffectiveAbilities.OfType<ManaAbility>().Single().ManaGenerated)
            : null;
        game.Services.EventBus.Subscribe<PermanentFaceChanged>(changed.Add);

        Turn(game, land);
        var change = changed.Should().ContainSingle().Which;
        change.Before.Should().Be(new FaceObservation("Riverglide Pathway", ManaCost.Parse("{U}")));
        change.After.Should().Be(new FaceObservation("Lavaglide Pathway", ManaCost.Parse("{R}")));
        land.GetEffectiveName().Should().Be("Lavaglide Pathway");
        var red = land.EffectiveAbilities.OfType<ManaAbility>().Should().ContainSingle().Which;
        red.ManaGenerated.Red.Should().Be(1);
        game.SetTurn(game.Alice);
        oldMana.CanActivate().Should().BeFalse();
        await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(land, oldMana));
        game.Alice.ManaPool.CanPay(ManaCost.Parse("{U}")).Should().BeFalse();
        land.IsTapped.Should().BeFalse();
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(land, red))).Should().BeTrue();
        game.Alice.ManaPool.CanPay(ManaCost.Parse("{R}")).Should().BeTrue();
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OnlyTheEnteringFaceMakesTheChoice(bool selectedBack, bool night)
    {
        using var game = new TestGame();
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var front = CardDefinition.Creature("Plain Front", "{1}", 1, 1).Build().Faces[0];
        var back = DauntlessBodyguardFactory.Definition.Faces[0];
        var print = new CardDefinition("Plain Front // Dauntless Bodyguard", Layout.Transform, Seq.Of(front, back));
        var permanent = (Creature)DefinitionBuild.Build(print, game.Alice);
        if (selectedBack) permanent.MdfcState!.TurnBackFaceUpToEnter();
        if (night)
        {
            permanent.AddFrontFaceAbility(new KeywordAbility("Daybound", permanent, game.Alice));
            game.Game.DayNight.BecomeNight();
        }
        var backUp = selectedBack || night;
        if (backUp) game.Script(game.Alice).QueueTargets([bear]);

        game.Enter(game.Alice, permanent);
        permanent.MdfcState!.IsBackFace.Should().Be(backUp);
        permanent.ChoicesMade?.Creature.Should().Be(backUp ? bear.Ref : null);
    }

    [Theory]
    [InlineData("Barkchannel Pathway", "Tidechannel Pathway", "{G}", "{U}")]
    public void OtherModalLandFacesUseTheSameBinding(string up, string down, string before, string after)
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, up);
        land.EffectiveAbilities.OfType<ManaAbility>().Should().ContainSingle().Which.ManaGenerated
            .Should().Be(ManaCost.Parse(before));
        Turn(game, land);
        land.GetEffectiveName().Should().Be(down);
        land.EffectiveAbilities.OfType<ManaAbility>().Should().ContainSingle().Which.ManaGenerated
            .Should().Be(ManaCost.Parse(after));
    }

    [Fact]
    public async Task APathwayPlayedBackFaceUpCanTurnToItsFrontFace()
    {
        using var game = new TestGame();
        var card = game.Place(game.Alice, "Riverglide Pathway", ZoneType.Hand);
        game.SetTurn(game.Alice);
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(card, [], MdfcBackFace: true))).Should().BeTrue();
        var land = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle().Which;
        land.GetEffectiveName().Should().Be("Lavaglide Pathway");

        Turn(game, land);

        land.GetEffectiveName().Should().Be("Riverglide Pathway");
        land.EffectiveAbilities.OfType<ManaAbility>().Should().ContainSingle().Which.ManaGenerated.Blue.Should().Be(1);
    }

    [Fact]
    public async Task ActivatedAbilityAndStaticEffectFollowTheirPrintedFaces()
    {
        using var game = new TestGame();
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var wedding = (Permanent)game.Place(game.Alice, "Wedding Announcement");
        var front = CardDefinition.Creature("Front", "{1}", 1, 1).Build().Faces[0];
        var back = DauntlessBodyguardFactory.Definition.Faces[0];
        var permanent = game.Place(game.Alice, (Permanent)DefinitionBuild.Build(new CardDefinition(
            "Front // Dauntless Bodyguard", Layout.Transform, Seq.Of(front, back)), game.Alice));
        var activation = permanent.AbilitiesOfEveryFace.OfType<ActivatedAbility>().Single();

        game.SetTurn(game.Alice);
        (await game.ActivateAsync(game.Alice, activation)).Should().BeFalse();
        bear.GetEffectivePower().Should().Be(2);
        Turn(game, wedding);
        bear.GetEffectivePower().Should().Be(3);
        Turn(game, wedding);
        bear.GetEffectivePower().Should().Be(2);
        Turn(game, permanent);
        (await game.ActivateAsync(game.Alice, activation)).Should().BeTrue();
    }

    [Fact]
    public async Task BirgiTriggersOnlyOnTheFrontAndHarnfelGrantsPlayOnlyAfterActivation()
    {
        using var game = new TestGame();
        var birgi = (Permanent)game.Place(game.Alice, "Birgi, God of Storytelling");
        game.SetTurn(game.Alice);

        await CastBear();
        game.Alice.ManaPool.CanPay(ManaCost.Parse("{R}")).Should().BeTrue();
        game.Alice.EmptyManaPool(Majik.Core.Mana.ManaDuration.Turn);

        Turn(game, birgi);
        await CastBear();
        game.Alice.ManaPool.CanPay(ManaCost.Parse("{R}")).Should().BeFalse();

        var discard = game.Place(game.Alice, "Mountain", ZoneType.Hand);
        var land = game.Place(game.Alice, "Forest", ZoneType.Library);
        (await game.ActivateAsync(game.Alice, birgi.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await game.ResolveAsync();
        discard.Zone.Should().Be(ZoneType.Graveyard);
        land.Zone.Should().Be(ZoneType.Exile);
        land.RuntimeExileLandPlayAllowedPlayer.Should().BeSameAs(game.Alice);

        async Task CastBear()
        {
            var bear = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
            game.AddMana(game.Alice, "{1}{G}");
            (await game.CastAsync(game.Alice, bear)).Should().BeTrue();
            await game.ResolveAsync();
        }
    }

    [Fact]
    public void CostAndPlayOffersFollowTheirRegisteredFace()
    {
        using var game = new TestGame();
        using var scope = game.Game.EnterScope();
        var front = CardDefinition.Creature("Front", "{1}", 1, 1).Build().Faces[0];
        var back = CardDefinition.Creature("Back", "", 1, 1).Build().Faces[0];
        var source = game.Place(game.Alice, (Permanent)DefinitionBuild.Build(
            new CardDefinition("Front // Back", Layout.Transform, Seq.Of(front, back)), game.Alice));
        var frames = new FrameBuildContext(source, new CardBuildContext(game.Alice, null, game.Services), 1);
        frames.Add(new SpellCostReductionAbility(_ => true, (_, _) => 1, "Spells cost {1} less."));
        var permission = new ZonePlayPermission { From = ZoneType.Graveyard, Lands = _ => true };
        frames.WhileOnBattlefield(() =>
        {
            var token = new object();
            ZonePlayPermissions.Add(token, game.Alice, permission);
            return () => ZonePlayPermissions.Remove(token);
        });
        var spell = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var land = game.Place(game.Alice, "Forest", ZoneType.Graveyard);

        Check(false);
        Turn(game, source);
        Check(true);
        Turn(game, source);
        Check(false);

        void Check(bool backUp)
        {
            CostReduction.GetEffectiveCost(spell, game.Alice).Should().Be(ManaCost.Parse(backUp ? "{G}" : "{1}{G}"));
            PlayPermissions.Lands(game.Alice, [game.Alice, game.Bob], game.Alice).Contains(land).Should().Be(backUp);
        }
    }

    [Fact]
    public void OnlyTheDestinationFaceCanReplaceTheTurn()
    {
        using var game = new TestGame();
        var front = CardDefinition.Creature("Front", "{1}", 1, 1).Build().Faces[0];
        var back = CardDefinition.Creature("Back", "", 1, 1).Build().Faces[0];
        var source = game.Place(game.Alice, (Permanent)DefinitionBuild.Build(
            new CardDefinition("Front // Back", Layout.Transform, Seq.Of(front, back)), game.Alice));
        var frames = new FrameBuildContext(source, new CardBuildContext(game.Alice, null, game.Services), 0);
        frames.Replace(new LambdaReplacement<FaceTurnIntent>((turn, _) => ReferenceEquals(turn.Permanent, source),
            (_, _) => null));

        Turn(game, source);
        Transforming.Transform(ResolutionContext.For(game.Alice, null, null, null), source).Should().BeFalse();
        source.MdfcState!.IsBackFace.Should().BeTrue();
    }

    private static void Turn(TestGame game, Permanent permanent) =>
        Transforming.Transform(ResolutionContext.For(game.Alice, null, null, null), permanent).Should().BeTrue();

    private sealed record FaceObservation(string Name, ManaCost Mana) : ICardObservation;
}
