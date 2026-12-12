using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Card shape, payment and redirection of one position under CR 115.7b.
/// </summary>
public class SpellskiteTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    // -----------------------------------------------------------------------
    // Card identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void Spellskite_IsArtifactCreature_Horror_0_4_For2Mana()
    {
        var skite = SpellskiteFactory.Create(_alice);

        skite.Name.Should().Be("Spellskite");
        skite.ManaCost.Should().Be("{2}");
        skite.HasType(CardType.Creature).Should().BeTrue();
        skite.HasType(CardType.Artifact).Should().BeTrue();
        skite.Subtypes.Should().Contain(CardSubtype.Phyrexian);
        skite.Subtypes.Should().Contain(CardSubtype.Horror);
        skite.BasePower.Should().Be(0);
        skite.BaseToughness.Should().Be(4);
        skite.Owner.Should().BeSameAs(_alice);
        skite.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_Spellskite()
    {
        var card = NamedCardFactory.Create("Spellskite", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Spellskite");
        card.HasType(CardType.Creature).Should().BeTrue();
        card.HasType(CardType.Artifact).Should().BeTrue();
    }

    [Fact]
    public void Spellskite_HasOneActivatedAbility_WithAPhyrexianCost()
    {
        var skite = SpellskiteFactory.Create(_alice);

        var ability = skite.Abilities.OfType<ActivatedAbility>().Should().ContainSingle().Subject;

        ability.TargetRequests.Should().ContainSingle();
        ability.Costs.Should().ContainSingle().Which.Should().BeOfType<ManaCostCost>()
            .Which.Cost.PhyrexianPips.Should().Equal(Majik.Core.ValueObjects.ManaColor.Blue);
    }

    // -----------------------------------------------------------------------
    // Redirect
    // -----------------------------------------------------------------------

    [Fact]
    public void Activate_Redirects_LightningBolt_ToSpellskite()
    {
        // Alice controls Spellskite. Bob casts Lightning Bolt targeting
        // Alice's other creature. Alice activates Spellskite's ability
        // and redirects the Bolt onto Spellskite.
        var skite = SpellskiteFactory.Create(_alice);
        _alice.Zones.Battlefield.AddCard(skite);
        skite.SetZone(ZoneType.Battlefield);

        var originalTarget = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        originalTarget.SetOwner(_alice);
        originalTarget.SetController(_alice);
        _alice.Zones.Battlefield.AddCard(originalTarget);
        originalTarget.SetZone(ZoneType.Battlefield);

        var bolt = new Instant("Lightning Bolt", "{R}");
        bolt.SetOwner(_bob);
        bolt.SetZone(ZoneType.Stack);
        var boltSpell = new Spell(
            bolt, _bob,
            effects: new[] { new Effect("dmg", () => originalTarget.TakeDamage(3)) });
        boltSpell.ChosenTargets.Add(originalTarget);

        var manaAbility = skite.Abilities.OfType<ActivatedAbility>()
            .Single();

        manaAbility.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { boltSpell },
        });
        manaAbility.Resolve();

        boltSpell.ChosenTargets.Should().HaveCount(1);
        boltSpell.ChosenTargets[0].Should().BeSameAs(skite,
            "Spellskite's redirect should rewrite the Bolt's chosen target to Spellskite");
    }

    // -----------------------------------------------------------------------
    // Multi-target spell
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Activate_ChangesOnePositionOfAMultiTargetSpell()
    {
        using var game = new TestGame();
        var skite = (Creature)game.Place(game.Bob, "Spellskite");
        var bear = (Creature)game.Place(game.Bob, "Grizzly Bears");
        var arc = game.Place(game.Alice, "Arc Trail", ZoneType.Hand);
        game.AddMana(game.Alice, "1R");
        game.AddMana(game.Bob, "U");
        (await game.CastAsync(game.Alice, arc, bear, game.Bob)).Should().BeTrue();
        var spell = (Spell)game.Services.Stack.Top!;

        game.Script(game.Bob).QueueMode(0);
        var redirect = skite.Abilities.OfType<ActivatedAbility>().Single();
        (await game.ActivateAsync(game.Bob, redirect, spell)).Should().BeTrue();
        await game.ResolveAsync();

        spell.ChosenTargets.Should().Equal(skite, game.Bob);
        skite.Damage.Should().Be(2);
        bear.Damage.Should().Be(0);
    }
}
