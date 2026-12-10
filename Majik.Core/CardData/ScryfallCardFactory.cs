using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;

using Majik.Core.CardData.SpellTemplates;

namespace Majik.Core.CardData;

/// <summary>
/// Builds typed <see cref="Card"/> instances from Scryfall rows pulled via
/// <see cref="ICardRepository"/>. Permanents get abilities composed by the
/// data-driven binders (<see cref="KeywordBinder"/>,
/// <see cref="OracleManaBinder"/>); instant/sorcery effects are looked up
/// at cast time via <see cref="LookupSpellDefinition"/>. Unknown card
/// names return a vanilla shell so the rest of the engine still functions.
/// </summary>
public sealed class ScryfallCardFactory
{
    private readonly ICardRepository _repo;
    private readonly Majik.Core.Effects.ReplacementBus? _replacements;
    private readonly Majik.Core.Effects.ContinuousEffectsService? _effects;
    private readonly Majik.Core.Abilities.TriggerManager? _triggers;
    private readonly Majik.Core.Events.IEventBus? _eventBus;
    private readonly Majik.Core.Services.ZoneService? _zones;
    private readonly Func<IReadOnlyList<Player>>? _players;

    public ScryfallCardFactory(ICardRepository repo,
        Majik.Core.Effects.ReplacementBus? replacements = null,
        Majik.Core.Effects.ContinuousEffectsService? effects = null,
        Majik.Core.Abilities.TriggerManager? triggers = null,
        Majik.Core.Events.IEventBus? eventBus = null,
        Majik.Core.Services.ZoneService? zones = null,
        Func<IReadOnlyList<Player>>? players = null)
    {
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _replacements = replacements;
        _effects = effects;
        _triggers = triggers;
        _eventBus = eventBus;
        _zones = zones;
        _players = players;
    }

    public ICard Create(string name, Player owner)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Name required", nameof(name));
        if (owner == null) throw new ArgumentNullException(nameof(owner));

        var entity = _repo.GetByName(name);
        if (entity == null)
        {
            // Unknown name — minimal shell. Definitely a vanilla shell from
            // the bot's perspective: the engine has zero idea what this card
            // does. Tag it so the bot's graceful-degrade path can deprioritise
            // it and emit a one-shot warning.
            var shell = new Card(name, "");
            shell.SetOwner(owner);
            shell.MarkAsVanillaShell();
            return shell;
        }

