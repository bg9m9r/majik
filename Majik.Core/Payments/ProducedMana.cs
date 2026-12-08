using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Payments;

/// <summary>
/// The mana abilities a payment activated (CR 605.3a). When the payment then
/// turns out illegal, <see cref="Reverse"/> undoes them (CR 732.1): every
/// permanent the step tapped (the sources, and a creature Springleaf Drum's
/// cost tapped) is untapped, and the units of mana the sources added leave the
/// pool. Not reversed: a source sacrificed for its mana stays in the graveyard
/// with its mana floating, and life paid for mana is not given back (#3759).
/// </summary>
internal sealed class ProducedMana(
    Player payer,
    IReadOnlyList<(IManaAbility Ability, ManaCost Produced)> produced,
    IReadOnlyList<Permanent> untappedBefore)
{
    public void Reverse()
    {
        foreach (var (ability, made) in produced)
        {
            // Only a source that is still there is reversed; a source
            // sacrificed for mana (Wild Cantor, a Treasure) cannot be, and its
            // mana stays.
            if (ability.Source is not Permanent source || source.Zone != Zones.ZoneType.Battlefield) continue;
            if (!untappedBefore.Contains(source)) continue;
            payer.TakeBackMana(Services.ManaAbilityActivator.UnitsOf(ability, made));
        }

        // Untap everything the mana step tapped: the sources, and a permanent a
        // mana ability's own cost tapped (the creature Springleaf Drum taps).
        foreach (var permanent in untappedBefore)
        {
            if (permanent.Zone == Zones.ZoneType.Battlefield) permanent.ReverseTap(); // CR 732.1: reversed, not untapped
        }
    }
}
