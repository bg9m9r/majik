using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;

namespace Majik.Console.Commands;

/// <summary>
/// Streams a Scryfall bulk card export (JSON Lines or a JSON array, gzipped or
/// not), filters down to the cards of the pool (<see cref="CardPoolRule"/>),
/// dedupes by card name, and writes the canonical <c>Majik.Core/CardData/Embedded/modern-cards.json.gz</c>
/// seed consumed by <see cref="EmbeddedCardRepository"/> (format:
/// <see cref="CardSeed"/>). With <c>--diff</c> it also reports what changed
/// against an older seed (<see cref="SeedDiff"/>).
///
/// ## Dedupe rule
///
/// One row per distinct card name. When Scryfall ships multiple printings
/// for the same name, the printing with the highest <c>released_at</c>
/// (lexicographic ISO date) wins; ties fall back to first-seen order.
/// Rationale: most-recent reprint usually carries the cleanest oracle text
/// (errata + templating updates). Documented here + in the CLI help so the
/// next regeneration matches.
///
/// ## Set history
///
/// <c>firstSet</c> / <c>firstReleased</c> / <c>latestSet</c> are taken over
/// every printing of the card's Oracle id, not only the winning one; paper
/// counts before digital. The latest printing is the newest of any product.
/// The first is the earliest in a core set, expansion or draft set; failing
/// that in another product; failing that in a promo set. Date alone would name
/// the wrong release: Scryfall dates preview promos weeks before their set,
/// and some box products before the sets they reprint. A masters set counts as
/// another product: it only reprints, so it never brings a card.
///
/// ## New rows
///
/// A row the previous seed does not have records the date of this run in
/// <c>joinedPool</c>, and keeps it in later runs; the engine does not play such
/// a card until it has a card definition (<c>NewCards</c>, #4633).
///
/// ## What gets dropped
///
/// <list type="bullet">
/// <item>A card no supported format lets into a deck (<see cref="CardPoolRule"/>:
/// legal or restricted in none of Commander, Modern, Vintage, Standard, Pioneer,
/// Pauper, Legacy); #5428.</item>
/// <item>Tokens / emblems / cards without a printed <c>name</c>.</item>
/// <item>A sticker sheet (type line <c>Stickers</c>): it is no card and has no
/// characteristics (CR 123.2), so it is no card of any deck and its name is no
/// card name a player may choose (CR 201.4), whatever legality the input gives it.</item>
/// <item>A new row for a reversible printing ("A // A", no characteristics of
/// its own) of a card that has an ordinary row. Those the previous seed has
/// stay until #4642.</item>
/// </list>
///
/// A card banned in one supported format and legal or restricted in another stays (#4677).
///
/// ## Legalities
///
/// Every format Scryfall reports for the card, without the <c>not_legal</c>
/// ones. Scryfall rates a format per card, except one that goes by printing
/// (<c>oldschool</c>), so the printings of an Oracle id are put together: a
/// card is in a format when any printing of it is.
/// </summary>
public static class ExportModernCardsCommand
{
    /// <summary>Default output path relative to the repo root — matches the
    /// EmbeddedResource <c>Include</c> in <c>Majik.Core.csproj</c>.</summary>
    public const string DefaultOutputPath =
        "Majik.Core/CardData/Embedded/modern-cards.json.gz";

    /// <summary>The type line the input gives a sticker sheet, which the pool
    /// leaves out (CR 123.2: "Sticker sheets are not cards").</summary>
    internal const string StickerSheetTypeLine = "Stickers";

    /// <summary>Where <c>--diff</c> writes, without the <c>.md</c> / <c>.tsv</c> extension.</summary>
    public const string DefaultReportPath = "seed-diff";

    /// <param name="DiffAgainst">Older seed to report changes against.</param>
    /// <param name="ReportPath">Report path without extension.</param>
    /// <param name="FieldsOnly">Seed whose cards and printed fields are kept
    /// as they are; only the descriptive fields come from the bulk file.</param>
    internal sealed record Options(
        string? DiffAgainst = null,
        string ReportPath = DefaultReportPath,
        string? FieldsOnly = null);

    /// <summary>Cards the verification step asserts a fragment of oracle
    /// text for. Defaults guard the canonical pool — overridable
    /// for unit tests that drive the exporter with a synthetic input
    /// missing some of these names.</summary>
    internal static readonly IReadOnlyList<(string Name, string MustContain)>
        DefaultCanonicalSanityChecks = new (string, string)[]
        {
            ("Lightning Bolt", "3 damage"),
            ("Forest",         "{G}"),
            ("Mountain",       "{R}"),
        };

