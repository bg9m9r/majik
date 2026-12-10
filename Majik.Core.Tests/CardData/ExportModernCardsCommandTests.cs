using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Majik.Console.Commands;
using Majik.Core.CardData;
using Majik.Core.Rules;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit coverage for <see cref="ExportModernCardsCommand"/> — the filter,
/// dedupe, implemented-flag and round-trip behaviour of the seed-export
/// CLI. Uses a small synthetic Scryfall payload (5 cards exercising
/// banned / not_legal / legal-implemented / legal-unimplemented and a
/// multi-printing dedupe pair) so the test stays fast and doesn't need
/// the real ~500 MB Scryfall bulk file on disk.
/// </summary>
public class ExportModernCardsCommandTests
{
    /// <summary>Sanity check overriding the default Forest / Mountain
    /// asserts — used by tests whose synthetic input only carries
    /// Lightning Bolt. The verification logic itself is exercised by
    /// the dedicated round-trip test below.</summary>
    private static readonly IReadOnlyList<(string Name, string MustContain)>
        BoltOnlySanityCheck = new (string, string)[]
        {
            ("Lightning Bolt", "3 damage"),
        };

    [Fact]
    public void FaceDefenseAndColorIndicatorAreReadFromTheirOwnPrintingFields()
    {
        using var json = System.Text.Json.JsonDocument.Parse("""
            {"name":"Siege // Back","layout":"transform","legalities":{"modern":"legal"},
             "card_faces":[{"name":"Siege","colors":["U"],"defense":"4"},
                           {"name":"Back","colors":["U"],"color_indicator":["U"]}]}
            """);
        var row = ExportModernCardsCommand.ProjectIfInPool(json.RootElement)!.Card;
        row.Faces![0].Defense.Should().Be(4);
        row.Faces[0].ColorIndicator.Should().BeNull();
        row.Faces[1].Defense.Should().BeNull();
        row.Faces[1].ColorIndicator.Should().Equal("U");
    }

    private const string SyntheticScryfallJson = """
        [
          {
            "id": "id-bolt",
            "oracle_id": "o-bolt",
            "set": "tst",
            "layout": "normal",
            "name": "Lightning Bolt",
            "mana_cost": "{R}",
            "type_line": "Instant",
            "oracle_text": "Lightning Bolt deals 3 damage to any target.",
            "colors": ["R"],
            "color_identity": ["R"],
            "cmc": 1.0,
            "legalities": { "modern": "legal" },
            "released_at": "2021-06-18"
          },
          {
            "id": "id-bolt-older",
            "oracle_id": "o-bolt",
            "set": "tst",
            "layout": "normal",
            "name": "Lightning Bolt",
            "mana_cost": "{R}",
            "type_line": "Instant",
            "oracle_text": "Lightning Bolt deals 3 damage to any target. (old wording)",
            "colors": ["R"],
            "color_identity": ["R"],
            "cmc": 1.0,
            "legalities": { "modern": "legal" },
            "released_at": "2010-07-16"
          },
          {
            "id": "id-path",
            "oracle_id": "o-path",
            "set": "tst",
            "layout": "normal",
            "name": "Path to Exile",
            "mana_cost": "{W}",
            "type_line": "Instant",
            "oracle_text": "Exile target creature. Its controller may search...",
            "colors": ["W"],
            "color_identity": ["W"],
            "cmc": 1.0,
            "legalities": { "modern": "legal" },
            "released_at": "2019-08-23"
          },
          {
            "id": "id-recall",
            "oracle_id": "o-recall",
            "set": "tst",
            "layout": "normal",
            "name": "Ancestral Recall",
            "mana_cost": "{U}",
            "type_line": "Instant",
            "oracle_text": "Target player draws three cards.",
            "colors": ["U"],
            "color_identity": ["U"],
            "cmc": 1.0,
            "legalities": { "modern": "not_legal" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-bridge",
            "oracle_id": "o-bridge",
            "set": "tst",
            "layout": "normal",
            "name": "Bridge from Below",
            "mana_cost": "{B}{B}",
            "type_line": "Enchantment",
            "oracle_text": "...",
            "colors": ["B"],
            "color_identity": ["B"],
            "cmc": 2.0,
            "legalities": { "modern": "banned", "legacy": "legal" },
            "released_at": "2003-05-23"
          }
        ]
        """;

