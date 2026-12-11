using System.Diagnostics.CodeAnalysis;
using Majik.Core.Abilities;
using Majik.Core.CardData.Sagas;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Rules.Sba;
using Majik.Core.Services;
using Majik.Core.Stack;
using Majik.Core.Zones;

namespace Majik.TestSupport.Blocking;

/// <summary>
/// Synchronous forms of engine calls, for tests only. The engine is async all
/// the way down and its build bans blocking; a test that drives one rule
/// directly, with agents that answer at once, may wait here instead of
/// becoming async.
/// </summary>
public static class BlockingCalls
{
    public static void Sync(this ValueTask task) => task.AsTask().GetAwaiter().GetResult();

    public static T Sync<T>(this ValueTask<T> task) => task.AsTask().GetAwaiter().GetResult();

    public static void Sync(this Task task) => task.GetAwaiter().GetResult();

    /// <summary>Run an effect with no live game (<see cref="ResolutionContext.Legacy"/>).</summary>
    public static void Execute(this IEffect effect) => effect.ExecuteAsync(ResolutionContext.Legacy).Sync();

    public static void Resolve(this IStackObject stackObject) =>
        stackObject.ResolveAsync(agent: null, game: null).Sync();

    public static IStackObject? ResolveTop(this StackResolver resolver, Majik.Core.Stack.Stack stack) =>
        resolver.ResolveTopAsync(stack).GetAwaiter().GetResult();

    public static void ResolveAll(this StackResolver resolver, Majik.Core.Stack.Stack stack) =>
        resolver.ResolveAllAsync(stack).Sync();

    /// <summary>State-based actions look at the battlefield itself (CR 704.3).</summary>
    public static bool CheckStateBasedActions(this StateBasedActions actions, IEnumerable<Player> players) =>
        actions.CheckStateBasedActionsAsync(players).Sync();

    /// <summary>The same, for a board set up by naming its permanents: one that no zone list holds is put
    /// onto its controller's battlefield first.</summary>
    public static bool CheckStateBasedActions(
        this StateBasedActions actions, IEnumerable<Player> players, IEnumerable<ICard> permanents)
    {
        var seated = players?.ToList();
        foreach (var card in permanents ?? [])
            if (seated is not null && card.Zone == Majik.Core.Zones.ZoneType.Battlefield
                && !seated.Any(p => p.Zones.Battlefield.GetCards().Contains(card)))
                (card.Controller ?? card.Owner ?? seated[0]).Zones.Battlefield.AddCard(card);
        return actions.CheckStateBasedActionsAsync(seated!).Sync();
    }

    public static bool Execute(this IStateBasedActionCheck check, SbaContext context) =>
        check.ExecuteAsync(context).Sync();

    /// <summary>Pay a loyalty ability's cost and run its effects, without the stack.</summary>
    public static void Activate(this LoyaltyAbility ability)
    {
        ability.PayLoyaltyCost();
        foreach (var effect in ability.Effects)
        {
            effect.Execute();
        }
    }

    public static SagaState AddSagaChapters(this Permanent source, int finalChapter, Action<int>? record = null)
    {
        source.AddSubtype(Majik.Core.Cards.Types.CardSubtype.Saga);
        var owner = source.Owner ?? throw new InvalidOperationException("Set the Saga's owner before adding chapters.");
        for (int number = 1; number <= finalChapter; number++)
            source.AddAbility(SagaState.Chapter(source, owner, number, (chapter, _) =>
            {
                record?.Invoke(chapter);
                return ValueTask.CompletedTask;
            }));
        owner.Game?.Services.Triggers.BindCard(source);
        return new SagaState(source);
    }

    public static int PutLoreAndResolve([NotNull] this SagaState? saga) =>
        saga.PutLoreAndResolveAsync().Sync();

    public static async ValueTask<int> PutLoreAndResolveAsync([NotNull] this SagaState? saga)
    {
        ArgumentNullException.ThrowIfNull(saga);
        var source = saga.Source;
        var controller = source.Controller ?? throw new InvalidOperationException("A Saga needs a controller.");
        var services = (controller.Game ?? throw new InvalidOperationException("Put lore in a TestGame.")).Services;
        services.Triggers.BindCard(source);
        CountersService.Add(source, Majik.Core.Counters.CounterType.Lore, byEffect: false);
        await ResolveQueuedChaptersAsync(controller).ConfigureAwait(false);
        return saga.LoreCounters;
    }

    public static Task ResolveQueuedChaptersAsync(Player controller)
    {
        var services = (controller.Game ?? throw new InvalidOperationException("Resolve chapters in a TestGame.")).Services;
        services.Triggers.PutPendingTriggersOnStack(controller);
        return services.Resolver.ResolveAllAsync(services.Stack, AgentRegistry.Get);
    }

    public static ICard? Resolve(this WishTutorEffect wish, Player caster) =>
        wish.ResolveAsync(
            caster, AgentRegistry.Get(caster) is { } agent ? Majik.Core.Decisions.AgentDecisions.Of(agent) : null, game: null).Sync();
}

/// <summary>
/// The library searches without a resolving effect: the searcher's registered
/// agent is asked, with no live game.
/// </summary>
public static class SyncLibrary
{
    public static ICard? PromptOnly(
        Player searcher, IReadOnlyList<ICard> candidates, string kindLabel, string? revealReason = null) =>
        LibrarySearch.PromptOnlyAsync(ContextFor(searcher), searcher, candidates, kindLabel, revealReason).Sync();

    public static ICard? PromptAndShuffle(
        Player searcher,
        IReadOnlyList<ICard> candidates,
        string kindLabel,
        string shuffleReason,
        string? revealReason = null) =>
        LibrarySearch.PromptAndShuffleAsync(
            ContextFor(searcher), searcher, candidates, kindLabel, shuffleReason, revealReason).Sync();

    public static ICard? RevealTopAndChoose(
        Player caster,
        int count,
        Func<ICard, bool> eligiblePredicate,
        bool optional,
        string label,
        ZoneType pickedDestination,
        ZoneType restDestination,
        string sourceTag,
        IReadOnlyCollection<Player>? pickedFaceDownLookers = null,
        bool reveals = false) =>
        RevealAndChoose.RevealTopAndChooseAsync(
            ContextFor(caster), caster, count, eligiblePredicate, optional, label,
            pickedDestination, restDestination, sourceTag, reveals, pickedFaceDownLookers).Sync();

    public static ICard? TutorTypedCard(
        Player owner, Func<ICard, bool> predicate, string kindLabel, string shuffleReason) =>
        TypedCyclingFactory.TutorTypedCardAsync(ContextFor(owner), owner, predicate, kindLabel, shuffleReason).Sync();

    private static ResolutionContext ContextFor(Player player) =>
        ResolutionContext.For(player, AgentRegistry.Get(player), game: null, chosenTargets: null);
}
