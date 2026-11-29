using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Rules;

/// <summary>
/// CR 402.2 — each player's maximum hand size is normally seven; at the
/// cleanup step the active player discards down to it (CR 514.1). An effect
/// can say a player has no maximum hand size:
/// <list type="bullet">
/// <item>for the rest of the game (Sea Gate Restoration, the Wrenn and
/// Seven emblem): <see cref="Player.RemoveMaximumHandSizeForRestOfGame"/>;</item>
/// <item>while a permanent is on the battlefield under that player's control
/// (Reliquary Tower): the permanent has a <see cref="NoMaximumHandSizeAbility"/>.</item>
/// </list>
/// </summary>
public static class MaximumHandSize
{
    public const int Default = 7;

    /// <summary>The maximum hand size of <paramref name="player"/>, or null
    /// when they have none. <paramref name="players"/> are every player in
    /// the game: a permanent lives in its owner's battlefield zone but
    /// counts for its controller.</summary>
    public static int? For(Player player, IEnumerable<Player> players)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(players);
        if (player.HasNoMaximumHandSizeForRestOfGame) return null;
        var fromPermanent = players
            .SelectMany(p => p.Zones.Battlefield.GetCards())
            .OfType<Permanent>()
            .Any(perm => ReferenceEquals(perm.Controller ?? perm.Owner, player)
                && perm.Abilities.OfType<NoMaximumHandSizeAbility>().Any());
        return fromPermanent ? null : Default;
    }
}

/// <summary>"You have no maximum hand size." on a permanent (CR 402.2):
/// its controller has no maximum hand size while it is on the battlefield.</summary>
public sealed class NoMaximumHandSizeAbility : IStaticAbility
{
    public NoMaximumHandSizeAbility(Permanent source) => Permanent = source ?? throw new ArgumentNullException(nameof(source));

    public Permanent Permanent { get; }
    public object Source => Permanent;
    public Player Controller => Permanent.Controller ?? Permanent.Owner!;
    public string Description => "You have no maximum hand size.";
    public bool IsActive() => true;
    public void ApplyEffect() { }
}