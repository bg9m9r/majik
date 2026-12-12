using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Spells;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class DamageReceivedTriggersInAGameTests
{
    [Theory]
    [InlineData("Boros Reckoner", "Shock", 2)]
    [InlineData("Boros Reckoner", "Lightning Bolt", 3)]
    [InlineData("Screaming Nemesis", "Shock", 2)]
    [InlineData("Screaming Nemesis", "Lightning Bolt", 3)]
    public async Task TheControllerChoosesAfterSbasAndTheFiringDealsTheDamage(string card, string spell, int amount)
    {
        var table = LiveTable.Create(new Seat(Hand: [spell], Battlefield: ["Mountain"]),
            new Seat(Battlefield: [card]), new Seat());
        using var facade = table.Facade;
        var source = (Card)table.In(table.Bob, ZoneType.Battlefield, card);
        var sourceObject = source.Ref;
        var hit = table.In(table.Alice, ZoneType.Hand, spell);
        table.TargetOrder.Enqueue(source.InstanceId);
        table.TargetOrder.Enqueue(table.Carol.Id);

        var order = new List<string>();
        var firings = new List<(Player Controller, ObjectRef? SourceObject, int? TriggeringAmount)>();
        var damage = new List<DamageDealtEvent>();
        var targets = new List<PromptDto>();
        facade.EventBus.Subscribe<StackObjectAddedEvent>(e =>
        {
            if (e.StackObject is ISpell) order.Add("spell");
            if (e.StackObject is TriggeredAbility firing)
            {
                order.Add("trigger");
                firings.Add((firing.Controller, firing.SourceObject, firing.TriggeringAmount));
            }
        });
        facade.EventBus.Subscribe<DamageDealtEvent>(e =>
        {
            damage.Add(e);
            order.Add(e.TargetCard == source ? "hit" : "return damage");
        });
        facade.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (e.Card == source && e.ToZone == ZoneType.Graveyard) order.Add("dies");
        });
        table.Observe = p =>
        {
            if (p.PlayerId == table.Bob.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            {
                order.Add("target");
                targets.Add(p);
            }
            if (damage.Count == 1 && p.ExpectedKinds.Contains(nameof(PassPriorityCommand)) && !order.Contains("priority"))
                order.Add("priority");
        };

        await table.RunAsync(table.InMain(() => LiveTable.Cast(hit)));

        Assert.Empty(table.Problems);
        var firing = Assert.Single(firings);
        Assert.Same(table.Bob, firing.Controller);
        Assert.Equal(sourceObject, firing.SourceObject);
        Assert.Equal(amount, firing.TriggeringAmount);
        var prompt = Assert.Single(targets);
        Assert.Contains(prompt.PlayerCandidates!, c => c.Id == table.Carol.Id);
        Assert.Equal(card == "Boros Reckoner" && amount == 2,
            prompt.Candidates?.Any(c => c.InstanceId == source.InstanceId) == true);
        Assert.Equal(amount == 3 ? ZoneType.Graveyard : ZoneType.Battlefield, source.Zone);
        string[] expected = amount == 3
            ? ["spell", "hit", "dies", "target", "trigger", "priority", "return damage"]
            : ["spell", "hit", "target", "trigger", "priority", "return damage"];
        Assert.Equal(expected, order);
        Assert.Equal(20 - amount, table.Carol.LifeTotal);
        var dealt = Assert.Single(damage, e => e.SourceCard == source);
        Assert.Equal(DamageType.Ability, dealt.DamageType);
        Assert.Equal(amount, dealt.Amount);
        Assert.Same(table.Carol, dealt.TargetPlayer);
    }

    [Theory]
    [InlineData("Boros Reckoner")]
    [InlineData("Screaming Nemesis")]
    public async Task BlinkingTheChosenCreatureMakesTheTriggerResolveWithoutDamage(string card)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Shock", "Ephemerate"], Battlefield: ["Mountain", "Plains", "Grizzly Bears"]),
            new Seat(Battlefield: [card]), new Seat());
        using var facade = table.Facade;
        var source = table.In(table.Bob, ZoneType.Battlefield, card);
        var victim = (Card)table.In(table.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var oldObject = victim.Ref;
        var shock = table.In(table.Alice, ZoneType.Hand, "Shock");
        var blink = table.In(table.Alice, ZoneType.Hand, "Ephemerate");
        table.TargetOrder.Enqueue(source.InstanceId);
        table.TargetOrder.Enqueue(victim.InstanceId);
        table.TargetOrder.Enqueue(victim.InstanceId);
        var damage = new List<DamageDealtEvent>();
        facade.EventBus.Subscribe<DamageDealtEvent>(damage.Add);

        await table.RunAsync(_ =>
        {
            if (table.AliceTurn && table.IsMain && table.StackCount == 0 && shock.Zone == ZoneType.Hand)
                return LiveTable.Cast(shock);
            if (shock.Zone == ZoneType.Graveyard && blink.Zone == ZoneType.Hand && table.StackCount == 1)
                return LiveTable.Cast(blink);
            return null;
        });

        Assert.Empty(table.Problems);
        Assert.Equal(ZoneType.Battlefield, victim.Zone);
        Assert.NotEqual(oldObject, victim.Ref);
        Assert.Single(table.Prompts, p => p.PlayerId == table.Bob.Id &&
            p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)));
        Assert.DoesNotContain(damage, e => e.SourceCard == source);
    }

    [Theory]
    [InlineData("Brotherhood's End", ZoneType.Graveyard, true)]
    [InlineData("Anger of the Gods", ZoneType.Exile, true)]
    [InlineData("Day of Judgment", ZoneType.Graveyard, false)]
    public async Task ABoardWipeOnlyPromptsForDamageAndOrdersTheFiringsBySeat(
        string spell, ZoneType destination, bool dealsDamage)
    {
        var table = LiveTable.Create(
            new Seat(Hand: [spell], Battlefield: ["Mountain", "Mountain", "Plains", "Plains", "Doomed Traveler"]),
            new Seat(Battlefield: ["Boros Reckoner"]), new Seat(Battlefield: ["Screaming Nemesis"]));
        using var facade = table.Facade;
        var sweep = table.In(table.Alice, ZoneType.Hand, spell);
        var traveler = table.In(table.Alice, ZoneType.Battlefield, "Doomed Traveler");
        var reckoner = table.In(table.Bob, ZoneType.Battlefield, "Boros Reckoner");
        var nemesis = table.In(table.Carol, ZoneType.Battlefield, "Screaming Nemesis");
        table.TargetOrder.Enqueue(table.Alice.Id);
        table.TargetOrder.Enqueue(table.Alice.Id);
        var stacked = new List<object>();
        var resolved = new List<ICard>();
        facade.EventBus.Subscribe<StackObjectAddedEvent>(e =>
        {
            if (e.StackObject is TriggeredAbility firing) stacked.Add(firing.Source!);
        });
        facade.EventBus.Subscribe<DamageDealtEvent>(e =>
        {
            if (e.TargetPlayer == table.Alice) resolved.Add(e.SourceCard!);
        });

        await table.RunAsync(table.InMain(() => LiveTable.Cast(sweep)));

        Assert.Empty(table.Problems);
        Assert.Equal(destination, reckoner.Zone);
        Assert.Equal(destination, nemesis.Zone);
        var choices = table.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)));
        Assert.Equal(dealsDamage ? new[] { table.Bob.Id, table.Carol.Id } : [], choices.Select(p => p.PlayerId));
        var expected = new List<object>();
        if (destination == ZoneType.Graveyard) expected.Add(traveler);
        if (dealsDamage) expected.AddRange([reckoner, nemesis]);
        Assert.Equal(expected, stacked);
        Assert.Equal(dealsDamage ? new[] { nemesis, reckoner } : [], resolved);
    }

    [Theory]
    [InlineData(1)] // Bob leaves at his own target prompt.
    [InlineData(2)] // Carol leaves while waiting to choose next.
    [InlineData(3)] // Bob's target leaves after both choices.
    public async Task ConcedingDuringPlacementOrBeforeResolutionLeavesTheOtherTriggerIntact(int seat)
    {
        var table = LiveTable.Create(new Seat(Hand: ["Pyroclasm"], Battlefield: ["Mountain", "Mountain"]),
            new Seat(Battlefield: ["Boros Reckoner"]), new Seat(Battlefield: ["Screaming Nemesis"]), new Seat());
        using var facade = table.Facade;
        var sweep = table.In(table.Alice, ZoneType.Hand, "Pyroclasm");
        var leaver = facade.Seats[seat];
        var duringPlacement = seat != 3;
        var bob = table.In(table.Bob, ZoneType.Battlefield, "Boros Reckoner");
        var carol = table.In(table.Carol, ZoneType.Battlefield, "Screaming Nemesis");
        if (!duringPlacement) table.TargetOrder.Enqueue(leaver.Id);
        table.TargetOrder.Enqueue(table.Alice.Id);
        var stacked = new List<object>();
        var damage = new List<DamageDealtEvent>();
        facade.EventBus.Subscribe<DamageDealtEvent>(damage.Add);
        facade.EventBus.Subscribe<StackObjectAddedEvent>(e =>
        {
            if (e.StackObject is TriggeredAbility firing) stacked.Add(firing.Source!);
        });
        Task? concede = null;
        table.CancelPrompt = p =>
        {
            if (concede is not null) return false;
            if (duringPlacement && p.PlayerId == table.Bob.Id && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            {
                concede = facade.ConcedeAsync(leaver.Id);
                return p.PlayerId == leaver.Id;
            }
            if (!duringPlacement && stacked.Count == 2 && p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
            {
                concede = facade.ConcedeAsync(leaver.Id);
                return p.PlayerId == leaver.Id;
            }
            return false;
        };

        await table.RunAsync(table.InMain(() => LiveTable.Cast(sweep)));

        Assert.NotNull(concede);
        await concede;
        Assert.Empty(table.Problems);
        Assert.True(leaver.HasLost);
        var choices = table.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).ToList();
        if (leaver == table.Carol)
        {
            Assert.Same(bob, Assert.Single(stacked));
            Assert.Equal(table.Bob.Id, Assert.Single(choices).PlayerId);
            Assert.Single(damage, e => e.SourceCard == bob && e.TargetPlayer == table.Alice);
            return;
        }
        Assert.Equal(duringPlacement ? new object[] { carol } : new object[] { bob, carol }, stacked);
        Assert.Equal(new[] { table.Bob.Id, table.Carol.Id }, choices.Select(p => p.PlayerId));
        if (duringPlacement)
        {
            Assert.DoesNotContain(choices[1].PlayerCandidates!, c => c.Id == table.Bob.Id);
            Assert.DoesNotContain(choices[1].Candidates ?? [], c => c.InstanceId == bob.InstanceId);
        }
        Assert.DoesNotContain(damage, e => e.SourceCard == bob);
        Assert.Single(damage, e => e.SourceCard == carol && e.TargetPlayer == table.Alice);
    }

    [Fact]
    public async Task AControllerConcedingAtAnEnterTriggerPromptNeverAnnouncesATarget()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Reflector Mage"], Battlefield: ["Plains", "Island", "Wastes"]),
            new Seat(Battlefield: ["Grizzly Bears"]), new Seat(), new Seat());
        using var facade = table.Facade;
        var mage = table.In(table.Alice, ZoneType.Hand, "Reflector Mage");
        var stacked = new List<object>();
        facade.EventBus.Subscribe<StackObjectAddedEvent>(e =>
        {
            if (e.StackObject is TriggeredAbility firing) stacked.Add(firing.Source!);
        });
        Task? concede = null;
        table.CancelPrompt = p =>
        {
            if (concede is not null || p.PlayerId != table.Alice.Id ||
                !p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))) return false;
            concede = facade.ConcedeAsync(table.Alice.Id);
            return true;
        };
        await table.RunAsync(table.InMain(() => LiveTable.Cast(mage)));
        Assert.NotNull(concede);
        await concede;
        Assert.Empty(table.Problems);
        Assert.DoesNotContain(mage, stacked);
    }

    [Fact]
    public async Task ALocalBotCanChooseTheTargetOfALethalDamageFiring()
    {
        var table = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]),
            new Seat(Battlefield: ["Boros Reckoner"]));
        using var facade = table.Facade;
        facade.ReplaceBobAgent(Majik.Bot.BotSeat.Create(table.Bob, "Default", 1));
        var source = table.In(table.Bob, ZoneType.Battlefield, "Boros Reckoner");
        var bolt = table.In(table.Alice, ZoneType.Hand, "Lightning Bolt");
        table.TargetOrder.Enqueue(source.InstanceId);
        var damage = new List<DamageDealtEvent>();
        facade.EventBus.Subscribe<DamageDealtEvent>(damage.Add);

        await table.RunAsync(table.InMain(() => LiveTable.Cast(bolt)));

        Assert.Empty(table.Problems);
        Assert.Equal(ZoneType.Graveyard, source.Zone);
        var dealt = Assert.Single(damage, e => e.SourceCard == source);
        Assert.Equal(3, dealt.Amount);
        Assert.Same(table.Alice, dealt.TargetPlayer);
    }
}
