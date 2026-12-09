using Majik.Core.Counters;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 706.9 / 706.10 — "You may have this [permanent] enter as a copy of
/// [a/any creature | artifact-or-creature | land | creature-or-planeswalker
/// you control]." Watches the owning card's ETB <see cref="ZoneMoveIntent"/>
/// and, on apply, installs a copy of the chosen source onto the entering
/// permanent.
///
/// ## Riders (CR 707.9)
/// <list type="bullet">
///   <item><b>Exceptions</b> (<see cref="Options.AddTypeOnCopy"/>,
///   <see cref="Options.StripLegendary"/>)
///   — part of the copy effect (<see cref="CopyExceptions"/>, CR 707.9b).</item>
///   <item><b>Conditional entry counter</b>
///   (<see cref="Options.PlusOneCounterIfCopiedCreature"/> /
///   <see cref="Options.LoyaltyCounterIfCopiedPlaneswalker"/>) — "enters with an
///   additional +1/+1 counter if it's a creature / loyalty counter if it's a
///   planeswalker" (Spark Double). The +1/+1 counter rides through
///   <see cref="ZoneMoveIntent.PlusOneCountersOnEnter"/> so it lands after the
///   permanent is placed.</item>
///   <item><b>Enters tapped</b> (<see cref="Options.EntersTapped"/>) — Vesuva
///   "enter tapped as a copy" rides through
///   <see cref="ZoneMoveIntent.EntersTapped"/>.</item>
/// </list>
///
/// ## v1 lossy
/// - The "you may" choice is auto-yes when any candidate exists; no agent
///   prompt yet. Tests model "decline" by leaving the pool empty.
/// - Deterministic first-candidate pick (no agent picker through the
///   replacement bus yet).
/// - GraveyardAny: controller's graveyard only (Body Double's "any graveyard"
///   is lossy).
/// </summary>
public sealed class EntersAsCopyReplacement : IReplacementEffect<ZoneMoveIntent>
{
    public enum CopyPool { AnyBattlefield, BattlefieldYouControl, GraveyardAny }

    /// <summary>
    /// CR 706.9 — which permanents the copy source may be drawn from (in
    /// addition to the <see cref="CopyPool"/> zone restriction).
    /// </summary>
    public enum SourceFilter
    {
        /// <summary>Creature sources only (Clone family).</summary>
        Creature,
        /// <summary>Any artifact OR creature (Phyrexian Metamorph).</summary>
        ArtifactOrCreature,
        /// <summary>Any land (Vesuva).</summary>
        Land,
        /// <summary>A creature OR planeswalker (Spark Double).</summary>
        CreatureOrPlaneswalker,
    }

    /// <summary>
    /// Riders applied on the generalized characteristics-copy path (CR 706.2 /
    /// 706.9b / 706.9c). Defaults reproduce a plain copy with no riders.
    /// </summary>
    public sealed record Options(
        SourceFilter Filter,
        CardType? AddTypeOnCopy = null,
        bool StripLegendary = false,
        bool PlusOneCounterIfCopiedCreature = false,
        bool LoyaltyCounterIfCopiedPlaneswalker = false,
        bool EntersTapped = false,
        CopyExceptions? Except = null);

    private readonly ICard _card;
    private readonly CopyPool _pool;
    private readonly ContinuousEffectsService _effects;
    private readonly Options _options;
    private readonly bool _creatureCopierOnly;

    /// <summary>A creature that enters as a copy of a creature (Clone); a card
    /// that is no creature is not replaced by this form.</summary>
    public EntersAsCopyReplacement(
        ICard card,
        CopyPool pool,
        ContinuousEffectsService effects,
        CopyExceptions? except = null)
        : this(card, pool, effects, new Options(SourceFilter.Creature, Except: except))
    {
        _creatureCopierOnly = true;
    }

    /// <summary>
    /// "Enter as a copy of" a permanent <paramref name="options"/> allows, with
    /// its riders.
    /// </summary>
    public EntersAsCopyReplacement(
        ICard card,
        CopyPool pool,
        ContinuousEffectsService effects,
        Options options)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _pool = pool;
        _effects = effects ?? throw new ArgumentNullException(nameof(effects));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public bool OneShot => false;
    public object? Tag => this;

