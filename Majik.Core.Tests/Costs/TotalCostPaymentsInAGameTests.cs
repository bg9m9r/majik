using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4860 — delve (CR 702.66), improvise (CR 702.126), convoke (CR 702.51) and
/// escape (CR 702.138) through the engine's own dispatcher: real games built
/// by <see cref="TestGame"/>, the player's answers given at the prompts the
/// cast asks. The same casts through the facade with wire commands are in
/// Majik.Core.Api.Tests (CostsPaidWithCardsInAGameTests).
/// </summary>
public sealed class TotalCostPaymentsInAGameTests
{
    private static IReadOnlyList<object> Named(IReadOnlyList<object> offered, params string[] names)
    {
        var left = offered.Cast<ICard>().ToList();
        var picks = new List<object>();
        foreach (var name in names)
        {
            var pick = left.First(c => c.Name == name);
            left.Remove(pick);
            picks.Add(pick);
        }
        return picks;
    }

    private static void Graveyard(TestGame game, Player player, params string[] names)
    {
        foreach (var name in names) game.Place(player, name, ZoneType.Graveyard);
    }

    // ── Delve ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Delve_ThePlayerChoosesTheCardsExiled_AndManaPaysTheRest()
    {
        using var game = new TestGame();
        var angler = game.Place(game.Alice, "Gurmag Angler", ZoneType.Hand);
        Graveyard(game, game.Alice, "Opt", "Shock", "Grizzly Bears", "Opt", "Shock", "Craw Wurm", "Opt", "Forest");
        game.AddMana(game.Alice, "{1}{B}");
        IReadOnlyList<object>? offered = null;
        game.Script(game.Alice).QueueChoice(o =>
        {
            offered = o;
            return Named(o, "Opt", "Opt", "Shock", "Shock", "Forest");
        });

        (await game.CastAsync(game.Alice, angler)).Should().BeTrue();

        offered.Should().HaveCount(6, "{6}{B}: six cards can each pay for {1}; more would pay for nothing");
        game.Alice.Zones.Exile.GetCards().Select(c => c.Name).Should().BeEquivalentTo(
            new[] { "Opt", "Opt", "Shock", "Shock", "Forest" }, "the cards the player named (CR 702.66a)");
        game.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEquivalentTo("Grizzly Bears", "Craw Wurm", "Opt");
        game.Alice.ManaPool.Total.Should().Be(0, "five exiled cards left {1}{B}");

        await game.ResolveAsync();
        angler.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task Delve_EmptyGraveyard_AsksNothing_AndTheFullCostIsPaid()
    {
        using var game = new TestGame();
        var angler = game.Place(game.Alice, "Gurmag Angler", ZoneType.Hand);
        game.AddMana(game.Alice, "{6}{B}");
        // An unqueued choice would throw: nothing is asked.

        (await game.CastAsync(game.Alice, angler)).Should().BeTrue();

        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task Delve_NotEnoughManaForTheRest_TheCastIsReversed_AndNothingIsExiled()
    {
        using var game = new TestGame();
        var angler = game.Place(game.Alice, "Gurmag Angler", ZoneType.Hand);
        Graveyard(game, game.Alice, "Opt", "Shock", "Opt");
        game.AddMana(game.Alice, "{B}");
        game.Script(game.Alice).QueueChoice(o => o);

        (await game.CastAsync(game.Alice, angler)).Should().BeFalse("three cards and {B} do not pay {6}{B}");

        angler.Zone.Should().Be(ZoneType.Hand);
        game.Alice.Zones.Graveyard.GetCards().Should().HaveCount(3, "CR 732.1: nothing was exiled");
        game.Alice.Zones.Exile.GetCards().Should().BeEmpty();
        game.Alice.ManaPool.Total.Should().Be(1, "the mana was not spent");
    }

    /// <summary>Three seats: the caster alone is asked, and only the caster's
    /// own graveyard pays (CR 702.66a "from your graveyard").</summary>
    [Fact]
    public async Task Delve_ThreeSeats_OnlyTheCastersGraveyardIsOffered()
    {
        using var game = new TestGame(carol: new());
        game.SetTurn(game.Bob);
        var tasigur = game.Place(game.Bob, "Tasigur, the Golden Fang", ZoneType.Hand);
        Graveyard(game, game.Alice, "Opt", "Opt", "Opt", "Opt", "Opt");
        Graveyard(game, game.Carol, "Shock", "Shock", "Shock", "Shock", "Shock");
        Graveyard(game, game.Bob, "Grizzly Bears", "Craw Wurm", "Forest");
        game.AddMana(game.Bob, "{2}{B}");
        IReadOnlyList<object>? offered = null;
        game.Script(game.Bob).QueueChoice(o => offered = o);
        // Alice and Carol have nothing queued: a choice put to them would throw.

        (await game.CastAsync(game.Bob, tasigur)).Should().BeTrue();
        await game.ResolveAsync();

        offered!.Cast<ICard>().Should().OnlyContain(c => ReferenceEquals(c.Owner, game.Bob));
        offered.Should().HaveCount(3);
        tasigur.Zone.Should().Be(ZoneType.Battlefield);
        game.Bob.Zones.Exile.GetCards().Should().HaveCount(3);
        game.Alice.Zones.Graveyard.GetCards().Should().HaveCount(5);
        game.Carol.Zones.Graveyard.GetCards().Should().HaveCount(5);
    }

    /// <summary>CR 601.2f — a cost increase is part of the total cost, which
    /// is locked in before delve pays for its generic mana (CR 702.66a-b).</summary>
    [Fact]
    public async Task Delve_ACostIncreaseIsPartOfTheTotal_AndDelveCanPayForIt()
    {
        using var game = new TestGame();
        game.Place(game.Bob, "Sphere of Resistance");
        var cruise = game.Place(game.Alice, "Treasure Cruise", ZoneType.Hand);
        Graveyard(game, game.Alice, "Opt", "Opt", "Opt", "Opt", "Opt", "Shock", "Shock", "Shock", "Shock", "Forest");
        game.AddMana(game.Alice, "{U}");
        IReadOnlyList<object>? offered = null;
        game.Script(game.Alice).QueueChoice(o => offered = o);

        (await game.CastAsync(game.Alice, cruise)).Should().BeTrue("{7}{U} costs {8}{U}: eight cards and {U} pay it");

        offered.Should().HaveCount(8, "the total has eight generic mana");
        game.Alice.Zones.Exile.GetCards().Should().HaveCount(8);
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    // ── Improvise ───────────────────────────────────────────────────────

    [Fact]
    public async Task Improvise_ThePlayerChoosesTheArtifactsTapped()
    {
        using var game = new TestGame();
        var kappa = game.Place(game.Alice, "Kappa Cannoneer", ZoneType.Hand);
        var thopter = (Permanent)game.Place(game.Alice, "Ornithopter");
        var memnite = (Permanent)game.Place(game.Alice, "Memnite");
        var spare = (Permanent)game.Place(game.Alice, "Ornithopter");
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        game.AddMana(game.Alice, "{3}{U}");
        IReadOnlyList<object>? offered = null;
        game.Script(game.Alice).QueueChoice(o =>
        {
            offered = o;
            return new object[] { memnite, spare };
        });

        (await game.CastAsync(game.Alice, kappa)).Should().BeTrue();

        offered.Should().BeEquivalentTo(new object[] { thopter, memnite, spare }, "untapped artifacts, not the creature");
        (memnite.IsTapped, spare.IsTapped).Should().Be((true, true));
        thopter.IsTapped.Should().BeFalse("the player did not choose it");
        bears.IsTapped.Should().BeFalse();
        game.Alice.ManaPool.Total.Should().Be(0, "two artifacts left {3}{U}");
    }

    [Fact]
    public async Task Improvise_ATappedArtifactIsNotOffered()
    {
        using var game = new TestGame();
        var kappa = game.Place(game.Alice, "Kappa Cannoneer", ZoneType.Hand);
        var tapped = (Permanent)game.Place(game.Alice, "Ornithopter");
        tapped.Tap();
        var untapped = (Permanent)game.Place(game.Alice, "Memnite");
        game.AddMana(game.Alice, "{4}{U}");
        IReadOnlyList<object>? offered = null;
        game.Script(game.Alice).QueueChoice(o => offered = o);

        (await game.CastAsync(game.Alice, kappa)).Should().BeTrue();

        offered.Should().BeEquivalentTo(new object[] { untapped }, "CR 702.126a: an untapped artifact");
    }

    // ── Convoke (#3858) ─────────────────────────────────────────────────

    [Fact]
    public async Task Convoke_ACreaturePaysForManaOfItsColour_AndManaPaysOnlyTheRest()
    {
        using var game = new TestGame();
        var tribunal = game.Place(game.Alice, "Conclave Tribunal", ZoneType.Hand);
        var lions = (Permanent)game.Place(game.Alice, "Savannah Lions");
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var theirs = game.Place(game.Bob, "Craw Wurm");
        // {3}{W}: the white creature pays {W}, the green one {1}; {2} is left.
        game.AddMana(game.Alice, "{G}{G}");
        game.Script(game.Alice).QueueChoice(o => o);

        (await game.CastAsync(game.Alice, tribunal, theirs)).Should().BeTrue(
            "the rest is {2}: before #3858 the whole {3}{W} was asked for in mana");

        (lions.IsTapped, bears.IsTapped).Should().Be((true, true));
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    // ── Escape ──────────────────────────────────────────────────────────

    private static PriorityAction.CastSpell Escape(ICard card) =>
        new(card, [], AlternativeCost: PrintedCastCosts.Escapes(card).Single().Item2);

    [Fact]
    public async Task Escape_ThePlayerChoosesTheOtherCardsExiled_AndTheCounterIsPutOn()
    {
        using var game = new TestGame();
        var phoenix = game.Place(game.Alice, "Phoenix of Ash", ZoneType.Graveyard);
        Graveyard(game, game.Alice, "Opt", "Shock", "Grizzly Bears", "Forest");
        game.AddMana(game.Alice, "{2}{R}{R}");
        IReadOnlyList<object>? offered = null;
        game.Script(game.Alice).QueueChoice(o =>
        {
            offered = o;
            return Named(o, "Shock", "Grizzly Bears", "Forest");
        });

        (await game.ActAsync(game.Alice, Escape(phoenix))).Should().BeTrue();
        await game.ResolveAsync();

        offered!.Cast<ICard>().Select(c => c.Name).Should().BeEquivalentTo(
            new[] { "Opt", "Shock", "Grizzly Bears", "Forest" }, "the other cards (CR 702.138a), not the Phoenix");
        game.Alice.Zones.Exile.GetCards().Select(c => c.Name).Should().BeEquivalentTo("Shock", "Grizzly Bears", "Forest");
        game.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEquivalentTo("Opt");
        phoenix.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)phoenix).Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(1,
            "it escapes with a +1/+1 counter (CR 702.138c)");
    }

    [Fact]
    public async Task Escape_TooFewOtherCards_IsRefused_AndNothingIsExiledOrSpent()
    {
        using var game = new TestGame();
        var phoenix = game.Place(game.Alice, "Phoenix of Ash", ZoneType.Graveyard);
        Graveyard(game, game.Alice, "Opt", "Shock");
        game.AddMana(game.Alice, "{2}{R}{R}");

        (await game.ActAsync(game.Alice, Escape(phoenix))).Should().BeFalse("two other cards cannot pay \"exile three\"");

        phoenix.Zone.Should().Be(ZoneType.Graveyard);
        game.Alice.Zones.Graveyard.GetCards().Should().HaveCount(3);
        game.Alice.ManaPool.Total.Should().Be(4);
    }

    /// <summary>CR 702.138a, 601.2f — escape is an alternative cost: a cost
    /// increase is paid on top of it.</summary>
    [Theory]
    [InlineData("{2}{R}{R}", false)]
    [InlineData("{3}{R}{R}", true)]
    public async Task Escape_ACostIncreaseIsPaidOnTopOfTheEscapeCost(string mana, bool cast)
    {
        using var game = new TestGame();
        game.Place(game.Bob, "Sphere of Resistance");
        var phoenix = game.Place(game.Alice, "Phoenix of Ash", ZoneType.Graveyard);
        Graveyard(game, game.Alice, "Opt", "Shock", "Forest");
        game.AddMana(game.Alice, mana);

        (await game.ActAsync(game.Alice, Escape(phoenix))).Should().Be(cast, "{2}{R}{R} costs {3}{R}{R}");

        game.Alice.Zones.Exile.GetCards().Should().HaveCount(cast ? 3 : 0, "CR 732.1: a reversed cast exiles nothing");
        phoenix.Zone.Should().Be(cast ? ZoneType.Stack : ZoneType.Graveyard);
    }

    /// <summary>Three seats: the third seat escapes on its own turn and exiles
    /// only cards of its own graveyard.</summary>
    [Fact]
    public async Task Escape_ThreeSeats_ExilesOnlyTheCastersOwnCards()
    {
        using var game = new TestGame(carol: new());
        game.SetTurn(game.Carol);
        var phoenix = game.Place(game.Carol, "Phoenix of Ash", ZoneType.Graveyard);
        Graveyard(game, game.Carol, "Opt", "Shock", "Forest");
        Graveyard(game, game.Alice, "Opt", "Opt", "Opt", "Opt");
        Graveyard(game, game.Bob, "Shock", "Shock", "Shock", "Shock");
        game.AddMana(game.Carol, "{2}{R}{R}");

        (await game.ActAsync(game.Carol, Escape(phoenix))).Should().BeTrue();
        await game.ResolveAsync();

        phoenix.Zone.Should().Be(ZoneType.Battlefield);
        game.Carol.Zones.Exile.GetCards().Should().HaveCount(3);
        game.Alice.Zones.Graveyard.GetCards().Should().HaveCount(4);
        game.Bob.Zones.Graveyard.GetCards().Should().HaveCount(4);
    }

    /// <summary>Cast from hand, the same card has not escaped: no counter.</summary>
    [Fact]
    public async Task CastFromHand_HasNotEscaped_NoCounter()
    {
        using var game = new TestGame();
        var phoenix = game.Place(game.Alice, "Phoenix of Ash", ZoneType.Hand);
        game.AddMana(game.Alice, "{1}{R}{R}");

        (await game.CastAsync(game.Alice, phoenix)).Should().BeTrue();
        await game.ResolveAsync();

        ((Permanent)phoenix).Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne).Should().Be(0);
    }

    // ── The offer and the bot's answer agree ────────────────────────────

    [Fact]
    public void Plans_AreThePrefixesOfTheOfferedOrder_LargestFirst()
    {
        using var game = new TestGame();
        var tasigur = game.Place(game.Alice, "Tasigur, the Golden Fang", ZoneType.Hand);
        Graveyard(game, game.Alice, "Opt", "Shock", "Forest");

        var plans = TotalCostPayments.Plans(tasigur, game.Alice, ManaCost.Parse("{5}{B}"), alternative: null).ToList();

        plans.Select(p => p.Rest.ToBraceString()).Should().Equal("{2}{B}", "{3}{B}", "{4}{B}");
        plans.Should().OnlyContain(p => p.Tapped.Count == 0, "delve taps nothing");
        plans.Select(p => p.Exiled.Count).Should().Equal(3, 2, 1);
        plans[0].Exiled.Should().BeEquivalentTo(game.Alice.Zones.Graveyard.GetCards());
    }

    [Fact]
    public void Plans_ForACardWithoutTheKeywords_AreNone()
    {
        using var game = new TestGame();
        var bears = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        Graveyard(game, game.Alice, "Opt", "Shock");

        TotalCostPayments.Plans(bears, game.Alice, ManaCost.Parse("{1}{G}"), alternative: null).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(2, 0, 2)]
    [InlineData(1, 3, 3)]
    [InlineData(9, 0, 4)]
    public void TheBot_TakesWhatCostsItNothing_AndBeyondThatOnlyWhatItsManaCannotPay(int needed, int free, int taken)
    {
        var candidates = Enumerable.Range(0, 4).Select(i => (object)new Card($"C{i}", "")).ToList();
        var request = new ChoiceRequest(ChoiceKind.PickN, "pay part", Min: 0, Max: 4, Candidates: candidates,
            Intent: BotIntent.TotalCostPayment, Optional: true)
        {
            PaysPartOfTotal = new TotalCostPaymentHint(needed, free),
        };

        TotalCostPaymentPolicy.TryChoose(request, out var answer).Should().BeTrue();

        answer.Should().Equal(candidates.Take(taken), "the candidates arrive in the order to give them up");
    }

    [Fact]
    public void TheBotPolicy_LeavesOtherChoicesAlone()
    {
        var request = new ChoiceRequest(ChoiceKind.PickN, "something else", Min: 0, Max: 1,
            Candidates: new object[] { new Card("C", "") }, Intent: BotIntent.None, Optional: true);

        TotalCostPaymentPolicy.TryChoose(request, out _).Should().BeFalse();
    }
}
