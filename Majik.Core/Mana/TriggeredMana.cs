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
    private const int MaxDepth = 64;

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

    // Sibling firings see the same production and their totals are independent.
    // Only a choice that adds mana can create another firing.
    internal static int MaximumTotal(IManaAbility ability)
    {
        var (mana, firings) = ReadActivation(ability);
        return mana.TotalValue + Count(firings, 0);

        int Count(IReadOnlyList<ManaFiring> pending, int depth) => depth >= MaxDepth ? 0 :
            pending.Sum(firing => firing.Options.Max(output =>
                (ReferenceEquals(firing.Recipient, ability.Controller) ? output.TotalValue : 0)
                + Count(AfterAddition(firing, output), depth + 1)));
    }

    internal static IEnumerable<ManaBundle> Project(IManaAbility ability, bool compact)
    {
        var (mana, firings) = ReadActivation(ability);
        var initial = new ManaBundle(Services.ManaAbilityActivator.UnitsOf(ability, mana), []);
        return Expand(firings, initial, 0);

        IEnumerable<ManaBundle> Expand(IReadOnlyList<ManaFiring> pending, ManaBundle start, int depth)
        {
            if (pending.Count == 0) return [start];
            if (depth >= MaxDepth) throw new InvalidOperationException("Triggered mana abilities did not finish resolving.");

            // Read each firing's children once, independently of its siblings.
            var children = pending.Select(f => f.Options.Select(o => AfterAddition(f, o)).ToArray()).ToArray();
            var previous = new int[pending.Count];
            Array.Fill(previous, -1);
            for (var i = 0; compact && i < pending.Count; i++)
            {
                if (pending[i].Options.Count == 1 || pending[i].Rider != null || children[i].Any(c => c.Count > 0)) continue;
                for (var j = i - 1; j >= 0; j--)
                {
                    if (children[j].All(c => c.Count == 0) && Interchangeable(pending[i], pending[j]))
                    {
                        previous[i] = j;
                        break;
                    }
                }
            }

            var selected = new int[pending.Count];
            return Combine(0, start);

            IEnumerable<ManaBundle> Combine(int index, ManaBundle bundle)
            {
                if (index == pending.Count)
                {
                    yield return bundle;
                    yield break;
                }
                var firing = pending[index];
                // Two copies choosing W,U have the same payable output as
                // U,W. Keep one concrete assignment, including each source.
                var first = previous[index] < 0 ? 0 : selected[previous[index]];
                for (var i = first; i < firing.Options.Count; i++)
                {
                    selected[index] = i;
                    var output = firing.Options[i];
                    var units = ReferenceEquals(firing.Recipient, ability.Controller) ? firing.Units(output) : [];
                    var next = new ManaBundle([.. bundle.Units, .. units], firing.Options.Count == 1
                        ? bundle.Choices : [.. bundle.Choices, new ManaSelection(firing.Source, firing.Chooser, output)]);
                    foreach (var after in Expand(children[index][i], next, depth + 1))
                    foreach (var result in Combine(index + 1, after))
                        yield return result;
                }
            }
        }
    }

    private static bool Interchangeable(ManaFiring a, ManaFiring b) =>
        b.Rider is null && a.Card?.Name == b.Card?.Name && a.Recipient == b.Recipient && a.Chooser == b.Chooser
        && a.Restriction == b.Restriction && a.Duration == b.Duration && a.Options.SequenceEqual(b.Options);

    private static IReadOnlyList<ManaFiring> AfterAddition(ManaFiring firing, ManaCost output) =>
        output.IsZero ? [] : Match(Added(firing.Recipient, firing.Card, output));

    internal static ValueTask ResolveAddedAsync(Player player, object? source, ManaCost mana,
        Queue<ManaSelection>? choices = null, GameContext? view = null, CancellationToken ct = default, int depth = 0) =>
        mana.IsZero ? ValueTask.CompletedTask : ResolveAsync(Match(Added(player, source, mana)), choices, view, ct, depth: depth);

    internal static async ValueTask ResolveAsync(IReadOnlyList<ManaFiring> firings, Queue<ManaSelection>? choices,
        GameContext? view, CancellationToken ct, Player? payer = null, Action? retain = null, int depth = 0)
    {
        if (firings.Count == 0) return;
        if (depth >= MaxDepth) throw new InvalidOperationException("Triggered mana abilities did not finish resolving.");
        foreach (var firing in firings)
        {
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

            await ResolveAsync(Apply(firing, output, retain), choices, view, ct, payer, retain, depth + 1).ConfigureAwait(false);
        }
    }

    internal static void ResolveNow(IReadOnlyList<ManaFiring> firings, int depth = 0)
    {
        if (firings.Count == 0) return;
        if (depth >= MaxDepth) throw new InvalidOperationException("Triggered mana abilities did not finish resolving.");
        foreach (var firing in firings)
        {
            var output = firing.Options.Count > 1
                ? firing.Chooser.Game?.Services.Triggers.ChooseManaForSynchronousEffect?.Invoke(firing) ?? firing.Options[0]
                : firing.Options[0];
            ResolveNow(Apply(firing, output, null), depth + 1);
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
