using Majik.Core.Cards;
using Majik.Core.Decisions;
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
    internal IReadOnlyList<int>? SuggestedDivision { get; init; }
    internal string? PromptNote { get; init; }
    internal Func<IReadOnlyList<int>, bool>? KeepsStepLegal { get; init; }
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
/// (CR 510.1, 802.5). Each source uses the same decision. Trample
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
        CombatState? combat = null)
    {
        Dictionary<Permanent, List<Permanent>>? blocked = null;
        List<Permanent>? blockerOrder = null;
        var sharedBlocker = false;
        Permanent? attackedWalker = null;
        var multipleWalkerAttacks = false;
        foreach (var a in attackers)
        {
            if (a.Defending is Permanent { IsBattle: false } walker)
            {
                multipleWalkerAttacks |= attackedWalker is not null;
                attackedWalker = walker;
            }
            for (var i = 0; i < a.Blockers.Count; i++)
            {
                var b = a.Blockers[i];
                blocked ??= new(ReferenceEqualityComparer.Instance);
                if (!blocked.TryGetValue(b, out var list))
                {
                    blocked[b] = list = new List<Permanent>();
                    (blockerOrder ??= []).Add(b);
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
        // A planeswalker creature can block an attacker while another attacks it.
        var sharedRecipient = sharedBlocker || multipleWalkerAttacks
            || (attackedWalker is not null && blocked?.ContainsKey(attackedWalker) == true);
        var choices = sharedRecipient ? new List<PendingDivision>() : null;
        var result = new List<AssignedCombatDamage>(attackers.Count + (blockerOrder?.Count ?? 0));

        // CR 510.1: the active player announces each attacker's division first.
        foreach (var a in attackers)
        {
            var attacker = a.Attacker;
            if (attacker.Zone != ZoneType.Battlefield || !dealsDamage(attacker)) continue;
            var power = attacker.GetEffectivePower();
            if (power <= 0) continue;
            var attacked = AttackedRecipient(a.Defending);
            // CR 702.19c and CR 702.19f: only the variant can assign beyond an attacked planeswalker.
            var walker = attacked as Permanent;
            var walkerDefender = walker is { IsBattle: false } ? walker.Controller
                : attacked is null ? combat?.RemovedPlaneswalkerDefender(attacker) : null;
            var spill = walkerDefender is { HasLost: false } && CombatAbilities.HasTrampleOverPlaneswalkers(attacker)
                ? walkerDefender : null;
            var trample = spill is not null || a.WasBlocked && attacked is not null && CombatAbilities.HasTrample(attacker);
            if (choices is null && !a.WasBlocked && spill is null)
            {
                if (attacked is not null) result.Add(new(attacker, attacked, power));
                continue;
            }
            if (choices is null && a.Blockers.Count == 1 && !trample)
            {
                var blocker = a.Blockers[0];
                if (blocker.Zone == ZoneType.Battlefield) result.Add(new(attacker, blocker, power));
                continue;
            }
            if (AttackerChoice(a, attacked, power, trample, spill) is not { } choice) continue;
            if (choices is not null)
                choices.Add(new(choice, attackingPlayerChooses));
            else if (choice.Recipients.Count == 1)
                result.Add(new(attacker, choice.Recipients[0].Target, choice.Total));
            else
                AddAssignments(result, choice, await DivideAsync(choice, attackingPlayerChooses, ct).ConfigureAwait(false));
        }

        // CR 510.1d and 802.5: each defending seat assigns its blockers in APNAP order.
        IReadOnlyList<Permanent> declaredBlockers = blockerOrder is null ? [] : blockerOrder;
        var inApnapOrder = Services.ApnapOrdering.By(
            declaredBlockers, static b => b.Controller, defendingPlayers ?? [], activePlayer: null);
        foreach (var b in inApnapOrder)
        {
            if (b.Zone != ZoneType.Battlefield || !dealsDamage(b)) continue;
            var power = b.GetEffectivePower();
            var targets = blocked![b];
            if (power <= 0 || targets.Count == 0) continue;
            if (targets.Count == 1 && choices is null)
            {
                result.Add(new(b, targets[0], power));
                continue;
            }
            var choice = new CombatDamageChoice(b, power,
                targets.Select(t => new CombatDamageRecipient(t, Lethal(b, t))).ToList(), Trample: false);
            if (choices is null)
                AddAssignments(result, choice, await DivideAsync(choice, defendingPlayerChooses, ct).ConfigureAwait(false));
            else
                choices.Add(new(choice, defendingPlayerChooses));
        }

        return choices is null ? result : await PlayDivisionsAsync(choices, ct).ConfigureAwait(false);
    }

    private readonly record struct PendingDivision(CombatDamageChoice Choice, CombatDamageChooser? Chooser);

    private static async Task<IReadOnlyList<AssignedCombatDamage>> PlayDivisionsAsync(
        IReadOnlyList<PendingDivision> choices, CancellationToken ct)
    {
        var amounts = new IReadOnlyList<int>?[choices.Count];
        for (var i = 0; i < choices.Count; i++)
            amounts[i] = await AskDivisionAsync(choices, amounts, i, note: null, ct).ConfigureAwait(false);

        // CR 510.1e — if the completed assignment falls short of lethal,
        // reopen the choices of the player who made the invalid assignment.
        // Other seats' choices still count toward the blockers' damage.
        var retries = new Dictionary<Guid, int>();
        var proposed = new SortedDictionary<int, string>();
        while (InvalidTrample(choices, amounts) is { } problem)
        {
            var (invalid, note) = problem;
            var player = AssigningSeat(choices[invalid].Choice);
            var attempts = retries.GetValueOrDefault(player);
            if (attempts < 2)
            {
                retries[player] = attempts + 1;
                var reopen = Enumerable.Range(0, choices.Count)
                    .Where(i => AssigningSeat(choices[i].Choice) == player).ToArray();
                var previous = amounts.ToArray();
                foreach (var i in reopen) amounts[i] = null;
                foreach (var i in reopen)
                    amounts[i] = await AskDivisionAsync(choices, amounts, i, note, ct, previous[i]).ConfigureAwait(false);
            }
            else
            {
                // Assigning all damage to the first recipient stops this
                // source from spilling. Each source can need this at most once.
                proposed.Add(invalid, note);
                var choice = choices[invalid].Choice;
                var fallback = new int[choice.Recipients.Count];
                fallback[0] = choice.Total;
                amounts[invalid] = fallback;
            }
        }

        // Offer each changed split once the proposed step is legal. A correction
        // has to preserve the rest of that step, so it cannot trigger another round.
        foreach (var (index, note) in proposed)
        {
            var suggested = amounts[index]!;
            var choice = WithOtherDamage(choices, amounts, index, includePossible: false) with
            {
                SuggestedDivision = suggested,
                PromptNote = note,
                KeepsStepLegal = answer => InvalidTrample(choices, amounts, (index, answer)) is null,
            };
            amounts[index] = await DivideAsync(choice, choices[index].Chooser, ct).ConfigureAwait(false);
        }

        static Guid AssigningSeat(CombatDamageChoice choice) =>
            choice.Source.Controller?.Id ?? Guid.Empty;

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
        string? note, CancellationToken ct, IReadOnlyList<int>? previous = null)
    {
        var (choice, chooser) = choices[index];
        if (choice.Trample && choice.Recipients.Count > 1)
        {
            var certain = WithOtherDamage(choices, amounts, index, includePossible: false);
            var possible = WithOtherDamage(choices, amounts, index, includePossible: true);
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
        return await DivideAsync(note is null ? choice : choice with { PromptNote = note }, chooser, ct, previous).ConfigureAwait(false);
    }

    private static (int Index, string Note)? InvalidTrample(
        IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts,
        (int Index, IReadOnlyList<int> Division)? edit = null)
    {
        for (var i = 0; i < choices.Count; i++)
        {
            var choice = choices[i].Choice;
            if (!choice.Trample || choice.Recipients.Count < 2) continue;
            var exact = WithOtherDamage(choices, amounts, i, includePossible: false, edit);
            var check = CheckDivision(exact, edit is { } candidate && candidate.Index == i ? candidate.Division : amounts[i]);
            if (!check.IsLegal) return (i, $"Revise the combat damage assignments. {check.Problem}");
        }
        return null;
    }

    private static CombatDamageChoice WithOtherDamage(
        IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts, int index, bool includePossible,
        (int Index, IReadOnlyList<int> Division)? edit = null)
    {
        var choice = choices[index].Choice;
        return choice with
        {
            Recipients = choice.Recipients.Select(r => r.Target is Permanent recipient && (r.Lethal is not null || r.Loyalty is not null)
                ? r with
                {
                    Lethal = r.Lethal is null ? null : RemainingDamage(recipient, choices, amounts, index, includePossible, forLoyalty: false, edit),
                    Loyalty = r.Loyalty is null ? null : RemainingDamage(recipient, choices, amounts, index, includePossible, forLoyalty: true, edit),
                }
                : r).ToArray(),
        };
    }

    private static int RemainingDamage(
        Permanent recipient, IReadOnlyList<PendingDivision> choices, IReadOnlyList<int>?[] amounts, int index,
        bool includePossible, bool forLoyalty, (int Index, IReadOnlyList<int> Division)? edit)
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
                var assigned = edit is { } candidate && candidate.Index == i ? candidate.Division : amounts[i];
                var damage = assigned?[target] ?? (includePossible || other.Recipients.Count == 1 ? other.Total : 0);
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
    /// (CR 702.19d).
    /// </summary>
    private static CombatDamageChoice? AttackerChoice(
        AttackingCreature a, object? attacked, int power, bool trample, Player? spill)
    {
        var attacker = a.Attacker;
        if (!a.WasBlocked && spill is null)
        {
            return attacked is null ? null
                : new CombatDamageChoice(attacker, power, [new CombatDamageRecipient(attacked, null)], Trample: false);
        }

        var recipients = new List<CombatDamageRecipient>(a.Blockers.Count + (spill is not null ? 2 : trample ? 1 : 0));
        foreach (var blocker in a.Blockers)
            if (blocker.Zone == ZoneType.Battlefield)
                recipients.Add(new(blocker, Lethal(attacker, blocker)));
        if (recipients.Count == 0 && !trample) return null;
        if (trample && attacked is not null)
        {
            var loyalty = spill is not null ? ((Permanent)attacked).GetEffectiveLoyalty() : null;
            var existing = recipients.FindIndex(r => ReferenceEquals(r.Target, attacked));
            if (existing < 0)
                recipients.Add(new(attacked, null) { Loyalty = loyalty });
            else if (loyalty is not null)
                recipients[existing] = recipients[existing] with { Loyalty = loyalty };
        }
        if (spill is not null) recipients.Add(new(spill, null));
        return new CombatDamageChoice(attacker, power, recipients, trample);
    }

    private static object? AttackedRecipient(object? defending) => defending switch
    {
        Player p => p,
        Permanent p when p.Zone == ZoneType.Battlefield && (p.IsBattle || p.IsEffectivePlaneswalker()) => p,
        _ => null,
    };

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
        return Math.Min(choice.Total, Math.Max(first.Lethal ?? 0, first.Loyalty ?? 0));
    }

    /// <summary>CR 510.1c-e, 702.19b-c: combat damage must meet the blocker
    /// and loyalty requirements before it can be assigned past them.</summary>
    public static bool IsLegal(CombatDamageChoice choice, IReadOnlyList<int>? division) =>
        CheckDivision(choice, division).IsLegal;

    internal static DecisionCheck CheckDivision(CombatDamageChoice choice, IReadOnlyList<int>? division)
    {
        if (division is null || division.Count != choice.Recipients.Count)
            return DecisionCheck.Illegal($"Provide one amount for each of the {choice.Recipients.Count} recipients.");
        long total = 0;
        var blockersLethal = true;
        var loyaltyCovered = true;
        for (var i = 0; i < division.Count; i++)
        {
            var amount = division[i];
            if (amount < 0) return DecisionCheck.Illegal("Damage amounts cannot be negative.");
            total += amount;
            if (!choice.Trample) continue;

            var recipient = choice.Recipients[i];
            if (recipient.Lethal is { } lethal)
                blockersLethal &= amount >= lethal;
            else if (amount > 0 && (!blockersLethal || !loyaltyCovered))
            {
                return DecisionCheck.Illegal(!blockersLethal ? "A blocker is short of lethal damage."
                    : "The attacked planeswalker was assigned less damage than its loyalty.");
            }
            if (recipient.Loyalty is { } loyalty) loyaltyCovered = amount >= loyalty;
        }
        if (total != choice.Total) return DecisionCheck.Illegal($"The amounts total {total}. Assign exactly {choice.Total} damage.");
        return choice.KeepsStepLegal?.Invoke(division) == false
            ? DecisionCheck.Illegal("This edit leaves another assignment in the combat damage step illegal.")
            : DecisionCheck.Legal;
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
        var remaining = choice.Total;
        var lastCreature = -1;
        for (var i = 0; i < n; i++)
        {
            var recipient = choice.Recipients[i];
            if (recipient.Lethal is null && recipient.Loyalty is null) continue;
            lastCreature = i;
            var amount = Math.Min(Math.Max(recipient.Lethal ?? 0, recipient.Loyalty ?? 0), remaining);
            division[i] = amount;
            remaining -= amount;
        }
        // The excess: to what a trampler (or an unblocked creature) attacks,
        // otherwise to the last creature.
        if (remaining > 0)
            division[choice.Recipients[n - 1].Lethal is null || lastCreature < 0 ? n - 1 : lastCreature] += remaining;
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
        CombatDamageChoice choice, CombatDamageChooser? chooser, CancellationToken ct, IReadOnlyList<int>? previous = null)
    {
        // A revision can turn the player's earlier split into a different, forced one.
        // Show the changed assignment before the step deals damage.
        if (chooser is not null && (HasChoice(choice) || choice.KeepsStepLegal is not null
            || previous is not null && !previous.SequenceEqual(DefaultDivision(choice))))
        {
            var answer = await chooser(choice, ct).ConfigureAwait(false);
            if (choice.KeepsStepLegal is not null)
            {
                var check = CheckDivision(choice, answer);
                if (!check.IsLegal) throw new InvalidOperationException(check.Problem);
            }
            return answer;
        }
        return DefaultDivision(choice);
    }
}
