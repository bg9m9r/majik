using Majik.Core.Mana;
using Majik.Core.ValueObjects;

namespace Majik.Core.Definitions;

public abstract partial record EffectDef
{
    /// <summary>CR 605.3a, 514.2. Until cleanup, the controller may pay life
    /// for mana whenever they could activate a mana ability.</summary>
    public sealed record PayLifeForManaUntilEndOfTurn(int Life, string Output) : EffectDef
    {
        internal override Cards.BotIntent Intent => Cards.BotIntent.Ramp;

        internal override ValueTask Resolve(EffectContext context)
        {
            var payer = context.Controller;
            payer.GrantManaPaymentPermission(new ManaPaymentPermission(payer,
                context.Source?.Name ?? "Life payment", ManaCost.Parse(Output), Life));
            return ValueTask.CompletedTask;
        }
    }
}
