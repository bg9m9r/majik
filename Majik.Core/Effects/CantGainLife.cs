using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 119.6 / 614.1 — "players can't gain life", "your opponents can't gain
/// life this turn": a replacement of <see cref="LifeGainIntent"/> that gains
/// nothing for the players it covers. Every way of gaining life (a spell, a
/// trigger, lifelink) reaches <see cref="Player.GainLife"/>, which applies the
/// game's replacement bus.
/// </summary>
public sealed class CantGainLife : IReplacementEffect<LifeGainIntent>, IEndOfTurnExpirable, IReplacementSource
{
    /// <inheritdoc />
    public Majik.Core.Cards.ICard? Source { get; }

    /// <summary>"Can't gain life" (CR 614.17, 119.7).</summary>
    public bool IsProhibition => true;

    private readonly Func<Player, bool> _covers;

    /// <param name="covers">The players who can't gain life (null: every player).</param>
    /// <param name="untilEndOfTurn">True for "this turn" (CR 514.2): dropped in the cleanup step.</param>
    public CantGainLife(Func<Player, bool>? covers = null, bool untilEndOfTurn = false, Majik.Core.Cards.ICard? source = null)
    {
        Source = source;
        _covers = covers ?? (_ => true);
        ExpiresAtEndOfTurn = untilEndOfTurn;
    }

    public bool OneShot => false;
    public object? Tag => this;
    public bool ExpiresAtEndOfTurn { get; }

    public bool Applies(LifeGainIntent intent, IReadOnlyList<object> history) =>
        intent.Amount > 0 && _covers(intent.Target);

    public LifeGainIntent Replace(LifeGainIntent intent, IReadOnlyList<object> history) =>
        intent with { Amount = 0 };

    /// <summary>
    /// CR 611.3a — a static "players can't gain life" of <paramref name="source"/>:
    /// registered on <paramref name="bus"/> while the source is on the
    /// battlefield. Returns the action that removes it (for
    /// <see cref="CardData.CardBuildContext.WhileOnBattlefield"/>).
    /// </summary>
    public static Action WhileOnBattlefield(ReplacementBus bus, ICard source)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(source);
        var effect = new CantGainLife(_ => source.Zone == ZoneType.Battlefield, source: source);
        bus.Register(effect);
        return () => bus.Unregister(effect);
    }
}