    [Fact]
    public async Task Run_FiltersNotLegal_AndKeepsACardBannedInOneFormatAndLegalInAnother()
    {
        using var tmp = new TempFiles();
        var inputPath = tmp.WriteText("scryfall.json", SyntheticScryfallJson);
        var outputPath = tmp.Path("modern-cards.json.gz");

        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(
            inputPath, outputPath, log, BoltOnlySanityCheck);
        exit.Should().Be(0, log.ToString());

        var rows = ReadGzippedSeed(outputPath);
        rows.Select(r => r.Name).Should().BeEquivalentTo(new[]
        {
            "Bridge from Below",
            "Lightning Bolt",
            "Path to Exile",
        });
        rows.Should().NotContain(r => r.Name == "Ancestral Recall");
    }

    /// <summary>#5428 — a card Legacy or Vintage lets into a deck (legal or
    /// restricted) stays; a card they only ban (Contract from Below) is left out.</summary>
    [Fact]
    public async Task Run_KeepsEveryCardLegacyOrVintageLetsIn_AndNotOneTheyOnlyBan()
    {
        using var tmp = new TempFiles();
        var inputPath = tmp.WriteText("scryfall.json", LegacyAndVintageJson);
        var outputPath = tmp.Path("modern-cards.json.gz");

        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(
            inputPath, outputPath, log, BoltOnlySanityCheck);
        exit.Should().Be(0, log.ToString());

        ReadGzippedSeed(outputPath).Select(r => r.Name).Should().BeEquivalentTo(new[]
        {
            "Lightning Bolt",
            "Ancestral Recall",
            "Strip Mine",
        });
    }

    /// <summary>#5428 — Commander is a supported format: a card whose only
    /// legality is <c>commander: legal</c> has a row, and the row keeps that
    /// legality for the Commander deck check. A card no supported format lets
    /// in (banned in Commander and absent elsewhere, or only in Brawl) has no
    /// row, and neither has a sticker sheet, whatever legality the input gives
    /// it: it is not a card (CR 123.2).</summary>
    [Fact]
    public async Task Run_KeepsACardOnlyCommanderLetsIn_AndNotOneNoSupportedFormatDoes()
    {
        using var tmp = new TempFiles();
        var inputPath = tmp.WriteText("scryfall.json", CommanderOnlyJson);
        var outputPath = tmp.Path("modern-cards.json.gz");

        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(
            inputPath, outputPath, log, BoltOnlySanityCheck);
        exit.Should().Be(0, log.ToString());

        var rows = ReadGzippedSeed(outputPath);
        rows.Select(r => r.Name).Should().BeEquivalentTo(new[]
        {
            "Lightning Bolt",
            "A Commander Only Card",
        });
        rows.Should().NotContain(r => r.TypeLine == ExportModernCardsCommand.StickerSheetTypeLine);

        var cards = CardSeed.ToEntities(rows).ToDictionary(c => c.Name);
        cards["A Commander Only Card"].LegalityIn(GameFormat.Commander).Should().Be(CardLegality.Legal);
        cards["A Commander Only Card"].LegalityIn(GameFormat.Vintage).Should().Be(CardLegality.NotLegal);
    }

