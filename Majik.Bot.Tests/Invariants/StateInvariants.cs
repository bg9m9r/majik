using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Rules;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// CR 400.1 / 400.3 — every card is in exactly one zone, that zone is the one
/// the card says it is in, a library, hand or graveyard holds only its owner's
/// cards, a player's battlefield list holds exactly what that player controls
/// (CR 110.2, #4955), and each player's cards are neither lost nor created. Tokens are not
/// cards (CR 111.6); a back-face or face-down object is the card it stands for
/// (CR 712.8a, 708.9). The cards of a player who left a game that went on have
/// left it with them (CR 800.4a): they are in no zone, which
/// <see cref="DepartedPlayerInvariant"/> checks.
/// </summary>
public sealed class CardZoneInvariant : IInvariant
{
    public string Rule => "400.1";
    public string Description => "One zone per card, and each player's cards are conserved";
    public CheckPoint When => CheckPoint.All;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        var findings = new List<Finding>();
        var seen = new Dictionary<Guid, ZoneType>();
        foreach (var (holder, zone, card) in game.CardsInZones())
        {
            var real = StandsFor(card);
            if (card.Zone != zone)
                findings.Add(new($"zone-field-differs|{zone}", $"{card.InstanceId}", $"{card.Name} is in the {zone} list but says {card.Zone}"));
            if (zone == ZoneType.Battlefield && card.Controller is { } controller && !ReferenceEquals(controller, holder))
                findings.Add(new($"not-on-its-controllers-side|{card.Name}", $"{card.InstanceId}", $"{card.Name} controlled by {controller.Name} is in {holder.Name}'s Battlefield"));
            if (zone is ZoneType.Library or ZoneType.Hand or ZoneType.Graveyard
                && card.Owner is { } owner && !ReferenceEquals(owner, holder))
                findings.Add(new($"in-another-players-zone|{zone}", $"{card.InstanceId}", $"{card.Name} owned by {owner.Name} is in {holder.Name}'s {zone}"));

            if (!seen.TryAdd(real.InstanceId, zone))
            {
                findings.Add(new($"in-two-zones|{card.Name}", $"{real.InstanceId}", $"{card.Name} is in {seen[real.InstanceId]} and {zone}"));
                continue;
            }
            if (card is Permanent { IsToken: true }) continue;
            if (!game.StartingCards.TryGetValue(real.InstanceId, out var start))
                findings.Add(new($"card-appeared|{card.Name}", $"{real.InstanceId}", $"{card.Name} in {holder.Name}'s {zone} was not one of the game's cards"));
            else if (!ReferenceEquals(start.Owner, real.Owner))
                findings.Add(new($"owner-changed|{card.Name}", $"{real.InstanceId}", $"{card.Name} started as {start.Owner.Name}'s, now {real.Owner?.Name}'s"));
        }

        foreach (var (id, start) in game.StartingCards)
            if (!seen.ContainsKey(id) && !game.LeftAGameThatWentOn(start.Owner))
                findings.Add(new($"card-vanished|{start.Name}", $"{id}", $"{start.Owner.Name}'s {start.Name} is in no zone"));
        return findings;
    }

    private static ICard StandsFor(ICard card)
    {
        for (var depth = 0; depth < 4; depth++)
        {
            var real = card switch
            {
                ManifestedCreature faceDown => faceDown.UnderlyingCard,
                Card c => c.BackFaceOf,
                _ => null,
            };
            if (real is null) break;
            card = real;
        }
        return card;
    }
}

/// <summary>
/// CR 903.3 — being a commander is the card's: every commander card is in
/// exactly one zone (a face-down or back-face object counts as the card it
/// stands for), is still its owner's, and the game's Commander state counts
/// casts and combat damage only for commander cards and seated players.
/// Nothing to check in a game without commanders.
/// </summary>
public sealed class CommanderInvariant : IInvariant
{
    public string Rule => "903.3";
    public string Description => "Each commander card is in one zone, and the Commander state names only commanders";
    public CheckPoint When => CheckPoint.All;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        var findings = new List<Finding>();
        if (game.Commanders is not { } state) return findings;

