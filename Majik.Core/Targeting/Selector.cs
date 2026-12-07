using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Targeting;

/// <summary>
/// #4601 (structural step 7.4) — what a description of a set of objects picks
/// out of the game: "creature an opponent controls", "spell with mana value 3 or
/// less", "any target". A selector is data, evaluated against the game as seen
/// by a player (<see cref="SelectorView"/>); it does not hold a game, a player or
/// a card.
///
/// <para>Step 6.2 (#4584, the layer engine's affected sets) uses the same type:
/// whichever of the two lands first defines it, and the other extends it.
/// This PR (7.4) defines it with the kinds the target pipeline needs.</para>
///
/// <para>Kinds:</para>
/// <list type="bullet">
///   <item><see cref="Described"/> — the engine's reading of a target phrase
///   (<see cref="TargetCandidateService.GatherCandidates(string?, GameContext, Player, int?)"/>):
///   the category it names and its riders (controller, colour, type, mana value,
///   power or toughness, tapped, attacking, …). The common shapes are built by
///   <see cref="TargetSpec"/>'s builders.</item>
///   <item><see cref="Objects"/> — a fixed set of objects named when the request
///   was made (legacy: a card that listed its own pool).</item>
///   <item><see cref="Custom"/> — the escape hatch: a function of the view. Every
///   legacy candidate gatherer is one; their number is counted
///   (<c>TargetSpecGuardTests</c>) and only falls (step 7.5, #4602).</item>
/// </list>
/// </summary>
public abstract record Selector
{
    private protected Selector() { }

    /// <summary>The objects this selector picks out, as <paramref name="view"/>'s
    /// player sees the game. Order is stable (the pool order a prompt shows).</summary>
    public abstract IReadOnlyList<object> Select(SelectorView view);

    /// <summary>The engine's reading of a target phrase (CR 115.1): see
    /// <see cref="TargetCandidateService.Classify"/> for the categories and the
    /// riders it reads.</summary>
    public static Selector Described(string description) => new DescribedSelector(description ?? string.Empty);

    /// <summary>A fixed set of objects (legacy).</summary>
    public static Selector Objects(IReadOnlyList<object> objects) => new ObjectsSelector(objects ?? Array.Empty<object>());

    /// <summary>The escape hatch: a function of the view. Counted; prefer
    /// <see cref="Described"/> through a <see cref="TargetSpec"/> builder.</summary>
    public static Selector Custom(Func<GameContext, IReadOnlyList<object>> select) =>
        new CustomSelector(select ?? throw new ArgumentNullException(nameof(select)), Fixed: Array.Empty<object>());

    /// <summary>Legacy (#4601): a request's own pool united with its gatherer's
    /// (<c>TargetRequest.ResolveCandidates</c>).</summary>
    internal static Selector Custom(Func<GameContext, IReadOnlyList<object>> select, IReadOnlyList<object> alsoThese) =>
        new CustomSelector(select, alsoThese);
}

/// <summary>
/// The game as one player sees it when a selector is evaluated: the live
/// <see cref="GameContext"/> seen by <paramref name="Viewer"/> (the controller of
/// the spell or ability), and the X announced for the spell, for a "mana value X"
/// rider (CR 601.2b; null reads the X of the spell being cast now).
/// </summary>
public sealed record SelectorView(GameContext Game, Player Viewer, int? X = null)
{
    /// <summary>The game context seen by <see cref="Viewer"/>.</summary>
    public GameContext AsViewer => Game.AsSeenBy(Viewer);
}

internal sealed record DescribedSelector(string Description) : Selector
{
    public override IReadOnlyList<object> Select(SelectorView view) =>
        TargetCandidateService.GatherCandidates(Description, view.AsViewer, view.Viewer, view.X);
}

internal sealed record ObjectsSelector(IReadOnlyList<object> Fixed) : Selector
{
    public override IReadOnlyList<object> Select(SelectorView view) => Fixed;
}

internal sealed record CustomSelector(Func<GameContext, IReadOnlyList<object>> Gather, IReadOnlyList<object> Fixed) : Selector
{
    public override IReadOnlyList<object> Select(SelectorView view)
    {
        var gathered = Gather(view.AsViewer);
        if (gathered == null || gathered.Count == 0) return Fixed;
        if (Fixed.Count == 0) return gathered;
        // Union, deduped by reference (TargetRequest.ResolveCandidates).
        var merged = new List<object>(Fixed);
        foreach (var g in gathered)
            if (!merged.Any(m => ReferenceEquals(m, g))) merged.Add(g);
        return merged;
    }
}
