using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #4593 (structural step 6.11) — the engine reads an object's types and
/// subtypes from the layers (CR 613), not from what is printed on the card and
/// not from the C# class the card was built as. Each test here is a real game
/// in which the printed read gave the wrong answer.
/// </summary>
public sealed class ComputedReadsRealGameTests
{
    private readonly TestGame _game = new();

    /// <summary>CR 702.51a: convoke taps "an untapped creature you control". A
    /// land that became a creature (CR 613.1d) is one, so the convoke choice
    /// offers it. (The pool holds the full cost: the mana for a convoked cast is
    /// still chosen before the creatures, bg9m9r/majik#3858.)</summary>
    [Fact]
    public async Task Convoke_OffersALandThatBecameACreature()
    {
        var alice = _game.Alice;
        var land = (Permanent)_game.Place(alice, "Mutavault");
        TypeEffects.RegisterLandAnimation(_game.Services.Effects, land, CardSubtype.Elemental, 2, 2, grantsHaste: false);
        _game.AddMana(alice, "RRRR");
        var stoke = _game.Place(alice, "Stoke the Flames", ZoneType.Hand);
        IReadOnlyList<object>? offered = null;
        _game.Script(alice).QueueChoice(candidates =>
        {
            offered = candidates;
            return candidates.Where(o => ReferenceEquals(o, land)).ToList();
        });

        var cast = await _game.CastAsync(alice, stoke, _game.Bob);
        await _game.ResolveAsync();

        offered.Should().NotBeNull("there is a creature to tap for convoke: the animated land (CR 702.51a)");
        offered.Should().Contain(land);
        cast.Should().BeTrue();
        land.IsTapped.Should().BeTrue("it was tapped for convoke");
        _game.Bob.LifeTotal.Should().Be(16);
    }

    /// <summary>CR 205.1b: domain counts the basic land types among lands you
    /// control. Dryad Arbor is a land with the type Forest.</summary>
    [Fact]
    public async Task Domain_CountsALandCreaturesLandType()
    {
        var alice = _game.Alice;
        _game.Place(alice, "Dryad Arbor");
        var flames = _game.Place(alice, "Tribal Flames", ZoneType.Hand);
        _game.AddMana(alice, "1R");

        (await _game.CastAsync(alice, flames, _game.Bob)).Should().BeTrue();
        await _game.ResolveAsync();

        _game.Bob.LifeTotal.Should().Be(19, "one basic land type among Alice's lands: Forest, on Dryad Arbor");
    }

    /// <summary>CR 510.2, 615.1: "Prevent all combat damage that would be dealt
    /// this turn" prevents combat damage. Damage a creature deals with an
    /// ability is not combat damage and is dealt.</summary>
    [Fact]
    public async Task Fog_DoesNotPreventDamageACreatureDealsWithAnAbility()
    {
        var alice = _game.Alice;
        var firebrand = (Permanent)_game.Place(alice, "Fanatical Firebrand");
        var fog = _game.Place(alice, "Fog", ZoneType.Hand);
        _game.AddMana(alice, "G");
        (await _game.CastAsync(alice, fog)).Should().BeTrue();
        await _game.ResolveAsync();

        var ping = firebrand.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);
        (await _game.ActivateAsync(alice, ping, _game.Bob)).Should().BeTrue();
        await _game.ResolveAsync();

        _game.Bob.LifeTotal.Should().Be(19, "the damage is not combat damage (CR 510.2), so Fog does not prevent it");
    }

    /// <summary>CR 510.2, 615.1: the same shield still prevents the combat
    /// damage of a real attack, for each card that prints it (Fog, Holy Day,
    /// Darkness). The attacker casts it in their upkeep and attacks unblocked.</summary>
    [Theory]
    [InlineData("Fog", "Forest")]
    [InlineData("Holy Day", "Plains")]
    [InlineData("Darkness", "Swamp")]
    public async Task PreventAllCombatDamage_PreventsTheDamageOfARealAttack(string spellName, string landName)
    {
        using var game = new TestGame(alice: new TestSeat(Deck: ["Forest", "Forest", "Forest"]));
        var alice = game.Alice;
        var bears = (Permanent)game.Place(alice, "Grizzly Bears");
        game.Place(alice, landName);
        var spell = game.Place(alice, spellName, ZoneType.Hand);
        game.Script(alice).QueuePriority(new PriorityAction.CastSpell(spell, []));
        game.Script(alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(bears, game.Bob)]));

        await game.RunTurnAsync(alice);

        spell.Zone.Should().Be(ZoneType.Graveyard, "it was cast and resolved before combat");
        bears.IsTapped.Should().BeTrue("it attacked");
        game.Bob.LifeTotal.Should().Be(20, "all combat damage is prevented this turn (CR 615.1)");
    }

    /// <summary>The control for the theory above: the same attack with no
    /// prevention deals its damage.</summary>
    [Fact]
    public async Task ARealAttack_DealsItsCombatDamage_WithNoPrevention()
    {
        using var game = new TestGame(alice: new TestSeat(Deck: ["Forest", "Forest", "Forest"]));
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(bears, game.Bob)]));

        await game.RunTurnAsync(game.Alice);

        game.Bob.LifeTotal.Should().Be(18);
    }

    /// <summary>CR 615.1: "prevent all damage that would be dealt to you and
    /// creatures you control this turn" (Safe Passage) is a different shield and
    /// prevents combat damage and ability damage alike.</summary>
    [Fact]
    public async Task PreventAllDamageToYou_PreventsCombatDamageAndAbilityDamage()
    {
        using var game = new TestGame(bob: new TestSeat(Deck: ["Forest", "Forest", "Forest"]));
        var (alice, bob) = (game.Alice, game.Bob);
        var bears = (Permanent)game.Place(bob, "Grizzly Bears");
        var firebrand = (Permanent)game.Place(bob, "Fanatical Firebrand");
        game.Place(alice, "Plains");
        game.Place(alice, "Plains");
        game.Place(alice, "Plains");
        var passage = game.Place(alice, "Safe Passage", ZoneType.Hand);
        game.Script(alice).QueuePriority(new PriorityAction.CastSpell(passage, []));
        var ping = firebrand.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);
        // Bob passes in his upkeep, then again with Safe Passage on the stack,
        // and pings once it has resolved.
        game.Script(bob).QueuePriority(new PriorityAction.PassAction());
        game.Script(bob).QueuePriority(new PriorityAction.PassAction());
        game.Script(bob).QueueTargets([alice]);
        game.Script(bob).QueuePriority(new PriorityAction.ActivateAbility(ping, []));
        game.Script(bob).QueueAttackers(new CombatPlan([new AttackerDeclaration(bears, alice)]));

        await game.RunTurnAsync(bob);

        passage.Zone.Should().Be(ZoneType.Graveyard, "it was cast and resolved in the upkeep");
        firebrand.Zone.Should().Be(ZoneType.Graveyard, "its ability was activated (it is sacrificed as a cost)");
        bears.IsTapped.Should().BeTrue("it attacked");
        alice.LifeTotal.Should().Be(20, "all damage to Alice is prevented this turn (CR 615.1)");
    }
}
