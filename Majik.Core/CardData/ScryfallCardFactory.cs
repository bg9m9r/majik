using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;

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

        var parsed = TypeLineParser.Parse(entity.TypeLine);
        var manaCost = StripBraces(entity.ManaCost ?? "");

        ICard card = PickPrimaryType(parsed.Types) switch
        {
            CardType.Creature => new Creature(
                entity.Name, manaCost,
                ParseStat(entity.Power), ParseStat(entity.Toughness),
                parsed.Supertypes, parsed.Subtypes),
            CardType.Land => new Land(entity.Name, parsed.Supertypes, parsed.Subtypes),
            CardType.Instant => new Instant(entity.Name, manaCost),
            CardType.Sorcery => new Sorcery(entity.Name, manaCost),
            CardType.Enchantment => new Enchantment(entity.Name, manaCost, parsed.Supertypes, parsed.Subtypes),
            CardType.Artifact => new Artifact(entity.Name, manaCost, parsed.Supertypes, parsed.Subtypes),
            CardType.Planeswalker => new Planeswalker(
                entity.Name, manaCost,
                startingLoyalty: entity.Loyalty ?? 0,
                parsed.Supertypes, parsed.Subtypes),
            _ => new Card(entity.Name, manaCost, parsed.Types, parsed.Supertypes, parsed.Subtypes),
        };

        card.SetOwner(owner);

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
        SagaBinder.Bind(card, entity, _effects, _zones, _triggers, _eventBus);
        foreach (var trig in OracleTriggeredAbilityBinder.Bind(
            card, entity, owner, allPlayers: null, eventBus: _eventBus))
        {
            card.AddAbility(trig);
        }
        if (_replacements != null)
        {
            // Chain (most specific → least): Shock → Subtype → Count → Unconditional.
            // Each binder short-circuits when its predecessors claim the card.
            if (!ShockLandBinder.Bind(card, entity, _replacements) &&
                !SubtypeEntersTappedBinder.Bind(card, entity, _replacements) &&
                !ConditionalEntersTappedBinder.Bind(card, entity, _replacements))
            {
                EntersTappedBinder.Bind(card, entity, _replacements);
            }
            // Independent of the tapped chain: ETB +1/+1 counters can
            // co-exist with any tapped-clause (e.g. a hypothetical Stoke the
            // Flames). Register unconditionally.
            EntersWithCountersBinder.Bind(card, entity, _replacements);

            // CR 614.12 — "as this land enters, choose a color" (Sunken
            // Citadel, Temple of the Dragon Queen). Co-exists with the
            // enters-tapped chain (both lands also enter tapped). Registers the
            // agent-prompting ChooseColorReplacement when OracleManaBinder
            // created a ColorChoice for this land; no-op otherwise.
            ChooseColorLandBinder.Bind(card, _replacements);

            // ETB-as-copy (CR 706.10) — Clone family. Requires the
            // continuous-effects service since the replacement registers a
            // CopyEffect on resolve.
            if (_effects != null)
            {
                EntersAsCopyBinder.Bind(card, entity, _replacements, _effects);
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
        ICard? card = null)
    {
        // CR 709.3 — one half of a split card, looked up through its stand-in
        // (SplitCards.HalfReference): that half's stage-2 definition, keyed
        // by the half's name, bound against the whole card.
        if (card is not null && SplitCards.TryGetHalf(card, out var whole, out var half)
            && SplitCards.For(whole) is { } halfOf)
        {
            var wholeEntity = _repo.GetByName(whole.Name);
            if (wholeEntity == null
                || !NamedSpellDefinitions.TryGet(halfOf[half].Name, out var halfDefinition)) return null;
            return halfDefinition(new SpellTemplates.SpellBindContext(
                wholeEntity, caster, targetResolver, _effects, stack, _replacements,
                _triggers, _eventBus, _zones, whole, _players?.Invoke()));
        }

        var entity = _repo.GetByName(name);
        if (entity == null) return null;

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
        if (!isInstantOrSorcery) return null;

        // The offline compiled-template cache (DbCompiledSpellTemplateRepository)
        // was deleted along with the SQLite backing store. Every cast now
        // walks the live SpellTemplateRegistry — measured cost is sub-ms
        // per cast on the bounded template set, and the cache hit-rate was
        // already low after the registry grew beyond the cached snapshot.
        // #3741 — a flicker spell with its own definition uses it: no template
        // models "then return it to the battlefield", and one binding part of
        // the text (the exile, or a trailing "draw a card") shadowed the
        // definition, so the creature was exiled for good.
        if (OracleSpellBinder.IsFlicker(entity.OracleText)
            && NamedDefinition(name, entity) is { } flicker)
        {
            return flicker(new SpellTemplates.SpellBindContext(
                entity, caster, targetResolver, _effects, stack, _replacements,
                _triggers, _eventBus, _zones, card, _players?.Invoke()));
        }

        var bound = OracleSpellBinder.Bind(
            entity, caster, targetResolver,
            effects: _effects, stack, replacements: _replacements,
            triggers: _triggers, eventBus: _eventBus, zones: _zones);
        if (bound != null) return bound;

        // Issue 3617, stage 2 — no template binds: the card's factory
        // definition, when it declares one (NamedSpellDefinitions). Template
        // first keeps every card that works today unchanged; a factory wins
        // over a binding template only once it is proven (stage 3). Keyed by
        // the name being cast first: a modal double-faced card's front face
        // is cast under its own name, while its entity carries the combined
        // "Front // Back" name (issue 3623).
        // A split card cast without naming a half is cast as its left half,
        // whose characteristics the card object carries (CR 709.3).
        if (NamedDefinition(name, entity) is not { } definition) return null;
        return definition(new SpellTemplates.SpellBindContext(
            entity, caster, targetResolver, _effects, stack, _replacements,
            _triggers, _eventBus, _zones, card, _players?.Invoke()));
    }

    /// <summary>The factory definition for the name being cast, else the
    /// entity's name, else (a split card cast without naming a half) its left
    /// half's (CR 709.3).</summary>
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
