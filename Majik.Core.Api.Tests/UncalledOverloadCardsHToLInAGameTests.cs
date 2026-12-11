using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4788 (class of #3654) — the H to L cards a game built with less than their
/// text, each line proved in a real game with the card as a deck builds it.
/// </summary>
public sealed class UncalledOverloadCardsHToLInAGameTests
{
    private static readonly string[] Library = Enumerable.Repeat("Wastes", 8).ToArray();

    private static TestGame NewGame() => new(alice: new(Deck: Library), bob: new(Deck: Library));

    private static Permanent Put(TestGame game, Player player, string name) => (Permanent)game.Place(player, name);

    private static Card InHand(TestGame game, Player player, string name) => game.Place(player, name, ZoneType.Hand);

    private static async Task Cast(TestGame game, Player player, string name, string mana, params object[] targets)
    {
        var card = InHand(game, player, name);
        game.AddMana(player, mana);
        (await game.CastAsync(player, card, targets)).Should().BeTrue($"{name} is cast");
        await game.ResolveAsync();
    }

    private static void Die(TestGame game, Permanent permanent) =>
        game.Services.Zones.MoveCard(permanent, ZoneType.Battlefield, ZoneType.Graveyard);

    private static CombatPlan Attack(Player defender, params Permanent[] attackers) =>
        new(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList());

    private static (int, int) Pt(Permanent permanent) => (((Creature)permanent).Power, ((Creature)permanent).Toughness);

    private static int Count(Player player, string name) =>
        player.Zones.Battlefield.GetCards().Count(c => c.Name == name);

    private static ActivatedAbility Ability(Permanent permanent) =>
        permanent.Abilities.OfType<ActivatedAbility>().Single();

    // ---------------------------------------------------------------- devotion (CR 700.5)

    [Fact]
    public async Task GrayMerchant_CountsHybridAndPhyrexianSymbols()
    {
        using var game = NewGame();
        Put(game, game.Alice, "Murderous Redcap"); // {2}{B/R}{B/R}
        Put(game, game.Alice, "Vault Skirge");     // {1}{B/P}

        game.Enter(game.Alice, "Gray Merchant of Asphodel"); // {3}{B}{B}
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(15, "two hybrid, one Phyrexian and its own two");
    }

    // ---------------------------------------------------------------- Harbinger of the Seas

    [Fact]
    [Validates("Harbinger of the Seas", 1)]
    public void Harbinger_NonbasicLandsAreIslands_OnlyWhileItIsThere()
    {
        using var game = NewGame();
        var vents = Put(game, game.Bob, "Stomping Ground");
        var mountain = Put(game, game.Bob, "Mountain");

        var harbinger = (Permanent)game.Enter(game.Alice, "Harbinger of the Seas");

        CurrentTypes.HasSubtype(vents, CardSubtype.Island).Should().BeTrue();
        CurrentTypes.HasSubtype(vents, CardSubtype.Forest).Should().BeFalse();
        EffectiveManaAbilities.For(vents, game.Services.Effects, game.Bob)
            .Should().ContainSingle().Which.ManaGenerated.Blue.Should().Be(1, "an Island taps for blue (CR 305.6)");
        CurrentTypes.HasSubtype(mountain, CardSubtype.Island).Should().BeFalse("a basic land is not nonbasic");

        Die(game, harbinger);

        CurrentTypes.HasSubtype(vents, CardSubtype.Island).Should().BeFalse();
        CurrentTypes.HasSubtype(vents, CardSubtype.Forest).Should().BeTrue();
    }

    // ---------------------------------------------------------------- Heartfire Hero

    [Fact]
    [Validates("Heartfire Hero", 1)]
    public async Task HeartfireHero_Valiant_TheFirstTimeEachTurn_AndOnlyYourOwn()
    {
        using var game = NewGame();
        var hero = Put(game, game.Alice, "Heartfire Hero");

        await Cast(game, game.Bob, "Giant Growth", "G", hero);
        hero.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "the opponent's spell is not yours");

        await Cast(game, game.Alice, "Giant Growth", "G", hero);
        hero.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        await Cast(game, game.Alice, "Giant Growth", "G", hero);
        hero.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "only the first time each turn");

        await game.RunTurnAsync(game.Alice);
        game.SetTurn(game.Alice, turn: 3);
        await Cast(game, game.Alice, "Giant Growth", "G", hero);
        hero.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2, "a new turn");
    }

    [Fact]
    [Validates("Heartfire Hero", 2)]
    public async Task HeartfireHero_Dies_DealsItsPowerToEachOpponent()
    {
        using var game = NewGame();
        var hero = Put(game, game.Alice, "Heartfire Hero");
        await Cast(game, game.Alice, "Giant Growth", "G", hero);

        Die(game, hero);
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(15, "1/1 with a counter and Giant Growth is 5/5");
        game.Alice.LifeTotal.Should().Be(20);
    }

    // ---------------------------------------------------------------- Heliod, Sun-Crowned

    private static Permanent[] Lions(TestGame game, int count) =>
        Enumerable.Range(0, count).Select(_ => Put(game, game.Alice, "Savannah Lions")).ToArray();

    [Fact]
    [Validates("Heliod, Sun-Crowned", 2)]
    public void Heliod_IsNotACreature_NorAGod_BelowDevotionFive()
    {
        using var game = NewGame();
        var heliod = Put(game, game.Alice, "Heliod, Sun-Crowned");
        Lions(game, 3);
        Put(game, game.Bob, "Savannah Lions"); // an opponent's symbols do not count

        CurrentTypes.HasType(heliod, CardType.Creature).Should().BeFalse("devotion 4");
        CurrentTypes.HasSubtype(heliod, CardSubtype.God).Should().BeFalse("CR 205.3d");
        CurrentTypes.HasType(heliod, CardType.Enchantment).Should().BeTrue();

        game.Enter(game.Alice, "Savannah Lions");

        CurrentTypes.HasType(heliod, CardType.Creature).Should().BeTrue("devotion 5");
        CurrentTypes.HasSubtype(heliod, CardSubtype.God).Should().BeTrue();
    }

    [Fact]
    [Validates("Heliod, Sun-Crowned", 1)]
    public async Task Heliod_IsIndestructible()
    {
        using var game = NewGame();
        var heliod = Put(game, game.Alice, "Heliod, Sun-Crowned");
        Lions(game, 4);

        await Cast(game, game.Alice, "Day of Judgment", "2WW");

        heliod.Zone.Should().Be(ZoneType.Battlefield);
        Count(game.Alice, "Savannah Lions").Should().Be(0);
    }

    [Fact]
    [Validates("Heliod, Sun-Crowned", 3)]
    public async Task Heliod_WheneverYouGainLife_ACounterOnYourCreatureOrEnchantment()
    {
        using var game = NewGame();
        var heliod = Put(game, game.Alice, "Heliod, Sun-Crowned");
        Put(game, game.Bob, "Soul Warden");

        game.Enter(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();
        heliod.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "the opponent gained the life");

        Put(game, game.Alice, "Soul Warden");
        game.Script(game.Alice).QueueTargets([heliod]);
        game.Enter(game.Alice, "Grizzly Bears");
        await game.ResolveAsync();

        heliod.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "an enchantment you control");
    }

    [Fact]
    [Validates("Heliod, Sun-Crowned", 4)]
    [ExpectsRefusedAnswer(typeof(ChooseTargets))]
    public async Task Heliod_AnotherTargetCreature_GainsLifelink()
    {
        using var game = NewGame();
        var heliod = Put(game, game.Alice, "Heliod, Sun-Crowned");
        var lion = Lions(game, 4)[0];

        game.AddMana(game.Alice, "1W");
        (await game.ActivateAsync(game.Alice, Ability(heliod), heliod)).Should().BeFalse("another creature");
        game.Alice.EmptyManaPool();

        game.AddMana(game.Alice, "1W");
        (await game.ActivateAsync(game.Alice, Ability(heliod), lion)).Should().BeTrue();
        await game.ResolveAsync();

        lion.HasEffectiveKeyword("Lifelink").Should().BeTrue();
    }

    // ---------------------------------------------------------------- Hired Claw

    [Fact]
    [Validates("Hired Claw", 1)]
    public async Task HiredClaw_AttackingWithALizard_DealsOneToTheOpponent_NotWithoutOne()
    {
        using var game = NewGame();
        var claw = Put(game, game.Alice, "Hired Claw");
        var bears = Put(game, game.Alice, "Grizzly Bears");

        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, bears));
        await game.RunTurnAsync(game.Alice);
        game.Bob.LifeTotal.Should().Be(18, "no Lizard attacked");

        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, claw));
        game.Script(game.Alice).QueueTargets([game.Bob]);
        await game.RunTurnAsync(game.Alice, turn: 4);

        game.Bob.LifeTotal.Should().Be(16, "1 from the trigger and 1 combat damage");
    }

    [Fact]
    [Validates("Hired Claw", 2)]
    public async Task HiredClaw_Counter_OnlyIfAnOpponentLostLife_AndOnceEachTurn()
    {
        using var game = NewGame();
        var claw = Put(game, game.Alice, "Hired Claw");

        game.AddMana(game.Alice, "1R");
        (await game.ActivateAsync(game.Alice, Ability(claw))).Should().BeFalse("no opponent lost life");
        game.Alice.EmptyManaPool();

        await Cast(game, game.Alice, "Lightning Bolt", "R", game.Bob);
        game.AddMana(game.Alice, "1R");
        (await game.ActivateAsync(game.Alice, Ability(claw))).Should().BeTrue();
        await game.ResolveAsync();
        claw.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);

        game.AddMana(game.Alice, "1R");
        (await game.ActivateAsync(game.Alice, Ability(claw))).Should().BeFalse("once each turn");
    }

    // ---------------------------------------------------------------- Hostile Investigator

    [Fact]
    [Validates("Hostile Investigator", 1)]
    public async Task HostileInvestigator_Enters_TheTargetOpponentChoosesWhatToDiscard()
    {
        using var game = NewGame();
        var kept = InHand(game, game.Bob, "Grizzly Bears");
        var chosen = InHand(game, game.Bob, "Giant Growth");
        game.Script(game.Alice).QueueTargets([game.Bob]);
        game.Script(game.Bob).QueueFromHand(chosen);

        game.Enter(game.Alice, "Hostile Investigator");
        await game.ResolveAsync();

        chosen.Zone.Should().Be(ZoneType.Graveyard);
        kept.Zone.Should().Be(ZoneType.Hand);
        Count(game.Alice, "Clue").Should().Be(1, "its own discard is a discard");
    }

    [Fact]
    [Validates("Hostile Investigator", 2)]
    public async Task HostileInvestigator_Investigates_OnADiscard_OnlyOnceEachTurn()
    {
        using var game = NewGame();
        Put(game, game.Alice, "Hostile Investigator");
        foreach (var _ in Enumerable.Range(0, 6)) InHand(game, game.Bob, "Grizzly Bears");

        async Task MindRot()
        {
            game.Script(game.Bob).QueueFromHand(hand => hand[0]);
            game.Script(game.Bob).QueueFromHand(hand => hand[0]);
            await Cast(game, game.Alice, "Mind Rot", "2B", game.Bob);
        }

        await MindRot();
        Count(game.Alice, "Clue").Should().Be(1, "two cards, one investigate");
        await MindRot();
        Count(game.Alice, "Clue").Should().Be(1, "once each turn");

        await game.RunTurnAsync(game.Alice);
        game.SetTurn(game.Alice, turn: 3);
        await MindRot();
        Count(game.Alice, "Clue").Should().Be(2, "a new turn");
    }

    // ---------------------------------------------------------------- Imperious Perfect

    [Fact]
    [Validates("Imperious Perfect", 1)]
    public void ImperiousPerfect_OtherElvesYouControl_GetOneOne_WhileItIsThere()
    {
        using var game = NewGame();
        var mine = Put(game, game.Alice, "Llanowar Elves");
        var theirs = Put(game, game.Bob, "Llanowar Elves");
        var bears = Put(game, game.Alice, "Grizzly Bears");

        var perfect = (Permanent)game.Enter(game.Alice, "Imperious Perfect");

        Pt(mine).Should().Be((2, 2));
        Pt(perfect).Should().Be((2, 2), "other Elves");
        Pt(theirs).Should().Be((1, 1));
        Pt(bears).Should().Be((2, 2));
        Die(game, perfect);
        Pt(mine).Should().Be((1, 1));
    }

    [Fact]
    [Validates("Imperious Perfect", 2)]
    public async Task ImperiousPerfect_TapsToMakeAnElfWarrior()
    {
        using var game = NewGame();
        var perfect = Put(game, game.Alice, "Imperious Perfect");
        game.AddMana(game.Alice, "G");

        (await game.ActivateAsync(game.Alice, Ability(perfect))).Should().BeTrue();
        await game.ResolveAsync();

        perfect.IsTapped.Should().BeTrue();
        var token = (Creature)game.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == "Elf Warrior");
        Pt(token).Should().Be((2, 2), "a 1/1 Elf under its own lord");
    }

    // ---------------------------------------------------------------- Inventor's Apprentice, Kird Ape, Loam Lion

    [Theory]
    [InlineData("Inventor's Apprentice", "Ornithopter", 1, 2, 2, 3)]
    [InlineData("Kird Ape", "Forest", 1, 1, 2, 3)]
    [InlineData("Loam Lion", "Forest", 1, 1, 2, 3)]
    [Validates("Inventor's Apprentice", 1)]
    [Validates("Kird Ape", 1)]
    [Validates("Loam Lion", 1)]
    public void ThePump_HoldsOnlyWhileYouControlTheThing(string card, string needed, int p, int t, int bigP, int bigT)
    {
        using var game = NewGame();
        var creature = Put(game, game.Alice, card);
        Put(game, game.Bob, needed);
        Pt(creature).Should().Be((p, t), "the opponent's does not count");

        var mine = (Permanent)game.Enter(game.Alice, needed);
        Pt(creature).Should().Be((bigP, bigT));

        Die(game, mine);
        Pt(creature).Should().Be((p, t));
    }

    // ---------------------------------------------------------------- Kavu Predator

    [Fact]
    [Validates("Kavu Predator", 1)]
    public async Task KavuPredator_Tramples()
    {
        using var game = NewGame();
        var kavu = Put(game, game.Alice, "Kavu Predator");
        var elf = Put(game, game.Bob, "Llanowar Elves");
        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, kavu));
        game.Script(game.Alice).QueueCombatDamage(1, 1);
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(elf, kavu)]));

        await game.RunTurnAsync(game.Alice);

        game.Bob.LifeTotal.Should().Be(19);
        elf.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Kavu Predator", 2)]
    public async Task KavuPredator_GrowsByTheLifeAnOpponentGains_NotYours()
    {
        using var game = NewGame();
        var kavu = Put(game, game.Alice, "Kavu Predator");

        await Cast(game, game.Alice, "Chaplain's Blessing", "W");
        kavu.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        await Cast(game, game.Bob, "Heroes' Reunion", "GW", game.Bob);

        game.Bob.LifeTotal.Should().Be(27);
        kavu.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(7);
    }

    // ---------------------------------------------------------------- Klothys, God of Destiny

    private static void Emissaries(TestGame game, int count)
    {
        for (var i = 0; i < count; i++) Put(game, game.Alice, "Burning-Tree Emissary");
    }

    [Fact]
    [Validates("Klothys, God of Destiny", 2)]
    public void Klothys_IsNotACreature_NorAGod_BelowDevotionSeven()
    {
        using var game = NewGame();
        var klothys = Put(game, game.Alice, "Klothys, God of Destiny");
        Emissaries(game, 2);

        CurrentTypes.HasType(klothys, CardType.Creature).Should().BeFalse("devotion 6");
        CurrentTypes.HasSubtype(klothys, CardSubtype.God).Should().BeFalse("CR 205.3d");

        game.Enter(game.Alice, "Burning-Tree Emissary");

        CurrentTypes.HasType(klothys, CardType.Creature).Should().BeTrue("devotion 8");
        CurrentTypes.HasSubtype(klothys, CardSubtype.God).Should().BeTrue();
    }

    [Fact]
    [Validates("Klothys, God of Destiny", 1)]
    public async Task Klothys_IsIndestructible()
    {
        using var game = NewGame();
        var klothys = Put(game, game.Alice, "Klothys, God of Destiny");
        Emissaries(game, 3);

        await Cast(game, game.Alice, "Day of Judgment", "2WW");

        klothys.Zone.Should().Be(ZoneType.Battlefield);
        Count(game.Alice, "Burning-Tree Emissary").Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [Validates("Klothys, God of Destiny", 3)]
    public async Task Klothys_ExilesALand_ForTheManaYouChoose(int mode)
    {
        using var game = NewGame();
        Put(game, game.Alice, "Klothys, God of Destiny");
        var land = game.Place(game.Bob, "Forest", ZoneType.Graveyard);
        game.SetTurn(game.Alice, StepStateType.Draw);
        game.Script(game.Alice).QueueTargets([land]);
        game.Script(game.Alice).QueueMode(mode);

        await game.BeginStepAsync(StepStateType.PreCombatMain);

        land.Zone.Should().Be(ZoneType.Exile);
        (game.Alice.ManaPool.Red, game.Alice.ManaPool.Green).Should().Be(mode == 0 ? (1, 0) : (0, 1));
        game.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    [Validates("Klothys, God of Destiny", 3)]
    public async Task Klothys_ExilesANonland_GainsTwoAndDealsTwo()
    {
        using var game = NewGame();
        Put(game, game.Alice, "Klothys, God of Destiny");
        var card = game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);
        game.SetTurn(game.Alice, StepStateType.Draw);
        game.Script(game.Alice).QueueTargets([card]);

        await game.BeginStepAsync(StepStateType.PreCombatMain);

        card.Zone.Should().Be(ZoneType.Exile);
        (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((22, 18));
    }

    // ---------------------------------------------------------------- Knight of the Reliquary

    [Fact]
    [Validates("Knight of the Reliquary", 1)]
    public void Knight_GetsOneForEachLandCardInYourGraveyard()
    {
        using var game = NewGame();
        var knight = Put(game, game.Alice, "Knight of the Reliquary");
        game.Place(game.Bob, "Forest", ZoneType.Graveyard);
        game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);
        Pt(knight).Should().Be((2, 2));

        Mill(game, "Forest");
        Mill(game, "Wastes");

        Pt(knight).Should().Be((4, 4));
    }

    [Fact]
    [Validates("Knight of the Reliquary", 2)]
    public async Task Knight_SacrificesAForestOrPlains_ToPutALandOntoTheBattlefield()
    {
        using var game = new TestGame(alice: new(Deck: ["Grizzly Bears", "Stomping Ground"]));
        var knight = Put(game, game.Alice, "Knight of the Reliquary");
        Put(game, game.Alice, "Island");
        (await game.ActivateAsync(game.Alice, Ability(knight))).Should().BeFalse("an Island is neither");

        var forest = Put(game, game.Alice, "Forest");
        game.Script(game.Alice).QueueLibraryPick(cards => cards.Single());
        game.Script(game.Alice).QueueYesNo(false); // the Stomping Ground's 2 life
        (await game.ActivateAsync(game.Alice, Ability(knight))).Should().BeTrue();
        await game.ResolveAsync();

        knight.IsTapped.Should().BeTrue();
        forest.Zone.Should().Be(ZoneType.Graveyard);
        Count(game.Alice, "Stomping Ground").Should().Be(1);
        Pt(knight).Should().Be((3, 3));
    }

    private static void Mill(TestGame game, string name) =>
        game.Services.Zones.MoveCard(InHand(game, game.Alice, name), ZoneType.Hand, ZoneType.Graveyard);

    // ---------------------------------------------------------------- "you" after the source is gone

    [Theory]
    [InlineData("Lunar Convocation", "1B")]
    [InlineData("Imperious Perfect", "G")]
    public async Task AnAbilityOfAStolenPermanentThatThenLeaves_IsStillItsActivators(string name, string mana)
    {
        using var game = NewGame();
        var permanent = Put(game, game.Alice, name);
        permanent.ChangeController(game.Bob);
        await game.RunTurnAsync(game.Bob, turn: 2); // so it may be tapped (CR 302.6)
        var hand = game.Bob.Zones.Hand.GetCards().Count();
        game.AddMana(game.Bob, mana);
        (await game.ActivateAsync(game.Bob, Ability(permanent))).Should().BeTrue();
        Die(game, permanent);

        await game.ResolveAsync();

        (game.Bob.Zones.Hand.GetCards().Count() - hand + Count(game.Bob, "Elf Warrior")).Should().Be(1);
        (game.Alice.Zones.Hand.GetCards().Count() + Count(game.Alice, "Elf Warrior")).Should().Be(0);
    }

    // ---------------------------------------------------------------- Kor Spiritdancer

    [Fact]
    [Validates("Kor Spiritdancer", 1)]
    [Validates("Kor Spiritdancer", 2)]
    public async Task KorSpiritdancer_DrawsIfYouWish_AndGrowsForEachAura()
    {
        using var game = NewGame();
        var dancer = Put(game, game.Alice, "Kor Spiritdancer");
        Pt(dancer).Should().Be((0, 2));

        game.Script(game.Alice).QueueYesNo(true);
        await Cast(game, game.Alice, "Ethereal Armor", "W", dancer);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle("the card drawn");
        Pt(dancer).Should().Be((3, 5), "0/2 with +2/+2 for the Aura and its +1/+1");

        game.Script(game.Alice).QueueYesNo(false);
        await Cast(game, game.Alice, "Ethereal Armor", "W", dancer);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle("declined");
        Pt(dancer).Should().Be((8, 10));

        await Cast(game, game.Alice, "Giant Growth", "G", dancer);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle("not an Aura spell");

        game.SetTurn(game.Bob, turn: 2);
        await Cast(game, game.Bob, "Ethereal Armor", "W", dancer);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle("the opponent cast it");
    }

    // ---------------------------------------------------------------- Ledger Shredder

    [Fact]
    [Validates("Ledger Shredder", 1)]
    [ExpectsRefusedAnswer(typeof(DeclareBlockers))]
    public async Task LedgerShredder_Flies()
    {
        using var game = NewGame();
        var shredder = Put(game, game.Alice, "Ledger Shredder");
        var bears = Put(game, game.Bob, "Grizzly Bears");
        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, shredder));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(bears, shredder)]));

        await game.RunTurnAsync(game.Alice);

        game.Bob.LifeTotal.Should().Be(19, "a creature without flying or reach cannot block it");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Validates("Ledger Shredder", 2)]
    public async Task LedgerShredder_ConnivesOnAnyPlayersSecondSpell(bool opponent)
    {
        using var game = NewGame();
        var caster = opponent ? game.Bob : game.Alice;
        await Cast(game, caster, "Lightning Bolt", "R", game.Bob);
        var shredder = (Permanent)game.Enter(game.Alice, "Ledger Shredder");
        var nonland = InHand(game, game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueFromHand(nonland);

        await Cast(game, caster, "Lightning Bolt", "R", game.Bob);

        nonland.Zone.Should().Be(ZoneType.Graveyard);
        shredder.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle("it drew a card");

        await Cast(game, caster, "Lightning Bolt", "R", game.Bob);
        shredder.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "the third spell is not the second");
    }

    // ---------------------------------------------------------------- the Leylines

    [Theory]
    [InlineData("Leyline of Sanctity")]
    [InlineData("Leyline of the Guildpact")]
    [Validates("Leyline of Sanctity", 1)]
    [Validates("Leyline of the Guildpact", 1)]
    public async Task ALeyline_InTheOpeningHand_MayBeginOnTheBattlefield(string leyline)
    {
        using var game = new TestGame(
            alice: new(Deck: Enumerable.Repeat(leyline, 10).ToArray()), bob: new(Deck: Library));
        game.Script(game.Alice).QueueYesNo(true);
        for (var i = 0; i < 6; i++) game.Script(game.Alice).QueueYesNo(false);

        await game.PlayFromStartAsync(game.Alice);

        Count(game.Alice, leyline).Should().Be(1, "one was begun with, the others were declined");
    }

    [Fact]
    [Validates("Leyline of Sanctity", 2)]
    [ExpectsRefusedAnswer(typeof(ChooseTargets))]
    public async Task LeylineOfSanctity_YouHaveHexproof()
    {
        using var game = NewGame();
        var leyline = (Permanent)game.Enter(game.Alice, "Leyline of Sanctity");
        var bolt = InHand(game, game.Bob, "Lightning Bolt");
        game.AddMana(game.Bob, "R");
        (await game.CastAsync(game.Bob, bolt, game.Alice)).Should().BeFalse("an opponent cannot target you");

        await Cast(game, game.Alice, "Lightning Bolt", "R", game.Alice);
        game.Alice.LifeTotal.Should().Be(17, "you can target yourself");

        Die(game, leyline);
        (await game.CastAsync(game.Bob, bolt, game.Alice)).Should().BeTrue();
    }

    [Fact]
    [Validates("Leyline of the Guildpact", 2)]
    public void Guildpact_YourNonlandPermanentsAreAllColors()
    {
        using var game = NewGame();
        var mine = Put(game, game.Alice, "Grizzly Bears");
        var theirs = Put(game, game.Bob, "Grizzly Bears");
        var land = Put(game, game.Alice, "Wastes");

        var leyline = (Permanent)game.Enter(game.Alice, "Leyline of the Guildpact");

        mine.GetEffectiveColors().Should().HaveCount(5);
        theirs.GetEffectiveColors().Should().BeEquivalentTo([ManaColor.Green]);
        land.GetEffectiveColors().Should().BeEmpty("a land is not a nonland permanent");
        Die(game, leyline);
        mine.GetEffectiveColors().Should().BeEquivalentTo([ManaColor.Green]);
    }

    [Fact]
    [Validates("Leyline of the Guildpact", 3)]
    public async Task Guildpact_YourLandsAreEveryBasicLandType()
    {
        using var game = NewGame();
        var land = Put(game, game.Alice, "Wastes");
        var theirs = Put(game, game.Bob, "Wastes");
        Put(game, game.Alice, "Leyline of the Guildpact");

        CardSubtype[] basics = [CardSubtype.Plains, CardSubtype.Island, CardSubtype.Swamp, CardSubtype.Mountain, CardSubtype.Forest];
        basics.Should().OnlyContain(type => CurrentTypes.HasSubtype(land, type));
        basics.Should().NotContain(type => CurrentTypes.HasSubtype(theirs, type));

        var red = EffectiveManaAbilities.For(land, game.Services.Effects, game.Alice)
            .Single(a => a.ManaGenerated.Red == 1);
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(land, red))).Should().BeTrue();
        game.Alice.ManaPool.Red.Should().Be(1, "a Mountain taps for red (CR 305.6)");
    }

    // ---------------------------------------------------------------- Lunar Convocation

    [Theory]
    [InlineData("Wastes")]
    [InlineData("Wooded Foothills")]
    public async Task Guildpact_ALandPaysForASpellWithAnAbilityItsNewTypesGive(string name)
    {
        using var game = NewGame();
        Put(game, game.Alice, "Leyline of the Guildpact");
        var land = Put(game, game.Alice, name);
        var elf = InHand(game, game.Alice, "Llanowar Elves");

        (await game.CastAsync(game.Alice, elf)).Should().BeTrue("it taps for {G} as a Forest (CR 305.6)");

        land.IsTapped.Should().BeTrue();
    }

    [Fact]
    [Validates("Lunar Convocation", 1)]
    [Validates("Lunar Convocation", 2)]
    public async Task LunarConvocation_DrainsIfYouGained_AndMakesABatIfYouAlsoLost()
    {
        using var game = NewGame();
        Put(game, game.Alice, "Lunar Convocation");
        await game.BeginStepAsync(StepStateType.End);
        game.Bob.LifeTotal.Should().Be(20, "no life gained");

        game.SetTurn(game.Alice, turn: 3);
        await Cast(game, game.Alice, "Chaplain's Blessing", "W");
        await game.BeginStepAsync(StepStateType.End);
        game.Bob.LifeTotal.Should().Be(19);
        Count(game.Alice, "Bat").Should().Be(0, "no life lost");

        game.SetTurn(game.Alice, turn: 5);
        await Cast(game, game.Alice, "Lightning Bolt", "R", game.Alice);
        await game.BeginStepAsync(StepStateType.End);

        game.Bob.LifeTotal.Should().Be(18);
        Count(game.Alice, "Bat").Should().Be(1);
        ((Permanent)game.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == "Bat"))
            .HasEffectiveKeyword("Flying").Should().BeTrue();
    }

    [Fact]
    [Validates("Lunar Convocation", 3)]
    public async Task LunarConvocation_PaysTwoLifeToDraw()
    {
        using var game = NewGame();
        var convocation = Put(game, game.Alice, "Lunar Convocation");
        game.AddMana(game.Alice, "1B");

        (await game.ActivateAsync(game.Alice, Ability(convocation))).Should().BeTrue();
        await game.ResolveAsync();

        game.Alice.LifeTotal.Should().Be(18);
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle();
    }
}
