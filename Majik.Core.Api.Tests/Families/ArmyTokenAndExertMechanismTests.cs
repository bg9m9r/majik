using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4927 — the mechanism proofs of amass (CR 701.47), adapt (CR 701.46),
/// populate (CR 701.36) and exert (CR 701.43), in real games with the printed
/// cards. A done record that cites one of these families leans on them for the
/// copies, replacement effects and zone changes of its line; the card itself is
/// played by <see cref="ArmyTokenAndExertLinesInAGameTests"/>.
/// </summary>
public sealed class ArmyTokenAndExertMechanismTests
{
    private static readonly string[] Library = Enumerable.Repeat("Wastes", 20).ToArray();

    private static TestSeat Deck() => new(Deck: Library);

    private static string Mana(string name) =>
        (EmbeddedCardRepository.Shared.GetByName(name)!.ManaCost ?? "")
            .Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    private static async Task<Card> Cast(TestGame game, Player player, string name, params object[] targets)
    {
        var card = game.Place(player, name, ZoneType.Hand);
        game.AddMana(player, Mana(name));
        (await game.CastAsync(player, card, targets)).Should().BeTrue($"{name} is cast ({CardImplementation.RefusalOf(card)?.Reason})");
        return card;
    }

    /// <summary>The spell is cast, then copied by Reverberate, and both resolve.</summary>
    private static async Task CastAndCopy(TestGame game, string name)
    {
        await Cast(game, game.Alice, name);
        var spell = game.Services.Stack.GetAll().Single();
        var reverberate = game.Place(game.Alice, "Reverberate", ZoneType.Hand);
        game.AddMana(game.Alice, "RR");
        game.Script(game.Alice).QueueTargets([spell]);
        (await game.CastAsync(game.Alice, reverberate)).Should().BeTrue("Reverberate copies the spell");
        await game.ResolveAsync();
    }

    private static void Leave(TestGame game, ICard card, ZoneType to = ZoneType.Graveyard)
    {
        using var scope = game.Game.EnterScope();
        game.Services.Zones.MoveCard(card, ZoneType.Battlefield, to);
    }

    private static List<Permanent> Armies(Player player) => AmassAction.ArmiesOf(player).ToList();

    private static int Counters(Permanent permanent) => permanent.Counters.Count(CounterType.PlusOnePlusOne);

