using FluentAssertions;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Decisions;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;
using Majik.Core.Targeting;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// What each decision record (#4609) allows as an answer
/// (<see cref="Decision{TAnswer}.Check"/>, a pure function of the record) and
/// what it answers when nobody does (<see cref="Decision{TAnswer}.Fallback"/>,
/// always an answer the check allows). The channel enforces the check on every
/// answer (#4610, <see cref="AnswerValidationTests"/>).
/// </summary>
[Trait("Category", "Guard")]
public sealed class DecisionRecordsTests : IDisposable
{
    private readonly TestGame _game = new(carol: new());
    private readonly Card _bears;
    private readonly Card _elves;
    private readonly Card _bolt;
    private readonly Card _theirs;

    public DecisionRecordsTests()
    {
        _bears = _game.Place(_game.Alice, "Grizzly Bears");
        _elves = _game.Place(_game.Alice, "Llanowar Elves");
        _bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _theirs = _game.Place(_game.Bob, "Grizzly Bears");
    }

    public void Dispose() => _game.Dispose();

    private Player Alice => _game.Alice;

    private static DecisionContext Because(DecisionReason reason) => new(reason);

    private static void Allows<T>(Decision<T> decision, T answer) =>
        decision.Check(answer).Should().Be(DecisionCheck.Legal);

    private static void Refuses<T>(Decision<T> decision, T answer, string because)
    {
        var check = decision.Check(answer);
        check.IsLegal.Should().BeFalse();
        check.Problem.Should().Contain(because);
    }

    private static void FallsBackTo<T>(Decision<T> decision, T expected)
    {
        decision.Fallback.Should().BeEquivalentTo(expected, o => o.WithStrictOrdering());
        Allows(decision, decision.Fallback);
    }

    // ── One of these ────────────────────────────────────────────────────

    [Fact]
    public void ChooseAPlayer_CarriesThePlayersToChooseFrom_AndAllowsOnlyOneOfThem()
    {
        // "Choose an opponent" at three seats: the record names the candidates,
        // it has no field for "the opponent".
        var decision = new ChooseOne<Player>(Alice, Because(DecisionReason.Player), [_game.Bob, _game.Carol]);

        Allows(decision, _game.Carol);
        Refuses(decision, Alice, "not one of the options");
        Refuses(decision, null, "must be chosen");
        decision.Fallback.Should().BeSameAs(_game.Bob);
    }

    [Fact]
    public void ChooseOne_ThatMayChooseNothing_AllowsNothing_AndFallsBackToIt()
    {
        var decision = new ChooseOne<ICard>(Alice, Because(DecisionReason.LibrarySearch), [_bears, _elves], Optional: true);

        Allows(decision, null);
        Allows(decision, _elves);
        Refuses(decision, _bolt, "not one of the options");
        decision.Fallback.Should().BeNull("a search may fail to find");
    }

    [Fact]
    public void ChooseOne_WithNothingToChooseFrom_AllowsOnlyNothing()
    {
        var decision = new ChooseOne<ICard>(Alice, Because(DecisionReason.FromRevealed), []);

        Allows(decision, null);
        Refuses(decision, _bears, "not one of the options");
        decision.Fallback.Should().BeNull();
    }

    [Fact]
    public void ChooseOne_FallsBackToTheSuggestedOption_OnlyWhereItIsAnOption()
    {
        var colors = new[] { ManaColor.Red, ManaColor.Green };
        var context = Because(DecisionReason.Color);

        new ChooseOne<ManaColor>(Alice, context, colors) { Suggested = ManaColor.Green }.Fallback.Should().Be(ManaColor.Green);
        new ChooseOne<ManaColor>(Alice, context, colors) { Suggested = ManaColor.Blue }.Fallback.Should().Be(ManaColor.Red);
        new ChooseOne<ManaColor>(Alice, context, colors).Fallback.Should().Be(ManaColor.Red);
        Refuses(new ChooseOne<ManaColor>(Alice, context, colors), ManaColor.Blue, "not one of the options");
    }

