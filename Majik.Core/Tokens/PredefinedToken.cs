using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;

namespace Majik.Core.Tokens;

/// <summary>
/// CR 111.10 — one predefined token. Its characteristics and abilities are
/// rules text, the same for every card that makes one, so it is defined once:
/// every creation goes through <see cref="TokenFactory.CreatePredefined"/>,
/// and a real game proves the token once for all of those cards (#4889, #4942,
/// <c>PredefinedTokenFamilyInAGameTests</c>).
/// </summary>
public sealed class PredefinedToken
{
    private PredefinedToken(
        string name, string rule, CardType type, IReadOnlyList<CardSubtype> subtypes, string abilityText,
        string? statedName = null, (int Power, int Toughness)? size = null, IReadOnlyList<ManaColor>? colors = null,
        PredefinedTokenFace? backFace = null)
    {
        Name = name;
        Rule = rule;
        Type = type;
        Subtypes = subtypes;
        AbilityText = abilityText;
        StatedName = statedName;
        Size = size;
        Colors = colors ?? [];
        BackFace = backFace;
    }

    /// <summary>The name the effect that creates it uses ("a Treasure token",
    /// "a Cursed Role token").</summary>
    public string Name { get; }

    /// <summary>The rule that defines it.</summary>
    public string Rule { get; }

    /// <summary>Its card type. No predefined token has a mana cost or a
    /// supertype.</summary>
    public CardType Type { get; }

    /// <summary>Its subtypes, as the rule lists them ("Aura Role").</summary>
    public IReadOnlyList<CardSubtype> Subtypes { get; }

    /// <summary>The subtype that tells it from the others: Treasure, Role,
    /// Zombie.</summary>
    public CardSubtype Subtype => Subtypes[^1];

    /// <summary>The name its rule gives it ("named Walker", "named Cursed");
    /// null when the rule gives none.</summary>
    public string? StatedName { get; }

    /// <summary>The name of the token object: the one its rule states, else
    /// the name it is created by.</summary>
    public string TokenName => StatedName ?? Name;

    /// <summary>Its power and toughness, when it is a creature.</summary>
    public (int Power, int Toughness)? Size { get; }

    /// <summary>Its colors. Every predefined token but the Walker is colorless.</summary>
    public IReadOnlyList<ManaColor> Colors { get; }

    /// <summary>Its rules text, as the rule quotes it; a token with two
    /// quoted abilities has a line for each. Empty for a token with none.</summary>
    public string AbilityText { get; }

    /// <summary>The other face of a double-faced token (CR 111.10i); else null.</summary>
    public PredefinedTokenFace? BackFace { get; }

    /// <summary>Whether it is an Aura, created attached to a permanent
    /// (CR 111.10j to 111.10r, 303.7).</summary>
    public bool IsAura => Subtypes.Contains(CardSubtype.Aura);

    /// <summary>Whether its ability is a mana ability (CR 605.1a).</summary>
    public bool MakesMana => this == Treasure || this == Gold || this == Powerstone;

    public static readonly PredefinedToken Treasure = new("Treasure", "111.10a", CardType.Artifact, [CardSubtype.Treasure],
        "{T}, Sacrifice this token: Add one mana of any color.");

    public static readonly PredefinedToken Food = new("Food", "111.10b", CardType.Artifact, [CardSubtype.Food],
        "{2}, {T}, Sacrifice this token: You gain 3 life.");

    public static readonly PredefinedToken Gold = new("Gold", "111.10c", CardType.Artifact, [CardSubtype.Gold],
        "Sacrifice this token: Add one mana of any color.");

    public static readonly PredefinedToken Walker = new("Walker", "111.10d", CardType.Creature, [CardSubtype.Zombie],
        "", statedName: "Walker", size: (2, 2), colors: [ManaColor.Black]);

    public static readonly PredefinedToken Shard = new("Shard", "111.10e", CardType.Enchantment, [CardSubtype.Shard],
        "{2}, Sacrifice this token: Scry 1, then draw a card.");

    public static readonly PredefinedToken Clue = new("Clue", "111.10f", CardType.Artifact, [CardSubtype.Clue],
        "{2}, Sacrifice this token: Draw a card.");

    public static readonly PredefinedToken Blood = new("Blood", "111.10g", CardType.Artifact, [CardSubtype.Blood],
        "{1}, {T}, Discard a card, Sacrifice this token: Draw a card.");

    public static readonly PredefinedToken Powerstone = new("Powerstone", "111.10h", CardType.Artifact, [CardSubtype.Powerstone],
        "{T}: Add {C}. This mana can't be spent to cast a nonartifact spell.");

    public static readonly PredefinedToken Map = new("Map", "111.10s", CardType.Artifact, [CardSubtype.Map],
        "{1}, {T}, Sacrifice this token: Target creature you control explores. Activate only as a sorcery.");

    public static readonly PredefinedToken Junk = new("Junk", "111.10t", CardType.Artifact, [CardSubtype.Junk],
        "{T}, Sacrifice this token: Exile the top card of your library. You may play that card this turn. Activate only as a sorcery.");

    public static readonly PredefinedToken Lander = new("Lander", "111.10u", CardType.Artifact, [CardSubtype.Lander],
        "{2}, {T}, Sacrifice this token: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle.");

    /// <summary>Every predefined token the engine makes, in the order of the rule.</summary>
    public static IReadOnlyList<PredefinedToken> All { get; } =
        [Treasure, Food, Gold, Walker, Shard, Clue, Blood, Powerstone, Map, Junk, Lander];

    /// <summary>The predefined tokens of CR 111.10 the engine does not make,
    /// with their rules. A card that creates one stays refused.</summary>
    public static IReadOnlyDictionary<string, string> NotImplemented { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Incubator"] = "111.10i",
        ["Cursed Role"] = "111.10j",
        ["Monster Role"] = "111.10k",
        ["Royal Role"] = "111.10m",
        ["Sorcerer Role"] = "111.10n",
        ["Virtuous Role"] = "111.10p",
        ["Wicked Role"] = "111.10q",
        ["Young Hero Role"] = "111.10r",
    };

    /// <summary>The token of this name.</summary>
    public static PredefinedToken Named(string name) => All.Single(t => t.Name == name);

    /// <summary>The token of this name, or null.</summary>
    public static PredefinedToken? Find(string name) => All.FirstOrDefault(t => t.Name == name);

    /// <summary>The family's name in a done record's citation: <c>treasure</c>,
    /// <c>cursed-role</c>.</summary>
    public string FamilyName => Name.ToLowerInvariant().Replace(' ', '-');

    public override string ToString() => Name;
}

/// <summary>The back face of a double-faced predefined token (CR 111.10i).</summary>
/// <param name="Name">The name the rule gives the face.</param>
/// <param name="Types">Its card types.</param>
/// <param name="Subtypes">Its subtypes.</param>
/// <param name="Power">Its power.</param>
/// <param name="Toughness">Its toughness.</param>
public sealed record PredefinedTokenFace(
    string Name, IReadOnlyList<CardType> Types, IReadOnlyList<CardSubtype> Subtypes, int Power, int Toughness);
