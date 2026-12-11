using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

public sealed class WardFiringsInAGameTests
{
    private const string Breaker = "Burly Breaker // Dire-Strain Demolisher";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EachPaymentProtectsOnlyTheSpellThatCausedItsWard(int payments)
    {
        LiveTable Position()
        {
            var table = LiveTable.Create(new Seat(Hand: ["Lightning Bolt", "Shock"],
                Battlefield: [.. Enumerable.Repeat("Mountain", 2 + 3 * payments)]), new Seat(Battlefield: [Breaker]));
            table.Alice.Game!.DayNight.BecomeNight();
            return table;
        }

        var table = Position();
        using var facade = table.Facade;
        var target = (Permanent)table.In(table.Bob, ZoneType.Battlefield, Breaker);
        var bolt = table.In(table.Alice, ZoneType.Hand, "Lightning Bolt");
        var shock = table.In(table.Alice, ZoneType.Hand, "Shock");
        table.PreferTargets.Add(target.InstanceId);
        var countered = new List<string>();
        var damage = new List<string>();
        facade.EventBus.Subscribe<SpellCounteredEvent>(e => countered.Add(e.CounteredSpell.Card.Name));
        facade.EventBus.Subscribe<DamageDealtEvent>(e =>
        {
            if (e.TargetCard == target) damage.Add(e.SourceCard!.Name);
        });
        var stacked = false;
        GameSnapshot? saved = null;
        await table.RunAsync(_ =>
        {
            if (!table.AliceTurn || !table.IsMain) return null;
            if (bolt.Zone == ZoneType.Hand && table.StackCount == 0) return LiveTable.Cast(bolt);
            if (shock.Zone == ZoneType.Hand && table.StackCount == 2) return LiveTable.Cast(shock);
            if (table.StackCount == 4)
            {
                Assert.Equal("Dire-Strain Demolisher", target.Name);
                stacked = true;
            }
            if (stacked && table.StackCount == 0 && payments == 1) saved ??= facade.SaveSnapshot();
            return null;
        });
        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.True(stacked);
        string[] spells = ["Shock", "Lightning Bolt"];
        Assert.Equal(spells.Take(payments), damage);
        Assert.Equal(spells.Skip(payments), countered);

        if (payments != 1) return;
        Assert.NotNull(saved);
        var replayCounters = new List<string>();
        using var replay = await GameFacade.FromSnapshot(saved, () => Position().Facade,
            f => f.EventBus.Subscribe<SpellCounteredEvent>(e => replayCounters.Add(e.CounteredSpell.Card.Name)));
        Assert.Equal(countered, replayCounters);
        var replayed = Assert.Single(replay.Bob.Zones.Battlefield.GetCards().OfType<Creature>());
        Assert.Equal(2, replayed.Damage);
    }

    [Fact]
    public async Task StolenPermanentsWardStillCountersForItsControllerAfterItLeaves()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Tolarian Terror"]),
            new Seat(Hand: ["Unsummon"], Battlefield: ["Island"]));
        using var facade = table.Facade;
        var terror = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Tolarian Terror");
        terror.ChangeController(table.Bob);
        var bolt = table.In(table.Alice, ZoneType.Hand, "Lightning Bolt");
        var bounce = table.In(table.Bob, ZoneType.Hand, "Unsummon");
        table.PreferTargets.Add(terror.InstanceId);
        table.TargetOrder.Enqueue(terror.InstanceId);
        table.TargetOrder.Enqueue(terror.InstanceId);
        var counters = new List<SpellCounteredEvent>();
        facade.EventBus.Subscribe<SpellCounteredEvent>(counters.Add);
        await table.RunAsync(table.InMain(() => LiveTable.Cast(bolt)), _ =>
            table.StackCount == 2 && bounce.Zone == ZoneType.Hand ? LiveTable.Cast(bounce) : null);
        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.Contains(terror, table.Alice.Zones.Hand.GetCards());
        var counter = Assert.Single(counters);
        Assert.Equal(SpellCounterReason.CounteredByEffect, counter.Reason);
        Assert.Same(table.Bob, counter.CounteringController);
        Assert.Same(bolt, counter.CounteredSpell.Card);
    }

    [Fact]
    public async Task TwoTalentsGiveAPlayablePermanentTwoWardPaymentsForOneActivation()
    {
        const string talent = "Innkeeper's Talent";
        Assert.Null(CardImplementation.RefusalOf(talent));
        Assert.Null(CardImplementation.RefusalOf("Grizzly Bears"));
        var table = LiveTable.Create(new Seat(Battlefield: ["Walking Ballista", "Mountain"]),
            new Seat(Battlefield: [talent, talent, "Grizzly Bears"]));
        using var facade = table.Facade;
        var bears = (Permanent)table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears");
        foreach (var source in table.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.Name == talent))
            Assert.True(source.ClassState!.LevelUp());
        CountersService.Add(bears, CounterType.PlusOnePlusOne, 1);
        table.PreferTargets.Add(bears.InstanceId);
        var pinger = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Walking Ballista");
        CountersService.Add(pinger, CounterType.PlusOnePlusOne, 2);
        var activated = false;
        var sawBoth = false;
        var damage = new List<DamageDealtEvent>();
        facade.EventBus.Subscribe<DamageDealtEvent>(damage.Add);
        await table.RunAsync(p =>
        {
            if (table.StackCount == 3) sawBoth = true;
            if (activated || !table.AliceTurn || !table.IsMain) return null;
            activated = true;
            var offer = Assert.Single(p.LegalActions!.ActivatableAbilities, a => a.PermanentInstanceId == pinger.InstanceId);
            return new ActivateAbilityCommand(pinger.InstanceId, offer.AbilityId);
        });
        Assert.True(table.Problems.Count == 0, string.Join(Environment.NewLine, table.Problems));
        Assert.True(sawBoth);
        Assert.True(((Permanent)table.In(table.Alice, ZoneType.Battlefield, "Mountain")).IsTapped);
        Assert.DoesNotContain(damage, e => e.TargetCard == bears);
    }
}
