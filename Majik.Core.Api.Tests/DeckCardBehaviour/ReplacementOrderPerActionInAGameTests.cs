using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4618 — CR 616.1: when two replacement effects apply to the same event, the
/// affected player (or the affected object's controller) chooses the order.
/// One implementation, for every action; a "can't" comes first (CR 614.17).
/// One real game per kind of action with two applicable replacements. Counters
/// are covered by <see cref="CounterAmountReplacementsInAGameTests"/>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ReplacementOrderPerActionInAGameTests
{
    // ---- damage ------------------------------------------------------------

    // Furnace of Rath doubles it; Bob's Gisela prevents half of what he takes.
    [Theory]
    [InlineData(0, 18)] // Gisela first: 3 -> 1 -> 2
    [InlineData(1, 17)] // Furnace first: 3 -> 6 -> 3
    public async Task Damage_ThePlayerBeingDealtItOrdersTheReplacements(int answer, int life)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Furnace of Rath"]),
            new Seat(Battlefield: ["Gisela, Blade of Goldnight"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        t.ModeAnswer = answer;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        var order = OrderPrompts(t).Should().ContainSingle().Subject;
        order.PlayerId.Should().Be(t.Bob.Id, "the affected player, not the caster (CR 616.1)");
        order.ModeOptions!.Select(o => o.Text).Should().Equal(
            "Gisela, Blade of Goldnight, then Furnace of Rath: 2 damage is dealt to Bob",
            "Furnace of Rath, then Gisela, Blade of Goldnight: 3 damage is dealt to Bob");
        t.Bob.LifeTotal.Should().Be(life);
    }

    // ---- life gain ---------------------------------------------------------

    // Kitchen Finks gains 2 when it returns. Two Boon Reflections: the order
    // makes no difference. Sunspine Lynx: nothing is gained, so there is no
    // gain to double (CR 119.7, 614.17).
    [Theory]
    [InlineData(new[] { "Boon Reflection", "Boon Reflection" }, 28)]
    [InlineData(new[] { "Boon Reflection", "Sunspine Lynx" }, 20)]
    public async Task LifeGain_WithTwoReplacements_NothingToChoose(string[] others, int life)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Kitchen Finks", "Viscera Seer", .. others]),
            new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Kitchen Finks").InstanceId);

        await t.RunAsync(Activate(t, seer));

        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(life);
        OrderPrompts(t).Should().BeEmpty();
    }

    // ---- tokens ------------------------------------------------------------

    [Fact]
    public async Task TokenCreation_WithTwoDoublers_MakesFourTimesAsMany_NothingToChoose()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Raise the Alarm"], Battlefield: ["Plains", "Plains", "Doubling Season", "Parallel Lives"]),
            new Seat());
        var alarm = t.In(t.Alice, ZoneType.Hand, "Raise the Alarm");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(alarm)));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Count(c => c is Permanent { IsToken: true }).Should().Be(8);
        OrderPrompts(t).Should().BeEmpty();
    }

    // ---- draws -------------------------------------------------------------

    // Two dredge cards both apply to a draw. Each asks its owner, so the owner
    // chooses which one replaces it (CR 616.1): decline one, take the other.
    [Fact]
    public async Task Draw_WithTwoReplacements_ThePlayerDrawingChoosesWhichApplies()
    {
        var t = LiveTable.Create(
            new Seat(),
            new Seat(Graveyard: ["Stinkweed Imp", "Stinkweed Imp"]));
        var imps = t.Bob.Zones.Graveyard.GetCards().Where(c => c.Name == "Stinkweed Imp").ToList();
        var asked = 0;
        t.Observe = p => { if (p.YesNoView is not null) t.YesNoAnswer = ++asked == 2; };

        await t.RunAsync(_ => null, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        asked.Should().Be(2);
        imps.Count(c => c.Zone == ZoneType.Hand).Should().Be(1);
        imps.Count(c => c.Zone == ZoneType.Graveyard).Should().Be(1);
    }

    // ---- zone changes ------------------------------------------------------

    // Both exile the card instead; only Dauthi Voidwalker's leaves it a void
    // counter, so the card's owner chooses.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task ZoneChange_TheCardsOwnerChoosesBetweenTwoExileReplacements(int answer, bool voidCounter)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Dauthi Voidwalker"]),
            new Seat(Battlefield: ["Grizzly Bears", "Rest in Peace"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        t.ModeAnswer = answer;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        // Bolt itself goes to Alice's graveyard under Rest in Peace only.
        var order = t.Prompts.Where(p => p.ModeOptions?.Any(o => o.Text.Contains("Grizzly Bears")) == true)
            .Should().ContainSingle().Subject;
        order.PlayerId.Should().Be(t.Bob.Id);
        order.ModeOptions!.Select(o => o.Text).Should().Equal(
            "Rest in Peace: Grizzly Bears goes to exile",
            "Dauthi Voidwalker: Grizzly Bears goes to exile (with a void counter)");
        bears.Zone.Should().Be(ZoneType.Exile);
        t.Facade.Replacements.Registered<ZoneMoveIntent>().OfType<VoidwalkerExileReplacement>()
            .Single().State.HasVoidCounter(bears).Should().Be(voidCounter);
    }

    // Grafdigger's Cage says the card can't enter, so Containment Priest has no
    // entry to replace, whichever was registered first (CR 614.17).
    [Fact]
    public async Task ZoneChange_ACantEnterComesBeforeAnExileInstead()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Persist"], Battlefield: ["Swamp", "Swamp"], Graveyard: ["Grizzly Bears"]),
            new Seat(Battlefield: ["Containment Priest", "Grafdigger's Cage"]));
        var persist = t.In(t.Alice, ZoneType.Hand, "Persist");
        var bears = t.In(t.Alice, ZoneType.Graveyard, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(persist)));

        t.Problems.Should().BeEmpty();
        persist.Zone.Should().Be(ZoneType.Graveyard, "it resolved");
        bears.Zone.Should().Be(ZoneType.Graveyard);
        OrderPrompts(t).Should().BeEmpty();
    }

    private static Func<PromptDto, Majik.Core.Api.Commands.GameCommand?> Activate(LiveTable t, ICard source)
    {
        var sent = false;
        return p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            var ability = p.LegalActions?.ActivatableAbilities?
                .FirstOrDefault(a => a.PermanentInstanceId == source.InstanceId && a.Kind == "Activated");
            if (ability is null) return null;
            sent = true;
            return new Majik.Core.Api.Commands.ActivateAbilityCommand(source.InstanceId, ability.AbilityId);
        };
    }

    private static List<PromptDto> OrderPrompts(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Where(p => p.ModeOptions is { Count: > 0 } m && m.All(o => o.Text.Contains(": ")))
                .ToList();
    }
}
