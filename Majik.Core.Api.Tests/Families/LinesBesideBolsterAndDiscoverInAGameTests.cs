using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4928 — the lines printed beside a bolster or discover line a family
/// proves, and the bolster and discover lines that are not the family's
/// whole-line shapes (another trigger, a second sentence, a cost with a
/// sacrifice), on cards that are fully proved once these are.
/// </summary>
public sealed class LinesBesideBolsterAndDiscoverInAGameTests
{
    private static readonly string[] Library = Enumerable.Repeat("Wastes", 20).ToArray();

    private static TestGame Game(params string[] top) =>
        new(new TestSeat(Deck: [.. top, .. Library]), new TestSeat(Deck: Library));

    private static CardEntity Row(string name) => EmbeddedCardRepository.Shared.GetByName(name)!;

    private static string Mana(string? cost) => (cost ?? "").Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    private static int Counters(ICard permanent) => ((Permanent)permanent).Counters.Count(CounterType.PlusOnePlusOne);

    private static void Attack(TestGame game, params Permanent[] attackers) =>
        game.Script(game.Alice).QueueAttackers(new CombatPlan(attackers.Select(a => new AttackerDeclaration(a, game.Bob)).ToList()));

    private static void Block(TestGame game, Permanent attacker, params Permanent[] blockers) =>
        game.Script(game.Bob).QueueBlockers(new BlockPlan(blockers.Select(b => new BlockerDeclaration(b, attacker)).ToList()));

