using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4577 / #4554 — what a permanent chose as it entered (CR 614.12) and what it
/// has exiled (CR 607.2a) belong to that object. A card that leaves and comes
/// back is a new object (CR 400.7) and has neither.
/// </summary>
public sealed class ObjectChoicesAndExileLinksTests
{
    private static readonly string[] Library = ["Mountain", "Island", "Swamp", "Forest"];

    private readonly TestGame _game = new(alice: new(Deck: Library), bob: new(Deck: Library));

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    // ---- choices made as it enters (CR 614.12) ---------------------------

    [Fact]
    public async Task AChosenCreatureType_DoesNotSurviveABlink()
    {
        var mimic = _game.Place(Alice, "Metallic Mimic", ZoneType.Hand);
        _game.Script(Alice).QueueChoice(options =>
            [options.OfType<CreatureTypeOption>().Single(o => o.Name == "Goblin")]);
        await CastAndResolve(mimic, "2");
        CreatureTypes.ChosenFor(mimic).Should().Be("Goblin");

        Blink(mimic);

        CreatureTypes.ChosenFor(mimic).Should().BeNull("the returned Mimic is a new object (CR 400.7)");
    }

    [Fact]
    public async Task AChosenColor_DoesNotSurviveABlink()
    {
        var heart = _game.Place(Alice, "Coldsteel Heart", ZoneType.Hand);
        _game.Script(Alice).QueueChoice(_ => [ManaColor.Red]);
        await CastAndResolve(heart, "2");
        ColorChoice.Of(heart)!.Chosen.Should().Be(ManaColor.Red);

        Blink(heart);

        ColorChoice.Of(heart)!.Chosen.Should().Be(ManaColor.White, "nothing was chosen for the new object");
    }

    [Fact]
    public async Task AChosenCardName_DoesNotSurviveABlink()
    {
        var needle = _game.Place(Alice, "Pithing Needle", ZoneType.Hand);
        _game.Script(Alice).QueueCardName("Lightning Bolt");
        await CastAndResolve(needle, "1");
        CardNameChoice.ChosenFor(needle).Should().Be("Lightning Bolt");

        Blink(needle);

        CardNameChoice.ChosenFor(needle).Should().BeNull();
    }

    // ---- "exiled with" (CR 607.2a), #4554 --------------------------------

    [Fact]
    public async Task BomatCourier_Sacrificed_ReturnsWhatItExiled()
    {
        var courier = (Creature)_game.Place(Alice, "Bomat Courier");
        var exiled = await AttackAndExile(courier);

        await SacrificeCourier(courier);

        exiled.Zone.Should().Be(ZoneType.Hand, "the ability of the sacrificed Courier names that object (CR 608.2h)");
    }

