using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Targeting;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4191 guard, over every Aura in the card pool: what the engine reads of
/// its printed Enchant line (<see cref="AuraEnchant.Spec"/>). An Aura whose
/// line is read is cast with one target, what the line says (CR 303.4a); one
/// whose line is not read has no cast definition and stays refused. The
/// wordings not read are listed, and the list only shrinks (#4895).
/// </summary>
[Trait("Category", "Guard")]
public class AuraEnchantGuardTests
{
    private static readonly EmbeddedCardRepository Repo = EmbeddedCardRepository.Shared;

    private static IReadOnlyList<CardEntity> Auras(bool implementedOnly) =>
        Repo.Search(q: null, implementedOnly: implementedOnly, limit: 100_000, types: new[] { "Enchantment" })
            .Where(e => TypeLineParser.Parse(e.TypeLine).Subtypes.Contains(Majik.Core.Cards.Types.CardSubtype.Aura))
            .ToList();

    /// <summary>Enchant wordings the engine does not read as a target of an
    /// Aura spell. Shrink-only; each is #4895 unless it names its own item.</summary>
    private static readonly HashSet<string> NotRead = new(StringComparer.Ordinal)
    {
        // #4207 — a player is not a permanent (CR 303.4a).
        "player", "opponent",
        // A card in a graveyard (Animate Dead's kind).
        "creature card in a graveyard", "instant card in a graveyard",
        // A restriction with unread words. (#4908: a subtype named as an
        // alternative and two card types side by side are read.)
        "creature with another Aura attached to it", "noncommander creature", "modified creature",
        "snow land you control",
    };

    [Fact]
    public void EveryAuraInThePool_HasAnEnchantLineTheEngineReads_OrAListedWording()
    {
        var auras = Auras(implementedOnly: false);
        auras.Count.Should().BeGreaterThan(1000);
        var unread = new SortedSet<string>(StringComparer.Ordinal);
        var read = 0;
        foreach (var e in auras)
        {
            var clause = AuraEnchant.Clause(e.OracleText);
            if (clause is null) continue; // no enchant line: a card that only becomes an Aura (a back face, a Role)
            var spec = AuraEnchant.Spec(e.OracleText);
            if (spec is null) { unread.Add(clause); continue; }
            read++;
            spec.Description.Should().Be($"target {clause}");
            spec.Min.Should().Be(1);
            spec.Max.Should().Be(1);
            TargetCandidateService.UnreadRestriction(spec.Description).Should().BeNull($"{e.Name}: every word of \"{clause}\" restricts the target");
            var definition = AuraEnchant.Definition(e.OracleText);
            definition!.TargetRequests.Should().ContainSingle().Which.Spec.Filter.Should().Be(spec.Filter);
        }

        unread.Except(NotRead).Should().BeEmpty(string.Join(" | ", unread.Except(NotRead)));
        unread.Except(NotRead).Should().BeEmpty("a wording the engine does not read is listed, and its Auras are refused");
        NotRead.Except(unread).Should().BeEmpty("a wording now read leaves the list (shrink-only): " + string.Join(" | ", NotRead.Except(unread)));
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
    [InlineData("Enchant creature with another Aura attached to it")]
    [InlineData("Enchant snow land you control")]
    [InlineData("Enchant player")]
    [InlineData("Enchant creature card in a graveyard")]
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
    [InlineData("Enchant creature with a +1/+1 counter on it\nEnchanted creature gets +1/+1.", "creature with a +1/+1 counter on it")]
    [InlineData("Enchant land (Target a land as you cast this. This card enters attached to that land.)\nEnchanted land is an Island.", "land")]
    [InlineData("Flash\nEnchant creature you control\nEnchanted creature has hexproof.", "creature you control")]
    [InlineData("Enchant Forest\nAs this Aura enters, choose a color.", "Forest")]
    [InlineData("Whenever a creature dies, draw a card.", null)]
    public void Clause_IsThePrintedEnchantLine_WithoutReminderText(string text, string? expected) =>
        AuraEnchant.Clause(text).Should().Be(expected);
}
