using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

internal sealed record ManaSelection(ObjectRef Source, Player Chooser, ManaCost Output);
internal sealed record ManaBundle(IReadOnlyList<ManaUnit> Units, IReadOnlyList<ManaSelection> Choices)
{
    internal ManaCost Output(ManaSpendContext? spend) =>
        ManaCost.FromPool(ManaPool.CountOf(Units.Where(u => spend is null || u.CanSpendOn(spend.Value))));
}

/// <summary>CR 605.1b, 605.4a. Both the dry run and the live activation
/// use the same firings. Only the live path asks players or applies effects.</summary>
internal static class TriggeredMana
{
    // A dry run does not apply effects. A repeated addition on this path cannot
    // certify a payment, but sibling choices can still have terminating outputs.
    private sealed record ProjectionPath(ManaProduction Addition, ProjectionPath? Parent)
    {
        public bool Contains(ManaProduction addition)
        {
            for (var ancestor = this; ancestor != null; ancestor = ancestor.Parent)
                if (ancestor.Addition == addition) return true;
            return false;
        }
    }

    internal static IReadOnlyList<ManaFiring> Match(ManaProduction production, TriggerManager? manager = null) =>
        (manager ?? production.Player.Game?.Services.Triggers)?.ManaFirings(production) ?? [];

    internal static ManaProduction Added(Player player, object? source, ManaCost mana) =>
        new(ManaTriggerEvent.Added, player, source, mana);

    internal static IReadOnlyList<ManaFiring> ForActivation(IManaAbility ability, Player player, ManaCost mana, TriggerManager? manager = null)
    {
        var resolution = new ManaProduction(ManaTriggerEvent.Resolved, player, ability.Source, mana, ability);
        return [.. Match(resolution with { Event = ManaTriggerEvent.Activated, Mana = ManaCost.Zero }, manager),
            .. Match(resolution, manager),
            .. (ability.TapsAsCost && !mana.IsZero ? Match(resolution with { Event = ManaTriggerEvent.TappedForMana }, manager) : [])];
    }

    private static (ManaCost Mana, IReadOnlyList<ManaFiring> Firings) ReadActivation(IManaAbility ability)
    {
        var payer = ability.Controller;
        var mana = Effects.DampingSphereCappedManaAbility.ApplyReplacement(ability, ability.ManaGenerated);
        if (payer.Game is null) return (mana, []);

        var firings = ForActivation(ability, payer, mana);
        if (!mana.IsZero) firings = [.. Match(Added(payer, ability.Source, mana)), .. firings];
        return (mana, firings);
    }

    // Build the causal tree once. Siblings are independent and a child
    // group is shared by all combinations of its preceding siblings.
    private sealed class Group(IReadOnlyList<ManaFiring> firings)
    {
        public IReadOnlyList<ManaFiring> Firings { get; } = firings;
        public Group?[][] Children { get; } = new Group?[firings.Count][];
        public int[] Previous { get; } = new int[firings.Count];
        public int? Maximum { get; set; } = 0;
    }

    private static Group ProjectFirings(IReadOnlyList<ManaFiring> firings, Player payer, bool compact)
    {
        var root = new Group(firings);
        var groups = new List<Group> { root };
        var unfinished = new Group([]) { Maximum = null };
        var work = new Stack<(Group Group, ProjectionPath? Path)>();
        work.Push((root, null));
        while (work.TryPop(out var item))
        {
            var group = item.Group;
            for (var i = 0; i < group.Firings.Count; i++)
            {
                var firing = group.Firings[i];
                var children = group.Children[i] = new Group?[firing.Options.Count];
                for (var j = 0; j < children.Length; j++)
                {
                    var output = firing.Options[j];
                    var next = AfterAddition(firing, output);
                    if (next.Count == 0) continue;
                    var addition = Added(firing.Recipient, firing.Card, output);
                    if (item.Path?.Contains(addition) == true || groups.Count >= LoopSafetyNet.MaxManaFiringsPerResolution)
                    {
                        children[j] = unfinished;
                        continue;
                    }
                    var child = new Group(next);
                    children[j] = child;
                    groups.Add(child);
                    work.Push((child, new ProjectionPath(addition, item.Path)));
                }
                group.Previous[i] = -1;
                if (!compact || children.Length == 1 || firing.Rider != null || children.Any(c => c != null)) continue;
                for (var j = i - 1; j >= 0; j--)
                {
                    if (!Interchangeable(firing, group.Firings[j]) || group.Children[j].Any(c => c != null)) continue;
                    group.Previous[i] = j;
                    break;
                }
            }
        }
        for (var g = groups.Count - 1; g >= 0; g--)
        {
            var group = groups[g];
            for (var i = 0; i < group.Firings.Count; i++)
            {
                var firing = group.Firings[i];
                // A null child is a leaf (zero further mana). A child with a
                // null maximum has no complete payment route through it.
                var best = firing.Options.Select((output, j) =>
                    (group.Children[i][j] is { } child ? child.Maximum : 0)
                    + (ReferenceEquals(firing.Recipient, payer) ? output.TotalValue : 0)).Max();
                group.Maximum += best;
            }
        }
        return root;
    }

