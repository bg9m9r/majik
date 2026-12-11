using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Creature = Majik.Core.Cards.Creature;
using IEffect = Majik.Core.Abilities.IEffect;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Joraga Treespeaker — {G} Creature — Elf Druid 1/1 (Rise of the Eldrazi).
///   "Level up {1}{G} ({1}{G}: Put a level counter on this. Level up only as
///    a sorcery.)
///    LEVEL 1-4
///    1/2
///    {T}: Add {G}{G}.
///    LEVEL 5+
///    1/4
///    Elves you control have '{T}: Add {G}{G}.'"
///
/// A leveler (CR 702.87 level up, CR 711, CR 107.8 level symbols).
///
/// <list type="bullet">
/// <item><b>Level up {1}{G}</b> (CR 702.87a, 702.87b): a sorcery-speed
/// activated ability whose resolution puts one level counter on the creature
/// (<see cref="Services.CountersService.Add"/>, so a counter replacement
/// applies, CR 121.2, 614). It reads its source off the resolution context, so
/// Agatha's Soul Cauldron re-homes it to the bearer (<c>rebindSafe</c>).</item>
/// <item><b>Level bands' power and toughness</b> (CR 711.2, 711.3): one
/// <see cref="PtEffects.LevelBands"/> (layer 7b) read from the live counters.
/// Level 0 is the printed 1/1.</item>
/// <item><b>LEVEL 1-4 — {T}: Add {G}{G}</b> (CR 711.2, 613.1f): the creature has
/// the mana ability while its level counters are 1 to 4, and loses it at 5
/// (the bands do not add up).</item>
/// <item><b>LEVEL 5+ — "Elves you control have '{T}: Add {G}{G}.'"</b>
/// (CR 613.1f, 611.3a): each Elf its controller controls, Joraga included,
/// has a mana ability of its own while the level is 5 or more. A granted
/// ability is the Elf's, so it follows the Elf's controller (CR 113.7, 113.8)
/// and cannot be used by an Elf that came under control this turn
/// (CR 302.6, 605.3a).</item>
/// </list>
///
/// <para>A game builds it through <see cref="Create(CardBuildContext)"/>:
/// the three static abilities are made while it is on the battlefield and
/// gone when it leaves (CR 611.3a, 400.7).</para>
/// </summary>
[CardName("Joraga Treespeaker")]
public static class JoragaTreespeakerFactory
{
    public const string CardName = "Joraga Treespeaker";
    public const string PrintedManaCost = "{G}";
    public const string LevelUpCost = "{1}{G}";
    public const int Power = 1;
    public const int Toughness = 1;

    /// <summary>CR 107.8 — {LEVEL 1-4} band bounds.</summary>
    public const int Band1Min = 1;
    public const int Band1Max = 4;

    /// <summary>CR 107.8 — {LEVEL 5+} band lower bound.</summary>
    public const int Band2Min = 5;

    /// <summary>The {T}: Add {G}{G} mana produced by both band abilities.</summary>
    private const string ManaProduced = "{G}{G}";

    /// <summary>
    /// CR 107.8 — Joraga Treespeaker's level bands (P/T half). {LEVEL 1-4}
    /// is 1/2; {LEVEL 5+} is 1/4. Level 0 is the printed 1/1.
    /// </summary>
    public static readonly IReadOnlyList<PtEffects.Band> Bands = new[]
    {
        new PtEffects.Band(Band1Min, Band1Max, 1, 2),
        new PtEffects.Band(Band2Min, int.MaxValue, 1, 4),
    };

    /// <summary>Joraga Treespeaker as a game builds it: the leveler and its
    /// three static abilities.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);

        // CR 711.2 — the band's power and toughness.
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => PtEffects.LevelBands(card, Bands));

        // CR 711.2, 613.1f — {LEVEL 1-4}: {T}: Add {G}{G} on the creature itself.
        // The grant lifts at level 5 (CR 107.8: the bands do not add up).
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => AbilityEffects.HasWhile(
            card,
            ObjectFilter.SourceHasCounters(CounterType.Level, Band1Min, Band1Max),
            GrantedAbility.Activated("{T}: Add {G}{G}.", static bearer => BuildMana(bearer))));

        // CR 711.2, 613.1f, 611.3a — {LEVEL 5+}: Elves you control have the
        // ability; the set is not locked in, so an Elf that enters has it.
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => AbilityEffects.PermanentsHave(
            card,
            ObjectFilter.SourceHasCounters(CounterType.Level, Band2Min)
                & ObjectFilter.Is(CardType.Creature) & ObjectFilter.Is(CardSubtype.Elf) & ObjectFilter.YouControl,
            GrantedAbility.Activated("{T}: Add {G}{G}.", static member => BuildMana(member))));

        return card;
    }

    /// <summary>The creature and its level up, with no game to hold the static abilities.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Elf, CardSubtype.Druid });
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // Level up {1}{G} — CR 702.87. Sorcery-speed activated ability; its
        // resolution places one level counter on "this" creature. It reads the
        // source off the resolution context rather than the captured card, so a
        // re-home (Agatha's Soul Cauldron, CR 707.2 / 613.1f) puts the counter
        // on the bearer: rebindSafe.
        var levelUpEffect = new Effect(
            $"{CardName}: put a level counter on self",
            ctx =>
            {
                var self = (ctx.Source as Permanent) ?? abilitySource;
                Majik.Core.Services.CountersService.Add(
                    self, CounterType.Level, 1, ResolvingGame.Replacements(ctx, null), ResolvingGame.EventBus(ctx, null));
                return ValueTask.CompletedTask;
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(LevelUpCost) },
            effects: new IEffect[] { levelUpEffect },
            sorcerySpeed: true,
            rebindSafe: true));

        return card;
    }

    /// <summary>CR 107.8 — is the source currently in {LEVEL 1-4}?</summary>
    public static bool IsInBand1(Creature card)
    {
        var level = card.Counters.Count(CounterType.Level);
        return level >= Band1Min && level <= Band1Max;
    }

    /// <summary>CR 107.8 — is the source currently in {LEVEL 5+}?</summary>
    public static bool IsInBand2(Creature card) =>
        card.Counters.Count(CounterType.Level) >= Band2Min;

    /// <summary>CR 605.1 — {T}: Add {G}{G}, the bearer's own ability.</summary>
    private static ManaAbility BuildMana(Permanent bearer) =>
        new(
            source: bearer,
            controller: bearer.Controller
                ?? throw new InvalidOperationException(
                    "Cannot grant mana ability: no controller set."),
            manaGenerated: ManaCost.Parse(ManaProduced),
            canActivateCheck: ManaRead.Cost(() => bearer is Creature c && !c.IsTapped));
}
