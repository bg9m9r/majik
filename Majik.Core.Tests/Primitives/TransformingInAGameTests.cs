using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Definitions;
using Majik.Core.Services;
using Majik.Core.Events;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Primitives;

public sealed class TransformingInAGameTests
{
    [Theory]
    [InlineData("Lightning Bolt", false, false)]
    [InlineData("Forest", true, false)]
    [InlineData("Lightning Bolt", true, true)]
    public async Task DelverUsesItsControllersUpkeepAndRevealChoice(string topName, bool reveal, bool transforms)
    {
        using var game = new TestGame();
        var delver = (Permanent)game.Game.CreateCard(game.Alice, "Delver of Secrets");
        game.Place(game.Bob, delver);
        var top = game.Place(game.Bob, topName, ZoneType.Library);
        var revealed = new List<CardRevealedEvent>();
        var changed = new List<PermanentFaceChanged>();
        game.Services.EventBus.Subscribe<CardRevealedEvent>(revealed.Add);
        game.Services.EventBus.Subscribe<PermanentFaceChanged>(changed.Add);

        game.SetTurn(game.Alice);
        await game.BeginStepAsync(StepStateType.Upkeep);
        revealed.Should().BeEmpty();

        game.SetTurn(game.Bob);
        game.Script(game.Bob).QueueYesNo(reveal);
        await game.BeginStepAsync(StepStateType.Upkeep);
        revealed.Select(e => e.Card).Should().Equal(reveal ? [top] : []);
        changed.Select(e => e.Permanent).Should().Equal(transforms ? [delver] : []);
        delver.MdfcState!.TransformCount.Should().Be(transforms ? 1 : 0);
        delver.GetEffectiveName().Should().Be(transforms ? "Insectile Aberration" : "Delver of Secrets");
    }

    [Fact]
    public async Task DayboundPermanentsTurnTogetherAndNightEntryIsNotATransform()
    {
        using var game = new TestGame();
        foreach (var player in game.Players)
            for (var i = 0; i < 4; i++) game.Place(player, "Forest", ZoneType.Library);
        var first = (Permanent)game.Enter(game.Alice, "Graveyard Trespasser");
        var second = (Permanent)game.Enter(game.Bob, "Graveyard Trespasser");
        game.Game.DayNight.IsDay.Should().BeTrue();
        var changed = new List<PermanentFaceChanged>();
        game.Services.EventBus.Subscribe<PermanentFaceChanged>(e =>
        {
            first.MdfcState!.IsBackFace.Should().Be(second.MdfcState!.IsBackFace);
            changed.Add(e);
        });

        await game.RunTurnAsync(game.Alice, turn: 1);
        await game.RunTurnAsync(game.Bob, turn: 2);

        game.Game.DayNight.IsNight.Should().BeTrue();
        changed.Select(e => e.Permanent).Should().BeEquivalentTo([first, second]);
        changed.Should().OnlyContain(e => e.Kind == FaceChangeKind.Transform);
        var entrant = (Permanent)game.Enter(game.Alice, "Graveyard Trespasser");
        entrant.Name.Should().Be("Graveyard Glutton");
        entrant.MdfcState!.TransformCount.Should().Be(0);
        changed.Should().HaveCount(2);

        game.Game.DayNight.BecomeDay();
        await game.ResolveAsync();
        changed.Should().HaveCount(5);
        first.Name.Should().Be("Graveyard Trespasser");
        second.Name.Should().Be("Graveyard Trespasser");
        entrant.MdfcState.TransformCount.Should().Be(1);
    }

