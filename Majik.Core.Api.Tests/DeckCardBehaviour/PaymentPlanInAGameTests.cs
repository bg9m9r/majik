using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4599 — CR 601.2g-h, 605.3a, 106.6: the answer to the payment prompt is a
/// plan. It names the mana ability of each source (a land with two is the
/// player's choice, #4384's class) and the unit of mana that pays each symbol
/// (mana with a rider or plain mana is the player's choice, #4455's class).
/// The prompt carries what a plan can name and the engine's own proposal.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class PaymentPlanInAGameTests
{
    private static List<ICard> Named(LiveTable t, ZoneType zone, string name) =>
        t.Alice.Zones.GetZone(zone).GetCards().Where(c => c.Name == name).ToList();

    private static GameCommand? ChooseEldrazi(PromptDto p)
    {
        if (p.Label?.Contains("creature type", StringComparison.OrdinalIgnoreCase) != true) return null;
        var eldrazi = p.ChoiceOptions?.FirstOrDefault(o => o.Label == "Eldrazi");
        return eldrazi is null ? null : new ChoiceCommand(p.ChoiceView!.Kind, [eldrazi.Id]);
    }

    /// <summary>The first mana ability of <paramref name="permanent"/> on the prompt whose units all satisfy <paramref name="unit"/>.</summary>
    private static ManaAbilityOptionDto AbilityOf(ManaPaymentViewDto view, Guid permanent, Func<ManaUnitDto, bool> unit)
    {
        var units = view.Units!.ToDictionary(u => u.Key);
        return view.Abilities!.First(a => a.PermanentId == permanent && a.UnitKeys.All(k => unit(units[k])));
    }

    private static ManaAbilityUseDto Use(ManaAbilityOptionDto ability) => new(ability.PermanentId, ability.Ability);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CavernOfSouls_TheAbilityThePlanNames_IsTheOneUsed(bool theRestrictedAbility)
    {
        // Cavern (naming Eldrazi) has "{T}: Add {C}" and "{T}: Add one mana of
        // any color. Spend this mana only to cast a creature spell of the
        // chosen type, and that spell can't be countered." Matter Reshaper
        // ({2}{C}) is paid with two Wastes and Cavern, nothing floating. With
        // the restricted ability the spell can't be countered; with the {C}
        // ability Ceremonious Rejection counters it. The player says which.
        var t = LiveTable.Create(
            new Seat(Hand: ["Cavern of Souls", "Matter Reshaper"], Battlefield: ["Wastes", "Wastes", "Wastes"]),
            new Seat(Hand: ["Ceremonious Rejection"], Battlefield: ["Island"]));
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        var reshaper = t.In(t.Alice, ZoneType.Hand, "Matter Reshaper");
        var rejection = t.In(t.Bob, ZoneType.Hand, "Ceremonious Rejection");
        var wastes = Named(t, ZoneType.Battlefield, "Wastes");
        t.ChoiceAnswer = ChooseEldrazi;
        ManaPaymentViewDto? asked = null;
        t.ManaAnswer = p =>
        {
            if (p.PlayerId != t.Alice.Id) return null;
            var view = asked = p.ManaPayment!;
            var ofCavern = AbilityOf(view, cavern.InstanceId, u => (u.Rider is not null) == theRestrictedAbility);
            return new ChooseManaCommand([], Plan: new PaymentPlanDto(
            [
                Use(AbilityOf(view, wastes[0].InstanceId, _ => true)),
                Use(AbilityOf(view, wastes[1].InstanceId, _ => true)),
                Use(ofCavern),
            ]));
        };

        await t.RunAsync(
            t.InMain(() => new PlayLandCommand(cavern.InstanceId), () => LiveTable.Cast(reshaper)),
            p => t.AliceTurn && t.StackCount == 1 && rejection.Zone == ZoneType.Hand ? LiveTable.Cast(rejection) : null);

        t.Problems.Should().BeEmpty();
        asked.Should().NotBeNull("Alice was asked how to pay");
        asked!.Abilities!.Count(a => a.PermanentId == cavern.InstanceId).Should().BeGreaterThan(1,
            "the prompt lists each of Cavern's mana abilities");
        asked.Units!.Should().Contain(u => u.SourceId == cavern.InstanceId && u.Rider != null && u.Restriction != null,
            "the prompt says which mana is restricted and what spending it does");
        ((Permanent)cavern).IsTapped.Should().BeTrue();
        wastes.Cast<Permanent>().Count(w => w.IsTapped).Should().Be(2);
        t.In(t.Bob, ZoneType.Graveyard, "Ceremonious Rejection").Should().NotBeNull("Bob cast it");
        if (theRestrictedAbility)
            reshaper.Zone.Should().Be(ZoneType.Battlefield, "CR 106.6: Cavern's restricted mana was spent on it, so it can't be countered");
        else
            reshaper.Zone.Should().Be(ZoneType.Graveyard, "Cavern's {C} has no such effect: the spell is countered");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArenaOfGlory_TheUnitThePlanSpends_IsTheOneSpent(bool theExertMana)
    {
        // Arena of Glory: "{R}, {T}, Exert: Add {R}{R}. If that mana is spent
        // on a creature spell, it gains haste until end of turn." The plan
        // taps a Mountain (which pays the exert ability's {R}), exerts the
        // Arena and taps the other Mountain: two exert {R} and one plain {R}
        // to pay Grim Lavamancer's {R}. The creature has haste exactly when
        // the plan spends an exert unit on it.
        var t = LiveTable.Create(
            new Seat(Hand: ["Grim Lavamancer"], Battlefield: ["Arena of Glory", "Mountain", "Mountain"]),
            new Seat());
        var arena = t.In(t.Alice, ZoneType.Battlefield, "Arena of Glory");
        var mountains = Named(t, ZoneType.Battlefield, "Mountain");
        var creature = t.In(t.Alice, ZoneType.Hand, "Grim Lavamancer");
        bool? haste = null;
        int? floating = null;
        t.ManaAnswer = p =>
        {
            if (p.PlayerId != t.Alice.Id) return null;
            var view = p.ManaPayment!;
            var exert = AbilityOf(view, arena.InstanceId, u => u.Rider is not null);
            var first = AbilityOf(view, mountains[0].InstanceId, _ => true);
            var second = AbilityOf(view, mountains[1].InstanceId, _ => true);
            var spent = theExertMana ? exert.UnitKeys[0] : second.UnitKeys[0];
            return new ChooseManaCommand([], Plan: new PaymentPlanDto(
                [Use(first), Use(exert), Use(second)],
                [new UnitAssignmentDto(spent, "{R}")]));
        };

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(creature),
            () =>
            {
                haste = ((Creature)creature).HasEffectiveKeyword("Haste");
                floating = t.Alice.ManaPool.Total;
                return null;
            }));

        t.Problems.Should().BeEmpty();
        creature.Zone.Should().Be(ZoneType.Battlefield);
        haste.Should().Be(theExertMana, "CR 106.6: the rider happens when its mana is the mana spent");
        floating.Should().Be(2, "three mana were made and one was spent");
    }

    [Fact]
    public async Task ThePrompt_CarriesTheEnginesProposal_AndReturningItPays()
    {
        // CR 601.2g — the proposal names the abilities and the units the
        // engine would pay with; a player may send it back as their answer.
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Forest", "Forest", "Mountain"]),
            new Seat());
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        PaymentPlanDto? proposal = null;
        t.ManaAnswer = p =>
        {
            if (p.PlayerId != t.Alice.Id) return null;
            proposal = p.ManaPayment!.Proposal;
            return proposal is null ? null : new ChooseManaCommand([], Plan: proposal);
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bears)));

        t.Problems.Should().BeEmpty();
        proposal.Should().NotBeNull();
        proposal!.Activations.Should().HaveCount(2);
        proposal.Assignments.Should().HaveCount(2).And.Contain(a => a.Pays == "{G}").And.Contain(a => a.Pays == "{1}");
        bears.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(l => l.IsTapped).Should().Be(2);
        t.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task APlanThatDoesNotPay_IsRefusedWithTheReason_AndNothingIsTapped()
    {
        // CR 601.2g-h — a plan is judged before anything is paid: one that
        // taps only the Mountain for Grizzly Bears' {1}{G} is refused, the
        // prompt stays open and no land is tapped. The table then backs out.
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Forest", "Mountain"]),
            new Seat());
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var mountain = t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        var tappedAtTheSecondAsk = -1;
        t.ManaAnswer = p => p.PlayerId != t.Alice.Id ? null
            : new ChooseManaCommand([], Plan: new PaymentPlanDto([Use(AbilityOf(p.ManaPayment!, mountain.InstanceId, _ => true))]));
        t.ManaAnswerAfterRefusal = p =>
        {
            tappedAtTheSecondAsk = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(l => l.IsTapped);
            return new CancelCastCommand();
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bears)));

        tappedAtTheSecondAsk.Should().Be(0, "the refused plan activated nothing");
        bears.Zone.Should().Be(ZoneType.Hand, "the cast was backed out (CR 732.1)");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().OnlyContain(l => !l.IsTapped);
    }
}
