using System.Reflection;

namespace Majik.Core.CardData;

/// <summary>
/// #4887 — owner decision (2026-12-07, #4885): a card a game builds with less
/// than its factory gives is refused until it is built with all its text.
/// The cards are the rows of <c>uncalled-overload-losses.tsv</c>, which lives
/// beside this file and is embedded as it stands. The guard's scan
/// (<c>UncalledOverloadGuardTests</c>, class of #3654) checks and regenerates
/// that same file, so the refusal and the guard read one list. Read only through <see cref="CardImplementation"/>. A card leaves
/// when its factory registers its text through <c>Create(CardBuildContext)</c>
/// and the scan no longer reports it; nothing is listed by hand.
/// </summary>
public static class UncalledOverloadLosses
{
    /// <summary>The embedded list.</summary>
    public const string ResourceName = "Majik.Core.CardData.uncalled-overload-losses.tsv";

    /// <summary>A row: the card, what the scan saw its deck build lack
    /// (<c>kind:Type</c>, with <c>xN</c> for several), and the item that
    /// builds it in full.</summary>
    public sealed record Loss(string Card, IReadOnlyList<string> Missing, int Issue);

    /// <summary>Every listed card, by the name in the file.</summary>
    public static IReadOnlyDictionary<string, Loss> Cards => Loaded.Value.ByName;

    /// <summary>The row for <paramref name="name"/>: the name in the file, or
    /// the front face of a listed two-faced card (a built card carries
    /// either).</summary>
    public static bool TryGet(string? name, out Loss loss)
    {
        loss = null!;
        if (string.IsNullOrEmpty(name)) return false;
        var (byName, byFrontFace) = Loaded.Value;
        return byName.TryGetValue(name, out loss!) || byFrontFace.TryGetValue(name, out loss!);
    }

    /// <summary>Why a listed card is refused, for a log, a deck check or a
    /// report; null when it is not listed.</summary>
    public static string? Reason(string? name) =>
        TryGet(name, out var loss)
            ? $"{name} is not implemented in full: a game builds it without part of what its factory gives, {Words(loss)} (#{loss.Issue})."
            : null;

    /// <summary>What a listed card is missing, in plain words for a player:
    /// one sentence that names neither the card nor an item. Null when it is
    /// not listed.</summary>
    public static string? Summary(string? name) =>
        TryGet(name, out var loss) ? $"Part of this card is not supported yet: {Words(loss)}." : null;

    /// <summary>The item for a card, by its name: #4786 to #4791 split the
    /// list alphabetically.</summary>
    public static int IssueFor(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return char.ToUpperInvariant(name[0]) switch
        {
            <= 'D' => 4786,
            <= 'G' => 4787,
            <= 'L' => 4788,
            <= 'R' => 4789,
            'S' => 4790,
            _ => 4791,
        };
    }

    /// <summary>What the scan's kinds mean for the card in play, each said
    /// once. Joined with commas: a deck report lists refusals apart with "; ".</summary>
    private static string Words(Loss loss) =>
        string.Join(", ", loss.Missing.Select(InWords).Distinct(StringComparer.Ordinal));

    private static string InWords(string missing)
    {
        var colon = missing.IndexOf(':', StringComparison.Ordinal);
        var kind = colon < 0 ? missing : missing[..colon];
        var what = colon < 0 ? "" : WithoutCount(missing[(colon + 1)..]);
        return kind switch
        {
            "effect" => "a continuous effect it prints is not applied",
            "replacement" => "a replacement effect it prints is not applied",
            "ability" when what.StartsWith("keyword ", StringComparison.Ordinal) => $"it does not have {what["keyword ".Length..]}",
            "ability" => "an ability it prints is missing",
            "trigger" => "a triggered ability it sets up is missing",
            "handler" => what switch
            {
                "TurnStartedEvent" => "text that counts or resets each turn does not work",
                "CardMovedEvent" => "text that applies while it is on the battlefield is not applied",
                _ => "text that follows what happens in the game does not work",
            },
            _ when WithoutCount(missing).EndsWith("-restriction", StringComparison.Ordinal) => "a restriction it prints is not enforced",
            _ => "part of its text is not applied",
        };
    }

    /// <summary>"DefinedStaticEffectx2" is two of "DefinedStaticEffect".</summary>
    private static string WithoutCount(string text)
    {
        var x = text.LastIndexOf('x');
        return x > 0 && x < text.Length - 1 && text.AsSpan(x + 1).IndexOfAnyExceptInRange('0', '9') < 0 ? text[..x] : text;
    }

    private static readonly Lazy<(Dictionary<string, Loss> ByName, Dictionary<string, Loss> ByFrontFace)> Loaded = new(Load);

    private static (Dictionary<string, Loss>, Dictionary<string, Loss>) Load()
    {
        using var stream = typeof(UncalledOverloadLosses).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing from Majik.Core.");
        using var reader = new StreamReader(stream);
        var byName = new Dictionary<string, Loss>(StringComparer.Ordinal);
        var byFrontFace = new Dictionary<string, Loss>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var columns = line.Split('\t');
            var card = columns[0];
            var missing = columns.Length > 1 ? columns[1].Split(" | ", StringSplitOptions.RemoveEmptyEntries) : [];
            var loss = new Loss(card, missing, IssueFor(card));
            byName[card] = loss;
            var faces = card.IndexOf(" // ", StringComparison.Ordinal);
            if (faces > 0) byFrontFace[card[..faces]] = loss;
        }
        return (byName, byFrontFace);
    }
}
