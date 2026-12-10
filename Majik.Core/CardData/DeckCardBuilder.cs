using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Services;

namespace Majik.Core.CardData;

/// <summary>
/// THE definition of "build a real deck card": repo shell + named-factory
/// routing + binder chain + owner/service wiring. <see cref="Build"/> covers
/// both steps a real match runs — name → typed shell (the
/// <c>RealDeckLoader</c> materialize step, via
/// <see cref="DeckCardShellBuilder"/>) and shell → fully-built card (the
/// <see cref="Majik.Core.Api.GameFacade.Create"/> binder/factory chain, via
/// <see cref="BuildFromShell"/>). GameFacade's deck path delegates here; the
/// bot's determinization sampler uses it so sampled opponent cards are built
/// EXACTLY like live-deck cards. Extracted from GameFacade — no behavior
/// change.
///
/// <para>Castability note for instants/sorceries: the card does NOT carry its
/// <see cref="Majik.Core.Game.SpellDefinition"/> — TurnDriver resolves it at
/// cast time BY NAME via <see cref="ScryfallCardFactory.LookupSpellDefinition"/>.
/// The card-side castability surface this builder guarantees is the correct
/// runtime type + name + mana cost.</para>
/// </summary>
public static class DeckCardBuilder
{
    /// <summary>
    /// Build a fully-functional deck card from a card <paramref name="name"/>:
    /// resolve the seed entity via <paramref name="repo"/>, materialize the
    /// typed shell (<see cref="DeckCardShellBuilder"/> — same step the prod
    /// deck loader runs), then run the shell through the GameFacade
    /// binder/factory chain (<see cref="BuildFromShell"/>). Throws
    /// <see cref="ArgumentException"/> for a name the repo does not know —
    /// callers that want a degraded vanilla shell for unknown names handle
    /// that themselves.
    /// </summary>
    public static ICard Build(
        string name,
        Player owner,
        ICardRepository repo,
        ReplacementBus replacements,
        ContinuousEffectsService effects,
        TriggerManager? triggers,
        ZoneService? zones,
        IEventBus? eventBus,
        bool routeThroughNamedFactories,
        GameServices? services = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(repo);
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Card name required", nameof(name));

        var entity = repo.GetByName(name)
            ?? throw new ArgumentException($"unknown card: {name}", nameof(name));
        var shell = DeckCardShellBuilder.Build(entity);
        return BuildFromShell(shell, owner, repo, replacements, effects,
            routeThroughNamedFactories, triggers, zones, eventBus, services);
    }

    /// <summary>
    /// Produce the live deck-card instance for <paramref name="shell"/>.
    ///
    /// <para>Default path (binder chain): set owner on the incoming shell and
    /// run <see cref="BindCardAbilities"/> on it — historical behaviour.</para>
    ///
    /// <para>Routed path (<see cref="Majik.Core.Api.GameFacade.RouteThroughNamedFactories"/> on AND
    /// <see cref="Majik.Core.CardData.ImplementedCardNames.HasRealFactory"/>
    /// AND the card is NOT a Land): build a fresh instance via the card's
    /// <c>[CardName]</c> factory so its bespoke abilities (closures that
    /// capture the factory's own card as <c>source</c>) function in prod. The
    /// returned instance REPLACES the shell. We then re-stamp the color
    /// indicator the shell loader applied (CR 202.2c) and overlay only the
    /// additive/generic binders (keywords, mana, and the ETB
    /// replacement/counter/copy binders) with a dedup guard. We deliberately
    /// do NOT run the triggered-ability / saga / affinity / loyalty binders
    /// on routed cards — the factory owns those bespoke abilities and the
    /// binders would double-add ETB triggers.</para>
    /// </summary>
    public static ICard BuildFromShell(
        ICard shell,
        Player owner,
        ICardRepository? cardRepo,
        ReplacementBus replacements,
        ContinuousEffectsService effects,
        bool routeThroughNamedFactories,
        TriggerManager? triggers = null,
        ZoneService? zones = null,
        IEventBus? eventBus = null,
        GameServices? services = null)
        => BuildFromShell(shell, owner, cardRepo, replacements, effects, routeThroughNamedFactories,
            triggers, zones, eventBus, services, LandsBuiltByDefinition.BuiltFromTextOnThisFlow);

