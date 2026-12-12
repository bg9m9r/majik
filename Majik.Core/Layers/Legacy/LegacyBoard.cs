using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using LiveGame = Majik.Core.Game.Game;

namespace Majik.Core.Layers.Legacy;

/// <summary>
/// A live game as the arguments of <see cref="LayerEngine.Compute"/>, with what
/// the capture found (structural step 6.2, #4584).
/// </summary>
/// <param name="Board">Every card of every zone before any effect, and the players.</param>
/// <param name="Effects">The effects in force that are not a static ability of an object of the board.</param>
/// <param name="OpaqueParts">How many legacy effects stand in the capture as an opaque part: the
/// count that the ports of steps 6.6 to 6.9 bring to zero.</param>
internal sealed record LegacyCapture(BoardState Board, IReadOnlyList<ActiveEffect> Effects, int OpaqueParts)
{
    /// <summary>The characteristics of every object of the capture.</summary>
    public CharacteristicsView Compute() => LayerEngine.Compute(Board, Effects);
}

/// <summary>
/// The bridge from the legacy layer system to <see cref="LayerEngine"/>
/// (structural step 6.2, #4584): it reads a live game once and gives the board
/// and the effects in force as values. It is the only code of the layer engine
/// that reads a game, and it goes when the last effect class is ported and the
/// reads switch (steps 6.6 to 6.10).
///
/// <para>Every <see cref="ContinuousEffect"/> that changes characteristics and
/// is in force becomes an effect of the engine, in the sublayer of its declared
/// <see cref="Layer"/>:</para>
/// <list type="bullet">
///   <item>a <see cref="StaticAbilityEffect"/> whose source is on the battlefield
///   is a static ability <b>of that object</b>, so the engine finds it in the view
///   and an effect that removes the object's abilities stops it (CR 613.6); any
///   other effect is one a spell or ability created (CR 611.2);</item>
///   <item>an <see cref="IDefinedEffect"/> is data already and is taken as it is
///   (structural steps 6.6 to 6.8, #4588, #4589, #4590, #5158: every copy, control, type,
///   colour, keyword, "loses all abilities", and power and toughness effect of the engine);</item>
///   <item>every other class is an <see cref="LayerPart.Opaque"/> part: the set of
///   objects it affects is its own <see cref="ContinuousEffect.AppliesTo(Permanent)"/>,
///   asked when the part first applies, and what it does is its own
///   <see cref="ContinuousEffect.Apply(PermanentCharacteristics)"/> on the row of
///   the view so far. Both may read the live game: that is what a port removes.</item>
/// </list>
/// <para>An object's own characteristic-defining power and toughness and its own
/// "gets +N/+N" (<see cref="Permanent.CharacteristicPowerToughness"/>,
/// <see cref="Permanent.PowerToughnessModifier"/>) are static abilities of the
/// object too, in layers 7a and 7c.</para>
/// <para>What a row holds is what the legacy working set holds: name, mana cost,
/// colours, types, keywords, power and toughness, and the controller. The other
/// abilities of a card stay on the card object until its definition is data
/// (structural step 9).</para>
/// </summary>
internal static class LegacyBoard
{
    /// <summary>The zones a game keeps cards in (CR 400.1); the sideboard is outside the game.</summary>
    private static readonly ZoneType[] Zones =
        Enum.GetValues<ZoneType>().Where(z => z is not (ZoneType.None or ZoneType.Sideboard)).ToArray();

    /// <summary>Reads <paramref name="game"/> as it is now. Call inside the game's scope.</summary>
    public static LegacyCapture Capture(LiveGame game) => Capture(game, null);

    /// <summary>CR 614.12. Run the usual layers against the entrant's prospective battlefield object.</summary>
    internal static ObjectCharacteristics? EntryCharacteristics(ZoneMoveIntent move, CharacteristicSet reads,
        ReplacementBus? replacements = null)
    {
        if (move.Card is not Permanent permanent || move.ToZone != ZoneType.Battlefield) return null;
        var game = (move.Controller ?? permanent.Owner)?.Game;
        if (game is null) return null;
        // Most ordinary entries have no continuous effect writing the requested fields.
        // If one can write them, run the full pass, including every selector dependency.
        foreach (var effect in game.Services.Effects.RegisteredEffects)
        {
            if (!effect.ChangesCharacteristics) continue;
            if (effect is IDefinedEffect data && !data.Def.Parts.Any(part => (part.Changes & reads) != 0))
                continue;
            return Capture(game, move, replacements).Compute()[permanent.Ref];
        }
        return null;
    }

