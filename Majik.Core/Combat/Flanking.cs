using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

// CR 509.3d — an attacker becomes blocked by this particular creature, including
// one put onto the battlefield blocking. It need not have been declared to block.
internal sealed class AttackerBlockedByCreature(Permanent attacker, Permanent blocker, Player controller, int instances) : GameEvent
{
    public Permanent Attacker { get; } = attacker;
    public Permanent Blocker { get; } = blocker;
    public Player Controller { get; } = controller;
    public int Instances { get; } = instances;
}

/// <summary>CR 702.25 — every instance of flanking is a separate triggered ability.</summary>
internal sealed class Flanking : ITriggerCondition
{
    internal const string Keyword = "Flanking";

    private static readonly EffectDef.ModifyPt Debuff = new(new Affected.TriggeringPermanent(),
        new QuantityDef.Fixed(-1), new QuantityDef.Fixed(-1), DurationDef.UntilEndOfTurn);

    internal static void OnBlocked(TriggerManager triggers, Permanent attacker, Permanent blocker)
    {
        var instances = attacker.ActiveEffects?.CountKeywordInstances(attacker, Keyword)
            ?? attacker.Abilities.OfType<KeywordAbility>().Count(a => string.Equals(a.Keyword, Keyword, StringComparison.OrdinalIgnoreCase));
        if (instances > 0 && attacker.Controller is { } controller && !CombatAbilities.HasKeyword(blocker, Keyword))
            triggers.EvaluateTriggers(new AttackerBlockedByCreature(attacker, blocker, controller, instances));
    }

    internal static IEnumerable<TriggeredAbility> For(AttackerBlockedByCreature blocked)
    {
        for (var i = 0; i < blocked.Instances; i++)
        {
            yield return new TriggeredAbility(blocked.Attacker, blocked.Controller, new Flanking(),
                effects: [new Effect($"{blocked.Attacker.Name}: flanking", WeakenBlocker)]) { KeywordName = Keyword };
        }
    }

    public Type EventType => typeof(AttackerBlockedByCreature);

    public bool Matches(GameEvent e, ITriggeredAbility ability)
    {
        if (e is not AttackerBlockedByCreature blocked || !ReferenceEquals(ability.Source, blocked.Attacker)
            || ability is not TriggeredAbility triggered) return false;
        triggered.SetTriggeringObject(blocked.Blocker);
        return true;
    }

    private static ValueTask WeakenBlocker(ResolutionContext context) =>
        Debuff.Resolve(new EffectContext(context, context.SourceCard));
}
