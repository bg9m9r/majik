using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4191: an Aura spell cast in a real game targets what it can enchant and
/// enters the battlefield attached to it (CR 303.4a, 303.4f, 601.2c). Before,
/// every Aura was cast with no target, entered unattached and was put into
/// the graveyard (CR 704.5m).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class AuraSpellsInAGameTests
{
    private static async Task<LiveTable> CastAura(Seat alice, Seat bob, string aura, Func<LiveTable, Guid> target,
        Action<LiveTable>? setUp = null, int maxTurns = 1)
    {
        var t = LiveTable.Create(alice, bob);
        t.PreferTargets.Add(target(t));
        setUp?.Invoke(t);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, aura))), maxTurns: maxTurns);
        t.Problems.Should().BeEmpty();
        return t;
    }

    private static Permanent OnBattlefield(LiveTable t, Majik.Core.Players.Player p, string name) =>
        (Permanent)p.Zones.Battlefield.GetCards().Single(c => c.Name == name);

    /// <summary>Rancor on Plague Engineer: it enters attached to the
    /// Engineer. When the Engineer dies in combat, Rancor goes to the
    /// graveyard and its trigger returns it to hand. (Rancor's +2/+0 and
    /// trample are not wired in a live game yet; filed as #4206.)</summary>
    [Fact]
    public async Task Rancor_AttachesToPlagueEngineer()
    {
        string? attachedTo = null;
        var t = await CastAura(
            new Seat(Hand: new[] { "Rancor" }, Battlefield: new[] { "Plague Engineer", "Forest" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }),
            "Rancor", t => t.In(t.Alice, ZoneType.Battlefield, "Plague Engineer").InstanceId,
            setUp: t =>
            {
                var engineer = t.In(t.Alice, ZoneType.Battlefield, "Plague Engineer").InstanceId;
                t.Attack.Add(engineer);
                t.Blocks.Add((t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId, engineer));
                t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
                {
                    if (e.Card.Name == "Rancor" && e.ToZone == ZoneType.Battlefield)
                        attachedTo = (e.Card as Permanent)?.AttachedTo?.Name;
                });
            });

        attachedTo.Should().Be("Plague Engineer", "Rancor entered attached to its target");
        t.Alice.Zones.Hand.GetCards().Should().Contain(c => c.Name == "Rancor",
            "Plague Engineer died in combat, and Rancor returned to hand from the graveyard");
    }

    /// <summary>Pacifism on Bob's Grizzly Bears: it enters attached to
    /// the opponent's creature. (Its "can't attack or block" is not wired
    /// in a live game yet: the factory's lifecycle needs an event bus the
    /// live build does not pass; filed as #4206.)</summary>
    [Fact]
    public async Task Pacifism_AttachesToTheOpponentsCreature()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Pacifism" }, Battlefield: new[] { "Plains", "Plains" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }),
            "Pacifism", t => t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        OnBattlefield(t, t.Alice, "Pacifism").AttachedTo!.Name.Should().Be("Grizzly Bears");
        OnBattlefield(t, t.Alice, "Pacifism").AttachedTo!.Controller.Should().BeSameAs(t.Bob);
    }

    /// <summary>Utopia Sprawl (EldraziRamp, a gate deck) on Alice's Forest:
    /// attached to it.</summary>
    [Fact]
    public async Task UtopiaSprawl_AttachesToAForest()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Utopia Sprawl" }, Battlefield: new[] { "Forest" }),
            new Seat(),
            "Utopia Sprawl", t => t.In(t.Alice, ZoneType.Battlefield, "Forest").InstanceId);

        OnBattlefield(t, t.Alice, "Utopia Sprawl").AttachedTo!.Name.Should().Be("Forest");
    }

    /// <summary>Ethereal Armor on Alice's Grizzly Bears: attached; the Bears
    /// get +1/+1 for the one enchantment Alice controls and first strike.</summary>
    [Fact]
    public async Task EtherealArmor_AttachesAndPumps()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Ethereal Armor" }, Battlefield: new[] { "Grizzly Bears", "Plains" }),
            new Seat(),
            "Ethereal Armor", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        OnBattlefield(t, t.Alice, "Ethereal Armor").AttachedTo!.Name.Should().Be("Grizzly Bears");
        var bears = OnBattlefield(t, t.Alice, "Grizzly Bears");
        bears.GetEffectivePower().Should().Be(3);
        bears.GetEffectiveToughness().Should().Be(3);
    }
}
