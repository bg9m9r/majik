using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.ValueObjects;

namespace Majik.Core.Rules;

/// <summary>
/// CR 903.3 to 903.5, 702.124, 903.11a — the part of the deck check a format
/// with a commander adds: who the commander is, whether two may be commanders
/// together, the colour identity of every card, and the one companion that may
/// be outside the deck. Sizes, the one-of-each-name rule and the banned list
/// are the format's <see cref="DeckRules"/> and legality, checked with every
/// other format's in <see cref="Check"/>.
/// </summary>
public static partial class DeckValidator
{
    private static void CheckCommander(
        IReadOnlyList<DeckListEntry> mainboard,
        IReadOnlyList<DeckListEntry> sideboard,
        GameFormat format,
        DeckRules rules,
        ICardRepository cards,
        Action<DeckProblemKind, string?, string> add)
    {
        var marked = mainboard.Where(e => e.IsCommander).Select(e => e.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var commanders = marked.Select(cards.GetByName).OfType<CardEntity>().DistinctBy(c => c.Name).ToList();

        // The colour identity the deck is held to. Null when the list does not
        // say who the commander is: every card would be reported otherwise.
        ColorSet? identity = null;
        if (marked.Count == 0)
        {
            add(DeckProblemKind.Commander, null,
                $"no commander is named; a {format} deck has one legendary creature, Vehicle or Spacecraft "
                + "as its commander, or two that are partners (CR 903.3, 702.124a)");
        }
        else if (marked.Count > 2)
        {
            add(DeckProblemKind.Commander, null,
                $"{marked.Count} commanders are named ({string.Join(", ", marked)}); a deck has one, "
                + "or two that are partners (CR 903.3, 702.124g)");
        }
        else if (commanders.Count == marked.Count) // an unknown card is reported already
        {
            identity = commanders.Aggregate(ColorSet.Colorless, (set, c) => set | c.Identity);
            if (commanders is [var first, var second])
            {
                CheckPair(first, second, add);
            }
            else if (!CanBeCommander(commanders[0]))
            {
                add(DeckProblemKind.Commander, commanders[0].Name, NotACommander(commanders[0]));
            }
        }

        var outside = sideboard.Where(e => e.Count > 0).ToList();
        var companion = outside is [{ Count: 1 } only] ? cards.GetByName(only.Name) : null;

        if (identity is { } allowed)
        {
            var deck = mainboard.Select(e => cards.GetByName(e.Name)).OfType<CardEntity>();
            foreach (var card in (companion is null ? deck : deck.Append(companion)).DistinctBy(c => c.Name))
            {
                CheckIdentity(card, allowed, commanders, ReferenceEquals(card, companion), add);
            }
        }

        // CR 903.5e — no sideboard. CR 103.2b, 702.139b — one companion may
        // be outside the deck.
        var outsideCount = outside.Sum(e => e.Count);
        if (outsideCount > 1)
        {
            add(DeckProblemKind.Sideboard, null,
                $"{outsideCount} cards are outside the deck; {format} has no sideboard, and at most one "
                + "companion may be outside the deck (CR 903.5e, 103.2b)");
        }
        else if (companion is not null)
        {
            CheckCompanion(companion, mainboard, format, rules, cards, add);
        }
    }

    /// <summary>CR 702.124 — two commanders need one partner ability that
    /// allows the two together; each must also be a card that can be a
    /// commander, a Background as the second of a pair excepted.</summary>
    private static void CheckPair(
        CardEntity first, CardEntity second, Action<DeckProblemKind, string?, string> add)
    {
        var withBackground =
            (Has(first, PartnerKind.ChooseABackground) && IsLegendaryBackground(second))
            || (Has(second, PartnerKind.ChooseABackground) && IsLegendaryBackground(first));

        if (!withBackground && !MayBePartners(first, second))
        {
            add(DeckProblemKind.PartnerPair, second.Name,
                $"{first.Name} and {second.Name}: cannot both be commanders; {DescribePartner(first)}, "
                + $"{DescribePartner(second)}. Two commanders need the same partner ability, and "
                + "different partner abilities do not combine (CR 702.124a, 702.124f)");
        }

        foreach (var card in new[] { first, second })
        {
            if (CanBeCommander(card) || (withBackground && IsLegendaryBackground(card))) continue;
            add(DeckProblemKind.Commander, card.Name, NotACommander(card));
        }
    }

    private static string NotACommander(CardEntity card) => IsLegendaryBackground(card)
        ? $"{card.Name}: a Background is a commander only as the second commander of a card "
          + "with \"choose a Background\" (CR 702.124m)"
        : $"{card.Name}: cannot be a commander; a commander is a legendary creature, a legendary Vehicle, "
        + "a legendary Spacecraft with power and toughness, or a card that says it can be your commander "
        + "(CR 903.3, 903.3a)";

    /// <summary>CR 903.5c, 903.5d, 903.11a.</summary>
    private static void CheckIdentity(
        CardEntity card, ColorSet allowed, IReadOnlyList<CardEntity> commanders, bool isCompanion,
        Action<DeckProblemKind, string?, string> add)
    {
        var whose = commanders.Count == 1
            ? $"{commanders[0].Name}'s colour identity ({allowed.Symbols()})"
            : $"the combined colour identity of {commanders[0].Name} and {commanders[1].Name} ({allowed.Symbols()})";

        // CR 903.5d — a basic land type counts for the mana it makes, whatever
        // the card's symbols say.
        var landTypes = BasicLandTypes(card).Where(t => !t.Color.IsWithin(allowed)).ToList();
        if (landTypes.Count > 0)
        {
            var made = landTypes.Aggregate(ColorSet.Colorless, (set, t) => set | t.Color);
            add(DeckProblemKind.ColorIdentity, card.Name,
                $"{card.Name}: has the basic land type {string.Join(" and ", landTypes.Select(t => t.Name))}, "
                + $"which makes {made.Symbols()}, outside {whose} (CR 903.5d)");
        }
        else if (!card.Identity.IsWithin(allowed))
        {
            add(DeckProblemKind.ColorIdentity, card.Name,
                $"{card.Name}: colour identity {card.Identity.Symbols()} is outside {whose} "
                + (isCompanion ? "(CR 903.11a)" : "(CR 903.5c)"));
        }
    }

    /// <summary>CR 702.139b — in Commander the starting deck a companion's
    /// condition is checked against has the commander in it.</summary>
    private static void CheckCompanion(
        CardEntity companion, IReadOnlyList<DeckListEntry> mainboard, GameFormat format, DeckRules rules,
        ICardRepository cards, Action<DeckProblemKind, string?, string> add)
    {
        if (!CompanionLine.IsMatch(FrontText(companion)))
        {
            add(DeckProblemKind.Sideboard, companion.Name,
                $"{companion.Name}: {format} has no sideboard (CR 903.5e); only a companion may be outside "
                + "the deck (CR 702.139b)");
            return;
        }

        if (CompanionRestrictions.For(companion.Name) is not { } condition)
        {
            add(DeckProblemKind.Companion, companion.Name,
                $"{companion.Name}: the engine does not know this companion's condition, so the deck cannot "
                + "be checked against it (CR 702.139b)");
            return;
        }

        var startingDeck =
            from entry in mainboard
            let card = cards.GetByName(entry.Name)
            where card is not null
            from _ in Enumerable.Range(0, Math.Max(entry.Count, 0))
            select DeckCardShellBuilder.Build(card);
        if (!condition.IsSatisfiedBy(startingDeck.ToList(), rules.MinimumCards))
        {
            add(DeckProblemKind.Companion, companion.Name,
                $"{companion.Name}: the deck, commanders included, does not meet its companion condition "
                + $"\"{condition.Description}\" (CR 702.139b)");
        }
    }

    // ----- what the card data says about one card -----

    /// <summary>CR 903.3, 903.3a — whether the card can be a commander by
    /// itself. A double-faced card is judged by its front face.</summary>
    public static bool CanBeCommander(CardEntity card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var text = FrontText(card);
        if (text.Contains("can be your commander", StringComparison.OrdinalIgnoreCase)) return true;

        var (types, subtypes) = FrontTypes(card);
        if (!types.Contains("Legendary")) return false;

        var hasPowerAndToughness = card.Faces.Count > 0
            ? card.Faces[0].Power is not null && card.Faces[0].Toughness is not null
            : card.Power is not null && card.Toughness is not null;
        return types.Contains("Creature")
            || CreatureOffTheBattlefield.IsMatch(text)
            || subtypes.Contains("Vehicle")
            || (subtypes.Contains("Spacecraft") && hasPowerAndToughness);
    }

    /// <summary>CR 702.124 — whether the two may be a deck's two commanders
    /// under one partner ability. "Choose a Background" is not symmetric and
    /// is answered by <see cref="CheckPair"/>.</summary>
    private static bool MayBePartners(CardEntity a, CardEntity b)
    {
        var ofA = PartnerAbilities(a);
        var ofB = PartnerAbilities(b);
        foreach (var ability in ofA)
        {
            switch (ability.Kind)
            {
                // CR 702.124h, 702.124i, 702.124k — both have the same ability.
                case PartnerKind.Partner or PartnerKind.FriendsForever or PartnerKind.PartnerText
                    when ofB.Any(o => o.Kind == ability.Kind
                        && string.Equals(o.Text, ability.Text, StringComparison.OrdinalIgnoreCase)):
                // CR 702.124j — each names the other.
                case PartnerKind.PartnerWith
                    when IsNamed(b, ability.Text)
                        && ofB.Any(o => o.Kind == PartnerKind.PartnerWith && IsNamed(a, o.Text)):
                // CR 702.124n — the other is the Doctor.
                case PartnerKind.DoctorsCompanion when IsTheDoctor(b):
                    return true;
            }
        }
        return ofB.Any(o => o.Kind == PartnerKind.DoctorsCompanion) && IsTheDoctor(a);
    }

    private enum PartnerKind
    {
        Partner,
        PartnerWith,
        PartnerText,
        FriendsForever,
        ChooseABackground,
        DoctorsCompanion,
    }

    /// <summary>One partner ability; <paramref name="Text"/> is the name of
    /// "partner with [name]" or the text of "partner—[text]", as printed; it is
    /// compared without regard to case.</summary>
    private readonly record struct PartnerAbility(PartnerKind Kind, string Text = "");

    private static bool Has(CardEntity card, PartnerKind kind) => PartnerAbilities(card).Any(a => a.Kind == kind);

    /// <summary>The partner abilities printed on the card's front face
    /// (CR 702.124a), read from its Oracle text without reminder text.</summary>
    private static List<PartnerAbility> PartnerAbilities(CardEntity card)
    {
        var found = new List<PartnerAbility>();
        foreach (var raw in FrontText(card).Split('\n'))
        {
            var line = raw.Trim();
            if (PartnerWithLine.Match(line) is { Success: true } with)
            {
                found.Add(new PartnerAbility(PartnerKind.PartnerWith, with.Groups[1].Value.Trim()));
            }
            else if (PartnerTextLine.Match(line) is { Success: true } text)
            {
                found.Add(new PartnerAbility(PartnerKind.PartnerText, text.Groups[1].Value.Trim()));
            }
            else
            {
                // A keyword line may list several keywords.
                foreach (var keyword in line.Split(',', StringSplitOptions.TrimEntries))
                {
                    PartnerKind? kind = keyword.ToLowerInvariant() switch
                    {
                        "partner" => PartnerKind.Partner,
                        "friends forever" => PartnerKind.FriendsForever,
                        "choose a background" => PartnerKind.ChooseABackground,
                        "doctor's companion" => PartnerKind.DoctorsCompanion,
                        _ => null,
                    };
                    if (kind is { } k) found.Add(new PartnerAbility(k));
                }
            }
        }
        return found;
    }

    private static string DescribePartner(CardEntity card)
    {
        var abilities = PartnerAbilities(card).Select(a => a.Kind switch
        {
            PartnerKind.Partner => "partner",
            PartnerKind.PartnerWith => $"partner with {a.Text}",
            PartnerKind.PartnerText => $"partner—{a.Text}",
            PartnerKind.FriendsForever => "friends forever",
            PartnerKind.ChooseABackground => "choose a Background",
            _ => "Doctor's companion",
        }).ToList();
        return abilities.Count == 0
            ? $"{card.Name} has no partner ability"
            : $"{card.Name} has \"{string.Join("\" and \"", abilities)}\"";
    }

    /// <summary>CR 702.124m.</summary>
    private static bool IsLegendaryBackground(CardEntity card)
    {
        var (types, subtypes) = FrontTypes(card);
        return types.Contains("Legendary") && types.Contains("Enchantment") && subtypes.Contains("Background");
    }

    /// <summary>CR 702.124n — a legendary Time Lord Doctor creature card with
    /// no other creature type.</summary>
    private static bool IsTheDoctor(CardEntity card)
    {
        var (types, subtypes) = FrontTypes(card);
        return types.Contains("Legendary") && types.Contains("Creature")
            && subtypes.Order(StringComparer.Ordinal).SequenceEqual(new[] { "Doctor", "Lord", "Time" });
    }

    private static bool IsNamed(CardEntity card, string name) =>
        string.Equals(card.Name, name, StringComparison.OrdinalIgnoreCase)
        || (card.Faces.Count > 0
            && string.Equals(card.Faces[0].Name, name, StringComparison.OrdinalIgnoreCase));

    private static readonly (string Name, ColorSet Color)[] BasicLandTypeColors =
    [
        ("Plains", ColorSet.White), ("Island", ColorSet.Blue), ("Swamp", ColorSet.Black),
        ("Mountain", ColorSet.Red), ("Forest", ColorSet.Green),
    ];

    /// <summary>CR 305.6 — the basic land types on any face of the card, each
    /// with the colour of mana it makes.</summary>
    private static IEnumerable<(string Name, ColorSet Color)> BasicLandTypes(CardEntity card)
    {
        var lines = card.Faces.Count > 0
            ? card.Faces.Select(f => f.TypeLine ?? "")
            : [card.TypeLine ?? ""];
        var subtypes = lines.Select(SplitTypeLine).Where(t => t.Types.Contains("Land"))
            .SelectMany(t => t.Subtypes).ToHashSet(StringComparer.Ordinal);
        return BasicLandTypeColors.Where(t => subtypes.Contains(t.Name));
    }

    private static (string[] Types, string[] Subtypes) FrontTypes(CardEntity card) =>
        SplitTypeLine(card.Faces.Count > 0 ? card.Faces[0].TypeLine ?? "" : card.TypeLine ?? "");

    /// <summary>A type line as the words before and after its dash (CR 205.1).</summary>
    private static (string[] Types, string[] Subtypes) SplitTypeLine(string typeLine)
    {
        var halves = typeLine.Split('—', 2);
        return (halves[0].Split(' ', StringSplitOptions.RemoveEmptyEntries),
            halves.Length > 1 ? halves[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) : []);
    }

    /// <summary>The front face's Oracle text without reminder text (CR 207.2).</summary>
    private static string FrontText(CardEntity card) => ReminderText.Replace(
        (card.Faces.Count > 0 ? card.Faces[0].OracleText : card.OracleText) ?? "", "");

    // Plain Regex, not [GeneratedRegex]: see OwnCopyLimit.
    private static readonly Regex ReminderText = new(@"\([^)]*\)", RegexOptions.Compiled);

    private static readonly Regex PartnerWithLine = new(
        "^Partner with (.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PartnerTextLine = new(
        @"^Partner\s*—\s*(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // CR 604.3 — a characteristic-defining ability that makes the card a
    // creature card everywhere but on the battlefield (Grist, the Hunger Tide).
    private static readonly Regex CreatureOffTheBattlefield = new(
        "^As long as .+ isn't on the battlefield, it's an? .*creature in addition to its other types",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex CompanionLine = new(
        @"^Companion\s*—", RegexOptions.Compiled | RegexOptions.Multiline);
}
