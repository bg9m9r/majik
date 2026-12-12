# Casting, activating and abilities

The cast pipeline, activation, the priority offer, land plays, cancelling, and the shapes of abilities and effects. The rules an agent must follow are in `CLAUDE.md`; this file is the detail. Edit this file, not `CLAUDE.md`, when a change alters what it says.

## Casting a spell (CR 601.2)

`Majik.Core/Game/Casting/CastPipeline.cs` is the one way a spell is cast: one `ICastStage` per step 601.2a to 601.2i, each passing a `CastProposal` on. A dispatcher hands `SpellCastFlow.CastAsync` the card, the announced costs and a `CastPayment`; it computes no total and asks for no payment itself. The total is locked in at 601.2f, after targets. Everything the player decides about paying is asked in 601.2g before any mana ability is activated, and costs are paid only in 601.2h (`CastPipelineGuardTests`). A stage that changes the game records how to undo it in the `ProposalJournal`; any refusal reverses the journal and publishes `CastReversedEvent`, naming what CR 732.1 does not let it take back (`ProducedMana.Reverse` is the one mana-ability reversal, for casts and activations). A new cost of casting is an `IAdditionalCost` added in 601.2b (`IAddsManaToTotalCost` when it is mana, `IPaysPartOfTotal` when it pays part of the total), never a second payment.

Filtered discard and sacrifice use a shared payment plan for activated abilities and the mana abilities that fund them. An object filter sees the payer and the source, with the card's own characteristics in hand and its effective characteristics on the battlefield (CR 118.3, 701.9, 701.21). A selection may have a count, distinct slots with separate filters, and requirements on the group's names or total power. A sequential prompt offers only objects that leave a legal way to finish. The payer alone sees the hand choices. Payment rechecks the chosen object references and moves the group together. Sacrifice eligibility goes through `SacrificeChoice.CanSacrifice`.

Each occurrence in the locked total has its own nomination, even when two occurrences share a cost definition. Mana abilities use their own objects at CR 601.2g. The activator chooses the remaining objects at CR 601.2h. A tapped mana source can still be sacrificed, and cannot pay a second tap.

The payment receipt records each object-selection part and the selected objects' references and pre-move characteristics (CR 118.11, 608.2h). The activation pipeline attaches the receipt to the stack ability after the full payment. Copies of the ability retain those records.

