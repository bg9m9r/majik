using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Keywords;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.Targeting;

namespace Majik.Core.Effects;

/// <summary>
/// CR 707.9 — "…, except …": what a copy effect changes in the values it
/// copies. The result is copiable in turn (CR 707.9b).
/// </summary>
/// <param name="Name">"Its name is …".</param>
/// <param name="PowerToughness">"It's N/N". A characteristic-defining power and
/// toughness ability is then not copied (CR 707.9d).</param>
/// <param name="AddTypes">"It's a [type] in addition to its other types".</param>
/// <param name="AddSubtypes">The same for subtypes.</param>
/// <param name="RemoveSupertypes">"It isn't legendary".</param>
/// <param name="AddKeywords">"It has [keyword]" (CR 707.9a).</param>
public sealed record CopyExceptions(
    string? Name = null,
    (int Power, int Toughness)? PowerToughness = null,
    CardType[]? AddTypes = null,
    CardSubtype[]? AddSubtypes = null,
    CardSupertype[]? RemoveSupertypes = null,
    string[]? AddKeywords = null)
{
    /// <summary>The same exceptions on the characteristics a token that's a copy is created with.</summary>
    internal Majik.Core.Tokens.TokenFactory.TokenSpec ApplyTo(Majik.Core.Tokens.TokenFactory.TokenSpec spec)
    {
        var made = spec.Abilities;
        var keywords = AddKeywords ?? [];
        return spec with
        {
            Name = Name ?? spec.Name,
            Power = PowerToughness?.Power ?? spec.Power,
            Toughness = PowerToughness?.Toughness ?? spec.Toughness,
            DefinedPowerToughness = PowerToughness is null ? spec.DefinedPowerToughness : null,
            ExtraTypes = (spec.ExtraTypes ?? []).Union((AddTypes ?? []).Where(t => t != CardType.Creature)).ToList(),
            Subtypes = (spec.Subtypes ?? []).Union(AddSubtypes ?? []).ToList(),
            Supertypes = (spec.Supertypes ?? []).Except(RemoveSupertypes ?? []).ToList(),
            Abilities = (copy, controller) =>
            {
                var all = made?.Invoke(copy, controller).ToList() ?? [];
                // CR 707.9a — the ones the copied object does not have already.
                foreach (var keyword in keywords)
                {
                    if (!all.OfType<KeywordAbility>().Any(k => k.Keyword == keyword))
                        all.Add(new KeywordAbility(keyword, copy, controller));
                }
                return all;
            },
        };
    }

    internal CopySpec ApplyTo(CopySpec copied)
    {
        var values = copied.Values;
        return copied with
        {
            Values = values with
            {
                Name = Name ?? values.Name,
                Power = PowerToughness?.Power ?? values.Power,
                Toughness = PowerToughness?.Toughness ?? values.Toughness,
                Types = values.Types.Union(AddTypes ?? []),
                Subtypes = values.Subtypes.Union(AddSubtypes ?? []),
                Supertypes = values.Supertypes.Except(RemoveSupertypes ?? []),
                Abilities = values.Abilities.AddRange((AddKeywords ?? [])
                    .Where(k => !values.Abilities.Any(a => a.Def is AbilityDef.Keyword has && has.Name == k))
                    .Select(k => AbilityInstance.Printed(new AbilityDef.Keyword(k)))),
            },
            DefinedPowerToughness = PowerToughness is null ? copied.DefinedPowerToughness : null,
            // CR 707.9a — the ones the copied object does not have already.
            ExceptionKeywords = [.. (AddKeywords ?? []).Where(k => !values.Abilities.Any(a => a.Def is AbilityDef.Keyword has && has.Name == k))],
        };
    }
}

