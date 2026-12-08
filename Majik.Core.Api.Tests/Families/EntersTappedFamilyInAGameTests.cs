using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the mechanism proof of the enters-tapped family
/// (<see cref="EntersTappedLinesInAGameTests"/>): what "This [permanent]
/// enters tapped." means beyond any one card, in real games. It is the
/// permanent's own replacement effect (CR 614.1c), so it applies however the
/// permanent gets to the battlefield: a card's effect that searches it out
/// taps it too. It touches nothing else, the permanent untaps in its
/// controller's next untap step and then pays (CR 502.3), and an effect that
/// untaps it the turn it arrives lets it pay that turn.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EntersTappedFamilyInAGameTests
{
    private static string[] Wastes(int n = 12) => Enumerable.Repeat("Wastes", n).ToArray();

    private static ManaAbility Tap(ICard card, string mana) =>
        card.Abilities.OfType<ManaAbility>().Single(a => !a.HasAdditionalCost && a.ManaGenerated == ManaCost.Parse(mana));

    /// <summary>CR 614.1c, 701.23 — a land a fetch land's ability searches out
    /// and puts onto the battlefield enters tapped by its own line; one
    /// without the line enters untapped by the same ability.</summary>
    [Theory]
    [InlineData("Zagoth Triome", true)]   // Swamp Forest Island: "This land enters tapped."
    [InlineData("Forest", false)]
    public async Task SearchedOntoTheBattlefield_ItEntersTapped_ByItsOwnLine(string fetched, bool tapped)
    {
        using var game = new TestGame(alice: new(Deck: [fetched, "Wastes", "Wastes"]));
        var catacombs = game.Place(game.Alice, "Verdant Catacombs");
        var land = (Permanent)game.Alice.Zones.Library.GetCards().Single(c => c.Name == fetched);
        game.Script(game.Alice).QueueFromPile(land);

        var fetch = catacombs.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);
        (await game.ActivateAsync(game.Alice, fetch)).Should().BeTrue();
        await game.ResolveAsync();

        land.Zone.Should().Be(ZoneType.Battlefield);
        land.IsTapped.Should().Be(tapped);
        game.Alice.LifeTotal.Should().Be(19, "the fetch land's own cost");
    }

    /// <summary>CR 614.1c — the line taps this permanent and nothing else.</summary>
    [Fact]
    public async Task ItTapsOnlyItself()
    {
        using var game = new TestGame();
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        var theirs = (Permanent)game.Place(game.Bob, "Golgari Guildgate");
        var gate = (Permanent)game.Place(game.Alice, "Golgari Guildgate", ZoneType.Hand);

        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(gate))).Should().BeTrue();

        gate.IsTapped.Should().BeTrue();
        forest.IsTapped.Should().BeFalse();
        theirs.IsTapped.Should().BeFalse("it was on the battlefield already");
    }

    /// <summary>CR 502.3 — it untaps in its controller's next untap step and
    /// then pays; until then it has paid nothing.</summary>
    [Fact]
    public async Task ItUntapsInItsControllersNextUntapStep_AndThenPays()
    {
        using var game = new TestGame(alice: new(Deck: Wastes()), bob: new(Deck: Wastes()));
        var gate = (Permanent)game.Place(game.Alice, "Golgari Guildgate", ZoneType.Hand);
        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(gate))).Should().BeTrue();
        gate.IsTapped.Should().BeTrue();

        bool? tappedInBobsTurn = null;
        game.Script(game.Bob).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            tappedInBobsTurn = gate.IsTapped;
            return new PriorityAction.PassAction();
        });
        await game.RunTurnAsync(game.Bob, 2);
        tappedInBobsTurn.Should().BeTrue("another player's untap step untaps nothing of hers");

        bool? untapped = null;
        ManaPool? pool = null;
        game.Script(game.Alice).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            untapped = !gate.IsTapped;
            return new PriorityAction.ActivateManaAbility(gate, Tap(gate, "B"));
        });
        game.Script(game.Alice).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            pool = game.Alice.ManaPool;
            return new PriorityAction.PassAction();
        });
        await game.RunTurnAsync(game.Alice, 3);

        untapped.Should().BeTrue();
        pool!.Value.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("B")));
    }

    /// <summary>CR 614.1c — "enters tapped" says how it arrives, not that it
    /// stays tapped: Amulet of Vigor's trigger ("Whenever a permanent you
    /// control enters tapped, untap it.") sees it and untaps it, and it pays
    /// the turn it arrived.</summary>
    [Fact]
    public async Task AnEffectThatUntapsIt_LetsItPayTheTurnItArrived()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Amulet of Vigor");
        var gate = (Permanent)game.Place(game.Alice, "Golgari Guildgate", ZoneType.Hand);

        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(gate))).Should().BeTrue();
        gate.IsTapped.Should().BeTrue("it entered tapped; the trigger has not resolved");
        await game.ResolveAsync();

        gate.IsTapped.Should().BeFalse("Amulet of Vigor saw it enter tapped and untapped it");
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(gate, Tap(gate, "G")))).Should().BeTrue();
        game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("G")));
    }

    /// <summary>The same for a third player: the line is its controller's.</summary>
    [Fact]
    public async Task AtThreeSeats_TheThirdPlayersLandEntersTapped()
    {
        using var game = new TestGame(carol: new());
        game.SetTurn(game.Carol);
        var palace = (Permanent)game.Place(game.Carol, "Opulent Palace", ZoneType.Hand);

        (await game.ActAsync(game.Carol, new PriorityAction.PlayLand(palace))).Should().BeTrue();

        palace.IsTapped.Should().BeTrue();
        palace.Controller.Should().BeSameAs(game.Carol);
    }
}