    private static async Task<Card> Cast(TestGame game, string name, params object[] targets)
    {
        var card = game.Place(game.Alice, name, ZoneType.Hand);
        game.AddMana(game.Alice, Mana(Row(name).ManaCost));
        (await game.CastAsync(game.Alice, card, targets)).Should().BeTrue($"{name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
        return card;
    }

    private static List<(string Action, Player Player, int Amount, ICard? Object)> Of(IEnumerable<KeywordActionEvent> seen, string family) =>
        seen.Where(e => e.Action == family).Select(e => (e.Action, e.Player, e.Amount, e.Objects.SingleOrDefault())).ToList();

    // ── Keywords beside a family line ───────────────────────────────────

    /// <summary>CR 702.9b — a creature with flying can't be blocked except by
    /// creatures with flying or reach.</summary>
    [Theory]
    [ExpectsContainedFault]
    [Validates("Abzan Skycaptain", 1)]
    [Validates("Aven Tactician", 1)]
    [Validates("Dromoka, the Eternal", 1)]
    [InlineData("Abzan Skycaptain")]
    [InlineData("Aven Tactician")]
    [InlineData("Dromoka, the Eternal")]
    public async Task AFlyer_IsBlockedByAFlyer_AndNotByACreatureWithout(string name)
    {
        foreach (var blockerName in new[] { "Grizzly Bears", "Wind Drake" })
        {
            using var game = Game();
            var card = (Creature)game.Place(game.Alice, name);
            var blocker = (Creature)game.Place(game.Bob, blockerName);
            Attack(game, card);
            Block(game, card, blocker);

            await game.RunTurnAsync(game.Alice, turn: 2);

            var flies = blockerName == "Wind Drake";
            game.Bob.LifeTotal.Should().Be(flies ? 20 : 20 - card.Power,
                flies ? $"a creature with flying blocks {name}" : $"{name} has flying: a creature without flying or reach can't block it");
        }
    }

    /// <summary>CR 702.17b — a creature with reach can block a creature with flying.</summary>
    [Theory]
    [ExpectsContainedFault]
    [Validates("Sandsteppe Mastodon", 1)]
    [InlineData("Sandsteppe Mastodon")]
    public async Task ACreatureWithReach_BlocksAFlyer_WhichACreatureWithoutCannot(string name)
    {
        foreach (var blockerName in new[] { "Hill Giant", name })
        {
            using var game = Game();
            var drake = (Creature)game.Place(game.Alice, "Wind Drake");
            var blocker = (Creature)game.Place(game.Bob, blockerName);
            Attack(game, drake);
            Block(game, drake, blocker);

            await game.RunTurnAsync(game.Alice, turn: 2);

            var reach = blockerName == name;
            game.Bob.LifeTotal.Should().Be(reach ? 20 : 18, reach ? $"{name} has reach and blocks the flyer" : "a creature without flying or reach can't block it");
            drake.Zone.Should().Be(reach ? ZoneType.Graveyard : ZoneType.Battlefield);
        }
    }

    /// <summary>CR 702.7b — a creature with first strike deals its combat
    /// damage before a creature without. (Its own attack trigger makes the
    /// 1/1 a 2/2 first.)</summary>
    [Fact]
    [Validates("Dromoka Captain", 1)]
    public async Task DromokaCaptain_FirstStrike_KillsItsBlockerBeforeItDealsDamage()
    {
        using var game = Game();
        var captain = (Creature)game.Place(game.Alice, "Dromoka Captain");
        var blocker = (Creature)game.Place(game.Bob, "Grizzly Bears");
        Attack(game, captain);
        Block(game, captain, blocker);

        await game.RunTurnAsync(game.Alice, turn: 2);

        (captain.Power, captain.Toughness).Should().Be((2, 2));
        blocker.Zone.Should().Be(ZoneType.Graveyard);
        captain.Zone.Should().Be(ZoneType.Battlefield, "the 2/2 blocker died in the first-strike damage step and dealt none");
    }

    /// <summary>CR 702.19b — a creature with trample assigns the damage beyond
    /// lethal to the player it attacks.</summary>
    [Theory]
    [Validates("Trumpeting Carnosaur", 1)]
    [InlineData("Trumpeting Carnosaur")]
    public async Task ACreatureWithTrample_AssignsTheRestToThePlayer(string name)
    {
        using var game = Game();
        var card = (Creature)game.Place(game.Alice, name);
        var blocker = (Creature)game.Place(game.Bob, "Grizzly Bears");
        Attack(game, card);
        Block(game, card, blocker);

        await game.RunTurnAsync(game.Alice, turn: 2);

        blocker.Zone.Should().Be(ZoneType.Graveyard);
        game.Bob.LifeTotal.Should().Be(20 - (card.Power - 2), "lethal damage to the 2/2, the rest to the player");
    }

    // ── Bolster on another trigger ──────────────────────────────────────

    /// <summary>CR 508.1m, 701.39a — "Whenever this creature attacks, bolster 1."</summary>
    [Fact]
    [Validates("Dromoka Captain", 2)]
    public async Task DromokaCaptain_BolstersWhenItAttacks_AndNotWhenAnotherCreatureDoes()
    {
        foreach (var captainAttacks in new[] { true, false })
        {
            using var game = Game();
            var captain = (Creature)game.Place(game.Alice, "Dromoka Captain");
            var giant = (Creature)game.Place(game.Alice, "Hill Giant");
            var seen = game.Record<KeywordActionEvent>();
            Attack(game, captainAttacks ? captain : giant);

            await game.RunTurnAsync(game.Alice, turn: 2);

            Of(seen, F.Bolster).Should().Equal(captainAttacks ? [(F.Bolster, game.Alice, 1, (ICard?)captain)] : []);
            Counters(captain).Should().Be(captainAttacks ? 1 : 0, "the 1/1 has the least toughness");
            Counters(giant).Should().Be(0);
        }
    }

    /// <summary>CR 603.6a, 701.39a — "Whenever another nontoken creature you
    /// control enters, bolster 1."</summary>
    [Fact]
    [Validates("Anafenza, Kin-Tree Spirit", 1)]
    public async Task Anafenza_BolstersWhenAnotherNontokenCreatureOfHersEnters_AndOnlyThen()
    {
        using var game = Game();
        var seen = game.Record<KeywordActionEvent>();

        // Not for itself.
        var anafenza = await game.EnterAsync(game.Alice, "Anafenza, Kin-Tree Spirit");
        await game.ResolveAsync();
        // Not for a token, not for a noncreature, not for another player's creature.
        await Cast(game, "Raise the Alarm");
        await game.ResolveAsync();
        await game.EnterAsync(game.Alice, "Glorious Anthem");
        await game.EnterAsync(game.Bob, "Grizzly Bears");
        await game.ResolveAsync();
        seen.Should().BeEmpty();
        game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsToken).Should().Be(2);

        // Another nontoken creature of hers: bolster 1, as it resolves. The
        // two Soldier tokens (2/2 under the Anthem) and Anafenza (3/3) are
        // there; the 1/1 that entered (2/2) ties the tokens, and she chooses it.
        var cadet = await game.EnterAsync(game.Alice, "Eager Cadet");
        game.Script(game.Alice).QueueFromBattlefield(tied => tied.Single(c => c.Name == "Eager Cadet"));
        await game.ResolveAsync();

        Of(seen, F.Bolster).Should().Equal((F.Bolster, game.Alice, 1, cadet));
        Counters(cadet).Should().Be(1);
        Counters(anafenza).Should().Be(0);
    }

