using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.4 — the engine's power and toughness effects, each a
/// <see cref="ContinuousEffectDef"/> (structural step 6.6, #4588). Nothing here
/// is code that runs in the layers: a method names the objects (a selector), the
/// sublayer (the type of the part) and the numbers (quantities). The
/// <see cref="Layer"/> given to the carrier is where the legacy service applies
/// it until the reads switch (step 6.10, #4592).
///
/// <para>A card that also grants keywords has them in a layer 6 part
/// (CR 613.1f); the legacy service applies them with the rest, in the layer
/// named, as it always has.</para>
/// </summary>
public static class PtEffects
{
    /// <summary>A leveler's band (CR 711.2): base power and toughness for a
    /// range of level counters.</summary>
    public readonly record struct Band(int MinLevel, int MaxLevel, int Power, int Toughness);

    // ---- effects a spell or ability creates, on one object (CR 611.2) ----

    /// <summary>"Gets +p/+t until end of turn" (7c).</summary>
    public static DefinedEffect PumpUntilEndOfTurn(Permanent target, int p, int t) =>
        Pump(target, p, t, DurationDef.UntilEndOfTurn);

    internal static DefinedEffect Pump(Permanent target, int power, int toughness, DurationDef duration,
        ICard? source = null, Player? you = null) =>
        new(OnOne(Modify(power, toughness), duration), Layer.PT_Modify, Required(target), you, durationSource: source);

    /// <summary>"Gets +p/+t until <paramref name="controller"/>'s next turn" (7c).</summary>
    public static DefinedEffect PumpUntilNextTurnOf(Permanent target, int p, int t, Player controller)
    {
        var effect = new DefinedEffect(OnOne(Modify(p, t), DurationDef.UntilYourNextTurn), Layer.PT_Modify, Required(target));
        effect.UntilNextTurnOf(controller);
        return effect;
    }

    /// <summary>"Has base power and toughness p/t", with no duration (7b).</summary>
    public static DefinedEffect BecomesPt(
        Permanent target, int power, int toughness, ObjectTracking tracking = ObjectTracking.ThisObject) =>
        new(OnOne(Set(power, toughness), DurationDef.Indefinite), Layer.PT_SetBase, Required(target),
            whileOnBattlefield: true, tracking: tracking);

    /// <summary>"Has base power and toughness p/t until end of turn" (7b).</summary>
    public static DefinedEffect BecomesPtUntilEndOfTurn(Permanent target, int power, int toughness) =>
        new(OnOne(Set(power, toughness), DurationDef.UntilEndOfTurn), Layer.PT_SetBase, Required(target),
            whileOnBattlefield: true);

    /// <summary>"Switch its power and toughness", with no duration (7d).</summary>
    public static DefinedEffect SwitchPt(Permanent target) =>
        new(OnOne(new LayerPart.PtSwitch(), DurationDef.Indefinite), Layer.PT_Switch, Required(target),
            whileOnBattlefield: true);

    // ---- what an animated permanent's own ability sets (a manland) ----

    /// <summary>The base power and toughness of an animation (7b).</summary>
    public static DefinedEffect AnimatedBasePt(Permanent target, int power, int toughness, bool untilEndOfTurn = true) =>
        Own(target, Set(power, toughness), Layer.PT_SetBase, untilEndOfTurn);

    /// <summary>"This gets +p/+t until end of turn" of an animated land (7c).</summary>
    public static DefinedEffect AnimatedPump(Permanent target, int power, int toughness) =>
        Own(target, Modify(power, toughness), Layer.PT_Modify, untilEndOfTurn: true);

    /// <summary>"Switch this creature's power and toughness until end of turn" (7d).</summary>
    public static DefinedEffect AnimatedSwitchPt(Permanent target) =>
        Own(target, new LayerPart.PtSwitch(), Layer.PT_Switch, untilEndOfTurn: true);

