using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// #5378 — line 0, the structural comparison (section 7.5 of the line-shape
/// proof design): every pool card, built the way a player's game builds it,
/// has the printed characteristics of the card data on each face, with no game
/// played. The cast-and-pass game of <see cref="CharacteristicsInAGameTests"/>
/// stays for each card; a card claims line 0 only when both hold.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PrintedStructureTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions UnreadTextJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly EmbeddedCardRepository Repo = EmbeddedCardRepository.Shared;

    [Fact]
    public void EveryFaceTheBuiltCardCarries_IsTheCardData_OrListedWithAnItem()
    {
        var results = PrintedStructure.Results();
        output.WriteLine($"{results.Count} pool cards compared; {PrintedStructure.FacesNotBuilt().Count} lack a face; " +
                         $"{PrintedStructure.Differences().Count} differ (listed: {PrintedStructure.KnownDifferences.Count})");

        var unlisted = PrintedStructure.Differences()
            .Where(d => !PrintedStructure.KnownDifferences.ContainsKey(d.Key))
            .Select(d => $"{d.Key}: {string.Join("; ", d.Value)}").OrderBy(l => l, StringComparer.Ordinal).ToList();

        unlisted.Should().BeEmpty("a card whose built characteristics differ from the card data is fixed, or listed in " +
                                  "PrintedStructure.KnownDifferences with its open item");
    }

    [Fact]
    public void TheKnownDifferences_AreStillDifferences_SortedAndWithAnItem()
    {
        var known = PrintedStructure.KnownDifferences;
        var differing = PrintedStructure.Differences();

        known.Keys.Where(k => !differing.ContainsKey(k)).Should().BeEmpty(
            "a card that no longer differs leaves PrintedStructure.KnownDifferences (the list only shrinks)");
        known.Values.Should().OnlyContain(v => System.Text.RegularExpressions.Regex.IsMatch(v, @"^#\d+ "), "each entry starts with its item");
        var keys = known.Keys.ToList();
        keys.Should().Equal(keys.OrderBy(k => k, StringComparer.Ordinal), "one entry per card, sorted, so parallel edits merge");
    }

    [Fact]
    public void TheCardsWithAFaceNotBuilt_AreWithinTheRatchet()
    {
        var live = PrintedStructure.FacesNotBuilt().Select(name =>
        {
            var row = Repo.GetByName(name)!;
            var unread = PrintedStructure.Results()[name].UnreadParagraphs;
            var identity = $"{name}\t{row.Layout}\t{row.OracleId}";
            return unread.Count == 0 ? identity : $"{identity}\t{JsonSerializer.Serialize(unread, UnreadTextJson)}";
        }).ToList();
        var path = "Majik.Core.Api.Tests/DeckValidation/missing-faces.tsv";
        const string header = "# Missing physical faces and unread printed face paragraphs";
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_MISSING_FACES") == "1")
            File.WriteAllText(Path.Combine(Ratchet.RepoRoot(), path), header + "\n" + string.Concat(live.Select(row => row + "\n")));

        var committed = Ratchet.Working.Read(path) ?? throw new FileNotFoundException(path);
        Assert.StartsWith(header + "\n", committed.ReplaceLineEndings("\n"));
        var entries = Ratchet.Rows(committed).Select(row => string.Join('\t', row)).ToList();
        live.Except(entries).Should().BeEmpty("the committed ledger cannot omit a live missing face");
        entries.Except(live).Should().BeEmpty("each repaired face leaves the ledger");
        entries.Should().Equal(live,
            "the table records the sorted live production result, including each layout and Oracle ID");
        var baseline = Ratchet.Base;
        if (baseline is null) return;
        if (baseline.Read(path) is not { } previous)
        {
            // The first PR compares against the independent survey of the pre-migration player build.
            // A later missing table is an error even if its contents would have been empty.
            baseline.Read("Majik.Core.Api.Tests/DeckValidation/PrintedStructureTests.cs").Should()
                .MatchRegex(@"(?m)^    public const int FacesNotBuiltCards = 833;\r?$");
            var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                string.Concat(live.Select(row => row + "\n"))));
            Convert.ToHexStringLower(digest).Should().Be("2f9ddb998ff78c4a7c2192898940ada9ef3523eba18d9a6aaeacb436178d5138",
                "all identities must match the reviewed inventory of #5418 on bootstrap");
            return;
        }
        var before = Identities(previous);
        var now = Identities(committed);
        // The old ledger ratcheted physical faces alone. On migration it can vouch
        // for those faces only. Later comparisons include every unread printing.
        var hasParagraphs = previous.StartsWith(header, StringComparison.Ordinal)
            || previous.StartsWith("# Missing physical faces and unread printed transform paragraphs", StringComparison.Ordinal);
        var comparable = hasParagraphs ? now
            : now.Where(row => PrintedStructure.Results()[row.Key].FacesNotBuilt.Count > 0)
                .ToDictionary(StringComparer.Ordinal);
        NewMissing(comparable, before).Should().BeEmpty("no new printing may lose a face or paragraph account");
        foreach (var fixedRow in before.Keys.Except(now.Keys, StringComparer.Ordinal))
            output.WriteLine($"Built missing face: {fixedRow} ({before[fixedRow]})");
    }

    private static Dictionary<string, string> Identities(string text) =>
        Ratchet.Rows(text).ToDictionary(row => row[0], row => string.Join('\t', row.Skip(1)), StringComparer.Ordinal);

    private static IEnumerable<string> NewMissing(Dictionary<string, string> now, Dictionary<string, string> before) =>
        now.Keys.Except(before.Keys, StringComparer.Ordinal).Select(key => $"{key} ({now[key]})");

    [Theory]
    [InlineData("Brutal Cathar // Moonrage Brute")]
    [InlineData("Graveyard Trespasser // Graveyard Glutton")]
    public void FactoryWithoutParagraphAccountsListsBothPrintedFaces(string name)
    {
        var row = Repo.GetByName(name)!;
        var result = PrintedStructure.Results()[name];
        Assert.False(result.IsProved);
        foreach (var face in row.Faces)
        {
            foreach (var line in CardText.LineSplitter.Lines(face.OracleText))
                Assert.Contains($"{face.Name} [{line.Number}]: {line.Text}", result.UnreadParagraphs);
        }
    }

    [Fact]
    public void APartlyBoundParagraphReportsTheUnboundKeyword()
    {
        var row = new CardEntity
        {
            Name = "Scout // Hunter", OracleId = "partial-keywords", Layout = "transform",
            Faces = [new("Scout", "{G}", "Creature", "Daybound", "1", "1"),
                     new("Hunter", "", "Creature", "Flying, prowess\nNightbound", "2", "2")],
        };
        using var game = new TestGame();
        var card = Definitions.DefinitionBuild.Build(row.Print, game.Alice);
        Assert.Contains("Hunter [1]: prowess", PrintedStructure.Compare(row, card, game.Alice).UnreadParagraphs);
    }

    [Fact]
    public void DroppingHasteFromOddityLeavesTrampleRegistered()
    {
        var row = Repo.GetByName("Ulvenwald Oddity")!;
        using var game = new TestGame();
        var card = (Card)DefinitionBuild.Build(row.Print, game.Alice);
        var keywords = card.PrintedAbilitiesOnFace(0).OfType<KeywordAbility>().ToList();
        Assert.DoesNotContain(PrintedStructure.Compare(row, card, game.Alice).UnreadParagraphs,
            line => line.StartsWith("Ulvenwald Oddity [1]:", StringComparison.Ordinal));
        Assert.True(card.RemoveAbility(Assert.Single(keywords, marker => marker.Keyword == "Haste")));
        Assert.Contains("Ulvenwald Oddity [1]: haste", PrintedStructure.Compare(row, card, game.Alice).UnreadParagraphs);
    }

    [Fact]
    public void ARegistrationWithoutItsSourceParagraphLeavesTheLineUnread()
    {
        var row = Repo.GetByName("Ulvenwald Oddity")!;
        using var game = new TestGame();
        var card = (Card)DefinitionBuild.Build(row.Print, game.Alice);
        var keywords = card.PrintedAbilitiesOnFace(0).OfType<KeywordAbility>().ToList();
        foreach (var keyword in keywords)
        {
            Assert.True(card.RemoveAbility(keyword));
            card.AddFrontFaceAbility(new KeywordAbility(keyword.Keyword, card, game.Alice, keyword.Arg));
        }
        Assert.Contains("Ulvenwald Oddity [1]: Trample, haste", PrintedStructure.Compare(row, card, game.Alice).UnreadParagraphs);
    }

    [Fact]
    public void ARegisteredActivationMissingItsKeywordRiderLeavesTheParagraphUnread()
    {
        const string text = "{R}: This creature gets +1/+0 and gains first strike until end of turn.";
        var row = new CardEntity
        {
            Name = "Scout // Hunter", OracleId = "activation-rider", Layout = "transform",
            Faces = [new("Scout", "{G}", "Creature", "Daybound", "1", "1"),
                     new("Hunter", "", "Creature", text + "\nNightbound", "2", "2")],
        };
        using var game = new TestGame();
        var card = (Card)DefinitionBuild.Build(row.Print, game.Alice);
        var source = new FaceParagraph(1, text);
        var ability = Assert.IsType<ActivatedAbility>(Assert.Single(card.PrintedAbilitiesOnFace(1, source)));
        var full = Assert.IsType<ActivatedAbilityDef>(ability.Definition);
        var effects = Assert.IsType<EffectDef.Sequence>(full.Effect);
        Assert.Empty(PrintedStructure.Compare(row, card, game.Alice).UnreadParagraphs);

        Assert.True(card.RemoveAbility(ability));
        var pumpOnly = new ActivatedAbility(card, game.Alice, costs: ability.Costs,
            effects: [new ActivatedAbilityDef.BoundEffect(effects.Steps[0], card, text)]) { Definition = full, Label = text };
        card.AddFaceAbility(1, pumpOnly, source);
        Assert.Equal("Hunter [1]: " + text, Assert.Single(PrintedStructure.Compare(row, card, game.Alice).UnreadParagraphs));
    }

    [Fact]
    public void EveryTransformPrintingOutsideTheLedgerHasAllItsParagraphs()
    {
        const string path = "Majik.Core.Api.Tests/DeckValidation/missing-faces.tsv";
        var ledger = Ratchet.Rows(Ratchet.Working.Read(path) ?? throw new FileNotFoundException(path))
            .Select(row => row[0]).ToHashSet(StringComparer.Ordinal);
        var unreadOutsideLedger = Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => row.Layout == "transform" && !ledger.Contains(row.Name))
            .SelectMany(row => PrintedStructure.Results()[row.Name].UnreadParagraphs
                .Select(line => $"{row.Name}: {line}"));
        unreadOutsideLedger.Should().BeEmpty();
    }

    [Fact]
    public void OneRepairCannotPayForAnotherPrintingLosingAFace()
    {
        var previous = Identities("Wear // Tear\tsplit\tid");
        var now = Identities("Fire // Ice\tsplit\tid");
        NewMissing(now, previous).Should().ContainSingle().Which.Should().Contain("Fire // Ice");
        Action duplicate = () => Identities("Fire // Ice\tsplit\tid\nFire // Ice\tsplit\tid");
        duplicate.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void RemovingAPoolRowRequiresARoundTrippableImportAlias()
    {
        const string seed = "Majik.Core/CardData/Embedded/modern-cards.json.gz";
        var rows = Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .ToDictionary(row => row.Name, row => row.OracleId, StringComparer.Ordinal);
        if (Ratchet.Base is not { } baseline) return;
        var previous = baseline.ReadBytes(seed);
        if (previous.AsSpan().SequenceEqual(Ratchet.Working.ReadBytes(seed))) return;
        using var bytes = new MemoryStream(previous);
        // Until the reversible-printing migration supplies and exercises explicit source-position
        // mappings, every previous source identity must still be present under its original name.
        foreach (var row in CardSeed.Read(bytes))
            if (!rows.TryGetValue(row.Name, out var oracle) || oracle != row.OracleId)
                Assert.Fail($"Removed or replaced seed row '{row.Name}' ({row.OracleId}); prove its import alias before retiring it.");
    }

    [Fact]
    public void ACardWithAFaceItDoesNotCarry_IsNamedAndNotProved()
    {
        // A prepare card built as one shell: the second face of the card data is not built.
        var abigale = PrintedStructure.Results()["Abigale, Poet Laureate // Heroic Stanza"];

        abigale.FacesNotBuilt.Should().Contain("Heroic Stanza");
        PrintedStructure.IsProved("Abigale, Poet Laureate // Heroic Stanza").Should().BeFalse();
        PrintedStructure.NotProvedBecause("Abigale, Poet Laureate // Heroic Stanza").Should().StartWith("#5418 ");
    }

    [Fact]
    public void ASplitCardWithBothHalves_IsProved_PerHalf()
    {
        // Wear // Tear: each half's name, cost, colours and type are built (CR 709.3).
        PrintedStructure.Results()["Wear // Tear"].IsProved.Should().BeTrue();
        var halves = PrintedStructure.ExpectedFaces(Repo.GetByName("Wear // Tear")!);
        halves.Select(h => h.Name).Should().Equal("Wear", "Tear");
        halves.Select(h => h.ManaCost).Should().Equal("{1}{R}", "{W}");
    }

    [Fact]
    public void ANormalCard_BuiltFromTheCardData_IsProved()
    {
        foreach (var name in new[] { "Vindicate", "Serra Angel", "Jace, the Mind Sculptor", "Mantis Rider", "Pyrokinesis", "Brood Butcher", "Tarmogoyf", "Mutable Explorer" })
            PrintedStructure.Results()[name].IsProved.Should().BeTrue($"{name} is built as the card data prints it");
    }

    // ── mutation: each field the comparison reads is read ──────────────────

    [Fact]
    public void ExchangingSameNamedFaceOrdinalsFailsTheIndependentReader()
    {
        var row = new CardEntity
        {
            Name = "A // A", OracleId = "ordinal-check", Layout = "split",
            Faces = [new("A", "{U}", "Instant"), new("A", "{U/P}", "Sorcery")],
        };
        var print = ((Card)DeckCardShellBuilder.Build(row)).PrintedDefinition!;
        PrintedStructure.ComparePrint(row, print).Should().BeEmpty();
        var swapped = new Majik.Core.Definitions.CardDefinition(row.Name, print.Layout,
            new Majik.Core.Definitions.Seq<Majik.Core.Definitions.FaceDef>(print.Faces.Reverse()), row.OracleId);
        PrintedStructure.ComparePrint(row, swapped).Should().HaveCount(2);
        PrintedStructure.ComparePrint(row, null).Should().ContainSingle();
    }

    [Fact]
    public void FactorySideboardAndByNameBuildsKeepThePhysicalPrintAndBehaviorRoute()
    {
        var delver = Repo.GetByName("Delver of Secrets // Insectile Aberration")!;
        var shell = (Card)DeckCardShellBuilder.Build(delver);
        using var facade = GameFacade.Create(new GameSetup(
            [new("owner", [shell]), new("opponent", [])], Repo, new GameOptions { UnprovedCardsArePlayable = false }));
        var card = (Card)facade.Seats[0].Zones.Library.GetCards().Single();
        card.Should().NotBeSameAs(shell);
        card.PrintedDefinition.Should().BeSameAs(shell.PrintedDefinition);
        card.Definition.Should().BeNull();
        card.MdfcState!.BackFaceName.Should().Be("Insectile Aberration");
        card.Abilities.Should().NotBeEmpty();
        facade.PopulateSideboard(facade.Seats[0], [DeckCardShellBuilder.Build(delver)]);
        var side = (Card)facade.Seats[0].Zones.Sideboard.GetCards().Single();
        side.PrintedDefinition.Should().BeSameAs(card.PrintedDefinition);
        side.InstanceId.Should().NotBe(card.InstanceId);
        var byName = (Card)facade.Game.CreateCard(facade.Seats[0], delver.Name);
        byName.PrintedDefinition.Should().BeSameAs(card.PrintedDefinition);
        var complete = (Card)facade.Game.CreateCard(facade.Seats[0], "Fiery Hellhound");
        complete.Definition.Should().BeSameAs(complete.PrintedDefinition);
        complete.Definition!.DefinitionKey.Should().Be(Repo.GetByName("Fiery Hellhound")!.OracleId);
    }

    [Fact]
    public void ByNameDefinitionBuildUsesTheGamesRepositoryPrint()
    {
        var row = new CardEntity
        {
            Name = "Fiery Hellhound", OracleId = "fixture-hellhound", TypeLine = "Creature — Elemental Dog",
            ManaCost = "{1}{R}{R}", Power = "2", Toughness = "2",
        };
        var repo = new EmbeddedCardRepository(() => [row]);
        using var facade = GameFacade.Create(new GameSetup([new("owner", []), new("opponent", [])], repo, new GameOptions()));
        var card = (Card)facade.Game.CreateCard(facade.Seats[0], row.Name);
        card.Definition.Should().BeSameAs(row.Print);
        card.PrintedDefinition.Should().BeSameAs(card.Definition);
        card.Abilities.Should().ContainSingle();
    }

    public static TheoryData<string, string> Mutants() => new()
    {
        { "Vindicate", "mana cost" },
        { "Vindicate", "colours" },
        { "Vindicate", "types" },
        { "Vindicate", "supertypes" },
        { "Serra Angel", "subtypes" },
        { "Serra Angel", "power" },
        { "Serra Angel", "toughness" },
        { "Jace, the Mind Sculptor", "loyalty" },
    };

    [Theory]
    [MemberData(nameof(Mutants))]
    public void ACardWithAWrongField_FailsStructurally(string name, string field)
    {
        var row = Repo.GetByName(name)!;
        var card = (Card)DeckCardShellBuilder.Build(row);
        PrintedStructure.Compare(row, card, owner: null).IsProved.Should().BeTrue($"{name} as the shell builder makes it equals the card data");

        switch (field)
        {
            case "mana cost": card.SetPrintedManaCost("{W}{B}{B}"); break;  // Vindicate's old cost, {1}{W}{B} printed
            case "colours": card.SetDevoid(true); break;
            case "types": card.AddCardType(CardType.Creature); break;
            case "supertypes": card.SetPrintedSupertypes([CardSupertype.Legendary]); break;
            case "subtypes": card.SetPrintedSubtypes([CardSubtype.Human]); break;
            case "power": ((Permanent)card).SetPrintedPowerToughness(9, 4); break;      // Serra Angel prints 4/4
            case "toughness": ((Permanent)card).SetPrintedPowerToughness(4, 9); break;
            case "loyalty": ((Planeswalker)card).SetPrintedLoyalty(7); break;
            default: throw new InvalidOperationException(field);
        }

        var result = PrintedStructure.Compare(row, card, owner: null);
        result.IsProved.Should().BeFalse($"{name} with a wrong {field} is not the card data");
        result.Differences.Should().Contain(d => d.Contains(field == "toughness" ? "toughness" : field, StringComparison.Ordinal),
            $"the difference names the {field}");
    }

    [Fact]
    public void ACardWhoseNameIsNotAFace_HasNoFaceBuilt()
    {
        var row = Repo.GetByName("Vindicate")!;
        var other = (Card)DeckCardShellBuilder.Build(Repo.GetByName("Lightning Bolt")!);

        PrintedStructure.Compare(row, other, owner: null).FacesNotBuilt.Should().Equal("Vindicate");
    }

    // ── the claim of line 0 ─────────────────────────────────────────────

    [Fact]
    public void ACardWhoseStructureIsNotProved_ClaimsNoLineZero()
    {
        var claims = CharacteristicsInAGameTests.Claims().ToHashSet(StringComparer.Ordinal);

        claims.Should().NotContain(c => !PrintedStructure.IsProved(c), "line 0 is claimed only by cards whose built card equals the card data");
        claims.Should().Contain("Mantis Rider", "its built cost is the printed {U}{R}{W} (#4973)");
    }
}
