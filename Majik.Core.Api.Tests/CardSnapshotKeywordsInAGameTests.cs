using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3729: a card snapshot lists the permanent's keywords by name, printed and
/// granted (CR 702, 613.1f), without the engine's internal marker keywords.
/// Before, every keyword reached the client as a nameless "static ability",
/// and a granted one not at all.
/// </summary>
public sealed class CardSnapshotKeywordsInAGameTests
{
    private static CardSnapshotDto Card(GameStateDto state, Guid player, string name) =>
        state.Players.Single(p => p.Id == player).Battlefield.Cards.Single(c => c.Name == name);

    /// <summary>Alice casts Crash Through ("Creatures you control gain trample
    /// until end of turn") in her first main phase; her view is taken at her
    /// next priority with an empty stack, as a client receives it.</summary>
    [Fact]
    public async Task PrintedAndGrantedKeywords_AreListedByName_AndMarkersAreNot()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Crash Through"], Battlefield: ["Serra Angel", "Mogg Flunkies", "Mountain"]),
            new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, "Crash Through");
        GameStateDto? before = null, after = null;
        await t.RunAsync(_ =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (before is null)
            {
                before = t.Facade.GetStateFor(t.Alice.Id);
                return LiveTable.Cast(spell);
            }
            after ??= t.Facade.GetStateFor(t.Alice.Id);
            return null;
        });
        t.Problems.Should().BeEmpty();
        before.Should().NotBeNull();
        after.Should().NotBeNull("Crash Through resolved and Alice got priority again");

        Card(before!, t.Alice.Id, "Serra Angel").Keywords.Should().BeEquivalentTo(new[] { "Flying", "Vigilance" });
        Card(before!, t.Alice.Id, "Mogg Flunkies").Keywords.Should()
            .BeEmpty("\"can't attack or block alone\" is an engine marker, not a keyword");

        Card(after!, t.Alice.Id, "Serra Angel").Keywords.Should()
            .BeEquivalentTo(new[] { "Flying", "Vigilance", "Trample" }, "Crash Through granted trample");
        Card(after!, t.Alice.Id, "Mogg Flunkies").Keywords.Should().Equal("Trample");
        Card(after!, t.Alice.Id, "Mountain").Keywords.Should().BeEmpty("a land is not a creature you control");
    }
}
