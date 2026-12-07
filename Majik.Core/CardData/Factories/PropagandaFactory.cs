using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Propaganda (Tempest).
///
/// Enchantment — {2}{U}. Oracle text:
///   "Creatures can't attack you unless their controller pays {2} for each
///    creature they control that's attacking you."
///
/// Mechanically identical to Ghostly Prison — the attack-tax paywall (CR
/// 508.1g, flat {2} per attacker on the controller). See
/// <see cref="AttackTaxPaywallBuilder"/> and <see cref="GhostlyPrisonFactory"/>.
/// </summary>
[CardName("Propaganda")]
public static class PropagandaFactory
{
    public const string CardName = "Propaganda";
    public const string PrintedManaCost = "{2}{U}";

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
