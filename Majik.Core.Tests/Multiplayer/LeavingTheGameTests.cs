using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;

using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4778 — CR 800.4a to 800.4m, 104.2a, 104.3a: a player leaves a game of
/// three and the game goes on. Bob is the player who leaves: he is at 3 life,
/// and Alice's Lightning Bolt makes him lose the next time state-based actions
/// are checked (CR 704.5a). Real games.
/// </summary>
public sealed class LeavingTheGameTests
{
    private static readonly string[] Lands = Enumerable.Repeat("Mountain", 12).ToArray();

    private readonly TestGame _game = new(
        alice: new(Deck: Lands), bob: new(Life: 3, Deck: Lands), carol: new(Deck: Lands));

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;

    private async Task BobLosesAsync()
    {
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(Alice, "R");
        (await _game.CastAsync(Alice, bolt, Bob)).Should().BeTrue();
        await _game.ResolveAsync();
        Bob.HasLost.Should().BeTrue("CR 704.5a: he is at 0 life");
    }

    private async Task CastAsync(Player player, string name, string mana, params object[] targets)
    {
        var card = _game.Place(player, name, ZoneType.Hand);
        _game.AddMana(player, mana);
        (await _game.CastAsync(player, card, targets)).Should().BeTrue(
            $"{player.Name} casts {name} ({string.Join("; ", _game.Script(player).ActionsReversed)})");
        await _game.ResolveAsync();
    }

    // ── CR 800.4a: what the player owns ─────────────────────────────────────

    [Fact]
    public async Task APlayerWhoLoses_LeavesWithEveryObjectTheyOwn_AndTheGameGoesOn()
    {
        var bears = (Card)_game.Place(Bob, "Grizzly Bears");
        var owned = new List<Card>
        {
            bears,
            _game.Place(Bob, "Shock", ZoneType.Hand),
            _game.Place(Bob, "Hill Giant", ZoneType.Graveyard),
            _game.Place(Bob, "Lava Spike", ZoneType.Exile),
        };
        owned.AddRange(Bob.Zones.Library.GetCards().Cast<Card>());
        var objects = owned.Select(c => c.Ref).ToList();
        var moves = _game.Record<CardMovedEvent>();
        var lost = _game.Record<PlayerLostEvent>();

        await BobLosesAsync();

        foreach (var zone in Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None))
            Bob.Zones.GetZone(zone).GetCards().Should().BeEmpty($"CR 800.4a: nothing of Bob's is in his {zone}");
        owned.Should().OnlyContain(c => c.HasLeftTheGame && c.Zone == ZoneType.None, "each left the game");
        objects.Should().OnlyContain(o => _game.Game.TryGet(o) == null, "CR 400.7: none is an object of the game any more");
        moves.Where(m => m.ToZone == ZoneType.None).Select(m => m.Card).Should().Equal(
            new[] { bears }, "CR 603.6c: the permanent left the battlefield, and only that is announced");
        moves.Should().NotContain(m => owned.Contains(m.Card) && m.ToZone != ZoneType.None,
            "nothing of his was put anywhere: no creature of his died");

