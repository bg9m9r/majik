using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4089 — a triggered ability resolves even if its source has left the
/// battlefield (CR 113.7a, 603.6a), for every trigger, not only enters ones;
/// and an "exile … until this leaves the battlefield" ability exiles nothing
/// when its source has already left as it resolves (CR 610.3c). Real games:
/// Bob destroys or kills the source while its ability waits on the stack.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class AbilityResolvesWithoutItsSourceInAGameTests
{
    private static readonly string[] Lands =
    [
        "Plains", "Plains", "Plains", "Plains", "Island", "Island", "Island", "Island",
        "Swamp", "Swamp", "Swamp", "Swamp", "Mountain", "Mountain", "Mountain", "Mountain",
        "Forest", "Forest", "Forest", "Forest",
    ];

    /// <summary>Alice casts <paramref name="spell"/> (when given) in her main
    /// phase. When an ability of <paramref name="source"/> waits on the stack,
    /// Bob casts <paramref name="response"/> (when given) at that permanent.</summary>
    private static async Task<(LiveTable T, bool Responded)> Play(
        string source, string? response, string? spell = null,
        string[]? aliceHand = null, string[]? aliceBf = null, string[]? bobHand = null, Action<LiveTable>? setup = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [.. spell is null ? [] : new[] { spell }, .. aliceHand ?? []], Battlefield: [.. Lands, .. aliceBf ?? []]),
            new Seat(Hand: [.. response is null ? [] : new[] { response }, .. bobHand ?? []], Battlefield: [.. Lands, "Grizzly Bears"]));
        var card = spell is null ? null : t.In(t.Alice, ZoneType.Hand, spell);
        var cast = spell is null;
        var responded = false;
        setup?.Invoke(t);

        GameCommand? Alice(PromptDto p)
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(card!);
        }
        GameCommand? Bob(PromptDto p)
        {
            if (responded || response is null) return null;
            var src = t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == source);
            if (src is null || t.Facade.LiveStack.Top is not ITriggeredAbility { Source: var s } || !ReferenceEquals(s, src)) return null;
            responded = true;
            t.PreferTargets.Clear();
            t.PreferTargets.Add(src.InstanceId);
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, response));
        }

        await t.RunAsync(Alice, Bob);
        t.Problems.Should().BeEmpty();
        return (t, responded);
    }

    [Fact]
    public async Task GibberingDescent_DestroyedInResponseToItsUpkeepTrigger_AliceStillLosesOneAndDiscards()
    {
        var (t, responded) = await Play("Gibbering Descent", "Disenchant", aliceHand: ["Grizzly Bears"], aliceBf: ["Gibbering Descent"]);

        responded.Should().BeTrue();
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().BeEquivalentTo(["Gibbering Descent", "Grizzly Bears"]);
        t.Alice.LifeTotal.Should().Be(19, "the upkeep trigger resolves without its source (CR 113.7a)");
    }

    [Fact]
    public async Task RampagingFerocidon_KilledInResponseToItsTrigger_StillDealsOne()
    {
        var (t, responded) = await Play("Rampaging Ferocidon", "Lightning Bolt", spell: "Grizzly Bears", aliceBf: ["Rampaging Ferocidon"]);

        responded.Should().BeTrue();
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain("Rampaging Ferocidon");
        t.Alice.LifeTotal.Should().Be(19, "Ferocidon deals the damage as it last existed (CR 113.7a, 608.2h)");
    }

    /// <summary>CR 603.4 — an intervening "if" is checked again as the ability
    /// resolves; a source that has left is read as it last existed (CR 608.2h).
    /// Bloodchief Ascension with three quest counters: Alice's Bolt kills Bob's
    /// Grizzly Bears, and Bob destroys the Ascension in response to its
    /// trigger. Bob still loses 2 and Alice gains 2.</summary>
    [Fact]
    public async Task BloodchiefAscension_DestroyedInResponse_StillDrainsByItsLastCounters()
    {
        var (t, responded) = await Play("Bloodchief Ascension", "Disenchant", spell: "Lightning Bolt", aliceBf: ["Bloodchief Ascension"],
            setup: t =>
            {
                ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Bloodchief Ascension")).Counters.Add(Majik.Core.Counters.CounterType.Quest, 3);
                t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
            });

        responded.Should().BeTrue();
        t.Bob.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears");
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain("Bloodchief Ascension");
        t.Bob.LifeTotal.Should().Be(18, "the Ascension had three quest counters as it last existed");
        t.Alice.LifeTotal.Should().Be(22);
    }

    /// <summary>CR 610.3c — the "until" exile does nothing once its source has
    /// left; with no response the target is exiled (the control).</summary>
    [Theory]
    [InlineData("Banishing Light", "Disenchant")]
    [InlineData("Cast Out", "Disenchant")]
    [InlineData("Conclave Tribunal", "Disenchant")]
    [InlineData("Leyline Binding", "Disenchant")]
    [InlineData("Borrowed Time", "Disenchant")]
    [InlineData("Glass Casket", "Disenchant")]
    [InlineData("Portable Hole", "Disenchant")]
    [InlineData("Touch the Spirit Realm", "Disenchant")]
    public async Task AnUntilThisLeavesExile_ExilesNothing_WhenItsSourceHasLeft(string name, string response)
    {
        var (control, _) = await Play(name, null, spell: name);
        control.Bob.Zones.Exile.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears", "with no response the Bears are exiled");

        var (t, responded) = await Play(name, response, spell: name);

        responded.Should().BeTrue();
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain(name);
        t.Bob.Zones.Exile.GetCards().Should().BeEmpty("the source left before its ability resolved (CR 610.3c)");
        t.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears");
    }

    [Theory]
    [InlineData("Brain Maggot", "Grizzly Bears")]
    [InlineData("Kitesail Freebooter", "Shock")] // a noncreature, nonland card
    [InlineData("Deep-Cavern Bat", "Grizzly Bears")]
    public async Task AnUntilThisLeavesHandExile_ExilesNothing_WhenItsSourceHasLeft(string name, string held)
    {
        var (control, _) = await Play(name, null, spell: name, bobHand: [held]);
        control.Bob.Zones.Exile.GetCards().Select(c => c.Name).Should().Contain(held, "with no response the card is taken");

        var (t, responded) = await Play(name, "Lightning Bolt", spell: name, bobHand: [held]);

        responded.Should().BeTrue();
        t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain(name);
        t.Bob.Zones.Exile.GetCards().Should().BeEmpty("the source left before its ability resolved (CR 610.3c)");
        t.Bob.Zones.Hand.GetCards().Select(c => c.Name).Should().Contain(held);
    }
}
