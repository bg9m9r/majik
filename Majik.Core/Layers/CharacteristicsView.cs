using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Layers;

/// <summary>
/// CR 613 — every object's characteristics after the layers: the answer of
/// <see cref="LayerEngine.Compute"/>. Immutable once returned.
/// <para>A selector or a formula of a layer part is handed the view under
/// construction: the characteristics as the layers applied so far leave them
/// (CR 613.6, 613.8). That view is valid for the call only.</para>
/// </summary>
public sealed class CharacteristicsView
{
    private readonly ObjectCharacteristics[] _rows;

    internal CharacteristicsView(BoardState board, ObjectCharacteristics[] rows)
    {
        Board = board;
        _rows = rows;
    }

    /// <summary>The board the view was computed from.</summary>
    public BoardState Board { get; }

    /// <summary>The characteristics of <paramref name="obj"/>.</summary>
    /// <exception cref="KeyNotFoundException">No such object on the board.</exception>
    public ObjectCharacteristics this[ObjectRef obj] =>
        Board.IndexOf(obj) is var i and >= 0
            ? _rows[i]
            : throw new KeyNotFoundException($"{obj} is not an object of this board (CR 400.7).");

    public bool TryGet(ObjectRef obj, out ObjectCharacteristics characteristics)
    {
        var i = Board.IndexOf(obj);
        characteristics = i >= 0 ? _rows[i] : ObjectCharacteristics.Blank;
        return i >= 0;
    }

    /// <summary>Every object with its characteristics, in board order.</summary>
    public IEnumerable<(BoardObject Object, ObjectCharacteristics Now)> Objects
    {
        get
        {
            for (var i = 0; i < _rows.Length; i++) yield return (Board.Objects[i], _rows[i]);
        }
    }

    internal ObjectCharacteristics Row(int index) => _rows[index];
}

/// <summary>
/// What a selector, a formula or a player selector of a layer part reads: the
/// view under construction, the object the effect comes from and "you".
/// </summary>
/// <param name="View">The characteristics as the layers applied so far leave them.</param>
/// <param name="Source">The object whose ability generates the effect, or the
/// spell or permanent whose resolving spell or ability created it. It may no
/// longer be on the board.</param>
/// <param name="You">The effect's controller: the controller of
/// <paramref name="Source"/> in <paramref name="View"/> for a static ability's
/// effect, the controller of the spell or ability for a created one.</param>
public readonly record struct EffectScope(CharacteristicsView View, ObjectRef Source, PlayerRef You);
