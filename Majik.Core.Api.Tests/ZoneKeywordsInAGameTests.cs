using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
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
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4863 — the keyword abilities of a card in its owner's hand or graveyard
/// (CR 113.6, 602.2), in real games: cycling and typecycling (CR 702.29),
/// transmute (CR 702.53), reinforce (CR 702.77), unearth (CR 702.84), scavenge
/// (CR 702.97), embalm (CR 702.128) and eternalize (CR 702.129). Each is built
/// from the keyword line (<see cref="ZoneKeywords"/>), offered from its zone
/// only and at its timing only, refused anywhere else, and does what its rule
/// says. The cards here have no definition: the keyword line is all there is.
/// </summary>
public sealed class ZoneKeywordsInAGameTests
{
    private static TestGame NewGame() => new(
        alice: new(Deck: ["Swamp", "Island", "Mountain", "Plains"]),
        bob: new(Deck: ["Swamp", "Swamp"]));

    private static ActivatedAbility Ability(ICard card, string keyword) =>
        ZoneKeywords.AbilityOf(card, keyword) ?? throw new InvalidOperationException($"{card.Name} has no {keyword} ability");

    /// <summary>Whether <paramref name="player"/> is offered the
    /// <paramref name="keyword"/> ability of <paramref name="card"/> now: in
    /// the list a client is given, and in the bot's, which must agree.</summary>
    private static bool Offered(TestGame game, Player player, ICard card, string keyword)
    {
        var ability = Ability(card, keyword);
        var ctx = game.Context(player);
        var listed = PriorityLegalActions.Build(ctx).ActivatableAbilities
            .Any(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == ability.Id);
        var bots = OfferedPriorityActions.For(ctx).OfType<PriorityAction.ActivateAbility>()
            .Any(a => a.Ability.Id == ability.Id);
        bots.Should().Be(listed, "the bot's list is the offered list");
        return listed;
    }

    private static int PlusOneCounters(Permanent permanent) => permanent.Counters.Count(CounterType.PlusOnePlusOne);

    // ── CR 113.6, 602.5d: the zone and the timing ───────────────────────────

    /// <summary>A keyword, a card with no other text that prints it, its cost
    /// in mana, and the zone it does not work from.</summary>
    public static TheoryData<string, string, string, ZoneType, ZoneType> ZoneCases() => new()
    {
        { ZoneKeywords.Unearth, "Dregscape Zombie", "B", ZoneType.Graveyard, ZoneType.Hand },
        { ZoneKeywords.Embalm, "Tah-Crop Skirmisher", "3U", ZoneType.Graveyard, ZoneType.Hand },
        { ZoneKeywords.Eternalize, "Proven Combatant", "4UU", ZoneType.Graveyard, ZoneType.Hand },
        { ZoneKeywords.Scavenge, "Deadbridge Goliath", "4GG", ZoneType.Graveyard, ZoneType.Hand },
        { ZoneKeywords.Reinforce, "Mosquito Guard", "1W", ZoneType.Hand, ZoneType.Graveyard },
        { ZoneKeywords.Transmute, "Dimir Infiltrator", "1UB", ZoneType.Hand, ZoneType.Graveyard },
        { ZoneKeywords.Cycling, "Yoked Plowbeast", "2", ZoneType.Hand, ZoneType.Graveyard },
        { "Mountaincycling", "Valley Rannet", "2", ZoneType.Hand, ZoneType.Graveyard },
    };