    // ── Some of these, in an order ──────────────────────────────────────

    [Fact]
    public void ChooseSome_AllowsBetweenItsBounds_EachOptionOnce()
    {
        var decision = new ChooseSome<ICard>(Alice, Because(DecisionReason.Sacrifice), [_bears, _elves, _bolt], Min: 1, Max: 2);

        Allows(decision, [_elves]);
        Allows(decision, [_bolt, _bears]);
        Refuses(decision, [], "0 chosen");
        Refuses(decision, [_bears, _elves, _bolt], "3 chosen");
        Refuses(decision, [_bears, _bears], "the same option twice");
        Refuses(decision, [_theirs], "not one of the options");
        FallsBackTo(decision, [_bears]);
    }

    [Fact]
    public void ChooseSome_AskedForMoreThanThereAre_NeedsAllThereAre()
    {
        // CR 609.3 — as much as possible: "put three cards on the bottom" of a hand of two.
        var decision = new ChooseSome<ICard>(Alice, Because(DecisionReason.MulliganBottom), [_bears, _elves], Min: 3, Max: 3);

        decision.AtLeast.Should().Be(2);
        Refuses(decision, [_bears], "1 chosen, 2 needed");
        FallsBackTo(decision, [_bears, _elves]);
    }

    [Fact]
    public void ChooseOrder_NeedsEveryItemOnce_OrTheCountAsked()
    {
        var all = new ChooseOrder<ICard>(Alice, Because(DecisionReason.Declarative), [_bears, _elves, _bolt]);
        Allows(all, [_bolt, _bears, _elves]);
        Refuses(all, [_bolt, _bears], "2 chosen, 3 needed");
        Refuses(all, [_bolt, _bears, _bears], "the same option twice");
        FallsBackTo(all, [_bears, _elves, _bolt]);

        var two = new ChooseOrder<ICard>(Alice, Because(DecisionReason.OrderFromHand), [_bears, _elves, _bolt], Count: 2);
        Allows(two, [_bolt, _bears]);
        Refuses(two, [_bolt, _bears, _elves], "3 chosen, 2 needed");
        FallsBackTo(two, [_bears, _elves]);
    }

    [Fact]
    public void Separate_NeedsEveryCardInOneOfTheTwoGroups()
    {
        var decision = new Separate(Alice, Because(DecisionReason.Scry), [_bears, _elves]);

        Allows(decision, new Separation([_elves], [_bears]));
        Allows(decision, new Separation([], [_elves, _bears]));
        Refuses(decision, new Separation([_elves], []), "1 chosen, 2 needed");
        Refuses(decision, new Separation([_elves], [_elves]), "the same option twice");
        Refuses(decision, new Separation([_elves], [_bolt]), "not one of the options");
        var fallback = decision.Fallback;
        fallback.Kept.Should().Equal(_bears, _elves);
        fallback.Rest.Should().BeEmpty();
        Allows(decision, fallback);
    }

    // ── Options by index ────────────────────────────────────────────────

    [Fact]
    public void ChooseOption_RefusesAnOptionThatCannotBeChosen_WithItsReason_AndFallsBackPastIt()
    {
        // CR 700.2 — a mode with no legal target cannot be chosen.
        var decision = new ChooseOption(Alice, Because(DecisionReason.Modes), ["destroy target artifact", "draw a card", "gain 3 life"])
        {
            Unavailable = ["no legal target", null, null],
        };

        Allows(decision, [2]);
        Refuses(decision, [0], "no legal target");
        Refuses(decision, [3], "there is no option 3");
        Refuses(decision, [], "0 chosen");
        Refuses(decision, [1, 2], "2 chosen");
        FallsBackTo(decision, [1]);
    }

