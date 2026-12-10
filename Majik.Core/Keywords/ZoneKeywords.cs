using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>A keyword that is an activated ability of a card in its owner's
/// hand or graveyard: its name, its rule, the zone it works from (CR 113.6)
/// and whether it is activated only as a sorcery.</summary>
public sealed record ZoneKeyword(string Name, string Rule, ZoneType Zone, bool SorcerySpeed);

/// <summary>
/// #4863 — the keyword abilities a card is activated with from its owner's
/// hand or graveyard (CR 113.6, 602.2), built for every card that prints one
/// on a keyword line (CR 702.1): <c>KeywordBinder</c> calls <see cref="Bind"/>
/// for every card of a game, so a card needs no definition to have its
/// cycling, unearth, embalm, eternalize, scavenge, reinforce or transmute.
/// <para>Each ability says the zone it works from
/// (<see cref="ActivatedAbility.ActivatedFrom"/>, read by
/// <see cref="ActivationZone"/>) and its keyword
/// (<see cref="ActivatedAbility.KeywordName"/>). Nothing else is needed for
/// a player to be offered it: the priority actions, the bot's list and the
/// check of a submitted command all read <see cref="ActivationZone"/> and
/// the one activation rule (<c>ActionValidator</c>), which also holds the
/// timing (CR 602.5d).</para>
/// <para>A keyword whose cost this does not read (<see cref="Reads"/>) is not
/// built, and its card is refused (<c>PrintedCastWays</c>).</para>
/// </summary>
public static class ZoneKeywords
{
    public const string Cycling = "Cycling";
    /// <summary>The family of every "[type]cycling" (CR 702.29e); each
    /// ability carries its printed name ("Swampcycling").</summary>
    public const string Typecycling = "Typecycling";
    public const string Transmute = Keywords.Transmute.Keyword;
    public const string Reinforce = Keywords.Reinforce.Keyword;
    public const string Unearth = Keywords.Unearth.Keyword;
    public const string Embalm = Keywords.Embalm.Keyword;
    public const string Eternalize = Keywords.Embalm.EternalizeKeyword;
    public const string Scavenge = Keywords.Scavenge.Keyword;

    private static readonly ZoneKeyword TypecyclingFamily = new(Typecycling, "702.29e", ZoneType.Hand, SorcerySpeed: false);

    /// <summary>Every keyword built here.</summary>
    public static IReadOnlyList<ZoneKeyword> All { get; } =
    [
        new(Cycling, "702.29a", ZoneType.Hand, SorcerySpeed: false),
        TypecyclingFamily,
        new(Transmute, "702.53a", ZoneType.Hand, SorcerySpeed: true),
        new(Reinforce, "702.77a", ZoneType.Hand, SorcerySpeed: false),
        new(Unearth, "702.84a", ZoneType.Graveyard, SorcerySpeed: true),
        new(Embalm, "702.128a", ZoneType.Graveyard, SorcerySpeed: true),
        new(Eternalize, "702.129a", ZoneType.Graveyard, SorcerySpeed: true),
        new(Scavenge, "702.97a", ZoneType.Graveyard, SorcerySpeed: true),
    ];

    private const string CyclingSuffix = "cycling";

    /// <summary>The keyword of the printed name <paramref name="keywordName"/>
    /// ("Unearth", "Swampcycling", "Basic landcycling"); null for any other.</summary>
    public static ZoneKeyword? Family(string? keywordName)
    {
        if (string.IsNullOrWhiteSpace(keywordName)) return null;
        foreach (var keyword in All)
        {
            if (keyword.Name != Typecycling && keyword.Name.Equals(keywordName, StringComparison.OrdinalIgnoreCase))
                return keyword;
        }
        return keywordName.Length > CyclingSuffix.Length
            && keywordName.EndsWith(CyclingSuffix, StringComparison.OrdinalIgnoreCase)
            ? TypecyclingFamily
            : null;
    }

    /// <summary>The keyword <paramref name="ability"/> is; null for an
    /// ability that is none of them.</summary>
    public static ZoneKeyword? Of(IActivatedAbility? ability) =>
        ability is ActivatedAbility { KeywordName: { } name } ? Family(name) : null;

    /// <summary>The abilities of <paramref name="card"/> that are one of
    /// these keywords.</summary>
    public static IEnumerable<ActivatedAbility> AbilitiesOf(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Abilities.OfType<ActivatedAbility>().Where(a => Of(a) is not null);
    }

