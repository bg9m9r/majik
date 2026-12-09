using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4131 review B2 — every implemented land that prints "this land becomes an
/// N/M … creature" (from the card data) is animated in a real game with the
/// deck-built card: it stays on the battlefield as an N/M creature. The set
/// P/T belongs to layer 7b (CR 613.4b) whatever layer grants the creature type,
/// so a land that is not yet a creature row is not seeded 0/0 and put into the
/// graveyard by CR 704.5f (Blinkmoth Nexus was, once built by its definition).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class AnimatedLandsInAGameTests
{
    private static readonly EmbeddedCardRepository Repo = new();
    private static readonly Regex Becomes = new(@"becomes? an? (?<p>\d+)/(?<t>\d+)", RegexOptions.IgnoreCase);

    /// <summary>Animated lands not checked here, with the reason. Shrink-only.</summary>
    private static readonly Dictionary<string, string> NotHere = new(StringComparer.Ordinal)
    {
        ["Ba Sing Se"] = "earthbend animates another target land; earthbend has its own tests",
    };

    public static TheoryData<string, int, int> AnimatedLands()
    {
        var d = new TheoryData<string, int, int>();
        foreach (var name in Majik.Core.CardData.ImplementedCardNames.All.OrderBy(n => n, StringComparer.Ordinal))
        {
            var e = Repo.GetByName(name);
            if (e is null || !e.TypeLine.Contains("Land", StringComparison.Ordinal) || NotHere.ContainsKey(name)) continue;
            var m = Becomes.Match(e.OracleText ?? "");
            if (!m.Success) continue;
            var counters = (e.OracleText ?? "").Contains("Put two +1/+1 counters on this land", StringComparison.Ordinal) ? 2 : 0;
            d.Add(name, int.Parse(m.Groups["p"].Value) + counters, int.Parse(m.Groups["t"].Value) + counters);
        }
        return d;
    }

    [Fact]
    public void TheGuard_CoversTheClass() => AnimatedLands().Count.Should().BeGreaterThanOrEqualTo(40);

    private static readonly string[] Mana =
    [
        "Plains", "Plains", "Island", "Island", "Swamp", "Swamp", "Mountain", "Mountain", "Forest", "Forest",
        "Wastes", "Wastes", "Wastes", "Wastes", "Snow-Covered Plains", "Snow-Covered Plains", "Snow-Covered Plains",
    ];

    [Theory]
    [MemberData(nameof(AnimatedLands))]
    public async Task AnAnimatedLand_IsACreatureWithItsPrintedPowerAndToughness(string land, int power, int toughness)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [land, .. Mana], Graveyard: ["Wastes"]), new Seat());
        var perm = t.In(t.Alice, ZoneType.Battlefield, land);
        var animate = perm.Abilities.OfType<ActivatedAbility>()
            .First(a => a.TargetRequests.Count == 0
                && a.Effects.Any(e => (e.Description ?? "").Contains("creature", StringComparison.OrdinalIgnoreCase)));
        var sent = false;
        var resolved = false;
        ZoneType zone = ZoneType.Library;
        Majik.Core.Effects.PermanentCharacteristics? chars = null;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || resolved) return null;
            if (sent)
            {
                // Read while "until end of turn" lasts (the run ends after cleanup).
                resolved = true;
                zone = perm.Zone;
                if (zone == ZoneType.Battlefield) chars = t.Facade.ContinuousEffects.Compute((Permanent)perm);
                return null;
            }
            var offer = p.LegalActions?.ActivatableAbilities
                .FirstOrDefault(a => a.PermanentInstanceId == perm.InstanceId && a.AbilityId == animate.Id);
            if (offer is null) return null;
            sent = true;
            return new ActivateAbilityCommand(perm.InstanceId, animate.Id);
        });
        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue($"{land}'s animation is offered with mana for it");
        resolved.Should().BeTrue();
        zone.Should().Be(ZoneType.Battlefield, $"{land} is a {power}/{toughness}, not a 0/0 put into the graveyard (CR 704.5f)");
        chars!.Types.Should().Contain(CardType.Creature);
        chars.Types.Should().Contain(CardType.Land, "it is still a land");
        var pt = chars as Majik.Core.Effects.CreatureCharacteristics;
        pt.Should().NotBeNull();
        (pt!.Power, pt.Toughness).Should().Be((power, toughness));
    }
}