        return BuildRow(entity, owner, _replacements, _effects, _triggers, _eventBus, _zones);
    }

    private sealed record RowBuild(CardEntity Row, bool Replacements, bool Effects, bool Triggers, bool Events, bool Zones) : IPrintedCardBuild
    {
        public ICard Build(Player owner, GameServices services) => BuildRow(Row, owner,
            Replacements ? services.Replacements : null, Effects ? services.Effects : null,
            Triggers ? services.Triggers : null, Events ? services.EventBus : null, Zones ? services.Zones : null);
    }

    private static ICard BuildRow(CardEntity entity, Player owner, Effects.ReplacementBus? replacements,
        Effects.ContinuousEffectsService? effects, Abilities.TriggerManager? triggers,
        Events.IEventBus? eventBus, Services.ZoneService? zones)
    {
        var parsed = TypeLineParser.Parse(entity.TypeLine);
        var manaCost = StripBraces(entity.ManaCost ?? "");

        // The front face's types (CR 712.8a). A printed land creature (Dryad
        // Arbor) is a creature object, as the deck builder makes it.
        var front = TypeLineParser.Parse(entity.TypeLine.Split(" // ")[0]).Types;
        var primary = front.Contains(CardType.Creature) ? CardType.Creature : PickPrimaryType(parsed.Types);

        ICard card = primary switch
        {
            CardType.Creature => new Creature(
                entity.Name, manaCost,
                ParseStat(entity.Power), ParseStat(entity.Toughness),
                parsed.Supertypes, parsed.Subtypes),
            CardType.Land => new Land(entity.Name, parsed.Supertypes, parsed.Subtypes),
            CardType.Instant => new Instant(entity.Name, manaCost, parsed.Supertypes, parsed.Subtypes),
            CardType.Sorcery => new Sorcery(entity.Name, manaCost, parsed.Supertypes, parsed.Subtypes),
            CardType.Enchantment => new Enchantment(entity.Name, manaCost, parsed.Supertypes, parsed.Subtypes),
            CardType.Artifact => new Artifact(entity.Name, manaCost, parsed.Supertypes, parsed.Subtypes),
            CardType.Planeswalker => new Planeswalker(
                entity.Name, manaCost,
                startingLoyalty: entity.Loyalty ?? 0,
                parsed.Supertypes, parsed.Subtypes),
            _ => new Card(entity.Name, manaCost, parsed.Types, parsed.Supertypes, parsed.Subtypes),
        };

        card.SetOwner(owner);

        // CR 208.1 / 301.7a — a Vehicle's printed power and toughness.
        if (card is Permanent permanent && primary != CardType.Creature
            && (int.TryParse(entity.Power, out _) || int.TryParse(entity.Toughness, out _)))
        {
            permanent.SetPrintedPowerToughness(ParseStat(entity.Power), ParseStat(entity.Toughness));
        }

        // CR 205.1b — every printed card type, not only the one that picked
        // the runtime class (Kindred, an artifact creature's Artifact). A row
        // built as its other face (a spell // land card, #3869) takes none.
        if (card is Card typed && front.Contains(primary))
        {
            foreach (var type in front) typed.AddCardType(type);
        }

        // CR 202.2c — when the Scryfall `colors` array carries colors that
        // the mana cost cannot account for (no mana cost at all → Dryad
        // Arbor; or a printed color indicator on a card that also has a
        // mana cost), stamp the indicator so CardColors.GetColors picks
        // them up. Without this, color-matters tutors (Green Sun's Zenith,
        // Summoner's Pact, etc.) silently filter out cards like Dryad
        // Arbor whose color comes from the indicator, not from cost pips.
        ApplyColorIndicator(card, entity);

        // Permanent-resident abilities (keyword markers, mana abilities,
        // triggered abilities). Instant/sorcery effects are bound at cast
        // time, not here.
        KeywordBinder.Bind(card, entity, owner);
        // Intensity (CR — Static Discharge family). Stamp the printed
        // "Starting intensity N" onto the card so the cast-time resolve body
        // (StaticDischargeTemplate) reads the live value via
        // IntensifyHelper.IntensityOf. No-op for cards without the keyword.
        if (card is Card concreteForIntensity)
        {
            Majik.Core.Keywords.IntensifyHelper.ApplyStartingIntensityFromOracle(
                concreteForIntensity, entity.OracleText);
        }
        OracleManaBinder.Bind(card, entity, owner);
        AffinityBinder.Bind(card, entity);
        // CR 714.2b — pass the live TriggerManager so Saga chapter abilities
        // are routed through the stack (an opponent can respond before they
        // resolve), and the event bus so Roku's "until end of next turn" exile
        // grant cleanup schedules. Without a TriggerManager the binder falls
        // back to synchronous chapter resolution.
        SagaBinder.Bind(card, entity, effects, zones, triggers, eventBus);
        foreach (var trig in OracleTriggeredAbilityBinder.Bind(
            card, entity, owner, allPlayers: null, eventBus: eventBus))
        {
            card.AddAbility(trig);
        }
        // #4927 — adapt, populate and exert printed as the permanent's own ability.
        KeywordActionBinder.Bind(card, entity, owner);
        // #5140 — a "{cost}: This creature gets ±N/±N until end of turn." line.
        OracleActivatedAbilityBinder.BindPrinted(card, entity, owner);
        if (replacements != null)
        {
            Effects.LibraryActionReplacement.Bind(card, entity.OracleText, replacements);
            // Chain (most specific → least): Shock → Subtype → Count → Unconditional.
            // Each binder short-circuits when its predecessors claim the card.
            if (!ShockLandBinder.Bind(card, entity, replacements) &&
                !SubtypeEntersTappedBinder.Bind(card, entity, replacements) &&
                !ConditionalEntersTappedBinder.Bind(card, entity, replacements))
            {
                EntersTappedBinder.Bind(card, entity, replacements);
            }
            // Independent of the tapped chain: ETB +1/+1 counters can
            // co-exist with any tapped-clause (e.g. a hypothetical Stoke the
            // Flames). Register unconditionally.
            EntersWithCountersBinder.Bind(card, entity, replacements);

            // CR 614.12 — "as this land enters, choose a color" (Sunken
            // Citadel, Temple of the Dragon Queen). Co-exists with the
            // enters-tapped chain (both lands also enter tapped). Registers the
            // agent-prompting ChooseColorReplacement when OracleManaBinder
            // created a ColorChoice for this land; no-op otherwise.
            ChooseColorLandBinder.Bind(card, replacements);

            // ETB-as-copy (CR 706.10) — Clone family. Requires the
            // continuous-effects service since the replacement registers a
            // CopyEffects on resolve.
            if (effects != null)
            {
                EntersAsCopyBinder.Bind(card, entity, replacements, effects);
            }
        }

        // Vanilla-shell detection. After running the full binder chain, if a
        // card has printed oracle text whose meaning was NOT captured by any
        // of:
        //   - the keyword pipeline (KeywordBinder, OracleManaBinder,
        //     ETB replacement chain),
        //   - the triggered-ability binder (OracleTriggeredAbilityBinder),
        //   - the saga / affinity binders,
        // then the engine produced a card that LOOKS like the printed card
        // (right name, cost, P/T, types) but does NOT enforce its rules. Tag
        // it so the bot's graceful-degrade path treats it as unimplemented.
        //
        // Instant/sorcery special case: abilities live in the binder-built
        // SpellDefinition (resolved at cast time), not on the Card. We still
        // flag them when the oracle text is non-trivial AND no compiled
        // template is registered for this name — when a template IS present,
        // we leave the flag false because the cast path will actually do
        // something on resolve.
        if (VanillaShellClassifier.IsLikelyVanillaShell(card, entity))
        {
            (card as Card)?.MarkAsVanillaShell();
        }

        if (card is Permanent built)
            built.PrintedBuild = new RowBuild(entity, replacements is not null, effects is not null, triggers is not null,
                eventBus is not null, zones is not null);
        return card;
    }

    /// <summary>
    /// Look up a runnable <see cref="SpellDefinition"/> for a card at cast
    /// time. Returns null when no template matches — caller decides whether
    /// to fall back to a do-nothing vanilla spell.
    /// </summary>
    public SpellDefinition? LookupSpellDefinition(
        string name,
        Player caster,
        Func<object, object> targetResolver,
        Majik.Core.Stack.Stack? stack = null,
        ICard? card = null) =>
        LookupSpellDefinitionWithSource(name, caster, targetResolver, stack, card).Definition;

    /// <summary>Where a cast spell's definition came from.</summary>
    internal enum SpellDefinitionSource { None, SplitHalf, Factory, Template, Adapted, PartialTemplate, PermanentAdditionalCost, Aura }

    /// <summary><see cref="LookupSpellDefinition"/>, saying which source supplied
    /// the definition (the guard test reads it).</summary>
    internal (SpellDefinition? Definition, SpellDefinitionSource Source) LookupSpellDefinitionWithSource(
        string name,
        Player caster,
        Func<object, object> targetResolver,
        Majik.Core.Stack.Stack? stack = null,
        ICard? card = null)
    {
        // A definition card's spell is its SpellDef (SpellDefinitionResolverFactory asks it first).
        if (card is not null) Majik.Core.Definitions.DefinitionRoute.Refuse(card, "the cast-time lookup by name");
        Majik.Core.Definitions.DefinitionRoute.RefuseName(name, "the cast-time lookup by name");

        // CR 709.3 — one half of a split card, looked up through its stand-in
        // (SplitCards.HalfReference): that half's stage-2 definition, keyed
        // by the half's name, bound against the whole card.
        if (card is not null && SplitCards.TryGetHalf(card, out var whole, out var half)
            && SplitCards.For(whole) is { } halfOf)
        {
            var wholeEntity = _repo.GetByName(SplitCards.PrintedName(whole));
            if (wholeEntity == null
                || !NamedSpellDefinitions.TryGet(halfOf[half].Name, out var halfDefinition)) return (null, SpellDefinitionSource.None);
            return (halfDefinition(new SpellTemplates.SpellBindContext(
                wholeEntity, caster, targetResolver, _effects, stack, _replacements,
                _triggers, _eventBus, _zones, whole, _players?.Invoke())), SpellDefinitionSource.SplitHalf);
        }

        var entity = _repo.GetByName(name);
        if (entity == null) return (null, SpellDefinitionSource.None);

        // CR 608.3 / 608.2 — the spell-template registry binds an oracle text
        // to a RESOLUTION effect, which is only meaningful for INSTANT /
        // SORCERY spells: their printed text IS the spell's resolution. A
        // permanent spell (artifact / creature / enchantment / planeswalker /
        // land) "resolves" by entering the battlefield (CR 608.3b) — its
        // activated / triggered / static abilities are bound at card-build
        // time (KeywordBinder, OracleTriggeredAbilityBinder, the ETB
        // replacement chain in Create), NOT by this cast-time spell binder.
        //
        // Binding the registry against a permanent's FULL oracle text is
        // actively harmful: that text includes the permanent's activated /
        // triggered ability clauses (e.g. Walking Ballista's "...deals 1
        // damage to any target", Agatha's Soul Cauldron's "{T}: Exile target
        // card from a graveyard"), which spuriously match instant/sorcery
        // templates (DamageAnyTarget, ExileFromGraveyard, …). The synthesized
        // SpellDefinition carries TargetRequests that SpellCastFlow then
        // prompts for on CAST — a target/destination prompt that should never
        // appear when casting a permanent. (The synthesized effects don't even
        // run: StackResolver moves a permanent spell to the battlefield without
        // executing the spell's effect list, so the only observable behaviour
        // is the bogus prompt.) Skip the binder entirely for permanents and
        // return null — TurnDriver falls back to a vanilla (no-target) spell
        // for them, exactly as for an unmatched permanent.
        var parsed = TypeLineParser.Parse(entity.TypeLine);
        var isInstantOrSorcery =
            parsed.Types.Contains(CardType.Instant)
            || parsed.Types.Contains(CardType.Sorcery);
        if (!isInstantOrSorcery)
        {
            // #4014 — CR 601.2f: a permanent spell's printed additional cost
            // (Silvergill Adept, Abhorrent Oculus) is its whole definition.
            var costOnly = SpellTemplates.PrintedAdditionalCost.ForPermanentSpell(entity, _eventBus);
            // #4191 — an Aura spell targets what its enchant ability allows
            // (CR 303.4a, 601.2c) and enters attached to it (CR 608.3); a
            // printed additional cost is charged as well (Grafted Identity).
            if (parsed.Subtypes.Contains(CardSubtype.Aura) && AuraEnchant.Definition(entity.OracleText) is { } aura)
            {
                return (costOnly is null ? aura : aura with { AdditionalCosts = costOnly.AdditionalCosts },
                    SpellDefinitionSource.Aura);
            }
            return costOnly is not null
                ? (costOnly, SpellDefinitionSource.PermanentAdditionalCost)
                : (null, SpellDefinitionSource.None);
        }

        // #3741 — a card's own definition always wins over a generic text
        // template. A template matches wording, and a card's text can match one
        // that models only part of it (Ephemerate bound "exile target creature"
        // and never returned the creature). The factory definition is written
        // for the whole card, so it is consulted first; templates are for cards
        // that have none. The guard test
        // (SpellDefinitionPrecedenceTests) checks it over every factory definition.
        if (NamedDefinition(name, entity) is { } definition)
        {
            return (definition(new SpellTemplates.SpellBindContext(
                entity, caster, targetResolver, _effects, stack, _replacements,
                _triggers, _eventBus, _zones, card, _players?.Invoke())), SpellDefinitionSource.Factory);
        }

        var bound = OracleSpellBinder.Bind(
            entity, caster, targetResolver,
            effects: _effects, stack, replacements: _replacements,
            triggers: _triggers, eventBus: _eventBus, zones: _zones, allowPartial: false, card: card);
        if (bound is not null) return (bound, SpellDefinitionSource.Template);

        // #3538 / #3847 — no template accounts for the whole text: the
        // factory's own builder, adapted to the bind context, if it has one.
        // A damage spell whose builder deals damage around the bus keeps its
        // template, which deals it through the bus (#3991).
        var keepsTemplate = PartialTemplateBinds.KeepsItsTemplate(entity.Name) || PartialTemplateBinds.KeepsItsTemplate(name);
        // A builder whose required services this context lacks gives null
        // (a bind outside a game) and the next path is tried.
        if (!keepsTemplate && AdaptedDefinition(name, entity) is { } adapted
            && adapted(new SpellTemplates.SpellBindContext(
                entity, caster, targetResolver, _effects, stack, _replacements,
                _triggers, _eventBus, _zones, card, _players?.Invoke())) is { } adaptedDefinition)
        {
            return (adaptedDefinition, SpellDefinitionSource.Adapted);
        }

        // #3538 — a listed spell keeps the template that binds part of its
        // text (reported as partial) until it is bound fully.
        if (PartialTemplateBinds.Contains(entity.Name) || PartialTemplateBinds.Contains(name))
        {
            var partial = OracleSpellBinder.Bind(
                entity, caster, targetResolver,
                effects: _effects, stack, replacements: _replacements,
                triggers: _triggers, eventBus: _eventBus, zones: _zones, allowPartial: true, card: card);
            if (partial is not null) return (partial, SpellDefinitionSource.PartialTemplate);
        }
        return (null, SpellDefinitionSource.None);
    }

    private static Func<SpellTemplates.SpellBindContext, SpellDefinition>? AdaptedDefinition(string name, CardEntity entity) =>
        NamedSpellDefinitions.TryGetAdapted(name, out var d)
        || NamedSpellDefinitions.TryGetAdapted(entity.Name, out d)
            ? d
            : null;

    private static Func<SpellTemplates.SpellBindContext, SpellDefinition>? NamedDefinition(string name, CardEntity entity) =>
        NamedSpellDefinitions.TryGet(name, out var d)
        || NamedSpellDefinitions.TryGet(entity.Name, out d)
        || (SplitCards.Named(entity.Name) is { } split && NamedSpellDefinitions.TryGet(split.Left.Name, out d))
            ? d
            : null;

    private static CardType PickPrimaryType(IReadOnlyList<CardType> types)
    {
        foreach (var preferred in new[]
        {
            CardType.Land, CardType.Creature, CardType.Planeswalker,
            CardType.Instant, CardType.Sorcery,
            CardType.Enchantment, CardType.Artifact,
        })
        {
            if (types.Contains(preferred)) return preferred;
        }
        return types.Count > 0 ? types[0] : CardType.Artifact;
    }

    private static int ParseStat(string? raw) =>
        int.TryParse(raw, out var n) ? n : 0;

    private static string StripBraces(string s) =>
        s.Replace("{", "").Replace("}", "");

    /// <summary>
    /// Parse the Scryfall <c>colors</c> JSON array on the seed row via the
    /// shared <see cref="CardColors.ParseScryfallColors"/> helper and stamp
    /// any colors as the runtime color indicator on the built
    /// <see cref="Card"/>. We always stamp when the array is non-empty
    /// (rather than only when the mana cost can't explain the colors) so
    /// the runtime mirror is uniform — <see cref="CardColors.GetColors"/>
    /// unions indicator + cost pips and the duplicate is a no-op. The
    /// helper degrades silently to "no indicator" for malformed seed rows
    /// so the binder pipeline can't crash on a bad row.
    /// </summary>
    private static void ApplyColorIndicator(ICard card, CardEntity entity)
    {
        if (card is not Card concrete) return;
        var colors = CardColors.ParseScryfallColors(entity.Colors);
        if (colors.Count == 0) return;
        concrete.SetColorIndicator(colors);
    }
}
