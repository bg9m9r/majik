using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3673 — a source with both unrestricted and restricted mana abilities.
/// Delighted Halfling: "{T}: Add {C}. {T}: Add one mana of any color. Spend
/// this mana only to cast a legendary spell, and that spell can't be
/// countered." Its {C} pays any generic pip (CR 106.4 restricts only the
/// coloured mana), so Underground Mortuary's {G} plus the Halfling's {C} pays
/// Malevolent Rumble's {1}{G}.
/// </summary>
public sealed class RestrictedManaSourcePaymentInAGameTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HalflingsColourlessManaPaysAGenericPip(bool nameTheSources)
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Malevolent Rumble" }, Battlefield: new[] { "Underground Mortuary", "Delighted Halfling" },
                Library: new[] { "Forest", "Forest", "Forest", "Forest" }),
            new Seat());
        var rumble = t.In(t.Alice, ZoneType.Hand, "Malevolent Rumble");
        var mortuary = t.In(t.Alice, ZoneType.Battlefield, "Underground Mortuary");
        var halfling = t.In(t.Alice, ZoneType.Battlefield, "Delighted Halfling");
        if (nameTheSources)
            t.ManaAnswer = _ => new ChooseManaCommand(new[] { mortuary.InstanceId, halfling.InstanceId });
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(rumble.InstanceId);
            return new CastSpellCommand(rumble.InstanceId, Array.Empty<Guid>(), null, null);
        });

        offered.Should().BeTrue();
        rumble.Zone.Should().Be(ZoneType.Graveyard, "Rumble was cast and resolved: " + string.Join("; ", t.Problems));
    }

    [Theory]
    [InlineData("Ragavan, Nimble Pilferer", true)]
    [InlineData("Young Wolf", false)]
    public async Task HalflingsColouredManaPaysOnlyALegendarySpell(string spell, bool legendary)
    {
        // CR 106.4 — the Halfling's coloured mana pays Ragavan's {R} (a
        // legendary spell) and not Young Wolf's {G}.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { spell }, Battlefield: new[] { "Delighted Halfling" },
                Library: new[] { "Forest", "Forest", "Forest", "Forest" }),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var halfling = (Majik.Core.Cards.Permanent)t.In(t.Alice, ZoneType.Battlefield, "Delighted Halfling");
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null);
        });

        sent.Should().BeTrue();
        if (legendary)
        {
            card.Zone.Should().Be(ZoneType.Battlefield, string.Join("; ", t.Problems));
            halfling.IsTapped.Should().BeTrue();
        }
        else
        {
            card.Zone.Should().Be(ZoneType.Hand);
            halfling.IsTapped.Should().BeFalse("a payment that cannot be made taps nothing");
        }
    }}