    /// <summary>
    /// The card <paramref name="game"/> plays with: <see cref="BuildFromShell"/>
    /// on the game's services and options, plus the printed casting costs its
    /// priority prompt offers.
    /// </summary>
    internal static ICard BuildForGame(ICard shell, Player owner, Majik.Core.Game.Game game)
    {
        var services = game.Services;
        var built = BuildFromShell(shell, owner, services.Cards, services.Replacements, services.Effects,
            game.Options.RouteThroughNamedFactories, services.Triggers, services.Zones, services.EventBus,
            services, game.Options.LandsBuiltFromText);
        // A definition card's casting options are data: nothing is recorded from its text.
        if (built is not Majik.Core.Cards.Card { Definition: not null })
            PrintedCastOptions.Record(built, shell.Name, services.Cards);
        return built;
    }

    private static ICard BuildFromShell(
        ICard shell,
        Player owner,
        ICardRepository? cardRepo,
        ReplacementBus replacements,
        ContinuousEffectsService effects,
        bool routeThroughNamedFactories,
        TriggerManager? triggers,
        ZoneService? zones,
        IEventBus? eventBus,
        GameServices? services,
        IReadOnlySet<string> landsBuiltFromText)
    {
        // A definition card has one route (Definitions.DefinitionBuild): nothing else runs.
        // No binder, no keyword pass, no printed-text overlay, no template.
        if (Majik.Core.CardData.NamedCardFactory.DefinitionOf(shell.Name) is { } definition)
        {
            return Majik.Core.Definitions.DefinitionBuild.Build(
                definition,
                new CardBuildContext(owner, cardRepo?.GetByName(shell.Name),
                    services ?? Majik.Core.Game.GameBuilder.BuildDetached().Services));
        }

        var built = BuildFromShellCore(shell, owner, cardRepo, replacements, effects,
            routeThroughNamedFactories, triggers, zones, eventBus, services, landsBuiltFromText);
        if (built is Card card)
        {
            card.BuiltFromCardData = cardRepo is not null;
            card.PrintedDefinition = (shell as Card)?.PrintedDefinition ?? cardRepo?.GetByName(shell.Name)?.Print;
        }
        AddNoMaximumHandSize(built, cardRepo);
        // CR 709.4b — a split card's mana cost off the stack is both halves'
        // combined (so its mana value and colours are too).
        if (built is Majik.Core.Cards.Card { SplitSpec: null } concrete
            && Majik.Core.Game.SplitCards.For(concrete) is { } split)
        {
            concrete.SetSplitCard(split);
        }
        return built;
    }

    /// <summary>CR 402.2 — a permanent printed with "You have no maximum hand
    /// size." (Reliquary Tower, Thought Vessel, …) gets the
    /// <see cref="Majik.Core.Rules.NoMaximumHandSizeAbility"/>, whichever
    /// path built it (lands do not go through the named factories). The
    /// "for the rest of the game" form is a one-shot effect, not this.</summary>
    private static void AddNoMaximumHandSize(ICard built, ICardRepository? cardRepo)
    {
        if (built is not Permanent permanent) return;
        if (permanent.Abilities.OfType<Majik.Core.Rules.NoMaximumHandSizeAbility>().Any()) return;
        var oracle = cardRepo?.GetByName(built.Name)?.OracleText;
        if (oracle is null) return;
        var printed = oracle.Split('\n').Any(line =>
            string.Equals(line.Trim(), "You have no maximum hand size.", StringComparison.Ordinal));
        if (printed) permanent.AddAbility(new Majik.Core.Rules.NoMaximumHandSizeAbility(permanent));
    }

