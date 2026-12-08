using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #4602 — what changed in play when the last hand-written target pools became
/// specs: "you" is whoever is choosing (CR 109.5), "defending player" is the
/// one this attack named (CR 508.5), and a creature is a creature by its
/// current types (CR 205.1b).
/// </summary>
public class TargetSpecFinalSliceTests
{
    [Fact]
    public async Task AStolenMotherOfRunes_OffersItsNewControllersCreatures()
    {
        using var game = new TestGame();
        var mother = (Creature)game.Place(game.Alice, "Mother of Runes");
        var alices = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var bobs = (Creature)game.Place(game.Bob, "Serra Angel");
        mother.SetController(game.Bob);
        mother.ClearSummoningSickness();
        var ability = mother.Abilities.OfType<ActivatedAbility>().Single();

        (await game.ActivateAsync(game.Bob, ability, bobs)).Should().BeTrue();

        game.Script(game.Bob).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().BeEquivalentTo(new object[] { mother, bobs })
            .And.NotContain(alices);
    }

    [Fact]
    public async Task FearOfFalling_OffersOnlyTheCreaturesOfThePlayerItAttacked()
    {
        using var game = new TestGame(carol: new TestSeat());
        var fear = (Permanent)game.Place(game.Alice, "Fear of Falling");
        var bobs = (Creature)game.Place(game.Bob, "Serra Angel");
        var carols = (Creature)game.Place(game.Carol, "Serra Angel");
        var others = (Creature)game.Place(game.Carol, "Grizzly Bears");
        game.Place(game.Alice, "Island", ZoneType.Library);
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(fear, game.Carol)]));
        game.Script(game.Alice).QueueTargets([carols]);

        await game.RunTurnAsync(game.Alice);

        game.Script(game.Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().BeEquivalentTo(new object[] { carols, others })
            .And.NotContain(bobs);
    }

    [Fact]
    public async Task IntoTheFloodMaw_ReturnsALandCreature()
    {
        using var game = new TestGame();
        var maw = game.Place(game.Alice, "Into the Flood Maw", ZoneType.Hand);
        var arbor = game.Place(game.Bob, "Dryad Arbor");
        game.AddMana(game.Alice, "U");

        (await game.CastAsync(game.Alice, maw, arbor)).Should().BeTrue();
        await game.ResolveAsync();

        arbor.Zone.Should().Be(ZoneType.Hand);
    }
}
