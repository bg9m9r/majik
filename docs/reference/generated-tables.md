# Banned members, generated tables and counts that only fall

The build-time bans, the tables a generator writes, and the counts that only fall. The rules an agent must follow are in `CLAUDE.md`; this file is the detail. Edit this file, not `CLAUDE.md`, when a change alters what it says.

## Banned members (raw mutators, printed reads, hand-built games, capturing card lambdas)

The build fails on a new raw state mutation (counters, damage, life, tap) or printed-characteristic read (`HasType`, `BasePower`, `is Creature`) in `Majik.Core` / `Majik.Core.Api`; on one player taken from several there (`players.First(p => p != me)`: use `ContextOpponents`, three to five players are legal); on a player, game service, driver or priority loop constructed outside `GameBuilder` there, in `Majik.Bot` or in a test project; on a card zone set by hand in a test; and on a new non-`static` lambda that card behaviour keeps (`Majik.Core/CardData/`). The error names what to use. Do not add rows to `BannedApiBaseline.tsv`; after removing uses, lower it with `python scripts/banned-api-baseline.py --update`. That is the whole change: no total is checked in (below). See `Majik.Core.Analyzers/README.md`.

## Generated tables and counts that only fall

Built so that two pull requests do not meet on a line (#4869); `scripts/generated-tables.tsv` lists every table with its switch and tests, and each guard's failure names the command.

- A count that only falls has **no checked-in number**: the guard compares it with the same count on `main`, read through git (`Majik.TestSupport/Ratchet.cs`; `Ratchet.Rises(name, tree => counts)`). The banned-API totals, the layer matrix's expected failures, the unproved three-seat rows and `UnimplementedCards.CastWays` work this way. Do not add a `const int Ceiling` or a totals file: every pull request that lowers it would conflict with every other.
- The base is the merge base of `HEAD` and `origin/main` locally, and `MAJIK_RATCHET_BASE=HEAD^1` in CI (what the change is merged onto, in the merge queue too; the checkouts fetch two commits for it).
- An intended rise is a row in `Majik.TestSupport/ratchet-growth.tsv` (`ratchet, key, from, to, why`; the failure message prints it). It is valid for that one rise and the guard asks for it back when spent.
- The tables (one row per file, card or line) merge row by row with the driver `majik-rows`: run `python scripts/merge-rows.py --install` once per clone, or `python scripts/merge-rows.py --resolve` after a merge stopped on conflicts. In a count table the lower count wins. When both sides changed the same row, regenerate the table from the merged tree. GitHub runs no merge driver, so after each push to `main` the workflow `merge-rows.yml` (`tools/pr-refresh.sh --rows-only`, #4897) merges `main` into open pull requests that conflict only in these files and pushes; `git pull` before pushing again. What it leaves (any other conflict, or the same row changed twice) is `tools/pr-refresh.sh <PR>`'s.
- A new table goes into `scripts/generated-tables.tsv`, with its end state (below), and `.gitattributes`.
- A snapshot whose records are not one row each is a folder with one file for each record (`Majik.TestSupport/FolderSnapshot.cs`), never one file with all of them (#4898): the OpenAPI document and the JSON card parity golden work this way. It goes into `scripts/generated-tables.tsv` with the judge `files`, not into `.gitattributes`.


## End states (#5372)

A ratchet or a generated table is a cost every pull request pays, so each one says when it ends. The last
column of `scripts/generated-tables.tsv` holds the end state, in a fixed vocabulary that
`GeneratedTablesTests.EveryRegisteredTable_NamesWhatEndsIt` checks:

| Value | Meaning |
| --- | --- |
| `permanent` | A view or a proof that always exists (the catalog, the done records, the places a ban allows). |
| `zero by #N[,#M]` | A count that ends empty when those items are done. Then an analyzer ban replaces the scan, and the guard and the table are deleted. |
| `deleted with #N[,#M]` | It describes code that item deletes (the factories, the JSON definitions, a legacy contract). |
| `undecided` | No item owns it yet. Listed for the architect; not guessed. A new table may not be `undecided` (`GeneratedTablesTests.ANewTable_CannotBeUndecided`): name the item that ends yours. |

Changing a value is an edit of that one column and the "Why" cell below. A table whose end comes is deleted with
its row, its `.gitattributes` line, its switch and its guard in one pull request.

### The registered tables (2026-12-09)

Rows are the lines of the file or files, without comments (a header row counts).

| Table | Generator switch | Guard | Files, lines | Registered | End state | Why |
| --- | --- | --- | --- | --- | --- | --- |
| `banned` | `scripts/banned-api-baseline.py` | (the check tests of its generator) | 8, 10,470 | yes | `undecided` | Mixed, so no one item. The `non-static card lambda` rows end with #4631 (its acceptance deletes the capturing-lambda baseline); `IPlayerAgent` rows with #4615 (step 8.6); the test projects' `SetZone`, `new Player` and `new EventBus` rows with the factory-test migrations (#4517, #4518) and #4669; the printed-read rows (`HasType`, class tests) stop at the "classified floor" of structural step 5, which is not zero. |
| `records` | `MAJIK_UPDATE_CARD_RECORDS` | CardRecordGuardTests | 3148, 15,491 | yes | `permanent` | The proof ledger: one file for each card, whose claims never go away. |
| `overloads` | `MAJIK_UPDATE_UNCALLED_OVERLOADS` | UncalledOverloadGuardTests | 2, 1,234 | yes | `deleted with #4631` | #4631's acceptance: the legacy-overload baselines are empty and deleted; the factories they list go with it. |
| `seats` | `MAJIK_UPDATE_THREE_SEAT_TABLE` | ThreeSeatTableTests | 1, 339 | yes | `permanent` | The proof ledger of every printed line that names opponents (line-shape design 7.2). Its unproved rows only fall (`UnprovedThreeSeatLines.cs`). |
| `zones` | `MAJIK_UPDATE_ZONE_FUNNEL_SITES` | ZoneFunnelScanTests | 1, 534 | yes | `undecided` | 497 of 534 rows are in factories, binders or spell templates (they go with #4631); 37 are engine code (costs, keywords, `Fx.cs`, `CardDefRuntime`) that no item owns. |
| `damage` | `MAJIK_UPDATE_DAMAGE_FUNNEL_SITES` | DamageFunnelScanTests | 1, 5 | yes | `deleted with #4631` | All 5 rows are in factories or a spell template: they go with #4631. |
| `targets` | `MAJIK_UPDATE_TARGET_POOL_SITES` | TargetSpecInFactoriesGuardTests | 1, 328 | yes | `undecided` | 320 of 328 rows are in factories, binders or spell templates (#4631); 8 are `CardDefRuntime`, `TargetFilters`, `EffectDefinition` and a few engine classes, which it does not delete. |
| `onebyone` | `MAJIK_UPDATE_ONE_BY_ONE_MOVE_SITES` | SimultaneousMoveGuardTests | 1, 88 | yes | `undecided` | 74 of 88 rows are in factories, binders or spell templates (#4631); 14 are engine code (costs, `Game.Leaving`, `RingState`, `CardDefRuntime`) that no item owns. |
| `wallclock` | `MAJIK_UPDATE_WALL_CLOCK_SITES` | WallClockInTestsGuardTests | 1, 44 | yes | `undecided` | 44 test sites, each a test to rewrite; no item. |
| `abilityyou` | `MAJIK_UPDATE_ABILITY_YOU_SITES` | GrantedAbilityPlayerCaptureGuardTests | 1, 527 | yes | `zero by #5274` | All 527 rows are factories, binders or a template that read "you" at build time: that is #5274, whose title names this baseline. |
| `costs` | `MAJIK_UPDATE_COST_INVENTORY` | CostModifierInventoryTests | 1, 645 | yes | `undecided` | An inventory of cards whose text changes a cost, with a shrink-only `KnownUnregistered` list; nothing says when it is replaced by the catalog. |
| `refusals` | `MAJIK_UPDATE_SWEEP_REFUSALS` | TemplateRefusalGuardTests | 1, 18 | yes | `deleted with #4631` | Lists the spell templates that refuse a text; the templates go with #4631. |
| `coverage` | `MAJIK_UPDATE_DECK_COVERAGE` | BuiltInDeckCoverageTests | 2, 1,437 | yes | `undecided` | The built-in decks' cards in real games; the done records now carry the proof per card. Nothing says when it goes. |
| `validation` | `MAJIK_UPDATE_DECK_VALIDATION` | DeckValidationTableTests | 5, 717 | yes | `undecided` | Per-deck tables of printed lines proved by `[Validates]` tests; the line-shape design keeps `[Validates]` but nothing says when the deck tables go. |
| `enters` | `MAJIK_UPDATE_ENTERS_INVENTORY` | EntersTriggerLookBackInventoryTests | 1, 319 | yes | `undecided` | A class inventory of the pool with a shrink-only list whose entries each cite their own item; no list-level item. |
| `handchoice` | `MAJIK_UPDATE_HAND_CHOICE_INVENTORY` | HandChoiceInventoryTests | 1, 13 | yes | `undecided` | Same as `enters`. |
| `sweepers` | `MAJIK_UPDATE_SWEEPER_INVENTORY` | SweeperInventoryInAGameTests | 1, 18 | yes | `undecided` | Same as `enters`. |
| `maytriggers` | `MAJIK_UPDATE_TRIGGERED_MAY_INVENTORY` | TriggeredMayInventoryTests | 1, 149 | yes | `undecided` | Same as `enters`. |
| `parity` | `MAJIK_REGEN_JSON_PARITY` | JsonCardDefToCardDefParityTests | 1428, 70,168 | yes | `deleted with #4631` | The golden digest of the JSON card definitions, which #4631 deletes (run-time JSON loading, 1,378 files). |
| `openapi` | `MAJIK_REGEN_OPENAPI` | OpenApiContractDriftTests | 2, 24 | yes | `deleted with #3565` | The legacy server contract: it goes if #3565 decides the server goes. |
| `funnels` | `kept by hand` | (the check tests of its generator) | 8, 200 | yes | `permanent` | The places a banned member may be used (the one way through): exists while the bans do. |
| `sourcezones` | `kept by hand` | EntersEffectSourceGuardTests | 1, 108 | yes | `deleted with #4631` | All rows are factories: they go with #4631. |
| `notcastable` | `kept by hand` | PartialTemplateBindsTests | 1, 1,317 | yes | `undecided` | 1,317 spells with no spell definition; they leave as node slices prove them (#5384, #5383), but nothing says every one does. |
| `growth` | `kept by hand` | (the check tests of its generator) | 1, 30 | yes | `permanent` | Empty whenever no ratchet has an intended rise; it exists as long as the ratchets do. |
| `layershadow` | `kept by hand` | LayerShadowTests | 1, 3 | yes | `zero by #4479,#5019` | Its 3 rows cite #4479 and #5019; the table is empty when both are fixed. |
| `nochange` | `MAJIK_UPDATE_NOCHANGE_ALLOWLIST` | (the check tests of its generator) | 1, 51 | yes | `undecided` | Each entry carries its own defect item, or the rolling #3661 when undiagnosed; no list-level item. |
| `catalog` | `MAJIK_UPDATE_CATALOG` | AbilityCatalogGuardTests | 4, 59,423 | yes | `permanent` | The generated view of the whole pool's abilities and their status. |
| `catalog-owners` | `kept by hand` | AbilityCatalogGuardTests | 1, 16 | yes | `permanent` | The hand-kept map from catalog rows to board items. |
| `rulesmap` | `MAJIK_UPDATE_RULES_MAP` | RulesMapGuardTests | 1, 3,184 | yes | `permanent` | The generated map from each Comprehensive Rules number to the engine types and tests that cite it (#5370). |
| `rulesmap-owners` | `kept by hand` | RulesMapGuardTests | 1, 102 | yes | `permanent` | The hand-kept map from rules to the board item that owns the gap. |

### Not in the registry

The registry lists tables a generator writes and files a row merge keeps. These are not in it, and have no row:

- **The ban lists** (`Majik.Core.Analyzers/BannedSymbols.txt`, `CountedBans.*.txt`, `PlayerPickGuard.txt`) say
  what is banned; the counts that fall are in the `banned` rows above. They are `permanent`, except
  `CountedBans.Decisions.txt`, which is `deleted with #4615` (step 8.6 deletes `IPlayerAgent` and the list).
- **The per-card factory snapshots** (`Majik.Core.Tests/Snapshots/card-data/` and `Majik.Core.Tests/Snapshots/snapshots/`, 200 files each,
  rewritten with `SNAPSHOT_RECORD=1`, which the registry's switch check does not look for because it is not
  `MAJIK_UPDATE_*`): `deleted with #4631`, since they snapshot what factories build.
- **The runtime JSON card definitions** (`Majik.Core/CardData/Cards/`, 1,428 files): data, not a baseline;
  `deleted with #4631`. Their golden digest is the `parity` row.
- **Hand-kept shrink-only lists inside guard classes** (about 61; below). Each is a static list or
  dictionary in the class that guards it, with a reason and, mostly, an item for each entry; the count of
  entries is checked by the class itself, or by `Ratchet` against `main`. They are not tables (no generator, no
  row format, no switch, no merge key), so the registry's columns do not describe them, and a row for each would
  be 61 lines of `undecided`. Their end state is "empty when the items their entries cite are done";
  no item owns the list as a whole. Listed here so that nobody has to find them again; whether they get a
  registry kind of their own is the architect's decision.
- `Majik.Bot.Tests/FullGameGate`: GateBotIsTheClientBotTests
- `Majik.Core.Api.Tests/DeckCardBehaviour`: AutoPaySacrificeSourcesInAGameTests, CantBePreventedInventoryTests, EntersWithCountersGuardTests, ManaSpendRestrictionsInAGameTests, StartingPositionGuardTests, TextOnlyTargetRestrictionGuardTests, UpToTargetsGuardTests
- `Majik.Core.Api.Tests/DeckValidation`: UnprovenKeywordsGuardTests
- `Majik.Core.Api.Tests`: LandRouteClassTests, MissingCastWaysAreRefusedTests, PhyrexianManaInAGameTests, PickForAnotherPlayerGuardTests, PlayerReplacementWiringGuardTests, ProcessWideStateInventoryTests, ResolutionPaymentReachGuardTests, UnimplementedCardsTests, UnsupportedSpellsTests
- `Majik.Core.Api.Tests/LayerMatrix`: LayerMatrixCeilingTests
- `Majik.Core.Tests/Analyzers`: BannedApiBaselineTests
- `Majik.Core.Tests/CardData`: AdditionalCostBindingGuardTests, AttackTriggerGuardTests, AuraEnchantGuardTests, BuildTimeServiceCaptureGuardTests, BuildTimeStaticEffectsGuardTests, ChooseCardNameGuardTests, ChooseCreatureTypeGuardTests, EntersAsCopyPoolGuardTests, GraveyardExileInventoryTests, LoyaltyTargetsGuardTests, ManaAbilityCostsGuardTests, OptionalTriggerGuardTests, PrintedCostsGuardTests, PrintedKeywordsGuardTests, ReflexiveTriggerInventoryTests, ReplacementRegistrationInventoryTests, SacrificeChoiceCostGuardTests, SacrificeChoiceEffectGuardTests, SpellDefinitionPrecedenceTests, StepTriggerYouGuardTests
- `Majik.Core.Tests/CardData/SpellTemplates`: CounterUnlessBindingClassTests, EdictClassTests, SweepSelectorGuardTests, TemplateTargetFilterScannerTests
- `Majik.Core.Tests/Costs`: CardCostChoiceInventoryGuardTests, ManaEffectCardsGuardTests, PayXLifeAdditionalCostClassTests, PrintedAlternativeCostTests, XCostClassTests
- `Majik.Core.Tests/Effects`: EffectsOnAnimatedCreaturesGuardTests
- `Majik.Core.Tests/Layers`: LayerEngineContractTests
- `Majik.Core.Tests/Players/Agents`: CreatureSacrificeActivationPolicyGuardTests
- `Majik.Core.Tests/Primitives`: DiscardChoiceGuardTests
- `Majik.Core.Tests/Rules`: LegendRuleGuardTests, LifePaymentGateGuardTests, ProtectionQualityGuardTests
- `Majik.Core.Tests/Services`: ApnapOrderGuardTests
- `Majik.Core.Tests/Simulation`: SideTablesFollowTheCopyTests
- `Majik.Core.Tests/Stack`: StackObjectsHoldNoBareObjectGuardTests
- `Majik.Core.Tests/Targeting`: AnimatedPermanentTargetingGuardTests, TargetSpecGuardTests
- The engine's own lists in production code (`Majik.Core/CardData/UnimplementedCards.cs`, `UnsupportedSpells.cs`,
  `PrintedAdditionalCost.UnchargedAdditionalCosts`, `Mana/PrintedSpendRestriction.cs`) are of the same kind.
- `Majik.TestSupport/ratchet-growth.tsv` is registered (`growth`); counts with no file at all
  (`Ratchet.Rises(name, ...)` in `ProcessWideStateInventoryTests`, `LayerMatrixCeilingTests`, `MissingCastWaysAreRefusedTests`) are compared with `main` and have no table.

The missing-face table records the full seed name, layout and Oracle ID of each printing with a face missing from the player build. The guard compares identities with the merge base and reports repaired printings. A removed seed row needs a verified import alias before it can leave the pool. Regenerate the table with `MAJIK_UPDATE_MISSING_FACES=1` and `PrintedStructureTests.TheCardsWithAFaceNotBuilt_AreWithinTheRatchet`. The empty table remains a guard after the last layout migrates.
