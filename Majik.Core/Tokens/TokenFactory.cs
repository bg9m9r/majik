using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.Core.Primitives;

namespace Majik.Core.Tokens;

/// <summary>
/// CR 111 — builds token creatures on the battlefield. The returned card
/// is marked <see cref="Permanent.IsToken"/> so SBA 704.5d removes it from
/// any zone other than the battlefield.
/// </summary>
public static class TokenFactory
{
    /// <summary>
    /// Token characteristics shape. CR 111.4 — the effect that creates a
    /// token enumerates its name, P/T, subtypes, colour, and any granted
    /// keyword abilities. Token colour is carried explicitly (not derived
    /// from a printed mana cost — tokens have none) and stamped on the
    /// resulting <see cref="Card.TokenColorsOverride"/> so
    /// <see cref="CardColors.GetColors"/> returns the correct colour set
    /// for protection / lord-style pumps / colour-matters triggers
    /// (CR 105 / CR 903.4).
    /// </summary>
    /// <param name="Colors">Explicit colour set. <c>null</c> defaults to
    /// "colourless" (an empty override is stamped so the token reports
    /// no colours regardless of any future cost-derived inference).
    /// Single-colour tokens pass a one-element list (<c>[ManaColor.White]</c>
    /// for Ocelot Pride's Cats); multi-colour tokens pass each colour
    /// (<c>[ManaColor.Blue, ManaColor.Red]</c> for Stormchaser's Talent's
    /// Mercenary).</param>
    public sealed record TokenSpec(
        string Name,
        int Power,
        int Toughness,
        IReadOnlyList<CardSubtype>? Subtypes = null,
        IReadOnlyList<string>? Keywords = null,
        IReadOnlyList<ManaColor>? Colors = null,
        // CR 111.4 / 604.3 — "with 'This token's power and toughness are each
        // equal to …'", and a copy of an object that has such an ability.
        CharacteristicPowerToughness? DefinedPowerToughness = null,
        // CR 111.4 / 613.4c — "with 'This token gets +N/+N …'", and a copy of
        // an object that has such an ability.
        PowerToughnessModifier? OwnModifier = null,
        // CR 111.4 — the card types the token has beside creature ("artifact
        // creature token").
        IReadOnlyList<CardType>? ExtraTypes = null,
        // CR 111.4 — the abilities the token is created with that are not
        // keywords ("with 'Sacrifice this token: Add {C}.'"), built for each
        // token made, so a doubled token and a copy of the token have them too.
        Func<Permanent, Player, IEnumerable<IAbility>>? Abilities = null,
        // CR 111.4, 205.4 — "legendary" and the other supertypes.
        IReadOnlyList<CardSupertype>? Supertypes = null);