    [Fact]
    public void ChooseOption_OfSeveral_AllowsEachOnce()
    {
        var decision = new ChooseOption(Alice, Because(DecisionReason.Modes), ["one", "two", "three"], Min: 2, Max: 2);

        Allows(decision, [2, 0]);
        Refuses(decision, [1, 1], "option 1 is chosen twice");
        FallsBackTo(decision, [0, 1]);
    }

    // ── Amounts ─────────────────────────────────────────────────────────

    [Fact]
    public void Distribute_GivesEachRecipientAtLeastOne_AndAllOfTheTotal()
    {
        // CR 601.2d — damage divided as the spell is cast: at least 1 to each.
        var decision = new Distribute(Alice, Because(DecisionReason.DivideDamage), Total: 5, [_theirs, _game.Bob]);

        Allows(decision, [4, 1]);
        Refuses(decision, [5, 0], "at least 1");
        Refuses(decision, [2, 2], "add up to 4, not 5");
        Refuses(decision, [5], "1 amounts for 2 recipients");
        FallsBackTo(decision, [3, 2]);
    }

    [Fact]
    public void Distribute_OfCombatDamage_IsJudgedByTheCombatRule()
    {
        // CR 510.1 — a creature's combat damage among what blocks it; with
        // trample, lethal to each blocker before the rest goes on (CR 702.19b).
        var attacker = (Permanent)_bears;
        var choice = new CombatDamageChoice(attacker, 4,
            [new CombatDamageRecipient(_theirs, 2), new CombatDamageRecipient(_game.Bob, null)], Trample: true);
        var decision = new Distribute(Alice, Because(DecisionReason.CombatDamage), choice.Total, [_theirs, _game.Bob]) { Combat = choice };

        Allows(decision, [2, 2]);
        Allows(decision, [4, 0]);
        Refuses(decision, [1, 3], "not a legal assignment");
        Refuses(decision, [2, 1], "not a legal assignment");
        Allows(decision, decision.Fallback);
        decision.Fallback.Should().Equal(CombatDamageAssignment.DefaultDivision(choice));
    }

    [Fact]
    public void ChooseNumber_AllowsFromItsLeastToItsMost()
    {
        var open = new ChooseNumber(Alice, Because(DecisionReason.X));
        Allows(open, 0);
        Allows(open, 1000);
        Refuses(open, -1, "less than 0");
        FallsBackTo(open, 0);

        var bounded = new ChooseNumber(Alice, Because(DecisionReason.X), Min: 1, Max: 3);
        Allows(bounded, 3);
        Refuses(bounded, 4, "more than 3");
        Refuses(bounded, 0, "less than 1");
        FallsBackTo(bounded, 1);
    }

    [Fact]
    public void ChooseName_NeedsAName_AndFallsBackToTheFirstSuggested()
    {
        var decision = new ChooseName(Alice, Because(DecisionReason.CardName), ["", "Shock", "Island"]) { Default = "Plains" };

        Allows(decision, "Counterspell");
        Refuses(decision, " ", "no card is named");
        FallsBackTo(decision, "Shock");
        new ChooseName(Alice, Because(DecisionReason.CardName), []) { Default = "Plains" }.Fallback.Should().Be("Plains");
    }

    [Fact]
    public void ChooseName_IsJudgedByTheCardData()
    {
        // CR 201.4
        var nonland = new ChooseName(Alice, Because(DecisionReason.CardName), [], NonlandOnly: true);

        Allows(nonland, "Lightning Bolt");
        Refuses(nonland, "Island", "not the name of a nonland card");
        Refuses(nonland, "No Such Card", "not the name of a nonland card");
        // Nothing seen and nothing given: naming nothing is what is left.
        Allows(nonland, "");
        FallsBackTo(nonland, "");
    }

    // ── The game's own procedure ────────────────────────────────────────

    [Fact]
    public void ChoosePriorityAction_FallsBackToPassing()
    {
        var decision = new ChoosePriorityAction(Alice, Because(DecisionReason.Priority));

        decision.Fallback.Should().BeSameAs(PriorityAction.Pass);
        Allows(decision, PriorityAction.Pass);
        Refuses(decision, null!, "no action");
    }

