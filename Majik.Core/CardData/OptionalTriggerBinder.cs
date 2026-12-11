using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;

namespace Majik.Core.CardData;

/// <summary>
/// #4141 — CR 603.5: "When/Whenever/At …, you may …" is an optional triggered
/// ability; its controller chooses as it resolves whether to do it. A card's
/// trigger asks through <see cref="TriggeredAbility.OptionalPrompt"/>, the one
/// asking site in <see cref="TriggeredAbility"/>; on a no, nothing happens.
///
/// This binder gives that prompt to a card whose Oracle text has exactly one
/// triggered ability and whose instruction starts with "you may" (not "you may
/// pay", which is asked as a payment, CR 118.3). Every triggered ability the
/// card's factory built for that line gets the prompt: one line can be several
/// trigger objects ("enters or attacks"). A card that asks in its own body is
/// listed in <see cref="AsksInItsBody"/> so it is not asked twice. Cards with
/// more triggers, or "you may pay", are covered by hand and listed by
/// <c>OptionalTriggerGuardTests</c>.
/// </summary>
public static class OptionalTriggerBinder
{
    // An ability word ("Landfall — ") is not part of the ability (CR 207.2c).
    private const string AbilityWord = @"^(?:[A-Z][A-Za-z' ]* — )?";

    private static readonly Regex TriggerLine = new(AbilityWord + @"(When|Whenever|At the beginning)\b", RegexOptions.Compiled);

    private static readonly Regex OptionalLine = new(
        AbilityWord + @"(When|Whenever|At the beginning)[^,]*,( if [^,]*,)? you may (?!pay\b)(?<rest>[^.]*)",
        RegexOptions.Compiled);

    /// <summary>Cards whose factory asks "you may" itself, through the
    /// resolving context's agent; the guard keeps this list honest.</summary>
    public static readonly IReadOnlySet<string> AsksInItsBody = new HashSet<string>(StringComparer.Ordinal)
    {
        "Arboreal Grazer", "Basking Broodscale", "Bristlebud Farmer", "Conspiracy Theorist", "Containment Construct",
        "Cultivator Colossus", "Cynical Loner", "Deathcap Marionette", "Disturbing Mirth",
        "Glint-Sleeve Siphoner", "Isochron Scepter", "Kona, Rescue Beastie", "Kozilek's Return",
        "Sanctum of Ugin", "Scrapwork Mutt", "Springbloom Druid", "The Goose Mother", "Ugin's Labyrinth",
        "Voltaic Brawler",
    };

    /// <summary>The trigger lines of <paramref name="oracleText"/> (CR 603.1).</summary>
    public static IReadOnlyList<string> TriggerLines(string? oracleText) =>
        (oracleText ?? "").Split('\n').Select(l => l.Trim()).Where(l => TriggerLine.IsMatch(l)).ToList();

    /// <summary>True when the line's instruction starts with "you may" (and is
    /// not a payment).</summary>
    public static bool IsOptional(string triggerLine) => OptionalLine.IsMatch(triggerLine);

    /// <summary>True when this binder covers the card: one trigger line, and
    /// it is optional.</summary>
    public static bool Covers(string name, string? oracleText)
    {
        var lines = TriggerLines(oracleText);
        return lines.Count == 1 && IsOptional(lines[0]) && !AsksInItsBody.Contains(name);
    }

    /// <summary>Give the card's triggered abilities their "you may" prompt.
    /// Returns how many it gave one to.</summary>
    public static int Bind(ICard card, string? oracleText)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!Covers(card.Name, oracleText)) return 0;
        var line = TriggerLines(oracleText)[0];
        var prompt = PromptFor(card.Name, line);
        var n = 0;
        foreach (var t in card.Abilities.OfType<TriggeredAbility>())
        {
            if (!IsForAPrintedLine(t) || t.OptionalPrompt is not null) continue;
            t.MakeOptional(prompt);
            n++;
        }
        return n;
    }

    /// <summary>True for a trigger built for a printed trigger line: not a
    /// delayed trigger, and not one a keyword's builder made (evoke's
    /// sacrifice, CR 702.74a; echo; persist …: <see cref="TriggeredAbility.KeywordName"/>),
    /// which is never a printed "you may".</summary>
    public static bool IsForAPrintedLine(TriggeredAbility t) =>
        t is not DelayedTriggeredAbility && t.KeywordName is null;

    private static readonly Lazy<EmbeddedCardRepository> Repo = new(() => EmbeddedCardRepository.Shared);

    /// <summary>The "you may" question for a card's first optional trigger
    /// line, from its Oracle text (a card built from its definition with
    /// <c>"optional": true</c>); a plain question when the pool has no such line.</summary>
    public static OptionalTriggerPrompt PromptForCard(string cardName)
    {
        var line = TriggerLines(Repo.Value.GetByName(cardName)?.OracleText).FirstOrDefault(IsOptional);
        return line is null
            ? new OptionalTriggerPrompt($"{cardName}: do it?", BotIntent.None)
            : PromptFor(cardName, line);
    }

    internal static OptionalTriggerPrompt PromptFor(string cardName, string line)
    {
        var rest = OptionalLine.Match(line).Groups["rest"].Value.Trim();
        var question = $"{cardName}: {rest}?";
        // The bot keeps its earlier posture (it always did it): every intent
        // here is one it accepts.
        var intent = rest switch
        {
            _ when rest.StartsWith("search", StringComparison.Ordinal) => BotIntent.Tutor,
            _ when rest.StartsWith("draw", StringComparison.Ordinal) => BotIntent.Draw,
            _ when rest.StartsWith("gain", StringComparison.Ordinal) => BotIntent.Heal,
            _ when rest.StartsWith("return", StringComparison.Ordinal) => BotIntent.Reanimate,
            _ => BotIntent.None,
        };
        return new OptionalTriggerPrompt(question, intent);
    }
}
