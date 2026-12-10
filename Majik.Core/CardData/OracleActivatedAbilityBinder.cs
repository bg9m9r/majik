using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData;

/// <summary>
/// Card-identity-agnostic rebuilder that parses a creature's oracle text into
/// fresh, RE-SOURCEABLE <see cref="ActivatedAbility"/>s built on a supplied
/// <c>bearer</c> permanent. Sibling to
/// <see cref="OracleManaBinder.ParseTapManaCosts"/>: where that binder rebuilds
/// the MANA-ability slice ("{T}: Add …") against a new source, this binder
/// rebuilds the common NON-mana activated-ability shapes that appear on real
/// creature cards, re-homed so the cost taps/sacrifices the BEARER and the
/// effect references the BEARER ("this creature" = the bearer).
///
/// <para>The canonical consumer is Agatha's Soul Cauldron's ability-grant
/// static (CR 613.1f / 702.49): "creatures you control with +1/+1 counters on
/// them have all activated abilities of all creature cards exiled with Agatha's
/// Soul Cauldron." Engine abilities are CLOSURES over their source
/// <see cref="Card"/> — you cannot copy an imprinted creature's
/// <see cref="ActivatedAbility"/> onto a bearer because its cost/effect would
/// reference the EXILED card. A granted ability must be a FRESH ability built
/// against the bearer; the only sound way to do that for an arbitrary creature
/// is to RECONSTRUCT it from oracle text. This binder reconstructs the shapes it
/// can do correctly and skips everything else (see "Soundness boundary").</para>
///
/// <h3>Shapes rebuilt</h3>
/// <list type="bullet">
///   <item><b>Firebreathing / self-pump</b> —
///     <c>"{cost}: This creature gets ±X/±Y until end of turn."</c> Rebuilt as a
///     no-target <see cref="ActivatedAbility"/> whose resolution registers a
///     <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(±X, ±Y) against the BEARER's own
///     <see cref="Creature.ActiveEffects"/> (CR 613.1f Layer 7c; CR 514.2
///     expiry) — the all-positive form is exactly the primitive Fiery Hellhound
///     uses; a signed delta (a negative power/toughness leg, as on Aetherling /
///     Canyon Crab / Darklit Gargoyle / the Flowstone cycle) is equally sound to
///     re-home because the effect adds the raw signed ints to the bearer.
///     Also read (#5154): "… and gains &lt;keyword&gt;", "+X/+X …, where X is …"
///     (its power or toughness, your life total, cards in your hand, creature
///     cards in your graveyard, permanents you control of a noun, the sacrificed
///     creature's power; read as the ability resolves, CR 608.2h) and
///     "Activate only as a sorcery".</item>
///   <item><b>Mass-pump-other (anthem-grant)</b> —
///     <c>"{cost}: Other creatures you control get ±X/±Y until end of turn."</c>
///     The controller-scoped, board-wide sibling of the targeted pump-other
///     (War Screecher's <c>"{5}{W}, {T}: Other creatures you control get +1/+1
///     until end of turn."</c>). Rebuilt as a NO-target
///     <see cref="ActivatedAbility"/> whose resolution reads the BEARER's
///     CONTROLLER (CR 109.5 / 400.7 — "you" = the ability's controller),
///     snapshots every OTHER creature that controller controls (CR 608.2), and
///     registers a <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(±X, ±Y) against each
///     affected creature's own <see cref="Creature.ActiveEffects"/> (CR 613.1f
///     Layer 7c; CR 514.2 expiry). Sound to re-home because the scope is
///     "creatures YOU control" read off the BEARER's controller at resolution —
///     never the exiled imprinted card's controller; "OTHER" (CR 601.2c)
///     excludes the re-homed source (the bearer), so the bearer itself is not
///     pumped. Each delta carries its own sign, so a signed mass pump is
///     reconstructed too. Sound on any permanent bearer (an animated land can
///     pump the rest of the board).</item>
///   <item><b>Pinger</b> —
///     <c>"{cost}: This creature deals N damage to &lt;any target | target
///     creature | target player&gt;."</c> Rebuilt with a 1..1
///     <see cref="TargetRequest"/> and resolution through
///     <see cref="Fx.DealDamageAny"/> (Player / Creature / Planeswalker funnel,
///     CR 119.3 / 306.7) — exactly Endbringer's pinger.</item>
///   <item><b>Same-name-spillover pinger</b> —
///     <c>"{cost}: This creature deals N damage to target creature and each
///     other creature with the same name as that creature."</c> Izzet
///     Staticaster's shape. Rebuilt with a 1..1 <see cref="TargetRequest"/>; the
///     chosen creature takes N, then every OTHER battlefield creature whose
///     EFFECTIVE name (CR 707.2) matches — read off the live game at resolution —
///     also takes N (CR 109.2). Sound to re-home: the BEARER is only the source /
///     cost-payer; the spill set depends only on the chosen name + the current
///     board, never the exiled imprinted card.</item>
///   <item><b>Power-pinger</b> —
///     <c>"{cost}: This creature deals damage equal to its power to &lt;any
///     target | target creature | target player&gt;."</c> The variable-amount
///     sibling of the fixed pinger (Spikeshot Goblin). Rebuilt with a 1..1
///     <see cref="TargetRequest"/>; the damage amount is read off the BEARER's
///     <see cref="Permanent.GetEffectivePower"/> AT RESOLUTION (CR 608.2h — the
///     amount is determined as the ability resolves), so a pumped / animated /
///     counter-grown bearer scales the damage with ITS own power, never the
///     exiled card's printed power. This is the exact case that motivated the
///     re-sourceable representation: a "deal damage equal to its power" closure
///     MUST read the bearer.</item>
///   <item><b>Sacrifice-self pinger</b> —
///     <c>"Sacrifice this creature: It deals N damage to &lt;…&gt;."</c> Same as
///     above but the cost is <see cref="AdditionalCost.Sacrifice"/>(bearer)
///     instead of a mana/tap cost — exactly Mogg Fanatic.</item>
///   <item><b>Fight</b> —
///     <c>"{cost}: This creature fights target creature."</c> Rebuilt with a
///     1..1 <see cref="TargetRequest"/> and resolution through
///     <see cref="Fx.Fight"/> (CR 701.12). Sound to re-home: the BEARER is the
///     fight source — it deals its power to, and takes the power of, the chosen
///     creature, never the exiled card. Only the OPEN "target creature" filter is
///     reconstructed (a restricted filter like "target creature you don't
///     control" is skipped, consistent with the pinger's restricted-target
///     boundary). Creature-only (only a creature can fight).</item>
///   <item><b>Token-copy-of-target (hasty copy)</b> —
///     <c>"{cost}: Create a token that's a copy of (another) target nonlegendary
///     creature you control, except it has haste. Sacrifice it at the beginning
///     of the next end step."</c> Kiki-Jiki, Mirror Breaker / Reflection of
///     Kiki-Jiki's shape (CR 707.2 copy / 702.10 haste / 603.7 delayed sacrifice
///     / 701.16). Rebuilt with a 1..1 <see cref="TargetRequest"/>; on resolution
///     the BEARER's CONTROLLER (read off the live
///     <see cref="ResolutionContext.Source"/> / <see cref="ResolutionContext.Controller"/>)
///     mints a copy of the CHOSEN target — copiable values snapshotted per
///     CR 706.2 (name, base P/T, subtypes, keyword names, colour) — with haste
///     added, and a one-shot end-step sacrifice scheduled via the ambient
///     <see cref="TriggerManagerRegistry"/>. Sound to re-home: the BEARER is only
///     the source / cost-payer; the "another" / "nonlegendary" / "you control"
///     restrictions gate at resolve (CR 608.2b) measured against the live source +
///     controller, so the copy means "a creature the BEARER's controller controls"
///     — never the exiled imprinted card. Mirrors the bespoke
///     <see cref="Factories.KikiJikiMirrorBreakerFactory"/>'s re-home posture.</item>
///   <item><b>Tap / untap target</b> —
///     <c>"{cost}: Tap target creature."</c> /
///     <c>"{cost}: Untap target creature."</c> Rebuilt with a 1..1
///     <see cref="TargetRequest"/> and resolution through
///     <see cref="Fx.Tap(Permanent, Player, bool)"/> /
///     <see cref="Fx.Untap(Permanent)"/> (CR 701.21a / 701.27a) — exactly Master
///     Decoy / Goldmeadow Harrier. Sound to re-home: the BEARER is only the
///     source / cost-payer (its own {T} cost taps it); the effect (un)taps the
///     CHOSEN creature, never the exiled card and never the bearer. Only the OPEN
///     "target creature" filter is reconstructed (a restricted filter is skipped,
///     consistent with the pinger / fight restricted-target boundary). Not
///     creature-only: any permanent bearer can pay to tap a chosen creature.</item>
///   <item><b>Return target to hand</b> —
///     <c>"{cost}: Return target creature/permanent to its owner's hand."</c>
///     (CR 701.20.) Temporal Adept's
///     <c>"{U}{U}{U}, {T}: Return target permanent to its owner's hand."</c>
///     shape — the targeted-BOUNCE sibling of the tapper. Rebuilt with a 1..1
///     <see cref="TargetRequest"/> and resolution through
///     <see cref="Fx.BounceToHand(Majik.Core.Cards.ICard, Majik.Core.Services.ZoneService?)"/>.
///     Sound to re-home: the BEARER is only the source / cost-payer; the effect
///     bounces the CHOSEN target to ITS OWNER's hand (never the bearer's
///     controller's, never the exiled card). Only the OPEN "target creature" /
///     "target permanent" filters are reconstructed (a restricted filter like
///     "you control" / "an opponent controls" is skipped, consistent with the
///     pinger / tap-target restricted-target boundary). Not creature-only: any
///     permanent bearer can pay to bounce a chosen target.</item>
///   <item><b>Self-keyword grant</b> —
///     <c>"{cost}: This creature gains &lt;keyword&gt; until end of turn."</c>
///     (the keyword sibling of firebreathing). Rebuilt as a no-target
///     <see cref="ActivatedAbility"/> whose resolution registers a
///     <see cref="AbilityEffects.GrantUntilEndOfTurn"/> for the named keyword
///     against the BEARER's own <see cref="Creature.ActiveEffects"/> (CR 613.1f
///     Layer 6; CR 514.2 expiry). ONLY the closed set of simple,
///     parameter-free combat/evasion keywords is reconstructed (flying, first
///     strike, double strike, deathtouch, trample, lifelink, vigilance, haste,
///     reach, menace, indestructible, hexproof, fear, swampwalk) — a parameterised or unknown
///     keyword is skipped as unsound. Sound to re-home: the effect targets the
///     bearer, never the exiled card.</item>
///   <item><b>Targeted keyword grant</b> —
///     <c>"{cost}: (Another) target creature gains &lt;keyword&gt; until end of
///     turn."</c> (the grant-OTHER sibling of the self-keyword grant — Heliod,
///     Sun-Crowned's "{1}{W}: Another target creature gains lifelink until end of
///     turn."). Rebuilt with a 1..1 <see cref="TargetRequest"/> whose resolution
///     registers a <see cref="AbilityEffects.GrantUntilEndOfTurn"/> for the named
///     keyword against the CHOSEN TARGET creature's own
///     <see cref="Creature.ActiveEffects"/> (CR 613.1f Layer 6; CR 514.2 expiry).
///     The optional printed "Another" (CR 601.2c) is re-checked at resolve to
///     exclude the bearer. ONLY the closed <see cref="GrantableKeywords"/> set is
///     reconstructed; a parameterised / unknown keyword is skipped as unsound.
///     Sound to re-home onto any permanent bearer (the keyword lands on the chosen
///     creature, never the exiled card or the bearer).</item>
///   <item><b>Self-counter</b> —
///     <c>"{cost}: Put a/N +1/+1 counter(s) on this creature."</c> Rebuilt as a
///     no-target <see cref="ActivatedAbility"/> whose resolution adds the
///     +1/+1 counter(s) to the BEARER's own
///     <see cref="Majik.Core.Counters.CounterCollection"/> (CR 122.1 /
///     613.1f). Sound to re-home: the counter is placed on the bearer, never the
///     exiled card. (Especially apt for the Cauldron: the grown bearer is, by
///     construction, a creature you control with a +1/+1 counter.)</item>
///   <item><b>Targeted-counter</b> —
///     <c>"{cost}: Put a/N +1/+1 counter(s) on target creature."</c> The
///     to-TARGET counterpart of the self-counter shape (Hangarback Walker /
///     Walking Ballista / Ivy Lane Denizen-class counter sources). Rebuilt with a
///     1..1 <see cref="TargetRequest"/> whose resolution adds the +1/+1
///     counter(s) to the CHOSEN target creature's own
///     <see cref="Majik.Core.Counters.CounterCollection"/> (CR 122.1 / 613.1f).
///     Sound to re-home: the BEARER is only the source / cost-payer; the counter
///     lands on the chosen creature, never the exiled imprinted card and never
///     the bearer. Only the OPEN "target creature" filter is reconstructed
///     (consistent with the pump-other / tap-target restricted-target boundary);
///     not creature-only (any permanent bearer can pay to grow a chosen
///     creature).</item>
///   <item><b>Regenerate-self</b> —
///     <c>"{cost}: Regenerate this creature."</c> Rebuilt as a no-target
///     <see cref="ActivatedAbility"/> whose resolution creates a regeneration
///     shield on the BEARER via <see cref="Permanent.AddRegenerationShield"/>
///     (CR 701.18 / 701.15a) — the SAME shield primitive River Boa / Drudge
///     Skeletons / Mortivore / Lotleth Troll use. Sound to re-home onto any
///     permanent bearer (the shield is a <see cref="Permanent"/>-level
///     replacement, not creature-only). Trailing reminder text is stripped
///     before matching so both the bare and the reminder-bearing printings are
///     recognised.</item>
///   <item><b>Draw-a-card</b> —
///     <c>"{cost}: Draw a card."</c> / <c>"Draw N cards."</c> Rebuilt as a
///     no-target <see cref="ActivatedAbility"/> whose resolution draws for the
///     BEARER's CONTROLLER via <see cref="Majik.Core.Primitives.Fx.DrawCards"/>
///     (CR 121.1 / 613.1f) — the soundest re-home of all the non-mana shapes
///     because a draw has NO "this creature" / source reference (the controller
///     draws from their own library, never the exiled card). Count "a"/"one" ⇒
///     1, plus the spelled-out "two"/"three" and a bare digit; an unrecognised
///     count word is skipped. Sound on any permanent bearer, not just
///     creatures.</item>
///   <item><b>Target-player draw</b> —
///     <c>"{cost}: Target player draws a card."</c> / <c>"… draws N cards."</c>
///     The TARGETED-player sibling of draw-a-card (Endbringer's
///     <c>"{C}, {T}: Target player draws a card."</c>; Reckoner Bankbuster's
///     charge-counter draw). Rebuilt with a 1..1 target-player
///     <see cref="TargetRequest"/>; resolution reads the chosen player off
///     <see cref="ActivatedAbility.ChosenTargets"/> and draws via
///     <see cref="Majik.Core.Primitives.Fx.DrawCards"/> (CR 121 / 613.1f) — the
///     chosen player draws from THEIR OWN library, so the BEARER is only the
///     source / cost-payer, exactly the way the pinger's "target player" leg
///     routes a chosen-player effect. Count parsed like draw-a-card; an
///     unrecognised count is skipped. Sound on any permanent bearer.</item>
///   <item><b>Gain-life</b> —
///     <c>"{cost}: You gain N life."</c> Rebuilt as a no-target
///     <see cref="ActivatedAbility"/> whose resolution gains life for the
///     BEARER's CONTROLLER via <see cref="Majik.Core.Primitives.Fx.GainLife"/>
///     (CR 119.3 / 613.1f) — like draw, one of the soundest re-homes: "you gain
///     N life" references the controller's OWN life total, with NO "this
///     creature" / source reference at all, so re-homing is a clean
///     controller-scoped operation. Count is "a"/"one" ⇒ 1, the spelled-out
///     "two"/"three", or a bare digit; an unrecognised count is skipped. Sound
///     on any permanent bearer, not just creatures.</item>
///   <item><b>Each-opponent drain (life loss)</b> —
///     <c>"{cost}: Each opponent loses N life."</c> A controller-scoped GROUP
///     drain (CR 119.3 / 109.5 / 608.2 — no target slot). Rebuilt as a no-target
///     <see cref="ActivatedAbility"/> whose resolution reads the BEARER's
///     CONTROLLER's OPPONENT set live off <see cref="ResolutionContext.Game"/>
///     and routes N life loss to each through <see cref="Fx.LoseLife"/> — the
///     SAME primitive the declarative <c>lose_life_each_opponent</c> verb
///     (<see cref="Definitions.LoseLifeEachOpponentEffectDef"/>) uses. Like draw /
///     gain-life this is one of the soundest re-homes: "each opponent" is read off
///     the controller at resolution (CR 109.5 / 400.7 — "opponent" is relative to
///     the ability's controller), with NO "this creature" / source reference at
///     all, so re-homing is a clean controller-scoped operation, never the exiled
///     imprinted card's controller. The pure single-clause form is reconstructed
///     (Archers' Parapet's <c>"{1}{B}, {T}: Each opponent loses 1 life."</c>;
///     Engine Rat's pure-mana <c>"{5}{B}: Each opponent loses 2 life."</c>); a
///     compound "… and you gain N life" / variable "… for each &lt;X&gt;" drain is
///     skipped (its second clause / variable amount isn't reconstructed here).
///     Count "a"/"one" ⇒ 1, the spelled-out "two"/"three", or a bare digit; an
///     unrecognised count is skipped. Sound on any permanent bearer.</item>
///   <item><b>Scry-self</b> —
///     <c>"{cost}: Scry N."</c> Rebuilt as a no-target
///     <see cref="ActivatedAbility"/> whose resolution scries over the BEARER's
///     CONTROLLER's own library (<see cref="Majik.Core.Primitives.Fx.Scry"/> /
///     <see cref="Majik.Core.Keywords.ScryAction"/>, CR 701.20 / 613.1f) — like
///     draw / gain-life one of the soundest re-homes: "scry N" has NO "this
///     creature" / source reference, so re-homing is a clean controller-scoped
///     operation. The agent's scry decision is read off the live
///     <see cref="ResolutionContext"/> (the async-bodied <see cref="Effect"/>
///     ctor + <c>ctx.Agent</c>) — the SAME way the declarative scry_self verb
///     resolves it — so the closure prompts the live agent rather than needing
///     a captured one (no-agent fallback sends every peeked card to the bottom).
///     Count is "a"/"one" ⇒ 1, the spelled-out "two"/"three", or a bare digit;
///     an unrecognised count is skipped. Sound on any permanent bearer, not just
///     creatures.</item>
///   <item><b>Surveil-self</b> —
///     <c>"{cost}: Surveil N."</c> Rebuilt as a no-target
///     <see cref="ActivatedAbility"/> whose ResolutionContext-aware resolution
///     surveils the BEARER's CONTROLLER's own library (CR 701.42), consulting the
///     live agent off <see cref="ResolutionContext.Agent"/> (falling back to
///     <see cref="AgentRegistry"/>, then the all-to-graveyard default) — the EXACT
///     posture of the declarative <c>surveil_self</c> verb
///     (<see cref="Definitions.SurveilSelfEffectDef"/>). Sound to re-home onto any
///     permanent bearer: surveil references the controller's OWN library, with NO
///     "this creature" / source reference (Sinister Starfish, Rune-Sealed Wall).
///     The earlier "needs an agent decision the closure can't prompt for" note is
///     now stale — the resolution context carries the agent.</item>
///   <item><b>Mill-self</b> —
///     <c>"{cost}: Mill N."</c> Rebuilt as a no-target
///     <see cref="ActivatedAbility"/> whose resolution mills the BEARER's
///     CONTROLLER's own library via <see cref="Fx.Mill"/> (CR 701.13). No agent
///     decision (the cards move unconditionally), so the soundest of the two
///     library shapes. Count "a"/"one" ⇒ 1, "two"/"three", or a bare digit; an
///     unrecognised count is skipped. Sound on any permanent bearer (Excavated
///     Wall, Molt Tender, Skull Prophet).</item>
///   <item><b>Target-player mill</b> —
///     <c>"{cost}: Target player mills N."</c> The TARGETED-player sibling of
///     mill-self. Rebuilt with a 1..1 target-player
///     <see cref="TargetRequest"/>; resolution mills the CHOSEN player off
///     <see cref="ActivatedAbility.ChosenTargets"/> via <see cref="Fx.Mill"/> —
///     the chosen player mills from THEIR OWN library (CR 701.13), so the BEARER
///     is only the source / cost-payer, exactly the way the pinger's "target
///     player" leg routes a chosen-player effect.</item>
///   <item><b>Library-tutor-to-hand</b> —
///     <c>"{cost}: Search your library for a/an &lt;type&gt; card, [reveal it,]
///     put it into your hand, [then] shuffle."</c> An UNTARGETED tutor (the
///     searched card is a hidden choice, CR 115.1a). Rebuilt against the BEARER's
///     CONTROLLER's own library: gather the matching cards, prompt the live agent
///     via <see cref="Zones.LibrarySearch.PromptOnlyAsync"/> (deterministic
///     first-match fallback), move the pick into THAT controller's hand, then
///     shuffle (CR 701.19a / 701.20a / 613.1f) — the soundest library shape to
///     re-home because there is NO "this creature" / source reference at all (the
///     controller searches their OWN library, never the exiled imprinted card).
///     BOTH the OPEN plain card-type forms (<see cref="GraveyardCardFormPredicate"/>
///     — bare "card", "creature", "instant or sorcery", …) AND a general TYPED
///     SUB-FILTER ("basic land card", "Equipment card", a kindred subtype like
///     "Dragon card") are reconstructed via <see cref="SearchToHandFormPredicate"/>
///     — the hand destination accepts a card of ANY type, so a sub-filter is a
///     sound, source-independent candidate filter (CR 305 + CR 205.4 for basic
///     land; CR 301.5d / 308.2 subtype membership otherwise). This is the
///     EFFECT-side grammar paid down in
///     general-typed-subfilter-library-tutor-binder-grammar; the headline unblock
///     is Journeyer's Kite's "basic land card" hand tutor. An unrecognised form is
///     skipped, and a "put it onto the battlefield" land-ramp search is NOT this
///     shape (only the "to your hand" destination is matched). Sound on any
///     permanent bearer.</item>
///   <item><b>Search-to-battlefield (Equipment / land / basic-land tutor)</b> —
///     <c>"{cost}: Search your library for a/an &lt;Equipment|basic land|land&gt;
///     card, put it onto the battlefield, then shuffle."</c> The library-tutor-
///     onto-the-BATTLEFIELD sibling of the search-to-hand shape (Knight of the
///     Reliquary's land tutor; the Stoneforge-class Equipment tutor). Rebuilt as a
///     no-target <see cref="ActivatedAbility"/> whose ResolutionContext-aware
///     resolution searches the BEARER's CONTROLLER's own library for a card
///     matching the card-type filter — "Equipment card" (Artifact — Equipment
///     subtype, CR 301.5d), "land card" (Land type, CR 305), or "basic land card"
///     (Land type + Basic supertype, CR 205.4) — consults the live agent off
///     <see cref="ResolutionContext.Agent"/> (deterministic first-eligible
///     fallback, the SAME posture as the bespoke tutor factories), moves the pick
///     Library → Battlefield (through the controller's registered
///     <see cref="Majik.Core.Services.ZoneService"/> when one exists so ETB
///     triggers + replacements fire per CR 603.6a / 614; raw zone fallback
///     otherwise), then shuffles once (CR 701.20a). Sound to re-home onto ANY
///     permanent bearer: the search references the controller's OWN library, the
///     card enters the controller's battlefield, and the controller's library is
///     shuffled — NO "this creature" / source reference at all (same
///     controller-scoped soundness class as draw / mill / surveil). As of the
///     knight-of-the-reliquary-typed-sac-tutor-grammar close, the typed-sacrifice
///     cost on Knight's printed line ("Sacrifice a Forest or Plains") IS in the
///     cost grammar (see "Cost grammar" below), so Knight's EXACT line now
///     reconstructs end-to-end. A non-Equipment / non-land tutor (creature /
///     colour / a kindred sub-filter like "Goblin card") is still skipped as
///     unsound.</item>
/// </list>
///
/// <h3>Cost grammar</h3>
/// A cost is a <c>", "</c>-separated list of mana-symbol RUNS (each a
/// concatenation of one or more pips the way real oracle text writes a
/// multi-symbol cost — <c>{2}</c>, <c>{R}</c>, <c>{1}{U}</c>, <c>{2}{R}</c>, …)
/// and/or the tap symbol (<c>{T}</c>). All the mana symbols are folded into a
/// single <see cref="ManaCostCost"/>; a <c>{T}</c> becomes
/// <see cref="AdditionalCost.Tap"/>(bearer). So <c>"{R}, {T}:"</c>,
/// <c>"{T}:"</c>, <c>"{2}:"</c>, and <c>"{1}{U}:"</c> are all handled. The
/// <c>"Sacrifice this creature:"</c> cost becomes
/// <see cref="AdditionalCost.Sacrifice"/>(bearer). A
/// <c>"Sacrifice a/an &lt;subtype&gt; [or &lt;subtype&gt;]"</c> typed-sacrifice
/// leg (CR 701.16 — "Sacrifice a Forest or Plains" on Knight of the Reliquary)
/// becomes a <see cref="SacrificeFilteredCost"/> over the controller's
/// battlefield (the same typed-non-self primitive Ramunap Ruins / Scavenger
/// Grounds use); an unrecognised subtype word makes the leg unsound and the
/// clause is skipped. A
/// <c>"Remove N +1/+1 counters from this creature"</c> leg becomes
/// <see cref="AdditionalCost.RemoveCounters"/>(bearer, +1/+1, N) — the
/// re-source-safe counter-removal additional cost (CR 118.3) that rebinds onto
/// the bearer via <see cref="AdditionalCost.RebindSource"/>, exactly like the
/// bespoke Etched Oracle. So <c>"{1}, Remove four +1/+1 counters from this
/// creature: Target player draws three cards."</c> is reconstructed (the
/// counter-removal cost riding the existing target-player-draw verb).
///
/// <h3>Soundness boundary (what is deliberately SKIPPED, not broken)</h3>
/// To never emit an ability that would behave incorrectly when re-homed, any
/// clause whose cost or effect this binder cannot model EXACTLY is skipped:
/// <list type="bullet">
///   <item>Non-mana / non-tap / non-sacrifice cost tokens — energy
///     (<c>{E}</c>), Phyrexian (<c>{R/P}</c>), snow (<c>{S}</c>), <c>{X}</c>,
///     "Pay N life", "Discard a card", "Remove a counter", etc. — the cost
///     can't be reconstructed soundly, so the whole clause is skipped. (A
///     <c>"Sacrifice this creature"</c> cost and a typed-sacrifice cost
///     <c>"Sacrifice a/an &lt;subtype&gt; [or &lt;subtype&gt;]"</c> ARE modelled
///     — see the cost-grammar section; an unrecognised subtype word still
///     skips the clause.)</item>
///   <item>"Activate only …" riders (sorcery-speed, "only if", "only once each
///     turn") — the gating predicate isn't reconstructable here.</item>
///   <item>Restricted damage targets ("target creature defending player
///     controls", "target attacking creature", "another target creature") —
///     the candidate filter isn't reconstructed; only the open
///     any-target / target-creature / target-player forms are rebuilt.</item>
///   <item>Every shape not in the list above (general tutors with an open
///     candidate filter we don't model, mode-bearing abilities,
///     token makers, anthem grants, loyalty-style, bespoke one-offs). (The
///     Equipment / land / basic-land search-to-BATTLEFIELD tutor, listed in the
///     shapes-rebuilt section, IS reconstructed — its Equipment / land / basic-land
///     card-type filters; a general "search for a card" or kindred-sub-filter
///     ("Goblin card") tutor remains skipped. Scry /
///     mill / surveil, listed here previously, ARE now reconstructed above: the
///     library-selection shapes read their agent decision off the live
///     <see cref="ResolutionContext"/> the same way the declarative
///     scry_self / surveil_self verbs resolve it — see the scry-self / surveil-self
///     / mill-self shapes above.) These are unbounded and not generally
///     reconstructable from oracle text without
///     per-card work — a correct partial beats a broken "all".</item>
/// </list>
/// </summary>
public static class OracleActivatedAbilityBinder
{
    // A cost token is one of:
    //   * {T} — the tap symbol;
    //   * a RUN of one-or-more concatenated mana pips we can model exactly —
    //     generic digits, W/U/B/R/G/C and hybrid (CR 107.4e) — written the way
    //     oracle text spells a multi-symbol cost ("{R}", "{1}{U}", "{R/W}");
    //   * a "Remove N +1/+1 counters from this creature" counter-removal token
    //     (CR 118.3) — a re-source-safe additional cost (rides
    //     AdditionalCost.RemoveCounters, which rebinds onto the bearer via
    //     RebindSource, exactly like the bespoke Etched Oracle). N is a/one ⇒ 1,
    //     a small spelled-out word, or a bare digit.
    // Anything else ({X}, {E}, {S}, Phyrexian {R/P}, a counter type other than
    // +1/+1, …; "Pay N life" and "Discard a card" outside the self-pump shape,
    // see SelfPumpCostToken) is intentionally NOT matched so
    // the clause is skipped as unsound. The cost is a ", "-separated list of
    // these (TryBuildCostList re-validates each token before folding). The
    // counter-removal token contains no comma, so the ", " split is safe.
    private const string RemoveCountersToken =
        @"Remove (?:a|one|two|three|four|five|\d+) \+1/\+1 counters? from this creature";

