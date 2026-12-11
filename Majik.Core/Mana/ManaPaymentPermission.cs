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
    private readonly ManaCost _output;
    private readonly int _life;

    public ManaPaymentPermission(Player payer, string name, ManaCost output, int life) : base(name)
    {
        _output = output;
        _life = life;
        Configure(payer);
    }

    private ManaPaymentPermission(ManaPaymentPermission source, Player payer) : base(source)
    {
        _output = source._output;
        _life = source._life;
        RemoveAbility(source.Abilities.Single());
        Configure(payer);
    }

    public ManaPaymentPermission CopyFor(Player payer) => new(this, payer);

    private void Configure(Player payer)
    {
        ChangeOwner(payer);
        ChangeController(payer);
        AddAbility(new ManaAbility(this, payer, _output,
            () => payer.ManaPaymentPermissions.Contains(this), ManaAbilityCosts.PayLife(_life), tapsAsCost: false));
    }
}
