using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4096 — CR 602.2b: the player chooses the card an activated ability's
/// discard cost discards, among the eligible cards only, before paying. Real
/// games through the dispatcher with deck-built cards; a decoy eligible card
/// is first in hand and the player picks the second.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DiscardCostChoiceInAGameTests
{
    private static bool IsDiscardPrompt(PromptDto p) =>
        p.ExpectedKinds.Contains(nameof(ChoiceCommand)) && p.Label?.StartsWith("Choose a card to discard", StringComparison.Ordinal) == true;

    private static Guid AbilityWith<TCost>(Permanent source) =>
        source.Abilities.OfType<ActivatedAbility>().Single(a => a.Costs.Any(c => c is TCost)).Id;

    /// <summary>Fauna Shaman: "{G}, {T}, Discard a creature card: Search your
    /// library for a creature card ...". The prompt lists only the creature
    /// cards; the player discards Craw Wurm, not Grizzly Bears (first).</summary>
    [Fact]
    public async Task SaveAndReplayRetainsTheSacrificeOnTheSpellOnTheStack()
    {
        static LiveTable Position() => LiveTable.Create(
            new Seat(Hand: ["Neoform"], Battlefield: ["Forest", "Island", "Grizzly Bears", "Llanowar Elves"],
                Library: ["Hill Giant"]), new Seat());
        var table = Position();
        using var facade = table.Facade;
        var neoform = table.In(table.Alice, ZoneType.Hand, "Neoform");
        table.PreferNames.Add("Grizzly Bears");
        GameSnapshot? saved = null;
        table.Observe = prompt =>
        {
            if (saved is null && prompt.LegalActions is not null && facade.LiveStack.Top is Majik.Core.Spells.Spell)
                saved = facade.SaveSnapshot();
        };
        await table.RunAsync(_ => table.AliceTurn && table.IsMain && neoform.Zone == ZoneType.Hand
            ? LiveTable.Cast(neoform) : null);
        table.Problems.Should().BeEmpty();
        saved.Should().NotBeNull();
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<GameSnapshot>(System.Text.Json.JsonSerializer.Serialize(saved))!;
        using var restored = await GameFacade.FromSnapshot(snapshot, () => Position().Facade);
        var spell = Assert.IsType<Majik.Core.Spells.Spell>(restored.LiveStack.Top);
        spell.PaidObjects.Should().ContainSingle().Which.Objects.Should().ContainSingle().Which.View.Name.Should().Be("Grizzly Bears");
        restored.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
    }

    [Fact]
    public async Task FaunaShaman_DiscardsTheCreatureCardThePlayerChose()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Grizzly Bears", "Lightning Bolt", "Craw Wurm" },
                Battlefield: new[] { "Fauna Shaman", "Forest" },
                Library: new[] { "Llanowar Elves" }),
            new Seat());
        var shaman = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Fauna Shaman");
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var wurm = t.In(t.Alice, ZoneType.Hand, "Craw Wurm");
        t.PreferNames.Add("Craw Wurm");
        t.Observe = prompt =>
        {
            if (!IsDiscardPrompt(prompt)) return;
            prompt.PlayerId.Should().Be(t.Alice.Id);
            var fromBob = t.Facade.GetStateFor(t.Bob.Id)!.Players.Single(p => p.Id == t.Alice.Id);
            fromBob.Hand.Cards.Should().OnlyContain(card => card.Name == "(hidden)");
            fromBob.Graveyard.Cards.Should().NotContain(card => card.Name == "Craw Wurm");
        };
        var activated = false;

        await t.RunAsync(p =>
        {
            if (activated || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            activated = true;
            return new ActivateAbilityCommand(shaman.InstanceId, AbilityWith<DiscardFilteredCost>(shaman));
        });

        t.Problems.Should().BeEmpty();
        var prompt = t.Prompts.Where(p => p.PlayerId == t.Alice.Id).Where(IsDiscardPrompt).Should().ContainSingle().Subject;
        prompt.ChoiceOptions!.Select(o => o.Id).Should().BeEquivalentTo(new[] { bears.InstanceId, wurm.InstanceId },
            "only creature cards can pay \"discard a creature card\"");
        prompt.ExpectedKinds.Should().Contain(nameof(CancelCastCommand), "nothing is paid yet (CR 732.1)");
        wurm.Zone.Should().Be(ZoneType.Graveyard, "the player chose Craw Wurm");
        t.Facade.GetStateFor(t.Bob.Id)!.Players.Single(p => p.Id == t.Alice.Id)
            .Graveyard.Cards.Should().Contain(card => card.Name == "Craw Wurm");
        bears.Zone.Should().Be(ZoneType.Hand, "the first creature card is not taken");
        bolt.Zone.Should().Be(ZoneType.Hand);
    }

    /// <summary>Seismic Assault: "Discard a land card: This enchantment deals 2
    /// damage to any target." The prompt lists only the land cards; the
    /// player discards Mountain, not Forest (first).</summary>
    [Fact]
    public async Task SeismicAssault_DiscardsTheLandCardThePlayerChose()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Forest", "Lightning Bolt", "Mountain" },
                Battlefield: new[] { "Seismic Assault" }),
            new Seat());
        var assault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Seismic Assault");
        var forest = t.In(t.Alice, ZoneType.Hand, "Forest");
        var mountain = t.In(t.Alice, ZoneType.Hand, "Mountain");
        var bobLife = t.Bob.LifeTotal;
        t.PreferNames.Add("Mountain");
        var activated = false;

        await t.RunAsync(p =>
        {
            if (activated || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            activated = true;
            return new ActivateAbilityCommand(assault.InstanceId, AbilityWith<DiscardFilteredCost>(assault));
        });

        t.Problems.Should().BeEmpty();
        var prompt = t.Prompts.Where(p => p.PlayerId == t.Alice.Id).Where(IsDiscardPrompt).Should().ContainSingle().Subject;
        prompt.ChoiceOptions!.Select(o => o.Id).Should().BeEquivalentTo(new[] { forest.InstanceId, mountain.InstanceId },
            "only land cards can pay \"discard a land card\"");
        prompt.ExpectedKinds.Should().Contain(nameof(CancelCastCommand));
        mountain.Zone.Should().Be(ZoneType.Graveyard, "the player chose Mountain");
        forest.Zone.Should().Be(ZoneType.Hand, "the first land card is not taken");
        t.Bob.LifeTotal.Should().Be(bobLife - 2, "the ability resolved at Bob");
    }
}
