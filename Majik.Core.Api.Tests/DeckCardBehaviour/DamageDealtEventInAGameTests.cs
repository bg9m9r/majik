using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3991 — the damage funnel publishes the one damage event for every damage
/// it deals, so an "is dealt damage" trigger fires whichever code dealt it.
/// Bob's Phyrexian Obliterator ("Whenever a source deals damage to Phyrexian
/// Obliterator, that source's controller sacrifices that many permanents") is
/// dealt damage by five kinds of source in real games with deck-built cards:
/// a spell, an activated ability, a triggered ability, a fight and combat.
/// Each time there is exactly one damage event for that damage, with its
/// source and amount, and the Obliterator's trigger fires on it.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DamageDealtEventInAGameTests
{
    [Theory]
    [InlineData("spell")]
    [InlineData("activated ability")]
    [InlineData("triggered ability")]
    [InlineData("fight")]
    [InlineData("combat")]
    public async Task PhyrexianObliterator_DealtDamageByAnySourceKind_Triggers(string kind)
    {
        var (aliceHand, aliceField) = kind switch
        {
            "spell" => (new[] { "Lava Dart" }, new[] { "Mountain" }),
            "activated ability" => (Array.Empty<string>(), new[] { "Mogg Fanatic" }),
            "triggered ability" => (new[] { "Inferno Titan" }, new[] { "Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain" }),
            "fight" => (new[] { "Prey Upon" }, new[] { "Forest", "Memnite" }),
            _ => (Array.Empty<string>(), new[] { "Memnite" }),
        };
        var t = LiveTable.Create(new Seat(Hand: aliceHand, Battlefield: aliceField), new Seat(Battlefield: new[] { "Phyrexian Obliterator" }));
        var obliterator = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Phyrexian Obliterator");
        var triggered = new List<Majik.Core.Domain.DomainEvents.TriggeredAbilityTriggeredEvent>();
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.TriggeredAbilityTriggeredEvent>(e => { lock (triggered) triggered.Add(e); });
        var amount = kind == "triggered ability" ? 3 : 1;
        var events = new List<DamageDealtEvent>();
        t.Facade.EventBus.Subscribe<DamageDealtEvent>(e => { lock (events) events.Add(e); });
        t.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(e => { lock (events) events.Add(e); });
        ICard? expectedSource = null;
        var sent = false;

        Func<GameCommand?> step;
        switch (kind)
        {
            case "spell":
            {
                var dart = t.In(t.Alice, ZoneType.Hand, "Lava Dart");
                expectedSource = dart;
                t.TargetOrder.Enqueue(obliterator.InstanceId);
                step = () => Once(ref sent, () => LiveTable.Cast(dart));
                break;
            }
            case "activated ability":
            {
                var fanatic = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mogg Fanatic");
                expectedSource = fanatic;
                t.TargetOrder.Enqueue(obliterator.InstanceId);
                var ability = fanatic.EffectiveAbilities.OfType<IActivatedAbility>()
                    .First(a => a is not IManaAbility && !a.Costs.OfType<ManaCostCost>().Any());
                step = () => Once(ref sent, () => new ActivateAbilityCommand(fanatic.InstanceId, ability.Id));
                break;
            }
            case "triggered ability":
            {
                // Inferno Titan's enters trigger deals its 3 damage to the Obliterator.
                var fury = t.In(t.Alice, ZoneType.Hand, "Inferno Titan");
                expectedSource = fury;
                t.TargetOrder.Enqueue(obliterator.InstanceId);
                step = () => Once(ref sent, () => LiveTable.Cast(fury));
                break;
            }
            case "fight":
            {
                var prey = t.In(t.Alice, ZoneType.Hand, "Prey Upon");
                var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
                expectedSource = memnite;
                t.TargetOrder.Enqueue(memnite.InstanceId);
                t.TargetOrder.Enqueue(obliterator.InstanceId);
                step = () => Once(ref sent, () => LiveTable.Cast(prey));
                break;
            }
            default:
            {
                var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
                expectedSource = memnite;
                t.Attack.Add(memnite.InstanceId);
                t.Blocks.Add((obliterator.InstanceId, memnite.InstanceId));
                sent = true;
                step = () => null;
                break;
            }
        }

        await t.RunAsync(t.InMain(step), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue();
        List<DamageDealtEvent> seen;
        lock (events) seen = events.ToList();
        var toObliterator = seen.Where(e => ReferenceEquals(e.TargetCard, obliterator) && ReferenceEquals(e.SourceCard, expectedSource)).ToList();
        var hit = toObliterator.Should().ContainSingle($"the {kind}'s damage to the Obliterator is one damage event").Subject;
        hit.Amount.Should().Be(amount);
        seen.Where(e => ReferenceEquals(e.TargetCard, obliterator)).Should().HaveCount(1, "nothing else damaged the Obliterator, and no code published a second event");
        lock (triggered)
            triggered.Where(e => ReferenceEquals(e.Ability.Source, obliterator)).Should().ContainSingle(
                $"Phyrexian Obliterator's trigger fires on damage from a {kind}")
                .Which.TriggeringEvent.Should().BeSameAs(hit);
    }

    private static GameCommand? Once(ref bool sent, Func<GameCommand> command)
    {
        if (sent) return null;
        sent = true;
        return command();
    }
}
