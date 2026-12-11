using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

/// <summary>One assignment of combat damage: <see cref="Amount"/> from
/// <see cref="Source"/> to <see cref="Target"/> (a creature, a planeswalker or
/// a player).</summary>
public sealed record AssignedCombatDamage(Permanent Source, object Target, int Amount);

/// <summary>One recipient a creature may assign combat damage to. A creature
/// recipient carries <see cref="Lethal"/>: the damage still needed for lethal
/// in this offer, accounting for marks and other assignments (CR 702.19b),
/// including deathtouch (CR 702.2c). The player, planeswalker or battle a trampler attacks
/// has a null <see cref="Lethal"/>.</summary>
public sealed record CombatDamageRecipient(object Target, int? Lethal);

/// <summary>
/// A combat damage division its controller chooses (CR 510.1c, 510.1d,
/// 702.19b): <see cref="Source"/> assigns exactly <see cref="Total"/> among
/// <see cref="Recipients"/>. Without <see cref="Trample"/> every recipient is
/// a creature and any division is legal. With trample the last recipient is
/// what the attacker attacks, and it may be assigned damage only once every
/// creature recipient is assigned at least lethal.
/// </summary>
public sealed record CombatDamageChoice(
    Permanent Source,
    int Total,
    IReadOnlyList<CombatDamageRecipient> Recipients,
    bool Trample)
{
    /// <summary>The seat assigning damage when banding overrides its source's controller (CR 702.22j-k).</summary>
    public Player? AssigningPlayer { get; init; }

    internal IReadOnlyList<int>? SuggestedDivision { get; init; }
    internal string? PromptNote { get; init; }
}

/// <summary>Asks a creature's controller for a division (one amount per
/// recipient, in recipient order). The answer is used as given: a chooser asks
/// through the decisions channel (<c>CombatDamageAssignment.Asking</c>), which
/// judges it.</summary>
public delegate Task<IReadOnlyList<int>> CombatDamageChooser(CombatDamageChoice choice, CancellationToken ct);

/// <summary>
/// #4125 — combat damage for one combat damage step, assigned before any of
/// it is dealt (CR 510.1, 510.2). Every attacking and blocking creature that
/// deals damage in the step has its damage assigned here, from the creatures
/// as they are at that moment; then all of it is dealt at once.
/// <para>
/// Rules text: the 2025-11-14 Comprehensive Rules file was not on the
/// machine; checked against the current published text (2026-11-06), whose
/// CR 510.1c-d and 702.19b match the post-2024 rules. There is no damage
/// assignment order: a creature blocked by two or more creatures, or blocking
/// two or more, divides its damage among them as its controller chooses
/// (CR 510.1c, 510.1d). Only trample constrains the division: lethal to every
/// blocker before any reaches the player, planeswalker or battle (CR 702.19b).
/// Attackers' divisions come first, then blockers' in defending-seat order
/// (CR 510.1, 802.5). Banding can give the choice to the seat receiving the
/// damage (CR 702.22j-k). Each source uses the same decision. Trample
/// considers the whole assignment before any damage is dealt (CR 510.1e,
/// 702.19b), including deathtouch damage from other sources (CR 702.2c).
/// </para>
/// </summary>
public static class CombatDamageAssignment
{
    /// <summary>One attacker in the step: the creature, what it attacks (a
    /// player or a planeswalker; null when what it attacked has left, CR
    /// 506.4c), and the creatures blocking it in the order they were declared
    /// (empty when unblocked).</summary>
    public sealed record AttackingCreature(Permanent Attacker, object? Defending, IReadOnlyList<Permanent> Blockers, bool WasBlocked);

