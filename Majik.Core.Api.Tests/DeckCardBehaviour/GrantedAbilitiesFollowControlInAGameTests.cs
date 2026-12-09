using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5204 — an ability a permanent was granted is that permanent's: "you" in it
/// is the player who controls the permanent now (CR 109.5, 113.8), and a
/// triggered one is controlled by the player who controlled it as it triggered
/// (CR 603.3a), or as it left the battlefield (CR 603.10a). Never the player
/// who controlled it when it got the ability. The control change here is Sower
/// of Temptation's, which lasts while Sower is on the battlefield. The class is
/// every grant (<c>GrantedAbilityPlayerCaptureGuardTests</c>).
/// </summary>
public sealed class GrantedAbilitiesFollowControlInAGameTests
{
    private static readonly string[] FourIslands = ["Island", "Island", "Island", "Island"];

    private static bool HasPriority(PromptDto p) => p.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    /// <summary>Kataki: "All artifacts have 'At the beginning of your upkeep,
    /// sacrifice this artifact unless you pay {1}.'" Bob takes Alice's
    /// Ornithopter on turn 2; from then on the tax is Bob's.</summary>
    [Fact]
    public async Task KatakisTax_OnAStolenArtifact_IsTheThiefsUpkeepAndTheThiefsCost()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Kataki, War's Wage", "Ornithopter", "Wastes"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var firings = new List<(string Upkeep, string Controller)>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (e.TriggeringEvent is StepStartedEvent step && ReferenceEquals(e.Ability.Source, thopter))
                firings.Add((step.Player!.Name, e.Ability.Controller.Name));
        });
        var cast = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(thopter.InstanceId);
            return LiveTable.Cast(sower);
        }

        // Alice, Bob (Sower), Alice, Bob.
        await t.RunAsync(_ => null, Bob, maxTurns: 4);

        t.Problems.Should().BeEmpty();
        thopter.Controller.Should().BeSameAs(t.Bob);
        firings.Should().Equal(("Alice", "Alice"), ("Bob", "Bob"));
        thopter.Zone.Should().Be(ZoneType.Battlefield, "each controller paid {1} on their own upkeep");
    }

    /// <summary>A leaves-the-battlefield ability looks back (CR 603.10a): it is
    /// the controller's as the permanent left, not the player it was made for.
    /// Bob takes Alice's creature and it dies. The printed ability stands for a
    /// granted one: the same object reads the move (a granted one, with Bob in
    /// control, is <c>GrantedLeavesTheBattlefieldTriggersInAGameTests</c>).</summary>
    [Fact]
    public async Task ADiesTrigger_OfAStolenCreature_IsTheThiefs()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Doomed Traveler", "Mountain"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var traveler = t.In(t.Alice, ZoneType.Battlefield, "Doomed Traveler");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var dies = new List<string>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, traveler)) dies.Add(e.Ability.Controller.Name);
        });
        bool cast = false, bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(traveler.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (bolted || t.StackCount > 0 || !HasPriority(p) || !ReferenceEquals(traveler.Controller, t.Bob)) return null;
            bolted = true;
            return LiveTable.Cast(bolt);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        traveler.Zone.Should().Be(ZoneType.Graveyard);
        dies.Should().Equal("Bob");
    }

    /// <summary>#5238 — the printed dies trigger of a stolen creature is the
    /// thief's, and so is what it makes: "you" is the controller of the ability
    /// as it resolves (CR 109.5, 603.3a), not the player the card was built for
    /// (its owner) and not the owner the card goes back to in the graveyard
    /// (CR 400.3). Bob takes Alice's Doomed Traveler with Sower of Temptation
    /// and Alice bolts it: the Spirit token is Bob's.</summary>
    [Fact]
    public async Task ADiesTriggersToken_OfAStolenCreature_IsTheThiefs()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Doomed Traveler", "Mountain"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var traveler = t.In(t.Alice, ZoneType.Battlefield, "Doomed Traveler");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        bool cast = false, bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(traveler.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (bolted || t.StackCount > 0 || !HasPriority(p) || !ReferenceEquals(traveler.Controller, t.Bob)) return null;
            bolted = true;
            return LiveTable.Cast(bolt);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        traveler.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Battlefield.GetCards().Where(c => c.Name == "Spirit").Should().ContainSingle("the thief's trigger makes the thief's token");
        t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Spirit").Should().BeEmpty();
    }

    /// <summary>#5274 — the dies and leaves triggers of the card factories read
    /// "you" off the resolution too (CR 109.5, 603.3a, 603.10a), never the owner
    /// the card has gone back to in the graveyard (CR 400.3). Bob takes Alice's
    /// creature with Sower of Temptation and Alice bolts it; <paramref name="check"/>
    /// reads what the trigger did for Bob (the thief), not Alice.</summary>
    private async Task AStolenCreatureThatDies_TriggersForTheThief(string creature, Action<LiveTable> check, string? boltsInstead = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: boltsInstead is null ? [creature, "Mountain"] : [creature, boltsInstead, "Mountain"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var stolen = t.In(t.Alice, ZoneType.Battlefield, creature);
        var bolted_ = boltsInstead is null ? stolen : t.In(t.Alice, ZoneType.Battlefield, boltsInstead);
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        bool cast = false, bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(stolen.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (bolted || t.StackCount > 0 || !HasPriority(p) || !ReferenceEquals(stolen.Controller, t.Bob)) return null;
            bolted = true;
            if (boltsInstead is not null) t.PreferTargets.Insert(0, bolted_.InstanceId);
            return LiveTable.Cast(bolt);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        bolted_.Zone.Should().Be(ZoneType.Graveyard);
        check(t);
    }

    [Fact]
    public Task ADiesTriggersToken_OfAStolenDoomedDissenter_IsTheThiefs() =>
        AStolenCreatureThatDies_TriggersForTheThief("Doomed Dissenter", t =>
        {
            t.Bob.Zones.Battlefield.GetCards().Where(c => c.Name == "Zombie").Should().ContainSingle("the thief's trigger makes the thief's token");
            t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Zombie").Should().BeEmpty();
        });

    [Fact]
    public Task ADiesTriggersLifeGain_OfAStolenConclaveMentor_IsTheThiefs() =>
        AStolenCreatureThatDies_TriggersForTheThief("Conclave Mentor", t =>
        {
            t.Bob.LifeTotal.Should().Be(22, "the thief gains life equal to its power");
            t.Alice.LifeTotal.Should().Be(20);
        });

    [Fact]
    public Task AControlsDiesTrigger_OfAStolenCruelCelebrant_IsTheThiefsOnItsOwnDeath() =>
        AStolenCreatureThatDies_TriggersForTheThief("Cruel Celebrant", t =>
        {
            t.Bob.LifeTotal.Should().Be(21, "the thief controlled it as it died (CR 603.10a)");
            t.Alice.LifeTotal.Should().Be(19);
        });

    [Fact]
    public Task AControlsDiesTrigger_OfAStolenCruelCelebrant_IgnoresTheVictimsOwnCreature() =>
        AStolenCreatureThatDies_TriggersForTheThief("Cruel Celebrant", t =>
        {
            t.Bob.LifeTotal.Should().Be(20, "a creature Bob does not control dying is not his trigger (CR 603.2)");
            t.Alice.LifeTotal.Should().Be(20);
        }, boltsInstead: "Grizzly Bears");

    /// <summary>#5274 — the dies trigger a card factory builds reads "you" off
    /// the resolution (CR 109.5, 603.3a, 603.10a), not the owner the factory
    /// built it for and not the controller of a card now in a graveyard
    /// (CR 400.3). Bob takes Alice's Stitcher's Supplier with Sower of
    /// Temptation and Alice bolts it: the three cards its death mills are
    /// Bob's.</summary>
    [Fact]
    public async Task AFactoryBuiltDiesTrigger_OfAStolenCreature_ActsForTheThief()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Stitcher's Supplier", "Mountain"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: FourIslands));
        var supplier = t.In(t.Alice, ZoneType.Battlefield, "Stitcher's Supplier");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        bool cast = false, bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(supplier.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (bolted || t.StackCount > 0 || !HasPriority(p) || !ReferenceEquals(supplier.Controller, t.Bob)) return null;
            bolted = true;
            return LiveTable.Cast(bolt);
        }
        var aliceLibrary = t.Alice.Zones.Library.GetCards().Count();
        var bobLibrary = t.Bob.Zones.Library.GetCards().Count();

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        supplier.Zone.Should().Be(ZoneType.Graveyard);
        (bobLibrary - t.Bob.Zones.Library.GetCards().Count()).Should().BeGreaterThanOrEqualTo(3, "the thief mills three");
        (aliceLibrary - t.Alice.Zones.Library.GetCards().Count()).Should().BeLessThan(3, "the owner does not");
    }

    /// <summary>#5274 — the condition of a factory-built dies trigger asks
    /// whose creature it is against the controller of the trigger now, not
    /// the owner the factory built it for (CR 109.5, 603.2). Bob takes Alice's
    /// Zulaport Cutthroat with Sower of Temptation; Alice then kills Bob's
    /// Grizzly Bears: "a creature you control dies" is Bob's, so Bob drains
    /// Alice.</summary>
    [Fact]
    public async Task AFactoryBuiltDiesCondition_OfAStolenCreature_AsksTheThief()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Zulaport Cutthroat", "Mountain"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: [.. FourIslands, "Grizzly Bears"]));
        var cutthroat = t.In(t.Alice, ZoneType.Battlefield, "Zulaport Cutthroat");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        bool cast = false, bolted = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(cutthroat.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (bolted || t.StackCount > 0 || !HasPriority(p) || !ReferenceEquals(cutthroat.Controller, t.Bob)) return null;
            bolted = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(bears.InstanceId);
            return LiveTable.Cast(bolt);
        }
        var aliceLife = t.Alice.LifeTotal;
        var bobLife = t.Bob.LifeTotal;

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        cutthroat.Zone.Should().Be(ZoneType.Battlefield);
        (t.Bob.LifeTotal - bobLife).Should().Be(1, "the thief gains 1");
        (aliceLife - t.Alice.LifeTotal).Should().Be(1, "the owner loses 1");
    }

    /// <summary>Bob steals one of Alice's creatures with Sower of Temptation and
    /// Alice sweeps the board with Pyroclasm: the stolen creature, Sower and
    /// Bob's Ornithopter die together (CR 704.3), so control that lasts while
    /// Sower stays ends only after they have left (CR 603.10a; #5293). Returns, for
    /// each firing of the stolen creature's trigger, the player who controls it
    /// and the dying card it is for.</summary>
    private static async Task<List<(string Controller, string Dying)>> StolenThenSweptAsync(
        string stolenName, params string[] alicesOthers)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Pyroclasm"], Battlefield: [stolenName, .. alicesOthers, "Mountain", "Mountain"]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: [.. FourIslands, "Ornithopter"]));
        var stolen = t.In(t.Alice, ZoneType.Battlefield, stolenName);
        var sweeper = t.In(t.Alice, ZoneType.Hand, "Pyroclasm");
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var firings = new List<(string Controller, string Dying)>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, stolen) && e.TriggeringEvent is CardMovedEvent moved)
                firings.Add((e.Ability.Controller.Name, moved.Card.Name));
        });
        bool cast = false, swept = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(stolen.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (swept || !t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)
                || !ReferenceEquals(stolen.Controller, t.Bob)) return null;
            swept = true;
            return LiveTable.Cast(sweeper);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        swept.Should().BeTrue();
        stolen.Zone.Should().Be(ZoneType.Graveyard);
        return firings;
    }

    /// <summary>#5248 — Bob takes Alice's Blood Artist until end of turn with
    /// Malevolent Whispers and sweeps with Pyroclasm on his own turn: Blood
    /// Artist dies with Bob's Ornithopter and Alice's Ornithopter, and no control
    /// effect ends in between. Every firing is the thief's (CR 603.3a), the ones
    /// for the creatures that die after Blood Artist too: its controller is the
    /// one it had as it left (CR 603.10a), not its owner.</summary>
    [Fact]
    public async Task ADiesTrigger_OfAStolenCreatureThatDiesFirst_IsTheThiefsForTheDeathsAfterIt()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Blood Artist", "Ornithopter"]),
            new Seat(Hand: ["Malevolent Whispers", "Pyroclasm"],
                Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Ornithopter"]));
        var stolen = t.In(t.Alice, ZoneType.Battlefield, "Blood Artist");
        var whispers = t.In(t.Bob, ZoneType.Hand, "Malevolent Whispers");
        var sweeper = t.In(t.Bob, ZoneType.Hand, "Pyroclasm");
        var firings = new List<(string Controller, string Dying)>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, stolen) && e.TriggeringEvent is CardMovedEvent moved)
                firings.Add((e.Ability.Controller.Name, moved.Card.Name));
        });
        bool stole = false, swept = false;
        GameCommand? Bob(PromptDto p)
        {
            if (swept || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            if (!stole)
            {
                stole = true;
                t.PreferTargets.Add(stolen.InstanceId);
                return LiveTable.Cast(whispers);
            }
            if (!ReferenceEquals(stolen.Controller, t.Bob)) return null;
            swept = true;
            return LiveTable.Cast(sweeper);
        }

        await t.RunAsync(_ => null, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        swept.Should().BeTrue();
        stolen.Zone.Should().Be(ZoneType.Graveyard);
        firings.Select(f => f.Dying).Should().BeEquivalentTo("Blood Artist", "Ornithopter", "Ornithopter");
        firings.Should().OnlyContain(f => f.Controller == "Bob");
    }

    /// <summary>#5248 — every firing of a stolen Blood Artist that dies with the
    /// creatures it sees die is the thief's. Sower dies in the same sweep, and
    /// the deaths are still moved one at a time, so Sower's control can end
    /// before Blood Artist dies: #5293 (one batched move for simultaneous
    /// events, CR 704.3, 603.10a).</summary>
    [Fact]
    public async Task ADiesTrigger_OfAStolenCreatureThatDiesWithOthers_IsTheThiefsForEveryDeath()
    {
        var firings = await StolenThenSweptAsync("Blood Artist");

        Majik.TestSupport.ExpectedFailure.Because(5293, () =>
        {
            firings.Select(f => f.Dying).Should().BeEquivalentTo("Blood Artist", "Sower of Temptation", "Ornithopter");
            firings.Should().OnlyContain(f => f.Controller == "Bob");
        });
    }

    /// <summary>#5248 — the creature a stolen Blood Artist sees die may die after
    /// it: Alice's own Ornithopter dies in the same sweep, and the trigger for it
    /// is still the thief's. Sower dies in it too: #5293.</summary>
    [Fact]
    public async Task ADiesTrigger_OfAStolenCreature_IsTheThiefsForAnOwnersCreatureThatDiesWithIt()
    {
        var firings = await StolenThenSweptAsync("Blood Artist", "Ornithopter");

        Majik.TestSupport.ExpectedFailure.Because(5293, () =>
        {
            firings.Select(f => f.Dying).Should().Contain("Ornithopter").And.HaveCount(4);
            firings.Should().OnlyContain(f => f.Controller == "Bob");
        });
    }

    /// <summary>#5248 (#5288) — the condition of a stolen Zulaport Cutthroat that
    /// dies with Bob's other creatures judges "you control" by the thief too: all
    /// three die under Bob's control, so all three trigger it, as Bob's. Sower
    /// dies in the same sweep: #5293.</summary>
    [Fact]
    public async Task ADiesCondition_OfAStolenCreatureThatDiesWithOthers_JudgesByTheThief()
    {
        var firings = await StolenThenSweptAsync("Zulaport Cutthroat");

        Majik.TestSupport.ExpectedFailure.Because(5293, () =>
        {
            firings.Select(f => f.Dying).Should().BeEquivalentTo("Zulaport Cutthroat", "Sower of Temptation", "Ornithopter");
            firings.Should().OnlyContain(f => f.Controller == "Bob");
        });
    }
}
