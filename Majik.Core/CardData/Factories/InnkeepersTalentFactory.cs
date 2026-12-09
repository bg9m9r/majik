using Majik.Core.Abilities;
using Majik.Core.CardData.Classes;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Innkeeper's Talent — {1}{G} Enchantment — Class (Bloomburrow).
///   "(Gain the next level as a sorcery to add its ability.)
///    At the beginning of combat on your turn, put a +1/+1 counter on target
///      creature you control.
///    {G}: Level 2
///    Permanents you control with counters on them have ward {1}.
///    {3}{G}: Level 3
///    If you would put one or more counters on a permanent or player, put twice
///      that many of each of those kinds of counters on that permanent or
///      player instead."
///
/// <list type="bullet">
/// <item><b>Level 1</b> (CR 716.2, 508.1, 603.2): the enters-with-level-1 Class has the
/// begin-combat trigger from the start; "target creature you control" is
/// checked again as it resolves (CR 608.2b), and the counter goes through
/// <see cref="CountersService.Add"/> so a counter replacement applies (CR 614).</item>
/// <item><b>Level up</b> (CR 716.3, 716.4): each level is a sorcery-speed activated
/// ability that can be activated only when the Class is one level below it.</item>
/// <item><b>Level 2</b> (CR 716.2, 613.1f, 702.21a): the permanents its controller
/// controls with a counter of any kind have ward {1} while it is level 2 or
/// more: the keyword and its triggered ability
/// (<see cref="GrantedAbility.Ward(int)"/>), made for each as it has a counter
/// and gone as it has none (CR 611.3a).</item>
/// <item><b>Level 3</b> (CR 614.1a, 122.1, 122.6): twice as many counters of each
/// kind when its controller would put counters on a permanent or a player:
/// <see cref="CounterAddIntent.PutBy"/> names who puts them, so what an
/// opponent's effect puts is not doubled, and what it enters with is put by the
/// player it enters under.</item>
/// </list>
///
/// <para>A game builds it through <see cref="Create(CardBuildContext)"/>: the
/// ward grant is made while it is on the battlefield and the doublers are held
/// on the game's replacement bus only then (CR 611.3a, 400.7); it re-enters at
/// level 1 (CR 716.2a).</para>
/// </summary>
[CardName("Innkeeper's Talent")]
public static class InnkeepersTalentFactory
{
    public const string CardName = "Innkeeper's Talent";
    public const string Slug = "innkeepers-talent";
    public const string PrintedManaCost = "{1}{G}";
    public const string Level2Cost = "{G}";
    public const string Level3Cost = "{3}{G}";

    /// <summary>CR 702.21 — granted Ward cost at level 2: {1}.</summary>
    public const int WardAmount = 1;

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>Innkeeper's Talent as a game builds it: all three levels.</summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        // Level 3 — the doublers, held on the game's bus while it is there.
        var card = ctx.ReplacementsWhileOnBattlefield(bus => Create(ctx.Owner, bus));