Where a spell may be cast from is judged at 601.2a by `Game/Casting/CastFrom.cs` and nowhere else (CR 601.3, #5142): the caster's own hand, or else a permission (`PlayPermissions.Casts`) or the card's own flashback or escape, at the price it names. An alternative cost is a price, not a permission, so do not rely on its `CanCastFor` for the zone. A new way to cast from outside the hand is added to `PlayPermissions`, which the offer and the judge both read. A permission that names no price casts the card as from the hand, faces included (an adventure, a split card's half, a modal double-faced card's back spell face; #5284); its characteristic filter is judged against the face being cast (CR 601.3e: `CastFaces.AnyFaceMeets` for the offer, only the face read as cast for `CastFrom` and `CastCosts`, `PlayPermissions.Casts(..., asCast: true)`), and fuse stays with the hand (CR 702.102a). A cast an effect makes while it resolves (CR 608.2g) is the same cast, by the same dispatcher and stages (#5211): the effect says so with an `EffectCast` (never inferred from how it is paid), which waives the card's timing and `CastFrom`'s permission, and may say "without paying its mana cost" (CR 118.9a: no other alternative cost; the choice of face and the additional costs stay). Effects call `GameContext.CastWhileResolving` after `WhyNotCastWhileResolving` ("copy it, you may cast the copy", CR 707.12, is `Primitives/CardCopies`; `CastPermissionGuardTests` fails on a new maker of an `EffectCast`). `Game/Casting/ResolvingCasts` asks the player which way, from the list the priority offer reads (`Game/Offering/CastOptions`): add a way to cast there, once, and both have it. A cost reduction of coloured mana is `CostReductionAbility.Color` (CR 118.7).

Which costs a cast may be announced with is judged at 601.2b by `Game/Casting/CastCosts.cs` and nowhere else (CR 118.8, 118.9, #5147): the alternative cost is one the card has or a permission names, at that price; a proposed additional cost is an optional one the card has; and a cost the way of casting requires (a flashback's sacrifice) is added there, never by the offer. A cost kind it does not name is refused, so a new way to pay is added there, read from the card or the game and never from the proposed cost object.


### Announced X

The cast or activation proposal owns the announced number until it puts its object on the stack (CR 107.3, 601.2b, 602.2b). Target selection uses the proposal. A target recheck, mana value on the stack, resolution, and copies read the stack object's choice (CR 202.3e, 608.2b, 707.10). Rules that read an unannounced X use zero. Activation offers with a mana-value-X target test the candidate mana values through the payment planner. The resolving permanent spell passes X through its battlefield entry, including when a copy resolves as a token. Entry replacements and ensuing triggers capture that entry's X (CR 107.3m).

### Changing targets

`TargetChange` checks one proposal against the whole announced set (CR 115.7,
707.10c). Every position keeps its held object or takes a replacement. The
announced counts and any damage assigned to each position carry over. A card
that returns after a zone change is a new object (CR 400.7).

Copy prompts use the existing target command for each position. An empty answer
keeps that position when the remaining choices can still form a legal set.
Otherwise the prompt offers an empty answer to keep the entire original set.
Distinct target positions use bipartite matching. One alternating-path search
finds all replacements that leave the remaining positions assignable. Separate
target words can reuse an object unless the spell requires different objects.
For relations between choices, such as a creature controlled by a chosen player,
the final proposal must satisfy the relation or the original set is kept.
A copy announces its targets when it enters the stack. An existing stack
object announces only objects that became targets of it.

## Activating an ability (CR 602.2, 606; #4605)

`Majik.Core/Game/Activating/ActivationPipeline.cs` is the one way an activated or loyalty ability is activated: stage 602.2a, then 601.2b to 601.2i (CR 602.2b), on the same pipeline, journal and payment stages as casting (`Majik.Core/Game/Proposals/`). `ActivationTotal` is the one pricing of an activation (#5148): a mana cost that depends on the target (`ManaCostCost.ReadsTargets`, an equip cost) is given the targets and never reads the ones an ability object holds; the offer asks whether some legal target makes it payable, and the target prompt lists those targets. The total is locked in at 601.2f, the cost choices and the payment are asked in 601.2g, and costs are paid only in 601.2h; a loyalty cost is one of them. A refusal reverses the journal and publishes `ActivationReversedEvent`, and `PriorityLoop` treats it as it treats a refused cast. An accepted action is dispatched in one place, `PriorityLoop` with the dispatchers `TurnDriver` gives it; the facade has none of its own. A mana ability is not proposed and does not use the stack (CR 605.3). `ActivationPipelineGuardTests` fails on a second path, and the build fails on a `Stack.Push` outside `OntoTheStack.Put`, which the two commit stages, the trigger drain and `SpellCopier` call (#4608, #5300).


CR 106.12 and 605.1b distinguish a permanent tapped for mana using its own tap symbol from mana entering a pool. The trigger manager snapshots the triggered mana abilities that match the event. The mana engine resolves their choices and effects during the activation or deposit (CR 605.4a). A tap trigger reads the originating ability's production after replacements. Each added unit retains the trigger's source, duration and spending restriction. The payment search projects the same alternatives and validates the units it spends. A reversed activation takes back its bonus units, reversible damage and pending triggers together (CR 732.1).

Tapped-for-mana abilities fire once on the originating tap. Mana-added abilities match the final addition against the source’s land type, the recipient and the chosen color. The replacement bus supplies the possible orders (CR 616.1). An addition that repeats on its causal path draws the game only if its mandatory firings have no finite completion (CR 104.4b, 731.4). To price a cost, the planner combines terminating outcomes of every sibling firing until it finds no new bounded mana totals. The payment witness keeps the actual units and choices, including replacement orders. A player may repeat an escapable addition and choose a different order to stop. An active unspent-mana reader keeps a repeated player choice open. A deterministic recurrence with a live reader observes real deposits against a bound taken from starting pool, board and effect values, including power and toughness. A non-pool board change restarts the count. The bound includes 1,000 extra cycles for constants in opaque effects. With a reader active the planner may omit a chain. A player can activate it manually and pay from the resulting pool. An unplanned bot takes a shortest known exit or concedes its seat once its choice repeats without a known exit.

Payment commands echo the option number from the prompt. A distinct number identifies each selectable triggered-mana output so the plan and replay keep the player's choice even when the payment spends only base mana. Priority and bot X estimates count the largest total of each independent firing. Independent copies with the same bonus choices share one payment option per color distribution. Each option retains its concrete source units and trigger choices. Offers, auto-pay and the manual source list use the same payment search. A filter activation spends specific floating units before producing its output. Another filter may spend those units. Plans that omit the activation inputs are reconstructed against their ordered activations and final unit assignments. When no activation costs mana, the search can match the remaining typed and generic pips directly. The budget limits the number of visited states retained for reuse. A full cache still searches the remaining choices.

### Boast and speed

Boast (CR 702.142) uses the activated ability's keyword identity. The source object's attack history and its own uses of that ability are checked by the normal activation stages. An effect like Birgi's alters the number of uses. The activation announcement identifies a boast for triggered abilities that ask.

Start your engines! starts a player at speed 1 during state-based actions (CR 704.5z). The player keeps their own speed and advances through a triggered ability when an opponent loses life on their turn (CR 702.179). Max speed is a copiable static ability that grants its child in layer 6 while the current controller has speed 4 (CR 613.1f, 702.178 and 707.2). The same self-grant supplies ability and keyword queries. It functions on the battlefield by default and in the zone the granted ability specifies, such as the graveyard for a Surveyor. A card outside the battlefield or stack reads its owner's speed (CR 109.5).

## Paying mana (CR 601.2g–h, 605.3a)

`ManaPaymentResolver` uses the same ordered activation plan for an offer, a payment proposal, a named-source answer and the bot. An occurrence records the chosen ability, mana spent on it, any objects it takes, and the mana it produces. `ManaPaymentState` projects those costs against the resources still available and reserves what the spell itself needs. A tap cost and a sacrifice can use one creature in that order. A second tap or a second sacrifice cannot reuse it. The compact suffix search applies to independent one-use sources. Repeatable and competing sources use the remaining resources and spend restrictions to prune the search.

The transition evaluates each activation condition and output against the state left by earlier activations. It counts surviving permanents and remaining counters, and carries turn limits through the payment. A condition or amount available only as a live callback can run before a resource payment changes the board, hand, life or counters. The pool inventory guard lists these callbacks. A proposed order that loses a prerequisite is refused before the first activation.

A named source may appear more than once in a mana payment. An ability with a chosen sacrifice or discard asks separately for each occurrence before the first one is activated. Auto-pay still leaves those choices to the payer. A life-for-mana permission from a resolving spell lasts until cleanup, and each activation spends the life named on that permission.

## The offer is the dry run of the stages (CR 117.1; #4604)

Every cast and activation stage has a `DryRun`: whether the step has a legal answer now, asking nobody and leaving the game as it was. `OfferDryRun` runs them in order, and what it refuses is not offered (`PriorityLegalActions`, which a person's client and the bots both read). A rule that can refuse a live step goes in that stage and is asked by both, never in the offer code (`OfferJudgesNothingGuardTests`). A cast an effect offers while it resolves (cascade, suspend, a copy of a card) asks `GameContext.WhyNotCastWhileResolving` before asking the player. An offered action that is then refused is a bug (`OfferedIsExecutableInvariant`).

## Playing a land (CR 116.2a, 305; #4867)

`Majik.Core/Game/LandPlay.cs` is the one judge and the one commit of a land play: the card is a land, it is the player's own main phase with an empty stack and a land play left, and the card is in their hand or a permission in `PlayPermissions.Lands` covers it where it is. The offer asks it as its dry run, and `PriorityLoop` and the back land face of a modal double-faced card ask it again before anything moves, so a seat that proposes an action the offer never listed is refused. A rule that can refuse a land play goes there; a land is never cast (CR 305.9, the 601.2a stage); `LandPlayGuardTests` fails on a second commit. An effect that puts a land onto the battlefield is not a land play (CR 305.4).

## Cancelling a cast or activation (CR 601.2, 602.2b, 732.1)

`CancelCastCommand` (the one command, for casts and activations) backs out and rewinds: nothing is paid or tapped, nothing goes on the stack, no "cast"/"activated" event, and `PriorityLoop` asks the same player again. `RemoteAgent` lists it only at prompts that come before costs are paid:

- a **cast's** modes, X and targets (`Stack.BeingCast`) and its mana payment;
- a **non-mana activated or loyalty ability's** targets and X (and modes, should one be announced at activation), while `GameContext.ActivatingPlayer` is the player (set by `TurnDriver` through `GameContext.BeginActivation`, ended before the mana step), then its sacrifice-cost and mana prompts;
- never at **resolution-time** prompts (an ability or spell choosing on resolution, X at resolution, an upkeep payment) or a **triggered** ability's targets (CR 603.3d).

Dispatchers that collect targets must not swallow `CastCancelledException` as an illegal action (it is an `InvalidOperationException`): rethrow it so `PriorityLoop` sees it. Bots (`IPlayerAgent`s that are not `RemoteAgent`) never send it.

## Abilities + effects

Each occurrence of “target” creates one requirement. Its count bounds and relations to the source or another requirement live in TargetSpec. Within one requirement the picks must be distinct. Independent requirements may name the same object (CR 115.3, 601.2c). A counted effect reads all legal picks in its slot. A source joined to a targeted subject is affected as the same battlefield object and consumes no target position. An activation with zero optional picks resolves. An activation with targets resolves only if at least one remains legal (CR 400.7, 608.2b).

An effect that reads “the chosen creature” uses the earlier choice made by that source object. The choice is held by object identity and can be read from the source’s last-known information after it is sacrificed. A copy entering the battlefield makes its own choice (CR 607.2d, 614.12, 707.2). A stack copy keeps the original’s targets and can replace a target before announcement when the copying instruction allows it. A replacement keeps the unchanged targets’ identities (CR 115.7, 707.10c).

The target phrase reader builds a battlefield selector from the printed terms in `TargetSpec`. `TargetEvaluator` uses that selector to offer the choice and check it again on resolution (CR 601.2c, 602.2b, 608.2b). A status before a creature subtype list applies to the whole list. A list of statuses shares the noun that follows it. In "artifact creature or black creature", each branch keeps its own restriction. In "Saga or enchantment creature you control", either branch must be under the chooser's control. The reader refuses mixed nouns when it cannot establish the scope of a status or a trailing characteristic.

"Attacking alone" reads the current attackers (CR 506.5). "Blocking this creature" reads the blocker assignment and the source object's identity (CR 509.1g, 509.4). A copied activation keeps its source, and an ability of a copied permanent uses the copy as its source (CR 707.2, 707.10b). "Commander" reads the designated card (CR 903.3).

`Majik.Core/Abilities/` — the four ability shapes (`ActivatedAbility`, `TriggeredAbility` + `TriggerManager`, `StaticAbility` + `StaticAbilityManager`, `IReplacementEffect<T>` on the game's `ReplacementBus`, `Majik.Core/Effects/`) plus `ManaAbility`. Effects live under `Majik.Core/Effects/` (each `IEffect` is its own class; one-shot effects are also built inline via `Fx.Inline`). Costs (`Majik.Core/Costs/`), targeting (`Majik.Core/Targeting/`), spells (`Majik.Core/Spells/`) are separate subsystems composed by the cast and activation stages and by `ManaAbilityActivator` in `Majik.Core/Services/`.

A granted ability's source is its bearer, and its "you" is read as it runs (`rc.Controller` / `rc.You(bearer)`, CR 109.5, 113.8, 603.3a), never a player taken at the grant: the bearer can change controller (#5204). `GrantedAbilityPlayerCaptureGuardTests` fails on a grant builder that uses one outside the ability's `controller:` argument. A granted leaves-the-battlefield ability looks back (CR 603.10a, #5237): the grant ends as its bearer leaves, so the permanent's last known information keeps the triggers it had (`PermanentState.GrantedTriggers`, read as it leaves) and `TriggerManager` asks them about that one move (`WithLookBack`); a grant takes its trigger off with `RetireTriggeredAbility`, which keeps what has triggered already. Do not register a granted trigger a second way: `GrantedLeavesTheBattlefieldTriggerGuardTests` runs every route of `AbilityEffects` against every departure.

The printed Max speed paragraph is a single copiable static grant (CR 702.178a, 707.2). Its child can trigger while present. An already-fired child resolves independently of the grant (CR 113.7a). A simulation fork preserves the pending firing with its source and controller. Reconstruction of card abilities already on the stack is tracked in #5533.

A scry or surveil instruction enters through `ScryAction.RunAsync` or `SurveilAction.RunAsync`. The acting player orders replacements on `LibraryActionIntent` before the engine looks at their library (CR 614.5, 616.1). A converted draw uses both draw tiers. A surviving action reports its instructed count and the cards actually seen, including a positive instruction on an empty library (CR 701.22, 701.25). Simultaneous scries collect all partitions in APNAP order before moving cards.
