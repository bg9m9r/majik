using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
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

    // A prevention that stays past the turn.
    private sealed class PreventAll : IDamagePrevention
    {
        public bool OneShot => false;
        public object? Tag => this;
        public bool Applies(DamageIntent intent, IReadOnlyList<object> history) => true;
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
        walker.SetZone(Majik.Core.Zones.ZoneType.Battlefield);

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

    // ── #3991 G2: one damage event per funnel call ─────────────────────────

    /// <summary>Every damage the funnel deals publishes exactly one damage
    /// event, with its source and the amount dealt, whatever the target; a
    /// prevented damage publishes none.</summary>
    [Fact]
    public void EachFunnelCall_PublishesExactlyOneDamageEvent_AndNoneWhenPrevented()
    {
        var alice = new Player("Alice", 20);
        var bob = new Player("Bob", 20);
        var events = new EventBus();
        var dealt = new List<DamageDealtEvent>();
        events.Subscribe<DamageDealtEvent>(dealt.Add);
        events.Subscribe<CombatDamageDealtEvent>(dealt.Add);
        var bolt = new Instant("Lightning Bolt", "{R}");
        bolt.SetOwner(alice); bolt.SetController(alice);
        var bear = Bear(bob);
        var attacker = Bear(alice);

        DamageFunnel.Deal(bear, 1, bolt, events: events);
        DamageFunnel.Deal(bob, 2, bolt, events: events);
        DamageFunnel.Deal(bob, 2, attacker, combat: true, events: events);

        dealt.Should().HaveCount(3, "one event per damage dealt");
        dealt[0].Should().Match<DamageDealtEvent>(e => e.SourceCard == bolt && e.TargetCard == bear && e.Amount == 1 && e.DamageType == DamageType.Spell);
        dealt[1].Should().Match<DamageDealtEvent>(e => e.SourceCard == bolt && e.TargetPlayer == bob && e.Amount == 2);
        dealt[2].Should().BeOfType<CombatDamageDealtEvent>().Which.Amount.Should().Be(2);

        var shield = new ReplacementBus();
        shield.Register(new Recorder { Prevent = true });
        DamageFunnel.Deal(bob, 3, bolt, bus: shield, events: events).Should().Be(0);
        dealt.Should().HaveCount(3, "prevented damage is not dealt, so no event (CR 615.5)");
    }

    /// <summary>CR 615.12 — where damage can't be prevented, a prevention is
    /// skipped and the damage is dealt; a replacement that is not a
    /// prevention still applies.</summary>
    [Fact]
    public void DamageThatCantBePrevented_SkipsPreventions_ButNotOtherReplacements()
    {
        var bob = new Player("Bob", 20);
        var bolt = new Instant("Lightning Bolt", "{R}");
        var bus = new ReplacementBus();
        bus.Register<DamageIntent>(new PreventAll());
        bus.RegisterSuppressor(new DamageCantBePreventedThisTurn());

        DamageFunnel.Deal(bob, 3, bolt, bus: bus).Should().Be(3);
        bob.LifeTotal.Should().Be(17);

        bus.Register<DamageIntent>(new DamageDoubleReplacement(_ => true));
        DamageFunnel.Deal(bob, 1, bolt, bus: bus).Should().Be(2, "doubling is a replacement, not a prevention");

        bus.ExpireEndOfTurn();
        DamageFunnel.Deal(bob, 3, bolt, bus: bus).Should().Be(0, "the suppression ends with the turn, so the shield prevents again");
    }
}
