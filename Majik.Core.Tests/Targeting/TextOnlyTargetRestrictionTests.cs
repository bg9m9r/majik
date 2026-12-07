using System.Linq;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.TargetingPipeline;

/// <summary>
/// #4369 — CR 115.1 / 601.2c: a target request that ships no candidate pool
/// is offered the pool <see cref="TargetCandidateService.GatherCandidates"/>
/// reads from its description, so every printed restriction in the
/// description must reach that pool. One test per rider the reader learnt.
/// </summary>
public class TextOnlyTargetRestrictionTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly Majik.Core.Stack.Stack _stack = new();

    private GameContext Ctx() =>
        new(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

    private Creature Creature(Player controller, string name, int power, int toughness, params CardSubtype[] subtypes)
    {
        var c = new Creature(name, "1", power, toughness, subtypes: subtypes)
        {
            Owner = controller, Controller = controller, Zone = ZoneType.Battlefield,
        };
        controller.Zones.Battlefield.AddCard(c);
        return c;
    }

    private Majik.Core.Spells.Spell Cast(ICard card, Player caster)
    {
        if (card is Card c) { c.Owner = caster; c.Zone = ZoneType.Stack; }
        var spell = new Majik.Core.Spells.Spell(card, caster);
        _stack.Push(spell);
        return spell;
    }

    [Fact]
    public void PowerOrToughnessOneOrLess_OffersOnlyCreaturesWithEitherStatAtMostOne()
    {
        var oneOne = Creature(_bob, "Memnite", 1, 1);
        var wall = Creature(_bob, "Wall of Omens", 0, 4);
        var giant = Creature(_bob, "Hill Giant", 3, 3);

        var pool = TargetCandidateService.GatherCandidates("target creature with power or toughness 1 or less", Ctx(), _alice);

        pool.Should().Contain(oneOne).And.Contain(wall);
        pool.Should().NotContain(giant, "CR 115.1: a 3/3 has neither power nor toughness 1 or less");
    }

    [Fact]
    public void SorcerySpell_OffersOnlySorcerySpells()
    {
        var bolt = Cast(new Instant("Lightning Bolt", "R"), _bob);
        var rift = Cast(new Sorcery("Boltwave", "R"), _bob);

        var pool = TargetCandidateService.GatherCandidates("target sorcery spell", Ctx(), _alice);

        pool.Should().ContainSingle().Which.Should().BeSameAs(rift);
        pool.Should().NotContain(bolt);
        TargetCandidateService.UnreadRestriction("target sorcery spell").Should().BeNull();
    }

    [Fact]
    public void SubtypeOnASpellTarget_OffersOnlySpellsWithThatSubtype()
    {
        // #4403 — CR 205.3: "target Aura spell" names the spell's subtype.
        var aura = Cast(new Enchantment("Pacifism", "1W", subtypes: new[] { CardSubtype.Aura }), _bob);
        var plain = Cast(new Enchantment("Oblivion Ring", "2W"), _bob);

        var pool = TargetCandidateService.GatherCandidates("target Aura spell", Ctx(), _alice);

        pool.Should().ContainSingle().Which.Should().BeSameAs(aura);
        pool.Should().NotContain(plain);
    }

    [Fact]
    public void NonCreatureSpellWithAHyphen_IsNotReadAsCreatureSpell()
    {
        TargetCandidateService.SpellTypes("target non-creature spell").Should().BeNull();
        TargetCandidateService.SpellTypes("target creature spell").Should().BeNull("\"creature spell\" keeps its own category");
        TargetCandidateService.SpellTypes("target artifact spell").Should().Equal(CardType.Artifact);
    }

    [Theory]
    [InlineData("target Forest")]
    [InlineData("another target Elf")]
    public void ASubtypeAlone_IsAPermanentWithThatSubtype(string description)
    {
        TargetCandidateService.Classify(description).Should().Be(TargetCategory.Permanent);
        TargetCandidateService.UnreadRestriction(description).Should().BeNull();
    }

    [Fact]
    public void ASubtypeAlone_OffersOnlyPermanentsWithIt()
    {
        var elf = Creature(_alice, "Llanowar Elves", 1, 1, CardSubtype.Elf);
        var bear = Creature(_alice, "Grizzly Bears", 2, 2, CardSubtype.Bear);

        var pool = TargetCandidateService.GatherCandidates("target Elf", Ctx(), _alice);

        pool.Should().Contain(elf).And.NotContain(bear);
        TargetCandidateService.IsLegalChoice(elf, "target Elf", _alice).Should().BeTrue();
    }

    [Fact]
    public void AnyOtherTarget_IsAnyTarget()
    {
        TargetCandidateService.Classify("any other target").Should().Be(TargetCategory.AnyTarget);
    }

    [Fact]
    public void ThatsRedOrGreen_KeepsTheColourRider()
    {
        var red = new Instant("Lightning Bolt", "R");
        var blue = new Instant("Opt", "U");
        var redSpell = Cast(red, _bob);
        var blueSpell = Cast(blue, _bob);

        var pool = TargetCandidateService.GatherCandidates("target spell or permanent that's red or green", Ctx(), _alice);

        pool.Should().Contain(redSpell).And.NotContain(blueSpell);
    }

    [Fact]
    public void ManaValueAfterAControllerPhrase_IsRead()
    {
        var cheap = Creature(_bob, "Memnite", 1, 1);
        var dear = new Creature("Big", "7", 7, 7) { Owner = _bob, Controller = _bob, Zone = ZoneType.Battlefield };
        _bob.Zones.Battlefield.AddCard(dear);

        var pool = TargetCandidateService.GatherCandidates(
            "target creature an opponent controls with mana value 3 or less", Ctx(), _alice);

        pool.Should().Contain(cheap).And.NotContain(dear);
    }

    [Fact]
    public void TappedCreature_OffersOnlyTappedCreatures()
    {
        var tapped = Creature(_bob, "Tapped", 2, 2);
        tapped.Tap();
        var untapped = Creature(_bob, "Untapped", 2, 2);

        var pool = TargetCandidateService.GatherCandidates("target tapped creature an opponent controls", Ctx(), _alice);

        pool.Should().Contain(tapped).And.NotContain(untapped);
    }

    [Fact]
    public void WithASingleTarget_OffersOnlyASpellWithExactlyOneTarget()
    {
        var single = Cast(new Instant("Lightning Bolt", "R"), _bob);
        single.ChosenTargets.Add(_alice);
        var two = Cast(new Sorcery("Twin Bolt", "1R"), _bob);
        two.ChosenTargets.Add(_alice);
        two.ChosenTargets.Add(Creature(_alice, "Bear", 2, 2));

        var pool = TargetCandidateService.GatherCandidates(
            "target instant or sorcery spell with a single target", Ctx(), _alice);

        pool.Should().Contain(single).And.NotContain(two);
    }

    [Fact]
    public void DifferentManaValue_DropsTheRepeatOfAManaValue()
    {
        var a = new Creature("A", "1G", 2, 2);
        var b = new Creature("B", "G1", 2, 2);
        var c = new Creature("C", "3", 2, 2);

        var kept = TargetCandidateService.WithoutSetRiderRepeats(new object[] { a, b, c },
            "any number of target creature cards in your graveyard with different mana value X or less");

        kept.Should().Equal(a, c);
    }

    [Fact]
    public void UnreadRestriction_NamesWhatTheReaderDoesNotApply()
    {
        TargetCandidateService.UnreadRestriction("target creature with power or toughness 1 or less").Should().BeNull();
        TargetCandidateService.UnreadRestriction("target creature that blocked this turn").Should().NotBeNull();
        TargetCandidateService.UnreadRestriction("target creature with the greatest power").Should().NotBeNull();
    }
}