    internal static int MaximumTotal(IManaAbility ability)
    {
        var (mana, firings) = ReadActivation(ability);
        if (firings.Count == 0) return mana.TotalValue;
        return (mana.TotalValue + ProjectFirings(firings, ability.Controller, compact: false).Maximum) ?? 0;
    }

    private sealed record Cursor(Group Group, int Index, int[] Selected, Cursor? Next)
    {
        public static Cursor Start(Group group, Cursor? next = null) => new(group, 0, new int[group.Firings.Count], next);
    }

    internal static IEnumerable<ManaBundle> Project(IManaAbility ability, bool compact)
    {
        var (mana, firings) = ReadActivation(ability);
        var initial = new ManaBundle(Services.ManaAbilityActivator.UnitsOf(ability, mana), []);
        if (firings.Count == 0)
        {
            yield return initial;
            yield break;
        }
        var work = new Stack<(Cursor? Cursor, ManaBundle Bundle)>();
        var root = ProjectFirings(firings, ability.Controller, compact);
        if (root.Maximum is null) yield break;
        work.Push((Cursor.Start(root), initial));
        while (work.TryPop(out var entry))
        {
            var (cursor, bundle) = entry;
            if (cursor is null)
            {
                yield return bundle;
                continue;
            }
            var (group, i, selected, next) = cursor;
            var firing = group.Firings[i];
            var previous = group.Previous[i];
            var first = previous < 0 ? 0 : selected[previous];
            // Stack order preserves the output numbers in recorded games.
            for (var j = firing.Options.Count - 1; j >= first; j--)
            {
                if (group.Children[i][j] is { Maximum: null }) continue;
                var rest = next;
                if (i + 1 < group.Firings.Count)
                {
                    var choices = (int[])selected.Clone();
                    choices[i] = j;
                    rest = new Cursor(group, i + 1, choices, next);
                }
                if (group.Children[i][j] is { } child) rest = Cursor.Start(child, rest);
                var output = firing.Options[j];
                var units = ReferenceEquals(firing.Recipient, ability.Controller) ? firing.Units(output) : [];
                work.Push((rest, new ManaBundle([.. bundle.Units, .. units], firing.Options.Count == 1
                    ? bundle.Choices : [.. bundle.Choices, new ManaSelection(firing.Source, firing.Chooser, output)])));
            }
        }
    }

    private static bool Interchangeable(ManaFiring a, ManaFiring b) =>
        b.Rider is null && a.Card?.Name == b.Card?.Name && a.Recipient == b.Recipient && a.Chooser == b.Chooser
        && a.Restriction == b.Restriction && a.Duration == b.Duration && a.Options.SequenceEqual(b.Options);

    private static IReadOnlyList<ManaFiring> AfterAddition(ManaFiring firing, ManaCost output) =>
        output.IsZero ? [] : Match(Added(firing.Recipient, firing.Card, output));

    internal static ValueTask ResolveAddedAsync(Player player, object? source, ManaCost mana,
        Queue<ManaSelection>? choices = null, GameContext? view = null, CancellationToken ct = default) =>
        mana.IsZero ? ValueTask.CompletedTask : ResolveAsync(Match(Added(player, source, mana)), choices, view, ct);

