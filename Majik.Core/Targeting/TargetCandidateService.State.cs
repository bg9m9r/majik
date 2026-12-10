using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    private static readonly CardSubtype[] OutlawSubtypes =
    {
        CardSubtype.Assassin, CardSubtype.Mercenary, CardSubtype.Pirate, CardSubtype.Rogue, CardSubtype.Warlock,
    };

    /// <summary>
    /// #4369 — CR 115.1: the riders of a target's own words that name its
    /// status or a grouping word rather than a colour or type: "tapped" /
    /// "untapped" (CR 110.5), "attacking" / "blocking" (CR 506.4), "face-down"
    /// (CR 708.2), "historic" (artifact, legendary or Saga, CR 700.6), "outlaw"
    /// / "non-outlaw" (Assassin, Mercenary, Pirate, Rogue or Warlock)
    /// and "with a kicker ability" (CR 702.33). A permanent's status and
    /// subtypes are its current ones (CR 613).
    /// </summary>
    private static bool MeetsStateRiders(object o, ICard c, string? description)
    {
        var phrase = TargetNounPhrase(description);
        var words = Word.Matches(phrase).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var p = o as Permanent;

        if (p is not null)
        {
            if (words.Contains("snow") && !p.GetEffectiveSupertypes().Contains(CardSupertype.Snow)) return false;
            if (words.Contains("noncommander") && p.Owner?.Game?.Commanders.IsCommander(p) == true) return false;
            if (words.Contains("modified") && !p.Counters.HasAny && !p.Attachments.Any(a =>
                CurrentTypes.HasSubtype(a, CardSubtype.Equipment) || (CurrentTypes.HasSubtype(a, CardSubtype.Aura)
                    && ReferenceEquals(a.Controller, p.Controller)))) return false;
            if (description?.Contains("with another Aura attached to it", StringComparison.OrdinalIgnoreCase) == true
                && !p.Attachments.Any(a => CurrentTypes.HasSubtype(a, CardSubtype.Aura))) return false;
            if (words.Contains("tapped") && !p.IsTapped) return false;
            if (words.Contains("untapped") && p.IsTapped) return false;
            if (words.Contains("face-down") && !p.IsFaceDown) return false;
            var attacking = words.Contains("attacking");
            var blocking = words.Contains("blocking");
            if (attacking || blocking)
            {
                var combat = Majik.Core.Combat.CombatStatus.Of(p);
                var inCombat = combat is not null
                    && ((attacking && combat.IsAttacking(p)) || (blocking && combat.IsBlocking(p)));
                if (!inCombat) return false;
            }
        }

        if (words.Contains("historic")
            && !(CurrentTypes.HasType(c, CardType.Artifact) || c.HasSupertype(CardSupertype.Legendary) || HasSubtypeNow(c, CardSubtype.Saga)))
            return false;
        if (words.Contains("outlaw") && !OutlawSubtypes.Any(st => HasSubtypeNow(c, st))) return false;
        if ((words.Contains("non-outlaw") || words.Contains("nonoutlaw")) && OutlawSubtypes.Any(st => HasSubtypeNow(c, st)))
            return false;

        var d = (description ?? string.Empty).ToLowerInvariant();
        if (d.Contains("with a kicker ability") && !Majik.Core.CardData.KickerAbilityDetector.HasKickerAbility(c))
            return false;
        return true;
    }

    private static bool HasSubtypeNow(ICard c, CardSubtype st) =>
        c is Permanent { ActiveEffects: { } fx } p ? fx.Compute(p).Subtypes.Contains(st) : CurrentTypes.HasSubtype(c, st);

    /// <summary>
    /// #4369 — CR 115.7: "target spell or ability with a single target"
    /// (Spellskite, Hydroelectric Specimen): a spell or ability on the stack
    /// that targets exactly one object or player, however many times. True
    /// for a description without the rider.
    /// </summary>
    private static bool MeetsSingleTargetRider(object o, string? description)
    {
        if (!(description ?? string.Empty).ToLowerInvariant().Contains("with a single target")) return true;
        IEnumerable<object>? chosen = Majik.Core.Stack.StackEntry.Unwrap(o) switch
        {
            Majik.Core.Spells.Spell s => s.ChosenTargets,
            Majik.Core.Abilities.ActivatedAbility a => a.ChosenTargets.SelectMany(t => t),
            Majik.Core.Abilities.TriggeredAbility t => t.ChosenTargets.SelectMany(x => x),
            _ => null,
        };
        if (chosen is null) return false;
        return Flatten(chosen).Distinct(ReferenceEqualityComparer.Instance).Count() == 1;
    }

    private static IEnumerable<object> Flatten(IEnumerable<object> items)
    {
        foreach (var item in items)
        {
            if (item is IEnumerable nested and not string)
                foreach (var inner in Flatten(nested.Cast<object>())) yield return inner;
            else if (item is not null) yield return item;
        }
    }

    /// <summary>
    /// CR 601.2b — the X announced for the spell being cast, read for a
    /// "mana value X" rider: X is announced before targets are chosen
    /// (601.2c). Null when no spell is being cast or it has no X yet.
    /// </summary>
    private static int? AnnouncedX(Majik.Core.Game.GameContext ctx, Majik.Core.Players.Player caster)
    {
        var cast = ctx.Stack.BeingCast.LastOrDefault(b => ReferenceEquals(b.Caster, caster));
        return (cast?.Card as Card)?.PendingCastX;
    }

    private static readonly System.Text.RegularExpressions.Regex DifferentManaValues = new(
        @"\b(?:with|each\s+(?:have|has|with)\s+a)\s+different\s+mana\s+values?\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// #4369 — CR 601.2c: <paramref name="picks"/> with the repeats a rider on
    /// the chosen targets together forbids removed, keeping the first of each:
    /// "any number of target creature cards ... with different mana value"
    /// (Agadeem's Awakening) takes at most one card of each mana value.
    /// Returns <paramref name="picks"/> itself when nothing is removed.
    /// </summary>
    public static IReadOnlyList<object> WithoutSetRiderRepeats(IReadOnlyList<object> picks, string? description)
    {
        ArgumentNullException.ThrowIfNull(picks);
        if (!DifferentManaValues.IsMatch(description ?? string.Empty)) return picks;
        var seen = new HashSet<int>();
        var kept = picks.Where(o => CardOf(o) is not { } c || seen.Add(CardManaValueOf(c))).ToList();
        return kept.Count == picks.Count ? picks : kept;
    }

    private static int CardManaValueOf(ICard c) =>
        c is Card card ? card.ManaCostValue.TotalValue : Majik.Core.ValueObjects.ManaCost.Parse(c.ManaCost).TotalValue;
}
