namespace Majik.Core.CardData;

/// <summary>
/// Why the engine refuses a card (<see cref="CardImplementation.RefusalOf(Majik.Core.Cards.ICard)"/>).
/// </summary>
/// <param name="Reason">The full reason for a log, a deck check or a report:
/// it names the card and the item that fixes it ("Ragavan, Nimble Pilferer is
/// not implemented in full: a way to cast it is never offered (Dash, #4163).").</param>
/// <param name="Summary">What is missing, in plain words for a player, as one
/// sentence that names neither the card nor an item ("Dash is not supported
/// yet."). A client shows it beside the card (majik.client#52).</param>
public sealed record CardRefusal(string Reason, string Summary)
{
    /// <summary>The summary for a spell the engine has no rules for.</summary>
    public const string SpellNotSupported = "This spell is not supported yet.";

    /// <summary>The summary for printed text the engine does not run; the
    /// text is quoted as printed.</summary>
    public static string TextNotSupported(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? "Part of its text is not supported yet."
            : $"Part of its text is not supported yet: \"{text.Trim()}\"";
}
