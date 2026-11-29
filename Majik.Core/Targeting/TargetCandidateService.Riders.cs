using System;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Spells;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    /// <summary>Which kinds of stack object a description names: "spell",
    /// "activated ability", "triggered ability" ("activated or triggered
    /// ability" names both; "spell or ability" names all three). Null when it
    /// names no ability.</summary>
    internal static (bool Spell, bool Activated, bool Triggered)? StackKinds(string d)
    {
        var anyAbility = d.Contains("spell or ability");
        var activated = anyAbility || d.Contains("activated ability") || d.Contains("activated or triggered ability");
        var triggered = anyAbility || d.Contains("triggered ability");
        if (!activated && !triggered) return null;
        return (d.Contains("spell"), activated, triggered);
    }

    private static bool IsStackKind(object o, string? description)
    {
        if (StackKinds((description ?? string.Empty).ToLowerInvariant()) is not { } k) return false;
        return o switch
        {
            ISpell => k.Spell,
            IActivatedAbility => k.Activated,
            ITriggeredAbility => k.Triggered,
            _ => false,
        };
    }

    private static readonly Regex ManaValueRider = new(
        @"spell with mana value (\d+)(?: or (less|greater|more))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>CR 202.3 / 105.2c — riders a description puts on a spell
    /// target: "with mana value N [or less / or greater]" and "colorless
    /// spell". Null when there are none.</summary>
    internal static Func<ISpell, bool>? SpellRider(string? description)
    {
        var d = (description ?? string.Empty).ToLowerInvariant();
        Func<ISpell, bool>? rider = null;
        var m = ManaValueRider.Match(d);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var n))
        {
            var cmp = m.Groups[2].Value;
            rider = s => cmp switch
            {
                "less" => SpellManaValue(s) <= n,
                "greater" or "more" => SpellManaValue(s) >= n,
                _ => SpellManaValue(s) == n,
            };
        }
        if (d.Contains("colorless spell"))
        {
            var before = rider;
            rider = s => (before?.Invoke(s) ?? true) && CardColors.GetColors(s.Card).Count == 0;
        }
        return rider;
    }

    /// <summary>CR 202.3 — a spell's mana value: its mana cost, with X as
    /// announced (CR 202.3e).</summary>
    private static int SpellManaValue(ISpell spell) => spell.Card is Card c
        ? c.ManaCostValue.TotalValue + (c.PendingCastX ?? 0)
        : Majik.Core.ValueObjects.ManaCost.Parse(spell.Card.ManaCost).TotalValue;
}