    /// <summary>"Power and toughness are each equal to the number of creature
    /// cards in your graveyard", given by an animation (7b).</summary>
    public static DefinedEffect AnimatedPtFromGraveyardCreatures(Permanent target, bool untilEndOfTurn = true) =>
        Own(target,
            new LayerPart.PtSet(PtFormula.Each(Quantity.Count(Selector.CardsIn(
                ZoneType.Graveyard, ObjectFilter.Is(CardType.Creature) & ObjectFilter.OwnedByYou)))),
            Layer.PT_SetBase, untilEndOfTurn);

    // ---- static abilities of a permanent (CR 611.3) ----

    /// <summary>
    /// "[Other] [subtype] creatures [with keyword] you control get +p/+t [and
    /// have ...]" (7c). <paramref name="opponentsOnly"/> turns it on the
    /// opponents' creatures and <paramref name="allPlayers"/> on everyone's;
    /// <paramref name="includeSelf"/> keeps the source in a set it matches.
    /// </summary>
    public static DefinedStaticEffect Lord(
        Permanent source,
        CardSubtype? matchingSubtype,
        string? matchingKeyword = null,
        Quantity? power = null,
        Quantity? toughness = null,
        IReadOnlyList<string>? grantedKeywords = null,
        bool includeSelf = false,
        bool opponentsOnly = false,
        bool allPlayers = false,
        bool tokensOnly = false,
        bool tappedOnly = false)
    {
        var filter = ObjectFilter.Is(CardType.Creature);
        if (tokensOnly) filter &= ObjectFilter.Token;
        if (tappedOnly) filter &= ObjectFilter.Tapped;
        if (!allPlayers) filter &= opponentsOnly ? ObjectFilter.OpponentControls : ObjectFilter.YouControl;
        if (!includeSelf && (allPlayers || !opponentsOnly)) filter &= ObjectFilter.Other;
        if (matchingSubtype is { } subtype) filter &= ObjectFilter.Is(subtype);
        if (matchingKeyword is not null)
        {
            if (string.IsNullOrWhiteSpace(matchingKeyword))
                throw new ArgumentException("Keyword required", nameof(matchingKeyword));
            filter &= ObjectFilter.HasKeyword(matchingKeyword);
        }
        return new DefinedStaticEffect(
            ContinuousEffectDef.Of(Selector.Permanents(filter), Boost(power ?? 1, toughness ?? 1, grantedKeywords)),
            Layer.PT_Modify, Required(source));
    }

    /// <summary>The lord of one creature type.</summary>
    public static DefinedStaticEffect Lord(
        Permanent source,
        CardSubtype matchingSubtype,
        Quantity? power = null,
        Quantity? toughness = null,
        IReadOnlyList<string>? grantedKeywords = null,
        bool includeSelf = false,
        bool opponentsOnly = false,
        bool allPlayers = false,
        bool tokensOnly = false,
        bool tappedOnly = false) =>
        Lord(source, (CardSubtype?)matchingSubtype, matchingKeyword: null,
            power, toughness, grantedKeywords, includeSelf, opponentsOnly, allPlayers, tokensOnly, tappedOnly);

    /// <summary><see cref="Lord(Permanent, CardSubtype?, string?, Quantity?, Quantity?, IReadOnlyList{string}?, bool, bool, bool, bool, bool)"/>
    /// for creatures with a keyword ("creatures you control with flying get +1/+1").</summary>
    public static DefinedStaticEffect Lord(
        Permanent source,
        string matchingKeyword,
        Quantity? power = null,
        Quantity? toughness = null,
        IReadOnlyList<string>? grantedKeywords = null,
        bool includeSelf = false,
        bool opponentsOnly = false,
        bool allPlayers = false,
        bool tokensOnly = false,
        bool tappedOnly = false) =>
        Lord(source, matchingSubtype: null,
            matchingKeyword ?? throw new ArgumentNullException(nameof(matchingKeyword)),
            power, toughness, grantedKeywords, includeSelf, opponentsOnly, allPlayers, tokensOnly, tappedOnly);

