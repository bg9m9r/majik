using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Tests.Families;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>How the game around one activated ability differs from the plain one (line-shape proof design 4.6). The first four
/// are the scenarios any generated game can be played under; the others are the hand-written cells' own situations.</summary>
public enum Variant
{
    /// <summary>Two seats; the ability's controller owns its source.</summary>
    Plain,

    /// <summary>The source, and each object the proof built, is controlled by a player who does not own it (CR 108.3, 109.5, 110.2).</summary>
    ControlChange,

    /// <summary>Three seats; the controller sits third, and it is not that seat's turn (CR 101.4, 102.3).</summary>
    ThreeSeats,

    /// <summary>The source is a token copy of the permanent, controlled by the other player (CR 707.2).</summary>
    Copy,

    /// <summary>The source leaves the battlefield after the ability is on the stack (CR 113.7a, 608.2h).</summary>
    SourceLeaves,

    /// <summary>Every chosen target leaves the battlefield after the ability is on the stack (CR 608.2b).</summary>
    TargetLeaves,

    /// <summary>A matching creature enters after the ability resolved (CR 611.2c).</summary>
    LateEntrant,

    /// <summary>Rest in Peace is in play: what would go to a graveyard is exiled instead (CR 614.1, 614.6).</summary>
    Replaced,
}

/// <summary>
/// One activated ability played in a real game, in the smallest frame that holds it (line-shape proof design 4.2, 4.3): the arrangement
/// built from the tree's nodes, the activation through the engine's own frame (the permanent's runtime ability, the stack and its
/// resolution), and the expectations the tree's nodes put on the result. The same run serves every node family (each one builds its
/// frame around its node), the generated per-card games and the cells of the scenarios. The expectations are computed from the tree and
/// from the traits of the objects the proof built, never from the engine's own reading of the tree.
/// </summary>
public sealed partial class AbilityRun
{
    private const string Key = "ability-run";
    private const string SourceName = "Pilot Probe";
    private static readonly Lazy<string> AuraExemplar = new(() => PilotSlice.Lines.First(l =>
        l.Card.TypeLine.Contains("Aura", StringComparison.Ordinal) &&
        CardText.PrintedLines.Of(l.Card).Any(p => p.Text == "Enchant creature")).Card.Name);

    private readonly List<CostPlan> _costs = [];
    private readonly List<Permanent> _chosen = [];
    private readonly Dictionary<int, IReadOnlyList<Permanent>> _extraTargets = [];
    private Permanent? _linkedCreature;

    private IEnumerable<Permanent> Picks(int slot, object? first) =>
        (first is Permanent permanent ? new[] { permanent } : Array.Empty<Permanent>())
            .Concat(_extraTargets.GetValueOrDefault(slot) ?? []);
    private readonly List<(Permanent Object, Traits Traits)> _misses = [];
    private readonly List<(Permanent Object, Traits Traits)> _targetMisses = [];
    private readonly List<(Permanent Object, Traits Traits)> _others = [];
    private readonly Dictionary<Permanent, ObjectBefore> _before = [];
    private readonly List<StepPlan> _steps = [];
    private readonly Dictionary<CostDef.Sacrifice, List<(Permanent Object, Traits Traits)>> _sacrificeMatches = [];
    private readonly Dictionary<CostDef.Sacrifice, Dnf> _sacrificeYours = [];
    private readonly HashSet<Permanent> _ownedByOthers = [];

    /// <summary>What left the battlefield after the ability was activated: what returns is a new object (CR 400.7: persist, undying), no more the one that was affected.</summary>
    private readonly HashSet<Permanent> _left = [];
    private Card? _discarded;
    private Snapshot? _snapshot;

    private ActivatedAbilityDef _tree = null!;
    private Func<AbilityRun, ActivatedAbilityDef, Permanent>? _buildSource;

    private AbilityRun(Scene scene, Variant variant)
    {
        Scene = scene;
        Variant = variant;
        Roles();
        Zoo = new Zoo(scene, Seat, exchangeOwners: variant == Variant.ControlChange);
    }

    public Scene Scene { get; }

    public TestGame Game => Scene.Game;

    public Variant Variant { get; }

    /// <summary>The controller of the ability: "you".</summary>
    public Player You { get; private set; } = null!;

    /// <summary>The owner of the source.</summary>
    public Player Owner { get; private set; } = null!;

    /// <summary>The player whose turn it is when the ability is activated.</summary>
    public Player Active { get; private set; } = null!;

    /// <summary>The announced X (CR 107.3).</summary>
    public int X => 2;

    public Zoo Zoo { get; }

    public Permanent Source { get; private set; } = null!;

    public Traits SourceTraits { get; private set; } = new() { IsSource = true };

    public IActivatedAbility Ability { get; private set; } = null!;

    /// <summary>What the run refused before the real activation, and that nothing was paid or moved by it.</summary>
    public List<string> Refusals { get; } = [];

    /// <summary>What the engine offered that the tree does not allow, found while the answers were given.</summary>
    public List<string> Violations { get; } = [];

    public static AbilityRun Of(Scene scene) => (AbilityRun)scene.Facts[Key]!;

    /// <summary>Arrange the objects and resources of <paramref name="tree"/> in <paramref name="scene"/> (a scene of three seats for
    /// <see cref="Variant.ThreeSeats"/>). Nothing is paid and no source is there yet: <see cref="Play"/> puts it in.</summary>
    public static AbilityRun Arrange(Scene scene, ActivatedAbilityDef tree, Variant variant = Variant.Plain, int manaChoice = 0, bool theyAttack = false)
    {
        // Whose creatures attack (CR 506.2: one player's): "attacking creatures you control" has its near miss when they are another's.
        var run = new AbilityRun(scene, variant) { ManaChoice = manaChoice, _theyAttack = theyAttack };
        scene.Facts[Key] = run;
        run.ArrangeTree(tree);
        return run;
    }

    /// <summary>The same arrangement for a card of the pool built by its name (the old route: the card's own factory), whose
    /// <paramref name="index"/>th activated ability that is no mana ability is the one <paramref name="tree"/> says. A copy
    /// (<see cref="Variant.Copy"/>) is made of the card by the engine, which builds it by its name (CR 707.2).</summary>
    public static AbilityRun ArrangeCard(Scene scene, ActivatedAbilityDef tree, Variant variant, string cardName, int index = 0)
    {
        var run = new AbilityRun(scene, variant) { _cardName = cardName, _abilityIndex = index };
        scene.Facts[Key] = run;
        run._buildSource = static (r, _) => r.BuildCard();
        run.ArrangeTree(tree);
        return run;
    }

