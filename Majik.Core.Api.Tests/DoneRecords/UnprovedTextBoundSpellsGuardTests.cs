using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DoneRecords;

/// <summary>
/// #3936 — the spells with no definition that a template came to bind whole
/// stay refused as not proved (<see cref="UnprovedTextBoundSpells"/>): a spell
/// with no definition has no done record (#4884), so no other rule would
/// refuse them (#4937 is the class).
/// </summary>
public sealed class UnprovedTextBoundSpellsGuardTests
{
    [Fact]
    public void EveryListedSpell_HasNoDefinition_AndOnlyThisRuleRefusesIt()
    {
        var repo = new EmbeddedCardRepository();
        foreach (var name in UnprovedTextBoundSpells.Names)
        {
            var row = repo.GetByName(name);
            row.Should().NotBeNull($"{name} is a card of the pool");
            row!.Name.Should().Be(name);
            (row.TypeLine.Contains("Instant", StringComparison.Ordinal) || row.TypeLine.Contains("Sorcery", StringComparison.Ordinal))
                .Should().BeTrue($"{name} is a spell bound from its text");
            EmbeddedCardRepository.HasFactory(name).Should().BeFalse(
                $"{name} has a definition now: its done record judges it, so it leaves the list");
            CardImplementation.IsImplementedInFull(name, out var other).Should().BeTrue(
                $"{name} is listed because nothing else refuses it; another rule does now ({other}), so it leaves the list");
            var refusal = CardImplementation.RefusalOf(name);
            refusal.Should().NotBeNull(name);
            refusal!.Summary.Should().Be(CardRecords.NotProvedSummary);
            refusal.Reason.Should().Contain(name).And.Contain($"#{UnprovedTextBoundSpells.Issue}");
        }
    }

    [Theory]
    [InlineData("Catalog", "2U")]
    [InlineData("Macabre Waltz", "1B")]
    [InlineData("Unmake the Graves", "4B")]
    public async Task InAPlayersGame_AListedSpellIsNotCast_AndAProvingGameCastsIt(string name, string mana)
    {
        var players = new TestGame(playersGame: true);
        var refused = players.Place(players.Alice, name, ZoneType.Hand);
        players.Place(players.Alice, "Grizzly Bears", ZoneType.Graveyard);
        players.AddMana(players.Alice, mana);

        CardImplementation.IsPlayable(refused, out var reason).Should().BeFalse();
        reason.Should().Contain("not proved").And.Contain($"#{UnprovedTextBoundSpells.Issue}");
        (await players.CastAsync(players.Alice, refused)).Should().BeFalse("a player's game refuses a spell that is not proved");
        refused.Zone.Should().Be(ZoneType.Hand);
        CardPlayability.Of(refused).Summary.Should().Be(CardRecords.NotProvedSummary);

        var proving = new TestGame();
        var allowed = proving.Place(proving.Alice, name, ZoneType.Hand);
        CardImplementation.IsPlayable(allowed, out _).Should().BeTrue("a game built to prove cards plays it");
    }
}
