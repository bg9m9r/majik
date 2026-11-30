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
    };

    /// <summary>The cost clause of the sentence ("sacrifice a creature"), or
    /// <see langword="null"/> when the text has none.</summary>
    public static string? Find(string? oracleText)
    {
        var m = Sentence.Match(oracleText ?? string.Empty);
        return m.Success ? m.Groups[1].Value.Trim() : null;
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
        foreach (var (wording, build) in Forms)
        {
            var m = wording.Match(text);
            if (!m.Success) continue;
            try
            {
                return new[] { build(m, eventBus) };
            }
            catch (ArgumentException)
            {
                return null; // e.g. a subtype the engine has no value for.
            }
        }
        return null;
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
