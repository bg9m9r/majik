using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the mechanism proof of the tap-for-mana family
/// (<see cref="TapForManaLinesInAGameTests"/>): what a "{T}: Add [mana]."
/// ability is beyond any one card, in real games. The mana pays for exactly
/// what its type can pay (CR 106.1, 107.4c), the ability is activated while
/// a spell is cast or on the stack and uses no stack itself (CR 605.3), only
/// the permanent's controller activates it (CR 602.2), unspent mana empties
/// as the step ends (CR 500.5), the permanent untaps in its controller's
/// untap step and pays again (CR 502.3), and a third player's permanent is
/// theirs. Per card, the family's line proof shows each printed choice, the
/// tap and summoning sickness (CR 302.6).
/// <para>Not covered: a copy of the permanent (CR 707.2; a copy of a
/// permanent does not get its abilities yet, #3703) and a change of control
/// (no card a game plays changes control of a permanent yet).</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class TapForManaFamilyInAGameTests
{
    private static string[] Wastes(int n = 12) => Enumerable.Repeat("Wastes", n).ToArray();

    private static ManaAbility Tap(ICard card, string mana) =>
        card.Abilities.OfType<ManaAbility>().Single(a => !a.HasAdditionalCost && a.ManaGenerated == ManaCost.Parse(mana));

    private static Task<bool> TapFor(TestGame game, Player player, ICard card, string mana) =>
        game.ActAsync(player, new PriorityAction.ActivateManaAbility(card, Tap(card, mana)));

    // ── the mana pays for what its type can pay ─────────────────────────

    /// <summary>CR 106.1, 601.2g-h — each printed choice pays for a spell of
    /// its colour as the spell is cast, and for no other colour.</summary>
    [Theory]
    [InlineData("Llanowar Elves", "Young Wolf", true)]       // {G} pays {G}
    [InlineData("Llanowar Elves", "Goblin Guide", false)]    // {G} does not pay {R}
    [InlineData("Opulent Palace", "Young Wolf", true)]       // {B}, {G}, or {U}: {G}
    [InlineData("Opulent Palace", "Thoughtseize", true)]     // {B}
    [InlineData("Opulent Palace", "Spyglass Siren", true)]   // {U}
    [InlineData("Opulent Palace", "Goblin Guide", false)]    // not {R}
    [InlineData("Opulent Palace", "Savannah Lions", false)]  // not {W}
    [InlineData("Boros Guildgate", "Goblin Guide", true)]    // {R} or {W}: {R}
    [InlineData("Boros Guildgate", "Savannah Lions", true)]  // {W}
    [InlineData("Boros Guildgate", "Young Wolf", false)]     // not {G}
    [InlineData("Manalith", "Savannah Lions", true)]         // one mana of any color
    [InlineData("Manalith", "Spyglass Siren", true)]
    [InlineData("Manalith", "Thoughtseize", true)]
    [InlineData("Manalith", "Goblin Guide", true)]
    [InlineData("Manalith", "Young Wolf", true)]
    public async Task ItsMana_PaysForASpellOfAPrintedColour_AndForNoOther(string source, string spell, bool pays)
    {
        using var game = new TestGame();
        var permanent = (Permanent)game.Place(game.Alice, source);
        var card = game.Place(game.Alice, spell, ZoneType.Hand);
        var targets = spell == "Thoughtseize" ? new object[] { game.Bob } : [];

        // The spell is paid for as it is cast: the game taps the permanent for it (CR 605.3a).
        (await game.CastAsync(game.Alice, card, targets)).Should().Be(pays);

        permanent.IsTapped.Should().Be(pays);
        card.Zone.Should().Be(pays ? ZoneType.Stack : ZoneType.Hand);
        game.Alice.ManaPool.IsEmpty.Should().BeTrue("the one mana was spent, or never made");
    }

    /// <summary>CR 107.4c — a {C} in a cost is paid only with colorless mana,
    /// and "{T}: Add {C}{C}." makes two of it; generic mana in a cost takes any.</summary>
    [Fact]
    public async Task TwoColorlessMana_PayAColorlessCost_AndColouredManaDoesNot()
    {
        using var game = new TestGame();
        var myr = (Permanent)game.Place(game.Alice, "Palladium Myr");
        var wastes = (Permanent)game.Place(game.Alice, "Wastes");
        var reshaper = game.Place(game.Alice, "Matter Reshaper", ZoneType.Hand); // {2}{C}

        (await game.CastAsync(game.Alice, reshaper)).Should().BeTrue("{C}{C} from the Myr and {C} from the Wastes pay {2}{C}");
        (myr.IsTapped, wastes.IsTapped).Should().Be((true, true));

        using var coloured = new TestGame();
        coloured.Place(coloured.Alice, "Llanowar Elves");
        coloured.Place(coloured.Alice, "Forest");
        coloured.Place(coloured.Alice, "Forest");
        var refused = coloured.Place(coloured.Alice, "Matter Reshaper", ZoneType.Hand);
        (await coloured.CastAsync(coloured.Alice, refused)).Should().BeFalse("three green mana pay no {C}");
        refused.Zone.Should().Be(ZoneType.Hand);
    }

    // ── a mana ability ──────────────────────────────────────────────────

    /// <summary>CR 605.3b — a mana ability resolves at once and is no object
    /// on the stack: with a spell waiting there, the mana is in the pool
    /// before anyone could respond, and the stack holds the spell alone.</summary>
    [Fact]
    public async Task WithASpellOnTheStack_TheManaIsAddedAtOnce_AndNothingJoinsTheStack()
    {
        using var game = new TestGame();
        var elves = (Permanent)game.Place(game.Alice, "Llanowar Elves");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");
        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();
        var activated = game.Record<Majik.Core.Domain.DomainEvents.AbilityActivatedEvent>();

        (await TapFor(game, game.Alice, elves, "G")).Should().BeTrue();

        game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("G")));
        game.Services.Stack.GetAll().Should().ContainSingle("the spell; the mana ability never was on the stack");
        activated.Should().BeEmpty("no ability went onto the stack");
        game.Bob.LifeTotal.Should().Be(20, "the spell has not resolved yet");
    }

    /// <summary>CR 602.2 — only the permanent's controller activates its ability.</summary>
    [Fact]
    public async Task AnotherPlayer_CannotTapIt()
    {
        using var game = new TestGame();
        var elves = (Permanent)game.Place(game.Alice, "Llanowar Elves");
        game.SetTurn(game.Bob);

        await TapFor(game, game.Bob, elves, "G");

        elves.IsTapped.Should().BeFalse();
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();
    }

    /// <summary>CR 605.1a, 117.1d — its controller may activate it whenever
    /// they have priority, on another player's turn too.</summary>
    [Fact]
    public async Task OnAnotherPlayersTurn_ItsControllerStillTapsIt()
    {
        using var game = new TestGame();
        var palace = (Permanent)game.Place(game.Alice, "Opulent Palace");
        game.SetTurn(game.Bob, StepStateType.Upkeep);

        (await TapFor(game, game.Alice, palace, "U")).Should().BeTrue();

        game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("U")));
        palace.IsTapped.Should().BeTrue();
    }

    /// <summary>CR 500.5 — mana a player did not spend empties from their pool
    /// as the step ends; the permanent stays tapped (CR 502.3 untaps it).</summary>
    [Fact]
    public async Task UnspentMana_EmptiesAsTheStepEnds_AndThePermanentStaysTapped()
    {
        using var game = new TestGame();
        var elves = (Permanent)game.Place(game.Alice, "Llanowar Elves");
        (await TapFor(game, game.Alice, elves, "G")).Should().BeTrue();
        game.Alice.ManaPool.IsEmpty.Should().BeFalse();

        await game.BeginStepAsync(StepStateType.BeginningOfCombat);

        game.Alice.ManaPool.IsEmpty.Should().BeTrue("the main phase ended");
        elves.IsTapped.Should().BeTrue();
    }

    /// <summary>CR 502.3 — tapped for mana, it untaps in its controller's
    /// next untap step (not in another player's) and pays again.</summary>
    [Fact]
    public async Task TappedForMana_ItUntapsInItsControllersUntapStep_AndPaysAgain()
    {
        using var game = new TestGame(alice: new(Deck: Wastes()), bob: new(Deck: Wastes()));
        var palace = (Permanent)game.Place(game.Alice, "Opulent Palace");
        (await TapFor(game, game.Alice, palace, "B")).Should().BeTrue();

        bool? tappedInBobsTurn = null;
        game.Script(game.Bob).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            tappedInBobsTurn = palace.IsTapped;
            return new PriorityAction.PassAction();
        });
        await game.RunTurnAsync(game.Bob, 2);
        tappedInBobsTurn.Should().BeTrue("another player's untap step untaps nothing of hers");

        ManaPool? poolAfter = null;
        bool? untapped = null;
        game.Script(game.Alice).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            untapped = !palace.IsTapped;
            return new PriorityAction.ActivateManaAbility(palace, Tap(palace, "G"));
        });
        game.Script(game.Alice).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            poolAfter = game.Alice.ManaPool;
            return new PriorityAction.PassAction();
        });
        await game.RunTurnAsync(game.Alice, 3);

        untapped.Should().BeTrue("it untapped in her untap step");
        poolAfter!.Value.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("G")), "and paid again, with another printed choice");
    }

    /// <summary>CR 605.1a — "Add" is to its controller's pool: at three seats
    /// the third player's permanent gives its mana to the third player.</summary>
    [Fact]
    public async Task AtThreeSeats_TheThirdPlayersPermanent_AddsToTheThirdPlayersPool()
    {
        using var game = new TestGame(carol: new());
        var myr = (Permanent)game.Place(game.Carol, "Gold Myr");
        game.SetTurn(game.Carol);

        (await TapFor(game, game.Carol, myr, "W")).Should().BeTrue();

        game.Carol.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("W")));
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
    }
}
