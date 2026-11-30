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
/// #3925 — CR 119.4: a player may pay life equal to their life total, then
/// loses the game (CR 704.5a); a player can't pay more life than they have.
/// Real games with deck-built cards cast or played from hand.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class LifePaymentBoundaryInAGameTests
{
    private const string Yawgmoth = "Yawgmoth, Thran Physician";

    private static Permanent? OnBattlefield(Majik.Core.Players.Player p, string name) =>
        p.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Name == name);

    /// <summary>At 1 life, Yawgmoth's "Pay 1 life, Sacrifice another
    /// creature" is offered; Alice pays her last life and loses.</summary>
    [Fact]
    [DeckValidation.Validates(Yawgmoth, 2)]
    public async Task Yawgmoth_AtOneLife_IsActivatable_AndPayingLosesTheGame()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { Yawgmoth },
                Battlefield: new[] { "Swamp", "Swamp", "Swamp", "Swamp", "Grizzly Bears" }),
            new Seat(Battlefield: new[] { "Craw Wurm" }));
        t.Alice.LoseLife(19);
        var card = t.In(t.Alice, ZoneType.Hand, Yawgmoth);
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferNames.Add("Grizzly Bears");
        var cast = false;
        var offered = false;

        GameCommand? Alice(PromptDto p)
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!cast) { cast = true; return LiveTable.Cast(card); }
            if (offered || OnBattlefield(t.Alice, Yawgmoth) is not { } y) return null;
            var id = y.Abilities.OfType<ActivatedAbility>().Single(a => a.Costs.Any(c => c is SacrificeAnotherCreatureCost)).Id;
            if (p.LegalActions?.ActivatableAbilities?.Any(a => a.AbilityId == id) != true) return null;
            offered = true;
            return new ActivateAbilityCommand(y.InstanceId, id);
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        offered.Should().BeTrue("at 1 life, Alice can pay 1 life (CR 119.4)");
        bears.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(0);
        t.Alice.HasLost.Should().BeTrue("a player at 0 life loses the game (CR 704.5a)");
    }

    /// <summary>A shock land at exactly 2 life: Alice is asked, pays, the
    /// land enters untapped, and she is at 0 and loses.</summary>
    [Fact]
    [DeckValidation.Validates("Overgrown Tomb", 1)]
    public async Task OvergrownTomb_AtTwoLife_Paid_EntersUntapped_AndLoses()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Overgrown Tomb" }), new Seat());
        t.Alice.LoseLife(18);
        var tomb = t.In(t.Alice, ZoneType.Hand, "Overgrown Tomb");
        var played = false;
        GameCommand? Alice(PromptDto p)
        {
            if (played || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            played = true;
            return new PlayLandCommand(tomb.InstanceId);
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id
                && (p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand)) || p.ChoiceView != null && p.ChoiceView.Kind == "YesNo"),
            "at 2 life, Alice can pay 2 life, so she is asked");
        var land = OnBattlefield(t.Alice, "Overgrown Tomb");
        land.Should().NotBeNull();
        land!.IsTapped.Should().BeFalse("she paid 2 life, so it entered untapped");
        t.Alice.LifeTotal.Should().Be(0);
        t.Alice.HasLost.Should().BeTrue("a player at 0 life loses the game (CR 704.5a)");
    }

    /// <summary>A shock land at 1 life: Alice can't pay 2 life, so she is not
    /// asked and it enters tapped.</summary>
    [Fact]
    [DeckValidation.Validates("Overgrown Tomb", 1)]
    public async Task OvergrownTomb_AtOneLife_IsNotAsked_AndEntersTapped()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Overgrown Tomb" }), new Seat());
        t.Alice.LoseLife(19);
        var tomb = t.In(t.Alice, ZoneType.Hand, "Overgrown Tomb");
        var played = false;
        GameCommand? Alice(PromptDto p)
        {
            if (played || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            played = true;
            return new PlayLandCommand(tomb.InstanceId);
        }

        await t.RunAsync(Alice);

        t.Problems.Should().BeEmpty();
        t.Prompts.Should().NotContain(p => p.PlayerId == t.Alice.Id
                && (p.ExpectedKinds.Contains(nameof(ChooseYesNoCommand)) || p.ChoiceView != null && p.ChoiceView.Kind == "YesNo"),
            "she can't pay 2 life at 1 life, so she is not asked (CR 119.4)");
        OnBattlefield(t.Alice, "Overgrown Tomb")!.IsTapped.Should().BeTrue();
        t.Alice.LifeTotal.Should().Be(1);
        t.Alice.HasLost.Should().BeFalse();
    }
}