        lost.Should().ContainSingle();
        lost[0].Player.Should().BeSameAs(Bob);
        lost[0].Reason.Should().Be(LeaveReason.Lost);
        lost[0].Turn.Should().Be(1);
        Alice.HasLost.Should().BeFalse();
        Carol.HasLost.Should().BeFalse();
        var standing = _game.Game.Standing;
        standing.Winner.Should().BeNull("CR 104.2a: two players are still in the game");
        standing.Rows.Select(r => (r.Player.Name, r.Place, r.Left, r.LeftOnTurn)).Should().Equal(
            ("Alice", 1, null, null), ("Carol", 1, null, null), ("Bob", 3, LeaveReason.Lost, 1));
    }

    [Fact]
    public async Task ACreatureAnotherPlayerTookFromThem_LeavesWithItsOwner()
    {
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        await CastAsync(Alice, "Malevolent Whispers", "3R", bears);
        bears.Controller.Should().BeSameAs(Alice, "Alice has it until end of turn");

        await BobLosesAsync();

        bears.HasLeftTheGame.Should().BeTrue("CR 800.4a: Bob owns it, whoever controls it");
        _game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).Should().NotContain(bears);

        // The turn ends: the effect that gave Alice control has nothing to give back.
        await _game.PlayOnAsync(Alice, turn: 1, lastTurn: 1);

        bears.Zone.Should().Be(ZoneType.None);
        _game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).Should().NotContain(bears);
    }

    // ── CR 800.4a: what the player controls ─────────────────────────────────

    private Creature CarolsLionsUnderBobsControl()
    {
        var lions = (Creature)_game.Game.CreateCard(Carol, "Savannah Lions");
        _game.Place(Bob, lions);
        lions.Owner.Should().BeSameAs(Carol);
        lions.Controller.Should().BeSameAs(Bob);
        return lions;
    }

    [Fact]
    public async Task ACreatureTheyTookUntilEndOfTurn_GoesBackAtOnce_AndTheRestOfTheirSpellGoesOn()
    {
        _game.SetTurn(Bob, turn: 2);
        var giant = (Creature)_game.Place(Alice, "Hill Giant");
        await CastAsync(Bob, "Malevolent Whispers", "3R", giant);
        giant.Controller.Should().BeSameAs(Bob, "Bob has it until end of turn");

        await BobLosesAsync();

        giant.Zone.Should().Be(ZoneType.Battlefield);
        giant.Controller.Should().BeSameAs(Alice, "CR 800.4a: the effect that gave Bob control of it ended");
        _game.Services.Effects.EffectiveController(giant).Should().BeSameAs(Alice);
        giant.Power.Should().Be(5,
            "CR 800.4a ends only what gives the player control: \"it gets +2/+0 until end of turn\" goes on");
    }

    [Fact]
    public async Task ACreatureTheyTookForGood_GoesBackToItsOwner()
    {
        _game.SetTurn(Bob, turn: 2);
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears");
        await CastAsync(Bob, "Welcome to the Fold", "2UU", bears);
        _game.Services.Effects.EffectiveController(bears).Should().BeSameAs(Bob, "toughness 2 or less");

        await BobLosesAsync();

        bears.Zone.Should().Be(ZoneType.Battlefield);
        _game.Services.Effects.EffectiveController(bears).Should().BeSameAs(Alice,
            "CR 800.4a: the effect that gave Bob control of it ended");
        bears.Controller.Should().BeSameAs(Alice);
    }

    [Fact]
    public async Task AControlEffectOfTheirsOnTopOfAnother_Ends_AndTheOtherHasItsSayAgain()
    {
        // Alice takes Carol's Bears until end of turn, then Bob takes them
        // from her for good before that turn's cleanup (both are sorceries, so
        // the position names each caster's turn as they cast).
        var bears = (Creature)_game.Place(Carol, "Grizzly Bears");
        await CastAsync(Alice, "Malevolent Whispers", "3R", bears);
        _game.SetTurn(Bob, turn: 2);
        await CastAsync(Bob, "Welcome to the Fold", "2UU", bears);
        bears.Controller.Should().BeSameAs(Bob, "the later effect (CR 613.7)");

        await BobLosesAsync();

        bears.Controller.Should().BeSameAs(Alice, "CR 800.4a: Alice's effect is what is left");
        Alice.Zones.Battlefield.GetCards().Should().Contain(bears);

        await _game.PlayOnAsync(Bob, turn: 2, lastTurn: 2);

        bears.Controller.Should().BeSameAs(Carol, "CR 514.2: and when that one ends, they are Carol's");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task AnExchangeOfControl_Ends_ForTheSideThatGaveThemAPermanent()
    {
        // Oko's -5: Bob exchanges control of his Bears and Alice's Lions.
        _game.SetTurn(Bob, turn: 2);
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var lions = (Creature)_game.Place(Alice, "Savannah Lions");
        var oko = (Planeswalker)_game.Place(Bob, "Oko, Thief of Crowns");
        oko.AddLoyalty(1);
        var minusFive = oko.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -5);
        _game.Script(Bob).QueueTargets([bears]);
        _game.Script(Bob).QueueTargets([lions]);
        await _game.ActAsync(Bob, new PriorityAction.ActivateLoyaltyAbility(minusFive, []));
        await _game.ResolveAsync();
        lions.Controller.Should().BeSameAs(Bob);
        bears.Controller.Should().BeSameAs(Alice);

        await BobLosesAsync();

        lions.Zone.Should().Be(ZoneType.Battlefield, "CR 800.4a: the exchange gave Bob control of them, and it ended");
        lions.Controller.Should().BeSameAs(Alice);
        bears.HasLeftTheGame.Should().BeTrue("CR 800.4a: Bob owns them, though Alice controlled them");
    }

    [Fact]
    public async Task APermanentTheyControlThatAnotherPlayerOwns_IsExiled()
    {
        // Carol's card entered the battlefield under Bob's control on an
        // earlier turn ("put target creature card from a graveyard onto the
        // battlefield under your control"): no effect gives Bob control of it.
        var lions = CarolsLionsUnderBobsControl();

        await BobLosesAsync();

        lions.Zone.Should().Be(ZoneType.Exile, "CR 800.4a: what the player still controls is exiled");
        Carol.Zones.Exile.GetCards().Should().Contain(lions, "in its owner's exile");
        lions.HasLeftTheGame.Should().BeFalse("Carol owns it");
    }

    [Fact]
    public async Task AControlEffectThatEnds_ExilesTheObject_WhenItWouldGoBackToAPlayerWhoLeft()
    {
        // CR 800.4c — Carol's Savannah Lions entered under Bob's control; Alice
        // takes them until end of turn; Bob leaves.
        var lions = CarolsLionsUnderBobsControl();
        _game.SetTurn(Alice, turn: 3);
        await CastAsync(Alice, "Malevolent Whispers", "3R", lions);
        lions.Controller.Should().BeSameAs(Alice);

        await BobLosesAsync();

        lions.Zone.Should().Be(ZoneType.Battlefield, "Alice controls them: Bob's leaving does not touch them");
        lions.Controller.Should().BeSameAs(Alice);

        await _game.PlayOnAsync(Alice, turn: 3, lastTurn: 3);

        lions.Zone.Should().Be(ZoneType.Exile,
            "CR 800.4c: the effect ended and they would go back to a player who has left the game");
        Carol.Zones.Exile.GetCards().Should().Contain(lions);
    }

    // ── CR 800.4a, 800.4d: the stack and triggered abilities ────────────────

    [Fact]
    public async Task TheirSpellAndTheirTriggeredAbilityOnTheStack_NeverResolve()
    {
        // Under everything: Alice's Shock at Carol. Then Bob's Shock at Alice,
        // which triggers his Monastery Swiftspear's prowess. Then the Bolt.
        _game.SetTurn(Bob, turn: 2);
        var swiftspear = (Creature)_game.Place(Bob, "Monastery Swiftspear");
        var alicesShock = _game.Place(Alice, "Shock", ZoneType.Hand);
        _game.AddMana(Alice, "R");
        (await _game.CastAsync(Alice, alicesShock, Carol)).Should().BeTrue();
        var bobsShock = (Card)_game.Place(Bob, "Shock", ZoneType.Hand);
        _game.AddMana(Bob, "R");
        (await _game.CastAsync(Bob, bobsShock, Alice)).Should().BeTrue();
        var resolved = _game.Record<StackObjectResolvedEvent>();
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(Alice, "R");
        (await _game.CastAsync(Alice, bolt, Bob)).Should().BeTrue();
        _game.Services.Stack.GetAll().Should().Contain(o => o is ITriggeredAbility && ReferenceEquals(o.Controller, Bob),
            "prowess triggered for Bob's Shock and is on the stack");

        await _game.ResolveAsync();

        Bob.HasLost.Should().BeTrue();
        _game.Services.Stack.IsEmpty.Should().BeTrue();
        Alice.LifeTotal.Should().Be(20, "CR 800.4a: Bob's Shock left the game with him and never resolved");
        bobsShock.HasLeftTheGame.Should().BeTrue();
        swiftspear.HasLeftTheGame.Should().BeTrue();
        resolved.Should().NotContain(r => ReferenceEquals(r.StackObject.Controller, Bob),
            "CR 800.4a: his ability on the stack ceased to exist");
        Carol.LifeTotal.Should().Be(18, "Alice's Shock, under them on the stack, resolved");
    }

    [Fact]
    public async Task ASpellTheyControlOfACardAnotherPlayerOwns_IsExiled()
    {
        _game.SetTurn(Bob, turn: 2);
        // Carol's card, cast by Bob ("you may cast that card"): on the stack
        // as a spell he controls.
        var carolsCard = (Card)_game.Place(Carol, "Shock", ZoneType.Stack);
        carolsCard.ChangeController(Bob);
        var spell = new Majik.Core.Spells.Spell(carolsCard, Bob, effects: []);
        _game.Services.Stack.Push(spell);

        await BobLosesAsync();

        _game.Services.Stack.GetAll().Should().NotContain(spell);
        carolsCard.Zone.Should().Be(ZoneType.Exile, "CR 800.4a: an object he controlled and did not own is exiled");
        Carol.Zones.Exile.GetCards().Should().Contain(carolsCard);
    }

    [Fact]
    public async Task TheirDelayedTriggeredAbility_IsNeverPutOnTheStack()
    {
        // Flickerwisp: "exile another target permanent. Return that card to the
        // battlefield under its owner's control at the beginning of the next end step."
        _game.SetTurn(Bob, turn: 2);
        var giant = (Creature)_game.Place(Alice, "Hill Giant");
        var wisp = _game.Place(Bob, "Flickerwisp", ZoneType.Hand);
        _game.Script(Bob).QueueTargets([giant]);
        _game.Enter(Bob, wisp);
        await _game.ResolveAsync();
        giant.Zone.Should().Be(ZoneType.Exile, "Flickerwisp exiled it");

        await BobLosesAsync();
        await _game.BeginStepAsync(StepStateType.End);
        await _game.ResolveAsync();

        giant.Zone.Should().Be(ZoneType.Exile,
            "CR 800.4d: a triggered ability a player who has left would control is not put on the stack");
    }

    [Fact]
    public async Task TheirLeavesTheBattlefieldAbility_IsNotPutOnTheStack_WhenTheirPermanentLeavesWithThem()
    {
        // Journey to Nowhere: "When this enchantment enters, exile target
        // creature an opponent controls. When this enchantment leaves the
        // battlefield, return the exiled card to the battlefield under its
        // owner's control."
        _game.SetTurn(Bob, turn: 2);
        var giant = (Creature)_game.Place(Alice, "Hill Giant");
        await CastAsync(Bob, "Journey to Nowhere", "1W", giant);
        giant.Zone.Should().Be(ZoneType.Exile);

        await BobLosesAsync();
        await _game.ResolveAsync();

        giant.Zone.Should().Be(ZoneType.Exile,
            "CR 603.6c: the enchantment left the battlefield, but CR 800.4d: the ability Bob would control "
            + "is not put on the stack");
    }

    [Fact]
    public async Task WhatTheirPermanentExiledUntilItLeaves_ComesBack_WhenItLeavesWithThem()
    {
        // Banishing Light: "exile target nonland permanent an opponent
        // controls until this enchantment leaves the battlefield."
        _game.SetTurn(Bob, turn: 2);
        var giant = (Creature)_game.Place(Alice, "Hill Giant");
        await CastAsync(Bob, "Banishing Light", "2W", giant);
        giant.Zone.Should().Be(ZoneType.Exile);

        await BobLosesAsync();
        await _game.ResolveAsync();

        giant.Zone.Should().Be(ZoneType.Battlefield,
            "CR 603.6c, 610.3: leaving the game is leaving the battlefield, and the duration ends");
        giant.Controller.Should().BeSameAs(Alice);
    }

    // ── What was attached to, or acting on, their objects ───────────────────

    [Fact]
    public async Task WhatWasAttachedToOrActingOnTheirCreature_Ends_AndTheirAuraLeavesWithThem()
    {
        _game.SetTurn(Bob, turn: 2);
        var bobsBears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var alicesGiant = (Creature)_game.Place(Alice, "Hill Giant");
        var blade = (Permanent)_game.Place(Alice, "Bonesplitter");
        blade.AttachTo(bobsBears);
        var carolsPacifism = (Permanent)_game.Place(Carol, "Pacifism");
        carolsPacifism.AttachTo(bobsBears);
        // Madcap Skills: "Enchanted creature gets +3/+0 and has menace."
        var bobsAura = (Permanent)_game.Place(Bob, "Madcap Skills", ZoneType.Hand);
        _game.AddMana(Bob, "1R");
        (await _game.CastAsync(Bob, bobsAura, alicesGiant)).Should().BeTrue();
        await _game.ResolveAsync();
        bobsAura.AttachedTo.Should().BeSameAs(alicesGiant);
        alicesGiant.Power.Should().Be(6);
        var before = _game.Services.Effects.RegisteredEffects.ToList();
        await CastAsync(Alice, "Giant Growth", "G", bobsBears);
        bobsBears.Power.Should().Be(7, "2, +2 from Bonesplitter, +3 from Giant Growth");
        var growth = _game.Services.Effects.RegisteredEffects.Except(before).Single();
        growth.IsLive().Should().BeTrue();

        await BobLosesAsync();

        bobsBears.HasLeftTheGame.Should().BeTrue();
        growth.IsLive().Should().BeFalse("CR 400.7: the object the effect applied to is gone");
        blade.Zone.Should().Be(ZoneType.Battlefield, "an Equipment stays on the battlefield (CR 301.5c)");
        blade.AttachedTo.Should().BeNull();
        blade.IsAttachedToAnObjectThatIsGone.Should().BeFalse("CR 704.5n: state-based actions unattached it");
        carolsPacifism.Zone.Should().Be(ZoneType.Graveyard, "CR 704.5m: an Aura attached to nothing");
        Carol.Zones.Graveyard.GetCards().Should().Contain(carolsPacifism);
        bobsAura.HasLeftTheGame.Should().BeTrue("CR 800.4a: Bob owns it");
        alicesGiant.Attachments.Should().BeEmpty();
        alicesGiant.Power.Should().Be(3, "the Aura that gave it +3/+0 left the game");
    }

    // ── Combat (CR 800.4e) ──────────────────────────────────────────────────

    [Fact]
    public async Task AnAttackDeclaredAgainstThem_DealsNoCombatDamage_AndTheTurnGoesOn()
    {
        var giant = (Creature)_game.Place(Alice, "Hill Giant");
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Hand);
        _game.Place(Alice, "Mountain");
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(giant, Bob)]));
        _game.Script(Alice).QueueTargets([Bob]);
        _game.Script(Alice).QueuePriorityAt(StepStateType.DeclareAttackers, _ => new PriorityAction.CastSpell(bolt, []));
        var damage = _game.Record<CombatDamageDealtEvent>();
        var steps = _game.Record<StepStartedEvent>();

        await _game.RunTurnAsync(Alice, turn: 4);

        Bob.HasLost.Should().BeTrue("the Bolt in the declare attackers step");
        damage.Should().BeEmpty("CR 800.4e: combat damage that would be assigned to a player who left is not assigned");
        Alice.LifeTotal.Should().Be(20);
        Carol.LifeTotal.Should().Be(20, "the attack was not turned on another player");
        giant.Zone.Should().Be(ZoneType.Battlefield);
        giant.IsTapped.Should().BeTrue("it attacked");
        steps.Select(s => s.StepType).Should().ContainInOrder(
            StepStateType.DeclareAttackers, StepStateType.End, StepStateType.Cleanup);
        _game.Game.Standing.Winner.Should().BeNull();
    }

    [Fact]
    public async Task AnAttackOnAnotherPlayer_GoesOn_WhenAPlayerLeavesDuringCombat()
    {
        var giant = (Creature)_game.Place(Alice, "Hill Giant");
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Hand);
        _game.Place(Alice, "Mountain");
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(giant, Carol)]));
        _game.Script(Alice).QueueTargets([Bob]);
        _game.Script(Alice).QueuePriorityAt(StepStateType.DeclareAttackers, _ => new PriorityAction.CastSpell(bolt, []));

        await _game.RunTurnAsync(Alice, turn: 4);

        Bob.HasLost.Should().BeTrue();
        Carol.LifeTotal.Should().Be(17, "the Hill Giant attacking Carol dealt its combat damage");
    }

    // ── Turns and priority (CR 800.4j, 800.4k, 800.4m) ──────────────────────

    [Fact]
    public async Task WhenTheActivePlayerLeaves_TheTurnGoesOnWithoutAnActivePlayer()
    {
        var bolt = _game.Place(Alice, "Lightning Bolt", ZoneType.Hand);
        _game.Place(Alice, "Mountain");
        _game.Script(Alice).QueueTargets([Bob]);
        _game.Script(Alice).QueuePriorityAt(StepStateType.Upkeep, _ => new PriorityAction.CastSpell(bolt, []));
        var log = new List<GameEvent>();
        _game.Services.EventBus.Subscribe<PlayerLostEvent>(log.Add);
        _game.Services.EventBus.Subscribe<PriorityPassedEvent>(log.Add);
        _game.Services.EventBus.Subscribe<StepStartedEvent>(log.Add);
        _game.Services.EventBus.Subscribe<CardDrawnEvent>(log.Add);

        await _game.RunTurnAsync(Bob, turn: 2);

        Bob.HasLost.Should().BeTrue("the Bolt in his upkeep");
        log.OfType<PlayerLostEvent>().Single().Turn.Should().Be(2);
        var after = log.SkipWhile(e => e is not PlayerLostEvent).ToList();
        after.OfType<CardDrawnEvent>().Should().BeEmpty("CR 800.4j: there is no active player to draw");
        after.OfType<StepStartedEvent>().Select(s => s.StepType).Should().ContainInOrder(
            new[] { StepStateType.Draw, StepStateType.PreCombatMain, StepStateType.End, StepStateType.Cleanup },
            "CR 800.4j: the turn continues to its completion");
        var passed = after.OfType<PriorityPassedEvent>().Select(p => p.Player).ToList();
        passed.Should().NotContain(Bob, "a player who has left the game never has priority");
        passed.Should().Contain(Alice).And.Contain(Carol);
    }

    [Fact]
    public async Task TheirTurnsDoNotBegin_AndWhatLastedUntilTheirNextTurn_EndsWhenItWouldHaveBegun()
    {
        // Liliana, the Last Hope: "+1: Up to one target creature gets -2/-1
        // until your next turn."
        _game.SetTurn(Bob, turn: 2);
        var giant = (Creature)_game.Place(Alice, "Hill Giant");
        var liliana = _game.Place(Bob, "Liliana, the Last Hope");
        var plusOne = liliana.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1);
        _game.Script(Bob).QueueTargets([giant]);
        await _game.ActAsync(Bob, new PriorityAction.ActivateLoyaltyAbility(plusOne, []));
        await _game.ResolveAsync();
        giant.Power.Should().Be(1);

        await BobLosesAsync();

        giant.Power.Should().Be(1, "CR 800.4m: the effect goes on, though Bob and his Liliana have left");
        var turns = new List<(string Player, int Turn, int GiantsPower)>();
        _game.Services.EventBus.Subscribe<TurnStartedEvent>(t => turns.Add((t.Player.Name, t.TurnNumber, giant.Power)));

        // The rest of Bob's turn 2, then Carol's, Alice's, and where Bob's
        // would be, Carol's again.
        await _game.PlayOnAsync(Bob, turn: 2, lastTurn: 5);

        turns.Should().Equal(
            new[] { ("Carol", 3, 1), ("Alice", 4, 1), ("Carol", 5, 3) },
            "CR 800.4k: Bob's turn does not begin; CR 800.4m: what lasted until his next turn lasts until "
            + "that turn would have begun");
    }

    // ── CR 800.4b: nothing comes under the control of a player who left ─────

    [Fact]
    public async Task AfterTheyLeft_NothingComesUnderTheirControl()
    {
        var giant = (Creature)_game.Place(Alice, "Hill Giant");
        var lions = (Card)_game.Place(Carol, "Savannah Lions", ZoneType.Graveyard);
        var token = (Card)_game.Game.CreateCard(Alice, "Grizzly Bears");
        await BobLosesAsync();
        var moves = _game.Record<CardMovedEvent>();

        // "Target player gains control of ..." whose player has left.
        giant.ChangeController(Bob);
        giant.Controller.Should().BeSameAs(Alice, "CR 800.4b: it does not change to his control");

        // "... onto the battlefield under target player's control."
        _game.Services.Zones.MoveCard(lions, ZoneType.Graveyard, ZoneType.Battlefield, controller: Bob);
        lions.Zone.Should().Be(ZoneType.Graveyard, "CR 800.4b: it remains in its current zone");
        Carol.Zones.Graveyard.GetCards().Should().Contain(lions);

        // "That player creates a token."
        _game.Services.Zones.PutNewObjectOntoBattlefield(token, Bob);
        token.Zone.Should().NotBe(ZoneType.Battlefield, "CR 800.4b: no token is created");

        Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        _game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).Should().Equal(new[] { giant });
        moves.Should().BeEmpty("nothing moved");
    }

    // ── Conceding (CR 104.3a) ───────────────────────────────────────────────

    [Fact]
    public async Task APlayerWhoConcedes_LeavesTheNextTimeTheGameChecksItsState()
    {
        var bears = (Card)_game.Place(Carol, "Grizzly Bears");
        var lost = _game.Record<PlayerLostEvent>();

        var conceded = _game.Game.ConcedeWhenNextChecked(Carol);
        Carol.HasLost.Should().BeFalse("the game takes it up between two actions");
        await _game.ResolveAsync();

        conceded.IsCompletedSuccessfully.Should().BeTrue();
        Carol.HasLost.Should().BeTrue();
        bears.HasLeftTheGame.Should().BeTrue("CR 104.3a, 800.4a: a concession is the same leaving");
        lost.Single().Reason.Should().Be(LeaveReason.Conceded);
        _game.Game.Standing.Winner.Should().BeNull("Alice and Bob play on");

        await BobLosesAsync();

        var standing = _game.Game.Standing;
        standing.Winner.Should().BeSameAs(Alice, "CR 104.2a: every other player has left");
        standing.Rows.Select(r => (r.Player.Name, r.Place, r.Left)).Should().Equal(
            ("Alice", 1, null), ("Bob", 2, LeaveReason.Lost), ("Carol", 3, LeaveReason.Conceded));
    }
}

