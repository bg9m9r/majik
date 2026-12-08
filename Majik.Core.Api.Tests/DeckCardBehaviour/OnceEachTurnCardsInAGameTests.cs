using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5110, #5106 — the cards whose "activate only once each turn" (CR 602.5b;
/// boast, CR 702.142a) was a lock of their own. Each in a game: refused a
/// second time in a turn, also while the first is still on the stack; allowed
/// in a later turn; allowed again to the new object a zone change makes
/// (CR 400.7).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class OnceEachTurnCardsInAGameTests
{
    [Theory]
    [InlineData("Blazing Rootwalla")]
    [InlineData("Hired Claw")]
    [InlineData("Quirion Ranger")]
    [InlineData("Steel Hellkite")]
    [InlineData("Three Tree Mascot")]
    [InlineData("Usher of the Fallen")]
    [InlineData("Wall of Roots")]
    [InlineData("Wirewood Symbiote")]
    public async Task OnceEachTurn_PerObject(string name)
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var card = game.Place(alice, name);
        for (var i = 0; i < 4; i++)
        {
            game.Place(alice, "Forest");
            game.Place(alice, "Llanowar Elves");
        }
        var bears = game.Place(alice, "Grizzly Bears");
        game.SetTurn(alice);

        Meet(game, card);
        (await Activate(game, card, bears)).Should().BeTrue("the first activation of the turn");
        (await Activate(game, card, bears)).Should().BeFalse("once each turn, also while it is on the stack");
        await game.ResolveAsync();
        (await Activate(game, card, bears)).Should().BeFalse("once each turn, after it resolved");

        game.SetTurn(alice, turn: 3);
        Meet(game, card);
        (await Activate(game, card, bears)).Should().BeTrue("a later turn");
        await game.ResolveAsync();

        Bounce(game, card);
        Meet(game, card);
        (await Activate(game, card, bears)).Should().BeTrue("a new object has not activated it (CR 400.7)");
        await game.ResolveAsync();
        (await Activate(game, card, bears)).Should().BeFalse("and it too may only once");
    }

    [Fact]
    public async Task ThreeTreeMascot_TheOneUseIsSharedByEveryColor()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var mascot = game.Place(alice, "Three Tree Mascot");
        game.SetTurn(alice);
        game.AddMana(alice, "2");
        var colors = mascot.Abilities.OfType<ManaAbility>().ToList();
        colors.Should().HaveCount(5);

        (await ActivateMana(game, mascot, colors[0])).Should().BeTrue();

        foreach (var other in colors)
        {
            (await ActivateMana(game, mascot, other)).Should().BeFalse();
        }
    }

    [Fact]
    public async Task Boast_OnlyAfterTheCreatureAttackedThisTurn()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var usher = (Permanent)game.Place(alice, "Usher of the Fallen");
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        game.SetTurn(alice, StepStateType.DeclareAttackers);

        game.AddMana(alice, "1W");
        (await Boast(game, usher)).Should().BeFalse("it has not attacked");
        LiveAttack.Declare(alice, bob, bears);
        (await Boast(game, usher)).Should().BeFalse("another creature attacking is not this one");
        LiveAttack.Declare(alice, bob, usher);
        (await Boast(game, usher)).Should().BeTrue();
        await game.ResolveAsync();
        alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Human Warrior").Should().Be(1);

        game.SetTurn(alice, StepStateType.DeclareAttackers, turn: 3);
        game.AddMana(alice, "1W");
        (await Boast(game, usher)).Should().BeFalse("it has not attacked in this turn");
    }

    [Fact]
    public async Task Boast_WithBirgi_Twice()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var usher = (Permanent)game.Place(alice, "Usher of the Fallen");
        game.Place(alice, "Birgi, God of Storytelling // Harnfel, Horn of Bounty");
        game.SetTurn(alice, StepStateType.DeclareAttackers);
        LiveAttack.Declare(alice, bob, usher);

        for (var i = 0; i < 2; i++)
        {
            game.AddMana(alice, "1W");
            (await Boast(game, usher)).Should().BeTrue("\"boast twice during each of your turns\"");
            await game.ResolveAsync();
        }
        game.AddMana(alice, "1W");
        (await Boast(game, usher)).Should().BeFalse("not a third time");
    }

    // CR 702.142a — Birgi's "during each of your turns": a creature that
    // attacked on Bob's turn and is then Alice's boasts once there.
    [Fact]
    public async Task Boast_WithBirgi_OnAnotherPlayersTurn_Once()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var usher = (Permanent)game.Place(bob, "Usher of the Fallen");
        game.Place(alice, "Birgi, God of Storytelling // Harnfel, Horn of Bounty");
        game.SetTurn(bob, StepStateType.DeclareAttackers);
        LiveAttack.Declare(bob, alice, usher);
        usher.ChangeController(alice);

        game.AddMana(alice, "1W");
        (await Boast(game, usher)).Should().BeTrue();
        await game.ResolveAsync();
        game.AddMana(alice, "1W");
        (await Boast(game, usher)).Should().BeFalse("Birgi's second boast is only on Alice's own turns");
    }

    // CR 602.5b — a granted ability is limited for the creature that has it,
    // and stays used when the grant is made again (Agatha's Soul Cauldron
    // makes its grants anew whenever its exiled cards change).
    [Fact]
    public async Task AGrantedAbility_IsOncePerTurnForItsBearer_AlsoWhenGrantedAgain()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var exiled = game.Place(alice, "Steel Hellkite", ZoneType.Exile);
        var cauldron = game.Place(alice, "Agatha's Soul Cauldron", ZoneType.Hand);
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        game.SetTurn(alice);

        ActivatedAbility Grant()
        {
            var granted = GrantedActivatedAbilities
                .For([exiled], bears, alice, cauldron, EmbeddedCardRepository.Shared.GetByName)
                .OfType<ActivatedAbility>().Single(a => a.OnceEachTurn);
            bears.AddAbility(granted);
            return granted;
        }

        Task<bool> Sweep(ActivatedAbility ability)
        {
            game.Script(alice).QueueX(0);
            return game.ActivateAsync(alice, ability);
        }

        var first = Grant();
        (await Sweep(first)).Should().BeTrue();
        await game.ResolveAsync();
        (await Sweep(first)).Should().BeFalse("once each turn");
        (await Sweep(Grant())).Should().BeFalse("the same ability from the same card, granted again");
    }

    private static Task<bool> Boast(TestGame game, Permanent usher) =>
        game.ActivateAsync(game.Alice, usher.Abilities.OfType<ActivatedAbility>().Single());

    // What the ability needs besides its turn: mana, life lost, an attack.
    private static void Meet(TestGame game, Card card)
    {
        var (alice, bob) = (game.Alice, game.Bob);
        switch (card.Name)
        {
            case "Blazing Rootwalla": game.AddMana(alice, "RRRRR"); break;
            case "Hired Claw":
                game.AddMana(alice, "RRRRRRRRRR");
                using (game.Game.EnterScope()) Majik.Core.Primitives.Fx.DealDamage(bob, 1);
                break;
            case "Three Tree Mascot": game.AddMana(alice, "5"); break;
            case "Usher of the Fallen":
                game.AddMana(alice, "WWWWWWWWWW");
                LiveAttack.Declare(alice, bob, (Permanent)card);
                break;
        }
    }

    private static Task<bool> Activate(TestGame game, Card card, Card target)
    {
        var alice = game.Alice;
        if (card.Abilities.OfType<ManaAbility>().FirstOrDefault() is { } mana)
            return ActivateMana(game, card, mana);

        var ability = card.Abilities.OfType<ActivatedAbility>().Single(a => a.OnceEachTurn);
        if (card.Name == "Steel Hellkite") game.Script(alice).QueueX(0);
        return card.Name is "Quirion Ranger" or "Wirewood Symbiote"
            ? game.ActivateAsync(alice, ability, target)
            : game.ActivateAsync(alice, ability);
    }

    // A refused mana ability is swallowed by the driver, so what tells is
    // whether it made mana (CR 605.3).
    private static async Task<bool> ActivateMana(TestGame game, Card card, ManaAbility ability)
    {
        var made = game.Record<ManaAbilityActivatedEvent>();
        await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability));
        return made.Count > 0;
    }

    // To its owner's hand and back: two zone changes, a new object each time.
    private static void Bounce(TestGame game, Card card)
    {
        using var scope = game.Game.EnterScope();
        game.Services.Zones.MoveCard(card, ZoneType.Battlefield, ZoneType.Hand, game.Alice);
        game.Services.Zones.MoveCard(card, ZoneType.Hand, ZoneType.Battlefield, game.Alice);
    }
}