    /// <summary>"Equipped/enchanted creature gets +p/+t [and has ...]"; the
    /// keyword-only form names <see cref="Layer.Abilities"/>.</summary>
    public static DefinedStaticEffect AttachedBoost(
        Permanent source,
        Quantity? power = null,
        Quantity? toughness = null,
        IReadOnlyList<string>? grantedKeywords = null,
        Layer layer = Layer.PT_Modify) =>
        new(ContinuousEffectDef.Of(Selector.AttachedTo, Boost(power ?? 0, toughness ?? 0, grantedKeywords)),
            layer, Required(source), namesSource: false);

    /// <summary><see cref="AttachedBoost"/> while the enchanted creature matches
    /// <paramref name="host"/> ("if enchanted creature is legendary").</summary>
    public static DefinedStaticEffect AttachedBoostIf(
        Permanent source,
        ObjectFilter host,
        int power = 0,
        int toughness = 0,
        IReadOnlyList<string>? grantedKeywords = null,
        Layer layer = Layer.PT_Modify) =>
        new(ContinuousEffectDef.Of(
                Selector.AttachedToMatching(ObjectFilter.Is(CardType.Creature) & host),
                Boost(power, toughness, grantedKeywords)),
            layer, Required(source));

    /// <summary>"As long as enchanted creature is [colour], it gets +p/+t".</summary>
    public static DefinedStaticEffect AttachedColorBoost(
        Permanent source,
        ManaColor requiredColor,
        int power = 0,
        int toughness = 0,
        IReadOnlyList<string>? grantedKeywords = null,
        Layer layer = Layer.PT_Modify) =>
        AttachedBoostIf(source, ObjectFilter.Is(requiredColor), power, toughness, grantedKeywords, layer);

    /// <summary>"Enchanted creature has base power and toughness p/t" (7b).</summary>
    public static DefinedStaticEffect AuraSetBasePt(Permanent aura, int power, int toughness) =>
        new(ContinuousEffectDef.Of(Selector.AttachedTo, Set(power, toughness)), Layer.PT_SetBase, Required(aura));

    /// <summary>"Creatures your opponents control have base toughness n" (7b).</summary>
    public static DefinedStaticEffect SetBaseToughness(Permanent source, int baseToughness, bool opponentsOnly = true)
    {
        var filter = ObjectFilter.Is(CardType.Creature);
        if (opponentsOnly) filter &= ObjectFilter.OpponentControls;
        return new(
            ContinuousEffectDef.Of(Selector.Permanents(filter), new LayerPart.PtSet(new PtFormula(null, baseToughness))),
            Layer.PT_SetBase, Required(source));
    }