    /// <summary>
    /// Assigns the step's combat damage. <paramref name="dealsDamage"/> says
    /// whether a creature deals damage in this step (first strike, double
    /// strike, CR 510.4).
    /// <paramref name="attackingPlayerChooses"/> and
    /// <paramref name="defendingPlayerChooses"/> are asked only when there is
    /// a real choice (<see cref="HasChoice"/>); null means the default.
    /// <paramref name="defendingPlayers"/> is the defending players in APNAP
    /// order (<see cref="CombatState.DefendingPlayers"/>): each one assigns all
    /// of their blockers' damage before the next (CR 802.5). Null keeps the
    /// blockers in attacker order.
    /// </summary>
    public static async Task<IReadOnlyList<AssignedCombatDamage>> AssignAsync(
        IReadOnlyList<AttackingCreature> attackers,
        Func<Permanent, bool> dealsDamage,
        CombatDamageChooser? attackingPlayerChooses = null,
        CombatDamageChooser? defendingPlayerChooses = null,
        CancellationToken ct = default,
        IReadOnlyList<Player>? defendingPlayers = null,
        Func<Permanent, Player?>? defendingPlayerOf = null)
    {
        var choices = new List<PendingDivision>();

        // CR 510.1 — the active player announces each attacker's division.
        foreach (var a in attackers)
        {
            var attacker = a.Attacker;
            if (attacker.Zone != ZoneType.Battlefield || !dealsDamage(attacker)) continue;
            if (AttackerChoice(a) is not { } choice) continue;
            if (a.Blockers.Count != 0 && Banding.AssignsIncomingDamage(a.Blockers))
            {
                var defender = defendingPlayerOf?.Invoke(attacker) ?? a.Blockers[0].Controller;
                choices.Add(new(choice with { AssigningPlayer = defender }, defendingPlayerChooses));
            }
            else
            {
                choices.Add(new(choice, attackingPlayerChooses));
            }
        }

        // CR 510.1d — then each defending player, each of their blockers',
        // among the attackers it blocks (in attacker order).
        var blocked = new Dictionary<Permanent, List<Permanent>>(ReferenceEqualityComparer.Instance);
        var blockerOrder = new List<Permanent>();
        foreach (var a in attackers)
        {
            foreach (var b in a.Blockers)
            {
                if (!blocked.TryGetValue(b, out var list))
                {
                    blocked[b] = list = new List<Permanent>();
                    blockerOrder.Add(b);
                }
                if (a.Attacker.Zone == ZoneType.Battlefield) list.Add(a.Attacker);
            }
        }
        // CR 802.5 — with no players given, the order stays as the attacks list it.
        var inApnapOrder = Services.ApnapOrdering.By(
            blockerOrder, static b => b.Controller, defendingPlayers ?? [], activePlayer: null);
        foreach (var b in inApnapOrder)
        {
            if (b.Zone != ZoneType.Battlefield || !dealsDamage(b)) continue;
            var power = b.GetEffectivePower();
            var targets = blocked[b];
            if (power <= 0 || targets.Count == 0) continue;
            var active = Banding.AssignsIncomingDamage(targets) ? targets[0].Controller : null;
            var choice = new CombatDamageChoice(b, power,
                targets.Select(t => new CombatDamageRecipient(t, Lethal(b, t))).ToList(), Trample: false)
            {
                AssigningPlayer = active,
            };
            var chooser = active is null ? defendingPlayerChooses : attackingPlayerChooses;
            choices.Add(new(choice, chooser));
        }

        return await PlayDivisionsAsync(choices, ct).ConfigureAwait(false);
    }

    private sealed record PendingDivision(CombatDamageChoice Choice, CombatDamageChooser? Chooser);

    private static async Task<IReadOnlyList<AssignedCombatDamage>> PlayDivisionsAsync(
        IReadOnlyList<PendingDivision> choices, CancellationToken ct)
    {
        var amounts = new IReadOnlyList<int>?[choices.Count];
        for (var i = 0; i < choices.Count; i++)
            amounts[i] = await AskDivisionAsync(choices, amounts, i, conditional: true, retry: false, ct).ConfigureAwait(false);

        // CR 510.1e � if the completed assignment falls short of lethal,
        // reopen the choices of the player who made the invalid assignment.
        // Other seats' choices still count toward the blockers' damage.
        var retries = new Dictionary<Guid, int>();
        while (InvalidTrample(choices, amounts) is int invalid)
        {
            var player = AssigningSeat(choices[invalid].Choice);
            var attempts = retries.GetValueOrDefault(player);
            if (attempts < 2)
            {
                retries[player] = attempts + 1;
                var reopen = Enumerable.Range(0, choices.Count)
                    .Where(i => AssigningSeat(choices[i].Choice) == player).ToArray();
                foreach (var i in reopen) amounts[i] = null;
                foreach (var i in reopen)
                    amounts[i] = await AskDivisionAsync(choices, amounts, i,
                        conditional: attempts == 0, retry: true, ct).ConfigureAwait(false);
            }
            else
            {
                // The seat's revised assignment still depended on damage
                // that was not assigned. Put this source's damage on a
                // blocker so that it cannot spill or need another revision.
                var choice = choices[invalid].Choice;
                var fallback = new int[choice.Recipients.Count];
                fallback[0] = choice.Total;
                amounts[invalid] = fallback;
            }
        }

        static Guid AssigningSeat(CombatDamageChoice choice) =>
            (choice.AssigningPlayer ?? choice.Source.Controller)?.Id ?? Guid.Empty;

        var result = new List<AssignedCombatDamage>();
        for (var i = 0; i < choices.Count; i++)
        {
            var choice = choices[i].Choice;
            var division = amounts[i]!;
            for (var target = 0; target < division.Count; target++)
                if (division[target] > 0)
                    result.Add(new(choice.Source, choice.Recipients[target].Target, division[target]));
        }
        return result;
    }

