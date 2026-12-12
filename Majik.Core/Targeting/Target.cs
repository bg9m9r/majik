using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Stack;

namespace Majik.Core.Targeting;

/// <summary>
/// Base implementation of a target.
/// </summary>
public class Target : ITarget
{
    public Guid Id { get; }
    public TargetType TargetType { get; }
    public object? TargetObject { get; }

    private Target(TargetType targetType, object? targetObject)
        : this(Majik.Core.Game.DeterministicIdScope.NewId(), targetType, targetObject)
    {
    }

    internal Target(Guid id, TargetType targetType, object? targetObject)
    {
        Id = id;
        TargetType = targetType;
        TargetObject = targetObject;
    }

    /// <summary>
    /// Create a target for a player.
    /// </summary>
    public static Target Player(Player player)
    {
        if (player == null)
        {
            throw new ArgumentNullException(nameof(player));
        }

        return new Target(TargetType.Player, player);
    }

    /// <summary>
    /// Create a target for a card.
    /// </summary>
    public static Target Card(ICard card)
    {
        if (card == null)
        {
            throw new ArgumentNullException(nameof(card));
        }

        return new Target(TargetType.Card, card);
    }

    /// <summary>
    /// Create a target for a permanent.
    /// </summary>
    public static Target Permanent(Cards.Permanent permanent)
    {
        if (permanent == null)
        {
            throw new ArgumentNullException(nameof(permanent));
        }

        return new Target(TargetType.Permanent, permanent);
    }

    /// <summary>
    /// Create a target for a spell on the stack.
    /// </summary>
    public static Target Spell(Spells.ISpell spell)
    {
        if (spell == null)
        {
            throw new ArgumentNullException(nameof(spell));
        }

        return new Target(TargetType.Spell, spell);
    }

    /// <summary>
    /// Create a target for an ability on the stack.
    /// </summary>
    public static Target Ability(Abilities.IActivatedAbility ability)
    {
        if (ability == null)
        {
            throw new ArgumentNullException(nameof(ability));
        }

        return new Target(TargetType.Ability, ability);
    }

    /// <summary>
    /// Create a target for a triggered ability on the stack (CR 115.1, 113.3:
    /// "counter target triggered ability").
    /// </summary>
    public static Target Ability(Abilities.ITriggeredAbility ability)
    {
        if (ability == null)
        {
            throw new ArgumentNullException(nameof(ability));
        }

        return new Target(TargetType.Ability, ability);
    }

    /// <summary>
    /// CR 115.1 — wrap a chosen target object of any kind: a permanent, a
    /// card in another zone, a player, a spell, or an activated or triggered
    /// ability on the stack. Null only for an object that is none of these.
    /// </summary>
    public static Target? Wrap(object obj) => obj switch
    {
        // CR 113.7 — one entry of an ability on the stack names that ability.
        Stack.StackEntry entry => Wrap(entry.Object),
        Cards.Permanent perm => Permanent(perm),
        Spells.ISpell spell => Spell(spell),
        Abilities.IActivatedAbility activated => Ability(activated),
        Abilities.ITriggeredAbility triggered => Ability(triggered),
        Cards.ICard card => Card(card),
        Players.Player player => Player(player),
        _ => null,
    };

    /// <summary>
    /// Get the player target, or null if not a player target.
    /// </summary>
    public Player? GetPlayer()
    {
        return TargetType == TargetType.Player ? TargetObject as Player : null;
    }

    /// <summary>
    /// Get the card target, or null if not a card target.
    /// </summary>
    public ICard? GetCard()
    {
        return TargetType == TargetType.Card || TargetType == TargetType.Permanent ? TargetObject as ICard : null;
    }

    /// <summary>
    /// Get the permanent target, or null if not a permanent target.
    /// </summary>
    public Cards.Permanent? GetPermanent()
    {
        return TargetType == TargetType.Permanent ? TargetObject as Cards.Permanent : null;
    }

    /// <summary>
    /// Get the spell target, or null if not a spell target.
    /// </summary>
    public Spells.ISpell? GetSpell()
    {
        return TargetType == TargetType.Spell ? TargetObject as Spells.ISpell : null;
    }

    /// <summary>
    /// Get the ability target, or null if not an ability target.
    /// </summary>
    public Abilities.IActivatedAbility? GetAbility()
    {
        return TargetType == TargetType.Ability ? TargetObject as Abilities.IActivatedAbility : null;
    }
}