        var zonesOf = state.Commanders.ToDictionary(c => c.Card, _ => new List<ZoneType>());
        foreach (var (_, zone, card) in game.CardsInZones())
        {
            if (state.Of(card) is not { } info) continue;
            zonesOf[info.Card].Add(zone);
            var owner = (Majik.Core.Services.ZoneService.StandsFor(card) ?? card).Owner;
            if (owner?.Id != info.Owner)
                findings.Add(new("commander-owner-changed", $"{info.Card}", $"{card.Name} is {owner?.Name}'s, not its owner's"));
        }
        var gone = game.Players.Where(game.LeftAGameThatWentOn).Select(p => p.Id).ToHashSet();
        foreach (var (id, zones) in zonesOf)
        {
            // CR 800.4a — a commander left the game with its owner.
            if (zones.Count == 0 && state.Commanders.Any(c => c.Card == id && gone.Contains(c.Owner))) continue;
            if (zones.Count != 1)
                findings.Add(new(zones.Count == 0 ? "commander-in-no-zone" : "commander-in-two-zones", $"{id}",
                    $"commander {id} is in {(zones.Count == 0 ? "no zone" : string.Join(" and ", zones))}"));
        }

        var players = game.Players.Select(p => p.Id).ToHashSet();
        foreach (var info in state.Commanders)
            if (!players.Contains(info.Owner))
                findings.Add(new("commander-of-nobody", $"{info.Card}", $"commander {info.Card} belongs to no seated player"));
        foreach (var (commander, player) in state.CountedPairs)
        {
            if (!state.IsCommander(commander))
                findings.Add(new("counted-for-a-non-commander", $"{commander}", $"a count is kept for {commander}, which is not a commander"));
            if (!players.Contains(player))
                findings.Add(new("counted-for-nobody", $"{commander}:{player}", $"a count is kept for {player}, who is not seated"));
        }
        return findings;
    }
}

/// <summary>
/// CR 800.4a, 800.4k — a player who left a game that went on has nothing in
/// it: no object they own is in any zone (a sideboard is outside the game),
/// they control no permanent and no object on the stack, no turn begins for
/// them and they are never asked for a priority action.
/// </summary>
public sealed class DepartedPlayerInvariant : IInvariant
{
    public string Rule => "800.4a";
    public string Description => "A player who has left the game owns and controls nothing in it, and gets no turn and no priority";
    public CheckPoint When => CheckPoint.All;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        var findings = new List<Finding>();
        var gone = game.Players.Where(game.LeftAGameThatWentOn).ToList();

        foreach (var (player, turn) in game.TurnsBegunForAPlayerWhoHadLeft)
            findings.Add(new("turn-of-a-player-who-left", $"{player.Name}:{turn}", $"turn {turn} began for {player.Name}, who has left the game"));
        if (game.Point == CheckPoint.Priority && game.AskedForPriority is { } asked && gone.Contains(asked))
            findings.Add(new("priority-of-a-player-who-left", $"{asked.Name}:{game.Where}", $"{asked.Name}, who has left the game, was asked for a priority action"));
        if (gone.Count == 0) return findings;

        foreach (var (holder, zone, card) in game.CardsInZones())
        {
            if (zone != ZoneType.Sideboard && card.Owner is { } owner && gone.Contains(owner))
                findings.Add(new($"owned-by-a-player-who-left|{zone}", $"{card.InstanceId}", $"{owner.Name}'s {card.Name} is in {holder.Name}'s {zone}"));
            else if (zone == ZoneType.Battlefield && card is Permanent permanent
                     && (Controls(permanent.Controller) || Controls(game.Services.Effects.EffectiveController(permanent))))
                findings.Add(new("controlled-by-a-player-who-left", $"{card.InstanceId}", $"{card.Name} is controlled by a player who has left the game"));
        }
        foreach (var onStack in game.Services.Stack.GetAll())
            if (Controls(onStack.Controller))
                findings.Add(new("stack-object-of-a-player-who-left", $"{onStack.GetType().Name}:{game.Where}", $"{onStack.Controller.Name} controls a {onStack.GetType().Name} on the stack"));
        return findings;

        bool Controls(Majik.Core.Players.Player? controller) => controller is not null && gone.Contains(controller);
    }
}

