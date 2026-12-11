using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Services;
using Spell = Majik.Core.Spells.Spell;
using Majik.Core.Zones;

namespace Majik.TestSupport;

/// <summary>Arrange an already announced choice for a unit test of resolution.</summary>
public static class AnnouncedXTestSupport
{
    public static ActivatedAbility WithAnnouncedX(this ActivatedAbility ability, int x)
    {
        var activation = new ActivatedAbility(ability.Source, ability.Controller, ability.Targets,
            ability.Costs, ability.Effects, ability.TargetRequests)
        {
            ChosenX = x,
        };
        activation.KeepTargetsOf(ability);
        return activation;
    }

    public static void EnterFromSpell(this ZoneService zones, ICard card, Player controller, int? x)
    {
        var spell = new Spell(card, controller) { ChosenX = x };
        zones.MoveResolvedSpellAsync(spell, ZoneType.Battlefield,
            ResolutionContext.For(controller, new Majik.Core.Players.Agents.ScriptedAgent(), null, null), attachment: null).GetAwaiter().GetResult();
    }

    public static TriggeredAbility WithCastX(this TriggeredAbility trigger, int x)
    {
        trigger.RestoreFiring(trigger.Firing with { CastX = x });
        return trigger;
    }
}