        // Level 2 — "Permanents you control with counters on them have ward {1}."
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => AbilityEffects.PermanentsHave(
            card,
            ObjectFilter.HasCounters() & ObjectFilter.YouControl,
            GrantedAbility.Ward(WardAmount),
            onlyWhile: static source => source.ClassState is { CurrentLevel: >= 2 }));

        return card;
    }

    /// <summary>The Class with its level 1 ability and its level up abilities,
    /// before any game holds level 2 and 3.</summary>
    public static Enchantment Create(Player owner) => Create(owner, replacements: null);

    private static Enchantment Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Enchantment)CardDefinitionFactory.Build(Definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 716 — MaxLevel 3, level up costs {G} and {3}{G}.
        var classState = new ClassState(
            maxLevel: 3,
            levelUpCosts: new[]
            {
                ManaCost.Parse(Level2Cost),
                ManaCost.Parse(Level3Cost),
            });
        card.AttachClassState(classState);

        // Level 1 — "At the beginning of combat on your turn, put a +1/+1
        // counter on target creature you control." (CR 508.1, 603.2.)
        var counterEffect = Effect.WithContext(
            $"{CardName}: put a +1/+1 counter on target creature you control",
            static rc =>
            {
                if (rc.ChosenTargets.Count == 0 || rc.ChosenTargets[0].Count == 0) return;
                if (rc.ChosenTargets[0][0] is not Permanent target) return;

                // CR 608.2b — resolve-time legality recheck: still a creature on
                // the battlefield its trigger's controller controls.
                if (target.Zone != ZoneType.Battlefield) return;
                if (!target.HasType(CardType.Creature)) return;
                if (!ReferenceEquals(target.Controller, rc.Controller)) return;

                // Through the counter funnel: a replacement (level 3 of this or
                // another Class, Hardened Scales) rewrites the number (CR 614).
                CountersService.Add(
                    target, CounterType.PlusOnePlusOne, 1, ResolvingGame.Replacements(rc, null), ResolvingGame.EventBus(rc, null));
            });

        card.AddAbility(new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnStepBegin(owner, StepStateType.BeginningOfCombat),
            effects: new IEffect[] { counterEffect },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target creature you control"), BotIntent.Buff, bringsItsPool: true),
            }));

        // CR 716.3, 716.4 — {G}: Level 2 and {3}{G}: Level 3.
        card.AddAbility(BuildLevelUpAbility(card, owner, classState, targetLevel: 2));
        card.AddAbility(BuildLevelUpAbility(card, owner, classState, targetLevel: 3));

        // Level 3 — "If you would put one or more counters on a permanent or
        // player, put twice that many of each of those kinds of counters on that
        // permanent or player instead." Each kind is its own placement.
        replacements?.Register<CounterAddIntent>(new Doubler<CounterAddIntent>(card));
        replacements?.Register<PlayerCounterAddIntent>(new Doubler<PlayerCounterAddIntent>(card));

        return card;
    }

    /// <summary>
    /// The "{cost}: Level N" ability (CR 716.3: only as a sorcery; CR 716.4: only
    /// while the Class is level N-1). It publishes
    /// <see cref="ClassLevelUpEvent"/> as it resolves, if the Class is still there.
    /// </summary>
    private static ActivatedAbility BuildLevelUpAbility(
        Enchantment card, Player owner, ClassState classState, int targetLevel)
    {
        var effect = Effect.WithContext(
            $"{CardName}: level up to {targetLevel}",
            rc =>
            {
                if (rc.Source is not { } self || !rc.SourceIsStillThatPermanent(self)) return;
                if (self.ClassState is not { } state) return;
                var from = state.CurrentLevel;
                if (!state.LevelUpTo(targetLevel)) return;
                ResolvingGame.EventBus(rc, null)?.Publish(new ClassLevelUpEvent(self, rc.You(self), from, targetLevel));
            });

        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(classState.CostFor(targetLevel)) },
            effects: new IEffect[] { effect },
            sorcerySpeed: true,
            canActivateCheck: () => classState.CanLevelUpTo(targetLevel));
    }

    /// <summary>
    /// CR 614.1a, 122.1 — "twice that many" of what its controller puts on a
    /// permanent or a player, from the third level on. The player who puts the
    /// counters is <see cref="ICounterPlacementIntent{TSelf}"/>'s
    /// <c>PutBy</c>; an opponent's, or one nobody names, is left alone.
    /// </summary>
    private sealed class Doubler<TIntent>(Enchantment source)
        : CounterAmountReplacement<TIntent>(source, CounterAmountChange.Twice)
        where TIntent : class, ICounterPlacementIntent<TIntent>
    {
        protected override bool Covers(TIntent intent) =>
            source.ClassState is { CurrentLevel: >= 3 }
            && source.Controller is { } you
            && ReferenceEquals(PutBy(intent), you);

        private static Player? PutBy(TIntent intent) => intent switch
        {
            CounterAddIntent permanent => permanent.PutBy,
            PlayerCounterAddIntent player => player.PutBy,
            _ => null,
        };
    }
}
