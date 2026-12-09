using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Players;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;
using static Majik.Core.Api.Tests.IndependentReprove.ReproveKit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5246 — CR 118.9a / 601.2b: a permission that names no price casts the card
/// as from the hand, so the card's own alternative costs (evoke CR 702.74,
/// spectacle CR 702.137) are announced under it too, from the top of the
/// library and from the command zone. Where the card may be cast from is
/// <c>CastFrom</c>'s question alone (CR 601.3).
/// </summary>
public partial class CastOptionsInAGameTests
{
    // Augur 2, Memnite 1, Hill Giant 3: three powers, so coven holds.
    private static readonly (string, ZoneType)[] CovenCreatures =
        [("Augur of Autumn", ZoneType.Battlefield), ("Memnite", ZoneType.Battlefield), ("Hill Giant", ZoneType.Battlefield)];

    /// <summary>Puts the card on top, and orders simultaneous triggers as listed.</summary>
    private static Func<PromptDto, Player, GameCommand?> Decide(Func<PromptDto, Player, GameCommand?> onTop) => (p, me) =>
        p.ExpectedKinds.Contains(nameof(OrderTriggersCommand))
            ? new OrderTriggersCommand(p.TriggerOptions!.Select(o => o.TriggerId).ToList())
            : onTop(p, me);

    [Fact]
    public async Task Evoke_IsOfferedAndPaid_ForACreatureOnTopOfTheLibrary()
    {
        // {2}{U} for evoke; the printed {4}{U} could not be paid with three Islands.
        var t = Alone(3, [.. CovenCreatures, ("Mulldrifter", ZoneType.Exile)]);
        var drifter = t.Find(t.Alice, "Mulldrifter");

        var cast = CastOnce(t, drifter, "evoke");
        var prompts = await Play(t, firstSlot: 0, maxTurns: 1,
            cast,
            Decide(OnTop(t, drifter)));

        var option = OptionsFor(prompts, drifter).Should().ContainSingle(o => o.Id == "evoke").Subject;
        option.Zone.Should().Be("Library");
        option.ManaCost.Should().Be("{2}{U}");
        drifter.Zone.Should().Be(ZoneType.Graveyard, "evoked, it is sacrificed as it enters (CR 702.74a)");
        // Nine cards in hand at the end of the turn, two discarded to seven (CR 514.1).
        t.Alice.Zones.Graveyard.GetCards().Should().HaveCount(1 + 2, "Mulldrifter, and the two cards its enters trigger drew above the hand size");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped, "{2}{U} was paid");
    }

    [Fact]
    public async Task Spectacle_IsOfferedAndPaid_ForACreatureOnTopOfTheLibrary_OnlyOnceAnOpponentLostLife()
    {
        // {2}{B}{R} for spectacle, {R} for the Bolt that makes the opponent lose life.
        var t = Build([.. CovenCreatures, ("Rix Maadi Reveler", ZoneType.Exile), ("Lightning Bolt", ZoneType.Hand)],
            [CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp],
            Nothing, NoLands);
        var reveler = t.Find(t.Alice, "Rix Maadi Reveler");
        var bolt = t.Find(t.Alice, "Lightning Bolt");
        var castBolt = CastOnce(t, bolt, "normal");
        var castReveler = CastOnce(t, reveler, "spectacle");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (p, me) => castBolt(p, me) ?? castReveler(p, me), (p, me) =>
        {
            // The Bolt is paid with one Mountain; the table's default taps every source it is offered.
            if (t.Bob.LifeTotal == 20 && p.ExpectedKinds.Contains(nameof(ChooseManaCommand)) && p.ManaPayment?.PayableSources is { Count: > 0 } sources)
                return new ChooseManaCommand([sources[0].PermanentId]);
            return OnTop(t, reveler)(p, me);
        });

        var option = OptionsFor(prompts, reveler).Should().ContainSingle(o => o.Id == "spectacle").Subject;
        option.Zone.Should().Be("Library");
        t.Bob.LifeTotal.Should().Be(17);
        reveler.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped).Should().Be(5, "the Bolt's {R} and the spectacle cost {2}{B}{R}");
    }

    [Fact]
    public async Task Spectacle_IsNotOfferedFromTheLibrary_WhileNoOpponentHasLostLife()
    {
        var t = Build([.. CovenCreatures, ("Rix Maadi Reveler", ZoneType.Exile)],
            [CardSubtype.Mountain, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp], Nothing, NoLands);
        var reveler = t.Find(t.Alice, "Rix Maadi Reveler");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null, OnTop(t, reveler));

        OptionsFor(prompts, reveler).Should().NotContain(o => o.Id == "spectacle");
        OptionsFor(prompts, reveler).Should().Contain(o => o.Id == "normal");
    }

    [Fact]
    public async Task Evoke_IsRefused_ForACardOnTopOfTheLibraryWithNoPermission()
    {
        var t = Alone(3, ("Mulldrifter", ZoneType.Exile));
        var drifter = t.Find(t.Alice, "Mulldrifter");

        var (refusal, prompt) = await SubmitOnce(t,
            () => new CastSpellCommand(drifter.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: "evoke"),
            MainPhase, onRefused: null);

        refusal.Should().NotBeNull("nothing lets Alice cast from the top of her library (CR 601.3)");
        prompt.LegalActions!.CastOptions.Should().NotContain(o => o.CardInstanceId == drifter.InstanceId);
        drifter.Zone.Should().NotBe(ZoneType.Battlefield).And.NotBe(ZoneType.Stack);
    }

    [Fact]
    public async Task Evoke_IsRefused_ForACardInTheGraveyardWithNoPermission()
    {
        var t = Alone(3, ("Mulldrifter", ZoneType.Graveyard));
        var drifter = t.Find(t.Alice, "Mulldrifter");

        var (refusal, _) = await SubmitOnce(t,
            () => new CastSpellCommand(drifter.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: "evoke"), MainPhase);

        refusal.Should().NotBeNull();
        drifter.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>CR 903.8 / 118.9a — a commander cast from the command zone may
    /// be cast for its spectacle cost; the tax is added to it (CR 903.8).</summary>
    [Fact]
    public async Task Spectacle_IsOfferedAndPaid_ForACommanderInTheCommandZone()
    {
        var t = LiveTable.CreateCommander(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Mountain", "Swamp", "Swamp", "Swamp"]),
            "Rix Maadi Reveler", new Seat(), "Goblin Guide");
        var commander = t.Alice.Zones.Command.GetCards().Single();
        var bolt = t.Hand(t.Alice, "Lightning Bolt");

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(bolt),
            () => new CastSpellCommand(commander.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: "spectacle")));

        NoProblems(t);
        t.Bob.LifeTotal.Should().Be(40 - 3, "a Commander game starts at 40 life");
        commander.Zone.Should().Be(ZoneType.Battlefield);
        t.Prompts.SelectMany(p => p.LegalActions?.CastOptions ?? [])
            .Where(o => o.CardInstanceId == commander.InstanceId)
            .Should().Contain(o => o.Id == "spectacle" && o.Zone == "Command");
    }
}
