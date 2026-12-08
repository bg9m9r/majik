using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Simulation;

/// <summary>
/// Result of <see cref="GameStateCloner.Clone"/>: cloned players plus the
/// remap tables the sandbox builder needs to re-link subsystems.
/// </summary>
public sealed class ClonedGame
{
    public required IReadOnlyList<Player> Players { get; init; }
    public required IReadOnlyDictionary<Player, Player> PlayerMap { get; init; }   // original -> clone
    public required IReadOnlyDictionary<Guid, ICard> CardMap { get; init; }        // InstanceId -> cloned card

    /// <summary>
    /// Cloned stack, or null if no live stack was provided to
    /// <see cref="GameStateCloner.Clone"/>. Only <see cref="Majik.Core.Spells.Spell"/>
    /// stack objects are cloned; activated/triggered abilities are not carried over
    /// (see GameStateCloner for the escalation note).
    /// </summary>
    public Majik.Core.Stack.Stack? Stack { get; init; }

    /// <summary>
    /// Cloned per-turn tally (the copy's own <c>GameServices.TurnState</c>),
    /// or null if no live TurnState was provided.
    /// </summary>
    public TurnState? TurnState { get; init; }

    /// <summary>
    /// The copy's own <see cref="ContinuousEffectsService"/>,
    /// containing re-registered sim-cloneable effects (e.g.
    /// <see cref="Majik.Core.Effects.PtEffects.Lord"/>) that were active on the live battlefield.
    /// Null when the original board had no live CES (no permanent had
    /// <see cref="Majik.Core.Cards.Permanent.ActiveEffects"/> wired).
    /// All cloned battlefield permanents have their
    /// <see cref="Majik.Core.Cards.Permanent.ActiveEffects"/> pointed at this
    /// service so anthems / lords apply correctly in the search sandbox.
    /// </summary>
    public ContinuousEffectsService? Effects { get; init; }

    public Player PlayerFor(Player original) => PlayerMap[original];

    /// <summary>
    /// #4757 — the copy's card for a card of the copied game: the copied card
    /// with the same id, or the copy's own object for a card that game holds
    /// in no zone (a face-down permanent that has left the battlefield, a
    /// token that has ceased to exist). Never the live card.
    /// </summary>
    internal Card CopyOf(Card live) => Rebinder.CopyOf(live);

    /// <summary>
    /// #4757 — what gave this copy its own objects: anything of the copied
    /// game that is carried into the copy after the cards (a record of last
    /// known information, a registered replacement effect) goes through it, so
    /// the copy holds its own object for it, bound to the copy's cards, players
    /// and services.
    /// </summary>
    internal SimRebinder Rebinder { get; init; } = null!;
}
