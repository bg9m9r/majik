using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #4730 — hexproof, shroud or protection a creature gains from a resolving
/// spell (CR 611.2a), or from an Equipment's static ability (CR 611.3a), is
/// seen by targeting: a removal spell already on the stack is countered on
/// resolution (CR 608.2b), and the creature is not a legal target afterwards
/// (CR 115.1, 702.11b, 702.18a, 702.16b).
/// <para>The defect was not in the layers (CR 613) or in the legality check,
/// which read the computed keywords: the pump template bound Blossoming
/// Defense as "+2/+2" and dropped "you control" and "and gains hexproof", so
/// no hexproof was ever granted. With the template's reading of the two
/// riders removed, the Blossoming Defense tests here fail.</para>
/// </summary>
public class GrantedUntargetabilityRealGameTests
{
    private readonly TestGame _game = new();

    private Card Bears(Player p) => _game.Place(p, "Grizzly Bears");

    private void BobRespondsWith(string name, string mana, Card creature)
    {
        var spell = _game.Place(_game.Bob, name, ZoneType.Hand);
        _game.AddMana(_game.Bob, mana);
        _game.Script(_game.Bob).QueuePriority(new PriorityAction.CastSpell(spell, []));
        _game.Script(_game.Bob).QueueTargets([creature]);
    }

    private async Task<(Card Bears, Card Removal, List<SpellCounteredEvent> Countered)> RemovalAnsweredBy(
        string answer, string mana)
    {
        var bears = Bears(_game.Bob);
        var path = _game.Place(_game.Alice, "Path to Exile", ZoneType.Hand);
        _game.AddMana(_game.Alice, "W");
        var countered = _game.Record<SpellCounteredEvent>();

        (await _game.CastAsync(_game.Alice, path, bears)).Should().BeTrue();
        BobRespondsWith(answer, mana, bears);
        await _game.ResolveAsync();

        _game.Bob.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == answer, "the answer resolved");
        return (bears, path, countered);
    }

    [Theory]
    [InlineData("Blossoming Defense", "G")]
    [InlineData("Vines of Vastwood", "G")]
    public async Task HexproofGrantedInResponse_CountersTheRemovalSpell(string answer, string mana)
    {
        var (bears, path, countered) = await RemovalAnsweredBy(answer, mana);

        // CR 702.11b / 608.2b — the only target is illegal: the spell is
        // countered on resolution and the creature is untouched.
        bears.Zone.Should().Be(ZoneType.Battlefield);
        countered.Should().ContainSingle(e => e.Reason == SpellCounterReason.AllTargetsIllegal);
        path.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task BlossomingDefense_PumpsAndGrantsHexproof()
    {
        var bears = (Creature)Bears(_game.Bob);
        _game.SetTurn(_game.Bob);
        var defense = _game.Place(_game.Bob, "Blossoming Defense", ZoneType.Hand);
        _game.AddMana(_game.Bob, "G");

        (await _game.CastAsync(_game.Bob, defense, bears)).Should().BeTrue();
        await _game.ResolveAsync();

        // CR 611.2a / 613.1f / 613.4c — one effect: +2/+2 and hexproof.
        var computed = bears.ActiveEffects!.Compute(bears);
        (computed.Power, computed.Toughness).Should().Be((4, 4));
        computed.Keywords.Should().Contain("Hexproof");
        // CR 702.11b — its controller's opponents cannot target it; its controller can.
        Majik.Core.Targeting.TargetCandidateService.IsTargetableBy(bears, _game.Alice, null).Should().BeFalse();
        Majik.Core.Targeting.TargetCandidateService.IsTargetableBy(bears, _game.Bob, null).Should().BeTrue();
    }

    [Fact]
    public async Task BlossomingDefense_CannotTargetACreatureYouDoNotControl()
    {
        var theirs = Bears(_game.Alice);
        _game.SetTurn(_game.Bob);
        var defense = _game.Place(_game.Bob, "Blossoming Defense", ZoneType.Hand);
        _game.AddMana(_game.Bob, "G");

        // CR 115.1 / 601.2c — "target creature you control": Bob controls no
        // creature, so the spell has no legal target and cannot be cast.
        (await _game.CastAsync(_game.Bob, defense, theirs)).Should().BeFalse();
        defense.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task ProtectionGrantedInResponse_CountersTheRemovalSpell()
    {
        var lions = _game.Place(_game.Bob, "Savannah Lions");
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");
        var countered = _game.Record<SpellCounteredEvent>();

        (await _game.CastAsync(_game.Alice, bolt, lions)).Should().BeTrue();
        // Brave the Elements: choose a color; white creatures you control gain
        // protection from it until end of turn. Red is the fourth colour.
        var brave = _game.Place(_game.Bob, "Brave the Elements", ZoneType.Hand);
        _game.AddMana(_game.Bob, "W");
        _game.Script(_game.Bob).QueuePriority(new PriorityAction.CastSpell(brave, []));
        _game.Script(_game.Bob).QueueMode(3);
        await _game.ResolveAsync();

        // CR 702.16b / 608.2b — protection from red: the red spell's only
        // target is illegal, and it is countered on resolution.
        _game.Bob.Zones.Graveyard.GetCards().Should().Contain(brave);
        lions.Zone.Should().Be(ZoneType.Battlefield);
        ((Creature)lions).Damage.Should().Be(0);
        countered.Should().ContainSingle(e => e.Reason == SpellCounterReason.AllTargetsIllegal);
    }

    [Fact]
    public async Task HexproofFromAnEquipment_IsSeenByTargeting_WhileItIsAttached()
    {
        var bears = Bears(_game.Bob);
        var boots = _game.Place(_game.Bob, "Swiftfoot Boots");
        var equip = boots.Abilities.OfType<EquipActivatedAbility>().Single();
        _game.SetTurn(_game.Bob);
        _game.AddMana(_game.Bob, "1");
        (await _game.ActivateAsync(_game.Bob, equip, bears)).Should().BeTrue();
        await _game.ResolveAsync();
        ((Permanent)boots).AttachedTo.Should().BeSameAs(bears);

        // CR 611.3a / 702.11b — the Equipment's static ability gives hexproof
        // for as long as it is attached: Alice's Path to Exile has no legal
        // target and cannot be cast.
        _game.SetTurn(_game.Alice);
        var path = _game.Place(_game.Alice, "Path to Exile", ZoneType.Hand);
        _game.AddMana(_game.Alice, "W");
        (await _game.CastAsync(_game.Alice, path, bears)).Should().BeFalse();
        bears.Zone.Should().Be(ZoneType.Battlefield);

        // CR 611.3b — the effect ends when the Equipment leaves: the same cast
        // is now legal and resolves.
        var naturalize = _game.Place(_game.Alice, "Naturalize", ZoneType.Hand);
        _game.AddMana(_game.Alice, "1G");
        (await _game.CastAsync(_game.Alice, naturalize, boots)).Should().BeTrue();
        await _game.ResolveAsync();
        boots.Zone.Should().Be(ZoneType.Graveyard);
        _game.Script(_game.Bob).QueueYesNo(false); // Path's "may search"
        (await _game.CastAsync(_game.Alice, path, bears)).Should().BeTrue();
        await _game.ResolveAsync();
        bears.Zone.Should().Be(ZoneType.Exile);
    }
}
