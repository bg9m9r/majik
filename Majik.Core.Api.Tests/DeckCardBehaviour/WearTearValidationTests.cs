using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3827: Wear // Tear's printed lines in real games with the deck-built card:
/// "{1}{R} // {W} Instant // Instant", "Wear: Destroy target artifact.",
/// "Tear: Destroy target enchantment.", "Fuse" (CR 702.102: both halves from
/// the hand for the total cost). Each line has a negative case.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class WearTearValidationTests
{
    /// <summary>Plays Alice's turns. When <paramref name="label"/> is offered for
    /// Wear // Tear in her main phase with an empty stack, casts it once.
    /// Returns every "Kind|Label|Cost" offered for the card.</summary>
    private static async Task<(HashSet<string> Seen, bool Cast)> Play(LiveTable t, ICard card, string? label)
    {
        var seen = new HashSet<string>();
        var cast = false;
        await t.RunAsync(p =>
        {
            if (p.PlayerId != t.Alice.Id || p.LegalActions?.CastOptions is not { } options) return null;
            foreach (var o in options.Where(o => o.CardInstanceId == card.InstanceId)) seen.Add($"{o.Kind}|{o.Label}|{o.ManaCost}");
            if (cast || label is null || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var option = options.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Label == label);
            if (option is null) return null;
            cast = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
        });
        t.Problems.Should().BeEmpty();
        return (seen, cast);
    }

    private static LiveTable Table(string[] lands, string[] bobs) =>
        LiveTable.Create(new Seat(Hand: ["Wear"], Battlefield: lands), new Seat(Battlefield: bobs));

    [Fact]
    [Validates("Wear // Tear", 0)]
    public async Task Characteristics_EachHalfIsOfferedAtItsOwnCost_NeverAsOneSpell()
    {
        var t = Table(["Mountain", "Mountain", "Plains"], ["Mind Stone", "Blood Moon"]);
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");

        var (seen, _) = await Play(t, card, null);

        seen.Should().Contain("SplitHalf|Cast Wear|{1}{R}");
        seen.Should().Contain("SplitHalf|Cast Tear|{W}");
        seen.Should().NotContain(s => s.StartsWith("Normal|"), "a split card is cast as one of its halves (CR 709.3)");
        card.Should().BeAssignableTo<Instant>();
    }

    [Fact]
    [Validates("Wear // Tear", 0)]
    public async Task Characteristics_TwoPlains_OfferTearOnly()
    {
        var t = Table(["Plains", "Plains"], ["Mind Stone", "Blood Moon"]);
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");

        var (seen, _) = await Play(t, card, null);

        seen.Should().Contain("SplitHalf|Cast Tear|{W}");
        seen.Should().NotContain(s => s.Contains("Cast Wear"), "Wear costs {1}{R} and fusing needs {R} as well");
    }

    [Fact]
    [Validates("Wear // Tear", 1)]
    public async Task Wear_DestroysTheTargetArtifact_AndNotTheEnchantment()
    {
        var t = Table(["Mountain", "Mountain"], ["Mind Stone", "Blood Moon"]);
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");
        var stone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        var moon = t.In(t.Bob, ZoneType.Battlefield, "Blood Moon");
        t.PreferTargets.AddRange([moon.InstanceId, stone.InstanceId]);

        var (_, cast) = await Play(t, card, "Cast Wear");

        cast.Should().BeTrue();
        stone.Zone.Should().Be(ZoneType.Graveyard, "Wear destroys target artifact");
        moon.Zone.Should().Be(ZoneType.Battlefield, "an enchantment is not a legal target for Wear, even when preferred");
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Wear // Tear", 2)]
    public async Task Tear_DestroysTheTargetEnchantment_AndNotTheArtifact()
    {
        var t = Table(["Plains"], ["Mind Stone", "Blood Moon"]);
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");
        var stone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        var moon = t.In(t.Bob, ZoneType.Battlefield, "Blood Moon");
        t.PreferTargets.AddRange([stone.InstanceId, moon.InstanceId]);

        var (_, cast) = await Play(t, card, "Cast Tear");

        cast.Should().BeTrue();
        moon.Zone.Should().Be(ZoneType.Graveyard, "Tear destroys target enchantment");
        stone.Zone.Should().Be(ZoneType.Battlefield, "an artifact is not a legal target for Tear, even when preferred");
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Wear // Tear", 1)]
    [Validates("Wear // Tear", 2)]
    public async Task EachHalf_NeedsALegalTarget_ToBeOffered()
    {
        var t = Table(["Mountain", "Mountain", "Plains"], ["Mind Stone"]);
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");

        var (seen, _) = await Play(t, card, null);

        seen.Should().Contain("SplitHalf|Cast Wear|{1}{R}", "Mind Stone is an artifact");
        seen.Should().NotContain(s => s.Contains("Cast Tear"), "there is no enchantment to target (CR 601.2c)");
        seen.Should().NotContain(s => s.StartsWith("Fuse|"), "a fused spell needs a target for each half");
    }

    [Fact]
    [Validates("Wear // Tear", 3)]
    public async Task Fuse_CastsBothHalvesForTheTotalCost()
    {
        var t = Table(["Mountain", "Mountain", "Plains"], ["Mind Stone", "Blood Moon"]);
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");
        var stone = t.In(t.Bob, ZoneType.Battlefield, "Mind Stone");
        var moon = t.In(t.Bob, ZoneType.Battlefield, "Blood Moon");
        t.PreferTargets.AddRange([stone.InstanceId, moon.InstanceId]);

        var (seen, cast) = await Play(t, card, "Cast Wear and Tear (fused)");

        cast.Should().BeTrue();
        seen.Should().Contain("Fuse|Cast Wear and Tear (fused)|{1}{W}{R}");
        stone.Zone.Should().Be(ZoneType.Graveyard);
        moon.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped, "the fused cost is {1}{R} plus {W}");
    }

    [Fact]
    [Validates("Wear // Tear", 3)]
    public async Task Fuse_IsNotOffered_WithoutTheTotalCost()
    {
        var t = Table(["Mountain", "Plains"], ["Mind Stone", "Blood Moon"]);
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");

        var (seen, _) = await Play(t, card, null);

        seen.Should().Contain("SplitHalf|Cast Wear|{1}{R}");
        seen.Should().NotContain(s => s.StartsWith("Fuse|"), "two lands cannot pay {1}{W}{R}");
    }

    [Fact]
    [Validates("Wear // Tear", 0)]
    public async Task Characteristics_AnInstant_IsCastOnTheOpponentsTurn()
    {
        var t = Table(["Plains"], ["Blood Moon"]);
        var card = t.In(t.Alice, ZoneType.Hand, "Wear");
        var moon = t.In(t.Bob, ZoneType.Battlefield, "Blood Moon");
        t.PreferTargets.Add(moon.InstanceId);
        var castOnBobsTurn = false;

        await t.RunAsync(p =>
        {
            if (castOnBobsTurn || t.AliceTurn || p.PlayerId != t.Alice.Id || t.StackCount > 0) return null;
            var o = p.LegalActions?.CastOptions?.FirstOrDefault(x => x.CardInstanceId == card.InstanceId && x.Label == "Cast Tear");
            if (o is null) return null;
            castOnBobsTurn = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, o.Id);
        }, null, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        castOnBobsTurn.Should().BeTrue("an instant can be cast whenever its controller has priority (CR 304.1)");
        moon.Zone.Should().Be(ZoneType.Graveyard);
    }
}