    /// <summary>#3929 — "you may have it enter as a copy": a player's choice.</summary>
    public bool RequiresChoice => true;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        var controller = intent.Controller ?? _card.Owner;

        if (_card is not Permanent target) return intent;
        if (_creatureCopierOnly && !CurrentTypes.HasType(target, CardType.Creature)) return intent;
        // CR 400.7 — a loyalty body from an earlier copy is not this object's.
        if (target.MdfcState is null) target.SetTransientLoyalty(null);

        var source = PickPermanentSource(controller);
        if (source == null) return intent;  // no candidate → enters as printed.

        // CR 707.2 — the copy lasts while the permanent stays on the
        // battlefield, with the source's activated and triggered abilities
        // bound to it. The "except" riders are part of the copy effect, so a
        // copy of this permanent has them too (CR 707.9b).
        CopyEffects.RegisterCopy(
            _effects,
            target,
            source,
            abilityRebind: CopyEffects.DefaultAbilityRebind,
            // The entering permanent (CR 707.9, 400.7).
            tracking: ObjectTracking.NextBattlefieldObject,
            except: Exceptions());

        // Plumb the layer service into the card so P/T / type / subtype reads
        // consult the copied characteristics (CR 613).
        target.ActiveEffects = _effects;

        // CR 706.9b — conditional extra entry counter, keyed on what we copied.
        var extraPlusOne = intent.PlusOneCountersOnEnter;
        if (_options.PlusOneCounterIfCopiedCreature && CurrentTypes.HasType(source, CardType.Creature))
        {
            extraPlusOne += 1;
        }
        // CR 707.2 / 306.5b — loyalty is a copiable value: a copy of a
        // planeswalker enters with that many loyalty counters. (A copy of a
        // flipped planeswalker back got its body from RegisterCopy above.)
        if (source.PrintedLoyalty is { } loyalty) target.SetTransientLoyalty(loyalty);

        // CR 707.9 — "an additional loyalty counter if it's a planeswalker"
        // (a real one, or a DFC flipped to its planeswalker back, CR 712.4):
        // one more counter it enters with.
        if (_options.LoyaltyCounterIfCopiedPlaneswalker
            && (CurrentTypes.HasType(source, CardType.Planeswalker) || source.IsEffectivePlaneswalker()))
        {
            intent = intent.WithExtraCounter(CounterType.Loyalty, 1);
        }

        return intent with
        {
            PlusOneCountersOnEnter = extraPlusOne,
            EntersTapped = intent.EntersTapped || _options.EntersTapped,
        };
    }

    private CopyExceptions Exceptions()
    {
        var except = _options.Except ?? new CopyExceptions();
        if (_options.AddTypeOnCopy is { } type) except = except with { AddTypes = [.. except.AddTypes ?? [], type] };
        if (_options.StripLegendary)
            except = except with { RemoveSupertypes = [.. except.RemoveSupertypes ?? [], CardSupertype.Legendary] };
        return except;
    }

    private Permanent? PickPermanentSource(Player? controller)
    {
        if (controller == null) return null;

        IEnumerable<Permanent> zone = _pool switch
        {
            CopyPool.GraveyardAny => controller.Zones.Graveyard.GetCards().OfType<Permanent>(),
            _ => controller.Zones.Battlefield.GetCards().OfType<Permanent>(),
        };

        return zone
            .Where(p => !ReferenceEquals(p, _card))
            .FirstOrDefault(p => MatchesFilter(p, _options.Filter));
    }

    private static bool MatchesFilter(Permanent p, SourceFilter filter) => filter switch
    {
        SourceFilter.Creature => CurrentTypes.HasType(p, CardType.Creature),
        SourceFilter.ArtifactOrCreature =>
            CurrentTypes.HasType(p, CardType.Artifact) || CurrentTypes.HasType(p, CardType.Creature),
        SourceFilter.Land => CurrentTypes.HasType(p, CardType.Land),
        SourceFilter.CreatureOrPlaneswalker =>
            CurrentTypes.HasType(p, CardType.Creature) || CurrentTypes.HasType(p, CardType.Planeswalker),
        _ => false,
    };
}
