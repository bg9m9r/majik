using System.Collections.Immutable;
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
    /// The game's own stack when explicitly selected, or null when no stack was supplied.
    /// A spell without an executable program remains available for inspection.
    /// </summary>
    public Majik.Core.Stack.Stack? Stack { get; init; }

    /// <summary>Problems restoring supplied stack entries, in source order. An empty report
    /// does not describe pending triggers or work suspended outside the stack.</summary>
    public ImmutableArray<StackCopyIssue> StackCopyIssues => Stack?.CopyIssues ?? [];

    /// <summary>The number of distinct affected stack occurrences.</summary>
    public int IncompleteStackEntryCount => StackCopyIssues.Length;

    /// <summary>
    /// Cloned per-turn tally (the copy's own <c>GameServices.TurnState</c>),
    /// or null if no live TurnState was provided.
    /// </summary>
    public TurnState? TurnState { get; init; }

    /// <summary>
    /// The copy's own <see cref="ContinuousEffectsService"/>,
    /// containing re-registered sim-cloneable effects (e.g.
    /// <see cref="Majik.Core.Effects.PtEffects.Lord"/>) that were active on the live battlefield.
    /// Null when no battlefield permanent had a service and the source game had no registered effects.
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

public enum StackCopyKind { Spell, Activation, Trigger, Other }

[Flags]
public enum StackCopyReason
{
    None = 0,
    MissingSpellProgram = 1,
    UnsupportedActivation = 2,
    UnsupportedTrigger = 4,
    UnsupportedType = 8,
    UnmappedOperand = 16,
}

/// <summary>One affected occurrence, with its zero-based position in the original stack, bottom first.</summary>
public readonly record struct StackCopyIssue(
    int SourceOrdinal, Guid EntryId, StackCopyKind Kind, StackCopyReason Reasons);

/// <summary>An explicit stack copy cannot be driven until all its supplied entries are executable.</summary>
public sealed class IncompleteStackCopyException(ImmutableArray<StackCopyIssue> issues)
    : InvalidOperationException($"Cannot drive a simulation with {issues.Length} incomplete stack entries.")
{
    public ImmutableArray<StackCopyIssue> Issues { get; } = issues;
}
