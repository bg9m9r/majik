using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

/// <summary>CR 605.3a, 514.2. A resolving spell can permit a life payment
/// at mana-ability timing until cleanup. The permission keeps its own payment
/// identity even if the spell card changes zones.</summary>
internal sealed class ManaPaymentPermission : Card
{
    public ManaPaymentPermission(Player payer, string name, ManaCost output, int life) : base(name) =>
        Configure(payer, output, life);

    private ManaPaymentPermission(ManaPaymentPermission source, Player payer) : base(source)
    {
        var ability = source.Abilities.OfType<IManaAbility>().Single();
        RemoveAbility(ability);
        Configure(payer, ability.ManaGenerated, ability.ExtraCost!.Life);
    }

    public ManaPaymentPermission CopyFor(Player payer) => new(this, payer);

    private void Configure(Player payer, ManaCost output, int life)
    {
        ChangeOwner(payer);
        ChangeController(payer);
        AddAbility(new ManaAbility(this, payer, output,
            ManaRead.Cost(() => payer.ManaPaymentPermissions.Contains(this)), ManaAbilityCosts.PayLife(life), tapsAsCost: false));
    }
}
