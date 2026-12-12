using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.Definitions;

/// <summary>
/// The one thing an effect node sees while it resolves: the slot contract of a
/// definition. It is a read-only view over the <see cref="ResolutionContext"/>
/// and copies no state: the controller ("you", CR 109.5), the source and its
/// last-known information (CR 113.7a), the chosen targets by slot (CR 115),
/// the announced X (CR 107.3), the chosen modes (CR 700.2) and the values of the
/// source's links (CR 607.2d). A node captures nothing else.
/// </summary>
public sealed class EffectContext
{
    private readonly ResolutionContext _resolution;
    private readonly ICard? _card;

    internal ResolutionContext Resolution => _resolution;

    internal EffectContext(ResolutionContext resolution, ICard? card)
    {
        _resolution = resolution ?? throw new ArgumentNullException(nameof(resolution));
        _card = card;
    }

    /// <summary>"You" (CR 109.5): the controller of the resolving spell or ability.</summary>
    public Player Controller => _resolution.YouOf((_card?.Controller ?? _card?.Owner)!);

    /// <summary>The source permanent, read off the resolving context so a
    /// re-sourced ability (CR 707.2) acts on its new bearer; the card the
    /// ability was built on when the context names none.</summary>
    public Permanent? Source => _resolution.Source ?? _card as Permanent;

    internal Permanent? CurrentSource => SourceHasLeft ? null : Source;

    /// <summary>CR 400.7 — the source has left the battlefield since the ability
    /// was put on the stack: it is a new object now, and "this creature" is none
    /// of it. Last-known information (<see cref="SourceView"/>) is for reading.</summary>
    public bool SourceHasLeft => Source is { } source && _resolution.SourceHasLeft(source);

    /// <summary>CR 113.7a — the source as it last existed on the battlefield
    /// once it has left (a permanent sacrificed as a cost).</summary>
    internal IObjectView SourceView =>
        _resolution.SourceView((Card?)(Source ?? _card ?? _resolution.SourceCard)
            ?? throw new InvalidOperationException("An effect with no source card has no last-known information."));

    /// <summary>The first object chosen for target slot <paramref name="slot"/>
    /// when the spell or ability was put on the stack, or null (CR 608.2b).</summary>
    public object? Target(int slot)
    {
        var picks = Targets(slot);
        return picks.Count == 0 ? null : picks[0];
    }

    /// <summary>Every still-legal object chosen for one occurrence of "target" (CR 608.2b).</summary>
    public IReadOnlyList<object> Targets(int slot) =>
        slot >= 0 && slot < _resolution.ChosenTargets.Count ? _resolution.ChosenTargets[slot] : [];

    /// <summary>CR 107.3 — the X announced for the ability; zero when there is none.</summary>
    public int X => _resolution.ChosenX ?? 0;

    /// <summary>CR 700.2 — the modes chosen for the spell, in the order chosen.</summary>
    public IReadOnlyList<int> ChosenModes => _resolution.ChosenModes ?? Array.Empty<int>();

    /// <summary>The permanents chosen targets are read against: the game the
    /// ability resolves in, as the live definition reads it.</summary>
    internal LiveScope Scope => new(Source, Controller, Source?.ActiveEffects);

    /// <summary>This context for the effect of one mode of a modal spell: a mode's
    /// targets are its own (CR 700.2c), so its slot 0 is the first of the
    /// <paramref name="count"/> slots from <paramref name="offset"/> that the spell's
    /// targets hold for it.</summary>
    internal EffectContext ForMode(int mode, int offset, int count)
    {
        var all = _resolution.ChosenTargets;
        var own = new List<IReadOnlyList<object>>(count);
        for (var i = 0; i < count; i++)
            own.Add(offset + i < all.Count ? all[offset + i] : Array.Empty<object>());
        return new(_resolution with { ChosenModes = new[] { mode }, ChosenTargets = own }, _card);
    }
}