    [Fact]
    public void ChooseMulligan_FallsBackToKeeping()
    {
        var decision = new ChooseMulligan(Alice, Because(DecisionReason.Mulligan), [_bolt], MulligansTaken: 1);

        FallsBackTo(decision, MulliganDecision.Keep);
        Allows(decision, MulliganDecision.Mulligan);
        Refuses(decision, (MulliganDecision)7, "neither keep nor mulligan");
    }

    [Fact]
    public void ChooseTargets_AllowsCandidatesOnly_BetweenTheRequestsBounds()
    {
        // CR 601.2c
        var request = new TargetRequest("up to two target creatures", 1, 2, new object[] { _bears, _elves, _theirs });
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request);

        Allows(decision, [_theirs]);
        Allows(decision, [_bears, _elves]);
        Refuses(decision, [], "at least 1");
        Refuses(decision, [_bears, _elves, _theirs], "at most 2");
        Refuses(decision, [_bolt], "not a candidate");
        FallsBackTo(decision, [_bears]);
    }

    [Fact]
    public void ChooseTargets_OfAnAnnouncement_MayBackOut_AndFallsBackToThat()
    {
        // CR 601.2c / 732.1
        var request = new TargetRequest("two target creatures", 2, 2, new object[] { _bears, _elves, _theirs });
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request) { MayBackOut = true };

        Allows(decision, [_bears, _elves]);
        Allows(decision, []);
        Refuses(decision, [_bolt], "not a candidate");
        Refuses(decision, [_bears, _elves, _theirs], "at most 2");
        FallsBackTo(decision, []);
    }

    [Fact]
    public void ChooseTargets_WithItsTerms_AndAKnownEmptyPool_AllowsNothing()
    {
        // CR 601.2c — an empty pool the engine worked out is "nothing to target".
        var request = new TargetRequest("up to one target creature", 0, 1, []);
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request)
        {
            Terms = new TargetTerms(request.Spec, new TargetChooser(Alice)),
        };

        Allows(decision, []);
        Refuses(decision, [_bears], "is not a legal target for 'up to one target creature'");
    }

    [Fact]
    public void ChooseTargets_WithAnUnknownPool_JudgesEachPickOnItsOwn()
    {
        // CR 115.5 — no pool can be worked out; a spell still can't target itself.
        var request = new TargetRequest("new target", 0, 1, []);
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request)
        {
            Terms = new TargetTerms(request.Spec, new TargetChooser(Alice) { Self = _bolt }) { PoolUnknown = true },
        };

        Allows(decision, [_bears]);
        Refuses(decision, [_bolt], "is not a legal target");
    }

    [Fact]
    public void ChooseTargets_AnyOtherTarget_RefusesTheOtherRequirementsPick()
    {
        // CR 601.2c
        var request = new TargetRequest("any other target", 1, 1, []);
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request)
        {
            Terms = new TargetTerms(request.Spec, new TargetChooser(Alice)) { PoolUnknown = true, Excluded = [_bears] },
        };

        Allows(decision, [_elves]);
        Refuses(decision, [_bears], "must be a different target");
    }

    [Fact]
    public void ChooseTargets_RefusesTargetsThatBreakTheRiderOnThemTogether()
    {
        // CR 601.2c — "with different mana value".
        var request = new TargetRequest(
            "any number of target creature cards with different mana value", 0, 3,
            new object[] { _bears, _theirs, _elves });
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request);

        Allows(decision, [_bears, _elves]);
        Refuses(decision, [_bears, _theirs], "rider on the targets together");
    }

    [Fact]
    public void ChooseTargets_ForACopy_TakesAllTheSlotsNewTargetsOrNone()
    {
        // CR 707.10 / 115.7
        var request = new TargetRequest("two target creatures", 0, 2, new object[] { _bears, _elves, _theirs })
        {
            CopyRetarget = new SpellCopyRetarget(_bolt, [_bears, _elves], 0, 1),
        };
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request);

        Allows(decision, []);
        Allows(decision, [_elves, _theirs]);
        Refuses(decision, [_theirs], "either none or 2");
        FallsBackTo(decision, []);
    }

    [Fact]
    public void ChooseTargets_OfACast_IsReversedOnAnIllegalPick_AlsoWhenNoneIsNeeded()
    {
        // CR 732.1
        var request = new TargetRequest("up to one target creature", 0, 1, new object[] { _bears });
        var decision = Announcing(request);

        decision.Invoking(d => d.Corrected([_bolt])).Should().Throw<InvalidOperationException>().WithMessage(
            "Cannot cast Shock: Lightning Bolt is not a legal target for 'up to one target creature' (CR 601.2c).");
        decision.Accepted([]).Should().BeEmpty();
    }

    [Fact]
    public void ChooseTargets_OfACast_WithoutTheTargetsItNeeds_IsReversed()
    {
        // CR 601.2c
        var decision = Announcing(new TargetRequest("target creature", 1, 1, new object[] { _bears }));

        Allows(decision, []);
        decision.Invoking(d => d.Accepted([])).Should().Throw<InvalidOperationException>()
            .WithMessage("*needs 1, agent provided 0*");
    }

    [Fact]
    public void ChooseTargets_OfATrigger_AsksAgain_ThenKeepsTheLegalPicksAndFillsTheRest()
    {
        // CR 603.3d
        var request = new TargetRequest("two target creatures", 2, 2, new object[] { _bears, _elves, _theirs });
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request)
        {
            Terms = new TargetTerms(request.Spec, new TargetChooser(Alice))
            {
                OnIllegal = OnIllegalTargets.AskAgainThenFill,
            },
        };

        decision.AsksAgain.Should().Be(1);
        decision.Corrected([_theirs, _bolt]).Should().Equal(_theirs, _bears);
    }

    private ChooseTargets Announcing(TargetRequest request) =>
        new(Alice, Because(DecisionReason.Targets), request)
        {
            MayBackOut = true,
            Terms = new TargetTerms(request.Spec, new TargetChooser(Alice))
            {
                OnIllegal = OnIllegalTargets.ReverseAction,
                Action = "cast Shock",
                Rule = "CR 601.2c",
            },
        };

    [Fact]
    public void Pay_IsJudgedByThePlanItIsAnsweredWith_AndBackingOutIsAlwaysAllowed()
    {
        // CR 601.2g-h — Alice's one mana source is her Elves: {1}{G} cannot be
        // paid, {G} can.
        var decision = new Pay(Alice, Because(DecisionReason.Mana), TestPayments.Request(Alice, "{1}{G}", _bolt));

        Allows(decision, PaymentAnswer.Cancelled);
        Refuses(decision, decision.Request.AnswerFrom([_elves]), "does not pay");
        Refuses(decision, PaymentAnswer.Of(PaymentPlan.Empty), "does not pay");
        decision.Fallback.Should().BeSameAs(PaymentAnswer.Cancelled, "nothing pays for a person: with no proposal, the cast is backed out");
        Allows(decision, decision.Fallback);

        var automatic = new Pay(Alice, Because(DecisionReason.Mana), TestPayments.Request(Alice, "{G}", _bolt));
        Allows(automatic, automatic.Request.AnswerFrom([_elves]));
        automatic.Fallback.Should().BeSameAs(PaymentAnswer.Proposed, "the engine's own payment");
        Allows(automatic, automatic.Fallback);
    }

    [Fact]
    public void DeclareAttackers_AllowsEligibleAttackersOnce_AndFallsBackToNoAttack()
    {
        // CR 508.1
        var (bears, elves) = ((Permanent)_bears, (Permanent)_elves);
        var decision = new DeclareAttackers(Alice, Because(DecisionReason.Attackers),
            new AttackRequest(Alice, [bears], _game.Game.Players));

        Allows(decision, new CombatPlan([new AttackerDeclaration(bears, _game.Bob)]));
        Refuses(decision, new CombatPlan([new AttackerDeclaration(elves, _game.Bob)]), "can't attack");
        Refuses(decision, new CombatPlan([new AttackerDeclaration(bears, _game.Bob), new AttackerDeclaration(bears, _game.Carol)]), "more than once");
        decision.Fallback.Should().BeSameAs(CombatPlan.None);
        Allows(decision, decision.Fallback);
    }

    [Fact]
    public void DeclareBlockers_AllowsEligibleBlockersOnAttackers_AndFallsBackToNoBlock()
    {
        // CR 509.1
        var (bears, elves, theirs) = ((Permanent)_bears, (Permanent)_elves, (Permanent)_theirs);
        var decision = new DeclareBlockers(Alice, Because(DecisionReason.Blockers),
            new BlockRequest(Alice, [theirs], [bears]));

        Allows(decision, new BlockPlan([new BlockerDeclaration(bears, theirs)]));
        Refuses(decision, new BlockPlan([new BlockerDeclaration(elves, theirs)]), "can't block");
        Refuses(decision, new BlockPlan([new BlockerDeclaration(bears, elves)]), "is not attacking");
        decision.Fallback.Should().BeSameAs(BlockPlan.None);
        Allows(decision, decision.Fallback);
    }

    [Fact]
    public void YesNo_FallsBackToNo()
    {
        var decision = new YesNo(Alice, new DecisionContext(DecisionReason.May, "Draw a card?"));

        decision.Fallback.Should().BeFalse("what may be done may be left undone");
        Allows(decision, true);
    }

    [Fact]
    public void ADeclarativeChoice_IsJudgedByItsRequest()
    {
        var pick = new DeclarativeChoice(Alice, Because(DecisionReason.Declarative),
            new ChoiceRequest(ChoiceKind.PickN, "sacrifice two", 2, 2, new object[] { _bears, _elves, _bolt }));
        Allows(pick, [_bolt, _bears]);
        Refuses(pick, [_bolt], "1 chosen, 2 needed");
        Refuses(pick, [_bolt, _theirs], "not one of the options");
        FallsBackTo(pick, [_bears, _elves]);

        var may = new DeclarativeChoice(Alice, Because(DecisionReason.Declarative),
            new ChoiceRequest(ChoiceKind.YesNo, "you may draw", 0, 1, Array.Empty<object>()));
        may.Fallback.Should().BeEmpty("no");
        Allows(may, [true]);

        var order = new DeclarativeChoice(Alice, Because(DecisionReason.Declarative),
            new ChoiceRequest(ChoiceKind.Order, "order", 2, 2, new object[] { _bears, _elves }));
        Refuses(order, [_bears], "1 chosen, 2 needed");
        FallsBackTo(order, [_bears, _elves]);
    }

    // ── What a remote seat's command is judged by (#4610) ───────────────

    [Fact]
    public void ChooseTargets_TakesTheSameTargetOnce()
    {
        var request = new TargetRequest("two target creatures", 0, 2, [_bears, _elves]);
        var decision = new ChooseTargets(Alice, Because(DecisionReason.Targets), request);

        Allows(decision, [_bears, _elves]);
        Refuses(decision, [_bears, _bears], "the same target twice");
    }

    [Fact]
    public void ChooseOrder_TakesAnItemAsOftenAsItIsOffered()
    {
        // CR 603.2 — an ability that triggered twice is ordered twice.
        var decision = new ChooseOrder<ICard>(Alice, Because(DecisionReason.Declarative), [_bears, _bears, _elves]);

        Allows(decision, [_elves, _bears, _bears]);
        FallsBackTo(decision, [_bears, _bears, _elves]);
        Refuses(decision, [_bears, _elves, _elves], "the same option twice");
    }

    [Fact]
    public void ADeclarativeChoice_OfWhatToTap_MustPayTheCost()
    {
        var weak = (Permanent)_elves;
        var strong = (Permanent)_bears;
        var decision = new DeclarativeChoice(Alice, Because(DecisionReason.Declarative),
            new ChoiceRequest(ChoiceKind.PickN, "tap", Min: 1, Max: 2, Candidates: [weak, strong])
            {
                Tap = TapRequirement.PowerAtLeast(2),
            });

        Allows(decision, [strong]);
        Refuses(decision, [weak], "total power 1");
        FallsBackTo(decision, [strong]);
    }

    // ── The record as a whole ───────────────────────────────────────────

    [Fact]
    public void EveryRecord_FallsBackToAnAnswerItsOwnCheckAllows()
    {
        var bears = (Permanent)_bears;
        var cards = new ICard[] { _bears, _elves };
        Decision[] samples =
        [
            new YesNo(Alice, Because(DecisionReason.May)),
            new ChooseOne<ICard>(Alice, Because(DecisionReason.LibrarySearch), cards),
            new ChooseSome<ICard>(Alice, Because(DecisionReason.Sacrifice), cards, 1, 2),
            new ChooseOrder<ICard>(Alice, Because(DecisionReason.OrderFromHand), cards),
            new ChooseOption(Alice, Because(DecisionReason.Modes), ["a", "b"]),
            new Distribute(Alice, Because(DecisionReason.DivideDamage), 3, [_bears, _elves]),
            new ChooseNumber(Alice, Because(DecisionReason.X), Min: 1),
            new ChooseName(Alice, Because(DecisionReason.CardName), ["Shock"]),
            new Separate(Alice, Because(DecisionReason.Scry), cards),
            new DeclarativeChoice(Alice, Because(DecisionReason.Declarative),
                new ChoiceRequest(ChoiceKind.PickOne, "one", 1, 1, new object[] { _bears })),
            new ChoosePriorityAction(Alice, Because(DecisionReason.Priority)),
            new ChooseMulligan(Alice, Because(DecisionReason.Mulligan), cards, 0),
            new ChooseTargets(Alice, Because(DecisionReason.Targets),
                new TargetRequest("target creature", 1, 1, new object[] { _bears })),
            new Pay(Alice, Because(DecisionReason.Mana), TestPayments.Request(Alice, "{G}")),
            new DeclareAttackers(Alice, Because(DecisionReason.Attackers),
                new AttackRequest(Alice, [bears], _game.Game.Players)),
            new DeclareBlockers(Alice, Because(DecisionReason.Blockers),
                new BlockRequest(Alice, [(Permanent)_theirs], [bears])),
        ];

        static Type Shape(Type type) => type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        var records = typeof(Decision).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(Decision)));

        samples.Select(s => Shape(s.GetType())).Should().BeEquivalentTo(records,
            "a new decision record needs a sample here and tests of its check above");
        foreach (var sample in samples)
            sample.CheckAnswer(sample.FallbackAnswer).Should().Be(DecisionCheck.Legal, sample.GetType().Name);
    }

    [Fact]
    public void EveryDecision_NamesItsPlayer_AndPrintsWithoutAskingTheGameAnything()
    {
        Decision decision = new ChooseTargets(Alice, new DecisionContext(DecisionReason.Targets, "Target creature")
        {
            SourceName = "Lightning Bolt",
        }, TargetRequest.For(TargetSpec.Matching("target creature",
            static _ => throw new InvalidOperationException("printing a decision gathers nothing"))));

        decision.For.Should().BeSameAs(Alice);
        decision.AnswerType.Should().Be(typeof(IReadOnlyList<object>));
        decision.ToString().Should().Be("seat 0 ChooseTargets (Targets) \"Target creature\"");
        decision.Context.SourceName.Should().Be("Lightning Bolt");
        new DecisionContext(DecisionReason.May) { Source = _bolt }.SourceName.Should().Be("Lightning Bolt");
    }
}
