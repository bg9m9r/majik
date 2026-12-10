using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Solemnity (Hour of Devotion, {2}{W}).
///
/// Enchantment. Oracle text:
///   "Players can't get counters.
///    Counters can't be put on artifacts, creatures, enchantments, or lands."
///
/// ## Implementation
///
/// Two <see cref="CounterAmountReplacement{TIntent}"/>s that put none:
/// <see cref="SolemnityCounterAddReplacement"/> over
/// <see cref="CounterAddIntent"/> (counters put on a permanent, and those it
/// would enter with, which <see cref="Services.EntryCounters"/> offers the
/// same way) and <see cref="SolemnityPlayerCounterAddReplacement"/> over
/// <see cref="PlayerCounterAddIntent"/>.
///
/// <see cref="Create(Player)"/> is shape-only and registers nothing.
///
/// ## Deferred
///
/// Effects that write <c>Permanent.Counters</c> directly are not offered to
/// the replacement bus.
/// </summary>
[CardName("Solemnity")]
public static class SolemnityFactory
{
    public const string CardName = "Solemnity";
    public const string PrintedManaCost = "{2}{W}";

    /// <summary>
    /// Construct a Solemnity card with no live wiring. Shape-only —
    /// suitable for dispatcher / structural tests.
    /// </summary>
    public static Enchantment Create(Player owner) => Create(owner, replacements: null);

    /// <summary>
    /// Construct a Solemnity card with optional replacement-bus wiring.
    /// When <paramref name="replacements"/> is supplied, both clauses are
    /// registered so they apply while Solemnity is on the battlefield.
    /// </summary>
    internal static Enchantment Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);

        if (replacements != null) Register(replacements, card);

        return card;
    }

    /// <summary>
    /// The live game's build (#3887): Solemnity's replacements are on the
    /// game's bus while it is on the battlefield (CR 611.3a).
    /// </summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner, replacements: null);
        Permanent source = card;
        ctx.WhileOnBattlefield(card, () => Register(ctx.Services.Replacements, source));
        return card;
    }

    private static Action Register(ReplacementBus replacements, Permanent card)
    {
        var counters = new SolemnityCounterAddReplacement(card);
        // "Players can't get counters" — the player-side clause (CR 614).
        // Global + symmetric: every player's poison / energy / experience /
        // generic placement is zeroed while Solemnity is on the battlefield.
        var players = new SolemnityPlayerCounterAddReplacement(card);
        replacements.Register<CounterAddIntent>(counters);
        replacements.Register<PlayerCounterAddIntent>(players);
        return () =>
        {
            replacements.Unregister<CounterAddIntent>(counters);
            replacements.Unregister<PlayerCounterAddIntent>(players);
        };
    }
}

/// <summary>
/// "Counters can't be put on artifacts, creatures, enchantments, or lands."
/// While Solemnity is on the battlefield every such placement puts none,
/// including the counters a permanent would enter with (CR 122.6). A
/// planeswalker that is none of those still gets its counters.
/// </summary>
public sealed class SolemnityCounterAddReplacement : CounterAmountReplacement<CounterAddIntent>
{
    public SolemnityCounterAddReplacement(Permanent source)
        : base(source, CounterAmountChange.None)
    {
    }

    // CR 613.1d — current types on the battlefield; printed as it enters.
    protected override bool Covers(CounterAddIntent intent) =>
        CurrentTypes.HasType(intent.Target, CardType.Artifact)
        || CurrentTypes.HasType(intent.Target, CardType.Creature)
        || CurrentTypes.HasType(intent.Target, CardType.Enchantment)
        || CurrentTypes.HasType(intent.Target, CardType.Land);
}

/// <summary>
/// "Players can't get counters." Every placement on any player puts none while
/// Solemnity is on the battlefield.
/// </summary>
public sealed class SolemnityPlayerCounterAddReplacement : CounterAmountReplacement<PlayerCounterAddIntent>
{
    public SolemnityPlayerCounterAddReplacement(Permanent source)
        : base(source, CounterAmountChange.None)
    {
    }

    protected override bool Covers(PlayerCounterAddIntent intent) => true;
}