    private static ICard BuildFromShellCore(
        ICard shell,
        Player owner,
        ICardRepository? cardRepo,
        ReplacementBus replacements,
        ContinuousEffectsService effects,
        bool routeThroughNamedFactories,
        TriggerManager? triggers,
        ZoneService? zones,
        IEventBus? eventBus,
        GameServices? services,
        IReadOnlySet<string> landsBuiltFromText)
    {
        // #3654 stage 1 — one build path for every card type, lands included:
        // a factory that declares Create(CardBuildContext) builds its card
        // against the game's live services and is authoritative for it. The
        // oracle binders run only as the dedupe-guarded additive overlay.
        if (routeThroughNamedFactories && services != null
            // A test that builds a land from its text (LandsBuiltByDefinition.BuildFromTextFor).
            && !(CurrentTypes.HasType(shell, Majik.Core.Cards.Types.CardType.Land) && landsBuiltFromText.Contains(shell.Name)))
        {
            if (TryBuildFromContext(shell.Name, cardRepo?.GetByName(shell.Name), owner, services) is { } contextBuilt)
            {
                return contextBuilt;
            }
        }

        // CR 712.3 / 712.4 — Modal Double-Faced Card: real cast-either-face
        // (deferral #3). The seed stores MDFCs under the composite name
        // "Front // Back"; the per-face factories register only their face
        // names. When the FRONT face has a real factory and is NOT a land
        // (the spell-front + land-back Modern cycle: Sink into Stupor,
        // Valakut Awakening, Shatterskull Smashing, …), build the card through
        // the FRONT factory so it carries the cast-either-face MdfcState (the
        // back-face descriptor whose builder materializes a fully-wired back
        // land instance when the controller chooses it). The front factory
        // sets the card's Name to the front face — GetByName resolves that
        // back to the composite entity via its "Front // ..." prefix scan, so
        // the oracle binder + IsImplemented derivation are unaffected.
        if (routeThroughNamedFactories
            && TrySplitMdfcFrontFace(shell.Name, out var mdfcFrontName)
            && Majik.Core.CardData.ImplementedCardNames.HasRealFactory(mdfcFrontName))
        {
            var frontEntity = cardRepo?.GetByName(mdfcFrontName);
            // The composite entity's TypeLine is "Front // Back" (e.g.
            // "Instant // Land"); parse only the FRONT half so a land BACK
            // doesn't mark the front as a land.
            var frontTypeLine = frontEntity?.TypeLine is { } tl
                ? (tl.IndexOf(" // ", StringComparison.Ordinal) is var ti && ti >= 0 ? tl[..ti] : tl)
                : null;
            var frontIsLand = frontTypeLine != null
                && Majik.Core.CardData.TypeLineParser.Parse(frontTypeLine)
                    .Types.Contains(Majik.Core.Cards.Types.CardType.Land);
            if (!frontIsLand)
            {
                // #4729 — the front face's factory may declare the context entry
                // point, which is registered under the face name: without this the
                // composite name never reaches it and the card is built without
                // the text that needs the game's services.
                if (services != null
                    && TryBuildFromContext(mdfcFrontName, frontEntity, owner, services) is { } contextFront)
                {
                    return contextFront;
                }

                // CR 613.7c — route through the effects-aware overload so a
                // front-face factory that registers a continuous
                // LordStaticEffect / AttachedBoostEffect (lord / anthem /
                // equipment / aura) wires it against the live per-game service.
                // Returns the single-arg result for fronts with no such
                // overload — behaviourally identical for them.
                var mdfcBuilt = Majik.Core.CardData.NamedCardFactory.Create(mdfcFrontName, owner, effects);
                if (BuiltCard.AsCreature(mdfcBuilt) is { } mdfcCreature)
                {
                    mdfcCreature.ActiveEffects = effects;
                }
                if (frontEntity != null)
                {
                    PrintedCharacteristics.Apply(mdfcBuilt, frontEntity);
                    if (mdfcBuilt is Majik.Core.Cards.Card mdfcConcrete)
                    {
                        var colors = Majik.Core.Cards.CardColors.ParseScryfallColors(frontEntity.Colors);
                        if (colors.Count > 0) mdfcConcrete.SetColorIndicator(colors);
                    }
                    OverlayAdditiveBinders(mdfcBuilt, frontEntity, owner, replacements, effects);
                }
                return mdfcBuilt;
            }
        }

        if (routeThroughNamedFactories
            // #3981 — a land is built from its text by the binder chain below,
            // unless its text alone would leave a printed line unbound: then its
            // definition builds it (LandsBuiltByDefinition).
            && (!CurrentTypes.HasType(shell, Majik.Core.Cards.Types.CardType.Land) || LandsBuiltByDefinition.Contains(shell.Name, landsBuiltFromText))
            && Majik.Core.CardData.ImplementedCardNames.HasRealFactory(shell.Name))
        {
            // APPROACH B — instance swap. Build the card through its factory
            // (owner == controller, matching what GameFacade already assigns).
            // CR 613.7c — route through the effects-aware overload so a factory
            // that registers a continuous LordStaticEffect / AttachedBoostEffect
            // (lord / anthem / equipment / aura) wires it against the live
            // per-game ContinuousEffectsService. Without this the static effect
            // was silently dropped in production: the factory's single-arg
            // Create never touches the service, so the lord built nothing live
            // (Empyrean Eagle / Leyline of the Guildpact / Dryad of the Ilysian
            // Grove / every LordStaticEffect anthem). Names with no effects-aware
            // overload fall back to the single-arg build — identical result.
            var built = Majik.Core.CardData.NamedCardFactory.Create(shell.Name, owner, effects);
            return FinishRoutedBuild(built, cardRepo?.GetByName(shell.Name), owner, replacements, effects, triggers, zones, eventBus);
        }

        shell.SetOwner(owner);
        BindCardAbilities(shell, owner, cardRepo, replacements, effects,
            triggers, zones, eventBus);

        // Stamp IsVanillaShell ONLY on the non-routed binder-chain path. A card
        // built through its [CardName] factory (the routed return above) is
        // implemented by definition — its behaviour may live in off-card
        // effects (continuous / replacement / CDA registered on a live service,
        // not as card.Abilities), which the classifier cannot see, so stamping
        // there false-flags cards like Blood Moon / Wild Nacatl / Pithing
        // Needle. Only lands + factory-less cards reach here, where the card is
        // fully bound and the classification is authoritative. Uses the same
        // shared classifier as ScryfallCardFactory.Create.
        if (cardRepo != null)
        {
            var entity = cardRepo.GetByName(shell.Name);
            if (entity != null
                && Majik.Core.CardData.VanillaShellClassifier.IsLikelyVanillaShell(shell, entity))
            {
                (shell as Majik.Core.Cards.Card)?.MarkAsVanillaShell();
            }
        }

        return shell;
    }

