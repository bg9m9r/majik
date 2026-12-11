using Majik.Core.Cards;
using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2b, 601.2f-h: the printed sentence "As an additional cost to cast
/// this spell, …", read once into the costs the cast pays. Every route that
/// builds a spell's definition from its text goes through here (the template
/// registry and the permanent-spell route of <c>ScryfallCardFactory</c>), so a
/// card whose text has the sentence is never bound without its cost (#4014).
/// <para>
/// <see cref="Parse"/> returns <see langword="null"/> for wording it does not
/// model; the binder then leaves the card unbound (not castable) rather than
/// castable for free. An optional cost ("you may …") is a choice offered with
/// the cast, not part of the definition, and is not read here.
/// </para>
/// </summary>
public static class AdditionalCostSentence
{
    private static readonly Regex Sentence = new(
        @"\bAs an additional cost to cast this spell, ([^.]+)\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string Mana = @"((?:\{[^}]+\})+)";
    private const string Number = "(two|three|four|five|six|seven|eight|nine|ten)";

    private static readonly (Regex Wording, Func<Match, IEventBus?, IAdditionalCost> Build)[] Forms =
    {
        (Form("sacrifice a creature"), (_, bus) => new SacrificeACreatureAdditionalCost(bus)),
        (Form("sacrifice an artifact"), (_, bus) => new SacrificeAnArtifactAdditionalCost(bus)),
        (Form("sacrifice a land"), (_, bus) => new SacrificeALandAdditionalCost(bus)),
        (Form("sacrifice a goblin"), (_, bus) => new SacrificeAGoblinAdditionalCost(bus)),
        (Form("sacrifice an artifact or creature"), (_, bus) => new SacrificeAnArtifactOrCreatureAdditionalCost(bus)),
        (Form("sacrifice a creature or discard a card"), (_, _) => new SacrificeCreatureOrDiscardCardAdditionalCost()),
        (Form("sacrifice an artifact or discard a card"), (_, _) => new SacrificeAnArtifactOrDiscardCardAdditionalCost()),
        (Form("sacrifice a creature or pay " + Mana), (m, bus) => new SacrificeCreatureOrPayManaAdditionalCost(ManaCost.Parse(m.Groups[1].Value.ToUpperInvariant()), bus)),
        (Form("discard a card"), (_, _) => new DiscardACardAdditionalCost()),
        (Form("discard a creature card"), (_, _) => new DiscardACreatureCardAdditionalCost()),
        (Form("discard " + Number + " cards"), (m, _) => new DiscardCardsAdditionalCost(WordToInt(m.Groups[1].Value))),
        (Form("discard x cards"), (_, _) => new DiscardXCardsAdditionalCost()),
        (Form("discard a card or pay " + DiscardACardOrPayLifeAdditionalCost.LifeAmount + " life"), (_, _) => new DiscardACardOrPayLifeAdditionalCost()),
        // The cost class pays exactly {5} (DiscardACardOrPayManaAdditionalCost.ManaAmount).
        (Form(@"discard a card or pay \{5\}"), (_, _) => new DiscardACardOrPayManaAdditionalCost()),
        (Form("pay x life"), (_, _) => new PayXLifeAdditionalCost()),
        (Form("exile " + Number + " cards from your graveyard"), (m, _) => new ExileCardsFromGraveyardAdditionalCost(WordToInt(m.Groups[1].Value))),
        (Form(@"reveal an? (\w+) card from your hand or pay " + Mana), (m, _) => new RevealCardOrPayManaAdditionalCost(
            Enum.Parse<CardSubtype>(m.Groups[1].Value, ignoreCase: true), ManaCost.Parse(m.Groups[2].Value.ToUpperInvariant()))),
        (Form("return a permanent you control to its owner's hand"), (_, _) => new ReturnAPermanentAdditionalCost()),
        (Form("sacrifice a permanent"), (_, bus) => Sacrifice(1, "a permanent", _ => true, bus)),
        (Form("sacrifice a nonland permanent"), (_, bus) => Sacrifice(1, "a nonland permanent", p => !CurrentTypes.HasType(p, CardType.Land), bus)),
        (Form("sacrifice a creature or enchantment"), (_, bus) => Sacrifice(1, "a creature or enchantment", p => CurrentTypes.HasType(p, CardType.Creature) || CurrentTypes.HasType(p, CardType.Enchantment), bus)),
        (Form("sacrifice a creature or planeswalker"), (_, bus) => Sacrifice(1, "a creature or planeswalker", p => CurrentTypes.HasType(p, CardType.Creature) || CurrentTypes.HasType(p, CardType.Planeswalker), bus)),
        (Form("sacrifice a creature or land"), (_, bus) => Sacrifice(1, "a creature or land", p => CurrentTypes.HasType(p, CardType.Creature) || CurrentTypes.HasType(p, CardType.Land), bus)),
        (Form("sacrifice a legendary creature"), (_, bus) => Sacrifice(1, "a legendary creature", p => CurrentTypes.HasType(p, CardType.Creature) && p.HasSupertype(CardSupertype.Legendary), bus)),
        // A modified creature is a creature, so either choice sacrifices one.
        (Form("sacrifice a creature or sacrifice a modified creature"), (_, bus) => new SacrificeACreatureAdditionalCost(bus)),
        (Form("sacrifice " + Number + " creatures"), (m, bus) => Sacrifice(WordToInt(m.Groups[1].Value), m.Groups[1].Value + " creatures", p => CurrentTypes.HasType(p, CardType.Creature), bus)),
        (Form("exile a creature card from your graveyard"), (_, _) => new ExileGraveyardCardsAdditionalCost(1, "a creature card", c => CurrentTypes.HasType(c, CardType.Creature))),
        (Form("exile " + Number + " creature cards from your graveyard"), (m, _) => new ExileGraveyardCardsAdditionalCost(WordToInt(m.Groups[1].Value), m.Groups[1].Value + " creature cards", c => CurrentTypes.HasType(c, CardType.Creature))),
        (Form("exile an instant or sorcery card from your graveyard"), (_, _) => new ExileGraveyardCardsAdditionalCost(1, "an instant or sorcery card", c => CurrentTypes.HasType(c, CardType.Instant) || CurrentTypes.HasType(c, CardType.Sorcery))),
        (Form("exile " + Number + " instant and/or sorcery cards from your graveyard"), (m, _) => new ExileGraveyardCardsAdditionalCost(WordToInt(m.Groups[1].Value), m.Groups[1].Value + " instant and/or sorcery cards", c => CurrentTypes.HasType(c, CardType.Instant) || CurrentTypes.HasType(c, CardType.Sorcery))),
        (Form("return a land you control to its owner's hand"), (_, _) => new ReturnPermanentYouControlAdditionalCost("a land", p => CurrentTypes.HasType(p, CardType.Land))),
        (Form("return a creature you control to its owner's hand"), (_, _) => new ReturnPermanentYouControlAdditionalCost("a creature", p => CurrentTypes.HasType(p, CardType.Creature))),
        (Form("reveal a creature card from your hand"), (_, _) => new RevealACardAdditionalCost("a creature card", c => CurrentTypes.HasType(c, CardType.Creature))),
        (Form("reveal a colorless creature card from your hand"), (_, _) => new RevealACardAdditionalCost("a colorless creature card", c => CurrentTypes.HasType(c, CardType.Creature) && Majik.Core.Cards.CardColors.GetColors(c).Count == 0)),
        (Form("discard a land card"), (_, _) => new DiscardTypedCardAdditionalCost(CardType.Land)),
        (Form("put a -1/-1 counter on a creature you control"), (_, _) => new MinusCounterOnCreatureAdditionalCost()),
        (Form("tap an untapped creature you control"), (_, _) => new TapUntappedPermanentsAdditionalCost(1, "an untapped creature", p => CurrentTypes.HasType(p, CardType.Creature))),
        (Form("tap " + Number + " untapped creatures you control"), (m, _) => new TapUntappedPermanentsAdditionalCost(WordToInt(m.Groups[1].Value), m.Groups[1].Value + " untapped creatures", p => CurrentTypes.HasType(p, CardType.Creature))),
        (Form("tap three untapped white creatures you control"), (_, _) => new TapWhiteCreaturesAdditionalCost(3)),
        (Form("tap " + Number + " untapped creatures and/or lands you control"), (m, _) => new TapUntappedPermanentsAdditionalCost(WordToInt(m.Groups[1].Value), m.Groups[1].Value + " untapped creatures and/or lands", p => CurrentTypes.HasType(p, CardType.Creature) || CurrentTypes.HasType(p, CardType.Land))),
        (Form("tap " + Number + " untapped artifacts, creatures, and/or lands you control"), (m, _) => new TapUntappedPermanentsAdditionalCost(WordToInt(m.Groups[1].Value), m.Groups[1].Value + " untapped artifacts, creatures, and/or lands", p => CurrentTypes.HasType(p, CardType.Artifact) || CurrentTypes.HasType(p, CardType.Creature) || CurrentTypes.HasType(p, CardType.Land))),
        (Form("tap an untapped artifact you control"), (_, _) => new TapUntappedPermanentsAdditionalCost(1, "an untapped artifact", p => CurrentTypes.HasType(p, CardType.Artifact))),
        (Form(@"behold an? (\w+)"), (m, _) => new BeholdAdditionalCost(Enum.Parse<CardSubtype>(m.Groups[1].Value, ignoreCase: true))),
        (Form(@"pay (\d+) life"), (m, _) => new PayLifeAdditionalCost(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))),
    };

    private static IAdditionalCost Sacrifice(int count, string noun, Func<Majik.Core.Cards.Permanent, bool> eligible, IEventBus? bus) =>
        new SacrificePermanentsAdditionalCost(count, noun, eligible, bus);

    private static readonly Regex ManaOnly = new("^pay " + Mana + "$", RegexOptions.CultureInvariant);

    /// <summary>The cost clause of the sentence ("sacrifice a creature"), or
    /// <see langword="null"/> when the text has none.</summary>
    public static string? Find(string? oracleText)
    {
        var m = Sentence.Match(oracleText ?? string.Empty);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static readonly Regex GraveyardCast = new(
        @"^(?:[\w' ]+ — )?You may cast this card from your graveyard by ([^.]+?) in addition to paying its other costs\.",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex Gerund = new(
        @"\b(exil|discard|pay|sacrific)ing\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>CR 601.3, 118.8 — the cost clause of "You may cast this card
    /// from your graveyard by … in addition to paying its other costs", worded
    /// as an additional cost ("exile four …"); null when the text has none or
    /// its wording is not modelled, so the cast is not permitted.</summary>
    public static string? FindGraveyardCast(string? oracleText)
    {
        var m = GraveyardCast.Match(oracleText ?? string.Empty);
        if (!m.Success) return null;
        var clause = Gerund.Replace(m.Groups[1].Value, verb =>
            verb.Groups[1].Value + (verb.Groups[1].Value.EndsWith('l') || verb.Groups[1].Value.EndsWith('c') ? "e" : ""));
        return Parse(clause, eventBus: null) is null ? null : clause;
    }

    /// <summary>"you may …": an optional cost, chosen with the cast.</summary>
    public static bool IsOptional(string clause) =>
        clause.StartsWith("you may ", StringComparison.OrdinalIgnoreCase);

    /// <summary>The costs the clause names, or <see langword="null"/> when its
    /// wording is not modelled.</summary>
    public static IReadOnlyList<IAdditionalCost>? Parse(string clause, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(clause);
        var text = clause.Trim().ToLowerInvariant();
        if (Single(text, eventBus) is { } single) return new[] { single };
        // "A and B": both are paid (Ruthless Disposal).
        foreach (var at in Splits(text, " and "))
        {
            if (Single(text[..at], eventBus) is { } first && Single(text[(at + 5)..], eventBus) is { } second)
                return new[] { first, second };
        }
        // "A or B", "A, B, or C": one of them (CR 601.2f), a "pay {N}" option
        // joining the total cost.
        var options = text.Replace(", or ", " or ", StringComparison.Ordinal).Replace(", ", " or ", StringComparison.Ordinal);
        return OneOf(options, eventBus) is { } oneOf ? new IAdditionalCost[] { oneOf } : null;
    }

    private static IAdditionalCost? Single(string text, IEventBus? eventBus)
    {
        foreach (var (wording, build) in Forms)
        {
            var m = wording.Match(text);
            if (!m.Success) continue;
            try
            {
                return build(m, eventBus);
            }
            catch (ArgumentException)
            {
                return null; // e.g. a subtype the engine has no value for.
            }
        }
        return null;
    }

    /// <summary>The text as options separated by " or ", each a single
    /// wording or "pay {N}"; null when any part is not modelled. A split is
    /// tried at every " or ", so "sacrifice a creature or enchantment or pay
    /// {2}" reads as two options, not three.</summary>
    private static OneOfAdditionalCost? OneOf(string text, IEventBus? eventBus)
    {
        var options = Options(text, eventBus);
        if (options is null || options.Count < 2) return null;
        var mana = options.OfType<ManaCost>().ToList();
        if (mana.Count > 1) return null;
        return new OneOfAdditionalCost(options.OfType<IAdditionalCost>().ToList(), mana.FirstOrDefault());
    }

    private static List<object>? Options(string text, IEventBus? eventBus)
    {
        if (OptionOf(text, eventBus) is { } whole) return new List<object> { whole };
        foreach (var at in Splits(text, " or "))
        {
            if (OptionOf(text[..at], eventBus) is not { } first) continue;
            if (Options(text[(at + 4)..], eventBus) is { } rest)
            {
                rest.Insert(0, first);
                return rest;
            }
        }
        return null;
    }

    private static object? OptionOf(string text, IEventBus? eventBus)
    {
        var mana = ManaOnly.Match(text);
        if (mana.Success)
        {
            try { return ManaCost.Parse(mana.Groups[1].Value.ToUpperInvariant()); }
            catch (FormatException) { return null; }
            catch (ArgumentException) { return null; }
        }
        return Single(text, eventBus);
    }

    private static IEnumerable<int> Splits(string text, string separator)
    {
        for (var at = text.IndexOf(separator, StringComparison.Ordinal); at > 0;
             at = text.IndexOf(separator, at + 1, StringComparison.Ordinal))
            yield return at;
    }

    private static Regex Form(string wording) =>
        new("^" + wording + "$", RegexOptions.CultureInvariant);

    private static int WordToInt(string word) => word switch
    {
        "two" => 2, "three" => 3, "four" => 4, "five" => 5, "six" => 6,
        "seven" => 7, "eight" => 8, "nine" => 9, "ten" => 10,
        _ => throw new ArgumentException(word),
    };
}
