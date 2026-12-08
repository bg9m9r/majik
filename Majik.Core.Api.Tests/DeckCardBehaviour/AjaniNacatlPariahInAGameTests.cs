using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3685 — every printed line of Ajani, Nacatl Pariah // Ajani, Nacatl Avenger
/// in a real game through the facade.
/// <para>Front: "When Ajani enters, create a 2/1 white Cat Warrior creature
/// token." / "Whenever one or more other Cats you control die, you may exile
/// Ajani, then return him to the battlefield transformed under his owner's
/// control."</para>
/// <para>Back (loyalty 3): "+2: Put a +1/+1 counter on each Cat you control."
/// / "0: Create a 2/1 white Cat Warrior creature token. When you do, if you
/// control a red permanent other than Ajani, he deals damage equal to the
/// number of creatures you control to any target." / "−4: Each opponent
/// chooses an artifact, a creature, an enchantment, and a planeswalker from
/// among the nonland permanents they control, then sacrifices the rest."</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class AjaniNacatlPariahInAGameTests
{
    private const string Ajani = "Ajani, Nacatl Pariah";
    private const string Avenger = "Ajani, Nacatl Avenger";
    private const string Token = "Cat Warrior";
    private const string Bolt = "Lightning Bolt";
    private const string Swiftspear = "Monastery Swiftspear";

    private static string[] Lands(params string[] more) => ["Plains", "Plains", "Mountain", "Mountain", .. more];

    private static List<Permanent> Permanents(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<Permanent>().ToList();

    private static List<Permanent> Cats(Majik.Core.Players.Player p) =>
        Permanents(p).Where(c => c.Name == Token).ToList();

    private static CardSnapshotDto Shown(LiveTable t, ICard card) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players
            .SelectMany(p => p.Battlefield.Cards.Concat(p.Graveyard.Cards).Concat(p.Exile.Cards))
            .Single(c => c.InstanceId == card.InstanceId);

    private static ActivateLoyaltyAbilityCommand Loyalty(ICard card, int change) =>
        new(card.InstanceId,
            ((Permanent)card).EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == change).Id);

    private static bool Back(ICard card) => card is Card { MdfcState.IsBackFace: true };

    /// <summary>The "you may exile Ajani" prompts seen.</summary>
    private static int MayPrompts(LiveTable t) =>
        t.Prompts.Count(p => p.YesNoView?.Question.Contains("Exile Ajani", StringComparison.Ordinal) == true);

    /// <summary>Alice casts Ajani, then Bolts her own Cat token, so Ajani
    /// returns as the Avenger; then <paramref name="then"/> runs, one command
    /// at each of her main-phase priorities with an empty stack.</summary>
    private static async Task<(LiveTable Table, ICard Ajani)> AsAvenger(
        string[]? aliceBoard = null,
        string[]? bobBoard = null,
        Action<LiveTable>? setUp = null,
        params Func<LiveTable, ICard, GameCommand?>[] then)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, Bolt], Battlefield: Lands(aliceBoard ?? [])),
            new Seat(Battlefield: bobBoard ?? []));
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);
        var bolt = t.In(t.Alice, ZoneType.Hand, Bolt);
        setUp?.Invoke(t);

        var steps = new List<Func<GameCommand?>>
        {
            () => LiveTable.Cast(ajani),
            () =>
            {
                t.TargetOrder.Enqueue(Cats(t.Alice)[0].InstanceId);
                return LiveTable.Cast(bolt);
            },
        };
        steps.AddRange(then.Select(s => (Func<GameCommand?>)(() => s(t, ajani))));
        await t.RunAsync(t.InMain(steps.ToArray()));
        return (t, ajani);
    }

    [Fact]
    public async Task Enters_CreatesA_2_1_WhiteCatWarriorToken()
    {
        var t = LiveTable.Create(new Seat(Hand: [Ajani], Battlefield: Lands()), new Seat());
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ajani)));

        t.Problems.Should().BeEmpty();
        ajani.Zone.Should().Be(ZoneType.Battlefield);
        var shown = Shown(t, ajani);
        shown.Name.Should().Be(Ajani);
        shown.Types.Should().Equal("Creature");
        shown.Subtypes.Should().BeEquivalentTo("Cat", "Warrior");
        shown.Colors.Should().Equal("White");
        (shown.Power, shown.Toughness).Should().Be((1, 2));

        var token = Cats(t.Alice).Should().ContainSingle().Subject;
        token.IsToken.Should().BeTrue();
        var tokenShown = Shown(t, token);
        tokenShown.Types.Should().Equal("Creature");
        tokenShown.Subtypes.Should().BeEquivalentTo("Cat", "Warrior");
        tokenShown.Colors.Should().Equal("White");
        (tokenShown.Power, tokenShown.Toughness).Should().Be((2, 1));
    }

    [Fact]
    public async Task AnotherCatDies_Accepted_AjaniReturnsTransformed_WithThreeLoyalty()
    {
        var zonesSeen = new List<ZoneType>();
        var (t, ajani) = await AsAvenger(setUp: t =>
            t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
            {
                if (e.Card.Name is Ajani or Avenger) zonesSeen.Add(e.ToZone);
            }));

        t.Problems.Should().BeEmpty();
        MayPrompts(t).Should().Be(1);
        ajani.Zone.Should().Be(ZoneType.Battlefield);
        Back(ajani).Should().BeTrue();
        zonesSeen.Should().ContainInOrder(ZoneType.Exile, ZoneType.Battlefield);
        var shown = Shown(t, ajani);
        shown.Name.Should().Be(Avenger);
        shown.Types.Should().Equal("Planeswalker");
        shown.Subtypes.Should().BeEquivalentTo("Ajani");
        shown.Colors.Should().BeEquivalentTo("Red", "White");
        shown.ManaValue.Should().Be(2, "CR 712.8e: the front face's mana value");
        shown.Loyalty.Should().Be(3);
        shown.Power.Should().BeNull();
        shown.Abilities.Should().NotContain(a => a.Kind == "Triggered", "the triggers are the front face's");
        ((Permanent)ajani).EffectiveAbilities.OfType<LoyaltyAbility>()
            .Select(a => a.LoyaltyChange).Should().BeEquivalentTo(new[] { 2, 0, -4 });
    }

    [Fact]
    public async Task AnotherCatDies_Declined_AjaniStaysAsHeIs()
    {
        var (t, ajani) = await AsAvenger(setUp: t => t.YesNoAnswer = false);

        t.Problems.Should().BeEmpty();
        MayPrompts(t).Should().Be(1);
        ajani.Zone.Should().Be(ZoneType.Battlefield);
        Back(ajani).Should().BeFalse();
        ajani.Name.Should().Be(Ajani);
    }

    [Fact]
    public async Task TwoOtherCatsDieAtOnce_TheAbilityTriggersOnce()
    {
        // CR 603.2c — Nausea's -1/-1 kills both 2/1 Cats in one
        // state-based event and leaves Ajani (1/2) alive.
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, "Nausea"],
                Battlefield: Lands("Swamp", "Forest", "Doubling Season")),
            new Seat());
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);
        var nausea = t.In(t.Alice, ZoneType.Hand, "Nausea");
        t.YesNoAnswer = false;
        var catsBefore = 0;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ajani),
            () => { catsBefore = Cats(t.Alice).Count; return LiveTable.Cast(nausea); }));

        t.Problems.Should().BeEmpty();
        catsBefore.Should().Be(2, "Doubling Season");
        Cats(t.Alice).Should().BeEmpty();
        ajani.Zone.Should().Be(ZoneType.Battlefield);
        MayPrompts(t).Should().Be(1, "one or more Cats dying at once is one trigger (CR 603.2c)");
    }

    [Fact]
    public async Task AjaniAndTheCatDieTogether_NothingReturns()
    {
        var t = LiveTable.Create(new Seat(Hand: [Ajani, "Pyroclasm"], Battlefield: Lands()), new Seat());
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);
        var clasm = t.In(t.Alice, ZoneType.Hand, "Pyroclasm");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ajani), () => LiveTable.Cast(clasm)));

        t.Problems.Should().BeEmpty();
        ajani.Zone.Should().Be(ZoneType.Graveyard);
        ajani.Name.Should().Be(Ajani);
        Cats(t.Alice).Should().BeEmpty();
    }

    [Fact]
    public async Task OpponentsCat_AndANonCat_DoNotTriggerIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Bolt, Bolt], Battlefield: Lands(Ajani, "Grizzly Bears")),
            new Seat(Battlefield: ["Wild Nacatl"]));
        var ajani = t.In(t.Alice, ZoneType.Battlefield, Ajani);
        var bolts = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == Bolt).ToList();
        var theirCat = t.In(t.Bob, ZoneType.Battlefield, "Wild Nacatl");
        var myBear = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");

        await t.RunAsync(t.InMain(
            () => { t.TargetOrder.Enqueue(theirCat.InstanceId); return LiveTable.Cast(bolts[0]); },
            () => { t.TargetOrder.Enqueue(myBear.InstanceId); return LiveTable.Cast(bolts[1]); }));

        t.Problems.Should().BeEmpty();
        theirCat.Zone.Should().Be(ZoneType.Graveyard);
        myBear.Zone.Should().Be(ZoneType.Graveyard);
        MayPrompts(t).Should().Be(0);
        Back(ajani).Should().BeFalse();
    }

    [Fact]
    public async Task PlusTwo_PutsACounterOnEachCatYouControl()
    {
        var (t, ajani) = await AsAvenger(
            aliceBoard: ["Wild Nacatl", Swiftspear],
            bobBoard: ["Wild Nacatl"],
            then: (_, a) => Loyalty(a, 2));

        t.Problems.Should().BeEmpty();
        ((Permanent)ajani).GetEffectiveLoyalty().Should().Be(5);
        var mine = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Wild Nacatl");
        mine.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, Swiftspear))
            .Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "not a Cat");
        ((Permanent)t.In(t.Bob, ZoneType.Battlefield, "Wild Nacatl"))
            .Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "not yours");
    }

    [Fact]
    public async Task PlusTwo_CountsACatYouControlButDoNotOwn()
    {
        var t = LiveTable.Create(
            // Zealous Conscripts takes the Cat (Traitorous Blood is refused since #4839:
            // its template drops "Untap it.").
            new Seat(Hand: [Ajani, Bolt, "Zealous Conscripts"], Battlefield: Lands("Mountain", "Mountain", "Mountain", "Mountain")),
            new Seat(Battlefield: ["Wild Nacatl"]));
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);
        var bolt = t.In(t.Alice, ZoneType.Hand, Bolt);
        var treason = t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts");
        var theirs = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Wild Nacatl");
        Majik.Core.Players.Player? controller = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ajani),
            () => { t.TargetOrder.Enqueue(Cats(t.Alice)[0].InstanceId); return LiveTable.Cast(bolt); },
            () => { t.TargetOrder.Enqueue(theirs.InstanceId); return LiveTable.Cast(treason); },
            () => { controller = theirs.Controller; return Loyalty(ajani, 2); }));

        t.Problems.Should().BeEmpty();
        controller.Should().BeSameAs(t.Alice);
        theirs.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "Alice controls it (CR 108.4)");
    }

    [Fact]
    public async Task AjaniKilledInResponse_DoesNotComeBack()
    {
        // CR 400.7 — "exile Ajani" finds only the permanent that triggered.
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, Bolt, Bolt], Battlefield: Lands()),
            new Seat());
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);
        var bolts = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == Bolt).ToList();
        var step = 0;

        await t.RunAsync(_ =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (step == 0 && t.StackCount == 0) { step++; return LiveTable.Cast(ajani); }
            if (step == 1 && t.StackCount == 0 && Cats(t.Alice).Count == 1)
            {
                step++;
                t.TargetOrder.Enqueue(Cats(t.Alice)[0].InstanceId);
                return LiveTable.Cast(bolts[0]);
            }
            // The Cat is dead and Ajani's trigger is on the stack.
            if (step == 2 && t.StackCount == 1 && Cats(t.Alice).Count == 0)
            {
                step++;
                t.TargetOrder.Enqueue(ajani.InstanceId);
                return LiveTable.Cast(bolts[1]);
            }
            return null;
        });

        t.Problems.Should().BeEmpty();
        step.Should().Be(3);
        ajani.Zone.Should().Be(ZoneType.Graveyard);
        Back(ajani).Should().BeFalse();
    }

    [Fact]
    public async Task CatDiesInCombat_TheAvengerReturnsOutOfCombat_AndCanBeUsedThatTurn()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Ajani, "Wild Nacatl"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var ajani = t.In(t.Alice, ZoneType.Battlefield, Ajani);
        var nacatl = t.In(t.Alice, ZoneType.Battlefield, "Wild Nacatl");
        var bear = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.Attack.AddRange([ajani.InstanceId, nacatl.InstanceId]);
        t.Blocks.Add((bear.InstanceId, nacatl.InstanceId));
        var used = false;

        await t.RunAsync(_ =>
        {
            if (used || !t.AliceTurn || t.Facade.CurrentPhase != StateMachine.StepStateType.PostCombatMain
                || t.StackCount > 0) return null;
            used = true;
            return Loyalty(ajani, 0);
        });

        t.Problems.Should().BeEmpty();
        nacatl.Zone.Should().Be(ZoneType.Graveyard);
        Back(ajani).Should().BeTrue();
        used.Should().BeTrue();
        Cats(t.Alice).Should().ContainSingle("the Avenger's 0 resolved in the second main phase");
        t.Bob.LifeTotal.Should().Be(19, "Ajani's 1 combat damage was dealt before he left");
    }

    [Fact]
    public async Task Avenger_CanBeAttacked_AndLosesLoyalty()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, Bolt], Battlefield: Lands()),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);
        var bolt = t.In(t.Alice, ZoneType.Hand, Bolt);
        var bear = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.BobAttacks.Add((bear.InstanceId, () => ajani.InstanceId));
        var step = 0;

        await t.RunAsync(_ =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || step > 1) return null;
            if (step++ == 0) return LiveTable.Cast(ajani);
            t.TargetOrder.Enqueue(Cats(t.Alice)[0].InstanceId);
            return LiveTable.Cast(bolt);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.BobHadATurn.Should().BeTrue();
        ((Permanent)ajani).GetEffectiveLoyalty().Should().Be(1);
        t.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task Avenger_IsNotACreature_ToADamageSweeper()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, Bolt, "Pyroclasm"], Battlefield: Lands("Mountain", "Mountain")),
            new Seat());
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);
        var bolt = t.In(t.Alice, ZoneType.Hand, Bolt);
        var clasm = t.In(t.Alice, ZoneType.Hand, "Pyroclasm");

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ajani),
            () => { t.TargetOrder.Enqueue(Cats(t.Alice)[0].InstanceId); return LiveTable.Cast(bolt); },
            () => LiveTable.Cast(clasm)));

        t.Problems.Should().BeEmpty();
        clasm.Zone.Should().Be(ZoneType.Graveyard);
        ajani.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)ajani).GetEffectiveLoyalty().Should().Be(3);
    }

    [Fact]
    public async Task TwoAvengers_TheLegendRuleOffersTheOneWithMoreLoyaltyFirst()
    {
        // CR 704.5j — the controller chooses; the first candidate is the better one.
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, Ajani, Bolt, Bolt, "Shock"],
                Battlefield: Lands("Plains", "Plains", "Mountain", "Mountain")),
            new Seat());
        var first = t.Alice.Zones.Hand.GetCards().First(c => c.Name == Ajani);
        var second = t.Alice.Zones.Hand.GetCards().Last(c => c.Name == Ajani);
        var bolts = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == Bolt).ToList();
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        GameCommand At(ICard spell, Guid target)
        {
            t.TargetOrder.Enqueue(target);
            return LiveTable.Cast(spell);
        }

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(first),
            () => At(bolts[0], Cats(t.Alice)[0].InstanceId),
            () => At(shock, first.InstanceId),
            () => LiveTable.Cast(second),
            () => At(bolts[1], Cats(t.Alice)[0].InstanceId)));

        t.Problems.Should().BeEmpty();
        first.Zone.Should().Be(ZoneType.Graveyard, "it had 1 loyalty against 3");
        second.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task Zero_WithoutAnotherRedPermanent_OnlyMakesTheToken()
    {
        // No Mountain on the battlefield is a red permanent: lands are colorless.
        var (t, ajani) = await AsAvenger(then: (_, a) => Loyalty(a, 0));

        t.Problems.Should().BeEmpty();
        ((Permanent)ajani).GetEffectiveLoyalty().Should().Be(3);
        Cats(t.Alice).Should().ContainSingle();
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task Zero_WithAnotherRedPermanent_DealsDamageEqualToYourCreatures()
    {
        var (t, _) = await AsAvenger(
            aliceBoard: [Swiftspear, "Wild Nacatl"],
            then: (_, a) => Loyalty(a, 0));

        t.Problems.Should().BeEmpty();
        // Swiftspear, Wild Nacatl and the new token.
        Cats(t.Alice).Should().ContainSingle();
        t.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task Zero_DamageCanBeAimedAtACreature()
    {
        var (t, _) = await AsAvenger(
            aliceBoard: [Swiftspear],
            bobBoard: ["Wild Nacatl"],
            then: (t, a) =>
            {
                t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Wild Nacatl").InstanceId);
                return Loyalty(a, 0);
            });

        t.Problems.Should().BeEmpty();
        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Wild Nacatl");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task MinusFour_OpponentKeepsOneOfEachType_AndSacrificesTheRest()
    {
        // Leyline of Sanctity: they have hexproof, and the ability targets no one.
        string[] bob = ["Wild Nacatl", Swiftspear, "Ornithopter", "Mind Stone", "Blood Moon", "Leyline of Sanctity", "Wastes"];
        var (t, ajani) = await AsAvenger(
            aliceBoard: ["Doubling Season", "Grizzly Bears"],
            bobBoard: bob,
            setUp: t => t.PreferNames.AddRange(["Mind Stone", Swiftspear, "Blood Moon"]),
            then: (_, a) => Loyalty(a, -4));

        t.Problems.Should().BeEmpty();
        ((Permanent)ajani).GetEffectiveLoyalty().Should().Be(2, "Doubling Season: 6 on entry, minus 4");
        Permanents(t.Bob).Select(p => p.Name).Should()
            .BeEquivalentTo("Mind Stone", Swiftspear, "Blood Moon", "Wastes");
        t.Bob.Zones.Graveyard.GetCards().Select(c => c.Name)
            .Should().Contain(new[] { "Wild Nacatl", "Ornithopter", "Leyline of Sanctity" });
        Permanents(t.Alice).Select(p => p.Name).Should().Contain("Grizzly Bears", "only opponents sacrifice");
    }

    [Fact]
    public async Task DoublingSeason_DoublesTheTokenAndTheLoyalty()
    {
        var (t, ajani) = await AsAvenger(aliceBoard: ["Doubling Season"]);

        t.Problems.Should().BeEmpty();
        Back(ajani).Should().BeTrue();
        ((Permanent)ajani).GetEffectiveLoyalty().Should().Be(6);
        Cats(t.Alice).Should().ContainSingle("two were made and one was Bolted");
    }

    [Fact]
    public async Task Avenger_DoesNotTriggerAgain_AndIsTheFrontCardOnceItDies()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, Bolt, Bolt, Bolt], Battlefield: Lands("Mountain", "Mountain")),
            new Seat());
        var ajani = t.In(t.Alice, ZoneType.Hand, Ajani);
        var bolts = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == Bolt).ToList();
        GameCommand BoltAt(int i, Guid target)
        {
            t.TargetOrder.Enqueue(target);
            return LiveTable.Cast(bolts[i]);
        }

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ajani),
            () => BoltAt(0, Cats(t.Alice)[0].InstanceId),
            () => Loyalty(ajani, 0),
            () => BoltAt(1, Cats(t.Alice)[0].InstanceId),
            () => BoltAt(2, ajani.InstanceId)));

        t.Problems.Should().BeEmpty();
        MayPrompts(t).Should().Be(1, "the second Cat died with the Avenger's face up");
        ajani.Zone.Should().Be(ZoneType.Graveyard, "3 damage removed its 3 loyalty counters");
        Back(ajani).Should().BeFalse("CR 712.8a");
        ajani.Name.Should().Be(Ajani);
    }

    [Fact]
    public async Task AvengerAndASecondPariah_CoexistUnderTheLegendRule()
    {
        // CR 704.5j — the two faces have different names.
        var t = LiveTable.Create(
            new Seat(Hand: [Ajani, Bolt, Ajani], Battlefield: Lands("Plains", "Plains")),
            new Seat());
        var first = t.Alice.Zones.Hand.GetCards().First(c => c.Name == Ajani);
        var second = t.Alice.Zones.Hand.GetCards().Last(c => c.Name == Ajani);
        var bolt = t.In(t.Alice, ZoneType.Hand, Bolt);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(first),
            () => { t.TargetOrder.Enqueue(Cats(t.Alice)[0].InstanceId); return LiveTable.Cast(bolt); },
            () => LiveTable.Cast(second)));

        t.Problems.Should().BeEmpty();
        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(ZoneType.Battlefield);
        Back(first).Should().BeTrue();
        Back(second).Should().BeFalse();
    }
}