    private static LegacyCapture Capture(LiveGame game, ZoneMoveIntent? entry, ReplacementBus? replacements = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        var layers = game.Services.Effects;

        var objects = new List<Captured>();
        var byRef = new Dictionary<ObjectRef, Captured>();
        // CR 112.2 — a spell is controlled by who put it on the stack, which a
        // card another player casts does not say (#5127).
        var casters = new Dictionary<ObjectRef, PlayerRef>();
        foreach (var cast in game.Services.Stack.BeingCast)
            if (cast.Card is Card announced) casters[announced.Ref] = cast.Caster.Ref;
        foreach (var spell in game.Services.Stack.GetAll().OfType<Majik.Core.Spells.Spell>())
            if (!spell.IsCopy && spell.Card is Card onStack) casters[onStack.Ref] = spell.Controller.Ref;
        foreach (var player in game.Players)
        {
            foreach (var zone in Zones)
            {
                var cards = player.Zones.GetZone(zone).CardsView;
                for (var i = 0; i < cards.Count; i++)
                {
                    if (cards[i] is not Card card || byRef.ContainsKey(card.Ref)) continue;
                    if (ReferenceEquals(card, entry?.Card)) continue;
                    var captured = Captured.Of(card, zone, player, layers,
                        zone == ZoneType.Stack && casters.TryGetValue(card.Ref, out var caster) ? caster : null);
                    objects.Add(captured);
                    byRef.Add(card.Ref, captured);
                }
            }
        }

        if (entry?.Card is Permanent entering && (entry.Controller ?? entering.Owner) is { } controller)
        {
            var captured = Captured.Of(entering, ZoneType.Battlefield, controller, layers, controller.Ref, entry);
            if (!entering.IsFaceDown)
            {
                var registered = (replacements ?? game.Services.Replacements).All;
                for (var i = 0; i < registered.Count; i++)
                    if (registered[i] is IReplacementEffect<ZoneMoveIntent> ability &&
                        ReferenceEquals(ability.EntryAbilitySource, entering))
                        captured.AddEntryReplacement(i, ability);
            }
            objects.Add(captured);
            byRef.Add(entering.Ref, captured);
        }

        var permanents = objects.Where(o => o.Permanent is not null).ToList();
        var created = new List<ActiveEffect>();
        List<DefinedEffect>? copies = null;
        var opaque = 0;
        foreach (var effect in layers.RegisteredEffects)
        {
            var appliesToEntry = ReferenceEquals(effect.StaticAbilityOf, entry?.Card)
                    && effect.StaticAbilityOf is Permanent { IsFaceDown: false }
                || effect is DefinedEffect { Copy: not null, Anchor: { } target }
                    && ReferenceEquals(target, entry?.Card) && !effect.TrackedObjectGone() && effect.IsActive();
            if (!appliesToEntry && !effect.IsLive()) continue;
            var stamp = effect.Timestamp;

            if (!effect.ChangesCharacteristics) continue;

            // A copied static can register after its copy effect, including during entry. Capture
            // the layer 1 values once all the statics supplied by that copy have been seen.
            if (effect is DefinedEffect { Copy: not null, Anchor: not null } copy)
            {
                (copies ??= []).Add(copy);
                continue;
            }

            // #4588: an effect that is data goes to the engine as it is.
            if (effect is IDefinedEffect data)
            {
                if (effect.StaticAbilityOf is { } holder && byRef.TryGetValue(holder.Ref, out var holding))
                {
                    holding.AddStatic((StaticAbilityEffect)effect, data.Def);
                    continue;
                }
                // CR 611.2c: bound to one object, its set is locked to it.
                if (data.Anchor is { } anchor && !byRef.ContainsKey(anchor.Ref)) continue;
                created.Add(new ActiveEffect(
                    data.Def, data.Anchor?.Ref ?? default, data.You?.Ref ?? default, stamp,
                    data.Anchor is { } bound ? [bound.Ref] : null, ExpiresAt.Never));
                continue;
            }

            opaque++;
            LayerPart part = new LayerPart.Opaque(
                SublayerOf(effect.Layer), effect.GetType().Name,
                (row, obj) => byRef.TryGetValue(obj.Ref, out var captured) ? Rewrite(effect, row, captured, stamp) : row);
            var def = new ContinuousEffectDef(new AffectedByLegacyEffect(effect, permanents), [part], DurationDef.Indefinite);

            if (effect.StaticAbilityOf is { } source && byRef.TryGetValue(source.Ref, out var bearer))
            {
                bearer.AddStatic((StaticAbilityEffect)effect, def);
            }
            else
            {
                var from = effect.Source;
                created.Add(new ActiveEffect(
                    def, from?.Ref ?? default, (from?.Controller ?? from?.Owner)?.Ref ?? default, stamp, null, ExpiresAt.Never));
            }
        }

        if (copies is not null)
            foreach (var copy in copies)
            {
                var source = copy.Anchor!.Ref;
                if (byRef.TryGetValue(source, out var holder))
                    created.Add(new ActiveEffect(holder.DefinitionFor(copy), source, ((IDefinedEffect)copy).You?.Ref ?? default,
                        copy.Timestamp, [source], ExpiresAt.Never));
            }

        var board = new BoardState(
            objects.Select(o => o.ToBoardObject()),
            game.Players.Select(p => new BoardPlayer(p.Ref, p.LifeTotal, p.SpellsCastThisTurn, p.ManaPool.Counts)))
        {
            ActivePlayer = layers.ActivePlayer?.Ref,
            CreatureTypes = EveryCreatureType.Value,
            DepartedNames = game.Memory.DepartedNames(),
        };
        return new LegacyCapture(board, created, opaque);
    }

