using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of printed lines that are wholly
/// "{T}: Add {X} or {Y}. This [land|artifact] deals 1 damage to you." (the
/// pain lands and the Talismans): a mana ability whose resolution also has its
/// source deal damage to its controller (CR 605.1a, 120.3). Every card with a
/// definition that prints the line is played in a real game once for each
/// colour: it adds exactly that mana, it is the source of 1 damage to its
/// controller and to nobody else, and nothing uses the stack. The card's
/// painless "{T}: Add {C}." is the tap-for-mana family's line. The citation
/// is <c>family:tap-for-mana-and-damage(R or W;1)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class PainManaLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("tap-for-mana-and-damage", (_, text) => Read(text), NotYet);

    private static readonly Regex Shape = new(
        @"^\{T\}: Add \{([WUBRG])\} or \{([WUBRG])\}\. This (?:land|artifact) deals 1 damage to you\.$", RegexOptions.CultureInvariant);

    /// <summary>"R or W;1" for the line; null for any other line.</summary>
    public static string? Read(string text) =>
        Shape.Match(text) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? $"{m.Groups[1].Value} or {m.Groups[2].Value};1"
            : null;

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryPainManaLine_AddsOneOfItsColours_AndDealsItsControllerOneDamage(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        foreach (var colour in line.Parameters.Split(';')[0].Split(" or "))
        {
            using var game = new TestGame();
            var card = (Permanent)game.Place(game.Alice, name);
            var mana = ManaCost.Parse(colour);
            var ability = card.Abilities.OfType<ManaAbility>().Where(a => a.ManaGenerated == mana)
                .Should().ContainSingle($"{name} adds {{{colour}}} one way").Subject;
            var damage = game.Record<DamageDealtEvent>();

            await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, ability));

            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(mana), $"{name} adds exactly {{{colour}}} (CR 605.1a)");
            card.IsTapped.Should().BeTrue("{T} is the cost (CR 107.5)");
            var dealt = damage.Should().ContainSingle($"{name} deals damage once").Subject;
            dealt.SourceCard.Should().BeSameAs(card, $"{name} itself is the source of the damage (CR 120.3)");
            dealt.TargetPlayer.Should().Be(game.Alice, "the damage is dealt to its controller");
            dealt.Amount.Should().Be(1);
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((19, 20), "damage dealt to a player makes that player lose that much life (CR 120.3a)");
            game.Services.Stack.GetAll().Should().BeEmpty("a mana ability does not use the stack, whatever else it does (CR 605.1a, 605.3b)");
            card.Zone.Should().Be(ZoneType.Battlefield);

            // Tapped, it adds no more mana and deals no more damage (CR 602.5b).
            foreach (var again in card.Abilities.OfType<IManaAbility>().ToList())
                await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, again));
            game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(mana));
            game.Alice.LifeTotal.Should().Be(19);
        }

        // The card's other mana, if it prints any, deals no damage.
        using (var game = new TestGame())
        {
            var card = (Permanent)game.Place(game.Alice, name);
            var printed = line.Parameters.Split(';')[0].Split(" or ").Select(ManaCost.Parse).ToList();
            var painless = card.Abilities.OfType<ManaAbility>().FirstOrDefault(a => !printed.Contains(a.ManaGenerated));
            if (painless is not null)
            {
                await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(card, painless));
                game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(painless.ManaGenerated));
                game.Alice.LifeTotal.Should().Be(20, $"only the coloured mana of {name} costs its controller damage");
            }
        }
    }
}