    /// <summary>The command line after <c>export-modern-cards</c>.</summary>
    public static Task<int> RunAsync(string[] args, TextWriter? log = null)
    {
        log ??= System.Console.Out;
        if (args is ["--filter-seed", var seedPath, ..] && args.Length <= 3)
            return Task.FromResult(FilterSeed(seedPath, args.ElementAtOrDefault(2) ?? seedPath, log));

        var positional = new List<string>();
        var options = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(arg);
                continue;
            }

            var value = i + 1 < args.Length ? args[++i] : null;
            Options? next = (arg, value) switch
            {
                (_, null) => null,
                ("--diff", _) => options with { DiffAgainst = value },
                ("--report", _) => options with { ReportPath = value },
                ("--fields-only", _) => options with { FieldsOnly = value },
                _ => null,
            };
            if (next is null)
            {
                log.WriteLine($"error: bad option: {arg} {value}");
                return Task.FromResult(1);
            }
            options = next;
        }

        if (positional.Count is < 1 or > 2)
        {
            log.WriteLine(HelpText);
            return Task.FromResult(1);
        }

        return RunAsync(
            positional[0], positional.ElementAtOrDefault(1), log,
            DefaultCanonicalSanityChecks, options);
    }

    public static Task<int> RunAsync(
        string scryfallBulkPath,
        string? outputPath = null,
        TextWriter? log = null)
        => RunAsync(scryfallBulkPath, outputPath, log, DefaultCanonicalSanityChecks);

    internal static Task<int> RunAsync(
        string scryfallBulkPath,
        string? outputPath,
        TextWriter? log,
        IReadOnlyList<(string Name, string MustContain)> canonicalSanityChecks,
        Options? options = null)
        => Task.FromResult(Run(
            scryfallBulkPath, outputPath ?? DefaultOutputPath, log ?? System.Console.Out,
            canonicalSanityChecks, options ?? new Options()));

    private static int Run(
        string scryfallBulkPath,
        string outputPath,
        TextWriter log,
        IReadOnlyList<(string Name, string MustContain)> canonicalSanityChecks,
        Options options)
    {
        foreach (var input in new[] { scryfallBulkPath, options.DiffAgainst, options.FieldsOnly })
        {
            if (input is null || File.Exists(input)) continue;
            log.WriteLine($"error: input not found: {input}");
            return 1;
        }

        // Read the old seeds before anything is written: the output path is
        // usually the very seed being compared against.
        var diffRows = options.DiffAgainst is { } d ? CardSeed.ReadFile(d) : null;
        var baseRows = options.FieldsOnly is { } f ? CardSeed.ReadFile(f) : null;
        var previous = diffRows ?? baseRows
            ?? (File.Exists(outputPath) ? CardSeed.ReadFile(outputPath) : null);

        long inputBytes = new FileInfo(scryfallBulkPath).Length;
        log.WriteLine(
            $"reading {scryfallBulkPath} ({inputBytes / (1024 * 1024)} MB)...");

        var stats = new ExportStats();
        var pool = Collect(
            scryfallBulkPath,
            baseRows?.Select(r => r.ScryfallId ?? "").ToHashSet(StringComparer.Ordinal),
            stats);

        log.WriteLine($"  {stats.TotalSeen} cards seen, {stats.Kept} pool printings kept");
        log.WriteLine($"  {stats.DuplicateReplacements} dedupe replacements, {stats.DuplicateSkipped} dedupe skips");
        log.WriteLine($"  {pool.ByName.Count} distinct names");

        var problems = new List<string>();
        var rows = baseRows is null
            ? SelectRows(pool, previous)
            : AddFields(baseRows, pool, problems);

        // Checked before writing, so bad input never replaces the seed.
        foreach (var row in rows)
        {
            if (row.OracleId is null || row.FirstSet is null || row.FirstReleased is null
                || row.LatestSet is null || row.Layout is null || row.Legalities is not { Count: > 0 })
                problems.Add($"{row.Name}: no oracle id, set, release date, layout or legality in the input");
        }
        if (problems.Count > 0) return Fail(log, problems);

        log.WriteLine($"  {rows.Count} rows, {rows.Count(r => r.Legalities!.GetValueOrDefault("modern") == "banned")} banned in Modern, " +
            $"{rows.Count(r => EmbeddedCardRepository.HasFactory(r.Name))} with a card definition");

        var outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        long oldBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
        long preGzipBytes = CardSeed.WriteFile(outputPath, rows);
        long postGzipBytes = new FileInfo(outputPath).Length;
        log.WriteLine(
            $"wrote {outputPath} — {preGzipBytes:N0} B JSON → {postGzipBytes:N0} B gzipped " +
            $"({(double)postGzipBytes / preGzipBytes:P1} ratio" +
            (oldBytes > 0 ? $"; was {oldBytes:N0} B gzipped)" : ")"));

        // ---------- verification ----------
        log.WriteLine("verifying round-trip via EmbeddedCardRepository...");
        var written = CardSeed.ToEntities(CardSeed.ReadFile(outputPath));
        foreach (var row in written.Where(row => row.FaceImportDiagnostic is not null))
            log.WriteLine($"unmapped printing: {row.FaceImportDiagnostic}");
        var repo = new EmbeddedCardRepository(() => written);

        if (repo.Count != rows.Count)
            problems.Add($"repo.Count={repo.Count}, expected {rows.Count}");

        foreach (var (name, mustContain) in canonicalSanityChecks)
        {
            var hit = repo.GetByName(name);
            if (hit == null)
            {
                problems.Add($"{name}: missing from round-trip");
                continue;
            }
            if (hit.OracleText == null
                || !hit.OracleText.Contains(mustContain, StringComparison.Ordinal))
            {
                problems.Add(
                    $"{name}: oracle text missing expected fragment '{mustContain}' " +
                    $"(got: {Truncate(hit.OracleText, 80)})");
            }
        }

        if (problems.Count > 0) return Fail(log, problems);
        log.WriteLine("verification OK.");

        if (diffRows is not null)
        {
            var diff = SeedDiff.Compare(diffRows, rows, EmbeddedCardRepository.HasFactory);
            var reportDir = Path.GetDirectoryName(options.ReportPath);
            if (!string.IsNullOrEmpty(reportDir)) Directory.CreateDirectory(reportDir);
            File.WriteAllText(options.ReportPath + ".md", diff.ToMarkdown());
            File.WriteAllText(options.ReportPath + ".tsv", diff.ToTsv());
            log.WriteLine($"{diff.Summary}");
            log.WriteLine($"wrote {options.ReportPath}.md and {options.ReportPath}.tsv");
        }

        return 0;
    }

    /// <summary>Applies <see cref="CardPoolRule"/> to an existing seed from the
    /// legalities it already stores, with no new Scryfall download (#5428).
    /// Every other field of a kept row is written as it was.</summary>
    internal static int FilterSeed(string seedPath, string outputPath, TextWriter log)
    {
        if (!File.Exists(seedPath))
        {
            log.WriteLine($"error: input not found: {seedPath}");
            return 1;
        }

        var rows = CardSeed.ReadFile(seedPath);
        var kept = rows.Where(r => CardPoolRule.Keeps(r.Legalities)).ToList();
        foreach (var row in rows.Where(r => !CardPoolRule.Keeps(r.Legalities)))
            log.WriteLine($"removed: {row.Name}");
        CardSeed.WriteFile(outputPath, kept);
        log.WriteLine($"{rows.Count} rows, {rows.Count - kept.Count} removed, {kept.Count} kept; wrote {outputPath}");
        return 0;
    }

    private static int Fail(TextWriter log, List<string> problems)
    {
        log.WriteLine($"verification FAILED ({problems.Count}):");
        foreach (var p in problems.Take(50)) log.WriteLine("  - " + p);
        return 1;
    }

    // ----- rows -----

    private static List<CardSeedRow> SelectRows(ScryfallPool pool, IReadOnlyList<CardSeedRow>? previous)
    {
        var hadName = (previous ?? []).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);

        var ordinary = pool.ByName.Values
            .Where(r => r.Card.Layout != ReversibleLayout)
            .Select(r => r.Card.OracleId)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        bool NewDuplicate(CardSeedRow row) =>
            row.Layout == ReversibleLayout && !hadName.Contains(row.Name)
            && row.OracleId is { } id && ordinary.Contains(id);

        return pool.ByName.Values
            .Select(r => r.Card)
            .Where(r => !NewDuplicate(r))
            .OrderBy(r => r.Name, StringComparer.Ordinal)
            .Select(pool.WithHistory)
            .Select(JoinedPoolFrom(previous))
            .ToList();
    }

    private const string ReversibleLayout = "reversible_card";

    /// <summary>Stamps <see cref="CardSeedRow.JoinedPool"/>: kept from the
    /// previous row (matched by name, else by Oracle id, so a renamed card is
    /// not new), today's date for a card that has none. With no previous seed
    /// there is nothing to be new against.</summary>
    private static Func<CardSeedRow, CardSeedRow> JoinedPoolFrom(IReadOnlyList<CardSeedRow>? previous)
    {
        if (previous is null) return row => row;

        var byName = previous.ToLookup(r => r.Name, StringComparer.Ordinal);
        var byOracleId = previous.Where(r => r.OracleId is not null)
            .ToLookup(r => r.OracleId!, StringComparer.Ordinal);
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return row =>
        {
            var old = byName[row.Name].FirstOrDefault()
                      ?? (row.OracleId is { } id ? byOracleId[id].FirstOrDefault() : null);
            return row with { JoinedPool = old is null ? today : old.JoinedPool };
        };
    }

    /// <summary>The <c>--fields-only</c> rows: <paramref name="baseRows"/>
    /// unchanged but for the descriptive fields, taken from the same printing
    /// (or, if it is gone, the same name).</summary>
    private static List<CardSeedRow> AddFields(
        IReadOnlyList<CardSeedRow> baseRows, ScryfallPool pool, List<string> problems)
    {
        var rows = new List<CardSeedRow>(baseRows.Count);
        foreach (var row in baseRows)
        {
            var source = pool.ById.GetValueOrDefault(row.ScryfallId ?? "")
                         ?? pool.ByName.GetValueOrDefault(row.Name);
            if (source is null)
            {
                problems.Add($"{row.Name}: not in the input");
                continue;
            }
            rows.Add(pool.WithHistory(row with
            {
                OracleId = source.Card.OracleId,
                Layout = source.Card.Layout,
                Keywords = source.Card.Keywords,
                Legalities = source.Card.Legalities,
                Faces = source.Card.Faces,
            }));
        }
        return rows;
    }

    // ----- streaming -----

    private static ScryfallPool Collect(
        string path, IReadOnlySet<string>? wantedIds, ExportStats stats)
    {
        var pool = new ScryfallPool();
        foreach (var row in StreamPoolRows(path, stats))
        {
            stats.Kept++;
            pool.AddPrinting(row);
            if (row.Card.ScryfallId is { } id && wantedIds?.Contains(id) == true)
                pool.ById[id] = row;

            if (!pool.ByName.TryGetValue(row.Card.Name, out var existing))
            {
                pool.ByName[row.Card.Name] = row;
            }
            else if (PrefersReplacement(existing.Printing.Released, row.Printing.Released))
            {
                pool.ByName[row.Card.Name] = row;
                stats.DuplicateReplacements++;
            }
            else
            {
                stats.DuplicateSkipped++;
            }
        }
        return pool;
    }

    private static IEnumerable<ExportRow> StreamPoolRows(string path, ExportStats stats)
    {
        foreach (var handle in StreamCards(path))
        {
            using (handle)
            {
                stats.TotalSeen++;
                var row = ProjectIfInPool(handle.Document.RootElement);
                if (row != null) yield return row;
            }
        }
    }

    /// <summary>The card objects of a bulk file. Scryfall publishes JSON Lines
    /// (one card per line); older downloads are one JSON array. Either may be
    /// gzipped.</summary>
    private static IEnumerable<CardDocumentHandle> StreamCards(string path)
    {
        if (StartsWithArray(path))
        {
            using var input = OpenInput(path);
            var pump = new ScryfallObjectPump(input);
            while (pump.TryReadNextCardObject(out var handle)) yield return handle;
            yield break;
        }

        using var reader = new StreamReader(OpenInput(path));
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            yield return new CardDocumentHandle(JsonDocument.Parse(line));
        }
    }

    private static Stream OpenInput(string path)
    {
        var file = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[2];
        bool gzipped = file.ReadAtLeast(magic, 2, throwOnEndOfStream: false) == 2
                       && magic[0] == 0x1f && magic[1] == 0x8b;
        file.Position = 0;
        return gzipped ? new GZipStream(file, CompressionMode.Decompress) : file;
    }

    private static bool StartsWithArray(string path)
    {
        using var input = OpenInput(path);
        int next;
        do next = input.ReadByte();
        while (next is ' ' or '\t' or '\r' or '\n');
        return next == '[';
    }

    /// <summary>Stream-decoder for a Scryfall <c>all-cards.json</c> array.
    /// Skips the opening <c>[</c>, then on each call materializes the next
    /// element into a standalone <see cref="JsonDocument"/>. Buffer grows
    /// on demand for any card whose JSON exceeds the initial window.</summary>
    internal sealed class ScryfallObjectPump
    {
        internal const int DefaultInitialBufferSize = 64 * 1024;
        private readonly Stream _input;
        private byte[] _buffer;
        private int _bufferEnd;
        private bool _isEof;
        private bool _arrayStarted;
        private bool _arrayClosed;
        private JsonReaderState _state = new(new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });

        public ScryfallObjectPump(Stream input)
            : this(input, DefaultInitialBufferSize) { }

        /// <summary>Test hook: small initial buffer forces the
        /// boundary-crossing + grow paths on payloads the production
        /// 64 KB window would swallow whole.</summary>
        internal ScryfallObjectPump(Stream input, int initialBufferSize)
        {
            if (initialBufferSize < 16)
                throw new ArgumentOutOfRangeException(nameof(initialBufferSize),
                    "buffer must hold at least the opening '[' plus a small card prefix");
            _input = input;
            _buffer = new byte[initialBufferSize];
        }

        public bool TryReadNextCardObject(out CardDocumentHandle handle)
        {
            handle = default!;
            if (_arrayClosed) return false;

            while (true)
            {
                if (!_arrayStarted)
                {
                    EnsureBufferLoaded();
                    var openReader = new Utf8JsonReader(
                        _buffer.AsSpan(0, _bufferEnd), _isEof, _state);
                    if (!openReader.Read())
                    {
                        if (_isEof)
                            throw new InvalidOperationException("empty Scryfall input");
                        GrowOrAdvance(0);
                        continue;
                    }
                    if (openReader.TokenType != JsonTokenType.StartArray)
                        throw new InvalidOperationException(
                            "Scryfall bulk input is not a JSON array at the root.");
                    Advance(openReader.BytesConsumed, openReader.CurrentState);
                    _arrayStarted = true;
                }

                EnsureBufferLoaded();
                var reader = new Utf8JsonReader(
                    _buffer.AsSpan(0, _bufferEnd), _isEof, _state);
                if (!reader.Read())
                {
                    if (_isEof) { _arrayClosed = true; return false; }
                    GrowOrAdvance(0);
                    continue;
                }

                if (reader.TokenType == JsonTokenType.EndArray)
                {
                    Advance(reader.BytesConsumed, reader.CurrentState);
                    _arrayClosed = true;
                    return false;
                }

                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    // Defensive: ignore any unexpected token (commas are
                    // already absorbed by the reader between elements).
                    Advance(reader.BytesConsumed, reader.CurrentState);
                    continue;
                }

                // We're sitting on a card-object start. Walk balanced
                // braces to find its end within the current buffer. If
                // not present, refill / grow and try again — _state is
                // intentionally not advanced so the next iteration sees
                // the same StartObject.
                long startOffset = reader.TokenStartIndex;
                int depth = 1;
                long endExclusive = -1;
                while (depth > 0 && reader.Read())
                {
                    switch (reader.TokenType)
                    {
                        case JsonTokenType.StartObject:
                        case JsonTokenType.StartArray:
                            depth++;
                            break;
                        case JsonTokenType.EndObject:
                        case JsonTokenType.EndArray:
                            depth--;
                            if (depth == 0) endExclusive = reader.BytesConsumed;
                            break;
                    }
                }

                if (endExclusive < 0)
                {
                    if (_isEof)
                        throw new InvalidOperationException(
                            "Scryfall bulk input ended mid-card object.");
                    // Preserve the entire partial-object prefix (including
                    // any inter-element whitespace / comma before the
                    // StartObject at startOffset) so the saved _state — which
                    // still reflects "between array elements" — stays aligned
                    // with buffer[0]. Dropping bytes before startOffset would
                    // skip the comma the reader's state machine expects,
                    // surfacing later as "'{' is invalid after a value".
                    GrowOrAdvance(0);
                    continue;
                }

                // Materialize a private copy of just this object's bytes.
                var slice = _buffer.AsSpan(
                    (int)startOffset, (int)(endExclusive - startOffset)).ToArray();
                var doc = JsonDocument.Parse(slice);
                handle = new CardDocumentHandle(doc);
                Advance(endExclusive, reader.CurrentState);
                return true;
            }
        }

        private void EnsureBufferLoaded()
        {
            if (_isEof || _bufferEnd > 0) return;
            int read = _input.Read(_buffer, 0, _buffer.Length);
            _bufferEnd = read;
            if (read == 0) _isEof = true;
        }

        private void Advance(long consumed, JsonReaderState newState)
        {
            int c = (int)consumed;
            int remaining = _bufferEnd - c;
            if (remaining > 0)
                Buffer.BlockCopy(_buffer, c, _buffer, 0, remaining);
            _bufferEnd = remaining;
            _state = newState;
            if (!_isEof) RefillTail();
        }

        /// <summary>Called when the reader couldn't finish a token within
        /// the current buffer. Compacts unread bytes to the front (starting
        /// at <paramref name="keepFromOffset"/>) and either reads more from
        /// the stream or, if the buffer is already full of one unfinished
        /// object, grows it.</summary>
        private void GrowOrAdvance(int keepFromOffset)
        {
            if (keepFromOffset > 0)
            {
                int remaining = _bufferEnd - keepFromOffset;
                Buffer.BlockCopy(_buffer, keepFromOffset, _buffer, 0, remaining);
                _bufferEnd = remaining;
            }

            if (_isEof) return;

            if (_bufferEnd == _buffer.Length)
            {
                // One card is larger than the buffer — grow it.
                Array.Resize(ref _buffer, _buffer.Length * 2);
            }
            RefillTail();
        }

        private void RefillTail()
        {
            int space = _buffer.Length - _bufferEnd;
            if (space == 0) return;
            int read = _input.Read(_buffer, _bufferEnd, space);
            if (read == 0) _isEof = true;
            else _bufferEnd += read;
        }
    }

    /// <summary>Owned <see cref="JsonDocument"/> handle so callers can
    /// dispose deterministically. Disposing releases the document's
    /// pooled buffers.</summary>
    internal readonly struct CardDocumentHandle : IDisposable
    {
        public JsonDocument Document { get; }
        public CardDocumentHandle(JsonDocument doc) { Document = doc; }
        public void Dispose() => Document?.Dispose();
    }

    /// <summary>Test entry point: streams every card object out of
    /// <paramref name="input"/> using an arbitrarily small buffer so the
    /// grow + boundary-crossing branches in <see cref="ScryfallObjectPump"/>
    /// are exercised. Returns the raw card JSON strings — name extraction
    /// is delegated to the caller so the assertion stays close to the
    /// actual bytes that crossed the boundary.</summary>
    internal static List<string> StreamCardJsonForTesting(
        Stream input, int initialBufferSize)
    {
        var pump = new ScryfallObjectPump(input, initialBufferSize);
        var results = new List<string>();
        while (pump.TryReadNextCardObject(out var handle))
        {
            using (handle)
            {
                results.Add(handle.Document.RootElement.GetRawText());
            }
        }
        return results;
    }

    internal static ExportRow? ProjectIfInPool(JsonElement card)
    {
        var name = TryGetString(card, "name");
        if (string.IsNullOrWhiteSpace(name)) return null;

        // CR 123.2 — a sticker sheet is not a card (#4882).
        if (TryGetString(card, "type_line") == StickerSheetTypeLine) return null;

        if (!card.TryGetProperty("legalities", out var legalities)
            || legalities.ValueKind != JsonValueKind.Object) return null;
        var projected = ProjectLegalities(legalities);
        if (!CardPoolRule.Keeps(projected)) return null;

        var faces = card.TryGetProperty("card_faces", out var f) && f.ValueKind == JsonValueKind.Array
            ? f.EnumerateArray().ToList()
            : null;

        var row = new CardSeedRow
        {
            Name = name,
            ManaCost = TryGetString(card, "mana_cost"),
            TypeLine = TryGetString(card, "type_line"),
            OracleText = TryGetString(card, "oracle_text"),
            Power = TryGetString(card, "power"),
            Toughness = TryGetString(card, "toughness"),
            Loyalty = TryGetIntFromMaybeString(card, "loyalty"),
            Colors = TryGetStringArrayAsJson(card, "colors"),
            ColorIndicator = TryGetStringList(card, "color_indicator"),
            Defense = TryGetIntFromMaybeString(card, "defense"),
            ColorIdentity = TryGetStringArrayAsJson(card, "color_identity"),
            Cmc = TryGetIntFromNumber(card, "cmc"),
            ScryfallId = TryGetString(card, "id"),
            // A reversible card carries its Oracle id on the faces.
            OracleId = TryGetString(card, "oracle_id")
                       ?? (faces is [var first, ..] ? TryGetString(first, "oracle_id") : null),
            Layout = TryGetString(card, "layout"),
            Keywords = TryGetStringList(card, "keywords") ?? [],
            Legalities = projected,
            Faces = faces is { Count: > 1 } ? faces.Select(ProjectFace).ToList() : null,
        };

        return new ExportRow(row, new Printing(
            Set: TryGetString(card, "set"),
            Released: TryGetString(card, "released_at") ?? "",
            Digital: IsTrue(card, "digital"),
            SetRank: SetRank(TryGetString(card, "set_type"))));
    }

    private static SortedDictionary<string, string> ProjectLegalities(JsonElement legalities)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var format in legalities.EnumerateObject())
        {
            if (format.Value.ValueKind == JsonValueKind.String
                && format.Value.GetString() is { } status && status != "not_legal")
                map[format.Name] = status;
        }
        return map;
    }

    private static CardEntityFace ProjectFace(JsonElement face) => new(
        Name: TryGetString(face, "name") ?? "",
        ManaCost: TryGetString(face, "mana_cost") is { Length: > 0 } cost ? cost : null,
        TypeLine: TryGetString(face, "type_line"),
        OracleText: TryGetString(face, "oracle_text"),
        Power: TryGetString(face, "power"),
        Toughness: TryGetString(face, "toughness"),
        Loyalty: TryGetIntFromMaybeString(face, "loyalty"),
        Colors: TryGetStringList(face, "colors"),
        ColorIndicator: TryGetStringList(face, "color_indicator"),
        Defense: TryGetIntFromMaybeString(face, "defense"));

    /// <summary>How well a set names a release: a core set, expansion or
    /// draft set, then another product (a reprint-only masters set among
    /// them), then a promo set.</summary>
    private static int SetRank(string? setType) => setType switch
    {
        "core" or "expansion" or "draft_innovation" => 0,
        "promo" => 2,
        _ => 1,
    };

    private static bool IsTrue(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? TryGetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static int? TryGetIntFromNumber(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetInt32(out var n)
                ? n
                : (int?)Math.Round(v.GetDouble()),
            JsonValueKind.String when int.TryParse(
                v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) => s,
            _ => null,
        };
    }

    private static int? TryGetIntFromMaybeString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt32(out var n) => n,
            JsonValueKind.String when int.TryParse(
                v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) => s,
            _ => null,
        };
    }

    private static List<string>? TryGetStringList(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)
            || v.ValueKind != JsonValueKind.Array) return null;
        var items = new List<string>();
        foreach (var item in v.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String)
                items.Add(item.GetString()!);
        return items;
    }

    private static string? TryGetStringArrayAsJson(JsonElement el, string prop) =>
        TryGetStringList(el, prop) is { } items ? JsonSerializer.Serialize(items) : null;

    /// <summary>Newer release date wins. Empty / missing dates lose to any
    /// dated row; otherwise lexicographic ISO compare is correct.</summary>
    internal static bool PrefersReplacement(string existing, string candidate)
    {
        if (string.IsNullOrEmpty(candidate)) return false;
        if (string.IsNullOrEmpty(existing)) return true;
        return string.CompareOrdinal(candidate, existing) > 0;
    }

    // ----- implemented-name registry -----

    /// <summary>The set of printed names backed by a <c>[CardName]</c>
    /// factory (plus the inline basic-land + vanilla fallbacks):
    /// <see cref="ImplementedCardNames"/>, from which the runtime
    /// <see cref="EmbeddedCardRepository"/> computes its flag. The seed does
    /// not store it.</summary>
    internal static HashSet<string> LoadImplementedNames() =>
        ImplementedCardNames.All.ToHashSet(StringComparer.Ordinal);

    private static string Truncate(string? s, int max)
    {
        if (s == null) return "<null>";
        return s.Length <= max ? s : s.Substring(0, max) + "…";
    }

    public static string HelpText =>
        """
        export-modern-cards <scryfall-bulk-file> [output-path]
            [--diff <old-seed.json.gz>] [--report <path>]
            [--fields-only <seed.json.gz>]
        export-modern-cards --filter-seed <seed.json.gz> [output-path]

          Stream-parses a Scryfall bulk card export (JSON Lines or a JSON
          array, gzipped or not), keeps printings that a supported format
          (Commander, Modern, Vintage, Standard, Pioneer, Pauper, Legacy)
          lets into a deck, legal or restricted (CardPoolRule), stores every
          format's legality, dedupes by card name (preferring the
          printing with the highest released_at), and writes
          Majik.Core/CardData/Embedded/modern-cards.json.gz (or the supplied
          output-path) in the schema consumed by EmbeddedCardRepository.

          --diff    also write <report>.md and <report>.tsv: cards added (by
                    first set) and removed, changed text, type line, cost,
                    power, toughness, loyalty, layout and legality. Cards
                    are matched by Oracle id. <report> is seed-diff by default.
          --filter-seed
                    no bulk file: apply the same rule to that seed's own
                    stored legalities and write it back (or to output-path).
          --fields-only
                    keep that seed's cards and printed fields as they are and
                    take only oracleId, sets, release date, layout, keywords,
                    legalities and faces from the bulk file.

          After writing, the seed is round-tripped through
          EmbeddedCardRepository and sanity-checked (Lightning Bolt, Forest,
          Mountain present). Exits 1 on any verification failure.

          Workflow (the bulk file stays outside the repository; send a
          generic User-Agent):
            uri=$(curl -s -A card-data-fetch/1.0 -H 'Accept: application/json' \
              https://api.scryfall.com/bulk-data \
              | jq -r '.data[] | select(.type=="default_cards") | .jsonl_download_uri')
            curl -A card-data-fetch/1.0 -o /tmp/scryfall.jsonl.gz "$uri"
            seed=Majik.Core/CardData/Embedded/modern-cards.json.gz
            dotnet run --project Majik.Console -- export-modern-cards \
              /tmp/scryfall.jsonl.gz --diff $seed --report /tmp/seed-diff
            git add $seed
        """;

    // ----- internal record shapes -----

    /// <summary>One printing from the bulk file: the row it would make, and
    /// what its set history needs.</summary>
    internal sealed record ExportRow(CardSeedRow Card, Printing Printing);

    internal sealed record Printing(string? Set, string Released, bool Digital, int SetRank);

    private sealed class ScryfallPool
    {
        public Dictionary<string, ExportRow> ByName { get; } = new(StringComparer.Ordinal);

        /// <summary>Only the printings <c>--fields-only</c> asks for.</summary>
        public Dictionary<string, ExportRow> ById { get; } = new(StringComparer.Ordinal);

        private readonly Dictionary<string, (Printing First, Printing Latest)> _history =
            new(StringComparer.Ordinal);

        private readonly Dictionary<string, SortedDictionary<string, string>> _legalities =
            new(StringComparer.Ordinal);

        private void AddLegalities(string id, IReadOnlyDictionary<string, string> printed)
        {
            if (!_legalities.TryGetValue(id, out var merged))
                _legalities[id] = merged = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (format, status) in printed)
            {
                if (!merged.TryGetValue(format, out var held) || Strength(status) > Strength(held))
                    merged[format] = status;
            }

            static int Strength(string status) => status switch
            {
                "banned" => 2,
                "restricted" => 1,
                _ => 0,
            };
        }

        public void AddPrinting(ExportRow row)
        {
            var p = row.Printing;
            if (row.Card.OracleId is { } oracleId) AddLegalities(oracleId, row.Card.Legalities!);
            if (row.Card.OracleId is not { } id || p.Set is null || p.Released.Length == 0) return;
            if (!_history.TryGetValue(id, out var h))
            {
                _history[id] = (p, p);
                return;
            }
            _history[id] = (
                Compare(p, h.First, newestWins: false) < 0 ? p : h.First,
                Compare(p, h.Latest, newestWins: true) < 0 ? p : h.Latest);
        }

        /// <summary><paramref name="row"/> with what every printing of its
        /// card says: the set history and the legalities.</summary>
        public CardSeedRow WithHistory(CardSeedRow row)
        {
            if (row.OracleId is not { } id) return row;
            if (_legalities.TryGetValue(id, out var legalities)) row = row with { Legalities = legalities };
            return _history.TryGetValue(id, out var h)
                ? row with
                {
                    FirstSet = h.First.Set,
                    FirstReleased = h.First.Released,
                    LatestSet = h.Latest.Set,
                }
                : row;
        }

        // Negative when a is the better choice. The first printing goes by set
        // rank and then date, the latest by date and then rank. The set code
        // last, so the result does not depend on the order of the file.
        private static int Compare(Printing a, Printing b, bool newestWins)
        {
            int c = a.Digital.CompareTo(b.Digital);
            if (c != 0) return c;
            int byRank = a.SetRank.CompareTo(b.SetRank);
            int byDate = newestWins
                ? string.CompareOrdinal(b.Released, a.Released)
                : string.CompareOrdinal(a.Released, b.Released);
            var (major, minor) = newestWins ? (byDate, byRank) : (byRank, byDate);
            if (major != 0) return major;
            return minor != 0 ? minor : string.CompareOrdinal(a.Set, b.Set);
        }
    }

    internal sealed class ExportStats
    {
        public int TotalSeen;
        public int Kept;
        public int DuplicateReplacements;
        public int DuplicateSkipped;
    }
}
