using Majik.Core.Cards.Types;

namespace Majik.Core.Tokens;

/// <summary>
/// CR 111.10 — one predefined token. Its characteristics and abilities are
/// rules text, the same for every card that makes one, so it is defined once:
/// every creation goes through <see cref="TokenFactory.CreatePredefined"/>,
/// and a real game proves the token once for all of those cards (#4889,
/// <c>PredefinedTokenFamilyInAGameTests</c>).
/// </summary>
public sealed class PredefinedToken
{
    private PredefinedToken(string name, string rule, CardType type, CardSubtype subtype, string abilityText)
    {
        Name = name;
        Rule = rule;
        Type = type;
        Subtype = subtype;
        AbilityText = abilityText;
    }

    /// <summary>The name the effect that creates it uses ("a Treasure token").</summary>
    public string Name { get; }

    /// <summary>The rule that defines it.</summary>
    public string Rule { get; }

    /// <summary>Its card type. Every predefined token the engine makes is
    /// colorless, with no mana cost and no supertype.</summary>
    public CardType Type { get; }

    /// <summary>Its one subtype.</summary>
    public CardSubtype Subtype { get; }

    /// <summary>Its rules text, as the rule quotes it.</summary>
    public string AbilityText { get; }

    public static readonly PredefinedToken Treasure = new("Treasure", "111.10a", CardType.Artifact, CardSubtype.Treasure,
        "{T}, Sacrifice this token: Add one mana of any color.");

    public static readonly PredefinedToken Food = new("Food", "111.10b", CardType.Artifact, CardSubtype.Food,
        "{2}, {T}, Sacrifice this token: You gain 3 life.");

    public static readonly PredefinedToken Shard = new("Shard", "111.10e", CardType.Enchantment, CardSubtype.Shard,
        "{2}, Sacrifice this token: Scry 1, then draw a card.");

    public static readonly PredefinedToken Clue = new("Clue", "111.10f", CardType.Artifact, CardSubtype.Clue,
        "{2}, Sacrifice this token: Draw a card.");

    public static readonly PredefinedToken Blood = new("Blood", "111.10g", CardType.Artifact, CardSubtype.Blood,
        "{1}, {T}, Discard a card, Sacrifice this token: Draw a card.");

    public static readonly PredefinedToken Powerstone = new("Powerstone", "111.10h", CardType.Artifact, CardSubtype.Powerstone,
        "{T}: Add {C}. This mana can't be spent to cast a nonartifact spell.");

    public static readonly PredefinedToken Map = new("Map", "111.10s", CardType.Artifact, CardSubtype.Map,
        "{1}, {T}, Sacrifice this token: Target creature you control explores. Activate only as a sorcery.");

    /// <summary>Every predefined token the engine makes.</summary>
    public static IReadOnlyList<PredefinedToken> All { get; } = [Treasure, Food, Shard, Clue, Blood, Powerstone, Map];

    /// <summary>The predefined tokens of CR 111.10 the engine does not make,
    /// with their rules. A card that creates one stays refused.</summary>
    public static IReadOnlyDictionary<string, string> NotImplemented { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Gold"] = "111.10c",
        ["Walker"] = "111.10d",
        ["Incubator"] = "111.10i",
        ["Cursed Role"] = "111.10j",
        ["Monster Role"] = "111.10k",
        ["Royal Role"] = "111.10m",
        ["Sorcerer Role"] = "111.10n",
        ["Virtuous Role"] = "111.10p",
        ["Wicked Role"] = "111.10q",
        ["Young Hero Role"] = "111.10r",
        ["Junk"] = "111.10t",
        ["Lander"] = "111.10u",
    };

    /// <summary>The token of this name.</summary>
    public static PredefinedToken Named(string name) => All.Single(t => t.Name == name);

    /// <summary>The family's name in a done record's citation: <c>treasure-token</c>.</summary>
    public string FamilyName => Name.ToLowerInvariant() + "-token";

    public override string ToString() => Name;
}
