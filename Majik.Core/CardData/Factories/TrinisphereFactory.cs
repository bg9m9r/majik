using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Trinisphere
/// (Darksteel — Artifact {3}).
///
/// Oracle text:
///   "As long as Trinisphere is untapped, each spell that would cost less
///    than three mana to cast costs three mana to cast. (Spells with mana
///    cost less than three with any colored mana symbols in their mana
///    costs cost three mana to cast.)"
///
/// ## Implementation
///
/// ### Cost floor at three (CR 601.2f)
/// Wired as a <see cref="SpellCostMinimumAbility"/> with a minimum total of
/// three. Coloured pips count toward the total, so {U}{U} costs {1}{U}{U}.
/// Symmetric: <see cref="CostReduction.GetEffectiveCost(ICard, Player,
/// IEnumerable{Player}?)"/> scans every player's battlefield.
////// ### Untapped gate (printed conditional)
/// The minimum's predicate reads <see cref="Permanent.IsTapped"/> on each
/// evaluation, so a tapped Trinisphere sets no minimum (Voltaic Key).
///
/// ### Applies last (CR 601.2f)
/// The rider is a <see cref="SpellCostMinimumAbility"/>, not an increase:
/// it applies to the total after the mana cost, additional costs (kicker),
/// every increase and every reduction. Lightning Bolt with Ruby Medallion
/// costs {2}{R}; a kicked Burst Lightning ({R} plus {4}) is unchanged. An
/// alternative cost is the base like the mana cost (CostReduction.TotalCost,
/// issue 3779): evoking Solitude by exiling a white card costs {3}.
///
/// ## Not modelled
/// - X spells: the chosen X is added after the cost calculation, so the
///   minimum skips spells with {X} in their cost (issue 3803).
/// </summary>
[CardName("Trinisphere")]
public static class TrinisphereFactory
{
    public const string CardName = "Trinisphere";
    public const string PrintedManaCost = "{3}";

    /// <summary>
    /// Construct Trinisphere with the correct card shape — an Artifact {3}
    /// with the untapped-gated cost-floor rider attached as static metadata.
    /// Suitable for shape / dispatcher tests and for production use (no
    /// live continuous-effects registration needed for the cost rider).
    /// </summary>
    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Artifact(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 601.2f — "As long as Trinisphere is untapped, each spell that
        // would cost less than three mana to cast costs three mana to cast."
        // A minimum on the total cost, applied after every increase,
        // reduction and additional cost (kicker), not an increase. The
        // closure reads IsTapped at evaluation time, so a tapped Trinisphere
        // sets no minimum.
        var self = card;
        Permanent source = self;
        card.AddAbility(new SpellCostMinimumAbility(
            predicate: _ => !source.IsTapped,
            minimumTotal: 3,
            description: "As long as Trinisphere is untapped, each spell that would cost less than three mana to cast costs three mana to cast."));

        return card;
    }
}
