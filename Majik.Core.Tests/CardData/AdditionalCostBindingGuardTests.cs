using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.CardData.SpellTemplates;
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
[Trait("Category", "Guard")]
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
        // #4156 — a card the engine refuses (not implemented in full) is not
        // in the implemented inventory; its optional-cost entry stays with its item.
        Optional.Keys.Where(n => CardImplementation.IsImplementedInFull(n, out _))
            .Should().BeSubsetOf(names, "the optional list is shrink-only");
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

        if (UnchargedAdditionalCosts.Cards.ContainsKey(name))
        {
            // Not charged yet (#4147): cast as before, without the cost.
            (definition?.AdditionalCostsOrEmpty ?? Array.Empty<IAdditionalCost>()).Should().BeEmpty();
            return;
        }

        definition.Should().NotBeNull($"{name} is cast through a definition that carries '{clause}' (got {source})");
        definition!.AdditionalCostsOrEmpty.Should().NotBeEmpty($"{name}'s '{clause}' reaches the cast ({source})");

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
    [InlineData("sacrifice a permanent", typeof(SacrificePermanentsAdditionalCost))]
    [InlineData("sacrifice a nonland permanent", typeof(SacrificePermanentsAdditionalCost))]
    [InlineData("sacrifice a creature or enchantment", typeof(SacrificePermanentsAdditionalCost))]
    [InlineData("sacrifice two creatures", typeof(SacrificePermanentsAdditionalCost))]
    [InlineData("exile a creature card from your graveyard", typeof(ExileGraveyardCardsAdditionalCost))]
    [InlineData("exile three creature cards from your graveyard", typeof(ExileGraveyardCardsAdditionalCost))]
    [InlineData("return a land you control to its owner's hand", typeof(ReturnPermanentYouControlAdditionalCost))]
    [InlineData("reveal a creature card from your hand", typeof(RevealACardAdditionalCost))]
    [InlineData("discard a land card", typeof(DiscardTypedCardAdditionalCost))]
    [InlineData("put a -1/-1 counter on a creature you control", typeof(MinusCounterOnCreatureAdditionalCost))]
    [InlineData("tap an untapped creature you control", typeof(TapUntappedPermanentsAdditionalCost))]
    [InlineData("tap three untapped white creatures you control", typeof(TapWhiteCreaturesAdditionalCost))]
    [InlineData("pay 5 life or pay {2}", typeof(OneOfAdditionalCost))]
    [InlineData("discard a card or pay {2}", typeof(OneOfAdditionalCost))]
    [InlineData("behold an Elf or pay {2}", typeof(OneOfAdditionalCost))]
    [InlineData("sacrifice a creature or enchantment or pay {2}", typeof(OneOfAdditionalCost))]
    [InlineData("pay {4} or sacrifice an artifact or creature", typeof(OneOfAdditionalCost))]
    [InlineData("sacrifice a creature, discard a card, or pay 4 life", typeof(OneOfAdditionalCost))]
    public void TheSentence_ParsesIntoItsCost(string clause, Type expected)
    {
        var costs = AdditionalCostSentence.Parse(clause, null);
        costs.Should().NotBeNull().And.ContainSingle().Which.Should().BeOfType(expected);
    }

    [Theory]
    [InlineData("waterbend {5}")]
    [InlineData("blight 1 or pay {3}")] // one option is not modelled
    [InlineData("sacrifice X lands")]
    [InlineData("behold a Kithkin and exile it")]
    [InlineData("reveal a Snorlax card from your hand or pay {3}")] // no such subtype value
    public void UnmodelledWording_ParsesToNothing(string clause) =>
        AdditionalCostSentence.Parse(clause, null).Should().BeNull();

    [Fact]
    public void OneOf_ReadsEachOption_AndAnd_ReadsBothCosts()
    {
        var oneOf = (OneOfAdditionalCost)AdditionalCostSentence.Parse("sacrifice a creature or enchantment or pay {2}", null)!.Single();
        oneOf.Options.Should().ContainSingle().Which.Should().BeOfType<SacrificePermanentsAdditionalCost>();
        oneOf.ManaOption.Should().Be(Majik.Core.ValueObjects.ManaCost.Parse("{2}"));

        var three = (OneOfAdditionalCost)AdditionalCostSentence.Parse("sacrifice a creature, discard a card, or pay 4 life", null)!.Single();
        three.Options.Select(o => o.GetType()).Should().Equal(
            typeof(SacrificeACreatureAdditionalCost), typeof(DiscardACardAdditionalCost), typeof(PayLifeAdditionalCost));
        three.ManaOption.Should().BeNull();

        AdditionalCostSentence.Parse("discard a card and sacrifice a creature", null)!.Select(c => c.GetType())
            .Should().Equal(typeof(DiscardACardAdditionalCost), typeof(SacrificeACreatureAdditionalCost));
    }

    // CR 601.2f — an "or pay {N}" cost paid with mana adds it to the total
    // cost, which lands pay; only when the other option cannot be paid.
    [Fact]
    public void AnOrPayManaCost_AddsItsManaToTheTotal_OnlyWhenTheOtherOptionCannotBePaid()
    {
        var caster = new Player("Alice", 20);
        var adept = new Creature("Silvergill Adept", "{1}{U}", 2, 1, subtypes: new[] { CardSubtype.Merfolk });
        adept.SetOwner(caster);
        caster.Zones.Hand.AddCard(adept);
        adept.SetZone(ZoneType.Hand);
        var reveal = new RevealCardOrPayManaAdditionalCost(CardSubtype.Merfolk, Majik.Core.ValueObjects.ManaCost.Parse("{3}"));

        reveal.CanPayToCast(caster, adept).Should().BeTrue("the {3} joins the total cost");
        reveal.ManaAddedToTotal(caster, adept).Should().Be(Majik.Core.ValueObjects.ManaCost.Parse("{3}"));
        CostReduction.TotalCost(adept, caster, new[] { caster }, alternative: null, new IAdditionalCost[] { reveal })
            .Should().Be(Majik.Core.ValueObjects.ManaCost.Parse("{4}{U}"));

        var other = new Creature("Merrow Reejerey", "{4}{U}", 2, 2, subtypes: new[] { CardSubtype.Merfolk });
        other.SetOwner(caster);
        caster.Zones.Hand.AddCard(other);
        other.SetZone(ZoneType.Hand);
        reveal.ManaAddedToTotal(caster, adept).Should().BeNull("a Merfolk to reveal pays it");
    }

    // #4147 — every required sentence in the card pool is charged or listed;
    // the list only shrinks.
    [Fact]
    public void EveryRequiredSentence_IsChargedOrListed_AndTheListOnlyShrinks()
    {
        var withSentence = Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(e => AdditionalCostSentence.Find(e.OracleText) is not null)
            .Where(e => !RefreshedCards.IsRefused(e))
            .GroupBy(e => e.Name, StringComparer.Ordinal).Select(g => g.First())
            .ToList();
        var optional = withSentence.Where(e => AdditionalCostSentence.IsOptional(AdditionalCostSentence.Find(e.OracleText)!)).ToList();
        var uncharged = withSentence.Where(e => PrintedAdditionalCost.IsUncharged(e.OracleText)).Select(e => e.Name).ToList();
        var charged = withSentence.Count(e => PrintedAdditionalCost.IsModelled(e.OracleText));

        uncharged.Should().BeEquivalentTo(UnchargedAdditionalCosts.Cards.Keys,
            "a card with an unmodelled sentence is listed, and a listed card leaves when its wording is modelled");
        UnchargedAdditionalCosts.Cards.Should().HaveCount(UnchargedCount, "lower the count when a card leaves (shrink-only)");
        (charged + optional.Count + uncharged.Count).Should().Be(withSentence.Count);
        foreach (var (name, u) in UnchargedAdditionalCosts.Cards)
            AdditionalCostSentence.Find(Repo.GetByName(name)!.OracleText).Should().Be(u.Wording, $"{name}'s listed wording is its printed one");
    }

    private const int UnchargedCount = 27;

    // #4147 — nothing becomes uncastable without the owner: a listed permanent
    // casts as before, with no definition of its own (no cost charged), and a
    // permanent whose cost is modelled casts with it.
    [Fact]
    public void AListedPermanent_CastsAsBefore_WithoutItsCost()
    {
        var factory = new ScryfallCardFactory(Repo);
        var caster = new Player("Alice", 20);
        var permanents = UnchargedAdditionalCosts.Cards.Keys
            .Select(n => Repo.GetByName(n)!)
            .Where(e => !e.TypeLine!.Contains("Instant", StringComparison.Ordinal) && !e.TypeLine.Contains("Sorcery", StringComparison.Ordinal))
            .ToList();
        permanents.Should().NotBeEmpty();
        foreach (var e in permanents)
        {
            var (definition, source) = factory.LookupSpellDefinitionWithSource(e.Name, caster, _ => null!, card: factory.Create(e.Name, caster));
            (definition?.AdditionalCostsOrEmpty ?? Array.Empty<IAdditionalCost>()).Should().BeEmpty($"{e.Name} casts as before ({source})");
        }
        var (oculus, _) = factory.LookupSpellDefinitionWithSource("Abhorrent Oculus", caster, _ => null!, card: factory.Create("Abhorrent Oculus", caster));
        oculus!.AdditionalCostsOrEmpty.Should().ContainSingle();
    }

    // #4014 review (M6) — a permanent's printed additional cost is never
    // dropped silently: a modelled one is charged by the definition the cast
    // uses (never an empty cost), and an unmodelled one is listed, as data,
    // with the item whose predicate refuses it (#4147).
    [Fact]
    public void EveryPermanentWithARequiredCost_IsChargedOrListed()
    {
        var factory = new ScryfallCardFactory(Repo);
        var caster = new Player("Alice", 20);
        var permanents = Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(e => e.TypeLine is { } type && !type.Contains("Instant", StringComparison.Ordinal) && !type.Contains("Sorcery", StringComparison.Ordinal))
            .Where(e => AdditionalCostSentence.Find(e.OracleText) is { } clause && !AdditionalCostSentence.IsOptional(clause))
            .Where(e => !RefreshedCards.IsRefused(e))
            .GroupBy(e => e.Name, StringComparer.Ordinal).Select(g => g.First())
            .ToList();
        permanents.Should().HaveCountGreaterThan(20);

        var free = new List<string>();
        foreach (var e in permanents)
        {
            if (UnchargedAdditionalCosts.Cards.TryGetValue(e.Name, out var listed))
            {
                listed.Issue.Should().Be(UnchargedAdditionalCosts.DecisionIssue);
                continue;
            }
            var (definition, source) = factory.LookupSpellDefinitionWithSource(e.Name, caster, _ => null!, card: factory.Create(e.Name, caster));
            if ((definition?.AdditionalCostsOrEmpty.Count ?? 0) == 0) free.Add($"{e.Name} ({source})");
        }
        free.Should().BeEmpty("a modelled permanent cost is charged when it is cast, never dropped (CR 601.2f)");
    }

    // A spell template matches the text after the sentence is stripped; a cost
    // it cannot carry yet is not charged, so the card binds as before (#4147).
    [Fact]
    public void ATemplateBoundSpell_WithAnUnmodelledCost_BindsAsBefore_WithoutTheCost()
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
            OracleText = "As an additional cost to cast this spell, waterbend {5}.\nDraw two cards.",
        }, caster, raw => raw, null);

        modelled.Should().NotBeNull();
        modelled!.AdditionalCostsOrEmpty.Should().ContainSingle().Which.Should().BeOfType<DiscardACardAdditionalCost>();
        unmodelled.Should().NotBeNull("the cost is not charged yet; the card is not made uncastable");
        unmodelled!.AdditionalCostsOrEmpty.Should().BeEmpty();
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
            .ManaAddedToTotal(caster, adept).Should().NotBeNull("it cannot reveal itself, so the {3} is paid");
        new DiscardCardsAdditionalCost(2).CanPayToCast(caster, spell).Should().BeFalse("one other card is not two");
    }
}
