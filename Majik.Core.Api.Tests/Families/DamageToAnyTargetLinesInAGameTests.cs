using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of an instant's or sorcery's printed line
/// that is wholly "[This spell] deals N damage to any target." (CR 115.4,
/// 120.3). Every card with a definition that prints the line is cast in a
/// real game at each kind of target: a player loses N life, its caster too;
/// a creature has N damage marked and dies of lethal damage; a planeswalker
/// loses N loyalty; a land or an artifact that is no creature is no target.
/// The spell is the source of the damage. The citation is
/// <c>family:damage-to-any-target(3)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class DamageToAnyTargetLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("damage-to-any-target", Read, NotYet);

    /// <summary>N for "[name] deals N damage to any target." on an instant or sorcery; else null.</summary>
    public static string? Read(CardEntity row, string text) =>
        SpellLines.IsInstantOrSorcery(row)
        && Regex.Match(text, "^" + Regex.Escape(row.Name) + @" deals (\d+) damage to any target\.$", RegexOptions.CultureInvariant)
            is { Success: true } m
            ? m.Groups[1].Value
            : null;

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task EveryDamageToAnyTargetLine_DealsItsDamageToThePlayerCreatureOrPlaneswalkerTargeted(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var n = int.Parse(line.Parameters, CultureInfo.InvariantCulture);

        // A player: the opponent, and the caster.
        foreach (var self in new[] { false, true })
        {
            using var game = new TestGame();
            var card = SpellLines.InHandWithItsMana(game, row);
            var target = self ? game.Alice : game.Bob;
            var damage = game.Record<DamageDealtEvent>();
            (await game.CastAsync(game.Alice, card, target)).Should().BeTrue($"{name} is cast at a player ({CardImplementation.RefusalOf(card)?.Reason})");
            await game.ResolveAsync();
            var dealt = damage.Should().ContainSingle($"{name} deals damage once").Subject;
            dealt.SourceCard.Should().BeSameAs(card, "the spell is the source of the damage (CR 608.2h)");
            dealt.TargetPlayer.Should().Be(target);
            dealt.Amount.Should().Be(n);
            dealt.DamageType.Should().Be(DamageType.Spell);
            target.LifeTotal.Should().Be(20 - n, $"{n} damage to a player makes that player lose {n} life (CR 120.3a)");
            (self ? game.Bob : game.Alice).LifeTotal.Should().Be(20);
            SpellLines.HasResolved(game, card, row);
        }

        // A creature: damage is marked on it (CR 120.3e); lethal damage destroys it (CR 704.5g).
        foreach (var creature in new[] { "Wall of Stone", "Grizzly Bears" })
        {
            using var game = new TestGame();
            var card = SpellLines.InHandWithItsMana(game, row);
            var target = (Permanent)game.Place(game.Bob, creature);
            var bystander = (Permanent)game.Place(game.Bob, "Hill Giant");
            var damage = game.Record<DamageDealtEvent>();
            (await game.CastAsync(game.Alice, card, target)).Should().BeTrue($"{name} is cast at a creature");
            await game.ResolveAsync();
            damage.Should().ContainSingle().Which.Should().Match<DamageDealtEvent>(d => ReferenceEquals(d.TargetCard, target) && d.Amount == n);
            if (n >= target.GetEffectiveToughness())
                target.Zone.Should().Be(ZoneType.Graveyard, $"{n} damage is lethal to {creature} (CR 704.5g)");
            else
            {
                target.Zone.Should().Be(ZoneType.Battlefield);
                target.MarkedDamage.Should().Be(n, $"{n} damage is marked on {creature} (CR 120.3e)");
            }
            bystander.MarkedDamage.Should().Be(0, "only the target is dealt damage");
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));
        }

        // A planeswalker: that many loyalty counters are removed (CR 120.3c).
        using (var game = new TestGame())
        {
            var card = SpellLines.InHandWithItsMana(game, row);
            var walker = (Permanent)await game.EnterAsync(game.Bob, "Karn Liberated");
            var loyalty = walker.GetEffectiveLoyalty()!.Value;
            loyalty.Should().Be(6);
            (await game.CastAsync(game.Alice, card, walker)).Should().BeTrue($"{name} is cast at a planeswalker");
            await game.ResolveAsync();
            if (n >= loyalty) walker.Zone.Should().Be(ZoneType.Graveyard, "a planeswalker with no loyalty is put into the graveyard (CR 704.5i)");
            else walker.GetEffectiveLoyalty().Should().Be(loyalty - n, $"{n} damage removes {n} loyalty counters (CR 120.3c)");
            game.Bob.LifeTotal.Should().Be(20);
        }

        // "Any target" is a creature, player, planeswalker or battle (CR 115.4): nothing else.
        foreach (var other in new[] { "Forest", "Lotus Petal" })
        {
            using var game = new TestGame();
            var card = SpellLines.InHandWithItsMana(game, row);
            var target = (Permanent)game.Place(game.Bob, other);
            SpellLines.WasRefused(game, card, await game.CastAsync(game.Alice, card, target), $"{other} is not a target for {name} (CR 115.4)");
            target.Zone.Should().Be(ZoneType.Battlefield);
        }
    }
}