    // Give the activation to a permanent satisfying every printed rider other than
    // "another". The only attacker must double as the bearer (CR 115.1, 506.5).
    internal void UseMatchingTargetAsBearer()
    {
        var witness = Zoo.All.First(pair => ReferenceEquals(pair.Object, _chosen.Single())).Traits;
        if (witness.BlocksSource) return;
        foreach (var (obj, traits) in Zoo.All.ToArray())
        {
            // CR 205.3m: a kindred artifact can carry the same creature subtype.
            if (traits.Subtypes.Any(CreatureTypes.IsCreatureType) && !traits.Attacking && !traits.Blocking && !traits.Token)
                Zoo.Make(traits with { Type = CardType.Artifact, Extra = new HashSet<CardType> { CardType.Kindred } });
        }
        var bearer = witness.AttackingAlone ? _chosen.Single() : Zoo.Make(witness);
        SourceTraits = witness with { IsSource = true };
        _buildSource = (_, tree) =>
        {
            tree.Materialize(new FrameBuildContext(bearer, new CardData.CardBuildContext(You, null, Game.Services), 0));
            return bearer;
        };
        _targetWitness = bearer;
    }

    private bool _noLegalTarget;
    private Permanent? _targetWitness;
    private ActivatedAbilityDef? _playedTree;
    private string? _cardName;
    private int _abilityIndex;
    internal int CandidateCount { get; private set; }
    internal int? BoundActivationCount { get; private set; }

    private Permanent BuildCard()
    {
        var game = Game;
        var built = game.Game.CreateCard(Owner, _cardName!);
        if (built is not Permanent original)
            throw new InvalidOperationException($"{_cardName}: {built.GetType().Name} cannot provide the printed permanent face {_occurrence?.Face}");
        PlaceOccurrence(original).GetAwaiter().GetResult();
        return FinishOccurrence(original, _tree).GetAwaiter().GetResult();
    }

    private Permanent CopyOf(Permanent original)
    {
        Permanent? chosenHost = null;
        if (original.GetEffectiveSubtypes().Contains(CardSubtype.Aura))
        {
            var traits = new Traits { Mine = true, Subtypes = new HashSet<CardSubtype> { CardSubtype.Elf } };
            chosenHost = Zoo.Make(traits);
            Zoo.Make(traits with { Mine = false }); // A different creature sharing the new host's type.
            Game.Script(You).QueueFromPile(chosenHost);
        }
        if (_linkedCreature is not null)
        {
            // A copy makes its own choice as it enters (CR 607.2d, 707.2).
            _linkedCreature = Zoo.Make(new Traits { Mine = true });
            var pick = _linkedCreature;
            Game.Script(You).QueueChoice(_ => [pick]);
        }
        var copy = TokenFactory.CreateCopies(original, You, 1, Game.Services.Zones).Single();
        copy.IsToken.Should().BeTrue("the ability is exercised on a real token copy");
        copy.Controller.Should().BeSameAs(You);
        if (chosenHost is not null)
            copy.AttachedTo.Should().BeSameAs(chosenHost, "the controller chose a legal host distinct from the donor's host (CR 303.4f–g)");
        copy.ClearSummoningSickness();
        if (copy.IsTapped) copy.Untap();
        _others.Add((original, TraitsOf(original) with { IsSource = false, Mine = false }));
        SourceTraits = TraitsOf(copy) with { IsSource = true, Mine = true };
        if (copy.AttachedTo is { } attachedHost)
            CardData.AuraEnchant.CanEnchant(copy, attachedHost).Should().BeTrue("the entering Aura must have a legal attachment");
        return copy;
    }

    private static Traits TraitsOf(Permanent p) => new()
    {
        Type = p.IsEffectivelyCreature() ? CardType.Creature : p.CardTypes.FirstOrDefault(),
        Extra = new HashSet<CardType>(p.CardTypes.Where(t => t != CardType.Creature || !p.IsEffectivelyCreature())),
        Colors = p.GetEffectiveColors(),
        Subtypes = p.GetEffectiveSubtypes(),
        Supertypes = p.GetEffectiveSupertypes(),
        Token = p.IsToken,
        PrintedKeywords = Vocabulary.Where(p.HasEffectiveKeyword).ToHashSet(StringComparer.OrdinalIgnoreCase),
        Power = p.IsEffectivelyCreature() ? p.GetEffectivePower() : 0,
        Toughness = p.IsEffectivelyCreature() ? p.GetEffectiveToughness() : 0,
    };

    /// <summary>The source is the card the caller builds (a card by name), not a definition made from the tree.</summary>
    public AbilityRun WithSource(Traits traits, Func<AbilityRun, ActivatedAbilityDef, Permanent> build)
    {
        SourceTraits = traits with { IsSource = true };
        _buildSource = build;
        return this;
    }

    private void Roles() => (You, Owner, Active) = Seating.Roles(Variant, Game);

    /// <summary>"You" for a mine object; else an opponent: the first seat that is not "you".</summary>
    private Player Seat(bool mine)
    {
        if (mine) return You;
        var others = Game.Players.Where(p => !ReferenceEquals(p, You)).ToList();
        // Three seats: the objects of "the others" are spread over both, so a seat that is named by nothing is not the empty one.
        return others[_next++ % others.Count];
    }

    private int _next;

    // ── Arrange ──────────────────────────────────────────────────────────

    private void ArrangeTree(ActivatedAbilityDef tree)
    {
        _tree = tree;
        Zoo.SourceName = _cardName ?? _occurrence?.Face ?? _occurrence?.Card.Name ?? SourceName;
        foreach (var spec in tree.Targets) PlanTarget(spec);
        foreach (var step in Steps(tree.Effect)) PlanStep(step);
        if (_steps.Any(step => step.Who is Affected.Linked))
            _linkedCreature = Zoo.Make(new Traits { Mine = true });
        foreach (var cost in tree.Costs) _costs.Add(PlanCost(cost));
        TailorSource(tree);
        // What the source is attached to: the permanent that "enchanted creature" and "equipped creature" name (CR 303.4, 301.5).
        if (Attachment(tree) is not null && !Zoo.All.Any(o => o.Traits.IsHost)) Zoo.Make(new Traits { Mine = true, IsHost = true });
        _host = Zoo.All.Select(o => o.Object).FirstOrDefault(o => Zoo.All.First(z => ReferenceEquals(z.Object, o)).Traits.IsHost);
        // An object of each seat the tree names nothing of: what an effect with the wrong scope would touch (CR 611.2c).
        Zoo.Make(new Traits { Mine = true });
        Zoo.Make(new Traits { Mine = false });
    }

