using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4367 — Cavern of Souls in the Eldrazi Tron deck, which names Eldrazi. Lines 1 and 3 use the
/// "as this enters, choose a creature type" prompt (#4160).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronCavernInAGameTests
{
    private static GameCommand? ChooseEldrazi(PromptDto p)
    {
        if (p.Label?.Contains("creature type", StringComparison.OrdinalIgnoreCase) != true) return null;
        var eldrazi = p.ChoiceOptions?.FirstOrDefault(o => o.Label == "Eldrazi");
        return eldrazi is null ? null : new ChoiceCommand(p.ChoiceView!.Kind, [eldrazi.Id]);
    }

    private static string? ChosenType(LiveTable t) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .SingleOrDefault(c => c.Name == "Cavern of Souls")?.ChosenCreatureType;

    [Fact]
    [Validates("Cavern of Souls", 1)]
    public async Task Cavern_AsItEnters_ThePersonChoosesACreatureType_AndItIsPublic()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Cavern of Souls"]), new Seat());
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        t.ChoiceAnswer = ChooseEldrazi;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(cavern.InstanceId)));
        t.Problems.Should().BeEmpty();
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.Label != null && p.Label.Contains("creature type", StringComparison.OrdinalIgnoreCase),
            "CR 614.12: the controller chooses as it enters");
        cavern.Zone.Should().Be(ZoneType.Battlefield);
        ChosenType(t).Should().Be("Eldrazi", "the chosen type is on the permanent's snapshot");
    }

    [Fact]
    [Validates("Cavern of Souls", 2)]
    public async Task Cavern_TapsForOneColorless_ThatPaysAnySpell()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Mind Stone"], Battlefield: ["Cavern of Souls", "Wastes"]), new Seat());
        var stone = t.In(t.Alice, ZoneType.Hand, "Mind Stone");
        var cavern = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Cavern of Souls");
        t.ManaAnswer = _ => new ChooseManaCommand([cavern.InstanceId, t.In(t.Alice, ZoneType.Battlefield, "Wastes").InstanceId]);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(stone)));
        t.Problems.Should().BeEmpty();
        stone.Zone.Should().Be(ZoneType.Battlefield, "Cavern's {C} pays a noncreature spell's generic cost");
        cavern.IsTapped.Should().BeTrue();
    }

    private static async Task<(LiveTable T, ICard Reshaper)> CastReshaperIntoARejection(bool payWithCavern)
    {
        // Bob holds Ceremonious Rejection ({U}, counter target colorless spell) with an Island open.
        var t = LiveTable.Create(
            new Seat(Hand: ["Cavern of Souls", "Matter Reshaper"], Battlefield: ["Wastes", "Wastes", "Wastes"]),
            new Seat(Hand: ["Ceremonious Rejection"], Battlefield: ["Island"]));
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        var reshaper = t.In(t.Alice, ZoneType.Hand, "Matter Reshaper");
        var rejection = t.In(t.Bob, ZoneType.Hand, "Ceremonious Rejection");
        t.ChoiceAnswer = ChooseEldrazi;
        var wastes = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Wastes").Select(c => c.InstanceId).ToList();
        // Matter Reshaper {2}{C}: the {C} is paid by a Wastes, the {2} by Cavern's mana and a Wastes, or by
        // three Wastes. Cavern's restricted mana is made first (CR 605.3a), so the colored ability is the one
        // used: a payment that names Cavern as a source taps its {C} ability (#4384).
        t.ManaAnswer = p => p.PlayerId != t.Alice.Id ? null : new ChooseManaCommand(payWithCavern ? [wastes[0], wastes[1]] : wastes);
        await t.RunAsync(
            payWithCavern
                ? t.InMain(() => new PlayLandCommand(cavern.InstanceId),
                    () => new ActivateManaAbilityCommand(cavern.InstanceId, "B"), () => LiveTable.Cast(reshaper))
                : t.InMain(() => new PlayLandCommand(cavern.InstanceId), () => LiveTable.Cast(reshaper)),
            p => t.AliceTurn && t.StackCount == 1 && rejection.Zone == ZoneType.Hand ? LiveTable.Cast(rejection) : null);
        return (t, reshaper);
    }

    [Fact]
    [Validates("Cavern of Souls", 3)]
    public async Task Cavern_NamingEldrazi_ItsManaPaysAnEldraziCreatureSpell_WhichCannotBeCountered()
    {
        var (t, reshaper) = await CastReshaperIntoARejection(payWithCavern: true);
        t.Problems.Should().BeEmpty();
        reshaper.Zone.Should().Be(ZoneType.Battlefield, "CR 701.5b: a spell paid with Cavern's mana for its chosen type can't be countered");
        t.In(t.Bob, ZoneType.Graveyard, "Ceremonious Rejection").Should().NotBeNull("Bob cast it and it did nothing");
    }

    [Fact]
    [Validates("Cavern of Souls", 3)]
    public async Task Cavern_TheSameSpellPaidWithoutItsMana_IsCountered()
    {
        var (t, reshaper) = await CastReshaperIntoARejection(payWithCavern: false);
        t.Problems.Should().BeEmpty();
        reshaper.Zone.Should().Be(ZoneType.Graveyard, "a colorless spell paid with Wastes is countered by Ceremonious Rejection");
    }

    [Fact]
    [Validates("Cavern of Souls", 3)]
    public async Task Cavern_NamingEldrazi_ItsColoredManaDoesNotPayACreatureSpellOfAnotherType()
    {
        // Hill Giant {3}{R} is a Giant: Cavern's one mana of any color, restricted to Eldrazi creature spells, cannot pay its {R}.
        var t = LiveTable.Create(
            new Seat(Hand: ["Cavern of Souls", "Hill Giant"], Battlefield: ["Wastes", "Wastes", "Wastes"]), new Seat());
        var cavern = t.In(t.Alice, ZoneType.Hand, "Cavern of Souls");
        var giant = t.In(t.Alice, ZoneType.Hand, "Hill Giant");
        t.ChoiceAnswer = ChooseEldrazi;
        bool? offered = null;
        var script = t.InMain(() => new PlayLandCommand(cavern.InstanceId), () => null);
        await t.RunAsync(p =>
        {
            var c = script(p);
            if (c is null && cavern.Zone == ZoneType.Battlefield && t.AliceTurn && t.IsMain && t.StackCount == 0 && offered is null)
                offered = p.LegalActions?.CastableCardIds.Contains(giant.InstanceId);
            return c;
        });
        t.Problems.Should().BeEmpty();
        cavern.Zone.Should().Be(ZoneType.Battlefield);
        offered.Should().BeFalse("CR 106.4: Cavern's colored mana is spent only on a creature spell of the chosen type");
        giant.Zone.Should().Be(ZoneType.Hand);
    }
}