    private static readonly Lazy<ImmutableHashSet<CardSubtype>> EveryCreatureType =
        new(() => CreatureTypes.AllSubtypes.ToImmutableHashSet());

    private static Sublayer SublayerOf(Layer layer) => layer switch
    {
        Layer.Copy => Sublayer.Copy,
        Layer.Control => Sublayer.Control,
        Layer.Text => Sublayer.Text,
        Layer.Type => Sublayer.Type,
        Layer.Color => Sublayer.Color,
        Layer.Abilities => Sublayer.Abilities,
        Layer.PT_SetBase => Sublayer.PtSet,
        Layer.PT_Modify => Sublayer.PtModify,
        Layer.PT_Switch => Sublayer.PtSwitch,
        // No registered effect declares layer 7a (PowerToughnessSublayerGuardTests): only a
        // characteristic-defining ability applies there (CR 613.4a), and that is an ability
        // of the object, captured below.
        _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "No registered effect applies in this layer (CR 613.1, 613.4a)."),
    };

    /// <summary>
    /// One legacy effect applied to one row: the row as the legacy working set,
    /// the effect's own <c>Apply</c>, and the working set back as a row.
    /// </summary>
    private static ObjectCharacteristics Rewrite(ContinuousEffect effect, ObjectCharacteristics row, Captured obj, Timestamp stamp)
    {
        // The legacy pipeline gives a power and toughness slot to an object of
        // the creature class and to one that layers 1 to 4 made a creature
        // (0/0, or the printed numbers of a Vehicle, CR 301.7a).
        CreatureCharacteristics? creature = obj.HasCreatureRow || row.Is(CardType.Creature)
            ? new CreatureCharacteristics { Power = row.Power ?? 0, Toughness = row.Toughness ?? 0 }
            : null;
        var chars = creature ?? new PermanentCharacteristics();
        chars.Names = row.Names;
        chars.ManaCost = row.ManaCost;
        foreach (var type in row.Types) chars.Types.Add(type);
        foreach (var subtype in row.Subtypes) chars.Subtypes.Add(subtype);
        foreach (var supertype in row.Supertypes) chars.Supertypes.Add(supertype);
        foreach (var color in row.Colors) chars.Colors.Add(color);
        foreach (var ability in row.Abilities)
            if (ability.Def is AbilityDef.Keyword keyword) chars.Keywords.Add(keyword.Name);

        effect.Apply(chars);

        var abilities = row.Abilities.RemoveAll(a => a.Def is AbilityDef.Keyword keyword && !chars.Keywords.Contains(keyword.Name));
        foreach (var keyword in chars.Keywords)
            if (!row.HasKeyword(keyword)) abilities = abilities.Add(AbilityInstance.Granted(new AbilityDef.Keyword(keyword), stamp));

        return row with
        {
            Names = chars.Names,
            ManaCost = chars.ManaCost,
            Types = row.Types.SetEquals(chars.Types) ? row.Types : chars.Types.ToImmutableHashSet(),
            Subtypes = row.Subtypes.SetEquals(chars.Subtypes) ? row.Subtypes : chars.Subtypes.ToImmutableHashSet(),
            Supertypes = row.Supertypes.SetEquals(chars.Supertypes) ? row.Supertypes : chars.Supertypes.ToImmutableHashSet(),
            Colors = row.Colors.SetEquals(chars.Colors) ? row.Colors : chars.Colors.ToImmutableHashSet(),
            Abilities = abilities,
            Power = creature is null ? row.Power : creature.Power,
            Toughness = creature is null ? row.Toughness : creature.Toughness,
        };
    }

    /// <summary>
    /// An object's own power and toughness abilities as static abilities, bound to
    /// <paramref name="bearer"/>: the card's, or the ones a copy effect gives it.
    /// </summary>
    internal static IEnumerable<AbilityInstance> OwnPowerToughness(
        CharacteristicPowerToughness? defining, PowerToughnessModifier? modifier,
        Permanent bearer, ContinuousEffectsService? layers)
    {
        if (defining is not null)
        {
            // CR 604.3, 613.4a: it defines the numbers in every zone, in layer 7a.
            var formula = new PtFormula(
                defining.Power is { } power ? new LegacyQuantity(power, bearer, layers) : null,
                defining.Toughness is { } toughness ? new LegacyQuantity(toughness, bearer, layers) : null);
            yield return AbilityInstance.Printed(new AbilityDef.Static(
                ContinuousEffectDef.Of(Selector.Source, new LayerPart.PtCda(formula)), characteristicDefining: true));
        }
        if (modifier is not null)
        {
            // CR 613.4c, 113.6: its own "gets +N/+N", on the battlefield only.
            var formula = new PtFormula(
                new LegacyQuantity(modifier.Power, bearer, layers), new LegacyQuantity(modifier.Toughness, bearer, layers));
            yield return AbilityInstance.Printed(new AbilityDef.Static(
                ContinuousEffectDef.Of(Selector.Source, new LayerPart.PtModify(formula))));
        }
    }

    /// <summary>A card of the game and what its board object is built from.</summary>
    private sealed class Captured
    {
        private Captured(Card card, ZoneType zone, PlayerRef owner, ObjectCharacteristics printed)
        {
            Card = card;
            Zone = zone;
            Owner = owner;
            Printed = printed;
            Abilities = printed.Abilities.ToList();
        }

        public Card Card { get; }
        public Permanent? Permanent => Card as Permanent;
        public ZoneType Zone { get; }
        public PlayerRef Owner { get; }
        public ObjectCharacteristics Printed { get; }

        /// <summary>The legacy pipeline seeds this object with a power and toughness slot.</summary>
        public bool HasCreatureRow { get; private init; }

        /// <summary>Its keywords, then the static abilities the capture finds for it.</summary>
        public List<AbilityInstance> Abilities { get; }

        private List<AbilityInstance>? _copiedStatics;
        private ZoneMoveIntent? Entry { get; init; }
        private List<(AbilityInstance Ability, IReplacementEffect Effect)>? _entryReplacements;

        public void AddEntryReplacement(int registration, IReplacementEffect effect)
        {
            // The pure layer engine carries a value local to this capture. Live registrations stay here.
            var ability = AbilityInstance.Printed(new AbilityDef.EntryReplacement(registration));
            Abilities.Add(ability);
            (_entryReplacements ??= []).Add((ability, effect));
        }

        public void AddStatic(StaticAbilityEffect effect, ContinuousEffectDef def)
        {
            var ability = new AbilityDef.Static(def);
            if (effect.GainedAt == default) Abilities.Add(AbilityInstance.Printed(ability));
            else (_copiedStatics ??= []).Add(AbilityInstance.Copied(ability, effect.GainedAt));
        }

        public ContinuousEffectDef DefinitionFor(DefinedEffect copy)
        {
            if (_copiedStatics is null && Entry is null) return copy.Def;
            var part = (LayerPart.Copy)copy.Def.Parts[0];
            var values = part.Spec.Values;
            var abilities = values.Abilities;
            if (_copiedStatics is not null)
                abilities = abilities.AddRange(_copiedStatics.Where(a => a.Since == copy.Timestamp));
            if (_entryReplacements is not null && copy.Copy is { } gifts)
                foreach (var (ability, effect) in _entryReplacements)
                    if (gifts.Carries(effect)) abilities = abilities.Add(ability);
            var spec = part.Spec with { Values = values with { Abilities = abilities } };
            return new ContinuousEffectDef(copy.Def.Affects, [new LayerPart.Copy(spec)], copy.Def.Duration);
        }

        public static Captured Of(Card card, ZoneType zone, Player holder, ContinuousEffectsService layers, PlayerRef? caster,
            ZoneMoveIntent? entry = null)
        {
            var owner = (card.Owner ?? holder).Ref;
            var controller = caster ?? (card.Controller ?? card.Owner ?? holder).Ref;
            if (card is not Permanent permanent)
            {
                // An instant or sorcery card: no layer effect reaches it, so its
                // values are the ones every other read of it uses.
                return new Captured(card, zone, owner, new ObjectCharacteristics
                {
                    Names = CardNames.Printed(card),
                    ManaCost = card.ManaCost,
                    Colors = CardColors.GetColors(card).ToImmutableHashSet(),
                    Types = CurrentTypes.Types(card).ToImmutableHashSet(),
                    Subtypes = CurrentTypes.Subtypes(card).ToImmutableHashSet(),
                    Supertypes = card.Supertypes.ToImmutableHashSet(),
                    Abilities = card.Abilities.OfType<KeywordAbility>()
                        .Select(k => AbilityInstance.Printed(new AbilityDef.Keyword(k.Keyword))).ToImmutableArray(),
                    Controller = controller,
                });
            }

            // The keywords a grant put on the permanent come from the grant's own
            // effect, with its stamp (CR 613.7), not from what the object has itself.
            var seed = ContinuousEffectsService.SeedPrintedCharacteristics(permanent, layers.GrantedAbilityObjects(permanent));
            var enteringFace = entry?.EntryFace?.ToCharacteristics();
            var seededCreature = seed as CreatureCharacteristics;
            var printedNumbers = permanent.PrintedPowerToughness;
            var captured = new Captured(card, zone, owner, new ObjectCharacteristics
            {
                Names = enteringFace?.Names ?? seed.Names,
                ManaCost = enteringFace?.ManaCost ?? seed.ManaCost,
                Colors = enteringFace?.Colors ?? seed.Colors.ToImmutableHashSet(),
                Types = enteringFace?.Types ?? seed.Types.ToImmutableHashSet(),
                Subtypes = enteringFace?.Subtypes ?? seed.Subtypes.ToImmutableHashSet(),
                Supertypes = enteringFace?.Supertypes ?? seed.Supertypes.ToImmutableHashSet(),
                Abilities = seed.Keywords.Select(k => AbilityInstance.Printed(new AbilityDef.Keyword(k))).ToImmutableArray(),
                Power = enteringFace?.Power ?? seededCreature?.Power ?? printedNumbers?.Power,
                Toughness = enteringFace?.Toughness ?? seededCreature?.Toughness ?? printedNumbers?.Toughness,
                Controller = controller,
            })
            {
                HasCreatureRow = seededCreature is not null,
                Entry = entry,
            };

            // CR 708.2: a face-down permanent has none of its card's abilities.
            if (permanent.IsFaceDown || CharacteristicContext.For(permanent, layers) is null) return captured;
            captured.Abilities.AddRange(OwnPowerToughness(
                permanent.CharacteristicPowerToughness, permanent.PowerToughnessModifier, permanent, layers));
            return captured;
        }

        public BoardObject ToBoardObject()
        {
            var permanent = Permanent;
            var onBattlefield = permanent is not null && Zone == ZoneType.Battlefield;
            var combat = onBattlefield && Entry is null ? CombatStatus.Of(permanent) : null;
            var attacking = combat?.IsAttacking(permanent) == true;
            var blocking = combat?.IsBlocking(permanent) == true;
            var printed = Abilities.Count == Printed.Abilities.Length
                ? Printed
                : Printed with { Abilities = Abilities.ToImmutableArray() };
            // CR 613.7d-g: the stamp the game's authority gave the object, in every zone.
            return new BoardObject(Card.Ref, Owner, Zone, printed,
                Entry is null ? Card.Timestamp : TimestampAuthority.ProspectiveEntry)
            {
                // CR 613.7c: each kind of counter with the stamp it was last put on with.
                Counters = Entry is not null
                    ? Services.EntryCounters.Requested(Entry)
                        .Select(c => new CounterOnObject(c.Type, c.Amount, TimestampAuthority.ProspectiveEntry)).ToImmutableArray()
                    : permanent is null ? ImmutableArray<CounterOnObject>.Empty
                    : permanent.Counters.All.Where(c => c.Value > 0)
                        .Select(c => new CounterOnObject(c.Key, c.Value, permanent.Counters.Since(c.Key))).ToImmutableArray(),
                AttachedTo = onBattlefield && Entry is null ? permanent!.AttachedTo?.Ref : null,
                ChosenCreatureType = CreatureTypes.ChosenSubtypeFor(Card),
                Tapped = Entry?.EntersTapped ?? (onBattlefield && permanent!.IsTapped),
                Monstrous = onBattlefield && Entry is null && permanent!.IsMonstrous,
                IsToken = permanent is { IsToken: true },
                Attacking = attacking,
                Blocking = blocking,
                AttackingAlone = attacking && combat!.IsAttackingAlone(permanent!),
                BlockedAttackers = blocking ? [.. combat!.AttackerRefsBlockedBy(permanent!)] : [],
                Commander = (Card.Controller ?? Card.Owner)?.Game?.Commanders.IsCommander(Card) == true,
                Blocked = onBattlefield && Entry is null && permanent!.IsBlocked(),
                FaceDown = onBattlefield && permanent!.IsFaceDown,
            };
        }
    }

    /// <summary>The objects a legacy effect says it applies to, asked of the effect itself.</summary>
    private sealed record AffectedByLegacyEffect(ContinuousEffect Effect, IReadOnlyList<Captured> Candidates) : ViewSelector
    {
        /// <summary>It asks the live game, never the view.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;

        public override IReadOnlyList<ObjectRef> Select(EffectScope scope)
        {
            List<ObjectRef>? affected = null;
            foreach (var candidate in Candidates)
            {
                if (!Effect.AppliesTo(candidate.Permanent!)) continue;
                (affected ??= new List<ObjectRef>()).Add(candidate.Card.Ref);
            }
            return affected ?? (IReadOnlyList<ObjectRef>)Array.Empty<ObjectRef>();
        }
    }

    /// <summary>A number a legacy closure computes from the live game.</summary>
    private sealed record LegacyQuantity(
        Func<CharacteristicContext, int> Value, Permanent Bearer, ContinuousEffectsService? Layers) : Quantity
    {
        public override int Evaluate(EffectScope scope, ObjectRef affected) =>
            CharacteristicContext.For(Bearer, Layers) is { } context ? Value(context) : 0;

        /// <summary>It asks the live game, never the view.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;
    }
}
