using System.Security.Cryptography;
using System.Text;

namespace Majik.Core.CardData;

/// <summary>One printed line of a <see cref="CardRecord"/>.</summary>
/// <param name="Line">The line's number: 0 is the card's characteristics
/// (mana cost, types, power and toughness, loyalty), then each paragraph of
/// its rules text from 1, reminder text ignored.</param>
/// <param name="ProvedBy">What proves the line in a real game: the names of
/// tests (<c>Class.Method</c>), or the proof of a family the line is made of
/// (<see cref="CardRecords.FamilyProofPrefix"/>). Empty when nothing does yet.</param>
/// <param name="Text">The line as printed, for the reader of the record.</param>
public sealed record CardRecordLine(int Line, IReadOnlyList<string> ProvedBy, string Text)
{
    /// <summary>Whether something proves the line.</summary>
    public bool IsProved => ProvedBy.Count > 0;
}

/// <summary>
/// A card's done record (#4886): each printed line with what proves it in a
/// real game, and the hash of the printed card the lines were read from.
/// </summary>
/// <param name="Card">The card's name in the card data.</param>
/// <param name="TextHash"><see cref="CardRecords.TextHash"/> of the printed
/// card when the record was made. Errata change the hash, and the record no
/// longer counts until its lines are proved against the new text.</param>
/// <param name="Lines">Every printed line, in order.</param>
public sealed record CardRecord(string Card, string TextHash, IReadOnlyList<CardRecordLine> Lines);

/// <summary>Why a card with a definition is not proved (<see cref="CardRecords.UnprovedOf(string?)"/>).</summary>
/// <param name="Card">The card's name in the card data.</param>
/// <param name="Lines">The printed lines nothing proves; empty when the card
/// has no record at all or its printed text changed.</param>
/// <param name="Why">What is missing, as one clause: "line 2 not proved".</param>
public sealed record UnprovedCard(string Card, IReadOnlyList<int> Lines, string Why)
{
    /// <summary>The full reason a refusal gives.</summary>
    public string Reason => $"{Card} is not proved in a game yet: {Why}.";

    /// <summary>The refusal a player and a deck check see: the reason, with
    /// <see cref="CardRecords.NotProvedSummary"/> as the plain words (#4879).</summary>
    public CardRefusal Refusal => new(Reason, CardRecords.NotProvedSummary);
}

/// <summary>
/// Owner decision of 2026-12-07 (#4884, built by #4886): a card with a
/// definition is refused unless every printed line is proved in a real game.
/// The proof is the card's done record, one file for each card under
/// <c>CardData/Records/</c>, embedded in this assembly. The files are
/// generated from the real-game tests that claim the lines (the
/// <c>[Validates]</c> attribute of <c>Majik.Core.Api.Tests</c>), and a guard
/// there fails when a file differs from what the tests and the card data give:
/// a test that is removed or a printed line that changes takes the proof away.
/// <para>
/// One file for each card, so two changes that prove different cards never
/// touch the same file (#4869).
/// </para>
/// </summary>
public static class CardRecords
{
    /// <summary>What a refused card is missing, in plain words for a player.</summary>
    public const string NotProvedSummary = "Not yet proved in a game";

    /// <summary>A line made only of proved pieces is claimed by
    /// <c>family:&lt;name&gt;(&lt;parameters&gt;)</c> in place of a test of that
    /// card (#4888 to #4891; step 9.5, #4626), with no comma inside:
    /// <c>family:scry(you;2)</c>. The guard in <c>Majik.Core.Api.Tests</c>
    /// accepts a citation only when the family has its mechanism proofs, the
    /// card's printed line reads as exactly this citation, and a real game
    /// shows the card's line runs the family's action with these parameters.</summary>
    public const string FamilyProofPrefix = "family:";

    /// <summary>The first row of every record file.</summary>
    public const string Header = "card\tline\tproved by\ttext";

    /// <summary>The value of the line column in the row that carries the hash.</summary>
    public const string HashRow = "hash";

    /// <summary>
    /// The default of <see cref="Majik.Core.Game.GameOptions.UnprovedCardsArePlayable"/>
    /// in this process. False, and nothing in the engine or a client sets it:
    /// only a test project does, once as it loads, because its games are
    /// where cards are developed and proved. A test of the refusal itself
    /// asks for a player's game by setting the option to false.
    /// </summary>
    internal static bool ProvingGamesByDefault { get; set; }

    private const string ResourcePrefix = "Majik.Core.CardData.Records.";

