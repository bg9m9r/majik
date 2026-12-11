using Majik.Core.Abilities;
using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Payments;
using Majik.TestSupport;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// A seat that plays at random but legally (#4465): it picks uniformly among the
/// actions the engine offers and answers every prompt with a random legal
/// option. Where heuristic bots follow sensible lines, it aims at its own
/// permanents, accepts and declines "may" at random and casts at odd times, the
/// states engine bugs live in. Seeded: the same seed and game replay the same
/// answers.
///
/// <para>All mana abilities together count as one of the offered actions (then
/// one source at random), so a board of lands does not crowd out the rest. It
/// never cancels a cast (CR 732.1). It asks for the engine's whole target pool,
/// as a person's seat does.</para>
/// </summary>
public sealed class ChaosAgent : Majik.TestSupport.StubAgent, IPlayerAgent
{
    private readonly GameFacade _facade;
    private readonly Player _self;
    private readonly System.Random _rng;

    public ChaosAgent(GameFacade facade, Player self, int seed)
    {
        _facade = facade;
        _self = self;
        _rng = new System.Random(seed);
    }

    public bool WantsSynthesizedTargetCandidates => true;

    private bool Coin() => _rng.Next(2) == 0;

    private List<T> Shuffled<T>(IEnumerable<T> items)
    {
        var list = items.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = _rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    /// <summary>A random subset of between <paramref name="min"/> and
    /// <paramref name="max"/> items, in random order.</summary>
    private List<T> Some<T>(IReadOnlyList<T> pool, int min, int max)
    {
        max = Math.Clamp(max, 0, pool.Count);
        min = Math.Clamp(min, 0, max);
        return Shuffled(pool).Take(_rng.Next(min, max + 1)).ToList();
    }

    private T One<T>(IReadOnlyList<T> pool) => pool[_rng.Next(pool.Count)];

    public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var offered = OfferedPriorityActions.For(ctx, _facade.ContinuousEffects);
        var mana = ManaActions(ctx);
        var pick = _rng.Next(offered.Count + (mana.Count > 0 ? 1 : 0));
        return Task.FromResult(pick < offered.Count ? offered[pick] : One(mana));
    }

    private List<PriorityAction> ManaActions(GameContext ctx)
    {
        var sources = PriorityLegalActions.Build(ctx, _facade.ContinuousEffects).ActivatableAbilities
            .Where(a => a.Kind == PriorityLegalActions.ManaKind)
            .Select(a => a.PermanentInstanceId).ToHashSet();
        return _self.Zones.Battlefield.GetCards()
            .Where(c => sources.Contains(c.InstanceId))
            .SelectMany(c => c.Abilities.OfType<IManaAbility>()
                .Where(m => ReferenceEquals(m.Controller, _self) && m.CanActivate())
                .Select(m => (PriorityAction)new PriorityAction.ActivateManaAbility(c, m)))
            .ToList();
    }

