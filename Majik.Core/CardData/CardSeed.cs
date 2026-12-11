using System.Collections.Frozen;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Majik.Core.CardData;

/// <summary>
/// The format of <c>CardData/Embedded/modern-cards.json.gz</c>: a gzipped JSON
/// array of <see cref="CardSeedRow"/>. The one definition both sides use,
/// <see cref="EmbeddedCardRepository"/> to read it and
/// <c>Majik.Console export-modern-cards</c> to write it.
/// </summary>
internal static class CardSeed
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static List<CardSeedRow> Read(Stream gzipped)
    {
        using var gz = new GZipStream(gzipped, CompressionMode.Decompress, leaveOpen: true);
        return JsonSerializer.Deserialize<List<CardSeedRow>>(gz, Options)
            ?? throw new InvalidOperationException("Card seed deserialized to null.");
    }

    public static List<CardSeedRow> ReadFile(string path)
    {
        using var file = File.OpenRead(path);
        return Read(file);
    }

    /// <summary>Writes the seed and returns the size of its JSON before gzip.</summary>
    public static long WriteFile(string path, IReadOnlyList<CardSeedRow> rows)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(rows, Options);
        using var file = File.Create(path);
        using var gz = new GZipStream(file, CompressionLevel.SmallestSize);
        gz.Write(json);
        return json.Length;
    }

    /// <summary>The rows as the entities the engine reads, with
    /// <see cref="CardEntity.IsImplemented"/> computed from the card registry.
    /// Strings that repeat across the pool (set codes, dates, layouts,
    /// keywords) and the few hundred distinct legality maps are shared, so the
    /// one in-memory pool holds each once.</summary>
    public static List<CardEntity> ToEntities(IReadOnlyList<CardSeedRow> rows)
    {
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        string? Share(string? value)
        {
            if (value is null) return null;
            if (shared.TryGetValue(value, out var hit)) return hit;
            shared.Add(value, value);
            return value;
        }

        var legalities = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        IReadOnlyDictionary<string, string> ShareMap(IReadOnlyDictionary<string, string> map)
        {
            var key = string.Join(';', map.Select(kv => kv.Key + ":" + kv.Value));
            if (legalities.TryGetValue(key, out var hit)) return hit;
            hit = map.ToFrozenDictionary(kv => Share(kv.Key)!, kv => Share(kv.Value)!, StringComparer.Ordinal);
            legalities.Add(key, hit);
            return hit;
        }

        var entities = new List<CardEntity>(rows.Count);
        foreach (var row in rows)
        {
            var entity = row.ToEntity();
            entity.FirstSet = Share(entity.FirstSet);
            entity.FirstReleased = Share(entity.FirstReleased);
            entity.LatestSet = Share(entity.LatestSet);
            entity.Layout = Share(entity.Layout);
            entity.Legalities = ShareMap(entity.Legalities);
            entity.JoinedPool = Share(entity.JoinedPool);
            if (entity.ScryfallKeywords.Count > 0)
                entity.ScryfallKeywords = entity.ScryfallKeywords.Select(k => Share(k)!).ToArray();
            entities.Add(EmbeddedCardRepository.DeriveImplemented(entity));
        }
        var ordinary = entities.Where(row => row.Layout != "reversible_card" && row.OracleId is not null)
            .ToLookup(row => row.OracleId, StringComparer.Ordinal);
        foreach (var alias in entities.Where(row => row.Layout == "reversible_card"))
        {
            var candidates = ordinary[alias.OracleId].ToList();
            if (candidates.Count != 1)
            {
                alias.FaceImportDiagnostic = $"{alias.Name}: expected one canonical Oracle row, found {candidates.Count}.";
                continue;
            }
            var canonical = candidates[0];
            IEnumerable<string> names = canonical.Faces.Count == 0 ? [canonical.Name, canonical.Name] : canonical.Faces.Select(f => f.Name);
            if (!alias.Faces.Select(f => f.Name).SequenceEqual(names, StringComparer.Ordinal))
            {
                alias.FaceImportDiagnostic = $"{alias.Name}: source face ordinals do not match {canonical.Name}.";
                continue;
            }
            alias.CanonicalRow = canonical;
        }
        MeldPairs.Link(entities);
        return entities;
    }
}

/// <summary>One card name of the seed. Property order is the order in the
/// file. There is no "implemented" column: that is computed at load.</summary>
internal sealed record CardSeedRow
{
    public string Name { get; init; } = "";
    public string? ManaCost { get; init; }
    public string? TypeLine { get; init; }
    public string? OracleText { get; init; }
    public string? Power { get; init; }
    public string? Toughness { get; init; }
    public int? Loyalty { get; init; }

    /// <summary>JSON array in a string (<c>["R"]</c>), as the entity holds it.</summary>
    public string? Colors { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ColorIndicator { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Defense { get; init; }

    public string? ColorIdentity { get; init; }
    public int? Cmc { get; init; }
    public string? ScryfallId { get; init; }
    public string? OracleId { get; init; }
    public string? FirstSet { get; init; }
    public string? FirstReleased { get; init; }
    public string? LatestSet { get; init; }
    public string? Layout { get; init; }
    public IReadOnlyList<string>? Keywords { get; init; }

    /// <summary>Format name to <c>legal</c>, <c>restricted</c> or
    /// <c>banned</c>; formats that do not have the card are left out
    /// (<see cref="CardEntity.Legalities"/>).</summary>
    public IReadOnlyDictionary<string, string>? Legalities { get; init; }

    /// <summary>See <see cref="CardEntity.JoinedPool"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? JoinedPool { get; init; }

    /// <summary>Present only on a card Scryfall splits into faces.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CardEntityFace>? Faces { get; init; }

    public CardEntity ToEntity() => new()
    {
        ScryfallId = ScryfallId ?? "",
        Name = Name,
        ManaCost = string.IsNullOrEmpty(ManaCost) ? null : ManaCost,
        Cmc = Cmc,
        TypeLine = TypeLine ?? "",
        OracleText = OracleText,
        Power = Power,
        Toughness = Toughness,
        Loyalty = Loyalty,
        Defense = Defense,
        ColorIndicator = ColorIndicator,
        PrintedColorsJson = string.IsNullOrEmpty(Colors) ? null : Colors,
        ColorIdentity = string.IsNullOrEmpty(ColorIdentity) ? "[]" : ColorIdentity,
        OracleId = OracleId,
        FirstSet = FirstSet,
        FirstReleased = FirstReleased,
        LatestSet = LatestSet,
        Layout = Layout,
        ScryfallKeywords = Keywords ?? [],
        Legalities = Legalities ?? System.Collections.Frozen.FrozenDictionary<string, string>.Empty,
        JoinedPool = JoinedPool,
        Faces = Faces ?? [],
    };
}
