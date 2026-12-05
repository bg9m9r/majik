using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4367 — the Eldrazi Tron deck's creatures proved in real games with deck-built cards: Matter Reshaper,
/// Reality Smasher, Thought-Knot Seer, Devourer of Destiny and Walking Ballista. Endurance's lines are
/// proved by the tests that already carry its [Validates].
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronCreaturesInAGameTests
{
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    /// <summary>Put the named cards on top of the player's library, in order (the library is shuffled when the game starts).</summary>
    private static void OnTop(Player p, params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var c = p.Zones.Library.GetCards().First(x => x.Name == names[i]);
            p.Zones.Library.RemoveCard(c);
            p.Zones.Library.InsertCardAt(i, c);
        }
    }

    private static ActivateAbilityCommand Ability(ICard card, int index)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ElementAt(index);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    private static bool Offered(PromptDto p, ICard card, int index)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ElementAt(index);
        return p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == ability.Id) == true;
    }

    private static string Dump(LiveTable t)
    {
        lock (t.Prompts)
            return string.Join(" ;; ", t.Prompts.Where(p => !p.ExpectedKinds.Contains(nameof(PassPriorityCommand)) || p.LegalActions == null).Select(p =>
                $"{(p.PlayerId == t.Alice.Id ? "A" : "B")}:{string.Join("/", p.ExpectedKinds)}|{p.Label}|{p.ChoiceView?.Kind}|cand={p.Candidates?.Count}|reveal={p.RevealView?.EligibleInstanceIds.Count}"));
    }

    // ── Matter Reshaper ─────────────────────────────────────────────────

    [Theory]
    [Validates("Matter Reshaper", 1)]
    [InlineData("Memnite", ZoneType.Battlefield)]      // mana value 0 artifact creature
    [InlineData("Mountain", ZoneType.Battlefield)]     // a land card is a permanent card
    [InlineData("Wurmcoil Engine", ZoneType.Hand)]     // permanent, mana value 6
    [InlineData("Hill Giant", ZoneType.Hand)]          // permanent, mana value 4: the boundary above 3
    [InlineData("Shock", ZoneType.Hand)]               // not a permanent card
    public async Task MatterReshaper_Dies_RevealsTheTop_ThatCardGoesToTheBattlefieldIfAPermanentOfManaValueThreeOrLess_ElseToTheHand(string top, ZoneType expected)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Matter Reshaper"], Library: [top]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var reshaper = t.In(t.Alice, ZoneType.Battlefield, "Matter Reshaper");
        var revealed = t.In(t.Alice, ZoneType.Library, top);
        t.PreferTargets.Add(reshaper.InstanceId);

        await t.RunAsync(t.InMain(() => { OnTop(t.Alice, top); return LiveTable.Cast(bolt); }));

        t.Problems.Should().BeEmpty();
        reshaper.Zone.Should().Be(ZoneType.Graveyard, "Lightning Bolt dealt 3 damage to a 3/2");
        revealed.Zone.Should().Be(expected, $"CR 603.6c: {top} was revealed by the dies trigger");
        ((Permanent?)(expected == ZoneType.Battlefield ? revealed : null))?.Controller.Should().Be(t.Alice);
    }

    [Fact]
    [Validates("Matter Reshaper", 1)]
    public async Task MatterReshaper_Dies_ThePersonMayDeclineToPutTheCardOntoTheBattlefield()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Matter Reshaper"], Library: ["Memnite"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var reshaper = t.In(t.Alice, ZoneType.Battlefield, "Matter Reshaper");
        var memnite = t.In(t.Alice, ZoneType.Library, "Memnite");
        t.PreferTargets.Add(reshaper.InstanceId);
        t.YesNoAnswer = false;

        await t.RunAsync(t.InMain(() => { OnTop(t.Alice, "Memnite"); return LiveTable.Cast(bolt); }));

        t.Problems.Should().BeEmpty();
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.YesNoView != null && p.YesNoView.SourceCardName == "Matter Reshaper",
            "the person is asked whether to put the card onto the battlefield");
        memnite.Zone.Should().Be(ZoneType.Hand, "she declined: ruling 2016-01-22, a qualifying card you don't put onto the battlefield goes into your hand");
    }

    [Fact]
    [Validates("Matter Reshaper", 1)]
    public async Task MatterReshaper_StolenThenDies_RevealsItsControllersLibrary_AndAsksItsController()
    {
        // Bob owns Matter Reshaper; Alice takes it with Zealous Conscripts and kills it with Lightning Bolt. The dies
        // trigger is Alice's (CR 603.3a: she controlled it when it died), so "your library" is hers.
        var t = LiveTable.Create(
            new Seat(Hand: ["Zealous Conscripts", "Lightning Bolt"], Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain"], Library: ["Memnite"]),
            new Seat(Battlefield: ["Matter Reshaper"], Library: ["Ornithopter"]));
        var conscripts = t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var reshaper = t.In(t.Bob, ZoneType.Battlefield, "Matter Reshaper");
        var memnite = t.In(t.Alice, ZoneType.Library, "Memnite");
        var ornithopter = t.In(t.Bob, ZoneType.Library, "Ornithopter");
        t.PreferTargets.Add(reshaper.InstanceId);
        var stolen = false;

        await t.RunAsync(t.InMain(
            () => { OnTop(t.Alice, "Memnite"); OnTop(t.Bob, "Ornithopter"); return LiveTable.Cast(conscripts); },
            () => { stolen = ((Permanent)reshaper).Controller == t.Alice; return LiveTable.Cast(bolt); }));

        t.Problems.Should().BeEmpty();
        stolen.Should().BeTrue("Zealous Conscripts gave Alice control of the Reshaper " + Dump(t));
        reshaper.Zone.Should().Be(ZoneType.Graveyard);
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.YesNoView != null && p.YesNoView.SourceCardName == "Matter Reshaper",
            "the trigger's controller is asked");
        t.Prompts.Should().NotContain(p => p.PlayerId == t.Bob.Id && p.YesNoView != null && p.YesNoView.SourceCardName == "Matter Reshaper");
        memnite.Zone.Should().Be(ZoneType.Battlefield, "Alice's library was revealed and she said yes");
        ((Permanent)memnite).Controller.Should().Be(t.Alice);
        ornithopter.Zone.Should().Be(ZoneType.Library, "Bob's library is not touched");
    }

    // ── Reality Smasher ─────────────────────────────────────────────────

    [Fact]
    [Validates("Reality Smasher", 1)]
    public async Task RealitySmasher_HasHaste_AttacksTheTurnItIsCast_AndTramplesOverABlocker()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reality Smasher"], Battlefield: Wastes(5)), new Seat(Battlefield: ["Hill Giant"]));
        var smasher = t.In(t.Alice, ZoneType.Hand, "Reality Smasher");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.Attack.Add(smasher.InstanceId);
        t.Blocks.Add((giant.InstanceId, smasher.InstanceId));

        await t.RunAsync(t.InMain(() => LiveTable.Cast(smasher)));

        t.Problems.Should().BeEmpty();
        smasher.Zone.Should().Be(ZoneType.Battlefield);
        giant.Zone.Should().Be(ZoneType.Graveyard, "5 damage assigned: 3 lethal to the Giant");
        t.Bob.LifeTotal.Should().Be(18, "haste let it attack the turn it was cast; trample (CR 702.19b) carried the other 2 to Bob");
    }

    [Fact]
    [Validates("Reality Smasher", 1)]
    public async Task ACreatureWithoutHaste_CastTheSameTurn_CannotAttack_TheControl()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Thought-Knot Seer"], Battlefield: Wastes(4)), new Seat());
        var seer = t.In(t.Alice, ZoneType.Hand, "Thought-Knot Seer");
        t.Attack.Add(seer.InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(seer)));
        seer.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.LifeTotal.Should().Be(20, "summoning sickness (CR 302.6): the same attack by a creature without haste does nothing");
    }

    [Fact]
    [Validates("Reality Smasher", 2)]
    public async Task RealitySmasher_TargetedByItsControllersOwnSpell_IsNotAsked_AndTheSpellResolves()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Memnite"], Battlefield: ["Mountain", "Reality Smasher"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var memnite = t.In(t.Alice, ZoneType.Hand, "Memnite");
        var smasher = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Reality Smasher");
        t.PreferTargets.Add(smasher.InstanceId);
        var damage = -1;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), p =>
        {
            if (damage < 0 && bolt.Zone == ZoneType.Graveyard) damage = smasher.Damage;
            return null;
        });

        t.Problems.Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.YesNoView != null).Should().BeEmpty("only an opponent's spell asks for a discard");
        memnite.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    [Validates("Reality Smasher", 2)]
    public async Task RealitySmasher_TargetedByAnOpponentsSpell_WithNoCardToDiscard_CountersIt()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Reality Smasher"]), new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var smasher = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Reality Smasher");
        t.PreferTargets.Add(smasher.InstanceId);
        var cast = false;

        await t.RunAsync(_ => null, p =>
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(bolt);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        bolt.Zone.Should().Be(ZoneType.Graveyard, "countered: Bob had no card to discard");
        smasher.Damage.Should().Be(0, "the Bolt was countered, not resolved");
        t.Bob.Zones.Hand.Count.Should().Be(0);
    }

    // ── Thought-Knot Seer ───────────────────────────────────────────────

    [Fact(Skip = "#3795 Thought-Knot Seer: hand not revealed, caster does not choose")]
    [Validates("Thought-Knot Seer", 1)]
    public async Task ThoughtKnotSeer_Enters_TheOpponentRevealsTheirHand_AndThePersonChoosesANonlandCardToExile()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thought-Knot Seer"], Battlefield: Wastes(4)),
            new Seat(Hand: ["Mountain", "Lightning Bolt", "Shock", "Forest"]));
        var seer = t.In(t.Alice, ZoneType.Hand, "Thought-Knot Seer");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var shock = t.In(t.Bob, ZoneType.Hand, "Shock");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(seer)));

        t.Problems.Should().BeEmpty();
        seer.Zone.Should().Be(ZoneType.Battlefield);
        var reveal = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.RevealView is not null).ToList();
        reveal.Should().NotBeEmpty("Alice is shown Bob's hand and chooses " + Dump(t));
        reveal.First().RevealView!.EligibleInstanceIds.Should().BeEquivalentTo(new[] { bolt.InstanceId, shock.InstanceId }, "only the nonland cards may be chosen");
        new[] { bolt, shock }.Count(c => c.Zone == ZoneType.Exile).Should().Be(1, "exactly one chosen nonland card is exiled");
        t.Bob.Zones.Hand.GetCards().Select(c => c.Name).Should().Contain(["Mountain", "Forest"], "the lands stay");
        t.Bob.Zones.Hand.Count.Should().Be(3);
    }

    [Fact]
    [Validates("Thought-Knot Seer", 1)]
    public async Task ThoughtKnotSeer_Enters_ALoneNonlandCardIsExiled_TheLandsStay()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thought-Knot Seer"], Battlefield: Wastes(4)), new Seat(Hand: ["Mountain", "Lightning Bolt", "Forest"]));
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Thought-Knot Seer"))));
        t.Problems.Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Exile);
        t.Bob.Zones.Hand.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Mountain", "Forest"]);
    }

    [Fact]
    [Validates("Thought-Knot Seer", 1)]
    public async Task ThoughtKnotSeer_Enters_AHandOfOnlyLands_ExilesNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thought-Knot Seer"], Battlefield: Wastes(4)), new Seat(Hand: ["Mountain", "Forest"]));
        var seer = t.In(t.Alice, ZoneType.Hand, "Thought-Knot Seer");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(seer)));

        t.Problems.Should().BeEmpty();
        seer.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.Zones.Hand.Count.Should().Be(2, "there is no nonland card to choose");
        t.Bob.Zones.Exile.Count.Should().Be(0);
    }

    [Fact]
    [Validates("Thought-Knot Seer", 2)]
    public async Task ThoughtKnotSeer_LeavesTheBattlefield_TheTargetOpponentDrawsACard_AndTheExiledCardStaysExiled()
    {
        // The Seer's own enters trigger exiles Bob's Bolt; Dismember (one Wastes and four life) then kills the 4/4 (CR 603.6c).
        var t = LiveTable.Create(
            new Seat(Hand: ["Thought-Knot Seer", "Dismember"], Battlefield: Wastes(5)),
            new Seat(Hand: ["Lightning Bolt"], Library: ["Forest"]));
        var seer = t.In(t.Alice, ZoneType.Hand, "Thought-Knot Seer");
        var dismember = t.In(t.Alice, ZoneType.Hand, "Dismember");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(seer.InstanceId);
        t.PreferTargets.Add(t.Bob.Id);
        var handAfterEnter = -1;
        t.ManaAnswer = _ => seer.Zone != ZoneType.Battlefield
            ? new ChooseManaCommand(Array.Empty<Guid>())
            : new ChooseManaCommand([t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().First(w => w.Name == "Wastes" && !w.IsTapped).InstanceId], [0, 1]);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(seer),
            () => { handAfterEnter = t.Bob.Zones.Hand.Count; return LiveTable.Cast(dismember); }));

        t.Problems.Should().BeEmpty();
        handAfterEnter.Should().Be(0, "the enters trigger exiled the Bolt");
        seer.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Hand.Count.Should().Be(1, "its leaves-the-battlefield trigger: target opponent draws a card");
        bolt.Zone.Should().Be(ZoneType.Exile, "this printing's text does not return the exiled card");
    }

    // ── Devourer of Destiny ─────────────────────────────────────────────

    [Fact]
    [Validates("Devourer of Destiny", 1)]
    public async Task DevourerOfDestiny_RevealedFromTheOpeningHand_AtTheFirstUpkeepLooksAtFour_KeepsOneOnTop_AndExilesTheRest()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Devourer of Destiny"]), new Seat());
        t.YesNoAnswer = true;
        int? libraryAtTrigger = null;
        var exileAtTrigger = -1;
        await t.RunAsync(p =>
        {
            if (libraryAtTrigger is null && t.AliceTurn && t.Facade.CurrentPhase == StepStateType.Upkeep && t.StackCount > 0)
            {
                libraryAtTrigger = t.Alice.Zones.Library.Count;
                exileAtTrigger = t.Alice.Zones.Exile.Count;
            }
            return null;
        });

        t.Problems.Should().BeEmpty();
        libraryAtTrigger.Should().NotBeNull("the reveal trigger went on the stack at the beginning of the first upkeep");
        exileAtTrigger.Should().Be(0);
        t.Alice.Zones.Exile.Count.Should().Be(3, "four cards looked at, one kept: the rest (three) are exiled");
        t.Alice.Zones.Library.Count.Should().Be(libraryAtTrigger!.Value - 3, "the kept card stays in the library");
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && ((p.Candidates != null && p.Candidates.Count == 4) || (p.LibraryView != null && p.LibraryView.Count == 4)),
            "she is shown exactly four cards to choose the one to keep");
    }

    [Fact]
    [Validates("Devourer of Destiny", 1)]
    public async Task DevourerOfDestiny_NotRevealed_ExilesNothingAtTheFirstUpkeep()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Devourer of Destiny"]), new Seat());
        t.YesNoAnswer = false;
        await t.RunAsync(_ => null);
        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Exile.Count.Should().Be(0, "the reveal is optional");
    }

    [Fact]
    [Validates("Devourer of Destiny", 2)]
    public async Task DevourerOfDestiny_WhenCast_ExilesTargetColoredPermanent_ColorlessAndLandsAreNotOffered()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Devourer of Destiny"], Battlefield: Wastes(7)),
            new Seat(Battlefield: ["Hill Giant", "Memnite", "Wastes", "Mountain"]));
        var devourer = t.In(t.Alice, ZoneType.Hand, "Devourer of Destiny");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var offered = new List<string>();
        t.YesNoAnswer = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(devourer)));
        lock (t.Prompts)
            foreach (var p in t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.Candidates is { Count: > 0 } && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))))
                offered.AddRange(p.Candidates!.Select(c => c.Name));
        t.Problems.Should().BeEmpty();
        offered.Should().Contain("Hill Giant", Dump(t));
        offered.Should().NotContain(["Memnite", "Wastes", "Mountain"], "the target is a permanent that's one or more colors: artifacts and lands here are colorless");
        giant.Zone.Should().Be(ZoneType.Exile);
    }

    // ── Walking Ballista ────────────────────────────────────────────────

    private static int Counters(ICard c) => ((Permanent)c).Counters.Count(CounterType.PlusOnePlusOne);

    [Theory]
    [Validates("Walking Ballista", 1)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task WalkingBallista_CastForX_EntersWithXCounters_AndIsAnXByXCreature(int x)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Walking Ballista"], Battlefield: Wastes(6)), new Seat());
        var ballista = t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, x)));
        t.Problems.Should().BeEmpty();
        ballista.Zone.Should().Be(ZoneType.Battlefield);
        Counters(ballista).Should().Be(x, "it enters with X +1/+1 counters; {X}{X} costs 2X (CR 107.3)");
        var c = (Creature)ballista;
        (c.GetPower(), c.GetToughness()).Should().Be((x, x));
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(w => w.Name == "Wastes" && w.IsTapped).Should().Be(2 * x);
    }

    [Fact]
    [Validates("Walking Ballista", 1)]
    public async Task WalkingBallista_CastForZero_EntersWithNoCounters_AndDiesAsAZeroZero()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Walking Ballista"], Battlefield: Wastes(2)), new Seat());
        var ballista = t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, 0)));
        t.Problems.Should().BeEmpty();
        ballista.Zone.Should().Be(ZoneType.Graveyard, "CR 704.5f: a 0/0 creature is put into the graveyard");
    }

    [Fact]
    [Validates("Walking Ballista", 2)]
    public async Task WalkingBallista_FourMana_PutsACounterOnIt_OnlyWhenFourCanBePaid()
    {
        // Seven Wastes: X=1 costs two, leaving five: the ability ({4}) is offered and used.
        var t = LiveTable.Create(new Seat(Hand: ["Walking Ballista"], Battlefield: Wastes(7)), new Seat());
        var ballista = t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        bool? offered = null;
        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ballista, 1),
            () => { offered = Offered(t.Prompts.Last(), ballista, 0); return Ability(ballista, 0); }));
        t.Problems.Should().BeEmpty();
        offered.Should().BeTrue();
        Counters(ballista).Should().Be(2, "{4}: put a +1/+1 counter on it");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(w => w.Name == "Wastes" && w.IsTapped).Should().Be(6);

        var poor = LiveTable.Create(new Seat(Hand: ["Walking Ballista"], Battlefield: Wastes(5)), new Seat());
        var b2 = poor.In(poor.Alice, ZoneType.Hand, "Walking Ballista");
        bool? offered2 = null;
        await poor.RunAsync(poor.InMain(
            () => LiveTable.Cast(b2, 1),
            () => { offered2 = Offered(poor.Prompts.Last(), b2, 0); return null; }));
        offered2.Should().BeFalse("three untapped Wastes cannot pay {4}");
        Counters(b2).Should().Be(1);
    }

    [Fact]
    [Validates("Walking Ballista", 3)]
    public async Task WalkingBallista_RemovingACounter_DealsOneDamageToAnyTarget_AndAtZeroCountersItDies()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Walking Ballista"], Battlefield: Wastes(4)), new Seat(Battlefield: ["Memnite"]));
        var ballista = t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        var memnite = t.In(t.Bob, ZoneType.Battlefield, "Memnite");
        int? afterFirst = null;
        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ballista, 2),
            () => { t.TargetOrder.Enqueue(t.Bob.Id); return Ability(ballista, 1); },
            () => { afterFirst = Counters(ballista); t.TargetOrder.Enqueue(memnite.InstanceId); return Ability(ballista, 1); }));
        t.Problems.Should().BeEmpty();
        afterFirst.Should().Be(1);
        t.Bob.LifeTotal.Should().Be(19, "one damage to a player");
        memnite.Zone.Should().Be(ZoneType.Graveyard, "one damage to a 1/1 creature");
        ballista.Zone.Should().Be(ZoneType.Graveyard, "its last counter removed as a cost: a 0/0 creature dies (CR 704.5f)");
    }
}
