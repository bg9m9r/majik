using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4729 and #4753 — each of these cards had text only in a factory overload no
/// game called. Here each is built as a deck builds it and the text is seen to
/// work through the game's own casting, combat and turns.
/// </summary>
public sealed class DeckBuiltCardTextTests
{
    private static readonly string[] Deck = ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain"];

    private readonly TestGame _game = new(alice: new(Deck: Deck), bob: new(Deck: Deck));
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private Creature Bear(Player owner, int power = 2, int toughness = 2)
    {
        var bear = new Creature("Test Bear", "{1}{G}", power, toughness);
        _game.Place(owner, bear);
        return bear;
    }

    private Card OnBattlefield(Player owner, string name) => _game.Place(owner, name);

    private async Task<Card> CastAndResolve(Player player, string name, string mana)
    {
        var card = _game.Place(player, name, ZoneType.Hand);
        _game.AddMana(player, mana);
        (await _game.CastAsync(player, card)).Should().BeTrue($"{name} is cast");
        await _game.ResolveAsync();
        return card;
    }

    private async Task Bolt(Player caster, object target)
    {
        var bolt = _game.Place(caster, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(caster, "R");
        (await _game.CastAsync(caster, bolt, target)).Should().BeTrue();
        await _game.ResolveAsync();
    }

    private void Attack(Player attacker, Player defender, params Permanent[] creatures) =>
        _game.Script(attacker).QueueAttackers(
            new CombatPlan(creatures.Select(c => new AttackerDeclaration(c, defender)).ToList()));

    private static ActivatedAbility Activated(ICard card) => card.Abilities.OfType<ActivatedAbility>().Single();

    [Fact]
    public async Task AbzanFalconer_CreaturesWithACounterFly_WhileItIsOnTheBattlefield()
    {
        var bear = Bear(Alice);
        bear.Counters.Add(CounterType.PlusOnePlusOne, 1);
        bear.HasEffectiveKeyword("Flying").Should().BeFalse();

        var falconer = await CastAndResolve(Alice, "Abzan Falconer", "2W");

        bear.HasEffectiveKeyword("Flying").Should().BeTrue();
        _game.Services.Zones.MoveCard(falconer, ZoneType.Battlefield, ZoneType.Graveyard);
        bear.HasEffectiveKeyword("Flying").Should().BeFalse("CR 611.3a — the static left with the Falconer");
    }

    [Fact]
    public async Task AdantoVanguard_HitsForThreeWhenItAttacks()
    {
        var vanguard = (Creature)OnBattlefield(Alice, "Adanto Vanguard");
        Attack(Alice, Bob, vanguard);

        await _game.RunTurnAsync(Alice);

        Bob.LifeTotal.Should().Be(17);
        vanguard.GetPower().Should().Be(1, "it is no longer attacking");
    }

    [Fact]
    public async Task ArdentRecruit_IsThreeThreeWithThreeArtifacts()
    {
        OnBattlefield(Alice, "Ornithopter");
        OnBattlefield(Alice, "Ornithopter");
        var recruit = (Creature)await CastAndResolve(Alice, "Ardent Recruit", "W");
        recruit.GetPower().Should().Be(1, "two artifacts");

        OnBattlefield(Alice, "Ornithopter");

        recruit.GetPower().Should().Be(3);
        recruit.GetToughness().Should().Be(3);
    }

    [Fact]
    public async Task Aurelia_FirstAttackGivesOneMoreCombat()
    {
        var aurelia = (Creature)OnBattlefield(Alice, "Aurelia, the Warleader");
        Attack(Alice, Bob, aurelia);
        Attack(Alice, Bob, aurelia);
        Attack(Alice, Bob, aurelia);

        await _game.RunTurnAsync(Alice);

        Bob.LifeTotal.Should().Be(14, "two combats: the second attack does not trigger again");
    }

    [Fact]
    public void BlackbloomRogue_ByItsDeckName_GetsPlusThreeWithEightCardsInAnOpponentsGraveyard()
    {
        var rogue = (Creature)_game.Place(Alice, "Blackbloom Rogue // Blackbloom Bog");
        var power = rogue.GetPower();
        for (var i = 0; i < 7; i++) _game.Place(Bob, "Mountain", ZoneType.Graveyard);
        rogue.GetPower().Should().Be(power, "seven cards");

        _game.Services.Zones.MoveCard(_game.Place(Bob, "Mountain", ZoneType.Hand), ZoneType.Hand, ZoneType.Graveyard);

        rogue.GetPower().Should().Be(power + 3);
        rogue.MdfcState.Should().NotBeNull("it can still be played as Blackbloom Bog");
    }

    [Fact]
    public async Task BladeSplicer_ItsGolemStrikesFirst()
    {
        await CastAndResolve(Alice, "Blade Splicer", "2W");

        var golem = Alice.Zones.Battlefield.GetCards().OfType<Creature>()
            .Single(c => c.HasSubtype(CardSubtype.Golem));
        var blocker = Bear(Bob, 3, 3);
        Attack(Alice, Bob, golem);
        _game.Script(Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(blocker, golem)]));

