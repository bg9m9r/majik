using FluentAssertions;
using Xunit;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.LayerMatrix;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4056 — CR 301.7: a Vehicle is an artifact, not a creature, until something
/// makes it one; crew (CR 702.122a) does until end of turn. While it is one it
/// attacks, blocks, is hit and dies like any creature.
/// </summary>
public sealed class UncrewedVehicleInAGameTests
{
    private static Permanent On(LiveTable t, Player p, string name) => (Permanent)t.In(p, ZoneType.Battlefield, name);

    private static GameCommand Crew(Permanent vehicle) => new ActivateAbilityCommand(
        vehicle.InstanceId,
        vehicle.Abilities.OfType<ActivatedAbility>().First(a => a.Label?.StartsWith("Crew ", StringComparison.Ordinal) == true).Id);

    [Theory]
    [InlineData("Smuggler's Copter")]
    [InlineData("Reckoner Bankbuster")]
    [InlineData("Heart of Kiran")]
    [InlineData("Esika's Chariot")]
    [InlineData("Subterranean Schooner")]
    [InlineData("Cultivator's Caravan")]
    [InlineData("Cryptcaller Chariot")]
    [InlineData("Lumbering Worldwagon")]
    [InlineData("Sky Skiff")]
    public async Task Rule301_7_AnUncrewedVehicleIsNotOfferedAsABlocker(string name)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Grizzly Bears"]),
            new Seat(Battlefield: [name, "Hill Giant", "Forest"]));
        var vehicle = On(t, t.Bob, name);
        var giant = On(t, t.Bob, "Hill Giant");
        t.Attack.Add(On(t, t.Alice, "Grizzly Bears").InstanceId);
        PromptDto? blocks = null;
        bool? creature = null;
        t.Observe = p =>
        {
            if (!p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) return;
            blocks = p;
            creature = vehicle.IsEffectivelyCreature();
        };

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        blocks.Should().NotBeNull("Bob has a creature to block with");
        blocks!.EligibleBlockerIds.Should().Equal(giant.InstanceId);
        creature.Should().BeFalse();
    }

    [Theory]
    [InlineData("Smuggler's Copter", 3, 3)]
    [InlineData("Reckoner Bankbuster", 4, 4)]
    [InlineData("Esika's Chariot", 4, 4)]
    [InlineData("Sky Skiff", 2, 3)]
    public async Task Rule702_122a_CrewedInTheOpponentsBeginningOfCombat_ItBlocks(string name, int power, int toughness)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Grizzly Bears"]),
            new Seat(Battlefield: [name, "Hill Giant", "Craw Wurm"]));
        var vehicle = On(t, t.Bob, name);
        var bears = On(t, t.Alice, "Grizzly Bears");
        t.Attack.Add(bears.InstanceId);
        t.Blocks.Add((vehicle.InstanceId, bears.InstanceId));
        PromptDto? blocks = null;
        CardSnapshotDto? crewed = null;
        t.Observe = p =>
        {
            if (!p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) return;
            blocks = p;
            crewed = Look.At(t, vehicle);
        };
        var activated = false;

        await t.RunAsync(_ => null, p =>
        {
            if (activated || !t.AliceTurn || t.Facade.CurrentPhase != StepStateType.BeginningOfCombat) return null;
            activated = true;
            return Crew(vehicle);
        });

        t.Problems.Should().BeEmpty();
        blocks!.EligibleBlockerIds.Should().Contain(vehicle.InstanceId);
        (crewed!.Power, crewed.Toughness).Should().Be((power, toughness), "CR 301.7a");
        bears.Zone.Should().Be(ZoneType.Graveyard, "the crewed Vehicle dealt combat damage");
        vehicle.IsEffectivelyCreature().Should().BeFalse("crew lasts until end of turn (CR 514.2)");
        vehicle.MarkedDamage.Should().Be(0, "damage is removed in the cleanup step (CR 514.2)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rule508_1_TheCopterAttacksOnlyWhileCrewed_AndThenLoots(bool crew)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Smuggler's Copter", "Grizzly Bears"]), new Seat());
        var copter = On(t, t.Alice, "Smuggler's Copter");
        if (crew) t.Attack.Add(copter.InstanceId);
        PromptDto? attack = null;
        t.Observe = p => { if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand))) attack ??= p; };

        await t.RunAsync(Look.InMain(t, () => crew ? Crew(copter) : null));

        t.Problems.Should().BeEmpty();
        (attack?.EligibleAttackerIds ?? []).Contains(copter.InstanceId).Should().Be(crew);
        t.Alice.Zones.Graveyard.GetCards().Should().HaveCount(crew ? 1 : 0, "the attack trigger loots");
        t.Bob.LifeTotal.Should().Be(crew ? 17 : 20);
    }

    [Theory]
    [InlineData("Day of Judgment")]
    [InlineData("Fumigate")]
    public async Task Rule301_7_AnUncrewedVehicleSurvivesAWrath(string wrath)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [wrath], Battlefield: ["Plains", "Plains", "Plains", "Plains", "Plains", "Plains"]),
            new Seat(Battlefield: ["Smuggler's Copter", "Grizzly Bears"]));
        var copter = On(t, t.Bob, "Smuggler's Copter");
        var bears = On(t, t.Bob, "Grizzly Bears");

        await t.RunAsync(Look.InMain(t, () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, wrath))));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        copter.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData("Day of Judgment")]
    [InlineData("Fumigate")]
    public async Task Rule702_122a_ACrewedVehicleDiesToAWrath(string wrath)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [wrath], Battlefield: ["Smuggler's Copter", "Grizzly Bears", "Plains", "Plains", "Plains", "Plains", "Plains", "Plains"]),
            new Seat());
        var copter = On(t, t.Alice, "Smuggler's Copter");

        await t.RunAsync(Look.InMain(t,
            () => Crew(copter),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, wrath))));

        t.Problems.Should().BeEmpty();
        copter.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Theory]
    [InlineData("Pyroclasm")]
    [InlineData("Anger of the Gods")]
    public async Task Rule120_3_ADamageSweeperHitsACrewedVehicle_AndNotAnUncrewedOne(string sweeper)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [sweeper], Battlefield: ["Sky Skiff", "Grizzly Bears", "Mountain", "Mountain", "Mountain"]),
            new Seat(Battlefield: ["Sky Skiff"]));
        var mine = On(t, t.Alice, "Sky Skiff");
        var theirs = On(t, t.Bob, "Sky Skiff");
        int? marked = null;

        await t.RunAsync(Look.InMain(t,
            () => Crew(mine),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, sweeper)),
            () => { marked = mine.MarkedDamage; return null; }));

        t.Problems.Should().BeEmpty();
        theirs.MarkedDamage.Should().Be(0);
        if (sweeper == "Pyroclasm")
        {
            marked.Should().Be(2);
            mine.MarkedDamage.Should().Be(0, "damage is removed in the cleanup step (CR 514.2)");
        }
        else
        {
            mine.Zone.Should().Be(ZoneType.Exile, "3 damage is lethal and Anger of the Gods exiles it");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rule115_1_OnlyACrewedVehicleIsATargetForCreatureRemoval(bool crew)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Fatal Push"], Battlefield: ["Smuggler's Copter", "Grizzly Bears", "Swamp"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var copter = On(t, t.Alice, "Smuggler's Copter");
        t.PreferTargets.Add(copter.InstanceId);
        PromptDto? targets = null;
        t.Observe = p => { if (p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))) targets ??= p; };
        var steps = new List<Func<GameCommand?>>();
        if (crew) steps.Add(() => Crew(copter));
        steps.Add(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Fatal Push")));

        await t.RunAsync(Look.InMain(t, steps.ToArray()));

        t.Problems.Should().BeEmpty();
        targets.Should().NotBeNull();
        targets!.Candidates!.Any(c => c.InstanceId == copter.InstanceId).Should().Be(crew);
        copter.Zone.Should().Be(crew ? ZoneType.Graveyard : ZoneType.Battlefield);
    }

    [Fact]
    public async Task Rule702_122a_AnUncrewedVehicleCannotCrewAnother()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Heart of Kiran", "Smuggler's Copter"]), new Seat());
        var copter = On(t, t.Alice, "Smuggler's Copter");
        PromptDto? seen = null;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain) seen ??= p;
            return null;
        });

        t.Problems.Should().BeEmpty();
        seen!.LegalActions!.ActivatableAbilities.Should().NotContain(a => a.PermanentInstanceId == copter.InstanceId);
    }

    [Fact]
    public async Task Rule302_6_ACrewedVehicleThatJustArrivedCannotAttack()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Smuggler's Copter"], Battlefield: ["Grizzly Bears", "Wastes", "Wastes"]), new Seat());
        var copter = (Permanent)t.In(t.Alice, ZoneType.Hand, "Smuggler's Copter");
        PromptDto? attack = null;
        t.Observe = p => { if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand))) attack = p; };
        bool? creature = null;

        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(copter),
            () => Crew(copter),
            () => { creature = copter.IsEffectivelyCreature(); return null; }));

        t.Problems.Should().BeEmpty();
        creature.Should().BeTrue();
        (attack?.EligibleAttackerIds ?? []).Should().NotContain(copter.InstanceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rule302_6_AJustArrivedCaravanTapsForManaOnlyWhileItIsNotACreature(bool crew)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cultivator's Caravan"], Battlefield: ["Hill Giant", "Wastes", "Wastes", "Wastes"]), new Seat());
        var caravan = (Permanent)t.In(t.Alice, ZoneType.Hand, "Cultivator's Caravan");
        bool? canTap = null;
        var steps = new List<Func<GameCommand?>> { () => LiveTable.Cast(caravan) };
        if (crew) steps.Add(() => Crew(caravan));
        steps.Add(() =>
        {
            canTap = caravan.Abilities.OfType<IManaAbility>().Any(a => a.CanActivate());
            return null;
        });

        await t.RunAsync(Look.InMain(t, steps.ToArray()));

        t.Problems.Should().BeEmpty();
        canTap.Should().Be(!crew);
    }

    [Fact]
    public async Task Rule613_4b_KarnsPowerAndToughnessSurviveLaterCrewing()
    {
        // Karn's +1 sets base power and toughness (layer 7b) to the mana value, 2.
        // Crew adds types only (layer 4), so the printed 3/3 does not come back.
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Karn, the Great Creator", "Smuggler's Copter", "Grizzly Bears"]), new Seat());
        var copter = On(t, t.Alice, "Smuggler's Copter");
        var karn = On(t, t.Alice, "Karn, the Great Creator");
        t.PreferTargets.Add(copter.InstanceId);
        CardSnapshotDto? animated = null, crewed = null;

        await t.RunAsync(Look.InMain(t,
            () => new ActivateLoyaltyAbilityCommand(karn.InstanceId, karn.Abilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange > 0).Id),
            () => { animated = Look.At(t, copter); return Crew(copter); },
            () => { crewed = Look.At(t, copter); return null; }));

        t.Problems.Should().BeEmpty();
        animated!.Types.Should().Contain("Creature");
        (animated.Power, animated.Toughness).Should().Be((2, 2));
        (crewed!.Power, crewed.Toughness).Should().Be((2, 2));
    }

    [Theory]
    [InlineData("Tempered Steel", 5, 5)]
    [InlineData("Heartless Summoning", 2, 2)]
    public async Task Rule613_4c_ACrewedVehicleGetsItsControllersAnthems(string lord, int power, int toughness)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [lord, "Smuggler's Copter", "Grizzly Bears"]), new Seat());
        var copter = On(t, t.Alice, "Smuggler's Copter");
        CardSnapshotDto? uncrewed = null, crewed = null;

        await t.RunAsync(Look.InMain(t,
            () => { uncrewed = Look.At(t, copter); return Crew(copter); },
            () => { crewed = Look.At(t, copter); return null; }));

        t.Problems.Should().BeEmpty();
        uncrewed!.Power.Should().BeNull();
        (crewed!.Power, crewed.Toughness).Should().Be((power, toughness));
    }

    [Fact]
    public async Task Rule604_3_ACrewedWorldwagonsPowerIsItsControllersLandCount()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Lumbering Worldwagon", "Colossal Dreadmaw", "Forest", "Forest", "Forest"]), new Seat());
        var wagon = On(t, t.Alice, "Lumbering Worldwagon");
        CardSnapshotDto? crewed = null;

        await t.RunAsync(Look.InMain(t,
            () => Crew(wagon),
            () => { crewed = Look.At(t, wagon); return null; }));

        t.Problems.Should().BeEmpty();
        (crewed!.Power, crewed.Toughness).Should().Be((3, 4));
    }

    /// <summary>
    /// The copy effect is applied directly: no deck-built card copies a
    /// noncreature artifact yet (the enter-as-copy binder copies creatures only).
    /// </summary>
    [Fact]
    public async Task Rule707_2_ACopyOfAVehicleIsNotACreatureUntilItIsCrewed()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mind Stone", "Sky Skiff", "Grizzly Bears"]), new Seat());
        var stone = On(t, t.Alice, "Mind Stone");
        var skiff = On(t, t.Alice, "Sky Skiff");
        CardSnapshotDto? copy = null, crewed = null;

        await t.RunAsync(Look.InMain(t,
            () =>
            {
                CopyCharacteristicsEffect.RegisterCopy(
                    skiff.ActiveEffects!, stone, skiff,
                    abilityRebind: CopyCharacteristicsEffect.DefaultAbilityRebind, expiresAtEndOfTurn: false);
                stone.ActiveEffects = skiff.ActiveEffects;
                return null; // the copied abilities attach at the next priority
            },
            () => { copy = Look.At(t, stone); return Crew(stone); },
            () => { crewed = Look.At(t, stone); return null; }));

        t.Problems.Should().BeEmpty();
        copy!.Types.Should().BeEquivalentTo(["Artifact"]);
        copy.Power.Should().BeNull("a noncreature permanent has no power (CR 208.3)");
        crewed!.Types.Should().BeEquivalentTo(["Artifact", "Creature"]);
        (crewed.Power, crewed.Toughness).Should().Be((2, 3));
        skiff.IsEffectivelyCreature().Should().BeFalse("the copy's crew ability is its own");
    }

    [Fact]
    public async Task Rule208_3_AVehicleShowsPowerOnlyAsACardOrAsACreature()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Smuggler's Copter"], Battlefield: ["Smuggler's Copter"]), new Seat());
        CardSnapshotDto? hand = null, battlefield = null;

        await t.RunAsync(Look.InMain(t, () =>
        {
            hand = Look.At(t, t.In(t.Alice, ZoneType.Hand, "Smuggler's Copter"));
            battlefield = Look.At(t, On(t, t.Alice, "Smuggler's Copter"));
            return null;
        }));

        t.Problems.Should().BeEmpty();
        hand!.Types.Should().BeEquivalentTo(["Artifact"]);
        (hand.Power, hand.Toughness).Should().Be((3, 3));
        battlefield!.Types.Should().BeEquivalentTo(["Artifact"]);
        battlefield.Power.Should().BeNull();
        battlefield.Toughness.Should().BeNull();
    }
}
