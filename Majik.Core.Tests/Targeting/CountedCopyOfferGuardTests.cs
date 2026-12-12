using FluentAssertions;
using Majik.Core.Decisions;
using Majik.Core.Services;
using Spell = Majik.Core.Spells.Spell;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Targeting;

[Trait("Category", "Guard")]
public class CountedCopyOfferGuardTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ADepartedFirstTargetCanOnlyBeKeptButTheRemainingTargetsCanSwap()
    {
        // Fail the allocation budget on a small board before trying twelve.
        foreach (int count in new[] { 5, 6, 7, 12 }) await CheckCopy(count);
    }

    private async Task CheckCopy(int count)
    {
        using var game = new TestGame();
        var creatures = Enumerable.Range(0, count).Select(_ => game.Place(game.Alice, "Grizzly Bears")).ToArray();
        var card = game.Place(game.Alice, "Eerie Interlude", ZoneType.Hand);
        game.AddMana(game.Alice, "2W");
        var agent = game.Script(game.Alice);
        agent.QueueTargets(creatures);
        (await game.CastAsync(game.Alice, card)).Should().BeTrue();
        var stack = game.Services.Stack;
        var original = (Spell)stack.Top!;
        game.Leave(creatures[0], ZoneType.Exile);
        agent.TargetRequestsSeen.Clear();
        agent.QueueTargets([creatures[2]]);
        agent.QueueTargets([creatures[1]]);
        for (int i = 3; i < count; i++) agent.QueueTargets([]);

        // The scripted decisions complete synchronously. Count just the copy,
        // including all prompts, with a budget proportional to the graph size.
        var decisions = AgentDecisions.Of(agent);
        var context = game.Context();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var copying = SpellCopier.PushCopyOfTopSpellAsync(stack, original, decisions, context);
        bool synchronous = copying.IsCompletedSuccessfully;
        await copying;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        synchronous.Should().BeTrue();
        output.WriteLine($"{count} positions, {bytes} bytes for the copy");
        bytes.Should().BeLessThan(256_000L + 4096L * count * count);

        agent.TargetRequestsSeen.Should().HaveCount(count - 1);
        agent.TargetRequestsSeen[0].Description.Should().Contain($"(2/{count})");
        var copy = (Spell)stack.Top!;
        copy.IsTargetLegal(0, context).Should().BeFalse("CR 400.7: the copy kept the departed object");
        original.ChosenTargets.Should().Equal(creatures);
        (creatures[1], creatures[2]) = (creatures[2], creatures[1]);
        copy.ChosenTargets.Should().Equal(creatures);
    }
}