    [Fact]
    public async Task AFaceThatGainsDayboundAtNightTurnsBeforePriority()
    {
        using var game = new TestGame();
        game.Game.DayNight.BecomeNight();
        var permanent = (Permanent)game.Place(game.Alice, "Delver of Secrets");
        permanent.MdfcState!.IsBackFace.Should().BeFalse();

        game.Services.Effects.Register(AbilityEffects.Grant(permanent, "Daybound"));
        await game.ResolveAsync();

        permanent.MdfcState.IsBackFace.Should().BeTrue();
        permanent.MdfcState.TransformCount.Should().Be(1);
        game.Game.DayNight.IsNight.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransformAndConvertShareOneCountAndExposeTheIncomingFace(bool convertResolvesFirst)
    {
        using var game = new TestGame();
        var front = CardDefinition.Creature("Fixture Front", "{1}", 1, 1)
            .Activated(c => c.Mana("{1}"), _ => { }, new EffectDef.TransformSelf())
            .Activated(c => c.Mana("{2}"), _ => { }, new EffectDef.ConvertSelf()).Build();
        var back = CardDefinition.Creature("Fixture Back", "", 3, 4)
            .WithType(CardType.Artifact).WithKeyword("Flying").Build();
        var definition = new CardDefinition("Fixture Front // Fixture Back", Layout.Transform, Seq.Of(front.Faces[0], back.Faces[0]));
        var card = game.Enter(game.Alice, (Permanent)DefinitionBuild.Build(definition, game.Bob));
        var triggers = 0;
        var incoming = new TriggeredAbility(card, game.Alice,
            Triggers.OnThisTransformsInto(p => p.GetEffectiveName() == "Fixture Back" && CurrentTypes.HasType(p, CardType.Artifact)),
            effects: [new Effect("Count the incoming trigger", () => triggers++)],
            activeZones: [ZoneType.Battlefield]);
        card.AddBackFaceAbility(incoming);
        game.Services.Triggers.RegisterTriggeredAbility(incoming);
        var changed = new List<PermanentFaceChanged>();
        game.Services.EventBus.Subscribe<PermanentFaceChanged>(changed.Add);
        var stamp = card.Timestamp;
        var identity = card.Ref;
        CountersService.Add(card, CounterType.PlusOnePlusOne);
        var activations = card.Abilities.OfType<ActivatedAbility>().ToArray();

        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, "{3}");
        (await game.ActivateAsync(game.Alice, activations[convertResolvesFirst ? 0 : 1])).Should().BeTrue();
        (await game.ActivateAsync(game.Alice, activations[convertResolvesFirst ? 1 : 0])).Should().BeTrue();
        await game.ResolveAsync();

        changed.Should().ContainSingle().Which.Kind.Should().Be(
            convertResolvesFirst ? FaceChangeKind.Convert : FaceChangeKind.Transform);
        triggers.Should().Be(1);
        card.Ref.Should().Be(identity);
        card.Timestamp.Should().NotBe(stamp);
        card.MdfcState!.TransformCount.Should().Be(1);
        card.HasEffectiveKeyword("Flying").Should().BeTrue();
        card.GetEffectivePower().Should().Be(4);
        card.EffectiveAbilities.OfType<ActivatedAbility>().Should().BeEmpty();
    }

    [Fact]
    public async Task CastingConvertedCarriesTheSpellFaceThroughEntryWithoutTurning()
    {
        using var game = new TestGame();
        var front = CardDefinition.Creature("Fixture Robot", "{8}", 2, 2).Build().Faces[0].Printed
            with { OracleText = "More Than Meets the Eye {2}" };
        var back = CardDefinition.Artifact("Fixture Vehicle", "").WithSubtype(CardSubtype.Vehicle).Build().Faces[0];
        var definition = new CardDefinition("Fixture Robot // Fixture Vehicle", Layout.Transform,
            Seq.Of(new FaceDef(front, Seq<Majik.Core.Layers.AbilityDef>.Empty), back));
        var card = game.Place(game.Alice, (Permanent)DefinitionBuild.Build(definition, game.Alice), ZoneType.Hand);
        var events = new List<PermanentFaceChanged>();
        game.Services.EventBus.Subscribe<PermanentFaceChanged>(events.Add);
        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, "{2}");