/// <summary>
/// CR 613.2a, 707 — the engine's copy effects (layer 1), each a
/// <see cref="ContinuousEffectDef"/> with a <see cref="LayerPart.Copy"/> part
/// (#5158): the permanent takes the copiable values of another object, taken as
/// the effect is made. Later layers apply on top (CR 613).
///
/// <para>The abilities of a card built from its definition are its definition's frames, which a
/// copy materializes bound to itself (<see cref="Majik.Core.Definitions.CopiedFace"/>, the same
/// call that builds the card). The activated and triggered abilities of any other object are
/// code, so they are re-created bound to the copy by a rebind and granted in layer 6.</para>
/// </summary>
public static class CopyEffects
{
    /// <summary>
    /// <paramref name="target"/> becomes a copy of <paramref name="source"/>
    /// (CR 707.2).
    /// </summary>
    /// <param name="expiresAtEndOfTurn">"Until end of turn" (CR 514.2); else for
    /// as long as the object stays on the battlefield.</param>
    /// <param name="except">The effect's own "except …" (CR 707.9).</param>
    /// <returns>The registered effect.</returns>
    public static DefinedEffect RegisterCopy(
        ContinuousEffectsService effects,
        Permanent target,
        Permanent source,
        bool expiresAtEndOfTurn = false,
        ObjectTracking tracking = ObjectTracking.ThisObject,
        CopyExceptions? except = null)
    {
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);

        var copied = CopiableValuesOf(source);
        if (except is not null) copied = except.ApplyTo(copied);

        var copy = RegisterValues(effects, target, copied, expiresAtEndOfTurn, tracking);

        // CR 712.4, 306.5b — a copy of a transforming card with a planeswalker
        // back face up needs that face's loyalty body and loyalty abilities.
        var backFace = EffectiveBackFace(source);
        if (backFace is { Loyalty: { } startingLoyalty } && target is not Planeswalker)
        {
            // Inert on a real Planeswalker target, which keeps its own field.
            target.SetTransientLoyalty(startingLoyalty);

            // CR 707.2, 606 — bound to the copy, so "[+1]" raises its loyalty.
            var controller = target.Controller ?? target.Owner;
            if (controller != null && !string.IsNullOrWhiteSpace(backFace.OracleText))
            {
                foreach (var loyaltyAbility in
                    Majik.Core.CardData.OracleLoyaltyAbilityBinder.RebindOracleText(
                        target, backFace.OracleText!, controller))
                {
                    effects.Register(AbilityEffects.Copied(
                        target, GrantedAbility.Of(loyaltyAbility, "a copied loyalty ability"), expiresAtEndOfTurn, tracking));
                }
            }
        }

        // CR 707.2 — the copied object's abilities are the copy's: a definition card's frames, bound to
        // the copy, else the source's printed abilities re-created for it. (An object with no owner is
        // in no game: there is nothing to bind an ability to.)
        if ((target.Controller ?? target.Owner) is not null)
        {
            CopiedRegistrations? build = null;
            if (Majik.Core.Definitions.CopiedFace.DefinitionOf(copied.Origin) is { } definition)
            {
                Majik.Core.Definitions.CopiedFace.Give(target, definition, effects, expiresAtEndOfTurn, tracking);
            }
            else if (copied.Origin is { Length: > 0 } origin)
            {
                // The static abilities and replacement effects its build registers, made for the copy.
                build = CopiedRegistrations.Build(target, origin);
            }
            foreach (var ability in BindAbilities(source, target, build))
            {
                // CR 707.2 — an ability of the copy, which lives as long as the copy does.
                effects.Register(AbilityEffects.Copied(
                    target, GrantedAbility.Of(ability, "a copied ability"), expiresAtEndOfTurn, tracking));
            }
            build?.Give(effects, expiresAtEndOfTurn, tracking);
        }