/// <summary>#4778 — four seats: the standing, and a game played to a winner.</summary>
public sealed class LeavingTheGameAtFourSeatsTests
{
    private static string[] Mountains(int count) => Enumerable.Repeat("Mountain", count).ToArray();

    [Fact]
    public void PlayersWhoLeaveAtTheSameTime_ShareAPlace()
    {
        var game = new TestGame(carol: new(), dave: new());
        var (alice, bob, carol, dave) = (game.Alice, game.Bob, game.Carol, game.Players[3]);
        bob.PoisonCounters = 10;
        carol.PoisonCounters = 10;

        game.CheckStateBasedActions().Should().BeTrue("CR 704.5c: both have ten poison counters");

        var standing = game.Game.Standing;
        standing.Winner.Should().BeNull();
        standing.Rows.Select(r => (r.Player.Name, r.Place)).Should().Equal(
            ("Alice", 1), ("Dave", 1), ("Bob", 3), ("Carol", 3));
        game.Game.Departures.Select(d => d.Order).Should().Equal(new[] { 1, 1 }, "they left at the same time");

        game.Game.Leave(dave, LeaveReason.Conceded);

        standing = game.Game.Standing;
        standing.Winner.Should().BeSameAs(alice);
        standing.Rows.Select(r => (r.Player.Name, r.Place, r.Left)).Should().Equal(
            ("Alice", 1, null), ("Dave", 2, LeaveReason.Conceded), ("Bob", 3, LeaveReason.Lost), ("Carol", 3, LeaveReason.Lost));
    }