    private static IEnumerable<EffectDef> Steps(EffectDef effect) =>
        effect is EffectDef.Sequence sequence ? sequence.Steps.SelectMany(Steps) : [effect];

    // A target: an object that matches the phrase, and a near miss for each of its words (4.2, filter).
    private void PlanTarget(TargetSpec spec)
    {
        var words = TargetWords.Read(spec.Description);
        _sourceMustBeBlocked |= words.Alternatives.Any(terms => terms.Any(l => l.Lit is Lit.BlocksSource));
        _targetMustAttackAlone |= words.Alternatives.Any(terms => terms.Any(l => l.Lit is Lit.IsAttackingAlone));
        var matches = MakeMatches(words);
        if (_theyAttack && matches.Count == 0)
        {
            // "Target attacking Elf you control" while another player attacks: no object is a legal target, theirs least of all.
            var theirs = MakeMisses(words);
            _noLegalTarget = true;
            _targetMisses.AddRange(theirs);
            _chosen.Add(theirs.First(m => m.Traits is { Attacking: true, Mine: false }).Object);
            return;
        }

        // The object the controller chooses: theirs when the phrase allows it.
        var chosen = matches.FirstOrDefault(m => m.Traits.Mine) is { Object: not null } mine ? mine : matches[0];
        _chosen.Add(chosen.Object);
        // A second object the phrase names, for the attempt to give two targets where it asks for one.
        if (!chosen.Traits.AttackingAlone)
        {
            var slot = _chosen.Count - 1;
            var total = spec.Max == int.MaxValue ? 3 : spec.Max;
            var extra = Enumerable.Range(1, total - 1).Select(_ => Zoo.Make(chosen.Traits)).ToList();
            if (extra.Count > 0) _extraTargets[slot] = extra;
            _secondChoice[slot] = matches.FirstOrDefault(m => !ReferenceEquals(m.Object, chosen.Object)).Object ?? Zoo.Make(chosen.Traits);
        }
        var misses = MakeMisses(words);
        _misses.AddRange(misses);
        _targetMisses.AddRange(misses);
    }

    private List<(Permanent Object, Traits Traits)> MakeMatches(Dnf words)
    {
        var made = new List<(Permanent, Traits)>();
        foreach (var alternative in words.Alternatives)
        {
            var baseTraits = Dnf.Build(alternative, new Traits());
            // A phrase that says nothing of its controller is matched under either player's.
            var variants = alternative.Any(l => l.Lit is Lit.YouControl or Lit.IsHost or Lit.BlocksSource)
                ? new[] { baseTraits }
                : [baseTraits, baseTraits with { Mine = false }];
            foreach (var traits in variants)
            {
                if (traits.IsSource || !Consistent(traits)) continue;
                made.Add((Zoo.Make(traits), traits));
            }
        }

        return made;
    }

    private List<(Permanent Object, Traits Traits)> MakeMisses(Dnf words)
    {
        var made = new List<(Permanent, Traits)>();
        foreach (var (_, miss) in words.NearMisses(new Traits()))
        {
            // A creature type on a permanent that is no creature: a kindred one (CR 205.3m, 308.2).
            var traits = !miss.Is(CardType.Creature) && miss.Subtypes.Any(CreatureTypes.IsCreatureType) || !miss.Is(CardType.Creature) && miss.SharesHost
                ? miss with { Extra = new HashSet<CardType>(miss.Extra) { CardType.Kindred } } : miss;
            if (traits.Blocking && words.Alternatives.Any(terms => terms.Any(l => l is { Lit: Lit.IsBlocking, Positive: false })))
                traits = traits with { Mine = false };
            // "Another": the source itself is the near miss (see TailorSource); nothing to build.
            if (traits.IsSource || !Consistent(traits)) continue;
            made.Add((Zoo.Make(traits), traits));
        }

        return made;
    }

    // One player attacks in a combat (CR 506.2): the objects that must be attacking are one controller's.
    private bool _theyAttack;
    private bool _sourceMustBeBlocked;
    private bool _targetMustAttackAlone;

    private bool Consistent(Traits traits)
    {
        // Only a creature attacks or blocks (CR 506.4, 508.1a), and only a creature is equipped (CR 301.5).
        if ((traits.Attacking || traits.Blocking || traits.Attached.Contains(CardSubtype.Equipment)) && !traits.Is(CardType.Creature)) return false;
        // A creature type is the subtype of a creature or of a kindred permanent (CR 205.3d, 205.3m).
        if (!traits.Is(CardType.Creature) && !traits.Is(CardType.Kindred) && traits.Subtypes.Any(CreatureTypes.IsCreatureType)) return false;
        if (!traits.Attacking) return true;
        if (_theyAttack && traits.Mine) return false;
        if (_targetMustAttackAlone && Zoo.All.Any(o => o.Traits.Attacking)) return false;
        var attackers = Zoo.All.Where(o => o.Traits.Attacking).Select(o => o.Traits.Mine).Distinct().ToList();
        return attackers.Count == 0 || attackers[0] == traits.Mine;
    }

    // When a word of the filter is "another", the source has what the rest of the words ask for, so that it is a near miss
    // and the proof sees the source left out (CR 115.1, 701.21a).
    private void TailorSource(ActivatedAbilityDef tree)
    {
        if (_buildSource is not null) return;
        var filters = new List<Dnf>();
        foreach (var spec in tree.Targets) filters.Add(TargetWords.Read(spec.Description));
        foreach (var step in Steps(tree.Effect))
            if (WhoOf(step) is Affected.Each each) filters.Add(Dnf.Of(((ZoneSelector)each.Filter).Filter));
        foreach (var cost in tree.Costs.OfType<CostDef.Sacrifice>()) filters.Add(Dnf.Of(cost.Filter));
        foreach (var alternative in filters.SelectMany(f => f.Alternatives))
        {
            if (!alternative.Any(l => l.Lit is Lit.IsSource && !l.Positive)) continue;
            var rest = alternative.Where(l => l.Lit is not Lit.IsSource).ToList();
            var traits = Dnf.Build(rest, SourceTraits with { TypeAsked = true }) with { IsSource = true, Mine = true };
            if (rest.All(l => l.Eval(traits)) && traits.Type == CardType.Creature) SourceTraits = traits;
            else continue;
            return;
        }
    }

