using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3909 — the scripted harness's activation steps. An activation answers its
/// prompts from the step (its targets, X and mode), as a cast does, and can
/// name the ability, a loyalty ability included (CR 602.2b, 606.3). Each
/// guard aims at each of two candidates in turn, so a script that took the
/// first candidate fails one of them. A named target the prompt does not
/// offer is reported, not replaced by the first candidate.
/// </summary>
[Trait("Category", "Guard")]
public partial class FactorySpellsInAGameTests
{
    [Theory]
    [InlineData("Llanowar Elves", "Birds of Paradise")]
    [InlineData("Birds of Paradise", "Llanowar Elves")]
    public async Task ActivationStep_HitsTheTargetItNames(string aimed, string spared)
    {
        var alice = new Seat { Battlefield = ["Goblin Bombardment", "Memnite"] };
        var bob = new Seat { Battlefield = ["Llanowar Elves", "Birds of Paradise"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Goblin Bombardment", () => true) { Activate = true, From = ZoneType.Battlefield, Targets = [aimed] });

        t.Find(t.Bob, aimed, ZoneType.Graveyard).Should().NotBeNull($"Goblin Bombardment dealt 1 damage to the {aimed} it targeted");
        t.Find(t.Bob, spared, ZoneType.Battlefield).Should().NotBeNull($"{spared} was not targeted");
    }

    /// <summary>Liliana of the Veil's −2, "Target player sacrifices a
    /// creature", aimed at each player. Aimed at herself it catches a script
    /// that falls back to the opponent.</summary>
    [Theory]
    [InlineData("Alice")]
    [InlineData("Bob")]
    public async Task LoyaltyActivationStep_HitsThePlayerItNames(string aimed)
    {
        var alice = new Seat { Hand = ["Liliana of the Veil"], Battlefield = ["Memnite"], Lands = Lands(CardSubtype.Swamp, 3) };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Liliana of the Veil", () => true),
            new Step(true, "Liliana of the Veil", () => true)
            { Activate = true, Loyalty = true, Ability = 1, From = ZoneType.Battlefield, Targets = [aimed] });

        var liliana = t.Find(t.Alice, "Liliana of the Veil", ZoneType.Battlefield);
        liliana.Should().NotBeNull();
        ((Planeswalker)liliana!).Loyalty.Should().Be(1, "CR 606.4 — −2 is paid from the 3 she enters with");
        var (gone, kept) = aimed == "Alice" ? ((t.Alice, "Memnite"), (t.Bob, "Llanowar Elves")) : ((t.Bob, "Llanowar Elves"), (t.Alice, "Memnite"));
        t.Find(gone.Item1, gone.Item2, ZoneType.Graveyard).Should().NotBeNull($"{aimed}, the target, sacrificed {gone.Item2}");
        t.Find(kept.Item1, kept.Item2, ZoneType.Battlefield).Should().NotBeNull("the other player was not targeted");
    }

    [Fact]
    public async Task ActivationStep_ATargetThePromptDoesNotOffer_IsReported()
    {
        var alice = new Seat { Battlefield = ["Goblin Bombardment", "Memnite"] };
        var bob = new Seat { Battlefield = ["Llanowar Elves", "Birds of Paradise"] };
        var t = Build(alice, bob);

        var act = () => Play(t, alice, bob, 1, 0,
            new Step(true, "Goblin Bombardment", () => true) { Activate = true, From = ZoneType.Battlefield, Targets = ["Grizzly Bears"] });

        (await act.Should().ThrowAsync<Exception>()).Which.Message.Should().Contain("target Grizzly Bears is not offered");
    }

    /// <summary>A placed permanent entered before anything cast in the game
    /// (CR 613.7d). The legend rule asks the player which Thalia to keep
    /// (CR 704.5j, #3920); the default answer, the first offered, is the
    /// older one (the newer has summoning sickness and a later timestamp),
    /// so the placed Thalia stays and the cast one goes.</summary>
    [Fact]
    public async Task APlacedLegend_IsOlderThanACastCopy()
    {
        var alice = new Seat { Hand = ["Thalia, Guardian of Thraben"], Battlefield = ["Thalia, Guardian of Thraben"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var asked = WatchLegendRule(t);
        var placed = t.Find(t.Alice, "Thalia, Guardian of Thraben", ZoneType.Battlefield)!;
        var cast = t.Find(t.Alice, "Thalia, Guardian of Thraben", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0, new Step(true, "Thalia, Guardian of Thraben", () => true));

        asked.Should().ContainSingle("the player is asked which Thalia to keep")
            .Which.Candidates![0].InstanceId.Should().Be(placed.InstanceId, "the older Thalia is offered first");
        placed.Zone.Should().Be(ZoneType.Battlefield, "the default answer keeps the placed Thalia");
        cast.Zone.Should().Be(ZoneType.Graveyard);
    }
}