        return copy;
    }

    /// <summary>The layer 1 effect that gives <paramref name="target"/> the copiable values <paramref name="copied"/>.</summary>
    internal static DefinedEffect RegisterValues(
        ContinuousEffectsService effects, Permanent target, CopySpec copied, bool expiresAtEndOfTurn, ObjectTracking tracking)
    {
        var def = new ContinuousEffectDef(
            Selector.Source,
            [new LayerPart.Copy(OnCopier(copied, target))],
            expiresAtEndOfTurn ? DurationDef.UntilEndOfTurn : DurationDef.Indefinite);
        var copy = new DefinedEffect(def, Layer.Copy, target, tracking: tracking);
        target.ActiveEffects ??= effects;
        effects.Register(copy);
        return copy;
    }

    /// <summary>Whether <paramref name="source"/> is itself a copy now (CR 707.3): a copy effect on it is live.</summary>
    internal static bool IsCopy(Permanent source) =>
        source.ActiveEffects?.RegisteredEffects.OfType<DefinedEffect>()
            .Any(e => e.Layer == Layer.Copy && ReferenceEquals(e.Anchor, source) && e.IsLive()) ?? false;

    /// <summary>
    /// CR 707.2, 707.3 — the copiable values of <paramref name="source"/> now:
    /// the face-down values if it is face down (CR 708.2a), else what it is a
    /// copy of, else what its card prints on the face that is up (CR 712.8e).
    /// Never what another effect, a counter or damage did to it.
    /// </summary>
    internal static CopySpec CopiableValuesOf(Permanent source)
    {
        if (source.IsFaceDown) return FaceDownValues(source);

        var copying = source.ActiveEffects?.RegisteredEffects.OfType<DefinedEffect>()
            .Where(e => e.Layer == Layer.Copy && ReferenceEquals(e.Anchor, source) && e.IsLive())
            .MaxBy(e => e.Timestamp);
        if (copying?.Def.Parts[0] is LayerPart.Copy { Spec: var spec })
        {
            // The power and toughness abilities are bound to a bearer: the next
            // copy binds its own.
            return spec with
            {
                // CR 707.9b — the exceptions are copiable values of what is copied next.
                ExceptionKeywords = [],
                Values = spec.Values with
                {
                    Abilities = spec.Values.Abilities.RemoveAll(static a => a.Def is not AbilityDef.Keyword),
                },
            };
        }

        var keywords = source.Abilities.OfType<KeywordAbility>().ToList();
        var numbers = source.PrintedPowerToughness;
        return new CopySpec(new ObjectCharacteristics
        {
            Name = source.Name,
            // A copy of a back face has no mana cost: mana value 0 (CR 202.3b).
            ManaCost = source.UpBackFace is null ? source.ManaCost : "",
            Colors = CardColors.GetColors(source).ToImmutableHashSet(),
            Types = source.PrintedCardTypes.ToImmutableHashSet(),
            Subtypes = source.PrintedSubtypes.ToImmutableHashSet(),
            Supertypes = source.Supertypes.ToImmutableHashSet(),
            Abilities = Keywords(keywords.Select(k => k.Keyword)
                .Concat(source.UpBackFace?.Keywords ?? Array.Empty<string>())),
            Power = numbers?.Power,
            Toughness = numbers?.Toughness,
        })
        {
            KeywordValues = keywords.Where(k => k.Arg is not null)
                .Select(k => (k.Keyword, k.Arg!.Value)).ToImmutableArray(),
            DefinedPowerToughness = source.CharacteristicPowerToughness,
            PowerToughnessModifier = source.PowerToughnessModifier,
            Origin = OriginOf(source),
        };
    }

    /// <summary>
    /// CR 707.2 — the card whose abilities a copy of <paramref name="source"/> has: the printed name
    /// of the card its copiable values were taken from, which the game's card data and the factories
    /// know. Null for an object that is no card of the pool (a token made from a spec, an object a
    /// test builds), whose abilities are the ones on the object.
    /// </summary>
    internal static string? OriginOf(Permanent source)
    {
        if (source.IsFaceDown) return null;
        if (source.IsToken) return source.CopiedCardName;
        return source.Definition is not null || source.BuiltFromCardData ? source.Name : null;
    }

    /// <summary>CR 707.2, 708.2a — the copiable values of a face-down
    /// permanent: what the layers start it from, with nothing a grant gave it.</summary>
    private static CopySpec FaceDownValues(Permanent source)
    {
        var values = (CreatureCharacteristics)ContinuousEffectsService.SeedPrintedCharacteristics(
            source, source.ActiveEffects?.GrantedAbilityObjects(source));
        return new CopySpec(new ObjectCharacteristics
        {
            Name = values.Name,
            ManaCost = values.ManaCost,
            Types = values.Types.ToImmutableHashSet(),
            Abilities = Keywords(values.Keywords),
            Power = values.Power,
            Toughness = values.Toughness,
        })
        {
            KeywordValues = values.KeywordValues.ToImmutableArray(),
        };
    }

    private static ImmutableArray<AbilityInstance> Keywords(IEnumerable<string> names) =>
        names.Distinct().Select(n => AbilityInstance.Printed(new AbilityDef.Keyword(n))).ToImmutableArray();

    /// <summary>The copied values with their power and toughness abilities bound to the copy.</summary>
    private static CopySpec OnCopier(CopySpec copied, Permanent copier)
    {
        var own = LegacyBoard.OwnPowerToughness(
            copied.DefinedPowerToughness, copied.PowerToughnessModifier, copier, layers: null);
        return copied with
        {
            Values = copied.Values with { Abilities = copied.Values.Abilities.AddRange(own) },
        };
    }

    /// <summary>
    /// The back face a creature-front card has up when that face is a
    /// planeswalker (a <see cref="Creature"/> instance with a transient loyalty
    /// body), else null: a copy of it needs the same body.
    /// </summary>
    private static Majik.Core.CardData.MDFCs.BackFaceCharacteristics? EffectiveBackFace(Permanent source) =>
        source is not Planeswalker && source.UpBackFace is { Loyalty: not null } back ? back : null;

    /// <summary>
    /// CR 707.2 — the source's printed activated, triggered and optional attack-cost
    /// abilities, the input a rebind maps over. They are still bound to
    /// <paramref name="source"/>: a rebind re-creates them bound to the copy.
    /// </summary>
    public static IReadOnlyList<IAbility> RebindablePrintedAbilities(Permanent source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Abilities
            .Where(a => a is ManaAbility or ActivatedAbility or TriggeredAbility or ExertAsItAttacksAbility)
            .ToList();
    }

    /// <summary>
    /// CR 707.2, 607.5 — give a copy the abilities of the same printed build.
    /// Links among its abilities and registrations belong to the new permanent.
    /// A concrete factory capture that cannot represent the copier is inventoried (#5432).
    /// </summary>
    public static IEnumerable<IAbility> DefaultAbilityRebind(Permanent source, Permanent target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        var origin = CopiableValuesOf(source).Origin;
        var build = Definitions.CopiedFace.DefinitionOf(origin) is null ? CopiedRegistrations.Build(target, origin) : null;
        return BindAbilities(source, target, build);
    }

    private static IEnumerable<IAbility> BindAbilities(Permanent source, Permanent target, CopiedRegistrations? build)
    {
        var controller = target.Controller ?? target.Owner
            ?? throw new InvalidOperationException("Copy target has no controller/owner to rebind abilities to.");
        if (source.IsFaceDown) return [];
        if (build is not null) return BindPrinted(build.Printed, target, controller, build.Binding);

        if (source.TokenDefinition?.Abilities is { } make)
            return make(target, controller).Where(a => a is not KeywordAbility);

        var printed = RebindablePrintedAbilities(source);
        var granted = source.ActiveEffects?.GrantedAbilityObjects(source, includeCopied: false);
        var fromDefinition = Definitions.CopiedFace.DefinitionOf(CopiableValuesOf(source).Origin) is not null;
        return BindPrinted(source, target, controller,
            Simulation.SimRebinder.ForCopiedAbility(source, target, source.Owner ?? controller, controller),
            printed.Where(a => granted?.Contains(a) != true &&
                !(fromDefinition && a is ActivatedAbility { Definition: Definitions.FrameDef })));
    }

    internal static IEnumerable<IAbility> BindPrinted(Permanent source, Permanent target, Players.Player controller,
        Simulation.SimRebinder binding, IEnumerable<IAbility>? printed = null)
    {
        var otherKind = !source.GetType().IsInstanceOfType(target);
        foreach (var ability in printed ?? RebindablePrintedAbilities(source))
        {
            var copy = binding.TryCopy(ability, otherKind);
            switch (copy)
            {
                case TriggeredAbility trigger: trigger.StartAsCopiedAbility(); break;
                case ActivatedAbility activated: activated.StartAsCopiedAbility(); break;
            }
            if (copy is not null) yield return copy;
            else if (ability is ManaAbility { RebuildFor: { } rebuild }) yield return rebuild(target, controller);
            else if (ability is ActivatedAbility { RebindSafe: true } safe) yield return safe.RebindTo(target, controller);
        }
    }
}