    private Permanent? _host;
    private string _sourceName = "";

    private static readonly ObjectFilter AuraGroup = ObjectFilter.AttachedHost
        | (ObjectFilter.Is(CardType.Creature) & ObjectFilter.SharesCreatureTypeWithAttachedHost);

    /// <summary>The kind of attachment the tree's effects name, if any: an Aura for "enchanted creature", an Equipment for "equipped creature".</summary>
    private static Definitions.Attachment? Attachment(ActivatedAbilityDef tree) =>
        Steps(tree.Effect).Select(WhoOf).Select(who => who switch
        {
            Affected.AttachedHost host => (Definitions.Attachment?)host.Attachment,
            Affected.Each each when ((ZoneSelector)each.Filter).Filter.Equals(AuraGroup) => Definitions.Attachment.Enchanted,
            _ => null,
        }).FirstOrDefault(a => a is not null);

    private static Affected WhoOf(EffectDef effect) => effect switch
    {
        EffectDef.ModifyPt p => p.Who,
        EffectDef.GrantKeywords g => g.Who,
        _ => throw new InvalidOperationException($"{effect.GetType().Name} is no effect the pilot proves."),
    };

    private sealed record StepPlan(EffectDef Effect, Affected Who)
    {
        /// <summary>The objects the step affects, fixed as the ability resolves.</summary>
        public IReadOnlyList<Permanent> Affected { get; set; } = [];
    }

    private void PlanStep(EffectDef effect)
    {
        var who = WhoOf(effect);
        _steps.Add(new StepPlan(effect, who));
        // The group's matches and its near misses, each word of the filter once.
        if (who is Affected.Each each && !_planned.Contains(each))
        {
            _planned.Add(each);
            var words = Dnf.Of(((ZoneSelector)each.Filter).Filter);
            MakeMatches(words);
            MakeMisses(words);
        }
    }

    private readonly HashSet<Affected.Each> _planned = [];

    // ── Costs ────────────────────────────────────────────────────────────

    /// <summary>What one cost needs: the ways it can be one short (and back), and what completes it. Mana, a sacrifice and a discard are
    /// added to; a tap is not, so its shortages are tried with everything else done.</summary>
    private sealed record CostPlan(CostDef Cost, bool Additive, IReadOnlyList<(string Why, Action Set, Action Reset)> Shorts, Action Complete, Func<bool>? ShortsApply = null);

    private IReadOnlyList<ICard> _manaWitness = [];

    private Permanent[] UntappedManaSources() =>
        Game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
            .Where(p => ReferenceEquals(p.Controller, You) && !p.IsTapped
                && EffectiveManaAbilities.For(p, Game.Services.Effects, You).Count != 0).ToArray();

    private async Task RefuseWithoutManaSources(string why, object[] targets)
    {
        // CR 601.2g, 602.2b: the payment can use mana abilities as well as the pool.
        var sources = UntappedManaSources();
        foreach (var source in sources) source.Tap();
        // CR 107.4f, 119.4: life pays a Phyrexian symbol, and a player with 1 life cannot pay 2.
        var life = _lifeCanPay && You.LifeTotal > 1 ? You.LifeTotal - 1 : 0;
        _settingLife = true;
        if (life > 0) You.LoseLife(life);
        _settingLife = false;
        try { await Refused(why, targets); }
        finally
        {
            foreach (var source in sources.Where(p => p.IsTapped)) source.Untap();
            if (life > 0) You.GainLife(life);
        }
    }

    /// <summary>Which way each mana symbol with more than one is paid (the halves of a hybrid symbol, the life of a Phyrexian one; CR 107.4e-f).</summary>
    internal int ManaChoice { get; init; }

    private int _lifePaid;
    private bool _settingLife;

    /// <summary>CR 119.4, 614.1a: life paid is life lost, so an effect that replaces the loss applies to the payment (Bloodletter of Aclazotz:
    /// twice that much). The cost asks for the same 2 life.</summary>
    private int LifeLostToPay => Variant == Variant.Replaced ? 2 * _lifePaid : _lifePaid;

    private void DoubleTheLifeYouLose() => Game.Services.Replacements.Register<LifeLossIntent>(
        new LambdaReplacement<LifeLossIntent>((loss, _) => !_settingLife && ReferenceEquals(loss.Target, You),
            (loss, _) => loss with { Amount = 2 * loss.Amount }));

    private bool _lifeCanPay => _tree.Costs.OfType<CostDef.Mana>().Any(m => m.Cost.Contains("/P}", StringComparison.Ordinal));

    private CostPlan PlanCost(CostDef cost)
    {
        switch (cost)
        {
            case CostDef.Mana mana:
            {
                var (units, life) = ManaPayment.Pay(mana.Cost, X, ManaChoice);
                _lifePaid += life;
                var added = 0;
                // As much mana as the cost takes, and one symbol's is of a kind it does not name (CR 107.4); then one unit short.
                var shorts = ManaPayment.OfTheWrongKind(mana.Cost, X)
                    .Select(w => (w.Why, (Action)(() => ManaPayment.Add(Game, You, w.Pool)), (Action)(() => You.EmptyManaPool())))
                    .ToList();
                if (units.Count > 0)
                    shorts.Add(("one mana short", () => { ManaPayment.Add(Game, You, units.SkipLast(1)); added = units.Count - 1; }, () => { }));
                return new CostPlan(cost, true, shorts,
                    () =>
                    {
                        if (units.Count <= added) return;
                        if (added == units.Count - 1 && !units.Any(u => u.Snow) && !_tree.Costs.Any(c => c is CostDef.TapSelf)
                            && new Costs.ManaPaymentResolver(Game.Services.Effects).TryAutoSelectSources(You,
                                ValueObjects.ManaCost.Parse(string.Concat(units.Select(u => $"{{{u.Mana}}}"))), out var payment,
                                exclude: null, spend: Mana.ManaSpendContext.ForAbilityCost(Source))
                            && payment.Sources.Count != 0)
                            _manaWitness = payment.Sources;
                        else ManaPayment.Add(Game, You, units.Skip(added));
                        added = units.Count;
                    });
            }

            case CostDef.TapSelf:
                return new CostPlan(cost, false,
                    [
                        ("already tapped", () => Source.Tap(), () => Source.Untap()),
                        ("summoning sick (CR 302.6)", () => Source.HasSummoningSickness = true, () => Source.ClearSummoningSickness()),
                    ],
                    () => { });
            case CostDef.SacrificeSelf:
                return new CostPlan(cost, true, [], () => { });
            case CostDef.Sacrifice sacrifice:
            {
                // You sacrifice what you control (CR 701.21a): a matching object of another player is a near miss.
                var words = Dnf.Of(sacrifice.Filter);
                var yours = new Dnf([.. words.Alternatives.Select(a => (IReadOnlyList<Signed>)[.. a.Where(l => l.Lit is not Lit.YouControl), new Signed(new Lit.YouControl(), true)])]);
                var theirs = new Dnf([.. words.Alternatives.Select(a => (IReadOnlyList<Signed>)[.. a.Where(l => l.Lit is not Lit.YouControl), new Signed(new Lit.YouControl(), false)])]);
                _misses.AddRange(MakeMisses(yours));
                _misses.AddRange(MakeMatches(theirs).Where(m => !m.Traits.Mine));
                _sacrificeYours[sacrifice] = yours;
                // Short only while nothing on the battlefield is something to sacrifice (the source itself may be one).
                return new CostPlan(cost, true, [("nothing the cost names to sacrifice", () => { }, () => { })],
                    // Two of each: the engine asks, so what it offers is compared with every object the cost names.
                    () => _sacrificeMatches[sacrifice] = [.. MakeMatches(yours), .. MakeMatches(yours)],
                    () => !Universe.Any(u => u.Object.Zone == ZoneType.Battlefield && yours.Eval(u.Traits)));
            }

            case CostDef.Discard:
                return new CostPlan(cost, true, [("no card in hand", () => { }, () => { })],
                    () => _discarded = Game.Place(You, "Grizzly Bears", ZoneType.Hand));
            default:
                throw new InvalidOperationException($"{cost.GetType().Name} is no cost the pilot proves.");
        }
    }

