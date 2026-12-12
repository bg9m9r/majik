using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Keywords;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.Targeting;

namespace Majik.Core.Effects;

// Rule 205.1a. When a copy exception sets card types, retain only subtypes
// of those types unless the exception also sets the subtype.
internal sealed record CopyTypeLine(ImmutableHashSet<CardType> Types, ImmutableHashSet<CardSubtype> RetainSubtypes);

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
/// <param name="Colors">The colors the copy instruction sets, if any.</param>
/// <param name="ManaCost">The mana cost the copy instruction sets. An empty string removes the mana cost.</param>
public sealed record CopyExceptions(
    string? Name = null,
    (int Power, int Toughness)? PowerToughness = null,
    CardType[]? AddTypes = null,
    CardSubtype[]? AddSubtypes = null,
    CardSupertype[]? RemoveSupertypes = null,
    string[]? AddKeywords = null,
    ValueObjects.ManaColor[]? Colors = null,
    string? ManaCost = null)
{
    internal CopyTypeLine? SetTypeLine { get; init; }

    internal CopySpec ApplyTo(CopySpec copied)
    {
        var values = copied.Values;
        return copied with
        {
            Values = values with
            {
                Names = Name is null ? values.Names : new(Name),
                ManaCost = ManaCost ?? values.ManaCost,
                Colors = Colors?.ToImmutableHashSet() ?? values.Colors,
                Power = PowerToughness?.Power ?? values.Power,
                Toughness = PowerToughness?.Toughness ?? values.Toughness,
                Types = (SetTypeLine?.Types ?? values.Types).Union(AddTypes ?? []),
                Subtypes = (SetTypeLine is { } line ? values.Subtypes.Intersect(line.RetainSubtypes) : values.Subtypes)
                    .Union(AddSubtypes ?? []),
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
/// code, so they are re-created bound to the copy by a rebind. Both are installed by the layer 1
/// effect that owns them (<see cref="CopyGifts"/>).</para>
/// </summary>
public static class CopyEffects
{
    // The layer consumes Spec. Its winning effect carries the printed build or the
    // instruction that creates the intrinsic abilities of a token or an assembled permanent.
    internal sealed record Snapshot(CopySpec Spec, IPrintedCardBuild? PrintedBuild = null,
        Func<Permanent, Players.Player, IEnumerable<IAbility>>? CreateAbilities = null)
    {
        // CR 707.8a: a token created as a copy of a physical double-faced object can turn over.
        internal bool? BackFaceUp { get; init; }
        internal bool SameOnBothFaces { get; init; }
        internal ImmutableArray<CopyExceptions> FaceExceptions { get; init; } = [];

        internal Snapshot Apply(CopyExceptions except) => this with
        {
            Spec = except.ApplyTo(Spec) with { Faces = Spec.Faces?.WithExceptions(except) },
            FaceExceptions = BackFaceUp.HasValue ? FaceExceptions.Add(except) : [],
        };
    }

    private sealed record BackFaceBuild(IPrintedCardBuild Front) : IPrintedCardBuild
    {
        public ICard Build(Players.Player owner, Game.GameServices services)
        {
            var front = (Card)Front.Build(owner, services);
            if (front.MdfcState?.CastableBackFace is { } face)
            {
                var back = (Card)face.BuildCard(owner, services.Replacements);
                back.PrintedDefinition = front.PrintedDefinition;
                back.PrintedBuild = this;
                return back;
            }
            var card = (Permanent)front;
            card.MdfcState!.TurnBackFaceUpToEnter();
            return card;
        }
    }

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

        var copied = CopiableValuesOf(source, except);

        var gifts = new CopyGifts(target, tracking);

        // CR 712.4, 306.5b — a copy of a transforming card with a planeswalker
        // back face up needs that face's loyalty body and loyalty abilities.
        // Rule 306.5b: the entering copy also needs the printed loyalty of a planeswalker front.
        var loyalty = copied.Spec.BackFaceLoyalty ?? (tracking == ObjectTracking.NextBattlefieldObject ? source.PrintedLoyalty : null);
        if (loyalty is { } startingLoyalty && target is not Planeswalker && copied.Spec.Values.Types.Contains(CardType.Planeswalker))
        {
            gifts.Add(() => target.SetTransientLoyalty(startingLoyalty),
                () => target.SetTransientLoyalty(target.UpBackFace?.Loyalty));
        }

        // CR 707.2 — the copied object's abilities are the copy's: a definition card's frames, bound to
        // the copy, else the source's printed abilities re-created for it. (An object with no owner is
        // in no game: there is nothing to bind an ability to.)
        if ((target.Controller ?? target.Owner) is not null)
        {
            if (copied.Spec.Faces is { } selected &&
                (copied.PrintedBuild is CardDefinition || selected.IsRoom || selected.IsFlip || selected.Faces.Any(f => f.Abilities.Count > 0)))
            {
                CopiedFace.Give(target, selected.IsRoom || selected.IsFlip ? selected with { Selection = FaceSelection.Both } : selected, gifts);
            }
            else
            {
                var build = copied.PrintedBuild is { } printed ? CopiedRegistrations.Build(target, printed) : null;
                foreach (var ability in BindAbilities(source, target, copied, build))
                    gifts.Add(ability);
                build?.Give(gifts);
            }
        }

        // Becoming a copy changes this object's visible characteristics. It does not give it another face.
        return RegisterValues(effects, target, copied with { BackFaceUp = null, SameOnBothFaces = false, FaceExceptions = [] },
            expiresAtEndOfTurn, tracking, gifts);
    }

    /// <summary>The layer 1 effect that gives <paramref name="target"/> the copiable values <paramref name="copied"/>.</summary>
    internal static DefinedEffect RegisterValues(
        ContinuousEffectsService effects, Permanent target, Snapshot copied, bool expiresAtEndOfTurn, ObjectTracking tracking,
        CopyGifts gifts, Snapshot? otherFace = null)
    {
        var def = new ContinuousEffectDef(
            Selector.Source,
            [new LayerPart.Copy(OnCopier(copied.Spec, target))],
            expiresAtEndOfTurn ? DurationDef.UntilEndOfTurn : DurationDef.Indefinite);
        var copy = new DefinedEffect(def, Layer.Copy, target, tracking: tracking)
        {
            Copy = gifts,
        };
        gifts.Values = copied;
        if (otherFace is not null)
            gifts.OtherFace = (otherFace, new ContinuousEffectDef(def.Affects,
                [new LayerPart.Copy(OnCopier(otherFace.Spec, target))], def.Duration));
        gifts.Stamp(copy.Timestamp);
        target.ActiveEffects ??= effects;
        effects.Register(copy);
        return copy;
    }

    /// <summary>
    /// CR 707.2, 707.3 — the copiable values of <paramref name="source"/> now:
    /// the face-down values if it is face down (CR 708.2a), else what it is a
    /// copy of, else what its card prints on the face that is up (CR 712.8e).
    /// Never what another effect, a counter or damage did to it.
    /// </summary>
    internal static Snapshot CopiableValuesOf(Permanent source, CopyExceptions? except = null, ObjectRef? sourceObject = null)
    {
        // Rule 608.2h: a trigger still refers to the particular object that left, even after a return.
        var snapshot = sourceObject is { } reference && reference != source.Ref
            ? source.Memory?.Of(reference)?.Copiable ?? throw new InvalidOperationException($"Missing copiable values for departed object {reference}.")
            : ReadSnapshot(source);
        return except is null ? snapshot : snapshot.Apply(except);
    }

    private static Snapshot ReadSnapshot(Permanent source)
    {
        if (source.IsFaceDown) return new Snapshot(FaceDownValues(source));

        var copying = source.ActiveEffects is { } service ? CopyGifts.Latest(service, source) : null;
        if (copying?.Def.Parts[0] is LayerPart.Copy { Spec: var spec })
        {
            // The power and toughness abilities are bound to a bearer: the next
            // copy binds its own.
            var active = copying.Copy?.ActiveValues ?? new Snapshot(spec);
            if (active.BackFaceUp is null && source.MdfcState is { } physical && (physical.BackFaceCharacteristics is not null || source.PrintedDefinition?.Layout == Layout.ModalDfc))
                active = active with { BackFaceUp = physical.IsBackFace, SameOnBothFaces = true };
            return active with
            {
                Spec = spec with
                {
                    // CR 707.9b — the exceptions are copiable values of what is copied next.
                    ExceptionKeywords = [],
                    Values = spec.Values with
                    {
                        Abilities = spec.Values.Abilities.RemoveAll(static a => a.Def is not AbilityDef.Keyword),
                    },
                },
            };
        }

        // CR 707.10f, 712.8: a spell cast with its back face up has only that face's
        // characteristics, but its card is turned as it enters. Read the turned print.
        var build = source.BackFaceOf?.PrintedBuild ?? source.PrintedBuild;
        if (build is not null && source is { Zone: Zones.ZoneType.Stack, MdfcState.IsBackFace: false, CastFace.Selection: FaceSelection.Back }
            && (source.Owner ?? source.Controller)?.Game is { } game)
            return ReadSnapshot(CopiedRegistrations.BuildInTemplate(game, new BackFaceBuild(build)).Printed);

        // "AttacksThisCombat" represents an instruction for this combat, outside the copiable values.
        var granted = source.ActiveEffects?.GrantedAbilityObjects(source);
        var keywords = source.AbilitiesOnUpFace
            .Where(ability => granted?.Contains(ability) != true)
            .Select(ability => (Name: KeywordAbility.NameOf(ability), Arg: (ability as KeywordAbility)?.Arg))
            .Where(keyword => keyword.Name is not null and not "AttacksThisCombat").ToList();
        var numbers = source.PrintedPowerToughness;
        var faces = SelectedFaces.Physical(source);
        var printed = new CopySpec(new ObjectCharacteristics
        {
            Names = CardNames.Printed(source, faces),
            // A copy of a back face has no mana cost: mana value 0 (CR 202.3b).
            ManaCost = source.UpBackFace is not null
                || faces is { Selection: FaceSelection.Back, Definition.Layout: Layout.Transform } ? "" : source.ManaCost,
            Colors = CardColors.GetColors(source).ToImmutableHashSet(),
            Types = source.PrintedCardTypes.ToImmutableHashSet(),
            Subtypes = source.PrintedSubtypes.ToImmutableHashSet(),
            Supertypes = source.Supertypes.ToImmutableHashSet(),
            Abilities = Keywords(keywords.Select(k => k.Name!)
                .Concat((source.UpBackFace?.Keywords ?? Array.Empty<string>()).Where(name =>
                    !keywords.Any(k => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase))))),
            Power = numbers?.Power,
            Toughness = numbers?.Toughness,
        })
        {
            KeywordValues = keywords.Where(k => k.Arg is not null)
                .Select(k => (k.Name!, k.Arg!.Value)).ToImmutableArray(),
            DefinedPowerToughness = source.CharacteristicPowerToughness,
            PowerToughnessModifier = source.PowerToughnessModifier,
            Enchant = source.PrintedSubtypes.Contains(CardSubtype.Aura) && CardData.AuraEnchant.Printed(source) is { } enchant
                ? "Enchant " + enchant.Description["target ".Length..] : null,
            Faces = faces,
            PrintedDefense = faces is null ? (source as Battle)?.StartingDefense : faces.Printed.FirstOrDefault()?.Defense,
            BackFaceLoyalty = source is not Planeswalker ? source.UpBackFace?.Loyalty : null,
        };
        var doubleFaced = build is not null && (source.MdfcState?.BackFaceCharacteristics is not null
            || source.PrintedDefinition?.Layout == Layout.ModalDfc && source.MdfcState is not null);
        if (doubleFaced && source.MdfcState!.IsBackFace && build is not BackFaceBuild)
            build = new BackFaceBuild(build!);
        return new Snapshot(printed, build, IntrinsicAbilitiesOf(source))
        {
            BackFaceUp = doubleFaced ? source.MdfcState!.IsBackFace : null,
        };
    }

    /// <summary>CR 707.2, 708.2a — the copiable values of a face-down
    /// permanent: what the layers start it from, with nothing a grant gave it.</summary>
    private static CopySpec FaceDownValues(Permanent source)
    {
        var values = (CreatureCharacteristics)ContinuousEffectsService.SeedPrintedCharacteristics(
            source, source.ActiveEffects?.GrantedAbilityObjects(source));
        var anonymous = new PrintedFace("", "", new(values.Types), default, default, values.Power, values.Toughness);
        var print = new CardDefinition("Face-down permanent", Layout.Normal,
            Seq.Of(new FaceDef(anonymous, default)), "generated:face-down");
        return new CopySpec(new ObjectCharacteristics
        {
            Names = values.Names,
            ManaCost = values.ManaCost,
            Types = values.Types.ToImmutableHashSet(),
            Abilities = Keywords(values.Keywords),
            Power = values.Power,
            Toughness = values.Toughness,
        })
        {
            KeywordValues = values.KeywordValues.ToImmutableArray(),
            Faces = new SelectedFaces(print, FaceSelection.Front),
        };
    }

    private static ImmutableArray<AbilityInstance> Keywords(IEnumerable<string> names) =>
        names.Select(n => AbilityInstance.Printed(new AbilityDef.Keyword(n))).ToImmutableArray();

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
    /// CR 707.2 — the intrinsic ability objects on the visible face, including its loyalty
    /// and static abilities. Keywords are represented in the copiable characteristics.
    /// </summary>
    public static IReadOnlyList<IAbility> RebindablePrintedAbilities(Permanent source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.IsFaceDown) return [];
        var current = source.ActiveEffects is { } service ? CopyGifts.Latest(service, source) : null;
        var fromCopy = current?.Copy?.Abilities;
        var granted = fromCopy is null ? source.ActiveEffects?.GrantedAbilityObjects(source) : null;
        return (fromCopy ?? source.AbilitiesOnUpFace)
            .Where(a => granted?.Contains(a) != true)
            .Where(a => a is not KeywordAbility)
            .ToList();
    }

    // Rule 111.4: a token can have a creation instruction, or already-built abilities
    // such as the mana abilities of a Treasure. Freeze the latter before another copy covers it.
    private static Func<Permanent, Players.Player, IEnumerable<IAbility>>? IntrinsicAbilitiesOf(Permanent source)
    {
        if (source.PrintedBuild is not null) return null;
        if (source.TokenDefinition?.Abilities is { } make) return make;
        var abilities = RebindablePrintedAbilities(source);
        return abilities.Count == 0 ? null : (target, player) => BindPrinted(source, target, player,
            Simulation.SimRebinder.ForCopiedAbility(source, target, source.Owner ?? player, player), abilities);
    }

    /// <summary>
    /// CR 707.2, 607.5 — give a copy the abilities of the same printed build.
    /// Links among its abilities and registrations belong to the new permanent.
    /// </summary>
    public static IEnumerable<IAbility> DefaultAbilityRebind(Permanent source, Permanent target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        var copied = CopiableValuesOf(source);
        // CopiedFace materializes definition frames directly on the target.
        if (copied.PrintedBuild is CardDefinition) return [];
        var build = copied.PrintedBuild is { } printed ? CopiedRegistrations.Build(target, printed) : null;
        return BindAbilities(source, target, copied, build);
    }

    private static IEnumerable<IAbility> BindAbilities(Permanent source, Permanent target, Snapshot copied, CopiedRegistrations.BoundBuild? build)
    {
        var controller = target.Controller ?? target.Owner
            ?? throw new InvalidOperationException("Copy target has no controller/owner to rebind abilities to.");
        if (source.IsFaceDown) return [];
        if (build is not null) return BindPrinted(build.Printed, target, controller, build.Binding);

        if (copied.CreateAbilities is { } make)
            return make(target, controller).Where(a => a is not KeywordAbility);

        return BindPrinted(source, target, controller,
            Simulation.SimRebinder.ForCopiedAbility(source, target, source.Owner ?? controller, controller));
    }

    internal static IEnumerable<IAbility> BindPrinted(Permanent source, Permanent target, Players.Player controller,
        Simulation.SimRebinder binding, IEnumerable<IAbility>? printed = null)
    {
        var otherKind = !source.GetType().IsInstanceOfType(target);
        foreach (var ability in printed ?? RebindablePrintedAbilities(source))
        {
            // Legacy rebuilders can construct an equivalent ability when their graph
            // cannot be rebound. Every other binding must succeed (Rule 707.2).
            var canRebuild = ability is ManaAbility { RebuildFor: not null } or ActivatedAbility { RebindSafe: true };
            var copy = binding.TryCopy(ability, otherKind && canRebuild);
            switch (copy)
            {
                case TriggeredAbility trigger: trigger.StartAsCopiedAbility(); break;
                case ActivatedAbility activated: activated.StartAsCopiedAbility(); break;
                case ConditionalSelfGrant grant: grant.StartAsCopiedAbility(); break;
            }
            copy ??= ability switch
            {
                ManaAbility { RebuildFor: { } rebuild } => rebuild(target, controller),
                ActivatedAbility { RebindSafe: true } safe => safe.RebindTo(target, controller),
                _ => null,
            };
            if (copy is null) continue;
            yield return copy;
        }
    }
}
