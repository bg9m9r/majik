using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// CR 604.3 / 208.2a — a characteristic-defining ability that sets power,
/// toughness or both ("Tarmogoyf's power is equal to …"). It is the object's
/// own ability, not a continuous effect something has to register: it works in
/// every zone, and on the battlefield it applies in layer 7a (CR 613.4a), so
/// later layers, counters included, build on it, and an effect that removes
/// all abilities (layer 6) removes it. It is a copiable value (CR 707.2).
///
/// <para>Declare it where the card is built (<c>Create(Player)</c>) with
/// <see cref="Creature.DefinePowerToughness"/>, or on a token with
/// <c>TokenFactory.TokenSpec.DefinedPowerToughness</c>. The values read the
/// game through <see cref="CharacteristicContext"/> and capture nothing, so a
/// copy or a search-sandbox clone evaluates them for itself.</para>
/// </summary>
/// <param name="Power">Null when the printed power is a number.</param>
/// <param name="Toughness">Null when the printed toughness is a number.</param>
public sealed record CharacteristicPowerToughness(
    Func<CharacteristicContext, int>? Power = null,
    Func<CharacteristicContext, int>? Toughness = null)
{
    /// <summary>"Power and toughness are each equal to …".</summary>
    public static CharacteristicPowerToughness Each(Func<CharacteristicContext, int> value) => new(value, value);
}

/// <summary>What an object's own power and toughness ability
/// (<see cref="CharacteristicPowerToughness"/>, <see cref="PowerToughnessModifier"/>)
/// reads: itself, "you" and the players.</summary>
public sealed class CharacteristicContext
{
    private readonly Effects.ContinuousEffectsService? _layers;

    private CharacteristicContext(Permanent self, Player you, IReadOnlyList<Player> players, Effects.ContinuousEffectsService? layers)
    {
        Self = self;
        You = you;
        Players = players;
        _layers = layers;
    }

    /// <summary>The object whose ability this is ("each other artifact").</summary>
    public Permanent Self { get; }

    /// <summary>The object's controller on the battlefield or stack, else its
    /// owner (CR 108.4a, 109.5).</summary>
    public Player You { get; }

    /// <summary>Every player in the game. A card built outside a game knows only <see cref="You"/>.</summary>
    public IReadOnlyList<Player> Players { get; }

    /// <param name="layers">The game's layer system: its player roster and
    /// effective types. Defaults to the one the object is wired to.</param>
    internal static CharacteristicContext? For(Permanent source, Effects.ContinuousEffectsService? layers = null)
    {
        var you = source.Zone is ZoneType.Battlefield or ZoneType.Stack
            ? source.Controller ?? source.Owner
            : source.Owner ?? source.Controller;
        if (you is null) return null;
        layers ??= source.ActiveEffects;
        var players = layers?.PlayersProvider?.Invoke()?.ToList();
        return new CharacteristicContext(source, you, players ?? [you], layers);
    }

    public IEnumerable<ICard> YourGraveyard => You.Zones.Graveyard.GetCards();

    public IEnumerable<ICard> AllGraveyards => Players.SelectMany(p => p.Zones.Graveyard.GetCards());

    public IEnumerable<ICard> OpponentsGraveyards =>
        Players.Where(p => !ReferenceEquals(p, You)).SelectMany(p => p.Zones.Graveyard.GetCards());

    public IEnumerable<ICard> CardsYouOwnInExile =>
        Players.SelectMany(p => p.Zones.Exile.GetCards()).Where(c => ReferenceEquals(c.Owner, You));

    /// <summary>
    /// The permanents of <paramref name="type"/> you control, wherever their
    /// owner's zone lists them. Types are read after layer 4 (an animated land
    /// is a creature); the read never runs layer 7, so a creature counting
    /// itself does not re-enter its own layer pass.
    /// </summary>
    public IEnumerable<ICard> PermanentsYouControl(CardType type) =>
        Players.SelectMany(p => p.Zones.Battlefield.GetCards())
            .Where(c => ReferenceEquals(c.Controller ?? c.Owner, You))
            .Where(c => c is Permanent { ActiveEffects: { } layers } p
                ? layers.EffectiveTypes(p).Contains(type)
                : c.CardTypes.Contains(type));

    /// <summary>CR 207.2c — basic land types among lands you control.</summary>
    public int Domain => Rules.Domain.CountTypes(You, _layers);

    /// <summary>Colour after layer 5 (CR 613.1e), without running layer 7.</summary>
    public static bool IsColorless(ICard card) =>
        (card is Permanent { ActiveEffects: { } layers } p ? layers.EffectiveColors(p) : CardColors.GetColors(card)).Count == 0;
}