    // ── Play ─────────────────────────────────────────────────────────────

    /// <summary>Put the source in with <paramref name="tree"/> (the arranged tree, or a mutant of it), refuse what must be refused, pay,
    /// activate through the engine's frame and let it resolve.</summary>
    public async Task Play(ActivatedAbilityDef tree)
    {
        _playedTree = tree;
        var game = Game;
        game.SetTurn(Active);
        if (Variant == Variant.Replaced) await ScenarioKit.PutReplacement(game, game.Bob, ScenarioKit.GraveyardReplacement);
        if (Variant == Variant.Replaced && _lifeCanPay) DoubleTheLifeYouLose();
        if (_occurrence is { } line)
            Source = await BuildOccurrence(line, tree);
        else await BuildSource(tree);
        if (_occurrence?.Section.Kind == CardText.SectionKind.LevelBand) ExerciseBand();
        if (_tree.MaxSpeed)
        {
            var inactive = Source.AbilitiesOfEveryFace.OfType<ConditionalSelfGrant>()
                .Select(grant => grant.Ability).OfType<ActivatedAbility>()
                .Where(a => a.Definition is ActivatedAbilityDef { MaxSpeed: true })
                .ToList();
            foreach (var ability in inactive)
                Source.Abilities.Should().NotContain(ability, "CR 702.178a: the source lacks the ability below max speed");
            if (_cardName is null)
                inactive.Should().ContainSingle("the max speed frame materializes one conditional ability");
            Majik.Core.Keywords.SpeedRules.Change(You, 4);
            if (_cardName is null)
                Source.Abilities.Should().Contain(inactive.Single(), "CR 702.178a–b: max speed gives the ability in its working zone");
        }
        Ability = AbilityOf(Source);
        // A phrase that does not say "another" may name the source itself (CR 115.1): it is the target where it matches.
        for (var slot = 0; slot < _tree.Targets.Count; slot++)
            if (_tree.Targets[slot].Max == 1 && Variant != Variant.TargetLeaves && !_tree.Costs.Any(c => c is CostDef.SacrificeSelf)
                && TargetWords.Read(_tree.Targets[slot].Description).Eval(SourceTraits)
                && !_steps.Any(s => s.Effect is EffectDef.ModifyPt { Who: Affected.Target } pump
                    && SourceTraits.Toughness + Eval(pump.Toughness, X) <= 0)) _chosen[slot] = Source;

        // A copy that enters may put an ability on the stack (CR 603.6a): it is let go, with no choice made, before the ability under proof is played.
        if (Variant == Variant.Copy)
        {
            foreach (var player in game.Players) for (var i = 0; i < 4; i++) game.Script(player).QueueTargets([]);
            await game.ResolveAsync();
            foreach (var player in game.Players) game.Script(player).DiscardQueuedAnswers();
        }

        // The ability is activated with another spell on the stack: it is not a sorcery's timing (CR 602.5a).
        game.PushSpell(Game.Bob, game.Game.CreateCard(game.Bob, "Shock"), Fx.Inline("a spell that does nothing", () => { }));

        var activationHost = Source.AttachedTo;
        var targets = _chosen.Cast<object>().ToArray();
        await PayAndRefuse(targets);
        if (_tree.Boast)
        {
            await Refused("the source has not attacked this turn", targets);
            // In the three-seat scenario the active player attacks with the source, then the third
            // seat gets the same object and activates it during that turn (CR 602.5b, 702.142a).
            var borrowed = ReferenceEquals(Active, You) ? null : ControlEffects.Gain(Source, Active);
            if (borrowed is not null) Game.Services.Effects.Register(borrowed);
            LiveAttack.Declare(Active, Game.Players.First(p => !ReferenceEquals(p, Active)), Source);
            if (borrowed is not null) Game.Services.Effects.Unregister(borrowed);
        }
        Zoo.Fight(_sourceMustBeBlocked ? Source : null);
        _sourceName = Source.GetEffectiveName();
        if (_noLegalTarget)
        {
            foreach (var (miss, traits) in _targetMisses)
                (await Attempt(miss)).Should().BeFalse($"{miss.Name} is no legal target while another player attacks (CR 115.1) [{Describe(traits)}]");
            return;
        }

        if (_targetWitness is not null)
        {
            var spec = ((ActivatedAbility)Ability).TargetRequests.Single().Spec;
            var words = TargetWords.Read(_tree.Targets.Single().Description);
            var actual = TargetEvaluator.Candidates(spec, Game.Context(You), new TargetChooser(You, Source));
            actual.Should().BeEquivalentTo(Universe.Where(p => words.Eval(p.Traits)).Select(p => (object)p.Object),
                "every permanent satisfying the printed alternatives is offered, and each one-term near miss is refused");
        }
        _snapshot = Scene.Snapshot();
        await RefuseNearMisses();
        RecordBefore();
        game.Script(You).DiscardQueuedAnswers();
        if (UsesX(tree)) game.Script(You).QueueX(X);
        QueueChoices();
        var accepted = await ActivateWithPicks(targets);
        accepted.Should().BeTrue($"the ability is activated with everything it needs; battlefield: {string.Join(", ", Game.Players.SelectMany(p => p.Zones.Battlefield.GetCards().Select(c => $"{p.Name}:{c.Name}:{(c as Permanent)?.Controller?.Name}:{string.Join('/', c.CardTypes)}")))}; pool {You.ManaPool}; chosen {string.Join(',', _chosen.Select(c => c.Name))}");

        foreach (var source in _manaWitness.OfType<Permanent>())
            source.IsTapped.Should().BeTrue("automatic payment used the available mana source (CR 601.2g, 602.2b)");

        // Between the activation and the resolution (CR 608.2b, 113.7a).
        if (Variant == Variant.SourceLeaves && Source.Zone == ZoneType.Battlefield) { ScenarioKit.Leave(game, Source); _left.Add(Source); }
        if (Variant == Variant.TargetLeaves)
            foreach (var target in _chosen.SelectMany((chosen, slot) => Picks(slot, chosen)).Distinct())
            {
                if (game.Game.Commanders.IsCommander(target)) game.Script(target.Owner!).QueueYesNo(false);
                ScenarioKit.Leave(game, target);
                _left.Add(target);
            }
        FixAffected(activationHost);
        await game.ResolveAsync();
        if (Variant == Variant.LateEntrant) EnterLate();
    }