/// <summary>
/// CR 704.6d / 903.9a — when a player has priority, no commander is in a
/// graveyard or in exile without its owner having been asked: each one there is
/// the object its owner left there. A commander whose owner has left the game
/// is nobody's to move.
/// </summary>
public sealed class CommanderLeftBehindInvariant : IInvariant
{
    public string Rule => "704.6d";
    public string Description => "A commander is in a graveyard or in exile only if its owner left it there";
    public CheckPoint When => CheckPoint.Priority;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        var findings = new List<Finding>();
        if (game.Commanders is not { } state) return findings;
        foreach (var (_, zone, card) in game.CardsInZones())
        {
            if (zone is not (ZoneType.Graveyard or ZoneType.Exile)) continue;
            if (!state.IsCommander(card) || card.Owner is not { HasLost: false }) continue;
            if (!state.OwnerLeftItThere(card))
                findings.Add(new("commander-owner-not-asked", $"{card.InstanceId}",
                    $"{card.Name} is in {zone} and its owner was not asked about it"));
        }
        return findings;
    }
}

/// <summary>
/// CR 704.3 / 704.5 — when a player has priority no state-based action is
/// pending. The conditions are restated here from the rules on purpose, so the
/// check does not agree with the engine by construction.
/// </summary>
public sealed class PendingStateBasedActionInvariant : IInvariant
{
    public string Rule => "704.5";
    public string Description => "No state-based action is pending when a player has priority";
    public CheckPoint When => CheckPoint.Priority;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        var findings = new List<Finding>();
        void Add(string letter, object subject, string name, string detail) =>
            findings.Add(new($"704.5{letter}|{name}", $"{letter}:{subject}", detail));

        foreach (var p in game.Players.Where(p => !p.HasLost))
        {
            if (p.LifeTotal <= 0) Add("a", p.Name, "player", $"{p.Name} has {p.LifeTotal} life");
            if (p.TriedToDrawFromEmptyLibrary) Add("b", p.Name, "player", $"{p.Name} drew from an empty library");
            if (p.PoisonCounters >= 10) Add("c", p.Name, "player", $"{p.Name} has {p.PoisonCounters} poison counters");
        }

        foreach (var (holder, zone, card) in game.CardsInZones())
            if (zone != ZoneType.Battlefield && card is Permanent { IsToken: true })
                Add("d", card.InstanceId, card.Name, $"token {card.Name} is in {holder.Name}'s {zone}");

        var battlefield = game.Battlefield().ToList();
        foreach (var p in battlefield)
        {
            var id = p.InstanceId;
            var creature = p.IsEffectivelyCreature() && !p.IsEffectivePlaneswalker();
            if (creature)
            {
                var toughness = p is Creature c ? c.Toughness : p.GetEffectiveToughness();
                if (toughness <= 0) Add("f", id, p.Name, $"{p.Name} has toughness {toughness}");
                else if (!CombatAbilities.HasIndestructible(p) && !IndestructibleGrantRegistry.HasGrantedIndestructible(p))
                {
                    if (p.MarkedDamage >= toughness) Add("g", id, p.Name, $"{p.Name} has {p.MarkedDamage} damage, toughness {toughness}");
                    else if (p.MarkedForDestructionByDeathtouch) Add("h", id, p.Name, $"{p.Name} was dealt deathtouch damage");
                }
            }
            if (p.IsLoyaltyDead()) Add("i", id, p.Name, $"{p.Name} has loyalty {p.GetEffectiveLoyalty()}");

            var aura = p.HasType(CardType.Enchantment) && p.HasSubtype(CardSubtype.Aura);
            var equipment = p.HasSubtype(CardSubtype.Equipment);
            if (aura && !p.HasSubtype(CardSubtype.Curse)
                && (p.AttachedTo is null || p.AttachedTo.Zone != ZoneType.Battlefield || Protection.IsProtectedFrom(p.AttachedTo, p)))
                Add("m", id, p.Name, $"Aura {p.Name} is attached to {p.AttachedTo?.Name ?? "nothing"}");
            if (equipment && p.AttachedTo is { } bearer
                && (bearer.Zone != ZoneType.Battlefield || !bearer.IsEffectivelyCreature() || ReferenceEquals(bearer, p)
                    || p.IsEffectivelyCreature() || Protection.IsProtectedFrom(bearer, p)))
                Add("n", id, p.Name, $"Equipment {p.Name} is attached to {bearer.Name}");
            if (!aura && !equipment && p.AttachedTo is { } host && p.IsEffectivelyCreature())
                Add("p", id, p.Name, $"creature {p.Name} is attached to {host.Name}");

            if (p.Counters.Count(CounterType.PlusOnePlusOne) > 0 && p.Counters.Count(CounterType.MinusOneMinusOne) > 0)
                Add("q", id, p.Name, $"{p.Name} has +1/+1 and -1/-1 counters");
        }

