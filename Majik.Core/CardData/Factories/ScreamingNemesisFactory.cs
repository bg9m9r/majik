using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>Screaming Nemesis, a 3/3 Spirit with haste and a damage-received trigger.</summary>
[CardName("Screaming Nemesis")]
public static class ScreamingNemesisFactory
{
    public const string CardName = "Screaming Nemesis";
    public const string Slug = "screaming-nemesis";

    public static Creature Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    public static Creature Create(Player owner, IEventBus? eventBus, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var def = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(def, owner);
        card.AddAbility(new KeywordAbility("Haste", source: card, controller: owner));

        var trigger = new ScreamingNemesisTrigger(card, owner);
        card.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);

        return card;
    }

    private static void ForbidLifeGain(Player player)
    {
        if (player.Replacements is { } bus && bus.FindByTag<LifeGainIntent>(LifeGainLockTag(player)) is null)
            bus.Register(new LifeGainLock(player));
    }

    /// <summary>Tag used to keep the per-player life-gain lock idempotent
    /// across repeated triggers (CR 614 — one lock per player suffices).</summary>
    private static object LifeGainLockTag(Player player) => ("ScreamingNemesis.LifeGainLock", player);

    /// <summary>
    /// CR 614.17, 119.7 — "[player] can't gain life for the rest of the
    /// game." A permanent, player-scoped <see cref="LifeGainIntent"/>
    /// replacement that rewrites the locked player's life gains to zero.
    /// Deliberately does NOT implement <c>IEndOfTurnExpirable</c>, so
    /// <see cref="ReplacementBus.ExpireEndOfTurn"/> leaves it in place for
    /// the remainder of the game.
    /// </summary>
    public sealed class LifeGainLock : IReplacementEffect<LifeGainIntent>, IReplacementSource
    {
        string? IReplacementSource.SourceName => "Screaming Nemesis";

        /// <summary>"That player can't gain life" (CR 614.17).</summary>
        public bool IsProhibition => true;

        private readonly Player _locked;

        public LifeGainLock(Player locked) =>
            _locked = locked ?? throw new ArgumentNullException(nameof(locked));

        public bool OneShot => false;
        public object? Tag => LifeGainLockTag(_locked);

        public bool Applies(LifeGainIntent intent, IReadOnlyList<object> history) =>
            ReferenceEquals(intent.Target, _locked) && intent.Amount > 0;

        public LifeGainIntent Replace(LifeGainIntent intent, IReadOnlyList<object> history) =>
            intent with { Amount = 0 };
    }

    public sealed class ScreamingNemesisTrigger(ICard source, Player controller)
        : DamageReceivedTrigger(source, controller, TargetSpec.AnyTarget().Another(), ForbidLifeGain);
}