    [Fact]
    public async Task FourPlayers_PlayOnAsEachLeaves_ToAWinner_AndTheStandingIsInOrder()
    {
        // Nobody acts: a player loses when they must draw from an empty library
        // (CR 704.5b). Bob has seven cards, so his first draw (turn 2) is from
        // nothing; Carol has one more and Dave two.
        var game = new TestGame(
            alice: new(Deck: Mountains(20)), bob: new(Deck: Mountains(7)),
            carol: new(Deck: Mountains(8)), dave: new(Deck: Mountains(9)));
        var (alice, bob, carol, dave) = (game.Alice, game.Bob, game.Carol, game.Players[3]);
        var turns = game.Record<TurnStartedEvent>();
        var lost = game.Record<PlayerLostEvent>();

        var result = await game.PlayFromStartAsync(alice, turns: 30);

        turns.Select(t => (t.Player.Name, t.TurnNumber)).Should().Equal(
            new[]
            {
                ("Alice", 1), ("Bob", 2), ("Carol", 3), ("Dave", 4),
                ("Alice", 5), ("Carol", 6), ("Dave", 7),
                ("Alice", 8), ("Dave", 9),
            },
            "CR 800.4k: the turn of a player who has left does not begin, and it is no turn");
        lost.Select(l => (l.Player.Name, l.Turn)).Should().Equal(("Bob", 2), ("Carol", 6), ("Dave", 9));
        result.Winner.Should().BeSameAs(alice, "CR 104.2a");
        result.Standing.Winner.Should().BeSameAs(alice);
        result.Standing.Rows.Select(r => (r.Player.Name, r.Place, r.Left, r.LeftOnTurn)).Should().Equal(
            ("Alice", 1, null, null), ("Dave", 2, LeaveReason.Lost, 9),
            ("Carol", 3, LeaveReason.Lost, 6), ("Bob", 4, LeaveReason.Lost, 2));
        foreach (var gone in new[] { bob, carol })
        {
            game.Players.SelectMany(p => InGame(p)).Should().NotContain(c => ReferenceEquals(c.Owner, gone),
                $"CR 800.4a: nothing {gone.Name} owns is in the game");
        }
        InGame(dave).Should().NotBeEmpty("the game was over as Dave left it (CR 104.2a): nothing more happened");
    }