        foreach (var legends in battlefield
                     .Where(p => p.HasEffectiveSupertype(CardSupertype.Legendary))
                     .GroupBy(p => (Name: p.GetEffectiveName(), p.Controller))
                     .Where(g => g.Count() > 1))
            Add("j", $"{legends.Key.Controller?.Name}:{legends.Key.Name}", legends.Key.Name,
                $"{legends.Key.Controller?.Name} controls {legends.Count()} legendary {legends.Key.Name}");
        return findings;
    }
}

/// <summary>CR 603.3 / 117.5 — no triggered ability is still waiting to be put
/// on the stack when a player has priority.</summary>
public sealed class PendingTriggerInvariant : IInvariant
{
    public string Rule => "603.3";
    public string Description => "No triggered ability is waiting to be put on the stack when a player has priority";
    public CheckPoint When => CheckPoint.Priority;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        var waiting = game.Services.Triggers.PendingCount;
        if (waiting == 0) yield break;
        yield return new("trigger-waiting", game.Where, $"{waiting} triggered abilities waiting at priority");
    }
}

/// <summary>CR 110.5 — only a permanent has a status, so nothing outside the
/// battlefield is tapped. CR 400.7 / 120.6 / 301.5 — a card that left the
/// battlefield is a new object: no damage is marked on it and it is attached to
/// nothing.</summary>
public sealed class PermanentStatusInvariant : IInvariant
{
    public string Rule => "110.5";
    public string Description => "Tapped state, marked damage and attachment exist only on the battlefield";
    public CheckPoint When => CheckPoint.All;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        var findings = new List<Finding>();
        foreach (var (holder, zone, card) in game.CardsInZones())
        {
            if (zone == ZoneType.Battlefield || card is not Permanent p) continue;
            if (p.IsTapped)
                findings.Add(new($"tapped|{zone}", $"{p.InstanceId}", $"{p.Name} in {holder.Name}'s {zone} is tapped"));
            if (p.MarkedDamage > 0 || p.MarkedForDestructionByDeathtouch)
                findings.Add(new($"damage|{zone}", $"{p.InstanceId}", $"{p.Name} in {holder.Name}'s {zone} has {p.MarkedDamage} damage marked"));
            if (p.AttachedTo is { } host)
                findings.Add(new($"attached|{zone}", $"{p.InstanceId}", $"{p.Name} in {holder.Name}'s {zone} is attached to {host.Name}"));
        }
        return findings;
    }
}

