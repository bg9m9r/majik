using System.Text.RegularExpressions;

namespace Majik.Core.CardData;

/// <summary>
/// The ways a printed line names players other than "you" (#4782). With two
/// players each of them means the one other player; with three or more
/// (CR 102.2, 102.3) each means something different, so each is proved
/// separately at three seats.
/// </summary>
[Flags]
public enum OpponentWordings
{
    None = 0,
    /// <summary>"each opponent": every opponent still in the game (CR 102.3, 800.4a).</summary>
    EachOpponent = 1,
    /// <summary>"target opponent": one opponent, chosen as a target (CR 115.1).</summary>
    TargetOpponent = 2,
    /// <summary>"each player": every player, the controller included.</summary>
    EachPlayer = 4,
    /// <summary>Any other mention of opponents: "an opponent", "an opponent
    /// controls", "your opponents", "opponents' graveyards".</summary>
    AnOpponent = 8,
    /// <summary>"defending player": the player the creature attacks (CR 506.2, 802.2).</summary>
    DefendingPlayer = 16,
}

/// <summary>One printed line that names opponents, the defending player or each
/// player. <paramref name="Number"/> counts the card's paragraphs from 1,
/// faces in order, a paragraph that is only reminder text not counted.</summary>
public sealed record OpponentLine(int Number, string Text, OpponentWordings Wordings);

/// <summary>
/// Reads from the printed text which lines of a card name opponents, and how
/// (#4812). The text is the whole evidence: nothing is listed by hand, so a
/// card added to the pool or to the implemented set is classified the day it
/// arrives. Reminder text is ignored (CR 207.2).
/// </summary>
public static partial class OpponentWording
{
    /// <summary>The single wordings, in the order the table lists them.</summary>
    public static readonly IReadOnlyList<OpponentWordings> All =
    [
        OpponentWordings.EachOpponent,
        OpponentWordings.TargetOpponent,
        OpponentWordings.EachPlayer,
        OpponentWordings.AnOpponent,
        OpponentWordings.DefendingPlayer,
    ];

    /// <summary>The name a single wording has in the table.</summary>
    public static string Name(OpponentWordings wording) => wording switch
    {
        OpponentWordings.EachOpponent => "each opponent",
        OpponentWordings.TargetOpponent => "target opponent",
        OpponentWordings.EachPlayer => "each player",
        OpponentWordings.AnOpponent => "an opponent",
        OpponentWordings.DefendingPlayer => "defending player",
        _ => throw new ArgumentOutOfRangeException(nameof(wording), wording, "one wording"),
    };

    /// <summary>The wordings one line of printed text uses.</summary>
    public static OpponentWordings Of(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var text = Reminder().Replace(line, "");
        var found = OpponentWordings.None;
        if (EachOpponent().IsMatch(text)) found |= OpponentWordings.EachOpponent;
        if (TargetOpponent().IsMatch(text)) found |= OpponentWordings.TargetOpponent;
        if (EachPlayer().IsMatch(text)) found |= OpponentWordings.EachPlayer;
        if (DefendingPlayer().IsMatch(text)) found |= OpponentWordings.DefendingPlayer;
        var rest = TargetOpponent().Replace(EachOpponent().Replace(text, ""), "");
        if (rest.Contains("opponent", StringComparison.OrdinalIgnoreCase)) found |= OpponentWordings.AnOpponent;
        return found;
    }

    /// <summary>The lines of <paramref name="card"/> that name opponents, the
    /// defending player or each player; empty when none does.</summary>
    public static IReadOnlyList<OpponentLine> Lines(CardEntity card)
    {
        ArgumentNullException.ThrowIfNull(card);
        // A multi-faced card's text is on its faces; a row may carry both.
        var texts = string.IsNullOrWhiteSpace(card.OracleText)
            ? card.Faces.Select(f => f.OracleText)
            : [card.OracleText];
        var lines = new List<OpponentLine>();
        var number = 0;
        foreach (var raw in texts.SelectMany(t => (t ?? "").Split('\n')))
        {
            var text = Reminder().Replace(raw, "").Trim();
            if (text.Length == 0) continue;
            number++;
            var wordings = Of(text);
            if (wordings != OpponentWordings.None) lines.Add(new OpponentLine(number, text, wordings));
        }
        return lines;
    }

    [GeneratedRegex(@"\([^()]*\)")]
    private static partial Regex Reminder();

    [GeneratedRegex(@"\beach opponent", RegexOptions.IgnoreCase)]
    private static partial Regex EachOpponent();

    [GeneratedRegex(@"\btarget opponent", RegexOptions.IgnoreCase)]
    private static partial Regex TargetOpponent();

    [GeneratedRegex(@"\beach player", RegexOptions.IgnoreCase)]
    private static partial Regex EachPlayer();

    [GeneratedRegex(@"\bdefending player", RegexOptions.IgnoreCase)]
    private static partial Regex DefendingPlayer();
}