    // A sacrifice cost token (CR 701.21) — "Sacrifice a/an/another <noun>
    // [or <noun>]", the noun a card type or subtype, or a subtype and
    // "creature" ("an Atog creature"; PermanentNoun reads it).
    // Re-source-safe: it sacrifices ONE matching permanent the BEARER's
    // CONTROLLER controls (SacrificeFilteredCost, #2831), and "another" excludes
    // the bearer. An unrecognised noun makes the token unsound and the clause is
    // skipped. The token contains no comma, so the ", " cost-list split is safe.
    private const string SacrificeTypedToken =
        @"Sacrifice (?:an?|another) [A-Za-z]+(?: creature)?(?: or [A-Za-z]+)?";

    private const string ManaRunToken = @"(?:\{(?:\d+|[WUBRGC]|[WUBRG2]/[WUBRG])\})+";

    private const string CostToken =
        @"(?:\{T\}|" + ManaRunToken + "|" + RemoveCountersToken
        + @"|" + SacrificeTypedToken + @")";
    private const string CostList = CostToken + @"(?:\s*,\s*" + CostToken + @")*";

    // Matches a single counter-removal cost token and captures its count word.
    private static readonly Regex RemoveCountersTokenRegex = new(
        @"^Remove (a|one|two|three|four|five|\d+) \+1/\+1 counters? from this creature$",
        RegexOptions.IgnoreCase);

    // Matches a single sacrifice cost token: the article and the noun.
    private static readonly Regex SacrificeTypedTokenRegex = new(
        @"^Sacrifice (?<article>an?|another) (?<noun>[A-Za-z]+(?: creature)?(?: or [A-Za-z]+)?)$",
        RegexOptions.IgnoreCase);