/// <summary>CR 506.4 — only a creature on the battlefield is attacking or
/// blocking, and only during the combat phase.</summary>
public sealed class CombatStateInvariant : IInvariant
{
    public string Rule => "506.4";
    public string Description => "Attacking and blocking exist only on battlefield creatures during combat, and the combat record resolves";
    public CheckPoint When => CheckPoint.Priority;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        var findings = new List<Finding>();
        var inCombatPhase = game.Step is StepStateType.BeginningOfCombat or StepStateType.DeclareAttackers
            or StepStateType.DeclareBlockers or StepStateType.CombatDamage or StepStateType.EndOfCombat;
        foreach (var p in CombatStatus.AttackingOrBlocking(game.Players.FirstOrDefault()))
        {
            if (!inCombatPhase)
                findings.Add(new("outside-combat", $"{p.InstanceId}:{game.Turn}", $"{p.Name} is still attacking or blocking in {game.Step}"));
            if (p.Zone != ZoneType.Battlefield)
                findings.Add(new("off-battlefield", $"{p.InstanceId}:{game.Turn}", $"{p.Name} is in combat from the {p.Zone}"));
            else if (!p.IsEffectivelyCreature())
                findings.Add(new("not-a-creature", $"{p.InstanceId}:{game.Turn}", $"{p.Name} is in combat but is not a creature"));
        }
        if (game.Players.FirstOrDefault()?.Game is { Combat: { } combat } match)
            Unresolved(match, combat, game.Turn, findings);
        return findings;
    }

    // The record names creatures, what they attack and players by reference
    // (CR 400.7). One that has gone answers with its last known information
    // (CR 608.2h); one that answers nothing was never this game's.
    private static void Unresolved(Majik.Core.Game.Game match, CombatState combat, int turn, List<Finding> findings)
    {
        void Check(ObjectRef reference, string kind)
        {
            if (match.CurrentOrLastKnown(reference) is null)
                findings.Add(new(kind, $"{reference.CardId}:{turn}", $"the combat names {reference}, which is no object of the game"));
        }

        foreach (var attack in combat.AttackedThisCombat)
        {
            Check(attack.Attacker, "unresolved-attacker");
            // The empty reference is "attacking nothing" (CR 506.4c).
            if (attack.Target.Permanent is { } attacked && attacked.CardId != Guid.Empty)
                Check(attacked, "unresolved-attacked-permanent");
            if (match.Players.All(p => p.Id != attack.Target.DefendingPlayer))
                findings.Add(new("unresolved-defending-player", $"{attack.Target.DefendingPlayer}:{turn}",
                    $"the combat names defending player {attack.Target.DefendingPlayer}, who has no seat"));
        }
        foreach (var blocker in combat.BlockedThisCombat) Check(blocker, "unresolved-blocker");
    }
}

/// <summary>CR 500.4 — unused mana empties from each pool as a step or phase
/// ends (mana an effect says is not lost excepted).</summary>
public sealed class ManaPoolEmptiesInvariant : IInvariant
{
    public string Rule => "500.4";
    public string Description => "Mana pools are empty when a step or phase ends";
    public CheckPoint When => CheckPoint.StepEnd;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        foreach (var p in game.Players)
        {
            var left = p.ManaPool.Units.Count(u => u.Lasts == Majik.Core.Mana.ManaDuration.Step);
            if (left <= 0) continue;
            yield return new("floating-mana", $"{p.Name}:{game.Where}", $"{p.Name} keeps {left} mana after the {game.Step} step");
        }
    }
}

/// <summary>CR 106.3, 106.4 — mana is produced by an object and lasts for a
/// stated time: every unit in a pool names both (#4598, #4608).</summary>
public sealed class ManaUnitSourceInvariant : IInvariant
{
    public string Rule => "106.3";
    public string Description => "Every unit of mana in a pool names the object that made it and how long it lasts";
    public CheckPoint When => CheckPoint.Priority | CheckPoint.StepEnd;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        foreach (var p in game.Players)
        {
            var unsourced = p.ManaPool.Units.Count(u => u.Source == default);
            if (unsourced > 0)
                yield return new("mana-without-source", $"{p.Name}:{game.Where}", $"{p.Name} has {unsourced} mana no object made");
            var endless = p.ManaPool.Units.Count(u => !Enum.IsDefined(u.Lasts));
            if (endless > 0)
                yield return new("mana-without-duration", $"{p.Name}:{game.Where}", $"{p.Name} has {endless} mana with no duration the game empties");
        }
    }
}

/// <summary>CR 500.2 — a step or phase in which players get priority ends only
/// with the stack empty.</summary>
public sealed class StackEmptyAtStepEndInvariant : IInvariant
{
    public string Rule => "500.2";
    public string Description => "The stack is empty when a step or phase ends";
    public CheckPoint When => CheckPoint.StepEnd;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        if (game.Stack is not { IsEmpty: false } stack) yield break;
        yield return new("stack-not-empty", game.Where,
            $"{stack.Count} object(s) left on the stack when {game.Step} ended, top {stack.Top?.GetType().Name}");
    }
}
