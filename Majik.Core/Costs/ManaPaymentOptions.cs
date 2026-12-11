using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>What a mana payment problem is about (#3916).</summary>
public enum ManaPaymentProblemKind
{
    /// <summary>Only a source whose ability sacrifices that source can pay
    /// (an Eldrazi Spawn, a Treasure): auto-pay never gives a permanent up
    /// (CR 601.2g, 605.3a). Name it to use it.</summary>
    WouldSacrifice,
    /// <summary>Only a source whose ability sacrifices or discards something
    /// else can pay (Phyrexian Tower): the player picks what to give up.</summary>
    WouldSacrificeOrDiscard,
    /// <summary>The sources that would pay make mana this payment may not be
    /// spent on (Delighted Halfling, Cavern of Souls; CR 106.4).</summary>
    RestrictedMana,
    /// <summary>The payment holds a choice auto-pay cannot make: a Phyrexian
    /// pip is paid with its colour or 2 life (CR 107.4f), and auto-pay finds
    /// neither enough mana nor life it can pay without losing the game.</summary>
    NeedsChoice,
    /// <summary>The permanent whose own cost taps or sacrifices it is the one
    /// that would pay (CR 602.2b).</summary>
    SourceSpentByCost,
    /// <summary>The untapped sources cannot pay, together.</summary>
    TooFewSources,
    /// <summary>Only a source whose ability costs the player's last life can
    /// pay (Mana Confluence, a horizon land or a painland at 1 life): auto-pay
    /// never pays it (CR 119.4, #4023). Name it to use it.</summary>
    WouldPayLastLife,
    /// <summary>A named source cannot pay any part of this cost: it is tapped,
    /// has no mana ability that can be activated now, makes only mana this
    /// payment may not spend, or makes nothing the cost still needs.</summary>
    SourceCannotPay,
    /// <summary>The named sources each help, but together with the floating
    /// mana they do not pay the whole cost.</summary>
    SourcesDoNotPay,
    /// <summary>The Phyrexian pips named to pay with life are not pips of this
    /// cost, or the player cannot pay that much life (CR 107.4f, 119.4).</summary>
    LifeNotPayable,
}

/// <summary>
/// Why auto-pay is unavailable, or why named sources were refused (#3916).
/// <paramref name="Text"/> is for showing as it is; <paramref name="Sources"/>
/// are the permanents it is about (empty when it is about none).
/// </summary>
public sealed record ManaPaymentProblem(ManaPaymentProblemKind Kind, IReadOnlyList<ICard> Sources, string Text);

/// <summary>
/// A permanent the player may name to pay this cost (#3916): naming it with
/// enough other listed sources is accepted, and it makes mana the cost still
/// needs.
/// </summary>
/// <param name="Source">The permanent.</param>
/// <param name="Produces">What each of its mana abilities that can help makes,
/// brace form, one per ability (<c>{B}</c>, <c>{C}</c>).</param>
/// <param name="SpendsPermanent">Using it sacrifices it (a Treasure, an
/// Eldrazi Spawn): the payment uses an ability that sacrifices its source
/// only when it has no other that helps.</param>
/// <param name="CostNote">What using it costs beyond tapping it, for display
/// ("Sacrifices Eldrazi Spawn"); null when nothing more.</param>
public sealed record ManaSourceOption(ICard Source, IReadOnlyList<string> Produces, bool SpendsPermanent, string? CostNote);

/// <summary>The sources that can pay a mana prompt and, when auto-pay is
/// unavailable, why (#3916); when it is available and must use a source with
/// a cost beyond tapping, what it will pay (#4075: "Auto-pay will pay 1 life
/// for Sunbaked Canyon"), said before anything is paid.</summary>
public sealed record ManaPaymentOptions(IReadOnlyList<ManaSourceOption> Sources, ManaPaymentProblem? AutoPayUnavailable,
    IReadOnlyList<string>? AutoPayCosts = null);

public sealed partial class ManaPaymentResolver
{
    /// <summary>
    /// CR 601.2g-h, 106.4 — the permanents <paramref name="payer"/> may name to
    /// pay <paramref name="cost"/> under <paramref name="spend"/>, and the
    /// reason auto-pay is unavailable when <paramref name="autoAvailable"/> is
    /// false. The engine is the only judge: a source is listed when naming it,
    /// with the other listed sources, is accepted by
    /// <see cref="ProblemWith"/>, the same rule the payment uses. Probes only.
    /// <para>Each listed source belongs to an executable selection. The list is
    /// built only for a seat that shows the prompt (a remote player), never in
    /// a bot's search.</para>
    /// </summary>
    public ManaPaymentOptions OptionsFor(Player payer, ManaCost cost, ManaSpendContext? spend, ICard? exclude, bool autoAvailable)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        var pool = spend is { } sc ? payer.SpendablePool(sc) : payer.ManaPool.Counts;
        var listed = new List<ManaSourceOption>();
        var candidates = Payments.Payment.ManaSources(payer)
            .Where(p => !ReferenceEquals(p, exclude))
            .Select(p => (Card: p, Abilities: ManualAbilities(p, spend, cost))).Where(c => c.Abilities.Count != 0).ToList();
        var options = candidates.Select(c => c.Abilities).ToList();
        var costed = NeedsOrderedSearch(options, spend) || options.Any(group => group.Any(a => a.ExtraCost?.Mana != null));
        // Free sources commute: one successful plan with every helpful source
        // witnesses the entire list. With filters, require each source in turn.
        var ways = WaysWithMana(cost);
        var helpful = options.Select(group => (IReadOnlyList<IManaAbility>)group.Where(a =>
            a is not ProjectedManaAbility { ManaGenerated.IsZero: true } &&
            ways.Any(plain => Helps(plain, pool, ProjectedManaAbility.CountsOf(a)))).ToList()).ToList();
        var allFree = !costed && ManualPlan(payer, cost, helpful.Where(g => g.Count > 0).ToList(), spend, true) != null;
        for (var i = 0; i < candidates.Count; i++)
        {
            var card = candidates[i].Card;
            var helping = helpful[i].ToList();
            if (!costed && (!allFree || helping.Count == 0)) continue;
            if (costed)
            {
                var witness = ManualPlan(payer, cost, options, spend, everySource: false, required: i);
                if (witness is null) continue;
                var picked = witness.First(a => ReferenceEquals(a.Source, card));
                if (helping.Count == 0) helping.Add(picked);
            }
            // The payment uses an ability that sacrifices or discards only
            // when the source has no other that can be activated (PickAbilities).
            var spends = helping.All(a => a.CostSacrificesOrDiscards);
            var onlyItself = spends && helping.All(a => a.CostSacrificesOnlyItsSource);
            listed.Add(new ManaSourceOption(
                card,
                helping.Select(a => a.ManaGenerated.TotalValue == 0 ? "{?}" : a.ManaGenerated.ToBraceString()).Distinct().ToList(),
                onlyItself,
                !spends ? ExtraCostNote(helping)
                    : onlyItself ? $"Sacrifices {card.Name}"
                    : $"{card.Name}'s mana ability sacrifices or discards something"));
        }
        // #3885 — CR 601.2b: the player announces which Phyrexian pips to pay
        // with life. Auto-pay for a person pays them only with mana; when it
        // would need life, the player must name the pips. Auto-pay is then
        // unavailable, so it announces no cost (#4075: the two agree).
        if (autoAvailable && !AutoPaysWithoutLife(payer, cost, exclude, spend))
            return new ManaPaymentOptions(listed, PhyrexianChoiceNeeded(cost, Array.Empty<ManaColor>()));
        return new ManaPaymentOptions(listed, autoAvailable ? null : WhyNoAutoPay(payer, cost, spend, exclude),
            autoAvailable ? AutoPayCosts(payer, cost, spend, exclude) : null);
    }

    /// <summary>#4075 — what auto-pay will pay beyond tapping, one line per
    /// source that has such a cost; empty when it pays with free sources.</summary>
    public IReadOnlyList<string> AutoPayCosts(Player payer, ManaCost cost, ManaSpendContext? spend, ICard? exclude)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        if (!TryAutoSelectSources(payer, cost, out var auto, exclude, spend)) return Array.Empty<string>();
        if (auto.Steps is not { } abilities) return Array.Empty<string>();
        var notes = new List<string>();
        foreach (var ability in abilities.Where(a => !IsFree(a)))
        {
            var name = (ability.Source as ICard)?.Name ?? "a source";
            var extra = ability.ExtraCost;
            notes.Add(extra is { Life: > 0, Other: null, Mana: null } ? $"Auto-pay will pay {extra.Life} life for {name}"
                : extra is { Note.Length: > 0 } ? $"Auto-pay will use {name}: {extra.Note}"
                : $"Auto-pay will use {name}, which has a cost beyond tapping it");
        }
        return notes;
    }

    private IReadOnlyList<IManaAbility> ManualAbilities(ICard source, ManaSpendContext? spend, ManaCost cost) =>
        Payments.Payment.AbilitiesOf(source, _layers).Where(a => (spend is null || !spend.Value.Withholds(a)) && CouldActivateInSequence(a))
            .SelectMany(a => ProjectedManaAbility.For(a, spend, includeFeeders: true, demand: cost.MaximumManaPayment)).ToList();

    private static List<IManaAbility>? ManualPlan(Player payer, ManaCost cost, IReadOnlyList<IReadOnlyList<IManaAbility>> options,
        ManaSpendContext? spend, bool everySource, int required = -1)
    {
        foreach (var split in cost.PhyrexianSplits())
        {
            if (!Rules.LifePayment.CanPay(payer, split.Count * 2)) continue;
            if (FindPayment(payer.ManaPool, options, cost.PayPhyrexian(split), spend, everySource, required, manual: true, reservedLife: split.Count * 2) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>
    /// CR 601.2g, 106.4 — why naming <paramref name="named"/> cannot pay
    /// <paramref name="cost"/>, or null when it can. Every named source must
    /// make mana the cost still needs through an ability whose mana the
    /// payment may spend, and together with the floating mana they must pay
    /// the whole cost. <see cref="OptionsFor"/> lists exactly the sources the
    /// first part accepts.
    /// </summary>
    public ManaPaymentProblem? ProblemWith(Player payer, ManaCost cost, IReadOnlyList<ICard> named, ManaSpendContext? spend,
        ICard? exclude, string what)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(named);
        if (exclude is not null && named.FirstOrDefault(s => ReferenceEquals(s, exclude)) is { } self)
            return new(ManaPaymentProblemKind.SourceSpentByCost, new[] { self },
                $"{self.Name} is tapped or sacrificed by {what}'s own cost, so it cannot also pay its mana (CR 602.2b).");
        var pool = spend is { } sc ? payer.SpendablePool(sc) : payer.ManaPool.Counts;
        var controlled = Payments.Payment.ManaSources(payer).ToHashSet();
        if (named.All(controlled.Contains))
        {
            var options = named.Select(p => ManualAbilities(p, spend, cost)).ToList();
            if (options.All(o => o.Count > 0) && ManualPlan(payer, cost, options, spend, everySource: true) != null) return null;
        }
        foreach (var source in named)
        {
            if (WhyCannotHelp(source, cost, pool, spend, payer) is { } why)
                return new(ManaPaymentProblemKind.SourceCannotPay, new[] { source }, why);
        }
        return new(ManaPaymentProblemKind.SourcesDoNotPay, named,
            $"Those sources cannot pay all of {cost.ToBraceString()} for {what}; name more of them (CR 601.2g).");
    }

    private string? WhyCannotHelp(ICard source, ManaCost cost, ManaCounts pool, ManaSpendContext? spend, Player payer)
    {
        if (!Payments.Payment.ManaSources(payer).Any(c => ReferenceEquals(c, source)))
            return $"{source.Name} is not a permanent you control, so it cannot pay mana.";
        var all = Payments.Payment.AbilitiesOf(source, _layers);
        if (all.Count == 0) return $"{source.Name} has no mana ability.";
        var activatable = all.Where(CouldActivate).ToList();
        if (activatable.Count == 0)
            return source is Permanent { IsTapped: true } ? $"{source.Name} is tapped." : $"{source.Name}'s mana ability cannot be activated now.";
        if (HelpingAbilities(source, cost, pool, spend).Count > 0) return null;
        // Would one of its restricted abilities have helped? Then that is why.
        var restricted = HelpingAbilities(source, cost, pool, spend: null).Where(a => !Permitted(a, spend)).ToList();
        if (restricted.Count > 0)
            return $"{source.Name}'s {Which(restricted, activatable.Any(a => Permitted(a, spend)))}mana can be spent only on {RestrictionText(restricted)}, not on this (CR 106.4).";
        return $"{source.Name} makes no mana that {cost.ToBraceString()} still needs.";
    }

    /// <summary>The abilities of <paramref name="perm"/> that can be activated
    /// now, whose mana the payment may spend, and that make mana the cost still
    /// needs after the floating pool (<see cref="WaysWithMana"/>).</summary>
    private List<IManaAbility> HelpingAbilities(ICard source, ManaCost cost, ManaCounts pool, ManaSpendContext? spend)
    {
        var ways = WaysWithMana(cost);
        return Payments.Payment.AbilitiesOf(source, _layers)
            .Where(a => (spend is null || !spend.Value.Withholds(a)) && CouldActivateInSequence(a))
            .SelectMany(a => ProjectedManaAbility.For(a, spend, demand: cost.MaximumManaPayment))
            .Where(a => ways.Any(plain => Helps(plain, pool, ProjectedManaAbility.CountsOf(a))))
            .ToList();
    }

    // Every way mana alone pays the cost: each Phyrexian pip with one of its
    // colours (CR 107.4f), each hybrid pip with one of its halves (CR 107.4e).
    private static IReadOnlyList<ManaCost> WaysWithMana(ManaCost cost) =>
        cost.PayPhyrexian(Array.Empty<ManaColor>()).HybridResolutions();

    private static bool Helps(ManaCost plain, ManaCounts pool, ManaCounts output)
    {
        // A dynamic ability shows nothing before it is activated (Cabal
        // Coffers): it may help, and the payment decides.
        if (output.IsEmpty) return true;
        int needW = plain.White - pool.White;
        int needU = plain.Blue - pool.Blue;
        int needB = plain.Black - pool.Black;
        int needR = plain.Red - pool.Red;
        int needG = plain.Green - pool.Green;
        int usedColoured = Math.Min(pool.White, plain.White) + Math.Min(pool.Blue, plain.Blue)
            + Math.Min(pool.Black, plain.Black) + Math.Min(pool.Red, plain.Red) + Math.Min(pool.Green, plain.Green);
        int usedColourless = Math.Min(pool.Colorless, plain.Colorless);
        int needC = plain.Colorless - usedColourless;
        var snowForSnow = Math.Min(plain.Snow, pool.SnowLeftAfter(plain));
        int needGeneric = plain.PlainGeneric - (pool.Total - usedColoured - usedColourless - snowForSnow);
        if (plain.Snow > snowForSnow && HelpsSnow(plain, pool, output)) return true;
        return (needW > 0 && output.White > 0) || (needU > 0 && output.Blue > 0) || (needB > 0 && output.Black > 0)
            || (needR > 0 && output.Red > 0) || (needG > 0 && output.Green > 0)
            || (needC > 0 && output.Colorless > 0) || needGeneric > 0;
    }

    // CR 107.4h — with {S} unpaid: snow mana pays it, and so does other mana
    // that takes a pip floating snow mana would pay, freeing that for {S}.
    private static bool HelpsSnow(ManaCost plain, ManaCounts pool, ManaCounts output)
    {
        if (output.SnowTotal > 0) return true;
        return (plain.White > 0 && pool.Snow(ManaColor.White) > 0 && output.White > 0)
            || (plain.Blue > 0 && pool.Snow(ManaColor.Blue) > 0 && output.Blue > 0)
            || (plain.Black > 0 && pool.Snow(ManaColor.Black) > 0 && output.Black > 0)
            || (plain.Red > 0 && pool.Snow(ManaColor.Red) > 0 && output.Red > 0)
            || (plain.Green > 0 && pool.Snow(ManaColor.Green) > 0 && output.Green > 0)
            || (plain.Colorless > 0 && pool.Snow(ManaColor.Colorless) > 0 && output.Colorless > 0);
    }

    /// <summary>#3885 — whether auto-pay pays <paramref name="cost"/> with no
    /// life: the floating mana or the sources pay every Phyrexian pip with its
    /// colour. True for a cost with no Phyrexian pip.</summary>
    public bool AutoPaysWithoutLife(Player payer, ManaCost cost, ICard? exclude, ManaSpendContext? spend)
    {
        if (cost.PhyrexianPips.Count == 0) return true;
        var noLife = new SourceChoice(Array.Empty<ICard>()) { PhyrexianLife = Array.Empty<ManaColor>() };
        var pool = spend is { } sc ? payer.SpendablePool(sc) : payer.ManaPool.Counts;
        return pool.CanPay(cost.PayPhyrexian(Array.Empty<ManaColor>()))
            || TryAutoSelectSources(payer, cost, noLife, out _, exclude, spend);
    }

    /// <summary>
    /// CR 107.4f, 601.2b — a person's answer pays the Phyrexian pips it does
    /// not name with mana, and that cannot pay: the player names the pips to
    /// pay with 2 life each (the engine never spends life unasked).
    /// </summary>
    public static ManaPaymentProblem PhyrexianChoiceNeeded(ManaCost cost, IReadOnlyList<ManaColor> namedLife)
    {
        var pips = string.Concat(cost.PhyrexianSymbols());
        var named = namedLife.Count == 0 ? "no pip" : string.Concat(namedLife.Select(c => "{" + Letter(c) + "/P}"));
        return new(ManaPaymentProblemKind.NeedsChoice, Array.Empty<ICard>(),
            $"Your mana cannot pay {pips} of {cost.ToBraceString()} with {named} paid with life. Name the Phyrexian pips to pay with 2 life each (PhyrexianLifePips) and the sources for the rest, or cancel (CR 107.4f, 601.2b).");
    }

    private ManaPaymentProblem WhyNoAutoPay(Player payer, ManaCost cost, ManaSpendContext? spend, ICard? exclude)
    {
        if (cost.PhyrexianPips.Count > 0)
        {
            return PhyrexianChoiceNeeded(cost, Array.Empty<ManaColor>());
        }
        // A source auto-pay does not use: one whose ability sacrifices or discards.
        if (TrySelectSourcesAllowing(payer, cost, a => a.CostSacrificesOrDiscards, out var withSacrifice, exclude, spend))
        {
            var givers = withSacrifice.Sources.OfType<Permanent>()
                .Where(p => EffectiveManaAbilities.For(p, _layers)
                    .Where(a => Permitted(a, spend) && SafeCanActivate(a)).All(a => a.CostSacrificesOrDiscards))
                .Cast<ICard>().ToList();
            var onlyThemselves = givers.All(g => g is Permanent p
                && EffectiveManaAbilities.For(p, _layers).Where(a => a.CostSacrificesOrDiscards).All(a => a.CostSacrificesOnlyItsSource));
            var names = NameList(givers);
            return onlyThemselves
                ? new(ManaPaymentProblemKind.WouldSacrifice, givers,
                    $"Auto-pay will not sacrifice {names}; name {(givers.Count == 1 ? "it" : "them")} to pay with {(givers.Count == 1 ? "it" : "them")}.")
                : new(ManaPaymentProblemKind.WouldSacrificeOrDiscard, givers,
                    $"Auto-pay will not pay the sacrifice or discard cost of {names}'s mana ability; name the source to pay with it.");
        }
        // #4023 — a source auto-pay does not use: one that costs the last life (CR 119.4).
        if (TrySelectSourcesAllowing(payer, cost, a => CostsLastLife(a, payer) && !a.CostSacrificesOrDiscards,
                out var withLastLife, exclude, spend))
        {
            var lifers = withLastLife.Sources.OfType<Permanent>()
                .Where(p => EffectiveManaAbilities.For(p, _layers)
                    .Where(a => Permitted(a, spend) && SafeCanActivate(a)).All(a => CostsLastLife(a, payer)))
                .Cast<ICard>().ToList();
            return new(ManaPaymentProblemKind.WouldPayLastLife, lifers,
                $"Auto-pay will not pay your last life for {NameList(lifers)}; name {(lifers.Count == 1 ? "it" : "them")} to pay with {(lifers.Count == 1 ? "it" : "them")}.");
        }
        // Mana this payment may not spend (CR 106.4).
        if (spend is not null
            && TrySelectSourcesAllowing(payer, cost, _ => true, out var unrestricted, exclude, spend: null))
        {
            var restricted = unrestricted.Sources.OfType<Permanent>()
                .Where(p => EffectiveManaAbilities.For(p, _layers).Any(a => SafeCanActivate(a) && !Permitted(a, spend)))
                .ToList();
            if (restricted.Count > 0)
            {
                var text = string.Join(" ", restricted.Select(p =>
                    $"{p.Name}'s {Which(EffectiveManaAbilities.For(p, _layers).Where(a => !Permitted(a, spend)), EffectiveManaAbilities.For(p, _layers).Any(a => SafeCanActivate(a) && Permitted(a, spend)))}mana can be spent only on {RestrictionText(EffectiveManaAbilities.For(p, _layers).Where(a => !Permitted(a, spend)))}, not on this."));
                return new(ManaPaymentProblemKind.RestrictedMana, restricted.Cast<ICard>().ToList(), text + " (CR 106.4)");
            }
        }
        if (exclude is not null
            && TrySelectSourcesAllowing(payer, cost, _ => true, out var withSelf, exclude: null, spend)
            && withSelf.Sources.Any(s => ReferenceEquals(s, exclude)))
        {
            return new(ManaPaymentProblemKind.SourceSpentByCost, new[] { exclude },
                $"{exclude.Name} is tapped or sacrificed by this cost, so it cannot also pay its mana (CR 602.2b).");
        }
        return new(ManaPaymentProblemKind.TooFewSources, Array.Empty<ICard>(),
            $"Your untapped sources cannot pay {cost.ToBraceString()}.");
    }

    /// <summary>#4023 — what using the source costs beyond tapping it, from the
    /// costs its helping abilities declare (<see cref="ManaAbility.ExtraCost"/>):
    /// one note when they all cost the same, each ability's own when they
    /// differ, null when none costs anything more.</summary>
    private static string? ExtraCostNote(IReadOnlyList<IManaAbility> helping)
    {
        var withCost = helping.Where(a => a.ExtraCost is { Note.Length: > 0 }).ToList();
        if (withCost.Count == 0) return null;
        var notes = withCost.Select(a => a.ExtraCost!.Note).Distinct().ToList();
        if (withCost.Count == helping.Count && notes.Count == 1) return notes[0];
        return string.Join("; ", withCost.GroupBy(a => a.ExtraCost!.Note).Select(g =>
            $"{string.Join(", ", g.Select(a => a.ManaGenerated.ToBraceString()).Distinct())}: {g.Key}"));
    }

    private static string RestrictionText(IEnumerable<IManaAbility> abilities)
    {
        var texts = abilities.OfType<ManaAbility>().Select(a => a.SpendRestriction?.Description)
            .Where(d => !string.IsNullOrEmpty(d)).Distinct().ToList();
        return texts.Count == 0 ? "other costs" : string.Join(" or ", texts.Select(t => ("aeiouAEIOU".Contains(t![0]) ? "an " : "a ") + t));
    }

    /// <summary>"coloured " when the source also makes mana without the
    /// restriction and the restricted mana is all coloured (Delighted
    /// Halfling), "other " for any other partly restricted source, "" when all
    /// its mana is restricted.</summary>
    private static string Which(IEnumerable<IManaAbility> restricted, bool hasUnrestricted) =>
        !hasUnrestricted ? ""
        : restricted.All(a => a.ManaGenerated.TotalValue > 0 && a.ManaGenerated.Colorless == 0 && a.ManaGenerated.Generic == 0) ? "coloured "
        : "other ";

    private static string NameList(IReadOnlyList<ICard> cards)
    {
        var names = cards.Select(c => c.Name).Distinct().ToList();
        return names.Count switch
        {
            0 => "a source",
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };
    }

    private static string Letter(ManaColor c) => c switch
    {
        ManaColor.White => "W", ManaColor.Blue => "U", ManaColor.Black => "B",
        ManaColor.Red => "R", ManaColor.Green => "G", _ => "C",
    };
}
