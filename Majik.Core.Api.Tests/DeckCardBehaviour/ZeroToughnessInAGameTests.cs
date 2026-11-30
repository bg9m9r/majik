using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4045 — CR 704.5f: a creature with toughness 0 or less is put into its
/// owner's graveyard. That is not destruction, so indestructible (CR 702.12b)
/// does not keep it and a regeneration shield (CR 701.15) does not replace
/// it. Lethal damage (CR 704.5g) is destruction: indestructible keeps the
/// creature, and a regeneration shield replaces its destruction. Real games, spells cast through the dispatcher. The
/// sweepers' effect on the caster's own creatures is checked here; that they
/// reach every player's creatures is #4005's.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ZeroToughnessInAGameTests
{
    private static readonly string[] Lands =
    [
        "Swamp", "Swamp", "Swamp", "Swamp", "Swamp", "Swamp",
        "Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain",
        "Forest", "Forest",
    ];

    /// <summary>Casts <paramref name="spells"/> in order from Alice's hand
    /// with <paramref name="board"/> on her side, and returns where her
    /// <paramref name="watched"/> was once they resolved. With
    /// <paramref name="activateFirst"/>, its first non-mana ability is
    /// activated before the spells (River Boa's "{G}: Regenerate").</summary>
    private static async Task<(ZoneType Zone, ICard Card)> Play(
        string[] spells, string[] board, string watched, bool activateFirst = false, string[]? bobBoard = null,
        Action<LiveTable>? afterResolve = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: spells, Battlefield: [.. Lands, .. board]),
            new Seat(Battlefield: [.. Lands, .. bobBoard ?? []]));
        var mine = t.In(t.Alice, ZoneType.Battlefield, watched);
        ZoneType? after = null;

        var activation = activateFirst
            ? new Func<GameCommand?>[] { () => new ActivateAbilityCommand(mine.InstanceId,
                ((Permanent)mine).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility).Id) }
            : [];
        var steps = activation
            .Concat(spells.Select(name => (Func<GameCommand?>)(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, name)))))
            .Append(() => { after = mine.Zone; afterResolve?.Invoke(t); return null; })
            .ToArray();
        await t.RunAsync(t.InMain(steps));

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull("the spells resolved and the main phase went on");
        return (after!.Value, mine);
    }

    [Fact]
    public async Task Languish_PutsAnIndestructibleCreatureWithToughnessZero_IntoTheGraveyard_OnBothSides()
    {
        ZoneType? bobs = null;
        var (zone, _) = await Play(["Languish"], ["Hazoret the Fervent"], "Hazoret the Fervent", bobBoard: ["Hazoret the Fervent"],
            afterResolve: t => bobs = new[] { ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile }
                .First(z => t.Bob.Zones.GetZone(z).GetCards().Any(c => c.Name == "Hazoret the Fervent")));

        zone.Should().Be(ZoneType.Graveyard, "a 1/0 creature is put into the graveyard; indestructible does not apply (CR 704.5f)");
        bobs.Should().Be(ZoneType.Graveyard, "Languish gives each creature -4/-4, the opponent's too (#4052)");
    }

    [Fact]
    public async Task Languish_ARegenerationShield_DoesNotSaveACreatureWithToughnessZero()
    {
        var (zone, boa) = await Play(["Languish"], ["River Boa"], "River Boa", activateFirst: true);

        ((Permanent)boa).IsTapped.Should().BeFalse("the shield was not used");
        zone.Should().Be(ZoneType.Graveyard, "regeneration replaces destruction, and toughness 0 is not destruction (CR 701.15)");
    }

    [Fact]
    public async Task LethalDamage_IsReplacedByARegenerationShield()
    {
        var (zone, boa) = await Play(["Pyroclasm"], ["River Boa"], "River Boa", activateFirst: true);

        zone.Should().Be(ZoneType.Battlefield, "2 damage on a 2/1 destroys it, and the shield replaces that (CR 704.5g, 701.15c)");
        ((Permanent)boa).IsTapped.Should().BeTrue("regenerating taps it");
        ((Creature)boa).Damage.Should().Be(0, "regenerating removes its damage");
    }

    [Fact]
    public async Task LethalDamage_DoesNotDestroyAnIndestructibleCreature()
    {
        var (zone, _) = await Play(["Anger of the Gods", "Pyroclasm"], ["Hazoret the Fervent"], "Hazoret the Fervent");

        zone.Should().Be(ZoneType.Battlefield, "5 damage on a 5/4 is lethal damage, which is destruction (CR 704.5g, 702.12b)");
    }
}