    /// <summary>#5428 — the one keep rule: legal or restricted in any
    /// <see cref="GameFormat"/>; banned or absent everywhere leaves the pool, banned in
    /// one and legal in another stays.</summary>
    [Theory]
    [InlineData("standard", "legal", true)]
    [InlineData("pioneer", "legal", true)]
    [InlineData("pauper", "legal", true)]
    [InlineData("vintage", "restricted", true)]
    [InlineData("commander", "banned", false)]
    [InlineData("brawl", "legal", false)]
    [InlineData("oldschool", "legal", false)]
    public void KeepRule_LegalOrRestrictedInASupportedFormat(string format, string status, bool kept)
    {
        CardPoolRule.Keeps(new Dictionary<string, string> { [format] = status }).Should().Be(kept);
    }

    [Fact]
    public void KeepRule_BannedInOneFormatAndLegalInAnother_Stays_AndNoLegalitiesIsOut()
    {
        CardPoolRule.Keeps(new Dictionary<string, string> { ["modern"] = "banned", ["legacy"] = "legal" }).Should().BeTrue();
        CardPoolRule.Keeps(new Dictionary<string, string> { ["modern"] = "banned", ["legacy"] = "banned" }).Should().BeFalse();
        CardPoolRule.Keeps(new Dictionary<string, string>()).Should().BeFalse();
        CardPoolRule.Keeps(null).Should().BeFalse();
        CardPoolRule.SupportedFormatKeys.Should().BeEquivalentTo(
            "commander", "modern", "vintage", "standard", "pioneer", "pauper", "legacy");
    }

    /// <summary>#5428 — <c>--filter-seed</c> applies the rule to a seed's own legalities.</summary>
    [Fact]
    public async Task FilterSeed_DropsTheCardsTheRuleLeavesOut_AndKeepsTheRestAsTheyWere()
    {
        using var tmp = new TempFiles();
        var input = tmp.WriteText("scryfall.json", CommanderOnlyJson);
        var seed = tmp.Path("seed.json.gz");
        (await ExportModernCardsCommand.RunAsync(input, seed, new StringWriter(), BoltOnlySanityCheck)).Should().Be(0);
        var all = ReadGzippedSeed(seed).Append(ReadGzippedSeed(seed)[0] with
        {
            Name = "Banned Everywhere",
            Legalities = new Dictionary<string, string> { ["commander"] = "banned", ["vintage"] = "banned" },
        }).ToList();
        CardSeed.WriteFile(seed, all);

        var log = new StringWriter();
        (await ExportModernCardsCommand.RunAsync(["--filter-seed", seed], log)).Should().Be(0, log.ToString());

        ReadGzippedSeed(seed).Select(r => r.Name).Should().BeEquivalentTo("Lightning Bolt", "A Commander Only Card");
        log.ToString().Should().Contain("removed: Banned Everywhere");
    }

    private const string CommanderOnlyJson = """
        [
          {
            "id": "id-bolt",
            "oracle_id": "o-bolt",
            "set": "tst",
            "layout": "normal",
            "name": "Lightning Bolt",
            "type_line": "Instant",
            "oracle_text": "Lightning Bolt deals 3 damage to any target.",
            "legalities": { "commander": "legal" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-only",
            "oracle_id": "o-only",
            "set": "tst",
            "layout": "normal",
            "name": "A Commander Only Card",
            "type_line": "Instant",
            "oracle_text": "...",
            "legalities": { "modern": "not_legal", "legacy": "not_legal", "vintage": "not_legal", "commander": "legal" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-banned",
            "oracle_id": "o-banned",
            "set": "tst",
            "layout": "normal",
            "name": "A Commander Banned Card",
            "type_line": "Instant",
            "oracle_text": "...",
            "legalities": { "modern": "not_legal", "legacy": "not_legal", "vintage": "not_legal", "commander": "banned" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-brawl",
            "oracle_id": "o-brawl",
            "set": "tst",
            "layout": "normal",
            "name": "A Brawl Only Card",
            "type_line": "Instant",
            "oracle_text": "...",
            "legalities": { "commander": "not_legal", "brawl": "legal", "oathbreaker": "legal" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-sheet",
            "oracle_id": "o-sheet",
            "set": "tst",
            "layout": "normal",
            "name": "A Sticker Sheet",
            "type_line": "Stickers",
            "oracle_text": "{TK}{TK} — Flying",
            "legalities": { "modern": "not_legal", "legacy": "not_legal", "vintage": "not_legal", "commander": "legal" },
            "released_at": "2022-10-07"
          }
        ]
        """;

