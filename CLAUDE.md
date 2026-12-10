# CLAUDE.md

Rules for agents in the Majik engine repository (`Majik-Gaming/majik`). This file holds only what you must do
or must not do, one or two lines each, each linking to its reference. **A feature pull request edits one topic
file under `docs/reference/`, not this file**; change this file only to add, change or drop a rule.

Majik is an open-source Magic: The Gathering rules engine (C# / .NET 10): `Majik.Core` (engine),
`Majik.Core.Api` (`GameFacade` and the DTOs, prompts, events and commands), `Majik.Bot`, `Majik.TestSupport`
and the test projects. The only client is the Godot desktop client (`Majik-Gaming/majik.client`), which runs the
engine in-process. `Majik.Server` is a legacy host, kept building until `Majik-Gaming/majik#3565` is decided.
Status and tasks live on the project board (<https://github.com/users/bg9m9r/projects/4>), never in a file.

## Reference, by topic

| Topic | File |
| --- | --- |
| Projects, turn flow, facade, game, event bus, stack and priority | [architecture](docs/reference/architecture.md) |
| Answers judged at one point, declarations, APNAP order | [decisions-and-declarations](docs/reference/decisions-and-declarations.md) |
| Casting, activating, the offer, land plays, cancelling, abilities and effects | [casting-and-abilities](docs/reference/casting-and-abilities.md) |
| Cards, zones, control, the layer engine, timestamps | [cards-zones-layers](docs/reference/cards-zones-layers.md) |
| The card pool, the loader, legality, adding card behaviour | [card-data](docs/reference/card-data.md) |
| Test commands, the slot wrapper, the harness, test rules | [testing](docs/reference/testing.md) |
| Done records, the ability catalog, deck validation, three seats | [proofs](docs/reference/proofs.md) |
| Banned members, generated tables, counts that only fall, end states | [generated-tables](docs/reference/generated-tables.md) |
| The merge queue and `tools/pr-refresh.sh` | [ci-and-merging](docs/reference/ci-and-merging.md) |
| The legacy server contract (OpenAPI) | [server-contract](docs/reference/server-contract.md) |

## Build and test

- Build with `dotnet build Majik.sln`, once; then test with `--no-build`.
- Run every local test through the slot wrapper, in the background:
  `tools/test-slot.sh -- dotnet test <one project> --no-build --filter "..."` (PowerShell: `tools/test-slot.ps1`).
  At most 3 test runs at once on the machine (`MAJIK_TEST_SLOTS`); it waits for a free slot, so never poll for
  `testhost`. Name one test project (a solution-wide run needs `-m:1`). Never detach it with `&`, `nohup` or
  `Start-Process`. [testing](docs/reference/testing.md)
- Run only the tests that cover your change; green CI is the full-suite evidence. **Before every push run
  `tools/test-slot.sh --guards`** (every guard and inventory test; 2 to 3 minutes). A new guard class carries
  `[Trait("Category", "Guard")]`. [testing](docs/reference/testing.md)
- Arrange with `TestGame`; no test depends on the wall clock; keep no changeable static state.
  [testing](docs/reference/testing.md)

## Merging

- Engine pull requests merge only through the merge queue on `main`: `gh pr merge <N> --squash --auto` once the
  checks pass (required: `build-test`, `dco`). No direct push, admin merge or bypass. If the queue removes a pull
  request, read the failed `merge_group` run, fix the branch and enqueue again. A workflow that produces a
  required check also runs on `merge_group`. [ci-and-merging](docs/reference/ci-and-merging.md)
- Merging `main` into a pull request, regenerating tables, re-running a known flaky check and re-enqueuing are
  `tools/pr-refresh.sh`'s job, not an agent's; start an agent only for `NEEDS-AGENT`.
  [ci-and-merging](docs/reference/ci-and-merging.md)
- Nothing sits stuck for hours: a pull request in conflict, green but not queued, or with auto-merge unset is
  refreshed or labelled `needs-agent` within minutes (owner, 2026-12-09). The umbrella's
  `docs/process/merging.md` has the watch; this file does not repeat it.
- Commits are signed off (`git commit -s`; the `dco` check). A pull request that changes the format of the
  records, the catalog or a generated table says so in its title, and only one such pull request is open at a time.
- Public repository: no personal details, local paths or card images in files, commits, issues or pull request
  text.

## Proof: real games

- A card is playable only when its record proves every printed line in a real game (owner decisions #4884,
  #4885). A line is proved by its family's proof plus the per-card check
  ([line-shape proof design](https://github.com/Majik-Gaming/majik.project/blob/main/docs/superpowers/specs/2026-12-09-line-shape-proof-design.md));
  until a line has that, by a `[Validates("Card", line)]` real-game test through the facade or `TestGame`. A
  skipped test, one wrapped in `ExpectedFailure`, or one that plays no game proves nothing. [proofs](docs/reference/proofs.md)

## Generated tables and counts that only fall

- A generated table is changed only by its generator, never by hand. The failing guard names the command;
  `tools/pr-refresh.sh --regenerate <PR>` runs it. [generated-tables](docs/reference/generated-tables.md)
- A count that only falls has no checked-in total and no `const int Ceiling`: the guard compares it with `main`
  (`Ratchet`). An intended rise is a row in `Majik.TestSupport/ratchet-growth.tsv`. Do not add rows to
  `BannedApiBaseline.tsv`; lower it with `python scripts/banned-api-baseline.py --update`.
- A new table, folder snapshot or `MAJIK_UPDATE_*` / `MAJIK_REGEN_*` switch goes into
  `scripts/generated-tables.tsv` (and `.gitattributes`) with its **end state**: `permanent`, `zero by #N` or
  `deleted with #N`. `undecided` is not allowed for a new table. Install the merge driver once per clone:
  `python scripts/merge-rows.py --install`.
- A sweep of more than about 20 call sites is a rewrite in `scripts/codemod/` (pull request #5389), not edits by hand.

## Fix the class

- Fix a defect where the mechanism is, never per card: inventory the class, fix it once, add a guard test. Build
  the missing rules concept, not a workaround. Cite the rule number (`Rule 704.5j`) in code and reviews.
- Each mechanism has one judge, and the build or a guard fails on a second path: a game is built by
  `GameBuilder`; a spell is cast by `CastPipeline`, an ability activated by `ActivationPipeline`; a card moves
  through `ZoneService`; a spell or ability goes on the stack through `OntoTheStack`; a seat is asked through
  `IDecisions`; players are ordered by `ApnapOrdering`. Do not add a second one.
  [architecture](docs/reference/architecture.md), [casting-and-abilities](docs/reference/casting-and-abilities.md),
  [decisions-and-declarations](docs/reference/decisions-and-declarations.md)

## The API is the client's contract

- `GameFacade` and the `Majik.Core.Api` DTOs, prompts, events and commands are what the client uses. A change to
  them states the **client impact** in the item and the pull request ("Client impact: none" when there is none).
  A CI job builds the client against an engine change and runs its prompt tests (item #5371, workflow
  `.github/workflows/client-contract.yml`, pull request #5403).
- A facade seats 2 to 5 players: add no member for "the opponent" or for one of two players.
- The OpenAPI snapshot test fails on a contract change; regenerate with `MAJIK_REGEN_OPENAPI=1`. Do not
  regenerate the portal's client. [server-contract](docs/reference/server-contract.md)

## Card data

- The pool is a gzipped JSON resource in `Majik.Core` (its size is `cards` in
  `Majik.Core/CardData/Catalog/summary.tsv`). A card pull request does not regenerate it: `IsImplemented` is
  computed. Regenerate only for a Scryfall data refresh. [card-data](docs/reference/card-data.md)
- A card first released after 2026-06-23 is not playable without a definition. Legality is per format: add a
  format's `DeckRules`, never a second deck check. [card-data](docs/reference/card-data.md)

## Rules authority

The official Magic: The Gathering Comprehensive Rules (2025-11-14) decide every game-logic question. The text is
not redistributed here: download it from <https://magic.wizards.com/en/rules> and, optionally, place it at
`MagicCompRules 20251114.txt` (gitignored). `RULES_REFERENCE.md` indexes the most-touched rules.

Historical phase documents under `docs/archive/` are not authoritative: when they disagree with the code, the
code wins. Write no new planning documents; status lives on the board.
