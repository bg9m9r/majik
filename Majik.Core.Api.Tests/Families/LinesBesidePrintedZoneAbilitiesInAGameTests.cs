using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5068 — the lines printed beside a hand ability the family of printed zone
/// abilities proves, on cards that are fully proved once these are.
/// </summary>
public sealed class LinesBesidePrintedZoneAbilitiesInAGameTests
{
    /// <summary>CR 702.28b — a creature with shadow blocks and is blocked by
    /// only creatures with shadow.</summary>
    [Theory]
    [Validates("Spirit en-Dal", 1)]
    [InlineData("Spirit en-Dal", "Grizzly Bears", false)]
    [InlineData("Grizzly Bears", "Spirit en-Dal", false)]
    [InlineData("Spirit en-Dal", "Spirit en-Dal", true)]
    // The refused block is the subject.
    [ExpectsContainedFault]
    public async Task Shadow_BlocksAndIsBlockedOnlyByShadow(string attacking, string blocking, bool legal)
    {
        using var game = new TestGame(new TestSeat(Deck: ["Wastes", "Wastes"]), new TestSeat(Deck: ["Wastes", "Wastes"]));
        var attacker = (Creature)game.Place(game.Alice, attacking);
        var blocker = (Creature)game.Place(game.Bob, blocking);
        var blocks = game.Record<Majik.Core.Domain.DomainEvents.CreatureBlocksEvent>();
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(attacker, game.Bob)]));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new BlockerDeclaration(blocker, attacker)]));

        using var faults = Majik.Core.Game.EngineDiagnostics.Collect();
        await game.RunTurnAsync(game.Alice);

        blocks.Should().HaveCount(legal ? 1 : 0);
        faults.Faults.Should().HaveCount(legal ? 0 : 1);
    }
}
