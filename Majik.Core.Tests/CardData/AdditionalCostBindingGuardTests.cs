using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4014 — CR 601.2b, 601.2f-h. A card whose text says "As an additional cost
/// to cast this spell, …" is cast with that cost, through the binder path a
/// game uses (<c>ScryfallCardFactory.LookupSpellDefinitionWithSource</c>, the
/// resolver <c>GameFacade</c> wires). The inventory is read from the card data:
/// every implemented card with the sentence, instant, sorcery or permanent.
/// </summary>
public sealed class AdditionalCostBindingGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>Optional costs ("you may …") are chosen with the cast, not
    /// carried by the definition. Shrink-only, with the item that tracks
    /// whether the option is offered in a real game.</summary>
    private static readonly Dictionary<string, string> Optional = new(StringComparer.Ordinal)
    {
        ["March of Otherworldly Light"] = "#4057: optional cost; template-bound, the option is not on the definition",
        ["March of Reckless Joy"] = "#4057: optional cost; the factory takes it as a cast option",
        ["March of Wretched Sorrow"] = "#4057: optional cost; template-bound, the option is not on the definition",
        ["Voltage Surge"] = "#4057: optional cost; template-bound, the option is not on the definition",
    };

    public static IEnumerable<object[]> Inventory() =>
        Repo.Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(e => AdditionalCostSentence.Find(e.OracleText) is not null)
            .Select(e => e.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => new object[] { n });

    [Fact]
    public void TheInventory_CoversSpellsAndPermanents()
    {
        var names = Inventory().Select(r => (string)r[0]).ToList();
        names.Should().HaveCountGreaterThan(30);
        names.Should().Contain(new[] { "Village Rites", "Bone Splinters", "Toxic Deluge", "Thrill of Possibility", "Abhorrent Oculus", "Silvergill Adept" });
        Optional.Keys.Should().BeSubsetOf(names, "the optional list is shrink-only");
    }

    [Theory]
    [MemberData(nameof(Inventory))]
    public void EveryCardWithThePrintedSentence_IsCastWithItsAdditionalCost(string name)
    {
        var entity = Repo.GetByName(name)!;
        var clause = AdditionalCostSentence.Find(entity.OracleText)!;
        var factory = new ScryfallCardFactory(Repo);
        var caster = new Player("Alice", 20);
        var (definition, source) = factory.LookupSpellDefinitionWithSource(name, caster, _ => null!, card: factory.Create(name, caster));

        if (AdditionalCostSentence.IsOptional(clause))
        {
            Optional.Should().ContainKey(name, $"'{clause}' is optional; list it with its item");
            return;
        }
        Optional.Should().NotContainKey(name);

        definition.Should().NotBeNull($"{name} is cast through a definition that carries '{clause}' (got {source})");
        definition!.AdditionalCostsOrEmpty.Should().NotBeEmpty($"{name}'s '{clause}' reaches the cast ({source})");
        definition.AdditionalCostsOrEmpty.Should().NotContain(c => c is UnmodelledAdditionalCost,
            $"{name}'s '{clause}' is modelled");

        // A definition built from text carries exactly the parsed cost; a card's
        // own factory or bespoke template may model it with its own class.
        if (AdditionalCostSentence.Parse(clause, null) is { } parsed
            && source is ScryfallCardFactory.SpellDefinitionSource.PermanentAdditionalCost)
        {
            definition.AdditionalCostsOrEmpty.Select(c => c.GetType()).Should().Equal(parsed.Select(c => c.GetType()));
        }
    }

    [Theory]
    [InlineData("sacrifice a creature", typeof(SacrificeACreatureAdditionalCost))]
    [InlineData("Sacrifice an artifact", typeof(SacrificeAnArtifactAdditionalCost))]
    [InlineData("sacrifice a land", typeof(SacrificeALandAdditionalCost))]
    [InlineData("sacrifice a Goblin", typeof(SacrificeAGoblinAdditionalCost))]
    [InlineData("sacrifice an artifact or creature", typeof(SacrificeAnArtifactOrCreatureAdditionalCost))]
    [InlineData("sacrifice a creature or discard a card", typeof(SacrificeCreatureOrDiscardCardAdditionalCost))]
    [InlineData("sacrifice an artifact or discard a card", typeof(SacrificeAnArtifactOrDiscardCardAdditionalCost))]
    [InlineData("sacrifice a creature or pay {3}{B}", typeof(SacrificeCreatureOrPayManaAdditionalCost))]
    [InlineData("discard a card", typeof(DiscardACardAdditionalCost))]
    [InlineData("discard a creature card", typeof(DiscardACreatureCardAdditionalCost))]
    [InlineData("discard two cards", typeof(DiscardCardsAdditionalCost))]
    [InlineData("discard X cards", typeof(DiscardXCardsAdditionalCost))]
    [InlineData("discard a card or pay 3 life", typeof(DiscardACardOrPayLifeAdditionalCost))]
    [InlineData("discard a card or pay {5}", typeof(DiscardACardOrPayManaAdditionalCost))]
    [InlineData("pay X life", typeof(PayXLifeAdditionalCost))]
    [InlineData("exile six cards from your graveyard", typeof(ExileCardsFromGraveyardAdditionalCost))]
    [InlineData("reveal a Merfolk card from your hand or pay {3}", typeof(RevealCardOrPayManaAdditionalCost))]
    [InlineData("return a permanent you control to its owner's hand", typeof(ReturnAPermanentAdditionalCost))]
    public void TheSentence_ParsesIntoItsCost(string clause, Type expected)
    {
        var costs = AdditionalCostSentence.Parse(clause, null);
        costs.Should().NotBeNull().And.ContainSingle().Which.Should().BeOfType(expected);
    }

    [Theory]
    [InlineData("discard a card or pay 4 life")] // the class pays exactly 3
    [InlineData("discard a card or pay {4}")] // the class pays exactly {5}
    [InlineData("tap an untapped creature you control")]
    [InlineData("reveal a Snorlax card from your hand or pay {3}")] // no such subtype value
    public void UnmodelledWording_ParsesToNothing(string clause) =>
        AdditionalCostSentence.Parse(clause, null).Should().BeNull();

    // A spell template matches the text after the sentence is stripped; a cost
    // it cannot carry leaves the card unbound rather than free (CR 601.2g).
    [Fact]
    public void ATemplateBoundSpell_WithAnUnmodelledCost_IsNotBound()
    {
        var caster = new Player("Alice", 20);
        var modelled = OracleSpellBinder.Bind(new CardEntity
        {
            Name = "Test Rites", ManaCost = "{B}", TypeLine = "Instant",
            OracleText = "As an additional cost to cast this spell, discard a card.\nDraw two cards.",
        }, caster, raw => raw, null);
        var unmodelled = OracleSpellBinder.Bind(new CardEntity
        {
            Name = "Test Rites", ManaCost = "{B}", TypeLine = "Instant",
            OracleText = "As an additional cost to cast this spell, tap an untapped creature you control.\nDraw two cards.",
        }, caster, raw => raw, null);

        modelled.Should().NotBeNull();
        modelled!.AdditionalCostsOrEmpty.Should().ContainSingle().Which.Should().BeOfType<DiscardACardAdditionalCost>();
        unmodelled.Should().BeNull("the cost would be dropped, so the template does not bind the card");
    }

    // CR 601.2a — the spell is on the stack when costs are paid, so a cost read
    // from the hand does not count the spell itself.
    [Fact]
    public void AHandCost_DoesNotCountTheSpellBeingCast()
    {
        var caster = new Player("Alice", 20);
        var spell = new Instant("Thrill of Possibility", "{1}{R}");
        spell.SetOwner(caster);
        caster.Zones.Hand.AddCard(spell);
        spell.SetZone(ZoneType.Hand);

        new DiscardACardAdditionalCost().CanPayToCast(caster, spell).Should().BeFalse("only the spell is in hand");
        new DiscardACardAdditionalCost().CanPay(caster).Should().BeTrue("without the spell named, the hand has a card");

        var adept = new Creature("Silvergill Adept", "{1}{U}", 2, 1, subtypes: new[] { CardSubtype.Merfolk });
        adept.SetOwner(caster);
        caster.Zones.Hand.AddCard(adept);
        adept.SetZone(ZoneType.Hand);
        new RevealCardOrPayManaAdditionalCost(CardSubtype.Merfolk, Majik.Core.ValueObjects.ManaCost.Parse("{3}"))
            .CanPayToCast(caster, adept).Should().BeFalse("it cannot reveal itself");
        new DiscardCardsAdditionalCost(2).CanPayToCast(caster, spell).Should().BeFalse("one other card is not two");
    }
}