    /// <summary>CR 508.1m, 701.39a — "Whenever a Dragon you control attacks,
    /// bolster 2.": once for each attacking Dragon of hers.</summary>
    [Fact]
    [Validates("Dromoka, the Eternal", 2)]
    public async Task Dromoka_BolstersForEachDragonOfHersThatAttacks_AndNotForAnotherCreature()
    {
        foreach (var dragonsAttack in new[] { true, false })
        {
            using var game = Game();
            var dromoka = (Creature)game.Place(game.Alice, "Dromoka, the Eternal");
            var whelp = (Creature)game.Place(game.Alice, "Furnace Whelp");
            var cadet = (Creature)game.Place(game.Alice, "Eager Cadet");
            var seen = game.Record<KeywordActionEvent>();
            if (dragonsAttack) Attack(game, dromoka, whelp, cadet); else Attack(game, cadet);

            await game.RunTurnAsync(game.Alice, turn: 2);

            // The 1/1 gets two counters (3/3); the 2/2 Dragon then has the least toughness.
            Of(seen, F.Bolster).Should().Equal(dragonsAttack
                ? [(F.Bolster, game.Alice, 2, (ICard?)cadet), (F.Bolster, game.Alice, 2, whelp)]
                : []);
            Counters(dromoka).Should().Be(0);
        }
    }

    // ── A spell's second sentence ───────────────────────────────────────

    /// <summary>CR 701.21a, 701.39a — "Target player sacrifices an enchantment
    /// of their choice. Bolster 1."</summary>
    [Fact]
    [Validates("Abzan Advantage", 1)]
    public async Task AbzanAdvantage_TheTargetPlayerSacrificesAnEnchantment_ThenSheBolsters()
    {
        using var game = Game();
        var anthem = game.Place(game.Bob, "Glorious Anthem");
        var bears = game.Place(game.Bob, "Grizzly Bears");
        var hers = game.Place(game.Alice, "Glorious Anthem");
        var cadet = game.Place(game.Alice, "Eager Cadet");
        var seen = game.Record<KeywordActionEvent>();

        await Cast(game, "Abzan Advantage", game.Bob);
        await game.ResolveAsync();

        anthem.Zone.Should().Be(ZoneType.Graveyard, "the target player sacrifices an enchantment");
        bears.Zone.Should().Be(ZoneType.Battlefield);
        hers.Zone.Should().Be(ZoneType.Battlefield, "the target player, not she");
        Of(seen, F.Bolster).Should().Equal((F.Bolster, game.Alice, 1, cadet));
        Counters(cadet).Should().Be(1);
    }