    private bool UsesX(ActivatedAbilityDef tree) =>
        tree.Costs.OfType<CostDef.Mana>().Any(m => m.Cost.Contains("{X}", StringComparison.Ordinal));

    private async Task BuildSource(ActivatedAbilityDef tree)
    {
        var game = Game;
        if (_buildSource is not null)
        {
            Source = _buildSource(this, tree);
            return;
        }

        var traits = SourceTraits;
        var cost = string.Concat(traits.Colors.Select(c => c switch
        {
            Majik.Core.ValueObjects.ManaColor.White => "{W}",
            Majik.Core.ValueObjects.ManaColor.Blue => "{U}",
            Majik.Core.ValueObjects.ManaColor.Black => "{B}",
            Majik.Core.ValueObjects.ManaColor.Red => "{R}",
            _ => "{G}",
        }));
        // "Enchanted creature" is an Aura's and "equipped creature" an Equipment's, attached to what the proof built for it (CR 303.4, 301.5).
        // The source is what the arranged tree needs, so a mutant is played on the source of the original.
        if (Attachment(_tree) is { } attachment)
        {
            var kind = attachment == Definitions.Attachment.Enchanted
                ? CardDefinition.Enchantment(AuraExemplar.Value, "").WithSubtypes([CardSubtype.Aura])
                : CardDefinition.Artifact(SourceName, "").WithSubtypes([CardSubtype.Equipment]);
            var attached = (Permanent)DefinitionBuild.Build(kind.WithAbility(tree).Build(), Owner);
            SourceTraits = new Traits { Type = attachment == Definitions.Attachment.Enchanted ? CardType.Enchantment : CardType.Artifact, IsSource = true };
            game.Place(Owner, attached);
            if (Variant != Variant.Copy && !ReferenceEquals(Owner, You)) game.Services.Effects.Register(ControlEffects.Gain(attached, You));
            attached.ClearSummoningSickness();
            if (_host is not null) attached.AttachTo(_host);
            Source = Variant == Variant.Copy ? CopyOf(attached) : attached;
            return;
        }

        var builder = CardDefinition.Creature(SourceName, cost, traits.Power, traits.Toughness).WithSubtypes([.. traits.Subtypes]);
        foreach (var supertype in traits.Supertypes) builder = builder.WithSupertype(supertype);
        foreach (var type in traits.Extra) builder = builder.WithType(type);
        if (traits.Keyword is { } keyword) builder = builder.WithKeyword(char.ToUpperInvariant(keyword[0]) + keyword[1..]);
        if (_linkedCreature is not null)
            builder.WithAbility(new AsEntersChoiceDef(ChoiceSlot.Creature,
                ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl & ObjectFilter.Other, "Choose another creature you control."));
        var original = (Creature)DefinitionBuild.Build(builder.WithAbility(tree).Build(), Owner);
        if (_linkedCreature is not null) await PlaceOccurrence(original);
        else game.Place(Owner, original);
        original.ClearSummoningSickness();
        if (traits.Counters.Count > 0)
        {
            // Its power and toughness are those the traits say, the counters taken off what it is built with (as in the zoo).
            throw new InvalidOperationException("no reading of the pilot asks \"another\" of a permanent with counters");
        }

        if (Variant == Variant.Copy)
        {
            Source = CopyOf(original);
            return;
        }

        if (!ReferenceEquals(Owner, You)) game.Services.Effects.Register(ControlEffects.Gain(original, You));
        original.ClearSummoningSickness();
        Source = original;
    }

    private static string KeyOf(string description)
    {
        var d = description.ToLowerInvariant();
        return d.Contains("sacrifice", StringComparison.Ordinal) ? "s" : d.Contains("discard", StringComparison.Ordinal) ? "d"
            : d.Contains("tap", StringComparison.Ordinal) || d.Contains("{t}", StringComparison.Ordinal) ? "t" : "m";
    }