    /// <summary>A leveler's printed bands (CR 711.2): base power and toughness
    /// by the number of level counters, nothing outside every band (7b).</summary>
    public static DefinedStaticEffect LevelBands(Permanent source, IReadOnlyList<Band> bands)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (bands.Count == 0) throw new ArgumentException("A leveler has at least one band.", nameof(bands));
        var inABand = bands
            .Select(b => ObjectFilter.SourceHasCounters(CounterType.Level, b.MinLevel, b.MaxLevel))
            .Aggregate((a, b) => a | b);
        var formula = new PtFormula(
            Quantity.ByCountersOnSource(CounterType.Level, bands.Select(b => (b.MinLevel, b.MaxLevel, b.Power))),
            Quantity.ByCountersOnSource(CounterType.Level, bands.Select(b => (b.MinLevel, b.MaxLevel, b.Toughness))));
        return new(
            ContinuousEffectDef.Of(Selector.SourceMatching(inABand), new LayerPart.PtSet(formula)),
            Layer.PT_SetBase, Required(source));
    }

    /// <summary>"Gets +p/+t as long as it's attacking" (7c).</summary>
    public static DefinedStaticEffect WhileAttacking(Permanent source, int power, int toughness) =>
        new(ContinuousEffectDef.Of(Selector.SourceMatching(ObjectFilter.Attacking), Modify(power, toughness)),
            Layer.PT_Modify, Required(source));

    /// <summary>"This gets +p/+t as long as you control a [permanent matching
    /// <paramref name="what"/>]" (7c).</summary>
    public static DefinedStaticEffect WhileYouControl(Permanent source, ObjectFilter what, int power, int toughness) =>
        new(ContinuousEffectDef.Of(Selector.SourceMatching(ObjectFilter.YouControlA(what)), Modify(power, toughness)),
            Layer.PT_Modify, Required(source));

    /// <summary>"This gets +p/+t for each [<paramref name="count"/>]" (7c).</summary>
    public static DefinedStaticEffect ForEach(Permanent source, Quantity count, int power, int toughness) =>
        new(ContinuousEffectDef.Of(Selector.Source, new LayerPart.PtModify(new PtFormula(Times(count, power), Times(count, toughness)))),
            Layer.PT_Modify, Required(source));

    private static Quantity Times(Quantity count, int each)
    {
        var total = count;
        for (var i = 1; i < each; i++) total += count;
        return total;
    }

    /// <summary>"During your turn, this gets +p/+t" (7c).</summary>
    public static DefinedStaticEffect DuringYourTurn(Permanent source, int power, int toughness) =>
        new(ContinuousEffectDef.Of(Selector.SourceMatching(ObjectFilter.DuringYourTurn), Modify(power, toughness)),
            Layer.PT_Modify, Required(source));

    // ---- an emblem (CR 114) ----

    /// <summary>"[Subtype] creatures you control get +p/+t [and have ...]", from
    /// an emblem of <paramref name="controller"/> (7c).</summary>
    public static DefinedEffect EmblemAnthem(
        Player controller,
        CardSubtype? matchingSubtype,
        int power = 1,
        int toughness = 1,
        IReadOnlyList<string>? grantedKeywords = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        var filter = ObjectFilter.YouControl & ObjectFilter.Is(CardType.Creature);
        if (matchingSubtype is { } subtype) filter &= ObjectFilter.Is(subtype);
        return new(
            new ContinuousEffectDef(
                Selector.Permanents(filter), [.. Boost(power, toughness, grantedKeywords)], DurationDef.Indefinite),
            Layer.PT_Modify, anchor: null, you: controller);
    }

    // ---- the parts ----

    private static Permanent Required(Permanent permanent) =>
        permanent ?? throw new ArgumentNullException(nameof(permanent));

    private static LayerPart Set(int power, int toughness) => new LayerPart.PtSet(PtFormula.Of(power, toughness));

    private static LayerPart Modify(int power, int toughness) => new LayerPart.PtModify(PtFormula.Of(power, toughness));

    /// <summary>The keywords (layer 6) and the modification (layer 7c); a boost
    /// of +0/+0 with keywords has only the first.</summary>
    private static LayerPart[] Boost(Quantity power, Quantity toughness, IReadOnlyList<string>? keywords)
    {
        var parts = ImmutableArray.CreateBuilder<LayerPart>(2);
        if (keywords is { Count: > 0 })
            parts.Add(new LayerPart.Abilities(AbilityChange.AddKeywords([.. keywords])));
        if (parts.Count == 0 || power.Fixed != 0 || toughness.Fixed != 0)
            parts.Add(new LayerPart.PtModify(new PtFormula(power, toughness)));
        return [.. parts];
    }

    private static ContinuousEffectDef OnOne(LayerPart part, DurationDef duration) =>
        new(Selector.Source, [part], duration);

    private static DefinedEffect Own(Permanent target, LayerPart part, Layer layer, bool untilEndOfTurn) =>
        new(OnOne(part, untilEndOfTurn ? DurationDef.UntilEndOfTurn : DurationDef.Indefinite), layer, Required(target),
            fromItself: true, whileOnBattlefield: true);
}