    private static List<Permanent> Tokens(Player player, string name) =>
        player.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken && p.Name == name).ToList();

    private static ActivatedAbility Ability(ICard card) => card.Abilities.OfType<ActivatedAbility>().Single();

    // ── Amass (CR 701.47) ───────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Amass, Scenario.Baseline)]
    public async Task Amass_MakesAnArmyWhenThereIsNone_ThenGrowsIt_AndGivesItTheType()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();

        // CR 701.47a — no Army: a 0/0 black Zombie Army creature token, then N counters on it.
        await Cast(game, game.Alice, "Relentless Advance");
        await game.ResolveAsync();

        var army = Armies(game.Alice).Should().ContainSingle().Subject;
        army.IsToken.Should().BeTrue();
        army.Name.Should().Be("Zombie Army");
        CurrentTypes.IsCreature(army).Should().BeTrue();
        CurrentTypes.HasSubtype(army, CardSubtype.Zombie).Should().BeTrue();
        CardColors.GetColors(army).Should().Equal(ManaColor.Black);
        Counters(army).Should().Be(3);
        ((Creature)army).Power.Should().Be(3);
        ((Creature)army).Toughness.Should().Be(3);
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Amass && e.Player == game.Alice && e.Amount == 3 && e.Objects.Single() == army);

        // An Army is there: no second token, the counters go on it, and "if it
        // isn't an Orc, it becomes an Orc in addition to its other types".
        using var scope = game.Game.EnterScope();
        seen.Clear();
        (await AmassAction.AmassAsync(game.Alice, CardSubtype.Orc, 1)).Should().BeSameAs(army);
        Armies(game.Alice).Should().ContainSingle();
        Counters(army).Should().Be(4);
        CurrentTypes.HasSubtype(army, CardSubtype.Orc).Should().BeTrue("it becomes an Orc");
        CurrentTypes.HasSubtype(army, CardSubtype.Zombie).Should().BeTrue("in addition to its other types");
        CurrentTypes.HasSubtype(army, CardSubtype.Army).Should().BeTrue();

        // The largest N the family claims.
        (await AmassAction.AmassAsync(game.Alice, CardSubtype.Zombie, F.Get(F.Amass).MaxAmount)).Should().BeSameAs(army);
        Counters(army).Should().Be(4 + F.Get(F.Amass).MaxAmount);
        seen.Select(e => (e.Action, e.Amount)).Should().Equal((F.Amass, 1), (F.Amass, F.Get(F.Amass).MaxAmount));

        // The other player's Army is not "an Army you control".
        await AmassAction.AmassAsync(game.Bob, CardSubtype.Orc, 2);
        var theirs = Armies(game.Bob).Should().ContainSingle().Subject;
        theirs.Name.Should().Be("Orc Army");
        Counters(theirs).Should().Be(2);
        Counters(army).Should().Be(4 + F.Get(F.Amass).MaxAmount);
    }

    [Fact]
    [ProvesFamily("line." + F.Amass, Scenario.Replacement)]
    public async Task Amass_ATokenDoublerMakesTwoArmies_ThePlayerChoosesOne_AndHardenedScalesAddsACounter()
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, "Parallel Lives");
        // CR 701.47a — "Choose an Army creature you control": the second of the two.
        game.Script(game.Alice).QueueFromBattlefield(armies => armies[1]);

        await Cast(game, game.Alice, "Relentless Advance");
        await game.ResolveAsync();
        game.CheckStateBasedActions();

        // CR 614.1a — the token creation is doubled; the Army that got no
        // counter is a 0/0 creature and is put into the graveyard (CR 704.5f).
        var army = Armies(game.Alice).Should().ContainSingle("the other Army was 0/0").Subject;
        Counters(army).Should().Be(3);

        // CR 614.1a — the counters are put through the replacement effects.
        game.Place(game.Alice, "Hardened Scales");
        using var scope = game.Game.EnterScope();
        await AmassAction.AmassAsync(game.Alice, CardSubtype.Zombie, 1);
        Counters(army).Should().Be(5, "that many plus one");
    }

    [Fact]
    [ProvesFamily("line." + F.Amass, Scenario.Copy)]
    public async Task Amass_ACopiedSpellAmassesToo_OntoTheSameArmy()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();

        await CastAndCopy(game, "Relentless Advance");

        seen.Select(e => (e.Action, e.Amount)).Should().Equal((F.Amass, 3), (F.Amass, 3));
        Counters(Armies(game.Alice).Should().ContainSingle().Subject).Should().Be(6);
    }

    [Fact]
    [ProvesFamily("line." + F.Amass, Scenario.LastKnownInformation)]
    public async Task Amass_StillHappensWhenItsSourceHasLeft_AndMakesANewArmyWhenTheOldOneIsGone()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();

        // CR 113.7a — the trigger resolves though its source left.
        var reaver = await game.EnterAsync(game.Alice, "Lazotep Reaver");
        Leave(game, reaver);
        await game.ResolveAsync();

        var first = Armies(game.Alice).Should().ContainSingle().Subject;
        Counters(first).Should().Be(1);

        // CR 400.7 — the Army that left is no Army she controls: a new token.
        Leave(game, first);
        await game.EnterAsync(game.Alice, "Lazotep Reaver");
        await game.ResolveAsync();

        var second = Armies(game.Alice).Should().ContainSingle().Subject;
        second.Should().NotBeSameAs(first);
        Counters(second).Should().Be(1);
        seen.Select(e => (e.Action, e.Player, e.Amount)).Should().Equal((F.Amass, game.Alice, 1), (F.Amass, game.Alice, 1));
    }

    // ── Adapt (CR 701.46) ───────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Adapt, Scenario.Baseline)]
    public async Task Adapt_PutsCountersOnlyWhenThePermanentHasNone()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var eel = (Creature)game.Place(game.Alice, "Skitter Eel");

        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, Ability(eel))).Should().BeTrue();
        await game.ResolveAsync();
        Counters(eel).Should().Be(2, "Adapt 2 with no +1/+1 counter on it");
        eel.Power.Should().Be(5);

        // CR 701.46a — "If this permanent has no +1/+1 counters on it": it has.
        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, Ability(eel))).Should().BeTrue("the ability can still be activated");
        await game.ResolveAsync();
        Counters(eel).Should().Be(2);
        game.Alice.ManaPool.Total.Should().Be(0, "the cost was paid both times");
        seen.Select(e => (e.Action, e.Player, e.Amount, e.Objects.Single())).Should().Equal(
            (F.Adapt, game.Alice, 2, eel), (F.Adapt, game.Alice, 2, eel));

        // The largest N the family claims, and the check is made as it resolves:
        // with the counters gone it adapts again.
        using var scope = game.Game.EnterScope();
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        AdaptAction.Adapt(bears, F.Get(F.Adapt).MaxAmount).Should().Be(F.Get(F.Adapt).MaxAmount);
        Counters(bears).Should().Be(F.Get(F.Adapt).MaxAmount);
        AdaptAction.Adapt(bears, 1).Should().Be(0);
        CountersService.Remove(bears, CounterType.PlusOnePlusOne, F.Get(F.Adapt).MaxAmount);
        AdaptAction.Adapt(bears, 1).Should().Be(1);
        Counters(bears).Should().Be(1);
    }

    [Fact]
    [ProvesFamily("line." + F.Adapt, Scenario.Replacement)]
    public async Task Adapt_HardenedScalesAddsACounter()
    {
        using var game = new TestGame(Deck());
        game.Place(game.Alice, "Hardened Scales");
        var eel = (Creature)game.Place(game.Alice, "Skitter Eel");

        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, Ability(eel))).Should().BeTrue();
        await game.ResolveAsync();

        Counters(eel).Should().Be(3, "that many plus one (CR 614.1a)");
    }

    [Fact]
    [ProvesFamily("line." + F.Adapt, Scenario.LastKnownInformation)]
    public async Task Adapt_DoesNothingWhenThePermanentHasLeft()
    {
        using var game = new TestGame(Deck());
        var counters = game.Record<CounterAddedEvent>();
        var eel = (Creature)game.Place(game.Alice, "Skitter Eel");

        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, Ability(eel))).Should().BeTrue();
        // CR 400.7, 608.2h — "this permanent" is gone: nothing gets the counters.
        Leave(game, eel, ZoneType.Hand);
        await game.ResolveAsync();

        Counters(eel).Should().Be(0);
        counters.Should().BeEmpty();
    }

    [Fact]
    public async Task Adapt_DoesNothingToTheNewObjectWhenThePermanentLeftAndCameBack()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        var eel = (Creature)game.Place(game.Alice, "Skitter Eel");

        game.AddMana(game.Alice, "2U");
        (await game.ActivateAsync(game.Alice, Ability(eel))).Should().BeTrue();
        // CR 400.7 — the permanent on the battlefield is not the ability's.
        Leave(game, eel, ZoneType.Exile);
        using (game.Game.EnterScope()) game.Services.Zones.MoveCard(eel, ZoneType.Exile, ZoneType.Battlefield);
        await game.ResolveAsync();

        eel.Zone.Should().Be(ZoneType.Battlefield);
        Counters(eel).Should().Be(0);
        seen.Should().BeEmpty();
    }

    // ── Populate (CR 701.36) ────────────────────────────────────────────

    [Fact]
    [ProvesFamily("line." + F.Populate, Scenario.Baseline)]
    public async Task Populate_CopiesTheChosenCreatureToken_AsItWasCreated_AndDoesNothingWithoutOne()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();

        // CR 701.36b — no creature token: nothing is created, and she populated.
        game.Place(game.Alice, "Grizzly Bears");
        await Cast(game, game.Alice, "Wake the Reflections");
        await game.ResolveAsync();
        game.Alice.Zones.Battlefield.GetCards().Should().ContainSingle("a creature card is not a creature token");
        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Populate && e.Player == game.Alice && e.Objects.Count == 0);

        await Cast(game, game.Alice, "Raise the Alarm");
        await game.ResolveAsync();
        await Cast(game, game.Alice, "Dragon Fodder");
        await game.ResolveAsync();
        var goblin = (Creature)Tokens(game.Alice, "Goblin")[0];
        // What happened to the token since is not copied (CR 707.2).
        using (game.Game.EnterScope())
        {
            CountersService.Add(goblin, CounterType.PlusOnePlusOne, 2);
            Majik.Core.Primitives.Fx.Tap(goblin, game.Alice);
        }
        // Bob's token is not hers to copy.
        await Cast(game, game.Bob, "Raise the Alarm");
        await game.ResolveAsync();

        // CR 701.36a — "choose a creature token you control": the Goblin, of her four.
        seen.Clear();
        IReadOnlyList<ICard>? offered = null;
        game.Script(game.Alice).QueueFromBattlefield(tokens => { offered = tokens; return goblin; });
        await Cast(game, game.Alice, "Wake the Reflections");
        await game.ResolveAsync();

        offered.Should().HaveCount(4).And.OnlyContain(c => c.Controller == game.Alice && ((Permanent)c).IsToken);
        Tokens(game.Alice, "Soldier").Should().HaveCount(2);
        var goblins = Tokens(game.Alice, "Goblin");
        goblins.Should().HaveCount(3);
        var copy = (Creature)seen.Should().ContainSingle().Subject.Objects.Single();
        copy.Should().NotBeSameAs(goblin);
        goblins.Should().Contain(copy);
        copy.IsToken.Should().BeTrue();
        CurrentTypes.HasSubtype(copy, CardSubtype.Goblin).Should().BeTrue();
        CardColors.GetColors(copy).Should().Equal(ManaColor.Red);
        (copy.Power, copy.Toughness).Should().Be((1, 1), "the counters are not copied");
        Counters(copy).Should().Be(0);
        copy.IsTapped.Should().BeFalse("the copy is a new object");
        copy.Controller.Should().BeSameAs(game.Alice);
    }

    [Fact]
    [ProvesFamily("line." + F.Populate, Scenario.Replacement)]
    public async Task Populate_ATokenDoublerMakesTwoCopies()
    {
        using var game = new TestGame(Deck());
        await Cast(game, game.Alice, "Raise the Alarm");
        await game.ResolveAsync();
        game.Place(game.Alice, "Parallel Lives");
        game.Script(game.Alice).QueueFromBattlefield(tokens => tokens[0]);

        await Cast(game, game.Alice, "Wake the Reflections");
        await game.ResolveAsync();

        Tokens(game.Alice, "Soldier").Should().HaveCount(4, "it creates twice that many of those tokens (CR 614.1a)");
    }

    [Fact]
    [ProvesFamily("line." + F.Populate, Scenario.Copy)]
    public async Task Populate_ACopiedSpellPopulatesToo()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        await Cast(game, game.Alice, "Dragon Fodder");
        await game.ResolveAsync();
        // Each of the two chooses among the Goblins there are by then.
        game.Script(game.Alice).QueueFromBattlefield(tokens => tokens[0]);
        game.Script(game.Alice).QueueFromBattlefield(tokens => tokens[0]);

        await CastAndCopy(game, "Wake the Reflections");

        seen.Select(e => e.Action).Should().Equal(F.Populate, F.Populate);
        Tokens(game.Alice, "Goblin").Should().HaveCount(4);
    }

    [Fact]
    [ProvesFamily("line." + F.Populate, Scenario.LastKnownInformation)]
    public async Task Populate_ChoosesAsItResolves_ATokenThatLeftIsNotCopied()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        await Cast(game, game.Alice, "Dragon Fodder");
        await game.ResolveAsync();
        var goblins = Tokens(game.Alice, "Goblin");

        // The choice is made on resolution and targets nothing (CR 608.2d): the
        // tokens that left in response are not there to be chosen.
        await Cast(game, game.Alice, "Wake the Reflections");
        foreach (var goblin in goblins) Leave(game, goblin);
        await game.ResolveAsync();

        Tokens(game.Alice, "Goblin").Should().BeEmpty();
        seen.Should().ContainSingle().Which.Objects.Should().BeEmpty();
    }

    [Fact]
    public async Task Populate_CopiesTheTypesTheTokenWasCreatedWith()
    {
        using var game = new TestGame(Deck());
        var seen = game.Record<KeywordActionEvent>();
        // "When this creature enters, create two 1/1 colorless Thopter artifact
        // creature tokens with flying."
        await game.EnterAsync(game.Alice, "Whirler Rogue");
        await game.ResolveAsync();
        CurrentTypes.HasType(Tokens(game.Alice, "Thopter")[0], CardType.Artifact).Should().BeTrue();
        game.Script(game.Alice).QueueFromBattlefield(tokens => tokens[0]);

        await Cast(game, game.Alice, "Wake the Reflections");
        await game.ResolveAsync();

        var copy = (Creature)seen.Should().ContainSingle().Subject.Objects.Single();
        CurrentTypes.HasType(copy, CardType.Artifact).Should().BeTrue("an artifact creature token (CR 707.2)");
        CurrentTypes.HasSubtype(copy, CardSubtype.Thopter).Should().BeTrue();
        Majik.Core.Combat.CombatAbilities.HasKeyword(copy, "Flying").Should().BeTrue();
        Tokens(game.Alice, "Thopter").Should().HaveCount(3);
    }

    // ── Exert (CR 701.43) ───────────────────────────────────────────────

    [Fact]
    public void Exert_ANewObjectHasNotBeenExertedThisTurn()
    {
        using var game = new TestGame(Deck(), Deck());
        var celebrant = (Creature)game.Place(game.Alice, "Combat Celebrant");
        var cost = celebrant.Abilities.OfType<ExertAsItAttacksAbility>().Single();
        using var scope = game.Game.EnterScope();

        // "If this creature hasn't been exerted this turn", by whatever means.
        cost.MayBePaid(celebrant).Should().BeTrue();
        ExertAction.Exert(celebrant, game.Alice).Should().BeTrue();
        cost.MayBePaid(celebrant).Should().BeFalse();

        game.Services.Zones.MoveCard(celebrant, ZoneType.Battlefield, ZoneType.Exile);
        game.Services.Zones.MoveCard(celebrant, ZoneType.Exile, ZoneType.Battlefield);
        cost.MayBePaid(celebrant).Should().BeTrue("CR 400.7: a new object");
    }

    [Fact]
    [ProvesFamily("line." + F.Exert, Scenario.Baseline)]
    public async Task Exert_IsChosenAsTheCreatureAttacks_AndKeepsItTappedThroughItsControllersNextUntapStep()
    {
        using var game = new TestGame(Deck(), Deck());
        var seen = game.Record<KeywordActionEvent>();
        var dragon = (Creature)game.Place(game.Alice, "Glorybringer");
        var bears = (Creature)game.Place(game.Bob, "Grizzly Bears");

        // CR 701.43d, 508.1g — the optional cost is chosen in the declaration;
        // the linked "When you do" then goes on the stack and takes its target.
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(dragon, game.Bob)]));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueTargets([bears]);
        await game.RunTurnAsync(game.Alice, turn: 2);

        seen.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Exert && e.Player == game.Alice && e.Objects.Single() == dragon);
        bears.Zone.Should().Be(ZoneType.Graveyard, "Glorybringer dealt 4 damage to it");
        game.Bob.LifeTotal.Should().Be(16, "it attacked as well");
        dragon.IsTapped.Should().BeTrue();

        // CR 701.43a — it does not untap during her next untap step...
        await game.RunTurnAsync(game.Bob, turn: 3);
        await game.RunTurnAsync(game.Alice, turn: 4);
        dragon.IsTapped.Should().BeTrue("an exerted creature won't untap during its controller's next untap step");

        // ... and does in the one after (CR 611.2b: the effect has ended).
        await game.RunTurnAsync(game.Bob, turn: 5);
        await game.RunTurnAsync(game.Alice, turn: 6);
        dragon.IsTapped.Should().BeFalse();
        seen.Should().ContainSingle("she was asked each time it attacked, and it attacked once");
    }

    [Fact]
    [ProvesFamily("line." + F.Exert, Scenario.Baseline)]
    public async Task Exert_Declined_CostsNothing_AndNothingTriggers()
    {
        using var game = new TestGame(Deck(), Deck());
        var seen = game.Record<KeywordActionEvent>();
        var dragon = (Creature)game.Place(game.Alice, "Glorybringer");
        var bears = (Creature)game.Place(game.Bob, "Grizzly Bears");

        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(dragon, game.Bob)]));
        game.Script(game.Alice).QueueYesNo(false);
        await game.RunTurnAsync(game.Alice, turn: 2);

        seen.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Battlefield, "the linked ability triggers only when she exerts it (CR 607.2h)");
        game.Bob.LifeTotal.Should().Be(16);

        await game.RunTurnAsync(game.Bob, turn: 3);
        await game.RunTurnAsync(game.Alice, turn: 4);
        dragon.IsTapped.Should().BeFalse("it was not exerted");

        // CR 701.43b, 701.43c — an untapped permanent can be exerted; one that
        // is not on the battlefield can't.
        using var scope = game.Game.EnterScope();
        ExertAction.Exert(dragon, game.Alice).Should().BeTrue();
        var inHand = (Permanent)game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        ExertAction.Exert(inHand, game.Alice).Should().BeFalse();
        seen.Should().ContainSingle().Which.Objects.Single().Should().BeSameAs(dragon);
    }

    [Fact]
    [ProvesFamily("line." + F.Exert, Scenario.LastKnownInformation)]
    public async Task Exert_DoesNotFollowTheCreatureToANewObject()
    {
        using var game = new TestGame(Deck(), Deck());
        var dragon = (Creature)game.Place(game.Alice, "Glorybringer");
        var bears = (Creature)game.Place(game.Bob, "Grizzly Bears");
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(dragon, game.Bob)]));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueTargets([bears]);
        await game.RunTurnAsync(game.Alice, turn: 2);
        dragon.IsTapped.Should().BeTrue();

        // CR 400.7 — it leaves and comes back: a new object, never exerted. It
        // is tapped again before her untap step, and untaps in it.
        using (game.Game.EnterScope())
        {
            game.Services.Zones.MoveCard(dragon, ZoneType.Battlefield, ZoneType.Exile);
            game.Services.Zones.MoveCard(dragon, ZoneType.Exile, ZoneType.Battlefield);
            Majik.Core.Primitives.Fx.Tap(dragon, game.Alice);
        }
        dragon.IsTapped.Should().BeTrue();
        await game.RunTurnAsync(game.Bob, turn: 3);
        await game.RunTurnAsync(game.Alice, turn: 4);

        dragon.IsTapped.Should().BeFalse("the object that was exerted is gone");
    }

    [Fact]
    [ProvesFamily("line." + F.Exert, Scenario.ThreeSeats)]
    public async Task Exert_AtThreeSeats_LastsThroughTheExertingPlayersUntapStepOnly()
    {
        using var game = new TestGame(Deck(), Deck(), Deck());
        var carol = game.Players[2];
        var dragon = (Creature)game.Place(game.Alice, "Glorybringer");
        var theirs = (Creature)game.Place(carol, "Grizzly Bears");

        // She attacks Bob; the linked ability's "creature an opponent
        // controls" is any opponent's (CR 102.2): Carol's.
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(dragon, game.Bob)]));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueTargets([theirs]);
        await game.RunTurnAsync(game.Alice, turn: 2);

        theirs.Zone.Should().Be(ZoneType.Graveyard);
        game.Bob.LifeTotal.Should().Be(16);
        carol.LifeTotal.Should().Be(20);

        // "Your next untap step" is hers: the two turns between are not it.
        await game.RunTurnAsync(game.Bob, turn: 3);
        await game.RunTurnAsync(carol, turn: 4);
        dragon.IsTapped.Should().BeTrue();
        await game.RunTurnAsync(game.Alice, turn: 5);
        dragon.IsTapped.Should().BeTrue("her next untap step");
        await game.RunTurnAsync(game.Bob, turn: 6);
        await game.RunTurnAsync(carol, turn: 7);
        await game.RunTurnAsync(game.Alice, turn: 8);
        dragon.IsTapped.Should().BeFalse();
    }
}