    private static async Task<IReadOnlyList<int>> AskDivisionAsync(
        IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts, int index,
        bool conditional, bool retry, CancellationToken ct)
    {
        var (choice, chooser) = choices[index];
        var note = retry ? "Revise the combat damage assignments. A blocker was short of lethal damage." : null;
        if (choice.Trample && choice.Recipients.Count > 1)
        {
            var certain = WithOtherDamage(choices, amounts, index, includePossible: false);
            var possible = conditional ? WithOtherDamage(choices, amounts, index, includePossible: true) : certain;
            // Later choices can supply lethal damage. Offer that possibility
            // with a default division based on known damage.
            if (!possible.Recipients.SequenceEqual(certain.Recipients))
            {
                note ??= "Trample depends on the other combat damage assignments.";
                choice = possible with { SuggestedDivision = DefaultDivision(certain) };
            }
            else
            {
                choice = certain;
            }
        }
        return await DivideAsync(note is null ? choice : choice with { PromptNote = note }, chooser, ct).ConfigureAwait(false);
    }

    private static int? InvalidTrample(
        IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts)
    {
        for (var i = 0; i < choices.Count; i++)
        {
            var choice = choices[i].Choice;
            if (!choice.Trample || choice.Recipients.Count < 2 || amounts[i]![^1] == 0) continue;
            var exact = WithOtherDamage(choices, amounts, i, includePossible: false);
            if (!IsLegal(exact, amounts[i])) return i;
        }
        return null;
    }

    private static CombatDamageChoice WithOtherDamage(
        IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts, int index, bool includePossible)
    {
        var choice = choices[index].Choice;
        return choice with
        {
            Recipients = choice.Recipients.Select(r => r.Lethal is not null && r.Target is Permanent blocker
                ? r with { Lethal = LethalAfterOtherDamage(blocker, choices, amounts, index, includePossible) } : r).ToArray(),
        };
    }

    private static int LethalAfterOtherDamage(Permanent blocker,
        IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts, int index, bool includePossible)
    {
        var remaining = Math.Max(0, blocker.GetEffectiveToughness() - blocker.MarkedDamage);
        for (var i = 0; i < choices.Count && remaining > 0; i++)
        {
            if (i == index) continue;
            var other = choices[i].Choice;
            for (var target = 0; target < other.Recipients.Count; target++)
            {
                if (!ReferenceEquals(other.Recipients[target].Target, blocker)) continue;
                var damage = amounts[i]?[target] ?? (includePossible || other.Recipients.Count == 1 ? other.Total : 0);
                if (damage == 0) continue;
                if (CombatAbilities.HasDeathtouch(other.Source)) return 0;
                remaining = Math.Max(0, remaining - damage);
            }
        }
        return CombatAbilities.HasDeathtouch(choices[index].Choice.Source) ? Math.Min(1, remaining) : remaining;
    }

    /// <summary>
    /// CR 510.1a-c, 702.19 — what an attacker's damage may go to, or null
    /// when it assigns none. Unblocked: all of it to what it attacks. Blocked:
    /// among the creatures still blocking it, plus, with trample, what it
    /// attacks. Blocked with no blocker left: none, or all of it with trample
    /// (CR 702.19e).
    /// </summary>
    private static CombatDamageChoice? AttackerChoice(AttackingCreature a)
    {
        var attacker = a.Attacker;
        var power = attacker.GetEffectivePower();
        if (power <= 0) return null;
        // What the attacker attacks, while it can still be dealt damage: the
        // player, or the planeswalker while it is still on the battlefield.
        // An attacked planeswalker that has left is gone as a recipient:
        // trample does not redirect to its controller (CR 702.19e; trample
        // over planeswalkers, CR 702.19f, is not in the engine).
        object? attacked = a.Defending switch
        {
            Player p => p,
            Permanent p when p.Zone == ZoneType.Battlefield && (p.IsBattle || p.IsEffectivePlaneswalker()) => p,
            _ => null,
        };

        if (!a.WasBlocked)
        {
            return attacked is null ? null
                : new CombatDamageChoice(attacker, power, new[] { new CombatDamageRecipient(attacked, null) }, Trample: false);
        }

        var trample = CombatAbilities.HasTrample(attacker) && attacked is not null;
        var recipients = a.Blockers
            .Where(b => b.Zone == ZoneType.Battlefield)
            .Select(b => new CombatDamageRecipient(b, Lethal(attacker, b)))
            .ToList();
        // CR 510.1c — blocked, no blocker left: no damage; CR 702.19d — a
        // trampler then assigns all of it to what it attacks.
        if (recipients.Count == 0 && !trample) return null;
        if (trample) recipients.Add(new CombatDamageRecipient(attacked!, null));
        return new CombatDamageChoice(attacker, power, recipients, trample);
    }

