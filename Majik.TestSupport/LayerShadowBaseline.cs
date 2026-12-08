namespace Majik.TestSupport;

/// <summary>
/// #4587 — the differences the shadow mode lets pass: one row of
/// <see cref="Table"/> per (effect class, characteristic), with the item that
/// removes it and where it is seen. The table only falls (against main,
/// <see cref="Ratchet"/>). A difference passes only when every effect class on
/// the object has a row for the characteristic, so a new class beside a listed
/// one is not hidden.
/// </summary>
public static class LayerShadowBaseline
{
    public const string Table = "Majik.TestSupport/layer-shadow-differences.tsv";

    /// <summary><see cref="Row.SeenBy"/> of a row the full-game gate's shadowed games reach.</summary>
    public const string Gate = "gate";

    /// <summary><see cref="Row.SeenBy"/> of a row only the invariant soak's chaos games reach.</summary>
    public const string Soak = "soak";

    /// <summary>A row of the table. <paramref name="SeenBy"/> is <see cref="Gate"/>,
    /// <see cref="Soak"/> or the layer matrix cell that shows it (<c>Class.Method</c>).</summary>
    public sealed record Row(string EffectClass, string Characteristic, string Issue, string SeenBy);

    public static IReadOnlyList<Row> Rows => Parse(Ratchet.Working.Read(Table));

    public static IReadOnlyList<Row> Parse(string? text) => Ratchet.Rows(text)
        .Select(r => r.Length == 4 && r[2].StartsWith('#')
            ? new Row(r[0], r[1], r[2], r[3])
            : throw new InvalidOperationException($"{Table}: \"{string.Join('\t', r)}\" needs effect class, characteristic, #issue, seen by"))
        .ToList();

    /// <summary>One line per difference of <paramref name="found"/> that the table does not list.</summary>
    public static IReadOnlyList<string> Unlisted(
        IReadOnlyDictionary<(string EffectClass, string Characteristic), LayerShadow.Difference> found)
    {
        if (found.Count == 0) return [];
        var listed = Rows.Select(r => (r.EffectClass, r.Characteristic)).ToHashSet();
        return found.Where(f => !listed.Contains(f.Key))
            .OrderBy(f => f.Key.EffectClass, StringComparer.Ordinal).ThenBy(f => f.Key.Characteristic, StringComparer.Ordinal)
            .Select(f => $"LayerShadow|{f.Key.EffectClass}|{f.Key.Characteristic}: {f.Value}")
            .ToList();
    }
}
