using Majik.Bot.Heuristic;
using Majik.Bot.Search;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.Core.ValueObjects;

namespace Majik.Bot;

/// <summary>
/// IPlayerAgent implementation that dispatches every prompt through an
/// IBotStrategy. v1 ships HeuristicStrategy chosen via BotConfig.Strategy.
/// </summary>
public sealed class BotPlayerAgent : IPlayerAgent
{
    private readonly Player _self;
    private readonly IBotStrategy _strategy;
    private readonly Action<bool>? _onThinking;

    /// <summary>#3699 — the permanents the costs of the ability this bot last
    /// chose to activate will sacrifice. Its targets are chosen before those
    /// costs are paid (CR 602.2b, 601.2c), so the bot keeps them out of its
    /// picks while another legal target exists.</summary>
    private IReadOnlyList<Permanent> _sacrificedByActivation = Array.Empty<Permanent>();

    public BotPlayerAgent(Player self, BotConfig config, Action<bool>? onThinking = null)
    {
        ArgumentNullException.ThrowIfNull(self);
        _self = self;
        // #4115 — a bot never pays its last life (or takes lethal damage) for
        // mana: its auto-pay keeps the last life, and it never names such a
        // source itself (CR 119.4 makes paying legal; it is never worth a spell).
        _self.AutoPayKeepsLastLife = true;
        _self.NeverPaysLastLifeForMana = true;
        _onThinking = onThinking;
        // The decision sink is consumer-supplied: run it off the engine flow
        // (EngineFlow.RunExternal) like every other external callback.
        if (config.DecisionSink is { } sink && sink is not Diagnostics.OffEngineFlowDecisionSink)
        {
            config = config with { DecisionSink = new Diagnostics.OffEngineFlowDecisionSink(sink) };
        }
        // "frozen-fb1" — FB1, the frozen-baseline ladder's permanent reference
        // opponent: a byte-identical snapshot of the live heuristic vendored
        // under Majik.Bot.Frozen.FB1, cut 2026-06-12 at commit 38547ffb3.
        // Maintenance contract: FB1 may be patched ONLY mechanically for engine
        // API renames (behavior-preserving); FB1CharacterizationTests pins its
        // decisions and fails loudly on any behavioral drift. When FB1 is
        // consistently stomped, cut FB2 alongside it — old rungs stay.
        // #4784 — the search plays two seats (design 5.4): at a table of more,
        // a bot asked to search plays the heuristic, and says so.
        if (config.Strategy == "mcts" && self.Game?.Players.Count is { } seats and > 2)
        {
            StrategyRefusal = $"The search strategy is not offered in a game of {seats} players: "
                + "this seat plays the heuristic strategy.";
            config = config with { Strategy = "heuristic" };
            ReportRefusal(config.DecisionSink, StrategyRefusal);
        }
        _strategy = config.Strategy switch
        {
            "heuristic"  => new HeuristicStrategy(config),
            "mcts"       => new SearchStrategy(config),
            "frozen-fb1" => new Majik.Bot.Frozen.FB1.HeuristicStrategy(config),
            _ => throw new ArgumentException($"Unknown strategy: {config.Strategy}", nameof(config)),
        };
    }

    /// <summary>Why this seat does not play the strategy it was asked for;
    /// null when it does. For the caller to show.</summary>
    public string? StrategyRefusal { get; }

    private static void ReportRefusal(Diagnostics.IBotDecisionSink? sink, string refusal)
    {
        try
        {
            sink?.Record(new Diagnostics.BotDecision(
                DecisionType: "Strategy",
                Chosen: "heuristic",
                ChosenScore: 0,
                Alternatives: [],
                Context: new Dictionary<string, string> { ["refusal"] = refusal }));
        }
        catch { /* observer fault must not abort engine */ }
    }

    /// <summary>
    /// Test seam: the strategy instance the ctor switch installed. Lets the
    /// wiring tests assert the <c>BotConfig.Strategy</c> → implementation
    /// mapping without reflection. Internal — not part of the public surface.
    /// </summary>
    internal IBotStrategy InstalledStrategy => _strategy;

