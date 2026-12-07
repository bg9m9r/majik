using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;
using CombatMembershipRegistryProvider = Majik.Core.Combat.CombatMembershipRegistryProvider;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4166 — ninjutsu (CR 702.49) in a real game: an activated ability of a
/// card in the hand, offered with the priority actions once blockers are
/// declared, paid with mana and by returning an unblocked attacking creature,
/// and resolved from the stack by putting the card onto the battlefield tapped
/// and attacking what the returned creature attacked.
/// </summary>
public sealed class NinjutsuInAGameTests
{
    private const string Ninja = "Ninja of the Deep Hours"; // 2/2, ninjutsu {1}{U}, "you may draw a card"

    private static TestGame NewGame(bool threeSeats = false) => new(
        alice: new(Deck: ["Island", "Island", "Island", "Island"]),
        bob: new(Deck: ["Island", "Island"]),
        carol: threeSeats ? new(Deck: ["Island", "Island"]) : null);

    private static void Lands(TestGame game, Player player, string land, int count)
    {
        for (var i = 0; i < count; i++) game.Place(player, land);
    }

    private static CombatPlan Attack(object defender, params Permanent[] attackers) =>
        new(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList());

    private static PriorityAction Activate(ICard card) =>
        new PriorityAction.ActivateAbility(Ninjutsu.Of(card)!, []);

    /// <summary>Whether the engine offers <paramref name="card"/>'s ninjutsu
    /// to the player of <paramref name="ctx"/> now: the list a client and a
    /// bot are given.</summary>
    private static bool Offered(Majik.Core.Game.GameContext ctx, ICard card) =>
        PriorityLegalActions.Build(ctx).ActivatableAbilities
            .Any(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == Ninjutsu.Of(card)!.Id);

