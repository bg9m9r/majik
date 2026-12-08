namespace Majik.Core.Game.Proposals;

/// <summary>
/// CR 732.1 — what a proposed cast or activation has done to the game, so one
/// that cannot be completed is undone, last change first. A stage that changes
/// the game records how to take the change back as it makes it.
/// <para>What an entry cannot take back it names: CR 732.1 lets a mana ability
/// stay activated, and forbids reversing one that moved cards of a
/// library.</para>
/// </summary>
internal sealed class ProposalJournal
{
    private readonly Stack<Func<IReadOnlyList<string>>> _entries = new();

    /// <summary>A change that is undone completely.</summary>
    public void Record(Action undo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        _entries.Push(() =>
        {
            undo();
            return Array.Empty<string>();
        });
    }

    /// <summary>A change whose undo says what stays, and why.</summary>
    public void Record(Func<IReadOnlyList<string>> undo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        _entries.Push(undo);
    }

    /// <summary>Undo everything, last first. Returns what stays.</summary>
    public IReadOnlyList<string> Reverse()
    {
        var kept = new List<string>();
        while (_entries.Count > 0) kept.AddRange(_entries.Pop()());
        return kept;
    }
}