        var alternative = CastConvertedCost.Of(card);
        alternative.Should().NotBeNull();
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(card, [], AlternativeCost: alternative))).Should().BeTrue(string.Join("; ", game.Script(game.Alice).ActionsReversed));
        game.Alice.SpendablePool(Majik.Core.Mana.ManaSpendContext.None).CanPay(Majik.Core.ValueObjects.ManaCost.Parse("{1}")).Should().BeFalse();
        card.Name.Should().Be("Fixture Vehicle");
        CurrentTypes.HasType(card, CardType.Creature).Should().BeFalse();
        var original = (Majik.Core.Spells.Spell)game.Services.Stack.Top!;
        var registered = game.Services.Effects.RegisteredEffects.Count();
        SpellCopier.PushCopyOfTopSpell(game.Services.Stack, original, game.Bob);
        game.Services.Effects.RegisteredEffects.Should().HaveCount(registered);
        var copy = (Majik.Core.Spells.Spell)game.Services.Stack.Top!;
        // CR 202.3b: a copy of a back face has mana value 0, as a spell and as the token.
        Majik.Core.Rules.SpellManaValue.Of(copy).Should().Be(0);
        Majik.Core.Rules.SpellManaValue.Of(original).Should().Be(8);
        await game.ResolveAsync();
        var token = game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.IsToken);
        token.MdfcState!.IsBackFace.Should().BeTrue();
        token.Name.Should().Be("Fixture Vehicle");
        Majik.Core.Rules.SpellManaValue.Of(token).Should().Be(0);
        Majik.Core.Rules.SpellManaValue.Of((Permanent)card).Should().Be(8);

        card.Zone.Should().Be(ZoneType.Battlefield);
        card.Name.Should().Be("Fixture Vehicle");
        card.MdfcState!.IsBackFace.Should().BeTrue();
        card.MdfcState.TransformCount.Should().Be(0);
        events.Should().BeEmpty();
    }

    [Fact]
    public void APhysicalDfcTurnsUnderACopyAndRevealsItsBackWhenTheCopyEnds()
    {
        using var game = new TestGame();
        var delver = (Permanent)game.Place(game.Alice, "Delver of Secrets");
        var bear = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var copy = CopyEffects.RegisterCopy(game.Services.Effects, delver, bear);
        CountersService.Add(delver, CounterType.PlusOnePlusOne);

        Transforming.Transform(ResolutionContext.For(game.Alice, null, null, null), delver).Should().BeTrue();

        delver.MdfcState!.IsBackFace.Should().BeTrue();
        delver.GetEffectiveName().Should().Be("Grizzly Bears");
        delver.GetEffectivePower().Should().Be(3);
        game.Services.Effects.Unregister(copy);
        delver.GetEffectiveName().Should().Be("Insectile Aberration");
        delver.GetEffectivePower().Should().Be(4);
    }

    [Fact]
    public void DestinationReplacementAppliesBeforeTheFaceChangeEvent()
    {
        using var game = new TestGame();
        var card = (Permanent)game.Place(game.Alice, "Delver of Secrets");
        var effects = game.Services.Replacements;
        effects.Register(new LambdaReplacement<FaceTurnIntent>(
            (turn, _) => ReferenceEquals(turn.Permanent, card) && turn.ToBackFace,
            (turn, _) =>
            {
                card.MdfcState!.IsBackFace.Should().BeFalse();
                CountersService.Add(card, CounterType.PlusOnePlusOne);
                return turn;
            }));
        var observedPower = 0;
        game.Services.EventBus.Subscribe<PermanentFaceChanged>(e => observedPower = e.Permanent.GetEffectivePower());

        Transforming.Convert(ResolutionContext.For(game.Alice, null, null, null), card).Should().BeTrue();

        observedPower.Should().Be(4);
    }

    [Fact]
    public void EntryAndResetCannotBeUsedToTurnAPermanent()
    {
        using var game = new TestGame();
        var card = (Permanent)game.Place(game.Alice, "Delver of Secrets");
        var faces = card.MdfcState!;
        Action entry = faces.TurnBackFaceUpToEnter;
        Action reset = faces.ReturnToFrontFace;

        entry.Should().Throw<InvalidOperationException>();
        reset.Should().Throw<InvalidOperationException>();
        faces.TransformCount.Should().Be(0);
        faces.IsBackFace.Should().BeFalse();
    }

    [Fact]
    public async Task ATokenCopyOfAnIncubatorUsesItsOwnPaidActivationAndFaces()
    {
        using var game = new TestGame();
        var donor = TokenFactory.CreatePredefined(PredefinedToken.Incubator, game.Bob, plusOneCounters: 3).Single();
        var copy = TokenFactory.CreateCopies(donor, game.Alice).Single();
        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        CountersService.Add(copy, CounterType.PlusOnePlusOne);
        var identity = copy.Ref;
        var turned = new List<PermanentFaceChanged>();
        game.Services.EventBus.Subscribe<PermanentFaceChanged>(turned.Add);

        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, "{2}");
        (await game.ActivateAsync(game.Alice, copy.EffectiveAbilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await game.ResolveAsync();

        turned.Should().ContainSingle().Which.Permanent.Should().BeSameAs(copy);
        donor.MdfcState!.TransformCount.Should().Be(0);
        copy.Ref.Should().Be(identity);
        copy.MdfcState!.TransformCount.Should().Be(1);
        CurrentTypes.HasSubtype(copy, CardSubtype.Phyrexian).Should().BeTrue();
        copy.GetEffectivePower().Should().Be(1);
    }

    [Fact]
    public async Task AQueuedSelfTransformCannotTurnThePermanentThatReturnedFromExile()
    {
        using var game = new TestGame();
        var front = CardDefinition.Creature("Fixture Front", "{1}", 1, 1)
            .Activated(c => c.Mana("{1}"), _ => { }, new EffectDef.TransformSelf()).Build().Faces[0];
        var back = CardDefinition.Creature("Fixture Back", "", 3, 3).Build().Faces[0];
        var definition = new CardDefinition("Fixture Front // Fixture Back", Layout.Transform, Seq.Of(front, back));
        var card = game.Enter(game.Alice, (Permanent)DefinitionBuild.Build(definition, game.Alice));
        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, "{1}");
        (await game.ActivateAsync(game.Alice, card.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        var formerObject = card.Ref;

        game.Services.Zones.MoveCardTo(card, ZoneType.Exile);
        game.Services.Zones.MoveCardTo(card, ZoneType.Battlefield);
        await game.ResolveAsync();

        card.Ref.Should().NotBe(formerObject);
        card.MdfcState!.TransformCount.Should().Be(0);
        card.MdfcState.IsBackFace.Should().BeFalse();
    }

    [Fact]
    public async Task MovingAnOlderRoleMakesItTheNewestOnItsNewHost()
    {
        using var game = new TestGame();
        var first = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var second = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var moved = TokenFactory.CreatePredefined(PredefinedToken.MonsterRole, game.Alice, attachedTo: first).Single();
        var other = TokenFactory.CreatePredefined(PredefinedToken.RoyalRole, game.Alice, attachedTo: second).Single();

        moved.AttachTo(second);
        await game.ResolveAsync();

        moved.Zone.Should().Be(ZoneType.Battlefield);
        moved.AttachedTo.Should().BeSameAs(second);
        other.Zone.Should().NotBe(ZoneType.Battlefield);
    }
}