    /// <summary>
    /// The card <paramref name="name"/>'s <c>Create(CardBuildContext)</c> entry
    /// point builds against the game's services, finished and with its triggers
    /// bound; null when no factory declares one under that name.
    /// </summary>
    private static ICard? TryBuildFromContext(string name, CardEntity? entity, Player owner, GameServices services)
    {
        var replacementsBefore = services.Replacements.Count;
        var built = Majik.Core.CardData.NamedCardFactory.TryCreate(name, new CardBuildContext(owner, entity, services));
        if (built == null) return null;
        var finished = FinishRoutedBuild(built, entity, owner, services.Replacements, services.Effects,
            services.Triggers, services.Zones, services.EventBus,
            factoryRegisteredReplacements: services.Replacements.Count > replacementsBefore);
        BindTriggersToZone(finished, services.Triggers);
        return finished;
    }

    /// <summary>
    /// The steps every factory-built card gets after its factory returns:
    /// layer-system P/T, the colour indicator, the dedupe-guarded additive
    /// binders and the live Saga rebind.
    /// </summary>
    private static ICard FinishRoutedBuild(
        ICard built,
        CardEntity? entity,
        Player owner,
        ReplacementBus replacements,
        ContinuousEffectsService effects,
        TriggerManager? triggers,
        ZoneService? zones,
        IEventBus? eventBus,
        bool factoryRegisteredReplacements = false)
    {
        // Hook the CES so creatures get layer-system P/T (mirrors
        // BindCardAbilities). A factory that registers its own static does
        // not set ActiveEffects on the built card itself, so it must still be
        // wired for the card to READ its own (and others') layer P/T.
        if (BuiltCard.AsCreature(built) is { } creature)
        {
            creature.ActiveEffects = effects;
        }

        if (entity == null) return built;

        // #3840 — the card data's printed cost, types, P/T and loyalty win over
        // the ones the factory typed (CR 202.1, 205, 208, 306.5b).
        PrintedCharacteristics.Apply(built, entity);

        // Re-apply the color indicator the shell loader stamped (CR 202.2c) —
        // the factory may not. SetColorIndicator is idempotent; the union with
        // mana-cost pips is duplicate-safe.
        if (built is Majik.Core.Cards.Card concrete)
        {
            var colors = Majik.Core.Cards.CardColors.ParseScryfallColors(entity.Colors);
            if (colors.Count > 0) concrete.SetColorIndicator(colors);
        }

        OverlayAdditiveBinders(built, entity, owner, replacements, effects, factoryRegisteredReplacements);

        // CR 714.2b — re-bind a factory-attached Saga with the live
        // TriggerManager / ZoneService / EventBus so chapter abilities go on
        // the stack (an opponent can respond) and the Fable rummage prompts
        // the controller's agent. Idempotent: SagaBinder.Bind overwrites the
        // SagaState in place.
        if (built is Majik.Core.Cards.Permanent sagaPerm
            && sagaPerm.SagaState != null
            && triggers != null)
        {
            Majik.Core.CardData.SagaBinder.Bind(built, entity, effects, zones, triggers, eventBus);
        }
        return built;
    }