    public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default) =>
        Task.FromResult(mulligansTaken < 3 && _rng.Next(4) == 0 ? MulliganDecision.Mulligan : MulliganDecision.Keep);

    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ICard>>(Some(hand, countToBottom, countToBottom));

    public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
    {
        var pool = request.CandidatesIn(ctx);
        return Task.FromResult<IReadOnlyList<object>>(Some(pool, request.MinTargets, request.MaxTargets));
    }

    public Task<IReadOnlyList<object>> ChooseAsync(GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
    {
        var pool = ctx is null ? req.Candidates : req.ResolveCandidates(ctx);
        IReadOnlyList<object> answer = req.Kind switch
        {
            // Delve, improvise, convoke: as with mana sources, an offered cast
            // is paid. The first Needed leave a rest the mana can pay; a random
            // fewer would back out of the cast, not test it.
            _ when req.PaysPartOfTotal is { } part => pool.Take(part.Needed).ToList(),
            ChoiceKind.YesNo => Coin() ? new[] { pool.Count > 0 ? pool[0] : true } : Array.Empty<object>(),
            _ when pool.Count == 0 => Array.Empty<object>(),
            _ when req.Optional && _rng.Next(4) == 0 => Array.Empty<object>(),
            ChoiceKind.PickOne => req.Min == 0 && _rng.Next(4) == 0 ? Array.Empty<object>() : new[] { One(pool) },
            ChoiceKind.Order => Shuffled(pool),
            ChoiceKind.SplitIntoPiles => Some(pool, 0, pool.Count),
            _ => Some(pool, req.Min, req.Max),
        };
        return Task.FromResult(answer);
    }

    public Task<bool> ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct = default) =>
        Task.FromResult(Coin());

    public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default) =>
        Task.FromResult(RandomX(ctx, source));

    private int RandomX(GameContext ctx, ICard source)
    {
        if (source is Permanent p && p.Zone == Majik.Core.Zones.ZoneType.Battlefield && ReferenceEquals(p.Controller, _self))
        {
            // An ability's {X}: up to the mana left after its fixed pips.
            var fixedPips = p.Abilities.OfType<ActivatedAbility>()
                .SelectMany(a => a.Costs.OfType<ManaCostCost>())
                .Where(m => m.Cost.HasX)
                .Select(m => m.Cost.CheapestTotal)
                .FirstOrDefault();
            var available = PriorityLegalActions.PotentialMana(_self, _facade.ContinuousEffects) - fixedPips;
            return _rng.Next(Math.Max(0, available) + 1);
        }
        var way = ctx.Stack.BeingCast.LastOrDefault(c => ReferenceEquals(c.Card, source))?.Alternative;
        var largest = Majik.Bot.Search.XCastRule.LargestAffordableX(ctx, _self, source);
        var allowed = Enumerable.Range(0, largest + 1).Where(x => CostReduction.IsXAllowed(source, _self, x, way)).ToList();
        return allowed.Count > 0 ? One(allowed) : 0;
    }

    public Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(GameContext? ctx, ICard source, int totalDamage, IReadOnlyList<object> targets, CancellationToken ct = default)
    {
        if (targets.Count == 0) return Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>());
        var split = Enumerable.Repeat(1, targets.Count).ToArray();
        for (var i = targets.Count; i < totalDamage; i++) split[_rng.Next(split.Length)]++;
        return Task.FromResult<IReadOnlyList<int>>(split);
    }

    public Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(GameContext? ctx, CombatDamageChoice choice, CancellationToken ct = default)
    {
        // A random division where it is a legal one (CR 510.1), else the plain one.
        var split = new int[choice.Recipients.Count];
        for (var i = 0; i < choice.Total && split.Length > 0; i++) split[_rng.Next(split.Length)]++;
        return Task.FromResult(CombatDamageAssignment.IsLegal(choice, split)
            ? (IReadOnlyList<int>)split
            : CombatDamageAssignment.DefaultDivision(choice));
    }

    public Task<int> ChooseReplacementOrderAsync(GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct = default) =>
        Task.FromResult(orders.Count > 0 ? _rng.Next(orders.Count) : 0);

    public Task<int> ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default) =>
        Task.FromResult(modes.Count > 0 ? _rng.Next(modes.Count) : 0);

    public Task<int> ChooseModeAmongAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default)
    {
        var open = Choosable(modes, unavailableReasons);
        return Task.FromResult(open.Count > 0 ? One(open) : 0);
    }

    public Task<IReadOnlyList<int>> ChooseModesAmongAsync(GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<int>>(Some(Choosable(modes, unavailableReasons), minModes, maxModes).Order().ToList());

    public Task<IReadOnlyList<int>> ChooseModesAsync(GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<int>>(Some(Enumerable.Range(0, modes.Count).ToList(), minModes, maxModes).Order().ToList());

    private static List<int> Choosable(IReadOnlyList<string> modes, IReadOnlyList<string?> unavailable) =>
        Enumerable.Range(0, modes.Count).Where(i => i >= unavailable.Count || unavailable[i] is null).ToList();

    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ITriggeredAbility>>(Shuffled(mine));

    /// <summary>The proposal half the time; otherwise sources it names itself,
    /// checked with the engine's own refusal rule.</summary>
    public Task<PaymentAnswer> ChoosePaymentAsync(GameContext ctx, PaymentRequest request, CancellationToken ct = default)
    {
        if (request.AutoPayAvailable && Coin()) return Task.FromResult(PaymentAnswer.Proposed);
        var listed = request.Options.Sources.Select(s => s.Source).ToList();
        for (var attempt = 0; attempt < 8 && listed.Count > 0; attempt++)
        {
            var named = Some(listed, 1, listed.Count);
            if (request.CheckSources(named) is null) return Task.FromResult(request.AnswerFrom(named));
        }
        if (listed.Count > 0 && request.CheckSources(listed) is null)
            return Task.FromResult(request.AnswerFrom(listed));
        // CR 107.4f — a Phyrexian symbol is 2 life: the way to pay that
        // auto-pay leaves to the player when it is their last life.
        foreach (var split in request.Cost.Match.PhyrexianSplits())
        {
            if (request.CheckSources(listed, split) is null)
                return Task.FromResult(request.AnswerFrom(listed, split));
        }
        return Task.FromResult(PaymentAnswer.Proposed);
    }

    public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
    {
        var defenders = CombatDeclarationRules.LegalDefenders(_self, ctx.AllPlayers);
        if (defenders.Count == 0) return Task.FromResult(CombatPlan.None);
        var plan = new CombatPlan(eligibleAttackers.Where(_ => Coin())
            .Select(a => new AttackerDeclaration(a, One(defenders))).ToList());
        var request = ctx.AttackDeclaration!;
        return Task.FromResult(request.Check(plan) is null ? plan : request.Repair(plan));
    }

    public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
    {
        var legal = CombatDeclarationRules.LegalBlocks(attackers, eligibleBlockers, _facade.ContinuousEffects);
        var blocks = eligibleBlockers
            .Where(b => legal.TryGetValue(b, out var can) && can.Count > 0 && Coin())
            .Select(b => new BlockerDeclaration(b, One(legal[b]))).ToList();
        var plan = new BlockPlan(blocks);
        var request = ctx.BlockDeclaration!;
        return Task.FromResult(request.Check(plan) is null ? plan : request.Repair(plan));
    }

    public Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
    {
        var bottom = Some(peeked, 0, peeked.Count);
        return Task.FromResult(new ScryAction.ScryDecision(bottom, Shuffled(peeked.Except(bottom))));
    }

    public Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
    {
        var graveyard = Some(peeked, 0, peeked.Count);
        return Task.FromResult(new SurveilAction.SurveilDecision(graveyard, Shuffled(peeked.Except(graveyard))));
    }

    public Task<ICard?> ChooseRevealCardFromHandAsync(GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct = default) =>
        Task.FromResult(matching.Count > 0 && Coin() ? One(matching) : null);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, CardNameRequest request, CancellationToken ct = default) =>
        Task.FromResult(request.Suggested.Count > 0 ? One(request.Suggested) : "Lightning Bolt");

    /// <summary>CR 701.19b — a search may find nothing.</summary>
    public Task<ICard?> ChooseLibraryPickAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, bool optional, CancellationToken ct = default) =>
        Task.FromResult(candidates.Count > 0 && (!optional || _rng.Next(8) != 0) ? One(candidates) : null);

    /// <summary>CR 608.2d: a "you may" pick is sometimes declined.</summary>
    public Task<ICard?> ChooseFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, bool optional, BotIntent intent, CancellationToken ct = default) =>
        optional
            ? Task.FromResult(candidates.Count > 0 && _rng.Next(4) != 0 ? One(candidates) : null)
            : BaselineAnswers.ChooseFromPileAsync(this, chooser, candidates, pileLabel, optional, intent, ct);
}
