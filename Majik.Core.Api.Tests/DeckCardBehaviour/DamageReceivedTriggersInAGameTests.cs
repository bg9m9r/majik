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