    private static IEnumerable<ICard> InGame(Player player) =>
        new[] { ZoneType.Library, ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Stack, ZoneType.Command }
            .SelectMany(zone => player.Zones.GetZone(zone).GetCards());
}

/// <summary>#4778 — in a two-player game nothing observable changes.</summary>
public sealed class LeavingATwoPlayerGameTests
{
    [Fact]
    public async Task TheGameIsOverAtOnce_AndNothingLeavesIt()
    {
        var game = new TestGame(bob: new(Life: 3, Deck: Enumerable.Repeat("Mountain", 12).ToArray()));
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Card)game.Place(bob, "Grizzly Bears");
        var bolt = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(alice, "R");
        var moves = game.Record<CardMovedEvent>();
        var lost = game.Record<PlayerLostEvent>();

        (await game.CastAsync(alice, bolt, bob)).Should().BeTrue();
        await game.ResolveAsync();

        bob.HasLost.Should().BeTrue();
        lost.Should().ContainSingle().Which.Player.Should().BeSameAs(bob);
        bears.Zone.Should().Be(ZoneType.Battlefield, "CR 104.2a: the game ended; there is no game for it to leave");
        bears.HasLeftTheGame.Should().BeFalse();
        bob.Zones.Library.GetCards().Should().HaveCount(12);
        moves.Should().OnlyContain(m => ReferenceEquals(m.Card, bolt), "only the Bolt moved");
        var standing = game.Game.Standing;
        standing.Winner.Should().BeSameAs(alice);
        standing.Rows.Select(r => (r.Player.Name, r.Place, r.Left, r.LeftOnTurn)).Should().Equal(
            ("Alice", 1, null, null), ("Bob", 2, LeaveReason.Lost, 1));
    }
}