        await _game.RunTurnAsync(Alice, turn: 3);

        blocker.Zone.Should().Be(ZoneType.Graveyard);
        golem.Zone.Should().Be(ZoneType.Battlefield, "CR 702.7b — the blocker died before dealing damage");
    }

    [Fact]
    public async Task BlazingRootwalla_PumpsOnceEachTurn_AndAgainTheNextTurn()
    {
        var rootwalla = (Creature)OnBattlefield(Alice, "Blazing Rootwalla");
        var pump = Activated(rootwalla);
        _game.AddMana(Alice, "RR");

        (await _game.ActivateAsync(Alice, pump)).Should().BeTrue();
        (await _game.ActivateAsync(Alice, pump)).Should().BeFalse(
            "CR 602.5b — once each turn, while the first is still on the stack");
        await _game.ResolveAsync();
        rootwalla.GetPower().Should().Be(3);

        await _game.RunTurnAsync(Bob);
        _game.AddMana(Alice, "R");

        (await _game.ActivateAsync(Alice, pump)).Should().BeTrue("a new turn");
    }

    [Fact]
    public async Task BloodsoakedChampion_CannotBlock()
    {
        var champion = (Creature)OnBattlefield(Alice, "Bloodsoaked Champion");
        var attacker = Bear(Bob);
        _game.SetTurn(Bob);
        Attack(Bob, Alice, attacker);
        _game.Script(Alice).QueueBlockers(new BlockPlan([new BlockerDeclaration(champion, attacker)]));

        await _game.RunTurnAsync(Bob);

        Alice.LifeTotal.Should().Be(18, "CR 509.1b — the block is not allowed");
    }

    [Fact]
    public async Task BloodsoakedChampion_ReturnsOnlyOnATurnYouAttacked()
    {
        var champion = _game.Place(Alice, "Bloodsoaked Champion", ZoneType.Graveyard);
        var raid = Activated(champion);
        _game.AddMana(Alice, "1B");
        (await _game.ActivateAsync(Alice, raid)).Should().BeFalse("no attack yet");

        Attack(Alice, Bob, Bear(Alice));
        await _game.RunTurnAsync(Alice);
        _game.AddMana(Alice, "1B");

        (await _game.ActivateAsync(Alice, raid)).Should().BeTrue("Alice attacked this turn");
        await _game.ResolveAsync();
        champion.Zone.Should().Be(ZoneType.Battlefield);

        _game.Services.Zones.MoveCard(champion, ZoneType.Battlefield, ZoneType.Graveyard);
        await _game.RunTurnAsync(Bob, turn: 3);
        _game.AddMana(Alice, "1B");
        (await _game.ActivateAsync(Alice, raid)).Should().BeFalse("on Bob's turn Alice did not attack");
    }

    [Fact]
    public async Task Bria_OtherCreaturesHaveProwess()
    {
        var bear = Bear(Alice);
        var bria = (Creature)await CastAndResolve(Alice, "Bria, Riptide Rogue", "2UR");
        var briaPower = bria.GetPower();

        await Bolt(Alice, Bob);

        bear.GetPower().Should().Be(3);
        bria.GetPower().Should().Be(briaPower + 1, "her own prowess, once");
    }

    [Fact]
    public async Task BrinebornCutthroat_GrowsOnlyForSpellsCastOnAnOpponentsTurn()
    {
        var cutthroat = (Creature)OnBattlefield(Alice, "Brineborn Cutthroat");

        await Bolt(Alice, Bob);
        cutthroat.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "Alice's own turn");

        _game.SetTurn(Bob);
        await Bolt(Alice, Bob);

        cutthroat.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    [Fact]
    public async Task CarrionFeeder_CannotBlock()
    {
        var feeder = (Creature)OnBattlefield(Alice, "Carrion Feeder");
        var attacker = Bear(Bob);
        Attack(Bob, Alice, attacker);
        _game.Script(Alice).QueueBlockers(new BlockPlan([new BlockerDeclaration(feeder, attacker)]));

        await _game.RunTurnAsync(Bob);

        Alice.LifeTotal.Should().Be(18);
        feeder.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task Bloodghast_CannotBlock_AndHasHasteWhileAnOpponentIsAtTenOrLess()
    {
        var ghast = (Creature)OnBattlefield(Alice, "Bloodghast");
        ghast.HasEffectiveKeyword("Haste").Should().BeFalse("Bob is at 20");

        for (var i = 0; i < 4; i++) await Bolt(Alice, Bob);
        Bob.LifeTotal.Should().Be(8);
        ghast.HasEffectiveKeyword("Haste").Should().BeTrue();

        var attacker = Bear(Bob);
        Attack(Bob, Alice, attacker);
        _game.Script(Alice).QueueBlockers(new BlockPlan([new BlockerDeclaration(ghast, attacker)]));
        await _game.RunTurnAsync(Bob);
        Alice.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task Batterskull_GermIsFourFourWithVigilanceAndLifelink()
    {
        await CastAndResolve(Alice, "Batterskull", "5");

        var germ = Alice.Zones.Battlefield.GetCards().OfType<Creature>()
            .Single(c => c.HasSubtype(CardSubtype.Germ));
        germ.GetPower().Should().Be(4);
        germ.GetToughness().Should().Be(4);
        germ.HasEffectiveKeyword("Vigilance").Should().BeTrue();
        germ.HasEffectiveKeyword("Lifelink").Should().BeTrue();
    }

    [Theory]
    [InlineData(2, ZoneType.Graveyard)]
    [InlineData(3, ZoneType.Battlefield)]
    public async Task ArclightPhoenix_ReturnsAtCombatAfterThreeInstants(int spells, ZoneType expected)
    {
        var phoenix = _game.Place(Alice, "Arclight Phoenix", ZoneType.Graveyard);
        for (var i = 0; i < spells; i++) await Bolt(Alice, Bob);

        await _game.BeginStepAsync(StepStateType.BeginningOfCombat);

        phoenix.Zone.Should().Be(expected);
    }

    [Fact]
    public async Task BendersWaterskin_UntapsInAnOpponentsUntapStep()
    {
        var waterskin = (Permanent)OnBattlefield(Alice, "Bender's Waterskin");
        waterskin.Tap();

        await _game.RunTurnAsync(Bob);

        waterskin.IsTapped.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task CacklingSlasher_EntersWithACounterWhenACreatureDiedThisTurn(bool died, int counters)
    {
        var victim = Bear(Bob);
        if (died) await Bolt(Alice, victim);

        var slasher = (Creature)await CastAndResolve(Alice, "Cackling Slasher", "3B");

        slasher.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(counters);
    }

    [Fact]
    public async Task SteelHellkite_DestroysWhatTheDamagedPlayerControlsAtManaValueX()
    {
        var hellkite = (Creature)OnBattlefield(Alice, "Steel Hellkite");
        var bobTwo = Bear(Bob);
        var aliceTwo = Bear(Alice);
        Attack(Alice, Bob, hellkite);
        await _game.RunTurnAsync(Alice);
        Bob.LifeTotal.Should().Be(15);

        var sweep = hellkite.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<Majik.Core.Costs.ManaCostCost>().Any(m => m.Description == "X"));
        _game.AddMana(Alice, "2");
        _game.Script(Alice).QueueX(2);
        (await _game.ActivateAsync(Alice, sweep)).Should().BeTrue();
        await _game.ResolveAsync();

        bobTwo.Zone.Should().Be(ZoneType.Graveyard);
        aliceTwo.Zone.Should().Be(ZoneType.Battlefield, "Alice was dealt no combat damage");
    }
}
