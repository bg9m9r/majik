using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for Dauntless Bodyguard (Dominaria - Creature - Human Knight {W} 2/1):
///   "As this creature enters, choose another creature you control.
///    Sacrifice this creature: The chosen creature gains indestructible until
///    end of turn."
///
/// The card is a definition (L5, #4623). The choice is the real as-enters decision (CR 614.12):
/// the controller is asked through the game's own pick-one question, answered here by a scripted
/// seat. There is no chooser overload to call.
/// </summary>
[Trait("Color", "W")]
public class DauntlessBodyguardFactoryTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private Creature Own(string name, Player? owner = null)
    {
        var c = new Creature(name, "{1}{G}", 2, 2);
        c.SetOwner(owner ?? Alice);
        c.SetController(owner ?? Alice);
        return _game.Place(owner ?? Alice, c);
    }

    private static ActivatedAbility SacrificeAbility(Creature card) => card.Abilities.OfType<ActivatedAbility>().Single();

    /// <summary>The Bodyguard enters through the real move, and its controller picks <paramref name="choice"/>.</summary>
    private async Task<Creature> Enters(Creature? choice, List<object>? offered = null, Player? controller = null)
    {
        var guard = (Creature)DauntlessBodyguardFactory.Create(controller ?? Alice);
        if (choice is not null || offered is not null)
        {
            (controller is null ? _game.Script(Alice) : _game.Script(controller)).QueueChoice(options =>
            {
                offered?.AddRange(options);
                return choice is null ? [options[0]] : [options.Single(o => ReferenceEquals(o, choice))];
            });
        }
        await _game.EnterAsync(controller ?? Alice, guard);
        return guard;
    }

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void DauntlessBodyguard_IsCreature_HumanKnight_2_1_AtCostW()
    {
        var c = DauntlessBodyguardFactory.Create(Alice);

        c.Name.Should().Be("Dauntless Bodyguard");
        c.ManaCost.Should().Be("{W}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Human).Should().BeTrue();
        c.HasSubtype(CardSubtype.Knight).Should().BeTrue();
        c.BasePower.Should().Be(2);
        c.BaseToughness.Should().Be(1);
        c.Owner.Should().BeSameAs(Alice);
        c.Controller.Should().BeSameAs(Alice);
    }

    [Fact]
    public void DauntlessBodyguard_DispatchesViaNamedCardFactory()
    {
        var c = NamedCardFactory.Create("Dauntless Bodyguard", Alice);

        c.Should().NotBeNull();
        c.Name.Should().Be("Dauntless Bodyguard");
        c.Should().BeOfType<Creature>();
    }

    [Fact]
    public void DauntlessBodyguard_HasOneActivatedAbility()
    {
        var c = DauntlessBodyguardFactory.Create(Alice);

        c.Abilities.OfType<ActivatedAbility>().Should().HaveCount(1);
    }

    // -----------------------------------------------------------------------
    // No choice made
    // -----------------------------------------------------------------------

    [Fact]
    public void DauntlessBodyguard_BuiltButNotEntered_HasChosenNoCreature()
    {
        var c = DauntlessBodyguardFactory.Create(Alice);

        DauntlessBodyguardFactory.GetChosenCreature(c).Should().BeNull(
            "the choice is made as the creature enters, not as it is built");
    }

    // -----------------------------------------------------------------------
    // As-enters choice (CR 614.12)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task DauntlessBodyguard_StoresChosenCreature()
    {
        var ally = Own("Grizzly Bears");

        var c = await Enters(ally);

        DauntlessBodyguardFactory.GetChosenCreature(c).Should().BeSameAs(ally);
    }

    [Fact]
    public async Task DauntlessBodyguard_Choice_NeverOffersTheBodyguardItself_AndOffersOnlyYourCreatures()
    {
        // CR 614.12, "another": the choice cannot be the Bodyguard itself.
        var ally = Own("Grizzly Bears");
        var enemy = Own("Hill Giant", Bob);
        var offered = new List<object>();

        var c = await Enters(ally, offered);

        offered.Should().Equal(new object[] { ally }, "only another creature you control is offered");
        offered.Should().NotContain(c);
        offered.Should().NotContain(enemy);
    }

    [Fact]
    public async Task DauntlessBodyguard_WithNoOtherCreature_ChoosesNothing_AndTheAbilityDoesNothing()
    {
        var c = await Enters(choice: null);
        var later = Own("Grizzly Bears");
        _game.SetTurn(Alice);

        DauntlessBodyguardFactory.GetChosenCreature(c).Should().BeNull();
        (await _game.ActivateAsync(Alice, SacrificeAbility(c))).Should().BeTrue();
        await _game.ResolveAsync();

        c.Zone.Should().Be(ZoneType.Graveyard, "the cost is paid whether or not anything was chosen");
        later.HasEffectiveKeyword("Indestructible").Should().BeFalse("nothing was chosen, and a later creature was not");
    }

    // -----------------------------------------------------------------------
    // Sacrifice ability (CR 602 / CR 702.12)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task DauntlessBodyguard_Activate_SacrificesSelf()
    {
        var ally = Own("Grizzly Bears");
        var c = await Enters(ally);
        var sacrificed = _game.Record<PermanentSacrificedEvent>();
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, SacrificeAbility(c))).Should().BeTrue();

        c.Zone.Should().Be(ZoneType.Graveyard, "sacrificing is the cost, paid on activation (CR 602.2)");
        Alice.Zones.Graveyard.GetCards().Should().Contain(c);
        Alice.Zones.Battlefield.GetCards().Should().NotContain(c);
        sacrificed.Should().ContainSingle(e => ReferenceEquals(e.SacrificedCard, c), "CR 701.16a: the sacrifice is announced");
    }

    [Fact]
    public async Task DauntlessBodyguard_Activate_GrantsIndestructibleToChosenCreatureOnly()
    {
        var chosen = Own("Serra Angel");
        var other = Own("Grizzly Bears");
        var c = await Enters(chosen);
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, SacrificeAbility(c))).Should().BeTrue();
        await _game.ResolveAsync();

        // Bodyguard sacrificed.
        c.Zone.Should().Be(ZoneType.Graveyard);

        // Chosen creature gains Indestructible (CR 702.12) until cleanup (CR 514.2).
        _game.Services.Effects.Compute(chosen).Keywords.Should().Contain("Indestructible");

        // The non-chosen creature is untouched: the grant is to the one chosen.
        _game.Services.Effects.Compute(other).Keywords.Should().NotContain("Indestructible");

        _game.Services.Effects.ExpireEndOfTurn();
        chosen.HasEffectiveKeyword("Indestructible").Should().BeFalse("until end of turn");
    }

    [Fact]
    public async Task DauntlessBodyguard_Activate_WithNothingChosen_StillSacrificesAndGrantsNoOne()
    {
        // The Bodyguard entered with no other creature: nothing was chosen.
        var c = await Enters(choice: null);
        var ally = Own("Grizzly Bears");
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, SacrificeAbility(c))).Should().BeTrue();
        await _game.ResolveAsync();

        // Sacrifice still happens (it is the cost).
        c.Zone.Should().Be(ZoneType.Graveyard);
        // No grant is made: the creature keeps no keyword it did not have.
        ally.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword).Should().NotContain("Indestructible");
        _game.Services.Effects.Compute(ally).Keywords.Should().NotContain("Indestructible");
    }

    [Fact]
    public async Task DauntlessBodyguard_ASacrificedBodyguard_StillReadsItsChoice()
    {
        // CR 113.7a: the ability resolves with the Bodyguard long gone (it was a cost).
        var chosen = Own("Serra Angel");
        var c = await Enters(chosen);
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, SacrificeAbility(c))).Should().BeTrue();
        c.Zone.Should().Be(ZoneType.Graveyard, "gone before the ability resolves");
        chosen.HasEffectiveKeyword("Indestructible").Should().BeFalse("nothing happens until it resolves");
        await _game.ResolveAsync();

        chosen.HasEffectiveKeyword("Indestructible").Should().BeTrue();
    }

    [Fact]
    public async Task DauntlessBodyguard_AChosenCreatureThatLeftAndCameBack_IsANewObject_AndGetsNothing()
    {
        // CR 400.7.
        var chosen = Own("Serra Angel");
        var c = await Enters(chosen);
        _game.Services.Zones.MoveCard(chosen, ZoneType.Battlefield, ZoneType.Hand, Alice);
        _game.Enter(Alice, chosen);
        chosen.Zone.Should().Be(ZoneType.Battlefield);
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, SacrificeAbility(c))).Should().BeTrue();
        await _game.ResolveAsync();

        c.Zone.Should().Be(ZoneType.Graveyard);
        chosen.HasEffectiveKeyword("Indestructible").Should().BeFalse("the creature that was chosen is gone; this is a new object");
    }

    [Fact]
    public async Task DauntlessBodyguard_ControlledByAnotherPlayer_StillGrantsToTheChosenCreature()
    {
        var chosen = Own("Serra Angel");
        var c = await Enters(chosen);
        _game.Services.Effects.Register(ControlEffects.Gain(c, Bob));
        c.Controller.Should().BeSameAs(Bob);
        _game.SetTurn(Bob);

        (await _game.ActivateAsync(Bob, SacrificeAbility(c))).Should().BeTrue();
        await _game.ResolveAsync();

        c.Zone.Should().Be(ZoneType.Graveyard);
        chosen.Controller.Should().BeSameAs(Alice);
        chosen.HasEffectiveKeyword("Indestructible").Should().BeTrue("what the Bodyguard chose, whoever controls it now");
    }
}
