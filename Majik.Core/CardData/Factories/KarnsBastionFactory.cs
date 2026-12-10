using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Karn's Bastion (War of the Spark).
///
/// Land. Oracle text:
///   "{T}: Add {C}.
///    {4}, {T}: Proliferate. (Choose any number of permanents and/or
///    players, then give each another counter of each kind already
///    there.)"
///
/// ## Implemented (v1)
/// - Plain Land identity (no printed supertypes/subtypes — Karn's Bastion
///   is just a "Land", no basic-land subtype).
/// - <b>{T}: Add {C}</b> — vanilla <see cref="ManaAbility"/> (CR 605.1,
///   no stack). Same shape as
///   <see cref="MutavaultFactory"/>'s mana ability.
/// - <b>{4}, {T}: Proliferate</b> — wired as an
///   <see cref="ActivatedAbility"/> with a <see cref="ManaCostCost"/> of
///   <c>{4}</c> plus a tap <see cref="AdditionalCost"/>. Resolution runs
///   the engine's one proliferate primitive,
///   <see cref="Majik.Core.Primitives.Proliferate"/> (CR 701.34): the
///   controller chooses any number of permanents and players with counters,
///   and each gets one more counter of each kind it has.
/// </summary>
[CardName("Karn's Bastion")]
public static class KarnsBastionFactory
{
    public const string CardName = "Karn's Bastion";

    /// <summary>
    /// Construct Karn's Bastion as a plain Land. The mana ability and the
    /// {4}, {T}: Proliferate activated ability are both attached for
    /// shape; the activated ability's resolution delegates to the
    /// existing proliferate primitive.
    /// </summary>
    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = new Land(
            CardName,
            supertypes: null,
            subtypes: null);
        Permanent abilitySource = land;
        land.SetOwner(owner);
        land.SetController(owner);

        // ----------------------------------------------------------------
        // {T}: Add {C}
        // CR 605.1 — mana abilities do not use the stack.
        // ----------------------------------------------------------------
        land.AddAbility(new ManaAbility(land, owner, ManaCost.Parse("C")));

        // ----------------------------------------------------------------
        // {4}, {T}: Proliferate.
        // CR 602 — ordinary activated ability (uses the stack); the cost
        // is {4} mana plus the tap symbol. Resolution runs the proliferate
        // primitive (CR 701.34).
        // ----------------------------------------------------------------
        var proliferateEffect = new Majik.Core.Primitives.ProliferateEffect(
            $"{CardName}: proliferate (CR 701.34)",
            () => abilitySource.Controller ?? owner);

        land.AddAbility(new ActivatedAbility(
            source: land,
            controller: owner,
            costs: new ICost[]
            {
                new ManaCostCost("{4}"),
                AdditionalCost.Tap(land),
            },
            effects: new IEffect[] { proliferateEffect }));

        return land;
    }
}
