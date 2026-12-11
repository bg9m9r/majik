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
public sealed record CombatDamageRecipient(object Target, int? Lethal)
{
    // CR 702.19c: loyalty gates damage to the defending player.
    internal int? Loyalty { get; init; }
}

/// <summary>
/// A combat damage division its controller chooses (CR 510.1c, 510.1d,
/// 702.19b): <see cref="Source"/> assigns exactly <see cref="Total"/> among
/// <see cref="Recipients"/>. Without <see cref="Trample"/> every recipient is
/// a creature and any division is legal. With trample, damage assigned past
/// the blockers requires lethal for every blocker. Trample over planeswalkers
/// also permits damage to the defending player once the planeswalker's loyalty
/// is covered (CR 702.19c).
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
    public sealed record AttackingCreature(Permanent Attacker, object? Defending, IReadOnlyList<Permanent> Blockers, bool WasBlocked)
    {
        internal Player? RemovedPlaneswalkerDefender { get; init; }
    }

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
        var blocked = new Dictionary<Permanent, List<Permanent>>(ReferenceEqualityComparer.Instance);
        var blockerOrder = new List<Permanent>();
        var sharedBlocker = false;
        var attacksOnPermanents = 0;
        foreach (var a in attackers)
        {
            if (a.Defending is Permanent { IsBattle: false }) attacksOnPermanents++;
            foreach (var b in a.Blockers)
            {
                if (!blocked.TryGetValue(b, out var list))
                {
                    blocked[b] = list = new List<Permanent>();
                    blockerOrder.Add(b);
                }
                else
                {
                    sharedBlocker = true;
                }
                if (a.Attacker.Zone == ZoneType.Battlefield) list.Add(a.Attacker);
            }
        }

        // Only shared recipients require keeping earlier divisions and looking
        // ahead at later sources (CR 510.1e, 702.19b-c).
        var choices = sharedBlocker || attacksOnPermanents > 1 ? new List<PendingDivision>() : null;
        var result = new List<AssignedCombatDamage>();

        // CR 510.1: the active player announces each attacker's division first.
        foreach (var a in attackers)
        {
            var attacker = a.Attacker;
            if (attacker.Zone != ZoneType.Battlefield || !dealsDamage(attacker)) continue;
            if (AttackerChoice(a) is not { } choice) continue;
            var chooser = attackingPlayerChooses;
            if (a.Blockers.Count > 0
                && (HasChoice(choice) || choices != null && choice.Trample && choice.Recipients.Count > 1)
                && Banding.AssignsIncomingDamage(a.Blockers))
            {
                var defender = defendingPlayerOf?.Invoke(attacker) ?? a.Blockers[0].Controller;
                choice = choice with { AssigningPlayer = defender };
                chooser = defendingPlayerChooses;
            }

            if (choices is not null)
                choices.Add(new(choice, chooser));
            else if (choice.Recipients.Count == 1)
                result.Add(new(attacker, choice.Recipients[0].Target, choice.Total));
            else
                AddAssignments(result, choice, await DivideAsync(choice, chooser, ct).ConfigureAwait(false));
        }

        // CR 510.1d and 802.5: each defending seat assigns its blockers in APNAP order.
        var inApnapOrder = Services.ApnapOrdering.By(
            blockerOrder, static b => b.Controller, defendingPlayers ?? [], activePlayer: null);
        foreach (var b in inApnapOrder)
        {
            if (b.Zone != ZoneType.Battlefield || !dealsDamage(b)) continue;
            var power = b.GetEffectivePower();
            var targets = blocked[b];
            if (power <= 0 || targets.Count == 0) continue;
            if (targets.Count == 1 && choices is null)
            {
                result.Add(new(b, targets[0], power));
                continue;
            }
            var active = targets.Count > 1 && Banding.AssignsIncomingDamage(targets) ? targets[0].Controller : null;
            var choice = new CombatDamageChoice(b, power,
                targets.Select(t => new CombatDamageRecipient(t, Lethal(b, t))).ToList(), Trample: false)
            {
                AssigningPlayer = active,
            };
            var chooser = active is null ? defendingPlayerChooses : attackingPlayerChooses;
            if (choices is null)
                AddAssignments(result, choice, await DivideAsync(choice, chooser, ct).ConfigureAwait(false));
            else
                choices.Add(new(choice, chooser));
        }

        return choices is null ? result : await PlayDivisionsAsync(choices, ct).ConfigureAwait(false);
    }

    private readonly record struct PendingDivision(CombatDamageChoice Choice, CombatDamageChooser? Chooser);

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
            AddAssignments(result, choices[i].Choice, amounts[i]!);
        return result;
    }

    private static void AddAssignments(List<AssignedCombatDamage> result, CombatDamageChoice choice, IReadOnlyList<int> division)
    {
        for (var target = 0; target < division.Count; target++)
            if (division[target] > 0)
                result.Add(new(choice.Source, choice.Recipients[target].Target, division[target]));
    }

    private static async Task<IReadOnlyList<int>> AskDivisionAsync(
        IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts, int index,
        bool conditional, bool retry, CancellationToken ct)
    {
        var (choice, chooser) = choices[index];
        var note = retry ? "Revise the combat damage assignments. A blocker or planeswalker was assigned too little damage." : null;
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
            if (!choice.Trample || choice.Recipients.Count < 2) continue;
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
            Recipients = choice.Recipients.Select(r => r.Target is not Permanent recipient ? r
                : r.Lethal is not null ? r with
                {
                    Lethal = RemainingDamage(recipient, choices, amounts, index, includePossible, forLoyalty: false),
                }
                : r.Loyalty is not null ? r with
                {
                    Loyalty = RemainingDamage(recipient, choices, amounts, index, includePossible, forLoyalty: true),
                }
                : r).ToArray(),
        };
    }

    private static int RemainingDamage(
        Permanent recipient, IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts, int index,
        bool includePossible, bool forLoyalty)
    {
        var remaining = forLoyalty ? recipient.GetEffectiveLoyalty()!.Value
            : Math.Max(0, recipient.GetEffectiveToughness() - recipient.MarkedDamage);
        for (var i = 0; i < choices.Count && remaining > 0; i++)
        {
            if (i == index) continue;
            var other = choices[i].Choice;
            for (var target = 0; target < other.Recipients.Count; target++)
            {
                if (!ReferenceEquals(other.Recipients[target].Target, recipient)) continue;
                var damage = amounts[i]?[target] ?? (includePossible || other.Recipients.Count == 1 ? other.Total : 0);
                if (damage == 0) continue;
                if (!forLoyalty && CombatAbilities.HasDeathtouch(other.Source)) return 0;
                remaining = Math.Max(0, remaining - damage);
            }
        }
        return !forLoyalty && CombatAbilities.HasDeathtouch(choices[index].Choice.Source) ? Math.Min(1, remaining) : remaining;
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
        var attacked = a.Defending switch
        {
            Player p => (object)p,
            Permanent p when p.Zone == ZoneType.Battlefield && (p.IsBattle || p.IsEffectivePlaneswalker()) => p,
            _ => null,
        };

        // CR 702.19c-f: the variant can also hit the defending player of an
        // attacked planeswalker. Ordinary trample can never use that recipient.
        var walker = attacked as Permanent;
        var walkerDefender = walker is { IsBattle: false } ? walker.Controller : a.RemovedPlaneswalkerDefender;
        var spillToDefender = walkerDefender is { HasLost: false } && CombatAbilities.HasTrampleOverPlaneswalkers(attacker);
        if (!a.WasBlocked && !spillToDefender)
        {
            return attacked is null ? null
                : new CombatDamageChoice(attacker, power, [new CombatDamageRecipient(attacked, null)], Trample: false);
        }

        var trample = spillToDefender || attacked is not null && CombatAbilities.HasTrample(attacker);
        var recipients = new List<CombatDamageRecipient>(a.Blockers.Count + (spillToDefender ? 2 : trample ? 1 : 0));
        foreach (var blocker in a.Blockers)
            if (blocker.Zone == ZoneType.Battlefield)
                recipients.Add(new(blocker, Lethal(attacker, blocker)));
        if (recipients.Count == 0 && !trample) return null;
        if (trample && attacked is not null)
            recipients.Add(new(attacked, null) { Loyalty = spillToDefender ? walker?.GetEffectiveLoyalty() : null });
        if (spillToDefender) recipients.Add(new(walkerDefender!, null));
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
        if (choice.Total <= 0 || choice.Recipients.Count < 2) return false;
        if (!choice.Trample) return true;
        // Two blockers can share all the damage freely. With a single first
        // recipient there is a choice precisely when at least one point can go
        // to the next (the planeswalker, when it is a separate recipient).
        return choice.Recipients[1].Lethal is not null || choice.Total > MinimumAmount(choice, 0);
    }

    /// <summary>The lowest amount this recipient can receive in any division in this offer.</summary>
    public static int MinimumAmount(CombatDamageChoice choice, int index)
    {
        if (choice.Recipients.Count == 1) return choice.Total;
        if (!choice.Trample || index != 0 || choice.Recipients[1].Lethal is not null) return 0;
        var first = choice.Recipients[0];
        return Math.Min(choice.Total, first.Lethal ?? first.Loyalty ?? 0);
    }

    /// <summary>CR 510.1c-e, 702.19b-c: combat damage must meet the blocker
    /// and loyalty requirements before it can be assigned past them.</summary>
    public static bool IsLegal(CombatDamageChoice choice, IReadOnlyList<int>? division)
    {
        if (division is null || division.Count != choice.Recipients.Count) return false;
        long total = 0;
        var blockersLethal = true;
        var loyaltyCovered = true;
        for (var i = 0; i < division.Count; i++)
        {
            var amount = division[i];
            if (amount < 0) return false;
            total += amount;
            if (!choice.Trample) continue;

            var recipient = choice.Recipients[i];
            if (recipient.Lethal is { } lethal)
                blockersLethal &= amount >= lethal;
            else
            {
                if (amount > 0 && (!blockersLethal || !loyaltyCovered)) return false;
                if (recipient.Loyalty is { } loyalty) loyaltyCovered = amount >= loyalty;
            }
        }
        return total == choice.Total;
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
            if ((choice.Recipients[i].Lethal ?? choice.Recipients[i].Loyalty) is not { } lethal) continue;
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
