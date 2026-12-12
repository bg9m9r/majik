using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.Costs;

/// <summary>Sacrifice objects the payer controls (CR 701.21a).</summary>
public class SacrificeFilteredCost : IChoosePermanentToSacrificeCost, IAdditionalCost,
    IRebindableCost, IObjectSelectionCost
{
    private readonly ObjectFilter _filter;
    private readonly int _count;
    private readonly ObjectCostGroup? _group;
    private readonly ICard? _source;
    private readonly Func<Permanent, bool>? _legacy;
    private readonly Permanent? _exclude;
    private ObjectCostSelection? _selection;
    private IReadOnlyList<Permanent>? _targets;
    private ImmutableArray<PaidObject> _paid;
    internal PaidObjectView? LastPaid => _paid.IsDefaultOrEmpty ? null : _paid[0].View;

    public SacrificeFilteredCost(ObjectFilter filter, int count, string description, ICard? source = null,
        ObjectCostGroup? group = null)
    {
        _filter = filter;
        _count = count;
        _group = group;
        _source = source;
        Source = source as Permanent;
        Description = description;
        _selection = new(ObjectCostAction.Sacrifice, filter, count, source, group);
    }

    public SacrificeFilteredCost(Func<Permanent, bool> filter, string description, IEventBus? eventBus = null,
        Permanent? excludeSelf = null)
    {
        _filter = ObjectFilter.Any;
        _count = 1;
        _legacy = filter ?? throw new ArgumentNullException(nameof(filter));
        _exclude = excludeSelf;
        Description = description;
    }

    internal ObjectCostSelection Selection => _selection ??= new(ObjectCostAction.Sacrifice, _filter, _count,
        Source ?? _exclude, _group, p => !ReferenceEquals(p, _exclude) && _legacy!(p));
    ObjectCostSelection IObjectSelectionCost.Selection => Selection;
    ImmutableArray<PaidObject> IObjectSelectionCost.PaidObjects => _paid;

    public Permanent? Source { get; init; }
    public int SacrificeCount => _count;
    public string Description { get; }
    public Permanent? Sacrificed { get; private set; }

    public Permanent? Target
    {
        get => Targets?.FirstOrDefault();
        set => Targets = value is null ? null : [value];
    }

    public IReadOnlyList<Permanent>? Targets
    {
        get => _targets;
        set
        {
            _targets = value;
            Selection.Choose(value is { Count: > 0 } ? value : null, fallbackIfInvalid: true);
        }
    }

    public void ChoosePermanent(Permanent? permanent) => Target = permanent;
    public void ChoosePermanents(IReadOnlyList<Permanent> chosen)
    {
        _targets = chosen;
        Selection.Choose(chosen.Count > 0 ? chosen : null);
    }
    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player is null ? [] : Selection.Candidates(player).Cast<Permanent>().ToList();
    public bool CanPay(Player player) => Selection.CanPay(player);

    public void Pay(Player player) => PayCore(player);

    private void PayCore(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!CanPay(player)) throw new InvalidOperationException($"Cannot pay {Description}: not enough eligible permanents.");
        var (picks, paid) = Selection.Take(player, Description, allowDefault: true);
        SacrificeCostHelper.Sacrifice(Selection.PaymentBy(player), picks);
        _paid = paid;
        _targets = picks.Cast<Permanent>().ToList();
        Sacrificed = _targets.FirstOrDefault();
    }

    bool IAdditionalCost.Pay(Player caster)
    {
        PayCore(caster);
        return true;
    }

    public ICost RebindTo(object oldSource, object newSource)
    {
        if (_legacy is null)
            return ReferenceEquals(_source, oldSource) && newSource is ICard rebound
                ? new SacrificeFilteredCost(_filter, _count,
                    Description.Replace($"other than {_source!.Name}", $"other than {rebound.Name}", StringComparison.Ordinal),
                    rebound, _group) : this;
        if (!ReferenceEquals(Source, oldSource) && !ReferenceEquals(_exclude, oldSource)) return this;
        return new SacrificeFilteredCost(_legacy, Description,
            excludeSelf: ReferenceEquals(_exclude, oldSource) ? newSource as Permanent : _exclude)
        {
            Source = ReferenceEquals(Source, oldSource) ? newSource as Permanent : Source,
        };
    }

    public static SacrificeFilteredCost Artifact(Permanent? excludeSource = null, bool requireNontoken = false, IEventBus? eventBus = null) =>
        new((requireNontoken ? ObjectFilter.Is(CardType.Artifact) & !ObjectFilter.Token : ObjectFilter.Is(CardType.Artifact))
            & (excludeSource is null ? ObjectFilter.Any : ObjectFilter.Other), 1,
            requireNontoken ? "sacrifice a nontoken artifact" : "sacrifice an artifact", excludeSource);

    public static SacrificeFilteredCost AnotherCreature(Permanent source, IEventBus? eventBus = null) =>
        new(ObjectFilter.Other & ObjectFilter.Is(CardType.Creature), 1, $"sacrifice a creature other than {source.Name}", source);

    public static SacrificeFilteredCost ACreature(Permanent source, IEventBus? eventBus = null) =>
        new(ObjectFilter.Is(CardType.Creature), 1, "sacrifice a creature", source);

    public static SacrificeFilteredCost AnotherCreatureOrBlood(Permanent source, IEventBus? eventBus = null) =>
        new((ObjectFilter.Is(CardType.Creature) & ObjectFilter.Other) | (ObjectFilter.Is(CardSubtype.Blood) & ObjectFilter.Token),
            1, $"sacrifice a creature other than {source.Name} or a Blood token", source);

    public static SacrificeFilteredCost TwoArtifacts(Permanent? excludeSource = null, IEventBus? eventBus = null) =>
        new(ObjectFilter.Is(CardType.Artifact) & (excludeSource is null ? ObjectFilter.Any : ObjectFilter.Other),
            2, excludeSource is null ? "sacrifice two artifacts" : $"sacrifice two artifacts other than {excludeSource.Name}", excludeSource);

    public static SacrificeFilteredCost Nonland(int count, IEventBus? eventBus = null, ICard? source = null) =>
        new(!ObjectFilter.Is(CardType.Land), count, $"sacrifice {count} nonland permanents", source);

    public static SacrificeFilteredCost TwoFoods(IEventBus? eventBus = null) =>
        new(ObjectFilter.Is(CardSubtype.Food), 2, "sacrifice two Foods");

    public static SacrificeFilteredCost ForToken(IEventBus? eventBus = null) =>
        new(ObjectFilter.Token, 1, "sacrifice a token");

    public static SacrificeFilteredCost ForSubtype(CardSubtype subtype, IEventBus? eventBus = null) =>
        new(ObjectFilter.Is(subtype), 1, $"sacrifice a {subtype}");

}