    private const string LegacyAndVintageJson = """
        [
          {
            "id": "id-bolt",
            "oracle_id": "o-bolt",
            "set": "tst",
            "layout": "normal",
            "name": "Lightning Bolt",
            "type_line": "Instant",
            "oracle_text": "Lightning Bolt deals 3 damage to any target.",
            "legalities": { "legacy": "legal" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-recall",
            "oracle_id": "o-recall",
            "set": "tst",
            "layout": "normal",
            "name": "Ancestral Recall",
            "type_line": "Instant",
            "oracle_text": "...",
            "legalities": { "modern": "not_legal", "legacy": "banned", "vintage": "restricted" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-mine",
            "oracle_id": "o-mine",
            "set": "tst",
            "layout": "normal",
            "name": "Strip Mine",
            "type_line": "Instant",
            "oracle_text": "...",
            "legalities": { "modern": "not_legal", "legacy": "banned", "vintage": "restricted" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-contract",
            "oracle_id": "o-contract",
            "set": "tst",
            "layout": "normal",
            "name": "Contract from Below",
            "type_line": "Instant",
            "oracle_text": "...",
            "legalities": { "legacy": "banned", "vintage": "banned" },
            "released_at": "1993-08-05"
          },
          {
            "id": "id-alchemy",
            "oracle_id": "o-alchemy",
            "set": "tst",
            "layout": "normal",
            "name": "A Digital Only Card",
            "type_line": "Instant",
            "oracle_text": "...",
            "legalities": { "modern": "not_legal", "legacy": "not_legal", "vintage": "not_legal", "historic": "legal" },
            "released_at": "1993-08-05"
          }
        ]
        """;

    [Fact]
    public async Task Run_DedupesByName_PrefersMostRecentReprint()
    {
        using var tmp = new TempFiles();
        var inputPath = tmp.WriteText("scryfall.json", SyntheticScryfallJson);
        var outputPath = tmp.Path("modern-cards.json.gz");

        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(
            inputPath, outputPath, log, BoltOnlySanityCheck);
        exit.Should().Be(0, log.ToString());

        var rows = ReadGzippedSeed(outputPath);
        var bolt = rows.Single(r => r.Name == "Lightning Bolt");
        bolt.ScryfallId.Should().Be("id-bolt",
            because: "the 2021-06-18 printing should win over the 2010-07-16 one");
        bolt.OracleText.Should().NotContain("old wording");
    }

    [Fact]
    public async Task Run_StoresNoImplementedFlag_LoadingComputesItFromTheRegistry()
    {
        using var tmp = new TempFiles();
        var inputPath = tmp.WriteText("scryfall.json", SyntheticScryfallJson);
        var outputPath = tmp.Path("modern-cards.json.gz");

        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(
            inputPath, outputPath, log, BoltOnlySanityCheck);
        exit.Should().Be(0, log.ToString());

        ReadGzippedText(outputPath).Should().NotContainEquivalentOf("isImplemented");
        var entities = CardSeed.ToEntities(ReadGzippedSeed(outputPath));
        // Both have [CardName] factories in Majik.Core (PathToExile,
        // LightningBolt) and so must come back implemented.
        entities.Single(r => r.Name == "Path to Exile").IsImplemented.Should().BeTrue();
        entities.Single(r => r.Name == "Lightning Bolt").IsImplemented.Should().BeTrue();
    }