    private IActivatedAbility AbilityOf(Permanent source)
    {
        var own = source.Abilities.OfType<ActivatedAbility>().Where(a => ReferenceEquals(a.Source, source)).ToList();
        BoundActivationCount = own.Count;
        if (_cardName is null)
        {
            var fromDefinition = own.Where(a => a.Definition is ActivatedAbilityDef activated
                && (_occurrence is null || Equals(activated, _playedTree))).ToList();
            if (fromDefinition.Count != 1)
                throw new InvalidOperationException($"{source.Name}: expected one intrinsic definition activation on the {(source.IsToken ? "token" : "permanent")}, found {fromDefinition.Count}");
            return fromDefinition[0];
        }
        // A card by name: the abilities with the tree's number of costs and targets, the one at the given place among them.
        var wanted = string.Concat(_tree.Costs.Select(c => c switch { CostDef.Mana => "m", CostDef.TapSelf => "t", CostDef.Discard => "d", _ => "s" }).Order());
        var fitting = own.Where(a => ((ActivatedAbility)a).TargetRequests.Count == _tree.Targets.Count
            && string.Concat(a.Costs.Select(c => KeyOf(c.Description)).Order()) == wanted).ToList();
        CandidateCount = fitting.Count;
        if (fitting.Count == 0) throw new InvalidOperationException($"{_cardName} has no activated ability of the costs {wanted} and {_tree.Targets.Count} target(s); it has [{string.Join("; ", own.Select(a => $"{string.Join("+", a.Costs.Select(c => c.Description))} req={((ActivatedAbility)a).TargetRequests.Count}"))}]");
        if (_abilityIndex >= fitting.Count) throw new InvalidOperationException($"{_cardName} has no more than {fitting.Count} ability(ies) of the costs {wanted} and {_tree.Targets.Count} target(s).");
        return fitting[_abilityIndex];
    }

    // What the ability needs is provided one cost at a time, and what must be refused is tried on the way: nothing paid for, then the
    // last of the costs that are added to one short (everything before it is complete), then each tap one short with everything else done.
    // A refusal leaves everything where it was (CR 602.2b, 118.3).
    private async Task PayAndRefuse(object[] targets)
    {
        var additive = _costs.Where(c => c.Additive).ToList();
        if (additive.Count > 0)
        {
            if (additive.Any(c => c.Cost is CostDef.Mana && c.Shorts.Count > 0)) await RefuseWithoutManaSources("nothing paid for", targets);
            foreach (var plan in additive.SkipLast(1)) plan.Complete();
            if (additive[^1].ShortsApply?.Invoke() ?? true)
                foreach (var (why, set, reset) in additive[^1].Shorts)
                {
                    set();
                    if (additive[^1].Cost is CostDef.Mana) await RefuseWithoutManaSources(why, targets);
                    else await Refused(why, targets);
                    reset();
                }

            additive[^1].Complete();
        }

        foreach (var plan in _costs.Where(p => !p.Additive))
        foreach (var (why, set, reset) in plan.Shorts)
        {
            // Only creatures without haste are restricted by summoning sickness (CR 302.6, 702.10b).
            if (why.StartsWith("summoning sick", StringComparison.Ordinal)
                && (!Source.IsEffectivelyCreature() || Source.HasEffectiveKeyword("Haste"))) continue;
            set();
            await Refused(why, targets);
            reset();
        }
    }

    // An ability that has a target is not activated with none, nor with more than it names (CR 601.2c, 115.1).
    private async Task RefuseTargetCounts()
    {
        foreach (var (why, answer) in TargetCountAnswers())
        {
            var before = Scene.Snapshot();
            var script = Game.Script(You);
            script.DiscardQueuedAnswers();
            if (UsesX(_tree)) script.QueueX(X);
            script.QueueTargets(answer);
            var accepted = await Game.ActAsync(You, new PriorityAction.ActivateAbility(Ability, []));
            script.DiscardQueuedAnswers();
            accepted.Should().BeFalse($"the ability is not activated with {why} (CR 601.2c, 115.1)");
            Scene.Snapshot().Should().BeEquivalentTo(before, $"nothing is paid or moved when it is refused ({why})");
            Refusals.Add(why);
        }
    }

    private IEnumerable<(string Why, IReadOnlyList<object> Answer)> TargetCountAnswers()
    {
        for (var slot = 0; slot < _tree.Targets.Count; slot++)
        {
            var spec = _tree.Targets[slot];
            if (spec.Min > 0) yield return ("no target", []);
            if (spec.Max > 1 && spec.Min <= 2)
                yield return ("the same target twice", [_chosen[slot], _chosen[slot]]);
            if (spec.Max != int.MaxValue && _secondChoice.GetValueOrDefault(slot) is { } second)
                yield return ($"too many targets for target {slot + 1}", [.. Picks(slot, _chosen[slot]), second]);
        }
    }

    private readonly Dictionary<int, Permanent> _secondChoice = [];

    private static string Describe(Traits t) =>
        $"{t.Type}+{string.Join('+', t.Extra)} token={t.Token} mine={t.Mine} attacking={t.Attacking} blocking={t.Blocking} colors={string.Join('+', t.Colors)} subtypes={string.Join('+', t.Subtypes)} kw={t.Keyword} {t.Power}/{t.Toughness}";

    private async Task RefuseNearMisses()
    {
        if (_tree.Targets.Count == 0) return;
        await RefuseTargetCounts();
        // "Another": the source itself is the near miss (CR 115.1).
        for (var slot = 0; slot < _tree.Targets.Count; slot++)
        {
            if (!TargetWords.Read(_tree.Targets[slot].Description).Alternatives.All(a => a.Any(l => l.Lit is Lit.IsSource && !l.Positive))) continue;
            var before = Scene.Snapshot();
            (await Attempt(Source)).Should().BeFalse("the source is no target of a phrase that says another (CR 115.1)");
            Scene.Snapshot().Should().BeEquivalentTo(before, "nothing is paid or moved when the source is refused as a target");
            Refusals.Add("source as target of another");
        }

        foreach (var (miss, missTraits) in _targetMisses)
        {
            var before = Scene.Snapshot();
            var accepted = await Attempt(miss);
            accepted.Should().BeFalse($"{miss.Name} is a near miss of the target phrase: the ability is not activated for it (CR 115.1, 601.2c) [{Describe(missTraits)}] engine: creature={miss.IsEffectivelyCreature()} attacking={Majik.Core.Combat.CombatStatus.Of(miss)?.IsAttacking(miss)}");
            Scene.Snapshot().Should().BeEquivalentTo(before, $"nothing is paid or moved when {miss.Name} is refused");
            Refusals.Add($"near miss {miss.Name}");
        }
    }

    // An attempt carries every answer the engine may ask for (X, the targets), so that a refusal is for what the attempt lacks and
    // not for an unanswered question; what the engine did not ask for is dropped afterwards.
    private async Task<bool> Attempt(params object[] targets)
    {
        var script = Game.Script(You);
        script.DiscardQueuedAnswers();
        if (UsesX(_tree)) script.QueueX(X);
        var accepted = await ActivateWithPicks(targets);
        script.DiscardQueuedAnswers();
        return accepted;
    }

