using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4498 — a permanent that leaves the battlefield becomes a new object
/// (CR 400.7): no damage, counters or attachments, and nothing still lists it.
/// What looks back at it sees it as it last existed (CR 603.10a, 608.2h).
/// </summary>
public class LeavingTheBattlefieldInAGameTests
{
    private static Permanent OnBattlefield(LiveTable t, Majik.Core.Players.Player p, string name) =>
        (Permanent)t.In(p, ZoneType.Battlefield, name);

    /// <summary>Skullclamp is not in the Modern card data, so it is built here.</summary>
    private static Permanent PlaceSkullclamp(LiveTable t)
    {
        var clamp = SkullclampFactory.Create(t.Alice, t.Facade.ContinuousEffects, t.Facade.Triggers);
        t.PlaceBuilt(t.Alice, clamp);
        return clamp;
    }

    private static ActivateAbilityCommand Equip(Permanent equipment) =>
        new(equipment.InstanceId, equipment.Abilities.OfType<EquipActivatedAbility>().Single().Id);

    [Fact]
    public async Task ADamagedCreatureBouncedAndRecast_IsUndamaged()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Shock", "Unsummon"],
                Battlefield: ["Centaur Courser", "Mountain", "Island", "Forest", "Forest", "Forest"]),
            new Seat());
        var courser = OnBattlefield(t, t.Alice, "Centaur Courser");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var unsummon = t.In(t.Alice, ZoneType.Hand, "Unsummon");
        t.TargetOrder.Enqueue(courser.InstanceId);
        t.TargetOrder.Enqueue(courser.InstanceId);
        int damagedWith = -1, inHandDamage = -1, backDamage = -1;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(shock),
            () => { damagedWith = courser.MarkedDamage; return LiveTable.Cast(unsummon); },
            () => { inHandDamage = courser.MarkedDamage; return LiveTable.Cast(courser); },
            () => { backDamage = courser.MarkedDamage; return null; }));

        t.Problems.Should().BeEmpty();
        damagedWith.Should().Be(2);
        inHandDamage.Should().Be(0, "a card in a hand has no damage (CR 400.7, 120.6)");
        courser.Zone.Should().Be(ZoneType.Battlefield);
        backDamage.Should().Be(0);
    }

    [Fact]
    public async Task EquippedCreatureDies_SkullclampDraws_AndStaysUnattached()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Llanowar Elves", "Wastes"]),
            new Seat());
        var clamp = PlaceSkullclamp(t);
        var elves = OnBattlefield(t, t.Alice, "Llanowar Elves");
        t.TargetOrder.Enqueue(elves.InstanceId);
        var drawn = -1;

        await t.RunAsync(t.InMain(
            () => Equip(clamp),
            () => { drawn = t.Alice.Zones.Hand.GetCards().Count(); return null; }));

        t.Problems.Should().BeEmpty();
        elves.Zone.Should().Be(ZoneType.Graveyard, "+1/-1 leaves it with 0 toughness");
        drawn.Should().Be(2, "whenever equipped creature dies looks back (CR 603.10a)");
        clamp.Zone.Should().Be(ZoneType.Battlefield, "an Equipment stays (CR 301.5c, 704.5n)");
        clamp.AttachedTo.Should().BeNull();
        elves.Attachments.Should().BeEmpty();
        elves.AsItLeft()!.Attachments.Should().Equal(clamp);
        elves.MarkedDamage.Should().Be(0);
    }

    [Fact]
    public async Task EquipmentThatLeaves_IsNoLongerListed_AndSeesNothingLater()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Shatter", "Lightning Bolt"],
                Battlefield: ["Centaur Courser", "Mountain", "Mountain", "Mountain", "Mountain", "Wastes"]),
            new Seat());
        var clamp = PlaceSkullclamp(t);
        var courser = OnBattlefield(t, t.Alice, "Centaur Courser");
        var shatter = t.In(t.Alice, ZoneType.Hand, "Shatter");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.TargetOrder.Enqueue(courser.InstanceId);
        t.TargetOrder.Enqueue(clamp.InstanceId);
        t.TargetOrder.Enqueue(courser.InstanceId);
        var worn = -1;
        var listed = -1;
        var hand = -1;

        await t.RunAsync(t.InMain(
            () => Equip(clamp),
            () => { worn = courser.Attachments.Count; return LiveTable.Cast(shatter); },
            () => { listed = courser.Attachments.Count; return LiveTable.Cast(bolt); },
            () => { hand = t.Alice.Zones.Hand.GetCards().Count(); return null; }));

        t.Problems.Should().BeEmpty();
        worn.Should().Be(1);
        clamp.Zone.Should().Be(ZoneType.Graveyard);
        clamp.AttachedTo.Should().BeNull();
        listed.Should().Be(0, "the former host no longer lists it");
        courser.Zone.Should().Be(ZoneType.Graveyard);
        hand.Should().Be(0, "Skullclamp was not on it when it died");
    }

    [Fact]
    public async Task EnchantedCreatureBounced_TheAuraGoesToTheGraveyard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Unsummon"], Battlefield: ["Pacifism", "Island"]),
            new Seat(Battlefield: ["Centaur Courser"]));
        var courser = OnBattlefield(t, t.Bob, "Centaur Courser");
        var pacifism = OnBattlefield(t, t.Alice, "Pacifism");
        pacifism.AttachTo(courser); // an Aura cast is not attached yet (#4214)
        var unsummon = t.In(t.Alice, ZoneType.Hand, "Unsummon");
        t.TargetOrder.Enqueue(courser.InstanceId);
        Permanent? enchanted = null;

        await t.RunAsync(t.InMain(
            () => { enchanted = pacifism.AttachedTo; return LiveTable.Cast(unsummon); },
            () => null));

        t.Problems.Should().BeEmpty();
        enchanted.Should().BeSameAs(courser);
        courser.Zone.Should().Be(ZoneType.Hand);
        courser.Attachments.Should().BeEmpty();
        pacifism.Zone.Should().Be(ZoneType.Graveyard, "CR 704.5m");
        pacifism.AttachedTo.Should().BeNull();
    }

    [Fact]
    public async Task WhenEnchantedCreatureDies_StickyFingersDraws()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Lightning Bolt"],
                Battlefield: ["Centaur Courser", "Sticky Fingers", "Mountain"]),
            new Seat());
        var courser = OnBattlefield(t, t.Alice, "Centaur Courser");
        var fingers = OnBattlefield(t, t.Alice, "Sticky Fingers");
        fingers.AttachTo(courser); // an Aura cast is not attached yet (#4214)
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.TargetOrder.Enqueue(courser.InstanceId);
        var hand = -1;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(bolt),
            () => { hand = t.Alice.Zones.Hand.GetCards().Count(); return null; }));

        t.Problems.Should().BeEmpty();
        courser.Zone.Should().Be(ZoneType.Graveyard);
        hand.Should().Be(1);
        fingers.Zone.Should().Be(ZoneType.Graveyard);
        fingers.AttachedTo.Should().BeNull();
        courser.Attachments.Should().BeEmpty();
    }

    [Fact]
    public async Task AFlickeredCreature_ReturnsWithoutItsCounters()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Battlegrowth", "Cloudshift"],
                Battlefield: ["Centaur Courser", "Forest", "Plains"]),
            new Seat());
        var courser = (Creature)OnBattlefield(t, t.Alice, "Centaur Courser");
        var growth = t.In(t.Alice, ZoneType.Hand, "Battlegrowth");
        var shift = t.In(t.Alice, ZoneType.Hand, "Cloudshift");
        t.TargetOrder.Enqueue(courser.InstanceId);
        t.TargetOrder.Enqueue(courser.InstanceId);
        var grown = -1;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(growth),
            () => { grown = courser.Power; return LiveTable.Cast(shift); },
            () => null));

        t.Problems.Should().BeEmpty();
        grown.Should().Be(4);
        courser.Zone.Should().Be(ZoneType.Battlefield);
        courser.Counters.HasAny.Should().BeFalse("it is a new object (CR 400.7, 122.2)");
        courser.Power.Should().Be(3);
    }

    [Fact]
    public async Task Undying_ReadsTheCountersItHadAsItDied()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Shock", "Shock"],
                Battlefield: ["Young Wolf", "Mountain", "Mountain"]),
            new Seat());
        var wolf = OnBattlefield(t, t.Alice, "Young Wolf");
        var shocks = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Shock").ToList();
        t.TargetOrder.Enqueue(wolf.InstanceId);
        t.TargetOrder.Enqueue(wolf.InstanceId);
        var returned = -1;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(shocks[0]),
            () => { returned = wolf.Counters.Count(CounterType.PlusOnePlusOne); return LiveTable.Cast(shocks[1]); },
            () => null));

        t.Problems.Should().BeEmpty();
        returned.Should().Be(1);
        wolf.Zone.Should().Be(ZoneType.Graveyard, "it had a +1/+1 counter the second time");
        wolf.Counters.HasAny.Should().BeFalse("the card in the graveyard has none");
        wolf.AsItLeft()!.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        wolf.AsItLeft()!.MarkedDamage.Should().Be(2, "what looks back sees the damage that killed it");
        wolf.MarkedDamage.Should().Be(0);
    }

    [Fact]
    public async Task Persist_ReadsTheCountersItHadAsItDied()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Lightning Bolt", "Lightning Bolt"],
                Battlefield: ["Kitchen Finks", "Mountain", "Mountain"]),
            new Seat());
        var finks = OnBattlefield(t, t.Alice, "Kitchen Finks");
        var bolts = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Lightning Bolt").ToList();
        t.TargetOrder.Enqueue(finks.InstanceId);
        t.TargetOrder.Enqueue(finks.InstanceId);
        var returned = -1;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(bolts[0]),
            () => { returned = finks.Counters.Count(CounterType.MinusOneMinusOne); return LiveTable.Cast(bolts[1]); },
            () => null));

        t.Problems.Should().BeEmpty();
        returned.Should().Be(1, "it returned with a -1/-1 counter (CR 702.79a)");
        finks.Zone.Should().Be(ZoneType.Graveyard, "it had a -1/-1 counter the second time (CR 603.10a)");
        finks.Counters.HasAny.Should().BeFalse("the card in the graveyard has none (CR 400.7)");
        finks.AsItLeft()!.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1);
    }

    [Fact]
    public async Task ADamagedCreatureFlickered_ReturnsUndamaged()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Shock", "Cloudshift"],
                Battlefield: ["Centaur Courser", "Mountain", "Plains"]),
            new Seat());
        var courser = OnBattlefield(t, t.Alice, "Centaur Courser");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var shift = t.In(t.Alice, ZoneType.Hand, "Cloudshift");
        t.TargetOrder.Enqueue(courser.InstanceId);
        t.TargetOrder.Enqueue(courser.InstanceId);
        var damagedWith = -1;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(shock),
            () => { damagedWith = courser.MarkedDamage; return LiveTable.Cast(shift); },
            () => null));

        t.Problems.Should().BeEmpty();
        damagedWith.Should().Be(2);
        courser.Zone.Should().Be(ZoneType.Battlefield);
        courser.MarkedDamage.Should().Be(0, "it is a new object (CR 400.7, 120.6)");
        courser.AsItLeft()!.MarkedDamage.Should().Be(2);
    }

    [Fact]
    public async Task ASacrificedCreaturesPower_IsItsPowerOnTheBattlefield()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Battlegrowth", "Fling"],
                Battlefield: ["Centaur Courser", "Forest", "Mountain", "Mountain"]),
            new Seat());
        var courser = OnBattlefield(t, t.Alice, "Centaur Courser");
        var growth = t.In(t.Alice, ZoneType.Hand, "Battlegrowth");
        var fling = t.In(t.Alice, ZoneType.Hand, "Fling");
        t.TargetOrder.Enqueue(courser.InstanceId);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(growth),
            () => LiveTable.Cast(fling),
            () => null));

        t.Problems.Should().BeEmpty();
        courser.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(16, "4 power as it last existed (CR 608.2h)");
    }

    [Fact]
    public async Task APingAtItself_AfterItDiedPayingTheCost_MarksNoDamage()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"], Battlefield: ["Wastes", "Wastes"]),
            new Seat());
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        t.TargetOrder.Enqueue(ballista.InstanceId);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ballista, x: 1),
            () => new ActivateAbilityCommand(ballista.InstanceId, ballista.Abilities
                .OfType<ActivatedAbility>().Last().Id), // the second printed ability: the ping
            () => null));

        t.Problems.Should().BeEmpty();
        ballista.Zone.Should().Be(ZoneType.Graveyard, "its last counter paid the cost (CR 704.5f)");
        ballista.MarkedDamage.Should().Be(0);
    }
}
