using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #3991 — the one damage funnel: its source (explicit, else the resolving
/// object's source), the bus applied once, and the source rules read in one
/// place (lifelink, deathtouch, wither, infect) for noncombat damage too.
/// </summary>
public class DamageFunnelTests
{
    private sealed class Recorder : IReplacementEffect<DamageIntent>
    {
        public List<DamageIntent> Seen { get; } = new();
        public bool Prevent { get; init; }
        public bool OneShot => false;
        public object? Tag => this;
        public bool Applies(DamageIntent intent, IReadOnlyList<object> history) { Seen.Add(intent); return Prevent; }
        public DamageIntent? Replace(DamageIntent intent, IReadOnlyList<object> history) => null;
    }

    private static Creature Bear(Player? controller = null)
    {
        var c = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        if (controller != null) { c.SetOwner(controller); c.SetController(controller); }
        return c;
    }

    [Fact]
    public void AnExplicitSource_IsTheIntentsSource_AndTheBusAppliesOnce()
    {
        var bus = new ReplacementBus();
        var recorder = new Recorder();
        bus.Register(recorder);
        var source = new Instant("Lightning Bolt", "{R}");
        var target = Bear();

        DamageFunnel.Deal(target, 3, source, bus: bus).Should().Be(3);

        recorder.Seen.Should().ContainSingle().Which.Source.Should().BeSameAs(source);
        recorder.Seen[0].IsCombatDamage.Should().BeFalse();
        target.Damage.Should().Be(3);
    }

    [Fact]
    public void WithNoExplicitSource_TheResolvingObjectsSourceIsUsed_AndNestingRestoresIt()
    {
        var bus = new ReplacementBus();
        var recorder = new Recorder();
        bus.Register(recorder);
        var outer = new Instant("Lightning Bolt", "{R}");
        var inner = new Instant("Shock", "{R}");

        using (DamageSourceScope.Enter(outer))
        {
            using (DamageSourceScope.Enter(inner))
                DamageFunnel.Deal(Bear(), 1, bus: bus);
            DamageFunnel.Deal(Bear(), 1, bus: bus);
        }
        DamageSourceScope.Current.Should().BeNull();

        recorder.Seen.Select(i => i.Source).Should().Equal(inner, outer);
    }

    [Fact]
    public void APreventedIntent_DealsNothing()
    {
        var bus = new ReplacementBus();
        bus.Register(new Recorder { Prevent = true });
        var target = Bear();

        DamageFunnel.Deal(target, 3, new Instant("Lightning Bolt", "{R}"), bus: bus).Should().Be(0);

        target.Damage.Should().Be(0);
    }

    [Fact]
    public void AnAlreadyFilteredIntent_IsNotFilteredAgain()
    {
        var bus = new ReplacementBus();
        var recorder = new Recorder();
        bus.Register(recorder);

        DamageFunnel.Deal(Bear(), 2, new Instant("Lightning Bolt", "{R}"), bus: bus, alreadyFiltered: true);

        recorder.Seen.Should().BeEmpty();
    }

    [Fact]
    public void DamageToAPlaneswalker_RemovesLoyalty_AndThePlaneswalkerIsTheIntentsTarget()
    {
        var bus = new ReplacementBus();
        var recorder = new Recorder();
        bus.Register(recorder);
        var walker = new Planeswalker("Test Walker", "{2}{W}", 4);

        DamageFunnel.Deal(walker, 3, new Instant("Lightning Bolt", "{R}"), bus: bus);

        walker.Loyalty.Should().Be(1);
        recorder.Seen.Should().ContainSingle().Which.TargetPlaneswalker.Should().BeSameAs(walker);
    }

    [Fact]
    public void NoncombatDamage_FromALifelinkDeathtouchSource_GainsLife_AndMarksForDestruction()
    {
        var alice = new Player("Alice", 20);
        var source = Bear(alice);
        source.AddAbility(new KeywordAbility("Lifelink"));
        source.AddAbility(new KeywordAbility("Deathtouch"));
        var target = new Creature("Colossal Dreadmaw", "{4}{G}{G}", 6, 6);

        DamageFunnel.Deal(target, 1, source, bus: new ReplacementBus());

        alice.LifeTotal.Should().Be(21, "CR 702.15b — lifelink applies to any damage");
        target.MarkedForDestructionByDeathtouch.Should().BeTrue("CR 702.2b — any damage from a deathtouch source");
    }

    [Fact]
    public void DamageWithNoDeterminableSource_IsReported()
    {
        var events = new EventBus();
        var seen = new List<DamageWithoutSourceEvent>();
        events.Subscribe<DamageWithoutSourceEvent>(seen.Add);
        var previous = EventBusRegistry.Default;
        EventBusRegistry.SetDefault(events);
        try
        {
            var target = Bear();
            DamageFunnel.Deal(target, 2);
            seen.Should().ContainSingle().Which.Amount.Should().Be(2);
            target.Damage.Should().Be(2, "the damage is still dealt; the report is the guard failure");
        }
        finally
        {
            EventBusRegistry.SetDefault(previous);
        }
    }
}
