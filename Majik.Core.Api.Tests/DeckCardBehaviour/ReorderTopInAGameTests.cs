using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5212: "look at the top cards, then put them back in any order" is an
/// order (CR 401.4), not a scry (CR 701.22). The seat is asked one ordering
/// question, never a scry; every card goes back on top in the order given and
/// nothing goes to the bottom. Real games through the facade, answered with
/// wire commands, so the prompt is what a client sees.
/// </summary>
public sealed class ReorderTopInAGameTests
{
    private static readonly string[] Top = ["Grizzly Bears", "Hill Giant", "Shock"];

    /// <summary>Answers the ordering prompt with the cards offered, reversed,
    /// and records what was asked.</summary>
    private static List<PromptDto> Reverse(LiveTable t, List<string> before)
    {
        var asked = new List<PromptDto>();
        t.ChoiceAnswer = p =>
        {
            if (p.ChoiceView is not { Kind: "Order" }) return null;
            var offered = p.ChoiceOptions?.Select(o => o.Id).ToList()
                ?? (p.Candidates ?? []).Select(c => c.InstanceId).ToList();
            lock (asked) { asked.Add(p); before.AddRange(Library(t)); }
            return new ChoiceCommand("Order", offered.AsEnumerable().Reverse().ToList());
        };
        return asked;
    }

    private static IEnumerable<string> Offered(PromptDto p) =>
        p.ChoiceOptions?.Select(o => o.Label) ?? (p.Candidates ?? []).Select(c => c.Name);

    private static List<string> Library(LiveTable t) => t.Alice.Zones.Library.GetCards().Select(c => c.Name).ToList();

    private static void NoScryWasAsked(LiveTable t) =>
        t.Prompts.Should().NotContain(
            p => p.ExpectedKinds.Contains(nameof(ChooseScryCommand)), "a reorder is not a scry (CR 701.22)");

    [Fact]
    public async Task HalimarDepths_AsksAnOrder_PutsTheThreeBackInThatOrder_AndBottomsNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Halimar Depths"], Library: [.. Top, "Opt", "Island"], Wastes: 0),
            new Seat());
        var land = t.In(t.Alice, ZoneType.Hand, "Halimar Depths");
        var before = new List<string>();
        var asked = Reverse(t, before);

        await t.RunAsync(t.InMain(() => new PlayLandCommand(land.InstanceId)));

        t.Problems.Should().BeEmpty();
        NoScryWasAsked(t);
        asked.Should().ContainSingle();
        Offered(asked[0]).Should().Equal(before.Take(3), "the top three are offered, as they lie");
        Library(t).Should().Equal(before.Take(3).Reverse().Concat(before.Skip(3)),
            "all three go back on top in the order given and nothing goes to the bottom");
    }

    // {1}: Look at the top three cards of your library, then put them back in any order.
    [Fact]
    public async Task SenseisDiviningTop_AsksAnOrder_PutsTheThreeBackInThatOrder_AndBottomsNothing()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Sensei's Divining Top", "Island"], Library: [.. Top, "Opt", "Island"], Wastes: 0),
            new Seat());
        var top = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Sensei's Divining Top");
        var ability = top.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        var before = new List<string>();
        var asked = Reverse(t, before);

        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(top.InstanceId, ability.Id)));

        t.Problems.Should().BeEmpty();
        NoScryWasAsked(t);
        asked.Should().ContainSingle();
        Offered(asked[0]).Should().Equal(before.Take(3), "the top three are offered, as they lie");
        Library(t).Should().Equal(before.Take(3).Reverse().Concat(before.Skip(3)),
            "all three go back on top in the order given and nothing goes to the bottom");
    }
    // With one card there is no order to choose, so no question shows it; the
    // look is still told to the looker alone (CR 401.7, #4391).
    [Fact]
    public async Task HalimarDepths_WithOneCard_AsksNothing_AndShowsTheLookToItsControllerOnly()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Halimar Depths"], Library: ["Opt", "Island"], Wastes: 0),
            new Seat());
        var land = t.In(t.Alice, ZoneType.Hand, "Halimar Depths");
        var before = new List<string>();
        var asked = Reverse(t, before);
        var seen = new List<CardRevealedEvent>();
        t.Facade.EventBus.Subscribe<CardRevealedEvent>(e => { lock (seen) seen.Add(e); });
        ICard? only = null;

        await t.RunAsync(t.InMain(() =>
        {
            var library = t.Alice.Zones.Library.GetCards().ToList();
            foreach (var c in library.Skip(1)) t.Alice.Zones.Library.RemoveCard(c);
            only = library[0];
            return new PlayLandCommand(land.InstanceId);
        }));

        t.Problems.Should().BeEmpty();
        NoScryWasAsked(t);
        asked.Should().BeEmpty("one card has no order to choose");
        var looks = seen.Where(e => e.From == ZoneType.Library && ReferenceEquals(e.Card, only)).ToList();
        looks.Should().ContainSingle("the controller is told the card they looked at");
        looks[0].Viewers.Should().NotBeNull().And.ContainSingle().Which.Should().BeSameAs(t.Alice);
        Library(t).Should().Equal(only!.Name);
    }
}
