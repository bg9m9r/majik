using System.Linq;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Ghostly Prison (Champions of Kamigawa).
///
/// Enchantment — {2}{W}. Oracle text:
///   "Creatures can't attack you unless their controller pays {2} for each
///    creature they control that's attacking you."
///
/// This is the canonical attack-tax paywall (CR 508.1g). While it is on the
/// battlefield, a <see cref="PayPerAttackerRestriction.FlatMana"/> (flat {2}
/// per attacker, protecting its controller) is on the game's attack
/// restrictions (<see cref="GameServices.AttackRestrictions"/>, through
/// <see cref="CardBuildContext.WhileOnBattlefield"/>). <see cref="CombatFlow"/>
/// charges the {2} per attacker right after attackers are declared; an
/// attacker whose controller can't or won't pay is un-declared (CR 508.1g).
/// </summary>
[CardName("Ghostly Prison")]
public static class GhostlyPrisonFactory
{
    public const string CardName = "Ghostly Prison";
    public const string PrintedManaCost = "{2}{W}";

    /// <summary>The card shape only: the tax goes on a detached game that
    /// nobody plays. A game builds the card through <see cref="Create(CardBuildContext)"/>.</summary>
    public static Enchantment Create(Player owner) =>
        Create(new CardBuildContext(owner, null, GameBuilder.BuildDetached().Services));

    /// <summary>#3728 — the deck-build entry point: the tax goes on the game's
    /// attack restrictions while the enchantment is on the battlefield.</summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return AttackTaxPaywallBuilder.BuildFlat(ctx, CardName, PrintedManaCost, genericPerAttacker: 2);
    }
}