    internal static async ValueTask ResolveAsync(IReadOnlyList<ManaFiring> firings, Queue<ManaSelection>? choices,
        GameContext? view, CancellationToken ct, Player? payer = null, Action? retain = null)
    {
        if (firings.Count == 0) return;
        var pending = new Resolution(firings);
        while (pending.Next(out var firing))
        {
            ct.ThrowIfCancellationRequested();
            var output = firing.Options[0];
            if (firing.Options.Count > 1)
            {
                var planned = Planned(firing, choices);
                if (planned is not null && ReferenceEquals(firing.Chooser, payer))
                    output = planned;
                else if (view is not null && firing.Chooser.Game is { } game)
                {
                    output = await ChooseAsync(firing, view, game.Services.Decisions, ct).ConfigureAwait(false);
                }
                else if (firing.Chooser.Game?.Services.Triggers.ChooseManaForSynchronousEffect is { } choose)
                    output = choose(firing);
                else if (planned is not null)
                    output = planned;
            }

            pending.ApplyOutput(firing, output, retain);
        }
    }

    internal static void ResolveNow(IReadOnlyList<ManaFiring> firings)
    {
        if (firings.Count == 0) return;
        var pending = new Resolution(firings);
        while (pending.Next(out var firing))
        {
            var output = firing.Options.Count > 1
                ? firing.Chooser.Game?.Services.Triggers.ChooseManaForSynchronousEffect?.Invoke(firing) ?? firing.Options[0]
                : firing.Options[0];
            pending.ApplyOutput(firing, output, null);
        }
    }

    private sealed class Resolution
    {
        private readonly Stack<ManaFiring> pending = new();
        private int firings;

        internal Resolution(IReadOnlyList<ManaFiring> roots) => Push(roots);

        internal bool Next(out ManaFiring firing) => pending.TryPop(out firing!);

        internal void ApplyOutput(ManaFiring firing, ManaCost output, Action? retain)
        {
            var children = Apply(firing, output, retain);
            // A condition or a rider may change at every firing. Only trip the
            // safety net if the live resolution still produces more firings.
            if (++firings >= LoopSafetyNet.MaxManaFiringsPerResolution && children.Count > 0
                && firing.Recipient.Game is { } game)
            {
                pending.Clear();
                LoopSafetyNet.EndAsDraw(game.Players, game.Services.EventBus, $"turn {game.TurnNumber}",
                    $"triggered mana from {firing.Card?.Name} continued after {firings} firings in one resolution",
                    0, game.Services.Stack.Count);
                return;
            }
            Push(children);
        }

        private void Push(IReadOnlyList<ManaFiring> children)
        {
            for (var i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
        }
    }

    internal static async Task<ManaCost> ChooseAsync(ManaFiring firing, GameContext view, IDecisions decisions,
        CancellationToken ct)
    {
        var answer = await decisions.Ask(new ChooseOption(firing.Chooser,
            new DecisionContext(DecisionReason.Modes, "Choose mana to add")
            {
                View = view.AsSeenBy(firing.Chooser),
                Source = firing.Card,
            },
            firing.Options.Select(m => m.IsZero ? "Don't add mana" : m.ToBraceString()).ToArray()), ct)
            .ConfigureAwait(false);
        return firing.Options[answer[0]];
    }

    private static IReadOnlyList<ManaFiring> Apply(ManaFiring firing, ManaCost output, Action? retain)
    {
        firing.Recipient.DepositMana(output, firing.Source, firing.Duration, firing.Restriction);
        var added = AfterAddition(firing, output);
        if (firing.Rider?.Invoke() == false) retain?.Invoke();
        return added;
    }

    private static ManaCost? Planned(ManaFiring firing, Queue<ManaSelection>? choices) =>
        choices is not null && choices.TryPeek(out var choice) && choice.Source == firing.Source
            && ReferenceEquals(choice.Chooser, firing.Chooser) && firing.Options.Contains(choice.Output)
            ? choices.Dequeue().Output : null;
}
