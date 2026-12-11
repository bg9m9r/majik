using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Targeting;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4191 guard, over every Aura in the card pool: what the engine reads of
/// its printed Enchant line (<see cref="AuraEnchant.Spec"/>). An Aura whose
/// line is read is cast with one target, what the line says (CR 303.4a); one
/// whose line is not read has no cast definition and stays refused.
/// </summary>
[Trait("Category", "Guard")]
public class AuraEnchantGuardTests
{
    private static readonly EmbeddedCardRepository Repo = EmbeddedCardRepository.Shared;

    private static IReadOnlyList<CardEntity> Auras(bool implementedOnly) =>
        Repo.Search(q: null, implementedOnly: implementedOnly, limit: 100_000, types: new[] { "Enchantment" })
            .Where(e => TypeLineParser.Parse(e.TypeLine).Subtypes.Contains(Majik.Core.Cards.Types.CardSubtype.Aura))
            .ToList();

    [Fact]
    public void EveryAuraInThePool_HasAnEnchantLineTheEngineReads()
    {
        var auras = Auras(implementedOnly: false);
        auras.Count.Should().BeGreaterThan(1000);
        var read = 0;
        foreach (var e in auras)
        {
            var clause = AuraEnchant.Clause(e.OracleText);
            if (clause is null) continue; // no enchant line: a card that only becomes an Aura (a back face, a Role)
            var spec = AuraEnchant.Spec(e.OracleText);
            spec.Should().NotBeNull($"{e.Name} must read its full enchant clause: {clause}");
            read++;
            spec!.Description.Should().Be($"target {clause}");
            spec.Min.Should().Be(1);
            spec.Max.Should().Be(1);
            TargetCandidateService.UnreadRestriction(spec.Description).Should().BeNull($"{e.Name}: every word of \"{clause}\" restricts the target");
            var definition = AuraEnchant.Definition(e.OracleText);
            definition!.TargetRequests.Should().ContainSingle().Which.Spec.Filter.Should().Be(spec.Filter);
        }

        read.Should().BeGreaterThan(1100, "the common wordings are read");
    }

    /// <summary>Every proved (playable) Aura is implemented, is cast with its
    /// enchant target and is judged by the state-based action.</summary>
    [Fact]
    public void EveryProvedAura_IsImplemented_AndHasACastDefinition()
    {
        var implemented = Auras(implementedOnly: true).ToDictionary(e => e.Name, StringComparer.Ordinal);
        foreach (var name in UnimplementedCards.ProvedAuras)
        {
            implemented.Should().ContainKey(name);
            AuraEnchant.Definition(implemented[name].OracleText).Should().NotBeNull($"{name} is cast with a target (CR 303.4a)");
            AuraEnchant.SpecOf(name).Should().NotBeNull();
            CardImplementation.IsPlayable(name, out _).Should().BeTrue($"{name} is on no other refusal list");
        }
    }

    /// <summary>An Aura not on the proved list is refused, whatever the
    /// binders pick up of its text (owner decision, 2026-12-07; #4895).</summary>
    [Fact]
    public void EveryOtherAura_IsRefused()
    {
        var game = new Majik.TestSupport.TestGame();
        var refused = 0;
        // The whole pool, not only the Auras with a factory: an Aura the
        // binders build from its text is cast with a target too.
        foreach (var e in Auras(implementedOnly: false).Where(e => !UnimplementedCards.ProvedAuras.Contains(e.Name)))
        {
            var card = game.Game.CreateCard(game.Alice, e.Name);
            // A double-faced card is built as its front face, which may be a creature.
            if (!card.HasSubtype(Majik.Core.Cards.Types.CardSubtype.Aura)) continue;
            CardImplementation.IsPlayable(card, out var reason).Should().BeFalse($"{e.Name} is not proved");
            reason.Should().NotBeNullOrEmpty();
            refused++;
        }
        refused.Should().BeGreaterThan(1200);
    }

    /// <summary>A wording is read whole or not at all: what the reader takes
    /// only part of gives no spec, so the Aura has no cast definition.</summary>
    [Theory]
    [InlineData("Enchant enchanted creature")]
    public void AWordingNotReadWhole_GivesNoSpec_AndNoCastDefinition(string line)
    {
        AuraEnchant.Spec(line).Should().BeNull();
        AuraEnchant.Definition(line).Should().BeNull();
    }

    [Fact]
    public void EnchantWithACounter_ChecksItsKindAndItsContinuedPresence_CR303_4c()
    {
        const string oracle = "Enchant creature with a +1/+1 counter on it";
        var target = AuraEnchant.Definition(oracle)!.TargetRequests.Single().Spec;
        var game = new Majik.TestSupport.TestGame();
        var creature = game.Place(game.Alice, new Majik.Core.Cards.Creature("Probe", "1", 2, 2));
        var counter = Majik.Core.Counters.CounterType.PlusOnePlusOne;
        creature.Counters.Add(Majik.Core.Counters.CounterType.MinusOneMinusOne, 1);
        bool CanEnchant() => TargetCandidateService.MatchesPhrase(creature, target.Description, game.Alice);
        CanEnchant().Should().BeFalse();
        creature.Counters.Add(counter, 1);
        CanEnchant().Should().BeTrue();
        creature.Counters.Remove(counter, 1);
        CanEnchant().Should().BeFalse();
    }

    [Theory]
    [InlineData("Enchant creature\nEnchanted creature gets +1/+1.", "creature")]
    [InlineData("Enchant land (Target a land as you cast this. This card enters attached to that land.)\nEnchanted land is an Island.", "land")]
    [InlineData("Flash\nEnchant creature you control\nEnchanted creature has hexproof.", "creature you control")]
    [InlineData("Enchant Forest\nAs this Aura enters, choose a color.", "Forest")]
    [InlineData("Whenever a creature dies, draw a card.", null)]
    public void Clause_IsThePrintedEnchantLine_WithoutReminderText(string text, string? expected) =>
        AuraEnchant.Clause(text).Should().Be(expected);
}