    // The whole ability, CR 702.49a-c: {1}{U} and Memnite back to the hand;
    // the Ninja enters tapped and attacking Bob, was never declared, deals its
    // 2 damage and its "deals combat damage to a player" ability triggers.
    [Fact]
    [DeckValidation.ProvesKeywordMechanism(KeywordEnforcement.NinjutsuAbility, Ninja, "Ninjutsu")]
    public async Task Ninjutsu_ReturnsTheUnblockedAttacker_AndTheNinjaEntersTappedAndAttacking()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 2);
        var attacks = game.Record<CreatureAttacksEvent>();
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite));
        var offeredBeforeBlocks = true;
        var offeredAfterBlocks = false;
        var stopsAtBlocks = false;
        var onTheStack = (StackCount: 0, NinjaZone: ZoneType.None, MemniteZone: ZoneType.None, MemniteAttacking: true);
        var resolved = (Attacking: new List<Permanent>(), Tapped: false, Attacked: (object?)null, Unblocked: false);
        script.QueuePriorityAt(StepStateType.DeclareAttackers, ctx =>
        {
            offeredBeforeBlocks = Offered(ctx, ninja);
            return PriorityAction.Pass;
        });
        script.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            offeredAfterBlocks = Offered(ctx, ninja);
            stopsAtBlocks = PriorityKinds.Build(ctx).Contains(typeof(Majik.Core.Api.Commands.ActivateAbilityCommand));
            return Activate(ninja);
        });
        script.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            var combat = CombatMembershipRegistryProvider.Current;
            onTheStack = (ctx.Stack.Count, ninja.Zone, memnite.Zone, combat.IsAttacking(memnite));
            return PriorityAction.Pass;
        });
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            var combat = CombatMembershipRegistryProvider.Current;
            resolved = (combat.Attacking().ToList(), ninja.IsTapped, combat.AttackedBy(ninja), combat.IsUnblocked(ninja));
            return PriorityAction.Pass;
        });
        script.QueueYesNo(true); // "you may draw a card"

        await game.RunTurnAsync(alice);

        offeredBeforeBlocks.Should().BeFalse("no attacking creature is unblocked before blockers are declared (CR 509.1h)");
        offeredAfterBlocks.Should().BeTrue("Memnite is an unblocked attacking creature");
        stopsAtBlocks.Should().BeTrue("the declare blockers step of her own turn is not a pass-only window: a seat with auto-pass on is asked");
        onTheStack.Should().Be((1, ZoneType.Hand, ZoneType.Hand, false),
            "the ability is on the stack with its costs paid: the Ninja is still in the hand, Memnite is back in it and out of combat (CR 506.4)");
        resolved.Attacking.Should().Equal([ninja], "the Ninja took Memnite's place in combat");
        resolved.Tapped.Should().BeTrue("it enters tapped (CR 702.49a)");
        resolved.Attacked.Should().BeSameAs(bob, "it attacks what the returned creature attacked (CR 702.49c)");
        resolved.Unblocked.Should().BeTrue("a creature put attacking after blockers are declared is unblocked");
        attacks.Select(a => a.Attacker).Should().Equal([memnite], "the Ninja was never declared as an attacker (CR 508.4)");
        bob.LifeTotal.Should().Be(18, "the Ninja dealt 2; Memnite dealt none");
        ninja.Zone.Should().Be(ZoneType.Battlefield);
        memnite.Zone.Should().Be(ZoneType.Hand);
        alice.Zones.Hand.GetCards().Count(c => c.Name == "Island").Should().Be(2,
            "the draw step's card and the one its combat damage ability drew");
        alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Island").Cast<Permanent>().Should().OnlyContain(l => l.IsTapped,
            "{1}{U} was paid");
    }

    // CR 509.1h — before blockers are declared no creature is unblocked: the
    // activation is refused, nothing is paid, and combat goes on without it.
    [Fact]
    public async Task Ninjutsu_BeforeBlockersAreDeclared_IsRefused()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 2);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite));
        var stackAfter = -1;
        script.QueuePriorityAt(StepStateType.BeginningOfCombat, _ => Activate(ninja));
        script.QueuePriorityAt(StepStateType.DeclareAttackers, _ => Activate(ninja));
        script.QueuePriorityAt(StepStateType.DeclareAttackers, ctx =>
        {
            stackAfter = ctx.Stack.Count;
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        stackAfter.Should().Be(0, "a refused activation puts nothing on the stack");
        ninja.Zone.Should().Be(ZoneType.Hand);
        memnite.Zone.Should().Be(ZoneType.Battlefield);
        bob.LifeTotal.Should().Be(19, "Memnite attacked and dealt its damage");
        alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Island").Cast<Permanent>().Should().OnlyContain(l => !l.IsTapped,
            "nothing was paid");
    }

    // CR 702.49a — the creature returned is an unblocked one: with the only
    // attacker blocked the ability is not offered and an activation is refused.
    [Fact]
    public async Task Ninjutsu_WithABlockedAttacker_IsNotOffered_AndIsRefused()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var bears = (Permanent)game.Place(bob, "Grizzly Bears");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 2);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite));
        game.Script(bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(bears, memnite)]));
        bool? offered = null;
        script.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            offered = Offered(ctx, ninja);
            return Activate(ninja);
        });

        await game.RunTurnAsync(alice);

        offered.Should().BeFalse("the only attacker is blocked");
        ninja.Zone.Should().Be(ZoneType.Hand);
        bob.LifeTotal.Should().Be(20);
        memnite.Zone.Should().Be(ZoneType.Graveyard, "it stayed in combat and was dealt 2 damage");
    }

    // CR 702.49a — with two unblocked attackers the player chooses which one
    // returns, and the blocked one is not among the choices.
    [Fact]
    public async Task Ninjutsu_ThePlayerChoosesWhichUnblockedAttackerReturns()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var bearsOfAlice = (Permanent)game.Place(alice, "Grizzly Bears");
        var wurm = (Permanent)game.Place(alice, "Craw Wurm");
        var wall = (Permanent)game.Place(bob, "Grizzly Bears");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 2);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite, bearsOfAlice, wurm));
        game.Script(bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(wall, wurm)]));
        IReadOnlyList<object> asked = [];
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => Activate(ninja));
        script.QueueChoice(candidates =>
        {
            asked = candidates;
            return [bearsOfAlice];
        });
        script.QueueYesNo(false);

        await game.RunTurnAsync(alice);

        asked.Should().BeEquivalentTo(new object[] { memnite, bearsOfAlice }, "the blocked Craw Wurm cannot pay the cost");
        bearsOfAlice.Zone.Should().Be(ZoneType.Hand);
        memnite.Zone.Should().Be(ZoneType.Battlefield);
        ninja.Zone.Should().Be(ZoneType.Battlefield);
        bob.LifeTotal.Should().Be(17, "Memnite 1 and the Ninja 2; the returned Grizzly Bears dealt none");
    }

    // CR 508.4 — a creature put onto the battlefield attacking never
    // "attacked": Hero of Bladehold, given ninjutsu here, makes no Soldiers
    // and battle cry does not trigger.
    [Fact]
    public async Task ACreaturePutAttackingByNinjutsu_DoesNotTriggerWheneverItAttacks()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var hero = (Permanent)game.Place(alice, "Hero of Bladehold", ZoneType.Hand);
        hero.AddAbility(Ninjutsu.Build(hero, alice, ManaCost.Parse("{U}")));
        Lands(game, alice, "Island", 1);
        var attacks = game.Record<CreatureAttacksEvent>();
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => Activate(hero));

        await game.RunTurnAsync(alice);

        hero.Zone.Should().Be(ZoneType.Battlefield);
        attacks.Select(a => a.Attacker).Should().Equal([memnite]);
        alice.Zones.Battlefield.GetCards().Select(c => c.Name).Should().NotContain("Soldier",
            "\"whenever Hero of Bladehold attacks\" did not trigger");
        bob.LifeTotal.Should().Be(17, "Hero of Bladehold dealt its 3, with no battle cry and no Soldiers");
    }

    // CR 702.49c — "attacking the same player": in a three-player game Alice
    // attacks Carol, and the Ninja attacks Carol, not Bob.
    [Fact]
    public async Task InAThreePlayerGame_TheNinjaAttacksThePlayerTheReturnedCreatureAttacked()
    {
        using var game = NewGame(threeSeats: true);
        var (alice, bob, carol) = (game.Alice, game.Bob, game.Carol);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 2);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(carol, memnite));
        object? attacked = null;
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => Activate(ninja));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => PriorityAction.Pass);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            attacked = CombatMembershipRegistryProvider.Current.AttackedBy(ninja);
            return PriorityAction.Pass;
        });
        script.QueueYesNo(false);

        await game.RunTurnAsync(alice);

        attacked.Should().BeSameAs(carol);
        carol.LifeTotal.Should().Be(18);
        bob.LifeTotal.Should().Be(20);
    }

    // CR 702.49a — "from your hand": the same Ninja activated twice (it is
    // still in the hand while the first ability waits) enters once. Both
    // costs were paid; the ability that resolves second finds it gone.
    [Fact]
    public async Task TheSameNinjaActivatedTwice_EntersOnce()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 4);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite, bears));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => Activate(ninja));
        script.QueueChoice(_ => [memnite]);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => Activate(ninja));
        script.QueueYesNo(false);

        await game.RunTurnAsync(alice);

        ninja.Zone.Should().Be(ZoneType.Battlefield);
        memnite.Zone.Should().Be(ZoneType.Hand);
        bears.Zone.Should().Be(ZoneType.Hand, "the second activation's cost was paid too");
        bob.LifeTotal.Should().Be(18, "only the Ninja dealt damage");
        alice.Zones.Battlefield.GetCards().Count(c => c.Name == Ninja).Should().Be(1);
    }

    // CR 702.49d — commander ninjutsu is the same ability, and also works
    // while the card is in the command zone: a real Commander game, the card
    // the seat's commander where the game's setup put it (CR 903.6). It is
    // not cast, so no cast from the command zone is counted (CR 903.8), and
    // the combat damage it deals is a commander's (CR 903.10a). No card in
    // the pool prints the ability, so it is put on the commander here as the
    // binder would.
    [Fact]
    public async Task CommanderNinjutsu_WorksFromTheCommandZone_InACommanderGame()
    {
        using var game = new TestGame(
            alice: new(Deck: ["Island", "Island", "Island", "Island"], Commanders: ["Grizzly Bears"]),
            bob: new(Deck: ["Island", "Island"], Commanders: ["Craw Wurm"]),
            format: Majik.Core.Rules.GameFormat.Commander);
        var (alice, bob) = (game.Alice, game.Bob);
        var commander = (Permanent)game.CommandersOf(alice).Single();
        commander.Zone.Should().Be(ZoneType.Command);
        game.Game.Commanders.IsCommander(commander).Should().BeTrue();
        commander.AddAbility(Ninjutsu.Build(commander, alice, ManaCost.Parse("{U}"), commander: true));
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var plain = (Permanent)game.Place(alice, Ninja, ZoneType.Command);
        Lands(game, alice, "Island", 3);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite));
        (bool Commander, bool Plain) offered = default;
        script.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            offered = (Offered(ctx, commander), Offered(ctx, plain));
            return Activate(commander);
        });

        await game.RunTurnAsync(alice);

        offered.Should().Be((true, false), "ninjutsu itself works only from the hand (CR 702.49a)");
        commander.Zone.Should().Be(ZoneType.Battlefield);
        plain.Zone.Should().Be(ZoneType.Command);
        memnite.Zone.Should().Be(ZoneType.Hand);
        bob.LifeTotal.Should().Be(38, "the commander's 2 damage, from 40 (CR 903.7)");
        var commanders = game.Game.Commanders;
        commanders.CastsFromCommandZone(commander.Ref.CardId, alice.Id).Should().Be(0, "it was put onto the battlefield, not cast (CR 903.8)");
        commanders.CombatDamageDealt(commander.Ref.CardId, bob.Id).Should().Be(2, "combat damage dealt by a commander (CR 903.10a)");
    }

    // CR 702.49d — the binder reads "Commander ninjutsu [cost]" as the variant
    // that also works from the command zone, and "Ninjutsu [cost]" as the one
    // that does not.
    [Theory]
    [InlineData("Commander ninjutsu {U}{B}", true)]
    [InlineData("Ninjutsu {U}{B}", false)]
    public void TheBinder_ReadsCommanderNinjutsu_AsTheCommandZoneVariant(string line, bool fromCommandZone)
    {
        using var game = NewGame();
        var card = (Permanent)game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var entity = new Majik.Core.CardData.CardEntity
        {
            Name = "Grizzly Bears", TypeLine = "Creature — Bear", ManaCost = "{1}{G}", OracleText = line,
        };

        Majik.Core.CardData.KeywordBinder.Bind(card, entity, game.Alice);

        var ability = Ninjutsu.Of(card);
        ability.Should().NotBeNull();
        ActivationZone.WorksFrom(ability!, ZoneType.Hand).Should().BeTrue();
        ActivationZone.WorksFrom(ability!, ZoneType.Command).Should().Be(fromCommandZone);
        ActivationZone.WorksFrom(ability!, ZoneType.Battlefield).Should().BeFalse();
    }

    // CR 602.2, 117.3c — the ability uses the stack: Bob gets priority with it
    // there (the cost is paid, the Ninja still in Alice's hand) and responds;
    // his spell resolves first, then the Ninja enters and deals its damage.
    [Fact]
    public async Task AnOpponentCanRespondToNinjutsu_AndItResolvesAfterTheResponse()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 2);
        game.Place(bob, "Mountain");
        var bolt = game.Place(bob, "Lightning Bolt", ZoneType.Hand);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => Activate(ninja));
        script.QueueYesNo(false);
        var whenBobResponds = (Stack: 0, Ninja: ZoneType.None, Memnite: ZoneType.None);
        var bobScript = game.Script(bob);
        bobScript.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            whenBobResponds = (ctx.Stack.Count, ninja.Zone, memnite.Zone);
            return new PriorityAction.CastSpell(bolt, [alice]);
        });
        bobScript.QueueTargets([alice]);
        var whenTheBoltHasResolved = (Stack: 0, Life: 0, Ninja: ZoneType.None);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => PriorityAction.Pass); // the ability is on the stack
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => PriorityAction.Pass); // so is Bob's Bolt
        script.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            whenTheBoltHasResolved = (ctx.Stack.Count, alice.LifeTotal, ninja.Zone);
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        whenBobResponds.Should().Be((1, ZoneType.Hand, ZoneType.Hand), "Bob has priority with the ability on the stack and its cost paid");
        whenTheBoltHasResolved.Should().Be((1, 17, ZoneType.Hand), "the response resolved first; the ability is still waiting");
        ninja.Zone.Should().Be(ZoneType.Battlefield);
        bob.LifeTotal.Should().Be(18, "the Ninja entered attacking and dealt its 2");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }

    // CR 608.2b, 400.7 — the attacker is returned as a cost, so a spell that
    // targets it on the stack below the ability has no legal target when it
    // would resolve: Memnite is safe in the hand and the Ninja still enters.
    [Fact]
    public async Task ReturningAnAttackerThatASpellTargets_SavesIt_AndTheSpellDoesNotResolve()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 2);
        game.Place(bob, "Mountain");
        var bolt = game.Place(bob, "Lightning Bolt", ZoneType.Hand);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite));
        script.QueuePriorityAt(StepStateType.DeclareBlockers, _ => PriorityAction.Pass);
        var bobScript = game.Script(bob);
        bobScript.QueuePriorityAt(StepStateType.DeclareBlockers, _ => new PriorityAction.CastSpell(bolt, [memnite]));
        bobScript.QueueTargets([memnite]);
        var inResponse = (Stack: 0, Offered: false);
        script.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            inResponse = (ctx.Stack.Count, Offered(ctx, ninja));
            return Activate(ninja);
        });
        script.QueueYesNo(false);

        await game.RunTurnAsync(alice);

        inResponse.Should().Be((1, true), "Alice answers the Bolt with ninjutsu");
        memnite.Zone.Should().Be(ZoneType.Hand, "it left the battlefield as a cost; the Bolt's only target is gone (CR 608.2b)");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        ninja.Zone.Should().Be(ZoneType.Battlefield);
        ninja.MarkedDamage.Should().Be(0, "the Bolt was aimed at Memnite, not at the creature that took its place");
        bob.LifeTotal.Should().Be(18);
        alice.LifeTotal.Should().Be(20);
    }

    // The wire: a seat answered by commands (a client) gets the ability in the
    // legal actions of its declare blockers prompt, activates it with the
    // usual ActivateAbilityCommand naming the hand card, and picks the
    // attacker to return at the choice prompt.
    [Fact]
    public async Task ASeatAnsweredByCommands_ActivatesNinjutsuFromItsHand_AndPicksTheAttackerAtTheChoicePrompt()
    {
        var t = DeckCardBehaviour.LiveTable.Create(
            new DeckCardBehaviour.Seat(Hand: [Ninja], Battlefield: ["Memnite", "Grizzly Bears", "Island", "Island"]),
            new DeckCardBehaviour.Seat());
        var ninja = t.In(t.Alice, ZoneType.Hand, Ninja);
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.Attack.Add(memnite.InstanceId);
        t.Attack.Add(bears.InstanceId);
        t.PreferTargets.Add(bears.InstanceId);
        t.YesNoAnswer = false; // "you may draw a card"
        Majik.Core.Api.Dtos.PromptDto? atBlocks = null;
        var activate = t.InStep(StepStateType.DeclareBlockers,
            () => new Majik.Core.Api.Commands.ActivateAbilityCommand(ninja.InstanceId, Ninjutsu.Of(ninja)!.Id));

        await t.RunAsync(p =>
        {
            var command = activate(p);
            if (command is not null) atBlocks = p;
            return command;
        });

        t.Problems.Should().BeEmpty();
        atBlocks.Should().NotBeNull("Alice is asked in the declare blockers step of her own turn");
        atBlocks!.LegalActions!.ActivatableAbilities.Should().Contain(
            a => a.PermanentInstanceId == ninja.InstanceId && a.AbilityId == Ninjutsu.Of(ninja)!.Id,
            "the hand card's ninjutsu is listed with the abilities she can activate");
        bears.Zone.Should().Be(ZoneType.Hand, "the attacker she picked");
        memnite.Zone.Should().Be(ZoneType.Battlefield);
        ninja.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.LifeTotal.Should().Be(17, "Memnite 1 and the Ninja 2");
    }

    // CR 506.4, 702.49c — legal after combat damage (the creature is an
    // unblocked attacking creature until combat ends), but the Ninja deals no
    // damage: the engine offers it, and marks it as changing nothing for a bot.
    [Fact]
    public async Task AfterCombatDamage_NinjutsuIsStillLegal_AndABotIsToldItChangesNothing()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var memnite = (Permanent)game.Place(alice, "Memnite");
        var ninja = (Permanent)game.Place(alice, Ninja, ZoneType.Hand);
        Lands(game, alice, "Island", 2);
        var script = game.Script(alice);
        script.QueueAttackers(Attack(bob, memnite));
        (bool Offered, bool Useful) atBlocks = default, afterDamage = default;
        script.QueuePriorityAt(StepStateType.DeclareBlockers, ctx =>
        {
            atBlocks = (Offered(ctx, ninja), Ninjutsu.Of(ninja)!.WouldChangeAnythingNow(ctx));
            return PriorityAction.Pass;
        });
        script.QueuePriorityAt(StepStateType.CombatDamage, ctx =>
        {
            afterDamage = (Offered(ctx, ninja), Ninjutsu.Of(ninja)!.WouldChangeAnythingNow(ctx));
            return Activate(ninja);
        });

        await game.RunTurnAsync(alice);

        atBlocks.Should().Be((true, true));
        afterDamage.Should().Be((true, false));
        ninja.Zone.Should().Be(ZoneType.Battlefield);
        memnite.Zone.Should().Be(ZoneType.Hand);
        bob.LifeTotal.Should().Be(19, "Memnite's damage was dealt before the Ninja arrived");
    }
}
