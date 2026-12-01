using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4200 — CR 701.5a / 603.3 / 113.7: each firing of a triggered ability is
/// its own object on the stack. The engine puts the same ability object on the
/// stack once per firing, so a counter must remove the one firing it targets
/// (chosen by its entry id) and leave the others to resolve.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CounterOneFiringInAGameTests
{
    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Plains", "Island", "Island", "Island", "Island",
        "Swamp", "Swamp", "Swamp", "Swamp",
    ];

    /// <summary>Day of Judgment (Wrath of God is refused by #4156 while it is on PartialTemplateBinds, #4201) destroys Zulaport Cutthroat and Alice's other
    /// creatures together: its ability fires once per creature. Bob's Tale's
    /// End counters the top firing; every other firing still drains him.</summary>
    [Fact]
    public async Task TalesEnd_CountersTheTopFiring_TheOtherFiringsStillResolve()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Day of Judgment"], Battlefield: [.. Lands, "Zulaport Cutthroat", "Grizzly Bears", "Grizzly Bears"]),
            new Seat(Hand: ["Tale's End"], Battlefield: Lands));
        var wrath = t.In(t.Alice, ZoneType.Hand, "Day of Judgment");
        var zulaport = t.In(t.Alice, ZoneType.Battlefield, "Zulaport Cutthroat");
        var talesEnd = t.In(t.Bob, ZoneType.Hand, "Tale's End");
        int Firings() => FiringsOf(t, zulaport).Count;
        var firingsWhenCountered = 0;
        var alice = new Script().Step(_ => t.AliceTurn && t.IsMain && t.StackCount == 0, _ => LiveTable.Cast(wrath));
        var bob = new Script().Step(_ => Firings() >= 2 && TopIsFiringOf(t, zulaport), _ =>
        {
            firingsWhenCountered = Firings();
            return Aimed(t, talesEnd, t.Facade.LiveStack.TopEntryId!.Value);
        });

        await t.RunAsync(alice.Run, bob.Run);

        t.Problems.Should().BeEmpty();
        bob.Done.Should().Be(1, "Bob cast Tale's End at the top firing");
        talesEnd.Zone.Should().Be(ZoneType.Graveyard);
        firingsWhenCountered.Should().BeGreaterThanOrEqualTo(2);
        t.Bob.LifeTotal.Should().Be(20 - (firingsWhenCountered - 1),
            "only the targeted firing is countered; each other firing drains Bob for 1 (CR 701.5a)");
        t.Alice.LifeTotal.Should().Be(20 + (firingsWhenCountered - 1));
    }

    /// <summary>Brain Maggot's ability waits; Ephemerate flickers the Maggot,
    /// so the returned Maggot's ability goes above (two firings of one ability).
    /// Bob's Tale's End counters the OLDER firing, below the top: the newer one,
    /// for the Maggot now on the battlefield, still resolves and exiles a card.</summary>
    [Fact]
    public async Task TalesEnd_CountersTheOlderFiringBelowTheTop_TheNewerStillExiles()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brain Maggot", "Ephemerate"], Battlefield: Lands),
            new Seat(Hand: ["Tale's End", "Grizzly Bears", "Shock"], Battlefield: Lands));
        var maggot = t.In(t.Alice, ZoneType.Hand, "Brain Maggot");
        var ephemerate = t.In(t.Alice, ZoneType.Hand, "Ephemerate");
        var talesEnd = t.In(t.Bob, ZoneType.Hand, "Tale's End");
        var alice = new Script()
            .Step(_ => t.AliceTurn && t.IsMain && t.StackCount == 0, _ => LiveTable.Cast(maggot))
            .Step(_ => t.AliceTurn && TopIsFiringOf(t, maggot) && FiringsOf(t, maggot).Count == 1,
                _ => Aimed(t, ephemerate, maggot.InstanceId));
        var bob = new Script().Step(_ => FiringsOf(t, maggot).Count == 2 && TopIsFiringOf(t, maggot),
            _ => Aimed(t, talesEnd, FiringsOf(t, maggot)[0]));

        await t.RunAsync(alice.Run, bob.Run);

        t.Problems.Should().BeEmpty();
        alice.Done.Should().Be(2);
        bob.Done.Should().Be(1, "Bob cast Tale's End at the older firing");
        talesEnd.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.Zones.Exile.GetCards().Should().ContainSingle(
            "the newer firing was not countered and exiles a card for the Maggot now on the battlefield");
    }

    /// <summary>The entry ids of <paramref name="source"/>'s triggered abilities on the stack, bottom first.</summary>
    private static List<Guid> FiringsOf(LiveTable t, ICard source) =>
        t.Facade.LiveStack.GetAll().Zip(t.Facade.LiveStack.GetEntryIds())
            .Where(p => p.First is ITriggeredAbility { Source: var s } && ReferenceEquals(s, source))
            .Select(p => p.Second).ToList();

    private static bool TopIsFiringOf(LiveTable t, ICard source) =>
        t.Facade.LiveStack.Top is ITriggeredAbility { Source: var s } && ReferenceEquals(s, source);

    private static GameCommand Aimed(LiveTable t, ICard spell, params Guid[] targets)
    {
        t.PreferTargets.Clear();
        t.PreferTargets.AddRange(targets);
        return LiveTable.Cast(spell);
    }

    private sealed class Script
    {
        private readonly List<(Func<PromptDto, bool> When, Func<PromptDto, GameCommand?> Do)> _steps = new();
        public int Done { get; private set; }
        public Script Step(Func<PromptDto, bool> when, Func<PromptDto, GameCommand?> act) { _steps.Add((when, act)); return this; }
        public GameCommand? Run(PromptDto p)
        {
            if (Done >= _steps.Count || !_steps[Done].When(p)) return null;
            var c = _steps[Done].Do(p);
            if (c is not null) Done++;
            return c;
        }
    }
}
