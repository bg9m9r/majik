using FluentAssertions;
using Majik.Core.CardText;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families.Fixtures;

/// <summary>
/// The six cells of the worked example <see cref="GainLifeFixtureFamily"/> (line-shape proof design
/// 4.6), each a real game with printed cards: the baseline for every reading, a stolen permanent, a
/// source that left, three seats, a replacement effect and a copy of the spell.
/// </summary>
public sealed class GainLifeFixtureProofTests
{
    private const string F = GainLifeFixtureFamily.FamilyId;

    public static TheoryData<int> Readings()
    {
        var data = new TheoryData<int>();
        foreach (var reading in ProofRunner.For(new GainLifeFixtureProof()).Cases.Cast<GainLifeNode>()) data.Add(reading.Amount);
        return data;
    }

    [Theory]
    [MemberData(nameof(Readings))]
    [ProvesFamily(F, Scenario.Baseline)]
    public async Task Baseline_EveryReadingGainsExactlyThatMuch(int amount) =>
        await ProofRunner.For(new GainLifeFixtureProof()).Baseline(new GainLifeNode(amount));

    [Fact]
    public void TheReader_TakesAWholeLine_AndRendersItBack()
    {
        var family = new GainLifeFixtureFamily();
        family.Read(new Phrase("You gain 3 life."), null!).Should().Be(new GainLifeNode(3));
        family.Render(new GainLifeNode(3), null!).Should().Be("You gain 3 life.");
        foreach (var other in new[] { "You gain 3 life", "You gain 3 life. Draw a card.", "You gain X life.", "Target player gains 3 life.", "You gain 0 life." })
            family.Read(new Phrase(other), null!).Should().BeNull(other);
    }

    // CR 109.5, 603.3a — "you" is the controller of the ability, not the owner of the permanent.
    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public async Task ControlChange_TheControllerGains_NotTheOwner()
    {
        using var scene = new Scene();
        var game = scene.Game;

        ScenarioKit.Steal(game, owner: game.Bob, controller: game.Alice, "Healer of the Glade");
        await game.ResolveAsync();

        game.Alice.LifeTotal.Should().Be(23);
        game.Bob.LifeTotal.Should().Be(20);
    }

    // CR 113.7a, 608.2h — an ability whose source has left still resolves.
    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceLeftBeforeTheTriggerResolved()
    {
        using var scene = new Scene();
        var game = scene.Game;
        var healer = await game.EnterAsync(game.Alice, "Healer of the Glade");

        ScenarioKit.Leave(game, healer);
        await game.ResolveAsync();

        game.Alice.LifeTotal.Should().Be(23);
    }

    // CR 101.4, 102.3 — a node that names no player, at a seat that is neither first nor active.
    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public async Task ThreeSeats_TheThirdSeatGains_AndNothingOfTheOtherTwoChanges()
    {
        using var scene = new Scene(seats: 3);
        var game = scene.Game;
        game.Players.Should().HaveCount(3);
        game.Carol.Should().NotBeSameAs(game.Players[0], "the controller is not the first seat");
        var before = scene.Snapshot();

        await game.EnterAsync(game.Carol, "Healer of the Glade");
        await game.ResolveAsync();
        var after = scene.Snapshot();

        after[2].Life.Should().Be(before[2].Life + 3);
        ScenarioKit.Unchanged(before, after, 0, 1);
    }

    // CR 614, 119.6 — the gain is what the replacement made it.
    [Fact]
    [ProvesFamily(F, Scenario.Replacement)]
    public async Task Replacement_BoonReflectionDoublesTheGain()
    {
        using var scene = new Scene();
        var game = scene.Game;
        await ScenarioKit.PutReplacement(game, game.Alice, ScenarioKit.LifeGainReplacement);
        var before = game.Alice.LifeTotal;

        await ScenarioKit.Cast(game, game.Alice, "Sacred Nectar", "1W");
        await game.ResolveAsync();

        game.Alice.LifeTotal.Should().Be(before + 8, "4 life, twice");
    }

    // CR 707.10 — a copy of the spell gains for the copy's controller ("you" of the copy), not for the
    // original's: Bob copies Alice's spell.
    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public async Task Copy_ACopiedSpellGains_ForTheCopysController()
    {
        using var scene = new Scene();
        var game = scene.Game;

        await ScenarioKit.CastAndCopy(game, caster: game.Alice, copier: game.Bob, "Sacred Nectar", "1W");

        game.Alice.LifeTotal.Should().Be(24, "the spell gains 4 for its controller");
        game.Bob.LifeTotal.Should().Be(24, "the copy gains 4 for its controller");
    }
}
