using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Majik.Console.Commands;
using Majik.Core.CardData;
using Majik.Core.Rules;
using Xunit;
using TempFiles = Majik.Core.Tests.CardData.ExportModernCardsCommandTests.TempFiles;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4632 — the descriptive fields of a seed row (Oracle id, sets, release
/// date, layout, keywords, legality, faces), as the export writes them and the
/// repository reads them.
/// </summary>
public class CardSeedFieldsTests
{
    private static object Printing(
        string name, string oracleId, string set, string released,
        string setType = "expansion", string modern = "legal", string text = "Text.",
        bool digital = false, string[]? keywords = null, string? id = null,
        string legacy = "legal", string oldschool = "not_legal") => new
    {
        id = id ?? $"{oracleId}-{set}",
        oracle_id = oracleId,
        name,
        layout = "normal",
        set,
        set_type = setType,
        released_at = released,
        digital,
        type_line = "Creature — Bear",
        mana_cost = "{1}{G}",
        cmc = 2.0,
        oracle_text = text,
        power = "2",
        toughness = "2",
        keywords = keywords ?? [],
        legalities = new { standard = "not_legal", modern, legacy, oldschool },
    };

    private static async Task<List<CardSeedRow>> Export(
        TempFiles tmp, IEnumerable<object> cards,
        ExportModernCardsCommand.Options? options = null, string output = "seed.json.gz")
    {
        var input = tmp.WriteText("bulk.json", JsonSerializer.Serialize(cards));
        var outputPath = tmp.Path(output);
        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(input, outputPath, log, [], options);
        exit.Should().Be(0, log.ToString());
        return CardSeed.ReadFile(outputPath);
    }

    [Fact]
    public async Task Export_TakesFirstAndLatestSetFromEveryPrinting()
    {
        using var tmp = new TempFiles();

        var rows = await Export(tmp,
        [
            // Dated before the expansion: a digital printing, a box product and
            // a preview promo. On its date, a side product.
            Printing("Test Bear", "o-bear", "dig", "2019-01-01", digital: true),
            Printing("Test Bear", "o-bear", "box", "2019-08-22", setType: "box"),
            Printing("Test Bear", "o-bear", "pfst", "2019-11-20", setType: "promo"),
            Printing("Test Bear", "o-bear", "cmd", "2020-01-01", setType: "commander"),
            Printing("Test Bear", "o-bear", "fst", "2020-01-01"),
            Printing("Test Bear", "o-bear", "plst", "2024-06-01", setType: "promo"),
            Printing("Test Bear", "o-bear", "lst", "2024-06-01", keywords: ["Trample", "Landfall"]),
        ]);

        var row = rows.Should().ContainSingle().Subject;
        row.OracleId.Should().Be("o-bear");
        row.FirstSet.Should().Be("fst");
        row.FirstReleased.Should().Be("2020-01-01");
        row.LatestSet.Should().Be("lst");
        row.Layout.Should().Be("normal");
        row.Legalities.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["legacy"] = "legal",
            ["modern"] = "legal",
        }, "a format that does not have the card is left out");
        row.Faces.Should().BeNull();

        var entity = CardSeed.ToEntities(rows).Single();
        entity.Print.Faces[0].Printed.PrintedColors.Should().BeNull();
        var colorless = CardSeed.ToEntities([row with { Colors = "[]" }]).Single();
        colorless.Print.Faces[0].Printed.PrintedColors!.Value.Count.Should().Be(0);
        entity.FirstSet.Should().Be("fst");
        entity.OracleId.Should().Be("o-bear");
    }

    [Fact]
    public async Task Export_AMastersReprintDoesNotNameTheFirstRelease()
    {
        using var tmp = new TempFiles();

        var rows = await Export(tmp,
        [
            Printing("Reprinted Bear", "o-re", "cmd", "2011-06-17", setType: "commander"),
            Printing("Reprinted Bear", "o-re", "mst", "2017-11-17", setType: "masters"),
            Printing("Reprinted Bear", "o-re", "mh", "2019-06-14", setType: "draft_innovation"),
            Printing("Side Bear", "o-side", "cmd", "2011-06-17", setType: "commander"),
            Printing("Side Bear", "o-side", "mst", "2017-11-17", setType: "masters"),
        ]);

        rows.Select(r => (r.Name, r.FirstSet)).Should().Equal(
            ("Reprinted Bear", "mh"), ("Side Bear", "cmd"));
    }

    [Fact]
    public async Task Export_APromoOnlyCardKeepsItsPromoSet()
    {
        using var tmp = new TempFiles();

        var row = (await Export(tmp,
            [Printing("Gift Bear", "o-gift", "pgif", "2020-01-01", setType: "promo")])).Single();

        row.FirstSet.Should().Be("pgif");
        row.LatestSet.Should().Be("pgif");
    }

    [Fact]
    public async Task Export_StampsTheRowsARefreshAdds_AndKeepsTheStamp()
    {
        using var tmp = new TempFiles();
        var old = Printing("Old Bear", "o-old", "fst", "2020-01-01");

        // The first seed has nothing to be new against.
        var first = await Export(tmp, [old]);
        first.Single().JoinedPool.Should().BeNull();

        var second = await Export(tmp, [old, Printing("Reprint Bear", "o-new", "sec", "1997-01-01")]);
        var stamp = second.Single(r => r.Name == "Reprint Bear").JoinedPool;
        stamp.Should().NotBeNull();
        second.Single(r => r.Name == "Old Bear").JoinedPool.Should().BeNull();

        // A rename keeps what the card had; it is not a new card.
        var third = await Export(tmp,
        [
            Printing("Renamed Bear", "o-old", "fst", "2020-01-01"),
            Printing("Reprint Bear", "o-new", "sec", "1997-01-01"),
        ]);
        third.Select(r => (r.Name, r.JoinedPool)).Should().Equal(
            ("Renamed Bear", (string?)null), ("Reprint Bear", stamp));
        CardSeed.ToEntities(third).Single(e => e.Name == "Reprint Bear").JoinedPool.Should().Be(stamp);
    }

    [Fact]
    public async Task Export_AddsNoRowForAReversiblePrintingOfACardThatHasOne()
    {
        using var tmp = new TempFiles();
        object Reversible(string name, string oracleId) => new
        {
            id = $"{oracleId}-rev",
            name = $"{name} // {name}",
            layout = "reversible_card",
            set = "sld",
            set_type = "box",
            released_at = "2024-01-01",
            legalities = new { modern = "legal" },
            card_faces = new[] { new { name, oracle_id = oracleId }, new { name, oracle_id = oracleId } },
        };
        var bear = Printing("Test Bear", "o-bear", "fst", "2020-01-01");

        var rows = await Export(tmp, [bear, Reversible("Test Bear", "o-bear"), Reversible("Only Bear", "o-only")]);

        rows.Select(r => r.Name).Should().Equal("Only Bear // Only Bear", "Test Bear");

        var unmapped = CardSeed.ToEntities(rows).Single(r => r.Layout == "reversible_card");
        unmapped.FaceImportDiagnostic.Should().Contain("found 0");
        var buildPrint = () => unmapped.Print;
        buildPrint.Should().Throw<InvalidDataException>().WithMessage("*Only Bear*canonical Oracle row*");

        // One the previous seed has stays (#4642).
        var previous = tmp.Path("previous.json.gz");
        CardSeed.WriteFile(previous, [.. rows, rows[1] with { Name = "Test Bear // Test Bear" }]);
        var again = await Export(tmp, [bear, Reversible("Test Bear", "o-bear")],
            new ExportModernCardsCommand.Options(DiffAgainst: previous, ReportPath: tmp.Path("report")));
        again.Select(r => r.Name).Should().Equal("Test Bear", "Test Bear // Test Bear");
    }

    [Fact]
    public void LoadedScryfallKeywords_DoNotReplaceThePrintedKeywordLines()
    {
        // CardEntity.Keywords overrides the keyword lines of the text in
        // KeywordBinder; Scryfall's list must not land there.
        var entity = CardSeed.ToEntities(
        [
            new CardSeedRow { Name = "Test Bear", OracleText = "Ward {2}", Keywords = ["Ward", "Mill"] },
        ]).Single();

        entity.ScryfallKeywords.Should().Equal("Ward", "Mill");
        entity.Keywords.Should().Be("[]");
        KeywordBinder.PrintedKeywords(entity).Should().ContainSingle()
            .Which.Name.Should().Be("Ward");
    }

    [Fact]
    public async Task Export_StoresFacesAndLeavesTheJoinedFieldsAsScryfallHasThem()
    {
        using var tmp = new TempFiles();
        var card = new
        {
            id = "id-dfc",
            oracle_id = "o-dfc",
            name = "Front // Back",
            layout = "modal_dfc",
            set = "tst",
            released_at = "2024-01-01",
            type_line = "Creature — Bear // Legendary Planeswalker — Nissa",
            keywords = new[] { "Flying" },
            legalities = new { modern = "legal" },
            card_faces = new object[]
            {
                new { name = "Front", mana_cost = "{G}", type_line = "Creature — Bear", oracle_text = "Flying", power = "1", toughness = "1", colors = new[] { "G" } },
                new { name = "Back", mana_cost = "", type_line = "Legendary Planeswalker — Nissa", oracle_text = "+1: Draw a card.", loyalty = "3" },
            },
        };

        var row = (await Export(tmp, [card])).Single();

        row.OracleText.Should().BeNull("the binders read it, so the refresh does not invent one");
        row.Faces.Should().HaveCount(2);
        row.Faces![0].Should().BeEquivalentTo(new CardEntityFace(
            "Front", "{G}", "Creature — Bear", "Flying", "1", "1", null, ["G"]));
        row.Faces[1].ManaCost.Should().BeNull();
        row.Faces[1].Loyalty.Should().Be(3);
        CardSeed.ToEntities([row]).Single().Faces.Should().HaveCount(2);
    }

    [Fact]
    public async Task Export_ReadsGzippedJsonLines()
    {
        using var tmp = new TempFiles();
        var input = tmp.Path("bulk.jsonl.gz");
        using (var gz = new GZipStream(File.Create(input), CompressionMode.Compress))
        using (var writer = new StreamWriter(gz, new UTF8Encoding(false)))
        {
            writer.Write(JsonSerializer.Serialize(Printing("Bear One", "o-1", "tst", "2024-01-01")) + "\n");
            writer.Write(JsonSerializer.Serialize(Printing("Bear Two", "o-2", "tst", "2024-01-01")) + "\n");
        }

        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(input, tmp.Path("seed.json.gz"), log, []);

        exit.Should().Be(0, log.ToString());
        CardSeed.ReadFile(tmp.Path("seed.json.gz")).Select(r => r.Name)
            .Should().Equal("Bear One", "Bear Two");
    }

    [Fact]
    public async Task Export_WithoutAnOracleId_FailsAndLeavesTheSeedAlone()
    {
        using var tmp = new TempFiles();
        var output = tmp.WriteText("seed.json.gz", "untouched");
        File.Delete(output);
        var input = tmp.WriteText("bulk.json",
            """[{"name":"No Id","set":"tst","layout":"normal","released_at":"2024-01-01","legalities":{"modern":"legal"}}]""");

        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(input, output, log, []);

        exit.Should().Be(1);
        log.ToString().Should().Contain("No Id");
        File.Exists(output).Should().BeFalse();
    }

    // ----- legalities (#4677) -----

    private static readonly object[] Before =
    [
        Printing("Soon Banned", "o-soon", "tst", "2024-01-01"),
        Printing("Still Legal", "o-still", "tst", "2024-01-01"),
    ];

    private static readonly object[] After =
    [
        Printing("Soon Banned", "o-soon", "tst", "2024-01-01", modern: "banned"),
        Printing("Still Legal", "o-still", "tst", "2024-01-01"),
        Printing("Long Banned", "o-long", "tst", "2010-01-01", modern: "banned", legacy: "legal"),
        Printing("Banned Everywhere", "o-all", "tst", "2010-01-01", modern: "banned", legacy: "banned"),
    ];

    [Fact]
    public async Task Refresh_DropsACardOnlyWhenNoSupportedFormatLetsItIn()
    {
        using var tmp = new TempFiles();
        await Export(tmp, Before);

        var rows = await Export(tmp, After);

        rows.Select(r => (r.Name, r.Legalities!["modern"])).Should().Equal(
            ("Long Banned", "banned"), ("Soon Banned", "banned"), ("Still Legal", "legal"));
        var soonBanned = CardSeed.ToEntities(rows).Single(e => e.Name == "Soon Banned");
        soonBanned.LegalityIn(GameFormat.Modern).Should().Be(CardLegality.Banned);
        soonBanned.LegalityIn(GameFormat.Legacy).Should().Be(CardLegality.Legal);
        soonBanned.LegalityIn(GameFormat.Standard).Should().Be(CardLegality.NotLegal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_ACardIsInAFormatWhenAnyOfItsPrintingsIs(bool oldestFirst)
    {
        using var tmp = new TempFiles();
        object[] printings =
        [
            Printing("Test Bear", "o-bear", "old", "1993-08-05", oldschool: "legal"),
            Printing("Test Bear", "o-bear", "new", "2025-01-01"),
        ];

        var rows = await Export(tmp, oldestFirst ? printings : printings.Reverse());

        rows.Single().Legalities!["oldschool"].Should().Be("legal");
    }

    // ----- fields only -----

    [Fact]
    public async Task FieldsOnly_KeepsTheCardsAndPrintedFields_AndAddsTheRest()
    {
        using var tmp = new TempFiles();
        await Export(tmp, [Printing("Test Bear", "o-bear", "fst", "2020-01-01", text: "Old words.", id: "p-1")], output: "base.json.gz");

        var rows = await Export(tmp,
        [
            Printing("Test Bear", "o-bear", "fst", "2020-01-01", text: "New words.", id: "p-1", keywords: ["Reach"]),
            Printing("Test Bear", "o-bear", "lst", "2025-01-01", text: "New words.", id: "p-2"),
            Printing("New Card", "o-new", "lst", "2025-01-01"),
        ], new ExportModernCardsCommand.Options(FieldsOnly: tmp.Path("base.json.gz")));

        var row = rows.Should().ContainSingle("no card is added").Subject;
        row.OracleText.Should().Be("Old words.");
        row.ScryfallId.Should().Be("p-1");
        row.LatestSet.Should().Be("lst");
        row.Keywords.Should().Equal("Reach");
    }

    // ----- command line -----

    [Fact]
    public async Task CommandLine_Diff_WritesMarkdownAndTsv_AgainstTheSeedItOverwrites()
    {
        using var tmp = new TempFiles();
        await Export(tmp, Before);
        var lands = new[] { "Forest", "Mountain" }
            .Select(n => Printing(n, "o-" + n, "tst", "2024-01-01", text: "({T}: Add {G}{R}.)"));
        var bolt = Printing("Lightning Bolt", "o-bolt", "new", "2025-01-01", text: "Deals 3 damage.");
        var input = tmp.WriteText("next.json", JsonSerializer.Serialize(After.Concat(lands).Append(bolt)));
        var seed = tmp.Path("seed.json.gz");

        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(
            [input, seed, "--diff", seed, "--report", tmp.Path("report")], log);

        exit.Should().Be(0, log.ToString());
        var markdown = File.ReadAllText(tmp.Path("report.md"));
        markdown.Should().Contain("### new (2025-01-01): 1").And.Contain("- Lightning Bolt");
        markdown.Should().Contain("## Changed legality (1)")
            .And.Contain("| Soon Banned | no | legality (modern) | legal | banned |");
        File.ReadAllText(tmp.Path("report.tsv")).Should()
            .Contain("changed\tSoon Banned\to-soon\ttst\tno\tlegality (modern)\tlegal\tbanned");
    }

    [Theory]
    [InlineData("--banned", "keep")]
    [InlineData("--no-such-option", "x")]
    [InlineData("--diff", null)]
    public async Task CommandLine_BadOption_Fails(string option, string? value)
    {
        var args = value is null ? new[] { "in.json", option } : ["in.json", option, value];
        var log = new StringWriter();

        (await ExportModernCardsCommand.RunAsync(args, log)).Should().Be(1);

        log.ToString().Should().Contain("bad option");
    }
}