    [Fact]
    public async Task Run_VerifiesViaEmbeddedCardRepositoryRoundTrip()
    {
        // Append Forest + Mountain so the verification step's basic-land
        // sanity checks pass against the synthetic seed.
        var withBasics = AppendCards(SyntheticScryfallJson, new[]
        {
            BasicLandJson("Forest",   "G", "({T}: Add {G}.)"),
            BasicLandJson("Mountain", "R", "({T}: Add {R}.)"),
        });

        using var tmp = new TempFiles();
        var inputPath = tmp.WriteText("scryfall.json", withBasics);
        var outputPath = tmp.Path("modern-cards.json.gz");

        var log = new StringWriter();
        // Drive the default canonical sanity checks (Lightning Bolt +
        // Forest + Mountain) so this test pins the production verification
        // path rather than the unit-test override.
        var exit = await ExportModernCardsCommand.RunAsync(inputPath, outputPath, log);
        exit.Should().Be(0, log.ToString());

        log.ToString().Should().Contain("verification OK");
    }

    [Fact]
    public async Task Run_MissingInputFile_ReturnsExitCodeOne()
    {
        var log = new StringWriter();
        var exit = await ExportModernCardsCommand.RunAsync(
            "/tmp/definitely-does-not-exist-9e4f3.json",
            "/tmp/should-never-be-written.json.gz",
            log);
        exit.Should().Be(1);
        log.ToString().Should().Contain("error: input not found");
    }

    [Fact]
    public void PrefersReplacement_PicksHigherIsoDate()
    {
        ExportModernCardsCommand.PrefersReplacement("2010-01-01", "2024-01-01")
            .Should().BeTrue();
        ExportModernCardsCommand.PrefersReplacement("2024-01-01", "2010-01-01")
            .Should().BeFalse();
        ExportModernCardsCommand.PrefersReplacement("", "2010-01-01")
            .Should().BeTrue("an empty existing date should yield to any dated row");
        ExportModernCardsCommand.PrefersReplacement("2010-01-01", "")
            .Should().BeFalse("a missing candidate date should never displace");
    }

    [Fact]
    public void LoadImplementedNames_IncludesBasicLandsAndKnownFactory()
    {
        var names = ExportModernCardsCommand.LoadImplementedNames();

        names.Should().Contain("Forest", "basic lands have inline fallbacks in NamedCardFactory");
        names.Should().Contain("Path to Exile",
            "PathToExileFactory carries [CardName(\"Path to Exile\")]");
        names.Should().NotContain("Definitely Not A Real Card");
    }

    // ----- helpers -----

    private static List<CardSeedRow> ReadGzippedSeed(string path) => CardSeed.ReadFile(path);

    private static string ReadGzippedText(string path)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        return reader.ReadToEnd();
    }

    private static string AppendCards(string json, IEnumerable<string> additions)
    {
        var trimmed = json.TrimEnd().TrimEnd(']').TrimEnd();
        var sb = new StringBuilder(trimmed);
        foreach (var entry in additions)
        {
            sb.Append(',');
            sb.Append(entry);
        }
        sb.Append(']');
        return sb.ToString();
    }

    private static string BasicLandJson(string name, string color, string oracle) => $$"""
        {
          "id": "id-{{name.ToLowerInvariant()}}",
          "oracle_id": "o-{{name.ToLowerInvariant()}}",
          "set": "tst",
          "layout": "normal",
          "name": "{{name}}",
          "type_line": "Basic Land — {{name}}",
          "oracle_text": "{{oracle}}",
          "colors": [],
          "color_identity": ["{{color}}"],
          "cmc": 0.0,
          "legalities": { "modern": "legal" },
          "released_at": "2024-01-01"
        }
        """;

    internal sealed class TempFiles : IDisposable
    {
        private readonly string _dir =
            System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "majik-export-tests-" + Guid.NewGuid().ToString("N"));

        public TempFiles() => Directory.CreateDirectory(_dir);

        public string Path(string name) =>
            System.IO.Path.Combine(_dir, name);

        public string WriteText(string name, string contents)
        {
            var p = Path(name);
            File.WriteAllText(p, contents);
            return p;
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); }
            catch { /* best-effort */ }
        }
    }
}