    /// <summary>Create a creature token and put it onto the battlefield under
    /// the given controller. Uses <see cref="ZoneService"/> when supplied so
    /// CardMovedEvent fires (triggers Soul Warden etc.). The token's colour
    /// identity (CR 105 / CR 111.4) is stamped from
    /// <see cref="TokenSpec.Colors"/>; callers should pass the printed
    /// colour explicitly, including an empty list for colourless tokens
    /// (Wurmcoil's Wurms, Karn Scion's Constructs).
    /// <para>#4006 — the creation is a <see cref="TokenCreationIntent"/> on the
    /// controller's replacement bus, as every token creation is (CR 111.1,
    /// 614.1a): Parallel Lives or Doubling Season on the battlefield makes
    /// more. The first token made is returned; the others enter beside it. A
    /// replacement that would make none is not honoured by this overload (its
    /// callers need the token); use the counted overload for that.</para></summary>
    public static Creature CreateOnBattlefield(
        TokenSpec spec,
        Player controller,
        ZoneService? zones = null,
        bool entersTapped = false)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        if (controller == null) throw new ArgumentNullException(nameof(controller));
        if (controller.Replacements is { } bus && bus.Apply(new TokenCreationIntent(controller, spec, 1)) is { Count: > 1 } more)
        {
            var first = Mint(more.Spec, more.Controller, zones, entersTapped);
            for (var i = 1; i < more.Count; i++) Mint(more.Spec, more.Controller, zones, entersTapped);
            return first;
        }
        return Mint(spec, controller, zones, entersTapped);
    }

    private static Creature Mint(
        TokenSpec spec, Player controller, ZoneService? zones, bool entersTapped = false)
    {
        var token = BuildToken(spec, controller);
        ZoneService.PutNewObjectOntoBattlefield(token, controller, zones, entersTapped: entersTapped);
        return token;
    }

    internal static async ValueTask CreateOnBattlefieldAsync(TokenSpec spec, Player controller, ResolutionContext ctx)
    {
        var intent = new TokenCreationIntent(controller, spec, 1);
        if (controller.Replacements is { } replacements)
        {
            if (replacements.Apply(intent) is not { Count: > 0 } replaced) return;
            intent = replaced;
        }

        var zones = ResolvingGame.Zones(ctx, null) ?? ZoneServiceRegistry.Get(controller)
            ?? Game.GameBuilder.BuildDetached().Services.Zones;
        var entries = new ZoneService.NewEntry[intent.Count];
        for (var i = 0; i < entries.Length; i++)
            entries[i] = new ZoneService.NewEntry(BuildToken(intent.Spec, intent.Controller), intent.Controller);
        await zones.PutNewObjectsOntoBattlefieldAsync(entries, ctx, false, null, static _ => { }).ConfigureAwait(false);
    }

    private static Creature BuildToken(TokenSpec spec, Player controller)
    {
        var token = new Creature(
            spec.Name, manaCost: "",
            power: spec.Power, toughness: spec.Toughness,
            subtypes: spec.Subtypes ?? Array.Empty<CardSubtype>())
        {
            Owner = controller,
            Controller = controller,
            IsToken = true,
            HasSummoningSickness = true,
        };

        // CR 111.4 — stamp the token's colour identity. Always set the
        // override (even for null / empty input, where the explicit empty
        // override declares "colourless") so CardColors.GetColors stops
        // probing the empty mana cost and returns the authoritative set.
        token.SetTokenColors(spec.Colors ?? Array.Empty<ManaColor>());

        // Before it enters, so state-based actions never see its 0/0 seed.
        if (spec.DefinedPowerToughness is { } defined) token.DefinePowerToughness(defined);
        if (spec.OwnModifier is { } modifier) token.DefinePowerToughnessModifier(modifier);

        foreach (var kw in spec.Keywords ?? Array.Empty<string>())
        {
            token.AddAbility(new KeywordAbility(kw, token, controller));
        }
        foreach (var type in spec.ExtraTypes ?? Array.Empty<CardType>()) token.AddCardType(type);
        foreach (var supertype in spec.Supertypes ?? Array.Empty<CardSupertype>()) token.AddSupertype(supertype);
        if (spec.Abilities is { } abilities)
        {
            foreach (var ability in abilities(token, controller)) token.AddAbility(ability);
        }
        // CR 707.2 — what a copy of this token copies: the characteristics
        // the effect that created it gave it.
        token.TokenDefinition = spec;

        return token;
    }

    /// <summary>
    /// CR 707.2, 707.3 — the token creation instruction uses the same snapshot as any
    /// other copy, including an existing copy effect, its exceptions and face-down values.
    /// </summary>
    public static TokenSpec CopiableValuesOf(Permanent token) =>
        AsTokenSpec(CopyEffects.CopiableValuesOf(token ?? throw new ArgumentNullException(nameof(token))));

    private static TokenSpec AsTokenSpec(CopyEffects.Snapshot snapshot)
    {
        var copied = snapshot.Spec;
        var values = copied.Values;
        var numbered = copied.KeywordValues.Distinct().ToArray();
        var makeAbilities = snapshot.CreateAbilities;
        return new TokenSpec(
            Name: values.Name,
            Power: values.Power ?? 0,
            Toughness: values.Toughness ?? 0,
            Subtypes: values.Subtypes.ToArray(),
            Keywords: values.Keywords.Except(numbered.Select(k => k.Keyword)).ToArray(),
            Colors: values.Colors.ToArray(),
            DefinedPowerToughness: copied.DefinedPowerToughness,
            OwnModifier: copied.PowerToughnessModifier,
            ExtraTypes: values.Types.Where(t => t != CardType.Creature).ToArray(),
            Supertypes: values.Supertypes.ToArray(),
            Abilities: (token, controller) => numbered
                .Select(k => (IAbility)new KeywordAbility(k.Keyword, token, controller, arg: k.Value))
                .Concat(makeAbilities?.Invoke(token, controller).Where(a => a is not KeywordAbility) ?? []));
    }

    /// <summary>
    /// CR 707.2, 111.4 — "create a token that's a copy of <paramref name="source"/>", the one way
    /// every such effect makes its token(s) (Cackling Counterpart, Splinter Twin, populate, ...).
    /// The token has every copiable value of the source, abilities of every kind included: it is
    /// built as the card it copies is built (a definition card through
    /// <see cref="Majik.Core.Definitions.DefinitionBuild.Build(Majik.Core.Definitions.CardDefinition, Player)"/>,
    /// any other pool card through its original deck build), so what the build registers
    /// is its own and what it asks as it enters (CR 614.12) it asks. The effect's own "except ..."
    /// (CR 707.9) and the copy effects on the source (CR 707.3, 707.9b) are copiable values over
    /// that. A source that is no card of the pool (a token made from a spec, an object a test
    /// builds) is copied by its characteristics, with its abilities re-created for the token.
    /// Creating the tokens is a token creation like any other (CR 111.1, 614.1a).
    /// </summary>
    /// <param name="except">The effect's own exceptions (CR 707.9): "except it's 1/1", "except it has haste".</param>
    public static IReadOnlyList<Permanent> CreateCopies(
        Permanent source,
        Player controller,
        int count = 1,
        ZoneService? zones = null,
        CopyExceptions? except = null,
        bool entersTapped = false, ObjectRef? sourceObject = null, AuraEntry? auraEntry = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controller);
        var created = new List<Permanent>();
        zones ??= controller.Game?.Services.Zones;
        var copies = PrepareCopies(source, controller, count, zones, except, sourceObject);
        using var together = copies.Count > 1 ? zones?.Simultaneously() : null;
        foreach (var copy in copies)
        {
            using (copy)
                copy.Zones.PutNewObjectOntoBattlefield(copy.Token, controller: copy.Controller, entersTapped: entersTapped,
                    auraEntry: auraEntry, onEntered: created.Add);
        }
        return created;
    }

    public static async ValueTask<IReadOnlyList<Permanent>> CreateCopiesAsync(Permanent source, Player controller,
        ResolutionContext ctx, int count = 1, ZoneService? zones = null, CopyExceptions? except = null,
        bool entersTapped = false, ObjectRef? sourceObject = null, AuraEntry? auraEntry = null)
    {
        var created = new List<Permanent>();
        await PlaceCopiesAsync(PrepareCopies(source, controller, count, zones ?? controller.Game?.Services.Zones, except, sourceObject),
            ctx, entersTapped, auraEntry, created).ConfigureAwait(false);
        return created;
    }

    internal static async ValueTask<IReadOnlyList<Permanent>> CreateCopiesOfEachAsync(
        IEnumerable<Permanent> sources, Player controller, int count, ResolutionContext ctx, ZoneService? zones = null)
    {
        zones ??= controller.Game?.Services.Zones;
        var created = new List<Permanent>();
        var copies = new List<PreparedCopy>();
        foreach (var source in sources) copies.AddRange(PrepareCopies(source, controller, count, zones, null, null));
        await PlaceCopiesAsync(copies, ctx, tapped: false, attachment: null, created).ConfigureAwait(false);
        return created;
    }

    // Rule 101.4, 614.12. The copies one instruction creates are one event, prepared together.
    private static async ValueTask PlaceCopiesAsync(IReadOnlyList<PreparedCopy> copies, ResolutionContext ctx, bool tapped,
        AuraEntry? attachment, List<Permanent> created)
    {
        try
        {
            foreach (var game in copies.GroupBy(copy => copy.Zones)) // one, except for copies made outside a game
                await game.Key.PutNewObjectsOntoBattlefieldAsync(
                    game.Select(copy => new ZoneService.NewEntry(copy.Token, copy.Controller)).ToArray(),
                    ctx, tapped, attachment, created.Add).ConfigureAwait(false);
        }
        finally
        {
            foreach (var copy in copies) copy.Dispose();
        }
    }

    internal static IReadOnlyList<Permanent> CreateCopiesOfEach(
        IEnumerable<Permanent> sources, Player controller, int count, ZoneService? zones = null)
    {
        zones ??= controller.Game?.Services.Zones;
        var created = new List<Permanent>();
        using (zones?.Simultaneously())
            foreach (var source in sources)
                foreach (var copy in PrepareCopies(source, controller, count, zones, null, null))
                    using (copy) copy.Zones.PutNewObjectOntoBattlefield(copy.Token, copy.Controller, onEntered: created.Add);
        return created;
    }

    private static IReadOnlyList<PreparedCopy> PrepareCopies(Permanent source, Player controller, int count,
        ZoneService? zones, CopyExceptions? except, ObjectRef? sourceObject)
    {
        if (count <= 0) return [];
        var copied = CopyEffects.CopiableValuesOf(source, except, sourceObject);

        // What a doubler sees; the tokens themselves are made below.
        var asSpec = AsTokenSpec(copied);
        var intent = new TokenCreationIntent(controller, asSpec, count);
        if ((controller.Replacements) is { } bus)
        {
            if (bus.Apply(intent) is not { } replaced) return [];
            intent = replaced;
        }

        var copies = new PreparedCopy[intent.Count];
        for (var i = 0; i < copies.Length; i++)
            copies[i] = PrepareCopy(intent.Spec == asSpec ? copied : null, intent.Spec, intent.Controller, zones);
        return copies;
    }

    // Rule 111.12. A resolving permanent spell copy becomes a token without a creation event or doubler.
    internal static async ValueTask ResolvePermanentCopyAsync(CopyEffects.Snapshot copy, Spells.Spell spell, ZoneService? zones, ResolutionContext ctx)
    {
        var attachment = copy.Spec.Values.Subtypes.Contains(CardSubtype.Aura)
            ? AuraEntry.AttachedTo(spell.ChosenTargets.FirstOrDefault()) : null;
        using var entry = PrepareCopy(copy, AsTokenSpec(copy), spell.Controller, zones);
        if (copy.Spec.Faces is { IsRoom: true } doors) entry.Token.SetCastFace(doors.AsSpellFace());
        await entry.Zones.PutNewObjectOntoBattlefieldAsync(entry.Token, spell.Controller, ctx, ZoneType.Stack, false,
            attachment, static _ => { }, castX: spell.ChosenX).ConfigureAwait(false);
    }

    private sealed record PreparedCopy(Permanent Token, Player Controller, ZoneService Zones, Action Abandon) : IDisposable
    {
        public void Dispose()
        {
            if (Token.Zone != ZoneType.Battlefield)
                Zones.AfterTheseMoves(() => { if (Token.Zone != ZoneType.Battlefield) Abandon(); });
        }
    }

    private static PreparedCopy PrepareCopy(CopyEffects.Snapshot? copied, TokenSpec spec, Player controller, ZoneService? zones)
    {
        var game = controller.Game ?? Game.GameBuilder.BuildDetached();
        var build = new CopiedRegistrations(game.Services);
        Permanent? donor = null;
        if (copied?.PrintedBuild is { } printed)
        {
            using var scope = game.EnterScope();
            donor = (Permanent)printed.Build(controller, game.Services);
        }
        // Card construction needs a display name. The layer 1 snapshot supplies the empty
        // rules name for a face-up copy of a face-down object (Rules 707.2, 708.2a).
        var token = donor ?? BuildToken(spec.Name.Length == 0 ? spec with { Name = "Token" } : spec, controller);
        var otherFace = PrepareCopyFaces(token, copied);
        token.IsToken = true;
        token.HasSummoningSickness = true;
        // Rule 111.3: the creation instruction supplies the token's own printed characteristics.
        // These are also read directly for mana value, colours and printed P/T.
        if (otherFace is null && copied is { Spec.Values: var values })
        {
            token.SetPrintedManaCost(values.ManaCost);
            token.SetTokenColors(values.Colors.ToArray());
            foreach (var type in values.Types) token.AddCardType(type);
            foreach (var subtype in values.Subtypes) token.AddSubtype(subtype);
            if (values.Power is { } power && values.Toughness is { } toughness)
                token.SetPrintedPowerToughness(power, toughness);
        }
        copied ??= CopyEffects.CopiableValuesOf(token);

        var gifts = new CopyGifts(token, ObjectTracking.NextBattlefieldObject);
        build.Collect(token, game, gifts);
        gifts.OwnTokenBuild();
        // CR 707.9b — a subsequent copy also takes the exceptions in this snapshot.
        var effects = game.Services.Effects;
        var copy = CopyEffects.RegisterValues(effects, token, copied, false, ObjectTracking.NextBattlefieldObject, gifts, otherFace);
        return new PreparedCopy(token, controller, zones ?? game.Services.Zones, () => effects.Unregister(copy));
    }

    private static CopyEffects.Snapshot? PrepareCopyFaces(Permanent token, CopyEffects.Snapshot? copied)
    {
        if (copied?.BackFaceUp is not { } backUp)
        {
            if (copied?.Spec.Faces is { IsFlip: true } flip)
            {
                token.PrintedDefinition = flip.Definition;
                return null;
            }
            // A single-faced permanent can itself be copying either face (CR 707.8).
            if (token.MdfcState is not null) token.KeepOnlyUpFace();
            if (copied?.Spec.Faces is { IsRoom: false, Definition.Faces.Count: > 1 } supplied && supplied.Faces.FirstOrDefault() is { } face)
            {
                token.PrintedDefinition = new Definitions.CardDefinition(face.Printed.Name, Definitions.Layout.Normal,
                    Definitions.Seq.Of(face), $"token:{supplied.Definition.DefinitionKey}/{supplied.Selection}");
            }
            return null;
        }

        if (copied.SameOnBothFaces)
        {
            // An ordinary copy effect applies whichever face of its double-faced source is up.
            token.KeepOnlyUpFace();
            var values = copied.Spec.Values;
            var back = new CardData.MDFCs.BackFaceCharacteristics(values.Name, values.Types.Contains(CardType.Creature),
                values.Power ?? 0, values.Toughness ?? 0, [.. values.Types], [.. values.Subtypes],
                [.. values.Supertypes], colors: [.. values.Colors]);
            token.MdfcState = new CardData.MDFCs.MdfcState(values.Name, values.Name, back);
            if (backUp) token.MdfcState.TurnBackFaceUpToEnter();
            return copied with { BackFaceUp = !backUp };
        }

        // Read the other printed face before entry, while no battlefield effect applies. Choosing
        // the initial face does not transform a permanent (CR 707.8a, 712.14a).
        var faces = token.MdfcState!;
        if (backUp) faces.ReturnToFrontFace(); else faces.TurnBackFaceUpToEnter();
        var other = CopyEffects.CopiableValuesOf(token);
        foreach (var exception in copied.FaceExceptions) other = other.Apply(exception);
        if (backUp) faces.TurnBackFaceUpToEnter(); else faces.ReturnToFrontFace();
        return other;
    }

    /// <summary>
    /// CR 111 / CR 614 — bus-aware "create one or more tokens" entry point.
    /// Publishes a <see cref="TokenCreationIntent"/> through
    /// <paramref name="replacements"/> (when supplied) so token-doubling
    /// replacements (Doubling Season, Parallel Lives, Anointed Procession)
    /// can rewrite the count before any token is minted, then mints the
    /// post-replacement <c>Count</c> copies via
    /// <see cref="CreateOnBattlefield(TokenSpec, Player, ZoneService?)"/>.
    ///
    /// Returns the list of minted tokens (empty when the intent was
    /// cancelled or its count fell to zero). Callers that need a single
    /// token can continue calling the single-token overload directly;
    /// this overload is the recommended path whenever the number of
    /// tokens shipped is part of the printed effect ("Create two 1/1
    /// Soldier tokens", etc.).
    ///
    /// CR 616.1c — each registered doubler fires at most once per intent;
    /// two Parallel Lives stack multiplicatively (1 → 2 → 4).
    /// </summary>
    public static IReadOnlyList<Creature> CreateOnBattlefield(
        TokenSpec spec,
        Player controller,
        int count,
        ZoneService? zones,
        ReplacementBus? replacements,
        bool entersTapped = false)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        if (controller == null) throw new ArgumentNullException(nameof(controller));
        if (count <= 0) return Array.Empty<Creature>();

        var intent = new TokenCreationIntent(controller, spec, count);

        // #3979 — the game's bus when the caller has none (CR 614.1a).
        replacements ??= controller.Replacements;
        if (replacements != null)
        {
            var replaced = replacements.Apply(intent);
            if (replaced == null) return Array.Empty<Creature>();
            intent = replaced;
        }

        if (intent.Count <= 0) return Array.Empty<Creature>();

        var minted = new List<Creature>(intent.Count);
        for (int i = 0; i < intent.Count; i++)
        {
            minted.Add(Mint(intent.Spec, intent.Controller, zones, entersTapped));
        }
        return minted;
    }

    /// <summary>
    /// CR 111.10 — create <paramref name="count"/> of a predefined token. The
    /// one maker of these tokens: the card that creates one names it and adds
    /// nothing. It is one <see cref="TokenCreationIntent"/> on the controller's
    /// replacement bus, so token doublers apply (CR 111.1, 614.1a).
    /// </summary>
    /// <param name="plusOneCounters">The +1/+1 counters each enters with
    /// (CR 701.53a: incubate N creates an Incubator with N of them).</param>
    /// <param name="attachedTo">The creature a Role token is created attached
    /// to (CR 111.10j-r). A Role is not created attached to nothing, or to an
    /// object it can't enchant (CR 303.4i).</param>
    public static IReadOnlyList<Permanent> CreatePredefined(
        PredefinedToken token, Player controller, int count = 1, ZoneService? zones = null, bool entersTapped = false,
        int plusOneCounters = 0, Permanent? attachedTo = null)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(controller);
        if (count <= 0) return Array.Empty<Permanent>();

        var intent = new TokenCreationIntent(
            controller,
            new TokenSpec(token.TokenName, token.Size?.Power ?? 0, token.Size?.Toughness ?? 0, token.Subtypes, Colors: token.Colors),
            count);
        var proposed = intent.Spec;
        if (controller.Replacements is { } bus)
        {
            if (bus.Apply(intent) is not { } replaced) return Array.Empty<Permanent>();
            intent = replaced;
        }

        var made = new List<Permanent>();
        zones ??= ZoneServiceRegistry.Get(controller);
        using var together = intent.Count > 1 ? zones?.Simultaneously() : null;
        for (var i = 0; i < intent.Count; i++)
        {
            if (intent.Spec != proposed)
                ZoneService.PutNewObjectOntoBattlefield(BuildToken(intent.Spec, intent.Controller), intent.Controller,
                    zones, entersTapped: entersTapped, onEntered: made.Add);
            else if (token.IsAura)
                MintRole(token, intent.Controller, attachedTo, zones, made.Add);
            else made.Add(MintPredefined(token, intent.Controller, zones, entersTapped, plusOneCounters));
        }
        return made;
    }

    // ── Role tokens (CR 111.10j-r, 303.7) ───────────────────────────────

    private static void MintRole(PredefinedToken role, Player controller, Permanent? host, ZoneService? zones,
        Action<Permanent> onEntered)
    {
        var aura = BuildRole(role, controller);
        ZoneService.PutNewObjectOntoBattlefield(aura, controller, zones,
            auraEntry: AuraEntry.AttachedTo(host), onEntered: onEntered);
    }

    private static Permanent BuildRole(PredefinedToken role, Player controller)
    {
        var aura = new Enchantment(role.TokenName, manaCost: "", subtypes: role.Subtypes)
        {
            Owner = controller,
            Controller = controller,
            IsToken = true,
        };
        aura.SetTokenColors(role.Colors);

        if (role == PredefinedToken.WickedRole) aura.AddAbility(WickedDrain(aura, controller));
        // CR 611.3a — its static abilities work while it is on the battlefield.
        if (controller.Game?.Services.Effects is { } effects)
        {
            foreach (var build in RoleStatics(role, aura))
            {
                aura.AddBattlefieldRegistration(() =>
                {
                    var effect = build();
                    effects.Register(effect);
                    return () => effects.Unregister(effect);
                });
            }
        }

        aura.PrintedBuild = role;
        return aura;
    }

    /// <summary>The Role's "Enchanted creature …" abilities, as the continuous
    /// effects they are (CR 613.4b, 613.4c, 613.1f).</summary>
    private static IEnumerable<Func<ContinuousEffect>> RoleStatics(PredefinedToken role, Permanent aura)
    {
        if (role == PredefinedToken.CursedRole)
        {
            yield return () => PtEffects.AuraSetBasePt(aura, 1, 1);
            yield break;
        }
        if (role == PredefinedToken.YoungHeroRole)
        {
            yield return () => AbilityEffects.AttachedHas(aura, GrantedAbility.Triggered(
                "Whenever this creature attacks, if its toughness is 3 or less, put a +1/+1 counter on it.", YoungHeroGrowth));
            yield break;
        }
        if (role == PredefinedToken.VirtuousRole)
        {
            yield return () => PtEffects.AttachedBoost(aura, EnchantmentsYouControl, EnchantmentsYouControl);
            yield break;
        }

        yield return () => PtEffects.AttachedBoost(aura, power: 1, toughness: 1);
        if (role == PredefinedToken.MonsterRole)
            yield return () => AbilityEffects.AttachedHas(aura, GrantedAbility.Keyword("Trample"));
        else if (role == PredefinedToken.RoyalRole)
        {
            // CR 702.21a — ward is the keyword and the triggered ability it stands for.
            yield return () => AbilityEffects.AttachedHas(aura, GrantedAbility.Keyword("Ward", 1));
            yield return () => AbilityEffects.AttachedHas(aura, GrantedAbility.Triggered("ward {1}", RoyalWard));
        }
        else if (role == PredefinedToken.SorcererRole)
            yield return () => AbilityEffects.AttachedHas(aura, GrantedAbility.Triggered("Whenever this creature attacks, scry 1.", SorcererScry));
    }

    /// <summary>"For each enchantment you control": the Role's controller's.</summary>
    private static Quantity EnchantmentsYouControl =>
        Quantity.Count(Selector.Permanents((ObjectFilter.Is(CardType.Enchantment)) & ObjectFilter.YouControl));

    /// <summary>"ward {1}" (CR 702.21a).</summary>
    private static IAbility RoyalWard(Permanent bearer) =>
        Majik.Core.Keywords.WardTriggerWiring.Build(
            new Majik.Core.Keywords.WardEffect(bearer, ManaCost.Parse("{1}")), bearer.Controller ?? bearer.Owner!);

    /// <summary>"Whenever this creature attacks, scry 1."</summary>
    private static IAbility SorcererScry(Permanent bearer)
    {
        var controller = bearer.Controller ?? bearer.Owner!;
        return new TriggeredAbility(
            source: bearer,
            controller: controller,
            condition: Triggers.OnAttackSelf(bearer),
            effects: new[] { ScryOne.ToResolveEffect()(bearer, controller, null, -1) },
            activeZones: new[] { ZoneType.Battlefield });
    }

    private static readonly Majik.Core.CardData.Definitions.ScrySelfEffectDef ScryOne = new() { Amount = 1 };

    /// <summary>"Whenever this creature attacks, if its toughness is 3 or
    /// less, put a +1/+1 counter on it." The condition is checked as it
    /// triggers and again as it resolves (CR 603.4).</summary>
    private static IAbility YoungHeroGrowth(Permanent bearer) =>
        new TriggeredAbility(
            source: bearer,
            controller: bearer.Controller ?? bearer.Owner!,
            condition: Triggers.OnAttackSelf(bearer),
            effects: new[]
            {
                new Effect("put a +1/+1 counter on it", ctx =>
                {
                    if (bearer.Zone == ZoneType.Battlefield && bearer.GetEffectiveToughness() <= 3)
                    {
                        CountersService.Add(bearer, Majik.Core.Counters.CounterType.PlusOnePlusOne, 1, ResolvingGame.Replacements(ctx, null));
                    }
                    return ValueTask.CompletedTask;
                }),
            },
            interveningIf: () => bearer.GetEffectiveToughness() <= 3,
            activeZones: new[] { ZoneType.Battlefield });

    /// <summary>"When this token is put into a graveyard from the battlefield,
    /// each opponent loses 1 life."</summary>
    private static TriggeredAbility WickedDrain(Permanent aura, Player controller) =>
        new(
            source: aura,
            controller: controller,
            condition: Triggers.OnDies(aura),
            effects: new[] { EachOpponentLosesOne.ToResolveEffect()(aura, controller, null, -1) },
            activeZones: new[] { ZoneType.Battlefield });

    private static readonly Majik.Core.CardData.Definitions.LoseLifeEachOpponentEffectDef EachOpponentLosesOne = new() { Amount = 1 };

    private static Permanent MintPredefined(
        PredefinedToken token, Player controller, ZoneService? zones, bool entersTapped, int plusOneCounters)
    {
        var permanent = BuildPredefined(token, controller);
        ZoneService.PutNewObjectOntoBattlefield(permanent, controller, zones, entersTapped: entersTapped, plusOneCounters: plusOneCounters);
        return permanent;
    }

    internal static Permanent BuildPredefined(PredefinedToken token, Player controller)
    {
        if (token.IsAura) return BuildRole(token, controller);
        // CR 111.10d — the Walker is a creature with no abilities.
        if (token.Size is { } size)
            return BuildToken(new TokenSpec(token.TokenName, size.Power, size.Toughness, token.Subtypes, Colors: token.Colors), controller);

        Permanent permanent = token.Type == CardType.Enchantment
            ? new Enchantment(token.TokenName, manaCost: "", subtypes: token.Subtypes)
            : new Artifact(token.TokenName, "", subtypes: token.Subtypes);
        permanent.Owner = controller;
        permanent.Controller = controller;
        permanent.IsToken = true;
        // CR 111.10 — every predefined token but the Walker is colorless.
        permanent.SetTokenColors(token.Colors);
        if (token.BackFace is { } back)
        {
            // CR 111.10i, 712.8d-e — a double-faced token: the quoted ability is its front face's.
            permanent.MdfcState = new Majik.Core.CardData.MDFCs.MdfcState(
                token.TokenName, back.Name,
                new Majik.Core.CardData.MDFCs.BackFaceCharacteristics(
                    back.Name, back.Types.Contains(CardType.Creature), back.Power, back.Toughness, back.Types, back.Subtypes));
            foreach (var ability in PredefinedAbilities(token, permanent, controller)) permanent.AddFrontFaceAbility(ability);
        }
        else
        {
            foreach (var ability in PredefinedAbilities(token, permanent, controller)) permanent.AddAbility(ability);
        }

        permanent.PrintedBuild = token;
        return permanent;
    }

    /// <summary>
    /// CR 701.47a — the token amass creates: a 0/0 black [subtype] Army
    /// creature token. One <see cref="TokenCreationIntent"/> on the
    /// controller's replacement bus, as every token creation is (CR 111.1,
    /// 614.1a), so a token doubler makes more and all of them are returned;
    /// none when a replacement makes none. <see cref="Keywords.AmassAction"/>
    /// then puts the counters on the one the player chooses.
    /// </summary>
    public static IReadOnlyList<Creature> CreateArmy(
        Player controller,
        CardSubtype subtype,
        ZoneService? zones = null)
    {
        ArgumentNullException.ThrowIfNull(controller);

        var subtypes = subtype == CardSubtype.Army
            ? new[] { CardSubtype.Army }
            : new[] { subtype, CardSubtype.Army };
        // CR 111.4 — a token's name is its subtypes plus "Token" when the
        // effect gives no other: "Zombie Army".
        var spec = new TokenSpec(
            subtype == CardSubtype.Army ? "Army" : $"{subtype} Army", Power: 0, Toughness: 0,
            Subtypes: subtypes, Colors: new[] { ManaColor.Black });
        return CreateOnBattlefield(spec, controller, count: 1, zones, replacements: null);
    }

    /// <summary>One Treasure (CR 111.10a): <see cref="CreatePredefined"/>.</summary>
    public static Artifact CreateTreasure(Player controller, ZoneService? zones = null, bool entersTapped = false) =>
        (Artifact)CreatePredefined(PredefinedToken.Treasure, controller, zones: zones, entersTapped: entersTapped)[0];

    /// <summary>One Clue (CR 111.10f): <see cref="CreatePredefined"/>.</summary>
    public static Artifact CreateClue(Player controller, ZoneService? zones = null) =>
        (Artifact)CreatePredefined(PredefinedToken.Clue, controller, zones: zones)[0];

    /// <summary>One Food (CR 111.10b): <see cref="CreatePredefined"/>.</summary>
    public static Artifact CreateFood(Player controller, ZoneService? zones = null) =>
        (Artifact)CreatePredefined(PredefinedToken.Food, controller, zones: zones)[0];

    /// <summary>One Blood (CR 111.10g): <see cref="CreatePredefined"/>.</summary>
    public static Artifact CreateBlood(Player controller, ZoneService? zones = null) =>
        (Artifact)CreatePredefined(PredefinedToken.Blood, controller, zones: zones)[0];

    /// <summary>One Map (CR 111.10s): <see cref="CreatePredefined"/>.</summary>
    public static Artifact CreateMap(Player controller, ZoneService? zones = null) =>
        (Artifact)CreatePredefined(PredefinedToken.Map, controller, zones: zones)[0];

    /// <summary>One Powerstone (CR 111.10h): <see cref="CreatePredefined"/>.</summary>
    public static Artifact CreatePowerstone(Player controller, ZoneService? zones = null) =>
        (Artifact)CreatePredefined(PredefinedToken.Powerstone, controller, zones: zones)[0];

    /// <summary>One Shard (CR 111.10e): <see cref="CreatePredefined"/>.</summary>
    public static Enchantment CreateShard(Player controller, ZoneService? zones = null) =>
        (Enchantment)CreatePredefined(PredefinedToken.Shard, controller, zones: zones)[0];

    /// <summary>
    /// CR 111.10h — "This mana can't be spent to cast a nonartifact spell", so
    /// it also pays for any ability. A static so equal restrictions share one
    /// instance (delegate references compare by identity).
    /// </summary>
    public static readonly SpendRestriction PowerstoneSpendRestriction =
        new("artifact spell",
            spell => spell?.Card != null && CurrentTypes.HasType(spell.Card, CardType.Artifact),
            abilityPredicate: static _ => true);

    /// <summary>Eldrazi Spawn (CR 111.10): colorless creature token, 0/1, with
    /// "Sacrifice this creature: Add {C}." mana ability. CR 605.1 — the
    /// sacrifice rides the activation as a non-{T} additional cost (no tap):
    /// activating the ability sacrifices the token (CR 701.16, battlefield →
    /// owner's graveyard) and adds {C}. Because the cost has no {T}, the
    /// ability is usable even while the token is tapped or summoning-sick
    /// (CR 605.3a only gates {T} costs).</summary>
    public static Creature CreateEldraziSpawn(Player controller, ZoneService? zones = null)
    {
        if (controller == null) throw new ArgumentNullException(nameof(controller));

        var token = new Creature("Eldrazi Spawn", manaCost: "",
            power: 0, toughness: 1,
            subtypes: new[] { CardSubtype.Eldrazi, CardSubtype.Spawn })
        {
            Owner = controller,
            Controller = controller,
            IsToken = true,
            HasSummoningSickness = true,
        };
        Permanent abilitySource = token;
        // CR 111.10 — Eldrazi Spawn tokens are colourless creatures.
        token.SetTokenColors(Array.Empty<ManaColor>());

        // "Sacrifice this creature: Add {C}." — a sacrifice-cost (no-tap) mana
        // ability. tapsAsCost:false so summoning sickness / a tapped state
        // don't gate it; the additionalCostPayer performs the sacrifice
        // (CR 701.16) inline. canActivateCheck guards against a second
        // activation once the token has left the battlefield. Same pattern as
        // Lotus Petal, minus the tap.
        token.AddAbility(new ManaAbility(
            source: token,
            controller: controller,
            manaGenerated: Majik.Core.ValueObjects.ManaCost.Parse("C"),
            canActivateCheck: ManaRead.Cost(() => abilitySource.Zone == ZoneType.Battlefield),
            additionalCostPayer: _ => ManaAbilityCosts.SacrificeSource(abilitySource),
            tapsAsCost: false) { CostSacrificesOrDiscards = true, CostSacrificesOnlyItsSource = true });

        // CR 111.1-2 — a token is put onto the battlefield from no zone (#3933).
        ZoneService.PutNewObjectOntoBattlefield(token, controller, zones);

        return token;
    }

    /// <summary>
    /// Build the <see cref="ManaCost"/> a Treasure's single-colour mana option
    /// produces right now. The printed Treasure adds ONE pip of
    /// <paramref name="pip"/>; under a Goldspan-style modifier the controller
    /// controls (<see cref="TreasureManaModifierStaticAbility.ManaMultiplierFor"/>)
    /// the option adds N pips of that SAME colour ("two mana of any one color",
    /// CR 611.2). Evaluated at activation time (CR 605.1) so the live board
    /// decides the amount — no re-binding of the Treasure's abilities when a
    /// modifier enters or leaves.
    /// </summary>
    private static ManaCost BuildTreasureMana(string pip, IEnumerable<ICard> battlefield)
    {
        var multiplier = TreasureManaModifierStaticAbility.OnBattlefield(battlefield);
        return ManaCost.Parse(string.Concat(Enumerable.Repeat($"{{{pip}}}", multiplier)));
    }

    /// <summary>The abilities of a predefined token, bound to
    /// <paramref name="source"/>. An effect reads "you" and its targets from the
    /// resolution, so a copy's ability is the copy's controller's.</summary>
    private static IEnumerable<IAbility> PredefinedAbilities(
        PredefinedToken token, Permanent source, Player controller)
    {
        if (token == PredefinedToken.Treasure)
            return new[] { "W", "U", "B", "R", "G" }.Select(pip => TreasureMana(source, controller, pip));
        if (token == PredefinedToken.Powerstone)
            return new[] { PowerstoneMana(source, controller) };
        if (token == PredefinedToken.Food) return new[] { FoodAbility(source, controller) };
        if (token == PredefinedToken.Clue) return new[] { ClueAbility(source, controller) };
        if (token == PredefinedToken.Blood) return new[] { BloodAbility(source, controller) };
        if (token == PredefinedToken.Map) return new[] { MapAbility(source, controller) };
        if (token == PredefinedToken.Shard) return new[] { ShardAbility(source, controller) };
        if (token == PredefinedToken.Gold)
            return new[] { "W", "U", "B", "R", "G" }.Select(pip => GoldMana(source, controller, pip));
        if (token == PredefinedToken.Junk) return new[] { JunkAbility(source, controller) };
        if (token == PredefinedToken.Lander) return new[] { LanderAbility(source, controller) };
        if (token == PredefinedToken.Incubator) return new[] { IncubatorAbility(source, controller) };
        throw new ArgumentOutOfRangeException(nameof(token), token.Name, "not a predefined token the engine makes");
    }

    /// <summary>"{T}, Sacrifice this token: Add one mana of any color." — one
    /// option per colour, so a mana picker can satisfy any pip. The amount is
    /// read on activation (Goldspan Dragon).</summary>
    private static ManaAbility TreasureMana(Permanent source, Player controller, string pip) =>
        new(
            source: source,
            controller: controller,
            manaGenerator: ManaRead.Battlefield(source, cards => BuildTreasureMana(pip, cards)),
            canActivateCheck: ManaRead.Cost(() => !source.IsTapped && source.Zone == ZoneType.Battlefield),
            additionalCostPayer: _ => ManaAbilityCosts.SacrificeSource(source))
        {
            CostSacrificesOrDiscards = true,
            CostSacrificesOnlyItsSource = true,
            RebuildFor = (copy, you) => TreasureMana(copy, you, pip),
        };

    /// <summary>"Sacrifice this token: Add one mana of any color." (CR
    /// 111.10c) — no {T}, so a tapped Gold still pays (CR 605.3a gates only
    /// {T} costs).</summary>
    private static ManaAbility GoldMana(Permanent source, Player controller, string pip) =>
        new(
            source: source,
            controller: controller,
            manaGenerated: ManaCost.Parse(pip),
            canActivateCheck: ManaRead.Cost(() => source.Zone == ZoneType.Battlefield),
            additionalCostPayer: _ => ManaAbilityCosts.SacrificeSource(source),
            tapsAsCost: false)
        {
            CostSacrificesOrDiscards = true,
            CostSacrificesOnlyItsSource = true,
            RebuildFor = (copy, you) => GoldMana(copy, you, pip),
        };

    /// <summary>"{T}: Add {C}. This mana can't be spent to cast a nonartifact
    /// spell."</summary>
    private static ManaAbility PowerstoneMana(Permanent source, Player controller) =>
        new(source, controller, ManaCost.Parse("C"), canActivateCheck: null, PowerstoneSpendRestriction)
        {
            RebuildFor = PowerstoneMana,
        };

    /// <summary>"{2}, {T}, Sacrifice this token: You gain 3 life."</summary>
    private static ActivatedAbility FoodAbility(Permanent source, Player controller) =>
        Ability(PredefinedToken.Food, source, controller, "2", tap: true,
            static ctx =>
            {
                Fx.GainLife(ctx.Controller, 3);
                return ValueTask.CompletedTask;
            });

    /// <summary>"{2}, Sacrifice this token: Draw a card."</summary>
    private static ActivatedAbility ClueAbility(Permanent source, Player controller) =>
        Ability(PredefinedToken.Clue, source, controller, "2", tap: false, static ctx => DrawOne(ctx));

    /// <summary>"{1}, {T}, Discard a card, Sacrifice this token: Draw a card."</summary>
    private static ActivatedAbility BloodAbility(Permanent source, Player controller) =>
        Ability(PredefinedToken.Blood, source, controller, "1", tap: true, static ctx => DrawOne(ctx),
            new DiscardACardCost());

    /// <summary>"{2}, Sacrifice this token: Scry 1, then draw a card."</summary>
    private static ActivatedAbility ShardAbility(Permanent source, Player controller) =>
        Ability(PredefinedToken.Shard, source, controller, "2", tap: false,
            static async ctx =>
            {
                var you = ctx.Controller;
                await Majik.Core.Keywords.ScryAction.RunAsync(you, 1, ctx, keepUnasked: true).ConfigureAwait(false);
                await DrawOne(ctx).ConfigureAwait(false);
            });

    /// <summary>"{1}, {T}, Sacrifice this token: Target creature you control
    /// explores. Activate only as a sorcery." (CR 701.44).</summary>
    private static ActivatedAbility MapAbility(Permanent source, Player controller) =>
        Ability(PredefinedToken.Map, source, controller, "1", tap: true,
            static async ctx =>
            {
                // CR 608.2b — an illegal or absent target explores nothing.
                if (ctx.ChosenTargets is not [[Permanent target, ..], ..]) return;
                if (target.Zone != ZoneType.Battlefield || !target.IsEffectivelyCreature()) return;
                var explorerController = target.Controller ?? ctx.Controller;
                await Majik.Core.Keywords.ExploreAction.ExploreAsync(
                    creature: target,
                    controller: explorerController,
                    decisions: ctx.Decisions,
                    game: ctx.Game,
                    replacements: null,
                    eventBus: null,
                    zones: ZoneServiceRegistry.Get(explorerController),
                    ct: ctx.Ct).ConfigureAwait(false);
            },
            targets: new[]
            {
                Majik.Core.CardData.Definitions.TargetFilters.ToTargetRequest(
                    "creature_you_control", "explore", BotIntent.Buff),
            },
            sorcerySpeed: true);

    /// <summary>"{T}, Sacrifice this token: Exile the top card of your
    /// library. You may play that card this turn. Activate only as a
    /// sorcery." (CR 111.10t).</summary>
    private static ActivatedAbility JunkAbility(Permanent source, Player controller) =>
        Ability(PredefinedToken.Junk, source, controller, mana: null, tap: true,
            static ctx =>
            {
                var you = ctx.Controller;
                // An empty library exiles nothing.
                if (you.Zones.Library.GetCards().FirstOrDefault() is not Card top) return ValueTask.CompletedTask;
                var zones = ResolvingGame.Zones(ctx, ZoneServiceRegistry.Get(you));
                if (zones is null) return ValueTask.CompletedTask;
                zones.MoveCard(top, ZoneType.Library, ZoneType.Exile);
                if (top.Zone != ZoneType.Exile) return ValueTask.CompletedTask;
                // CR 305.1, 601.2 — "play": a land is played, any other card
                // cast for its mana cost, until this turn's cleanup (CR 514.2).
                Majik.Core.Keywords.ExilePlayPermission.GrantUntil(
                    top, you, top.ManaCostValue, Majik.Core.Keywords.ExilePlayExpiry.EndOfTurn,
                    ResolvingGame.EventBus(ctx, Majik.Core.Events.EventBusRegistry.Get(you)));
                return ValueTask.CompletedTask;
            },
            sorcerySpeed: true);

    /// <summary>"{2}, {T}, Sacrifice this token: Search your library for a
    /// basic land card, put it onto the battlefield tapped, then shuffle."
    /// (CR 111.10u, 701.23): the one search verb of the card definitions.</summary>
    private static ActivatedAbility LanderAbility(Permanent source, Player controller) =>
        Ability(PredefinedToken.Lander, source, controller, "2", tap: true,
            BasicLandOntoTheBattlefieldTapped.ToResolveEffect()(source, controller, null, -1));

    private static readonly Majik.Core.CardData.Definitions.SearchLibraryEffectDef BasicLandOntoTheBattlefieldTapped = new()
    {
        CardType = nameof(CardType.Land),
        BasicLand = true,
        Destination = "battlefield_tapped",
    };

    private static ValueTask DrawOne(ResolutionContext ctx)
    {
        Fx.DrawCards(ctx.Controller, 1);
        return ValueTask.CompletedTask;
    }

    private static ActivatedAbility Ability(
        PredefinedToken token, Permanent source, Player controller, string? mana, bool tap,
        Func<ResolutionContext, ValueTask> effect, ICost? otherCost = null,
        IReadOnlyList<TargetRequest>? targets = null, bool sorcerySpeed = false) =>
        Ability(token, source, controller, mana, tap, new Effect(token.AbilityText, effect), otherCost, targets, sorcerySpeed);

    /// <summary>"{2}: Transform this token." (CR 111.10i, 701.27).</summary>
    private static ActivatedAbility IncubatorAbility(Permanent source, Player controller) =>
        Ability(PredefinedToken.Incubator, source, controller, "2", tap: false,
            static ctx =>
            {
                if (ctx.Source is { } token) Majik.Core.Primitives.Transforming.Transform(ctx, token);
                return ValueTask.CompletedTask;
            });

    private static ActivatedAbility Ability(
        PredefinedToken token, Permanent source, Player controller, string? mana, bool tap,
        IEffect effect, ICost? otherCost = null,
        IReadOnlyList<TargetRequest>? targets = null, bool sorcerySpeed = false)
    {
        var costs = new List<ICost>();
        if (mana != null) costs.Add(new ManaCostCost(ManaCost.Parse(mana)));
        if (tap) costs.Add(AdditionalCost.Tap(source));
        if (otherCost != null) costs.Add(otherCost);
        if (token.SacrificesItself) costs.Add(AdditionalCost.Sacrifice(source));
        return new ActivatedAbility(
            source, controller,
            costs: costs,
            effects: new[] { effect },
            targetRequests: targets,
            sorcerySpeed: sorcerySpeed)
        {
            Label = token.AbilityText,
        };
    }

    /// <summary>"This token gets +1/+1 for each artifact you control."</summary>
    private static readonly PowerToughnessModifier PerArtifactYouControl =
        PowerToughnessModifier.Each(ctx => ctx.PermanentsYouControl(CardType.Artifact).Count());

    /// <summary>Construct (CR 111): a 0/0 colorless Construct artifact creature
    /// token with "This token gets +1/+1 for each artifact you control."
    /// (Urza's Saga, Karn, Scion of Urza and the cards that make the same
    /// token).</summary>
    public static Creature CreateConstruct(
        Player controller, ZoneService? zones = null, ContinuousEffectsService? effects = null)
    {
        if (controller == null) throw new ArgumentNullException(nameof(controller));

        var spec = new TokenSpec(
            Name: "Construct",
            Power: 0,
            Toughness: 0,
            Subtypes: new[] { CardSubtype.Construct },
            // CR 105.2c / CR 111.4 — printed "0/0 colorless Construct
            // artifact creature token". Empty Colors = explicit colourless.
            Colors: Array.Empty<ManaColor>(),
            OwnModifier: PerArtifactYouControl);

        var token = CreateOnBattlefield(spec, controller, zones);

        // CR 301.1 / 302.1 — an artifact creature: the Creature constructor
        // stamps CardType.Creature only, so Artifact is added.
        token.AddCardType(CardType.Artifact);

        // The token reads its characteristics from the layer system.
        if (effects != null) token.ActiveEffects = effects;

        return token;
    }

    /// <summary>Plant (CR 111 / 111.4): a 0/1 green Plant creature token
    /// (Khalni Garden and the lands that read the same).</summary>
    public static Creature CreatePlant(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);

        return CreateOnBattlefield(
            new TokenSpec(
                Name: "Plant",
                Power: 0,
                Toughness: 1,
                Subtypes: new[] { CardSubtype.Plant },
                Keywords: null,
                Colors: new[] { ManaColor.Green }),
            controller);
    }
}
