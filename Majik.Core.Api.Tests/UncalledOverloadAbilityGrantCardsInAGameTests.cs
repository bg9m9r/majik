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
/// #4788 (class of #3654) — Innkeeper's Talent, Joraga Treespeaker and Kaldra
/// Compleat, the cards whose text gives abilities to other permanents (CR 613.1f),
/// each printed line proved in a real game with the card as a deck builds it.
/// </summary>
public sealed class UncalledOverloadAbilityGrantCardsInAGameTests
{
    private static readonly string[] Library = Enumerable.Repeat("Wastes", 8).ToArray();

    private static TestGame NewGame() => new(alice: new(Deck: Library), bob: new(Deck: Library));

    private static Permanent Put(TestGame game, Player player, string name) => (Permanent)game.Place(player, name);

    private static async Task Cast(TestGame game, Player player, string name, string mana, params object[] targets)
    {
        var card = game.Place(player, name, ZoneType.Hand);
        game.AddMana(player, mana);
        (await game.CastAsync(player, card, targets)).Should().BeTrue($"{name} is cast");
        await game.ResolveAsync();
    }

    private static (int, int) Pt(Permanent permanent) => (((Creature)permanent).Power, ((Creature)permanent).Toughness);

    private static CombatPlan Attack(Player defender, params Permanent[] attackers) =>
        new(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList());

    private static int Counters(Permanent permanent, CounterType kind) => permanent.Counters.Count(kind);

    private static ActivatedAbility[] Abilities(Permanent permanent) =>
        permanent.Abilities.OfType<ActivatedAbility>().ToArray();

    /// <summary>The mana abilities a permanent has that add exactly <paramref name="mana"/>.</summary>
    private static ManaAbility[] Adding(TestGame game, Permanent permanent, string mana)
    {
        // The layer pass puts a grant's abilities on its bearers (CR 613.1f); in a
        // game one runs before anyone has priority (state-based actions look at
        // every permanent), here it is asked for.
        game.Services.Effects.Compute(permanent);
        return AddingNow(game, permanent, mana);
    }

    private static ManaAbility[] AddingNow(TestGame game, Permanent permanent, string mana) =>
        EffectiveManaAbilities.For(permanent, game.Services.Effects, permanent.Controller)
            .OfType<ManaAbility>().Where(a => a.ManaGenerated == ManaCost.Parse(mana)).ToArray();

    private static async Task<bool> TapForMana(TestGame game, Permanent permanent, string mana)
    {
        var ability = Adding(game, permanent, mana).FirstOrDefault();
        if (ability is null) return false;
        // The dispatcher swallows a refusal (it is not an offered action), so what
        // happened is read from the pool.
        var player = permanent.Controller!;
        var before = player.ManaPool.Total;
        await game.ActAsync(player, new PriorityAction.ActivateManaAbility(permanent, ability));
        return player.ManaPool.Total > before;
    }

    // ================================================================ Joraga Treespeaker

    private static async Task LevelUp(TestGame game, Permanent joraga, int times)
    {
        for (var i = 0; i < times; i++)
        {
            game.AddMana(game.Alice, "1G");
            (await game.ActivateAsync(game.Alice, Abilities(joraga).Single())).Should().BeTrue($"level up {i + 1}");
            await game.ResolveAsync();
        }
    }

    [Fact]
    [Validates("Joraga Treespeaker", 1)]
    public async Task Joraga_LevelUp_PutsALevelCounter_ForOneGreenAndOne_OnlyAsASorcery()
    {
        using var game = NewGame();
        var joraga = Put(game, game.Alice, "Joraga Treespeaker");

        game.AddMana(game.Alice, "G");
        (await game.ActivateAsync(game.Alice, Abilities(joraga).Single())).Should().BeFalse("{1}{G} is one mana short");
        game.Alice.EmptyManaPool();

        game.AddMana(game.Alice, "1G");
        (await game.ActivateAsync(game.Alice, Abilities(joraga).Single())).Should().BeTrue();
        game.Services.Stack.GetAll().Should().ContainSingle("level up uses the stack (CR 602.2a)");
        await game.ResolveAsync();
        Counters(joraga, CounterType.Level).Should().Be(1);

        game.SetTurn(game.Bob);
        game.AddMana(game.Alice, "1G");
        (await game.ActivateAsync(game.Alice, Abilities(joraga).Single())).Should().BeFalse("only as a sorcery (CR 702.87b): not on the opponent's turn");
        Counters(joraga, CounterType.Level).Should().Be(1);
    }