    private Task<bool> ActivateWithPicks(object[] firstPicks)
    {
        var script = Game.Script(You);
        for (var slot = 0; slot < firstPicks.Length; slot++)
            script.QueueTargets([.. Picks(slot, firstPicks[slot])]);
        return Game.ActAsync(You, new PriorityAction.ActivateAbility(Ability, []));
    }

    private async Task Refused(string why, object[] targets)
    {
        var before = Scene.Snapshot();
        var poolBefore = You.ManaPool;
        var accepted = await Attempt(targets);
        accepted.Should().BeFalse($"the ability is refused: {why} (CR 602.2b, 118.3)");
        Scene.Snapshot().Should().BeEquivalentTo(before, $"nothing is paid or moved when the ability is refused ({why})");
        You.ManaPool.Should().Be(poolBefore, $"no mana is spent when the ability is refused ({why})");
        Refusals.Add(why);
    }

    // The engine asks which permanent to sacrifice and which card to discard: only the objects that may be chosen are offered (CR 701.21a).
    private List<object> eligibleObjects(CostDef.Sacrifice sacrifice) =>
        [.. Universe.Where(u => u.Object.Zone == ZoneType.Battlefield && _sacrificeYours[sacrifice].Eval(u.Traits)).Select(u => (object)u.Object)];

    private void QueueChoices()
    {
        var actual = _playedTree!.Costs.OfType<CostDef.Sacrifice>().ToArray();
        var index = 0;
        foreach (var (sacrifice, matches) in _sacrificeMatches)
        {
            var allowed = matches.Select(m => (object)m.Object).ToList();
            // Answer the cost being played, including a count changed by a mutation.
            var count = actual.ElementAtOrDefault(index++)?.Count ?? sacrifice.Count;
            // The engine asks when there is more than one thing it may be offered; the answer is queued for it, and is checked when it is asked.
            Game.Script(You).QueueChoice(candidates =>
            {
                var offered = eligibleObjects(sacrifice);
                foreach (var c in candidates.Where(c => !offered.Contains(c)))
                    Violations.Add($"{((Permanent)c).Name} is offered to be sacrificed, and the cost ({sacrifice.Noun}) does not name it (CR 701.21a)");
                foreach (var c in offered.Where(c => !candidates.Contains(c)))
                    Violations.Add($"{((Permanent)c).Name} is not offered to be sacrificed, and the cost ({sacrifice.Noun}) names it (CR 701.21a) [{Describe(Universe.First(u => ReferenceEquals(u.Object, c)).Traits)}; offered {string.Join(',', candidates.Select(x => ((Permanent)x).Name))}; controller {((Permanent)c).Controller?.Name}, zone {((Permanent)c).Zone}]");
                return candidates.OrderByDescending(allowed.Contains).Take(count).ToList();
            });
        }
    }

    private void RecordBefore()
    {
        foreach (var (obj, _) in Universe) _before[obj] = ObjectBefore.Of(obj, Granted);
    }

    private IEnumerable<(Permanent Object, Traits Traits)> Universe =>
        [(Source, SourceTraits), .. Zoo.All.Where(p => !ReferenceEquals(p.Object, _targetWitness)), .. _others];

    // The group each step affects is the objects that match as the ability resolves, and no others (CR 611.2c).
    private void FixAffected(Permanent? activationHost)
    {
        foreach (var step in _steps)
        {
            var alive = Universe.Where(u => u.Object.Zone == ZoneType.Battlefield).ToList();
            IEnumerable<Permanent> affected = step.Who switch
            {
                Affected.ThisObject => alive.Where(u => ReferenceEquals(u.Object, Source)).Select(u => u.Object),
                Affected.Target target => _tree.Targets.Count > 0 && Variant != Variant.TargetLeaves
                    && !(Variant == Variant.SourceLeaves && _sourceMustBeBlocked)
                    ? alive.Where(u => Picks(target.Slot, _chosen[target.Slot]).Contains(u.Object)
                        || target.JoinedSource is not null && ReferenceEquals(u.Object, Source)).Select(u => u.Object)
                    : [],
                Affected.Linked => alive.Where(u => ReferenceEquals(u.Object, _linkedCreature)).Select(u => u.Object),
                Affected.Each each => alive.Where(u => Dnf.Of(((ZoneSelector)each.Filter).Filter).Eval(u.Traits with
                {
                    IsHost = ReferenceEquals(u.Object, activationHost),
                    SharesHost = activationHost is not null && u.Object.GetEffectiveSubtypes().Intersect(activationHost.GetEffectiveSubtypes()).Any(CreatureTypes.IsCreatureType),
                    // The names are the ones the objects have, the source's the one it had (CR 201.2a, 608.2h).
                    Name = u.Object.GetEffectiveName(),
                    SameName = u.Object.GetEffectiveName().Length > 0 && u.Object.GetEffectiveName() == _sourceName,
                })).Select(u => u.Object),
                // What the source is attached to as the ability resolves, and when the source has left, what it was attached to (CR 608.2h).
                Affected.AttachedHost => alive.Where(u => ReferenceEquals(u.Object, activationHost)).Select(u => u.Object),
                _ => throw new InvalidOperationException($"{step.Who.GetType().Name} is no subject the pilot proves."),
            };
            // A target that is illegal fizzles the whole ability (CR 608.2b): the source and the group are left alone too.
            step.Affected = Variant == Variant.TargetLeaves && _tree.Targets.Count > 0 ? [] : [.. affected];
        }
    }

    // CR 611.2c — a creature that enters after the ability resolved is not affected; its traits are those of the group.
    private readonly List<(Permanent Object, Traits Traits)> _late = [];

    private void EnterLate()
    {
        foreach (var step in _steps.Where(s => s.Who is Affected.Each))
        {
            var each = (Affected.Each)step.Who;
            var words = Dnf.Of(((ZoneSelector)each.Filter).Filter);
            // The one the source is attached to is no late entrant, and neither is the source: another with its type or name is.
            var traits = Dnf.Build(words.Alternatives.FirstOrDefault(a => a.All(l => l.Lit is not Lit.IsHost && !(l.Lit is Lit.IsSource && l.Positive)))
                ?? words.Alternatives[0], new Traits());
            if (traits.IsHost) continue;
            if (traits.IsSource || traits.Attacking || traits.Blocking || !words.Eval(traits)) continue;
            var there = Zoo.All.Count;
            var entered = Zoo.Make(traits);
            _late.Add((entered, traits));
            // With what came attached to it.
            foreach (var (obj, _) in Zoo.All.Skip(there)) _before[obj] = ObjectBefore.Of(obj, Granted);
        }
    }
}