    // Spelled-out small counts that appear on real "Remove N +1/+1 counters"
    // additional costs ("a"/"one" ⇒ 1). A bare digit is also accepted; an
    // unrecognised word makes the cost unsound and the clause is skipped.
    private static readonly IReadOnlyDictionary<string, int> CounterCountWords =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = 1,
            ["one"] = 1,
            ["two"] = 2,
            ["three"] = 3,
            ["four"] = 4,
            ["five"] = 5,
        };

    // "{cost}: This creature gets ±N/±N[ and gains <keyword>] until end of
    // turn[, where X is …].[ Activate only once each turn.| Activate no more
    // than twice each turn.][ Activate only as a sorcery.]" — the one reading of
    // the self-pump line, for a card's own printed ability (BindPrinted) and for
    // a granted one (RebuildActivatedAbilities). Each delta carries its own sign
    // (Aetherling's +1/-1, CR 613.4c) and may be X. The subject is "this
    // creature" or the card's own name (CR 201.5), checked in TryBuildSelfPump.
    // The keyword is one of GrantableKeywords and X one of ReadSelfPumpX's
    // phrases. Any other rider ("for each …", a second sentence) is not this
    // shape.
    private const string SelfPumpCostToken =
        @"(?:" + CostToken + @"|Discard a card|Pay \d+ life)";

    private static readonly Regex SelfPumpRegex = new(
        @"^(?<cost>" + SelfPumpCostToken + @"(?:\s*,\s*" + SelfPumpCostToken + @")*)\s*:\s*"
        + @"(?<subject>[^.:""]+?) gets (?<p>[+-](?:\d+|X))/(?<t>[+-](?:\d+|X))"
        + @"(?: and gains (?<keyword>[a-z]+(?: [a-z]+)?))? until end of turn"
        + @"(?:, where X is (?<x>[^.]+))?\."
        + @"(?<limit> Activate only once each turn\.| Activate no more than twice each turn\.)?"
        + @"(?<sorcery> Activate only as a sorcery\.)?$",
        RegexOptions.IgnoreCase);

    // "the number of artifacts you control" — the noun is PermanentNoun's.
    private static readonly Regex ControlledCountRegex = new(
        @"^the number of (?<noun>.+) you control$", RegexOptions.IgnoreCase);

    // "{cost}: Target creature gets ±X/±Y until end of turn."
    // A TARGETED pump (pump-OTHER) — the activated sibling of firebreathing where
    // the buff lands on a CHOSEN creature rather than the source itself. A common
    // self-source combat-trick / on-demand-lord payoff on real creature cards.
    // Sound to re-home: the BEARER is only the source / cost-payer; the
    // PumpUntilEndOfTurnEffect (CR 613.1f Layer 7c) registers against the CHOSEN
    // TARGET creature's own ActiveEffects, never the exiled imprinted card. Like
    // the self-pump shape each delta carries its OWN sign, so a signed targeted
    // pump ("+2/-2") is reconstructed too. Only the OPEN "target creature" filter
    // is reconstructed (no restricted candidate filter like "target creature you
    // control"), consistent with the pinger / fight restricted-target boundary.
    private static readonly Regex PumpOtherRegex = new(
        @"^(" + CostList + @")\s*:\s*Target creature gets ([+-]\d+)/([+-]\d+) until end of turn\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Other creatures you control get ±X/±Y until end of turn."
    // A controller-scoped MASS pump (anthem-grant) — the non-targeted, board-wide
    // sibling of the targeted PumpOtherRegex. A common activated payoff on real
    // creature cards (War Screecher's "{5}{W}, {T}: Other creatures you control
    // get +1/+1 until end of turn."). RE-SOURCE-SAFE to reconstruct because the
    // scope is "creatures YOU control" (CR 109.5 / 400.7 — "you" = the ability's
    // controller): the rebuilt effect reads the BEARER's CONTROLLER at resolution
    // and pumps each OTHER creature that controller controls, never the exiled
    // imprinted card's controller. "OTHER" (CR 601.2c) excludes the ability's
    // source — which re-homes to the BEARER — so the bearer itself is NOT pumped.
    // Each PumpUntilEndOfTurnEffect (CR 613.1f Layer 7c; CR 514.2 expiry)
    // registers against the affected creature's OWN ActiveEffects, exactly the
    // way the targeted pump-other registers against its chosen target's
    // ActiveEffects. Like the self/targeted pump each delta carries its OWN sign,
    // so a signed mass pump ("+2/-1") is reconstructed too. Non-targeted (no
    // TargetRequest): the snapshot of affected creatures is read off the live
    // board at resolution (CR 608.2). Group 1 = cost, groups 2/3 = the signed
    // power / toughness deltas.
    private static readonly Regex MassPumpOtherRegex = new(
        @"^(" + CostList + @")\s*:\s*Other creatures you control get ([+-]\d+)/([+-]\d+) until end of turn\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: This creature deals N damage to <target form>."
    private static readonly Regex PingerRegex = new(
        @"^(" + CostList + @")\s*:\s*This creature deals (\d+) damage to (any target|target creature|target player)\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: This creature deals N damage to target creature and each other
    // creature with the same name as that creature." (Izzet Staticaster's
    // spillover shape, CR 109.2 exact-name match / CR 707.2 copy-effect name.)
    // A targeted ping that SPILLS to every OTHER battlefield creature sharing the
    // chosen creature's EFFECTIVE name. Re-source-safe to reconstruct: the BEARER
    // is ONLY the source / cost-payer (its own {T} cost taps it); the damage lands
    // on the chosen creature + the same-name set read off the LIVE game at
    // resolution — never the exiled imprinted card. The same-name sweep reads
    // every player's battlefield off rc.Game (the re-homed source's live game),
    // so it scopes to the whole board the way the printed card does, with no
    // dependence on the source card's own identity. Group 1 = cost, group 2 = N.
    private static readonly Regex SameNameSpilloverPingerRegex = new(
        @"^(" + CostList + @")\s*:\s*This creature deals (\d+) damage to target creature and each other creature with the same name as that creature\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: This creature deals damage equal to its power to <target form>."
    // The POWER-pinger sibling of the fixed-amount pinger (Spikeshot Goblin's
    // "{R}, {T}: This creature deals damage equal to its power to any target.").
    // Re-source-safe to reconstruct, and the EXACT case that motivated the
    // re-sourceable representation: the damage amount must read the BEARER's
    // power at resolution (CR 608.2h — determined as the ability resolves), NOT
    // the exiled imprinted card's. The rebuilt effect reads
    // <see cref="Permanent.GetEffectivePower"/> off the BEARER source, so an
    // animated-land or pumped bearer scales the damage with ITS own power, never
    // the exiled card's printed power. Group 1 = cost, group 2 = target form.
    private static readonly Regex PowerPingerRegex = new(
        @"^(" + CostList + @")\s*:\s*This creature deals damage equal to its power to (any target|target creature|target player)\.$",
        RegexOptions.IgnoreCase);

    // "Sacrifice this creature: It deals N damage to <target form>."
    private static readonly Regex SacPingerRegex = new(
        @"^Sacrifice this creature:\s*It deals (\d+) damage to (any target|target creature|target player)\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Tap target creature." / "{cost}: Untap target creature."
    // (CR 701.21a / 701.27a.) A self-source tapper / untapper is one of the most
    // common activated control shapes on real creature cards (Master Decoy,
    // Goldmeadow Harrier, Icatian Javelineers-style tappers; the untap leg covers
    // Pestermite-style "untap target" payoffs). Sound to re-home: the BEARER is
    // ONLY the source / cost-payer (its own {T} cost taps it); the effect taps /
    // untaps the CHOSEN target creature via Fx.Tap / Fx.Untap — the verb has NO
    // "this creature" / source reference at all, so re-homing is a clean tap of a
    // chosen permanent, never the exiled imprinted card. Only the OPEN "target
    // creature" filter is reconstructed (no restricted candidate filter), consistent
    // with the pinger / fight / pump-other restricted-target boundary. Group 2 is
    // the verb ("Tap" | "Untap").
    private static readonly Regex TapTargetRegex = new(
        @"^(" + CostList + @")\s*:\s*(Tap|Untap) target creature\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Return target creature to its owner's hand." /
    // "{cost}: Return target permanent to its owner's hand." (CR 701.20.)
    // A self-source targeted BOUNCE is a classic activated tempo shape on real
    // creature cards (Temporal Adept's "{U}{U}{U}, {T}: Return target permanent
    // to its owner's hand."; the bounce sibling of the tapper / pinger). Sound to
    // re-home: the BEARER is ONLY the source / cost-payer (its own {T}/mana cost);
    // the effect returns the CHOSEN target to ITS OWNER's hand via
    // Fx.BounceToHand — the verb has NO "this creature" / source reference at all
    // and bounces to the TARGET's owner (never the bearer's controller), so
    // re-homing is a clean controller-agnostic bounce of a chosen permanent, never
    // the exiled imprinted card. Only the OPEN "target creature" / "target
    // permanent" filters are reconstructed (no restricted candidate filter like
    // "target permanent you control" or "an opponent controls"), consistent with
    // the pinger / fight / tap-target restricted-target boundary. The bearer need
    // NOT be a creature (any permanent bearer can pay to bounce a chosen target),
    // so this does not gate on Creature. Group 2 = the target filter
    // ("creature" | "permanent").
    private static readonly Regex ReturnToHandTargetRegex = new(
        @"^(" + CostList + @")\s*:\s*Return target (creature|permanent) to its owner's hand\.$",
        RegexOptions.IgnoreCase);

    // The OPEN, source-independent card-type forms a graveyard-recursion ability
    // ("Return target <X> card from your graveyard to your hand.") may reference.
    // Each maps to an unambiguous card-type membership predicate over a card in a
    // graveyard, with NO dependence on the source card's identity, so the
    // candidate filter reconstructs soundly (CR 602.1c). The bare "card" form (no
    // type word) matches any card. A typed sub-filter ("Zombie card", "Arcane
    // card", "basic land card") that is NOT a plain card-type test is NOT matched
    // — its candidate filter isn't reconstructed here, consistent with the
    // restricted-target soundness boundary of the battlefield shapes. The leading
    // optional group captures the type word ("" for the bare "card" form).
    private const string GraveyardCardTypeForm =
        @"(?:(creature or planeswalker|artifact or enchantment|instant or sorcery"
        + @"|creature|artifact|enchantment|land|planeswalker|instant|sorcery|permanent) )?";

    // "{cost}: Return target <X> card from your graveyard to your hand." (CR 701.20.)
    // The graveyard->hand graveyard-recursion sibling of the battlefield->hand
    // ReturnToHandTargetRegex bounce. A self-source graveyard-recursion body is a
    // classic activated card-advantage shape on real creature cards (Dowsing
    // Shaman's "{2}{G}, {T}: Return target enchantment card from your graveyard to
    // your hand."; Lord of the Undead; Salvage Scout). Sound to re-home onto ANY
    // permanent bearer: the BEARER is ONLY the source / cost-payer (its own
    // {T}/mana cost); the "your graveyard" scope (CR 109.5 / 400.7 — "your" = the
    // ability's controller) reads the BEARER's CONTROLLER's graveyard, never the
    // exiled imprinted card's graveyard, and the chosen card returns to that
    // controller's hand via Fx.ReturnFromGraveyardToHand — never the exiled card.
    // Only the OPEN card-type forms (GraveyardCardTypeForm) are reconstructed; a
    // typed sub-filter ("Zombie card", "basic land card", "Arcane card") is
    // skipped as unsound, and a restricted cost token skips the clause. Group 1 =
    // cost, group 2 = the optional card-type word (empty for the bare "card" form).
    private static readonly Regex ReturnFromGraveyardToHandRegex = new(
        @"^(" + CostList + @")\s*:\s*Return target " + GraveyardCardTypeForm
        + @"card from your graveyard to your hand\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Search your library for a/an <X> card, [reveal it,] put it into
    // your hand, [then] shuffle." (CR 701.19a — search; CR 701.20a — shuffle.)
    // The library-tutor-to-hand sibling of the graveyard-recursion shape: instead
    // of pulling from the graveyard, a CHOSEN (hidden, CR 115.1a) library card of
    // the printed type is fetched to the controller's hand. A classic activated
    // card-advantage / toolbox shape on real creature cards (Fauna Shaman's
    // "{G}, {T}, Discard a creature card: Search your library for a creature
    // card …" body — the search leg; equipment / kindred toolbox engines). This is
    // the SOUNDEST library shape to re-home: the search operates on the BEARER's
    // CONTROLLER's OWN library and the pick lands in THAT controller's hand —
    // there is NO "this creature" / source reference at all (CR 701.19a / 613.1f),
    // so re-homing is a clean controller-scoped tutor, never the exiled imprinted
    // card. BOTH the OPEN plain card-type forms (GraveyardCardTypeForm — the same
    // source-independent card-type predicates the graveyard-recursion shape uses)
    // AND a general TYPED SUB-FILTER ("basic land card", "Equipment card", a
    // kindred subtype like "Squirrel card") are reconstructed here: the
    // tutor-to-HAND destination accepts a card of ANY type, so a sub-filter
    // predicate (CR 305 land + CR 205.4 Basic supertype for "basic land"; CR
    // 301.5d / 308.2 subtype membership for "Equipment" / kindred) is an
    // unambiguous, source-independent candidate filter that re-homes soundly — it
    // rides the SAME controller-scoped LibrarySearch path, never the exiled
    // imprinted card. (This is the EFFECT-side typed-sub-filter grammar paid down
    // in general-typed-subfilter-library-tutor-binder-grammar; the headline unblock
    // is Journeyer's Kite's "basic land card" hand tutor.) The captured form word
    // is validated in SearchToHandFormPredicate; an unrecognised word makes the
    // form unsound and the clause is skipped (the bf-tutor's kindred-skip boundary
    // is unchanged — putting an arbitrary kindred card onto the battlefield is the
    // separate, harder soundness case). The "to your HAND" destination is required
    // (a "put it onto the battlefield" search is the ramp shape, NOT this
    // tutor-to-hand shape, and is matched by SearchToBattlefieldRegex instead).
    // The optional printed "reveal it," step and the optional "then" before
    // "shuffle" are both tolerated. Group 1 = cost, group 2 = the optional form
    // word(s) (empty for the bare "card" form) — a plain card-type, "basic land",
    // or a single subtype word.
    private static readonly Regex TutorToHandRegex = new(
        @"^(" + CostList + @")\s*:\s*Search your library for an? "
        + @"(?:(basic land|[A-Za-z]+(?: or [A-Za-z]+)?) )?"
        + @"card,\s*(?:reveal it,\s*)?put it into your hand,\s*(?:then\s*)?shuffle\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Target creature you control gains protection from the color of
    // your choice until end of turn." (CR 702.16 / 601.2c.) Mother of Runes'
    // (and Giver of Runes / any "protection from <chosen color>" body's) shape.
    // A self-source on-demand protection grant is a classic activated payoff on
    // real creature cards. Sound to re-home: the BEARER is ONLY the source /
    // cost-payer (its own {T} cost taps it); the ProtectionAbility lands on the
    // CHOSEN target creature via a self-sourced layer 6 grant against the
    // target's OWN ActiveEffects (CR 613.1f Layer 6) — never the exiled imprinted
    // card and never the bearer itself. The "you control" candidate filter scopes
    // to the bearer's controller-side creatures (a RESTRICTED filter, but a sound
    // one to reconstruct here — unlike the open "target creature" forms, "creature
    // YOU control" is unambiguous: it is exactly the controller's battlefield
    // creatures, with no source-card dependence). The chosen colour is a CR 601.2c
    // "of your choice" decision made as the ability is put on the stack; the
    // deterministic binder path has no agent to prompt, so it defaults to white
    // (first WUBRG) — the SAME posture as MotherOfRunesFactory's WhitePicker
    // default (the agent colour prompt is a documented v1 gap shared by both
    // surfaces). The "color of your choice" wording is matched explicitly; a
    // fixed-colour protection grant ("protection from red") is NOT this shape and
    // is skipped (it would need its own reconstruction, and is not the Cauldron's
    // canonical re-home target).
    private static readonly Regex ProtectionGrantRegex = new(
        @"^(" + CostList + @")\s*:\s*Target creature you control gains protection from the colou?r of your choice until end of turn\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: This creature fights target creature." (CR 701.12.)
    // A self-source fight is a common activated payoff on real creature cards
    // (a {cost}: ~ fights target creature ability). Sound to re-home: the SOURCE
    // of the fight is the BEARER — it both deals its power to, and takes the
    // power of, the chosen creature (Fx.Fight), never the exiled imprinted card.
    // Only the OPEN "target creature" filter is reconstructed (no restricted
    // candidate filter like "target creature you don't control"), consistent
    // with the restricted-target soundness boundary of the pinger shape.
    private static readonly Regex FightRegex = new(
        @"^(" + CostList + @")\s*:\s*This creature fights target creature\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Create a token that's a copy of (another) target nonlegendary
    // creature you control, except it has haste. Sacrifice it at the beginning of
    // the next end step." (CR 707.2 token copy / 702.10 haste / 603.7 delayed
    // sacrifice.) Kiki-Jiki, Mirror Breaker's "{T}: …" line and Reflection of
    // Kiki-Jiki's "{1}, {T}: …another target…" line — the canonical "make a
    // hasty copy of a creature you control" payoff. Re-source-safe to reconstruct:
    // the BEARER is ONLY the source / cost-payer (its own {T}/mana cost); the
    // token copies the CHOSEN target (a creature read off ChosenTargets) and
    // enters under the BEARER's CONTROLLER (read off the live source at resolve),
    // never the exiled imprinted card. The printed restrictions
    // (another / nonlegendary / you-control / still on the battlefield) gate at
    // RESOLVE (CR 608.2b), measured against the live bearer + its controller — so
    // the re-homed copy means "another nonlegendary creature the BEARER's
    // controller controls" (exactly the bespoke KikiJikiMirrorBreakerFactory's
    // re-home posture). The optional printed "another" (CR 601.2c "another" =
    // "different from the source") is captured so resolve can exclude the bearer.
    // The token gains haste (CR 702.10 / "except it has haste") even when the
    // original lacks it, and the spawn schedules a one-shot end-step sacrifice
    // (CR 603.7 / 701.16) via the ambient TriggerManagerRegistry — shape-only
    // paths with no live manager skip the sacrifice (the token still entered),
    // matching the bespoke factory's two-mode posture. Group 1 = cost, group 2 =
    // the optional "another " prefix.
    private static readonly Regex TokenCopyOfTargetRegex = new(
        @"^(" + CostList + @")\s*:\s*Create a token that's a copy of (another )?"
        + @"target nonlegendary creature you control, except it has haste\.\s*"
        + @"Sacrifice it at the beginning of the next end step\.$",
        RegexOptions.IgnoreCase);

    // The OPEN, source-independent permanent-target forms a "Destroy/Exile
    // target <X>." ability may reference. Each maps to an unambiguous card-type
    // membership predicate with NO dependence on the source card's identity, so
    // the candidate filter reconstructs soundly (CR 602.1c / 608.2b). RESTRICTED
    // forms ("target tapped creature", "target creature an opponent controls",
    // "another target creature", "target permanent you don't control") are NOT
    // matched — their candidate filter isn't reconstructed here, consistent with
    // the pinger / fight / tap-target open-target soundness boundary. Group is
    // captured so the builder can scope the TargetRequest's candidate gatherer.
    private const string PermanentTargetForm =
        @"(creature or planeswalker|artifact or enchantment|nonland permanent"
        + @"|creature|artifact|enchantment|land|planeswalker|permanent)";

    // "{cost}: Destroy target <X>." with an optional "It can't be regenerated."
    // rider (Avatar of Woe / Visara — "{T}: Destroy target creature. It can't be
    // regenerated."). CR 701.7 — a "destroy" effect: the destroy gates on
    // Indestructible (CR 702.12b) and consumes a regeneration shield (CR 701.15c)
    // unless the rider suppresses it (DestroyNoRegeneration). The verb has NO
    // "this creature" / source reference, so re-homing is a clean destroy of the
    // CHOSEN permanent, never the exiled imprinted card. Group 1 = cost, group 2 =
    // target form, group 3 = the optional no-regen rider (non-empty when present).
    private static readonly Regex DestroyTargetRegex = new(
        @"^(" + CostList + @")\s*:\s*Destroy target " + PermanentTargetForm
        + @"\.(\s*It can't be regenerated\.)?$",
        RegexOptions.IgnoreCase);

    // "{cost}: Exile target <X>." CR 701.20 — move the CHOSEN permanent to its
    // owner's exile zone. Like the destroy leg the verb is source-independent, so
    // re-homing exiles the chosen permanent, never the exiled imprinted card.
    // Group 1 = cost, group 2 = target form.
    private static readonly Regex ExileTargetRegex = new(
        @"^(" + CostList + @")\s*:\s*Exile target " + PermanentTargetForm + @"\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: This creature gains <keyword> until end of turn."
    private static readonly Regex SelfKeywordGrantRegex = new(
        @"^(" + CostList + @")\s*:\s*This creature gains (.+?) until end of turn\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: (Another) target creature gains <keyword> until end of turn."
    // A TARGETED keyword grant (grant-OTHER) — the keyword sibling of the
    // targeted-pump shape (PumpOtherRegex) where the keyword lands on a CHOSEN
    // creature rather than the source itself. Heliod, Sun-Crowned's activated
    // half ("{1}{W}: Another target creature gains lifelink until end of turn.")
    // is the canonical case, but the bare "Target creature gains <keyword> …"
    // form is the same shape (a self-source on-demand keyword payoff is a common
    // activated ability on real creature cards). Sound to re-home: the BEARER is
    // only the source / cost-payer; the AbilityEffects.GrantUntilEndOfTurn
    // (CR 613.1f Layer 6; CR 514.2 expiry) registers against the CHOSEN TARGET
    // creature's own ActiveEffects, never the exiled imprinted card and never the
    // bearer. The optional printed "Another" (CR 601.2c "another" = "different
    // from the source") is matched and recorded so the rebuilt target request can
    // exclude the bearer at resolve — same posture as the rest of the engine's
    // printed-"another" predicates that gate at resolve. Only the closed
    // GrantableKeywords set is reconstructed; an unknown or parameterised keyword
    // is skipped as unsound (CR 613.1f — a granted ability must be modelled
    // exactly), consistent with the self-keyword-grant soundness boundary. Group 2
    // = the optional "Another " prefix, group 3 = the keyword.
    private static readonly Regex KeywordGrantOtherRegex = new(
        @"^(" + CostList + @")\s*:\s*(Another )?target creature gains (.+?) until end of turn\.$",
        RegexOptions.IgnoreCase);

    // The closed set of simple, parameter-free keywords this binder will grant
    // via a self-keyword-grant ability. Each maps the oracle spelling → the
    // canonical keyword name CreatureCharacteristics.Keywords stores (the set is
    // OrdinalIgnoreCase, so casing is for readability). Parameterised keywords
    // (ward N, protection from X) and anything not here is skipped as unsound —
    // a granted keyword must be reconstructable EXACTLY (CR 613.1f).
    private static readonly IReadOnlyDictionary<string, string> GrantableKeywords =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["flying"] = "Flying",
            ["first strike"] = "First Strike",
            ["double strike"] = "Double Strike",
            ["deathtouch"] = "Deathtouch",
            ["trample"] = "Trample",
            ["lifelink"] = "Lifelink",
            ["vigilance"] = "Vigilance",
            ["haste"] = "Haste",
            ["reach"] = "Reach",
            ["menace"] = "Menace",
            ["indestructible"] = "Indestructible",
            ["hexproof"] = "Hexproof",
            ["fear"] = "Fear",
            ["swampwalk"] = "Swampwalk",
        };

    // "{cost}: Put a/N +1/+1 counter(s) on this creature."
    // A self-source counter-placement ability (e.g. a creature with a
    // {cost}: grow-itself ability). Sound to re-home: the counter is placed on
    // the BEARER's own CounterCollection — the granted ability never touches the
    // exiled card. "Put a +1/+1 counter" → N = 1; an explicit "Put 2 +1/+1
    // counters" → N = the stated count.
    private static readonly Regex SelfCounterRegex = new(
        @"^(" + CostList + @")\s*:\s*Put (?:a|one|(\d+)) \+1/\+1 counters? on this creature\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Put a/N +1/+1 counter(s) on target creature."
    // The to-TARGET counterpart of the self-counter shape (SelfCounterRegex):
    // instead of growing the source, a CHOSEN creature gets the +1/+1
    // counter(s). Hangarback Walker / Walking Ballista / Ivy Lane Denizen-class
    // "{cost}: Put a +1/+1 counter on target creature" sources, and the
    // canonical Cauldron re-home of any imprinted creature whose activated
    // ability adds a +1/+1 counter to a target. Sound to re-home: the BEARER is
    // ONLY the source / cost-payer (its own {T}/mana cost); the
    // CounterCollection.Add (CR 122.1 / 613.1f) lands on the CHOSEN target
    // creature's OWN counters — never the exiled imprinted card and never the
    // bearer. Only the OPEN "target creature" filter is reconstructed (no
    // restricted candidate filter like "target creature you control"),
    // consistent with the pinger / fight / tap-target / pump-other
    // restricted-target boundary. The bearer need NOT be a creature (any
    // permanent bearer can pay to grow a chosen creature), so this does not gate
    // on Creature the way self-counter does. Group 1 = cost, group 2 = explicit
    // count (absent ⇒ "a"/"one" ⇒ 1).
    private static readonly Regex CounterOtherRegex = new(
        @"^(" + CostList + @")\s*:\s*Put (?:a|one|(\d+)) \+1/\+1 counters? on target creature\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Draw a card." / "Draw N cards." (CR 121.) A self-source draw is
    // one of the most common activated card-advantage shapes on real creature
    // cards (Arcanis the Omnipotent "{T}: Draw three cards.", a host of
    // {T}: Draw payoffs). Sound to re-home: a draw references the BEARER's
    // CONTROLLER's own library/hand (Fx.DrawCards), NEVER the exiled imprinted
    // card — no "this creature" / source reference at all, so this is the
    // soundest re-home of any non-mana shape. The count is "a"/"one" ⇒ 1, an
    // explicit digit ("draw 2 cards"), or a small spelled-out word
    // ("two"/"three" — the only forms that appear on real activated draw
    // abilities). An unrecognised count word makes the clause unsound and is
    // skipped. Trailing reminder text is stripped before matching.
    private static readonly Regex DrawCardsRegex = new(
        @"^(" + CostList + @")\s*:\s*Draw (a|one|two|three|\d+) cards?\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Target player draws a card." / "Target player draws N cards."
    // (CR 121 / 115.) The TARGETED-player sibling of the self-source draw shape
    // (DrawCardsRegex): instead of the controller drawing, a CHOSEN player draws.
    // Endbringer's "{C}, {T}: Target player draws a card." is the canonical case;
    // Reckoner Bankbuster's charge-counter mode draws this way too. Sound to
    // re-home: a draw has NO "this creature" / source reference — the chosen
    // player draws from THEIR OWN library, never the exiled imprinted card — so
    // the BEARER is only the source / cost-payer (its own {T}/mana cost). Rebuilt
    // with a 1..1 target-player TargetRequest and resolution through
    // Fx.DrawCards on the CHOSEN player (read off ChosenTargets), exactly the way
    // PingerRegex's "target player" leg routes a chosen-player effect. The count
    // is "a"/"one" ⇒ 1, a spelled-out "two"/"three", or a bare digit (reusing
    // DrawCountWords); an unrecognised count word is skipped as unsound. Group 1 =
    // cost, group 2 = count token.
    private static readonly Regex TargetPlayerDrawRegex = new(
        @"^(" + CostList + @")\s*:\s*Target player draws (a|one|two|three|\d+) cards?\.$",
        RegexOptions.IgnoreCase);

    // Spelled-out small counts that appear on real "Draw N cards" activated
    // abilities. "a"/"one" ⇒ 1. Larger counts on activated draw abilities are
    // always written as a word in this range (no real card says "draw 9 cards"
    // on an activated ability), but a bare digit is also accepted for safety.
    private static readonly IReadOnlyDictionary<string, int> DrawCountWords =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = 1,
            ["one"] = 1,
            ["two"] = 2,
            ["three"] = 3,
        };

    // "{cost}: You gain N life." (CR 119.3.) A self-source lifegain is a common
    // activated payoff on real creature cards (a cleric / soul-warden style
    // {T}: gain payoff, Staff-of-Domination-style {N}, {T}: you gain N life).
    // Sound to re-home: "you gain N life" references the BEARER's CONTROLLER's
    // OWN life total (Fx.GainLife), NEVER the exiled imprinted card — no "this
    // creature" / source reference at all, so this is as sound a re-home as
    // draw. The count is "a"/"one" ⇒ 1, an explicit digit ("you gain 5 life"),
    // or a small spelled-out word ("two"/"three"). An unrecognised count word
    // makes the clause unsound and is skipped. Trailing reminder text is
    // stripped before matching. (Note: "Pay N life" is a COST, not an effect,
    // and is never matched here — this only recognises gaining life.)
    private static readonly Regex GainLifeRegex = new(
        @"^(" + CostList + @")\s*:\s*You gain (a|one|two|three|\d+) life\.$",
        RegexOptions.IgnoreCase);

    // Spelled-out small counts that appear on real "You gain N life" activated
    // abilities ("a"/"one" ⇒ 1). A bare digit is also accepted for larger
    // amounts; an unrecognised word makes the clause unsound and is skipped.
    private static readonly IReadOnlyDictionary<string, int> LifeCountWords =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = 1,
            ["one"] = 1,
            ["two"] = 2,
            ["three"] = 3,
        };

    // "{cost}: Each opponent loses N life." (CR 119.3 / 109.5.) A controller-
    // scoped GROUP drain — every OPPONENT of the ability's controller loses N
    // life (no target slot, CR 608.2). One of the most common activated drain
    // payoffs on real creature cards (Archers' Parapet's "{1}{B}, {T}: Each
    // opponent loses 1 life."; Engine Rat's pure-mana "{5}{B}: Each opponent
    // loses 2 life."). RE-SOURCE-SAFE to reconstruct: "each opponent" is read off
    // the BEARER's CONTROLLER's opponent set at resolution (CR 109.5 / 400.7 —
    // "opponent" is relative to the ability's controller), never the exiled
    // imprinted card's controller; the drain has NO "this creature" / source
    // reference at all, so re-homing is a clean controller-scoped operation —
    // exactly as sound as gain-life / draw, and it routes through the SAME
    // Fx.LoseLife primitive the declarative lose_life_each_opponent verb uses
    // (CardDefRuntime.BuildLoseLifeEachOpponentEffect). Non-targeted: the opponent
    // set is resolved LIVE off rc.Game.AllPlayers at resolution (a control change
    // carries the ability, CR 109.5). The pure "Each opponent loses N life." form
    // is matched; a compound "… and you gain N life" / "… for each <X>" drain is
    // NOT this shape (its second clause / variable amount isn't reconstructed
    // here) and is skipped, consistent with the single-clause soundness boundary.
    // Does NOT gate on Creature (a drain is sound on any permanent bearer — the
    // controller's opponents lose life, not the permanent). Count is "a"/"one" ⇒ 1,
    // a spelled-out "two"/"three" (reusing LifeCountWords), or a bare digit; an
    // unrecognised count word makes the clause unsound and is skipped. Group 1 =
    // cost, group 2 = count token.
    private static readonly Regex LoseLifeEachOpponentRegex = new(
        @"^(" + CostList + @")\s*:\s*Each opponent loses (a|one|two|three|\d+) life\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Scry N." (CR 701.20.) A self-source scry is a common activated
    // library-smoothing shape on real creature cards (a {T}: Scry payoff). Sound
    // to re-home: scry references the BEARER's CONTROLLER's OWN library
    // (Fx.Scry / ScryAction), NEVER the exiled imprinted card — there is no "this
    // creature" / source reference at all, so this is as sound a re-home as draw
    // / gain-life. The agent's scry decision is read off the live
    // ResolutionContext (Effect's async-body ctor + ctx.Agent), exactly the way
    // the declarative scry_self verb (CardDefRuntime.BuildScrySelfEffect) and the
    // OracleTriggeredAbilityBinder's "Scry N" rider resolve it — so re-homing
    // captures no source-card identity. The count is "a"/"one" ⇒ 1, a
    // spelled-out "two"/"three", or a bare digit; an unrecognised count word
    // makes the clause unsound and is skipped. Does NOT gate on Creature (a scry
    // is sound on any permanent bearer — the controller scries, not the
    // permanent). Group 1 = cost, group 2 = count token.
    private static readonly Regex ScrySelfRegex = new(
        @"^(" + CostList + @")\s*:\s*Scry (a|one|two|three|\d+)\.$",
        RegexOptions.IgnoreCase);

    // Spelled-out small counts that appear on real "Scry N" activated abilities
    // ("a"/"one" ⇒ 1). A bare digit is also accepted for larger amounts; an
    // unrecognised word makes the clause unsound and is skipped.
    private static readonly IReadOnlyDictionary<string, int> ScryCountWords =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = 1,
            ["one"] = 1,
            ["two"] = 2,
            ["three"] = 3,
        };

    // "{cost}: Regenerate this creature." (CR 701.18 / 701.15a.)
    // A self-source regeneration ability — one of the most common activated
    // abilities on real creature cards (River Boa, Drudge Skeletons, Wall of
    // Bone, Twisted Abomination, Lotleth Troll, Mortivore, …). Sound to re-home:
    // a regeneration shield protects the BEARER (Permanent.AddRegenerationShield),
    // never the exiled card. Reminder text in parentheses ("(The next time this
    // creature would be destroyed …)") is stripped before matching so both the
    // bare and the reminder-bearing oracle spellings are recognised. The
    // self-source "Regenerate this creature" / "Regenerate {self name}" forms
    // are matched; a target-OTHER regenerate ("Regenerate target creature") is
    // NOT — its target candidate filter isn't reconstructed here, so it is
    // skipped as unsound (consistent with the restricted-target boundary above).
    private static readonly Regex RegenerateSelfRegex = new(
        @"^(" + CostList + @")\s*:\s*Regenerate this creature\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Surveil N." (CR 701.42.) A self-source surveil — look at the top
    // N cards of YOUR library, then put any number into your graveyard and the
    // rest back on top in any order. One of the most common activated
    // graveyard-fuel / card-selection shapes on real creature cards (Sinister
    // Starfish, Rune-Sealed Wall, Coastal Bulwark's "{2}, {T}: Surveil 1."). Sound
    // to re-home onto ANY permanent bearer: surveil references the BEARER's
    // CONTROLLER's own library, never the exiled imprinted card — there is no
    // "this creature" / source reference at all, so re-homing is a clean
    // controller-scoped operation (CR 701.42 / 613.1f). The earlier soundness
    // boundary note ("surveil needs an agent decision the closure can't prompt
    // for") is now stale: the ResolutionContext-aware effect body reads the live
    // agent off rc.Agent (falling back to AgentRegistry, then the
    // all-to-graveyard default) exactly the way the declarative surveil_self verb
    // does (CardDefRuntime.BuildSurveilSelfEffect). N is always written as a digit
    // on real surveil text ("Surveil 1", "Surveil 2"). Group 2 = N.
    private static readonly Regex SurveilSelfRegex = new(
        @"^(" + CostList + @")\s*:\s*Surveil (\d+)\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Mill N." (CR 701.13.) A self-source mill — put the top N cards of
    // YOUR library into your graveyard. A common activated graveyard-fuel shape on
    // real creature cards (Excavated Wall "{1}, {T}: Mill a card.", Molt Tender /
    // Skull Prophet "{T}: Mill a/two card(s)."). Sound to re-home onto ANY
    // permanent bearer: mill references the BEARER's CONTROLLER's own library,
    // never the exiled imprinted card — no "this creature" / source reference at
    // all, so re-homing is a clean controller-scoped operation (CR 701.13 /
    // 613.1f). Unlike surveil it needs no agent decision (the cards move
    // unconditionally to the graveyard), so it is the soundest of the two. The
    // count is "a"/"one" ⇒ 1, a spelled-out "two"/"three", or a bare digit
    // (reusing MillCountWords); an unrecognised count is skipped. Group 2 = count.
    private static readonly Regex MillSelfRegex = new(
        @"^(" + CostList + @")\s*:\s*Mill (a|one|two|three|\d+) cards?\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Target player mills N." (CR 701.13.) The TARGETED-player sibling of
    // the self-mill shape: a CHOSEN player mills rather than the controller. A
    // common activated mill/disruption shape. Sound to re-home: mill references
    // the chosen player's OWN library (Fx.Mill on ChosenTargets), never the exiled
    // imprinted card, so the BEARER is only the source / cost-payer — exactly the
    // way PingerRegex's "target player" leg routes a chosen-player effect. Count
    // parsed like self-mill; an unrecognised count is skipped. Group 2 = count.
    private static readonly Regex TargetPlayerMillRegex = new(
        @"^(" + CostList + @")\s*:\s*Target player mills (a|one|two|three|\d+) cards?\.$",
        RegexOptions.IgnoreCase);

    // Spelled-out small counts that appear on real "Mill N cards" activated
    // abilities ("a"/"one" ⇒ 1). A bare digit is also accepted; an unrecognised
    // word makes the clause unsound and is skipped.
    private static readonly IReadOnlyDictionary<string, int> MillCountWords =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = 1,
            ["one"] = 1,
            ["two"] = 2,
            ["three"] = 3,
        };

    // "{cost}: Return this card from your graveyard to your hand."
    // (CR 113.6 — a graveyard-zone activated ability; CR 701.20 — "return … to
    // its owner's hand".) The self-recursion shape that World Breaker's
    // "{G}, Exile this card from your graveyard: Return this card to its owner's
    // hand" and Colossal Skyturtle's Channel graveyard return both wear (the
    // "Exile this card from your graveyard" cost half is folded into the resolve
    // body — see the factory note). Sound to re-home: the verb references ONLY
    // the source itself ("this card") and its owner, with no board dependence,
    // so the rebuilt effect returns the BEARER (rc.Source) from ITS owner's
    // graveyard to ITS owner's hand. When the bearer is on the battlefield (the
    // Cauldron's only grantee — a creature you control with a +1/+1 counter) the
    // zone guard makes it a clean no-op, never touching the exiled imprinted
    // card. The cost is any mana / {T} run; a cost half this binder cannot model
    // (e.g. "Sacrifice a land", "Exile this card from your graveyard") is NOT
    // part of the reconstructed cost grammar, so a printing whose ONLY cost is
    // such a token is skipped as unsound (TryBuildCostList returns null). Group 1
    // = cost. Both "this card"/"this creature" and "its owner's hand"/"your hand"
    // spellings are accepted. A trailing reminder run is stripped before matching.
    private static readonly Regex GraveyardReturnSelfRegex = new(
        @"^(" + CostList + @")\s*:\s*Return this (?:card|creature) (?:from your graveyard )?to (?:its owner's|your) hand\.$",
        RegexOptions.IgnoreCase);

    // "{cost}: Search your library for a/an <Equipment|basic land|land> card, put
    // it/that card onto the battlefield, then shuffle." (CR 701.19a search /
    // CR 701.20a shuffle.) The library-TUTOR-onto-BATTLEFIELD sibling of the
    // search-to-hand shape (Fauna Shaman, which is bespoke + RebindTo). The
    // canonical re-home target is Knight of the Reliquary's "Search your library
    // for a land card, put it onto the battlefield, then shuffle." — and as of
    // the knight-of-the-reliquary-typed-sac-tutor-grammar close the typed-
    // sacrifice cost on Knight's printed line ("Sacrifice a Forest or Plains") IS
    // in the CostList grammar (SacrificeTypedToken), so Knight's EXACT printed
    // line now reconstructs end-to-end (cost + effect). Sound to re-home onto ANY
    // permanent bearer: the search references the BEARER's CONTROLLER's OWN
    // library (CR 109.5 / 400.7 — "your" = the ability's controller), the chosen
    // card enters the controller's battlefield, and the controller's library is
    // shuffled — never the exiled imprinted card. There is no "this creature" /
    // source reference, so the re-home is a clean controller-scoped tutor (the
    // same soundness class as the draw / mill / surveil controller-scoped shapes).
    // The candidate filter is restricted to the OPEN, source-independent card-type
    // forms that appear on real "put onto the battlefield" tutors — "Equipment
    // card" (Artifact — Equipment subtype membership, CR 301.5d), "land card"
    // (Land type membership, CR 305), and "basic land card" (Land type + Basic
    // supertype, CR 205.4) — each an unambiguous predicate with no source-card
    // dependence. A non-Equipment / non-land tutor or a kindred sub-filter
    // ("Goblin card") is NOT this shape and is skipped, consistent with the
    // restricted-target soundness boundary. Group 1 = cost, group 2 = the card
    // form ("Equipment" | "basic land" | "land"); "basic land" precedes "land" in
    // the alternation so it is preferred. The optional "it"/"that card" phrasing
    // and the trailing ", then shuffle." are matched but carry no captured data.
    private static readonly Regex SearchToBattlefieldRegex = new(
        @"^(" + CostList + @")\s*:\s*Search your library for an? (Equipment|basic land|land) card,"
        + @" put (?:it|that card|them) onto the battlefield, then shuffle\.$",
        RegexOptions.IgnoreCase);

    private static readonly Regex ManaRunRegex = new("^" + ManaRunToken + "$", RegexOptions.IgnoreCase);

    private static readonly Regex PayLifeTokenRegex = new(@"^Pay (\d+) life$", RegexOptions.IgnoreCase);

    // A single tap symbol inside a cost list.
    private static readonly Regex TapTokenRegex = new(@"^\{T\}$", RegexOptions.IgnoreCase);

    // "{2}{G}: Adapt 2." / "{2}{G}{W}: Populate." / "{1}{G}{W}, {T}: Populate."
    private static readonly Regex KeywordActionAbilityRegex = new(
        @"^(?<cost>(?:\{[0-9WUBRGC]+\})+(?:, \{T\})?): (?:Adapt (?<n>[1-9]\d?)|Populate)\.$",
        RegexOptions.CultureInvariant);

    // Trailing parenthetical reminder text on an oracle line, e.g.
    // "(The next time this creature would be destroyed this turn, …)". Reminder
    // text is non-rules flavour (CR 207.2) and varies across printings, so it is
    // stripped before a line is matched against the shape regexes — otherwise a
    // card whose regenerate line carries reminder text (Drudge Skeletons, Wall
    // of Bone) would fail to match a regex anchored to the rules text. Stripping
    // is conservative: it only removes a parenthesised run that ENDS the line.
    private static readonly Regex TrailingReminderRegex = new(
        @"\s*\([^)]*\)\s*$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Parse <paramref name="oracleText"/> into fresh non-mana
    /// <see cref="ActivatedAbility"/>s re-homed to <paramref name="bearer"/>.
    /// Mana abilities are NOT produced here — those come from
    /// <see cref="OracleManaBinder.ParseTapManaCosts"/>. Returns an empty list
    /// when the text has no rebuildable non-mana activated clause (the common
    /// case: a vanilla creature, or one whose only abilities are outside the
    /// soundly-rebuildable set).
    /// </summary>
    /// <param name="oracleText">The imprinted creature card's oracle text.</param>
    /// <param name="bearer">The permanent the rebuilt abilities are sourced on.
    /// Must be a <see cref="Creature"/> for self-pump (pump is a creature-only
    /// Layer-7c effect); damage abilities re-home onto any permanent.</param>
    /// <param name="controller">The bearer's controller (the ability's
    /// controller + the player who pays its costs).</param>
    /// <param name="selfName">The name of the card the text is printed on,
    /// which the text may use for "this creature" (CR 201.5).</param>
    public static IReadOnlyList<ActivatedAbility> RebuildActivatedAbilities(
        string? oracleText,
        Permanent bearer,
        Player controller,
        string? selfName = null)
    {
        ArgumentNullException.ThrowIfNull(bearer);
        ArgumentNullException.ThrowIfNull(controller);

        var result = new List<ActivatedAbility>();
        if (string.IsNullOrWhiteSpace(oracleText)) return result;

        foreach (var rawLine in oracleText.Split('\n'))
        {
            // Strip any trailing reminder text (CR 207.2) so a shape regex
            // anchored to the rules text still matches a printing that carries
            // it (e.g. "{B}: Regenerate this creature. (The next time …)").
            var line = TrailingReminderRegex.Replace(rawLine.Trim(), string.Empty).Trim();
            if (line.Length == 0) continue;

            // CR 701.46a, 701.36 — "{cost}: Adapt N." and "{cost}: Populate.":
            // the whole effect is one keyword action of a family.
            if (TryBuildKeywordActionAbility(line, bearer, controller) is { } keywordAction)
            {
                result.Add(keywordAction);
                continue;
            }

            if (TryBuildSelfPump(line, selfName, bearer, controller) is { } selfPump)
            {
                result.Add(selfPump);
                continue;
            }

            var massPumpOther = MassPumpOtherRegex.Match(line);
            if (massPumpOther.Success)
            {
                var ability = TryBuildMassPumpOther(massPumpOther, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var pumpOther = PumpOtherRegex.Match(line);
            if (pumpOther.Success)
            {
                var ability = TryBuildPumpOther(pumpOther, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var powerPing = PowerPingerRegex.Match(line);
            if (powerPing.Success)
            {
                var costs = TryBuildCostList(powerPing.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                result.Add(BuildPowerPinger(costs, powerPing.Groups[2].Value, bearer, controller));
                continue;
            }

            var spillover = SameNameSpilloverPingerRegex.Match(line);
            if (spillover.Success)
            {
                var costs = TryBuildCostList(spillover.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                var amount = int.Parse(spillover.Groups[2].Value);
                result.Add(BuildSameNameSpilloverPinger(costs, amount, bearer, controller));
                continue;
            }

            var ping = PingerRegex.Match(line);
            if (ping.Success)
            {
                var costs = TryBuildCostList(ping.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                var amount = int.Parse(ping.Groups[2].Value);
                result.Add(BuildPinger(costs, amount, ping.Groups[3].Value, bearer, controller));
                continue;
            }

            var sacPing = SacPingerRegex.Match(line);
            if (sacPing.Success)
            {
                var amount = int.Parse(sacPing.Groups[1].Value);
                var costs = new List<ICost> { AdditionalCost.Sacrifice(bearer) };
                result.Add(BuildPinger(costs, amount, sacPing.Groups[2].Value, bearer, controller));
                continue;
            }

            var fight = FightRegex.Match(line);
            if (fight.Success)
            {
                var costs = TryBuildCostList(fight.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                var ability = BuildFight(costs, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var tokenCopy = TokenCopyOfTargetRegex.Match(line);
            if (tokenCopy.Success)
            {
                var costs = TryBuildCostList(tokenCopy.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                var requireAnother = tokenCopy.Groups[2].Success
                    && tokenCopy.Groups[2].Value.Trim().Length > 0;
                result.Add(BuildTokenCopyOfTarget(costs, requireAnother, bearer, controller));
                continue;
            }

            var destroy = DestroyTargetRegex.Match(line);
            if (destroy.Success)
            {
                var costs = TryBuildCostList(destroy.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                var noRegen = destroy.Groups[3].Success
                    && destroy.Groups[3].Value.Trim().Length > 0;
                result.Add(BuildDestroyOrExileTarget(
                    costs, exile: false, noRegen: noRegen,
                    destroy.Groups[2].Value, bearer, controller));
                continue;
            }

            var exile = ExileTargetRegex.Match(line);
            if (exile.Success)
            {
                var costs = TryBuildCostList(exile.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                result.Add(BuildDestroyOrExileTarget(
                    costs, exile: true, noRegen: false,
                    exile.Groups[2].Value, bearer, controller));
                continue;
            }

            var tapTarget = TapTargetRegex.Match(line);
            if (tapTarget.Success)
            {
                var costs = TryBuildCostList(tapTarget.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                var untap = string.Equals(
                    tapTarget.Groups[2].Value, "Untap", StringComparison.OrdinalIgnoreCase);
                result.Add(BuildTapTarget(costs, untap, bearer, controller));
                continue;
            }

            var returnToHand = ReturnToHandTargetRegex.Match(line);
            if (returnToHand.Success)
            {
                var costs = TryBuildCostList(returnToHand.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                result.Add(BuildReturnToHandTarget(
                    costs, returnToHand.Groups[2].Value, bearer, controller));
                continue;
            }

            var returnFromGy = ReturnFromGraveyardToHandRegex.Match(line);
            if (returnFromGy.Success)
            {
                var costs = TryBuildCostList(returnFromGy.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                result.Add(BuildReturnFromGraveyardToHand(
                    costs, returnFromGy.Groups[2].Value, bearer, controller));
                continue;
            }

            var tutorToHand = TutorToHandRegex.Match(line);
            if (tutorToHand.Success)
            {
                var costs = TryBuildCostList(tutorToHand.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                var tutor = BuildTutorToHand(
                    costs, tutorToHand.Groups[2].Value, bearer, controller);
                if (tutor == null) continue; // unrecognised typed sub-filter — skip as unsound
                result.Add(tutor);
                continue;
            }

            var protGrant = ProtectionGrantRegex.Match(line);
            if (protGrant.Success)
            {
                var costs = TryBuildCostList(protGrant.Groups[1].Value, bearer, controller);
                if (costs == null) continue; // unsound cost token — skip
                result.Add(BuildProtectionGrant(costs, bearer, controller));
                continue;
            }

            var kwGrant = SelfKeywordGrantRegex.Match(line);
            if (kwGrant.Success)
            {
                var ability = TryBuildSelfKeywordGrant(kwGrant, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var kwGrantOther = KeywordGrantOtherRegex.Match(line);
            if (kwGrantOther.Success)
            {
                var ability = TryBuildKeywordGrantOther(kwGrantOther, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var counterOther = CounterOtherRegex.Match(line);
            if (counterOther.Success)
            {
                var ability = TryBuildCounterOther(counterOther, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var selfCounter = SelfCounterRegex.Match(line);
            if (selfCounter.Success)
            {
                var ability = TryBuildSelfCounter(selfCounter, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var regenerate = RegenerateSelfRegex.Match(line);
            if (regenerate.Success)
            {
                var ability = TryBuildRegenerateSelf(regenerate, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var targetPlayerDraw = TargetPlayerDrawRegex.Match(line);
            if (targetPlayerDraw.Success)
            {
                var ability = TryBuildTargetPlayerDraw(targetPlayerDraw, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var draw = DrawCardsRegex.Match(line);
            if (draw.Success)
            {
                var ability = TryBuildDrawCards(draw, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var gainLife = GainLifeRegex.Match(line);
            if (gainLife.Success)
            {
                var ability = TryBuildGainLife(gainLife, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var loseLifeEachOpp = LoseLifeEachOpponentRegex.Match(line);
            if (loseLifeEachOpp.Success)
            {
                var ability = TryBuildLoseLifeEachOpponent(loseLifeEachOpp, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var scry = ScrySelfRegex.Match(line);
            if (scry.Success)
            {
                var ability = TryBuildScrySelf(scry, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var surveil = SurveilSelfRegex.Match(line);
            if (surveil.Success)
            {
                var ability = TryBuildSurveilSelf(surveil, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var targetPlayerMill = TargetPlayerMillRegex.Match(line);
            if (targetPlayerMill.Success)
            {
                var ability = TryBuildTargetPlayerMill(targetPlayerMill, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var mill = MillSelfRegex.Match(line);
            if (mill.Success)
            {
                var ability = TryBuildMillSelf(mill, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var gyReturn = GraveyardReturnSelfRegex.Match(line);
            if (gyReturn.Success)
            {
                var ability = TryBuildGraveyardReturnSelf(gyReturn, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }

            var searchToBf = SearchToBattlefieldRegex.Match(line);
            if (searchToBf.Success)
            {
                var ability = TryBuildSearchToBattlefield(searchToBf, bearer, controller);
                if (ability != null) result.Add(ability);
                continue;
            }
        }

        return result;
    }

    /// <summary>
    /// "{cost}: Adapt N." (CR 701.46a) or "{cost}: Populate." (CR 701.36) as
    /// the whole of <paramref name="line"/> (reminder text left out): the
    /// ability whose one effect is the family's (<see cref="Majik.Core.Keywords.AdaptEffect"/>,
    /// <see cref="Majik.Core.Keywords.PopulateEffect"/>). Null for any other line.
    /// </summary>
    internal static ActivatedAbility? TryBuildKeywordActionAbility(string line, Permanent bearer, Player controller)
    {
        var m = KeywordActionAbilityRegex.Match(line);
        if (!m.Success) return null;
        var costs = TryBuildCostList(m.Groups["cost"].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token
        IEffect effect = m.Groups["n"].Success
            ? new Majik.Core.Keywords.AdaptEffect(int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture))
            : new Majik.Core.Keywords.PopulateEffect();
        return new ActivatedAbility(
            source: bearer, controller: controller, costs: costs, effects: new[] { effect },
            rebindSafe: true);
    }

    /// <summary>
    /// CR 602.1 / 113.3b — the activated abilities a card with no definition
    /// prints: bind each ordinary printed activation independently of its siblings.
    /// Both text build paths call it; a card with a factory builds its own.
    /// </summary>
    internal static void BindPrinted(ICard card, CardEntity entity, Player controller)
    {
        if (card is not Permanent permanent || entity.OracleText is not { } text || !text.Contains(':')) return;
        var useFrames = text.Contains(" until end of turn.", StringComparison.Ordinal) && !ImplementedCardNames.HasRealFactory(entity.Name)
            && HasMultiplePrintedActivations(text);
        // CR 113.6, 602.1, 711.2: a line under a level or class symbol is conditional.
        foreach (var printed in CardText.LineSplitter.Lines(text, CurrentTypes.HasSubtype(permanent, CardSubtype.Class)))
        {
            var line = printed.Text;
            // CR 721.2: a station symbol starts a conditional block, including subsequent paragraphs.
            if (Regex.IsMatch(line, @"^(STATION \d|\d+\+ \|)")) break;
            if (printed.Section.Kind != CardText.SectionKind.None || printed.IsModal || !line.Contains(':')) continue;
            var frame = useFrames && line.EndsWith(" until end of turn.", StringComparison.Ordinal)
                ? CardText.Grammar.Engine.ReadLine<Majik.Core.Definitions.ActivatedAbilityDef>(line, entity, out _)
                : null;
            // Restricted timing, additional costs and calculated X may use the older self-pump reading.
            var ability = frame?.Bind(permanent, controller, line) ?? TryBuildSelfPump(line, entity.Name, permanent, controller);
            if (ability is not null) permanent.AddAbility(ability);
        }
    }

    // Route the multi-activation cohort with no authoritative factory to the definition reader.
    // CR 602.1, 702.1: a keyword activation counts even when its reminder text is omitted.
    internal static bool HasMultiplePrintedActivations(string text) =>
        CardText.OracleLines.Classify(text, false)
            .Count(l => l.Kind is CardText.LineKind.Activated or CardText.LineKind.Mana or CardText.LineKind.Loyalty
                || l.Keyword == "Channel")
            + Parsing.PrintedKeywordLines.Parse(text).Count(k => k.Name is
                "Equip" or "Crew" or "Saddle" or "Unearth" or "Level up" or "Outlast" or "Scavenge" or "Reconfigure"
                or "Ninjutsu" or "Commander ninjutsu" or "Transmute" or "Transfigure" or "Reinforce" or "Embalm"
                or "Eternalize" or "Encore" or "Aura swap" or "Fortify" or "Craft" or "Station" or "Specialize"
                || k.Name.EndsWith("cycling", StringComparison.OrdinalIgnoreCase)) >= 2;

    /// <summary>
    /// The self-pump ability of <paramref name="line"/>, or null when the line
    /// is not that shape. Its effect is the card definitions' "pump_self"
    /// (a layer 7c <c>DefinedEffect</c> on the resolving ability's source).
    /// Not marked rebind-safe, so a grant of a text-built card's abilities keeps
    /// reading every line of its text (<see cref="GrantedActivatedAbilities"/>).
    /// </summary>
    private static ActivatedAbility? TryBuildSelfPump(
        string line, string? selfName, Permanent bearer, Player controller)
    {
        var pump = SelfPumpRegex.Match(line);
        if (!pump.Success || !RefersToItself(pump.Groups["subject"].Value, selfName)) return null;
        if (!CurrentTypes.HasType(bearer, CardType.Creature)) return null;

        var costs = TryBuildCostList(pump.Groups["cost"].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        string? keyword = null;
        if (pump.Groups["keyword"].Success
            && !GrantableKeywords.TryGetValue(pump.Groups["keyword"].Value, out keyword))
        {
            return null; // a keyword this binder does not grant
        }

        var (power, powerPerX) = ReadPumpLeg(pump.Groups["p"].Value);
        var (toughness, toughnessPerX) = ReadPumpLeg(pump.Groups["t"].Value);
        var hasX = powerPerX != 0 || toughnessPerX != 0;
        var where = pump.Groups["x"];
        if (hasX != where.Success) return null;
        var rider = new Definitions.PumpSelfRider
        {
            Keyword = keyword,
            PowerPerX = powerPerX,
            ToughnessPerX = toughnessPerX,
        };
        if (hasX)
        {
            if (ReadSelfPumpX(where.Value, costs) is not { } x) return null;
            rider = rider with { X = x.Kind, Counted = x.Counted };
        }

        var effect = Definitions.CardDefRuntime.BuildPumpSelfEffect(
            new Definitions.PumpSelfEffectDef { Power = power, Toughness = toughness },
            bearer,
            rider);

        // CR 602.5b — "Activate only once each turn" and "no more than twice";
        // CR 602.5d — "Activate only as a sorcery".
        var limit = pump.Groups["limit"];
        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new[] { effect },
            sorcerySpeed: pump.Groups["sorcery"].Success)
        {
            OnceEachTurn = limit.Success,
            TimesEachTurn = limit.Value.Contains("twice", StringComparison.OrdinalIgnoreCase)
                ? static _ => 2
                : null,
        };
    }

    // "+2" is the number 2; "-X" is no number and one negative X.
    private static (int Number, int PerX) ReadPumpLeg(string leg) =>
        leg.EndsWith("X", StringComparison.OrdinalIgnoreCase)
            ? (0, leg[0] == '-' ? -1 : 1)
            : (int.Parse(leg, System.Globalization.CultureInfo.InvariantCulture), 0);

    // The phrases of "where X is …", or null for one not read here.
    private static (Definitions.PumpSelfX Kind, PermanentNoun? Counted)? ReadSelfPumpX(
        string phrase, List<ICost> costs)
    {
        Definitions.PumpSelfX? kind = phrase.ToLowerInvariant() switch
        {
            "its power" => Definitions.PumpSelfX.ItsPower,
            "its toughness" => Definitions.PumpSelfX.ItsToughness,
            "your life total" => Definitions.PumpSelfX.YourLife,
            "the number of cards in your hand" => Definitions.PumpSelfX.CardsInYourHand,
            "the number of creature cards in your graveyard" => Definitions.PumpSelfX.CreatureCardsInYourGraveyard,
            "the sacrificed creature's power" when costs.OfType<IRecordsSacrifice>().Any() =>
                Definitions.PumpSelfX.SacrificedCreaturesPower,
            _ => null,
        };
        if (kind is { } known) return (known, null);

        var controlled = ControlledCountRegex.Match(phrase);
        return controlled.Success && PermanentNoun.Parse(controlled.Groups["noun"].Value) is { } noun
            ? (Definitions.PumpSelfX.PermanentsYouControl, noun)
            : null;
    }

    // CR 201.5 / 201.5c — "this creature", the card's name, or the part before
    // the comma that a legendary card's text calls itself by.
    private static bool RefersToItself(string subject, string? selfName) =>
        subject.Equals("This creature", StringComparison.OrdinalIgnoreCase)
        || (selfName != null
            && (subject.Equals(selfName, StringComparison.Ordinal)
                || selfName.StartsWith(subject + ",", StringComparison.Ordinal)));

    /// <summary>
    /// Build a targeted pump: "{cost}: Target creature gets ±X/±Y until end of
    /// turn." (the pump-OTHER sibling of firebreathing). Re-homed so the BEARER is
    /// only the source / cost-payer; the <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>
    /// (CR 613.1f Layer 7c) registers against the CHOSEN target creature's own
    /// <see cref="Creature.ActiveEffects"/> — never the exiled imprinted card. The
    /// bearer need NOT be a creature (a non-creature bearer can still tap/pay to
    /// pump a chosen creature), so this does not gate on <see cref="Creature"/>
    /// the way self-pump does. Mirrors <see cref="BuildPinger"/>'s 1..1
    /// single-creature target request.
    /// </summary>
    private static ActivatedAbility? TryBuildPumpOther(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var p = int.Parse(match.Groups[2].Value);
        var t = int.Parse(match.Groups[3].Value);

        ActivatedAbility? ability = null;
        var pumpEffect = new Effect(
            $"Granted: target creature gets +{p}/+{t} until end of turn",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 613.1f Layer 7c — register against the CHOSEN target
                // creature's OWN effects service. A non-creature chosen target,
                // or one with no ActiveEffects (shape-only path), silently
                // no-ops — same posture as the self-pump rebuild. The bearer is
                // untouched; only the chosen creature is pumped.
                if (ability.ChosenTargets[0][0] is Permanent chosen && chosen.IsEffectivelyCreature())
                {
                    chosen.ActiveEffects?.Register(
                        PtEffects.PumpUntilEndOfTurn(chosen, p, t));
                }
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { pumpEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target creature"), BotIntent.Buff | BotIntent.CombatTrick),
            });

        return ability;
    }

    /// <summary>
    /// Build a controller-scoped MASS pump (anthem-grant): "{cost}: Other
    /// creatures you control get ±X/±Y until end of turn." (the non-targeted,
    /// board-wide sibling of <see cref="TryBuildPumpOther"/>). Re-homed so the
    /// BEARER is only the source / cost-payer; on resolution the effect reads the
    /// BEARER's CONTROLLER (CR 109.5 / 400.7 — "you" = the ability's controller),
    /// snapshots every OTHER creature that controller controls (CR 608.2), and
    /// registers a <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/> (CR 613.1f Layer 7c;
    /// CR 514.2 expiry) against each affected creature's OWN
    /// <see cref="Creature.ActiveEffects"/> — never the exiled imprinted card and
    /// never the bearer itself ("OTHER", CR 601.2c, excludes the re-homed source).
    /// The bearer need NOT be a creature (a non-creature bearer — e.g. an
    /// animated land — can still pay to pump the rest of the board), so this does
    /// not gate on <see cref="Creature"/> the way self-pump does. The affected set
    /// is read off the LIVE game when wired (<see cref="ResolutionContext.Game"/>),
    /// scoping by control (CR 110.2 — a creature you control may live in an
    /// opponent's battlefield zone); when no live game is wired (shape-only /
    /// granted-ability test path) it falls back to the bearer's controller's own
    /// battlefield zone. A creature with no <see cref="Creature.ActiveEffects"/>
    /// (shape-only path) silently no-ops — same posture as the self / targeted
    /// pump rebuilds. Mirrors RestlessPrairie's non-targeted anthem effect.
    /// </summary>
    private static ActivatedAbility? TryBuildMassPumpOther(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var p = int.Parse(match.Groups[2].Value);
        var t = int.Parse(match.Groups[3].Value);

        var pumpEffect = new Effect(
            $"Granted: other creatures you control get +{p}/+{t} until end of turn",
            (ResolutionContext rc) =>
            {
                // CR 109.5 / 400.7 — "you" = the ability's controller. Read the
                // BEARER's controller AT RESOLUTION (the re-homed scope), never
                // the exiled imprinted card's controller.
                var you = bearer.Controller ?? controller;

                // Snapshot the affected creatures first (CR 608.2) so any
                // same-step zone moves don't disturb the enumeration. When a live
                // game is wired, sweep every player's battlefield and scope by
                // CONTROL (CR 110.2 — a creature you control can sit in an
                // opponent's zone); else fall back to the controller's own
                // battlefield zone (shape-only / granted-ability test path).
                IEnumerable<Permanent> battlefield = rc.Game is { } game
                    ? game.AllPlayers.SelectMany(pl => pl.Zones.Battlefield.GetCards())
                        .Creatures()
                    : you.Zones.Battlefield.GetCards().Creatures();

                var affected = battlefield
                    .Where(c => ReferenceEquals(c.Controller, you))   // "you control"
                    .Where(c => !ReferenceEquals(c, bearer))          // "OTHER" (CR 601.2c)
                    .ToList();

                foreach (var creature in affected)
                {
                    // CR 613.1f Layer 7c — register against the affected
                    // creature's OWN effects service. A creature with no
                    // ActiveEffects (shape-only path) silently no-ops.
                    creature.ActiveEffects?.Register(
                        PtEffects.PumpUntilEndOfTurn(creature, p, t));
                }

                return ValueTask.CompletedTask;
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { pumpEffect });
    }

    /// <summary>
    /// Build a self-keyword grant: "{cost}: This creature gains &lt;keyword&gt;
    /// until end of turn." Like firebreathing this is a creature-only Layer-6
    /// effect (CR 613.1f) registered against the bearer's own
    /// <see cref="Creature.ActiveEffects"/>, so a non-creature bearer can't
    /// carry it soundly — returns null then (skip, don't emit broken). Only the
    /// closed <see cref="GrantableKeywords"/> set is reconstructed; an unknown or
    /// parameterised keyword is skipped (CR 613.1f — a granted ability must be
    /// modelled exactly).
    /// </summary>
    private static ActivatedAbility? TryBuildSelfKeywordGrant(
        Match match, Permanent bearer, Player controller)
    {
        if (!CurrentTypes.HasType(bearer, CardType.Creature)) return null;
        var creatureBearer = bearer;

        var rawKeyword = match.Groups[2].Value.Trim();
        if (!GrantableKeywords.TryGetValue(rawKeyword, out var keyword)) return null;

        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var grantEffect = new Effect(
            $"Granted: this creature gains {keyword} until end of turn",
            () =>
            {
                // CR 613.1f Layer 6 — register against the BEARER's own effects
                // service. null ActiveEffects (shape-only path) → the grant
                // silently no-ops, same posture as the self-pump rebuild.
                creatureBearer.ActiveEffects?.Register(
                    AbilityEffects.GrantUntilEndOfTurn(creatureBearer, keyword));
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { grantEffect });
    }

    /// <summary>
    /// Build a targeted keyword grant: "{cost}: (Another) target creature gains
    /// &lt;keyword&gt; until end of turn." (the grant-OTHER sibling of the
    /// self-keyword grant — Heliod, Sun-Crowned's "{1}{W}: Another target creature
    /// gains lifelink until end of turn."). Re-homed so the BEARER is only the
    /// source / cost-payer; the <see cref="AbilityEffects.GrantUntilEndOfTurn"/>
    /// (CR 613.1f Layer 6; CR 514.2 expiry) registers against the CHOSEN target
    /// creature's own <see cref="Creature.ActiveEffects"/> — never the exiled
    /// imprinted card and never the bearer. The bearer need NOT be a creature (a
    /// non-creature bearer can still pay to grant a keyword to a chosen creature),
    /// so this does not gate on <see cref="Creature"/> the way self-keyword-grant
    /// does. Only the closed <see cref="GrantableKeywords"/> set is reconstructed;
    /// an unknown or parameterised keyword is skipped (returns null). When the
    /// printed "Another" prefix is present, the chosen target is re-checked at
    /// resolve to exclude the bearer (CR 601.2c — "another" = different from the
    /// source). Mirrors <see cref="TryBuildPumpOther"/>'s 1..1 single-creature
    /// target request.
    /// </summary>
    private static ActivatedAbility? TryBuildKeywordGrantOther(
        Match match, Permanent bearer, Player controller)
    {
        var another = match.Groups[2].Success
            && match.Groups[2].Value.Trim().Length > 0;
        var rawKeyword = match.Groups[3].Value.Trim();
        if (!GrantableKeywords.TryGetValue(rawKeyword, out var keyword)) return null;

        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        ActivatedAbility? ability = null;
        var grantEffect = new Effect(
            $"Granted: target creature gains {keyword} until end of turn",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                if (ability.ChosenTargets[0][0] is not Permanent chosen || !chosen.IsEffectivelyCreature()) return;
                // CR 608.2b — target must still be a battlefield creature.
                if (chosen.Zone != ZoneType.Battlefield) return;
                // CR 601.2c — printed "Another" excludes the source at resolve.
                if (another && ReferenceEquals(chosen, bearer)) return;

                // CR 613.1f Layer 6 / CR 514.2 — register against the CHOSEN
                // target creature's OWN effects service. A target with no
                // ActiveEffects (shape-only path) silently no-ops — same posture
                // as the self-keyword-grant rebuild. The bearer is untouched;
                // only the chosen creature gains the keyword.
                chosen.ActiveEffects?.Register(
                    AbilityEffects.GrantUntilEndOfTurn(chosen, keyword));
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { grantEffect },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Target(another ? "another target creature" : "target creature"),
                    BotIntent.Buff),
            });

        return ability;
    }

    /// <summary>
    /// Build a self-counter ability: "{cost}: Put a/N +1/+1 counter(s) on this
    /// creature." Re-homed so the counter is placed on the BEARER's own
    /// <see cref="Creature.Counters"/> (CR 122.1 / 613.1f) — never on the exiled
    /// imprinted card. A creature-only shape (a +1/+1 counter on a non-creature
    /// is meaningless here), so a non-creature bearer returns null (skip). This
    /// shape is doubly synergistic with Agatha's Soul Cauldron: the bearer it
    /// grows is, by definition, a creature you control with a +1/+1 counter, so
    /// staying in the grant's scope (CR 611.2c) is reinforced.
    /// </summary>
    private static ActivatedAbility? TryBuildSelfCounter(
        Match match, Permanent bearer, Player controller)
    {
        if (!CurrentTypes.HasType(bearer, CardType.Creature)) return null;
        var creatureBearer = bearer;

        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        // Group 2 is the explicit count ("Put 2 +1/+1 counters …"); absent for
        // the "Put a +1/+1 counter …" / "Put one …" forms ⇒ a single counter.
        var count = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1;

        var counterEffect = new Effect(
            $"Granted: put {count} +1/+1 counter(s) on this creature",
            () =>
            {
                // CR 122.1 / 613.1f — place the counter directly on the BEARER's
                // own counter collection. No effects-service dependency: a +1/+1
                // counter is a persistent characteristic-defining object on the
                // permanent, not an until-end-of-turn registration.
                CountersService.Add(creatureBearer,
                    Counters.CounterType.PlusOnePlusOne, count);
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { counterEffect });
    }

    /// <summary>
    /// Build a targeted-counter ability: "{cost}: Put a/N +1/+1 counter(s) on
    /// target creature." (the to-TARGET counterpart of
    /// <see cref="TryBuildSelfCounter"/>). Re-homed so the BEARER is only the
    /// source / cost-payer; the +1/+1 counter(s) land on the CHOSEN target
    /// creature's own <see cref="Majik.Core.Counters.CounterCollection"/>
    /// (CR 122.1 / 613.1f) — never the exiled imprinted card and never the
    /// bearer. The bearer need NOT be a creature (a non-creature bearer can still
    /// tap/pay to grow a chosen creature), so this does not gate on
    /// <see cref="Creature"/> the way self-counter does. Mirrors
    /// <see cref="TryBuildPumpOther"/>'s 1..1 single-creature target request and
    /// resolve-time chosen-target read.
    /// </summary>
    private static ActivatedAbility? TryBuildCounterOther(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        // Group 2 is the explicit count ("Put 2 +1/+1 counters …"); absent for
        // the "Put a +1/+1 counter …" / "Put one …" forms ⇒ a single counter.
        var count = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1;

        ActivatedAbility? ability = null;
        var counterEffect = new Effect(
            $"Granted: put {count} +1/+1 counter(s) on target creature",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                if (ability.ChosenTargets[0][0] is not Permanent chosen || !chosen.IsEffectivelyCreature()) return;
                // CR 608.2b — target must still be a battlefield creature.
                if (chosen.Zone != ZoneType.Battlefield) return;

                // CR 122.1 / 613.1f — place the counter(s) directly on the CHOSEN
                // target creature's OWN counter collection. The bearer is
                // untouched; only the chosen creature is grown.
                CountersService.Add(chosen, Counters.CounterType.PlusOnePlusOne, count);
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { counterEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target creature"), BotIntent.Buff),
            });

        return ability;
    }

    /// <summary>
    /// Build a regenerate-self ability: "{cost}: Regenerate this creature."
    /// Re-homed so the regeneration shield is created on the BEARER's own
    /// <see cref="Permanent.AddRegenerationShield"/> (CR 701.18 / 701.15a) — the
    /// next destroy of the BEARER this turn is replaced (tap, remove from combat,
    /// heal damage), never the exiled imprinted card. This is the SAME shield
    /// primitive the Mortivore / Lotleth Troll / River Boa factories use. Sound
    /// to re-home onto ANY permanent bearer (the shield is a
    /// <see cref="Permanent"/>-level replacement, not creature-only), so unlike
    /// the pump / keyword / counter shapes this one does not gate on
    /// <see cref="Creature"/>.
    /// </summary>
    private static ActivatedAbility? TryBuildRegenerateSelf(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var regenerateEffect = new Effect(
            "Granted: regenerate this creature (CR 701.18)",
            // CR 701.15a — create a regeneration shield on the BEARER. No
            // effects-service dependency: the shield is a self-contained
            // replacement counter on the permanent.
            () => bearer.AddRegenerationShield());

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { regenerateEffect });
    }

    /// <summary>
    /// Build a draw-a-card ability: "{cost}: Draw a/N card(s)." Re-homed so the
    /// draw is for the BEARER's CONTROLLER's own library/hand
    /// (<see cref="Fx.DrawCards"/>, CR 121.1 / 613.1f) — never the exiled
    /// imprinted card. This is the soundest non-mana re-home of all: a draw has
    /// no "this creature" / source reference at all, so re-homing is a clean
    /// controller-scoped operation. Does NOT gate on <see cref="Creature"/> — a
    /// draw is sound on any permanent bearer (the controller draws, not the
    /// permanent). The count is "a"/"one" ⇒ 1, a spelled-out "two"/"three", or a
    /// bare digit; an unrecognised count word is skipped (returns null).
    /// </summary>
    private static ActivatedAbility? TryBuildDrawCards(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var countToken = match.Groups[2].Value.Trim();
        int count;
        if (!DrawCountWords.TryGetValue(countToken, out count)
            && !int.TryParse(countToken, out count))
        {
            return null; // unrecognised count — skip as unsound
        }
        if (count <= 0) return null;

        var drawEffect = Effect.WithContext(
            $"Granted: draw {count} card(s)",
            // CR 121.1 / 613.1f — the controller of the ability as it resolves
            // draws from their own library (CR 109.5, 603.3a).
            rc => Fx.DrawCards(rc.YouOf(controller), count));

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { drawEffect });
    }

    /// <summary>
    /// Build a target-player-draw ability: "{cost}: Target player draws a/N
    /// card(s)." (Endbringer's "{C}, {T}: Target player draws a card."; Reckoner
    /// Bankbuster's charge-counter draw.) The TARGETED-player sibling of
    /// <see cref="TryBuildDrawCards"/>: a CHOSEN player draws rather than the
    /// controller. Re-homed so the BEARER is ONLY the source / cost-payer (its own
    /// {T}/mana cost); the draw resolves on the CHOSEN player (read off
    /// <see cref="ActivatedAbility.ChosenTargets"/>) via <see cref="Fx.DrawCards"/>
    /// — the chosen player draws from THEIR OWN library (CR 121 / 613.1f), never
    /// the exiled imprinted card. Does NOT gate on <see cref="Creature"/> (a draw
    /// is sound on any permanent bearer). Mirrors <see cref="BuildPinger"/>'s 1..1
    /// "target player" request. The count is "a"/"one" ⇒ 1, a spelled-out
    /// "two"/"three", or a bare digit; an unrecognised count word is skipped
    /// (returns null).
    /// </summary>
    private static ActivatedAbility? TryBuildTargetPlayerDraw(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var countToken = match.Groups[2].Value.Trim();
        int count;
        if (!DrawCountWords.TryGetValue(countToken, out count)
            && !int.TryParse(countToken, out count))
        {
            return null; // unrecognised count — skip as unsound
        }
        if (count <= 0) return null;

        ActivatedAbility? ability = null;
        var drawEffect = new Effect(
            $"Granted: target player draws {count} card(s)",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 121 / 613.1f — the CHOSEN player draws from THEIR OWN
                // library. No source-card reference, so re-homing is trivially
                // sound. A non-player chosen target (shape-only path) no-ops.
                if (ability.ChosenTargets[0][0] is Player chosen)
                {
                    Fx.DrawCards(chosen, count);
                }
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { drawEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target player"), BotIntent.Draw),
            });

        return ability;
    }

    /// <summary>
    /// Build a gain-life ability: "{cost}: You gain N life." Re-homed so the
    /// life is gained by the BEARER's CONTROLLER (<see cref="Fx.GainLife"/>,
    /// CR 119.3 / 613.1f) — never the exiled imprinted card. Like draw, this has
    /// no "this creature" / source reference, so re-homing is a clean
    /// controller-scoped operation; it does NOT gate on <see cref="Creature"/> (a
    /// lifegain is sound on any permanent bearer — the controller gains the life,
    /// not the permanent). The count is "a"/"one" ⇒ 1, a spelled-out
    /// "two"/"three", or a bare digit; an unrecognised count word is skipped
    /// (returns null).
    /// </summary>
    private static ActivatedAbility? TryBuildGainLife(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var countToken = match.Groups[2].Value.Trim();
        int amount;
        if (!LifeCountWords.TryGetValue(countToken, out amount)
            && !int.TryParse(countToken, out amount))
        {
            return null; // unrecognised count — skip as unsound
        }
        if (amount <= 0) return null;

        var gainEffect = Effect.WithContext(
            $"Granted: you gain {amount} life",
            // CR 119.3 / 613.1f — the controller of the ability as it resolves
            // gains life (CR 109.5, 603.3a).
            rc => Fx.GainLife(rc.YouOf(controller), amount));

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { gainEffect });
    }

    /// <summary>
    /// Build an each-opponent drain ability: "{cost}: Each opponent loses N life."
    /// (CR 119.3 / 109.5.) A controller-scoped GROUP effect (CR 608.2) — no target
    /// slot. Re-homed so the OPPONENT set is read off the BEARER's CONTROLLER at
    /// resolution (CR 109.5 / 400.7 — "opponent" is relative to the ability's
    /// controller), never the exiled imprinted card; the drain has NO "this
    /// creature" / source reference at all, so re-homing is a clean
    /// controller-scoped operation — as sound as gain-life / draw, routed through
    /// the SAME <see cref="Fx.LoseLife"/> primitive the declarative
    /// <c>lose_life_each_opponent</c> verb uses
    /// (<c>CardDefRuntime.BuildLoseLifeEachOpponentEffect</c>). Does NOT gate on
    /// <see cref="Creature"/> (a drain is sound on any permanent bearer — the
    /// controller's opponents lose life, not the permanent). The opponent set is
    /// resolved LIVE off <see cref="ResolutionContext.Game"/> at resolution (a
    /// control change carries the ability, CR 109.5); the controller is read off
    /// <see cref="ResolutionContext.Controller"/> when present, else the captured
    /// <paramref name="controller"/> (the legacy sync path). The count is "a"/"one"
    /// ⇒ 1, a spelled-out "two"/"three" (reusing <see cref="LifeCountWords"/>), or
    /// a bare digit; an unrecognised count word is skipped (returns null).
    /// </summary>
    private static ActivatedAbility? TryBuildLoseLifeEachOpponent(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var countToken = match.Groups[2].Value.Trim();
        int amount;
        if (!LifeCountWords.TryGetValue(countToken, out amount)
            && !int.TryParse(countToken, out amount))
        {
            return null; // unrecognised count — skip as unsound
        }
        if (amount <= 0) return null;

        var drainEffect = new Effect(
            $"Granted: each opponent loses {amount} life",
            (ResolutionContext rc) =>
            {
                // CR 109.5 / 400.7 — "opponent" is relative to the ability's
                // controller. Read the BEARER's controller AT RESOLUTION (the
                // re-homed scope), never the exiled imprinted card's controller.
                var you = rc.Controller ?? bearer.Controller ?? controller;
                if (you == null || rc.Game == null) return ValueTask.CompletedTask;

                // The opponent set is resolved LIVE off the game (CR 109.5 — a
                // control change carries the ability), exactly the way the
                // declarative lose_life_each_opponent verb enumerates it. Each
                // drain routes through the shared Fx.LoseLife primitive.
                foreach (var player in ApnapOrdering.PlayersThisTurn(rc.Game.AllPlayers))
                {
                    if (ReferenceEquals(player, you)) continue;
                    Fx.LoseLife(player, amount);
                }

                return ValueTask.CompletedTask;
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { drainEffect });
    }

    /// <summary>
    /// Build a scry-self ability: "{cost}: Scry N." (CR 701.20.) Re-homed so the
    /// scry is over the BEARER's CONTROLLER's own library (<see cref="Fx.Scry"/>
    /// / <see cref="Majik.Core.Keywords.ScryAction"/>, CR 613.1f) — never the
    /// exiled imprinted card. Like draw / gain-life this has no "this creature" /
    /// source reference, so re-homing is a clean controller-scoped operation; it
    /// does NOT gate on <see cref="Creature"/> (a scry is sound on any permanent
    /// bearer — the controller scries, not the permanent). The agent's scry
    /// decision is read off the live <see cref="ResolutionContext"/> via the
    /// async-bodied <see cref="Effect"/> ctor (exactly the declarative scry_self
    /// verb in <c>CardDefRuntime.BuildScrySelfEffect</c> and the
    /// <c>OracleTriggeredAbilityBinder</c>'s "Scry N" rider) — with the
    /// no-agent fallback sending every peeked card to the bottom. The count is
    /// "a"/"one" ⇒ 1, a spelled-out "two"/"three", or a bare digit; an
    /// unrecognised count word is skipped (returns null).
    /// </summary>
    private static ActivatedAbility? TryBuildScrySelf(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var countToken = match.Groups[2].Value.Trim();
        int count;
        if (!ScryCountWords.TryGetValue(countToken, out count)
            && !int.TryParse(countToken, out count))
        {
            return null; // unrecognised count — skip as unsound
        }
        if (count <= 0) return null;

        var scryEffect = new Effect(
            $"Granted: scry {count}",
            async ctx =>
            {
                // CR 701.20 / 613.1f — peek the top N of the library of the
                // controller of the ability as it resolves (CR 109.5, 603.3a).
                var you = ctx.YouOf(controller);
                var peeked = Majik.Core.Keywords.ScryAction.Peek(you, count);
                if (Majik.Core.Keywords.ScryAction.NothingToSee(you, count, peeked)) return;

                // Prompt the live agent off the resolution context; fall back to
                // the registry, then to the deterministic all-to-bottom default
                // (the SAME posture as the declarative scry_self verb).
                var decisions = ctx.DecisionsOf(you);
                Majik.Core.Keywords.ScryAction.ScryDecision decision;
                if (decisions != null)
                {
                    decision = await Majik.Core.Decisions.EffectQuestions.ScryAsync(decisions, you, ctx.Game, peeked, ctx.Ct)
                        .ConfigureAwait(false);
                }
                else
                {
                    decision = new Majik.Core.Keywords.ScryAction.ScryDecision(
                        ToBottom: peeked.ToList(),
                        TopOrder: Array.Empty<ICard>());
                }
                Fx.Scry(you, count, decision);
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { scryEffect });
    }

    /// <summary>
    /// Build a self-surveil ability: "{cost}: Surveil N." (CR 701.42.) Re-homed so
    /// the BEARER's CONTROLLER surveils their own library — never the exiled
    /// imprinted card. Does NOT gate on <see cref="Creature"/> (surveil is sound on
    /// any permanent bearer — the controller surveils, not the permanent). Uses the
    /// ResolutionContext-aware effect body so the live agent is read off
    /// <see cref="ResolutionContext.Agent"/> (falling back to
    /// <see cref="AgentRegistry"/>, then the all-to-graveyard default) — the EXACT
    /// agent-consultation posture of the declarative <c>surveil_self</c> verb
    /// (<see cref="Definitions.SurveilSelfEffectDef"/> /
    /// <c>CardDefRuntime.BuildSurveilSelfEffect</c>). The controller is read off
    /// <see cref="ResolutionContext.Controller"/> when the ability resolves through
    /// the live path, else the captured <paramref name="controller"/> (the legacy
    /// sync path). N is always a digit on real surveil text. A non-positive N is
    /// skipped (returns null).
    /// </summary>
    private static ActivatedAbility? TryBuildSurveilSelf(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var amount = int.Parse(match.Groups[2].Value);
        if (amount <= 0) return null;

        var surveilEffect = new Effect(
            $"Granted: surveil {amount}",
            async (ResolutionContext rc) =>
            {
                // CR 701.42 / 613.1f — the BEARER's controller surveils their own
                // library. Read the controller off the live context, else the
                // captured controller (legacy sync path).
                var surveiller = rc.Controller ?? controller;

                var peeked = Keywords.SurveilAction.Peek(surveiller, amount);
                if (Keywords.SurveilAction.NothingToSee(surveiller, amount, peeked)) return;

                // Prompt the live agent off the resolution context; fall back to
                // the registry, then the all-to-graveyard default — the SAME
                // posture as CardDefRuntime.BuildSurveilSelfEffect.
                var decisions = rc.DecisionsOf(surveiller);
                Keywords.SurveilAction.SurveilDecision decision;
                if (decisions != null)
                {
                    decision = await Majik.Core.Decisions.EffectQuestions.SurveilAsync(decisions, surveiller, rc.Game, peeked, rc.Ct)
                        .ConfigureAwait(false);
                }
                else
                {
                    decision = new Keywords.SurveilAction.SurveilDecision(
                        ToGraveyard: peeked.ToList(),
                        TopOrder: Array.Empty<Cards.ICard>());
                }
                Keywords.SurveilAction.Apply(surveiller, amount, decision);
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { surveilEffect });
    }

    /// <summary>
    /// Build a self-mill ability: "{cost}: Mill N." (CR 701.13.) Re-homed so the
    /// BEARER's CONTROLLER mills their own library — never the exiled imprinted
    /// card. Does NOT gate on <see cref="Creature"/> (mill is sound on any
    /// permanent bearer — the controller mills, not the permanent). Unlike surveil
    /// it needs no agent decision (the cards move unconditionally), so the body
    /// reads only the controller (off <see cref="ResolutionContext.Controller"/> on
    /// the live path, else the captured <paramref name="controller"/>) and routes
    /// through <see cref="Fx.Mill"/>. The count is "a"/"one" ⇒ 1, a spelled-out
    /// "two"/"three", or a bare digit; an unrecognised count is skipped (returns
    /// null).
    /// </summary>
    private static ActivatedAbility? TryBuildMillSelf(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var countToken = match.Groups[2].Value.Trim();
        int count;
        if (!MillCountWords.TryGetValue(countToken, out count)
            && !int.TryParse(countToken, out count))
        {
            return null; // unrecognised count — skip as unsound
        }
        if (count <= 0) return null;

        var millEffect = new Effect(
            $"Granted: mill {count} card(s)",
            (ResolutionContext rc) =>
            {
                // CR 701.13 / 613.1f — the BEARER's controller mills their own
                // library. No agent decision, no source-card reference.
                Fx.Mill(rc.Controller ?? controller, count);
                return ValueTask.CompletedTask;
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { millEffect });
    }

    /// <summary>
    /// Build a search-library-onto-battlefield ability:
    /// "{cost}: Search your library for a/an &lt;Equipment|land&gt; card, put it
    /// onto the battlefield, then shuffle." (CR 701.19a search / CR 701.20a
    /// shuffle.) The tutor-onto-battlefield sibling of the search-to-hand shape.
    /// Re-homed so the BEARER's CONTROLLER searches THEIR own library (CR 109.5 /
    /// 400.7 — "your" = the ability's controller), the chosen card enters the
    /// controller's battlefield, and the controller's library is shuffled — never
    /// the exiled imprinted card. There is no "this creature" / source reference
    /// at all, so the re-home is a clean controller-scoped tutor (same soundness
    /// class as the draw / mill / surveil controller-scoped shapes); it does NOT
    /// gate on <see cref="Creature"/> (any permanent bearer can pay to tutor).
    /// <para>The ResolutionContext-aware effect body reads the controller off
    /// <see cref="ResolutionContext.Controller"/> on the live path (else the
    /// captured <paramref name="controller"/> on the legacy sync path), gathers the
    /// controller's library cards matching the open card-type predicate, consults
    /// the live agent off <see cref="ResolutionContext.Agent"/> (falling back to
    /// <see cref="AgentRegistry"/>, then the deterministic first-eligible default —
    /// the SAME posture as Knight of the Reliquary / Stoneforge Mystic), moves the
    /// pick Library → Battlefield (through the controller's registered
    /// <see cref="Majik.Core.Services.ZoneService"/> when one exists, so ETB
    /// triggers + replacements on the tutored permanent fire per CR 603.6a / 614;
    /// raw zone fallback otherwise), then shuffles once via
    /// <see cref="LibraryShuffle.ShuffleLibrary"/> (CR 701.20a — even when zero
    /// cards were found, the search still happened). The printed "reveal" signal is
    /// the same v1 gap as every tutor factory.</para>
    /// <paramref name="cardForm"/> is the open card-type word ("Equipment" |
    /// "land"), mapped to a source-independent membership predicate (Artifact —
    /// Equipment subtype, CR 301.5d / Land type, CR 305).
    /// </summary>
    private static ActivatedAbility? TryBuildSearchToBattlefield(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var cardForm = match.Groups[2].Value.Trim().ToLowerInvariant();
        Func<ICard, bool> predicate = cardForm switch
        {
            "equipment" => c => CurrentTypes.HasSubtype(c, CardSubtype.Equipment),
            // CR 305 land + CR 205.4 Basic supertype — a "basic land card" is a
            // land that ALSO carries the Basic supertype (a nonbasic land such
            // as a shock/fetch is excluded). An unambiguous, source-independent
            // predicate, so the candidate filter reconstructs soundly.
            "basic land" => c => CurrentTypes.HasType(c, CardType.Land) && c.HasSupertype(CardSupertype.Basic),
            "land" => c => CurrentTypes.HasType(c, CardType.Land),
            _ => null!,
        };
        if (predicate == null) return null; // unrecognised form — skip as unsound

        var searchEffect = new Effect(
            $"Granted: search your library for a {cardForm} card -> battlefield, then shuffle",
            async (ResolutionContext rc) =>
            {
                // CR 109.5 / 400.7 — "your library" = the ability's controller's
                // library; read the live controller off the resolution context,
                // else the captured controller (legacy sync path).
                var searcher = rc.Controller ?? controller;

                // CR 701.19a — search for a matching card. A "may"/decline + a
                // fail-to-find are both legal; the deterministic fallback simply
                // takes the first eligible card when no agent is registered.
                var candidates = searcher.Zones.Library.GetCards()
                    .Where(predicate)
                    .ToList();

                ICard? pick = null;
                if (candidates.Count > 0)
                {
                    var decisions = rc.DecisionsOf(searcher);
                    pick = decisions != null
                        ? await Majik.Core.Decisions.EffectQuestions.SearchLibraryAsync(
                                decisions, searcher, rc.Game, candidates,
                                cardForm + " card to put onto the battlefield", rc.Ct)
                            .ConfigureAwait(false)
                        : candidates[0];
                }

                if (pick != null)
                {
                    // CR 603.6a / 614 — Library → Battlefield through the
                    // controller's ZoneService when one is registered, so ETB
                    // triggers + replacements on the tutored permanent fire; raw
                    // zone fallback otherwise (shape-only / unwired path).
                    var zones = Majik.Core.Services.ZoneServiceRegistry.Get(searcher);
                    if (zones != null)
                    {
                        await zones.MoveCardToAsync(
                                pick, ZoneType.Battlefield, rc, controller: searcher)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        searcher.Zones.Library.RemoveCard(pick);
                        searcher.Zones.Battlefield.AddCard(pick);
                        if (pick is Permanent perm) perm.SetController(searcher);
                    }
                }

                // CR 701.20a — one shuffle after the search resolves, whether or
                // not a card was found.
                LibraryShuffle.ShuffleLibrary(searcher, "granted-search-to-battlefield");
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { searchEffect });
    }

    /// <summary>
    /// Build a target-player-mill ability: "{cost}: Target player mills N."
    /// (CR 701.13.) The TARGETED-player sibling of <see cref="TryBuildMillSelf"/>:
    /// a CHOSEN player mills rather than the controller. Re-homed so the BEARER is
    /// ONLY the source / cost-payer; the mill resolves on the CHOSEN player (read
    /// off <see cref="ActivatedAbility.ChosenTargets"/>) via <see cref="Fx.Mill"/>
    /// — the chosen player mills from THEIR OWN library, never the exiled imprinted
    /// card. Does NOT gate on <see cref="Creature"/>. Mirrors
    /// <see cref="BuildPinger"/>'s 1..1 "target player" request. The count is
    /// "a"/"one" ⇒ 1, a spelled-out "two"/"three", or a bare digit; an
    /// unrecognised count is skipped (returns null).
    /// </summary>
    private static ActivatedAbility? TryBuildTargetPlayerMill(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var countToken = match.Groups[2].Value.Trim();
        int count;
        if (!MillCountWords.TryGetValue(countToken, out count)
            && !int.TryParse(countToken, out count))
        {
            return null; // unrecognised count — skip as unsound
        }
        if (count <= 0) return null;

        ActivatedAbility? ability = null;
        var millEffect = new Effect(
            $"Granted: target player mills {count} card(s)",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 701.13 / 613.1f — the CHOSEN player mills their OWN library.
                // A non-player chosen target (shape-only path) no-ops.
                if (ability.ChosenTargets[0][0] is Player chosen)
                {
                    Fx.Mill(chosen, count);
                }
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { millEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target player"), BotIntent.None),
            });

        return ability;
    }

    /// <summary>
    /// Build a graveyard-return-self ability: "{cost}: Return this card from your
    /// graveyard to your hand." (CR 113.6 / 701.20.) Re-homed so the rebuilt
    /// effect returns the BEARER (<see cref="ResolutionContext.Source"/> on the
    /// live ability path, else the captured bearer) from ITS owner's graveyard to
    /// ITS owner's hand via <see cref="Fx.ReturnFromGraveyardToHand"/> — never the
    /// exiled imprinted card. A "still in its owner's graveyard" zone guard
    /// (CR 113.6 — printed source zone is the graveyard) makes the ability a clean
    /// no-op when the bearer is anywhere else, which is exactly the Cauldron case
    /// (the bearer is on the battlefield). Does NOT gate on <see cref="Creature"/>
    /// — any permanent can carry a "return this card from your graveyard" ability.
    /// </summary>
    private static ActivatedAbility? TryBuildGraveyardReturnSelf(
        Match match, Permanent bearer, Player controller)
    {
        var costs = TryBuildCostList(match.Groups[1].Value, bearer, controller);
        if (costs == null) return null; // unsound cost token — skip

        var returnEffect = new Effect(
            "Granted: return this card from your graveyard to your hand (CR 701.20)",
            (ResolutionContext rc) =>
            {
                // CR 113.7 — the subject is the re-homed bearer (rc.Source on the
                // live ability path, else the captured bearer).
                var subject = (rc.Source as Permanent) ?? bearer;

                // CR 113.6 / 608.2b — the printed source zone is the graveyard;
                // a subject anywhere else (a battlefield bearer) cleanly no-ops.
                if (subject.Zone != ZoneType.Graveyard) return ValueTask.CompletedTask;
                if (subject.Owner is null) return ValueTask.CompletedTask;

                Fx.ReturnFromGraveyardToHand(subject);
                return ValueTask.CompletedTask;
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { returnEffect });
    }

    /// <summary>
    /// Build a pinger: "deals N damage to &lt;target form&gt;", re-homed so the
    /// SOURCE is the bearer. Resolution funnels through
    /// <see cref="Fx.DealDamageAny"/>; the cost (mana/tap/sacrifice) already
    /// taps/sacrifices the bearer.
    /// </summary>
    private static ActivatedAbility BuildPinger(
        List<ICost> costs,
        int amount,
        string targetForm,
        Permanent bearer,
        Player controller)
    {
        ActivatedAbility? ability = null;
        var damageEffect = new Effect(
            $"Granted: this creature deals {amount} damage to {targetForm}",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                var target = ability.ChosenTargets[0][0];
                // CR 119 / 306.7 — Player / Creature / Planeswalker funnel.
                // The bearer is the damage source (it dealt the damage).
                Fx.DealDamageAny(target, amount, bearer);
            });

        var (description, intent) = targetForm.ToLowerInvariant() switch
        {
            "target creature" => ("target creature", BotIntent.Removal),
            "target player" => ("target player", BotIntent.None),
            _ => ("any target", BotIntent.Burn),
        };

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { damageEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target(description), intent),
            });

        return ability;
    }

    /// <summary>
    /// Build a same-name-spillover pinger: "{cost}: This creature deals N damage
    /// to target creature and each other creature with the same name as that
    /// creature." (Izzet Staticaster, CR 109.2 / 707.2.) Re-homed so the SOURCE is
    /// the bearer (the cost taps it). The chosen target creature takes N damage,
    /// then EACH OTHER creature on ANY battlefield whose EFFECTIVE name
    /// (<see cref="Permanent.GetEffectiveName"/> — CR 707.2, so a copy of the
    /// target counts) equals the chosen target's effective name also takes N. The
    /// same-name set is read off the LIVE game (<see cref="ResolutionContext.Game"/>)
    /// at resolution, never the exiled imprinted card — re-homing is sound because
    /// the sweep depends only on the chosen target's name + the current board, with
    /// no reference to the source card's identity. The bearer is the damage source
    /// (<see cref="ResolutionContext.Source"/> when resolved through the ability
    /// path, else the captured bearer). When no live game is wired (shape-only
    /// path) only the chosen target takes damage — the same posture as the
    /// IzzetStaticasterFactory single-arg overload.
    /// </summary>
    private static ActivatedAbility BuildSameNameSpilloverPinger(
        List<ICost> costs,
        int amount,
        Permanent bearer,
        Player controller)
    {
        ActivatedAbility? ability = null;
        var damageEffect = new Effect(
            $"Granted: this creature deals {amount} damage to target creature and each other creature with the same name",
            (ResolutionContext rc) =>
            {
                if (ability == null) return ValueTask.CompletedTask;
                if (ability.ChosenTargets.Count == 0) return ValueTask.CompletedTask;
                if (ability.ChosenTargets[0].Count == 0) return ValueTask.CompletedTask;

                if (ability.ChosenTargets[0][0] is not Permanent target || !target.IsEffectivelyCreature())
                    return ValueTask.CompletedTask;

                // CR 113.7 — the damage source is the re-homed bearer
                // (rc.Source on the live ability path, else the captured bearer).
                var source = rc.Source ?? bearer;

                // Primary target takes the ping (CR 119 / 306.7).
                Fx.DealDamageAny(target, amount, source);

                // CR 109.2 / 707.2 — "each other creature with the same name":
                // sweep every battlefield off the live game and ping any creature
                // (other than the primary target) whose EFFECTIVE name matches.
                // No live game (shape-only path) → only the primary target is hit.
                if (rc.Game is null) return ValueTask.CompletedTask;

                foreach (var player in ApnapOrdering.PlayersThisTurn(rc.Game.AllPlayers))
                {
                    foreach (var card in player.Zones.Battlefield.GetCards())
                    {
                        if (card is not Permanent other || !other.IsEffectivelyCreature()) continue;
                        if (ReferenceEquals(other, target)) continue;
                        if (!Majik.Core.Cards.CardNames.Shared(target, other)) continue;
                        Fx.DealDamageAny(other, amount, source);
                    }
                }

                return ValueTask.CompletedTask;
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { damageEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target creature"), BotIntent.Removal),
            });

        return ability;
    }

    /// <summary>
    /// Build a POWER-pinger: "deals damage equal to its power to &lt;target
    /// form&gt;", re-homed so the SOURCE is the bearer. The damage amount is read
    /// off the BEARER's <see cref="Permanent.GetEffectivePower"/> AT RESOLUTION
    /// (CR 608.2h — the amount is determined as the ability resolves), so a
    /// pumped / animated / counter-grown bearer scales the damage with ITS own
    /// power — never the exiled imprinted card's printed power. This is the exact
    /// case that motivated the re-sourceable representation (Spikeshot Goblin):
    /// a "deal damage equal to its power" closure MUST read the bearer. A
    /// non-positive (0 or floored) power deals no damage. Creature-only — only a
    /// creature has a power to read, so a non-creature bearer returns the ability
    /// unguarded but its <see cref="Permanent.GetEffectivePower"/> is 0 (no
    /// damage); we still emit it because an animated-land bearer DOES have a
    /// power. Resolution funnels through <see cref="Fx.DealDamageAny"/>; the cost
    /// (mana/tap) already taps the bearer.
    /// </summary>
    private static ActivatedAbility BuildPowerPinger(
        List<ICost> costs,
        string targetForm,
        Permanent bearer,
        Player controller)
    {
        ActivatedAbility? ability = null;
        var damageEffect = Effect.WithContext(
            $"Granted: this creature deals damage equal to its power to {targetForm}",
            rc =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 608.2h — read the BEARER's power AT RESOLUTION (the
                // re-homed source), never the exiled imprinted card's. 0 (or
                // floored) power deals no damage.
                var amount = rc.SourceView(bearer).Power;
                if (amount <= 0) return;

                var target = ability.ChosenTargets[0][0];
                // CR 119 / 306.7 — Player / Creature / Planeswalker funnel.
                // The bearer is the damage source (it dealt the damage).
                Fx.DealDamageAny(target, amount, bearer);
            });

        var (description, intent) = targetForm.ToLowerInvariant() switch
        {
            "target creature" => ("target creature", BotIntent.Removal),
            "target player" => ("target player", BotIntent.None),
            _ => ("any target", BotIntent.Burn),
        };

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { damageEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target(description), intent),
            });

        return ability;
    }

    /// <summary>
    /// Build a fight ability: "{cost}: This creature fights target creature."
    /// Re-homed so the SOURCE of the fight is the bearer (CR 701.12) — the bearer
    /// deals its power to, and takes the power of, the chosen creature; the exiled
    /// imprinted card never participates. A fight is creature-only (only a
    /// creature can fight), so a non-creature bearer returns null (skip, don't
    /// emit broken). Resolution funnels through <see cref="Fx.Fight"/>; the cost
    /// (mana/tap) already taps the bearer. Mirrors <see cref="BuildPinger"/>'s
    /// 1..1 single-creature target request.
    /// </summary>
    private static ActivatedAbility? BuildFight(
        List<ICost> costs,
        Permanent bearer,
        Player controller)
    {
        if (!CurrentTypes.HasType(bearer, CardType.Creature)) return null;
        var creatureBearer = bearer;

        ActivatedAbility? ability = null;
        var fightEffect = new Effect(
            "Granted: this creature fights target creature",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 701.12 — the BEARER is the fight source (it both deals and
                // takes the fight damage). A non-creature chosen target no-ops.
                var target = ability.ChosenTargets[0][0] is Permanent chosen && chosen.IsEffectivelyCreature() ? chosen : null;
                Fx.Fight(creatureBearer, target);
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { fightEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target creature"), BotIntent.Removal),
            });

        return ability;
    }

    /// <summary>
    /// Build a token-copy-of-target ability:
    /// "{cost}: Create a token that's a copy of (another) target nonlegendary
    /// creature you control, except it has haste. Sacrifice it at the beginning of
    /// the next end step." (CR 707.2 / 702.10 / 603.7 / 701.16.) Kiki-Jiki, Mirror
    /// Breaker / Reflection of Kiki-Jiki's shape. Re-homed so the BEARER is ONLY
    /// the source / cost-payer: the token copies the CHOSEN target (read off the
    /// resolving <see cref="ResolutionContext"/>) and enters under the BEARER's
    /// CONTROLLER (read off the live <see cref="ResolutionContext.Source"/> /
    /// <see cref="ResolutionContext.Controller"/>, falling back to the captured
    /// bearer/controller on the legacy synchronous path) — never the exiled
    /// imprinted card. The printed restrictions are re-checked at RESOLVE
    /// (CR 608.2b): the chosen target must still be a battlefield, nonlegendary
    /// creature the live controller controls, and — when the printed
    /// <paramref name="requireAnother"/> "another" rider is present (CR 601.2c) —
    /// must not be the bearer itself. The token gains haste (CR 702.10 / "except it
    /// has haste") and clears summoning sickness (CR 702.10b); the spawn schedules
    /// a one-shot end-step sacrifice (CR 603.7 / 701.16) via the ambient
    /// <see cref="TriggerManagerRegistry"/> (shape-only paths with no live manager
    /// skip the sacrifice — the token still entered). The token enters via the
    /// ambient <see cref="ZoneServiceRegistry"/> when one is wired so token-ETB
    /// triggers (Impact Tremors / Soul Warden) fire, else via a raw zone add. The
    /// bearer need NOT be a creature (any permanent bearer can pay to mint the
    /// copy), so this does not gate on <see cref="Creature"/>. v1 lossy: copiable
    /// values are snapshotted at resolve (name, base P/T, subtypes, keyword names,
    /// colour) — the same posture as the bespoke
    /// <see cref="Factories.KikiJikiMirrorBreakerFactory"/> and Splinter Twin.
    /// </summary>
    private static ActivatedAbility BuildTokenCopyOfTarget(
        List<ICost> costs,
        bool requireAnother,
        Permanent bearer,
        Player controller)
    {
        ActivatedAbility? ability = null;
        var description = requireAnother
            ? "Granted: create a haste token copy of another target nonlegendary creature you control, sacrifice it EOT"
            : "Granted: create a haste token copy of target nonlegendary creature you control, sacrifice it EOT";

        var copyEffect = new Effect(
            description,
            ctx =>
            {
                // Read the chosen target off the resolving context, falling back to
                // the ability's recorded ChosenTargets for the legacy sync path.
                var chosen = ctx.ChosenTargets.Count > 0
                    ? ctx.ChosenTargets
                    : (ability?.ChosenTargets
                        ?? (IReadOnlyList<IReadOnlyList<object>>)Array.Empty<IReadOnlyList<object>>());
                if (chosen.Count == 0 || chosen[0].Count == 0) return ValueTask.CompletedTask;
                if (chosen[0][0] is not Permanent original || !original.IsEffectivelyCreature()) return ValueTask.CompletedTask;

                // The live source after an Agatha RebindTo (= the bearer); the
                // captured bearer/controller are the ctx-less Execute() fallback.
                var self = (ctx.Source as Permanent) ?? bearer;
                var liveController = ctx.Controller ?? self.Controller ?? controller;

                // CR 608.2b — resolve-time legality recheck, measured against the
                // live source + controller (so under Agatha the re-home means
                // "another nonlegendary creature the BEARER's controller controls").
                if (original.Zone != ZoneType.Battlefield) return ValueTask.CompletedTask;
                if (requireAnother && ReferenceEquals(original, self)) return ValueTask.CompletedTask;  // "another"
                if (original.HasSupertype(CardSupertype.Legendary)) return ValueTask.CompletedTask;     // "nonlegendary"
                if (!ReferenceEquals(original.Controller, liveController)) return ValueTask.CompletedTask; // "you control"

                // CR 701.21 — prefer the ambient ZoneService (token-ETB triggers
                // fire) when wired; else TokenFactory falls back to a raw zone add.
                var zones = ZoneServiceRegistry.Get(liveController);
                // CR 707.2, 707.9a — a token with every copiable value of the creature, except it has haste.
                var token = TokenFactory.CreateCopies(
                    original, liveController, 1, zones, new CopyExceptions(AddKeywords: ["Haste"])).FirstOrDefault();
                if (token is null) return ValueTask.CompletedTask;

                // CR 702.10b — haste lets the token act immediately.
                token.HasSummoningSickness = false;

                // CR 603.7 / 701.16 — schedule the one-shot end-step sacrifice of
                // the spawned token. The live game's TriggerManager comes from the
                // ambient registry (the binder has no triggers parameter). A
                // shape-only path (no manager) skips the sacrifice — the token
                // still entered, matching the bespoke factory's two-mode posture.
                var triggers = TriggerManagerRegistry.Get();
                if (triggers != null)
                {
                    var resolvedAt = LogicalClockScope.Current.NextTimestamp();
                    var sacEffect = new Effect(
                        "Granted: sacrifice the token copy at the next end step (CR 701.16)",
                        () =>
                        {
                            // CR 603.7 / 701.16 — only act on the token if it is
                            // still a battlefield permanent its controller controls.
                            if (token.Zone != ZoneType.Battlefield) return;
                            var holder = token.Controller ?? liveController;
                            if (!holder.Zones.Battlefield.GetCards().Contains(token)) return;
                            var sacZones = ZoneServiceRegistry.Get(holder);
                            if (sacZones != null)
                            {
                                sacZones.MoveCard(token, ZoneType.Battlefield, ZoneType.Graveyard, holder);
                            }
                            else
                            {
                                holder.Zones.Battlefield.RemoveCard(token);
                                token.SetZone(ZoneType.Graveyard);
                            }
                        });

                    var delayed = new DelayedTriggeredAbility(
                        source: self,
                        controller: liveController,
                        about: About.Objects(token),
                        condition: new EventTriggerCondition<StepStartedEvent>(
                            (e, _) => e.StepType == StepStateType.End
                                      && e.Timestamp > resolvedAt),
                        effects: new IEffect[] { sacEffect });

                    triggers.RegisterDelayed(delayed);
                }

                return ValueTask.CompletedTask;
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { copyEffect },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Target(requireAnother
                        ? "another target nonlegendary creature you control"
                        : "target nonlegendary creature you control"),
                    BotIntent.Buff),
            });

        return ability;
    }

    /// <summary>
    /// Build a tap-target ability: "{cost}: Tap target creature." (or the untap
    /// sibling, when <paramref name="untap"/> is true). Re-homed so the BEARER is
    /// ONLY the source / cost-payer; the effect taps/untaps the CHOSEN target
    /// creature via <see cref="Fx.Tap(Permanent, Player, bool)"/> /
    /// <see cref="Fx.Untap(Permanent)"/> (CR 701.21a / 701.27a) — never the exiled
    /// imprinted card, and never the bearer itself (the bearer is only tapped by
    /// its own {T} cost, not by the effect). The bearer need NOT be a creature (a
    /// non-creature bearer can still pay to tap a chosen creature), so this does
    /// not gate on <see cref="Creature"/>. Mirrors <see cref="BuildPinger"/>'s 1..1
    /// single-creature target request.
    /// </summary>
    private static ActivatedAbility BuildTapTarget(
        List<ICost> costs,
        bool untap,
        Permanent bearer,
        Player controller)
    {
        ActivatedAbility? ability = null;
        var verb = untap ? "untap" : "tap";
        var tapEffect = Effect.WithContext(
            $"Granted: {verb} target creature",
            rc =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 701.21a / 701.27a — (un)tap the CHOSEN permanent. A non-permanent
                // chosen target (shape-only path) silently no-ops. The bearer is
                // untouched by the effect; only the chosen creature is (un)tapped.
                if (ability.ChosenTargets[0][0] is Permanent chosen)
                {
                    if (untap) Fx.Untap(chosen);
                    else Fx.Tap(chosen, rc.YouOf(controller));
                }
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { tapEffect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target creature"), untap ? BotIntent.None : BotIntent.Removal),
            });

        return ability;
    }

    /// <summary>
    /// Build a return-to-hand-target ability: "{cost}: Return target
    /// creature/permanent to its owner's hand." (CR 701.20.) Re-homed so the
    /// BEARER is ONLY the source / cost-payer; the effect returns the CHOSEN target
    /// to ITS OWNER's hand via <see cref="Fx.BounceToHand(Majik.Core.Cards.ICard, Majik.Core.Services.ZoneService?)"/>
    /// — never the exiled imprinted card, and (unlike a controller-scoped draw /
    /// lifegain) the bounce lands in the TARGET's owner's hand, never the bearer's
    /// controller's. The bearer need NOT be a creature (any permanent bearer can
    /// pay to bounce a chosen target), so this does not gate on
    /// <see cref="Creature"/>. CR 608.2b — at resolution the chosen object is
    /// re-checked: it must still be a battlefield permanent whose type still
    /// matches the printed filter ("creature" ⇒ still a creature), otherwise the
    /// ability fizzles cleanly — the SAME legality re-check the
    /// <see cref="BuildTapTarget"/> / pinger shapes use. Mirrors
    /// <see cref="BuildPinger"/>'s 1..1 single-target request.
    /// </summary>
    private static ActivatedAbility BuildReturnToHandTarget(
        List<ICost> costs,
        string targetFilter,
        Permanent bearer,
        Player controller)
    {
        var creatureOnly = string.Equals(
            targetFilter, "creature", StringComparison.OrdinalIgnoreCase);

        ActivatedAbility? ability = null;
        var bounceEffect = new Effect(
            $"Granted: return target {targetFilter} to its owner's hand",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 701.20 — bounce the CHOSEN permanent to ITS OWNER's hand. A
                // non-permanent chosen target (shape-only path) silently no-ops.
                // CR 608.2b — re-check legality at resolution: the chosen object
                // must still be a battlefield permanent that still matches the
                // printed filter ("creature" ⇒ still a creature), else fizzle.
                if (ability.ChosenTargets[0][0] is not Permanent chosen) return;
                if (chosen.Zone != ZoneType.Battlefield) return;
                if (creatureOnly && !CurrentTypes.HasType(chosen, CardType.Creature)) return;

                // The bounce lands in the TARGET's OWNER's hand, never the
                // bearer's controller's — Fx.BounceToHand reads chosen.Owner.
                Fx.BounceToHand(chosen);
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { bounceEffect },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Target(creatureOnly ? "target creature" : "target permanent"),
                    BotIntent.Removal),
            });

        return ability;
    }

    /// <summary>
    /// Build a return-from-graveyard-to-hand ability: "{cost}: Return target
    /// &lt;X&gt; card from your graveyard to your hand." (CR 701.20.) The
    /// graveyard-recursion sibling of <see cref="BuildReturnToHandTarget"/>'s
    /// battlefield bounce. Re-homed so the BEARER is ONLY the source / cost-payer
    /// (its own {T}/mana cost); the "your graveyard" scope (CR 109.5 / 400.7 —
    /// "your" = the ability's controller) reads the BEARER's CONTROLLER's
    /// graveyard, never the exiled imprinted card's, and the chosen card returns to
    /// that controller's hand via
    /// <see cref="Fx.ReturnFromGraveyardToHand(ICard, Majik.Core.Services.ZoneService?)"/>
    /// — never the exiled imprinted card. The bearer need NOT be a creature (any
    /// permanent bearer can pay to recur a chosen card), so this does not gate on
    /// <see cref="Creature"/>. <paramref name="cardTypeForm"/> is the optional
    /// printed type word ("enchantment", "creature", "instant or sorcery", …; empty
    /// for the bare "card" form), mapped to a source-independent card-type
    /// predicate. CR 608.2b — at resolution the chosen object is re-checked: it
    /// must still be a card in the controller's graveyard whose type still matches
    /// the printed filter, otherwise the ability fizzles cleanly. The candidate
    /// gatherer scopes to the controller's own graveyard, filtered by the printed
    /// type — mirroring <see cref="BuildProtectionGrant"/>'s controller-scoped
    /// gatherer.
    /// </summary>
    private static ActivatedAbility BuildReturnFromGraveyardToHand(
        List<ICost> costs,
        string cardTypeForm,
        Permanent bearer,
        Player controller)
    {
        Func<ICard, bool> predicate = GraveyardCardFormPredicate(cardTypeForm);
        var description = string.IsNullOrEmpty(cardTypeForm)
            ? "target card in your graveyard"
            : "target " + cardTypeForm.ToLowerInvariant() + " card in your graveyard";

        ActivatedAbility? ability = null;
        var returnEffect = Effect.WithContext(
            $"Granted: return {description} to your hand",
            rc =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 701.20 — return the CHOSEN card from the controller's
                // graveyard to that controller's hand. CR 608.2b — re-check
                // legality at resolution: the chosen object must still be a card
                // in the controller's graveyard that still matches the printed
                // filter, else fizzle (shape-only / illegal chosen target no-ops).
                if (ability.ChosenTargets[0][0] is not ICard chosen) return;
                if (chosen.Zone != ZoneType.Graveyard) return;
                if (!ReferenceEquals(chosen.Owner, rc.YouOf(controller))) return;
                if (!predicate(chosen)) return;

                // Fx.ReturnFromGraveyardToHand reads chosen.Owner — which is the
                // controller (we re-checked above), so the card returns to the
                // BEARER's controller's hand, never the exiled imprinted card.
                Fx.ReturnFromGraveyardToHand(chosen);
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { returnEffect },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Matching(
                        description,
                        predicate,
                        static (view, named) => view.Viewer.Zones.Graveyard.GetCards()
                            .Where(named)
                            .Cast<object>()
                            .ToList()),
                    BotIntent.Draw),
            });

        return ability;
    }

    /// <summary>
    /// Build a library-tutor-to-hand ability: "{cost}: Search your library for
    /// a/an &lt;X&gt; card, [reveal it,] put it into your hand, [then] shuffle."
    /// (CR 701.19a — search; CR 701.20a — shuffle.) An untargeted effect — the
    /// searched card is a hidden choice (CR 115.1a), not a chosen target — so no
    /// <see cref="TargetRequest"/> is emitted (mirrors the declarative
    /// <c>search_library</c> verb in <c>CardDefRuntime.BuildSearchLibraryEffect</c>).
    /// Re-homed so the BEARER is ONLY the source / cost-payer (its own {T}/mana
    /// cost); the search operates on the BEARER's CONTROLLER's OWN library and the
    /// pick lands in THAT controller's hand (CR 701.19a / 613.1f) — there is NO
    /// "this creature" / source reference at all, so re-homing is a clean
    /// controller-scoped tutor, never the exiled imprinted card. Does NOT gate on
    /// <see cref="Creature"/> (a tutor is sound on any permanent bearer — the
    /// controller searches, not the permanent). The agent's library-pick decision
    /// is read off the live <see cref="ResolutionContext"/> via the async-bodied
    /// <see cref="Effect"/> ctor + <see cref="Zones.LibrarySearch.PromptOnlyAsync"/>
    /// (falling back to <see cref="AgentRegistry"/>, then the deterministic
    /// first-match) — exactly the way the declarative <c>search_library</c> verb
    /// resolves it, so re-homing captures no source-card identity. The post-search
    /// shuffle (CR 701.20a) runs whether or not a card was found.
    /// <paramref name="cardTypeForm"/> is the optional printed type word
    /// ("creature", "artifact", "instant or sorcery", …; empty for the bare "card"
    /// form), mapped to the SAME source-independent card-type predicate the
    /// graveyard-recursion shape uses (<see cref="GraveyardCardFormPredicate"/>); a
    /// typed sub-filter ("Equipment card", "basic land card") is skipped by the
    /// regex as unsound.
    /// </summary>
    private static ActivatedAbility? BuildTutorToHand(
        List<ICost> costs,
        string cardTypeForm,
        Permanent bearer,
        Player controller)
    {
        var predicate = SearchToHandFormPredicate(cardTypeForm);
        if (predicate == null) return null; // unrecognised typed sub-filter — skip as unsound
        var label = string.IsNullOrEmpty(cardTypeForm)
            ? "card"
            : cardTypeForm.ToLowerInvariant() + " card";

        var tutorEffect = new Effect(
            $"Granted: search library for {label}, put into your hand, shuffle",
            async (ResolutionContext rc) =>
            {
                // CR 701.19a — the searching player is the ability's CONTROLLER
                // (read off the live context, else the captured controller). No
                // source-card reference, so re-homing is trivially sound.
                var searcher = rc.Controller ?? controller;

                var candidates = searcher.Zones.Library.GetCards()
                    .Where(predicate)
                    .ToList();

                // CR 701.19a — prompt the live agent off the resolution context
                // (LibrarySearch falls back to the registry, then the
                // deterministic first-match). Prompts even on zero candidates so a
                // human searcher sees the failed search.
                var pick = await Zones.LibrarySearch
                    .PromptOnlyAsync(rc, searcher, candidates, label)
                    .ConfigureAwait(false);

                if (pick != null)
                {
                    // Move the chosen card to the searcher's hand. Route through the
                    // registered ZoneService when one is live (so CardMovedEvent
                    // subscribers fire), falling back to a direct zone move on the
                    // pure-shape test path — the SAME posture as
                    // CardDefRuntime.MoveTutoredCard.
                    var zones = Services.ZoneServiceRegistry.Get(searcher);
                    if (zones != null)
                    {
                        zones.MoveCard(pick, ZoneType.Library, ZoneType.Hand, searcher);
                    }
                    else
                    {
                        searcher.Zones.Library.RemoveCard(pick);
                        searcher.Zones.Hand.AddCard(pick);
                        pick.SetZone(ZoneType.Hand);
                    }
                }

                // CR 701.20a — shuffle whether or not a card was found.
                Zones.LibraryShuffle.ShuffleLibrary(searcher, $"search:granted:{bearer.Name}");
            });

        return new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { tutorEffect });
    }

    /// <summary>
    /// Map an OPEN graveyard-card-type form (the captured group of
    /// <see cref="ReturnFromGraveyardToHandRegex"/>) to a source-independent
    /// card-type membership predicate. The bare "" form (the printed "Return
    /// target card …") matches any card. Each typed form is an unambiguous type
    /// test (CR 602.1c) with no dependence on the source card's identity, so it
    /// re-homes soundly. Defensive default (an unrecognised form) matches any card.
    /// </summary>
    private static Func<ICard, bool> GraveyardCardFormPredicate(string cardTypeForm)
        => cardTypeForm.ToLowerInvariant() switch
        {
            "" => _ => true,
            "creature" => c => CurrentTypes.HasType(c, CardType.Creature),
            "artifact" => c => CurrentTypes.HasType(c, CardType.Artifact),
            "enchantment" => c => CurrentTypes.HasType(c, CardType.Enchantment),
            "land" => c => CurrentTypes.HasType(c, CardType.Land),
            "planeswalker" => c => CurrentTypes.HasType(c, CardType.Planeswalker),
            "instant" => c => CurrentTypes.HasType(c, CardType.Instant),
            "sorcery" => c => CurrentTypes.HasType(c, CardType.Sorcery),
            "permanent" => c => CurrentTypes.HasType(c, CardType.Creature) || CurrentTypes.HasType(c, CardType.Artifact)
                || CurrentTypes.HasType(c, CardType.Enchantment) || CurrentTypes.HasType(c, CardType.Land)
                || CurrentTypes.HasType(c, CardType.Planeswalker),
            "creature or planeswalker" =>
                c => CurrentTypes.HasType(c, CardType.Creature) || CurrentTypes.HasType(c, CardType.Planeswalker),
            "artifact or enchantment" =>
                c => CurrentTypes.HasType(c, CardType.Artifact) || CurrentTypes.HasType(c, CardType.Enchantment),
            "instant or sorcery" =>
                c => CurrentTypes.HasType(c, CardType.Instant) || CurrentTypes.HasType(c, CardType.Sorcery),
            _ => _ => true,
        };

    /// <summary>
    /// Map a tutor-to-HAND form (the captured group of
    /// <see cref="TutorToHandRegex"/>) to a source-independent candidate
    /// predicate. Unlike the bare graveyard/battlefield forms, the hand tutor
    /// accepts a general TYPED SUB-FILTER, because its destination (the searching
    /// player's hand) takes a card of ANY type — so a sub-filter is sound to
    /// reconstruct here (CR 701.19a; CR 613.1f — no source-card dependence):
    /// <list type="bullet">
    ///   <item>the bare "" form ("Search your library for a card") matches any
    ///     card;</item>
    ///   <item>the OPEN plain card-type forms (creature/artifact/…/the "X or Y"
    ///     pairs) delegate to <see cref="GraveyardCardFormPredicate"/>;</item>
    ///   <item>"basic land" → Land (CR 305) + Basic supertype (CR 205.4);</item>
    ///   <item>any single CardSubtype word ("Equipment", a kindred subtype such as
    ///     "Squirrel" / "Dragon", a basic-land subtype) → subtype membership
    ///     (CR 301.5d / 308.2), validated via <see cref="ParseSubtype"/>.</item>
    /// </list>
    /// Returns <c>null</c> for an unrecognised form so the clause is skipped as
    /// unsound (the binder never emits a tutor whose candidate filter it cannot
    /// reconstruct). The set of recognised plain card-type words is kept in lockstep
    /// with <see cref="GraveyardCardFormPredicate"/> so a "creature card" hand
    /// tutor reconstructs identically whether or not it is also a subtype.
    /// </summary>
    private static Func<ICard, bool>? SearchToHandFormPredicate(string form)
    {
        var f = form.Trim().ToLowerInvariant();
        switch (f)
        {
            case "":
            case "creature":
            case "artifact":
            case "enchantment":
            case "land":
            case "planeswalker":
            case "instant":
            case "sorcery":
            case "permanent":
            case "creature or planeswalker":
            case "artifact or enchantment":
            case "instant or sorcery":
                return GraveyardCardFormPredicate(f);
            case "basic land":
                // CR 305 land + CR 205.4 Basic supertype — only basic lands match.
                return c => CurrentTypes.HasType(c, CardType.Land) && c.HasSupertype(CardSupertype.Basic);
        }

        // A single subtype word — "Equipment" (CR 301.5d) or a kindred / land
        // subtype (CR 308.2 / 305.6), e.g. "Squirrel", "Dragon", "Forest". Sound
        // for the hand tutor: subtype membership is unambiguous and carries no
        // source-card dependence. An "X or Y" form that is not one of the open
        // card-type pairs above is not a single subtype word, so it falls through
        // to the unrecognised case (returns null → the clause is skipped).
        if (!f.Contains(' '))
        {
            var sub = ParseSubtype(form.Trim());
            if (sub is { } s) return c => CurrentTypes.HasSubtype(c, s);
        }

        return null; // unrecognised typed sub-filter — skip the clause as unsound
    }

    /// <summary>
    /// Map an OPEN permanent-target form (the captured group of
    /// <see cref="DestroyTargetRegex"/> / <see cref="ExileTargetRegex"/>) to a
    /// source-independent card-type membership predicate. Each form is an
    /// unambiguous type test (CR 602.1c) with no dependence on the source card's
    /// identity, so it re-homes soundly. Returns null for an unrecognised form
    /// (defensive — the regex only emits the eight handled forms).
    /// </summary>
    private static Func<ICard, bool>? PermanentFormPredicate(string targetForm)
        => targetForm.ToLowerInvariant() switch
        {
            "creature" => c => CurrentTypes.HasType(c, CardType.Creature),
            "artifact" => c => CurrentTypes.HasType(c, CardType.Artifact),
            "enchantment" => c => CurrentTypes.HasType(c, CardType.Enchantment),
            "land" => c => CurrentTypes.HasType(c, CardType.Land),
            "planeswalker" => c => CurrentTypes.HasType(c, CardType.Planeswalker),
            "permanent" => _ => true,
            "nonland permanent" => c => !CurrentTypes.HasType(c, CardType.Land),
            "creature or planeswalker" =>
                c => CurrentTypes.HasType(c, CardType.Creature) || CurrentTypes.HasType(c, CardType.Planeswalker),
            "artifact or enchantment" =>
                c => CurrentTypes.HasType(c, CardType.Artifact) || CurrentTypes.HasType(c, CardType.Enchantment),
            _ => null,
        };

    /// <summary>
    /// Build a destroy-target (or exile-target, when <paramref name="exile"/> is
    /// true) ability: "{cost}: Destroy/Exile target &lt;X&gt;." Re-homed so the
    /// BEARER is ONLY the source / cost-payer; the verb has no "this creature" /
    /// source reference, so the effect destroys (CR 701.7) or exiles (CR 701.20)
    /// the CHOSEN target permanent via <see cref="Fx.MoveToGraveyard(ICard, ZoneMoveReason)"/>
    /// / <see cref="Fx.MoveToExile(ICard)"/> — never the exiled imprinted card and
    /// never the bearer itself (the bearer is only tapped by its own {T} cost, not
    /// by the effect). A "destroy … It can't be regenerated." rider
    /// (<paramref name="noRegen"/>) uses <see cref="ZoneMoveReason.DestroyNoRegeneration"/>
    /// so a regeneration shield is NOT consumed (CR 701.15 suppressed; CR 702.12b
    /// Indestructible still applies). The bearer need NOT be a creature (a
    /// non-creature bearer can still pay to destroy/exile a chosen permanent), so
    /// this does not gate on <see cref="Creature"/>. Mirrors
    /// <see cref="BuildTapTarget"/>'s 1..1 single-permanent target request, scoped
    /// to the open type form via <see cref="PermanentFormPredicate"/>.
    /// </summary>
    private static ActivatedAbility BuildDestroyOrExileTarget(
        List<ICost> costs,
        bool exile,
        bool noRegen,
        string targetForm,
        Permanent bearer,
        Player controller)
    {
        Func<ICard, bool> predicate = PermanentFormPredicate(targetForm) ?? (_ => true);
        var verb = exile ? "exile" : "destroy";
        var description = "target " + targetForm.ToLowerInvariant();

        ActivatedAbility? ability = null;
        var effect = new Effect(
            $"Granted: {verb} {description}",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                // CR 701.7 / 701.20 — destroy / exile the CHOSEN permanent. A
                // non-permanent chosen target (shape-only path) silently no-ops.
                // CR 608.2b — the target must still be a battlefield permanent.
                if (ability.ChosenTargets[0][0] is not Permanent chosen) return;
                if (chosen.Zone != ZoneType.Battlefield) return;

                if (exile)
                {
                    Fx.MoveToExile(chosen);
                }
                else
                {
                    Fx.MoveToGraveyard(
                        chosen,
                        noRegen ? ZoneMoveReason.DestroyNoRegeneration : ZoneMoveReason.Destroy);
                }
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { effect },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Matching(
                        description,
                        predicate,
                        static (view, named) => GatherPermanents(view.AsViewer, view.Viewer, named)),
                    BotIntent.Removal),
            });

        return ability;
    }

    /// <summary>
    /// Gather every battlefield permanent (on any player's battlefield) matching
    /// <paramref name="predicate"/>. Reads the live game roster off the
    /// <see cref="GameContext"/> when available so the candidate set scopes to the
    /// whole board the printed card targets; falls back to the
    /// <paramref name="controller"/>'s own battlefield on the context-less path.
    /// </summary>
    private static IReadOnlyList<object> GatherPermanents(
        Majik.Core.Game.GameContext? ctx, Player controller, Func<ICard, bool> predicate)
    {
        IEnumerable<Player> roster = ctx?.AllPlayers is { Count: > 0 } all
            ? all
            : new[] { controller };
        return roster
            .SelectMany(p => p.Zones.Battlefield.GetCards())
            .Where(predicate)
            .Cast<object>()
            .ToList();
    }

    // The deterministic default protection-from-<colour> quality used by the
    // re-homed grant. CR 601.2c "of your choice" is an agent decision made as the
    // ability is put on the stack; the binder path has no agent to prompt, so it
    // defaults to "white" (first WUBRG) — the SAME default as
    // MotherOfRunesFactory.WhitePicker. The agent colour prompt is a documented v1
    // gap shared by both the bespoke factory and this reconstructed shape.
    private const string DefaultProtectionColor = "white";

    /// <summary>
    /// Build a protection-grant ability: "{cost}: Target creature you control
    /// gains protection from the color of your choice until end of turn."
    /// (Mother of Runes / Giver of Runes shape, CR 702.16 / 601.2c.) Re-homed so
    /// the BEARER is ONLY the source / cost-payer; the
    /// <see cref="ProtectionAbility"/> lands on the CHOSEN target creature via a
    /// self-sourced <see cref="Majik.Core.Effects.AbilityEffects"/> grant (CR 613.1f Layer 6, EOT
    /// expiry per CR 514.2) registered against the TARGET's own
    /// <see cref="Creature.ActiveEffects"/> — never the exiled imprinted card and
    /// never the bearer. The bearer need NOT be a creature (a non-creature bearer
    /// can still pay to grant protection to a chosen creature), so this does not
    /// gate on <see cref="Creature"/>. The chosen colour defaults to white (see
    /// <see cref="DefaultProtectionColor"/>); a no-layers shape-only target (null
    /// <see cref="Creature.ActiveEffects"/>) attaches the marker directly so it is
    /// still inspectable — the SAME posture as
    /// <see cref="Factories.MotherOfRunesFactory.Resolve"/>. Mirrors
    /// <see cref="TryBuildPumpOther"/>'s 1..1 single-creature target request,
    /// scoped to the controller's own creatures ("creature you control").
    /// </summary>
    private static ActivatedAbility BuildProtectionGrant(
        List<ICost> costs,
        Permanent bearer,
        Player controller)
    {
        ActivatedAbility? ability = null;
        var grantEffect = new Effect(
            "Granted: target creature you control gains protection from the chosen colour EOT",
            () =>
            {
                if (ability == null) return;
                if (ability.ChosenTargets.Count == 0) return;
                if (ability.ChosenTargets[0].Count == 0) return;

                if (ability.ChosenTargets[0][0] is not Permanent chosen || !chosen.IsEffectivelyCreature()) return;
                // CR 608.2b — target must still be a battlefield creature.
                if (chosen.Zone != ZoneType.Battlefield) return;

                var protection = new ProtectionAbility(DefaultProtectionColor);
                if (chosen.ActiveEffects is not null)
                {
                    // CR 613.1f Layer 6 / CR 514.2 — self-sourced grant on the
                    // CHOSEN target's own effects service so EOT cleanup runs
                    // through the continuous-effects layer. Source = the target
                    // itself (the grant lives while the target is on the
                    // battlefield), never the exiled imprinted card.
                    var grant = AbilityEffects.Gains(
                        chosen, GrantedAbility.Of(protection, "protection from the chosen color"));
                    chosen.ActiveEffects.Register(grant);
                    // Sync immediately so target legality reads the grant on the
                    // same priority window (CR 117.5 / CR 700.2a).
                    grant.Sync();
                }
                else
                {
                    // No layers service wired (shape-only path): attach the
                    // ProtectionAbility directly so the marker is inspectable.
                    chosen.AddAbility(protection);
                }
            });

        ability = new ActivatedAbility(
            source: bearer,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { grantEffect },
            targetRequests: new[]
            {
                // CR 602.1 — "target creature you control": the candidates are
                // exactly the controller-side battlefield creatures. Built via the
                // re-homeable controller-scoped gatherer (NOT a closure capturing
                // `controller`) so when Agatha re-sources this ability onto a
                // bearer controlled by a DIFFERENT player (CR 707.2 / 613.1f),
                // ActivatedAbility.RebindTo re-scopes "you control" to the NEW
                // controller's board rather than the exiled card owner's
                // (agatha-mother-of-runes-style-controller-scoped-candidate-gatherer-rebind).
                // The `select` projection takes the controller as its argument and
                // captures nothing, so the same projection re-reads the rebound
                // controller's creatures with no behavioural drift.
                TargetRequest.For(
                    TargetSpec.Matching(
                        "target creature you control",
                        static view => view.Viewer.Zones.Battlefield.GetCards()
                            .Where(c => CurrentTypes.HasType(c, CardType.Creature))
                            .Cast<object>()
                            .ToList()),
                    BotIntent.Protection),
            },
            // RebindSafe — every part of this ability re-homes soundly under
            // ActivatedAbility.RebindTo: the COST taps the bearer (re-homed via
            // the AdditionalCost/IRebindableCost seam), the controller-scoped
            // candidate GATHERER above re-scopes "you control" to the new
            // controller, and the EFFECT self-sources the protection grant on the
            // CHOSEN target (source = target = chosen, never the bearer / exiled
            // card). So Agatha's grant path re-homes the imprinted card's REAL
            // protection ability via RebindTo rather than the oracle-rebuild
            // fallback (CR 707.2 / 613.1f).
            rebindSafe: true);

        return ability;
    }

    /// <summary>
    /// Parse a ", "-separated cost list of mana symbols + {T} into the engine's
    /// cost objects, re-homed so any {T} taps the <paramref name="bearer"/>. The
    /// mana symbols are folded into a single <see cref="ManaCostCost"/>; a {T}
    /// becomes <see cref="AdditionalCost.Tap"/>(bearer). Returns null if any
    /// token is not a sound, reconstructable mana pip or {T} (the caller then
    /// skips the whole clause rather than emit a broken ability).
    /// </summary>
    private static List<ICost>? TryBuildCostList(
        string costList, Permanent bearer, Player controller)
    {
        var costs = new List<ICost>();
        var manaSymbols = new System.Text.StringBuilder();
        var tapped = false;
        var counterRemovalSeen = false;

        foreach (var rawToken in costList.Split(','))
        {
            var token = rawToken.Trim();
            if (token.Length == 0) continue;

            if (TapTokenRegex.IsMatch(token))
            {
                // CR 602.2 — only one tap symbol is meaningful; a duplicate {T}
                // would be an unmodellable cost, so reject it.
                if (tapped) return null;
                tapped = true;
                continue;
            }

            var removeCounters = RemoveCountersTokenRegex.Match(token);
            if (removeCounters.Success)
            {
                // CR 118.3 / CR 707.2 — a "Remove N +1/+1 counters from this
                // creature" additional cost, re-homed onto the BEARER. A duplicate
                // counter-removal leg in one cost is not a real shape — reject it.
                if (counterRemovalSeen) return null;
                var countWord = removeCounters.Groups[1].Value.Trim();
                if (!CounterCountWords.TryGetValue(countWord, out var count)
                    && !int.TryParse(countWord, out count))
                {
                    return null; // unrecognised count — skip the clause as unsound
                }
                if (count <= 0) return null;

                // AdditionalCost.RemoveCounters is re-source-safe: RebindTo
                // re-homes it onto the new bearer via RebindSource, so the
                // counters come off the BEARER, never the exiled imprinted card.
                costs.Add(AdditionalCost.RemoveCounters(
                    bearer, CounterType.PlusOnePlusOne, count));
                counterRemovalSeen = true;
                continue;
            }

            var sacTyped = SacrificeTypedTokenRegex.Match(token);
            if (sacTyped.Success)
            {
                // CR 701.21 — scans the BEARER's CONTROLLER's battlefield
                // (CR 109.5 — "you" is the ability's controller).
                var noun = sacTyped.Groups["noun"].Value;
                if (PermanentNoun.Parse(noun) is not { } wanted) return null;
                var article = sacTyped.Groups["article"].Value.ToLowerInvariant();
                costs.Add(new SacrificeFilteredCost(
                    wanted.Matches,
                    $"sacrifice {article} {noun}",
                    excludeSelf: article == "another" ? bearer : null)
                {
                    Source = bearer,
                });
                continue;
            }

            if (token.Equals("Discard a card", StringComparison.OrdinalIgnoreCase))
            {
                costs.Add(new DiscardACardCost()); // CR 701.9
                continue;
            }

            var payLife = PayLifeTokenRegex.Match(token);
            if (payLife.Success)
            {
                costs.Add(new PayLifeCost(int.Parse(payLife.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))); // CR 119.4
                continue;
            }

            // A run of one or more mana pips we can model exactly, written
            // CONCATENATED the way real oracle text spells a multi-symbol cost:
            // generic, coloured and hybrid pips (e.g. "{1}{U}", "{B}", "{R/W}").
            // The whole token must be nothing BUT such pips — a stray
            // {E}/{S}/{R/P}/{X} makes the run unmodellable and the clause is
            // skipped below.
            if (ManaRunRegex.IsMatch(token))
            {
                manaSymbols.Append(token);
                continue;
            }

            // Any other token is not soundly reconstructable — skip the clause.
            return null;
        }

        if (manaSymbols.Length > 0)
        {
            costs.Add(new ManaCostCost(manaSymbols.ToString()));
        }

        if (tapped)
        {
            // CR 601.2h — first: the bearer may be what another part of the
            // cost sacrifices ("{T}, Sacrifice a creature"), and a card that
            // left the battlefield can't be tapped.
            costs.Insert(0, AdditionalCost.Tap(bearer));
        }

        // A pinger / pump must have SOME cost; an empty cost list would mean we
        // parsed a malformed line. (All real shapes have at least a {T} or mana.)
        return costs.Count > 0 ? costs : null;
    }

    /// <summary>
    /// Map an oracle subtype word ("Forest", "Plains", "Desert", …) to its
    /// <see cref="CardSubtype"/>, or null when the word is not a known subtype.
    /// </summary>
    private static CardSubtype? ParseSubtype(string raw) =>
        Enum.TryParse<CardSubtype>(raw, ignoreCase: true, out var s) ? s : null;
}