    /// <summary>
    /// CR 712 — split a composite "Front // Back" card name into its FRONT
    /// face. Returns false (with <paramref name="frontName"/> = the input)
    /// for single-faced names. Used to route MDFC fronts through their
    /// per-face <c>[CardName]</c> factory so the cast-either-face MdfcState is
    /// attached in production (deferral #3).
    /// </summary>
    private static bool TrySplitMdfcFrontFace(string name, out string frontName)
    {
        var idx = name?.IndexOf(" // ", StringComparison.Ordinal) ?? -1;
        if (idx < 0)
        {
            frontName = name ?? string.Empty;
            return false;
        }
        frontName = name![..idx];
        return true;
    }

    /// <summary>
    /// Overlay ONLY the additive/generic binders onto a factory-built card,
    /// each guarded so a keyword or mana ability the factory already added is
    /// never doubled. Runs the ETB replacement/counter/copy chain (which the
    /// factory may not register for non-land permanents). Does NOT run the
    /// triggered-ability / saga / affinity / loyalty binders — the factory
    /// owns those.
    /// </summary>
    private static void OverlayAdditiveBinders(
        ICard card,
        CardEntity entity,
        Player controller,
        ReplacementBus replacements,
        ContinuousEffectsService effects,
        bool factoryRegisteredReplacements = false)
    {
        // CR 205.1b — preserve EVERY printed card type. A [CardName] factory
        // builds a single concrete subclass (Creature / Land / …) that only
        // registers its OWN primary type, so a dual-type card built through
        // the factory route loses its secondary type unless the factory
        // remembered to AddCardType it (most do not — Esper Sentinel's
        // Artifact was silently dropped). Additively flag any parsed type the
        // built card is missing, so every artifact-creature / artifact-land /
        // enchantment-land is correctly typed in prod regardless of whether
        // its factory bothered. AddCardType is idempotent — a type the factory
        // already added is a no-op. Composite (DFC / split / adventure) rows
        // build as their FRONT face, so parse only the front half; adding the
        // back face's types here would mistype the front (e.g. a spell-front
        // // land-back MDFC must not become a Land).
        if (card is Card typedCard)
        {
            var typeLine = entity.TypeLine ?? "";
            var splitIdx = typeLine.IndexOf(" // ", StringComparison.Ordinal);
            var frontTypeLine = splitIdx >= 0 ? typeLine[..splitIdx] : typeLine;
            foreach (var t in Majik.Core.CardData.TypeLineParser.Parse(frontTypeLine).Types)
            {
                typedCard.AddCardType(t);
            }
        }

        var hadManaAbility = card.Abilities.OfType<Majik.Core.Abilities.IManaAbility>().Any();

        // KeywordBinder — the printed keywords from the card data (#3839). It
        // keeps a keyword the factory already attached and replaces one whose
        // parameter differs from the data's.
        KeywordBinder.Bind(card, entity, controller, effects);

        // OracleManaBinder — if the factory already gave the card a mana
        // ability, skip the binder entirely (it cannot know the factory's
        // intent and would double the source).
        if (!hadManaAbility)
        {
            OracleManaBinder.Bind(card, entity, controller);
        }

        // ETB replacement / counter / copy chain — generic, additive, and not
        // something a non-land factory typically registers. Mirrors
        // ScryfallCardFactory so the two binder entry points don't diverge.
        // A context-built factory that registered its own replacement effects
        // (#3654 stage 1) owns how its card enters: the binders' copies would
        // register a second one.
        if (!factoryRegisteredReplacements)
        {
            if (!ShockLandBinder.Bind(card, entity, replacements) &&
                !SubtypeEntersTappedBinder.Bind(card, entity, replacements) &&
                !ConditionalEntersTappedBinder.Bind(card, entity, replacements))
            {
                EntersTappedBinder.Bind(card, entity, replacements);
            }
            EntersWithCountersBinder.Bind(card, entity, replacements);
            EntersAsCopyBinder.Bind(card, entity, replacements, effects);
        }

        // CR 614.12 — "as this enters, choose a color" for the NON-LAND members
        // of the family (Coldsteel Heart's artifact, Utopia Sprawl's Aura). Their
        // [CardName] factory declared a ColorChoice;
        // register the agent-prompting ChooseColorReplacement so the controller
        // picks a colour as the permanent enters and the dynamic mana ability /
        // trigger reads that pick (the land members use ChooseColorLandBinder from
        // the binder chain). No-op when none was declared.
        ChooseColorPermanentBinder.Bind(card, replacements);

        // CR 614.1a — "If a(n) ... would be put into a graveyard ..., exile it
        // instead." for every permanent with the wording (bound once).
        GraveyardExileBinder.Bind(card, entity.OracleText, replacements);

        // #4141 / CR 603.5 — a "you may" triggered ability asks its controller.
        OptionalTriggerBinder.Bind(card, entity.OracleText);
    }

