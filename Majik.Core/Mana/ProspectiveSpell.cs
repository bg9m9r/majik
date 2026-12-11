using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Spells;
using Majik.Core.Targeting;

namespace Majik.Core.Mana;

/// <summary>
/// CR 106.4 — a card as the spell it would become, for asking a mana spend
/// restriction ("spend this mana only to cast a legendary spell") before the
/// card is cast: an offer or a bot deciding what it can pay. It is never put on
/// a stack and never resolves, and it draws no game id, so probing it does not
/// change the game.
/// </summary>
public sealed class ProspectiveSpell : ISpell
{
    public ProspectiveSpell(ICard card, Player caster)
    {
        Card = card ?? throw new ArgumentNullException(nameof(card));
        Controller = caster ?? throw new ArgumentNullException(nameof(caster));
    }

    public ICard Card { get; }
    public int? ChosenX { get; init; }
    public Player Controller { get; }
    public Guid Id => Guid.Empty;
    public DateTime Timestamp => DateTime.MinValue;
    public bool IsResolving => false;
    public IReadOnlyList<ITarget> Targets => Array.Empty<ITarget>();
    public IReadOnlyList<ICost> Costs => Array.Empty<ICost>();
    public bool CannotBeCountered => false;

    public ValueTask ResolveAsync(
        Majik.Core.Players.Agents.IPlayerAgent? agent, Majik.Core.Game.GameContext? game, CancellationToken ct = default) =>
        throw new InvalidOperationException("A prospective spell is a probe; it never resolves.");
}
