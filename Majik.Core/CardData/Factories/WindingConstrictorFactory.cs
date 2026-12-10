using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Winding Constrictor (Aether Revolt, {B}{G}).
///
/// Creature — Snake 2/2. Oracle text:
///   "If one or more counters would be put on an artifact or creature you
///    control, that many plus one of each of those kinds of counters are
///    put on that permanent instead.
///    If you would get one or more counters, you get that many plus one of
///    each of those kinds of counters instead."
///
/// ## Shape source
///
/// Card identity (name, {B}{G}, 2/2, Creature — Snake) is loaded from
/// <c>Majik.Core/CardData/Cards/winding-constrictor.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/>. The replacement behaviour is wired in
/// code below.
///
/// ## Implementation
///
/// Winding Constrictor is the generalization of <see cref="HardenedScalesFactory"/>
/// (whose doc comment names this card): a CR 614 / CR 121.2 replacement on
/// counter placement. Where Hardened Scales is scoped to +1/+1 counters on
/// creatures, Winding Constrictor applies to <b>any</b> kind of counter
/// ("that many plus one of each of those kinds") on an <b>artifact or
/// creature</b> you control.
///
/// The implementation intercepts <see cref="CounterAddIntent"/> routed through
/// <see cref="Majik.Core.Services.CountersService.Add"/> and bumps the amount
/// by one whenever:
///   - Winding Constrictor is on the battlefield (the source's <c>Zone</c>);
///   - the intent already carries one or more counters (the printed "one or
///     more" floor — CR 614 only replaces an actual would-be placement);
///   - the target permanent is an artifact or creature (CR 205.3 type check);
///     and
///   - the target is controlled by Winding Constrictor's controller
///     ("you control").
///
/// Because <see cref="CounterAddIntent"/> carries the concrete
/// <see cref="Counters.CounterType"/>, the per-intent +1 is automatically
/// "of that kind" — a +1/+1 placement gets +1 more +1/+1, a charge placement
/// gets +1 more charge, etc. Multiple Constrictors / Hardened Scales each fire
/// once per intent (CR 616.1c), stacking additively.
///
/// ## Caller integration
///
/// Counter placement must route through
/// <see cref="Majik.Core.Services.CountersService.Add"/> for the bump to fire,
/// same contract as Hardened Scales / Doubling Season. The single-arg
/// <see cref="Create(Player)"/> overload registers no replacement (shape /
/// dispatch tests).
///
/// ## Player counters
///
/// The second ability ("If you would get one or more counters, you get that
/// many plus one of each of those kinds of counters instead") is the same
/// shape over <see cref="PlayerCounterAddIntent"/>.
/// </summary>
[CardName("Winding Constrictor")]
public static class WindingConstrictorFactory
{
    public const string CardName = "Winding Constrictor";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("winding-constrictor");

    /// <summary>
    /// Constructs a Winding Constrictor with card identity only — no
    /// replacement registered. Suitable for shape / dispatcher tests.
    /// </summary>
    public static Creature Create(Player owner)
        => Create(owner, replacements: null);

    /// <summary>The real game's build (#4006): the replacement effects of this permanent's static abilities are held on the game's bus while it is on the battlefield (CR 611.3a, 614).</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsWhileOnBattlefield(bus => Create(ctx.Owner, bus));
    }

    /// <summary>
    /// Constructs a Winding Constrictor. When <paramref name="replacements"/>
    /// is supplied, a <see cref="WindingConstrictorAddReplacement"/> is
    /// registered so every matching <see cref="CounterAddIntent"/> routed via
    /// <see cref="Majik.Core.Services.CountersService.Add"/> gains the printed
    /// "+1 of that kind" bump.
    /// </summary>
    internal static Creature Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        Permanent source = card;
        card.SetOwner(owner);
        card.SetController(owner);

        replacements?.Register<CounterAddIntent>(new WindingConstrictorAddReplacement(card));
        // "If you would get one or more counters, you get that many plus one
        // of each of those kinds of counters instead."
        replacements?.Register<PlayerCounterAddIntent>(new ConditionalCounterAmountReplacement<PlayerCounterAddIntent>(
            card, CounterAmountChange.PlusOne, intent => ReferenceEquals(intent.Target, source.Controller)));

        return card;
    }
}

/// <summary>
/// CR 614.1a: "If one or more counters would be put on an artifact or creature
/// you control, that many plus one of each of those kinds of counters are put
/// on that permanent instead." Each kind is its own intent, so each gets one
/// more.
/// </summary>
public sealed class WindingConstrictorAddReplacement : CounterAmountReplacement<CounterAddIntent>
{
    private readonly Permanent _source;

    public WindingConstrictorAddReplacement(Permanent source)
        : base(source, CounterAmountChange.PlusOne)
    {
        _source = source;
    }

    protected override bool Covers(CounterAddIntent intent) =>
        (CurrentTypes.HasType(intent.Target, CardType.Artifact) || intent.Target.IsEffectivelyCreature())
        // CR 122.6 / 614.12 — the controller it enters under, when entering.
        && ReferenceEquals(intent.TargetController, _source.Controller);
}