    [Theory]
    [MemberData(nameof(ZoneCases))]
    public async Task TheAbility_IsOfferedAndActivated_OnlyFromItsZone(
        string keyword, string name, string mana, ZoneType zone, ZoneType wrongZone)
    {
        using var game = NewGame();
        var alice = game.Alice;
        game.Place(alice, "Grizzly Bears");
        var there = game.Place(alice, name, zone);
        var elsewhere = game.Place(alice, name, wrongZone);
        var onTheBattlefield = game.Place(alice, name);
        var exiled = game.Place(alice, name, ZoneType.Exile);
        var theirs = game.Place(game.Bob, name, zone);
        game.AddMana(alice, mana);

        var family = ZoneKeywords.Family(keyword)!;
        ActivationZone.Of(Ability(there, keyword)).Should().Be(family.Zone);
        family.Zone.Should().Be(zone);
        Ability(there, keyword).IsSorcerySpeed.Should().Be(family.SorcerySpeed);

        Offered(game, alice, there, keyword).Should().BeTrue($"{keyword} works from the {zone} (CR 113.6)");
        foreach (var other in new[] { elsewhere, onTheBattlefield, exiled })
        {
            Offered(game, alice, other, keyword).Should().BeFalse($"{keyword} does not work from the {other.Zone} (CR 113.6)");
            (await game.ActivateAsync(alice, Ability(other, keyword), game.Alice.Zones.Battlefield.GetCards().First()))
                .Should().BeFalse($"an activation from the {other.Zone} is refused");
        }
        // CR 602.2 — only the card's owner activates it there.
        PriorityLegalActions.Build(game.Context(alice)).ActivatableAbilities
            .Should().NotContain(a => a.PermanentInstanceId == theirs.InstanceId);
        (await game.ActivateAsync(alice, Ability(theirs, keyword))).Should().BeFalse("it is another player's card");

        game.Services.Stack.Count.Should().Be(0, "no refused activation went on the stack");
        alice.ManaPool.Total.Should().Be(ManaCost.Parse(mana).TotalValue, "a refused activation pays nothing (CR 732.1)");
        there.Zone.Should().Be(zone);
    }

    [Theory]
    [MemberData(nameof(ZoneCases))]
    public async Task TheAbility_KeepsItsTiming(string keyword, string name, string mana, ZoneType zone, ZoneType wrongZone)
    {
        _ = wrongZone;
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        game.Place(alice, "Grizzly Bears");
        var card = game.Place(alice, name, zone);
        game.AddMana(alice, mana);
        var sorcerySpeed = ZoneKeywords.Family(keyword)!.SorcerySpeed;

        // CR 602.5d — "Activate only as a sorcery": the player's own main
        // phase, with an empty stack. The others whenever the player has priority.
        game.SetTurn(alice, StepStateType.Upkeep);
        Offered(game, alice, card, keyword).Should().Be(!sorcerySpeed, "the upkeep is not a main phase");
        game.SetTurn(bob);
        Offered(game, alice, card, keyword).Should().Be(!sorcerySpeed, "it is another player's turn");
        game.SetTurn(alice);
        var bolt = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(alice, "R");
        (await game.CastAsync(alice, bolt, bob)).Should().BeTrue();
        Offered(game, alice, card, keyword).Should().Be(!sorcerySpeed, "the stack is not empty");
        await game.ResolveAsync();
        Offered(game, alice, card, keyword).Should().BeTrue("the player's main phase with an empty stack");

        if (!sorcerySpeed) return;
        game.SetTurn(bob);
        (await game.ActivateAsync(alice, Ability(card, keyword), alice.Zones.Battlefield.GetCards().First()))
            .Should().BeFalse("an activation at the wrong time is refused, not only left off the list");
        game.Services.Stack.Count.Should().Be(0);
        card.Zone.Should().Be(zone);
    }

    // ── unearth, CR 702.84a ─────────────────────────────────────────────────

