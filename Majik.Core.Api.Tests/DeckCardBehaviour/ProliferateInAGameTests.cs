using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// Real-game proofs of proliferate (CR 701.34a: "choose any number of
/// permanents and/or players that have a counter, then give each one
/// additional counter of each kind that permanent or player already has"),
/// with the cards built from the deck path and played through the dispatcher:
/// <list type="bullet">
/// <item>Yawgmoth, Thran Physician line 3: "{B}{B}, Discard a card: Proliferate."</item>
/// <item>Evolution Sage's landfall proliferate.</item>
/// </list>
/// The person's choice is one multi-pick prompt (a <see cref="ChoiceCommand"/>
/// of kind PickN, minimum 0) listing only what has counters.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ProliferateInAGameTests
{
    private const string Yawgmoth = "Yawgmoth, Thran Physician";
    private const string Grist = "Grist, the Hunger Tide";

    private static Guid SacrificeAbilityId(Permanent yawgmoth) =>
        yawgmoth.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.Any(c => c is SacrificeAnotherCreatureCost)).Id;

    private static Guid ProliferateAbilityId(Permanent yawgmoth) =>
        yawgmoth.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.Any(c => c is DiscardACardCost)).Id;

    private static bool IsProliferatePrompt(PromptDto p) =>
        p.ExpectedKinds.Contains(nameof(ChoiceCommand)) && p.Label?.StartsWith("Proliferate", StringComparison.Ordinal) == true;

    private static bool IsDiscardPrompt(PromptDto p) =>
        p.ExpectedKinds.Contains(nameof(ChoiceCommand)) && p.Label?.StartsWith("Choose a card to discard", StringComparison.Ordinal) == true;

    /// <summary>
    /// Yawgmoth's first ability marks Bob's Craw Wurm with a -1/-1 counter;
    /// then {B}{B} and a discard of the player's choice proliferate: the
    /// prompt lists exactly what has counters (the Wurm, Grist, both players),
    /// not Yawgmoth or Centaur Courser, and each chosen one gets one more
    /// counter of each kind it has.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [DeckValidation.Validates(Yawgmoth, 3)]
    public async Task Yawgmoth_BBDiscard_ProliferatesWhatThePlayerChooses(bool chooseAll)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Lightning Bolt", "Llanowar Elves" },
                Battlefield: new[] { Yawgmoth, "Swamp", "Swamp", Grist, "Grizzly Bears", "Centaur Courser" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        var yawgmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Grist);
        var courser = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Centaur Courser");
        var wurm = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        var elves = t.In(t.Alice, ZoneType.Hand, "Llanowar Elves");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        if (grist.Counters.Count(CounterType.Loyalty) == 0) grist.Counters.Add(CounterType.Loyalty, 3);
        var gristLoyalty = grist.Counters.Count(CounterType.Loyalty);
        t.Bob.AddPoisonCounters(1);
        t.Alice.GainEnergy(2);

        // The sacrifice is Grizzly Bears, the -1/-1 counter goes on the Wurm,
        // the discard is Llanowar Elves (not the first card in hand).
        t.PreferNames.AddRange(new[] { "Grizzly Bears", "Llanowar Elves" });
        t.PreferTargets.Add(wurm.InstanceId);
        t.ChoiceTake = chooseAll ? 10 : 0;
        var sacrificed = false;
        var proliferated = false;
        var offered = false;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!sacrificed)
            {
                sacrificed = true;
                return new ActivateAbilityCommand(yawgmoth.InstanceId, SacrificeAbilityId(yawgmoth));
            }
            if (proliferated || wurm.Counters.Count(CounterType.MinusOneMinusOne) == 0) return null;
            var id = ProliferateAbilityId(yawgmoth);
            offered = p.LegalActions?.ActivatableAbilities?.Any(a => a.AbilityId == id) == true;
            proliferated = true;
            return new ActivateAbilityCommand(yawgmoth.InstanceId, id);
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        offered.Should().BeTrue("{B}{B} is available and Alice has cards in hand");

        // The discard is the player's choice of card.
        var discard = t.Prompts.Where(p => p.PlayerId == t.Alice.Id).Where(IsDiscardPrompt).Should().ContainSingle().Subject;
        discard.ChoiceOptions!.Select(o => o.Id).Should().Contain(new[] { elves.InstanceId, bolt.InstanceId });
        elves.Zone.Should().Be(ZoneType.Graveyard, "Llanowar Elves was the card chosen");
        bolt.Zone.Should().Be(ZoneType.Hand);

        // One multi-pick of what has counters; proliferate does not target.
        var prompt = t.Prompts.Where(p => p.PlayerId == t.Alice.Id).Where(IsProliferatePrompt).Should().ContainSingle().Subject;
        prompt.ChoiceView!.Kind.Should().Be("PickN");
        prompt.ChoiceView.Min.Should().Be(0, "any number, none included");
        prompt.ChoiceOptions!.Select(o => o.Id).Should().BeEquivalentTo(
            new[] { wurm.InstanceId, grist.InstanceId, t.Alice.Id, t.Bob.Id },
            "only permanents and players with a counter can be chosen");
        prompt.ChoiceOptions!.Select(o => o.Id).Should().NotContain(new[] { yawgmoth.InstanceId, courser.InstanceId });

        if (chooseAll)
        {
            wurm.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(2, "the Wurm had one -1/-1 counter");
            grist.Counters.Count(CounterType.Loyalty).Should().Be(gristLoyalty + 1);
            t.Bob.PoisonCounters.Should().Be(2);
            t.Alice.EnergyCounters.Should().Be(3);
        }
        else
        {
            wurm.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1, "nothing was chosen");
            grist.Counters.Count(CounterType.Loyalty).Should().Be(gristLoyalty);
            t.Bob.PoisonCounters.Should().Be(1);
            t.Alice.EnergyCounters.Should().Be(2);
        }
        courser.Counters.HasAny.Should().BeFalse("a permanent with no counters gets none");
    }

    /// <summary>
    /// The cost: {B}{B} and a card to discard. Without two Swamps or without a
    /// card in hand the ability is not offered.
    /// </summary>
    [Theory]
    [InlineData(2, true, true)]
    [InlineData(1, true, false)]
    [InlineData(2, false, false)]
    [DeckValidation.Validates(Yawgmoth, 3)]
    public async Task Yawgmoth_Proliferate_IsOfferedOnlyWithBBAndACardInHand(int swamps, bool card, bool expected)
    {
        var battlefield = new[] { Yawgmoth }.Concat(Enumerable.Repeat("Swamp", swamps)).ToArray();
        var t = LiveTable.Create(
            new Seat(Hand: card ? new[] { "Lightning Bolt" } : Array.Empty<string>(), Battlefield: battlefield),
            new Seat());
        var yawgmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        bool? offered = null;
        var handAtCheck = -1;

        GameCommand? Alice(PromptDto p)
        {
            if (offered != null || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var id = ProliferateAbilityId(yawgmoth);
            handAtCheck = t.Alice.Zones.Hand.Count;
            offered = p.LegalActions?.ActivatableAbilities?.Any(a => a.AbilityId == id) == true;
            return null;
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        handAtCheck.Should().Be(card ? 1 : 0);
        offered.Should().Be(expected);
    }

    /// <summary>
    /// Evolution Sage: a land entering under Alice's control proliferates
    /// through the same prompt.
    /// </summary>
    [Fact]
    public async Task EvolutionSage_Landfall_Proliferates()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Forest" }, Battlefield: new[] { "Evolution Sage" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        var wurm = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        wurm.Counters.Add(CounterType.MinusOneMinusOne, 1);
        var forest = t.In(t.Alice, ZoneType.Hand, "Forest");
        t.ChoiceTake = 10;

        await t.RunAsync(t.InMain(() => new PlayLandCommand(forest.InstanceId)));

        t.Problems.Should().BeEmpty();
        t.Prompts.Where(p => p.PlayerId == t.Alice.Id).Where(IsProliferatePrompt).Should().ContainSingle();
        wurm.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(2);
    }

    /// <summary>
    /// CR 732.1 — the card to discard for a "Discard a card" cost is chosen
    /// before anything is paid, so the player may back out there: the prompt
    /// offers <see cref="CancelCastCommand"/>, and cancelling leaves the hand,
    /// the lands and the source as they were. Psychic Frog's ability costs no
    /// mana, so this is the only place to back out of it; Yawgmoth's costs
    /// {B}{B} too, and nothing is tapped.
    /// </summary>
    [Theory]
    [InlineData("Psychic Frog")]
    [InlineData(Yawgmoth)]
    public async Task DiscardCostPrompt_OffersCancel_AndCancellingRevertsEverything(string name)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Lightning Bolt", "Llanowar Elves" },
                Battlefield: new[] { name, "Swamp", "Swamp", "Island" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        var source = (Permanent)t.In(t.Alice, ZoneType.Battlefield, name);
        source.Counters.Add(CounterType.PlusOnePlusOne, 1);
        var abilityId = source.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.Any(c => c is DiscardACardCost)).Id;
        var lands = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name is "Swamp" or "Island").ToList();
        var activated = false;
        PromptDto? discardPrompt = null;
        int? handAfter = null;
        var tappedAfter = -1;
        int? countersAfter = null;
        t.ChoiceAnswer = p =>
        {
            if (!IsDiscardPrompt(p)) return null;
            discardPrompt = p;
            return new CancelCastCommand();
        };

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!activated)
            {
                activated = true;
                return new ActivateAbilityCommand(source.InstanceId, abilityId);
            }
            if (handAfter == null)
            {
                handAfter = t.Alice.Zones.Hand.Count;
                tappedAfter = lands.Count(l => l is Permanent { IsTapped: true });
                countersAfter = source.Counters.Count(CounterType.PlusOnePlusOne);
            }
            return null;
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        discardPrompt.Should().NotBeNull("two cards in hand: the player chooses which to discard");
        discardPrompt!.ExpectedKinds.Should().Contain(nameof(CancelCastCommand),
            "nothing is paid yet, so the activation can be backed out of (CR 732.1)");
        handAfter.Should().Be(2, "cancelling discards nothing");
        tappedAfter.Should().Be(0, "cancelling taps no land");
        countersAfter.Should().Be(1, "the ability never resolved");
        t.Prompts.Where(IsProliferatePrompt).Should().BeEmpty();
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
    }
}
