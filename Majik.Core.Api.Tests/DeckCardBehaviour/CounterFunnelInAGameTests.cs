using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4618 — a card that puts counters puts them through the counter funnel, so
/// the replacements apply (CR 614.1a), "can't have counters" holds and the
/// placement is announced (CR 122.6, 603.2). Real games, deck-built cards,
/// through the facade. Each of these cards used to write the counter bag itself.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CounterFunnelInAGameTests
{
    [Theory]
    [InlineData(new string[0], 1)]
    [InlineData(new[] { "Hardened Scales" }, 2)]
    public async Task ScavengingOoze_PutsItsCounterThroughTheReplacements(string[] others, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Scavenging Ooze", "Forest", .. others]),
            new Seat(Graveyard: ["Grizzly Bears"]));
        var ooze = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Scavenging Ooze");
        var bears = t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears");
        var put = Put(t, ooze);
        t.PreferTargets.Add(bears.InstanceId);

        await t.RunAsync(Activate(t, ooze));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Exile);
        ooze.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(expected);
        put.Should().Equal([expected], "the counters were put on it, so they are announced (CR 122.6)");
    }

    // CR 616.1 — two replacements now see the counter, and the order matters.
    [Theory]
    [InlineData(0, 4)] // Hardened Scales first: (1 + 1) * 2
    [InlineData(1, 3)] // Doubling Season first: 1 * 2 + 1
    public async Task ScavengingOoze_UnderTwoReplacements_ItsControllerOrdersThem(int answer, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Scavenging Ooze", "Forest", "Hardened Scales", "Doubling Season"]),
            new Seat(Graveyard: ["Grizzly Bears"]));
        var ooze = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Scavenging Ooze");
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears").InstanceId);
        t.ModeAnswer = answer;

        await t.RunAsync(Activate(t, ooze));

        t.Problems.Should().BeEmpty();
        ooze.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(expected);
    }

    [Theory]
    [InlineData(new string[0], 1)]
    [InlineData(new[] { "Solemnity" }, 0)]
    public async Task RatchetBomb_CannotGetAChargeCounterUnderSolemnity(string[] others, int expected)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Ratchet Bomb", .. others]), new Seat());
        var bomb = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ratchet Bomb");
        var put = Put(t, bomb);

        await t.RunAsync(Activate(t, bomb));

        t.Problems.Should().BeEmpty();
        bomb.IsTapped.Should().BeTrue("the ability resolved");
        bomb.Counters.Count(CounterType.Charge).Should().Be(expected);
        put.Sum().Should().Be(expected);
    }

    // "Put a page counter on this artifact" is printed in the cost, so Doubling
    // Season's "if an effect would put" does not see it (CR 614.16).
    [Fact]
    public async Task MazemindTome_PageCounterIsNotDoubled()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Mazemind Tome", "Doubling Season"]), new Seat());
        var tome = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mazemind Tome");
        var put = Put(t, tome);

        await t.RunAsync(Activate(t, tome));

        t.Problems.Should().BeEmpty();
        tome.Counters.Count(CounterType.Page).Should().Be(1);
        put.Should().Equal(1);
    }

    // The funnel finds the game's event bus itself, so "counters are put on"
    // abilities see counters from every card, whatever it passes.
    [Fact]
    public async Task BaskingBroodscale_SeesTheCounterGavonyTownshipPuts()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Basking Broodscale", "Gavony Township", "Forest", "Forest", "Plains", "Plains"]),
            new Seat());
        var scale = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Basking Broodscale");
        var township = t.In(t.Alice, ZoneType.Battlefield, "Gavony Township");
        var put = Put(t, scale);

        await t.RunAsync(Activate(t, township));

        t.Problems.Should().BeEmpty();
        scale.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        put.Should().Equal(1);
        t.Alice.Zones.Battlefield.GetCards().Select(c => c.Name)
            .Should().Contain("Eldrazi Spawn", "its trigger saw the counter (CR 603.2)");
    }

    private static List<int> Put(LiveTable t, Permanent on)
    {
        var put = new List<int>();
        t.Facade.EventBus.Subscribe<CounterAddedEvent>(e =>
        {
            if (ReferenceEquals(e.Target, on)) put.Add(e.Amount);
        });
        return put;
    }

    /// <summary>Alice activates <paramref name="source"/>'s first non-mana
    /// ability once in her main phase.</summary>
    private static Func<PromptDto, GameCommand?> Activate(LiveTable t, ICard source)
    {
        var sent = false;
        return p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var ability = p.LegalActions?.ActivatableAbilities?
                .FirstOrDefault(a => a.PermanentInstanceId == source.InstanceId && a.Kind == "Activated");
            if (ability is null) return null;
            sent = true;
            return new ActivateAbilityCommand(source.InstanceId, ability.AbilityId);
        };
    }
}
