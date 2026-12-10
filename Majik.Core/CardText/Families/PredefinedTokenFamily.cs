using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Tokens;

namespace Majik.Core.CardText;

/// <summary>What the line of a <see cref="PredefinedTokenFamily"/> creates.</summary>
/// <param name="Token">The predefined token (CR 111.10).</param>
/// <param name="Count">How many tokens; 1 for "incubate N".</param>
/// <param name="Tapped">Whether they are created tapped.</param>
/// <param name="When">"" for a spell's instruction, else the trigger: "this enters", "this dies", "this enters or dies" or
/// "this deals combat damage to a player".</param>
/// <param name="Counters">The +1/+1 counters each token enters with, for "incubate N" (CR 701.53a); -1 for a line that
/// creates tokens by name.</param>
/// <param name="AttachedTo">What a Role is created attached to, as the line prints it ("it", "another target creature
/// you control"); "" for a token that is no Role (CR 111.10j to 111.10r).</param>
/// <param name="Kind">The permanent kind the trigger names ("creature"); "" for a spell's instruction.</param>
public sealed record PredefinedTokenLine(
    PredefinedToken Token, int Count, bool Tapped, string When, int Counters = -1, string AttachedTo = "", string Kind = "")
{
    public bool IsRole => AttachedTo.Length > 0;

    public bool IsSpell => When.Length == 0;
}