    [Fact]
    public async Task BomatCourier_Recast_DoesNotReturnWhatTheEarlierOneExiled()
    {
        var courier = (Creature)_game.Place(Alice, "Bomat Courier");
        var exiled = await AttackAndExile(courier);

        BounceAndReturn(courier);
        courier.CardsExiledWithThis.Should().BeEmpty();
        await SacrificeCourier(courier);

        exiled.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task EmperorOfBones_Adapted_ReturnsTheCreatureItExiled()
    {
        var (emperor, bears) = await EmperorExilesBears();

        await Adapt(emperor);

        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task EmperorOfBones_Recast_DoesNotReturnWhatTheEarlierOneExiled()
    {
        var (emperor, bears) = await EmperorExilesBears();

        BounceAndReturn(emperor);
        await Adapt(emperor);

        emperor.Counters.HasAny.Should().BeTrue("the counters that trigger the return were put on it");
        bears.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task DauthiVoidwalker_Recast_HasNoCardWithAVoidCounter()
    {
        var voidwalker = (Creature)_game.Place(Alice, "Dauthi Voidwalker");
        var bears = Dies(_game.Place(Bob, "Grizzly Bears"));
        voidwalker.CardsExiledWithThis.Should().Equal(bears);

        BounceAndReturn(voidwalker);

        voidwalker.CardsExiledWithThis.Should().BeEmpty();
        voidwalker.HasSummoningSickness = false;
        _game.AddMana(Alice, "2");
        var activated = await _game.ActivateAsync(Alice, voidwalker.Abilities.OfType<ActivatedAbility>().Single());
        activated.Should().BeFalse("there is no void counter to remove for this object");
    }

    [Fact]
    public void Valgavoth_Recast_HasExiledNothing()
    {
        var valgavoth = (Creature)_game.Place(Alice, "Valgavoth, Terror Eater");
        var bears = Dies(_game.Place(Bob, "Grizzly Bears"));
        valgavoth.CardsExiledWithThis.Should().Equal(bears);

        BounceAndReturn(valgavoth);

        valgavoth.CardsExiledWithThis.Should().BeEmpty();
    }

    [Fact]
    public async Task SkyclaveApparition_ASecondObject_GivesNoTokenForTheFirstOnesExile()
    {
        var bears = _game.Place(Bob, "Grizzly Bears");
        _game.Script(Alice).QueueTargets([bears]);
        var skyclave = _game.Enter(Alice, "Skyclave Apparition");
        await _game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Exile);

        await Leaves(skyclave);
        Bob.Zones.Battlefield.GetCards().Should().ContainSingle("one Illusion token");

        _game.Services.Zones.MoveCard(skyclave, ZoneType.Graveyard, ZoneType.Hand);
        _game.Services.Zones.MoveCard(skyclave, ZoneType.Hand, ZoneType.Battlefield, Alice);
        _game.Script(Alice).QueueTargets([]);
        await _game.ResolveAsync();
        await Leaves(skyclave);

        Bob.Zones.Battlefield.GetCards().Should().ContainSingle("the second object exiled nothing");
    }

    [Fact]
    public void AReversedCast_FromExile_IsStillExiledWithItsSource()
    {
        // CR 732.1 — the card is back as the object it was, so still linked.
        var voidwalker = (Creature)_game.Place(Alice, "Dauthi Voidwalker");
        var bears = Dies(_game.Place(Bob, "Grizzly Bears"));
        var checkpoint = CastCheckpoint.Of(bears);

        _game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Stack);
        voidwalker.CardsExiledWithThis.Should().BeEmpty("on the stack it is not an exiled card");
        _game.Services.Zones.MoveCard(bears, ZoneType.Stack, ZoneType.Exile);
        checkpoint.Reverse();

        voidwalker.CardsExiledWithThis.Should().Equal(bears);
    }

    // ---- a simulated copy ------------------------------------------------

    [Fact]
    public void ASimulatedCopy_CarriesChoicesAndExiledWith_AsItsOwn()
    {
        var heart = _game.Place(Alice, "Coldsteel Heart");
        ColorChoice.Of(heart)!.Choose(ManaColor.Green);
        var voidwalker = (Creature)_game.Place(Alice, "Dauthi Voidwalker");
        var bears = Dies(_game.Place(Bob, "Grizzly Bears"));

        var copy = GameStateCloner.Clone([Alice, Bob]);

        var copyOfAlice = copy.Players[0].Zones.Battlefield.GetCards().ToList();
        var copyHeart = copyOfAlice.Single(c => c.Name == "Coldsteel Heart");
        var copyWalker = (Creature)copyOfAlice.Single(c => c.Name == "Dauthi Voidwalker");
        var copyBears = copy.Players[1].Zones.Exile.GetCards().Single();

        ColorChoice.Of(copyHeart)!.Chosen.Should().Be(ManaColor.Green);
        copyBears.Should().NotBeSameAs(bears);
        copyWalker.CardsExiledWithThis.Should().Equal(copyBears);

        ColorChoice.Of(copyHeart)!.Choose(ManaColor.Blue);
        copyWalker.ForgetExiledBy(copyWalker.Ref, copyBears);

        ColorChoice.Of(heart)!.Chosen.Should().Be(ManaColor.Green, "a choice in the copy stays in the copy");
        voidwalker.CardsExiledWithThis.Should().Equal(bears);
    }

    // ---- acts ------------------------------------------------------------

    private async Task CastAndResolve(ICard card, string mana)
    {
        _game.AddMana(Alice, mana);
        (await _game.CastAsync(Alice, card)).Should().BeTrue();
        await _game.ResolveAsync();
        card.Zone.Should().Be(ZoneType.Battlefield);
    }

    private void Blink(ICard card)
    {
        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Exile);
        _game.Services.Zones.MoveCard(card, ZoneType.Exile, ZoneType.Battlefield, Alice);
    }

    private void BounceAndReturn(ICard card)
    {
        _game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Hand);
        _game.Services.Zones.MoveCard(card, ZoneType.Hand, ZoneType.Battlefield, Alice);
    }

    private ICard Dies(ICard permanent)
    {
        _game.Services.Zones.MoveCard(permanent, ZoneType.Battlefield, ZoneType.Graveyard);
        permanent.Zone.Should().Be(ZoneType.Exile, "the replacement exiles it instead");
        return permanent;
    }

    private async Task Leaves(ICard permanent)
    {
        _game.Services.Zones.MoveCard(permanent, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.ResolveAsync();
    }

    private async Task<ICard> AttackAndExile(Creature courier)
    {
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(courier, Bob)]));
        await _game.RunTurnAsync(Alice);
        var exiled = Alice.Zones.Exile.GetCards().Single();
        courier.CardsExiledWithThis.Should().Equal(exiled);
        return exiled;
    }

    private async Task SacrificeCourier(Creature courier)
    {
        _game.SetTurn(Alice, StepStateType.PreCombatMain, turn: 3);
        _game.AddMana(Alice, "R");
        (await _game.ActivateAsync(Alice, courier.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await _game.ResolveAsync();
        courier.Zone.Should().Be(ZoneType.Graveyard);
    }

    private async Task<(Creature Emperor, ICard Bears)> EmperorExilesBears()
    {
        var emperor = (Creature)_game.Place(Alice, "Emperor of Bones");
        var bears = _game.Place(Bob, "Grizzly Bears", ZoneType.Graveyard);
        _game.Script(Alice).QueueTargets([bears]);
        await _game.BeginStepAsync(StepStateType.BeginningOfCombat);
        bears.Zone.Should().Be(ZoneType.Exile);
        return (emperor, bears);
    }

    private async Task Adapt(Creature emperor)
    {
        _game.AddMana(Alice, "1B");
        (await _game.ActivateAsync(Alice, emperor.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await _game.ResolveAsync();
    }
}
