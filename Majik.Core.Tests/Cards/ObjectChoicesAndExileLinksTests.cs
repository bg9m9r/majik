using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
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

    // Dauthi Voidwalker's void counter is a counter on the exiled card
    // (CR 122.1), not an "exiled with" link: any Voidwalker, including a later
    // object of the same card, may choose any such card an opponent owns.
    [Fact]
    public async Task DauthiVoidwalker_Recast_MayStillPlayACardWithAVoidCounter()
    {
        var voidwalker = (Creature)_game.Place(Alice, "Dauthi Voidwalker");
        var bears = (Card)Dies(_game.Place(Bob, "Grizzly Bears"));
        bears.HasVoidCounter.Should().BeTrue();

        BounceAndReturn(voidwalker);
        await SacrificeVoidwalker(voidwalker);

        _game.SetTurn(Alice, StepStateType.PreCombatMain, turn: 3);
        (await CastFromExile(bears)).Should().BeTrue("it may be played this turn without paying its mana cost");
        await _game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.Controller.Should().BeSameAs(Alice);
        bears.HasVoidCounter.Should().BeFalse("the permanent is a new object (CR 400.7, 122.2)");
    }

    [Fact]
    public async Task DauthiVoidwalker_ChoosesOnlyCardsAnOpponentOwnsWithAVoidCounter()
    {
        var voidwalker = (Creature)_game.Place(Alice, "Dauthi Voidwalker");
        var plain = (Card)_game.Place(Bob, "Grizzly Bears", ZoneType.Exile);

        await SacrificeVoidwalker(voidwalker);

        plain.HasVoidCounter.Should().BeFalse();
        _game.SetTurn(Alice, StepStateType.PreCombatMain, turn: 3);
        plain.RuntimeExileCastAllowedCaster.Should().BeNull("a card exiled without a void counter is not one of them");
    }

    [Fact]
    public async Task DauthiVoidwalker_ThePermissionEndsWithTheTurn()
    {
        var voidwalker = (Creature)_game.Place(Alice, "Dauthi Voidwalker");
        var bears = (Card)Dies(_game.Place(Bob, "Grizzly Bears"));
        await SacrificeVoidwalker(voidwalker);
        bears.RuntimeExileCastAllowedCaster.Should().BeSameAs(Alice);

        await _game.BeginStepAsync(StepStateType.Cleanup);

        bears.RuntimeExileCastAllowedCaster.Should().BeNull("\"this turn\" ends at cleanup (CR 514.2)");
        bears.HasVoidCounter.Should().BeTrue("the counter stays; another Voidwalker may still choose it");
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
    public async Task SkyclaveApparition_TheExiledCardsOwner_GetsTheToken()
    {
        // Oracle: "the exiled card's owner creates" the token, not the player
        // who controlled the permanent.
        var bears = (Card)_game.Place(Alice, "Grizzly Bears");
        bears.ChangeController(Bob);
        _game.Script(Alice).QueueTargets([bears]);
        var skyclave = _game.Enter(Alice, "Skyclave Apparition");
        await _game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Exile);

        await Leaves(skyclave);

        Alice.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Illusion");
        Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Illusion");
    }

    [Fact]
    public void AReversedCast_FromExile_IsStillExiledWithItsSource()
    {
        // CR 732.1 — the card is back as the object it was, so still linked.
        var valgavoth = (Creature)_game.Place(Alice, "Valgavoth, Terror Eater");
        var bears = Dies(_game.Place(Bob, "Grizzly Bears"));
        var checkpoint = CastCheckpoint.Of(bears);

        _game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Stack);
        valgavoth.CardsExiledWithThis.Should().BeEmpty("on the stack it is not an exiled card");
        _game.Services.Zones.MoveCard(bears, ZoneType.Stack, ZoneType.Exile);
        checkpoint.Reverse();

        valgavoth.CardsExiledWithThis.Should().Equal(bears);
    }

    // ---- a simulated copy ------------------------------------------------

    [Fact]
    public void ASimulatedCopy_CarriesChoicesAndExiledWith_AsItsOwn()
    {
        var heart = _game.Place(Alice, "Coldsteel Heart");
        ColorChoice.Of(heart)!.Choose(ManaColor.Green);
        var valgavoth = (Creature)_game.Place(Alice, "Valgavoth, Terror Eater");
        var bears = Dies(_game.Place(Bob, "Grizzly Bears"));

        var copy = GameStateCloner.Clone([Alice, Bob]);

        var copyOfAlice = copy.Players[0].Zones.Battlefield.GetCards().ToList();
        var copyHeart = copyOfAlice.Single(c => c.Name == "Coldsteel Heart");
        var copyValgavoth = (Creature)copyOfAlice.Single(c => c.Name == "Valgavoth, Terror Eater");
        var copyBears = copy.Players[1].Zones.Exile.GetCards().Single();

        ColorChoice.Of(copyHeart)!.Chosen.Should().Be(ManaColor.Green);
        copyBears.Should().NotBeSameAs(bears);
        copyValgavoth.CardsExiledWithThis.Should().Equal(copyBears);

        ColorChoice.Of(copyHeart)!.Choose(ManaColor.Blue);
        copyValgavoth.ForgetExiledBy(copyValgavoth.Ref, copyBears);

        ColorChoice.Of(heart)!.Chosen.Should().Be(ManaColor.Green, "a choice in the copy stays in the copy");
        valgavoth.CardsExiledWithThis.Should().Equal(bears);
    }

    [Fact]
    public void ASimulatedCopy_CarriesAVoidCounter()
    {
        _game.Place(Alice, "Dauthi Voidwalker");
        var bears = (Card)Dies(_game.Place(Bob, "Grizzly Bears"));

        var copy = GameStateCloner.Clone([Alice, Bob]);

        var copyBears = (Card)copy.Players[1].Zones.Exile.GetCards().Single();
        copyBears.Should().NotBeSameAs(bears);
        copyBears.HasVoidCounter.Should().BeTrue();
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

    // The cast a player offered the exile permission makes (RuntimeExileCastAltCostProbe).
    private Task<bool> CastFromExile(Card card) =>
        _game.ActAsync(Alice, new PriorityAction.CastSpell(card, [],
            AlternativeCost: new ExileCastAlternativeCost("from exile", card.RuntimeExileCastCost!)));

    private async Task SacrificeVoidwalker(Creature voidwalker)
    {
        voidwalker.HasSummoningSickness = false;
        (await _game.ActivateAsync(Alice, voidwalker.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await _game.ResolveAsync();
        voidwalker.Zone.Should().Be(ZoneType.Graveyard, "it was sacrificed to pay the cost");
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