    /// <summary>Damage lethal to <paramref name="creature"/> from
    /// <paramref name="source"/>: its toughness less damage already marked,
    /// at most 1 from a deathtouch source (CR 702.19b, 702.2c).</summary>
    public static int Lethal(Permanent source, Permanent creature)
    {
        var lethal = Math.Max(0, creature.GetEffectiveToughness() - creature.MarkedDamage);
        return CombatAbilities.HasDeathtouch(source) ? Math.Min(1, lethal) : lethal;
    }

    /// <summary>True when more than one division is legal, so the
    /// controller is asked.</summary>
    public static bool HasChoice(CombatDamageChoice choice)
    {
        var creatures = choice.Recipients.Count(r => r.Lethal is not null);
        if (choice.Recipients.Count < 2) return false;
        if (choice.Trample && creatures == 1)
            return choice.Total > choice.Recipients[0].Lethal!.Value; // excess past lethal
        return true;
    }

    /// <summary>
    /// CR 510.1c-e, 702.19b — the division is legal when it names one amount
    /// per recipient, none negative, summing to the total, and (trample) what
    /// the attacker attacks gets damage only when every blocker has lethal.
    /// </summary>
    public static bool IsLegal(CombatDamageChoice choice, IReadOnlyList<int>? division)
    {
        if (division is null || division.Count != choice.Recipients.Count) return false;
        if (division.Any(d => d < 0) || division.Sum(d => (long)d) != choice.Total) return false;
        if (!choice.Trample) return true;
        var last = choice.Recipients.Count - 1;
        if (division[last] == 0) return true;
        for (var i = 0; i < last; i++)
        {
            if (division[i] < choice.Recipients[i].Lethal!.Value) return false;
        }
        return true;
    }

    /// <summary>
    /// The default division (the bot's policy, and the answer when there is
    /// no choice): each creature recipient in order gets lethal, or what is
    /// left when that is less; the excess goes to what a trampler attacks,
    /// otherwise to the last creature.
    /// </summary>
    public static IReadOnlyList<int> DefaultDivision(CombatDamageChoice choice)
    {
        if (choice.SuggestedDivision is { } suggested) return suggested;
        var n = choice.Recipients.Count;
        var division = new int[n];
        if (n == 0) return division;
        // CR 702.22j — when the defending seat divides the attacker's damage,
        // its default assigns the whole amount to a blocker and stops trample.
        if (choice is { Trample: true, AssigningPlayer: not null } && choice.Recipients[0].Lethal is not null)
        {
            division[0] = choice.Total;
            return division;
        }
        var remaining = choice.Total;
        var lastCreature = -1;
        for (var i = 0; i < n; i++)
        {
            if (choice.Recipients[i].Lethal is not { } lethal) continue;
            lastCreature = i;
            var amount = Math.Min(lethal, remaining);
            division[i] = amount;
            remaining -= amount;
        }
        // The excess: to what a trampler (or an unblocked creature) attacks,
        // otherwise to the last creature.
        if (remaining > 0)
            division[choice.Trample || lastCreature < 0 ? n - 1 : lastCreature] += remaining;
        return division;
    }

    /// <summary>
    /// The division <paramref name="who"/> makes, asked through
    /// <paramref name="decisions"/> (CR 510.1c-d). The channel judges it
    /// (<see cref="IsLegal"/>) against the current offer. The step checks
    /// the completed assignments together (CR 510.1e).
    /// </summary>
    internal static CombatDamageChooser Asking(
        Decisions.IDecisions decisions, Func<CombatDamageChoice, Player> who, Game.GameContext? view) =>
        (choice, ct) => decisions.Ask(new Decisions.Distribute(
            who(choice),
            new Decisions.DecisionContext(Decisions.DecisionReason.CombatDamage) { View = view, Source = choice.Source },
            choice.Total,
            choice.Recipients.Select(r => (object)r.Target).ToList())
        {
            Combat = choice,
        }, ct);

    private static async Task<IReadOnlyList<int>> DivideAsync(
        CombatDamageChoice choice, CombatDamageChooser? chooser, CancellationToken ct)
    {
        if (chooser is not null && HasChoice(choice))
        {
            return await chooser(choice, ct).ConfigureAwait(false);
        }
        return DefaultDivision(choice);
    }
}