    /// <summary>The ability of <paramref name="card"/> for the printed keyword
    /// <paramref name="keywordName"/> ("Unearth", "Swampcycling").</summary>
    public static ActivatedAbility? AbilityOf(ICard card, string keywordName)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Abilities.OfType<ActivatedAbility>()
            .FirstOrDefault(a => string.Equals(a.KeywordName, keywordName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether <see cref="Bind"/> builds the ability of the printed keyword
    /// <paramref name="keyword"/>: it is one of <see cref="All"/> and its
    /// cost is one this reads (mana, "Pay N life", "Discard a card").
    /// </summary>
    public static bool Reads(PrintedKeyword keyword)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        return Read(keyword) is not null;
    }

    /// <summary>
    /// The first line of <paramref name="oracleText"/> that prints one of
    /// these keywords with a cost <see cref="Bind"/> does not build
    /// ("Cycling—Sacrifice a land.", "Unearth—Pay eight {E}."), or in a form
    /// the keyword-line reader does not take as a keyword; null when every
    /// one is built. The card of such a line is refused.
    /// </summary>
    public static string? UnbuiltLine(string? oracleText)
    {
        if (string.IsNullOrEmpty(oracleText) || !Mentioned.IsMatch(oracleText)) return null;
        foreach (var raw in oracleText.Split('\n'))
        {
            var line = Reminder.Replace(raw, "").Trim();
            if (!LineOpening.IsMatch(line)) continue;
            var printed = PrintedKeywordLines.Parse(line);
            if (printed.Count == 0 || printed.Any(k => Family(k.Name) is not null && !Reads(k))) return line;
        }
        return null;
    }

    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.Compiled);
    private static readonly Regex Mentioned = new(
        "cycling|Transmute|Reinforce|Unearth|Embalm|Eternalize|Scavenge", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // A line that opens with one of the keywords and a cost or a number.
    private static readonly Regex LineOpening = new(
        @"^(?:(?:[A-Za-z]+ )?[A-Za-z]*cycling|Transmute|Reinforce|Unearth|Embalm|Eternalize|Scavenge)(?: (?:\d+|X)\b| ?—| ?\{)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Give <paramref name="card"/> the ability of every keyword of
    /// <paramref name="printed"/> that is one of <see cref="All"/>, unless it
    /// has that ability already (a second bind of the same card, or a
    /// definition that built its cycling itself). The keyword's marker is the
    /// binder's; this adds the activated ability only.
    /// </summary>
    public static void Bind(ICard card, Player controller, IReadOnlyList<PrintedKeyword> printed)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(printed);
        if (printed.Count == 0) return;
        var owner = card.Owner ?? controller;

        // The printed line is the definition of a cycling ability (CR 702.29a,
        // 702.29e): one a factory built for the card stands for a printed
        // keyword (its own by name, else the next one) and is replaced by the
        // one read from the print, so that neither its cost nor the cards it
        // finds can differ from the card. A keyword this does not read keeps
        // what the factory built.
        List<ActivatedAbility>? builtCycling = null;
        List<(PrintedKeyword Keyword, Reading? Reading)>? cycling = null;
        foreach (var keyword in printed)
        {
            var reading = Read(keyword);
            if (Family(keyword.Name)?.Name is Cycling or Typecycling)
            {
                (cycling ??= new()).Add((keyword, reading));
                continue;
            }
            if (reading is null || AbilityOf(card, keyword.Name) is not null) continue;
            if (Build(card, owner, keyword, reading) is { } ability) card.AddAbility(ability);
        }

        if (cycling is null) return;
        builtCycling = card.Abilities.OfType<ActivatedAbility>().Where(IsCycling).ToList();
        var standIns = new List<ActivatedAbility?>();
        foreach (var (keyword, _) in cycling)
        {
            var own = builtCycling.FirstOrDefault(a => string.Equals(a.KeywordName, keyword.Name, StringComparison.OrdinalIgnoreCase));
            if (own is not null) builtCycling.Remove(own);
            standIns.Add(own);
        }
        for (var i = 0; i < cycling.Count; i++)
        {
            var (keyword, reading) = cycling[i];
            var standIn = standIns[i];
            if (standIn is null && builtCycling.Count > 0)
            {
                standIn = builtCycling[0];
                builtCycling.RemoveAt(0);
            }
            if (reading is null) continue;
            if (standIn is not null && card is Card built) built.RemoveAbility(standIn);
            else if (standIn is not null) continue;
            if (reading.Family.Name == Cycling)
                CyclingFactory.AddAbility(card, reading.Costs[0], label: keyword.Printed);
            else
                TypedCyclingFactory.AddAbility(card, reading.Costs[0], reading.Quality!, keyword.Name, reading.Kind, label: keyword.Printed);
        }
    }

    private static bool IsCycling(ActivatedAbility ability) =>
        ability.Costs.OfType<DiscardSelfCost>().Any(c => c.Cycling);

    private static ActivatedAbility? Build(ICard card, Player owner, PrintedKeyword keyword, Reading reading) =>
        reading.Family.Name switch
        {
            Transmute => Keywords.Transmute.Build(card, owner, reading.Costs, keyword.Printed),
            Reinforce => Keywords.Reinforce.Build(card, owner, reading.Costs, reading.Amount, keyword.Printed),
            // A card in a graveyard that returns to, or is copied onto, the
            // battlefield is a permanent card (CR 110.4a).
            Unearth when card is Permanent permanent => Keywords.Unearth.Build(permanent, owner, reading.Costs, keyword.Printed),
            Embalm when card is Permanent permanent => Keywords.Embalm.Build(permanent, owner, reading.Costs, keyword.Printed),
            Eternalize when card is Permanent permanent => Keywords.Embalm.Build(permanent, owner, reading.Costs, keyword.Printed, eternalize: true),
            Scavenge when card is Permanent permanent => Keywords.Scavenge.Build(permanent, owner, reading.Costs, keyword.Printed),
            _ => null,
        };

    // ── reading a printed keyword ───────────────────────────────────────────

    /// <summary>What a printed keyword says: its costs (new objects for each
    /// reading: a cost keeps what was chosen for it), N for reinforce (null
    /// for X), and for typecycling the cards it finds.</summary>
    private sealed record Reading(
        ZoneKeyword Family, IReadOnlyList<ICost> Costs, int? Amount = null,
        Func<ICard, bool>? Quality = null, string? Kind = null);

    private static readonly Regex ManaSymbols = new(@"^(?:\{(?!E\}|T\}|Q\})[^}]+\})+$", RegexOptions.Compiled);
    private static readonly Regex PayLife = new(@"^Pay (\d+) life$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ReinforceParameter = new(@"^(?<n>\d+|X)\s?—\s?(?<cost>.+)$", RegexOptions.Compiled);

    private static Reading? Read(PrintedKeyword keyword)
    {
        if (Family(keyword.Name) is not { } family || keyword.Parameter is not { } parameter) return null;

        if (family.Name == Reinforce)
        {
            // "Reinforce 1—{1}{W}", "Reinforce X—{X}{G}{G}".
            if (ReinforceParameter.Match(parameter) is not { Success: true } m) return null;
            if (Costs(m.Groups["cost"].Value) is not { } reinforceCosts) return null;
            int? amount = int.TryParse(m.Groups["n"].Value, out var n) ? n : null;
            // X is the X of the cost (CR 107.3a).
            if (amount is null && !reinforceCosts.OfType<ManaCostCost>().Any(c => c.Cost.HasX)) return null;
            return new Reading(family, reinforceCosts, amount);
        }

        if (Costs(parameter) is not { } costs) return null;
        if (family.Name == Cycling) return costs.Count == 1 ? new Reading(family, costs) : null;
        if (family.Name == Typecycling)
        {
            return costs.Count == 1 && Quality(keyword.Name) is var (quality, kind)
                ? new Reading(family, costs, Quality: quality, Kind: kind)
                : null;
        }
        return new Reading(family, costs);
    }

    // "{2}{B}", "—Pay 2 life", "—{2}{W}{W}, Discard a card".
    private static IReadOnlyList<ICost>? Costs(string text)
    {
        var costs = new List<ICost>();
        foreach (var part in text.Trim().TrimStart('—').TrimEnd('.').Split(", ", StringSplitOptions.TrimEntries))
        {
            if (ManaSymbols.IsMatch(part)) costs.Add(new ManaCostCost(ManaCost.Parse(part)));
            else if (PayLife.Match(part) is { Success: true } life) costs.Add(new PayLifeCost(int.Parse(life.Groups[1].Value)));
            else if (part.Equals("Discard a card", StringComparison.OrdinalIgnoreCase)) costs.Add(new DiscardACardCost());
            else return null;
        }
        return costs.Count == 0 ? null : costs;
    }

    // CR 702.29e — "[Type]cycling": the cards with that type, each word of
    // the quality being a supertype, a card type or a subtype ("Basic
    // landcycling", "Swampcycling", "Wizardcycling", "Artifact landcycling").
    private static (Func<ICard, bool> Matches, string Kind)? Quality(string typedKeyword)
    {
        var words = typedKeyword[..^CyclingSuffix.Length].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var supertypes = new List<CardSupertype>();
        var types = new List<CardType>();
        var subtypes = new List<CardSubtype>();
        var kind = new List<string>();
        foreach (var word in words)
        {
            if (!word.All(char.IsLetter)) return null;
            if (Enum.TryParse<CardSupertype>(word, ignoreCase: true, out var supertype)) supertypes.Add(supertype);
            else if (Enum.TryParse<CardType>(word, ignoreCase: true, out var type)) types.Add(type);
            else if (Enum.TryParse<CardSubtype>(word, ignoreCase: true, out var subtype))
            {
                subtypes.Add(subtype);
                // A subtype is a proper noun in a prompt ("Swamp card").
                kind.Add(subtype.ToString());
                continue;
            }
            else return null;
            kind.Add(word.ToLowerInvariant());
        }
        return (
            card => supertypes.All(card.HasSupertype)
                && types.All(t => CurrentTypes.HasType(card, t))
                && subtypes.All(s => CurrentTypes.HasSubtype(card, s)),
            $"{string.Join(' ', kind)} card");
    }
}