/// <summary>
/// A printed line that is wholly "create N predefined tokens" (CR 111.10): a spell's instruction, or what a permanent
/// does when it enters, dies, either, or deals combat damage to a player. A citation names the token:
/// <c>family:treasure(you;2;tapped;this enters)</c>; "Incubate N" is the same line for the Incubator, which enters with N
/// +1/+1 counters (CR 701.53a): <c>family:incubator(you;incubate 3;this dies)</c>; a Role is created attached to a creature
/// the line names (CR 111.10j to 111.10r): <c>family:cursed-role(you;1;attached to it;this enters)</c>. A bare "Create …" is the
/// whole instruction only on an instant or a sorcery, a trigger only on a permanent; the trigger names its permanent by
/// its kind (<see cref="LineReading.Self"/>). A card with two faces is not read.
/// </summary>
public sealed class PredefinedTokenFamily()
    : WholeLineFamily("predefined-token", [.. PredefinedToken.All.Select(t => t.FamilyName)], ["CR 111.10", "CR 603.6a"])
{
    private static readonly string[] Numbers = ["a", "two", "three", "four"];

    private static readonly string[] Events = ["enters", "dies", "enters or dies"];

    private const string Combat = "deals combat damage to a player";

    private static readonly Regex Creates = new(
        @"^(?<when>(?:When this (?<kind>creature|artifact|enchantment) (?<event>enters|dies|enters or dies)|Whenever this (?<kind2>creature) (?<event2>" + Combat + @")), c|C)reate (?<n>a|two|three|four) (?<tapped>tapped )?(?<token>"
        + string.Join("|", PredefinedToken.All.Select(t => t.Name)) + @") tokens?\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Incubates = new(
        @"^When this (?<kind>creature|artifact|enchantment) (?<event>enters|dies|enters or dies), incubate (?<n>\d+)\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex CreatesARole = new(
        @"^When this creature (?<event>enters|dies), create a (?<token>"
        + string.Join("|", PredefinedToken.All.Where(t => t.IsAura).Select(t => t.Name))
        + @") token attached to (?<host>it|target creature you control|another target creature you control|up to one target creature you control)[.]$",
        RegexOptions.CultureInvariant);

    private static readonly string[] Hosts = ["it", "target creature you control", "another target creature you control", "up to one target creature you control"];

    private static bool IsSpell(CardEntity card) => LineText.IsA(card, "Instant") || LineText.IsA(card, "Sorcery");

    /// <summary>The tokens this line creates on <paramref name="card"/>, or null when it is not wholly the family's.</summary>
    public PredefinedTokenLine? ReadToken(CardEntity? card, string text)
    {
        if (card is null || card.Name.Contains(" // ", StringComparison.Ordinal)) return null;
        var spell = IsSpell(card);
        if (Incubates.Match(text) is { Success: true } incubate && !spell)
            return new PredefinedTokenLine(PredefinedToken.Incubator, 1, false, "this " + incubate.Groups["event"].Value,
                int.Parse(incubate.Groups["n"].Value, CultureInfo.InvariantCulture), Kind: incubate.Groups["kind"].Value);
        if (CreatesARole.Match(text) is { Success: true } role && !spell)
            return new PredefinedTokenLine(PredefinedToken.Named(role.Groups["token"].Value), 1, false, "this " + role.Groups["event"].Value,
                AttachedTo: role.Groups["host"].Value, Kind: "creature");
        var match = Creates.Match(text);
        // A bare "Create …" is the whole instruction only on a spell.
        if (!match.Success || (match.Groups["when"].Value == "C") != spell) return null;
        var kind = match.Groups["kind"].Success ? match.Groups["kind"].Value : match.Groups["kind2"].Success ? match.Groups["kind2"].Value : "";
        var when = spell ? "" : "this " + (match.Groups["event"].Success ? match.Groups["event"].Value : match.Groups["event2"].Value);
        return new PredefinedTokenLine(PredefinedToken.Named(match.Groups["token"].Value),
            Array.IndexOf(Numbers, match.Groups["n"].Value) + 1, match.Groups["tapped"].Success, when, Kind: kind);
    }

    /// <summary>The parameters of the citation of <paramref name="line"/>.</summary>
    public static string ParametersOf(PredefinedTokenLine line) =>
        $"you;{(line.Counters >= 0 ? $"incubate {line.Counters}" : line.Count.ToString(CultureInfo.InvariantCulture))}"
        + (line.Tapped ? ";tapped" : "") + (line.IsRole ? ";attached to " + line.AttachedTo : "") + (line.IsSpell ? "" : ";" + line.When);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        ReadToken(card, text) is { } line
            ? new LineReading(line.Token.FamilyName, ParametersOf(line), line.Kind.Length > 0 ? line.Kind : null)
            : null;

    protected override string? PrintLine(LineReading reading)
    {
        if (PredefinedToken.All.FirstOrDefault(t => t.FamilyName == reading.Family) is not { } token) return null;
        var parts = reading.Parameters.Split(';');
        if (parts[0] != "you" || parts.Length < 2) return null;
        var rest = parts.Skip(2).ToList();
        var when = rest.FirstOrDefault(p => p.StartsWith("this ", StringComparison.Ordinal));
        if (when is not null) rest.Remove(when);
        var trigger = when?["this ".Length..];
        if (trigger is not null && !Events.Contains(trigger) && trigger != Combat) return null;
        var host = rest.FirstOrDefault(p => p.StartsWith("attached to ", StringComparison.Ordinal));
        if (host is not null) rest.Remove(host);
        var tapped = rest.Remove("tapped");
        if (rest.Count > 0) return null;
        var kind = reading.Self;

        if (parts[1].StartsWith("incubate ", StringComparison.Ordinal))
        {
            return token == PredefinedToken.Incubator && !tapped && host is null && trigger is not null && Events.Contains(trigger)
                && kind is "creature" or "artifact" or "enchantment"
                && int.TryParse(parts[1]["incubate ".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                ? $"When this {kind} {trigger}, incubate {n}." : null;
        }
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is < 1 or > 4) return null;
        if (host is not null)
        {
            var hostText = host["attached to ".Length..];
            return token.IsAura && count == 1 && !tapped && trigger is "enters" or "dies" && Hosts.Contains(hostText)
                ? $"When this creature {trigger}, create a {token.Name} token attached to {hostText}." : null;
        }
        if (token.IsAura) return null;
        var created = $"create {Numbers[count - 1]} {(tapped ? "tapped " : "")}{token.Name} token{(count == 1 ? "" : "s")}.";
        if (trigger is null) return char.ToUpperInvariant(created[0]) + created[1..];
        if (trigger == Combat) return kind == "creature" ? $"Whenever this creature {Combat}, {created}" : null;
        return kind is "creature" or "artifact" or "enchantment" ? $"When this {kind} {trigger}, {created}" : null;
    }

    protected override string? SelfOf(CardEntity? card) => card is null ? null
        : LineText.IsA(card, "Creature") ? "creature" : LineText.IsA(card, "Artifact") ? "artifact" : "enchantment";
}
