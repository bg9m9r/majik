using Majik.Core.Rules;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData;

/// <summary>
/// In-memory model for a single Scryfall card. Populated from the
/// embedded <c>modern-cards.json.gz</c> resource at startup; one row per
/// distinct card name across the pool (cards Modern, Legacy, Vintage or Commander has, banned ones included). There is no database
/// behind this type — the previous EF-Core entity has been replaced with
/// a plain POCO. See <see cref="EmbeddedCardRepository"/> for the loader.
///
/// Mutability is preserved (settable properties) so test fixtures that
/// hand-construct entities with the property-initializer syntax keep
/// compiling; production code treats instances as immutable once placed
/// in the in-memory dictionary.
/// </summary>
public sealed class CardEntity
{
    /// <summary>Unique Scryfall ID — retained for traceability when
    /// debugging which printing seeded a name; not used by gameplay.</summary>
    public string ScryfallId { get; set; } = "";

    /// <summary>Card name. Case-sensitive collation matches the
    /// dictionary key in <see cref="EmbeddedCardRepository"/>.</summary>
    public string Name { get; set; } = "";

    /// <summary>Mana cost string (e.g. <c>{1}{R}</c>). Null for lands.</summary>
    public string? ManaCost { get; set; }

    /// <summary>Converted mana cost / mana value.</summary>
    public int? Cmc { get; set; }

    /// <summary>Full type line (e.g. <c>Creature — Human Wizard</c>).</summary>
    public string TypeLine { get; set; } = "";

    /// <summary>Oracle text. Parsers walk this at game-start time.</summary>
    public string? OracleText { get; set; }

    /// <summary>Power (creatures). May be <c>*</c>, <c>X</c>, etc.</summary>
    public string? Power { get; set; }

    /// <summary>Toughness (creatures). May be <c>*</c>, <c>X</c>, etc.</summary>
    public string? Toughness { get; set; }

    /// <summary>Loyalty (planeswalkers).</summary>
    public int? Loyalty { get; set; }

    /// <summary>Colors as JSON array string (e.g. <c>["R"]</c>). Empty
    /// array for colorless.</summary>
    public string Colors
    {
        get => PrintedColorsJson ?? "[]";
        set => PrintedColorsJson = value;
    }

    // The seed can omit colors. Preserve that distinction for the physical print.
    internal string? PrintedColorsJson { get; set; } = "[]";

    /// <summary>Color identity as JSON array string.</summary>
    public string ColorIdentity
    {
        get => _colorIdentity;
        set
        {
            _colorIdentity = value;
            Identity = ColorSets.Parse(value);
        }
    }

    private string _colorIdentity = "[]";

    /// <summary>CR 903.4: the card's colour identity, read once from
    /// <see cref="ColorIdentity"/> when the row is loaded. It is the card
    /// data's value (Scryfall's); <c>ColorIdentityByRuleTests</c> recomputes it
    /// by rule over the whole pool. Deck construction reads it
    /// (<see cref="DeckValidator"/>); no rule of play does.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ColorSet Identity { get; private set; }

    /// <summary>Keywords as JSON array string, consumed by
    /// <see cref="KeywordBinder"/> in place of the keyword lines of the
    /// Oracle text. The loader leaves it empty on purpose: Scryfall's list
    /// (<see cref="ScryfallKeywords"/>) names keyword actions and ability
    /// words too, and has no parameters.</summary>
    public string Keywords { get; set; } = "[]";

    /// <summary>Scryfall's legality per format: format name (<c>modern</c>,
    /// <c>legacy</c>, ...) to <c>legal</c>, <c>restricted</c> or <c>banned</c>.
    /// A format that is not listed does not have the card. Deck construction
    /// reads it through <see cref="LegalityIn"/>. The loader gives an immutable
    /// map that every game and every simulated copy shares.</summary>
    public IReadOnlyDictionary<string, string> Legalities { get; set; } =
        System.Collections.Frozen.FrozenDictionary<string, string>.Empty;

    /// <summary>Whether a deck of <paramref name="format"/> may hold the card.</summary>
    public CardLegality LegalityIn(GameFormat format) =>
        Legalities.GetValueOrDefault(format.Key()) switch
        {
            "legal" => CardLegality.Legal,
            "restricted" => CardLegality.Restricted,
            "banned" => CardLegality.Banned,
            _ => CardLegality.NotLegal,
        };

    /// <summary>Whether the engine has a hand-written factory + binder
    /// pipeline for this card and does not refuse it. Computed from the card
    /// registry when the pool loads, not stored in the seed;
    /// <see cref="EmbeddedCardRepository.SetImplemented"/> throws.
    /// </summary>
    public bool IsImplemented { get; set; }

    /// <summary>Scryfall set code of "a printing". Not populated by the
    /// embedded seed (see <see cref="FirstSet"/> and <see cref="LatestSet"/>)
    /// — kept on the POCO so test fixtures that initialize it via
    /// object-initializer syntax continue to compile.</summary>
    public string? Set { get; set; }

    /// <summary>Scryfall collector number. Same rationale as
    /// <see cref="Set"/> — preserved as a non-load-bearing stub.</summary>
    public string? CollectorNumber { get; set; }

    // The fields below describe the card for the card-data tools (the refresh
    // diff, the per-set report), for clients and for the deck check. No rule of
    // play reads them; whether a new card is playable reads FirstReleased and
    // JoinedPool (NewCards).

    /// <summary>Scryfall Oracle id: the same card across printings, errata
    /// and renames.</summary>
    public string? OracleId { get; set; }

    /// <summary>Set code of the release that brought the card: its earliest
    /// paper printing in a core set, expansion or draft set, else in another
    /// product. Scryfall rates legality per card, so for a card older than the
    /// format this is the original set.</summary>
    public string? FirstSet { get; set; }

    /// <summary>Release date of that printing, <c>yyyy-MM-dd</c>.</summary>
    public string? FirstReleased { get; set; }

    /// <summary>Set code of the card's newest printing.</summary>
    public string? LatestSet { get; set; }

    /// <summary>Scryfall layout (<c>normal</c>, <c>transform</c>, <c>saga</c>, ...).</summary>
    public string? Layout { get; set; }

    /// <summary>Scryfall's parsed keyword list: keyword abilities, keyword
    /// actions and ability words, without parameters.</summary>
    public IReadOnlyList<string> ScryfallKeywords { get; set; } = [];

    /// <summary>Date of the refresh that brought the row into the pool,
    /// <c>yyyy-MM-dd</c>; null for a card the pool had before 2026-12-07.</summary>
    public string? JoinedPool { get; set; }

    public IReadOnlyList<string>? ColorIndicator { get; set; }
    public int? Defense { get; set; }

    // Assigned when the seed is indexed. Reversible printings share the ordinary Oracle record.
    internal CardEntity? CanonicalRow { get; set; }
    // Assigned when the seed is indexed: the card data names the pair across three rows.
    internal Majik.Core.Definitions.MeldPair? Meld { get; set; }
    internal string? FaceImportDiagnostic { get; set; }

    private Majik.Core.Definitions.CardDefinition? _printedDefinition;
    internal Majik.Core.Definitions.CardDefinition Print => FaceImportDiagnostic is { } error
        ? throw new InvalidDataException(error) : CanonicalRow?.Print ??
        LazyInitializer.EnsureInitialized(ref _printedDefinition, () => SeedFaces.Read(this));

    /// <summary>The card's faces; empty for a single-faced card.</summary>
    public IReadOnlyList<CardEntityFace> Faces { get; set; } = [];
}
