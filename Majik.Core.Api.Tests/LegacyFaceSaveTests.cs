using System.Text.Json;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Xunit;

namespace Majik.Core.Api.Tests;

[Trait("Category", "Guard")]
public sealed class LegacyFaceSaveTests
{
    // These two operand-binding tests deliberately replay a historical command format.
    // Only the test fixture reader substitutes the build on the in-memory copy.
    private static GameSnapshot DelverFixtureForOperandReplay()
    {
        using var input = typeof(LegacyFaceSaveTests).Assembly.GetManifestResourceStream(
            "Majik.Core.Api.Tests.Fixtures.legacy-delver-save.json")!;
        return JsonSerializer.Deserialize<GameSnapshot>(input, JsonSerializerOptions.Web)!
            with { EngineBuildId = GameSnapshot.CurrentEngineBuildId };
    }

    private static GameFacade Position(bool another = false) => LiveTable.Create(
        new Seat(Hand: ["Giant Growth"], Battlefield: ["Forest", "Delver of Secrets"],
            Library: Enumerable.Repeat("Lightning Bolt", 12).ToArray(), Wastes: 0),
        new Seat(Battlefield: another ? ["Delver of Secrets"] : [], Wastes: 12)).Facade;

    [Theory]
    [InlineData("legacy-vorinclex-save.json", true)]
    [InlineData("legacy-vorinclex-save.json", false)]
    [InlineData("legacy-fable-save.json", true)]
    [InlineData("legacy-fable-save.json", false)]
    public async Task RefusesMainSaveBeforeBuildingTheGame(string fixture, bool logOnly)
    {
        // Captured on main at empty-stack priority: Whirler Virtuoso gave three energy
        // with Vorinclex in play, or Fable's first chapter made its Goblin.
        using var input = typeof(LegacyFaceSaveTests).Assembly.GetManifestResourceStream(
            $"Majik.Core.Api.Tests.Fixtures.{fixture}")!;
        var saved = JsonSerializer.Deserialize<GameSnapshot>(input, JsonSerializerOptions.Web)!;
        saved.State.Stack.Should().BeEmpty();
        var permanent = fixture == "legacy-vorinclex-save.json" ? "Whirler Virtuoso" : "Goblin Shaman";
        saved.State.Players[0].Battlefield.Cards.Should().Contain(c => c.Name == permanent);
        GameFacade Build() => throw new InvalidOperationException("Game creation preceded the build check.");
        var restore = () => logOnly ? GameFacade.Rehydrate(Build, saved.Seed, saved.Log, saved.EngineBuildId)
            : GameFacade.FromSnapshot(saved, Build);
        await restore.Should().ThrowAsync<InvalidOperationException>().WithMessage("*save*different version*");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusesADifferentRecordedBuild(bool logOnly)
    {
        using var game = Position();
        var saved = game.SaveSnapshot() with { EngineBuildId = "another-build" };
        GameFacade Build() => throw new InvalidOperationException("Game creation preceded the build check.");
        var restore = () => logOnly ? GameFacade.Rehydrate(Build, saved.Seed, saved.Log, saved.EngineBuildId)
            : GameFacade.FromSnapshot(saved, Build);
        await restore.Should().ThrowAsync<InvalidOperationException>().WithMessage("*save*different version*");
    }

    [Fact]
    public async Task RestoresTheFrontTargetWhoseSavedNameIsTheBack()
    {
        var old = DelverFixtureForOperandReplay();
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
        var replay = () => GameFacade.FromSnapshot(DelverFixtureForOperandReplay(), () => Position(another: true), f => partial = f);
        await replay.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*ChooseTargetsCommand*TargetInstanceIds[0]*2 legal matches*");
        partial!.FullGameTask!.IsCompleted.Should().BeTrue();
    }
}