    private static readonly Lazy<IReadOnlyDictionary<string, CardRecord>> Loaded =
        new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<IReadOnlyDictionary<string, UnprovedCard>> Unproved =
        new(Judge, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Every record shipped in this assembly, by card name.</summary>
    public static IReadOnlyDictionary<string, CardRecord> All => Loaded.Value;

    /// <summary>
    /// Why the card of this name is refused as not proved; null when it is
    /// proved, has no definition (other rules judge it), or is not a card of
    /// the pool (a token, a hand-made card). A front face's name or a
    /// reprint's name answers for its card.
    /// </summary>
    public static UnprovedCard? UnprovedOf(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var unproved = Unproved.Value;
        if (unproved.TryGetValue(name, out var direct)) return direct;
        // Asked for every card of every snapshot: a name that is no card's own
        // (a token's, a front face's) costs the pool a walk of its rows, so the
        // answer is kept. The names are those of the pool and of tokens.
        return ByOtherName.GetOrAdd(name, static (asked, verdicts) =>
            EmbeddedCardRepository.Shared.GetByName(asked) is { } row ? verdicts.GetValueOrDefault(row.Name) : null, unproved);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, UnprovedCard?> ByOtherName = new(StringComparer.Ordinal);

    /// <summary>The cards of the pool that have a definition: the ones this rule judges.</summary>
    public static IEnumerable<CardEntity> CardsWithADefinition() =>
        EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => EmbeddedCardRepository.HasFactory(row.Name));

    /// <summary>
    /// The verdict for one card against its record: null when every printed
    /// line of the record is proved and the record was made from this text.
    /// </summary>
    public static UnprovedCard? Judge(CardEntity row, CardRecord? record)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (record is null) return new(row.Name, [], "it has no record of proofs");
        if (!string.Equals(record.TextHash, TextHash(row), StringComparison.Ordinal))
            return new(row.Name, [], "its printed text changed after it was proved");
        var open = record.Lines.Where(l => !l.IsProved).Select(l => l.Line).ToList();
        if (record.Lines.Count == 0) return new(row.Name, [], "its record lists no printed line");
        if (open.Count == 0) return null;
        return new(row.Name, open, (open.Count == 1 ? "line " : "lines ") + string.Join(", ", open) + " not proved");
    }

    /// <summary>
    /// The hash of everything printed on the card that a line is read from:
    /// name, mana cost, type line, power, toughness, loyalty and rules text,
    /// of the card and of each of its faces. 16 hex digits of SHA-256.
    /// </summary>
    public static string TextHash(CardEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var text = new StringBuilder();
        void Add(string? field) => text.Append(field ?? "").Append('\u001f');
        void AddAll(string? name, string? manaCost, string? typeLine, string? power, string? toughness, int? loyalty, string? oracle)
        {
            Add(name);
            Add(manaCost);
            Add(typeLine);
            Add(power);
            Add(toughness);
            Add(loyalty?.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Add(oracle?.ReplaceLineEndings("\n"));
            text.Append('\u001e');
        }
        AddAll(row.Name, row.ManaCost, row.TypeLine, row.Power, row.Toughness, row.Loyalty, row.OracleText);
        foreach (var face in row.Faces)
            AddAll(face.Name, face.ManaCost, face.TypeLine, face.Power, face.Toughness, face.Loyalty, face.OracleText);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    /// <summary>The record's file name: the card's name in lower case, every
    /// run of other characters a hyphen ("Urza's Saga" is <c>urza-s-saga.tsv</c>).</summary>
    public static string FileName(string card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var slug = new StringBuilder(card.Length);
        foreach (var c in card.Normalize(NormalizationForm.FormD))
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9') slug.Append(c);
            else if (c is >= 'A' and <= 'Z') slug.Append(char.ToLowerInvariant(c));
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        }
        return slug.ToString().TrimEnd('-') + ".tsv";
    }

    /// <summary>The record as its file holds it.</summary>
    public static string Format(CardRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var sb = new StringBuilder();
        sb.Append(Header).Append('\n');
        sb.Append(record.Card).Append('\t').Append(HashRow).Append('\t').Append(record.TextHash).Append("\t\n");
        foreach (var line in record.Lines)
        {
            sb.Append(record.Card).Append('\t').Append(line.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\t')
                .Append(line.IsProved ? string.Join(", ", line.ProvedBy) : "-").Append('\t')
                .Append(line.Text.Replace('\n', ' ').Replace('\t', ' ')).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Reads a record file.</summary>
    /// <exception cref="FormatException">The text is not a record.</exception>
    public static CardRecord Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var rows = text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (rows.Length < 2 || rows[0] != Header) throw new FormatException("A card record starts with the header row.");
        string? card = null;
        string? hash = null;
        var lines = new List<CardRecordLine>();
        foreach (var row in rows.Skip(1))
        {
            var cells = row.Split('\t');
            if (cells.Length != 4) throw new FormatException($"A card record row has four columns: '{row}'.");
            card ??= cells[0];
            if (cells[0] != card) throw new FormatException($"A card record is of one card: '{card}' and '{cells[0]}'.");
            if (cells[1] == HashRow)
            {
                hash = cells[2];
                continue;
            }
            if (!int.TryParse(cells[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
                throw new FormatException($"A card record line has a number: '{row}'.");
            var proofs = cells[2] == "-"
                ? []
                : cells[2].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            lines.Add(new CardRecordLine(number, proofs, cells[3]));
        }
        if (card is null || hash is null) throw new FormatException("A card record names its card and its hash.");
        return new CardRecord(card, hash, lines);
    }

    private static IReadOnlyDictionary<string, CardRecord> Load()
    {
        var assembly = typeof(CardRecords).Assembly;
        var records = new Dictionary<string, CardRecord>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var record = Parse(reader.ReadToEnd());
            if (!records.TryAdd(record.Card, record))
                throw new InvalidOperationException($"Two card records are of {record.Card}.");
        }
        return records;
    }

    private static IReadOnlyDictionary<string, UnprovedCard> Judge()
    {
        var records = All;
        var unproved = new Dictionary<string, UnprovedCard>(StringComparer.Ordinal);
        foreach (var row in CardsWithADefinition())
        {
            if (Judge(row, records.GetValueOrDefault(row.Name)) is { } why) unproved[row.Name] = why;
        }
        return unproved;
    }
}
