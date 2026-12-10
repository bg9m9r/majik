using Majik.Core.Abilities;
using Majik.Core.Counters;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 614.1c, 707.5 — "You may have this [permanent] enter as a copy of …"
/// (<see cref="EntersAsCopy"/>). As the permanent enters, its controller chooses
/// one of what the line names, or nothing, and it enters as that copy (CR 707.2)
/// with the line's exceptions (CR 707.9).
///
/// <para>The question is asked on every path that puts the card onto the
/// battlefield. Where no game is running nobody can be asked, and the first
/// candidate is taken.</para>
/// </summary>
public sealed class EntersAsCopyReplacement : IReplacementEffect<ZoneMoveIntent>
{
    private readonly ICard _card;
    private readonly EntersAsCopy _line;
    private readonly ContinuousEffectsService _effects;
    private readonly ReplacementBus _bus;

    public EntersAsCopyReplacement(
        ICard card,
        EntersAsCopy line,
        ContinuousEffectsService effects,
        ReplacementBus bus)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _line = line ?? throw new ArgumentNullException(nameof(line));
        _effects = effects ?? throw new ArgumentNullException(nameof(effects));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
    }

    /// <summary>The line as read from the card.</summary>
    public EntersAsCopy Line => _line;

    public bool OneShot => false;
    public object? Tag => this;

    /// <summary>#3929 — "you may have it enter as a copy": a player's choice.</summary>
    public bool RequiresChoice => true;

    public bool AsksOnEveryPath => true;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        if (!Offer(intent, out var target, out var controller, out var candidates)) return intent;

        ICard? chosen = candidates[0];
        // A move with no context to await through: the game asks and its thread
        // waits, as it does for an order of replacements (CR 616.1).
        _bus.AskNow?.Invoke(async ct =>
        {
            chosen = await PlayerDecisions.Of(controller)
                .Ask(Question(controller, candidates, view: null), ct).ConfigureAwait(false);
            return true;
        });
        return Enter(intent, target, chosen as Permanent);
    }

    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(
        ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
    {
        if (!Offer(intent, out var target, out var controller, out var candidates)) return intent;

        var chosen = await ctx.Decisions
            .Ask(Question(controller, candidates, ctx.Game), ctx.Ct).ConfigureAwait(false);
        return Enter(intent, target, chosen as Permanent);
    }

    private bool Offer(
        ZoneMoveIntent intent, out Permanent target, out Player controller, out IReadOnlyList<ICard> candidates)
    {
        target = (_card as Permanent)!;
        controller = (intent.Controller ?? _card.Owner)!;
        candidates = [];
        if (target is null || controller is null) return false;

        // CR 400.7 — a loyalty body from an earlier copy is not this object's.
        if (target.MdfcState is null) target.SetTransientLoyalty(null);

        candidates = [.. _line.Sources.CandidatesFor(controller, _card)];
        return candidates.Count > 0; // no candidate → enters as printed.
    }

    private ChooseOne<ICard> Question(Player controller, IReadOnlyList<ICard> candidates, GameContext? view) =>
        new(
            controller,
            new DecisionContext(DecisionReason.FromPile, $"{_card.Name} — choose what to enter as a copy of")
            {
                View = view,
                SourceName = _card.Name,
                Chooser = controller,
            },
            candidates,
            Optional: true)
        {
            // A seat that does not answer takes the first one rather than none.
            Suggested = candidates[0],
        };

    private ZoneMoveIntent Enter(ZoneMoveIntent intent, Permanent target, Permanent? source)
    {
        if (source is null) return intent; // declined.

        // CR 707.2 — the copy lasts while the permanent stays on the
        // battlefield, with the source's activated and triggered abilities
        // bound to it. The exceptions are part of the copy effect, so a copy of
        // this permanent has them too (CR 707.9b).
        CopyEffects.RegisterCopy(
            _effects,
            target,
            source,
            abilityRebind: CopyEffects.DefaultAbilityRebind,
            // The entering permanent (CR 707.9, 400.7).
            tracking: ObjectTracking.NextBattlefieldObject,
            except: _line.Except);

        // Plumb the layer service into the card so P/T / type / subtype reads
        // consult the copied characteristics (CR 613).
        target.ActiveEffects = _effects;

        // CR 707.9 — conditional extra entry counter, keyed on what was copied.
        var extraPlusOne = intent.PlusOneCountersOnEnter;
        if (_line.PlusOneCounterIfCreature && CurrentTypes.HasType(source, CardType.Creature))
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
        if (_line.LoyaltyCounterIfPlaneswalker
            && (CurrentTypes.HasType(source, CardType.Planeswalker) || source.IsEffectivePlaneswalker()))
        {
            intent = intent.WithExtraCounter(CounterType.Loyalty, 1);
        }

        return intent with
        {
            PlusOneCountersOnEnter = extraPlusOne,
            EntersTapped = intent.EntersTapped || _line.EntersTapped,
        };
    }
}
