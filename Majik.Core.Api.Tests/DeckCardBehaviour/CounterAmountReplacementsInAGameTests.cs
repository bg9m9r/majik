using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4428 — counter-amount replacements ("that many plus one", "twice that
/// many", "that many minus one") each change the number that would be put
/// (CR 614.1a), so they compose, and the affected permanent's controller
/// orders them (CR 616.1). Every way of putting -1/-1 counters is offered to
/// them: entering, persist, an ability, a cost and wither damage. Real games,
/// deck-built cards, through the facade.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class CounterAmountReplacementsInAGameTests
{
    private static readonly string[] Plains = ["Plains", "Plains", "Plains"];

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)] // Vizier of Remedies: one fewer, not none
    public async Task PatchedPlaything_CastFromHand_EntersWithOneFewer_UnderVizier(bool vizier, int expected)
    {
        var (t, plaything, put) = PlaythingTable(vizier ? ["Vizier of Remedies"] : []);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(plaything)));

        t.Problems.Should().BeEmpty();
        plaything.Zone.Should().Be(ZoneType.Battlefield);
        put.Should().Equal(expected);
        plaything.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(expected);
        OrderPrompts(t).Should().BeEmpty("at most one replacement applies");
    }

    [Theory]
    [InlineData(0, 2, ZoneType.Battlefield)] // Vizier first: (2 - 1) * 2
    [InlineData(1, 3, ZoneType.Graveyard)]   // Doubling Season first: 2 * 2 - 1; 4/3 dies (CR 704.5f)
    public async Task PatchedPlaything_UnderVizierAndDoublingSeason_ControllerChoosesTheOrder(
        int answer, int expected, ZoneType endsIn)
    {
        var (t, plaything, put) = PlaythingTable(["Vizier of Remedies", "Doubling Season"]);
        t.ModeAnswer = answer;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(plaything)));

        t.Problems.Should().BeEmpty();
        var order = OrderPrompts(t).Should().ContainSingle(
            "two replacements apply and the order changes the result (CR 616.1)").Subject;
        order.PlayerId.Should().Be(t.Alice.Id);
        order.ModeOptions!.Select(o => o.Text).Should().Equal(
            "Vizier of Remedies, then Doubling Season: Patched Plaything enters with 2 -1/-1 counters",
            "Doubling Season, then Vizier of Remedies: Patched Plaything enters with 3 -1/-1 counters");
        put.Should().Equal(expected);
        plaything.Zone.Should().Be(endsIn);
    }

    [Fact]
    public async Task PatchedPlaything_UnderVizierAndWindingConstrictor_GetsTwo_EitherOrder()
    {
        var (t, plaything, put) = PlaythingTable(["Vizier of Remedies", "Winding Constrictor"]);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(plaything)));

        t.Problems.Should().BeEmpty();
        put.Should().Equal([2], "(2 - 1) + 1 and (2 + 1) - 1");
        OrderPrompts(t).Should().BeEmpty("both orders give the same result: nothing to choose");
    }

    [Theory]
    [InlineData(new string[0], 1)]
    [InlineData(new[] { "Vizier of Remedies" }, 0)]
    // Vizier first gives none, and Winding Constrictor then has nothing to add to.
    [InlineData(new[] { "Winding Constrictor", "Vizier of Remedies" }, 0)]
    public async Task KitchenFinks_Persisting_GetsItsCounterReduced(string[] others, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Kitchen Finks", "Viscera Seer", .. others]),
            new Seat());
        var finks = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Kitchen Finks");
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        t.PreferTargets.Add(finks.InstanceId);

        await t.RunAsync(Activate(t, seer));

        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(22, "persist returned it and it gained 2 again (CR 702.79a)");
        finks.Zone.Should().Be(ZoneType.Battlefield);
        finks.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(expected);
    }

    [Theory]
    [InlineData(true, 0)]  // Yawgmoth's controller's own creature, under their Vizier
    [InlineData(false, 1)] // the opponent's creature: "a creature you control"
    public async Task Yawgmoth_PutsItsCounterThroughVizier(bool ownCreature, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Yawgmoth, Thran Physician", "Viscera Seer", "Colossal Dreadmaw", "Vizier of Remedies"]),
            new Seat(Battlefield: ["Craw Wurm"]));
        var yawgmoth = t.In(t.Alice, ZoneType.Battlefield, "Yawgmoth, Thran Physician");
        var fodder = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var target = (Permanent)(ownCreature
            ? t.In(t.Alice, ZoneType.Battlefield, "Colossal Dreadmaw")
            : t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm"));
        t.PreferTargets.Add(target.InstanceId);
        t.PreferTargets.Add(fodder.InstanceId);

        await t.RunAsync(Activate(t, yawgmoth));

        t.Problems.Should().BeEmpty();
        fodder.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(19);
        target.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(expected);
    }

    [Fact]
    public async Task DevotedDruid_UnderVizier_PaysItsUntapCost_WithNoCounter_AgainAndAgain()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Devoted Druid", "Vizier of Remedies"]),
            new Seat());
        var druid = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Devoted Druid");

        await t.RunAsync(Activate(t, druid, times: 3));

        t.Problems.Should().BeEmpty();
        druid.Zone.Should().Be(ZoneType.Battlefield, "a 0/2 with two -1/-1 counters would have died");
        druid.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0);
    }

    [Theory]
    [InlineData(new string[0], 3)]
    [InlineData(new[] { "Vizier of Remedies" }, 2)]
    // Combat damage is a turn-based action. Once Vizier replaces the placement,
    // Doubling Season applies to the modified event (CR 510.2, 614.16).
    [InlineData(new[] { "Doubling Season" }, 3)]
    [InlineData(new[] { "Doubling Season", "Vizier of Remedies" }, 4)]
    public async Task WitherDamage_PutsItsCountersThroughTheReplacements(string[] others, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Boggart Ram-Gang"]),
            new Seat(Battlefield: ["Colossal Dreadmaw", .. others]));
        var gang = t.In(t.Alice, ZoneType.Battlefield, "Boggart Ram-Gang");
        var dreadmaw = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Colossal Dreadmaw");
        t.Attack.Add(gang.InstanceId);
        t.Blocks.Add((dreadmaw.InstanceId, gang.InstanceId));

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.StepsSeen.Should().Contain(StepStateType.PostCombatMain);
        dreadmaw.Zone.Should().Be(ZoneType.Battlefield);
        dreadmaw.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(expected);
        OrderPrompts(t).Should().BeEmpty("at most one replacement applies");
    }

    // Soul-Scar Mage turns Lightning Bolt's 3 damage into three -1/-1
    // counters, put by a replacement effect (so Doubling Season applies,
    // CR 614.16) on a creature already on the battlefield.
    [Theory]
    [InlineData(0, 4)] // Vizier first: (3 - 1) * 2
    [InlineData(1, 5)] // Doubling Season first: 3 * 2 - 1
    public async Task ThreeCounters_UnderVizierAndDoublingSeason_TheCreaturesControllerChoosesTheOrder(
        int answer, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Soul-Scar Mage", "Mountain"]),
            new Seat(Battlefield: ["Colossal Dreadmaw", "Doubling Season", "Vizier of Remedies"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var dreadmaw = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Colossal Dreadmaw");
        t.PreferTargets.Add(dreadmaw.InstanceId);
        t.ModeAnswer = answer;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        var order = OrderPrompts(t).Should().ContainSingle().Subject;
        order.PlayerId.Should().Be(t.Bob.Id, "the affected permanent's controller, not the caster (CR 616.1)");
        order.ModeOptions!.Select(o => o.Text).Should().Equal(
            "Vizier of Remedies, then Doubling Season: 4 -1/-1 counters are put on Colossal Dreadmaw",
            "Doubling Season, then Vizier of Remedies: 5 -1/-1 counters are put on Colossal Dreadmaw");
        order.ExpectedKinds.Should().Equal([nameof(ChooseModeCommand)], "there is nothing to back out of");
        dreadmaw.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(expected);
    }

    // A cost is not an effect: Doubling Season leaves it alone (CR 614.16).
    [Fact]
    public async Task DevotedDruid_CounterCost_IsNotDoubledByDoublingSeason()
    {
        var (t, druid) = await ActivateDruid(["Doubling Season"]);

        druid.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1);
        OrderPrompts(t).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 0)] // Vizier first: nothing left for Winding Constrictor to add to
    [InlineData(1, 1)] // Winding Constrictor first: 1 + 1 - 1
    public async Task DevotedDruid_CounterCost_AsksTheOrderAndCannotBeCancelled(int answer, int expected)
    {
        var (t, druid) = await ActivateDruid(["Vizier of Remedies", "Winding Constrictor"], answer);

        var order = OrderPrompts(t).Should().ContainSingle().Subject;
        order.ExpectedKinds.Should().Equal(nameof(ChooseModeCommand));
        druid.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(expected);
    }

    // "That cost can't be paid" (Solemnity ruling): the ability is not offered.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DevotedDruid_UnderSolemnity_CannotPayItsCounterCost(bool vizierToo)
    {
        var (t, druid) = await ActivateDruid(vizierToo ? ["Solemnity", "Vizier of Remedies"] : ["Solemnity"]);

        t.Prompts.SelectMany(p => p.LegalActions?.ActivatableAbilities ?? [])
            .Should().NotContain(a => a.PermanentInstanceId == druid.InstanceId && a.Kind == "Activated");
        druid.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0);
    }

    // CR 606.4 — "+1" is a cost that puts a loyalty counter. Kaito is a
    // creature during his controller's turn, so Solemnity stops that counter
    // and the cost can't be paid; his "0" still can.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task LoyaltyPlusCost_CannotBePaid_WhileCountersCantBePut(bool solemnity, bool offered)
    {
        const string Kaito = "Kaito, Bane of Nightmares";
        var t = LiveTable.Create(
            new Seat(Battlefield: solemnity ? [Kaito, "Solemnity"] : [Kaito]), new Seat());
        var kaito = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, Kaito);
        var plus = kaito.EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1).Id;
        var zero = kaito.EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 0).Id;
        var listed = new HashSet<Guid>();

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && t.IsMain)
                foreach (var a in p.LegalActions?.ActivatableAbilities ?? []) listed.Add(a.AbilityId);
            return null;
        });

        t.Problems.Should().BeEmpty();
        listed.Should().Contain(zero);
        listed.Contains(plus).Should().Be(offered);
    }

    // Grist's "+1": the counter for each Insect card milled is an effect, so
    // Doubling Season doubles it; the cost's own counter it leaves alone.
    [Fact]
    public async Task Grist_EffectLoyaltyCounters_AreDoubled_ButNotItsCost()
    {
        const string Grist = "Grist, the Hunger Tide";
        var insects = Enumerable.Repeat("Nantuko Husk", 8).ToArray();
        var t = LiveTable.Create(
            new Seat(Battlefield: [Grist, "Doubling Season"], Library: insects, Wastes: 0), new Seat());
        var grist = (Planeswalker)t.In(t.Alice, ZoneType.Battlefield, Grist);
        var plus = grist.EffectiveAbilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1).Id;

        await t.RunAsync(t.InMain(() => new ActivateLoyaltyAbilityCommand(grist.InstanceId, plus)));

        t.Problems.Should().BeEmpty();
        grist.Loyalty.Should().Be(3 + 1 + 8 * 2);
    }

    private static async Task<(LiveTable Table, Permanent Druid)> ActivateDruid(string[] others, int answer = 0)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Devoted Druid", .. others]), new Seat());
        var druid = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Devoted Druid");
        t.ModeAnswer = answer;

        await t.RunAsync(Activate(t, druid));

        t.Problems.Should().BeEmpty();
        return (t, druid);
    }

    [Theory]
    [InlineData(new string[0], 1)]
    [InlineData(new[] { "Winding Constrictor" }, 2)]
    public async Task WindingConstrictor_AlsoAddsOneToTheCountersItsControllerGets(string[] others, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Glistener Elf"]),
            new Seat(Battlefield: others));
        t.Attack.Add(t.In(t.Alice, ZoneType.Battlefield, "Glistener Elf").InstanceId);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        t.Bob.PoisonCounters.Should().Be(expected, "\"If you would get one or more counters\"");
    }

    private static (LiveTable Table, Permanent Plaything, List<int> Put) PlaythingTable(string[] others)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Patched Plaything"], Battlefield: [.. Plains, .. others]),
            new Seat());
        var plaything = (Permanent)t.In(t.Alice, ZoneType.Hand, "Patched Plaything");
        var put = new List<int>();
        t.Facade.EventBus.Subscribe<CounterAddedEvent>(e =>
        {
            if (ReferenceEquals(e.Target, plaything)) put.Add(e.Amount);
        });
        return (t, plaything, put);
    }

    /// <summary>Alice activates <paramref name="source"/>'s non-mana ability
    /// <paramref name="times"/> times in her main phase.</summary>
    private static Func<PromptDto, GameCommand?> Activate(LiveTable t, ICard source, int times = 1)
    {
        var sent = 0;
        return p =>
        {
            if (sent >= times || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var ability = p.LegalActions?.ActivatableAbilities?
                .FirstOrDefault(a => a.PermanentInstanceId == source.InstanceId && a.Kind == "Activated");
            if (ability is null) return null;
            sent++;
            return new ActivateAbilityCommand(source.InstanceId, ability.AbilityId);
        };
    }

    private static List<PromptDto> OrderPrompts(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Where(p => p.ModeOptions is { Count: > 0 } m && m.Any(o => o.Text.Contains(", then ")))
                .ToList();
    }
}
