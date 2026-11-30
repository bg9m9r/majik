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

    private static IReadOnlyCollection<string> KeywordsOf(Permanent p) =>
        p.ActiveEffects?.Compute(p).Keywords.ToList() ?? new List<string>();

    /// <summary>Ethereal Armor on Alice's Grizzly Bears, with Ghostly Prison
    /// also on her battlefield: "+1/+1 for each enchantment you control" is
    /// +2/+2 (Ghostly Prison and the Armor itself), "and has first strike".</summary>
    [Fact]
    public async Task EtherealArmor_PumpsPerEnchantment_AndGrantsFirstStrike()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Ethereal Armor" }, Battlefield: new[] { "Grizzly Bears", "Ghostly Prison", "Plains" }),
            new Seat(),
            "Ethereal Armor", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        OnBattlefield(t, t.Alice, "Ethereal Armor").AttachedTo!.Name.Should().Be("Grizzly Bears");
        var bears = OnBattlefield(t, t.Alice, "Grizzly Bears");
        bears.GetEffectivePower().Should().Be(4);
        bears.GetEffectiveToughness().Should().Be(4);
        KeywordsOf(bears).Should().Contain("First Strike");
    }

    /// <summary>All That Glitters on Alice's Grizzly Bears with Mind Stone:
    /// "+1/+1 for each artifact and/or enchantment you control" is +2/+2.</summary>
    [Fact]
    public async Task AllThatGlitters_PumpsPerArtifactAndEnchantment()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "All That Glitters" }, Battlefield: new[] { "Grizzly Bears", "Mind Stone", "Plains", "Plains" }),
            new Seat(),
            "All That Glitters", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        var bears = OnBattlefield(t, t.Alice, "Grizzly Bears");
        bears.GetEffectivePower().Should().Be(4);
        bears.GetEffectiveToughness().Should().Be(4);
    }

    /// <summary>Dead Weight on Bob's Grizzly Bears: -2/-2, so the Bears die
    /// (CR 704.5f).</summary>
    [Fact]
    public async Task DeadWeight_KillsATwoTwo()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Dead Weight" }, Battlefield: new[] { "Swamp" }),
            new Seat(Battlefield: new[] { "Grizzly Bears" }),
            "Dead Weight", t => t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Dead Weight", "its creature left (CR 704.5m)");
    }

    /// <summary>Madcap Skills on Alice's Grizzly Bears: +3/+0 and menace.</summary>
    [Fact]
    public async Task MadcapSkills_PumpsAndGrantsMenace()
    {
        var t = await CastAura(
            new Seat(Hand: new[] { "Madcap Skills" }, Battlefield: new[] { "Grizzly Bears", "Mountain", "Mountain" }),
            new Seat(),
            "Madcap Skills", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        var bears = OnBattlefield(t, t.Alice, "Grizzly Bears");
        bears.GetEffectivePower().Should().Be(5);
        bears.GetEffectiveToughness().Should().Be(2);
        KeywordsOf(bears).Should().Contain("Menace");
    }

    /// <summary>Curiosity on Alice's Grizzly Bears, which attack Bob
    /// unblocked: "Whenever enchanted creature deals damage to an opponent,
    /// you may draw a card." Alice draws one card from the damage.</summary>
    [Fact]
    public async Task Curiosity_DrawsWhenTheCreatureDamagesAnOpponent()
    {
        var drawsAfterCast = 0;
        var entered = false;
        var t = await CastAura(
            new Seat(Hand: new[] { "Curiosity" }, Battlefield: new[] { "Grizzly Bears", "Island" }),
            new Seat(),
            "Curiosity", t => t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId,
            setUp: t =>
            {
                t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
                t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
                {
                    if (e.Card.Name == "Curiosity" && e.ToZone == ZoneType.Battlefield) entered = true;
                });
                t.Facade.EventBus.Subscribe<Majik.Core.Events.CardDrawnEvent>(_ =>
                {
                    if (entered) drawsAfterCast++;
                });
            });

        t.Bob.LifeTotal.Should().Be(18);
        drawsAfterCast.Should().Be(1, "the Bears dealt combat damage to Bob");
    }

    /// <summary>Alice casts <paramref name="aura"/> at Bob's or her own
    /// <paramref name="target"/>; while it is on the stack Bob casts
    /// <paramref name="response"/> at the same permanent.</summary>
    private static async Task<LiveTable> CastAuraWithResponse(
        Seat alice, Seat bob, string aura, Func<LiveTable, Guid> target, string response)
    {
        var t = LiveTable.Create(alice, bob);
        var card = t.In(t.Alice, ZoneType.Hand, aura);
        var targetId = target(t);
        t.PreferTargets.Add(targetId);
        bool cast = false, responded = false;
        GameCommand? Alice(PromptDto p)
        {
            if (!cast && t.AliceTurn && t.IsMain && t.StackCount == 0)
            {
                cast = true;
                return LiveTable.Cast(card);
            }
            return null;
        }
        GameCommand? Bob(PromptDto p)
        {
            if (responded || t.Facade.LiveStack.Top is not Majik.Core.Spells.Spell s || !ReferenceEquals(s.Card, card)) return null;
            responded = true;
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, response));
        }
        await t.RunAsync(Alice, Bob, maxTurns: 1);
        responded.Should().BeTrue("Bob responded while the Aura was on the stack");
        return t;
    }

    /// <summary>CR 608.2b, 702.11: Pacifism targets Bob's Grizzly Bears; Bob
    /// gives the Bears hexproof in response (Snakeskin Veil). Pacifism's
    /// only target is illegal, so it is countered and goes to the graveyard.</summary>
    [Theory]
    [InlineData("Snakeskin Veil")]
    [InlineData("Tamiyo's Safekeeping")]
    public async Task Pacifism_IsCountered_WhenItsTargetGainsHexproofInResponse(string response)
    {
        var t = await CastAuraWithResponse(
            new Seat(Hand: new[] { "Pacifism" }, Battlefield: new[] { "Plains", "Plains" }),
            new Seat(Hand: new[] { response }, Battlefield: new[] { "Grizzly Bears", "Forest" }),
            "Pacifism", t => t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId, response);

        t.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == response);
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Pacifism");
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Pacifism", "it was countered on resolution");
    }

    /// <summary>CR 303.4a, 601.2c: Daybreak Coronet enchants only a creature
    /// with another Aura attached. With only a bare Grizzly Bears there is no
    /// legal target: the Coronet is not offered as castable, and a cast sent
    /// anyway does not attach it to the Bears (no pool is built from the
    /// words "target creature").</summary>
    [Fact]
    public async Task DaybreakCoronet_WithNoEnchantedCreature_IsNotCastable_AndNeverAttaches()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Daybreak Coronet" }, Battlefield: new[] { "Grizzly Bears", "Plains", "Plains", "Plains" }),
            new Seat());
        var coronet = t.In(t.Alice, ZoneType.Hand, "Daybreak Coronet");
        bool? offered = null;
        var sent = false;
        GameCommand? Alice(PromptDto p)
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount != 0 || p.LegalActions is null) return null;
            offered = p.LegalActions.CastableCardIds?.Contains(coronet.InstanceId) ?? false;
            sent = true;
            return LiveTable.Cast(coronet);
        }
        await t.RunAsync(Alice, _ => null, maxTurns: 1);

        offered.Should().BeFalse("no creature has another Aura attached (CR 303.4a)");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Daybreak Coronet");
    }
}
