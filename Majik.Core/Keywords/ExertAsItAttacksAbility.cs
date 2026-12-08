using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.43d — "You may exert [this creature] as it attacks" is a static
/// ability that gives an optional cost to attack (CR 508.1g). The attacking
/// player chooses whether to pay it as the creature is declared as an
/// attacker; the declaration (<see cref="Majik.Core.Combat.CombatFlow"/>)
/// asks and pays it through <see cref="ExertAction"/>. It is not a triggered
/// ability and does not use the stack: nobody can respond to the exertion.
/// <para>
/// A "When you do" printed in the same paragraph is a triggered ability linked
/// to it (CR 607.2h): it triggers only when this cost was paid, goes on the
/// stack with the other abilities that triggered on the declaration (CR
/// 508.1m, 603.3), and chooses its targets then.
/// </para>
/// </summary>
public sealed class ExertAsItAttacksAbility : IStaticAbility
{
    private readonly IReadOnlyList<IEffect>? _whenYouDo;
    private readonly Func<Permanent, Player, IReadOnlyList<TargetRequest>>? _targets;
    private int _exertedOnTurn = -1;

    /// <param name="source">The permanent with the ability.</param>
    /// <param name="controller">Its controller as it was built.</param>
    /// <param name="description">The printed sentence(s).</param>
    /// <param name="intent">What the linked ability does, for a bot's answer.</param>
    /// <param name="whenYouDo">The effects of the linked "When you do" ability;
    /// null when the card prints none. They read the resolving ability
    /// (<see cref="ResolutionContext.Source"/>, its controller, its targets).</param>
    /// <param name="whenYouDoTargets">The targets of the linked ability, for the
    /// permanent and the player who exerted it (CR 603.3d: chosen as it is put
    /// on the stack).</param>
    /// <param name="onlyIfNotExertedThisTurn">"If this creature hasn't been
    /// exerted this turn, you may exert it as it attacks."</param>
    public ExertAsItAttacksAbility(
        Permanent source,
        Player controller,
        string description,
        BotIntent intent = BotIntent.None,
        IReadOnlyList<IEffect>? whenYouDo = null,
        Func<Permanent, Player, IReadOnlyList<TargetRequest>>? whenYouDoTargets = null,
        bool onlyIfNotExertedThisTurn = false)
    {
        Permanent = source ?? throw new ArgumentNullException(nameof(source));
        Controller = controller ?? throw new ArgumentNullException(nameof(controller));
        Description = description ?? throw new ArgumentNullException(nameof(description));
        Intent = intent;
        _whenYouDo = whenYouDo;
        _targets = whenYouDoTargets;
        OnlyIfNotExertedThisTurn = onlyIfNotExertedThisTurn;
    }

    /// <summary>The permanent with the ability.</summary>
    public Permanent Permanent { get; }

    public object Source => Permanent;

    public Player Controller { get; }

    public string Description { get; }

    /// <summary>What the linked ability does, for a bot's answer.</summary>
    public BotIntent Intent { get; }

    /// <summary>The cost is offered only while the permanent has not been
    /// exerted through this ability this turn.</summary>
    public bool OnlyIfNotExertedThisTurn { get; }

    /// <summary>Whether the cost may be chosen in the declaration of turn
    /// <paramref name="turnNumber"/>.</summary>
    public bool MayBePaid(int turnNumber) =>
        IsActive() && !(OnlyIfNotExertedThisTurn && _exertedOnTurn == turnNumber);

    /// <summary>The cost was paid in turn <paramref name="turnNumber"/>: the
    /// linked ability that now triggers, or null when the card prints none.</summary>
    public ITriggeredAbility? Paid(Player player, int turnNumber)
    {
        _exertedOnTurn = turnNumber;
        // CR 603.12 — its source and controller are the permanent and the
        // player who paid the cost.
        return _whenYouDo is null
            ? null
            : ReflexiveTrigger.Create(Permanent, player, Description, _whenYouDo, _targets?.Invoke(Permanent, player));
    }

    public bool IsActive() => Permanent.Zone == ZoneType.Battlefield;

    public void ApplyEffect()
    {
        // Nothing continuous: the ability is read by the declaration of attackers.
    }
}