    [Fact]
    [ProvesKeywordMechanism(KeywordEnforcement.ZoneAbility, "Dregscape Zombie", "Unearth")]
    public async Task Unearth_ReturnsTheCardWithHaste_AndExilesItAtTheNextEndStep()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var zombie = (Creature)game.Place(alice, "Dregscape Zombie", ZoneType.Graveyard);
        game.Place(alice, "Swamp");
        var script = game.Script(alice);
        var seen = (OnTheStack: ZoneType.None, AfterCombat: ZoneType.None, Haste: false);
        script.QueuePriorityAt(StepStateType.PreCombatMain, _ => new PriorityAction.ActivateAbility(Ability(zombie, "Unearth"), []));
        script.QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            // CR 602.2a — the card stays in the graveyard while the ability is on the stack.
            if (game.Services.Stack.Count > 0) seen.OnTheStack = zombie.Zone;
            return PriorityAction.Pass;
        });
        script.QueueAttackers(new CombatPlan([new AttackerDeclaration(zombie, bob)]));
        script.QueuePriorityAt(StepStateType.PostCombatMain, _ =>
        {
            seen.AfterCombat = zombie.Zone;
            seen.Haste = Majik.Core.Combat.CombatAbilities.HasHaste(zombie);
            return PriorityAction.Pass;
        });

        await game.RunTurnAsync(alice);

        seen.OnTheStack.Should().Be(ZoneType.Graveyard);
        seen.AfterCombat.Should().Be(ZoneType.Battlefield, "unearth returns it to the battlefield");
        seen.Haste.Should().BeTrue("it gains haste");
        bob.LifeTotal.Should().Be(18, "it attacked the turn it returned");
        zombie.Zone.Should().Be(ZoneType.Exile, "it is exiled at the beginning of the next end step");
        alice.Zones.Exile.GetCards().Should().Contain(zombie);
    }

    [Theory]
    [InlineData(ZoneType.Graveyard)]
    [InlineData(ZoneType.Hand)]
    [InlineData(ZoneType.Library)]
    public async Task Unearth_ExilesTheCardInstead_WhereverItWouldGo(ZoneType destination)
    {
        using var game = NewGame();
        var alice = game.Alice;
        var zombie = (Creature)game.Place(alice, "Dregscape Zombie", ZoneType.Graveyard);
        game.AddMana(alice, "B");
        (await game.ActivateAsync(alice, Ability(zombie, "Unearth"))).Should().BeTrue();
        await game.ResolveAsync();
        zombie.Zone.Should().Be(ZoneType.Battlefield);

        if (destination == ZoneType.Graveyard)
        {
            // Destroyed by damage: a state-based action (CR 704.5g).
            var bolt = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
            game.AddMana(alice, "R");
            (await game.CastAsync(alice, bolt, zombie)).Should().BeTrue();
            await game.ResolveAsync();
        }
        else
        {
            game.Services.Zones.MoveCard(zombie, ZoneType.Battlefield, destination, alice);
        }

        zombie.Zone.Should().Be(ZoneType.Exile, "if it would leave the battlefield, it is exiled instead of going anywhere else");
        alice.Zones.GetZone(destination).GetCards().Should().NotContain(zombie);
    }

    // CR 400.7 — exiled and returned, it is a new object: no haste, no exile
    // at the end step, and it goes to the graveyard like any other creature.
    [Fact]
    public async Task Unearth_NoLongerAppliesToTheCard_OnceItHasLeftAndComeBack()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var zombie = (Creature)game.Place(alice, "Dregscape Zombie", ZoneType.Graveyard);
        game.AddMana(alice, "B");
        (await game.ActivateAsync(alice, Ability(zombie, "Unearth"))).Should().BeTrue();
        await game.ResolveAsync();

        game.Services.Zones.MoveCard(zombie, ZoneType.Battlefield, ZoneType.Exile, alice);
        game.Services.Zones.MoveCard(zombie, ZoneType.Exile, ZoneType.Battlefield, alice);
        Majik.Core.Combat.CombatAbilities.HasHaste(zombie).Should().BeFalse("the haste was the unearthed object's");
        await game.BeginStepAsync(StepStateType.End);
        zombie.Zone.Should().Be(ZoneType.Battlefield, "the delayed trigger exiles the unearthed object only");

        game.Services.Zones.MoveCard(zombie, ZoneType.Battlefield, ZoneType.Graveyard, alice);
        zombie.Zone.Should().Be(ZoneType.Graveyard);
    }

    // CR 400.7 — the card left the graveyard while the ability was on the stack.
    [Fact]
    public async Task Unearth_DoesNothing_WhenTheCardLeftTheGraveyardInResponse()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var zombie = (Creature)game.Place(alice, "Dregscape Zombie", ZoneType.Graveyard);
        game.AddMana(alice, "B");
        (await game.ActivateAsync(alice, Ability(zombie, "Unearth"))).Should().BeTrue();

        game.Services.Zones.MoveCard(zombie, ZoneType.Graveyard, ZoneType.Exile, alice);
        game.Services.Zones.MoveCard(zombie, ZoneType.Exile, ZoneType.Graveyard, alice);
        await game.ResolveAsync();

        zombie.Zone.Should().Be(ZoneType.Graveyard, "the card in the graveyard is a new object");
        alice.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    // The unearthed creature stays if the delayed trigger never resolves; here
    // the next turn's end step has nothing left to exile and the haste holds.
    [Fact]
    public async Task Unearth_TheHasteLastsWhileItIsThatObject()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var zombie = (Creature)game.Place(alice, "Dregscape Zombie", ZoneType.Graveyard);
        game.AddMana(alice, "B");
        (await game.ActivateAsync(alice, Ability(zombie, "Unearth"))).Should().BeTrue();
        await game.ResolveAsync();

        await game.BeginStepAsync(StepStateType.PostCombatMain);

        zombie.Zone.Should().Be(ZoneType.Battlefield);
        Majik.Core.Combat.CombatAbilities.HasHaste(zombie).Should().BeTrue("the haste has no duration (CR 611.2a)");
    }

    // ── embalm and eternalize, CR 702.128a, 702.129a ────────────────────────

    [Fact]
    [ProvesKeywordMechanism(KeywordEnforcement.ZoneAbility, "Anointer Priest", "Embalm")]
    public async Task Embalm_ExilesTheCard_AndCreatesAWhiteZombieCopyWithNoManaCost()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var priest = (Creature)game.Place(alice, "Anointer Priest", ZoneType.Graveyard);
        game.AddMana(alice, "3W");
        var life = alice.LifeTotal;

        (await game.ActivateAsync(alice, Ability(priest, "Embalm"))).Should().BeTrue();
        priest.Zone.Should().Be(ZoneType.Exile, "exiling the card is a cost (CR 702.128a)");
        alice.Zones.Battlefield.GetCards().Should().BeEmpty("the token is created when the ability resolves");
        await game.ResolveAsync();

        var token = alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().ContainSingle().Which;
        token.IsToken.Should().BeTrue();
        token.Name.Should().Be("Anointer Priest");
        token.Should().NotBeSameAs(priest);
        (token.Owner, token.Controller).Should().Be((alice, alice));
        CardColors.GetColors(token).Should().Equal(ManaColor.White);
        token.ManaCost.Should().BeEmpty("it has no mana cost");
        CurrentTypes.Subtypes(token).Should().BeEquivalentTo([CardSubtype.Human, CardSubtype.Cleric, CardSubtype.Zombie],
            "it is a Zombie in addition to its other types");
        (token.GetPower(), token.GetToughness()).Should().Be((1, 3));
        // CR 707.2 — the copy has the card's abilities: "Whenever a creature
        // token you control enters, you gain 1 life" sees the token itself.
        alice.LifeTotal.Should().Be(life + 1, "the token has Anointer Priest's ability");
        ZoneKeywords.AbilityOf(token, "Embalm").Should().NotBeNull("embalm is one of the card's abilities too");
        priest.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    [ProvesKeywordMechanism(KeywordEnforcement.ZoneAbility, "Proven Combatant", "Eternalize")]
    public async Task Eternalize_CreatesABlackFourFourZombieCopy()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var combatant = (Creature)game.Place(alice, "Proven Combatant", ZoneType.Graveyard);
        game.AddMana(alice, "4UU");

        (await game.ActivateAsync(alice, Ability(combatant, "Eternalize"))).Should().BeTrue();
        await game.ResolveAsync();

        combatant.Zone.Should().Be(ZoneType.Exile);
        var token = alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().ContainSingle().Which;
        token.IsToken.Should().BeTrue();
        token.Name.Should().Be("Proven Combatant");
        CardColors.GetColors(token).Should().Equal(ManaColor.Black);
        token.ManaCost.Should().BeEmpty();
        (token.GetPower(), token.GetToughness()).Should().Be((4, 4), "the printed 1/1 is replaced (CR 702.129a)");
        CurrentTypes.Subtypes(token).Should().BeEquivalentTo([CardSubtype.Human, CardSubtype.Warrior, CardSubtype.Zombie]);
    }

    // "Eternalize—{2}{W}{W}, Discard a card.": both parts are paid (CR 601.2h).
    [Fact]
    public async Task Eternalize_WithADiscardInItsCost_DiscardsACard()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var champion = (Creature)game.Place(alice, "Sunscourge Champion", ZoneType.Graveyard);
        game.AddMana(alice, "2WW");

        Offered(game, alice, champion, "Eternalize").Should().BeFalse("there is no card to discard");
        var fodder = game.Place(alice, "Swamp", ZoneType.Hand);
        Offered(game, alice, champion, "Eternalize").Should().BeTrue();
        game.Script(alice).QueueFromHand(fodder);
        (await game.ActivateAsync(alice, Ability(champion, "Eternalize"))).Should().BeTrue();
        await game.ResolveAsync();

        fodder.Zone.Should().Be(ZoneType.Graveyard, "the discard is part of the cost");
        champion.Zone.Should().Be(ZoneType.Exile);
        var token = alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().ContainSingle().Which;
        (token.IsToken, token.GetPower(), token.GetToughness()).Should().Be((true, 4, 4));
    }

    // ── scavenge, CR 702.97a ────────────────────────────────────────────────

    [Theory]
    [InlineData("Deadbridge Goliath", "4GG", 5)]
    [InlineData("Slitherhead", "", 1)]
    [ProvesKeywordMechanism(KeywordEnforcement.ZoneAbility, "Deadbridge Goliath", "Scavenge")]
    public async Task Scavenge_ExilesTheCard_AndPutsItsPowerInCountersOnTheTarget(string name, string mana, int power)
    {
        using var game = NewGame();
        var alice = game.Alice;
        var bears = (Creature)game.Place(alice, "Grizzly Bears");
        var other = (Creature)game.Place(game.Bob, "Grizzly Bears");
        var card = game.Place(alice, name, ZoneType.Graveyard);
        if (mana.Length > 0) game.AddMana(alice, mana);

        (await game.ActivateAsync(alice, Ability(card, "Scavenge"), bears)).Should().BeTrue();
        card.Zone.Should().Be(ZoneType.Exile, "exiling the card is a cost");
        PlusOneCounters(bears).Should().Be(0);
        await game.ResolveAsync();

        PlusOneCounters(bears).Should().Be(power, "the counters equal the exiled card's power");
        PlusOneCounters(other).Should().Be(0);
        alice.ManaPool.Total.Should().Be(0);
    }

    // ── reinforce, CR 702.77a ───────────────────────────────────────────────

    [Fact]
    [ProvesKeywordMechanism(KeywordEnforcement.ZoneAbility, "Mosquito Guard", "Reinforce")]
    public async Task Reinforce_DiscardsTheCard_AndPutsNCountersOnTheTarget_AtInstantSpeed()
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Creature)game.Place(bob, "Grizzly Bears");
        var guard = game.Place(alice, "Mosquito Guard", ZoneType.Hand);
        game.AddMana(alice, "1W");
        game.SetTurn(bob, StepStateType.Upkeep);

        (await game.ActivateAsync(alice, Ability(guard, "Reinforce"), bears)).Should().BeTrue("reinforce has no timing restriction");
        guard.Zone.Should().Be(ZoneType.Graveyard, "discarding the card is a cost");
        await game.ResolveAsync();

        PlusOneCounters(bears).Should().Be(1);
    }

    [Fact]
    public async Task ReinforceX_PutsXCounters_ForTheXPaid()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var bears = (Creature)game.Place(alice, "Grizzly Bears");
        var swell = game.Place(alice, "Swell of Courage", ZoneType.Hand);
        game.AddMana(alice, "3WW");
        game.Script(alice).QueueX(3);

        (await game.ActivateAsync(alice, Ability(swell, "Reinforce"), bears)).Should().BeTrue();
        await game.ResolveAsync();

        PlusOneCounters(bears).Should().Be(3, "X is the X of the cost (CR 107.3a)");
        alice.ManaPool.Total.Should().Be(0, "{X}{W}{W} with X = 3 is five mana");
        swell.Zone.Should().Be(ZoneType.Graveyard);
    }

    // ── transmute, CR 702.53a ───────────────────────────────────────────────

    [Theory]
    [InlineData("Dimir Infiltrator", "1UB", "Grizzly Bears")] // a creature, mana value 2
    [InlineData("Dizzy Spell", "1UU", "Llanowar Elves")]      // an instant, mana value 1
    [ProvesKeywordMechanism(KeywordEnforcement.ZoneAbility, "Dimir Infiltrator", "Transmute")]
    public async Task Transmute_DiscardsTheCard_AndFindsACardWithTheSameManaValue(string name, string mana, string found)
    {
        using var game = new TestGame(
            alice: new(Deck: ["Swamp", "Hill Giant", "Grizzly Bears", "Island", "Llanowar Elves", "Memnite"]),
            bob: new(Deck: ["Swamp"]));
        var alice = game.Alice;
        var card = game.Place(alice, name, ZoneType.Hand);
        game.AddMana(alice, mana);
        var revealed = game.Record<CardRevealedEvent>();

        (await game.ActivateAsync(alice, Ability(card, "Transmute"))).Should().BeTrue();
        card.Zone.Should().Be(ZoneType.Graveyard, "discarding the card is a cost");
        await game.ResolveAsync();

        alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Name.Should().Be(found,
            "the only card in the library with the same mana value");
        revealed.Should().ContainSingle().Which.Card.Name.Should().Be(found);
        alice.Zones.Library.GetCards().Select(c => c.Name).Should().BeEquivalentTo(
            new[] { "Swamp", "Hill Giant", "Grizzly Bears", "Island", "Llanowar Elves", "Memnite" }.Where(n => n != found));
    }

    // ── cycling and typecycling, CR 702.29 ──────────────────────────────────

    // A spell built from its text alone has its printed cycling (Wander in
    // Death was listed as unimplemented for it).
    [Theory]
    [InlineData("Wander in Death", "2")]
    [InlineData("Yoked Plowbeast", "2")]
    public async Task Cycling_OnACardWithNoDefinition_DiscardsItAndDrawsACard(string name, string mana)
    {
        using var game = NewGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var card = game.Place(alice, name, ZoneType.Hand);
        var top = alice.Zones.Library.GetCards().First();
        game.AddMana(alice, mana);
        var cycled = game.Record<CardCycledEvent>();
        game.SetTurn(bob, StepStateType.Upkeep);

        (await game.ActivateAsync(alice, Ability(card, "Cycling"))).Should().BeTrue("cycling has no timing restriction");
        card.Zone.Should().Be(ZoneType.Graveyard);
        cycled.Should().ContainSingle("paying the cost is cycling the card (CR 702.29c)");
        await game.ResolveAsync();

        alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Should().BeSameAs(top);
        alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task Cycling_ForLife_PaysTheLife()
    {
        using var game = NewGame();
        var alice = game.Alice;
        var wraith = game.Place(alice, "Street Wraith", ZoneType.Hand);

        wraith.Abilities.OfType<ActivatedAbility>().Count(a => a.KeywordName == "Cycling").Should().Be(1,
            "a card whose definition builds its cycling gets no second one from the binder");
        (await game.ActivateAsync(alice, Ability(wraith, "Cycling"))).Should().BeTrue();
        await game.ResolveAsync();

        alice.LifeTotal.Should().Be(18);
        alice.Zones.Hand.GetCards().Should().ContainSingle();
    }

    [Theory]
    [InlineData("Valley Rannet", "Mountaincycling", "Mountain")]
    [InlineData("Sojourner's Companion", "Artifact landcycling", "Darksteel Citadel")]
    [InlineData("Step Through", "Wizardcycling", "Vedalken Aethermage")]
    public async Task Typecycling_FindsACardOfThatType_RevealsIt_AndShuffles(string name, string keyword, string found)
    {
        using var game = new TestGame(
            alice: new(Deck: ["Swamp", "Ornithopter", "Grizzly Bears", found, "Island"]),
            bob: new(Deck: ["Swamp"]));
        var alice = game.Alice;
        var card = game.Place(alice, name, ZoneType.Hand);
        game.AddMana(alice, "2");
        var revealed = game.Record<CardRevealedEvent>();
        var cycled = game.Record<CardCycledEvent>();

        Ability(card, keyword).Costs.OfType<Majik.Core.Costs.DiscardSelfCost>().Should().ContainSingle(c => c.Cycling,
            "a typecycling ability is a cycling ability (CR 702.29e)");
        (await game.ActivateAsync(alice, Ability(card, keyword))).Should().BeTrue();
        await game.ResolveAsync();

        cycled.Should().ContainSingle();
        alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Name.Should().Be(found);
        revealed.Should().ContainSingle().Which.Card.Name.Should().Be(found);
        alice.Zones.Library.GetCards().Should().HaveCount(4);
    }

    // Two typecycling keywords on one line are two abilities.
    [Fact]
    public void TwoTypecyclingKeywordsOnOneLine_AreTwoAbilities()
    {
        using var game = NewGame();
        var rannet = game.Place(game.Alice, "Valley Rannet", ZoneType.Hand);

        rannet.Abilities.OfType<ActivatedAbility>().Select(a => a.KeywordName)
            .Should().BeEquivalentTo(["Mountaincycling", "Forestcycling"]);
    }

    // ── the offered list is what a command is checked against (#4947) ───────

    private static AbilityRefDto? Listed(PromptDto prompt, ICard card) =>
        prompt.LegalActions?.ActivatableAbilities.FirstOrDefault(a => a.PermanentInstanceId == card.InstanceId);

    [Fact]
    public async Task ThroughTheFacade_UnearthIsOfferedFromTheGraveyard_AndACommandForTheCardInHandIsRefused()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dregscape Zombie"], Graveyard: ["Dregscape Zombie"], Battlefield: ["Swamp", "Swamp"]),
            new Seat());
        var inGraveyard = t.In(t.Alice, ZoneType.Graveyard, "Dregscape Zombie");
        var inHand = t.In(t.Alice, ZoneType.Hand, "Dregscape Zombie");
        var listed = (Graveyard: false, Hand: true);
        var afterTheRefusal = ZoneType.None;
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step++)
            {
                case 0:
                    listed = (Listed(p, inGraveyard) is not null, Listed(p, inHand) is not null);
                    // A command for the card in hand: its unearth is not on the list.
                    return new ActivateAbilityCommand(inHand.InstanceId, Ability(inHand, "Unearth").Id);
                case 1:
                    afterTheRefusal = inHand.Zone;
                    return Listed(p, inGraveyard) is { } unearth
                        ? new ActivateAbilityCommand(inGraveyard.InstanceId, unearth.AbilityId)
                        : null;
                default:
                    return null;
            }
        });

        listed.Should().Be((true, false), "unearth is listed for the card in the graveyard only");
        afterTheRefusal.Should().Be(ZoneType.Hand);
        t.Problems.Should().ContainSingle("the command for the card in hand is refused (#4947)")
            .Which.Should().Contain("Dregscape Zombie");
        inGraveyard.Zone.Should().Be(ZoneType.Exile, "unearthed from the graveyard, then exiled at the end step");
        inHand.Zone.Should().Be(ZoneType.Hand);
    }
}