    /// <summary>
    /// Attaches abilities to a card after its owner is set. When
    /// <paramref name="cardRepo"/> is provided the full binder pipeline
    /// runs (KeywordBinder, OracleManaBinder, AffinityBinder, SagaBinder,
    /// OracleTriggeredAbilityBinder, ShockLandBinder). Without a repo only
    /// the basic-land mana path fires — preserving pre-existing behaviour.
    ///
    /// <paramref name="replacements"/> is the game's own ReplacementBus and
    /// is always non-null when called from <see cref="Majik.Core.Api.GameFacade.Create"/>; ShockLandBinder
    /// registers onto it unconditionally whenever the repo returns a matching
    /// shock-land entity (CR 614).
    /// </summary>
    /// <summary>
    /// CR 603.6 / 113.6 — a context-built card's triggered abilities are
    /// registered exactly while the card is in one of their active zones. The
    /// TriggerManager re-syncs on <c>CardMovedEvent</c>, which a direct move
    /// (an effect that edits the zones itself) never publishes; binding on
    /// the card's own zone change covers every move.
    /// </summary>
    private static void BindTriggersToZone(ICard card, TriggerManager triggers)
    {
        if (card is not Majik.Core.Cards.Card concrete) return;
        triggers.BindCard(card);
        concrete.ZoneChanged += (_, _) => triggers.BindCard(card);
    }
    private static void BindCardAbilities(
        ICard card,
        Player controller,
        ICardRepository? cardRepo,
        ReplacementBus replacements,
        ContinuousEffectsService effects,
        TriggerManager? triggers = null,
        ZoneService? zones = null,
        IEventBus? eventBus = null)
    {
        Majik.Core.Definitions.DefinitionRoute.Refuse(card, nameof(BindCardAbilities));
        // Every creature consults the game's CES for current P/T and keywords
        // (CR 613). Hook it up regardless of repo presence so vanilla creatures
        // still get layer-system computation when other effects target them.
        if (BuiltCard.AsCreature(card) is { } creature)
        {
            creature.ActiveEffects = effects;
        }

        if (cardRepo != null)
        {
            var entity = cardRepo.GetByName(card.Name);
            if (entity != null)
            {
                KeywordBinder.Bind(card, entity, controller, effects);
                OracleManaBinder.Bind(card, entity, controller);
                AffinityBinder.Bind(card, entity);
                // CR 714.2b — pass live runtime services so Saga chapter
                // abilities route through the stack (responder priority window)
                // and the Fable rummage prompts the controller's agent.
                SagaBinder.Bind(card, entity, effects, zones, triggers, eventBus);
                foreach (var trig in OracleTriggeredAbilityBinder.Bind(
                    card, entity, controller, allPlayers: null, eventBus: eventBus))
                {
                    card.AddAbility(trig);
                }
                // #4927 — adapt, populate and exert printed as the permanent's own ability.
                KeywordActionBinder.Bind(card, entity, controller);
                // #5140 — a "{cost}: This creature gets ±N/±N until end of turn." line.
                OracleActivatedAbilityBinder.BindPrinted(card, entity, controller);
                // ETB replacement chain (CR 614). Reconciles a long-standing
                // asymmetry with ScryfallCardFactory: BindCardAbilities used to
                // register ONLY the shock-land replacement, so subtype /
                // conditional / unconditional enters-tapped lands (surveil
                // lands, "this land enters tapped", check lands) entered
                // UNTAPPED in real matches. Run the full short-circuit chain
                // (Shock → Subtype → Conditional → Unconditional) plus the
                // independent counter / copy binders so the prod card-build
                // path matches the factory path exactly.
                if (!ShockLandBinder.Bind(card, entity, replacements) &&
                    !SubtypeEntersTappedBinder.Bind(card, entity, replacements) &&
                    !ConditionalEntersTappedBinder.Bind(card, entity, replacements))
                {
                    EntersTappedBinder.Bind(card, entity, replacements);
                }
                EntersWithCountersBinder.Bind(card, entity, replacements);
                EntersAsCopyBinder.Bind(card, entity, replacements, effects);
                GraveyardExileBinder.Bind(card, entity.OracleText, replacements);
                OracleLandActivatedAbilityBinder.Bind(card, entity, controller, eventBus);
                // Generic utility-land activated abilities (scry / draw / +1/+1
                // counter / token / damage / gain-life / return-from-graveyard /
                // destroy-target-land). Lands are NEVER routed through their
                // [CardName] factory, so these abilities were DEAD in prod —
                // this binder is the ONLY path that makes them fire in a real
                // match (v1-deferrals #12). Runs AFTER the fetch/Horizon binder
                // (those patterns are claimed first) and BEFORE ManlandBinder.
                LandActivatedAbilityBinder.Bind(card, entity, controller, effects, triggers, eventBus);
                // Manland (creature-land) animate + Restless attack triggers.
                // Lands are NEVER routed through their [CardName] factory (the
                // factory instance-swap is gated on !shell.HasType(Land)), so
                // the per-card manland factories are dead in production — this
                // binder is the ONLY path that gives a real-match manland its
                // animate ability + attack trigger. Reuses the shared
                // TypeEffects.Animation / keyword primitives the factories use.
                ManlandBinder.Bind(card, entity, controller, effects, triggers);
                OracleLoyaltyAbilityBinder.Bind(card, entity, controller);
                // CR 305.7 — additive land-retype static ("Each land is a
                // [basic] in addition to its other land types"): Urborg, Tomb
                // of Yawgmoth / Yavimaya, Cradle of Growth. Lands are never
                // routed through their [CardName] factory (FactoryRouting), so
                // the factory's effects-aware overload that wires this static
                // is never reached in prod — this binder wires it against the
                // live per-game CES + event bus instead.
                AdditiveLandSubtypeBinder.Bind(card, entity, effects, eventBus);
                // #4141 / CR 603.5 — a "you may" triggered ability asks its controller.
                OptionalTriggerBinder.Bind(card, entity.OracleText);
                return;
            }
        }

        // Fallback: no repo or unknown card — attach basic-land mana only.
        OracleManaBinder.BindBasicLandMana(card, controller);
    }
}
