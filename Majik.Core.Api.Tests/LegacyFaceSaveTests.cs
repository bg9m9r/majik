using System.Text.Json;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Xunit;

namespace Majik.Core.Api.Tests;

[Trait("Category", "Guard")]
public sealed class LegacyFaceSaveTests
{
    private static GameSnapshot Read()
    {
        using var input = typeof(LegacyFaceSaveTests).Assembly.GetManifestResourceStream(
            "Majik.Core.Api.Tests.Fixtures.legacy-delver-save.json")!;
        return JsonSerializer.Deserialize<GameSnapshot>(input, JsonSerializerOptions.Web)!;
    }

    private static GameFacade Position(bool another = false) => LiveTable.Create(
        new Seat(Hand: ["Giant Growth"], Battlefield: ["Forest", "Delver of Secrets"],
            Library: Enumerable.Repeat("Lightning Bolt", 12).ToArray(), Wastes: 0),
        new Seat(Battlefield: another ? ["Delver of Secrets"] : [], Wastes: 12)).Facade;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusesMainSaveAtEmptyStackPriorityAfterFablesFirstChapter(bool logOnly)
    {
        // Capture from main (7d980e1ce), after chapter I had already made its Goblin.
        using var input = typeof(LegacyFaceSaveTests).Assembly.GetManifestResourceStream(
            "Majik.Core.Api.Tests.Fixtures.legacy-fable-save.json")!;
        var saved = JsonSerializer.Deserialize<GameSnapshot>(input, JsonSerializerOptions.Web)!;
        saved.State.Stack.Should().BeEmpty();
        saved.State.Players[0].Battlefield.Cards.Should().Contain(c => c.Name == "Goblin Shaman");
        GameFacade Position() => LiveTable.Create(
            new Seat(Hand: ["Fable of the Mirror-Breaker"]), new Seat()).Facade;
        var restore = () => logOnly ? GameFacade.Rehydrate(Position, saved.Seed, saved.Log) :
            GameFacade.FromSnapshot(saved, Position);
        await restore.Should().ThrowAsync<InvalidOperationException>().WithMessage("*save*Saga rules*");
    }

    [Fact]
    public async Task RefusesAnUnversionedGameWithASagaOnTheBackOfASorcery()
    {
        var replay = () => GameFacade.FromSnapshot(Read(), () => LiveTable.Create(
            new Seat(Hand: ["Esper Origins // Summon: Esper Maduin"]), new Seat()).Facade);
        await replay.Should().ThrowAsync<InvalidOperationException>().WithMessage("*save*Saga rules*");
    }

    [Fact]
    public async Task RestoresTheFrontTargetWhoseSavedNameIsTheBack()
    {
        var old = Read();
        old.InstanceKeys.Should().BeNull();
        var original = old.Log.Select(l => l.Command).OfType<ChooseTargetsCommand>().Single().TargetInstanceIds.Single();
        old.InstanceNames![original].Should().Be("Insectile Aberration");
        using var rebuilt = await GameFacade.FromSnapshot(old, () => Position());
        var back = rebuilt.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == "Insectile Aberration");
        back.InstanceId.Should().NotBe(original);
        rebuilt.Log.Actions.Select(l => l.Command).OfType<ChooseTargetsCommand>().Single().TargetInstanceIds.Should().Equal(back.InstanceId);
        rebuilt.Log.Count.Should().Be(old.Log.Count + 1);
        rebuilt.Log.Actions.Select(l => l.Command).OfType<ChooseYesNoCommand>()
            .Should().ContainSingle(c => c.Answer, "legacy Delver automatically revealed an instant");
    }

    [Fact]
    public async Task ReportsTheAmbiguousLegacyTargetAndCommand()
    {
        GameFacade? partial = null;
        var replay = () => GameFacade.FromSnapshot(Read(), () => Position(another: true), f => partial = f);
        await replay.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*ChooseTargetsCommand*TargetInstanceIds[0]*2 legal matches*");
        partial!.FullGameTask!.IsCompleted.Should().BeTrue();
    }
}