    [Fact]
    [Validates("Joraga Treespeaker", 2)]
    [Validates("Joraga Treespeaker", 3)]
    [Validates("Joraga Treespeaker", 5)]
    [Validates("Joraga Treespeaker", 6)]
    public async Task Joraga_PowerAndToughness_FollowTheLevelBands()
    {
        using var game = NewGame();
        var joraga = Put(game, game.Alice, "Joraga Treespeaker");
        Pt(joraga).Should().Be((1, 1), "level 0 is the printed 1/1");

        await LevelUp(game, joraga, 1);
        Pt(joraga).Should().Be((1, 2), "LEVEL 1-4");
        await LevelUp(game, joraga, 3);
        Counters(joraga, CounterType.Level).Should().Be(4);
        Pt(joraga).Should().Be((1, 2), "level 4 is still LEVEL 1-4");
        await LevelUp(game, joraga, 1);
        Pt(joraga).Should().Be((1, 4), "LEVEL 5+");
        await LevelUp(game, joraga, 1);
        Pt(joraga).Should().Be((1, 4), "the bands do not add up (CR 711.2)");
    }

    [Fact]
    [Validates("Joraga Treespeaker", 4)]
    public async Task Joraga_LevelOneToFour_TapsForTwoGreen_AndNotBeforeTheFirstLevel()
    {
        using var game = NewGame();
        var joraga = Put(game, game.Alice, "Joraga Treespeaker");
        (await TapForMana(game, joraga, "GG")).Should().BeFalse("level 0 has no mana ability");
        joraga.IsTapped.Should().BeFalse();

        await LevelUp(game, joraga, 1);
        (await TapForMana(game, joraga, "GG")).Should().BeTrue("LEVEL 1-4: {T}: Add {G}{G}");
        game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("GG")));
        joraga.IsTapped.Should().BeTrue("{T} is the cost");
        game.Services.Stack.GetAll().Should().BeEmpty("a mana ability does not use the stack (CR 605.3b)");
        (await TapForMana(game, joraga, "GG")).Should().BeFalse("it is tapped");
    }

    [Fact]
    [Validates("Joraga Treespeaker", 4)]
    public async Task Joraga_ASummoningSickJoraga_CannotTapForMana()
    {
        using var game = NewGame();
        var joraga = (Permanent)game.Enter(game.Alice, "Joraga Treespeaker");
        await LevelUp(game, joraga, 1);

        (await TapForMana(game, joraga, "GG")).Should().BeFalse("it came under its controller's control this turn (CR 302.6)");
        joraga.IsTapped.Should().BeFalse();
    }

    [Fact]
    [Validates("Joraga Treespeaker", 7)]
    public async Task Joraga_LevelFiveOrMore_ElvesYouControl_HaveTheManaAbility_AndOnlyThem()
    {
        using var game = NewGame();
        var joraga = Put(game, game.Alice, "Joraga Treespeaker");
        var elf = Put(game, game.Alice, "Llanowar Elves");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        var theirElf = Put(game, game.Bob, "Llanowar Elves");

        await LevelUp(game, joraga, 4);
        Adding(game, elf, "GG").Should().BeEmpty("level 4 is below LEVEL 5+");

        await LevelUp(game, joraga, 1);
        Adding(game, elf, "GG").Should().ContainSingle("an Elf you control has it at level 5").Which.Source.Should().BeSameAs(elf);
        Adding(game, joraga, "GG").Should().ContainSingle("Joraga is an Elf too, and has one, not two");
        Adding(game, bears, "GG").Should().BeEmpty("a Bear is no Elf");
        Adding(game, theirElf, "GG").Should().BeEmpty("only Elves you control");

        var enters = (Permanent)game.Enter(game.Alice, "Elvish Mystic");
        Adding(game, enters, "GG").Should().ContainSingle("the set is not fixed: an Elf that enters has it (CR 611.3a)");

        (await TapForMana(game, elf, "GG")).Should().BeTrue("the Elf taps for it");
        game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("GG")));
        elf.IsTapped.Should().BeTrue();
        (await TapForMana(game, enters, "GG")).Should().BeFalse("an Elf that entered this turn cannot {T} (CR 302.6)");

        game.Services.Zones.MoveCard(joraga, ZoneType.Battlefield, ZoneType.Graveyard);
        Adding(game, elf, "GG").Should().BeEmpty("the ability is gone as Joraga is (CR 611.3a)");
        Adding(game, enters, "GG").Should().BeEmpty();
    }

    [Fact]
    [Validates("Joraga Treespeaker", 7)]
    public async Task Joraga_TheGrantedAbility_IsTheElfs_AndFollowsItsController()
    {
        using var game = NewGame();
        var joraga = Put(game, game.Alice, "Joraga Treespeaker");
        var elf = Put(game, game.Alice, "Llanowar Elves");
        await LevelUp(game, joraga, 5);

        game.SetTurn(game.Bob);
        await Cast(game, game.Bob, "Sower of Temptation", "2UU", elf);
        elf.Controller.Should().BeSameAs(game.Bob);

        Adding(game, elf, "GG").Should().BeEmpty("it is no longer an Elf Alice controls");
        (await TapForMana(game, elf, "GG")).Should().BeFalse();
    }

    // ================================================================ Kaldra Compleat

    private static Permanent Germ(TestGame game) =>
        game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.Name == "Germ");

    [Fact]
    [Validates("Kaldra Compleat", 1)]
    public async Task Kaldra_LivingWeapon_MakesAGermAndAttachesToIt()
    {
        using var game = NewGame();
        var kaldra = (Permanent)game.Enter(game.Alice, "Kaldra Compleat");
        await game.ResolveAsync();

        var germ = Germ(game);
        kaldra.AttachedTo.Should().BeSameAs(germ);
        CurrentTypes.HasSubtype(germ, CardSubtype.Phyrexian).Should().BeTrue();
        LiveRead.Colors(germ).Should().Equal(ManaColor.Black);
        Pt(germ).Should().Be((5, 5), "a 0/0 with Kaldra's +5/+5");
        germ.Zone.Should().Be(ZoneType.Battlefield, "it lives on the +5/+5 (CR 704.5f)");
    }

    [Fact]
    [Validates("Kaldra Compleat", 1)]
    public async Task Kaldra_LivingWeapon_TheGermIsMadeEvenIfTheEquipmentIsGone_AndNothingIsAttached()
    {
        using var game = NewGame();
        var kaldra = (Permanent)game.Enter(game.Alice, "Kaldra Compleat");
        game.Services.Zones.MoveCard(kaldra, ZoneType.Battlefield, ZoneType.Exile);
        await game.ResolveAsync();

        var germ = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().SingleOrDefault(p => p.Name == "Germ");
        germ.Should().BeNull("a 0/0 with nothing attached dies (CR 704.5f); it was made (CR 702.92a) and attached to nothing");
        game.Alice.Zones.Graveyard.GetCards().Should().BeEmpty("a token is not a card in the graveyard");
    }

    [Fact]
    [Validates("Kaldra Compleat", 2)]
    public async Task Kaldra_IsIndestructible()
    {
        using var game = NewGame();
        var kaldra = Put(game, game.Alice, "Kaldra Compleat");
        var bears = Put(game, game.Alice, "Grizzly Bears");

        await Cast(game, game.Alice, "Day of Judgment", "2WW");

        kaldra.Zone.Should().Be(ZoneType.Battlefield, "Indestructible is printed on it (CR 702.12)");
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Kaldra Compleat", 3)]
    public async Task Kaldra_EquippedCreature_GetsFiveFive_AndFourKeywords_ThatLeaveWithIt()
    {
        using var game = NewGame();
        var kaldra = Put(game, game.Alice, "Kaldra Compleat");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        var elf = Put(game, game.Alice, "Llanowar Elves");
        Pt(bears).Should().Be((2, 2));

        game.AddMana(game.Alice, "7");
        (await game.ActivateAsync(game.Alice, kaldra.Abilities.OfType<EquipActivatedAbility>().Single(), bears)).Should().BeTrue();
        await game.ResolveAsync();

        Pt(bears).Should().Be((7, 7));
        foreach (var keyword in new[] { "First strike", "Trample", "Indestructible", "Haste" })
            bears.HasEffectiveKeyword(keyword).Should().BeTrue($"the equipped creature has {keyword}");
        Pt(elf).Should().Be((1, 1), "only the equipped creature");
        elf.HasEffectiveKeyword("Haste").Should().BeFalse();
        kaldra.HasEffectiveKeyword("Trample").Should().BeFalse("the Equipment itself has none of them");

        game.AddMana(game.Alice, "7");
        (await game.ActivateAsync(game.Alice, kaldra.Abilities.OfType<EquipActivatedAbility>().Single(), elf)).Should().BeTrue();
        await game.ResolveAsync();

        Pt(bears).Should().Be((2, 2), "unequipped");
        bears.HasEffectiveKeyword("Trample").Should().BeFalse();
        Pt(elf).Should().Be((6, 6));
        elf.HasEffectiveKeyword("First strike").Should().BeTrue();
    }

    [Fact]
    [Validates("Kaldra Compleat", 3)]
    public async Task Kaldra_EquippedCreature_ExilesACreatureItDamages_AndNotAPlayer()
    {
        using var game = NewGame();
        var kaldra = Put(game, game.Alice, "Kaldra Compleat");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        kaldra.AttachTo(bears);
        // Indestructible, so it is still there when the trigger resolves: a creature
        // that dies of the damage is a new object by then (CR 704.5g, 400.7).
        var avacyn = Put(game, game.Bob, "Avacyn, Angel of Hope");

        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, bears));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(avacyn, bears)]));
        game.Script(game.Alice).QueueCombatDamage(7);
        await game.RunTurnAsync(game.Alice);

        avacyn.Zone.Should().Be(ZoneType.Exile, "damaged by the equipped creature: exiled, not destroyed");
        game.Bob.LifeTotal.Should().Be(20, "a player it damages is not exiled");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Kaldra Compleat", 3)]
    public async Task Kaldra_TwoBlockersDamagedAtOnce_AreEachExiled_ByTheirOwnFiring()
    {
        using var game = NewGame();
        var kaldra = Put(game, game.Alice, "Kaldra Compleat");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        kaldra.AttachTo(bears);
        // Indestructible, so each is still there as its firing resolves.
        var first = Put(game, game.Bob, "Darksteel Myr");
        var second = Put(game, game.Bob, "Darksteel Myr");

        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, bears));
        game.Script(game.Bob).QueueBlockers(new BlockPlan(
            [new BlockerDeclaration(first, bears), new BlockerDeclaration(second, bears)]));
        await game.RunTurnAsync(game.Alice);

        // CR 603.2, 603.3 — one event per creature dealt damage, one firing each,
        // each naming the creature it was dealt to.
        first.Zone.Should().Be(ZoneType.Exile, "the first blocker was dealt combat damage");
        second.Zone.Should().Be(ZoneType.Exile, "the second blocker was dealt combat damage");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Kaldra Compleat", 3)]
    public async Task Kaldra_ABlockerThatDiesOfTheDamage_StaysInTheGraveyard()
    {
        using var game = NewGame();
        var kaldra = Put(game, game.Alice, "Kaldra Compleat");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        kaldra.AttachTo(bears);
        var blocker = Put(game, game.Bob, "Grizzly Bears");

        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, bears));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(blocker, bears)]));
        await game.RunTurnAsync(game.Alice);

        // CR 704.5g, 400.7, 608.2b — it dies before the trigger resolves; the card
        // in the graveyard is a new object, which "exile that creature" does not follow.
        blocker.Zone.Should().Be(ZoneType.Graveyard, "destroyed by the damage, then not chased into the graveyard");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Kaldra Compleat", 3)]
    public async Task Kaldra_EquippedCreature_ThatDealsDamageToAPlayer_ExilesNothing()
    {
        using var game = NewGame();
        var kaldra = Put(game, game.Alice, "Kaldra Compleat");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        kaldra.AttachTo(bears);
        var theirs = Put(game, game.Bob, "Avacyn, Angel of Hope");

        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, bears));
        await game.RunTurnAsync(game.Alice);

        game.Bob.LifeTotal.Should().Be(13, "7 damage to the player");
        theirs.Zone.Should().Be(ZoneType.Battlefield, "an unblocking creature is not damaged");
    }

    [Fact]
    [Validates("Kaldra Compleat", 3)]
    public async Task Kaldra_TheExileTrigger_IsOnlyTheEquippedCreatures()
    {
        using var game = NewGame();
        var kaldra = Put(game, game.Alice, "Kaldra Compleat");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        var ogre = Put(game, game.Alice, "Hill Giant");
        kaldra.AttachTo(bears);
        var wall = Put(game, game.Bob, "Wall of Wood");

        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, ogre));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(wall, ogre)]));
        await game.RunTurnAsync(game.Alice);

        wall.Zone.Should().Be(ZoneType.Graveyard, "an unequipped creature's damage only destroys: no exile");
        ogre.Zone.Should().Be(ZoneType.Battlefield);
    }

    // ================================================================ Innkeeper's Talent

    private static async Task LevelTo(TestGame game, Permanent talent, int level)
    {
        for (var l = talent.ClassState!.CurrentLevel + 1; l <= level; l++)
        {
            game.AddMana(game.Alice, l == 2 ? "G" : "3G");
            (await game.ActivateAsync(game.Alice, Abilities(talent)[l - 2])).Should().BeTrue($"level up to {l}");
            await game.ResolveAsync();
        }
    }

    [Fact]
    [Validates("Innkeeper's Talent", 1)]
    public async Task Innkeepers_LevelOne_AtBeginningOfCombatOnYourTurn_ACounterOnTargetCreatureYouControl()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        var theirs = Put(game, game.Bob, "Grizzly Bears");

        game.Script(game.Alice).QueueTargets([bears]);
        await game.RunTurnAsync(game.Alice);
        Counters(bears, CounterType.PlusOnePlusOne).Should().Be(1, "on your turn");

        await game.RunTurnAsync(game.Bob, turn: 3);
        Counters(bears, CounterType.PlusOnePlusOne).Should().Be(1, "not on the opponent's turn");
        Counters(theirs, CounterType.PlusOnePlusOne).Should().Be(0);
        talent.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Innkeeper's Talent", 1)]
    public async Task Innkeepers_LevelOne_WithNoCreatureOfYours_HasNoTarget_AndPutsNothingAnywhere()
    {
        using var game = NewGame();
        Put(game, game.Alice, "Innkeeper's Talent");
        var land = Put(game, game.Alice, "Forest");
        var theirs = Put(game, game.Bob, "Grizzly Bears");

        // Nothing is queued: a prompt for a target would fail the game.
        await game.RunTurnAsync(game.Alice);

        Counters(theirs, CounterType.PlusOnePlusOne).Should().Be(0, "an opponent's creature is no target of \"target creature you control\"");
        Counters(land, CounterType.PlusOnePlusOne).Should().Be(0, "a land is no creature");
    }

    [Fact]
    [Validates("Innkeeper's Talent", 2)]
    [Validates("Innkeeper's Talent", 4)]
    public async Task Innkeepers_LevelUp_IsASorcery_OneLevelAtATime_AndPaid()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");

        game.AddMana(game.Alice, "3G");
        (await game.ActivateAsync(game.Alice, Abilities(talent)[1])).Should().BeFalse("level 3 needs the Class to be level 2 (CR 716.4)");
        talent.ClassState!.CurrentLevel.Should().Be(1);
        game.Alice.ManaPool.IsEmpty.Should().BeFalse("nothing was paid");
        game.Alice.EmptyManaPool();

        game.SetTurn(game.Bob);
        game.AddMana(game.Alice, "G");
        (await game.ActivateAsync(game.Alice, Abilities(talent)[0])).Should().BeFalse("only as a sorcery (CR 716.3)");
        game.SetTurn(game.Alice);
        game.Alice.EmptyManaPool();

        await LevelTo(game, talent, 2);
        talent.ClassState.CurrentLevel.Should().Be(2);
        game.AddMana(game.Alice, "G");
        (await game.ActivateAsync(game.Alice, Abilities(talent)[1])).Should().BeFalse("{3}{G} is three mana short");
        game.Alice.EmptyManaPool();

        await LevelTo(game, talent, 3);
        talent.ClassState.CurrentLevel.Should().Be(3);
        game.AddMana(game.Alice, "G");
        (await game.ActivateAsync(game.Alice, Abilities(talent)[0])).Should().BeFalse("a level is gained once");
    }

    [Fact]
    [Validates("Innkeeper's Talent", 3)]
    public async Task Innkeepers_LevelTwo_PermanentsYouControlWithCounters_HaveWard_OnlyThem()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        var withCounter = Put(game, game.Alice, "Grizzly Bears");
        var without = Put(game, game.Alice, "Savannah Lions");
        var land = Put(game, game.Alice, "Forest");
        var theirs = Put(game, game.Bob, "Grizzly Bears");
        foreach (var p in new[] { withCounter, land, theirs })
            p.Counters.Add(CounterType.PlusOnePlusOne, 1); // setting up a board

        withCounter.HasEffectiveKeyword("Ward").Should().BeFalse("level 1 has no ward");

        await LevelTo(game, talent, 2);

        withCounter.HasEffectiveKeyword("Ward").Should().BeTrue("a permanent you control with counters on it");
        land.HasEffectiveKeyword("Ward").Should().BeTrue("any permanent, not only creatures");
        talent.HasEffectiveKeyword("Ward").Should().BeFalse("it has no counters on it");
        without.HasEffectiveKeyword("Ward").Should().BeFalse("no counters on it");
        theirs.HasEffectiveKeyword("Ward").Should().BeFalse("an opponent's permanent");

        CountersServiceAdd(without);
        without.HasEffectiveKeyword("Ward").Should().BeTrue("it has a counter now: live, not fixed when the Class levelled");
        Majik.Core.Services.CountersService.Remove(withCounter, CounterType.PlusOnePlusOne, 1);
        await game.ResolveAsync(); // state-based actions look at every permanent again
        withCounter.HasEffectiveKeyword("Ward").Should().BeFalse("and none when its last counter is gone");
    }

    private static void CountersServiceAdd(Permanent permanent) =>
        Majik.Core.Services.CountersService.Add(permanent, CounterType.PlusOnePlusOne, 1);

    [Fact]
    [Validates("Innkeeper's Talent", 3)]
    public async Task Innkeepers_LevelTwo_TheWardCountersAnOpponentsSpell_UnlessTheyPay()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        await LevelTo(game, talent, 2);
        CountersServiceAdd(bears);
        game.SetTurn(game.Bob);

        // No mana for the ward: the spell is countered.
        var bolt = game.Place(game.Bob, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Bob, "R");
        (await game.CastAsync(game.Bob, bolt, bears)).Should().BeTrue();
        await game.ResolveAsync();
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        ((Creature)bears).Damage.Should().Be(0, "ward {1} was not paid: countered (CR 702.21a)");

        // With {1} to spare it is paid and the spell resolves.
        var second = game.Place(game.Bob, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Bob, "R1");
        game.Script(game.Bob).QueueYesNo(true); // pay the ward cost
        (await game.CastAsync(game.Bob, second, bears)).Should().BeTrue();
        await game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Graveyard, "Bolt resolved after the {1} was paid");
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
    }

    [Fact]
    [Validates("Innkeeper's Talent", 3)]
    public async Task Innkeepers_LevelTwo_TheWardDoesNotTriggerOnYourOwnSpells()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        await LevelTo(game, talent, 2);
        CountersServiceAdd(bears);

        await Cast(game, game.Alice, "Giant Growth", "G", bears);

        Pt(bears).Should().Be((6, 6), "an opponent's spell is warded against, not yours");
    }

    [Fact]
    [Validates("Innkeeper's Talent", 5)]
    public async Task Innkeepers_LevelThree_TwiceAsManyCountersOfEachKind_YouPutOnAPermanent()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        var hero = Put(game, game.Alice, "Heartfire Hero");
        var pupil = Put(game, game.Alice, "Savannah Lions");

        await Cast(game, game.Alice, "Giant Growth", "G", hero);
        Counters(hero, CounterType.PlusOnePlusOne).Should().Be(1, "level 1: no doubling");

        await LevelTo(game, talent, 3);
        game.Script(game.Alice).QueueTargets([hero]);
        await game.RunTurnAsync(game.Alice);
        // The trigger targets Heartfire Hero as it goes on the stack, so its valiant
        // ("becomes the target of a spell or ability you control for the first
        // time each turn", CR 603.2e, 601.2c) triggers on this new turn and puts
        // a counter too. Both counters are put by Alice, so each is doubled (CR 614.1a):
        // 1 + 2 (valiant) + 2 (the begin-combat counter) (#5300).
        Counters(hero, CounterType.PlusOnePlusOne).Should().Be(5,
            "valiant puts two and the begin-combat counter puts two: 1 + 2 + 2");

        var entering = (Permanent)game.Enter(game.Alice, "Star Pupil");
        Counters(entering, CounterType.PlusOnePlusOne).Should().Be(2, "it enters with twice as many (CR 122.6)");
        Counters(pupil, CounterType.PlusOnePlusOne).Should().Be(0, "already there");

        // Any kind, one placement each.
        Majik.Core.Services.CountersService.Add(entering, CounterType.Charge, 3);
        Counters(entering, CounterType.Charge).Should().Be(6, "a kind other than +1/+1");
    }

    [Fact]
    [Validates("Innkeeper's Talent", 5)]
    public async Task Innkeepers_LevelThree_WhatAnOpponentPutsIsNotDoubled_EvenOnYourPermanent()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        var theirHero = Put(game, game.Bob, "Heartfire Hero");
        await LevelTo(game, talent, 3);

        // Bob's spell makes Bob's valiant trigger put the counter: Bob puts it.
        await Cast(game, game.Bob, "Giant Growth", "G", theirHero);
        Counters(theirHero, CounterType.PlusOnePlusOne).Should().Be(1, "you would not put it, Bob does");

        var theirs = (Permanent)game.Enter(game.Bob, "Star Pupil");
        Counters(theirs, CounterType.PlusOnePlusOne).Should().Be(1, "it enters under Bob's control: Bob puts its counter");
    }

    [Fact]
    [Validates("Innkeeper's Talent", 5)]
    public async Task Innkeepers_LevelThree_PlayerCounters_YouGiveAreDoubled_AnOpponentsAreNot()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        await LevelTo(game, talent, 3);

        // "You get {E}": you put the counters on yourself.
        game.Enter(game.Alice, "Aether Hub");
        await game.ResolveAsync();
        game.Alice.EnergyCounters.Should().Be(2, "one energy counter, doubled");

        game.Enter(game.Bob, "Aether Hub");
        await game.ResolveAsync();
        game.Bob.EnergyCounters.Should().Be(1, "Bob's own effect: not yours");
    }

    [Fact]
    [Validates("Innkeeper's Talent", 5)]
    public async Task Innkeepers_LevelThree_PoisonFromYourInfectCreature_IsDoubled_AnOpponentsInfectIsNot()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        await LevelTo(game, talent, 3);
        var mine = Put(game, game.Alice, "Glistener Elf");
        var other = Put(game, game.Alice, "Grizzly Bears"); // the begin-combat counter goes here, not on the attacker

        game.Script(game.Alice).QueueTargets([other]);
        game.Script(game.Alice).QueueAttackers(Attack(game.Bob, mine));
        await game.RunTurnAsync(game.Alice);
        game.Bob.PoisonCounters.Should().Be(2, "you give one poison counter by infect damage (CR 120.3b): twice that many");

        var theirs = Put(game, game.Bob, "Glistener Elf");
        game.Script(game.Bob).QueueAttackers(Attack(game.Alice, theirs));
        await game.RunTurnAsync(game.Bob, turn: 3);
        game.Alice.PoisonCounters.Should().Be(1, "Bob's infect creature: Bob gives them");
    }

    [Fact]
    [Validates("Innkeeper's Talent", 5)]
    public async Task Innkeepers_LevelThree_IsGoneWhenTheClassLeaves_AndComesBackAtLevelOne()
    {
        using var game = NewGame();
        var talent = Put(game, game.Alice, "Innkeeper's Talent");
        var bears = Put(game, game.Alice, "Grizzly Bears");
        await LevelTo(game, talent, 3);
        Majik.Core.Services.CountersService.Add(bears, CounterType.PlusOnePlusOne, 1).Should().Be(2);

        game.Services.Zones.MoveCard(talent, ZoneType.Battlefield, ZoneType.Hand);
        Majik.Core.Services.CountersService.Add(bears, CounterType.PlusOnePlusOne, 1).Should().Be(1, "the doubler leaves with it (CR 611.3a)");
        bears.HasEffectiveKeyword("Ward").Should().BeFalse();

        game.Services.Zones.MoveCard(talent, ZoneType.Hand, ZoneType.Battlefield);
        talent.ClassState!.CurrentLevel.Should().Be(1, "a Class enters at level 1 (CR 716.2a)");
        Majik.Core.Services.CountersService.Add(bears, CounterType.PlusOnePlusOne, 1).Should().Be(1, "no doubling at level 1");
    }
}