    /// <summary>
    /// Internal test-seam constructor. Accepts a prebuilt <see cref="IBotStrategy"/>
    /// so probes can inject a custom <see cref="Search.SearchStrategy"/> (built with
    /// an explicit deck-strategy override) without going through the config path.
    /// This is the correct injection point for controlled experiments that must
    /// isolate a single variable (deck strategy ON vs OFF) while keeping all other
    /// strategy configuration identical.
    /// </summary>
    internal BotPlayerAgent(Player self, IBotStrategy strategy, Action<bool>? onThinking = null)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(strategy);
        _self = self;
        _strategy = strategy;
        _onThinking = onThinking;
    }

    /// <summary>
    /// Wraps a synchronous policy call with the optional thinking callback.
    /// Fires <c>onThinking(true)</c> before, <c>onThinking(false)</c> after.
    /// Observer exceptions are swallowed so a faulty subscriber cannot abort
    /// the engine.
    /// </summary>
    private Task<T> WrapAsync<T>(Func<T> work, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        NotifyThinking(true);
        try
        {
            return Task.FromResult(work());
        }
        finally
        {
            NotifyThinking(false);
        }
    }

    /// <summary>The thinking callback is consumer code: invoke it off the
    /// engine flow so neither it nor work it schedules reads live state.</summary>
    private void NotifyThinking(bool thinking)
    {
        if (_onThinking is not { } callback) return;
        try { EngineFlow.RunExternal(() => callback(thinking)); }
        catch { /* observer fault must not abort engine */ }
    }

    public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
        => WrapAsync(() =>
        {
            var action = _strategy.PickPriorityAction(ctx, _self);
            _sacrificedByActivation = action is PriorityAction.ActivateAbility a
                ? TargetPoolDefaults.SacrificedByCosts(a.Ability, _self)
                : Array.Empty<Permanent>();
            return action;
        }, ct);

    public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
        => WrapAsync(() => _strategy.PickMulligan(hand, mulligansTaken), ct);

    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
        => WrapAsync(() => _strategy.PickCardsToBottom(hand, countToBottom), ct);

    public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
        => WrapAsync(() => _strategy.PickTargets(ctx, _self,
            TargetPoolDefaults.WithoutSacrificed(request, _sacrificedByActivation)), ct);

    public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
        => WrapAsync(() => PickXForSource(ctx, source), ct);

    /// <summary>
    /// GAP 2 — X policy. SPELLS keep the legacy <see cref="IBotStrategy.PickX"/>
    /// posture (land count) UNCHANGED, so existing decks' flip / masking
    /// decisions don't move. A variable-X ACTIVATED ABILITY (its source is a
    /// permanent we control on the battlefield) instead gets a sensible non-zero
    /// default that is always LEGAL — clamped to the mana actually available
    /// (floating pool + untapped sources, minus the cost's fixed pips) so the
    /// expanded {X} payment can't fail. Simple, not optimal:
    /// <list type="bullet">
    ///   <item>Tameshi, Reality Architect — X = mana value of the best
    ///   artifact/enchantment card in our graveyard, clamped to affordable.</item>
    ///   <item>Steel Hellkite / Lair of the Hydra / any other {X} ability —
    ///   X = the affordable amount (a non-zero useful size / sweep mv).</item>
    /// </list>
    /// </summary>
    private int PickXForSource(GameContext ctx, ICard source)
    {
        // Only battlefield permanents WE control are activated-ability X sources;
        // spells (in hand / on the stack) keep the legacy policy untouched so the
        // bot's existing spell-X decisions (and the flip / masking surface that
        // depends on them) are unchanged.
        if (source is not Majik.Core.Cards.Permanent perm
            || perm.Zone != Majik.Core.Zones.ZoneType.Battlefield
            || !ReferenceEquals(perm.Controller, _self))
        {
            // #3673 / #3961 — the bot's one X rule for a spell (XCastRule):
            // the largest X whose total cost it can pay (CR 107.3a, 601.2f-h),
            // 0 for a spell whose X does nothing, and the locking X for
            // Chalice of the Void. The cast offers and their scores use the
            // same rule, so a cast the bot chose is never one at a useless X.
            return Majik.Bot.Search.XCastRule.ChooseX(ctx, _self, source);
        }

        // Affordable X = total available mana minus the {X} ability's fixed
        // (non-X) pips. The variable-X ability is the one whose ManaCostCost has
        // HasX; fall back to PickX when none is found (defensive).
        var xAbility = perm.Abilities
            .OfType<Majik.Core.Abilities.ActivatedAbility>()
            .FirstOrDefault(a => a.Costs
                .OfType<Majik.Core.Costs.ManaCostCost>()
                .Any(m => m.Cost.HasX));
        if (xAbility is null) return _strategy.PickX(ctx, _self);

        var fixedPips = xAbility.Costs
            .OfType<Majik.Core.Costs.ManaCostCost>()
            .Where(m => m.Cost.HasX)
            .Sum(m => m.Cost.CheapestTotal); // {X} contributes 0; the least mana the rest needs ({2/W} as one).
        var available = Majik.Bot.Search.LegalActionEnumerator.UntappedManaSources(_self);
        var affordableX = Math.Max(0, available - fixedPips);

        // Tameshi — aim X at the best reanimation target's mana value.
        if (string.Equals(source.Name, "Tameshi, Reality Architect", StringComparison.Ordinal))
        {
            var bestTargetMv = _self.Zones.Graveyard.GetCards()
                .Where(c => c.HasType(Majik.Core.Cards.Types.CardType.Artifact)
                            || c.HasType(Majik.Core.Cards.Types.CardType.Enchantment))
                .Select(c => Majik.Core.ValueObjects.ManaCost.Parse(c.ManaCost).TotalValue)
                .DefaultIfEmpty(0)
                .Max();
            return Math.Min(affordableX, bestTargetMv);
        }

        // Steel Hellkite / Lair of the Hydra / generic {X} ability — spend the
        // affordable amount (a non-zero sweep mv / creature size).
        return affordableX;
    }

    public Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => WrapAsync(() => _strategy.PickMode(ctx, _self, modes), ct);

    /// <summary>
    /// CR 601.2c / 700.2 (#3900) - the bot chooses only among the modes the
    /// engine offers: one whose chosen targets have no legal pick
    /// (<paramref name="unavailableReasons"/>) is never proposed to the
    /// strategy, so a modal cast is not reversed for a mode with no target.
    /// </summary>
    public Task<int> ChooseModeAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => WrapAsync(() =>
        {
            var offered = BotModeChoice.Choosable(modes.Count, unavailableReasons);
            if (offered.Count == 0 || offered.Count == modes.Count)
                return _strategy.PickMode(ctx, _self, modes);
            var best = _strategy.PickMode(ctx, _self, offered.Select(i => modes[i]).ToList());
            return offered[Math.Clamp(best, 0, offered.Count - 1)];
        }, ct);

    /// <summary>The multi-mode twin of <see cref="ChooseModeAmongAsync"/>.</summary>
    public Task<IReadOnlyList<int>> ChooseModesAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => WrapAsync(() =>
        {
            var offered = WithinReachOfX(ctx, modes, minModes, BotModeChoice.Choosable(modes.Count, unavailableReasons));
            if (offered.Count == 0 || offered.Count == modes.Count)
                return BotModeChoice.FromBestMode(_strategy.PickMode(ctx, _self, modes), modes.Count, minModes);
            var best = _strategy.PickMode(ctx, _self, offered.Select(i => modes[i]).ToList());
            return BotModeChoice.FromOffered(best, offered, modes.Count, minModes);
        }, ct);

    /// <summary>
    /// CR 601.2b-c — modes are named before X, so the engine offers a mode that
    /// targets "with mana value X or less" whenever some X would do. The bot
    /// leaves it alone when the X it can pay reaches no creature and the other
    /// modes are enough, so that its cast is not reversed.
    /// </summary>
    private IReadOnlyList<int> WithinReachOfX(
        GameContext ctx, IReadOnlyList<string> modes, int minModes, IReadOnlyList<int> offered)
    {
        bool BoundByX(int mode) => modes[mode].Contains("creature with mana value X or less", StringComparison.OrdinalIgnoreCase);
        if (!offered.Any(BoundByX)) return offered;
        if (ctx.Stack.BeingCast.LastOrDefault(c => ReferenceEquals(c.Caster, _self)) is not { } cast) return offered;
        var x = Majik.Bot.Search.XCastRule.ChooseX(ctx, _self, cast.Card);
        var reached = ctx.AllPlayers.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
            .Any(p => p.IsEffectivelyCreature() && Majik.Core.Rules.SpellManaValue.Of(p) <= x);
        if (reached) return offered;
        var others = offered.Where(mode => !BoundByX(mode)).ToList();
        return others.Count >= Math.Max(1, minModes) ? others : offered;
    }

    /// <summary>CR 700.2 — multi-mode pick: see <see cref="BotModeChoice"/>.</summary>
    public Task<IReadOnlyList<int>> ChooseModesAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => WrapAsync(() => BotModeChoice.FromBestMode(_strategy.PickMode(ctx, _self, modes), modes.Count, minModes), ct);

    /// <summary>
    /// CR 614.12 / CR 201.4 — "choose a card name" heuristic. The engine
    /// surveys the chooser's known information and hands us a
    /// <paramref name="suggested"/> pool ranked most-threatening-first (cards
    /// the opponent has visible on the battlefield / stack / revealed hand).
    /// The simple, robust posture: name the TOP-ranked suggested card — the
    /// most-threatening known name, which is exactly what a name-a-card hate
    /// piece (Meddling Mage / Pithing Needle / Sanctum Prelate) wants to shut
    /// off. When the engine surfaced no known threats we fall back to the
    /// supplied <paramref name="fallback"/> (the pre-agent inert default — name
    /// nothing rather than guess blindly), which keeps existing bot games byte-
    /// identical on boards with no visible opposing cards.
    /// </summary>
    public Task<string> ChooseCardNameAsync(
        GameContext? ctx,
        IReadOnlyList<string> suggested,
        string constraintLabel,
        string fallback = "",
        CancellationToken ct = default)
        => WrapAsync(() =>
            suggested is { Count: > 0 } pool ? pool[0] : fallback, ct);

    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
        => WrapAsync(() => _strategy.OrderTriggers(ctx, mine), ct);

    /// <summary>
    /// #4249 — CR 106.4 / 106.6 / 601.2g: the answer is decided under the
    /// spend the engine pays with (<see cref="Majik.Core.Payments.TotalCost.Spend"/>),
    /// so mana the cost may not use is not counted. Cavern of Souls' coloured
    /// mana pays only a creature spell of the chosen type: for Ancient Stirrings
    /// the engine has no proposal, and the bot names Cavern's {C} and Chromatic
    /// Star instead of returning the proposal and having the cast reversed.
    /// </summary>
    public Task<Majik.Core.Payments.PaymentAnswer> ChoosePaymentAsync(
        GameContext ctx, Majik.Core.Payments.PaymentRequest request, CancellationToken ct = default)
        => WrapAsync(() =>
        {
            var cost = request.Cost.Match;
            Majik.Core.Mana.ManaSpendContext? spend = request.Cost.Spend;
            // CR 601.2g-h — a source the cost itself taps or sacrifices makes
            // no mana for it: naming it is no payment.
            var spent = request.Context.Exclude;
            var sources = NameSourcesWhenAutoPayCannot(
                SpendManaTokensIfNeeded(_strategy.PickMana(ctx, _self, request.Mana), cost, spend, spent), cost, spend, spent);
            return request.OrBackOut(
                sources.Count == 0 ? Majik.Core.Payments.PaymentAnswer.Proposed : request.AnswerFrom(sources));
        }, ct);

    /// <summary>The floating mana <paramref name="spend"/> may use (all of it
    /// when no spend is stated).</summary>
    private static ManaCounts PoolFor(Player self, Majik.Core.Mana.ManaSpendContext? spend) =>
        spend is { } s ? self.SpendablePool(s) : self.ManaPool.Counts;

    /// <summary>
    /// #3673 — auto-pay (an empty answer) declines what the player must
    /// choose, and the bot makes the choice by naming sources.
    /// <list type="bullet">
    /// <item>#3885 — a Phyrexian pip is paid with mana of its colour or 2 life
    /// (CR 107.4f, 601.2h). The strategy picks sources without counting that
    /// choice, so for a Phyrexian cost its sources are kept only when the
    /// engine's resolver says they pay every pip with mana; otherwise auto-pay
    /// answers if it can (mana first, then life the bot survives), else the
    /// fewest untapped sources that can. The strategy's answer stands when
    /// none can; an answer the engine says cannot pay is then withdrawn
    /// (<see cref="Majik.Core.Payments.PaymentRequest.OrBackOut"/>, #4610).</item>
    /// <item>#4115 — not when auto-pay declines because the sources that pay
    /// would cost the bot its last life: it does not name them (Prowess paid
    /// its last life to Fiery Islet for a spell).</item>
    /// </list>
    /// </summary>
    private IReadOnlyList<ICard> NameSourcesWhenAutoPayCannot(
        IReadOnlyList<ICard> picked, ManaCost cost, Majik.Core.Mana.ManaSpendContext? spend, ICard? spent)
    {
        if (cost.PhyrexianPips.Count == 0) return picked;
        var resolver = Resolver(_self);
        // Kept only when they pay every pip with mana: sources that leave a pip
        // to life while auto-pay could pay it with mana (a Forest named for
        // {R/P} beside a Mountain) would spend life for nothing (#3885 review).
        if (picked.Count > 0 && resolver.SourcesPay(_self, cost, picked, spend, phyrexianLife: Array.Empty<ManaColor>())) return picked;
        if (resolver.CanAutoPay(_self, cost, spent, spend)) return Array.Empty<ICard>();
        return SourcesThatPay(_self, cost, spend, spent) is { } named ? named : picked;
    }

    /// <summary>The fewest untapped sources whose mana, with the floating
    /// pool, pays <paramref name="cost"/> by the engine's resolver; null when
    /// none do. Tokens are tried last. Bounded: at most 12 sources are considered.</summary>
    private static IReadOnlyList<ICard>? SourcesThatPay(
        Player self, ManaCost cost, Majik.Core.Mana.ManaSpendContext? spend = null, ICard? spent = null)
    {
        var resolver = Resolver(self);
        var layers = Layers(self);
        var sources = self.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Where(p => ReferenceEquals(p.Controller ?? p.Owner, self) && !p.IsTapped && !ReferenceEquals(p, spent))
            .Select(p => (Card: (ICard)p, Abilities: Majik.Core.Effects.EffectiveManaAbilities.For(p, layers)))
            // Never a source whose mana sacrifices or discards something other
            // than a source made to be spent (Phyrexian Tower, Wild Cantor).
            .Where(s => s.Abilities.Any(a => a.CanActivate() && (!a.CostSacrificesOrDiscards || MadeToBeSpent(a))))
            // #4115 — nor one whose mana costs the bot its last life: a source
            // all of whose abilities do is left out (one with a free ability
            // stays; the resolver uses a last-life ability only when nothing else pays).
            .Where(s => s.Abilities.Any(a => !self.DeclinesLastLifeFor(a)))
            // Lands first, then other permanents; tokens (a Treasure, a Spawn)
            // last, so a token is spent only when nothing else pays.
            .OrderBy(s => s.Card is Land ? 0 : s.Card is Permanent { IsToken: true } ? 2 : 1)
            .Select(s => s.Card)
            .Take(12)
            .ToList();
        for (var size = 1; size <= Math.Min(sources.Count, Math.Max(1, cost.TotalValue)); size++)
        {
            foreach (var combo in Combinations(sources, size))
            {
                if (resolver.SourcesPay(self, cost, combo, spend)) return combo;
            }
        }
        return null;
    }

    private static IEnumerable<IReadOnlyList<ICard>> Combinations(IReadOnlyList<ICard> items, int size)
    {
        var index = Enumerable.Range(0, size).ToArray();
        while (true)
        {
            yield return index.Select(i => items[i]).ToList();
            var k = size - 1;
            while (k >= 0 && index[k] == items.Count - size + k) k--;
            if (k < 0) yield break;
            index[k]++;
            for (var j = k + 1; j < size; j++) index[j] = index[j - 1] + 1;
        }
    }

    /// <summary>Whether <paramref name="cost"/> can be paid now: the floating
    /// pool, auto-pay (which pays hybrid pips, #3718), or (for a Phyrexian
    /// cost) named sources. With <paramref name="spend"/>, only mana that cost
    /// may be paid with counts (CR 106.4: a restricted source's mana, #4259).</summary>
    internal static bool CanPay(Player self, ManaCost cost, Majik.Core.Mana.ManaSpendContext? spend = null) =>
        PoolFor(self, spend).CanPay(cost)
        || Resolver(self).CanAutoPay(self, cost, exclude: null, spend)
        || Resolver(self).SelectSourcesAllowing(self, cost, MadeToBeSpent, exclude: null, spend) is not null
        || (cost.PhyrexianPips.Count > 0 && SourcesThatPay(self, cost, spend) is not null);

    private static Majik.Core.Effects.ContinuousEffectsService? Layers(Player self) =>
        self.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Select(p => p.ActiveEffects).FirstOrDefault(e => e != null);

    private static Majik.Core.Costs.ManaPaymentResolver Resolver(Player self) =>
        new Majik.Core.Payments.PaymentContext(self, Layers(self)).Search;

    /// <summary>
    /// CR 601.2g — auto-pay never sacrifices a source (#3683), so when the
    /// strategy answers auto-pay and only a source made to be spent for mana
    /// can complete the cost (a Treasure, an Eldrazi Spawn or Scion, Lotus
    /// Bloom, Chromatic Sphere: its cost sacrifices only itself, and it is a
    /// token or not a creature), the bot names the sources itself. A creature
    /// card that sacrifices itself (Wild Cantor) or a cost that sacrifices
    /// another permanent (Phyrexian Tower) is never chosen here.
    /// </summary>
    private IReadOnlyList<ICard> SpendManaTokensIfNeeded(
        IReadOnlyList<ICard> picked, ManaCost cost, Majik.Core.Mana.ManaSpendContext? spend, ICard? spent)
    {
        if (picked.Count > 0 || PoolFor(_self, spend).CanPay(cost)) return picked;
        var resolver = Resolver(_self);
        if (resolver.CanAutoPay(_self, cost, spent, spend)) return picked;
        return resolver.SelectSourcesAllowing(_self, cost, MadeToBeSpent, spent, spend) ?? picked;
    }

    private static bool MadeToBeSpent(Majik.Core.Abilities.IManaAbility ability) =>
        ability.CostSacrificesOnlyItsSource
        && ability.Source is Permanent source
        && (source.IsToken || source is not Creature);

    // Current types, not the object class: a crewed Vehicle attacks and blocks
    // like any creature (CR 301.7). The strategies do not yet swing or block with
    // animated lands (the live engine allows it).
    private static List<Permanent> Fighters(IReadOnlyList<Permanent> eligible) =>
        eligible.Where(p => p.IsEffectivelyCreature() && !CurrentTypes.HasType(p, Majik.Core.Cards.Types.CardType.Land)).ToList();

    public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
        => WrapAsync(() => Majik.Bot.Combat.LegalAttacks.Ensure(
            ctx, _strategy.PickAttackers(ctx, _self, Fighters(eligibleAttackers))), ct);

    public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
        => WrapAsync(() => Majik.Bot.Combat.LegalBlocks.Ensure(ctx, Majik.Bot.Combat.LegalBlocks.Ensure(
            _strategy.PickBlockers(ctx, _self, attackers.Creatures().ToList(), Fighters(eligibleBlockers)),
            attackers, eligibleBlockers)), ct);

    public Task<Majik.Core.Keywords.ScryAction.ScryDecision> ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => WrapAsync(() => _strategy.PickScry(ctx, _self, peeked), ct);

    public Task<Majik.Core.Keywords.SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => WrapAsync(() => _strategy.PickSurveil(ctx, _self, peeked), ct);

    public Task<ICard?> ChooseLibraryPickAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, CancellationToken ct = default)
        => WrapAsync(() => _strategy.PickLibraryCard(ctx, _self, candidates, kindLabel), ct);

    /// <summary>
    /// CR 117.x / 605.1 — wire-shaped Yes/No prompt. Heuristic posture:
    /// always accept. Shock-land "pay 2 life to enter untapped?" is the
    /// only current caller and bots want to curve out, so paying is the
    /// strictly better choice in nearly every game state (the alternative
    /// is a tapped land, which delays the next-turn curve). Smarter
    /// per-context overrides can land later (e.g. decline at low life
    /// or under specific aggro pressure); the simple "yes" baseline keeps
    /// the bot's mana on schedule and matches the way real ladder players
    /// play untapped shocks by default.
    /// </summary>
    public Task<bool> ChooseYesNoAsync(
        GameContext? ctx,
        string question,
        string? sourceCardName,
        CancellationToken ct = default)
        // CR 119.4 / 704.5a — a "pay N life" offer that would take the bot to
        // 0 or less loses the game, so the bot declines it.
        => WrapAsync(() => !Majik.Core.Players.Agents.BotLifePolicy.RefusesOffer(_self, question)
            && !DeclinesEmptyCascade(ctx, question, sourceCardName), ct);

    /// <summary>
    /// #4318 / CR 702.85a — "you may cast that card": the bot does not cast the
    /// card a cascade found when its effect is empty now (Living End with no
    /// creature anywhere). The card is in exile, found by the name the prompt gives.
    /// </summary>
    private bool DeclinesEmptyCascade(GameContext? ctx, string question, string? cardName)
    {
        if (ctx is null || cardName is null || !question.StartsWith("Cascade: cast ", StringComparison.Ordinal)) return false;
        var card = _self.Zones.Exile.GetCards().FirstOrDefault(c => c.Name == cardName);
        return card is not null && Majik.Bot.Search.EmptySpellRule.DoesNothing(ctx, _self, card, free: true);
    }

    /// <summary>
    /// CR 118.3, 605.3a — a cost asked while a spell or ability resolves
    /// (Mana Leak's tax, a Pact, echo): answered on its merits by
    /// <see cref="PaymentOfferPolicy"/>; the mana is then named through
    /// <see cref="ChoosePaymentAsync"/> as for any payment.
    /// </summary>
    public Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
        => WrapAsync(() => PaymentOfferPolicy.ShouldPay(offer), ct);

    /// <summary>
    /// PLAN 01 (Slice C) — declarative choice sink. Yes/No routes through this
    /// bot's wire Yes/No posture (always accept); PickOne/PickN return the
    /// first candidate(s) (or decline when optional with no candidates),
    /// matching the bot's first-pick posture on bespoke pick prompts.
    /// </summary>
    public Task<IReadOnlyList<object>> ChooseAsync(
        GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
        => WrapAsync<IReadOnlyList<object>>(() =>
        {
            var candidates = req.Candidates ?? Array.Empty<object>();

            // CR 603.12 / 701.21 — a reflexive "you may" trade and a choice of
            // which permanent to sacrifice: the shared policy both bot agents
            // use (decline a trade that buys nothing; give up the least
            // valuable permanent).
            if (SacrificeTradePolicy.TryChoose(ctx, req, out var policyAnswer))
                return policyAnswer;
            // CR 701.34 — proliferate: the policy shared with the engine's bot.
            if (ProliferatePolicy.TryChoose(req, out var proliferateAnswer))
                return proliferateAnswer;
            // What a tap cost taps: the policy shared by both bots.
            if (TapCostPolicy.TryChoose(req, out var tapAnswer))
                return tapAnswer;
            // A card discarded as a cost: the policy shared by both bots.
            if (DiscardCostPolicy.TryChoose(req, out var discardAnswer))
                return discardAnswer;
            // Graveyard cards exiled as a cost: the policy shared by both bots.
            if (GraveyardExileCostPolicy.TryChoose(req, out var exileAnswer))
                return exileAnswer;
            // What pays part of a total cost (delve, improvise, convoke): the
            // policy shared by both bots.
            if (TotalCostPaymentPolicy.TryChoose(req, out var partAnswer))
                return partAnswer;
            // Which option of an "or" cost to pay: the policy shared by both bots.
            if (CostOptionPolicy.TryChoose(req, out var optionAnswer))
                return optionAnswer;

            // #3880 — a pick made for another player (Tasigur's opponent,
            // Gifts Ungiven's): the shared policy picks against them.
            if (Majik.Core.Players.Agents.PickForAnotherPlayer.TryChoose(req, out var againstThem))
                return againstThem;

            // #4784 — a choice of player at a table: the policy shared by both bots.
            if (OpponentThreat.TryChoosePlayers(ctx, req, out var playerAnswer))
                return playerAnswer;

            // CR 712.3 — MDFC face prompt: route the face choice through
            // MdfcFacePolicy (deliberate land-vs-spell pick) instead of the
            // first-candidate default, which always picks the front face and so
            // leaves MDFC-land hands mana-locked (Belcher trace, 2026-06-12).
            if (MdfcFacePolicy.TryPick(ctx, _self, candidates, out var face))
                return new object[] { face };

            // CR 514.1 — the cleanup discard to maximum hand size: exactly N
            // cards from hand. The bot keeps the hand its strategy would keep
            // after a mulligan, so it discards what it would put on the bottom.
            if (req.Kind == ChoiceKind.PickN
                && req.Intent.HasAny(BotIntent.Discard)
                && req.Min == req.Max && req.Min > 0
                && candidates.Count > 0 && candidates.All(c => c is ICard))
            {
                var hand = candidates.Cast<ICard>().ToList();
                return _strategy.PickCardsToBottom(hand, Math.Min(req.Min, hand.Count))
                    .Cast<object>().ToList();
            }

            if (req.Kind == ChoiceKind.YesNo)
            {
                // Bot always accepts (mirrors the wire Yes/No posture above).
                return candidates.Count > 0 ? new[] { candidates[0] } : new object[] { true };
            }
            // A wish that also reaches face-up exile (CR 400.11b, 406.3): weigh both piles as a
            // tutor does. The sideboard is listed first, so "first candidate" would never take the
            // exiled card. A sideboard-only wish keeps the deck's authored order below.
            if (req.Kind == ChoiceKind.PickOne
                && req.Intent.HasAny(BotIntent.Tutor)
                && candidates.All(c => c is ICard { Zone: ZoneType.Sideboard or ZoneType.Exile })
                && candidates.Any(c => c is ICard { Zone: ZoneType.Exile }))
            {
                var pile = candidates.Cast<ICard>().ToList();
                if (_strategy.PickLibraryCard(ctx, _self, pile, req.Description) is { } best)
                    return new object[] { best };
            }

            if (req.Optional && candidates.Count == 0)
                return Array.Empty<object>();
            var take = Math.Max(req.Min, candidates.Count > 0 ? 1 : 0);
            return candidates.Take(Math.Min(take, candidates.Count)).ToList();
        }, ct);

    // #4610 — the decision, held by BotBaselinePromptTests: at each prompt below the
    // baseline answer IS this bot's answer. Several of them ask the bot again in a
    // shape it has a policy for (ChooseAsync above, or the other card-name prompt).
    // The picks that read nothing about the game are #5103. A new forward to
    // BaselineAnswers needs its own row in that test.
    //
    //   player              the one player; at a table, OpponentThreat
    //   damage division     split evenly (CR 601.2d: at least 1 each)
    //   combat damage       lethal to each in order (CR 510.1)
    //   colour              the first, white
    //   replacement order   the order offered
    //   explore, clash      the card stays on top
    //   reveal from hand    reveals the first match
    //   card name           the most threatening suggested name
    //   yes or no, "may"    by the intent: yes to an upside, no to a cost
    //   card from hand, battlefield, pile or revealed cards
    //                       the first, taken also where it is optional
    //   order from hand     as offered
    //   sacrifice subset    the fewest required, at least one
    //   split into piles    one card, then the rest
    //   choose a pile       the first

    public void NotifyActionReversed(string reason) { }

    public Task<Player?> ChoosePlayerAsync(GameContext? ctx, IReadOnlyList<Player> candidates, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePlayerAsync(this, ctx, candidates, label, intent, ct);

    public Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(GameContext? ctx, ICard source, int totalDamage, IReadOnlyList<object> targets, CancellationToken ct = default) =>
        BaselineAnswers.ChooseDamageDivisionAsync(this, ctx, source, totalDamage, targets, ct);

    public Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(GameContext? ctx, Majik.Core.Combat.CombatDamageChoice choice, CancellationToken ct = default) =>
        BaselineAnswers.ChooseCombatDamageAssignmentAsync(this, ctx, choice, ct);

    public Task<ManaColor> ChooseColorAsync(GameContext? ctx, string sourceLabel, ManaColor fallback = ManaColor.White, CancellationToken ct = default) =>
        BaselineAnswers.ChooseColorAsync(this, ctx, sourceLabel, fallback, ct);

    public Task<ICard?> ChooseRevealCardFromHandAsync(GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct = default) =>
        BaselineAnswers.ChooseRevealCardFromHandAsync(this, ctx, matching, matchLabel, ct);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, CardNameRequest request, CancellationToken ct = default) =>
        BaselineAnswers.ChooseCardNameAsync(this, ctx, request, ct);

    public Task<int> ChooseReplacementOrderAsync(GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct = default) =>
        BaselineAnswers.ChooseReplacementOrderAsync(this, ctx, orders, ct);

    public Task<bool> ChooseExploreKeepOnTopAsync(GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseExploreKeepOnTopAsync(this, ctx, exploringCreature, revealedCard, ct);

    public Task<bool> ChooseClashTopOrBottomAsync(GameContext? ctx, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseClashTopOrBottomAsync(this, ctx, revealedCard, ct);

    public Task<bool> ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseYesNoAsync(this, question, intent, ct);

    public Task<bool> ChooseOptionalAsync(string question, BotIntent intent, string? sourceCardName, CancellationToken ct = default) =>
        BaselineAnswers.ChooseOptionalAsync(this, question, intent, sourceCardName, ct);

    public Task<ICard?> ChooseFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromHandAsync(this, chooser, candidates, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, int count, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseAndOrderFromHandAsync(this, chooser, candidates, count, intent, ct);

    public Task<ICard?> ChooseFromBattlefieldAsync(Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromBattlefieldAsync(this, chooser, candidates, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, int minCount, int maxCount, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChooseSubsetToSacrificeAsync(this, ctx, candidates, minCount, maxCount, intent, ct);

    public Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.SplitIntoPilesAsync(this, ctx, objects, intent, ct);

    public Task<int> ChoosePileAsync(GameContext? ctx, IReadOnlyList<ICard> pileOne, IReadOnlyList<ICard> pileTwo, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePileAsync(this, ctx, pileOne, pileTwo, label, intent, ct);

    public Task<ICard?> ChooseFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromPileAsync(this, chooser, candidates, pileLabel, intent, ct);

    public Task<ICard?> ChooseOptionalFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseOptionalFromPileAsync(this, chooser, candidates, pileLabel, intent, ct);

    public Task<ICard?> ChooseFromRevealedAsync(GameContext? ctx, IReadOnlyList<ICard> revealed, IReadOnlyList<ICard> eligible, bool optional, string label, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromRevealedAsync(this, ctx, revealed, eligible, optional, label, ct);

    public bool WantsSynthesizedTargetCandidates => false;

    public Majik.Core.Decisions.SeatKind Kind => Majik.Core.Decisions.SeatKind.Bot;

    public bool RepromptsAfterReversal => false;
}
