namespace Majik.Core.Players.Agents;

/// <summary>
/// #3983 — a "choose a card name" question (CR 201.3).
/// </summary>
/// <param name="Label">What the prompt says ("Pithing Needle: choose a card name").</param>
/// <param name="Suggested">Names the chooser has seen, most likely first: a bot
/// names the first; a person sees them above the search.</param>
/// <param name="NonlandOnly">"a nonland card name": a land's name may not be chosen.</param>
/// <param name="SourceCardName">The card asking.</param>
public sealed record CardNameRequest(
    string Label,
    IReadOnlyList<string> Suggested,
    bool NonlandOnly,
    string? SourceCardName);