    /// <summary>CR 701.8a, 506.4, 701.39a — "Destroy target attacking or
    /// blocking creature. Bolster 1."</summary>
    [Fact]
    [Validates("Enduring Victory", 1)]
    public async Task EnduringVictory_DestroysABlockingCreature_ThenSheBolsters_AndCannotTargetACreatureOutOfCombat()
    {
        using var game = Game();
        var giant = (Creature)game.Place(game.Alice, "Hill Giant");
        var cadet = game.Place(game.Alice, "Eager Cadet");
        var blocker = (Creature)game.Place(game.Bob, "Grizzly Bears");
        var idle = (Creature)game.Place(game.Bob, "Grizzly Bears");
        var seen = game.Record<KeywordActionEvent>();

        // Outside combat no creature is attacking or blocking: no legal target.
        var victory = game.Place(game.Alice, "Enduring Victory", ZoneType.Hand);
        game.AddMana(game.Alice, "4W");
        (await game.CastAsync(game.Alice, victory, idle)).Should().BeFalse("a creature that is neither attacking nor blocking");
        victory.Zone.Should().Be(ZoneType.Hand);

        Attack(game, giant);
        Block(game, giant, blocker);
        game.Script(game.Alice).QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            game.AddMana(game.Alice, "4W");
            game.Script(game.Alice).QueueTargets([blocker]);
            return new PriorityAction.CastSpell(victory, [blocker]);
        });
        await game.RunTurnAsync(game.Alice, turn: 2);

        victory.Zone.Should().Be(ZoneType.Graveyard,
            "it was cast in the declare blockers step ({0})", string.Join(" | ", game.Script(game.Alice).ActionsReversed));
        blocker.Zone.Should().Be(ZoneType.Graveyard);
        idle.Zone.Should().Be(ZoneType.Battlefield);
        Of(seen, F.Bolster).Should().Equal((F.Bolster, game.Alice, 1, cadet));
        Counters(cadet).Should().Be(1);
    }

    /// <summary>CR 119.3, 701.39a — "You gain 4 life. Bolster 2."</summary>
    [Fact]
    [Validates("Honor's Reward", 1)]
    public async Task HonorsReward_SheGainsFourLife_ThenBolstersTwo()
    {
        using var game = Game();
        var cadet = game.Place(game.Alice, "Eager Cadet");
        var seen = game.Record<KeywordActionEvent>();

        await Cast(game, "Honor's Reward");
        await game.ResolveAsync();

        game.Alice.LifeTotal.Should().Be(24);
        game.Bob.LifeTotal.Should().Be(20);
        Of(seen, F.Bolster).Should().Equal((F.Bolster, game.Alice, 2, cadet));
        Counters(cadet).Should().Be(2);
    }

    /// <summary>CR 701.23, 701.39a — "Search your library for a basic land
    /// card, put it onto the battlefield tapped, then shuffle. Bolster 1."</summary>
    [Fact]
    [Validates("Map the Wastes", 1)]
    public async Task MapTheWastes_PutsABasicLandOntoTheBattlefieldTapped_ThenSheBolsters()
    {
        // A nonland card on top of a library of basic lands.
        using var game = Game("Hill Giant");
        var cadet = game.Place(game.Alice, "Eager Cadet");
        var seen = game.Record<KeywordActionEvent>();

        await Cast(game, "Map the Wastes");
        await game.ResolveAsync();

        var land = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => !ReferenceEquals(p, cadet));
        land.Name.Should().Be("Wastes", "a basic land card");
        land.IsTapped.Should().BeTrue("it is put onto the battlefield tapped");
        game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length).And.Contain(c => c.Name == "Hill Giant", "a basic land card only");
        Of(seen, F.Bolster).Should().Equal((F.Bolster, game.Alice, 1, cadet));
        Counters(cadet).Should().Be(1);
    }

    /// <summary>CR 701.8a, 701.39a — "Destroy target creature with flying. Bolster 2."</summary>
    [Fact]
    [Validates("Pinion Feast", 1)]
    public async Task PinionFeast_DestroysACreatureWithFlying_ThenSheBolstersTwo_AndCannotTargetOneWithout()
    {
        using var game = Game();
        var cadet = game.Place(game.Alice, "Eager Cadet");
        var drake = game.Place(game.Bob, "Wind Drake");
        var bears = game.Place(game.Bob, "Grizzly Bears");
        var seen = game.Record<KeywordActionEvent>();

        var first = game.Place(game.Alice, "Pinion Feast", ZoneType.Hand);
        game.AddMana(game.Alice, "4G");
        (await game.CastAsync(game.Alice, first, bears)).Should().BeFalse("a creature without flying is no legal target");
        (await game.CastAsync(game.Alice, first, drake)).Should().BeTrue();
        await game.ResolveAsync();

        drake.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(ZoneType.Battlefield);
        Of(seen, F.Bolster).Should().Equal((F.Bolster, game.Alice, 2, cadet));
        Counters(cadet).Should().Be(2);
    }

    // ── Discover on another trigger or cost ─────────────────────────────

    /// <summary>CR 603.4, 701.57a — "When this creature enters, if you cast it,
    /// discover 3."</summary>
    [Fact]
    [Validates("Geological Appraiser", 1)]
    public async Task GeologicalAppraiser_DiscoversWhenItWasCast_AndNotWhenItWasPutOntoTheBattlefield()
    {
        // Mana value 4 and 3 under a land.
        using var game = Game("Wastes", "Hill Giant", "Centaur Courser");
        var seen = game.Record<KeywordActionEvent>();

        // Put onto the battlefield without being cast: no trigger.
        await game.EnterAsync(game.Alice, "Geological Appraiser");
        await game.ResolveAsync();
        seen.Should().BeEmpty();
        game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length + 3);

        // Cast: discover 3. She puts the card into her hand.
        game.Script(game.Alice).QueueYesNo(false);
        await Cast(game, "Geological Appraiser");
        await game.ResolveAsync();

        var courser = game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Subject;
        courser.Name.Should().Be("Centaur Courser", "the card of mana value 4 is passed over");
        Of(seen, F.Discover).Should().Equal((F.Discover, game.Alice, 3, courser));
        game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length + 2);
    }

    /// <summary>Whether the player is offered the ability at this priority.</summary>
    private static bool Offered(TestGame game, Permanent permanent, ActivatedAbility ability) =>
        PriorityLegalActions.Build(game.Context(game.Alice)).ActivatableAbilities
            .Any(a => a.PermanentInstanceId == permanent.InstanceId && a.AbilityId == ability.Id);

    public static TheoryData<string, string> HiddenLands() => new()
    {
        { "Hidden Cataract", "U" }, { "Hidden Courtyard", "W" }, { "Hidden Necropolis", "B" },
        { "Hidden Nursery", "G" }, { "Hidden Volcano", "R" },
    };

    /// <summary>CR 614.1c — "This land enters tapped."</summary>
    [Theory]
    [Validates("Hidden Cataract", 1)]
    [Validates("Hidden Courtyard", 1)]
    [Validates("Hidden Necropolis", 1)]
    [Validates("Hidden Nursery", 1)]
    [Validates("Hidden Volcano", 1)]
    [MemberData(nameof(HiddenLands))]
    public async Task AHiddenLand_EntersTapped(string name, string color)
    {
        using var game = Game();
        var land = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);

        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue();

        land.Zone.Should().Be(ZoneType.Battlefield, $"{name} is played as the turn's land");
        land.IsTapped.Should().BeTrue($"{name} enters tapped ({color})");
    }

    /// <summary>CR 605.1a, 106.1 — "{T}: Add {U}." (each land's own colour).</summary>
    [Theory]
    [Validates("Hidden Cataract", 2)]
    [Validates("Hidden Courtyard", 2)]
    [Validates("Hidden Necropolis", 2)]
    [Validates("Hidden Nursery", 2)]
    [Validates("Hidden Volcano", 2)]
    [MemberData(nameof(HiddenLands))]
    public async Task AHiddenLand_TapsForOneManaOfItsColour(string name, string color)
    {
        using var game = Game();
        var land = (Permanent)game.Place(game.Alice, name);
        var mana = land.Abilities.OfType<IManaAbility>().Should().ContainSingle().Subject;

        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(land, mana))).Should().BeTrue();

        land.IsTapped.Should().BeTrue();
        var pool = game.Alice.ManaPool;
        pool.Total.Should().Be(1);
        pool.CanPay(ManaCost.Parse(color)).Should().BeTrue($"{name} adds {{{color}}}");
        // Tapped, it gives no more.
        await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(land, mana));
        game.Alice.ManaPool.Total.Should().Be(1);
    }

    /// <summary>CR 602.2b, 602.5d, 701.21a, 701.57a — "{4}{U}, {T}, Sacrifice
    /// this land: Discover 4. Activate only as a sorcery."</summary>
    [Theory]
    [Validates("Hidden Cataract", 3)]
    [Validates("Hidden Courtyard", 3)]
    [Validates("Hidden Necropolis", 3)]
    [Validates("Hidden Nursery", 3)]
    [Validates("Hidden Volcano", 3)]
    [MemberData(nameof(HiddenLands))]
    public async Task AHiddenLand_IsSacrificedToDiscoverFour_AtSorcerySpeed_ForItsWholeCost(string name, string color)
    {
        // Mana value 5 and 4 under a land.
        using var game = Game("Wastes", "Ancient Carp", "Hill Giant");
        var land = (Permanent)game.Place(game.Alice, name);
        var seen = game.Record<KeywordActionEvent>();
        var ability = land.Abilities.OfType<ActivatedAbility>().Should().ContainSingle().Subject;

        // "Activate only as a sorcery" (CR 602.5d): offered in her main phase
        // with an empty stack, and not on another player's turn.
        game.AddMana(game.Alice, "4" + color);
        Offered(game, land, ability).Should().BeTrue();
        game.SetTurn(game.Bob);
        Offered(game, land, ability).Should().BeFalse("only as a sorcery");
        game.SetTurn(game.Alice, turn: 3);

        // The whole cost: {4} and the coloured mana, not five of any kind.
        using (game.Game.EnterScope()) game.Alice.EmptyManaPool();
        game.AddMana(game.Alice, "4");
        (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse($"the cost is {{4}}{{{color}}}");
        land.Zone.Should().Be(ZoneType.Battlefield);
        game.AddMana(game.Alice, color);
        game.Script(game.Alice).QueueYesNo(false);
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        land.Zone.Should().Be(ZoneType.Graveyard, "it is sacrificed as a cost");
        game.Alice.ManaPool.Total.Should().Be(0);
        await game.ResolveAsync();

        var giant = game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Subject;
        giant.Name.Should().Be("Hill Giant", "the card of mana value 5 is passed over");
        Of(seen, F.Discover).Should().Equal((F.Discover, game.Alice, 4, giant));
    }
}
